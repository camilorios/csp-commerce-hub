using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogSync02 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ItemsCleaned",
                table: "sync_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ItemsSkipped",
                table: "sync_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ItemsCleaned",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "ItemsSkipped",
                table: "sync_runs");
        }
    }
}
