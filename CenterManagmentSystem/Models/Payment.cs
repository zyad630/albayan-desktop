using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class Payment : IBranchScoped, IUserStamped, IConcurrencyAware
{
    public int Id { get; set; }
    
    // Optional: Link to a specific installment
    public int? InstallmentId { get; set; }
    public virtual Installment? Installment { get; set; }

    // Secondary Safety Link
    public int EnrollmentId { get; set; }
    public virtual Enrollment Enrollment { get; set; } = null!;

    // Fallback: If not linked to specific installment, just linked to enrollment? 
    // User request was specific: "Payment linked to Installment".
    // But sometimes people pay a bulk amount covering 2 installments.
    // For MVP/Strict logic, we link to Installment.
    
    public decimal Amount { get; set; }
    public DateTime PaymentDate { get; set; } = DateTime.Now;
    public string ReceiptNumber { get; set; } = string.Empty;
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    public string? Note { get; set; }
    public int BranchId { get; set; }
    
    // Track who received the payment
    public int? UserId { get; set; }
    public virtual User? User { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    // Soft Delete / Void Mechanism
    public bool IsVoided { get; set; }
    public DateTime? VoidedAt { get; set; }
    public string? VoidReason { get; set; }
    public int? VoidedByUserId { get; set; }
}
