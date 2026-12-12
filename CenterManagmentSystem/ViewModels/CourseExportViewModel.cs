using CenterManagmentSystem.DTOs;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows;

namespace CenterManagmentSystem.ViewModels;

public partial class CourseExportViewModel : ObservableObject
{
    private readonly ICourseContext _courseContext;
    private readonly IReportService _reportService;
    private readonly IExportService _exportService;
    private readonly IDialogService _dialogService;

    [ObservableProperty]
    private string _courseName = string.Empty;

    [ObservableProperty]
    private ReportFilterType _selectedFilter = ReportFilterType.All;

    [ObservableProperty]
    private bool _includeOnlyActive = true;

    [ObservableProperty]
    private int _previewCount;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public CourseExportViewModel(
        ICourseContext courseContext,
        IReportService reportService,
        IExportService exportService,
        IDialogService dialogService)
    {
        _courseContext = courseContext;
        _reportService = reportService;
        _exportService = exportService;
        _dialogService = dialogService;

        if (_courseContext.CurrentCourse != null)
        {
            CourseName = _courseContext.CurrentCourse.Name;
            _ = LoadPreviewAsync();
        }
    }

    partial void OnSelectedFilterChanged(ReportFilterType value)
    {
        _ = LoadPreviewAsync();
    }

    [RelayCommand]
    public async Task LoadPreviewAsync()
    {
        if (_courseContext.CurrentCourse == null) return;

        IsLoading = true;
        StatusMessage = "جاري حساب العدد...";
        try
        {
            var filter = new ReportFilterOptions 
            { 
                Type = SelectedFilter, 
                IncludeOnlyActive = IncludeOnlyActive 
            };

            var data = await _reportService.GetCourseFinancialReportAsync(_courseContext.CurrentCourse.Id, filter);
            PreviewCount = data.Count;
            StatusMessage = $"سيتم تصدير {PreviewCount} متدرب";
        }
        catch (Exception)
        {
            StatusMessage = "خطأ في التحميل";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task ExportAsync(Window window)
    {
        if (_courseContext.CurrentCourse == null) return;

        IsLoading = true;
        try
        {
             var filter = new ReportFilterOptions 
            { 
                Type = SelectedFilter, 
                IncludeOnlyActive = IncludeOnlyActive 
            };

            var data = await _reportService.GetCourseFinancialReportAsync(_courseContext.CurrentCourse.Id, filter);

            if (data.Count == 0)
            {
                _dialogService.ShowWarning("لا توجد بيانات لتصديرها بناءً على الفلاتر المختارة.");
                return;
            }

            var result = await _exportService.ExportToExcelAsync(data, $"Report_{_courseContext.CurrentCourse.Name}", $"تقرير الموقف المالي - {_courseContext.CurrentCourse.Name}");

            if (result.Success)
            {
                _dialogService.ShowInfo(result.Message);
                Close(window);
            }
            else if (!result.Message.Contains("إلغاء")) // Don't show error if user cancelled
            {
                _dialogService.ShowError(result.Message);
            }
        }
        catch (Exception ex)
        {
             _dialogService.ShowError($"فشل التصدير: {ex.Message}");
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    public void Close(Window window)
    {
        window?.Close();
    }
}
