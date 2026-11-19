namespace CspCommerce.Api.Domain;

/// <summary>MANAGED-02: where an enrollment is in its life.</summary>
public enum ManagedPlanEnrollmentStatus
{
    /// <summary>
    /// Reserved by a submitted order that is still in progress (review, approval, provisioning). Never charged. It holds
    /// the service line in the database (unique index), so two orders cannot take the same line at once; it is released
    /// when its order ends without delivering (rejected, cancelled or provisioning failed).
    /// </summary>
    Requested,

    /// <summary>A plan delivered before MANAGED-02 (backfill): not charged until the partner confirms it (decision D2).</summary>
    PendingConfirmation,

    /// <summary>Delivered and charged in every statement whose period overlaps [StartsAt, EndsAt].</summary>
    Active,

    /// <summary>Released or discarded without ever being charged (a reservation whose order ended, or an unconfirmed backfill).</summary>
    Ended,
}

/// <summary>MANAGED-02: how an enrollment was created.</summary>
public enum ManagedPlanEnrollmentOrigin
{
    /// <summary>An order of the portal (reserved at submission, activated when provisioning succeeds).</summary>
    Purchase,

    /// <summary>Created by the ManagedEnrollments01 migration from a plan delivered before MANAGED-02.</summary>
    Backfill,

    /// <summary>
    /// PLAN-TAGS-01: created by the customer sync from a «&lt;Tecnología&gt; = &lt;Plan&gt;» tag of the customer in Partner Center
    /// with no plan in the Hub. Pending the partner's confirmation (never charged before it), like a backfilled plan.
    /// </summary>
    PartnerCenterTag,
}

/// <summary>
/// MANAGED-02: a customer's managed-services plan of one service line, with the percentage and base frozen when it was
/// bought (never the catalog's current values), its start and its end. At most one enrollment per organization and service
/// line is open (Requested, PendingConfirmation or Active without an end date): a partial unique index enforces it.
/// </summary>
public class ManagedPlanEnrollment : Entity
{
    public const int EndReasonMaxLength = 500;

    public Guid OrganizationId { get; set; }
    public ManagedServiceLine ServiceLine { get; set; }
    public Guid CatalogItemId { get; set; }

    /// <summary>Snapshot of the plan's name and SKU when it was bought.</summary>
    public string PlanName { get; set; } = "";
    public string? Sku { get; set; }

    /// <summary>The percentage of the statement charged (e.g. 15), frozen at purchase.</summary>
    public decimal PercentOfStatement { get; set; }

    /// <summary>The service line whose statement charges the percentage applies to, frozen at purchase.</summary>
    public ManagedServiceLine PercentBase { get; set; }

    public ManagedPlanEnrollmentStatus Status { get; set; }
    public ManagedPlanEnrollmentOrigin Origin { get; set; }

    /// <summary>First instant it is charged (a whole period: there is no prorating). For a reservation, when it was requested.</summary>
    public DateTimeOffset StartsAt { get; set; }

    /// <summary>Last instant it is charged (inclusive); null while open-ended.</summary>
    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>The order line that bought it (unique), and its order.</summary>
    public Guid? SourceOrderLineId { get; set; }
    public Guid? SourceOrderId { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }
    public Guid? ConfirmedBy { get; set; }

    /// <summary>When and by whom it was ended (scheduled or released), and why.</summary>
    public DateTimeOffset? EndedAt { get; set; }
    public Guid? EndedBy { get; set; }
    public string? EndReason { get; set; }

    /// <summary>
    /// PLAN-TAGS-01: when the Hub first saw (or wrote) this plan's tag («M365 = Enterprise») on the customer in Partner Center.
    /// Only a plan whose tag was once seen is ended when the tag disappears (a purchase whose tag is not assigned yet is not).
    /// </summary>
    public DateTimeOffset? TagSeenAt { get; set; }

    /// <summary>Holds its service line: no other plan of the line can be requested or delivered.</summary>
    public bool HoldsLine => EndsAt is null && Status is ManagedPlanEnrollmentStatus.Requested or ManagedPlanEnrollmentStatus.PendingConfirmation
        or ManagedPlanEnrollmentStatus.Active;

    /// <summary>Charged in a statement whose period is [periodStart, periodEnd] (both inclusive).</summary>
    public bool IsChargedIn(DateTimeOffset periodStart, DateTimeOffset periodEnd, bool chargeUnconfirmedBackfill) =>
        (Status == ManagedPlanEnrollmentStatus.Active ||
         (chargeUnconfirmedBackfill && Status == ManagedPlanEnrollmentStatus.PendingConfirmation && Origin == ManagedPlanEnrollmentOrigin.Backfill)) &&
        StartsAt <= periodEnd && (EndsAt is null || EndsAt >= periodStart);
}
