using System;
using System.Numerics;

namespace LegendaryExplorer.Tools.VfxCreator.Textures;

/// <summary>
/// Deterministic, tileable, multi-dimensional procedural noise and analytic particle shape generators.
/// Supports seamless 2D tiling and periodic temporal evolution for looping flipbooks.
/// </summary>
public static class ProceduralNoiseMath
{
    public static uint Hash(int x, int y, int z, int seed)
    {
        unchecked
        {
            uint h = (uint)seed * 374761393u;
            h += (uint)x * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h += (uint)y * 2246822519u;
            h = (h ^ (h >> 15)) * 3266489917u;
            h += (uint)z * 374761393u;
            h ^= h >> 16;
            return h;
        }
    }

    public static float HashFloat(int x, int y, int z, int seed)
        => (Hash(x, y, z, seed) & 0x00FFFFFFu) / 16777215f;

    private static float Fade(float t) => t * t * t * (t * ((t * 6f) - 15f) + 10f);

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    private static int Wrap(int coord, int period)
    {
        if (period <= 0) return coord;
        int m = coord % period;
        return m < 0 ? m + period : m;
    }

    private static float Grad3(uint hash, float x, float y, float z)
    {
        return (hash & 15u) switch
        {
            0 => x + y,
            1 => -x + y,
            2 => x - y,
            3 => -x - y,
            4 => x + z,
            5 => -x + z,
            6 => x - z,
            7 => -x - z,
            8 => y + z,
            9 => -y + z,
            10 => y - z,
            11 => -y - z,
            12 => y + x,
            13 => -y + z,
            14 => y - x,
            _ => -y - z
        };
    }

    /// <summary>Tileable 3D Perlin gradient noise returning values in [0, 1].</summary>
    public static float Perlin3D(float x, float y, float z, int periodX, int periodY, int periodZ, int seed)
    {
        int xi = (int)MathF.Floor(x);
        int yi = (int)MathF.Floor(y);
        int zi = (int)MathF.Floor(z);

        float xf = x - xi;
        float yf = y - yi;
        float zf = z - zi;

        float u = Fade(xf);
        float v = Fade(yf);
        float w = Fade(zf);

        int x0 = Wrap(xi, periodX);
        int x1 = Wrap(xi + 1, periodX);
        int y0 = Wrap(yi, periodY);
        int y1 = Wrap(yi + 1, periodY);
        int z0 = Wrap(zi, periodZ);
        int z1 = Wrap(zi + 1, periodZ);

        float n000 = Grad3(Hash(x0, y0, z0, seed), xf, yf, zf);
        float n100 = Grad3(Hash(x1, y0, z0, seed), xf - 1f, yf, zf);
        float n010 = Grad3(Hash(x0, y1, z0, seed), xf, yf - 1f, zf);
        float n110 = Grad3(Hash(x1, y1, z0, seed), xf - 1f, yf - 1f, zf);
        float n001 = Grad3(Hash(x0, y0, z1, seed), xf, yf, zf - 1f);
        float n101 = Grad3(Hash(x1, y0, z1, seed), xf - 1f, yf, zf - 1f);
        float n011 = Grad3(Hash(x0, y1, z1, seed), xf, yf - 1f, zf - 1f);
        float n111 = Grad3(Hash(x1, y1, z1, seed), xf - 1f, yf - 1f, zf - 1f);

        float nx00 = Lerp(n000, n100, u);
        float nx10 = Lerp(n010, n110, u);
        float nx01 = Lerp(n001, n101, u);
        float nx11 = Lerp(n011, n111, u);

        float nxy0 = Lerp(nx00, nx10, v);
        float nxy1 = Lerp(nx01, nx11, v);

        float val = Lerp(nxy0, nxy1, w);
        return Math.Clamp((val * 0.5f) + 0.5f, 0f, 1f);
    }

