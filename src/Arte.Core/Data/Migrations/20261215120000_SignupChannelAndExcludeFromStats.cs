using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

[DbContext(typeof(ArteDbContext))]
[Migration("20261215120000_SignupChannelAndExcludeFromStats")]
public partial class SignupChannelAndExcludeFromStats : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "ExcludeFromStats" boolean NOT NULL DEFAULT false;
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "UtmSource" character varying(80) NULL;
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "UtmMedium" character varying(80) NULL;
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "UtmCampaign" character varying(120) NULL;
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "ReferrerHost" character varying(200) NULL;
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "AcquisitionSource" character varying(32) NULL;
            ALTER TABLE "Tenants" ADD COLUMN IF NOT EXISTS "AcquisitionOther" character varying(80) NULL;
            -- Existing shops stay out of festival capacity and platform acquisition stats (doc 58 §8.1).
            UPDATE "Tenants" SET "ExcludeFromStats" = true;
            CREATE INDEX IF NOT EXISTS "IX_Tenants_ExcludeFromStats" ON "Tenants" ("ExcludeFromStats");
            CREATE INDEX IF NOT EXISTS "IX_Tenants_AcquisitionSource" ON "Tenants" ("AcquisitionSource");
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP INDEX IF EXISTS "IX_Tenants_AcquisitionSource";
            DROP INDEX IF EXISTS "IX_Tenants_ExcludeFromStats";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "AcquisitionOther";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "AcquisitionSource";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "ReferrerHost";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "UtmCampaign";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "UtmMedium";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "UtmSource";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "ExcludeFromStats";
            """);
    }
}
