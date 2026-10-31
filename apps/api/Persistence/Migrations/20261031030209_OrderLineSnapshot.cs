using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OrderLineSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BillingCycle",
                table: "order_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ItemName",
                table: "order_lines",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Sku",
                table: "order_lines",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TermDuration",
                table: "order_lines",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            // Existing lines take their snapshot from the catalog item they reference.
            migrationBuilder.Sql(@"UPDATE order_lines SET ""ItemName"" = (SELECT ""Name"" FROM catalog_items c WHERE c.""Id"" = order_lines.""CatalogItemId""),
  ""Sku"" = (SELECT ""Sku"" FROM catalog_items c WHERE c.""Id"" = order_lines.""CatalogItemId""),
  ""TermDuration"" = (SELECT ""TermDuration"" FROM catalog_items c WHERE c.""Id"" = order_lines.""CatalogItemId""),
  ""BillingCycle"" = (SELECT ""BillingCycle"" FROM catalog_items c WHERE c.""Id"" = order_lines.""CatalogItemId"");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BillingCycle",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "ItemName",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "Sku",
                table: "order_lines");

            migrationBuilder.DropColumn(
                name: "TermDuration",
                table: "order_lines");
        }
    }
}
