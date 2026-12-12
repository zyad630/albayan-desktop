using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CenterManagmentSystem.Models;

public class Expense : IBranchScoped, IUserStamped
{
    [Key]
    public int Id { get; set; }

    [Required]
    public string Title { get; set; } = string.Empty; // e.g. "Electricity", "Paper"

    [Column(TypeName = "decimal(18,2)")]
    public decimal Amount { get; set; }

    public DateTime Date { get; set; } = DateTime.Now;

    public string? Description { get; set; }

    // Relationship: Who recorded this?
    public int? UserId { get; set; }
    [ForeignKey("UserId")]
    public virtual User? User { get; set; }

    public bool IsIncome { get; set; } // If true, it is an "Other Income" entry, not Expense.
    
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash; // Added for correct treasury reporting

    public int BranchId { get; set; } // Multi-tenant support
    
    // Optional: Link to a specific course for detailed reporting
    public int? CourseId { get; set; }
    [ForeignKey("CourseId")]
    public virtual Course? Course { get; set; }

    // Soft Delete / Void Mechanism
    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
    public int? VoidedByUserId { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
