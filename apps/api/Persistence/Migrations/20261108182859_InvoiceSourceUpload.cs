using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceSourceUpload : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "partner_invoices",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                // Every invoice ingested before this migration came from Microsoft Graph.
                defaultValue: "Graph");

            migrationBuilder.AddColumn<string>(
                name: "SourceFileName",
                table: "partner_invoices",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Source",
                table: "partner_invoices");

            migrationBuilder.DropColumn(
                name: "SourceFileName",
                table: "partner_invoices");
        }
    }
}
