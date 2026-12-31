using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <summary>Doc 66 items 2, 3 and 5: apprentice's senior, customer acquisition source, staff documents.</summary>
[DbContext(typeof(ArteDbContext))]
[Migration("20261231090000_WorkshopFeedback")]
public class WorkshopFeedback : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Memberships" ADD COLUMN "MentorId" uuid NULL;
            ALTER TABLE "Customers" ADD COLUMN "AcquisitionSource" character varying(60) NULL;
            ALTER TABLE "Tenants" ADD COLUMN "CustomerSources" text[] NULL;

            -- An apprentice no longer sees every case; he works on the services given to him.
            UPDATE "Memberships"
               SET "Permissions" = array_append(array_remove(array_remove("Permissions", 'cases.view_all'), 'cases.work'), 'cases.work')
             WHERE "Role" = 'apprentice';

            CREATE TABLE "CustomerSourceChanges" (
                "Id" uuid NOT NULL CONSTRAINT "PK_CustomerSourceChanges" PRIMARY KEY,
                "TenantId" uuid NOT NULL,
                "CustomerId" uuid NOT NULL,
                "From" character varying(60) NULL,
                "To" character varying(60) NOT NULL,
                "ChangedBy" uuid NOT NULL,
                "At" timestamp with time zone NOT NULL
            );
            CREATE INDEX "IX_CustomerSourceChanges_TenantId_CustomerId_At" ON "CustomerSourceChanges" ("TenantId", "CustomerId", "At");

            CREATE TABLE "StaffDocuments" (
                "Id" uuid NOT NULL CONSTRAINT "PK_StaffDocuments" PRIMARY KEY,
                "TenantId" uuid NOT NULL,
                "MembershipId" uuid NOT NULL,
                "Kind" character varying(20) NOT NULL,
                "AmountRials" bigint NULL,
                "Serial" character varying(40) NULL,
                "HandedOn" date NULL,
                "HandedTo" character varying(80) NULL,
                "ReturnedOn" date NULL,
                "ReturnedTo" character varying(80) NULL,
                "Note" character varying(500) NULL,
                "StoragePath" character varying(200) NOT NULL,
                "ContentType" character varying(40) NOT NULL,
                "CreatedBy" uuid NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL,
                "DeletedAt" timestamp with time zone NULL,
                "DeletedBy" uuid NULL
            );
            CREATE INDEX "IX_StaffDocuments_TenantId_MembershipId" ON "StaffDocuments" ("TenantId", "MembershipId");

            CREATE TABLE "StaffDocumentEvents" (
                "Id" uuid NOT NULL CONSTRAINT "PK_StaffDocumentEvents" PRIMARY KEY,
                "TenantId" uuid NOT NULL,
                "DocumentId" uuid NOT NULL,
                "Type" character varying(20) NOT NULL,
                "Detail" character varying(500) NULL,
                "ActorUserId" uuid NOT NULL,
                "At" timestamp with time zone NOT NULL
            );
            CREATE INDEX "IX_StaffDocumentEvents_TenantId_DocumentId_At" ON "StaffDocumentEvents" ("TenantId", "DocumentId", "At");
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "StaffDocumentEvents";
            DROP TABLE IF EXISTS "StaffDocuments";
            DROP TABLE IF EXISTS "CustomerSourceChanges";
            ALTER TABLE "Tenants" DROP COLUMN IF EXISTS "CustomerSources";
            ALTER TABLE "Customers" DROP COLUMN IF EXISTS "AcquisitionSource";
            ALTER TABLE "Memberships" DROP COLUMN IF EXISTS "MentorId";
            """);
    }
}
