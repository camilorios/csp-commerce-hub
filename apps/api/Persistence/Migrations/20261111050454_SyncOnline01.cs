using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SyncOnline01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                table: "sync_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduleKey",
                table: "sync_runs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Scope",
                table: "sync_runs",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "all");

            migrationBuilder.AddColumn<string>(
                name: "Trigger",
                table: "sync_runs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Manual");

            migrationBuilder.AddColumn<long>(
                name: "SourceCheckDueAtMs",
                table: "provisioning_operations",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SourceChecks",
                table: "provisioning_operations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SourceConfirmedAt",
                table: "provisioning_operations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Trigger",
                table: "provisioning_operations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Manual");

            migrationBuilder.AddColumn<bool>(
                name: "SelfServiceApproved",
                table: "orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "SelfServiceHoldCode",
                table: "orders",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "subscription_change_log",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OccurredAtMs = table.Column<long>(type: "bigint", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CustomerTenantId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorObjectId = table.Column<Guid>(type: "uuid", nullable: true),
                    ActorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ActorUpn = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ActorRole = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Source = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "uuid", nullable: true),
                    PartnerCenterSubscriptionId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ProductName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    QuantityBefore = table.Column<int>(type: "integer", nullable: true),
                    QuantityAfter = table.Column<int>(type: "integer", nullable: true),
                    StatusBefore = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    StatusAfter = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Result = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ResultCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PartnerCenterRequestId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    OrderNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    IpAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UserAgent = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_subscription_change_log", x => x.Id);
                    table.ForeignKey(
                        name: "FK_subscription_change_log_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sync_runs_one_active_per_kind_scope",
                table: "sync_runs",
                columns: new[] { "Kind", "Scope" },
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Running') AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_sync_runs_OrganizationId_CreatedAt",
                table: "sync_runs",
                columns: new[] { "OrganizationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_sync_runs_ScheduleKey",
                table: "sync_runs",
                column: "ScheduleKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_provisioning_operations_SourceCheckDueAtMs",
                table: "provisioning_operations",
                column: "SourceCheckDueAtMs");

            migrationBuilder.CreateIndex(
                name: "IX_subscription_change_log_OccurredAtMs",
                table: "subscription_change_log",
                column: "OccurredAtMs");

            migrationBuilder.CreateIndex(
                name: "IX_subscription_change_log_OrganizationId_OccurredAtMs",
                table: "subscription_change_log",
                columns: new[] { "OrganizationId", "OccurredAtMs" });

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // Row-Level Security (Diagnóstico BE-03) for the new organization-owned rows: the change log and a customer's
                // own "Actualizar" runs. Runs over every customer (OrganizationId null) stay visible to partner staff and
                // background work only.
                migrationBuilder.Sql("ALTER TABLE subscription_change_log ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON subscription_change_log USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");
                migrationBuilder.Sql("ALTER TABLE sync_runs ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON sync_runs USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");

                // Append-only: the change log can only be inserted into. UPDATE, DELETE and TRUNCATE fail for every role
                // except through a later migration that drops this trigger on purpose.
                migrationBuilder.Sql("""
                    CREATE OR REPLACE FUNCTION cspch_change_log_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN
                      RAISE EXCEPTION 'subscription_change_log is append-only';
                    END
                    $$;
                    """);
                migrationBuilder.Sql("CREATE TRIGGER cspch_change_log_append_only BEFORE UPDATE OR DELETE ON subscription_change_log FOR EACH ROW EXECUTE FUNCTION cspch_change_log_append_only();");
                migrationBuilder.Sql("CREATE TRIGGER cspch_change_log_no_truncate BEFORE TRUNCATE ON subscription_change_log FOR EACH STATEMENT EXECUTE FUNCTION cspch_change_log_append_only();");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_tenant_isolation ON sync_runs;");
                migrationBuilder.Sql("ALTER TABLE sync_runs DISABLE ROW LEVEL SECURITY;");
            }

            migrationBuilder.DropTable(
                name: "subscription_change_log");

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP FUNCTION IF EXISTS cspch_change_log_append_only();");
            }

            migrationBuilder.DropIndex(
                name: "IX_sync_runs_one_active_per_kind_scope",
                table: "sync_runs");

            migrationBuilder.DropIndex(
                name: "IX_sync_runs_OrganizationId_CreatedAt",
                table: "sync_runs");

            migrationBuilder.DropIndex(
                name: "IX_sync_runs_ScheduleKey",
                table: "sync_runs");

            migrationBuilder.DropIndex(
                name: "IX_provisioning_operations_SourceCheckDueAtMs",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "ScheduleKey",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "Scope",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "Trigger",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "SourceCheckDueAtMs",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "SourceChecks",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "SourceConfirmedAt",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "Trigger",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "SelfServiceApproved",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "SelfServiceHoldCode",
                table: "orders");
        }
    }
}
