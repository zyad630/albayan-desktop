using System.Windows;
using CenterManagmentSystem.Services;

namespace CenterManagmentSystem.Views;

public partial class WhatsAppMessageDialog : Window
{
    public MessageTemplateType? SelectedTemplate { get; private set; }

    public WhatsAppMessageDialog()
    {
        InitializeComponent();
    }

    private void RadioButton_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.RadioButton radioButton && radioButton.Tag is MessageTemplateType templateType)
        {
            SelectedTemplate = templateType;
        }
    }

    private void SendButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTemplate.HasValue)
        {
            DialogResult = true;
            Close();
        }
        else
        {
            MessageBox.Show("يرجى اختيار نوع الرسالة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}

