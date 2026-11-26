using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>DIFF-LINE-01: pure per-line classification of the Microsoft invoice against the portal.</summary>
public class ReconciliationLineClassifyTests
{
    private static ReconciliationLine Line(decimal quantity = 10m, decimal subtotal = 60m, string? chargeType = "new", Guid? org = null,
        string product = "CFQ7TTC0LH18", string? credit = null) => new()
        {
            OrganizationId = org ?? Guid.NewGuid(),
            ProductId = product,
            ProductName = "Microsoft 365 Business Basic",
            ChargeType = chargeType,
            BillableQuantity = quantity,
            Subtotal = subtotal,
            EffectiveUnitPrice = 6m,
            CreditReasonCode = credit,
        };

    [Fact]
    public void SameQuantity_AtCatalogPrice_Matches()
    {
        Assert.Equal((ReconciliationLineStatus.Match, 0m), ReconciliationResults.Classify(Line(), 10m, unmapped: false));
        Assert.Equal((ReconciliationLineStatus.Match, 0m), ReconciliationResults.Classify(Line(chargeType: "cycleCharge"), 10m, unmapped: false));
    }

    [Fact]
    public void MicrosoftBillsMoreLicenses_PositiveDifference_PartnerLosesMargin()
    {
        // 12 licenses billed by Microsoft for $72, the customer has 10: $12 of cost is not billed.
        Assert.Equal((ReconciliationLineStatus.QuantityDiff, 12.00m), ReconciliationResults.Classify(Line(12m, 72m), 10m, unmapped: false));
    }

    [Fact]
    public void MicrosoftBillsFewerLicenses_NegativeDifference()
    {
        // 8 licenses for $48, the customer has 10 in the portal: −$12 (the customer would be billed for 2 Microsoft did not charge).
        Assert.Equal((ReconciliationLineStatus.QuantityDiff, -12.00m), ReconciliationResults.Classify(Line(8m, 48m), 10m, unmapped: false));
    }

    [Fact]
    public void NoOrganizationOrSubscription_IsNoSubscription_WithTheWholeCost()
    {
        var unsynced = Line(subtotal: 30m);
        unsynced.OrganizationId = null;
        Assert.Equal((ReconciliationLineStatus.NoSubscription, 30m), ReconciliationResults.Classify(unsynced, null, unmapped: false));
        Assert.Equal((ReconciliationLineStatus.NoSubscription, 60m), ReconciliationResults.Classify(Line(), null, unmapped: true));
    }

    [Fact]
    public void Unmapped_IsNoPrice()
    {
        Assert.Equal((ReconciliationLineStatus.NoPrice, 0m), ReconciliationResults.Classify(Line(12m, 72m), 10m, unmapped: true));
    }

    [Theory]
    [InlineData("addQuantity", 18, null)]
    [InlineData("removeQuantity", 0, null)]
    [InlineData("cancelImmediate", -12, null)]
    [InlineData("new", -5, null)]
    [InlineData("new", 5, "CustomerCredit")]
    public void CreditsRefundsAndProratedChanges_AreAdjustments(string chargeType, int subtotal, string? credit)
    {
        Assert.Equal((ReconciliationLineStatus.Adjustment, 0m),
            ReconciliationResults.Classify(Line(3m, subtotal, chargeType, credit: credit), 10m, unmapped: false));
    }

    [Fact]
    public void AzureConsumption_IsNotComparedByQuantity()
    {
        var usage = Line(1234.5m, 100m, "renew", product: BillingCategories.AzurePlanProductId);
        usage.ProductName = "Azure plan";
        Assert.Equal((ReconciliationLineStatus.Match, 0m), ReconciliationResults.Classify(usage, 1m, unmapped: false));
    }

    [Theory]
    [InlineData(ReconciliationLineStatus.QuantityDiff, true)]
    [InlineData(ReconciliationLineStatus.NoSubscription, true)]
    [InlineData(ReconciliationLineStatus.NoPrice, true)]
    [InlineData(ReconciliationLineStatus.Match, false)]
    [InlineData(ReconciliationLineStatus.Adjustment, false)]
    public void Unresolved_AreTheStatusesThatNeedAction(ReconciliationLineStatus status, bool unresolved) =>
        Assert.Equal(unresolved, ReconciliationResults.IsUnresolved(status));
}

