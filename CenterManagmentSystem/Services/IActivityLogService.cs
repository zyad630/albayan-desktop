using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IActivityLogService
{
    Task<IEnumerable<ActivityLog>> GetLogsAsync(DateTime start, DateTime end, string? username = null, string? action = null, int limit = 100);
    Task<IEnumerable<ActivityLog>> GetEntityLogsAsync(string entityType, string entityId, int limit = 50);
    Task LogActionAsync(string action, string entityType, string entityId, string details, int? courseId = null);
    
    // Strict Audit Log
    Task LogAuditAsync(string action, string entityType, string entityId, object? oldVal, object? newVal);
    Task<IEnumerable<AuditLog>> GetAuditLogsAsync(DateTime start, DateTime end, string? username = null, string? entityName = null, int limit = 100);

    // Maintenance
    Task<int> PurgeLogsAsync(int daysToKeep);
}
