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

public sealed record PcAvailability(string Id, string? CatalogItemId, bool IsPurchasable, IReadOnlyList<PcTerm>? Terms);

public sealed record PcProduct(string Id, string? Title, string? Description, PcProductType? ProductType, string? PublisherName);

/// <summary>Partner Center error body (<c>code</c>, <c>description</c>).</summary>
public sealed record PcError(int? Code, string? Description);

public sealed class PartnerCenterException(string message, int statusCode, int? errorCode, string requestId)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public int? ErrorCode { get; } = errorCode;
    public string RequestId { get; } = requestId;
}

/// <summary>A cart (<c>GET /v1/customers/{id}/carts/{cartId}</c>). Status is "Active" (can be checked out) or "Ordered" (already submitted).</summary>
public sealed record PcCart(string Id, string? Status, DateTimeOffset? CreationTimestamp, DateTimeOffset? ExpirationTimestamp);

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
