using System;
using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(ArteDbContext))]
    [Migration("20261209180000_SmsOrders")]
    public partial class SmsOrders : Migration
    {
        private const string DefaultPackagesJson =
            """[{"code":"pkg_100k","title":"۱۰۰ هزار تومان","amountToman":100000,"isActive":true,"sortOrder":1},{"code":"pkg_500k","title":"۵۰۰ هزار تومان","amountToman":500000,"isActive":true,"sortOrder":2},{"code":"pkg_1m","title":"۱ میلیون تومان","amountToman":1000000,"isActive":true,"sortOrder":3},{"code":"pkg_5m","title":"۵ میلیون تومان","amountToman":5000000,"isActive":true,"sortOrder":4},{"code":"pkg_10m","title":"۱۰ میلیون تومان","amountToman":10000000,"isActive":true,"sortOrder":5}]""";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SourceType",
                table: "SmsLedger",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceId",
                table: "SmsLedger",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PackagesJson",
                table: "SmsSettings",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: false,
                defaultValue: DefaultPackagesJson);

            migrationBuilder.AddColumn<int>(
                name: "TaxRateBp",
                table: "SmsSettings",
                type: "integer",
                nullable: false,
                defaultValue: 1000);

            migrationBuilder.Sql($"""
                UPDATE "SmsSettings"
                SET "PackagesJson" = '{DefaultPackagesJson.Replace("'", "''")}',
                    "TaxRateBp" = 1000
                WHERE "Id" = 1;
                """);

            migrationBuilder.CreateTable(
                name: "SmsOrders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    PackageCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    BaseAmountRial = table.Column<long>(type: "bigint", nullable: false),
                    TaxRateBp = table.Column<int>(type: "integer", nullable: false),
                    TaxRial = table.Column<long>(type: "bigint", nullable: false),
                    TotalRial = table.Column<long>(type: "bigint", nullable: false),
                    UnitPriceRial = table.Column<long>(type: "bigint", nullable: false),
                    Parts = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LedgerEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    Note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ReviewNote = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ReviewedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ChargeRequestId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmsOrders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmsOrders_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SmsOrderPayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AmountRial = table.Column<long>(type: "bigint", nullable: false),
                    StoragePath = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: true),
                    ContentType = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    ReceiptSha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Gateway = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    GatewayRef = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    GatewayTraceNo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    VerifiedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    VerifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RawResultHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmsOrderPayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmsOrderPayments_SmsOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "SmsOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SmsOrderPayments_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SmsLedger_SourceType_SourceId",
                table: "SmsLedger",
                columns: new[] { "SourceType", "SourceId" },
                unique: true,
                filter: "\"SourceType\" IS NOT NULL AND \"SourceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SmsOrders_ChargeRequestId",
                table: "SmsOrders",
                column: "ChargeRequestId",
                unique: true,
                filter: "\"ChargeRequestId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SmsOrders_TenantId_Status_CreatedAt",
                table: "SmsOrders",
                columns: new[] { "TenantId", "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SmsOrderPayments_GatewayRef",
                table: "SmsOrderPayments",
                column: "GatewayRef",
                unique: true,
                filter: "\"GatewayRef\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SmsOrderPayments_OrderId_CreatedAt",
                table: "SmsOrderPayments",
                columns: new[] { "OrderId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SmsOrderPayments_ReceiptSha256",
                table: "SmsOrderPayments",
                column: "ReceiptSha256",
                unique: true,
                filter: "\"Status\" = 'succeeded' AND \"ReceiptSha256\" IS NOT NULL");

            migrationBuilder.Sql("""
                INSERT INTO "SmsOrders" (
                    "Id", "TenantId", "PackageCode", "Quantity", "BaseAmountRial", "TaxRateBp", "TaxRial", "TotalRial",
                    "UnitPriceRial", "Parts", "Status", "CreatedBy", "CreatedAt", "LedgerEntryId", "Note", "ReviewNote",
                    "ReviewedBy", "ReviewedAt", "ChargeRequestId")
                SELECT
                    c."Id",
                    c."TenantId",
                    'legacy_amount',
                    1,
                    c."AmountRial",
                    0,
                    0,
                    c."AmountRial",
                    c."SalePricePerPartRial",
                    c."Parts",
                    CASE
                        WHEN c."Status" = 'approved' THEN 'approved'
                        WHEN c."Status" = 'rejected' THEN 'rejected'
                        ELSE 'pending'
                    END,
                    c."RequestedBy",
                    c."CreatedAt",
                    c."LedgerEntryId",
                    c."Note",
                    c."ReviewNote",
                    c."ReviewedBy",
                    c."ReviewedAt",
                    c."Id"
                FROM "SmsChargeRequests" c;
                """);

            migrationBuilder.Sql("""
                INSERT INTO "SmsOrderPayments" (
                    "Id", "OrderId", "TenantId", "Method", "Status", "AmountRial",
                    "StoragePath", "ContentType", "SizeBytes", "CreatedAt", "VerifiedBy", "VerifiedAt")
                SELECT
                    gen_random_uuid(),
                    c."Id",
                    c."TenantId",
                    'manual_receipt',
                    CASE
                        WHEN c."Status" = 'approved' THEN 'succeeded'
                        WHEN c."Status" = 'rejected' THEN 'failed'
                        ELSE 'pending'
                    END,
                    c."AmountRial",
                    c."StoragePath",
                    c."ContentType",
                    c."SizeBytes",
                    c."CreatedAt",
                    CASE WHEN c."Status" = 'approved' THEN c."ReviewedBy" ELSE NULL END,
                    CASE WHEN c."Status" = 'approved' THEN c."ReviewedAt" ELSE NULL END
                FROM "SmsChargeRequests" c;
                """);

            migrationBuilder.Sql("""
                UPDATE "SmsLedger" l
                SET "SourceType" = 'sms_order',
                    "SourceId" = o."Id"
                FROM "SmsOrders" o
                WHERE o."LedgerEntryId" IS NOT NULL
                  AND l."Id" = o."LedgerEntryId"
                  AND l."SourceType" IS NULL;
                """);

            migrationBuilder.Sql("""
                UPDATE "SmsLedger" l
                SET "SourceType" = 'sms_order',
                    "SourceId" = o."Id"
                FROM "SmsOrders" o
                WHERE l."TenantId" = o."TenantId"
                  AND l."Kind" = 'credit'
                  AND l."Note" = 'charge-request:' || replace(o."ChargeRequestId"::text, '-', '')
                  AND l."SourceType" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "SmsOrderPayments");
            migrationBuilder.DropTable(name: "SmsOrders");
            migrationBuilder.DropIndex(name: "IX_SmsLedger_SourceType_SourceId", table: "SmsLedger");
            migrationBuilder.DropColumn(name: "SourceType", table: "SmsLedger");
            migrationBuilder.DropColumn(name: "SourceId", table: "SmsLedger");
            migrationBuilder.DropColumn(name: "PackagesJson", table: "SmsSettings");
            migrationBuilder.DropColumn(name: "TaxRateBp", table: "SmsSettings");
        }
    }
}