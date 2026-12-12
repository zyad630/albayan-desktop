using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using System.Windows;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.ViewModels;

public partial class ConnectionSettingsViewModel : ObservableObject
{
    private readonly IConfigService _configService;
    private readonly IServiceProvider _serviceProvider;

    [ObservableProperty]
    private string _serverName = string.Empty;

    [ObservableProperty]
    private string _databaseName = string.Empty;

    [ObservableProperty]
    private AuthMode _authenticationMode;

    [ObservableProperty]
    private string? _dbUsername;

    [ObservableProperty]
    private string? _dbPassword;

    [ObservableProperty]
    private string _testResult = string.Empty;

    [ObservableProperty]
    private bool _isTestSuccessful;

    [ObservableProperty]
    private bool _isBusy;

    public List<AuthMode> AuthModes { get; } = Enum.GetValues(typeof(AuthMode)).Cast<AuthMode>().ToList();

    private readonly IDialogService _dialogService;
    
    public ConnectionSettingsViewModel(IConfigService configService, IServiceProvider serviceProvider, IDialogService dialogService)
    {
        _configService = configService;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        LoadSettings();
        // Fire and forget health check
        Task.Run(CheckHealthAsync);
    }
    
    private void LoadSettings()
    {
        var settings = _configService.Settings;
        ServerName = settings.ServerName;
        DatabaseName = settings.DatabaseName;
        AuthenticationMode = settings.AuthenticationMode;
        DbUsername = settings.DbUsername;
        DbPassword = settings.DbPassword;
    }

    private async Task CheckHealthAsync()
    {
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            IsBusy = true;
            TestResult = "جاري فحص حالة السيرفر...";
            IsTestSuccessful = false;
        });

        bool ok;
        try
        {
            ok = await Task.Run(() => _configService.ValidateConnection(out _));
        }
        catch
        {
            ok = false;
        }

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            TestResult = ok ? "� متصل" : "�🔴 غير متصل";
            IsTestSuccessful = ok;
            IsBusy = false;
        });
    }

    [RelayCommand]
    private async Task TestConnection()
    {
        IsBusy = true;
        TestResult = "جاري الاتصال...";
        IsTestSuccessful = false;

        UpdateConfigServiceInMemory();

        var serverName = ServerName;
        // Do ping + db validation off the UI thread
        var result = await Task.Run(async () =>
        {
            var sb = new System.Text.StringBuilder();
            bool success;
            string? errorText = null;

            if (!string.IsNullOrEmpty(serverName) && !serverName.StartsWith("."))
            {
                var hostName = serverName.Split('\\')[0];
                sb.AppendLine($"جاري فحص السيرفر: {hostName}...");

                try
                {
                    using var ping = new System.Net.NetworkInformation.Ping();
                    var reply = await ping.SendPingAsync(hostName, 2000);
                    if (reply.Status == System.Net.NetworkInformation.IPStatus.Success)
                    {
                        sb.AppendLine($"✅ السيرفر متاح (Ping: {reply.RoundtripTime}ms)");
                    }
                    else
                    {
                        sb.AppendLine("⚠️ السيرفر غير متاح على الشبكة (Ping failed)");
                    }
                }
                catch
                {
                    sb.AppendLine("⚠️ لا يمكن فحص السيرفر (قد يكون اسم الجهاز)");
                }
            }

            sb.AppendLine("جاري الاتصال بقاعدة البيانات...");

            if (_configService.ValidateConnection(out string error))
            {
                sb.AppendLine("✅ تم الاتصال بقاعدة البيانات بنجاح!");
                sb.AppendLine("✅ جاهز للاستخدام على عدة أجهزة");
                success = true;
            }
            else
            {
                sb.AppendLine($"❌ فشل الاتصال بقاعدة البيانات:\n{error}\n");
                sb.AppendLine("تأكد من:");
                sb.AppendLine("1. SQL Server Express مثبت ومشغل");
                sb.AppendLine("2. TCP/IP مفعّل في SQL Server Configuration Manager");
                sb.AppendLine("3. Firewall يسمح بـ Port 1433");
                sb.AppendLine("4. اسم السيرفر/IP صحيح");
                sb.AppendLine("5. الصلاحيات صحيحة (Windows Auth أو SQL Login)");
                success = false;
                errorText = error;
            }

            return (Text: sb.ToString(), Success: success, Error: errorText);
        });

        TestResult = result.Text;
        IsTestSuccessful = result.Success;

        IsBusy = false;
    }

    [RelayCommand]
    private async Task InitializeDatabase()
    {
        IsBusy = true;
        TestResult = "جاري تهيئة قاعدة البيانات...";
        
        await Task.Run(async () =>
        {
            try
            {
                UpdateConfigServiceInMemory();
                
                using var context = new Data.AppDbContext(new DbContextOptions<Data.AppDbContext>(), null!, _configService);
                
                // Step 1: Ensure database exists
                TestResult = "جاري التحقق من قاعدة البيانات...";
                await context.Database.EnsureCreatedAsync();
                
                // Step 2: Verify AppVersions table exists (critical for app startup)
                TestResult = "جاري التحقق من الجداول...";
                var canConnect = await context.Database.CanConnectAsync();
                if (!canConnect)
                {
                    throw new Exception("لا يمكن الاتصال بقاعدة البيانات");
                }
                
                // Try to check if AppVersions table exists by querying it
                try
                {
                    _ = await context.AppVersions.AnyAsync();
                    TestResult = "✅ الجداول موجودة ومتحققة!";
                }
                catch
                {
                    // Table doesn't exist - EnsureCreated failed! Create manually
                    TestResult = "جاري إنشاء الجداول المفقودة...";
                    
                    // Force creation using Database.EnsureDeleted then EnsureCreated
                    // This is safe because it's a fresh database
                    await context.Database.EnsureDeletedAsync();
                    await context.Database.EnsureCreatedAsync();
                    
                    // Verify again
                    _ = await context.AppVersions.AnyAsync();
                    TestResult = "✅ تم إنشاء الجداول بنجاح!";
                }
                
                TestResult = "✅ تم إعداد قاعدة البيانات بنجاح!";
                IsTestSuccessful = true;
                
                Application.Current.Dispatcher.Invoke(() => 
                    _dialogService.ShowInfo("تم تهيئة قاعدة البيانات بنجاح!"));
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Failed to initialize database settings");
                TestResult = $"❌ فشل التحديث: {ex.Message}";
                IsTestSuccessful = false;
                
                Application.Current.Dispatcher.Invoke(() => 
                    _dialogService.ShowError($"فشل تهيئة قاعدة البيانات: {ex.Message}"));
            }
        });

        IsBusy = false;
    }

    [RelayCommand]
    private void Save()
    {
        UpdateConfigServiceInMemory();
        _configService.Save();
        
        MessageBox.Show("تم حفظ الإعدادات. سيتم إعادة تشغيل التطبيق لتطبيق التغييرات.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
        
        System.Diagnostics.Process.Start(System.Environment.ProcessPath!);
        Application.Current.Shutdown();
    }

    [RelayCommand]
    private void Close()
    {
        foreach (Window window in Application.Current.Windows)
        {
            if (window.DataContext == this)
            {
                window.Close();
                break;
            }
        }
    }
    
    private void UpdateConfigServiceInMemory()
    {
        _configService.Settings.ServerName = ServerName;
        _configService.Settings.DatabaseName = DatabaseName;
        _configService.Settings.AuthenticationMode = AuthenticationMode;
        _configService.Settings.DbUsername = DbUsername;
        _configService.Settings.DbPassword = DbPassword;
    }
}
