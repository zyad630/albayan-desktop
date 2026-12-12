using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class EnrollmentView : UserControl
{
    public EnrollmentView()
    {
        InitializeComponent();
        Loaded += EnrollmentView_Loaded;
    }

    private async void EnrollmentView_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        Loaded -= EnrollmentView_Loaded;
        if (DataContext is EnrollmentViewModel vm)
        {
            await vm.InitializeAsync();
        }
    }
}
