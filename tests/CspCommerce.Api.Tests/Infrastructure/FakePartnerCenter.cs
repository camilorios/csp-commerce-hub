using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using CspCommerce.Api.PartnerCenter;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>
/// In-memory Partner Center REST simulator with synthetic data only. Supports continuation-token paging,
/// scripted failures and request recording.
/// </summary>
public sealed class FakePartnerCenter : HttpMessageHandler
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public List<PcCustomer> Customers { get; } = [];
    public ConcurrentDictionary<Guid, List<PcSubscription>> Subscriptions { get; } = new();
    public List<(string Country, string View, PcProduct Product)> Products { get; } = [];

    /// <summary>Customers whose subscription calls fail with this status (simulates removed reseller relationship).</summary>
    public ConcurrentDictionary<Guid, HttpStatusCode> FailingCustomers { get; } = new();

    /// <summary>Responses returned (in order) before normal handling, e.g. throttling.</summary>
    public ConcurrentQueue<Func<HttpResponseMessage>> ScriptedResponses { get; } = new();

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public sealed record RecordedRequest(HttpMethod Method, string PathAndQuery, string? RequestId, string? CorrelationId, string? ContinuationToken, string? Authorization);

    public static PcCustomer Customer(Guid id, string name) => new(id.ToString(), new PcCompanyProfile(id.ToString(), "example.test", name), "reseller");

    public static PcSubscription Subscription(string id, string offerName, int quantity = 1, string status = "active") =>
        new(id, "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV", offerName, offerName, new PcProductType("OnlineServicesNCE", "OnlineServicesNCE"),
            quantity, "Licenses", status, "monthly", "P1M", true, false,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero), null);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string? Header(string name) => request.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;
        Requests.Enqueue(new RecordedRequest(request.Method, request.RequestUri!.PathAndQuery,
            Header("MS-RequestId"), Header("MS-CorrelationId"), Header("MS-ContinuationToken"), request.Headers.Authorization?.ToString()));

        if (ScriptedResponses.TryDequeue(out var scripted))
        {
            return Task.FromResult(scripted());
        }

        var path = request.RequestUri.AbsolutePath.TrimEnd('/');
        var query = HttpUtility.ParseQueryString(request.RequestUri.Query);

        if (path.EndsWith("/v1/customers", StringComparison.Ordinal))
        {
            var size = int.Parse(query["size"] ?? "100");
            var offset = int.TryParse(Header("MS-ContinuationToken"), out var o) ? o : 0;
            return Task.FromResult(Page(Customers, offset, size, "/v1/customers?size=" + size + "&seekOperation=Next"));
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is ["v1", "customers", var customerId, "subscriptions"] && Guid.TryParse(customerId, out var tenantId))
        {
            if (FailingCustomers.TryGetValue(tenantId, out var status))
            {
                return Task.FromResult(Error(status, 900123, "Forbidden"));
            }
            var subs = Subscriptions.TryGetValue(tenantId, out var list) ? list : [];
            return Task.FromResult(Page(subs, 0, int.MaxValue, null));
        }

        if (path.EndsWith("/v1/products", StringComparison.Ordinal))
        {
            var items = Products.Where(p => p.Country == query["country"] && p.View == query["targetView"]).Select(p => p.Product).ToList();
            return Task.FromResult(Page(items, 0, int.MaxValue, null));
        }

        return Task.FromResult(Error(HttpStatusCode.NotFound, 600001, "Not found"));
    }

    private static HttpResponseMessage Page<T>(IReadOnlyList<T> source, int offset, int size, string? nextUri)
    {
        var items = source.Skip(offset).Take(size).ToList();
        var hasMore = offset + items.Count < source.Count;
        object? next = hasMore && nextUri is not null
            ? new { uri = nextUri, method = "GET", headers = new[] { new { key = "MS-ContinuationToken", value = (offset + items.Count).ToString() } } }
            : null;
        var body = new { totalCount = source.Count, items, links = new { next }, attributes = new { objectType = "Collection" } };
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"),
        };
    }

    public static HttpResponseMessage Error(HttpStatusCode status, int code, string description) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { code, description }, Json), Encoding.UTF8, "application/json"),
        };
}

public sealed class FakeTokenProvider : IPartnerCenterTokenProvider
{
    public const string Token = "fake-test-token";
    public ValueTask<string> GetTokenAsync(CancellationToken ct) => ValueTask.FromResult(Token);
}

public sealed class RecordingRetryDelay : IRetryDelay
{
    public ConcurrentQueue<TimeSpan> Delays { get; } = new();

    public Task WaitAsync(TimeSpan delay, CancellationToken ct)
    {
        Delays.Enqueue(delay);
        return Task.CompletedTask;
    }
}
