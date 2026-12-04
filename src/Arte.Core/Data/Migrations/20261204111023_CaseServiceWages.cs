using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CaseServiceWages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CaseId",
                table: "StaffBonuses",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "StaffBonuses",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "manual");

            migrationBuilder.AddColumn<string>(
                name: "CommissionBase",
                table: "CaseServicePerformers",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "case_total");

            migrationBuilder.AddColumn<long>(
                name: "CommissionFixedRials",
                table: "CaseServicePerformers",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CommissionPercent",
                table: "CaseServicePerformers",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CommissionType",
                table: "CaseServicePerformers",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<long>(
                name: "ExpectedWageRials",
                table: "CaseServicePerformers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "WageBaseRials",
                table: "CaseServicePerformers",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "CaseServiceWageGrants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseServicePerformerId = table.Column<Guid>(type: "uuid", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    BaseRials = table.Column<long>(type: "bigint", nullable: false),
                    CommissionRials = table.Column<long>(type: "bigint", nullable: false),
                    CommissionType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CommissionPercent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    CommissionFixedRials = table.Column<long>(type: "bigint", nullable: true),
                    CommissionBase = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    GrantedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseServiceWageGrants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseServiceWageGrants_CaseServicePerformers_CaseServicePerf~",
                        column: x => x.CaseServicePerformerId,
                        principalTable: "CaseServicePerformers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceWageGrants_CaseServices_CaseServiceId",
                        column: x => x.CaseServiceId,
                        principalTable: "CaseServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceWageGrants_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceWageGrants_Memberships_MembershipId",
                        column: x => x.MembershipId,
                        principalTable: "Memberships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceWageGrants_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StaffBonuses_CaseId",
                table: "StaffBonuses",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_StaffBonuses_TenantId_CaseId",
                table: "StaffBonuses",
                columns: new[] { "TenantId", "CaseId" },
                filter: "\"CaseId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceWageGrants_CaseId",
                table: "CaseServiceWageGrants",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceWageGrants_CaseServiceId",
                table: "CaseServiceWageGrants",
                column: "CaseServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceWageGrants_CaseServicePerformerId",
                table: "CaseServiceWageGrants",
                column: "CaseServicePerformerId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceWageGrants_MembershipId",
                table: "CaseServiceWageGrants",
                column: "MembershipId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceWageGrants_TenantId_CaseId",
                table: "CaseServiceWageGrants",
                columns: new[] { "TenantId", "CaseId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceWageGrants_TenantId_MembershipId_GrantedAt",
                table: "CaseServiceWageGrants",
                columns: new[] { "TenantId", "MembershipId", "GrantedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_StaffBonuses_Cases_CaseId",
                table: "StaffBonuses",
                column: "CaseId",
                principalTable: "Cases",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StaffBonuses_Cases_CaseId",
                table: "StaffBonuses");

            migrationBuilder.DropTable(
                name: "CaseServiceWageGrants");

            migrationBuilder.DropIndex(
                name: "IX_StaffBonuses_CaseId",
                table: "StaffBonuses");

            migrationBuilder.DropIndex(
                name: "IX_StaffBonuses_TenantId_CaseId",
                table: "StaffBonuses");

            migrationBuilder.DropColumn(
                name: "CaseId",
                table: "StaffBonuses");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "StaffBonuses");

            migrationBuilder.DropColumn(
                name: "CommissionBase",
                table: "CaseServicePerformers");

            migrationBuilder.DropColumn(
                name: "CommissionFixedRials",
                table: "CaseServicePerformers");

            migrationBuilder.DropColumn(
                name: "CommissionPercent",
                table: "CaseServicePerformers");

            migrationBuilder.DropColumn(
                name: "CommissionType",
                table: "CaseServicePerformers");

            migrationBuilder.DropColumn(
                name: "ExpectedWageRials",
                table: "CaseServicePerformers");

            migrationBuilder.DropColumn(
                name: "WageBaseRials",
                table: "CaseServicePerformers");
        }
    }
}
