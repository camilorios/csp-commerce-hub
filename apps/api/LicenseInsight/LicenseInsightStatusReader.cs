using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.LicenseInsight;

/// <summary>LICENSE-INSIGHT-01 (phase 3): what «Portales de autoservicio» shows of a customer's license insight.</summary>
public enum LicenseInsightState
{
    /// <summary>The customer has no run yet («Sin lecturas»).</summary>
    NoRuns,

    /// <summary>The latest run is Pending or Running.</summary>
    InProgress,

    /// <summary>The latest run succeeded.</summary>
    Succeeded,

    /// <summary>The latest run needs the customer's administrator to consent to the new permissions («Requiere autorización»).</summary>
    ConsentRequired,

    /// <summary>The latest run failed.</summary>
    Failed,
}

/// <summary>
/// LICENSE-INSIGHT-01 (phase 3): the state of a customer's license insight in the partner's console: its latest run (any
/// state) and its latest successful read with the cut-off date of its data. Only for partner staff and while
/// LicenseInsight:Enabled is on; null otherwise.
/// </summary>
/// <param name="LatestRunId">The latest run (any state); <c>State</c> says how it ended or that it is still Pending or Running.</param>
/// <param name="LastSucceededAt">When the latest successful run finished.</param>
/// <param name="LastSucceededReportRefreshDate">Cut-off date ("Report Refresh Date") of the latest successful run.</param>
public sealed record LicenseInsightStatusDto(
    LicenseInsightState State, Guid? LatestRunId = null, DateTimeOffset? LatestRequestedAt = null,
    DateTimeOffset? LatestCompletedAt = null, DateTimeOffset? LastSucceededAt = null, DateOnly? LastSucceededReportRefreshDate = null);

/// <summary>
/// LICENSE-INSIGHT-01 (phase 3): the license insight state of a page of organizations in <b>one</b> query (never one per
/// organization). PostgreSQL picks the latest run and the latest successful run of each organization in the database;
/// SQLite (local tests) cannot order by DateTimeOffset, so it reads the runs of those organizations (a few columns, one per
/// week) in the same single query and picks them in memory.
/// </summary>
public sealed class LicenseInsightStatusReader(IOptions<LicenseInsightOptions> options)
{
    public bool Enabled => options.Value.Enabled;

    internal sealed record RunRow(Guid Id, LicenseInsightRunStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, DateOnly? ReportRefreshDate);

    internal sealed record OrganizationRuns(Guid OrganizationId, RunRow? Latest, RunRow? LastSucceeded);

    /// <summary>The state per organization; every requested organization gets one (NoRuns without runs). Empty while disabled.</summary>
    public async Task<IReadOnlyDictionary<Guid, LicenseInsightStatusDto>> LoadAsync(AppDbContext db, IReadOnlyCollection<Guid> organizationIds, CancellationToken ct)
    {
        if (!Enabled || organizationIds.Count == 0)
        {
            return new Dictionary<Guid, LicenseInsightStatusDto>();
        }
        var ids = organizationIds.Distinct().ToList();
        var rows = db.Database.IsNpgsql() ? await LatestPerOrganizationQuery(db, ids).ToListAsync(ct) : await InMemoryAsync(db, ids, ct);
        var byOrganization = rows.ToDictionary(r => r.OrganizationId);
        return ids.ToDictionary(id => id, id => ToDto(byOrganization.GetValueOrDefault(id)));
    }

    /// <summary>One SQL statement: per organization, its latest run and its latest successful run (same order as the overview).</summary>
    internal static IQueryable<OrganizationRuns> LatestPerOrganizationQuery(AppDbContext db, List<Guid> ids) =>
        db.LicenseInsightRuns.AsNoTracking()
            .Where(r => ids.Contains(r.OrganizationId))
            .GroupBy(r => r.OrganizationId)
            .Select(g => new OrganizationRuns(
                g.Key,
                g.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
                    .Select(r => new RunRow(r.Id, r.Status, r.CreatedAt, r.CompletedAt, r.ReportRefreshDate)).FirstOrDefault(),
                g.Where(r => r.Status == LicenseInsightRunStatus.Succeeded)
                    .OrderByDescending(r => r.CompletedAt ?? r.CreatedAt).ThenByDescending(r => r.Id)
                    .Select(r => new RunRow(r.Id, r.Status, r.CreatedAt, r.CompletedAt, r.ReportRefreshDate)).FirstOrDefault()));

    private static async Task<List<OrganizationRuns>> InMemoryAsync(AppDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var runs = await db.LicenseInsightRuns.AsNoTracking()
            .Where(r => ids.Contains(r.OrganizationId))
            .Select(r => new { r.OrganizationId, Row = new RunRow(r.Id, r.Status, r.CreatedAt, r.CompletedAt, r.ReportRefreshDate) })
            .ToListAsync(ct);
        return runs.GroupBy(r => r.OrganizationId).Select(g => new OrganizationRuns(
                g.Key,
                g.Select(r => r.Row).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault(),
                g.Select(r => r.Row).Where(r => r.Status == LicenseInsightRunStatus.Succeeded)
                    .OrderByDescending(r => r.CompletedAt ?? r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault()))
            .ToList();
    }

    public static LicenseInsightState StateOf(LicenseInsightRunStatus? latest) => latest switch
    {
        null => LicenseInsightState.NoRuns,
        LicenseInsightRunStatus.Pending or LicenseInsightRunStatus.Running => LicenseInsightState.InProgress,
        LicenseInsightRunStatus.Succeeded => LicenseInsightState.Succeeded,
        LicenseInsightRunStatus.ConsentRequired => LicenseInsightState.ConsentRequired,
        _ => LicenseInsightState.Failed,
    };

    private static LicenseInsightStatusDto ToDto(OrganizationRuns? runs) => runs?.Latest is not { } latest
        ? new LicenseInsightStatusDto(LicenseInsightState.NoRuns)
        : new LicenseInsightStatusDto(
            StateOf(latest.Status), latest.Id, latest.CreatedAt, latest.CompletedAt,
            runs.LastSucceeded is { } ok ? ok.CompletedAt ?? ok.CreatedAt : null, runs.LastSucceeded?.ReportRefreshDate);
}
