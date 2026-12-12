using System.Globalization;
using System.Windows.Data;

namespace CenterManagmentSystem.Converters
{
    public class BooleanTranslationConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool b)
            {
                if (parameter?.ToString() == "IsVoidedText")
                    return b ? "ملغي" : "سليم";
                return b ? "نعم" : "لا";
            }
            return "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
