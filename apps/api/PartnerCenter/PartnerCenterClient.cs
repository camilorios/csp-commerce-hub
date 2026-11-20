using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace CspCommerce.Api.PartnerCenter;

public interface IPartnerCenterClient
{
    IAsyncEnumerable<PcCustomer> GetCustomersAsync(string correlationId, CancellationToken ct);

    /// <summary>
    /// PLAN-TAGS-01: one customer (<c>GET /v1/customers/{id}</c>), read only to get its tags when the customer list does not
    /// carry them. Null when the client cannot read it (the default for test doubles).
    /// </summary>
    Task<PcCustomer?> GetCustomerAsync(Guid customerTenantId, string correlationId, CancellationToken ct) => Task.FromResult<PcCustomer?>(null);

    IAsyncEnumerable<PcSubscription> GetSubscriptionsAsync(Guid customerTenantId, string correlationId, CancellationToken ct);
    IAsyncEnumerable<PcProduct> GetProductsAsync(string country, string targetView, string correlationId, CancellationToken ct);

    IAsyncEnumerable<PcSku> GetSkusAsync(string productId, string country, string correlationId, CancellationToken ct);

    IAsyncEnumerable<PcAvailability> GetAvailabilitiesAsync(string productId, string skuId, string country, string correlationId, CancellationToken ct);

    /// <summary>
    /// The partner's invoices (<c>GET /v1/invoices</c>), used only to discover the newest invoice number for the monthly
    /// billing import. Microsoft documents this API for new commerce only up to 2025-05-15, so callers must treat an
    /// error or an empty list as "unknown" and fall back to invoices registered by Finance.
    /// </summary>
    IAsyncEnumerable<PcInvoice> GetInvoicesAsync(string correlationId, CancellationToken ct);

    /// <summary>The full subscription resource, as required by PATCH (Partner Center replaces the whole resource).</summary>
    Task<JsonObject> GetSubscriptionResourceAsync(Guid customerTenantId, string subscriptionId, string correlationId, CancellationToken ct);

    /// <summary>Creates the cart and returns it as Partner Center answered, line errors included (PROV-AVAIL-01).</summary>
    Task<PcCart> CreateCartAsync(Guid customerTenantId, CartLine line, bool partnerOnRecordAttestationAccepted, string requestId, string correlationId, CancellationToken ct);

    /// <summary>Checkout is idempotent per cart: repeating it returns the original result.</summary>
    Task<CheckoutResult> CheckoutCartAsync(Guid customerTenantId, string cartId, string requestId, string correlationId, CancellationToken ct);

    Task<PatchResult> PatchSubscriptionAsync(Guid customerTenantId, string subscriptionId, JsonObject resource, string requestId, string correlationId, CancellationToken ct);

    /// <summary>PROV-AUTO-02: the cart a purchase created, to tell an already submitted ("Ordered") cart from an active one. Null when it no longer exists.</summary>
    Task<PcCart?> GetCartAsync(Guid customerTenantId, string cartId, string correlationId, CancellationToken ct);

    /// <summary>PROV-AUTO-02: the customer's orders, to find a purchase Partner Center already holds before buying again.</summary>
    IAsyncEnumerable<PcOrder> GetOrdersAsync(Guid customerTenantId, string correlationId, CancellationToken ct);
}

public sealed record CartLine(string CatalogItemId, int Quantity, string TermDuration, string BillingCycle);

/// <param name="ErrorCode">PROV-AVAIL-01: <c>orderErrors[0].code</c>, kept apart from the message so callers can tell errors apart.</param>
/// <param name="ErrorDescription">PROV-AVAIL-01: <c>orderErrors[0].description</c>.</param>
public sealed record CheckoutResult(string? OrderId, string? SubscriptionId, string? Error, string? ErrorCode = null, string? ErrorDescription = null);

