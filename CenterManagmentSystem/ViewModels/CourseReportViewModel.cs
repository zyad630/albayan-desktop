using System.Collections.ObjectModel;
using System.Threading;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Generic;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel;

namespace CenterManagmentSystem.ViewModels;

public partial class CourseReportViewModel : ObservableObject
{
    private const decimal PaidTolerance = 0.05m;

    private readonly Course _course;
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;
    private readonly ISecurityService _securityService;
    private readonly IReportPrintService? _reportPrintService;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _pageSize = 200;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _currentPage = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private int _totalRows;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private int _selectedTabIndex;

    [ObservableProperty]
    private DateTime? _courseStartDate;

    [ObservableProperty]
    private int _totalStudents;

    [ObservableProperty]
    private int _paidStudentsCount;

    [ObservableProperty]
    private int _overdueStudentsCount;

    [ObservableProperty]
    private decimal _totalAgreed;

    [ObservableProperty]
    private decimal _totalPaid;

    [ObservableProperty]
    private decimal _totalRemaining;

    [ObservableProperty]
    private ObservableCollection<CourseStudentStatusRow> _allStudents = new();

    [ObservableProperty]
    private ObservableCollection<CourseStudentStatusRow> _overdueStudents = new();

    [ObservableProperty]
    private ObservableCollection<CourseStudentStatusRow> _paidStudents = new();

    public string Title => $"تقرير الدورة - {_course.Name}";

    private CancellationTokenSource? _loadCts;

    public CourseReportViewModel(Course course, Func<AppDbContext> contextFactory, IDialogService dialogService, IGlobalState globalState, ISecurityService securityService)
    {
        _course = course;
        _contextFactory = contextFactory;
        _dialogService = dialogService;
        _globalState = globalState;
        _securityService = securityService;
        _reportPrintService = App.Current.Services.GetService(typeof(IReportPrintService)) as IReportPrintService;

        _ = LoadAsync();
    }

