using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class StandardCatalogBrandItemsRemaining : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "StandardItems",
                columns: new[] { "Id", "Brand", "Category", "IsActive", "Kind", "SortOrder", "Title", "VehicleKinds" },
                values: new object[,]
                {
                    { new Guid("121cf408-5725-5721-9012-8e6e3cd36fa4"), "JT", "انتقال قدرت", true, "part", 167, "دنده جلو (گیربکس) JT", new[] { "motorcycle" } },
                    { new Guid("15722432-5cf2-5b9a-bf44-abf82d9d2710"), "RK", "انتقال قدرت", true, "part", 166, "دنده جلو (گیربکس) RK", new[] { "motorcycle" } },
                    { new Guid("1695827c-a97e-5c0a-b6a9-a3ddc09c0e28"), "NGK", "موتور", true, "part", 128, "شمع NGK", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("19156c97-0589-5fde-a2ee-264021687616"), "بوش", "موتور", true, "part", 129, "شمع بوش", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("2777f04b-d057-5e84-95cd-c5fa9a6ac751"), "میکونی", "موتور", true, "part", 172, "کاربراتور میکونی", new[] { "motorcycle" } },
                    { new Guid("28c3b013-261c-554a-b779-e6d385870bc2"), "اسپیدی", "روغن و فیلتر", true, "part", 144, "روغن موتور اسپیدی", new[] { "motorcycle" } },
                    { new Guid("31112b38-7afd-5d5d-8a70-a15497cad9c9"), "ولتا", "برق", true, "part", 151, "باتری ولتا", new[] { "motorcycle" } },
                    { new Guid("34451758-eb4a-55ec-a930-b6292d950520"), "های‌کیو", "ترمز", true, "part", 161, "لنت ترمز عقب های‌کیو", new[] { "motorcycle" } },
                    { new Guid("34607fb9-72b1-5335-8147-a0f3847f7dcb"), "پارس لنت", "ترمز", true, "part", 157, "لنت ترمز جلو پارس لنت", new[] { "motorcycle" } },
                    { new Guid("392e80d0-8482-5b45-9c11-ba5e4c2517cd"), "DID", "انتقال قدرت", true, "part", 168, "طبق‌دنده عقب DID", new[] { "motorcycle" } },
                    { new Guid("421b2a11-04cd-50ff-9e57-64a680881fa2"), "صبا باتری", "برق", true, "part", 150, "باتری صبا باتری", new[] { "motorcycle" } },
                    { new Guid("431425f1-21af-5ba1-a344-9bddd025da11"), "سیلور", "برق", true, "part", 152, "باتری سیلور", new[] { "motorcycle" } },
                    { new Guid("56708779-81d9-5c3b-8ee2-8bc09bbaaa4b"), "امکو", "ترمز", true, "part", 139, "لنت ترمز عقب امکو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("5b6200a2-c7b1-5bea-b608-dc3064f436c6"), "ایران یاسا", "چرخ", true, "part", 147, "لاستیک جلو ایران یاسا", new[] { "motorcycle" } },
                    { new Guid("60edb845-1fe2-57ba-9ee1-dc65ed5dfc7a"), "PMS", "برق", true, "part", 153, "باتری PMS", new[] { "motorcycle" } },
                    { new Guid("700b79d6-84cc-5e7d-9e5a-09fa08e80c1f"), "DID", "انتقال قدرت", true, "part", 165, "دنده جلو (گیربکس) DID", new[] { "motorcycle" } },
                    { new Guid("7c2a1021-18ef-5fdf-941b-1c680ccf2167"), "امکو", "ترمز", true, "part", 156, "لنت ترمز جلو امکو", new[] { "motorcycle" } },
                    { new Guid("8038af15-1f1a-5190-a6e9-6d5b2069040d"), "کوکما", "انتقال قدرت", true, "part", 164, "زنجیر کوکما", new[] { "motorcycle" } },
                    { new Guid("80543db0-0349-5e97-aa8c-76b6400dd15d"), "RK", "انتقال قدرت", true, "part", 169, "طبق‌دنده عقب RK", new[] { "motorcycle" } },
                    { new Guid("83598569-092a-5a30-aee2-5c73d796db57"), "امکو", "ترمز", true, "part", 134, "لنت ترمز جلو امکو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("85018181-51b4-57c2-9395-acb6259ad37e"), "نور", "موتور", true, "part", 131, "شمع نور", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("8579e2a9-ae85-57b2-8748-f1e9038207df"), "های‌کیو", "ترمز", true, "part", 142, "لنت ترمز عقب های‌کیو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("86fe1478-ff88-5bef-96a4-5854f7dd9530"), "پارس لنت", "ترمز", true, "part", 138, "لنت ترمز عقب پارس لنت", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("94667c74-1a60-536d-b27e-931454ccd69c"), "ایران یاسا", "چرخ", true, "part", 149, "لاستیک عقب ایران یاسا", new[] { "motorcycle" } },
                    { new Guid("96001463-6e20-59fc-9730-51152b665e29"), "های‌کیو", "ترمز", true, "part", 137, "لنت ترمز جلو های‌کیو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("97e7b832-c02e-5703-a517-3c61f07fcd5f"), "تکستار", "ترمز", true, "part", 141, "لنت ترمز عقب تکستار", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("b1c4a7ad-a6ee-59ea-aac5-2ef18a37d4f0"), "عظام", "موتور", true, "part", 132, "شمع عظام", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("b987a4e4-6880-5573-bb61-253e3ef694e7"), "دنسو", "موتور", true, "part", 130, "شمع دنسو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("ba9de41e-b1e0-556c-b628-6ad731385939"), "پارس لنت", "ترمز", true, "part", 133, "لنت ترمز جلو پارس لنت", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("bb1f923a-7cc2-567a-8588-ec6a2c70cf97"), "یزد تایر", "چرخ", true, "part", 146, "لاستیک جلو یزد تایر", new[] { "motorcycle" } },
                    { new Guid("bd74c76e-391b-5cca-9677-c45956d27a12"), "RK", "انتقال قدرت", true, "part", 163, "زنجیر RK", new[] { "motorcycle" } },
                    { new Guid("bd9af3c0-8b12-51b9-a567-5e0b448fa497"), "NGK", "موتور", true, "part", 155, "شمع NGK", new[] { "motorcycle" } },
                    { new Guid("c0b7578f-16b6-50e7-b56c-6d254fd97bca"), "اچ‌تی‌سی", "روغن و فیلتر", true, "part", 145, "روغن موتور اچ‌تی‌سی", new[] { "motorcycle" } },
                    { new Guid("c120f087-b5a5-5c9f-bc78-ad20a5ddda09"), "DID", "انتقال قدرت", true, "part", 162, "زنجیر DID", new[] { "motorcycle" } },
                    { new Guid("c3cf4ccd-6126-5ada-b583-a0f8ebd7f23e"), "های‌کیو", "ترمز", true, "part", 158, "لنت ترمز جلو های‌کیو", new[] { "motorcycle" } },
                    { new Guid("c6bedf07-7a0d-59f0-b2dd-76a3c73d98cd"), "امکو", "ترمز", true, "part", 159, "لنت ترمز عقب امکو", new[] { "motorcycle" } },
                    { new Guid("cc7ee203-d0c6-5ad5-9e9e-086632df5913"), "ایساکو", "ترمز", true, "part", 140, "لنت ترمز عقب ایساکو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("d05abc37-185f-56e4-be36-0e3ab2a147b1"), "JT", "انتقال قدرت", true, "part", 170, "طبق‌دنده عقب JT", new[] { "motorcycle" } },
                    { new Guid("d39fb336-0b19-5020-82d5-13c625676e0b"), "تکستار", "ترمز", true, "part", 136, "لنت ترمز جلو تکستار", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("d8666e42-d2c1-57d9-ac96-5ea3425c6cd6"), "MTV", "برق", true, "part", 154, "باتری MTV", new[] { "motorcycle" } },
                    { new Guid("da964e28-f9e5-5e11-83d8-3eae16280e76"), "یزد تایر", "چرخ", true, "part", 148, "لاستیک عقب یزد تایر", new[] { "motorcycle" } },
                    { new Guid("eb95e868-74ed-5958-b44a-70bc8e617738"), "پارس لنت", "ترمز", true, "part", 160, "لنت ترمز عقب پارس لنت", new[] { "motorcycle" } },
                    { new Guid("ec59b93c-573f-5440-8188-e33569142c46"), "کیه‌ین", "موتور", true, "part", 171, "کاربراتور کیه‌ین", new[] { "motorcycle" } },
                    { new Guid("f0b7af63-bfb9-5493-a188-531863e58b0d"), "ایساکو", "ترمز", true, "part", 135, "لنت ترمز جلو ایساکو", new[] { "car", "suv", "van", "pickup" } },
                    { new Guid("f27ccce3-de53-5304-9a24-5d39d09333ba"), "بهران", "روغن و فیلتر", true, "part", 143, "روغن موتور بهران", new[] { "motorcycle" } }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("121cf408-5725-5721-9012-8e6e3cd36fa4"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("15722432-5cf2-5b9a-bf44-abf82d9d2710"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("1695827c-a97e-5c0a-b6a9-a3ddc09c0e28"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("19156c97-0589-5fde-a2ee-264021687616"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("2777f04b-d057-5e84-95cd-c5fa9a6ac751"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("28c3b013-261c-554a-b779-e6d385870bc2"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("31112b38-7afd-5d5d-8a70-a15497cad9c9"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("34451758-eb4a-55ec-a930-b6292d950520"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("34607fb9-72b1-5335-8147-a0f3847f7dcb"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("392e80d0-8482-5b45-9c11-ba5e4c2517cd"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("421b2a11-04cd-50ff-9e57-64a680881fa2"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("431425f1-21af-5ba1-a344-9bddd025da11"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("56708779-81d9-5c3b-8ee2-8bc09bbaaa4b"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("5b6200a2-c7b1-5bea-b608-dc3064f436c6"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("60edb845-1fe2-57ba-9ee1-dc65ed5dfc7a"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("700b79d6-84cc-5e7d-9e5a-09fa08e80c1f"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("7c2a1021-18ef-5fdf-941b-1c680ccf2167"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("8038af15-1f1a-5190-a6e9-6d5b2069040d"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("80543db0-0349-5e97-aa8c-76b6400dd15d"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("83598569-092a-5a30-aee2-5c73d796db57"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("85018181-51b4-57c2-9395-acb6259ad37e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("8579e2a9-ae85-57b2-8748-f1e9038207df"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("86fe1478-ff88-5bef-96a4-5854f7dd9530"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("94667c74-1a60-536d-b27e-931454ccd69c"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("96001463-6e20-59fc-9730-51152b665e29"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("97e7b832-c02e-5703-a517-3c61f07fcd5f"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("b1c4a7ad-a6ee-59ea-aac5-2ef18a37d4f0"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("b987a4e4-6880-5573-bb61-253e3ef694e7"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("ba9de41e-b1e0-556c-b628-6ad731385939"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("bb1f923a-7cc2-567a-8588-ec6a2c70cf97"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("bd74c76e-391b-5cca-9677-c45956d27a12"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("bd9af3c0-8b12-51b9-a567-5e0b448fa497"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("c0b7578f-16b6-50e7-b56c-6d254fd97bca"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("c120f087-b5a5-5c9f-bc78-ad20a5ddda09"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("c3cf4ccd-6126-5ada-b583-a0f8ebd7f23e"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("c6bedf07-7a0d-59f0-b2dd-76a3c73d98cd"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("cc7ee203-d0c6-5ad5-9e9e-086632df5913"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("d05abc37-185f-56e4-be36-0e3ab2a147b1"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("d39fb336-0b19-5020-82d5-13c625676e0b"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("d8666e42-d2c1-57d9-ac96-5ea3425c6cd6"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("da964e28-f9e5-5e11-83d8-3eae16280e76"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("eb95e868-74ed-5958-b44a-70bc8e617738"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("ec59b93c-573f-5440-8188-e33569142c46"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("f0b7af63-bfb9-5493-a188-531863e58b0d"));

            migrationBuilder.DeleteData(
                table: "StandardItems",
                keyColumn: "Id",
                keyValue: new Guid("f27ccce3-de53-5304-9a24-5d39d09333ba"));
        }
    }
}
