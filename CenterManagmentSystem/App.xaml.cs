using System.Windows;
using System.Windows.Controls;
using System.IO;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Markup;
using CenterManagmentSystem.Models;
using Serilog;

namespace CenterManagmentSystem;

public partial class App : Application
{
    public new static App Current => (App)Application.Current;
    public IServiceProvider Services { get; }

    public const string AppVersion = "1.3.1";

    private bool _allowAdminPasswordReset;

    public App()
    {
        // Serilog Setup
        Serilog.Log.Logger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.File("logs/app-.log", rollingInterval: Serilog.RollingInterval.Day)
            .CreateLogger();

        // Global Exception Handling
        this.DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

        Services = ConfigureServices();
        
        // Fix: Assign ServiceProvider to GlobalState for MVVM dependency checks
        var globalState = Services.GetService<IGlobalState>();
        if (globalState != null) globalState.ServiceProvider = Services;
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Serilog.Log.Error(e.Exception, "Unhandled UI Exception");
        
        string message = e.Exception.Message;
        
        // Specially handle XAML parsing errors to provide more context
        if (e.Exception is XamlParseException xamlEx)
        {
            message = $"خطأ في تصميم الواجهة (XAML):\n{xamlEx.Message}\nالسطر: {xamlEx.LineNumber}\nالموقع: {xamlEx.LinePosition}";
        }
        else if (e.Exception.InnerException != null)
        {
            message += $"\n\nالتفاصيل: {e.Exception.InnerException.Message}";
        }

        MessageBox.Show(message, "خطأ في البرنامج (UI)", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception;
        MessageBox.Show($"خطأ نظام حرج: {ex?.Message}", "خطأ فادح", MessageBoxButton.OK, MessageBoxImage.Stop);
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        MessageBox.Show($"خطأ في عملية خلفية: {e.Exception.Message}", "خطأ خلفي", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.SetObserved();
    }

    private static IServiceProvider ConfigureServices()
    {
        return Bootstrapper.ConfigureServices();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _allowAdminPasswordReset = e.Args.Contains("--reset-admin");

        // Optional: Force software rendering only when explicitly requested.
        // Always forcing it can severely degrade performance (CPU-heavy rendering) on most machines.
        if (e.Args.Contains("--software-render"))
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        }

        // Check for backup argument
        if (e.Args.Contains("--backup"))
        {
            _ = RunBackupTaskAsync();
            return;
        }

        // Check for maintenance argument
        if (e.Args.Contains("--maintenance"))
        {
            _ = RunMaintenanceTaskAsync(e.Args);
            return;
        }

        // Check for cleanup argument
        if (e.Args.Contains("--cleanup"))
        {
            _ = RunCleanupAsync();
            return;
        }

        // Prevent premature closure during transitions
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _ = InitializeAppAsync();
        // ShowLogin() is called inside InitializeApp to ensure DB is ready first.
    }

    private async Task InitializeAppAsync()
    {
        try
        {
            var folder = Environment.SpecialFolder.LocalApplicationData;
            var path = Environment.GetFolderPath(folder);
            System.IO.Directory.CreateDirectory(path);

            // ALWAYS initialize local SQLite first (needed for offline mode)
            Data.LocalDbContext.EnsureCreated();

            var globalState = Services.GetRequiredService<IGlobalState>();
            bool serverAvailable = false;

            // Try connecting to SQL Server
            try
            {
                var configService = Services.GetRequiredService<IConfigService>();
                serverAvailable = await configService.ValidateConnectionAsync(timeoutSeconds: 4);
            }
            catch
            {
                serverAvailable = false;
            }

            globalState.IsConnected = serverAvailable;

            if (serverAvailable)
            {
                // === ONLINE STARTUP PATH ===
                using var context = Services.GetRequiredService<Func<AppDbContext>>()();

                try
                {
                    await EnsureUserColumnsAsync(context);
                    await BaselineDatabaseIfNeededAsync(context);
                    await context.Database.MigrateAsync();
                    Serilog.Log.Information("Database: Migrations applied successfully.");
                }
                catch (Exception migrationEx)
                {
                    Serilog.Log.Error(migrationEx, "Database: Migrations failed. Falling back to offline mode.");
                    globalState.IsConnected = false;
                    serverAvailable = false;
                }

                if (serverAvailable)
                {
                    try { await RemoveLegacyStudentCourseIdAsync(context); }
                    catch (Exception ex) { Serilog.Log.Error(ex, "Schema rescue failed for legacy Students.CourseId"); }

                    try { await ClearEncryptedNationalIdsAsync(context); }
                    catch (Exception ex) { Serilog.Log.Error(ex, "Failed to clear encrypted National IDs"); }

                    // DEEP DIAGNOSTIC - Financial Data Check
                    try
                    {
                        string[] checkDbs = { "CenterDB", "CenterDB_v2" };
                        var diagConfigService = Services.GetRequiredService<IConfigService>();
                        foreach (var dbName in checkDbs)
                        {
                            try {
                                var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(diagConfigService.GetConnectionString()) { InitialCatalog = dbName };
                                var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
                                optionsBuilder.UseSqlServer(builder.ConnectionString);
                                using var dbContext = new AppDbContext(optionsBuilder.Options, null!, diagConfigService);
                                
                                var sCount = await dbContext.Students.IgnoreQueryFilters().CountAsync();
                                var pCount = await dbContext.Set<Models.Payment>().IgnoreQueryFilters().CountAsync();
                                var eCount = await dbContext.Set<Models.Expense>().IgnoreQueryFilters().CountAsync();
                                Serilog.Log.Information("FINANCIAL CHECK {Db}: Students={S}, Payments={P}, Expenses={E}", dbName, sCount, pCount, eCount);
                            } catch (Exception ex) { Serilog.Log.Warning("Could not check financial data for {Db}: {Msg}", dbName, ex.Message); }
                        }
                    }
                    catch (Exception dex) { Serilog.Log.Error(dex, "Failed to run deep financial diagnostic"); }

                    var lastDbVersionItem = await context.AppVersions.OrderByDescending(v => v.Id).FirstOrDefaultAsync();
                    if (lastDbVersionItem != null && !string.IsNullOrWhiteSpace(lastDbVersionItem.Version))
                    {
                        var lastDbVersion = lastDbVersionItem.Version;
                        bool isNewer = false;

                        // Use semantic version comparison (handles 1.3.10 > 1.3.2 correctly)
                        if (Version.TryParse(lastDbVersion, out var dbVer) && Version.TryParse(AppVersion, out var appVer))
                        {
                            isNewer = dbVer > appVer;
                        }
                        else
                        {
                            // Fallback to string comparison if version format is non-standard
                            isNewer = string.Compare(lastDbVersion, AppVersion, StringComparison.Ordinal) > 0;
                        }

                        if (isNewer)
                        {
                            var configService2 = Services.GetRequiredService<IConfigService>();
                            var lastSkipped = configService2.Settings.LastSkippedVersion;

                            if (lastSkipped == lastDbVersion)
                            {
                                // Forced update (user skipped once before)
                                var res = MessageBox.Show(
                                    $"يجب تحديث البرنامج للإصدار الجديد ({lastDbVersion}) للمتابعة.\n\nهل تريد تحديث البرنامج الآن؟\n(ملاحظة: إغلاق هذه الرسالة أو اختيار 'لا' سيغلق البرنامج)",
                                    "تحديث إجباري مطلوب",
                                    MessageBoxButton.YesNo,
                                    MessageBoxImage.Warning,
                                    MessageBoxResult.Yes,
                                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                                if (res == MessageBoxResult.Yes)
                                {
                                    RunUpdaterAndExit(lastDbVersionItem.UpdateUrl);
                                    return;
                                }
                                else
                                {
                                    Shutdown();
                                    return;
                                }
                            }
                            else
                            {
                                // First time seeing this version - give choice
                                var res = MessageBox.Show(
                                    $"يتوفر تحديث جديد للبرنامج ({lastDbVersion}).\nهل تريد تحديث البرنامج الآن؟\n\n- نعم: سيتم إغلاق البرنامج وتحديثه فوراً.\n- لا: سيتم تأجيل التحديث وتشغيل البرنامج الحالي (سيطلب منك التحديث إجبارياً في المرة القادمة).",
                                    "يتوفر تحديث جديد",
                                    MessageBoxButton.YesNo,
                                    MessageBoxImage.Question,
                                    MessageBoxResult.Yes,
                                    MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);

                                if (res == MessageBoxResult.Yes)
                                {
                                    RunUpdaterAndExit(lastDbVersionItem.UpdateUrl);
                                    return;
                                }
                                else
                                {
                                    configService2.Settings.LastSkippedVersion = lastDbVersion;
                                    configService2.Save();
                                }
                            }
                        }
                        else
                        {
                            // App version >= DB version: clear any stale skipped version
                            var configService2 = Services.GetRequiredService<IConfigService>();
                            if (!string.IsNullOrEmpty(configService2.Settings.LastSkippedVersion))
                            {
                                configService2.Settings.LastSkippedVersion = null;
                                configService2.Save();
                            }
                        }
                    }
                }
            }
            else
            {
                Serilog.Log.Warning("App: SQL Server unreachable. Starting in OFFLINE mode.");

                // Initialize the full AppDbContext schema in SQLite so services can operate offline
                try
                {
                    using var offlineCtx = Data.AppDbContext.CreateSqliteContext();
                    await offlineCtx.Database.EnsureCreatedAsync();
                    
                    var connection = offlineCtx.Database.GetDbConnection() as Microsoft.Data.Sqlite.SqliteConnection;
                    if (connection != null)
                    {
                        if (connection.State != System.Data.ConnectionState.Open)
                            await connection.OpenAsync();
                        Data.LocalDbContext.ApplyPragmaSettings(connection);
                    }
                    Serilog.Log.Information("App: Offline SQLite schema initialized successfully.");
                }
                catch (Exception sqliteEx)
                {
                    Serilog.Log.Error(sqliteEx, "App: Failed to initialize offline SQLite schema.");
                }
            }

            // === INFRASTRUCTURE SERVICES (always start) ===
            try
            {
                var monitor = Services.GetRequiredService<IConnectionMonitorService>();
                monitor.StartMonitoring();

                if (serverAvailable)
                {
                    var autoBackup = Services.GetService<IAutoBackupService>();
                    if (autoBackup != null) _ = autoBackup.StartAsync();

                    var whatsApp = Services.GetService<IWhatsAppService>();
                    whatsApp?.StartAutoMonitor();

                    var dailyReport = Services.GetService<IDailyReportSchedulerService>();
                    if (dailyReport != null) _ = dailyReport.StartAsync();

                    var autoUpdate = Services.GetService<IAutoUpdateService>();
                    if (autoUpdate != null) _ = autoUpdate.StartMonitoringAsync();
                }

                // Refresh local cache in the background (for offline reading)
                var syncEngine = Services.GetService<ISyncEngineService>();
                if (syncEngine != null)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var pending = await syncEngine.GetPendingCountAsync();
                            var failed = await syncEngine.GetFailedCountAsync();
                            globalState.PendingSyncCount = pending;
                            globalState.FailedSyncCount = failed;

                            // RECOVERY FIX: Sync FIRST, then refresh cache.
                            // This ensures offline changes reach the server before we pull the latest state back to SQLite.
                            if (pending > 0 && serverAvailable)
                            {
                                Serilog.Log.Information("App: Found {Count} pending sync items, processing before cache refresh...", pending);
                                await syncEngine.ProcessSyncQueueAsync();
                                
                                // Re-check pending after sync attempt
                                pending = await syncEngine.GetPendingCountAsync();
                                failed = await syncEngine.GetFailedCountAsync();
                                globalState.PendingSyncCount = pending;
                                globalState.FailedSyncCount = failed;
                            }

                            if (serverAvailable && pending == 0)
                            {
                                Serilog.Log.Information("App: Sync queue clear, refreshing local cache...");
                                await syncEngine.RefreshLocalCacheAsync();
                            }
                            else if (serverAvailable && pending > 0)
                            {
                                Serilog.Log.Warning("App: Skipping cache refresh because {Count} items failed to sync.", pending);
                            }
                        }
                        catch (Exception ex)
                        {
                            Serilog.Log.Error(ex, "App: Failed to initialize sync engine");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "App: Failed to initialize infrastructure services.");
            }

            /* Bypassed: Activation check skipped
            if (!await EnsureLicenseActivatedAsync())
            {
                Shutdown();
                return;
            }
            */

            // === SHOW LOGIN (works for both online and offline) ===
            if (serverAvailable)
            {
                using var context = Services.GetRequiredService<Func<AppDbContext>>()();
                if (!await context.Branches.IgnoreQueryFilters().AnyAsync())
                {
                    ShowSetupWizard();
                }
                else
                {
                    await EnsureInitialDataAsync(context);

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await Services.GetRequiredService<IStudentService>().RepairNormalizationAsync();
                            await Services.GetRequiredService<IPaymentService>().BackfillMissingDownPaymentPaymentsAsync(take: 100);
                        }
                        catch
                        {
                        }
                    });

                    ShowLogin();
                }
            }
            else
            {
                // OFFLINE: Go directly to login - will use cached credentials
                ShowLogin();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Fatal(ex, "App: Startup failed critically.");
            ShowConnectionSettings($"فشل الاتصال بقاعدة البيانات:\n{ex.Message}");
        }
    }

    private async Task RunCleanupAsync()
    {
        try
        {
            Serilog.Log.Warning("Command-line cleanup triggered...");
            using var context = Services.GetRequiredService<Func<AppDbContext>>()();
            await context.Database.MigrateAsync();

            var seeder = Services.GetRequiredService<ISeederService>();
            await seeder.WipeFakeStudentsAsync();

            Serilog.Log.Warning("Database cleanup (wipe) completed successfully.");
            Shutdown();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to run command-line cleanup");
            Shutdown();
        }
    }

    private async Task RunBackupTaskAsync()
    {
        try
        {
            Serilog.Log.Warning("Command-line backup triggered...");
            var maintenance = Services.GetRequiredService<IMaintenanceService>();
            var config = Services.GetRequiredService<IConfigService>();
            string backupPath = config.Settings.DefaultBackupPath ?? @"C:\Users\zyad\Desktop\CenterDB_Final.bak";
            
            var result = await maintenance.PerformSilentAutoBackupAsync(backupPath);
            Serilog.Log.Information("Backup Result: {Success}, Message: {Message}", result.Success, result.Message);
            
            Shutdown();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to run command-line backup");
            Shutdown();
        }
    }

    private Task<bool> EnsureLicenseActivatedAsync()
    {
        // BYPASS: Activation requirement removed as per user request
        return Task.FromResult(true);
    }

    private void ShowSetupWizard()
    {
        try
        {
            var vm = Services.GetRequiredService<SetupWizardViewModel>();
            var window = Services.GetRequiredService<Views.SetupWizardView>();
            window.DataContext = vm;

            window.Closed += (s, e) =>
            {
                if (Application.Current.Windows.Count == 0) Shutdown();
            };

            this.MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطأ في معالج الإعداد: {ex.Message}");
            Shutdown();
        }
    }

    private void ShowConnectionSettings(string error = "")
    {
        try
        {
            MessageBox.Show(error, "خطأ في الاتصال", MessageBoxButton.OK, MessageBoxImage.Error);

            var vm = Services.GetRequiredService<ConnectionSettingsViewModel>();
            var window = Services.GetRequiredService<Views.ConnectionSettingsView>();
            window.DataContext = vm;

            window.Closed += (s, e) =>
            {
                if (Application.Current.Windows.Count == 0) Shutdown();
            };

            this.MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطأ حرج: {ex.Message}");
            Shutdown();
        }
    }

    private void ShowLogin()
    {
        try
        {
            var loginViewModel = Services.GetRequiredService<LoginViewModel>();
            var loginView = new Views.LoginView();
            loginView.DataContext = loginViewModel;

            var loginWindow = new Window
            {
                Title = "تسجيل الدخول - مركز البيان للتدريب",
                Content = loginView,
                Width = 450,
                Height = 650,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.SingleBorderWindow,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(32, 32, 32))
            };

            loginWindow.Closed += (s, e) =>
            {
                if (Application.Current.Windows.Count == 0) Shutdown();
            };

            WeakReferenceMessenger.Default.Unregister<Generic.LoginSuccessMessage>(this);
            WeakReferenceMessenger.Default.Register<Generic.LoginSuccessMessage>(this, (r, m) =>
            {
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        ShowMain();
                        loginWindow.Close();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"خطأ في الانتقال للرئيسية: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                });
            });

            this.MainWindow = loginWindow;
            loginWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطأ في واجهة الدخول: {ex.Message}\n\nالتفاصيل: {ex.StackTrace}", "خطأ حرج", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void ShowMain()
    {
        try
        {
            var mainWindow = Services.GetRequiredService<MainWindow>();
            var mainViewModel = Services.GetRequiredService<MainViewModel>();
            mainWindow.DataContext = mainViewModel;

            mainWindow.Closed += (s, e) =>
            {
                if (Application.Current.Windows.Count == 0) Shutdown();
            };

            WeakReferenceMessenger.Default.Unregister<Generic.LogoutMessage>(this);
            WeakReferenceMessenger.Default.Register<Generic.LogoutMessage>(this, (r, m) =>
            {
                Dispatcher.Invoke(() =>
                {
                    try
                    {
                        var globalState = Services.GetRequiredService<IGlobalState>();
                        globalState.CurrentUser = null;

                        ShowLogin();

                        var monitor = Services.GetRequiredService<IConnectionMonitorService>();
                        monitor.StartMonitoring();

                        mainWindow.Close();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"خطأ في تسجيل الخروج: {ex.Message}");
                        ShowLogin();
                    }
                });
            });

            this.MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطأ في الواجهة الرئيسية: {ex.Message}");
        }
    }

    private async Task EnsureInitialDataAsync(AppDbContext context)
    {
        try
        {
            var seeder = Services.GetRequiredService<ISeederService>();
            await seeder.SeedAsync();

            var mainBranch = await context.Branches.IgnoreQueryFilters().FirstOrDefaultAsync();
            if (mainBranch == null) return; 

            var admin = await context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Username == "admin");
            if (admin == null)
            {
                admin = new User
                {
                    Username = "admin",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("admin"),
                    Role = UserRole.Admin,
                    BranchId = mainBranch.Id,
                    CanManageStudents = true,
                    CanManageCourses = true,
                    CanManageEnrollments = true,
                    CanManagePayments = true,
                    CanViewReports = true,
                    CanManageSettings = true,
                    CanManageUsers = true,
                    CanViewActivityLog = true,
                    CanViewFinancialReports = true,
                    CanManageMessageTemplates = true
                };
                context.Users.Add(admin);
                Serilog.Log.Information("Setup: Created baseline admin user.");
            }
            else if (_allowAdminPasswordReset)
            {
                admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword("admin");
                admin.FailedLoginAttempts = 0;
                admin.LockoutEnd = null;
                admin.IsDeleted = false; // Just in case
                Serilog.Log.Warning("Rescue: Manual admin password reset and lockout clearance triggered.");
            }

            var zyad = await context.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Username == "zyad");
            if (zyad == null)
            {
                zyad = new User
                {
                    Username = "zyad",
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword("1324"),
                    Role = UserRole.Admin,
                    BranchId = mainBranch.Id,
                    CanManageStudents = true,
                    CanManageCourses = true,
                    CanManageEnrollments = true,
                    CanManagePayments = true,
                    CanViewReports = true,
                    CanManageSettings = true,
                    CanManageUsers = true,
                    CanViewActivityLog = true,
                    CanViewFinancialReports = true,
                    CanManageMessageTemplates = true
                };
                context.Users.Add(zyad);
                Serilog.Log.Information("Setup: Created baseline zyad user.");
            }
            else if (_allowAdminPasswordReset)
            {
                zyad.PasswordHash = BCrypt.Net.BCrypt.HashPassword("1324");
                zyad.FailedLoginAttempts = 0;
                zyad.LockoutEnd = null;
                zyad.IsDeleted = false;
            }
            
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "App: Initial data seeding failed.");
        }
    }

    private static async Task ClearEncryptedNationalIdsAsync(AppDbContext context)
    {
        // Encrypted NationalIds are Base64-encoded AES cipher text.
        // They are identified by:
        //   1. Length > 20 characters (plain Egyptian IDs are exactly 14 digits)
        //   2. Ending with '==' (Base64 padding - very rare in plain text)
        //   3. Containing no spaces, dashes, or Arabic characters
        //
        // Strategy: Detect Base64 by checking for '==' at end AND length > 20.
        // Plain Egyptian National IDs are always 14 numeric digits.
        // Any NationalId with length > 20 is almost certainly encrypted or garbage.
        var sql = @"
            UPDATE [Students]
            SET [NationalId] = ''
            WHERE 
                [NationalId] IS NOT NULL
                AND LEN([NationalId]) > 18
                AND (
                    [NationalId] LIKE '%=='
                    OR [NationalId] LIKE '%='
                    OR PATINDEX('%[^0-9]%', SUBSTRING([NationalId], 1, 14)) > 0 AND LEN([NationalId]) > 16
                )
                AND PATINDEX('%[ ]%', [NationalId]) = 0";

        var affected = await context.Database.ExecuteSqlRawAsync(sql);
        if (affected > 0)
        {
            Serilog.Log.Warning("NationalId Cleanup: Cleared {Count} encrypted/invalid National IDs. Users must re-enter them.", affected);
        }
        else
        {
            Serilog.Log.Information("NationalId Cleanup: No encrypted National IDs found - database is clean.");
        }
    }

    private static async Task RemoveLegacyStudentCourseIdAsync(AppDbContext context)
    {
        // Legacy cleanup: some client DBs still have Students.CourseId + FK to Courses.
        // Current model uses Enrollment.CourseId only.
        var sql = @"
            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Students')
            BEGIN
                IF EXISTS (SELECT * FROM sys.columns WHERE Name = 'CourseId' AND Object_ID = Object_ID('Students'))
                BEGIN
                    -- Drop any FK constraints on Students.CourseId
                    DECLARE @fkName NVARCHAR(128);
                    DECLARE fk_cursor CURSOR FOR
                        SELECT fk.name
                        FROM sys.foreign_keys fk
                        INNER JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
                        INNER JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
                        WHERE fk.parent_object_id = OBJECT_ID('Students') AND pc.name = 'CourseId';

                    OPEN fk_cursor;
                    FETCH NEXT FROM fk_cursor INTO @fkName;
                    WHILE @@FETCH_STATUS = 0
                    BEGIN
                        EXEC('ALTER TABLE [Students] DROP CONSTRAINT [' + @fkName + ']');
                        FETCH NEXT FROM fk_cursor INTO @fkName;
                    END
                    CLOSE fk_cursor;
                    DEALLOCATE fk_cursor;

                    -- Drop default constraint if exists
                    DECLARE @dfName NVARCHAR(128);
                    SELECT @dfName = dc.name
                    FROM sys.default_constraints dc
                    INNER JOIN sys.columns c ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
                    WHERE dc.parent_object_id = OBJECT_ID('Students') AND c.name = 'CourseId';

                    IF @dfName IS NOT NULL
                        EXEC('ALTER TABLE [Students] DROP CONSTRAINT [' + @dfName + ']');

                    -- Drop any indexes that include CourseId
                    DECLARE @idxName NVARCHAR(128);
                    DECLARE idx_cursor CURSOR FOR
                        SELECT DISTINCT i.name
                        FROM sys.indexes i
                        INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                        INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
                        WHERE i.object_id = OBJECT_ID('Students') AND i.is_primary_key = 0 AND i.is_unique_constraint = 0 AND c.name = 'CourseId';

                    OPEN idx_cursor;
                    FETCH NEXT FROM idx_cursor INTO @idxName;
                    WHILE @@FETCH_STATUS = 0
                    BEGIN
                        EXEC('DROP INDEX [' + @idxName + '] ON [Students]');
                        FETCH NEXT FROM idx_cursor INTO @idxName;
                    END
                    CLOSE idx_cursor;
                    DEALLOCATE idx_cursor;

                    ALTER TABLE [Students] DROP COLUMN [CourseId];
                END
            END";

        await context.Database.ExecuteSqlRawAsync(sql);
    }

    private static async Task BaselineDatabaseIfNeededAsync(AppDbContext context)
    {
        var conn = context.Database.GetDbConnection();
        bool opened = false;
        if (conn.State != System.Data.ConnectionState.Open)
        {
            await conn.OpenAsync();
            opened = true;
        }
        try
        {
            using var cmd = conn.CreateCommand();
            // Check if Students table exists
            cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = 'Students'";
            var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            if (count > 0)
            {
                // Students table exists! This means the database is already created.
                // Now check if __EFMigrationsHistory table exists and has entries.
                cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = '__EFMigrationsHistory'";
                var historyTableExists = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                
                if (!historyTableExists)
                {
                    Serilog.Log.Information("Database: Students table exists but __EFMigrationsHistory is missing. Baselining migrations history...");
                    cmd.CommandText = @"
                        CREATE TABLE [__EFMigrationsHistory] (
                            [MigrationId] nvarchar(150) NOT NULL,
                            [ProductVersion] nvarchar(32) NOT NULL,
                            CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
                        );";
                    await cmd.ExecuteNonQueryAsync();
                }

                // Now, check which migrations are recorded.
                cmd.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory";
                var appliedMigrations = new HashSet<string>();
                using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        appliedMigrations.Add(reader.GetString(0));
                    }
                }

                var migrationsAssembly = context.GetService<IMigrationsAssembly>();
                var allMigrations = migrationsAssembly.Migrations.Keys.ToList();

                foreach (var migrationId in allMigrations)
                {
                    if (appliedMigrations.Contains(migrationId)) continue;

                    bool shouldMarkApplied = false;

                    if (migrationId.Contains("AddCourseIdSchema") || 
                        migrationId.Contains("RefactorStudentCourseId") || 
                        migrationId.Contains("AddAppVersion") || 
                        migrationId.Contains("AddParentPhoneToStudent") || 
                        migrationId.Contains("AddIndexesAndSecureReceipts") || 
                        migrationId.Contains("AddMessageTemplates") || 
                        migrationId.Contains("AddUserPermissions"))
                    {
                        shouldMarkApplied = true;
                    }
                    else if (migrationId.Contains("AddLicensingTables"))
                    {
                        cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = 'ActivationCodes'";
                        shouldMarkApplied = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                    }
                    else if (migrationId.Contains("SystemHardening_Financials_And_Audit"))
                    {
                        cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = 'AuditLogs'";
                        shouldMarkApplied = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                    }
                    else if (migrationId.Contains("AddMultiSubjectGrades"))
                    {
                        cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = 'EnrollmentSubjectGrades'";
                        shouldMarkApplied = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                    }
                    else if (migrationId.Contains("AddOriginalPlannedAmount"))
                    {
                        cmd.CommandText = "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('Installments') AND name = 'OriginalPlannedAmount'";
                        shouldMarkApplied = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                    }
                    else if (migrationId.Contains("AddPenaltyAmount"))
                    {
                        cmd.CommandText = "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('Installments') AND name = 'PenaltyAmount'";
                        shouldMarkApplied = Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0;
                    }
                    else if (migrationId.Contains("ChangeGradesToDecimal"))
                    {
                        cmd.CommandText = "SELECT data_type FROM information_schema.columns WHERE table_name = 'EnrollmentSubjectGrades' AND column_name = 'GradeValue'";
                        var dataType = await cmd.ExecuteScalarAsync() as string;
                        shouldMarkApplied = dataType != null && dataType.Equals("decimal", StringComparison.OrdinalIgnoreCase);
                    }

                    if (shouldMarkApplied)
                    {
                        Serilog.Log.Information("Database: Marking migration {MigrationId} as applied (baselined).", migrationId);
                        cmd.CommandText = "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES (@migId, '8.0.0')";
                        cmd.Parameters.Clear();
                        var param = cmd.CreateParameter();
                        param.ParameterName = "@migId";
                        param.Value = migrationId;
                        cmd.Parameters.Add(param);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Database: Failed to baseline migrations history.");
        }
        finally
        {
            if (opened) await conn.CloseAsync();
        }
    }

    private static async Task EnsureUserColumnsAsync(AppDbContext context)
    {
        var sql = @"
            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Users')
            BEGIN
                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CanManageCash' AND Object_ID = Object_ID('Users'))
                BEGIN
                    ALTER TABLE [Users] ADD [CanManageCash] BIT NOT NULL DEFAULT 0;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CanViewFinancialReports' AND Object_ID = Object_ID('Users'))
                BEGIN
                    ALTER TABLE [Users] ADD [CanViewFinancialReports] BIT NOT NULL DEFAULT 0;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CanManageMessageTemplates' AND Object_ID = Object_ID('Users'))
                BEGIN
                    ALTER TABLE [Users] ADD [CanManageMessageTemplates] BIT NOT NULL DEFAULT 0;
                END

                -- Ensure it's enabled for everyone at least once (Safe to run multiple times if we want it enabled for all current users)
                EXEC('UPDATE [Users] SET [CanManageMessageTemplates] = 1');
            END

            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Students')
            BEGIN
                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CallCenter' AND Object_ID = Object_ID('Students'))
                BEGIN
                    ALTER TABLE [Students] ADD [CallCenter] NVARCHAR(255) NULL;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Details' AND Object_ID = Object_ID('Students'))
                BEGIN
                    ALTER TABLE [Students] ADD [Details] NVARCHAR(MAX) NULL;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Receptionist' AND Object_ID = Object_ID('Students'))
                BEGIN
                    ALTER TABLE [Students] ADD [Receptionist] NVARCHAR(255) NULL;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'Address' AND Object_ID = Object_ID('Students'))
                BEGIN
                    ALTER TABLE [Students] ADD [Address] NVARCHAR(MAX) NULL;
                END
            END

            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Enrollments')
            BEGIN
                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CourseId' AND Object_ID = Object_ID('Enrollments'))
                BEGIN
                    ALTER TABLE [Enrollments] ADD [CourseId] INT NOT NULL DEFAULT 0;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'StudentSerial' AND Object_ID = Object_ID('Enrollments'))
                BEGIN
                    ALTER TABLE [Enrollments] ADD [StudentSerial] INT NULL;
                END
            END

            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Expenses')
            BEGIN
                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'CourseId' AND Object_ID = Object_ID('Expenses'))
                BEGIN
                    ALTER TABLE [Expenses] ADD [CourseId] INT NULL;
                END
            END
            
            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Installments')
            BEGIN
                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'PenaltyAmount' AND Object_ID = Object_ID('Installments'))
                BEGIN
                    ALTER TABLE [Installments] ADD [PenaltyAmount] DECIMAL(18,2) NOT NULL DEFAULT 0;
                END

                IF NOT EXISTS (SELECT * FROM sys.columns WHERE Name = 'OriginalPlannedAmount' AND Object_ID = Object_ID('Installments'))
                BEGIN
                    ALTER TABLE [Installments] ADD [OriginalPlannedAmount] DECIMAL(18,2) NULL;
                END
            END

            IF NOT EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'StudentDocuments')
            BEGIN
                CREATE TABLE [StudentDocuments] (
                    [Id] INT PRIMARY KEY IDENTITY(1,1),
                    [StudentId] INT NOT NULL,
                    [DocumentType] NVARCHAR(100) NOT NULL,
                    [FileName] NVARCHAR(255) NOT NULL,
                    [RelativePath] NVARCHAR(500) NOT NULL,
                    [UploadDate] DATETIME NOT NULL DEFAULT GETDATE(),
                    [UploadedBy] NVARCHAR(100) NOT NULL,
                    [BranchId] INT NOT NULL DEFAULT 1,
                    [IsDeleted] BIT NOT NULL DEFAULT 0,
                    CONSTRAINT [FK_StudentDocuments_Students_StudentId] FOREIGN KEY ([StudentId]) REFERENCES [Students] ([Id]) ON DELETE CASCADE
                );
            END
            
            -- Optimization/Reconciliation
            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Expenses')
            BEGIN
                IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Expenses_Date' AND object_id = OBJECT_ID('Expenses'))
                BEGIN
                    CREATE INDEX IX_Expenses_Date ON Expenses (Date);
                END
                
                IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'IX_Expenses_Date_BranchId' AND object_id = OBJECT_ID('Expenses'))
                BEGIN
                    CREATE INDEX IX_Expenses_Date_BranchId ON Expenses (Date, BranchId);
                END
            END

            IF EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Payments') AND EXISTS (SELECT * FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'Installments')
            BEGIN
                UPDATE p
                SET p.EnrollmentId = i.EnrollmentId
                FROM Payments p
                INNER JOIN Installments i ON p.InstallmentId = i.Id
                WHERE (p.EnrollmentId = 0 OR p.EnrollmentId IS NULL) AND i.EnrollmentId IS NOT NULL AND i.EnrollmentId <> 0;
            END";
        await context.Database.ExecuteSqlRawAsync(sql);
    }
    
    private async Task RunMaintenanceTaskAsync(string[] args)
    {
        try
        {
            await FinancialCheckTool.CheckMain(args);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطأ في أداة الصيانة: {ex.Message}", "خطأ حرج", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Shutdown(0);
        }
    }

    private void RunUpdaterAndExit(string? updateSource)
    {
        try
        {
            // Validate: must be a file/network path, not an HTTP URL
            if (string.IsNullOrWhiteSpace(updateSource) ||
                updateSource.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                updateSource.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    "عذراً، مسار التحديث غير صالح.\n\n" +
                    "يجب أن يكون مسار مجلد مشترك على الشبكة (مثل: \\\\100.93.203.29\\AlBayanUpdate)\n" +
                    "وليس رابط إنترنت (HTTP).\n\n" +
                    "يرجى التأكد من تسجيل مسار التحديث الصحيح في جدول AppVersions في قاعدة البيانات.",
                    "خطأ في مسار التحديث", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

            var localPath = AppContext.BaseDirectory.TrimEnd('\\');
            var appExeName = "AlBayanTrainingSystem.exe";
            var tempScriptPath = Path.Combine(Path.GetTempPath(), "AlBayanUpdater.bat");
            var q = '"'; // quote char for batch paths

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 > nul");
            sb.AppendLine("title تحديث نظام البيان");
            sb.AppendLine("echo ==========================================");
            sb.AppendLine("echo         جاري تحديث نظام البيان...");
            sb.AppendLine("echo ==========================================");
            sb.AppendLine("echo.");
            sb.AppendLine("echo يرجى الانتظار 4 ثوانٍ لإغلاق البرنامج بالكامل...");
            sb.AppendLine("timeout /t 4 /nobreak > nul");
            sb.AppendLine($"taskkill /f /im {q}{appExeName}{q} >nul 2>&1");
            sb.AppendLine("timeout /t 2 /nobreak > nul");
            sb.AppendLine();
            sb.AppendLine($"echo جاري التحقق من وجود مجلد التحديث...");
            sb.AppendLine($"if not exist {q}{updateSource}{q} (");
            sb.AppendLine($"    echo [خطأ] لم يتم العثور على مجلد التحديث: {updateSource}");
            sb.AppendLine( "    echo تأكد من اتصال Tailscale أو الشبكة المحلية.");
            sb.AppendLine( "    pause");
            sb.AppendLine( "    exit");
            sb.AppendLine( ")");
            sb.AppendLine();
            sb.AppendLine($"echo جاري نسخ الملفات من: {updateSource}");
            sb.AppendLine($"robocopy {q}{updateSource}{q} {q}{localPath}{q} /MIR /R:2 /W:2 /NP /NDL /NFL");
            sb.AppendLine("if errorlevel 8 (");
            sb.AppendLine("    echo.");
            sb.AppendLine("    echo [خطأ] فشل نسخ التحديث. تأكد من صلاحيات الوصول للمجلد المشترك أو شبكة Tailscale.");
            sb.AppendLine("    pause");
            sb.AppendLine("    exit");
            sb.AppendLine(")");
            sb.AppendLine();
            sb.AppendLine("echo.");
            sb.AppendLine("echo [نجاح] تم التحديث بنجاح! جاري تشغيل النظام...");
            sb.AppendLine("timeout /t 2 /nobreak > nul");
            sb.AppendLine($"start {q}{q} {q}{Path.Combine(localPath, appExeName)}{q}");
            sb.AppendLine("exit");

            File.WriteAllText(tempScriptPath, sb.ToString(), System.Text.Encoding.UTF8);

            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{tempScriptPath}\"",
                CreateNoWindow = false,
                UseShellExecute = true
            };
            System.Diagnostics.Process.Start(startInfo);

            Shutdown();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "RunUpdaterAndExit failed");
            MessageBox.Show($"فشل بدء التحديث التلقائي: {ex.Message}", "خطأ في التحديث", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            // Services.GetService<ILicenseHeartbeatService>()?.Stop();
            Serilog.Log.Information("Application shutting down");
            Serilog.Log.CloseAndFlush();
        }
        catch
        {
        }

        base.OnExit(e);
    }
}
