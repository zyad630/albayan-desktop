using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using CenterManagmentSystem.Services;
using System.Windows;
using Microsoft.Data.SqlClient;



namespace CenterManagmentSystem.ViewModels;

public enum ReportType
{
    Installments,
    Payments,
    Students,
    CallCenter,
    Receptionist
}

public partial class ReportViewModel : ObservableObject, IDisposable
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly IExportService _exportService;
    private readonly IWhatsAppService? _whatsAppService;
    private readonly ICourseService _courseService;
    private readonly ISecurityService _securityService;

    [ObservableProperty]
    private DateTime? _fromDate;

    [ObservableProperty]
    private DateTime? _toDate;

    [ObservableProperty]
    private Student? _selectedStudent;

    [ObservableProperty]
    private int? _selectedStudentId;

    [ObservableProperty]
    private ObservableCollection<Student> _students = new();

    [ObservableProperty]
    private ObservableCollection<Student> _filteredStudents = new();

    [ObservableProperty]
    private ObservableCollection<Course> _courses = new();

    [ObservableProperty]
    private Course? _selectedCourse;

    [ObservableProperty]
    private bool _showPaid = false;

    [ObservableProperty]
    private InstallmentStatusFilter _statusFilter = InstallmentStatusFilter.All;

    [ObservableProperty]
    private ObservableCollection<Installment> _results = new();

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private int _pageSize = 50;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private int _totalResults;

    private readonly IReportPrintService? _reportPrintService;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;
    private readonly Func<Course, CourseReportViewModel> _courseReportFactory;



    private readonly System.Threading.SemaphoreSlim _dbSemaphore = new(1, 1);
    private CancellationTokenSource? _filterCts;

    private readonly System.Threading.SemaphoreSlim _studentsSemaphore = new(1, 1);
    private CancellationTokenSource? _studentsCts;

    private const int MaxStudentsInCourseDropdown = 2000;

    private bool _isDisposed;

    private bool _isInitialized;
    private bool _suppressAutoFilter;

    [ObservableProperty]
    private ReportType _selectedReportType = ReportType.Installments;

    [ObservableProperty]
    private string _addressFilter = string.Empty;

    // Collections for different report types
    [ObservableProperty]
    private ObservableCollection<Payment> _paymentResults = new();

    [ObservableProperty]
    private ObservableCollection<Student> _studentResults = new();

    [ObservableProperty]
    private ObservableCollection<CallCenterReportRow> _callCenterResults = new();

    [ObservableProperty]
    private ObservableCollection<ReceptionistReportRow> _receptionistResults = new();

    // Trigger filter update when report type changes
    partial void OnSelectedReportTypeChanged(ReportType value)
    {
        // Clear previous results to avoid confusion
        Results.Clear();
        PaymentResults.Clear();
        StudentResults.Clear();
        CallCenterResults.Clear();
        ReceptionistResults.Clear();
        SummaryText = "";
        CurrentPage = 1;

        if (_suppressAutoFilter) return;
        _ = Filter();
    }

    private bool CanPrevPage() => !IsLoading && CurrentPage > 1;
    private bool CanNextPage() => !IsLoading && CurrentPage < TotalPages;

    [RelayCommand(CanExecute = nameof(CanPrevPage))]
    public async Task PrevPage()
    {
        if (CurrentPage <= 1) return;
        CurrentPage--;
        await Filter();
    }

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    public async Task NextPage()
    {
        if (CurrentPage >= TotalPages) return;
        CurrentPage++;
        await Filter();
    }

    partial void OnPageSizeChanged(int value)
    {
        if (value < 20) PageSize = 20;
        if (value > 500) PageSize = 500;
        CurrentPage = 1;
        _ = Filter();
    }

    partial void OnStatusFilterChanged(InstallmentStatusFilter value)
    {
        if (_suppressAutoFilter) return;
        _ = Filter();
    }
    partial void OnSelectedStudentChanged(Student? value)
    {
        if (_suppressAutoFilter) return;
        _ = Filter();
    }
    partial void OnFromDateChanged(DateTime? value)
    {
        if (_suppressAutoFilter) return;
        _ = Filter();
    }
    partial void OnToDateChanged(DateTime? value)
    {
        if (_suppressAutoFilter) return;
        _ = Filter();
    }

    partial void OnAddressFilterChanged(string value)
    {
        if (_suppressAutoFilter) return;
        
        // Locally filter the students dropdown to match the address
        if (Students != null)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                FilteredStudents = new ObservableCollection<Student>(Students);
            }
            else
            {
                var filter = value.Trim();
                var matches = Students.Where(s => s.Address != null && s.Address.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
                FilteredStudents = new ObservableCollection<Student>(matches);
                
                // If current selected student doesn't match the address anymore, clear it
                if (SelectedStudent != null && !matches.Any(s => s.Id == SelectedStudent.Id))
                {
                    SelectedStudent = null;
                    SelectedStudentId = null;
                }
            }
        }

        _ = Filter();
    }

    partial void OnSelectedStudentIdChanged(int? value)
    {
        if (value == null)
        {
            SelectedStudent = null;
            return;
        }

        var match = FilteredStudents.FirstOrDefault(s => s.Id == value.Value);
        SelectedStudent = match;
    }

    private bool CanOpenCourseReport()
    {
        return CanViewReports && SelectedCourse != null;
    }

    [RelayCommand(CanExecute = nameof(CanOpenCourseReport))]
    public void OpenCourseReport()
    {
        if (SelectedCourse == null) return;
        var vm = _courseReportFactory(SelectedCourse);
        WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
    }

    public bool CanViewReports => _globalState.CurrentUser?.CanViewReports == true;

    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public ReportViewModel(Func<AppDbContext> contextFactory, IExportService exportService, ICourseService courseService, IDialogService dialogService, IGlobalState globalState, Func<Course, CourseReportViewModel> courseReportFactory, ISecurityService securityService, IReportPrintService? reportPrintService = null, IWhatsAppService? whatsAppService = null)
    {
        _contextFactory = contextFactory;
        _exportService = exportService;
        _courseService = courseService;
        _dialogService = dialogService;
        _globalState = globalState;
        _courseReportFactory = courseReportFactory;
        _securityService = securityService;
        _reportPrintService = reportPrintService;
        _whatsAppService = whatsAppService;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(CanViewReports));
                OpenCourseReportCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        // Messaging: Refresh current report if data changes elsewhere
        WeakReferenceMessenger.Default.Register<Generic.PaymentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(Filter);
        });

        WeakReferenceMessenger.Default.Register<Generic.StudentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(Filter);
        });

        WeakReferenceMessenger.Default.Register<Generic.EnrollmentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(Filter);
        });

        WeakReferenceMessenger.Default.Register<Generic.BranchChangedMessage>(this, async (r, m) =>
        {
            await Application.Current.Dispatcher.InvokeAsync(async () => {
                await InitializeAsync(); // Reload courses for the new branch
                await Filter();
            });
        });
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        
        WeakReferenceMessenger.Default.UnregisterAll(this);

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }

        try
        {
            _filterCts?.Cancel();
            _filterCts?.Dispose();
            _studentsCts?.Cancel();
            _studentsCts?.Dispose();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "ReportViewModel: Failed to dispose cancellation tokens"); }
    }

    private async Task DispatchAsync(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher != null)
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(action);
        }
        else
        {
            action();
        }
    }

    private async Task DispatchAsync(Func<Task> action)
    {
        if (System.Windows.Application.Current?.Dispatcher != null)
        {
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(action);
        }
        else
        {
            await action();
        }
    }
