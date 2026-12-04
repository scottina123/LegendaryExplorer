using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using LegendaryExplorer.SharedUI;

namespace LegendaryExplorer.MainWindow.Development
{
    /// <summary>
    /// Read-only unified diff of one change against the last commit (Settings > Development, Compare with Unmodified).
    /// </summary>
    public sealed class DiffWindow : Window
    {
        public DiffWindow(string path, string diff)
        {
            Title = $"{path} - Compare with Unmodified";
            Width = 900;
            Height = 650;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var editor = new TextEditor
            {
                IsReadOnly = true,
                ShowLineNumbers = false,
                WordWrap = false,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Document = new TextDocument(diff),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(4, 2, 4, 2),
            };
            editor.SetResourceReference(Control.BackgroundProperty, SystemColors.WindowBrushKey);
            editor.SetResourceReference(Control.ForegroundProperty, SystemColors.WindowTextBrushKey);
            editor.TextArea.TextView.LineTransformers.Add(new UnifiedDiffColorizer());
            Content = editor;

            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Close();
            };
            CustomWindowChrome.ApplyCustomChrome(this);
        }

        /// <summary>Tints added and removed lines and hunk headers; translucent so it reads in light and dark themes.</summary>
        private sealed class UnifiedDiffColorizer : DocumentColorizingTransformer
        {
            private static readonly Brush Added = Frozen(Color.FromArgb(0x50, 0x2E, 0xA0, 0x43));
            private static readonly Brush Removed = Frozen(Color.FromArgb(0x50, 0xD7, 0x3A, 0x49));
            private static readonly Brush Hunk = Frozen(Color.FromArgb(0x40, 0x4A, 0x8F, 0xE7));
            private static readonly Brush Header = Frozen(Color.FromArgb(0x30, 0x80, 0x80, 0x80));

            private static Brush Frozen(Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }

            protected override void ColorizeLine(DocumentLine line)
            {
                if (line.Length == 0) return;
                var text = CurrentContext.Document.GetText(line.Offset, System.Math.Min(line.Length, 4));
                Brush brush = text.StartsWith("+++") || text.StartsWith("---") || text.StartsWith("diff") || text.StartsWith("inde") ? Header
                    : text.StartsWith("@@") ? Hunk
                    : text[0] == '+' ? Added
                    : text[0] == '-' ? Removed
                    : null;
                if (brush == null) return;
                ChangeLinePart(line.Offset, line.EndOffset, element => element.TextRunProperties.SetBackgroundBrush(brush));
            }
        }
    }
}
