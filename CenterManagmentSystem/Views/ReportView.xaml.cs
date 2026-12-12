using System.Windows.Controls;

namespace CenterManagmentSystem.Views;

public partial class ReportView : UserControl
{
    public ReportView()
    {
        InitializeComponent();
        Loaded += ReportView_Loaded;
    }

    private async void ReportView_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        Loaded -= ReportView_Loaded;

        if (DataContext is CenterManagmentSystem.ViewModels.ReportViewModel vm)
        {
            await vm.InitializeAsync();
        }
    }
}
