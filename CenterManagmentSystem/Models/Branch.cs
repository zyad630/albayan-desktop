using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class Branch
{
    public int Id { get; set; }
    
    [Required]
    public string Name { get; set; } = string.Empty;
    
    public string Code { get; set; } = string.Empty;
    public DateTime CreatedDate { get; set; } = DateTime.Now;

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    // Navigation
    public virtual ICollection<User> Users { get; set; } = new List<User>();
}
