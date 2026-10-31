using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>Diagnóstico P0-04: prices below cost are refused unless a PlatformAdmin approves them with a justification.</summary>
public sealed class BelowCostGuardTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<(Guid Org, Guid Item)> SeedAsync()
    {
        var org = await _factory.SeedOrganizationAsync("Costo " + Guid.NewGuid());
        var itemId = await _factory.WithDbAsync(async db =>
        {
            var item = new CatalogItem
            {
                Sku = "BC-" + Guid.NewGuid().ToString("N")[..6],
                Name = "Plan con costo",
                Category = new ProductCategory { Name = "C", Slug = "c-" + Guid.NewGuid().ToString("N")[..6] },
                CostUsd = 10m,
                DefaultMarginPercent = 20m,
            };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });
        return (org.Id, itemId);
    }

    [Fact]
    public async Task CustomerPriceBelowCost_Is422_UnlessAPlatformAdminJustifiesIt()
    {
        var (org, item) = await SeedAsync();
        var url = $"/api/v1/organizations/{org}/prices/{item}";

        var refused = await _factory.CreateClientAs(TestUser.Operator()).PutAsJsonAsync(url, new SetCustomerPriceRequest(null, 8m), Json);
        var operatorOverride = await _factory.CreateClientAs(TestUser.Operator()).PutAsJsonAsync(url, new SetCustomerPriceRequest(null, 8m, true, "Promoción de lanzamiento"), Json);
        var noReason = await _factory.CreateClientAs(TestUser.Admin()).PutAsJsonAsync(url, new SetCustomerPriceRequest(null, 8m, true, "corta"), Json);
        var approved = await _factory.CreateClientAs(TestUser.Admin()).PutAsJsonAsync(url, new SetCustomerPriceRequest(null, 8m, true, "Promoción de lanzamiento"), Json);
        var aboveCost = await _factory.CreateClientAs(TestUser.Operator()).PutAsJsonAsync(url, new SetCustomerPriceRequest(null, 12m), Json);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("below-cost", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, operatorOverride.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(HttpStatusCode.OK, aboveCost.StatusCode);
        await _factory.WithDbAsync(async db =>
        {
            Assert.Null((await db.CustomerPrices.SingleAsync()).BelowCostJustification); // cleared once above cost again
            Assert.Contains(await db.AuditEntries.Where(a => a.EntityType == nameof(CustomerPrice)).ToListAsync(),
                a => a.ChangedProperties != null && a.ChangedProperties.Contains(nameof(CustomerPrice.BelowCostJustification)));
            return 0;
        });
    }

    [Fact]
    public async Task BelowCostReport_ListsPricesLeftUnderwaterByNewCosts()
    {
        var (org, item) = await SeedAsync();
        await _factory.CreateClientAs(TestUser.Operator()).PutAsJsonAsync($"/api/v1/organizations/{org}/prices/{item}", new SetCustomerPriceRequest(null, 11m), Json);
        // A new price list raises the cost above the customer's fixed price.
        await _factory.WithDbAsync(async db =>
        {
            (await db.CatalogItems.SingleAsync(i => i.Id == item)).CostUsd = 15m;
            return await db.SaveChangesAsync();
        });

        var report = await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<List<BelowCostPriceDto>>("/api/v1/marketplace/admin/below-cost", Json);

        var row = Assert.Single(report!);
        Assert.Equal((item, org, 15m, 11m), (row.CatalogItemId, row.OrganizationId!.Value, row.CostUsd, row.PriceUsd));
    }
}
