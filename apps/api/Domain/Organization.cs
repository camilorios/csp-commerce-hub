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

/// <summary>Grants a Microsoft Entra user (by object ID) access to one organization.</summary>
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
}

public enum AccessRequestStatus
{
    Pending,
    Approved,
    Rejected,
}

/// <summary>
/// Raised when a user from a customer's own Entra tenant signs in without a membership, or when any signed-in user
/// without an organization fills the "Solicitar acceso" form (Diagnóstico UX-11). Holds the minimum needed for the
/// partner to recognise the person (display name and UPN from the token) and, from the form, the company they say they
/// belong to. One per user and tenant.
/// </summary>
public class AccessRequest : Entity
{
    public const int CompanyNameMaxLength = 200;
    public const int MessageMaxLength = 1000;

    /// <summary>The organization of the requester's own tenant; null when no organization matches yet (the partner assigns it on approval).</summary>
    public Guid? OrganizationId { get; set; }
    public Guid UserObjectId { get; set; }
    public Guid TenantId { get; set; }
    public string? DisplayName { get; set; }
    public string? UserPrincipalName { get; set; }
    public AccessRequestStatus Status { get; set; } = AccessRequestStatus.Pending;
    public Guid? DecidedBy { get; set; }

    /// <summary>Company name the user typed in the request form.</summary>
    public string? RequestedCompanyName { get; set; }

    /// <summary>Optional note from the user to the partner.</summary>
    public string? Message { get; set; }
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
}
