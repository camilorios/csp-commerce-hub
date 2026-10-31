using System.Collections.Immutable;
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

/// <summary>
/// Customer tenants allowed to sign in, refreshed in the background (Diagnóstico BE-04): token validation only reads an
/// immutable snapshot, so no request ever blocks on the database or on a lock.
/// </summary>
public sealed class CustomerTenantDirectory : ICustomerTenantDirectory
{
    private ImmutableHashSet<Guid> _tenants = [];

    public bool IsCustomerTenant(Guid tenantId) => Volatile.Read(ref _tenants).Contains(tenantId);

    public void Replace(IEnumerable<Guid> tenants) => Volatile.Write(ref _tenants, tenants.ToImmutableHashSet());

    public async Task RefreshAsync(AppDbContext db, CancellationToken ct) =>
        Replace(await db.Organizations.AsNoTracking()
            .Where(o => o.PartnerCenterTenantId != null)
            .Select(o => o.PartnerCenterTenantId!.Value)
            .ToListAsync(ct));
}

/// <summary>Loads the customer tenant directory at startup and every few minutes; a customer sync also triggers it.</summary>
public sealed class CustomerTenantDirectoryRefresher(
    CustomerTenantDirectory directory, IServiceScopeFactory scopes, TimeProvider clock, ILogger<CustomerTenantDirectoryRefresher> logger)
    : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _wake = new(0);

    /// <summary>Asks for an immediate refresh, e.g. after a customer sync.</summary>
    public void RequestRefresh() => _wake.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(options, new SystemActor("tenant-directory"), clock);
                await directory.RefreshAsync(db, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep the previous snapshot; the next tick retries.
                logger.LogError(ex, "Refreshing the customer tenant directory failed");
            }
            await _wake.WaitAsync(Interval, stoppingToken);
        }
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