    /// <summary>2D Simplex-like noise with optional seamless tiling (using periodic torus projection when tileable).</summary>
    public static float Simplex2D(float u, float v, float scale, float timeZ, bool seamless, bool loopTime, int seed)
    {
        if (seamless)
        {
            // Periodic lattice-aligned simplex / 4-way periodic blend for exact seamlessness
            int period = Math.Max(1, (int)MathF.Round(scale));
            int tPeriod = loopTime ? Math.Max(2, (int)MathF.Round(4f)) : 0;
            float a = Perlin3D(u * period, v * period, timeZ, period, period, tPeriod, seed);
            float b = Perlin3D((u * period) + 0.37f, (v * period) + 0.71f, timeZ + 0.5f, period, period, tPeriod, seed + 17);
            return Math.Clamp((a * 0.65f) + (b * 0.35f), 0f, 1f);
        }

        const float F2 = 0.366025403f;
        const float G2 = 0.211324865f;
        float x = (u * scale) + (timeZ * 0.73f);
        float y = (v * scale) - (timeZ * 0.41f);
        float s = (x + y) * F2;
        int i = (int)MathF.Floor(x + s);
        int j = (int)MathF.Floor(y + s);
        float t = (i + j) * G2;
        float x0 = x - (i - t);
        float y0 = y - (j - t);

        int i1 = x0 > y0 ? 1 : 0;
        int j1 = x0 > y0 ? 0 : 1;

        float x1 = x0 - i1 + G2;
        float y1 = y0 - j1 + G2;
        float x2 = x0 - 1f + (2f * G2);
        float y2 = y0 - 1f + (2f * G2);

        float n0 = SimplexCorner(i, j, x0, y0, seed);
        float n1 = SimplexCorner(i + i1, j + j1, x1, y1, seed);
        float n2 = SimplexCorner(i + 1, j + 1, x2, y2, seed);

        float n = 70f * (n0 + n1 + n2);
        return Math.Clamp((n * 0.5f) + 0.5f, 0f, 1f);
    }

    private static float SimplexCorner(int i, int j, float x, float y, int seed)
    {
        float t = 0.5f - (x * x) - (y * y);
        if (t <= 0f) return 0f;
        t *= t;
        uint h = Hash(i, j, 0, seed) & 7u;
        float gx = h switch { 0 => 1f, 1 => -1f, 2 => 1f, 3 => -1f, 4 => 1f, 5 => -1f, 6 => 0f, _ => 0f };
        float gy = h switch { 0 => 1f, 1 => 1f, 2 => -1f, 3 => -1f, 4 => 0f, 5 => 0f, 6 => 1f, _ => -1f };
        return t * t * ((gx * x) + (gy * y));
    }

