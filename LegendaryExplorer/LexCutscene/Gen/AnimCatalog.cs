using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Measured bone-level kinematics and BioWare corpus usage for an AnimSequence. Inspired by CutsceneProvider's
/// dual-layer asset metadata so the planner and AI directors select animations from real motion instead of filenames.
/// </summary>
sealed class AnimMeta
{
    public string Set, Anim;
    public float Length;
    // Root motion (Unreal local space: X forward, Y right, Yaw clockwise deg)
    public float Drift, EndDisp, StartYaw, EndYaw, YawSweep;
    // Head & neck motion (degrees relative to rest/frame 0)
    public float HeadPitchRange, HeadYawRange, HeadRollRange, HeadLookDown;
    public int NodCycles, ShakeCycles, Reversals;
    public float PeakHeadSpeed, PeakPitch, PeakYaw, PeakRoll, EndPitch, EndYawDelta, EndRoll;
    // Upper-body & arm motion (degrees of joint rotation over clip)
    public float LeftArmDeg, RightArmDeg, ArmEnergy, TorsoSwayDeg;
    public bool TwoHanded, HighArm, IsInPlace;
    public List<string> Tags = new();
    // BioWare corpus usage (merged from StyleModel.Performance.Clips)
    public int CorpusCount, CorpusSpeaker, CorpusListener;
    public float CorpusWeight = 0.65f, CorpusBlendIn = 0.16f, CorpusBlendOut = 0.30f;
    public List<string> TopMoods = new();
}

/// <summary>Compact pose snapshot at one moment in a clip (degrees from frame 0) for fast 3D skeletal previews.</summary>
sealed class PoseSample
{
    public float RootYaw;
    public float HeadPitch, HeadYaw, HeadRoll;
    public float TorsoPitch, TorsoYaw;
    public float LeftArmRaise, LeftArmOut, LeftElbowBend;
    public float RightArmRaise, RightArmOut, RightElbowBend;
    public float WalkPhase;
}

/// <summary>
/// Builds, caches, and queries kinematic + BioWare corpus metadata for LE3 AnimSequences.
/// </summary>
static class AnimCatalog
{
    static Dictionary<string, AnimMeta> cache;
    static bool dirty;
    static readonly Dictionary<string, (float Length, PoseSample[] Frames)> poseCache = new(StringComparer.OrdinalIgnoreCase);

    static string CachePath => Path.Combine(Env.DataDir, "anim_catalog_v5.json");

