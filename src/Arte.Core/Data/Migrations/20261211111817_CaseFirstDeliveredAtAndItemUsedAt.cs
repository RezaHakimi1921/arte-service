using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CaseFirstDeliveredAtAndItemUsedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FirstDeliveredAt",
                table: "Cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UsedAt",
                table: "CaseItems",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Cases_TenantId_FirstDeliveredAt",
                table: "Cases",
                columns: new[] { "TenantId", "FirstDeliveredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseItems_TenantId_UsedAt",
                table: "CaseItems",
                columns: new[] { "TenantId", "UsedAt" });

            // Earliest delivery event, so a later reopen does not look like the first delivery.
            migrationBuilder.Sql("""
                UPDATE "Cases" AS c
                SET "FirstDeliveredAt" = e."FirstAt"
                FROM (
                    SELECT "CaseId", MIN("OccurredAt") AS "FirstAt"
                    FROM "CaseEvents"
                    WHERE "Type" = 'case.delivered'
                    GROUP BY "CaseId"
                ) AS e
                WHERE c."Id" = e."CaseId" AND c."FirstDeliveredAt" IS NULL;
                """);

            // Lines already fitted keep the time they were added; later edits must not move them.
            migrationBuilder.Sql("""
                UPDATE "CaseItems"
                SET "UsedAt" = "AddedAt"
                WHERE "Status" = 'used' AND "UsedAt" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Cases_TenantId_FirstDeliveredAt",
                table: "Cases");

            migrationBuilder.DropIndex(
                name: "IX_CaseItems_TenantId_UsedAt",
                table: "CaseItems");

            migrationBuilder.DropColumn(
                name: "FirstDeliveredAt",
                table: "Cases");

            migrationBuilder.DropColumn(
                name: "UsedAt",
                table: "CaseItems");
        }
    }
}
