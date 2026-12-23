using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Save;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
[DoNotParallelize]
public class MorphEditorReviewAndFeaturesTests
{
    private string previousLightingPreset;
    private object previousDeferSaving;
    private static readonly FieldInfo DeferSavingField = typeof(Settings)
        .GetField("_deferSaving", BindingFlags.Static | BindingFlags.NonPublic)!;

    [ClassInitialize]
    public static void InitCore(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestInitialize]
    public void SaveSettings()
    {
        previousDeferSaving = DeferSavingField.GetValue(null);
        previousLightingPreset = Settings.MorphEditor_LightingPreset;
        DeferSavingField.SetValue(null, true);
        Settings.MorphEditor_LightingPreset = MorphPreviewLightingPreset.Studio.ToString();
    }

    [TestCleanup]
    public void RestoreSettings()
    {
        try
        {
            Settings.MorphEditor_LightingPreset = previousLightingPreset;
        }
        finally
        {
            DeferSavingField.SetValue(null, previousDeferSaving);
        }
    }

    [TestMethod]
    public void LightingPresetsEvaluateValidMultiLightRigsAndRotateWithCamera()
    {
        var cameraFront = new SceneCamera { Position = Vector3.Zero, Pitch = 0f, Yaw = MathF.PI };
        var cameraSide = new SceneCamera { Position = Vector3.Zero, Pitch = 0f, Yaw = MathF.PI * 0.5f };

        MorphPreviewLightingPreset[] multiLightPresets =
        [
            MorphPreviewLightingPreset.Studio,
            MorphPreviewLightingPreset.HighContrast,
            MorphPreviewLightingPreset.WarmInterior,
            MorphPreviewLightingPreset.CoolNight,
            MorphPreviewLightingPreset.Cinematic
        ];

        var keyColors = new HashSet<Vector3>();
        foreach (MorphPreviewLightingPreset preset in multiLightPresets)
        {
            Assert.IsTrue(MorphPreviewLightingPresets.HasMultiLightRig(preset));
            PreviewRigEvaluation front = MorphPreviewLightingPresets.Evaluate(preset, cameraFront);
            PreviewRigEvaluation side = MorphPreviewLightingPresets.Evaluate(preset, cameraSide);
            Assert.IsNotNull(front);
            Assert.IsNotNull(side);
            Assert.HasCount(2, front.AdditionalLights); // Fill + Rim
            Assert.IsTrue(front.BasePassLighting.UsesSHLight);
            Assert.IsTrue(front.BasePassLighting.DirectionalColor.LengthSquared() > 0f);
            Assert.IsTrue(front.BasePassLighting.SHIncidentLighting.CalcIntegral().LengthSquared() > 0f);
            // Rotating the camera rotates the camera-relative key light direction in world space.
            Assert.IsTrue(Vector3.Distance(front.BasePassLighting.DirectionToLight, side.BasePassLighting.DirectionToLight) > 0.1f);
            keyColors.Add(front.BasePassLighting.DirectionalColor);
        }

        Assert.AreEqual(multiLightPresets.Length, keyColors.Count, "Each lighting preset should produce a distinct key light color/intensity.");
        Assert.IsFalse(MorphPreviewLightingPresets.HasMultiLightRig(MorphPreviewLightingPreset.Neutral));
        Assert.IsFalse(MorphPreviewLightingPresets.HasMultiLightRig(MorphPreviewLightingPreset.Unlit));
        Assert.IsNull(MorphPreviewLightingPresets.Evaluate(MorphPreviewLightingPreset.Neutral, cameraFront));
        Assert.IsNull(MorphPreviewLightingPresets.Evaluate(MorphPreviewLightingPreset.Unlit, cameraFront));
    }

