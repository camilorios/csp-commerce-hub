using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.LicenseInsight;

public sealed record LicenseInsightRunDto(
    Guid Id, Guid OrganizationId, LicenseInsightRunStatus Status, LicenseInsightTrigger Trigger, string Period, DateTimeOffset RequestedAt,
    Guid? RequestedBy, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, DateOnly? ReportRefreshDate, string? TenantDisplayName,
    bool NamesConcealed, bool CopilotAvailable, int UsersAnalyzed, int UsersLicensed, int LicensedWithoutMeasurableTools, string? Error);

public sealed record LicenseInsightLicenseDto(
    Guid SkuId, string SkuPartNumber, string DisplayName, string? CapabilityStatus, int? Purchased, bool Unlimited, int Assigned, int? Available,
    int Warning, int Suspended, int AssignedToDisabled, int UsersAnalyzed, int? ActiveUsers, int? InactiveUsers, double? ActivePercent,
    double? AverageAdoption, string IncludedTools);

/// <summary>A successful run with its summaries (per tool, platform, segment, department) and its license inventory.</summary>
public sealed record LicenseInsightReportDto(
    LicenseInsightRunDto Run, IReadOnlyList<LicenseInsightToolSummary> Tools, IReadOnlyList<LicenseInsightPlatformSummary> Platforms,
    IReadOnlyList<LicenseInsightSegmentSummary> Segments, IReadOnlyList<LicenseInsightDepartmentSummary> Departments,
    IReadOnlyList<LicenseInsightLicenseDto> Licenses);

/// <summary>The latest run of the organization (any state) and the report of its latest successful run.</summary>
public sealed record LicenseInsightOverviewDto(Guid OrganizationId, LicenseInsightRunDto? LatestRun, LicenseInsightReportDto? Report);

/// <summary>
/// LICENSE-INSIGHT-01: the partner's console reads and relaunches the license insight of a customer (phase 1), and reads its
/// per-user detail and the Excel workbook (phase 2). The customer's Global Administrator reads the same report of their own
/// organization from the self-service portal (phase 2, <c>/license-usage</c>): read and export only. With
/// LicenseInsight:Enabled=false every endpoint answers 404.
/// </summary>
public static class LicenseInsightEndpoints
{
    public const string CodeNotLinked = "license-insight-not-linked";
    public const string CodeOrganizationInactive = "license-insight-organization-inactive";
    public const string CodeAlreadyRunning = "license-insight-already-running";
    public const string CodeNoReport = "license-insight-no-report";

    /// <summary>One active run per organization (Pending or Running). Portable to SQLite and PostgreSQL.</summary>
    internal const string ActiveRunFilter = "\"Status\" IN ('Pending', 'Running') AND NOT \"IsDeleted\"";

