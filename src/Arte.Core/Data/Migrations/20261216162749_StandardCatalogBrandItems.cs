using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class StandardCatalogBrandItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "StandardItems",
                columns: new[] { "Id", "Brand", "Category", "IsActive", "Kind", "SortOrder", "Title", "VehicleKinds" },
                values: new object[,]
                {
                    { new Guid("11997b2f-bbc2-5fba-960a-6e4b0168df7c"), "بهران فیلتر", "روغن و فیلتر", true, "part", 103, "فیلتر هوا بهران فیلتر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("13e71789-2105-52ee-b429-993187d3a977"), "بهران فیلتر", "روغن و فیلتر", true, "part", 106, "فیلتر کابین بهران فیلتر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("13e7ebf6-0eba-5d26-8f77-3b2019002c96"), "یزد تایر", "چرخ", true, "part", 118, "لاستیک یزد تایر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("19e9a9c6-f218-5bb0-8200-f4ca1fe5ceb7"), "کاسترول", "روغن و فیلتر", true, "part", 98, "روغن موتور (لیتر) کاسترول", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("1f6ee46f-9018-512f-8cb2-b967be5984a0"), "سرکان", "روغن و فیلتر", true, "part", 105, "فیلتر کابین سرکان", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("26c6e002-9ac0-54bc-bcfc-40b697b36355"), "کویر تایر", "چرخ", true, "part", 117, "لاستیک کویر تایر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("42233b3f-41af-57c3-ab8b-a1829c369b53"), "هانکوک", "چرخ", true, "part", 123, "لاستیک هانکوک", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("466bf192-4e09-546a-9f8b-f8520b07fd06"), "بوش", "روغن و فیلتر", true, "part", 104, "فیلتر هوا بوش", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("5199d045-ea2e-516d-aa8e-0b18761e555e"), "میشلن", "چرخ", true, "part", 125, "لاستیک میشلن", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("533efb75-7d59-5a7b-a4ac-4e54d82aa0f7"), "بوش", "روغن و فیلتر", true, "part", 107, "فیلتر کابین بوش", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("5487f899-b6ee-5bfd-a7a2-68fd267d957d"), "سرکان", "روغن و فیلتر", true, "part", 99, "فیلتر روغن سرکان", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("609cb7a0-a352-585a-9e31-aecfdc12e15e"), "بوش", "روغن و فیلتر", true, "part", 110, "فیلتر بنزین بوش", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("621d1f9d-fb99-55f2-bc65-b4a18135c17e"), "بارز", "چرخ", true, "part", 116, "لاستیک بارز", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("6bd05aa4-3ff6-5b28-a010-cf84d0bca5c1"), "سرکان", "روغن و فیلتر", true, "part", 102, "فیلتر هوا سرکان", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("6f898bb8-eafa-5c45-aac7-598bc8648544"), "سپاهان", "روغن و فیلتر", true, "part", 96, "روغن موتور (لیتر) سپاهان", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("722bf99c-3a8b-5f87-a1e8-c055ccec195b"), "ایرانول", "روغن و فیلتر", true, "part", 94, "روغن موتور (لیتر) ایرانول", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("74f46eb4-3912-5090-9680-120d1ecf9416"), "بهران فیلتر", "روغن و فیلتر", true, "part", 100, "فیلتر روغن بهران فیلتر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("808bdf81-fd3f-51cb-a7ff-f4732b67e1f8"), "نکسن", "چرخ", true, "part", 126, "لاستیک نکسن", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("8306aed9-d0bb-5377-8a1c-61e91fad0ff4"), "بوش", "روغن و فیلتر", true, "part", 101, "فیلتر روغن بوش", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("85b93529-f84a-5060-89ef-01dc06d3b37b"), "صبا باتری", "برق و کولر", true, "part", 111, "باتری صبا باتری", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("acadec21-4be2-5d19-b008-3d049c5f44db"), "ایران تایر", "چرخ", true, "part", 119, "لاستیک ایران تایر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("b5a7a1dc-83a4-5c11-afbd-4fcfdefaf33f"), "گلدستون", "چرخ", true, "part", 121, "لاستیک گلدستون", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("b9689604-6565-53aa-bae6-19383acc0dfc"), "سپاهان باتری", "برق و کولر", true, "part", 112, "باتری سپاهان باتری", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("bdd167d4-2cde-5b31-9d67-59b245667777"), "ولگا", "برق و کولر", true, "part", 113, "باتری ولگا", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("c248ea7d-545c-5cd5-8d91-39b01012d702"), "سرکان", "روغن و فیلتر", true, "part", 108, "فیلتر بنزین سرکان", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("d615c849-5c2c-53e9-b9e1-c3df6b217e3e"), "بریجستون", "چرخ", true, "part", 127, "لاستیک بریجستون", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("db5710dc-cfc0-5e94-bf02-a9d06281da53"), "رازی", "چرخ", true, "part", 120, "لاستیک رازی", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("dc15072f-659c-538b-aca1-f6f194793d82"), "کومهو", "چرخ", true, "part", 124, "لاستیک کومهو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("dd312a9b-f224-5003-ba46-ae11c2cfe38c"), "بهران فیلتر", "روغن و فیلتر", true, "part", 109, "فیلتر بنزین بهران فیلتر", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("df8cfb67-ede9-5522-b8f3-2baeae0f727c"), "آذر باتری", "برق و کولر", true, "part", 114, "باتری آذر باتری", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("e8933715-a325-5a37-b143-1f0b1f02ee3e"), "بهران", "روغن و فیلتر", true, "part", 95, "روغن موتور (لیتر) بهران", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("eb13bad2-9a82-5061-b317-eba1118fdcdb"), "نفت پارس", "روغن و فیلتر", true, "part", 97, "روغن موتور (لیتر) نفت پارس", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("ebc6f5dd-d743-572d-9a85-555d72b21efc"), "برنا باتری", "برق و کولر", true, "part", 115, "باتری برنا باتری", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("f7883446-6c1c-5646-9d5d-d6e9fc8c8564"), "دنا", "چرخ", true, "part", 122, "لاستیک دنا", new[] { "car", "suv", "van", "pickup" } }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("11997b2f-bbc2-5fba-960a-6e4b0168df7c"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("13e71789-2105-52ee-b429-993187d3a977"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("13e7ebf6-0eba-5d26-8f77-3b2019002c96"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("19e9a9c6-f218-5bb0-8200-f4ca1fe5ceb7"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("1f6ee46f-9018-512f-8cb2-b967be5984a0"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("26c6e002-9ac0-54bc-bcfc-40b697b36355"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("42233b3f-41af-57c3-ab8b-a1829c369b53"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("466bf192-4e09-546a-9f8b-f8520b07fd06"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("5199d045-ea2e-516d-aa8e-0b18761e555e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("533efb75-7d59-5a7b-a4ac-4e54d82aa0f7"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("5487f899-b6ee-5bfd-a7a2-68fd267d957d"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("609cb7a0-a352-585a-9e31-aecfdc12e15e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("621d1f9d-fb99-55f2-bc65-b4a18135c17e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("6bd05aa4-3ff6-5b28-a010-cf84d0bca5c1"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("6f898bb8-eafa-5c45-aac7-598bc8648544"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("722bf99c-3a8b-5f87-a1e8-c055ccec195b"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("74f46eb4-3912-5090-9680-120d1ecf9416"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("808bdf81-fd3f-51cb-a7ff-f4732b67e1f8"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("8306aed9-d0bb-5377-8a1c-61e91fad0ff4"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("85b93529-f84a-5060-89ef-01dc06d3b37b"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("acadec21-4be2-5d19-b008-3d049c5f44db"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("b5a7a1dc-83a4-5c11-afbd-4fcfdefaf33f"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("b9689604-6565-53aa-bae6-19383acc0dfc"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("bdd167d4-2cde-5b31-9d67-59b245667777"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("c248ea7d-545c-5cd5-8d91-39b01012d702"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("d615c849-5c2c-53e9-b9e1-c3df6b217e3e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("db5710dc-cfc0-5e94-bf02-a9d06281da53"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("dc15072f-659c-538b-aca1-f6f194793d82"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("dd312a9b-f224-5003-ba46-ae11c2cfe38c"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("df8cfb67-ede9-5522-b8f3-2baeae0f727c"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("e8933715-a325-5a37-b143-1f0b1f02ee3e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("eb13bad2-9a82-5061-b317-eba1118fdcdb"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("ebc6f5dd-d743-572d-9a85-555d72b21efc"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("f7883446-6c1c-5646-9d5d-d6e9fc8c8564"));
        }
    }
}
