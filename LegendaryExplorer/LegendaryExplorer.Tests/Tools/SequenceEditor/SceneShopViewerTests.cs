using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.SequenceEditor;

[TestClass]
public class SceneShopViewerTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void GetAttachedInterpGroupsAndOwningSceneGroupRespectSlices()
    {
        using IMEPackage package = BuildSampleSceneShopPackage(
            out ExportEntry interpData,
            out _,
            out ExportEntry sharedGroup,
            out ExportEntry ashScene,
            out ExportEntry ashBinkGroup,
            out ExportEntry ashDirectorGroup,
            out ExportEntry liaraScene,
            out ExportEntry liaraBinkGroup,
            out _,
            out _);

        CollectionAssert.AreEqual(new[] { sharedGroup }, SceneShopHelper.GetSharedInterpGroups(interpData));
        CollectionAssert.AreEqual(new[] { ashScene, liaraScene }, SceneShopHelper.GetAllSceneGroups(interpData));
        CollectionAssert.AreEqual(new[] { ashBinkGroup, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        CollectionAssert.AreEqual(new[] { liaraBinkGroup }, SceneShopHelper.GetAttachedInterpGroups(liaraScene));

        Assert.IsNull(SceneShopHelper.GetOwningSceneGroup(interpData, sharedGroup));
        Assert.AreSame(ashScene, SceneShopHelper.GetOwningSceneGroup(interpData, ashBinkGroup));
        Assert.AreSame(ashScene, SceneShopHelper.GetOwningSceneGroup(interpData, ashDirectorGroup));
        Assert.AreSame(liaraScene, SceneShopHelper.GetOwningSceneGroup(interpData, liaraBinkGroup));

        Assert.AreEqual("Bink: End03_Flashback_Ash_R", SceneShopHelper.GetInterpGroupTrackSummary(ashBinkGroup));
        Assert.AreEqual("Director", SceneShopHelper.GetInterpGroupDisplayName(ashDirectorGroup));
    }

    [TestMethod]
    public void CloneAndReplaceSceneGroupDeepClonesAttachedInterpGroupsAndRepointsNodes()
    {
        using IMEPackage package = BuildSampleSceneShopPackage(
            out ExportEntry interpData,
            out _,
            out ExportEntry sharedGroup,
            out ExportEntry ashScene,
            out ExportEntry ashBinkGroup,
            out ExportEntry ashDirectorGroup,
            out ExportEntry liaraScene,
            out ExportEntry liaraBinkGroup,
            out ExportEntry ashSceneNode,
            out _);

        ExportEntry originalBinkTrack = SceneShopHelper.GetInterpTracks(ashBinkGroup).Single();

        SceneGroupCloneResult result = SceneShopHelper.CloneAndReplaceSceneGroup(
            ashScene,
            [ashSceneNode],
            "FlashBack_Ash_R_Clone");

        Assert.IsNotNull(result);
        Assert.AreNotSame(ashScene, result.ClonedSceneGroup);
        Assert.AreEqual("FlashBack_Ash_R_Clone", SceneShopHelper.GetGroupName(result.ClonedSceneGroup));
        Assert.AreEqual(2, result.ClonedInterpGroups.Count);
        Assert.AreSame(result.ClonedSceneGroup, SceneShopHelper.GetLinkedSceneGroup(ashSceneNode));

        // Original scene group and Liara scene group remain intact
        CollectionAssert.AreEqual(new[] { ashBinkGroup, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        CollectionAssert.AreEqual(new[] { liaraBinkGroup }, SceneShopHelper.GetAttachedInterpGroups(liaraScene));
        CollectionAssert.AreEqual(new[] { sharedGroup }, SceneShopHelper.GetSharedInterpGroups(interpData));

        // Cloned scene group has its own deep-cloned attached InterpGroups and tracks
        List<ExportEntry> clonedAttached = SceneShopHelper.GetAttachedInterpGroups(result.ClonedSceneGroup);
        CollectionAssert.AreEqual(result.ClonedInterpGroups.ToList(), clonedAttached);
        foreach (ExportEntry clonedGroup in clonedAttached)
        {
            Assert.AreSame(interpData, clonedGroup.Parent);
            Assert.IsTrue(clonedGroup.GetProperty<BoolProperty>("bIsParented")?.Value == true);
        }

        ExportEntry clonedBinkTrack = SceneShopHelper.GetInterpTracks(clonedAttached[0]).Single();
        Assert.AreNotEqual(originalBinkTrack.UIndex, clonedBinkTrack.UIndex);
        Assert.AreSame(clonedAttached[0], clonedBinkTrack.Parent);
        Assert.AreEqual("End03_Flashback_Ash_R", clonedBinkTrack.GetProperty<StrProperty>("m_sMovieName")?.Value);
    }

    [TestMethod]
    public void CloneAndReplaceAttachedInterpGroupReplacesSlotInPlaceAndFromOtherScene()
    {
        using IMEPackage package = BuildSampleSceneShopPackage(
            out ExportEntry interpData,
            out _,
            out _,
            out ExportEntry ashScene,
            out ExportEntry ashBinkGroup,
            out ExportEntry ashDirectorGroup,
            out ExportEntry liaraScene,
            out ExportEntry liaraBinkGroup,
            out _,
            out _);

        // 1. In-place clone & replace
        ExportEntry inPlaceClone = SceneShopHelper.CloneAndReplaceAttachedInterpGroup(
            interpData,
            ashScene,
            ashBinkGroup,
            ashBinkGroup,
            newGroupName: "Ash_R_Bin_Custom",
            trashReplacedGroup: false);

        Assert.IsNotNull(inPlaceClone);
        Assert.AreNotEqual(ashBinkGroup.UIndex, inPlaceClone.UIndex);
        Assert.AreEqual("Ash_R_Bin_Custom", SceneShopHelper.GetGroupName(inPlaceClone));
        Assert.IsTrue(inPlaceClone.GetProperty<BoolProperty>("bIsParented")?.Value == true);
        Assert.IsFalse(ashBinkGroup.IsTrash());
        CollectionAssert.AreEqual(new[] { inPlaceClone, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));

        // 2. Replace with clone from another scene group + trash replaced
        ExportEntry replacedFromLiara = SceneShopHelper.CloneAndReplaceAttachedInterpGroup(
            interpData,
            ashScene,
            inPlaceClone,
            liaraBinkGroup,
            newGroupName: "Ash_Using_Liara_Bink",
            trashReplacedGroup: true);

        Assert.IsNotNull(replacedFromLiara);
        Assert.IsTrue(inPlaceClone.IsTrash());
        CollectionAssert.AreEqual(new[] { replacedFromLiara, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        CollectionAssert.AreEqual(new[] { liaraBinkGroup }, SceneShopHelper.GetAttachedInterpGroups(liaraScene));
        ExportEntry copiedTrack = SceneShopHelper.GetInterpTracks(replacedFromLiara).Single();
        Assert.AreEqual("End03_Flashback_Liara_R", copiedTrack.GetProperty<StrProperty>("m_sMovieName")?.Value);
    }

    [TestMethod]
    public void AttachMoveAndRemovePreserveOtherSceneGroupSlices()
    {
        using IMEPackage package = BuildSampleSceneShopPackage(
            out ExportEntry interpData,
            out _,
            out ExportEntry sharedGroup,
            out ExportEntry ashScene,
            out ExportEntry ashBinkGroup,
            out ExportEntry ashDirectorGroup,
            out ExportEntry liaraScene,
            out ExportEntry liaraBinkGroup,
            out _,
            out _);

        // Attach new group into ashScene (must NOT land at the end of InterpGroups under liaraScene)
        ExportEntry added = SceneShopHelper.AttachNewInterpGroup(interpData, ashScene, "Ash_Extra");
        Assert.IsNotNull(added);
        Assert.IsTrue(added.GetProperty<BoolProperty>("bIsParented")?.Value == true);
        CollectionAssert.AreEqual(new[] { ashBinkGroup, ashDirectorGroup, added }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        CollectionAssert.AreEqual(new[] { liaraBinkGroup }, SceneShopHelper.GetAttachedInterpGroups(liaraScene));

        // Reorder within ashScene slice (and clamp at slice boundaries)
        Assert.IsTrue(SceneShopHelper.MoveAttachedInterpGroup(interpData, ashScene, added, -1));
        CollectionAssert.AreEqual(new[] { ashBinkGroup, added, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        Assert.IsFalse(SceneShopHelper.MoveAttachedInterpGroup(interpData, ashScene, ashBinkGroup, -1));

        // Move attached group to another scene group
        Assert.IsTrue(SceneShopHelper.MoveAttachedInterpGroupToSceneGroup(interpData, added, liaraScene));
        CollectionAssert.AreEqual(new[] { ashBinkGroup, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        CollectionAssert.AreEqual(new[] { liaraBinkGroup, added }, SceneShopHelper.GetAttachedInterpGroups(liaraScene));

        // Remove liaraScene while keeping attached groups promotes them to shared instead of merging into ashScene
        Assert.IsTrue(SceneShopHelper.RemoveSceneGroup(interpData, liaraScene, removeAttachedInterpGroups: false, trash: false));
        CollectionAssert.AreEqual(new[] { ashBinkGroup, ashDirectorGroup }, SceneShopHelper.GetAttachedInterpGroups(ashScene));
        CollectionAssert.AreEqual(new[] { sharedGroup, liaraBinkGroup, added }, SceneShopHelper.GetSharedInterpGroups(interpData));
        Assert.IsNull(liaraBinkGroup.GetProperty<BoolProperty>("bIsParented"));

        // Remove ashScene with removeAttachedInterpGroups + trash trashes both ashScene and its attached groups
        Assert.IsTrue(SceneShopHelper.RemoveSceneGroup(interpData, ashScene, removeAttachedInterpGroups: true, trash: true));
        Assert.IsTrue(ashScene.IsTrash());
        Assert.IsTrue(ashBinkGroup.IsTrash());
        Assert.IsTrue(ashDirectorGroup.IsTrash());
    }

    [STATestMethod]
    public void SequenceEditorSceneShopDisplaysAttachedInterpGroupsOnCardsAndTab()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(SequenceEditorWPF).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));

        using IMEPackage package = BuildSampleSceneShopPackage(
            out ExportEntry interpData,
            out ExportEntry gameData,
            out _,
            out ExportEntry ashScene,
            out ExportEntry ashBinkGroup,
            out ExportEntry ashDirectorGroup,
            out ExportEntry liaraScene,
            out _,
            out ExportEntry ashSceneNode,
            out ExportEntry startNode);

        var settingsLoaded = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = settingsLoaded.GetValue(null);
        bool previousUseSavedViews = Settings.SequenceEditor_UseSavedViews;
        settingsLoaded.SetValue(null, false);

        var window = new SequenceEditorWPF(enableRecents: false, loadCustomSources: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000,
            UseSavedViews = false
        };

        try
        {
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            ((MenuItem)window.FindName("AutoSaveView_MenuItem")).IsChecked = false;
            typeof(SequenceEditorWPF).GetMethod("LoadSequences", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            window.Show();
            FlushLayout(window);

            var sceneShopTreeNode = window.TreeViewRootNodes
                .SelectMany(n => n.FlattenTree())
                .Single(n => n.Entry == gameData);
            window.SelectedItem = sceneShopTreeNode;
            FlushLayout(window);

            // SceneGroups load as SSceneGroup cards with their attached InterpGroups populated
            var ashCard = window.CurrentObjects.OfType<SSceneGroup>().Single(c => c.Export == ashScene);
            var liaraCard = window.CurrentObjects.OfType<SSceneGroup>().Single(c => c.Export == liaraScene);
            CollectionAssert.AreEqual(new[] { ashBinkGroup, ashDirectorGroup }, ashCard.AttachedInterpGroups.ToList());
            Assert.AreEqual(1, liaraCard.AttachedInterpGroups.Count);

            // Selecting SFXSceneShopNodeScene shows the Scene Group tab and InterpData tab with attached groups
            var list = (ListBox)window.FindName("CurrentObjects_ListBox");
            var sceneGroupTab = (TabItem)window.FindName("SceneGroupTab");
            var interpDataTab = (TabItem)window.FindName("InterpDataTab");
            var ashNodeObj = window.CurrentObjects.Single(o => o.Export == ashSceneNode);
            list.SelectedItem = ashNodeObj;
            FlushLayout(window);

            Assert.AreEqual(Visibility.Visible, sceneGroupTab.Visibility);
            Assert.AreEqual(Visibility.Visible, interpDataTab.Visibility);
            Assert.AreEqual("Scene Group (2)", window.SceneGroupTabHeader);
            Assert.AreEqual(2, window.SceneGroupAttachedNodes.Count);
            Assert.AreSame(ashBinkGroup, window.SceneGroupAttachedNodes[0].Export);
            Assert.AreEqual(1, window.SceneGroupAttachedNodes[0].Children.Count);
            Assert.AreSame(ashDirectorGroup, window.SceneGroupAttachedNodes[1].Export);

            // CurrentObjects filter matches by GroupName subtitle too
            var objectSearch = (SearchBox)window.FindName("CurrentObjectsSearchBox");
            ((TextBox)objectSearch.FindName("searchBox")).Text = "FlashBack_Ash";
            FlushLayout(window);
            Assert.AreEqual(Visibility.Visible, ((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(ashCard)).Visibility);
            Assert.AreEqual(Visibility.Visible, ((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(ashNodeObj)).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(liaraCard)).Visibility);
            objectSearch.Clear();
            FlushLayout(window);

            // Selecting SFXSceneShopNodeStart hides the Scene Group tab
            var startObj = window.CurrentObjects.Single(o => o.Export == startNode);
            list.SelectedItem = startObj;
            FlushLayout(window);
            Assert.AreEqual(Visibility.Collapsed, sceneGroupTab.Visibility);
        }
        finally
        {
            window.DisposeEmbeddedContent();
            window.Close();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            settingsLoaded.SetValue(null, previousLoaded);
            Settings.SequenceEditor_UseSavedViews = previousUseSavedViews;
        }
    }

    private static IMEPackage BuildSampleSceneShopPackage(
        out ExportEntry interpData,
        out ExportEntry gameData,
        out ExportEntry sharedGroup,
        out ExportEntry ashScene,
        out ExportEntry ashBinkGroup,
        out ExportEntry ashDirectorGroup,
        out ExportEntry liaraScene,
        out ExportEntry liaraBinkGroup,
        out ExportEntry ashSceneNode,
        out ExportEntry startNode)
    {
        IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SceneShopViewerTest.pcc", MEGame.LE3);
        ExportEntry sequence = package.CreateExport("Main_Sequence", "Sequence", indexed: false);
        interpData = package.CreateExport("InterpData_0", "InterpData", sequence, indexed: false);
        sequence.WriteProperty(new ArrayProperty<ObjectProperty>("SequenceObjects") { new(interpData.UIndex) });

        sharedGroup = package.CreateExport("InterpGroup_Shared", "InterpGroup", interpData, indexed: false);
        sharedGroup.WriteProperty(new NameProperty("SharedCamera", "GroupName"));

        ashScene = package.CreateExport("SFXSceneGroup_53", "SFXSceneGroup", interpData, indexed: false);
        ashScene.WriteProperties(new PropertyCollection
        {
            new NameProperty("FlashBack_Ash_R", "GroupName"),
            new FloatProperty(3.11f, "m_fSceneLength"),
        });

        ashBinkGroup = package.CreateExport("InterpGroup_106", "InterpGroup", interpData, indexed: false);
        ExportEntry ashBinkTrack = package.CreateExport("SFXInterpTrackMovieBink_0", "SFXInterpTrackMovieBink", ashBinkGroup, indexed: false);
        ashBinkTrack.WriteProperty(new StrProperty("End03_Flashback_Ash_R", "m_sMovieName"));
        ashBinkGroup.WriteProperties(new PropertyCollection
        {
            new NameProperty("Ash_R_Bin", "GroupName"),
            new BoolProperty(true, "bIsParented"),
            new ArrayProperty<ObjectProperty>("InterpTracks") { new(ashBinkTrack.UIndex) },
        });

        ashDirectorGroup = package.CreateExport("InterpGroupDirector_0", "InterpGroupDirector", interpData, indexed: false);
        ExportEntry dirTrack = package.CreateExport("InterpTrackDirector_0", "InterpTrackDirector", ashDirectorGroup, indexed: false);
        ashDirectorGroup.WriteProperties(new PropertyCollection
        {
            new BoolProperty(true, "bIsParented"),
            new ArrayProperty<ObjectProperty>("InterpTracks") { new(dirTrack.UIndex) },
        });

        liaraScene = package.CreateExport("SFXSceneGroup_55", "SFXSceneGroup", interpData, indexed: false);
        liaraScene.WriteProperties(new PropertyCollection
        {
            new NameProperty("FlashBack_Liara_R", "GroupName"),
            new FloatProperty(2.95f, "m_fSceneLength"),
        });

        liaraBinkGroup = package.CreateExport("InterpGroup_104", "InterpGroup", interpData, indexed: false);
        ExportEntry liaraBinkTrack = package.CreateExport("SFXInterpTrackMovieBink_1", "SFXInterpTrackMovieBink", liaraBinkGroup, indexed: false);
        liaraBinkTrack.WriteProperty(new StrProperty("End03_Flashback_Liara_R", "m_sMovieName"));
        liaraBinkGroup.WriteProperties(new PropertyCollection
        {
            new NameProperty("Liara_R_Bink", "GroupName"),
            new BoolProperty(true, "bIsParented"),
            new ArrayProperty<ObjectProperty>("InterpTracks") { new(liaraBinkTrack.UIndex) },
        });

        interpData.WriteProperty(new ArrayProperty<ObjectProperty>("InterpGroups")
        {
            new(sharedGroup.UIndex),
            new(ashScene.UIndex),
            new(ashBinkGroup.UIndex),
            new(ashDirectorGroup.UIndex),
            new(liaraScene.UIndex),
            new(liaraBinkGroup.UIndex),
        });

        gameData = package.CreateExport("SFXSceneShopGameData_0", "SFXSceneShopGameData", interpData, indexed: false);
        startNode = package.CreateExport("SFXSceneShopNodeStart_0", "SFXSceneShopNodeStart", gameData, indexed: false);
        ashSceneNode = package.CreateExport("SFXSceneShopNodeScene_7", "SFXSceneShopNodeScene", gameData, indexed: false);
        ExportEntry liaraSceneNode = package.CreateExport("SFXSceneShopNodeScene_8", "SFXSceneShopNodeScene", gameData, indexed: false);

        ashSceneNode.WriteProperty(new ObjectProperty(ashScene.UIndex, "m_pLinkedScene"));
        liaraSceneNode.WriteProperty(new ObjectProperty(liaraScene.UIndex, "m_pLinkedScene"));
        gameData.WriteProperty(new ArrayProperty<ObjectProperty>("m_aNodes")
        {
            new(startNode.UIndex),
            new(ashSceneNode.UIndex),
            new(liaraSceneNode.UIndex),
        });

        return package;
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }
}
