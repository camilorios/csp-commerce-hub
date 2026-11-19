using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <summary>SQL of the SUPPORT-04 RLS helper, kept apart so the migration reads as policies.</summary>
    internal static class SupportCasesRls
    {
        /// <summary>The organizations where the caller is a customer admin, under the same rules as <c>cspch_current_org_ids</c>.</summary>
        public const string AdminOrgIdsFunction = """
            CREATE OR REPLACE FUNCTION cspch_current_admin_org_ids() RETURNS SETOF uuid LANGUAGE sql STABLE SECURITY DEFINER
            SET search_path = public, pg_temp AS $$
              SELECT m."OrganizationId"
              FROM organization_memberships m
              JOIN organizations o ON o."Id" = m."OrganizationId"
              WHERE NOT m."IsDeleted" AND NOT o."IsDeleted"
                AND m."Role" = 'CustomerAdmin'
                AND m."UserObjectId" = cspch_current_user_oid()
                AND (coalesce(current_setting('app.is_home_tenant', true), '') = 'on'
                     OR o."PartnerCenterTenantId" = cspch_current_tenant_id())
            $$;
            """;
    }

    /// <inheritdoc />
    public partial class SupportCases01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_support_cases_OrganizationId",
                table: "support_cases");

            migrationBuilder.CreateIndex(
                name: "IX_support_cases_OrganizationId_Status",
                table: "support_cases",
                columns: new[] { "OrganizationId", "Status" });

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // SUPPORT-04 («Mis casos»): the organization's customer admins read every case of the organization and the
                // conversation behind it (never the internal notes); a customer user keeps reading only their own.
                migrationBuilder.Sql(SupportCasesRls.AdminOrgIdsFunction);
                migrationBuilder.Sql("REVOKE ALL ON FUNCTION cspch_current_admin_org_ids() FROM PUBLIC;");
                migrationBuilder.Sql("GRANT EXECUTE ON FUNCTION cspch_current_admin_org_ids() TO PUBLIC;");
                migrationBuilder.Sql("DROP POLICY cspch_tenant_isolation ON support_cases;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON support_cases USING (cspch_rls_bypass() OR (\"OrganizationId\" IN (SELECT cspch_current_org_ids()) AND (\"RequestedBy\" = cspch_current_user_oid() OR \"OrganizationId\" IN (SELECT cspch_current_admin_org_ids()))));");
                migrationBuilder.Sql("DROP POLICY cspch_tenant_isolation ON support_conversations;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON support_conversations USING (cspch_rls_bypass() OR (\"OrganizationId\" IN (SELECT cspch_current_org_ids()) AND (\"UserObjectId\" = cspch_current_user_oid() OR (\"OrganizationId\" IN (SELECT cspch_current_admin_org_ids()) AND \"Id\" IN (SELECT \"ConversationId\" FROM support_cases)))));");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY cspch_tenant_isolation ON support_conversations;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON support_conversations USING (cspch_rls_bypass() OR (\"UserObjectId\" = cspch_current_user_oid() AND \"OrganizationId\" IN (SELECT cspch_current_org_ids())));");
                migrationBuilder.Sql("DROP POLICY cspch_tenant_isolation ON support_cases;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON support_cases USING (cspch_rls_bypass() OR (\"RequestedBy\" = cspch_current_user_oid() AND \"OrganizationId\" IN (SELECT cspch_current_org_ids())));");
                migrationBuilder.Sql("DROP FUNCTION IF EXISTS cspch_current_admin_org_ids();");
            }

            migrationBuilder.DropIndex(
                name: "IX_support_cases_OrganizationId_Status",
                table: "support_cases");

            migrationBuilder.CreateIndex(
                name: "IX_support_cases_OrganizationId",
                table: "support_cases",
                column: "OrganizationId");
        }
    }
}