/// <summary>202 means Partner Center accepted the change and completes it asynchronously.</summary>
public sealed record PatchResult(bool Accepted202, JsonObject? Resource);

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

    public IAsyncEnumerable<PcSku> GetSkusAsync(string productId, string country, string correlationId, CancellationToken ct) =>
        PageAsync<PcSku>($"products/{Uri.EscapeDataString(productId)}/skus?country={Uri.EscapeDataString(country)}", correlationId, ct);

    public IAsyncEnumerable<PcAvailability> GetAvailabilitiesAsync(string productId, string skuId, string country, string correlationId, CancellationToken ct) =>
        PageAsync<PcAvailability>($"products/{Uri.EscapeDataString(productId)}/skus/{Uri.EscapeDataString(skuId)}/availabilities?country={Uri.EscapeDataString(country)}", correlationId, ct);

    public IAsyncEnumerable<PcInvoice> GetInvoicesAsync(string correlationId, CancellationToken ct) =>
        PageAsync<PcInvoice>("invoices", correlationId, ct);

    public async Task<PcCustomer?> GetCustomerAsync(Guid customerTenantId, string correlationId, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Get, $"customers/{customerTenantId}", correlationId, null);
        using var response = await SendOrThrowAsync(request, ct);
        return await response.Content.ReadFromJsonAsync<PcCustomer>(Json, ct);
    }

    public async Task<JsonObject> GetSubscriptionResourceAsync(Guid customerTenantId, string subscriptionId, string correlationId, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Get, $"customers/{customerTenantId}/subscriptions/{Uri.EscapeDataString(subscriptionId)}", correlationId, null);
        using var response = await SendOrThrowAsync(request, ct);
        return (await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct))!;
    }

    public async Task<PcCart> CreateCartAsync(Guid customerTenantId, CartLine line, bool partnerOnRecordAttestationAccepted, string requestId, string correlationId, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["partnerOnRecordAttestationAccepted"] = partnerOnRecordAttestationAccepted,
            ["lineItems"] = new JsonArray(new JsonObject
            {
                ["id"] = 0,
                ["catalogItemId"] = line.CatalogItemId,
                ["quantity"] = line.Quantity,
                ["termDuration"] = line.TermDuration,
                ["billingCycle"] = line.BillingCycle,
            }),
        };
        using var request = Build(HttpMethod.Post, $"customers/{customerTenantId}/carts", correlationId, requestId, body);
        using var response = await SendOrThrowAsync(request, ct);
        return PcCart.Parse(await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct))
            ?? throw new InvalidOperationException("Partner Center created a cart without an ID.");
    }

    public async Task<CheckoutResult> CheckoutCartAsync(Guid customerTenantId, string cartId, string requestId, string correlationId, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Post, $"customers/{customerTenantId}/carts/{Uri.EscapeDataString(cartId)}/checkout", correlationId, requestId, new JsonObject());
        using var response = await SendOrThrowAsync(request, ct);
        var result = (await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct))!;
        var order = result["orders"]?.AsArray().FirstOrDefault()?.AsObject();
        var error = result["orderErrors"]?.AsArray().FirstOrDefault();
        return new CheckoutResult(
            order?["id"]?.GetValue<string>(),
            // Subscription IDs may be missing while provisioning is asynchronous.
            order?["lineItems"]?.AsArray().FirstOrDefault()?["subscriptionId"]?.GetValue<string>(),
            error is null ? null : $"{error["code"]}: {error["description"]}",
            error?["code"] is JsonValue code ? (code.TryGetValue<string>(out var text) ? text : code.ToJsonString()) : null,
            error?["description"] is JsonValue description && description.TryGetValue<string>(out var descriptionText) ? descriptionText : null);
    }

    public async Task<PcCart?> GetCartAsync(Guid customerTenantId, string cartId, string correlationId, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Get, $"customers/{customerTenantId}/carts/{Uri.EscapeDataString(cartId)}", correlationId, null);
        try
        {
            using var response = await SendOrThrowAsync(request, ct);
            return PcCart.Parse(await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct));
        }
        catch (PartnerCenterException ex) when (ex.StatusCode == 404)
        {
            return null;
        }
    }

    public IAsyncEnumerable<PcOrder> GetOrdersAsync(Guid customerTenantId, string correlationId, CancellationToken ct) =>
        PageAsync<PcOrder>($"customers/{customerTenantId}/orders", correlationId, ct);

    public async Task<PatchResult> PatchSubscriptionAsync(Guid customerTenantId, string subscriptionId, JsonObject resource, string requestId, string correlationId, CancellationToken ct)
    {
        using var request = Build(HttpMethod.Patch, $"customers/{customerTenantId}/subscriptions/{Uri.EscapeDataString(subscriptionId)}", correlationId, requestId, resource);
        using var response = await SendOrThrowAsync(request, ct);
        var body = response.Content.Headers.ContentLength is 0 ? null : await response.Content.ReadFromJsonAsync<JsonObject>(Json, ct);
        return new PatchResult(response.StatusCode == HttpStatusCode.Accepted, body);
    }

    private static HttpRequestMessage Build(HttpMethod method, string uri, string correlationId, string? stableRequestId, JsonNode? body = null)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add(PartnerCenterAuthHandler.CorrelationIdHeader, correlationId);
        if (stableRequestId is not null)
        {
            request.Options.Set(PartnerCenterRequest.StableRequestId, stableRequestId);
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }
        return request;
    }

    private async Task<HttpResponseMessage> SendOrThrowAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            using (response)
            {
                throw await ToExceptionAsync(request, response, ct);
            }
        }
        return response;
    }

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
            (int)response.StatusCode, error?.Code, requestId, error?.Description);
    }
}
