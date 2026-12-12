using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace CenterManagmentSystem.ViewModels;

public partial class GradeItemViewModel : ObservableObject
{
    public int SubjectId { get; }
    public string SubjectName { get; }
    public decimal MaxGrade { get; }

    [ObservableProperty]
    private decimal _gradeValue;

    public GradeItemViewModel(int subjectId, string subjectName, decimal maxGrade, decimal gradeValue)
    {
        SubjectId = subjectId;
        SubjectName = subjectName;
        MaxGrade = maxGrade;
        GradeValue = gradeValue;
    }
}

public partial class GradeManagementViewModel : ObservableObject
{
    private readonly Enrollment _enrollment;
    private readonly IEnrollmentService _enrollmentService;
    private readonly IDialogService _dialogService;
    private readonly IGlobalState _globalState;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _newSubjectName = string.Empty;

    [ObservableProperty]
    private decimal _newSubjectMaxGrade = 100;

    public ObservableCollection<GradeItemViewModel> GradeItems { get; } = new();

    public string StudentName => _enrollment.Student.Name;
    public string CourseName => _enrollment.Course.Name;

    public Action? CloseAction { get; set; }

    public GradeManagementViewModel(
        Enrollment enrollment,
        IEnrollmentService enrollmentService,
        IDialogService dialogService,
        IGlobalState globalState)
    {
        _enrollment = enrollment;
        _enrollmentService = enrollmentService;
        _dialogService = dialogService;
        _globalState = globalState;

        _ = LoadDataAsync();
    }

    private async Task LoadDataAsync()
    {
        IsLoading = true;
        try
        {
            var subjects = await _enrollmentService.GetSubjectsByCourseAsync(_enrollment.CourseId);
            var grades = await _enrollmentService.GetEnrollmentGradesAsync(_enrollment.Id);

            GradeItems.Clear();
            foreach (var subject in subjects)
            {
                var grade = grades.FirstOrDefault(g => g.SubjectId == subject.Id);
                GradeItems.Add(new GradeItemViewModel(
                    subject.Id, 
                    subject.Name, 
                    subject.MaxGrade, 
                    grade?.GradeValue ?? 0));
            }
        }
        catch (Exception ex)
        {
             Serilog.Log.Error(ex, "Failed to load grades data");
            _dialogService.ShowError($"فشل تحميل البيانات: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task AddSubject()
    {
        if (string.IsNullOrWhiteSpace(NewSubjectName))
        {
            _dialogService.ShowWarning("يرجى إدخال اسم المادة.");
            return;
        }

        if (NewSubjectMaxGrade <= 0)
        {
            _dialogService.ShowWarning("الدرجة النهائية يجب أن تكون أكبر من صفر.");
            return;
        }

        if (GradeItems.Any(gi => gi.SubjectName.Trim().Equals(NewSubjectName.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            _dialogService.ShowWarning($"المادة ({NewSubjectName}) مضافة بالفعل لهذه الدورة.");
            return;
        }
        
        if (_enrollment.CourseId <= 0)
        {
             _dialogService.ShowError("خطأ: المعرف الخاص بالدورة غير صحيح.");
             return;
        }

        IsLoading = true;
        try
        {
            var subject = new Subject
            {
                CourseId = _enrollment.CourseId,
                Name = NewSubjectName,
                MaxGrade = NewSubjectMaxGrade
            };

            await _enrollmentService.AddSubjectAsync(subject);
            
            // CRITICAL FIX: Reload all data from DB to ensure we have the full list of subjects
            // and to Verify persistence. Merely adding to the UI list caused a desync 
            // if the DB state was different, leading to data loss on Save.
            await LoadDataAsync();
            
            NewSubjectName = string.Empty;
            _dialogService.ShowInfo("تمت إضافة المادة بنجاح.");
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل إضافة المادة: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task DeleteSubject(GradeItemViewModel item)
    {
        if (item == null) return;

        bool confirm = _dialogService.Confirm($"هل أنت متأكد من حذف مادة ({item.SubjectName})؟ سيؤدي ذلك لحذف درجات جميع الطلاب المسجلين في هذه المادة.");
        if (!confirm) return;

        IsLoading = true;
        try
        {
            await _enrollmentService.DeleteSubjectAsync(item.SubjectId);
            GradeItems.Remove(item);
            _dialogService.ShowInfo("تم حذف المادة بنجاح.");
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل حذف المادة: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task SaveGrades()
    {
        // Validation
        foreach (var item in GradeItems)
        {
            if (item.GradeValue < 0 || item.GradeValue > item.MaxGrade)
            {
                _dialogService.ShowWarning($"الدرجة المدخلة لمادة ({item.SubjectName}) غير صحيحة. يجب أن تكون بين 0 و {item.MaxGrade}");
                return;
            }
        }

        IsLoading = true;
        try
        {
            var grades = GradeItems.Select(item => new EnrollmentSubjectGrade
            {
                EnrollmentId = _enrollment.Id,
                SubjectId = item.SubjectId,
                GradeValue = item.GradeValue
            }).ToList();

            await _enrollmentService.UpdateSubjectGradesAsync(_enrollment.Id, grades);
            _dialogService.ShowInfo("تم حفظ الدرجات بنجاح.");
            CloseAction?.Invoke();
        }
        catch (Exception ex)
        {
            _dialogService.ShowError($"فشل حفظ الدرجات: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        CloseAction?.Invoke();
    }
}
