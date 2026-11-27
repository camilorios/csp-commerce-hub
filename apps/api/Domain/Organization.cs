namespace CspCommerce.Api.Domain;

public enum OrganizationStatus
{
    Active,
    Suspended,
}

/// <summary>A CSP customer organization. It is the tenant boundary for customer-scoped data.</summary>
public class Organization : Entity
{
    public const int NameMaxLength = 200;

    public required string Name { get; set; }

    /// <summary>ISO 3166-1 alpha-2 country code.</summary>
    public required string CountryCode { get; set; }

    /// <summary>Microsoft Entra tenant ID of the customer in Partner Center. Null until linked.</summary>
    public Guid? PartnerCenterTenantId { get; set; }

    public OrganizationStatus Status { get; set; } = OrganizationStatus.Active;

    public const int SuspensionReasonMaxLength = 500;

    /// <summary>
    /// PORTAL-SS-ADMIN-01: when the partner suspended the customer's self-service portal ("Suspender" in the console). Set
    /// together with <see cref="Status"/> = Suspended and cleared on reactivation; the audit log keeps the history.
    /// </summary>
    public DateTimeOffset? SuspendedAt { get; set; }

    /// <summary>PORTAL-SS-ADMIN-01: Entra object ID of the partner user who suspended the portal.</summary>
    public Guid? SuspendedBy { get; set; }

    /// <summary>PORTAL-SS-ADMIN-01: why the partner suspended the portal (free text, partner only; never shown to the customer).</summary>
    public string? SuspensionReason { get; set; }

    /// <summary>
    /// PLAN-TAGS-01: the customer's tags in Partner Center as the last customer sync read them, one per line; null when the
    /// sync could not read them (then nothing is reconciled). Partner data: never shown to the customer.
    /// </summary>
    public string? PartnerCenterTags { get; set; }

    /// <summary>PLAN-TAGS-01: when a sync last found <see cref="PartnerCenterTags"/> different (only real changes are written and audited).</summary>
    public DateTimeOffset? PartnerCenterTagsChangedAt { get; set; }

    public List<OrganizationMembership> Memberships { get; set; } = [];
}

public enum OrganizationRole
{
    CustomerUser,
    CustomerAdmin,
}

/// <summary>How a membership came to be (ACCESS-AUTO-01).</summary>
public enum MembershipOrigin
{
    /// <summary>Assigned by the partner (before ACCESS-AUTO-01, or the partner's own staff through the API).</summary>
    Manual,

    /// <summary>
    /// Created just in time because the user signed in from their organization's own tenant with the Entra role Global
    /// Administrator active in the token (claim <c>wids</c>). Re-evaluated on every session.
    /// </summary>
    AutoGlobalAdmin,
}

/// <summary>
/// Grants a Microsoft Entra user (by object ID) access to one organization. For users of customer tenants the rule of
/// ACCESS-AUTO-01 decides on every session (see <see cref="Security.CustomerAccessService"/>): a membership that no longer
/// meets it is soft deleted, with <see cref="RevokedReason"/>.
/// </summary>
public class OrganizationMembership : Entity
{
    public Guid OrganizationId { get; set; }
    public Organization? Organization { get; set; }

    /// <summary>Entra ID object ID (<c>oid</c> claim) of the user.</summary>
    public Guid UserObjectId { get; set; }

    public OrganizationRole Role { get; set; }

    public const int EmailMaxLength = 256;

    /// <summary>
    /// Address for notifications: the email (or UPN) the member last signed in with, or the one in their approved access
    /// request. Null until known; members without it get no email.
    /// </summary>
    public string? Email { get; set; }

    /// <summary>ACCESS-AUTO-01: who created the membership; existing rows were migrated as <see cref="MembershipOrigin.Manual"/>.</summary>
    public MembershipOrigin Origin { get; set; } = MembershipOrigin.Manual;

    /// <summary>ACCESS-AUTO-01: last time the rule was evaluated for this user (refreshed at most every few minutes). Bookkeeping: not audited.</summary>
    public DateTimeOffset? LastSignInAt { get; set; }

    /// <summary>ACCESS-AUTO-01: whether the last token carried the Global Administrator role; null before the first evaluation or without <c>wids</c>.</summary>
    public bool? IsGlobalAdmin { get; set; }

    public const int RevokedReasonMaxLength = 32;

    /// <summary>ACCESS-AUTO-01: why the rule removed the membership (a <see cref="Security.CustomerAccessReason"/>); null while active.</summary>
    public string? RevokedReason { get; set; }
}

/// <summary>Append-only record of a change to a sensitive entity. Stores property names only, never values, to avoid persisting PII.</summary>
public class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public Guid? ActorObjectId { get; set; }
    public required string Action { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public string? ChangedProperties { get; set; }
    public string? CorrelationId { get; set; }

    /// <summary>ACCESS-AUTO-01: Entra tenant (tid) of the user for automatic access grants and revocations; null otherwise.</summary>
    public Guid? TenantId { get; set; }

    public const int ReasonMaxLength = 32;

    /// <summary>ACCESS-AUTO-01: rule outcome behind an automatic grant or revocation (a <see cref="Security.CustomerAccessReason"/>).</summary>
    public string? Reason { get; set; }
}
