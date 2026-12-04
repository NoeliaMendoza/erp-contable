using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Purchases.Data.Migrations
{
    /// <inheritdoc />
    public partial class PurchasePaymentBankDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "bank_account_id",
                schema: "purchases",
                table: "purchase_payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "method",
                schema: "purchases",
                table: "purchase_payments",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Cash");

            migrationBuilder.AddColumn<string>(
                name: "reference",
                schema: "purchases",
                table: "purchase_payments",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "bank_accounts",
                schema: "purchases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    last_four = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    ledger_account_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bank_accounts", x => x.id);
                    table.UniqueConstraint("ak_bank_accounts_tenant_id_id", x => new { x.tenant_id, x.id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_payments_tenant_id_bank_account_id",
                schema: "purchases",
                table: "purchase_payments",
                columns: new[] { "tenant_id", "bank_account_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_payments_method_details",
                schema: "purchases",
                table: "purchase_payments",
                sql: "(method = 'Cash' AND bank_account_id IS NULL) OR (method = 'BankTransfer' AND bank_account_id IS NOT NULL AND reference IS NOT NULL AND length(btrim(reference)) > 0)");

            migrationBuilder.AddForeignKey(
                name: "fk_purchase_payments_bank_accounts_tenant_id_bank_account_id",
                schema: "purchases",
                table: "purchase_payments",
                columns: new[] { "tenant_id", "bank_account_id" },
                principalSchema: "purchases",
                principalTable: "bank_accounts",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("purchases", "bank_accounts"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_purchase_payments_bank_accounts_tenant_id_bank_account_id",
                schema: "purchases",
                table: "purchase_payments");

            migrationBuilder.DropTable(
                name: "bank_accounts",
                schema: "purchases");

            migrationBuilder.DropIndex(
                name: "ix_purchase_payments_tenant_id_bank_account_id",
                schema: "purchases",
                table: "purchase_payments");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_payments_method_details",
                schema: "purchases",
                table: "purchase_payments");

            migrationBuilder.DropColumn(
                name: "bank_account_id",
                schema: "purchases",
                table: "purchase_payments");

            migrationBuilder.DropColumn(
                name: "method",
                schema: "purchases",
                table: "purchase_payments");

            migrationBuilder.DropColumn(
                name: "reference",
                schema: "purchases",
                table: "purchase_payments");
        }
    }
}
