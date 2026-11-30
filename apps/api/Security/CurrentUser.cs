using System.Security.Claims;

namespace CspCommerce.Api.Security;

/// <summary>Partner-side application roles, issued by Microsoft Entra ID as app roles in the <c>roles</c> claim.</summary>
public static class PartnerRoles
{
    public const string PlatformAdmin = "PlatformAdmin";
    public const string PartnerOperator = "PartnerOperator";
    public const string FinanceAnalyst = "FinanceAnalyst";

    public static readonly string[] All = [PlatformAdmin, PartnerOperator, FinanceAnalyst];
}

public static class Policies
{
    public const string PartnerStaff = nameof(PartnerStaff);
    public const string ManageOrganizations = nameof(ManageOrganizations);
    public const string PlatformAdmin = nameof(PlatformAdmin);
    public const string ManageCatalog = nameof(ManageCatalog);
    public const string ManageFinance = nameof(ManageFinance);

    /// <summary>LICENSE-INSIGHT-01 (phase 2): Global Administrator of a customer tenant (claim <c>wids</c>), never partner staff.</summary>
    public const string CustomerGlobalAdmin = nameof(CustomerGlobalAdmin);
}

public interface ICurrentUser
{
    /// <summary>Entra object ID of the caller, or null for anonymous/system work.</summary>
    Guid? ObjectId { get; }

    /// <summary>Partner staff see all organizations; customers only those they are members of.</summary>
    bool IsPartnerStaff { get; }

    /// <summary>Entra tenant of the caller (tid). Null for system work.</summary>
    Guid? TenantId { get; }

    /// <summary>True for the partner's own tenant (and system work); false for customer tenants.</summary>
    bool IsHomeTenant { get; }

    string? CorrelationId { get; }

    /// <summary>
    /// Background work (sync, reconciliation, provisioning). Explicitly exempt from PostgreSQL Row-Level Security
    /// (<c>app.is_system</c>), like partner staff; see <see cref="Persistence.RowLevelSecurity"/>.
    /// </summary>
    bool IsSystem => false;
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor, Microsoft.Extensions.Options.IOptions<EntraIdOptions> entra) : ICurrentUser
{
    public const string ObjectIdClaim = "oid";
    public const string TenantIdClaim = "tid";

    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public Guid? ObjectId =>
        Guid.TryParse(Principal?.FindFirstValue(ObjectIdClaim), out var oid) ? oid : null;

    public Guid? TenantId =>
        Guid.TryParse(Principal?.FindFirstValue(TenantIdClaim), out var tid) ? tid : null;

    // Fail closed (Diagnóstico P0-05): an authenticated caller without a tid claim is never the partner's tenant, so a
    // future authentication scheme (API key, B2C, service token) cannot turn its users into partner staff.
    public bool IsHomeTenant =>
        TenantId is { } tid && string.Equals(tid.ToString(), entra.Value.TenantId, StringComparison.OrdinalIgnoreCase);

    public bool IsPartnerStaff =>
        IsHomeTenant && Principal is { } p && PartnerRoles.All.Any(p.IsInRole);

    public string? CorrelationId =>
        accessor.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] as string;
}

/// <summary>Identity for background jobs (sync, reconciliation). Sees all tenants; audit entries record a null actor.</summary>
public sealed class SystemActor(string? correlationId = null) : ICurrentUser
{
    public Guid? ObjectId => null;
    public bool IsPartnerStaff => true;
    public Guid? TenantId => null;
    public bool IsHomeTenant => true;
    public bool IsSystem => true;
    public string? CorrelationId { get; } = correlationId;
}
