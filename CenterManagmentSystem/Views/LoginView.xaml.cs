using System.Windows;
using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
        
        if (DataContext is LoginViewModel vm)
        {
            vm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(LoginViewModel.ShowPassword))
                {
                    if (!vm.ShowPassword)
                    {
                        // Sync TextBox -> PasswordBox when hiding
                        PasswordInput.Password = vm.Password;
                    }
                }
            };
        }
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm && !vm.ShowPassword)
        {
            vm.Password = PasswordInput.Password;
        }
    }

    private void Button_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
        {
            // Password property is already synced via PasswordChanged or Binding
            if (vm.LoginCommand.CanExecute(null))
            {
               vm.LoginCommand.Execute(null);
            }
        }
    }
}
