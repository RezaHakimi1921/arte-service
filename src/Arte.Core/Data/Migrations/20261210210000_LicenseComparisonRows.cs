using System;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

[DbContext(typeof(ArteDbContext))]
[Migration("20261210210000_LicenseComparisonRows")]
public class LicenseComparisonRows : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LicenseComparisonRows",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                FreeValue = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                CoreValue = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                FullValue = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_LicenseComparisonRows", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_LicenseComparisonRows_SortOrder",
            table: "LicenseComparisonRows",
            column: "SortOrder");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "LicenseComparisonRows");
    }
}
