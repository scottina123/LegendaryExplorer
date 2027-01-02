using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Presets;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.Win32;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.VfxCreator.UI;

public partial class VfxCreatorWindow
{
    private const string EmitterClipboardPrefix = "LEX_VFX_EMITTER::";

    // =========================================================================
    // TOOLBAR ACTIONS (New, Open, Save/Commit, Import, Export, Playback)
    // =========================================================================

    private void NewEffect_Click(object sender, RoutedEventArgs e)
    {
        VfxProjectDocument before = document?.Clone();
        MEGame game = targetPackage?.Game ?? document?.TargetGame ?? MEGame.LE3;
        LoadDocument(VfxProjectDocument.CreateEmpty(game, "FX_NewEffect"), resetUndo: false, resetSim: true);
        RecordUndo("New empty effect", null, before);
        StatusText.Text = "Created new empty particle system.";
    }

    private void OpenExisting_Click(object sender, RoutedEventArgs e)
    {
        IMEPackage pkg = targetPackage;
        if (pkg is null)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Open Package Containing ParticleSystem",
                Filter = "Mass Effect Packages (*.pcc;*.upk;*.sfm;*.u)|*.pcc;*.upk;*.sfm;*.u|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;
            pkg = MEPackageHandler.OpenMEPackage(dlg.FileName);
            AttachPackage(pkg, ownsPackage: true, assignmentMode: false);
        }

        List<ExportEntry> psysList = pkg.Exports.Where(ex => !ex.IsDefaultObject && ex.ClassName == "ParticleSystem").ToList();
        if (psysList.Count == 0)
        {
            MessageBox.Show(this, "No ParticleSystem exports exist in this package yet.", "Open ParticleSystem");
            return;
        }

