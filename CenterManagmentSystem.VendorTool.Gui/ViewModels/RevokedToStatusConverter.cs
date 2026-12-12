using System.Globalization;
using System.Windows.Data;

namespace CenterManagmentSystem.VendorTool.Gui.ViewModels;

public class RevokedToStatusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is bool isRevoked)
        {
            return isRevoked ? "REVOKED" : "Active";
        }
        return "Unknown";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
