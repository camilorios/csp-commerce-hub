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

    /// <summary>
    /// The periodic sync with Partner Center (scheduled or started from the console): a change detected outside the portal,
    /// or the confirmation of a write the portal sent itself.
    /// </summary>
    PartnerCenterSync,

    /// <summary>CHANGELOG-APPLIED-01: the read of the subscription right after the write (same provisioning run).</summary>
    ProvisioningReadBack,

    /// <summary>CHANGELOG-APPLIED-01: the reconciler of pending writes (reads with backoff for up to PendingMaxAge).</summary>
    PendingReconciler,

    /// <summary>CHANGELOG-APPLIED-01: the customer's "Actualizar" in "Mis suscripciones" (a sync of their organization).</summary>
    CustomerRefresh,
}

public enum ChangeAction
{
    Purchase,
    Increase,
    Decrease,
    Cancellation,

    /// <summary>Detected by a sync: the subscription's status changed (e.g. suspended, deleted) in Partner Center.</summary>
    StatusChange,

    /// <summary>PLAN-TAGS-01: a managed-services plan started from (or was written as) a customer tag in Partner Center.</summary>
    PlanTagAdded,

    /// <summary>PLAN-TAGS-01: a managed-services plan's tag disappeared from the customer in Partner Center (or must be removed).</summary>
    PlanTagRemoved,
}

/// <summary>
/// The step of a change each row records. A portal write is three rows of the same order: <see cref="Requested"/> (who asked,
/// from where), <see cref="Sent"/> (the write sent to Microsoft, with its MS-RequestId) and then exactly one of
/// <see cref="Applied"/> (a read of Microsoft shows the requested result) or <see cref="NotConfirmed"/> (it did not within the
/// reconciler's window); or a single <see cref="Failed"/>, <see cref="Rejected"/> or <see cref="Withdrawn"/>. Stored as text, so
/// new values need no migration.
/// </summary>
public enum ChangeResult
{
    /// <summary>Before CHANGELOG-APPLIED-01: requested, or accepted by Partner Center and not reflected yet. No longer written.</summary>
    Pending,

    /// <summary>Before CHANGELOG-APPLIED-01: a write answered by Partner Center, or a change detected by a sync. No longer written.</summary>
    Succeeded,

    /// <summary>The write failed or its outcome is unknown (needs reconciliation): shown as "Error".</summary>
    Failed,

    /// <summary>
    /// QTY-REJECT-01: the request was rejected (by the partner or by a customer admin) before anything was sent to Partner
    /// Center. The subscription did not change: quantity and status before and after are the same.
    /// </summary>
    Rejected,

    /// <summary>QTY-REJECT-01: the requester withdrew the request before it was applied; the subscription did not change.</summary>
    Withdrawn,

    /// <summary>CHANGELOG-APPLIED-01: the request as the user made it ("Solicitado"): the requested quantity, IP and user agent.</summary>
    Requested,

    /// <summary>CHANGELOG-APPLIED-01: the write was sent to Microsoft and answered (200 or 202); its result is not confirmed yet.</summary>
    Sent,

    /// <summary>CHANGELOG-APPLIED-01: a read of Microsoft shows the requested result. Written once per operation.</summary>
    Applied,

    /// <summary>CHANGELOG-APPLIED-01: the reconciler's window ended without Microsoft showing the result. Written once per operation.</summary>
    NotConfirmed,

    /// <summary>CHANGELOG-APPLIED-01: a sync found the subscription changed in Microsoft by something other than the portal.</summary>
    Detected,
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

    /// <summary>
    /// CHANGELOG-APPLIED-01: unique when set, so a step that must be recorded once per provisioning operation ("Aplicado",
    /// "No confirmado") is inserted once even when several processes or replicas confirm it at the same time.
    /// </summary>
    public string? IdempotencyKey { get; set; }
}
