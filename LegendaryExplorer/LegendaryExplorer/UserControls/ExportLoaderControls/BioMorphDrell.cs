using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Packages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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

    private MorphTextureOverrideItem DrellSkinOverride => MorphTextureOverrides.LastOrDefault(t =>
        t.Name.Equals(DrellMorph.DiffuseParameter(CurrentLoadedExport.Game), StringComparison.OrdinalIgnoreCase));

    private string DrellSkinPath => IsDrellMorph && CurrentLoadedExport != null && DrellSkinOverride is { } item
        ? CurrentLoadedExport.FileRef.GetEntry(item.EntryIndex)?.InstancedFullPath ?? item.ImportedAssetPath
        : null;

    public Color? DrellTint
    {
        get => SelectedDrellTone is { } tone ? DrellSkinTint.Presets[tone] : DrellSkinTint.Parse(DrellSkinPath);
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
            if (DrellSkinOverride == null) return DrellMorph.Tones[0];
            string path = DrellSkinPath;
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
        var item = DrellSkinOverride;
        if (item == null)
        {
            item = new MorphTextureOverrideItem(DrellMorph.DiffuseParameter(package.Game), 0, OnMorphMaterialChanged);
            MorphTextureOverrides.Add(item);
        }
        // A pending tint behaves like an imported RON path until a save materializes it.
        item.SetTextureReference(texture, path);
        if (!SuppressMorphEditorChanges)
        {
            OnPropertyChanged(nameof(FilteredMorphTextureOverrides));
            UpdateMorphMaterial($"Set Drell skin tint to {DescribeDrellSkin(tint)}");
            MorphEditorStatus = $"Drell skin tint set to {DescribeDrellSkin(tint)}.";
        }
        return true;
    }

    private string DescribeDrellSkin(Color tint) =>
        SelectedDrellTone?.ToLowerInvariant() ?? $"#{tint.R:X2}{tint.G:X2}{tint.B:X2}";

    private ExportEntry preparedDrellTint;

    // Only encode the private source on a worker. The actual save, including any cache
    // append and package changes, must run on the UI thread with the original face loaded.
    internal async Task SaveWithDrellTintAsync(Action save)
    {
        var face = CurrentLoadedExport;
        if (!IsDrellMorph || DrellSkinTint.Parse(DrellSkinOverride?.ImportedAssetPath) is not { } tint
            || face.FileRef.FindExport(DrellSkinTint.PathFor(tint), "Texture2D") != null)
        {
            save();
            return;
        }

        using var scratch = MEPackageHandler.CreateMemoryEmptyPackage("DrellTint.pcc", face.Game);
        BusyText = "Preparing the full-resolution Drell skin texture…";
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => DrellSkinTint.Bake(scratch, tint));
            if (CurrentLoadedExport != face || DrellTint != tint) return;
            preparedDrellTint = result;
            save();
        }
        finally
        {
            preparedDrellTint = null;
            if (CurrentLoadedExport == face) IsBusy = false;
        }
    }

    private IMEPackage drellPreviewPackage;
    private DrellSkinTint drellPreviewTint;
    private PreviewTextureCache.TextureEntry drellPreviewTexture;
    private Color? drellPreviewColor;

    private MorphTexturePreviewResolution PreviewDrellTint(Color color)
    {
        if (drellPreviewColor != color)
        {
            drellPreviewPackage ??= MEPackageHandler.CreateMemoryEmptyPackage("DrellPreview.pcc", CurrentLoadedExport.Game);
            drellPreviewTint ??= new DrellSkinTint(drellPreviewPackage);
            var texture = drellPreviewTint.Render(color);
            if (drellPreviewTexture == null)
                drellPreviewTexture = new PreviewTextureCache.TextureEntry(MeshContext, texture);
            else
                drellPreviewTexture.Reload(MeshContext);
            drellPreviewColor = color;
        }
        return new MorphTexturePreviewResolution(drellPreviewTexture.Export, drellPreviewTexture, DrellSkinTint.PathFor(color));
    }

    private void DisposeDrellPreview()
    {
        drellPreviewTexture?.Dispose();
        drellPreviewTexture = null;
        drellPreviewPackage?.Dispose();
        drellPreviewPackage = null;
        drellPreviewColor = null;
        drellPreviewTint = null;
    }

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
            var existing = MorphFeatureItems.ToLookup(f => f.Name, StringComparer.OrdinalIgnoreCase);
            foreach (string name in MorphTargets.Keys)
            {
                var items = existing[name];
                var item = items.FirstOrDefault();
                if (item == null)
                {
                    item = new MorphFeatureEditorItem(name, 0, OnMorphFeatureChanged) { HasMorphTarget = true };
                    MorphFeatureItems.Add(item);
                }
                float limit = name.StartsWith("eyes_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("mouth_", StringComparison.OrdinalIgnoreCase)
                    ? 0.55f : 0.92f;
                float target = (random.NextSingle() - random.NextSingle()) * limit;
                float current = items.Sum(i => i.Value);
                float value = ApplyMorphRandomizationStrength(current, target, strength);
                item.Value = strength > 1 ? Math.Clamp(value, -limit, limit) : value;
                foreach (var duplicate in items.Skip(1)) duplicate.Value = 0;
            }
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
