using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Gdap;

/// <summary>A customer's GDAP state as the portal shows it.</summary>
public sealed record GdapSummary(GdapState State, DateTimeOffset? EndsAt, bool AutoExtends)
{
    public static readonly GdapSummary Unverified = new(GdapState.Unverified, null, false);
    public static readonly GdapSummary None = new(GdapState.None, null, false);

    /// <summary>True when the partner can administer the customer's tenant today.</summary>
    public bool IsActive => State is GdapState.Active or GdapState.Expiring;
}

/// <summary>One relationship as the calculation needs it.</summary>
public sealed record GdapRelationshipView(string Status, DateTimeOffset? EndsAt, bool AutoExtends);

/// <summary>
/// GDAP-01: summarizes a customer's relationships into one state, taking the best one — the same rules as
/// portal-soporte («GdapCalculo», Partner/Models.cs).
/// </summary>
public static class GdapCalculator
{
    private static readonly string[] Current = ["active", "expiring"];
    private static readonly string[] InProgress = ["approvalpending", "approved", "activating"];

    public static bool AutoExtends(string? duration) =>
        !string.IsNullOrWhiteSpace(duration) && duration is not ("PT0S" or "P0D");

    public static GdapSummary Evaluate(IEnumerable<GdapRelationshipView> relationships, DateTimeOffset now, int expiringDays = 30)
    {
        var list = relationships.ToList();

        var active = list.Where(r => Current.Contains(r.Status) && (r.EndsAt is null || r.EndsAt > now)).ToList();
        if (active.Count > 0)
        {
            DateTimeOffset? end = active.All(r => r.EndsAt.HasValue) ? active.Max(r => r.EndsAt) : null;
            var auto = active.Any(r => r.AutoExtends);
            // With automatic extension the end date moves by itself: no expiry warning.
            var expiring = !auto && end is not null && (end.Value - now).TotalDays <= expiringDays;
            return new GdapSummary(expiring ? GdapState.Expiring : GdapState.Active, end, auto);
        }

        if (list.Any(r => InProgress.Contains(r.Status)))
        {
            return new GdapSummary(GdapState.Pending, null, false);
        }

        // A "created" relationship was not sent to the customer yet: it does not count as expired.
        var past = list.Where(r => r.Status != "created").ToList();
        return past.Count > 0 ? new GdapSummary(GdapState.Expired, past.Max(r => r.EndsAt), false) : GdapSummary.None;
    }
}

/// <summary>The GDAP picture the caller may see: per-tenant states plus whether the data can be trusted.</summary>
public sealed class GdapSnapshot(bool enabled, bool verified, GdapRead? lastSuccess, GdapRead? lastAttempt, IReadOnlyDictionary<Guid, GdapSummary> byTenant)
{
    public bool Enabled { get; } = enabled;

    /// <summary>False when off, never read successfully, or the last good read is older than <c>Gdap:StaleAfterHours</c>.</summary>
    public bool Verified { get; } = verified;

    public GdapRead? LastSuccess { get; } = lastSuccess;
    public GdapRead? LastAttempt { get; } = lastAttempt;

    public GdapSummary For(Guid? tenantId) =>
        !Verified ? GdapSummary.Unverified
        : tenantId is { } t && byTenant.TryGetValue(t, out var s) ? s
        : GdapSummary.None;
}

public sealed class GdapStatusReader(IOptions<GdapOptions> options, TimeProvider clock)
{
    public bool Enabled => options.Value.Enabled;

    /// <summary>
    /// Loads the snapshot visible to <paramref name="db"/>'s caller (query filters and RLS apply: a customer sees only
    /// the relationships of their own organization). <paramref name="tenantId"/> narrows it to one customer.
    /// </summary>
    public async Task<GdapSnapshot> LoadAsync(AppDbContext db, Guid? tenantId, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Enabled)
        {
            return new GdapSnapshot(false, false, null, null, new Dictionary<Guid, GdapSummary>());
        }
        var now = clock.GetUtcNow();
        // Few rows (one read a day); ordered in memory because SQLite cannot order by DateTimeOffset.
        var reads = await db.GdapReads.AsNoTracking().ToListAsync(ct);
        var lastAttempt = reads.MaxBy(r => r.StartedAt);
        var lastSuccess = reads.Where(r => r.Succeeded).MaxBy(r => r.StartedAt);
        var verified = lastSuccess is not null && now - lastSuccess.CompletedAt <= TimeSpan.FromHours(o.StaleAfterHours);
        if (!verified)
        {
            return new GdapSnapshot(true, false, lastSuccess, lastAttempt, new Dictionary<Guid, GdapSummary>());
        }

