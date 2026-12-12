using CenterManagmentSystem.Models;
using System.Threading;

namespace CenterManagmentSystem.Services;

public interface IExpenseService
{
    Task<List<Expense>> GetDailyExpensesAsync(DateTime date, int? courseId = null, CancellationToken ct = default);
    Task<List<Expense>> GetExpensesByPeriodAsync(DateTime start, DateTime end, int? courseId = null, bool includeVoided = false, CancellationToken ct = default);
    Task<List<FinancialRecord>> GetFinancialsByPeriodAsync(DateTime start, DateTime end);
    Task AddAsync(Expense expense);
    Task VoidAsync(int id, string reason);
    Task RestoreAsync(int id);
    Task<decimal> GetTotalSumByPeriodAsync(DateTime start, DateTime end, bool isIncome, PaymentMethod? method = null, int? courseId = null, bool includeVoided = false, CancellationToken ct = default);
}
