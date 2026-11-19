using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Billing;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace CspCommerce.Api.Tests;

/// <summary>MANAGED-01: pure rules of the percentage managed-services plans.</summary>
public class ManagedServicePlanRulesTests
{
    [Theory]
    [InlineData(10, 100, 10.00)]
    [InlineData(15, 123.45, 18.52)] // 18.5175 → half away from zero
    [InlineData(25, 0.02, 0.01)] // 0.005 → 0.01
    [InlineData(25, 0, 0)]
    [InlineData(10, -50, 0)] // only credits: no charge, never a negative fee
    public void Fee_IsPercentOfBase_RoundedToCents(decimal percent, decimal baseAmount, decimal expected) =>
        Assert.Equal(expected, ManagedServicePlans.Fee(percent, baseAmount));

    [Fact]
    public void Base_Microsoft365IsLicenses_AzureIsAzure()
    {
        Assert.Equal(StatementLineCategory.License, ManagedServicePlans.BaseCategory(ManagedServiceLine.Microsoft365));
        Assert.Equal(StatementLineCategory.AzureConsumption, ManagedServicePlans.BaseCategory(ManagedServiceLine.Azure));
    }

    [Fact]
    public void Templates_AreBusinessEnterpriseVip_AtTenFifteenTwentyFive_ForEachLine()
    {
        foreach (var line in Enum.GetValues<ManagedServiceLine>())
        {
            var plans = ManagedServicePlans.Templates.Where(t => t.ServiceLine == line).Select(t => (t.Name, t.Percent)).ToList();
            Assert.Equal([("Business", 10m), ("Enterprise", 15m), ("VIP", 25m)], plans);
        }
        Assert.Equal(6, ManagedServicePlans.Templates.Select(t => t.Sku).Distinct().Count());
    }

    [Fact]
    public void LegacyRenames_GoByStableSku_OldEnterpriseFirst_AndNeverHitAnOldSku()
    {
        var renames = ManagedServicePlans.LegacyRenames;
        Assert.Equal(("MS-ENTERPRISE", "MS-M365-VIP"), renames[0]);
        Assert.Equal(("MS-PROFESSIONAL", "MS-M365-ENTERPRISE"), renames[1]);
        Assert.Equal(("MS-ESSENTIAL", "MS-M365-BUSINESS"), renames[2]);
        // Applied in order, no rename may land on a SKU that a later (or earlier) rename still reads.
        var olds = renames.Select(r => r.OldSku).ToHashSet();
        Assert.DoesNotContain(renames, r => olds.Contains(r.NewSku));
        Assert.All(renames, r => Assert.Contains(ManagedServicePlans.Templates, t => t.Sku == r.NewSku && t.ServiceLine == ManagedServiceLine.Microsoft365));
    }

    [Fact]
    public void StatementLines_ApplyEachPlanToItsOwnBase_BeforeAdjustments()
    {
        var start = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        StatementLine Charge(StatementLineCategory c, decimal revenue, StatementLineKind kind = StatementLineKind.Charge) =>
            new() { Kind = kind, Category = c, Description = "x", RevenueUsd = revenue, PricingBasis = "catalog", ChargeStartDate = start, ChargeEndDate = start.AddMonths(1) };
        var charges = new List<StatementLine>
        {
            Charge(StatementLineCategory.License, 100m),
            Charge(StatementLineCategory.License, 23.45m),
            Charge(StatementLineCategory.AzureConsumption, 200m),
            Charge(StatementLineCategory.Adjustment, 50m, StatementLineKind.Adjustment),
        };
        var plans = new List<ActiveManagedPlan>
        {
            new(Guid.NewGuid(), Guid.NewGuid(), "Enterprise", ManagedServiceLine.Microsoft365, 15m, ManagedServiceLine.Microsoft365, start),
            new(Guid.NewGuid(), Guid.NewGuid(), "VIP", ManagedServiceLine.Azure, 25m, ManagedServiceLine.Azure, start),
        };

        var lines = ManagedServicePlans.BuildStatementLines(plans, charges, "USD");
        var withoutAzure = ManagedServicePlans.BuildStatementLines(plans, charges.Where(c => c.Category != StatementLineCategory.AzureConsumption).ToList(), "USD");

        Assert.Equal([18.52m, 50.00m], lines.Select(l => l.RevenueUsd));
        Assert.All(lines, l => Assert.Equal(StatementLineCategory.ManagedService, l.Category));
        Assert.All(lines, l => Assert.Equal(0m, l.CostUsd));
        Assert.Contains("15% de 123.45 USD de Microsoft 365", lines[0].Description);
        Assert.Contains("Plan VIP", lines[1].Description);
        // A base of zero adds no line.
        Assert.Equal("Enterprise", Assert.Single(withoutAzure).Description.Split("Plan ")[1].Split(' ')[0]);
    }

