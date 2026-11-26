using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>
/// RENEWALS-30D-01: the partner console's cross-customer list of subscriptions renewing (or ending) in the next 30 days,
/// derived from the synced subscriptions, for partner roles only.
/// </summary>
public sealed class SubscriptionRenewalsTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 15, 0, 0, TimeSpan.Zero);
    private readonly ApiFactory _factory = new() { Clock = new SettableTimeProvider(Now) };
    private readonly TestUser _customerAdmin = TestUser.Customer();

    public void Dispose() => _factory.Dispose();

    private async Task<(Organization A, Organization B)> SeedAsync()
    {
        var a = await _factory.SeedOrganizationAsync("Contoso " + Guid.NewGuid(), (_customerAdmin.ObjectId, OrganizationRole.CustomerAdmin));
        var b = await _factory.SeedOrganizationAsync("Fabrikam " + Guid.NewGuid());
        await _factory.WithDbAsync(async db =>
        {
            var item = new CatalogItem
            {
                Sku = "BP-1Y-M",
                Name = "Business Premium",
                Category = new ProductCategory { Name = "M365", Slug = "m365-" + Guid.NewGuid().ToString("N")[..8] },
                CostUsd = 20m,
                DefaultMarginPercent = 10m,
                TermDuration = "P1Y",
                BillingCycle = "monthly",
                PartnerCenterProductId = "CFQ7TTC0LCHC",
                PartnerCenterSkuId = "0002",
            };
            db.CatalogItems.Add(item);
            // Customer B pays a fixed price: the estimate uses each customer's own price.
            db.CustomerPrices.Add(new CustomerPrice { OrganizationId = b.Id, CatalogItemId = item.Id, FixedUnitPriceUsd = 21m });
            db.CustomerSubscriptions.AddRange(
                Sub(a.Id, "a-renews", "CFQ7TTC0LCHC:0002:ABC", 10, Now.AddDays(5), autoRenew: true),
                Sub(a.Id, "a-ends", "CFQ7TTC0LH18:0001:XYZ", 3, Now.AddDays(29), autoRenew: false),
                Sub(b.Id, "b-renews", "CFQ7TTC0LCHC:0002:ABC", 4, Now.AddDays(12), autoRenew: true),
                // Out of the window, already past, suspended, missing from Partner Center, or without a term: not listed.
                Sub(a.Id, "a-later", "CFQ7TTC0LCHC:0002:ABC", 1, Now.AddDays(31), autoRenew: true),
                Sub(a.Id, "a-past", "CFQ7TTC0LCHC:0002:ABC", 1, Now.AddDays(-1), autoRenew: true),
                Sub(b.Id, "b-suspended", "CFQ7TTC0LCHC:0002:ABC", 1, Now.AddDays(3), autoRenew: true, status: "suspended"),
                Sub(b.Id, "b-missing", "CFQ7TTC0LCHC:0002:ABC", 1, Now.AddDays(3), autoRenew: true, missing: Now.AddDays(-2)),
                Sub(b.Id, "b-azure", "DZH318Z0BPS6:0001", 1, null, autoRenew: false));
            return await db.SaveChangesAsync();
        });
        return (a, b);
    }

    private static CustomerSubscription Sub(Guid org, string id, string offer, int quantity, DateTimeOffset? end, bool autoRenew,
        string status = "active", DateTimeOffset? missing = null) => new()
        {
            OrganizationId = org,
            PartnerCenterSubscriptionId = id,
            OfferId = offer,
            OfferName = "Offer " + id,
            Quantity = quantity,
            Status = status,
            BillingCycle = "monthly",
            TermDuration = end is null ? null : "P1Y",
            AutoRenewEnabled = autoRenew,
            CommitmentEndDate = end,
            MissingFromSourceSince = missing,
            ProductType = "OnlineServicesNCE",
        };

    [Fact]
    public async Task ListsRenewalsAcrossCustomers_SoonestFirst_WithEstimateFromEachCustomersPrice()
    {
        var (a, b) = await SeedAsync();

        var res = (await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<RenewalsDto>("/api/v1/subscriptions/renewals", Json))!;

        Assert.Equal(30, res.Days);
        Assert.Equal(Now, res.From);
        Assert.Equal(Now.AddDays(30), res.To);
        Assert.Equal(new[] { "Offer a-renews", "Offer b-renews", "Offer a-ends" }, res.Items.Select(i => i.OfferName));
        Assert.Equal((2, 1), (res.Renewing, res.Ending));

        var aRenews = res.Items[0];
        Assert.Equal((a.Id, a.Name, 10, true), (aRenews.OrganizationId, aRenews.OrganizationName, aRenews.Quantity, aRenews.AutoRenewEnabled));
        Assert.Equal(("monthly", "P1Y"), (aRenews.BillingCycle, aRenews.TermDuration));
        Assert.Equal(Now.AddDays(5), aRenews.EndDate);
        Assert.Equal((22.00m, 220.00m), (aRenews.UnitPriceUsd, aRenews.EstimatedAmountUsd)); // cost 20 + 10 % margin

        var bRenews = res.Items[1];
        Assert.Equal((b.Id, 21.00m, 84.00m), (bRenews.OrganizationId, bRenews.UnitPriceUsd, bRenews.EstimatedAmountUsd));

        // No catalog item mapped to the offer: no estimate rather than an invented one.
        var ends = res.Items[2];
        Assert.False(ends.AutoRenewEnabled);
        Assert.Null(ends.UnitPriceUsd);
        Assert.Null(ends.EstimatedAmountUsd);
    }

    [Fact]
    public async Task FiltersByOrganization_AndByWindow()
    {
        var (a, _) = await SeedAsync();
        var client = _factory.CreateClientAs(TestUser.Finance());

        var onlyA = (await client.GetFromJsonAsync<RenewalsDto>($"/api/v1/subscriptions/renewals?organizationId={a.Id}", Json))!;
        Assert.Equal(new[] { "a-renews", "a-ends" }.Select(s => "Offer " + s), onlyA.Items.Select(i => i.OfferName));

        var week = (await client.GetFromJsonAsync<RenewalsDto>("/api/v1/subscriptions/renewals?days=7", Json))!;
        Assert.Equal("Offer a-renews", Assert.Single(week.Items).OfferName);

        var quarter = (await client.GetFromJsonAsync<RenewalsDto>("/api/v1/subscriptions/renewals?days=90", Json))!;
        Assert.Equal(4, quarter.Items.Count);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/subscriptions/renewals?days=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/subscriptions/renewals?days=91")).StatusCode);
    }

    [Fact]
    public async Task PartnerRolesOnly()
    {
        await SeedAsync();
        var admin = _factory.CreateClientAs(TestUser.Admin());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/subscriptions/renewals")).StatusCode);

        // A customer (even an admin of one of the organizations) never reads the cross-customer list.
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(_customerAdmin).GetAsync("/api/v1/subscriptions/renewals")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/subscriptions/renewals")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/v1/subscriptions/renewals")).StatusCode);
    }
}
