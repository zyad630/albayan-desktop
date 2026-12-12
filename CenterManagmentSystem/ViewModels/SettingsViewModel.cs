using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Generic;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CenterManagmentSystem.ViewModels;

public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IMaintenanceService _maintenanceService;
    private readonly IConfigService _config;
    private readonly IUserService _userService;
    private readonly IDialogService _dialogService;
    private readonly ILicenseService _licenseService;
    private readonly Func<MessageTemplateManagementViewModel> _templateManagementFactory;

    [ObservableProperty]
    private PrintingConfig? _currentConfig;

    [ObservableProperty]
    private ObservableCollection<User> _branchUsers = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(SaveWhatsAppConfigCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestEvolutionConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveConfigCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddUserCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteUserCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenResetPasswordCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddBranchCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteBranchCommand))]
    [NotifyCanExecuteChangedFor(nameof(BackupDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestoreDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(ChangeAdminPasswordCommand))]
    [NotifyCanExecuteChangedFor(nameof(FactoryResetCommand))]
    [NotifyCanExecuteChangedFor(nameof(RepairInstallmentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ScanFinancialIntegrityCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetupDataCommand))]
    [NotifyCanExecuteChangedFor(nameof(CompactDatabaseCommand))]
    [NotifyCanExecuteChangedFor(nameof(OptimizeDatabaseCommand))]
    [NotifyCanExecuteChangedFor(nameof(PurgeLogsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReindexStudentCodesCommand))]
    [NotifyCanExecuteChangedFor(nameof(RepairCourseSerialsCommand))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    private ObservableCollection<Branch> _allBranches = new();

    [ObservableProperty]
    private Branch? _selectedBranchForNewUser;

    // Predefined Colors for Receipt
    public List<string> PredefinedColors { get; } = new()
    {
        "#2C3E50", // Dark Blue (Default)
        "#C0392B", // Red
        "#27AE60", // Green
        "#D35400", // Orange
        "#8E44AD", // Purple
        "#000000"  // Black
    };

    public Dictionary<string, string> Templates { get; } = new()
    {
        { "Standard", "النموذج القياسي (Standard)" },
        { "Modern", "النموذج الحديث (Modern)" },
        { "Minimal", "النموذج البسيط (Minimal)" }
    };

    // New User Inputs
    [ObservableProperty]
    private string _newUsername = string.Empty;
    [ObservableProperty]
    private string _newPassword = string.Empty;
    [ObservableProperty]
    private UserRole _newRole = UserRole.Staff;

    // Auto Backup Settings
    [ObservableProperty] private bool _enableAutoBackup;
    [ObservableProperty] private bool _autoBackupRunOnThisMachine;
    [ObservableProperty] private int _autoBackupIntervalDays = 1;
    [ObservableProperty] private int _autoBackupRetentionCount = 15;
    [ObservableProperty] private string _autoBackupDirectory = string.Empty;

    // Document Storage Path (مجلد تخزين مستندات الطلاب)
    [ObservableProperty] private string _documentStoragePath = string.Empty;

    // Daily Report Settings (تقارير الخزنة اليومية)
    [ObservableProperty] private bool _enableDailyTreasuryReport;
    [ObservableProperty] private string _dailyReportTime = "19:00";
    [ObservableProperty] private string _dailyReportRecipientPhone = string.Empty;
    [ObservableProperty] private bool _dailyReportRunOnThisMachine;

    // Velopack Auto-Update Settings
    [ObservableProperty] private bool _enableAutoUpdate;
    [ObservableProperty] private string _updateUrl = string.Empty;

    // Sync Queue Management
    [ObservableProperty]
    private ObservableCollection<SyncQueueItem> _syncQueueItems = new();

    [ObservableProperty]
    private int _totalPendingSyncItems;

    [ObservableProperty]
    private int _totalFailedSyncItems;

    partial void OnNewRoleChanged(UserRole value)
    {
        switch (value)
        {
            case UserRole.Staff:
                CanManageStudents = true;
                CanManageCourses = false;
                CanManageEnrollments = true;
                CanManagePayments = true;
                CanViewReports = false;
                CanViewFinancialReports = false;
                CanManageSettings = false;
                CanManageUsersPermission = false;
                CanViewActivityLogPermission = false;
                CanManageCash = true;
                CanManageMessageTemplatesPermission = false;
                break;
            case UserRole.Manager:
                CanManageStudents = true;
                CanManageCourses = true;
                CanManageEnrollments = true;
                CanManagePayments = true;
                CanViewReports = true;
                CanViewFinancialReports = false;
                CanManageSettings = false;
                CanManageUsersPermission = true;
                CanViewActivityLogPermission = true;
                CanManageCash = true;
                break;
            case UserRole.Admin:
                CanManageStudents = true;
                CanManageCourses = true;
                CanManageEnrollments = true;
                CanManagePayments = true;
                CanViewReports = true;
                CanViewFinancialReports = true;
                CanManageSettings = true;
                CanManageUsersPermission = true;
                CanViewActivityLogPermission = true;
                CanManageCash = true;
                break;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task ScanFinancialIntegrity()
    {
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            var (success, message) = await _maintenanceService.ScanFinancialIntegrityAsync();
            if (success)
            {
                _dialogService.ShowInfo(message);
            }
            else
            {
                _dialogService.ShowError(message);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ObservableProperty]
    private bool _canManageStudents = true;
    [ObservableProperty]
    private bool _canManageCourses = false;
    [ObservableProperty]
    private bool _canManageEnrollments = true;
    [ObservableProperty]
    private bool _canManagePayments = true;
    [ObservableProperty]
    private bool _canViewReports = true;
    [ObservableProperty]
    private bool _canViewFinancialReports = false;
    [ObservableProperty]
    private bool _canManageSettings = false;
    [ObservableProperty]
    private bool _canManageCash = true;
    [ObservableProperty]
    private bool _canManageMessageTemplatesPermission = false;

    private readonly Func<Action, ConfirmAdminPasswordViewModel> _confirmAdminPasswordFactory;

    public bool CanCreateAdmins => _globalState.CurrentUser?.Role == UserRole.Admin;

    public bool CanGenerateActivationCodes => _globalState.CurrentUser?.Role == UserRole.Admin && IsVendorModeEnabled();

    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public SettingsViewModel(Func<AppDbContext> contextFactory, IGlobalState globalState, IMaintenanceService maintenanceService, IConfigService config, IUserService userService, IDialogService dialogService, ILicenseService licenseService, Func<Action, ConfirmAdminPasswordViewModel> confirmAdminPasswordFactory)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _maintenanceService = maintenanceService;
        _config = config;
        _userService = userService;
        _dialogService = dialogService;
        _licenseService = licenseService;
        _confirmAdminPasswordFactory = confirmAdminPasswordFactory;
        _templateManagementFactory = App.Current.Services.GetRequiredService<Func<MessageTemplateManagementViewModel>>();

        OnPropertyChanged(nameof(CanGenerateActivationCodes));

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(CanGenerateActivationCodes));
                OnPropertyChanged(nameof(CanCreateAdmins));

                SaveWhatsAppConfigCommand.NotifyCanExecuteChanged();
                TestEvolutionConnectionCommand.NotifyCanExecuteChanged();
                SaveConfigCommand.NotifyCanExecuteChanged();
                AddUserCommand.NotifyCanExecuteChanged();
                DeleteUserCommand.NotifyCanExecuteChanged();
                OpenResetPasswordCommand.NotifyCanExecuteChanged();
                AddBranchCommand.NotifyCanExecuteChanged();
                DeleteBranchCommand.NotifyCanExecuteChanged();
                BackupDataCommand.NotifyCanExecuteChanged();
                RestoreDataCommand.NotifyCanExecuteChanged();
                ChangeAdminPasswordCommand.NotifyCanExecuteChanged();
                FactoryResetCommand.NotifyCanExecuteChanged();
                RepairInstallmentsCommand.NotifyCanExecuteChanged();
                CompactDatabaseCommand.NotifyCanExecuteChanged();
                OptimizeDatabaseCommand.NotifyCanExecuteChanged();
                ValidateBackupIntegrityCommand.NotifyCanExecuteChanged();
                TestRestoreSimulationCommand.NotifyCanExecuteChanged();
                PurgeLogsCommand.NotifyCanExecuteChanged();
                ReindexStudentCodesCommand.NotifyCanExecuteChanged();
                RepairCourseSerialsCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }
        
        // Messaging
        WeakReferenceMessenger.Default.Register<Generic.PrintingConfigChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadData);
        });

        // Safe Async Initialization
        Task.Run(async () => 
        {
            try 
            {
               await LoadData();
            }
            catch (Exception ex)
            {
               Log.Error(ex, "Failed to initialize SettingsViewModel");
            }
        });
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task CompactDatabase()
    {
        IsBusy = true;
        try
        {
            var result = await _maintenanceService.CompactDatabaseAsync();
            if (result.Success) _dialogService.ShowInfo(result.Message);
            else _dialogService.ShowError(result.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task OptimizeDatabase()
    {
        IsBusy = true;
        try
        {
            var result = await _maintenanceService.OptimizeDatabaseAsync();
            if (result.Success) _dialogService.ShowInfo(result.Message);
            else _dialogService.ShowError(result.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task PurgeLogs()
    {
        if (!_dialogService.Confirm("هل أنت متأكد من تنظيف سجل النشاطات؟ سيتم حذف السجلات الأقدم من 6 أشهر بشكل نهائي."))
            return;

        IsBusy = true;
        try
        {
            var result = await _maintenanceService.PurgeOldActivityLogsAsync(6);
            if (result.Success) _dialogService.ShowInfo(result.Message);
            else _dialogService.ShowError(result.Message);
        }
        finally { IsBusy = false; }
    }
    
    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task ReindexStudentCodes()
    {
        if (!_dialogService.Confirm("تحذير: هذه العملية ستقوم بإعادة ترقيم جميع المتدربين في النظام تسلسلياً (1, 2, 3...) بناءً على تاريخ تسجيلهم. هل أنت متأكد؟"))
            return;

        IsBusy = true;
        try
        {
            var result = await _maintenanceService.ReindexStudentCodesAsync();
            if (result.Success)
            {
                _dialogService.ShowInfo(result.Message);
                // Broadcast change so UI can refresh if needed
                WeakReferenceMessenger.Default.Send(new Generic.StudentChangedMessage());
            }
            else
            {
                _dialogService.ShowError(result.Message);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task RepairCourseSerials()
    {
        if (!_dialogService.Confirm("تحذير: هذه العملية ستقوم بإعادة ترقيم جميع المتدربين 'داخل كل دورة' تسلسلياً (1، 2، 3...). هل تريد المتابعة؟"))
            return;

        IsBusy = true;
        try
        {
            var result = await _maintenanceService.RepairCourseSerialsAsync();
            if (result.Success)
            {
                _dialogService.ShowInfo(result.Message);
                WeakReferenceMessenger.Default.Send(new Generic.StudentChangedMessage());
            }
            else
            {
                _dialogService.ShowError(result.Message);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }
    }

    #region Sync Queue Management

    [RelayCommand]
    public async Task LoadSyncQueue()
    {
        try
        {
            using var localDb = new LocalDbContext();
            var items = await localDb.SyncQueue
                .OrderByDescending(q => q.Timestamp)
                .ToListAsync();

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                SyncQueueItems = new ObservableCollection<SyncQueueItem>(items);
                // CRITICAL SYNC FIX: Use threshold SyncConstants.MaxSyncRetryCount to match SyncEngineService unified threshold
                TotalPendingSyncItems = items.Count(i => !i.IsProcessed && i.RetryCount < SyncConstants.MaxSyncRetryCount);
                TotalFailedSyncItems = items.Count(i => !i.IsProcessed && i.RetryCount >= SyncConstants.MaxSyncRetryCount);
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load sync queue");
        }
    }

    [RelayCommand]
    public async Task RetrySyncItem(SyncQueueItem? item)
    {
        if (item == null) return;

        try
        {
            using var localDb = new LocalDbContext();
            var dbItem = await localDb.SyncQueue.FindAsync(item.Id);
            if (dbItem != null)
            {
                dbItem.RetryCount = 0;
                dbItem.IsProcessed = false;
                dbItem.ErrorMessage = null;
                await localDb.SaveChangesAsync();
            }

            // Trigger sync engine
            // CRITICAL SYNC FIX: Wait for current sync to finish before starting new sync
            // This prevents the retry button from being ignored when sync is already running
            var syncEngine = App.Current.Services.GetService(typeof(ISyncEngineService)) as ISyncEngineService;
            if (syncEngine != null && _globalState.IsConnected)
            {
                _ = Task.Run(async () =>
                {
                    // Wait for current sync to complete (max 30 seconds)
                    int maxWait = 60; // 30 seconds (500ms * 60)
                    int waited = 0;
                    while (_globalState.IsSyncing && waited < maxWait)
                    {
                        await Task.Delay(500);
                        waited++;
                    }

                    if (_globalState.IsSyncing)
                    {
                        Serilog.Log.Warning("SettingsViewModel: Sync still running after 30s wait, forcing retry anyway");
                    }

                    await syncEngine.ProcessSyncQueueAsync();
                });
            }

            WeakReferenceMessenger.Default.Send(
                new SnackbarMessage("تم إعادة تعيين العنصر وسيتم إعادة المحاولة...", "🔄", 3000));

            await LoadSyncQueue();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء إعادة المحاولة: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task DeleteSyncItem(SyncQueueItem? item)
    {
        if (item == null) return;

        if (!_dialogService.Confirm($"هل أنت متأكد من حذف هذا العنصر؟\n({item.EntityType} - {item.ActionType})"))
            return;

        try
        {
            using var localDb = new LocalDbContext();
            var dbItem = await localDb.SyncQueue.FindAsync(item.Id);
            if (dbItem != null)
            {
                localDb.SyncQueue.Remove(dbItem);
                await localDb.SaveChangesAsync();
            }

            // CRITICAL SYNC FIX: Use threshold SyncConstants.MaxSyncRetryCount to match SyncEngineService unified threshold
            var localDb2 = new LocalDbContext();
            _globalState.PendingSyncCount = await localDb2.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount < SyncConstants.MaxSyncRetryCount);
            _globalState.FailedSyncCount = await localDb2.SyncQueue.CountAsync(q => !q.IsProcessed && q.RetryCount >= SyncConstants.MaxSyncRetryCount);

            WeakReferenceMessenger.Default.Send(
                new SnackbarMessage("تم حذف العنصر من طابور المزامنة.", "🗑️", 3000));

            await LoadSyncQueue();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ أثناء الحذف: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ClearProcessedSync()
    {
        if (!_dialogService.Confirm("هل تريد حذف جميع العمليات المكتملة بنجاح من السجل؟"))
            return;

        try
        {
            using var localDb = new LocalDbContext();
            var processed = await localDb.SyncQueue.Where(q => q.IsProcessed).ToListAsync();
            localDb.SyncQueue.RemoveRange(processed);
            await localDb.SaveChangesAsync();

            WeakReferenceMessenger.Default.Send(
                new SnackbarMessage($"تم مسح {processed.Count} عنصر مكتمل.", "✅", 3000));

            await LoadSyncQueue();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RetryAllSync()
    {
        try
        {
            using var localDb = new LocalDbContext();
            // CRITICAL SYNC FIX: Use threshold SyncConstants.MaxSyncRetryCount to match SyncEngineService unified threshold
            var failedItems = await localDb.SyncQueue
                .Where(q => !q.IsProcessed && q.RetryCount >= SyncConstants.MaxSyncRetryCount)
                .ToListAsync();

            foreach (var item in failedItems)
            {
                item.RetryCount = 0;
                item.ErrorMessage = null;
            }
            await localDb.SaveChangesAsync();

            var syncEngine = App.Current.Services.GetService(typeof(ISyncEngineService)) as ISyncEngineService;
            if (syncEngine != null && _globalState.IsConnected)
            {
                _ = Task.Run(() => syncEngine.ProcessSyncQueueAsync());
            }

            WeakReferenceMessenger.Default.Send(
                new SnackbarMessage($"تم إعادة تعيين {failedItems.Count} عنصر فاشل...", "🔄", 4000));

            await LoadSyncQueue();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ: {ex.Message}");
        }
    }

    #endregion

    private bool CanManageSettingsOps()
    {
        return !IsBusy && _globalState.IsConnected && 
               (_globalState.CurrentUser?.Role == UserRole.Admin || _globalState.CurrentUser?.CanManageSettings == true);
    }

    private bool CanManageUsersOps()
    {
        return !IsBusy && _globalState.IsConnected && 
               (_globalState.CurrentUser?.Role == UserRole.Admin || _globalState.CurrentUser?.CanManageUsers == true);
    }

    private bool CanAdminOps()
    {
        return !IsBusy && _globalState.IsConnected && 
               (_globalState.CurrentUser?.Role == UserRole.Admin || _globalState.CurrentUser?.Role == UserRole.Manager);
    }

    private bool IsVendorModeEnabled()
    {
        try
        {
            var path = System.IO.Path.Combine(System.AppContext.BaseDirectory, "vendor.mode");
            return System.IO.File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    [ObservableProperty]
    private string _generatedActivationCode = string.Empty;

    [RelayCommand]
    public async Task GenerateActivationCode()
    {
        if (_globalState.CurrentUser?.Role != UserRole.Admin)
        {
            _dialogService.ShowError("غير مسموح");
            return;
        }

        // Vendor-only gate: prevent clients from issuing their own device activations.
        // You (the seller) can temporarily enable this on your machine during installation.
        if (!IsVendorModeEnabled())
        {
            _dialogService.ShowError("غير مسموح في نسخة العميل. يرجى التواصل مع الدعم لإصدار كود تفعيل.");
            return;
        }

        try
        {
            GeneratedActivationCode = await _licenseService.GenerateActivationCodeAsync($"Generated by {_globalState.CurrentUser.Username}");
            _dialogService.ShowInfo("تم إنشاء كود تفعيل جديد.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to generate activation code");
            _dialogService.ShowError("حدث خطأ أثناء إنشاء كود التفعيل");
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageUsersOps))]
    public void OpenResetPassword(User user)
    {
        if (user == null) return;
        
        var vm = new ResetPasswordViewModel(user, _userService, _dialogService);
        var dialog = new Views.ResetPasswordDialog { DataContext = vm };
        vm.CloseAction = () => dialog.Close();
        dialog.ShowDialog();
    }

    [ObservableProperty]
    private bool _canManageUsersPermission = false;
    [ObservableProperty]
    private bool _canViewActivityLogPermission = false;

    private async Task LoadData()
    {
        using var context = _contextFactory();
        CurrentConfig = await context.PrintingConfigs.FirstOrDefaultAsync();
        
        // Load WhatsApp
        WhatsAppPhoneNumberId = _config.Settings.WhatsAppPhoneNumberId ?? string.Empty;
        WhatsAppAccessToken = _config.Settings.WhatsAppAccessToken ?? string.Empty;
        WhatsAppBusinessAccountId = _config.Settings.WhatsAppBusinessAccountId ?? string.Empty;

        // Load Evolution API
        EvolutionApiUrl = _config.Settings.EvolutionApiUrl ?? string.Empty;
        EvolutionApiKey = _config.Settings.EvolutionApiKey ?? string.Empty;
        EvolutionInstanceName = _config.Settings.EvolutionInstanceName ?? "albayn";

        // Load Auto Backup
        EnableAutoBackup = _config.Settings.EnableAutoBackup;
        AutoBackupRunOnThisMachine = _config.Settings.AutoBackupRunOnThisMachine;
        AutoBackupIntervalDays = _config.Settings.AutoBackupIntervalDays;
        AutoBackupRetentionCount = _config.Settings.AutoBackupRetentionCount;
        AutoBackupDirectory = _config.Settings.AutoBackupDirectory ?? string.Empty;

        // Load Document Storage Path
        DocumentStoragePath = _config.Settings.DocumentStoragePath ?? string.Empty;

        // Load Daily Report Settings
        EnableDailyTreasuryReport = _config.Settings.EnableDailyTreasuryReport;
        DailyReportTime = _config.Settings.DailyReportTime ?? "19:00";
        DailyReportRecipientPhone = _config.Settings.DailyReportRecipientPhone ?? string.Empty;
        DailyReportRunOnThisMachine = _config.Settings.DailyReportRunOnThisMachine;

        // Load Auto Update Settings
        EnableAutoUpdate = _config.Settings.EnableAutoUpdate;
        UpdateUrl = _config.Settings.UpdateUrl ?? string.Empty;

        var users = await _userService.GetAllUsersAsync();
        
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => 
        {
            BranchUsers = new ObservableCollection<User>(users);
        });

        if (_globalState.CurrentUser?.Role == UserRole.Admin)
        {
            var branches = await context.Branches.IgnoreQueryFilters().ToListAsync();
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => 
            {
                AllBranches = new ObservableCollection<Branch>(branches);
                SelectedBranchForNewUser = AllBranches.FirstOrDefault(b => b.Id == _globalState.CurrentBranchId);
            });
        }

        await LoadSyncQueue();
    }

    [ObservableProperty] private string _whatsAppPhoneNumberId = string.Empty;
    [ObservableProperty] private string _whatsAppAccessToken = string.Empty;
    [ObservableProperty] private string _whatsAppBusinessAccountId = string.Empty;

    [ObservableProperty] private string _evolutionApiUrl = string.Empty;
    [ObservableProperty] private string _evolutionApiKey = string.Empty;
    [ObservableProperty] private string _evolutionInstanceName = "albayn";

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void SaveWhatsAppConfig()
    {
        _config.Settings.WhatsAppPhoneNumberId = WhatsAppPhoneNumberId;
        _config.Settings.WhatsAppAccessToken = WhatsAppAccessToken;
        _config.Settings.WhatsAppBusinessAccountId = WhatsAppBusinessAccountId;

        _config.Settings.EvolutionApiUrl = EvolutionApiUrl;
        _config.Settings.EvolutionApiKey = EvolutionApiKey;
        _config.Settings.EvolutionInstanceName = EvolutionInstanceName;

        _config.Save();
        _dialogService.ShowInfo("تم حفظ إعدادات واتساب بنجاح.");
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void BrowseBackupDirectory()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "اختر مجلد النسخ الاحتياطي التلقائي",
            InitialDirectory = string.IsNullOrWhiteSpace(AutoBackupDirectory) ? "D:\\" : AutoBackupDirectory
        };

        if (dialog.ShowDialog() == true)
        {
            AutoBackupDirectory = dialog.FolderName;
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void SaveAutoBackupConfig()
    {
        _config.Settings.EnableAutoBackup = EnableAutoBackup;
        _config.Settings.AutoBackupRunOnThisMachine = AutoBackupRunOnThisMachine;
        _config.Settings.AutoBackupIntervalDays = AutoBackupIntervalDays;
        _config.Settings.AutoBackupRetentionCount = AutoBackupRetentionCount;
        _config.Settings.AutoBackupDirectory = AutoBackupDirectory;

        _config.Save();
        _dialogService.ShowInfo("تم حفظ إعدادات النسخ الاحتياطي التلقائي.");
        
        // Notify Service to restart if it was running or should start
        var autoBackup = App.Current.Services.GetService(typeof(IAutoBackupService)) as IAutoBackupService;
        if (autoBackup != null)
        {
             _ = autoBackup.StopAsync().ContinueWith(_ => autoBackup.StartAsync());
        }
    }

    // ──────────── Document Storage Path Commands ────────────

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void BrowseDocumentStoragePath()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "اختر مجلد حفظ مستندات الطلاب",
            InitialDirectory = string.IsNullOrWhiteSpace(DocumentStoragePath) ? 
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : 
                DocumentStoragePath
        };

        if (dialog.ShowDialog() == true)
        {
            DocumentStoragePath = dialog.FolderName;
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void ResetDocumentStoragePath()
    {
        DocumentStoragePath = string.Empty;
        _dialogService.ShowInfo("تم إعادة تعيين المسار للمجلد الافتراضي الآمن (AppData).\nسيتم تطبيقه بعد الحفظ.");
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void SaveDocumentStorageConfig()
    {
        // Validate path if provided
        if (!string.IsNullOrWhiteSpace(DocumentStoragePath))
        {
            try
            {
                if (!System.IO.Directory.Exists(DocumentStoragePath))
                {
                    System.IO.Directory.CreateDirectory(DocumentStoragePath);
                }

                // Write test file to confirm write permission
                var testFile = System.IO.Path.Combine(DocumentStoragePath, ".write_test");
                System.IO.File.WriteAllText(testFile, "test");
                System.IO.File.Delete(testFile);
            }
            catch (Exception ex)
            {
                _dialogService.ShowError($"المجلد المحدد غير قابل للكتابة:\n{ex.Message}\n\nيرجى اختيار مجلد آخر أو ترك الحقل فارغاً للمسار الافتراضي.");
                return;
            }
        }

        _config.Settings.DocumentStoragePath = string.IsNullOrWhiteSpace(DocumentStoragePath) 
            ? null 
            : DocumentStoragePath.Trim();
        _config.Save();

        var msg = string.IsNullOrWhiteSpace(DocumentStoragePath)
            ? "تم الحفظ. سيتم استخدام المجلد الافتراضي الآمن (AppData)."
            : $"تم حفظ مسار التخزين بنجاح:\n{DocumentStoragePath}";
        _dialogService.ShowInfo(msg);
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void SaveDailyReportConfig()
    {
        _config.Settings.EnableDailyTreasuryReport = EnableDailyTreasuryReport;
        _config.Settings.DailyReportTime = DailyReportTime;
        _config.Settings.DailyReportRecipientPhone = DailyReportRecipientPhone;
        _config.Settings.DailyReportRunOnThisMachine = DailyReportRunOnThisMachine;

        _config.Save();
        _dialogService.ShowInfo("تم حفظ إعدادات التقارير التلقائية.");

        var scheduler = App.Current.Services.GetService(typeof(IDailyReportSchedulerService)) as IDailyReportSchedulerService;
        if (scheduler != null)
        {
             _ = scheduler.StopAsync().ContinueWith(_ => scheduler.StartAsync());
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task SendDailyReportNow()
    {
        var scheduler = App.Current.Services.GetService(typeof(IDailyReportSchedulerService)) as IDailyReportSchedulerService;
        if (scheduler == null)
        {
            _dialogService.ShowError("لم يتم العثور على خدمة الجدولة.");
            return;
        }

        IsBusy = true;
        try
        {
            var (sent, failed, summary) = await scheduler.SendNowAsync(DailyReportRecipientPhone);
            if (failed == 0)
            {
                _dialogService.ShowInfo(summary);
            }
            else
            {
                _dialogService.ShowWarning(summary);
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ أثناء الإرسال: {ex.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void SaveUpdateConfig()
    {
        _config.Settings.EnableAutoUpdate = EnableAutoUpdate;
        _config.Settings.UpdateUrl = UpdateUrl;
        _config.Save();
        _dialogService.ShowInfo("تم حفظ إعدادات التحديثات التلقائية بنجاح.");
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task CheckForUpdatesManual()
    {
        var autoUpdate = App.Current.Services.GetService(typeof(IAutoUpdateService)) as IAutoUpdateService;
        if (autoUpdate == null)
        {
            _dialogService.ShowError("خدمة التحديثات التلقائية غير متوفرة.");
            return;
        }

        IsBusy = true;
        try
        {
            _config.Settings.UpdateUrl = UpdateUrl;
            await autoUpdate.CheckAndApplyUpdatesAsync(silent: false);
        }
        finally
        {
            IsBusy = false;
        }
    }



    // We need to inject IWhatsAppService in constructor. 
    // Since I can't easily change constructor signature cleanly in one SearchReplace block without matching giant string,
    // I will use Service Locator pattern just for this specific new command to avoid breaking the constructor logic in this viewing.
    // Or simpler: The ViewModel is transient/singleton? check App.xaml.cs. 
    // It's Transient.
    // Let's rely on Property Injection or add to Constructor in a safe way.
    
    // Actually, I'll just change the constructor quickly.
    
    /* ManageTemplates is now handled via Sidebar navigation */

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task TestEvolutionConnection()
    {
         // Temporary Save to memory so service picks it up (Service reads from _config.Settings)
        _config.Settings.EvolutionApiUrl = EvolutionApiUrl;
        _config.Settings.EvolutionApiKey = EvolutionApiKey;
        _config.Settings.EvolutionInstanceName = EvolutionInstanceName;

        // Resolve Service manually if not in constructor yet
        var waService = App.Current.Services.GetService(typeof(IWhatsAppService)) as IWhatsAppService;
        if (waService == null) return;

        IsBusy = true;
        var result = await waService.TestConnectionAsync();
        IsBusy = false;

        if (result.IsSuccess)
        {
             _config.Save();
             _dialogService.ShowInfo(result.Message + "\n\n(تم حفظ الإعدادات تلقائياً)");
        }
        else
        {
             _dialogService.ShowError(result.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task DiagnoseWhatsApp()
    {
        // Save current values to memory
        _config.Settings.EvolutionApiUrl = EvolutionApiUrl;
        _config.Settings.EvolutionApiKey = EvolutionApiKey;
        _config.Settings.EvolutionInstanceName = EvolutionInstanceName;

        var waService = App.Current.Services.GetService(typeof(IWhatsAppService)) as IWhatsAppService;
        if (waService == null)
        {
            _dialogService.ShowError("خطأ: لا يمكن الوصول إلى خدمة الواتساب.");
            return;
        }

        IsBusy = true;
        var report = new System.Text.StringBuilder();

        try
        {
            // 1. Configuration Check
            report.AppendLine("═══════════════════════════════════════");
            report.AppendLine("       🔧 فحص إعدادات الواتساب");
            report.AppendLine("═══════════════════════════════════════\n");
            
            var isEvolutionConfigured = !string.IsNullOrWhiteSpace(EvolutionApiUrl) && 
                                       !string.IsNullOrWhiteSpace(EvolutionApiKey) &&
                                       !string.IsNullOrWhiteSpace(EvolutionInstanceName);

            report.AppendLine($"📌 Evolution API URL:");
            report.AppendLine($"   {(string.IsNullOrWhiteSpace(EvolutionApiUrl) ? "❌ فارغ" : $"✅ {EvolutionApiUrl}")}");
            
            report.AppendLine($"\n📌 Evolution API Key:");
            report.AppendLine($"   {(string.IsNullOrWhiteSpace(EvolutionApiKey) ? "❌ فارغ" : "✅ مُعيَّن")}");
            
            report.AppendLine($"\n📌 Instance Name:");
            report.AppendLine($"   {(string.IsNullOrWhiteSpace(EvolutionInstanceName) ? "❌ فارغ" : $"✅ {EvolutionInstanceName}")}");
            
            report.AppendLine($"\n📊 **حالة الإعدادات**: {(isEvolutionConfigured ? "✅ مُكتملة" : "❌ ناقصة")}\n");

            // 2. Connection Test
            report.AppendLine("═══════════════════════════════════════");
            report.AppendLine("       🌐 اختبار الاتصال");
            report.AppendLine("═══════════════════════════════════════\n");

            if (!isEvolutionConfigured)
            {
                report.AppendLine("⚠️ لا يمكن اختبار الاتصال - الإعدادات غير مكتملة.\n");
                report.AppendLine("📝 **ماذا علي أن أفعل؟**");
                report.AppendLine("   1. أدخل Evolution API URL (مثال: http://localhost:8080)");
                report.AppendLine("   2. أدخل API Key من Evolution API");
                report.AppendLine("   3. احفظ الإعدادات ثم اختبر مرة أخرى");
            }
            else
            {
                report.AppendLine("🚀 جاري الاتصال بـ Evolution API...\n");
                
                var (success, message) = await waService.TestConnectionAsync();
                
                if (success)
                {
                    _config.Save();
                    report.AppendLine($"✅ **نجح الاتصال!**");
                    report.AppendLine($"📩 {message}\n");
                    
                    report.AppendLine("═══════════════════════════════════════");
                    report.AppendLine("       ✅ الخلاصة");
                    report.AppendLine("═══════════════════════════════════════");
                    report.AppendLine("✅ إعدادات الواتساب صحيحة والاتصال ناجح!");
                    report.AppendLine("✅ تم الحفظ التلقائي للإعدادات.");
                    report.AppendLine("✅ يمكنك الآن إرسال الرسائل للطلاب.");
                }
                else
                {
                    report.AppendLine($"❌ **فشل الاتصال**");
                    report.AppendLine($"⚠️ الخطأ: {message}\n");
                    
                    report.AppendLine("═══════════════════════════════════════");
                    report.AppendLine("       🔧 اقتراحات لحل المشكلة");
                    report.AppendLine("═══════════════════════════════════════");
                    
                    if (message.Contains("401") || message.Contains("403") || message.Contains("الصلاحيات"))
                    {
                        report.AppendLine("🔑 **المشكلة**: API Key غير صحيح");
                        report.AppendLine("   ✓ تأكد من API Key في إعدادات Evolution");
                        report.AppendLine("   ✓ جرب إنشاء API Key جديد");
                    }
                    else if (message.Contains("404") || message.Contains("Instance"))
                    {
                        report.AppendLine("📱 **المشكلة**: Instance غير موجود");
                        report.AppendLine("   ✓ تأكد من Instance Name صحيح");
                        report.AppendLine("   ✓ افتح Evolution Dashboard وتحقق من الاسم");
                    }
                    else if (message.Contains("غير متصل") || message.Contains("Connection") || message.Contains("Timeout"))
                    {
                        report.AppendLine("🌐 **المشكلة**: Evolution Server غير شغال");
                        report.AppendLine("   ✓ تأكد إن السيرفر شغال (http://localhost:8080)");
                        report.AppendLine("   ✓ جرب فتح الرابط في Chrome للتأكد");
                        report.AppendLine("   ✓ شغّل Evolution API إذا كان متوقف");
                    }
                    else
                    {
                        report.AppendLine("❓ **خطأ غير معروف**");
                        report.AppendLine("   ✓ تأكد من جميع الإعدادات");
                        report.AppendLine("   ✓ راجع سجل الأخطاء (Logs)");
                        report.AppendLine("   ✓ اتصل بالدعم الفني");
                    }
                }
            }

            IsBusy = false;
            _dialogService.ShowInfo(report.ToString());
        }
        catch (Exception ex)
        {
            IsBusy = false;
            report.AppendLine($"\n\n❌ **خطأ فادح أثناء الفحص:**");
            report.AppendLine($"   {ex.Message}");
            _dialogService.ShowError(report.ToString());
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task SaveConfig()
    {
        if (CurrentConfig != null)
        {
            using var context = _contextFactory();
            context.PrintingConfigs.Update(CurrentConfig);
            await context.SaveChangesAsync();
            _dialogService.ShowInfo("تم حفظ إعدادات الطباعة.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageUsersOps))]
    public async Task AddUser()
    {
        if (string.IsNullOrWhiteSpace(NewUsername) || string.IsNullOrWhiteSpace(NewPassword))
        {
            _dialogService.ShowWarning("يرجى إكمال بيانات المستخدم الجديد.");
            return;
        }

        // Note: Permissions are managed by UI presets (OnNewRoleChanged) 
        // ensuring what is visible on screen matches the saved state.


        // Check locally if username exists to give fast feedback, though service also checks.
        using (var context = _contextFactory())
        {
            var existingUser = await context.Users
                .FirstOrDefaultAsync(u => u.Username == NewUsername && u.BranchId == _globalState.CurrentBranchId);
            
            if (existingUser != null)
            {
                _dialogService.ShowWarning("اسم المستخدم هذا موجود بالفعل.");
                return;
            }
        }

        var user = new User
        {
            Username = NewUsername,
            Role = NewRole,
            BranchId = SelectedBranchForNewUser?.Id ?? _globalState.CurrentBranchId ?? 0,
            CanManageStudents = CanManageStudents,
            CanManageCourses = CanManageCourses,
            CanManageEnrollments = CanManageEnrollments,
            CanManagePayments = CanManagePayments,
            CanViewReports = CanViewReports,
            CanViewFinancialReports = CanViewFinancialReports,
            CanManageSettings = CanManageSettings,
            CanManageUsers = CanManageUsersPermission,
            CanViewActivityLog = CanViewActivityLogPermission,
            CanManageCash = CanManageCash,
            CanManageMessageTemplates = CanManageMessageTemplatesPermission
        };

        var result = await _userService.AddUserAsync(user, NewPassword);
        
        if (result.Success)
        {
            await LoadData(); // LoadData handles its own context
            
            // Reset fields
            NewUsername = string.Empty;
            NewPassword = string.Empty;
            NewRole = UserRole.Staff;
            
            // Fix: Reset permissions to default to prevent carry-over confusion
            CanManageStudents = true;
            CanManageCourses = false;
            CanManageEnrollments = true;
            CanManagePayments = true;
            CanViewReports = false;
            CanViewFinancialReports = false;
            CanManageSettings = false;
            CanManageUsersPermission = false;
            CanViewActivityLogPermission = false;
            CanManageCash = true;
            CanManageMessageTemplatesPermission = false;
            
            _dialogService.ShowInfo("تم إضافة المستخدم بنجاح.");
        }
        else
        {
            _dialogService.ShowError(result.Message);
        }
    }

    [ObservableProperty]
    private string _newBranchName = string.Empty;

    [RelayCommand(CanExecute = nameof(CanManageUsersOps))]
    public void DeleteUser(User user)
    {
        if (user == null) return;
        
        if (user.Id == _globalState.CurrentUser?.Id)
        {
            _dialogService.ShowError("لا يمكنك حذف حسابك الخاص.");
            return;
        }

        var confirm = System.Windows.MessageBox.Show($"هل أنت متأكد من حذف المستخدم ({user.Username})؟", "تأكيد الحذف", 
            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);

        if (confirm != System.Windows.MessageBoxResult.Yes) return;

        // Show Admin Password Confirmation Dialog
        Action onConfirmed = async () => 
        {
            var result = await _userService.DeleteUserAsync(user.Id, "Admin Deletion (Verified)");
            if (result.Success)
            {
                BranchUsers.Remove(user);
                _dialogService.ShowInfo(result.Message);
            }
            else
            {
                _dialogService.ShowError(result.Message);
            }
        };

        var vm = _confirmAdminPasswordFactory(onConfirmed);
        var dialog = new Views.ConfirmAdminPasswordDialog { DataContext = vm };
        vm.CloseAction = () => dialog.Close();
        dialog.ShowDialog();
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task AddBranch()
    {
        if (string.IsNullOrWhiteSpace(NewBranchName)) return;

        using var context = _contextFactory();

        // 1. Create the Branch
        var branch = new Branch 
        { 
            Name = NewBranchName, 
            Code = NewBranchName.Length >= 3 ? NewBranchName.Substring(0, 3).ToUpper() : NewBranchName.ToUpper() 
        };
        context.Branches.Add(branch);
        await context.SaveChangesAsync();

        // 3. Create Default Config for New Branch
        var config = new PrintingConfig { BranchId = branch.Id, HeaderText = "مركز البيان - " + NewBranchName };
        context.PrintingConfigs.Add(config);
        
        await context.SaveChangesAsync();

        System.Windows.MessageBox.Show($"تم إضافة فرع '{NewBranchName}' بنجاح.", "تمت الإضافة");

        // 4. Logout (Redirect to Login) as requested
        WeakReferenceMessenger.Default.Send(new LogoutMessage());
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public void DeleteBranch(Branch branch)
    {
        if (branch == null) return;

        if (branch.Id == _globalState.CurrentBranchId)
        {
            _dialogService.ShowError("لا يمكنك حذف الفرع الذي تعمل عليه حالياً. يرجى التبديل لفرع آخر أو تسجيل الدخول بفرع مختلف.");
            return;
        }

        // 1. Double Confirmation
        var warning = System.Windows.MessageBox.Show(
            $"تحذير خطير جداً:\nسيتم حذف الفرع '{branch.Name}' وجميع بياناته (الطلاب، الموظفين، المدفوعات، الكورسات) نهائياً.\nهذه العملية لا يمكن التراجع عنها.\n\nهل أنت متأكد تماماً؟",
            "تأكيد الحذف النهائي للفرع",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Error);

        if (warning != System.Windows.MessageBoxResult.Yes) return;

        // 2. Admin Password Confirmation
        Action onConfirmed = async () =>
        {
            IsBusy = true;
            try
            {
                var result = await _maintenanceService.DeleteBranchPermanentlyAsync(branch.Id);

                IsBusy = false;

                if (result.Success)
                {
                    _dialogService.ShowInfo(result.Message);
                    await LoadData(); // Refresh branch list
                }
                else
                {
                    _dialogService.ShowError(result.Message);
                }
            }
            catch (Exception ex)
            {
                IsBusy = false;
                _dialogService.ShowError($"حدث خطأ: {ex.Message}");
            }
        };

        var vm = _confirmAdminPasswordFactory(onConfirmed);
        var dialog = new Views.ConfirmAdminPasswordDialog { DataContext = vm };
        vm.CloseAction = () => dialog.Close();
        dialog.ShowDialog();
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task BackupData()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var result = await _maintenanceService.BackupDatabaseAsync();
            
            if (result.Success)
            {
                System.Windows.MessageBox.Show(result.Message, "نجح", 
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(result.Message, "خطأ", 
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task ValidateBackupIntegrity()
    {
        if (IsBusy) return;

        var openFileDialog = new OpenFileDialog
        {
            Filter = "SQL Server Backup (*.bak)|*.bak|All Files (*.*)|*.*",
            Title = "اختر ملف النسخة الاحتياطية للفحص"
        };

        if (openFileDialog.ShowDialog() != true)
            return;

        IsBusy = true;
        try
        {
            var result = await _maintenanceService.ValidateBackupIntegrityAsync(openFileDialog.FileName);
            if (result.Success)
            {
                System.Windows.MessageBox.Show(result.Message, "نجح",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(result.Message, "خطأ",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task TestRestoreSimulation()
    {
        if (IsBusy) return;

        var openFileDialog = new OpenFileDialog
        {
            Filter = "SQL Server Backup (*.bak)|*.bak|All Files (*.*)|*.*",
            Title = "اختر ملف النسخة الاحتياطية لاختبار محاكاة الاستعادة"
        };

        if (openFileDialog.ShowDialog() != true)
            return;

        IsBusy = true;
        try
        {
            var result = await _maintenanceService.TestRestoreAsync(openFileDialog.FileName);
            if (result.Success)
            {
                System.Windows.MessageBox.Show(result.Message, "نجح",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            else
            {
                System.Windows.MessageBox.Show(result.Message, "خطأ",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task RestoreData()
    {
        if (IsBusy) return;
        IsBusy = true;
        var result = await _maintenanceService.RestoreDatabaseAsync();
        
        if (result.Success)
        {
            // CRITICAL: Restart is MANDATORY after DB restore to prevent connection issues
            System.Windows.MessageBox.Show(
                $"{result.Message}\n\n⚠️ هام جداً:\nسيتم إعادة تشغيل البرنامج الآن تلقائياً لتفعيل التغييرات.\n\n(سيتم الإغلاق خلال ثانيتين...)", 
                "تمت الاستعادة بنجاح - إعادة التشغيل إجبارية", 
                System.Windows.MessageBoxButton.OK, 
                System.Windows.MessageBoxImage.Warning);
            
            // Give user time to read the message (2 seconds)
            await Task.Delay(2000);
            
            // Force restart
            var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            
            if (!string.IsNullOrEmpty(exePath))
            {
                // Start new instance BEFORE shutdown to ensure smooth transition
                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = true,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(exePath) ?? string.Empty
                };
                
                System.Diagnostics.Process.Start(startInfo);
                
                // Delay slightly to let new process start
                await Task.Delay(500);
            }
            
            // Shutdown current instance
            System.Windows.Application.Current.Shutdown();
        }
        else
        {
            IsBusy = false;
            System.Windows.MessageBox.Show(result.Message, "خطأ", 
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task ImportSqlScript()
    {
        var openFileDialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "SQL Script (*.sql)|*.sql|All Files (*.*)|*.*",
            Title = "اختر ملف السكربت (Data Only Script)"
        };

        if (openFileDialog.ShowDialog() == true)
        {
             IsBusy = true;
             try
             {
                 var result = await _maintenanceService.ExecuteSqlScriptAsync(openFileDialog.FileName);
                 IsBusy = false;
                 
                 if (result.Success)
                 {
                     _dialogService.ShowInfo(result.Message);
                 }
                 else
                 {
                     _dialogService.ShowError(result.Message);
                 }
             }
             catch (Exception ex)
             {
                 IsBusy = false;
                 _dialogService.ShowError($"Failed: {ex.Message}");
             }
        }
    }

    [ObservableProperty]
    private string _oldAdminPassword = string.Empty;
    [ObservableProperty]
    private string _newAdminPassword = string.Empty;

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public async Task ChangeAdminPassword()
    {
        if (_globalState.CurrentUser == null) return;
        
        if (string.IsNullOrWhiteSpace(OldAdminPassword) || string.IsNullOrWhiteSpace(NewAdminPassword))
        {
            _dialogService.ShowWarning("يرجى إدخال كلمة المرور الحالية والجديدة.");
            return;
        }

        // 1. Verify Old Password
        /* Note: UserService.ChangePasswordAsync doesn't verify logic for "Reset" vs "Change".
           Since this is a self-change, we MUST verify locally or add verify method.
           Safe implementation: Verify current hash. */
        bool isOldValid = BCrypt.Net.BCrypt.Verify(OldAdminPassword, _globalState.CurrentUser.PasswordHash);
        if (!isOldValid)
        {
             _dialogService.ShowError("كلمة المرور الحالية غير صحيحة.");
             return;
        }

        // 2. Change to New Password
        // Note: ChangePasswordAsync signature is (userId, newPassword, reason)
        var result = await _userService.ChangePasswordAsync(_globalState.CurrentUser.Id, NewAdminPassword, "User Self-Change");
        
        if (result.Success)
        {
            // Update local state hash to prevent old pass working until refresh
            _globalState.CurrentUser.PasswordHash = BCrypt.Net.BCrypt.HashPassword(NewAdminPassword);
            
            _dialogService.ShowInfo("تم تغيير كلمة المرور بنجاح.");
            OldAdminPassword = string.Empty;
            NewAdminPassword = string.Empty;
        }
        else
        {
            _dialogService.ShowError(result.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageSettingsOps))]
    public void FactoryReset()
    {
        // 1. Initial Warning
        var result = System.Windows.MessageBox.Show(
            "تحذير خطير جداً:\nسيتم حذف جميع بيانات الطلاب، الاشتراكات، المدفوعات، والخزنة لهذا الفرع نهائياً.\nلن يتم حذف المستخدمين أو الإعدادات.\n\nهل أنت متأكد تماماً من رغبتك في المتابعة؟", 
            "تأكيد استعادة ضبط المصنع", 
            System.Windows.MessageBoxButton.YesNo, 
            System.Windows.MessageBoxImage.Warning);

        if (result != System.Windows.MessageBoxResult.Yes) return;

        // 2. Admin Password Confirmation
        Action onConfirmed = async () => 
        {
             IsBusy = true;
             try
             {
                 var resetResult = await _maintenanceService.ResetFactoryDataAsync(_globalState.CurrentUser?.BranchId ?? 0);
                 
                 IsBusy = false;
                 
                 if (resetResult.Success)
                 {
                     System.Windows.MessageBox.Show(resetResult.Message, "تمت العملية بنجاح", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                     await LoadData(); // Refresh checks
                     WeakReferenceMessenger.Default.Send(new LogoutMessage()); // Logout for safety
                 }
                 else
                 {
                     _dialogService.ShowError(resetResult.Message);
                 }
             }
             catch (Exception ex)
             {
                 IsBusy = false;
                 _dialogService.ShowError($"حدث خطأ: {ex.Message}");
             }
        };

        var vm = _confirmAdminPasswordFactory(onConfirmed);
        var dialog = new Views.ConfirmAdminPasswordDialog { DataContext = vm };
        vm.CloseAction = () => dialog.Close();
        dialog.ShowDialog();
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task RepairInstallments()
    {
        var result = System.Windows.MessageBox.Show(
            "تحذير: هذه الأداة ستعيد حساب جميع الأقساط في قاعدة البيانات.\nيُنصح بشدة بعمل نسخة احتياطية قبل المتابعة!\n\nهل تريد المتابعة?", 
            "تأكيد إصلاح الأقساط", 
            System.Windows.MessageBoxButton.YesNo, 
            System.Windows.MessageBoxImage.Warning);

        if (result != System.Windows.MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            var (success, message, fixedCount) = await _maintenanceService.RepairAllInstallmentsAsync();
            
            IsBusy = false;
            
            if (success)
            {
                _dialogService.ShowInfo($"{message}\n\nيُرجى إغلاق البرنامج وإعادة فتحه لرؤية التغييرات.");
            }
            else
            {
                _dialogService.ShowError(message);
            }
        }
        catch (Exception ex)
        {
            IsBusy = false;
            _dialogService.ShowError($"حدث خطأ: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanAdminOps))]
    public async Task SetupData()
    {
        var result = System.Windows.MessageBox.Show(
            "تحذير هام جداً:\nهذا الزر سيقوم بمسح جميع بيانات الطلاب الحالية واستبدالها بالبيانات الأساسية من ملفات الإكسيل.\n\nهل أنت متأكد؟", 
            "تأكيد التهيئة", 
            System.Windows.MessageBoxButton.YesNo, 
            System.Windows.MessageBoxImage.Stop);

        if (result != System.Windows.MessageBoxResult.Yes) return;

        IsBusy = true;
        try
        {
            // 1. Wipe
            var wipeRes = await _maintenanceService.WipeAllDataAsync();
            if (!wipeRes.Success)
            {
                 _dialogService.ShowError(wipeRes.Message);
                 IsBusy = false;
                 return;
            }

            // 2. Import
            var importRes = await _maintenanceService.ImportActualDataAsync();
            
            IsBusy = false;
            
            if (importRes.Success)
            {
                _dialogService.ShowInfo(importRes.Message + "\nتمت تهيئة النظام بالبيانات الجديدة.");
            }
            else
            {
                _dialogService.ShowError(importRes.Message);
            }
        }
        catch (Exception ex)
        {
            IsBusy = false;
            _dialogService.ShowError($"حدث خطأ: {ex.Message}");
        }
    }
}
