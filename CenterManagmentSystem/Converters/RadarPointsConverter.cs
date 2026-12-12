using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CenterManagmentSystem.Converters;

public class RadarPointsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        // Parameter should be the radius/size of the radar
        double radius = 100;
        if (parameter != null && double.TryParse(parameter.ToString(), out double r)) radius = r;

        // values: Finance, Academic, Loyalty, Punctuality
        if (values.Length < 4) return new PointCollection();

        var scores = values.Select(v => v is double d ? d : 0.0).ToList();
        
        // Ensure at least 3 points for a polygon
        while (scores.Count < 3) scores.Add(0);

        var points = new PointCollection();
        double angleStep = 360.0 / scores.Count;

        for (int i = 0; i < scores.Count; i++)
        {
            double angle = (270 + (i * angleStep)) * Math.PI / 180.0; // Start at top
            double val = Math.Clamp(scores[i], 0.05, 1.0); // Minimum visibility
            
            double x = radius + (radius * val * Math.Cos(angle));
            double y = radius + (radius * val * Math.Sin(angle));
            
            points.Add(new Point(x, y));
        }

        return points;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
