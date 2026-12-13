using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

[DbContext(typeof(ArteDbContext))]
[Migration("20261213130000_LicenseGrantReceipt")]
public partial class LicenseGrantReceipt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Licenses" ADD COLUMN IF NOT EXISTS "ReceiptPath" character varying(400) NULL;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""ALTER TABLE "Licenses" DROP COLUMN IF EXISTS "ReceiptPath";""");
    }
}
