using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Servisyo.Web.Migrations
{
    /// <inheritdoc />
    public partial class ProviderProfileRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SERVICES_PROVIDER_ID",
                table: "SERVICES");

            migrationBuilder.AddColumn<string>(
                name: "ADDRESS",
                table: "PROVIDER_NAME_CHANGE_REQUESTS",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "BASE_FEE",
                table: "PROVIDER_NAME_CHANGE_REQUESTS",
                type: "money",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BUSINESS_NAME",
                table: "PROVIDER_NAME_CHANGE_REQUESTS",
                type: "nvarchar(155)",
                maxLength: 155,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PHONE_NUMBER",
                table: "PROVIDER_NAME_CHANGE_REQUESTS",
                type: "nvarchar(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "UX_SERVICES_PROVIDER_CATEGORY_NAME",
                table: "SERVICES",
                columns: new[] { "PROVIDER_ID", "CATEGORY_ID", "SERVICE_NAME" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE",
                table: "PROVIDER_NAME_CHANGE_REQUESTS",
                sql: "([BUSINESS_NAME] IS NULL AND [PHONE_NUMBER] IS NULL AND [ADDRESS] IS NULL AND [BASE_FEE] IS NULL) OR ([BUSINESS_NAME] IS NOT NULL AND [PHONE_NUMBER] IS NOT NULL AND [ADDRESS] IS NOT NULL AND [BASE_FEE] IS NOT NULL AND [BASE_FEE] >= 1 AND [BASE_FEE] <= 100000 AND [BASE_FEE] = ROUND([BASE_FEE], 2))");
        
            // database v2.14: usp_RegisterProvider, usp_AddService and usp_GetNotifications v2.14
            foreach (var sql in Servisyo.Web.Data.ProviderProfileSql.CreateAll) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // database v2.14 undone: the three procedures as they were (v2.13, v2.13, v2.12)
            foreach (var sql in Servisyo.Web.Data.ProviderProfileSql.RestoreOld) migrationBuilder.Sql(sql);

            migrationBuilder.DropIndex(
                name: "UX_SERVICES_PROVIDER_CATEGORY_NAME",
                table: "SERVICES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE",
                table: "PROVIDER_NAME_CHANGE_REQUESTS");

            migrationBuilder.DropColumn(
                name: "ADDRESS",
                table: "PROVIDER_NAME_CHANGE_REQUESTS");

            migrationBuilder.DropColumn(
                name: "BASE_FEE",
                table: "PROVIDER_NAME_CHANGE_REQUESTS");

            migrationBuilder.DropColumn(
                name: "BUSINESS_NAME",
                table: "PROVIDER_NAME_CHANGE_REQUESTS");

            migrationBuilder.DropColumn(
                name: "PHONE_NUMBER",
                table: "PROVIDER_NAME_CHANGE_REQUESTS");

            migrationBuilder.CreateIndex(
                name: "IX_SERVICES_PROVIDER_ID",
                table: "SERVICES",
                column: "PROVIDER_ID");
        }
    }
}
