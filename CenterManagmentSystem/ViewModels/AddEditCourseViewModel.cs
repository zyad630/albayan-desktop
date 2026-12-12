using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace CenterManagmentSystem.ViewModels;

public partial class AddEditCourseViewModel : ObservableValidator
{
    private readonly ICourseService _courseService;
    private readonly IDialogService _dialogService;
    private readonly Course? _originalCourse;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private decimal _defaultPrice;

    [ObservableProperty]
    private CourseType _type = CourseType.Course;

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private string _category = "أخرى";

    [ObservableProperty]
    private string _level = "دورة";

    public bool IsEditing => _originalCourse != null;

    public AddEditCourseViewModel(ICourseService courseService, IDialogService dialogService, Course? course = null)
    {
        _courseService = courseService;
        _dialogService = dialogService;
        _originalCourse = course;

        if (course != null)
        {
            Title = "تعديل بيانات الدورة";
            Name = course.Name;
            DefaultPrice = course.DefaultPrice;
            Type = course.Type;
            Description = course.Description;
            Category = course.Category;
            Level = course.Level;
        }
        else
        {
            Title = "إضافة دورة/تدريب جديد";
        }
    }

    [RelayCommand]
    public async Task Save()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            _dialogService.ShowError("يرجى إدخال اسم الدورة.");
            return;
        }

        try
        {
            if (IsEditing && _originalCourse != null)
            {
                _originalCourse.Name = Name;
                _originalCourse.DefaultPrice = DefaultPrice;
                _originalCourse.Description = Description;
                _originalCourse.Type = Type;
                _originalCourse.Category = Category;
                _originalCourse.Level = Level;

                await _courseService.UpdateAsync(_originalCourse);
            }
            else
            {
                var newCourse = new Course
                {
                    Name = Name,
                    DefaultPrice = DefaultPrice,
                    Description = Description,
                    Type = Type,
                    Category = Category,
                    Level = Level
                };

                await _courseService.AddAsync(newCourse);
            }

            CloseAction?.Invoke(true);
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"حدث خطأ أثناء الحفظ: {ex.Message}");
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        CloseAction?.Invoke(false);
    }

    public Action<bool>? CloseAction { get; set; }
}
