using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;

namespace CenterManagmentSystem.Services;

public interface IAlertService
{
    Task<IEnumerable<CenterAlert>> GetActiveAlertsAsync();
    Task<AlertSummary> GetAlertSummaryAsync();
}

public class AlertService : IAlertService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;

    public AlertService(Func<AppDbContext> contextFactory, IGlobalState globalState)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
    }

    public async Task<IEnumerable<CenterAlert>> GetActiveAlertsAsync()
    {
        if (!_globalState.CurrentBranchId.HasValue) return Enumerable.Empty<CenterAlert>();
        var branchId = _globalState.CurrentBranchId.Value;

        using var context = _contextFactory();
        var alerts = new List<CenterAlert>();

        // 1. Due Today Alerts - PERFORMANCE: Use projection instead of Include
        var today = DateTime.Now.Date;
        var dueToday = await context.Installments
            .AsNoTracking()
            .Where(i => i.BranchId == branchId && !i.IsPaid && i.DueDate.Date == today && !i.Enrollment.IsArchived && !i.Enrollment.Student.IsDeleted && !i.Enrollment.Student.IsArchived)
            .Select(i => new { StudentName = i.Enrollment.Student.Name, i.Amount, StudentId = i.Enrollment.StudentId })
            .OrderBy(i => i.StudentName)
            .Take(20)
            .ToListAsync();

        foreach (var inst in dueToday)
        {
            alerts.Add(new CenterAlert
            {
                Title = "قسط مستحق اليوم",
                Message = $"المتدرب {inst.StudentName} لديه قسط بقيمة {inst.Amount:N0} ج.م اليوم.",
                Type = AlertType.Warning,
                ActionData = inst.StudentId
            });
        }

        // 2. Overdue Alerts (Critical) - PERFORMANCE: Use projection
        var overdue = await context.Installments
            .AsNoTracking()
            .Where(i => i.BranchId == branchId && !i.IsPaid && i.DueDate.Date < today && !i.Enrollment.IsArchived && !i.Enrollment.Student.IsDeleted && !i.Enrollment.Student.IsArchived)
            .OrderBy(i => i.DueDate)
            .Select(i => new { StudentName = i.Enrollment.Student.Name, i.Amount, i.DueDate, StudentId = i.Enrollment.StudentId })
            .Take(20)
            .ToListAsync();

        foreach (var inst in overdue)
        {
            var days = (today - inst.DueDate.Date).Days;
            alerts.Add(new CenterAlert
            {
                Title = "قسط متأخر ⚠️",
                Message = $"المتدرب {inst.StudentName} متأخر {days} يوم عن سداد {inst.Amount:N0} ج.م.",
                Type = AlertType.Error,
                ActionData = inst.StudentId
            });
        }

        return alerts;
    }

    public async Task<AlertSummary> GetAlertSummaryAsync()
    {
        if (!_globalState.CurrentBranchId.HasValue) return new AlertSummary();
        var branchId = _globalState.CurrentBranchId.Value;
        var today = DateTime.Now.Date;

        using var context = _contextFactory();

        // NOTE: Do NOT run multiple queries in parallel on the same DbContext.
        var dueToday = await context.Installments.CountAsync(i => i.BranchId == branchId && !i.IsPaid && i.DueDate.Date == today && !i.Enrollment.IsArchived && !i.Enrollment.Student.IsDeleted && !i.Enrollment.Student.IsArchived);
        var overdue = await context.Installments.CountAsync(i => i.BranchId == branchId && !i.IsPaid && i.DueDate.Date < today && !i.Enrollment.IsArchived && !i.Enrollment.Student.IsDeleted && !i.Enrollment.Student.IsArchived);
        var newStudentsToday = await context.Students.CountAsync(s => s.BranchId == branchId && s.RegistrationDate.Date == today && !s.IsDeleted && !s.IsArchived);

        return new AlertSummary
        {
            DueTodayCount = dueToday,
            OverdueCount = overdue,
            NewStudentsToday = newStudentsToday
        };
    }
}

public class CenterAlert
{
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public AlertType Type { get; set; }
    public object? ActionData { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public enum AlertType { Info, Warning, Error, Success }

public class AlertSummary
{
    public int DueTodayCount { get; set; }
    public int OverdueCount { get; set; }
    public int NewStudentsToday { get; set; }
    public int TotalAlerts => DueTodayCount + OverdueCount;
}
