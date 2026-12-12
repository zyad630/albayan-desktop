using System.Windows;
namespace CenterManagmentSystem.Views;

public partial class MessageTemplateManagementView : System.Windows.Controls.UserControl
{
    public MessageTemplateManagementView()
    {
        InitializeComponent();
    }

    private void DeselectTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is ViewModels.MessageTemplateManagementViewModel vm)
        {
            vm.SelectedTemplate = null;
        }
    }
}
