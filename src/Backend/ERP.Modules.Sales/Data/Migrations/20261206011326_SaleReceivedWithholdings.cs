using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Sales.Data.Migrations
{
    /// <inheritdoc />
    public partial class SaleReceivedWithholdings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "received_withholdings",
                schema: "sales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                    withholding_date = table.Column<DateOnly>(type: "date", nullable: false),
                    authorization = table.Column<string>(type: "character varying(49)", maxLength: 49, nullable: false),
                    income_tax = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    vat = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_received_withholdings", x => x.id);
                    table.CheckConstraint("ck_received_withholdings_amount", "income_tax >= 0 AND vat >= 0 AND (income_tax > 0 OR vat > 0)");
                    table.ForeignKey(
                        name: "fk_received_withholdings_sales_tenant_id_sale_id",
                        columns: x => new { x.tenant_id, x.sale_id },
                        principalSchema: "sales",
                        principalTable: "sales",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_received_withholdings_tenant_id_sale_id_authorization",
                schema: "sales",
                table: "received_withholdings",
                columns: new[] { "tenant_id", "sale_id", "authorization" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_received_withholdings_tenant_id_withholding_date",
                schema: "sales",
                table: "received_withholdings",
                columns: new[] { "tenant_id", "withholding_date" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("sales", "received_withholdings"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "received_withholdings",
                schema: "sales");
        }
    }
}
