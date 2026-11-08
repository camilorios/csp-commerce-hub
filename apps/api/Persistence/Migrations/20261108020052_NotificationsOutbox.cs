using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class NotificationsOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "organization_memberships",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "outbox_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    OccurredAtMs = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtMs = table.Column<long>(type: "bigint", nullable: false),
                    LockedUntilMs = table.Column<long>(type: "bigint", nullable: true),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CompletedChannels = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_outbox_messages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_Status_NextAttemptAtMs",
                table: "outbox_messages",
                columns: new[] { "Status", "NextAttemptAtMs" });

            // Row-Level Security (Diagnóstico BE-03): only the notification worker (SystemActor) and partner staff read or
            // update the outbox; a caller may only enqueue events of its own organizations or of its own tenant's
            // organization (the self-service access request). Inserts carry no RETURNING (client-generated keys).
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("ALTER TABLE outbox_messages ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON outbox_messages USING (cspch_rls_bypass());");
                migrationBuilder.Sql("""
                    CREATE POLICY cspch_outbox_enqueue ON outbox_messages FOR INSERT WITH CHECK (
                      "OrganizationId" IN (SELECT cspch_current_org_ids())
                      OR "OrganizationId" IN (SELECT "Id" FROM organizations WHERE "PartnerCenterTenantId" = cspch_current_tenant_id()));
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "organization_memberships");
        }
    }
}
