using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IPaymentService
{
    Task<IEnumerable<Installment>> GetInstallmentsByEnrollmentAsync(int enrollmentId);
    Task<IEnumerable<Enrollment>> GetEnrollmentsByStudentAsync(int studentId);
    Task<Enrollment?> GetEnrollmentWithPaymentsAsync(int enrollmentId); // PERFORMANCE: Load payments only when needed
    
    // Sprint 5: Daily Cash
    Task<IEnumerable<Payment>> GetDailyPaymentsAsync(DateTime date, int? courseId = null, CancellationToken ct = default);
    Task<List<DailyPaymentRow>> GetDailyPaymentRowsAsync(DateTime date, int? courseId = null, CancellationToken ct = default);
    Task<List<DailyPaymentRow>> GetPaymentRowsByPeriodAsync(DateTime start, DateTime end, int? courseId = null, bool includeVoided = false, CancellationToken ct = default);
    Task<List<Payment>> GetPaymentsByStudentAsync(int studentId, bool includeVoided = false);
    Task<(bool Success, string Message, Payment? Payment)> ProcessPaymentAsync(int installmentId, decimal amount, PaymentMethod method, string note, byte[]? expectedRowVersion = null);
    Task<(bool Success, string Message)> UpdatePaymentNoteAsync(int paymentId, string? note);
    
    // Removed MarkAsPaidAsync to ensure financial integrity.
    
    Task<string> GetNextReceiptNumberAsync();
    Task<(bool Success, string Message)> VoidPaymentAsync(int paymentId, string reason);
    Task<(bool Success, string Message)> RestorePaymentAsync(int paymentId);

    // Lightweight self-healing for legacy data: down-payment marked as paid but has no Payment record.
    // Idempotent: only creates when no non-voided payments exist for the down-payment installment.
    Task<int> BackfillMissingDownPaymentPaymentsAsync(int take = 200);
    Task<decimal> GetTotalSumByPeriodAsync(DateTime start, DateTime end, PaymentMethod? method = null, int? courseId = null, bool includeVoided = false, CancellationToken ct = default);
    Task<(decimal TotalAgreed, decimal TotalPaid, decimal TotalRemaining)> GetCourseFinancialSummaryAsync(int courseId, CancellationToken ct = default);
}

public sealed class DailyPaymentRow
{
    public int Id { get; set; }
    public decimal Amount { get; set; }
    public DateTime PaymentDate { get; set; }
    public PaymentMethod Method { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public int InstallmentNumber { get; set; }
    public decimal StudentRemaining { get; set; }
    public decimal StudentPaidBefore { get; set; }
    
    // Support for Penalty labeling
    public bool IsPenalty { get; set; }
    public decimal PenaltyAmount { get; set; }
    public bool IsVoided { get; set; }
}