    [RelayCommand]
    public async Task PrintReport()
    {
        if (_reportPrintService == null)
        {
            _dialogService.ShowError("خدمة الطباعة غير متاحة.");
            return;
        }

        try
        {
            var rows = SelectedTabIndex == 1 ? OverdueStudents.ToList() :
                       SelectedTabIndex == 2 ? PaidStudents.ToList() :
                       AllStudents.ToList();

            if (!rows.Any())
            {
                _dialogService.ShowWarning("لا توجد بيانات للطباعة.");
                return;
            }

            await _reportPrintService.PrintCourseStatusReportAsync(rows, _course.Name);
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في الطباعة: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task ExportExcel()
    {
        var rows = SelectedTabIndex == 1 ? OverdueStudents :
                   SelectedTabIndex == 2 ? PaidStudents :
                   AllStudents;

        if (rows.Count == 0) return;

        try
        {
            var exportData = rows.Select((r, idx) => new 
            {
                م = idx + 1,
                اسم_المتدرب = r.StudentName,
                رقم_الهاتف = r.Phone,
                هاتف_ولي_الأمر = r.ParentPhone,
                العنوان = r.Address,
                الرقم_القومي = r.NationalId,
                تاريخ_البداية = r.StartDate.ToString("yyyy-MM-dd"),
                إجمالي_الاتفاق = r.TotalAgreed,
                المدفوع = r.TotalPaid,
                المتبقي = r.Remaining,
                عدد_الأقساط = r.TotalInstallmentsCount,
                أقساط_مدفوعة = r.PaidInstallmentsCount,
                أقساط_متأخرة = r.OverdueInstallmentsCount,
                فاضل_له = r.RemainingInstallmentsCount,
                رقم_القسط = r.NextInstallmentNumber,
                قيمة_القسط = r.InstallmentAmount,
                المدفوع_من_القسط = r.SurplusPaid,
                المتبقي_من_القسط = r.NextInstallmentRemaining,
                تاريخ_الاستحقاق_القادم = r.NextDueDate?.ToString("yyyy-MM-dd") ?? ""
            });

            var exportService = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IExportService>(App.Current.Services);
            var result = await exportService.ExportToExcelAsync(exportData, "CourseStatus", $"تقرير حالة الدورة - {_course.Name}");
            if (result.Success) _dialogService.ShowInfo(result.Message);
            else _dialogService.ShowError(result.Message);
        }
        catch (Exception ex)
        {
            _dialogService.ShowError("خطأ في التصدير: " + ex.Message);
        }
    }

    [RelayCommand]
    public void GoBack()
    {
        // Return to reports screen
        var vm = App.Current.Services.GetService(typeof(ReportViewModel)) as ReportViewModel;
        if (vm != null)
        {
            WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        var oldCts = _loadCts;
        try { oldCts?.Cancel(); } catch { }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;

        IsLoading = true;
        try
        {
            using var context = _contextFactory();

            var today = DateTime.Today;
            var baseQuery = context.Enrollments
                .AsNoTracking()
                .Where(e => e.CourseId == _course.Id && !e.IsArchived);

            var stats = await baseQuery
                .Select(e => new
                {
                    e.StartDate,
                    TotalAgreed = e.TotalAgreedPrice,
                    TotalPenalties = 0m, // Penalties disabled
                    TotalPaid = context.Payments
                        .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                        .Sum(p => (decimal?)p.Amount) ?? 0m,
                    HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today)
                })
                .ToListAsync(token);

            TotalStudents = stats.Count;
            CourseStartDate = stats.Count == 0 ? null : stats.Min(x => (DateTime?)x.StartDate);
            // Penalties disabled: use agreed price only
            TotalAgreed = stats.Sum(x => x.TotalAgreed);
            TotalPaid = stats.Sum(x => x.TotalPaid);
            var remaining = TotalAgreed - TotalPaid;
            TotalRemaining = remaining < 0 ? 0 : remaining;

            OverdueStudentsCount = stats.Count(x => x.HasOverdue);
            PaidStudentsCount = stats.Count(x => (x.TotalAgreed - x.TotalPaid) <= PaidTolerance);

            await LoadCurrentTabPageAsync(context, token);
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل تحميل تقرير الدورة: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                try { cts.Dispose(); } catch { }
            }
        }
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        CurrentPage = 1;
        _ = LoadPageAsync();
    }

    private bool CanPrevPage() => !IsLoading && CurrentPage > 1;
    private bool CanNextPage() => !IsLoading && CurrentPage < TotalPages;

    [RelayCommand(CanExecute = nameof(CanPrevPage))]
    private async Task PrevPage()
    {
        if (CurrentPage <= 1) return;
        CurrentPage--;
        await LoadPageAsync();
    }

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    private async Task NextPage()
    {
        if (CurrentPage >= TotalPages) return;
        CurrentPage++;
        await LoadPageAsync();
    }

    private async Task LoadPageAsync()
    {
        var oldCts = _loadCts;
        try { oldCts?.Cancel(); } catch { }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;

        IsLoading = true;
        try
        {
            using var context = _contextFactory();
            await LoadCurrentTabPageAsync(context, token);
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل تحميل بيانات التقرير: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private IQueryable<CourseStudentStatusRow> BuildRowsQuery(AppDbContext context)
    {
        var today = DateTime.Today;
        return context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == _course.Id && !e.IsArchived)
            .Select(e => new
            {
                Enrollment = e,
                TotalPaid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .Select(x => new
            {
                x.Enrollment,
                x.TotalPaid,
                NextInstallment = x.Enrollment.Installments
                    .Where(i => !i.IsPaid)
                    .OrderBy(i => i.DueDate)
                    .Select(i => new { i.Amount, i.DueDate })
                    .FirstOrDefault(),
                PaidInstallmentsSum = x.Enrollment.Installments
                    .Where(i => i.IsPaid)
                    .Sum(i => (decimal?)i.Amount) ?? 0m
            })
            .Select(x => new CourseStudentStatusRow
            {
                StudentId = x.Enrollment.StudentId,
                StudentName = x.Enrollment.Student.Name ?? "-",
                StudentCode = x.Enrollment.Student.Code ?? "-",
                Phone = x.Enrollment.Student.Phone ?? "",
                ParentPhone = x.Enrollment.Student.ParentPhone ?? "",
                Address = x.Enrollment.Student.Address ?? "",
                NationalId = x.Enrollment.Student.NationalId ?? "",
                StartDate = x.Enrollment.StartDate,
                // Penalties disabled: Total Required = Agreed only
                TotalAgreed = x.Enrollment.TotalAgreedPrice,
                TotalPaid = x.TotalPaid,
                Remaining = Math.Max(0, x.Enrollment.TotalAgreedPrice - x.TotalPaid),
                TotalInstallmentsCount = x.Enrollment.Installments.Count(),
                PaidInstallmentsCount = x.Enrollment.Installments.Count(i => i.IsPaid),
                OverdueInstallmentsCount = x.Enrollment.Installments.Count(i => !i.IsPaid && i.DueDate.Date < today),
                NextDueDate = x.NextInstallment != null ? (DateTime?)x.NextInstallment.DueDate : null,
                InstallmentAmount = x.NextInstallment != null 
                    ? x.NextInstallment.Amount 
                    : x.Enrollment.Installments.OrderByDescending(i => i.DueDate).Select(i => i.Amount).FirstOrDefault(),
                SurplusPaid = x.TotalPaid - x.PaidInstallmentsSum,
                NextInstallmentRemaining = x.NextInstallment != null 
                    ? Math.Max(0, x.NextInstallment.Amount - Math.Max(0, x.TotalPaid - x.PaidInstallmentsSum))
                    : 0
            });
    }

    private async Task LoadCurrentTabPageAsync(AppDbContext context, CancellationToken token)
    {
        var q = BuildRowsQuery(context);

        if (SelectedTabIndex == 1)
        {
            q = q.Where(r => r.OverdueInstallmentsCount > 0)
                .OrderByDescending(r => r.OverdueInstallmentsCount)
                .ThenBy(r => r.NextDueDate ?? DateTime.MaxValue)
                .ThenBy(r => r.StudentName);
        }
        else if (SelectedTabIndex == 2)
        {
            q = q.Where(r => r.Remaining <= PaidTolerance)
                .OrderBy(r => r.StudentName);
        }
        else
        {
            q = q.OrderBy(r => r.StudentName);
        }

        var total = await q.CountAsync(token);
        TotalRows = total;
        TotalPages = Math.Max(1, (int)Math.Ceiling(total / (double)Math.Max(1, PageSize)));
        CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);

        var skip = (CurrentPage - 1) * PageSize;
        var page = await q.Skip(skip).Take(PageSize).ToListAsync(token);
        if (token.IsCancellationRequested) return;

        for (int i = 0; i < page.Count; i++)
        {
            var r = page[i];
            r.SequenceNumber = skip + i + 1;
            if (!string.IsNullOrEmpty(r.NationalId))
            {
                r.NationalId = _securityService.Decrypt(r.NationalId);
            }
        }

        if (SelectedTabIndex == 1)
        {
            OverdueStudents = new ObservableCollection<CourseStudentStatusRow>(page);
        }
        else if (SelectedTabIndex == 2)
        {
            PaidStudents = new ObservableCollection<CourseStudentStatusRow>(page);
        }
        else
        {
            AllStudents = new ObservableCollection<CourseStudentStatusRow>(page);
        }
    }
}

public class CourseStudentStatusRow
{
    [DisplayName("م")]
    public int SequenceNumber { get; set; }

    public int StudentId { get; init; }
    
    [DisplayName("اسم المتدرب")]
    public string StudentName { get; init; } = string.Empty;
    
    [DisplayName("الكود")]
    public string StudentCode { get; init; } = string.Empty;
    
    [DisplayName("رقم الهاتف")]
    public string Phone { get; init; } = string.Empty;
    
    [DisplayName("هاتف ولي الأمر")]
    public string ParentPhone { get; init; } = string.Empty;

    [DisplayName("العنوان")]
    public string Address { get; init; } = string.Empty;
    
    [DisplayName("الرقم القومي")]
    public string NationalId { get; set; } = string.Empty;

    [DisplayName("تاريخ البداية")]
    public DateTime StartDate { get; init; }

    [DisplayName("إجمالي الاتفاق")]
    public decimal TotalAgreed { get; init; }

    [DisplayName("المدفوع")]
    public decimal TotalPaid { get; init; }

    [DisplayName("المتبقي")]
    public decimal Remaining { get; init; }

    [DisplayName("عدد الأقساط")]
    public int TotalInstallmentsCount { get; init; }
    
    [DisplayName("أقساط مدفوعة")]
    public int PaidInstallmentsCount { get; init; }

    [DisplayName("أقساط متأخرة")]
    public int OverdueInstallmentsCount { get; init; }
    
    [DisplayName("فاضل له")]
    public int RemainingInstallmentsCount => TotalInstallmentsCount - PaidInstallmentsCount;
    
    [DisplayName("رقم القسط")]
    public int NextInstallmentNumber => RemainingInstallmentsCount > 0 ? PaidInstallmentsCount + 1 : 0;
    
    [DisplayName("قيمة القسط")]
    public decimal InstallmentAmount { get; init; }

    [DisplayName("المتبقي من القسط")]
    public decimal NextInstallmentRemaining { get; init; }

    public decimal SurplusPaid { get; init; }

    [DisplayName("تاريخ الاستحقاق القادم")]
    public DateTime? NextDueDate { get; init; }

    public static CourseStudentStatusRow FromEnrollment(Enrollment e)
    {
        var installments = e.Installments ?? new List<Installment>();

        var totalCount = installments.Count;
        var paidCount = installments.Count(i => i.IsPaid);
        var overdueCount = installments.Count(i => !i.IsPaid && i.DueDate.Date < DateTime.Today);
        var nextDue = installments
            .Where(i => !i.IsPaid)
            .OrderBy(i => i.DueDate)
            .Select(i => (DateTime?)i.DueDate)
            .FirstOrDefault();

        var nextInstallmentAmount = installments
            .Where(i => !i.IsPaid)
            .OrderBy(i => i.DueDate)
            .Select(i => i.Amount)
            .FirstOrDefault();
            
        if (nextInstallmentAmount == 0)
        {
            nextInstallmentAmount = installments.OrderByDescending(i => i.DueDate).Select(i => i.Amount).FirstOrDefault();
        }

        var totalPaid = e.TotalPaid;
        var remaining = e.TotalAgreedPrice - totalPaid;
        if (remaining < 0) remaining = 0;

        var surplusPaid = totalPaid - installments.Where(i => i.IsPaid).Sum(i => i.Amount);
        var nextInstallmentRemaining = Math.Max(0, nextInstallmentAmount - Math.Max(0, surplusPaid));

        return new CourseStudentStatusRow
        {
            StudentId = e.StudentId,
            StudentName = e.Student?.Name ?? "-",
            StudentCode = e.Student?.Code ?? "-",
            Phone = e.Student?.Phone ?? "",
            ParentPhone = e.Student?.ParentPhone ?? "",
            Address = e.Student?.Address ?? "",
            StartDate = e.StartDate,
            TotalAgreed = e.TotalAgreedPrice,
            TotalPaid = totalPaid,
            Remaining = remaining,
            TotalInstallmentsCount = totalCount,
            PaidInstallmentsCount = paidCount,
            OverdueInstallmentsCount = overdueCount,
            NextDueDate = nextDue,
            InstallmentAmount = nextInstallmentAmount,
            NextInstallmentRemaining = nextInstallmentRemaining
        };
    }
}
