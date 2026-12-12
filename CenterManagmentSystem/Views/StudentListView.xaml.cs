using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class StudentListView : UserControl
{
    public StudentListView()
    {
        InitializeComponent();
        Loaded += StudentListView_Loaded;
    }

    private async void StudentListView_Loaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is StudentListViewModel vm)
        {
            await vm.InitializeAsync();
        }
    }
}