    public static IServiceCollection AddLicenseInsight(this IServiceCollection services)
    {
        services.AddOptions<LicenseInsightOptions>().BindConfiguration(LicenseInsightOptions.Section)
            .Validate(o => IsHttps(o.GraphBaseUrl) && IsHttps(o.GraphBetaBaseUrl), "LicenseInsight:GraphBaseUrl and GraphBetaBaseUrl must be https URLs.")
            .Validate(o => LicenseInsightCalculator.Periods.Contains(o.Period, StringComparer.Ordinal), "LicenseInsight:Period must be D7, D30, D90 or D180.")
            .Validate(o => o.MaxPages is >= 1 and <= 1000, "LicenseInsight:MaxPages must be between 1 and 1000.")
            .Validate(o => o.Schedule.HourUtc is >= 0 and <= 23, "LicenseInsight:Schedule:HourUtc must be between 0 and 23.")
            .Validate(o => o.Schedule.CheckInterval >= TimeSpan.FromMinutes(1), "LicenseInsight:Schedule:CheckInterval must be at least one minute.")
            .Validate(o => !o.Enabled || o.Credential.Mode != LicenseInsightCredentialMode.Certificate ||
                           !string.IsNullOrWhiteSpace(o.Credential.CertificatePath) || !string.IsNullOrWhiteSpace(o.Credential.CertificateThumbprint),
                "LicenseInsight:Credential:Mode=Certificate needs CertificatePath or CertificateThumbprint.")
            .ValidateOnStart();
        services.TryAddSingleton<ILicenseInsightTokenProvider, AzureIdentityLicenseInsightTokenProvider>();
        services.TryAddTransient<LicenseInsightAuthHandler>();
        foreach (var (name, beta) in new[] { (LicenseUsageClient.HttpClientName, false), (LicenseUsageClient.BetaHttpClientName, true) })
        {
            services.AddHttpClient(name, (sp, http) =>
                {
                    var o = sp.GetRequiredService<IOptions<LicenseInsightOptions>>().Value;
                    var url = beta ? o.GraphBetaBaseUrl : o.GraphBaseUrl;
                    http.BaseAddress = new Uri(url.EndsWith('/') ? url : url + "/");
                    http.Timeout = TimeSpan.FromMinutes(5);
                })
                .AddHttpMessageHandler<LicenseInsightAuthHandler>();
        }
        services.AddSingleton<ILicenseUsageClient, LicenseUsageClient>();
        services.AddSingleton<LicenseInsightQueue>();
        services.AddScoped<LicenseInsightService>();
        services.AddSingleton<LicenseInsightStatusReader>();
        services.AddHostedService<LicenseInsightWorker>();
        return services;
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    public static IEndpointRouteBuilder MapLicenseInsightEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/organizations/{id:guid}/license-insight").WithTags("LicenseInsight");
        group.MapGet("", OverviewAsync).Produces<LicenseInsightOverviewDto>().RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Última lectura de licencias y uso de Microsoft 365 del cliente y sus resúmenes (solo partner).");
        // Relaunching calls Microsoft Graph in the customer's tenant: ManageOrganizations, like the subscription sync step of
        // «Relanzar» in PORTAL-SS-ADMIN-01 (PlatformAdmin and PartnerOperator).
        group.MapPost("/runs", RelaunchAsync).Produces<LicenseInsightRunDto>(StatusCodes.Status202Accepted)
            .RequireAuthorization(Policies.ManageOrganizations)
            .WithSummary("Relanza la lectura de licencias y uso del cliente desde la consola del partner.");
        // Phase 2: per-user detail and Excel workbook, read-only, every partner role (FinanceAnalyst included).
        group.MapGet("/users", PartnerUsersAsync).Produces<LicenseInsightUserPageDto>().RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Detalle por usuario de la última lectura correcta, paginado, con filtros por segmento, licencia y búsqueda (solo partner).");
        group.MapGet("/export", PartnerExportAsync).Produces(StatusCodes.Status200OK, contentType: XlsxWriter.ContentType)
            .RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Informe de la última lectura correcta en Excel (.xlsx): Resumen, Por usuario y Por licencia (solo partner).");

        // Phase 2: the customer's self-service portal, only the Global Administrator of the organization's own tenant. Read
        // and export only: the customer never relaunches or manages anything.
        var customer = app.MapGroup("/api/v1/organizations/{id:guid}/license-usage").WithTags("LicenseInsight")
            .RequireAuthorization(Policies.CustomerGlobalAdmin);
        customer.MapGet("", CustomerOverviewAsync).Produces<LicenseInsightOverviewDto>()
            .WithSummary("Uso de licencias de la organización del cliente: última lectura y sus resúmenes (Administrador global del cliente).");
        customer.MapGet("/users", CustomerUsersAsync).Produces<LicenseInsightUserPageDto>()
            .WithSummary("Detalle por usuario de la última lectura correcta, paginado y con filtros (Administrador global del cliente).");
        customer.MapGet("/export", CustomerExportAsync).Produces(StatusCodes.Status200OK, contentType: XlsxWriter.ContentType)
            .WithSummary("Informe de uso de licencias en Excel (.xlsx) (Administrador global del cliente).");
        return app;
    }

    public static LicenseInsightRunDto ToDto(LicenseInsightRun r) => new(
        r.Id, r.OrganizationId, r.Status, r.Trigger, r.Period, r.CreatedAt, r.RequestedBy, r.StartedAt, r.CompletedAt, r.ReportRefreshDate,
        r.TenantDisplayName, r.NamesConcealed, r.CopilotAvailable, r.UsersAnalyzed, r.UsersLicensed, r.LicensedWithoutMeasurableTools, r.Error);

