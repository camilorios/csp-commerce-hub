using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CspCommerce.Api.LicenseInsight;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>
/// LICENSE-INSIGHT-01: in-memory Microsoft Graph of a customer tenant (v1.0 reports as CSV, users with paging,
/// subscribedSkus, organization, and the beta Copilot report), served from Fixtures/LicenseInsight. Never the real Graph.
/// </summary>
public sealed class FakeLicenseGraph : HttpMessageHandler
{
    public static string FixturePath(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "LicenseInsight", file);

    /// <summary>Report name → CSV text; defaults to the fixture file of the same name.</summary>
    public ConcurrentDictionary<string, string> Csv { get; } = new();

    /// <summary>When set, any request whose URL contains the key answers that status with a Graph error body.</summary>
    public ConcurrentDictionary<string, HttpStatusCode> Failures { get; } = new();

    /// <summary>Status of the beta Copilot report; null serves the fixture.</summary>
    public HttpStatusCode? CopilotStatus { get; set; } = HttpStatusCode.NotFound;

    /// <summary>Users per page (Graph uses $top=999; small here to exercise @odata.nextLink).</summary>
    public int UserPageSize { get; set; } = 3;

    public ConcurrentQueue<(HttpMethod Method, Uri Uri, Guid Tenant)> Requests { get; } = new();

    public void Reset()
    {
        Csv.Clear();
        Failures.Clear();
        CopilotStatus = HttpStatusCode.NotFound;
        Requests.Clear();
    }

    /// <summary>The fixture CSV with every UPN replaced by a hash, as with "display concealed names" on.</summary>
    public static string Concealed(string report)
    {
        var lines = File.ReadAllLines(FixturePath(report + ".csv"));
        return string.Join("\r\n", lines.Select((l, i) => i == 0 ? l : System.Text.RegularExpressions.Regex.Replace(l, "[A-Za-z0-9._]+@contoso\\.com",
            m => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(m.Value)))[..32])));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.TryGetValue(LicenseInsightAuthHandler.TenantKey, out var tenant);
        Requests.Enqueue((request.Method, request.RequestUri!, tenant));
        if (request.Headers.Authorization?.Parameter is not { Length: > 0 })
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
        if (request.Method != HttpMethod.Get)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.MethodNotAllowed));
        }
        var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
        foreach (var (fragment, status) in Failures)
        {
            if (url.Contains(fragment, StringComparison.Ordinal))
            {
                return Task.FromResult(Error(status));
            }
        }
        var path = request.RequestUri.AbsolutePath;
        if (path.Contains("/beta/", StringComparison.Ordinal))
        {
            if (url.Contains("getMicrosoft365CopilotUsageUserDetail", StringComparison.Ordinal))
            {
                return Task.FromResult(CopilotStatus is { } s ? Error(s) : CsvResponse("getMicrosoft365CopilotUsageUserDetail"));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        foreach (var report in LicenseUsageClient.Reports)
        {
            if (url.Contains($"/reports/{report}(period=", StringComparison.Ordinal))
            {
                return Task.FromResult(CsvResponse(report));
            }
        }
        if (path.EndsWith("/organization", StringComparison.Ordinal))
        {
            return Task.FromResult(Json(new JsonObject
            {
                ["value"] = new JsonArray(new JsonObject { ["id"] = tenant.ToString(), ["displayName"] = "Contoso Ltda." }),
            }));
        }
        if (path.EndsWith("/subscribedSkus", StringComparison.Ordinal))
        {
            return Task.FromResult(Json(JsonNode.Parse(File.ReadAllText(FixturePath("subscribedSkus.json")))!.AsObject()));
        }
        if (path.EndsWith("/users", StringComparison.Ordinal))
        {
            var all = JsonNode.Parse(File.ReadAllText(FixturePath("users.json")))!["value"]!.AsArray();
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var skip = int.TryParse(query["$skiptoken"], out var sk) ? sk : 0;
            var body = new JsonObject { ["value"] = new JsonArray(all.Skip(skip).Take(UserPageSize).Select(n => n!.DeepClone()).ToArray()) };
            if (skip + UserPageSize < all.Count)
            {
                body["@odata.nextLink"] = $"https://graph.test/v1.0/users?$select={LicenseUsageClient.UserSelect}&$top=999&$skiptoken={skip + UserPageSize}";
            }
            return Task.FromResult(Json(body));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private HttpResponseMessage CsvResponse(string report) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(Csv.TryGetValue(report, out var csv) ? csv : File.ReadAllText(FixturePath(report + ".csv")), Encoding.UTF8, "application/octet-stream"),
    };

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Error(HttpStatusCode status) => new(status)
    {
        Content = new StringContent("""{"error":{"code":"Authorization_RequestDenied","message":"Insufficient privileges to complete the operation for ana@contoso.com"}}""", Encoding.UTF8, "application/json"),
    };
}

/// <summary>Fake app-only token in the customer tenant; can fail like Entra does when the customer never consented.</summary>
public sealed class FakeLicenseInsightTokenProvider : ILicenseInsightTokenProvider
{
    public Func<Guid, Exception?>? Failure { get; set; }

    public ConcurrentQueue<Guid> Tenants { get; } = new();

    public ValueTask<string> GetTokenAsync(Guid tenantId, CancellationToken ct)
    {
        Tenants.Enqueue(tenantId);
        if (Failure?.Invoke(tenantId) is { } ex)
        {
            throw ex;
        }
        return ValueTask.FromResult("fake-license-insight-token");
    }
}
