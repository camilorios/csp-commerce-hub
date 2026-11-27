using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Billing;

/// <summary>
/// Monthly import of Microsoft's invoice (Billing:AutoImport). Off by default. Needs Billing:Enabled (the Graph
/// permission PartnerBilling.Read.All); invoice discovery also uses the Partner Center app (PartnerCenter:Enabled).
/// </summary>
public sealed class BillingAutoImportOptions
{
    /// <summary>Schedules the import. A manual run from the console works without it (but needs Billing:Enabled).</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Day of the month (UTC) from which the import is attempted. Microsoft makes new commerce invoices available by the
    /// 8th of the following month; it retries once a day until the end of the month while the invoice is missing.
    /// </summary>
    [Range(1, 28)]
    public int DayOfMonth { get; set; } = 9;

    /// <summary>Hour of the day (UTC) of each attempt. 12:00 UTC is 06:00 in Guatemala.</summary>
    [Range(0, 23)]
    public int HourUtc { get; set; } = 12;

    /// <summary>How often the scheduler checks whether an attempt is due.</summary>
    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Discovered invoices older than this (by invoice date) are ignored.</summary>
    [Range(1, 366)]
    public int LookbackDays { get; set; } = 45;

    /// <summary>
    /// Ask Partner Center for the invoice list (<c>GET /v1/invoices</c>). When it fails or returns nothing, only the
    /// invoices Finance registered in the console are imported.
    /// </summary>
    public bool DiscoverInvoices { get; set; } = true;

    /// <summary>Build the draft statements per customer after importing.</summary>
    public bool GenerateDrafts { get; set; } = true;

    /// <summary>
    /// Approve the generated statements automatically so each customer sees it in self-service right away. Off by
    /// default: Finance reviews and approves (statements are not fiscal invoices either way).
    /// </summary>
    public bool PublishStatements { get; set; }
}

public sealed record BillingImportRunDto(
    Guid Id, BillingImportTrigger Trigger, BillingImportStatus Status, string Period, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    int InvoicesFound, int InvoicesImported, int InvoicesSkipped, int InvoicesFailed, int StatementsGenerated, int StatementsPublished,
    string? Details, string? Error);

/// <summary>
/// State of the monthly import. <see cref="Enabled"/> and <see cref="DayOfMonth"/> are the effective values: the console
/// setting when Finance saved one (ADMIN-AUTOIMPORT-01), otherwise the configuration; their source says which.
/// </summary>
public sealed record BillingAutoImportStatusDto(
    bool Enabled, bool GraphEnabled, bool DiscoverInvoices, int DayOfMonth, int HourUtc, bool GenerateDrafts, bool PublishStatements,
    DateTimeOffset? NextAttemptAt, IReadOnlyList<BillingImportRunDto> Runs,
    BillingSettingSource EnabledSource, BillingSettingSource DayOfMonthSource, bool ConfigurationEnabled, int ConfigurationDayOfMonth,
    Guid? SettingsConcurrencyStamp, DateTimeOffset? SettingsUpdatedAt, Guid? SettingsUpdatedBy);

/// <summary>
/// ADMIN-AUTOIMPORT-01: replaces the console settings of the monthly import. A null value returns that setting to the
/// configuration. <see cref="ConcurrencyStamp"/> is the one the status returned (null while no setting was ever saved).
/// </summary>
public sealed record UpdateBillingAutoImportSettingsRequest(bool? Enabled, int? DayOfMonth, Guid? ConcurrencyStamp);

/// <summary>Effective schedule settings of the monthly import: the console row over the configuration.</summary>
public sealed record EffectiveAutoImportSettings(BillingAutoImportOptions Options, BillingSettingSource EnabledSource, BillingSettingSource DayOfMonthSource, BillingSettings? Row);

