using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using Forms = System.Windows.Forms;

namespace LegendaryExplorer.Dialogs
{
    public partial class OpenPccToolSelector : Window
    {
        public string SelectedTool { get; private set; }

        private OpenPccToolSelector(string fileName)
        {
            InitializeComponent();
            CustomWindowChrome.ApplyCustomChrome(this);
            FileNameText.Text = Path.GetFileName(fileName);
            FileNameText.ToolTip = fileName;
        }

        public static string GetTool(string fileName, Window owner = null)
        {
            var dialog = new OpenPccToolSelector(fileName);
            owner ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
                      ?? Application.Current.MainWindow;

            if (owner?.IsLoaded == true
                && owner.IsVisible
                && owner.WindowState != WindowState.Minimized
                && PresentationSource.FromVisual(owner) != null)
            {
                dialog.Owner = owner;
            }

            // SizeToContent can raise Loaded during the initial native resize, before
            // WPF allows activation. Wait for the layout and caption to settle.
            dialog.Dispatcher.InvokeAsync(() =>
            {
                if (!dialog.IsVisible) return;
                dialog.PositionAtPointer();
                dialog.RestoreAndBringToFront();
                dialog.Activate();
                dialog.PackageEditorButton.Focus();
            }, DispatcherPriority.Loaded);

            return dialog.ShowDialog() == true ? dialog.SelectedTool : null;
        }

        private void PositionAtPointer()
        {
            // CenterScreen starts on the pointer's monitor. Use its DPI and the actual
            // button position after layout, including the themed title bar.
            var cursor = Forms.Cursor.Position;
            var area = Forms.Screen.FromPoint(cursor).WorkingArea;
            var fromPixels = PresentationSource.FromVisual(this).CompositionTarget.TransformFromDevice;
            var pointer = fromPixels.Transform(new Point(cursor.X, cursor.Y));
            var workArea = Rect.Transform(new Rect(area.X, area.Y, area.Width, area.Height), fromPixels);
            var center = PackageEditorButton.TranslatePoint(
                new Point(PackageEditorButton.ActualWidth / 2, PackageEditorButton.ActualHeight / 2), this);
            var position = GetDialogPosition(pointer, workArea, RenderSize, center);
            Left = position.X;
            Top = position.Y;
        }

        internal static Point GetDialogPosition(Point pointer, Rect workArea, Size dialogSize, Point buttonCenter) =>
            new(Math.Clamp(pointer.X - buttonCenter.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - dialogSize.Width)),
                Math.Clamp(pointer.Y - buttonCenter.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - dialogSize.Height)));

        private void ToolButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { Tag: string tool })
            {
                SelectedTool = tool;
                DialogResult = true;
            }
        }
    }
}
