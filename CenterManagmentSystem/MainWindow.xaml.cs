using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

using CommunityToolkit.Mvvm.Messaging;
using CenterManagmentSystem.Generic;
using System.Windows.Media.Animation;
using System.Threading.Tasks;

namespace CenterManagmentSystem;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private bool _isSnackbarVisible = false;

    public MainWindow()
    {
        InitializeComponent();
        
        WeakReferenceMessenger.Default.Register<SnackbarMessage>(this, (r, m) =>
        {
            Dispatcher.InvokeAsync(() => ShowSnackbar(m));
        });

        WeakReferenceMessenger.Default.Register<ClockSkewDetectedMessage>(this, (r, m) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                var dialogService = ((App)Application.Current).Services.GetService(typeof(IDialogService)) as IDialogService;
                dialogService?.ShowWarning(
                    $"تنبيه: هناك اختلاف في وقت جهازك المحلي مقارنة بوقت الخادم بمقدار {Math.Round(m.Difference.TotalMinutes, 1)} دقيقة.\n\n" +
                    "يرجى ضبط ساعة الجهاز لتفادي أي مشاكل في التقارير المالية ومزامنة البيانات.",
                    "انحراف في ساعة الجهاز");
            });
        });
    }

    private async void ShowSnackbar(SnackbarMessage msg)
    {
        SnackbarIcon.Text = msg.Icon;
        SnackbarMessage.Text = msg.Message;

        if (!_isSnackbarVisible)
        {
            _isSnackbarVisible = true;
            
            // Slide down
            var slideDown = new ThicknessAnimation
            {
                From = new Thickness(0, -100, 0, 0),
                To = new Thickness(0, 20, 0, 0),
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            SnackbarBorder.BeginAnimation(MarginProperty, slideDown);
            
            await Task.Delay(msg.DurationMs);

            // Slide up
            var slideUp = new ThicknessAnimation
            {
                From = new Thickness(0, 20, 0, 0),
                To = new Thickness(0, -100, 0, 0),
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            
            slideUp.Completed += (s, e) => { _isSnackbarVisible = false; };
            SnackbarBorder.BeginAnimation(MarginProperty, slideUp);
        }
    }
}