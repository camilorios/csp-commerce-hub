using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ChangeLogApplied01 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "subscription_change_log",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_subscription_change_log_IdempotencyKey",
                table: "subscription_change_log",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_subscription_change_log_OrderId",
                table: "subscription_change_log",
                column: "OrderId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_subscription_change_log_IdempotencyKey",
                table: "subscription_change_log");

            migrationBuilder.DropIndex(
                name: "IX_subscription_change_log_OrderId",
                table: "subscription_change_log");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "subscription_change_log");
        }
    }
}
