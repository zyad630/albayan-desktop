using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace CenterManagmentSystem.Services;

public static class Bootstrapper
{
    public static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Configuration
        services.AddSingleton<IConfigService, ConfigService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IConnectionMonitorService, ConnectionMonitorService>();
        services.AddSingleton<IConcurrencyService, ConcurrencyService>();
        services.AddTransient<IRefreshService, RefreshService>();
        services.AddSingleton<IPhoneNormalizationService, PhoneNormalizationService>();
        services.AddSingleton<IErrorHandlingService, ErrorHandlingService>();
        services.AddSingleton<IWhatsAppService, WhatsAppService>();
        services.AddSingleton<ISecurityService, SecurityService>();

        services.AddSingleton<ILicenseHeartbeatService, LicenseHeartbeatService>();

        services.AddSingleton<IAutoBackupService, AutoBackupService>();
        services.AddSingleton<ITreasuryReportService, TreasuryReportService>();
        services.AddSingleton<IDailyReportSchedulerService, DailyReportSchedulerService>();
        services.AddSingleton<ISyncEngineService, SyncEngineService>();
        services.AddSingleton<IAutoUpdateService, AutoUpdateService>();

        // Database
        services.AddHttpClient();
        services.AddDbContextFactory<AppDbContext>((provider, options) =>
        {
            var globalState = provider.GetRequiredService<IGlobalState>();
            var config = provider.GetRequiredService<IConfigService>();
            
            // CRITICAL: Use cached connection status to avoid blocking on connection checks
            // The ConnectionMonitorService updates this every 5 seconds
            bool isCurrentlyConnected = globalState.IsConnected;
            
            if (isCurrentlyConnected)
            {
                options.UseSqlServer(config.GetConnectionString(), sqlOptions =>
                {
                    sqlOptions.CommandTimeout(10);
                });
            }
            else
            {
                // OFFLINE: Use the same SQLite database that LocalDbContext uses
                // This ensures we read from the same cache that RefreshLocalCacheAsync writes to
                // CRITICAL: Use centralized helper to avoid unsupported 'Journal Mode' keyword
                Data.LocalDbContext.ConfigureSqlite(options);
            }
        });

