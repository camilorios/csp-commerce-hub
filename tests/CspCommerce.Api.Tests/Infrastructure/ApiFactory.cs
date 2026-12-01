using System.Security.Claims;
using System.Text.Encodings.Web;
using CspCommerce.Api.Domain;
using CspCommerce.Api.PartnerCenter;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Tests.Infrastructure;

/// <summary>
/// Hosts the API with a fake authentication scheme. Uses a temporary SQLite file by default (one per host, so the
/// background worker and requests get independent connections);
/// set CSPCH_TEST_POSTGRES to a connection string to run against PostgreSQL with real migrations (CI).
/// On PostgreSQL the migrations run as the server user (the table owner, like the migration job) and the API connects as
/// <see cref="ApplicationRole"/>, a DML-only role that Row-Level Security applies to, as in production (Diagnóstico BE-03).
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private static readonly string? PostgresServer = Environment.GetEnvironmentVariable("CSPCH_TEST_POSTGRES");

    // One database per host: test classes run in parallel and each one migrates from scratch.
    private readonly string? _postgresConnectionString = PostgresServer is null
        ? null
        : new Npgsql.NpgsqlConnectionStringBuilder(PostgresServer) { Database = $"cspch_test_{Guid.NewGuid():N}" }.ToString();

    /// <summary>Non-owner, DML-only role the API uses on PostgreSQL, so the RLS policies are in force for every test.</summary>
    public const string ApplicationRole = "cspch_test_app";
    public const string ApplicationRolePassword = "ci-only-app-password";

    private readonly string? _applicationConnectionString;
    private readonly string? _sqliteConnectionString;
    private readonly string? _sqlitePath;

    public FakePartnerCenter PartnerCenter { get; } = new();

    /// <summary>LEARN-01: simulated public Microsoft Learn catalog API.</summary>
    public FakeLearnCatalog LearnCatalog { get; } = new();
    /// <summary>GDAP-01: simulated Microsoft Graph delegatedAdminRelationships.</summary>
    public FakeGdapGraph GdapGraph { get; } = new();

    /// <summary>LICENSE-INSIGHT-01: simulated Microsoft Graph of the customer tenants (reports, users, licenses).</summary>
    public FakeLicenseGraph LicenseGraph { get; } = new();

    public FakeLicenseInsightTokenProvider LicenseTokens { get; } = new();

    /// <summary>NOTIFY-EMAIL-01: the email service (ACS) is always simulated: it records what would be sent.</summary>
    public FakeEmailTransport Email { get; } = new();

    /// <summary>Optional Marketplace:LocalCurrency; default is USD only (Guatemala).</summary>
    public string? LocalCurrency { get; init; }

    /// <summary>Extra configuration for a specific test host (e.g. Partner Center write mode).</summary>
    public Dictionary<string, string> Settings { get; init; } = [];
    public RecordingRetryDelay RetryDelay { get; } = new();

    /// <summary>Optional clock for tests of scheduled work (e.g. the monthly billing import).</summary>
    public TimeProvider? Clock { get; init; }

    /// <summary>Host environment; "Testing" unless a test checks environment-specific behaviour.</summary>
    public string EnvironmentName { get; init; } = "Testing";

    /// <summary>When false, the app's own authentication (Entra or Auth:Mode=Dev) is used instead of the test scheme.</summary>
    public bool UseTestAuthentication { get; init; } = true;

    public ApiFactory()
    {
        if (_postgresConnectionString is not null)
        {
            _applicationConnectionString = new Npgsql.NpgsqlConnectionStringBuilder(_postgresConnectionString)
            {
                Username = ApplicationRole,
                Password = ApplicationRolePassword,
            }.ToString();
        }
        if (_postgresConnectionString is null)
        {
            _sqlitePath = Path.Combine(Path.GetTempPath(), $"cspch-test-{Guid.NewGuid():N}.db");
            _sqliteConnectionString = new SqliteConnectionStringBuilder { DataSource = _sqlitePath, Pooling = false, DefaultTimeout = 30 }.ToString();
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);
        builder.UseSetting("Authentication:EntraId:TenantId", "00000000-0000-0000-0000-000000000001");
        builder.UseSetting("Authentication:EntraId:Audience", "api://cspch-tests");
        builder.UseSetting("RateLimiting:PermitPerMinute", "10000");
        builder.UseSetting("PartnerCenter:Enabled", "true");
        builder.UseSetting("PartnerCenter:TenantId", "00000000-0000-0000-0000-000000000001");
        builder.UseSetting("PartnerCenter:ClientId", "00000000-0000-0000-0000-000000000002");
        builder.UseSetting("PartnerCenter:CustomerPageSize", "2");
        builder.UseSetting("Marketplace:LocalCurrency", LocalCurrency ?? "");
        builder.UseSetting("Billing:Enabled", "true");
        builder.UseSetting("Billing:GraphBaseUrl", "https://graph.test/v1.0/");
        builder.UseSetting("Billing:PollInterval", "00:00:00");
        // LEARN-01: no background read of Microsoft Learn; the tests that cover it refresh explicitly.
        builder.UseSetting("Learning:Enabled", "false");
        builder.UseSetting("Gdap:GraphBaseUrl", "https://graph.test/v1.0/");
        builder.UseSetting("LicenseInsight:GraphBaseUrl", "https://graph.test/v1.0/");
        builder.UseSetting("LicenseInsight:GraphBetaBaseUrl", "https://graph.test/beta/");
        // Tests drive the notification outbox explicitly (NotificationDispatcher.ProcessDueAsync).
        builder.UseSetting("Notifications:Worker:Enabled", "false");
        // SYNC-ONLINE-01: the periodic sync and the pending reconciler are driven explicitly by the tests that cover them.
        builder.UseSetting("PartnerCenter:OnlineSync:SubscriptionIntervalMinutes", "0");
        builder.UseSetting("PartnerCenter:OnlineSync:CustomersIntervalHours", "0");
        builder.UseSetting("PartnerCenter:OnlineSync:ProductsIntervalHours", "0");
        builder.UseSetting("PartnerCenter:OnlineSync:CatalogIntervalHours", "0");
        builder.UseSetting("PartnerCenter:OnlineSync:PendingReconcilerEnabled", "false");
        // PLAN-TAGS-01: no per-customer tag reads unless a test turns them on (they would add GETs other tests count).
        builder.UseSetting("PartnerCenter:CustomerTagsReadParallelism", "0");
        // HOME-01: never read Microsoft's public status feeds from tests.
        builder.UseSetting("ServiceStatus:Enabled", "false");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            if (UseTestAuthentication)
            {
                services.AddAuthentication(TestAuthHandler.Scheme)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.Scheme, _ => { });
                services.PostConfigure<AuthenticationOptions>(o =>
                {
                    o.DefaultAuthenticateScheme = TestAuthHandler.Scheme;
                    o.DefaultChallengeScheme = TestAuthHandler.Scheme;
                });
            }

            if (Clock is not null)
            {
                services.AddSingleton(Clock);
            }

            // Partner Center is always simulated in tests: no network, no real credentials.
            services.AddSingleton<IPartnerCenterTokenProvider, FakeTokenProvider>();
            services.AddSingleton<IRetryDelay>(RetryDelay);
            services.AddHttpClient(PartnerCenterClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => PartnerCenter);
            // Microsoft Graph billing and its SAS blobs are simulated by the same fake.
            services.AddSingleton<CspCommerce.Api.Billing.IGraphTokenProvider, FakeGraphTokenProvider>();
            services.AddHttpClient(CspCommerce.Api.Billing.GraphBillingClient.GraphClient).ConfigurePrimaryHttpMessageHandler(() => PartnerCenter);
            services.AddHttpClient(CspCommerce.Api.Billing.GraphBillingClient.BlobClient).ConfigurePrimaryHttpMessageHandler(() => PartnerCenter);
            services.AddHttpClient(CspCommerce.Api.Learning.LearnCatalogReader.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => LearnCatalog);
            services.AddHttpClient(CspCommerce.Api.Gdap.GdapGraphClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => GdapGraph);
            services.AddSingleton<CspCommerce.Api.LicenseInsight.ILicenseInsightTokenProvider>(LicenseTokens);
            services.AddHttpClient(CspCommerce.Api.LicenseInsight.LicenseUsageClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => LicenseGraph);
            services.AddHttpClient(CspCommerce.Api.LicenseInsight.LicenseUsageClient.BetaHttpClientName).ConfigurePrimaryHttpMessageHandler(() => LicenseGraph);
            services.AddSingleton<CspCommerce.Api.Notifications.IEmailTransport>(Email);

            foreach (var descriptor in services.Where(d =>
                         d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                         d.ServiceType == typeof(DbContextOptions) ||
                         (d.ServiceType.IsGenericType && d.ServiceType.GenericTypeArguments.Contains(typeof(AppDbContext)) &&
                          d.ServiceType.Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal))).ToList())
            {
                services.Remove(descriptor);
            }

            // The app registers an Entra-aware NpgsqlDataSource; EF would pick it up from DI instead of the test database.
            foreach (var descriptor in services.Where(d => d.ServiceType == typeof(Npgsql.NpgsqlDataSource)).ToList())
            {
                services.Remove(descriptor);
            }

            services.AddDbContext<AppDbContext>(o =>
            {
                if (_sqliteConnectionString is not null)
                {
                    o.UseSqlite(_sqliteConnectionString);
                }
                else
                {
                    o.UseNpgsql(_applicationConnectionString);
                }
            });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        // PROV-AVAIL-01: by default Partner Center offers exactly what the catalog maps (its availabilities are current).
        PartnerCenter.AvailabilityFallback ??= (productId, skuId) =>
        {
            using var lookupScope = host.Services.CreateScope();
            var lookupDb = lookupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            return lookupDb.CatalogItems.IgnoreQueryFilters().AsNoTracking()
                .Where(i => i.PartnerCenterProductId == productId && i.PartnerCenterSkuId == skuId && i.PartnerCenterAvailabilityId != null)
                .ToList()
                .Where(i => !PartnerCenter.RetiredAvailabilities.ContainsKey(i.PartnerCenterAvailabilityId!))
                .GroupBy(i => i.PartnerCenterAvailabilityId!)
                .Select(g => new PcAvailability(g.Key, $"{productId}:{skuId}:{g.Key}", true,
                    g.Select(i => new PcTerm(i.TermDuration, i.BillingCycle, null)).ToList()))
                .ToList();
        };
        if (_sqliteConnectionString is not null)
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        }
        else
        {
            // Validates the committed migrations against a real PostgreSQL server, as the owner (like the migration job).
            // Each factory has its own fresh database; derived hosts (WithWebHostBuilder) share it, so never drop here.
            using var owner = OwnerDbContext();
            owner.Database.Migrate();
            GrantApplicationRole(owner);
        }
        return host;
    }

    /// <summary>True when the suite runs against PostgreSQL (and therefore with Row-Level Security).</summary>
    public static bool UsesPostgres => PostgresServer is not null;

    /// <summary>Connection string of the owner (migration identity); null on SQLite.</summary>
    public string? OwnerConnectionString => _postgresConnectionString;

    /// <summary>Connection string of the DML-only application role; null on SQLite.</summary>
    public string? ApplicationConnectionString => _applicationConnectionString;

    private AppDbContext OwnerDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_postgresConnectionString).Options, new SystemActor(), TimeProvider.System);

    /// <summary>Creates the cluster-wide application role once and grants it DML only, like MigrateAndGrantAsync.</summary>
    private static void GrantApplicationRole(AppDbContext owner)
    {
#pragma warning disable EF1002 // Constant role name and password, test infrastructure only.
        owner.Database.ExecuteSqlRaw($"DO $$ BEGIN CREATE ROLE {ApplicationRole} LOGIN PASSWORD '{ApplicationRolePassword}'; " +
            "EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL; END $$;");
        owner.Database.ExecuteSqlRaw($"GRANT USAGE ON SCHEMA public TO {ApplicationRole};");
        owner.Database.ExecuteSqlRaw($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {ApplicationRole};");
        owner.Database.ExecuteSqlRaw($"GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO {ApplicationRole};");
#pragma warning restore EF1002
    }

    public HttpClient CreateClientAs(TestUser user)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, user.ObjectId.ToString());
        if (user.Roles.Length > 0)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', user.Roles));
        }
        if (user.TenantId is { } tenant)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.TenantHeader, tenant.ToString());
        }
        if (user.Wids is { } wids)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.WidsHeader, string.Join(',', wids));
        }
        return client;
    }

    /// <summary>Seeds data bypassing tenant filters, as a system actor.</summary>
    public async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        return await action(db);
    }

    /// <summary>Runs an app service against the database as a system actor (e.g. one sync step without the worker).</summary>
    public async Task<T> WithServicesAsync<T>(Func<IServiceProvider, AppDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        await using var db = new AppDbContext(options, new SystemActor(), TimeProvider.System);
        return await action(scope.ServiceProvider, db);
    }

    public async Task<Organization> SeedOrganizationAsync(string name, params (Guid user, OrganizationRole role)[] members)
    {
        return await WithDbAsync(async db =>
        {
            var org = new Organization { Name = name, CountryCode = "CO" };
            org.Memberships.AddRange(members.Select(m => new OrganizationMembership { UserObjectId = m.user, Role = m.role }));
            db.Organizations.Add(org);
            await db.SaveChangesAsync();
            return org;
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (_sqlitePath is not null)
        {
            foreach (var file in new[] { _sqlitePath, _sqlitePath + "-wal", _sqlitePath + "-shm" })
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // Best effort: temp files are harmless if a handle lingers.
                }
            }
        }
        if (disposing && _postgresConnectionString is not null)
        {
            // The host may already be disposed here, so drop the per-host database with a plain connection.
            var target = new Npgsql.NpgsqlConnectionStringBuilder(_postgresConnectionString);
            var admin = new Npgsql.NpgsqlConnectionStringBuilder(_postgresConnectionString) { Database = "postgres", Pooling = false };
            Npgsql.NpgsqlConnection.ClearAllPools();
            using var connection = new Npgsql.NpgsqlConnection(admin.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"DROP DATABASE IF EXISTS \"{target.Database}\" WITH (FORCE)";
            command.ExecuteNonQuery();
        }
    }

}

