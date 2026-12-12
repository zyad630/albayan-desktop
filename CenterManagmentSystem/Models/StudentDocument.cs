using System;
using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class StudentDocument : IBranchScoped
{
    public int Id { get; set; }
    
    public int StudentId { get; set; }
    public virtual Student Student { get; set; } = null!;
    
    [Required]
    [MaxLength(100)]
    public string DocumentType { get; set; } = string.Empty; // "شهادة ميلاد", "بطاقة رقم قومي", "شهادة تخرج", "أخرى"
    
    [Required]
    [MaxLength(255)]
    public string FileName { get; set; } = string.Empty; // الاسم الأصلي للملف
    
    [Required]
    [MaxLength(500)]
    public string RelativePath { get; set; } = string.Empty; // المسار النسبي داخل مجلد التطبيق
    
    public DateTime UploadDate { get; set; } = DateTime.Now;
    
    [MaxLength(100)]
    public string UploadedBy { get; set; } = string.Empty; // اسم المستخدم الذي أضاف المستند
    
    public int BranchId { get; set; }
    public bool IsDeleted { get; set; }
}
