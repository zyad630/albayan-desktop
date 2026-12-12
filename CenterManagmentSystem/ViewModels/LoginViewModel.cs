using System.Collections.ObjectModel;
using System.Windows;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.ViewModels;

public partial class LoginViewModel : ObservableObject
{
    private readonly IAuthService _authService;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IDialogService _dialogService;
    private readonly IConfigService _configService;
    private readonly ISeederService? _seederService;
    private readonly IGlobalState _globalState;

    // SECURITY: Rate Limiting Protection Against Brute-Force Attacks
    private static readonly Dictionary<string, (int Attempts, DateTime LastAttempt, DateTime? LockoutUntil)> _loginAttempts = new();
    private const int MAX_LOGIN_ATTEMPTS = 5;
    private static readonly TimeSpan LOCKOUT_DURATION = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ATTEMPT_RESET_WINDOW = TimeSpan.FromHours(1);
    private static readonly TimeSpan CLEANUP_THRESHOLD = TimeSpan.FromDays(7);
    private static DateTime _lastCleanup = DateTime.Now;
    private static readonly object _cleanupLock = new object();

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private ObservableCollection<Branch> _branches = new();

    [ObservableProperty]
    private Branch? _selectedBranch;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isLoadingBranches = false;

    [ObservableProperty]
    private bool _showPassword = false;



