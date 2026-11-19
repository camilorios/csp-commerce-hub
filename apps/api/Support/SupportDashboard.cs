using System.Globalization;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Support;

public sealed record SeverityCountDto(SupportSeverity Severity, int Count, DateTimeOffset? OldestOpenedAt);

/// <summary>Open cases by age: <c>Label</c> is stable (lt1d, 1to3d, 3to7d, 7to30d, gt30d).</summary>
public sealed record AgeBucketDto(string Label, int MinDays, int? MaxDays, int Count);

public sealed record SupportDashboardCustomerDto(
    Guid OrganizationId,
    string Name,
    Guid? TenantId,
    bool HasManagedPlan,
    List<string> ManagedPlans,
    int OpenCases,
    int UrgentOpenCases,
    int ClosedCases,
    DateTimeOffset? OldestOpenAt,
    // Null while the GDAP state is not available (GDAP-01 not deployed or its read off).
    string? Gdap);

public sealed record SupportDashboardCaseDto(
    Guid Id,
    string Number,
    string Subject,
    Guid OrganizationId,
    string OrganizationName,
    bool HasManagedPlan,
    SupportSeverity Severity,
    SupportCaseStatus Status,
    SupportLevel Level,
    DateTimeOffset CreatedAt,
    int AgeDays,
    string? AssignedToName);

public sealed record SupportDashboardDto(
    DateTimeOffset GeneratedAt,
    int OpenCases,
    int UrgentOpenCases,
    int ClosedCases,
    int CustomersWithPlan,
    int CustomersWithoutPlan,
    bool GdapAvailable,
    List<SeverityCountDto> OpenBySeverity,
    List<AgeBucketDto> OpenByAge,
    List<SupportDashboardCustomerDto> Customers,
    List<SupportDashboardCaseDto> OpenCaseList);

/// <summary>
/// ADMIN-SUP-01: the GDAP state per customer tenant for the support dashboard. Until GDAP-01 is deployed the default
/// source answers null and the dashboard keeps its GDAP column hidden; GDAP-01 registers a source over its own table.
/// </summary>
public interface ISupportDashboardGdapSource
{
    /// <summary>State name per customer tenant (Active, Expiring, Pending, Expired, None, Unverified), or null when unavailable.</summary>
    Task<IReadOnlyDictionary<Guid, string>?> StatesAsync(AppDbContext db, CancellationToken ct);
}

public sealed class NoGdapSource : ISupportDashboardGdapSource
{
    public Task<IReadOnlyDictionary<Guid, string>?> StatesAsync(AppDbContext db, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>?>(null);
}

/// <summary>
/// ADMIN-SUP-01 (portal-soporte «Admin.cs»): follow-up board of the partner console — open cases by urgency and age,
/// counts per customer, customers with and without a managed-services plan, GDAP when available, and CSV export.
/// Partner staff only (the desk group); each read is logged with the actor (portal-soporte «Auditar»).
/// </summary>
public static class SupportDashboard
{
    public const int MaxOpenCases = 500;

    private static readonly SupportCaseStatus[] Open = [SupportCaseStatus.New, SupportCaseStatus.InProgress, SupportCaseStatus.WaitingCustomer];

    internal static readonly (string Label, int Min, int? Max)[] AgeBuckets =
        [("lt1d", 0, 1), ("1to3d", 1, 3), ("3to7d", 3, 7), ("7to30d", 7, 30), ("gt30d", 30, null)];

    public static bool IsUrgent(SupportSeverity s) => s is SupportSeverity.High or SupportSeverity.Critical;

    public static IEndpointRouteBuilder MapSupportDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        var desk = app.MapGroup("/api/v1/support/dashboard").WithTags("Support").RequireAuthorization(Policies.PartnerStaff);
        desk.MapGet("", GetAsync).Produces<SupportDashboardDto>()
            .WithSummary("Tablero de seguimiento: casos abiertos por urgencia y antigüedad, conteos por cliente, plan administrado y GDAP.");
        desk.MapGet("/export", ExportAsync).Produces<string>(contentType: "text/csv")
            .WithSummary("Exporta el tablero en CSV: view=customers (clientes) o view=cases (casos abiertos).");
        return app;
    }

