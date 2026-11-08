using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico P0-02 and BE-01: totals per billing cycle and a catalog snapshot on every line.</summary>
public sealed class OrderCycleTotalsTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly TestUser _admin = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task MixedOrder_ReturnsSubtotalsPerCycle_AnEstimatedMonthlyAmount_AndLineSnapshots()
    {
        var org = await _factory.SeedOrganizationAsync("Mixto " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));
        var (monthly, annual, triennial) = await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..6] };
            CatalogItem Item(string sku, string term, string cycle, decimal price) => new()
            {
                Sku = sku,
                Name = "Plan " + sku,
                Category = category,
                TermDuration = term,
                BillingCycle = cycle,
                CostUsd = price,
                FixedListPriceUsd = price,
                IsPublished = true,
                MinQuantity = 1,
                MaxQuantity = 300,
            };
            var m = Item("M", "P1M", "monthly", 10m);
            var a = Item("A", "P1Y", "annual", 120m);
            var t = Item("T", "P3Y", "triennial", 360m);
            db.CatalogItems.AddRange(m, a, t);
            await db.SaveChangesAsync();
            return (m.Id, a.Id, t.Id);
        });
        var client = _factory.CreateClientAs(_admin);
        var draft = (await (await client.PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        OrderDto order = draft;
        foreach (var (item, qty) in new[] { (monthly, 2), (annual, 1), (triennial, 1) })
        {
            var added = await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{draft.Id}/lines", new AddOrderLineRequest(item, qty, null, null), Json);
            order = (await added.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        }
        // The item is renamed afterwards: the order keeps what the customer saw.
        await _factory.WithDbAsync(async db =>
        {
            (await db.CatalogItems.FindAsync(monthly))!.Name = "Renombrado";
            return await db.SaveChangesAsync();
        });
        var reloaded = await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{draft.Id}", Json);

        Assert.Equal(
            [new CycleTotalDto("monthly", 20m), new CycleTotalDto("annual", 120m), new CycleTotalDto("triennial", 360m)],
            order.TotalsByCycle);
        Assert.Equal(40m, order.EstimatedMonthlyUsd); // 20 + 120/12 + 360/36
        var line = reloaded!.Lines.Single(l => l.CatalogItemId == monthly);
        Assert.Equal(("Plan M", "M", "P1M", "monthly"), (line.ItemName, line.Sku, line.TermDuration, line.BillingCycle));
    }

    [Fact]
    public async Task CartLineQuantity_CanBeEdited_WithinTheItemLimits_AndSubscriptionsExposeThem()
    {
        var org = await _factory.SeedOrganizationAsync("Cantidades " + Guid.NewGuid(), (_admin.ObjectId, OrganizationRole.CustomerAdmin));
        var itemId = await _factory.WithDbAsync(async db =>
        {
            var o = await db.Organizations.FindAsync(org.Id);
            var item = new CatalogItem
            {
                Sku = "Q-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Plan Q",
                Category = new ProductCategory { Name = "Q", Slug = "q-" + Guid.NewGuid().ToString("N")[..6] },
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                CostUsd = 5m,
                FixedListPriceUsd = 6m,
                IsPublished = true,
                MinQuantity = 5,
                MaxQuantity = 300,
                PartnerCenterProductId = "PRODQ",
                PartnerCenterSkuId = "0001",
                PartnerCenterAvailabilityId = "AVQ",
            };
            db.CatalogItems.Add(item);
            db.CustomerSubscriptions.Add(new CustomerSubscription
            {
                OrganizationId = org.Id,
                PartnerCenterSubscriptionId = "sub-q",
                OfferId = "PRODQ:0001:AVQ",
                Quantity = 10,
                Status = "active",
                TermDuration = "P1Y",
                BillingCycle = "monthly",
            });
            await db.SaveChangesAsync();
            return item.Id;
        });
        var client = _factory.CreateClientAs(_admin);
        var draft = (await (await client.PostAsync($"/api/v1/organizations/{org.Id}/orders/draft", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var added = (await (await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{draft.Id}/lines", new AddOrderLineRequest(itemId, 5, null, null), Json))
            .Content.ReadFromJsonAsync<OrderDto>(Json))!;
        var lineId = added.Lines.Single().Id;

        var ok = await client.PatchAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{draft.Id}/lines/{lineId}", new UpdateOrderLineRequest(12), Json);
        var tooMany = await client.PatchAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{draft.Id}/lines/{lineId}", new UpdateOrderLineRequest(999), Json);
        var subs = await client.GetFromJsonAsync<List<CspCommerce.Api.PartnerCenter.SubscriptionDto>>($"/api/v1/organizations/{org.Id}/subscriptions", Json);

        var updated = (await ok.Content.ReadFromJsonAsync<OrderDto>(Json))!;
        Assert.Equal((12, 72m), (updated.Lines.Single().Quantity, updated.Lines.Single().LineTotalUsd));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal((5, 300, 6m), (subs!.Single().MinQuantity, subs.Single().MaxQuantity, subs.Single().UnitPriceUsd));
    }
}
