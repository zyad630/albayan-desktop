using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CenterManagmentSystem.Models;

public class Installment : IBranchScoped, IConcurrencyAware
{
    public int Id { get; set; }
    
    public int SequenceIndex { get; set; }
    
    public int EnrollmentId { get; set; }
    public virtual Enrollment Enrollment { get; set; } = null!;

    public DateTime DueDate { get; set; }
    public decimal Amount { get; set; }
    
    /// <summary>
    /// The original planned amount from the enrollment time. 
    /// Used as baseline for redistribution to prevent cumulative errors.
    /// </summary>
    public decimal? OriginalPlannedAmount { get; set; }
    
    public bool IsPaid { get; set; } = false;
    public bool IsDownPayment { get; set; } = false;
    public decimal PenaltyAmount { get; set; } = 0;
    public int BranchId { get; set; }
    
    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    [NotMapped]
    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;

    [NotMapped]
    public int DisplayNumber { get; set; }

    [NotMapped]
    public InstallmentStatus EffectiveStatus 
    {
        get
        {
            if (EnrollmentId <= 0) return InstallmentStatus.Pending;
            if (IsPaid) return InstallmentStatus.Paid;
            if (DueDate.Date < DateTime.Now.Date) return InstallmentStatus.Overdue;
            return InstallmentStatus.Pending;
        }
    }

    [NotMapped]
    public string DisplayStatus
    {
        get
        {
            if (EnrollmentId <= 0) return "-";
            if (IsPaid)
            {
                if (IsDownPayment) return "مقدم";
                return "مدفوع";
            }
            if (DueDate.Date < DateTime.Now.Date) return "متأخر";
            return "مستحق";
        }
    }

    /// <summary>
    /// The amount effectively allocated to this installment during redistribution.
    /// This is what's used for display of "Paid" vs "Remaining".
    /// </summary>
    [NotMapped]
    public decimal AllocatedAmount { get; set; }

    [NotMapped]
    public decimal TotalPaid => Math.Round(AllocatedAmount, 2);
    
    /// <summary>
    /// Difference between current requirement (Amount) and what was actually allocated to this line.
    /// Positive = Still owes for this line.
    /// Negative = Overpaid/Surplus on this line.
    /// </summary>
    [NotMapped]
    public decimal TotalRequired => Math.Round(Amount, 2);

    [NotMapped]
    public decimal Remaining => Math.Round(TotalRequired - TotalPaid, 2);
    
    [NotMapped]
    public decimal DisplayRemaining => Math.Max(0, Remaining);
    
    [NotMapped]
    public string StateText 
    {
        get
        {
            if (EnrollmentId <= 0) return "-";
            
            string baseState = Remaining <= 0
                ? (IsDownPayment ? "مقدم" : (TotalPaid > Amount ? "زيادة" : "مدفوع"))
                : (TotalPaid > 0 ? "مدفوع جزئياً" : "مستحق");
                
            return baseState;
        }
    }

    [NotMapped]
    public string StateColor => EnrollmentId <= 0
        ? "#94A3B8"
        : Remaining <= 0
            ? "#10B981"
            : (TotalPaid > 0 ? "#F59E0B" : "#EF4444");

    [NotMapped]
    public string PaymentNotes
    {
        get
        {
            if (Payments == null || Payments.Count == 0) return string.Empty;

            var currentCount = Payments.Count;
            var currentMaxId = 0;
            var currentMaxTicks = 0L;
            var currentNotesStamp = 0L;

            for (var i = 0; i < Payments.Count; i++)
            {
                var p = Payments.ElementAt(i);
                if (p.Id > currentMaxId) currentMaxId = p.Id;
                var ticks = p.PaymentDate.Ticks;
                if (ticks > currentMaxTicks) currentMaxTicks = ticks;

                unchecked
                {
                    currentNotesStamp = (currentNotesStamp * 397) ^ p.Id;
                    currentNotesStamp = (currentNotesStamp * 397) ^ (p.IsVoided ? 1 : 0);
                    if (!string.IsNullOrWhiteSpace(p.Note))
                        currentNotesStamp = (currentNotesStamp * 397) ^ p.Note!.Trim().GetHashCode();
                }
            }

            if (_paymentNotesCache != null && _paymentNotesCacheCount == currentCount && _paymentNotesCacheMaxId == currentMaxId && _paymentNotesCacheMaxTicks == currentMaxTicks && _paymentNotesCacheStamp == currentNotesStamp)
                return _paymentNotesCache;

            var notes = Payments
                .Where(p => !p.IsVoided && !string.IsNullOrWhiteSpace(p.Note))
                .OrderByDescending(p => p.PaymentDate)
                .Select(p => p.Note!.Trim())
                .ToList();

            _paymentNotesCache = notes.Count == 0 ? string.Empty : string.Join(" | ", notes);
            _paymentNotesCacheCount = currentCount;
            _paymentNotesCacheMaxId = currentMaxId;
            _paymentNotesCacheMaxTicks = currentMaxTicks;
            _paymentNotesCacheStamp = currentNotesStamp;
            return _paymentNotesCache;
        }
    }

    [NotMapped] private string? _paymentNotesCache;
    [NotMapped] private int _paymentNotesCacheCount;
    [NotMapped] private int _paymentNotesCacheMaxId;
    [NotMapped] private long _paymentNotesCacheMaxTicks;
    [NotMapped] private long _paymentNotesCacheStamp;


    // Navigation
    public virtual ICollection<Payment> Payments { get; set; } = new List<Payment>();
}
