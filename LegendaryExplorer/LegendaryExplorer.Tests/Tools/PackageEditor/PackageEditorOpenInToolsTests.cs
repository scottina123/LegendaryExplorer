using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class PackageEditorOpenInToolsTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void ReturnsExpectedSingleAndMultipleToolActionsForExports()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsTest.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        ExportEntry sequence = package.CreateExport("Main_Sequence", "Sequence", level, indexed: false);
        ExportEntry worldInfo = package.CreateExport("BioWorldInfo_2", "BioWorldInfo", level, indexed: false);
        ExportEntry model = package.CreateExport("Model_3", "Model", level, indexed: false);
        ExportEntry polys = package.CreateExport("Polys_36", "Polys", level, indexed: false);
        ExportEntry conversation = package.CreateExport("TestConv", "BioConversation", indexed: false);
        ExportEntry faceFx = package.CreateExport("TestFaceFX", "FaceFXAnimSet", indexed: false);
        ExportEntry staticMesh = package.CreateExport("TestMesh", "StaticMesh", indexed: false);
        ExportEntry codexMap = package.CreateExport("CodexMap", "BioCodexMap", indexed: false);
        ExportEntry wwiseStream = package.CreateExport("TestStream", "WwiseStream", indexed: false);
        ExportEntry wwiseBank = package.CreateExport("TestBank", "WwiseBank", indexed: false);
        ExportEntry interpData = package.CreateExport("InterpData_0", "InterpData", sequence, indexed: false);
        ExportEntry gestureTrack = package.CreateExport("BioEvtSysTrackGesture_0", "BioEvtSysTrackGesture", indexed: false);
        ExportEntry material = package.CreateExport("TestMat", "Material", indexed: false);
        ExportEntry galaxy = package.CreateExport("SFXGalaxy_0", "SFXGalaxy", indexed: false);
        ExportEntry collection = package.CreateExport("StaticMeshCollectionActor_0", "StaticMeshCollectionActor", level, indexed: false);
        ExportEntry collectionMeshComp = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", collection, indexed: false);
        collectionMeshComp.WriteProperty(new ObjectProperty(staticMesh, "StaticMesh"));

        CollectionAssert.AreEqual(
            new[] { PackageEditorOpenInTools.PathfindingEditorTool, PackageEditorOpenInTools.LevelEditorTool },
            ToolNames(level));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.SequenceEditorTool }, ToolNames(sequence));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.LevelEditorTool }, ToolNames(worldInfo));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.MeshplorerTool }, ToolNames(model));
        Assert.IsEmpty(ToolNames(polys));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.DialogueEditorTool }, ToolNames(conversation));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.FaceFXEditorTool }, ToolNames(faceFx));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.MeshplorerTool }, ToolNames(staticMesh));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.PlotEditorTool }, ToolNames(codexMap));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.SoundplorerTool }, ToolNames(wwiseStream));
        CollectionAssert.AreEqual(
            new[] { PackageEditorOpenInTools.SoundplorerTool, PackageEditorOpenInTools.WwiseEditorTool },
            ToolNames(wwiseBank));
        CollectionAssert.AreEqual(
            new[] { PackageEditorOpenInTools.SequenceEditorTool, PackageEditorOpenInTools.InterpViewerTool },
            ToolNames(interpData));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.GestureImporterTool }, ToolNames(gestureTrack));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.MaterialEditorTool }, ToolNames(material));
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.SFXGalaxyEditorTool }, ToolNames(galaxy));
        CollectionAssert.AreEqual(
            new[] { PackageEditorOpenInTools.MeshplorerTool, PackageEditorOpenInTools.LevelEditorTool },
            ToolNames(collectionMeshComp));
    }

    [TestMethod]
    public void ExcludesImportsRootNodesAndDefaultObjects()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsExcludedTest.pcc", MEGame.LE3);
        ExportEntry defaultConv = package.CreateExport("Default__BioConversation", "BioConversation", indexed: false);
        defaultConv.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        ExportEntry defaultGesture = package.CreateExport("Default__BioEvtSysTrackGesture", "BioEvtSysTrackGesture", indexed: false);
        defaultGesture.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;

        using var rootNode = new TreeViewEntry(null, "Root");
        using var importNode = new TreeViewEntry(package.Imports[0]);
        using var defaultConvNode = new TreeViewEntry(defaultConv);
        using var defaultGestureNode = new TreeViewEntry(defaultGesture);

        Assert.IsFalse(rootNode.HasOpenInToolActions);
        Assert.IsFalse(importNode.HasOpenInToolActions);
        Assert.IsFalse(defaultConvNode.HasOpenInToolActions);
        Assert.IsFalse(defaultGestureNode.HasOpenInToolActions);
    }

    [TestMethod]
    public void TreeViewEntryRefreshesOpenInToolActionsWhenDataOrHeaderChanges()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsRefreshTest.pcc", MEGame.LE3);
        ExportEntry staticMesh = package.CreateExport("TestMesh", "StaticMesh", indexed: false);
        ExportEntry meshComp = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", indexed: false);
        meshComp.WriteProperty(new ObjectProperty(0, "StaticMesh"));
        ExportEntry collection = package.CreateExport("StaticMeshCollectionActor_0", "StaticMeshCollectionActor", indexed: false);

        using var node = new TreeViewEntry(meshComp);
        var changedProperties = new List<string>();
        node.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        Assert.IsFalse(node.HasOpenInToolActions);

        meshComp.WriteProperty(new ObjectProperty(staticMesh, "StaticMesh"));

        Assert.IsTrue(node.HasOpenInToolActions);
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.MeshplorerTool }, node.OpenInToolActions.Select(a => a.ToolName).ToArray());
        CollectionAssert.Contains(changedProperties, nameof(TreeViewEntry.OpenInToolActions));
        CollectionAssert.Contains(changedProperties, nameof(TreeViewEntry.HasOpenInToolActions));

        changedProperties.Clear();
        meshComp.Parent = collection;

        CollectionAssert.AreEqual(
            new[] { PackageEditorOpenInTools.MeshplorerTool, PackageEditorOpenInTools.LevelEditorTool },
            node.OpenInToolActions.Select(a => a.ToolName).ToArray());
        CollectionAssert.Contains(changedProperties, nameof(TreeViewEntry.OpenInToolActions));
    }

    [STATestMethod]
    public void PackageEditorTreeRendersOpenInToolButtonsAtEndOfInlineActionListWithIcons()
    {
        EnsureAppResourcesLoaded();

        var loadedField = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = loadedField.GetValue(null);
        loadedField.SetValue(null, false);

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsVisualTest.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level", indexed: false);
        ExportEntry sequence = package.CreateExport("Main_Sequence", "Sequence", level, indexed: false);
        ExportEntry polys = package.CreateExport("Polys_36", "Polys", level, indexed: false);

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false);
        try
        {
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "OpenInToolsVisualTest") { IsExpanded = true };
            var levelNode = new TreeViewEntry(level) { Parent = root, IsExpanded = true };
            var sequenceNode = new TreeViewEntry(sequence) { Parent = levelNode };
            var polysNode = new TreeViewEntry(polys) { Parent = levelNode };
            var importNode = new TreeViewEntry(package.Imports[0]) { Parent = root };
            root.Sublinks.AddRange([levelNode, importNode]);
            levelNode.Sublinks.AddRange([sequenceNode, polysNode]);
            window.AllTreeViewNodesX.Add(root);

            var treeView = (TreeView)window.FindName("LeftSide_TreeView");
            treeView.Visibility = Visibility.Visible;
            window.Width = 900;
            window.Height = 500;
            window.WindowStyle = WindowStyle.None;
            window.ShowInTaskbar = false;
            window.Left = -10000;
            window.Top = -10000;
            window.Show();
            Flush();

            TreeViewEntryContainer sequenceRow = FindRowForNode(treeView, sequenceNode);
            Assert.IsNotNull(sequenceRow, "Sequence row must be realized in the tree view.");
            Button[] sequenceButtons = FindVisibleInlineButtons(sequenceRow);
            Assert.IsGreaterThanOrEqualTo(7, sequenceButtons.Length);
            Button lastSequenceButton = sequenceButtons[^1];
            Assert.AreEqual("Open in Sequence Editor", lastSequenceButton.ToolTip);
            Image sequenceIcon = FindVisualDescendants<Image>(lastSequenceButton).Single();
            Assert.IsNotNull(sequenceIcon.Source, "Inline open-in-tool button must resolve its tool icon.");

            TreeViewEntryContainer levelRow = FindRowForNode(treeView, levelNode);
            Assert.IsNotNull(levelRow, "Level row must be realized in the tree view.");
            Button[] levelButtons = FindVisibleInlineButtons(levelRow);
            CollectionAssert.AreEqual(
                new[] { "Open in Pathfinding Editor", "Open in Level Editor" },
                levelButtons.TakeLast(2).Select(b => b.ToolTip as string).ToArray());
            foreach (Button levelToolButton in levelButtons.TakeLast(2))
            {
                Assert.IsNotNull(FindVisualDescendants<Image>(levelToolButton).Single().Source);
            }

            TreeViewEntryContainer polysRow = FindRowForNode(treeView, polysNode);
            Assert.IsNotNull(polysRow, "Polys row must be realized in the tree view.");
            Button[] polysButtons = FindVisibleInlineButtons(polysRow);
            Assert.IsFalse(polysButtons.Any(b => b.DataContext is ExportOpenInToolAction),
                "Exports that cannot be opened in another tool must not show inline open-in-tool buttons.");
            Assert.IsFalse(polysButtons.Any(b => b.Name == "ResolveImportButton"),
                "Export rows must not show the resolve-import button.");

            TreeViewEntryContainer importRow = FindRowForNode(treeView, importNode);
            Assert.IsNotNull(importRow, "Import row must be realized in the tree view.");
            Button[] importButtons = FindVisibleInlineButtons(importRow);
            Assert.AreEqual("ResolveImportButton", importButtons[^1].Name);
            Assert.AreEqual("Attempt to find definition of import", importButtons[^1].ToolTip);

            TreeViewEntryContainer rootRow = FindRowForNode(treeView, root);
            Assert.IsNotNull(rootRow, "Root row must be realized in the tree view.");
            Assert.IsEmpty(FindVisibleInlineButtons(rootRow));
        }
        finally
        {
            window.Close();
            Flush();
            loadedField.SetValue(null, previousLoaded);
        }
    }

    [STATestMethod]
    public void PackageEditorNamesViewRendersRenameCopyAndFindUsagesInlineButtons()
    {
        EnsureAppResourcesLoaded();

        var loadedField = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = loadedField.GetValue(null);
        loadedField.SetValue(null, false);

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("NamesInlineButtonsTest.pcc", MEGame.LE3);
        int nameIndex = package.FindNameOrAdd("FillLight_Scale_Blue");
        var nameItem = new IndexedName(nameIndex, "FillLight_Scale_Blue");

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false);
        try
        {
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            window.LeftSideList_ItemsSource.Add(nameItem);
            var listView = (ListBox)window.FindName("LeftSide_ListView");
            listView.Visibility = Visibility.Visible;
            window.Width = 900;
            window.Height = 500;
            window.WindowStyle = WindowStyle.None;
            window.ShowInTaskbar = false;
            window.Left = -10000;
            window.Top = -10000;
            window.Show();
            Flush();

            ListBoxItem row = (ListBoxItem)listView.ItemContainerGenerator.ContainerFromItem(nameItem);
            Assert.IsNotNull(row, "Name row must be realized in the list view.");
            Button[] buttons = FindVisibleInlineButtons(row);
            CollectionAssert.AreEqual(
                new[] { "EditNameRowButton", "CopyNameRowButton", "FindNameUsagesRowButton" },
                buttons.Select(b => b.Name).ToArray());
            CollectionAssert.AreEqual(
                new[] { "Edit name", "Copy name text", "Find usages" },
                buttons.Select(b => b.ToolTip as string).ToArray());
        }
        finally
        {
            window.Close();
            Flush();
            loadedField.SetValue(null, previousLoaded);
        }
    }

    private static string[] ToolNames(ExportEntry export)
    {
        using var node = new TreeViewEntry(export);
        return node.OpenInToolActions.Select(a => a.ToolName).ToArray();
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

    private static TreeViewEntryContainer FindRowForNode(DependencyObject root, TreeViewEntry targetNode)
    {
        return FindVisualDescendants<TreeViewEntryContainer>(root)
            .FirstOrDefault(container => ReferenceEquals(container.DataContext, targetNode));
    }

    private static Button[] FindVisibleInlineButtons(DependencyObject row)
    {
        return FindVisualDescendants<Button>(row)
            .Where(button => button.IsVisible)
            .ToArray();
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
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

    private static void Flush()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
}
