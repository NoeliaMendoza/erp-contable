using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Inventory.Data.Migrations
{
    /// <inheritdoc />
    public partial class InventoryLotAndSerialTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "tracking_mode",
                schema: "inventory",
                table: "products",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_inventory_movement_lines_tenant_id_id",
                schema: "inventory",
                table: "inventory_movement_lines",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateTable(
                name: "product_serials",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    receipt_unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_serials", x => x.id);
                    table.UniqueConstraint("ak_product_serials_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_product_serials_cost", "receipt_unit_cost >= 0");
                    table.CheckConstraint("ck_product_serials_number", "length(btrim(serial_number)) > 0");
                    table.CheckConstraint("ck_product_serials_status", "status IN ('Available', 'Sold', 'ReturnedToSupplier')");
                    table.ForeignKey(
                        name: "fk_product_serials_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_product_serials_warehouses_tenant_id_warehouse_id",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalSchema: "inventory",
                        principalTable: "warehouses",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_lot_balances",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    expiration_date = table.Column<DateOnly>(type: "date", nullable: false),
                    quantity_on_hand = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    receipt_unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_lot_balances", x => x.id);
                    table.UniqueConstraint("ak_stock_lot_balances_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_stock_lot_balances_amounts", "quantity_on_hand >= 0 AND receipt_unit_cost >= 0");
                    table.CheckConstraint("ck_stock_lot_balances_code", "length(btrim(lot_code)) > 0");
                    table.ForeignKey(
                        name: "fk_stock_lot_balances_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_lot_balances_warehouses_tenant_id_warehouse_id",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalSchema: "inventory",
                        principalTable: "warehouses",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_movement_line_serials",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    movement_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    receipt_unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_movement_line_serials", x => x.id);
                    table.CheckConstraint("ck_inventory_movement_line_serials_cost", "receipt_unit_cost >= 0");
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_serials_inventory_movement_lines_te",
                        columns: x => new { x.tenant_id, x.movement_line_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movement_lines",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_serials_inventory_movements_tenant_",
                        columns: x => new { x.tenant_id, x.movement_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_serials_product_serials_tenant_id_s",
                        columns: x => new { x.tenant_id, x.serial_id },
                        principalSchema: "inventory",
                        principalTable: "product_serials",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_serials_products_tenant_id_product_",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "inventory_movement_line_lots",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    movement_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    expiration_date = table.Column<DateOnly>(type: "date", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    receipt_unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_movement_line_lots", x => x.id);
                    table.CheckConstraint("ck_inventory_movement_line_lots_amounts", "quantity > 0 AND receipt_unit_cost >= 0");
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_lots_inventory_movement_lines_tenan",
                        columns: x => new { x.tenant_id, x.movement_line_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movement_lines",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_lots_inventory_movements_tenant_id_",
                        columns: x => new { x.tenant_id, x.movement_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_lots_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_inventory_movement_line_lots_stock_lot_balances_tenant_id_l",
                        columns: x => new { x.tenant_id, x.lot_id },
                        principalSchema: "inventory",
                        principalTable: "stock_lot_balances",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_products_tracking_mode",
                schema: "inventory",
                table: "products",
                sql: "tracking_mode IN ('None', 'Lot', 'Serial') AND (tracking_mode = 'None' OR tracks_inventory)");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_lots_tenant_id_lot_id",
                schema: "inventory",
                table: "inventory_movement_line_lots",
                columns: new[] { "tenant_id", "lot_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_lots_tenant_id_movement_id",
                schema: "inventory",
                table: "inventory_movement_line_lots",
                columns: new[] { "tenant_id", "movement_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_lots_tenant_id_movement_line_id_lot",
                schema: "inventory",
                table: "inventory_movement_line_lots",
                columns: new[] { "tenant_id", "movement_line_id", "lot_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_lots_tenant_id_product_id",
                schema: "inventory",
                table: "inventory_movement_line_lots",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_serials_tenant_id_movement_id",
                schema: "inventory",
                table: "inventory_movement_line_serials",
                columns: new[] { "tenant_id", "movement_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_serials_tenant_id_movement_line_id_",
                schema: "inventory",
                table: "inventory_movement_line_serials",
                columns: new[] { "tenant_id", "movement_line_id", "serial_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_serials_tenant_id_product_id",
                schema: "inventory",
                table: "inventory_movement_line_serials",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_inventory_movement_line_serials_tenant_id_serial_id",
                schema: "inventory",
                table: "inventory_movement_line_serials",
                columns: new[] { "tenant_id", "serial_id" });

            migrationBuilder.CreateIndex(
                name: "ix_product_serials_tenant_id_product_id_serial_number",
                schema: "inventory",
                table: "product_serials",
                columns: new[] { "tenant_id", "product_id", "serial_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_product_serials_tenant_id_warehouse_id_product_id_status",
                schema: "inventory",
                table: "product_serials",
                columns: new[] { "tenant_id", "warehouse_id", "product_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_lot_balances_tenant_id_product_id",
                schema: "inventory",
                table: "stock_lot_balances",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_lot_balances_tenant_id_warehouse_id_product_id_expira",
                schema: "inventory",
                table: "stock_lot_balances",
                columns: new[] { "tenant_id", "warehouse_id", "product_id", "expiration_date" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_lot_balances_tenant_id_warehouse_id_product_id_lot_co",
                schema: "inventory",
                table: "stock_lot_balances",
                columns: new[] { "tenant_id", "warehouse_id", "product_id", "lot_code" },
                unique: true);

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "stock_lot_balances"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "product_serials"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "inventory_movement_line_lots"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "inventory_movement_line_serials"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "inventory_movement_line_lots",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "inventory_movement_line_serials",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "stock_lot_balances",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "product_serials",
                schema: "inventory");

            migrationBuilder.DropCheckConstraint(
                name: "ck_products_tracking_mode",
                schema: "inventory",
                table: "products");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_inventory_movement_lines_tenant_id_id",
                schema: "inventory",
                table: "inventory_movement_lines");

            migrationBuilder.DropColumn(
                name: "tracking_mode",
                schema: "inventory",
                table: "products");
        }
    }
}
