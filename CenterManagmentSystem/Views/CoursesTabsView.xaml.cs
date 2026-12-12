using System.Windows;
using System.Windows.Controls;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Views;

public partial class CoursesTabsView : UserControl
{
    public CoursesTabsView()
    {
        InitializeComponent();
    }

    private void TabBorder_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is CourseTabItem tabItem)
        {
            if (DataContext is CoursesTabsViewModel vm)
            {
                vm.SelectedTab = tabItem;
            }
        }
    }
}
