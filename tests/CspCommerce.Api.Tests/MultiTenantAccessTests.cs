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

    [Fact]
    public void AcceptsPartnerAndKnownCustomerTenants_Only()
    {
        var directory = new Directory(Customer);

        Assert.True(EntraIssuer.IsAllowed($"https://login.microsoftonline.com/{TestUser.HomeTenantId}/v2.0", Options, directory));
        Assert.True(EntraIssuer.IsAllowed($"https://login.microsoftonline.com/{Customer}/v2.0", Options, directory));
        Assert.False(EntraIssuer.IsAllowed($"https://login.microsoftonline.com/{Guid.NewGuid()}/v2.0", Options, directory));
        Assert.False(EntraIssuer.IsAllowed($"https://evil.example.test/{Customer}/v2.0", Options, directory));
        Assert.False(EntraIssuer.IsAllowed($"https://login.microsoftonline.com/{Customer}/v1.0", Options, directory));
        Assert.False(EntraIssuer.IsAllowed("https://login.microsoftonline.com/common/v2.0", Options, directory));
    }

    [Fact]
    public void CustomerTenants_AreRejected_WhenMultiTenantIsOff()
    {
        var singleTenant = new EntraIdOptions { TenantId = TestUser.HomeTenantId, Audience = "api://x", AllowCustomerTenants = false };

        Assert.False(EntraIssuer.IsAllowed($"https://login.microsoftonline.com/{Customer}/v2.0", singleTenant, new Directory(Customer)));
    }
}

/// <summary>Customer-tenant users: roles ignored, tenant-matched isolation and self-service access requests.</summary>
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
        Assert.Empty(orgs!.Items);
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

    [Fact]
    public async Task UnknownCustomerUser_GetsOnePendingRequest_ThatAnOperatorApproves()
    {
        var (a, _) = await SeedAsync();
        var newcomer = TestUser.FromCustomerTenant(_tenantA);
        var client = _factory.CreateClientAs(newcomer);
        var op = _factory.CreateClientAs(TestUser.Operator());

        var first = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var second = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var pending = await op.GetFromJsonAsync<List<AccessRequestDto>>("/api/v1/access-requests", Json);
        var byCustomer = await client.GetAsync("/api/v1/access-requests");

        Assert.Equal(AccessRequestStatus.Pending, first!.AccessRequest!.Status);
        Assert.Equal("Tenant A Org", first.AccessRequest.OrganizationName);
        Assert.Equal(first.AccessRequest.Id, second!.AccessRequest!.Id);
        var request = Assert.Single(pending!);
        Assert.Equal((newcomer.ObjectId, _tenantA, "test.user@example.test"), (request.UserObjectId, request.TenantId, request.UserPrincipalName));
        Assert.Equal(HttpStatusCode.Forbidden, byCustomer.StatusCode);

        var approve = await op.PostAsJsonAsync($"/api/v1/access-requests/{request.Id}/approve", new DecideAccessRequest(OrganizationRole.CustomerAdmin), Json);
        var after = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var again = await op.PostAsJsonAsync($"/api/v1/access-requests/{request.Id}/approve", new DecideAccessRequest(OrganizationRole.CustomerAdmin), Json);

        Assert.Equal(HttpStatusCode.NoContent, approve.StatusCode);
        Assert.Equal([(a.Id, OrganizationRole.CustomerAdmin)], after!.Organizations.Select(o => (o.Id, o.Role)));
        Assert.Null(after.AccessRequest);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Users_FromUnsyncedTenants_GetNoRequest_AndRejectionIsFinal()
    {
        await SeedAsync();
        var stranger = TestUser.FromCustomerTenant(Guid.NewGuid());
        var applicant = TestUser.FromCustomerTenant(_tenantB);
        var op = _factory.CreateClientAs(TestUser.Operator());

        var strangerMe = await _factory.CreateClientAs(stranger).GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var applicantMe = await _factory.CreateClientAs(applicant).GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var reject = await op.PostAsync($"/api/v1/access-requests/{applicantMe!.AccessRequest!.Id}/reject", null);
        var afterReject = await _factory.CreateClientAs(applicant).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.Null(strangerMe!.AccessRequest);
        Assert.Equal(HttpStatusCode.NoContent, reject.StatusCode);
        Assert.Equal(AccessRequestStatus.Rejected, afterReject!.AccessRequest!.Status);
        Assert.Empty(afterReject.Organizations);
        Assert.Equal(1, await _factory.WithDbAsync(db => db.AccessRequests.CountAsync()));
    }
}
