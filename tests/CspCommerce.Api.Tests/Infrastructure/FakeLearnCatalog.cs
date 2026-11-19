using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>LEARN-01: in-memory public Microsoft Learn catalog API (<c>/api/catalog/?product=…</c>) with synthetic items.</summary>
public sealed class FakeLearnCatalog : HttpMessageHandler
{
    /// <summary>Response body per Learn product slug; products not listed answer an empty catalog.</summary>
    public ConcurrentDictionary<string, JsonObject> Products { get; } = new();

    /// <summary>Products that answer 500.</summary>
    public ConcurrentDictionary<string, bool> Failing { get; } = new();

    public ConcurrentQueue<Uri> Requests { get; } = new();

    public static JsonObject Item(string uid, string title, string url, double popularity = 1, string[]? levels = null, string[]? roles = null,
        int? minutes = null, string? lastModified = null, string? summary = null) => new()
        {
            ["uid"] = uid,
            ["title"] = title,
            ["summary"] = summary ?? $"Resumen de {title}",
            ["url"] = url,
            ["duration_in_minutes"] = minutes,
            ["levels"] = new JsonArray((levels ?? ["beginner"]).Select(l => (JsonNode)l).ToArray()),
            ["roles"] = new JsonArray((roles ?? ["administrator"]).Select(r => (JsonNode)r).ToArray()),
            ["popularity"] = popularity,
            ["last_modified"] = lastModified ?? "2026-10-01T00:00:00Z",
        };

    public void Set(string product, params (string Array, JsonObject Item)[] items)
    {
        var body = new JsonObject();
        foreach (var group in items.GroupBy(i => i.Array))
        {
            body[group.Key] = new JsonArray(group.Select(i => (JsonNode)i.Item.DeepClone()).ToArray());
        }
        Products[product] = body;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request.RequestUri!);
        var product = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query)["product"] ?? "";
        if (request.RequestUri.Host != "learn.microsoft.com" || Failing.ContainsKey(product))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
        var body = Products.TryGetValue(product, out var b) ? b.ToJsonString() : "{}";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
