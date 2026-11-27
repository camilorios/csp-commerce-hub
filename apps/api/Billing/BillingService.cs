using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using CspCommerce.Api.Security;

namespace CspCommerce.Api.Billing;

/// <summary>Pure re-billing rules (ADR 0003): revenue follows Microsoft's prorated cost, scaled by the customer price.</summary>
public static class Rebilling
{
    public const string BasisCatalog = "catalog";
    public const string BasisCustomerPrice = "customer-price";
    public const string BasisFallbackMargin = "fallback-margin";
    public const string BasisManual = "manual-adjustment";

    /// <summary>
    /// The catalog item a Microsoft charge belongs to. Product + SKU is not enough: the same SKU is sold monthly and
    /// annually at different prices, so the availability or the term/billing cycle must also match. Returns null when
    /// the charge cannot be tied to exactly one item (then the fallback margin applies and the line counts as unmapped).
    /// </summary>
    public static CatalogItem? ResolveItem(IReadOnlyList<CatalogItem> sameSku, string? availabilityId, string? termDuration, string? billingCycle)
    {
        if (sameSku.Count <= 1)
        {
            return sameSku.FirstOrDefault();
        }
        if (!string.IsNullOrEmpty(availabilityId))
        {
            var byAvailability = sameSku.Where(i => string.Equals(i.PartnerCenterAvailabilityId, availabilityId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byAvailability.Count == 1)
            {
                return byAvailability[0];
            }
            if (byAvailability.Count > 1)
            {
                sameSku = byAvailability;
            }
        }
        var byTerm = sameSku.Where(i =>
            (termDuration is null || string.Equals(i.TermDuration, termDuration, StringComparison.OrdinalIgnoreCase)) &&
            (billingCycle is null || string.Equals(i.BillingCycle, billingCycle, StringComparison.OrdinalIgnoreCase))).ToList();
        return termDuration is null && billingCycle is null ? null : byTerm.Count == 1 ? byTerm[0] : null;
    }

    /// <summary>
    /// Parses Microsoft's "TermAndBillingCycle" text (e.g. "One-Year commitment for monthly billing") into the
    /// catalog's term (P1M/P1Y/P3Y) and billing cycle (monthly/annual/triennial).
    /// </summary>
    public static (string? Term, string? BillingCycle) ParseTermAndBilling(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }
        var t = text.ToLowerInvariant();
        string? term = t.Contains("one-month") || t.Contains("1 month") || t.Contains("monthly commitment") ? "P1M"
            : t.Contains("three-year") || t.Contains("3 year") ? "P3Y"
            : t.Contains("one-year") || t.Contains("1 year") || t.Contains("annual commitment") ? "P1Y"
            : null;
        string? cycle = t.Contains("monthly billing") || t.Contains("billed monthly") ? "monthly"
            : t.Contains("yearly billing") || t.Contains("annual billing") || t.Contains("billed annually") ? "annual"
            : t.Contains("triennial billing") || t.Contains("billed triennially") ? "triennial"
            : null;
        return (term, cycle);
    }

    /// <summary>
    /// revenue = cost × (customer unit price / Microsoft effective unit price). Proration, credits and refunds are
    /// inherited from Microsoft's subtotal; negative cost (a credit) produces a proportional negative revenue.
    /// Without a catalog mapping, or when Microsoft's unit price is zero, the fallback margin is applied to the cost.
    /// </summary>
    public static (decimal Revenue, string Basis) Revenue(decimal cost, decimal effectiveUnitPrice, CatalogItem? item, CustomerPrice? customerPrice, decimal fallbackMarginPercent)
    {
        if (item is not null && effectiveUnitPrice != 0)
        {
            var customerUnit = Pricing.UnitPriceUsd(item, customerPrice);
            var basis = customerPrice is null ? BasisCatalog : BasisCustomerPrice;
            return (decimal.Round(cost * customerUnit / effectiveUnitPrice, 2, MidpointRounding.AwayFromZero), basis);
        }
        return (decimal.Round(cost * (1 + fallbackMarginPercent / 100m), 2, MidpointRounding.AwayFromZero), BasisFallbackMargin);
    }
}

