using System.Globalization;
using System.Windows.Data;

namespace CenterManagmentSystem.Converters;

/// <summary>
/// يحول أنواع الكيانات الإنجليزية (Student, Payment, ...) إلى أسماء عربية واضحة
/// </summary>
public class SyncEntityTypeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value?.ToString() switch
        {
            "Student" => "👤 طالب",
            "Enrollment" => "📝 اشتراك",
            "Payment" => "💰 دفعة",
            "Expense" => "💸 مصروف/إيراد",
            "Course" => "📚 دورة",
            _ => value?.ToString() ?? "غير معروف"
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}

/// <summary>
/// يحول أنواع العمليات الإنجليزية (Create, Update, Delete) إلى أسماء عربية واضحة
/// </summary>
public class SyncActionTypeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value?.ToString() switch
        {
            "Create" => "إنشاء جديد",
            "Update" => "تعديل",
            "Delete" => "حذف",
            _ => value?.ToString() ?? "غير معروف"
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotImplementedException();
}
