using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Inventory.Data.Migrations
{
    /// <inheritdoc />
    public partial class InventoryKitsVariantsAndPriceLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "variant_group_id",
                schema: "inventory",
                table: "products",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "price_lists",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: true),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_lists", x => x.id);
                    table.UniqueConstraint("ak_price_lists_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_price_lists_code", "length(btrim(code)) > 0");
                    table.CheckConstraint("ck_price_lists_name", "length(btrim(name)) > 0");
                    table.CheckConstraint("ck_price_lists_validity", "valid_from IS NULL OR valid_to IS NULL OR valid_from <= valid_to");
                });

            migrationBuilder.CreateTable(
                name: "product_kit_components",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kit_product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    component_product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_kit_components", x => x.id);
                    table.CheckConstraint("ck_product_kit_components_no_self", "kit_product_id <> component_product_id");
                    table.CheckConstraint("ck_product_kit_components_quantity", "quantity > 0");
                    table.ForeignKey(
                        name: "fk_product_kit_components_products_tenant_id_component_product",
                        columns: x => new { x.tenant_id, x.component_product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_product_kit_components_products_tenant_id_kit_product_id",
                        columns: x => new { x.tenant_id, x.kit_product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "product_variant_attributes",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attribute_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    attribute_value = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_variant_attributes", x => x.id);
                    table.CheckConstraint("ck_product_variant_attributes_text", "length(btrim(attribute_name)) > 0 AND length(btrim(attribute_value)) > 0");
                    table.ForeignKey(
                        name: "fk_product_variant_attributes_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "price_list_items",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    price_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    min_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_price_list_items", x => x.id);
                    table.CheckConstraint("ck_price_list_items_amounts", "min_quantity > 0 AND unit_price >= 0");
                    table.ForeignKey(
                        name: "fk_price_list_items_price_lists_tenant_id_price_list_id",
                        columns: x => new { x.tenant_id, x.price_list_id },
                        principalSchema: "inventory",
                        principalTable: "price_lists",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_price_list_items_products_tenant_id_product_id",
                        columns: x => new { x.tenant_id, x.product_id },
                        principalSchema: "inventory",
                        principalTable: "products",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_products_tenant_id_variant_group_id",
                schema: "inventory",
                table: "products",
                columns: new[] { "tenant_id", "variant_group_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_products_kind_stock",
                schema: "inventory",
                table: "products",
                sql: "kind IN ('Product', 'Service', 'Kit') AND (kind = 'Product' OR NOT tracks_inventory)");

            migrationBuilder.CreateIndex(
                name: "ix_price_list_items_tenant_id_price_list_id_product_id_min_qua",
                schema: "inventory",
                table: "price_list_items",
                columns: new[] { "tenant_id", "price_list_id", "product_id", "min_quantity" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_list_items_tenant_id_product_id",
                schema: "inventory",
                table: "price_list_items",
                columns: new[] { "tenant_id", "product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_tenant_id_code",
                schema: "inventory",
                table: "price_lists",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_price_lists_tenant_id_is_active_valid_from_valid_to",
                schema: "inventory",
                table: "price_lists",
                columns: new[] { "tenant_id", "is_active", "valid_from", "valid_to" });

            migrationBuilder.CreateIndex(
                name: "ix_product_kit_components_tenant_id_component_product_id",
                schema: "inventory",
                table: "product_kit_components",
                columns: new[] { "tenant_id", "component_product_id" });

            migrationBuilder.CreateIndex(
                name: "ix_product_kit_components_tenant_id_kit_product_id_component_p",
                schema: "inventory",
                table: "product_kit_components",
                columns: new[] { "tenant_id", "kit_product_id", "component_product_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_product_variant_attributes_tenant_id_product_id_attribute_n",
                schema: "inventory",
                table: "product_variant_attributes",
                columns: new[] { "tenant_id", "product_id", "attribute_name" },
                unique: true);

            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX ux_product_variant_attributes_tenant_product_upper_name ON inventory.product_variant_attributes (tenant_id, product_id, upper(attribute_name));");
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "price_lists"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "price_list_items"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "product_kit_components"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("inventory", "product_variant_attributes"));
            migrationBuilder.Sql($"REVOKE DELETE ON inventory.price_lists FROM {RlsSql.RuntimeRole};");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "price_list_items",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "product_kit_components",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "product_variant_attributes",
                schema: "inventory");

            migrationBuilder.DropTable(
                name: "price_lists",
                schema: "inventory");

            migrationBuilder.DropIndex(
                name: "ix_products_tenant_id_variant_group_id",
                schema: "inventory",
                table: "products");

            migrationBuilder.DropCheckConstraint(
                name: "ck_products_kind_stock",
                schema: "inventory",
                table: "products");

            migrationBuilder.DropColumn(
                name: "variant_group_id",
                schema: "inventory",
                table: "products");
        }
    }
}
