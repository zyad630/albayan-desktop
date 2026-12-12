using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface ICourseService
{
    Task<List<Course>> GetAllAsync(bool includeArchived = false);
    Task<List<Course>> GetByTypeAsync(CourseType? type = null, string? searchQuery = null, bool includeArchived = false, CancellationToken cancellationToken = default);
    Task ToggleArchiveAsync(int id);
    Task AddAsync(Course course);
    Task UpdateAsync(Course course);
    Task DeleteAsync(int id);
    Task<Course?> GetByIdAsync(int id);
}
