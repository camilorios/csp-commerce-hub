namespace CspCommerce.Api.Domain;

/// <summary>
/// GDAP-01: a granular delegated admin relationship (GDAP) between the partner and a customer tenant, as Microsoft Graph
/// returns it (<c>tenantRelationships/delegatedAdminRelationships</c>). Read-only mirror refreshed by the daily customer
/// sync; the customer's state is computed from these rows at read time (<see cref="Gdap.GdapCalculator"/>).
/// </summary>
public class GdapRelationship : Entity
{
    public const int GraphIdMaxLength = 128;
    public const int DisplayNameMaxLength = 256;
    public const int StatusMaxLength = 32;
    public const int DurationMaxLength = 32;

    /// <summary>Microsoft Graph relationship ID (unique).</summary>
    public required string GraphId { get; set; }

    /// <summary>Customer tenant (Entra ID) of the relationship.</summary>
    public Guid CustomerTenantId { get; set; }

    /// <summary>The Hub organization of <see cref="CustomerTenantId"/>, when it exists; set on every read.</summary>
    public Guid? OrganizationId { get; set; }

    public string? DisplayName { get; set; }

    /// <summary>Graph status in lower case: active, expiring, approvalpending, approved, activating, created, expired, terminated…</summary>
    public required string Status { get; set; }

    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }

    /// <summary>ISO 8601 duration of the automatic extension ("P180D"); null or "PT0S" when it does not extend.</summary>
    public string? AutoExtendDuration { get; set; }

    /// <summary>Last read that returned this relationship. Bookkeeping: changing only this (and <see cref="LastReadId"/>) is not audited.</summary>
    public DateTimeOffset LastSyncedAt { get; set; }

    /// <summary>The <see cref="GdapRead"/> that last returned this relationship; only those of the last good read count.</summary>
    public Guid LastReadId { get; set; }
}

/// <summary>GDAP-01: one read of the GDAP relationships in Microsoft Graph (successful or not).</summary>
public class GdapRead : Entity
{
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset CompletedAt { get; set; }
    public bool Succeeded { get; set; }
    public int RelationshipsRead { get; set; }
    public int CustomersRead { get; set; }

    /// <summary>Sanitized failure: HTTP status and Graph error code only, never response bodies or tokens.</summary>
    public string? Error { get; set; }
}

/// <summary>GDAP-01: the customer's administration relationship with the partner, summarized (portal-soporte «GdapCalculo»).</summary>
public enum GdapState
{
    /// <summary>The partner can administer the tenant today.</summary>
    Active,

    /// <summary>Active, ends within <c>Gdap:ExpiringDays</c> and does not extend automatically.</summary>
    Expiring,

    /// <summary>A request waits for the customer's global admin (approvalPending, approved, activating).</summary>
    Pending,

    /// <summary>Had a relationship that is no longer active.</summary>
    Expired,

    /// <summary>No relationship at all (a "created" one not yet sent to the customer does not count).</summary>
    None,

    /// <summary>No reliable recent read of Microsoft Graph (or the customer has no tenant linked).</summary>
    Unverified,
}
