using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PlanTags01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PartnerCenterTags",
                table: "organizations",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PartnerCenterTagsChangedAt",
                table: "organizations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TagSeenAt",
                table: "managed_plan_enrollments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "plan_tag_tasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ServiceLine = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Tag = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ReplacesTag = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    EnrollmentId = table.Column<Guid>(type: "uuid", nullable: true),
                    DedupKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_plan_tag_tasks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_plan_tag_tasks_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_plan_tag_tasks_OrganizationId_DedupKey",
                table: "plan_tag_tasks",
                columns: new[] { "OrganizationId", "DedupKey" },
                unique: true,
                filter: "\"Status\" = 'Open' AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_plan_tag_tasks_Status_CreatedAt",
                table: "plan_tag_tasks",
                columns: new[] { "Status", "CreatedAt" });

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // PLAN-TAGS-01: the console's tag tasks are the partner's data: never visible to customers (like reconciliation_lines).
                migrationBuilder.Sql("ALTER TABLE plan_tag_tasks ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON plan_tag_tasks USING (cspch_rls_bypass());");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_tenant_isolation ON plan_tag_tasks;");
            }
            migrationBuilder.DropTable(
                name: "plan_tag_tasks");

            migrationBuilder.DropColumn(
                name: "PartnerCenterTags",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "PartnerCenterTagsChangedAt",
                table: "organizations");

            migrationBuilder.DropColumn(
                name: "TagSeenAt",
                table: "managed_plan_enrollments");
        }
    }
}
