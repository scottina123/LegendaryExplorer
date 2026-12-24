using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Converters;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class PackageEditorReviewRegressionTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void EntryTreeHandlesInvalidIndicesAndCyclesSafely()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("EntryTreeSafety.pcc", MEGame.LE3);
        ExportEntry first = package.CreateExport("First", "Package", indexed: false);
        ExportEntry second = package.CreateExport("Second", "Package", first, indexed: false);

        // Manually introduce a cycle in the raw idxLink fields.
        first.idxLink = second.UIndex;
        var tree = new EntryTree(package);

        List<IEntry> flattened = tree.FlattenTreeOf(first.UIndex);
        CollectionAssert.AreEquivalent(new IEntry[] { first, second }, flattened);
        Assert.IsEmpty(tree.FlattenTreeOf(99999));
        Assert.IsEmpty(tree.GetDirectChildrenOf(99999).ToList());
        Assert.IsNull(tree.GetEntry(99999));

        // Adding an export with an out-of-range idxLink must not throw.
        var orphan = new ExportEntry(package, 99999, "Orphan");
        tree.Add(orphan);
    }

    [TestMethod]
    public void TreeViewEntryHandlesCyclesDisposedGameAndTruncatedBinaries()
    {
        bool previousSubtext = Settings.PackageEditor_ShowTreeEntrySubText;
        try
        {
            Settings.PackageEditor_ShowTreeEntrySubText = true;
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("TreeViewEntrySafety.pcc", MEGame.LE3);
            ExportEntry shortFunc = package.CreateExport("ShortFunc", "Function", indexed: false);
            shortFunc.Data = [0x01, 0x02];
            ExportEntry shortClassProp = package.CreateExport("ShortClassProp", "ClassProperty", indexed: false);
            shortClassProp.Data = [0x01];

            var nodeA = new TreeViewEntry(shortFunc);
            var nodeB = new TreeViewEntry(shortClassProp);
            // Create a cycle in Parent and Sublinks and ensure FlattenTree / ExpandParents terminate safely.
            nodeA.Parent = nodeB;
            nodeB.Parent = nodeA;
            nodeA.Sublinks.Add(nodeB);
            nodeB.Sublinks.Add(nodeA);

            nodeA.ExpandParents();
            List<TreeViewEntry> flat = nodeA.FlattenTree();
            Assert.HasCount(2, flat);
            Assert.AreNotEqual("ERROR GETTING SUBTEXT!", nodeA.SubText);
            Assert.AreNotEqual("ERROR GETTING SUBTEXT!", nodeB.SubText);

            nodeA.Dispose();
            Assert.AreEqual(MEGame.Unknown, nodeA.Game);

            nodeB.Dispose();
            using var nullNode = new TreeViewEntry(null, "EmptyRoot");
            Assert.AreEqual(MEGame.Unknown, nullNode.Game);
        }
        finally
        {
            Settings.PackageEditor_ShowTreeEntrySubText = previousSubtext;
        }
    }

    [TestMethod]
    public void TreeViewEntrySortChildrenHandlesNullEntriesAndBatchReplace()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SortChildrenTest.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        ExportEntry misc = package.CreateExport("MiscExport", "Object", level, indexed: false);
        ExportEntry bwi = package.CreateExport("BioWorldInfo", "BioWorldInfo", level, indexed: false);
        ExportEntry seq = package.CreateExport("Main_Sequence", "Sequence", level, indexed: false);
        var imp = new ImportEntry(package, null, "ImportedItem") { ClassName = "Object", PackageFile = "Engine" };
        package.AddImport(imp);

        using var levelNode = new TreeViewEntry(level);
        using var miscNode = new TreeViewEntry(misc);
        using var bwiNode = new TreeViewEntry(bwi);
        using var seqNode = new TreeViewEntry(seq);
        using var impNode = new TreeViewEntry(imp);
        using var nullNode = new TreeViewEntry(null, "Synthetic");

        levelNode.Sublinks.AddRange([impNode, nullNode, miscNode, bwiNode, seqNode]);
        levelNode.SortChildren(preserveSelection: false);

        CollectionAssert.AreEqual(
            new[] { seqNode, bwiNode, miscNode, impNode, nullNode },
            levelNode.Sublinks.ToArray());

        // Calling SortChildren again when already sorted should be a no-op and preserve order.
        levelNode.SortChildren(preserveSelection: true);
        CollectionAssert.AreEqual(
            new[] { seqNode, bwiNode, miscNode, impNode, nullNode },
            levelNode.Sublinks.ToArray());
    }

    [TestMethod]
    public void ConvertersAndHelpersHandleShortExportsNullsAndFracturedStaticMesh()
    {
        bool previousIcons = Settings.PackageEditor_ShowExportTypeIcons;
        try
        {
            Settings.PackageEditor_ShowExportTypeIcons = true;
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ConverterSafety.pcc", MEGame.LE3);
            ExportEntry shortStructProp = package.CreateExport("EmptyProp", "StructProperty", indexed: false);
            shortStructProp.Data = [0x00, 0x01];
            ExportEntry fracturedMesh = package.CreateExport("FracturedMesh", "FracturedStaticMesh", indexed: false);

            var propTypeConverter = new ObjectStructPropertyTypeConverter();
            Assert.AreEqual("", propTypeConverter.Convert(shortStructProp, typeof(string), null, CultureInfo.InvariantCulture));

            var iconVisConverter = new EntryFileTypeConverter();
            var iconPathConverter = new EntryFileTypeIconPathConverter();
            Assert.AreEqual(Visibility.Visible, iconVisConverter.Convert(fracturedMesh, typeof(Visibility), null, CultureInfo.InvariantCulture));
            Assert.AreEqual("/Tools/PackageEditor/ExportIcons/icon_mesh.png", iconPathConverter.Convert(fracturedMesh, typeof(string), null, CultureInfo.InvariantCulture));

            Assert.IsNull(NameTlkLookup.GetStringRef(null));
            Assert.IsNull(NameTlkLookup.GetStringRef(""));
            Assert.IsFalse(PackageEditorOpenInTools.TryGetSequenceEditorTargetExport(null, out _));
            Assert.IsFalse(PackageEditorOpenInTools.TryGetSFXGalaxyEditorTargetExport(null, out _));
        }
        finally
        {
            Settings.PackageEditor_ShowExportTypeIcons = previousIcons;
        }
    }

    [STATestMethod]
    public void PackageEditorFixesPreventCrashesCyclesAndMislinking()
    {
        EnsureAppResourcesLoaded();
        var loadedField = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = loadedField.GetValue(null);
        loadedField.SetValue(null, false);

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ReviewRegressions.pcc", MEGame.LE3);
        ExportEntry outer = package.CreateExport("OuterPkg", "Package", indexed: false);
        ExportEntry inner = package.CreateExport("InnerPkg", "Package", outer, indexed: false);
        ExportEntry leaf = package.CreateExport("LeafObj", "Object", inner, indexed: false);
        var importParent = new ImportEntry(package, null, "ImportParent") { ClassName = "Package", PackageFile = "Core" };
        package.AddImport(importParent);

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000,
            Width = 900,
            Height = 600
        };
        try
        {
            window.Show();
            Flush();

            // 1. GoToNumber / GoToEntry safely return false when no package is loaded.
            Assert.IsFalse(window.GoToNumber(1));
            Assert.IsFalse(window.GoToEntry("OuterPkg"));

            // 2. LoadPackage with enableRecents: false must not throw NullReferenceException.
            window.LoadPackage(package);
            Flush();

            // 3. HandleUpdate when AllTreeViewNodesX is empty must not throw ArgumentOutOfRangeException.
            window.AllTreeViewNodesX.ClearEx();
            window.HandleUpdate([new PackageUpdate(PackageChange.ExportHeader, leaf.UIndex)]);

            // 4. InitializeTreeViewBackground handles out-of-range and int.MinValue idxLinks and cycles without crashing.
            var initBgMethod = typeof(PackageEditorWindow).GetMethod("InitializeTreeViewBackground", BindingFlags.Static | BindingFlags.NonPublic)!;
            int savedLeafLink = leaf.idxLink;
            try
            {
                leaf.idxLink = int.MinValue;
                var bgResult = ((List<TreeViewEntry> Roots, Dictionary<int, TreeViewEntry> Index))initBgMethod.Invoke(
                    null,
                    [package, package.Exports.ToArray(), package.Imports.ToArray()])!;
                Assert.HasCount(1, bgResult.Roots);
                Assert.IsTrue(bgResult.Index.ContainsKey(leaf.UIndex));
                Assert.AreSame(bgResult.Roots[0], bgResult.Index[leaf.UIndex].Parent);
                foreach (TreeViewEntry node in bgResult.Roots[0].FlattenTree())
                {
                    node.Dispose();
                }
            }
            finally
            {
                leaf.idxLink = savedLeafLink;
            }

            // 5. Rebuild tree normally and verify HandleUpdate does not create duplicate nodes.
            var normalBg = ((List<TreeViewEntry> Roots, Dictionary<int, TreeViewEntry> Index))initBgMethod.Invoke(
                null,
                [package, package.Exports.ToArray(), package.Imports.ToArray()])!;
            window.AllTreeViewNodesX.AddRange(normalBg.Roots);
            int countBeforeDuplicateAdd = window.AllTreeViewNodesX[0].FlattenTree().Count;
            window.HandleUpdate([new PackageUpdate(PackageChange.ExportAdd, leaf.UIndex)]);
            Assert.AreEqual(countBeforeDuplicateAdd, window.AllTreeViewNodesX[0].FlattenTree().Count,
                "Duplicate EntryAdd updates must not append duplicate TreeViewEntry nodes.");

            // 6. ChangeEntryLink rejects ancestor-to-descendant cycles and correctly links ExportEntry <-> ImportEntry.
            var changeLinkMethod = typeof(PackageEditorWindow).GetMethod("ChangeEntryLink", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.ThrowsExactly<TargetInvocationException>(() => changeLinkMethod.Invoke(window, [outer, leaf.UIndex]));
            Assert.AreEqual(0, outer.idxLink, "Cyclic link attempt must not modify idxLink.");

            // Move ExportEntry from ExportEntry parent -> ImportEntry parent -> Root -> ImportEntry parent.
            changeLinkMethod.Invoke(window, [leaf, importParent.UIndex]);
            Assert.AreEqual(importParent.UIndex, leaf.idxLink, "Moving an ExportEntry under an ImportEntry must set idxLink to the import UIndex, not 0.");
            changeLinkMethod.Invoke(window, [leaf, 0]);
            Assert.AreEqual(0, leaf.idxLink, "Moving an ExportEntry from an ImportEntry to package root must set idxLink to 0.");
            changeLinkMethod.Invoke(window, [leaf, importParent.UIndex]);
            Assert.AreEqual(importParent.UIndex, leaf.idxLink, "Moving an ExportEntry from root to an ImportEntry must set idxLink.");
            changeLinkMethod.Invoke(window, [leaf, inner.UIndex]);
            Assert.AreEqual(inner.UIndex, leaf.idxLink);

            // 7. RefreshNames handles NameEdit ordered before NameAdd in the same batch without crashing.
            int newNameIdx = package.FindNameOrAdd("BrandNewNameForBatchTest");
            var refreshNamesMethod = typeof(PackageEditorWindow).GetMethod("RefreshNames", BindingFlags.Instance | BindingFlags.NonPublic)!;
            refreshNamesMethod.Invoke(window, [new List<PackageUpdate>
            {
                new(PackageChange.NameEdit, newNameIdx),
                new(PackageChange.NameAdd, newNameIdx)
            }]);
            Assert.AreEqual("BrandNewNameForBatchTest", window.NamesList[newNameIdx].Name);

            // 8. GoToNumber(0) works in Names view.
            typeof(PackageEditorWindow).GetField("_currentView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, PackageEditorWindow.CurrentViewMode.Names);
            typeof(PackageEditorWindow).GetMethod("RefreshView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            Assert.IsTrue(window.GoToNumber(0), "GoToNumber(0) must select Name #0 in Names view.");
            var list = (ListBox)window.FindName("LeftSide_ListView");
            Assert.AreSame(window.NamesList[0], list.SelectedItem);

            // 9. Stack-based FindNextTreeNodeAsync walks forward, reverse, and wraps properly.
            typeof(PackageEditorWindow).GetField("_currentView", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, PackageEditorWindow.CurrentViewMode.Tree);
            var findNextMethod = typeof(PackageEditorWindow).GetMethod("FindNextTreeNodeAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            TreeViewEntry outerNode = window.AllTreeViewNodesX[0].FlattenTree().Single(n => ReferenceEquals(n.Entry, outer));
            TreeViewEntry leafNode = window.AllTreeViewNodesX[0].FlattenTree().Single(n => ReferenceEquals(n.Entry, leaf));

            TreeViewEntry foundForward = ((Task<TreeViewEntry>)findNextMethod.Invoke(
                window,
                [outerNode, false, new Func<TreeViewEntry, bool>(n => ReferenceEquals(n.Entry, leaf)), package, PackageEditorWindow.CurrentViewMode.Tree, CancellationToken.None])!)
                .GetAwaiter().GetResult();
            Assert.AreSame(leafNode, foundForward);

            TreeViewEntry foundReverse = ((Task<TreeViewEntry>)findNextMethod.Invoke(
                window,
                [leafNode, true, new Func<TreeViewEntry, bool>(n => ReferenceEquals(n.Entry, outer)), package, PackageEditorWindow.CurrentViewMode.Tree, CancellationToken.None])!)
                .GetAwaiter().GetResult();
            Assert.AreSame(outerNode, foundReverse);

            // 10. CollectAddableNameUsages preserves plain StructProperty path segments and edits the nested array (not an outer array of the same name).
            var outerNameArray = new ArrayProperty<NameProperty>([new NameProperty("OuterOnly")], "Items");
            var nestedNameArray = new ArrayProperty<NameProperty>([new NameProperty("TargetTag")], "Items");
            var nestedStruct = new StructProperty("MyStruct", false, [nestedNameArray]) { Name = "WrapperStruct" };
            var rootProps = new PropertyCollection { outerNameArray, nestedStruct };

            var nameArrayMatchType = typeof(PackageEditorWindow).GetNestedType("NameArrayUsageMatch", BindingFlags.NonPublic)!;
            var pathSegmentType = typeof(PackageEditorWindow).GetNestedType("NameArrayPathSegment", BindingFlags.NonPublic)!;
            var matchesList = Activator.CreateInstance(typeof(List<>).MakeGenericType(nameArrayMatchType))!;
            var segmentsList = Activator.CreateInstance(typeof(List<>).MakeGenericType(pathSegmentType))!;
            var collectMethod = typeof(PackageEditorWindow).GetMethod("CollectAddableNameUsages", BindingFlags.Static | BindingFlags.NonPublic)!;
            collectMethod.Invoke(null, [rootProps, leaf, "TargetTag", matchesList, segmentsList, "Property: "]);

            var match = ((System.Collections.IList)matchesList)[0]!;
            bool applied = (bool)nameArrayMatchType.GetMethod("TryApply")!.Invoke(match, [rootProps, new NameReference("AddedTag")])!;
            Assert.IsTrue(applied, "TryApply must locate the NameProperty array inside a plain StructProperty.");
            Assert.HasCount(1, outerNameArray, "Outer array with the same property name must remain untouched.");
            Assert.HasCount(2, nestedNameArray, "Nested array inside StructProperty must receive the new name.");
            Assert.AreEqual("AddedTag", nestedNameArray[1].Value.Name);

            bool removed = (bool)nameArrayMatchType.GetMethod("TryRemove")!.Invoke(match, [rootProps, new NameReference("TargetTag")])!;
            Assert.IsTrue(removed, "TryRemove must remove from the nested array inside a plain StructProperty.");
            Assert.HasCount(1, outerNameArray);
            Assert.HasCount(1, nestedNameArray);
            Assert.AreEqual("AddedTag", nestedNameArray[0].Value.Name);
        }
        finally
        {
            typeof(WPFBase).GetMethod("UnLoadMEPackage", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            window.Close();
            Flush();
            loadedField.SetValue(null, previousLoaded);
        }
    }

    private static void EnsureAppResourcesLoaded()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PackageEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        SyntaxInfo.LoadFromSettings();
    }

    private static void Flush()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
