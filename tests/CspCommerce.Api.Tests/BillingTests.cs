using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

public class RebillingRulesTests
{
    private static CatalogItem Item(decimal cost = 6m, decimal margin = 20m) =>
        new() { Sku = "BB", Name = "Business Basic", CostUsd = cost, DefaultMarginPercent = margin };

    [Fact]
    public void Revenue_ScalesMicrosoftsProratedCost_ByCustomerPrice()
    {
        // Half a month of 10 licenses at $6 effective = $30 cost; customer unit $7.20 → $36.
        var (revenue, basis) = Rebilling.Revenue(30m, 6m, Item(), null, 0);

        Assert.Equal(36.00m, revenue);
        Assert.Equal(Rebilling.BasisCatalog, basis);
    }

    [Fact]
    public void Revenue_UsesCustomerSpecificPrice_AndKeepsCreditsNegative()
    {
        var fixedPrice = new CustomerPrice { FixedUnitPriceUsd = 6.6m };

        Assert.Equal((66.00m, Rebilling.BasisCustomerPrice), Rebilling.Revenue(60m, 6m, Item(), fixedPrice, 0));
        Assert.Equal(-11.00m, Rebilling.Revenue(-10m, 6m, Item(), fixedPrice, 0).Revenue); // −10 × 6.60 / 6
    }

    [Fact]
    public void Revenue_FallsBackToMargin_WithoutMappingOrUnitPrice()
    {
        Assert.Equal((110.00m, Rebilling.BasisFallbackMargin), Rebilling.Revenue(100m, 0.0123m, null, null, 10));
        Assert.Equal((5.00m, Rebilling.BasisFallbackMargin), Rebilling.Revenue(5m, 0m, Item(), null, 0));
    }
}

