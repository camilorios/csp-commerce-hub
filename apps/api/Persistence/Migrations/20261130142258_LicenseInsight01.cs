using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LicenseInsight01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "license_insight_runs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Period = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    ScheduleKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    OwnerInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReportRefreshDate = table.Column<DateOnly>(type: "date", nullable: true),
                    TenantDisplayName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NamesConcealed = table.Column<bool>(type: "boolean", nullable: false),
                    CopilotAvailable = table.Column<bool>(type: "boolean", nullable: false),
                    UsersAnalyzed = table.Column<int>(type: "integer", nullable: false),
                    UsersLicensed = table.Column<int>(type: "integer", nullable: false),
                    LicensedWithoutMeasurableTools = table.Column<int>(type: "integer", nullable: false),
                    ToolSummary = table.Column<string>(type: "text", nullable: false),
                    PlatformSummary = table.Column<string>(type: "text", nullable: false),
                    SegmentSummary = table.Column<string>(type: "text", nullable: false),
                    DepartmentSummary = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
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
                    table.PrimaryKey("PK_license_insight_runs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_license_insight_runs_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "license_insight_licenses",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SkuId = table.Column<Guid>(type: "uuid", nullable: false),
                    SkuPartNumber = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    CapabilityStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Purchased = table.Column<int>(type: "integer", nullable: true),
                    Unlimited = table.Column<bool>(type: "boolean", nullable: false),
                    Assigned = table.Column<int>(type: "integer", nullable: false),
                    Available = table.Column<int>(type: "integer", nullable: true),
                    Warning = table.Column<int>(type: "integer", nullable: false),
                    Suspended = table.Column<int>(type: "integer", nullable: false),
                    AssignedToDisabled = table.Column<int>(type: "integer", nullable: false),
                    UsersAnalyzed = table.Column<int>(type: "integer", nullable: false),
                    ActiveUsers = table.Column<int>(type: "integer", nullable: true),
                    InactiveUsers = table.Column<int>(type: "integer", nullable: true),
                    ActivePercent = table.Column<double>(type: "double precision", nullable: true),
                    AverageAdoption = table.Column<double>(type: "double precision", nullable: true),
                    IncludedTools = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_license_insight_licenses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_license_insight_licenses_license_insight_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "license_insight_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_license_insight_licenses_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "license_insight_users",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserPrincipalName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Department = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    JobTitle = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    City = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Country = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CompanyName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    AccountEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    Licensed = table.Column<bool>(type: "boolean", nullable: false),
                    Licenses = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    IncludedTools = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    UnusedTools = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    IncludedWithoutUsageData = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    MeasurableTools = table.Column<int>(type: "integer", nullable: false),
                    ToolsUsed = table.Column<int>(type: "integer", nullable: false),
                    AdoptionPercent = table.Column<double>(type: "double precision", nullable: false),
                    Segment = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Word = table.Column<bool>(type: "boolean", nullable: false),
                    Excel = table.Column<bool>(type: "boolean", nullable: false),
                    PowerPoint = table.Column<bool>(type: "boolean", nullable: false),
                    Outlook = table.Column<bool>(type: "boolean", nullable: false),
                    OneNote = table.Column<bool>(type: "boolean", nullable: false),
                    Email = table.Column<bool>(type: "boolean", nullable: false),
                    Teams = table.Column<bool>(type: "boolean", nullable: false),
                    OneDrive = table.Column<bool>(type: "boolean", nullable: false),
                    SharePoint = table.Column<bool>(type: "boolean", nullable: false),
                    Copilot = table.Column<bool>(type: "boolean", nullable: false),
                    UsesWindows = table.Column<bool>(type: "boolean", nullable: false),
                    UsesMac = table.Column<bool>(type: "boolean", nullable: false),
                    UsesWeb = table.Column<bool>(type: "boolean", nullable: false),
                    UsesMobile = table.Column<bool>(type: "boolean", nullable: false),
                    EmailsSent = table.Column<int>(type: "integer", nullable: false),
                    EmailsReceived = table.Column<int>(type: "integer", nullable: false),
                    EmailsRead = table.Column<int>(type: "integer", nullable: false),
                    TeamChatMessages = table.Column<int>(type: "integer", nullable: false),
                    PrivateChatMessages = table.Column<int>(type: "integer", nullable: false),
                    TeamsCalls = table.Column<int>(type: "integer", nullable: false),
                    TeamsMeetings = table.Column<int>(type: "integer", nullable: false),
                    LastActivityDate = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_license_insight_users", x => x.Id);
                    table.ForeignKey(
                        name: "FK_license_insight_users_license_insight_runs_RunId",
                        column: x => x.RunId,
                        principalTable: "license_insight_runs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_license_insight_users_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_licenses_OrganizationId",
                table: "license_insight_licenses",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_licenses_RunId_SkuId",
                table: "license_insight_licenses",
                columns: new[] { "RunId", "SkuId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_runs_one_active_per_org",
                table: "license_insight_runs",
                column: "OrganizationId",
                unique: true,
                filter: "\"Status\" IN ('Pending', 'Running') AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_runs_OrganizationId_CreatedAt",
                table: "license_insight_runs",
                columns: new[] { "OrganizationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_runs_ScheduleKey",
                table: "license_insight_runs",
                column: "ScheduleKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_runs_Status",
                table: "license_insight_runs",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_users_OrganizationId_RunId",
                table: "license_insight_users",
                columns: new[] { "OrganizationId", "RunId" });

            migrationBuilder.CreateIndex(
                name: "IX_license_insight_users_RunId",
                table: "license_insight_users",
                column: "RunId");

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // LICENSE-INSIGHT-01: a customer only ever reads its own organization's runs, users and licenses (the
                // partner and background jobs bypass the policy, as on every organization-owned table).
                foreach (var table in Tables)
                {
                    migrationBuilder.Sql($"ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;");
                    migrationBuilder.Sql($"CREATE POLICY cspch_tenant_isolation ON {table} USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");
                }
            }
        }

        private static readonly string[] Tables = ["license_insight_runs", "license_insight_users", "license_insight_licenses"];

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                foreach (var table in Tables)
                {
                    migrationBuilder.Sql($"DROP POLICY IF EXISTS cspch_tenant_isolation ON {table};");
                }
            }

            migrationBuilder.DropTable(
                name: "license_insight_licenses");

            migrationBuilder.DropTable(
                name: "license_insight_users");

            migrationBuilder.DropTable(
                name: "license_insight_runs");
        }
    }
}
