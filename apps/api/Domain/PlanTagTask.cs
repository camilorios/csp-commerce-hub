namespace CspCommerce.Api.Domain;

/// <summary>PLAN-TAGS-01: what a console item about a customer's plan tags asks the partner to do or know.</summary>
public enum PlanTagTaskKind
{
    /// <summary>«Asignar etiqueta X en Partner Center» (and remove the other level of the same technology): the Hub cannot write it.</summary>
    AssignTag,

    /// <summary>«Quitar etiqueta X en Partner Center»: the plan ended in the Hub and its tag is still on the customer.</summary>
    RemoveTag,

    /// <summary>Two levels of the same technology on the customer: the higher one is used.</summary>
    TierConflict,

    /// <summary>The tag's level is not the level of the plan in the Hub.</summary>
    PlanMismatch,

    /// <summary>The sync created a plan (pending confirmation) from a tag.</summary>
    EnrollmentCreated,

    /// <summary>The sync ended a plan because its tag disappeared.</summary>
    EnrollmentEnded,
}

public enum PlanTagTaskStatus
{
    Open,

    /// <summary>Marked done by the operator, or resolved by a later sync (the tag is as expected).</summary>
    Done,
}

/// <summary>
/// PLAN-TAGS-01: an item of the partner's console about the plan tags of a customer in Partner Center: a task the operator
/// does by hand («Asignar etiqueta …») or a notice of what the sync did or found. Partner data: never visible to customers.
/// At most one open item per <see cref="DedupKey"/>, so re-running the sync converges to the same items.
/// </summary>
public class PlanTagTask : Entity
{
    public const int TagMaxLength = 50;
    public const int DetailMaxLength = 500;

    public Guid OrganizationId { get; set; }
    public PlanTagTaskKind Kind { get; set; }
    public PlanTagTaskStatus Status { get; set; } = PlanTagTaskStatus.Open;
    public ManagedServiceLine ServiceLine { get; set; }

    /// <summary>The tag to assign, remove or that was found («M365 = Enterprise»).</summary>
    public string Tag { get; set; } = "";

    /// <summary>For <see cref="PlanTagTaskKind.AssignTag"/>: the other level of the same technology to remove, when present.</summary>
    public string? ReplacesTag { get; set; }

    /// <summary>Short explanation in Spanish for the console.</summary>
    public string Detail { get; set; } = "";

    public Guid? EnrollmentId { get; set; }

    /// <summary>Kind, service line and tag: unique among open items.</summary>
    public string DedupKey { get; set; } = "";

    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>The operator who marked it done; null when a sync resolved it.</summary>
    public Guid? CompletedBy { get; set; }
}
