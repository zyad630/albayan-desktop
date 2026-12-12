using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IFinancialCalculator
{
    EnrollmentFinancialSummary CalculateEnrollment(Enrollment enrollment);
}

public sealed class EnrollmentFinancialSummary
{
    public required decimal TotalAgreedPrice { get; init; }
    public required decimal TotalPaid { get; init; }
    public required decimal RemainingBalance { get; init; }

    public required decimal DownPaymentAgreed { get; init; }
    public required decimal DownPaymentPaid { get; init; }
    public required decimal DownPaymentRemaining { get; init; }

    public required IReadOnlyList<InstallmentFinancialLine> Lines { get; init; }
}

public sealed class InstallmentFinancialLine
{
    public required int InstallmentId { get; init; }
    public required DateTime DueDate { get; init; }
    public required bool IsDownPayment { get; init; }
    public required int DisplayNumber { get; init; }

    public required decimal RequiredAmount { get; init; }
    public required decimal PaidAmount { get; init; }
    public required decimal RemainingAmount { get; init; }

    public required bool IsPaid { get; init; }
}
