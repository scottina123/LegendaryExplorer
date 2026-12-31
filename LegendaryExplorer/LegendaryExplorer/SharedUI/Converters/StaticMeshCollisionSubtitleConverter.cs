using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.SharedUI.Converters;

/// <summary>
/// Converts a <c>StaticMesh</c> (or <c>FracturedStaticMesh</c>) <see cref="ExportEntry"/>
/// into a collision subtitle ("Has collision", "Has collision (per-triangle)", or "No collision"),
/// or <see cref="Visibility"/> when <c>ConverterParameter="Visibility"</c>.
/// Supports <see cref="IMultiValueConverter"/> so views can also bind <see cref="ExportEntry.DataChanged"/>
/// and automatically refresh after collision is generated or modified.
/// </summary>
public sealed class StaticMeshCollisionSubtitleConverter : IValueConverter, IMultiValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        ConvertEntry(value, parameter);

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        ConvertEntry(values is { Length: > 0 } ? values[0] : null, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private static object ConvertEntry(object value, object parameter)
    {
        bool isVisibility = string.Equals(parameter as string, "Visibility", StringComparison.OrdinalIgnoreCase);
        if (value is not ExportEntry export || !StaticMeshCollisionHelper.IsSupportedStaticMeshExport(export))
        {
            return isVisibility ? Visibility.Collapsed : null;
        }

        string subtitle = StaticMeshCollisionHelper.GetCollisionSubtitle(export);
        if (isVisibility)
        {
            return string.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
        }

        return subtitle;
    }
}
