using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SmsOrdersModelSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "PackagesJson",
                table: "SmsSettings",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(8000)",
                oldMaxLength: 8000,
                oldDefaultValue: "[{\"code\":\"pkg_100k\",\"title\":\"۱۰۰ هزار تومان\",\"amountToman\":100000,\"isActive\":true,\"sortOrder\":1},{\"code\":\"pkg_500k\",\"title\":\"۵۰۰ هزار تومان\",\"amountToman\":500000,\"isActive\":true,\"sortOrder\":2},{\"code\":\"pkg_1m\",\"title\":\"۱ میلیون تومان\",\"amountToman\":1000000,\"isActive\":true,\"sortOrder\":3},{\"code\":\"pkg_5m\",\"title\":\"۵ میلیون تومان\",\"amountToman\":5000000,\"isActive\":true,\"sortOrder\":4},{\"code\":\"pkg_10m\",\"title\":\"۱۰ میلیون تومان\",\"amountToman\":10000000,\"isActive\":true,\"sortOrder\":5}]");

            migrationBuilder.UpdateData(
                table: "SmsSettings",
                keyColumn: "Id",
                keyValue: 1,
                column: "PackagesJson",
                value: "[{\"Code\":\"pkg_100k\",\"Title\":\"\\u06F1\\u06F0\\u06F0 \\u0647\\u0632\\u0627\\u0631 \\u062A\\u0648\\u0645\\u0627\\u0646\",\"AmountToman\":100000,\"IsActive\":true,\"SortOrder\":1},{\"Code\":\"pkg_500k\",\"Title\":\"\\u06F5\\u06F0\\u06F0 \\u0647\\u0632\\u0627\\u0631 \\u062A\\u0648\\u0645\\u0627\\u0646\",\"AmountToman\":500000,\"IsActive\":true,\"SortOrder\":2},{\"Code\":\"pkg_1m\",\"Title\":\"\\u06F1 \\u0645\\u06CC\\u0644\\u06CC\\u0648\\u0646 \\u062A\\u0648\\u0645\\u0627\\u0646\",\"AmountToman\":1000000,\"IsActive\":true,\"SortOrder\":3},{\"Code\":\"pkg_5m\",\"Title\":\"\\u06F5 \\u0645\\u06CC\\u0644\\u06CC\\u0648\\u0646 \\u062A\\u0648\\u0645\\u0627\\u0646\",\"AmountToman\":5000000,\"IsActive\":true,\"SortOrder\":4},{\"Code\":\"pkg_10m\",\"Title\":\"\\u06F1\\u06F0 \\u0645\\u06CC\\u0644\\u06CC\\u0648\\u0646 \\u062A\\u0648\\u0645\\u0627\\u0646\",\"AmountToman\":10000000,\"IsActive\":true,\"SortOrder\":5}]");

            migrationBuilder.CreateIndex(
                name: "IX_SmsOrderPayments_TenantId",
                table: "SmsOrderPayments",
                column: "TenantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SmsOrderPayments_TenantId",
                table: "SmsOrderPayments");

            migrationBuilder.AlterColumn<string>(
                name: "PackagesJson",
                table: "SmsSettings",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: false,
                defaultValue: "[{\"code\":\"pkg_100k\",\"title\":\"۱۰۰ هزار تومان\",\"amountToman\":100000,\"isActive\":true,\"sortOrder\":1},{\"code\":\"pkg_500k\",\"title\":\"۵۰۰ هزار تومان\",\"amountToman\":500000,\"isActive\":true,\"sortOrder\":2},{\"code\":\"pkg_1m\",\"title\":\"۱ میلیون تومان\",\"amountToman\":1000000,\"isActive\":true,\"sortOrder\":3},{\"code\":\"pkg_5m\",\"title\":\"۵ میلیون تومان\",\"amountToman\":5000000,\"isActive\":true,\"sortOrder\":4},{\"code\":\"pkg_10m\",\"title\":\"۱۰ میلیون تومان\",\"amountToman\":10000000,\"isActive\":true,\"sortOrder\":5}]",
                oldClrType: typeof(string),
                oldType: "character varying(8000)",
                oldMaxLength: 8000);

            migrationBuilder.UpdateData(
                table: "SmsSettings",
                keyColumn: "Id",
                keyValue: 1,
                column: "PackagesJson",
                value: "[{\"code\":\"pkg_100k\",\"title\":\"۱۰۰ هزار تومان\",\"amountToman\":100000,\"isActive\":true,\"sortOrder\":1},{\"code\":\"pkg_500k\",\"title\":\"۵۰۰ هزار تومان\",\"amountToman\":500000,\"isActive\":true,\"sortOrder\":2},{\"code\":\"pkg_1m\",\"title\":\"۱ میلیون تومان\",\"amountToman\":1000000,\"isActive\":true,\"sortOrder\":3},{\"code\":\"pkg_5m\",\"title\":\"۵ میلیون تومان\",\"amountToman\":5000000,\"isActive\":true,\"sortOrder\":4},{\"code\":\"pkg_10m\",\"title\":\"۱۰ میلیون تومان\",\"amountToman\":10000000,\"isActive\":true,\"sortOrder\":5}]");
        }
    }
}