    /// <summary>Tileable cellular Worley/Voronoi noise returning (F1 distance, F2 - F1 edge distance, cell ID hash).</summary>
    public static (float F1, float Edge, float CellId) Worley(float u, float v, float scale, float timeZ, bool seamless, bool loopTime, int seed)
    {
        int period = seamless ? Math.Max(1, (int)MathF.Round(scale)) : 0;
        float px = u * (seamless ? period : scale);
        float py = v * (seamless ? period : scale);

        int ix = (int)MathF.Floor(px);
        int iy = (int)MathF.Floor(py);

        float f1 = 10f;
        float f2 = 10f;
        float closestId = 0f;

        float phase = loopTime ? timeZ * MathF.Tau : timeZ * 2.5f;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int cx = ix + dx;
                int cy = iy + dy;
                int wx = Wrap(cx, period);
                int wy = Wrap(cy, period);

                float rx = HashFloat(wx, wy, 11, seed);
                float ry = HashFloat(wx, wy, 29, seed);
                float rPhase = HashFloat(wx, wy, 47, seed) * MathF.Tau;

                float jx = 0.5f + (0.42f * MathF.Sin(phase + rPhase + (rx * MathF.Tau)));
                float jy = 0.5f + (0.42f * MathF.Cos(phase + (rPhase * 1.3f) + (ry * MathF.Tau)));

                float distX = (cx + jx) - px;
                float distY = (cy + jy) - py;
                float dist = MathF.Sqrt((distX * distX) + (distY * distY));

                if (dist < f1)
                {
                    f2 = f1;
                    f1 = dist;
                    closestId = HashFloat(wx, wy, 71, seed);
                }
                else if (dist < f2)
                {
                    f2 = dist;
                }
            }
        }

        return (Math.Clamp(f1, 0f, 1f), Math.Clamp(f2 - f1, 0f, 1f), closestId);
    }

    /// <summary>Multi-octave fractal Brownian motion (fBm) in [0, 1].</summary>
    public static float Fbm(float u, float v, float scale, int octaves, float lacunarity, float timeZ, bool seamless, bool loopTime, int seed)
    {
        float sum = 0f;
        float amp = 0.5f;
        float norm = 0f;
        float freq = Math.Max(1f, MathF.Round(scale));
        int tPeriod = loopTime ? 4 : 0;

        for (int o = 0; o < octaves; o++)
        {
            int p = seamless ? Math.Max(1, (int)MathF.Round(freq)) : 0;
            float n = Perlin3D(u * (seamless ? p : freq), v * (seamless ? p : freq), timeZ * (o + 1), p, p, tPeriod * (o + 1), seed + (o * 97));
            sum += n * amp;
            norm += amp;
            amp *= 0.5f;
            freq *= Math.Clamp(lacunarity, 1.5f, 3.0f);
        }

        return norm > 0f ? Math.Clamp(sum / norm, 0f, 1f) : 0.5f;
    }

    /// <summary>Turbulence (billowy/ridged absolute-value fBm) in [0, 1].</summary>
    public static float Turbulence(float u, float v, float scale, int octaves, float lacunarity, float timeZ, bool seamless, bool loopTime, int seed)
    {
        float sum = 0f;
        float amp = 0.5f;
        float norm = 0f;
        float freq = Math.Max(1f, MathF.Round(scale));
        int tPeriod = loopTime ? 4 : 0;

        for (int o = 0; o < octaves; o++)
        {
            int p = seamless ? Math.Max(1, (int)MathF.Round(freq)) : 0;
            float n = Perlin3D(u * (seamless ? p : freq), v * (seamless ? p : freq), timeZ * (o + 1), p, p, tPeriod * (o + 1), seed + (o * 131));
            float ridged = MathF.Abs((n * 2f) - 1f);
            sum += ridged * amp;
            norm += amp;
            amp *= 0.5f;
            freq *= Math.Clamp(lacunarity, 1.5f, 3.0f);
        }

        return norm > 0f ? Math.Clamp(sum / norm, 0f, 1f) : 0f;
    }

    public static float Smoothstep(float edge0, float edge1, float x)
    {
        if (MathF.Abs(edge1 - edge0) < 0.00001f) return x >= edge1 ? 1f : 0f;
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    /// <summary>How far from the middle a bolt is, -1 to 1: straight pieces between random points, and smaller ones on those.</summary>
    private static float ArcPath(float u, int kinks, int octaves, int seed)
    {
        float sum = 0f, amplitude = 0.5f;
        for (int o = 0; o < Math.Min(octaves, 4); o++)
        {
            float x = u * kinks;
            int cell = (int)MathF.Floor(x);
            sum += (Lerp(HashFloat(cell, o, 1, seed), HashFloat(cell + 1, o, 1, seed), x - cell) - 0.5f) * 2f * amplitude;
            amplitude *= 0.45f;
            kinks *= 2;
        }
        return sum * Smoothstep(0f, 0.12f, u) * (1f - Smoothstep(0.88f, 1f, u));
    }

    private static float Bolt(float distance, float width, float strength)
    {
        float d = MathF.Abs(distance) / width;
        return strength * (MathF.Exp(-d * d) + (0.28f * MathF.Exp(-d * 0.22f)));
    }

    /// <summary>Evaluates any of the procedural generators at normalized (u, v) and animation phase t in [0, 1).</summary>
    public static (float Value, float Alpha, Vector3? OverrideRgb) EvaluateGenerator(
        ProceduralGeneratorType type,
        float u,
        float v,
        float scale,
        int octaves,
        float frequency,
        float edgeSoftness,
        float timePhase,
        float evolution,
        bool seamless,
        bool loopTime,
        int seed)
    {
        float timeZ = loopTime ? timePhase * 4f : timePhase * evolution * 2f;
        float cx = (u - 0.5f) * 2f;
        float cy = (v - 0.5f) * 2f;
        float radialDist = MathF.Sqrt((cx * cx) + (cy * cy));

        switch (type)
        {
            case ProceduralGeneratorType.PerlinNoise:
            {
                int p = seamless ? Math.Max(1, (int)MathF.Round(scale)) : 0;
                float n = Perlin3D(u * (seamless ? p : scale), v * (seamless ? p : scale), timeZ, p, p, loopTime ? 4 : 0, seed);
                return (n, n, null);
            }
            case ProceduralGeneratorType.SimplexNoise:
            {
                float n = Simplex2D(u, v, scale, timeZ, seamless, loopTime, seed);
                return (n, n, null);
            }
            case ProceduralGeneratorType.WorleyNoise:
            {
                var (f1, _, _) = Worley(u, v, scale, timePhase * evolution, seamless, loopTime, seed);
                float val = 1f - f1;
                return (val, val, null);
            }
            case ProceduralGeneratorType.FractalNoise:
            {
                float n = Fbm(u, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                return (n, n, null);
            }
            case ProceduralGeneratorType.VoronoiPatterns:
            {
                var (f1, edge, cellId) = Worley(u, v, scale, timePhase * evolution, seamless, loopTime, seed);
                float border = Smoothstep(0.02f, 0.08f + (edgeSoftness * 0.15f), edge);
                float val = (cellId * 0.65f + (1f - f1) * 0.35f) * border;
                return (Math.Clamp(val, 0f, 1f), border, null);
            }
            case ProceduralGeneratorType.Turbulence:
            {
                float n = Turbulence(u, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                return (n, n, null);
            }
            case ProceduralGeneratorType.Smoke:
            {
                float warpX = Fbm(u + 0.13f, v + 0.29f, scale * 0.7f, Math.Max(2, octaves - 1), frequency, timeZ, seamless, loopTime, seed + 19) - 0.5f;
                float warpY = Fbm(u + 0.47f, v + 0.61f, scale * 0.7f, Math.Max(2, octaves - 1), frequency, timeZ, seamless, loopTime, seed + 37) - 0.5f;
                float baseNoise = Fbm(u + (warpX * 0.25f), v + (warpY * 0.25f) + (timePhase * 0.3f), scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float mask = 1f - Smoothstep(Math.Max(0.05f, 1f - edgeSoftness * 1.4f), 1.0f, radialDist);
                float val = Math.Clamp(baseNoise * mask * 1.35f, 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.Clouds:
            {
                float n = Fbm(u, v, scale, octaves, frequency, timeZ * 0.5f, seamless, loopTime, seed);
                float billow = MathF.Pow(Math.Clamp((n - 0.25f) * 1.45f, 0f, 1f), 1.15f);
                float mask = seamless ? 1f : 1f - Smoothstep(1f - edgeSoftness, 1f, radialDist);
                float val = billow * mask;
                return (val, val, null);
            }
            case ProceduralGeneratorType.Flames:
            {
                // Vertical teardrop silhouette warped by upward-scrolling turbulence
                float ny = 1f - v; // 0 at bottom, 1 at top
                float warp = (Fbm(u * 1.1f, v + (timePhase * 1.2f), scale, octaves, frequency, timeZ, false, loopTime, seed) - 0.5f) * 0.45f;
                float widthAtHeight = MathF.Sin(Math.Clamp(ny, 0f, 1f) * MathF.PI) * (1f - (ny * 0.45f)) * 0.85f;
                float dx = MathF.Abs(cx + (warp * (0.3f + ny)));
                float shape = 1f - Smoothstep(Math.Max(0.02f, widthAtHeight * (1f - edgeSoftness)), Math.Max(0.05f, widthAtHeight + 0.15f), dx);
                float verticalFade = Smoothstep(0f, 0.18f, ny) * (1f - Smoothstep(0.65f, 1.0f, ny));
                float detail = 0.65f + (0.55f * Turbulence(u, v + timePhase, scale * 1.3f, octaves, frequency, timeZ, false, loopTime, seed + 53));
                float val = Math.Clamp(shape * verticalFade * detail, 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.RadialGradient:
            {
                float val = Math.Clamp(1f - radialDist, 0f, 1f);
                val = MathF.Pow(val, Math.Max(0.2f, 2f - edgeSoftness));
                return (val, val, null);
            }
            case ProceduralGeneratorType.SoftCircularMask:
            {
                float inner = Math.Clamp(1f - (edgeSoftness * 1.2f), 0f, 0.92f);
                float val = 1f - Smoothstep(inner, 1f, radialDist);
                return (val, val, null);
            }
            case ProceduralGeneratorType.Sparks:
            {
                float core = MathF.Exp(-radialDist * radialDist * (6f + (10f * (1f - edgeSoftness))));
                float angle = MathF.Atan2(cy, cx);
                float rays = MathF.Pow(MathF.Abs(MathF.Cos(angle * Math.Max(2f, MathF.Round(scale)))), 8f) * MathF.Exp(-radialDist * 3.5f);
                float val = Math.Clamp(core + (rays * 0.7f), 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.Streaks:
            {
                // Elongated directional motion streak along U/V
                float across = MathF.Abs(cx) * (2.5f + (scale * 0.5f));
                float along = MathF.Abs(cy);
                float core = MathF.Exp(-across * across * 3.5f) * (1f - Smoothstep(0.65f - (edgeSoftness * 0.3f), 1f, along));
                float noise = 0.75f + (0.25f * Fbm(u * 0.5f, v * 2f, scale, Math.Max(2, octaves - 1), frequency, timeZ, false, loopTime, seed));
                float val = Math.Clamp(core * noise, 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.Rings:
            {
                float ringRadius = 0.65f;
                float thickness = 0.06f + (edgeSoftness * 0.22f);
                float ringDist = MathF.Abs(radialDist - ringRadius);
                float val = 1f - Smoothstep(thickness * 0.3f, thickness, ringDist);
                return (val, val, null);
            }
            case ProceduralGeneratorType.Stars:
            {
                float points = Math.Clamp(MathF.Round(scale), 4f, 12f);
                float angle = MathF.Atan2(cy, cx);
                float starRadius = 0.55f + (0.35f * MathF.Cos(angle * points));
                float val = 1f - Smoothstep(starRadius * (1f - (edgeSoftness * 0.6f)), starRadius + 0.05f, radialDist);
                float centerGlow = MathF.Exp(-radialDist * radialDist * 6f);
                val = Math.Clamp(MathF.Max(val, centerGlow * 0.85f), 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.LeafSilhouette:
            {
                // Pointed botanical leaf with central midrib and side veins
                float y = cy; // -1 bottom stem to +1 tip
                float t = (y + 1f) * 0.5f;
                float halfWidth = MathF.Sin(Math.Clamp(t, 0f, 1f) * MathF.PI) * MathF.Pow(1f - (t * 0.35f), 0.7f) * 0.68f;
                float serration = 0.04f * MathF.Sin(t * 26f) * MathF.Sin(t * MathF.PI);
                float leafMask = 1f - Smoothstep(Math.Max(0.01f, halfWidth + serration - (edgeSoftness * 0.12f)), halfWidth + serration + 0.02f, MathF.Abs(cx));
                float stem = (t < 0.12f && MathF.Abs(cx) < 0.045f) ? 1f : 0f;
                float silhouette = MathF.Max(leafMask * Smoothstep(-0.98f, -0.82f, y) * (1f - Smoothstep(0.85f, 0.99f, y)), stem);
                float midrib = MathF.Exp(-MathF.Abs(cx) * 28f) * 0.25f;
                float veins = MathF.Pow(MathF.Abs(MathF.Sin(((y * 10f) - (MathF.Abs(cx) * 8f)))), 10f) * 0.18f;
                float val = Math.Clamp(silhouette * (0.72f + midrib + veins), 0f, 1f);
                return (val, silhouette, null);
            }
            case ProceduralGeneratorType.PetalSilhouette:
            {
                // Soft curved flower petal wider near tip, tapered at base
                float t = (cy + 1f) * 0.5f;
                float width = MathF.Sin(MathF.Pow(Math.Clamp(t, 0f, 1f), 0.75f) * MathF.PI) * 0.72f;
                float notch = 1f - (0.12f * MathF.Exp(-cx * cx * 24f) * Smoothstep(0.75f, 1f, t));
                float effectiveY = t / Math.Max(0.2f, notch);
                float mask = (1f - Smoothstep(Math.Max(0.01f, width - (edgeSoftness * 0.15f)), width + 0.03f, MathF.Abs(cx)))
                    * Smoothstep(0.02f, 0.15f, effectiveY)
                    * (1f - Smoothstep(0.88f, 1.0f, effectiveY));
                float shade = 0.65f + (0.35f * t);
                return (Math.Clamp(mask * shade, 0f, 1f), mask, null);
            }
            case ProceduralGeneratorType.WaterRipples:
            {
                float waveFreq = Math.Max(3f, scale * 3.5f);
                float wave = 0.5f + (0.5f * MathF.Sin((radialDist * waveFreq * MathF.Tau) - (timePhase * MathF.Tau)));
                float envelope = 1f - Smoothstep(0.15f, 1f, radialDist);
                float val = Math.Clamp(wave * envelope, 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.WaterCaustics:
            {
                var (_, edge1, _) = Worley(u, v, scale, timePhase * evolution, seamless, loopTime, seed);
                var (_, edge2, _) = Worley(u + 0.17f, v + 0.31f, scale * 1.15f, (timePhase * evolution) + 0.35f, seamless, loopTime, seed + 41);
                float c1 = MathF.Pow(1f - Math.Clamp(edge1 * 2.5f, 0f, 1f), 2.5f);
                float c2 = MathF.Pow(1f - Math.Clamp(edge2 * 2.5f, 0f, 1f), 2.5f);
                float val = Math.Clamp((c1 + c2) * 0.75f, 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.Cracks:
            {
                float warp = (Fbm(u, v, scale * 1.5f, Math.Max(2, octaves - 1), frequency, timeZ, seamless, loopTime, seed + 9) - 0.5f) * 0.12f;
                var (_, edge, _) = Worley(u + warp, v - warp, scale, timePhase * evolution * 0.25f, seamless, loopTime, seed);
                float crackWidth = 0.03f + (edgeSoftness * 0.08f);
                float val = 1f - Smoothstep(0f, crackWidth, edge);
                return (val, val, null);
            }
            case ProceduralGeneratorType.DistortionMap:
            {
                float eps = 0.01f;
                float hL = Fbm(u - eps, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float hR = Fbm(u + eps, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float hD = Fbm(u, v - eps, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float hU = Fbm(u, v + eps, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float mask = seamless ? 1f : 1f - Smoothstep(1f - edgeSoftness, 1f, radialDist);
                float dx = Math.Clamp(0.5f + ((hR - hL) * 4f * mask), 0f, 1f);
                float dy = Math.Clamp(0.5f + ((hU - hD) * 4f * mask), 0f, 1f);
                return (0.5f, mask, new Vector3(dx, dy, 0.5f));
            }
            case ProceduralGeneratorType.NormalMap:
            {
                float eps = 0.008f;
                float hL = Fbm(u - eps, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float hR = Fbm(u + eps, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float hD = Fbm(u, v - eps, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float hU = Fbm(u, v + eps, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                Vector3 n = Vector3.Normalize(new Vector3((hL - hR) * 5f, (hD - hU) * 5f, 1f));
                return (0.5f, 1f, new Vector3((n.X * 0.5f) + 0.5f, (n.Y * 0.5f) + 0.5f, (n.Z * 0.5f) + 0.5f));
            }
            case ProceduralGeneratorType.OpacityMask:
            {
                float n = Fbm(u, v, scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float radial = 1f - Smoothstep(Math.Max(0.05f, 0.85f - edgeSoftness), 1f, radialDist);
                float val = Smoothstep(0.25f, 0.75f, n * radial * 1.4f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.ElectricArc:
            {
                // A jagged bolt along U, from the middle of one end to the middle of the other, with a few forks. Scale is the number of kinks
                int kinks = Math.Max(3, (int)MathF.Round(scale * 2f));
                float width = 0.012f + (edgeSoftness * 0.03f);
                // A beam is much longer than it's wide. Without this, its steep pieces would be thinner
                float slope = (ArcPath(u + 0.004f, kinks, octaves, seed) - ArcPath(u - 0.004f, kinks, octaves, seed)) / 0.008f * 0.16f;
                float val = Bolt(cy - ArcPath(u, kinks, octaves, seed), width * MathF.Sqrt(1f + (slope * slope)), 1f);
                for (int fork = 0; fork < 3; fork++)
                {
                    float start = 0.12f + (0.26f * (fork + HashFloat(fork, 3, 0, seed)));
                    float length = 0.16f + (0.16f * HashFloat(fork, 5, 0, seed));
                    float t = (u - start) / length;
                    if (t is <= 0f or >= 1f) continue;
                    float side = HashFloat(fork, 7, 0, seed) < 0.5f ? -1f : 1f;
                    float path = ArcPath(start, kinks, octaves, seed) + (side * t * 0.45f) + (ArcPath(u, kinks * 2, octaves, seed + 31 + fork) * t * 0.5f);
                    val += Bolt(cy - path, width * 0.7f, 0.6f * (1f - t));
                }
                val = Math.Clamp(val * (1f - Smoothstep(0.8f, 1f, MathF.Abs(cy))), 0f, 1f);
                return (val, val, null);
            }
            case ProceduralGeneratorType.EnergyBeam:
            {
                // An even beam along U that repeats, with a hot core and a soft glow that energy flows through
                float across = MathF.Abs(cy);
                int p = Math.Max(1, (int)MathF.Round(scale));
                float flow = Perlin3D(u * p, v * 2f, timeZ, p, 0, loopTime ? 4 : 0, seed);
                float core = 1f - Smoothstep(0.08f, 0.14f + (edgeSoftness * 0.3f), across);
                float glow = MathF.Exp(-across * across * 7f) * (0.25f + (0.4f * flow));
                float val = Math.Clamp((core * 0.85f) + glow, 0f, 1f) * (1f - Smoothstep(0.7f, 1f, across));
                return (val, val, null);
            }
            case ProceduralGeneratorType.AnimatedFlipbook:
            default:
            {
                // Animated evolving smoke/fire cloud
                float n = Fbm(u, v + (timePhase * 0.5f), scale, octaves, frequency, timeZ, seamless, loopTime, seed);
                float radial = 1f - Smoothstep(Math.Max(0.05f, 0.9f - edgeSoftness), 1f, radialDist);
                float val = Math.Clamp(n * radial * 1.4f, 0f, 1f);
                return (val, val, null);
            }
        }
    }
}
