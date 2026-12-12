using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.EntityFrameworkCore;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using ClosedXML.Excel;
using Microsoft.Win32;

namespace CenterManagmentSystem.ViewModels;

public class BranchSummaryDto
{
    public int BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public decimal TotalPayments { get; set; }
    public decimal OtherIncome { get; set; }
    public decimal TotalIncome => TotalPayments + OtherIncome;
    public decimal TotalExpenses { get; set; }
    public decimal NetProfit => TotalIncome - TotalExpenses;
    public decimal OverdueInstallments { get; set; }
    public decimal TotalUnpaidInstallments { get; set; }
    public int ActiveEnrollmentsCount { get; set; }

    // Payment method breakdown
    public decimal CashPayments { get; set; }
    public decimal VisaPayments { get; set; }
    public decimal VodafoneCashPayments { get; set; }
    public decimal OtherMethodPayments { get; set; }

    // Extra metrics
    public int StudentCount { get; set; }
    public int CourseCount { get; set; }
    public decimal TotalDue { get; set; } // Total installments (paid + unpaid)
    public decimal CollectionRate => TotalDue > 0 ? Math.Round((TotalDue - TotalUnpaidInstallments) / TotalDue * 100, 1) : 100;
    public decimal ProfitMargin => TotalIncome > 0 ? Math.Round(NetProfit / TotalIncome * 100, 1) : 0;
}

public class DetailedPaymentDto
{
    public int Id { get; set; }
    public DateTime PaymentDate { get; set; }
    public decimal Amount { get; set; }
    public string ReceiptNumber { get; set; } = string.Empty;
    public PaymentMethod Method { get; set; }
    public string MethodArabic => Method switch
    {
        PaymentMethod.Cash => "نقدي",
        PaymentMethod.Visa => "فيزا",
        PaymentMethod.VodafoneCash => "فودافون كاش",
        _ => "أخرى"
    };
    public string? Note { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
}

public class DetailedExpenseDto
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public string Title { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }
    public string MethodArabic => Method switch
    {
        PaymentMethod.Cash => "نقدي",
        PaymentMethod.Visa => "فيزا",
        PaymentMethod.VodafoneCash => "فودافون كاش",
        _ => "أخرى"
    };
    public bool IsIncome { get; set; }
    public string Category => IsIncome ? "إيراد إضافي" : "مصروفات";
    public string? Description { get; set; }
    public string CourseName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
}

public class DetailedInstallmentDto
{
    public int Id { get; set; }
    public DateTime DueDate { get; set; }
    public decimal Amount { get; set; }
    public string StudentName { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public bool IsOverdue { get; set; }
    public string StatusArabic => IsOverdue ? "متأخر ⚠️" : "مستحق";
}

public partial class BranchAuditViewModel : ObservableObject
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;
    private readonly IConfigService _configService;

