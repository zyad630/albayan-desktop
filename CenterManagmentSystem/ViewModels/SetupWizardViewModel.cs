using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using System.Windows;
using CenterManagmentSystem.Services;

namespace CenterManagmentSystem.ViewModels;

public partial class SetupWizardViewModel : ObservableObject
{
    private readonly AppDbContext _context;
    private readonly IAuthService _authService; // Use AuthService to register user (hashes password)

    [ObservableProperty]
    private string _centerName = "مركز البيان للتدريب";

    [ObservableProperty]
    private string _adminUsername = "admin";

    [ObservableProperty]
    private string _adminPassword = "";

    [ObservableProperty]
    private bool _isBusy;

    public SetupWizardViewModel(AppDbContext context, IAuthService authService)
    {
        _context = context;
        _authService = authService;
    }

    [RelayCommand]
    private async Task FinishSetup()
    {
        if (string.IsNullOrWhiteSpace(CenterName) || string.IsNullOrWhiteSpace(AdminUsername) || string.IsNullOrWhiteSpace(AdminPassword))
        {
            MessageBox.Show("يرجى إدخال جميع البيانات المطلوبة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        IsBusy = true;

        try
        {
            // 1. Create Main Branch
            var branch = new Branch { Name = CenterName, Code = "MAIN" };
            _context.Branches.Add(branch);
            await _context.SaveChangesAsync();

            // 2. Create Admin User
            // Hardening: Check if admin user already exists to avoid crash
            var existingAdmin = await _context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Username == AdminUsername);
            if (existingAdmin == null)
            {
                var user = new User
                {
                    Username = AdminUsername,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(AdminPassword),
                    Role = UserRole.Admin,
                    BranchId = branch.Id,
                    // Grant all permissions to the first admin
                    CanManageStudents = true,
                    CanManageCourses = true,
                    CanManageEnrollments = true,
                    CanManagePayments = true,
                    CanViewReports = true,
                    CanManageSettings = true,
                    CanManageUsers = true,
                    CanViewActivityLog = true
                };
                
                _context.Users.Add(user);
                await _context.SaveChangesAsync();
            }
            else
            {
                // Update existing user's branch and password to what the user just set in the wizard
                existingAdmin.BranchId = branch.Id;
                existingAdmin.PasswordHash = BCrypt.Net.BCrypt.HashPassword(AdminPassword);
                existingAdmin.Role = UserRole.Admin;
                existingAdmin.IsDeleted = false;
                _context.Users.Update(existingAdmin);
                await _context.SaveChangesAsync();
            }

            // 3. Create Default Printing Config
            var printConfig = new PrintingConfig
            {
                HeaderText = CenterName, // Was "CenterName"
                BranchId = branch.Id,
                // UseTemplate = true, // Missing in model, assumed default or not needed
                Template = "Standard" // Was "TemplateName"
            };
            _context.PrintingConfigs.Add(printConfig);
            await _context.SaveChangesAsync();

            MessageBox.Show("تم إعداد النظام بنجاح! سيتم إعادة التشغيل.", "مبروك", MessageBoxButton.OK, MessageBoxImage.Information);

            // Restart Application
            System.Diagnostics.Process.Start(System.Environment.ProcessPath!);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"حدث خطأ أثناء الإعداد: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        
        IsBusy = false;
    }
}
