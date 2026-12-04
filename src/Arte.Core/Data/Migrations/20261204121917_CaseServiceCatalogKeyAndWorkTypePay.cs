using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CaseServiceCatalogKeyAndWorkTypePay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CatalogKey",
                table: "CaseServices",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MembershipWorkTypePays",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    CatalogKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CommissionType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "none"),
                    CommissionPercent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    CommissionFixedRials = table.Column<long>(type: "bigint", nullable: true),
                    CommissionBase = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "case_total"),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MembershipWorkTypePays", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MembershipWorkTypePays_Memberships_MembershipId",
                        column: x => x.MembershipId,
                        principalTable: "Memberships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MembershipWorkTypePays_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServices_TenantId_CatalogKey",
                table: "CaseServices",
                columns: new[] { "TenantId", "CatalogKey" });

            migrationBuilder.CreateIndex(
                name: "IX_MembershipWorkTypePays_MembershipId",
                table: "MembershipWorkTypePays",
                column: "MembershipId");

            migrationBuilder.CreateIndex(
                name: "IX_MembershipWorkTypePays_TenantId_MembershipId_CatalogKey",
                table: "MembershipWorkTypePays",
                columns: new[] { "TenantId", "MembershipId", "CatalogKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MembershipWorkTypePays");

            migrationBuilder.DropIndex(
                name: "IX_CaseServices_TenantId_CatalogKey",
                table: "CaseServices");

            migrationBuilder.DropColumn(
                name: "CatalogKey",
                table: "CaseServices");
        }
    }
}
