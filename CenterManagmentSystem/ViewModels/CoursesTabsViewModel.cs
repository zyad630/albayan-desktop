using System.Collections.ObjectModel;
using System.Windows;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Data;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CenterManagmentSystem.ViewModels;

public partial class CoursesTabsViewModel : ObservableObject
{
    private readonly ICourseService _courseService;
    private readonly IStudentService _studentService;
    private readonly IPaymentService _paymentService;
    private readonly IServiceProvider _serviceProvider;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;

    [ObservableProperty]
    private ObservableCollection<CourseTabItem> _courseTabs = new();

    [ObservableProperty]
    private CourseTabItem? _selectedTab;

    [ObservableProperty]
    private bool _isLoading;

    private readonly Func<Course, CourseDetailsViewModel> _courseDetailsFactory;

    public CoursesTabsViewModel(ICourseService courseService, 
        IStudentService studentService, IPaymentService paymentService,
        IServiceProvider serviceProvider, IDialogService dialogService, IGlobalState globalState,
        Func<Course, CourseDetailsViewModel> courseDetailsFactory)
    {
        _courseService = courseService;
        _studentService = studentService;
        _paymentService = paymentService;
        _serviceProvider = serviceProvider;
        _dialogService = dialogService;
        _globalState = globalState;
        _courseDetailsFactory = courseDetailsFactory;
        _ = LoadCoursesAsync();
        
        // Listen for course changes to refresh tabs
        WeakReferenceMessenger.Default.Register<CourseChangedMessage>(this, (r, m) =>
        {
            _ = LoadCoursesAsync();
        });
    }

    private async Task LoadCoursesAsync()
    {
        IsLoading = true;
        try
        {
            var courses = await _courseService.GetAllAsync();
            var currentSelectedId = SelectedTab?.Course?.Id;

            // Update existing collection instead of clearing
            var existingIds = CourseTabs.Select(t => t.Course.Id).ToList();
            var newIds = courses.Select(c => c.Id).ToList();

            // 1. Remove old
            var toRemove = CourseTabs.Where(t => !newIds.Contains(t.Course.Id)).ToList();
            foreach (var t in toRemove) 
            {
                t.ViewModel?.Dispose();
                CourseTabs.Remove(t);
            }

            // 2. Add or Update
            foreach (var course in courses)
            {
                var existing = CourseTabs.FirstOrDefault(t => t.Course.Id == course.Id);
                if (existing != null)
                {
                    existing.Course = course;
                    // FIX: Ensure the ViewModel also gets the fresh course object (prevents Concurrency conflicts)
                    if (existing.ViewModel != null)
                    {
                        existing.ViewModel.Course = course;
                        // Trigger a light refresh if already selected
                        if (existing.IsSelected) _ = existing.ViewModel.RefreshStatsAsync();
                    }
                }
                else
                {
                    CourseTabs.Add(new CourseTabItem { Course = course });
                }
            }

            // Restore selection
            if (currentSelectedId.HasValue)
            {
                var tabToSelect = CourseTabs.FirstOrDefault(t => t.Course.Id == currentSelectedId.Value);
                if (tabToSelect != null) SelectedTab = tabToSelect;
            }
            
            if (SelectedTab == null && CourseTabs.Count > 0)
            {
                SelectedTab = CourseTabs[0];
            }
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"خطأ في تحميل الدورات: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void RefreshTabs()
    {
        _ = LoadCoursesAsync();
    }

    [RelayCommand]
    public void CloseTab(CourseTabItem tab)
    {
        if (tab == null) return;
        
        // Don't allow closing if it's the last tab
        if (CourseTabs.Count <= 1) return;

        var index = CourseTabs.IndexOf(tab);
        tab.ViewModel?.Dispose(); // Prevent memory leak
        CourseTabs.Remove(tab);

        // Select another tab
        if (SelectedTab == tab)
        {
            if (index > 0)
                SelectedTab = CourseTabs[index - 1];
            else if (CourseTabs.Count > 0)
                SelectedTab = CourseTabs[0];
        }
    }

    [RelayCommand]
    public void AddNewCourseTab()
    {
        // Navigate to course list to add new course
        WeakReferenceMessenger.Default.Send(new NavigationMessage(_serviceProvider.GetRequiredService<CourseListViewModel>()));
    }

    partial void OnSelectedTabChanged(CourseTabItem? value)
    {
        // 1. Unselect all tabs
        foreach (var tab in CourseTabs)
        {
            tab.IsSelected = false;
        }

        // 2. Select the new tab and prepare its view
        if (value != null)
        {
            value.IsSelected = true;
            if (value.ViewModel == null)
            {
                value.ViewModel = _courseDetailsFactory(value.Course);
            }
            _ = value.ViewModel.Refresh();
        }
    }
}

public partial class CourseTabItem : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    private Course _course = null!;
    
    [ObservableProperty]
    private CourseDetailsViewModel? _viewModel;

    [ObservableProperty]
    private bool _isSelected;
    
    public string TabTitle => Course?.Name ?? "";
}

