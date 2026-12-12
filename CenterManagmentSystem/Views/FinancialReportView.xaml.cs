using System.Windows.Controls;

using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views
{
    public partial class FinancialReportView : UserControl
    {
        public FinancialReportView()
        {
            InitializeComponent();
            Loaded += FinancialReportView_Loaded;
        }

        private async void FinancialReportView_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            Loaded -= FinancialReportView_Loaded;
            if (DataContext is FinancialReportViewModel vm)
            {
                await vm.InitializeAsync();
            }
        }
    }
}
