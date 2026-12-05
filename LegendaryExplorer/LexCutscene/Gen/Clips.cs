using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>Root-bone path of a clip in its own space (x forward, y right), sampled evenly over its length.</summary>
sealed class RootCurve
{
    public float Length; public float[] T; public float[] X, Y;
    public Vector2 At(float t)
    {
        if (T.Length == 0) return Vector2.Zero;
        if (t <= T[0]) return new(X[0], Y[0]);
        for (int i = 1; i < T.Length; i++)
            if (t <= T[i]) { float a = (t - T[i - 1]) / Math.Max(1e-5f, T[i] - T[i - 1]); return Vector2.Lerp(new(X[i - 1], Y[i - 1]), new(X[i], Y[i]), a); }
        return new(X[^1], Y[^1]);
    }
    public float Drift { get { var p0 = At(0); float m = 0; for (int i = 0; i < T.Length; i++) m = MathF.Max(m, Vector2.Distance(new(X[i], Y[i]), p0)); return m; } }
}

/// <summary>Every AnimSequence in the game (from the corpus animation index) and cached root motion.</summary>
static class Clips
{
    sealed record Entry(string Path, string File, float Length);
    static Dictionary<string, List<Entry>> index;
    static Dictionary<string, RootCurve> roots;
    static bool rootsDirty;
    static string RootCachePath => System.IO.Path.Combine(Env.DataDir, "rootmotion.json");

    static Dictionary<string, List<Entry>> Index
    {
        get
        {
            if (index != null) return index;
            index = new(StringComparer.OrdinalIgnoreCase);
            string path = System.IO.Path.Combine(Env.CorpusDir, "animations.jsonl");
            if (!File.Exists(path)) return index;
            foreach (var r in Json.Lines(path))
            {
                string p = r.S("path");
                string name = p[(p.LastIndexOf('.') + 1)..];
                if (!index.TryGetValue(name, out var list)) index[name] = list = new();
                list.Add(new Entry(p, r.S("file"), r.F("length")));
            }
            return index;
        }
    }

    public static string ObjectName(string set, string anim) => $"{set}_{anim}";
    public static bool Exists(string set, string anim) => Index.ContainsKey(ObjectName(set, anim));
    public static float Length(string set, string anim) => Index.TryGetValue(ObjectName(set, anim), out var l) ? l[0].Length : float.NaN;

    /// <summary>All indexed clips whose object name contains the text (for locomotion search).</summary>
    public static IEnumerable<string> Search(Func<string, bool> predicate) => Index.Keys.Where(predicate);

