using System.Globalization;
using System.Threading.Channels;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.LicenseInsight;

/// <summary>Runs the console asked for, in this replica (the scheduler also picks up any pending run on its next check).</summary>
public sealed class LicenseInsightQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid runId, CancellationToken ct) => _channel.Writer.WriteAsync(runId, ct);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// LICENSE-INSIGHT-01: queues and executes the reads of each customer tenant (weekly scheduler or console relaunch), and
/// stores the run, the per-user detail and the per-license summary. Never writes to Graph or to the tenant's settings.
/// </summary>
public sealed class LicenseInsightService(
    ILicenseUsageClient graph,
    IOptions<LicenseInsightOptions> options,
    TimeProvider clock,
    ILogger<LicenseInsightService> logger)
{
    private const int UserBatch = 500;

    private LicenseInsightOptions Options => options.Value;

    /// <summary>"{organization}@{ISO year}-W{ISO week}": one scheduled run per organization and week, across replicas.</summary>
    public static string ScheduleKey(Guid organizationId, DateTimeOffset now)
    {
        var day = now.UtcDateTime;
        return string.Create(CultureInfo.InvariantCulture, $"{organizationId:N}@{ISOWeek.GetYear(day)}-W{ISOWeek.GetWeekOfYear(day):00}");
    }

    /// <summary>The moment of the current ISO week (Monday to Sunday, UTC) from which its scheduled runs are queued.</summary>
    public static DateTimeOffset WeekWindowStart(DateTimeOffset now, LicenseInsightScheduleOptions schedule)
    {
        var today = now.UtcDateTime.Date;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var day = monday.AddDays(((int)schedule.DayOfWeek + 6) % 7);
        return new DateTimeOffset(day.AddHours(schedule.HourUtc), TimeSpan.Zero);
    }

    /// <summary>
    /// Organizations the weekly read covers: Active, linked to a customer tenant, with an active self-service portal (at
    /// least one access ever registered, as «Portales de autoservicio» counts it).
    /// </summary>
    public static async Task<List<Organization>> EligibleAsync(AppDbContext db, CancellationToken ct)
    {
        var organizations = await db.Organizations.AsNoTracking()
            .Where(o => o.Status == OrganizationStatus.Active && o.PartnerCenterTenantId != null)
            .ToListAsync(ct);
        var stats = await SelfServicePortalEndpoints.LoadStatsAsync(db, organizations.Select(o => o.Id).ToList(), ct);
        return organizations
            .Where(o => SelfServicePortalEndpoints.StateOf(o.Status, stats.GetValueOrDefault(o.Id)?.Total ?? 0) == SelfServicePortalState.Active)
            .ToList();
    }

    /// <summary>Queues this week's run of every eligible organization once it is due. Returns how many were queued.</summary>
    public async Task<int> QueueScheduledAsync(AppDbContext db, CancellationToken ct)
    {
        var o = Options;
        var now = clock.GetUtcNow();
        if (!o.Enabled || !o.Schedule.Enabled || now < WeekWindowStart(now, o.Schedule))
        {
            return 0;
        }
        var queued = 0;
        foreach (var org in await EligibleAsync(db, ct))
        {
            var key = ScheduleKey(org.Id, now);
            if (await db.LicenseInsightRuns.AnyAsync(r => r.ScheduleKey == key, ct))
            {
                continue;
            }
            db.LicenseInsightRuns.Add(new LicenseInsightRun { OrganizationId = org.Id, Trigger = LicenseInsightTrigger.Scheduled, Period = o.Period, ScheduleKey = key });
            try
            {
                await db.SaveChangesAsync(ct);
                queued++;
            }
            catch (DbUpdateException)
            {
                // Another replica queued it, or a manual run of this organization is active: theirs answers this week.
                db.ChangeTracker.Clear();
            }
        }
        return queued;
    }

    /// <summary>Closes runs whose replica stopped while running, so they can be relaunched.</summary>
    public async Task<int> ReleaseStaleAsync(AppDbContext db, CancellationToken ct)
    {
        var limit = clock.GetUtcNow() - Options.StaleRunAfter;
        // Filtered in memory: SQLite (tests) cannot compare DateTimeOffset.
        var running = await db.LicenseInsightRuns.Where(r => r.Status == LicenseInsightRunStatus.Running).ToListAsync(ct);
        var stale = running.Where(r => (r.StartedAt ?? r.CreatedAt) < limit).ToList();
        foreach (var run in stale)
        {
            run.Status = LicenseInsightRunStatus.Failed;
            run.CompletedAt = clock.GetUtcNow();
            run.Error = "La lectura se interrumpió (reinicio de la API). Vuelve a lanzarla.";
        }
        if (stale.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }
        return stale.Count;
    }

    public static async Task<List<Guid>> PendingAsync(AppDbContext db, CancellationToken ct) =>
        await db.LicenseInsightRuns.AsNoTracking().Where(r => r.Status == LicenseInsightRunStatus.Pending).Select(r => r.Id).ToListAsync(ct);

    /// <summary>Takes a pending run for this replica (optimistic concurrency: only one replica wins).</summary>
    public async Task<bool> ClaimAsync(AppDbContext db, Guid runId, Guid instanceId, CancellationToken ct)
    {
        var run = await db.LicenseInsightRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != LicenseInsightRunStatus.Pending)
        {
            return false;
        }
        run.Status = LicenseInsightRunStatus.Running;
        run.StartedAt = clock.GetUtcNow();
        run.OwnerInstanceId = instanceId;
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Executes a claimed run. Never throws for Graph or token errors: they end in ConsentRequired or Failed.</summary>
    public async Task RunAsync(AppDbContext db, Guid runId, CancellationToken ct)
    {
        var run = await db.LicenseInsightRuns.SingleAsync(r => r.Id == runId, ct);
        if (run.Status != LicenseInsightRunStatus.Running)
        {
            return;
        }
        if (!Options.Enabled)
        {
            await FinishAsync(db, run, LicenseInsightRunStatus.Failed, "El insight de licencias está apagado (LicenseInsight:Enabled=false).", ct);
            return;
        }
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == run.OrganizationId, ct);
        if (org?.PartnerCenterTenantId is not { } tenant)
        {
            await FinishAsync(db, run, LicenseInsightRunStatus.Failed, "La organización no está vinculada a un tenant de cliente.", ct);
            return;
        }

        try
        {
            var organization = await graph.GetOrganizationAsync(tenant, ct);
            if (organization.Id is { } readTenant && readTenant != tenant)
            {
                throw new LicenseInsightGraphException("Microsoft Graph devolvió otra organización que la del cliente; se descartó la lectura.", LicenseInsightFailure.Graph);
            }
            var skus = await graph.GetSubscribedSkusAsync(tenant, ct);
            var users = await graph.GetUsersAsync(tenant, ct);
            var reports = new Dictionary<string, IReadOnlyList<UsageReportRow>>();
            foreach (var report in LicenseUsageClient.Reports)
            {
                reports[report] = await graph.GetReportAsync(tenant, report, run.Period, ct);
            }
            var copilot = Options.IncludeCopilot ? await graph.TryGetCopilotReportAsync(tenant, run.Period, ct) : null;

            var result = LicenseInsightCalculator.Calculate(new LicenseInsightInput(
                run.Period, skus, users, reports["getM365AppUserDetail"], reports["getEmailActivityUserDetail"],
                reports["getTeamsUserActivityUserDetail"], reports["getOffice365ActiveUserDetail"], copilot, Options.IncludeDisabled,
                DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime)));

            run.TenantDisplayName = Clip(organization.DisplayName, LicenseInsightRun.DisplayNameMaxLength);
            await StoreAsync(db, run, result, ct);
            logger.LogInformation("License insight {RunId} of organization {OrganizationId}: {Users} users, {Licenses} licenses, names concealed {Concealed}",
                run.Id, run.OrganizationId, result.Users.Count, result.Licenses.Count, result.NamesConcealed);
        }
        catch (LicenseInsightGraphException ex)
        {
            db.ChangeTracker.Clear();
            run = await db.LicenseInsightRuns.SingleAsync(r => r.Id == runId, ct);
            var status = ex.Kind == LicenseInsightFailure.ConsentRequired ? LicenseInsightRunStatus.ConsentRequired : LicenseInsightRunStatus.Failed;
            logger.LogWarning("License insight {RunId} of organization {OrganizationId} ended {Status} (HTTP {Http})", run.Id, run.OrganizationId, status, ex.HttpStatus);
            await FinishAsync(db, run, status, ex.Message, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Network, an unexpected answer or the database: the run ends failed instead of staying "Running".
            db.ChangeTracker.Clear();
            run = await db.LicenseInsightRuns.SingleAsync(r => r.Id == runId, ct);
            logger.LogWarning(ex, "License insight {RunId} failed", run.Id);
            var graphRead = ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException;
            await FinishAsync(db, run, LicenseInsightRunStatus.Failed, graphRead
                ? "No se pudo leer Microsoft Graph (red o respuesta inesperada). Vuelve a lanzarla."
                : "La lectura falló al guardar los resultados. Vuelve a lanzarla.", ct);
        }
    }

    private async Task FinishAsync(AppDbContext db, LicenseInsightRun run, LicenseInsightRunStatus status, string? error, CancellationToken ct)
    {
        run.Status = status;
        run.Error = Clip(error, LicenseInsightRun.ErrorMaxLength);
        run.CompletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    private async Task StoreAsync(AppDbContext db, LicenseInsightRun run, LicenseInsightResult result, CancellationToken ct)
    {
        // All or nothing: a failure leaves no partial detail behind a failed run.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        run.ReportRefreshDate = result.ReportRefreshDate;
        run.NamesConcealed = result.NamesConcealed;
        run.CopilotAvailable = result.CopilotAvailable;
        run.UsersAnalyzed = result.Users.Count;
        run.UsersLicensed = result.UsersLicensed;
        run.LicensedWithoutMeasurableTools = result.LicensedWithoutMeasurableTools;
        run.ToolSummary = result.Tools.ToList();
        run.PlatformSummary = result.Platforms.ToList();
        run.SegmentSummary = result.Segments.ToList();
        run.DepartmentSummary = result.Departments.ToList();

        foreach (var l in result.Licenses)
        {
            db.LicenseInsightLicenses.Add(new LicenseInsightLicense
            {
                RunId = run.Id,
                OrganizationId = run.OrganizationId,
                SkuId = l.SkuId,
                SkuPartNumber = Clip(l.SkuPartNumber, LicenseInsightLicense.TextMaxLength)!,
                DisplayName = Clip(l.DisplayName, LicenseInsightLicense.TextMaxLength)!,
                CapabilityStatus = Clip(l.CapabilityStatus, 32),
                Purchased = l.Purchased,
                Unlimited = l.Unlimited,
                Assigned = l.Assigned,
                Available = l.Available,
                Warning = l.Warning,
                Suspended = l.Suspended,
                AssignedToDisabled = l.AssignedToDisabled,
                UsersAnalyzed = l.UsersAnalyzed,
                ActiveUsers = l.ActiveUsers,
                InactiveUsers = l.InactiveUsers,
                ActivePercent = l.ActivePercent,
                AverageAdoption = l.AverageAdoption,
                IncludedTools = Clip(string.Join(", ", l.IncludedTools), LicenseInsightUser.ListMaxLength)!,
            });
        }
        await db.SaveChangesAsync(ct);

        // With concealed names usage cannot be matched to anyone: no per-user rows are kept, only the aggregates.
        if (!result.NamesConcealed)
        {
            foreach (var batch in result.Users.Chunk(UserBatch))
            {
                db.LicenseInsightUsers.AddRange(batch.Select(u => ToEntity(run, u, result.CopilotAvailable)));
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                db.Attach(run);
            }
        }

        run.Status = LicenseInsightRunStatus.Succeeded;
        run.Error = null;
        run.CompletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static LicenseInsightUser ToEntity(LicenseInsightRun run, LicenseInsightUserRecord u, bool copilot) => new()
    {
        RunId = run.Id,
        OrganizationId = run.OrganizationId,
        UserPrincipalName = Clip(u.UserPrincipalName, LicenseInsightUser.TextMaxLength)!,
        DisplayName = Clip(u.DisplayName, LicenseInsightUser.TextMaxLength),
        Department = Clip(u.Department, LicenseInsightUser.TextMaxLength)!,
        JobTitle = Clip(u.JobTitle, LicenseInsightUser.TextMaxLength),
        City = Clip(u.City, LicenseInsightUser.TextMaxLength),
        Country = Clip(u.Country, LicenseInsightUser.TextMaxLength),
        CompanyName = Clip(u.CompanyName, LicenseInsightUser.TextMaxLength),
        AccountEnabled = u.AccountEnabled,
        Licensed = u.Licensed,
        Licenses = Clip(string.Join("; ", u.Licenses), LicenseInsightUser.ListMaxLength)!,
        IncludedTools = Clip(string.Join(",", u.IncludedKeys), LicenseInsightUser.ListMaxLength)!,
        UnusedTools = Clip(string.Join(",", u.UnusedKeys), LicenseInsightUser.ListMaxLength)!,
        IncludedWithoutUsageData = Clip(string.Join(",", u.IncludedWithoutUsageDataKeys), LicenseInsightUser.ListMaxLength)!,
        MeasurableTools = u.MeasurableTools,
        ToolsUsed = u.ToolsUsed,
        AdoptionPercent = u.AdoptionPercent,
        Segment = u.Segment,
        Word = u.Word,
        Excel = u.Excel,
        PowerPoint = u.PowerPoint,
        Outlook = u.Outlook,
        OneNote = u.OneNote,
        Email = u.Used["Correo"],
        Teams = u.Used["Teams"],
        OneDrive = u.Used["OneDrive"],
        SharePoint = u.Used["SharePoint"],
        Copilot = copilot && u.Used["Copilot"],
        UsesWindows = u.UsesWindows,
        UsesMac = u.UsesMac,
        UsesWeb = u.UsesWeb,
        UsesMobile = u.UsesMobile,
        EmailsSent = u.EmailsSent,
        EmailsReceived = u.EmailsReceived,
        EmailsRead = u.EmailsRead,
        TeamChatMessages = u.TeamChatMessages,
        PrivateChatMessages = u.PrivateChatMessages,
        TeamsCalls = u.TeamsCalls,
        TeamsMeetings = u.TeamsMeetings,
        LastActivityDate = u.LastActivityDate,
    };

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;
}

/// <summary>
/// Executes the runs the console queues and, every CheckInterval, closes stale runs, queues the week's scheduled runs and
/// executes any pending run (one at a time per replica). Does nothing at all while LicenseInsight:Enabled=false.
/// Background work runs as the system actor.
/// </summary>
public sealed class LicenseInsightWorker(
    LicenseInsightQueue queue,
    IServiceScopeFactory scopes,
    IOptions<LicenseInsightOptions> options,
    Operations.AppInstance instance,
    TimeProvider clock,
    ILogger<LicenseInsightWorker> logger) : BackgroundService
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return Task.CompletedTask;
        }
        logger.LogInformation("License insight worker started (weekly schedule {Schedule})", options.Value.Schedule.Enabled ? "on" : "off");
        return Task.WhenAll(ProcessQueueAsync(stoppingToken), ScheduleAsync(stoppingToken));
    }

    private async Task ProcessQueueAsync(CancellationToken ct)
    {
        await foreach (var runId in queue.ReadAllAsync(ct))
        {
            await ExecuteAsync(runId, ct);
        }
    }

    private async Task ScheduleAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(options.Value.Schedule.CheckInterval, clock);
        do
        {
            try
            {
                List<Guid> pending;
                using (var scope = scopes.CreateScope())
                {
                    await using var db = CreateDb(scope, "license-insight-schedule");
                    var service = scope.ServiceProvider.GetRequiredService<LicenseInsightService>();
                    await service.ReleaseStaleAsync(db, ct);
                    await service.QueueScheduledAsync(db, ct);
                    pending = await LicenseInsightService.PendingAsync(db, ct);
                }
                foreach (var runId in pending)
                {
                    await ExecuteAsync(runId, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "License insight scheduler failed");
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task ExecuteAsync(Guid runId, CancellationToken ct)
    {
        await _oneAtATime.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            await using var db = CreateDb(scope, runId.ToString());
            var service = scope.ServiceProvider.GetRequiredService<LicenseInsightService>();
            if (await service.ClaimAsync(db, runId, instance.Id, ct))
            {
                await service.RunAsync(db, runId, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "License insight run {RunId} crashed", runId);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private AppDbContext CreateDb(IServiceScope scope, string correlationId) =>
        new(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new SystemActor(correlationId), clock);
}
