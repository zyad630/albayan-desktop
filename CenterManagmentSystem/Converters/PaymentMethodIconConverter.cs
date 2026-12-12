using System.Globalization;
using System.Windows.Data;

namespace CenterManagmentSystem.Converters;

public class PaymentMethodIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool isPhysical)
        {
            return isPhysical ? "💵" : "💳";
        }
        return "❓";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
