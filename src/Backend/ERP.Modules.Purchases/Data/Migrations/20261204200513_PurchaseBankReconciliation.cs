using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Purchases.Data.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseBankReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "purchase_payment_id",
                schema: "purchases",
                table: "bank_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reconciled_at_utc",
                schema: "purchases",
                table: "bank_movements",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "reconciled_by",
                schema: "purchases",
                table: "bank_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_purchase_payments_tenant_id_id",
                schema: "purchases",
                table: "purchase_payments",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_bank_movements_tenant_id_purchase_payment_id",
                schema: "purchases",
                table: "bank_movements",
                columns: new[] { "tenant_id", "purchase_payment_id" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_movements_reconciliation",
                schema: "purchases",
                table: "bank_movements",
                sql: "(purchase_payment_id IS NULL AND reconciled_at_utc IS NULL AND reconciled_by IS NULL) OR (purchase_payment_id IS NOT NULL AND reconciled_at_utc IS NOT NULL AND amount < 0)");

            migrationBuilder.AddForeignKey(
                name: "fk_bank_movements_purchase_payments_tenant_id_purchase_payment",
                schema: "purchases",
                table: "bank_movements",
                columns: new[] { "tenant_id", "purchase_payment_id" },
                principalSchema: "purchases",
                principalTable: "purchase_payments",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_bank_movements_purchase_payments_tenant_id_purchase_payment",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_purchase_payments_tenant_id_id",
                schema: "purchases",
                table: "purchase_payments");

            migrationBuilder.DropIndex(
                name: "ix_bank_movements_tenant_id_purchase_payment_id",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_movements_reconciliation",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "purchase_payment_id",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "reconciled_at_utc",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "reconciled_by",
                schema: "purchases",
                table: "bank_movements");
        }
    }
}