/// <summary>Billed reconciliation ingestion, statements, profitability and ERP export against the simulator.</summary>
public sealed class BillingFlowTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _finance = TestUser.Finance();
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();
    private readonly Guid _tenantUnknown = Guid.NewGuid();
    private readonly TestUser _customerA = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    private static object Record(Guid tenant, string name, string product, string sku, decimal effectiveUnit, decimal subtotal, string chargeType = "new", string currency = "USD") => new
    {
        CustomerId = tenant.ToString(),
        CustomerName = name,
        InvoiceNumber = "G016907411",
        ProductId = product,
        SkuId = sku,
        AvailabilityId = "CFQ7TTC0K971",
        ProductName = "Microsoft 365 Business Basic",
        SubscriptionId = Guid.NewGuid().ToString(),
        ChargeType = chargeType,
        UnitPrice = effectiveUnit,
        EffectiveUnitPrice = effectiveUnit,
        BillableQuantity = 10m,
        Subtotal = subtotal,
        TaxTotal = 0m,
        Total = subtotal,
        Currency = currency,
        ChargeStartDate = "2026-09-01T00:00:00Z",
        ChargeEndDate = "2026-09-30T00:00:00Z",
    };

    private async Task<Guid> SeedAndIngestAsync()
    {
        var orgA = await _factory.SeedOrganizationAsync("Cliente A", (_customerA.ObjectId, OrganizationRole.CustomerAdmin));
        var orgB = await _factory.SeedOrganizationAsync("Cliente B");
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(orgA.Id))!.PartnerCenterTenantId = _tenantA;
            (await db.Organizations.FindAsync(orgB.Id))!.PartnerCenterTenantId = _tenantB;
            db.CatalogItems.Add(new CatalogItem
            {
                Sku = "BB-M",
                Name = "Business Basic",
                Category = new ProductCategory { Name = "M365", Slug = "m365" },
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
            });
            return await db.SaveChangesAsync();
        });
        _factory.PartnerCenter.ReconciliationRecords.AddRange(
        [
            Record(_tenantA, "Cliente A", "CFQ7TTC0LH18", "0001", 6m, 60m),
            Record(_tenantA, "Cliente A", "CFQ7TTC0LH18", "0001", 6m, -12m, "cancelImmediate"),
            Record(_tenantB, "Cliente B", "DZH318Z0BPS6", "0001", 0.01m, 100m, "usage"),
            Record(_tenantUnknown, "Sin sincronizar", "CFQ7TTC0LH18", "0001", 6m, 30m),
        ]);

        var finance = _factory.CreateClientAs(_finance);
        var created = await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest(" g016907411 "), Json);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var invoice = (await created.Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;
        Assert.Equal("G016907411", invoice.InvoiceNumber);

        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).StatusCode);
        for (var i = 0; i < 300; i++)
        {
            var list = await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json);
            var current = list!.Single(x => x.Id == invoice.Id);
            if (current.IngestStatus is InvoiceIngestStatus.Ingested or InvoiceIngestStatus.Failed)
            {
                Assert.Equal(InvoiceIngestStatus.Ingested, current.IngestStatus);
                Assert.Equal(4, current.LineCount);
                Assert.Equal(178m, current.TotalCharges);
                return invoice.Id;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Ingestion did not finish.");
    }

    [Fact]
    public async Task Ingestion_FollowsExportPollingAndBlob_AndResolvesCustomers()
    {
        var invoiceId = await SeedAndIngestAsync();

        var lines = await _factory.WithDbAsync(db => db.ReconciliationLines.Where(l => l.PartnerInvoiceId == invoiceId).ToListAsync());
        var summary = await _factory.CreateClientAs(_finance).GetFromJsonAsync<ReconciliationSummaryDto>($"/api/v1/billing/invoices/{invoiceId}/reconciliation", Json);

        Assert.Equal(3, lines.Count(l => l.OrganizationId is not null));
        Assert.Equal(_tenantUnknown, Assert.Single(summary!.UnassignedCustomers).CustomerTenantId);
        Assert.Equal(178m, summary.Total);
        Assert.Contains(summary.ByChargeType, c => c.ChargeType == "usage" && c.Subtotal == 100m);
        // The SAS token travels only in the blob request, never through Graph or the API.
        Assert.Single(_factory.PartnerCenter.Requests, r => r.PathAndQuery.Contains("SUPER-SECRET"));
    }

    [Fact]
    public async Task Statements_RebillProportionally_KeepAdjustments_AndFreezeOnApproval()
    {
        var invoiceId = await SeedAndIngestAsync();
        var finance = _factory.CreateClientAs(_finance);

        var generated = await (await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null)).Content.ReadFromJsonAsync<StatementGenerationResult>(Json);
        var rows = await finance.GetFromJsonAsync<List<ProfitabilityRow>>($"/api/v1/billing/invoices/{invoiceId}/profitability", Json);

        Assert.Equal((2, 0, 1), (generated!.Created, generated.Rebuilt, generated.UnassignedLines));
        var a = rows!.Single(r => r.OrganizationName == "Cliente A");
        Assert.Equal((48m, 57.60m), (a.Cost, a.Revenue)); // (60 − 12) × 7.20 / 6
        Assert.Equal(16.67m, a.MarginPercent);
        var b = rows.Single(r => r.OrganizationName == "Cliente B");
        Assert.Equal((100m, 100m, 1), (b.Cost, b.Revenue, b.UnmappedLines)); // Azure usage, fallback margin 0 %

        // Monthly invoice sections: licenses vs Azure consumption, and the period taken from the charges.
        var statementA = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);
        var statementB = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{b.StatementId}", Json);
        Assert.Equal(new StatementTotalsDto(57.60m, 0m, 0m), statementA!.Totals);
        Assert.Equal(new StatementTotalsDto(0m, 100m, 0m), statementB!.Totals);
        Assert.All(statementB.Lines, l => Assert.Equal(StatementLineCategory.AzureConsumption, l.Category));
        Assert.Equal((new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 9, 30, 0, 0, 0, TimeSpan.Zero)),
            (statementA.PeriodStart, statementA.PeriodEnd));

        var adjusted = await (await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/adjustments", new AdjustmentRequest("Descuento comercial", -7.6m), Json))
            .Content.ReadFromJsonAsync<StatementDto>(Json);
        Assert.Equal(50.00m, adjusted!.Revenue);
        var rebuilt = await (await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null)).Content.ReadFromJsonAsync<StatementGenerationResult>(Json);
        var afterRebuild = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);
        Assert.Equal(2, rebuilt!.Rebuilt);
        Assert.Equal(50.00m, afterRebuild!.Revenue); // adjustment survived

        var approved = await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/approve", new StatementActionRequest(afterRebuild.ConcurrencyStamp), Json);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var third = await (await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null)).Content.ReadFromJsonAsync<StatementGenerationResult>(Json);
        Assert.Equal(1, third!.SkippedNotDraft);
        Assert.Equal(HttpStatusCode.Conflict, (await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/ingest", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/adjustments", new AdjustmentRequest("Tarde", 1m), Json)).StatusCode);
    }

    [Fact]
    public async Task Customers_SeeOnlyTheirApprovedStatements_WithoutCost()
    {
        var invoiceId = await SeedAndIngestAsync();
        var finance = _factory.CreateClientAs(_finance);
        await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null);
        var rows = await finance.GetFromJsonAsync<List<ProfitabilityRow>>($"/api/v1/billing/invoices/{invoiceId}/profitability", Json);
        var a = rows!.Single(r => r.OrganizationName == "Cliente A");
        var b = rows.Single(r => r.OrganizationName == "Cliente B");
        var customer = _factory.CreateClientAs(_customerA);

        Assert.Equal(HttpStatusCode.NotFound, (await customer.GetAsync($"/api/v1/billing/statements/{a.StatementId}")).StatusCode); // still draft

        var draft = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);
        await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/approve", new StatementActionRequest(draft!.ConcurrencyStamp), Json);
        var raw = await customer.GetStringAsync($"/api/v1/organizations/{a.OrganizationId}/statements");
        var other = await customer.GetAsync($"/api/v1/billing/statements/{b.StatementId}");

        Assert.Contains("57.6", raw);
        Assert.DoesNotContain("\"cost\":4", raw);
        Assert.Contains("\"cost\":null", raw);
        Assert.DoesNotContain("pricingBasis\":\"catalog", raw);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/v1/billing/invoices/{invoiceId}/profitability")).StatusCode);
    }

    [Fact]
    public async Task Issue_IsRefusedWithoutFel_AndErpExportContainsOnlyApproved()
    {
        var invoiceId = await SeedAndIngestAsync();
        var finance = _factory.CreateClientAs(_finance);
        await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null);
        var rows = await finance.GetFromJsonAsync<List<ProfitabilityRow>>($"/api/v1/billing/invoices/{invoiceId}/profitability", Json);
        var a = rows!.Single(r => r.OrganizationName == "Cliente A");
        var statement = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);
        await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/approve", new StatementActionRequest(statement!.ConcurrencyStamp), Json);
        statement = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);

        var issue = await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/issue", new StatementActionRequest(statement!.ConcurrencyStamp), Json);
        var export = await finance.GetFromJsonAsync<List<ErpStatementExport>>($"/api/v1/billing/invoices/{invoiceId}/erp-export", Json);

        Assert.Equal(HttpStatusCode.Conflict, issue.StatusCode);
        Assert.Contains("FEL", (await issue.Content.ReadAsStringAsync()));
        var exported = Assert.Single(export!);
        Assert.Equal(("Cliente A", "Approved", 57.60m, 48m), (exported.OrganizationName, exported.Status, exported.RevenueTotal, exported.CostTotal));
        Assert.Null(exported.FiscalAuthorizationNumber);
    }

    [Fact]
    public async Task InvoiceRegistration_ValidatesAndRejectsDuplicates_AndRolesAreEnforced()
    {
        var finance = _factory.CreateClientAs(_finance);

        Assert.Equal(HttpStatusCode.BadRequest, (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("x y"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G000000001"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G000000001"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(TestUser.Operator()).PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G000000002"), Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/billing/invoices")).StatusCode);
    }

    [Fact]
    public async Task FailedExport_MarksInvoiceFailed()
    {
        _factory.PartnerCenter.ExportStatusAfterRunning = "failed";
        var finance = _factory.CreateClientAs(_finance);
        var invoice = (await (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G000000009"), Json)).Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;

        await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null);
        PartnerInvoiceDto? current = null;
        for (var i = 0; i < 300 && current?.IngestStatus is null or InvoiceIngestStatus.Ingesting; i++)
        {
            await Task.Delay(50);
            current = (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single(x => x.Id == invoice.Id);
        }

        Assert.Equal(InvoiceIngestStatus.Failed, current!.IngestStatus);
        Assert.Contains("failed", current.Error);
    }

    [Fact]
    public async Task Ingest_IsDisabledUntilGraphPermissionIsApproved()
    {
        using var disabled = _factory.WithWebHostBuilder(b => b.UseSetting("Billing:Enabled", "false"));
        var client = disabled.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, Guid.NewGuid().ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, "FinanceAnalyst");
        var invoice = (await (await client.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G000000010"), Json)).Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null)).StatusCode);
    }

    private async Task<InvoiceIngestStatus> ReingestAsync(Guid invoiceId)
    {
        var finance = _factory.CreateClientAs(_finance);
        Assert.Equal(HttpStatusCode.Accepted, (await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/ingest", null)).StatusCode);
        for (var i = 0; i < 300; i++)
        {
            var current = (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single(x => x.Id == invoiceId);
            if (current.IngestStatus is InvoiceIngestStatus.Ingested or InvoiceIngestStatus.Failed)
            {
                return current.IngestStatus;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Ingestion did not finish.");
    }

    [Fact]
    public async Task H04_H05_ReingestionMakesOldDraftsUnapprovable_AndEmptiesCustomersThatDisappeared()
    {
        var invoiceId = await SeedAndIngestAsync();
        var finance = _factory.CreateClientAs(_finance);
        await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null);
        var rows = await finance.GetFromJsonAsync<List<ProfitabilityRow>>($"/api/v1/billing/invoices/{invoiceId}/profitability", Json);
        var a = rows!.Single(r => r.OrganizationName == "Cliente A");
        var b = rows.Single(r => r.OrganizationName == "Cliente B");

        // Microsoft corrects the invoice: Cliente B's charges disappear.
        _factory.PartnerCenter.ReconciliationRecords.RemoveAll(r => r.ToString()!.Contains("Cliente B"));
        Assert.Equal(InvoiceIngestStatus.Ingested, await ReingestAsync(invoiceId));

        var staleA = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);
        var approveStale = await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/approve", new StatementActionRequest(staleA!.ConcurrencyStamp), Json);
        await finance.PostAsync($"/api/v1/billing/invoices/{invoiceId}/statements", null);
        var freshA = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{a.StatementId}", Json);
        var freshB = await finance.GetFromJsonAsync<StatementDto>($"/api/v1/billing/statements/{b.StatementId}", Json);
        var approveA = await finance.PostAsJsonAsync($"/api/v1/billing/statements/{a.StatementId}/approve", new StatementActionRequest(freshA!.ConcurrencyStamp), Json);
        var approveB = await finance.PostAsJsonAsync($"/api/v1/billing/statements/{b.StatementId}/approve", new StatementActionRequest(freshB!.ConcurrencyStamp), Json);

        Assert.Equal(HttpStatusCode.Conflict, approveStale.StatusCode);
        Assert.Equal(HttpStatusCode.OK, approveA.StatusCode);
        Assert.Equal((0m, 0), (freshB.Revenue, freshB.Lines.Count));
        Assert.Equal(HttpStatusCode.Conflict, approveB.StatusCode);
    }

    [Fact]
    public async Task H10_NonUsdReconciliation_FailsIngestion()
    {
        await _factory.SeedOrganizationAsync("Cliente A", (_customerA.ObjectId, OrganizationRole.CustomerAdmin));
        _factory.PartnerCenter.ReconciliationRecords.Add(Record(_tenantA, "Cliente A", "CFQ7TTC0LH18", "0001", 6m, 60m, currency: "EUR"));
        var finance = _factory.CreateClientAs(_finance);
        var invoice = (await (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G016907411"), Json)).Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;

        Assert.Equal(InvoiceIngestStatus.Failed, await ReingestAsync(invoice.Id));
        var current = (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single(x => x.Id == invoice.Id);
        Assert.Contains("USD", current.Error);
    }
}

public sealed class BillingStatementAllowlistTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly Guid _testTenant = Guid.NewGuid();
    private readonly Guid _otherTenant = Guid.NewGuid();
    private readonly ApiFactory _factory;

    public BillingStatementAllowlistTests() =>
        _factory = new ApiFactory { Settings = new() { ["Billing:StatementTenantIds:0"] = _testTenant.ToString() } };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Statements_AreGeneratedOnlyForAllowlistedCustomers_WhileReconciliationCoversAll()
    {
        var test = await _factory.SeedOrganizationAsync("Cliente de prueba");
        var other = await _factory.SeedOrganizationAsync("Otro cliente");
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(test.Id))!.PartnerCenterTenantId = _testTenant;
            (await db.Organizations.FindAsync(other.Id))!.PartnerCenterTenantId = _otherTenant;
            return await db.SaveChangesAsync();
        });
        object Rec(Guid t, decimal subtotal) => new
        {
            CustomerId = t.ToString(),
            CustomerName = "x",
            InvoiceNumber = "G000ALLOW1",
            ProductId = "P",
            SkuId = "0001",
            ChargeType = "new",
            UnitPrice = 1m,
            EffectiveUnitPrice = 1m,
            BillableQuantity = 1m,
            Subtotal = subtotal,
            TaxTotal = 0m,
            Total = subtotal,
            Currency = "USD",
        };
        _factory.PartnerCenter.ReconciliationRecords.AddRange([Rec(_testTenant, 10m), Rec(_otherTenant, 90m)]);
        var finance = _factory.CreateClientAs(TestUser.Finance());
        var invoice = (await (await finance.PostAsJsonAsync("/api/v1/billing/invoices", new RegisterInvoiceRequest("G000ALLOW1"), Json)).Content.ReadFromJsonAsync<PartnerInvoiceDto>(Json))!;
        await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/ingest", null);
        for (var i = 0; i < 300 && (await finance.GetFromJsonAsync<List<PartnerInvoiceDto>>("/api/v1/billing/invoices", Json))!.Single().IngestStatus != InvoiceIngestStatus.Ingested; i++)
        {
            await Task.Delay(50);
        }

        var result = await (await finance.PostAsync($"/api/v1/billing/invoices/{invoice.Id}/statements", null)).Content.ReadFromJsonAsync<StatementGenerationResult>(Json);
        var rows = await finance.GetFromJsonAsync<List<ProfitabilityRow>>($"/api/v1/billing/invoices/{invoice.Id}/profitability", Json);
        var summary = await finance.GetFromJsonAsync<ReconciliationSummaryDto>($"/api/v1/billing/invoices/{invoice.Id}/reconciliation", Json);

        Assert.Equal(1, result!.Created);
        Assert.Equal(["Cliente de prueba"], rows!.Select(r => r.OrganizationName));
        Assert.Equal(100m, summary!.Total);       // ingestion covers every customer (read-only)
        Assert.Equal(90m, summary.Variance);      // the other customer's cost is reported, not billed
    }
}
