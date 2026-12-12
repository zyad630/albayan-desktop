using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class Subject
{
    public int Id { get; set; }
    
    public int CourseId { get; set; }
    public virtual Course Course { get; set; } = null!;

    [Required]
    public string Name { get; set; } = string.Empty;
    
    public decimal MaxGrade { get; set; }

    public virtual ICollection<EnrollmentSubjectGrade> Grades { get; set; } = new List<EnrollmentSubjectGrade>();
}