    [STATestMethod]
    public void LightingPresetPreferencePersistsAndAppliesWithoutDirtyingMorph()
    {
        EnsureResourceAssembly();
        Settings.MorphEditor_LightingPreset = MorphPreviewLightingPreset.Studio.ToString();
        using (var editor = new BioMorphFaceEditor())
        {
            Assert.AreEqual(MorphPreviewLightingPreset.Studio, editor.MorphLightingPreset);
            Assert.AreEqual(MorphPreviewLightingPreset.Studio, editor.MeshContext.Lighting.Preset);
            Assert.IsFalse(editor.MeshContext.IsUnlit);

            editor.MorphLightingPreset = MorphPreviewLightingPreset.Unlit;
            Assert.IsTrue(editor.MeshContext.IsUnlit);
            Assert.IsFalse(editor.HasUnsavedMorphChanges);

            editor.MorphLightingPreset = MorphPreviewLightingPreset.Cinematic;
            Assert.IsFalse(editor.MeshContext.IsUnlit);
            Assert.AreEqual(MorphPreviewLightingPreset.Cinematic, editor.MeshContext.Lighting.Preset);
            Assert.AreEqual(nameof(MorphPreviewLightingPreset.Cinematic), Settings.MorphEditor_LightingPreset);
            Assert.IsFalse(editor.HasUnsavedMorphChanges);
        }

        using var reopened = new BioMorphFaceEditor();
        Assert.AreEqual(MorphPreviewLightingPreset.Cinematic, reopened.MorphLightingPreset);
        Assert.AreEqual(MorphPreviewLightingPreset.Cinematic, reopened.MeshContext.Lighting.Preset);
        Assert.IsFalse(reopened.HasUnsavedMorphChanges);
    }

    [TestMethod]
    public void AlignmentScarsStageMappingPathsAndGameSupportAreAccurate()
    {
        Assert.AreEqual(1, MorphAlignmentScars.PercentToStage(0));
        Assert.AreEqual(2, MorphAlignmentScars.PercentToStage(25));
        Assert.AreEqual(3, MorphAlignmentScars.PercentToStage(50));
        Assert.AreEqual(4, MorphAlignmentScars.PercentToStage(75));
        Assert.AreEqual(5, MorphAlignmentScars.PercentToStage(100));
        Assert.AreEqual(1, MorphAlignmentScars.PercentToStage(-50));
        Assert.AreEqual(5, MorphAlignmentScars.PercentToStage(200));

        var maleStage5 = MorphAlignmentScars.GetStageTexturePaths(isFemale: false, stage: 5);
        CollectionAssert.AreEqual(new[]
        {
            ("HED_Face_Alignment_Emis", "BIOG_HMM_HED_Alignment.Emissive.Face_EmisScars_05"),
            ("HED_Face_Alignment_Norm", "BIOG_HMM_HED_Alignment.Scar.Face_NormScars_05"),
            ("EYE_Diff", "BIOG_HMM_HED_Alignment.Eye.Eye_EmisScars_05")
        }, maleStage5);

        var femaleStage2 = MorphAlignmentScars.GetStageTexturePaths(isFemale: true, stage: 2);
        CollectionAssert.AreEqual(new[]
        {
            ("HED_Face_Alignment_Emis", "BIOG_HMF_HED_Alignment.Emissive.HMF_Face_EmisScars_02"),
            ("HED_Face_Alignment_Norm", "BIOG_HMF_HED_Alignment.Scar.HMF_Face_NormScars_02"),
            ("EYE_Diff", "BIOG_HMF_HED_Alignment.Eye.HMF_Eye_EmisScars_02")
        }, femaleStage2);

        Assert.AreEqual(1.5f, MorphAlignmentScars.ComputeEyeEmissiveScalar(MEGame.LE3, 0.25f));
        Assert.AreEqual(0.25f, MorphAlignmentScars.ComputeEyeEmissiveScalar(MEGame.LE2, 0.25f));
        Assert.AreEqual(1.5f, MorphAlignmentScars.ComputeEyeEmissiveScalar(MEGame.LE2, null));
    }

