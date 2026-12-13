using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class LicenseEntitlementsAndOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Features",
                table: "Licenses",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{core,media_survey}'::text[]");

            migrationBuilder.CreateTable(
                name: "LicenseOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PackageId = table.Column<Guid>(type: "uuid", nullable: true),
                    PackageName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Features = table.Column<string[]>(type: "text[]", nullable: false),
                    Months = table.Column<int>(type: "integer", nullable: false),
                    ListPriceRials = table.Column<long>(type: "bigint", nullable: false),
                    DiscountRials = table.Column<long>(type: "bigint", nullable: false),
                    FinalPriceRials = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReceiptPath = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ContentType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    ReceiptSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReviewedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RejectReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LicenseId = table.Column<Guid>(type: "uuid", nullable: true),
                    AffectedLicenseIds = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LicenseOrders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LicenseOrders_LicensePackages_PackageId",
                        column: x => x.PackageId,
                        principalTable: "LicensePackages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LicenseOrders_Licenses_LicenseId",
                        column: x => x.LicenseId,
                        principalTable: "Licenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LicenseOrders_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlatformSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    SupportPhone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BankCardNumber = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    BankCardHolderName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    SignupAlertEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    SignupAlertMobiles = table.Column<string[]>(type: "text[]", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformSettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LicenseOrders_CreatedAt",
                table: "LicenseOrders",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_LicenseOrders_LicenseId",
                table: "LicenseOrders",
                column: "LicenseId");

            migrationBuilder.CreateIndex(
                name: "IX_LicenseOrders_PackageId",
                table: "LicenseOrders",
                column: "PackageId");

            migrationBuilder.CreateIndex(
                name: "IX_LicenseOrders_ReceiptSha256",
                table: "LicenseOrders",
                column: "ReceiptSha256",
                unique: true,
                filter: "\"ReceiptSha256\" IS NOT NULL AND \"Status\" IN ('pending', 'approved')");

            migrationBuilder.CreateIndex(
                name: "IX_LicenseOrders_TenantId",
                table: "LicenseOrders",
                column: "TenantId",
                unique: true,
                filter: "\"Status\" = 'pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LicenseOrders");

            migrationBuilder.DropTable(
                name: "PlatformSettings");

            migrationBuilder.DropColumn(
                name: "Features",
                table: "Licenses");
        }
    }
}
