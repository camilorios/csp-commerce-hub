using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

public sealed class MarketplaceApiTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    // These tests exercise the optional local-currency path (Colombia-style COP display).
    private readonly ApiFactory _factory = new() { LocalCurrency = "COP" };
    private readonly TestUser _admin = TestUser.Customer();
    private readonly TestUser _user = TestUser.Customer();
    private readonly TestUser _operator = TestUser.Operator();

    public void Dispose() => _factory.Dispose();

    private sealed record Seed(Organization Org, CatalogItem Item, CatalogItem Hidden, Organization OtherOrg, TestUser Outsider);

    private async Task<Seed> SeedAsync()
    {
        var outsider = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(),
            (_admin.ObjectId, OrganizationRole.CustomerAdmin), (_user.ObjectId, OrganizationRole.CustomerUser));
        var other = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid(), (outsider.ObjectId, OrganizationRole.CustomerAdmin));

        var (item, hidden) = await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Microsoft 365", Slug = "microsoft-365" };
            db.ProductCategories.Add(category);
            db.PartnerCenterProducts.Add(new PartnerCenterProduct { ProductId = "CFQ7TTC0LH18", Country = "CO", TargetView = "OnlineServices", Title = "Microsoft 365 Business Basic" });
            var item = new CatalogItem
            {
                Sku = "M365-BB-M",
                Name = "Microsoft 365 Business Basic (mensual)",
                Category = category,
                Kind = CatalogItemKind.Microsoft365License,
                TermDuration = "P1M",
                BillingCycle = "monthly",
                CostUsd = 6m,
                DefaultMarginPercent = 20m,
                IsPublished = true,
                MinQuantity = 1,
                MaxQuantity = 300,
                PartnerCenterProductId = "CFQ7TTC0LH18",
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "CFQ7TTC0J1FV",
            };
            var hidden = new CatalogItem { Sku = "HIDDEN", Name = "Unpublished item", Category = category, CostUsd = 1m, IsPublished = false };
            db.CatalogItems.AddRange(item, hidden);
            db.ExchangeRates.Add(new ExchangeRate { FromCurrency = "USD", ToCurrency = "COP", Rate = 4000m, EffectiveDate = Today.AddDays(-1), Source = "TRM test" });
            db.ExchangeRates.Add(new ExchangeRate { FromCurrency = "USD", ToCurrency = "COP", Rate = 9999m, EffectiveDate = Today.AddDays(5), Source = "future" });
            await db.SaveChangesAsync();
            return (item, hidden);
        });
        return new Seed(org, item, hidden, other, outsider);
    }

    private async Task<OrderDto> CreateOrderWithLineAsync(TestUser who, Guid orgId, Guid itemId, int quantity)
    {
        var client = _factory.CreateClientAs(who);
        var created = await client.PostAsync($"/api/v1/organizations/{orgId}/orders", null);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var order = (await created.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var added = await client.PostAsJsonAsync($"/api/v1/organizations/{orgId}/orders/{order.Id}/lines", new AddOrderLineRequest(itemId, quantity, null, null), Json);
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        return (await added.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    private Task<HttpResponseMessage> ActAsync(TestUser who, OrderDto order, string action, string? reason = null) =>
        _factory.CreateClientAs(who).PostAsJsonAsync(
            $"/api/v1/organizations/{order.OrganizationId}/orders/{order.Id}/{action}", new OrderActionRequest(order.ConcurrencyStamp, reason, action == "submit"), Json);

    private static async Task<OrderDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OrderDto>(Json))!;
    }

    [Fact]
    public async Task Catalog_ShowsCustomerPrices_WithoutInternalFields()
    {
        var seed = await SeedAsync();
        var client = _factory.CreateClientAs(_user);

        var response = await client.GetAsync($"/api/v1/marketplace/items?organizationId={seed.Org.Id}");
        var raw = await response.Content.ReadAsStringAsync();
        var page = System.Text.Json.JsonSerializer.Deserialize<PagedResult<CatalogItemDto>>(raw, Json)!;
        var other = await client.GetAsync($"/api/v1/marketplace/items?organizationId={seed.OtherOrg.Id}");

        Assert.Equal([seed.Item.Id], page.Items.Select(i => i.Id));
        Assert.Equal(7.20m, page.Items[0].Price!.UnitPriceUsd);
        // Current rate (yesterday), not the future-dated one.
        Assert.Equal(28800m, page.Items[0].Price!.UnitPriceLocal);
        Assert.DoesNotContain("costUsd", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("partnerCenter", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("margin", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task CustomerSpecificPrice_AppliesOnlyToThatOrganization()
    {
        var seed = await SeedAsync();
        var op = _factory.CreateClientAs(_operator);

        var set = await op.PutAsJsonAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}", new SetCustomerPriceRequest(null, 6.5m), Json);
        var mine = await _factory.CreateClientAs(_user).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={seed.Org.Id}", Json);
        var theirs = await _factory.CreateClientAs(seed.Outsider).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={seed.OtherOrg.Id}", Json);
        var both = await op.PutAsJsonAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}", new SetCustomerPriceRequest(10m, 6.5m), Json);
        var byCustomer = await _factory.CreateClientAs(_admin).PutAsJsonAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}", new SetCustomerPriceRequest(0m, null), Json);

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(6.50m, mine!.Items.Single().Price!.UnitPriceUsd);
        Assert.Equal(7.20m, theirs!.Items.Single().Price!.UnitPriceUsd);
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byCustomer.StatusCode);
    }

    [Fact]
    public async Task CatalogAdmin_ValidatesPartnerCenterMapping_AndRoles()
    {
        await SeedAsync();
        var categoryId = await _factory.WithDbAsync(db => db.ProductCategories.Select(c => c.Id).SingleAsync());
        UpsertCatalogItemRequest Req(string sku, string? pcProduct, bool publish) =>
            new(sku, "Synthetic item", null, categoryId, CatalogItemKind.Microsoft365License, "P1Y", "annual", 10m, 15m, 1, 100, publish, pcProduct, "0001", null, null);
        var op = _factory.CreateClientAs(_operator);

        var unmappedPublished = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Req("SYN-1", null, true), Json);
        var unknownProduct = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Req("SYN-2", "NOTSYNCED", false), Json);
        var ok = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Req("SYN-3", "CFQ7TTC0LH18", true), Json);
        var duplicate = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Req("SYN-3", "CFQ7TTC0LH18", true), Json);
        var byFinance = await _factory.CreateClientAs(TestUser.Finance()).PostAsJsonAsync("/api/v1/marketplace/admin/items", Req("SYN-4", null, false), Json);
        var adminListByCustomer = await _factory.CreateClientAs(_admin).GetAsync("/api/v1/marketplace/admin/items");

        Assert.Equal(HttpStatusCode.BadRequest, unmappedPublished.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknownProduct.StatusCode);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(11.50m, (await ok.Content.ReadFromJsonAsync<CatalogItemAdminDto>(Json))!.ListPrice.UnitPriceUsd);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byFinance.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, adminListByCustomer.StatusCode);
    }

    [Fact]
    public async Task FullApprovalWorkflow_FreezesPricesAndAudits()
    {
        var seed = await SeedAsync();
        var order = await CreateOrderWithLineAsync(_user, seed.Org.Id, seed.Item.Id, 10);
        Assert.Equal(72.00m, order.TotalUsd);

        order = await ReadAsync(await ActAsync(_user, order, "submit"));
        Assert.Equal(OrderStatus.PendingCustomerApproval, order.Status);
        Assert.Equal(288000m, order.TotalLocal);
        Assert.Equal(4000m, order.ExchangeRateUsed);

        // A later price change must not alter the submitted order.
        await _factory.CreateClientAs(_operator).PutAsJsonAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}", new SetCustomerPriceRequest(null, 1m), Json);

        var userApproves = await ActAsync(_user, order, "customer-approval");
        Assert.Equal(HttpStatusCode.Forbidden, userApproves.StatusCode);
        var editAfterSubmit = await _factory.CreateClientAs(_user).PostAsJsonAsync(
            $"/api/v1/organizations/{seed.Org.Id}/orders/{order.Id}/lines", new AddOrderLineRequest(seed.Item.Id, 1, null, null), Json);
        Assert.Equal(HttpStatusCode.Conflict, editAfterSubmit.StatusCode);

        order = await ReadAsync(await ActAsync(_admin, order, "customer-approval"));
        Assert.Equal(OrderStatus.PendingPartnerReview, order.Status);
        var customerCannotPartnerApprove = await ActAsync(_admin, order, "partner-approval");
        Assert.Equal(HttpStatusCode.Forbidden, customerCannotPartnerApprove.StatusCode);

        order = await ReadAsync(await ActAsync(_operator, order, "partner-approval"));
        Assert.Equal(OrderStatus.Approved, order.Status);
        Assert.Equal(72.00m, order.TotalUsd);
        Assert.Equal((_user.ObjectId, _admin.ObjectId, _operator.ObjectId), (order.SubmittedBy!.Value, order.CustomerApprovedBy!.Value, order.PartnerReviewedBy!.Value));

        var audits = await _factory.WithDbAsync(db => db.AuditEntries.Where(a => a.EntityId == order.Id).Select(a => a.ActorObjectId).ToListAsync());
        Assert.Contains(_admin.ObjectId, audits);
        Assert.Contains(_operator.ObjectId, audits);
    }

    [Fact]
    public async Task AdminSubmission_GoesToPartner_WhoMustGiveReasonToReject()
    {
        var seed = await SeedAsync();
        var order = await CreateOrderWithLineAsync(_admin, seed.Org.Id, seed.Item.Id, 1);

        order = await ReadAsync(await ActAsync(_admin, order, "submit"));
        var noReason = await ActAsync(_operator, order, "reject");
        var customerRejectsAtPartnerStage = await ActAsync(_admin, order, "reject", "changed mind");
        order = await ReadAsync(await ActAsync(_operator, order, "reject", "Tenant has no reseller relationship"));

        Assert.Equal(HttpStatusCode.Conflict, noReason.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, customerRejectsAtPartnerStage.StatusCode);
        Assert.Equal(OrderStatus.Rejected, order.Status);
        Assert.Equal("Tenant has no reseller relationship", order.RejectionReason);
    }

    [Fact]
    public async Task StaleConcurrencyStamp_IsRejected()
    {
        var seed = await SeedAsync();
        var order = await CreateOrderWithLineAsync(_admin, seed.Org.Id, seed.Item.Id, 1);
        var stale = order with { ConcurrencyStamp = Guid.NewGuid() };

        var response = await ActAsync(_admin, stale, "submit");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Orders_AreTenantIsolated_AndOnlyMembersCreateThem()
    {
        var seed = await SeedAsync();
        var order = await CreateOrderWithLineAsync(_user, seed.Org.Id, seed.Item.Id, 1);
        var outsider = _factory.CreateClientAs(seed.Outsider);

        var read = await outsider.GetAsync($"/api/v1/organizations/{seed.Org.Id}/orders/{order.Id}");
        var list = await outsider.GetAsync($"/api/v1/organizations/{seed.Org.Id}/orders");
        var create = await outsider.PostAsync($"/api/v1/organizations/{seed.Org.Id}/orders", null);
        var staffCreate = await _factory.CreateClientAs(_operator).PostAsync($"/api/v1/organizations/{seed.Org.Id}/orders", null);
        var staffRead = await _factory.CreateClientAs(TestUser.Finance()).GetAsync($"/api/v1/organizations/{seed.Org.Id}/orders/{order.Id}");

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, staffCreate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, staffRead.StatusCode);
    }

    [Fact]
    public async Task UnpublishedOrOutOfRangeItems_CannotBeOrdered()
    {
        var seed = await SeedAsync();
        var client = _factory.CreateClientAs(_admin);
        var order = (await (await client.PostAsync($"/api/v1/organizations/{seed.Org.Id}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var url = $"/api/v1/organizations/{seed.Org.Id}/orders/{order.Id}/lines";

        var hidden = await client.PostAsJsonAsync(url, new AddOrderLineRequest(seed.Hidden.Id, 1, null, null), Json);
        var tooMany = await client.PostAsJsonAsync(url, new AddOrderLineRequest(seed.Item.Id, 301, null, null), Json);
        var empty = await ActAsync(_admin, order, "submit");

        Assert.Equal(HttpStatusCode.BadRequest, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, empty.StatusCode);
    }

    [Fact]
    public async Task QuantityChange_ComputesDelta_AndEnforcesReductionWindow()
    {
        var seed = await SeedAsync();
        var (inWindow, outOfWindow) = await _factory.WithDbAsync(async db =>
        {
            CustomerSubscription Sub(string id, DateTimeOffset? cancelUntil) => new()
            {
                OrganizationId = seed.Org.Id,
                PartnerCenterSubscriptionId = id,
                OfferId = "CFQ7TTC0LH18:0001:CFQ7TTC0J1FV",
                Quantity = 10,
                Status = "active",
                CancellationAllowedUntilDate = cancelUntil,
            };
            var a = Sub("sub-in", DateTimeOffset.UtcNow.AddDays(3));
            var b = Sub("sub-out", DateTimeOffset.UtcNow.AddDays(-30));
            db.CustomerSubscriptions.AddRange(a, b);
            await db.SaveChangesAsync();
            return (a, b);
        });
        var client = _factory.CreateClientAs(_admin);
        var order = (await (await client.PostAsync($"/api/v1/organizations/{seed.Org.Id}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var url = $"/api/v1/organizations/{seed.Org.Id}/orders/{order.Id}/lines";

        var reduceLate = await client.PostAsJsonAsync(url, new AddOrderLineRequest(null, null, outOfWindow.Id, 5), Json);
        var increase = await client.PostAsJsonAsync(url, new AddOrderLineRequest(null, null, outOfWindow.Id, 15), Json);
        var reduceInWindow = await client.PostAsJsonAsync(url, new AddOrderLineRequest(null, null, inWindow.Id, 8), Json);
        var duplicate = await client.PostAsJsonAsync(url, new AddOrderLineRequest(null, null, inWindow.Id, 7), Json);

        Assert.Equal(HttpStatusCode.BadRequest, reduceLate.StatusCode);
        Assert.Equal(HttpStatusCode.OK, increase.StatusCode);
        var result = await ReadAsync(reduceInWindow);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal([36.00m, -14.40m], result.Lines.Select(l => l.LineTotalUsd)); // +5 x 7.20, -2 x 7.20
        Assert.Equal(21.60m, result.TotalUsd);
    }

    [Fact]
    public async Task ExchangeRates_AreFinanceManaged_AndImmutablePerDate()
    {
        await SeedAsync();
        var finance = _factory.CreateClientAs(TestUser.Finance());
        var date = Today.AddDays(-10);

        var created = await finance.PostAsJsonAsync("/api/v1/finance/exchange-rates", new CreateExchangeRateRequest(3950.12m, date, "TRM Banco de la República"), Json);
        var duplicate = await finance.PostAsJsonAsync("/api/v1/finance/exchange-rates", new CreateExchangeRateRequest(3960m, date, "TRM"), Json);
        var byOperator = await _factory.CreateClientAs(_operator).PostAsJsonAsync("/api/v1/finance/exchange-rates", new CreateExchangeRateRequest(1m, Today.AddDays(-20), "x"), Json);
        var current = await _factory.CreateClientAs(_user).GetFromJsonAsync<ExchangeRateDto>("/api/v1/finance/exchange-rates/current", Json);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byOperator.StatusCode);
        Assert.Equal(4000m, current!.Rate); // latest effective rate on or before today
    }

    private static UpsertCatalogItemRequest Edit(CatalogItem item, Guid categoryId, Guid stamp, decimal? fixedPrice, bool publishToAll,
        IReadOnlyList<Guid>? audience, IReadOnlyList<string>? highlights = null) =>
        new(item.Sku, "Business Basic", "Correo y Teams", categoryId, item.Kind, item.TermDuration, item.BillingCycle, item.CostUsd,
            item.DefaultMarginPercent, item.MinQuantity, item.MaxQuantity, true, item.PartnerCenterProductId, item.PartnerCenterSkuId,
            item.PartnerCenterAvailabilityId, stamp, fixedPrice, publishToAll, "Más vendido", "Pymes", highlights ?? ["Teams", "1 TB OneDrive"], true,
            audience);

    [Fact]
    public async Task CatalogEditor_PublishesToSelectedCustomers_WithFixedListPrice()
    {
        var seed = await SeedAsync();
        var op = _factory.CreateClientAs(_operator);
        var categoryId = await _factory.WithDbAsync(db => db.ProductCategories.Select(c => c.Id).SingleAsync());

        var noAudience = await op.PutAsJsonAsync($"/api/v1/marketplace/admin/items/{seed.Item.Id}",
            Edit(seed.Item, categoryId, seed.Item.ConcurrencyStamp, 6.75m, false, []), Json);
        var tooMany = await op.PutAsJsonAsync($"/api/v1/marketplace/admin/items/{seed.Item.Id}",
            Edit(seed.Item, categoryId, seed.Item.ConcurrencyStamp, 6.75m, false, [seed.Org.Id], Enumerable.Repeat("x", 11).ToList()), Json);
        var updated = await op.PutAsJsonAsync($"/api/v1/marketplace/admin/items/{seed.Item.Id}",
            Edit(seed.Item, categoryId, seed.Item.ConcurrencyStamp, 6.75m, false, [seed.Org.Id]), Json);
        var admin = (await updated.Content.ReadFromJsonAsync<CatalogItemAdminDto>(Json))!;

        var mine = await _factory.CreateClientAs(_user).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={seed.Org.Id}", Json);
        var theirs = await _factory.CreateClientAs(seed.Outsider).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={seed.OtherOrg.Id}", Json);
        var outsiderOrder = await _factory.CreateClientAs(seed.Outsider).PostAsync($"/api/v1/organizations/{seed.OtherOrg.Id}/orders", null);
        var outsiderDraft = (await outsiderOrder.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var outsiderAdd = await _factory.CreateClientAs(seed.Outsider).PostAsJsonAsync(
            $"/api/v1/organizations/{seed.OtherOrg.Id}/orders/{outsiderDraft.Id}/lines", new AddOrderLineRequest(seed.Item.Id, 1, null, null), Json);

        Assert.Equal(HttpStatusCode.BadRequest, noAudience.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal([new AudienceMemberDto(seed.Org.Id, seed.Org.Name)], admin.Audience);
        Assert.Equal(6.75m, admin.ListPrice.UnitPriceUsd);
        var item = mine!.Items.Single();
        Assert.Equal(("Business Basic", 6.75m, "Más vendido", true), (item.Name, item.Price!.UnitPriceUsd, item.Badge, item.IsFeatured));
        Assert.Equal(["Teams", "1 TB OneDrive"], item.Highlights);
        Assert.Empty(theirs!.Items);
        Assert.Equal(HttpStatusCode.BadRequest, outsiderAdd.StatusCode);
    }

    [Fact]
    public async Task CustomerPriceOverrides_CanBeListedAndRemoved()
    {
        var seed = await SeedAsync();
        var op = _factory.CreateClientAs(_operator);

        await op.PutAsJsonAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}", new SetCustomerPriceRequest(50m, null), Json);
        var listed = await op.GetFromJsonAsync<List<CustomerPriceDto>>($"/api/v1/marketplace/admin/items/{seed.Item.Id}/prices", Json);
        var byCustomer = await _factory.CreateClientAs(_admin).DeleteAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}");
        var removed = await op.DeleteAsync($"/api/v1/organizations/{seed.Org.Id}/prices/{seed.Item.Id}");
        var after = await _factory.CreateClientAs(_user).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={seed.Org.Id}", Json);

        Assert.Equal(9.00m, listed!.Single().Price.UnitPriceUsd);
        Assert.Equal(seed.Org.Name, listed!.Single().OrganizationName);
        Assert.Equal(HttpStatusCode.Forbidden, byCustomer.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(7.20m, after!.Items.Single().Price!.UnitPriceUsd);
    }

    [Fact]
    public async Task ManagedServices_PublishWithoutPartnerCenter_AndQuoteOnlyPlansCannotBeOrdered()
    {
        var seed = await SeedAsync();
        var op = _factory.CreateClientAs(_operator);
        var categoryId = await _factory.WithDbAsync(db => db.ProductCategories.Select(c => c.Id).SingleAsync());
        UpsertCatalogItemRequest Service(string sku, bool quoteOnly, string? pcProduct = null, CatalogItemKind kind = CatalogItemKind.ManagedService) =>
            new(sku, "Soporte en sitio", null, categoryId, kind, "P1M", "monthly", 40m, 0m, 1, 1000, true, pcProduct, null, null, null,
                FixedListPriceUsd: quoteOnly ? null : 79m, Highlights: ["24/7 helpdesk"], IsQuoteOnly: quoteOnly);

        var professional = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Service("SVC-ONSITE", false), Json);
        var enterprise = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Service("SVC-PROJECT", true), Json);
        var mapped = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Service("SVC-BAD", false, "CFQ7TTC0LH18"), Json);
        var quoteLicense = await op.PostAsJsonAsync("/api/v1/marketplace/admin/items", Service("LIC-Q", true, "CFQ7TTC0LH18", CatalogItemKind.Microsoft365License), Json);
        var pro = (await professional.Content.ReadFromJsonAsync<CatalogItemAdminDto>(Json))!;
        var ent = (await enterprise.Content.ReadFromJsonAsync<CatalogItemAdminDto>(Json))!;

        var catalog = await _factory.CreateClientAs(_user).GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={seed.Org.Id}", Json);
        var order = await CreateOrderWithLineAsync(_admin, seed.Org.Id, pro.Id, 10);
        var quoteAdd = await _factory.CreateClientAs(_admin).PostAsJsonAsync(
            $"/api/v1/organizations/{seed.Org.Id}/orders/{order.Id}/lines", new AddOrderLineRequest(ent.Id, 10, null, null), Json);

        Assert.Equal(HttpStatusCode.Created, professional.StatusCode);
        Assert.Equal(HttpStatusCode.Created, enterprise.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, mapped.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, quoteLicense.StatusCode);
        Assert.Contains(catalog!.Items, i => i.Id == ent.Id && i.IsQuoteOnly);
        Assert.Equal(79m, catalog.Items.Single(i => i.Id == pro.Id).Price!.UnitPriceUsd);
        Assert.Equal(790m, order.TotalUsd);
        Assert.Equal(HttpStatusCode.BadRequest, quoteAdd.StatusCode);
    }
}
