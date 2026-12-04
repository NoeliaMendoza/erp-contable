using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Inventory.Data.Migrations
{
    /// <inheritdoc />
    public partial class InventoryPhysicalCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "physical_counts",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recorded = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    counted = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    adjustment_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    balance_sequence = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    applied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    applied_by = table.Column<Guid>(type: "uuid", nullable: true),
                    movement_id = table.Column<Guid>(type: "uuid", nullable: true),
                    adjustment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_physical_counts", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_physical_counts_amounts", "recorded >= 0 AND counted >= 0 AND unit_cost >= 0 AND balance_sequence >= 0 AND (adjustment_cost IS NULL OR adjustment_cost >= 0)");
                    table.CheckConstraint("ck_physical_counts_applied_links", "(applied_at IS NULL AND adjustment_cost IS NULL AND adjustment_id IS NULL AND movement_id IS NULL AND journal_entry_id IS NULL) OR (applied_at IS NOT NULL AND ((recorded = counted AND adjustment_cost = 0 AND adjustment_id IS NULL AND movement_id IS NULL AND journal_entry_id IS NULL) OR (recorded <> counted AND adjustment_cost > 0 AND adjustment_id IS NOT NULL AND movement_id IS NOT NULL AND journal_entry_id IS NOT NULL)))");
                    table.ForeignKey(
                        name: "fk_physical_counts_inventory_movements_tenant_id_movement_id",
                        columns: x => new { x.tenant_id, x.movement_id },
                        principalSchema: "inventory",
                        principalTable: "inventory_movements",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_physical_counts_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_physical_counts_warehouses_tenant_id_warehouse_id",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalSchema: "inventory",
                        principalTable: "warehouses",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_physical_counts_tenant_id_movement_id",
                schema: "inventory",
                table: "physical_counts",
                columns: new[] { "tenant_id", "movement_id" });

            migrationBuilder.CreateIndex(
                name: "ix_physical_counts_tenant_id_product_id",
                schema: "inventory",
                table: "physical_counts",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_physical_counts_tenant_id_warehouse_id_product_id_created_at",
                schema: "inventory",
                table: "physical_counts",
                columns: new[] { "tenant_id", "warehouse_id", "product_id", "created_at" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "physical_counts"));
            migrationBuilder.Sql($"""
                REVOKE DELETE ON inventory.physical_counts FROM {RlsSql.RuntimeRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "physical_counts",
                schema: "inventory");
        }
    }
}
