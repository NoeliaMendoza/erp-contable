using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Accounting.Data.Migrations
{
    /// <inheritdoc />
    public partial class AccountCodeNaturalOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:CollationDefinition:account_code", "und-u-kn,und-u-kn,icu,True");

            // EF escribiría COLLATE account_code sin esquema y PostgreSQL no la encontraría: la intercalación vive en accounting.
            migrationBuilder.Sql("ALTER TABLE accounting.accounts ALTER COLUMN code TYPE character varying(40) COLLATE accounting.account_code;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE accounting.accounts ALTER COLUMN code TYPE character varying(40) COLLATE pg_catalog.\"default\";");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:CollationDefinition:account_code", "und-u-kn,und-u-kn,icu,True");
        }
    }
}