    [Fact]
    public void PercentPlan_HasNoUnitPrice_AndSnapshotsItsRateOnTheOrderLine()
    {
        var item = new CatalogItem
        {
            Sku = "MS-AZURE-VIP",
            Name = "VIP",
            Kind = CatalogItemKind.ManagedService,
            CostUsd = 5m,
            DefaultMarginPercent = 50m,
            PricingModel = CatalogPricingModel.PercentOfStatement,
            ServiceLine = ManagedServiceLine.Azure,
            PercentOfStatement = 25m,
        };
        var line = new OrderLine();
        line.SnapshotItem(item);

        Assert.Equal(0m, Pricing.UnitPriceUsd(item, null));
        Assert.Equal(25m, line.PercentOfStatement);
        Assert.Equal(ManagedServiceLine.Azure, line.PercentBase);
        Assert.Equal(ManagedServiceLine.Azure, line.ServiceLine);
    }
}

/// <summary>MANAGED-01 end to end: catalog, one plan per service line, and the monthly statement.</summary>
public sealed class ManagedServicePlansApiTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _admin = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();

    public void Dispose() => _factory.Dispose();

    private async Task<(Organization Org, Dictionary<string, Guid> Plans)> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));
        var plans = await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Servicios administrados", Slug = "servicios-administrados" };
            db.ProductCategories.Add(category);
            var items = ManagedServicePlans.Templates.Select(t => new CatalogItem
            {
                Sku = t.Sku,
                Name = t.Name,
                Category = category,
                Kind = CatalogItemKind.ManagedService,
                BillingCycle = "monthly",
                MinQuantity = 1,
                MaxQuantity = 1,
                IsPublished = true,
                PricingModel = CatalogPricingModel.PercentOfStatement,
                ServiceLine = t.ServiceLine,
                PercentOfStatement = t.Percent,
                Highlights = [.. t.Highlights],
            }).ToList();
            db.CatalogItems.AddRange(items);
            await db.SaveChangesAsync();
            return items.ToDictionary(i => i.Sku, i => i.Id);
        });
        return (org, plans);
    }

    private async Task<OrderDto> NewOrderAsync(Guid orgId)
    {
        var created = await _factory.CreateClientAs(_admin).PostAsync($"/api/v1/organizations/{orgId}/orders", null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (await created.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private Task<HttpResponseMessage> AddAsync(Guid orgId, Guid orderId, Guid itemId) =>
        _factory.CreateClientAs(_admin).PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{orderId}/lines", new AddOrderLineRequest(itemId, 1, null, null), Json);

    /// <summary>
    /// A plan bought and delivered live (what the provisioning of a partner service leaves behind: since MANAGED-02, an
    /// active enrollment with the order line's rate; a dry run leaves none).
    /// </summary>
    private Task<Guid> DeliverAsync(Guid orgId, Guid itemId, DateTimeOffset at, ProvisioningMode mode = ProvisioningMode.Live) =>
        _factory.WithDbAsync(async db =>
        {
            var item = await db.CatalogItems.SingleAsync(i => i.Id == itemId);
            var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = itemId, Quantity = 1 };
            line.SnapshotItem(item);
            var order = new Order { OrganizationId = orgId, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.Provisioned, Lines = [line] };
            db.Orders.Add(order);
            if (mode == ProvisioningMode.Live)
            {
                db.ManagedPlanEnrollments.Add(new ManagedPlanEnrollment
                {
                    OrganizationId = orgId,
                    ServiceLine = line.ServiceLine!.Value,
                    CatalogItemId = itemId,
                    PlanName = line.ItemName!,
                    Sku = line.Sku,
                    PercentOfStatement = line.PercentOfStatement!.Value,
                    PercentBase = line.PercentBase!.Value,
                    Status = ManagedPlanEnrollmentStatus.Active,
                    StartsAt = at,
                    SourceOrderLineId = line.Id,
                    SourceOrderId = order.Id,
                });
            }
            db.ProvisioningOperations.Add(new ProvisioningOperation
            {
                OrderId = order.Id,
                OrderLineId = line.Id,
                OrganizationId = orgId,
                Kind = OrderLineKind.NewSubscription,
                Mode = mode,
                Status = mode == ProvisioningMode.Live ? ProvisioningStatus.Succeeded : ProvisioningStatus.DryRunCompleted,
                CompletedAt = at,
            });
            await db.SaveChangesAsync();
            return line.Id;
        });

    [Fact]
    public async Task Catalog_ShowsPercentAndServiceLine_WithoutFixedPrice_AndValidatesPercentPlans()
    {
        var (org, plans) = await SeedAsync();
        var op = _factory.CreateClientAs(_operator);
        var categoryId = await _factory.WithDbAsync(db => db.ProductCategories.Select(c => c.Id).SingleAsync());
        UpsertCatalogItemRequest Plan(string sku, ManagedServiceLine? line, decimal? percent, int max = 1, decimal? fixedPrice = null,
            CatalogItemKind kind = CatalogItemKind.ManagedService) =>
            new(sku, "Plan", null, categoryId, kind, null, "monthly", 0m, 0m, 1, max, false, null, null, null, null, FixedListPriceUsd: fixedPrice,
                PricingModel: CatalogPricingModel.PercentOfStatement, ServiceLine: line, PercentOfStatement: percent);

        var catalog = await _factory.CreateClientAs(_admin).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={org.Id}", Json);
        var noLine = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Plan("P-1", null, 10m), Json);
        var badPercent = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Plan("P-2", ManagedServiceLine.Azure, 0m), Json);
        var withPrice = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Plan("P-3", ManagedServiceLine.Azure, 10m, fixedPrice: 49m), Json);
        var manyUnits = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Plan("P-4", ManagedServiceLine.Azure, 10m, max: 300), Json);
        var license = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Plan("P-5", null, 10m, kind: CatalogItemKind.Microsoft365License), Json);
        var ok = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Plan("P-6", ManagedServiceLine.Azure, 12.5m), Json);
        var customerPrice = await op.PutAsJsonAsync($"/api/v1/organizations/{org.Id}/prices/{plans["MS-AZURE-VIP"]}", new SetCustomerPriceRequest(10m, null), Json);

        var vip = catalog!.Items.Single(i => i.Sku == "MS-AZURE-VIP");
        Assert.Null(vip.Price);
        Assert.Equal(CatalogPricingModel.PercentOfStatement, vip.PricingModel);
        Assert.Equal(25m, vip.PercentOfStatement);
        Assert.Equal(ManagedServiceLine.Azure, vip.ServiceLine);
        Assert.Equal(ManagedServiceLine.Azure, vip.PercentBase);
        Assert.Equal(6, catalog.Items.Count(i => i.PricingModel == CatalogPricingModel.PercentOfStatement));
        Assert.All([noLine, badPercent, withPrice, manyUnits, license, customerPrice], r => Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode));
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(12.5m, (await ok.Content.ReadFromJsonAsync<CatalogItemAdminDto>(Json))!.PercentOfStatement);
    }

    [Fact]
    public async Task Cart_AllowsOnePlanPerServiceLine_AndBothLinesTogether()
    {
        var (org, plans) = await SeedAsync();
        var order = await NewOrderAsync(org.Id);

        var m365 = await AddAsync(org.Id, order.Id, plans["MS-M365-BUSINESS"]);
        var secondM365 = await AddAsync(org.Id, order.Id, plans["MS-M365-ENTERPRISE"]);
        var azure = await AddAsync(org.Id, order.Id, plans["MS-AZURE-VIP"]);
        var dto = (await azure.Content.ReadFromJsonAsync<OrderDto>(Json))!;

        Assert.Equal(HttpStatusCode.OK, m365.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, secondM365.StatusCode);
        Assert.Equal(ManagedServicePlans.LineTakenMicrosoft365Code, (await secondM365.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions["code"]!.ToString());
        Assert.Equal(HttpStatusCode.OK, azure.StatusCode);
        Assert.Equal(2, dto.Lines.Count);
        Assert.Contains(dto.Lines, l => l.PercentOfStatement == 10m && l.PercentBase == ManagedServiceLine.Microsoft365 && l.LineTotalUsd == 0m);
        Assert.Contains(dto.Lines, l => l.PercentOfStatement == 25m && l.ServiceLine == ManagedServiceLine.Azure);
        // The amount is only known in the statement: percentage plans are not in the cycle totals.
        Assert.Empty(dto.TotalsByCycle);
    }

    [Fact]
    public async Task ActivePlan_BlocksAnotherPlanOfTheSameLine_ButNotTheOtherLine()
    {
        var (org, plans) = await SeedAsync();
        await DeliverAsync(org.Id, plans["MS-M365-ENTERPRISE"], DateTimeOffset.UtcNow.AddDays(-3));
        var order = await NewOrderAsync(org.Id);

        var sameLine = await AddAsync(org.Id, order.Id, plans["MS-M365-VIP"]);
        var otherLine = await AddAsync(org.Id, order.Id, plans["MS-AZURE-BUSINESS"]);
        var problem = (await sameLine.Content.ReadFromJsonAsync<ProblemDetails>(Json))!;

        Assert.Equal(HttpStatusCode.Conflict, sameLine.StatusCode);
        Assert.Contains("Enterprise", problem.Title);
        Assert.Equal(HttpStatusCode.OK, otherLine.StatusCode);
    }

    [Fact]
    public async Task SubmittedOrder_BlocksTheSameLineInAnotherCart_AtAddAndAtSubmit()
    {
        var (org, plans) = await SeedAsync();
        var client = _factory.CreateClientAs(_admin);
        var first = await NewOrderAsync(org.Id);
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(org.Id, first.Id, plans["MS-AZURE-BUSINESS"])).StatusCode);
        // A second draft of the same customer adds a plan of the same line before the first is submitted.
        var secondUser = TestUser.Customer();
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = org.Id, UserObjectId = secondUser.ObjectId, Role = OrganizationRole.CustomerAdmin });
            return await db.SaveChangesAsync();
        });
        var other = _factory.CreateClientAs(secondUser);
        var second = (await (await other.PostAsync($"/api/v1/organizations/{org.Id}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{second.Id}/lines",
            new AddOrderLineRequest(plans["MS-AZURE-VIP"], 1, null, null), Json)).StatusCode);

        first = (await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{first.Id}", Json))!;
        var submitFirst = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{first.Id}/submit", new OrderActionRequest(first.ConcurrencyStamp, null), Json);
        second = (await other.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{second.Id}", Json))!;
        var submitSecond = await other.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{second.Id}/submit", new OrderActionRequest(second.ConcurrencyStamp, null), Json);
        var third = (await (await other.PostAsync($"/api/v1/organizations/{org.Id}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;

        Assert.Equal(HttpStatusCode.OK, submitFirst.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, submitSecond.StatusCode);
        Assert.Equal(ManagedServicePlans.LineTakenAzureCode, (await submitSecond.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions["code"]!.ToString());
        Assert.Equal(OrderStatus.Draft, (await other.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{second.Id}", Json))!.Status);
        Assert.NotNull(third);
    }

    [Fact]
    public async Task Statement_AddsEachActivePlan_AsPercentOfItsLine_ForCustomerWithBothPlans()
    {
        var (org, plans) = await SeedAsync();
        var tenant = Guid.NewGuid();
        var periodEnd = new DateTimeOffset(2026, 10, 31, 23, 59, 59, TimeSpan.Zero);
        await DeliverAsync(org.Id, plans["MS-M365-ENTERPRISE"], periodEnd.AddDays(-20));
        await DeliverAsync(org.Id, plans["MS-AZURE-VIP"], periodEnd.AddDays(-5));
        var invoiceId = await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(org.Id))!.PartnerCenterTenantId = tenant;
            var invoice = new PartnerInvoice
            {
                InvoiceNumber = "G000000001",
                IngestStatus = InvoiceIngestStatus.Ingested,
                Currency = "USD",
                BillingPeriodEnd = periodEnd,
                IngestedAt = periodEnd.AddDays(9),
            };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();
            ReconciliationLine Line(string product, string name, decimal subtotal) => new()
            {
                PartnerInvoiceId = invoice.Id,
                CustomerTenantId = tenant,
                OrganizationId = org.Id,
                ProductId = product,
                SkuId = "0001",
                ProductName = name,
                ChargeType = "new",
                Subtotal = subtotal,
                Total = subtotal,
                TaxTotal = subtotal / 10,
                Currency = "USD",
                ChargeStartDate = periodEnd.AddMonths(-1),
                ChargeEndDate = periodEnd,
            };
            // No catalog mapping and 0 % fallback margin: revenue equals Microsoft's subtotal (before taxes).
            db.ReconciliationLines.AddRange(
                Line("CFQ7TTC0LH18", "Microsoft 365 Business Basic", 100m),
                Line("CFQ7TTC0LDPB", "Microsoft 365 Business Standard", 23.45m),
                Line("DZH318Z0BPS6", "Azure plan", 200m));
            await db.SaveChangesAsync();
            return invoice.Id;
        });

        var statement = await GenerateAsync(invoiceId, org.Id);
        var managed = statement.Lines.Where(l => l.Category == StatementLineCategory.ManagedService).OrderBy(l => l.RevenueUsd).ToList();

        Assert.Equal([18.52m, 50.00m], managed.Select(l => l.RevenueUsd));
        Assert.All(managed, l => Assert.Equal(ManagedServicePlans.BasisManagedPercent, l.PricingBasis));
        Assert.Equal(323.45m + 68.52m, statement.RevenueUsd);

        // Regenerating the draft recalculates (never duplicates) the lines; a manual adjustment is not part of any base.
        await _factory.WithDbAsync(async db =>
        {
            db.StatementLines.Add(new StatementLine
            {
                StatementId = statement.Id,
                Kind = StatementLineKind.Adjustment,
                Category = StatementLineCategory.Adjustment,
                Description = "Crédito",
                RevenueUsd = -40m,
                PricingBasis = Rebilling.BasisManual,
            });
            return await db.SaveChangesAsync();
        });
        var again = await GenerateAsync(invoiceId, org.Id);
        Assert.Equal(2, again.Lines.Count(l => l.Category == StatementLineCategory.ManagedService));
        Assert.Equal(68.52m, again.Lines.Where(l => l.Category == StatementLineCategory.ManagedService).Sum(l => l.RevenueUsd));
    }

    [Fact]
    public async Task Statement_IgnoresPlansDeliveredAfterThePeriod_OrOnlySimulated_AndZeroBases()
    {
        var (org, plans) = await SeedAsync();
        var tenant = Guid.NewGuid();
        var periodEnd = new DateTimeOffset(2026, 10, 31, 23, 59, 59, TimeSpan.Zero);
        await DeliverAsync(org.Id, plans["MS-M365-VIP"], periodEnd.AddDays(3));
        await DeliverAsync(org.Id, plans["MS-AZURE-BUSINESS"], periodEnd.AddDays(-3), ProvisioningMode.DryRun);
        var invoiceId = await _factory.WithDbAsync(async db =>
        {
            var invoice = new PartnerInvoice { InvoiceNumber = "G000000002", IngestStatus = InvoiceIngestStatus.Ingested, Currency = "USD", BillingPeriodEnd = periodEnd };
            db.PartnerInvoices.Add(invoice);
            await db.SaveChangesAsync();
            db.ReconciliationLines.Add(new ReconciliationLine
            {
                PartnerInvoiceId = invoice.Id,
                CustomerTenantId = tenant,
                OrganizationId = org.Id,
                ProductId = "DZH318Z0BPS6",
                ProductName = "Azure plan",
                Subtotal = 80m,
                Total = 80m,
                Currency = "USD",
                ChargeEndDate = periodEnd,
            });
            await db.SaveChangesAsync();
            return invoice.Id;
        });

        var statement = await GenerateAsync(invoiceId, org.Id);

        Assert.DoesNotContain(statement.Lines, l => l.Category == StatementLineCategory.ManagedService);
        Assert.Equal(80m, statement.RevenueUsd);
    }

    [Fact]
    public async Task LineConflict_SaysWhetherThePlanIsHeld_InThisOrder_OrInAnotherOrder()
    {
        var (org, plans) = await SeedAsync();
        var first = await NewOrderAsync(org.Id);
        Assert.Equal(HttpStatusCode.OK, (await AddAsync(org.Id, first.Id, plans["MS-AZURE-BUSINESS"])).StatusCode);
        var sameOrder = await AddAsync(org.Id, first.Id, plans["MS-AZURE-VIP"]);
        var other = await _factory.WithDbAsync(async db =>
        {
            var o = await db.Orders.SingleAsync(x => x.Id == first.Id);
            o.Status = OrderStatus.PendingPartnerReview;
            await db.SaveChangesAsync();
            return o.Number;
        });
        var second = await NewOrderAsync(org.Id);
        var otherOrder = await AddAsync(org.Id, second.Id, plans["MS-AZURE-VIP"]);

        Assert.Equal(HttpStatusCode.Conflict, sameOrder.StatusCode);
        Assert.StartsWith("This order already includes a Microsoft Azure managed-services plan.",
            (await sameOrder.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Title);
        Assert.Equal(HttpStatusCode.Conflict, otherOrder.StatusCode);
        Assert.StartsWith($"Order {other} already requests a Microsoft Azure managed-services plan.",
            (await otherOrder.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Title);
    }

    [Fact]
    public async Task LineConflict_IgnoresOtherOrganizations_AndCountsABackfilledPlanWithoutOrderLine()
    {
        var (org, plans) = await SeedAsync();
        var otherOrg = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid());
        await _factory.WithDbAsync(async db =>
        {
            var item = await db.CatalogItems.SingleAsync(i => i.Id == plans["MS-M365-VIP"]);
            var line = new OrderLine { Kind = OrderLineKind.NewSubscription, CatalogItemId = item.Id, Quantity = 1 };
            line.SnapshotItem(item);
            db.Orders.Add(new Order { OrganizationId = otherOrg.Id, Number = $"ORD-{Guid.NewGuid():N}"[..20], Status = OrderStatus.PendingPartnerReview, Lines = [line] });
            return await db.SaveChangesAsync();
        });
        var order = await NewOrderAsync(org.Id);
        var notTaken = await AddAsync(org.Id, order.Id, plans["MS-M365-BUSINESS"]);

        var backfilledOrg = await _factory.SeedOrganizationAsync("Northwind " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));
        await _factory.WithDbAsync(async db =>
        {
            db.ManagedPlanEnrollments.Add(new ManagedPlanEnrollment
            {
                OrganizationId = backfilledOrg.Id,
                ServiceLine = ManagedServiceLine.Azure,
                CatalogItemId = plans["MS-AZURE-ENTERPRISE"],
                PlanName = "Enterprise",
                Sku = "MS-AZURE-ENTERPRISE",
                PercentOfStatement = 15m,
                PercentBase = ManagedServiceLine.Azure,
                Status = ManagedPlanEnrollmentStatus.PendingConfirmation,
                Origin = ManagedPlanEnrollmentOrigin.Backfill,
                StartsAt = DateTimeOffset.UtcNow.AddMonths(-2),
                SourceOrderLineId = null,
            });
            return await db.SaveChangesAsync();
        });
        var backfilledOrder = await NewOrderAsync(backfilledOrg.Id);
        var taken = await AddAsync(backfilledOrg.Id, backfilledOrder.Id, plans["MS-AZURE-BUSINESS"]);

        Assert.Equal(HttpStatusCode.OK, notTaken.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        var title = (await taken.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Title!;
        Assert.Contains("'Enterprise'", title);
        Assert.EndsWith("to change plan, ask your provider to end the current one first.", title);
    }

    [Fact]
    public async Task NextPeriod_NewPlanStartsAfterTheLatestRunningEnd()
    {
        var (org, plans) = await SeedAsync();
        var now = new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
        var start = await _factory.WithDbAsync(async db =>
        {
            foreach (var (sku, ends) in new[] { ("MS-M365-BUSINESS", new DateTimeOffset(2026, 11, 30, 23, 59, 59, TimeSpan.Zero)),
                                                ("MS-M365-ENTERPRISE", new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero)) })
            {
                db.ManagedPlanEnrollments.Add(new ManagedPlanEnrollment
                {
                    OrganizationId = org.Id,
                    ServiceLine = ManagedServiceLine.Microsoft365,
                    CatalogItemId = plans[sku],
                    PlanName = sku,
                    Sku = sku,
                    PercentOfStatement = 10m,
                    PercentBase = ManagedServiceLine.Microsoft365,
                    Status = ManagedPlanEnrollmentStatus.Active,
                    Origin = ManagedPlanEnrollmentOrigin.Purchase,
                    StartsAt = now.AddMonths(-6),
                    EndsAt = ends,
                });
            }
            await db.SaveChangesAsync();
            return await ManagedPlanEnrollments.StartForNewPlanAsync(db, org.Id, ManagedServiceLine.Microsoft365, Guid.NewGuid(),
                new ManagedServicesOptions { NewPlanStart = ManagedNewPlanStart.NextPeriod }, now, CancellationToken.None);
        });

        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), start);
    }

    private async Task<CustomerStatement> GenerateAsync(Guid invoiceId, Guid orgId)
    {
        using var scope = _factory.Services.CreateScope();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        await _factory.WithDbAsync(async db => (await billing.GenerateDraftStatementsAsync(db, invoiceId, CancellationToken.None)).Created);
        return await _factory.WithDbAsync(db => db.CustomerStatements.Include(s => s.Lines).SingleAsync(s => s.OrganizationId == orgId && s.PartnerInvoiceId == invoiceId));
    }
}

/// <summary>
/// MANAGED-01 migration on PostgreSQL (the only provider that runs migrations): the first template's plans are renamed by
/// SKU keeping their rows, orders keep their snapshot, and the Azure plans are created. Skipped on SQLite.
/// </summary>
public sealed class ManagedPlansMigrationTests
{
    private const string Before = "20261112020431_SupportChat01";

    [Fact]
    public async Task Migration_RenamesByStableKey_KeepsIdsAndSnapshots_AndCreatesAzurePlans()
    {
        var server = Environment.GetEnvironmentVariable("CSPCH_TEST_POSTGRES");
        if (server is null)
        {
            return;
        }
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = $"cspch_mig_{Guid.NewGuid():N}" }.ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(Before);

            Guid category = Guid.NewGuid(), org = Guid.NewGuid(), order = Guid.NewGuid(), orderLine = Guid.NewGuid();
            Guid essential = Guid.NewGuid(), professional = Guid.NewGuid(), enterprise = Guid.NewGuid();
            const string essentialHighlights = """["Mesa de ayuda 8x5 (N1/N2)","Monitoreo de equipos","Gesti\u00F3n automatizada de parches","Respaldo b\u00E1sico","Reporte mensual"]""";
            const string editedHighlights = """["Texto propio del partner"]""";
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO product_categories ("Id","Name","Slug","SortOrder","Group","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({category}, 'Servicios administrados', 'servicios-administrados', 0, 'Plan', gen_random_uuid(), now(), FALSE);
                """);
            foreach (var (id, sku, name, price, quoteOnly, highlights, bestFor) in new[]
                     {
                         (essential, "MS-ESSENTIAL", "Essential", (decimal?)49m, false, essentialHighlights, "1 a 50 empleados"),
                         (professional, "MS-PROFESSIONAL", "Professional", 79m, false, editedHighlights, "Mi texto"),
                         (enterprise, "MS-ENTERPRISE", "Enterprise", null, true, "[]", "Más de 250 empleados"),
                     })
            {
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO catalog_items ("Id","Sku","Name","CategoryId","Kind","TermDuration","BillingCycle","CostUsd","DefaultMarginPercent",
                      "MinQuantity","MaxQuantity","IsPublished","PublishToAllCustomers","Highlights","BestFor","IsFeatured","IsQuoteOnly",
                      "FixedListPriceUsd","ConcurrencyStamp","CreatedAt","IsDeleted")
                    VALUES ({id}, {sku}, {name}, {category}, 'ManagedService', 'P1M', 'monthly', 0, 0, 1, 10000, TRUE, TRUE, {highlights}, {bestFor},
                      FALSE, {quoteOnly}, {price}, gen_random_uuid(), now(), FALSE);
                    """);
            }
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO organizations ("Id","Name","CountryCode","Status","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({org}, 'Contoso', 'GT', 'Active', gen_random_uuid(), now(), FALSE);
                """);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO orders ("Id","OrganizationId","Number","Status","TotalUsd","SelfServiceApproved","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({order}, {org}, 'ORD-20261001-0001', 'Provisioned', 790, FALSE, gen_random_uuid(), now(), FALSE);
                """);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO order_lines ("Id","OrderId","Kind","CatalogItemId","Quantity","UnitPriceUsd","LineTotalUsd","ItemName","Sku","ConcurrencyStamp","CreatedAt","IsDeleted")
                VALUES ({orderLine}, {order}, 'NewSubscription', {professional}, 10, 79, 790, 'Professional', 'MS-PROFESSIONAL', gen_random_uuid(), now(), FALSE);
                """);

            await migrator.MigrateAsync();

            var items = await db.CatalogItems.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(i => i.Sku);
            var line = await db.OrderLines.IgnoreQueryFilters().AsNoTracking().SingleAsync(l => l.Id == orderLine);

            // Same rows, new names, no collision: the old Enterprise is VIP and the old Professional is Enterprise.
            Assert.Equal(enterprise, items["MS-M365-VIP"].Id);
            Assert.Equal("VIP", items["MS-M365-VIP"].Name);
            Assert.Equal(professional, items["MS-M365-ENTERPRISE"].Id);
            Assert.Equal("Enterprise", items["MS-M365-ENTERPRISE"].Name);
            Assert.Equal(essential, items["MS-M365-BUSINESS"].Id);
            Assert.Equal("Business", items["MS-M365-BUSINESS"].Name);
            Assert.DoesNotContain(items.Keys, k => k is "MS-ESSENTIAL" or "MS-PROFESSIONAL" or "MS-ENTERPRISE");
            foreach (var (sku, percent) in new[] { ("MS-M365-BUSINESS", 10m), ("MS-M365-ENTERPRISE", 15m), ("MS-M365-VIP", 25m) })
            {
                var item = items[sku];
                Assert.Equal(CatalogPricingModel.PercentOfStatement, item.PricingModel);
                Assert.Equal(ManagedServiceLine.Microsoft365, item.ServiceLine);
                Assert.Equal(percent, item.PercentOfStatement);
                Assert.Null(item.FixedListPriceUsd);
                Assert.False(item.IsQuoteOnly);
                Assert.Null(item.TermDuration);
                Assert.Equal((1, 1), (item.MinQuantity, item.MaxQuantity));
                Assert.True(item.IsPublished);
            }
            // Template text is replaced; text the partner wrote is kept.
            Assert.Contains("Altas, bajas y cambios de licencias", items["MS-M365-BUSINESS"].Highlights);
            Assert.Equal(["Texto propio del partner"], items["MS-M365-ENTERPRISE"].Highlights);
            Assert.Equal("Mi texto", items["MS-M365-ENTERPRISE"].BestFor);
            // The historical order still points at the same item and keeps its snapshot (name, SKU and price).
            Assert.Equal(professional, line.CatalogItemId);
            Assert.Equal(("Professional", "MS-PROFESSIONAL", 79m, (decimal?)null), (line.ItemName, line.Sku, line.UnitPriceUsd, line.PercentOfStatement));
            // The Azure plans exist, as drafts, in the same category.
            foreach (var (sku, name, percent) in new[] { ("MS-AZURE-BUSINESS", "Business", 10m), ("MS-AZURE-ENTERPRISE", "Enterprise", 15m), ("MS-AZURE-VIP", "VIP", 25m) })
            {
                var azure = items[sku];
                Assert.Equal((name, ManagedServiceLine.Azure, (decimal?)percent, category, false),
                    (azure.Name, azure.ServiceLine!.Value, azure.PercentOfStatement, azure.CategoryId, azure.IsPublished));
            }
            // Pre-existing items without a pricing model are per unit.
            Assert.All(items.Values.Where(i => i.ServiceLine is null), i => Assert.Equal(CatalogPricingModel.PerUnit, i.PricingModel));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
