using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Sales.Data.Migrations
{
    /// <inheritdoc />
    public partial class SaleReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sale_lines_tenant_id_sale_id",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_sale_lines_tenant_id_sale_id_id",
                schema: "sales",
                table: "sale_lines",
                columns: new[] { "tenant_id", "sale_id", "id" });

            migrationBuilder.CreateTable(
                name: "sale_returns",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    return_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    stock_movement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stock_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_returns", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_sale_returns_tenant_id_sale_id_id", x => new { x.tenant_id, x.sale_id, x.id });
                    table.CheckConstraint("ck_sale_returns_reason", "length(btrim(reason)) > 0");
                    table.CheckConstraint("ck_sale_returns_stock_cost", "stock_cost >= 0");
                    table.ForeignKey(
                        name: "fk_sale_returns_sales_tenant_id_sale_id",
                        columns: x => new { x.tenant_id, x.sale_id },
                        principalSchema: "sales",
                        principalTable: "sales",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sale_return_lines",
                schema: "sales",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_return_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    subtotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    tax = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    discount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_return_lines", x => new { x.tenant_id, x.sale_return_id, x.sale_line_id });
                    table.CheckConstraint("ck_sale_return_lines_amounts", "quantity > 0 AND subtotal >= 0 AND tax >= 0 AND discount >= 0");
                    table.ForeignKey(
                        name: "fk_sale_return_lines_sale_lines_tenant_id_sale_id_sale_line_id",
                        columns: x => new { x.tenant_id, x.sale_id, x.sale_line_id },
                        principalSchema: "sales",
                        principalTable: "sale_lines",
                        principalColumns: new[] { "tenant_id", "sale_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_sale_return_lines_sale_returns_tenant_id_sale_id_sale_retur",
                        columns: x => new { x.tenant_id, x.sale_id, x.sale_return_id },
                        principalSchema: "sales",
                        principalTable: "sale_returns",
                        principalColumns: new[] { "tenant_id", "sale_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sale_return_lines_tenant_id_sale_id_sale_line_id",
                schema: "sales",
                table: "sale_return_lines",
                columns: new[] { "tenant_id", "sale_id", "sale_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sale_return_lines_tenant_id_sale_id_sale_return_id",
                schema: "sales",
                table: "sale_return_lines",
                columns: new[] { "tenant_id", "sale_id", "sale_return_id" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("sales", "sale_returns"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("sales", "sale_return_lines"));
            migrationBuilder.Sql($"""
                REVOKE UPDATE, DELETE ON sales.sale_returns, sales.sale_return_lines FROM {RlsSql.RuntimeRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sale_return_lines",
                schema: "sales");

            migrationBuilder.DropTable(
                name: "sale_returns",
                schema: "sales");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_sale_lines_tenant_id_sale_id_id",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.CreateIndex(
                name: "ix_sale_lines_tenant_id_sale_id",
                schema: "sales",
                table: "sale_lines",
                columns: new[] { "tenant_id", "sale_id" });
        }
    }
}
