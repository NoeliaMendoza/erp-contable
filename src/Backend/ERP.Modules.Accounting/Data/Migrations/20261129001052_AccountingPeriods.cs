using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Accounting.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccountingPeriods : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // La prohibicion de solapamiento es un EXCLUDE USING gist que compara tenant_id por
            // igualdad; el operador = de uuid solo esta disponible en gist a traves de btree_gist,
            // asi que la extension se crea antes de la tabla. btree_gist es trusted en PostgreSQL 17:
            // el rol de migraciones puede crearla sin ser superusuario si es dueno de la base.
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

            migrationBuilder.CreateTable(
                name: "accounting_periods",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    closed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reopened_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reopened_by = table.Column<Guid>(type: "uuid", nullable: true),
                    last_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounting_periods", x => x.id);
                    table.UniqueConstraint("ak_accounting_periods_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_accounting_periods_name", "length(btrim(name)) BETWEEN 1 AND 40");
                    table.CheckConstraint("ck_accounting_periods_range", "start_date <= end_date");
                    table.CheckConstraint("ck_accounting_periods_status", "status IN ('Open', 'Closed')");
                });

            migrationBuilder.CreateTable(
                name: "accounting_period_events",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    by_user = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accounting_period_events", x => x.id);
                    table.CheckConstraint("ck_accounting_period_events_action", "action IN ('Created', 'Closed', 'Reopened')");
                    table.ForeignKey(
                        name: "fk_accounting_period_events_accounting_periods_tenant_id_perio",
                        columns: x => new { x.tenant_id, x.period_id },
                        principalSchema: "accounting",
                        principalTable: "accounting_periods",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_accounting_period_events_tenant_id_period_id_at_utc",
                schema: "accounting",
                table: "accounting_period_events",
                columns: new[] { "tenant_id", "period_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_accounting_periods_tenant_id_name",
                schema: "accounting",
                table: "accounting_periods",
                columns: new[] { "tenant_id", "name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_accounting_periods_tenant_id_start_date_end_date",
                schema: "accounting",
                table: "accounting_periods",
                columns: new[] { "tenant_id", "start_date", "end_date" });

            // Dos periodos de la MISMA empresa no pueden compartir ningun dia. Se expresa con un
            // rango de fechas cerrado por ambos extremos, igual que el dominio. A diferencia de una
            // comprobacion previa en C#, la restriccion tambien detiene dos altas concurrentes: la
            // segunda transaccion falla con 23P01 y el servicio la traduce a 409.
            // EF no modela restricciones de exclusion, por eso va en SQL, como las politicas RLS.
            migrationBuilder.Sql("""
                ALTER TABLE accounting.accounting_periods
                    ADD CONSTRAINT ex_accounting_periods_no_overlap
                    EXCLUDE USING gist (
                        tenant_id WITH =,
                        daterange(start_date, end_date, '[]') WITH &&
                    );
                """);

            // Seguridad multi-tenant: misma politica que el resto de tablas por empresa. El USAGE
            // del esquema accounting ya lo concedio InitialAccounting.
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "accounting_periods"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "accounting_period_events"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "accounting_period_events",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "accounting_periods",
                schema: "accounting");

            // La extension btree_gist no se elimina: puede estar en uso por otros modulos.
        }
    }
}
