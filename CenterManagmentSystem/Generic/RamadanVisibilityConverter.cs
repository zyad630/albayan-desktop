using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace CenterManagmentSystem.Generic;

public class RamadanVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool isRamadan = RamadanHelper.IsRamadanSeason;
        
        // If parameter is 'Inverted', return Hidden/Collapsed when it IS Ramadan
        if (parameter != null && parameter.ToString() == "Inverted")
        {
            return isRamadan ? Visibility.Collapsed : Visibility.Visible;
        }

        return isRamadan ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
