using System.Net;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Tests;

/// <summary>
/// ACCESS-AUTO-01: users of customer tenants enter automatically, and only, as Global Administrators (claim wids) of an
/// active organization synced from Partner Center; the rule runs again on every session.
/// </summary>
public sealed class CustomerAccessTests : IDisposable
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    // No decision cache: each request evaluates the rule, like a new session would.
    private readonly ApiFactory _factory = new() { Settings = { ["CustomerAccess:DecisionCacheSeconds"] = "0" } };
    private readonly Guid _tenant = Guid.NewGuid();

    public void Dispose() => _factory.Dispose();

    private Task<Organization> SeedCustomerAsync(OrganizationStatus status = OrganizationStatus.Active, Guid? tenant = null) =>
        _factory.WithDbAsync(async db =>
        {
            var org = new Organization
            {
                Name = "Contoso " + Guid.NewGuid().ToString("N")[..6],
                CountryCode = "GT",
                PartnerCenterTenantId = tenant ?? _tenant,
                Status = status,
            };
            db.Organizations.Add(org);
            await db.SaveChangesAsync();
            return org;
        });

    private Task<List<OrganizationMembership>> MembershipsAsync(Guid user) =>
        _factory.WithDbAsync(db => db.OrganizationMemberships.IgnoreQueryFilters().Where(m => m.UserObjectId == user).ToListAsync());

    private Task<List<AuditEntry>> AccessAuditsAsync(Guid user) =>
        _factory.WithDbAsync(db => db.AuditEntries
            .Where(a => a.ActorObjectId == user && (a.Action == CustomerAccessService.AuditGranted || a.Action == CustomerAccessService.AuditRevoked))
            .OrderBy(a => a.Id).ToListAsync());

    private Task<MeDto?> MeAsync(TestUser user) => _factory.CreateClientAs(user).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ProblemDetails>(Json))!.Extensions.TryGetValue("code", out var code) ? code?.ToString() : null;

    private async Task SeedGdapAsync(Guid tenant, string status)
    {
        await _factory.WithDbAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var read = new GdapRead { StartedAt = now.AddMinutes(-5), CompletedAt = now.AddMinutes(-4), Succeeded = true, RelationshipsRead = 1, CustomersRead = 1 };
            db.GdapReads.Add(read);
            db.GdapRelationships.Add(new GdapRelationship
            {
                GraphId = Guid.NewGuid().ToString(),
                CustomerTenantId = tenant,
                Status = status,
                EndsAt = now.AddDays(300),
                LastSyncedAt = now,
                LastReadId = read.Id,
            });
            return await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task GlobalAdmin_OfACustomer_EntersAutomatically_AsCustomerAdmin_AndIsAudited()
    {
        var org = await SeedCustomerAsync();
        var admin = TestUser.FromCustomerTenant(_tenant);
        var client = _factory.CreateClientAs(admin);

        var me = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var again = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var ownOrg = await client.GetAsync($"/api/v1/organizations/{org.Id}");

        Assert.Equal((true, CustomerAccessReason.Granted), (me!.Access!.Granted, me.Access.Reason));
        Assert.Equal([(org.Id, OrganizationRole.CustomerAdmin)], again!.Organizations.Select(o => (o.Id, o.Role)));
        Assert.Equal(HttpStatusCode.OK, ownOrg.StatusCode);
        var membership = Assert.Single(await MembershipsAsync(admin.ObjectId));
        Assert.Equal((MembershipOrigin.AutoGlobalAdmin, OrganizationRole.CustomerAdmin, "test.user@example.test", true, false),
            (membership.Origin, membership.Role, membership.Email, membership.IsGlobalAdmin, membership.IsDeleted));
        Assert.NotNull(membership.LastSignInAt);
        var audit = Assert.Single(await AccessAuditsAsync(admin.ObjectId));
        Assert.Equal((CustomerAccessService.AuditGranted, membership.Id, (Guid?)_tenant, "Granted"), (audit.Action, audit.EntityId, audit.TenantId, audit.Reason));
    }

    [Fact]
    public async Task UserWithoutGlobalAdmin_IsRejected_WithTheSpanishMessage()
    {
        var org = await SeedCustomerAsync();
        var user = TestUser.NonAdminFromCustomerTenant(_tenant);
        var client = _factory.CreateClientAs(user);

        var me = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var orgs = await client.GetAsync("/api/v1/organizations");
        var direct = await client.GetAsync($"/api/v1/organizations/{org.Id}");

        Assert.Equal((false, CustomerAccessReason.NotGlobalAdmin), (me!.Access!.Granted, me.Access.Reason));
        Assert.Equal("Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.", me.Access.Message);
        Assert.Empty(me.Organizations);
        Assert.Equal(HttpStatusCode.Forbidden, orgs.StatusCode);
        Assert.Equal("NotGlobalAdmin", await ProblemCodeAsync(orgs));
        Assert.Equal(HttpStatusCode.Forbidden, direct.StatusCode);
        Assert.Empty(await MembershipsAsync(user.ObjectId));
    }

    [Fact]
    public async Task TenantThatIsNotACustomer_IsRejected()
    {
        await SeedCustomerAsync();
        var stranger = TestUser.FromCustomerTenant(Guid.NewGuid());

        var me = await MeAsync(stranger);
        var orders = await _factory.CreateClientAs(stranger).GetAsync("/api/v1/organizations");

        Assert.Equal((false, CustomerAccessReason.TenantNotCustomer), (me!.Access!.Granted, me.Access.Reason));
        Assert.Equal(HttpStatusCode.Forbidden, orders.StatusCode);
        Assert.Equal("TenantNotCustomer", await ProblemCodeAsync(orders));
        Assert.Empty(await MembershipsAsync(stranger.ObjectId));
    }

    [Fact]
    public async Task GlobalAdmin_WhoLosesTheRole_LosesAccess_AndGetsTheSameMembershipBackWhenActivatedAgain()
    {
        var org = await SeedCustomerAsync();
        var admin = TestUser.FromCustomerTenant(_tenant);
        // Same person, next session without the role (e.g. PIM activation expired).
        var later = admin with { Wids = TestUser.MemberWids };

        Assert.True((await MeAsync(admin))!.Access!.Granted);
        var lost = await MeAsync(later);
        var blocked = await _factory.CreateClientAs(later).GetAsync($"/api/v1/organizations/{org.Id}");
        var revoked = Assert.Single(await MembershipsAsync(admin.ObjectId));

        Assert.Equal((false, CustomerAccessReason.NotGlobalAdmin), (lost!.Access!.Granted, lost.Access.Reason));
        Assert.Empty(lost.Organizations);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal((true, "NotGlobalAdmin", false), (revoked.IsDeleted, revoked.RevokedReason, revoked.IsGlobalAdmin));

        var back = await MeAsync(admin);
        var restored = Assert.Single(await MembershipsAsync(admin.ObjectId));
        Assert.Equal([org.Id], back!.Organizations.Select(o => o.Id));
        Assert.Equal((revoked.Id, false, null, MembershipOrigin.AutoGlobalAdmin), (restored.Id, restored.IsDeleted, restored.RevokedReason, restored.Origin));
        Assert.Equal(
            [(CustomerAccessService.AuditGranted, "Granted"), (CustomerAccessService.AuditRevoked, "NotGlobalAdmin"), (CustomerAccessService.AuditGranted, "Granted")],
            (await AccessAuditsAsync(admin.ObjectId)).Select(a => (a.Action, a.Reason)));
    }

    [Fact]
    public async Task TokenWithoutWids_FailsClosed_EvenWithAnOldManualMembership()
    {
        var org = await SeedCustomerAsync();
        var user = TestUser.FromCustomerTenant(_tenant) with { Wids = null };
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = org.Id, UserObjectId = user.ObjectId, Role = OrganizationRole.CustomerAdmin });
            return await db.SaveChangesAsync();
        });

        var me = await MeAsync(user);
        var data = await _factory.CreateClientAs(user).GetAsync($"/api/v1/organizations/{org.Id}");

        Assert.Equal((false, CustomerAccessReason.WidsMissing), (me!.Access!.Granted, me.Access.Reason));
        Assert.Contains("roles de directorio", me.Access.Message);
        Assert.Equal(HttpStatusCode.Forbidden, data.StatusCode);
        var membership = Assert.Single(await MembershipsAsync(user.ObjectId));
        Assert.Equal((true, "WidsMissing", MembershipOrigin.Manual, (bool?)null), (membership.IsDeleted, membership.RevokedReason, membership.Origin, membership.IsGlobalAdmin));
    }

    [Fact]
    public async Task OldManualMembership_OfANonAdmin_IsRevoked_AndOfAGlobalAdmin_IsKeptAsCustomerAdmin()
    {
        var org = await SeedCustomerAsync();
        var buyer = TestUser.NonAdminFromCustomerTenant(_tenant);
        var admin = TestUser.FromCustomerTenant(_tenant);
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = org.Id, UserObjectId = buyer.ObjectId, Role = OrganizationRole.CustomerUser });
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = org.Id, UserObjectId = admin.ObjectId, Role = OrganizationRole.CustomerUser });
            return await db.SaveChangesAsync();
        });

        var buyerMe = await MeAsync(buyer);
        var adminMe = await MeAsync(admin);

        Assert.Empty(buyerMe!.Organizations);
        Assert.True(Assert.Single(await MembershipsAsync(buyer.ObjectId)).IsDeleted);
        Assert.Equal([(org.Id, OrganizationRole.CustomerAdmin)], adminMe!.Organizations.Select(o => (o.Id, o.Role)));
        var kept = Assert.Single(await MembershipsAsync(admin.ObjectId));
        Assert.Equal((MembershipOrigin.Manual, false), (kept.Origin, kept.IsDeleted));
    }

    [Fact]
    public async Task SuspendedOrganization_IsRejected_AndItsMembersLoseAccess()
    {
        var org = await SeedCustomerAsync();
        var admin = TestUser.FromCustomerTenant(_tenant);
        Assert.True((await MeAsync(admin))!.Access!.Granted);
        await _factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(o => o.Id == org.Id)).Status = OrganizationStatus.Suspended;
            return await db.SaveChangesAsync();
        });

        var me = await MeAsync(admin);

        Assert.Equal((false, CustomerAccessReason.OrganizationSuspended), (me!.Access!.Granted, me.Access.Reason));
        Assert.Empty(me.Organizations);
        Assert.Equal("OrganizationSuspended", Assert.Single(await MembershipsAsync(admin.ObjectId)).RevokedReason);
    }

    [Fact]
    public async Task PartnerStaff_AndHomeTenantMembers_AreNotEvaluated()
    {
        var org = await SeedCustomerAsync();
        var homeMember = TestUser.Customer(); // partner's own tenant, assigned by hand, no wids
        await _factory.WithDbAsync(async db =>
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = org.Id, UserObjectId = homeMember.ObjectId, Role = OrganizationRole.CustomerUser });
            return await db.SaveChangesAsync();
        });
        var op = _factory.CreateClientAs(TestUser.Operator());

        var opMe = await op.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var opOrg = await op.GetAsync($"/api/v1/organizations/{org.Id}");
        var memberMe = await MeAsync(homeMember);

        Assert.Null(opMe!.Access);
        Assert.True(opMe.IsPartnerStaff);
        Assert.Equal(HttpStatusCode.OK, opOrg.StatusCode);
        Assert.Null(memberMe!.Access);
        Assert.Equal([(org.Id, OrganizationRole.CustomerUser)], memberMe.Organizations.Select(o => (o.Id, o.Role)));
        Assert.False(Assert.Single(await MembershipsAsync(homeMember.ObjectId)).IsDeleted);
    }

    [Fact]
    public async Task Console_ListsMembersReadOnly_WithOriginLastSessionAndRevocations()
    {
        var org = await SeedCustomerAsync();
        var admin = TestUser.FromCustomerTenant(_tenant);
        var former = TestUser.FromCustomerTenant(_tenant);
        await MeAsync(admin);
        await MeAsync(former);
        await MeAsync(former with { Wids = TestUser.MemberWids });

        var members = await _factory.CreateClientAs(TestUser.Operator()).GetFromJsonAsync<List<MemberDto>>($"/api/v1/organizations/{org.Id}/members", Json);
        var byCustomer = await _factory.CreateClientAs(admin).GetAsync($"/api/v1/organizations/{org.Id}/members");

        Assert.Equal(2, members!.Count);
        var active = members.Single(m => m.UserObjectId == admin.ObjectId);
        var revoked = members.Single(m => m.UserObjectId == former.ObjectId);
        Assert.Equal((true, MembershipOrigin.AutoGlobalAdmin, (bool?)true, "test.user@example.test"), (active.Active, active.Origin, active.IsGlobalAdmin, active.Email));
        Assert.NotNull(active.LastSignInAt);
        Assert.Equal((false, "NotGlobalAdmin", (bool?)false), (revoked.Active, revoked.RevokedReason, revoked.IsGlobalAdmin));
        Assert.NotNull(revoked.RevokedAt);
        Assert.Equal(HttpStatusCode.Forbidden, byCustomer.StatusCode);
    }

    [Theory]
    [InlineData("active", true)]
    [InlineData("expired", false)]
    public async Task RequireActiveGdap_AdmitsOnlyCustomersWithAnActiveRelationship(string status, bool granted)
    {
        using var factory = new ApiFactory
        {
            Settings =
            {
                ["CustomerAccess:DecisionCacheSeconds"] = "0",
                ["CustomerAccess:RequireActiveGdap"] = "true",
                ["Gdap:Enabled"] = "true",
            },
        };
        var tenant = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.Organizations.Add(new Organization { Name = "GDAP " + status, CountryCode = "GT", PartnerCenterTenantId = tenant });
            var now = DateTimeOffset.UtcNow;
            var read = new GdapRead { StartedAt = now.AddMinutes(-5), CompletedAt = now.AddMinutes(-4), Succeeded = true, RelationshipsRead = 1, CustomersRead = 1 };
            db.GdapReads.Add(read);
            db.GdapRelationships.Add(new GdapRelationship
            {
                GraphId = Guid.NewGuid().ToString(),
                CustomerTenantId = tenant,
                Status = status,
                EndsAt = status == "active" ? now.AddDays(300) : now.AddDays(-1),
                LastSyncedAt = now,
                LastReadId = read.Id,
            });
            return await db.SaveChangesAsync();
        });

        var me = await factory.CreateClientAs(TestUser.FromCustomerTenant(tenant)).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.Equal(granted, me!.Access!.Granted);
        Assert.Equal(granted ? CustomerAccessReason.Granted : CustomerAccessReason.GdapInactive, me.Access.Reason);
        Assert.Equal(granted ? 1 : 0, me.Organizations.Count);
    }

    [Fact]
    public async Task RequireActiveGdap_WithoutAnyRead_FailsClosed()
    {
        using var factory = new ApiFactory
        {
            Settings = { ["CustomerAccess:RequireActiveGdap"] = "true", ["Gdap:Enabled"] = "true" },
        };
        var tenant = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.Organizations.Add(new Organization { Name = "Sin lectura GDAP", CountryCode = "GT", PartnerCenterTenantId = tenant });
            return await db.SaveChangesAsync();
        });

        var me = await factory.CreateClientAs(TestUser.FromCustomerTenant(tenant)).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.Equal(CustomerAccessReason.GdapInactive, me!.Access!.Reason);
    }

    [Fact]
    public async Task RequireActiveGdap_IsIgnored_WhileTheGdapReadIsOff()
    {
        using var factory = new ApiFactory { Settings = { ["CustomerAccess:RequireActiveGdap"] = "true" } };
        var tenant = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.Organizations.Add(new Organization { Name = "GDAP apagado", CountryCode = "GT", PartnerCenterTenantId = tenant });
            return await db.SaveChangesAsync();
        });

        var me = await factory.CreateClientAs(TestUser.FromCustomerTenant(tenant)).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.True(me!.Access!.Granted);
    }

    [Fact]
    public async Task SeededGdap_DoesNotMatter_WhenTheOptionIsOff()
    {
        await SeedCustomerAsync();
        await SeedGdapAsync(_tenant, "expired");

        Assert.True((await MeAsync(TestUser.FromCustomerTenant(_tenant)))!.Access!.Granted);
    }

    [Theory]
    [InlineData(false, OrganizationStatus.Active, true, true, false, false, CustomerAccessReason.TenantNotCustomer)]
    [InlineData(true, OrganizationStatus.Suspended, true, true, false, false, CustomerAccessReason.OrganizationSuspended)]
    [InlineData(true, OrganizationStatus.Active, false, false, false, false, CustomerAccessReason.WidsMissing)]
    [InlineData(true, OrganizationStatus.Active, true, false, false, false, CustomerAccessReason.NotGlobalAdmin)]
    [InlineData(true, OrganizationStatus.Active, true, true, true, false, CustomerAccessReason.GdapInactive)]
    [InlineData(true, OrganizationStatus.Active, true, true, true, true, CustomerAccessReason.Granted)]
    [InlineData(true, OrganizationStatus.Active, true, true, false, false, CustomerAccessReason.Granted)]
    public void Rule_EvaluatesInOrder(bool customer, OrganizationStatus status, bool hasWids, bool admin, bool requireGdap, bool gdapActive,
        CustomerAccessReason expected)
    {
        var org = customer ? new Organization { Name = "X", CountryCode = "GT", Status = status } : null;

        Assert.Equal(expected, CustomerAccessRule.Evaluate(org, hasWids, admin, requireGdap, gdapActive));
    }

    [Fact]
    public void GlobalAdmin_IsReadFromWids_CaseInsensitive()
    {
        var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new("wids", TestUser.UserRoleTemplate), new("wids", CustomerAccessRule.GlobalAdministratorRoleTemplateId.ToUpperInvariant())], "Test"));
        var member = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("wids", TestUser.UserRoleTemplate)], "Test"));

        Assert.True(CustomerAccessRule.IsGlobalAdmin(principal));
        Assert.False(CustomerAccessRule.IsGlobalAdmin(member));
        Assert.True(CustomerAccessRule.HasWids(member));
        Assert.False(CustomerAccessRule.HasWids(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity())));
    }
}
