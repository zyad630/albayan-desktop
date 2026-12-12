using System;
using System.Windows;
using Velopack;

namespace CenterManagmentSystem;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            // Initialize Velopack App to handle installation/update/uninstallation hooks early
            VelopackApp.Build()
                .Run();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"حدث خطأ أثناء تشغيل نظام التحديثات:\n{ex.Message}", "خطأ حرج", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        // Start standard WPF Application
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
