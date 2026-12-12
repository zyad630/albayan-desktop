using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CenterManagmentSystem.ViewModels;

public partial class ConfirmAdminPasswordViewModel : ObservableObject
{
    private readonly IAuthService _authService;
    private readonly IGlobalState _globalState;
    private readonly IDialogService _dialogService;

    [ObservableProperty]
    private string _password = string.Empty;

    public Action? OnConfirmed { get; set; }
    public Action? CloseAction { get; set; }

    public ConfirmAdminPasswordViewModel(IAuthService authService, IGlobalState globalState, IDialogService dialogService)
    {
        _authService = authService;
        _globalState = globalState;
        _dialogService = dialogService;
    }

    [RelayCommand]
    public Task Confirm()
    {
        if (string.IsNullOrWhiteSpace(Password)) return Task.CompletedTask;

        // Note: In a real enterprise app, we typically verify the CURRENT logged-in admin's password
        // for "Sudo" style operations. 
        var currentUser = _globalState.CurrentUser;
        if (currentUser == null) return Task.CompletedTask;

        // Using BCrypt via a service call or direct verify if we have the hash.
        bool isValid = BCrypt.Net.BCrypt.Verify(Password, currentUser.PasswordHash);

        if (isValid)
        {
            OnConfirmed?.Invoke();
            CloseAction?.Invoke();
        }
        else
        {
            _dialogService.ShowError("كلمة المرور غير صحيحة. لا يمكن إتمام العملية.");
        }

        return Task.CompletedTask;
    }

    [RelayCommand]
    public void Cancel()
    {
        CloseAction?.Invoke();
    }
}
