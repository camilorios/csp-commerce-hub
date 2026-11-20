using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CspCommerce.Api.Tests;

/// <summary>
/// ACCESS-AUTO-03: the strict issuer validator (same rule as portal-soporte's ValidadorEmisor): only
/// <c>https://login.microsoftonline.com/{guid}/v2.0</c> and only when the guid is the token's tid.
/// </summary>
public class EntraIssuerStrictTests
{
    private sealed class Directory(params Guid[] tenants) : ICustomerTenantDirectory
    {
        public bool IsCustomerTenant(Guid tenantId) => tenants.Contains(tenantId);
    }

    private static readonly Guid Customer = Guid.NewGuid();
    private static readonly EntraIdOptions Options = new() { TenantId = TestUser.HomeTenantId, Audience = "api://x", AllowCustomerTenants = true };

    [Theory]
    [InlineData("https://login.microsoftonline.com/{0}/v2.0", true)]
    [InlineData("https://LOGIN.microsoftonline.com/{0}/v2.0", true)]
    [InlineData("http://login.microsoftonline.com/{0}/v2.0", false)]
    [InlineData("https://login.microsoftonline.com:443/{0}/v2.0", false)]
    [InlineData("https://login.microsoftonline.com:8443/{0}/v2.0", false)]
    [InlineData("https://login.microsoftonline.com.evil.test/{0}/v2.0", false)]
    [InlineData("https://evil.test/{0}/v2.0", false)]
    [InlineData("https://user@login.microsoftonline.com/{0}/v2.0", false)]
    [InlineData("https://login.microsoftonline.com/{0}/v2.0/", false)]
    [InlineData("https://login.microsoftonline.com/{0}/v2.0?x=1", false)]
    [InlineData("https://login.microsoftonline.com/{0}/v2.0#x", false)]
    [InlineData("https://login.microsoftonline.com/x/{0}/v2.0", false)]
    [InlineData("https://login.microsoftonline.com/{0}/V2.0", false)]
    [InlineData("https://login.microsoftonline.com/{0}/v1.0", false)]
    [InlineData("https://login.microsoftonline.com/{0}", false)]
    [InlineData("https://login.microsoftonline.com/{{{0}}}/v2.0", false)]
    [InlineData("https://login.microsoftonline.com/./{0}/v2.0", false)]
    [InlineData("https://sts.windows.net/{0}/", false)]
    [InlineData("https://login.microsoftonline.com/organizations/v2.0", false)]
    [InlineData("", false)]
    public void OnlyTheExactV2Form_IsAccepted(string format, bool expected)
    {
        var issuer = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, Customer);

