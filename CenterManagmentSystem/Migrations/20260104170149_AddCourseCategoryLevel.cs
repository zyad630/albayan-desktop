using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CenterManagmentSystem.Migrations
{
    /// <inheritdoc />
    public partial class AddCourseCategoryLevel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Courses')
                BEGIN
                    IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Category' AND Object_ID = Object_ID('Courses'))
                    BEGIN
                        ALTER TABLE [Courses] ADD [Category] nvarchar(max) NOT NULL DEFAULT '';
                    END

                    IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Level' AND Object_ID = Object_ID('Courses'))
                    BEGIN
                        ALTER TABLE [Courses] ADD [Level] nvarchar(max) NOT NULL DEFAULT '';
                    END
                END
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Courses')
                BEGIN
                    IF EXISTS (SELECT * FROM sys.columns WHERE Name = 'Category' AND Object_ID = Object_ID('Courses'))
                    BEGIN
                        DECLARE @dfNameCategory NVARCHAR(128);
                        SELECT @dfNameCategory = dc.name FROM sys.default_constraints dc INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID('Courses') AND c.name = 'Category';
                        IF @dfNameCategory IS NOT NULL EXEC('ALTER TABLE [Courses] DROP CONSTRAINT [' + @dfNameCategory + ']');
                        
                        ALTER TABLE [Courses] DROP COLUMN [Category];
                    END

                    IF EXISTS (SELECT * FROM sys.columns WHERE Name = 'Level' AND Object_ID = Object_ID('Courses'))
                    BEGIN
                        DECLARE @dfNameLevel NVARCHAR(128);
                        SELECT @dfNameLevel = dc.name FROM sys.default_constraints dc INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id WHERE dc.parent_object_id = OBJECT_ID('Courses') AND c.name = 'Level';
                        IF @dfNameLevel IS NOT NULL EXEC('ALTER TABLE [Courses] DROP CONSTRAINT [' + @dfNameLevel + ']');

                        ALTER TABLE [Courses] DROP COLUMN [Level];
                    END
                END
            ");
        }
    }
}
