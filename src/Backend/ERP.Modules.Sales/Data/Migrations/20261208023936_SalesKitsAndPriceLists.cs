using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Sales.Data.Migrations
{
    /// <inheritdoc />
    public partial class SalesKitsAndPriceLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "lot_allocations_json",
                schema: "sales",
                table: "sale_return_lines",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "lot_allocations_json",
                schema: "sales",
                table: "sale_lines",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "price_list_code",
                schema: "sales",
                table: "sale_lines",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "sales",
                table: "sale_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "price_overridden",
                schema: "sales",
                table: "sale_lines",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "suggested_unit_price",
                schema: "sales",
                table: "sale_lines",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "price_list_id",
                schema: "sales",
                table: "customers",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "sale_line_components",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    component_product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    component_sku = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    component_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    quantity_per_kit = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    total_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sale_line_components", x => x.id);
                    table.CheckConstraint("ck_sale_line_components_quantities", "quantity_per_kit > 0 AND total_quantity > 0");
                    table.ForeignKey(
                        name: "fk_sale_line_components_sale_lines_tenant_id_sale_id_sale_line",
                        columns: x => new { x.tenant_id, x.sale_id, x.sale_line_id },
                        principalSchema: "sales",
                        principalTable: "sale_lines",
                        principalColumns: new[] { "tenant_id", "sale_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_sale_line_components_sales_tenant_id_sale_id",
                        columns: x => new { x.tenant_id, x.sale_id },
                        principalSchema: "sales",
                        principalTable: "sales",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_sale_line_components_tenant_id_sale_id_sale_line_id",
                schema: "sales",
                table: "sale_line_components",
                columns: new[] { "tenant_id", "sale_id", "sale_line_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sale_line_components_tenant_id_sale_line_id_component_produ",
                schema: "sales",
                table: "sale_line_components",
                columns: new[] { "tenant_id", "sale_line_id", "component_product_id" },
                unique: true);

            migrationBuilder.Sql("UPDATE sales.sale_lines SET suggested_unit_price = unit_price WHERE suggested_unit_price = 0;");
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("sales", "sale_line_components"));
            migrationBuilder.Sql($"REVOKE UPDATE, DELETE ON sales.sale_line_components FROM {RlsSql.RuntimeRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sale_line_components",
                schema: "sales");

            migrationBuilder.DropColumn(
                name: "lot_allocations_json",
                schema: "sales",
                table: "sale_return_lines");

            migrationBuilder.DropColumn(
                name: "lot_allocations_json",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "price_list_code",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "price_overridden",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "suggested_unit_price",
                schema: "sales",
                table: "sale_lines");

            migrationBuilder.DropColumn(
                name: "price_list_id",
                schema: "sales",
                table: "customers");
        }
    }
}
