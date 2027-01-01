using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <summary>Checklist on/off per business, and starter goods and jobs for body, electrics, A/C and wheels.</summary>
[DbContext(typeof(ArteDbContext))]
[Migration("20270101100000_ChecklistToggleAndMoreDefaults")]
public class ChecklistToggleAndMoreDefaults : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Tenants" ADD COLUMN "ChecklistsEnabled" boolean NOT NULL DEFAULT TRUE;

            INSERT INTO "StandardItems" ("Id", "Kind", "Category", "Title", "VehicleKinds", "SortOrder", "IsActive") VALUES
                ('659ba2c2-a303-543d-8c32-1075f46cee10', 'part', 'چرخ', 'رینگ', ARRAY['car', 'suv', 'van', 'pickup'], 173, TRUE),
                ('b6cb79c8-5805-56e5-8267-656efa6d2c78', 'part', 'چرخ', 'والف لاستیک', ARRAY['car', 'suv', 'van', 'pickup'], 174, TRUE),
                ('6948ff28-9289-5369-b597-82ce73cef169', 'part', 'چرخ', 'سرب بالانس', ARRAY['car', 'suv', 'van', 'pickup'], 175, TRUE),
                ('3e38fa08-61b1-506f-88ab-49d7c23ba4c8', 'part', 'برق و کولر', 'دینام', ARRAY['car', 'suv', 'van', 'pickup'], 176, TRUE),
                ('05f32d2a-eeb0-5626-be91-d874c5c45896', 'part', 'برق و کولر', 'استارت', ARRAY['car', 'suv', 'van', 'pickup'], 177, TRUE),
                ('b8f89e04-a0a4-535e-9d3e-0f6151b1ddc3', 'part', 'برق و کولر', 'فیوز و رله', ARRAY['car', 'suv', 'van', 'pickup'], 178, TRUE),
                ('f9ef21a9-b197-5b1e-89a4-851113d42c61', 'part', 'برق و کولر', 'کمپرسور کولر', ARRAY['car', 'suv', 'van', 'pickup'], 179, TRUE),
                ('f3887636-fed9-57ae-a3f4-60745056adf8', 'part', 'روغن و فیلتر', 'آب رادیاتور (لیتر)', ARRAY['car', 'suv', 'van', 'pickup'], 180, TRUE),
                ('b70c7d64-7620-5199-8ff7-621f0b9c5a3e', 'part', 'روغن و فیلتر', 'مکمل سوخت', ARRAY['car', 'suv', 'van', 'pickup'], 181, TRUE),
                ('38c0848f-c3fa-51a1-bfc7-656d225cad43', 'part', 'بدنه و رنگ', 'سپر جلو', ARRAY['car', 'suv', 'van', 'pickup'], 182, TRUE),
                ('934c0cd5-1bd4-54d2-8662-37ef152bae06', 'part', 'بدنه و رنگ', 'سپر عقب', ARRAY['car', 'suv', 'van', 'pickup'], 183, TRUE),
                ('762790f7-aa71-599f-8db4-8ec08d434391', 'part', 'بدنه و رنگ', 'گلگیر', ARRAY['car', 'suv', 'van', 'pickup'], 184, TRUE),
                ('e36d49ad-b409-5ff0-a382-d9fedc7ebe2e', 'part', 'بدنه و رنگ', 'آینه بغل', ARRAY['car', 'suv', 'van', 'pickup'], 185, TRUE),
                ('8910a8f1-2a39-5e79-9b9e-c3eb5b27f2e7', 'part', 'بدنه و رنگ', 'چراغ جلو (کامل)', ARRAY['car', 'suv', 'van', 'pickup'], 186, TRUE),
                ('8a71c3f6-138d-5c76-82ad-7627639e4936', 'labor', 'بدنه و رنگ', 'صافکاری (هر قطعه)', ARRAY['car', 'suv', 'van', 'pickup'], 187, TRUE),
                ('6400bd4a-8774-5913-9b11-37045b8e3c5d', 'labor', 'بدنه و رنگ', 'رنگ (هر قطعه)', ARRAY['car', 'suv', 'van', 'pickup'], 188, TRUE),
                ('2b1e4481-c3e6-5e37-95ec-01f4813d396b', 'labor', 'بدنه و رنگ', 'صافکاری بدون رنگ', ARRAY['car', 'suv', 'van', 'pickup'], 189, TRUE),
                ('b28d1d23-ddb2-5f38-8dc0-8ce5f80e1e24', 'labor', 'بدنه و رنگ', 'پولیش بدنه', ARRAY['car', 'suv', 'van', 'pickup'], 190, TRUE),
                ('283f3841-7936-554a-bc31-29a142d24a33', 'labor', 'بدنه و رنگ', 'تعویض قطعهٔ بدنه', ARRAY['car', 'suv', 'van', 'pickup'], 191, TRUE),
                ('1b80df26-d32f-5f04-b949-28911bab65be', 'part', 'بدنه و قاب', 'آینه (موتور)', ARRAY['motorcycle'], 192, TRUE),
                ('a8cf8ec9-da93-5d47-a3ab-349fb0efc952', 'part', 'بدنه و قاب', 'چراغ راهنما', ARRAY['motorcycle'], 193, TRUE),
                ('a27f2da5-5c94-5f27-91b5-e015ce00db42', 'part', 'بدنه و قاب', 'گلگیر (موتور)', ARRAY['motorcycle'], 194, TRUE),
                ('68f34383-cb52-523f-b43a-34c0dd72715a', 'part', 'بدنه و قاب', 'طلق', ARRAY['motorcycle'], 195, TRUE),
                ('627a0f91-2dce-593b-b4c8-833438a4a78a', 'part', 'بدنه و قاب', 'زین', ARRAY['motorcycle'], 196, TRUE),
                ('0872ba16-f21e-592b-a97c-00ec082378cf', 'part', 'بدنه و قاب', 'دسته کلاچ و ترمز', ARRAY['motorcycle'], 197, TRUE),
                ('8d56ced6-57b2-584d-b0e1-59d4cfd2c5c8', 'labor', 'بدنه و قاب', 'تعمیر بدنه و قاب', ARRAY['motorcycle'], 198, TRUE),
                ('68f73d87-9d6d-5805-8168-5f058004e0b5', 'labor', 'بدنه و قاب', 'تعویض قاب', ARRAY['motorcycle'], 199, TRUE);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "Tenants" DROP COLUMN "ChecklistsEnabled";
            DELETE FROM "StandardItems" WHERE "Id" IN ('659ba2c2-a303-543d-8c32-1075f46cee10', 'b6cb79c8-5805-56e5-8267-656efa6d2c78', '6948ff28-9289-5369-b597-82ce73cef169', '3e38fa08-61b1-506f-88ab-49d7c23ba4c8', '05f32d2a-eeb0-5626-be91-d874c5c45896', 'b8f89e04-a0a4-535e-9d3e-0f6151b1ddc3', 'f9ef21a9-b197-5b1e-89a4-851113d42c61', 'f3887636-fed9-57ae-a3f4-60745056adf8', 'b70c7d64-7620-5199-8ff7-621f0b9c5a3e', '38c0848f-c3fa-51a1-bfc7-656d225cad43', '934c0cd5-1bd4-54d2-8662-37ef152bae06', '762790f7-aa71-599f-8db4-8ec08d434391', 'e36d49ad-b409-5ff0-a382-d9fedc7ebe2e', '8910a8f1-2a39-5e79-9b9e-c3eb5b27f2e7', '8a71c3f6-138d-5c76-82ad-7627639e4936', '6400bd4a-8774-5913-9b11-37045b8e3c5d', '2b1e4481-c3e6-5e37-95ec-01f4813d396b', 'b28d1d23-ddb2-5f38-8dc0-8ce5f80e1e24', '283f3841-7936-554a-bc31-29a142d24a33', '1b80df26-d32f-5f04-b949-28911bab65be', 'a8cf8ec9-da93-5d47-a3ab-349fb0efc952', 'a27f2da5-5c94-5f27-91b5-e015ce00db42', '68f34383-cb52-523f-b43a-34c0dd72715a', '627a0f91-2dce-593b-b4c8-833438a4a78a', '0872ba16-f21e-592b-a97c-00ec082378cf', '8d56ced6-57b2-584d-b0e1-59d4cfd2c5c8', '68f73d87-9d6d-5805-8168-5f058004e0b5');
            """);
    }
}
