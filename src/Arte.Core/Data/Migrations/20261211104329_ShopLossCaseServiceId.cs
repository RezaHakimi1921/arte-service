using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShopLossCaseServiceId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CaseServiceId",
                table: "ShopLossReports",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShopLossReports_CaseServiceId",
                table: "ShopLossReports",
                column: "CaseServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ShopLossReports_TenantId_CaseServiceId",
                table: "ShopLossReports",
                columns: new[] { "TenantId", "CaseServiceId" });

            migrationBuilder.AddForeignKey(
                name: "FK_ShopLossReports_CaseServices_CaseServiceId",
                table: "ShopLossReports",
                column: "CaseServiceId",
                principalTable: "CaseServices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ShopLossReports_CaseServices_CaseServiceId",
                table: "ShopLossReports");

            migrationBuilder.DropIndex(
                name: "IX_ShopLossReports_CaseServiceId",
                table: "ShopLossReports");

            migrationBuilder.DropIndex(
                name: "IX_ShopLossReports_TenantId_CaseServiceId",
                table: "ShopLossReports");

            migrationBuilder.DropColumn(
                name: "CaseServiceId",
                table: "ShopLossReports");
        }
    }
}