/// <summary>DIFF-LINE-01 and BILLING-COUNT-01 through the API: per-line results, counts and the sidebar counter.</summary>
public sealed class ReconciliationLineDiffApiTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private sealed record Seeded(Guid InvoiceId, Guid OrgA);

    /// <summary>
    /// One ingested invoice with a line of each kind: matching (10 = 10), quantity difference (12 vs 10), a customer
    /// without organization, a product without catalog item, and a prorated add of licenses.
    /// </summary>
    private async Task<Seeded> SeedAsync(DateTimeOffset? periodStart = null, string number = "G016907411")
    {
        var orgA = await _factory.SeedOrganizationAsync("Cliente A");
        var invoiceId = await _factory.WithDbAsync(async db =>
        {
            var tenantA = Guid.NewGuid();
            (await db.Organizations.FindAsync(orgA.Id))!.PartnerCenterTenantId = tenantA;
            if (!db.CatalogItems.Any(i => i.Sku == "BB-M"))
            {
                db.CatalogItems.Add(new CatalogItem
                {
                    Sku = "BB-M",
                    Name = "Business Basic",
                    Category = new ProductCategory { Name = "M365", Slug = $"m365-{Guid.NewGuid():N}" },
                    CostUsd = 6m,
                    DefaultMarginPercent = 20m,
                    PartnerCenterProductId = "CFQ7TTC0LH18",
                    PartnerCenterSkuId = "0001",
                });
            }
            db.CustomerSubscriptions.AddRange(
                new CustomerSubscription { OrganizationId = orgA.Id, PartnerCenterSubscriptionId = $"SUB-MATCH-{number}", Quantity = 10 },
                new CustomerSubscription { OrganizationId = orgA.Id, PartnerCenterSubscriptionId = $"sub-diff-{number}", Quantity = 10 },
                new CustomerSubscription { OrganizationId = orgA.Id, PartnerCenterSubscriptionId = $"SUB-NOPRICE-{number}", Quantity = 5 });
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = number,
                IngestStatus = InvoiceIngestStatus.Ingested,
                IngestedAt = DateTimeOffset.UtcNow,
                LineCount = 5,
                BillingPeriodStart = periodStart ?? new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
                Currency = "USD",
            };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();
            ReconciliationLine L(string subscription, string product, decimal qty, decimal subtotal, string charge = "new", Guid? org = null, Guid? tenant = null) => new()
            {
                PartnerInvoiceId = invoice.Id,
                CustomerTenantId = tenant ?? tenantA,
                OrganizationId = org,
                CustomerName = org is null ? "Sin sincronizar" : "Cliente A",
                ProductId = product,
                SkuId = "0001",
                ProductName = product == "CFQ7TTC0LH18" ? "Microsoft 365 Business Basic" : "Producto sin catálogo",
                SubscriptionId = $"{subscription}-{number}",
                ChargeType = charge,
                UnitPrice = 6m,
                EffectiveUnitPrice = 6m,
                BillableQuantity = qty,
                Subtotal = subtotal,
                Total = subtotal,
                Currency = "USD",
            };
            db.ReconciliationLines.AddRange(
                L("SUB-MATCH", "CFQ7TTC0LH18", 10m, 60m, org: orgA.Id),
                L("SUB-DIFF", "CFQ7TTC0LH18", 12m, 72m, org: orgA.Id),
                L("SUB-UNKNOWN", "CFQ7TTC0LH18", 4m, 24m, tenant: Guid.NewGuid()),
                L("SUB-NOPRICE", "CFQ7TTC0XXXX", 5m, 50m, org: orgA.Id),
                L("SUB-DIFF", "CFQ7TTC0LH18", 2m, 6m, "addQuantity", org: orgA.Id));
            await db.SaveChangesAsync();
            return invoice.Id;
        });
        return new Seeded(invoiceId, orgA.Id);
    }

    [Fact]
    public async Task Reconciliation_ReturnsEachLine_WithStatusDifferenceAndCountsThatAddUp()
    {
        var seeded = await SeedAsync();
        var finance = _factory.CreateClientAs(TestUser.Finance());

        var summary = (await finance.GetFromJsonAsync<ReconciliationSummaryDto>($"/api/v1/billing/invoices/{seeded.InvoiceId}/reconciliation", Json))!;

        Assert.Equal(5, summary.Lines);
        Assert.Equal(new ReconciliationStatusCounts(Match: 1, QuantityDiff: 1, NoSubscription: 1, NoPrice: 1, Adjustment: 1), summary.StatusCounts);
        var c = summary.StatusCounts!;
        Assert.Equal(summary.Lines, c.Match + c.QuantityDiff + c.NoSubscription + c.NoPrice + c.Adjustment);
        Assert.False(summary.LineResultsTruncated);
        var lines = summary.LineResults!;
        Assert.Equal(5, lines.Count);
        // Unresolved first, costliest first: the unsynced customer ($24), the extra licenses ($12), then the unpriced product.
        Assert.Equal([ReconciliationLineStatus.NoSubscription, ReconciliationLineStatus.QuantityDiff, ReconciliationLineStatus.NoPrice],
            lines.Take(3).Select(l => l.Status));
        var diff = lines.Single(l => l.Status == ReconciliationLineStatus.QuantityDiff);
        Assert.Equal((12m, 10m, 72m, 12.00m), (diff.MicrosoftQuantity, diff.CustomerQuantity!.Value, diff.MicrosoftCostUsd, diff.DifferenceUsd));
        Assert.Null(diff.BilledUsd); // no statement generated yet
        Assert.Equal(Rebilling.BasisCatalog, diff.PricingBasis);
        Assert.Null(lines.Single(l => l.Status == ReconciliationLineStatus.NoSubscription).CustomerQuantity);
        Assert.Equal(Rebilling.BasisFallbackMargin, lines.Single(l => l.Status == ReconciliationLineStatus.NoPrice).PricingBasis);
        Assert.Equal(3, summary.UnresolvedLines);
        Assert.Equal(36.00m, summary.UnresolvedDifferenceUsd); // 24 + 12 + 0
    }

    [Fact]
    public async Task Reconciliation_ShowsWhatTheDraftStatementBills()
    {
        var seeded = await SeedAsync();
        var finance = _factory.CreateClientAs(TestUser.Finance());
        Assert.Equal(HttpStatusCode.OK, (await finance.PostAsync($"/api/v1/billing/invoices/{seeded.InvoiceId}/statements", null)).StatusCode);

        var summary = (await finance.GetFromJsonAsync<ReconciliationSummaryDto>($"/api/v1/billing/invoices/{seeded.InvoiceId}/reconciliation", Json))!;

        var match = summary.LineResults!.Single(l => l.Status == ReconciliationLineStatus.Match);
        Assert.Equal(72.00m, match.BilledUsd); // $60 cost × 7.20 / 6
        Assert.Null(summary.LineResults!.Single(l => l.Status == ReconciliationLineStatus.NoSubscription).BilledUsd);
    }

    [Fact]
    public async Task OpenDifferences_CountsTheLatestIngestedInvoice_ForPartnerRolesOnly()
    {
        var finance = _factory.CreateClientAs(TestUser.Finance());
        var empty = (await finance.GetFromJsonAsync<OpenDifferencesDto>("/api/v1/billing/reconciliation/open-differences", Json))!;
        Assert.Equal(new OpenDifferencesDto(null, null, 0, 0m), empty);

        await SeedAsync(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), "G000000001");
        var latest = await SeedAsync(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), "G000000002");

        var open = (await finance.GetFromJsonAsync<OpenDifferencesDto>("/api/v1/billing/reconciliation/open-differences", Json))!;
        Assert.Equal(new OpenDifferencesDto(latest.InvoiceId, "G000000002", 3, 36.00m), open);

        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClientAs(TestUser.Admin()).GetAsync("/api/v1/billing/reconciliation/open-differences")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClientAs(TestUser.Operator()).GetAsync("/api/v1/billing/reconciliation/open-differences")).StatusCode);
        // Customers never see Microsoft's invoice to the partner.
        var customer = _factory.CreateClientAs(TestUser.Customer());
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/v1/billing/reconciliation/open-differences")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/v1/billing/invoices/{latest.InvoiceId}/reconciliation")).StatusCode);
    }
}
