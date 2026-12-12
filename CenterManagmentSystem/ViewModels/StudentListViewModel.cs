using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.SqlClient;
namespace CenterManagmentSystem.ViewModels;

public partial class StudentListViewModel : ObservableObject, IDisposable
{
    private readonly IStudentService _studentService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;
    private readonly IWhatsAppService? _whatsAppService;
    private readonly ICourseContext _courseContext;
    private readonly IRefreshService _refreshService;
    private readonly IConfigService _config;
    private readonly IEnrollmentService _enrollmentService;
    private bool _isInitialized;

    private readonly EventHandler<CourseChangedEventArgs> _courseChangedHandler;
    private PropertyChangedEventHandler? _globalStatePropertyChangedHandler;
    private readonly Action _whatsAppStatusHandler;

    [ObservableProperty]
    private ObservableCollection<Student> _students = new();

    [ObservableProperty]
    private int _pageSize = 30;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private int _totalPages = 1;

    [ObservableProperty]
    private int _totalStudents;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private Student? _selectedStudent;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddStudentCommand))]
    [NotifyCanExecuteChangedFor(nameof(EditStudentCommand))]
    [NotifyCanExecuteChangedFor(nameof(NavigateToPaymentCommand))]
    [NotifyCanExecuteChangedFor(nameof(NavigateToReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextPageCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevPageCommand))]
    private bool _isLoading;

    private readonly ICourseService _courseService;
    
    [ObservableProperty]
    private ObservableCollection<Course> _courses = new();

    [ObservableProperty]
    private Course? _selectedCourse;

    private readonly Func<Func<Task>, Student?, StudentFormViewModel> _studentFormFactory;
    private readonly Func<Student, int, ObservableObject?, StudentProfileViewModel> _studentProfileFactory; // Updated Type
    private readonly Func<Student, SendWhatsAppViewModel> _sendWhatsAppFactory;
    private bool _isInternalCourseChange;

    public StudentListViewModel(IStudentService studentService, ICourseService courseService, IServiceProvider serviceProvider, IDialogService dialogService, IGlobalState globalState, ICourseContext courseContext,
        IRefreshService refreshService, IConfigService config,
        Func<Func<Task>, Student?, StudentFormViewModel> studentFormFactory,
        Func<Student, int, ObservableObject?, StudentProfileViewModel> studentProfileFactory, // Updated Param
        Func<Student, SendWhatsAppViewModel> sendWhatsAppFactory,
        IEnrollmentService enrollmentService,
        IWhatsAppService? whatsAppService = null)
    {
        _studentService = studentService;
        _courseService = courseService;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        _globalState = globalState;
        _courseContext = courseContext;
        _refreshService = refreshService;
        _config = config;
        _studentFormFactory = studentFormFactory;
        _studentProfileFactory = studentProfileFactory; 
        _sendWhatsAppFactory = sendWhatsAppFactory;
        _enrollmentService = enrollmentService;
        _whatsAppService = whatsAppService;
        
        // Reload when context changes naturally
        _courseChangedHandler = (s, e) =>
        {
            if (_isInternalCourseChange) return;

            if (SelectedCourse?.Id != e.NewCourse?.Id)
            {
                _isInternalCourseChange = true;
                SelectedCourse = e.NewCourse;
                _isInternalCourseChange = false;
            }
            _ = LoadDataAsync();
        };
        _courseContext.CourseChanged += _courseChangedHandler;
        
        // Initial setup
        _ = LoadCoursesAndInitAsync();

        // Silent auto-refresh (no popups, no loading UI disruptions)
        _refreshService.StartAutoRefresh(SilentRefreshAsync, _config.Settings.AutoRefreshIntervalSeconds);
        if (_globalState is INotifyPropertyChanged npc)
        {
            _globalStatePropertyChangedHandler = (s, e) =>
            {
                if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
                {
                    OnPropertyChanged(nameof(CanManageStudents));
                    OnPropertyChanged(nameof(CanManagePayments));
                    OnPropertyChanged(nameof(CanViewReports));

                    AddStudentCommand.NotifyCanExecuteChanged();
                    EditStudentCommand.NotifyCanExecuteChanged();
                    NavigateToPaymentCommand.NotifyCanExecuteChanged();
                    NavigateToReportCommand.NotifyCanExecuteChanged();
                }
            };
            npc.PropertyChanged += _globalStatePropertyChangedHandler;
        }

        // 3. Messaging: Listen for Data Changes from other parts of the app
        WeakReferenceMessenger.Default.Register<Generic.StudentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.EnrollmentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });
        
        // Note: PaymentChangedMessage should also probably trigger a refresh if we show "Balance" in list
        WeakReferenceMessenger.Default.Register<Generic.PaymentChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.BranchChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(LoadCoursesAndInitAsync);
        });

        // AUTO-RELOAD when the app switches between Online and Offline modes
        WeakReferenceMessenger.Default.Register<Generic.ConnectionStateChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            Serilog.Log.Information("StudentList: Connection state changed to {State}. Reloading data.", m.IsOnline ? "ONLINE" : "OFFLINE");
            _ = Application.Current.Dispatcher.InvokeAsync(LoadDataAsync);
        });

        // WhatsApp Status Sync
        _whatsAppStatusHandler = () => 
        {
            OnPropertyChanged(nameof(WhatsAppConnected));
        };

        if (_whatsAppService != null)
        {
            _whatsAppService.StatusChanged += _whatsAppStatusHandler;
        }
    }

    public bool WhatsAppConnected => _whatsAppService?.IsConnected ?? false;

    public void Dispose()
    {
        // Unregister Messenger
        WeakReferenceMessenger.Default.UnregisterAll(this);

        try
        {
            _refreshService.StopAutoRefresh();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentListViewModel: Failed to stop auto refresh during disposal"); }

        try
        {
            _refreshCts?.Cancel();
            _refreshCts = null;
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentListViewModel: Failed to cancel refresh CTS"); }

        try
        {
            if (_loadCts != null)
            {
                _loadCts.Cancel();
                _loadCts.Dispose();
                _loadCts = null;
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentListViewModel: Failed to dispose load CTS"); }

        try
        {
            if (_searchCts != null)
            {
                _searchCts.Cancel();
                _searchCts.Dispose();
                _searchCts = null;
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentListViewModel: Failed to dispose search CTS"); }

        try
        {
            _courseContext.CourseChanged -= _courseChangedHandler;
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentListViewModel: Failed to unsubscribe from CourseContext"); }

        try
        {
            if (_globalState is INotifyPropertyChanged npc && _globalStatePropertyChangedHandler != null)
            {
                npc.PropertyChanged -= _globalStatePropertyChangedHandler;
                _globalStatePropertyChangedHandler = null;
            }

            if (_whatsAppService != null)
            {
                _whatsAppService.StatusChanged -= _whatsAppStatusHandler;
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "StudentListViewModel: Failed to unsubscribe from WhatsApp service"); }
    }

    public bool CanManageStudents => _globalState.CurrentUser?.CanManageStudents == true;
    public bool CanManagePayments => _globalState.CurrentUser?.CanManagePayments == true;
    public bool CanViewReports => _globalState.CurrentUser?.CanViewReports == true;

    private bool CanAddStudent()
    {
        return !IsLoading && CanManageStudents;
    }

    private bool CanNavigateToPayment()
    {
        return !IsLoading && CanManagePayments;
    }

    private bool CanNavigateToReport()
    {
        return !IsLoading && CanViewReports;
    }

    private bool _isRefreshing;
    private CancellationTokenSource? _refreshCts;

    private async Task SilentRefreshAsync()
    {
        if (_isRefreshing) return;
        _isRefreshing = true;

        _refreshCts?.Cancel();
        var tokenSource = new CancellationTokenSource();
        _refreshCts = tokenSource;
        var token = tokenSource.Token;

        try
        {
            // Avoid changing IsLoading to prevent any UI indicators blinking.
            if (_courseContext.CurrentCourse == null) return;
            var currentSelectedId = SelectedStudent?.Id;

            // Silent refresh should NEVER load full lists. Refresh current page only.
            var courseId = _courseContext.CurrentCourse.Id;
            (List<Student> list, int total) result = !string.IsNullOrWhiteSpace(SearchQuery)
                ? await _studentService.SearchByCoursePageAsync(courseId, SearchQuery, SelectedFilter, CurrentPage, PageSize, token)
                : await _studentService.GetByCoursePageAsync(courseId, CurrentPage, PageSize, token);
            
            if (token.IsCancellationRequested) return;

            var startRank = (CurrentPage - 1) * PageSize;
            for (int i = 0; i < result.list.Count; i++)
            {
                result.list[i].SequenceNumber = startRank + i + 1;
            }

            Students = new ObservableCollection<Student>(result.list);
            TotalStudents = result.total;
            TotalPages = Math.Max(1, (int)Math.Ceiling(result.total / (double)Math.Max(1, PageSize)));

            if (currentSelectedId.HasValue)
            {
                SelectedStudent = Students.FirstOrDefault(s => s.Id == currentSelectedId.Value);
            }
        }
        catch (OperationCanceledException)
        {
            // Ignored
        }
        catch
        {
            // Silent fail on auto-refresh
        }
        finally
        {
            _isRefreshing = false;
            // Safe disposal: Only dispose if it's the exact same instance we started with.
            if (ReferenceEquals(_refreshCts, tokenSource))
            {
                _refreshCts = null;
                try { tokenSource.Dispose(); } catch { }
            }
        }
    }

    private async Task LoadPageInternalAsync(CancellationToken token)
    {
        if (_courseContext.CurrentCourse == null) return;

        var courseId = _courseContext.CurrentCourse.Id;
        var safePageSize = Math.Clamp(PageSize, 20, 500);
        var safePage = Math.Max(1, CurrentPage);

        (List<Student> list, int total) result;
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            result = await _studentService.SearchByCoursePageAsync(courseId, SearchQuery, SelectedFilter, safePage, safePageSize, token);
        }
        else
        {
            result = await _studentService.GetByCoursePageAsync(courseId, safePage, safePageSize, token);
        }

        if (token.IsCancellationRequested) return;

        TotalStudents = result.total;
        PageSize = safePageSize;
        TotalPages = Math.Max(1, (int)Math.Ceiling(result.total / (double)safePageSize));
        CurrentPage = Math.Clamp(safePage, 1, TotalPages);

        var startRank = (safePage - 1) * safePageSize;
        for (int i = 0; i < result.list.Count; i++)
        {
            result.list[i].SequenceNumber = startRank + i + 1;
        }

        Students = new ObservableCollection<Student>(result.list);
    }
    
    private async Task LoadCoursesAndInitAsync()
    {
        try
        {
            // 1. Load Courses (Uses Shared DB Context)
            var courses = await _courseService.GetAllAsync();
            Courses = new ObservableCollection<Course>(courses);

            // 2. Determine Selection
            Course? targetCourse = null;
            if (_courseContext.CurrentCourse != null)
            {
                targetCourse = Courses.FirstOrDefault(c => c.Id == _courseContext.CurrentCourse.Id);
            }
            
            if (targetCourse == null && Courses.Any())
            {
                targetCourse = Courses.FirstOrDefault();
            }

            // 3. Apply Selection
            // If we set SelectedCourse, it triggers OnSelectedCourseChanged -> SetCurrentCourse.
            // If SetCurrentCourse changes value -> Event Fires -> LoadDataAsync runs.
            // If SetCurrentCourse DOES NOT change value -> Event DOES NOT fire -> We must manually load data.
            
            if (targetCourse != null)
            {
                bool contextWillChange = _courseContext.CurrentCourse?.Id != targetCourse.Id;
                
                _isInternalCourseChange = true;
                SelectedCourse = targetCourse; 
                _isInternalCourseChange = false;
                
                if (!contextWillChange)
                {
                    // Context didn't change, so event won't fire. Manually load data.
                    await LoadDataAsync();
                }
            }
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            Serilog.Log.Warning(ex, "StudentList: SQL Server unreachable during course load, switching to offline mode.");
            _globalState.IsConnected = false;
            // Retry from SQLite
            try
            {
                var courses = await _courseService.GetAllAsync();
                Courses = new System.Collections.ObjectModel.ObservableCollection<Models.Course>(courses);
            }
            catch { }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError("فشل تحميل الدورات: " + ex.Message);
        }
    }

    partial void OnSelectedCourseChanged(Course? value)
    {
        if (value != null && !_isInternalCourseChange)
        {
            _isInternalCourseChange = true;
            _courseContext.SetCurrentCourse(value);
            _isInternalCourseChange = false;

            _ = LoadDataAsync();
        }
    }

    public async Task FilterByCourseAsync(int courseId)
    {
        if (Courses.Count == 0)
        {
            await LoadCoursesAndInitAsync();
        }
        var course = Courses.FirstOrDefault(c => c.Id == courseId);
        if (course != null)
        {
            SelectedCourse = course;
        }
        else
        {
            CurrentPage = 1;
            await LoadDataAsync();
        }
    }

    private CancellationTokenSource? _loadCts;

    private async Task LoadDataAsync()
    {
        // 1. Cancel previous load safely
        var oldCts = _loadCts;
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { }
            // Do NOT call Dispose() here. Let the finally block of the previous execution handle it.
        }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;

        // Guard: No active course -> clear list or show empty
        if (_courseContext.CurrentCourse == null)
        {
            Students.Clear();
            return;
        }

        IsLoading = true;
        bool retryWithOffline = false;

        try
        {
            // Debounce slightly to allow rapid switching without hammering the DB
            await Task.Delay(100, token);
            
            await LoadPageInternalAsync(token);
        }
        catch (OperationCanceledException)
        {
             // Ignore
        }
        catch (SqlException ex) when (ex.Message.Contains("cancelled by user"))
        {
            // Ignore SQL cancellation
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            // INSTANT OFFLINE FAILOVER: Don't show error dialogs for network issues.
            Serilog.Log.Warning(ex, "StudentList: SQL Server unreachable, switching to offline mode and retrying from SQLite cache.");
            _globalState.IsConnected = false;
            retryWithOffline = true;
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في تحميل بيانات المتدربين: {ex.Message}");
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

        // Retry from SQLite after switching to offline mode
        if (retryWithOffline)
        {
            try
            {
                Serilog.Log.Information("StudentList: Retrying data load from SQLite offline cache...");
                var retryCts = new CancellationTokenSource();
                _loadCts = retryCts;
                IsLoading = true;
                try
                {
                    await LoadPageInternalAsync(retryCts.Token);
                    Serilog.Log.Information("StudentList: Successfully loaded data from SQLite offline cache.");
                }
                finally
                {
                    IsLoading = false;
                    if (ReferenceEquals(_loadCts, retryCts))
                    {
                        _loadCts = null;
                        try { retryCts.Dispose(); } catch { }
                    }
                }
            }
            catch (Exception retryEx)
            {
                Serilog.Log.Error(retryEx, "StudentList: Failed to load data from SQLite offline cache.");
            }
        }
    }

    private bool CanPrevPage() => !IsLoading && CurrentPage > 1;
    private bool CanNextPage() => !IsLoading && CurrentPage < TotalPages;

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;

        try 
        {
            await _enrollmentService.UpdateLatePenaltiesAsync();
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "Error updating penalties during StudentList initialization"); }

        await LoadDataAsync();
        _isInitialized = true;
    }

    [RelayCommand(CanExecute = nameof(CanPrevPage))]
    public async Task PrevPage()
    {
        if (CurrentPage <= 1) return;
        CurrentPage--;
        await LoadDataAsync();
    }

    [RelayCommand(CanExecute = nameof(CanNextPage))]
    public async Task NextPage()
    {
        if (CurrentPage >= TotalPages) return;
        CurrentPage++;
        await LoadDataAsync();
    }

    partial void OnPageSizeChanged(int value)
    {
        if (value < 20) PageSize = 20;
        if (value > 500) PageSize = 500;
        CurrentPage = 1;
        _ = LoadDataAsync();
    }

    public enum SearchFilterType
    {
        All = 0,
        Name = 1,
        Code = 2,
        Phone = 3,
        NationalId = 4,

        // New Accounting Filters
        LatePayment = 5, // Has Overdue Installments
        DuePayment = 6,   // Has Installments Due Today or soon
        Archived = 7,     // Student is archived in current course
        CallCenter = 8,    // Search by Call Center agent name
        Address = 9       // Search by Student Address
    }

    [ObservableProperty]
    private SearchFilterType _selectedFilter = SearchFilterType.Code; // Default to Code as per user preference likely

    partial void OnSearchQueryChanged(string value)
    {
        CurrentPage = 1;
        _ = SearchCommand.ExecuteAsync(null);
    }
    
    partial void OnSelectedFilterChanged(SearchFilterType value)
    {
        CurrentPage = 1;
        _ = SearchCommand.ExecuteAsync(null);
    }

    private CancellationTokenSource? _searchCts;

    [RelayCommand]
    public async Task Search()
    {
        // 1. Cancel previous search safely
        var oldCts = _searchCts;
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { }
            // Do NOT call Dispose() here. Let the finally block of the previous execution handle it.
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;

        IsLoading = true;

        try
        {
            // Debounce slightly to avoid hammering DB on every keystroke
            await Task.Delay(500, token);

            if (_courseContext.CurrentCourse == null) 
            {
                Students.Clear();
                return;
            }

            await LoadPageInternalAsync(token);
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch (SqlException ex) when (ex.Message.Contains("cancelled by user"))
        {
            // Ignore SQL cancellation
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            // INSTANT OFFLINE FAILOVER: Switch to SQLite and retry search
            Serilog.Log.Warning(ex, "StudentList Search: SQL Server unreachable, switching to offline mode.");
            _globalState.IsConnected = false;
            // Retry from SQLite
            try { await LoadPageInternalAsync(token); } catch { }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في البحث: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
            if (ReferenceEquals(_searchCts, cts))
            {
                _searchCts = null;
                try { cts.Dispose(); } catch { }
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddStudent))]
    public void AddStudent()
    {
        if (IsLoading) return;
        IsLoading = true;
        try {
        Func<Task> onSaved = async () => 
        {
            WeakReferenceMessenger.Default.Send(new NavigationMessage(this));
            await LoadDataAsync();
        };

        var formVm = _studentFormFactory(onSaved, null);
        WeakReferenceMessenger.Default.Send(new NavigationMessage(formVm));
        } finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanAddStudent))]
    public void EditStudent(Student student)
    {
        if (student == null || IsLoading) return;
        IsLoading = true;
        try {

        Func<Task> onSaved = async () => 
        {
            WeakReferenceMessenger.Default.Send(new NavigationMessage(this));
            await LoadDataAsync();
        };

        var formVm = _studentFormFactory(onSaved, student);
        WeakReferenceMessenger.Default.Send(new NavigationMessage(formVm));
        } finally { IsLoading = false; }
    }

    [RelayCommand]
    public void ViewDetails(Student student)
    {
        if (student == null || IsLoading) return;
        IsLoading = true;
        try
        {
            var profileVm = _studentProfileFactory(student, 0, this);
            WeakReferenceMessenger.Default.Send(new NavigationMessage(profileVm));
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ أثناء فتح تفاصيل الطالب: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateToPayment))]
    public async Task NavigateToPayment()
    {
        if (IsLoading) return;
        
        try
        {
            var vm = _serviceProvider.GetRequiredService<InstallmentPaymentViewModel>();
            
            // 1. If we have a course context, ensure payment view knows it
            if (SelectedCourse != null)
            {
                vm.FilterByCourse(SelectedCourse.Id);
            }

            // 2. If a student is selected, pass them.
            if (SelectedStudent != null)
            {
                await vm.PreSelectStudentAsync(SelectedStudent);
            }
            
            WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
        }
        catch (Exception ex)
        {
             _dialogService.ShowError($"حدث خطأ أثناء الانتقال لصفحة الدفع: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task NavigateToStudentPayment(Student student)
    {
        if (student == null || IsLoading) return;
        IsLoading = true;
        try
        {
            var vm = _serviceProvider.GetRequiredService<InstallmentPaymentViewModel>();
            
            // Pass course context if available to narrow down search lists in payment view
            if (SelectedCourse != null)
            {
                vm.FilterByCourse(SelectedCourse.Id);
            }

            // Pre-select Student for Payment
            await vm.PreSelectStudentAsync(student);
            
            WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
        }
        catch (Exception ex)
        {
             _dialogService.ShowError($"حدث خطأ أثناء الانتقال لصفحة الدفع: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanNavigateToReport))]
    public async Task NavigateToReport(Student? student)
    {
        if (IsLoading) return;
        
        IsLoading = true;
        try
        {
            var vm = _serviceProvider.GetRequiredService<ReportViewModel>();
            
            // Priority: student param > SelectedStudent
            var targetStudent = student ?? SelectedStudent;
            
            // Pre-select course and student
            if (targetStudent != null)
            {
                await vm.PreSelectStudentAsync(targetStudent, SelectedCourse);
            }
            
            WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
        }
        catch (Exception ex)
        {
             _dialogService.ShowError($"حدث خطأ أثناء الانتقال لصفحة التقارير: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void SendWhatsApp(Student student)
    {
        if (student == null) return;

        try
        {
            var vm = _sendWhatsAppFactory(student);
            var view = _serviceProvider.GetRequiredService<CenterManagmentSystem.Views.SendWhatsAppDialog>();
            view.DataContext = vm;
            
            // Handle closing
            vm.CloseAction = () => view.Close();
            
            view.ShowDialog();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في فتح نافذة المراسلة: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SendWhatsAppToOverdue()
    {
        if (_courseContext.CurrentCourse == null) return;
        
        IsLoading = true;
        try
        {
            var allCourseStudents = await _studentService.GetByCourseAsync(_courseContext.CurrentCourse.Id);
            var overdueStudents = allCourseStudents.Where(s => s.HasOverdueInstallments).ToList();

            if (!overdueStudents.Any())
            {
                _dialogService.ShowWarning("لا يوجد طلاب لديهم أقساط متأخرة في هذه الدورة.");
                return;
            }

            var confirm = _dialogService.Confirm($"هل أنت متأكد من إرسال رسائل لـ {overdueStudents.Count} طالب لديهم أقساط متأخرة؟");
            if (!confirm) return;

            var vm = new SendWhatsAppBatchViewModel(
                 overdueStudents,
                 _whatsAppService!,
                 _serviceProvider.GetRequiredService<Func<CenterManagmentSystem.Data.AppDbContext>>(),
                 _serviceProvider.GetRequiredService<IActivityLogService>(),
                 _globalState,
                 _dialogService,
                 _courseContext,
                 "payment_overdue"
            );

            var view = new CenterManagmentSystem.Views.SendWhatsAppDialog();
            view.DataContext = vm;
            vm.CloseAction = () => view.Close();
            view.ShowDialog();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError("خطأ في بدء الإرسال للمتأخرين: " + ex.Message);
        }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    public async Task SendWhatsAppToUpcoming()
    {
        if (_courseContext.CurrentCourse == null) return;

        IsLoading = true;
        try
        {
            var allCourseStudents = await _studentService.GetByCourseAsync(_courseContext.CurrentCourse.Id);
            var upcomingStudents = allCourseStudents.Where(s => s.HasUpcomingInstallments).ToList();

            if (!upcomingStudents.Any())
            {
                _dialogService.ShowWarning("لا يوجد طلاب لديهم أقساط مستحقة قريباً.");
                return;
            }

            var confirm = _dialogService.Confirm($"هل أنت متأكد من إرسال رسائل لـ {upcomingStudents.Count} طالب لديهم أقساط مستحقة قريباً؟");
            if (!confirm) return;

            var vm = new SendWhatsAppBatchViewModel(
                 upcomingStudents,
                 _whatsAppService!,
                 _serviceProvider.GetRequiredService<Func<CenterManagmentSystem.Data.AppDbContext>>(),
                 _serviceProvider.GetRequiredService<IActivityLogService>(),
                 _globalState,
                 _dialogService,
                 _courseContext,
                 "payment_upcoming"
            );

            var view = new CenterManagmentSystem.Views.SendWhatsAppDialog();
            view.DataContext = vm;
            vm.CloseAction = () => view.Close();
            view.ShowDialog();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError("خطأ في بدء الإرسال للمستحقين: " + ex.Message);
        }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    public void SendWhatsAppToSelected(System.Collections.IList selectedItems)
    {
        if (selectedItems == null || selectedItems.Count == 0)
        {
            _dialogService.ShowError("لم يتم تحديد أي متدربين.");
            return;
        }

        var students = selectedItems.OfType<Student>().ToList();
        
        try
        {
             if (_whatsAppService == null)
             {
                  _dialogService.ShowError("خدمة الواتساب غير متوفرة.");
                  return;
             }

             var vm = new SendWhatsAppBatchViewModel(
                 students,
                 _whatsAppService,
                 _serviceProvider.GetRequiredService<Func<CenterManagmentSystem.Data.AppDbContext>>(),
                 _serviceProvider.GetRequiredService<IActivityLogService>(),
                 _globalState,
                 _dialogService,
                 _courseContext
             );

             var view = new CenterManagmentSystem.Views.SendWhatsAppDialog();
             view.DataContext = vm;
             vm.CloseAction = () => view.Close();
             view.ShowDialog();
        }
        catch (Exception ex)
        {
             _dialogService.ShowError("خطأ في بدء الإرسال للمحددين: " + ex.Message);
        }
    }

    [RelayCommand]
    public void NavigateToImport()
    {
         if (_courseContext.CurrentCourse == null)
         {
             _dialogService.ShowError("يرجى اختيار دورة تدريبية أولاً.");
             return;
         }

         try
         {
             var vm = _serviceProvider.GetRequiredService<ImportViewModel>();
             // Subscribe to reload when import is done?
             // Actually, when user comes back, OnNavigatedTo might trigger reload?
             // Or better: ImportViewModel can announce updates.
             // For now simple navigation.
             WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
         }
         catch (Exception ex)
         {
             _dialogService.ShowError("فشل فتح شاشة الاستيراد: " + ex.Message);
         }
    }

    /// <summary>
    /// Detects whether an exception is caused by a SQL Server network/connection failure.
    /// </summary>
    private static bool IsNetworkError(Exception ex)
    {
        var current = ex;
        while (current != null)
        {
            if (current is Microsoft.Data.SqlClient.SqlException sqlEx)
            {
                int[] networkCodes = { -1, -2, 2, 53, 121, 233, 10053, 10054, 10060, 11001 };
                if (networkCodes.Any(c => c == sqlEx.Number)) return true;
            }

            var msg = current.Message;
            if (msg.Contains("network", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("server was not found", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("not accessible", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("named pipes", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("transient failure", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("connection was forcibly closed", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("SqlServerRetryingExecutionStrategy", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("maximum number of retries", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("The connection is broken", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            current = current.InnerException;
        }

        return false;
    }
}
