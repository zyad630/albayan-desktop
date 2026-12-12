using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class AuditLog
{
    public int Id { get; set; }

    public int? UserId { get; set; }
    public virtual User? User { get; set; }
    
    [Required]
    public string ActionType { get; set; } = string.Empty; // CREATE, UPDATE, VOID

    [Required]
    public string EntityName { get; set; } = string.Empty; // Payment, Student

    public string EntityId { get; set; } = string.Empty;

    public string? OldValues { get; set; } // JSON
    public string? NewValues { get; set; } // JSON

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    // Optional: Link to Branch if needed for scoping, but Audit is usually Global/Admin level.
    // User didn't specify BranchId for AuditLog, but practically it's useful.
    // I'll add BranchId to be safe for multi-tenant querying.
    public int? BranchId { get; set; }
}