    private static LicenseInsightLicenseDto ToDto(LicenseInsightLicense l) => new(
        l.SkuId, l.SkuPartNumber, l.DisplayName, l.CapabilityStatus, l.Purchased, l.Unlimited, l.Assigned, l.Available, l.Warning, l.Suspended,
        l.AssignedToDisabled, l.UsersAnalyzed, l.ActiveUsers, l.InactiveUsers, l.ActivePercent, l.AverageAdoption, l.IncludedTools);

    private static async Task<IResult> OverviewAsync(Guid id, AppDbContext db, IOptions<LicenseInsightOptions> options, CancellationToken ct)
    {
        if (!options.Value.Enabled || !await db.Organizations.AnyAsync(o => o.Id == id, ct))
        {
            return Results.NotFound();
        }
        return Results.Ok(await LoadOverviewAsync(db, id, ct));
    }

    internal static async Task<LicenseInsightOverviewDto> LoadOverviewAsync(AppDbContext db, Guid id, CancellationToken ct)
    {
        // Sorted in memory: SQLite (tests) cannot order by DateTimeOffset. A run per week keeps the list short.
        var runs = (await db.LicenseInsightRuns.AsNoTracking().Where(r => r.OrganizationId == id).ToListAsync(ct))
            .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).ToList();
        var latest = runs.FirstOrDefault();
        var succeeded = runs.Where(r => r.Status == LicenseInsightRunStatus.Succeeded)
            .OrderByDescending(r => r.CompletedAt ?? r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault();
        LicenseInsightReportDto? report = null;
        if (succeeded is not null)
        {
            var licenses = await db.LicenseInsightLicenses.AsNoTracking().Where(l => l.RunId == succeeded.Id).ToListAsync(ct);
            report = new LicenseInsightReportDto(ToDto(succeeded), succeeded.ToolSummary, succeeded.PlatformSummary, succeeded.SegmentSummary,
                succeeded.DepartmentSummary, licenses.OrderByDescending(l => l.Assigned).ThenBy(l => l.SkuPartNumber, StringComparer.Ordinal).Select(ToDto).ToList());
        }
        return new LicenseInsightOverviewDto(id, latest is null ? null : ToDto(latest), report);
    }

    /// <summary>
    /// What the customer sees of a run: no partner user (<c>RequestedBy</c>) and no technical error text (<c>Error</c>,
    /// written for the partner); the state is enough for the portal (ConsentRequired shows the consent notice).
    /// </summary>
    internal static LicenseInsightRunDto ForCustomer(LicenseInsightRunDto run) => run with { RequestedBy = null, Error = null };

    private static LicenseInsightOverviewDto ForCustomer(LicenseInsightOverviewDto overview) => overview with
    {
        LatestRun = overview.LatestRun is { } latest ? ForCustomer(latest) : null,
        Report = overview.Report is { } report ? report with { Run = ForCustomer(report.Run) } : null,
    };

    /// <summary>
    /// The customer endpoints: flag on, the organization visible to the caller (query filters: their membership and their own
    /// tenant) and the caller its CustomerAdmin. Anything else is 404, as for any other organization's data.
    /// </summary>
    private static async Task<bool> CustomerCanReadAsync(Guid id, AppDbContext db, ICurrentUser user, IOptions<LicenseInsightOptions> options, CancellationToken ct) =>
        options.Value.Enabled && !user.IsPartnerStaff && await db.Organizations.AnyAsync(o => o.Id == id, ct)
        && await Marketplace.OrderEndpoints.MemberRoleAsync(db, id, user, ct) == OrganizationRole.CustomerAdmin;

