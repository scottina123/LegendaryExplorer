using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Save;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class MorphRonTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void HistoryJumpsBetweenRonAndManualEditsAndBranchesFromASavedState()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("History.pcc", MEGame.LE3);
        var morph = CreateMorph(package);
        using var editor = CreateEditor(morph);
        string Live() => ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon();
        string initial = Live();
        int count = package.ExportCount;
        Assert.IsFalse(editor.MorphUndoCommand.CanExecute(null));
        Invoke(editor, "ImportMorphRon", CreateRon());
        string imported = Live();
        Assert.HasCount(1, editor.MorphUndoDescriptions.ToArray());
        editor.MorphFeatureItems.Single().Value = 0.8f;
        editor.MorphSkeletonItems.Single().X = -4;
        editor.MorphScalarOverrides.Single().Value = .85f;
        editor.MorphColorOverrides.Single().B = .96f;
        editor.MorphTextureOverrides.Single().Name = "Face";
        string edited = Live();
        Assert.HasCount(6, editor.MorphUndoDescriptions.ToArray());
        Assert.IsTrue(editor.MorphUndoButton.IsEnabled);
        editor.MorphUndoCommand.Execute(5);
        Assert.AreEqual(imported, Live());
        Assert.IsTrue(editor.MorphRedoButton.IsEnabled);
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(initial, Live());
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        Invoke(editor, "MorphHistory_Opened", null, new RoutedEventArgs());
        Assert.AreEqual(7, editor.MorphHistorySteps.Items.Count);
        Assert.AreEqual(0, editor.MorphHistorySteps.SelectedIndex);
        Invoke(editor, "GoToMorphHistoryPosition", 6);
        Assert.AreEqual(edited, Live());
        Assert.AreEqual(count, package.ExportCount);
        Assert.IsFalse(editor.MorphRedoCommand.CanExecute(null));

        Invoke(editor, "MarkMorphSaved");
        editor.MorphUndoCommand.Execute(2);
        Assert.IsTrue(editor.HasUnsavedMorphChanges);
        editor.MorphRedoCommand.Execute(2);
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        editor.MorphUndoCommand.Execute(null);
        editor.MorphFeatureItems.Single().Value = -.4f;
        Assert.IsFalse(editor.MorphRedoCommand.CanExecute(null));
        Assert.IsTrue(editor.HasUnsavedMorphChanges);
        Invoke(editor, "UnloadMorphEditor");
        Assert.IsFalse(editor.MorphUndoCommand.CanExecute(null));
        Assert.IsFalse(editor.MorphRedoCommand.CanExecute(null));
    }

    [STATestMethod]
    public void HistoryMergesOneContinuousEditAndKeepsSeparateGestures()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("SliderHistory.pcc", MEGame.LE3);
        using var editor = CreateEditor(CreateMorph(package));
        Invoke(editor, "ImportMorphRon", CreateRon());
        var history = (LegendaryExplorer.Tools.LevelEditor.UndoHistory)typeof(MeshRenderer)
            .GetField("morphHistory", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor);
        object gesture = new();
        history.ContinuousEdit = () => gesture;
        foreach (float value in new[] { .4f, .5f, .6f, .7f }) editor.MorphFeatureItems.Single().Value = value;
        gesture = new object();
        editor.MorphFeatureItems.Single().Value = .8f;
        editor.MorphFeatureItems.Single().Value = .9f;
        Assert.HasCount(3, editor.MorphUndoDescriptions.ToArray());
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(.7f, editor.MorphFeatureItems.Single().Value);
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(.3f, editor.MorphFeatureItems.Single().Value);
        editor.MorphRedoCommand.Execute(2);
        Assert.AreEqual(.9f, editor.MorphFeatureItems.Single().Value);
        editor.IsMorphEditorReadOnly = true;
        Assert.IsFalse(editor.MorphUndoCommand.CanExecute(null));
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(.9f, editor.MorphFeatureItems.Single().Value);
    }

    [STATestMethod]
    public void UndoAndRedoTattoosRestoreBothStrengthsAndTheTextureMask()
    {
        using var library = MEPackageHandler.OpenMEPackage(TurianFemaleMorph.LibraryPath, forceLoadFromDisk: true);
        using var editor = CreateEditor(library.FindExport("TurianFemale"));
        var first = editor.MorphScalarOverrides.Single(x => x.Name == "TUR_HED_Tatt_01_Scalar");
        var second = editor.MorphScalarOverrides.Single(x => x.Name == "TUR_HED_Tatt_02_Scalar");
        first.Value = .7f;
        second.Value = .3f;
        var before = ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon();
        editor.TurianTattoosEnabled = false;
        var disabled = ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon();
        Assert.AreNotEqual(before, disabled);
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(before, ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon());
        editor.MorphRedoCommand.Execute(null);
        Assert.AreEqual(disabled, ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon());
        editor.TurianTattoosEnabled = true;
        Assert.AreEqual(before, ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon());
    }

    [STATestMethod]
    public void ProtheanSkinAndMarkingsSurviveHistoryRonAndReopening()
    {
        using var draft = new MorphDraft(MEGame.LE3, null, default, BioMorphSpecies.Prothean);
        using var editor = CreateEditor(draft.Face);
        editor.IsMorphDraft = true;
        var head = draft.Package.GetUExport(draft.Face.GetProperty<ObjectProperty>("m_oBaseHead").Value);
        var catalog = (System.Runtime.CompilerServices.ITuple)Invoke(editor, "LoadMorphTargetCatalog", draft.Face, head);
        typeof(MeshRenderer).GetField("MorphTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, catalog[0]);
        Invoke(editor, "CompleteMorphEditorPreviewLoad");
        HeadMorph Live() => (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.HasCount(37, editor.MatchedMorphFeatureItems.ToArray());
        Assert.AreEqual("Teal", editor.SelectedProtheanTone);
        Assert.AreEqual("Natural", editor.ProtheanPattern);
        Assert.IsFalse(editor.HasProtheanMarkings);
        Assert.IsTrue(editor.LockProtheanSkinTonesCheckbox.IsChecked);
        string start = Live().ToRon();
        int exports = draft.Package.ExportCount;
        var random = new Random(372);
        editor.RandomizeProthean(0, random);
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        editor.RandomizeProthean(1, random);
        Assert.IsTrue(editor.MatchedMorphFeatureItems.Any(f => f.Value != 0));
        var shuffled = Live().ToRon();
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(start, Live().ToRon());
        editor.MorphRedoCommand.Execute(null);
        Assert.AreEqual(shuffled, Live().ToRon());
        var rolls = Enumerable.Range(0, 80).Select(_ =>
        {
            editor.RandomizeProthean(2, random);
            return (editor.SelectedProtheanTone, editor.ProtheanPattern);
        }).ToList();
        CollectionAssert.AreEquivalent(ProtheanMorph.Tones, rolls.Select(r => r.SelectedProtheanTone).Distinct().ToArray());
        CollectionAssert.AreEquivalent(ProtheanMorph.Patterns, rolls.Select(r => r.ProtheanPattern).Distinct().ToArray());
        Assert.IsTrue(editor.MatchedMorphFeatureItems.All(f => Math.Abs(f.Value) <= 1));
        editor.LockProtheanSkinTones = false;
        editor.RandomizeProthean(1, random);
        Assert.IsNull(editor.SelectedProtheanTone);
        editor.LockProtheanSkinTones = true;
        var tint = System.Windows.Media.Color.FromRgb(172, 85, 155);
        var ink = System.Windows.Media.Color.FromRgb(33, 19, 10);
        editor.ProtheanPatternPicker.SetCurrentValue(ComboBox.SelectedItemProperty, "Rosettes");
        editor.ProtheanSkinTintPicker.SetCurrentValue(LegendaryExplorer.SharedUI.Controls.ColorPicker.SelectedColorProperty, tint);
        editor.ProtheanMarkingsPicker.SetCurrentValue(LegendaryExplorer.SharedUI.Controls.ColorPicker.SelectedColorProperty, ink);
        var ron = Live();
        var skin = new MorphSkin(tint, "Rosettes", ink);
        Assert.AreEqual(skin.Path, ron.TextureParameters["Diff"]);
        editor.SelectedProtheanTone = "Teal";
        editor.ProtheanPattern = "Natural";
        Invoke(editor, "ImportMorphRon", ron);
        Assert.AreEqual(tint, editor.ProtheanTint);
        Assert.AreEqual(ink, editor.ProtheanMarkings);
        Assert.AreEqual("Rosettes", editor.ProtheanPattern);
        Assert.AreEqual(exports, draft.Package.ExportCount);
        editor.ApplyMorphDraft();
        var baked = draft.Package.FindExport(skin.Path);
        Assert.AreEqual(2048, baked.GetProperty<IntProperty>("SizeX").Value);
        Assert.HasCount(12, ObjectBinary.From<UTexture2D>(baked).Mips);
        using var destination = MEPackageHandler.CreateMemoryEmptyPackage("Test.pcc", MEGame.LE3);
        using var restored = CreateEditor(draft.Import(destination, null, "Prothean"));
        Assert.AreEqual(tint, restored.ProtheanTint);
        Assert.AreEqual(ink, restored.ProtheanMarkings);
        Assert.AreEqual("Rosettes", restored.ProtheanPattern);
    }

    [STATestMethod]
    public void VorchaDraftAndImportedFaceRandomizeAllLodsAsOneUndoableEdit()
    {
        using var draft = new MorphDraft(MEGame.LE1, null, default, BioMorphSpecies.Vorcha);
        using var destination = MEPackageHandler.CreateMemoryEmptyPackage("Test.pcc", MEGame.LE1);
        void Edit(ExportEntry face, bool isDraft)
        {
            using var editor = CreateEditor(face);
            editor.IsMorphDraft = isDraft;
            var head = face.FileRef.GetUExport(face.GetProperty<ObjectProperty>("m_oBaseHead").Value);
            var catalog = (System.Runtime.CompilerServices.ITuple)Invoke(editor, "LoadMorphTargetCatalog", face, head);
            typeof(MeshRenderer).GetField("MorphTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, catalog[0]);
            Invoke(editor, "CompleteMorphEditorPreviewLoad");
            Assert.HasCount(17, editor.MatchedMorphFeatureItems.ToArray());
            Assert.IsFalse(editor.HasUnsavedMorphChanges);
            string Live() => ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon();
            string start = Live();
            editor.MorphRandomizationStrength = 0;
            Invoke(editor, "RandomizeMorphFeatures_Click", null, new RoutedEventArgs());
            Assert.AreEqual(start, Live());
            editor.MorphRandomizationStrength = 2;
            Invoke(editor, "RandomizeMorphFeatures_Click", null, new RoutedEventArgs());
            string shuffled = Live();
            Assert.AreNotEqual(start, shuffled);
            Assert.IsTrue(editor.MatchedMorphFeatureItems.Any(item => item.Value != 0));
            Assert.IsTrue(editor.MatchedMorphFeatureItems.All(item => Math.Abs(item.Value) <= 1));
            var stripes = editor.MorphColorOverrides.Single(c => c.Name == "TUR_HED_Tatt_01");
            Assert.AreEqual(1, new[] { stripes.R, stripes.G, stripes.B }.Count(v => v != 0));
            Assert.HasCount(1, editor.MorphUndoDescriptions.ToArray());
            editor.MorphUndoCommand.Execute(null);
            Assert.AreEqual(start, Live());
            editor.MorphRedoCommand.Execute(null);
            Assert.AreEqual(shuffled, Live());
            if (!isDraft) return;
            var neutral = ObjectBinary.From<BioMorphFace>(face).LODs;
            editor.ApplyMorphDraft();
            var changed = ObjectBinary.From<BioMorphFace>(face).LODs;
            Assert.IsTrue(neutral.Zip(changed).All(pair => !pair.First.SequenceEqual(pair.Second)));
        }
        Edit(draft.Face, true);
        Edit(draft.Import(destination, null, "TestVorcha"), false);
    }

    [STATestMethod]
    public void DraftHistoryRestoresRandomizationManualBonesAndCustomTintTogether()
    {
        using var draft = new MorphDraft(MEGame.LE3, null, default, BioMorphSpecies.Drell);
        using var editor = CreateEditor(draft.Face);
        editor.IsMorphDraft = true;
        var head = draft.Package.GetUExport(draft.Face.GetProperty<ObjectProperty>("m_oBaseHead").Value);
        var catalog = (System.Runtime.CompilerServices.ITuple)Invoke(editor, "LoadMorphTargetCatalog", draft.Face, head);
        typeof(MeshRenderer).GetField("MorphTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, catalog[0]);
        Invoke(editor, "CompleteMorphEditorPreviewLoad");
        string Live() => ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon();
        var initial = Live();
        editor.HideMorphGear = true;
        editor.HideMorphHair = true;
        editor.LockDrellSkinTones = false;
        Assert.IsFalse(editor.MorphUndoCommand.CanExecute(null));
        editor.MorphSkeletonItems.First().Y += 2;
        editor.DrellTint = System.Windows.Media.Colors.DarkOrchid;
        var manual = Live();
        int exports = draft.Package.ExportCount;
        editor.RandomizeDrell(1, new Random(87));
        var randomized = Live();
        Assert.AreNotEqual(manual, randomized);
        Assert.HasCount(3, editor.MorphUndoDescriptions.ToArray());
        editor.MorphUndoCommand.Execute(null);
        Assert.AreEqual(manual, Live());
        Assert.AreEqual(System.Windows.Media.Colors.DarkOrchid, editor.DrellTint);
        editor.MorphUndoCommand.Execute(2);
        Assert.AreEqual(initial, Live());
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        editor.MorphRedoCommand.Execute(3);
        Assert.AreEqual(randomized, Live());
        Assert.IsTrue(editor.HideMorphGear && editor.HideMorphHair);
        Assert.AreEqual(exports, draft.Package.ExportCount);
    }

    [STATestMethod]
    public void UndoRestoresOriginalHairAndGearAfterAnOverride()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("HairHistory.pcc", MEGame.LE3);
        var morph = CreateMorph(package);
        var gear = package.CreateExport("Hat", "SkeletalMesh");
        morph.WriteProperty(new ArrayProperty<ObjectProperty>(new[] { new ObjectProperty(gear) }, "m_oOtherMeshes"));
        using var editor = CreateEditor(morph);
        var initial = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Invoke(editor, "ImportMorphRon", CreateRon());
        Invoke(editor, "BaldinatorMorph_Click", null, new RoutedEventArgs());
        Invoke(editor, "WriteMorphEditorValues", morph);
        Assert.AreEqual(0, morph.GetProperty<ObjectProperty>("m_oHairMesh").Value);
        editor.MorphUndoCommand.Execute(2);
        Assert.AreEqual(initial.ToRon(), ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon());
        Invoke(editor, "WriteMorphEditorValues", morph);
        Assert.AreEqual(initial.HairMesh, morph.GetProperty<ObjectProperty>("m_oHairMesh").ResolveToEntry(package).MemoryFullPath);
        Assert.AreEqual(gear.UIndex, morph.GetProperty<ArrayProperty<ObjectProperty>>("m_oOtherMeshes").Single().Value);
    }

    [STATestMethod]
    public void DrellSelectorAndRandomizerPersistTheSelectedSkinAndSculpt()
    {
        using var draft = new MorphDraft(MEGame.LE3, null, default, BioMorphSpecies.Drell);
        using var editor = CreateEditor(draft.Face);
        editor.IsMorphDraft = true;
        var head = draft.Package.GetUExport(draft.Face.GetProperty<ObjectProperty>("m_oBaseHead").Value);
        var catalog = (System.Runtime.CompilerServices.ITuple)Invoke(editor, "LoadMorphTargetCatalog", draft.Face, head);
        typeof(MeshRenderer).GetField("MorphTargets", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, catalog[0]);
        Invoke(editor, "CompleteMorphEditorPreviewLoad");
        Assert.AreEqual(32, editor.MatchedMorphFeatureItems.Count());
        Assert.IsTrue(editor.IsDrellMorph);
        Assert.IsFalse(editor.CanToggleTurianTattoos);
        Assert.AreEqual("Green", editor.SelectedDrellTone);
        Assert.AreEqual(DrellSkinTint.Presets["Green"], editor.DrellSkinTintPicker.SelectedColor);
        Assert.IsTrue(editor.LockDrellSkinTonesCheckbox.IsChecked == true);
        editor.RandomizeDrell(0, new Random(5));
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        var random = new Random(721);
        var tones = Enumerable.Range(0, 40).Select(i =>
        {
            editor.RandomizeDrell(i % 2 == 0 ? 1 : 2, random);
            return editor.SelectedDrellTone;
        }).Distinct().ToArray();
        CollectionAssert.AreEquivalent(new[] { "Green", "Blue", "Yellow", "Tan", "Brown" }, tones);
        editor.LockDrellSkinTonesCheckbox.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Assert.IsFalse(editor.LockDrellSkinTones);
        var colors = Enumerable.Range(0, 12).Select(_ =>
        {
            editor.RandomizeDrell(1, random);
            Assert.IsNull(editor.SelectedDrellTone);
            return editor.DrellTint.Value;
        }).Distinct().ToArray();
        Assert.HasCount(12, colors);
        editor.LockDrellSkinTones = true;
        Assert.AreEqual(colors.Last(), editor.DrellTint);
        editor.RandomizeDrell(0, random);
        Assert.AreEqual(colors.Last(), editor.DrellTint);
        editor.RandomizeDrell(1, random);
        Assert.IsTrue(editor.DrellTones.Contains(editor.SelectedDrellTone));
        Assert.IsTrue(editor.MorphFeatureItems.All(f => Math.Abs(f.Value) <= 1));
        Assert.IsTrue(editor.MorphFeatureItems.Any(f => f.Value != 0));
        var features = editor.MorphFeatureItems.Select(f => f.Value).ToArray();
        editor.DrellSkinTone.SetCurrentValue(ComboBox.SelectedItemProperty, "Blue");
        Assert.AreEqual("Blue", editor.SelectedDrellTone);
        CollectionAssert.AreEqual(features, editor.MorphFeatureItems.Select(f => f.Value).ToArray());
        editor.ApplyMorphDraft();
        using var reloaded = CreateEditor(draft.Face);
        Assert.AreEqual("Blue", reloaded.SelectedDrellTone);
        CollectionAssert.AreEqual(features, reloaded.MorphFeatureItems.Select(f => f.Value).ToArray());
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        var geometry = ObjectBinary.From<BioMorphFace>(draft.Face);
        for (int i = 0; i < geometry.LODs.Length; i++)
        {
            Assert.IsTrue(geometry.LODs[i].Zip(mesh.LODModels[i].VertexBufferGPUSkin.VertexData,
                (position, vertex) => position != vertex.Position).Any(changed => changed));
        }
    }

    [STATestMethod]
    public void DrellCustomTintSurvivesRonAndSaveAsWithoutChangingTheOriginal()
    {
        using var draft = new MorphDraft(MEGame.LE2, null, default, BioMorphSpecies.Drell);
        using var editor = CreateEditor(draft.Face);
        int exports = draft.Package.ExportCount;
        var tint = System.Windows.Media.Color.FromRgb(167, 74, 183);
        editor.DrellSkinTintPicker.SetCurrentValue(LegendaryExplorer.SharedUI.Controls.ColorPicker.SelectedColorProperty, tint);
        Assert.IsTrue(editor.LockDrellSkinTones);
        Assert.AreEqual(tint, editor.DrellTint);
        Assert.IsNull(editor.SelectedDrellTone);
        Assert.IsTrue(editor.HasUnsavedMorphChanges);
        var ron = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.AreEqual("LEX_Drell.DRL_Head_Diff_RGBA74AB7", ron.TextureParameters["Diff"]);
        editor.SelectedDrellTone = "Brown";
        Assert.AreEqual(DrellSkinTint.Presets["Brown"], editor.DrellSkinTintPicker.SelectedColor);
        Invoke(editor, "ImportMorphRon", ron);
        Assert.AreEqual(tint, editor.DrellTint);
        Assert.AreEqual(exports, draft.Package.ExportCount);

        var clone = EntryCloner.CloneTree(draft.Face);
        Invoke(editor, "WriteMorphEditorValues", clone);
        var texture = draft.Package.FindExport(DrellSkinTint.PathFor(tint), "Texture2D");
        Assert.IsNotNull(texture);
        Assert.AreEqual(texture.UIndex, editor.MorphTextureOverrides.Single().EntryIndex);
        Assert.AreEqual(4096, texture.GetProperty<IntProperty>("SizeX").Value);
        Assert.HasCount(13, ObjectBinary.From<UTexture2D>(texture).Mips);
        int saved = draft.Package.ExportCount;
        Invoke(editor, "WriteMorphEditorValues", clone);
        Assert.AreEqual(saved, draft.Package.ExportCount);
        using var restored = CreateEditor(clone);
        Assert.AreEqual(tint, restored.DrellTint);
        Assert.AreEqual(ron.TextureParameters["Diff"], ((HeadMorph)Invoke(restored, "CreateMorphRon")).TextureParameters["Diff"]);
        using var original = CreateEditor(draft.Face);
        Assert.AreEqual("Green", original.SelectedDrellTone);

        // Apply the same tint to the draft and check the custom diffuse follows the
        // regular Drell textures into the DLC cache only once.
        Invoke(editor, "WriteMorphEditorValues", draft.Face);
        var root = Directory.CreateTempSubdirectory("DrellTint");
        try
        {
            var cooked = root.CreateSubdirectory("DLC_MOD_Tint/CookedPCConsole");
            using var package = MEPackageHandler.CreateMemoryEmptyPackage(Path.Combine(cooked.FullName, "Tint.pcc"), MEGame.LE2);
            draft.Import(package, null, "First");
            var cache = cooked.GetFiles("*.tfc").Single();
            var diffuse = package.FindExport(texture.InstancedFullPath, "Texture2D");
            Assert.AreEqual("Textures_DLC_MOD_Tint", diffuse.GetProperty<NameProperty>("TextureFileCacheName").Value.Name);
            Assert.AreEqual(6, ObjectBinary.From<UTexture2D>(diffuse).Mips.Count(m => m.IsLocallyStored));
            long size = cache.Length;
            draft.Import(package, null, "Second");
            Assert.AreEqual(size, cooked.GetFiles("*.tfc").Single().Length);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [STATestMethod]
    public void TurianTattoosSwitchBothLayersAndKeepCleanSkinOnSaveAndReload()
    {
        using var library = MEPackageHandler.OpenMEPackage(TurianFemaleMorph.LibraryPath, forceLoadFromDisk: true);
        var face = library.FindExport("TurianFemale");
        using var editor = CreateEditor(face);
        Assert.IsTrue(editor.CanToggleTurianTattoos);
        var first = editor.MorphScalarOverrides.Single(x => x.Name == "TUR_HED_Tatt_01_Scalar");
        var second = editor.MorphScalarOverrides.Single(x => x.Name == "TUR_HED_Tatt_02_Scalar");
        var diffuse = editor.MorphTextureOverrides.Single(x => x.Name == "TUR_HED_Diff");
        var mask = editor.MorphTextureOverrides.Single(x => x.Name == "TUR_HED_Tatt");
        int clean = library.FindExport(TurianFemaleMorph.CleanDiffuse).UIndex;
        Assert.AreEqual(clean, diffuse.EntryIndex);
        second.Value = 0.4f;
        first.Value = 0;
        Assert.IsTrue(editor.TurianTattoosEnabled);
        Assert.AreEqual(clean, diffuse.EntryIndex);
        editor.TurianTattoosCheckbox.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Assert.AreEqual(0f, second.Value);
        Assert.AreEqual(clean, diffuse.EntryIndex);
        Assert.AreEqual(library.FindExport(TurianFemaleMorph.NoTattoo).UIndex, mask.EntryIndex);
        editor.TurianTattoosEnabled = true;
        Assert.AreEqual(0.4f, second.Value);
        Assert.AreEqual(clean, diffuse.EntryIndex);
        Assert.AreEqual(library.FindExport(TurianFemaleMorph.TattooMask).UIndex, mask.EntryIndex);
        second.Value = 0;
        Assert.IsFalse(editor.TurianTattoosEnabled);
        Assert.AreEqual(clean, diffuse.EntryIndex);
        Invoke(editor, "WriteMorphEditorValues", face);
        using var reopened = CreateEditor(face);
        Assert.IsFalse(reopened.TurianTattoosEnabled);
        var reloaded = reopened.MorphTextureOverrides.Single(x => x.Name == "TUR_HED_Diff");
        Assert.AreEqual(clean, reloaded.EntryIndex);
        reopened.TurianTattoosEnabled = true;
        Assert.AreEqual(clean, reloaded.EntryIndex);
        var custom = library.CreateExport("Custom", "Texture2D");
        reloaded.EntryIndex = custom.UIndex;
        reopened.TurianTattoosEnabled = false;
        Assert.AreEqual(custom.UIndex, reloaded.EntryIndex);
    }

    [STATestMethod]
    public void OlderTurianFaceUsesItsCleanDiffuseEvenWithTattoosEnabled()
    {
        using var library = MEPackageHandler.OpenMEPackage(TurianFemaleMorph.LibraryPath, forceLoadFromDisk: true);
        var material = library.FindExport("TurianFemale.BioMaterialOverride");
        var textures = material.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides");
        textures.Single(t => t.GetProp<NameProperty>("nName").Value == "TUR_HED_Diff")
            .GetProp<ObjectProperty>("m_pTexture").Value = library.FindExport(TurianFemaleMorph.LegacyDiffuse).UIndex;
        material.WriteProperty(textures);
        var face = library.FindExport("TurianFemale");
        using var editor = CreateEditor(face);
        Assert.IsTrue(editor.TurianTattoosEnabled);
        Invoke(editor, "WriteMorphEditorValues", face);
        var saved = material.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides");
        Assert.AreEqual(library.FindExport(TurianFemaleMorph.CleanDiffuse).UIndex,
            saved.Single(t => t.GetProp<NameProperty>("nName").Value == "TUR_HED_Diff").GetProp<ObjectProperty>("m_pTexture").Value);
    }

    [STATestMethod]
    public void HideGearOnlyChangesThePreviewAndKeepsSavedAccessories()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("Gear.pcc", MEGame.LE3);
        var morph = CreateMorph(package);
        var hat = package.CreateExport("Hat", "SkeletalMesh");
        morph.WriteProperty(new ArrayProperty<ObjectProperty>(new[] { new ObjectProperty(hat) }, "m_oOtherMeshes"));
        using var editor = CreateEditor(morph);
        var toggle = editor.HideMorphGearCheckbox;
        Assert.IsFalse(editor.IsMorphAttachmentHidden(hair: false));
        toggle.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        Assert.IsTrue(editor.IsMorphAttachmentHidden(hair: false));
        Assert.IsFalse(editor.IsMorphAttachmentHidden(hair: true));
        Assert.IsFalse(editor.HasUnsavedMorphChanges);

        var ron = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.AreEqual(hat.MemoryFullPath, ron.AccessoryMeshes.Single());
        Invoke(editor, "WriteMorphEditorValues", morph);
        Assert.AreEqual(hat.UIndex, morph.GetProperty<ArrayProperty<ObjectProperty>>("m_oOtherMeshes").Single().Value);

        editor.HideMorphHair = true;
        toggle.SetCurrentValue(CheckBox.IsCheckedProperty, false);
        Assert.IsFalse(editor.IsMorphAttachmentHidden(hair: false));
        Assert.IsTrue(editor.IsMorphAttachmentHidden(hair: true));
    }

    [STATestMethod]
    public void ImportStagesEveryFieldAndExportsLiveEditsWithoutChangingThePackage()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("RonEditor.pcc", MEGame.LE3);
        ExportEntry morph = CreateMorph(package);
        using var editor = CreateEditor(morph);
        byte[] original = morph.Data.ToArray();
        int imports = package.ImportCount, exports = package.ExportCount;
        HeadMorph input = CreateRon();
        Invoke(editor, "ImportMorphRon", input);
        Assert.IsTrue(editor.HasUnsavedMorphChanges);
        Assert.AreEqual(imports, package.ImportCount);
        Assert.AreEqual(exports, package.ExportCount);
        CollectionAssert.AreEqual(original, morph.Data);

        editor.MorphScalarOverrides.Single().Value = 0.625f;
        editor.MorphSkeletonItems.Single().X = 4.5f;
        HeadMorph output = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.AreEqual(morph.GetProperty<ObjectProperty>("m_oHairMesh").ResolveToEntry(package).MemoryFullPath, output.HairMesh);
        CollectionAssert.AreEqual(input.AccessoryMeshes, output.AccessoryMeshes);
        Assert.AreEqual(input.TextureParameters["Diffuse"], output.TextureParameters["Diffuse"]);
        Assert.AreEqual(0.625f, output.ScalarParameters["Roughness"]);
        Assert.AreEqual(4.5f, output.OffsetBones["head"].X);
        Assert.AreEqual(input.VectorParameters["SkinTone"].B, output.VectorParameters["SkinTone"].B);
        CollectionAssert.AreEqual(input.Lod0Vertices, output.Lod0Vertices);
        CollectionAssert.AreEqual(input.Lod3Vertices, output.Lod3Vertices);
        Assert.AreEqual(output.ToRon(), HeadMorph.FromRon(output.ToRon()).ToRon());
        Assert.IsTrue(editor.HasUnsavedMorphChanges);
    }

    [STATestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void BothSaveTargetsKeepAllLodsAndAssetReferences(MEGame game)
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("RonSave.pcc", game);
        ExportEntry morph = CreateMorph(package);
        using var editor = CreateEditor(morph);
        byte[] original = morph.Data.ToArray();
        HeadMorph input = CreateRon();
        input.HairMesh = "BIOG_Test.Hair.Style";
        string existingHair = morph.GetProperty<ObjectProperty>("m_oHairMesh").ResolveToEntry(package).MemoryFullPath;
        Invoke(editor, "ImportMorphRon", input);
        ExportEntry clone = EntryCloner.CloneTree(morph);
        Invoke(editor, "WriteMorphEditorValues", clone);
        CollectionAssert.AreEqual(original, morph.Data);
        AssertSaved(clone, input, existingHair);
        Invoke(editor, "WriteMorphEditorValues", morph);
        AssertSaved(morph, input, existingHair);
        Invoke(editor, "UnloadMorphEditor");
        using var cache = new PackageCache();
        Invoke(editor, "InitializeMorphEditor", morph, cache);
        HeadMorph reloaded = (HeadMorph)Invoke(editor, "CreateMorphRon");
        input.HairMesh = existingHair;
        // Unreal's name table is case-insensitive and may retain existing capitalization.
        Assert.AreEqual(input.ToRon(), reloaded.ToRon(), StringComparer.OrdinalIgnoreCase);
    }

    [STATestMethod]
    public void BadLaterLodOrAssetTypeLeavesExistingEditsAndPackageUntouched()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("RonInvalid.pcc", MEGame.LE3);
        ExportEntry morph = CreateMorph(package);
        using var editor = CreateEditor(morph);
        string original = ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon();
        HeadMorph input = CreateRon();
        input.Lod3Vertices.Add(Vector3.One);
        Assert.IsInstanceOfType<InvalidDataException>(Assert.ThrowsExactly<TargetInvocationException>(() => Invoke(editor, "ImportMorphRon", input)).InnerException);
        Assert.AreEqual(original, ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon());
        Assert.IsFalse(editor.HasUnsavedMorphChanges);

        input = CreateRon();
        input.TextureParameters["Diffuse"] = morph.MemoryFullPath;
        Assert.IsInstanceOfType<InvalidDataException>(Assert.ThrowsExactly<TargetInvocationException>(() => Invoke(editor, "ImportMorphRon", input)).InnerException);
        Assert.AreEqual(original, ((HeadMorph)Invoke(editor, "CreateMorphRon")).ToRon());
    }

    [STATestMethod]
    public void ReadOnlyAllowsExportButCannotImportAndNewLoadsClearStagedReferences()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("RonReadOnly.pcc", MEGame.LE3);
        ExportEntry morph = CreateMorph(package);
        using var editor = CreateEditor(morph);
        editor.IsMorphEditorReadOnly = true;
        Assert.IsFalse(editor.ImportMorphRonButton.IsEnabled);
        Assert.IsTrue(editor.ExportMorphRonButton.IsEnabled);
        Invoke(editor, "ImportMorphRon", CreateRon());
        Assert.IsFalse(editor.HasUnsavedMorphChanges);
        editor.IsMorphEditorReadOnly = false;
        Invoke(editor, "ImportMorphRon", CreateRon());
        Invoke(editor, "UnloadMorphEditor");
        using var cache = new PackageCache();
        Invoke(editor, "InitializeMorphEditor", morph, cache);
        HeadMorph result = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.AreEqual(morph.GetProperty<ObjectProperty>("m_oHairMesh").ResolveToEntry(package).MemoryFullPath, result.HairMesh);
        Assert.IsEmpty(result.AccessoryMeshes);
        Assert.IsEmpty(result.TextureParameters);
    }

    [STATestMethod]
    public void LocalMemoryPathsReuseExistingAssetsAndBaldinatorOverridesImportedHair()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("RonLocal.pcc", MEGame.LE3);
        ExportEntry morph = CreateMorph(package);
        ExportEntry texture = package.CreateExport("Texture", "Texture2D");
        using var editor = CreateEditor(morph);
        HeadMorph input = CreateRon();
        IEntry hair = morph.GetProperty<ObjectProperty>("m_oHairMesh").ResolveToEntry(package);
        input.HairMesh = hair.MemoryFullPath;
        input.AccessoryMeshes = [hair.MemoryFullPath];
        input.TextureParameters["Diffuse"] = texture.MemoryFullPath;
        Invoke(editor, "ImportMorphRon", input);
        Invoke(editor, "WriteMorphEditorValues", morph);
        Assert.IsFalse(package.Imports.Any(import => import.InstancedFullPath == hair.MemoryFullPath));
        Assert.IsFalse(package.Imports.Any(import => import.InstancedFullPath == texture.MemoryFullPath));
        Assert.AreEqual(hair.UIndex, morph.GetProperty<ObjectProperty>("m_oHairMesh").Value);
        Invoke(editor, "BaldinatorMorph_Click", null, new RoutedEventArgs());
        Assert.AreEqual("None", ((HeadMorph)Invoke(editor, "CreateMorphRon")).HairMesh);
        Invoke(editor, "WriteMorphEditorValues", morph);
        Assert.AreEqual(0, morph.GetProperty<ObjectProperty>("m_oHairMesh").Value);
    }

    private static void AssertSaved(ExportEntry morph, HeadMorph input, string expectedHair)
    {
        PropertyCollection props = morph.GetProperties();
        Assert.AreEqual(expectedHair, props.GetProp<ObjectProperty>("m_oHairMesh").ResolveToEntry(morph.FileRef).MemoryFullPath);
        var accessories = props.GetProp<ArrayProperty<ObjectProperty>>("m_oOtherMeshes");
        Assert.AreEqual(input.AccessoryMeshes[0], morph.FileRef.GetEntry(accessories[0].Value).MemoryFullPath);
        Assert.HasCount(4, ObjectBinary.From<BioMorphFace>(morph).LODs);
        CollectionAssert.AreEqual(input.Lod3Vertices.ToArray(), ObjectBinary.From<BioMorphFace>(morph).LODs[3]);
        var material = (ExportEntry)props.GetProp<ObjectProperty>("m_oMaterialOverrides").ResolveToEntry(morph.FileRef);
        var texture = material.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides").Single();
        Assert.AreEqual(input.TextureParameters["Diffuse"], morph.FileRef.GetEntry(texture.GetProp<ObjectProperty>("m_pTexture").Value).MemoryFullPath);
    }

    [STATestMethod]
    public void ResolvesSkinMaskFromNamedPackageWithoutEditingNpcAndPortsItWhenSaved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "MorphRon-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string sourceFile = Path.Combine(directory, "RonSkinAssets.pcc");
            using (IMEPackage source = MEPackageHandler.CreateMemoryEmptyPackage(sourceFile, MEGame.LE3))
            {
                ExportEntry parent = source.CreateExport("Masks", "Package", indexed: false);
                ExportEntry mask = source.CreateExport("SkinMask", "Texture2D", parent, indexed: false);
                mask.WriteBinary(new UTexture2D { Mips = [], TextureGuid = Guid.NewGuid() });
                source.Save(sourceFile);
            }
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage(Path.Combine(directory, "BioNPC_Test.pcc"), MEGame.LE3);
            ExportEntry morph = CreateMorph(package);
            using var editor = CreateEditor(morph);
            using var cache = new PackageCache();
            const string path = "RonSkinAssets.Masks.SkinMask";
            var flags = package.Flags;
            int imports = package.ImportCount, exports = package.ExportCount;
            var resolved = (ExportEntry)Invoke(editor, "ResolveMorphRonAsset", path, "Texture2D", cache);
            Assert.IsNotNull(resolved, "The NPC's RequireImportsAlreadyLoaded flag must not prevent lookup of RON skin textures.");
            Assert.AreEqual(path, resolved.MemoryFullPath);
            Assert.AreEqual(flags, package.Flags);
            Assert.AreEqual(imports, package.ImportCount);
            Assert.AreEqual(exports, package.ExportCount);

            HeadMorph input = CreateRon();
            input.TextureParameters["Diffuse"] = path;
            Invoke(editor, "ImportMorphRon", input);
            Invoke(editor, "WriteMorphEditorValues", morph);
            var material = (ExportEntry)morph.GetProperty<ObjectProperty>("m_oMaterialOverrides").ResolveToEntry(package);
            var parameter = material.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides").Single();
            IEntry savedTexture = parameter.GetProp<ObjectProperty>("m_pTexture").ResolveToEntry(package);
            Assert.IsInstanceOfType<ExportEntry>(savedTexture, "Seek-free NPC packages need the texture copied in, not an unresolved runtime import.");
            Assert.AreEqual(path, savedTexture.InstancedFullPath);
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    [DataRow("MissingPackage.Mask", false, true)]
    [DataRow("ExistingPackage.Mask", true, false)]
    [DataRow("None", false, false)]
    [DataRow(null, false, false)]
    public void MissingRonTextureKeepsMaterialBaselineButExplicitNoneStillClearsIt(string path, bool loaded, bool keep)
        => Assert.AreEqual(keep, MeshRenderer.ShouldKeepMorphMaterialTexture(path, loaded));

    [STATestMethod]
    public void RetainedHairMeshKeepsItsTextureReferencesWhenRonUsesAnUnavailableCustomHairstyle()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("HairRon.pcc", MEGame.LE3);
        ExportEntry morph = CreateMorph(package);
        ExportEntry hairTexture = package.CreateExport("ExistingHairTexture", "Texture2D");
        using var editor = CreateEditor(morph);
        editor.MorphTextureOverrides.Add(new MorphTextureOverrideItem("HAIR_Diff", hairTexture.UIndex, () => { }));
        HeadMorph input = CreateRon();
        input.HairMesh = "MissingCustomHair.Style.Mesh";
        input.TextureParameters["HAIR_Diff"] = "MissingCustomHair.Style.Diffuse";
        input.TextureParameters["HAIR_Norm"] = "None";
        Invoke(editor, "ImportMorphRon", input);
        HeadMorph output = (HeadMorph)Invoke(editor, "CreateMorphRon");
        Assert.AreEqual(hairTexture.MemoryFullPath, output.TextureParameters["HAIR_Diff"]);
        Assert.IsFalse(output.TextureParameters.ContainsKey("HAIR_Norm"));
        Assert.AreEqual(input.VectorParameters["SkinTone"], output.VectorParameters["SkinTone"]);
        Invoke(editor, "WriteMorphEditorValues", morph);
        Assert.IsFalse(package.Imports.Any(import => import.InstancedFullPath.StartsWith("MissingCustomHair", StringComparison.OrdinalIgnoreCase)));
    }

    private static HeadMorph CreateRon() => new()
    {
        HairMesh = "None", AccessoryMeshes = ["BIOG_Test.Accessories.Visor"],
        MorphFeatures = new() { ["Nose"] = 0.3f }, OffsetBones = new() { ["head"] = new(1, 2, 3) },
        Lod0Vertices = [new(2, 3, 4)], Lod1Vertices = [new(5, 6, 7)], Lod2Vertices = [new(8, 9, 10)], Lod3Vertices = [new(11, 12, 13)],
        ScalarParameters = new() { ["Roughness"] = 0.5f }, VectorParameters = new() { ["SkinTone"] = new(0.1f, 0.2f, 0.3f, 1) },
        TextureParameters = new() { ["Diffuse"] = "BIOG_Test.Textures.Face_Diff" }
    };

    private static ExportEntry CreateMorph(IMEPackage package, string name = "Morph")
    {
        ExportEntry head = package.FindExport("Head") ?? package.CreateExport("Head", "SkeletalMesh");
        ExportEntry hair = package.FindExport("Hair") ?? package.CreateExport("Hair", "SkeletalMesh");
        ExportEntry morph = package.CreateExport(name, "BioMorphFace");
        morph.WritePropertiesAndBinary(new PropertyCollection { new ObjectProperty(head, "m_oBaseHead"), new ObjectProperty(hair, "m_oHairMesh") },
            new BioMorphFace { LODs = [[Vector3.Zero], [Vector3.Zero], [Vector3.Zero], [Vector3.Zero]] });
        return morph;
    }

    private static BioMorphFaceEditor CreateEditor(ExportEntry morph)
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, typeof(BioMorphFaceEditor).Assembly);
        var editor = new BioMorphFaceEditor();
        typeof(ExportLoaderControl).GetProperty(nameof(ExportLoaderControl.CurrentLoadedExport))!.SetValue(editor, morph);
        using var cache = new PackageCache();
        Invoke(editor, "InitializeMorphEditor", morph, cache);
        return editor;
    }

    private static object Invoke(MeshRenderer editor, string name, params object[] args) => typeof(MeshRenderer)
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, args);
}
