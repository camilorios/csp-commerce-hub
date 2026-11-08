using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccessRequestForm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_access_requests_UserObjectId_OrganizationId",
                table: "access_requests");

            migrationBuilder.AlterColumn<Guid>(
                name: "OrganizationId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AlterColumn<Guid>(
                name: "OrganizationId",
                table: "access_requests",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "Message",
                table: "access_requests",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedCompanyName",
                table: "access_requests",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_access_requests_UserObjectId_TenantId",
                table: "access_requests",
                columns: new[] { "UserObjectId", "TenantId" },
                unique: true);

            // Row-Level Security (Diagnóstico BE-03) for requests without organization (UX-11):
            // - outbox_messages: rows stay readable only by partner staff and the system worker (cspch_tenant_isolation is
            //   unchanged); any caller may now also enqueue the one partner-side event that has no organization.
            // - access_requests: a user still only reads their own request (the form is idempotent on it), and may only
            //   write one for themselves, in their own tenant, either without organization or for their own tenant's
            //   organization. Requests without organization are otherwise visible only to partner staff and the system.
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_outbox_enqueue ON outbox_messages;");
                migrationBuilder.Sql("""
                    CREATE POLICY cspch_outbox_enqueue ON outbox_messages FOR INSERT WITH CHECK (
                      "OrganizationId" IN (SELECT cspch_current_org_ids())
                      OR "OrganizationId" IN (SELECT "Id" FROM organizations WHERE "PartnerCenterTenantId" = cspch_current_tenant_id())
                      OR ("OrganizationId" IS NULL AND "Type" = 'AccessRequested'));
                    """);
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_tenant_isolation ON access_requests;");
                migrationBuilder.Sql("""
                    CREATE POLICY cspch_tenant_isolation ON access_requests
                    USING (cspch_rls_bypass() OR "UserObjectId" = cspch_current_user_oid())
                    WITH CHECK (cspch_rls_bypass() OR (
                      "UserObjectId" = cspch_current_user_oid()
                      AND "TenantId" = cspch_current_tenant_id()
                      AND ("OrganizationId" IS NULL
                           OR "OrganizationId" IN (SELECT "Id" FROM organizations WHERE "PartnerCenterTenantId" = cspch_current_tenant_id()))));
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_tenant_isolation ON access_requests;");
                migrationBuilder.Sql("""CREATE POLICY cspch_tenant_isolation ON access_requests USING (cspch_rls_bypass() OR "UserObjectId" = cspch_current_user_oid());""");
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_outbox_enqueue ON outbox_messages;");
                migrationBuilder.Sql("""
                    CREATE POLICY cspch_outbox_enqueue ON outbox_messages FOR INSERT WITH CHECK (
                      "OrganizationId" IN (SELECT cspch_current_org_ids())
                      OR "OrganizationId" IN (SELECT "Id" FROM organizations WHERE "PartnerCenterTenantId" = cspch_current_tenant_id()));
                    """);
            }
            // The old schema cannot hold requests or outbox rows without organization.
            migrationBuilder.Sql("""DELETE FROM outbox_messages WHERE "OrganizationId" IS NULL;""");
            migrationBuilder.Sql("""DELETE FROM access_requests WHERE "OrganizationId" IS NULL;""");

            migrationBuilder.DropIndex(
                name: "IX_access_requests_UserObjectId_TenantId",
                table: "access_requests");

            migrationBuilder.DropColumn(
                name: "Message",
                table: "access_requests");

            migrationBuilder.DropColumn(
                name: "RequestedCompanyName",
                table: "access_requests");

            migrationBuilder.AlterColumn<Guid>(
                name: "OrganizationId",
                table: "outbox_messages",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "OrganizationId",
                table: "access_requests",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_access_requests_UserObjectId_OrganizationId",
                table: "access_requests",
                columns: new[] { "UserObjectId", "OrganizationId" },
                unique: true);
        }
    }
}