    public static async Task<SupportDashboardDto> BuildAsync(AppDbContext db, ISupportDashboardGdapSource gdapSource, DateTimeOffset now, CancellationToken ct)
    {
        var orgs = await db.Organizations.AsNoTracking()
            .Select(o => new { o.Id, o.Name, o.PartnerCenterTenantId }).ToListAsync(ct);
        var plans = await ManagedServicePlans.ActiveByOrganizationAsync(db, null, now, ct);
        var closedByOrg = await db.SupportCases.AsNoTracking()
            .Where(c => !Open.Contains(c.Status))
            .GroupBy(c => c.OrganizationId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        // Open cases are few; dates are compared in memory (SQLite cannot order by DateTimeOffset).
        var open = await db.SupportCases.AsNoTracking()
            .Where(c => Open.Contains(c.Status))
            .Select(c => new { c.Id, c.Number, c.Subject, c.OrganizationId, c.Severity, c.Status, c.Level, c.CreatedAt, c.AssignedToName })
            .ToListAsync(ct);
        var gdap = await gdapSource.StatesAsync(db, ct);

        static int Age(DateTimeOffset created, DateTimeOffset now) => Math.Max(0, (int)Math.Floor((now - created).TotalDays));
        var names = orgs.ToDictionary(o => o.Id, o => o.Name);
        bool HasPlan(Guid org) => plans.TryGetValue(org, out var p) && p.Count > 0;

        var openByOrg = open.GroupBy(c => c.OrganizationId).ToDictionary(g => g.Key, g => g.ToList());
        var customers = orgs
            .Select(o =>
            {
                var mine = openByOrg.GetValueOrDefault(o.Id) ?? [];
                return new SupportDashboardCustomerDto(
                    o.Id, o.Name, o.PartnerCenterTenantId, HasPlan(o.Id),
                    (plans.GetValueOrDefault(o.Id) ?? []).Select(p => $"{ManagedServicePlans.LineName(p.ServiceLine)} · {p.Name}").ToList(),
                    mine.Count, mine.Count(c => IsUrgent(c.Severity)), closedByOrg.GetValueOrDefault(o.Id),
                    mine.Count == 0 ? null : mine.Min(c => c.CreatedAt),
                    gdap is null ? null : o.PartnerCenterTenantId is { } t && gdap.TryGetValue(t, out var s) ? s : "None");
            })
            .OrderByDescending(c => c.UrgentOpenCases).ThenByDescending(c => c.OpenCases).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var caseList = open
            .OrderByDescending(c => c.Severity).ThenBy(c => c.CreatedAt)
            .Take(MaxOpenCases)
            .Select(c => new SupportDashboardCaseDto(
                c.Id, c.Number, c.Subject, c.OrganizationId, names.GetValueOrDefault(c.OrganizationId) ?? "", HasPlan(c.OrganizationId),
                c.Severity, c.Status, c.Level, c.CreatedAt, Age(c.CreatedAt, now), c.AssignedToName))
            .ToList();

        return new SupportDashboardDto(
            now,
            open.Count,
            open.Count(c => IsUrgent(c.Severity)),
            closedByOrg.Values.Sum(),
            orgs.Count(o => HasPlan(o.Id)),
            orgs.Count(o => !HasPlan(o.Id)),
            gdap is not null,
            Enum.GetValues<SupportSeverity>().Reverse()
                .Select(s => new SeverityCountDto(s, open.Count(c => c.Severity == s),
                    open.Where(c => c.Severity == s).Select(c => (DateTimeOffset?)c.CreatedAt).Min()))
                .ToList(),
            AgeBuckets
                .Select(b => new AgeBucketDto(b.Label, b.Min, b.Max,
                    open.Count(c => Age(c.CreatedAt, now) >= b.Min && (b.Max is not { } max || Age(c.CreatedAt, now) < max))))
                .ToList(),
            customers,
            caseList);
    }

    private static async Task<IResult> GetAsync(
        AppDbContext db, ICurrentUser user, ISupportDashboardGdapSource gdap, TimeProvider clock, ILoggerFactory logs, CancellationToken ct)
    {
        LogRead(logs, user, "dashboard");
        return Results.Ok(await BuildAsync(db, gdap, clock.GetUtcNow(), ct));
    }

    /// <summary>CSV (UTF-8 with BOM, safe against formula injection) of the customers or of the open cases.</summary>
    private static async Task<IResult> ExportAsync(
        AppDbContext db, ICurrentUser user, ISupportDashboardGdapSource gdap, TimeProvider clock, ILoggerFactory logs, string? view = null,
        CancellationToken ct = default)
    {
        var cases = string.Equals(view, "cases", StringComparison.OrdinalIgnoreCase);
        LogRead(logs, user, cases ? "export-cases" : "export-customers");
        var now = clock.GetUtcNow();
        var board = await BuildAsync(db, gdap, now, ct);
        static string Utc(DateTimeOffset? d) => d?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) ?? "";
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
        var csv = new StringBuilder();
        if (cases)
        {
            csv.AppendLine("number,subject,organization,hasManagedPlan,severity,status,level,createdAtUtc,ageDays,assignedTo");
            foreach (var c in board.OpenCaseList)
            {
                csv.AppendLine(string.Join(',', new[]
                {
                    c.Number, c.Subject, c.OrganizationName, c.HasManagedPlan ? "true" : "false", c.Severity.ToString(), c.Status.ToString(),
                    c.Level.ToString(), Utc(c.CreatedAt), N(c.AgeDays), c.AssignedToName,
                }.Select(PartnerCenter.OnlineSyncEndpoints.Csv)));
            }
        }
        else
        {
            csv.AppendLine("organization,tenantId,hasManagedPlan,managedPlans,openCases,urgentOpenCases,closedCases,oldestOpenAtUtc" + (board.GdapAvailable ? ",gdap" : ""));
            foreach (var c in board.Customers)
            {
                var fields = new List<string?>
                {
                    c.Name, c.TenantId?.ToString(), c.HasManagedPlan ? "true" : "false", string.Join(" | ", c.ManagedPlans), N(c.OpenCases),
                    N(c.UrgentOpenCases), N(c.ClosedCases), Utc(c.OldestOpenAt),
                };
                if (board.GdapAvailable)
                {
                    fields.Add(c.Gdap);
                }
                csv.AppendLine(string.Join(',', fields.Select(PartnerCenter.OnlineSyncEndpoints.Csv)));
            }
        }
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(), "text/csv; charset=utf-8",
            $"soporte-{(cases ? "casos-abiertos" : "clientes")}-{now.UtcDateTime:yyyyMMdd-HHmm}.csv");
    }

    /// <summary>Read audit as in portal-soporte: who looked at the cross-customer board, without any customer data.</summary>
    private static void LogRead(ILoggerFactory logs, ICurrentUser user, string view) =>
        logs.CreateLogger("CspCommerce.Api.Support.Dashboard")
            .LogInformation("Support dashboard read: {View} by {ActorObjectId} (correlation {CorrelationId})", view, user.ObjectId, user.CorrelationId);
}
