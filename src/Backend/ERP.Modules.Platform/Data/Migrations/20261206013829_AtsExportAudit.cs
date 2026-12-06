using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Platform.Data.Migrations
{
    /// <inheritdoc />
    public partial class AtsExportAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ats_exports",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    ruc = table.Column<string>(type: "character varying(13)", maxLength: 13, nullable: false),
                    normative_version = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    exported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ats_exports", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ats_exports_tenant_id_month",
                schema: "platform",
                table: "ats_exports",
                columns: new[] { "tenant_id", "month" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("platform", "ats_exports"));
            migrationBuilder.Sql($"REVOKE UPDATE, DELETE ON platform.ats_exports FROM {RlsSql.RuntimeRole}");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ats_exports",
                schema: "platform");
        }
    }
}
