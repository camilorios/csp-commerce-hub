using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CspCommerce.Api.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseTermsAndNewSubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PurchaseTermsAcceptedAt",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PurchaseTermsAcceptedBy",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PurchaseTermsVersion",
                table: "orders",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PartnerCenterOrderId",
                table: "customer_subscriptions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PendingSourceSince",
                table: "customer_subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PurchasedAt",
                table: "customer_subscriptions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceOrderId",
                table: "customer_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceOrderLineId",
                table: "customer_subscriptions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_customer_subscriptions_SourceOrderLineId",
                table: "customer_subscriptions",
                column: "SourceOrderLineId",
                unique: true,
                filter: "\"SourceOrderLineId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_customer_subscriptions_SourceOrderLineId",
                table: "customer_subscriptions");

            migrationBuilder.DropColumn(
                name: "PurchaseTermsAcceptedAt",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "PurchaseTermsAcceptedBy",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "PurchaseTermsVersion",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "PartnerCenterOrderId",
                table: "customer_subscriptions");

            migrationBuilder.DropColumn(
                name: "PendingSourceSince",
                table: "customer_subscriptions");

            migrationBuilder.DropColumn(
                name: "PurchasedAt",
                table: "customer_subscriptions");

            migrationBuilder.DropColumn(
                name: "SourceOrderId",
                table: "customer_subscriptions");

            migrationBuilder.DropColumn(
                name: "SourceOrderLineId",
                table: "customer_subscriptions");
        }
    }
}
