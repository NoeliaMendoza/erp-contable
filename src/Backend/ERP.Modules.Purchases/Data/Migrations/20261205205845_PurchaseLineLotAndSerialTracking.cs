using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Purchases.Data.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseLineLotAndSerialTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "ak_purchase_lines_tenant_id_id",
                schema: "purchases",
                table: "purchase_lines",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.CreateTable(
                name: "purchase_line_lots",
                schema: "purchases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    expiration_date = table.Column<DateOnly>(type: "date", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_line_lots", x => x.id);
                    table.CheckConstraint("ck_purchase_line_lots_quantity", "quantity > 0 AND length(btrim(lot_code)) > 0");
                    table.ForeignKey(
                        name: "fk_purchase_line_lots_purchase_lines_tenant_id_purchase_line_id",
                        columns: x => new { x.tenant_id, x.purchase_line_id },
                        principalSchema: "purchases",
                        principalTable: "purchase_lines",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_line_lots_purchases_tenant_id_purchase_id",
                        columns: x => new { x.tenant_id, x.purchase_id },
                        principalSchema: "purchases",
                        principalTable: "purchases",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "purchase_line_serials",
                schema: "purchases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                    serial_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_line_serials", x => x.id);
                    table.CheckConstraint("ck_purchase_line_serials_number", "length(btrim(serial_number)) > 0");
                    table.ForeignKey(
                        name: "fk_purchase_line_serials_purchase_lines_tenant_id_purchase_lin",
                        columns: x => new { x.tenant_id, x.purchase_line_id },
                        principalSchema: "purchases",
                        principalTable: "purchase_lines",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_purchase_line_serials_purchases_tenant_id_purchase_id",
                        columns: x => new { x.tenant_id, x.purchase_id },
                        principalSchema: "purchases",
                        principalTable: "purchases",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_line_lots_tenant_id_purchase_id",
                schema: "purchases",
                table: "purchase_line_lots",
                columns: new[] { "tenant_id", "purchase_id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_line_lots_tenant_id_purchase_line_id_lot_code",
                schema: "purchases",
                table: "purchase_line_lots",
                columns: new[] { "tenant_id", "purchase_line_id", "lot_code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_purchase_line_serials_tenant_id_purchase_id",
                schema: "purchases",
                table: "purchase_line_serials",
                columns: new[] { "tenant_id", "purchase_id" });

            migrationBuilder.CreateIndex(
                name: "ix_purchase_line_serials_tenant_id_purchase_line_id_serial_num",
                schema: "purchases",
                table: "purchase_line_serials",
                columns: new[] { "tenant_id", "purchase_line_id", "serial_number" },
                unique: true);

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("purchases", "purchase_line_lots"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("purchases", "purchase_line_serials"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "purchase_line_lots",
                schema: "purchases");

            migrationBuilder.DropTable(
                name: "purchase_line_serials",
                schema: "purchases");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_purchase_lines_tenant_id_id",
                schema: "purchases",
                table: "purchase_lines");
        }
    }
}