        // Resolve AppDbContext directly (for ViewModels that inject AppDbContext) via the factory,
        // so there is only one authoritative registration that controls construction.
        services.AddTransient<AppDbContext>(provider =>
        {
            var globalState = provider.GetRequiredService<IGlobalState>();
            var config = provider.GetRequiredService<IConfigService>();
            
            // CRITICAL: Use cached connection status to avoid blocking on connection checks
            // The ConnectionMonitorService updates this every 5 seconds
            bool isCurrentlyConnected = globalState.IsConnected;
            
            if (isCurrentlyConnected)
            {
                // Use SQL Server
                try
                {
                    var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
                    optionsBuilder.UseSqlServer(config.GetConnectionString(), sqlOptions =>
                    {
                        sqlOptions.CommandTimeout(10);
                    });
                    return new AppDbContext(optionsBuilder.Options, globalState, config);
                }
                catch (Exception ex) when (
                    ex is Microsoft.Data.SqlClient.SqlException ||
                    ex is InvalidOperationException ||
                    ex.Message.Contains("network", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("server was not found", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("named pipes", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("Journal Mode", StringComparison.OrdinalIgnoreCase))
                {
                    // Network/connection error - switch to offline mode immediately
                    globalState.IsConnected = false;
                    Serilog.Log.Warning(ex, "DbContext factory: SQL Server unreachable, falling back to SQLite offline cache");
                    // Fall through to SQLite below
                }
            }
            
            // Use SQLite (offline mode)
            // Use the same SQLite database that LocalDbContext uses with same connection string
            // CRITICAL: Use centralized helper to avoid unsupported 'Journal Mode' keyword
            var sqliteOptionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
            Data.LocalDbContext.ConfigureSqlite(sqliteOptionsBuilder);
            return new AppDbContext(sqliteOptionsBuilder.Options, globalState, config);
        });

        // Services
        services.AddSingleton<IGlobalState, GlobalState>();
        services.AddSingleton<ICourseContext, CourseContext>();
        services.AddSingleton<IFinancialCalculator, FinancialCalculator>();
        services.AddTransient<IAuthService, AuthService>();
        services.AddTransient<ILicenseService, LicenseService>();
        services.AddTransient<IMaintenanceService, MaintenanceService>();
        services.AddTransient<IExportService, ExportService>();
        services.AddTransient<IStudentService, StudentService>();
        services.AddTransient<IAlertService, AlertService>();
        services.AddTransient<IUserService, UserService>();
        services.AddTransient<ICourseService, CourseService>();
        services.AddTransient<IEnrollmentService, EnrollmentService>(); 
        services.AddTransient<IPaymentService, PaymentService>();
        services.AddTransient<IReceiptService, ReceiptService>();
        services.AddTransient<IPrintService, PrintService>();
        services.AddTransient<IExpenseService, ExpenseService>();
        services.AddTransient<IReportService, ReportService>();
        services.AddTransient<IReportPrintService, ReportPrintService>();
        services.AddSingleton<IActivityLogService, ActivityLogService>();
        services.AddTransient<IActivityLogPrintService, ActivityLogPrintService>();
        services.AddTransient<ISeederService, SeederService>();
        services.AddTransient<IImportService, ImportService>();
        services.AddTransient<IFinancialReportPrintService, FinancialReportPrintService>(); // New Service
        services.AddTransient<IDocumentService, DocumentService>();
        services.AddTransient<ScannerService>();

        // Database Factory (Manual)
        services.AddSingleton<Func<AppDbContext>>(provider =>
        {
            return () =>
            {
                var globalState = provider.GetRequiredService<IGlobalState>();
                var config = provider.GetRequiredService<IConfigService>();
                
                // CRITICAL: Use cached connection status to avoid blocking on connection checks
                // The ConnectionMonitorService updates this every 5 seconds
                bool isCurrentlyConnected = globalState.IsConnected;
                
                if (isCurrentlyConnected)
                {
                    // Use SQL Server
                    try
                    {
                        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
                        optionsBuilder.UseSqlServer(config.GetConnectionString(), sqlOptions =>
                        {
                            sqlOptions.CommandTimeout(5);
                        });
                        return new AppDbContext(optionsBuilder.Options, globalState, config);
                    }
                    catch (Exception ex) when (
                        ex is Microsoft.Data.SqlClient.SqlException ||
                        ex is InvalidOperationException ||
                        ex.Message.Contains("network", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("server was not found", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("named pipes", StringComparison.OrdinalIgnoreCase) ||
                        ex.Message.Contains("Journal Mode", StringComparison.OrdinalIgnoreCase))
                    {
                        // Network/connection error - switch to offline mode immediately
                        globalState.IsConnected = false;
                        Serilog.Log.Warning(ex, "DbContext factory (Func): SQL Server unreachable, falling back to SQLite offline cache");
                        // Fall through to SQLite below
                    }
                }
                
                // Use SQLite (offline mode)
                // Use the same SQLite database that LocalDbContext uses with same connection string
                // CRITICAL: Use centralized helper to avoid unsupported 'Journal Mode' keyword
                var sqliteOptionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
                Data.LocalDbContext.ConfigureSqlite(sqliteOptionsBuilder);
                return new AppDbContext(sqliteOptionsBuilder.Options, globalState, config);
            };
        });

        // ViewModels
        services.AddTransient<MainViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<StudentListViewModel>(); 
        services.AddTransient<ConfirmAdminPasswordViewModel>(); 
        services.AddTransient<EnrollmentViewModel>();
        services.AddTransient<ReportViewModel>(); 
        services.AddTransient<SettingsViewModel>(); 
        services.AddTransient<CourseReportViewModel>();
        services.AddTransient<CourseListViewModel>();
        services.AddTransient<CourseDetailsViewModel>();
        services.AddTransient<CoursesTabsViewModel>(); 
        services.AddTransient<CourseExportViewModel>();
        services.AddTransient<DailyCashViewModel>(); 
        services.AddTransient<ActivityLogViewModel>(); 
        services.AddTransient<ConnectionSettingsViewModel>();
        services.AddTransient<SetupWizardViewModel>();
        services.AddTransient<DashboardViewModel>(); 
        services.AddTransient<ArchiveViewModel>(); 
        services.AddTransient<DeletedStudentsViewModel>();
        services.AddTransient<ImportViewModel>(); 
        services.AddTransient<FinancialReportViewModel>(); 
        services.AddTransient<BranchAuditViewModel>(); 
        services.AddTransient<GradeManagementViewModel>();
        services.AddTransient<InstallmentPaymentViewModel>();
        services.AddTransient<AddEditCourseViewModel>();
        services.AddTransient<MessageTemplateManagementViewModel>();

        // Factories
        ConfigureFactories(services);

        // Views
        services.AddTransient<MainWindow>();
        services.AddTransient<Views.ConnectionSettingsView>();
        services.AddTransient<Views.SetupWizardView>();
        services.AddTransient<Views.SendWhatsAppDialog>(); 
        services.AddTransient<Views.DailyCashView>();
        services.AddTransient<Views.ActivityLogView>();
        services.AddTransient<Views.CourseDetailsView>();
        services.AddTransient<Views.DeletedStudentsView>();
        services.AddTransient<Views.CourseReportView>();

        services.AddTransient<Views.StudentProfileView>();
        services.AddTransient<Views.CourseExportView>();
        services.AddTransient<Views.ImportView>(); 
        services.AddTransient<Views.FinancialReportView>(); // New Module 
        services.AddTransient<Views.BranchAuditView>(); 
        
        // Add StudentFormView for Factory/Dialog usage
        services.AddTransient<Views.StudentFormView>();

        return services.BuildServiceProvider();
    }

    private static void ConfigureFactories(IServiceCollection services)
    {
        services.AddSingleton<Func<Func<Task>, Student?, StudentFormViewModel>>(provider => 
            (onSaved, student) => new StudentFormViewModel(
                provider.GetRequiredService<IStudentService>(),
                provider.GetRequiredService<ICourseService>(),
                provider.GetRequiredService<IEnrollmentService>(),
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<IGlobalState>(),
                provider.GetRequiredService<ICourseContext>(),
                provider.GetRequiredService<ISecurityService>(), // Added
                onSaved,
                student));

        services.AddSingleton<Func<Student, ObservableObject, StudentDetailViewModel>>(provider => 
            (student, parentVm) => new StudentDetailViewModel(
                student,
                provider.GetRequiredService<IStudentService>(),
                provider.GetRequiredService<IPaymentService>(),
                provider.GetRequiredService<IEnrollmentService>(),
                provider.GetRequiredService<IReceiptService>(),
                parentVm,
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<IGlobalState>(),
                provider.GetRequiredService<IRefreshService>(),
                provider.GetRequiredService<IConfigService>(),
                provider.GetRequiredService<Func<Action, ConfirmAdminPasswordViewModel>>(),
                provider.GetRequiredService<Func<AppDbContext>>(),
                provider.GetRequiredService<Func<Enrollment, GradeManagementViewModel>>(),
                provider.GetRequiredService<IFinancialCalculator>()));

        services.AddSingleton<Func<Action, ConfirmAdminPasswordViewModel>>(provider => 
            (onConfirmed) => {
                var vm = provider.GetRequiredService<ConfirmAdminPasswordViewModel>();
                vm.OnConfirmed = onConfirmed;
                return vm;
            });

        services.AddSingleton<Func<Course, CourseReportViewModel>>(provider => 
            (course) => new CourseReportViewModel(
                course,
                provider.GetRequiredService<Func<AppDbContext>>(),
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<IGlobalState>(),
                provider.GetRequiredService<ISecurityService>()));

        services.AddSingleton<Func<Course, CourseDetailsViewModel>>(provider =>
            (course) => new CourseDetailsViewModel(
                course,
                provider.GetRequiredService<ICourseService>(),
                provider.GetRequiredService<IStudentService>(),
                provider.GetRequiredService<IPaymentService>(),
                provider.GetRequiredService<IServiceProvider>(),
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<IGlobalState>(),
                provider.GetRequiredService<Func<Student, CommunityToolkit.Mvvm.ComponentModel.ObservableObject, StudentDetailViewModel>>(),
                provider.GetRequiredService<Func<Course, CourseReportViewModel>>()));

        services.AddSingleton<Func<Student, int, ObservableObject?, StudentProfileViewModel>>(provider =>
            (student, initialTabIndex, parentViewModel) => new StudentProfileViewModel(
                student,
                provider.GetRequiredService<IStudentService>(),
                provider.GetRequiredService<IPaymentService>(),
                provider.GetRequiredService<IEnrollmentService>(),
                provider.GetRequiredService<ICourseService>(),
                provider.GetRequiredService<IActivityLogService>(),
                provider.GetRequiredService<IFinancialCalculator>(),
                provider.GetRequiredService<IServiceProvider>(),
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<ISecurityService>(),
                provider.GetRequiredService<IGlobalState>(),
                provider.GetRequiredService<Func<Enrollment, GradeManagementViewModel>>(),
                provider.GetRequiredService<Func<AppDbContext>>(),
                initialTabIndex,
                parentViewModel));

        services.AddSingleton<Func<Student, SendWhatsAppViewModel>>(provider =>
            (student) => new SendWhatsAppViewModel(
                student,
                provider.GetRequiredService<IWhatsAppService>(),
                provider.GetRequiredService<Func<AppDbContext>>(),
                provider.GetRequiredService<IActivityLogService>(),
                provider.GetRequiredService<IGlobalState>(),
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<ICourseContext>()));

        services.AddSingleton<Func<Enrollment, GradeManagementViewModel>>(provider =>
            (enrollment) => new GradeManagementViewModel(
                enrollment,
                provider.GetRequiredService<IEnrollmentService>(),
                provider.GetRequiredService<IDialogService>(),
                provider.GetRequiredService<IGlobalState>()));

        services.AddSingleton<Func<MessageTemplateManagementViewModel>>(provider =>
            () => new MessageTemplateManagementViewModel(
                provider.GetRequiredService<Func<AppDbContext>>(),
                provider.GetRequiredService<IDialogService>()));
    }
}
