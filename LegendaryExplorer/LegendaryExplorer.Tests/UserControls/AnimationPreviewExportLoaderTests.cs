using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FontAwesome5;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SkeletalMesh = LegendaryExplorerCore.Unreal.BinaryConverters.SkeletalMesh;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class AnimationPreviewExportLoaderTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void CanParseMatchesLiveAnimSequenceAndAmbPerfExcludingDefaults()
    {
        EnsureApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AnimPreviewCanParseTest.pcc", MEGame.LE3);
        ExportEntry animSeq = CreateExport(package, "AnimSequence", "TestAnimSeq");
        ExportEntry defaultAnimSeq = CreateExport(package, "AnimSequence", "Default__AnimSequence", isDefaultObject: true);
        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "TestAmbPerf");
        ExportEntry defaultAmbPerf = CreateExport(package, "SFXAmbPerfGameData", "Default__SFXAmbPerfGameData", isDefaultObject: true);
        ExportEntry animSet = CreateExport(package, "BioDynamicAnimSet", "TestAnimSet");
        ExportEntry skelMesh = CreateExport(package, "SkeletalMesh", "TestMesh");

        using var loader = new AnimationPreviewExportLoader();
        Assert.IsTrue(loader.CanParse(animSeq));
        Assert.IsTrue(loader.CanParse(ambPerf));
        Assert.IsFalse(loader.CanParse(defaultAnimSeq));
        Assert.IsFalse(loader.CanParse(defaultAmbPerf));
        Assert.IsFalse(loader.CanParse(animSet));
        Assert.IsFalse(loader.CanParse(skelMesh));
        Assert.IsFalse(loader.CanParse(null));
    }

    [TestMethod]
    public void BuildStepSequenceWalksPoseGraphLiveWithoutDatabase()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AmbPerfPoseGraphTest.pcc", MEGame.LE3);
        ExportEntry idleA = CreateAnimSequence(package, "IdleA");
        ExportEntry transAB = CreateAnimSequence(package, "TransAB");
        ExportEntry transLowChance = CreateAnimSequence(package, "TransLow");
        ExportEntry idleB = CreateAnimSequence(package, "IdleB");

        ExportEntry animSet = CreateAnimSet(package, "AmbSet_A", "OrigAmbSet", [idleA, transAB, transLowChance, idleB]);

        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "LiveAmbPerf");
        var pose0 = new StructProperty("SFXAPGDPose", new PropertyCollection
        {
            new NameProperty("OrigAmbSet", "mAnimSet"),
            new NameProperty("IdleA", "mAnimSeq"),
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigAmbSet", "mAnimSet"),
                    new NameProperty("TransLow", "mAnimSeq"),
                    new IntProperty(10, "nPlayChance"),
                    new FloatProperty(0.1f, "fBlendTime"),
                    new IntProperty(1, "nDestPoseIndex"),
                }),
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigAmbSet", "mAnimSet"),
                    new NameProperty("TransAB", "mAnimSeq"),
                    new IntProperty(80, "nPlayChance"),
                    new FloatProperty(0.35f, "fBlendTime"),
                    new IntProperty(1, "nDestPoseIndex"),
                }),
            ], "aTrans"),
        });

        var pose1 = new StructProperty("SFXAPGDPose", new PropertyCollection
        {
            new NameProperty("OrigAmbSet", "mAnimSet"),
            new NameProperty("IdleB", "mAnimSeq"),
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigAmbSet", "mAnimSet"),
                    new NameProperty("IdleB", "mAnimSeq"), // same as idleB; should be skipped
                    new IntProperty(100, "nPlayChance"),
                    new FloatProperty(0.2f, "fBlendTime"),
                    new IntProperty(0, "nDestPoseIndex"), // cycle back to pose 0
                }),
            ], "aTrans"),
        });

        ambPerf.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<ObjectProperty>([new ObjectProperty(animSet.UIndex)], "m_aAnimsets"),
            new IntProperty(0, "m_nStartPoseIndex"),
            new ArrayProperty<StructProperty>([pose0, pose1], "m_aPoses"),
        });

        using var cache = new PackageCache();
        List<AmbPerfStep> steps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);

        Assert.HasCount(3, steps);
        Assert.AreSame(idleA, steps[0].AnimExport);
        Assert.AreEqual(0f, steps[0].BlendInTime, 0.0001f);
        Assert.AreSame(transAB, steps[1].AnimExport);
        Assert.AreEqual(0.35f, steps[1].BlendInTime, 0.0001f);
        Assert.AreSame(idleB, steps[2].AnimExport);
        Assert.AreEqual(0.25f, steps[2].BlendInTime, 0.0001f);
    }

    [TestMethod]
    public void BuildStepSequenceResolvesChildAndPackageFallbackAnimSetsWithoutPollutingEmptyPoseFallback()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AmbPerfChildAndFallbackTest.pcc", MEGame.LE3);
        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "ChildAmbPerf");
        ExportEntry childAnim = CreateAnimSequence(package, "ChildIdle");
        ExportEntry childSet = CreateAnimSet(package, "ChildSet", "ChildOrigSet", [childAnim], parent: ambPerf);

        // Unrelated animset elsewhere in the same package
        ExportEntry unrelatedAnim = CreateAnimSequence(package, "UnrelatedIdle");
        CreateAnimSet(package, "UnrelatedSet", "UnrelatedOrigSet", [unrelatedAnim]);

        // Empty poses -> should fall back ONLY to childSet's sequences, not unrelatedAnim
        using var cache = new PackageCache();
        List<AmbPerfStep> fallbackSteps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);
        Assert.HasCount(1, fallbackSteps);
        Assert.AreSame(childAnim, fallbackSteps[0].AnimExport);

        // Explicit pose referencing the package-local UnrelatedOrigSet should still resolve live
        ambPerf.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDPose", new PropertyCollection
                {
                    new NameProperty("UnrelatedOrigSet", "mAnimSet"),
                    new NameProperty("UnrelatedIdle", "mAnimSeq"),
                }),
            ], "m_aPoses"),
        });

        List<AmbPerfStep> explicitSteps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);
        Assert.HasCount(1, explicitSteps);
        Assert.AreSame(unrelatedAnim, explicitSteps[0].AnimExport);
        Assert.IsNotNull(childSet);
    }

    [TestMethod]
    public void BuildStepSequenceSanitizesNonFiniteAndNegativeBlendTimes()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AmbPerfBlendSanitizeTest.pcc", MEGame.LE3);
        ExportEntry idleA = CreateAnimSequence(package, "IdleA");
        ExportEntry transAB = CreateAnimSequence(package, "TransAB");
        ExportEntry idleB = CreateAnimSequence(package, "IdleB");
        ExportEntry transBA = CreateAnimSequence(package, "TransBA");
        ExportEntry animSet = CreateAnimSet(package, "AmbSet", "OrigSet", [idleA, transAB, idleB, transBA]);

        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "BlendTestAmbPerf");
        var pose0 = new StructProperty("SFXAPGDPose", new PropertyCollection
        {
            new NameProperty("OrigSet", "mAnimSet"),
            new NameProperty("IdleA", "mAnimSeq"),
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigSet", "mAnimSet"),
                    new NameProperty("TransAB", "mAnimSeq"),
                    new IntProperty(100, "nPlayChance"),
                    new FloatProperty(float.NaN, "fBlendTime"),
                    new IntProperty(1, "nDestPoseIndex"),
                }),
            ], "aTrans"),
        });
        var pose1 = new StructProperty("SFXAPGDPose", new PropertyCollection
        {
            new NameProperty("OrigSet", "mAnimSet"),
            new NameProperty("IdleB", "mAnimSeq"),
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigSet", "mAnimSet"),
                    new NameProperty("TransBA", "mAnimSeq"),
                    new IntProperty(100, "nPlayChance"),
                    new FloatProperty(-0.5f, "fBlendTime"),
                    new IntProperty(0, "nDestPoseIndex"),
                }),
            ], "aTrans"),
        });
        ambPerf.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<ObjectProperty>([new ObjectProperty(animSet.UIndex)], "m_aAnimsets"),
            new IntProperty(0, "m_nStartPoseIndex"),
            new ArrayProperty<StructProperty>([pose0, pose1], "m_aPoses"),
        });

        using var cache = new PackageCache();
        List<AmbPerfStep> steps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);

        Assert.HasCount(4, steps);
        Assert.AreEqual(0f, steps[1].BlendInTime);
        Assert.AreEqual(0f, steps[3].BlendInTime);
    }

    [STATestMethod]
    public void AnimationPreviewControlRegressionChecks()
    {
        EnsureApplicationResources();
        SkinningReusesDynamicGpuBuffersAndLoadsOnlyFirstLod();
        SwitchingFromCrossfadedNonLoopingAnimToNormalAnimResetsLoopingAndBlend();
        NonLoopingCompletionStopsPlaybackAndRewindsOnReplay();
        ReplacingBodyMeshRebindsAdditionalMeshesToNewSkeleton();
    }

    private static void SkinningReusesDynamicGpuBuffersAndLoadsOnlyFirstLod()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("SkinningPerfTest.pcc", MEGame.LE3);
        ExportEntry bodyMesh = CreateSkinnedMeshExport(pkg, "MultiLodBody", ["root", "child"], lodCount: 2);
        ExportEntry anim = CreateSkinnedAnimSequence(pkg, "RotateAnim", ["root", "child"],
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));

        var control = new AnimationPreviewControl();
        try
        {
            InitializePreviewControlViewport(control);
            control.LoadSkeletalMesh(bodyMesh);
            control.LoadAnimSequence(anim);
            control.Play();

            var preview = (ModelPreview<WorldVertex>)typeof(AnimationPreviewControl)
                .GetField("_meshPreview", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
            Assert.HasCount(1, preview.LODs, "AnimationPreviewControl only renders LOD 0 and must not build unused higher LODs.");

            Mesh<WorldVertex> gpuMesh = preview.LODs[0].Mesh;
            Assert.IsTrue(gpuMesh.IsDynamic);
            var initialVertexBuffer = gpuMesh.VertexBuffer;
            var initialIndexBuffer = gpuMesh.IndexBuffer;
            Vector3 initialPos = gpuMesh.Vertices[0].Position;

            control.SceneViewer.Context.Update(0.5f);

            Assert.AreSame(initialVertexBuffer, gpuMesh.VertexBuffer,
                "Per-frame CPU skinning must update dynamic vertex buffers in-place instead of recreating GPU buffers.");
            Assert.AreSame(initialIndexBuffer, gpuMesh.IndexBuffer,
                "Per-frame CPU skinning must never recreate the static index buffer.");
            Assert.IsGreaterThan(0.1f, Vector3.Distance(initialPos, gpuMesh.Vertices[0].Position));
        }
        finally
        {
            control.Dispose();
        }
    }

    private static void SwitchingFromCrossfadedNonLoopingAnimToNormalAnimResetsLoopingAndBlend()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("LoopResetTest.pcc", MEGame.LE3);
        ExportEntry bodyMesh = CreateSkinnedMeshExport(pkg, "Body", ["root", "child"]);
        ExportEntry ambStep1 = CreateSkinnedAnimSequence(pkg, "AmbStep1", ["root", "child"],
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));
        ExportEntry ambStep2 = CreateSkinnedAnimSequence(pkg, "AmbStep2", ["root", "child"],
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
        ExportEntry normalAnim = CreateSkinnedAnimSequence(pkg, "NormalLoopAnim", ["root", "child"],
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f));

        var control = new AnimationPreviewControl();
        try
        {
            InitializePreviewControlViewport(control);
            control.LoadSkeletalMesh(bodyMesh);
            control.LoadAnimSequenceNonLooping(ambStep1);
            control.Play();
            control.SceneViewer.Context.Update(0.5f);
            control.CrossfadeToAnimSequence(ambStep2, 0.5f);

            // Switch to a normal looping AnimSequence
            control.LoadAnimSequence(normalAnim);

            var player = (AnimSequencePlayer)typeof(AnimationPreviewControl)
                .GetField("_animPlayer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
            Assert.IsTrue(player.IsLooping, "Loading a normal AnimSequence must reset IsLooping back to true.");
            Assert.IsFalse(player.IsBlending, "Loading a normal AnimSequence must clear any prior crossfade blend.");

            // Advance past end of animation; looping playback must wrap around and stay playing.
            control.SceneViewer.Context.Update(1.25f);
            Assert.IsTrue(player.IsPlaying);
            Assert.IsLessThan(player.EndTime, player.CurrentTime);
        }
        finally
        {
            control.Dispose();
        }
    }

    private static void NonLoopingCompletionStopsPlaybackAndRewindsOnReplay()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("NonLoopCompleteTest.pcc", MEGame.LE3);
        ExportEntry bodyMesh = CreateSkinnedMeshExport(pkg, "Body", ["root", "child"]);
        ExportEntry anim = CreateSkinnedAnimSequence(pkg, "OneShot", ["root", "child"],
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));

        var control = new AnimationPreviewControl();
        try
        {
            InitializePreviewControlViewport(control);
            control.LoadSkeletalMesh(bodyMesh);
            control.LoadAnimSequenceNonLooping(anim);

            int completedCount = 0;
            control.AnimationCompleted += () => completedCount++;

            control.Play();
            Assert.AreEqual(EFontAwesomeIcon.Solid_Pause, control.PlayPauseIcon);

            control.SceneViewer.Context.Update(1.5f);
            Assert.AreEqual(1, completedCount);
            Assert.AreEqual(EFontAwesomeIcon.Solid_Play, control.PlayPauseIcon,
                "Finished non-looping playback must pause so it stops skinning the final frame every tick.");

            // Pressing Play at EndTime must rewind and replay.
            control.Play();
            Assert.AreEqual(EFontAwesomeIcon.Solid_Pause, control.PlayPauseIcon);
            control.SceneViewer.Context.Update(1.5f);
            Assert.AreEqual(2, completedCount);
        }
        finally
        {
            control.Dispose();
        }
    }

    private static void ReplacingBodyMeshRebindsAdditionalMeshesToNewSkeleton()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("RebindAdditionalMeshTest.pcc", MEGame.LE3);
        ExportEntry bodyA = CreateSkinnedMeshExport(pkg, "BodyA", ["root", "headBone"]);
        ExportEntry bodyB = CreateSkinnedMeshExport(pkg, "BodyB", ["root", "extraBone", "headBone"]);
        ExportEntry headMesh = CreateSkinnedMeshExport(pkg, "Head", ["root", "headBone"], influenceBoneIndex: 1);
        ExportEntry anim = CreateSkinnedAnimSequence(pkg, "HeadMoveAnim", ["root", "extraBone", "headBone"],
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f), animatedBoneIndex: 2);

        var control = new AnimationPreviewControl();
        try
        {
            InitializePreviewControlViewport(control);
            control.LoadSkeletalMesh(PreviewActorModelComponent.Body, bodyA);
            control.LoadSkeletalMesh(PreviewActorModelComponent.Head, headMesh);

            // Replace BodyA with BodyB where headBone is now index 2 instead of index 1
            control.LoadSkeletalMesh(PreviewActorModelComponent.Body, bodyB);
            control.LoadAnimSequence(anim);
            control.AnimSliderValue = 1;

            var additionalDict = (System.Collections.IDictionary)typeof(AnimationPreviewControl)
                .GetField("_additionalMeshComponents", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
            object headComp = additionalDict[PreviewActorModelComponent.Head]!;
            var headPreview = (ModelPreview<WorldVertex>)headComp.GetType().GetProperty("Preview")!.GetValue(headComp)!;
            Vector3 skinnedHeadPos = headPreview.LODs[0].Mesh.Vertices[0].Position;

            // Vertex started at (1, 0, 0); rotating headBone (index 2 on BodyB) by 90 deg around Z must move it away from (1, 0, 0).
            Assert.IsGreaterThan(0.5f, Vector3.Distance(Vector3.UnitX, skinnedHeadPos),
                "Replacing Body must rebind existing Head/Hair meshes against the new Body RefSkeleton.");
        }
        finally
        {
            control.Dispose();
        }
    }

    private static void InitializePreviewControlViewport(AnimationPreviewControl control)
    {
        SceneRenderControl viewport = control.SceneViewer;
        var nativeLoaded = typeof(SceneRenderControl)
            .GetMethod("SceneRenderControl_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<RoutedEventHandler>(viewport);
        viewport.Loaded -= nativeLoaded;
        viewport.Context.CreateResources();
        viewport.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, viewport));
    }

    private static ExportEntry CreateSkinnedMeshExport(IMEPackage package, string name, string[] boneNames,
        int lodCount = 1, byte influenceBoneIndex = 0)
    {
        ExportEntry export = package.CreateExport(name, "SkeletalMesh", indexed: false);
        GPUSkinVertex MakeVertex(Vector3 position) => new()
        {
            Position = position,
            TangentX = (PackedNormal)new Vector4(1, 0, 0, 1),
            TangentZ = (PackedNormal)new Vector4(0, 0, 1, -1),
            InfluenceBones = new Influences(influenceBoneIndex, 0, 0, 0),
            InfluenceWeights = new Influences(255, 0, 0, 0),
            UV = new Vector2(0.25f, 0.75f),
        };

        var refSkeleton = new MeshBone[boneNames.Length];
        ushort[] boneMap = new ushort[boneNames.Length];
        for (int i = 0; i < boneNames.Length; i++)
        {
            refSkeleton[i] = new MeshBone
            {
                Name = boneNames[i],
                Position = i == 0 ? Vector3.Zero : Vector3.UnitX,
                Orientation = Quaternion.Identity,
                ParentIndex = i == 0 ? 0 : i - 1,
                NumChildren = i < boneNames.Length - 1 ? 1 : 0,
            };
            boneMap[i] = (ushort)i;
        }

        StaticLODModel MakeLod() => new()
        {
            Sections = [],
            IndexBuffer = [0, 1, 2],
            ShadowIndices = [],
            ActiveBoneIndices = boneMap,
            ShadowTriangleDoubleSided = [],
            Chunks =
            [
                new SkelMeshChunk
                {
                    RigidVertices = [],
                    SoftVertices = [],
                    BoneMap = boneMap,
                    NumSoftVertices = 3,
                    MaxBoneInfluences = 1,
                },
            ],
            NumVertices = 3,
            Edges = [],
            RequiredBones = boneMap.Select(b => (byte)b).ToArray(),
            RawPointIndices = [],
            VertexBufferGPUSkin = new SkeletalMeshVertexBuffer
            {
                NumTexCoords = 1,
                VertexData = [MakeVertex(Vector3.UnitX), MakeVertex(Vector3.UnitY), MakeVertex(Vector3.UnitZ)],
            },
        };

        var binary = SkeletalMesh.Create();
        binary.RefSkeleton = refSkeleton;
        binary.LODModels = Enumerable.Range(0, lodCount).Select(_ => MakeLod()).ToArray();
        export.WriteBinary(binary);
        return export;
    }

    private static ExportEntry CreateSkinnedAnimSequence(IMEPackage package, string name, string[] boneNames,
        Quaternion endRotation, int animatedBoneIndex = 0)
    {
        ExportEntry animSetData = CreateExport(package, "BioAnimSetData", $"{name}_Data");
        animSetData.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<NameProperty>(boneNames.Select(b => new NameProperty(b)).ToList(), "TrackBoneNames"),
        });

        ExportEntry export = package.CreateExport(name, "AnimSequence", indexed: false);
        var tracks = new List<AnimTrack>(boneNames.Length);
        for (int i = 0; i < boneNames.Length; i++)
        {
            Quaternion rotEnd = i == animatedBoneIndex ? endRotation : Quaternion.Identity;
            tracks.Add(new AnimTrack
            {
                Positions = [Vector3.Zero],
                Rotations = [Quaternion.Identity, rotEnd],
            });
        }

        var seq = new AnimSequence
        {
            Name = name,
            SequenceLength = 1f,
            NumFrames = 2,
            RateScale = 1f,
            Bones = [.. boneNames],
            RawAnimationData = tracks,
        };
        var props = new PropertyCollection
        {
            new ObjectProperty(animSetData.UIndex, "m_pBioAnimSetData"),
        };
        seq.UpdateProps(props, package.Game, forceUpdate: true);
        export.WritePropertiesAndBinary(props, seq);
        return export;
    }

    [STATestMethod]
    public void HiddenLoaderDefersD3DInitializationUntilVisibleAndUnloadsCleanly()
    {
        EnsureApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AnimPreviewLifecycleTest.pcc", MEGame.LE3);
        ExportEntry animSeq = CreateAnimSequence(package, "NewlyImportedAnim");

        using var loader = new AnimationPreviewExportLoader();
        loader.LoadExport(animSeq);

        Assert.AreSame(animSeq, loader.CurrentLoadedExport);
        FieldInfo initiallyLoadedField = typeof(SceneRenderControl).GetField("InitiallyLoaded",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsFalse((bool)initiallyLoadedField.GetValue(loader.AnimPreviewControl.SceneViewer)!,
            "Hidden AnimationPreviewExportLoader must not create D3D resources before the Animations tab is shown.");

        loader.UnloadExport();
        Assert.IsNull(loader.CurrentLoadedExport);
    }

    [STATestMethod]
    public void PackageEditorShowsAnimationsTabForLiveAnimSequenceAndAmbPerf()
    {
        EnsureApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PackageEditorAnimationsTabTest.pcc", MEGame.LE3);
        ExportEntry animSeq = CreateAnimSequence(package, "LiveImportedAnim");
        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "LiveImportedAmbPerf");
        ExportEntry other = CreateExport(package, "Object", "PlainObject");

        FieldInfo settingsLoaded = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = settingsLoaded.GetValue(null);
        settingsLoaded.SetValue(null, false);
        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000,
        };
        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "AnimationsTabTest") { IsExpanded = true, PackageRef = package };
            foreach (IEntry entry in package.Exports.Cast<IEntry>().Concat(package.Imports))
            {
                root.Sublinks.Add(new TreeViewEntry(entry) { Parent = root });
            }
            window.AllTreeViewNodesX.Add(root);

            Assert.IsTrue(window.GoToNumber(animSeq.UIndex));
            FlushDispatcher();

            var animationsTab = (TabItem)window.FindName("Animations_Tab");
            Assert.IsNotNull(animationsTab);
            Assert.IsNotNull(window.AnimationsTab_AnimationPreview);
            Assert.AreEqual(Visibility.Visible, animationsTab.Visibility);
            Assert.AreSame(animSeq, window.AnimationsTab_AnimationPreview.CurrentLoadedExport);

            Assert.IsTrue(window.GoToNumber(ambPerf.UIndex));
            FlushDispatcher();
            Assert.AreEqual(Visibility.Visible, animationsTab.Visibility);
            Assert.AreSame(ambPerf, window.AnimationsTab_AnimationPreview.CurrentLoadedExport);

            Assert.IsTrue(window.GoToNumber(other.UIndex));
            FlushDispatcher();
            Assert.AreEqual(Visibility.Collapsed, animationsTab.Visibility);
            Assert.IsNull(window.AnimationsTab_AnimationPreview.CurrentLoadedExport);
        }
        finally
        {
            window.Close();
            settingsLoaded.SetValue(null, previousLoaded);
        }
    }

    private static void FlushDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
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

    private static ExportEntry CreateExport(IMEPackage package, string className, string objectName,
        IEntry parent = null, bool isDefaultObject = false)
    {
        IEntry classEntry = package.FindImport(className);
        if (classEntry == null)
        {
            var classImport = new ImportEntry(package, null, className)
            {
                ClassName = "Class",
                PackageFile = "Core",
            };
            package.AddImport(classImport);
            classEntry = classImport;
        }

        var export = new ExportEntry(package, parent, objectName)
        {
            Class = classEntry,
        };
        if (isDefaultObject)
        {
            export.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        }
        package.AddExport(export);
        return export;
    }

    private static ExportEntry CreateAnimSequence(IMEPackage package, string sequenceName)
    {
        ExportEntry export = CreateExport(package, "AnimSequence", sequenceName);
        export.WriteProperties(new PropertyCollection
        {
            new NameProperty(sequenceName, "SequenceName"),
            new FloatProperty(2.5f, "SequenceLength"),
            new IntProperty(75, "NumFrames"),
        });
        return export;
    }

    private static ExportEntry CreateAnimSet(IMEPackage package, string objectName, string origSetName,
        IReadOnlyList<ExportEntry> sequences, IEntry parent = null)
    {
        ExportEntry export = CreateExport(package, "BioDynamicAnimSet", objectName, parent);
        var props = new PropertyCollection
        {
            new NameProperty(origSetName, "m_nmOrigSetName"),
            new ArrayProperty<ObjectProperty>(
                sequences.Select(s => new ObjectProperty(s.UIndex)).ToList(),
                "Sequences"),
        };
        export.WriteProperties(props);
        return export;
    }
}
