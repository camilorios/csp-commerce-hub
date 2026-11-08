using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceIngestProgress : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "IngestAttemptId",
                table: "partner_invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "IngestProcessedLines",
                table: "partner_invoices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "IngestProgressAt",
                table: "partner_invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IngestStage",
                table: "partner_invoices",
                type: "character varying(24)",
                maxLength: 24,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IngestAttemptId",
                table: "partner_invoices");

            migrationBuilder.DropColumn(
                name: "IngestProcessedLines",
                table: "partner_invoices");

            migrationBuilder.DropColumn(
                name: "IngestProgressAt",
                table: "partner_invoices");

            migrationBuilder.DropColumn(
                name: "IngestStage",
                table: "partner_invoices");
        }
    }
}
