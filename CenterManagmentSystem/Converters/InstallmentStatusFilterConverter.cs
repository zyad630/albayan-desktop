using System;
using System.Globalization;
using System.Windows.Data;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters
{
    public class InstallmentStatusFilterConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is InstallmentStatusFilter status)
            {
                return status switch
                {
                    InstallmentStatusFilter.All => "الكل",
                    InstallmentStatusFilter.Pending => "مستحق",
                    InstallmentStatusFilter.Overdue => "متأخر فقط",
                    InstallmentStatusFilter.Paid => "تم الدفع",
                    InstallmentStatusFilter.OverdueAndDue => "مستحق ومتأخر",
                    _ => status.ToString()
                };
            }
            return value;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    } // Close InstallmentStatusFilterConverter


}
