using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Accounting.Data.Migrations
{
    /// <inheritdoc />
    public partial class FixedAssetsAndDepreciation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "fixed_assets",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    description = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    is_land = table.Column<bool>(type: "boolean", nullable: false),
                    acquisition_date = table.Column<DateOnly>(type: "date", nullable: false),
                    acquisition_cost = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    residual_value = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    useful_life_months = table.Column<int>(type: "integer", nullable: false),
                    asset_account_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    accumulated_depreciation_account_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    depreciation_expense_account_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    disposal_gain_account_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    disposal_loss_account_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fixed_assets", x => x.id);
                    table.UniqueConstraint("ak_fixed_assets_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_fixed_assets_accounts_distinct", "asset_account_code <> accumulated_depreciation_account_code");
                    table.CheckConstraint("ck_fixed_assets_amounts", "acquisition_cost > 0 AND residual_value >= 0 AND residual_value <= acquisition_cost");
                    table.CheckConstraint("ck_fixed_assets_code", "code ~ '^[A-Z0-9._-]{1,40}$'");
                    table.CheckConstraint("ck_fixed_assets_useful_life", "(is_land AND useful_life_months = 0) OR (NOT is_land AND useful_life_months BETWEEN 1 AND 1200)");
                    table.ForeignKey(
                        name: "fk_fixed_assets_cost_centers_tenant_id_cost_center_id",
                        columns: x => new { x.tenant_id, x.cost_center_id },
                        principalSchema: "accounting",
                        principalTable: "cost_centers",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "fixed_asset_depreciations",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    posted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    posted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reversed_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fixed_asset_depreciations", x => x.id);
                    table.UniqueConstraint("ak_fixed_asset_depreciations_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_fixed_asset_depreciations_amount", "amount > 0");
                    table.CheckConstraint("ck_fixed_asset_depreciations_period", "EXTRACT(DAY FROM period) = 1");
                    table.ForeignKey(
                        name: "fk_fixed_asset_depreciations_fixed_assets_tenant_id_asset_id",
                        columns: x => new { x.tenant_id, x.asset_id },
                        principalSchema: "accounting",
                        principalTable: "fixed_assets",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_asset_depreciations_journal_entries_tenant_id_journal",
                        columns: x => new { x.tenant_id, x.journal_entry_id },
                        principalSchema: "accounting",
                        principalTable: "journal_entries",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_asset_depreciations_journal_entries_tenant_id_reversa",
                        columns: x => new { x.tenant_id, x.reversal_journal_entry_id },
                        principalSchema: "accounting",
                        principalTable: "journal_entries",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "fixed_asset_disposals",
                schema: "accounting",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposal_date = table.Column<DateOnly>(type: "date", nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    proceeds = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    gain_or_loss = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    journal_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_journal_entry_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reversed_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_fixed_asset_disposals", x => x.id);
                    table.UniqueConstraint("ak_fixed_asset_disposals_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_fixed_asset_disposals_amounts", "proceeds >= 0");
                    table.CheckConstraint("ck_fixed_asset_disposals_reason", "length(btrim(reason)) BETWEEN 1 AND 300");
                    table.ForeignKey(
                        name: "fk_fixed_asset_disposals_fixed_assets_tenant_id_asset_id",
                        columns: x => new { x.tenant_id, x.asset_id },
                        principalSchema: "accounting",
                        principalTable: "fixed_assets",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_asset_disposals_journal_entries_tenant_id_journal_ent",
                        columns: x => new { x.tenant_id, x.journal_entry_id },
                        principalSchema: "accounting",
                        principalTable: "journal_entries",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_fixed_asset_disposals_journal_entries_tenant_id_reversal_jo",
                        columns: x => new { x.tenant_id, x.reversal_journal_entry_id },
                        principalSchema: "accounting",
                        principalTable: "journal_entries",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_depreciations_tenant_id_asset_id_period",
                schema: "accounting",
                table: "fixed_asset_depreciations",
                columns: new[] { "tenant_id", "asset_id", "period" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_depreciations_tenant_id_journal_entry_id",
                schema: "accounting",
                table: "fixed_asset_depreciations",
                columns: new[] { "tenant_id", "journal_entry_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_depreciations_tenant_id_reversal_journal_entry_",
                schema: "accounting",
                table: "fixed_asset_depreciations",
                columns: new[] { "tenant_id", "reversal_journal_entry_id" });

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_disposals_tenant_id_asset_id",
                schema: "accounting",
                table: "fixed_asset_disposals",
                columns: new[] { "tenant_id", "asset_id" },
                unique: true,
                filter: "reversal_journal_entry_id IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_disposals_tenant_id_journal_entry_id",
                schema: "accounting",
                table: "fixed_asset_disposals",
                columns: new[] { "tenant_id", "journal_entry_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_disposals_tenant_id_operation_id",
                schema: "accounting",
                table: "fixed_asset_disposals",
                columns: new[] { "tenant_id", "operation_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fixed_asset_disposals_tenant_id_reversal_journal_entry_id",
                schema: "accounting",
                table: "fixed_asset_disposals",
                columns: new[] { "tenant_id", "reversal_journal_entry_id" });

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_tenant_id_code",
                schema: "accounting",
                table: "fixed_assets",
                columns: new[] { "tenant_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_fixed_assets_tenant_id_cost_center_id",
                schema: "accounting",
                table: "fixed_assets",
                columns: new[] { "tenant_id", "cost_center_id" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "fixed_assets"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "fixed_asset_depreciations"));
            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("accounting", "fixed_asset_disposals"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fixed_asset_depreciations",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "fixed_asset_disposals",
                schema: "accounting");

            migrationBuilder.DropTable(
                name: "fixed_assets",
                schema: "accounting");
        }
    }
}