public sealed record TestUser(Guid ObjectId, params string[] Roles)
{
    /// <summary>Entra tenant (tid claim). Null means the partner's home tenant.</summary>
    public Guid? TenantId { get; init; }

    public const string HomeTenantId = "00000000-0000-0000-0000-000000000001";

    /// <summary>
    /// Entra directory roles (<c>wids</c> claim); null omits the claim. ACCESS-AUTO-01: customer-tenant users only get in
    /// as Global Administrators.
    /// </summary>
    public string[]? Wids { get; init; }

    public const string UserRoleTemplate = "b79fbf4d-3ef9-4689-8143-76b194e85509";
    public static readonly string[] GlobalAdminWids = [UserRoleTemplate, CustomerAccessRule.GlobalAdministratorRoleTemplateId];
    public static readonly string[] MemberWids = [UserRoleTemplate];

    /// <summary>A Global Administrator of a customer tenant (the only kind of customer user the portal admits).</summary>
    public static TestUser FromCustomerTenant(Guid tenantId, params string[] roles) =>
        new(Guid.NewGuid(), roles) { TenantId = tenantId, Wids = GlobalAdminWids };

    /// <summary>A customer-tenant user without the Global Administrator role (or with PIM not activated).</summary>
    public static TestUser NonAdminFromCustomerTenant(Guid tenantId) => new(Guid.NewGuid()) { TenantId = tenantId, Wids = MemberWids };

