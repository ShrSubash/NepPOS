using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NepPOS.HeadOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class LoyaltyPoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Points",
                table: "SharedCustomers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PointsUsedInStore",
                table: "SharedCustomers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Points",
                table: "SharedCustomers");

            migrationBuilder.DropColumn(
                name: "PointsUsedInStore",
                table: "SharedCustomers");
        }
    }
}
