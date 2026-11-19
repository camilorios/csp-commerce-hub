using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.ShadowRun;

/// <summary>What to recalculate and where to write the diff.</summary>
public sealed record ShadowOptions
{
    /// <summary>Partner Center invoice reconciliation files (billed, or unbilled line items): CSV, .zip, .gz or JSON lines.</summary>
    public required IReadOnlyList<string> ReconciliationFiles { get; init; }

    /// <summary>Optional daily rated usage files (Azure plan meters per day), compared with the Azure lines of the reconciliation.</summary>
    public IReadOnlyList<string> DailyUsageFiles { get; init; } = [];

    /// <summary>A restored copy (PostgreSQL; "Data Source=file.db" for SQLite). Opened read-only, never written.</summary>
    public required string ConnectionString { get; init; }

    /// <summary>Months (yyyy-MM) of the invoices to recalculate: the invoice date's month (or, without one, its first charge's).</summary>
    public IReadOnlyList<string> Months { get; init; } = [];

    /// <summary>Invoice numbers to recalculate, in addition to <see cref="Months"/>. Both empty: every invoice of the files.</summary>
    public IReadOnlyList<string> Invoices { get; init; } = [];

    /// <summary>The CSV diff to write.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Billing:FallbackMarginPercent of the environment the copy comes from (the app's default is 0).</summary>
    public decimal FallbackMarginPercent { get; init; }

    /// <summary>ManagedServices:* of that environment (D1-D3); the app's defaults otherwise.</summary>
    public ManagedServicesOptions Managed { get; init; } = new();

    /// <summary>Billing:StatementTenantIds of that environment (empty: every customer).</summary>
    public IReadOnlyList<Guid> StatementTenantIds { get; init; } = [];
}

/// <summary>One line of the diff.</summary>
public sealed record DiffRow(
    string Invoice, string Month, string? Organization, Guid? OrganizationId, Guid? TenantId, string? IssuedStatus, string Type, string Key,
    string Description, decimal? MicrosoftSubtotal, decimal? IssuedCost, decimal? IssuedRevenue, decimal? RecalculatedRevenue, string Cause)
{
    /// <summary>Azure rows only: the daily rated usage (BillingPreTaxTotal) of the key.</summary>
    public decimal? DailyUsagePreTax { get; init; }

    public decimal? DifferenceVsIssued => RecalculatedRevenue is null && IssuedRevenue is null ? null : (RecalculatedRevenue ?? 0) - (IssuedRevenue ?? 0);

    /// <summary>Issued cost minus Microsoft's subtotal; for Azure daily usage rows, the invoice's subtotal minus the daily usage.</summary>
    public decimal? DifferenceVsMicrosoft => DailyUsagePreTax is { } daily ? (MicrosoftSubtotal ?? 0) - daily
        : MicrosoftSubtotal is null && IssuedCost is null ? null : (IssuedCost ?? 0) - (MicrosoftSubtotal ?? 0);
}

public sealed record ShadowResult(IReadOnlyList<DiffRow> Rows, IReadOnlyList<string> InvoicesRecalculated)
{
    public IReadOnlyDictionary<string, int> CountByCause => Rows.GroupBy(r => r.Cause).OrderBy(g => g.Key, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Count());
}

