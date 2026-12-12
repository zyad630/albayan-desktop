using CenterManagmentSystem.Data;
using CenterManagmentSystem.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CenterManagmentSystem;

public class BackupTool
{
    public static async Task RunBackupAsync()
    {
        var services = Bootstrapper.ConfigureServices();
        var maintenance = services.GetRequiredService<IMaintenanceService>();
        var config = services.GetRequiredService<IConfigService>();

        Console.WriteLine("Starting Backup...");
        var result = await maintenance.PerformSilentBackupAsync("C:\\Users\\zyad\\Desktop\\desktop app\\CenterManagmentSystem\\Manual_Backup.bak");
        Console.WriteLine($"Result: {result.Success}, Message: {result.Message}");
    }
}
