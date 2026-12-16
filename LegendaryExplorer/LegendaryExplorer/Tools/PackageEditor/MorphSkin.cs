using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Textures;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.Tools.PackageEditor;

// The path identifies a pending skin in RON and editor history, and a real diffuse
// texture after saving. A null pattern denotes a Drell tint.
internal readonly record struct MorphSkin(Color Tint, string Pattern = null, Color Markings = default)
{
    internal static string DiffuseParameter(MEGame game) => game == MEGame.LE1 ? "Wrex_Diff" : "Diff";
    internal bool IsProthean => Pattern != null;
    internal string Group => IsProthean ? ProtheanMorph.Group : DrellMorph.Group;
    internal string Path => !IsProthean ? DrellSkinTint.PathFor(Tint)
        : this == ProtheanMorph.DefaultSkin ? ProtheanMorph.Diffuse
        : $"{ProtheanMorph.Diffuse}_{Hex(Tint)}_{Pattern}_{Hex(Markings)}";

    private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    internal static MorphSkin? Parse(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (DrellSkinTint.Parse(path) is { } color) return new MorphSkin(color);
        int start = path.LastIndexOf(ProtheanMorph.Diffuse, StringComparison.OrdinalIgnoreCase);
        if (start < 0 || start > 0 && path[start - 1] != '.') return null;
        string suffix = path[(start + ProtheanMorph.Diffuse.Length)..];
        if (suffix.Length == 0) return ProtheanMorph.DefaultSkin;
        if (suffix.Split('_') is not ["", { Length: 6 } tint, var pattern, { Length: 6 } marking]
            || !uint.TryParse(tint, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            || !uint.TryParse(marking, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var ink)
            || ProtheanMorph.Patterns.FirstOrDefault(p => p.Equals(pattern, StringComparison.OrdinalIgnoreCase)) is not { } name)
            return null;
        return new MorphSkin(FromRgb(rgb), name, FromRgb(ink));

        static Color FromRgb(uint n) => Color.FromRgb((byte)(n >> 16), (byte)(n >> 8), (byte)n);
    }

    internal ExportEntry GetOrCreate(IMEPackage destination, ExportEntry prepared)
    {
        string path = Path;
        if (destination.FindEntry(path) is { } existing)
            return existing is ExportEntry { ClassName: "Texture2D" } texture ? texture
                : throw new InvalidDataException($"{path} is already in use by another object.");

        using var scratch = prepared == null ? MEPackageHandler.CreateMemoryEmptyPackage("SkinTint.pcc", destination.Game) : null;
        var source = prepared ?? MorphSkinTexture.Bake(scratch, this);
        var group = destination.FindExport(Group, "Package") ?? destination.CreatePackageExport(Group);
        return MorphTextureCache.Import(destination, [source], () => MorphDraft.CopyTexture(source, group));
    }
}

// Reuse the decoded pair and a single GPU texture while dragging. Only the
// final choice needs BC1 compression, mip generation and a possible TFC append.
internal sealed class MorphSkinTexture
{
    private readonly ExportEntry texture;
    private readonly PropertyCollection properties;
    private readonly int size;
    private readonly bool preview;
    private readonly byte[] source, mask;

    internal static ExportEntry Bake(IMEPackage scratch, MorphSkin skin) =>
        new MorphSkinTexture(scratch, skin, preview: false).Render(skin);

    internal MorphSkinTexture(IMEPackage scratch, MorphSkin skin, bool preview = true)
    {
        this.preview = preview;
        string path = skin.IsProthean ? ProtheanMorph.LibraryPath : DrellMorph.LibraryPath;
        string first = skin.IsProthean ? ProtheanMorph.Diffuse : DrellMorph.SkinPath("Blue");
        string second = skin.IsProthean ? ProtheanMorph.Mask : DrellMorph.SkinPath("Yellow");
        using var library = MEPackageHandler.UnsafePartialLoad(path,
            e => e.InstancedFullPath == first || e.InstancedFullPath == second);
        var template = library.FindExport(first, "Texture2D");
        size = preview ? 1024 : template.GetProperty<IntProperty>("SizeX").Value;
        source = Decode(template, PixelFormat.DXT1);
        mask = Decode(library.FindExport(second, "Texture2D"), skin.IsProthean ? PixelFormat.ARGB : PixelFormat.DXT1);
        properties = template.GetProperties();
        foreach (string name in new[] { "SizeX", "SizeY", "OriginalSizeX", "OriginalSizeY" })
            properties.AddOrReplaceProp(new IntProperty(size, name));
        string asset = preview ? "TintPreview" : skin.Path[(skin.Group.Length + 1)..];
        texture = scratch.CreateExport(asset, "Texture2D", scratch.CreatePackageExport(skin.Group), indexed: false);
        texture.ObjectFlags = template.ObjectFlags;
    }

    private byte[] Decode(ExportEntry entry, PixelFormat format)
    {
        var mip = new Texture2D(entry).Mips.Single(m => m.width == size && m.height == size);
        int w = size, h = size;
        return Image.convertRawToARGB(Texture2D.GetTextureData(mip, entry.Game), ref w, ref h, format);
    }

    internal ExportEntry Render(MorphSkin skin)
    {
        var pixels = skin.IsProthean ? ColorizeProthean(skin) : DrellSkinTint.Colorize(size, source, mask, skin.Tint);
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
    }

    private byte[] ColorizeProthean(MorphSkin skin)
    {
        // The BGRA mask stores three independent markings projected onto the mesh.
        // Alpha measures the original teal pigment, zero over teeth, lips and shell.
        int channel = skin.Pattern switch { "Bands" => 0, "Rosettes" => 1, "Speckles" => 2, _ => -1 };
        var original = ProtheanMorph.DefaultSkin.Tint;
        var pixels = new byte[source.Length];
        Parallel.For(0, size, y =>
        {
            int end = (y + 1) * size * 4;
            for (int i = y * size * 4; i < end; i += 4)
            {
                float pigment = mask[i + 3] * (1.35f / 255f);
                float opacity = channel < 0 ? 0 : mask[i + channel] * (.9f / 255f);
                float light = (.24f * source[i + 2] + .66f * source[i + 1] + .1f * source[i]) / 128f;
                pixels[i] = Channel(source[i], skin.Tint.B - original.B, skin.Markings.B);
                pixels[i + 1] = Channel(source[i + 1], skin.Tint.G - original.G, skin.Markings.G);
                pixels[i + 2] = Channel(source[i + 2], skin.Tint.R - original.R, skin.Markings.R);
                pixels[i + 3] = 255;

                byte Channel(byte value, int shift, byte ink) => (byte)Math.Clamp(
                    (value + shift * pigment) * (1 - opacity) + ink * light * opacity + .5f, 0, 255);
            }
        });
        return pixels;
    }
}
