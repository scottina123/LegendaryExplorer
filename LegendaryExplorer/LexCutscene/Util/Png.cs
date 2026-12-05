using System.IO.Compression;

namespace LexCutscene.Util;

/// <summary>RGB canvas with a PNG encoder and a tiny bitmap font, so probe maps and previews need no imaging library.</summary>
sealed class Canvas
{
    public readonly int W, H;
    public readonly byte[] Px; // RGB

    public Canvas(int w, int h, (byte R, byte G, byte B) fill = default)
    {
        W = w; H = h; Px = new byte[w * h * 3];
        if (fill != default) for (int i = 0; i < w * h; i++) { Px[i * 3] = fill.R; Px[i * 3 + 1] = fill.G; Px[i * 3 + 2] = fill.B; }
    }

    public void Set(int x, int y, (byte R, byte G, byte B) c)
    {
        if ((uint)x >= W || (uint)y >= H) return;
        int i = (y * W + x) * 3; Px[i] = c.R; Px[i + 1] = c.G; Px[i + 2] = c.B;
    }

    public void Blend(int x, int y, (byte R, byte G, byte B) c, float a)
    {
        if ((uint)x >= W || (uint)y >= H) return;
        int i = (y * W + x) * 3;
        Px[i] = (byte)(Px[i] + (c.R - Px[i]) * a); Px[i + 1] = (byte)(Px[i + 1] + (c.G - Px[i + 1]) * a); Px[i + 2] = (byte)(Px[i + 2] + (c.B - Px[i + 2]) * a);
    }

    public void Disc(float cx, float cy, float r, (byte, byte, byte) c)
    {
        for (int y = (int)(cy - r); y <= (int)(cy + r); y++)
            for (int x = (int)(cx - r); x <= (int)(cx + r); x++)
                if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r) Set(x, y, c);
    }

    public void Line(float x0, float y0, float x1, float y1, (byte, byte, byte) c, int thickness = 1)
    {
        int steps = (int)MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0)) + 1;
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps, x = x0 + (x1 - x0) * t, y = y0 + (y1 - y0) * t;
            if (thickness <= 1) Set((int)x, (int)y, c); else Disc(x, y, thickness / 2f, c);
        }
    }

    public void Rect(int x0, int y0, int x1, int y1, (byte, byte, byte) c)
    {
        for (int y = Math.Max(0, y0); y <= Math.Min(H - 1, y1); y++)
            for (int x = Math.Max(0, x0); x <= Math.Min(W - 1, x1); x++) Set(x, y, c);
    }

    /// <summary>Draws text with a 5x7 font (scale 1 = 6 px per glyph), on a dark backing box for legibility.</summary>
    public void Text(int x, int y, string text, (byte, byte, byte) c, int scale = 1, bool box = true)
    {
        text = text.ToUpperInvariant();
        if (box) Rect(x - 1, y - 1, x + text.Length * 6 * scale, y + 8 * scale, (20, 20, 24));
        for (int i = 0; i < text.Length; i++)
        {
            if (!Font.Glyphs.TryGetValue(text[i], out var g)) continue;
            for (int row = 0; row < 7; row++)
                for (int col = 0; col < 5; col++)
                    if ((g[row] >> (4 - col) & 1) != 0)
                        for (int sy = 0; sy < scale; sy++)
                            for (int sx = 0; sx < scale; sx++)
                                Set(x + (i * 6 + col) * scale + sx, y + row * scale + sy, c);
        }
    }

    /// <summary>Pastes another canvas at (x, y).</summary>
    public void Paste(Canvas src, int x, int y)
    {
        for (int sy = 0; sy < src.H; sy++)
            for (int sx = 0; sx < src.W; sx++)
            {
                int i = (sy * src.W + sx) * 3;
                Set(x + sx, y + sy, (src.Px[i], src.Px[i + 1], src.Px[i + 2]));
            }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        using var fs = File.Create(path);
        fs.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BE(ihdr, 0, W); BE(ihdr, 4, H); ihdr[8] = 8; ihdr[9] = 2; // 8-bit RGB
        Chunk(fs, "IHDR", ihdr);
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
            for (int y = 0; y < H; y++) { z.WriteByte(0); z.Write(Px, y * W * 3, W * 3); }
        Chunk(fs, "IDAT", raw.ToArray());
        Chunk(fs, "IEND", []);
    }

    public double MeanLuma()
    {
        long sum = 0; int n = 0;
        for (int i = 0; i + 2 < Px.Length; i += 3 * 31) { sum += (Px[i] * 77 + Px[i + 1] * 150 + Px[i + 2] * 29) >> 8; n++; }
        return n == 0 ? 0 : (double)sum / n;
    }

    static int RBE(byte[] b, int o) => b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3];

    /// <summary>Reads a PNG written by <see cref="Save"/> (8-bit RGB, filter 0 on every row).</summary>
    public static Canvas Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        int w = 0, h = 0; using var idat = new MemoryStream();
        for (int o = 8; o < bytes.Length;)
        {
            int len = RBE(bytes, o); string type = System.Text.Encoding.ASCII.GetString(bytes, o + 4, 4);
            if (type == "IHDR") { w = RBE(bytes, o + 8); h = RBE(bytes, o + 12); if (bytes[o + 16] != 8 || bytes[o + 17] != 2) throw new NotSupportedException("only 8-bit RGB"); }
            else if (type == "IDAT") idat.Write(bytes, o + 8, len);
            o += 12 + len;
        }
        idat.Position = 0;
        var c = new Canvas(w, h);
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var row = new byte[w * 3 + 1];
        for (int y = 0; y < h; y++)
        {
            z.ReadExactly(row);
            if (row[0] != 0) throw new NotSupportedException("only filter 0");
            Buffer.BlockCopy(row, 1, c.Px, y * w * 3, w * 3);
        }
        return c;
    }

    static void BE(byte[] b, int o, int v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; BE(len, 0, data.Length); s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type); s.Write(t); s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, t), data) ^ 0xFFFFFFFF;
        var c = new byte[4]; BE(c, 0, (int)crc); s.Write(c);
    }

    static readonly uint[] table = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; return c;
    }).ToArray();
    static uint Crc(uint crc, byte[] data) { foreach (var b in data) crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8); return crc; }
}

