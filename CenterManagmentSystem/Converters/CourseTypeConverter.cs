using System;
using System.Globalization;
using System.Windows.Data;
using CenterManagmentSystem.Models;

namespace CenterManagmentSystem.Converters;

public class CourseTypeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is CourseType type)
        {
            return type switch
            {
                CourseType.Course => "دورة",
                CourseType.Training => "تدريب",
                _ => type.ToString()
            };
        }
        return value;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

