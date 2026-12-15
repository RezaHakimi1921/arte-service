using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class FestivalGrantAndDiscount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FestivalDiscountPercent",
                table: "Tenants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "FestivalDiscountUnlimited",
                table: "Tenants",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FestivalDiscountUntil",
                table: "Tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "FestivalExcludedProductCodes",
                table: "Tenants",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<int>(
                name: "FestivalFreeMonths",
                table: "Tenants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FoundingAt",
                table: "Tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "GrantAllCurrentAndFutureFeatures",
                table: "Licenses",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "FestivalDiscountPercent",
                table: "LicenseOrders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "FestivalDiscountRials",
                table: "LicenseOrders",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "PreFestivalPriceRials",
                table: "LicenseOrders",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FestivalSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Capacity = table.Column<int>(type: "integer", nullable: false),
                    FreeMonths = table.Column<int>(type: "integer", nullable: false),
                    DiscountPercent = table.Column<int>(type: "integer", nullable: false),
                    DiscountMonths = table.Column<int>(type: "integer", nullable: true),
                    ExcludedProductCodes = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "'{}'::text[]"),
                    CardTitle = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    CardBody = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FestivalSettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_FoundingAt",
                table: "Tenants",
                column: "FoundingAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FestivalSettings");

            migrationBuilder.DropIndex(
                name: "IX_Tenants_FoundingAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FestivalDiscountPercent",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FestivalDiscountUnlimited",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FestivalDiscountUntil",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FestivalExcludedProductCodes",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FestivalFreeMonths",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "FoundingAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "GrantAllCurrentAndFutureFeatures",
                table: "Licenses");

            migrationBuilder.DropColumn(
                name: "FestivalDiscountPercent",
                table: "LicenseOrders");

            migrationBuilder.DropColumn(
                name: "FestivalDiscountRials",
                table: "LicenseOrders");

            migrationBuilder.DropColumn(
                name: "PreFestivalPriceRials",
                table: "LicenseOrders");
        }
    }
}
