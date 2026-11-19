using System.Data.Common;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CspCommerce.Api.Persistence;

/// <summary>
/// PostgreSQL Row-Level Security, the second isolation barrier behind the EF Core global query filters (Diagnóstico
/// BE-03, ADR 0004). Every connection the application opens carries the caller in session settings; the policies created
/// by the <c>RowLevelSecurity</c> migration read them, so a raw SQL statement, an <c>ExecuteUpdate</c> or a misplaced
/// <c>IgnoreQueryFilters</c> still cannot reach another organization's rows.
/// </summary>
/// <remarks>
/// Who is exempt, explicitly:
/// <list type="bullet">
/// <item>The migration identity owns the tables and RLS is <c>ENABLE</c>d without <c>FORCE</c>, so the owner (and the
/// <c>SECURITY DEFINER</c> helper it owns) is not subject to the policies. The application identity must therefore be a
/// different, non-owner role (<c>Database:ApplicationRole</c>, <c>databaseLeastPrivilege</c> in Bicep); connecting as the
/// owner or a superuser bypasses RLS and leaves only the query filters.</item>
/// <item>Background jobs run as <see cref="SystemActor"/> and set <c>app.is_system</c>; partner staff set
/// <c>app.is_partner</c>. Both see every organization, as the query filters already allow.</item>
/// </list>
/// SQLite (local tests) has no RLS, so the interceptor does nothing there.
/// </remarks>
public static class RowLevelSecurity
{
    public const string UserObjectIdSetting = "app.user_oid";
    public const string TenantIdSetting = "app.tenant_id";
    public const string IsHomeTenantSetting = "app.is_home_tenant";
    public const string IsPartnerSetting = "app.is_partner";
    public const string IsSystemSetting = "app.is_system";

    /// <summary>Policy name used on every protected table.</summary>
    public const string PolicyName = "cspch_tenant_isolation";

    /// <summary>Tables whose rows belong to one organization through an <c>OrganizationId</c> column.</summary>
    public static readonly string[] OrganizationOwnedTables =
    [
        "customer_subscriptions",
        "quote_requests",
        "catalog_item_audiences",
        "customer_prices",
        "orders",
        "provisioning_operations",
        "customer_statements",
    ];

    internal const string SetSessionSql =
        "SELECT set_config('" + UserObjectIdSetting + "', @oid, false), set_config('" + TenantIdSetting + "', @tid, false), " +
        "set_config('" + IsHomeTenantSetting + "', @home, false), set_config('" + IsPartnerSetting + "', @partner, false), " +
        "set_config('" + IsSystemSetting + "', @system, false)";

