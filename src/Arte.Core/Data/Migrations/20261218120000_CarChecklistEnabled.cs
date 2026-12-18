using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <summary>Shop setting for the non-motorcycle intake checklist (doc 59 §8). Default off.</summary>
[DbContext(typeof(ArteDbContext))]
[Migration("20261218120000_CarChecklistEnabled")]
public class CarChecklistEnabled : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "CarChecklistEnabled" boolean NOT NULL DEFAULT false;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "CarChecklistEnabled";
            """);
    }
}
