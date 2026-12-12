using System.ComponentModel.DataAnnotations;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CenterManagmentSystem.Models;

public partial class MessageTemplate : ObservableValidator
{
    public int Id { get; set; }

    [Required]
    [ObservableProperty]
    private string _name = string.Empty; // Meta Template Name (e.g. "payment_reminder")

    [ObservableProperty]
    private string _languageCode = "ar";

    [Required]
    [ObservableProperty]
    private string _alias = string.Empty; // User friendly name (e.g. "تذكير قسط")

    [ObservableProperty]
    private string _content = string.Empty; // For local preview

    [ObservableProperty]
    private string _category = "General"; // Overdue, Upcoming, General
}
