using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SignupDigestAndWelcomeSms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SignupAlertedAt",
                table: "Tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WelcomeSentAt",
                table: "Tenants",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SignupDigestMinutes",
                table: "PlatformSettings",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.CreateTable(
                name: "PlatformSmsTexts",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Text = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlatformSmsTexts", x => x.Key);
                });

            // Existing branches must not flood digest/welcome after deploy (doc 62 §3.2–3.3).
            migrationBuilder.Sql("""
                UPDATE "Tenants"
                SET "SignupAlertedAt" = NOW(), "WelcomeSentAt" = NOW()
                WHERE "SignupAlertedAt" IS NULL OR "WelcomeSentAt" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PlatformSmsTexts");

            migrationBuilder.DropColumn(
                name: "SignupAlertedAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "WelcomeSentAt",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "SignupDigestMinutes",
                table: "PlatformSettings");
        }
    }
}
