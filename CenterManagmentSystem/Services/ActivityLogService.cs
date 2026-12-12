using System.Threading;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public class ActivityLogService : IActivityLogService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private static readonly SemaphoreSlim _logLock = new SemaphoreSlim(1, 1);

    public ActivityLogService(Func<AppDbContext> contextFactory, IGlobalState globalState)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
    }

    public async Task<IEnumerable<ActivityLog>> GetLogsAsync(DateTime start, DateTime end, string? username = null, string? action = null, int limit = 100)
    {
        using var context = _contextFactory();
        var query = context.ActivityLogs
            .AsNoTracking()
            .Include(l => l.User)
            .Where(l => l.Timestamp >= start && l.Timestamp <= end);

        if (!string.IsNullOrEmpty(username))
        {
            query = query.Where(l => l.User.Username.Contains(username));
        }

        if (!string.IsNullOrEmpty(action))
        {
            query = query.Where(l => l.Action.Contains(action));
        }

        // Apply Global Filter (Branch) - handled by DbContext Query Filter usually, but ensures safety
        if (_globalState.CurrentBranchId.HasValue)
        {
             query = query.Where(l => l.BranchId == _globalState.CurrentBranchId.Value);
        }

        return await query
            .OrderByDescending(l => l.Timestamp)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<IEnumerable<ActivityLog>> GetEntityLogsAsync(string entityType, string entityId, int limit = 50)
    {
        using var context = _contextFactory();
        return await context.ActivityLogs
            .AsNoTracking()
            .Include(l => l.User)
            .Where(l => l.EntityType == entityType && l.EntityId == entityId)
            .OrderByDescending(l => l.Timestamp)
            .Take(limit)
            .ToListAsync();
    }

    public async Task LogActionAsync(string action, string entityType, string entityId, string details, int? courseId = null)
    {
        if (_globalState.CurrentUser == null) return;

        await _logLock.WaitAsync();
        try
        {
            var log = new ActivityLog
            {
                UserId = _globalState.CurrentUser.Id,
                BranchId = _globalState.CurrentBranchId ?? _globalState.CurrentUser.BranchId,
                Action = action,
                EntityType = entityType,
                EntityId = entityId,
                Details = details,
                CourseId = courseId, // Explicit course or null
                Timestamp = DateTime.UtcNow
            };

            using var context = _contextFactory();
            context.ActivityLogs.Add(log);
            await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to write activity log for action {Action}", action);
        }
        finally
        {
            _logLock.Release();
        }
    }

    public async Task LogAuditAsync(string action, string entityType, string entityId, object? oldVal, object? newVal)
    {
        // Audit Logs are critical. We try hard to save them.
        await _logLock.WaitAsync();
        try
        {
             var log = new AuditLog
             {
                 UserId = _globalState.CurrentUser?.Id,
                 ActionType = action,
                 EntityName = entityType,
                 EntityId = entityId,
                 BranchId = _globalState.CurrentBranchId,
                 CreatedAt = DateTime.UtcNow
             };

             var options = new System.Text.Json.JsonSerializerOptions 
             { 
                 WriteIndented = false,
                 ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles
             };

             if (oldVal != null) log.OldValues = System.Text.Json.JsonSerializer.Serialize(oldVal, options);
             if (newVal != null) log.NewValues = System.Text.Json.JsonSerializer.Serialize(newVal, options);

             using var context = _contextFactory();
             context.AuditLogs.Add(log);
             await context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            Serilog.Log.Fatal(ex, "CRITICAL: FAILED TO WRITE AUDIT LOG. Action: {Action}, Entity: {Entity}", action, entityType);
            // In a strict system, this might warrant crashing the app or queueing locally.
            // For now, Log Fatal is appropriate.
        }
        finally
        {
            _logLock.Release();
        }
    }
    
    public async Task<IEnumerable<AuditLog>> GetAuditLogsAsync(DateTime start, DateTime end, string? username = null, string? entityName = null, int limit = 100)
    {
        using var context = _contextFactory();
        var query = context.AuditLogs
            .AsNoTracking()
            .Include(l => l.User)
            .Where(l => l.CreatedAt >= start && l.CreatedAt <= end);

        if (!string.IsNullOrEmpty(username))
        {
            query = query.Where(l => l.User != null && l.User.Username.Contains(username));
        }

        if (!string.IsNullOrEmpty(entityName))
        {
            query = query.Where(l => l.EntityName.Contains(entityName));
        }

        if (_globalState.CurrentBranchId.HasValue)
        {
            query = query.Where(l => l.BranchId == _globalState.CurrentBranchId.Value);
        }

        return await query
            .OrderByDescending(l => l.CreatedAt)
            .Take(limit)
            .ToListAsync();
    }

    public async Task<int> PurgeLogsAsync(int daysToKeep)
    {
        if (_globalState.CurrentUser?.Role != UserRole.Admin)
             throw new UnauthorizedAccessException("تنظيف السجلات مسموح للمدير فقط.");

        var cutoff = DateTime.UtcNow.AddDays(-daysToKeep);
        
        try 
        {
            using var context = _contextFactory();
            // Use RAW SQL for performance if hundreds of thousands of logs exist
            int activityDeleted = await context.Database.ExecuteSqlRawAsync(
                "DELETE FROM ActivityLogs WHERE Timestamp < {0}", cutoff);
                
            int auditDeleted = await context.Database.ExecuteSqlRawAsync(
                "DELETE FROM AuditLogs WHERE CreatedAt < {0}", cutoff);

            Serilog.Log.Information("Log Purge: Deleted {Activity} activity rows and {Audit} audit rows older than {Cutoff}", 
                activityDeleted, auditDeleted, cutoff);

            return activityDeleted + auditDeleted;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to purge old logs");
            throw;
        }
    }
}
