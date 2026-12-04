using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Sales.Data.Migrations;

[DbContext(typeof(SalesDbContext))]
[Migration("20261203170000_SalesCreditReceivables")]
public sealed class SalesCreditReceivables : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "is_credit", schema: "sales", table: "sales",
            type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<DateOnly>(name: "due_date", schema: "sales", table: "sales",
            type: "date", nullable: true);
        migrationBuilder.CreateIndex(name: "ix_sales_tenant_id_customer_id_due_date", schema: "sales",
            table: "sales", columns: new[] { "tenant_id", "customer_id", "due_date" });
        migrationBuilder.AddCheckConstraint(name: "ck_sales_credit_due_date", schema: "sales", table: "sales",
            sql: "(is_credit = TRUE AND due_date IS NOT NULL) OR (is_credit = FALSE AND due_date IS NULL)");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "ix_sales_tenant_id_customer_id_due_date", schema: "sales", table: "sales");
        migrationBuilder.DropCheckConstraint(name: "ck_sales_credit_due_date", schema: "sales", table: "sales");
        migrationBuilder.DropColumn(name: "due_date", schema: "sales", table: "sales");
        migrationBuilder.DropColumn(name: "is_credit", schema: "sales", table: "sales");
    }
}
