using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Sales.Data.Migrations
{
    /// <inheritdoc />
    public partial class SalesInvoiceSimulation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE sales.customers DROP CONSTRAINT IF EXISTS ck_customers_identification_type;");
            migrationBuilder.Sql("""
                UPDATE sales.customers
                SET identification_type = CASE identification_type
                    WHEN 'Ruc' THEN '04'
                    WHEN 'Cedula' THEN '05'
                    WHEN 'Pasaporte' THEN '06'
                    WHEN 'ConsumidorFinal' THEN '07'
                    ELSE identification_type
                END;
                """);

            migrationBuilder.AddColumn<string>(
                name: "access_key",
                schema: "sales",
                table: "sales",
                type: "character varying(49)",
                maxLength: 49,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "emission_point_code",
                schema: "sales",
                table: "sales",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "establishment_code",
                schema: "sales",
                table: "sales",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_schema_version",
                schema: "sales",
                table: "sales",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "invoice_sequential",
                schema: "sales",
                table: "sales",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "invoice_xml",
                schema: "sales",
                table: "sales",
                type: "text",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "identification_type",
                schema: "sales",
                table: "customers",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.CreateTable(
                name: "invoice_sequences",
                schema: "sales",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    establishment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    emission_point_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    last_number = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invoice_sequences", x => new { x.tenant_id, x.establishment_id, x.emission_point_id, x.document_type_code });
                    table.CheckConstraint("ck_invoice_sequences_number", "last_number >= 0 AND last_number <= 999999999");
                });

            migrationBuilder.CreateIndex(
                name: "ix_sales_tenant_id_access_key",
                schema: "sales",
                table: "sales",
                columns: new[] { "tenant_id", "access_key" },
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE sales.customers
                    ADD CONSTRAINT ck_customers_identification_type
                    CHECK (identification_type IN ('04', '05', '06', '07', '08'));
                """);
            migrationBuilder.Sql(RlsSql.GrantSchemaUsage("sales"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("sales", "invoice_sequences"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT 1 FROM sales.customers WHERE identification_type = '08') THEN
                        RAISE EXCEPTION 'No se puede revertir SalesInvoiceSimulation: hay identificaciones del exterior (08) sin equivalente en el enum anterior.';
                    END IF;
                END $$;
                """);
            migrationBuilder.Sql("ALTER TABLE sales.customers DROP CONSTRAINT IF EXISTS ck_customers_identification_type;");
            migrationBuilder.DropTable(
                name: "invoice_sequences",
                schema: "sales");

            migrationBuilder.DropIndex(
                name: "ix_sales_tenant_id_access_key",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "access_key",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "emission_point_code",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "establishment_code",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "invoice_schema_version",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "invoice_sequential",
                schema: "sales",
                table: "sales");

            migrationBuilder.DropColumn(
                name: "invoice_xml",
                schema: "sales",
                table: "sales");

            migrationBuilder.AlterColumn<string>(
                name: "identification_type",
                schema: "sales",
                table: "customers",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2)",
                oldMaxLength: 2);
            migrationBuilder.Sql("""
                UPDATE sales.customers
                SET identification_type = CASE identification_type
                    WHEN '04' THEN 'Ruc'
                    WHEN '05' THEN 'Cedula'
                    WHEN '06' THEN 'Pasaporte'
                    WHEN '07' THEN 'ConsumidorFinal'
                    ELSE identification_type
                END;
                ALTER TABLE sales.customers
                    ADD CONSTRAINT ck_customers_identification_type
                    CHECK (identification_type IN ('Ruc', 'Cedula', 'Pasaporte', 'ConsumidorFinal'));
                """);
        }
    }
}
