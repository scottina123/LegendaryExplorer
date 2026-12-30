using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xaml.Behaviors;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class PackageSearchNavigationTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void SearchAndGotoSelectAndRevealEntriesAfterManualSelection()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PackageEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        SyntaxInfo.LoadFromSettings();

        var settingsLoaded = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = settingsLoaded.GetValue(null);
        bool previousLiveFiltering = Settings.PackageEditor_LiveFiltering;
        settingsLoaded.SetValue(null, false);
        Settings.PackageEditor_LiveFiltering = false;

        using var package = MEPackageHandler.CreateMemoryEmptyPackage("SearchNavigation.pcc", MEGame.LE3);
        var parent = package.CreateExport("Parent", "Package", indexed: false);
        var exports = Enumerable.Range(0, 200).Select(index =>
        {
            var export = package.CreateExport($"Entry{index}", "Object", parent, indexed: false);
            export.WriteProperties(new PropertyCollection());
            return export;
        }).ToArray();
        exports[^1].ObjectName = new NameReference("Target", 13);

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000,
            Width = 1000, Height = 700
        };
        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "SearchNavigation") { IsExpanded = true, PackageRef = package };
            var parentNode = new TreeViewEntry(parent) { Parent = root };
            root.Sublinks.Add(parentNode);
            foreach (var export in exports)
                parentNode.Sublinks.Add(new TreeViewEntry(export) { Parent = parentNode });
            foreach (var import in package.Imports)
                root.Sublinks.Add(new TreeViewEntry(import) { Parent = root });
            window.AllTreeViewNodesX.Add(root);
            typeof(PackageEditorWindow).GetMethod("RefreshView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            var behavior = Interaction.GetBehaviors(tree).OfType<NodeTreeSelectionBehavior>().Single();
            var search = (WatermarkTextBox)window.FindName("Search_TextBox");
            var objectIndex = (WatermarkTextBox)window.FindName("ObjectUiIndex_TextBox");
            var gotoIndex = (WatermarkTextBox)window.FindName("Goto_TextBox");
            Settle();

            var rootContainer = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromItem(root);
            var parentContainer = (TreeViewItem)rootContainer.ItemContainerGenerator.ContainerFromItem(parentNode);
            parentContainer.IsSelected = true;
            Settle();
            Assert.AreSame(parentNode, window.SelectedItem, "Manual tree selection must update the editor after startup reloads the window template.");
            Assert.IsTrue(BindingOperations.IsDataBound(behavior, NodeTreeSelectionBehavior.SelectedItemProperty));

            search.Text = "Target";
            Search();
            AssertSelection(exports[^1], "Object-name search must select and reveal an off-screen export.");
            Assert.IsTrue(parentNode.IsExpanded, "Search must expand the matching export's ancestors.");

            Assert.IsTrue(window.GoToNumber(parent.UIndex));
            Settle();
            parentNode.IsExpanded = false;
            search.Clear();
            objectIndex.Text = "13";
            Search();
            AssertSelection(exports[^1], "Object-index search must navigate to the matching export.");

            objectIndex.Clear();
            gotoIndex.Text = exports[0].UIndex.ToString();
            typeof(PackageEditorWindow).GetMethod("GotoButton_Clicked", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [null, null]);
            Settle();
            AssertSelection(exports[0], "The UIndex toolbar must navigate to the requested export.");

            Assert.IsTrue(window.GoToNumber(exports[10].UIndex));
            Assert.IsTrue(window.GoToNumber(exports[^1].UIndex));
            Settle();
            AssertSelection(exports[^1], "Rapid navigation must reveal the latest selection.");

            // A temporary unload must not permanently disable the behavior.
            tree.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert.IsTrue(window.GoToNumber(package.Imports[0].UIndex));
            tree.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Settle();
            AssertSelection(package.Imports[0], "Navigation requested while unloaded must resume after the tree reloads.");

            Assert.IsTrue(BindingOperations.IsDataBound(behavior, NodeTreeSelectionBehavior.SelectedItemProperty),
                "Navigation must preserve the editor's selection binding.");
        }
        finally
        {
            window.Close();
            Settings.PackageEditor_LiveFiltering = previousLiveFiltering;
            settingsLoaded.SetValue(null, previousLoaded);
        }

        void Search()
        {
            Pump((Task)typeof(PackageEditorWindow).GetMethod("SearchAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [false])!);
            Settle();
        }

        void AssertSelection(IEntry entry, string message)
        {
            Assert.AreSame(entry, window.SelectedItem?.Entry, message);
            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            Assert.AreSame(window.SelectedItem, tree.SelectedItem, message);
            Assert.IsTrue(window.SelectedItem.IsSelected, message);
            Assert.IsTrue(window.GetSelected(out int index));
            Assert.AreEqual(entry.UIndex, index);

            var ancestors = new Stack<TreeViewEntry>();
            for (var node = window.SelectedItem; node is not null; node = node.Parent)
                ancestors.Push(node);
            ItemsControl container = tree;
            foreach (var node in ancestors)
            {
                container = container.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem;
                Assert.IsNotNull(container, "Navigation must realize the selected entry's container.");
            }
            var position = container.TranslatePoint(new Point(), tree);
            Assert.IsTrue(position.Y >= 0 && position.Y < tree.ActualHeight,
                "Navigation must scroll the entry into the visible viewport.");
            if (entry is ExportEntry export)
                Assert.AreSame(export, ((InterpreterExportLoader)window.FindName("InterpreterTab_Interpreter")).CurrentLoadedExport,
                    "Navigation must load the requested export in the properties pane.");
        }

        void Settle()
        {
            Pump(Task.Delay(250));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    private static void Pump(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }

    [TestMethod]
    public void MatchesObjectNameHandlesBaseNamesAndNumericSuffixes()
    {
        var unnumbered = new NameReference("BioEvtSysTrackProp", 0);
        var numbered = new NameReference("BioEvtSysTrackProp", 5); // Instanced: BioEvtSysTrackProp_4

        Assert.IsFalse(PackageEditorWindow.SearchTermMayMatchNumericSuffix("trackprop"));
        Assert.IsTrue(PackageEditorWindow.SearchTermMayMatchNumericSuffix("prop_4"));
        Assert.IsTrue(PackageEditorWindow.SearchTermMayMatchNumericSuffix("4"));

        Assert.IsTrue(PackageEditorWindow.MatchesObjectName(unnumbered, "trackprop", false));
        Assert.IsTrue(PackageEditorWindow.MatchesObjectName(numbered, "TRACKPROP", false));
        Assert.IsTrue(PackageEditorWindow.MatchesObjectName(numbered, "prop_4", true));
        Assert.IsTrue(PackageEditorWindow.MatchesObjectName(numbered, "_4", true));
        Assert.IsFalse(PackageEditorWindow.MatchesObjectName(numbered, "_5", true));
        Assert.IsFalse(PackageEditorWindow.MatchesObjectName(unnumbered, "_0", true));
        Assert.IsFalse(PackageEditorWindow.MatchesObjectName(default, "anything", false));
    }

    [STATestMethod]
    public void SearchRevealsAlreadySelectedExpandedAndLiveFilteredEntriesInVirtualizedTree()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PackageEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        SyntaxInfo.LoadFromSettings();

        var settingsLoaded = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = settingsLoaded.GetValue(null);
        bool previousLiveFiltering = Settings.PackageEditor_LiveFiltering;
        bool previousSubText = Settings.PackageEditor_ShowTreeEntrySubText;
        settingsLoaded.SetValue(null, false);
        Settings.PackageEditor_LiveFiltering = false;
        Settings.PackageEditor_ShowTreeEntrySubText = true;

        using var package = MEPackageHandler.CreateMemoryEmptyPackage("VirtualizedSearchReveal.pcc", MEGame.LE3);
        var world = package.CreateExport("TheWorld", "World", indexed: false);
        var level = package.CreateExport("PersistentLevel", "Level", world, indexed: false);
        var root = new TreeViewEntry(null, "VirtualizedSearchReveal") { IsExpanded = true, PackageRef = package };
        var worldNode = new TreeViewEntry(world) { Parent = root };
        var levelNode = new TreeViewEntry(level) { Parent = worldNode };
        root.Sublinks.Add(worldNode);
        worldNode.Sublinks.Add(levelNode);

        // Add hundreds of variable-height siblings before Main_Sequence so virtualization is exercised.
        const int LeadingSiblings = 600;
        for (int i = 0; i < LeadingSiblings; i++)
        {
            var exp = package.CreateExport("StaticMeshActor", "StaticMeshActor", level, indexed: true);
            if (i % 2 == 0)
                exp.WriteProperty(new NameProperty($"LongTagNameForTestingVariableRowHeight_{i}", "Tag"));
            else
                exp.WriteProperties(new PropertyCollection());
            levelNode.Sublinks.Add(new TreeViewEntry(exp) { Parent = levelNode });
        }

        var mainSeq = package.CreateExport("Main_Sequence", "Sequence", level, indexed: false);
        mainSeq.WriteProperties(new PropertyCollection());
        var mainSeqNode = new TreeViewEntry(mainSeq) { Parent = levelNode };
        levelNode.Sublinks.Add(mainSeqNode);

        TreeViewEntry target1Node = null;
        TreeViewEntry target2Node = null;
        for (int i = 0; i < 60; i++)
        {
            var interp = package.CreateExport("SeqAct_Interp", "SeqAct_Interp", mainSeq, indexed: true);
            interp.WriteProperty(new StrProperty($"Long ObjName for SeqAct_Interp {i} wrapping onto multiple lines in the tree", "ObjName"));
            var interpNode = new TreeViewEntry(interp) { Parent = mainSeqNode };
            mainSeqNode.Sublinks.Add(interpNode);

            var data = package.CreateExport("InterpData", "InterpData", interp, indexed: true);
            data.WriteProperty(new StrProperty($"InterpData_{i} description text that also wraps across multiple lines", "ObjName"));
            var dataNode = new TreeViewEntry(data) { Parent = interpNode };
            interpNode.Sublinks.Add(dataNode);

            for (int g = 0; g < 6; g++)
            {
                var grp = package.CreateExport("InterpGroup", "InterpGroup", data, indexed: true);
                grp.WriteProperty(new NameProperty($"Group_{i}_{g}_LongActorName", "GroupName"));
                var grpNode = new TreeViewEntry(grp) { Parent = dataNode };
                dataNode.Sublinks.Add(grpNode);

                for (int t = 0; t < 4; t++)
                {
                    bool isTarget = (i == 40 && g == 4 && t == 3) || (i == 55 && g == 5 && t == 3);
                    var track = package.CreateExport(isTarget ? "BioEvtSysTrackProp" : "InterpTrackMove", "Object", grp, indexed: true);
                    track.WriteProperties(new PropertyCollection());
                    var trackNode = new TreeViewEntry(track) { Parent = grpNode };
                    grpNode.Sublinks.Add(trackNode);
                    if (i == 40 && g == 4 && t == 3) target1Node = trackNode;
                    if (i == 55 && g == 5 && t == 3) target2Node = trackNode;
                }
            }
        }

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000,
            Width = 1000, Height = 700
        };
        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            window.AllTreeViewNodesX.Add(root);
            typeof(PackageEditorWindow).GetMethod("RefreshView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            var search = (WatermarkTextBox)window.FindName("Search_TextBox");
            Settle();
            var scrollViewer = FindVisualChild<ScrollViewer>(tree);
            Assert.IsNotNull(scrollViewer);

            // 1. Deep search into collapsed branches reveals the header inside the viewport.
            search.Text = "trackprop";
            RunSearch();
            AssertHeaderInViewport(target1Node, "Deep object search must select and scroll target1 into view.");

            // 2. Next match search reveals target2 inside the viewport.
            RunSearch();
            AssertHeaderInViewport(target2Node, "Search next must select and scroll target2 into view.");

            // 3. Searching an expanded parent whose subtree exceeds viewport height reveals its header.
            var interpDataTarget = target2Node.Parent.Parent;
            interpDataTarget.IsExpanded = true;
            foreach (var group in interpDataTarget.Sublinks) group.IsExpanded = true;
            Settle();
            Assert.IsTrue(window.GoToNumber(target2Node.Entry.UIndex));
            Settle();
            search.Text = interpDataTarget.Entry.ObjectName.Instanced;
            RunSearch();
            AssertHeaderInViewport(interpDataTarget, "Searching an expanded node whose children are visible must bring its header into view.");

            // 4. Re-searching a single match after scrolling away must still scroll it back into view.
            search.Text = "Main_Sequence";
            RunSearch();
            AssertHeaderInViewport(mainSeqNode, "Initial single-match search must reveal Main_Sequence.");
            scrollViewer.ScrollToTop();
            Settle();
            RunSearch();
            AssertHeaderInViewport(mainSeqNode, "Re-searching an already-selected node after scrolling away must reveal it again.");

            // 5. GoToNumber on an already-selected node after scrolling away must also reveal it.
            scrollViewer.ScrollToTop();
            Settle();
            Assert.IsTrue(window.GoToNumber(mainSeqNode.Entry.UIndex));
            Settle();
            AssertHeaderInViewport(mainSeqNode, "GoToNumber on an already-selected node after scrolling away must reveal it.");

            // 6. Live filtering must filter bound VisibleSublinks without realizing hidden containers,
            //    and pressing Enter before the debounce expires must keep the selection visible.
            Settings.PackageEditor_LiveFiltering = true;
            search.Clear();
            Pump(window.UpdateLiveFilterAsync(debounce: false));
            Assert.IsTrue(window.GoToNumber(levelNode.Sublinks[0].Entry.UIndex));
            Settle();

            search.Text = "trackprop"; // starts debounced live filter
            RunSearch(); // flushes pending live filter immediately
            Pump(Task.Delay(350)); // allow any debounce window to elapse
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            AssertHeaderInViewport(window.SelectedItem, "Searching immediately after typing with live filtering on must keep the matched entry visible.");

            Assert.AreEqual(1, levelNode.VisibleSublinks.Count,
                "Live filtering must expose only visible children via VisibleSublinks so hidden siblings stay unallocated.");
            var levelTvi = GetContainer(levelNode);
            Assert.AreEqual(1, levelTvi.Items.Count, "Virtualized TreeViewItem must bind to VisibleSublinks.");

            // Disabling live filtering restores VisibleSublinks to Sublinks cleanly.
            Settings.PackageEditor_LiveFiltering = false;
            Pump(window.UpdateLiveFilterAsync(debounce: false));
            Settle();
            Assert.AreSame(levelNode.Sublinks, levelNode.VisibleSublinks,
                "Clearing live filtering must restore direct binding to Sublinks.");
        }
        finally
        {
            window.Close();
            Settings.PackageEditor_LiveFiltering = previousLiveFiltering;
            Settings.PackageEditor_ShowTreeEntrySubText = previousSubText;
            settingsLoaded.SetValue(null, previousLoaded);
        }

        void RunSearch()
        {
            Pump((Task)typeof(PackageEditorWindow).GetMethod("SearchAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [false])!);
            Settle();
        }

        TreeViewItem GetContainer(TreeViewEntry target)
        {
            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            var ancestors = new Stack<TreeViewEntry>();
            for (var n = target; n is not null; n = n.Parent)
                ancestors.Push(n);
            ItemsControl current = tree;
            foreach (var n in ancestors)
            {
                current = current.ItemContainerGenerator.ContainerFromItem(n) as TreeViewItem;
                Assert.IsNotNull(current, $"Container must be realized for '{n.DisplayName}'.");
            }
            return (TreeViewItem)current;
        }

        void AssertHeaderInViewport(TreeViewEntry expected, string message)
        {
            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            Assert.AreSame(expected, window.SelectedItem, message);
            Assert.AreSame(expected, tree.SelectedItem, message);
            Assert.IsTrue(expected.IsSelected, message);

            var tvi = GetContainer(expected);
            var header = tvi.Template?.FindName("PART_Header", tvi) as FrameworkElement ?? tvi;
            var scrollViewer = FindVisualChild<ScrollViewer>(tree);
            var viewport = scrollViewer?.Template?.FindName("PART_ScrollContentPresenter", scrollViewer) as FrameworkElement
                ?? (FrameworkElement)scrollViewer ?? tree;
            var topLeft = header.TranslatePoint(new Point(0, 0), viewport);
            Assert.IsTrue(topLeft.Y >= -0.5 && topLeft.Y + header.ActualHeight <= viewport.ActualHeight + 0.5,
                $"{message} (header Y={topLeft.Y:F1}, headerH={header.ActualHeight:F1}, viewportH={viewport.ActualHeight:F1})");
        }

        void Settle()
        {
            Pump(Task.Delay(250));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0, count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T match) return match;
                if (FindVisualChild<T>(child) is { } desc) return desc;
            }
            return null;
        }
    }
}
