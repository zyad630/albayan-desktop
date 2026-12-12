using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CenterManagmentSystem.Migrations
{
    /// <inheritdoc />
    public partial class TestCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CanManageCash",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanViewFinancialReports",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "NormalizedName",
                table: "Students",
                type: "nvarchar(450)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "NormalizedPhone",
                table: "Students",
                type: "nvarchar(450)",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentId",
                table: "Payments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "IsDownPayment",
                table: "Installments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsMandatory",
                table: "AppVersions",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReleaseNotes",
                table: "AppVersions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpdateUrl",
                table: "AppVersions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Students_NormalizedName",
                table: "Students",
                column: "NormalizedName");

            migrationBuilder.CreateIndex(
                name: "IX_Students_NormalizedPhone",
                table: "Students",
                column: "NormalizedPhone");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_EnrollmentId",
                table: "Payments",
                column: "EnrollmentId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_EnrollmentId_IsVoided",
                table: "Payments",
                columns: new[] { "EnrollmentId", "IsVoided" });

            migrationBuilder.CreateIndex(
                name: "IX_Installments_EnrollmentId_DueDate",
                table: "Installments",
                columns: new[] { "EnrollmentId", "DueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Enrollments_CourseId_Id",
                table: "Enrollments",
                columns: new[] { "CourseId", "Id" });

            migrationBuilder.AddForeignKey(
                name: "FK_Payments_Enrollments_EnrollmentId",
                table: "Payments",
                column: "EnrollmentId",
                principalTable: "Enrollments",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Payments_Enrollments_EnrollmentId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Students_NormalizedName",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Students_NormalizedPhone",
                table: "Students");

            migrationBuilder.DropIndex(
                name: "IX_Payments_EnrollmentId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_EnrollmentId_IsVoided",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Installments_EnrollmentId_DueDate",
                table: "Installments");

            migrationBuilder.DropIndex(
                name: "IX_Enrollments_CourseId_Id",
                table: "Enrollments");

            migrationBuilder.DropColumn(
                name: "CanManageCash",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "CanViewFinancialReports",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "NormalizedName",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "NormalizedPhone",
                table: "Students");

            migrationBuilder.DropColumn(
                name: "EnrollmentId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "IsDownPayment",
                table: "Installments");

            migrationBuilder.DropColumn(
                name: "IsMandatory",
                table: "AppVersions");

            migrationBuilder.DropColumn(
                name: "ReleaseNotes",
                table: "AppVersions");

            migrationBuilder.DropColumn(
                name: "UpdateUrl",
                table: "AppVersions");
        }
    }
}
