using System;
using Microsoft.EntityFrameworkCore.Migrations;
using ERP.Infrastructure.Persistence;

#nullable disable

namespace ERP.Modules.Accounting.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccountingCostCentersBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "cost_center_id",
                schema: "accounting",
                table: "journal_entry_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "cost_centers",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cost_centers", x => x.id);
                    table.UniqueConstraint("ak_cost_centers_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_cost_centers_code", "code ~ '^[A-Z0-9._-]{1,40}$'");
                    table.CheckConstraint("ck_cost_centers_name", "length(btrim(name)) BETWEEN 1 AND 160");
                });

            migrationBuilder.CreateTable(
                name: "budget_lines",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    year = table.Column<int>(type: "integer", nullable: false),
                    month = table.Column<int>(type: "integer", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_budget_lines", x => x.id);
                    table.CheckConstraint("ck_budget_lines_month", "month BETWEEN 1 AND 12");
                    table.CheckConstraint("ck_budget_lines_year", "year BETWEEN 2000 AND 2100");
                    table.ForeignKey(
                        name: "fk_budget_lines_accounts_tenant_id_account_id",
                        columns: x => new { x.tenant_id, x.account_id },
                        principalSchema: "accounting",
                        principalTable: "accounts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_budget_lines_cost_centers_tenant_id_cost_center_id",
                        columns: x => new { x.tenant_id, x.cost_center_id },
                        principalSchema: "accounting",
                        principalTable: "cost_centers",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_journal_entry_lines_tenant_id_cost_center_id",
                schema: "accounting",
                table: "journal_entry_lines",
                columns: new[] { "tenant_id", "cost_center_id" });

            migrationBuilder.CreateIndex(
                name: "ix_budget_lines_tenant_id_account_id",
                schema: "accounting",
                table: "budget_lines",
                columns: new[] { "tenant_id", "account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_budget_lines_tenant_id_cost_center_id",
                schema: "accounting",
                table: "budget_lines",
                columns: new[] { "tenant_id", "cost_center_id" });

            migrationBuilder.CreateIndex(
                name: "ix_budget_lines_tenant_id_year_month_account_id",
                schema: "accounting",
                table: "budget_lines",
                columns: new[] { "tenant_id", "year", "month", "account_id" },
                unique: true,
                filter: "cost_center_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_budget_lines_tenant_id_year_month_account_id_cost_center_id",
                schema: "accounting",
                table: "budget_lines",
                columns: new[] { "tenant_id", "year", "month", "account_id", "cost_center_id" },
                unique: true,
                filter: "cost_center_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_cost_centers_tenant_id_code",
                schema: "accounting",
                table: "cost_centers",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_journal_entry_lines_cost_centers_tenant_id_cost_center_id",
                schema: "accounting",
                table: "journal_entry_lines",
                columns: new[] { "tenant_id", "cost_center_id" },
                principalSchema: "accounting",
                principalTable: "cost_centers",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "cost_centers"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "budget_lines"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_journal_entry_lines_cost_centers_tenant_id_cost_center_id",
                schema: "accounting",
                table: "journal_entry_lines");

            migrationBuilder.DropTable(
                name: "budget_lines",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "cost_centers",
                schema: "accounting");

            migrationBuilder.DropIndex(
                name: "ix_journal_entry_lines_tenant_id_cost_center_id",
                schema: "accounting",
                table: "journal_entry_lines");

            migrationBuilder.DropColumn(
                name: "cost_center_id",
                schema: "accounting",
                table: "journal_entry_lines");
        }
    }
}
