using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NepPOS.Infrastructure.Database.Migrations.Workforce
{
    /// <inheritdoc />
    public partial class StaffCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CardHash",
                table: "Employees",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Employees_CardHash",
                table: "Employees",
                column: "CardHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Employees_CardHash",
                table: "Employees");

            migrationBuilder.DropColumn(
                name: "CardHash",
                table: "Employees");
        }
    }
}
