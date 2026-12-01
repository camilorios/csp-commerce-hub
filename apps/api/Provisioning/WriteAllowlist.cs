using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Provisioning;

/// <summary>How many customer tenants may receive live writes, never their IDs (PC-MODE-BADGE-01, PROV-AUTO-03).</summary>
/// <param name="Configured">Distinct valid tenants of PartnerCenter:Writes:TenantAllowlist.</param>
/// <param name="ActivePortals">Distinct tenants authorized by an active self-service portal (0 when the flag is off).</param>
/// <param name="Effective">Distinct tenants of the union of both.</param>
public sealed record WriteAllowlistCounts(int Configured, int ActivePortals, int Effective);

/// <summary>
/// PROV-AUTO-03: the effective Partner Center write allowlist. A customer tenant may receive live writes when it is in
/// <c>PartnerCenter:Writes:TenantAllowlist</c>, or, with <c>PartnerCenter:Writes:AllowActiveSelfServicePortals</c> on,
/// when it belongs to an Active organization whose self-service portal is Active
/// (<see cref="SelfServicePortalEndpoints.StateOf"/>, as «Portales de autoservicio» and the license insight count it).
/// Suspending the portal removes the authorization at once (nothing is cached), unless the tenant is in the variable.
/// This only widens <em>who</em> is allowlisted: every other live-write safeguard of <see cref="ProvisioningGate"/>
/// still applies.
/// </summary>
public interface IPartnerCenterWriteAllowlist
{
    /// <summary>Whether <paramref name="tenantId"/> is on the effective allowlist (the variable first, then the database).</summary>
    Task<bool> IsAllowedAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Counts for the console's write-mode badge.</summary>
    Task<WriteAllowlistCounts> CountAsync(CancellationToken ct);
}

/// <summary>
/// Reads the organizations through its own <see cref="AppDbContext"/> as <see cref="SystemActor"/> (platform context,
/// exempt from Row-Level Security like the background workers), so the answer is the same whether a customer's request,
/// a partner's request or the provisioning worker asks; it only ever reads tenant IDs, status and membership counts.
/// </summary>
public sealed class PartnerCenterWriteAllowlist(IOptions<PartnerCenterOptions> options, IServiceScopeFactory scopes, TimeProvider clock)
    : IPartnerCenterWriteAllowlist
{
    public async Task<bool> IsAllowedAsync(Guid tenantId, CancellationToken ct)
    {
        var writes = options.Value.Writes;
        if (writes.IsTenantAllowed(tenantId))
        {
            return true;
        }
        if (!writes.AllowActiveSelfServicePortals || tenantId == Guid.Empty)
        {
            return false;
        }
        using var scope = scopes.CreateScope();
        await using var db = new AppDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new SystemActor("write-allowlist"), clock);
        return (await ActivePortalTenantsAsync(db, tenantId, ct)).Contains(tenantId);
    }

    public async Task<WriteAllowlistCounts> CountAsync(CancellationToken ct)
    {
        var writes = options.Value.Writes;
        var configured = ConfiguredTenants(writes);
        if (!writes.AllowActiveSelfServicePortals)
        {
            return new WriteAllowlistCounts(configured.Count, 0, configured.Count);
        }
        using var scope = scopes.CreateScope();
        await using var db = new AppDbContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new SystemActor("write-allowlist"), clock);
        var portals = await ActivePortalTenantsAsync(db, null, ct);
        return new WriteAllowlistCounts(configured.Count, portals.Count, configured.Union(portals).Count());
    }

    /// <summary>Distinct valid tenant GUIDs of PartnerCenter:Writes:TenantAllowlist.</summary>
    public static HashSet<Guid> ConfiguredTenants(PartnerCenterWriteOptions writes) =>
        (writes.TenantAllowlist ?? []).Select(t => Guid.TryParse(t, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();

    /// <summary>
    /// Tenants of Active organizations whose self-service portal is Active (at least one access ever registered, the
    /// organization not suspended), optionally only <paramref name="tenantId"/>. The caller decides the actor of
    /// <paramref name="db"/>; the service uses <see cref="SystemActor"/>.
    /// </summary>
    public static async Task<HashSet<Guid>> ActivePortalTenantsAsync(AppDbContext db, Guid? tenantId, CancellationToken ct)
    {
        var query = db.Organizations.AsNoTracking().Where(o => o.Status == OrganizationStatus.Active && o.PartnerCenterTenantId != null);
        if (tenantId is { } only)
        {
            query = query.Where(o => o.PartnerCenterTenantId == only);
        }
        var organizations = await query.Select(o => new { o.Id, o.Status, Tenant = o.PartnerCenterTenantId!.Value }).ToListAsync(ct);
        if (organizations.Count == 0)
        {
            return [];
        }
        var stats = await SelfServicePortalEndpoints.LoadStatsAsync(db, organizations.Select(o => o.Id).ToList(), ct);
        return organizations
            .Where(o => SelfServicePortalEndpoints.StateOf(o.Status, stats.GetValueOrDefault(o.Id)?.Total ?? 0) == SelfServicePortalState.Active)
            .Select(o => o.Tenant)
            .ToHashSet();
    }
}
