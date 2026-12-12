using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CenterManagmentSystem.Models;

public enum UserRole
{
    Staff,
    Manager,
    Admin
}

public class User : IBranchScoped, IConcurrencyAware
{
    public int Id { get; set; }
    
    [Required]
    public string Username { get; set; } = string.Empty;
    
    [Required]
    public string PasswordHash { get; set; } = string.Empty;
    
    public UserRole Role { get; set; } = UserRole.Staff;

    public int BranchId { get; set; }
    public virtual Branch Branch { get; set; } = null!;

    // Permissions
    public bool CanManageStudents { get; set; } = true;
    public bool CanManageCourses { get; set; } = false;
    public bool CanManageEnrollments { get; set; } = true;
    public bool CanManagePayments { get; set; } = true;
    public bool CanViewReports { get; set; } = false;
    public bool CanViewFinancialReports { get; set; } = false;
    public bool CanManageSettings { get; set; } = false;
    public bool CanManageUsers { get; set; } = false;
    public bool CanViewActivityLog { get; set; } = false;
    public bool CanManageCash { get; set; } = true;
    public bool CanManageMessageTemplates { get; set; } = false;

    public bool IsDeleted { get; set; } = false;
    
    // Security
    public int FailedLoginAttempts { get; set; } = 0;
    public DateTime? LockoutEnd { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
