using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.Models;

public class AppVersion
{
    public int Id { get; set; }
    
    [Required]
    public string Version { get; set; } = "1.0.0";
    
    public DateTime AppliedDate { get; set; } = DateTime.Now;
    
    public string? Description { get; set; }
    
    // New fields for Remote Update Control
    public bool IsMandatory { get; set; } = false;
    public string? UpdateUrl { get; set; } 
    public string? ReleaseNotes { get; set; }
}
