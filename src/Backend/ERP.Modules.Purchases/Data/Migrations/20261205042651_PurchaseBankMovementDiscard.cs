using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Purchases.Data.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseBankMovementDiscard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "discard_reason",
                schema: "purchases",
                table: "bank_movements",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "discarded_at_utc",
                schema: "purchases",
                table: "bank_movements",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "discarded_by",
                schema: "purchases",
                table: "bank_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_movements_discard",
                schema: "purchases",
                table: "bank_movements",
                sql: "(discarded_at_utc IS NULL AND discard_reason IS NULL AND discarded_by IS NULL) OR (discarded_at_utc IS NOT NULL AND discard_reason IS NOT NULL AND length(btrim(discard_reason)) > 0 AND purchase_payment_id IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_movements_discard",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "discard_reason",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "discarded_at_utc",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "discarded_by",
                schema: "purchases",
                table: "bank_movements");
        }
    }
}
