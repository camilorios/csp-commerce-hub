using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;
using CspCommerce.ShadowRun;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// MANAGED-02 shadow run (tools/ShadowRun) on SYNTHETIC data (Fixtures/ShadowRun): a restored copy with what was issued, the
/// Microsoft files of the month, and the diff must show at least one row of every difference type, the right amounts, and
/// leave the copy untouched. No real data exists yet; see docs/integrations/MANAGED-SHADOW-RUN.md.
/// </summary>
public sealed class ShadowRunTests : IDisposable
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-4000-8000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-4000-8000-00000000000b");
    private static readonly Guid TenantC = Guid.Parse("cccccccc-0000-4000-8000-00000000000c");
    private static readonly Guid TenantD = Guid.Parse("dddddddd-0000-4000-8000-00000000000d");
    private static readonly DateTimeOffset October = new(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset OctoberLastDay = new(2026, 10, 31, 0, 0, 0, TimeSpan.Zero);

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "ShadowRun", name);

    private readonly ApiFactory _factory = new();
    private readonly string _out = Path.Combine(Path.GetTempPath(), $"cspch-shadow-{Guid.NewGuid():N}");

    public void Dispose()
    {
        _factory.Dispose();
        if (Directory.Exists(_out))
        {
            Directory.Delete(_out, recursive: true);
        }
    }

    /// <summary>The copy: four synced customers, the October invoice G000000001 as it was ingested and issued, and the enrollments.</summary>
    private async Task<(Guid A, Guid B, Guid C, Guid D)> SeedCopyAsync()
    {
        return await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Sintético", Slug = "sint-" + Guid.NewGuid().ToString("N")[..8] };
            CatalogItem License(string sku, string product) => new()
            {
                Sku = sku,
                Name = sku,
                Category = category,
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                PartnerCenterProductId = product,
                PartnerCenterSkuId = "0001",
            };
            CatalogItem Plan(string sku, ManagedServiceLine line, decimal percent) => new()
            {
                Sku = sku,
                Name = sku,
                Category = category,
                Kind = CatalogItemKind.ManagedService,
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 1,
                IsPublished = true,
                PricingModel = CatalogPricingModel.PercentOfStatement,
                ServiceLine = line,
                PercentOfStatement = percent,
            };
            var vip = Plan("MS-M365-VIP", ManagedServiceLine.Microsoft365, 25m);
            var m365Business = Plan("MS-M365-BUSINESS", ManagedServiceLine.Microsoft365, 10m);
            var azureBusiness = Plan("MS-AZURE-BUSINESS", ManagedServiceLine.Azure, 10m);
            // The second license was not in the catalog when the statement was issued (fallback margin); it is now.
            db.CatalogItems.AddRange(License("BB-M", "CFQ7TTC0LH18"), License("SYNT-M", "CFQ7TTC0SYNT"), vip, m365Business, azureBusiness);
            Organization Org(string name, Guid tenant) => new() { Name = name, CountryCode = "GT", PartnerCenterTenantId = tenant };
            var (a, b, c, d) = (Org("Cliente Sintético A", TenantA), Org("Cliente Sintético B", TenantB), Org("Cliente Sintético C", TenantC),
                Org("Cliente Sintético D", TenantD));
            db.Organizations.AddRange(a, b, c, d);
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = "G000000001",
                InvoiceDate = new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero),
                IngestStatus = InvoiceIngestStatus.Ingested,
                Currency = "USD",
                BillingPeriodStart = October,
                BillingPeriodEnd = OctoberLastDay,
                TotalCharges = 999m,
                LineCount = 10,
            };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();

            ReconciliationLine Rec(Organization org, string sub, decimal subtotal, string product = "CFQ7TTC0LH18", string name = "Microsoft 365 Business Basic") => new()
            {
                PartnerInvoiceId = invoice.Id,
                CustomerTenantId = org.PartnerCenterTenantId!.Value,
                OrganizationId = org.Id,
                CustomerName = org.Name,
                ProductId = product,
                SkuId = "0001",
                ProductName = name,
                SubscriptionId = sub,
                ChargeType = "new",
                Subtotal = subtotal,
                Total = subtotal,
                Currency = "USD",
                UnitPrice = product == BillingCategories.AzurePlanProductId ? 0 : 6,
                EffectiveUnitPrice = product == BillingCategories.AzurePlanProductId ? 0 : 6,
                ChargeStartDate = October,
                ChargeEndDate = OctoberLastDay,
                TermAndBillingCycle = product == BillingCategories.AzurePlanProductId ? null : "One-Month commitment for monthly billing",
            };
            var recA = new Dictionary<string, ReconciliationLine>
            {
                ["same"] = Rec(a, "sub-a-same", 60m),
                ["cost"] = Rec(a, "sub-a-cost", 50m),
                ["price"] = Rec(a, "sub-a-price", 30m),
                ["map"] = Rec(a, "sub-a-map", 30m, "CFQ7TTC0SYNT", "Producto Sintético Recién Mapeado"),
                ["round"] = Rec(a, "sub-a-round", 10m),
                ["gone"] = Rec(a, "sub-a-gone", 15m),
                ["az1"] = Rec(a, "sub-a-az1", 100m, BillingCategories.AzurePlanProductId, "Azure plan"),
                ["az2"] = Rec(a, "sub-a-az2", 50m, BillingCategories.AzurePlanProductId, "Azure plan"),
            };
            var recC = Rec(c, "sub-c-1", 40m);
            var recD = Rec(d, "sub-d-1", 20m);
            db.ReconciliationLines.AddRange(recA.Values);
            db.ReconciliationLines.AddRange(recC, recD);
            await db.SaveChangesAsync();

            StatementLine Charge(ReconciliationLine r, decimal revenue, string basis = Rebilling.BasisCatalog) => new()
            {
                Kind = StatementLineKind.Charge,
                Category = BillingCategories.Classify(r.ProductId, r.ProductName),
                ReconciliationLineId = r.Id,
                Description = $"{r.ProductName} · new",
                SubscriptionId = r.SubscriptionId,
                Quantity = 1,
                CostUsd = r.Subtotal,
                RevenueUsd = revenue,
                ChargeStartDate = r.ChargeStartDate,
                ChargeEndDate = r.ChargeEndDate,
                PricingBasis = basis,
            };
            StatementLine Managed(ManagedServiceLine line, string plan, decimal percent, decimal baseAmount, decimal fee) => new()
            {
                Kind = StatementLineKind.Charge,
                Category = StatementLineCategory.ManagedService,
                Quantity = 1,
                CostUsd = 0,
                RevenueUsd = fee,
                Description = $"Servicios administrados {ManagedServicePlans.LineName(line)} · Plan {plan} · {ManagedServicePlans.PercentText(percent)}% de " +
                              $"{baseAmount.ToString("N2", System.Globalization.CultureInfo.InvariantCulture)} USD de {ManagedServicePlans.LineName(line)}",
                ChargeStartDate = October,
                ChargeEndDate = OctoberLastDay,
                PricingBasis = ManagedServicePlans.BasisManagedPercent,
            };
            CustomerStatement Statement(Organization org, params StatementLine[] lines)
            {
                var s = new CustomerStatement
                {
                    OrganizationId = org.Id,
                    PartnerInvoiceId = invoice.Id,
                    Number = $"EC-G000000001-{org.Id.ToString("N")[..8].ToUpperInvariant()}",
                    Currency = "USD",
                };
                s.Lines.AddRange(lines);
                s.RecalculateTotals();
                s.Approve(null, new DateTimeOffset(2026, 11, 9, 13, 0, 0, TimeSpan.Zero));
                return s;
            }
            db.CustomerStatements.Add(Statement(a,
                Charge(recA["same"], 72m), Charge(recA["cost"], 60m), Charge(recA["price"], 33m),
                Charge(recA["map"], 30m, Rebilling.BasisFallbackMargin), Charge(recA["round"], 12.01m), Charge(recA["gone"], 18m),
                Charge(recA["az1"], 100m, Rebilling.BasisFallbackMargin), Charge(recA["az2"], 50m, Rebilling.BasisFallbackMargin),
                // Issued before MANAGED-02 with the catalog's 25 %; the enrollment froze 15 %.
                Managed(ManagedServiceLine.Microsoft365, "VIP", 25m, 225.01m, 56.25m),
                // A plan delivered before MANAGED-02, still pending confirmation.
                Managed(ManagedServiceLine.Azure, "Business", 10m, 150m, 15m),
                new StatementLine
                {
                    Kind = StatementLineKind.Adjustment,
                    Category = StatementLineCategory.Adjustment,
                    Description = "Descuento comercial",
                    RevenueUsd = -5m,
                    PricingBasis = Rebilling.BasisManual,
                }));
            var statementC = Statement(c, Charge(recC, 48m), Managed(ManagedServiceLine.Microsoft365, "Business", 10m, 99.9m, 9.99m),
                Managed(ManagedServiceLine.Azure, "Business", 10m, 30m, 3m));
            statementC.RevenueUsd += 1m; // a total edited by hand: it no longer adds up
            db.CustomerStatements.Add(statementC);
            db.CustomerStatements.Add(Statement(d, Charge(recD, 24m), Managed(ManagedServiceLine.Microsoft365, "Business", 10m, 24m, 2.40m)));

            ManagedPlanEnrollment Enrollment(Organization org, CatalogItem item, decimal percent, ManagedPlanEnrollmentStatus status, DateTimeOffset? endsAt = null) => new()
            {
                OrganizationId = org.Id,
                ServiceLine = item.ServiceLine!.Value,
                CatalogItemId = item.Id,
                PlanName = item.Name,
                Sku = item.Sku,
                PercentOfStatement = percent,
                PercentBase = item.ServiceLine!.Value,
                Status = status,
                Origin = status == ManagedPlanEnrollmentStatus.PendingConfirmation ? ManagedPlanEnrollmentOrigin.Backfill : ManagedPlanEnrollmentOrigin.Purchase,
                StartsAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                EndsAt = endsAt,
            };
            db.ManagedPlanEnrollments.AddRange(
                Enrollment(a, vip, 15m, ManagedPlanEnrollmentStatus.Active),
                Enrollment(a, azureBusiness, 10m, ManagedPlanEnrollmentStatus.PendingConfirmation),
                Enrollment(b, m365Business, 10m, ManagedPlanEnrollmentStatus.Active),
                Enrollment(c, m365Business, 10m, ManagedPlanEnrollmentStatus.Active),
                Enrollment(c, azureBusiness, 10m, ManagedPlanEnrollmentStatus.Active, new DateTimeOffset(2026, 8, 31, 23, 59, 59, TimeSpan.Zero)));
            await db.SaveChangesAsync();
            return (a.Id, b.Id, c.Id, d.Id);
        });
    }

    private Task<string> CopyConnectionAsync() => ApiFactory.UsesPostgres
        ? Task.FromResult(_factory.OwnerConnectionString!)
        : _factory.WithDbAsync(db => Task.FromResult(db.Database.GetConnectionString()!));

    private Task<string> FingerprintAsync() => _factory.WithDbAsync(async db =>
    {
        var statements = await db.CustomerStatements.AsNoTracking().Include(s => s.Lines).OrderBy(s => s.Number).ToListAsync();
        var enrollments = await db.ManagedPlanEnrollments.AsNoTracking().OrderBy(e => e.Id).Select(e => new { e.Id, e.ConcurrencyStamp, e.Status }).ToListAsync();
        return string.Join(";", statements.Select(s => $"{s.Number}:{s.RevenueUsd}:{s.ConcurrencyStamp}:{s.Lines.Count}")) + "|" +
               string.Join(";", enrollments.Select(e => $"{e.Id}:{e.ConcurrencyStamp}:{e.Status}")) + "|" +
               await db.ReconciliationLines.CountAsync() + "|" + await db.AuditEntries.CountAsync();
    });

    [Fact]
    public async Task ShadowRun_SyntheticMonth_ReportsEveryDifferenceType_WithItsAmounts_AndNeverWritesTheCopy()
    {
        var (a, b, c, d) = await SeedCopyAsync();
        var before = await FingerprintAsync();
        var output = Path.Combine(_out, "diff.csv");

        var result = await ShadowRunner.RunAsync(new ShadowOptions
        {
            ConnectionString = await CopyConnectionAsync(),
            ReconciliationFiles = [Fixture("synthetic-invoice-recon-G000000001-G000000002.csv")],
            DailyUsageFiles = [Fixture("synthetic-daily-rated-usage-G000000001.csv")],
            Months = ["2026-11"],
            Invoices = ["G000000002"],
            OutputPath = output,
        }, CancellationToken.None);

        Assert.Equal(["G000000001", "G000000002"], result.InvoicesRecalculated);
        var causes = result.Rows.Select(r => r.Cause).ToHashSet();
        string[] expected =
        [
            ShadowRunner.Same, ShadowRunner.Rounding, ShadowRunner.CostChanged, ShadowRunner.MappingChanged, ShadowRunner.PriceChanged,
            ShadowRunner.NewInMicrosoft, ShadowRunner.NotInMicrosoft, ShadowRunner.StatementMissing, ShadowRunner.NotSynced, ShadowRunner.ManualAdjustment,
            ShadowRunner.PercentNotSnapshot, ShadowRunner.PlanBaseChanged, ShadowRunner.PlanPending, ShadowRunner.PlanEnded, ShadowRunner.PlanWithoutEnrollment,
            ShadowRunner.PlanNotIssued, ShadowRunner.IssuedTotalMismatch, ShadowRunner.StatementDiffers, ShadowRunner.InvoiceFileDiffers,
            ShadowRunner.InvoiceNotIngested, ShadowRunner.DailyUsageDiffers, ShadowRunner.DailyUsageWithoutInvoiceLine,
        ];
        Assert.Empty(expected.Except(causes));

        DiffRow Row(Guid org, string type, string keyPart) => result.Rows.Single(r => r.Invoice == "G000000001" && r.OrganizationId == org && r.Type == type && r.Key.Contains(keyPart, StringComparison.Ordinal));
        // Licenses: revenue = subtotal × 7.20 / 6.00 (catalog 6.00 + 20 %).
        Assert.Equal((72m, 72m, ShadowRunner.Same), (Row(a, "Cargo", "sub-a-same").IssuedRevenue!.Value, Row(a, "Cargo", "sub-a-same").RecalculatedRevenue!.Value, Row(a, "Cargo", "sub-a-same").Cause));
        var cost = Row(a, "Cargo", "sub-a-cost");
        Assert.Equal((55m, 50m, 66m, -5m), (cost.MicrosoftSubtotal!.Value, cost.IssuedCost!.Value, cost.RecalculatedRevenue!.Value, cost.DifferenceVsMicrosoft!.Value));
        Assert.Equal(3m, Row(a, "Cargo", "sub-a-price").DifferenceVsIssued);
        Assert.Equal((36m, ShadowRunner.MappingChanged), (Row(a, "Cargo", "sub-a-map").RecalculatedRevenue!.Value, Row(a, "Cargo", "sub-a-map").Cause));
        Assert.Equal(-0.01m, Row(a, "Cargo", "sub-a-round").DifferenceVsIssued);
        Assert.Equal((18m, null), (Row(a, "Cargo", "sub-a-gone").IssuedRevenue!.Value, Row(a, "Cargo", "sub-a-gone").RecalculatedRevenue));
        Assert.Equal((null, 14.40m), (Row(a, "Cargo", "sub-a-new").IssuedRevenue, Row(a, "Cargo", "sub-a-new").RecalculatedRevenue!.Value));
        // Managed: 15 % (the enrollment's snapshot) of the license base 72 + 66 + 36 + 36 + 12 + 14.40 = 236.40 → 35.46, issued at 25 %.
        var m365 = Row(a, "PlanAdministrado", "Microsoft 365");
        Assert.Equal((56.25m, 35.46m, ShadowRunner.PercentNotSnapshot), (m365.IssuedRevenue!.Value, m365.RecalculatedRevenue!.Value, m365.Cause));
        Assert.Equal((15m, null, ShadowRunner.PlanPending), (Row(a, "PlanAdministrado", "Azure").IssuedRevenue!.Value, Row(a, "PlanAdministrado", "Azure").RecalculatedRevenue, Row(a, "PlanAdministrado", "Azure").Cause));
        Assert.Equal((null, 2.40m, ShadowRunner.PlanNotIssued), (Row(b, "PlanAdministrado", "Microsoft 365").IssuedRevenue, Row(b, "PlanAdministrado", "Microsoft 365").RecalculatedRevenue!.Value, Row(b, "PlanAdministrado", "Microsoft 365").Cause));
        Assert.Equal((9.99m, 4.80m, ShadowRunner.PlanBaseChanged), (Row(c, "PlanAdministrado", "Microsoft 365").IssuedRevenue!.Value, Row(c, "PlanAdministrado", "Microsoft 365").RecalculatedRevenue!.Value, Row(c, "PlanAdministrado", "Microsoft 365").Cause));
        Assert.Equal(ShadowRunner.PlanEnded, Row(c, "PlanAdministrado", "Azure").Cause);
        Assert.Equal(ShadowRunner.PlanWithoutEnrollment, Row(d, "PlanAdministrado", "Microsoft 365").Cause);
        Assert.Equal(ShadowRunner.IssuedTotalMismatch, result.Rows.Single(r => r.OrganizationId == c && r.Type == "TotalEstadoDeCuenta").Cause);
        // Statement A: charges 72+66+36+36+12+14.40+100+50 = 386.40, managed 35.46, adjustment -5 → 416.86.
        var totalA = result.Rows.Single(r => r.OrganizationId == a && r.Invoice == "G000000001" && r.Type == "TotalEstadoDeCuenta");
        Assert.Equal((416.86m, ShadowRunner.StatementDiffers), (totalA.RecalculatedRevenue!.Value, totalA.Cause));
        // Azure daily usage: 10 × 10.00 = invoice 100.00; 5 × 11.00 = 55.00 against 50.00; sub-a-az3 is not on the invoice.
        Assert.Equal(ShadowRunner.Same, result.Rows.Single(r => r.Type == "UsoDiarioAzure" && r.Key.Contains("sub-a-az1", StringComparison.Ordinal)).Cause);
        var az2 = result.Rows.Single(r => r.Type == "UsoDiarioAzure" && r.Key.Contains("sub-a-az2", StringComparison.Ordinal));
        Assert.Equal((55m, 50m, -5m), (az2.DailyUsagePreTax!.Value, az2.MicrosoftSubtotal!.Value, az2.DifferenceVsMicrosoft!.Value));

        // The CSV has every row, and the copy is exactly as it was (nothing written, not even an audit row).
        var csv = await File.ReadAllLinesAsync(output);
        Assert.Equal(string.Join(',', ShadowRunner.Header), csv[0].TrimStart('\uFEFF'));
        Assert.Equal(result.Rows.Count + 1, csv.Length);
        Assert.Equal(before, await FingerprintAsync());
        var keep = Environment.GetEnvironmentVariable("SHADOW_RUN_KEEP_DIR");
        if (!string.IsNullOrEmpty(keep))
        {
            Directory.CreateDirectory(keep);
            File.Copy(output, Path.Combine(keep, "diff-sintetico.csv"), overwrite: true);
        }
    }

    [Fact]
    public async Task ShadowRun_StatementTenantIds_LeavesTheOtherCustomersOut_AndTheCopyIsReadOnly()
    {
        var (a, b, _, _) = await SeedCopyAsync();
        var result = await ShadowRunner.RunAsync(new ShadowOptions
        {
            ConnectionString = await CopyConnectionAsync(),
            ReconciliationFiles = [Fixture("synthetic-invoice-recon-G000000001-G000000002.csv")],
            Invoices = ["G000000001"],
            OutputPath = Path.Combine(_out, "diff.csv"),
            StatementTenantIds = [TenantA],
        }, CancellationToken.None);

        Assert.Contains(result.Rows, r => r.OrganizationId == b && r.Cause == ShadowRunner.NotInAllowlist);
        Assert.DoesNotContain(result.Rows, r => r.OrganizationId == a && r.Cause == ShadowRunner.NotInAllowlist);
        Assert.DoesNotContain(result.Rows, r => r.Type == "UsoDiarioAzure");

        // The connection the tool opens refuses writes.
        await using var copy = ShadowRunner.Open(await CopyConnectionAsync());
        var statement = await copy.CustomerStatements.AsTracking().FirstAsync();
        statement.FiscalSeries = "escritura de prueba";
        await Assert.ThrowsAnyAsync<Exception>(() => copy.SaveChangesAsync());
    }
}