// ...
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
            int? courseId = SelectedCourse?.Id ?? _filterCourseId;
            if (courseId == null)
            {
                _dialogService.ShowWarning("يرجى اختيار الدورة.");
                return;
            }

            IsLoading = true;

            using var context = _contextFactory();

            if (SelectedReportType == ReportType.Installments)
            {
                 var q = BuildInstallmentsQuery(context, courseId.Value);
                 var rows = await q
                     .OrderBy(i => i.DueDate)
                     .ThenBy(i => i.Id)
                     .Select(i => new InstallmentReportRow
                     {
                         InstallmentId = i.Id,
                         StudentName = i.Enrollment.Student.Name,
                         StudentCode = i.Enrollment.Student.Code,
                         Phone = i.Enrollment.Student.Phone,
                         ParentPhone = i.Enrollment.Student.ParentPhone,
                         Address = i.Enrollment.Student.Address,
                         Amount = i.Amount,
                         PenaltyAmount = 0m, // Penalties disabled
                         DueDate = i.DueDate,
                         IsPaid = i.IsPaid,
                         TotalPaid = i.Payments.Where(p => !p.IsVoided).Sum(p => (decimal?)p.Amount) ?? 0m
                     })
                     .ToListAsync();

                 if (rows.Count == 0) { _dialogService.ShowWarning("لا توجد بيانات."); return; }

                 await _reportPrintService.PrintInstallmentsReportAsync(
                    rows.Select(r => r.ToInstallmentShim()).ToList(),
                    FromDate ?? DateTime.Today.AddDays(-30),
                    ToDate ?? DateTime.Today.AddDays(30),
                    StatusFilter);
            }
            else if (SelectedReportType == ReportType.Payments)
            {
                 var q = BuildPaymentsQuery(context, courseId.Value);
                 var rows = await q
                     .OrderByDescending(p => p.PaymentDate)
                     .ThenByDescending(p => p.Id)
                     .Select(p => new PaymentReportRow
                     {
                         PaymentId = p.Id,
                         ReceiptNumber = p.ReceiptNumber,
                         StudentName = p.Enrollment.Student.Name,
                         Amount = p.Amount,
                         PaymentDate = p.PaymentDate,
                         Method = p.Method,
                         Username = p.User != null ? p.User.Username : "System",
                         Address = p.Enrollment.Student.Address
                     })
                     .ToListAsync();

                 if (rows.Count == 0) { _dialogService.ShowWarning("لا توجد بيانات."); return; }

                 await _reportPrintService.PrintPaymentsReportAsync(rows.Select(r => r.ToPaymentShim()).ToList(), FromDate, ToDate);
            }
            else if (SelectedReportType == ReportType.Students)
            {
                 var q = BuildStudentsQuery(context, courseId.Value);
                 var rows = await q
                     .OrderBy(e => e.Student.Name)
                     .ThenBy(e => e.StudentId)
                     .Select(e => new StudentReportRow
                     {
                         StudentId = e.Student.Id,
                         Code = e.Student.Code,
                         Name = e.Student.Name,
                         Phone = e.Student.Phone,
                         ParentPhone = e.Student.ParentPhone,
                         NationalId = e.Student.NationalId,
                         Notes = e.Student.Notes,
                         CallCenter = e.Student.CallCenter,
                         Details = e.Student.Details,
                         Address = e.Student.Address,
                         RegistrationDate = e.Student.RegistrationDate
                     })
                     .ToListAsync();

                 if (rows.Count == 0) { _dialogService.ShowWarning("لا توجد بيانات."); return; }

                 foreach (var r in rows)
                 {
                     if (!string.IsNullOrEmpty(r.NationalId))
                     {
                         r.NationalId = _securityService.Decrypt(r.NationalId);
                     }
                 }

                 await _reportPrintService.PrintStudentsReportAsync(
                     rows.Select(r => r.ToStudentShim()).ToList(),
                     SelectedCourse?.Name ?? "");
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في الطباعة: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task ExportToExcel()
    {
        try 
        {
            int? courseId = SelectedCourse?.Id ?? _filterCourseId;
            if (courseId == null)
            {
                _dialogService.ShowWarning("يرجى اختيار الدورة.");
                return;
            }

            IsLoading = true;

            using var context = _contextFactory();

            if (SelectedReportType == ReportType.Installments)
            {
                var q = BuildInstallmentsQuery(context, courseId.Value);
                var rows = await q
                    .OrderBy(i => i.DueDate)
                    .ThenBy(i => i.Id)
                    .Select(i => new
                    {
                        StudentName = i.Enrollment.Student.Name,
                        StudentCode = i.Enrollment.Student.Code,
                        Phone = i.Enrollment.Student.Phone,
                        ParentPhone = i.Enrollment.Student.ParentPhone,
                        Address = i.Enrollment.Student.Address,
                        Amount = i.Amount,
                        PenaltyAmount = 0m, // Penalties disabled
                        DueDate = i.DueDate,
                        IsPaid = i.IsPaid,
                        TotalPaid = i.Payments.Where(p => !p.IsVoided).Sum(p => (decimal?)p.Amount) ?? 0m
                    })
                    .ToListAsync();

                if (!rows.Any()) { _dialogService.ShowWarning("لا توجد بيانات لتصديرها."); return; }

                var data = rows.Select((r, idx) => new 
                {
                    م = idx + 1,
                    اسم_المتدرب = r.StudentName,
                    كود_المتدرب = r.StudentCode,
                    رقم_الهاتف = r.Phone,
                    رقم_ولي_الأمر = r.ParentPhone,
                    العنوان = r.Address,
                    قيمة_القسط = r.Amount,
                    المبلغ_المدفوع = r.TotalPaid,
                    المتبقي = Math.Max(0, r.Amount - r.TotalPaid),
                    تاريخ_الاستحقاق = r.DueDate.ToString("yyyy-MM-dd"),
                    الحالة = r.IsPaid ? "مدفوع بالكامل" : (r.TotalPaid > 0 ? "مدفوع جزئياً" : (r.DueDate < DateTime.Today ? "متأخر" : "مستحق"))
                });
                string courseName = SelectedCourse?.Name ?? "";
                await _exportService.ExportToExcelAsync(data, "Installments_Report", $"تقرير أقساط دورة: {courseName}");
            }
            else if (SelectedReportType == ReportType.Payments)
            {
                var q = BuildPaymentsQuery(context, courseId.Value);
                var rows = await q
                    .OrderByDescending(p => p.PaymentDate)
                    .ThenByDescending(p => p.Id)
                    .Select(p => new
                    {
                        p.ReceiptNumber,
                        StudentName = p.Enrollment.Student.Name,
                        p.Amount,
                        p.PaymentDate,
                        p.Method,
                        Username = p.User != null ? p.User.Username : "System",
                        Address = p.Enrollment.Student.Address
                    })
                    .ToListAsync();

                if (!rows.Any()) { _dialogService.ShowWarning("لا توجد بيانات لتصديرها."); return; }

                var data = rows.Select((p, idx) => new
                {
                    م = idx + 1,
                    رقم_الإيصال = p.ReceiptNumber,
                    اسم_المتدرب = p.StudentName,
                    المبلغ = p.Amount,
                    التاريخ = p.PaymentDate.ToString("yyyy-MM-dd HH:mm"),
                    العنوان = p.Address,
                    طريقة_الدفع = p.Method == PaymentMethod.Cash ? "نقدي" : (p.Method == PaymentMethod.VodafoneCash ? "كاش" : "فيزا/أخرى"),
                    المستلم = p.Username
                });
                string courseName = SelectedCourse?.Name ?? "";
                await _exportService.ExportToExcelAsync(data, "Payments_Report", $"تقرير تحصيلات دورة: {courseName}");
            }
            else if (SelectedReportType == ReportType.Students)
            {
                var q = BuildStudentsQuery(context, courseId.Value);
                var rows = await q
                    .OrderBy(e => e.Student.Name)
                    .ThenBy(e => e.StudentId)
                    .Select(e => new
                    {
                        e.Student.Name,
                        e.Student.Code,
                        e.Student.Phone,
                        e.Student.ParentPhone,
                        e.Student.NationalId,
                        e.Student.RegistrationDate,
                        e.Student.Notes,
                        e.Student.CallCenter,
                        e.Student.Receptionist,
                        e.Student.Address,
                        e.Student.Details
                    })
                    .ToListAsync();

                if (!rows.Any()) { _dialogService.ShowWarning("لا توجد بيانات لتصديرها."); return; }

                var data = rows.Select((s, idx) => new
                {
                    م = idx + 1,
                    اسم_المتدرب = s.Name,
                    الكود = s.Code,
                    الهاتف = s.Phone,
                    ولي_الأمر = s.ParentPhone,
                    العنوان = s.Address,
                    الرقم_القومي = string.IsNullOrEmpty(s.NationalId) ? null : _securityService.Decrypt(s.NationalId),
                    تاريخ_التسجيل = s.RegistrationDate.ToString("yyyy-MM-dd"),
                    كول_سنتر = s.CallCenter,
                    موظف_الاستقبال = s.Receptionist,
                    تفاصيل = s.Details,
                    ملاحظات = s.Notes
                });
                string courseName = SelectedCourse?.Name ?? "";
                await _exportService.ExportToExcelAsync(data, "Students_Report", $"قائمة طلاب دورة: {courseName}");
            }
            else if (SelectedReportType == ReportType.CallCenter)
            {
                if (!CallCenterResults.Any()) { _dialogService.ShowWarning("لا توجد بيانات لتصديرها."); return; }

                var data = CallCenterResults.Select((r, idx) => new
                {
                    م = idx + 1,
                    اسم_المندوب = r.AgentName,
                    عدد_الطلاب = r.StudentCount,
                    النسبة = r.Percentage.ToString("F1") + "%",
                    أسماء_الطلاب = r.StudentNamesList
                });
                string courseName = SelectedCourse?.Name ?? "";
                await _exportService.ExportToExcelAsync(data, "CallCenter_Performance_Report", $"تقرير أداء الكول سنتر - دورة: {courseName}");
            }
            else if (SelectedReportType == ReportType.Receptionist)
            {
                if (!ReceptionistResults.Any()) { _dialogService.ShowWarning("لا توجد بيانات لتصديرها."); return; }

                var data = ReceptionistResults.Select((r, idx) => new
                {
                    م = idx + 1,
                    اسم_الموظف = r.AgentName,
                    عدد_الطلاب = r.StudentCount,
                    النسبة = r.Percentage.ToString("F1") + "%",
                    أسماء_الطلاب = r.StudentNamesList
                });
                string courseName = SelectedCourse?.Name ?? "";
                await _exportService.ExportToExcelAsync(data, "Receptionist_Performance_Report", $"تقرير أداء موظفي الاستقبال - دورة: {courseName}");
            }
            else
            {
                 _dialogService.ShowWarning("لا توجد بيانات لتصديرها.");
            }
        }
        catch(Exception ex)
        {
            _dialogService.ShowError($"خطأ في التصدير: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    private IQueryable<Installment> BuildInstallmentsQuery(AppDbContext context, int courseId)
    {
        var query = context.Installments
            .AsNoTracking()
            .Where(i => !i.Enrollment.IsArchived && !i.Enrollment.Student.IsDeleted)
            .AsQueryable();

        if (courseId > 0)
        {
            query = query.Where(i => i.Enrollment.CourseId == courseId);
        }

        if (SelectedStudentId.HasValue)
        {
            query = query.Where(i => i.Enrollment.StudentId == SelectedStudentId.Value);
        }

        if (FromDate.HasValue)
            query = query.Where(i => i.DueDate >= FromDate.Value.Date);

        if (ToDate.HasValue)
            query = query.Where(i => i.DueDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));

        if (!string.IsNullOrWhiteSpace(AddressFilter))
        {
            var filter = AddressFilter.Trim();
            query = query.Where(i => i.Enrollment.Student.Address != null && i.Enrollment.Student.Address.Contains(filter));
        }

        switch (StatusFilter)
        {
            case InstallmentStatusFilter.Pending:
                query = query.Where(i => !i.IsPaid && i.DueDate >= DateTime.Today);
                break;
            case InstallmentStatusFilter.Overdue:
                query = query.Where(i => !i.IsPaid && i.DueDate < DateTime.Today);
                break;
            case InstallmentStatusFilter.Paid:
                query = query.Where(i => i.IsPaid);
                break;
            case InstallmentStatusFilter.OverdueAndDue:
                query = query.Where(i => !i.IsPaid);
                break;
            case InstallmentStatusFilter.All:
                break;
        }

        return query;
    }

    private IQueryable<Payment> BuildPaymentsQuery(AppDbContext context, int courseId)
    {
        var query = context.Payments
            .AsNoTracking()
            .Where(p => !p.IsVoided)
            .AsQueryable();

        if (courseId > 0)
        {
            query = query.Where(p => p.EnrollmentId != 0 && p.Enrollment.CourseId == courseId);
        }

        if (SelectedStudentId.HasValue)
        {
            query = query.Where(p => p.EnrollmentId != 0 && p.Enrollment.StudentId == SelectedStudentId.Value);
        }

        if (FromDate.HasValue)
            query = query.Where(p => p.PaymentDate >= FromDate.Value.Date);

        if (ToDate.HasValue)
            query = query.Where(p => p.PaymentDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));

        if (!string.IsNullOrWhiteSpace(AddressFilter))
        {
            var filter = AddressFilter.Trim();
            query = query.Where(p => p.EnrollmentId != 0 && p.Enrollment.Student.Address != null && p.Enrollment.Student.Address.Contains(filter));
        }

        return query;
    }

    private IQueryable<Enrollment> BuildStudentsQuery(AppDbContext context, int courseId)
    {
        var query = context.Enrollments
            .AsNoTracking()
            .Where(e => !e.IsArchived && !e.Student.IsDeleted)
            .AsQueryable();

        if (courseId > 0)
        {
            query = query.Where(e => e.CourseId == courseId);
        }

        if (SelectedStudentId.HasValue)
        {
            query = query.Where(e => e.StudentId == SelectedStudentId.Value);
        }

        if (FromDate.HasValue)
            query = query.Where(e => e.StartDate >= FromDate.Value.Date);

        if (ToDate.HasValue)
            query = query.Where(e => e.StartDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));

        if (!string.IsNullOrWhiteSpace(AddressFilter))
        {
            var filter = AddressFilter.Trim();
            query = query.Where(e => e.Student.Address != null && e.Student.Address.Contains(filter));
        }

        return query;
    }

    [RelayCommand]
    public Task SendWhatsAppForInstallment(Installment installment)
    {
        if (installment == null || _whatsAppService == null)
        {
            _dialogService.ShowWarning("الخدمة غير متاحة أو القسط غير محدد.");
            return Task.CompletedTask;
        }

        var student = installment.Enrollment?.Student;
        if (student == null || string.IsNullOrWhiteSpace(student.Phone))
        {
            _dialogService.ShowWarning("لا يوجد رقم هاتف للمتدرب.");
            return Task.CompletedTask;
        }

        if (installment.IsPaid)
        {
            _dialogService.ShowInfo("هذا القسط مدفوع بالفعل.");
            return Task.CompletedTask;
        }

        // Legacy "Open WhatsApp" removed. 
        // This button should likely be hidden or repurposed for Cloud API Single Send.
        _dialogService.ShowInfo("تم إيقاف فتح واتساب ويب. يرجى استخدام الإرسال عبر API من قائمة المتدربين.");
        // Code removed to prevent compilation error since OpenWhatsApp is gone.

        return Task.CompletedTask;
    }

    private int? _filterCourseId;

    partial void OnSelectedCourseChanged(Course? value)
    {
        OpenCourseReportCommand.NotifyCanExecuteChanged();

        if (value == null)
        {
            Students.Clear();
            FilteredStudents.Clear();
            SelectedStudent = null;
            SelectedStudentId = null;
            _ = Filter();
            return;
        }

        // Cancel previous operations - Don't dispose mid-flight to avoid ObjectDisposedException in running tasks
        _studentsCts?.Cancel();
        _studentsCts = new CancellationTokenSource();
        var token = _studentsCts.Token;

        CurrentPage = 1;

        // Sequence: Load Students for Course -> Then Filter
        _ = Task.Run(async () =>
        {
            try
            {
                // 1. Load the student list for this course
                await FilterStudentsByCourse(token);

                if (token.IsCancellationRequested) return;

                // 2. Trigger Filter on UI thread
                await DispatchAsync(async () => 
                {
                    if (token.IsCancellationRequested) return;
                    _studentsCts = null; // Clear BEFORE calling Filter to bypass the check
                    await Filter();
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Error in OnSelectedCourseChanged");
            }
            finally
            {
                if (_studentsCts?.Token == token) _studentsCts = null;
            }
        });
    }

    private async Task FilterStudentsByCourse(CancellationToken token = default)
    {
        // Don't block whole UI if this runs often, but here it's fine.
        // We need DB access to fetch students for this course.
        // Note: _dbSemaphore usage here might deadlock if called inside another semaphore lock?
        // OnSelectedCourseChanged calls this. It does NOT hold a lock. Safe to wait.

        await _studentsSemaphore.WaitAsync(token);
        try
        {
            using var context = _contextFactory();
            if (SelectedCourse == null)
            {
                // Strict Mode: No Course = No Students
                await DispatchAsync(() =>
                {
                    Students.Clear();
                    FilteredStudents.Clear();
                    SelectedStudent = null;
                    SelectedStudentId = null;
                });
            }
            else
            {
                // Fetch ONLY students enrolled in this course (Optimized Projection)
                var enrolledStudents = await context.Enrollments
                    .AsNoTracking()
                    .Where(e => e.CourseId == SelectedCourse.Id)
                    .OrderBy(e => e.Student.Name)
                    .Select(e => new Student
                    {
                        Id = e.Student.Id,
                        Name = e.Student.Name,
                        Code = e.Student.Code,
                        Phone = e.Student.Phone,
                        ParentPhone = e.Student.ParentPhone,
                        CallCenter = e.Student.CallCenter,
                        Details = e.Student.Details,
                        Address = e.Student.Address
                    })
                    .Take(MaxStudentsInCourseDropdown)
                    .ToListAsync(token);

                if (token.IsCancellationRequested) return;

                // Update Lists
                await DispatchAsync(() =>
                {
                    Students = new ObservableCollection<Student>(enrolledStudents);
                    
                    if (string.IsNullOrWhiteSpace(AddressFilter))
                    {
                        FilteredStudents = new ObservableCollection<Student>(enrolledStudents);
                    }
                    else
                    {
                        var filter = AddressFilter.Trim();
                        var matches = enrolledStudents.Where(s => s.Address != null && s.Address.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
                        FilteredStudents = new ObservableCollection<Student>(matches);
                    }

                    // Clear selected student if not valid anymore
                    if (SelectedStudent != null && !enrolledStudents.Any(s => s.Id == SelectedStudent.Id))
                    {
                        SelectedStudent = null;
                        SelectedStudentId = null;
                    }
                    else
                    {
                        if (SelectedStudent != null)
                            SelectedStudentId = SelectedStudent.Id;
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // ignore
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error filtering students by course");
            // Fallback
            await DispatchAsync(() =>
            {
                Students.Clear();
                FilteredStudents.Clear();
            });
        }
        finally
        {
            try { _studentsSemaphore.Release(); } catch (Exception ex) { Serilog.Log.Error(ex, "ReportViewModel: Failed to release students semaphore"); }
        }
    }

    public async Task PreSelectStudentAsync(Student student, Course? course = null)
    {
        // 1. Initialize logic (load courses if not already loaded)
        if (!Courses.Any())
        {
            await InitializeAsync();
        }

        // 2. Set Course if provided or use currently selected in StudentList
        if (course != null)
        {
            var targetCourse = Courses.FirstOrDefault(c => c.Id == course.Id);
            if (targetCourse != null)
            {
                SelectedCourse = targetCourse;
            }
        }

        // 3. Set Student (this will be used by Filter() inside the selected course scope)
        if (student != null)
        {
            // Wait for course-student list to load if we changed course
            await FilterStudentsByCourse();
            
            // CRITICAL: Must select the instance FROM the collection so ComboBox works
            var localMatch = FilteredStudents.FirstOrDefault(s => s.Id == student.Id);
            if (localMatch != null)
            {
                SelectedStudent = localMatch;
                SelectedStudentId = localMatch.Id;
            }
            else
            {
                // Fallback: If not in collection (shouldn't happen with correct course), add it
                FilteredStudents.Insert(0, student);
                Students.Insert(0, student);
                SelectedStudent = student;
                SelectedStudentId = student.Id;
            }
        }

        // 4. Trigger initial filter
        await Filter();
    }

    public void FilterByCourse(int courseId)
    {
        _filterCourseId = courseId;
        // Logic to set SelectedCourse will be handled after courses are loaded in InitializeAsync
        // or we can try to set it if valid
        if (Courses.Any())
        {
            var target = Courses.FirstOrDefault(c => c.Id == courseId);
            if (target != null) SelectedCourse = target;
        }
        CurrentPage = 1;
        if (_suppressAutoFilter) return;
        _ = Filter(); 
    }
    
    public async Task InitializeAsync()
    {
        if (_isInitialized) return;

        Course? defaultCourse = null;
        _suppressAutoFilter = true;
        await _dbSemaphore.WaitAsync();
        try
        {
             IsLoading = true;
             
             // Load Courses FIRST
             var courses = await _courseService.GetAllAsync();
             var courseList = new List<Course>(courses);
             
             // Professionalism: Add "All Courses" only if there are courses
             if (courseList.Count > 0)
             {
                 courseList.Insert(0, new Course { Id = 0, Name = "--- جميع الدورات ---" });
             }

             Courses = new ObservableCollection<Course>(courseList);
             
             // Initialize Students as EMPTY. Waiting for Course Selection.
             Students = new ObservableCollection<Student>();
             FilteredStudents = new ObservableCollection<Student>();

             // Apply Pre-filter if set
             if (_filterCourseId.HasValue)
             {
                 defaultCourse = Courses.FirstOrDefault(c => c.Id == _filterCourseId.Value);
             }
             else if (SelectedCourse == null && Courses.Any())
             {
                 // UX Fix: Auto-select first course to avoid "Empty Page" complaint
                 defaultCourse = Courses.FirstOrDefault();
             }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "Error initializing report"); }
        finally
        {
             IsLoading = false;
             _dbSemaphore.Release();
        }

        // Set outside semaphore to avoid deadlock with OnSelectedCourseChanged's internal semaphore usage
        if (defaultCourse != null)
        {
            SelectedCourse = defaultCourse;
        }

        try
        {
            if (SelectedCourse != null)
            {
                await FilterStudentsByCourse();
            }
        }
        finally
        {
            _suppressAutoFilter = false;
            _isInitialized = true;
        }

        _ = Filter();
    }



    [RelayCommand]
    public async Task Filter()
    {
        if (_isDisposed) return;
        // Wait for student list load to complete via the shared semaphore if it's running.
        // We no longer return early to avoid "stuck" UI if the user interacts during load.
        await _studentsSemaphore.WaitAsync();
        _studentsSemaphore.Release();

        _filterCts?.Cancel();
        _filterCts = new CancellationTokenSource();
        var token = _filterCts.Token;

        try
        {
            // Small debounce to prevent rapid fire
            await Task.Delay(300, token);

            if (_isDisposed) return;

            // Wait for access to prevent race conditions
            await _dbSemaphore.WaitAsync(token);
            IsLoading = true;
            try
            {
                using var context = _contextFactory();
                // CRITICAL: Ensure we can see data regardless of minor BranchId mismatches on installments
                // (Fallback to Enrollment BranchId check)
                int? courseId = SelectedCourse?.Id ?? _filterCourseId;

                if (courseId == null)
                {
                    await DispatchAsync(() => {
                        Results.Clear();
                        PaymentResults.Clear();
                        StudentResults.Clear();
                        CallCenterResults.Clear();
                        SummaryText = "الرجاء اختيار الدورة التدريبية لعرض التقرير.";
                        TotalResults = 0;
                    });
                    return;
                }

                if (SelectedReportType == ReportType.Installments)
                {
                    await FilterInstallments(context, courseId.Value, token);
                }
                else if (SelectedReportType == ReportType.Payments)
                {
                    await FilterPayments(context, courseId.Value, token);
                }
                else if (SelectedReportType == ReportType.Students)
                {
                    await FilterStudentsReport(context, courseId.Value, token);
                }
                else if (SelectedReportType == ReportType.CallCenter)
                {
                    await FilterCallCenterReport(context, courseId.Value, token);
                }
                else if (SelectedReportType == ReportType.Receptionist)
                {
                    await FilterReceptionistReport(context, courseId.Value, token);
                }
            }
            finally
            {
                IsLoading = false;
                try { _dbSemaphore.Release(); } catch (Exception ex) { Serilog.Log.Error(ex, "ReportViewModel: Failed to release db semaphore"); }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SqlException ex) when (
            token.IsCancellationRequested ||
            ex.Message.Contains("Operation cancelled by user", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Operation canceled by user", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("A severe error occurred on the current command", StringComparison.OrdinalIgnoreCase))
        {
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Report Filter Error");
            _dialogService.ShowError($"حدث خطأ أثناء استرجاع البيانات: {ex.Message}");
            SummaryText = "تعذر تحميل البيانات.";
        }
    }

    private async Task FilterInstallments(AppDbContext context, int courseId, CancellationToken token)
    {
            var query = context.Installments
                .AsNoTracking()
                .Where(i => !i.Enrollment.IsArchived)
                .AsQueryable();

            if (courseId > 0)
            {
                query = query.Where(i => i.Enrollment.CourseId == courseId);
            }
            
            query = query.Where(i => !i.IsDownPayment);

            // Case 2: Specific Student
            if (SelectedStudentId.HasValue)
            {
                query = query.Where(i => i.Enrollment.StudentId == SelectedStudentId.Value);
            }

            // Apply Date Filters
            if (FromDate.HasValue)
                query = query.Where(i => i.DueDate >= FromDate.Value.Date);
            
            if (ToDate.HasValue)
                query = query.Where(i => i.DueDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));

            if (!string.IsNullOrWhiteSpace(AddressFilter))
            {
                var filter = AddressFilter.Trim();
                query = query.Where(i => i.Enrollment.Student.Address != null && i.Enrollment.Student.Address.Contains(filter));
            }

            // Status Filter
            switch (StatusFilter)
            {
                case InstallmentStatusFilter.Pending:
                    query = query.Where(i => !i.IsPaid && i.DueDate >= DateTime.Today);
                    break;
                case InstallmentStatusFilter.Overdue:
                    query = query.Where(i => !i.IsPaid && i.DueDate < DateTime.Today);
                    break;
                case InstallmentStatusFilter.Paid:
                    query = query.Where(i => i.IsPaid);
                    break;
                case InstallmentStatusFilter.OverdueAndDue:
                    query = query.Where(i => !i.IsPaid);
                    break;
                case InstallmentStatusFilter.All:
                    break;
            }

            // Robust stats calculation
            var statsTotal = await query.CountAsync(token);
            decimal statsTotalAmount = 0;
            int statsPaidCount = 0;
            int statsOverdueCount = 0;

            if (statsTotal > 0)
            {
                statsTotalAmount = await query.SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                statsPaidCount = await query.CountAsync(x => x.IsPaid, token);
                var todayDate = DateTime.Today;
                statsOverdueCount = await query.CountAsync(x => !x.IsPaid && x.DueDate < todayDate, token);
            }

            TotalResults = statsTotal;
            TotalPages = Math.Max(1, (int)Math.Ceiling(statsTotal / (double)Math.Max(1, PageSize)));
            CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);
            var skip = (CurrentPage - 1) * PageSize;

            var rows = await query
                .OrderBy(i => i.DueDate)
                .ThenBy(i => i.Id)
                .Select(i => new InstallmentReportRow
                {
                    InstallmentId = i.Id,
                    StudentName = i.Enrollment.Student.Name,
                    StudentCode = i.Enrollment.Student.Code,
                    Phone = i.Enrollment.Student.Phone,
                    ParentPhone = i.Enrollment.Student.ParentPhone,
                    Address = i.Enrollment.Student.Address,
                    Amount = i.Amount,
                    PenaltyAmount = 0m, // Penalties disabled
                    DueDate = i.DueDate,
                    IsPaid = i.IsPaid,
                    TotalPaid = i.Payments.Where(p => !p.IsVoided).Sum(p => (decimal?)p.Amount) ?? 0m
                })
                .Skip(skip)
                .Take(PageSize)
                .ToListAsync(token);

            Results = new ObservableCollection<Installment>(rows.Select(r => r.ToInstallmentShim()));

            var pendingCount = statsTotal - statsPaidCount - statsOverdueCount;
            
            // Build summary string conditionally to avoid redundant 0s in specialized filters
            string summary = $"إجمالي: {statsTotal} قسط | المبلغ الإجمالي: {statsTotalAmount:N2} ج.م";
            if (StatusFilter == InstallmentStatusFilter.All || StatusFilter == InstallmentStatusFilter.Paid)
            {
                summary += $" | مدفوع: {statsPaidCount}";
            }
            summary += $" | متأخر: {statsOverdueCount} | مستحق: {pendingCount}";
            
            SummaryText = summary;
    }

    private async Task FilterPayments(AppDbContext context, int courseId, CancellationToken token)
    {
        // PERFORMANCE: Use Installment-based path directly (avoids legacy fallback JOINs)
        var query = context.Payments
            .AsNoTracking()
            .Where(p => !p.IsVoided)
            .AsQueryable();

        if (courseId > 0)
        {
            query = query.Where(p => p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.CourseId == courseId);
        }

         if (SelectedStudentId.HasValue)
         {
             query = query.Where(p => p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.StudentId == SelectedStudentId.Value);
         }

         if (FromDate.HasValue)
             query = query.Where(p => p.PaymentDate >= FromDate.Value.Date);
         
         if (ToDate.HasValue)
             query = query.Where(p => p.PaymentDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));

         if (!string.IsNullOrWhiteSpace(AddressFilter))
         {
             var filter = AddressFilter.Trim();
             query = query.Where(p => p.Installment != null && p.Installment.Enrollment != null && p.Installment.Enrollment.Student.Address != null && p.Installment.Enrollment.Student.Address.Contains(filter));
         }

         var stats = await query
             .GroupBy(_ => 1)
             .Select(g => new
             {
                 Total = g.Count(),
                 TotalAmount = g.Sum(x => (decimal?)x.Amount) ?? 0m
             })
             .FirstOrDefaultAsync(token);

         var totalCount = stats?.Total ?? 0;
         TotalResults = totalCount;
         TotalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)Math.Max(1, PageSize)));
         CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);

         var skip = (CurrentPage - 1) * PageSize;
         var rows = await query
             .OrderByDescending(p => p.PaymentDate)
             .ThenByDescending(p => p.Id)
             .Select(p => new PaymentReportRow
             {
                 PaymentId = p.Id,
                 ReceiptNumber = p.ReceiptNumber,
                 StudentName = p.Installment!.Enrollment!.Student!.Name,
                 Amount = p.Amount,
                 PaymentDate = p.PaymentDate,
                 Method = p.Method,
                 Username = p.User != null ? p.User.Username : "System",
                Address = p.Installment!.Enrollment!.Student!.Address
            })
             .Skip(skip)
             .Take(PageSize)
             .ToListAsync(token);

         PaymentResults = new ObservableCollection<Payment>(rows.Select(r => r.ToPaymentShim()));

         var totalAmount = stats?.TotalAmount ?? 0m;
         SummaryText = $"إجمالي الحركات: {totalCount} | إجمالي المبلغ المحصل: {totalAmount:N2} ج.م";
    }

    private async Task FilterStudentsReport(AppDbContext context, int courseId, CancellationToken token)
    {
        var query = context.Students
            .AsNoTracking()
            .AsQueryable();

        // 1. Course & Date Filters
        if (courseId > 0)
        {
            // Time period relative to when they enrolled in this course
            query = query.Where(s => s.Enrollments.Any(e => 
                e.CourseId == courseId 
                && !e.IsArchived
                && (!FromDate.HasValue || e.StartDate >= FromDate.Value.Date)
                && (!ToDate.HasValue || e.StartDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1))
            ));
        }
        else
        {
            // Time period relative to when they initially registered
            if (FromDate.HasValue)
                query = query.Where(s => s.RegistrationDate >= FromDate.Value.Date);

            if (ToDate.HasValue)
                query = query.Where(s => s.RegistrationDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));
        }

        if (SelectedStudentId.HasValue)
        {
            query = query.Where(s => s.Id == SelectedStudentId.Value);
        }

        if (!string.IsNullOrWhiteSpace(AddressFilter))
        {
            var filter = AddressFilter.Trim();
            query = query.Where(s => s.Address != null && s.Address.Contains(filter));
        }

        var totalCount = await query.CountAsync(token);
        TotalResults = totalCount;
        TotalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)Math.Max(1, PageSize)));
        CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);

        var skip = (CurrentPage - 1) * PageSize;
        var rows = await query
            .OrderBy(s => s.Name)
            .Select(s => new StudentReportRow
            {
                StudentId = s.Id,
                Code = s.Code,
                Name = s.Name,
                Phone = s.Phone,
                ParentPhone = s.ParentPhone,
                NationalId = s.NationalId,
                Notes = s.Notes,
                CallCenter = s.CallCenter,
                Details = s.Details,
                Address = s.Address,
                RegistrationDate = s.RegistrationDate
            })
            .Skip(skip)
            .Take(PageSize)
            .ToListAsync(token);

        foreach (var r in rows)
        {
            if (!string.IsNullOrEmpty(r.NationalId))
            {
                r.NationalId = _securityService.Decrypt(r.NationalId);
            }
        }

        StudentResults = new ObservableCollection<Student>(rows.Select(r => r.ToStudentShim()));
        SummaryText = $"إجمالي الطلاب: {totalCount}";
    }

    private async Task FilterCallCenterReport(AppDbContext context, int courseId, CancellationToken token)
    {
        var query = context.Students
            .AsNoTracking()
            .AsQueryable();

        // 1. Course & Date Filter
        if (courseId > 0)
        {
            // If course is selected, date period refers to when they enrolled in this course
            query = query.Where(s => s.Enrollments.Any(e => 
                e.CourseId == courseId 
                && (!FromDate.HasValue || e.StartDate >= FromDate.Value.Date)
                && (!ToDate.HasValue || e.StartDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1))
            ));
        }
        else
        {
            // If all courses, date period refers to their overall registration date
            if (FromDate.HasValue)
                query = query.Where(s => s.RegistrationDate >= FromDate.Value.Date);

            if (ToDate.HasValue)
                query = query.Where(s => s.RegistrationDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));
        }

        if (!string.IsNullOrWhiteSpace(AddressFilter))
        {
            var filter = AddressFilter.Trim();
            query = query.Where(s => s.Address != null && s.Address.Contains(filter));
        }

        var studentsData = await query
            .Select(s => new { s.Name, s.CallCenter })
            .ToListAsync(token);

        if (token.IsCancellationRequested) return;

        // Group in memory for better handling of normalization/trim/casing
        var groupedData = studentsData
            .GroupBy(s => string.IsNullOrWhiteSpace(s.CallCenter) ? "(بدون اسم)" : s.CallCenter.Trim().ToLower())
            .Select(g => new
            {
                AgentName = string.IsNullOrWhiteSpace(g.First().CallCenter) ? "(بدون اسم)" : g.First().CallCenter!.Trim(),
                Count = g.Count(),
                // Collect student names for the expanded details view
                Students = g.Select(s => s.Name).Distinct().ToList() 
            })
            .OrderByDescending(x => x.Count)
            .ToList();

        int totalStudents = groupedData.Sum(x => x.Count);
        int agentCount = groupedData.Count(x => x.AgentName != "(بدون اسم)");

        var callCenterRows = groupedData.Select((g, index) => new CallCenterReportRow
        {
            Rank = index + 1,
            AgentName = g.AgentName,
            StudentCount = g.Count,
            Percentage = totalStudents > 0 ? (double)g.Count / totalStudents * 100 : 0,
            StudentNamesList = string.Join(" - ", g.Students.Take(100)) // Limit display string length
        }).ToList();

        await DispatchAsync(() =>
        {
            CallCenterResults = new ObservableCollection<CallCenterReportRow>(callCenterRows);
            TotalResults = totalStudents;
            TotalPages = 1;
            
            var periodText = (FromDate.HasValue || ToDate.HasValue) ? "في الفترة المحددة" : "لجميع الأوقات";
            SummaryText = $"إجمالي المناديب: {agentCount} | إجمالي المتدربين المسجلين {periodText}: {totalStudents}";
        });
    }

    private async Task FilterReceptionistReport(AppDbContext context, int courseId, CancellationToken token)
    {
        var query = context.Students
            .AsNoTracking()
            .AsQueryable();

        // 1. Course & Date Filter
        if (courseId > 0)
        {
            query = query.Where(s => s.Enrollments.Any(e => 
                e.CourseId == courseId 
                && (!FromDate.HasValue || e.StartDate >= FromDate.Value.Date)
                && (!ToDate.HasValue || e.StartDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1))
            ));
        }
        else
        {
            if (FromDate.HasValue)
                query = query.Where(s => s.RegistrationDate >= FromDate.Value.Date);

            if (ToDate.HasValue)
                query = query.Where(s => s.RegistrationDate <= ToDate.Value.Date.AddDays(1).AddTicks(-1));
        }

        if (!string.IsNullOrWhiteSpace(AddressFilter))
        {
            var filter = AddressFilter.Trim();
            query = query.Where(s => s.Address != null && s.Address.Contains(filter));
        }

        var studentsData = await query
            .Select(s => new { s.Name, s.Receptionist })
            .ToListAsync(token);

        if (token.IsCancellationRequested) return;

        var groupedData = studentsData
            .GroupBy(s => string.IsNullOrWhiteSpace(s.Receptionist) ? "(بدون اسم)" : s.Receptionist.Trim().ToLower())
            .Select(g => new
            {
                AgentName = string.IsNullOrWhiteSpace(g.First().Receptionist) ? "(بدون اسم)" : g.First().Receptionist!.Trim(),
                Count = g.Count(),
                Students = g.Select(s => s.Name).Distinct().ToList() 
            })
            .OrderByDescending(x => x.Count)
            .ToList();

        int totalStudents = groupedData.Sum(x => x.Count);
        int agentCount = groupedData.Count(x => x.AgentName != "(بدون اسم)");

        var receptionistRows = groupedData.Select((g, index) => new ReceptionistReportRow
        {
            Rank = index + 1,
            AgentName = g.AgentName,
            StudentCount = g.Count,
            Percentage = totalStudents > 0 ? (double)g.Count / totalStudents * 100 : 0,
            StudentNamesList = string.Join(" - ", g.Students.Take(100))
        }).ToList();

        await DispatchAsync(() =>
        {
            ReceptionistResults = new ObservableCollection<ReceptionistReportRow>(receptionistRows);
            TotalResults = totalStudents;
            TotalPages = 1;
            
            var periodText = (FromDate.HasValue || ToDate.HasValue) ? "في الفترة المحددة" : "لجميع الأوقات";
            SummaryText = $"إجمالي موظفي الاستقبال: {agentCount} | إجمالي المتدربين المسجلين {periodText}: {totalStudents}";
        });
    }


