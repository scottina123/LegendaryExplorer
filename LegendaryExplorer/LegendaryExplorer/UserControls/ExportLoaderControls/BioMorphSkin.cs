using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Packages;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class MeshRenderer
{
    private bool HasTintableSkin => IsDrellMorph || IsProtheanMorph;
    private MorphTextureOverrideItem SkinOverride => HasTintableSkin && CurrentLoadedExport != null
        ? MorphTextureOverrides.LastOrDefault(t => t.Name.Equals(MorphSkin.DiffuseParameter(CurrentLoadedExport.Game), StringComparison.OrdinalIgnoreCase))
        : null;

    private string SkinPath => SkinOverride is { } item
        ? CurrentLoadedExport.FileRef.GetEntry(item.EntryIndex)?.InstancedFullPath ?? item.ImportedAssetPath
        : null;

    private MorphSkin? PendingSkin => MorphSkin.Parse(SkinOverride?.ImportedAssetPath) is { } skin
        && skin.IsProthean == IsProtheanMorph ? skin : null;

    private void SetSkinReference(ExportEntry texture, string path)
    {
        var item = SkinOverride;
        if (item == null)
        {
            item = new MorphTextureOverrideItem(MorphSkin.DiffuseParameter(CurrentLoadedExport.Game), 0, OnMorphMaterialChanged);
            MorphTextureOverrides.Add(item);
        }
        // A pending skin behaves like an imported RON path until a save materializes it.
        item.SetTextureReference(texture, path);
        OnPropertyChanged(nameof(FilteredMorphTextureOverrides));
    }

    private void RefreshMorphSkin()
    {
        RefreshDrellSkin();
        OnPropertyChanged(nameof(IsProtheanMorph));
        OnPropertyChanged(nameof(SelectedProtheanTone));
        OnPropertyChanged(nameof(ProtheanTint));
        OnPropertyChanged(nameof(ProtheanPattern));
        OnPropertyChanged(nameof(ProtheanMarkings));
        OnPropertyChanged(nameof(HasProtheanMarkings));
    }

    private ExportEntry preparedSkinTint;

    // Only encode the private source on a worker. The actual save, including any cache
    // append and package changes, must run on the UI thread with the original face loaded.
    internal async Task SaveWithSkinTintAsync(Action save)
    {
        var face = CurrentLoadedExport;
        if (PendingSkin is not { } tint || face.FileRef.FindExport(tint.Path, "Texture2D") != null)
        {
            save();
            return;
        }

        using var scratch = MEPackageHandler.CreateMemoryEmptyPackage("SkinTint.pcc", face.Game);
        BusyText = "Preparing the full-resolution skin texture…";
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => MorphSkinTexture.Bake(scratch, tint));
            if (CurrentLoadedExport != face || PendingSkin != tint) return;
            preparedSkinTint = result;
            save();
        }
        finally
        {
            preparedSkinTint = null;
            if (CurrentLoadedExport == face) IsBusy = false;
        }
    }

    private IMEPackage skinPreviewPackage;
    private MorphSkinTexture skinPreviewTint;
    private PreviewTextureCache.TextureEntry skinPreviewTexture;
    private MorphSkin? skinPreviewColor;

    private MorphTexturePreviewResolution PreviewSkinTint(MorphSkin color)
    {
        if (skinPreviewColor != color)
        {
            skinPreviewPackage ??= MEPackageHandler.CreateMemoryEmptyPackage("SkinPreview.pcc", CurrentLoadedExport.Game);
            skinPreviewTint ??= new MorphSkinTexture(skinPreviewPackage, color);
            var texture = skinPreviewTint.Render(color);
            if (skinPreviewTexture == null)
                skinPreviewTexture = new PreviewTextureCache.TextureEntry(MeshContext, texture);
            else
                skinPreviewTexture.Reload(MeshContext);
            skinPreviewColor = color;
        }
        return new MorphTexturePreviewResolution(skinPreviewTexture.Export, skinPreviewTexture, color.Path);
    }

    private void DisposeSkinPreview()
    {
        skinPreviewTexture?.Dispose();
        skinPreviewTexture = null;
        skinPreviewPackage?.Dispose();
        skinPreviewPackage = null;
        skinPreviewColor = null;
        skinPreviewTint = null;
    }

    private void RandomizeFittedFeatures(float strength, Random random)
    {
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
}
