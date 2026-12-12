using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CenterManagmentSystem.Migrations
{
    /// <inheritdoc />
    public partial class AddCourseIdToExpense : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CourseId",
                table: "Expenses",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_CourseId",
                table: "Expenses",
                column: "CourseId");

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Courses_CourseId",
                table: "Expenses",
                column: "CourseId",
                principalTable: "Courses",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Courses_CourseId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_CourseId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "CourseId",
                table: "Expenses");
        }
    }
}
