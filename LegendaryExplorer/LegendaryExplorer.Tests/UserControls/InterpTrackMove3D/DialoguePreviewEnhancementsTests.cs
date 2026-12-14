using System;
using System.Collections.Generic;
using System.Numerics;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls.InterpTrackMove3D;

[TestClass]
public class DialoguePreviewEnhancementsTests
{
    [TestMethod]
    public void LightingTrackRespectsUseForNextCameraDeferral()
    {
        var rigA = new BioLightRig(default, default, Vector3.UnitX, Vector3.One, Vector3.UnitY, Vector3.One, Vector3.Zero);
        var rigB = new BioLightRig(default, default, Vector3.UnitZ, Vector3.One, Vector3.UnitX, Vector3.One, Vector3.Zero);
        var key0 = new DialoguePreviewTracks.LightingKey(
            Time: 0f, LightRigExport: null, LightRig: rigA, LightRigName: "RigA",
            OrientationDegrees: 0f, KeyScale: Vector3.One, FillScale: Vector3.One,
            RimColor: Vector4.Zero, RimScale: 0f, RimYaw: -33f, RimPitch: 30f,
            RimControl: "RLCT_Key", LightingType: "ConvLighting_Cinematic",
            TargetBoneName: string.Empty, CastShadows: true, BouncedLightingIntensity: 0.3f,
            LockEnvironment: false, UseForNextCamera: false);
        var keyDeferred = new DialoguePreviewTracks.LightingKey(
            Time: 1.0f, LightRigExport: null, LightRig: rigB, LightRigName: "RigB",
            OrientationDegrees: 45f, KeyScale: new Vector3(1.2f, 1.1f, 1.0f), FillScale: Vector3.One,
            RimColor: new Vector4(1f, 0.8f, 0.6f, 1f), RimScale: 0.5f, RimYaw: 15f, RimPitch: 25f,
            RimControl: "RLCT_Key", LightingType: "ConvLighting_Cinematic",
            TargetBoneName: string.Empty, CastShadows: true, BouncedLightingIntensity: 0.3f,
            LockEnvironment: false, UseForNextCamera: true);

        var track = new DialoguePreviewTracks.LightingTrack
        {
            ActorTag = "Player",
            Keys = [key0, keyDeferred],
        };

        float[] cuts = [0f, 2.5f];

        // At t=1.5s, deferred key at t=1.0s has not fired yet because next cut is at 2.5s.
        Assert.AreSame(key0, track.GetActiveKeyAt(1.5f, cuts));
        // At t=2.5s (the next cut), deferred key activates.
        Assert.AreSame(keyDeferred, track.GetActiveKeyAt(2.5f, cuts));
        // If no later cut exists, deferred key never overrides key0.
        Assert.AreSame(key0, track.GetActiveKeyAt(5.0f, [0f, 0.5f]));
    }

