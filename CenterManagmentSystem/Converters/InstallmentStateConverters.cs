using System;
using System.Globalization;
using System.Windows.Data;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters
{
    public class InstallmentStateConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is Installment installment)
            {
                if (installment.EnrollmentId <= 0) return "Unknown";
                if (installment.IsPaid) return "Paid";
                
                var today = DateTime.Today;
                if (installment.DueDate.Date < today) return "Overdue";
                
                var daysDiff = (installment.DueDate.Date - today).TotalDays;
                if (daysDiff >= 0 && daysDiff <= 7) return "Upcoming";
                
                return "Future";
            }
            return "Unknown";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }

    public class InstallmentTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
             if (value is Installment installment)
            {
                if (installment.EnrollmentId <= 0) return "-";
                if (installment.IsPaid) return "مدفوع";
                
                var today = DateTime.Today;
                if (installment.DueDate.Date < today) return "متأخر";
                
                var daysDiff = (installment.DueDate.Date - today).TotalDays;
                if (daysDiff >= 0 && daysDiff <= 7) 
                {
                    return "مستحق";
                }
                
                return "مستحق"; // Future
            }
            return "";
        }

         public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
