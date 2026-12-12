namespace CenterManagmentSystem.Services;

public interface IConnectionMonitorService
{
    void StartMonitoring();
    void StopMonitoring();
}

/// <summary>
/// Monitors the SQL Server connection every 5 seconds on a background ThreadPool thread.
/// When the connection is lost it immediately flips <see cref="IGlobalState.IsConnected"/> to
/// false so every subsequent DbContext factory call switches to SQLite.
/// When the connection is restored it first drains the sync queue, then marks the app online.
/// </summary>
public class ConnectionMonitorService : IConnectionMonitorService
{
    private readonly IConfigService _configService;
    private readonly IGlobalState _globalState;
    private readonly System.IServiceProvider _serviceProvider;

    // Use System.Timers.Timer so the Elapsed callback runs on a ThreadPool thread,
    // which means SQL connection checks never block the WPF Dispatcher.
    private readonly System.Timers.Timer _timer;

    // Interlock flag: only one check runs at a time.
    private int _isChecking;

    // Debounce: prevent flooding the user with offline popups.
    private DateTime _lastOfflineNotification = DateTime.MinValue;

    public ConnectionMonitorService(IConfigService configService, IGlobalState globalState, System.IServiceProvider serviceProvider)
    {
        _configService = configService;
        _globalState = globalState;
        _serviceProvider = serviceProvider;

        _timer = new System.Timers.Timer(2000); // 2-second interval
        _timer.AutoReset = true;
        _timer.Elapsed += Timer_Elapsed;
    }

    public void StartMonitoring()
    {
        _timer.Start();
        // Run an immediate background check so we know the status right away.
        _ = Task.Run(CheckConnectionAsync);
    }

    public void StopMonitoring()
    {
        _timer.Stop();
    }

    // ── Timer callback (ThreadPool thread) ────────────────────────────────────────────

    private void Timer_Elapsed(object? sender, System.Timers.ElapsedEventArgs e)
    {
        // Skip if a previous check is still running.
        if (Interlocked.Exchange(ref _isChecking, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            try   { await CheckConnectionAsync(); }
            finally { Interlocked.Exchange(ref _isChecking, 0); }
        });
    }

    // ── Core check logic ──────────────────────────────────────────────────────────────

    private async Task CheckConnectionAsync()
    {
        bool isConnected;
        try
        {
            // Short 1-second timeout: we need a fast verdict, not a long wait.
            isConnected = await _configService.ValidateConnectionAsync(timeoutSeconds: 1);
        }
        catch
        {
            isConnected = false;
        }

        // No state change – nothing to do.
        if (_globalState.IsConnected == isConnected) return;

        bool justWentOffline = _globalState.IsConnected && !isConnected;
        bool justCameOnline  = !_globalState.IsConnected && isConnected;

        if (justWentOffline)
        {
            Serilog.Log.Warning("ConnectionMonitor: Connection lost - switching to offline mode (soft reset).");
            
            // Immediately flip to offline so all new DbContext calls use SQLite
            await SetConnectedAsync(false);

            // Debounce notifications: show at most once per 30 seconds
            if ((DateTime.Now - _lastOfflineNotification).TotalSeconds > 30)
            {
                _lastOfflineNotification = DateTime.Now;
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    System.Windows.MessageBox.Show(
                        "فُقد الاتصال بقاعدة البيانات الرئيسية.\nتم التحويل تلقائياً إلى وضع العمل بدون اتصال (Offline Mode).\nسيتم استعادة الاتصال تلقائياً عند عودة الشبكة.",
                        "انقطاع الاتصال بالشبكة",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.OK,
                        System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
                });
            }
        }
        else if (justCameOnline)
        {
            Serilog.Log.Information("ConnectionMonitor: Connection restored - starting background sync.");
            
            // Set global state so new DbContexts use SQL Server
            await SetConnectedAsync(true);

            // Trigger sync in the background without blocking or restarting
            _ = Task.Run(async () =>
            {
                try
                {
                    var syncEngine = _serviceProvider.GetService(typeof(ISyncEngineService)) as ISyncEngineService;
                    if (syncEngine != null)
                    {
                        Serilog.Log.Information("ConnectionMonitor: Triggering SyncEngine.ProcessSyncQueueAsync");
                        await syncEngine.ProcessSyncQueueAsync();
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "ConnectionMonitor: Failed to trigger background sync after reconnection.");
                }
            });
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Sets <see cref="IGlobalState.IsConnected"/> on the WPF UI thread (if needed).
    /// PropertyChanged notifications from ObservableObject must be raised on the UI thread
    /// for WPF bindings to update safely.
    /// </summary>
    private async Task SetConnectedAsync(bool value)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            await dispatcher.InvokeAsync(() => _globalState.IsConnected = value);
        else
            _globalState.IsConnected = value;
    }

    /// <summary>
    /// Fires a fire-and-forget notification on the UI thread WITHOUT using a blocking MessageBox.
    /// The Banner / status bar in the UI already reacts to IsConnected via data binding, so
    /// all we do here is log. Add a toast library call here if you want a visual popup.
    /// </summary>
    private void NotifyUserOffline()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.InvokeAsync(() =>
        {
            // The banner at the top of MainWindow already shows "وضع عدم الاتصال"
            // via IsConnected binding – no extra MessageBox needed.
            Serilog.Log.Information("ConnectionMonitor: Offline banner shown to user.");
        });
    }
}
