using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CenterManagmentSystem.Migrations
{
    /// <inheritdoc />
    public partial class AddCourseIdSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Safely add CourseId to Students if it doesn't exist
            migrationBuilder.Sql(@"
                IF NOT EXISTS(SELECT * FROM sys.columns WHERE Name = N'CourseId' AND Object_ID = Object_ID(N'Students'))
                BEGIN
                    -- Add column with default value 0 (temp)
                    ALTER TABLE [Students] ADD [CourseId] int NOT NULL DEFAULT 0;
                    
                    -- Create Index
                    CREATE INDEX [IX_Students_CourseId] ON [Students] ([CourseId]);
                    
                    -- Add Foreign Key (Warning: This might fail if Course ID 0 does not exist and there are existing students. 
                    -- In a production env, handle data migration first. Here we assume generic fix or empty/consistent DB states.)
                    -- We use WITH NOCHECK to allow existing bad data (0) to persist until fixed, preventing crash.
                    ALTER TABLE [Students] WITH NOCHECK ADD CONSTRAINT [FK_Students_Courses_CourseId] FOREIGN KEY ([CourseId]) REFERENCES [Courses] ([Id]);
                    ALTER TABLE [Students] CHECK CONSTRAINT [FK_Students_Courses_CourseId];
                END
            ");

             // ActivityLogs is also mentioned in the migration as having CourseId.
             // It is nullable in the migration: CourseId = table.Column<int>(type: "int", nullable: true)
             migrationBuilder.Sql(@"
                IF NOT EXISTS(SELECT * FROM sys.columns WHERE Name = N'CourseId' AND Object_ID = Object_ID(N'ActivityLogs'))
                BEGIN
                    ALTER TABLE [ActivityLogs] ADD [CourseId] int NULL;
                    CREATE INDEX [IX_ActivityLogs_CourseId] ON [ActivityLogs] ([CourseId]);
                    ALTER TABLE [ActivityLogs] ADD CONSTRAINT [FK_ActivityLogs_Courses_CourseId] FOREIGN KEY ([CourseId]) REFERENCES [Courses] ([Id]);
                END
             ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
             // Optional: Remove column if needed.
             migrationBuilder.Sql(@"
                IF EXISTS(SELECT * FROM sys.columns WHERE Name = N'CourseId' AND Object_ID = Object_ID(N'Students'))
                BEGIN
                    ALTER TABLE [Students] DROP CONSTRAINT [FK_Students_Courses_CourseId];
                    DROP INDEX [IX_Students_CourseId] ON [Students];
                    ALTER TABLE [Students] DROP COLUMN [CourseId];
                END
             ");
             
             migrationBuilder.Sql(@"
                IF EXISTS(SELECT * FROM sys.columns WHERE Name = N'CourseId' AND Object_ID = Object_ID(N'ActivityLogs'))
                BEGIN
                    ALTER TABLE [ActivityLogs] DROP CONSTRAINT [FK_ActivityLogs_Courses_CourseId];
                    DROP INDEX [IX_ActivityLogs_CourseId] ON [ActivityLogs];
                    ALTER TABLE [ActivityLogs] DROP COLUMN [CourseId];
                END
             ");
        }
    }
}
