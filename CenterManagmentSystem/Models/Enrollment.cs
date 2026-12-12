using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CenterManagmentSystem.Models;

public class Enrollment : IBranchScoped, IConcurrencyAware
{
    public int Id { get; set; }
    
    public int StudentId { get; set; }
    public virtual Student Student { get; set; } = null!;

    public int CourseId { get; set; }
    public virtual Course Course { get; set; } = null!;

    public decimal TotalAgreedPrice { get; set; }
    public string? Grade { get; set; }
    public DateTime StartDate { get; set; } = DateTime.Now;
    public int BranchId { get; set; }
    
    // Archiving Support
    public bool IsArchived { get; set; }
    public DateTime? ArchivedDate { get; set; }
    public string? ArchivedReason { get; set; }
    public string? RestorationHistory { get; set; }
    
    // Serial Number within this specific course
    public int? StudentSerial { get; set; }

    // Navigation
    public virtual ICollection<Installment> Installments { get; set; } = new List<Installment>();
    public virtual ICollection<Payment> Payments { get; set; } = new List<Payment>();
    public virtual ICollection<EnrollmentSubjectGrade> SubjectGrades { get; set; } = new List<EnrollmentSubjectGrade>();

    [NotMapped]
    public IEnumerable<Installment> SortedInstallments => (Installments ?? Enumerable.Empty<Installment>())
        .OrderBy(i => i.DueDate)
        .ThenBy(i => i.Id);

    private bool _hasFinancialSnapshot;
    private decimal _totalPaidSnapshot;
    private bool _hasOverdueSnapshot;
    private bool _hasUpcomingSnapshot;

    public void ApplyFinancialSnapshot(decimal totalPaid, bool hasOverdue, bool hasUpcoming)
    {
        _hasFinancialSnapshot = true;
        _totalPaidSnapshot = Math.Round(totalPaid, 2);
        _hasOverdueSnapshot = hasOverdue;
        _hasUpcomingSnapshot = hasUpcoming;
    }
    
    // Calculated property helper
    [NotMapped]
    public decimal TotalPaid
    {
        get
        {
            if (_hasFinancialSnapshot) return _totalPaidSnapshot;
            
            // PROFESSIONAL FIX: Include all payments explicitly linked to this Enrollment 
            // OR linked via installments, ensuring we NEVER double-count.
            var allPayments = (Payments ?? Enumerable.Empty<Payment>())
                .Concat((Installments ?? Enumerable.Empty<Installment>())
                .SelectMany(i => i.Payments ?? Enumerable.Empty<Payment>()))
                .Where(p => !p.IsVoided)
                .GroupBy(p => p.Id)
                .Select(g => g.First());

            return Math.Round(allPayments.Sum(p => p.Amount), 2);
        }
    }

    [NotMapped]
    public decimal DownPaymentAmount => Math.Round(Installments?.Where(i => i.IsDownPayment).Sum(i => i.Amount) ?? 0, 2);

    [NotMapped]
    public decimal DownPaymentPaid => Math.Round(Installments?.Where(i => i.IsDownPayment)
        .SelectMany(i => i.Payments ?? Enumerable.Empty<Payment>())
        .Where(p => !p.IsVoided)
        .Sum(p => p.Amount) ?? 0, 2);

    [NotMapped]
    public decimal DownPaymentRemaining => Math.Max(0, Math.Round(DownPaymentAmount - DownPaymentPaid, 2));
    
    [NotMapped]
    public decimal TotalPenalties => 0; // Penalties disabled
    
    [NotMapped]
    public decimal TotalRequiredPrice => Math.Round(TotalAgreedPrice, 2);
    
    [NotMapped]
    public decimal RemainingBalance => Math.Max(0, Math.Round(TotalAgreedPrice - TotalPaid, 2));

    [NotMapped]
    public bool HasOverdueInstallments
    {
        get
        {
            if (_hasFinancialSnapshot) return _hasOverdueSnapshot;
            return Installments.Any(i => !i.IsPaid && i.DueDate.Date < DateTime.Now.Date);
        }
    }

    [NotMapped]
    public bool HasUpcomingInstallments
    {
        get
        {
            if (_hasFinancialSnapshot) return _hasUpcomingSnapshot;
            return Installments.Any(i => !i.IsPaid && i.DueDate.Date >= DateTime.Now.Date && i.DueDate.Date <= DateTime.Now.AddDays(4).Date);
        }
    }

    [NotMapped]
    public string Status 
    {
        get
        {
            if (IsArchived) return "منسحب";
            if (RemainingBalance <= 0) return "مدفوع بالكامل";
            if (HasOverdueInstallments) return "متأخر";
            if (HasUpcomingInstallments) return "مستحق";
            return "منتظم";
        }
    }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