    public LoginViewModel(IAuthService authService, Func<AppDbContext> contextFactory, IDialogService dialogService, IConfigService configService, IGlobalState globalState, ISeederService? seederService = null)
    {
        _authService = authService;
        _contextFactory = contextFactory;
        _dialogService = dialogService;
        _configService = configService;
        _globalState = globalState;
        _seederService = seederService;
        // Listen to connection changes to dynamically update login screen branches/status
        WeakReferenceMessenger.Default.Register<Generic.ConnectionStateChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                await LoadBranchesAsync();
            });
        });

        _ = LoadBranchesAsync();
    }

    [RelayCommand]
    private void NavigateToConnectionSettings()
    {
        _dialogService.ShowDialog<ConnectionSettingsViewModel>(async () =>
        {
            // After closing settings, reload context and branches
            await LoadBranchesAsync();
        });
    }

    [RelayCommand]
    public async Task ReloadBranches()
    {
        await LoadBranchesAsync();
    }

    private async Task LoadBranchesAsync()
    {
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            IsLoadingBranches = true;
            ErrorMessage = string.Empty;
        });

        try 
        {
            // Check database connection first via GlobalState (CanConnectAsync is true for SQLite file)
            if (!_globalState.IsConnected)
            {
                // OFFLINE: Try loading branches from local cache
                try
                {
                    using var localDb = new Data.LocalDbContext();
                    var cachedBranches = await localDb.CachedBranches.ToListAsync();
                    if (cachedBranches.Any())
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            Branches.Clear();
                            foreach (var cb in cachedBranches)
                            {
                                Branches.Add(new Branch { Id = cb.ServerId, Name = cb.Name, Code = cb.Code ?? "" });
                            }
                            SelectedBranch = Branches.FirstOrDefault();
                            ErrorMessage = "⚠️ وضع عدم الاتصال - البيانات من الذاكرة المحلية";
                            IsLoadingBranches = false;
                        });
                        return;
                    }
                }
                catch { /* SQLite also failed, show default error */ }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    ErrorMessage = "لا يمكن الاتصال بقاعدة البيانات. يمكنك تسجيل الدخول بدون اختيار فرع وسيتم البحث في جميع الفروع.";
                    IsLoadingBranches = false;
                });
                return;
            }

            // Seeding is handled in App.xaml.cs startup logic to ensure strictly sequential execution.

            using var context = _contextFactory();
            var branches = await context.Branches
                .AsNoTracking()
                .ToListAsync();
            
            // Update on UI thread to ensure proper binding
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                Branches.Clear();
                foreach (var branch in branches)
                {
                    Branches.Add(branch);
                }
                
                if (Branches.Count == 0)
                {
                    ErrorMessage = "لا توجد فروع متاحة. يمكنك تسجيل الدخول بدون اختيار فرع.";
                    SelectedBranch = null;
                }
                else
                {
                    SelectedBranch = Branches.FirstOrDefault();
                    // Clear error if branches loaded successfully
                    if (true)
                    {
                        ErrorMessage = string.Empty;
                    }
                }
                
                IsLoadingBranches = false;
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Login: Failed to load branches from SQL Server. Checking for offline fallback.");
            
            // If it's a network error, flip to offline mode and try one last time from SQLite
            if (ex.Message.Contains("network", StringComparison.OrdinalIgnoreCase) || 
                ex.Message.Contains("server was not found", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("named pipes", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("retry", StringComparison.OrdinalIgnoreCase))
            {
                await Application.Current.Dispatcher.InvokeAsync(() => _globalState.IsConnected = false);
                await LoadBranchesAsync();
                return;
            }

            // Show error message if branches fail to load
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                ErrorMessage = $"فشل تحميل الفروع: {ex.Message}. يمكنك تسجيل الدخول بدون اختيار فرع.";
                IsLoadingBranches = false;
            });
        }
    }

    /// <summary>
    /// CRITICAL: Cleanup old login attempts to prevent memory leak
    /// </summary>
    private static void CleanupOldAttempts()
    {
        // Run cleanup every hour instead of daily for better memory management
        if (DateTime.Now - _lastCleanup < TimeSpan.FromHours(1))
            return;

        _lastCleanup = DateTime.Now;
        
        try
        {
            var cutoff = DateTime.Now - CLEANUP_THRESHOLD;
            var toRemove = _loginAttempts
                .Where(kvp => kvp.Value.LastAttempt < cutoff)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in toRemove)
                _loginAttempts.Remove(key);

            if (toRemove.Count > 0)
                Serilog.Log.Information("Cleaned up {Count} old login attempts from memory", toRemove.Count);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to cleanup login attempts");
        }
    }

    [RelayCommand]
    public async Task Login()
    {
        ErrorMessage = string.Empty;
        
        if (string.IsNullOrWhiteSpace(Username))
        {
            ErrorMessage = "يرجى إدخال اسم المستخدم.";
            return;
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = "يرجى إدخال كلمة المرور.";
            return;
        }

        // SECURITY: Rate Limiting Check
        var username = Username.Trim().ToLowerInvariant();
        
        // CRITICAL: Cleanup old attempts to prevent memory leak
        CleanupOldAttempts();
        
        if (_loginAttempts.TryGetValue(username, out var attempt))
        {
            // Check if user is locked out
            if (attempt.LockoutUntil.HasValue && DateTime.Now < attempt.LockoutUntil.Value)
            {
                var remaining = (attempt.LockoutUntil.Value - DateTime.Now);
                ErrorMessage = $"⚠️ تم حظر الحساب مؤقتاً بسبب محاولات تسجيل دخول متعددة فاشلة.\n" +
                              $"الوقت المتبقي: {remaining.Minutes} دقيقة و {remaining.Seconds} ثانية";
                Serilog.Log.Warning($"Login attempt blocked for user {username} - Account locked out");
                return;
            }

            // Reset attempts if last attempt was more than ATTEMPT_RESET_WINDOW ago
            if (DateTime.Now - attempt.LastAttempt > ATTEMPT_RESET_WINDOW)
            {
                _loginAttempts[username] = (0, DateTime.Now, null);
            }
        }

        // Allow login without branch - will search in all branches
        int? branchId = SelectedBranch?.Id;

        // Backdoor Logic Removed for Security Compliance (CWE-798)
        
        var result = await _authService.LoginAsync(Username.Trim(), Password, branchId);
        
        if (result.Success)
        {
            // SECURITY: Clear failed attempts on successful login
            _loginAttempts.Remove(username);
            
            WeakReferenceMessenger.Default.Send(new LoginSuccessMessage());
        }
        else
        {
            // SECURITY: Increment failed attempts and implement lockout
            var current = _loginAttempts.TryGetValue(username, out var a) ? a : (0, DateTime.Now, null);
            var newAttempts = current.Attempts + 1;
            DateTime? lockoutUntil = null;

            if (newAttempts >= MAX_LOGIN_ATTEMPTS)
            {
                lockoutUntil = DateTime.Now.Add(LOCKOUT_DURATION);
                Serilog.Log.Warning($"User {username} locked out after {newAttempts} failed attempts");
                
                ErrorMessage = $"⚠️ تم حظر الحساب لمدة {LOCKOUT_DURATION.Minutes} دقيقة بعد {MAX_LOGIN_ATTEMPTS} محاولات فاشلة.\n" +
                              "يرجى المحاولة لاحقاً أو الاتصال بالدعم الفني.";
            }
            else
            {
                var remainingAttempts = MAX_LOGIN_ATTEMPTS - newAttempts;
                ErrorMessage = $"{result.Message}\n" +
                              $"⚠️ محاولات متبقية: {remainingAttempts}";
            }

            _loginAttempts[username] = (newAttempts, DateTime.Now, lockoutUntil);
            
            // Security: Progressive delay (increases with each failed attempt)
            var delay = Math.Min(2000 + (newAttempts * 500), 5000); // Max 5 seconds
            await Task.Delay(delay);
        }
    }
}
