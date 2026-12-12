using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using System.Collections.ObjectModel;
using System.Windows;

namespace CenterManagmentSystem.ViewModels;

public partial class ActivityLogViewModel : ObservableObject
{
    private readonly IActivityLogService _logService;
    private readonly IRefreshService _refreshService;
    private readonly IConfigService _config;

    [ObservableProperty]
    private ObservableCollection<ActivityLog> _logs = new();

    [ObservableProperty]
    private ObservableCollection<AuditLog> _auditLogs = new();

    [ObservableProperty]
    private DateTime _startDate = DateTime.Today;

    [ObservableProperty]
    private DateTime _endDate = DateTime.Today;

    [ObservableProperty]
    private string _searchUser = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _showAudits = false;

    public ActivityLogViewModel(IActivityLogService logService, IRefreshService refreshService, IConfigService config)
    {
        _logService = logService;
        _refreshService = refreshService;
        _config = config;

        _refreshService.StartAutoRefresh(RefreshDataAsync, _config.Settings.AutoRefreshIntervalSeconds);

        _ = RefreshDataAsync();
    }

    [RelayCommand]
    public async Task RefreshDataAsync()
    {
        if (ShowAudits) await LoadAuditLogsAsync();
        else await LoadLogsAsync();
    }

    [RelayCommand]
    public async Task LoadAuditLogsAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var endOfDay = EndDate.Date.AddDays(1).AddTicks(-1);
            var logs = await _logService.GetAuditLogsAsync(StartDate, endOfDay, SearchUser, null, 200);
            AuditLogs = new ObservableCollection<AuditLog>(logs);
        }
        catch { }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    public async Task LoadLogsAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var endOfDay = EndDate.Date.AddDays(1).AddTicks(-1);
            var logs = await _logService.GetLogsAsync(StartDate, endOfDay, SearchUser, null, 200);
            Logs = new ObservableCollection<ActivityLog>(logs);
        }
        catch { }
        finally { IsLoading = false; }
    }

    partial void OnShowAuditsChanged(bool value) => _ = RefreshDataAsync();
    partial void OnStartDateChanged(DateTime value) => _ = RefreshDataAsync();
    partial void OnEndDateChanged(DateTime value) => _ = RefreshDataAsync();
    partial void OnSearchUserChanged(string value)
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        Task.Delay(300, token).ContinueWith(async t =>
        {
            if (t.IsCanceled) return;
            await Application.Current.Dispatcher.InvokeAsync(LoadLogsAsync);
        }, token);
    }

    private CancellationTokenSource? _searchCts;
}
