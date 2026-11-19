using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

public class EntraIssuerTests
{
    private sealed class Directory(params Guid[] tenants) : ICustomerTenantDirectory
    {
        public bool IsCustomerTenant(Guid tenantId) => tenants.Contains(tenantId);
    }

    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly EntraIdOptions Options = new()
    {
        TenantId = TestUser.HomeTenantId,
        Audience = "api://x",
        AllowCustomerTenants = true,
    };

    private static bool Allowed(string issuer, Guid tid, EntraIdOptions options, ICustomerTenantDirectory directory, bool liveLookup = false) =>
        EntraIssuer.IsAllowed(issuer, tid.ToString(), options, directory, liveLookup);

    [Fact]
    public void AcceptsPartnerAndKnownCustomerTenants_Only()
    {
        var directory = new Directory(Customer);
        var home = Guid.Parse(TestUser.HomeTenantId);
        var other = Guid.NewGuid();

        Assert.True(Allowed($"https://login.microsoftonline.com/{TestUser.HomeTenantId}/v2.0", home, Options, directory));
        Assert.True(Allowed($"https://login.microsoftonline.com/{Customer}/v2.0", Customer, Options, directory));
        Assert.False(Allowed($"https://login.microsoftonline.com/{other}/v2.0", other, Options, directory));
        Assert.False(Allowed($"https://evil.example.test/{Customer}/v2.0", Customer, Options, directory));
        Assert.False(Allowed($"https://login.microsoftonline.com/{Customer}/v1.0", Customer, Options, directory));
        Assert.False(EntraIssuer.IsAllowed("https://login.microsoftonline.com/common/v2.0", "common", Options, directory));
    }

    [Fact]
    public void CustomerTenants_AreRejected_WhenMultiTenantIsOff()
    {
        var singleTenant = new EntraIdOptions { TenantId = TestUser.HomeTenantId, Audience = "api://x", AllowCustomerTenants = false };

        Assert.False(Allowed($"https://login.microsoftonline.com/{Customer}/v2.0", Customer, singleTenant, new Directory(Customer)));
        Assert.False(Allowed($"https://login.microsoftonline.com/{Customer}/v2.0", Customer, singleTenant, new Directory(), liveLookup: true));
    }
}

/// <summary>Customer-tenant users: roles ignored and tenant-matched isolation (automatic access: CustomerAccessTests).</summary>
public sealed class MultiTenantAccessTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private readonly ApiFactory _factory = new();
    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();

    public void Dispose() => _factory.Dispose();

    private async Task<(Organization A, Organization B)> SeedAsync(params (Guid user, Guid orgTenant)[] memberships)
    {
        var a = await _factory.SeedOrganizationAsync("Tenant A Org");
        var b = await _factory.SeedOrganizationAsync("Tenant B Org");
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.FindAsync(a.Id))!.PartnerCenterTenantId = _tenantA;
            (await db.Organizations.FindAsync(b.Id))!.PartnerCenterTenantId = _tenantB;
            foreach (var (user, orgTenant) in memberships)
            {
                db.OrganizationMemberships.Add(new OrganizationMembership
                {
                    OrganizationId = orgTenant == _tenantA ? a.Id : b.Id,
                    UserObjectId = user,
                    Role = OrganizationRole.CustomerAdmin,
                });
            }
            return await db.SaveChangesAsync();
        });
        return (a, b);
    }

    [Fact]
    public async Task PartnerRoles_FromCustomerTenant_AreIgnored()
    {
        var spoofer = TestUser.FromCustomerTenant(_tenantA, PartnerRoles.PlatformAdmin);
        var home = TestUser.Admin();
        await SeedAsync();

        var me = await _factory.CreateClientAs(spoofer).GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var queue = await _factory.CreateClientAs(spoofer).GetAsync("/api/v1/orders");
        var orgs = await _factory.CreateClientAs(spoofer).GetFromJsonAsync<Organizations.PagedResult<Organizations.OrganizationDto>>("/api/v1/organizations", Json);
        var homeQueue = await _factory.CreateClientAs(home).GetAsync("/api/v1/orders");

        Assert.False(me!.IsPartnerStaff);
        Assert.False(me.IsHomeTenant);
        Assert.Empty(me.PartnerRoles);
        Assert.Equal(HttpStatusCode.Forbidden, queue.StatusCode);
        // ACCESS-AUTO-01: as a Global Administrator the spoofer enters their own tenant's organization, and nothing else.
        Assert.Equal(["Tenant A Org"], orgs!.Items.Select(o => o.Name));
        Assert.Equal(HttpStatusCode.OK, homeQueue.StatusCode);
    }

    [Fact]
    public async Task CustomerTenantUser_SeesOnlyOrganizationOfTheirOwnTenant_EvenWithAWrongMembership()
    {
        var user = TestUser.FromCustomerTenant(_tenantA);
        // A mistaken membership in tenant B's organization must not grant access.
        var (a, b) = await SeedAsync((user.ObjectId, _tenantA), (user.ObjectId, _tenantB));
        var client = _factory.CreateClientAs(user);

        var me = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var ownOrg = await client.GetAsync($"/api/v1/organizations/{a.Id}");
        var otherOrg = await client.GetAsync($"/api/v1/organizations/{b.Id}");
        var otherOrders = await client.GetAsync($"/api/v1/organizations/{b.Id}/orders");

        Assert.Equal([a.Id], me!.Organizations.Select(o => o.Id));
        Assert.Equal(HttpStatusCode.OK, ownOrg.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherOrg.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otherOrders.StatusCode);
    }
}
