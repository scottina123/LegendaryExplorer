using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME2ME3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class TLKEditorInteractionTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void StringContextActionsKeepTheClickedRowAndSearchSelection()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(TLKEditorExportLoader).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));

        AssertCommandsUseTheSuppliedObject();
        AssertRowMenusAndSearchKeepTheirTargets();
        TLKEditorSearchTests.AssertToolbarSearchScopesMatchesAndEnterRepeatsTheLastMode();
        TLKEditorTabTests.AssertWindowedTabSelectionKeepsPositionsAndDragReorderingStillWorks();
        AssertSaveAllTlksRefreshesTheLastSavedTimeWithoutNotifications();
        AssertTabLifecycleAndStreamIsolation();
        AssertFindReplaceEdgeCasesAndPerformance();
        AssertIdEditAndRangeDialogEdgeCases();
    }

    private static void AssertSaveAllTlksRefreshesTheLastSavedTimeWithoutNotifications()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"TLKEditorSaveAll_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        using var editor = new TLKEditorExportLoader();
        ExportLoaderHostedWindow window = null;
        try
        {
            string activeFile = Path.Combine(directory, "Test_INT.tlk");
            string siblingFile = Path.Combine(directory, "Test_FRA.tlk");
            string secondSiblingFile = Path.Combine(directory, "Test_DEU.tlk");
            HuffmanCompression.SaveToTlkFile(activeFile, [new TLKStringRef(100, "Active line")]);
            HuffmanCompression.SaveToTlkFile(siblingFile, [new TLKStringRef(100, "Original sibling line")]);
            HuffmanCompression.SaveToTlkFile(secondSiblingFile, [new TLKStringRef(100, "Original German line")]);

            // Load while embedded, and keep the hosted test from changing recents or persisted tabs.
            editor.LoadFile(secondSiblingFile);
            editor.LoadFile(siblingFile);
            editor.LoadFile(activeFile);
            typeof(TLKEditorExportLoader).GetField("_suppressTabPersistence", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(editor, true);
            typeof(TLKEditorExportLoader).GetField("_restoredPersistedTabs", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(editor, true);
            // Keep the host's recents disabled while testing the real editor and status binding.
            var fileLoader = new FileLoaderWithoutRecents { LoadedFile = activeFile };
            window = new ExportLoaderHostedWindow(fileLoader)
            {
                Width = 1000, Height = 600,
                ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000
            };
            window.ContentGrid.Children.Remove(fileLoader);
            editor.PoppedOut(window);
            window.ContentGrid.Children.Add(editor);
            window.Show();
            FlushDispatcher();

            var status = (TextBlock)window.FindName("StatusBar_RightSide_LastSaved");
            var saveAll = (Button)editor.FindName("btnSaveAllTlks");
            Assert.AreEqual(Visibility.Visible, saveAll.Visibility, "Save All TLKs lives on the toolbar for file-backed TLKs.");
            Assert.IsFalse(window.MainMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Save All TLKs")),
                "Save All TLKs moved from the menu bar to the toolbar.");
            var existingWindows = Application.Current.Windows.OfType<Window>().ToHashSet();
            var notifications = new List<string>();
            var notificationWatch = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(10)
            };
            notificationWatch.Tick += (_, _) =>
            {
                // A reintroduced modal must fail this test instead of leaving the test runner blocked.
                foreach (Window notification in Application.Current.Windows.OfType<Window>()
                             .Where(candidate => !existingWindows.Contains(candidate)).ToArray())
                {
                    notifications.Add(notification.Title);
                    notification.Close();
                }
            };
            notificationWatch.Start();
            try
            {
                for (int save = 0; save < 2; save++)
                {
                    Assert.IsFalse(editor.FileModified, "The timestamp must refresh even when the active TLK is already unmodified.");
                    File.SetLastWriteTime(activeFile, new DateTime(2001 + save, 1, 2, 3, 4, 5));
                    status.GetBindingExpression(TextBlock.TextProperty)!.UpdateTarget();
                    string previousText = status.Text;
                    Assert.IsTrue(saveAll.Command.CanExecute(null));
                    saveAll.Command.Execute(null);
                    FlushDispatcher();

                    Assert.AreEqual($"Last saved at {File.GetLastWriteTime(activeFile):G}", status.Text,
                        "Save All TLKs must refresh the bottom-right bound timestamp after every successful save.");
                    Assert.AreNotEqual(previousText, status.Text);
                    Assert.IsEmpty(notifications, "Successful Save All TLKs must complete without a notification dialog.");
                    foreach (string file in new[] { activeFile, siblingFile, secondSiblingFile })
                    {
                        Assert.AreEqual("Active line", new ME2ME3TalkFile(file).StringRefs.Single(line => line.StringID == 100).Data);
                    }
                    Assert.IsTrue(editor.OpenTabs.All(tab => !tab.IsModified));
                }
            }
            finally
            {
                notificationWatch.Stop();
            }
        }
        finally
        {
            window?.Close();
            File.Delete(Path.Combine(directory, "Test_INT.tlk"));
            File.Delete(Path.Combine(directory, "Test_FRA.tlk"));
            File.Delete(Path.Combine(directory, "Test_DEU.tlk"));
            Directory.Delete(directory);
        }
    }

    private sealed class FileLoaderWithoutRecents() : FileExportLoaderControl("TLK save-all test host")
    {
        public override string Toolname => null;
        public override bool CanParse(ExportEntry exportEntry) => false;
        public override bool CanLoadFile() => false;
        public override bool CanSave() => false;
        internal override bool CanLoadFileExtension(string extension) => false;
        public override void LoadFile(string filepath) => throw new NotSupportedException();
        public override void LoadExport(ExportEntry exportEntry) => throw new NotSupportedException();
        public override void Save() => throw new NotSupportedException();
        public override void SaveAs() => throw new NotSupportedException();
        internal override void OpenFile() => throw new NotSupportedException();
        public override void PopOut() => throw new NotSupportedException();
        public override void UnloadExport() { }
        public override void Dispose() { }
    }

    private static void AssertCommandsUseTheSuppliedObject()
    {
        using var editor = new TLKEditorExportLoader();
        var first = new TLKStringRef(100, "First line");
        var sameValue = new TLKStringRef(200, "Same line");
        var clicked = new TLKStringRef(200, "Same line");
        editor.LoadedStrings = [first, sameValue, clicked];
        editor.CleanedStrings.AddRange(editor.LoadedStrings);
        var grid = (DataGrid)editor.FindName("DisplayedString_ListBox");
        grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[0]);
        grid.SelectedItem = first;

        Assert.IsTrue(editor.SetIDCommand.CanExecute(clicked));
        Assert.IsTrue(editor.DeleteStringCommand.CanExecute(clicked));
        Assert.IsFalse(editor.SetIDCommand.CanExecute(new TLKStringRef(200, "Same line")),
            "A stale or detached row must not become a context-menu target through value equality.");
        editor.DeleteStringCommand.Execute(clicked);

        Assert.HasCount(2, editor.LoadedStrings);
        Assert.HasCount(2, editor.CleanedStrings);
        Assert.AreSame(first, editor.LoadedStrings[0]);
        Assert.AreSame(sameValue, editor.LoadedStrings[1]);
        Assert.AreSame(sameValue, editor.CleanedStrings[1]);
        Assert.IsFalse(editor.DeleteStringCommand.CanExecute(clicked));
    }

    private static void AssertRowMenusAndSearchKeepTheirTargets()
    {
        using var editor = new TLKEditorExportLoader { CurrentLoadedFile = "ContextMenuTest_INT.tlk" };
        var first = new TLKStringRef(100, "alpha first line");
        var clicked = new TLKStringRef(200, "alpha second line");
        editor.LoadedStrings = [first, clicked];
        editor.CleanedStrings.AddRange(editor.LoadedStrings);
        var grid = (DataGrid)editor.FindName("DisplayedString_ListBox");
        var window = new Window
        {
            Content = editor, Width = 1000, Height = 600,
            ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000
        };
        try
        {
            window.Show();
            FlushDispatcher();
            grid.UpdateLayout();
            var clickedRow = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(clicked);
            var clickedText = FindVisualDescendants<TextBox>(clickedRow)
                .Single(textBox => Equals(textBox.Tag, "TextColumnEditor"));
            grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[0]);
            grid.SelectedItem = first;
            clickedText.Select(6, 6);
            clickedText.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent
            });

            Assert.AreSame(clicked, grid.SelectedItem, "Right-clicking an unselected string must select that row.");
            Assert.AreSame(grid.Columns[1], grid.CurrentCell.Column);
            Assert.AreEqual(6, clickedText.SelectionStart);
            Assert.AreEqual(6, clickedText.SelectionLength, "Selecting the row must preserve inline text selection.");

            grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[1]);
            grid.SelectedItem = first;
            editor.FindText = "alpha";
            editor.FindNextCommand.Execute(null);
            Assert.AreSame(first, grid.CurrentCell.Item);
            editor.FindNextCommand.Execute(null);
            Assert.AreSame(clicked, grid.CurrentCell.Item, "Find Next must advance beyond the selected match.");
            editor.ReplaceText = "changed";
            editor.ReplaceCommand.Execute(null);
            Assert.AreEqual("alpha first line", first.Data);
            Assert.AreEqual("changed second line", clicked.Data);

            // The menu remains associated with the string even if grid selection changes before the action runs.
            grid.CurrentCell = new DataGridCellInfo(first, grid.Columns[0]);
            grid.SelectedItem = first;
            clickedText.ContextMenu.PlacementTarget = clickedText;
            MenuItem delete = clickedText.ContextMenu.Items.OfType<MenuItem>()
                .Single(item => Equals(item.Header, "Delete String"));
            delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.HasCount(1, editor.LoadedStrings);
            Assert.AreSame(first, editor.LoadedStrings[0]);
        }
        finally
        {
            window.Close();
        }
    }

    private static void AssertTabLifecycleAndStreamIsolation()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"TLKEditorLifecycle_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string fileA = Path.Combine(directory, "TabA_INT.tlk");
            string fileB = Path.Combine(directory, "TabB_INT.tlk");
            HuffmanCompression.SaveToTlkFile(fileA, [new TLKStringRef(100, "Alpha"), new TLKStringRef(-10, null, -1)]);
            HuffmanCompression.SaveToTlkFile(fileB, [new TLKStringRef(200, "Beta")]);

            using var editor = new TLKEditorExportLoader();
            Assert.IsTrue(editor.CanLoadFileExtension(".tlk"));
            Assert.IsTrue(editor.CanLoadFileExtension(".TLK"));
            Assert.IsFalse(editor.CanLoadFileExtension(".pcc"));
            Assert.IsFalse(editor.CanLoadFileExtension(".upk"));

            // Opening a second file must NOT clear the active tab's modified flag.
            editor.LoadFile(fileA);
            editor.LoadedStrings[0].Data = "Alpha edited";
            editor.FileModified = true;
            editor.ActiveTab.IsModified = true;
            var tabA = editor.ActiveTab;

            editor.LoadFile(fileB);
            Assert.AreNotSame(tabA, editor.ActiveTab);
            Assert.IsTrue(tabA.IsModified, "Loading a second tab must preserve the previous tab's modified state.");

            // Loading from an SFAR stream must NOT overwrite the active tab's TalkFile or LoadedStrings.
            var tabB = editor.ActiveTab;
            var originalTabBStrings = tabB.LoadedStrings;
            using var stream = HuffmanCompression.SaveToTlkStream([new TLKStringRef(300, "Stream line")]);
            stream.Position = 0;
            editor.LoadFileFromStream(stream, "SFAR_INT.tlk");
            Assert.IsNull(editor.ActiveTab);
            Assert.AreSame(originalTabBStrings, tabB.LoadedStrings);
            Assert.AreEqual("Beta", tabB.LoadedStrings.Single(x => x.StringID == 200).Data);
            Assert.AreEqual("Stream line", editor.LoadedStrings.Single(x => x.StringID == 300).Data);

            // Saving a TLK containing negative placeholder entries must succeed cleanly.
            editor.ActiveTab = tabA;
            editor.Save();
            Assert.IsFalse(editor.FileModified);
            Assert.AreEqual("Alpha edited", new ME2ME3TalkFile(fileA).StringRefs.Single(x => x.StringID == 100).Data);

            // Saving a TLK where every string is empty (e.g. after Add String Range or clearing text)
            // must write a valid root Huffman node and reload cleanly in TLK Editor.
            editor.ActiveTab = tabB;
            editor.LoadedStrings[0].Data = "";
            editor.LoadedStrings.Add(new TLKStringRef(201, "", 1));
            editor.FileModified = true;
            editor.Save();
            Assert.IsFalse(editor.FileModified);
            Assert.HasCount(2, editor.LoadedStrings);
            Assert.AreEqual("", editor.LoadedStrings.Single(x => x.StringID == 200).Data);
            Assert.AreEqual("", editor.LoadedStrings.Single(x => x.StringID == 201).Data);
            var reloadedAllEmpty = new ME2ME3TalkFile(fileB);
            Assert.AreEqual("", reloadedAllEmpty.FindDataById(200, noQuotes: true));
            Assert.AreEqual("", reloadedAllEmpty.FindDataById(201, noQuotes: true));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertFindReplaceEdgeCasesAndPerformance()
    {
        using var editor = new TLKEditorExportLoader { CurrentLoadedFile = "FindReplaceTest_INT.tlk" };
        var row1 = new TLKStringRef(100, "foo bar foo");
        var row2 = new TLKStringRef(200, "foofoo");
        var row3 = new TLKStringRef(300, "credits earned");
        var dup1 = new TLKStringRef(400, "identical line");
        var dup2 = new TLKStringRef(400, "identical line");
        editor.LoadedStrings = [row1, row2, row3, dup1, dup2];
        editor.CleanedStrings.AddRange(editor.LoadedStrings);
        var grid = (DataGrid)editor.FindName("DisplayedString_ListBox");
        grid.CurrentCell = new DataGridCellInfo(row1, grid.Columns[1]);
        grid.SelectedItem = row1;

        // ReplaceAll with non-regex mode must treat $ tokens literally.
        editor.FindUseRegex = false;
        editor.FindText = "credits";
        editor.ReplaceText = "$100 $& $$";
        editor.ReplaceAllCommand.Execute(null);
        Assert.AreEqual("$100 $& $$ earned", row3.Data);

        // ReplaceCurrent with replacement containing the search term must advance past the replacement.
        grid.CurrentCell = new DataGridCellInfo(row1, grid.Columns[1]);
        grid.SelectedItem = row1;
        editor.FindText = "foo";
        editor.ReplaceText = "my foo";
        editor.FindNextCommand.Execute(null);
        editor.ReplaceCommand.Execute(null);
        Assert.AreEqual("my foo bar foo", row1.Data);
        editor.FindNextCommand.Execute(null);
        editor.ReplaceCommand.Execute(null);
        Assert.AreEqual("my foo bar my foo", row1.Data);

        // ReplaceCurrent with empty replacement must not skip adjacent matches.
        editor.ReplaceText = "";
        editor.FindNextCommand.Execute(null);
        editor.ReplaceCommand.Execute(null);
        Assert.AreEqual("foo", row2.Data);
        editor.FindNextCommand.Execute(null);
        editor.ReplaceCommand.Execute(null);
        Assert.AreEqual("", row2.Data);

        // ReplaceCurrent after text was shortened below match.StartIndex must not throw.
        row1.Data = "abcdefghij target";
        grid.CurrentCell = new DataGridCellInfo(row1, grid.Columns[1]);
        grid.SelectedItem = row1;
        editor.FindText = "target";
        editor.ReplaceText = "done";
        editor.FindNextCommand.Execute(null);
        row1.Data = "short";
        editor.ReplaceCommand.Execute(null);
        Assert.AreEqual("short", row1.Data);

        // Zero-length regex in ReplaceAll must skip zero-length matches consistently with Find.
        editor.FindUseRegex = true;
        editor.FindText = "z*";
        editor.ReplaceText = "X";
        editor.ReplaceAllCommand.Execute(null);
        Assert.AreEqual("short", row1.Data);
        editor.FindUseRegex = false;

        // FindPrevious must step backward cleanly across duplicate-value rows.
        grid.CurrentCell = new DataGridCellInfo(dup2, grid.Columns[1]);
        grid.SelectedItem = dup2;
        editor.FindText = "identical";
        editor.FindNextCommand.Execute(null);
        Assert.AreSame(dup2, grid.CurrentCell.Item);
        editor.FindPreviousCommand.Execute(null);
        Assert.AreSame(dup1, grid.CurrentCell.Item);

        // Performance check on 50,000 strings: FindNext + FindPrevious + ReplaceAll.
        var bulk = new List<TLKStringRef>(50000);
        for (int i = 1; i <= 50000; i++)
        {
            bulk.Add(new TLKStringRef(i, i % 1000 == 0 ? $"Special needle line {i}" : $"Regular dialogue string number {i}"));
        }

        editor.LoadedStrings = bulk;
        editor.CleanedStrings.ReplaceAll(bulk);
        grid.CurrentCell = new DataGridCellInfo(bulk[0], grid.Columns[1]);
        grid.SelectedItem = bulk[0];
        var sw = Stopwatch.StartNew();
        editor.FindText = "needle";
        for (int step = 0; step < 25; step++)
        {
            editor.FindNextCommand.Execute(null);
        }
        editor.FindPreviousCommand.Execute(null);
        editor.ReplaceText = "replaced";
        editor.ReplaceAllCommand.Execute(null);
        sw.Stop();
        Assert.IsLessThan(5000, sw.ElapsedMilliseconds, $"50k search/replace took too long: {sw.ElapsedMilliseconds}ms");
        Assert.AreEqual("Special replaced line 1000", bulk[999].Data);
    }

    private static void AssertIdEditAndRangeDialogEdgeCases()
    {
        // Male/female duplicate ID row must not fail validation when left unchanged.
        using var editor = new TLKEditorExportLoader { CurrentLoadedFile = "IdTest_INT.tlk" };
        var male = new TLKStringRef(500, "Male");
        var female = new TLKStringRef(500, "Female");
        editor.LoadedStrings = [male, female];
        editor.CleanedStrings.AddRange(editor.LoadedStrings);

        var idBox = new TextBox { Name = "IdColumnEditor", DataContext = male, Text = "500" };
        var commitMethod = typeof(TLKEditorExportLoader).GetMethod("CommitStringIdEdit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool committed = (bool)commitMethod.Invoke(editor, [idBox])!;
        Assert.IsTrue(committed);
        Assert.IsFalse(editor.FileModified);
        Assert.AreEqual(500, male.StringID);

        // AddStringRangeDialog must reject int-overflow ranges and non-positive IDs cleanly.
        var dialog = new AddStringRangeDialog([100]);
        var validateRange = typeof(AddStringRangeDialog).GetMethod("ValidateRange", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsNotNull(validateRange.Invoke(dialog, [0, 5, new HashSet<int>()]));
        Assert.IsNotNull(validateRange.Invoke(dialog, [-5, 5, new HashSet<int>()]));
        Assert.IsNotNull(validateRange.Invoke(dialog, [1, int.MaxValue, new HashSet<int>()]));
        Assert.IsNull(validateRange.Invoke(dialog, [int.MaxValue - 2, int.MaxValue, new HashSet<int>()]));
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }
            foreach (T descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void FlushDispatcher() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
