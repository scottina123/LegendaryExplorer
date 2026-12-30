using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using LegendaryExplorer.Misc;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.SharedUI.Converters
{
    /// <summary>
    /// Converts an <see cref="IEntry"/> to its plain-English BioConversation subtitle (or Visibility when
    /// ConverterParameter="Visibility", or tooltip when ConverterParameter="ToolTip").
    /// </summary>
    public class EntryConversationSubtitleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not IEntry entry)
            {
                return IsVisibilityParameter(parameter) ? Visibility.Collapsed : null;
            }

            if (string.Equals(parameter as string, "ToolTip", StringComparison.OrdinalIgnoreCase))
            {
                return ConversationLabelService.TryResolveConversationName(entry, out string convName)
                    ? ConversationLabelService.GetToolTip(entry.Game, convName)
                    : null;
            }

            string label = ConversationLabelService.GetDisplayLabel(entry);
            if (IsVisibilityParameter(parameter))
            {
                return string.IsNullOrWhiteSpace(label) ? Visibility.Collapsed : Visibility.Visible;
            }

            return label;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        private static bool IsVisibilityParameter(object parameter) =>
            string.Equals(parameter as string, "Visibility", StringComparison.OrdinalIgnoreCase);
    }
}
