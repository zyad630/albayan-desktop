using System.Collections.ObjectModel;
using System.Windows;
using CenterManagmentSystem.VendorTool.Gui.Data;
using CenterManagmentSystem.VendorTool.Gui.Data.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CenterManagmentSystem.VendorTool.Gui.ViewModels;

public partial class MainViewModel : ObservableObject
{
    // Default Connection String (Dev/Express)
    private string _connectionString = "Server=.\\SQLEXPRESS;Database=CenterDB;Trusted_Connection=True;TrustServerCertificate=True;";

    [ObservableProperty]
    private string _connectionStatus = "Ready";

    [ObservableProperty]
    private string _notes = string.Empty;

    [ObservableProperty]
    private string _generatedCode = string.Empty;

    [ObservableProperty]
    private ObservableCollection<LicensedDevice> _devices = new();

    [ObservableProperty]
    private LicensedDevice? _selectedDevice;

    public MainViewModel()
    {
        // Try to read env var
        var env = Environment.GetEnvironmentVariable("CMS_CONNECTION");
        if (!string.IsNullOrWhiteSpace(env))
        {
            _connectionString = env;
        }
    }

    [RelayCommand]
    public async Task RefreshDevices()
    {
        try 
        {
            using var db = new VendorDbContext(_connectionString);
            var list = await VendorOperations.ListDevicesAsync(db);
            Devices = new ObservableCollection<LicensedDevice>(list);
            ConnectionStatus = $"Loaded {list.Count} devices.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Error loading devices: {ex.Message}");
            ConnectionStatus = "Error loading devices.";
        }
    }

    [RelayCommand]
    public async Task IssueCode()
    {
        try
        {
            ConnectionStatus = "Generating code...";
            using var db = new VendorDbContext(_connectionString);
            GeneratedCode = await VendorOperations.IssueCodeAsync(db, string.IsNullOrWhiteSpace(Notes) ? null : Notes);
            ConnectionStatus = "Code Generated.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Error issuing code: {ex.Message}");
            ConnectionStatus = "Error issuing code.";
        }
    }

    [RelayCommand]
    public async Task RevokeSelected()
    {
        if (SelectedDevice == null) return;

        if (MessageBox.Show($"Revoke {SelectedDevice.MachineName} ({SelectedDevice.DeviceId})?", "Confirm Revoke", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;

        try
        {
            using var db = new VendorDbContext(_connectionString);
            var result = await VendorOperations.RevokeDeviceAsync(db, SelectedDevice.DeviceId);
            if (result)
            {
                MessageBox.Show("Device Revoked.");
                await RefreshDevices();
            }
            else
            {
                MessageBox.Show("Device not found.");
            }
        }
        catch (Exception ex)
        {
             MessageBox.Show($"Error revoking: {ex.Message}");
        }
    }

    [RelayCommand]
    public void SetConnectionString()
    {
        var input = Microsoft.VisualBasic.Interaction.InputBox("Enter SQL Connection String:", "Connection Config", _connectionString);
        if (!string.IsNullOrWhiteSpace(input))
        {
            _connectionString = input;
            ConnectionStatus = "Connection String Updated. Click Refresh.";
        }
    }
}
