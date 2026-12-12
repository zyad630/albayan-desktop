using System.Windows;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Models;
using Microsoft.Extensions.DependencyInjection;

namespace CenterManagmentSystem.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IGlobalState _globalState;
    private readonly ICourseContext _courseContext;
    private readonly ICourseService _courseService;



    [ObservableProperty]
    private object _currentView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private string _title = "نظام إدارة مركز تعليمي";

    public string WindowTitle => $"{Title} - v{AppVersion}";

    public bool IsManager => _globalState.IsManager;
    public bool IsAdmin => _globalState.IsAdmin;
    
    // Detailed Permissions for UI Binding
    public bool CanManageStudents => _globalState.CurrentUser?.CanManageStudents ?? false;
    public bool CanManageCourses => _globalState.CurrentUser?.CanManageCourses ?? false;
    public bool CanManageEnrollments => _globalState.CurrentUser?.CanManageEnrollments ?? false;
    public bool CanManagePayments => _globalState.CurrentUser?.CanManagePayments ?? false;
    public bool CanViewReports => _globalState.CurrentUser?.CanViewReports ?? false;
    public bool CanManageSettings => _globalState.CurrentUser?.CanManageSettings ?? false;
    public bool CanViewDailyCash => _globalState.CurrentUser?.CanViewReports == true || _globalState.CurrentUser?.CanManageCash == true || IsManager || IsAdmin; 
    public bool CanViewActivityLog => _globalState.CurrentUser?.CanViewActivityLog == true || IsManager || IsAdmin;
    public bool CanManageUsers => _globalState.CurrentUser?.CanManageUsers ?? false;
    public bool CanManageMessageTemplates => _globalState.CanManageMessageTemplates;
    public bool CanViewAuditPage => _globalState.CurrentUser?.Username is string u && 
        (u.Equals("zyad", StringComparison.OrdinalIgnoreCase) || u.Equals("ahmed", StringComparison.OrdinalIgnoreCase));

    public User? CurrentUser => _globalState.CurrentUser;
    public string CurrentBranchName => _globalState.CurrentBranch?.Name ?? "بدون فرع";

    public bool IsConnected => _globalState.IsConnected;
    public bool IsSyncing => _globalState.IsSyncing;
    public int PendingSyncCount => _globalState.PendingSyncCount;
    public int FailedSyncCount => _globalState.FailedSyncCount;
    public bool HasFailedSyncItems => _globalState.FailedSyncCount > 0 && !_globalState.IsSyncing;
    public bool IsSyncingAndNoFailures => !_globalState.IsSyncing && _globalState.FailedSyncCount == 0;
    public string AppVersion => App.AppVersion;

    [ObservableProperty]
    private ObservableCollection<Models.Course> _globalCourses = new();

    [ObservableProperty]
    private Models.Course? _selectedGlobalCourse;

    [ObservableProperty]
    private bool _isLoadingCourses;

    public MainViewModel(IServiceProvider serviceProvider, IGlobalState globalState, ICourseContext courseContext, ICourseService courseService)
    {
        _serviceProvider = serviceProvider;
        _globalState = globalState;
        _courseContext = courseContext;
        _courseService = courseService;
        
        // Subscribe to GlobalState changes
        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += (s, e) =>
            {
                // Relay property changes that affect UI
                if (e.PropertyName == nameof(IGlobalState.IsConnected)) OnPropertyChanged(nameof(IsConnected));
                if (e.PropertyName == nameof(IGlobalState.IsSyncing))
                {
                    OnPropertyChanged(nameof(IsSyncing));
                    OnPropertyChanged(nameof(HasFailedSyncItems));
                    OnPropertyChanged(nameof(IsSyncingAndNoFailures));
                }
                if (e.PropertyName == nameof(IGlobalState.PendingSyncCount)) OnPropertyChanged(nameof(PendingSyncCount));
                if (e.PropertyName == nameof(IGlobalState.FailedSyncCount))
                {
                    OnPropertyChanged(nameof(FailedSyncCount));
                    OnPropertyChanged(nameof(HasFailedSyncItems));
                    OnPropertyChanged(nameof(IsSyncingAndNoFailures));
                }
                if (e.PropertyName == nameof(IGlobalState.CurrentBranch)) OnPropertyChanged(nameof(CurrentBranchName));
                if (e.PropertyName == nameof(IGlobalState.CurrentUser))
                {
                     OnPropertyChanged(nameof(CanManageStudents));
                     OnPropertyChanged(nameof(CanManageCourses));
                     OnPropertyChanged(nameof(CanManageEnrollments));
                     OnPropertyChanged(nameof(CanManagePayments));
                     OnPropertyChanged(nameof(CanViewReports));
                     OnPropertyChanged(nameof(CanManageSettings));
                     OnPropertyChanged(nameof(CanViewDailyCash));
                     OnPropertyChanged(nameof(CanViewActivityLog));
                     OnPropertyChanged(nameof(CanManageMessageTemplates));
                     OnPropertyChanged(nameof(IsManager));
                     OnPropertyChanged(nameof(IsAdmin));
                     OnPropertyChanged(nameof(CanViewAuditPage));
                }
            };
        }

        // Default View
        CurrentView = _serviceProvider.GetRequiredService<DashboardViewModel>();
        Title = "لوحة المعلومات الرئيسية";
        ActivePage = "Dashboard";

        // Subscribe to navigation requests
        WeakReferenceMessenger.Default.Register<Generic.NavigationMessage>(this, (r, m) =>
        {
            SetView(m.ViewModel, activePage: m.ActivePage);
        });

        // Refresh courses when any course is added/archived/updated
        WeakReferenceMessenger.Default.Register<Generic.CourseChangedMessage>(this, (r, m) =>
        {
            _ = LoadGlobalCoursesAsync();
        });
        
        // Load Global Courses for Header Tabs
        _ = LoadGlobalCoursesAsync();

        // Start WhatsApp Auto-Monitor
        var waService = _serviceProvider.GetService<IWhatsAppService>();
        waService?.StartAutoMonitor();
    }
    
    private async Task LoadGlobalCoursesAsync()
    {
        IsLoadingCourses = true;
        try
        {
            var courses = await _courseService.GetAllAsync();
            
            await Application.Current.Dispatcher.InvokeAsync(() => 
            {
                GlobalCourses = new ObservableCollection<Models.Course>(courses);
                
                // Restore selection if context has one, else select first
                if (_courseContext.CurrentCourse != null)
                {
                    SelectedGlobalCourse = GlobalCourses.FirstOrDefault(c => c.Id == _courseContext.CurrentCourse.Id);
                }
                
                if (SelectedGlobalCourse == null && GlobalCourses.Any())
                {
                    SelectedGlobalCourse = GlobalCourses.FirstOrDefault();
                }
            });
        }
        catch (Exception ex)
        { 
            Serilog.Log.Error(ex, "Error loading global courses in/MainViewModel");
        }
        finally { IsLoadingCourses = false; }
    }

    partial void OnSelectedGlobalCourseChanged(Models.Course? value)
    {
        if (value != null)
        {
            _courseContext.SetCurrentCourse(value);
            // Optional: Trigger reload on current view if it supports it?
            // Most views (StudentList) subscribe to CourseContext.CourseChanged, so they will auto-reload.
        }
    }



    [ObservableProperty]
    private string _activePage = "Dashboard"; // Default

    private void SetView(object viewModel, string? title = null, string? activePage = null)
    {
        // CRITICAL: Dispose of the previous view to prevent memory leaks
        if (CurrentView is IDisposable oldDisposable)
        {
            try { oldDisposable.Dispose(); }
            catch (Exception ex) { Serilog.Log.Error(ex, "Error disposing ViewModel during navigation"); }
        }

        CurrentView = viewModel;
        if (title != null) Title = title;
        if (activePage != null) ActivePage = activePage;
    }

    [RelayCommand]
    public void NavigateToStudents()
    {
        if (!CanManageStudents) return;
        SetView(_serviceProvider.GetRequiredService<StudentListViewModel>(), "إدارة المتدربين والدورات", "Students");
    }

    [RelayCommand]
    public void NavigateToDashboard()
    {
        SetView(_serviceProvider.GetRequiredService<DashboardViewModel>(), "لوحة المعلومات الرئيسية", "Dashboard");
    }

    [RelayCommand]
    public void NavigateToEnrollment()
    {
        if (!CanManageEnrollments) return;
        SetView(_serviceProvider.GetRequiredService<EnrollmentViewModel>(), "تسجيل جديد", "Enrollment");
    }

    [RelayCommand]
    public void NavigateToCourses()
    {
        if (!CanManageCourses) return;
        SetView(_serviceProvider.GetRequiredService<CoursesTabsViewModel>(), "الدورات التدريبية", "Courses");
    }

    [RelayCommand]
    public void NavigateToPayments()
    {
        if (!CanManagePayments) return;
        SetView(_serviceProvider.GetRequiredService<InstallmentPaymentViewModel>(), "دفع الأقساط والتحصيل", "Payments");
    }

    [RelayCommand]
    public void NavigateToReports()
    {
        if (!CanViewReports) return;
        SetView(_serviceProvider.GetRequiredService<ReportViewModel>(), "تقارير الأقساط", "Reports");
    }

    [RelayCommand]
    public void NavigateToArchive()
    {
        if (!IsAdmin) return; 
        SetView(_serviceProvider.GetRequiredService<ArchiveViewModel>(), "أرشيف الدورات المحذوفة", "Archive");
    }

    [RelayCommand]
    public void NavigateToDeletedStudents()
    {
        if (!IsAdmin) return;
        SetView(_serviceProvider.GetRequiredService<DeletedStudentsViewModel>(), "سلة المحذوفات (الطلاب)", "DeletedStudents");
    }

    [RelayCommand]
    public void NavigateToSettings()
    {
        if (!CanManageSettings) return;
        SetView(_serviceProvider.GetRequiredService<SettingsViewModel>(), "إعدادات النظام", "Settings");
    }

    [RelayCommand]
    public void NavigateToDailyCash()
    {
        if (!CanViewDailyCash) return;
        SetView(_serviceProvider.GetRequiredService<DailyCashViewModel>(), "الخزنة اليومية", "DailyCash");
    }

    [RelayCommand]
    public void NavigateToActivityLog()
    {
        if (!CanViewActivityLog) return;
        SetView(_serviceProvider.GetRequiredService<ActivityLogViewModel>(), "سجل النشاطات", "ActivityLog");
    }

    [RelayCommand]
    public void NavigateToMessageTemplates()
    {
        if (!CanManageMessageTemplates) return;
        SetView(_serviceProvider.GetRequiredService<MessageTemplateManagementViewModel>(), "قوالب الرسائل", "MessageTemplates");
    }

    [RelayCommand]
    public void NavigateToAudit()
    {
        if (!CanViewAuditPage) return;
        SetView(_serviceProvider.GetRequiredService<BranchAuditViewModel>(), "جرد حسابات الفروع العام", "Audit");
    }

    [RelayCommand]
    public void Logout()
    {
        WeakReferenceMessenger.Default.Send(new LogoutMessage());
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        var app = (App)Application.Current;
        var existingTheme = app.Resources.MergedDictionaries.FirstOrDefault(d => d.Source != null && d.Source.OriginalString.Contains("Theme"));
        
        if (existingTheme != null) app.Resources.MergedDictionaries.Remove(existingTheme);

        var newTheme = new ResourceDictionary();
        if (existingTheme?.Source.OriginalString.Contains("LightTheme") == true)
        {
            newTheme.Source = new Uri("Resources/DarkTheme.xaml", UriKind.Relative);
        }
        else
        {
            newTheme.Source = new Uri("Resources/LightTheme.xaml", UriKind.Relative);
        }
        app.Resources.MergedDictionaries.Add(newTheme);
    }
}
