using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class ActivityLog
{
    public int Id { get; set; }

    public int UserId { get; set; }
    public virtual User User { get; set; } = null!;

    [Required]
    public string Action { get; set; } = string.Empty; // e.g., "Add Payment", "Edit Student"

    public string? EntityType { get; set; } // e.g., "Payment", "Student"
    public string? EntityId { get; set; } // e.g., "123"

    public int BranchId { get; set; }
    public int? CourseId { get; set; }

    public DateTime Timestamp { get; set; } = DateTime.Now;

    public string? Details { get; set; } // Summary of the action
}
