using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using Microsoft.WindowsAPICodePack.Dialogs;

namespace LegendaryExplorer.MainWindow.Development
{
    /// <summary>
    /// Settings > Development: Build LEX and Push to Beta. Does nothing until the tab is first shown.
    /// </summary>
    public partial class DevelopmentPanel : UserControl
    {
        private DevelopmentService Service => DevelopmentService.Instance;

        public DevelopmentPanel()
        {
            InitializeComponent();
            IsVisibleChanged += OnIsVisibleChanged;
            // A TabControl unloads the content of tabs that aren't selected, so follow Loaded/Unloaded rather than the first show
            Loaded += (_, _) =>
            {
                if (DataContext is not DevelopmentService service) return;
                service.LogAppended -= OnLogAppended;
                service.LogAppended += OnLogAppended;
            };
            Unloaded += (_, _) =>
            {
                if (DataContext is DevelopmentService service) service.LogAppended -= OnLogAppended;
            };
        }

        private async void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible) return;
            if (DataContext == null)
            {
                DataContext = Service;
                Service.LogAppended -= OnLogAppended;
                Service.LogAppended += OnLogAppended;
            }
            ScrollLogToEnd();
            await Service.OnShownAsync();
        }

        private void OnLogAppended(object sender, EventArgs e) => ScrollLogToEnd();

        private void ScrollLogToEnd()
        {
            if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]);
        }

        private void BrowseRepository_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new CommonOpenFileDialog("Select your LegendaryExplorer clone") { IsFolderPicker = true };
            var start = string.IsNullOrWhiteSpace(Service.RepositoryPathSetting) ? Service.DetectedRepositoryPath : Service.RepositoryPathSetting;
            if (DirectoryMemory.ShowDialog(dlg, Window.GetWindow(this), start) != CommonFileDialogResult.Ok) return;
            Service.RepositoryPathSetting = dlg.FileName;
        }

        private void RepositoryPathBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                RepositoryPathBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
            }
        }

        #region Changes tree

        private List<ChangeTreeNode> SelectedRows => ChangesList.SelectedItems.OfType<ChangeTreeNode>().ToList();

        private static List<GitChange> FilesUnder(IEnumerable<ChangeTreeNode> rows) =>
            rows.SelectMany(r => r.DescendantFiles()).Select(f => f.Change).Distinct().ToList();

        private string FullPath(string repositoryPath) =>
            Path.Combine(Service.RepositoryRoot ?? "", repositoryPath.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));

        private void ChangesList_KeyDown(object sender, KeyEventArgs e)
        {
            var rows = SelectedRows;
            if (rows.Count == 0) return;
            var current = ChangesList.SelectedItem as ChangeTreeNode;
            switch (e.Key)
            {
                case Key.Space:
                    // Ticks or clears everything highlighted, like Visual Studio's Git Changes
                    var checkable = rows.Where(r => r.IsCheckable).ToList();
                    if (checkable.Count > 0) Service.ChangesTree.SetChecked(checkable, !checkable.All(r => r.IsChecked == true));
                    break;
                case Key.Right when current is { IsContainer: true }:
                    if (!current.IsExpanded) current.IsExpanded = true;
                    else if (current.Children.Count > 0) SelectRow(current.Children[0]);
                    break;
                case Key.Left when current != null:
                    if (current.IsContainer && current.IsExpanded) current.IsExpanded = false;
                    else if (current.Parent != null) SelectRow(current.Parent);
                    break;
                case Key.Enter when current != null:
                    if (current.IsFile) _ = Service.ShowDiffAsync(current.Change);
                    else current.IsExpanded = !current.IsExpanded;
                    break;
                case Key.C when Keyboard.Modifiers == ModifierKeys.Control:
                    Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(r => r.Path.Replace('/', '\\'))));
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private void SelectRow(ChangeTreeNode row)
        {
            ChangesList.SelectedItem = row;
            ChangesList.ScrollIntoView(row);
            (ChangesList.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
        }

        private void ChangesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Ignore double clicks on the tick box or chevron
            if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) != null) return;
            if (ItemsControl.ContainerFromElement(ChangesList, e.OriginalSource as DependencyObject) is not ListBoxItem { DataContext: ChangeTreeNode row }) return;
            if (row.IsFile) _ = Service.ShowDiffAsync(row.Change);
            else row.IsExpanded = !row.IsExpanded;
            e.Handled = true;
        }

        private static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
        {
            for (; d != null && d is not ListBoxItem; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (d is T t) return t;
            }
            return null;
        }

        /// <summary>Visual Studio's Git Changes context menu, for the highlighted rows.</summary>
        private void ChangesList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            // Right-clicking a row that isn't highlighted highlights just that row first, as in Visual Studio
            if (ItemsControl.ContainerFromElement(ChangesList, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: ChangeTreeNode clicked }
                && !ChangesList.SelectedItems.Contains(clicked))
            {
                ChangesList.SelectedItems.Clear();
                ChangesList.SelectedItem = clicked;
            }
            var rows = SelectedRows;
            var menu = ChangesList.ContextMenu!;
            menu.Items.Clear();
            if (rows.Count == 0)
            {
                e.Handled = true;
                return;
            }

            bool canModify = Service.CanModifyChanges;
            var files = FilesUnder(rows);
            var single = rows.Count == 1 ? rows[0] : null;
            var singleFile = single is { IsFile: true } ? single.Change : null;

            if (singleFile != null)
            {
                bool exists = !singleFile.IsNestedRepository && File.Exists(FullPath(singleFile.Path));
                AddItem(menu, "Open", () => OpenWithShell(FullPath(singleFile.Path)), exists, bold: false);
                AddItem(menu, "Compare with Unmodified...", () => _ = Service.ShowDiffAsync(singleFile), !singleFile.IsNestedRepository, bold: true);
                menu.Items.Add(new Separator());
            }

            var checkable = rows.Where(r => r.IsCheckable).ToList();
            AddItem(menu, "Include in Commit", () => Service.ChangesTree.SetChecked(checkable, true), canModify && checkable.Any(r => r.IsChecked != true));
            AddItem(menu, "Exclude from Commit", () => Service.ChangesTree.SetChecked(checkable, false), canModify && checkable.Any(r => r.IsChecked != false));
            AddItem(menu, "Undo Changes...", () => _ = Service.UndoChangesAsync(files), canModify && files.Any(f => !f.IsNestedRepository));
            menu.Items.Add(new Separator());

            // Ignoring only makes sense for files git doesn't track yet
            bool allUntracked = files.Count > 0 && files.All(f => f.IsUntracked);
            AddItem(menu, "Ignore This Local Item", () => _ = Service.IgnoreAsync(rows.Select(r => r.IsFile
                    ? GitClient.IgnorePatternForPath(r.Path)
                    : GitClient.IgnorePatternForPath(r.Path + "/"))),
                canModify && allUntracked && rows.All(r => !r.IsRepository));
            var extensions = files.Where(f => !f.IsNestedRepository).Select(f => Path.GetExtension(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            AddItem(menu, extensions.Count == 1 && extensions[0].Length > 0 ? $"Ignore This Extension ({extensions[0]})" : "Ignore This Extension",
                () => _ = Service.IgnoreAsync(new[] { "*" + extensions[0] }),
                canModify && allUntracked && extensions.Count == 1 && extensions[0].Length > 0 && rows.All(r => r.IsFile));
            menu.Items.Add(new Separator());

            AddItem(menu, "Copy Full Path", () => Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(r => r.IsRepository ? Service.RepositoryRoot : FullPath(r.Path)))));
            AddItem(menu, "Copy Relative Path", () => Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(r => r.Path.TrimEnd('/').Replace('/', '\\')))), rows.All(r => !r.IsRepository));
            if (single != null)
            {
                var target = single.IsRepository ? Service.RepositoryRoot : FullPath(single.Path);
                AddItem(menu, single.IsFile ? "Open Containing Folder" : "Open Folder in File Explorer", () => RevealInExplorer(target, single.IsFile),
                    single.IsFile ? Directory.Exists(Path.GetDirectoryName(target)) : Directory.Exists(target));
            }

            var containers = rows.Where(r => r.IsContainer).ToList();
            if (containers.Count > 0)
            {
                menu.Items.Add(new Separator());
                AddItem(menu, "Expand All", () => containers.ForEach(c => Service.ChangesTree.SetAllExpanded(c, true)));
                AddItem(menu, "Collapse All", () => containers.ForEach(c => Service.ChangesTree.SetAllExpanded(c, false)));
            }
        }

        private static void AddItem(ContextMenu menu, string header, Action action, bool enabled = true, bool bold = false)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            if (bold) item.FontWeight = FontWeights.SemiBold;
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        private void OpenWithShell(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Service.AppendLog($"Could not open {path}: {ex.Message}", DevLogKind.Error);
            }
        }

        private void RevealInExplorer(string path, bool selectFile)
        {
            try
            {
                var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
                if (selectFile) psi.Arguments = $"/select,\"{path}\"";
                else psi.ArgumentList.Add(path);
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                Service.AppendLog($"Could not open File Explorer: {ex.Message}", DevLogKind.Error);
            }
        }

        #endregion

        private void LogList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && LogList.SelectedItems.Count > 0)
            {
                var lines = LogList.SelectedItems.OfType<DevLogLine>().OrderBy(l => LogList.Items.IndexOf(l)).Select(l => l.Text);
                Clipboard.SetText(string.Join(Environment.NewLine, lines));
                e.Handled = true;
            }
        }
    }
}
