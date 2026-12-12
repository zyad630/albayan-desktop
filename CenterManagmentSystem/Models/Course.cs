using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class Course
{
    public int Id { get; set; }
    
    [Required]
    public string Name { get; set; } = string.Empty;
    
    public decimal DefaultPrice { get; set; }
    public string? Description { get; set; }
    public CourseType Type { get; set; } = CourseType.Course;
    public string Category { get; set; } = "General"; // e.g., Health, Computer
    public string Level { get; set; } = "General";    // e.g., Preparatory, Final
    public int BranchId { get; set; }
    public bool IsArchived { get; set; }

    // Navigation
    public virtual ICollection<Enrollment> Enrollments { get; set; } = new List<Enrollment>();
    public virtual ICollection<Subject> Subjects { get; set; } = new List<Subject>();

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