    // Filters
    [ObservableProperty]
    private DateTime _startDate = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);

    [ObservableProperty]
    private DateTime? _endDate = DateTime.Now;

    [ObservableProperty]
    private ReportPeriod _selectedPeriod = ReportPeriod.Monthly;

    // Loading State
    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isDetailsLoading;

    // Main Data Collections
    [ObservableProperty]
    private ObservableCollection<BranchSummaryDto> _branchSummaries = new();

    [ObservableProperty]
    private BranchSummaryDto? _selectedBranchSummary;

    // Totals across all branches
    [ObservableProperty]
    private decimal _overallIncome;

    [ObservableProperty]
    private decimal _overallExpenses;

    [ObservableProperty]
    private decimal _overallNet;

    [ObservableProperty]
    private decimal _overallOutstanding;

    [ObservableProperty]
    private decimal _overallOverdue;

    [ObservableProperty]
    private decimal _overallCash;

    [ObservableProperty]
    private decimal _overallVisa;

    [ObservableProperty]
    private decimal _overallVodafoneCash;

    [ObservableProperty]
    private int _overallStudents;

    [ObservableProperty]
    private int _overallCourses;

    [ObservableProperty]
    private decimal _overallCollectionRate;

    // Detailed collections for selected branch
    [ObservableProperty]
    private ObservableCollection<DetailedPaymentDto> _selectedBranchPayments = new();

    [ObservableProperty]
    private ObservableCollection<DetailedExpenseDto> _selectedBranchExpenses = new();

    [ObservableProperty]
    private ObservableCollection<DetailedInstallmentDto> _selectedBranchInstallments = new();

    public ObservableCollection<ReportPeriod> AvailablePeriods { get; } = new(Enum.GetValues<ReportPeriod>());

    public BranchAuditViewModel(
        Func<AppDbContext> contextFactory,
        IDialogService dialogService,
        IGlobalState globalState,
        IConfigService configService)
    {
        _contextFactory = contextFactory;
        _dialogService = dialogService;
        _globalState = globalState;
        _configService = configService;
    }

    public async Task InitializeAsync()
    {
        await LoadData();
    }

    async partial void OnSelectedPeriodChanged(ReportPeriod value)
    {
        CalculateDates();
        await LoadData();
    }

    async partial void OnStartDateChanged(DateTime value)
    {
        if (SelectedPeriod == ReportPeriod.Custom)
            await LoadData();
    }

    async partial void OnEndDateChanged(DateTime? value)
    {
        if (SelectedPeriod == ReportPeriod.Custom)
            await LoadData();
    }

    async partial void OnSelectedBranchSummaryChanged(BranchSummaryDto? value)
    {
        await LoadBranchDetailsAsync(value);
    }

    private void CalculateDates()
    {
        var now = DateTime.Now;
        switch (SelectedPeriod)
        {
            case ReportPeriod.Daily:
                StartDate = now.Date;
                EndDate = now.Date;
                break;
            case ReportPeriod.Weekly:
                int diff = (7 + (now.DayOfWeek - DayOfWeek.Saturday)) % 7;
                StartDate = now.AddDays(-1 * diff).Date;
                EndDate = StartDate.AddDays(6);
                break;
            case ReportPeriod.Monthly:
                StartDate = new DateTime(now.Year, now.Month, 1);
                EndDate = StartDate.AddMonths(1).AddDays(-1);
                break;
            case ReportPeriod.Yearly:
                StartDate = new DateTime(now.Year, 1, 1);
                EndDate = new DateTime(now.Year, 12, 31);
                break;
            case ReportPeriod.YearToDate:
                StartDate = new DateTime(now.Year, 1, 1);
                EndDate = now.Date;
                break;
            case ReportPeriod.AllTime:
                StartDate = new DateTime(2020, 1, 1);
                EndDate = now.AddYears(10);
                break;
            case ReportPeriod.Custom:
                // Keep current values
                break;
        }
    }

    [RelayCommand]
    public async Task LoadData()
    {
        if (IsLoading) return;
        IsLoading = true;

        var sw = Stopwatch.StartNew();
        try
        {
            var start = StartDate.Date;
            var end = EndDate?.Date.AddDays(1) ?? StartDate.Date.AddDays(1);

            await Task.Run(async () =>
            {
                using var context = _contextFactory();

                // 1. Fetch all branches
                var branches = await context.Branches.AsNoTracking().ToListAsync();

                // 2. Payments grouped by branch with method breakdown
                var paymentDetails = await context.Payments
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(p => p.PaymentDate >= start && p.PaymentDate < end && !p.IsVoided)
                    .GroupBy(p => p.BranchId)
                    .Select(g => new
                    {
                        BranchId = g.Key,
                        Total = g.Sum(p => p.Amount),
                        Cash = g.Where(p => p.Method == PaymentMethod.Cash).Sum(p => (decimal?)p.Amount) ?? 0m,
                        Visa = g.Where(p => p.Method == PaymentMethod.Visa).Sum(p => (decimal?)p.Amount) ?? 0m,
                        VodafoneCash = g.Where(p => p.Method == PaymentMethod.VodafoneCash).Sum(p => (decimal?)p.Amount) ?? 0m,
                        Other = g.Where(p => p.Method == PaymentMethod.Other).Sum(p => (decimal?)p.Amount) ?? 0m
                    })
                    .ToDictionaryAsync(x => x.BranchId);

                // 3. Other income and expenses
                var otherIncomeGrouped = await context.Expenses
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(e => e.Date >= start && e.Date < end && !e.IsVoided && e.IsIncome)
                    .GroupBy(e => e.BranchId)
                    .Select(g => new { BranchId = g.Key, Total = g.Sum(e => e.Amount) })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Total);

                var expensesGrouped = await context.Expenses
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(e => e.Date >= start && e.Date < end && !e.IsVoided && !e.IsIncome)
                    .GroupBy(e => e.BranchId)
                    .Select(g => new { BranchId = g.Key, Total = g.Sum(e => e.Amount) })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Total);

                // 4. Overdue installments
                var today = DateTime.Today;
                var overdueGrouped = await context.Installments
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(i => !i.IsPaid && i.DueDate < today)
                    .GroupBy(i => i.BranchId)
                    .Select(g => new { BranchId = g.Key, Total = g.Sum(i => i.Amount) })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Total);

                // 5. Total unpaid installments
                var totalUnpaidGrouped = await context.Installments
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(i => !i.IsPaid)
                    .GroupBy(i => i.BranchId)
                    .Select(g => new { BranchId = g.Key, Total = g.Sum(i => i.Amount) })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Total);

                // 6. Total due (all installments paid + unpaid) for collection rate
                var totalDueGrouped = await context.Installments
                    .IgnoreQueryFilters().AsNoTracking()
                    .GroupBy(i => i.BranchId)
                    .Select(g => new { BranchId = g.Key, Total = g.Sum(i => i.Amount) })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Total);

                // 7. Active enrollments count
                var enrollmentsGrouped = await context.Enrollments
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(e => !e.IsArchived)
                    .GroupBy(e => e.BranchId)
                    .Select(g => new { BranchId = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Count);

                // 8. Distinct student count per branch
                var studentsGrouped = await context.Enrollments
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(e => !e.IsArchived)
                    .GroupBy(e => e.BranchId)
                    .Select(g => new { BranchId = g.Key, Count = g.Select(e => e.StudentId).Distinct().Count() })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Count);

                // 9. Distinct active course count per branch
                var coursesGrouped = await context.Enrollments
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(e => !e.IsArchived)
                    .GroupBy(e => e.BranchId)
                    .Select(g => new { BranchId = g.Key, Count = g.Select(e => e.CourseId).Distinct().Count() })
                    .ToDictionaryAsync(x => x.BranchId, x => x.Count);

                // Map to DTOs
                var summaries = branches.Select(b =>
                {
                    var pd = paymentDetails.TryGetValue(b.Id, out var pv) ? pv : null;
                    return new BranchSummaryDto
                    {
                        BranchId = b.Id,
                        BranchName = b.Name,
                        TotalPayments = pd?.Total ?? 0m,
                        CashPayments = pd?.Cash ?? 0m,
                        VisaPayments = pd?.Visa ?? 0m,
                        VodafoneCashPayments = pd?.VodafoneCash ?? 0m,
                        OtherMethodPayments = pd?.Other ?? 0m,
                        OtherIncome = otherIncomeGrouped.TryGetValue(b.Id, out var incVal) ? incVal : 0m,
                        TotalExpenses = expensesGrouped.TryGetValue(b.Id, out var expVal) ? expVal : 0m,
                        OverdueInstallments = overdueGrouped.TryGetValue(b.Id, out var overVal) ? overVal : 0m,
                        TotalUnpaidInstallments = totalUnpaidGrouped.TryGetValue(b.Id, out var unpVal) ? unpVal : 0m,
                        TotalDue = totalDueGrouped.TryGetValue(b.Id, out var dueVal) ? dueVal : 0m,
                        ActiveEnrollmentsCount = enrollmentsGrouped.TryGetValue(b.Id, out var enrVal) ? enrVal : 0,
                        StudentCount = studentsGrouped.TryGetValue(b.Id, out var stuVal) ? stuVal : 0,
                        CourseCount = coursesGrouped.TryGetValue(b.Id, out var crsVal) ? crsVal : 0
                    };
                }).ToList();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    BranchSummaries = new ObservableCollection<BranchSummaryDto>(summaries);

                    // Compute overall totals
                    OverallIncome = summaries.Sum(s => s.TotalIncome);
                    OverallExpenses = summaries.Sum(s => s.TotalExpenses);
                    OverallNet = OverallIncome - OverallExpenses;
                    OverallOutstanding = summaries.Sum(s => s.TotalUnpaidInstallments);
                    OverallOverdue = summaries.Sum(s => s.OverdueInstallments);
                    OverallCash = summaries.Sum(s => s.CashPayments);
                    OverallVisa = summaries.Sum(s => s.VisaPayments);
                    OverallVodafoneCash = summaries.Sum(s => s.VodafoneCashPayments);
                    OverallStudents = summaries.Sum(s => s.StudentCount);
                    OverallCourses = summaries.Sum(s => s.CourseCount);
                    var totalDueAll = summaries.Sum(s => s.TotalDue);
                    OverallCollectionRate = totalDueAll > 0 ? Math.Round((totalDueAll - OverallOutstanding) / totalDueAll * 100, 1) : 100;
                });
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error loading branch summaries for audit");
            _dialogService.ShowError("فشل تحميل بيانات جرد الفروع.");
        }
        finally
        {
            sw.Stop();
            IsLoading = false;
        }
    }

    private async Task LoadBranchDetailsAsync(BranchSummaryDto? branchSummary)
    {
        if (branchSummary == null)
        {
            SelectedBranchPayments.Clear();
            SelectedBranchExpenses.Clear();
            SelectedBranchInstallments.Clear();
            return;
        }

        IsDetailsLoading = true;
        try
        {
            var branchId = branchSummary.BranchId;
            var start = StartDate.Date;
            var end = EndDate?.Date.AddDays(1) ?? StartDate.Date.AddDays(1);
            var today = DateTime.Today;

            await Task.Run(async () =>
            {
                using var context = _contextFactory();

                // 1. Fetch payments
                var payments = await context.Payments
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Include(p => p.User)
                    .Include(p => p.Enrollment)
                        .ThenInclude(e => e.Student)
                    .Include(p => p.Enrollment)
                        .ThenInclude(e => e.Course)
                    .Where(p => p.BranchId == branchId && p.PaymentDate >= start && p.PaymentDate < end && !p.IsVoided)
                    .OrderByDescending(p => p.PaymentDate)
                    .Select(p => new DetailedPaymentDto
                    {
                        Id = p.Id,
                        PaymentDate = p.PaymentDate,
                        Amount = p.Amount,
                        ReceiptNumber = p.ReceiptNumber,
                        Method = p.Method,
                        Note = p.Note,
                        StudentName = p.Enrollment != null && p.Enrollment.Student != null ? p.Enrollment.Student.Name : "غير معروف",
                        CourseName = p.Enrollment != null && p.Enrollment.Course != null ? p.Enrollment.Course.Name : "عام",
                        Username = p.User != null ? p.User.Username : "النظام"
                    })
                    .ToListAsync();

                // 2. Fetch expenses
                var expenses = await context.Expenses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Include(e => e.User)
                    .Include(e => e.Course)
                    .Where(e => e.BranchId == branchId && e.Date >= start && e.Date < end && !e.IsVoided)
                    .OrderByDescending(e => e.Date)
                    .Select(e => new DetailedExpenseDto
                    {
                        Id = e.Id,
                        Date = e.Date,
                        Title = e.Title,
                        Amount = e.Amount,
                        Method = e.Method,
                        IsIncome = e.IsIncome,
                        Description = e.Description,
                        CourseName = e.Course != null ? e.Course.Name : "",
                        Username = e.User != null ? e.User.Username : "النظام"
                    })
                    .ToListAsync();

                // 3. Fetch unpaid installments
                var installments = await context.Installments
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Include(i => i.Enrollment)
                        .ThenInclude(e => e.Student)
                    .Include(i => i.Enrollment)
                        .ThenInclude(e => e.Course)
                    .Where(i => i.BranchId == branchId && !i.IsPaid)
                    .OrderBy(i => i.DueDate)
                    .Select(i => new DetailedInstallmentDto
                    {
                        Id = i.Id,
                        DueDate = i.DueDate,
                        Amount = i.Amount,
                        StudentName = i.Enrollment != null && i.Enrollment.Student != null ? i.Enrollment.Student.Name : "غير معروف",
                        CourseName = i.Enrollment != null && i.Enrollment.Course != null ? i.Enrollment.Course.Name : "غير معروف",
                        IsOverdue = i.DueDate < today
                    })
                    .ToListAsync();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    SelectedBranchPayments = new ObservableCollection<DetailedPaymentDto>(payments);
                    SelectedBranchExpenses = new ObservableCollection<DetailedExpenseDto>(expenses);
                    SelectedBranchInstallments = new ObservableCollection<DetailedInstallmentDto>(installments);
                });
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error loading branch details for audit");
            _dialogService.ShowError("فشل تحميل الحركات التفصيلية للفرع.");
        }
        finally
        {
            IsDetailsLoading = false;
        }
    }

    [RelayCommand]
    public async Task Export()
    {
        if (BranchSummaries.Count == 0)
        {
            _dialogService.ShowWarning("لا توجد بيانات لتصديرها.");
            return;
        }

        try
        {
            var saveFileDialog = new SaveFileDialog
            {
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                FileName = $"جرد_الحسابات_العام_{DateTime.Now:yyyyMMdd}.xlsx",
                Title = "تصدير جرد الحسابات إلى إكسيل"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                await Task.Run(async () =>
                {
                    var end = EndDate?.Date.AddDays(1) ?? StartDate.Date.AddDays(1);
                    using var workbook = new XLWorkbook();

                    // Sheet 1: Consolidated Summary
                    var summarySheet = workbook.Worksheets.Add("ملخص الفروع العام");
                    summarySheet.RightToLeft = true;

                    // Title block
                    var titleRange = summarySheet.Range(1, 1, 1, 8);
                    titleRange.Merge();
                    titleRange.Value = $"تقرير جرد الحسابات العام لجميع الفروع ({GetPeriodText()})";
                    titleRange.Style.Font.Bold = true;
                    titleRange.Style.Font.FontSize = 16;
                    titleRange.Style.Font.FontColor = XLColor.White;
                    titleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    titleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1B365D"); // Deep Navy Blue

                    // Subtitle info
                    var dateRangeVal = $"الفترة: من {StartDate:yyyy/MM/dd} إلى {EndDate:yyyy/MM/dd}";
                    var subtitleRange = summarySheet.Range(2, 1, 2, 8);
                    subtitleRange.Merge();
                    subtitleRange.Value = dateRangeVal;
                    subtitleRange.Style.Font.Italic = true;
                    subtitleRange.Style.Font.FontSize = 11;
                    subtitleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                    // Headers
                    string[] headers = {
                        "اسم الفرع",
                        "إجمالي المقبوضات (أقساط)",
                        "إيرادات أخرى",
                        "إجمالي الإيرادات",
                        "إجمالي المصروفات",
                        "صافي الربح",
                        "الديون المتأخرة",
                        "إجمالي المستحقات المتبقية"
                    };

                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = summarySheet.Cell(4, i + 1);
                        cell.Value = headers[i];
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#2E5B88");
                        cell.Style.Font.FontColor = XLColor.White;
                        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    }

                    int row = 5;
                    foreach (var summary in BranchSummaries)
                    {
                        summarySheet.Cell(row, 1).Value = summary.BranchName;
                        summarySheet.Cell(row, 2).Value = (double)summary.TotalPayments;
                        summarySheet.Cell(row, 3).Value = (double)summary.OtherIncome;
                        summarySheet.Cell(row, 4).Value = (double)summary.TotalIncome;
                        summarySheet.Cell(row, 5).Value = (double)summary.TotalExpenses;
                        summarySheet.Cell(row, 6).Value = (double)summary.NetProfit;
                        summarySheet.Cell(row, 7).Value = (double)summary.OverdueInstallments;
                        summarySheet.Cell(row, 8).Value = (double)summary.TotalUnpaidInstallments;

                        // Formatting numbers
                        for (int col = 2; col <= 8; col++)
                        {
                            var cell = summarySheet.Cell(row, col);
                            cell.Style.NumberFormat.Format = "#,##0.00";
                            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                        }

                        // Style profit cell differently if negative
                        var profitCell = summarySheet.Cell(row, 6);
                        if (summary.NetProfit < 0)
                        {
                            profitCell.Style.Font.FontColor = XLColor.Red;
                            profitCell.Style.Font.Bold = true;
                        }
                        else
                        {
                            profitCell.Style.Font.FontColor = XLColor.DarkGreen;
                        }

                        // Add borders
                        for (int col = 1; col <= 8; col++)
                        {
                            summarySheet.Cell(row, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        }

                        row++;
                    }

                    // Total row
                    summarySheet.Cell(row, 1).Value = "الإجمالي العام";
                    summarySheet.Cell(row, 1).Style.Font.Bold = true;
                    summarySheet.Cell(row, 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF5");

                    summarySheet.Cell(row, 2).Value = (double)BranchSummaries.Sum(s => s.TotalPayments);
                    summarySheet.Cell(row, 3).Value = (double)BranchSummaries.Sum(s => s.OtherIncome);
                    summarySheet.Cell(row, 4).Value = (double)BranchSummaries.Sum(s => s.TotalIncome);
                    summarySheet.Cell(row, 5).Value = (double)BranchSummaries.Sum(s => s.TotalExpenses);
                    summarySheet.Cell(row, 6).Value = (double)BranchSummaries.Sum(s => s.NetProfit);
                    summarySheet.Cell(row, 7).Value = (double)BranchSummaries.Sum(s => s.OverdueInstallments);
                    summarySheet.Cell(row, 8).Value = (double)BranchSummaries.Sum(s => s.TotalUnpaidInstallments);

                    for (int col = 2; col <= 8; col++)
                    {
                        var cell = summarySheet.Cell(row, col);
                        cell.Style.Font.Bold = true;
                        cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EEF5");
                        cell.Style.NumberFormat.Format = "#,##0.00";
                        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                        cell.Style.Border.OutsideBorder = XLBorderStyleValues.Double;
                    }
                    summarySheet.Cell(row, 1).Style.Border.OutsideBorder = XLBorderStyleValues.Double;

                    summarySheet.Columns().AdjustToContents();

                    // Optional: Fetch detailed sheets for each branch (makes the report complete and ultimate premium!)
                    using var context = _contextFactory();
                    var today = DateTime.Today;

                    foreach (var branch in BranchSummaries)
                    {
                        var sheetName = branch.BranchName.Length > 30 ? branch.BranchName.Substring(0, 30) : branch.BranchName;
                        // Avoid special characters in sheet name
                        sheetName = string.Concat(sheetName.Split(Path.GetInvalidFileNameChars()));
                        var detailSheet = workbook.Worksheets.Add(sheetName);
                        detailSheet.RightToLeft = true;

                        // Title
                        var bTitle = detailSheet.Range(1, 1, 1, 6);
                        bTitle.Merge();
                        bTitle.Value = $"تقرير حسابات تفصيلي: {branch.BranchName}";
                        bTitle.Style.Font.Bold = true;
                        bTitle.Style.Font.FontSize = 14;
                        bTitle.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        bTitle.Style.Fill.BackgroundColor = XLColor.FromHtml("#4F81BD");
                        bTitle.Style.Font.FontColor = XLColor.White;

                        // Income/Expense/Net mini-summary
                        detailSheet.Cell(3, 1).Value = "إجمالي الإيرادات";
                        detailSheet.Cell(3, 1).Style.Font.Bold = true;
                        detailSheet.Cell(3, 2).Value = (double)branch.TotalIncome;
                        detailSheet.Cell(3, 2).Style.NumberFormat.Format = "#,##0.00";

                        detailSheet.Cell(3, 4).Value = "إجمالي المصروفات";
                        detailSheet.Cell(3, 4).Style.Font.Bold = true;
                        detailSheet.Cell(3, 5).Value = (double)branch.TotalExpenses;
                        detailSheet.Cell(3, 5).Style.NumberFormat.Format = "#,##0.00";

                        detailSheet.Cell(4, 1).Value = "صافي الدخل";
                        detailSheet.Cell(4, 1).Style.Font.Bold = true;
                        detailSheet.Cell(4, 2).Value = (double)branch.NetProfit;
                        detailSheet.Cell(4, 2).Style.NumberFormat.Format = "#,##0.00";
                        detailSheet.Cell(4, 2).Style.Font.Bold = true;
                        detailSheet.Cell(4, 2).Style.Font.FontColor = branch.NetProfit >= 0 ? XLColor.Green : XLColor.Red;

                        // 1. SECTION PAYMENTS
                        detailSheet.Cell(6, 1).Value = "تفاصيل المقبوضات (الواردات)";
                        detailSheet.Cell(6, 1).Style.Font.Bold = true;
                        detailSheet.Cell(6, 1).Style.Font.FontSize = 12;

                        string[] payHeaders = { "التاريخ", "رقم الإيصال", "اسم المتدرب", "الدورة", "المبلغ", "المحصل" };
                        for (int i = 0; i < payHeaders.Length; i++)
                        {
                            var cell = detailSheet.Cell(7, i + 1);
                            cell.Value = payHeaders[i];
                            cell.Style.Font.Bold = true;
                            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E1F2");
                            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        }

                        // Load payments query ignoring query filters
                        var payments = await context.Payments
                            .IgnoreQueryFilters()
                            .AsNoTracking()
                            .Include(p => p.User)
                            .Include(p => p.Enrollment).ThenInclude(e => e.Student)
                            .Include(p => p.Enrollment).ThenInclude(e => e.Course)
                            .Where(p => p.BranchId == branch.BranchId && p.PaymentDate >= StartDate.Date && p.PaymentDate < end && !p.IsVoided)
                            .OrderBy(p => p.PaymentDate)
                            .ToListAsync();

                        int curRow = 8;
                        foreach (var pay in payments)
                        {
                            detailSheet.Cell(curRow, 1).Value = pay.PaymentDate.ToString("yyyy/MM/dd HH:mm");
                            detailSheet.Cell(curRow, 2).Value = pay.ReceiptNumber;
                            detailSheet.Cell(curRow, 3).Value = pay.Enrollment?.Student?.Name ?? "غير معروف";
                            detailSheet.Cell(curRow, 4).Value = pay.Enrollment?.Course?.Name ?? "عام";
                            detailSheet.Cell(curRow, 5).Value = (double)pay.Amount;
                            detailSheet.Cell(curRow, 5).Style.NumberFormat.Format = "#,##0.00";
                            detailSheet.Cell(curRow, 6).Value = pay.User?.Username ?? "النظام";

                            for (int col = 1; col <= 6; col++)
                                detailSheet.Cell(curRow, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                            curRow++;
                        }

                        // 2. SECTION EXPENSES
                        curRow += 2;
                        detailSheet.Cell(curRow, 1).Value = "تفاصيل المصروفات والإيرادات الإضافية";
                        detailSheet.Cell(curRow, 1).Style.Font.Bold = true;
                        detailSheet.Cell(curRow, 1).Style.Font.FontSize = 12;

                        curRow++;
                        string[] expHeaders = { "التاريخ", "البند", "البيان / الوصف", "المبلغ", "النوع", "المسجل" };
                        for (int i = 0; i < expHeaders.Length; i++)
                        {
                            var cell = detailSheet.Cell(curRow, i + 1);
                            cell.Value = expHeaders[i];
                            cell.Style.Font.Bold = true;
                            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#FFF2CC");
                            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                        }

                        // Load expenses ignoring filters
                        var expenses = await context.Expenses
                            .IgnoreQueryFilters()
                            .AsNoTracking()
                            .Include(e => e.User)
                            .Where(e => e.BranchId == branch.BranchId && e.Date >= StartDate.Date && e.Date < end && !e.IsVoided)
                            .OrderBy(e => e.Date)
                            .ToListAsync();

                        curRow++;
                        foreach (var exp in expenses)
                        {
                            detailSheet.Cell(curRow, 1).Value = exp.Date.ToString("yyyy/MM/dd HH:mm");
                            detailSheet.Cell(curRow, 2).Value = exp.Title;
                            detailSheet.Cell(curRow, 3).Value = exp.Description ?? "-";
                            detailSheet.Cell(curRow, 4).Value = (double)exp.Amount;
                            detailSheet.Cell(curRow, 4).Style.NumberFormat.Format = "#,##0.00";
                            detailSheet.Cell(curRow, 5).Value = exp.IsIncome ? "إيراد إضافي" : "مصروف";
                            detailSheet.Cell(curRow, 5).Style.Font.Bold = true;
                            detailSheet.Cell(curRow, 5).Style.Font.FontColor = exp.IsIncome ? XLColor.Green : XLColor.Red;
                            detailSheet.Cell(curRow, 6).Value = exp.User?.Username ?? "النظام";

                            for (int col = 1; col <= 6; col++)
                                detailSheet.Cell(curRow, col).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                            curRow++;
                        }

                        detailSheet.Columns().AdjustToContents();
                    }

                    workbook.SaveAs(saveFileDialog.FileName);

                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        _dialogService.ShowInfo("تم تصدير جرد الحسابات التفصيلي بنجاح!");
                    });
                });
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error exporting branch audit");
            _dialogService.ShowError($"حدث خطأ أثناء التصدير: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task Print()
    {
        if (BranchSummaries.Count == 0) return;

        try
        {
            await Task.Run(() =>
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    PrintAuditDocument();
                });
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error printing branch audit report");
            _dialogService.ShowError($"حدث خطأ أثناء الطباعة: {ex.Message}");
        }
    }

    private void PrintAuditDocument()
    {
        try
        {
            PrintDialog printDialog = new PrintDialog();
            if (printDialog.ShowDialog() == true)
            {
                FlowDocument doc = new FlowDocument
                {
                    PageHeight = printDialog.PrintableAreaHeight,
                    PageWidth = printDialog.PrintableAreaWidth,
                    PagePadding = new Thickness(40),
                    ColumnWidth = printDialog.PrintableAreaWidth,
                    FontFamily = new FontFamily("Segoe UI"),
                    FlowDirection = FlowDirection.RightToLeft
                };

                // 1. Header Block
                Table headerTable = new Table { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 20) };
                headerTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
                headerTable.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
                headerTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

                TableRowGroup headerGroup = new TableRowGroup();
                TableRow headerRow = new TableRow();

                // Logo placeholder
                var logoCell = new TableCell();
                try
                {
                    Image logo = new Image { Height = 50, HorizontalAlignment = HorizontalAlignment.Right };
                    var logoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Images", "brand_logo.jpg");
                    if (File.Exists(logoPath))
                    {
                        BitmapImage bi = new BitmapImage();
                        bi.BeginInit();
                        bi.UriSource = new Uri(logoPath);
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.EndInit();
                        logo.Source = bi;
                        logoCell.Blocks.Add(new BlockUIContainer(logo));
                    }
                }
                catch { }
                headerRow.Cells.Add(logoCell);

                // Title
                var titleStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                titleStack.Children.Add(new TextBlock { Text = _configService.CenterName, FontSize = 16, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
                titleStack.Children.Add(new TextBlock { Text = "تقرير جرد الحسابات العام للفروع", FontSize = 14, Foreground = Brushes.DimGray, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0) });
                titleStack.Children.Add(new TextBlock { Text = $"الفترة: من {StartDate:yyyy/MM/dd} إلى {EndDate:yyyy/MM/dd}", FontSize = 10, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center });
                headerRow.Cells.Add(new TableCell(new BlockUIContainer(titleStack)));

                // Date
                var dateStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                dateStack.Children.Add(new TextBlock { Text = "تاريخ الطباعة:", FontWeight = FontWeights.Bold, FontSize = 10 });
                dateStack.Children.Add(new TextBlock { Text = DateTime.Now.ToString("yyyy/MM/dd HH:mm"), FontSize = 10 });
                headerRow.Cells.Add(new TableCell(new BlockUIContainer(dateStack)));

                headerGroup.Rows.Add(headerRow);
                headerTable.RowGroups.Add(headerGroup);
                doc.Blocks.Add(headerTable);

                // 2. Summary KPI Box Row
                Table summaryBoxesTable = new Table { CellSpacing = 10, Margin = new Thickness(0, 0, 0, 20) };
                for (int i = 0; i < 4; i++) summaryBoxesTable.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });

                TableRowGroup summaryGroup = new TableRowGroup();
                TableRow summaryRow = new TableRow();

                summaryRow.Cells.Add(CreatePrintSummaryCell("إجمالي المقبوضات العام", OverallIncome, Brushes.Green));
                summaryRow.Cells.Add(CreatePrintSummaryCell("إجمالي المصروفات العام", OverallExpenses, Brushes.Red));
                summaryRow.Cells.Add(CreatePrintSummaryCell("صافي الدخل العام", OverallNet, Brushes.Blue));
                summaryRow.Cells.Add(CreatePrintSummaryCell("المستحقات المتبقية العام", OverallOutstanding, Brushes.DarkGoldenrod));

                summaryGroup.Rows.Add(summaryRow);
                summaryBoxesTable.RowGroups.Add(summaryGroup);
                doc.Blocks.Add(summaryBoxesTable);

                // 3. Main Data Table
                Table dataTable = new Table { CellSpacing = 0, BorderBrush = Brushes.Black, BorderThickness = new Thickness(0.5) };
                dataTable.Columns.Add(new TableColumn { Width = new GridLength(1.5, GridUnitType.Star) }); // Branch
                dataTable.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) }); // Income
                dataTable.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) }); // Expenses
                dataTable.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) }); // Net
                dataTable.Columns.Add(new TableColumn { Width = new GridLength(1.2, GridUnitType.Star) }); // Unpaid
                dataTable.Columns.Add(new TableColumn { Width = new GridLength(0.8, GridUnitType.Star) }); // Enrollments

                TableRowGroup dataGroup = new TableRowGroup();
                TableRow dataHeader = new TableRow { Background = Brushes.LightGray };
                dataHeader.Cells.Add(CreatePrintHeaderCell("اسم الفرع"));
                dataHeader.Cells.Add(CreatePrintHeaderCell("إجمالي الإيرادات"));
                dataHeader.Cells.Add(CreatePrintHeaderCell("إجمالي المصروفات"));
                dataHeader.Cells.Add(CreatePrintHeaderCell("صافي الدخل"));
                dataHeader.Cells.Add(CreatePrintHeaderCell("المستحقات المتبقية"));
                dataHeader.Cells.Add(CreatePrintHeaderCell("الاشتراكات"));
                dataGroup.Rows.Add(dataHeader);

                bool alt = false;
                foreach (var branch in BranchSummaries)
                {
                    TableRow row = new TableRow { Background = alt ? Brushes.WhiteSmoke : Brushes.White };
                    row.Cells.Add(CreatePrintTextCell(branch.BranchName, bold: true));
                    row.Cells.Add(CreatePrintTextCell(branch.TotalIncome.ToString("N2")));
                    row.Cells.Add(CreatePrintTextCell(branch.TotalExpenses.ToString("N2")));
                    row.Cells.Add(CreatePrintTextCell(branch.NetProfit.ToString("N2"), branch.NetProfit >= 0 ? Brushes.Green : Brushes.Red, true));
                    row.Cells.Add(CreatePrintTextCell(branch.TotalUnpaidInstallments.ToString("N2")));
                    row.Cells.Add(CreatePrintTextCell(branch.ActiveEnrollmentsCount.ToString()));

                    dataGroup.Rows.Add(row);
                    alt = !alt;
                }

                // Add Grand Total Row
                TableRow totalRow = new TableRow { Background = Brushes.Gainsboro };
                totalRow.Cells.Add(CreatePrintTextCell("الإجمالي العام", bold: true));
                totalRow.Cells.Add(CreatePrintTextCell(OverallIncome.ToString("N2"), bold: true));
                totalRow.Cells.Add(CreatePrintTextCell(OverallExpenses.ToString("N2"), bold: true));
                totalRow.Cells.Add(CreatePrintTextCell(OverallNet.ToString("N2"), OverallNet >= 0 ? Brushes.Green : Brushes.Red, true));
                totalRow.Cells.Add(CreatePrintTextCell(OverallOutstanding.ToString("N2"), bold: true));
                totalRow.Cells.Add(CreatePrintTextCell(BranchSummaries.Sum(s => s.ActiveEnrollmentsCount).ToString(), bold: true));
                dataGroup.Rows.Add(totalRow);

                dataTable.RowGroups.Add(dataGroup);
                doc.Blocks.Add(dataTable);

                // 4. Footer signatures
                StackPanel footer = new StackPanel { Margin = new Thickness(0, 40, 0, 0) };
                Grid sigGrid = new Grid();
                sigGrid.ColumnDefinitions.Add(new ColumnDefinition());
                sigGrid.ColumnDefinitions.Add(new ColumnDefinition());

                StackPanel leftSig = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                leftSig.Children.Add(new TextBlock { Text = "توقيع المحاسب / المراجع", FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
                leftSig.Children.Add(new TextBlock { Text = ".....................................", Margin = new Thickness(0, 25, 0, 0) });
                Grid.SetColumn(leftSig, 0);

                StackPanel rightSig = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                rightSig.Children.Add(new TextBlock { Text = "توقيع المدير العام", FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
                rightSig.Children.Add(new TextBlock { Text = ".....................................", Margin = new Thickness(0, 25, 0, 0) });
                Grid.SetColumn(rightSig, 1);

                sigGrid.Children.Add(leftSig);
                sigGrid.Children.Add(rightSig);
                footer.Children.Add(sigGrid);

                footer.Children.Add(new Border { Height = 0.5, Background = Brushes.Gray, Margin = new Thickness(0, 25, 0, 10) });
                footer.Children.Add(new TextBlock { Text = "تم استخراج هذا التقرير من الحسابات العامة لجميع الفروع بطلب من إدارة النظام.", FontSize = 8, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center });

                doc.Blocks.Add(new BlockUIContainer(footer));

                printDialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, "جرد حسابات الفروع العام");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطأ في الطباعة: {ex.Message}");
        }
    }

    private TableCell CreatePrintSummaryCell(string title, decimal value, Brush color)
    {
        var border = new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.5),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(8),
            Background = Brushes.WhiteSmoke
        };

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 10, Foreground = Brushes.DimGray, HorizontalAlignment = HorizontalAlignment.Center });
        stack.Children.Add(new TextBlock { Text = value.ToString("N2"), FontSize = 13, FontWeight = FontWeights.Bold, Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });

        border.Child = stack;
        return new TableCell(new BlockUIContainer(border));
    }

    private TableCell CreatePrintHeaderCell(string text)
    {
        return new TableCell(new Paragraph(new Run(text) { FontWeight = FontWeights.Bold }))
        {
            Padding = new Thickness(5),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0, 0, 0, 1),
            TextAlignment = TextAlignment.Center
        };
    }

    private TableCell CreatePrintTextCell(string text, Brush? color = null, bool bold = false)
    {
        var p = new Paragraph(new Run(text) { Foreground = color ?? Brushes.Black });
        if (bold) p.FontWeight = FontWeights.Bold;
        return new TableCell(p)
        {
            Padding = new Thickness(5),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0.5),
            TextAlignment = TextAlignment.Center
        };
    }

    private string GetPeriodText()
    {
        return SelectedPeriod switch
        {
            ReportPeriod.Daily => "يومي",
            ReportPeriod.Weekly => "أسبوعي",
            ReportPeriod.Monthly => "شهري",
            ReportPeriod.Yearly => "سنوي",
            ReportPeriod.YearToDate => "منذ بداية السنة",
            ReportPeriod.AllTime => "تراكمي (الكل)",
            ReportPeriod.Custom => "فترة مخصصة",
            _ => ""
        };
    }
}