    [STATestMethod]
    public void AlignmentScarPreviewAvailabilityAndControlsNeverDirtyMorph()
    {
        EnsureResourceAssembly();
        using var le3HumanPkg = MEPackageHandler.CreateMemoryEmptyPackage("HumanLE3.pcc", MEGame.LE3);
        ExportEntry le3HumanMorph = CreateSimpleMorph(le3HumanPkg, "HMM_HED_PROCustom_MDL");
        using var editor = CreateInitializedEditor(le3HumanMorph);

        Assert.IsTrue(editor.CanPreviewMorphAlignmentScars);
        Assert.IsFalse(editor.MorphAlignmentScarsEnabled);
        Assert.AreEqual("Off (Morph default)", editor.MorphAlignmentScarLabel);

        editor.MorphAlignmentRenegadePercent = 100;
        Assert.IsTrue(editor.MorphAlignmentScarsEnabled);
        Assert.AreEqual(5, editor.MorphAlignmentScarStage);
        Assert.AreEqual(0, editor.MorphAlignmentParagonPercent);
        StringAssert.Contains(editor.MorphAlignmentScarLabel, "Renegade");
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        Assert.IsFalse(editor.MorphUndoCommand.CanExecute(null));

        editor.MorphAlignmentRenegadePercent = 0;
        Assert.AreEqual(1, editor.MorphAlignmentScarStage);
        Assert.AreEqual(100, editor.MorphAlignmentParagonPercent);
        StringAssert.Contains(editor.MorphAlignmentScarLabel, "Paragon");
        Assert.IsFalse(editor.HasUnsavedMorphChanges);

        editor.MorphAlignmentScarsEnabled = false;
        Assert.AreEqual("Off (Morph default)", editor.MorphAlignmentScarLabel);

        // LE1 humans and non-humans do not expose alignment scars.
        using var le1HumanPkg = MEPackageHandler.CreateMemoryEmptyPackage("HumanLE1.pcc", MEGame.LE1);
        ExportEntry le1HumanMorph = CreateSimpleMorph(le1HumanPkg, "HMF_HED_PROCustom_MDL");
        using var le1Editor = CreateInitializedEditor(le1HumanMorph);
        Assert.IsFalse(le1Editor.CanPreviewMorphAlignmentScars);

        using var le3AsariPkg = MEPackageHandler.CreateMemoryEmptyPackage("AsariLE3.pcc", MEGame.LE3);
        ExportEntry le3AsariMorph = CreateSimpleMorph(le3AsariPkg, "ASA_HED_PROAsari_MDL");
        using var asariEditor = CreateInitializedEditor(le3AsariMorph);
        Assert.IsFalse(asariEditor.CanPreviewMorphAlignmentScars);
    }

    [STATestMethod]
    public void CreateMorphRonHandlesDuplicateFeatureBoneAndMaterialNamesWithoutThrowing()
    {
        EnsureResourceAssembly();
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("DupTest.pcc", MEGame.LE3);
        ExportEntry morph = CreateSimpleMorph(pkg, "HMM_HED_PROCustom_MDL");
        using var editor = CreateInitializedEditor(morph);

        editor.MorphFeatureItems.Add(new MorphFeatureEditorItem("NoseWidth", 0.25f, () => { }));
        editor.MorphFeatureItems.Add(new MorphFeatureEditorItem("nosewidth", 0.50f, () => { }));
        editor.MorphSkeletonItems.Add(new MorphBoneEditorItem("Jaw", new Vector3(1, 2, 3), () => { }));
        editor.MorphSkeletonItems.Add(new MorphBoneEditorItem("jaw", new Vector3(4, 5, 6), () => { }));
        editor.MorphScalarOverrides.Add(new MorphScalarOverrideItem("Spec_Scalar", 0.1f, () => { }));
        editor.MorphScalarOverrides.Add(new MorphScalarOverrideItem("spec_scalar", 0.9f, () => { }));
        editor.MorphColorOverrides.Add(new MorphColorOverrideItem("SkinTone", new LinearColor(0.1f, 0.2f, 0.3f, 1f), () => { }));
        editor.MorphColorOverrides.Add(new MorphColorOverrideItem("skintone", new LinearColor(0.4f, 0.5f, 0.6f, 1f), () => { }));
        editor.MorphTextureOverrides.Add(new MorphTextureOverrideItem("HED_Diff", 0, () => { }) { ImportedAssetPath = "None" });
        editor.MorphTextureOverrides.Add(new MorphTextureOverrideItem("hed_diff", 0, () => { }) { ImportedAssetPath = "Pkg.Tex" });

        var ron = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.AreEqual(0.75f, ron.MorphFeatures["NoseWidth"], 0.0001f);
        Assert.AreEqual(new Vector3(4, 5, 6), ron.OffsetBones["Jaw"]);
        Assert.AreEqual(0.9f, ron.ScalarParameters["Spec_Scalar"], 0.0001f);
        Assert.AreEqual(0.4f, ron.VectorParameters["SkinTone"].R, 0.0001f);
        Assert.AreEqual("Pkg.Tex", ron.TextureParameters["HED_Diff"]);
    }

