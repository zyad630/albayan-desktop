using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using CenterManagmentSystem.Services; // For Interfaces
using Microsoft.Data.SqlClient;

namespace CenterManagmentSystem.Data
{
    public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();

            // Use the SAME connection settings as the application.
            // This avoids relying on LocalDB (which might not be installed on the machine).
            string connectionString;
            try
            {
                var config = new ConfigService();
                connectionString = config.GetConnectionString();
            }
            catch (System.Exception ex)
            {
                // P2-6: Read fallback connection string from environment or gitignored appsettings.Development.json
                connectionString = System.Environment.GetEnvironmentVariable("DB_FALLBACK_CONNECTION") ??
                                   System.Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection") ?? "";

                if (string.IsNullOrEmpty(connectionString))
                {
                    var devSettingsPath = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "appsettings.Development.json");
                    if (System.IO.File.Exists(devSettingsPath))
                    {
                        try
                        {
                            var json = System.IO.File.ReadAllText(devSettingsPath);
                            using (var doc = System.Text.Json.JsonDocument.Parse(json))
                            {
                                if (doc.RootElement.TryGetProperty("ConnectionStrings", out var connStrings) &&
                                    connStrings.TryGetProperty("DefaultConnection", out var defaultConn))
                                {
                                    connectionString = defaultConn.GetString() ?? "";
                                }
                            }
                        }
                        catch (System.Exception parseEx)
                        {
                            System.Console.WriteLine($"WARNING [AppDbContextFactory]: Failed to parse appsettings.Development.json: {parseEx.Message}");
                        }
                    }
                }

                if (string.IsNullOrEmpty(connectionString))
                {
                    // Clean LocalDB fallback for development rather than hardcoded production IP
                    connectionString = "Server=(localdb)\\mssqllocaldb;Database=CenterDB;Trusted_Connection=True;MultipleActiveResultSets=true";
                }

                System.Console.WriteLine($"WARNING [AppDbContextFactory]: ConfigService failed ({ex.Message}). Fallback connection string applied for migrations: {connectionString}");
            }

            optionsBuilder.UseSqlServer(connectionString, sqlOptions =>
            {
                sqlOptions.CommandTimeout(5); // Set command timeout to 5 seconds for instant failover
            });

            // Pass nulls for dependencies. 
            // The Schema definition (Indexes, Tables) in OnModelCreating is consistent 
            // because it is OUTSIDE the 'if (_globalState != null)' checks.
            return new AppDbContext(optionsBuilder.Options, null!, null!);
        }
    }
}
