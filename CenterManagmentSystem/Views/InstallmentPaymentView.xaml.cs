using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class InstallmentPaymentView : UserControl
{
    public InstallmentPaymentView()
    {
        InitializeComponent();
        Loaded += InstallmentPaymentView_Loaded;
    }

    private async void InstallmentPaymentView_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is InstallmentPaymentViewModel vm)
        {
            await vm.InitializeAsync();
        }
    }
}
