using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AutoProvisionGuards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "IdempotencyKey",
                table: "provisioning_operations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "feature_activations",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ActivatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_feature_activations", x => x.Key);
                });

            migrationBuilder.CreateIndex(
                name: "IX_provisioning_operations_one_active_live_per_line",
                table: "provisioning_operations",
                column: "OrderLineId",
                unique: true,
                filter: "\"Mode\" = 'Live' AND \"Status\" IN ('Pending', 'InProgress', 'Succeeded', 'Accepted', 'NeedsReconciliation') AND NOT \"IsDeleted\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "feature_activations");

            migrationBuilder.DropIndex(
                name: "IX_provisioning_operations_one_active_live_per_line",
                table: "provisioning_operations");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "provisioning_operations");
        }
    }
}
