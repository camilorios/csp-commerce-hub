using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ManagedEnrollments01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "managed_plan_enrollments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceLine = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CatalogItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Sku = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    PercentOfStatement = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    PercentBase = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SourceOrderLineId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourceOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ConfirmedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    EndedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    EndedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    EndReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_managed_plan_enrollments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_managed_plan_enrollments_catalog_items_CatalogItemId",
                        column: x => x.CatalogItemId,
                        principalTable: "catalog_items",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_managed_plan_enrollments_order_lines_SourceOrderLineId",
                        column: x => x.SourceOrderLineId,
                        principalTable: "order_lines",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_managed_plan_enrollments_organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "organizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_managed_plan_enrollments_CatalogItemId",
                table: "managed_plan_enrollments",
                column: "CatalogItemId");

            migrationBuilder.CreateIndex(
                name: "IX_managed_plan_enrollments_OrganizationId_ServiceLine_Open",
                table: "managed_plan_enrollments",
                columns: new[] { "OrganizationId", "ServiceLine" },
                unique: true,
                filter: "\"Status\" IN ('Requested', 'PendingConfirmation', 'Active') AND \"EndsAt\" IS NULL AND NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_managed_plan_enrollments_OrganizationId_Status",
                table: "managed_plan_enrollments",
                columns: new[] { "OrganizationId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_managed_plan_enrollments_SourceOrderLineId",
                table: "managed_plan_enrollments",
                column: "SourceOrderLineId",
                unique: true,
                filter: "\"SourceOrderLineId\" IS NOT NULL");

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // Row-Level Security (Diagnóstico BE-03) for the new organization-owned rows.
                migrationBuilder.Sql("ALTER TABLE managed_plan_enrollments ENABLE ROW LEVEL SECURITY;");
                migrationBuilder.Sql("CREATE POLICY cspch_tenant_isolation ON managed_plan_enrollments USING (cspch_rls_bypass() OR \"OrganizationId\" IN (SELECT cspch_current_org_ids()));");
                migrationBuilder.Sql(BackfillSql);
            }
        }

        /// <summary>
        /// MANAGED-02 backfill (decision D2): every managed-services plan delivered live before this migration (operation
        /// NewSubscription, Live, Succeeded) gets an enrollment in <c>PendingConfirmation</c>, which no statement charges until
        /// the partner confirms it (or <c>ManagedServices:LegacyPurchases = ChargeFrozenPercent</c> is set, without another
        /// migration). The percentage and base are frozen now: the order line's snapshot, else the catalog's current values
        /// (lines bought before MANAGED-01). One per organization and service line, the most recent delivery, as MANAGED-01
        /// counted them. Statements are not touched. Safe to run again: lines already enrolled are skipped and any conflict
        /// with an open enrollment does nothing.
        /// <para>It reads <c>provisioning_operations</c>, which has Row-Level Security: a migration identity that does not own
        /// it (or a script run by another role) would see no rows and insert nothing, silently. So the statement first marks
        /// its own transaction as system work (<c>app.is_system</c>, the setting background jobs use; <c>set_config</c> local:
        /// it ends with the transaction, which the migration or the batch of both statements is).</para>
        /// </summary>
        internal const string BackfillSql = """
            SELECT set_config('app.is_system', 'on', true);
            INSERT INTO managed_plan_enrollments ("Id", "OrganizationId", "ServiceLine", "CatalogItemId", "PlanName", "Sku",
              "PercentOfStatement", "PercentBase", "Status", "Origin", "StartsAt", "EndsAt", "SourceOrderLineId", "SourceOrderId",
              "ConcurrencyStamp", "CreatedAt", "IsDeleted")
            SELECT DISTINCT ON (d.org, d.line) gen_random_uuid(), d.org, d.line, d.item, d.name, d.sku, d.pct, d.base,
              'PendingConfirmation', 'Backfill', d.since, NULL, d.line_id, d.order_id, gen_random_uuid(), now(), FALSE
            FROM (
              SELECT op."OrganizationId" AS org,
                     COALESCE(l."ServiceLine", c."ServiceLine") AS line,
                     l."CatalogItemId" AS item,
                     LEFT(COALESCE(l."ItemName", c."Name", ''), 200) AS name,
                     COALESCE(l."Sku", c."Sku") AS sku,
                     COALESCE(l."PercentOfStatement", CASE WHEN c."PricingModel" = 'PercentOfStatement' THEN c."PercentOfStatement" END) AS pct,
                     COALESCE(l."PercentBase", CASE WHEN c."PricingModel" = 'PercentOfStatement' THEN COALESCE(c."PercentBase", c."ServiceLine") END) AS base,
                     COALESCE(op."CompletedAt", op."CreatedAt") AS since,
                     l."Id" AS line_id, l."OrderId" AS order_id
              FROM provisioning_operations op
              JOIN order_lines l ON l."Id" = op."OrderLineId" AND NOT l."IsDeleted"
              LEFT JOIN catalog_items c ON c."Id" = l."CatalogItemId" AND NOT c."IsDeleted"
              WHERE op."Mode" = 'Live' AND op."Status" = 'Succeeded' AND op."Kind" = 'NewSubscription' AND NOT op."IsDeleted"
                AND (l."ServiceLine" IS NOT NULL OR c."Kind" = 'ManagedService')
            ) AS d
            WHERE d.line IS NOT NULL AND d.pct IS NOT NULL AND d.base IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM managed_plan_enrollments e WHERE e."SourceOrderLineId" = d.line_id)
              AND NOT EXISTS (SELECT 1 FROM managed_plan_enrollments e
                              WHERE e."OrganizationId" = d.org AND e."ServiceLine" = d.line AND e."Origin" = 'Backfill')
            ORDER BY d.org, d.line, d.since DESC
            ON CONFLICT DO NOTHING;
            """;

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The enrollments (and with them every "Finalizar" and "Confirmar") are dropped; MANAGED-01's calculation from
            // the delivered order lines comes back with the previous version of the code. Statements are not touched.
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                migrationBuilder.Sql("DROP POLICY IF EXISTS cspch_tenant_isolation ON managed_plan_enrollments;");
            }
            migrationBuilder.DropTable(
                name: "managed_plan_enrollments");
        }
    }
}
