using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Accounting.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccountingPostingAccountMap : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "posting_account_map",
                schema: "accounting",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    function = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_posting_account_map", x => new { x.tenant_id, x.function });
                    table.CheckConstraint("ck_posting_account_map_function", "function IN ('Cash', 'Revenue', 'Inventory', 'CostOfGoodsSold', 'VatPurchases', 'VatPayable', 'AccountsReceivable', 'AccountsPayable')");
                    table.ForeignKey(
                        name: "fk_posting_account_map_accounts_tenant_id_account_id",
                        columns: x => new { x.tenant_id, x.account_id },
                        principalSchema: "accounting",
                        principalTable: "accounts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_posting_account_map_tenant_id_account_id",
                schema: "accounting",
                table: "posting_account_map",
                columns: new[] { "tenant_id", "account_id" });

            // ── Seguridad multi-tenant ──
            // Misma política que el resto de tablas por empresa: RLS forzada con denegación por
            // defecto y CRUD para el rol runtime, en esta misma migración (guía de contribución).
            // El USAGE del esquema accounting ya lo concedió InitialAccounting.
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "posting_account_map"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "posting_account_map",
                schema: "accounting");
        }
    }
}
