using System.Collections.ObjectModel;
using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CenterManagmentSystem.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using System.Threading;
using System.Windows;

namespace CenterManagmentSystem.ViewModels;

public partial class CourseListViewModel : ObservableObject, IDisposable
{
    private readonly ICourseService _courseService;
    private readonly IDialogService? _dialogService;
    private readonly IGlobalState _globalState;

    [ObservableProperty]
    private ObservableCollection<Course> _courses = new();

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private Course? _selectedCourse;

    [ObservableProperty]
    private CourseType? _filterType;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCourseCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCourseCommand))]
    private bool _isLoading;

    private CancellationTokenSource? _searchCts;

    private readonly Func<Course, CourseDetailsViewModel> _courseDetailsFactory;
    private readonly Func<Course?, AddEditCourseViewModel> _addEditCourseFactory;

    public bool IsConnected => _globalState.IsConnected;
    public bool CanManageCourses => _globalState.CurrentUser?.CanManageCourses == true;
    private readonly System.ComponentModel.PropertyChangedEventHandler? _globalStateChangedHandler;

    public CourseListViewModel(
        ICourseService courseService, 
        IDialogService? dialogService, 
        IGlobalState globalState, 
        Func<Course, CourseDetailsViewModel> courseDetailsFactory,
        Func<Course?, AddEditCourseViewModel> addEditCourseFactory)
    {
        _courseService = courseService;
        _dialogService = dialogService;
        _globalState = globalState;
        _courseDetailsFactory = courseDetailsFactory;
        _addEditCourseFactory = addEditCourseFactory;

        _globalStateChangedHandler = (s, e) =>
        {
            if (e.PropertyName == nameof(IGlobalState.IsConnected) || e.PropertyName == nameof(IGlobalState.CurrentUser))
            {
                AddCourseCommand.NotifyCanExecuteChanged();
                DeleteCourseCommand.NotifyCanExecuteChanged();
            }
        };

        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc)
        {
            npc.PropertyChanged += _globalStateChangedHandler;
        }

        WeakReferenceMessenger.Default.Register<CourseChangedMessage>(this, (r, m) =>
        {
            _ = Application.Current.Dispatcher.InvokeAsync(FilterCourses);
        });

        _ = LoadDataAsync();
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        if (_globalState is System.ComponentModel.INotifyPropertyChanged npc && _globalStateChangedHandler != null)
        {
            npc.PropertyChanged -= _globalStateChangedHandler;
        }

        try
        {
            if (_searchCts != null)
            {
                _searchCts.Cancel();
                _searchCts.Dispose();
                _searchCts = null;
            }
        }
        catch { }
    }

    private bool CanAddCourse()
    {
        return !IsLoading && CanManageCourses;
    }

    private bool CanDeleteCourse(Course? course)
    {
        return !IsLoading && CanManageCourses && course != null && _dialogService != null;
    }

    private async Task LoadDataAsync()
    {
        await FilterCourses();
    }

    partial void OnFilterTypeChanged(CourseType? value)
    {
        _ = FilterCourses();
    }

    partial void OnSearchQueryChanged(string value)
    {
        _ = FilterCourses();
    }

    [RelayCommand]
    public async Task FilterCourses()
    {
        // Cancel previous search safely
        var oldCts = _searchCts;
        if (oldCts != null)
        {
            try { oldCts.Cancel(); } catch { }
            try { oldCts.Dispose(); } catch { }
        }

        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;

        IsLoading = true;
        try
        {
            // Debounce only if searching
            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                await Task.Delay(300, token); // Debounce
            }

            // Pass SearchQuery and Token to Service (DB Optimization)
            var list = await _courseService.GetByTypeAsync(FilterType, SearchQuery, false, token);
            
            if (token.IsCancellationRequested) return;

            Courses = new ObservableCollection<Course>(list);
        }
        catch (OperationCanceledException)
        {
            // Request cancelled, ignore
        }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "Error filtering courses");
             Courses = new ObservableCollection<Course>();
        }
        finally
        {
            // Ensure we don't hide loading indicator if a newer request is pending
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    public void StartEdit(Course course)
    {
        if (course == null || _dialogService == null) return;
        
        var vm = _addEditCourseFactory(course);
        _dialogService.ShowDialog(vm);
        
        _ = FilterCourses();
    }

    [RelayCommand(CanExecute = nameof(CanAddCourse))]
    public void AddCourse()
    {
        if (_dialogService == null) return;

        var vm = _addEditCourseFactory(null);
        _dialogService.ShowDialog(vm);
        
        _ = FilterCourses();
    }

    [RelayCommand]
    public void ViewCourseDetails(Course course)
    {
        if (course == null) return;
        var detailsVm = _courseDetailsFactory(course);
        WeakReferenceMessenger.Default.Send(new NavigationMessage(detailsVm));
    }

    [RelayCommand(CanExecute = nameof(CanDeleteCourse))]
    public async Task DeleteCourse(Course course)
    {
        if (course == null || IsLoading || _dialogService == null) return;
        
        // Confirmation before delete
        var confirm = _dialogService.Confirm(
            $"هل أنت متأكد من حذف {course.Name}؟\n\nهذه العملية لا يمكن التراجع عنها.",
            "تأكيد الحذف");

        if (!confirm) return;

        IsLoading = true;
        try
        {
            await _courseService.DeleteAsync(course.Id);
            Courses.Remove(course);
            
            // Notify that courses changed
            WeakReferenceMessenger.Default.Send(new CourseChangedMessage());
            
            _dialogService.ShowInfo("تم الحذف بنجاح.");
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل الحذف: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }
}
