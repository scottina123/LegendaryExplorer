using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>Root-bone path and facing yaw of a clip in Unreal local space (x forward, y right, yaw clockwise), sampled evenly over its length.</summary>
sealed class RootCurve
{
    public float Length; public float[] T; public float[] X, Y, Yaw;
    public Vector2 At(float t)
    {
        if (T == null || T.Length == 0) return Vector2.Zero;
        if (t <= T[0]) return new(X[0], Y[0]);
        for (int i = 1; i < T.Length; i++)
            if (t <= T[i]) { float a = (t - T[i - 1]) / Math.Max(1e-5f, T[i] - T[i - 1]); return Vector2.Lerp(new(X[i - 1], Y[i - 1]), new(X[i], Y[i]), a); }
        return new(X[^1], Y[^1]);
    }
    public float YawAt(float t)
    {
        if (T == null || T.Length == 0 || Yaw == null || Yaw.Length != T.Length) return 0;
        if (t <= T[0]) return Yaw[0];
        for (int i = 1; i < T.Length; i++)
            if (t <= T[i])
            {
                float a = (t - T[i - 1]) / Math.Max(1e-5f, T[i] - T[i - 1]);
                return MathX.Wrap(Yaw[i - 1] + MathX.Wrap(Yaw[i] - Yaw[i - 1]) * a);
            }
        return Yaw[^1];
    }
    public float Drift { get { var p0 = At(0); float m = 0; for (int i = 0; i < T.Length; i++) m = MathF.Max(m, Vector2.Distance(new(X[i], Y[i]), p0)); return m; } }
}

/// <summary>Every AnimSequence in the game (from the corpus animation index) and cached root motion.</summary>
static class Clips
{
    sealed record Entry(string Path, string File, float Length, string PkgSet, string Sequence);
    static Dictionary<string, List<Entry>> index;
    static Dictionary<string, List<Entry>> bySeq;
    static Dictionary<string, RootCurve> roots;
    static bool rootsDirty;
    static Dictionary<string, List<string>> bonesByName;
    static bool coreBonesLoaded;
    static string RootCachePath => System.IO.Path.Combine(Env.DataDir, "rootmotion_v4.json");

