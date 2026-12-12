using System;
using System.Globalization;
using System.Windows.Data;
using CenterManagmentSystem.ViewModels;

namespace CenterManagmentSystem.Converters;

public class ReportTypeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is ReportType type)
        {
            return type switch
            {
                ReportType.Installments => "الأقساط المالية",
                ReportType.Payments => "عمليات الدفع",
                ReportType.Students => "بيانات الطلاب",
                ReportType.CallCenter => "تقارير الكول سنتر",
                ReportType.Receptionist => "تقارير موظفي الاستقبال",
                _ => value?.ToString() ?? string.Empty
            };
        }
        return value ?? string.Empty;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