        Assert.Equal(expected, EntraIssuer.TryParseTenant(issuer, Options.Instance, out var tenant));
        Assert.Equal(expected, EntraIssuer.IsAllowed(issuer, Customer.ToString(), Options, new Directory(Customer)));
        if (expected)
        {
            Assert.Equal(Customer, tenant);
        }
    }

    [Fact]
    public void TheIssuerTenant_MustBeTheTokensTid()
    {
        var issuer = $"https://login.microsoftonline.com/{Customer}/v2.0";
        var directory = new Directory(Customer);

        Assert.True(EntraIssuer.IsAllowed(issuer, Customer.ToString().ToUpperInvariant(), Options, directory));
        Assert.False(EntraIssuer.IsAllowed(issuer, Guid.NewGuid().ToString(), Options, directory));
        Assert.False(EntraIssuer.IsAllowed(issuer, null, Options, directory));
        Assert.False(EntraIssuer.IsAllowed(issuer, "not-a-guid", Options, directory));
        // The partner's own issuer with a customer's tid is not the partner.
        Assert.False(EntraIssuer.IsAllowed($"https://login.microsoftonline.com/{TestUser.HomeTenantId}/v2.0", Customer.ToString(), Options, directory));
    }

    [Fact]
    public void UnknownCustomerTenant_PassesOnlyWithTheLiveLookup()
    {
        var unknown = Guid.NewGuid();
        var issuer = $"https://login.microsoftonline.com/{unknown}/v2.0";

        Assert.False(EntraIssuer.IsAllowed(issuer, unknown.ToString(), Options, new Directory()));
        Assert.True(EntraIssuer.IsAllowed(issuer, unknown.ToString(), Options, new Directory(), liveLookup: true));
        var off = new EntraIdOptions { TenantId = TestUser.HomeTenantId, Audience = "api://x", AllowCustomerTenants = false };
        Assert.False(EntraIssuer.IsAllowed(issuer, unknown.ToString(), off, new Directory(), liveLookup: true));
    }

    [Fact]
    public void ValidAudiences_HaveThePrimaryAndTheTransitionalOnes_WithoutBlanks()
    {
        var o = new EntraIdOptions { Audience = "portal-id", AdditionalAudiences = ["legacy-api", "", " ", "PORTAL-ID"] };

        Assert.Equal(["portal-id", "legacy-api"], o.ValidAudiences());
        Assert.Equal(["only"], new EntraIdOptions { Audience = "only" }.ValidAudiences());
    }

    [Fact]
    public void HasScope_ReadsTheSpaceSeparatedScp()
    {
        static ClaimsPrincipal With(params string[] scp) => new(new ClaimsIdentity(scp.Select(s => new Claim("scp", s)), "test"));

        Assert.True(EntraTokenRejection.HasScope(With("openid access_as_user"), "access_as_user"));
        Assert.False(EntraTokenRejection.HasScope(With("access_as_user_x"), "access_as_user"));
        Assert.False(EntraTokenRejection.HasScope(With(), "access_as_user"));
        Assert.True(EntraTokenRejection.HasScope(With(), ""));
    }
}

