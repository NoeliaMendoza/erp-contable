using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Sales.Data.Migrations
{
    /// <inheritdoc />
    public partial class SaleBankCollections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sale_collections",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    bank_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    balance_after = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_collections", x => x.id);
                    table.CheckConstraint("ck_sale_collections_amount", "amount > 0 AND balance_after >= 0");
                    table.CheckConstraint("ck_sale_collections_reference", "length(btrim(reference)) > 0");
                    table.ForeignKey(
                        name: "fk_sale_collections_sales_tenant_id_sale_id",
                        columns: x => new { x.tenant_id, x.sale_id },
                        principalSchema: "sales",
                        principalTable: "sales",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sale_collections_tenant_id_idempotency_key",
                schema: "sales",
                table: "sale_collections",
                columns: new[] { "tenant_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sale_collections_tenant_id_journal_entry_id",
                schema: "sales",
                table: "sale_collections",
                columns: new[] { "tenant_id", "journal_entry_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_sale_collections_tenant_id_sale_id",
                schema: "sales",
                table: "sale_collections",
                columns: new[] { "tenant_id", "sale_id" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("sales", "sale_collections"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sale_collections",
                schema: "sales");
        }
    }
}
