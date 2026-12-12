using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.Services;

public class ExpenseService : IExpenseService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;
    private readonly IActivityLogService? _activityLogService;

    public ExpenseService(Func<AppDbContext> contextFactory, IGlobalState globalState, IActivityLogService? activityLogService = null)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
        _activityLogService = activityLogService;
    }

    public async Task<List<Expense>> GetDailyExpensesAsync(DateTime date, int? courseId = null, CancellationToken ct = default)
    {
        return await GetExpensesByPeriodAsync(date.Date, date.Date.AddDays(1), courseId, false, ct);
    }

    public async Task<List<Expense>> GetExpensesByPeriodAsync(DateTime start, DateTime end, int? courseId = null, bool includeVoided = false, CancellationToken ct = default)
    {
        using var context = _contextFactory();
        var query = context.Expenses
            .AsNoTracking()
            .Include(e => e.User)
            .Include(e => e.Course)
            .Where(e => e.Date >= start && e.Date < end);

        if (!includeVoided)
        {
            query = query.Where(e => !e.IsVoided);
        }

        if (_globalState.CurrentBranchId.HasValue)
        {
            query = query.Where(e => e.BranchId == _globalState.CurrentBranchId.Value);
        }

        if (courseId.HasValue && courseId.Value > 0)
        {
            query = query.Where(e => e.CourseId == courseId.Value);
        }

        return await query.OrderByDescending(e => e.Date).ToListAsync(ct);
    }

    public async Task<List<FinancialRecord>> GetFinancialsByPeriodAsync(DateTime start, DateTime end)
    {
        using var context = _contextFactory();
        int? branchId = _globalState.CurrentBranchId;

        // 1. Optimized Expense Projection
        var expenseQuery = context.Expenses
            .AsNoTracking()
            .Where(e => e.Date >= start && e.Date < end && !e.IsVoided);

        if (branchId.HasValue) expenseQuery = expenseQuery.Where(e => e.BranchId == branchId.Value);

        var expenses = await expenseQuery.Select(e => new 
        {
            e.Id,
            e.Date,
            e.IsIncome,
            e.Title,
            e.Description,
            e.Amount,
            e.Method,
            Username = e.User != null ? e.User.Username : "System",
            CourseName = e.Course != null ? e.Course.Name : ""
        }).ToListAsync();

        // 2. Optimized Payment Projection (Huge Performance Gain)
        // Instead of Including Installment->Enrollment->Student->User, we project directly.
        var paymentQuery = context.Payments
            .AsNoTracking()
            .Where(p => p.PaymentDate >= start && p.PaymentDate < end && !p.IsVoided);

        if (branchId.HasValue) paymentQuery = paymentQuery.Where(p => p.BranchId == branchId.Value);

        var payments = await paymentQuery.Select(p => new 
        {
            p.Id,
            p.PaymentDate,
            p.Amount,
            p.ReceiptNumber,
            p.Method,
            StudentName = p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Student != null ? p.Installment.Enrollment.Student.Name : "Unknown",
            Username = p.User != null ? p.User.Username : "System",
            CourseName = p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Course != null ? p.Installment.Enrollment.Course.Name : "General"
        }).ToListAsync();

        // 3. Map to Unified DTO (In-Memory, fast)
        var records = new List<FinancialRecord>(expenses.Count + payments.Count);

        foreach (var ex in expenses)
        {
            records.Add(new FinancialRecord
            {
                Id = ex.Id,
                Date = ex.Date,
                Type = ex.IsIncome ? "Income" : "Expense",
                Category = ex.IsIncome ? "إيراد إضافي" : "مصروفات",
                Description = $"{(string.IsNullOrWhiteSpace(ex.CourseName) ? "" : "دورة: " + ex.CourseName + " | ")}{(string.IsNullOrWhiteSpace(ex.Title) ? (ex.Description ?? "-") : $"{ex.Title} {(string.IsNullOrWhiteSpace(ex.Description) ? "" : " - " + ex.Description)}")}",
                Amount = ex.Amount,
                User = ex.Username,
                Method = ex.Method
            });
        }

        foreach (var p in payments)
        {
             records.Add(new FinancialRecord
            {
                Id = p.Id,
                Date = p.PaymentDate,
                Type = "Income",
                Category = "قسط دورة",
                Description = $"دورة: {p.CourseName} | الطالب: {p.StudentName} - إيصال: {p.ReceiptNumber}",
                Amount = p.Amount,
                User = p.Username,
                Method = p.Method
            });
        }

        return records.OrderByDescending(r => r.Date).ToList();
    }

    public async Task AddAsync(Expense expense)
    {
        if (!_globalState.CurrentBranchId.HasValue) 
            throw new InvalidOperationException("No branch selected.");

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await AddCoreAsync(context, expense, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await AddCoreAsync(context, expense, useTransaction: true);
            });
        }
    }

    private async Task AddCoreAsync(AppDbContext context, Expense expense, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            expense.BranchId = _globalState.CurrentBranchId ?? 0;
            expense.UserId = _globalState.CurrentUser?.Id;
            expense.Amount = Math.Round(expense.Amount, 2);

            context.Expenses.Add(expense);
            await context.SaveChangesAsync();

            if (_activityLogService != null)
            {
                await _activityLogService.LogActionAsync(
                    "إضافة مصروفات/إيرادات",
                    "Expense",
                    expense.Id.ToString(),
                    $"تم إضافة {(expense.IsIncome ? "إيراد" : "مصروف")}: {expense.Title} - {expense.Amount:N2}");
            }

            if (transaction != null) await transaction.CommitAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new ExpenseChangedMessage());
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error adding expense");
            throw;
        }
    }

    public async Task VoidAsync(int id, string reason)
    {
        // Open for all users. Mandatory reason is required for oversight.

        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await VoidCoreAsync(context, id, reason, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await VoidCoreAsync(context, id, reason, useTransaction: true);
            });
        }
    }

    private async Task VoidCoreAsync(AppDbContext context, int id, string reason, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var expense = await context.Expenses.FindAsync(id);
            
            if (expense != null)
            {
                if (expense.IsVoided) return; // Already voided

                // Soft Delete
                expense.IsVoided = true;
                expense.VoidedAt = DateTime.Now;
                expense.VoidReason = reason;
                expense.VoidedByUserId = _globalState.CurrentUser?.Id;

                await context.SaveChangesAsync();

                if (_activityLogService != null)
                {
                    await _activityLogService.LogActionAsync(
                        "إلغاء حركة مالية",
                        "Expense",
                        id.ToString(),
                        $"تم إلغاء حركة: {expense.Title}. السبب: {reason}");

                    await _activityLogService.LogAuditAsync(
                        "VOID_EXPENSE",
                        "Expense",
                        id.ToString(),
                        new { IsVoided = false },
                        new { IsVoided = true, Reason = reason }
                    );
                }
            }
            if (transaction != null) await transaction.CommitAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new ExpenseChangedMessage());
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error voiding expense");
            throw;
        }
    }

    public async Task RestoreAsync(int id)
    {
        using var context = _contextFactory();
        bool isSqlite = context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite";

        if (isSqlite)
        {
            await RestoreCoreAsync(context, id, useTransaction: false);
        }
        else
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await RestoreCoreAsync(context, id, useTransaction: true);
            });
        }
    }

    private async Task RestoreCoreAsync(AppDbContext context, int id, bool useTransaction)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        if (useTransaction)
            transaction = await context.Database.BeginTransactionAsync();

        try
        {
            var expense = await context.Expenses.FindAsync(id);
            
            if (expense != null)
            {
                if (!expense.IsVoided) return; // Already active

                expense.IsVoided = false;
                expense.VoidedAt = null;
                expense.VoidReason = null;
                expense.VoidedByUserId = null;

                await context.SaveChangesAsync();

                if (_activityLogService != null)
                {
                    await _activityLogService.LogActionAsync(
                        "استعادة حركة مالية",
                        "Expense",
                        id.ToString(),
                        $"تم استعادة حركة: {expense.Title}");

                    await _activityLogService.LogAuditAsync(
                        "RESTORE_EXPENSE",
                        "Expense",
                        id.ToString(),
                        new { IsVoided = true },
                        new { IsVoided = false }
                    );
                }
            }
            if (transaction != null) await transaction.CommitAsync();

            // NOTIFY UI
            WeakReferenceMessenger.Default.Send(new ExpenseChangedMessage());
        }
        catch (Exception ex)
        {
            if (transaction != null) await transaction.RollbackAsync();
            Serilog.Log.Error(ex, "Error restoring expense");
            throw;
        }
    }

    public async Task<decimal> GetTotalSumByPeriodAsync(DateTime start, DateTime end, bool isIncome, PaymentMethod? method = null, int? courseId = null, bool includeVoided = false, CancellationToken ct = default)
    {
        using var context = _contextFactory();
        var query = context.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.Date >= start && e.Date < end && e.IsIncome == isIncome);

        if (!includeVoided)
        {
            query = query.Where(e => !e.IsVoided);
        }

        if (method.HasValue)
            query = query.Where(e => e.Method == method.Value);

        if (courseId.HasValue && courseId.Value > 0)
            query = query.Where(e => e.CourseId == courseId.Value);

        if (_globalState.CurrentBranchId.HasValue)
            query = query.Where(e => e.BranchId == _globalState.CurrentBranchId.Value);

        return await query.Select(e => (decimal?)e.Amount).SumAsync(ct) ?? 0m;
    }
}