    /// <summary>The clip's export: from the given package when it is already there, else from the first game package holding it (dispose Owner).</summary>
    public static (ExportEntry Src, IMEPackage Owner) Find(IMEPackage pcc, string set, string anim)
    {
        string name = ObjectName(set, anim);
        var local = pcc?.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (local != null) return (local, null);
        if (!Index.TryGetValue(name, out var hits)) throw new InvalidOperationException($"{name} is not in the animation index");
        foreach (var hit in hits)
        {
            if (!Env.GameFiles.TryGetValue(hit.File, out var paths)) continue;
            foreach (var path in paths.OrderBy(p => p.Contains(@"\DLC_MOD_", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            {
                var cand = Env.Open(path);
                var src = cand.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.InstancedFullPath.Equals(hit.Path, StringComparison.OrdinalIgnoreCase));
                if (src != null) return (src, cand);
                cand.Dispose();
            }
        }
        throw new InvalidOperationException($"{name} not found in the game files");
    }

    public static RootCurve Root(string set, string anim)
    {
        LoadRoots();
        string key = ObjectName(set, anim);
        if (roots.TryGetValue(key, out var c)) return c;
        try
        {
            var (src, owner) = Find(null, set, anim);
            try { c = FromExport(src); } finally { owner?.Dispose(); }
        }
        catch { c = null; }
        roots[key] = c;
        rootsDirty = true;
        return c;
    }

    /// <summary>Root path, yaw and pelvis height of a clip sampled every step seconds (for planning walks and turns).</summary>
    public static object Describe(string set, string anim, float step)
    {
        var (src, owner) = Find(null, set, anim);
        try
        {
            var seq = ObjectBinary.From<AnimSequence>(src);
            seq.DecompressAnimationData();
            float len = src.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
            int root = seq.Bones.IndexOf("Root"), pelvis = seq.Bones.FindIndex(b => b.Equals("Pelvis", StringComparison.OrdinalIgnoreCase) || b.Equals("Hips", StringComparison.OrdinalIgnoreCase));
            var rows = new List<object>();
            if (root >= 0)
            {
                var pos = seq.RawAnimationData[root].Positions; var rot = seq.RawAnimationData[root].Rotations;
                var pp = pelvis >= 0 ? seq.RawAnimationData[pelvis].Positions : null;
                for (float t = 0; t <= len + 1e-3f; t += step)
                {
                    int Frame(int n) => n <= 1 ? 0 : Math.Min(n - 1, (int)MathF.Round(t / MathF.Max(1e-4f, len) * (n - 1)));
                    var p = pos[Frame(pos.Count)]; var q = rot[Frame(rot.Count)];
                    float yaw = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z)) * 180 / MathF.PI;
                    var pv = pp == null ? Vector3.Zero : pp[Frame(pp.Count)];
                    rows.Add(new { t = MathF.Round(t, 2), x = MathF.Round(p.X, 1), y = MathF.Round(p.Y, 1), z = MathF.Round(p.Z, 1), yaw = MathF.Round(yaw, 1),
                        pelvis = pp == null ? null : new[] { MathF.Round(pv.X, 1), MathF.Round(pv.Y, 1), MathF.Round(pv.Z, 1) } });
                }
            }
            return new { set, anim, length = len, bones = seq.Bones.Take(6).ToList(), pelvisBone = pelvis >= 0 ? seq.Bones[pelvis] : null, hasRoot = root >= 0, frames = root >= 0 ? seq.RawAnimationData[root].Positions.Count : 0, rows };
        }
        finally { owner?.Dispose(); }
    }

    public static RootCurve FromExport(ExportEntry ex)
    {
        var seq = ObjectBinary.From<AnimSequence>(ex);
        seq.DecompressAnimationData();
        float len = ex.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
        int root = seq.Bones.IndexOf("Root");
        if (root < 0) return new RootCurve { Length = len, T = [0], X = [0], Y = [0] }; // upper-body clip: cannot move the character
        var pos = seq.RawAnimationData[root].Positions.ToList();
        // Some clips store a reference-pose first frame at the origin and jump to the real start on frame 1.
        if (pos.Count > 2)
        {
            float d01 = Vector3.Distance(pos[0], pos[1]), d12 = Vector3.Distance(pos[1], pos[2]);
            if (d01 > 30 && d12 < 15) pos[0] = pos[1];
        }
        int n = Math.Min(pos.Count, 60);
        var c = new RootCurve { Length = len, T = new float[n], X = new float[n], Y = new float[n] };
        for (int i = 0; i < n; i++)
        {
            int src = n == 1 ? 0 : (int)MathF.Round(i * (pos.Count - 1) / (float)(n - 1));
            c.T[i] = n == 1 ? 0 : i * len / (n - 1);
            c.X[i] = MathF.Round(pos[src].X, 2); c.Y[i] = MathF.Round(pos[src].Y, 2);
        }
        return c;
    }

    static void LoadRoots()
    {
        if (roots != null) return;
        roots = File.Exists(RootCachePath) ? Json.ReadFile<Dictionary<string, RootCurve>>(RootCachePath) ?? new() : new();
        roots = new Dictionary<string, RootCurve>(roots, StringComparer.OrdinalIgnoreCase);
    }

    public static void SaveRoots()
    {
        if (!rootsDirty || roots == null) return;
        File.WriteAllText(RootCachePath, Json.Write(roots, indented: false));
        rootsDirty = false;
    }
}
