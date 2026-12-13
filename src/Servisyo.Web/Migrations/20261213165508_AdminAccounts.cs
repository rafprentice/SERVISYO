using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Servisyo.Web.Migrations
{
    /// <inheritdoc />
    public partial class AdminAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET",
                table: "ADMIN_ACTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET_TYPE",
                table: "ADMIN_ACTIONS");

            migrationBuilder.AddColumn<int>(
                name: "TARGET_ADMIN_ID",
                table: "ADMIN_ACTIONS",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ADMIN_ACTIONS_TARGET_ADMIN_ID",
                table: "ADMIN_ACTIONS",
                column: "TARGET_ADMIN_ID");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET",
                table: "ADMIN_ACTIONS",
                sql: "([TARGET_TYPE] = 'CUSTOMER' AND [TARGET_CUSTOMER_ID] IS NOT NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NULL AND [TARGET_ADMIN_ID] IS NULL) OR ([TARGET_TYPE] = 'SERVICE_PROVIDER' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NOT NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NULL AND [TARGET_ADMIN_ID] IS NULL) OR ([TARGET_TYPE] = 'REVIEW' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NOT NULL AND [TARGET_CATEGORY_ID] IS NULL AND [TARGET_ADMIN_ID] IS NULL) OR ([TARGET_TYPE] = 'CATEGORY' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NOT NULL AND [TARGET_ADMIN_ID] IS NULL) OR ([TARGET_TYPE] = 'ADMIN' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NULL AND [TARGET_ADMIN_ID] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET_TYPE",
                table: "ADMIN_ACTIONS",
                sql: "[TARGET_TYPE] IN ('CUSTOMER','SERVICE_PROVIDER','REVIEW','CATEGORY','ADMIN')");

            migrationBuilder.AddForeignKey(
                name: "FK_ADMIN_ACTIONS_USERS_TARGET_ADMIN_ID",
                table: "ADMIN_ACTIONS",
                column: "TARGET_ADMIN_ID",
                principalTable: "USERS",
                principalColumn: "USER_ID",
                onDelete: ReferentialAction.Restrict);
        
            // database v2.15: trg_Users_Audit writes "Admin ... registered a new Admin account: ..." for a new administrator
            foreach (var sql in Servisyo.Web.Data.AdminAccountsSql.CreateAll) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // database v2.15 undone: refused while ADMIN_ACTIONS has ADMIN rows; trg_Users_Audit as it was (v2.10)
            foreach (var sql in Servisyo.Web.Data.AdminAccountsSql.RestoreOld) migrationBuilder.Sql(sql);

            migrationBuilder.DropForeignKey(
                name: "FK_ADMIN_ACTIONS_USERS_TARGET_ADMIN_ID",
                table: "ADMIN_ACTIONS");

            migrationBuilder.DropIndex(
                name: "IX_ADMIN_ACTIONS_TARGET_ADMIN_ID",
                table: "ADMIN_ACTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET",
                table: "ADMIN_ACTIONS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET_TYPE",
                table: "ADMIN_ACTIONS");

            migrationBuilder.DropColumn(
                name: "TARGET_ADMIN_ID",
                table: "ADMIN_ACTIONS");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET",
                table: "ADMIN_ACTIONS",
                sql: "([TARGET_TYPE] = 'CUSTOMER' AND [TARGET_CUSTOMER_ID] IS NOT NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NULL) OR ([TARGET_TYPE] = 'SERVICE_PROVIDER' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NOT NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NULL) OR ([TARGET_TYPE] = 'REVIEW' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NOT NULL AND [TARGET_CATEGORY_ID] IS NULL) OR ([TARGET_TYPE] = 'CATEGORY' AND [TARGET_CUSTOMER_ID] IS NULL AND [TARGET_PROVIDER_ID] IS NULL AND [TARGET_REVIEW_ID] IS NULL AND [TARGET_CATEGORY_ID] IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ADMIN_ACTIONS_TARGET_TYPE",
                table: "ADMIN_ACTIONS",
                sql: "[TARGET_TYPE] IN ('CUSTOMER','SERVICE_PROVIDER','REVIEW','CATEGORY')");
        }
    }
}
