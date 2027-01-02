using System;
using System.Numerics;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Tools.VfxCreator.Textures;

/// <summary>
/// Reshapes and recolors a finished texture, whatever made it: procedural layers, an image file or a package's own texture. Procedural
/// silhouettes (petal, leaf, star, ...) have no seed of their own, so this is also what makes them come out different.
/// </summary>
public sealed class TextureVariation : NotifyPropertyChangedBase
{
    private int seed = 1;
    private float warp;
    private float stretch;
    private float bend;
    private float detail;
    private float hue;
    private float saturation = 1f;
    private int columns = 1;
    private int rows = 1;

    public int Seed { get => seed; set => SetProperty(ref seed, value); }
    /// <summary>How far noise pulls the outline out of shape.</summary>
    public float Warp { get => warp; set => SetProperty(ref warp, Math.Clamp(value, 0f, 1f)); }
    /// <summary>Above 0 makes the picture narrower, below 0 makes it shorter.</summary>
    public float Stretch { get => stretch; set => SetProperty(ref stretch, Math.Clamp(value, -1f, 1f)); }
    /// <summary>Curves the picture to one side.</summary>
    public float Bend { get => bend; set => SetProperty(ref bend, Math.Clamp(value, -1f, 1f)); }
    /// <summary>Adds darker, thinner patches.</summary>
    public float Detail { get => detail; set => SetProperty(ref detail, Math.Clamp(value, 0f, 1f)); }
    /// <summary>In degrees around the color wheel.</summary>
    public float Hue { get => hue; set => SetProperty(ref hue, Math.Clamp(value, -180f, 180f)); }
    public float Saturation { get => saturation; set => SetProperty(ref saturation, Math.Clamp(value, 0f, 3f)); }
    /// <summary>The sub-images in the texture. Each is changed on its own, so they don't bleed into each other.</summary>
    public int Columns { get => columns; set => SetProperty(ref columns, Math.Clamp(value, 1, 64)); }
    public int Rows { get => rows; set => SetProperty(ref rows, Math.Clamp(value, 1, 64)); }

    [JsonIgnore]
    public bool IsNone => !Reshapes && Detail <= 0f && Hue == 0f && Saturation == 1f;

    private bool Reshapes => Warp > 0f || Stretch != 0f || Bend != 0f;

    public TextureVariation Clone() => new()
    {
        Seed = Seed,
        Warp = Warp,
        Stretch = Stretch,
        Bend = Bend,
        Detail = Detail,
        Hue = Hue,
        Saturation = Saturation,
        Columns = Columns,
        Rows = Rows
    };

    /// <returns>A changed copy of <paramref name="bgra"/>, or the same array if there's nothing to change.</returns>
    public byte[] Apply(byte[] bgra, int width, int height, int cellColumns, int cellRows)
    {
        if (IsNone) return bgra;

        int cellWidth = Math.Max(1, width / cellColumns);
        int cellHeight = Math.Max(1, height / cellRows);
        Matrix4x4 recolor = HueSaturationMatrix();
        bool recolors = Hue != 0f || Saturation != 1f;
        bool reshapes = Reshapes;
        float squashX = 1f + Math.Max(0f, Stretch);
        float squashY = 1f + Math.Max(0f, -Stretch);
        var result = new byte[bgra.Length];

        Parallel.For(0, height, y =>
        {
            int cellY = Math.Min(y / cellHeight, cellRows - 1) * cellHeight;
            for (int x = 0; x < width; x++)
            {
                int cellX = Math.Min(x / cellWidth, cellColumns - 1) * cellWidth;
                float u = (x - cellX + 0.5f) / cellWidth;
                float v = (y - cellY + 0.5f) / cellHeight;

                Vector4 color;
                if (reshapes)
                {
                    Vector2 from = Source(u, v, squashX, squashY);
                    color = Sample(bgra, width, cellX, cellY, cellWidth, cellHeight, from.X, from.Y);
                }
                else
                {
                    color = Read(bgra, ((y * width) + x) * 4);
                }

                if (Detail > 0f)
                {
                    float patch = ProceduralNoiseMath.Fbm(u, v, 5f, 4, 2f, 0f, true, false, Seed + 5077);
                    patch = ProceduralNoiseMath.Smoothstep(0.35f, 0.7f, patch) * Detail;
                    color *= new Vector4(new Vector3(1f - (patch * 0.75f)), 1f - (patch * 0.6f));
                }
                if (recolors)
                {
                    color = new Vector4(Vector3.Transform(new Vector3(color.X, color.Y, color.Z), recolor), color.W);
                }

                int i = ((y * width) + x) * 4;
                result[i] = ToByte(color.X);
                result[i + 1] = ToByte(color.Y);
                result[i + 2] = ToByte(color.Z);
                result[i + 3] = ToByte(color.W);
            }
        });
        return result;
    }

    /// <summary>Where in the original the changed texture's (u, v) comes from.</summary>
    private Vector2 Source(float u, float v, float squashX, float squashY)
    {
        float x = u - 0.5f, y = v - 0.5f;
        float fromX = (x * squashX) + (Bend * 0.9f * ((y * y) - 0.08f));
        float fromY = y * squashY;
        if (Warp > 0f)
        {
            float amount = Warp * 0.55f;
            fromX += amount * (Noise(u, v, 0) - 0.5f);
            fromY += amount * (Noise(u, v, 1) - 0.5f);
        }
        // Nothing moves at the border, so tiling textures still tile
        float border = ProceduralNoiseMath.Smoothstep(0f, 0.1f, Math.Min(Math.Min(u, 1f - u), Math.Min(v, 1f - v)));
        return new Vector2(0.5f + float.Lerp(x, fromX, border), 0.5f + float.Lerp(y, fromY, border));
    }

    private float Noise(float u, float v, int axis) => ProceduralNoiseMath.Fbm(u, v, 3f, 3, 2f, 0f, true, false, Seed + (axis * 7919));

    /// <summary>In B, G, R order, like the pixels. Turns colors around the gray axis, which leaves grays and brightness alone.</summary>
    private Matrix4x4 HueSaturationMatrix()
    {
        Matrix4x4 rotation = Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(Vector3.One), -Hue * MathF.PI / 180f);
        // Away from or toward the gray of the same brightness
        const float third = 1f / 3f;
        float s = Saturation, g = (1f - s) * third;
        var saturate = new Matrix4x4(
            g + s, g, g, 0f,
            g, g + s, g, 0f,
            g, g, g + s, 0f,
            0f, 0f, 0f, 1f);
        return rotation * saturate;
    }

    private static Vector4 Sample(byte[] bgra, int width, int cellX, int cellY, int cellWidth, int cellHeight, float u, float v)
    {
        float x = Math.Clamp((u * cellWidth) - 0.5f, 0f, cellWidth - 1);
        float y = Math.Clamp((v * cellHeight) - 0.5f, 0f, cellHeight - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, cellWidth - 1), y1 = Math.Min(y0 + 1, cellHeight - 1);
        Vector4 At(int px, int py) => Read(bgra, (((cellY + py) * width) + cellX + px) * 4);
        return Vector4.Lerp(
            Vector4.Lerp(At(x0, y0), At(x1, y0), x - x0),
            Vector4.Lerp(At(x0, y1), At(x1, y1), x - x0),
            y - y0);
    }

    private static Vector4 Read(byte[] bgra, int i) => new(bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]);

    private static byte ToByte(float value) => (byte)Math.Clamp(MathF.Round(value), 0f, 255f);
}
