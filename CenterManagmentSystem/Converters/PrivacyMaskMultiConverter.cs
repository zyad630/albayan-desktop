using System.Globalization;
using System.Windows.Data;

namespace CenterManagmentSystem.Converters;

public class PrivacyMaskMultiConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        // values[0] = Amount (decimal/double/int)
        // values[1] = IsPrivacyMode (bool)

        if (values.Length < 2) return "";

        bool isPrivacyMode = false;
        if (values[1] is bool b) isPrivacyMode = b;

        if (isPrivacyMode)
            return "****";

        var value = values[0];

        if (value is decimal d)
            return d.ToString("N0");
        if (value is double db)
            return db.ToString("N0");
        if (value is int i)
            return i.ToString("N0");

        return value?.ToString() ?? "";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
