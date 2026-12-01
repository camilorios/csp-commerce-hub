using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NotifyEmail01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "license_action_notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProvisioningOperationId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderNumber = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ProductName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    QuantityBefore = table.Column<int>(type: "integer", nullable: true),
                    QuantityAfter = table.Column<int>(type: "integer", nullable: true),
                    ActorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ActorUpn = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ActorRole = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    OccurredAtMs = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RecipientCount = table.Column<int>(type: "integer", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtMs = table.Column<long>(type: "bigint", nullable: false),
                    LockedUntilMs = table.Column<long>(type: "bigint", nullable: true),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_license_action_notifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_license_action_notifications_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_license_action_notifications_OrganizationId_OrderId",
                table: "license_action_notifications",
                columns: new[] { "OrganizationId", "OrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_license_action_notifications_ProvisioningOperationId",
                table: "license_action_notifications",
                column: "ProvisioningOperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_license_action_notifications_Status_NextAttemptAtMs",
                table: "license_action_notifications",
                columns: new[] { "Status", "NextAttemptAtMs" });

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // NOTIFY-EMAIL-01: organization-owned like every other such table: customers only ever reach their own
                // organization's rows; the partner and background jobs (the notification worker) bypass the policy.
                migrationBuilder.Sql("ALTER TABLE license_action_notifications ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON license_action_notifications USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_tenant_isolation ON license_action_notifications;");
            }

            migrationBuilder.DropTable(
                name: "license_action_notifications");
        }
    }
}
