using System.Globalization;
using System.Windows.Data;

namespace CenterManagmentSystem.Converters;

public class PrivacyMaskConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isPrivacyMode = false;
        
        // Parameter check
        if (parameter is bool mode) 
            isPrivacyMode = mode;
        
        if (isPrivacyMode)
            return "****";

        // Filter valid decimal/int
        if (value is decimal d)
            return d.ToString("N0"); // Simple Format
        if (value is double db)
            return db.ToString("N0");
        if (value is int i)
            return i.ToString("N0");

        return value?.ToString() ?? "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
