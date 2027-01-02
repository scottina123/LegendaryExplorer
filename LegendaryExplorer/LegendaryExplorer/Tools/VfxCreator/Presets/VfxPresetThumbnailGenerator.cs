using System;
using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LegendaryExplorer.Tools.VfxCreator.Textures;

namespace LegendaryExplorer.Tools.VfxCreator.Presets;

/// <summary>
/// Generates and caches crisp 48x48 procedural thumbnails for preset cards so every built-in and custom preset
/// displays an accurate visual preview immediately without external image files.
/// </summary>
public static class VfxPresetThumbnailGenerator
{
    private static readonly ConcurrentDictionary<string, BitmapSource> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static BitmapSource GetOrCreate(VfxPresetDescriptor preset)
    {
        string key = $"{preset.Id}_{preset.AccentColor}_{preset.SecondaryColor}_{preset.ThumbnailGenerator}";
        return Cache.GetOrAdd(key, _ => Generate(preset));
    }

    private static BitmapSource Generate(VfxPresetDescriptor preset)
    {
        const int size = 48;
        var doc = new ProceduralTextureDocument
        {
            Resolution = size
        };

        var layer = new ProceduralTextureLayer
        {
            GeneratorType = preset.ThumbnailGenerator,
            Scale = preset.ThumbnailGenerator is ProceduralGeneratorType.Stars ? 5f : 3.5f,
            Octaves = 3,
            EdgeSoftness = 0.45f,
            Seed = Math.Abs(preset.Name.GetHashCode()),
            AlphaMode = TextureAlphaMode.SolidOpaque
        };
        layer.GradientStops.Clear();
        layer.GradientStops.Add(new TextureGradientStop(0f, 0.08f, 0.09f, 0.12f, 1f));
        layer.GradientStops.Add(new TextureGradientStop(0.55f, preset.AccentColor.R / 255f, preset.AccentColor.G / 255f, preset.AccentColor.B / 255f, 1f));
        layer.GradientStops.Add(new TextureGradientStop(1f, preset.SecondaryColor.R / 255f, preset.SecondaryColor.G / 255f, preset.SecondaryColor.B / 255f, 1f));
        doc.Layers.Add(layer);

        byte[] bgra = ProceduralTextureEngine.RenderSingleFrameBgra(doc, size, size, 0f, false);
        return ProceduralTextureEngine.CreatePreviewBitmap(bgra, size, size, TextureChannelView.RGB);
    }
}
