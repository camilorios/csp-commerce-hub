namespace CspCommerce.Api.Domain;

/// <summary>Read-only mirror of a Partner Center subscription. Partner Center is the source of truth.</summary>
public class CustomerSubscription : Entity
{
    public Guid OrganizationId { get; set; }
    public Organization? Organization { get; set; }

    /// <summary>Partner Center subscription ID (unique).</summary>
    public required string PartnerCenterSubscriptionId { get; set; }

    public string? OfferId { get; set; }
    public string? OfferName { get; set; }
    public string? FriendlyName { get; set; }
    public string? ProductType { get; set; }
    public int Quantity { get; set; }
    public string? UnitType { get; set; }
    public string? Status { get; set; }
    public string? BillingCycle { get; set; }
    public string? TermDuration { get; set; }
    public bool AutoRenewEnabled { get; set; }
    public bool IsTrial { get; set; }
    public DateTimeOffset? EffectiveStartDate { get; set; }
    public DateTimeOffset? CommitmentEndDate { get; set; }
    public DateTimeOffset? CancellationAllowedUntilDate { get; set; }

    public DateTimeOffset LastSyncedAt { get; set; }

    /// <summary>Set when a sync no longer finds the subscription in Partner Center; cleared if it reappears.</summary>
    public DateTimeOffset? MissingFromSourceSince { get; set; }

    /// <summary>
    /// Bought through the portal (SUBS-NEW-01): the order and line it came from, and when Partner Center confirmed the
    /// purchase. Null for subscriptions that were only ever mirrored from Partner Center.
    /// </summary>
    public Guid? SourceOrderId { get; set; }

    public Guid? SourceOrderLineId { get; set; }

    /// <summary>Partner Center order of the purchase; matches the subscription's <c>orderId</c> when it is listed.</summary>
    public string? PartnerCenterOrderId { get; set; }

    public DateTimeOffset? PurchasedAt { get; set; }

    /// <summary>
    /// Set when the subscription was recorded from the order data right after a successful purchase and Partner Center
    /// has not listed it yet (Microsoft can take up to 4 hours); cleared when a sync or a read finds it.
    /// </summary>
    public DateTimeOffset? PendingSourceSince { get; set; }

    /// <summary>Prefix of <see cref="PartnerCenterSubscriptionId"/> while Partner Center has not returned the real ID yet.</summary>
    public const string PlaceholderIdPrefix = "pending:";

    /// <summary>Partner Center did not return a subscription ID yet: it cannot be read or changed until it is listed.</summary>
    public bool HasPlaceholderId => PartnerCenterSubscriptionId.StartsWith(PlaceholderIdPrefix, StringComparison.Ordinal);

    /// <summary>NCE cancellation window used when Partner Center does not give <c>cancellationAllowedUntilDate</c>: 7 calendar days.</summary>
    public static readonly TimeSpan NceCancellationWindow = TimeSpan.FromHours(168);

    /// <summary>
    /// Term subscriptions (licenses) have a cancellation window; consumption offers such as Azure plan have no term.
    /// </summary>
    public bool IsTermBased => !string.IsNullOrWhiteSpace(TermDuration) &&
        !string.Equals(ProductType, "Azure", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Until when the subscription can be cancelled: Partner Center's <c>cancellationAllowedUntilDate</c> (source of
    /// truth); otherwise, for a term purchase made through the portal, the purchase time plus 168 hours. Null for offers
    /// without a term (Azure plan, which Partner Center gives no date for) or when nothing is known.
    /// </summary>
    public DateTimeOffset? CancelAllowedUntil =>
        CancellationAllowedUntilDate ?? (IsTermBased ? PurchasedAt?.Add(NceCancellationWindow) : null);
}

/// <summary>
/// Partner Center catalog entry as discovered. Kept separate from the internal marketplace catalog (Sprint 3),
/// which references these IDs but owns its own pricing and visibility.
/// </summary>
public class PartnerCenterProduct : Entity
{
    public required string ProductId { get; set; }
    public required string Country { get; set; }
    public required string TargetView { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? ProductType { get; set; }
    public string? PublisherName { get; set; }
    public DateTimeOffset LastSyncedAt { get; set; }
}

public enum SyncKind
{
    Customers,
    Subscriptions,
    Products,
}

public enum SyncStatus
{
    Pending,
    Running,
    Succeeded,
    CompletedWithErrors,
    Failed,
}

public class SyncRun : Entity
{
    public SyncKind Kind { get; set; }
    public SyncStatus Status { get; set; }
    public Guid? RequestedBy { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int ItemsRead { get; set; }
    public int ItemsCreated { get; set; }
    public int ItemsUpdated { get; set; }
    public int ItemsFailed { get; set; }

    /// <summary>API instance whose in-process queue holds this work; recovery only touches it once that instance is gone.</summary>
    public Guid? OwnerInstanceId { get; set; }

    /// <summary>Sanitized error summary: status and error codes only, never response bodies or tokens.</summary>
    public string? Error { get; set; }
}
