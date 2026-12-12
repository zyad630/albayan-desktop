using System.Windows;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class ConfirmAdminPasswordDialog : Window
{
    public ConfirmAdminPasswordDialog()
    {
        InitializeComponent();
        AdminPassBox.PasswordChanged += (s, e) => {
            if (DataContext is ConfirmAdminPasswordViewModel vm)
                vm.Password = AdminPassBox.Password;
        };
    }
}
