using System;
using Microsoft.EntityFrameworkCore.Migrations;
using ERP.Infrastructure.Persistence;

#nullable disable

namespace ERP.Modules.Inventory.Data.Migrations
{
    /// <inheritdoc />
    public partial class InventoryProduction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "production_recipes",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    family_id = table.Column<Guid>(type: "uuid", nullable: false),
                    previous_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    yield = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    waste_percent = table.Column<decimal>(type: "numeric(8,4)", precision: 8, scale: 4, nullable: false),
                    indirect_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    materials_account = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    finished_goods_account = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    overhead_account = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    status_changed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    status_changed_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_recipes", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_production_recipe_values", "version > 0 AND yield > 0 AND waste_percent >= 0 AND waste_percent < 100 AND indirect_cost >= 0");
                    table.ForeignKey(
                        name: "fk_production_recipes_production_recipes_tenant_id_previous_ve",
                        columns: x => new { x.tenant_id, x.previous_version_id },
                        principalSchema: "inventory",
                        principalTable: "production_recipes",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_recipes_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_orders",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipe_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    planned_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    expected_overhead_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    completion_date = table.Column<DateOnly>(type: "date", nullable: true),
                    actual_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    material_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    overhead_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    total_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    consumption_movement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    receipt_movement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    completion_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    cancellation_date = table.Column<DateOnly>(type: "date", nullable: true),
                    cancellation_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    cancellation_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    consumption_return_id = table.Column<Guid>(type: "uuid", nullable: true),
                    receipt_return_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancelled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_orders", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_production_cancellation_trace", "status <> 'Cancelled' OR (cancelled_at_utc IS NOT NULL AND cancellation_fingerprint IS NOT NULL AND consumption_return_id IS NOT NULL AND receipt_return_id IS NOT NULL AND reversal_journal_entry_id IS NOT NULL)");
                    table.CheckConstraint("ck_production_order_quantities", "planned_quantity > 0 AND expected_overhead_cost >= 0 AND (actual_quantity IS NULL OR actual_quantity > 0) AND (material_cost IS NULL OR material_cost >= 0) AND (overhead_cost IS NULL OR overhead_cost >= 0) AND (total_cost IS NULL OR total_cost > 0)");
                    table.CheckConstraint("ck_production_order_trace", "(status = 'Draft' AND completed_at_utc IS NULL AND journal_entry_id IS NULL) OR (status IN ('Completed', 'Cancelled') AND completed_at_utc IS NOT NULL AND journal_entry_id IS NOT NULL AND consumption_movement_id IS NOT NULL AND receipt_movement_id IS NOT NULL AND total_cost IS NOT NULL AND actual_quantity IS NOT NULL AND completion_fingerprint IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_production_orders_inventory_movements_tenant_id_consumption",
                        columns: x => new { x.tenant_id, x.consumption_movement_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_orders_inventory_movements_tenant_id_consumption1",
                        columns: x => new { x.tenant_id, x.consumption_return_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_orders_inventory_movements_tenant_id_receipt_mov",
                        columns: x => new { x.tenant_id, x.receipt_movement_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_orders_inventory_movements_tenant_id_receipt_ret",
                        columns: x => new { x.tenant_id, x.receipt_return_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_orders_production_recipes_tenant_id_recipe_id",
                        columns: x => new { x.tenant_id, x.recipe_id },
                        principalSchema: "inventory",
                        principalTable: "production_recipes",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_orders_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_orders_warehouses_tenant_id_warehouse_id",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalSchema: "inventory",
                        principalTable: "warehouses",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_recipe_components",
                schema: "inventory",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipe_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_recipe_components", x => new { x.tenant_id, x.recipe_id, x.product_id });
                    table.CheckConstraint("ck_production_component_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_production_recipe_components_production_recipes_tenant_id_r",
                        columns: x => new { x.tenant_id, x.recipe_id },
                        principalSchema: "inventory",
                        principalTable: "production_recipes",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_recipe_components_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "production_order_materials",
                schema: "inventory",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expected_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    expected_unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    expected_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    actual_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    actual_unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    actual_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_production_order_materials", x => new { x.tenant_id, x.order_id, x.product_id });
                    table.CheckConstraint("ck_production_order_material_values", "expected_quantity > 0 AND expected_unit_cost >= 0 AND expected_cost >= 0 AND (actual_quantity IS NULL OR actual_quantity >= 0) AND (actual_cost IS NULL OR actual_cost >= 0)");
                    table.ForeignKey(
                        name: "fk_production_order_materials_production_orders_tenant_id_orde",
                        columns: x => new { x.tenant_id, x.order_id },
                        principalSchema: "inventory",
                        principalTable: "production_orders",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_production_order_materials_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_production_order_materials_tenant_id_product_id",
                schema: "inventory",
                table: "production_order_materials",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_consumption_movement_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "consumption_movement_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_consumption_return_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "consumption_return_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_date_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "date", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_product_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_receipt_movement_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "receipt_movement_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_receipt_return_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "receipt_return_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_recipe_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "recipe_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_orders_tenant_id_warehouse_id",
                schema: "inventory",
                table: "production_orders",
                columns: new[] { "tenant_id", "warehouse_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_recipe_components_tenant_id_product_id",
                schema: "inventory",
                table: "production_recipe_components",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_recipes_tenant_id_code",
                schema: "inventory",
                table: "production_recipes",
                columns: new[] { "tenant_id", "code" },
                unique: true,
                filter: "is_active");

            migrationBuilder.CreateIndex(
                name: "ix_production_recipes_tenant_id_code_version",
                schema: "inventory",
                table: "production_recipes",
                columns: new[] { "tenant_id", "code", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_recipes_tenant_id_family_id_version",
                schema: "inventory",
                table: "production_recipes",
                columns: new[] { "tenant_id", "family_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_production_recipes_tenant_id_previous_version_id",
                schema: "inventory",
                table: "production_recipes",
                columns: new[] { "tenant_id", "previous_version_id" });

            migrationBuilder.CreateIndex(
                name: "ix_production_recipes_tenant_id_product_id",
                schema: "inventory",
                table: "production_recipes",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "production_recipes"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "production_recipe_components"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "production_orders"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "production_order_materials"));
            migrationBuilder.Sql("REVOKE DELETE ON inventory.production_recipes, inventory.production_recipe_components, inventory.production_orders, inventory.production_order_materials FROM erp_runtime; REVOKE UPDATE ON inventory.production_recipe_components FROM erp_runtime;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "production_order_materials",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "production_recipe_components",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "production_orders",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "production_recipes",
                schema: "inventory");
        }
    }
}
