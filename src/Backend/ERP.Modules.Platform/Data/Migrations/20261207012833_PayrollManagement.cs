using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Platform.Data.Migrations
{
    /// <inheritdoc />
    public partial class PayrollManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "payroll_concepts",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    debit_account_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    credit_account_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_concepts", x => x.id);
                    table.UniqueConstraint("ak_payroll_concepts_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payroll_concepts_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payroll_employees",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    identification = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    full_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    position = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    hire_date = table.Column<DateOnly>(type: "date", nullable: false),
                    termination_date = table.Column<DateOnly>(type: "date", nullable: true),
                    monthly_salary = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_employees", x => x.id);
                    table.UniqueConstraint("ak_payroll_employees_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payroll_employees_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payroll_runs",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<int>(type: "integer", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    accounting_date = table.Column<DateOnly>(type: "date", nullable: false),
                    corrects_run_id = table.Column<Guid>(type: "uuid", nullable: true),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    posted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_runs", x => x.id);
                    table.UniqueConstraint("ak_payroll_runs_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payroll_runs_payroll_runs_tenant_id_corrects_run_id",
                        columns: x => new { x.tenant_id, x.corrects_run_id },
                        principalSchema: "platform",
                        principalTable: "payroll_runs",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payroll_runs_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payroll_parameter_versions",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    concept_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    cap_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    effective_from = table.Column<DateOnly>(type: "date", nullable: false),
                    effective_to = table.Column<DateOnly>(type: "date", nullable: true),
                    source = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    source_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_parameter_versions", x => x.id);
                    table.UniqueConstraint("ak_payroll_parameter_versions_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payroll_parameter_versions_payroll_concepts_tenant_id_conce",
                        columns: x => new { x.tenant_id, x.concept_id },
                        principalSchema: "platform",
                        principalTable: "payroll_concepts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payroll_novelties",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    concept_id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<int>(type: "integer", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    support_reference = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    is_consumed = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_novelties", x => x.id);
                    table.UniqueConstraint("ak_payroll_novelties_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payroll_novelties_payroll_concepts_tenant_id_concept_id",
                        columns: x => new { x.tenant_id, x.concept_id },
                        principalSchema: "platform",
                        principalTable: "payroll_concepts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payroll_novelties_payroll_employees_tenant_id_employee_id",
                        columns: x => new { x.tenant_id, x.employee_id },
                        principalSchema: "platform",
                        principalTable: "payroll_employees",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "payroll_lines",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payroll_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                    concept_id = table.Column<Guid>(type: "uuid", nullable: true),
                    parameter_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    novelty_id = table.Column<Guid>(type: "uuid", nullable: true),
                    employee_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    employee_identification = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    concept_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    description = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    basis_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    debit_account_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    credit_account_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payroll_lines", x => x.id);
                    table.UniqueConstraint("ak_payroll_lines_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payroll_lines_payroll_concepts_tenant_id_concept_id",
                        columns: x => new { x.tenant_id, x.concept_id },
                        principalSchema: "platform",
                        principalTable: "payroll_concepts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payroll_lines_payroll_employees_tenant_id_employee_id",
                        columns: x => new { x.tenant_id, x.employee_id },
                        principalSchema: "platform",
                        principalTable: "payroll_employees",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payroll_lines_payroll_novelties_tenant_id_novelty_id",
                        columns: x => new { x.tenant_id, x.novelty_id },
                        principalSchema: "platform",
                        principalTable: "payroll_novelties",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payroll_lines_payroll_parameter_versions_tenant_id_paramete",
                        columns: x => new { x.tenant_id, x.parameter_version_id },
                        principalSchema: "platform",
                        principalTable: "payroll_parameter_versions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_payroll_lines_payroll_runs_tenant_id_payroll_run_id",
                        columns: x => new { x.tenant_id, x.payroll_run_id },
                        principalSchema: "platform",
                        principalTable: "payroll_runs",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_concepts_tenant_id_code",
                schema: "platform",
                table: "payroll_concepts",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payroll_employees_tenant_id_identification",
                schema: "platform",
                table: "payroll_employees",
                columns: new[] { "tenant_id", "identification" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payroll_lines_tenant_id_concept_id",
                schema: "platform",
                table: "payroll_lines",
                columns: new[] { "tenant_id", "concept_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_lines_tenant_id_employee_id",
                schema: "platform",
                table: "payroll_lines",
                columns: new[] { "tenant_id", "employee_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_lines_tenant_id_novelty_id",
                schema: "platform",
                table: "payroll_lines",
                columns: new[] { "tenant_id", "novelty_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_lines_tenant_id_parameter_version_id",
                schema: "platform",
                table: "payroll_lines",
                columns: new[] { "tenant_id", "parameter_version_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_lines_tenant_id_payroll_run_id_employee_id",
                schema: "platform",
                table: "payroll_lines",
                columns: new[] { "tenant_id", "payroll_run_id", "employee_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_novelties_tenant_id_concept_id",
                schema: "platform",
                table: "payroll_novelties",
                columns: new[] { "tenant_id", "concept_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_novelties_tenant_id_employee_id",
                schema: "platform",
                table: "payroll_novelties",
                columns: new[] { "tenant_id", "employee_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_novelties_tenant_id_year_month_employee_id",
                schema: "platform",
                table: "payroll_novelties",
                columns: new[] { "tenant_id", "year", "month", "employee_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_parameter_versions_tenant_id_concept_id_effective_f",
                schema: "platform",
                table: "payroll_parameter_versions",
                columns: new[] { "tenant_id", "concept_id", "effective_from" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_parameter_versions_tenant_id_concept_id_version",
                schema: "platform",
                table: "payroll_parameter_versions",
                columns: new[] { "tenant_id", "concept_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payroll_runs_tenant_id_corrects_run_id",
                schema: "platform",
                table: "payroll_runs",
                columns: new[] { "tenant_id", "corrects_run_id" });

            migrationBuilder.CreateIndex(
                name: "ix_payroll_runs_tenant_id_year_month_revision",
                schema: "platform",
                table: "payroll_runs",
                columns: new[] { "tenant_id", "year", "month", "revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_payroll_runs_tenant_id_year_month_status",
                schema: "platform",
                table: "payroll_runs",
                columns: new[] { "tenant_id", "year", "month", "status" });

            foreach (var table in new[]
            {
                "payroll_employees", "payroll_concepts", "payroll_parameter_versions",
                "payroll_novelties", "payroll_runs", "payroll_lines"
            })
            {
                migrationBuilder.Sql(RlsSql.EnableTenantIsolation("platform", table));
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "payroll_lines",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "payroll_novelties",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "payroll_parameter_versions",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "payroll_runs",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "payroll_employees",
                schema: "platform");

            migrationBuilder.DropTable(
                name: "payroll_concepts",
                schema: "platform");
        }
    }
}
