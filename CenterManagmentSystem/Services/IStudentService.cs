using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IStudentService
{
    Task<List<Student>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<List<Student>> SearchAsync(string query, ViewModels.StudentListViewModel.SearchFilterType filterType = ViewModels.StudentListViewModel.SearchFilterType.All, CancellationToken cancellationToken = default);
    Task<(List<Student> Students, int TotalCount)> GetByCoursePageAsync(int courseId, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
    Task<(List<Student> Students, int TotalCount)> SearchByCoursePageAsync(int courseId, string query, ViewModels.StudentListViewModel.SearchFilterType filterType, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
    Task AddAsync(Student student, bool enrollInCurrentCourse = true, CancellationToken cancellationToken = default);
    Task UpdateAsync(Student student, CancellationToken cancellationToken = default);
    Task DeleteAsync(int id, CancellationToken cancellationToken = default);
    Task<List<Student>> GetDeletedAsync(CancellationToken cancellationToken = default);
    Task RestoreAsync(int id, CancellationToken cancellationToken = default);
    Task PermanentDeleteAsync(int id, CancellationToken cancellationToken = default);
    Task<bool> HasFinancialRecordsAsync(int id, CancellationToken cancellationToken = default);
    Task<Student?> GetByIdWithDetailsAsync(int id, CancellationToken cancellationToken = default);
    Task<string> GetNextCodeAsync(CancellationToken cancellationToken = default);
    Task<List<Student>> GetByCourseAsync(int courseId, CancellationToken cancellationToken = default);
    Task<List<Student>> GetRecentStudentsAsync(int count, CancellationToken cancellationToken = default);
    Task<List<Student>> SearchGlobalAsync(string query, ViewModels.StudentListViewModel.SearchFilterType filterType = ViewModels.StudentListViewModel.SearchFilterType.All, CancellationToken cancellationToken = default, bool includeDetails = false);
    Task RepairNormalizationAsync(CancellationToken cancellationToken = default);
}
