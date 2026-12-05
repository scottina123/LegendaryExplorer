using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LexCutscene.Util;

/// <summary>
/// Unreal conventions: X forward, Y right, Z up, centimetres. Yaw in degrees turns X towards Y.
/// Rotations in move tracks are (X roll, Y pitch, Z yaw) in degrees; pitch up is positive.
/// </summary>
static class MathX
{
    public const float Deg = 180f / MathF.PI, Rad = MathF.PI / 180f;

    public static float Wrap(float d) { d %= 360f; if (d > 180) d -= 360; if (d < -180) d += 360; return d; }
    public static Vector3 Flat(Vector3 v) => new(v.X, v.Y, 0);
    public static float FlatDist(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y));
    public static Vector3 Dir(float yawDeg) => new(MathF.Cos(yawDeg * Rad), MathF.Sin(yawDeg * Rad), 0);
    public static float YawOf(Vector3 d) => MathF.Atan2(d.Y, d.X) * Deg;

    /// <summary>Local [forward, right, up] offset in a frame turned by yaw, to world.</summary>
    public static Vector3 Local(Vector3 local, float yawDeg)
    {
        float c = MathF.Cos(yawDeg * Rad), s = MathF.Sin(yawDeg * Rad);
        return new Vector3(local.X * c - local.Y * s, local.X * s + local.Y * c, local.Z);
    }

    /// <summary>World offset to local [forward, right, up] in a frame turned by yaw.</summary>
    public static Vector3 ToLocal(Vector3 world, float yawDeg) => Local(world, -yawDeg);

    /// <summary>(roll 0, pitch, yaw) looking from 'from' at 'to'.</summary>
    public static Vector3 LookRot(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        return new Vector3(0, MathF.Atan2(d.Z, MathF.Sqrt(d.X * d.X + d.Y * d.Y)) * Deg, MathF.Atan2(d.Y, d.X) * Deg);
    }

    public static Vector3 Forward(float pitchDeg, float yawDeg)
    {
        float cp = MathF.Cos(pitchDeg * Rad);
        return new Vector3(cp * MathF.Cos(yawDeg * Rad), cp * MathF.Sin(yawDeg * Rad), MathF.Sin(pitchDeg * Rad));
    }

    /// <summary>
    /// Projects a world point into normalised screen space for a camera (pitch, yaw, horizontal FOV, 16:9).
    /// Returns (x, y) with (0,0) at the centre, x right, y up, edges at ±1; null if behind the camera.
    /// </summary>
    public static Vector2? Project(Vector3 cam, float pitch, float yaw, float hfov, Vector3 p)
    {
        Vector3 f = Forward(pitch, yaw);
        // Cross(Z, X) = +Y: the camera's right in Unreal axes (yaw 0 looks down +X with +Y on the right).
        Vector3 r = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, f));
        if (float.IsNaN(r.X)) r = Vector3.UnitY;
        Vector3 u = Vector3.Cross(f, r); // X cross Y = +Z
        Vector3 d = p - cam;
        float z = Vector3.Dot(d, f);
        if (z < 1) return null;
        float th = MathF.Tan(hfov * Rad / 2), tv = th * 9f / 16f;
        return new Vector2(Vector3.Dot(d, r) / (z * th), Vector3.Dot(d, u) / (z * tv));
    }

    /// <summary>Vertical frame height (cm) at distance for a horizontal FOV at 16:9.</summary>
    public static float FrameHeight(float hfov, float distance) => 2 * distance * MathF.Tan(hfov * Rad / 2) * 9f / 16f;

    public static float HfovForFrameHeight(float frameHeight, float distance) =>
        2 * MathF.Atan(frameHeight / (2 * distance) * 16f / 9f) * Deg;

    public static float SegmentPointDistance(Vector3 a, Vector3 b, Vector3 p, out float t)
    {
        Vector3 ab = b - a;
        t = Math.Clamp(Vector3.Dot(p - a, ab) / Math.Max(1e-6f, ab.LengthSquared()), 0, 1);
        return Vector3.Distance(a + ab * t, p);
    }

    public static float Lerp(float a, float b, float t) => a + (b - a) * t;
    public static float SmoothStep(float t) => t * t * (3 - 2 * t);

    public static float Percentile(IReadOnlyList<float> sorted, float p)
    {
        if (sorted.Count == 0) return float.NaN;
        float idx = p * (sorted.Count - 1);
        int lo = (int)MathF.Floor(idx), hi = Math.Min(sorted.Count - 1, lo + 1);
        return Lerp(sorted[lo], sorted[hi], idx - lo);
    }

    public static Vector3 V(JsonNode n) => n is JsonArray a && a.Count >= 3 ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : Vector3.Zero;
    public static float[] A(Vector3 v) => [MathF.Round(v.X, 2), MathF.Round(v.Y, 2), MathF.Round(v.Z, 2)];
}

/// <summary>Deterministic RNG (xorshift) so a seed reproduces a plan exactly.</summary>
sealed class Rng(ulong seed)
{
    ulong s = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
    public ulong Next() { s ^= s << 13; s ^= s >> 7; s ^= s << 17; return s; }
    public float Float() => (Next() >> 40) / (float)(1UL << 24);
    public float Range(float a, float b) => a + (b - a) * Float();
    public int Int(int n) => n <= 0 ? 0 : (int)(Next() % (ulong)n);
    public T Pick<T>(IReadOnlyList<T> list) => list[Int(list.Count)];
    public bool Chance(float p) => Float() < p;
    public float Gauss() { float u = Math.Max(1e-6f, Float()), v = Float(); return MathF.Sqrt(-2 * MathF.Log(u)) * MathF.Cos(2 * MathF.PI * v); }

    /// <summary>Index drawn in proportion to weights.</summary>
    public int Weighted(IReadOnlyList<float> w)
    {
        float total = 0; foreach (var x in w) total += Math.Max(0, x);
        if (total <= 0) return Int(w.Count);
        float r = Float() * total;
        for (int i = 0; i < w.Count; i++) { r -= Math.Max(0, w[i]); if (r <= 0) return i; }
        return w.Count - 1;
    }

    public static ulong Hash(string s) { ulong h = 1469598103934665603UL; foreach (char c in s) { h ^= c; h *= 1099511628211UL; } return h; }
}

static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IncludeFields = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    public static readonly JsonSerializerOptions Compact = new(Options) { WriteIndented = false };

    public static string Write<T>(T value, bool indented = true) => JsonSerializer.Serialize(value, indented ? Options : Compact);
    public static T Read<T>(string text) => JsonSerializer.Deserialize<T>(text, Options);
    public static T ReadFile<T>(string path) => Read<T>(File.ReadAllText(path));
    public static void WriteFile<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.WriteAllText(path, Write(value));
    }

    public static IEnumerable<JsonNode> Lines(string path)
    {
        foreach (var line in File.ReadLines(path))
            if (!string.IsNullOrWhiteSpace(line))
                yield return JsonNode.Parse(line);
    }

    public static float F(this JsonNode n, string key, float fallback = 0) =>
        n?[key] is JsonValue v && v.TryGetValue(out double d) ? (float)d : fallback;
    public static string S(this JsonNode n, string key) => n?[key] is JsonValue v && v.TryGetValue(out string s) ? s : null;
    public static bool B(this JsonNode n, string key) => n?[key] is JsonValue v && v.TryGetValue(out bool b) && b;
}
