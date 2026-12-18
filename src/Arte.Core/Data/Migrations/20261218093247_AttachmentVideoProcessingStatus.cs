using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AttachmentVideoProcessingStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ProcessingAttempts",
                table: "CaseAttachments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ProcessingStatus",
                table: "CaseAttachments",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessingUpdatedAt",
                table: "CaseAttachments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CaseAttachments_ProcessingStatus_ProcessingUpdatedAt",
                table: "CaseAttachments",
                columns: new[] { "ProcessingStatus", "ProcessingUpdatedAt" },
                filter: "\"ProcessingStatus\" IN ('processing', 'failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CaseAttachments_ProcessingStatus_ProcessingUpdatedAt",
                table: "CaseAttachments");

            migrationBuilder.DropColumn(
                name: "ProcessingAttempts",
                table: "CaseAttachments");

            migrationBuilder.DropColumn(
                name: "ProcessingStatus",
                table: "CaseAttachments");

            migrationBuilder.DropColumn(
                name: "ProcessingUpdatedAt",
                table: "CaseAttachments");
        }
    }
}
