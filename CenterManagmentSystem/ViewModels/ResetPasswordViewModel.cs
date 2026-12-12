using CenterManagmentSystem.Models;
using CenterManagmentSystem.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.ComponentModel.DataAnnotations;

namespace CenterManagmentSystem.ViewModels;

public partial class ResetPasswordViewModel : ObservableValidator
{
    private readonly IUserService _userService;
    private readonly IDialogService _dialogService;
    private readonly User _targetUser;

    [ObservableProperty]
    [Required(ErrorMessage = "كلمة المرور مطلوبة")]
    [MinLength(4, ErrorMessage = "كلمة المرور يجب أن تكون 4 أحرف على الأقل")]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(PasswordsMatch))]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    [Required(ErrorMessage = "تأكيد كلمة المرور مطلوب")]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    [NotifyPropertyChangedFor(nameof(PasswordsMatch))]
    private string _confirmPassword = string.Empty;

    [ObservableProperty]
    [Required(ErrorMessage = "سبب التغيير مطلوب")]
    [MinLength(3, ErrorMessage = "يرجى إدخال سبب واضح")]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _reason = string.Empty;

    [ObservableProperty]
    private bool _showPassword = false;

    public string TargetUsername => _targetUser.Username;

    public Action? CloseAction { get; set; }

    public ResetPasswordViewModel(User targetUser, IUserService userService, IDialogService dialogService)
    {
        _targetUser = targetUser;
        _userService = userService;
        _dialogService = dialogService;
        
        ValidateAllProperties();
    }

    partial void OnNewPasswordChanged(string value) 
    {
        ValidateProperty(value, nameof(NewPassword));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    partial void OnConfirmPasswordChanged(string value) 
    {
        ValidateProperty(value, nameof(ConfirmPassword));
        OnPropertyChanged(nameof(PasswordsMatch));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    partial void OnReasonChanged(string value) 
    {
        ValidateProperty(value, nameof(Reason));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    public bool PasswordsMatch => NewPassword == ConfirmPassword;

    public bool CanConfirm => !HasErrors && PasswordsMatch;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    public async Task Confirm()
    {
        var result = await _userService.ChangePasswordAsync(_targetUser.Id, NewPassword, Reason);
        if (result.Success)
        {
            _dialogService.ShowInfo(result.Message);
            CloseAction?.Invoke();
        }
        else
        {
            _dialogService.ShowError(result.Message);
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        CloseAction?.Invoke();
    }
}
