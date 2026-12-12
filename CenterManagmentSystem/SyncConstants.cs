namespace CenterManagmentSystem;

/// <summary>
/// P2-1: Centralized sync-related constants to eliminate magic numbers.
/// </summary>
public static class SyncConstants
{
    /// <summary>
    /// Maximum number of retry attempts before a SyncQueueItem is considered permanently failed.
    /// </summary>
    public const int MaxSyncRetryCount = 3;
}
