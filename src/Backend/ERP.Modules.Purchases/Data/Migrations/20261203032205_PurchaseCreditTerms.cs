using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ERP.Modules.Purchases.Data.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseCreditTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "due_date",
                schema: "purchases",
                table: "purchases",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payable_account_code",
                schema: "purchases",
                table: "purchases",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "due_date",
                schema: "purchases",
                table: "purchases");

            migrationBuilder.DropColumn(
                name: "payable_account_code",
                schema: "purchases",
                table: "purchases");
        }
    }
}
