using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Servisyo.Web.Migrations
{
    /// <inheritdoc />
    public partial class ReviewReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "FLAGGED_AT",
                table: "REVIEWS",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FLAG_REASON",
                table: "REVIEWS",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_REVIEWS_FLAG",
                table: "REVIEWS",
                sql: "([FLAG_REASON] IS NULL AND [FLAGGED_AT] IS NULL) OR ([FLAG_REASON] IS NOT NULL AND [FLAGGED_AT] IS NOT NULL AND LEN(LTRIM([FLAG_REASON])) > 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_REVIEWS_FLAG",
                table: "REVIEWS");

            migrationBuilder.DropColumn(
                name: "FLAGGED_AT",
                table: "REVIEWS");

            migrationBuilder.DropColumn(
                name: "FLAG_REASON",
                table: "REVIEWS");
        }
    }
}
