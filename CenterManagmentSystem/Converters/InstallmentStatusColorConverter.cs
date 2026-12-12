using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters;

public class InstallmentStatusColorConverter : IValueConverter
{
    private static readonly SolidColorBrush PaidBrush = new(Color.FromRgb(16, 185, 129)); // Emerald-500 (#10B981)
    private static readonly SolidColorBrush OverdueBrush = new(Color.FromRgb(239, 68, 68)); // Red-500 (#EF4444)
    private static readonly SolidColorBrush PendingBrush = new(Color.FromRgb(245, 158, 11)); // Amber-500 (#F59E0B)
    private static readonly SolidColorBrush DefaultBrush = new(Color.FromRgb(107, 114, 128)); // Gray-500 (#6B7280)

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is InstallmentStatus status)
        {
            return status switch
            {
                InstallmentStatus.Paid => PaidBrush,
                InstallmentStatus.Overdue => OverdueBrush,
                InstallmentStatus.Pending => PendingBrush,
                _ => DefaultBrush
            };
        }
        
        // Handle String from StudentProfileViewModel
        if (value is string text)
        {
            return text switch
            {
                "مكتمل" => PaidBrush,
                "جاري" => PendingBrush,
                "متأخر" => OverdueBrush,
                "عليه أقساط" => OverdueBrush,
                "مدفوع بالكامل" => PaidBrush,
                "مستحق" => PendingBrush,
                "منسحب" => DefaultBrush,
                "منتظم" => PaidBrush,
                _ => DefaultBrush
            };
        }

        return DefaultBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
