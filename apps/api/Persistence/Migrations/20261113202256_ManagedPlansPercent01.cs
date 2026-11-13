using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ManagedPlansPercent01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PercentBase",
                table: "order_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PercentOfStatement",
                table: "order_lines",
                type: "numeric(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ServiceLine",
                table: "order_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PercentBase",
                table: "catalog_items",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PercentOfStatement",
                table: "catalog_items",
                type: "numeric(9,4)",
                precision: 9,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PricingModel",
                table: "catalog_items",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "PerUnit");

            migrationBuilder.AddColumn<string>(
                name: "ServiceLine",
                table: "catalog_items",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                RenameLegacyPlans(migrationBuilder);
                CreateAzurePlans(migrationBuilder);
            }
        }

        // MANAGED-01. The values are frozen here on purpose (a migration must not change when the code does); they match
        // ManagedServicePlans.Templates and LegacyRenames, which the tests check.
        private static string Q(string value) => value is null ? "NULL" : $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

        // Same serialization as the Highlights column's converter, so template text the partner never edited can be recognized.
        private static string Json(params string[] items) => JsonSerializer.Serialize(new List<string>(items), (JsonSerializerOptions)null);

        private sealed record Rename(string OldSku, string NewSku, string NewName, decimal Percent, string OldBestFor, string NewBestFor,
            string OldHighlights, string NewHighlights);

        /// <summary>
        /// Renames the plans of the first managed-services template by SKU, keeping each row (ID, orders, subscriptions and
        /// audiences keep pointing at it). The old Enterprise becomes VIP before the old Professional becomes Enterprise; the
        /// new SKUs carry the service line ("MS-M365-…"), so no rename can hit an existing SKU, and each one is skipped if its
        /// new SKU already exists. Order lines keep their snapshot (name, SKU, price) untouched. Text the partner edited
        /// (best-for, highlights) is kept; template text is replaced by the Microsoft 365 tenant-administration text.
        /// </summary>
        private static void RenameLegacyPlans(MigrationBuilder migrationBuilder)
        {
            Rename[] renames =
            [
                new("MS-ENTERPRISE", "MS-M365-VIP", "VIP", 25m, "Más de 250 empleados", "Atención dedicada y prioritaria para tu tenant",
                    Json("Equipo de cuenta dedicado", "NOC + SOC 24/7", "Gestión multinube", "Cumplimiento HIPAA / PCI / SOX", "vCIO y planificación estratégica", "SLA y reportes a la medida"),
                    Json("Todo lo de Enterprise", "Gerente de cuenta dedicado", "Soporte prioritario 24/7 (N1/N2/N3)", "Gobierno avanzado: Entra ID, Intune y Defender", "SLA y reportes a la medida")),
                new("MS-PROFESSIONAL", "MS-M365-ENTERPRISE", "Enterprise", 15m, "50 a 250 empleados", "Tenant con más usuarios, seguridad y cumplimiento",
                    Json("Mesa de ayuda 24/7 (N1/N2/N3)", "Monitoreo de red + NOC", "Administración de servidores", "Ciberseguridad (EDR + SIEM)", "Respaldo y recuperación ante desastres", "Revisiones trimestrales de negocio"),
                    Json("Todo lo de Business", "Soporte 24/7 (N1/N2)", "Políticas de seguridad y cumplimiento del tenant", "Optimización de licencias y costos", "Revisiones trimestrales")),
                new("MS-ESSENTIAL", "MS-M365-BUSINESS", "Business", 10m, "1 a 50 empleados", "Administración esencial de tu tenant de Microsoft 365",
                    Json("Mesa de ayuda 8x5 (N1/N2)", "Monitoreo de equipos", "Gestión automatizada de parches", "Respaldo básico", "Reporte mensual"),
                    Json("Altas, bajas y cambios de licencias", "Gestión de usuarios, grupos y buzones", "Soporte 8x5 por portal y correo", "Reporte mensual de licenciamiento")),
            ];
            foreach (var r in renames)
            {
                migrationBuilder.Sql($"""
                    UPDATE catalog_items AS c SET
                      "Sku" = {Q(r.NewSku)}, "Name" = {Q(r.NewName)},
                      "PricingModel" = 'PercentOfStatement', "ServiceLine" = 'Microsoft365', "PercentOfStatement" = {r.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture)},
                      "PercentBase" = NULL, "FixedListPriceUsd" = NULL, "IsQuoteOnly" = FALSE, "BelowCostJustification" = NULL,
                      "TermDuration" = NULL, "BillingCycle" = 'monthly', "MinQuantity" = 1, "MaxQuantity" = 1,
                      "BestFor" = CASE WHEN c."BestFor" IS NULL OR c."BestFor" = {Q(r.OldBestFor)} THEN {Q(r.NewBestFor)} ELSE c."BestFor" END,
                      "Highlights" = CASE WHEN c."Highlights" IN ({Q(r.OldHighlights)}, '[]') THEN {Q(r.NewHighlights)} ELSE c."Highlights" END,
                      "ConcurrencyStamp" = gen_random_uuid(), "UpdatedAt" = now()
                    WHERE c."Sku" = {Q(r.OldSku)} AND c."Kind" = 'ManagedService'
                      AND NOT EXISTS (SELECT 1 FROM catalog_items x WHERE x."Sku" = {Q(r.NewSku)});
                    """);
            }
        }

        /// <summary>
        /// Creates the three Azure plans, as drafts the partner reviews and publishes, in the category of the renamed
        /// Microsoft 365 plans. Without those plans (the template was never used) nothing is created here: the console's
        /// template creates all six.
        /// </summary>
        private static void CreateAzurePlans(MigrationBuilder migrationBuilder)
        {
            (string Sku, string Name, decimal Percent, string Badge, string BestFor, string Highlights)[] plans =
            [
                ("MS-AZURE-BUSINESS", "Business", 10m, null, "Operación esencial de tus servicios de Azure",
                    Json("Monitoreo de recursos y alertas", "Gestión de suscripciones y accesos (RBAC)", "Soporte 8x5 por portal y correo", "Reporte mensual de consumo")),
                ("MS-AZURE-ENTERPRISE", "Enterprise", 15m, "Popular", "Cargas productivas con respaldo y optimización de costos",
                    Json("Todo lo de Business", "Soporte 24/7 (N1/N2)", "Respaldo y recuperación", "Optimización de costos (FinOps)", "Revisiones trimestrales de arquitectura")),
                ("MS-AZURE-VIP", "VIP", 25m, null, "Atención dedicada para tus cargas críticas en Azure",
                    Json("Todo lo de Enterprise", "Arquitecto de nube dedicado", "Soporte prioritario 24/7 (N1/N2/N3)", "Seguridad y cumplimiento (Defender for Cloud)", "SLA y reportes a la medida")),
            ];
            foreach (var p in plans)
            {
                migrationBuilder.Sql($"""
                    INSERT INTO catalog_items ("Id", "Sku", "Name", "CategoryId", "Kind", "BillingCycle", "CostUsd", "DefaultMarginPercent",
                      "MinQuantity", "MaxQuantity", "IsPublished", "PublishToAllCustomers", "Badge", "BestFor", "Highlights", "IsFeatured",
                      "IsQuoteOnly", "PricingModel", "ServiceLine", "PercentOfStatement", "ConcurrencyStamp", "CreatedAt", "IsDeleted")
                    SELECT gen_random_uuid(), {Q(p.Sku)}, {Q(p.Name)}, cat."CategoryId", 'ManagedService', 'monthly', 0, 0,
                      1, 1, FALSE, TRUE, {Q(p.Badge)}, {Q(p.BestFor)}, {Q(p.Highlights)}, FALSE,
                      FALSE, 'PercentOfStatement', 'Azure', {p.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture)}, gen_random_uuid(), now(), FALSE
                    FROM (SELECT "CategoryId" FROM catalog_items
                          WHERE "Sku" IN ('MS-M365-BUSINESS', 'MS-M365-ENTERPRISE', 'MS-M365-VIP') AND "Kind" = 'ManagedService' AND NOT "IsDeleted"
                          ORDER BY "Sku" LIMIT 1) AS cat
                    WHERE NOT EXISTS (SELECT 1 FROM catalog_items x WHERE x."Sku" = {Q(p.Sku)});
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (ActiveProvider.Contains("Npgsql", StringComparison.Ordinal))
            {
                // Best effort: the plans get their old SKU and name back (their fixed prices are not restored) and the Azure
                // plans are soft-deleted; no row is removed.
                migrationBuilder.Sql("""
                    UPDATE catalog_items AS c SET "Sku" = m.old_sku, "Name" = m.old_name, "ConcurrencyStamp" = gen_random_uuid(), "UpdatedAt" = now()
                    FROM (VALUES ('MS-M365-BUSINESS', 'MS-ESSENTIAL', 'Essential'), ('MS-M365-ENTERPRISE', 'MS-PROFESSIONAL', 'Professional'),
                                 ('MS-M365-VIP', 'MS-ENTERPRISE', 'Enterprise')) AS m(new_sku, old_sku, old_name)
                    WHERE c."Sku" = m.new_sku AND NOT EXISTS (SELECT 1 FROM catalog_items x WHERE x."Sku" = m.old_sku);
                    """);
                migrationBuilder.Sql("""
                    UPDATE catalog_items SET "IsDeleted" = TRUE, "DeletedAt" = now(), "IsPublished" = FALSE
                    WHERE "Sku" IN ('MS-AZURE-BUSINESS', 'MS-AZURE-ENTERPRISE', 'MS-AZURE-VIP');
                    """);
            }

            migrationBuilder.DropColumn(
                name: "PercentBase",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "PercentOfStatement",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "ServiceLine",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "PercentBase",
                table: "catalog_items");

            migrationBuilder.DropColumn(
                name: "PercentOfStatement",
                table: "catalog_items");

            migrationBuilder.DropColumn(
                name: "PricingModel",
                table: "catalog_items");

            migrationBuilder.DropColumn(
                name: "ServiceLine",
                table: "catalog_items");
        }
    }
}