    static void EnsureLoaded()
    {
        if (cache != null) return;
        cache = File.Exists(CachePath)
            ? new Dictionary<string, AnimMeta>(Json.ReadFile<Dictionary<string, AnimMeta>>(CachePath) ?? new(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, AnimMeta>(StringComparer.OrdinalIgnoreCase);
    }

    public static void Save()
    {
        if (!dirty || cache == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
        File.WriteAllText(CachePath, Json.Write(cache, indented: false));
        dirty = false;
    }

    public static AnimMeta Get(string set, string anim, StyleModel style = null)
    {
        if (string.IsNullOrEmpty(set) || string.IsNullOrEmpty(anim)) return null;
        EnsureLoaded();
        string key = set + "." + anim;
        if (cache.TryGetValue(key, out var meta)) return meta;
        try
        {
            var (src, owner) = Clips.Find(null, set, anim);
            try { meta = Analyze(src, set, anim, style); }
            finally { owner?.Dispose(); }
        }
        catch { meta = null; }
        cache[key] = meta;
        dirty = true;
        return meta;
    }

    /// <summary>Builds the catalog across all BioWare corpus clips plus curated standing/locomotion sets.</summary>
    public static object Build(Action<string> log, int maxClips = 350)
    {
        Env.InitLib();
        EnsureLoaded();
        StyleModel style = null;
        try { style = StyleModel.Load(); } catch { }

        var targets = new List<(string Set, string Anim, int Priority)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string s, string a, int prio)
        {
            if (string.IsNullOrEmpty(s) || string.IsNullOrEmpty(a)) return;
            if (seen.Add(s + "." + a)) targets.Add((s, a, prio));
        }

        // 1. All BioWare corpus-used HMM/HMF clips ordered by corpus frequency (highest value first).
        if (style?.Performance?.Clips != null)
        {
            foreach (var (k, u) in style.Performance.Clips.OrderByDescending(x => x.Value.Count))
            {
                if (u.Count < 3) continue;
                int dot = k.IndexOf('.');
                if (dot <= 0) continue;
                string set = k[..dot], anim = k[(dot + 1)..];
                if (!set.StartsWith("HMM_", StringComparison.OrdinalIgnoreCase) && !set.StartsWith("HMF_", StringComparison.OrdinalIgnoreCase)) continue;
                Add(set, anim, u.Count + 1000);
            }
        }
        // 2. Curated standing dialogue & turn sets so even rare AssetDatabase gems are indexed.
        foreach (var set in new[] { "HMM_DL_StandingDefault", "HMM_DL_Gestures", "HMM_DL_HeadGesture", "HMM_DL_Shrug", "HMM_DL_PoseBreaker", "HMM_AM_Talk", "HMM_AM_Towny", "HMM_AM_PistolWeightShift", "HMM_DL_Turns" })
        {
            foreach (var obj in Clips.Search(nm => nm.StartsWith(set + "_", StringComparison.OrdinalIgnoreCase)))
                Add(set, obj[(set.Length + 1)..], 10);
        }

        int analyzed = 0, skipped = 0, failed = 0;
        foreach (var (set, anim, _) in targets.OrderByDescending(x => x.Priority).Take(maxClips))
        {
            string key = set + "." + anim;
            if (cache.TryGetValue(key, out var existing) && existing != null) { MergeCorpus(existing, style); skipped++; continue; }
            if (!Clips.Exists(set, anim)) continue;
            try
            {
                var (src, owner) = Clips.Find(null, set, anim);
                try { cache[key] = Analyze(src, set, anim, style); analyzed++; dirty = true; }
                finally { owner?.Dispose(); }
            }
            catch { failed++; }
            if (analyzed % 40 == 0 && analyzed > 0) log($"anim-catalog: analyzed {analyzed} clips...");
        }
        Save();
        return new { path = CachePath, total = cache.Values.Count(v => v != null), analyzed, cached = skipped, failed };
    }

    public static List<AnimMeta> Query(string tag = null, string mood = null, string role = null, float? maxArmEnergy = null, float? minArmEnergy = null, bool noNod = false, bool inPlaceOnly = true, int limit = 30, string description = null)
    {
        EnsureLoaded();
        if (!string.IsNullOrWhiteSpace(description) && cache.Count<25) Build(Console.Error.WriteLine,220);
        IEnumerable<AnimMeta> q = cache.Values.Where(v => v != null);
        if (inPlaceOnly) q = q.Where(v => v.IsInPlace);
        if (!string.IsNullOrEmpty(tag)) q = q.Where(v => v.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(mood)) q = q.Where(v => v.TopMoods.Contains(mood, StringComparer.OrdinalIgnoreCase));
        if (string.Equals(role, "speaker", StringComparison.OrdinalIgnoreCase)) q = q.Where(v => v.CorpusSpeaker >= v.CorpusListener);
        if (string.Equals(role, "listener", StringComparison.OrdinalIgnoreCase)) q = q.Where(v => v.CorpusListener > 0 || v.Tags.Contains("body_shift") || v.Tags.Contains("head_tilt"));
        if (maxArmEnergy is { } hi) q = q.Where(v => v.ArmEnergy <= hi);
        if (minArmEnergy is { } lo) q = q.Where(v => v.ArmEnergy >= lo);
        if (noNod) q = q.Where(v => v.NodCycles == 0 && !v.Tags.Contains("head_nod") && !v.Anim.Contains("Nod", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(description))
            return q.Select(v => (Clip:v, Rank:Acting.Score(v,description))).Where(x=>x.Rank>0)
                .OrderByDescending(x=>x.Rank).ThenByDescending(x=>x.Clip.CorpusCount).Take(Math.Clamp(limit,1,100)).Select(x=>x.Clip).ToList();
        return q.OrderByDescending(v => v.CorpusCount).ThenBy(v => v.ArmEnergy).Take(Math.Clamp(limit, 1, 100)).ToList();
    }

    static AnimMeta Analyze(ExportEntry ex, string set, string anim, StyleModel style)
    {
        var seq = ObjectBinary.From<AnimSequence>(ex);
        seq.DecompressAnimationData();
        var bones = Clips.ResolveBones(ex, seq);
        float len = ex.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
        var m = new AnimMeta { Set = set, Anim = anim, Length = MathF.Round(len, 2) };

        int Bone(params string[] names)
        {
            foreach (var n in names)
            {
                int i = bones.FindIndex(b => b.Equals(n, StringComparison.OrdinalIgnoreCase));
                if (i >= 0 && i < seq.RawAnimationData.Count) return i;
            }
            return -1;
        }

        // 1. Root motion
        int root = Bone("Root");
        if (root >= 0 && seq.RawAnimationData[root].Positions.Count > 0)
        {
            var pos = seq.RawAnimationData[root].Positions;
            var rot = seq.RawAnimationData[root].Rotations;
            int startIdx = pos.Count > 2 && Vector3.Distance(pos[0], pos[1]) > 30 && Vector3.Distance(pos[1], pos[2]) < 15 ? 1 : 0;
            var p0 = pos[startIdx];
            float drift = 0;
            for (int i = startIdx; i < pos.Count; i++)
                drift = MathF.Max(drift, MathF.Sqrt((pos[i].X - p0.X) * (pos[i].X - p0.X) + (pos[i].Y - p0.Y) * (pos[i].Y - p0.Y)));
            var pe = pos[^1];
            m.Drift = MathF.Round(drift, 1);
            m.EndDisp = MathF.Round(MathF.Sqrt((pe.X - p0.X) * (pe.X - p0.X) + (pe.Y - p0.Y) * (pe.Y - p0.Y)), 1);
            if (rot.Count > startIdx)
            {
                float y0 = QuatYaw(rot[startIdx]), yEnd = QuatYaw(rot[^1]);
                m.StartYaw = MathF.Round(y0, 1);
                m.EndYaw = MathF.Round(yEnd, 1);
                float sweep = 0;
                for (int i = startIdx + 1; i < rot.Count; i++)
                    sweep += MathX.Wrap(QuatYaw(rot[i]) - QuatYaw(rot[i - 1]));
                m.YawSweep = MathF.Round(sweep, 1);
            }
        }
        m.IsInPlace = m.Drift < 18f && MathF.Abs(m.YawSweep) < 35f;

        // 2. Head & Neck kinematics (relative to frame 0)
        int[] headBones = [Bone("Head"), Bone("Neck1"), Bone("Neck")];
        var activeHead = headBones.Where(i => i >= 0 && seq.RawAnimationData[i].Rotations.Count > 1).ToList();
        if (activeHead.Count > 0)
        {
            int samples = Math.Clamp(seq.NumFrames, 3, 600);
            var pitches = new float[samples]; var yaws = new float[samples]; var rolls = new float[samples];
            for (int s = 0; s < samples; s++)
            {
                float u = s / (float)(samples - 1);
                float dp = 0, dy = 0, dr = 0;
                foreach (int bi in activeHead)
                {
                    var rs = seq.RawAnimationData[bi].Rotations;
                    int idx = Math.Min(rs.Count - 1, (int)MathF.Round(u * (rs.Count - 1)));
                    var rel = Quaternion.Normalize(Quaternion.Inverse(rs[0]) * rs[idx]);
                    // ME3 HMM/HMF Head & Neck local bone frame (3ds Max Biped):
                    // X (roll) = side-to-side head tilt, Y (pitch) = head shake left/right, Z (yaw) = head nod up/down.
                    var (r, p, y) = QuatEulerDeg(rel);
                    dp += y; dy += p; dr += r;
                }
                pitches[s] = dp; yaws[s] = dy; rolls[s] = dr;
            }
            m.HeadPitchRange = MathF.Round(pitches.Max() - pitches.Min(), 1);
            m.HeadYawRange = MathF.Round(yaws.Max() - yaws.Min(), 1);
            m.HeadRollRange = MathF.Round(rolls.Max() - rolls.Min(), 1);
            m.HeadLookDown = MathF.Round(MathF.Max(0, -pitches.Min()), 1);
            Acting.Measure(m, pitches, yaws, rolls);
            m.NodCycles = CountOscillations(pitches, 6f);
            m.ShakeCycles = CountOscillations(yaws, 8f);
        }

        // 3. Arm & Torso kinematics (total angular excursion from rest/frame 0)
        float JointRange(int bi)
        {
            if (bi < 0) return 0;
            var rs = seq.RawAnimationData[bi].Rotations;
            if (rs.Count <= 1) return 0;
            Quaternion q0 = rs[0];
            float maxDeg = 0;
            for (int i = 1; i < rs.Count; i++)
            {
                float dot = Math.Clamp(MathF.Abs(Quaternion.Dot(q0, rs[i])), 0f, 1f);
                float deg = 2f * MathF.Acos(dot) * MathX.Deg;
                if (deg > maxDeg) maxDeg = deg;
            }
            return maxDeg;
        }

        float lSh = JointRange(Bone("LeftShoulder")), lEl = JointRange(Bone("LeftElbow")), lWr = JointRange(Bone("LeftWrist"));
        float rSh = JointRange(Bone("RightShoulder")), rEl = JointRange(Bone("RightElbow")), rWr = JointRange(Bone("RightWrist"));
        m.LeftArmDeg = MathF.Round(lSh + 0.65f * lEl + 0.25f * lWr, 1);
        m.RightArmDeg = MathF.Round(rSh + 0.65f * rEl + 0.25f * rWr, 1);
        float maxArm = MathF.Max(m.LeftArmDeg, m.RightArmDeg);
        float sumArm = m.LeftArmDeg + m.RightArmDeg;
        m.ArmEnergy = MathF.Round(Math.Clamp(maxArm * 0.65f + sumArm * 0.20f, 0f, 100f), 1);
        m.TwoHanded = m.LeftArmDeg >= 24f && m.RightArmDeg >= 24f;
        m.HighArm = MathF.Max(lSh, rSh) >= 42f;
        m.TorsoSwayDeg = MathF.Round(JointRange(Bone("Chest")) + JointRange(Bone("Chest1")) + JointRange(Bone("Chest2")) + JointRange(Bone("LowerBack")), 1);

        // 4. Semantic kinematic tags (purely from measured motion!)
        if (m.Drift >= 40f) m.Tags.Add("walk");
        if (MathF.Abs(m.YawSweep) >= 135f) m.Tags.Add("turn_180");
        else if (MathF.Abs(m.YawSweep) >= 70f) m.Tags.Add("turn_90");
        else if (MathF.Abs(m.YawSweep) >= 35f) m.Tags.Add("turn_45");

        if (m.IsInPlace)
        {
            if (m.ArmEnergy < 12f && m.TorsoSwayDeg < 9f) m.Tags.Add("head_only");
            bool isLookDown = anim.Contains("LookDown", StringComparison.OrdinalIgnoreCase) || anim.Contains("Eyes_Down", StringComparison.OrdinalIgnoreCase);
            bool isLaugh = anim.Contains("Chuckle", StringComparison.OrdinalIgnoreCase) || anim.Contains("Laugh", StringComparison.OrdinalIgnoreCase);
            bool isShakeName = anim.Contains("Shake", StringComparison.OrdinalIgnoreCase);
            if (!isLookDown && !isLaugh && m.NodCycles >= 1 && m.HeadPitchRange >= 11f && m.HeadPitchRange >= m.HeadYawRange * 0.95f) m.Tags.Add("head_nod");
            // Require >= 2 horizontal oscillation cycles (or explicit Shake name) for head_shake so single conversational
            // head turns/glances (e.g. DL_Head_08, AM_Listening1, DL_2Arm_06) are not falsely flagged as head shakes.
            if ((m.ShakeCycles >= 2 || (isShakeName && m.ShakeCycles >= 1)) && m.HeadYawRange >= 12f && m.HeadYawRange > m.HeadPitchRange) m.Tags.Add("head_shake");
            if (m.HeadRollRange >= 7f && !m.Tags.Contains("head_nod") && !m.Tags.Contains("head_shake")) m.Tags.Add("head_tilt");
            if ((isLookDown || m.HeadLookDown >= 8f) && !m.Tags.Contains("head_nod")) m.Tags.Add("look_down");
            if (m.ArmEnergy is >= 12f and < 36f) m.Tags.Add("subtle_hand");
            else if (m.ArmEnergy is >= 36f and < 65f) m.Tags.Add("expressive_arm");
            else if (m.ArmEnergy >= 65f) m.Tags.Add("broad_arm");
            if (m.TwoHanded) m.Tags.Add("two_arm");
            if (m.HighArm) m.Tags.Add("high_arm");
            if (m.TorsoSwayDeg >= 9f && m.ArmEnergy < 36f) m.Tags.Add("body_shift");
        }

        MergeCorpus(m, style);
        return m;
    }

    static void MergeCorpus(AnimMeta m, StyleModel style)
    {
        if (style?.Performance?.Clips == null) return;
        if (!style.Performance.Clips.TryGetValue(m.Set + "." + m.Anim, out var u)) return;
        m.CorpusCount = u.Count;
        m.CorpusSpeaker = u.Speaker;
        m.CorpusListener = u.Listener;
        m.CorpusWeight = MathF.Round(Math.Clamp(u.Weight > 0 ? u.Weight : 0.65f, 0.25f, 1.0f), 2);
        m.CorpusBlendIn = MathF.Round(Math.Clamp(u.BlendIn > 0 ? u.BlendIn : 0.16f, 0.08f, 0.40f), 2);
        m.CorpusBlendOut = MathF.Round(Math.Clamp(u.BlendOut > 0 ? u.BlendOut : 0.30f, 0.15f, 0.50f), 2);
        m.TopMoods = u.Moods.OrderByDescending(kv => kv.Value).Take(3).Select(kv => kv.Key).ToList();
    }

    /// <summary>Samples a compact skeletal pose at time t for 3D preview rendering (cached per clip).</summary>
    public static PoseSample SamplePose(string set, string anim, float t)
    {
        if (string.IsNullOrEmpty(set) || string.IsNullOrEmpty(anim)) return null;
        string key = set + "." + anim;
        if (!poseCache.TryGetValue(key, out var rec))
        {
            rec = LoadPoseTrack(set, anim);
            poseCache[key] = rec;
        }
        if (rec.Frames == null || rec.Frames.Length == 0) return null;
        float u = rec.Length > 1e-4f ? Math.Clamp(t / rec.Length, 0f, 1f) : 0f;
        int idx = Math.Min(rec.Frames.Length - 1, (int)MathF.Round(u * (rec.Frames.Length - 1)));
        return rec.Frames[idx];
    }

    static (float Length, PoseSample[] Frames) LoadPoseTrack(string set, string anim)
    {
        try
        {
            var (src, owner) = Clips.Find(null, set, anim);
            try
            {
                var seq = ObjectBinary.From<AnimSequence>(src);
                seq.DecompressAnimationData();
                var bones = Clips.ResolveBones(src, seq);
                float len = src.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0;
                int Bone(string name) { int i = bones.FindIndex(b => b.Equals(name, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i < seq.RawAnimationData.Count ? i : -1; }
                int root = Bone("Root"), head = Bone("Head"), neck = Bone("Neck"), chest = Bone("Chest1");
                int lSh = Bone("LeftShoulder"), lEl = Bone("LeftElbow"), rSh = Bone("RightShoulder"), rEl = Bone("RightElbow");
                const int N = 24;
                var frames = new PoseSample[N];
                (float r, float p, float y) RelEuler(int bi, float u)
                {
                    if (bi < 0) return (0, 0, 0);
                    var rs = seq.RawAnimationData[bi].Rotations;
                    if (rs.Count <= 1) return (0, 0, 0);
                    int idx = Math.Min(rs.Count - 1, (int)MathF.Round(u * (rs.Count - 1)));
                    return QuatEulerDeg(Quaternion.Normalize(Quaternion.Inverse(rs[0]) * rs[idx]));
                }
                for (int s = 0; s < N; s++)
                {
                    float u = s / (float)(N - 1);
                    var ps = new PoseSample();
                    if (root >= 0 && seq.RawAnimationData[root].Rotations.Count > 0)
                    {
                        var rs = seq.RawAnimationData[root].Rotations;
                        int idx = Math.Min(rs.Count - 1, (int)MathF.Round(u * (rs.Count - 1)));
                        ps.RootYaw = QuatYaw(rs[idx]);
                    }
                    var (hr, hp, hy) = RelEuler(head, u);
                    var (nr, np2, ny) = RelEuler(neck, u);
                    ps.HeadPitch = hy + ny; ps.HeadYaw = hp + np2; ps.HeadRoll = hr + nr;
                    var (_, cp, cy) = RelEuler(chest, u);
                    ps.TorsoPitch = cp; ps.TorsoYaw = cy;
                    var (lr, lp, ly) = RelEuler(lSh, u);
                    var (_, lep, _) = RelEuler(lEl, u);
                    ps.LeftArmRaise = Math.Clamp(MathF.Abs(lp) + MathF.Abs(lr) * 0.5f, 0, 95);
                    ps.LeftArmOut = Math.Clamp(ly, -60, 60);
                    ps.LeftElbowBend = Math.Clamp(MathF.Abs(lep), 0, 110);
                    var (rr, rp, ry) = RelEuler(rSh, u);
                    var (_, rep, _) = RelEuler(rEl, u);
                    ps.RightArmRaise = Math.Clamp(MathF.Abs(rp) + MathF.Abs(rr) * 0.5f, 0, 95);
                    ps.RightArmOut = Math.Clamp(ry, -60, 60);
                    ps.RightElbowBend = Math.Clamp(MathF.Abs(rep), 0, 110);
                    ps.WalkPhase = u * MathF.PI * 4f;
                    frames[s] = ps;
                }
                return (len, frames);
            }
            finally { owner?.Dispose(); }
        }
        catch { return (0, []); }
    }

    static float QuatYaw(Quaternion q) => MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z)) * MathX.Deg;

    static (float Roll, float Pitch, float Yaw) QuatEulerDeg(Quaternion q)
    {
        float sinr = 2 * (q.W * q.X + q.Y * q.Z), cosr = 1 - 2 * (q.X * q.X + q.Y * q.Y);
        float roll = MathF.Atan2(sinr, cosr) * MathX.Deg;
        float sinp = Math.Clamp(2 * (q.W * q.Y - q.Z * q.X), -1f, 1f);
        float pitch = MathF.Asin(sinp) * MathX.Deg;
        float siny = 2 * (q.W * q.Z + q.X * q.Y), cosy = 1 - 2 * (q.Y * q.Y + q.Z * q.Z);
        float yaw = MathF.Atan2(siny, cosy) * MathX.Deg;
        return (roll, pitch, yaw);
    }

    static int CountOscillations(float[] vals, float thresh)
    {
        int dir = 0, flips = 0; float ext = vals[0];
        for (int i = 1; i < vals.Length; i++)
        {
            float v = vals[i];
            if (dir == 0)
            {
                if (v - ext >= thresh) { dir = 1; ext = v; }
                else if (ext - v >= thresh) { dir = -1; ext = v; }
            }
            else if (dir == 1)
            {
                if (v > ext) ext = v;
                else if (ext - v >= thresh) { dir = -1; ext = v; flips++; }
            }
            else
            {
                if (v < ext) ext = v;
                else if (v - ext >= thresh) { dir = 1; ext = v; flips++; }
            }
        }
        return (flips + 1) / 2;
    }
}