/// <summary>
/// ACCESS-AUTO-03: a customer tenant that is not an organization yet signs in through the real Entra JWT pipeline and is
/// looked up live in Partner Center (simulated), only when the user is a Global Administrator (a non-administrator is
/// rejected with NotGlobalAdmin/WidsMissing without asking Partner Center): 200 creates its organization (once, audited, first sync queued), 404
/// rejects it with TenantNotCustomer, a failure with PartnerCenterUnavailable (fail closed, not cached); answers are cached.
/// Also: one app (the portal's own audience) with the old API audience accepted while migrating, and ID tokens rejected.
/// </summary>
public sealed class CustomerTenantOnboardingTests : IDisposable
{
    private const string Instance = "https://login.microsoftonline.com";
    private const string Audience = "api://cspch-tests";
    private const string LegacyAudience = "260de6b2-077a-4abb-8605-e4c4fd0f8e98";
    private static readonly System.Text.Json.JsonSerializerOptions Json = HttpClientJson.Options;
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("access-auto-03-test-signing-key-0123456789abcdef"));

    private readonly List<IDisposable> _hosts = [];
    private readonly Guid _tenant = Guid.NewGuid();
    private ApiFactory _factory = null!;

    public void Dispose() => Enumerable.Reverse(_hosts).ToList().ForEach(h => h.Dispose());

    private WebApplicationFactory<Program> Host(Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["Authentication:EntraId:AllowCustomerTenants"] = "true",
            ["CustomerAccess:DecisionCacheSeconds"] = "0",
            ["PartnerCenter:MaxRetries"] = "0",
        };
        foreach (var (k, v) in extra ?? [])
        {
            settings[k] = v;
        }
        _factory = new ApiFactory { UseTestAuthentication = false, Settings = settings };
        _hosts.Add(_factory);
        var host = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.ConfigurationManager = null;
                o.TokenValidationParameters.IssuerSigningKey = Key;
            })));
        _hosts.Add(host);
        return host;
    }

    private static string Token(Guid tenant, string audience = Audience, string? scope = "access_as_user", string[]? wids = null, string[]? roles = null)
    {
        var claims = new List<Claim> { new("oid", Guid.NewGuid().ToString()), new("tid", tenant.ToString()), new("name", "Ada"), new("preferred_username", "ada@contoso.test") };
        if (scope is not null)
        {
            claims.Add(new Claim("scp", scope));
        }
        claims.AddRange((wids ?? TestUser.GlobalAdminWids).Select(w => new Claim("wids", w)));
        claims.AddRange((roles ?? []).Select(r => new Claim("roles", r)));
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = $"{Instance}/{tenant}/v2.0",
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            NotBefore = now.AddMinutes(-1),
            IssuedAt = now.AddMinutes(-1),
            Expires = now.AddHours(1),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });
    }

    private static Task<HttpResponseMessage> MeAsync(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.GetAsync("/api/v1/me");
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Json);
        return problem!.Extensions.TryGetValue("code", out var c) ? c?.ToString() : null;
    }

    private int CustomerLookups(Guid tenant) =>
        _factory.PartnerCenter.Requests.Count(r => r.Method == HttpMethod.Get && r.PathAndQuery.TrimEnd('/').EndsWith($"/customers/{tenant}", StringComparison.OrdinalIgnoreCase));

    private static async Task<T> DbAsync<T>(WebApplicationFactory<Program> host, Func<AppDbContext, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        return await action(db);
    }

    /// <summary>A customer Partner Center knows (the fake answers GET /customers/{id} for listed customers).</summary>
    private void Register(PcCustomer customer)
    {
        _factory.PartnerCenter.Customers.Add(customer with { Id = _tenant.ToString() });
        _factory.PartnerCenter.CustomerById[_tenant.ToString()] = customer;
    }

    private PcCustomer Customer(string? name = "Contoso Ltda", List<string>? tags = null) =>
        new(_tenant.ToString(), new PcCompanyProfile(_tenant.ToString(), "contoso.onmicrosoft.com", name), "reseller", tags);

    [Fact]
    public async Task KnownToPartnerCenter_GlobalAdmin_EntersAtFirstSignIn_OrganizationCreatedOnce_Audited_FirstSyncQueued()
    {
        var host = Host();
        Register(Customer(tags: ["M365 = Enterprise"]));

        var response = await MeAsync(host, Token(_tenant));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await response.Content.ReadFromJsonAsync<MeDto>(Json);
        Assert.Equal((true, CustomerAccessReason.Granted, 1), (me!.Access!.Granted, me.Access.Reason, me.Organizations.Count));

        var orgs = await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().Where(o => o.PartnerCenterTenantId == _tenant).ToListAsync());
        var org = Assert.Single(orgs);
        Assert.Equal(("Contoso Ltda", "GT", OrganizationStatus.Active), (org.Name, org.CountryCode, org.Status));
        Assert.Equal("M365 = Enterprise", org.PartnerCenterTags);
        var audit = await DbAsync(host, db => db.AuditEntries.Where(a => a.Action == CustomerTenantOnboarding.AuditOnboarded && a.EntityId == org.Id).ToListAsync());
        Assert.Equal((_tenant, CustomerTenantOnboarding.AuditReason), (Assert.Single(audit).TenantId, audit[0].Reason));
        var run = await DbAsync(host, db => db.SyncRuns.AsNoTracking().SingleAsync(r => r.OrganizationId == org.Id));
        Assert.Equal((SyncKind.Subscriptions, SyncTrigger.FirstSignIn, org.Id.ToString()), (run.Kind, run.Trigger, run.Scope));

        // Next sign-ins: the tenant is known now, Partner Center is not asked again.
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, Token(_tenant))).StatusCode);
        Assert.Equal(1, CustomerLookups(_tenant));
        Assert.True(host.Services.GetRequiredService<CustomerTenantDirectory>().IsCustomerTenant(_tenant));
    }

    [Fact]
    public async Task UnknownTenant_NonAdmin_IsRejected_NotGlobalAdmin_WithoutAskingPartnerCenter_NorCreatingTheOrganization()
    {
        var host = Host();
        Register(Customer());

        var response = await MeAsync(host, Token(_tenant, wids: TestUser.MemberWids));

        Assert.Equal((HttpStatusCode.Unauthorized, "NotGlobalAdmin"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(0, CustomerLookups(_tenant));
        Assert.Equal(0, await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().CountAsync(o => o.PartnerCenterTenantId == _tenant)));
        Assert.Equal(0, await DbAsync(host, db => db.AuditEntries.CountAsync(a => a.Action == CustomerTenantOnboarding.AuditOnboarded && a.TenantId == _tenant)));
        Assert.False(host.Services.GetRequiredService<CustomerTenantDirectory>().IsCustomerTenant(_tenant));
    }

    [Fact]
    public async Task UnknownTenant_WithoutWids_IsRejected_WidsMissing_WithoutAskingPartnerCenter()
    {
        var host = Host();
        Register(Customer());

        var response = await MeAsync(host, Token(_tenant, wids: []));

        Assert.Equal((HttpStatusCode.Unauthorized, "WidsMissing"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(0, CustomerLookups(_tenant));
        Assert.Equal(0, await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().CountAsync(o => o.PartnerCenterTenantId == _tenant)));
    }

    [Fact]
    public async Task UnknownTenant_NonAdminFirst_ThenGlobalAdmin_TheAdminIsLookedUp_AndCreatesIt_ThenTheNonAdminGetsTheRuleReason()
    {
        var host = Host();
        Register(Customer(name: null));

        var nonAdmin = await MeAsync(host, Token(_tenant, wids: TestUser.MemberWids));
        Assert.Equal("NotGlobalAdmin", await CodeAsync(nonAdmin));

        // The non-administrator's rejection is not cached: the Global Administrator is looked up and brings it in.
        var admin = await MeAsync(host, Token(_tenant));
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Equal(1, CustomerLookups(_tenant));
        // Without a company name the domain names it.
        Assert.Equal("contoso.onmicrosoft.com", await DbAsync(host, db => db.Organizations.Where(o => o.PartnerCenterTenantId == _tenant).Select(o => o.Name).SingleAsync()));

        // Known now: a non-administrator gets the rule's reason from /me, as before ACCESS-AUTO-03.
        var me = await (await MeAsync(host, Token(_tenant, wids: TestUser.MemberWids))).Content.ReadFromJsonAsync<MeDto>(Json);
        Assert.Equal((false, CustomerAccessReason.NotGlobalAdmin), (me!.Access!.Granted, me.Access.Reason));
        Assert.Equal(1, CustomerLookups(_tenant));
    }

    [Fact]
    public async Task NotACustomer_404_Gets401_TenantNotCustomer_AndTheNegativeAnswerIsCached()
    {
        var host = Host();

        var first = await MeAsync(host, Token(_tenant));
        var second = await MeAsync(host, Token(_tenant));

        Assert.Equal((HttpStatusCode.Unauthorized, "TenantNotCustomer"), (first.StatusCode, await CodeAsync(first)));
        Assert.Equal((HttpStatusCode.Unauthorized, "TenantNotCustomer"), (second.StatusCode, await CodeAsync(second)));
        Assert.Equal(1, CustomerLookups(_tenant));
        Assert.Equal(0, await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().CountAsync(o => o.PartnerCenterTenantId == _tenant)));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task PartnerCenterFails_Gets401_PartnerCenterUnavailable_FailClosed_NotCached(HttpStatusCode status)
    {
        var host = Host();
        Register(Customer());
        _factory.PartnerCenter.ScriptedResponses.Enqueue(() => FakePartnerCenter.Error(status, 0, "Upstream error"));

        var failed = await MeAsync(host, Token(_tenant));

        Assert.Equal((HttpStatusCode.Unauthorized, EntraTokenRejection.PartnerCenterUnavailable), (failed.StatusCode, await CodeAsync(failed)));
        Assert.Equal(0, await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().CountAsync(o => o.PartnerCenterTenantId == _tenant)));

        // A failure is not cached: Partner Center back, the next sign-in gets in.
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, Token(_tenant))).StatusCode);
        Assert.Equal(2, CustomerLookups(_tenant));
    }

    [Fact]
    public async Task NetworkError_Or_AnswerForAnotherCustomer_FailClosed()
    {
        var host = Host();
        _factory.PartnerCenter.ScriptedResponses.Enqueue(() => throw new HttpRequestException("connection reset"));

        var network = await MeAsync(host, Token(_tenant));
        Register(Customer() with { Id = Guid.NewGuid().ToString() });
        var wrong = await MeAsync(host, Token(_tenant));

        Assert.Equal(EntraTokenRejection.PartnerCenterUnavailable, await CodeAsync(network));
        Assert.Equal(EntraTokenRejection.PartnerCenterUnavailable, await CodeAsync(wrong));
    }

    [Fact]
    public async Task Timeout_FailsClosed_WithPartnerCenterUnavailable()
    {
        var host = Host(new() { ["CustomerAccess:LiveTenantLookupTimeoutSeconds"] = "1" });
        Register(Customer());
        // A valid answer, but too late: the sign-in does not wait for it.
        _factory.PartnerCenter.ScriptedResponses.Enqueue(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(3));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(Customer(), options: new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            };
        });

        var response = await MeAsync(host, Token(_tenant));

        Assert.Equal(EntraTokenRejection.PartnerCenterUnavailable, await CodeAsync(response));
    }

    [Fact]
    public async Task PartnerCenterDisabled_BehavesAsBefore_NoLookup_TenantNotCustomer()
    {
        var host = Host(new() { ["PartnerCenter:Enabled"] = "false" });
        Register(Customer());

        var response = await MeAsync(host, Token(_tenant));

        Assert.Equal((HttpStatusCode.Unauthorized, "TenantNotCustomer"), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(0, CustomerLookups(_tenant));
    }

    [Fact]
    public async Task LiveLookupTurnedOff_BehavesAsBefore()
    {
        var host = Host(new() { ["CustomerAccess:LiveTenantLookup"] = "false" });
        Register(Customer());

        var response = await MeAsync(host, Token(_tenant));

        Assert.Equal("TenantNotCustomer", await CodeAsync(response));
        Assert.Equal(0, CustomerLookups(_tenant));
    }

    [Fact]
    public async Task ConcurrentFirstSignIns_CreateOneOrganization()
    {
        var host = Host();
        Register(Customer());

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => MeAsync(host, Token(_tenant))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().CountAsync(o => o.PartnerCenterTenantId == _tenant)));
        Assert.Equal(1, await DbAsync(host, db => db.AuditEntries.CountAsync(a => a.Action == CustomerTenantOnboarding.AuditOnboarded && a.TenantId == _tenant)));
    }

    [Fact]
    public async Task OrganizationCreatedElsewhere_DuringTheLookup_IsUsed_NoDuplicate()
    {
        var host = Host();
        Register(Customer());
        Guid otherReplicaOrg = default;
        // Another replica (or a customer sync) creates it while this one is asking Partner Center: the insert loses the race.
        _factory.PartnerCenter.ScriptedResponses.Enqueue(() =>
        {
            otherReplicaOrg = DbAsync(host, async db =>
            {
                var org = new Organization { Name = "Contoso (sync)", CountryCode = "GT", PartnerCenterTenantId = _tenant };
                db.Organizations.Add(org);
                await db.SaveChangesAsync();
                return org.Id;
            }).GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(Customer(), options: new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
            };
        });

        var me = await (await MeAsync(host, Token(_tenant))).Content.ReadFromJsonAsync<MeDto>(Json);

        Assert.Equal(CustomerAccessReason.Granted, me!.Access!.Reason);
        var org = Assert.Single(await DbAsync(host, db => db.Organizations.IgnoreQueryFilters().Where(o => o.PartnerCenterTenantId == _tenant).ToListAsync()));
        Assert.Equal(otherReplicaOrg, org.Id);
        Assert.Equal(0, await DbAsync(host, db => db.AuditEntries.CountAsync(a => a.Action == CustomerTenantOnboarding.AuditOnboarded && a.TenantId == _tenant)));
    }

    [Fact]
    public async Task OrganizationInTheDatabase_ButNotInTheSnapshot_IsKnown_WithoutAskingPartnerCenter()
    {
        var host = Host();
        await DbAsync(host, async db =>
        {
            db.Organizations.Add(new Organization { Name = "Contoso", CountryCode = "GT", PartnerCenterTenantId = _tenant });
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.OK, (await MeAsync(host, Token(_tenant))).StatusCode);
        Assert.Equal(0, CustomerLookups(_tenant));
    }

    [Fact]
    public async Task OrganizationDeletedByThePartner_IsNotBroughtBack()
    {
        var host = Host();
        Register(Customer());
        await DbAsync(host, async db =>
        {
            db.Organizations.Add(new Organization { Name = "Contoso", CountryCode = "GT", PartnerCenterTenantId = _tenant, IsDeleted = true });
            return await db.SaveChangesAsync();
        });

        var response = await MeAsync(host, Token(_tenant));

        Assert.Equal("TenantNotCustomer", await CodeAsync(response));
        Assert.Equal(0, CustomerLookups(_tenant));
    }

    [Fact]
    public async Task IdToken_WithoutScp_IsRejected_TokenScopeMissing()
    {
        var host = Host();

        var response = await MeAsync(host, Token(Guid.Parse(TestUser.HomeTenantId), scope: null, roles: [PartnerRoles.PlatformAdmin]));

        Assert.Equal((HttpStatusCode.Unauthorized, EntraTokenRejection.TokenScopeMissing), (response.StatusCode, await CodeAsync(response)));
    }

    [Fact]
    public async Task SingleApp_LegacyApiAudience_IsAcceptedOnlyWhileConfigured()
    {
        var home = Guid.Parse(TestUser.HomeTenantId);
        var migrating = Host(new() { ["Authentication:EntraId:AdditionalAudiences:0"] = LegacyAudience });
        var migrated = Host();

        Assert.Equal(HttpStatusCode.OK, (await MeAsync(migrating, Token(home, audience: LegacyAudience, roles: [PartnerRoles.PlatformAdmin]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MeAsync(migrating, Token(home, roles: [PartnerRoles.PlatformAdmin]))).StatusCode);
        var rejected = await MeAsync(migrated, Token(home, audience: LegacyAudience, roles: [PartnerRoles.PlatformAdmin]));
        Assert.Equal((HttpStatusCode.Unauthorized, "TokenAudienceInvalid"), (rejected.StatusCode, await CodeAsync(rejected)));
    }

    [Fact]
    public async Task IssuerOfAnotherTenant_ThanTheTokensTid_IsRejected()
    {
        var host = Host();
        Register(Customer());
        var other = Guid.NewGuid();
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = $"{Instance}/{_tenant}/v2.0",
            Audience = Audience,
            Subject = new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString()), new Claim("tid", other.ToString()), new Claim("scp", "access_as_user")]),
            Expires = DateTime.UtcNow.AddHours(1),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });

        var response = await MeAsync(host, token);

        Assert.Equal((HttpStatusCode.Unauthorized, EntraTokenRejection.TokenInvalid), (response.StatusCode, await CodeAsync(response)));
        Assert.Equal(0, CustomerLookups(_tenant) + CustomerLookups(other));
    }
}
