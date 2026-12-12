using CenterManagmentSystem.DTOs;

namespace CenterManagmentSystem.Services;

public enum ReportFilterType
{
    All,
    Paid,
    Late,
    Upcoming
}

public class ReportFilterOptions
{
    public ReportFilterType Type { get; set; } = ReportFilterType.All;
    public bool IncludeOnlyActive { get; set; } = true;
}

public interface IReportService
{
    Task<List<CourseStudentFinancialReportDto>> GetCourseFinancialReportAsync(int courseId, ReportFilterOptions filter);
}