private sealed class InstallmentReportRow
{
    public int InstallmentId { get; init; }
    public string? StudentName { get; init; }
    public string? StudentCode { get; init; }
    public string? Phone { get; init; }
    public string? ParentPhone { get; init; }
    public string? Address { get; init; }
    public decimal Amount { get; init; }
    public decimal PenaltyAmount { get; init; }
    public decimal TotalPaid { get; init; }
    public DateTime DueDate { get; init; }
    public bool IsPaid { get; init; }

    public Installment ToInstallmentShim()
    {
        var student = new Student
        {
            Name = StudentName ?? "-",
            Code = StudentCode ?? "-",
            Phone = Phone ?? string.Empty,
            ParentPhone = ParentPhone ?? string.Empty,
            Address = Address
        };
        var enrollment = new Enrollment { Student = student };
        return new Installment
        {
            Id = InstallmentId,
            Enrollment = enrollment,
            Amount = Amount,
            PenaltyAmount = 0, // Penalties disabled
            AllocatedAmount = TotalPaid,
            DueDate = DueDate,
            IsPaid = IsPaid
        };
    }
}

private sealed class PaymentReportRow
{
    public int PaymentId { get; init; }
    public string? ReceiptNumber { get; init; }
    public string? StudentName { get; init; }
    public decimal Amount { get; init; }
    public DateTime PaymentDate { get; init; }
    public PaymentMethod Method { get; init; }
    public string? Username { get; init; }
    public string? Address { get; init; }