/// <summary>Ingests Microsoft's billed reconciliation for one invoice and builds draft customer statements from it.</summary>
public sealed class BillingService(
    IGraphBillingClient graph, IOptions<BillingOptions> options, TimeProvider clock, ILogger<BillingService> logger, IServiceProvider services,
    IOptions<ManagedServicesOptions> managedServices)
{
    private const int BatchSize = 2000;

    /// <summary>Microsoft Graph billed reconciliation export (API v2) for the invoice.</summary>
    public Task IngestAsync(AppDbContext db, Guid partnerInvoiceId, CancellationToken ct) =>
        IngestCoreAsync(db, partnerInvoiceId, InvoiceSource.Graph, null, async (invoice, progress, token) =>
        {
            var operation = await graph.StartBilledExportAsync(invoice.InvoiceNumber, token);
            logger.LogInformation("Graph billed reconciliation export accepted for invoice {Invoice}", invoice.InvoiceNumber);
            var manifest = await WaitForManifestAsync(operation, progress, token);
            logger.LogInformation("Graph export ready for invoice {Invoice}: {Blobs} blob(s), format {Format}",
                invoice.InvoiceNumber, manifest.Blobs.Count, manifest.DataFormat);
            return (graph.ReadRecordsAsync(manifest, token), manifest.ETag);
        }, token: ct);

    /// <summary>
    /// The reconciliation file Finance downloaded from Partner Center and uploaded in the console. Every line must be
    /// of this invoice: a file of another invoice is refused instead of being silently skipped.
    /// </summary>
    public async Task IngestFileAsync(AppDbContext db, Guid partnerInvoiceId, string path, string? fileName, CancellationToken ct)
    {
        try
        {
            await IngestCoreAsync(db, partnerInvoiceId, InvoiceSource.Upload, fileName,
                (_, _, token) => Task.FromResult((ReconciliationFile.ReadAsync(path, token), (string?)null)), strictInvoice: true, token: ct);
        }
        finally
        {
            TryDelete(path, logger);
        }
    }

    internal static void TryDelete(string path, ILogger logger)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "Could not delete the uploaded reconciliation file");
        }
    }

    /// <summary>Short form of the attempt's correlation id, shown to Finance with the error ("ref. 1a2b3c4d").</summary>
    public static string Ref(Guid attempt) => attempt.ToString("N")[..8];

    private async Task IngestCoreAsync(AppDbContext db, Guid partnerInvoiceId, InvoiceSource source, string? fileName,
        Func<PartnerInvoice, IngestProgress, CancellationToken, Task<(IAsyncEnumerable<ReconciliationRecord> Records, string? ETag)>> open,
        bool strictInvoice = false, CancellationToken token = default)
    {
        var o = options.Value;
        var attempt = Guid.NewGuid();
        // Hard limit of the whole attempt: a hung download (body reads are outside HttpClient.Timeout) or a stuck
        // export must end in Failed, never keep the invoice — and this instance's queue — busy forever.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(o.IngestTimeout);
        var ct = deadline.Token;
        var invoice = await db.PartnerInvoices.SingleAsync(i => i.Id == partnerInvoiceId, token);
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = attempt,
            ["CorrelationRef"] = Ref(attempt),
            ["InvoiceId"] = partnerInvoiceId,
            ["InvoiceNumber"] = invoice.InvoiceNumber,
            ["IngestSource"] = source.ToString(),
        });
        invoice.IngestStatus = InvoiceIngestStatus.Ingesting;
        invoice.Source = source;
        invoice.SourceFileName = source == InvoiceSource.Upload ? Clip(fileName, 256) : null;
        invoice.Error = null;
        invoice.IngestAttemptId = attempt;
        invoice.IngestStage = source == InvoiceSource.Graph ? InvoiceIngestStage.WaitingForExport : InvoiceIngestStage.Downloading;
        invoice.IngestProcessedLines = 0;
        invoice.IngestProgressAt = clock.GetUtcNow();
        await db.SaveChangesAsync(token);
        logger.LogInformation("Reconciliation ingestion {CorrelationRef} started for invoice {Invoice} from {Source}", Ref(attempt), invoice.InvoiceNumber, source);
        var progress = new IngestProgress(db, partnerInvoiceId, attempt, clock, logger,
            db.Database.IsNpgsql() ? services.GetService<DbContextOptions<AppDbContext>>() : null);

        try
        {
            var (records, eTag) = await open(invoice, progress, ct);
            await progress.ReportAsync(InvoiceIngestStage.Downloading, 0, ct);
            var organizations = await db.Organizations.AsNoTracking()
                .Where(o => o.PartnerCenterTenantId != null)
                .ToDictionaryAsync(o => o.PartnerCenterTenantId!.Value, o => o.Id, ct);

            // Replace: a re-ingestion (new eTag or a new file) supersedes the previous lines entirely, in one transaction
            // so a failed import never leaves the invoice half replaced.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            progress.InTransaction = true;
            await db.ReconciliationLines.Where(l => l.PartnerInvoiceId == invoice.Id).ExecuteDeleteAsync(ct);

            var count = 0;
            decimal total = 0;
            DateTimeOffset? periodStart = null, periodEnd = null;
            var batch = new List<ReconciliationLine>(BatchSize);
            await foreach (var r in records)
            {
                if (r.InvoiceNumber is { } number && !number.Equals(invoice.InvoiceNumber, StringComparison.OrdinalIgnoreCase))
                {
                    if (strictInvoice)
                    {
                        throw new ReconciliationFileException($"El archivo contiene líneas de la factura {number}, no de {invoice.InvoiceNumber}. Sube un archivo por factura.");
                    }
                    continue;
                }
                if (!Guid.TryParse(r.CustomerId, out var tenant))
                {
                    throw new ReconciliationFileException($"Línea {count + 1}: CustomerId «{r.CustomerId}» no es el identificador (GUID) del tenant del cliente.");
                }
                batch.Add(new ReconciliationLine
                {
                    PartnerInvoiceId = invoice.Id,
                    CustomerTenantId = tenant,
                    OrganizationId = organizations.TryGetValue(tenant, out var orgId) ? orgId : null,
                    CustomerName = Clip(r.CustomerName, 256),
                    OrderId = Clip(r.OrderId, 64),
                    ProductId = Clip(r.ProductId, 64),
                    SkuId = Clip(r.SkuId, 64),
                    AvailabilityId = Clip(r.AvailabilityId, 64),
                    ProductName = Clip(r.ProductName, 256),
                    SubscriptionId = Clip(r.SubscriptionId, 64),
                    ChargeType = Clip(r.ChargeType, 64),
                    TermAndBillingCycle = Clip(r.TermAndBillingCycle, 128),
                    UnitPrice = Amount(r.UnitPrice ?? 0),
                    EffectiveUnitPrice = Amount(r.EffectiveUnitPrice ?? r.UnitPrice ?? 0),
                    BillableQuantity = Amount(r.BillableQuantity ?? r.Quantity ?? 0),
                    Subtotal = Amount(r.Subtotal ?? 0),
                    TaxTotal = Amount(r.TaxTotal ?? 0),
                    Total = Amount(r.Total ?? r.Subtotal ?? 0),
                    Currency = Clip(r.Currency?.ToUpperInvariant(), 3),
                    ChargeStartDate = r.ChargeStartDate,
                    ChargeEndDate = r.ChargeEndDate,
                    CreditReasonCode = Clip(r.CreditReasonCode, 64),
                    ReferenceId = Clip(r.ReferenceId, 64),
                });
                count++;
                total += Amount(r.Total ?? r.Subtotal ?? 0);
                if (r.ChargeStartDate is { } start && (periodStart is null || start < periodStart))
                {
                    periodStart = start;
                }
                if (r.ChargeEndDate is { } end && (periodEnd is null || end > periodEnd))
                {
                    periodEnd = end;
                }
                if (batch.Count == BatchSize)
                {
                    db.ReconciliationLines.AddRange(batch);
                    await db.SaveChangesAsync(ct);
                    db.ChangeTracker.Clear();
                    batch.Clear();
                    await progress.ReportAsync(InvoiceIngestStage.Processing, count, ct);
                }
            }
            db.ReconciliationLines.AddRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            if (count == 0)
            {
                throw new ReconciliationFileException($"La conciliación no tiene líneas de la factura {invoice.InvoiceNumber}.");
            }

            // Re-billing multiplies by USD catalog prices: a reconciliation in another (or mixed) currency would
            // produce wrong amounts labelled with the wrong currency.
            var currencies = await db.ReconciliationLines.Where(l => l.PartnerInvoiceId == partnerInvoiceId)
                .Select(l => l.Currency).Distinct().ToListAsync(ct);
            if (currencies.Any(c => !string.Equals(c, "USD", StringComparison.OrdinalIgnoreCase)))
            {
                throw new BillingExportException($"La conciliación debe estar solo en USD; se encontró {string.Join(", ", currencies.Select(c => c ?? "(sin moneda)"))}.", "currency");
            }

            invoice = await db.PartnerInvoices.SingleAsync(i => i.Id == partnerInvoiceId, ct);
            if (invoice.IngestAttemptId != attempt)
            {
                // A retry superseded this attempt (after it was released as stale): its lines must not win.
                await tx.RollbackAsync(CancellationToken.None);
                logger.LogWarning("Reconciliation ingestion {CorrelationRef} for invoice {Invoice} was superseded by a newer attempt; discarded", Ref(attempt), invoice.InvoiceNumber);
                return;
            }
            invoice.IngestStatus = InvoiceIngestStatus.Ingested;
            invoice.ManifestETag = eTag;
            invoice.LineCount = count;
            invoice.TotalCharges = total;
            invoice.Currency = "USD";
            invoice.BillingPeriodStart = periodStart;
            invoice.BillingPeriodEnd = periodEnd;
            invoice.IngestedAt = clock.GetUtcNow();
            invoice.Error = null;
            invoice.IngestStage = null;
            invoice.IngestProcessedLines = count;
            invoice.IngestProgressAt = invoice.IngestedAt;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("Ingested {Count} reconciliation lines for invoice {Invoice} from {Source}", count, invoice.InvoiceNumber, source);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && token.IsCancellationRequested))
        {
            // Every failure ends the ingestion in Failed with a message Finance can act on. Before, an unexpected one
            // (ReferenceId turned into a JSON object) escaped this method and left the invoice "Ingesting" forever.
            // Only a shutdown (token) leaves it running; start-up recovery then releases it.
            var (kind, message) = Describe(ex, deadline.IsCancellationRequested, o);
            var reference = Ref(attempt);
            var shown = $"{message} (ref. {reference})";
            if (ex is ReconciliationFileException or BillingExportException)
            {
                logger.LogWarning("Reconciliation ingestion {CorrelationRef} failed for invoice {Invoice}: {ErrorKind} {HttpStatus} {Error}",
                    reference, invoice.InvoiceNumber, kind, (ex as BillingExportException)?.HttpStatus, message);
            }
            else
            {
                logger.LogError(ex, "Reconciliation ingestion {CorrelationRef} crashed for invoice {Invoice}: {ErrorKind} {Error}",
                    reference, invoice.InvoiceNumber, kind, message);
            }
            db.ChangeTracker.Clear();
            var current = await db.PartnerInvoices.SingleAsync(i => i.Id == partnerInvoiceId, CancellationToken.None);
            if (current.IngestAttemptId != attempt)
            {
                logger.LogWarning("Reconciliation ingestion {CorrelationRef} failure not recorded: a newer attempt owns invoice {Invoice}", reference, current.InvoiceNumber);
                return;
            }
            current.IngestStatus = InvoiceIngestStatus.Failed;
            current.Error = Clip(shown, 2000);
            current.IngestStage = null;
            current.IngestProgressAt = clock.GetUtcNow();
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    /// <summary>Spanish message for Finance (shown in the console) and a short kind for the logs.</summary>
    internal static (string Kind, string Message) Describe(Exception ex, bool deadlineHit, BillingOptions o) => ex switch
    {
        BillingExportException b => (b.Kind, b.Message),
        ReconciliationFileException => ("file", ex.Message),
        OperationCanceledException when deadlineHit =>
            ("ingest-timeout", $"La ingesta superó el tiempo máximo ({Minutes(o.IngestTimeout)}) y se canceló. Reintenta; si se repite, sube el archivo de conciliación."),
        // HttpClient.Timeout surfaces as a TaskCanceledException that is not ours.
        OperationCanceledException => ("http-timeout", "Microsoft Graph o el almacenamiento de Microsoft no respondieron a tiempo. Reintenta en unos minutos."),
        TimeoutException => ("export-timeout", ex.Message),
        Azure.Identity.AuthenticationFailedException or Azure.Identity.CredentialUnavailableException =>
            ("graph-token", "No se pudo obtener el token de Microsoft Graph para la aplicación (identidad administrada federada). Revisa la configuración de PartnerCenter:ClientId/TenantId y la credencial federada."),
        HttpRequestException http => ("network",
            $"No se pudo conectar con Microsoft Graph o con el almacenamiento de Microsoft ({http.StatusCode?.ToString() ?? http.HttpRequestError.ToString()}). Reintenta en unos minutos."),
        InvalidDataException => ("decompress", "El archivo de conciliación de Microsoft no se pudo descomprimir (dañado o incompleto). Reintenta la ingesta."),
        System.Text.Json.JsonException json => ("format", $"La conciliación tiene un formato inesperado (atributo {json.Path ?? "?"})."),
        _ => ("unexpected", $"Error inesperado al ingerir la factura ({ex.GetType().Name}). Reintenta; si se repite, comparte la referencia con soporte."),
    };

    private static string Minutes(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} min" : $"{t.TotalSeconds:0} s";

    /// <summary>The columns are numeric(18, 6): round Microsoft's 20-33 decimals the same way on every provider.</summary>
    private static decimal Amount(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);

    private async Task<ReconciliationManifest> WaitForManifestAsync(Uri operation, IngestProgress progress, CancellationToken ct)
    {
        var o = options.Value;
        var deadline = clock.GetUtcNow() + o.MaxWait;
        while (clock.GetUtcNow() < deadline)
        {
            var op = await graph.GetOperationAsync(operation, ct);
            switch (op.Status)
            {
                case "succeeded" when op.Manifest is not null:
                    return op.Manifest;
                case "failed":
                    throw new BillingExportException($"Microsoft no pudo generar la exportación de la conciliación{(string.IsNullOrWhiteSpace(op.Error) ? "" : $": {op.Error}")}. Reintenta más tarde.", "export-failed");
                case "expired":
                    throw new BillingExportException("El enlace de la exportación de Microsoft caducó antes de descargarla. Reintenta la ingesta.", "export-expired");
            }
            // Each poll is a sign of life: a slow export is not mistaken for a stuck one.
            await progress.ReportAsync(InvoiceIngestStage.WaitingForExport, 0, ct);
            var wait = op.RetryAfter ?? o.PollInterval;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
        }
        throw new TimeoutException($"Microsoft no terminó de preparar la exportación en {Minutes(o.MaxWait)}. Reintenta más tarde.");
    }

    /// <summary>
    /// Builds (or rebuilds) draft statements for every organization on the invoice. Approved or issued statements are
    /// never touched. Lines of customers not synced to an organization are reported, not billed.
    /// PORTAL-SS-ADMIN-01: with <paramref name="organizationId"/>, only that customer's draft is built or rebuilt (same rules,
    /// the other customers' statements are left as they are).
    /// </summary>
    public async Task<StatementGenerationResult> GenerateDraftStatementsAsync(AppDbContext db, Guid partnerInvoiceId, CancellationToken ct,
        Guid? organizationId = null)
    {
        var invoice = await db.PartnerInvoices.SingleAsync(i => i.Id == partnerInvoiceId, ct);
        if (invoice.IngestStatus != InvoiceIngestStatus.Ingested)
        {
            throw new InvalidOperationException("Ingest the invoice before generating statements.");
        }

        var lines = await db.ReconciliationLines.AsNoTracking().Where(l => l.PartnerInvoiceId == invoice.Id).ToListAsync(ct);
        var unassigned = lines.Count(l => l.OrganizationId is null);
        var items = await db.CatalogItems.AsNoTracking().Where(i => i.PartnerCenterProductId != null).ToListAsync(ct);
        var itemsBySku = items.GroupBy(i => (i.PartnerCenterProductId!, i.PartnerCenterSkuId ?? ""))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CatalogItem>)g.ToList());
        var existing = await db.CustomerStatements.Include(s => s.Lines)
            .Where(s => s.PartnerInvoiceId == invoice.Id && (organizationId == null || s.OrganizationId == organizationId)).ToListAsync(ct);
        var fallback = options.Value.FallbackMarginPercent;
        int created = 0, rebuilt = 0, skipped = 0;
        var generated = new HashSet<Guid>();

        var allowedTenants = options.Value.StatementTenantIds is { Length: > 0 } ids
            ? ids.Select(Guid.Parse).ToHashSet()
            : null;
        foreach (var group in lines
                     .Where(l => l.OrganizationId is not null && (organizationId is null || l.OrganizationId == organizationId)
                                 && (allowedTenants is null || allowedTenants.Contains(l.CustomerTenantId)))
                     .GroupBy(l => l.OrganizationId!.Value))
        {
            var statement = existing.FirstOrDefault(s => s.OrganizationId == group.Key);
            if (statement is { Status: not StatementStatus.Draft })
            {
                skipped++;
                continue;
            }
            var prices = await db.CustomerPrices.AsNoTracking().Where(p => p.OrganizationId == group.Key).ToDictionaryAsync(p => p.CatalogItemId, ct);
            if (statement is null)
            {
                statement = new CustomerStatement
                {
                    OrganizationId = group.Key,
                    PartnerInvoiceId = invoice.Id,
                    Number = $"EC-{invoice.InvoiceNumber}-{group.Key.ToString("N")[..8].ToUpperInvariant()}",
                    Currency = invoice.Currency ?? "USD",
                };
                db.CustomerStatements.Add(statement);
                created++;
            }
            else
            {
                // Drop generated charges; manual adjustments survive a rebuild.
                foreach (var old in statement.Lines.Where(l => l.Kind == StatementLineKind.Charge && !l.IsDeleted).ToList())
                {
                    db.StatementLines.Remove(old);
                    statement.Lines.Remove(old);
                }
                rebuilt++;
            }

            var unmapped = 0;
            foreach (var l in group)
            {
                var (line, isUnmapped) = ChargeLine(l, statement.Id, itemsBySku, prices, fallback);
                if (isUnmapped)
                {
                    unmapped++;
                }
                db.StatementLines.Add(line);
                // EF relationship fixup may already have added it through the foreign key.
                if (!statement.Lines.Contains(line))
                {
                    statement.Lines.Add(line);
                }
            }
            // MANAGED-01: one line per managed-services plan, a percentage of this statement's license or Azure charges.
            // MANAGED-02: only enrollments active in the period, at their frozen percentage (never the catalog's), so an ended
            // plan stops being charged and editing the catalog changes nothing already bought.
            // The statement's period spans its charges; each plan is then charged only on the charges whose period it covers.
            var (periodStart, periodEnd) = ManagedPeriod(invoice, group, clock.GetUtcNow());
            var plans = await ManagedPlanEnrollments.ChargedInAsync(db, group.Key, periodStart, periodEnd, managedServices.Value, ct);
            foreach (var managed in ManagedServicePlans.BuildStatementLines(plans, statement.Lines, statement.Currency))
            {
                managed.StatementId = statement.Id;
                db.StatementLines.Add(managed);
                if (!statement.Lines.Contains(managed))
                {
                    statement.Lines.Add(managed);
                }
            }
            statement.UnmappedLineCount = unmapped;
            statement.BasisIngestedAt = invoice.IngestedAt;
            statement.RecalculateTotals();
            generated.Add(group.Key);
        }

        // A re-ingestion can drop a customer entirely: its old draft must not stay approvable with stale charges.
        foreach (var stale in existing.Where(s => s.Status == StatementStatus.Draft && !generated.Contains(s.OrganizationId)))
        {
            foreach (var old in stale.Lines.Where(l => l.Kind == StatementLineKind.Charge && !l.IsDeleted).ToList())
            {
                db.StatementLines.Remove(old);
                stale.Lines.Remove(old);
            }
            stale.UnmappedLineCount = 0;
            stale.BasisIngestedAt = invoice.IngestedAt;
            stale.RecalculateTotals();
            rebuilt++;
        }

        await db.SaveChangesAsync(ct);
        return new StatementGenerationResult(created, rebuilt, skipped, unassigned);
    }

    /// <summary>
    /// The statement line re-billing one Microsoft charge (ADR 0003), and whether it fell back to the margin because no
    /// catalog item maps it. Pure: the draft statements and the shadow run (tools/ShadowRun) use the same calculation.
    /// </summary>
    public static (StatementLine Line, bool Unmapped) ChargeLine(ReconciliationLine l, Guid statementId,
        IReadOnlyDictionary<(string ProductId, string SkuId), IReadOnlyList<CatalogItem>> itemsBySku, IReadOnlyDictionary<Guid, CustomerPrice> prices,
        decimal fallbackMarginPercent)
    {
        var (term, cycle) = Rebilling.ParseTermAndBilling(l.TermAndBillingCycle);
        var item = Rebilling.ResolveItem(itemsBySku.GetValueOrDefault((l.ProductId ?? "", l.SkuId ?? "")) ?? [], l.AvailabilityId, term, cycle);
        var (revenue, basis) = Rebilling.Revenue(l.Subtotal, l.EffectiveUnitPrice, item, item is null ? null : prices.GetValueOrDefault(item.Id),
            fallbackMarginPercent);
        return (new StatementLine
        {
            StatementId = statementId,
            Kind = StatementLineKind.Charge,
            Category = BillingCategories.Classify(l.ProductId, l.ProductName),
            ReconciliationLineId = l.Id,
            Description = Clip($"{l.ProductName ?? l.ProductId} · {l.ChargeType}", 500)!,
            SubscriptionId = l.SubscriptionId,
            Quantity = l.BillableQuantity,
            CostUsd = l.Subtotal,
            RevenueUsd = revenue,
            ChargeStartDate = l.ChargeStartDate,
            ChargeEndDate = l.ChargeEndDate,
            PricingBasis = basis,
        }, basis == Rebilling.BasisFallbackMargin);
    }

    /// <summary>The period whose managed-services enrollments a statement of <paramref name="invoice"/> charges.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) ManagedPeriod(PartnerInvoice invoice, IEnumerable<ReconciliationLine> lines, DateTimeOffset now)
    {
        var list = lines as IReadOnlyCollection<ReconciliationLine> ?? lines.ToList();
        var end = invoice.BillingPeriodEnd ?? list.Max(l => l.ChargeEndDate) ?? now;
        var start = invoice.BillingPeriodStart ?? list.Min(l => l.ChargeStartDate) ?? ManagedPlanEnrollments.StartOfMonth(end);
        return (start, end);
    }

    private static string? Clip(string? value, int max) => value is { Length: var l } && l > max ? value[..max] : value;
}

public sealed record StatementGenerationResult(int Created, int Rebuilt, int SkippedNotDraft, int UnassignedLines);
