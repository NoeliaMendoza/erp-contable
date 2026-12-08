using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Purchases.Data.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseBankJournalReconciliation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_movements_discard",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_movements_reconciliation",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.AddColumn<Guid>(
                name: "journal_entry_id",
                schema: "purchases",
                table: "bank_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "journal_line_number",
                schema: "purchases",
                table: "bank_movements",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_bank_movements_tenant_id_journal_entry_id_journal_line_numb",
                schema: "purchases",
                table: "bank_movements",
                columns: new[] { "tenant_id", "journal_entry_id", "journal_line_number" },
                unique: true,
                filter: "journal_entry_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_movements_discard",
                schema: "purchases",
                table: "bank_movements",
                sql: "(discarded_at_utc IS NULL AND discard_reason IS NULL AND discarded_by IS NULL) OR (discarded_at_utc IS NOT NULL AND discard_reason IS NOT NULL AND length(btrim(discard_reason)) > 0 AND reconciled_at_utc IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_movements_reconciliation",
                schema: "purchases",
                table: "bank_movements",
                sql: "(purchase_payment_id IS NULL AND journal_entry_id IS NULL AND journal_line_number IS NULL AND reconciled_at_utc IS NULL AND reconciled_by IS NULL)\r\nOR (purchase_payment_id IS NOT NULL AND journal_entry_id IS NULL AND journal_line_number IS NULL AND reconciled_at_utc IS NOT NULL AND amount < 0)\r\nOR (purchase_payment_id IS NULL AND journal_entry_id IS NOT NULL AND journal_line_number IS NOT NULL AND journal_line_number > 0 AND reconciled_at_utc IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bank_movements_tenant_id_journal_entry_id_journal_line_numb",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_movements_discard",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bank_movements_reconciliation",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "journal_entry_id",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.DropColumn(
                name: "journal_line_number",
                schema: "purchases",
                table: "bank_movements");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_movements_discard",
                schema: "purchases",
                table: "bank_movements",
                sql: "(discarded_at_utc IS NULL AND discard_reason IS NULL AND discarded_by IS NULL) OR (discarded_at_utc IS NOT NULL AND discard_reason IS NOT NULL AND length(btrim(discard_reason)) > 0 AND purchase_payment_id IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bank_movements_reconciliation",
                schema: "purchases",
                table: "bank_movements",
                sql: "(purchase_payment_id IS NULL AND reconciled_at_utc IS NULL AND reconciled_by IS NULL) OR (purchase_payment_id IS NOT NULL AND reconciled_at_utc IS NOT NULL AND amount < 0)");
        }
    }
}
