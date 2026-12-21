using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Inventory.Data.Migrations
{
    /// <inheritdoc />
    public partial class LossPreventionPromotions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "product_promotions",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    discount_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    regular_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    cancelled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_promotions", x => x.id);
                    table.UniqueConstraint("ak_product_promotions_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_product_promotions_discount", "discount_percent >= 1 AND discount_percent <= 90");
                    table.CheckConstraint("ck_product_promotions_name", "length(btrim(name)) > 0");
                    table.CheckConstraint("ck_product_promotions_prices", "unit_price >= 0 AND regular_price > 0 AND unit_price < regular_price");
                    table.CheckConstraint("ck_product_promotions_validity", "valid_from <= valid_to");
                    table.ForeignKey(
                        name: "fk_product_promotions_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_product_promotions_stock_lot_balances_tenant_id_lot_id",
                        columns: x => new { x.tenant_id, x.lot_id },
                        principalSchema: "inventory",
                        principalTable: "stock_lot_balances",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_product_promotions_tenant_id_lot_id",
                schema: "inventory",
                table: "product_promotions",
                columns: new[] { "tenant_id", "lot_id" });

            migrationBuilder.CreateIndex(
                name: "ix_product_promotions_tenant_id_product_id_is_active_valid_fro",
                schema: "inventory",
                table: "product_promotions",
                columns: new[] { "tenant_id", "product_id", "is_active", "valid_from", "valid_to" });

            // Cada empresa ve solo sus ofertas; una oferta se termina, nunca se borra (queda el historial).
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "product_promotions"));
            migrationBuilder.Sql($"REVOKE DELETE ON inventory.product_promotions FROM {RlsSql.RuntimeRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "product_promotions",
                schema: "inventory");
        }
    }
}