public sealed class BillingImportQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid runId, CancellationToken ct) => _channel.Writer.WriteAsync(runId, ct);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Discovers the newest invoice, imports its billed reconciliation through Graph (API v2), and builds (optionally
/// publishes) the statement of each customer. Idempotent: an invoice already ingested is skipped, statements already
/// approved are never touched, and a scheduled attempt is unique per day across replicas.
/// </summary>
public sealed class BillingAutoImportService(
    BillingService billing,
    IPartnerCenterClient partnerCenter,
    IOptions<BillingOptions> billingOptions,
    IOptions<PartnerCenterOptions> partnerCenterOptions,
    TimeProvider clock,
    ILogger<BillingAutoImportService> logger)
{
    private BillingAutoImportOptions Options => billingOptions.Value.AutoImport;

    /// <summary>
    /// ADMIN-AUTOIMPORT-01: the schedule as it is now: Enabled and DayOfMonth from the console setting when there is one,
    /// otherwise from Billing:AutoImport. Read on every scheduler check, so a change applies without a restart.
    /// </summary>
    public static async Task<EffectiveAutoImportSettings> EffectiveAsync(AppDbContext db, BillingAutoImportOptions configured, CancellationToken ct)
    {
        var row = await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == BillingSettings.SingletonId, ct);
        var effective = new BillingAutoImportOptions
        {
            Enabled = row?.AutoImportEnabled ?? configured.Enabled,
            DayOfMonth = row?.AutoImportDayOfMonth ?? configured.DayOfMonth,
            HourUtc = configured.HourUtc,
            CheckInterval = configured.CheckInterval,
            LookbackDays = configured.LookbackDays,
            DiscoverInvoices = configured.DiscoverInvoices,
            GenerateDrafts = configured.GenerateDrafts,
            PublishStatements = configured.PublishStatements,
        };
        return new(effective,
            row?.AutoImportEnabled is null ? BillingSettingSource.Configuration : BillingSettingSource.Console,
            row?.AutoImportDayOfMonth is null ? BillingSettingSource.Configuration : BillingSettingSource.Console,
            row);
    }

    /// <summary>Billing month an attempt at <paramref name="now"/> is for: the previous calendar month.</summary>
    public static string PeriodFor(DateTimeOffset now) => now.UtcDateTime.AddMonths(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>First moment of the month at which a scheduled attempt is allowed.</summary>
    public static DateTimeOffset WindowStart(DateTimeOffset now, BillingAutoImportOptions o) =>
        new(now.UtcDateTime.Year, now.UtcDateTime.Month, o.DayOfMonth, o.HourUtc, 0, 0, TimeSpan.Zero);

    /// <summary>When the scheduler will try next (null when scheduling is off or this month is done).</summary>
    public async Task<DateTimeOffset?> NextAttemptAsync(AppDbContext db, CancellationToken ct) =>
        await NextAttemptAsync(db, (await EffectiveAsync(db, Options, ct)).Options, ct);

    /// <summary>When the scheduler will try next with the given effective settings.</summary>
    public async Task<DateTimeOffset?> NextAttemptAsync(AppDbContext db, BillingAutoImportOptions o, CancellationToken ct)
    {
        if (!o.Enabled || !billingOptions.Value.Enabled)
        {
            return null;
        }
        var now = clock.GetUtcNow();
        var start = WindowStart(now, o);
        if (now < start)
        {
            return start;
        }
        var period = PeriodFor(now);
        var runs = await db.BillingImportRuns.AsNoTracking().Where(r => r.Period == period && r.Trigger == BillingImportTrigger.Scheduled).ToListAsync(ct);
        var today = now.UtcDateTime.Date;
        var nextMonth = WindowStart(now.AddMonths(1), o);
        if (runs.Any(r => r.Status == BillingImportStatus.Succeeded))
        {
            return nextMonth;
        }
        if (runs.Any(r => r.ScheduleKey == ScheduleKey(period, now)))
        {
            var tomorrow = new DateTimeOffset(today.AddDays(1).AddHours(o.HourUtc), TimeSpan.Zero);
            return tomorrow.Month == now.Month ? tomorrow : nextMonth;
        }
        return now;
    }

    private static string ScheduleKey(string period, DateTimeOffset now) =>
        $"{period}@{now.UtcDateTime:yyyy-MM-dd}";

    /// <summary>
    /// Called by the scheduler: starts today's attempt when it is due, the month is not done yet, and no other replica
    /// took it. Returns the run, or null when nothing was due.
    /// </summary>
    public async Task<BillingImportRun?> TryStartScheduledAsync(AppDbContext db, Guid instanceId, CancellationToken ct)
    {
        if (!billingOptions.Value.Enabled)
        {
            return null;
        }
        var o = (await EffectiveAsync(db, Options, ct)).Options;
        var now = clock.GetUtcNow();
        if (!o.Enabled || now < WindowStart(now, o))
        {
            return null;
        }
        var period = PeriodFor(now);
        if (await db.BillingImportRuns.AnyAsync(r => r.Period == period && r.Trigger == BillingImportTrigger.Scheduled && r.Status == BillingImportStatus.Succeeded, ct))
        {
            return null;
        }
        if (await db.BillingImportRuns.AnyAsync(r => r.Status == BillingImportStatus.Running, ct))
        {
            return null;
        }
        var run = new BillingImportRun
        {
            Trigger = BillingImportTrigger.Scheduled,
            Period = period,
            ScheduleKey = ScheduleKey(period, now),
            StartedAt = now,
            OwnerInstanceId = instanceId,
        };
        db.BillingImportRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another replica (or an earlier tick today) already holds this attempt.
            db.ChangeTracker.Clear();
            return null;
        }
        return run;
    }

    /// <summary>Executes a run created by the scheduler or by the console. Never throws for import errors.</summary>
    public async Task RunAsync(AppDbContext db, Guid runId, CancellationToken ct)
    {
        var run = await db.BillingImportRuns.SingleAsync(r => r.Id == runId, ct);
        if (run.Status != BillingImportStatus.Running)
        {
            return;
        }
        var details = new StringBuilder();
        var notes = new List<string>();
        try
        {
            var since = clock.GetUtcNow().AddDays(-Options.LookbackDays);
            var candidates = new Dictionary<string, PcInvoice?>(StringComparer.OrdinalIgnoreCase);
            if (Options.DiscoverInvoices && partnerCenterOptions.Value.Enabled)
            {
                try
                {
                    await foreach (var invoice in partnerCenter.GetInvoicesAsync(run.Id.ToString(), ct))
                    {
                        if (invoice.Id.StartsWith('G') && (invoice.InvoiceDate is null || invoice.InvoiceDate >= since))
                        {
                            candidates[invoice.Id.Trim().ToUpperInvariant()] = invoice;
                        }
                    }
                    if (candidates.Count == 0)
                    {
                        notes.Add("Partner Center no devolvió facturas de comercio nuevo recientes.");
                    }
                }
                catch (PartnerCenterException ex)
                {
                    notes.Add($"Partner Center no devolvió la lista de facturas (HTTP {ex.StatusCode}{(ex.ErrorCode is { } c ? $", código {c}" : "")}); se usan las facturas registradas en la consola.");
                }
                catch (HttpRequestException ex)
                {
                    notes.Add($"Partner Center no respondió ({ex.HttpRequestError}); se usan las facturas registradas en la consola.");
                }
            }
            // Invoices Finance registered (or that failed before) and are still pending.
            var pending = await db.PartnerInvoices.AsNoTracking()
                .Where(i => i.IngestStatus == InvoiceIngestStatus.NotIngested || i.IngestStatus == InvoiceIngestStatus.Failed)
                .Where(i => i.Source == InvoiceSource.Graph)
                .Select(i => new { i.InvoiceNumber, i.CreatedAt }).ToListAsync(ct);
            foreach (var p in pending.Where(p => p.CreatedAt >= since))
            {
                candidates.TryAdd(p.InvoiceNumber, null);
            }
            run.InvoicesFound = candidates.Count;

            foreach (var (number, discovered) in candidates.OrderBy(c => c.Key, StringComparer.Ordinal))
            {
                var outcome = await ImportOneAsync(db, runId, run.OwnerInstanceId, number, discovered, ct);
                details.AppendLine($"{number}: {outcome}");
            }

            run = await db.BillingImportRuns.SingleAsync(r => r.Id == runId, ct);
            run.Status = run.InvoicesFailed > 0
                ? run.InvoicesImported > 0 ? BillingImportStatus.CompletedWithErrors : BillingImportStatus.Failed
                : run.InvoicesImported > 0 ? BillingImportStatus.Succeeded : BillingImportStatus.NoNewInvoices;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            logger.LogError(ex, "Billing import run {RunId} crashed", runId);
            db.ChangeTracker.Clear();
            run = await db.BillingImportRuns.SingleAsync(r => r.Id == runId, CancellationToken.None);
            run.Status = BillingImportStatus.Failed;
            notes.Add($"Error inesperado ({ex.GetType().Name}).");
        }
        run.CompletedAt = clock.GetUtcNow();
        run.Details = Clip(details.ToString().TrimEnd(), 4000);
        run.Error = notes.Count == 0 ? null : Clip(string.Join(" ", notes), 2000);
        await db.SaveChangesAsync(CancellationToken.None);
        logger.LogInformation("Billing import {RunId} ({Trigger}, {Period}) finished {Status}: {Imported} imported, {Skipped} skipped, {Failed} failed",
            run.Id, run.Trigger, run.Period, run.Status, run.InvoicesImported, run.InvoicesSkipped, run.InvoicesFailed);
    }

    /// <summary>
    /// Imports one invoice. The ingestion clears the change tracker, so the run is re-read before every counter update.
    /// </summary>
    private async Task<string> ImportOneAsync(AppDbContext db, Guid runId, Guid? ownerInstanceId, string number, PcInvoice? discovered, CancellationToken ct)
    {
        async Task<string> CountAsync(Action<BillingImportRun> update, string outcome)
        {
            update(await db.BillingImportRuns.SingleAsync(r => r.Id == runId, ct));
            await db.SaveChangesAsync(ct);
            return outcome;
        }

        var invoice = await db.PartnerInvoices.FirstOrDefaultAsync(i => i.InvoiceNumber == number, ct);
        switch (invoice?.IngestStatus)
        {
            case InvoiceIngestStatus.Ingested:
                return await CountAsync(r => r.InvoicesSkipped++, "ya importada; sin cambios");
            // One stuck without progress (BILL-01) is not running: the import takes it over instead of skipping it forever.
            case InvoiceIngestStatus.Ingesting when !StaleIngestion.IsStale(invoice, clock.GetUtcNow(), billingOptions.Value.StaleIngestAfter):
                return await CountAsync(r => r.InvoicesSkipped++, "ya se está importando; sin cambios");
        }
        if (invoice is not null && await db.CustomerStatements.AnyAsync(s => s.PartnerInvoiceId == invoice.Id && s.Status != StatementStatus.Draft, ct))
        {
            return await CountAsync(r => r.InvoicesSkipped++, "tiene estados de cuenta aprobados; no se reimporta");
        }
        if (invoice is null)
        {
            invoice = new PartnerInvoice { InvoiceNumber = number, Source = InvoiceSource.Graph };
            db.PartnerInvoices.Add(invoice);
        }
        if (discovered is not null)
        {
            invoice.InvoiceDate = discovered.InvoiceDate;
            invoice.InvoiceType = Clip(discovered.InvoiceType, 32);
            invoice.BillingPeriodStart ??= discovered.BillingPeriodStartDate;
            invoice.BillingPeriodEnd ??= discovered.BillingPeriodEndDate;
        }
        invoice.IngestStatus = InvoiceIngestStatus.Ingesting;
        invoice.OwnerInstanceId = ownerInstanceId;
        invoice.IngestStage = InvoiceIngestStage.Queued;
        invoice.IngestProgressAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        var invoiceId = invoice.Id;

        await billing.IngestAsync(db, invoiceId, ct);

        db.ChangeTracker.Clear();
        invoice = await db.PartnerInvoices.SingleAsync(i => i.Id == invoiceId, ct);
        if (invoice.IngestStatus != InvoiceIngestStatus.Ingested)
        {
            return await CountAsync(r => r.InvoicesFailed++, $"error: {invoice.Error}");
        }
        var outcome = $"importada, {invoice.LineCount} líneas";
        int generatedCount = 0, published = 0;
        if (Options.GenerateDrafts)
        {
            var generated = await billing.GenerateDraftStatementsAsync(db, invoiceId, ct);
            generatedCount = generated.Created + generated.Rebuilt;
            outcome += $"; {generatedCount} estados de cuenta en borrador";
            if (generated.UnassignedLines > 0)
            {
                outcome += $" ({generated.UnassignedLines} líneas de clientes sin organización)";
            }
            if (Options.PublishStatements)
            {
                var now = clock.GetUtcNow();
                var drafts = await db.CustomerStatements.Include(s => s.Lines)
                    .Where(s => s.PartnerInvoiceId == invoiceId && s.Status == StatementStatus.Draft).ToListAsync(ct);
                foreach (var draft in drafts.Where(d => d.Lines.Any(l => !l.IsDeleted)))
                {
                    draft.Approve(null, now);
                    published++;
                }
                outcome += $"; {published} publicados en el autoservicio";
            }
        }
        return await CountAsync(r =>
        {
            r.InvoicesImported++;
            r.StatementsGenerated += generatedCount;
            r.StatementsPublished += published;
        }, outcome);
    }

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;

    public static BillingImportRunDto ToDto(BillingImportRun r) => new(
        r.Id, r.Trigger, r.Status, r.Period, r.StartedAt, r.CompletedAt, r.InvoicesFound, r.InvoicesImported, r.InvoicesSkipped,
        r.InvoicesFailed, r.StatementsGenerated, r.StatementsPublished, r.Details, r.Error);
}