/// <summary>
/// MANAGED-02 shadow run. Recalculates, with the engine of this build (<see cref="BillingService.ChargeLine"/>,
/// <see cref="ManagedPlanEnrollments.ChargedInAsync"/>, <see cref="ManagedServicePlans.BuildStatementLines"/>), the statements of
/// the chosen invoices from Microsoft's reconciliation files and the restored copy's customers, catalog, prices and
/// enrollments, and diffs them line by line against the statements the copy holds (what was issued) and against Microsoft's
/// files. Nothing is written to the copy: the connection is read-only and no change is saved.
/// </summary>
public static partial class ShadowRunner
{
    public const string Same = "sin-diferencia";
    public const string Rounding = "redondeo";
    public const string CostChanged = "costo-microsoft-distinto";
    public const string MappingChanged = "mapeo-de-catalogo-distinto";
    public const string PriceChanged = "precio-de-cliente-o-catalogo-cambiado";
    public const string NewInMicrosoft = "linea-nueva-en-microsoft";
    public const string NotInMicrosoft = "linea-emitida-que-microsoft-no-factura";
    public const string StatementMissing = "estado-de-cuenta-no-emitido";
    public const string NotSynced = "cliente-no-sincronizado";
    public const string NotInAllowlist = "cliente-fuera-de-StatementTenantIds";
    public const string ManualAdjustment = "ajuste-manual-se-conserva";
    public const string PercentNotSnapshot = "porcentaje-distinto-del-snapshot";
    public const string PlanBaseChanged = "base-del-plan-distinta";
    public const string PlanPending = "plan-pendiente-de-confirmacion";
    public const string PlanEnded = "plan-finalizado-antes-del-periodo";
    public const string PlanWithoutEnrollment = "plan-emitido-sin-inscripcion";
    public const string PlanNotIssued = "plan-no-cobrado-en-lo-emitido";
    public const string IssuedTotalMismatch = "total-emitido-no-cuadra-con-sus-lineas";
    public const string StatementDiffers = "estado-de-cuenta-con-diferencias";
    public const string InvoiceFileDiffers = "conciliacion-distinta-de-la-ingerida";
    public const string InvoiceNotIngested = "factura-no-ingerida-en-la-copia";
    public const string DailyUsageDiffers = "uso-diario-distinto-de-la-factura";
    public const string DailyUsageWithoutInvoiceLine = "uso-diario-sin-linea-en-la-factura";

    private const decimal Cent = 0.01m;

