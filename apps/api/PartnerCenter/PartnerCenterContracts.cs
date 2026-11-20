namespace CspCommerce.Api.PartnerCenter;

// Wire contracts for the Partner Center REST API (v1). Only the fields this application uses are mapped;
// unknown fields are ignored so additive API changes do not break deserialization.

public sealed record PcLink(string Uri, string? Method, IReadOnlyList<PcHeader>? Headers);

public sealed record PcHeader(string Key, string Value);

public sealed record PcLinks(PcLink? Self, PcLink? Next);

public sealed record PcCollection<T>(int TotalCount, IReadOnlyList<T> Items, PcLinks? Links);

public sealed record PcCompanyProfile(string? TenantId, string? Domain, string? CompanyName);

/// <param name="Tags">PLAN-TAGS-01: the partner's tags on the customer (Customer resource «tags»); null when the response does not carry them.</param>
public sealed record PcCustomer(string Id, PcCompanyProfile? CompanyProfile, string? RelationshipToPartner, List<string>? Tags = null);

public sealed record PcProductType(string? Id, string? DisplayName);

public sealed record PcSubscription(
    string Id,
    string? OfferId,
    string? OfferName,
    string? FriendlyName,
    PcProductType? ProductType,
    int Quantity,
    string? UnitType,
    string? Status,
    string? BillingCycle,
    string? TermDuration,
    bool AutoRenewEnabled,
    bool IsTrial,
    DateTimeOffset? EffectiveStartDate,
    DateTimeOffset? CommitmentEndDate,
    DateTimeOffset? CancellationAllowedUntilDate,
    // Partner Center order that created the subscription; matches a purchase recorded before its ID was known.
    string? OrderId = null);

public sealed record PcSku(string Id, string? Title, int MinimumQuantity, int MaximumQuantity, bool IsTrial, IReadOnlyList<string>? SupportedBillingCycles);

public sealed record PcTerm(string? Duration, string? BillingCycle, string? Description);

/// <param name="Segment">PROV-AVAIL-01: the customer segment the availability is for (commercial, education…); null when not returned.</param>
public sealed record PcAvailability(string Id, string? CatalogItemId, bool IsPurchasable, IReadOnlyList<PcTerm>? Terms, string? Segment = null);

public sealed record PcProduct(string Id, string? Title, string? Description, PcProductType? ProductType, string? PublisherName);

/// <summary>Partner Center error body (<c>code</c>, <c>description</c>).</summary>
public sealed record PcError(int? Code, string? Description);

public sealed class PartnerCenterException(string message, int statusCode, int? errorCode, string requestId, string? description = null)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public int? ErrorCode { get; } = errorCode;
    public string RequestId { get; } = requestId;

    /// <summary>PROV-AVAIL-01: Partner Center's own description of the error (body <c>description</c>), when it sent one.</summary>
    public string? Description { get; } = description;
}

/// <summary>A cart (<c>GET /v1/customers/{id}/carts/{cartId}</c>). Status is "Active" (can be checked out) or "Ordered" (already submitted).</summary>
public sealed record PcCart(string Id, string? Status, DateTimeOffset? CreationTimestamp, DateTimeOffset? ExpirationTimestamp,
    IReadOnlyList<PcCartLineItem>? LineItems = null)
{
    /// <summary>
    /// PROV-AVAIL-01: reads a cart body. Line errors (<c>lineItems[].error</c>) carry <c>errorCode</c> as a number
    /// (e.g. 400019) or as a name, depending on the error; both are kept as text.
    /// </summary>
    public static PcCart? Parse(System.Text.Json.Nodes.JsonObject? body)
    {
        if (body?["id"] is not System.Text.Json.Nodes.JsonValue idValue || !idValue.TryGetValue<string>(out var id))
        {
            return null;
        }
        static string? Text(System.Text.Json.Nodes.JsonNode? node) => node switch
        {
            System.Text.Json.Nodes.JsonValue v when v.TryGetValue<string>(out var s) => s,
            System.Text.Json.Nodes.JsonValue v when v.TryGetValue<long>(out var n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
            System.Text.Json.Nodes.JsonValue v => v.ToJsonString(),
            _ => null,
        };
        static DateTimeOffset? Date(System.Text.Json.Nodes.JsonNode? node) =>
            Text(node) is { Length: > 0 } t && DateTimeOffset.TryParse(t, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        var lines = new List<PcCartLineItem>();
        foreach (var node in body["lineItems"] as System.Text.Json.Nodes.JsonArray ?? [])
        {
            if (node is not System.Text.Json.Nodes.JsonObject line)
            {
                continue;
            }
            var error = line["error"] as System.Text.Json.Nodes.JsonObject;
            lines.Add(new PcCartLineItem(
                int.TryParse(Text(line["id"]), out var lineId) ? lineId : null,
                Text(line["catalogItemId"]),
                int.TryParse(Text(line["quantity"]), out var qty) ? qty : 0,
                error is null ? null : new PcCartLineError(Text(error["errorCode"]), Text(error["errorDescription"]))));
        }
        return new PcCart(id, Text(body["status"]), Date(body["creationTimestamp"]), Date(body["expirationTimestamp"]), lines);
    }
}

/// <summary>PROV-AVAIL-01: a cart line and the error Partner Center attached to it, if any.</summary>
public sealed record PcCartLineItem(int? Id, string? CatalogItemId, int Quantity, PcCartLineError? Error);

/// <summary>PROV-AVAIL-01: <c>lineItems[].error</c> of a cart (e.g. 400019 "Availability … was not found.").</summary>
public sealed record PcCartLineError(string? ErrorCode, string? ErrorDescription);

/// <summary>A line of a customer's order. For new commerce <c>OfferId</c> is "product:sku:availability".</summary>
public sealed record PcOrderLineItem(int LineItemNumber, string? OfferId, string? SubscriptionId, int Quantity);

/// <summary>A customer's order (<c>GET /v1/customers/{id}/orders</c>); orders can take up to 15 minutes to appear there.</summary>
public sealed record PcOrder(string Id, DateTimeOffset? CreationDate, string? Status, IReadOnlyList<PcOrderLineItem>? LineItems);

/// <summary>An invoice in <c>GET /v1/invoices</c>. Only the fields the monthly billing import needs.</summary>
public sealed record PcInvoice(
    string Id,
    DateTimeOffset? InvoiceDate,
    DateTimeOffset? BillingPeriodStartDate,
    DateTimeOffset? BillingPeriodEndDate,
    decimal? TotalCharges,
    string? CurrencyCode,
    string? InvoiceType,
    string? DocumentType);
