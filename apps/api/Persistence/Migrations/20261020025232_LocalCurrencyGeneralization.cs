using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LocalCurrencyGeneralization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "TotalCop",
                table: "orders",
                newName: "TotalLocal");

            migrationBuilder.AddColumn<string>(
                name: "LocalCurrency",
                table: "orders",
                type: "character(3)",
                fixedLength: true,
                maxLength: 3,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LocalCurrency",
                table: "orders");

            migrationBuilder.RenameColumn(
                name: "TotalLocal",
                table: "orders",
                newName: "TotalCop");
        }
    }
}
