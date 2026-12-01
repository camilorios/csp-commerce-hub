using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Provisioning;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>
/// PROV-AUTO-03, for tests without a database: the effective write allowlist is PartnerCenter:Writes:TenantAllowlist (read
/// at each call, so a test may change the options afterwards) plus <paramref name="portalTenants"/> standing for customers
/// with an active self-service portal, honoured only with PartnerCenter:Writes:AllowActiveSelfServicePortals on.
/// </summary>
public sealed class FakeWriteAllowlist(Func<PartnerCenterWriteOptions> writes, params Guid[] portalTenants) : IPartnerCenterWriteAllowlist
{
    public FakeWriteAllowlist(IOptions<PartnerCenterOptions> options, params Guid[] portalTenants) : this(() => options.Value.Writes, portalTenants)
    {
    }

    public FakeWriteAllowlist(PartnerCenterWriteOptions options, params Guid[] portalTenants) : this(() => options, portalTenants)
    {
    }

    public int Calls { get; private set; }

    public Task<bool> IsAllowedAsync(Guid tenantId, CancellationToken ct)
    {
        Calls++;
        var w = writes();
        return Task.FromResult(w.IsTenantAllowed(tenantId) || (w.AllowActiveSelfServicePortals && portalTenants.Contains(tenantId)));
    }

    public Task<WriteAllowlistCounts> CountAsync(CancellationToken ct)
    {
        var w = writes();
        var configured = PartnerCenterWriteAllowlist.ConfiguredTenants(w);
        var portals = w.AllowActiveSelfServicePortals ? portalTenants.ToHashSet() : [];
        return Task.FromResult(new WriteAllowlistCounts(configured.Count, portals.Count, configured.Union(portals).Count()));
    }
}
