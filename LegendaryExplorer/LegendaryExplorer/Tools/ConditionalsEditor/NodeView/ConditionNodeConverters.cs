using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;

namespace LegendaryExplorer.Tools.ConditionalsEditor.NodeView
{
    /// <summary>
    /// Converts <see cref="ComparisonOperator"/> to plain English wording.
    /// </summary>
    public sealed class ComparisonOperatorLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is ComparisonOperator op
                ? op switch
                {
                    ComparisonOperator.Equal => "equals",
                    ComparisonOperator.NotEqual => "does not equal",
                    ComparisonOperator.LessThan => "less than",
                    ComparisonOperator.LessOrEqual => "less than or equal",
                    ComparisonOperator.GreaterThan => "greater than",
                    ComparisonOperator.GreaterOrEqual => "greater than or equal",
                    _ => "equals"
                }
                : value?.ToString() ?? string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Returns the list of <see cref="ExpressionKind"/> values for ComboBox binding.
    /// </summary>
    public sealed class ExpressionKindListConverter : IValueConverter
    {
        private static readonly ExpressionKind[] Values = Enum.GetValues<ExpressionKind>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Values;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Converts <see cref="ExpressionKind"/> to compact display labels.
    /// </summary>
    public sealed class ExpressionKindLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is ExpressionKind kind
                ? kind switch
                {
                    ExpressionKind.Plot => "Plot",
                    ExpressionKind.Literal => "Literal",
                    ExpressionKind.Function => "Function",
                    ExpressionKind.Arithmetic => "Math",
                    _ => kind.ToString()
                }
                : value?.ToString() ?? string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Converts <see cref="ArithmeticOperator"/> to symbol + name labels for Node View.
    /// </summary>
    public sealed class ArithmeticOperatorLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value is ArithmeticOperator op
                ? op switch
                {
                    ArithmeticOperator.Add => "+ Add",
                    ArithmeticOperator.Subtract => "− Subtract",
                    ArithmeticOperator.Multiply => "× Multiply",
                    ArithmeticOperator.Divide => "÷ Divide",
                    _ => op.ToString()
                }
                : value?.ToString() ?? string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Formats Nodify's double ViewportZoom (e.g. 1.0) as a percentage string ("100%").
    /// </summary>
    public sealed class ZoomPercentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is double zoom && double.IsFinite(zoom))
            {
                return $"{Math.Round(zoom * 100)}%";
            }

            return "100%";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Returns Collapsed if string is null/whitespace, otherwise Visible.
    /// </summary>
    public sealed class NonEmptyStringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is string s && !string.IsNullOrWhiteSpace(s) ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Returns Visible when boolean is false, Collapsed when true.
    /// </summary>
    public sealed class InverseBoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Extracts the meaningful leaf name from a dotted ME3 plot path (e.g. "Time_for_StartMission" from
    /// "LE3.DLC_EXP_Pack003.Global.Messages.Time_for_StartMission") so it is immediately readable without truncation.
    /// </summary>
    public sealed class PlotPathLeafNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path))
            {
                return "Unknown plot variable";
            }

            string trimmed = path.Trim();
            int lastDot = trimmed.LastIndexOf('.');
            return lastDot >= 0 && lastDot < trimmed.Length - 1
                ? trimmed[(lastDot + 1)..]
                : trimmed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Extracts the category prefix of a dotted ME3 plot path (everything before the last dot),
    /// or empty string if the path has no dots.
    /// </summary>
    public sealed class PlotPathPrefixConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            string trimmed = path.Trim();
            int lastDot = trimmed.LastIndexOf('.');
            return lastDot > 0 ? trimmed[..lastDot] : string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
