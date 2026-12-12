using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CenterManagmentSystem.Migrations
{
    /// <inheritdoc />
    public partial class AddOriginalPlannedAmount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "OriginalPlannedAmount",
                table: "Installments",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OriginalPlannedAmount",
                table: "Installments");
        }
    }
}
