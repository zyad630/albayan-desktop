using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Services;

public interface IEnrollmentService
{
    Task AddEnrollmentAsync(Enrollment enrollment);
    Task UpdateLatePenaltiesAsync();
    Task<(bool Success, string Message)> RescheduleInstallmentsAsync(int enrollmentId, int newTotalCount, string reason, decimal? newTotalAgreedPrice = null);
    Task<(bool Success, string Message)> RescheduleInstallmentsManualAsync(int enrollmentId, List<(decimal Amount, DateTime DueDate)> manualInstallments, string reason, decimal? newTotalAgreedPrice = null);
    Task<List<Enrollment>> GetStudentEnrollmentsAsync(int studentId);
    Task UpdateGradeAsync(int enrollmentId, string grade);
    Task DeleteEnrollmentAsync(int enrollmentId);
    Task ArchiveEnrollmentAsync(int enrollmentId, string reason);
    Task<List<Enrollment>> GetArchivedByCourseAsync(int courseId);
    Task RestoreEnrollmentAsync(int enrollmentId);
    
    // Multi-Subject Grades
    Task<List<Subject>> GetSubjectsByCourseAsync(int courseId);
    Task AddSubjectAsync(Subject subject);
    Task DeleteSubjectAsync(int subjectId);
    Task UpdateSubjectGradesAsync(int enrollmentId, List<EnrollmentSubjectGrade> grades);
    Task<List<EnrollmentSubjectGrade>> GetEnrollmentGradesAsync(int enrollmentId);
    Task DeleteEnrollmentPermanentlyAsync(int enrollmentId);
}