    [TestMethod]
    public void ApplyLightingKeyToEnvironmentAppliesAndRestoresBaseline()
    {
        var settings = new LightEnvironmentSettings
        {
            IsCinematicQuality = false,
            CinematicLightRig = null,
            LightRigOrientation = 10f,
            RimLightScale = 0.1f,
        };
        var env = new DynamicLightEnvironment(null, null, null, settings, 0f, false);

        var baseline = DialoguePreviewTracks.LightEnvironmentBaseline.Capture(env.Settings);
        var rig = new BioLightRig(default, default, Vector3.UnitX, Vector3.One, Vector3.UnitY, Vector3.One, Vector3.Zero);
        var key = new DialoguePreviewTracks.LightingKey(
            Time: 0f, LightRigExport: null, LightRig: rig, LightRigName: "HeroRig",
            OrientationDegrees: 120f, KeyScale: new Vector3(1.5f, 1.2f, 0.9f),
            FillScale: new Vector3(0.8f, 0.9f, 1.0f),
            RimColor: new Vector4(0.9f, 0.95f, 1f, 1f), RimScale: 0.75f,
            RimYaw: -20f, RimPitch: 35f, RimControl: "RLCT_Key",
            LightingType: "ConvLighting_Cinematic", TargetBoneName: string.Empty,
            CastShadows: false, BouncedLightingIntensity: 0.45f,
            LockEnvironment: false, UseForNextCamera: false);

        DialoguePreviewTracks.ApplyLightingKeyToEnvironment(env, baseline, key);
        Assert.IsTrue(env.Settings.IsCinematicQuality);
        Assert.AreSame(rig, env.Settings.CinematicLightRig);
        Assert.AreEqual(120f, env.Settings.LightRigOrientation, 1e-4f);
        Assert.AreEqual(0.75f, env.Settings.RimLightScale, 1e-4f);
        Assert.IsFalse(env.Settings.CastShadows);

        // Restoring with null resets back to baseline.
        DialoguePreviewTracks.ApplyLightingKeyToEnvironment(env, baseline, null);
        Assert.IsFalse(env.Settings.IsCinematicQuality);
        Assert.IsNull(env.Settings.CinematicLightRig);
        Assert.AreEqual(10f, env.Settings.LightRigOrientation, 1e-4f);
        Assert.AreEqual(0.1f, env.Settings.RimLightScale, 1e-4f);
    }

    [TestMethod]
    public void VisibilityTrackEvaluatesShowHideToggleInOrder()
    {
        var hideFirst = new DialoguePreviewTracks.VisibilityTrack
        {
            ActorTag = "NPC_A",
            InitialVisible = true,
            Keys =
            [
                new(1.0f, DialoguePreviewTracks.VisibilityAction.Hide),
                new(2.5f, DialoguePreviewTracks.VisibilityAction.Toggle),
                new(4.0f, DialoguePreviewTracks.VisibilityAction.Toggle),
            ],
        };

        Assert.IsTrue(hideFirst.IsVisibleAt(0.0f));
        Assert.IsTrue(hideFirst.IsVisibleAt(0.99f));
        Assert.IsFalse(hideFirst.IsVisibleAt(1.0f));
        Assert.IsTrue(hideFirst.IsVisibleAt(2.5f));
        Assert.IsFalse(hideFirst.IsVisibleAt(4.0f));

        var showFirst = new DialoguePreviewTracks.VisibilityTrack
        {
            ActorTag = "NPC_B",
            InitialVisible = false,
            Keys = [new(0.5f, DialoguePreviewTracks.VisibilityAction.Show)],
        };

        Assert.IsFalse(showFirst.IsVisibleAt(0.0f));
        Assert.IsTrue(showFirst.IsVisibleAt(0.5f));
    }

    [TestMethod]
    public void SwitchCameraGroupAndPreFirstCutRulesMatchUE3()
    {
        var customSwitchGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "StageCamGroup" };

        Assert.IsTrue(DialoguePreviewTracks.IsConversationCameraGroup("Conversation", null));
        Assert.IsTrue(DialoguePreviewTracks.IsConversationCameraGroup("conversation", customSwitchGroups));
        Assert.IsTrue(DialoguePreviewTracks.IsConversationCameraGroup("StageCamGroup", customSwitchGroups));
        Assert.IsFalse(DialoguePreviewTracks.IsConversationCameraGroup("Cam_Custom_01", customSwitchGroups));

        // No director cuts at all -> stage camera is live across the entire node.
        Assert.IsTrue(DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut([], 0.0f));
        Assert.IsTrue(DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut([], 5.0f));

        // First director cut at t=2.0 -> stage camera is live before t=2.0, not at/after t=2.0.
        Assert.IsTrue(DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut([2.0f, 4.0f], 0.0f));
        Assert.IsTrue(DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut([2.0f, 4.0f], 1.99f));
        Assert.IsFalse(DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut([2.0f, 4.0f], 2.0f));

