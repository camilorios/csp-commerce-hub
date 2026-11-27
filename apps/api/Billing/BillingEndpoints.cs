using System.Threading.Channels;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Billing;

public sealed record RegisterInvoiceRequest(string? InvoiceNumber);

public sealed record PartnerInvoiceDto(
    Guid Id, string InvoiceNumber, InvoiceIngestStatus IngestStatus, int LineCount, decimal TotalCharges, string? Currency,
    DateTimeOffset? IngestedAt, string? Error, DateTimeOffset CreatedAt, InvoiceSource Source = InvoiceSource.Graph,
    string? SourceFileName = null, DateTimeOffset? BillingPeriodStart = null, DateTimeOffset? BillingPeriodEnd = null,
    InvoiceIngestStage? IngestStage = null, int IngestProcessedLines = 0, DateTimeOffset? IngestProgressAt = null, string? CorrelationRef = null);

/// <summary>
/// DIFF-LINE-01 adds the per-line results: <see cref="LineResults"/> (unresolved and costliest first, at most
/// <see cref="ReconciliationResults.MaxLineResults"/>; <see cref="LineResultsTruncated"/> says when there are more),
/// <see cref="StatusCounts"/> over every line, and the unresolved lines and their difference (Microsoft cost − billed to
/// the customer, at Microsoft's cost; positive = the partner loses margin).
/// </summary>
public sealed record ReconciliationSummaryDto(
    int Lines, decimal Subtotal, decimal Tax, decimal Total, decimal StatementsCost, decimal Variance,
    IReadOnlyList<ChargeTypeTotal> ByChargeType, IReadOnlyList<UnassignedCustomer> UnassignedCustomers,
    IReadOnlyList<ReconciliationLineResultDto>? LineResults = null, ReconciliationStatusCounts? StatusCounts = null,
    int UnresolvedLines = 0, decimal UnresolvedDifferenceUsd = 0, bool LineResultsTruncated = false);

public sealed record ChargeTypeTotal(string ChargeType, int Lines, decimal Subtotal);

public sealed record UnassignedCustomer(Guid CustomerTenantId, string? CustomerName, int Lines, decimal Subtotal);

public sealed record ProfitabilityRow(
    Guid OrganizationId, string OrganizationName, Guid? StatementId, StatementStatus? Status, decimal Cost, decimal Revenue,
    decimal Margin, decimal? MarginPercent, int UnmappedLines);

public sealed record StatementLineDto(Guid Id, StatementLineKind Kind, StatementLineCategory Category, string Description, string? SubscriptionId,
    decimal Quantity, decimal Revenue, decimal? Cost, string? PricingBasis, DateTimeOffset? ChargeStartDate, DateTimeOffset? ChargeEndDate);

/// <summary>Revenue per invoice section, so the customer sees licenses and Azure consumption separately.</summary>
public sealed record StatementTotalsDto(decimal Licenses, decimal AzureConsumption, decimal Adjustments, decimal ManagedServices = 0);

public sealed record StatementDto(
    Guid Id, string Number, Guid OrganizationId, string MicrosoftInvoiceNumber, StatementStatus Status, string Currency,
    decimal Revenue, decimal? Cost, decimal? Margin, int? UnmappedLines, string? FiscalAuthorizationNumber,
    Guid ConcurrencyStamp, IReadOnlyList<StatementLineDto> Lines, DateTimeOffset? PeriodStart = null, DateTimeOffset? PeriodEnd = null,
    StatementTotalsDto? Totals = null, DateTimeOffset? IssuedAt = null);

public sealed record AdjustmentRequest(string? Description, decimal AmountUsd);

public sealed record StatementActionRequest(Guid ConcurrencyStamp);

/// <summary>An ingestion to run: from Microsoft Graph, or from a file uploaded to this instance's temp folder.</summary>
public sealed record BillingWork(Guid InvoiceId, string? UploadPath = null, string? FileName = null);

public sealed class BillingQueue
{
    private readonly Channel<BillingWork> _channel = Channel.CreateUnbounded<BillingWork>(new UnboundedChannelOptions { SingleReader = true });

    public ValueTask EnqueueAsync(Guid invoiceId, CancellationToken ct) => _channel.Writer.WriteAsync(new BillingWork(invoiceId), ct);

    public ValueTask EnqueueAsync(BillingWork work, CancellationToken ct) => _channel.Writer.WriteAsync(work, ct);

    public IAsyncEnumerable<BillingWork> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class BillingWorker(BillingQueue queue, IServiceScopeFactory scopes, TimeProvider clock, ILogger<BillingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
                await using var db = new AppDbContext(options, new SystemActor(work.InvoiceId.ToString()), clock);
                var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
                if (work.UploadPath is { } path)
                {
                    await billing.IngestFileAsync(db, work.InvoiceId, path, work.FileName, stoppingToken);
                }
                else
                {
                    await billing.IngestAsync(db, work.InvoiceId, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Billing ingestion for invoice {InvoiceId} crashed", work.InvoiceId);
                await TryMarkFailedAsync(work.InvoiceId, ex);
            }
        }
    }

