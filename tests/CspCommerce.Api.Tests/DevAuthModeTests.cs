using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace CspCommerce.Api.Tests;

/// <summary>Simulated sign-in (Auth:Mode=Dev) and development seed: usable locally and in tests, impossible elsewhere (Diagnóstico 8).</summary>
public sealed class DevAuthModeTests
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration Mode(string? mode) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [AuthModes.Section] = mode }).Build();

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("Test")]
    public void DevMode_IsAllowed_InDevelopmentAndTest(string environment) =>
        Assert.Equal(AuthModes.Dev, AuthModes.Resolve(Mode("Dev"), new Env(environment)));

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("dev")]
    [InlineData("")]
    public void DevMode_FailsClosed_InAnyOtherEnvironment(string environment)
    {
        var error = Assert.Throws<InvalidOperationException>(() => AuthModes.Resolve(Mode("Dev"), new Env(environment)));
        Assert.Contains("Auth:Mode=Dev", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Entra")]
    public void EntraIsTheDefault(string? mode) =>
        Assert.Equal(AuthModes.Entra, AuthModes.Resolve(Mode(mode), new Env("Production")));

    [Fact]
    public void UnknownMode_FailsAtStartup() =>
        Assert.Throws<InvalidOperationException>(() => AuthModes.Resolve(Mode("None"), new Env("Development")));

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void ApiRefusesToStart_WithDevModeOutsideDevelopment(string environment)
    {
        using var factory = new ApiFactory
        {
            EnvironmentName = environment,
            UseTestAuthentication = false,
            Settings = { [AuthModes.Section] = AuthModes.Dev },
        };

        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("Auth:Mode=Dev", Flatten(error));
    }

    [Fact]
    public async Task DevMode_EmitsEntraClaims_ForTheChosenUser()
    {
        using var factory = new ApiFactory { UseTestAuthentication = false, Settings = { [AuthModes.Section] = AuthModes.Dev } };
        var client = factory.CreateClient();
        await factory.WithDbAsync(db => DevDataSeeder.SeedAsync(db, DateTimeOffset.UtcNow));

        var users = await client.GetFromJsonAsync<List<DevUserDto>>("/api/v1/dev/users", Json);
        Assert.Contains(users!, u => u.Key == DevUsers.CustomerUser.Key && !u.IsPartner);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev.partner-admin");
        var admin = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal(DevUsers.PartnerAdmin.ObjectId, admin!.ObjectId);
        Assert.True(admin.IsHomeTenant);
        Assert.True(admin.IsPartnerStaff);
        Assert.Equal([PartnerRoles.PlatformAdmin], admin.PartnerRoles);

        // Customers carry their own tenant, so partner-only endpoints stay closed exactly as with Entra tokens.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev.customer-admin");
        var carla = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal(DevUsers.CustomerTenantId, carla!.TenantId);
        Assert.False(carla.IsPartnerStaff);
        Assert.Equal(OrganizationRole.CustomerAdmin, Assert.Single(carla.Organizations).Role);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/orders")).StatusCode);

        // ACCESS-AUTO-01: the simulated wids claim drives the automatic rule like Entra does.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev.customer-user");
        var buyer = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal((false, CustomerAccessReason.NotGlobalAdmin), (buyer!.Access!.Granted, buyer.Access.Reason));
        Assert.Empty(buyer.Organizations);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "dev.customer-new");
        var nora = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        Assert.Equal([DevDataSeeder.DemoOrganizationId], nora!.Organizations.Select(o => o.Id));
    }

    [Theory]
    [InlineData("Bearer", "dev.nobody")]
    [InlineData("Bearer", "eyJhbGciOiJub25lIn0.e30.")]
    public async Task DevMode_RejectsUnknownUsersAndRealTokens(string scheme, string token)
    {
        using var factory = new ApiFactory { UseTestAuthentication = false, Settings = { [AuthModes.Section] = AuthModes.Dev } };
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(scheme, token);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task EntraMode_DoesNotExposeDevUsers()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClientAs(TestUser.Admin());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/dev/users")).StatusCode);
    }

    [Fact]
    public async Task Seed_CreatesDemoData_Once()
    {
        using var factory = new ApiFactory();
        _ = factory.CreateClient();
        var now = DateTimeOffset.UtcNow;

        Assert.True(await factory.WithDbAsync(db => DevDataSeeder.SeedAsync(db, now)));
        Assert.False(await factory.WithDbAsync(db => DevDataSeeder.SeedAsync(db, now)));

        var (members, subs, published) = await factory.WithDbAsync(async db => (
            await db.OrganizationMemberships.Where(m => m.OrganizationId == DevDataSeeder.DemoOrganizationId).ToListAsync(),
            await db.CustomerSubscriptions.Where(s => s.OrganizationId == DevDataSeeder.DemoOrganizationId).ToListAsync(),
            await db.CatalogItems.CountAsync(i => i.IsPublished)));
        Assert.Contains(members, m => m.UserObjectId == DevUsers.CustomerAdmin.ObjectId && m.Role == OrganizationRole.CustomerAdmin);
        // ACCESS-AUTO-01: nobody else is seeded; Nora enters automatically as Global Administrator, Bruno never does.
        Assert.DoesNotContain(members, m => m.UserObjectId == DevUsers.CustomerUser.ObjectId);
        Assert.DoesNotContain(members, m => m.UserObjectId == DevUsers.NewCustomerUser.ObjectId);
        Assert.Contains(subs, s => s.CancellationAllowedUntilDate > now);
        Assert.Contains(subs, s => s.CancellationAllowedUntilDate < now);
        Assert.True(published >= 5);
    }

    [Fact]
    public async Task Seed_NeverRuns_OutsideDevelopment()
    {
        using var factory = new ApiFactory { Settings = { ["Database:SeedDevData"] = "true" } };
        _ = factory.CreateClient();

        Assert.False(await factory.WithDbAsync(db => db.Organizations.IgnoreQueryFilters().AnyAsync(o => o.Id == DevDataSeeder.DemoOrganizationId)));
    }

    [Fact]
    public async Task PartnerCenterTokenProvider_NeedsCredentials_OnlyWhenATokenIsRequested()
    {
        // Local development has no Partner Center credentials: building the client (any cart line) must still work.
        var provider = new CspCommerce.Api.PartnerCenter.AzureIdentityTokenProvider(
            Microsoft.Extensions.Options.Options.Create(new CspCommerce.Api.PartnerCenter.PartnerCenterOptions()));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await provider.GetTokenAsync(CancellationToken.None));
    }

    private static string Flatten(Exception e) => e.InnerException is null ? e.Message : $"{e.Message} | {Flatten(e.InnerException)}";
}