        // Only the relationships the last good read returned: older rows are history.
        var lastReadId = lastSuccess!.Id;
        var query = db.GdapRelationships.AsNoTracking().Where(r => r.LastReadId == lastReadId);
        if (tenantId is { } t)
        {
            query = query.Where(r => r.CustomerTenantId == t);
        }
        var rows = await query.Select(r => new { r.CustomerTenantId, r.Status, r.EndsAt, r.AutoExtendDuration }).ToListAsync(ct);
        var byTenant = rows.GroupBy(r => r.CustomerTenantId).ToDictionary(
            g => g.Key,
            g => GdapCalculator.Evaluate(g.Select(r => new GdapRelationshipView(r.Status, r.EndsAt, GdapCalculator.AutoExtends(r.AutoExtendDuration))), now, o.ExpiringDays));
        return new GdapSnapshot(true, true, lastSuccess, lastAttempt, byTenant);
    }
}

/// <summary>
/// GDAP-01: mirrors the partner's GDAP relationships after the daily customer sync (and the console's manual
/// "Clientes" sync). Never throws for Graph failures: a failed or untrustworthy read is recorded and the previous good
/// read keeps answering until it goes stale.
/// </summary>
public sealed class GdapSyncService(IGdapGraphClient graph, IOptions<GdapOptions> options, TimeProvider clock, ILogger<GdapSyncService> logger)
{
    private const int BatchSize = 200;

    /// <summary>Runs one read when <c>Gdap:Enabled</c>; returns the recorded read, or null when off.</summary>
    public async Task<GdapRead?> RefreshAsync(AppDbContext db, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return null;
        }
        var read = new GdapRead { StartedAt = clock.GetUtcNow() };
        IReadOnlyList<GraphGdapRelationship>? relationships = null;
        try
        {
            relationships = await graph.ListRelationshipsAsync(ct);
        }
        catch (GdapReadException ex)
        {
            read.Error = ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            read.Error = $"No se pudo leer Microsoft Graph ({ex.GetType().Name}).";
        }

        var withCustomer = relationships?.Where(r => r.CustomerTenantId is not null).ToList();
        if (withCustomer is { Count: 0 })
        {
            // Coherence check (portal-soporte): with no relationship at all one cannot claim that nobody has GDAP; most likely a
            // permission or visibility problem.
            read.Error = "Microsoft Graph no devolvió ninguna relación GDAP; la lectura no se considera confiable.";
        }
        else if (withCustomer is not null)
        {
            await StoreAsync(db, withCustomer, read, ct);
            read.Succeeded = true;
            read.RelationshipsRead = withCustomer.Count;
            read.CustomersRead = withCustomer.Select(r => r.CustomerTenantId).Distinct().Count();
        }

        read.CompletedAt = clock.GetUtcNow();
        db.GdapReads.Add(read);
        await db.SaveChangesAsync(ct);
        if (read.Succeeded)
        {
            logger.LogInformation("GDAP read: {Relationships} relationships of {Customers} customers", read.RelationshipsRead, read.CustomersRead);
        }
        else
        {
            logger.LogWarning("GDAP read failed: {Error}", read.Error);
        }
        return read;
    }

    private static async Task StoreAsync(AppDbContext db, List<GraphGdapRelationship> relationships, GdapRead read, CancellationToken ct)
    {
        var existing = await db.GdapRelationships.ToDictionaryAsync(r => r.GraphId, StringComparer.Ordinal, ct);
        var orgs = await db.Organizations.AsNoTracking().Where(o => o.PartnerCenterTenantId != null)
            .Select(o => new { o.Id, Tenant = o.PartnerCenterTenantId!.Value }).ToDictionaryAsync(o => o.Tenant, o => o.Id, ct);
        var pending = 0;
        foreach (var r in relationships.DistinctBy(r => r.Id))
        {
            var tenant = r.CustomerTenantId!.Value;
            if (!existing.TryGetValue(r.Id, out var row))
            {
                row = new GdapRelationship { GraphId = r.Id, Status = r.Status };
                db.GdapRelationships.Add(row);
                existing[r.Id] = row;
            }
            row.CustomerTenantId = tenant;
            row.OrganizationId = orgs.TryGetValue(tenant, out var orgId) ? orgId : null;
            row.DisplayName = r.DisplayName;
            row.Status = r.Status;
            row.ActivatedAt = r.ActivatedAt;
            row.EndsAt = r.EndsAt;
            row.AutoExtendDuration = r.AutoExtendDuration;
            row.LastSyncedAt = read.StartedAt;
            row.LastReadId = read.Id;
            if (++pending % BatchSize == 0)
            {
                await db.SaveChangesAsync(ct);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
