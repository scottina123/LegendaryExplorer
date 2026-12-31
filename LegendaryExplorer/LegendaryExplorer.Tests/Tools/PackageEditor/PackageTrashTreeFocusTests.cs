using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class PackageTrashTreeFocusTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void TrashingInTreeViewDoesNotMoveFocusOrViewportToTrashObject()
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
        var syncContextProp = typeof(LegendaryExplorerCoreLib).GetProperty(nameof(LegendaryExplorerCoreLib.SYNCHRONIZATION_CONTEXT))!;
        object previousSyncContext = syncContextProp.GetValue(null);
        var previousThreadSyncContext = System.Threading.SynchronizationContext.Current;
        settingsLoaded.SetValue(null, false);
        Settings.PackageEditor_LiveFiltering = false;
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        syncContextProp.SetValue(null, TaskScheduler.FromCurrentSynchronizationContext());

        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TrashTreeFocus.pcc", MEGame.LE3);
        var world = package.CreateExport("WorldPackage", "Package", indexed: false);
        world.WriteProperties(new PropertyCollection());
        var level = package.CreateExport("SubPackage", "Package", world, indexed: false);
        level.WriteProperties(new PropertyCollection());

        var levelEntries = Enumerable.Range(0, 160).Select(index =>
        {
            var export = package.CreateExport($"Actor_{index}", "Object", level, indexed: false);
            export.WriteProperties(new PropertyCollection());
            return export;
        }).ToArray();

        var topPkgA = package.CreateExport("TopPackageA", "Package", indexed: false);
        topPkgA.WriteProperties(new PropertyCollection());
        var topPkgB = package.CreateExport("TopPackageB", "Package", indexed: false);
        topPkgB.WriteProperties(new PropertyCollection());
        var parentWithChildren = package.CreateExport("ContainerPkg", "Package", indexed: false);
        parentWithChildren.WriteProperties(new PropertyCollection());
        var childA = package.CreateExport("ChildA", "Object", parentWithChildren, indexed: false);
        childA.WriteProperties(new PropertyCollection());
        var childB = package.CreateExport("ChildB", "Object", parentWithChildren, indexed: false);
        childB.WriteProperties(new PropertyCollection());

        // Seed an existing ME3ExplorerTrashPackage right after topPkgB / ContainerPkg so sibling selection would hit it.
        var trashSeed = package.CreateExport("TrashSeed", "Object", indexed: false);
        trashSeed.WriteProperties(new PropertyCollection());
        // Add a trailing export after trashSeed so trashSeed becomes ME3ExplorerTrashPackage instead of being stripped as trailing trash.
        var trailingExport = package.CreateExport("TrailingExport", "Object", level, indexed: false);
        trailingExport.WriteProperties(new PropertyCollection());
        EntryPruner.TrashEntries(package, [trashSeed]);
        Assert.AreEqual(UnrealPackageFile.TrashPackageName, trashSeed.ObjectName.Name);

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000,
            Width = 1000, Height = 700
        };
        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "TrashTreeFocus") { IsExpanded = true, PackageRef = package };
            var nodesByUIndex = package.Exports.Cast<IEntry>().Concat(package.Imports)
                .ToDictionary(entry => entry.UIndex, entry => new TreeViewEntry(entry));
            nodesByUIndex[0] = root;
            foreach (var node in nodesByUIndex.Values.Where(n => n.Entry is not null))
            {
                node.Parent = nodesByUIndex[node.Entry.idxLink];
                node.Parent.Sublinks.Add(node);
            }
            foreach (var node in nodesByUIndex.Values)
            {
                node.SortChildren(preserveSelection: false);
            }

            nodesByUIndex[world.UIndex].IsExpanded = true;
            nodesByUIndex[level.UIndex].IsExpanded = true;
            nodesByUIndex[parentWithChildren.UIndex].IsExpanded = true;
            window.AllTreeViewNodesX.Add(root);
            typeof(PackageEditorWindow).GetMethod("RefreshView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);

            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            var trashMethod = typeof(PackageEditorWindow).GetMethod("TrashEntryAndChildren", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Settle();

            var scrollViewer = FindVisualChild<ScrollViewer>(tree);
            Assert.IsNotNull(scrollViewer, "TreeView must have a ScrollViewer.");
            var trashPackageNode = nodesByUIndex[trashSeed.UIndex];
            Assert.IsFalse(trashPackageNode.IsExpanded);

            // 1. Trashing an unselected row via sourceNode (inline trash button) must not change selection or scroll viewport.
            Assert.IsTrue(window.GoToNumber(levelEntries[0].UIndex));
            Settle();
            scrollViewer.ScrollToVerticalOffset(80);
            Settle();
            double offsetBeforeUnselectedTrash = scrollViewer.VerticalOffset;
            Assert.IsTrue(offsetBeforeUnselectedTrash > 10, "Viewport should be scrolled down away from Entry 0.");

            trashMethod.Invoke(window, [true, nodesByUIndex[levelEntries[90].UIndex], false]);
            Settle();
            window.HandleUpdate([
                new PackageUpdate(PackageChange.ExportHeader, levelEntries[90].UIndex),
                new PackageUpdate(PackageChange.ExportData, levelEntries[90].UIndex)
            ]);
            Settle();

            Assert.IsTrue(levelEntries[90].IsTrash(), "Target entry must be trashed.");
            Assert.AreSame(levelEntries[0], window.SelectedItem?.Entry,
                "Trashing an unrelated row must keep the current selection untouched.");
            Assert.IsFalse(trashPackageNode.IsExpanded, "Trash package must not expand when trashing.");
            Assert.AreEqual(offsetBeforeUnselectedTrash, scrollViewer.VerticalOffset, 1.0,
                "Trashing an unrelated row must not move the viewport.");

            // 2. Trashing a selected entry deep in a scrolled branch must keep the viewport steady and never focus trash.
            Assert.IsTrue(window.GoToNumber(levelEntries[100].UIndex));
            Settle();
            double offsetBeforeSelectedTrash = scrollViewer.VerticalOffset;
            trashMethod.Invoke(window, [true, null, false]);
            Settle();
            window.HandleUpdate([
                new PackageUpdate(PackageChange.ExportHeader, levelEntries[100].UIndex),
                new PackageUpdate(PackageChange.ExportData, levelEntries[100].UIndex)
            ]);
            Settle();

            Assert.IsTrue(levelEntries[100].IsTrash());
            Assert.AreSame(levelEntries[101], window.SelectedItem?.Entry,
                "Trashing the selected entry should advance in place to the next non-trash sibling.");
            Assert.IsFalse(trashPackageNode.IsExpanded, "Trash package must remain collapsed.");
            Assert.AreEqual(offsetBeforeSelectedTrash, scrollViewer.VerticalOffset, 1.0,
                "Trashing the selected entry must not scroll the viewport.");

            // 2b. Rapid consecutive trashes (before HandleUpdate runs) must not pick the just-trashed item.
            Assert.IsTrue(window.GoToNumber(levelEntries[159].UIndex));
            Settle();
            double offsetBeforeRapidTrash = scrollViewer.VerticalOffset;
            trashMethod.Invoke(window, [true, null, false]);
            Settle();
            Assert.IsTrue(levelEntries[159].IsTrash());
            Assert.AreSame(trailingExport, window.SelectedItem?.Entry);
            // Trash entry 158 without invoking HandleUpdate first; entry 159 must already be removed from level's Sublinks.
            Assert.IsTrue(window.GoToNumber(levelEntries[158].UIndex));
            Settle();
            trashMethod.Invoke(window, [true, null, false]);
            Settle();
            Assert.IsTrue(levelEntries[158].IsTrash());
            Assert.AreSame(trailingExport, window.SelectedItem?.Entry,
                "Rapid trash must not select an already-trashed sibling before delayed HandleUpdate arrives.");
            Assert.IsFalse(trashPackageNode.IsExpanded);
            window.HandleUpdate([
                new PackageUpdate(PackageChange.ExportHeader, levelEntries[159].UIndex),
                new PackageUpdate(PackageChange.ExportHeader, levelEntries[158].UIndex)
            ]);
            Settle();
            Assert.IsFalse(trashPackageNode.IsExpanded);
            Assert.IsTrue(Math.Abs(scrollViewer.VerticalOffset - offsetBeforeRapidTrash) <= 2.0);

            // 3. Trashing a top-level entry directly adjacent to ME3ExplorerTrashPackage must NOT select ME3ExplorerTrashPackage.
            // Place topPkgB right before ME3ExplorerTrashPackage by trashing parentWithChildren first? No, test ContainerPkg directly!
            Assert.IsTrue(window.GoToNumber(parentWithChildren.UIndex));
            Settle();
            // First test Shift-trash children while a child is selected: must NOT follow child into ME3ExplorerTrashPackage!
            Assert.IsTrue(window.GoToNumber(childA.UIndex));
            Settle();
            trashMethod.Invoke(window, [false, nodesByUIndex[parentWithChildren.UIndex], false]);
            Settle();
            window.HandleUpdate([
                new PackageUpdate(PackageChange.ExportHeader, childA.UIndex),
                new PackageUpdate(PackageChange.ExportHeader, childB.UIndex)
            ]);
            Settle();

            Assert.IsTrue(childA.IsTrash());
            Assert.IsTrue(childB.IsTrash());
            Assert.AreSame(parentWithChildren, window.SelectedItem?.Entry,
                "Trashing children while a child is selected must not follow the trashed child into the trash package.");
            Assert.IsFalse(trashPackageNode.IsExpanded, "Trash package must not expand.");

            // Now parentWithChildren is directly before ME3ExplorerTrashPackage in root.Sublinks.
            int containerIdx = root.Sublinks.IndexOf(nodesByUIndex[parentWithChildren.UIndex]);
            Assert.AreSame(trashPackageNode, root.Sublinks[containerIdx + 1],
                "ContainerPkg should be immediately followed by ME3ExplorerTrashPackage.");
            trashMethod.Invoke(window, [true, null, false]);
            Settle();
            window.HandleUpdate([new PackageUpdate(PackageChange.ExportHeader, parentWithChildren.UIndex)]);
            Settle();

            Assert.IsTrue(parentWithChildren.IsTrash());
            Assert.AreSame(topPkgB, window.SelectedItem?.Entry,
                "Trashing an entry directly before ME3ExplorerTrashPackage must skip ME3ExplorerTrashPackage and select the previous non-trash sibling.");
            Assert.IsFalse(window.SelectedItem.Entry.IsTrash());
            Assert.IsFalse(trashPackageNode.IsExpanded);

            // 4. Trashing the trailing export (triggers RemoveTrailingTrash -> ExportRemove) must remove it in place without collapsing/resetting the tree.
            Assert.IsTrue(window.GoToNumber(trailingExport.UIndex));
            Settle();
            double offsetBeforeTrailingTrash = scrollViewer.VerticalOffset;
            int trailingUIndex = trailingExport.UIndex;
            trashMethod.Invoke(window, [true, null, false]);
            Settle();
            window.HandleUpdate([new PackageUpdate(PackageChange.ExportRemove, trailingUIndex)]);
            Settle();

            Assert.IsFalse(package.IsEntry(trailingUIndex), "Trailing trashed export should be removed from the package.");
            Assert.IsTrue(nodesByUIndex[level.UIndex].IsExpanded,
                "Removing trailing trash must not rebuild and collapse the tree.");
            Assert.AreSame(levelEntries[157], window.SelectedItem?.Entry,
                "Trashing the trailing export must keep selection on its surviving sibling.");
            double expectedOffsetAfterTrailingTrash = Math.Min(offsetBeforeTrailingTrash, scrollViewer.ScrollableHeight);
            Assert.AreEqual(expectedOffsetAfterTrailingTrash, scrollViewer.VerticalOffset, 1.0,
                $"Removing trailing trash must keep the viewport anchored instead of resetting to top. Before={offsetBeforeTrailingTrash}, After={scrollViewer.VerticalOffset}, ScrollableHeight={scrollViewer.ScrollableHeight}");

            // 5. External trash update for the currently selected entry must not expand or jump to ME3ExplorerTrashPackage.
            Assert.IsTrue(window.GoToNumber(levelEntries[50].UIndex));
            Settle();
            double offsetBeforeExternalTrash = scrollViewer.VerticalOffset;
            EntryPruner.TrashEntries(package, [levelEntries[50]]);
            window.HandleUpdate([
                new PackageUpdate(PackageChange.ExportHeader, levelEntries[50].UIndex),
                new PackageUpdate(PackageChange.ExportData, levelEntries[50].UIndex)
            ]);
            Settle();
            Assert.IsFalse(trashPackageNode.IsExpanded,
                "External trash update must not expand ME3ExplorerTrashPackage.");
            Assert.AreEqual(offsetBeforeExternalTrash, scrollViewer.VerticalOffset, 1.0,
                "External trash update must not jump the viewport to ME3ExplorerTrashPackage.");
        }
        finally
        {
            window.Close();
            syncContextProp.SetValue(null, previousSyncContext);
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousThreadSyncContext);
            Settings.PackageEditor_LiveFiltering = previousLiveFiltering;
            settingsLoaded.SetValue(null, previousLoaded);
        }

        void Settle()
        {
            Pump(Task.Delay(200));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    [STATestMethod]
    public void FirstTrashCreatingTrashPackageKeepsTrashCollapsedUnselectedAndViewportSteady()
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
        var syncContextProp = typeof(LegendaryExplorerCoreLib).GetProperty(nameof(LegendaryExplorerCoreLib.SYNCHRONIZATION_CONTEXT))!;
        object previousSyncContext = syncContextProp.GetValue(null);
        var previousThreadSyncContext = System.Threading.SynchronizationContext.Current;
        settingsLoaded.SetValue(null, false);
        Settings.PackageEditor_LiveFiltering = false;
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        syncContextProp.SetValue(null, TaskScheduler.FromCurrentSynchronizationContext());

        using var package = MEPackageHandler.CreateMemoryEmptyPackage("FirstTrash.pcc", MEGame.LE3);
        var branch = package.CreateExport("Branch", "Package", indexed: false);
        branch.WriteProperties(new PropertyCollection());
        var entries = Enumerable.Range(0, 120).Select(index =>
        {
            var export = package.CreateExport($"Item_{index}", "Object", branch, indexed: false);
            export.WriteProperties(new PropertyCollection());
            return export;
        }).ToArray();
        // Give Item_60 a child and expand it before trashing so it becomes ME3ExplorerTrashPackage.
        var nestedChild = package.CreateExport("NestedChild", "Object", entries[60], indexed: false);
        nestedChild.WriteProperties(new PropertyCollection());
        // Add a final non-trashed export so Item_60 / NestedChild are not stripped as trailing trash.
        var anchorEnd = package.CreateExport("AnchorEnd", "Object", branch, indexed: false);
        anchorEnd.WriteProperties(new PropertyCollection());

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000,
            Width = 1000, Height = 700
        };
        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "FirstTrash") { IsExpanded = true, PackageRef = package };
            var nodesByUIndex = package.Exports.Cast<IEntry>().Concat(package.Imports)
                .ToDictionary(entry => entry.UIndex, entry => new TreeViewEntry(entry));
            nodesByUIndex[0] = root;
            foreach (var node in nodesByUIndex.Values.Where(n => n.Entry is not null))
            {
                node.Parent = nodesByUIndex[node.Entry.idxLink];
                node.Parent.Sublinks.Add(node);
            }
            foreach (var node in nodesByUIndex.Values)
            {
                node.SortChildren(preserveSelection: false);
            }

            nodesByUIndex[branch.UIndex].IsExpanded = true;
            nodesByUIndex[entries[60].UIndex].IsExpanded = true;
            window.AllTreeViewNodesX.Add(root);
            typeof(PackageEditorWindow).GetMethod("RefreshView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);

            var tree = (TreeView)window.FindName("LeftSide_TreeView");
            var trashMethod = typeof(PackageEditorWindow).GetMethod("TrashEntryAndChildren", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Settle();

            var scrollViewer = FindVisualChild<ScrollViewer>(tree);
            Assert.IsNotNull(scrollViewer);

            Assert.IsTrue(window.GoToNumber(entries[60].UIndex));
            Settle();
            double offsetBefore = scrollViewer.VerticalOffset;

            trashMethod.Invoke(window, [true, null, false]);
            Settle();
            window.HandleUpdate([
                new PackageUpdate(PackageChange.ExportHeader, entries[60].UIndex),
                new PackageUpdate(PackageChange.ExportHeader, nestedChild.UIndex)
            ]);
            Settle();

            var trashPkg = package.FindExport(UnrealPackageFile.TrashPackageName);
            Assert.IsNotNull(trashPkg, "First non-trailing trash must create ME3ExplorerTrashPackage.");
            Assert.AreSame(entries[61], window.SelectedItem?.Entry,
                "Selection must stay in place on the next non-trash sibling, not jump to the newly created trash package.");
            Assert.IsFalse(nodesByUIndex[trashPkg.UIndex].IsExpanded,
                "Newly created ME3ExplorerTrashPackage must be collapsed even if the trashed export was previously expanded.");
            Assert.AreEqual(offsetBefore, scrollViewer.VerticalOffset, 1.0,
                "Creating ME3ExplorerTrashPackage must not scroll the tree viewport.");
        }
        finally
        {
            window.Close();
            syncContextProp.SetValue(null, previousSyncContext);
            System.Threading.SynchronizationContext.SetSynchronizationContext(previousThreadSyncContext);
            Settings.PackageEditor_LiveFiltering = previousLiveFiltering;
            settingsLoaded.SetValue(null, previousLoaded);
        }

        void Settle()
        {
            Pump(Task.Delay(200));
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

    private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is null) return null;
        for (int i = 0, count = VisualTreeHelper.GetChildrenCount(parent); i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } found) return found;
        }
        return null;
    }
}
