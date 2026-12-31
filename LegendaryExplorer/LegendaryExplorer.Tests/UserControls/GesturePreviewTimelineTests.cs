using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkeletalMesh = LegendaryExplorerCore.Unreal.BinaryConverters.SkeletalMesh;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class GesturePreviewTimelineTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void TerminationOnlyKeyStopsEveryEarlierGesture()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GestureTimelineTest.pcc", MEGame.LE3);
        ExportEntry firstAnimation = CreateAnimation(package, "FirstAnimation", 10);
        ExportEntry secondAnimation = CreateAnimation(package, "SecondAnimation", 10);
        var animations = new List<GesturePreviewExportLoader.GestureAnimationItem>
        {
            CreateGesture(0, 0, firstAnimation),
            CreateGesture(1, 2, secondAnimation),
            new()
            {
                GestureIndex = 2,
                Time = 4,
                SlotOrder = 3,
                SlotName = "Control",
                SetName = "None",
                AnimationName = "None",
                Settings = new GesturePreviewExportLoader.GesturePlaybackSettings
                {
                    TerminateAllGestures = true,
                },
                IsControlMarker = true,
            },
        };

        List<AnimationPreviewControl.AnimationTimelineClip> timeline = BuildPlaybackTimeline(animations);

        Assert.HasCount(2, timeline);
        Assert.IsTrue(timeline.All(clip => Math.Abs(clip.EndTime - 4) < 0.0001f));
    }

    [TestMethod]
    public void ChainedKeyReplacesTheImmediatelyPreviousGesture()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GestureChainTest.pcc", MEGame.LE3);
        ExportEntry firstAnimation = CreateAnimation(package, "FirstAnimation", 10);
        ExportEntry chainedAnimation = CreateAnimation(package, "ChainedAnimation", 10);
        var animations = new List<GesturePreviewExportLoader.GestureAnimationItem>
        {
            CreateGesture(0, 0, firstAnimation),
            CreateGesture(1, 3, chainedAnimation, chainToPrevious: true),
        };

        List<AnimationPreviewControl.AnimationTimelineClip> timeline = BuildPlaybackTimeline(animations);

        Assert.HasCount(2, timeline);
        Assert.AreEqual(3, timeline.Single(clip => clip.AnimationExport == firstAnimation).EndTime, 0.0001f);
        Assert.AreEqual(13, timeline.Single(clip => clip.AnimationExport == chainedAnimation).EndTime, 0.0001f);
    }

    [TestMethod]
    public void EveryBioGestureDataEntryIsScheduledCompletelyWithTheStartingPoseAsItsBaseLayer()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("MultiGestureTest.pcc", MEGame.LE3);
        ExportEntry startingPose = CreateAnimation(package, "StartingPose", 3);
        ExportEntry first = CreateAnimation(package, "First", 10);
        ExportEntry second = CreateAnimation(package, "Second", 10);
        ExportEntry third = CreateAnimation(package, "Third", 10);
        ExportEntry fourth = CreateAnimation(package, "Fourth", 10);
        var animations = new List<GesturePreviewExportLoader.GestureAnimationItem>
        {
            new()
            {
                Time = 0,
                SlotOrder = -1,
                SlotName = "Starting Pose",
                SetName = "PoseSet",
                AnimationName = startingPose.ObjectName,
                AnimationExport = startingPose,
                Settings = new GesturePreviewExportLoader.GesturePlaybackSettings(),
            },
            CreateGesture(0, 0, first),
            CreateGesture(1, 4.417f, second, chainToPrevious: true),
            CreateGesture(2, 4.458f, third),
            CreateGesture(3, 4.5f, fourth),
        };

        List<AnimationPreviewControl.AnimationTimelineClip> timeline = BuildPlaybackTimeline(animations);

        Assert.HasCount(5, timeline);
        Assert.IsTrue(timeline.Single(clip => clip.AnimationExport == startingPose).IsBaseLayer);
        Assert.IsTrue(timeline.Where(clip => clip.AnimationExport != startingPose)
            .All(clip => !clip.UseMotionBoneMask));
        CollectionAssert.AreEquivalent(new[] { first, second, third, fourth }, timeline
            .Where(clip => clip.AnimationExport != startingPose)
            .Select(clip => clip.AnimationExport)
            .ToArray());
    }

    [TestMethod]
    public void GestureWithoutStartingPoseAnimatesTheCompleteSkeleton()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StandaloneGestureTest.pcc", MEGame.LE3);
        ExportEntry gestureAnimation = CreateAnimation(package, "StandaloneGesture", 2);

        List<AnimationPreviewControl.AnimationTimelineClip> timeline = BuildPlaybackTimeline(
        [
            CreateGesture(0, 0, gestureAnimation),
        ]);

        Assert.HasCount(1, timeline);
        Assert.IsFalse(timeline[0].UseMotionBoneMask);
        Assert.IsFalse(timeline[0].IsBaseLayer);
    }

    [TestMethod]
    public void ConversationPoseLoopsUntilTheNodeEndsWithoutExtendingGestures()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PersistentPoseTest.pcc", MEGame.LE3);
        ExportEntry wallLeanPose = CreateAnimation(package, "WallLeanPose", 5);
        ExportEntry headGesture = CreateAnimation(package, "HeadGesture", 1);
        var animations = new List<GesturePreviewExportLoader.GestureAnimationItem>
        {
            CreatePose(0, 0, wallLeanPose),
            CreateGesture(1, 3.8f, headGesture),
        };

        List<AnimationPreviewControl.AnimationTimelineClip> timeline =
            BuildPlaybackTimelineWithBaseLayer(animations, playbackDuration: 5.467f);

        AnimationPreviewControl.AnimationTimelineClip poseClip =
            timeline.Single(clip => clip.AnimationExport == wallLeanPose);
        AnimationPreviewControl.AnimationTimelineClip gestureClip =
            timeline.Single(clip => clip.AnimationExport == headGesture);
        Assert.AreEqual(5.467f, poseClip.EndTime, 0.0001f);
        Assert.IsTrue(poseClip.Loop);
        Assert.IsTrue(poseClip.IsBaseLayer);
        Assert.AreEqual(0, poseClip.BlendOutDuration, 0.0001f);
        Assert.AreEqual(4.8f, gestureClip.EndTime, 0.0001f);
        Assert.IsFalse(gestureClip.Loop);
    }

    [TestMethod]
    public void PoseTransitionBlendsOutInsteadOfHardCuttingToThePose()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PoseTransitionTest.pcc", MEGame.LE3);
        ExportEntry wallLeanPose = CreateAnimation(package, "WallLeanPose", 5);
        ExportEntry wallLeanEnter = CreateAnimation(package, "WallLeanEnter", 4.3333335f);
        var settings = new GesturePreviewExportLoader.GesturePlaybackSettings
        {
            StartBlendDuration = 0.1f,
            EndBlendDuration = 0.1f,
        };
        var animations = new List<GesturePreviewExportLoader.GestureAnimationItem>
        {
            new()
            {
                GestureIndex = 0,
                Time = 0,
                SlotOrder = 0,
                SlotName = "Pose",
                AnimationExport = wallLeanPose,
                Settings = settings,
            },
            new()
            {
                GestureIndex = 0,
                Time = 0,
                SlotOrder = 2,
                SlotName = "Transition",
                AnimationExport = wallLeanEnter,
                Settings = settings,
            },
        };

        List<AnimationPreviewControl.AnimationTimelineClip> timeline =
            BuildPlaybackTimelineWithBaseLayer(animations, playbackDuration: 5.467f);

        AnimationPreviewControl.AnimationTimelineClip transition =
            timeline.Single(clip => clip.AnimationExport == wallLeanEnter);
        AnimationPreviewControl.AnimationTimelineClip pose =
            timeline.Single(clip => clip.AnimationExport == wallLeanPose);
        Assert.IsTrue(transition.IsTransition);
        Assert.AreEqual(0.1f, transition.BlendInDuration, 0.0001f);
        Assert.AreEqual(0.1f, transition.BlendOutDuration, 0.0001f);
        Assert.AreEqual(4.3333335f, transition.EndTime, 0.0001f);
        Assert.AreEqual(4.2333335f, pose.StartTime, 0.0001f);
        Assert.AreEqual(0, pose.BlendInDuration, 0.0001f);
        Assert.AreEqual(0, pose.AnimationStartTime, 0.0001f);
    }

    [TestMethod]
    public void PoseTransitionPreservesTheIncomingNegativeTimeGesture()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PoseTransitionPrerollTest.pcc", MEGame.LE3);
        ExportEntry wanderSouth = CreateAnimation(package, "WanderSouth", 8.333333f);
        ExportEntry wallLeanPose = CreateAnimation(package, "WallLeanPose", 5);
        ExportEntry wallLeanEnter = CreateAnimation(package, "WallLeanEnter", 4.3333335f);
        var incomingSettings = new GesturePreviewExportLoader.GesturePlaybackSettings
        {
            StartOffset = 5.5f,
            EndBlendDuration = 0.1f,
        };
        var transitionSettings = new GesturePreviewExportLoader.GesturePlaybackSettings
        {
            StartBlendDuration = 0.1f,
            EndBlendDuration = 0.1f,
        };
        var animations = new List<GesturePreviewExportLoader.GestureAnimationItem>
        {
            new()
            {
                GestureIndex = 0,
                Time = -1.5f,
                SlotOrder = 1,
                SlotName = "Gesture",
                AnimationExport = wanderSouth,
                Settings = incomingSettings,
            },
            new()
            {
                GestureIndex = 1,
                Time = 0,
                SlotOrder = 0,
                SlotName = "Pose",
                AnimationExport = wallLeanPose,
                Settings = transitionSettings,
            },
            new()
            {
                GestureIndex = 1,
                Time = 0,
                SlotOrder = 2,
                SlotName = "Transition",
                AnimationExport = wallLeanEnter,
                Settings = transitionSettings,
            },
        };

        List<AnimationPreviewControl.AnimationTimelineClip> timeline =
            BuildPlaybackTimelineWithBaseLayer(animations, playbackDuration: 5.467f);

        AnimationPreviewControl.AnimationTimelineClip incoming =
            timeline.Single(clip => clip.AnimationExport == wanderSouth);
        AnimationPreviewControl.AnimationTimelineClip transition =
            timeline.Single(clip => clip.AnimationExport == wallLeanEnter);
        Assert.AreEqual(-1.5f, incoming.StartTime, 0.0001f);
        Assert.AreEqual(1.333333f, incoming.EndTime, 0.0001f);
        Assert.AreEqual(5.5f, incoming.AnimationStartTime, 0.0001f);
        Assert.AreEqual(0, transition.StartTime, 0.0001f);
    }

    [TestMethod]
    public void MatchingStartingPoseContinuesTheInheritedConversationPhase()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PoseContinuationTest.pcc", MEGame.LE3);
        ExportEntry wallLeanPose = CreateAnimation(package, "WallLeanPose", 5);
        float e22EndPhase = CurveEditor3D.ResolveGestureAnimationTime(5.467f, 0, 0, 5, 1, loop: true);

        float? r22StartPhase = CurveEditor3D.ResolveMatchingStartingPoseTime(wallLeanPose,
            startingPoseDuration: 5, inheritedAnimation: wallLeanPose,
            inheritedAnimationTime: e22EndPhase);

        Assert.AreEqual(0.467f, e22EndPhase, 0.0001f);
        Assert.IsTrue(r22StartPhase.HasValue);
        Assert.AreEqual(e22EndPhase, r22StartPhase.Value, 0.0001f);
        Assert.AreEqual(e22EndPhase, CurveEditor3D.ResolveMatchingStartingPoseTime(wallLeanPose,
            startingPoseDuration: 5, inheritedAnimation: wallLeanPose,
            inheritedAnimationTime: e22EndPhase));
    }

    [TestMethod]
    public void MatchingStartingPoseSurvivesAnimationPackageReload()
    {
        using IMEPackage firstPackage =
            MEPackageHandler.CreateMemoryEmptyPackage("ReloadedPoseSet.pcc", MEGame.LE3);
        using IMEPackage reopenedPackage =
            MEPackageHandler.CreateMemoryEmptyPackage("ReloadedPoseSet.pcc", MEGame.LE3);
        ExportEntry outgoingPose = CreateAnimation(firstPackage, "WallLeanPose", 5);
        ExportEntry incomingPose = CreateAnimation(reopenedPackage, "WallLeanPose", 5);

        Assert.AreNotSame(outgoingPose.FileRef, incomingPose.FileRef);
        Assert.AreEqual(outgoingPose.UIndex, incomingPose.UIndex);
        Assert.AreEqual(outgoingPose.FileRef.FilePath, incomingPose.FileRef.FilePath);
        Assert.AreEqual(0.467f, CurveEditor3D.ResolveMatchingStartingPoseTime(incomingPose,
            startingPoseDuration: 5, inheritedAnimation: outgoingPose,
            inheritedAnimationTime: 0.467f));
    }

    [TestMethod]
    public void ConversationStartingPoseWithoutGestureKeysUsesTheNodeDuration()
    {
        (float start, float end) = CurveEditor3D.ResolveStartingPoseTimelineRange(
            [], playbackDuration: 2.08f, animationStart: 0.5f, animationSequenceLength: 3);

        Assert.AreEqual(0, start, 0.0001f);
        Assert.AreEqual(2.08f, end, 0.0001f);
    }

    [TestMethod]
    public void StartingPoseWithoutGestureKeysFallsBackToItsRemainingAnimationLength()
    {
        (float start, float end) = CurveEditor3D.ResolveStartingPoseTimelineRange(
            [], playbackDuration: null, animationStart: 0.5f, animationSequenceLength: 3);

        Assert.AreEqual(0, start, 0.0001f);
        Assert.AreEqual(2.5f, end, 0.0001f);
    }

    [TestMethod]
    public void FindDefaultMeshSelectsMirandaFromOfficialDlcOverTaliFallback()
    {
        var db = new AssetDB(
            MEGame.LE3,
            DateTime.UtcNow.ToString("O"),
            AssetDatabaseWindow.dbCurrentBuild,
            [
                new FileNameDirKeyPair("BioH_Exp3_Miranda_0.pcc", 1),
                new FileNameDirKeyPair("BioH_Tali_00.pcc", 2),
                new FileNameDirKeyPair("BioH_Miranda_Mod.pcc", 3),
            ],
            ["Unknown", "DLC_EXP_Pack003_Base", "BioGame", "DLC_MOD_Custom"]);

        var mirandaBody = new MeshRecord(PreviewActorModelDefaults.BodyMeshName, true, false, 0);
        mirandaBody.Usages.Add(new MeshUsage(2, 10, true));
        mirandaBody.Usages.Add(new MeshUsage(0, 2275, false));

        var taliBody = new MeshRecord("QRN_ARM_TLIa_MDL", true, false, 0);
        taliBody.Usages.Add(new MeshUsage(1, 50, false));

        MeshRecord chosen = PreviewActorModelDefaults.FindDefaultMesh(
            [taliBody, mirandaBody], db, PreviewActorModelComponent.Body, MEGame.LE3);
        Assert.AreSame(mirandaBody, chosen,
            "Miranda's body in official DLC (DLC_EXP_Pack003_Base) must be chosen over the Tali fallback.");

        List<MeshUsage> orderedUsages = PreviewActorModelDefaults.GetUsages(mirandaBody, db, baseGameOnly: false).ToList();
        Assert.AreEqual(0, orderedUsages[0].FileKey, "Official DLC usage must be preferred ahead of mod usages.");
        Assert.AreEqual(2, orderedUsages[1].FileKey);
    }

    [STATestMethod]
    public void StringSelectorDialogShowsMeshPreviewPaneOnlyWhenResolverProvided()
    {
        EnsureApplicationResources();
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("StringSelectorPreviewTest.pcc", MEGame.LE3);
        ExportEntry skelMesh = CreateMinimalSkeletalMesh(pkg, "HMF_ARM_MIRa_MDL");

        ConstructorInfo ctor = typeof(StringSelectorDialog).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        FieldInfo meshPreviewField = typeof(StringSelectorDialog).GetField("_meshPreview", BindingFlags.Instance | BindingFlags.NonPublic)!;

        // Without resolver: no MeshRenderer created and preview pane stays collapsed
        var plainItems = new[] { new StringSelectorItem("A", "A"), new StringSelectorItem("B", "B") };
        var plainDlg = (StringSelectorDialog)ctor.Invoke([null, "Pick", "Plain", plainItems, "A", false, null]);
        Assert.IsNull(meshPreviewField.GetValue(plainDlg), "Plain StringSelectorDialog must not instantiate MeshRenderer.");
        Assert.AreEqual(Visibility.Collapsed, ((UIElement)plainDlg.FindName("MeshPreviewPane")).Visibility);

        // With resolver: MeshRenderer is created in the right pane and loads/unloads on selection
        Func<string, StringSelectorMeshSource> resolver = name =>
            name == "HMF_ARM_MIRa_MDL" ? new StringSelectorMeshSource(LocalExport: skelMesh) : null;
        var meshItems = new[]
        {
            new StringSelectorItem(PreviewActorModelDefaults.NoneMeshName, PreviewActorModelDefaults.NoneMeshName),
            new StringSelectorItem("HMF_ARM_MIRa_MDL", "HMF_ARM_MIRa_MDL"),
        };
        var previewDlg = (StringSelectorDialog)ctor.Invoke([null, "Pick mesh", "Select Body Model", meshItems, "HMF_ARM_MIRa_MDL", false, resolver]);
        try
        {
            Assert.IsNotNull(meshPreviewField.GetValue(previewDlg), "Mesh-preview StringSelectorDialog must create a MeshRenderer.");
            Assert.AreEqual(Visibility.Visible, ((UIElement)previewDlg.FindName("MeshPreviewPane")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((UIElement)previewDlg.FindName("PreviewSplitter")).Visibility);

            MethodInfo updatePreview = typeof(StringSelectorDialog).GetMethod("UpdateMeshPreviewAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var loadTask = (Task)updatePreview.Invoke(previewDlg, ["HMF_ARM_MIRa_MDL", 0])!;
            loadTask.GetAwaiter().GetResult();
            var renderer = (MeshRenderer)meshPreviewField.GetValue(previewDlg)!;
            Assert.AreSame(skelMesh, renderer.CurrentLoadedExport);

            var clearTask = (Task)updatePreview.Invoke(previewDlg, [PreviewActorModelDefaults.NoneMeshName, 0])!;
            clearTask.GetAwaiter().GetResult();
            Assert.IsNull(renderer.CurrentLoadedExport);
        }
        finally
        {
            MethodInfo closing = typeof(StringSelectorDialog).GetMethod("Window_Closing", BindingFlags.Instance | BindingFlags.NonPublic)!;
            closing.Invoke(previewDlg, [previewDlg, new System.ComponentModel.CancelEventArgs()]);
            Assert.IsNull(meshPreviewField.GetValue(previewDlg));
        }
    }

    [STATestMethod]
    public void GesturePreviewLoaderRegressionChecks()
    {
        EnsureApplicationResources();
        CanParseAndLoadExportHandleNullAndDeferHiddenD3DInit();
        SameGameTrackSwitchPreservesLoadedPreviewMeshAndAnimTimeTracksActiveItem();
        NonFinitePlaybackSettingsAreSanitized();
    }

    private static void CanParseAndLoadExportHandleNullAndDeferHiddenD3DInit()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GesturePreviewNullTest.pcc", MEGame.LE3);
        ExportEntry track = package.CreateExport("BioEvtSysTrackGesture_0", "BioEvtSysTrackGesture", indexed: false);

        using var loader = new GesturePreviewExportLoader();
        Assert.IsFalse(loader.CanParse(null));
        Assert.IsTrue(loader.CanParse(track));

        loader.LoadExport(track);
        Assert.AreSame(track, loader.CurrentLoadedExport);

        FieldInfo initiallyLoadedField = typeof(SceneRenderControl).GetField("InitiallyLoaded",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsFalse((bool)initiallyLoadedField.GetValue(loader.AnimPreviewControl.SceneViewer)!,
            "Hidden GesturePreviewExportLoader must not initialize D3D resources before becoming visible.");

        loader.LoadExport(null);
        Assert.IsNull(loader.CurrentLoadedExport);
    }

    private static void SameGameTrackSwitchPreservesLoadedPreviewMeshAndAnimTimeTracksActiveItem()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GestureReuseMeshTest.pcc", MEGame.LE3);
        ExportEntry trackA = package.CreateExport("BioEvtSysTrackGesture_A", "BioEvtSysTrackGesture", indexed: false);
        ExportEntry trackB = package.CreateExport("BioEvtSysTrackGesture_B", "BioEvtSysTrackGesture", indexed: false);
        ExportEntry meshExport = CreateMinimalSkeletalMesh(package, "PreviewBody");

        using var loader = new GesturePreviewExportLoader();
        SceneRenderControl viewport = loader.AnimPreviewControl.SceneViewer;
        var nativeLoaded = typeof(SceneRenderControl)
            .GetMethod("SceneRenderControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<RoutedEventHandler>(viewport);
        viewport.Loaded -= nativeLoaded;
        viewport.Context.CreateResources();
        viewport.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, viewport));

        loader.AnimPreviewControl.LoadSkeletalMesh(meshExport);
        typeof(GesturePreviewExportLoader)
            .GetField("_loadedMeshGame", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(loader, MEGame.LE3);
        SkeletalMesh loadedBefore = loader.AnimPreviewControl.CurrentMesh;
        Assert.IsNotNull(loadedBefore);

        loader.LoadExport(trackA);
        Assert.AreSame(loadedBefore, loader.AnimPreviewControl.CurrentMesh,
            "Loading a gesture track in the same game must reuse the already-loaded preview mesh.");

        loader.LoadExport(trackB);
        Assert.AreSame(loadedBefore, loader.AnimPreviewControl.CurrentMesh,
            "Switching between gesture tracks in the same game must preserve the loaded preview mesh.");

        // Verify zero-allocation AnimTimeChanged selects highest Time <= t with lowest SlotOrder
        var item0 = new GesturePreviewExportLoader.GestureAnimationItem { GestureIndex = 0, Time = 0.5f, SlotOrder = 1, SlotName = "Gesture" };
        var item1Pose = new GesturePreviewExportLoader.GestureAnimationItem { GestureIndex = 1, Time = 2.0f, SlotOrder = 0, SlotName = "Pose" };
        var item1Gesture = new GesturePreviewExportLoader.GestureAnimationItem { GestureIndex = 1, Time = 2.0f, SlotOrder = 1, SlotName = "Gesture" };
        typeof(GesturePreviewExportLoader)
            .GetField("_animations", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(loader, new List<GesturePreviewExportLoader.GestureAnimationItem> { item0, item1Pose, item1Gesture });

        MethodInfo onTimeChanged = typeof(GesturePreviewExportLoader)
            .GetMethod("AnimPreviewControl_AnimTimeChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
        onTimeChanged.Invoke(loader, [1.0f]);
        Assert.AreSame(item0, loader.SelectedAnimation);

        onTimeChanged.Invoke(loader, [2.5f]);
        Assert.AreSame(item1Pose, loader.SelectedAnimation);
    }

    private static void NonFinitePlaybackSettingsAreSanitized()
    {
        var props = new PropertyCollection
        {
            new FloatProperty(float.NaN, "fPlayRate"),
            new FloatProperty(float.NaN, "fStartOffset"),
            new FloatProperty(-3f, "fEndOffset"),
            new FloatProperty(float.PositiveInfinity, "fWeight"),
            new FloatProperty(float.NaN, "fTransBlendTime"),
        };

        MethodInfo readSettings = typeof(GesturePreviewExportLoader)
            .GetMethod("ReadPlaybackSettings", BindingFlags.Static | BindingFlags.NonPublic)!;
        var settings = (GesturePreviewExportLoader.GesturePlaybackSettings)readSettings.Invoke(
            null, [props, float.NaN, -1f])!;

        Assert.IsTrue(float.IsFinite(settings.PlayRate) && settings.PlayRate > 0f);
        Assert.AreEqual(0f, settings.StartOffset);
        Assert.AreEqual(0f, settings.EndOffset);
        Assert.AreEqual(0f, settings.StartBlendDuration);
        Assert.AreEqual(0f, settings.EndBlendDuration);
        Assert.AreEqual(0f, settings.Weight);
        Assert.AreEqual(0f, settings.TransitionBlendTime);
    }

    private static void EnsureApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PackageEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (Application.Current.Resources.Count == 0)
        {
            Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }
        SyntaxInfo.LoadFromSettings();
    }

    private static ExportEntry CreateMinimalSkeletalMesh(IMEPackage package, string name)
    {
        ExportEntry export = package.CreateExport(name, "SkeletalMesh", indexed: false);
        GPUSkinVertex MakeVertex(Vector3 pos) => new()
        {
            Position = pos,
            TangentX = (PackedNormal)new Vector4(1, 0, 0, 1),
            TangentZ = (PackedNormal)new Vector4(0, 0, 1, -1),
            InfluenceWeights = new Influences(255, 0, 0, 0),
            UV = Vector2.Zero,
        };
        var binary = SkeletalMesh.Create();
        binary.RefSkeleton = [new MeshBone { Name = "root", Orientation = Quaternion.Identity, ParentIndex = 0 }];
        binary.LODModels =
        [
            new StaticLODModel
            {
                Sections = [],
                IndexBuffer = [0, 1, 2],
                ShadowIndices = [],
                ActiveBoneIndices = [0],
                ShadowTriangleDoubleSided = [],
                Chunks = [new SkelMeshChunk { RigidVertices = [], SoftVertices = [], BoneMap = [0], NumSoftVertices = 3, MaxBoneInfluences = 1 }],
                NumVertices = 3,
                Edges = [],
                RequiredBones = [0],
                RawPointIndices = [],
                VertexBufferGPUSkin = new SkeletalMeshVertexBuffer
                {
                    NumTexCoords = 1,
                    VertexData = [MakeVertex(Vector3.UnitX), MakeVertex(Vector3.UnitY), MakeVertex(Vector3.UnitZ)],
                },
            },
        ];
        export.WriteBinary(binary);
        return export;
    }

    private static ExportEntry CreateAnimation(IMEPackage package, string name, float duration)
    {
        ExportEntry animation = package.CreateExport(name, "AnimSequence", indexed: false);
        animation.WriteProperty(new FloatProperty(duration, "SequenceLength"));
        return animation;
    }

    private static GesturePreviewExportLoader.GestureAnimationItem CreateGesture(int index, float time,
        ExportEntry animation, bool chainToPrevious = false) => new()
    {
        GestureIndex = index,
        Time = time,
        SlotOrder = 1,
        SlotName = "Gesture",
        SetName = "TestSet",
        AnimationName = animation.ObjectName,
        AnimationExport = animation,
        Settings = new GesturePreviewExportLoader.GesturePlaybackSettings
        {
            ChainToPrevious = chainToPrevious,
        },
    };

    private static GesturePreviewExportLoader.GestureAnimationItem CreatePose(int index, float time,
        ExportEntry animation) => new()
    {
        GestureIndex = index,
        Time = time,
        SlotOrder = 0,
        SlotName = "Pose",
        SetName = "TestSet",
        AnimationName = animation.ObjectName,
        AnimationExport = animation,
        Settings = new GesturePreviewExportLoader.GesturePlaybackSettings
        {
            EndBlendDuration = 0.1f,
        },
    };

    private static List<AnimationPreviewControl.AnimationTimelineClip> BuildPlaybackTimeline(
        List<GesturePreviewExportLoader.GestureAnimationItem> animations)
    {
        MethodInfo method = typeof(GesturePreviewExportLoader).GetMethod("BuildPlaybackTimeline",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        return (List<AnimationPreviewControl.AnimationTimelineClip>)method.Invoke(null, [animations]);
    }

    private static List<AnimationPreviewControl.AnimationTimelineClip> BuildPlaybackTimelineWithBaseLayer(
        List<GesturePreviewExportLoader.GestureAnimationItem> animations, float playbackDuration)
    {
        MethodInfo method = typeof(GesturePreviewExportLoader).GetMethod("BuildPlaybackTimelineWithBaseLayer",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.IsNotNull(method);
        return (List<AnimationPreviewControl.AnimationTimelineClip>)method.Invoke(null,
            [animations, false, playbackDuration]);
    }
}