    [TestMethod]
    public void EditorItemSliderBoundsExpandAndNotifyWithoutDriftingInsideRange()
    {
        var feature = new MorphFeatureEditorItem("Brow", 0.2f, () => { });
        float initialMin = feature.Minimum;
        float initialMax = feature.Maximum;
        var notified = new List<string>();
        feature.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        feature.Value = 0.8f;
        Assert.AreEqual(initialMin, feature.Minimum);
        Assert.AreEqual(initialMax, feature.Maximum);
        CollectionAssert.DoesNotContain(notified, nameof(MorphFeatureEditorItem.Maximum));

        feature.Value = 3.5f;
        Assert.IsTrue(feature.Maximum >= 3.5f);
        CollectionAssert.Contains(notified, nameof(MorphFeatureEditorItem.Maximum));

        var bone = new MorphBoneEditorItem("Jaw", Vector3.Zero, () => { });
        var boneNotified = new List<string>();
        bone.PropertyChanged += (_, e) => boneNotified.Add(e.PropertyName);
        bone.X = 40f;
        Assert.IsTrue(bone.Maximum >= 40f);
        CollectionAssert.Contains(boneNotified, nameof(MorphBoneEditorItem.Maximum));

        var scalar = new MorphScalarOverrideItem("Emis_Scalar", 0.5f, () => { });
        var scalarNotified = new List<string>();
        scalar.PropertyChanged += (_, e) => scalarNotified.Add(e.PropertyName);
        scalar.Value = -5f;
        Assert.IsTrue(scalar.Minimum <= -5f);
        CollectionAssert.Contains(scalarNotified, nameof(MorphScalarOverrideItem.Minimum));
    }

    [STATestMethod]
    public void CanAddMorphViewportSelectionMatchesNamesCaseInsensitively()
    {
        EnsureResourceAssembly();
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("CaseTest.pcc", MEGame.LE3);
        ExportEntry morph = CreateSimpleMorph(pkg, "HMM_HED_PROCustom_MDL");
        using var editor = CreateInitializedEditor(morph);

        editor.MorphFeatureItems.Add(new MorphFeatureEditorItem("NoseWidth", 0.1f, () => { }));
        editor.SelectedMorphViewportMatch = new MorphViewportMatch
        {
            Mode = MorphViewportPickMode.Features,
            TargetName = "nosewidth"
        };
        Assert.IsFalse(editor.CanAddMorphViewportSelection);

        editor.MorphSkeletonItems.Add(new MorphBoneEditorItem("Jaw", Vector3.Zero, () => { }));
        editor.SelectedMorphViewportMatch = new MorphViewportMatch
        {
            Mode = MorphViewportPickMode.Skeleton,
            TargetName = "JAW"
        };
        Assert.IsFalse(editor.CanAddMorphViewportSelection);
    }

    [STATestMethod]
    public void BaldinatorOnAlreadyBaldMorphDoesNotDirtyStateOrPushNoOpUndo()
    {
        EnsureResourceAssembly();
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BaldTest.pcc", MEGame.LE3);
        ExportEntry morph = CreateSimpleMorph(pkg, "HMM_HED_PROCustom_MDL");
        using var editor = CreateInitializedEditor(morph);

        Invoke(editor, "BaldinatorMorph_Click", null, new RoutedEventArgs());
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        Assert.IsFalse(editor.MorphUndoCommand.CanExecute(null));
        StringAssert.Contains(editor.MorphEditorStatus, "already has no hair");
    }

    private static void EnsureResourceAssembly()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(BioMorphFaceEditor).Assembly);
    }

    private static ExportEntry CreateSimpleMorph(IMEPackage package, string baseHeadName)
    {
        ExportEntry head = ExportCreator.CreateExport(package, baseHeadName, "SkeletalMesh", indexed: false);
        ExportEntry morph = ExportCreator.CreateExport(package, "TestMorph", "BioMorphFace", indexed: false);
        var props = new PropertyCollection
        {
            new ObjectProperty(head, "m_oBaseHead")
        };
        var binary = LegendaryExplorerCore.Unreal.BinaryConverters.BioMorphFace.Create();
        binary.LODs = [[Vector3.Zero, Vector3.UnitX, Vector3.UnitY]];
        morph.WritePropertiesAndBinary(props, binary);
        return morph;
    }

    private static BioMorphFaceEditor CreateInitializedEditor(ExportEntry morph)
    {
        var editor = new BioMorphFaceEditor();
        typeof(ExportLoaderControl).GetProperty(nameof(ExportLoaderControl.CurrentLoadedExport))!
            .SetValue(editor, morph);
        using var cache = new PackageCache();
        Assert.IsTrue((bool)Invoke(editor, "InitializeMorphEditor", morph, cache));
        return editor;
    }

    private static object Invoke(object target, string methodName, params object[] args)
    {
        MethodInfo method = typeof(MeshRenderer).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!;
        return method.Invoke(target, args);
    }
}
