using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CenterManagmentSystem.Models;

public partial class Student : ObservableValidator, IBranchScoped, IDateStamped, IConcurrencyAware
{
    public int Id { get; set; }
    
    [Required]
    [ObservableProperty]
    private string _name = string.Empty;
    
    [ObservableProperty]
    private string _code = string.Empty;

    [ObservableProperty]
    private string _phone = string.Empty;

    [ObservableProperty]
    private string _parentPhone = string.Empty;

    [ObservableProperty]
    private string _nationalId = string.Empty;

    // Fast Search Columns (Normalized)
    public string NormalizedName { get; set; } = string.Empty;
    public string NormalizedPhone { get; set; } = string.Empty;
    
    public DateTime RegistrationDate { get; set; } = DateTime.Now;
    public string? Notes { get; set; }
    [ObservableProperty]
    private string? _callCenter;

    [ObservableProperty]
    private string? _receptionist;

    [ObservableProperty]
    private string? _address;

    public string? Details { get; set; }

    [ConcurrencyCheck]
    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public int BranchId { get; set; }
    public bool IsArchived { get; set; }
    public bool IsDeleted { get; set; } // For Soft Delete

    public virtual ICollection<Enrollment> Enrollments { get; set; } = new List<Enrollment>();
    public virtual ICollection<StudentDocument> Documents { get; set; } = new List<StudentDocument>();

    private bool _hasOverdue;
    private bool _hasUpcoming;
    private decimal _remainingBalance;
    private decimal _paidAmount;
    private int _instCount;
    private DateTime? _nextInstDate;

    public void ApplyCalculatedSnapshot(bool hasOverdue, bool hasUpcoming, decimal remainingBalance, decimal paidAmount, int installmentsCount, DateTime? nextInstallmentDate, bool notifyUI = true)
    {
        _hasOverdue = hasOverdue;
        _hasUpcoming = hasUpcoming;
        _remainingBalance = remainingBalance;
        _paidAmount = paidAmount;
        _instCount = installmentsCount;
        _nextInstDate = nextInstallmentDate;

        if (notifyUI)
        {
            System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
            {
                OnPropertyChanged(nameof(HasOverdueInstallments));
                OnPropertyChanged(nameof(HasUpcomingInstallments));
                OnPropertyChanged(nameof(TotalRemainingBalance));
                OnPropertyChanged(nameof(TotalPaidAmount));
                OnPropertyChanged(nameof(TotalInstallmentsCount));
                OnPropertyChanged(nameof(NextInstallmentDate));
            });
        }
    }

    public void RefreshCalculatedFields(bool notifyUI = true)
    {
        // Thread-safe snapshots
        var currentEnrollments = Enrollments.ToList();
        
        // 1. Calculate Core Flags
        _hasOverdue = currentEnrollments.Any(e => e.Installments != null && e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < DateTime.Now.Date));
        _hasUpcoming = currentEnrollments.Any(e => e.Installments != null && e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= DateTime.Now.Date && i.DueDate.Date <= DateTime.Now.AddDays(4).Date));
        
        // 2. Aggregate Balances
        decimal paidAcc = 0;
        decimal remainAcc = 0;
        int countAcc = 0;
        
        foreach(var e in currentEnrollments) {
            var installments = e.Installments ?? Enumerable.Empty<Installment>();
            // PROFESSIONAL FIX: Always calculate from snapshot if available, 
            // otherwise sum everything linked to the enrollment.
            decimal ePaid = e.TotalPaid; 
            paidAcc += ePaid;
            remainAcc += Math.Max(0, Math.Round(e.TotalAgreedPrice - ePaid, 2));
            countAcc += installments.Count();
        }

        _paidAmount = paidAcc;
        _remainingBalance = remainAcc;
        _instCount = countAcc;

        // 3. Find Next Installment
        _nextInstDate = currentEnrollments
            .SelectMany(e => e.Installments ?? Enumerable.Empty<Installment>())
            .Where(i => i != null && !i.IsPaid)
            .OrderBy(i => i.DueDate)
            .Select(i => (DateTime?)i.DueDate)
            .FirstOrDefault();


        if (notifyUI)
        {
            // Notify UI on UI thread (Asynchronous)
            System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() => {
                OnPropertyChanged(nameof(HasOverdueInstallments));
                OnPropertyChanged(nameof(HasUpcomingInstallments));
                OnPropertyChanged(nameof(TotalRemainingBalance));
                OnPropertyChanged(nameof(TotalPaidAmount));
                OnPropertyChanged(nameof(TotalInstallmentsCount));
                OnPropertyChanged(nameof(NextInstallmentDate));
            });
        }
    }

    [ObservableProperty]
    [property: NotMapped]
    private int _sequenceNumber;

    [NotMapped]
    public bool HasOverdueInstallments => _hasOverdue;

    [NotMapped]
    public bool HasUpcomingInstallments => _hasUpcoming;

    [NotMapped]
    public decimal TotalRemainingBalance => _remainingBalance;

    [NotMapped]
    public decimal TotalPaidAmount => _paidAmount;

    [NotMapped]
    public int TotalInstallmentsCount => _instCount;

    [NotMapped]
    public DateTime? NextInstallmentDate => _nextInstDate;

}
