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
using LegendaryExplorer.Tools.WwiseEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser.Model.Action;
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
    public void WwiseEventsResolveWwiseBankEditorActionAcrossGames()
    {
        using (IMEPackage le3 = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsWwiseLE3.pcc", MEGame.LE3))
        {
            ExportEntry bank = le3.CreateExport("TestBank", "WwiseBank", indexed: false);
            ExportEntry stream = le3.CreateExport("TestStream", "WwiseStream", indexed: false);
            var importedBank = new ImportEntry(le3, null, "ImportedBank") { ClassName = "WwiseBank", PackageFile = "WwiseAudio" };
            le3.AddImport(importedBank);

            ExportEntry bankOnlyEvent = le3.CreateExport("Stop_Test", "WwiseEvent", indexed: false);
            WwisePackageSync.WriteWwiseEventExport(bankOnlyEvent, bank, WwiseHelper.GetId("Stop_Test"), [], null);

            ExportEntry bankAndStreamEvent = le3.CreateExport("Play_Test", "WwiseEvent", indexed: false);
            WwisePackageSync.WriteWwiseEventExport(bankAndStreamEvent, bank, WwiseHelper.GetId("Play_Test"), [stream], null);

            ExportEntry importedBankEvent = le3.CreateExport("Play_Imported", "WwiseEvent", indexed: false);
            importedBankEvent.WritePropertiesAndBinary(
                new PropertyCollection
                {
                    new StructProperty("WwiseRelationships", false, new ObjectProperty(importedBank.UIndex, "Bank")) { Name = "Relationships" }
                },
                WwiseEvent.Create());

            ExportEntry unlinkedEvent = le3.CreateExport("Play_Unlinked", "WwiseEvent", indexed: false);
            unlinkedEvent.WritePropertiesAndBinary(new PropertyCollection(), WwiseEvent.Create());

            ExportEntry defaultEvent = le3.CreateExport("Default__WwiseEvent", "WwiseEvent", indexed: false);
            defaultEvent.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
            WwisePackageSync.WriteWwiseEventExport(defaultEvent, bank, WwiseHelper.GetId("Default__WwiseEvent"), [], null);

            CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.WwiseEditorTool }, ToolNames(bankOnlyEvent));
            CollectionAssert.AreEqual(
                new[] { PackageEditorOpenInTools.SoundplorerTool, PackageEditorOpenInTools.WwiseEditorTool },
                ToolNames(bankAndStreamEvent));
            Assert.IsEmpty(ToolNames(importedBankEvent));
            Assert.IsEmpty(ToolNames(unlinkedEvent));
            Assert.IsEmpty(ToolNames(defaultEvent));

            Assert.IsTrue(PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(bankOnlyEvent, out ExportEntry resolvedBank));
            Assert.AreSame(bank, resolvedBank);
            Assert.IsFalse(PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(importedBankEvent, out _));
            Assert.IsFalse(PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(unlinkedEvent, out _));
        }

        using (IMEPackage le2 = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsWwiseLE2.pcc", MEGame.LE2))
        {
            ExportEntry pcBank = le2.CreateExport("TestBank_PC", "WwiseBank", indexed: false);
            ExportEntry otherBank = le2.CreateExport("TestBank_Other", "WwiseBank", indexed: false);
            ExportEntry le2Event = le2.CreateExport("Play_LE2", "WwiseEvent", indexed: false);
            WwisePackageSync.WriteWwiseEventExport(le2Event, pcBank, WwiseHelper.GetId("Play_LE2"), [], null);

            CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.WwiseEditorTool }, ToolNames(le2Event));
            Assert.IsTrue(PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(le2Event, out ExportEntry resolvedLe2Bank));
            Assert.AreSame(pcBank, resolvedLe2Bank);

            // Mixed platform bank references prefer Platform 1 (PC).
            ExportEntry mixedPlatformEvent = le2.CreateExport("Play_LE2_Mixed", "WwiseEvent", indexed: false);
            var references = new ArrayProperty<StructProperty>("References")
            {
                new StructProperty("WwisePlatformRelationships", new PropertyCollection
                {
                    new StructProperty("WwiseRelationships", new PropertyCollection { new ObjectProperty(otherBank.UIndex, "Bank") }, "Relationships"),
                    new IntProperty(2, "Platform")
                }),
                new StructProperty("WwisePlatformRelationships", new PropertyCollection
                {
                    new StructProperty("WwiseRelationships", new PropertyCollection { new ObjectProperty(pcBank.UIndex, "Bank") }, "Relationships"),
                    new IntProperty(1, "Platform")
                })
            };
            mixedPlatformEvent.WritePropertiesAndBinary(new PropertyCollection { references }, new WwiseEvent { WwiseEventID = WwiseHelper.GetId("Play_LE2_Mixed") });

            Assert.IsTrue(PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(mixedPlatformEvent, out ExportEntry resolvedMixedBank));
            Assert.AreSame(pcBank, resolvedMixedBank);
        }

        using (IMEPackage me2 = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsWwiseME2.pcc", MEGame.ME2))
        {
            ExportEntry me2Bank = me2.CreateExport("TestBank_ME2", "WwiseBank", indexed: false);
            ExportEntry me2Event = me2.CreateExport("Play_ME2", "WwiseEvent", indexed: false);
            me2Event.WritePropertiesAndBinary(new PropertyCollection(), new WwiseEvent
            {
                WwiseEventID = WwiseHelper.GetId("Play_ME2"),
                Links = [new WwiseEvent.WwiseEventLink { WwiseBanks = [me2Bank.UIndex], WwiseStreams = [] }]
            });

            CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.WwiseEditorTool }, ToolNames(me2Event));
            Assert.IsTrue(PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(me2Event, out ExportEntry resolvedMe2Bank));
            Assert.AreSame(me2Bank, resolvedMe2Bank);
        }
    }

    [TestMethod]
    public void TreeViewEntryRefreshesWwiseEventOpenInToolActionsWhenBankLinkChanges()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsWwiseRefreshTest.pcc", MEGame.LE3);
        ExportEntry bank = package.CreateExport("TestBank", "WwiseBank", indexed: false);
        ExportEntry wwiseEvent = package.CreateExport("Play_Dynamic", "WwiseEvent", indexed: false);
        wwiseEvent.WritePropertiesAndBinary(new PropertyCollection(), WwiseEvent.Create());

        using var node = new TreeViewEntry(wwiseEvent);
        var changedProperties = new List<string>();
        node.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        Assert.IsFalse(node.HasOpenInToolActions);

        WwisePackageSync.WriteWwiseEventExport(wwiseEvent, bank, WwiseHelper.GetId("Play_Dynamic"), [], null);

        Assert.IsTrue(node.HasOpenInToolActions);
        CollectionAssert.AreEqual(new[] { PackageEditorOpenInTools.WwiseEditorTool }, node.OpenInToolActions.Select(a => a.ToolName).ToArray());
        CollectionAssert.Contains(changedProperties, nameof(TreeViewEntry.OpenInToolActions));
        CollectionAssert.Contains(changedProperties, nameof(TreeViewEntry.HasOpenInToolActions));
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

    [TestMethod]
    public void TreeViewEntryExposesCanEditWwiseAudioSettingsOnlyForSupportedWwiseExports()
    {
        using (IMEPackage le3 = MEPackageHandler.CreateMemoryEmptyPackage("EditWwiseSettingsLE3.pcc", MEGame.LE3))
        {
            ExportEntry bank = le3.CreateExport("TestBank", "WwiseBank", indexed: false);
            ExportEntry wwiseEvent = le3.CreateExport("Play_Test", "WwiseEvent", indexed: false);
            ExportEntry stream = le3.CreateExport("TestStream", "WwiseStream", indexed: false);
            ExportEntry defaultBank = le3.CreateExport("Default__WwiseBank", "WwiseBank", indexed: false);
            defaultBank.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;

            using var rootNode = new TreeViewEntry(null, "Root");
            using var importNode = new TreeViewEntry(le3.Imports[0]);
            using var bankNode = new TreeViewEntry(bank);
            using var eventNode = new TreeViewEntry(wwiseEvent);
            using var streamNode = new TreeViewEntry(stream);
            using var defaultBankNode = new TreeViewEntry(defaultBank);

            Assert.IsFalse(rootNode.CanEditWwiseAudioSettings);
            Assert.IsFalse(importNode.CanEditWwiseAudioSettings);
            Assert.IsTrue(bankNode.CanEditWwiseAudioSettings);
            Assert.IsTrue(eventNode.CanEditWwiseAudioSettings);
            Assert.IsFalse(streamNode.CanEditWwiseAudioSettings);
            Assert.IsFalse(defaultBankNode.CanEditWwiseAudioSettings);
        }

        using (IMEPackage le2 = MEPackageHandler.CreateMemoryEmptyPackage("EditWwiseSettingsLE2.pcc", MEGame.LE2))
        {
            using var bankNode = new TreeViewEntry(le2.CreateExport("TestBank", "WwiseBank", indexed: false));
            using var eventNode = new TreeViewEntry(le2.CreateExport("Play_Test", "WwiseEvent", indexed: false));
            Assert.IsTrue(bankNode.CanEditWwiseAudioSettings);
            Assert.IsTrue(eventNode.CanEditWwiseAudioSettings);
        }

        using (IMEPackage me3 = MEPackageHandler.CreateMemoryEmptyPackage("EditWwiseSettingsME3.pcc", MEGame.ME3))
        {
            using var bankNode = new TreeViewEntry(me3.CreateExport("TestBank", "WwiseBank", indexed: false));
            using var eventNode = new TreeViewEntry(me3.CreateExport("Play_Test", "WwiseEvent", indexed: false));
            Assert.IsFalse(bankNode.CanEditWwiseAudioSettings);
            Assert.IsFalse(eventNode.CanEditWwiseAudioSettings);
        }
    }

    [STATestMethod]
    public void PackageEditorTreeRendersOpenInWwiseBankEditorInlineButtonForWwiseEvent()
    {
        EnsureAppResourcesLoaded();

        var loadedField = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = loadedField.GetValue(null);
        loadedField.SetValue(null, false);

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInToolsWwiseVisualTest.pcc", MEGame.LE3);
        ExportEntry bank = package.CreateExport("TestBank", "WwiseBank", indexed: false);
        ExportEntry stream = package.CreateExport("TestStream", "WwiseStream", indexed: false);
        ExportEntry wwiseEvent = package.CreateExport("Play_InlineBank", "WwiseEvent", indexed: false);
        WwisePackageSync.WriteWwiseEventExport(wwiseEvent, bank, WwiseHelper.GetId("Play_InlineBank"), [], null);

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false);
        try
        {
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "OpenInToolsWwiseVisualTest") { IsExpanded = true };
            var bankNode = new TreeViewEntry(bank) { Parent = root };
            var eventNode = new TreeViewEntry(wwiseEvent) { Parent = root };
            var streamNode = new TreeViewEntry(stream) { Parent = root };
            root.Sublinks.AddRange([bankNode, eventNode, streamNode]);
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

            TreeViewEntryContainer bankRow = FindRowForNode(treeView, bankNode);
            Assert.IsNotNull(bankRow, "WwiseBank row must be realized in the tree view.");
            Button[] bankButtons = FindVisibleInlineButtons(bankRow);
            CollectionAssert.AreEqual(
                new[] { "Edit Wwise audio settings...", "Open in Sound Explorer", "Open in Wwise Bank Editor" },
                bankButtons.TakeLast(3).Select(b => b.ToolTip as string).ToArray());
            Assert.AreEqual("EditWwiseAudioSettingsButton", bankButtons[^3].Name);

            TreeViewEntryContainer eventRow = FindRowForNode(treeView, eventNode);
            Assert.IsNotNull(eventRow, "WwiseEvent row must be realized in the tree view.");
            Button[] eventButtons = FindVisibleInlineButtons(eventRow);
            CollectionAssert.AreEqual(
                new[] { "Edit Wwise audio settings...", "Open in Wwise Bank Editor" },
                eventButtons.TakeLast(2).Select(b => b.ToolTip as string).ToArray());
            Assert.AreEqual("EditWwiseAudioSettingsButton", eventButtons[^2].Name);
            Button lastButton = eventButtons[^1];
            Assert.AreEqual("Open in Wwise Bank Editor", lastButton.ToolTip);
            Image icon = FindVisualDescendants<Image>(lastButton).Single();
            Assert.IsNotNull(icon.Source, "Inline Open in Wwise Bank Editor button must resolve its tool icon.");

            TreeViewEntryContainer streamRow = FindRowForNode(treeView, streamNode);
            Assert.IsNotNull(streamRow, "WwiseStream row must be realized in the tree view.");
            Button[] streamButtons = FindVisibleInlineButtons(streamRow);
            Assert.IsFalse(streamButtons.Any(b => b.Name == "EditWwiseAudioSettingsButton"),
                "WwiseStream rows must not show the Edit Wwise audio settings button.");
        }
        finally
        {
            window.Close();
            Flush();
            loadedField.SetValue(null, previousLoaded);
        }
    }

    [STATestMethod]
    public async Task WwiseEditorWindowOpenedFromWwiseEventSelectsLinkedBankAndEvent()
    {
        EnsureAppResourcesLoaded();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("OpenInWwiseEventTargetTest.pcc", MEGame.LE3);
        ExportEntry firstBankExport = WwisePackageSync.CreateNewBankExport(package, "FirstBank");
        ExportEntry secondBankExport = WwisePackageSync.CreateNewBankExport(package, "SecondBank");

        var secondBank = secondBankExport.GetBinaryData<WwiseBank>();
        var mixer = WwiseBankFactory.CreateActorMixer(100);
        secondBank.Bank.HIRC.Items.Add(mixer);
        var (firstEv, _) = WwiseBankOperations.CreateEventForTarget(secondBank.Bank, 100, ActionTypeValue.Play, "Play_FirstEvent");
        var (targetEv, _) = WwiseBankOperations.CreateEventForTarget(secondBank.Bank, 100, ActionTypeValue.Play, "Play_TargetEvent");
        secondBankExport.WriteBinary(secondBank);

        WwisePackageSync.CreateOrUpdateWwiseEventExport(package, secondBankExport, "Play_FirstEvent", firstEv.Item.Id);
        ExportEntry targetEventExport = WwisePackageSync.CreateOrUpdateWwiseEventExport(package, secondBankExport, "Play_TargetEvent", targetEv.Item.Id);

        var window = new WwiseEditorWindow();
        try
        {
            await window.LoadFileAsync(package.FilePath, targetEventExport.UIndex, package);

            Assert.IsNotNull(window.SelectedBankItem);
            Assert.AreSame(secondBankExport, window.SelectedBankItem.Export);
            Assert.IsNotNull(firstBankExport);
            Assert.AreEqual(1, window.SelectedGraphNodes.Count);
            Assert.AreEqual(new WwiseHircKey(targetEv.Item.Id, WwiseHircNamespace.Event), window.SelectedGraphNodes[0].HircKey);
        }
        finally
        {
            window.Close();
            Flush();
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

    [TestMethod]
    public void TreeViewEntryExposesCanShiftInterpTrackMoveOnlyForNonDefaultInterpTrackMoveExports()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ShiftTrackMoveTreeTest.pcc", MEGame.LE3);
        ExportEntry moveTrack = package.CreateExport("InterpTrackMove_0", "InterpTrackMove", indexed: false);
        ExportEntry floatTrack = package.CreateExport("InterpTrackFloatProp_0", "InterpTrackFloatProp", indexed: false);
        ExportEntry defaultMoveTrack = package.CreateExport("Default__InterpTrackMove", "InterpTrackMove", indexed: false);
        defaultMoveTrack.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;

        using var rootNode = new TreeViewEntry(null, "Root");
        using var importNode = new TreeViewEntry(package.Imports[0]);
        using var moveNode = new TreeViewEntry(moveTrack);
        using var floatNode = new TreeViewEntry(floatTrack);
        using var defaultMoveNode = new TreeViewEntry(defaultMoveTrack);

        Assert.IsFalse(rootNode.CanShiftInterpTrackMove);
        Assert.IsFalse(importNode.CanShiftInterpTrackMove);
        Assert.IsTrue(moveNode.CanShiftInterpTrackMove);
        Assert.IsFalse(floatNode.CanShiftInterpTrackMove);
        Assert.IsFalse(defaultMoveNode.CanShiftInterpTrackMove);
    }

    [STATestMethod]
    public void PackageEditorTreeRendersInlineShiftButtonForInterpTrackMoveOnly()
    {
        EnsureAppResourcesLoaded();

        var loadedField = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = loadedField.GetValue(null);
        loadedField.SetValue(null, false);

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ShiftTrackMoveVisualTest.pcc", MEGame.LE3);
        ExportEntry moveTrack = package.CreateExport("InterpTrackMove_0", "InterpTrackMove", indexed: false);
        ExportEntry floatTrack = package.CreateExport("InterpTrackFloatProp_0", "InterpTrackFloatProp", indexed: false);
        ExportEntry defaultMoveTrack = package.CreateExport("Default__InterpTrackMove", "InterpTrackMove", indexed: false);
        defaultMoveTrack.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false);
        try
        {
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "ShiftTrackMoveVisualTest") { IsExpanded = true };
            var moveNode = new TreeViewEntry(moveTrack) { Parent = root };
            var floatNode = new TreeViewEntry(floatTrack) { Parent = root };
            var defaultMoveNode = new TreeViewEntry(defaultMoveTrack) { Parent = root };
            root.Sublinks.AddRange([moveNode, floatNode, defaultMoveNode]);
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

            TreeViewEntryContainer moveRow = FindRowForNode(treeView, moveNode);
            Assert.IsNotNull(moveRow, "InterpTrackMove row must be realized in the tree view.");
            Button[] moveButtons = FindVisibleInlineButtons(moveRow);
            Button shiftButton = moveButtons.SingleOrDefault(b => b.Name == "ShiftInterpTrackMoveButton");
            Assert.IsNotNull(shiftButton, "InterpTrackMove row must show the inline ShiftInterpTrackMoveButton.");
            Assert.AreEqual("Shift InterpTrackMove", shiftButton.ToolTip);

            TreeViewEntryContainer floatRow = FindRowForNode(treeView, floatNode);
            Assert.IsNotNull(floatRow, "InterpTrackFloatProp row must be realized in the tree view.");
            Assert.IsFalse(FindVisibleInlineButtons(floatRow).Any(b => b.Name == "ShiftInterpTrackMoveButton"),
                "Non-InterpTrackMove rows must not show ShiftInterpTrackMoveButton.");

            TreeViewEntryContainer defaultMoveRow = FindRowForNode(treeView, defaultMoveNode);
            Assert.IsNotNull(defaultMoveRow, "Default__InterpTrackMove row must be realized in the tree view.");
            Assert.IsFalse(FindVisibleInlineButtons(defaultMoveRow).Any(b => b.Name == "ShiftInterpTrackMoveButton"),
                "Class default InterpTrackMove rows must not show ShiftInterpTrackMoveButton.");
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
