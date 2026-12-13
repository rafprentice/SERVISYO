using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Servisyo.Web.Migrations
{
    /// <inheritdoc />
    public partial class ServicePriceLimit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {

        
            // database v2.16: usp_AddService - a price is at most 100,000
            foreach (var sql in Servisyo.Web.Data.ServicePriceSql.CreateAll) migrationBuilder.Sql(sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // database v2.16 undone: usp_AddService as it was (v2.14)
            foreach (var sql in Servisyo.Web.Data.ServicePriceSql.RestoreOld) migrationBuilder.Sql(sql);


        }
    }
}
