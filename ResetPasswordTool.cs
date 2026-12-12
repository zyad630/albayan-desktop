using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace CenterManagmentSystem;

public class ResetPasswordTool
{
    public static async Task ResetMain()
    {
        var services = Bootstrapper.ConfigureServices();
        var context = services.GetRequiredService<AppDbContext>();

        var admin = await context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Username == "admin");
        if (admin != null)
        {
            admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword("admin");
            await context.SaveChangesAsync();
            Console.WriteLine("SUCCESS: Admin password has been reset to 'admin'");
        }
        else
        {
            Console.WriteLine("ERROR: Admin user not found in database.");
        }
    }
}
