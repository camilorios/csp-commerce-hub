using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <summary>
    /// ACCESS-AUTO-01: access is automatic (Global Administrator of a synced customer tenant), so the manual access
    /// requests go away: the access_requests table is dropped (its RLS policy goes with it; nothing reads it any more and
    /// the audit trail of each request stays in audit_entries). Existing memberships are kept and marked Origin=Manual;
    /// the rule re-evaluates them on the user's next request. Audit entries gain TenantId and Reason for the automatic
    /// grants and revocations. Down recreates an empty access_requests table with its policy.
    /// </summary>
    public partial class AccessAuto01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "access_requests");

            migrationBuilder.AddColumn<bool>(
                name: "IsGlobalAdmin",
                table: "organization_memberships",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastSignInAt",
                table: "organization_memberships",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Origin",
                table: "organization_memberships",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Manual");

            migrationBuilder.AddColumn<string>(
                name: "RevokedReason",
                table: "organization_memberships",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "audit_entries",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "audit_entries",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsGlobalAdmin",
                table: "organization_memberships");

            migrationBuilder.DropColumn(
                name: "LastSignInAt",
                table: "organization_memberships");

            migrationBuilder.DropColumn(
                name: "Origin",
                table: "organization_memberships");

            migrationBuilder.DropColumn(
                name: "RevokedReason",
                table: "organization_memberships");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "audit_entries");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "audit_entries");

            migrationBuilder.CreateTable(
                name: "access_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ConcurrencyStamp = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    IsDeleted = table.Column<bool>(type: "boolean", nullable: false),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: true),
                    RequestedCompanyName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UserObjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserPrincipalName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_access_requests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_access_requests_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_access_requests_OrganizationId",
                table: "access_requests",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_access_requests_Status",
                table: "access_requests",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_access_requests_UserObjectId_TenantId",
                table: "access_requests",
                columns: new[] { "UserObjectId", "TenantId" },
                unique: true);

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // Same policy the RowLevelSecurity migration created for this table.
                migrationBuilder.Sql("ALTER TABLE access_requests ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql($"CREATE POLICY {CspCommerce.Api.Persistence.RowLevelSecurity.PolicyName} ON access_requests USING (cspch_rls_bypass() OR \"UserObjectId\" = cspch_current_user_oid());");
            }
        }
    }
}
