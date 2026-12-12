using System;
using System.Threading.Tasks;
using System.Windows;
using Velopack;
using Velopack.Sources;
using Serilog;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.Services;

public interface IAutoUpdateService
{
    Task StartMonitoringAsync();
    Task<bool> CheckAndApplyUpdatesAsync(bool silent = true);
}

public class AutoUpdateService : IAutoUpdateService
{
    private readonly IConfigService _config;
    private readonly IDialogService _dialogService;
    private bool _isChecking;

    public AutoUpdateService(IConfigService config, IDialogService dialogService)
    {
        _config = config;
        _dialogService = dialogService;
    }

    public Task StartMonitoringAsync()
    {
        if (!_config.Settings.EnableAutoUpdate) return Task.CompletedTask;

        // Run check after startup has completed
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10)); // Delay to not slow down UI launch
            await CheckAndApplyUpdatesAsync(silent: true);
        });

        return Task.CompletedTask;
    }

    public async Task<bool> CheckAndApplyUpdatesAsync(bool silent = true)
    {
        if (_isChecking) return false;

        if (!_config.ValidateConnection(out _))
        {
            if (!silent) _dialogService.ShowError("لا يمكن فحص التحديثات بدون اتصال بالسيرفر.");
            return false;
        }
        
        var updateUrl = _config.Settings.UpdateUrl;
        if (string.IsNullOrWhiteSpace(updateUrl))
        {
            if (!silent) _dialogService.ShowError("لم يتم تحديد عنوان سيرفر التحديثات في الإعدادات.");
            return false;
        }

        _isChecking = true;
        try
        {
            Log.Information("Velopack: Checking for updates at {Url}...", updateUrl);
            
            // Build the update manager with SimpleWebSource (handles directory listing or raw HTTP server containing package files)
            var mgr = new UpdateManager(new SimpleWebSource(updateUrl));
            
            var newVersion = await mgr.CheckForUpdatesAsync();
            if (newVersion == null)
            {
                Log.Information("Velopack: No updates found. Application is up to date.");
                if (!silent) _dialogService.ShowInfo("تطبيقك محدث بالفعل! لا توجد تحديثات جديدة.");
                return false;
            }

            Log.Information("Velopack: New version found: {Version}. Downloading...", newVersion.TargetFullRelease.Version);
            
            // Download the update package
            await mgr.DownloadUpdatesAsync(newVersion);
            Log.Information("Velopack: Download complete. Queuing update to apply on exit.");

            // Always wait for exit to apply updates in silent mode, to prevent blocking the user
            mgr.WaitExitThenApplyUpdates(newVersion);

            if (silent)
            {
                // Send non-blocking Snackbar message
                WeakReferenceMessenger.Default.Send(
                    new SnackbarMessage(
                        $"تم تحميل التحديث ({newVersion.TargetFullRelease.Version})، سيتم تثبيته عند إغلاق النظام.", 
                        "📦", 
                        6000));
            }
            else
            {
                // If it was a manual check triggered by the user from settings
                var message = $"تم تحميل تحديث جديد (الإصدار {newVersion.TargetFullRelease.Version}).\nهل تريد إعادة تشغيل البرنامج الآن لتثبيته؟\n(إذا اخترت 'لا' سيتم التثبيت عند الإغلاق)";
                
                bool shouldRestart = false;
                Application.Current.Dispatcher.Invoke(() =>
                {
                    var result = MessageBox.Show(
                        message,
                        "تحديث جاهز",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information,
                        MessageBoxResult.Yes,
                        MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
                    shouldRestart = (result == MessageBoxResult.Yes);
                });

                if (shouldRestart)
                {
                    Log.Information("Velopack: Applying update and restarting...");
                    mgr.ApplyUpdatesAndRestart(newVersion);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Velopack: Failed to check or apply updates");
            if (!silent)
            {
                _dialogService.ShowError($"فشل فحص التحديثات: {ex.Message}");
            }
        }
        finally
        {
            _isChecking = false;
        }

        return false;
    }
}
