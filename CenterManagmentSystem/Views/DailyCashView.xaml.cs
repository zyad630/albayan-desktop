using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views
{
    public partial class DailyCashView : UserControl
    {
        public DailyCashView()
        {
            InitializeComponent();
            Loaded += DailyCashView_Loaded;
        }

        private async void DailyCashView_Loaded(object sender, System.Windows.RoutedEventArgs e)
        {
            if (DataContext is DailyCashViewModel vm)
            {
                await vm.InitializeAsync();
            }
        }
    }
}
