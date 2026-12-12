using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CenterManagmentSystem.Migrations
{
    /// <inheritdoc />
    public partial class RefactorStudentCourseId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SAFE MIGRATION: Preserve Student-Course relationships by creating Enrollments
            migrationBuilder.Sql(@"
                INSERT INTO Enrollments (StudentId, CourseId, BranchId, StartDate, TotalAgreedPrice)
                SELECT 
                    s.Id, 
                    s.CourseId, 
                    s.BranchId, 
                    s.RegistrationDate, 
                    COALESCE(c.DefaultPrice, 0)
                FROM Students s
                JOIN Courses c ON s.CourseId = c.Id
                WHERE NOT EXISTS (
                    SELECT 1 FROM Enrollments e WHERE e.StudentId = s.Id AND e.CourseId = s.CourseId
                );
            ");
            migrationBuilder.Sql(@"
                DECLARE @fkName NVARCHAR(MAX) = (
                    SELECT name FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('Students') AND name = 'FK_Students_Courses_CourseId'
                );
                IF @fkName IS NOT NULL
                    EXEC('ALTER TABLE [Students] DROP CONSTRAINT [' + @fkName + ']');

                IF EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Students_CourseId' AND object_id = OBJECT_ID('Students'))
                    DROP INDEX [IX_Students_CourseId] ON [Students];

                IF EXISTS (SELECT * FROM sys.columns WHERE Name = 'CourseId' AND Object_ID = Object_ID('Students'))
                BEGIN
                    DECLARE @dfName NVARCHAR(128);
                    SELECT @dfName = dc.name FROM sys.default_constraints dc INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID('Students') AND c.name = 'CourseId';
                    IF @dfName IS NOT NULL EXEC('ALTER TABLE [Students] DROP CONSTRAINT [' + @dfName + ']');
                    
                    ALTER TABLE [Students] DROP COLUMN [CourseId];
                END
            ");

            migrationBuilder.AddColumn<int>(
                name: "FailedLoginAttempts",
                table: "Users",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LockoutEnd",
                table: "Users",
                type: "datetime2",
                nullable: true);

            // Safe create Expenses table
            migrationBuilder.Sql(@"
                IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[Expenses]') AND type in (N'U'))
                BEGIN
                    CREATE TABLE [dbo].[Expenses](
                        [Id] [int] IDENTITY(1,1) NOT NULL,
                        [Title] [nvarchar](max) NOT NULL,
                        [Amount] [decimal](18, 2) NOT NULL,
                        [Date] [datetime2](7) NOT NULL,
                        [Description] [nvarchar](max) NULL,
                        [UserId] [int] NULL,
                        [BranchId] [int] NOT NULL,
                        [IsIncome] [bit] NOT NULL DEFAULT 0,
                        CONSTRAINT [PK_Expenses] PRIMARY KEY CLUSTERED ([Id] ASC)
                    );
                    ALTER TABLE [dbo].[Expenses]  WITH CHECK ADD  CONSTRAINT [FK_Expenses_Users_UserId] FOREIGN KEY([UserId])
                    REFERENCES [dbo].[Users] ([Id]);
                    ALTER TABLE [dbo].[Expenses] CHECK CONSTRAINT [FK_Expenses_Users_UserId];
                    
                    CREATE NONCLUSTERED INDEX [IX_Expenses_UserId] ON [dbo].[Expenses] ([UserId]);
                END
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Expenses");

            migrationBuilder.DropColumn(
                name: "FailedLoginAttempts",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "LockoutEnd",
                table: "Users");

            migrationBuilder.AddColumn<int>(
                name: "CourseId",
                table: "Students",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_Students_CourseId",
                table: "Students",
                column: "CourseId");

            migrationBuilder.AddForeignKey(
                name: "FK_Students_Courses_CourseId",
                table: "Students",
                column: "CourseId",
                principalTable: "Courses",
                principalColumn: "Id");
        }
    }
}