/// <summary>
/// Runs console-requested imports and, when Billing:Enabled, checks every CheckInterval whether this month's attempt is
/// due. Whether the schedule is on is read on every check (console setting over Billing:AutoImport:Enabled,
/// ADMIN-AUTOIMPORT-01), so switching it from the console needs no restart. Background work runs as the system actor.
/// </summary>
public sealed class BillingAutoImportWorker(
    BillingImportQueue queue,
    IServiceScopeFactory scopes,
    IOptions<BillingOptions> options,
    Operations.AppInstance instance,
    TimeProvider clock,
    ILogger<BillingAutoImportWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var manual = ProcessQueueAsync(stoppingToken);
        if (!options.Value.Enabled)
        {
            if (options.Value.AutoImport.Enabled)
            {
                logger.LogWarning("Billing:AutoImport:Enabled is true but Billing:Enabled is false: the monthly import will not run");
            }
            return manual;
        }
        logger.LogInformation("Monthly billing import scheduler started (configuration default: {Enabled}; the console setting prevails)",
            options.Value.AutoImport.Enabled ? "on" : "off");
        return Task.WhenAll(manual, ScheduleAsync(stoppingToken));
    }

    private async Task ProcessQueueAsync(CancellationToken ct)
    {
        await foreach (var runId in queue.ReadAllAsync(ct))
        {
            await ExecuteRunAsync(runId, ct);
        }
    }

    private async Task ScheduleAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(options.Value.AutoImport.CheckInterval, clock);
        // Configured on: check right away (as before). Configured off: only a console setting can turn it on, and the
        // first check waits one interval, so hosts where it is off do not query the database while starting.
        if (!options.Value.AutoImport.Enabled && !await timer.WaitForNextTickAsync(ct))
        {
            return;
        }
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await using var db = CreateDb(scope, "billing-auto-import");
                var run = await scope.ServiceProvider.GetRequiredService<BillingAutoImportService>().TryStartScheduledAsync(db, instance.Id, ct);
                if (run is not null)
                {
                    await ExecuteRunAsync(run.Id, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Monthly billing import scheduler failed");
            }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task ExecuteRunAsync(Guid runId, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await using var db = CreateDb(scope, runId.ToString());
            await scope.ServiceProvider.GetRequiredService<BillingAutoImportService>().RunAsync(db, runId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Billing import run {RunId} crashed", runId);
        }
    }

    private AppDbContext CreateDb(IServiceScope scope, string correlationId) =>
        new(scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>(), new SystemActor(correlationId), clock);
}
