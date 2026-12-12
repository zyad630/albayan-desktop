using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.Messaging;

namespace CenterManagmentSystem.ViewModels;

public partial class LicenseViewModel : ObservableObject
{
    private readonly ILicenseService _licenseService;

    [ObservableProperty]
    private string _licenseKey = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "Please enter your activation key.";

    public LicenseViewModel(ILicenseService licenseService)
    {
        _licenseService = licenseService;
    }

    [RelayCommand]
    public async Task Activate()
    {
        var result = await _licenseService.ActivateAsync(LicenseKey);
        StatusMessage = result.Message;
        if (result.Success)
            WeakReferenceMessenger.Default.Send(new Generic.ActivationSuccessMessage());
    }
}
