using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CspCommerce.Api.Tests;

/// <summary>
/// ACCESS-AUTO-02: the real Entra JWT bearer pipeline (not the test scheme). A token rejected before the access rule runs
/// (tenant not synced, expired, v1…) answers 401 ProblemDetails with a code and the token's tenant, so the portal shows
/// the access screen with the reason instead of «No se pudo cargar tu perfil»; partner staff enter the console whatever
/// CUSTOMER_SELF_SERVICE says.
/// </summary>
public sealed class EntraTokenRejectionTests : IDisposable
{
    private const string Instance = "https://login.microsoftonline.com";
    private const string Audience = "api://cspch-tests";
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("access-auto-02-test-signing-key-0123456789abcdef"));
    private static readonly Guid Home = Guid.Parse(TestUser.HomeTenantId);

    private readonly List<IDisposable> _hosts = [];
    private readonly Guid _customerTenant = Guid.NewGuid();

    public void Dispose() => Enumerable.Reverse(_hosts).ToList().ForEach(h => h.Dispose());

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(bool allowCustomerTenants)
    {
        var factory = new ApiFactory
        {
            UseTestAuthentication = false,
            Settings =
            {
                ["Authentication:EntraId:AllowCustomerTenants"] = allowCustomerTenants ? "true" : "false",
                ["CustomerAccess:DecisionCacheSeconds"] = "0",
            },
        };
        _hosts.Add(factory);
        var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                // Same handler, issuer validator and events as production; only the signing key is local (no metadata fetch).
                o.ConfigurationManager = null;
                o.TokenValidationParameters.IssuerSigningKey = Key;
            })));
        _hosts.Add(host);
        return host;
    }

    private static string Token(Guid tenant, string? issuer = null, DateTime? expires = null, string[]? roles = null, string[]? wids = null)
    {
        // ACCESS-AUTO-03: every access token carries the delegated scope (an ID token would not).
        var claims = new List<Claim> { new("oid", Guid.NewGuid().ToString()), new("tid", tenant.ToString()), new("name", "Ada"), new("preferred_username", "ada@contoso.test"), new("scp", "access_as_user") };
        claims.AddRange((roles ?? []).Select(r => new Claim("roles", r)));
        claims.AddRange((wids ?? []).Select(w => new Claim("wids", w)));
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer ?? $"{Instance}/{tenant}/v2.0",
            Audience = Audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = (expires ?? now.AddHours(1)) < now ? now.AddHours(-2) : now.AddMinutes(-1),
            IssuedAt = (expires ?? now.AddHours(1)) < now ? now.AddHours(-2) : now.AddMinutes(-1),
            Expires = expires ?? now.AddHours(1),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });
    }

    private static HttpClient Client(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string? token)
    {
        var client = host.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return client;
    }

    private static async Task<(string? Code, string? Tenant)> ProblemAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Json);
        return (problem!.Extensions.TryGetValue("code", out var c) ? c?.ToString() : null,
            problem.Extensions.TryGetValue("tenantId", out var t) ? t?.ToString() : null);
    }

    private static async Task<Organization> SeedCustomerAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, Guid tenant)
    {
        // Seeded like ApiFactory.WithDbAsync: as the system actor, outside any request. The request-scoped context has no
        // caller here (anonymous), so on PostgreSQL Row-Level Security rightly refuses its INSERT (42501) (API-PG-01).
        using var scope = host.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.DbContextOptions<CspCommerce.Api.Persistence.AppDbContext>>();
        await using var db = new CspCommerce.Api.Persistence.AppDbContext(options, new SystemActor(), TimeProvider.System);
        var org = new Organization { Name = "Contoso", CountryCode = "GT", PartnerCenterTenantId = tenant, Status = OrganizationStatus.Active };
        db.Organizations.Add(org);
        await db.SaveChangesAsync();
        // What the background refresher does after a customer sync (it reads as the system actor).
        host.Services.GetRequiredService<CustomerTenantDirectory>().Replace([tenant]);
        return org;
    }

    [Fact]
    public async Task CustomerTenant_NotSynced_Gets401_WithTenantNotCustomer_AndItsTenant_NotABareChallenge()
    {
        var host = Host(allowCustomerTenants: true);

        var response = await Client(host, Token(_customerTenant, wids: TestUser.GlobalAdminWids)).GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(("TenantNotCustomer", _customerTenant.ToString()), await ProblemAsync(response));
        Assert.Contains("invalid_token", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomerTenant_WhileSelfServiceIsOff_Gets401_CustomerTenantsDisabled()
    {
        var host = Host(allowCustomerTenants: false);
        await SeedCustomerAsync(host, _customerTenant);

        var response = await Client(host, Token(_customerTenant, wids: TestUser.GlobalAdminWids)).GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(("CustomerTenantsDisabled", _customerTenant.ToString()), await ProblemAsync(response));
    }

    [Fact]
    public async Task SyncedCustomer_GlobalAdmin_EntersThroughTheRealBearerPipeline()
    {
        var host = Host(allowCustomerTenants: true);
        await SeedCustomerAsync(host, _customerTenant);

        var me = await Client(host, Token(_customerTenant, wids: TestUser.GlobalAdminWids)).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.Equal((true, CustomerAccessReason.Granted, 1), (me!.Access!.Granted, me.Access.Reason, me.Organizations.Count));
        Assert.False(me.IsPartnerStaff);
    }

    [Fact]
    public async Task SyncedCustomer_NonAdmin_Gets200_WithTheReason_NotA401()
    {
        var host = Host(allowCustomerTenants: true);
        await SeedCustomerAsync(host, _customerTenant);

        var me = await Client(host, Token(_customerTenant, wids: TestUser.MemberWids)).GetFromJsonAsync<MeDto>("/api/v1/me", Json);

        Assert.Equal((false, CustomerAccessReason.NotGlobalAdmin), (me!.Access!.Granted, me.Access.Reason));
    }

    [Theory]
    [InlineData("expired", "TokenExpired")]
    [InlineData("v1", "TokenVersionUnsupported")]
    [InlineData("foreign-host", "TokenInvalid")]
    public async Task OtherRejections_HaveTheirOwnCode(string kind, string code)
    {
        var host = Host(allowCustomerTenants: true);
        var token = kind switch
        {
            "expired" => Token(Home, expires: DateTime.UtcNow.AddHours(-1), roles: [PartnerRoles.PlatformAdmin]),
            "v1" => Token(_customerTenant, issuer: $"https://sts.windows.net/{_customerTenant}/"),
            _ => Token(_customerTenant, issuer: $"https://evil.example.test/{_customerTenant}/v2.0"),
        };

        var response = await Client(host, token).GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(code, (await ProblemAsync(response)).Code);
    }

    [Fact]
    public async Task NoToken_Gets401_TokenMissing()
    {
        var response = await Client(Host(allowCustomerTenants: true), null).GetAsync("/api/v1/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("TokenMissing", (await ProblemAsync(response)).Code);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.ToString());
    }

    [Theory]
    [InlineData(true, PartnerRoles.PlatformAdmin)]
    [InlineData(false, PartnerRoles.PlatformAdmin)]
    [InlineData(true, PartnerRoles.PartnerOperator)]
    [InlineData(false, PartnerRoles.FinanceAnalyst)]
    public async Task PartnerStaff_EnterTheConsole_WhateverCustomerSelfServiceSays(bool allowCustomerTenants, string role)
    {
        var host = Host(allowCustomerTenants);
        var org = await SeedCustomerAsync(host, _customerTenant);
        // Partner staff are never evaluated by the Global Administrator rule: no wids at all.
        var client = Client(host, Token(Home, roles: [role]));

        var me = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var members = await client.GetAsync($"/api/v1/organizations/{org.Id}/members");

        Assert.Equal((true, true, (CustomerAccessDto?)null), (me!.IsPartnerStaff, me.IsHomeTenant, me.Access));
        Assert.Equal([role], me.PartnerRoles);
        Assert.Equal(role == PartnerRoles.FinanceAnalyst ? HttpStatusCode.Forbidden : HttpStatusCode.OK, members.StatusCode);
    }

    [Fact]
    public async Task CustomerGlobalAdmin_WithPartnerRolesInItsToken_NeverReachesTheConsole()
    {
        var host = Host(allowCustomerTenants: true);
        var org = await SeedCustomerAsync(host, _customerTenant);
        // A customer admin can assign itself "PlatformAdmin" on the enterprise app of its own tenant: ignored.
        var client = Client(host, Token(_customerTenant, roles: [PartnerRoles.PlatformAdmin], wids: TestUser.GlobalAdminWids));

        var me = await client.GetFromJsonAsync<MeDto>("/api/v1/me", Json);
        var members = await client.GetAsync($"/api/v1/organizations/{org.Id}/members");

        Assert.False(me!.IsPartnerStaff);
        Assert.Empty(me.PartnerRoles);
        Assert.Equal(HttpStatusCode.Forbidden, members.StatusCode);
    }

    [Fact]
    public void Classify_ReadsTheTenant_WithoutTrustingTheToken_AndToleratesGarbage()
    {
        var options = new EntraIdOptions { Instance = Instance + "/", TenantId = TestUser.HomeTenantId, Audience = Audience, AllowCustomerTenants = true };

        Assert.Equal((EntraTokenRejection.TokenInvalid, (Guid?)null, (string?)null), EntraTokenRejection.Classify(new SecurityTokenException(), "not-a-jwt", options));
        Assert.Equal(EntraTokenRejection.TokenMissing, EntraTokenRejection.Classify(null, null, options).Code);
        Assert.Equal(EntraTokenRejection.TokenExpired,
            EntraTokenRejection.Classify(new AggregateException(new SecurityTokenExpiredException()), Token(Home), options).Code);
        Assert.Equal((EntraTokenRejection.TenantNotCustomer, _customerTenant),
            EntraTokenRejection.Classify(new SecurityTokenInvalidIssuerException(), Token(_customerTenant), options) is var r ? (r.Code, r.TenantId) : default);
    }
}