    public static async Task<ShadowResult> RunAsync(ShadowOptions options, CancellationToken ct)
    {
        var records = new List<ReconciliationRecord>();
        foreach (var file in options.ReconciliationFiles)
        {
            await foreach (var r in ReconciliationFile.ReadAsync(file, ct))
            {
                records.Add(r);
            }
        }
        var usage = new List<DailyUsage>();
        foreach (var file in options.DailyUsageFiles)
        {
            usage.AddRange(await DailyUsageFile.ReadAsync(file, ct));
        }

        await using var db = Open(options.ConnectionString);
        var organizations = await db.Organizations.AsNoTracking().Where(o => o.PartnerCenterTenantId != null)
            .Select(o => new { o.Id, o.Name, Tenant = o.PartnerCenterTenantId!.Value }).ToListAsync(ct);
        var orgByTenant = organizations.ToDictionary(o => o.Tenant);
        var items = await db.CatalogItems.AsNoTracking().Where(i => i.PartnerCenterProductId != null).ToListAsync(ct);
        var itemsBySku = items.GroupBy(i => (i.PartnerCenterProductId!, i.PartnerCenterSkuId ?? ""))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<CatalogItem>)g.ToList());
        var numbers = records.Select(r => r.InvoiceNumber ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var stored = (await db.PartnerInvoices.AsNoTracking().ToListAsync(ct))
            .Where(i => numbers.Contains(i.InvoiceNumber, StringComparer.OrdinalIgnoreCase))
            .ToDictionary(i => i.InvoiceNumber, StringComparer.OrdinalIgnoreCase);

        var rows = new List<DiffRow>();
        var recalculated = new List<string>();
        foreach (var group in records.GroupBy(r => r.InvoiceNumber ?? "", StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var invoiceNumber = group.Key;
            var dbInvoice = stored.GetValueOrDefault(invoiceNumber);
            var firstCharge = group.Min(r => r.ChargeStartDate);
            var month = (dbInvoice?.InvoiceDate ?? firstCharge)?.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "";
            var wanted = (options.Months.Count == 0 && options.Invoices.Count == 0) || options.Months.Contains(month) ||
                         options.Invoices.Contains(invoiceNumber, StringComparer.OrdinalIgnoreCase);
            if (!wanted)
            {
                continue;
            }
            recalculated.Add(invoiceNumber);
            rows.AddRange(await InvoiceAsync(db, options, invoiceNumber, month, group.ToList(), dbInvoice,
                t => orgByTenant.TryGetValue(t, out var o) ? (o.Id, o.Name) : null, itemsBySku, ct));
            rows.AddRange(CompareDailyUsage(invoiceNumber, month, group.ToList(), usage, t => orgByTenant.TryGetValue(t, out var o) ? (o.Id, o.Name) : null));
        }
        await WriteCsvAsync(options.OutputPath, rows, ct);
        return new ShadowResult(rows, recalculated);
    }

    /// <summary>The copy, read-only: PostgreSQL with default_transaction_read_only, SQLite in read-only mode.</summary>
    internal static AppDbContext Open(string connectionString)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        if (connectionString.TrimStart().StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase))
        {
            var sqlite = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString) { Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly };
            builder.UseSqlite(sqlite.ToString());
        }
        else
        {
            var npgsql = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
            npgsql.Options = string.IsNullOrWhiteSpace(npgsql.Options)
                ? "-c default_transaction_read_only=on"
                : npgsql.Options + " -c default_transaction_read_only=on";
            builder.UseNpgsql(npgsql.ToString());
        }
        builder.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        return new AppDbContext(builder.Options, new SystemActor("managed-shadow-run"), TimeProvider.System);
    }

    private static decimal Amount(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);

    /// <summary>The natural key of a Microsoft charge (the database ids of a copy and a file never match).</summary>
    private static string Key(Guid tenant, string? subscription, string? product, string? sku, string? chargeType, DateTimeOffset? start, DateTimeOffset? end) =>
        string.Join('|', tenant.ToString("N")[..8], subscription ?? "", product ?? "", sku ?? "", chargeType ?? "",
            start?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", end?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");

    private static async Task<List<DiffRow>> InvoiceAsync(AppDbContext db, ShadowOptions options, string invoiceNumber, string month,
        List<ReconciliationRecord> records, PartnerInvoice? dbInvoice, Func<Guid, (Guid Id, string Name)?> orgOf,
        IReadOnlyDictionary<(string, string), IReadOnlyList<CatalogItem>> itemsBySku, CancellationToken ct)
    {
        var rows = new List<DiffRow>();
        // As the ingestion would store them (BillingService.IngestCoreAsync): amounts to 6 decimals, the period spans the charges.
        long nextId = 1;
        var lines = records.Select(r =>
        {
            var tenant = Guid.TryParse(r.CustomerId, out var t) ? t : Guid.Empty;
            return new ReconciliationLine
            {
                Id = nextId++,
                CustomerTenantId = tenant,
                OrganizationId = orgOf(tenant)?.Id,
                CustomerName = r.CustomerName,
                ProductId = r.ProductId,
                SkuId = r.SkuId,
                AvailabilityId = r.AvailabilityId,
                ProductName = r.ProductName,
                SubscriptionId = r.SubscriptionId,
                ChargeType = r.ChargeType,
                TermAndBillingCycle = r.TermAndBillingCycle,
                UnitPrice = Amount(r.UnitPrice ?? 0),
                EffectiveUnitPrice = Amount(r.EffectiveUnitPrice ?? r.UnitPrice ?? 0),
                BillableQuantity = Amount(r.BillableQuantity ?? r.Quantity ?? 0),
                Subtotal = Amount(r.Subtotal ?? 0),
                TaxTotal = Amount(r.TaxTotal ?? 0),
                Total = Amount(r.Total ?? r.Subtotal ?? 0),
                Currency = r.Currency?.ToUpperInvariant(),
                ChargeStartDate = r.ChargeStartDate,
                ChargeEndDate = r.ChargeEndDate,
                CreditReasonCode = r.CreditReasonCode,
                ReferenceId = r.ReferenceId,
            };
        }).ToList();
        var invoice = new PartnerInvoice
        {
            InvoiceNumber = invoiceNumber,
            Currency = "USD",
            BillingPeriodStart = lines.Min(l => l.ChargeStartDate),
            BillingPeriodEnd = lines.Max(l => l.ChargeEndDate),
        };

        // The file against the invoice the copy ingested.
        var fileTotal = lines.Sum(l => l.Total);
        if (dbInvoice is null || dbInvoice.IngestStatus != InvoiceIngestStatus.Ingested)
        {
            rows.Add(new DiffRow(invoiceNumber, month, null, null, null, null, "TotalFactura", invoiceNumber, "Total de la conciliación de Microsoft",
                fileTotal, null, null, null, InvoiceNotIngested));
        }
        else
        {
            var cause = Math.Abs(fileTotal - dbInvoice.TotalCharges) < Cent && lines.Count == dbInvoice.LineCount ? Same : InvoiceFileDiffers;
            rows.Add(new DiffRow(invoiceNumber, month, null, null, null, null, "TotalFactura", invoiceNumber,
                $"Total de la conciliación ({lines.Count} líneas) frente al ingerido ({dbInvoice.LineCount} líneas)", fileTotal, dbInvoice.TotalCharges, null, null, cause));
        }

        var storedLines = dbInvoice is null
            ? []
            : await db.ReconciliationLines.AsNoTracking().Where(l => l.PartnerInvoiceId == dbInvoice.Id).ToListAsync(ct);
        var storedById = storedLines.ToDictionary(l => l.Id);
        var statements = dbInvoice is null
            ? []
            : await db.CustomerStatements.AsNoTracking().Include(s => s.Lines).Where(s => s.PartnerInvoiceId == dbInvoice.Id).ToListAsync(ct);

        foreach (var unsynced in lines.Where(l => l.OrganizationId is null).GroupBy(l => l.CustomerTenantId))
        {
            rows.Add(new DiffRow(invoiceNumber, month, unsynced.First().CustomerName, null, unsynced.Key, null, "ClienteNoSincronizado",
                unsynced.Key.ToString(), $"{unsynced.Count()} líneas de un tenant sin organización en la copia", unsynced.Sum(l => l.Subtotal), null, null, null,
                NotSynced));
        }

        var allowed = options.StatementTenantIds.Count > 0 ? options.StatementTenantIds.ToHashSet() : null;
        var orgIds = lines.Where(l => l.OrganizationId is not null).Select(l => l.OrganizationId!.Value)
            .Concat(statements.Select(s => s.OrganizationId)).Distinct().ToList();
        foreach (var orgId in orgIds)
        {
            var group = lines.Where(l => l.OrganizationId == orgId).ToList();
            var issued = statements.FirstOrDefault(s => s.OrganizationId == orgId);
            var tenant = group.FirstOrDefault()?.CustomerTenantId;
            var name = group.FirstOrDefault()?.CustomerName;
            if (group.Count > 0 && allowed is not null && !allowed.Contains(group[0].CustomerTenantId))
            {
                rows.Add(new DiffRow(invoiceNumber, month, name, orgId, tenant, issued?.Status.ToString(), "TotalEstadoDeCuenta", orgId.ToString(),
                    "El entorno no genera estados de cuenta de este cliente", group.Sum(l => l.Subtotal), null, issued?.RevenueUsd, null, NotInAllowlist));
                continue;
            }
            var prices = await db.CustomerPrices.AsNoTracking().Where(p => p.OrganizationId == orgId).ToDictionaryAsync(p => p.CatalogItemId, ct);
            var recalculated = group.Select(l => (Source: l, Line: BillingService.ChargeLine(l, Guid.Empty, itemsBySku, prices, options.FallbackMarginPercent).Line)).ToList();
            var adjustments = issued?.Lines.Where(l => !l.IsDeleted && l.Kind == StatementLineKind.Adjustment).ToList() ?? [];
            var (periodStart, periodEnd) = BillingService.ManagedPeriod(invoice, group, DateTimeOffset.UtcNow);
            var plans = group.Count == 0 ? [] : await ManagedPlanEnrollments.ChargedInAsync(db, orgId, periodStart, periodEnd, options.Managed, ct);
            var managed = ManagedServicePlans.BuildStatementLines(plans, recalculated.Select(r => r.Line).Concat(adjustments).ToList(), "USD");
            var status = issued?.Status.ToString();

            // Charges: the file's against the issued ones, by natural key (and, within a key, by amount).
            var fileByKey = recalculated.GroupBy(r => Key(r.Source.CustomerTenantId, r.Source.SubscriptionId, r.Source.ProductId, r.Source.SkuId,
                r.Source.ChargeType, r.Source.ChargeStartDate, r.Source.ChargeEndDate)).ToDictionary(g => g.Key, g => g.OrderBy(x => x.Source.Subtotal).ToList());
            var issuedCharges = issued?.Lines.Where(l => !l.IsDeleted && l.Kind == StatementLineKind.Charge && l.Category != StatementLineCategory.ManagedService).ToList() ?? [];
            var issuedByKey = issuedCharges.GroupBy(l => l.ReconciliationLineId is { } id && storedById.TryGetValue(id, out var s)
                    ? Key(s.CustomerTenantId, s.SubscriptionId, s.ProductId, s.SkuId, s.ChargeType, s.ChargeStartDate, s.ChargeEndDate)
                    : $"sin-linea-de-conciliacion#{l.ReconciliationLineId}")
                .ToDictionary(g => g.Key, g => g.OrderBy(l => l.CostUsd).ToList());
            foreach (var key in fileByKey.Keys.Union(issuedByKey.Keys).Order(StringComparer.Ordinal))
            {
                var fromFile = fileByKey.GetValueOrDefault(key) ?? [];
                var fromIssued = issuedByKey.GetValueOrDefault(key) ?? [];
                for (var i = 0; i < Math.Max(fromFile.Count, fromIssued.Count); i++)
                {
                    var f = i < fromFile.Count ? fromFile[i] : default;
                    var s = i < fromIssued.Count ? fromIssued[i] : null;
                    var description = f.Line?.Description ?? s?.Description ?? "";
                    string cause;
                    if (f.Line is null)
                    {
                        cause = NotInMicrosoft;
                    }
                    else if (s is null)
                    {
                        cause = issued is null ? StatementMissing : NewInMicrosoft;
                    }
                    else if (Math.Abs(s.CostUsd - f.Source.Subtotal) > 0.000001m)
                    {
                        cause = CostChanged;
                    }
                    else if (s.RevenueUsd == f.Line.RevenueUsd)
                    {
                        cause = Same;
                    }
                    else if (!string.Equals(s.PricingBasis, f.Line.PricingBasis, StringComparison.Ordinal))
                    {
                        cause = MappingChanged;
                        description += $" (basis {s.PricingBasis} → {f.Line.PricingBasis})";
                    }
                    else
                    {
                        cause = Math.Abs(s.RevenueUsd - f.Line.RevenueUsd) <= Cent ? Rounding : PriceChanged;
                    }
                    rows.Add(new DiffRow(invoiceNumber, month, name, orgId, tenant, status, "Cargo", i == 0 ? key : $"{key}#{i + 1}", description,
                        f.Line is null ? null : f.Source.Subtotal, s?.CostUsd, s?.RevenueUsd, f.Line?.RevenueUsd, cause));
                }
            }

            // Managed-services lines, one per service line.
            var issuedManaged = issued?.Lines.Where(l => !l.IsDeleted && l.Category == StatementLineCategory.ManagedService).ToList() ?? [];
            var enrollments = await db.ManagedPlanEnrollments.AsNoTracking().Where(e => e.OrganizationId == orgId).ToListAsync(ct);
            foreach (var line in new[] { ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure })
            {
                var lineName = ManagedServicePlans.LineName(line);
                var mine = managed.Where(m => ServiceLineOf(m.Description) == line).ToList();
                var theirs = issuedManaged.Where(m => ServiceLineOf(m.Description) == line).ToList();
                for (var i = 0; i < Math.Max(mine.Count, theirs.Count); i++)
                {
                    var m = i < mine.Count ? mine[i] : null;
                    var t = i < theirs.Count ? theirs[i] : null;
                    string cause;
                    if (m is not null && t is not null)
                    {
                        cause = m.RevenueUsd == t.RevenueUsd ? Same
                            : PercentOf(m.Description) != PercentOf(t.Description) ? PercentNotSnapshot
                            : PlanBaseChanged;
                    }
                    else if (m is null)
                    {
                        var ofLine = enrollments.Where(e => e.ServiceLine == line).ToList();
                        cause = ofLine.Count == 0 ? PlanWithoutEnrollment
                            : ofLine.Any(e => e.Status == ManagedPlanEnrollmentStatus.PendingConfirmation) ? PlanPending
                            : ofLine.Any(e => e.Status == ManagedPlanEnrollmentStatus.Active && e.EndsAt < periodStart) ? PlanEnded
                            : PlanBaseChanged;
                    }
                    else
                    {
                        cause = PlanNotIssued;
                    }
                    rows.Add(new DiffRow(invoiceNumber, month, name, orgId, tenant, status, "PlanAdministrado", $"plan|{lineName}" + (i == 0 ? "" : $"#{i + 1}"),
                        $"emitido: {t?.Description ?? "(ninguno)"} | recalculado: {m?.Description ?? "(ninguno)"}", null, null, t?.RevenueUsd, m?.RevenueUsd, cause));
                }
            }

            foreach (var a in adjustments)
            {
                rows.Add(new DiffRow(invoiceNumber, month, name, orgId, tenant, status, "AjusteManual", $"ajuste|{a.Id:N}", a.Description, null, a.CostUsd,
                    a.RevenueUsd, a.RevenueUsd, ManualAdjustment));
            }

            var recalculatedTotal = recalculated.Sum(r => r.Line.RevenueUsd) + managed.Sum(m => m.RevenueUsd) + adjustments.Sum(a => a.RevenueUsd);
            string totalCause;
            if (issued is null)
            {
                totalCause = StatementMissing;
            }
            else if (issued.RevenueUsd != issued.Lines.Where(l => !l.IsDeleted).Sum(l => l.RevenueUsd))
            {
                totalCause = IssuedTotalMismatch;
            }
            else
            {
                totalCause = issued.RevenueUsd == recalculatedTotal ? Same : StatementDiffers;
            }
            rows.Add(new DiffRow(invoiceNumber, month, name, orgId, tenant, status, "TotalEstadoDeCuenta", issued?.Number ?? orgId.ToString(),
                "Total del estado de cuenta (antes de impuestos)", group.Sum(l => l.Subtotal), issued?.CostUsd, issued?.RevenueUsd, recalculatedTotal, totalCause));
        }
        return rows;
    }

    private static ManagedServiceLine? ServiceLineOf(string description) =>
        description.StartsWith("Servicios administrados " + ManagedServicePlans.LineName(ManagedServiceLine.Azure), StringComparison.Ordinal) ? ManagedServiceLine.Azure
        : description.StartsWith("Servicios administrados " + ManagedServicePlans.LineName(ManagedServiceLine.Microsoft365), StringComparison.Ordinal) ? ManagedServiceLine.Microsoft365
        : null;

    [GeneratedRegex(@"· (?<p>[0-9]+(\.[0-9]+)?)% de ", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PercentPattern();

    private static string? PercentOf(string description) => PercentPattern().Match(description) is { Success: true } m ? m.Groups["p"].Value : null;

    /// <summary>
    /// Azure: the daily rated usage (BillingPreTaxTotal) per customer, subscription and charge period against the invoice's
    /// Subtotal for the same. Microsoft documents that they are comparable before taxes and that credits and discounts can
    /// make the invoice lower (learn.microsoft.com/partner-center/billing/read-your-bill).
    /// </summary>
    private static List<DiffRow> CompareDailyUsage(string invoiceNumber, string month, List<ReconciliationRecord> records, List<DailyUsage> usage,
        Func<Guid, (Guid Id, string Name)?> orgOf)
    {
        var rows = new List<DiffRow>();
        if (usage.Count == 0)
        {
            return rows;
        }
        static string K(string? tenant, string? subscription, DateTimeOffset? start) =>
            $"{tenant?.ToLowerInvariant()}|{subscription?.ToLowerInvariant()}|{start?.UtcDateTime:yyyy-MM}";
        var invoiced = records.Where(r => BillingCategories.Classify(r.ProductId, r.ProductName) == StatementLineCategory.AzureConsumption)
            .GroupBy(r => K(r.CustomerId, r.SubscriptionId, r.ChargeStartDate))
            .ToDictionary(g => g.Key, g => (Amount: g.Sum(r => r.Subtotal ?? 0), First: g.First()));
        var daily = usage.Where(u => u.InvoiceNumber is null || string.Equals(u.InvoiceNumber, invoiceNumber, StringComparison.OrdinalIgnoreCase))
            .GroupBy(u => K(u.CustomerId, u.SubscriptionId, u.ChargeStartDate ?? u.UsageDate))
            .ToDictionary(g => g.Key, g => (Amount: g.Sum(u => u.BillingPreTaxTotal), First: g.First()));
        foreach (var key in daily.Keys.Order(StringComparer.Ordinal))
        {
            var (amount, first) = daily[key];
            var tenant = Guid.TryParse(first.CustomerId, out var t) ? t : (Guid?)null;
            var org = tenant is { } g ? orgOf(g) : null;
            if (!invoiced.TryGetValue(key, out var inv))
            {
                rows.Add(new DiffRow(invoiceNumber, month, org?.Name ?? first.CustomerName, org?.Id, tenant, null, "UsoDiarioAzure", key,
                    "Uso diario de Azure sin línea en esta factura", null, null, null, null, DailyUsageWithoutInvoiceLine)
                { DailyUsagePreTax = amount });
                continue;
            }
            var cause = Math.Abs(inv.Amount - amount) <= Cent ? Same : DailyUsageDiffers;
            rows.Add(new DiffRow(invoiceNumber, month, org?.Name ?? first.CustomerName, org?.Id, tenant, null, "UsoDiarioAzure", key,
                $"Uso diario (BillingPreTaxTotal) {amount.ToString("0.00", CultureInfo.InvariantCulture)} frente a la factura (Subtotal)", inv.Amount, null, null, null, cause)
            { DailyUsagePreTax = amount });
        }
        return rows;
    }

    internal static readonly string[] Header =
    [
        "Factura", "MesFactura", "Organizacion", "OrganizacionId", "TenantId", "EstadoEmitido", "Tipo", "Clave", "Descripcion", "MicrosoftSubtotal",
        "UsoDiarioPreImpuestos", "EmitidoCosto", "EmitidoIngreso", "RecalculadoIngreso", "DiferenciaVsEmitido", "DiferenciaEmitidoVsMicrosoft", "CausaProbable",
    ];

    private static async Task WriteCsvAsync(string path, IReadOnlyList<DiffRow> rows, CancellationToken ct)
    {
        static string N(decimal? d) => d?.ToString("0.00####", CultureInfo.InvariantCulture) ?? "";
        static string Q(string? s) => s is null ? "" : s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Header));
        foreach (var r in rows)
        {
            sb.AppendLine(string.Join(',', Q(r.Invoice), Q(r.Month), Q(r.Organization), r.OrganizationId?.ToString() ?? "", r.TenantId?.ToString() ?? "",
                Q(r.IssuedStatus), Q(r.Type), Q(r.Key), Q(r.Description), N(r.MicrosoftSubtotal), N(r.DailyUsagePreTax), N(r.IssuedCost), N(r.IssuedRevenue),
                N(r.RecalculatedRevenue), N(r.DifferenceVsIssued), N(r.DifferenceVsMicrosoft), Q(r.Cause)));
        }
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }
        await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);
    }
}
