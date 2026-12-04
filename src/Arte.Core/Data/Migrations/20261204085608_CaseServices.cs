using System;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class CaseServices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CaseServiceId",
                table: "CaseItems",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CaseServices",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    AgreedPriceRials = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ProgressPercent = table.Column<short>(type: "smallint", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    ChecklistEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    Checklist = table.Column<JsonDocument>(type: "jsonb", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseServices", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseServices_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServices_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseServiceAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssignedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AssignedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    UnassignedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UnassignedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseServiceAssignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseServiceAssignments_CaseServices_CaseServiceId",
                        column: x => x.CaseServiceId,
                        principalTable: "CaseServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceAssignments_Memberships_MembershipId",
                        column: x => x.MembershipId,
                        principalTable: "Memberships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceAssignments_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseServiceEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseId = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Data = table.Column<JsonDocument>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseServiceEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseServiceEvents_CaseServices_CaseServiceId",
                        column: x => x.CaseServiceId,
                        principalTable: "CaseServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceEvents_Cases_CaseId",
                        column: x => x.CaseId,
                        principalTable: "Cases",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServiceEvents_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CaseServicePerformers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    CaseServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    MembershipId = table.Column<Guid>(type: "uuid", nullable: false),
                    WorkNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RecordedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RecordedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    VoidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    VoidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    VoidReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CaseServicePerformers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CaseServicePerformers_CaseServices_CaseServiceId",
                        column: x => x.CaseServiceId,
                        principalTable: "CaseServices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServicePerformers_Memberships_MembershipId",
                        column: x => x.MembershipId,
                        principalTable: "Memberships",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CaseServicePerformers_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CaseItems_CaseServiceId",
                table: "CaseItems",
                column: "CaseServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceAssignments_CaseServiceId_MembershipId",
                table: "CaseServiceAssignments",
                columns: new[] { "CaseServiceId", "MembershipId" },
                unique: true,
                filter: "\"UnassignedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceAssignments_MembershipId",
                table: "CaseServiceAssignments",
                column: "MembershipId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceAssignments_TenantId_CaseServiceId",
                table: "CaseServiceAssignments",
                columns: new[] { "TenantId", "CaseServiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceAssignments_TenantId_MembershipId",
                table: "CaseServiceAssignments",
                columns: new[] { "TenantId", "MembershipId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceEvents_CaseId",
                table: "CaseServiceEvents",
                column: "CaseId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceEvents_CaseServiceId",
                table: "CaseServiceEvents",
                column: "CaseServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceEvents_TenantId_CaseId_Id",
                table: "CaseServiceEvents",
                columns: new[] { "TenantId", "CaseId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServiceEvents_TenantId_CaseServiceId_Id",
                table: "CaseServiceEvents",
                columns: new[] { "TenantId", "CaseServiceId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServicePerformers_CaseServiceId_MembershipId",
                table: "CaseServicePerformers",
                columns: new[] { "CaseServiceId", "MembershipId" },
                unique: true,
                filter: "\"VoidedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServicePerformers_MembershipId",
                table: "CaseServicePerformers",
                column: "MembershipId");

            migrationBuilder.CreateIndex(
                name: "IX_CaseServicePerformers_TenantId_CaseServiceId",
                table: "CaseServicePerformers",
                columns: new[] { "TenantId", "CaseServiceId" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServices_CaseId_SortOrder",
                table: "CaseServices",
                columns: new[] { "CaseId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_CaseServices_TenantId_CaseId",
                table: "CaseServices",
                columns: new[] { "TenantId", "CaseId" });

            migrationBuilder.AddForeignKey(
                name: "FK_CaseItems_CaseServices_CaseServiceId",
                table: "CaseItems",
                column: "CaseServiceId",
                principalTable: "CaseServices",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                INSERT INTO "CaseServices" ("Id", "TenantId", "CaseId", "Title", "Status", "ProgressPercent", "SortOrder", "ChecklistEnabled", "CreatedAt", "CreatedBy", "UpdatedAt")
                SELECT gen_random_uuid(), c."TenantId", c."Id", trim(s.svc), 'registered', 0, (s.ord - 1)::int, false, c."OpenedAt", c."OpenedBy", c."OpenedAt"
                FROM "Cases" c
                CROSS JOIN LATERAL unnest(c."RequestedServices") WITH ORDINALITY AS s(svc, ord)
                WHERE c."DeletedAt" IS NULL AND length(trim(s.svc)) > 0
                AND NOT EXISTS (SELECT 1 FROM "CaseServices" x WHERE x."CaseId" = c."Id" AND x."Title" = trim(s.svc) AND x."DeletedAt" IS NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CaseItems_CaseServices_CaseServiceId",
                table: "CaseItems");

            migrationBuilder.DropTable(
                name: "CaseServiceAssignments");

            migrationBuilder.DropTable(
                name: "CaseServiceEvents");

            migrationBuilder.DropTable(
                name: "CaseServicePerformers");

            migrationBuilder.DropTable(
                name: "CaseServices");

            migrationBuilder.DropIndex(
                name: "IX_CaseItems_CaseServiceId",
                table: "CaseItems");

            migrationBuilder.DropColumn(
                name: "CaseServiceId",
                table: "CaseItems");
        }
    }
}
