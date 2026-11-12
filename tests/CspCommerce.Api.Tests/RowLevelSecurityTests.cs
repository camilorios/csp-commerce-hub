using System.Reflection;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using CspCommerce.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CspCommerce.Api.Tests;

/// <summary>
/// Diagnóstico BE-03: PostgreSQL Row-Level Security is a second barrier behind the EF query filters. These tests run
/// for real in the CI job with PostgreSQL (CSPCH_TEST_POSTGRES); on SQLite there is no RLS and they return early.
/// </summary>
public class RowLevelSecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private sealed record Caller(Guid? ObjectId, Guid? TenantId, bool IsHomeTenant, bool IsPartnerStaff = false) : ICurrentUser
    {
        public string? CorrelationId => null;
    }

    private static readonly Guid HomeTenant = Guid.Parse(TestUser.HomeTenantId);

    private AppDbContext AsApplication(ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ApplicationConnectionString).Options, user, TimeProvider.System);

    private async Task<(Guid UserA, Organization OrgA, Organization OrgB)> SeedTwoOrganizationsAsync()
    {
        var userA = Guid.NewGuid();
        var orgA = await factory.SeedOrganizationAsync($"RLS A {Guid.NewGuid():N}", (userA, OrganizationRole.CustomerAdmin));
        var orgB = await factory.SeedOrganizationAsync($"RLS B {Guid.NewGuid():N}", (Guid.NewGuid(), OrganizationRole.CustomerAdmin));
        await factory.WithDbAsync(async db =>
        {
            db.Orders.Add(new Order { OrganizationId = orgA.Id, Number = $"RLS-{Guid.NewGuid():N}"[..30] });
            db.Orders.Add(new Order { OrganizationId = orgB.Id, Number = $"RLS-{Guid.NewGuid():N}"[..30] });
            db.QuoteRequests.Add(new QuoteRequest { OrganizationId = orgB.Id, Subject = "Otra organización", Details = "x" });
            return await db.SaveChangesAsync();
        });
        return (userA, orgA, orgB);
    }

    private static Task<List<Guid>> RawOrderOrganizationsAsync(AppDbContext db, Guid orgA, Guid orgB) =>
        // Raw SQL with no WHERE on the organization: only RLS stands between the caller and the other tenant.
        db.Database.SqlQueryRaw<Guid>("SELECT \"OrganizationId\" AS \"Value\" FROM orders")
            .Where(id => id == orgA || id == orgB).ToListAsync();

    [Fact]
    public async Task RawSql_WithoutFilter_DoesNotSeeOtherOrganizations()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (userA, orgA, orgB) = await SeedTwoOrganizationsAsync();

        await using var db = AsApplication(new Caller(userA, HomeTenant, IsHomeTenant: true));
        Assert.Equal([orgA.Id], await RawOrderOrganizationsAsync(db, orgA.Id, orgB.Id));
        Assert.Equal([orgA.Id], await db.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM organizations")
            .Where(id => id == orgA.Id || id == orgB.Id).ToListAsync());
        Assert.Empty(await db.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM quote_requests")
            .Where(id => id != Guid.Empty).ToListAsync());

        // Bypassing the EF filters on purpose still stops at the database.
        Assert.Equal(1, await db.Orders.IgnoreQueryFilters().CountAsync(o => o.OrganizationId == orgA.Id || o.OrganizationId == orgB.Id));
        var touched = await db.Orders.IgnoreQueryFilters().Where(o => o.OrganizationId == orgA.Id || o.OrganizationId == orgB.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.RejectionReason, "rls-probe"));
        Assert.Equal(1, touched);
    }

    [Fact]
    public async Task CustomerCannotWriteIntoAnotherOrganization()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (userA, _, orgB) = await SeedTwoOrganizationsAsync();

        await using var db = AsApplication(new Caller(userA, HomeTenant, IsHomeTenant: true));
        db.Orders.Add(new Order { OrganizationId = orgB.Id, Number = $"RLS-{Guid.NewGuid():N}"[..30] });
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [Fact]
    public async Task CustomerTenantUser_OnlySeesOrganizationsOfTheirOwnTenant()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (userA, orgA, orgB) = await SeedTwoOrganizationsAsync();

        // Same member, but signing in from another customer tenant: the EF rule (and now RLS) hides orgA.
        await using var db = AsApplication(new Caller(userA, Guid.NewGuid(), IsHomeTenant: false));
        Assert.Empty(await RawOrderOrganizationsAsync(db, orgA.Id, orgB.Id));
    }

    [Fact]
    public async Task AccessRequestsWithoutOrganization_AreOnlyVisibleToTheirAuthor_AndThePartner()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (userA, orgA, _) = await SeedTwoOrganizationsAsync();
        var requester = Guid.NewGuid();
        var tenant = Guid.NewGuid(); // not a customer yet
        var request = new AccessRequest { UserObjectId = requester, TenantId = tenant, RequestedCompanyName = "Fabrikam" };

        // The author may create it (and its partner-only outbox event) without any organization.
        await using (var db = AsApplication(new Caller(requester, tenant, IsHomeTenant: false)))
        {
            db.AccessRequests.Add(request);
            await db.SaveChangesAsync();
            Assert.Equal([request.Id], await db.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM access_requests").ToListAsync());
            // Outbox rows, its own event included, are never readable by callers.
            Assert.Empty(await db.Database.SqlQueryRaw<Guid>("SELECT \"Id\" AS \"Value\" FROM outbox_messages").ToListAsync());
        }

        // Another customer does not see it, even bypassing the EF filters.
        await using (var other = AsApplication(new Caller(userA, HomeTenant, IsHomeTenant: true)))
        {
            Assert.Empty(await other.AccessRequests.IgnoreQueryFilters().Where(r => r.Id == request.Id).ToListAsync());
        }

        // Partner staff see it and its outbox event.
        await using (var partner = AsApplication(new Caller(Guid.NewGuid(), HomeTenant, IsHomeTenant: true, IsPartnerStaff: true)))
        {
            Assert.Equal("Fabrikam", (await partner.AccessRequests.SingleAsync(r => r.Id == request.Id)).RequestedCompanyName);
            Assert.True(await partner.OutboxMessages.AnyAsync(m => m.OrganizationId == null && m.Type == "AccessRequested" && m.Payload.Contains(request.Id.ToString())));
        }

        // Nobody can file a request for someone else, for another tenant, or into another tenant's organization.
        foreach (var forged in new[]
        {
            new AccessRequest { UserObjectId = Guid.NewGuid(), TenantId = tenant },
            new AccessRequest { UserObjectId = requester, TenantId = Guid.NewGuid() },
        })
        {
            await using var db = AsApplication(new Caller(requester, tenant, IsHomeTenant: false));
            db.AccessRequests.Add(forged);
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }
        await using (var db = AsApplication(new Caller(Guid.NewGuid(), tenant, IsHomeTenant: false)))
        {
            db.AccessRequests.Add(new AccessRequest { UserObjectId = db.Caller.ObjectId!.Value, TenantId = tenant, OrganizationId = orgA.Id });
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }
    }

    [Fact]
    public async Task ConnectionWithoutCaller_SeesNothing_PartnerAndSystemSeeAll()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (_, orgA, orgB) = await SeedTwoOrganizationsAsync();

        // A plain connection (no interceptor, no session settings) fails closed.
        await using (var connection = new NpgsqlConnection(factory.ApplicationConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT count(*) FROM orders", connection);
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        }

        await using (var partner = AsApplication(new Caller(Guid.NewGuid(), HomeTenant, IsHomeTenant: true, IsPartnerStaff: true)))
        {
            Assert.Equal(2, (await RawOrderOrganizationsAsync(partner, orgA.Id, orgB.Id)).Count);
        }
        // Background jobs (SystemActor) are explicitly exempt.
        await using (var system = AsApplication(new SystemActor()))
        {
            Assert.Equal(2, (await RawOrderOrganizationsAsync(system, orgA.Id, orgB.Id)).Count);
        }
    }

    [Fact]
    public async Task EveryTableWithOrganizationId_HasRowLevelSecurityEnabled()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        await using var owner = new NpgsqlConnection(factory.OwnerConnectionString);
        await owner.OpenAsync();
        await using var command = new NpgsqlCommand("""
            SELECT c.relname FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid
            WHERE c.relkind = 'r' AND a.attname = 'OrganizationId' AND NOT a.attisdropped AND NOT c.relrowsecurity
            """, owner);
        var unprotected = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                unprotected.Add(reader.GetString(0));
            }
        }
        Assert.Empty(unprotected);
    }
}

