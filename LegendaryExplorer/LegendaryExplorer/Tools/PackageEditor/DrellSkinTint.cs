using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.Tools.PackageEditor;

internal static class DrellSkinTint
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

    internal static byte[] Colorize(int size, byte[] blue, byte[] yellow, Color color)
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

        return pixels;

        byte Channel(int i, float shift, int pigment) =>
            (byte)Math.Clamp((blue[i] + yellow[i] + 1) * .5f + shift * pigment, 0, 255);
    }
}
