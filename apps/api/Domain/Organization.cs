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
