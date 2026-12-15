using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Textures;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.Tools.PackageEditor;

// The native Drell and LE1 face shaders take a diffuse texture, with no skin color uniform.
// Use the same tint operation for a disposable preview and for the full-size saved diffuse.
internal sealed class DrellSkinTint
{
    internal static readonly IReadOnlyDictionary<string, Color> Presets = new Dictionary<string, Color>
    {
        ["Green"] = Color.FromRgb(96, 158, 74),
        ["Blue"] = Color.FromRgb(61, 138, 185),
        ["Yellow"] = Color.FromRgb(192, 159, 36),
        ["Tan"] = Color.FromRgb(181, 148, 101),
        ["Brown"] = Color.FromRgb(139, 95, 64)
    };

    // Encode the tint in the asset name so it round-trips through PCCs and RON files.
    private const string NamePrefix = "DRL_Head_Diff_RGB";
    private const string Prefix = DrellMorph.Group + "." + NamePrefix;
    private static string NameFor(Color color) => $"{NamePrefix}{color.R:X2}{color.G:X2}{color.B:X2}";
    internal static string PathFor(Color color) => $"{DrellMorph.Group}.{NameFor(color)}";

    internal static Color? Parse(string path)
    {
        if (path == null || path.Length < Prefix.Length + 6) return null;
        int start = path.Length - Prefix.Length - 6;
        if (start > 0 && path[start - 1] != '.') return null;
        if (!path.AsSpan(start).StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !uint.TryParse(path.AsSpan(^6), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
            return null;
        return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    internal static ExportEntry GetOrCreate(IMEPackage destination, Color color, ExportEntry prepared)
    {
        string path = PathFor(color);
        if (destination.FindEntry(path) is { } existing)
            return existing is ExportEntry { ClassName: "Texture2D" } texture ? texture
                : throw new InvalidDataException($"{path} is already in use by another object.");

        // The interactive save has already encoded this in the background. A direct draft
        // write can also be made synchronously, without an editor window.
        using var scratch = prepared == null ? MEPackageHandler.CreateMemoryEmptyPackage("DrellTint.pcc", destination.Game) : null;
        var source = prepared ?? Bake(scratch, color);
        var group = destination.FindExport(DrellMorph.Group, "Package") ?? destination.CreatePackageExport(DrellMorph.Group);
        return MorphTextureCache.Import(destination, [source], () => MorphDraft.CopyTexture(source, group));
    }

    private readonly ExportEntry texture;
    private readonly PropertyCollection properties;
    private readonly int size;
    private readonly bool preview;
    private readonly byte[] blue, yellow;

    internal static ExportEntry Bake(IMEPackage scratch, Color tint) =>
        new DrellSkinTint(scratch, NameFor(tint)).Render(tint);

    // Reuse the same preview export and decoded source pixels for the lifetime of a picker.
    internal DrellSkinTint(IMEPackage scratch) : this(scratch, null) { }

    private DrellSkinTint(IMEPackage scratch, string savedName)
    {
        string bluePath = DrellMorph.SkinPath("Blue"), yellowPath = DrellMorph.SkinPath("Yellow");
        using var library = MEPackageHandler.UnsafePartialLoad(DrellMorph.LibraryPath,
            e => e.InstancedFullPath == bluePath || e.InstancedFullPath == yellowPath);
        var template = library.FindExport(bluePath, "Texture2D");
        preview = savedName == null;
        size = preview ? 1024 : template.GetProperty<IntProperty>("SizeX").Value;
        blue = Decode(template);
        yellow = Decode(library.FindExport(yellowPath, "Texture2D"));
        properties = template.GetProperties();
        foreach (string name in new[] { "SizeX", "SizeY", "OriginalSizeX", "OriginalSizeY" })
            properties.AddOrReplaceProp(new IntProperty(size, name));
        texture = scratch.CreateExport(savedName ?? "DRL_TintPreview", "Texture2D", scratch.CreatePackageExport(DrellMorph.Group), indexed: false);
        texture.ObjectFlags = template.ObjectFlags;
    }

    private byte[] Decode(ExportEntry source)
    {
        var mip = new Texture2D(source).Mips.Single(m => m.width == size && m.height == size);
        int w = size, h = size;
        return Image.convertRawToARGB(Texture2D.GetTextureData(mip, source.Game), ref w, ref h, PixelFormat.DXT1);
    }

    internal ExportEntry Render(Color color)
    {
        // The two authored maps differ only in skin pigment. Their red/blue separation
        // measures the local amount of pigment, including shadow and scale detail.
        // Shift their midpoint to the chosen RGB. Identical texels (mouth, throat, etc.)
        // receive zero shift. The decoded byte order is BGRA.
        var pixels = new byte[blue.Length];
        var cool = Presets["Blue"];
        var warm = Presets["Yellow"];
        float separation = cool.B - warm.B + warm.R - cool.R;
        float red = (color.R - (cool.R + warm.R) * .5f) / separation;
        float green = (color.G - (cool.G + warm.G) * .5f) / separation;
        float blueShift = (color.B - (cool.B + warm.B) * .5f) / separation;
        Parallel.For(0, size, y =>
        {
            int end = (y + 1) * size * 4;
            for (int i = y * size * 4; i < end; i += 4)
            {
                int pigment = Math.Max(0, blue[i] - yellow[i] + yellow[i + 2] - blue[i + 2]);
                pixels[i] = Channel(i, blueShift, pigment);
                pixels[i + 1] = Channel(i + 1, green, pigment);
                pixels[i + 2] = Channel(i + 2, red, pigment);
                pixels[i + 3] = 255;
            }
        });

        var binary = UTexture2D.Create();
        binary.SourceArt = [];
        binary.TextureGuid = Guid.NewGuid();
        if (preview)
        {
            // Skip BC1 compression and mip generation while dragging the picker.
            properties.GetProp<EnumProperty>("Format").Value = "PF_A8R8G8B8";
            binary.Mips.Add(new UTexture2D.Texture2DMipMap(pixels, size, size));
        }
        else
        {
            var image = Image.LoadFromRaw(pixels, PixelFormat.ARGB, size, size);
            image.correctMips(PixelFormat.DXT1);
            foreach (var mip in image.mipMaps)
                binary.Mips.Add(new UTexture2D.Texture2DMipMap(mip.data, mip.width, mip.height));
        }
        properties.AddOrReplaceProp(new IntProperty(binary.Mips.Count - 1, "MipTailBaseIdx"));
        texture.WritePropertiesAndBinary(properties, binary);
        return texture;

        byte Channel(int i, float shift, int pigment) =>
            (byte)Math.Clamp((blue[i] + yellow[i] + 1) * .5f + shift * pigment, 0, 255);
    }
}
