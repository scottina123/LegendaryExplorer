using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace LegendaryExplorer.SharedUI.Converters
{
    [ValueConversion(typeof(float), typeof(double))]
    public class TimeToPositionConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is not [float time, double scale, double offset]
                || !float.IsFinite(time)
                || !double.IsFinite(scale)
                || !double.IsFinite(offset))
            {
                return DependencyProperty.UnsetValue;
            }

            double position = (time + offset) * scale;
            return double.IsFinite(position) ? position : DependencyProperty.UnsetValue;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new InvalidOperationException();
        }
    }
}
