using CspCommerce.Api.Persistence;
using CspCommerce.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Gdap;

/// <summary>
/// ADMIN-SUP-01 + GDAP-01: the support dashboard's GDAP column, read from the GDAP mirror. Null (column hidden) while
/// <c>Gdap:Enabled</c> is off; every customer is «Unverified» while there is no recent good read.
/// </summary>
public sealed class GdapDashboardSource(GdapStatusReader reader) : ISupportDashboardGdapSource
{
    public async Task<IReadOnlyDictionary<Guid, string>?> StatesAsync(AppDbContext db, CancellationToken ct)
    {
        if (!reader.Enabled)
        {
            return null;
        }
        var snapshot = await reader.LoadAsync(db, null, ct);
        var tenants = await db.Organizations.AsNoTracking()
            .Where(o => o.PartnerCenterTenantId != null).Select(o => o.PartnerCenterTenantId!.Value).Distinct().ToListAsync(ct);
        return tenants.ToDictionary(t => t, t => snapshot.For(t).State.ToString());
    }
}