    /// <summary>
    /// The statements the <c>RowLevelSecurity</c> migration applies, in order. Already-applied migrations call this, so
    /// do not edit existing statements: change policies with a new migration (e.g. <c>DROP POLICY</c>/<c>CREATE POLICY</c>).
    /// A new table with <c>OrganizationId</c> must get its policy in its own migration; a PostgreSQL test fails otherwise.
    /// </summary>
    public static IReadOnlyList<string> EnableStatements()
    {
        var sql = new List<string>
        {
            // Helpers read the session settings; missing settings mean "nobody" (fail closed).
            $"""
            CREATE OR REPLACE FUNCTION cspch_rls_bypass() RETURNS boolean LANGUAGE sql STABLE AS $$
              SELECT coalesce(current_setting('{IsPartnerSetting}', true), '') = 'on'
                  OR coalesce(current_setting('{IsSystemSetting}', true), '') = 'on'
            $$;
            """,
            $"""
            CREATE OR REPLACE FUNCTION cspch_current_user_oid() RETURNS uuid LANGUAGE sql STABLE AS $$
              SELECT NULLIF(current_setting('{UserObjectIdSetting}', true), '')::uuid
            $$;
            """,
            $"""
            CREATE OR REPLACE FUNCTION cspch_current_tenant_id() RETURNS uuid LANGUAGE sql STABLE AS $$
              SELECT NULLIF(current_setting('{TenantIdSetting}', true), '')::uuid
            $$;
            """,
            // The organizations the caller may see: same rule as the EF filters (live membership, and a customer-tenant
            // user only in their own tenant's organization). SECURITY DEFINER (owned by the migration identity, which
            // RLS exempts) so it can read memberships and organizations without recursing into their own policies.
            $"""
            CREATE OR REPLACE FUNCTION cspch_current_org_ids() RETURNS SETOF uuid LANGUAGE sql STABLE SECURITY DEFINER
            SET search_path = public, pg_temp AS $$
              SELECT m."OrganizationId"
              FROM organization_memberships m
              JOIN organizations o ON o."Id" = m."OrganizationId"
              WHERE NOT m."IsDeleted" AND NOT o."IsDeleted"
                AND m."UserObjectId" = cspch_current_user_oid()
                AND (coalesce(current_setting('{IsHomeTenantSetting}', true), '') = 'on'
                     OR o."PartnerCenterTenantId" = cspch_current_tenant_id())
            $$;
            """,
            "REVOKE ALL ON FUNCTION cspch_current_org_ids() FROM PUBLIC;",
            "GRANT EXECUTE ON FUNCTION cspch_current_org_ids() TO PUBLIC;",
        };

        foreach (var table in OrganizationOwnedTables)
        {
            sql.Add($"ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;");
            sql.Add($"CREATE POLICY {PolicyName} ON {table} USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");
        }

        // Organizations: members read and write their own; a customer-tenant user may also read (only read) the
        // organization of their own tenant, which the self-service access request needs before any membership exists.
        sql.Add("ALTER TABLE organizations ENABLE ROW LEVEL SECURITY;");
        sql.Add($"CREATE POLICY {PolicyName} ON organizations USING (cspch_rls_bypass() OR \"Id\" IN (SELECT cspch_current_org_ids()));");
        sql.Add($"CREATE POLICY cspch_own_tenant_read ON organizations FOR SELECT USING (coalesce(current_setting('{IsHomeTenantSetting}', true), '') <> 'on' AND \"PartnerCenterTenantId\" = cspch_current_tenant_id());");

        // Memberships: written within the caller's organizations; a user can always read their own memberships.
        sql.Add("ALTER TABLE organization_memberships ENABLE ROW LEVEL SECURITY;");
        sql.Add($"CREATE POLICY {PolicyName} ON organization_memberships USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");
        sql.Add("CREATE POLICY cspch_own_memberships_read ON organization_memberships FOR SELECT USING (\"UserObjectId\" = cspch_current_user_oid());");

        // Access requests: a user only ever sees and creates their own. (ACCESS-AUTO-01 dropped the table; the statements
        // stay because already-applied migrations replay them.)
        sql.Add("ALTER TABLE access_requests ENABLE ROW LEVEL SECURITY;");
        sql.Add($"CREATE POLICY {PolicyName} ON access_requests USING (cspch_rls_bypass() OR \"UserObjectId\" = cspch_current_user_oid());");

        // Reconciliation lines are the partner's cost data: never visible to customers.
        sql.Add("ALTER TABLE reconciliation_lines ENABLE ROW LEVEL SECURITY;");
        sql.Add($"CREATE POLICY {PolicyName} ON reconciliation_lines USING (cspch_rls_bypass());");
        return sql;
    }

    public static IEnumerable<string> AllProtectedTables =>
        OrganizationOwnedTables.Concat(["organizations", "organization_memberships", "access_requests", "reconciliation_lines"]);

    /// <summary>Reverts <see cref="EnableStatements"/>.</summary>
    public static IReadOnlyList<string> DisableStatements()
    {
        var sql = new List<string>();
        foreach (var table in AllProtectedTables)
        {
            sql.Add($"DROP POLICY IF EXISTS {PolicyName} ON {table};");
            sql.Add($"ALTER TABLE {table} DISABLE ROW LEVEL SECURITY;");
        }
        sql.Add("DROP POLICY IF EXISTS cspch_own_tenant_read ON organizations;");
        sql.Add("DROP POLICY IF EXISTS cspch_own_memberships_read ON organization_memberships;");
        sql.Add("DROP FUNCTION IF EXISTS cspch_current_org_ids();");
        sql.Add("DROP FUNCTION IF EXISTS cspch_current_tenant_id();");
        sql.Add("DROP FUNCTION IF EXISTS cspch_current_user_oid();");
        sql.Add("DROP FUNCTION IF EXISTS cspch_rls_bypass();");
        return sql;
    }
}

/// <summary>
/// Stamps the caller of the owning <see cref="AppDbContext"/> on each PostgreSQL connection as soon as it opens, before
/// any command runs. Pooled connections are reset when returned (DISCARD ALL), and every open sets all values again,
/// so a connection never carries a previous caller.
/// </summary>
public sealed class RowLevelSecurityInterceptor : DbConnectionInterceptor
{
    public static readonly RowLevelSecurityInterceptor Instance = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = CreateCommand(connection, eventData);
        command?.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = CreateCommand(connection, eventData);
        if (command is not null)
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static NpgsqlCommand? CreateCommand(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (connection is not NpgsqlConnection npgsql || eventData.Context is not AppDbContext context)
        {
            return null;
        }
        var user = context.Caller;
        var command = npgsql.CreateCommand();
        command.CommandText = RowLevelSecurity.SetSessionSql;
        command.Parameters.AddWithValue("oid", user.ObjectId?.ToString() ?? "");
        command.Parameters.AddWithValue("tid", user.TenantId?.ToString() ?? "");
        command.Parameters.AddWithValue("home", user.IsHomeTenant ? "on" : "off");
        command.Parameters.AddWithValue("partner", user.IsPartnerStaff ? "on" : "off");
        command.Parameters.AddWithValue("system", user.IsSystem ? "on" : "off");
        return command;
    }
}
