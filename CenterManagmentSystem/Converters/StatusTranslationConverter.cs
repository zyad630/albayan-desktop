using System;
using System.Globalization;
using System.Windows.Data;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters;

public class StatusTranslationConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is InstallmentStatus status)
        {
            return status switch
            {
                InstallmentStatus.Pending => "مستحق",
                InstallmentStatus.Paid => "مدفوع",
                InstallmentStatus.Overdue => "متأخر",
                _ => status.ToString()
            };
        }
        if (value is ReportPeriod period)
        {
            return period switch
            {
                ReportPeriod.Daily => "يومي",
                ReportPeriod.Weekly => "أسبوعي",
                ReportPeriod.Monthly => "شهري",
                ReportPeriod.Yearly => "سنوي",
                ReportPeriod.YearToDate => "من بداية السنة",
                ReportPeriod.AllTime => "الكل (تراكمي)",
                ReportPeriod.Custom => "فترة مخصصة",
                _ => period.ToString()
            };
        }
        return value;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
