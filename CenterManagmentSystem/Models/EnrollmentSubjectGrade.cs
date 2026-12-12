namespace CenterManagmentSystem.Models;

public class EnrollmentSubjectGrade
{
    public int Id { get; set; }
    
    public int EnrollmentId { get; set; }
    public virtual Enrollment Enrollment { get; set; } = null!;

    public int SubjectId { get; set; }
    public virtual Subject Subject { get; set; } = null!;

    public decimal GradeValue { get; set; }
}
