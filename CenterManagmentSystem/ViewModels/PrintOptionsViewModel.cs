using CenterManagmentSystem.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows;

namespace CenterManagmentSystem.ViewModels;

public partial class PrintOptionsViewModel : ObservableObject
{
    private readonly Window _window;

    [ObservableProperty]
    private string _selectedTemplate;

    [ObservableProperty]
    private string _selectedColor;

    public List<string> PredefinedColors { get; } = new()
    {
        "#2C3E50", // Dark Blue
        "#C0392B", // Red
        "#27AE60", // Green
        "#D35400", // Orange
        "#8E44AD", // Purple
        "#000000"  // Black
    };

    public Dictionary<string, string> Templates { get; } = new()
    {
        { "Standard", "النموذج القياسي" },
        { "Modern", "النموذج الحديث" },
        { "Minimal", "النموذج البسيط" }
    };

    public bool IsConfirmed { get; private set; } = false;

    public PrintOptionsViewModel(Window window, string defaultTemplate = "Standard", string defaultColor = "#2C3E50")
    {
        _window = window;
        SelectedTemplate = defaultTemplate;
        SelectedColor = defaultColor;
    }

    [RelayCommand]
    public void Confirm()
    {
        IsConfirmed = true;
        _window.DialogResult = true;
        _window.Close();
    }

    [RelayCommand]
    public void Cancel()
    {
        IsConfirmed = false;
        _window.DialogResult = false;
        _window.Close();
    }
}