    public Payment ToPaymentShim()
    {
        var student = new Student { Name = StudentName ?? "-", Address = Address };
        var enrollment = new Enrollment { Student = student };
        var installment = new Installment { Enrollment = enrollment };
        var user = new User { Username = Username ?? "System" };
        return new Payment
        {
            Id = PaymentId,
            ReceiptNumber = ReceiptNumber ?? "-",
            Amount = Amount,
            PaymentDate = PaymentDate,
            Method = Method,
            Installment = installment,
            User = user
        };
    }
}

private sealed class StudentReportRow
{
    public int StudentId { get; init; }
    public string? Code { get; init; }
    public string? Name { get; init; }
    public string? Phone { get; init; }
    public string? ParentPhone { get; init; }
    public string? NationalId { get; set; }
    public string? Notes { get; init; }
    public string? CallCenter { get; init; }
    public string? Details { get; init; }
    public string? Address { get; init; }
    public DateTime RegistrationDate { get; init; }

    public Student ToStudentShim()
    {
        return new Student
        {
            Id = StudentId,
            Code = Code ?? string.Empty,
            Name = Name ?? "-",
            Phone = Phone ?? string.Empty,
            ParentPhone = ParentPhone ?? string.Empty,
            NationalId = NationalId ?? string.Empty,
            Notes = Notes,
            CallCenter = CallCenter,
            Details = Details,
            Address = Address,
            RegistrationDate = RegistrationDate
        };
    }
}

public sealed class CallCenterReportRow
{
    public int Rank { get; init; }
    public string? AgentName { get; init; }
    public int StudentCount { get; init; }
    public double Percentage { get; init; }
    public string StudentNamesList { get; init; } = string.Empty;
}

public sealed class ReceptionistReportRow
{
    public int Rank { get; init; }
    public string? AgentName { get; init; }
    public int StudentCount { get; init; }
    public double Percentage { get; init; }
    public string StudentNamesList { get; init; } = string.Empty;
}

}
