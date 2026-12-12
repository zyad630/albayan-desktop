using CenterManagmentSystem.Data;
using CenterManagmentSystem.DTOs;
using Microsoft.EntityFrameworkCore;

namespace CenterManagmentSystem.Services;

public class ReportService : IReportService
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IGlobalState _globalState;

    public ReportService(Func<AppDbContext> contextFactory, IGlobalState globalState)
    {
        _contextFactory = contextFactory;
        _globalState = globalState;
    }

    public async Task<List<CourseStudentFinancialReportDto>> GetCourseFinancialReportAsync(int courseId, ReportFilterOptions filter)
    {
        var today = DateTime.Today;

        using var context = _contextFactory();

        // 1. Efficient Database Projection
        // We select ONLY the data needed for the report, enabling the SQL engine to optimize execution.
        var query = context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == courseId);

        // Security: Branch Isolation
        if (_globalState.CurrentBranchId.HasValue)
        {
            query = query.Where(e => e.BranchId == _globalState.CurrentBranchId.Value);
        }

        // Logic: active vs archived
        if (filter.IncludeOnlyActive)
        {
            query = query.Where(e => !e.IsArchived);
        }

        // 2. Fetch Data (Server-Side Calculation for Aggregates)
        // using Select to avoid fetching full Entity graphs
        var rawData = await query.Select(e => new 
        {
            Name = e.Student.Name,
            Phone = e.Student.Phone,
            StartDate = e.StartDate,
            TotalAgreed = e.TotalAgreedPrice,
            IsArchived = e.IsArchived,
            
            // PROFESSIONAL FIX: Aggregate TotalPaid via a more robust path 
            // (directly from Payments table using EnrollmentId to catch all scenarios)
            TotalPaid = context.Payments
                         .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                         .Sum(p => (decimal?)p.Amount) ?? 0,

            // Fetch Installment Details for "Overdue" logic
            Installments = e.Installments.Select(i => new {
                i.DueDate,
                i.Amount,
                i.IsPaid,
                PaidOnThis = i.Payments.Where(p => !p.IsVoided).Sum(p => (decimal?)p.Amount) ?? 0
            })
        }).ToListAsync();

        var reports = new List<CourseStudentFinancialReportDto>();

        // 3. In-Memory Final Processing (Safe & Fast on projected data)
        foreach (var item in rawData)
        {
            decimal remaining = item.TotalAgreed - item.TotalPaid;
            if (remaining < 0) remaining = 0; // Safety clamp

            decimal overdue = 0;
            
            // Calculate Overdue accurately
            foreach(var inst in item.Installments)
            {
                // If logic: DueDate passed AND not fully paid
                if (inst.DueDate.Date < today && !inst.IsPaid)
                {
                    decimal balanceOnInstallment = inst.Amount - inst.PaidOnThis;
                    if (balanceOnInstallment > 0.01m) // Tolerance
                    {
                        overdue += balanceOnInstallment;
                    }
                }
            }

            // Determine Status using standardized logic
            string status = "منتظم";
            if (item.IsArchived) status = "منسحب";
            else if (remaining <= 0.01m) status = "مدفوع بالكامل";
            else if (overdue > 0.01m) status = "متأخر";
            else
            {
                // Check for upcoming
                bool hasUpcoming = item.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= today.AddDays(4));
                if (hasUpcoming) status = "مستحق";
            }

            // 4. Apply User Filters
            bool keep = false;
            switch (filter.Type)
            {
                case ReportFilterType.All: keep = true; break;
                case ReportFilterType.Paid: keep = status == "مدفوع بالكامل"; break;
                case ReportFilterType.Late: keep = status == "متأخر"; break;
                case ReportFilterType.Upcoming: keep = status == "مستحق"; break;
            }

            if (keep)
            {
                reports.Add(new CourseStudentFinancialReportDto
                {
                    StudentName = item.Name,
                    Phone = item.Phone,
                    SubscriptionDate = item.StartDate,
                    TotalAmount = item.TotalAgreed,
                    PaidAmount = item.TotalPaid,
                    RemainingAmount = remaining,
                    OverdueAmount = overdue,
                    Status = status
                });
            }
        }

        return reports.OrderBy(r => r.StudentName).ToList();
    }
}