    private static async Task<IResult> CustomerOverviewAsync(
        Guid id, AppDbContext db, ICurrentUser user, IOptions<LicenseInsightOptions> options, HttpContext http, CancellationToken ct)
    {
        if (!await CustomerCanReadAsync(id, db, user, options, ct))
        {
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(ForCustomer(await LoadOverviewAsync(db, id, ct)));
    }

    private static async Task<IResult> PartnerUsersAsync(Guid id, AppDbContext db, IOptions<LicenseInsightOptions> options, HttpContext http,
        LicenseInsightSegment? segment = null, string? sku = null, string? search = null, int page = 1, int pageSize = LicenseInsightReport.DefaultPageSize,
        CancellationToken ct = default)
    {
        if (!options.Value.Enabled || !await db.Organizations.AnyAsync(o => o.Id == id, ct))
        {
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await LicenseInsightReport.UsersAsync(db, id, new LicenseInsightUserFilter(segment, sku, search), page, pageSize, ct));
    }

    private static async Task<IResult> CustomerUsersAsync(Guid id, AppDbContext db, ICurrentUser user, IOptions<LicenseInsightOptions> options,
        HttpContext http, LicenseInsightSegment? segment = null, string? sku = null, string? search = null, int page = 1,
        int pageSize = LicenseInsightReport.DefaultPageSize, CancellationToken ct = default)
    {
        if (!await CustomerCanReadAsync(id, db, user, options, ct))
        {
            return Results.NotFound();
        }
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(await LicenseInsightReport.UsersAsync(db, id, new LicenseInsightUserFilter(segment, sku, search), page, pageSize, ct));
    }

    private static async Task<IResult> PartnerExportAsync(
        Guid id, AppDbContext db, IOptions<LicenseInsightOptions> options, TimeProvider clock, HttpContext http, CancellationToken ct) =>
        !options.Value.Enabled ? Results.NotFound() : await ExportAsync(id, db, clock, http, ct);

    private static async Task<IResult> CustomerExportAsync(Guid id, AppDbContext db, ICurrentUser user, IOptions<LicenseInsightOptions> options,
        TimeProvider clock, HttpContext http, CancellationToken ct) =>
        !await CustomerCanReadAsync(id, db, user, options, ct) ? Results.NotFound() : await ExportAsync(id, db, clock, http, ct);

    private static async Task<IResult> ExportAsync(Guid id, AppDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        var run = await LicenseInsightReport.LatestSucceededAsync(db, id, ct);
        if (run is null)
        {
            return Conflict("Todavía no hay una lectura de licencias correcta que exportar.", CodeNoReport);
        }
        var workbook = await LicenseInsightReport.WorkbookAsync(db, run, org.Name, clock.GetUtcNow(), ct);
        // User names, departments and usage of the customer: never cached by browsers or proxies.
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(workbook, XlsxWriter.ContentType, LicenseInsightReport.FileName(run));
    }

    private static IResult Conflict(string title, string code, Guid? runId = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (runId is { } r)
        {
            extensions["runId"] = r;
        }
        return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title, extensions: extensions);
    }

    private static async Task<IResult> RelaunchAsync(
        Guid id, AppDbContext db, LicenseInsightQueue queue, IOptions<LicenseInsightOptions> options, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return Results.NotFound();
        }
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null)
        {
            return Results.NotFound();
        }
        if (org.PartnerCenterTenantId is null)
        {
            return Conflict("El cliente no está vinculado a un tenant de Microsoft: no hay licencias que leer.", CodeNotLinked);
        }
        if (org.Status != OrganizationStatus.Active)
        {
            return Conflict("El cliente no está activo.", CodeOrganizationInactive);
        }
        var active = await db.LicenseInsightRuns.AsNoTracking()
            .Where(r => r.OrganizationId == id && (r.Status == LicenseInsightRunStatus.Pending || r.Status == LicenseInsightRunStatus.Running))
            .Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (active is { } running)
        {
            return Conflict("Ya hay una lectura de licencias en curso para este cliente.", CodeAlreadyRunning, running);
        }

        var run = new LicenseInsightRun
        {
            OrganizationId = id,
            Trigger = LicenseInsightTrigger.Manual,
            Period = options.Value.Period,
            RequestedBy = db.Caller.ObjectId,
        };
        db.LicenseInsightRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request (or the scheduler) queued one a moment ago: one active run per organization.
            return Conflict("Ya hay una lectura de licencias en curso para este cliente.", CodeAlreadyRunning);
        }
        await queue.EnqueueAsync(run.Id, ct);
        return Results.Accepted($"/api/v1/organizations/{id}/license-insight", ToDto(run));
    }
}
