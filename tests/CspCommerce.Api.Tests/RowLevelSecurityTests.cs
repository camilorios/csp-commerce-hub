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
    public async Task CustomerTenantUser_CannotGrantThemselvesAMembership_OnlyTheAccessRuleCan()
    {
        if (!ApiFactory.UsesPostgres)
        {
            return;
        }
        var (_, orgA, _) = await SeedTwoOrganizationsAsync();
        var tenant = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            (await db.Organizations.SingleAsync(o => o.Id == orgA.Id)).PartnerCenterTenantId = tenant;
            return await db.SaveChangesAsync();
        });

        // ACCESS-AUTO-01: a user of the organization's own tenant reads it, but RLS still refuses a membership they write.
        var user = Guid.NewGuid();
        await using (var db = AsApplication(new Caller(user, tenant, IsHomeTenant: false)))
        {
            db.OrganizationMemberships.Add(new OrganizationMembership { OrganizationId = orgA.Id, UserObjectId = user, Role = OrganizationRole.CustomerAdmin });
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
        // ACCESS-AUTO-01: the automatic access rule (RLS-exempt actor) finds the caller's own membership, removed or not,
        // so a Global Administrator who comes back reuses it instead of colliding with the unique index.
        ["CustomerAccessService.SyncMembershipAsync"] = "membresía automática propia, incluida la retirada",
        // ACCESS-AUTO-01: the partner's read-only member list also shows the members the rule removed (partner staff only).
        ["OrganizationEndpoints.ListMembersAsync"] = "miembros retirados por la regla automática (consola del partner)",
        // PORTAL-SS-ADMIN-01: accesses ever registered per organization (removed memberships count), and the memberships a
        // suspension removed that its reactivation gives back. Partner staff only (PartnerStaff / PlatformAdmin policies).
        ["SelfServicePortalEndpoints.LoadStatsAsync"] = "accesos registrados por cliente (consola del partner)",
        ["SelfServicePortalEndpoints.ReactivateAsync"] = "membresías retiradas por la suspensión (consola del partner)",
        // Seeds the default use cases only into a table that never had any (deleted ones count): partner-wide content.
        ["UseCaseSeed.SeedIfEmptyAsync"] = "siembra inicial de casos de uso",
        // SUPPORT-02: the caller's own conversations in one organization (explicit OrganizationId and UserObjectId, RLS still
        // applies), soft-deleted ones included, so the derived ID of the next conversation is never reused.
        ["SupportEndpoints.ConversationsOfUserAsync"] = "número de conversaciones propias para el ID de la siguiente",
        // ACCESS-AUTO-03: the live tenant lookup (RLS-exempt actor) checks whether the signing-in tenant already has an
        // organization, deleted or not (unique PartnerCenterTenantId): a deleted one is not recreated, a concurrent one is reused.
        ["CustomerTenantOnboarding.FindAsync"] = "organización del tenant que inicia sesión, incluida la borrada",
        // CATALOG-SYNC-01: the catalog sync (SystemActor, partner-wide catalog) sees deleted items so a draft the partner
        // deleted is not created again and a new draft never reuses a deleted item's SKU code (unique index).
        ["CatalogSyncService.SyncCatalogAsync"] = "borradores borrados por el partner y códigos SKU únicos",
        // CATALOG-SYNC-02: before removing one of its own drafts, the catalog sync (SystemActor) checks every reference to it,
        // soft-deleted ones included (order lines, customer prices, audiences, plans, use cases, quotes); and it restores a
        // draft it removed itself (soft-deleted) when its term and billing cycle are allowed again.
        ["CatalogSyncService.RemoveDisallowedDraftsAsync"] = "referencias a un borrador de la sync, incluidas las borradas",
        ["CatalogSyncService.RestoreAsync"] = "restaurar un borrador que la propia sync eliminó",
        // NOTIFY-EMAIL-01: when an "Aplicado" row is written, the partner's own services (nothing sent to Microsoft) get no
        // email; the kind is read from the line's catalog item even if the partner deleted it since (partner-wide catalog,
        // no customer data; only CatalogItems, never a tenant-scoped table).
        ["LicenseActionNotification.AddForAppliedAsync"] = "tipo del ítem de catálogo de la línea, incluido el borrado",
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
