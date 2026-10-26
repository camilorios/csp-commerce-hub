using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobOwnerInstances : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OwnerInstanceId",
                table: "sync_runs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerInstanceId",
                table: "provisioning_operations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerInstanceId",
                table: "partner_invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "worker_instances",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MachineName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    HeartbeatAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_worker_instances", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_worker_instances_HeartbeatAt",
                table: "worker_instances",
                column: "HeartbeatAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "worker_instances");

            migrationBuilder.DropColumn(
                name: "OwnerInstanceId",
                table: "sync_runs");

            migrationBuilder.DropColumn(
                name: "OwnerInstanceId",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "OwnerInstanceId",
                table: "partner_invoices");
        }
    }
}
