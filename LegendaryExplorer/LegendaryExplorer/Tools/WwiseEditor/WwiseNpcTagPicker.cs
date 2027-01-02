using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using LegendaryExplorer.Misc;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.WwiseEditor;

internal static class WwiseNpcTagPicker
{
    public static void EnableSearch(ComboBox box, MEGame game = MEGame.Unknown, IMEPackage package = null)
    {
        if (game is not MEGame.Unknown and not MEGame.UDK || package is not null)
        {
            var converter = new NpcTagDisplayConverter(package?.Game ?? game, package);
            var textBlockFactory = new FrameworkElementFactory(typeof(TextBlock));
            textBlockFactory.SetBinding(TextBlock.TextProperty, new Binding { Converter = converter });
            box.ItemTemplate = new DataTemplate { VisualTree = textBlockFactory };
        }

        bool updating = false;
        box.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, e) =>
        {
            if (updating || e.OriginalSource is not TextBox editor || !editor.IsFocused ||
                editor.Text == box.SelectedItem as string) return;

            // WPF clears the edit text when the selected item disappears and selects all on open.
            string text = editor.Text;
            int start = editor.SelectionStart, length = editor.SelectionLength;
            updating = true;
            try
            {
                box.SelectedIndex = -1;
                box.Text = text;
                string query = text.Trim();
                MEGame effectiveGame = package?.Game ?? game;
                box.Items.Filter = query.Length == 0 ? null :
                    item =>
                    {
                        string tag = (string)item;
                        if (tag.Contains(query, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        return effectiveGame is not MEGame.Unknown and not MEGame.UDK
                               && ActorTagLookup.TryGetTlkString(tag, effectiveGame, package, out string tlk)
                               && tlk.Contains(query, StringComparison.OrdinalIgnoreCase);
                    };
                if (query.Length > 0) box.IsDropDownOpen = box.HasItems;
                if (!box.HasItems) box.Items.Filter = null;
                editor.Select(start, length);
            }
            finally
            {
                updating = false;
            }
        }));
        box.DropDownClosed += (_, _) => box.Items.Filter = null;
    }

    private sealed class NpcTagDisplayConverter(MEGame game, IMEPackage package) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string tag ? ActorTagLookup.FormatTag(tag, game, package) : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value;
    }
}
