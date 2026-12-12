using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace CenterManagmentSystem.Services;

public interface IRefreshService
{
    void StartAutoRefresh(Action refreshAction, int intervalSeconds = 30);
    void StartAutoRefresh(Func<Task> refreshAction, int intervalSeconds = 30);
    void StopAutoRefresh();
    void ManualRefresh(Action refreshAction);
}

public class RefreshService : IRefreshService
{
    private DispatcherTimer? _timer;
    private Action? _currentRefreshAction;
    private Func<Task>? _currentRefreshActionAsync;
    private bool _isRefreshing;

    public void StartAutoRefresh(Action refreshAction, int intervalSeconds = 30)
    {
        StopAutoRefresh(); // Stop any existing timer
        
        _currentRefreshAction = refreshAction;
        _currentRefreshActionAsync = null;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(intervalSeconds)
        };
        
        _timer.Tick += (s, e) => refreshAction?.Invoke();
        _timer.Start();
    }

    public void StartAutoRefresh(Func<Task> refreshAction, int intervalSeconds = 30)
    {
        StopAutoRefresh();

        _currentRefreshAction = null;
        _currentRefreshActionAsync = refreshAction;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(intervalSeconds)
        };

        _timer.Tick += async (s, e) =>
        {
            if (_isRefreshing || _currentRefreshActionAsync == null) return;
            _isRefreshing = true;
            try
            {
                await _currentRefreshActionAsync();
            }
            finally
            {
                _isRefreshing = false;
            }
        };

        _timer.Start();
    }

    public void StopAutoRefresh()
    {
        if (_timer != null)
        {
            _timer.Stop();
            _timer = null;
        }
        _currentRefreshAction = null;
        _currentRefreshActionAsync = null;
        _isRefreshing = false;
    }

    public void ManualRefresh(Action refreshAction)
    {
        refreshAction?.Invoke();
    }
}

