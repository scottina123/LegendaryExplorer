using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.PackageEditor;
using System;
using System.Collections.Generic;
using System.Linq;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class MeshRenderer
{
    public bool IsDrellMorph => DrellMorph.IsHead(MorphBaseHeadExport);
    public IReadOnlyList<string> DrellTones => DrellMorph.Tones;
    private bool _lockDrellSkinTones = true;
    public bool LockDrellSkinTones
    {
        get => _lockDrellSkinTones;
        set => SetProperty(ref _lockDrellSkinTones, value);
    }

    public Color? DrellTint
    {
        get => SelectedDrellTone is { } tone ? DrellSkinTint.Presets[tone] : DrellSkinTint.Parse(SkinPath);
        set
        {
            if (SuppressMorphEditorChanges || !IsDrellMorph || value is not { } color) return;
            color = Color.FromRgb(color.R, color.G, color.B);
            if (DrellTint == color) return;
            SetDrellSkin(color);
        }
    }

    public string SelectedDrellTone
    {
        get
        {
            if (!IsDrellMorph || CurrentLoadedExport == null) return null;
            if (SkinOverride == null) return DrellMorph.Tones[0];
            string path = SkinPath;
            return DrellTones.FirstOrDefault(t => DrellMorph.SkinPath(t).Equals(path, StringComparison.OrdinalIgnoreCase));
        }
        set
        {
            if (SuppressMorphEditorChanges || !IsDrellMorph || value == null || value == SelectedDrellTone) return;
            if (DrellSkinTint.Presets.TryGetValue(value, out var color)) SetDrellSkin(color);
        }
    }

    private void RefreshDrellSkin()
    {
        OnPropertyChanged(nameof(IsDrellMorph));
        OnPropertyChanged(nameof(SelectedDrellTone));
        OnPropertyChanged(nameof(DrellTint));
    }

    private bool SetDrellSkin(Color tint)
    {
        var package = CurrentLoadedExport.FileRef;
        string tone = DrellTones.FirstOrDefault(t => DrellSkinTint.Presets[t] == tint);
        string path = tone == null ? DrellSkinTint.PathFor(tint) : DrellMorph.SkinPath(tone);
        var texture = package.FindExport(path, "Texture2D");
        if (texture == null && tone != null)
        {
            MorphEditorStatus = $"The {tone} Drell skin is missing from this package.";
            OnPropertyChanged(nameof(SelectedDrellTone));
            return false;
        }
        SetSkinReference(texture, path);
        if (!SuppressMorphEditorChanges)
        {
            UpdateMorphMaterial($"Set Drell skin tint to {DescribeDrellSkin(tint)}");
            MorphEditorStatus = $"Drell skin tint set to {DescribeDrellSkin(tint)}.";
        }
        return true;
    }

    private string DescribeDrellSkin(Color tint) =>
        SelectedDrellTone?.ToLowerInvariant() ?? $"#{tint.R:X2}{tint.G:X2}{tint.B:X2}";

    // Drell have no BioWare population of morph faces. Generate moderate, independent deviations
    // on the fitted controls, keeping the lids close to the eyes and the lip seam together.
    internal void RandomizeDrell(float strength, Random random)
    {
        if (!IsDrellMorph || strength <= 0) return;
        if (!MorphPreviewReady || MorphTargets.Count == 0)
        {
            MorphEditorStatus = "Wait for the Drell face controls to load before randomizing.";
            return;
        }

        // Allow all hues when unlocked, keeping saturation and brightness in a useful range.
        var tint = LockDrellSkinTones
            ? DrellSkinTint.Presets[DrellTones[random.Next(DrellTones.Count)]]
            : ColorUtilities.ConvertHsvToRgb(random.NextDouble() * 360, .22 + random.NextDouble() * .54, .47 + random.NextDouble() * .41);
        SuppressMorphEditorChanges = true;
        try
        {
            if (!SetDrellSkin(tint)) return;
            RandomizeFittedFeatures(strength, random);
        }
        finally
        {
            SuppressMorphEditorChanges = false;
        }
        RefreshMorphEditorFilters();
        UpdateMorphFeatures();
        string skin = DescribeDrellSkin(tint);
        UpdateMorphMaterial($"Randomize Drell morph ({skin})");
        MorphEditorStatus = $"Randomized {MorphTargets.Count} Drell features at {strength:P0} strength. Skin tone is {skin}.";
    }
}