        string[] items = psysList.Select(p => $"{p.UIndex}: {p.InstancedFullPath}").ToArray();
        string chosen = InputComboBoxDialog.GetValue(this, "Select a ParticleSystem to edit:", "Open ParticleSystem", items, items[0]);
        if (string.IsNullOrEmpty(chosen)) return;
        int idx = Array.IndexOf(items, chosen);
        if (idx >= 0)
        {
            // Whatever is picked for an emitter in an assignment session, other emitters can be using it
            LoadExistingParticleSystem(psysList[idx], isAssignmentSession ? emitterSession?.Emitter : null);
        }
    }

    private async void SaveCommit_Click(object sender, RoutedEventArgs e)
    {
        if (document is null) return;

        if (targetPackage is null)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save New Package With Generated VFX",
                FileName = $"{document.Name}.pcc",
                Filter = "Mass Effect Package (*.pcc)|*.pcc"
            };
            if (dlg.ShowDialog() != true) return;
            MEPackageHandler.CreateAndSavePackage(dlg.FileName, document.TargetGame);
            IMEPackage createdPkg = MEPackageHandler.OpenMEPackage(dlg.FileName);
            AttachPackage(createdPkg, ownsPackage: true, assignmentMode: false);
        }

        // (for an emitter's effect, what the package itself lacks is checked once it has been prepared)
        VfxValidationResult validation = VfxAssetValidator.Validate(document, emitterSession is null ? targetPackage : null);
        if (!validation.IsValid)
        {
            MessageBox.Show(this, string.Join("\n", validation.Errors), "VFX Validation Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SaveCommitButton.IsEnabled = false;
        StatusText.Text = "Generating textures, materials, shaders, and ParticleSystem exports…";
        try
        {
            emitterSession?.PrepareSave(document);
            VfxPackageGenerationResult result = await VfxPackageGenerator.CommitToPackageAsync(targetPackage, document, compileShaders: true);
            CreatedOrEditedParticleSystem = result.ParticleSystemExport;
            bool emitterAssigned = emitterSession?.AssignToEmitter(result.ParticleSystemExport) == true;
            SyncSystemControls();

            if (ownsTargetPackage)
            {
                await targetPackage.SaveAsync();
            }

            string summary = $"Generated {result.ParticleSystemExport.InstancedFullPath} ({result.GeneratedTextures.Count} texture(s), {result.GeneratedMaterials.Count} material(s)).";
            if (emitterSession is not null)
            {
                summary += emitterAssigned
                    ? "\n\nThis is a clone that the emitter now uses. The original particle system wasn't changed."
                    : "\n\nThis is a clone. The original particle system wasn't changed.";
            }
            if (result.Notices.Count > 0)
            {
                summary += "\n\nNotes:\n• " + string.Join("\n• ", result.Notices);
            }
            StatusText.Text = $"Saved {result.ParticleSystemExport.InstancedFullPath}.";

            if (isAssignmentSession)
            {
                if (result.Notices.Count > 0)
                {
                    MessageBox.Show(this, summary, "VFX Created", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                DialogResult = true;
                Close();
            }
            else
            {
                MessageBox.Show(this, summary, "VFX Saved to Package", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Generation failed: {ex.Message}";
            MessageBox.Show(this, $"Failed to generate VFX assets:\n\n{ex.Message}", "VFX Creator Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SaveCommitButton.IsEnabled = true;
        }
    }

    private void CancelSession_Click(object sender, RoutedEventArgs e)
    {
        CreatedOrEditedParticleSystem = null;
        DialogResult = false;
        Close();
    }

    private void ImportJson_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import VFX Definition",
            Filter = "LEX VFX Preset (*.lexvfx.json;*.json)|*.lexvfx.json;*.json|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            VfxProjectDocument before = document?.Clone();
            VfxProjectDocument imported = VfxProjectDocument.FromJson(File.ReadAllText(dlg.FileName));
            imported.EditingParticleSystemUIndex = null;
            if (targetPackage is not null) imported.TargetGame = targetPackage.Game;
            LoadDocument(imported, resetUndo: false, resetSim: true);
            RecordUndo($"Import {imported.Name}", null, before);
            StatusText.Text = $"Imported '{imported.Name}' from {Path.GetFileName(dlg.FileName)}.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not import VFX JSON:\n{ex.Message}", "Import Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (document is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Export VFX Definition",
            FileName = $"{document.Name}.lexvfx.json",
            Filter = "LEX VFX Definition (*.lexvfx.json)|*.lexvfx.json"
        };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, document.ToJson());
        StatusText.Text = $"Exported VFX definition to {Path.GetFileName(dlg.FileName)}.";
    }

    private void Play_Click(object sender, RoutedEventArgs e) => renderContext.Simulation.Play();
    private void Pause_Click(object sender, RoutedEventArgs e) => renderContext.Simulation.Pause();
    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        renderContext.SeekTo(0f, keepPlaying: false);
        TimelineControl.SetCurrentTime(0f);
        Viewport3D.MarkRenderDirty();
    }
    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        renderContext.Simulation.Restart();
        TimelineControl.SetCurrentTime(0f);
        Viewport3D.MarkRenderDirty();
    }

    private void LoopCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (document is null) return;
        document.PreviewSettings.IsLooping = LoopCheck.IsChecked == true;
        renderContext.Simulation.Loop = document.PreviewSettings.IsLooping;
    }

    // =========================================================================
    // EMITTER LIST MANAGEMENT
    // =========================================================================

    private void EmittersListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi) return;
        selectedEmitter = EmittersListBox.SelectedItem as VfxEmitterDocument;
        renderContext.SetSelectedEmitter(selectedEmitter);
        SyncEmitterControls();
        TimelineControl.SetEmitters(document?.Emitters, selectedEmitter);
        CurveEditor.SetEmitter(selectedEmitter);
        Viewport3D.MarkRenderDirty();
    }

    private void EmitterToggle_Click(object sender, RoutedEventArgs e)
    {
        PushPreviewUpdate(resetSim: false);
    }

    private void AddEmitter_Click(object sender, RoutedEventArgs e)
    {
        if (document is null) return;
        VfxProjectDocument before = document.Clone();
        var emitter = new VfxEmitterDocument
        {
            Name = $"Emitter_{document.Emitters.Count + 1}",
            Material = new VfxMaterialAssignment
            {
                MaterialName = $"M_{document.Name}_E{document.Emitters.Count + 1}",
                DiffuseTextureId = document.Textures.FirstOrDefault()?.Id
            }
        };
        emitter.Material.ApplyPresetDefaults(VfxMaterialPresetKind.Additive);
        document.Emitters.Add(emitter);
        EmittersListBox.SelectedItem = emitter;
        RecordUndo($"Add emitter {emitter.Name}", null, before);
        PushPreviewUpdate(resetSim: false);
    }

    private void DuplicateEmitter_Click(object sender, RoutedEventArgs e)
    {
        if (document is null || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        var copy = selectedEmitter.Clone(newId: true);
        copy.Name += "_Copy";
        document.Emitters.Add(copy);
        EmittersListBox.SelectedItem = copy;
        RecordUndo($"Duplicate emitter {selectedEmitter.Name}", null, before);
        PushPreviewUpdate(resetSim: false);
    }

    private void DeleteEmitter_Click(object sender, RoutedEventArgs e)
    {
        if (document is null || selectedEmitter is null || document.Emitters.Count <= 1) return;
        VfxProjectDocument before = document.Clone();
        int idx = document.Emitters.IndexOf(selectedEmitter);
        string name = selectedEmitter.Name;
        document.Emitters.Remove(selectedEmitter);
        EmittersListBox.SelectedIndex = Math.Clamp(idx, 0, document.Emitters.Count - 1);
        RecordUndo($"Delete emitter {name}", null, before);
        PushPreviewUpdate(resetSim: false);
    }

    private void MoveEmitterUp_Click(object sender, RoutedEventArgs e)
    {
        if (document is null || selectedEmitter is null) return;
        int idx = document.Emitters.IndexOf(selectedEmitter);
        if (idx <= 0) return;
        VfxProjectDocument before = document.Clone();
        document.Emitters.Move(idx, idx - 1);
        RecordUndo("Reorder emitter", null, before);
        TimelineControl.SetEmitters(document.Emitters, selectedEmitter);
    }

    private void MoveEmitterDown_Click(object sender, RoutedEventArgs e)
    {
        if (document is null || selectedEmitter is null) return;
        int idx = document.Emitters.IndexOf(selectedEmitter);
        if (idx < 0 || idx >= document.Emitters.Count - 1) return;
        VfxProjectDocument before = document.Clone();
        document.Emitters.Move(idx, idx + 1);
        RecordUndo("Reorder emitter", null, before);
        TimelineControl.SetEmitters(document.Emitters, selectedEmitter);
    }

    private void CopyEmitter_Click(object sender, RoutedEventArgs e)
    {
        if (document is null || selectedEmitter is null) return;
        var tex = document.FindTexture(selectedEmitter.Material.DiffuseTextureId)?.Clone(newId: true);
        var bundle = new VfxEmitterPresetBundle(selectedEmitter.Name, selectedEmitter.Clone(newId: true), tex);
        Clipboard.SetText(EmitterClipboardPrefix + JsonSerializer.Serialize(bundle, VfxProjectDocument.JsonOptions));
        StatusText.Text = $"Copied emitter '{selectedEmitter.Name}' to clipboard.";
    }

    private void PasteEmitter_Click(object sender, RoutedEventArgs e)
    {
        if (document is null) return;
        string text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
        if (string.IsNullOrWhiteSpace(text) || !text.StartsWith(EmitterClipboardPrefix, StringComparison.Ordinal))
        {
            MessageBox.Show(this, "Clipboard does not contain a copied VFX Creator emitter.", "Paste Emitter");
            return;
        }
        try
        {
            string json = text[EmitterClipboardPrefix.Length..];
            var bundle = JsonSerializer.Deserialize<VfxEmitterPresetBundle>(json, VfxProjectDocument.JsonOptions);
            if (bundle?.Emitter is null) return;
            VfxProjectDocument before = document.Clone();
            AddEmitterBundle(bundle);
            RecordUndo($"Paste emitter {bundle.Emitter.Name}", null, before);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not paste emitter: {ex.Message}", "Paste Emitter");
        }
    }

    private void SaveEmitterPreset_Click(object sender, RoutedEventArgs e)
    {
        if (document is null || selectedEmitter is null) return;
        string name = PromptDialog.Prompt(this, "Enter a name for this reusable emitter preset:", "Save Emitter Preset", selectedEmitter.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        var tex = document.FindTexture(selectedEmitter.Material.DiffuseTextureId);
        VfxUserPresetStore.SaveEmitterPreset(selectedEmitter, tex, name.Trim());
        StatusText.Text = $"Saved emitter preset '{name.Trim()}'.";
    }

    private void LoadEmitterPreset_Click(object sender, RoutedEventArgs e)
    {
        if (document is null) return;
        List<VfxEmitterPresetBundle> presets = VfxUserPresetStore.LoadEmitterPresets();
        if (presets.Count == 0)
        {
            MessageBox.Show(this, "No custom emitter presets have been saved yet. Select an emitter and click 'Save Preset' first.", "Load Emitter Preset");
            return;
        }
        string[] names = presets.Select(p => p.Name).ToArray();
        string chosen = InputComboBoxDialog.GetValue(this, "Select an emitter preset to add:", "Load Emitter Preset", names, names[0]);
        if (string.IsNullOrEmpty(chosen)) return;
        VfxEmitterPresetBundle bundle = presets.FirstOrDefault(p => p.Name == chosen);
        if (bundle is null) return;
        VfxProjectDocument before = document.Clone();
        AddEmitterBundle(bundle);
        RecordUndo($"Add emitter preset {bundle.Name}", null, before);
    }

    private void AddEmitterBundle(VfxEmitterPresetBundle bundle)
    {
        VfxEmitterDocument em = bundle.Emitter.Clone(newId: true);
        if (bundle.Texture is not null)
        {
            ProceduralTextureDocument tex = bundle.Texture.Clone(newId: true);
            document.Textures.Add(tex);
            em.Material.DiffuseTextureId = tex.Id;
        }
        document.Emitters.Add(em);
        EmittersListBox.SelectedItem = em;
        TextureStudio.BindTextures(document.Textures, targetPackage, em.Material.DiffuseTextureId);
        PushPreviewUpdate(resetSim: false);
    }

    // =========================================================================
    // PRESETS & HIGH-LEVEL MACRO CONTROLS
    // =========================================================================

    private void PresetSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyPresetFilter();
    private void PresetCategory_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyPresetFilter();

    private void PresetsListBox_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PresetsListBox.SelectedItem is not VfxPresetDescriptor preset) return;
        VfxProjectDocument before = document?.Clone();
        MEGame game = targetPackage?.Game ?? document?.TargetGame ?? MEGame.LE3;
        VfxProjectDocument created = preset.CreateDocument(game);
        if (document is not null && !string.IsNullOrWhiteSpace(document.DestinationGroup))
        {
            created.DestinationGroup = document.DestinationGroup;
        }
        LoadDocument(created, resetUndo: false, resetSim: true);
        RecordUndo($"Apply preset {preset.Name}", null, before);
        StatusText.Text = $"Loaded preset '{preset.Name}' ({created.Emitters.Count} emitter{(created.Emitters.Count == 1 ? "" : "s")}).";
    }

    private void SaveCustomPreset_Click(object sender, RoutedEventArgs e)
    {
        if (document is null) return;
        string name = PromptDialog.Prompt(this, "Enter a name for this custom VFX preset:", "Save Custom Preset", document.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        VfxUserPresetStore.SaveCustomEffectPreset(document, name.Trim());
        LoadPresetCatalog();
        StatusText.Text = $"Saved custom preset '{name.Trim()}'.";
    }

    private void MacroSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyMacroControls();
    private void MacroTint_Changed(object sender, RoutedPropertyChangedEventArgs<Color?> e) => ApplyMacroControls();
    private void MacroWind_Changed(object sender, RoutedPropertyChangedEventArgs<object> e) => ApplyMacroControls();

    private void ApplyMacroControls()
    {
        if (suppressUi || document is null) return;
        VfxProjectDocument before = document.Clone();
        var next = new VfxMacroControls
        {
            Intensity = (float)MacroIntensitySlider.Value,
            Size = (float)MacroSizeSlider.Value,
            Density = (float)MacroDensitySlider.Value,
            Speed = (float)MacroSpeedSlider.Value,
            DurationScale = (float)MacroDurationSlider.Value,
            WindX = MacroWindXBox.Value ?? 0f,
            WindY = MacroWindYBox.Value ?? 0f,
            WindZ = 0f
        };
        if (MacroTintPicker.SelectedColor is { } tint)
        {
            next.TintColor = tint;
        }

        document.ApplyMacroDelta(lastAppliedMacros, next);
        lastAppliedMacros = next.Clone();
        document.MacroControls = next;
        RecordUndo("Adjust preset controls", "macro", before);
        SyncEmitterControls();
        PushPreviewUpdate(resetSim: false);
    }

    // =========================================================================
    // 3D PREVIEW CONTROLS & REFERENCE MESH / SOCKETS
    // =========================================================================

    private void PreviewOption_Changed(object sender, RoutedEventArgs e)
    {
        renderContext.SetOrthographic(OrthoToggle.IsChecked == true);
        renderContext.ShowGrid = GridCheck.IsChecked == true;
        renderContext.ShowGroundPlane = GroundCheck.IsChecked == true;
        renderContext.ShowBounds = BoundsCheck.IsChecked == true;
        renderContext.ShowOrigin = OriginCheck.IsChecked == true;
        renderContext.ShowSpawnShape = ShapeCheck.IsChecked == true;
        renderContext.ShowWindVector = WindCheck.IsChecked == true;
        renderContext.ShowCollisionPlane = CollisionPlaneCheck.IsChecked == true;
        renderContext.EnableLighting = LightingCheck.IsChecked == true;
        if (ShadingModeCombo.SelectedItem is VfxPreviewShadingMode mode)
        {
            renderContext.SetShadingMode(mode);
        }
        Viewport3D.MarkRenderDirty();
    }

    private void ShadingMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ShadingModeCombo.SelectedItem is VfxPreviewShadingMode mode)
        {
            renderContext.SetShadingMode(mode);
            Viewport3D.MarkRenderDirty();
        }
    }

    private void BgColor_Changed(object sender, RoutedPropertyChangedEventArgs<Color?> e)
    {
        if (suppressUi || Viewport3D is null) return;
        if (BgColorPicker?.SelectedColor is { } col)
        {
            renderContext.SetCustomBackgroundColor(col);
            Viewport3D.MarkRenderDirty();
        }
    }

    private void ResetCamera_Click(object sender, RoutedEventArgs e)
    {
        OrthoToggle.IsChecked = false;
        renderContext.ResetCamera();
        Viewport3D.MarkRenderDirty();
    }

    private void LoadReferenceMesh_Click(object sender, RoutedEventArgs e)
    {
        IMEPackage meshPkg = targetPackage;
        bool releaseTemp = false;
        if (meshPkg is null || !meshPkg.Exports.Any(ex => !ex.IsDefaultObject && ex.ClassName is "StaticMesh" or "SkeletalMesh"))
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Package With Reference StaticMesh or SkeletalMesh",
                Filter = "Mass Effect Packages (*.pcc;*.upk;*.sfm;*.u)|*.pcc;*.upk;*.sfm;*.u"
            };
            if (dlg.ShowDialog() != true) return;
            meshPkg = MEPackageHandler.OpenMEPackage(dlg.FileName);
            releaseTemp = true;
        }

        try
        {
            List<ExportEntry> meshes = meshPkg.Exports.Where(ex => !ex.IsDefaultObject && ex.ClassName is "StaticMesh" or "SkeletalMesh").ToList();
            if (meshes.Count == 0)
            {
                MessageBox.Show(this, "No StaticMesh or SkeletalMesh exports were found in that package.", "Reference Mesh");
                return;
            }
            string[] labels = meshes.Select(m => $"[{m.ClassName}] {m.InstancedFullPath}").ToArray();
            string chosen = InputComboBoxDialog.GetValue(this, "Choose a reference mesh for the 3D preview:", "Reference Mesh", labels, labels[0]);
            if (string.IsNullOrEmpty(chosen)) return;
            int idx = Array.IndexOf(labels, chosen);
            if (idx >= 0)
            {
                renderContext.LoadReferenceMesh(meshes[idx]);
                SocketCombo.ItemsSource = renderContext.AvailableSockets.Select(s => s.Name).ToList();
                if (SocketCombo.Items.Count > 0) SocketCombo.SelectedIndex = 0;
                Viewport3D.MarkRenderDirty();
                StatusText.Text = $"Loaded preview reference mesh: {meshes[idx].ObjectName.Instanced}";
            }
        }
        finally
        {
            if (releaseTemp) meshPkg.Release();
        }
    }

    private void ClearReferenceMesh_Click(object sender, RoutedEventArgs e)
    {
        renderContext.ClearReferenceMesh();
        SocketCombo.ItemsSource = null;
        Viewport3D.MarkRenderDirty();
    }

    private void SocketCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SocketCombo.SelectedItem is string socketName)
        {
            renderContext.SetAttachmentSocket(socketName);
            Viewport3D.MarkRenderDirty();
        }
    }

    // =========================================================================
    // PROPERTY INSPECTOR HANDLERS
    // =========================================================================

    private void OpenCurveTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string track })
        {
            CurveEditor.SelectTrack(track);
            BottomTabControl.SelectedItem = CurveEditorTab;
        }
    }

    private void SystemProp_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (suppressUi || document is null) return;
        document.Name = SystemNameBox.Text;
        document.DestinationGroup = DestGroupBox.Text;
    }

    private void TargetGame_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi || document is null || TargetGameCombo.SelectedItem is not MEGame g) return;
        document.TargetGame = g;
        PushPreviewUpdate(resetSim: false);
    }

    private void SystemNumeric_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUi || document is null) return;
        VfxProjectDocument before = document.Clone();
        document.WarmupTime = WarmupBox.Value ?? 0f;
        document.SystemDelay = SysDelayBox.Value ?? 0f;
        document.LodDistance = LodDistBox.Value ?? 2500f;
        document.MaxDrawDistance = MaxDrawDistBox.Value ?? 0f;
        float hx = BoundsHalfXBox.Value ?? 200f;
        float hy = BoundsHalfYBox.Value ?? 200f;
        float hz = BoundsHalfZBox.Value ?? 200f;
        document.BoundsMinX = -hx; document.BoundsMaxX = hx;
        document.BoundsMinY = -hy; document.BoundsMaxY = hy;
        document.BoundsMinZ = -hz * 0.25f; document.BoundsMaxZ = hz * 1.75f;
        RecordUndo("Edit system properties", "sys_num", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void SystemCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressUi || document is null) return;
        document.UseFixedBounds = UseFixedBoundsCheck.IsChecked == true;
        PushPreviewUpdate(resetSim: false);
    }

    private void EmitterName_Changed(object sender, TextChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        selectedEmitter.Name = EmitterNameBox.Text;
        TimelineControl.Redraw();
    }

    private void EmitterText_Changed(object sender, TextChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        selectedEmitter.MeshSurfaceAssetPath = MeshSurfacePathBox.Text?.Trim();
        selectedEmitter.MeshAssetPath = MeshParticlePathBox.Text?.Trim();
        MeshShapeCombo.IsEnabled = string.IsNullOrWhiteSpace(selectedEmitter.MeshAssetPath);
        PushPreviewUpdate(resetSim: false);
    }

    private void EmitterCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        if (SpawnShapeCombo.SelectedItem is VfxSpawnShapeType shape) selectedEmitter.SpawnShape = shape;
        if (RenderModeCombo.SelectedItem is VfxCreatorRenderMode rm) SetRenderMode(selectedEmitter, rm);
        if (ScreenAlignCombo.SelectedItem is VfxScreenAlignment sa) selectedEmitter.ScreenAlignment = sa;
        if (AxisLockCombo.SelectedItem is VfxAxisLock al) selectedEmitter.AxisLock = al;
        if (SortModeCombo.SelectedItem is VfxSortMode sm) selectedEmitter.SortMode = sm;
        RecordUndo("Change emitter option", "em_combo", before);
        SyncEmitterControls();
        PushPreviewUpdate(resetSim: false);
    }

    private static void SetRenderMode(VfxEmitterDocument emitter, VfxCreatorRenderMode mode)
    {
        if (emitter.RenderMode == mode) return;
        emitter.RenderMode = mode;
        // Meshes that all face the same way and never turn look wrong, so new mesh emitters tumble
        if (mode == VfxCreatorRenderMode.Mesh && emitter.MeshRotation.Mode == VfxDistributionMode.Constant && emitter.MeshRotation.Constant == Vector3.Zero
            && emitter.MeshRotationRate.Mode == VfxDistributionMode.Constant && emitter.MeshRotationRate.Constant == Vector3.Zero)
        {
            emitter.MeshRotation = new VfxVectorProperty(Vector3.Zero, Vector3.One);
            emitter.MeshRotationRate = new VfxVectorProperty(new Vector3(-0.3f), new Vector3(0.3f));
        }
    }

    private void MeshShapeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MeshShapeCombo.SelectedItem is VfxMeshShape shape) EditMesh("Change mesh shape", null, em => em.MeshShape.Shape = shape);
    }

    private void MeshNumeric_Changed(object sender, RoutedPropertyChangedEventArgs<object> e) => EditMesh("Edit mesh shape", "mesh_num", em =>
    {
        em.MeshShape.Seed = MeshSeedBox.Value ?? 1;
        em.MeshShape.StretchX = MeshStretchXBox.Value ?? 1f;
        em.MeshShape.StretchY = MeshStretchYBox.Value ?? 1f;
        em.MeshShape.StretchZ = MeshStretchZBox.Value ?? 1f;
        // A loaded effect can turn differently around each axis, so only replace that if it's this box that changed
        if (ReferenceEquals(sender, MeshTumbleBox))
        {
            float turns = MeshTumbleBox.Value ?? 0f;
            em.MeshRotationRate = turns > 0f ? new VfxVectorProperty(new Vector3(-turns), new Vector3(turns)) : new VfxVectorProperty(Vector3.Zero);
        }
    });

    private void MeshSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => EditMesh("Reshape mesh", "mesh_slider", em =>
    {
        em.MeshShape.Bend = (float)MeshBendSlider.Value;
        em.MeshShape.Twist = (float)MeshTwistSlider.Value;
        em.MeshShape.Irregularity = (float)MeshIrregularSlider.Value;
    });

    private void MeshCheck_Changed(object sender, RoutedEventArgs e) => EditMesh("Change mesh start angle", null, em =>
        em.MeshRotation = MeshRandomAngleCheck.IsChecked == true ? new VfxVectorProperty(Vector3.Zero, Vector3.One) : new VfxVectorProperty(Vector3.Zero));

    private void EditMesh(string label, string key, Action<VfxEmitterDocument> edit)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        edit(selectedEmitter);
        RecordUndo(label, key, before);
        PushPreviewUpdate(resetSim: false);
    }

    private void EmitterCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.SpawnRate.Mode = SpawnRateRandCheck.IsChecked == true ? VfxDistributionMode.UniformRange : VfxDistributionMode.Constant;
        selectedEmitter.InfiniteLooping = InfiniteLoopCheck.IsChecked == true;
        selectedEmitter.SurfaceOnly = SurfaceOnlyCheck.IsChecked == true;
        selectedEmitter.ShapeVelocity = ShapeVelocityCheck.IsChecked == true;
        selectedEmitter.UseLocalSpace = LocalSpaceCheck.IsChecked == true;
        selectedEmitter.DisableDepthTest = DisableDepthCheck.IsChecked == true;
        selectedEmitter.CollisionEnabled = CollisionEnabledCheck.IsChecked == true;
        selectedEmitter.KillOnCollision = KillOnColCheck.IsChecked == true;
        selectedEmitter.StopOnCollision = StopOnColCheck.IsChecked == true;
        selectedEmitter.UseRandomSeed = UseSeedCheck.IsChecked == true;
        selectedEmitter.KillOnDeactivate = KillOnDeactCheck.IsChecked == true;
        selectedEmitter.KillOnCompleted = KillOnCompCheck.IsChecked == true;
        RecordUndo("Toggle emitter flag", "em_chk", before);
        SyncEmitterControls();
        PushPreviewUpdate(resetSim: false);
    }

    private void EmitterNumeric_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        VfxEmitterDocument em = selectedEmitter;

        float rate = SpawnRateBox.Value ?? 20f;
        em.SpawnRate.Constant = rate;
        em.SpawnRate.Min = rate;
        em.SpawnRate.Max = Math.Max(rate, SpawnRateMaxBox.Value ?? rate);

        em.Delay = DelayBox.Value ?? 0f;
        em.Duration = DurationBox.Value ?? 2f;
        em.Loops = LoopsBox.Value ?? 0;
        em.MaxParticles = MaxParticlesBox.Value ?? 500;
        em.MaxDrawCount = em.MaxParticles;

        em.ShapeOffsetX = ShapeOffXBox.Value ?? 0f;
        em.ShapeOffsetY = ShapeOffYBox.Value ?? 0f;
        em.ShapeOffsetZ = ShapeOffZBox.Value ?? 0f;
        em.ShapeDimensionX = ShapeDimXBox.Value ?? 40f;
        em.ShapeDimensionY = ShapeDimYBox.Value ?? 40f;
        em.ShapeDimensionZ = ShapeDimZBox.Value ?? 40f;
        em.ShapeRadius = ShapeRadiusBox.Value ?? 25f;
        em.ShapeInnerRadius = ShapeInnerRadiusBox.Value ?? 0f;
        em.ShapeHeight = ShapeHeightBox.Value ?? 40f;
        em.ConeAngleDegrees = ConeAngleBox.Value ?? 30f;

        float lMin = LifeMinBox.Value ?? 1f;
        float lMax = Math.Max(lMin, LifeMaxBox.Value ?? lMin);
        em.Lifetime = new VfxFloatProperty(lMin, lMax);

        em.InitialVelocity.Min = new Vector3(VelMinXBox.Value ?? 0f, VelMinYBox.Value ?? 0f, VelMinZBox.Value ?? 0f);
        em.InitialVelocity.Max = new Vector3(VelMaxXBox.Value ?? 0f, VelMaxYBox.Value ?? 0f, VelMaxZBox.Value ?? 0f);
        em.InitialVelocity.Constant = (em.InitialVelocity.Min + em.InitialVelocity.Max) * 0.5f;
        em.InitialVelocity.Mode = Vector3.DistanceSquared(em.InitialVelocity.Min, em.InitialVelocity.Max) > 0.001f
            ? VfxDistributionMode.UniformRange : VfxDistributionMode.Constant;

        em.Gravity = GravityBox.Value ?? 0f;
        em.Drag = DragBox.Value ?? 0f;
        em.WindX = WindXBox.Value ?? 0f;
        em.WindY = WindYBox.Value ?? 0f;
        em.WindZ = WindZBox.Value ?? 0f;
        em.TurbulenceStrength = TurbStrengthBox.Value ?? 0f;
        em.TurbulenceFrequency = TurbFreqBox.Value ?? 1.5f;
        em.OrbitRadius = OrbitRadBox.Value ?? 0f;
        em.OrbitSpeed = OrbitSpdBox.Value ?? 0f;
        em.RadialSpeed = RadialSpdBox.Value ?? 0f;
        em.VelocityRandomization = VelRandBox.Value ?? 0f;

        float sMin = SizeMinBox.Value ?? 16f;
        float sMax = Math.Max(sMin, SizeMaxBox.Value ?? sMin);
        em.InitialSize = new VfxVectorProperty(new Vector3(sMin), new Vector3(sMax));
        em.EmissiveIntensity = EmissiveBox.Value ?? 1f;
        em.RotationSpeed = new VfxFloatProperty(RotSpeedMinBox.Value ?? 0f, RotSpeedMaxBox.Value ?? 0f);

        em.SubImagesHorizontal = SubUvHBox.Value ?? 1;
        em.SubImagesVertical = SubUvVBox.Value ?? 1;
        em.SubUVFrameRate = SubUvFpsBox.Value ?? 0f;
        em.BeamTargetX = BeamXBox.Value ?? 160f;
        em.BeamTargetY = BeamYBox.Value ?? 0f;
        em.BeamTargetZ = BeamZBox.Value ?? 0f;

        em.Bounce = BounceBox.Value ?? 0.45f;
        em.Friction = FrictionBox.Value ?? 0.2f;
        em.DampingX = DampXBox.Value ?? 0.75f;
        em.DampingY = DampYBox.Value ?? 0.75f;
        em.DampingZ = DampZBox.Value ?? 0.45f;
        em.MaxCollisions = MaxColBox.Value ?? 3;
        em.LodLevel = LodLevelBox.Value ?? 0;
        em.RandomSeed = EmitterSeedBox.Value ?? 1337;

        RecordUndo("Edit emitter properties", "em_num", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void EmitterSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.ColorVariation = (float)ColorVarSlider.Value;
        selectedEmitter.Opacity = (float)OpacitySlider.Value;
        selectedEmitter.SizeRandomization = (float)SizeRandSlider.Value;
        RecordUndo("Adjust emitter appearance", "em_slider", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void InitColor_Changed(object sender, RoutedPropertyChangedEventArgs<Color?> e)
    {
        if (suppressUi || selectedEmitter is null || InitColorPicker.SelectedColor is not { } col) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.InitialColor.MediaColor = col;
        RecordUndo("Change initial color", "em_color", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void AddBurst_Click(object sender, RoutedEventArgs e)
    {
        if (selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.Bursts.Add(new VfxBurstEvent(0f, 20));
        RecordUndo("Add burst event", null, before);
        PushPreviewUpdate(resetSim: false);
    }

    private void RemoveBurst_Click(object sender, RoutedEventArgs e)
    {
        if (selectedEmitter is null || BurstsListBox.SelectedItem is not VfxBurstEvent burst) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.Bursts.Remove(burst);
        RecordUndo("Remove burst event", null, before);
        PushPreviewUpdate(resetSim: false);
    }

    private void BurstItem_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUi) return;
        PushPreviewUpdate(resetSim: false);
    }

    // =========================================================================
    // MATERIAL & TEXTURE INTEGRATION
    // =========================================================================

    private void MaterialCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        if (MatSourceCombo.SelectedItem is VfxMaterialSourceKind src) selectedEmitter.Material.SourceKind = src;
        if (MatBlendCombo.SelectedItem is VfxBlendMode bm) selectedEmitter.Material.BlendMode = bm;
        RecordUndo("Edit material settings", "mat_combo", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void MatPresetCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        if (MatPresetCombo.SelectedItem is VfxMaterialPresetKind preset)
        {
            VfxProjectDocument before = document.Clone();
            selectedEmitter.Material.ApplyPresetDefaults(preset);
            RecordUndo($"Apply material preset {preset}", null, before);
            SyncEmitterControls();
            PushPreviewUpdate(resetSim: false);
        }
    }

    private void MaterialText_Changed(object sender, TextChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        selectedEmitter.Material.MaterialName = MatNameBox.Text;
        if (selectedEmitter.Material.SourceKind == VfxMaterialSourceKind.MaterialInstance)
            selectedEmitter.Material.ParentMaterialPath = MatPathBox.Text?.Trim();
        else
            selectedEmitter.Material.ExistingMaterialPath = MatPathBox.Text?.Trim();
    }

    private void MaterialNumeric_Changed(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.Material.EmissiveIntensity = MatEmissiveBox.Value ?? 1f;
        selectedEmitter.Material.DistortionStrength = MatDistortBox.Value ?? 0f;
        RecordUndo("Edit material parameters", "mat_num", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void MaterialCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        VfxProjectDocument before = document.Clone();
        selectedEmitter.Material.IsUnlit = MatUnlitCheck.IsChecked == true;
        selectedEmitter.Material.TwoSided = MatTwoSidedCheck.IsChecked == true;
        selectedEmitter.Material.SoftParticles = MatSoftParticlesCheck.IsChecked == true;
        RecordUndo("Edit material flags", "mat_chk", before);
        PushPreviewUpdate(resetSim: false);
    }

    private void DiffuseTextureCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        if (DiffuseTextureCombo.SelectedItem is ProceduralTextureDocument tex)
        {
            VfxProjectDocument before = document.Clone();
            selectedEmitter.Material.DiffuseTextureId = tex.Id;
            RecordUndo("Change diffuse texture", null, before);
            PushPreviewUpdate(resetSim: false);
        }
    }

    private void NormalTextureCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (suppressUi || selectedEmitter is null) return;
        if (NormalTextureCombo.SelectedItem is ProceduralTextureDocument tex)
        {
            selectedEmitter.Material.NormalTextureId = tex.Id;
        }
    }

    private void EditDiffuseTexture_Click(object sender, RoutedEventArgs e)
    {
        if (selectedEmitter?.Material.DiffuseTextureId is { } id)
        {
            TextureStudio.SelectTexture(id);
        }
        CenterTabControl.SelectedItem = TextureStudioTab;
    }

    private void PickExistingMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (targetPackage is null || selectedEmitter is null)
        {
            MessageBox.Show(this, "Attach or open a package first to pick an existing material.", "Pick Material");
            return;
        }
        List<IEntry> mats = targetPackage.Exports.Where(ex => !ex.IsDefaultObject && ex.IsA("MaterialInterface"))
            .Cast<IEntry>()
            .Concat(targetPackage.Imports.Where(imp => imp.IsA("MaterialInterface")))
            .OrderBy(m => m.InstancedFullPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (mats.Count == 0)
        {
            MessageBox.Show(this, "No Material or MaterialInstance entries exist in the active package.", "Pick Material");
            return;
        }
        string[] paths = mats.Select(m => m.InstancedFullPath).ToArray();
        string chosen = InputComboBoxDialog.GetValue(this, "Select a Material from the active package:", "Select Material", paths, paths[0]);
        if (string.IsNullOrEmpty(chosen)) return;

        VfxProjectDocument before = document.Clone();
        if (selectedEmitter.Material.SourceKind == VfxMaterialSourceKind.MaterialInstance)
        {
            selectedEmitter.Material.ParentMaterialPath = chosen;
        }
        else
        {
            selectedEmitter.Material.SourceKind = VfxMaterialSourceKind.ExistingPackageMaterial;
            selectedEmitter.Material.ExistingMaterialPath = chosen;
            VfxMaterialReader.Apply(targetPackage, document, selectedEmitter);
        }
        RecordUndo("Assign package material", null, before);
        SyncEmitterControls();
        PushPreviewUpdate(resetSim: false);
    }

    private async void OpenInMaterialEditor_Click(object sender, RoutedEventArgs e)
    {
        if (targetPackage is null || selectedEmitter is null)
        {
            MessageBox.Show(this, "Attach or save to an LE package first to open the material in the Material Editor.", "Material Editor");
            return;
        }

        ExportEntry matExport = null;
        if (!string.IsNullOrWhiteSpace(selectedEmitter.Material.ExistingMaterialPath))
        {
            matExport = targetPackage.FindExport(selectedEmitter.Material.ExistingMaterialPath);
        }

        if (matExport is null)
        {
            // Generate and compile the material export in the document's destination group so it is immediately usable in-game and in Material Editor
            if (emitterSession is not null) VfxEmitterSession.SeparateGeneratedAssets(document);
            IEntry texGroup = VfxPackageGenerator.ResolveOrCreatePackageGroup(targetPackage, VfxPackageGenerator.CombinePath(document.DestinationGroup, document.TexturesSubgroup));
            IEntry matGroup = VfxPackageGenerator.ResolveOrCreatePackageGroup(targetPackage, VfxPackageGenerator.CombinePath(document.DestinationGroup, document.MaterialsSubgroup));
            IEntry diffTex = null;
            if (document.FindTexture(selectedEmitter.Material.DiffuseTextureId) is { } td)
            {
                diffTex = td.SourceMode == TextureSourceMode.ExistingPackageTexture && td.Variation.IsNone ? targetPackage.FindEntry(td.ExistingPackageTexturePath) : null;
                diffTex ??= VfxPackageGenerator.SaveTexture(targetPackage, td, texGroup);
            }
            StatusText.Text = "Generating & compiling material for Material Editor…";
            VfxMaterialBuildOutcome outcome = await VfxMaterialGenerator.CreateOrResolveMaterialAsync(
                targetPackage, selectedEmitter, matGroup, diffTex, null, null, compileShaders: true);
            matExport = outcome.MaterialEntry as ExportEntry;
            if (matExport is not null)
            {
                selectedEmitter.Material.SourceKind = VfxMaterialSourceKind.ExistingPackageMaterial;
                selectedEmitter.Material.ExistingMaterialPath = matExport.InstancedFullPath;
                selectedEmitter.Material.MaterialTextureId = selectedEmitter.Material.DiffuseTextureId;
                SyncEmitterControls();
            }
            StatusText.Text = outcome.ShadersCompiled
                ? $"Compiled {matExport?.ObjectName.Instanced} and opened in Material Editor."
                : outcome.DiagnosticNote ?? "Opened material in Material Editor.";
        }

        if (matExport is not null && MaterialGraphDocument.Supports(matExport))
        {
            MaterialEditorWindow.Open(matExport);
        }
        else
        {
            MessageBox.Show(this, "The Material Graph Editor supports LE1/LE2/LE3/LMP Material and MaterialInstance exports.", "Material Editor");
        }
    }

    private void CreateMaterialInstance_Click(object sender, RoutedEventArgs e)
    {
        if (targetPackage is null || selectedEmitter is null)
        {
            MessageBox.Show(this, "Attach or open a package first to create a MaterialInstanceConstant.", "Create Material Instance");
            return;
        }
        selectedEmitter.Material.SourceKind = VfxMaterialSourceKind.MaterialInstance;
        if (string.IsNullOrWhiteSpace(selectedEmitter.Material.MaterialName) || selectedEmitter.Material.MaterialName.StartsWith("M_"))
        {
            selectedEmitter.Material.MaterialName = $"MI_{document.Name}_{selectedEmitter.Name}";
        }
        SyncEmitterControls();
        PickExistingMaterial_Click(sender, e);
    }

    private void SaveSingleTextureToPackage(ProceduralTextureDocument texDoc)
    {
        if (targetPackage is null)
        {
            MessageBox.Show(this, "Open or attach a package first to save a Texture2D export.", "Save Texture2D");
            return;
        }
        try
        {
            IEntry group = string.IsNullOrWhiteSpace(document?.DestinationGroup)
                ? null
                : targetPackage.CreatePackageExport(NameReference.FromInstancedString(document.DestinationGroup.Split('.')[0]), null, forcedExport: false, reuseExisting: true);
            ExportEntry created = VfxPackageGenerator.SaveTexture(targetPackage, texDoc, group);
            StatusText.Text = $"Saved Texture2D export: {created.InstancedFullPath}";
            MessageBox.Show(this, $"Saved Texture2D export:\n{created.InstancedFullPath}", "Texture2D Saved");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to save Texture2D:\n{ex.Message}", "Save Texture2D Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PickExistingTextureFromPackage(ProceduralTextureDocument texDoc)
    {
        if (targetPackage is null)
        {
            MessageBox.Show(this, "Attach or open a package first to pick an existing Texture2D.", "Pick Texture");
            return;
        }
        List<ExportEntry> texList = targetPackage.Exports.Where(ex => !ex.IsDefaultObject && ex.IsA("Texture2D")).ToList();
        if (texList.Count == 0)
        {
            MessageBox.Show(this, "No Texture2D exports exist in the active package.", "Pick Texture");
            return;
        }
        string[] paths = texList.Select(t => t.InstancedFullPath).ToArray();
        string chosen = InputComboBoxDialog.GetValue(this, "Select an existing Texture2D:", "Package Texture", paths, paths[0]);
        if (!string.IsNullOrEmpty(chosen))
        {
            texDoc.ExistingPackageTexturePath = chosen;
            texDoc.Name = chosen.Split('.')[^1];
        }
    }
}
