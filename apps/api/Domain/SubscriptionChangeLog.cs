namespace CspCommerce.Api.Domain;

/// <summary>Who made a subscription change, as recorded in the change log (SYNC-ONLINE-01).</summary>
public enum ChangeActorRole
{
    /// <summary>A user of the customer's organization (customer user or customer admin).</summary>
    Customer,

    /// <summary>Partner staff with the PartnerOperator role.</summary>
    Operator,

    /// <summary>Partner staff with the PlatformAdmin role.</summary>
    Admin,

    /// <summary>Background work (provisioning worker, sync).</summary>
    System,
}

/// <summary>Where a subscription change came from.</summary>
public enum ChangeSource
{
    /// <summary>The customer's self-service portal ("Mis suscripciones", cart).</summary>
    SelfServicePortal,

    /// <summary>The partner's admin console (manual provisioning, approvals).</summary>
    AdminConsole,

    /// <summary>Automatic provisioning after the partner's approval (PROV-AUTO-01).</summary>
    AutoProvisioning,

    /// <summary>Detected by a sync with Partner Center: the subscription changed outside the portal.</summary>
    PartnerCenterSync,
}

public enum ChangeAction
{
    Purchase,
    Increase,
    Decrease,
    Cancellation,

    /// <summary>Detected by a sync: the subscription's status changed (e.g. suspended, deleted) in Partner Center.</summary>
    StatusChange,
}

public enum ChangeResult
{
    /// <summary>Requested (waiting for approval or for Partner Center), or accepted by Partner Center and not reflected yet.</summary>
    Pending,
    Succeeded,
    Failed,
}

/// <summary>
/// SYNC-ONLINE-01: append-only log of every change to a customer's subscriptions: requested in the portal, applied (or
/// refused) in Partner Center, or detected by a sync. Rows are only ever inserted: the API has no update or delete for
/// them and, in PostgreSQL, a trigger rejects UPDATE and DELETE. It does not derive from <see cref="Entity"/> (no soft
/// delete, no concurrency stamp) and is not audited again in <c>audit_entries</c>.
/// </summary>
public class SubscriptionChangeLogEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>UTC moment of the change; <see cref="OccurredAtMs"/> is the same moment in Unix ms (portable filtering and sorting).</summary>
    public DateTimeOffset OccurredAt { get; set; }

    public long OccurredAtMs { get; set; }

    public Guid OrganizationId { get; set; }
    public string? OrganizationName { get; set; }

    /// <summary>The customer's Entra tenant (Partner Center customer ID).</summary>
    public Guid? CustomerTenantId { get; set; }

    public Guid? ActorObjectId { get; set; }
    public string? ActorName { get; set; }

    /// <summary>UPN or email of the user, when the token carries it.</summary>
    public string? ActorUpn { get; set; }

    public ChangeActorRole ActorRole { get; set; }
    public ChangeSource Source { get; set; }
    public ChangeAction Action { get; set; }

    public Guid? SubscriptionId { get; set; }
    public string? PartnerCenterSubscriptionId { get; set; }
    public string? ProductName { get; set; }
    public int? QuantityBefore { get; set; }
    public int? QuantityAfter { get; set; }
    public string? StatusBefore { get; set; }
    public string? StatusAfter { get; set; }

    public ChangeResult Result { get; set; }

    /// <summary>Stable code of a failure or a hold (e.g. subscription-quantity-window-closed, provisioning-tenant-not-allowed).</summary>
    public string? ResultCode { get; set; }

    /// <summary>Short, sanitized detail (status and error codes only, never response bodies or tokens).</summary>
    public string? Detail { get; set; }

    /// <summary>MS-RequestId sent to Partner Center for the write, when there was one.</summary>
    public string? PartnerCenterRequestId { get; set; }

    public Guid? OrderId { get; set; }
    public string? OrderNumber { get; set; }
    public string? CorrelationId { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
}
