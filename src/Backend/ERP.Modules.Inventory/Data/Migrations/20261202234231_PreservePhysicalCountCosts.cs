using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Inventory.Data.Migrations
{
    /// <inheritdoc />
    public partial class PreservePhysicalCountCosts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "applied_unit_cost",
                schema: "inventory",
                table: "physical_counts",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            // El costo anterior de un conteo aplicado era el del ajuste. Recuperar el promedio de su secuencia de captura.
            migrationBuilder.Sql("""
                ALTER TABLE inventory.physical_counts NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE inventory.inventory_movements NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE inventory.inventory_movement_lines NO FORCE ROW LEVEL SECURITY;

                UPDATE inventory.physical_counts AS c
                SET applied_unit_cost = c.unit_cost,
                    unit_cost = CASE
                        WHEN c.counted < c.recorded THEN c.unit_cost
                        WHEN c.balance_sequence = 0 AND c.recorded = 0 THEN 0
                        ELSE COALESCE((
                        SELECT l.average_cost_after
                        FROM inventory.inventory_movement_lines AS l
                        JOIN inventory.inventory_movements AS m
                          ON m.tenant_id = l.tenant_id AND m.id = l.movement_id
                        WHERE l.tenant_id = c.tenant_id AND l.product_id = c.product_id
                          AND m.warehouse_id = c.warehouse_id AND l.sequence = c.balance_sequence
                    ), c.unit_cost)
                    END
                WHERE c.movement_id IS NOT NULL;

                ALTER TABLE inventory.inventory_movement_lines FORCE ROW LEVEL SECURITY;
                ALTER TABLE inventory.inventory_movements FORCE ROW LEVEL SECURITY;
                ALTER TABLE inventory.physical_counts FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE inventory.physical_counts NO FORCE ROW LEVEL SECURITY;
                UPDATE inventory.physical_counts SET unit_cost = applied_unit_cost
                WHERE applied_unit_cost IS NOT NULL;
                ALTER TABLE inventory.physical_counts FORCE ROW LEVEL SECURITY;
                """);

            migrationBuilder.DropColumn(
                name: "applied_unit_cost",
                schema: "inventory",
                table: "physical_counts");
        }
    }
}