static class Font
{
    // 5x7 glyphs, one byte per row, bit 4 = leftmost column.
    public static readonly Dictionary<char, byte[]> Glyphs = new()
    {
        ['0'] = [14, 17, 19, 21, 25, 17, 14], ['1'] = [4, 12, 4, 4, 4, 4, 14], ['2'] = [14, 17, 1, 2, 4, 8, 31], ['3'] = [31, 2, 4, 2, 1, 17, 14],
        ['4'] = [2, 6, 10, 18, 31, 2, 2], ['5'] = [31, 16, 30, 1, 1, 17, 14], ['6'] = [6, 8, 16, 30, 17, 17, 14], ['7'] = [31, 1, 2, 4, 8, 8, 8],
        ['8'] = [14, 17, 17, 14, 17, 17, 14], ['9'] = [14, 17, 17, 15, 1, 2, 12],
        ['A'] = [14, 17, 17, 31, 17, 17, 17], ['B'] = [30, 17, 17, 30, 17, 17, 30], ['C'] = [14, 17, 16, 16, 16, 17, 14], ['D'] = [28, 18, 17, 17, 17, 18, 28],
        ['E'] = [31, 16, 16, 30, 16, 16, 31], ['F'] = [31, 16, 16, 30, 16, 16, 16], ['G'] = [14, 17, 16, 23, 17, 17, 15], ['H'] = [17, 17, 17, 31, 17, 17, 17],
        ['I'] = [14, 4, 4, 4, 4, 4, 14], ['J'] = [7, 2, 2, 2, 2, 18, 12], ['K'] = [17, 18, 20, 24, 20, 18, 17], ['L'] = [16, 16, 16, 16, 16, 16, 31],
        ['M'] = [17, 27, 21, 21, 17, 17, 17], ['N'] = [17, 17, 25, 21, 19, 17, 17], ['O'] = [14, 17, 17, 17, 17, 17, 14], ['P'] = [30, 17, 17, 30, 16, 16, 16],
        ['Q'] = [14, 17, 17, 17, 21, 18, 13], ['R'] = [30, 17, 17, 30, 20, 18, 17], ['S'] = [15, 16, 16, 14, 1, 1, 30], ['T'] = [31, 4, 4, 4, 4, 4, 4],
        ['U'] = [17, 17, 17, 17, 17, 17, 14], ['V'] = [17, 17, 17, 17, 17, 10, 4], ['W'] = [17, 17, 17, 21, 21, 21, 10], ['X'] = [17, 17, 10, 4, 10, 17, 17],
        ['Y'] = [17, 17, 10, 4, 4, 4, 4], ['Z'] = [31, 1, 2, 4, 8, 16, 31],
        ['-'] = [0, 0, 0, 31, 0, 0, 0], ['.'] = [0, 0, 0, 0, 0, 12, 12], [':'] = [0, 12, 12, 0, 12, 12, 0], ['/'] = [1, 1, 2, 4, 8, 16, 16],
        ['_'] = [0, 0, 0, 0, 0, 0, 31], [' '] = [0, 0, 0, 0, 0, 0, 0], ['>'] = [8, 4, 2, 1, 2, 4, 8], ['<'] = [2, 4, 8, 16, 8, 4, 2],
        ['('] = [2, 4, 8, 8, 8, 4, 2], [')'] = [8, 4, 2, 2, 2, 4, 8], ['%'] = [24, 25, 2, 4, 8, 19, 3], ['+'] = [0, 4, 4, 31, 4, 4, 0],
        ['|'] = [4, 4, 4, 4, 4, 4, 4], ['?'] = [14, 17, 1, 2, 4, 0, 4], ['!'] = [4, 4, 4, 4, 4, 0, 4], [','] = [0, 0, 0, 0, 12, 4, 8],
        ['\''] = [4, 4, 8, 0, 0, 0, 0], ['"'] = [10, 10, 0, 0, 0, 0, 0], ['='] = [0, 0, 31, 0, 31, 0, 0], ['#'] = [10, 10, 31, 10, 31, 10, 10],
    };
}
