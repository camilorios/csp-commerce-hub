using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>GDAP-01: in-memory Microsoft Graph <c>tenantRelationships/delegatedAdminRelationships</c> with synthetic data and paging.</summary>
public sealed class FakeGdapGraph : HttpMessageHandler
{
    public List<JsonObject> Relationships { get; } = [];

    /// <summary>Relationships per page (Graph uses $top=300; small here to exercise @odata.nextLink).</summary>
    public int PageSize { get; set; } = 2;

    /// <summary>When set, every request answers this status with a Graph error body.</summary>
    public HttpStatusCode? Failure { get; set; }

    /// <summary>When set, the next-page link points at this host instead of graph.test.</summary>
    public string? NextLinkHost { get; set; }

    public ConcurrentQueue<Uri> Requests { get; } = new();

    public void Add(Guid? tenantId, string status, DateTimeOffset? end = null, string? autoExtend = null, string? id = null) =>
        Relationships.Add(new JsonObject
        {
            ["id"] = id ?? Guid.NewGuid().ToString("N")[..16] + "-" + Guid.NewGuid().ToString("N")[..16],
            ["displayName"] = "Tigo GDAP",
            ["status"] = status,
            ["customer"] = tenantId is null ? null : new JsonObject { ["tenantId"] = tenantId.ToString(), ["displayName"] = "Cliente" },
            ["endDateTime"] = end?.ToString("O"),
            ["autoExtendDuration"] = autoExtend ?? "PT0S",
        });

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request.RequestUri!);
        if (request.Headers.Authorization?.Parameter is not { Length: > 0 })
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
        if (Failure is { } failure)
        {
            return Task.FromResult(new HttpResponseMessage(failure)
            {
                Content = new StringContent("""{"error":{"code":"Authorization_RequestDenied","message":"Insufficient privileges for tenant 1234"}}""", Encoding.UTF8, "application/json"),
            });
        }
        if (!request.RequestUri!.AbsolutePath.EndsWith("/tenantRelationships/delegatedAdminRelationships", StringComparison.Ordinal))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var skip = int.TryParse(query["$skiptoken"], out var s) ? s : 0;
        var page = Relationships.Skip(skip).Take(PageSize).Select(r => r.DeepClone()).ToArray();
        var body = new JsonObject { ["value"] = new JsonArray(page) };
        if (skip + PageSize < Relationships.Count)
        {
            body["@odata.nextLink"] = $"https://{NextLinkHost ?? "graph.test"}/v1.0/tenantRelationships/delegatedAdminRelationships?$top=300&$skiptoken={skip + PageSize}";
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body.ToJsonString(new JsonSerializerOptions()), Encoding.UTF8, "application/json"),
        });
    }
}