        // First director cut at t=0.0 -> stage camera is NOT forced before first cut.
        Assert.IsFalse(DialoguePreviewTracks.IsStageCameraLiveBeforeFirstCut([0.0f, 3.0f], 0.0f));
    }

    [TestMethod]
    public void AnimControlTrackEvaluatesOffsetsPlayRateLoopingAndReverse()
    {
        var track = new DialoguePreviewTracks.AnimControlTrackData
        {
            Keys =
            [
                new(StartTime: 1.0f, SequenceName: "ShotA", StartOffset: 0.5f, EndOffset: 0.5f, PlayRate: 2.0f, Looping: false, Reverse: false),
                new(StartTime: 4.0f, SequenceName: "ShotLoop", StartOffset: 0f, EndOffset: 0f, PlayRate: 1.0f, Looping: true, Reverse: false),
                new(StartTime: 8.0f, SequenceName: "ShotRev", StartOffset: 0f, EndOffset: 0f, PlayRate: 1.0f, Looping: false, Reverse: true),
            ],
        };
        float? SeqLen(string name) => name switch
        {
            "ShotA" => 4.0f,    // span = [0.5, 3.5] = 3.0s
            "ShotLoop" => 1.5f,
            "ShotRev" => 2.0f,
            _ => null,
        };

        // Before StartTime: holds at seqStart (0.5).
        var before = track.EvaluateAt(0.2f, SeqLen);
        Assert.IsNotNull(before);
        Assert.AreEqual("ShotA", before.Value.Key.SequenceName);
        Assert.AreEqual(0.5f, before.Value.SequenceTime, 1e-4f);

        // At t=2.0: elapsed 1.0 * rate 2.0 = 2.0 -> 0.5 + 2.0 = 2.5.
        var mid = track.EvaluateAt(2.0f, SeqLen);
        Assert.AreEqual(2.5f, mid.Value.SequenceTime, 1e-4f);

        // Non-looping clamps at seqEnd (3.5).
        var clamped = track.EvaluateAt(3.5f, SeqLen);
        Assert.AreEqual(3.5f, clamped.Value.SequenceTime, 1e-4f);

        // Looping wraps cleanly: t=6.0 -> elapsed 2.0 % 1.5 = 0.5.
        var looped = track.EvaluateAt(6.0f, SeqLen);
        Assert.AreEqual("ShotLoop", looped.Value.Key.SequenceName);
        Assert.AreEqual(0.5f, looped.Value.SequenceTime, 1e-4f);

        // Reverse plays backward from 2.0 -> t=8.6 => 1.4.
        var reversed = track.EvaluateAt(8.6f, SeqLen);
        Assert.AreEqual("ShotRev", reversed.Value.Key.SequenceName);
        Assert.AreEqual(1.4f, reversed.Value.SequenceTime, 1e-4f);
    }

    [TestMethod]
    public void RaceCopyGestureNamingAndRigFitWorkForAlienRaces()
    {
        Assert.AreEqual("HMF", DialoguePreviewTracks.GetRaceCodeFromMeshName("HMF_ARM_CTHb_MDL"));
        Assert.AreEqual("TUR", DialoguePreviewTracks.GetRaceCodeFromMeshName("TUR_ARM_Garrus_MDL"));
        Assert.AreEqual("KRO", DialoguePreviewTracks.GetRaceCodeFromMeshName("KRO_ARM_Wrex_MDL"));
        // Asari share the HMF skeleton/gestures; Reaper prefixes unwrap to their subtype code.
        Assert.AreEqual("HMF", DialoguePreviewTracks.GetRaceCodeFromMeshName("ASA_ARM_Liara_MDL"));
        Assert.AreEqual("HSK", DialoguePreviewTracks.GetRaceCodeFromMeshName("RPR_HSK_Standard_MDL"));
        Assert.IsNull(DialoguePreviewTracks.GetRaceCodeFromMeshName("SkeletalMesh_Prop"));

        // Race-copy gesture name swaps HMM_ prefix for target race.
        Assert.AreEqual("HMF_DL_StandingDefault_Idle",
            DialoguePreviewTracks.GetRaceCopySequenceObjectName("HMF", "HMM_DL_StandingDefault", "Idle"));
        // HMM does not need a race-copy substitution.
        Assert.IsNull(DialoguePreviewTracks.GetRaceCopySequenceObjectName("HMM", "HMM_DL_StandingDefault", "Idle"));
        // Non-HMM animset returns null.
        Assert.IsNull(DialoguePreviewTracks.GetRaceCopySequenceObjectName("TUR", "KRO_DL_Idle", "Stand"));

        var humanRig = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "God", "Pelvis", "Spine", "Spine1", "Head", "LeftArm", "RightArm" };
        Assert.IsTrue(DialoguePreviewTracks.AnimationFitsRig(["Pelvis", "Spine", "Head", "UnknownBone"], humanRig));
        Assert.IsFalse(DialoguePreviewTracks.AnimationFitsRig(["Root", "Turret", "Barrel", "Pelvis"], humanRig));
    }

    [TestMethod]
    public void StageCameraSettingsResolveDofFields()
    {
        var layer = new PropertyCollection
        {
            new FloatProperty(42.5f, "fFov"),
            new FloatProperty(15f, "fNearPlane"),
            new FloatProperty(3.5f, "fHeightDelta"),
            new FloatProperty(-4f, "fPitchDelta"),
            new FloatProperty(12f, "fYawDelta"),
            new BoolProperty(true, "bDisableHeightAdjustment"),
            new StructProperty("BioStageCameraDOF", new PropertyCollection
            {
                new BoolProperty(true, "bEnable"),
                new FloatProperty(185f, "fFocusDistance"),
                new FloatProperty(40f, "fFocusInnerRadius"),
            }, "tDOFData")
        };

        StageCameraSettings settings = StageBoneOriginResolver.ResolveStageCameraSettings([layer]);
        Assert.IsTrue(settings.FovDegrees.HasValue);
        Assert.AreEqual(42.5f, settings.FovDegrees.Value, 1e-4f);
        Assert.AreEqual(15f, settings.NearPlane, 1e-4f);
        Assert.AreEqual(3.5f, settings.HeightDelta, 1e-4f);
        Assert.AreEqual(-4f, settings.PitchDelta, 1e-4f);
        Assert.AreEqual(12f, settings.YawDelta, 1e-4f);
        Assert.IsTrue(settings.DisableHeightAdjustment);
        Assert.IsTrue(settings.DofEnabled);
        Assert.AreEqual(185f, settings.FocusDistance, 1e-4f);
        Assert.AreEqual(40f, settings.FocusInnerRadius, 1e-4f);
    }

    [TestMethod]
    public void CameraBoomOriginSamplesRootBoneLookDirection()
    {
        var seq = new AnimSequence
        {
            SequenceLength = 2.0f,
            NumFrames = 2,
            RawAnimationData =
            [
                new AnimTrack
                {
                    Positions = [new Vector3(100f, 200f, 300f), new Vector3(110f, 220f, 330f)],
                    Rotations = [Quaternion.Identity, Quaternion.Identity],
                }
            ],
        };

        Assert.IsTrue(DialoguePreviewTracks.TrySampleCameraBoomOrigin(seq, 1.0f, out CameraOrigin origin));
        Assert.AreEqual(105f, origin.Location.X, 1e-2f);
        Assert.AreEqual(210f, origin.Location.Y, 1e-2f);
        Assert.AreEqual(315f, origin.Location.Z, 1e-2f);
    }

    [TestMethod]
    public void SynthesizedEnvironmentLightPreservesGameWithoutOwnerExport()
    {
        var settings = LightEnvironmentSettings.CreateDefaults(LegendaryExplorerCore.Packages.MEGame.LE3, isBio: true);
        var env = new DynamicLightEnvironment(null, owner: null, export: null, settings, 1.5f, true);
        var bounds = new BoxSphereBounds { Origin = Vector3.Zero, BoxExtent = new Vector3(40f), SphereRadius = 50f };

        SceneLight light = env.CreateBioLight(Vector3.UnitZ, Vector3.One, 1f, castsShadow: true, bounds);
        Assert.IsNotNull(light);
        Assert.IsNull(light.Export);
        Assert.AreEqual(LegendaryExplorerCore.Packages.MEGame.LE3, light.Game);

        ShadowLight shadowLight = ShadowLight.FromSceneLight(light);
        Assert.AreEqual(LegendaryExplorerCore.Packages.MEGame.LE3, shadowLight.Game);
    }

    [TestMethod]
    public void ViewportErrorTextUsesWhiteInDarkModeAndDarkRedInLightMode()
    {
        var dark = MeshRenderContext.GetErrorTextColor(isDarkTheme: true);
        Assert.AreEqual(1f, dark.R, 1e-4f);
        Assert.AreEqual(1f, dark.G, 1e-4f);
        Assert.AreEqual(1f, dark.B, 1e-4f);
        Assert.AreEqual(1f, dark.A, 1e-4f);

        var light = MeshRenderContext.GetErrorTextColor(isDarkTheme: false);
        Assert.AreEqual(0.2f, light.R, 1e-4f);
        Assert.AreEqual(0f, light.G, 1e-4f);
        Assert.AreEqual(0f, light.B, 1e-4f);
    }

    [TestMethod]
    public void TranslucentLightEnvironmentPromotesCinematicKeyAndFillLights()
    {
        var lighting = new LightEnvironmentLighting
        {
            DirectionalColor = Vector3.Zero,
            UsesSHLight = true,
            TranslucentKeyDirection = Vector3.Normalize(new Vector3(1f, 0f, 1f)),
            TranslucentKeyColor = new Vector3(1.2f, 1.0f, 0.8f),
            TranslucentFillDirection = Vector3.Normalize(new Vector3(-1f, 0f, 0.5f)),
            TranslucentFillColor = new Vector3(0.3f, 0.4f, 0.5f),
        };

        LightEnvironmentLighting translucent = lighting.ForTranslucentPass();
        Assert.AreNotSame(lighting, translucent);
        Assert.AreEqual(1.2f, translucent.DirectionalColor.X, 1e-4f);
        Assert.AreEqual(1.0f, translucent.DirectionalColor.Y, 1e-4f);
        Assert.AreEqual(0.8f, translucent.DirectionalColor.Z, 1e-4f);
        Assert.IsTrue(translucent.UpperSkyColor.LengthSquared() > 0f);

        // Non-cinematic lighting that already has a directional light passes through unchanged.
        var standard = new LightEnvironmentLighting { DirectionalColor = Vector3.One };
        Assert.AreSame(standard, standard.ForTranslucentPass());
    }

    [TestMethod]
    public void CandidateMeshPackageNamesResolvePlayerBodyHeadAndHairPackages()
    {
        IReadOnlyList<string> cthb = DialoguePreviewTracks.GetCandidateMeshPackageNames("HMF_ARM_CTHb_MDL");
        Assert.IsTrue(cthb.Count > 0);
        Assert.AreEqual("BIOG_HMF_ARM_CTH_R.pcc", cthb[0]);

        IReadOnlyList<string> maleCthb = DialoguePreviewTracks.GetCandidateMeshPackageNames("HMM_ARM_CTHb_MDL");
        Assert.AreEqual("BIOG_HMM_ARM_CTH_R.pcc", maleCthb[0]);

        IReadOnlyList<string> head = DialoguePreviewTracks.GetCandidateMeshPackageNames("HMF_HED_PROShepard_MDL");
        Assert.AreEqual("BIOG_HMF_HED_PROShepard_R.pcc", head[0]);

        IReadOnlyList<string> hair = DialoguePreviewTracks.GetCandidateMeshPackageNames("HMF_HIR_PROShepard_MDL");
        Assert.AreEqual("BIOG_HMF_HIR_PROShepard_R.pcc", hair[0]);
    }
}
