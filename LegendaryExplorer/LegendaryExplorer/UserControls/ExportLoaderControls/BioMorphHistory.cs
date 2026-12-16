using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class MeshRenderer
{
    // The base LODs and their original weights are replaced together on RON import or
    // Baldinator. Share them between edits. The working mesh is derived, never snapshotted.
    private sealed class MorphState(MeshRenderer editor)
    {
        public readonly Vector3[][] Lods = editor.StoredMorphLods;
        public readonly List<MorphFeatureSnapshot> Original = editor.OriginalMorphFeatures;
        public readonly (string Name, float Value)[] Features = editor.MorphFeatureItems.Select(i => (i.Name, i.Value)).ToArray();
        public readonly (string Name, (Vector3 Base, Vector3 Offset) Value)[] Bones =
            editor.MorphSkeletonItems.Select(i => (i.Name, (i.BasePosition, i.ManualOffset))).ToArray();
        public readonly string[] RemovedBones = editor.RemovedMorphBones.ToArray();
        public readonly (string Name, float Value)[] Scalars = editor.MorphScalarOverrides.Select(i => (i.Name, i.Value)).ToArray();
        public readonly (string Name, LinearColor Value)[] Colors = editor.MorphColorOverrides.Select(i => (i.Name, i.Value)).ToArray();
        public readonly (string Name, (int Index, string Path) Value)[] Textures =
            editor.MorphTextureOverrides.Select(i => (i.Name, (i.EntryIndex, i.ImportedAssetPath))).ToArray();
        public readonly (float First, float Second) TattooStrengths = editor.previousTattooStrengths;
        public readonly string[] AccessoryPaths = editor.ImportedMorphAccessoryPaths?.ToArray();
        public readonly bool RemoveHair = editor.RemoveMorphHairMesh;
        public readonly string HairLabel = editor.MorphHairMeshPath;
        public readonly (ExportEntry Export, bool Hair)[] Attachments = editor.morphAttachments.Select(a => (a.Export, a.Hair)).ToArray();

        public string DescribeChange(MorphState before) =>
            Change("feature", before.Features, Features) ?? Change("bone", before.Bones, Bones)
            ?? Change("scalar", before.Scalars, Scalars) ?? Change("color", before.Colors, Colors)
            ?? Change("texture", before.Textures, Textures);

        private static string Change<T>(string kind, (string Name, T Value)[] before, (string Name, T Value)[] after)
        {
            int index = 0;
            while (index < before.Length && index < after.Length && before[index].Equals(after[index])) index++;
            if (before.Length > after.Length) return $"Remove {kind} {before[index].Name}";
            if (before.Length < after.Length) return $"Add {kind} {after[index].Name}";
            if (index == before.Length) return null;
            if (before[index].Name != after[index].Name)
                return $"Rename {kind} {before[index].Name} to {after[index].Name}";
            return after[index].Value is float value
                ? $"Set {kind} {after[index].Name} to {value:G4}"
                : $"Edit {kind} {after[index].Name}";
        }
    }

    // Moving through a range only changes the selected state. Rebuild the viewport once
    // at the destination, including when stepping across multiple randomizations.
    private sealed class MorphEdit(MeshRenderer editor, MorphState before, MorphState after, string label)
        : IMergeableUndoAction
    {
        private MorphState end = after;
        public string Description { get; private set; } = label;
        public bool IsOrphaned => false;
        public IEnumerable<AssetReference> Assets => [];
        public void Undo() => editor.currentMorphState = before;
        public void Redo() => editor.currentMorphState = end;

        public bool TryMerge(IUndoAction next, bool continuous)
        {
            if (!continuous || next is not MorphEdit edit || end == editor.savedMorphState) return false;
            end = edit.end;
            Description = edit.Description;
            return true;
        }
    }

    private UndoHistory morphHistory;
    private MorphState currentMorphState, savedMorphState;
    private ColorPickerEdits morphPickerEdits;
    private object morphMouseEdit, morphTextEdit;
    public IEnumerable<string> MorphUndoDescriptions => morphHistory?.UndoDescriptions;
    public IEnumerable<string> MorphRedoDescriptions => morphHistory?.RedoDescriptions;
    public ICommand MorphUndoCommand { get; private set; }
    public ICommand MorphRedoCommand { get; private set; }

    private void InitializeMorphHistory()
    {
        morphPickerEdits = new ColorPickerEdits(this);
        PreviewMouseDown += (_, _) => morphMouseEdit = new object();
        GotKeyboardFocus += (_, e) => morphTextEdit = e.NewFocus is TextBoxBase ? new object() : null;
        LostKeyboardFocus += (_, _) => morphTextEdit = null;
        PreviewKeyDown += (_, e) => HandleMorphHistoryShortcut(e);
        MorphUndoCommand = Command(false);
        MorphRedoCommand = Command(true);

        ICommand Command(bool redo) => new RelayCommand(n => MoveMorphHistory(redo, n as int? ?? 1),
            _ => CanEditMorph && !IsBusy && (redo ? morphHistory?.CanRedo : morphHistory?.CanUndo) == true);
    }

    internal void HandleMorphHistoryShortcut(KeyEventArgs e)
    {
        // Leave native text undo available in search fields, export names and inline text.
        if (e.Handled || e.OriginalSource is TextBoxBase || !ShowMorphEditorPanel) return;
        var command = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.Z, ModifierKeys.Control) => MorphUndoCommand,
            (Key.Y, ModifierKeys.Control) or (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) => MorphRedoCommand,
            _ => null
        };
        if (command?.CanExecute(null) != true) return;
        e.Handled = true;
        command.Execute(null);
    }

    private void ResetMorphHistory()
    {
        morphHistory = null;
        currentMorphState = savedMorphState = null;
        morphMouseEdit = morphTextEdit = null;
        RefreshMorphHistory();
    }

    private void SetInitialMorphState()
    {
        morphHistory = new UndoHistory
        {
            ContinuousEdit = () => morphPickerEdits.Current ??
                (Mouse.LeftButton == MouseButtonState.Pressed ? morphMouseEdit : morphTextEdit)
        };
        currentMorphState = savedMorphState = new MorphState(this);
        RefreshMorphHistory();
    }

    private void RefreshMorphHistory()
    {
        if (MorphHistoryDropDown?.IsOpen == true) MorphHistoryDropDown.IsOpen = false;
        OnPropertyChanged(nameof(MorphUndoDescriptions));
        OnPropertyChanged(nameof(MorphRedoDescriptions));
        CommandManager.InvalidateRequerySuggested();
    }

    private void MorphHistory_Opened(object sender, RoutedEventArgs e)
    {
        if (morphHistory == null) return;
        var done = morphHistory.DoneSteps;
        var entries = new List<HistoryEntry> { new() { Description = "Starting point", IsCurrent = done.Count == 0 } };
        foreach (var edit in done.Concat(morphHistory.RedoSteps))
        {
            entries.Add(new HistoryEntry
            {
                Position = entries.Count, Description = edit.Description,
                IsCurrent = entries.Count == done.Count, IsUndone = entries.Count > done.Count
            });
        }
        MorphHistorySteps.ItemsSource = entries;
        MorphHistorySteps.SelectedIndex = done.Count;
        MorphHistorySteps.ScrollIntoView(MorphHistorySteps.SelectedItem);
        MorphHistorySteps.Focus();
    }

    private void MorphHistoryStep_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: HistoryEntry entry }) return;
        e.Handled = true;
        GoToMorphHistoryPosition(entry.Position);
    }

    private void MorphHistorySteps_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) MorphHistoryDropDown.IsOpen = false;
        else if (e.Key == Key.Enter && MorphHistorySteps.SelectedItem is HistoryEntry entry)
            GoToMorphHistoryPosition(entry.Position);
        else return;
        e.Handled = true;
    }

    private void GoToMorphHistoryPosition(int position)
    {
        MorphHistoryDropDown.IsOpen = false;
        int delta = position - MorphUndoDescriptions.Count();
        MoveMorphHistory(delta > 0, Math.Abs(delta));
    }

    private void MarkMorphChanged(string description = null)
    {
        if (SuppressMorphEditorChanges || currentMorphState == null) return;
        var next = new MorphState(this);
        description ??= next.DescribeChange(currentMorphState);
        if (description == null) return;
        morphHistory.Push(new MorphEdit(this, currentMorphState, next, description));
        currentMorphState = next;
        HasUnsavedMorphChanges = true;
        RefreshMorphHistory();
    }

    private void MarkMorphSaved()
    {
        savedMorphState = currentMorphState;
        HasUnsavedMorphChanges = false;
    }

    private void MoveMorphHistory(bool redo, int count)
    {
        if (count < 1 || morphHistory == null || IsBusy || !CanEditMorph) return;
        var steps = (redo ? MorphRedoDescriptions : MorphUndoDescriptions).Take(count).ToArray();
        if (steps.Length == 0) return;

        MorphMaterialPreviewTimer?.Stop();
        morphMouseEdit = morphTextEdit = null;
        if (redo) morphHistory.RedoMultiple(steps.Length);
        else morphHistory.UndoMultiple(steps.Length);
        try
        {
            RestoreMorphState(currentMorphState);
            HasUnsavedMorphChanges = currentMorphState != savedMorphState;
            string action = redo ? "Redid" : "Undid";
            MorphEditorStatus = steps.Length == 1 ? $"{action} “{steps[0]}”." : $"{action} {steps.Length} changes.";
        }
        catch (Exception ex)
        {
            if (redo) morphHistory.UndoMultiple(steps.Length);
            else morphHistory.RedoMultiple(steps.Length);
            try
            {
                RestoreMorphState(currentMorphState);
                MorphEditorStatus = $"Could not restore morph edits. {ex.Message}";
            }
            catch (Exception restoreError)
            {
                MorphEditorStatus = $"Could not refresh the restored morph. {restoreError.Message}";
            }
        }
        finally
        {
            RefreshMorphHistory();
        }
    }

    private void RestoreMorphState(MorphState state)
    {
        SuppressMorphEditorChanges = true;
        try
        {
            bool attachmentsChanged = RestoreMorphAttachments(state.Attachments);
            StoredMorphLods = state.Lods;
            OriginalMorphFeatures = state.Original;
            RemovedMorphBones.Clear();
            RemovedMorphBones.UnionWith(state.RemovedBones);
            RemoveMorphHairMesh = state.RemoveHair;
            MorphHairMeshPath = state.HairLabel;
            ImportedMorphAccessoryPaths = state.AccessoryPaths?.ToList();
            previousTattooStrengths = state.TattooStrengths;
            MorphFeatureItems.ReplaceAll(state.Features.Select(f => new MorphFeatureEditorItem(f.Name, f.Value, OnMorphFeatureChanged)
                { HasMorphTarget = MorphTargets.ContainsKey(f.Name) }));
            MorphSkeletonItems.ReplaceAll(state.Bones.Select(b => new MorphBoneEditorItem(b.Name, b.Value.Base, OnMorphBoneChanged)
                { ManualOffset = b.Value.Offset }));
            MorphScalarOverrides.ReplaceAll(state.Scalars.Select(s => new MorphScalarOverrideItem(s.Name, s.Value, OnMorphMaterialChanged)));
            MorphColorOverrides.ReplaceAll(state.Colors.Select(c => new MorphColorOverrideItem(c.Name, c.Value, OnMorphMaterialChanged)));
            MorphTextureOverrides.ReplaceAll(state.Textures.Select(t => RestoreMorphTexture(t.Name, t.Value.Index, t.Value.Path)));

            if (attachmentsChanged && IsMorphDraft) SyncDraftAttachments();
            else if (attachmentsChanged) ClearMorphViewportSelection();
            else if (morphViewportHit != null) BuildMorphViewportMatches(FindSelectedMorphRegion());
            InvalidateMorphRegions();
            RefreshTurianTattoos();
            RefreshMorphSkin();
            RefreshMorphEditorFilters();
            RecalculateMorphFromFeatures();
            if (attachmentsChanged && SelectedMorphFaceFxLine != null) PrepareMorphFaceFxLine();
            ApplyMorphMaterialOverridePreview();
            UpdateMorphEditorRegionAccents();
            if (attachmentsChanged) LoadGameShaders();
        }
        finally
        {
            SuppressMorphEditorChanges = false;
        }
    }

    private MorphTextureOverrideItem RestoreMorphTexture(string name, int index, string path)
    {
        var package = CurrentLoadedExport.FileRef;
        // A tint pending when this step was recorded may have been baked by Override since.
        if (index == 0 && HasTintableSkin && MorphSkin.Parse(path) is { } skin && skin.IsProthean == IsProtheanMorph
            && package.FindExport(skin.Path, "Texture2D") is { } baked)
        {
            index = baked.UIndex;
            path = null;
        }
        return new MorphTextureOverrideItem(name, index, OnMorphMaterialChanged)
        {
            ImportedAssetPath = path,
            ResolvedPath = path ?? package.GetEntry(index)?.InstancedFullPath
        };
    }
}
