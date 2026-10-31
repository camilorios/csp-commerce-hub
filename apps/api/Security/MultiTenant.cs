using System.Security.Claims;
using CspCommerce.Api.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Security;

/// <summary>
/// Entra tenants whose users may sign in: the partner's own tenant plus every customer tenant synced from
/// Partner Center. Cached and refreshed periodically so token validation does not hit the database per request.
/// </summary>
public interface ICustomerTenantDirectory
{
    bool IsCustomerTenant(Guid tenantId);
}

public sealed class CustomerTenantDirectory(IServiceScopeFactory scopes, TimeProvider clock) : ICustomerTenantDirectory
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);
    private readonly Lock _gate = new();
    private HashSet<Guid> _tenants = [];
    private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;

    public bool IsCustomerTenant(Guid tenantId)
    {
        if (clock.GetUtcNow() - _loadedAt > Ttl)
        {
            lock (_gate)
            {
                if (clock.GetUtcNow() - _loadedAt > Ttl)
                {
                    using var scope = scopes.CreateScope();
                    var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                    using var db = new AppDbContext(options, new SystemActor(), clock);
                    _tenants = db.Organizations.AsNoTracking()
                        .Where(o => o.PartnerCenterTenantId != null)
                        .Select(o => o.PartnerCenterTenantId!.Value)
                        .ToHashSet();
                    _loadedAt = clock.GetUtcNow();
                }
            }
        }
        return _tenants.Contains(tenantId);
    }
}

public static class EntraIssuer
{
    /// <summary>
    /// Accepts only v2 issuers of the form "{instance}{tenantId}/v2.0" for the partner tenant or a known customer
    /// tenant. Anything else (other organizations, malformed issuers) is rejected.
    /// </summary>
    public static bool IsAllowed(string issuer, EntraIdOptions options, ICustomerTenantDirectory customers)
    {
        var prefix = options.Instance.TrimEnd('/') + "/";
        if (!issuer.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !issuer.EndsWith("/v2.0", StringComparison.Ordinal))
        {
            return false;
        }
        var tenantPart = issuer[prefix.Length..^"/v2.0".Length];
        if (!Guid.TryParse(tenantPart, out var tenantId))
        {
            return false;
        }
        return string.Equals(tenantId.ToString(), options.TenantId, StringComparison.OrdinalIgnoreCase)
            || (options.AllowCustomerTenants && customers.IsCustomerTenant(tenantId));
    }
}

/// <summary>
/// Partner app roles are only trusted from the partner's own tenant. A customer's administrator could otherwise
/// assign themselves "PlatformAdmin" on the enterprise application in their own tenant.
/// </summary>
public sealed class PartnerRoleClaimsTransformation(IOptions<EntraIdOptions> options) : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        var home = options.Value.TenantId;
        foreach (var identity in principal.Identities)
        {
            // Fail closed (Diagnóstico P0-05): roles only count for authenticated identities of the home tenant; one
            // without a tid claim (e.g. a future scheme) never keeps partner roles.
            var tid = identity.FindFirst(HttpCurrentUser.TenantIdClaim)?.Value;
            if (identity.IsAuthenticated && !string.Equals(tid, home, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var role in identity.FindAll(identity.RoleClaimType).ToList())
                {
                    identity.RemoveClaim(role);
                }
            }
        }
        return Task.FromResult(principal);
    }
}
