using System;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <inheritdoc />
[DbContext(typeof(ArteDbContext))]
[Migration("20261210190000_LicenseProductsPackages")]
public class LicenseProductsPackages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PlanName",
            table: "Licenses",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "PackageId",
            table: "Licenses",
            type: "uuid",
            nullable: true);

        migrationBuilder.Sql("""
            UPDATE "Licenses" AS l
            SET "PlanName" = p."Name"
            FROM "Plans" AS p
            WHERE l."PlanId" = p."Id" AND l."PlanName" IS NULL;
            """);

        migrationBuilder.CreateTable(
            name: "LicenseProducts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                NameFa = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                MonthlyPriceRials = table.Column<long>(type: "bigint", nullable: false),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_LicenseProducts", x => x.Id));

        migrationBuilder.CreateTable(
            name: "LicensePackages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                Months = table.Column<int>(type: "integer", nullable: false),
                ListPriceRials = table.Column<long>(type: "bigint", nullable: false),
                FinalPriceRials = table.Column<long>(type: "bigint", nullable: false),
                ShowOnSite = table.Column<bool>(type: "boolean", nullable: false),
                IsActiveForPurchase = table.Column<bool>(type: "boolean", nullable: false),
                SortOrder = table.Column<int>(type: "integer", nullable: false),
                ProductKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_LicensePackages", x => x.Id));

        migrationBuilder.CreateTable(
            name: "LicensePackageProducts",
            columns: table => new
            {
                PackageId = table.Column<Guid>(type: "uuid", nullable: false),
                ProductId = table.Column<Guid>(type: "uuid", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LicensePackageProducts", x => new { x.PackageId, x.ProductId });
                table.ForeignKey(
                    name: "FK_LicensePackageProducts_LicensePackages_PackageId",
                    column: x => x.PackageId,
                    principalTable: "LicensePackages",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_LicensePackageProducts_LicenseProducts_ProductId",
                    column: x => x.ProductId,
                    principalTable: "LicenseProducts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_LicenseProducts_Code",
            table: "LicenseProducts",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_LicenseProducts_SortOrder",
            table: "LicenseProducts",
            column: "SortOrder");

        migrationBuilder.CreateIndex(
            name: "IX_LicensePackages_ProductKey_Months",
            table: "LicensePackages",
            columns: new[] { "ProductKey", "Months" },
            unique: true,
            filter: "\"IsActiveForPurchase\"");

        migrationBuilder.CreateIndex(
            name: "IX_LicensePackages_SortOrder",
            table: "LicensePackages",
            column: "SortOrder");

        migrationBuilder.CreateIndex(
            name: "IX_LicensePackageProducts_ProductId",
            table: "LicensePackageProducts",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_Licenses_PackageId",
            table: "Licenses",
            column: "PackageId");

        migrationBuilder.AddForeignKey(
            name: "FK_Licenses_LicensePackages_PackageId",
            table: "Licenses",
            column: "PackageId",
            principalTable: "LicensePackages",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Licenses_LicensePackages_PackageId",
            table: "Licenses");

        migrationBuilder.DropTable(name: "LicensePackageProducts");
        migrationBuilder.DropTable(name: "LicensePackages");
        migrationBuilder.DropTable(name: "LicenseProducts");

        migrationBuilder.DropIndex(name: "IX_Licenses_PackageId", table: "Licenses");
        migrationBuilder.DropColumn(name: "PackageId", table: "Licenses");
        migrationBuilder.DropColumn(name: "PlanName", table: "Licenses");
    }
}
