using System.Collections.ObjectModel;
using System.Windows;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using CenterManagmentSystem.Data;
using Microsoft.Extensions.DependencyInjection;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.Messaging;
using System.Diagnostics;
using System.Linq;

namespace CenterManagmentSystem.ViewModels;

public partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly Func<AppDbContext> _contextFactory;
    private readonly ICourseService _courseService;
    private readonly IStudentService _studentService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IGlobalState _globalState;
    private readonly IAlertService _alertService;
    private readonly IDialogService _dialogService;
    private readonly IRefreshService _refreshService;
    private readonly IConfigService _configService;
    private readonly IEnrollmentService _enrollmentService;

    [ObservableProperty]
    private ObservableCollection<CenterAlert> _activeAlerts = new();

    [ObservableProperty]
    private AlertSummary _alertSummary = new();

    [ObservableProperty]
    private ObservableCollection<CourseCategoryGroup> _categories = new();

    [ObservableProperty]
    private int _totalStudentsCount;

    [ObservableProperty]
    private int _activeCoursesCount;

    [ObservableProperty]
    private int _totalBranchesCount;

    [ObservableProperty]
    private ObservableCollection<MonthlyStatsItem> _monthlyRevenue = new();

    [ObservableProperty]
    private ObservableCollection<TopCourseItem> _topCourses = new();

    [ObservableProperty]
    private bool _isLoading;

    public bool CanViewFinancials => _globalState.CurrentUser?.Role == UserRole.Admin || _globalState.CurrentUser?.CanViewFinancialReports == true;

    private bool _isInitialized;

    private CancellationTokenSource? _loadCts;

    public DashboardViewModel(
        Func<AppDbContext> contextFactory,
        ICourseService courseService,
        IStudentService studentService,
        IAlertService alertService,
        IServiceProvider serviceProvider,
        IGlobalState globalState,
        IDialogService dialogService,
        IRefreshService refreshService,
        IConfigService configService,
        IEnrollmentService enrollmentService)
    {
        _contextFactory = contextFactory;
        _courseService = courseService;
        _studentService = studentService;
        _alertService = alertService;
        _serviceProvider = serviceProvider;
        _globalState = globalState;
        _dialogService = dialogService;
        _refreshService = refreshService;
        _configService = configService;
        _enrollmentService = enrollmentService;

        // Messaging: Refresh stats when data changes globally
        WeakReferenceMessenger.Default.Register<Generic.StudentChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            _ = Application.Current.Dispatcher.InvokeAsync(LoadStatsAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.PaymentChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            _ = Application.Current.Dispatcher.InvokeAsync(LoadStatsAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.EnrollmentChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            _ = Application.Current.Dispatcher.InvokeAsync(LoadStatsAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.BranchChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            _ = Application.Current.Dispatcher.InvokeAsync(LoadStatsAsync);
        });

        WeakReferenceMessenger.Default.Register<Generic.CourseChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            _ = Application.Current.Dispatcher.InvokeAsync(LoadStatsAsync);
        });

        // AUTO-RELOAD when the app switches between Online and Offline modes.
        // This ensures the Dashboard immediately reflects data from either SQL Server or SQLite.
        WeakReferenceMessenger.Default.Register<Generic.ConnectionStateChangedMessage>(this, (r, m) =>
        {
            if (!_isInitialized) return;
            Serilog.Log.Information("Dashboard: Connection state changed to {State}. Reloading stats.", m.IsOnline ? "ONLINE" : "OFFLINE");
            _ = Application.Current.Dispatcher.InvokeAsync(LoadStatsAsync);
        });

        _refreshService.StartAutoRefresh(SilentRefreshAsync, _configService.Settings.AutoRefreshIntervalSeconds);
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        try { _refreshService.StopAutoRefresh(); } catch (Exception ex) { Serilog.Log.Error(ex, "DashboardViewModel: Failed to stop auto refresh during disposal"); }
        
        try
        {
            if (_loadCts != null)
            {
                _loadCts.Cancel();
                _loadCts.Dispose();
                _loadCts = null;
            }
        }
        catch (Exception ex) { Serilog.Log.Error(ex, "DashboardViewModel: Failed to dispose load CTS"); }
    }

    private async Task SilentRefreshAsync()
    {
        if (IsLoading || !_isInitialized) return;
        try
        {
            await LoadStatsInternalAsync(true);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Dashboard silent refresh failed");
        }
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized) return;
        _isInitialized = true;

        var sw = Stopwatch.StartNew();
        try
        {
            await _enrollmentService.UpdateLatePenaltiesAsync();
            await LoadStatsAsync();
        }
        finally
        {
            sw.Stop();
            Serilog.Log.Information("DashboardViewModel InitializeAsync took {ElapsedMs}ms", sw.ElapsedMilliseconds);
        }
    }

    [RelayCommand]
    public async Task Refresh()
    {
         await LoadStatsAsync();
    }

    public async Task LoadStatsAsync()
    {
        await LoadStatsInternalAsync(false);
    }

    public async Task LoadStatsInternalAsync(bool isSilent)
    {
        if (IsLoading) return;

        // Cancel previous load safely
        var oldCts = _loadCts;
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch (Exception ex) { Serilog.Log.Error(ex, "DashboardViewModel: Failed to cancel load CTS"); }
            try { oldCts.Dispose(); } catch (Exception ex) { Serilog.Log.Error(ex, "DashboardViewModel: Failed to dispose old load CTS"); }
        }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;
        if (!isSilent) IsLoading = true;

        var sw = Stopwatch.StartNew();
        bool retryWithOffline = false;
        try
        {
            await LoadDashboardDataAsync(token);
        }
        catch (OperationCanceledException)
        {
            // Normal behavior during navigation/refresh, ignore or log silently.
            Serilog.Log.Debug("Dashboard load operation was canceled.");
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            // INSTANT OFFLINE FAILOVER: Don't show error dialogs for network issues.
            // Flip to offline mode and retry loading from SQLite cache.
            Serilog.Log.Warning(ex, "Dashboard: SQL Server unreachable, switching to offline mode and retrying from SQLite cache.");

            await Application.Current.Dispatcher.InvokeAsync(() => _globalState.IsConnected = false);
            retryWithOffline = true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Error loading dashboard stats");
            await Application.Current.Dispatcher.InvokeAsync(() => _dialogService.ShowError("فشل تحميل بيانات اللوحة: " + ex.Message));
        }
        finally
        {
            sw.Stop();
            if (!isSilent) IsLoading = false;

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
                Serilog.Log.Information("Dashboard: Retrying data load from SQLite offline cache...");
                var retryCts = new CancellationTokenSource();
                _loadCts = retryCts;
                if (!isSilent) IsLoading = true;
                try
                {
                    await LoadDashboardDataAsync(retryCts.Token);
                    Serilog.Log.Information("Dashboard: Successfully loaded data from SQLite offline cache.");
                }
                finally
                {
                    if (!isSilent) IsLoading = false;
                    if (ReferenceEquals(_loadCts, retryCts))
                    {
                        _loadCts = null;
                        try { retryCts.Dispose(); } catch { }
                    }
                }
            }
            catch (Exception retryEx)
            {
                Serilog.Log.Error(retryEx, "Dashboard: Failed to load data from SQLite offline cache.");
            }
        }
    }

    /// <summary>
    /// Detects whether an exception is caused by a SQL Server network/connection failure.
    /// </summary>
    private static bool IsNetworkError(Exception ex)
    {
        // Check the full exception chain for SQL network errors
        var current = ex;
        while (current != null)
        {
            if (current is Microsoft.Data.SqlClient.SqlException sqlEx)
            {
                int[] networkCodes = { -1, -2, 2, 53, 121, 233, 10053, 10054, 10060, 11001 };
                if (networkCodes.Contains(sqlEx.Number)) return true;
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

    /// <summary>
    /// Core data loading logic separated out so it can be retried with a different DbContext (SQLite fallback).
    /// </summary>
    private async Task LoadDashboardDataAsync(CancellationToken token)
    {
        using var context = _contextFactory();
        // Use no-tracking strategy for the entire dashboard load for better performance and thread safety
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;

        // 1. Total Students (Active only, respecting branch)
        var query = context.Students.AsNoTracking().Where(s => !s.IsDeleted && !s.IsArchived);
        if (_globalState.CurrentBranchId.HasValue)
            query = query.Where(s => s.BranchId == _globalState.CurrentBranchId.Value);

        // Total Students logic remains the same
        var totalStudents = await query
            .Where(s => s.Enrollments.Any(e => !e.IsArchived && !e.Course.IsArchived))
            .CountAsync(token);
        
        TotalStudentsCount = totalStudents;

        // Penalty amounts removed as requested

        var activeCoursesQuery = context.Courses.Where(c => !c.IsArchived);
        if (_globalState.CurrentBranchId.HasValue)
        {
            var branchId = _globalState.CurrentBranchId.Value;
            // Only count courses that have students in this branch
            activeCoursesQuery = activeCoursesQuery.Where(c => c.Enrollments.Any(e => e.BranchId == branchId && !e.IsArchived));
        }
        var activeCourses = await activeCoursesQuery.CountAsync(token);
        var totalBranches = await context.Branches.CountAsync(token);

        var coursesQuery = context.Courses.Where(c => !c.IsArchived);
        if (_globalState.CurrentBranchId.HasValue)
        {
            var branchId = _globalState.CurrentBranchId.Value;
            coursesQuery = coursesQuery.Where(c => c.Enrollments.Any(e => e.BranchId == branchId && !e.IsArchived));
        }
        var courses = await coursesQuery.ToListAsync(token);
        
        token.ThrowIfCancellationRequested();

        var courseNameById = courses.ToDictionary(c => c.Id, c => c.Name);
        
        var enrollmentStatsQuery = context.Enrollments
            .Where(e => !e.IsArchived && !e.Course.IsArchived);
        
        if (_globalState.CurrentBranchId.HasValue)
            enrollmentStatsQuery = enrollmentStatsQuery.Where(e => e.BranchId == _globalState.CurrentBranchId.Value);

        var statsList = await enrollmentStatsQuery
            .GroupBy(e => e.CourseId)
            .Select(g => new { CourseId = g.Key, Count = g.Count() })
            .ToListAsync(token);
            
        var stats = statsList.ToDictionary(k => k.CourseId, v => v.Count);

        token.ThrowIfCancellationRequested();

        var grouped = courses.GroupBy(c => string.IsNullOrWhiteSpace(c.Category) ? "أخرى" : c.Category).ToList();
        var newCategories = new List<CourseCategoryGroup>();

        foreach (var g in grouped)
        {
            var catGroup = new CourseCategoryGroup { CategoryName = g.Key };
            foreach (var course in g)
            {
                int count = stats.ContainsKey(course.Id) ? stats[course.Id] : 0;
                catGroup.Items.Add(new CourseStatItem 
                { 
                    CourseName = course.Name,
                    Level = course.Level ?? "دورة",
                    Count = count,
                    CourseId = course.Id
                });
            }
            newCategories.Add(catGroup);
        }

        // 5. Monthly Revenue Stats (Last 6 Months)
        var sixMonthsAgo = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1).AddMonths(-5);
        var revenueQuery = context.Payments
            .Where(p => !p.IsVoided && p.PaymentDate >= sixMonthsAgo);
        
        if (_globalState.CurrentBranchId.HasValue)
            revenueQuery = revenueQuery.Where(p => p.BranchId == _globalState.CurrentBranchId.Value);

        var rawPayments = await revenueQuery
            .Select(p => new { p.PaymentDate, p.Amount })
            .ToListAsync(token);

        var monthlyPayments = rawPayments
            .GroupBy(p => new { p.PaymentDate.Year, p.PaymentDate.Month })
            .Select(g => new MonthlyStatsItem
            {
                Year = g.Key.Year,
                Month = g.Key.Month,
                Amount = g.Sum(p => p.Amount)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month)
            .ToList();
        
        token.ThrowIfCancellationRequested();
        
        // 6. Top Courses Stats
        var topCoursesData = stats.OrderByDescending(x => x.Value).Take(5)
            .Select(x => new TopCourseItem
            {
                CourseId = x.Key,
                Name = courseNameById.TryGetValue(x.Key, out var nm) ? nm : "Unknown",
                EnrollmentCount = x.Value
            }).ToList();

        // 7. Load Alerts (using separate context inside service)
        var alerts = await _alertService.GetActiveAlertsAsync();
        var summary = await _alertService.GetAlertSummaryAsync();

        await Application.Current.Dispatcher.InvokeAsync(() => 
        {
            TotalStudentsCount = totalStudents;
            ActiveCoursesCount = activeCourses;
            TotalBranchesCount = totalBranches;
            Categories = new ObservableCollection<CourseCategoryGroup>(newCategories);

            // Normalize BarHeights for the chart (Max height 150)
            decimal maxAmount = monthlyPayments.Any() ? monthlyPayments.Max(x => x.Amount) : 1;
            foreach (var item in monthlyPayments)
            {
                item.BarHeight = (double)(item.Amount / (maxAmount == 0 ? 1 : maxAmount) * 150m);
                if (item.BarHeight < 5 && item.Amount > 0) item.BarHeight = 5; 
            }

            MonthlyRevenue = new ObservableCollection<MonthlyStatsItem>(monthlyPayments);
            TopCourses = new ObservableCollection<TopCourseItem>(topCoursesData);
            ActiveAlerts = new ObservableCollection<CenterAlert>(alerts);
            AlertSummary = summary;
        });
    }

    [RelayCommand]
    public void NavigateToFinancialReport()
    {
         if (!CanViewFinancials)
         {
             _dialogService.ShowWarning("عذراً، لا تملك صلاحية عرض التقارير المالية التفصيلية.");
             return;
         }

         var vm = _serviceProvider.GetRequiredService<FinancialReportViewModel>();
         WeakReferenceMessenger.Default.Send(new NavigationMessage(vm));
    }

    [RelayCommand]
    public async Task ViewStudentProfile(object studentIdObj)
    {
        if (studentIdObj == null) return;
        
        int studentId = 0;
        if (studentIdObj is int id) studentId = id;
        else if (!int.TryParse(studentIdObj.ToString(), out studentId)) return;

        try
        {
            using var context = _contextFactory();
            var student = await context.Students.FindAsync(studentId);
            if (student != null)
            {
                var vmFactory = _serviceProvider.GetRequiredService<Func<Student, int, ObservableObject?, StudentProfileViewModel>>();
                var profileVm = vmFactory(student, 0, this); // 0 is the index of the Overview tab
                WeakReferenceMessenger.Default.Send(new NavigationMessage(profileVm));
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Failed to navigate to student profile from alert");
            _dialogService.ShowError("فشل فتح ملف المتدرب");
        }
    }
    [RelayCommand]
    public async Task NavigateToCourseStudents(int courseId)
    {
        var studentListVm = _serviceProvider.GetRequiredService<StudentListViewModel>();
        await studentListVm.FilterByCourseAsync(courseId);
        WeakReferenceMessenger.Default.Send(new NavigationMessage(studentListVm));
    }
}

public class CourseCategoryGroup
{
    public string CategoryName { get; set; } = "";
    public ObservableCollection<CourseStatItem> Items { get; set; } = new();
}

public class CourseStatItem
{
    public string CourseName { get; set; } = "";
    public string Level { get; set; } = ""; 
    public int Count { get; set; }
    public int CourseId { get; set; }
}

public class MonthlyStatsItem
{
    public int Year { get; set; }
    public int Month { get; set; }
    public decimal Amount { get; set; }
    public string MonthName => new DateTime(Year, Month, 1).ToString("MMM", new System.Globalization.CultureInfo("ar-EG"));
    
    // For XAML Bar Height (normalized 0-150)
    public double BarHeight { get; set; }
}

public class TopCourseItem
{
    public int CourseId { get; set; }
    public string Name { get; set; } = "";
    public int EnrollmentCount { get; set; }
}
