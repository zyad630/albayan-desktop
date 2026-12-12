using System.Windows;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class ResetPasswordDialog : Window
{
    public ResetPasswordDialog()
    {
        InitializeComponent();
        
        if (DataContext is ResetPasswordViewModel vm)
        {
            vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(ResetPasswordViewModel.ShowPassword) && !vm.ShowPassword)
                {
                    PassBox.Password = vm.NewPassword;
                    ConfirmPassBox.Password = vm.ConfirmPassword;
                }
            };
        }

        PassBox.PasswordChanged += (s, e) => {
            if (DataContext is ResetPasswordViewModel vm && !vm.ShowPassword)
                vm.NewPassword = PassBox.Password;
        };
        
        ConfirmPassBox.PasswordChanged += (s, e) => {
            if (DataContext is ResetPasswordViewModel vm && !vm.ShowPassword)
                vm.ConfirmPassword = ConfirmPassBox.Password;
        };
    }
}
