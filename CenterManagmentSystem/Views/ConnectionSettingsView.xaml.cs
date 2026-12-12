using System.Windows;

namespace CenterManagmentSystem.Views;

public partial class ConnectionSettingsView : Window
{
    public ConnectionSettingsView()
    {
        InitializeComponent();

        if (DataContext is ViewModels.ConnectionSettingsViewModel vm)
        {
            DbPassBox.Password = vm.DbPassword;
            DbPassBox.PasswordChanged += (s, e) => vm.DbPassword = DbPassBox.Password;
        }
        else
        {
            this.DataContextChanged += (s, e) =>
            {
                if (DataContext is ViewModels.ConnectionSettingsViewModel vm2)
                {
                    DbPassBox.Password = vm2.DbPassword;
                    DbPassBox.PasswordChanged += (s2, e2) => vm2.DbPassword = DbPassBox.Password;
                }
            };
        }
    }
}
