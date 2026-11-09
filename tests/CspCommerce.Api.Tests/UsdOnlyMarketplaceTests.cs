using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>Guatemala configuration: prices in USD only, no local currency.</summary>
public sealed class UsdOnlyMarketplaceTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Catalog_AndOrders_AreUsdOnly()
    {
        var admin = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Guatemala Org " + Guid.NewGuid(), (admin.ObjectId, OrganizationRole.CustomerAdmin));
        var item = await _factory.WithDbAsync(async db =>
        {
            var category = new ProductCategory { Name = "Microsoft 365", Slug = "microsoft-365" };
            var item = new CatalogItem { Sku = "M365-BB", Name = "Business Basic", Category = category, CostUsd = 6m, DefaultMarginPercent = 20m, IsPublished = true, PartnerCenterProductId = "CFQ7TTC0LH18" };
            db.CatalogItems.Add(item);
            await db.SaveChangesAsync();
            return item;
        });
        var client = _factory.CreateClientAs(admin);

        var page = await client.GetFromJsonAsync<PagedResult<CatalogItemDto>>($"/api/v1/marketplace/items?organizationId={org.Id}", Json);
        var order = (await (await client.PostAsync($"/api/v1/organizations/{org.Id}/orders", null)).Content.ReadFromJsonAsync<OrderDto>(Json))!;
        await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{order.Id}/lines", new AddOrderLineRequest(item.Id, 3, null, null), Json);
        order = (await client.GetFromJsonAsync<OrderDto>($"/api/v1/organizations/{org.Id}/orders/{order.Id}", Json))!;
        var submitted = (await (await client.PostAsJsonAsync($"/api/v1/organizations/{org.Id}/orders/{order.Id}/submit", new OrderActionRequest(order.ConcurrencyStamp, null, true), Json)).Content.ReadFromJsonAsync<OrderDto>(Json))!;

        var quote = page!.Items.Single().Price!;
        Assert.Equal(7.20m, quote.UnitPriceUsd);
        Assert.Null(quote.LocalCurrency);
        Assert.Null(quote.UnitPriceLocal);
        Assert.Equal(21.60m, submitted.TotalUsd);
        Assert.Null(submitted.LocalCurrency);
        Assert.Null(submitted.TotalLocal);
    }

    [Fact]
    public async Task ExchangeRates_CannotBeRecorded_WithoutLocalCurrency()
    {
        var response = await _factory.CreateClientAs(TestUser.Finance())
            .PostAsJsonAsync("/api/v1/finance/exchange-rates", new CreateExchangeRateRequest(7.7m, DateOnly.FromDateTime(DateTime.UtcNow), "Banguat"), Json);
        var current = await _factory.CreateClientAs(TestUser.Finance()).GetAsync("/api/v1/finance/exchange-rates/current");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, current.StatusCode);
    }
}
