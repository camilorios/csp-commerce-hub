using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace CspCommerce.Api.PartnerCenter;

public interface IPartnerCenterClient
{
    IAsyncEnumerable<PcCustomer> GetCustomersAsync(string correlationId, CancellationToken ct);
    IAsyncEnumerable<PcSubscription> GetSubscriptionsAsync(Guid customerTenantId, string correlationId, CancellationToken ct);
    IAsyncEnumerable<PcProduct> GetProductsAsync(string country, string targetView, string correlationId, CancellationToken ct);
}

/// <summary>Read-only Partner Center REST client. Follows <c>links.next</c> (with its continuation headers) until exhausted.</summary>
public sealed class PartnerCenterClient(HttpClient http, Microsoft.Extensions.Options.IOptions<PartnerCenterOptions> options) : IPartnerCenterClient
{
    public const string HttpClientName = "PartnerCenter";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public IAsyncEnumerable<PcCustomer> GetCustomersAsync(string correlationId, CancellationToken ct) =>
        PageAsync<PcCustomer>($"customers?size={options.Value.CustomerPageSize}", correlationId, ct);

    public IAsyncEnumerable<PcSubscription> GetSubscriptionsAsync(Guid customerTenantId, string correlationId, CancellationToken ct) =>
        PageAsync<PcSubscription>($"customers/{customerTenantId}/subscriptions", correlationId, ct);

    public IAsyncEnumerable<PcProduct> GetProductsAsync(string country, string targetView, string correlationId, CancellationToken ct) =>
        PageAsync<PcProduct>($"products?country={Uri.EscapeDataString(country)}&targetView={Uri.EscapeDataString(targetView)}", correlationId, ct);

    private async IAsyncEnumerable<T> PageAsync<T>(string firstUri, string correlationId, [EnumeratorCancellation] CancellationToken ct)
    {
        string? uri = firstUri;
        IReadOnlyList<PcHeader>? headers = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (uri is not null)
        {
            // Guard against a server returning the same next link forever.
            if (!seen.Add(uri + string.Join(';', headers?.Select(h => h.Value) ?? [])))
            {
                throw new InvalidOperationException("Partner Center pagination returned a repeated continuation link.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Add(PartnerCenterAuthHandler.CorrelationIdHeader, correlationId);
            foreach (var h in headers ?? [])
            {
                request.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }

            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw await ToExceptionAsync(request, response, ct);
            }

            var page = await response.Content.ReadFromJsonAsync<PcCollection<T>>(Json, ct)
                ?? throw new InvalidOperationException("Partner Center returned an empty body.");
            foreach (var item in page.Items)
            {
                yield return item;
            }

            uri = page.Links?.Next is { } next ? Relative(next.Uri) : null;
            headers = page.Links?.Next?.Headers;
        }
    }

    // Next links are relative to the API root and may or may not include the "/v1" segment.
    private static string Relative(string next)
    {
        var trimmed = next.TrimStart('/');
        return trimmed.StartsWith("v1/", StringComparison.OrdinalIgnoreCase) ? trimmed[3..] : trimmed;
    }

    private static async Task<PartnerCenterException> ToExceptionAsync(HttpRequestMessage request, HttpResponseMessage response, CancellationToken ct)
    {
        PcError? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<PcError>(Json, ct);
        }
        catch (JsonException)
        {
            // Non-JSON error body (e.g. gateway HTML); status code is enough.
        }

        // The auth handler stamps MS-RequestId on this request object for the final attempt.
        var requestId = request.Headers.TryGetValues(PartnerCenterAuthHandler.RequestIdHeader, out var ids)
            ? ids.FirstOrDefault() ?? "" : "";
        return new PartnerCenterException(
            $"Partner Center request failed with {(int)response.StatusCode}{(error?.Code is { } c ? $" (code {c})" : "")}.",
            (int)response.StatusCode, error?.Code, requestId);
    }
}
