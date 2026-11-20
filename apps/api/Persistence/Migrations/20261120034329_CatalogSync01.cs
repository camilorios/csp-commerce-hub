using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CatalogSync01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ItemsRetired",
                table: "sync_runs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "MicrosoftName",
                table: "catalog_items",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnavailableReason",
                table: "catalog_items",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UnavailableSince",
                table: "catalog_items",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ItemsRetired",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "MicrosoftName",
                table: "catalog_items");

            migrationBuilder.DropColumn(
                name: "UnavailableReason",
                table: "catalog_items");

            migrationBuilder.DropColumn(
                name: "UnavailableSince",
                table: "catalog_items");
        }
    }
}
