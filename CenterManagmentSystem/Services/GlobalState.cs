using CenterManagmentSystem.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.Services;

public interface IGlobalState
{
    User? CurrentUser { get; set; }
    int? CurrentBranchId { get; set; }
    Branch? CurrentBranch { get; set; }
    bool IsManager { get; }
    bool IsAdmin { get; }
    bool IsConnected { get; set; }
    bool IsSyncing { get; set; }
    int PendingSyncCount { get; set; }
    int FailedSyncCount { get; set; }
    IServiceProvider? ServiceProvider { get; set; }
    bool CanManageMessageTemplates { get; }
    bool IsLocalCacheStale { get; set; }
}

public partial class GlobalState : ObservableObject, IGlobalState
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentBranchId))]
    [NotifyPropertyChangedFor(nameof(CurrentBranch))]
    [NotifyPropertyChangedFor(nameof(IsManager))]
    [NotifyPropertyChangedFor(nameof(IsAdmin))]
    private User? _currentUser;

    [ObservableProperty]
    private Branch? _currentBranch;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isSyncing;

    [ObservableProperty]
    private int _pendingSyncCount;

    [ObservableProperty]
    private int _failedSyncCount;

    [ObservableProperty]
    private bool _isLocalCacheStale;

    public IServiceProvider? ServiceProvider { get; set; }

    partial void OnCurrentUserChanged(User? value)
    {
        // Default behavior: Set current branch to user's home branch
        if (value != null)
        {
            if (value.Role == UserRole.Admin && value.BranchId <= 0)
            {
                CurrentBranchId = null;
                return;
            }

            CurrentBranchId = value.BranchId > 0 ? value.BranchId : null;
        }
        else
        {
            CurrentBranchId = null;
        }
    }

    [ObservableProperty]
    private int? _currentBranchId;

    private bool _suppressBranchReentry;

    partial void OnCurrentBranchIdChanged(int? value)
    {
        if (_suppressBranchReentry) return;

        var user = CurrentUser;
        if (user == null) return;

        // Notify that branch has changed
        WeakReferenceMessenger.Default.Send(new BranchChangedMessage(value));

        // Non-admin users are strictly bound to their own branch.
        if (user.Role != UserRole.Admin)
        {
            if (value != user.BranchId)
            {
                try
                {
                    _suppressBranchReentry = true;
                    CurrentBranchId = user.BranchId;
                }
                finally
                {
                    _suppressBranchReentry = false;
                }
            }
        }
    }

    partial void OnIsConnectedChanged(bool value)
    {
        // Broadcast so Dashboard and all data-bound views know to reload
        // when we switch between Online (SQL Server) and Offline (SQLite) modes.
        WeakReferenceMessenger.Default.Send(new ConnectionStateChangedMessage(value));
    }

    public bool IsManager => CurrentUser?.Role == UserRole.Manager || CurrentUser?.Role == UserRole.Admin;
    public bool IsAdmin => CurrentUser?.Role == UserRole.Admin;
    public bool CanManageMessageTemplates => CurrentUser?.CanManageMessageTemplates == true || IsManager;
}
