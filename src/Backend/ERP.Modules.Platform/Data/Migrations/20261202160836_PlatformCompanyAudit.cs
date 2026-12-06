using System;
using ERP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Platform.Data.Migrations
{
    /// <inheritdoc />
    public partial class PlatformCompanyAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "audit_entries",
                schema: "platform",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_audit_entries_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalSchema: "platform",
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_audit_entries_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "platform",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_entries_actor_user_id",
                schema: "platform",
                table: "audit_entries",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_entries_tenant_id_action_at_utc",
                schema: "platform",
                table: "audit_entries",
                columns: new[] { "tenant_id", "action", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_entries_tenant_id_actor_user_id_at_utc",
                schema: "platform",
                table: "audit_entries",
                columns: new[] { "tenant_id", "actor_user_id", "at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_entries_tenant_id_at_utc",
                schema: "platform",
                table: "audit_entries",
                columns: new[] { "tenant_id", "at_utc" });

            migrationBuilder.Sql(RlsSql.EnableTenantIsolation("platform", "audit_entries"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_entries",
                schema: "platform");
        }
    }
}
