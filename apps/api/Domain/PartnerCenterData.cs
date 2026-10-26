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