/// <summary>
/// Architecture rule (Diagnóstico BE-03): <c>IgnoreQueryFilters</c> disables tenant isolation, so the API may only call
/// it from the reviewed places below. Scans the IL of every method (lambdas and async state machines included).
/// </summary>
public class IgnoreQueryFiltersArchitectureTests
{
    /// <summary>"Type.Method" of the user-written methods allowed to call IgnoreQueryFilters, with the reason.</summary>
    private static readonly Dictionary<string, string> Allowed = new()
    {
        // Global uniqueness of the Partner Center tenant, including soft-deleted organizations (partner staff only).
        ["OrganizationEndpoints.CreateAsync"] = "unicidad global del tenant",
        // A new price list replaces every previous row of its markets, deleted or not (ManageCatalog only).
        ["PriceListEndpoints.UploadAsync"] = "reemplazo completo de la lista de precios",
        // Self-service onboarding: a customer-tenant user without membership finds their own tenant's organization.
        ["MeEndpoints.OwnTenantOrganizationAsync"] = "alta de solicitud de acceso",
        // The requester's own request shows the name of their own tenant's organization before any membership exists.
        ["MeEndpoints.ToMyDtoAsync"] = "nombre de la organización de la solicitud propia",
        // Seeds the default use cases only into a table that never had any (deleted ones count): partner-wide content.
        ["UseCaseSeed.SeedIfEmptyAsync"] = "siembra inicial de casos de uso",
        // SUPPORT-02: the caller's own conversations in one organization (explicit OrganizationId and UserObjectId, RLS still
        // applies), soft-deleted ones included, so the derived ID of the next conversation is never reused.
        ["SupportEndpoints.ConversationsOfUserAsync"] = "número de conversaciones propias para el ID de la siguiente",
        // Development-only demo seed (SystemActor): idempotency check that also sees a soft-deleted demo organization.
        ["DevDataSeeder.SeedAsync"] = "semilla de desarrollo idempotente",
    };