    /// <summary>
    /// Resolves real bone names for an AnimSequence even when its m_pBioAnimSetData is an Import (common in _LOC_INT
    /// packages where BioAnimSetData lives in the sibling non-LOC package or SFXGame/Startup/BioP_Global).
    /// </summary>
    public static List<string> ResolveBones(ExportEntry ex, AnimSequence seq)
    {
        if (seq.Bones != null && seq.Bones.Count > 0 && seq.Bones[0] != "???")
        {
            bonesByName ??= new(StringComparer.OrdinalIgnoreCase);
            if (ex.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.ResolveToEntry(ex.FileRef) is { } e0)
            {
                bonesByName[e0.InstancedFullPath] = seq.Bones;
                bonesByName[e0.ObjectName.Instanced] = seq.Bones;
            }
            return seq.Bones;
        }

        bonesByName ??= new(StringComparer.OrdinalIgnoreCase);
        var bsdEntry = ex.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.ResolveToEntry(ex.FileRef);
        string full = bsdEntry?.InstancedFullPath ?? "";
        string name = bsdEntry?.ObjectName.Instanced ?? "";

        bool TryHit(out List<string> hit)
        {
            if ((!string.IsNullOrEmpty(full) && bonesByName.TryGetValue(full, out hit) && hit.Count == seq.RawAnimationData.Count)
                || (!string.IsNullOrEmpty(name) && bonesByName.TryGetValue(name, out hit) && hit.Count == seq.RawAnimationData.Count))
                return true;
            hit = null;
            return false;
        }

        if (TryHit(out var found)) return found;

        void ScanPackage(string pkgPath)
        {
            if (string.IsNullOrEmpty(pkgPath) || !File.Exists(pkgPath)) return;
            try
            {
                using var pkg = Env.Open(pkgPath);
                foreach (var e in pkg.Exports.Where(e => e.ClassName == "BioAnimSetData"))
                {
                    var list = e.GetProperty<ArrayProperty<NameProperty>>("TrackBoneNames")?.Select(np => np.Value.Instanced).ToList();
                    if (list == null || list.Count == 0) continue;
                    bonesByName[e.InstancedFullPath] = list;
                    bonesByName[e.ObjectName.Instanced] = list;
                }
            }
            catch { }
        }

        // 1. Check the sibling non-LOC package first (e.g. BioA_Foo_LOC_INT.pcc -> BioA_Foo.pcc).
        string srcPath = ex.FileRef.FilePath;
        if (!string.IsNullOrEmpty(srcPath) && srcPath.Contains("_LOC_", StringComparison.OrdinalIgnoreCase))
        {
            int idx = srcPath.IndexOf("_LOC_", StringComparison.OrdinalIgnoreCase);
            string nonLoc = srcPath[..idx] + Path.GetExtension(srcPath);
            ScanPackage(nonLoc);
            if (TryHit(out found)) return found;
        }

        // 2. Load core base-game BioAnimSetData tables once (SFXGame, Startup, BioP_Global, Normandy, Marine/Liara).
        if (!coreBonesLoaded)
        {
            coreBonesLoaded = true;
            foreach (var core in new[] { "SFXGame", "Startup", "BioP_Global", "BioD_Nor", "BioD_Nor_100Cabin", "BioH_Marine_00", "BioH_Liara_00", "BioH_Garrus_00", "BioH_Ashley_00", "BioH_Kaidan_00" })
            {
                try { ScanPackage(Env.ResolvePackage(core)); } catch { }
            }
            if (TryHit(out found)) return found;
        }

        // 3. Fallback: match any cached BioAnimSetData of the same skeleton family (HMM/HMF) with identical track count.
        string prefix = name.StartsWith("HMF_", StringComparison.OrdinalIgnoreCase) ? "HMF_" : name.StartsWith("HMM_", StringComparison.OrdinalIgnoreCase) ? "HMM_" : "";
        if (!string.IsNullOrEmpty(prefix))
        {
            foreach (var kv in bonesByName)
                if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Value.Count == seq.RawAnimationData.Count)
                    return kv.Value;
        }
        return seq.Bones;
    }

    static void EnsureIndex()
    {
        if (index != null) return;
        index = new(StringComparer.OrdinalIgnoreCase);
        bySeq = new(StringComparer.OrdinalIgnoreCase);
        string path = System.IO.Path.Combine(Env.CorpusDir, "animations.jsonl");
        if (!File.Exists(path)) return;
        foreach (var r in Json.Lines(path))
        {
            string p = r.S("path");
            string name = p[(p.LastIndexOf('.') + 1)..];
            string pkgSet = r.S("set") ?? "";
            string seq = r.S("sequence") ?? "";
            var entry = new Entry(p, r.S("file"), r.F("length"), pkgSet, seq);
            if (!index.TryGetValue(name, out var list)) index[name] = list = new();
            list.Add(entry);
            if (!string.IsNullOrEmpty(seq))
            {
                if (!bySeq.TryGetValue(seq, out var sl)) bySeq[seq] = sl = new();
                sl.Add(entry);
            }
        }
    }

    static Dictionary<string, List<Entry>> Index { get { EnsureIndex(); return index; } }

    /// <summary>Matches an animation package name (e.g. BIOG_HMM_DP_A) to a set prefix (e.g. HMM_DP_StandingDefault -> HMM_DP).</summary>
    static bool PkgMatchesSet(string pkgSet, string set)
    {
        var parts = set.Split('_');
        if (parts.Length < 2) return true;
        string prefix = parts[0] + "_" + parts[1];
        return pkgSet.Contains(prefix, StringComparison.OrdinalIgnoreCase);
    }

    static List<Entry> Lookup(string set, string anim)
    {
        EnsureIndex();
        if (index.TryGetValue(ObjectName(set, anim), out var exact)) return exact;
        if (bySeq.TryGetValue(anim, out var byS))
        {
            var matched = byS.Where(e => PkgMatchesSet(e.PkgSet, set)).ToList();
            if (matched.Count > 0) return matched;
        }
        return null;
    }

    public static string ObjectName(string set, string anim) => $"{set}_{anim}";
    public static bool Exists(string set, string anim) => Lookup(set, anim) != null;
    public static float Length(string set, string anim) => Lookup(set, anim) is { Count: > 0 } l ? l[0].Length : float.NaN;

    /// <summary>All indexed clips whose object name contains the text (for locomotion search).</summary>
    public static IEnumerable<string> Search(Func<string, bool> predicate) => Index.Keys.Where(predicate);

    /// <summary>Searches the full game animation index by keyword, optional skeleton prefix, and minimum length.</summary>
    public static List<object> SearchCatalog(string query, string skeleton = null, float minLength = 0, int limit = 50)
    {
        EnsureIndex();
        var terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var results = new List<object>();
        foreach (var (objName, list) in index.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var e = list[0];
            if (e.Length < minLength) continue;
            if (!string.IsNullOrEmpty(skeleton) && !objName.Contains(skeleton, StringComparison.OrdinalIgnoreCase) && !e.PkgSet.Contains(skeleton, StringComparison.OrdinalIgnoreCase)) continue;
            string hay = $"{objName} {e.Sequence} {e.PkgSet} {e.Path}";
            if (terms.Any(t => !hay.Contains(t, StringComparison.OrdinalIgnoreCase))) continue;
            string set = !string.IsNullOrEmpty(e.Sequence) && objName.EndsWith("_" + e.Sequence, StringComparison.OrdinalIgnoreCase)
                ? objName[..^(e.Sequence.Length + 1)]
                : e.PkgSet;
            results.Add(new { set, anim = string.IsNullOrEmpty(e.Sequence) ? objName : e.Sequence, objectName = objName, length = MathF.Round(e.Length, 2), file = e.File });
            if (results.Count >= Math.Clamp(limit, 1, 200)) break;
        }
        return results;
    }

    /// <summary>The clip's export: from the given package when it is already there, else from the first game package holding it (dispose Owner).</summary>
    public static (ExportEntry Src, IMEPackage Owner) Find(IMEPackage pcc, string set, string anim)
    {
        string name = ObjectName(set, anim);
        var local = pcc?.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence"
            && (e.ObjectName.Instanced.Equals(name, StringComparison.OrdinalIgnoreCase)
                || (e.GetProperty<NameProperty>("SequenceName")?.Value.Instanced.Equals(anim, StringComparison.OrdinalIgnoreCase) == true
                    && PkgMatchesSet(e.ParentInstancedFullPath, set))));
        if (local != null) return (local, null);
        var hits = Lookup(set, anim) ?? throw new InvalidOperationException($"{name} is not in the animation index");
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
            var bones = ResolveBones(src, seq);
            float len = src.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
            int root = bones.IndexOf("Root"), pelvis = bones.FindIndex(b => b.Equals("Pelvis", StringComparison.OrdinalIgnoreCase) || b.Equals("Hips", StringComparison.OrdinalIgnoreCase));
            var rows = new List<object>();
            if (root >= 0)
            {
                var pos = seq.RawAnimationData[root].Positions; var rot = seq.RawAnimationData[root].Rotations;
                var pp = pelvis >= 0 ? seq.RawAnimationData[pelvis].Positions : null;
                for (float t = 0; t <= len + 1e-3f; t += step)
                {
                    int Frame(int n) => n <= 1 ? 0 : Math.Min(n - 1, (int)MathF.Round(t / MathF.Max(1e-4f, len) * (n - 1)));
                    var p = pos[Frame(pos.Count)]; var q = rot[Frame(rot.Count)];
                    float yaw = -MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z)) * 180 / MathF.PI;
                    var pv = pp == null ? Vector3.Zero : pp[Frame(pp.Count)];
                    rows.Add(new { t = MathF.Round(t, 2), x = MathF.Round(p.X, 1), y = MathF.Round(p.Y, 1), z = MathF.Round(p.Z, 1), yaw = MathF.Round(yaw, 1),
                        pelvis = pp == null ? null : new[] { MathF.Round(pv.X, 1), MathF.Round(pv.Y, 1), MathF.Round(pv.Z, 1) } });
                }
            }
            return new { set, anim, length = len, bones = bones.Take(6).ToList(), pelvisBone = pelvis >= 0 ? bones[pelvis] : null, hasRoot = root >= 0, frames = root >= 0 ? seq.RawAnimationData[root].Positions.Count : 0, rows };
        }
        finally { owner?.Dispose(); }
    }

    public static RootCurve FromExport(ExportEntry ex)
    {
        var seq = ObjectBinary.From<AnimSequence>(ex);
        seq.DecompressAnimationData();
        var bones = ResolveBones(ex, seq);
        float len = ex.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
        int root = bones.IndexOf("Root");
        if (root < 0) return new RootCurve { Length = len, T = [0], X = [0], Y = [0], Yaw = [0] }; // upper-body clip: cannot move the character
        var pos = seq.RawAnimationData[root].Positions.ToList();
        var rot = seq.RawAnimationData[root].Rotations.ToList();
        // Some clips store a reference-pose first frame at the origin and jump to the real start on frame 1.
        if (pos.Count > 2)
        {
            float d01 = Vector3.Distance(pos[0], pos[1]), d12 = Vector3.Distance(pos[1], pos[2]);
            if (d01 > 30 && d12 < 15)
            {
                pos[0] = pos[1];
                if (rot.Count > 1) rot[0] = rot[1];
            }
        }
        int n = Math.Min(pos.Count, 60);
        var c = new RootCurve { Length = len, T = new float[n], X = new float[n], Y = new float[n], Yaw = new float[n] };
        for (int i = 0; i < n; i++)
        {
            int src = n == 1 ? 0 : (int)MathF.Round(i * (pos.Count - 1) / (float)(n - 1));
            int rsrc = rot.Count == 0 ? 0 : (n == 1 ? 0 : Math.Min(rot.Count - 1, (int)MathF.Round(i * (rot.Count - 1) / (float)(n - 1))));
            c.T[i] = n == 1 ? 0 : i * len / (n - 1);
            // UE3 AnimSequence Root bone positions are already in Unreal left-handed local space (+X forward, +Y right, +Z up),
            // whereas UE3 bone quaternions are conjugate/right-handed relative to Unreal world yaw (+Yaw clockwise / X toward Y).
            c.X[i] = MathF.Round(pos[src].X, 2); c.Y[i] = MathF.Round(pos[src].Y, 2);
            if (rot.Count > 0)
            {
                var q = rot[rsrc];
                float yaw = -MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z)) * MathX.Deg;
                c.Yaw[i] = MathF.Round(MathX.Wrap(yaw), 1);
            }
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