    public static TestUser Customer() => new(Guid.NewGuid());
    public static TestUser Admin() => new(Guid.NewGuid(), PartnerRoles.PlatformAdmin);
    public static TestUser Operator() => new(Guid.NewGuid(), PartnerRoles.PartnerOperator);
    public static TestUser Finance() => new(Guid.NewGuid(), PartnerRoles.FinanceAnalyst);
}

/// <summary>Authenticates from test headers, emitting the same claim names Entra ID issues (oid, roles).</summary>
public sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "Test";
    public const string UserHeader = "X-Test-User";
    public const string RolesHeader = "X-Test-Roles";
    public const string TenantHeader = "X-Test-Tenant";

    /// <summary>Comma-separated <c>wids</c> values; absent means no wids claim.</summary>
    public const string WidsHeader = "X-Test-Wids";

    /// <summary>Set to omit the tid claim, to test callers without a tenant.</summary>
    public const string NoTenantHeader = "X-Test-No-Tenant";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserHeader, out var oid))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("oid", oid.ToString()), new("name", "Test User"), new("preferred_username", "test.user@example.test") };
        // Like Entra ID, always emit tid (the partner's home tenant unless the test chooses a customer tenant).
        if (!Request.Headers.ContainsKey(NoTenantHeader))
        {
            claims.Add(new Claim("tid", Request.Headers.TryGetValue(TenantHeader, out var tid) ? tid.ToString() : TestUser.HomeTenantId));
        }
        if (Request.Headers.TryGetValue(WidsHeader, out var wids))
        {
            claims.AddRange(wids.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(w => new Claim("wids", w)));
        }
        var roles = Request.Headers[RolesHeader].ToString();
        claims.AddRange(roles.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim("roles", r)));

        var identity = new ClaimsIdentity(claims, Scheme, "name", "roles");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}

public static class HttpClientJson
{
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}
