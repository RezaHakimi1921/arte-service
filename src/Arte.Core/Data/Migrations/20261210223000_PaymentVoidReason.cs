using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

[DbContext(typeof(ArteDbContext))]
[Migration("20261210223000_PaymentVoidReason")]
public class PaymentVoidReason : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "KeepForShop",
            table: "Payments",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "VoidReason",
            table: "Payments",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "KeepForShop", table: "Payments");
        migrationBuilder.DropColumn(name: "VoidReason", table: "Payments");
    }
}
