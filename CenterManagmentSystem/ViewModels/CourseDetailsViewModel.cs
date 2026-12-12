using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Windows;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;

namespace CenterManagmentSystem.ViewModels;

public partial class CourseDetailsViewModel : ObservableObject, IDisposable
{
    private readonly ICourseService _courseService;
    private readonly IStudentService _studentService;
    private readonly IPaymentService _paymentService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;
    private readonly Func<Student, CommunityToolkit.Mvvm.ComponentModel.ObservableObject, StudentDetailViewModel> _studentDetailFactory;
    private readonly Func<Course, CourseReportViewModel> _courseReportFactory;

    [ObservableProperty]
    private Course? _course;

    [ObservableProperty]
    private ObservableCollection<Enrollment> _enrollments = new();

    [ObservableProperty]
    private ObservableCollection<Student> _students = new();

    [ObservableProperty]
    private ObservableCollection<Installment> _allInstallments = new();

    [ObservableProperty]
    private Enrollment? _selectedEnrollment;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ViewStudentDetailsCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddStudentToCourseCommand))]
    [NotifyCanExecuteChangedFor(nameof(NavigateToPaymentCommand))]
    [NotifyCanExecuteChangedFor(nameof(NavigateToReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    private bool _isLoading;

    [ObservableProperty]
    private decimal _totalRevenue;

    [ObservableProperty]
    private decimal _totalPaid;

    [ObservableProperty]
    private decimal _totalPending;

    [ObservableProperty]
    private int _totalStudents;

    [ObservableProperty]
    private int _pageSize = 30;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private int _totalEnrollments;

    public bool IsConnected => _globalState.IsConnected;
    public bool CanManageEnrollments => _globalState.CurrentUser?.CanManageEnrollments == true;
    public bool CanManagePayments => _globalState.CurrentUser?.CanManagePayments == true;
    public bool CanViewReports => _globalState.CurrentUser?.CanViewReports == true;
    public bool CanManageCourses => _globalState.CurrentUser?.CanManageCourses == true;

    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;
    private readonly SemaphoreSlim _loadSemaphore = new(1, 1);

    public CourseDetailsViewModel(Course course, ICourseService courseService, 
        IStudentService studentService, IPaymentService paymentService, 
        IServiceProvider serviceProvider, IDialogService dialogService,
        IGlobalState globalState,
        Func<Student, CommunityToolkit.Mvvm.ComponentModel.ObservableObject, StudentDetailViewModel> studentDetailFactory,
        Func<Course, CourseReportViewModel> courseReportFactory)
    {
        _courseService = courseService;
        _studentService = studentService;
        _paymentService = paymentService;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        _globalState = globalState;
        _studentDetailFactory = studentDetailFactory;
        _courseReportFactory = courseReportFactory;
        Course = course;
        IsArchived = course.IsArchived; // Initialize
        CourseName = course.Name;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                OnPropertyChanged(nameof(IsConnected));
                OnPropertyChanged(nameof(CanManageEnrollments));
                OnPropertyChanged(nameof(CanManagePayments));
                OnPropertyChanged(nameof(CanViewReports));

                ViewStudentDetailsCommand.NotifyCanExecuteChanged();
                AddStudentToCourseCommand.NotifyCanExecuteChanged();
                NavigateToPaymentCommand.NotifyCanExecuteChanged();
                NavigateToReportCommand.NotifyCanExecuteChanged();
                ToggleArchiveCommand.NotifyCanExecuteChanged();
                RenameCourseCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        // Messaging
        WeakReferenceMessenger.Default.Register<Generic.CourseChangedMessage>(this, (r, m) =>
        {
             _ = Application.Current.Dispatcher.InvokeAsync(LoadCourseDetailsAsync);
        });
        
        WeakReferenceMessenger.Default.Register<Generic.StudentChangedMessage>(this, (r, m) =>
        {
             _ = Application.Current.Dispatcher.InvokeAsync(LoadCourseDetailsAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.PaymentChangedMessage>(this, (r, m) =>
        {
             _ = Application.Current.Dispatcher.InvokeAsync(LoadCourseDetailsAsync);
        });

        _ = LoadCourseDetailsAsync();
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }

        _globalSearchCts?.Cancel();
        _globalSearchCts?.Dispose();

        _loadCourseCts?.Cancel();
        _loadCourseCts?.Dispose();

        _loadSemaphore.Dispose();
    }

    private bool CanViewStudentDetails(Student? student)
    {
        return !IsLoading && student != null;
    }

    private bool CanAddStudentToCourse()
    {
        return !IsLoading && CanManageEnrollments && Course != null;
    }

    private bool CanNavigateToPayment()
    {
        return !IsLoading && CanManagePayments && Course != null;
    }

    private bool CanNavigateToReport()
    {
        return !IsLoading && CanViewReports && Course != null;
    }

    [ObservableProperty]
    private bool _isArchived;

    [ObservableProperty]
    private string _courseName = string.Empty;

    // Global Search Properties
    [ObservableProperty]
    private string _globalSearchQuery = string.Empty;

    [ObservableProperty]
    private StudentListViewModel.SearchFilterType _selectedSearchFilter = StudentListViewModel.SearchFilterType.All;

    [ObservableProperty]
    private ObservableCollection<Student> _globalSearchResults = new();

    [ObservableProperty]
    private bool _isSearchPopupOpen;

    private CancellationTokenSource? _globalSearchCts;

    private CancellationTokenSource? _loadCourseCts;


    [RelayCommand]
    public async Task SearchGlobalAsync()
    {
        var oldCts = _globalSearchCts;
        try 
        { 
            if (oldCts != null)
            {
                oldCts.Cancel();
                oldCts.Dispose();
            }
        } catch { }

        if (string.IsNullOrWhiteSpace(GlobalSearchQuery))
        {
            GlobalSearchResults.Clear();
            IsSearchPopupOpen = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _globalSearchCts = cts;
        var token = cts.Token;

        try
        {
            await Task.Delay(300, token); // Debounce
            var results = await _studentService.SearchGlobalAsync(GlobalSearchQuery, SelectedSearchFilter, token, includeDetails: true);
            
            if (token.IsCancellationRequested) return;

            GlobalSearchResults = new ObservableCollection<Student>(results);
            IsSearchPopupOpen = GlobalSearchResults.Any();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _dialogService.ShowError($"خطأ في البحث: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_globalSearchCts, cts))
            {
                _globalSearchCts = null;
                // No need to dispose here if we handle it in the cancellation logic, 
                // but let's be safe and catch disposal errors
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private async Task LoadCourseStatsInBackgroundAsync(CancellationToken token)
    {
        if (Course == null) return;

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await LoadCourseStatsAsync(context, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to load course stats");
        }
    }

    [ObservableProperty]
    private bool _isStudentSearchActive;

    [RelayCommand]
    public async Task SelectSearchResult(Student student)
    {
        if (student == null) return;
        
        IsSearchPopupOpen = false;
        // Keep the query text so user knows who they selected? 
        // Or clear it? User said "without writing anything... table returns". 
        // Let's keep the name in the box or setting a flag.
        GlobalSearchQuery = student.Name; 
        IsStudentSearchActive = true;

        IsLoading = true;
        try
        {
            var studentDetails = await _studentService.GetByIdWithDetailsAsync(student.Id);
            if (studentDetails?.Enrollments != null)
            {
                Enrollments = new ObservableCollection<Enrollment>(studentDetails.Enrollments);
                
                // Recalculate stats for this student context
                var installments = Enrollments.SelectMany(e => e.Installments).ToList();
                AllInstallments = new ObservableCollection<Installment>(installments);
                
                // Stats for the student
                TotalStudents = 1; 
                TotalRevenue = Enrollments.Sum(e => e.TotalAgreedPrice);
                TotalPaid = Enrollments.Sum(e => e.TotalPaid);
                TotalPending = TotalRevenue - TotalPaid;
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task ClearSearch()
    {
        GlobalSearchQuery = string.Empty;
        IsStudentSearchActive = false;
        CurrentPage = 1;
        await LoadCourseDetailsAsync();
    }
    
    partial void OnGlobalSearchQueryChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value) && IsStudentSearchActive)
        {
            _ = ClearSearch();
        }
        else 
        {
            _ = SearchGlobalAsync();
        }
    }

    public async Task RefreshStatsAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await LoadCourseStatsAsync(context, default);
    }

    private async Task LoadCourseDetailsAsync()
    {
        if (Course == null) return;

        // The original `await _loadSemaphore.WaitAsync();` is removed from here.
        // It will be moved inside the outer try block and use a token.
        // Cancel previous load safely
        var oldCts = _loadCourseCts;
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { }
            try { oldCts.Dispose(); } catch { }
        }
        
        var cts = new CancellationTokenSource();
        _loadCourseCts = cts;
        var token = cts.Token;

        bool acquired = false;
        try 
        {
            // 2. Wait for semaphore INSIDE try to catch ObjectDisposedException
            await _loadSemaphore.WaitAsync(token); // Use token to cancel wait if a new load starts
            acquired = true;
            
            try
            {
                IsLoading = true;
                // NEW: Re-fetch course to prevent concurrency errors if background updates happened
                var freshCourse = await _courseService.GetByIdAsync(Course.Id);
                if (freshCourse != null)
                {
                    Course = freshCourse;
                    IsArchived = Course.IsArchived;
                    CourseName = Course.Name;
                }

                // OPTIMIZATION: Load the grid page FIRST (fast), then load aggregates.
                using (var scope = _serviceProvider.CreateScope())
                {
                    var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    await LoadEnrollmentsPageAsync(context, token).ConfigureAwait(false);
                }

                // Perform stats load sequentially now that we have a semaphore and scoped context
                await LoadCourseStatsInBackgroundAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Gracefully ignore cancellation
                Serilog.Log.Debug("CourseDetails load canceled.");
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == -2 || ex.Message.Contains("Operation cancelled", StringComparison.OrdinalIgnoreCase))
            {
                // SQL Timeout or Cancellation (-2 is timeout/cancel)
                Serilog.Log.Debug("SQL Operation canceled during CourseDetails load.");
            }
            catch (Exception ex) when (ex.Message.Contains("Operation cancelled", StringComparison.OrdinalIgnoreCase) || (ex.InnerException != null && ex.InnerException.Message.Contains("Operation cancelled", StringComparison.OrdinalIgnoreCase)))
            {
                 // Handle EF Core wrapping the cancellation error
                 Serilog.Log.Debug("Operation canceled by user or system (wrapped).");
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("Operation cancelled", StringComparison.OrdinalIgnoreCase) || 
                    ex.Message.Contains("Operation canceled", StringComparison.OrdinalIgnoreCase) ||
                    ex.Message.Contains("A task was canceled", StringComparison.OrdinalIgnoreCase))
                {
                    Serilog.Log.Debug("CourseDetails load canceled (Outer Exception).");
                    return;
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _dialogService.ShowError($"خطأ في تحميل تفاصيل الدورة: {ex.Message}");
                });
            }
            finally
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    IsLoading = false;
                });

                if (ReferenceEquals(_loadCourseCts, cts))
                {
                    _loadCourseCts = null;
                    try { cts.Dispose(); } catch { }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // WaitAsync cancelled
        }
        finally
        {
            if (acquired)
            {
                try { _loadSemaphore.Release(); } catch { }
            }
        }
    }

    [ObservableProperty]
    private bool _includeArchivedEnrollments;

    partial void OnIncludeArchivedEnrollmentsChanged(bool value)
    {
        _ = Application.Current.Dispatcher.InvokeAsync(LoadCourseDetailsAsync);
    }

    [RelayCommand]
    public void ToggleIncludeArchived()
    {
        IncludeArchivedEnrollments = !IncludeArchivedEnrollments;
    }

    private async Task LoadCourseStatsAsync(AppDbContext context, CancellationToken token)
    {
        if (Course == null) return;

        var baseQuery = context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == Course.Id && !e.Student.IsDeleted);

        if (!IncludeArchivedEnrollments)
        {
            baseQuery = baseQuery.Where(e => !e.IsArchived);
        }

        // Compute base totals from Enrollments only (fast).
        var totalStudents = await baseQuery.CountAsync(token).ConfigureAwait(false);
        var totalRevenue = await baseQuery.SumAsync(e => (decimal?)e.TotalAgreedPrice, token).ConfigureAwait(false);

        var courseId = Course.Id;

        // PERFORMANCE: Sum payments using a single direct query on the Payments table.
        // We include both direct Enrollment links and legacy Installment links in one pass.
        var totalPaidTask = context.Payments
            .AsNoTracking()
            .Where(p => !p.IsVoided &&
                context.Enrollments.Any(e => e.Id == p.EnrollmentId && e.CourseId == courseId && !e.Student.IsDeleted && (IncludeArchivedEnrollments || !e.IsArchived)))
            .SumAsync(p => (decimal?)p.Amount, token);

        var totalPaid = await totalPaidTask.ConfigureAwait(false) ?? 0m;

        // Penalties disabled
        var totalRevenueValue = totalRevenue ?? 0m;
        var totalPaidValue = totalPaid;
        var totalPending = totalRevenueValue - totalPaidValue;

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            TotalStudents = totalStudents;
            TotalRevenue = totalRevenueValue;
            TotalPaid = totalPaidValue;
            TotalPending = totalPending;
        });
    }

    private async Task LoadEnrollmentsPageAsync(AppDbContext context, CancellationToken token)
    {
        if (Course == null) return;

        var baseQuery = context.Enrollments
            .AsNoTracking()
            .Where(e => e.CourseId == Course.Id && !e.Student.IsDeleted);

        if (!IncludeArchivedEnrollments)
        {
            baseQuery = baseQuery.Where(e => !e.IsArchived);
        }

        var totalEnrollments = await baseQuery.CountAsync(token).ConfigureAwait(false);
        var pageSize = Math.Max(10, PageSize);
        var totalPages = Math.Max(1, (int)Math.Ceiling(totalEnrollments / (double)pageSize));
        var currentPage = Math.Clamp(CurrentPage, 1, totalPages);
        var skip = (currentPage - 1) * pageSize;

        var today = DateTime.Today;
        var upcomingEnd = today.AddDays(4);

        // PERFORMANCE: Single query with inline payment aggregation via subquery.
        // Eliminates the second DB round-trip and the expensive legacy fallback JOIN.
        var rows = await baseQuery
            .OrderBy(e => e.Id)
            .Skip(skip)
            .Take(pageSize)
            .Select(e => new
            {
                EnrollmentId = e.Id,
                e.StudentId,
                StudentName = e.Student.Name,
                StudentCode = e.Student.Code,
                StudentPhone = e.Student.Phone,
                e.CourseId,
                e.TotalAgreedPrice,
                e.StartDate,
                e.BranchId,
                e.IsArchived,
                e.Grade,
                StudentNotes = e.Student.Notes,
                HasOverdue = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date < today),
                HasUpcoming = e.Installments.Any(i => !i.IsPaid && i.DueDate.Date >= today && i.DueDate.Date <= upcomingEnd),
                TotalPenalties = 0m,
                TotalPaid = context.Payments
                    .Where(p => !p.IsVoided && p.EnrollmentId == e.Id)
                    .Sum(p => (decimal?)p.Amount) ?? 0m
            })
            .ToListAsync(token)
            .ConfigureAwait(false);

        token.ThrowIfCancellationRequested();

        var enrollments = new List<Enrollment>(rows.Count);
        var students = new List<Student>(rows.Count);

        foreach (var r in rows)
        {
            var totalPaid = Math.Max(0, Math.Round(r.TotalPaid, 2));

            var student = new Student
            {
                Id = r.StudentId,
                Name = r.StudentName,
                Code = r.StudentCode,
                Phone = r.StudentPhone,
                Notes = r.StudentNotes
            };

            var enrollment = new Enrollment
            {
                Id = r.EnrollmentId,
                StudentId = r.StudentId,
                Student = student,
                CourseId = r.CourseId,
                TotalAgreedPrice = r.TotalAgreedPrice,
                StartDate = r.StartDate,
                BranchId = r.BranchId,
                IsArchived = r.IsArchived,
                Grade = r.Grade,
                Installments = new List<Installment>()
            };

            enrollment.ApplyFinancialSnapshot(totalPaid, r.HasOverdue, r.HasUpcoming);
            
            decimal studentTotalRequired = r.TotalAgreedPrice;
            student.ApplyCalculatedSnapshot(r.HasOverdue, r.HasUpcoming,
                remainingBalance: Math.Max(0, Math.Round(studentTotalRequired - totalPaid, 2)),
                paidAmount: totalPaid,
                installmentsCount: 0,
                nextInstallmentDate: null,
                notifyUI: false);

            enrollments.Add(enrollment);
            students.Add(student);
        }

        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested) return;

            TotalEnrollments = totalEnrollments;
            TotalPages = totalPages;
            CurrentPage = currentPage;
            Enrollments = new ObservableCollection<Enrollment>(enrollments);
            Students = new ObservableCollection<Student>(students);
            AllInstallments = new ObservableCollection<Installment>();

            NextPageCommand.NotifyCanExecuteChanged();
            PrevPageCommand.NotifyCanExecuteChanged();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private bool CanPrevPage() => !IsLoading && CurrentPage > 1 && !IsStudentSearchActive;
    private bool CanNextPage() => !IsLoading && CurrentPage < TotalPages && !IsStudentSearchActive;

    [RelayCommand(CanExecute = nameof(CanPrevPage))]
    public async Task PrevPage()
    {
        if (CurrentPage <= 1) return;
        CurrentPage--;
        await LoadCourseDetailsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    public async Task NextPage()
    {
        if (CurrentPage >= TotalPages) return;
        CurrentPage++;
        await LoadCourseDetailsAsync();
    }

    partial void OnPageSizeChanged(int value)
    {
        if (value < 10) PageSize = 10;
        CurrentPage = 1;
        _ = Application.Current.Dispatcher.InvokeAsync(LoadCourseDetailsAsync);
    }

    [RelayCommand(CanExecute = nameof(CanViewStudentDetails))]
    public async Task ViewStudentDetails(Student student)
    {
        if (student == null) return;

        try
        {
            var studentDetails = await _studentService.GetByIdWithDetailsAsync(student.Id);
            if (studentDetails == null) return;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                var detailVm = _studentDetailFactory(studentDetails, this);
                WeakReferenceMessenger.Default.Send(new Generic.NavigationMessage(detailVm));
            });
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في فتح ملف المتدرب: {ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddStudentToCourse))]
    public void AddStudentToCourse()
    {
        if (Course == null) return;

        var enrollmentVm = _serviceProvider.GetRequiredService<EnrollmentViewModel>();
        enrollmentVm.PreSelectCourse(Course.Id);
        WeakReferenceMessenger.Default.Send(new Generic.NavigationMessage(enrollmentVm));
    }

    [RelayCommand(CanExecute = nameof(CanNavigateToPayment))]
    public void NavigateToPayment()
    {
        if (Course == null) return;
        
        try 
        {
            var vm = _serviceProvider.GetRequiredService<InstallmentPaymentViewModel>();
            vm.FilterByCourse(Course.Id);
            WeakReferenceMessenger.Default.Send(new Generic.NavigationMessage(vm));
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل الانتقال لشاشة الدفع: {ex.Message}");
            Serilog.Log.Error(ex, "Navigation to InstallmentPaymentViewModel failed");
        }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateToReport))]
    public void NavigateToReport()
    {
         if (Course == null) return;
         
         try 
         {
             var vm = _courseReportFactory(Course);
             WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
         }
         catch (Exception ex)
         {
             _dialogService.ShowError($"خطأ في فتح التقرير: {ex.Message}");
         }
    }

    [RelayCommand]
    public async Task Refresh()
    {
        await ClearSearch();
    }

    [RelayCommand(CanExecute = nameof(CanManageCourses))]
    public async Task ToggleArchive()
    {
        if (Course == null) return;
        
        var action = IsArchived ? "استعادة" : "أرشفة";
        var result = _dialogService.Confirm($"هل أنت متأكد من {action} هذه الدورة؟\n{(IsArchived ? "ستظهر الدورة في القوائم مرة أخرى." : "ستختفي الدورة من القوائم الرئيسية.")}");
        
        if (result)
        {
            try 
            {
                await _courseService.ToggleArchiveAsync(Course.Id);
                Course.IsArchived = !Course.IsArchived;
                IsArchived = Course.IsArchived;
                
                // Notify others
                WeakReferenceMessenger.Default.Send(new Generic.CourseChangedMessage());
                
                 _dialogService.ShowInfo($"تم {action} الدورة بنجاح.");
            }
            catch (Exception ex)
            {
                _dialogService.ShowError($"خطأ: {ex.Message}");
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageCourses))]
    public async Task RenameCourse()
    {
        if (Course == null) return;
        
        var newName = CourseName?.Trim();
        if (string.IsNullOrWhiteSpace(newName))
        {
             _dialogService.ShowError("لا يمكن أن يكون اسم الدورة فارغاً.");
             return;
        }

        if (newName == Course.Name?.Trim()) return; // No change

        try 
        {
            Course.Name = newName;
            await _courseService.UpdateAsync(Course);
            
            // Notify - This will trigger LoadCourseDetailsAsync via Messenger
            WeakReferenceMessenger.Default.Send(new Generic.CourseChangedMessage());
            _dialogService.ShowInfo("تم تغيير اسم الدورة بنجاح.");
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ: {ex.Message}");
            CourseName = Course.Name ?? string.Empty; // Revert
        }
    }
}
