using System;
using System.Globalization;
using System.Windows.Data;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters;

public class PaymentMethodConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is PaymentMethod method)
        {
            return method switch
            {
                PaymentMethod.Cash => "نقدي",
                PaymentMethod.Visa => "فيزا",
                PaymentMethod.VodafoneCash => "كاش",
                PaymentMethod.Other => "أخرى",
                _ => method.ToString()
            };
        }
        return value;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

