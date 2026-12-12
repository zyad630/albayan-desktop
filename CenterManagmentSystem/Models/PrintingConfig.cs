namespace CenterManagmentSystem.Models;

public class PrintingConfig
{
    public int Id { get; set; }
    public int BranchId { get; set; }
    
    public string HeaderText { get; set; } = "AL-BAYAN CENTER";
    public string FooterText { get; set; } = "Thank you for your business!";
    public string PrimaryColor { get; set; } = "#2C3E50"; // Dark Blue
    
    public bool ShowNationalId { get; set; } = true;
    public bool ShowPhone { get; set; } = true;
    public string LogoPath { get; set; } = string.Empty;
    public string Template { get; set; } = "Standard"; // Standard, Modern, Minimal
}