    /// <summary>Last resort (e.g. the database failed while the ingestion started): never leave the invoice "Ingesting".</summary>
    private async Task TryMarkFailedAsync(Guid invoiceId, Exception ex)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
            await using var db = new AppDbContext(options, new SystemActor(invoiceId.ToString()), clock);
            var invoice = await db.PartnerInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId);
            if (invoice is { IngestStatus: InvoiceIngestStatus.Ingesting })
            {
                StaleIngestion.Release(invoice, clock.GetUtcNow(), $"Error inesperado al ingerir la factura ({ex.GetType().Name}). Reintenta; si se repite, comparte la referencia con soporte.");
                await db.SaveChangesAsync();
            }
        }
        catch (Exception inner)
        {
            logger.LogError(inner, "Could not mark the ingestion of invoice {InvoiceId} as failed; the stale check will release it", invoiceId);
        }
    }
}

public static class BillingEndpoints
{
    public static IServiceCollection AddBilling(this IServiceCollection services)
    {
        services.AddOptions<BillingOptions>().BindConfiguration(BillingOptions.Section)
            .Validate(o => o.StatementTenantIds is null || o.StatementTenantIds.All(id => Guid.TryParse(id, out _)),
                "Billing:StatementTenantIds must contain tenant GUIDs.")
            .Validate(o => o.AutoImport.DayOfMonth is >= 1 and <= 28, "Billing:AutoImport:DayOfMonth must be between 1 and 28.")
            .Validate(o => o.AutoImport.HourUtc is >= 0 and <= 23, "Billing:AutoImport:HourUtc must be between 0 and 23.")
            .Validate(o => o.AutoImport.LookbackDays is >= 1 and <= 366, "Billing:AutoImport:LookbackDays must be between 1 and 366.")
            .Validate(o => o.AutoImport.CheckInterval > TimeSpan.Zero, "Billing:AutoImport:CheckInterval must be positive.")
            .Validate(o => o.IngestTimeout > TimeSpan.Zero && o.MaxWait > TimeSpan.Zero, "Billing:IngestTimeout and Billing:MaxWait must be positive.")
            .Validate(o => o.StaleIngestAfter > o.PollInterval, "Billing:StaleIngestAfter must be longer than Billing:PollInterval.")
            .ValidateOnStart();
        services.AddSingleton<IGraphTokenProvider, AzureIdentityGraphTokenProvider>();
        services.AddTransient<GraphAuthHandler>();
        services.AddHttpClient(GraphBillingClient.GraphClient, (sp, http) =>
            {
                var o = sp.GetRequiredService<IOptions<BillingOptions>>().Value;
                http.BaseAddress = new Uri(o.GraphBaseUrl.EndsWith('/') ? o.GraphBaseUrl : o.GraphBaseUrl + "/");
            })
            .AddHttpMessageHandler<GraphAuthHandler>();
        // Blob URLs embed a SAS token: no request logging for this client.
        services.AddHttpClient(GraphBillingClient.BlobClient).RemoveAllLoggers();
        services.AddSingleton<IGraphBillingClient, GraphBillingClient>();
        services.AddSingleton<IElectronicInvoicingProvider, NotConfiguredElectronicInvoicingProvider>();
        services.AddScoped<BillingService>();
        services.AddOptions<BrandingOptions>().BindConfiguration(BrandingOptions.Section)
            .Validate(o => !string.IsNullOrWhiteSpace(o.Name), "Branding:Name is required.")
            .Validate(o => BrandingOptions.IsHexColor(o.PrimaryColor), "Branding:PrimaryColor must be a #rrggbb color.")
            .Validate(o => BrandingOptions.IsValidCulture(o.Culture), "Branding:Culture must be a known culture (e.g. es-GT).")
            .Validate(o => BrandingOptions.IsValidTimeZone(o.TimeZone), "Branding:TimeZone must be an IANA time zone (e.g. America/Guatemala).")
            .ValidateOnStart();
        services.AddSingleton<StatementPdfRenderer>();
        services.AddSingleton<BillingQueue>();
        services.AddHostedService<BillingWorker>();
        services.AddScoped<BillingAutoImportService>();
        services.AddSingleton<BillingImportQueue>();
        services.AddHostedService<BillingAutoImportWorker>();
        return services;
    }

    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder app)
    {
        var finance = app.MapGroup("/api/v1/billing").WithTags("Billing");
        finance.MapGet("/invoices", ListInvoicesAsync).Produces<List<PartnerInvoiceDto>>().RequireAuthorization(Policies.PartnerStaff);
        finance.MapPost("/invoices", RegisterInvoiceAsync).Produces<PartnerInvoiceDto>().RequireAuthorization(Policies.ManageFinance);
        finance.MapPost("/invoices/upload", UploadAsync).Produces<PartnerInvoiceDto>(StatusCodes.Status202Accepted)
            .RequireAuthorization(Policies.ManageFinance).DisableAntiforgery()
            .WithSummary("Carga la conciliación de factura (NCE) descargada de Partner Center (.csv, .zip, .gz o JSON lines).")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ReconciliationFile.MaxUploadBytes),
                new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = ReconciliationFile.MaxUploadBytes });
        finance.MapGet("/import-runs", ImportRunsAsync).Produces<BillingAutoImportStatusDto>().RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Estado de la importación mensual automática y sus últimas ejecuciones.");
        finance.MapPost("/import-runs", StartImportRunAsync).Produces<BillingImportRunDto>(StatusCodes.Status202Accepted).RequireAuthorization(Policies.ManageFinance)
            .WithSummary("Lanza ahora la importación desde Partner Center/Graph (la misma del job mensual).");
        finance.MapPut("/import-runs/schedule", UpdateImportScheduleAsync).Produces<BillingAutoImportStatusDto>()
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict).RequireAuthorization(Policies.ManageFinance)
            .WithSummary("Enciende o apaga la importación mensual automática desde la consola (sustituye a Billing:AutoImport:Enabled; null vuelve a la configuración).");
        finance.MapPost("/invoices/{id:guid}/ingest", IngestAsync).Produces<PartnerInvoiceDto>().RequireAuthorization(Policies.ManageFinance);
        finance.MapGet("/invoices/{id:guid}/reconciliation", ReconciliationAsync).Produces<ReconciliationSummaryDto>().RequireAuthorization(Policies.PartnerStaff);
        finance.MapGet("/reconciliation/open-differences", OpenDifferencesAsync).Produces<OpenDifferencesDto>().RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Líneas con diferencia sin resolver de la última factura de Microsoft importada (contador de «Facturación» en la consola).");
        finance.MapPost("/invoices/{id:guid}/statements", GenerateAsync).Produces<StatementGenerationResult>().RequireAuthorization(Policies.ManageFinance);
        finance.MapGet("/invoices/{id:guid}/profitability", ProfitabilityAsync).Produces<List<ProfitabilityRow>>().RequireAuthorization(Policies.PartnerStaff);
        finance.MapGet("/invoices/{id:guid}/erp-export", ErpExportAsync).Produces<List<ErpStatementExport>>().RequireAuthorization(Policies.ManageFinance);
        finance.MapGet("/statements/{id:guid}", GetStatementAsync).Produces<StatementDto>();
        finance.MapPost("/statements/{id:guid}/adjustments", AdjustAsync).Produces<StatementDto>().RequireAuthorization(Policies.ManageFinance);
        finance.MapPost("/statements/{id:guid}/approve", ApproveAsync).Produces<StatementDto>().RequireAuthorization(Policies.ManageFinance);
        finance.MapPost("/statements/{id:guid}/issue", IssueAsync).Produces<StatementDto>().RequireAuthorization(Policies.ManageFinance);
        app.MapGet("/api/v1/organizations/{organizationId:guid}/statements", CustomerStatementsAsync).Produces<List<StatementDto>>().WithTags("Billing");
        app.MapGet("/api/v1/organizations/{organizationId:guid}/statements/{id:guid}/pdf", StatementPdfAsync)
            .Produces<Stream>(StatusCodes.Status200OK, "application/pdf").Produces(StatusCodes.Status404NotFound)
            .WithTags("Billing").WithSummary("Estado de cuenta mensual en PDF (sin costos), con la marca del partner.");
        return app;
    }

    private static IResult Conflict(string title) => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    private static PartnerInvoiceDto ToDto(PartnerInvoice i) =>
        new(i.Id, i.InvoiceNumber, i.IngestStatus, i.LineCount, i.TotalCharges, i.Currency, i.IngestedAt, i.Error, i.CreatedAt,
            i.Source, i.SourceFileName, i.BillingPeriodStart, i.BillingPeriodEnd,
            i.IngestStatus == InvoiceIngestStatus.Ingesting ? i.IngestStage : null, i.IngestProcessedLines, i.IngestProgressAt,
            i.IngestAttemptId is { } attempt ? BillingService.Ref(attempt) : null);

    /// <summary>Queued for this instance's worker: the stale check counts from now.</summary>
    private static void MarkQueued(PartnerInvoice invoice, Guid instanceId, DateTimeOffset now)
    {
        invoice.IngestStatus = InvoiceIngestStatus.Ingesting;
        invoice.OwnerInstanceId = instanceId;
        invoice.Error = null;
        invoice.IngestStage = InvoiceIngestStage.Queued;
        invoice.IngestProcessedLines = 0;
        invoice.IngestProgressAt = now;
    }

    /// <summary>"Ingesting" that is really running, as opposed to one stuck without progress (then a retry is allowed).</summary>
    private static bool IsRunning(PartnerInvoice invoice, BillingOptions options, DateTimeOffset now) =>
        invoice.IngestStatus == InvoiceIngestStatus.Ingesting && !StaleIngestion.IsStale(invoice, now, options.StaleIngestAfter);

    private static readonly System.Text.RegularExpressions.Regex InvoiceNumberPattern = new("^[A-Z0-9-]{4,32}$");

    private static IResult FileProblem(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [message] });

    /// <summary>
    /// Manual path (no Graph permission needed): Finance uploads the invoice reconciliation file downloaded from Partner
    /// Center. The header is checked now, so a wrong file is refused with a precise reason; the lines are imported in
    /// the background (large files would exceed the ingress timeout), exactly like a Graph ingestion. The invoice is
    /// registered from the file's InvoiceNumber when it does not exist yet.
    /// </summary>
    private static async Task<IResult> UploadAsync(IFormFile? file, [Microsoft.AspNetCore.Mvc.FromForm] string? invoiceNumber, AppDbContext db,
        BillingQueue queue, Operations.AppInstance instance, ILoggerFactory loggers, IOptions<BillingOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var logger = loggers.CreateLogger("CspCommerce.Api.Billing.Upload");
        if (file is null || file.Length == 0)
        {
            return FileProblem("Selecciona el archivo de conciliación de la factura (.csv o .zip) descargado de Partner Center.");
        }
        var folder = Path.Combine(Path.GetTempPath(), "cspch-billing-uploads");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Guid.NewGuid():N}.upload");
        var enqueued = false;
        try
        {
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await file.CopyToAsync(target, ct);
            }
            ReconciliationFileInfo info;
            try
            {
                info = await ReconciliationFile.InspectAsync(path, ct);
            }
            catch (Exception ex) when (ex is ReconciliationFileException or InvalidDataException or System.Text.DecoderFallbackException)
            {
                return FileProblem(ex is ReconciliationFileException ? ex.Message : "El archivo está dañado o no es un .csv, .zip o .gz válido.");
            }
            if (ReconciliationFile.Problem(info) is { } problem)
            {
                return FileProblem(problem);
            }
            var fromFile = info.FirstInvoiceNumber?.Trim().ToUpperInvariant();
            var requested = invoiceNumber?.Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(requested) && !string.IsNullOrEmpty(fromFile) && requested != fromFile)
            {
                return FileProblem($"El archivo es de la factura {fromFile}, no de {requested}.");
            }
            var number = string.IsNullOrEmpty(requested) ? fromFile ?? "" : requested;
            if (!InvoiceNumberPattern.IsMatch(number))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["invoiceNumber"] = ["Indica el número de factura de Microsoft (p. ej. G016907411): el archivo no lo incluye."] });
            }
            if (number.StartsWith('D'))
            {
                return FileProblem("Las facturas heredadas (D…) no se admiten; solo las de comercio nuevo (G…).");
            }

            var invoice = await db.PartnerInvoices.FirstOrDefaultAsync(i => i.InvoiceNumber == number, ct);
            if (invoice is null)
            {
                invoice = new PartnerInvoice { InvoiceNumber = number, Source = InvoiceSource.Upload };
                db.PartnerInvoices.Add(invoice);
            }
            else if (IsRunning(invoice, options.Value, clock.GetUtcNow()))
            {
                return Conflict("Ingestion is already running for this invoice.");
            }
            else if (await db.CustomerStatements.AnyAsync(s => s.PartnerInvoiceId == invoice.Id && s.Status != StatementStatus.Draft, ct))
            {
                return Conflict("Statements for this invoice were already approved; re-ingestion would change their basis.");
            }
            MarkQueued(invoice, instance.Id, clock.GetUtcNow());
            invoice.Source = InvoiceSource.Upload;
            invoice.SourceFileName = file.FileName.Length > 256 ? file.FileName[..256] : file.FileName;
            await db.SaveChangesAsync(ct);
            await queue.EnqueueAsync(new BillingWork(invoice.Id, path, invoice.SourceFileName), ct);
            enqueued = true;
            return Results.Accepted("/api/v1/billing/invoices", ToDto(invoice));
        }
        finally
        {
            if (!enqueued)
            {
                BillingService.TryDelete(path, logger);
            }
        }
    }

    private static async Task<IResult> ListInvoicesAsync(AppDbContext db, IOptions<BillingOptions> options, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        try
        {
            // Lists are what Finance looks at: a stuck ingestion is released here too, not only by the minute recovery.
            await StaleIngestion.ReleaseAsync(db, clock.GetUtcNow(), options.Value.StaleIngestAfter, loggers.CreateLogger("CspCommerce.Api.Billing.Recovery"), ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The worker (or another replica) touched it at the same time: it is alive, or the next list releases it.
            db.ChangeTracker.Clear();
        }
        var invoices = await db.PartnerInvoices.AsNoTracking().OrderByDescending(i => i.InvoiceNumber).Take(100).ToListAsync(ct);
        return Results.Ok(invoices.Select(ToDto));
    }

    private static async Task<IResult> RegisterInvoiceAsync(RegisterInvoiceRequest request, AppDbContext db, CancellationToken ct)
    {
        var number = request.InvoiceNumber?.Trim().ToUpperInvariant() ?? "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(number, "^[A-Z0-9-]{4,32}$"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["invoiceNumber"] = ["Use the Microsoft invoice number shown in Partner Center (e.g. G016907411)."] });
        }
        if (await db.PartnerInvoices.AnyAsync(i => i.InvoiceNumber == number, ct))
        {
            return Conflict("That invoice is already registered.");
        }
        var invoice = new PartnerInvoice { InvoiceNumber = number };
        db.PartnerInvoices.Add(invoice);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/billing/invoices/{invoice.Id}", ToDto(invoice));
    }

    private static async Task<IResult> IngestAsync(Guid id, AppDbContext db, BillingQueue queue, IOptions<BillingOptions> options, Operations.AppInstance instance,
        TimeProvider clock, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Billing ingestion from Microsoft Graph is not enabled (requires the Graph permission PartnerBilling.Read.All and Billing:Enabled=true). Upload the reconciliation file instead.");
        }
        var invoice = await db.PartnerInvoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null)
        {
            return Results.NotFound();
        }
        if (IsRunning(invoice, options.Value, clock.GetUtcNow()))
        {
            return Conflict("Ingestion is already running for this invoice.");
        }
        if (await db.CustomerStatements.AnyAsync(s => s.PartnerInvoiceId == id && s.Status != StatementStatus.Draft, ct))
        {
            return Conflict("Statements for this invoice were already approved; re-ingestion would change their basis.");
        }
        MarkQueued(invoice, instance.Id, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await queue.EnqueueAsync(id, ct);
        return Results.Accepted($"/api/v1/billing/invoices", ToDto(invoice));
    }

    private static async Task<IResult> ImportRunsAsync(AppDbContext db, BillingAutoImportService imports, IOptions<BillingOptions> options, CancellationToken ct) =>
        Results.Ok(await ImportStatusAsync(db, imports, options.Value, ct));

    private static async Task<BillingAutoImportStatusDto> ImportStatusAsync(AppDbContext db, BillingAutoImportService imports, BillingOptions o, CancellationToken ct)
    {
        // A handful of rows per month; ordered in memory for provider portability (SQLite cannot order DateTimeOffset).
        var runs = (await db.BillingImportRuns.AsNoTracking().ToListAsync(ct)).OrderByDescending(r => r.StartedAt).Take(24).ToList();
        var effective = await BillingAutoImportService.EffectiveAsync(db, o.AutoImport, ct);
        var e = effective.Options;
        return new BillingAutoImportStatusDto(
            e.Enabled, o.Enabled, e.DiscoverInvoices, e.DayOfMonth, e.HourUtc,
            e.GenerateDrafts, e.PublishStatements, await imports.NextAttemptAsync(db, e, ct),
            runs.Select(BillingAutoImportService.ToDto).ToList(),
            effective.EnabledSource, effective.DayOfMonthSource, o.AutoImport.Enabled, o.AutoImport.DayOfMonth,
            effective.Row?.ConcurrencyStamp, effective.Row?.UpdatedAt ?? effective.Row?.CreatedAt, effective.Row?.UpdatedBy ?? effective.Row?.CreatedBy);
    }

    /// <summary>
    /// ADMIN-AUTOIMPORT-01: Finance switches the monthly import from the console instead of a deployment variable. The
    /// value is stored in the database and prevails over Billing:AutoImport:Enabled (and DayOfMonth); the scheduler reads
    /// it on its next check. Each changed value is recorded with its previous and new value (plus the generic audit).
    /// PublishStatements is not exposed: publishing automatically stays a configuration decision.
    /// </summary>
    private static async Task<IResult> UpdateImportScheduleAsync(UpdateBillingAutoImportSettingsRequest request, AppDbContext db,
        BillingAutoImportService imports, IOptions<BillingOptions> options, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        if (request.DayOfMonth is { } day && day is < 1 or > 28)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["dayOfMonth"] = ["El día del mes debe estar entre 1 y 28."] });
        }
        if (request.Enabled == true && !options.Value.Enabled)
        {
            return Conflict("The monthly import needs Microsoft Graph (Billing:Enabled=true and the permission PartnerBilling.Read.All); it cannot be turned on from the console until then.");
        }
        var row = await db.BillingSettings.FirstOrDefaultAsync(s => s.Id == BillingSettings.SingletonId, ct);
        if (row is null ? request.ConcurrencyStamp is not null : request.ConcurrencyStamp != row.ConcurrencyStamp)
        {
            return Conflict("The automatic import settings were changed by someone else. Reload and retry.");
        }
        if (row is null)
        {
            row = new BillingSettings { Id = BillingSettings.SingletonId };
            db.BillingSettings.Add(row);
        }
        else
        {
            db.Entry(row).Property(s => s.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp!.Value;
        }
        var now = clock.GetUtcNow();
        void Record(string setting, string? oldValue, string? newValue)
        {
            if (oldValue != newValue)
            {
                db.BillingSettingChanges.Add(new BillingSettingChange
                {
                    OccurredAt = now,
                    ActorObjectId = user.ObjectId,
                    Setting = setting,
                    OldValue = oldValue,
                    NewValue = newValue,
                    CorrelationId = user.CorrelationId,
                });
            }
        }
        static string? Bool(bool? value) => value is { } v ? (v ? "true" : "false") : null;
        static string? Int(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Record(nameof(BillingSettings.AutoImportEnabled), Bool(row.AutoImportEnabled), Bool(request.Enabled));
        Record(nameof(BillingSettings.AutoImportDayOfMonth), Int(row.AutoImportDayOfMonth), Int(request.DayOfMonth));
        row.AutoImportEnabled = request.Enabled;
        row.AutoImportDayOfMonth = request.DayOfMonth;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The automatic import settings were changed by someone else. Reload and retry.");
        }
        catch (DbUpdateException)
        {
            // Two first saves at the same time: the singleton key lets only one in.
            return Conflict("The automatic import settings were changed by someone else. Reload and retry.");
        }
        db.ChangeTracker.Clear();
        return Results.Ok(await ImportStatusAsync(db, imports, options.Value, ct));
    }

    /// <summary>Manual relaunch from the console; works whether or not the schedule is on, but needs Graph (Billing:Enabled).</summary>
    private static async Task<IResult> StartImportRunAsync(AppDbContext db, BillingImportQueue queue, IOptions<BillingOptions> options,
        ICurrentUser user, TimeProvider clock, Operations.AppInstance instance, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "The automatic import needs Microsoft Graph (Billing:Enabled=true and the permission PartnerBilling.Read.All). Upload the reconciliation file instead.");
        }
        if (await db.BillingImportRuns.AnyAsync(r => r.Status == BillingImportStatus.Running, ct))
        {
            return Conflict("An import is already running.");
        }
        var now = clock.GetUtcNow();
        var run = new BillingImportRun
        {
            Trigger = BillingImportTrigger.Manual,
            Period = BillingAutoImportService.PeriodFor(now),
            StartedAt = now,
            RequestedBy = user.ObjectId,
            OwnerInstanceId = instance.Id,
        };
        db.BillingImportRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await queue.EnqueueAsync(run.Id, ct);
        return Results.Accepted("/api/v1/billing/import-runs", BillingAutoImportService.ToDto(run));
    }

    /// <summary>BILLING-COUNT-01: a light read for the sidebar; partner roles only (customers never see Microsoft's invoice).</summary>
    private static async Task<IResult> OpenDifferencesAsync(AppDbContext db, IOptions<BillingOptions> options, CancellationToken ct) =>
        Results.Ok(await ReconciliationResults.OpenDifferencesAsync(db, options.Value.FallbackMarginPercent, ct));

    private static async Task<IResult> ReconciliationAsync(Guid id, AppDbContext db, IOptions<BillingOptions> options, CancellationToken ct)
    {
        if (!await db.PartnerInvoices.AnyAsync(i => i.Id == id, ct))
        {
            return Results.NotFound();
        }
        // Aggregated in memory for provider portability (decimal sums are not supported by SQLite).
        var lines = await db.ReconciliationLines.AsNoTracking().Where(l => l.PartnerInvoiceId == id)
            .Select(l => new { l.ChargeType, l.Subtotal, l.TaxTotal, l.Total, l.OrganizationId, l.CustomerTenantId, l.CustomerName })
            .ToListAsync(ct);
        var statementsCost = (await db.CustomerStatements.AsNoTracking().Where(s => s.PartnerInvoiceId == id).Select(s => s.CostUsd).ToListAsync(ct)).Sum();
        var assignedCost = lines.Where(l => l.OrganizationId is not null).Sum(l => l.Subtotal);
        var perLine = await ReconciliationResults.ComputeAsync(db, id, options.Value.FallbackMarginPercent, ct);
        return Results.Ok(new ReconciliationSummaryDto(
            lines.Count, lines.Sum(l => l.Subtotal), lines.Sum(l => l.TaxTotal), lines.Sum(l => l.Total), statementsCost,
            // Cost on Microsoft's invoice for synced customers that is not yet on a statement (excluding manual adjustments).
            assignedCost - statementsCost,
            lines.GroupBy(l => l.ChargeType ?? "(none)").Select(g => new ChargeTypeTotal(g.Key, g.Count(), g.Sum(l => l.Subtotal))).OrderByDescending(g => g.Subtotal).ToList(),
            lines.Where(l => l.OrganizationId is null).GroupBy(l => (l.CustomerTenantId, l.CustomerName))
                .Select(g => new UnassignedCustomer(g.Key.CustomerTenantId, g.Key.CustomerName, g.Count(), g.Sum(l => l.Subtotal)))
                .OrderByDescending(u => u.Subtotal).Take(50).ToList(),
            perLine.Lines.Take(ReconciliationResults.MaxLineResults).ToList(), perLine.Counts, perLine.UnresolvedLines, perLine.UnresolvedDifferenceUsd,
            perLine.Lines.Count > ReconciliationResults.MaxLineResults));
    }

    private static async Task<IResult> GenerateAsync(Guid id, AppDbContext db, BillingService billing, CancellationToken ct)
    {
        var invoice = await db.PartnerInvoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null)
        {
            return Results.NotFound();
        }
        if (invoice.IngestStatus != InvoiceIngestStatus.Ingested)
        {
            return Conflict("Ingest the invoice before generating statements.");
        }
        return Results.Ok(await billing.GenerateDraftStatementsAsync(db, id, ct));
    }

    private static async Task<IResult> ProfitabilityAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.PartnerInvoices.AnyAsync(i => i.Id == id, ct))
        {
            return Results.NotFound();
        }
        var statements = await db.CustomerStatements.AsNoTracking().Where(s => s.PartnerInvoiceId == id).ToListAsync(ct);
        var orgIds = statements.Select(s => s.OrganizationId).ToList();
        var names = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var rows = statements.Select(s => new ProfitabilityRow(
                s.OrganizationId, names.GetValueOrDefault(s.OrganizationId, "?"), s.Id, s.Status, s.CostUsd, s.RevenueUsd, s.MarginUsd,
                s.RevenueUsd == 0 ? null : decimal.Round(s.MarginUsd / s.RevenueUsd * 100, 2), s.UnmappedLineCount))
            .OrderByDescending(r => r.Revenue).ToList();
        return Results.Ok(rows);
    }

    private static async Task<IResult> ErpExportAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var invoice = await db.PartnerInvoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null)
        {
            return Results.NotFound();
        }
        var statements = await db.CustomerStatements.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.PartnerInvoiceId == id && (s.Status == StatementStatus.Approved || s.Status == StatementStatus.Issued))
            .ToListAsync(ct);
        var orgIds = statements.Select(s => s.OrganizationId).ToList();
        var orgs = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);
        var export = statements.OrderBy(s => s.Number).Select(s =>
        {
            var org = orgs[s.OrganizationId];
            return new ErpStatementExport(s.Number, s.Status.ToString(), org.Id, org.Name, org.CountryCode, org.PartnerCenterTenantId,
                invoice.InvoiceNumber, invoice.BillingPeriodStart, invoice.BillingPeriodEnd, s.Currency, s.RevenueUsd, s.CostUsd,
                s.FiscalAuthorizationNumber,
                s.Lines.Where(l => !l.IsDeleted).Select(l => new ErpStatementLine(l.Description, l.SubscriptionId, l.Quantity, l.RevenueUsd, l.CostUsd, l.Kind.ToString())).ToList());
        }).ToList();
        return Results.Ok(export);
    }

    private static StatementDto ToDto(CustomerStatement s, string invoiceNumber, bool includeCost)
    {
        var lines = s.Lines.Where(l => !l.IsDeleted).ToList();
        var charges = lines.Where(l => l.Kind == StatementLineKind.Charge).ToList();
        decimal Sum(StatementLineCategory c) => lines.Where(l => l.Category == c).Sum(l => l.RevenueUsd);
        return new(
            s.Id, s.Number, s.OrganizationId, invoiceNumber, s.Status, s.Currency, s.RevenueUsd,
            includeCost ? s.CostUsd : null, includeCost ? s.MarginUsd : null, includeCost ? s.UnmappedLineCount : null,
            s.FiscalAuthorizationNumber, s.ConcurrencyStamp,
            lines.OrderBy(l => l.Category).ThenBy(l => l.Description)
                .Select(l => new StatementLineDto(l.Id, l.Kind, l.Category, l.Description, l.SubscriptionId, l.Quantity, l.RevenueUsd,
                    includeCost ? l.CostUsd : null, includeCost ? l.PricingBasis : null, l.ChargeStartDate, l.ChargeEndDate)).ToList(),
            // The billing period comes from the charges themselves: Microsoft invoices are registered by number only.
            charges.Min(l => l.ChargeStartDate), charges.Max(l => l.ChargeEndDate),
            new StatementTotalsDto(Sum(StatementLineCategory.License), Sum(StatementLineCategory.AzureConsumption), Sum(StatementLineCategory.Adjustment),
                Sum(StatementLineCategory.ManagedService)),
            s.FiscalCertifiedAt ?? s.ApprovedAt);
    }

    /// <summary>Partner staff see cost and margin; customers see only approved/issued statements, without cost.</summary>
    private static async Task<IResult> GetStatementAsync(Guid id, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        var statement = await db.CustomerStatements.AsNoTracking().Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (statement is null || (!user.IsPartnerStaff && statement.Status is StatementStatus.Draft or StatementStatus.Voided))
        {
            return Results.NotFound();
        }
        var invoice = await db.PartnerInvoices.AsNoTracking().SingleAsync(i => i.Id == statement.PartnerInvoiceId, ct);
        return Results.Ok(ToDto(statement, invoice.InvoiceNumber, user.IsPartnerStaff));
    }

    /// <summary>
    /// The monthly statement as PDF (Diagnóstico UX-13). Same authorization as <see cref="GetStatementAsync"/>: the
    /// query filters scope it to the caller's organizations, customers only get approved/issued statements, and the
    /// statement must belong to the organization in the route. The document never carries cost or margin.
    /// </summary>
    private static async Task<IResult> StatementPdfAsync(Guid organizationId, Guid id, AppDbContext db, ICurrentUser user,
        StatementPdfRenderer renderer, HttpContext http, CancellationToken ct)
    {
        var statement = await db.CustomerStatements.AsNoTracking().Include(s => s.Lines)
            .FirstOrDefaultAsync(s => s.Id == id && s.OrganizationId == organizationId, ct);
        if (statement is null || (!user.IsPartnerStaff && statement.Status is StatementStatus.Draft or StatementStatus.Voided))
        {
            return Results.NotFound();
        }
        var organization = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        if (organization is null)
        {
            return Results.NotFound();
        }
        var pdf = renderer.Render(StatementPdfModel.From(statement, organization.Name));
        // Financial document: never cached by browsers or proxies (the security headers already send no-store).
        http.Response.Headers.CacheControl = "no-store";
        return Results.File(pdf, "application/pdf", StatementPdfFileName(statement.Number));
    }

    /// <summary>"estado-de-cuenta-EC-G016907411-1A2B3C4D.pdf": only safe characters from the statement number.</summary>
    internal static string StatementPdfFileName(string number)
    {
        var safe = new string(number.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray());
        return $"estado-de-cuenta-{safe}.pdf";
    }

    private static async Task<IResult> CustomerStatementsAsync(Guid organizationId, AppDbContext db, ICurrentUser user, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var statements = await db.CustomerStatements.AsNoTracking().Include(s => s.Lines)
            .Where(s => s.OrganizationId == organizationId && (s.Status == StatementStatus.Approved || s.Status == StatementStatus.Issued))
            .ToListAsync(ct);
        var invoiceIds = statements.Select(s => s.PartnerInvoiceId).ToList();
        var numbers = await db.PartnerInvoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.InvoiceNumber, ct);
        return Results.Ok(statements.OrderByDescending(s => s.Number).Select(s => ToDto(s, numbers[s.PartnerInvoiceId], user.IsPartnerStaff)));
    }

    private static async Task<IResult> AdjustAsync(Guid id, AdjustmentRequest request, AppDbContext db, CancellationToken ct)
    {
        var description = request.Description?.Trim() ?? "";
        if (description.Length is < 3 or > 500 || request.AmountUsd == 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["adjustment"] = ["A description (3-500 chars) and a non-zero amount are required."] });
        }
        var statement = await db.CustomerStatements.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (statement is null)
        {
            return Results.NotFound();
        }
        if (statement.Status != StatementStatus.Draft)
        {
            return Conflict("Only draft statements can be adjusted.");
        }
        var line = new StatementLine
        {
            StatementId = statement.Id,
            Kind = StatementLineKind.Adjustment,
            Category = StatementLineCategory.Adjustment,
            Description = description,
            Quantity = 1,
            RevenueUsd = decimal.Round(request.AmountUsd, 2, MidpointRounding.AwayFromZero),
            PricingBasis = Rebilling.BasisManual,
        };
        db.StatementLines.Add(line);
        // EF relationship fixup may already have added it through the foreign key.
        if (!statement.Lines.Contains(line))
        {
            statement.Lines.Add(line);
        }
        statement.RecalculateTotals();
        await db.SaveChangesAsync(ct);
        var invoice = await db.PartnerInvoices.AsNoTracking().SingleAsync(i => i.Id == statement.PartnerInvoiceId, ct);
        return Results.Ok(ToDto(statement, invoice.InvoiceNumber, includeCost: true));
    }

    private static async Task<IResult> ApproveAsync(Guid id, StatementActionRequest request, AppDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var statement = await db.CustomerStatements.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (statement is null)
        {
            return Results.NotFound();
        }
        // Only a statement built from the latest completed ingestion can be approved.
        var source = await db.PartnerInvoices.AsNoTracking().SingleAsync(i => i.Id == statement.PartnerInvoiceId, ct);
        if (source.IngestStatus != InvoiceIngestStatus.Ingested || statement.BasisIngestedAt != source.IngestedAt)
        {
            return Conflict("The Microsoft invoice was re-ingested (or is being ingested). Regenerate the statements before approving.");
        }
        if (statement.Lines.All(l => l.IsDeleted))
        {
            return Conflict("The statement has no charges or adjustments to bill.");
        }
        db.Entry(statement).Property(s => s.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp;
        try
        {
            statement.Approve(user.ObjectId!.Value, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The statement was modified by someone else. Reload and retry.");
        }
        var invoice = await db.PartnerInvoices.AsNoTracking().SingleAsync(i => i.Id == statement.PartnerInvoiceId, ct);
        return Results.Ok(ToDto(statement, invoice.InvoiceNumber, includeCost: true));
    }

    /// <summary>Fiscal issuance through the FEL provider. Refused while no SAT-authorized certifier is configured.</summary>
    private static async Task<IResult> IssueAsync(Guid id, StatementActionRequest request, AppDbContext db, IElectronicInvoicingProvider fel,
        TimeProvider clock, CancellationToken ct)
    {
        if (!fel.IsConfigured)
        {
            return Conflict("Electronic invoicing (FEL) is not configured; statements cannot be issued as fiscal documents yet.");
        }
        var statement = await db.CustomerStatements.Include(s => s.Lines).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (statement is null)
        {
            return Results.NotFound();
        }
        if (statement.Status != StatementStatus.Approved)
        {
            return Conflict("Only approved statements can be issued.");
        }
        var org = await db.Organizations.SingleAsync(o => o.Id == statement.OrganizationId, ct);
        db.Entry(statement).Property(s => s.ConcurrencyStamp).OriginalValue = request.ConcurrencyStamp;
        var certification = await fel.CertifyAsync(statement, org, ct);
        statement.Status = StatementStatus.Issued;
        statement.FiscalProvider = fel.Name;
        statement.FiscalAuthorizationNumber = certification.AuthorizationNumber;
        statement.FiscalSeries = certification.Series;
        statement.FiscalNumber = certification.Number;
        statement.FiscalCertifiedAt = certification.CertifiedAt;
        await db.SaveChangesAsync(ct);
        var invoice = await db.PartnerInvoices.AsNoTracking().SingleAsync(i => i.Id == statement.PartnerInvoiceId, ct);
        return Results.Ok(ToDto(statement, invoice.InvoiceNumber, includeCost: true));
    }
}
