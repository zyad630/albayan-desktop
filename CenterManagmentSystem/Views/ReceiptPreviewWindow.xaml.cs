using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace CenterManagmentSystem.Views;

public partial class ReceiptPreviewWindow : Window
{
    public ReceiptPreviewWindow()
    {
        InitializeComponent();
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        if (DocViewer?.Document == null)
            return;

        try
        {
            var printDialog = new PrintDialog();
            if (printDialog.ShowDialog() == true)
            {
                if (DocViewer.Document is IDocumentPaginatorSource idp)
                {
                    printDialog.PrintDocument(idp.DocumentPaginator, "Receipt");
                }
            }
        }
        catch (System.Exception ex)
        {
            MessageBox.Show($"تعذر بدء الطباعة: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
