using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Servisyo.Web.Migrations
{
    /// <inheritdoc />
    public partial class MoneyColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SERVICES_PRICE",
                table: "SERVICES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PROVIDERS_COUNTS",
                table: "SERVICE_PROVIDERS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BOOKINGS_FEE",
                table: "BOOKINGS");

            migrationBuilder.AlterColumn<decimal>(
                name: "PRICE",
                table: "SERVICES",
                type: "money",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(10,2)",
                oldPrecision: 10,
                oldScale: 2);

            migrationBuilder.AlterColumn<decimal>(
                name: "BASE_FEE",
                table: "SERVICE_PROVIDERS",
                type: "money",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "decimal(10,2)",
                oldPrecision: 10,
                oldScale: 2,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "TOTAL_FEE",
                table: "BOOKINGS",
                type: "money",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(10,2)",
                oldPrecision: 10,
                oldScale: 2);

            migrationBuilder.AlterColumn<decimal>(
                name: "PRICE_SNAPSHOT",
                table: "BOOKING_SERVICES",
                type: "money",
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(10,2)",
                oldPrecision: 10,
                oldScale: 2);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SERVICES_PRICE",
                table: "SERVICES",
                sql: "[PRICE] >= 0 AND [PRICE] = ROUND([PRICE], 2)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PROVIDERS_COUNTS",
                table: "SERVICE_PROVIDERS",
                sql: "[REVIEW_COUNT] >= 0 AND ([BASE_FEE] IS NULL OR ([BASE_FEE] >= 0 AND [BASE_FEE] = ROUND([BASE_FEE], 2)))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BOOKINGS_FEE",
                table: "BOOKINGS",
                sql: "[TOTAL_FEE] >= 0 AND [TOTAL_FEE] = ROUND([TOTAL_FEE], 2)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BOOKING_SERVICES_PRICE",
                table: "BOOKING_SERVICES",
                sql: "[PRICE_SNAPSHOT] >= 0 AND [PRICE_SNAPSHOT] = ROUND([PRICE_SNAPSHOT], 2)");
        
            // database v2.13: the peso amounts of the five procedures are MONEY too; views refreshed
            foreach (var sql in Servisyo.Web.Data.MoneyColumnsSql.CreateAll) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // database v2.13 undone: the five procedures as they were, then EF changes the columns back
            foreach (var sql in Servisyo.Web.Data.MoneyColumnsSql.RestoreOld) migrationBuilder.Sql(sql);

            migrationBuilder.DropCheckConstraint(
                name: "CK_SERVICES_PRICE",
                table: "SERVICES");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PROVIDERS_COUNTS",
                table: "SERVICE_PROVIDERS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BOOKINGS_FEE",
                table: "BOOKINGS");

            migrationBuilder.DropCheckConstraint(
                name: "CK_BOOKING_SERVICES_PRICE",
                table: "BOOKING_SERVICES");

            migrationBuilder.AlterColumn<decimal>(
                name: "PRICE",
                table: "SERVICES",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "money");

            migrationBuilder.AlterColumn<decimal>(
                name: "BASE_FEE",
                table: "SERVICE_PROVIDERS",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "money",
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "TOTAL_FEE",
                table: "BOOKINGS",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "money");

            migrationBuilder.AlterColumn<decimal>(
                name: "PRICE_SNAPSHOT",
                table: "BOOKING_SERVICES",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "money");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SERVICES_PRICE",
                table: "SERVICES",
                sql: "[PRICE] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PROVIDERS_COUNTS",
                table: "SERVICE_PROVIDERS",
                sql: "[REVIEW_COUNT] >= 0 AND ([BASE_FEE] IS NULL OR [BASE_FEE] >= 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_BOOKINGS_FEE",
                table: "BOOKINGS",
                sql: "[TOTAL_FEE] >= 0");
        
            // database v2.13 undone: views refreshed after the columns are DECIMAL(10,2) again
            foreach (var sql in Servisyo.Web.Data.MoneyColumnsSql.RefreshAfterDown) migrationBuilder.Sql(sql);
        }
    }
}
