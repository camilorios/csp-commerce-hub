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
}

public interface ICurrentUser
{
    /// <summary>Entra object ID of the caller, or null for anonymous/system work.</summary>
    Guid? ObjectId { get; }

    /// <summary>Partner staff see all organizations; customers only those they are members of.</summary>
    bool IsPartnerStaff { get; }

    string? CorrelationId { get; }
}

public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public const string ObjectIdClaim = "oid";

    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public Guid? ObjectId =>
        Guid.TryParse(Principal?.FindFirstValue(ObjectIdClaim), out var oid) ? oid : null;

    public bool IsPartnerStaff =>
        Principal is { } p && PartnerRoles.All.Any(p.IsInRole);

    public string? CorrelationId =>
        accessor.HttpContext?.Items[CorrelationIdMiddleware.ItemKey] as string;
}

/// <summary>Identity for background jobs (sync, reconciliation). Sees all tenants; audit entries record a null actor.</summary>
public sealed class SystemActor(string? correlationId = null) : ICurrentUser
{
    public Guid? ObjectId => null;
    public bool IsPartnerStaff => true;
    public string? CorrelationId { get; } = correlationId;
}