    [Fact]
    public void IgnoreQueryFilters_IsOnlyUsedInAllowedPlaces()
    {
        var callers = FindCallers(typeof(AppDbContext).Assembly, nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters));

        // The scanner itself works: every allowed caller is found (and an obsolete entry fails, so the list stays tight).
        Assert.Equal(Allowed.Keys.Order(), callers.Order());
    }

    private static HashSet<string> FindCallers(Assembly assembly, string methodName)
    {
        var found = new HashSet<string>();
        foreach (var type in assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                                   BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Cast<MethodBase>()
                         .Concat(type.GetConstructors(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)))
            {
                if (CallsMethod(method, methodName))
                {
                    found.Add(UserMethodName(method));
                }
            }
        }
        return found;
    }

    private static bool CallsMethod(MethodBase method, string name)
    {
        byte[]? il;
        try
        {
            il = method.GetMethodBody()?.GetILAsByteArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or BadImageFormatException)
        {
            return false;
        }
        if (il is null)
        {
            return false;
        }
        // call (0x28), callvirt (0x6F), ldftn (0xFE 0x06) followed by a 4-byte metadata token. Scanning every offset can
        // misread operands as opcodes, but a misread token simply fails to resolve or names another method.
        for (var i = 0; i + 4 < il.Length; i++)
        {
            int tokenAt;
            if (il[i] is 0x28 or 0x6F)
            {
                tokenAt = i + 1;
            }
            else if (il[i] == 0xFE && il[i + 1] == 0x06 && i + 5 < il.Length)
            {
                tokenAt = i + 2;
            }
            else
            {
                continue;
            }
            var token = BitConverter.ToInt32(il, tokenAt);
            if ((token >> 24) is not (0x0A or 0x2B or 0x06))
            {
                continue;
            }
            try
            {
                var target = method.Module.ResolveMethod(token,
                    method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null,
                    method.IsGenericMethod ? method.GetGenericArguments() : null);
                if (target?.Name == name && target.DeclaringType == typeof(EntityFrameworkQueryableExtensions))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or BadImageFormatException or MissingMethodException or TypeLoadException)
            {
                // Not a method token at this offset.
            }
        }
        return false;
    }

    /// <summary>Maps lambdas (&lt;M&gt;b__0) and async state machines (&lt;M&gt;d__3) back to "Type.M".</summary>
    private static string UserMethodName(MethodBase method)
    {
        var type = method.DeclaringType!;
        var name = method.Name;
        while (type.DeclaringType is not null && type.Name.StartsWith('<'))
        {
            if (type.Name.Length > 1 && type.Name[1] != '>')
            {
                name = type.Name;
            }
            type = type.DeclaringType;
        }
        if (name.StartsWith('<') && name.IndexOf('>') is > 1 and var end)
        {
            name = name[1..end];
        }
        return $"{type.Name}.{name}";
    }
}
