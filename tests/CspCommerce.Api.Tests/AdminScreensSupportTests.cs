using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Tests.Infrastructure;

namespace CspCommerce.Api.Tests;

/// <summary>API support for the portal's organization and catalog administration screens.</summary>
public sealed class AdminScreensSupportTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task OrganizationSearch_MatchesNameOrTenantId()
    {
        var tenant = Guid.NewGuid();
        await _factory.SeedOrganizationAsync("Cervecería Centro Americana");
        var linked = await _factory.SeedOrganizationAsync("Banco Industrial");
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(linked.Id))!.PartnerCenterTenantId = tenant;
            return await db.SaveChangesAsync();
        });
        var staff = _factory.CreateClientAs(TestUser.Operator());

        var byName = await staff.GetFromJsonAsync<PagedResult<OrganizationDto>>("/api/v1/organizations?search=centro", Json);
        var byTenant = await staff.GetFromJsonAsync<PagedResult<OrganizationDto>>($"/api/v1/organizations?search={tenant}", Json);

        Assert.Equal(["Cervecería Centro Americana"], byName!.Items.Select(o => o.Name));
        Assert.Equal([linked.Id], byTenant!.Items.Select(o => o.Id));
    }

    [Fact]
    public async Task Members_AreListedForManagersOnly()
    {
        var member = TestUser.Customer();
        var org = await _factory.SeedOrganizationAsync("Members " + Guid.NewGuid(), (member.ObjectId, OrganizationRole.CustomerAdmin));

        var list = await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<List<MemberDto>>($"/api/v1/organizations/{org.Id}/members", Json);
        var byMember = await _factory.CreateClientAs(member).GetAsync($"/api/v1/organizations/{org.Id}/members");
        var byFinance = await _factory.CreateClientAs(TestUser.Finance()).GetAsync($"/api/v1/organizations/{org.Id}/members");

        Assert.Equal([(member.ObjectId, OrganizationRole.CustomerAdmin)], list!.Select(m => (m.UserObjectId, m.Role)));
        Assert.Equal(HttpStatusCode.Forbidden, byMember.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byFinance.StatusCode);
    }

    [Fact]
    public async Task ProductOffers_FlattenPurchasableSkuAvailabilityTerms_WithReadsOnly()
    {
        _factory.PartnerCenter.Skus["CFQ7TTC0LH18"] = [new PcSku("0001", "Microsoft 365 Business Basic", 1, 300, false, ["annual", "monthly"])];
        _factory.PartnerCenter.Availabilities["CFQ7TTC0LH18/0001"] =
        [
            new PcAvailability("CFQ7TTC0K971", "CFQ7TTC0LH18:0001:CFQ7TTC0K971", true,
                [new PcTerm("P1Y", "Annual", "One-Year commitment"), new PcTerm("P1M", "Monthly", "One-Month commitment")]),
            new PcAvailability("NOTBUYABLE01", "CFQ7TTC0LH18:0001:NOTBUYABLE01", false, [new PcTerm("P1Y", "Annual", null)]),
        ];

        var offers = await _factory.CreateClientAs(TestUser.Operator())
            .GetFromJsonAsync<List<ProductOfferDto>>("/api/v1/partner-center/products/CFQ7TTC0LH18/offers", Json);
        var unknown = await _factory.CreateClientAs(TestUser.Operator()).GetAsync("/api/v1/partner-center/products/NOPE/offers");
        var byCustomer = await _factory.CreateClientAs(TestUser.Customer()).GetAsync("/api/v1/partner-center/products/CFQ7TTC0LH18/offers");

        Assert.Equal([("P1Y", "annual"), ("P1M", "monthly")], offers!.Select(o => (o.TermDuration, o.BillingCycle)));
        Assert.All(offers!, o => Assert.Equal(("0001", "CFQ7TTC0K971", 300), (o.SkuId, o.AvailabilityId, o.MaximumQuantity)));
        Assert.Contains(_factory.PartnerCenter.Requests, r => r.PathAndQuery.Contains("country=GT"));
        Assert.Empty(_factory.PartnerCenter.Writes);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byCustomer.StatusCode);
    }
}
