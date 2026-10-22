using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StatementLineCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "statement_lines",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "License");

            // Backfill existing lines: manual adjustments, and Azure charges identified by their reconciliation line.
            migrationBuilder.Sql("UPDATE statement_lines SET \"Category\" = 'Adjustment' WHERE \"Kind\" = 'Adjustment';");
            migrationBuilder.Sql(@"UPDATE statement_lines SET ""Category"" = 'AzureConsumption'
WHERE ""Kind"" = 'Charge' AND ""ReconciliationLineId"" IN (
  SELECT ""Id"" FROM reconciliation_lines WHERE ""ProductId"" = 'DZH318Z0BPS6' OR ""ProductName"" LIKE '%Azure%');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Category",
                table: "statement_lines");
        }
    }
}
