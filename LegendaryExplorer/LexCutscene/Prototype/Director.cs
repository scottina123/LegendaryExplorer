using System.Numerics;
using System.Text.Json;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

/// <summary>
/// Re-directs norhen_james_rom_d_dlg after R0 (v2): James walks up to Shepard, they talk face to face at intimate
/// distance, walk together to the aquarium, and play the rest beside the glass. Cameras favour shots holding both of
/// them, always move a little, and are validated against the cabin geometry. Acting layers several blended gestures.
/// </summary>
static class Director
{
    // ---------- Scene layout (cabin lower floor z=901; pawn origin = floor + 88) ----------
    const float PawnZ = 989f;
    const float PlayerEye = 72, JamesEye = 80;
    const float Intimate = 85f;                       // face to face spacing (close, not touching)
    const float ApproachDistance = 170f;              // how far James walks up to Shepard in E44
    static Vector3 ShepA = new(-120, 3436, 991);  // the hack's E44 spot for Shepard: its R55 walk starts here
    const float ShepYawA = 145f, JamesYawA = -35f; // face to face along the hack's E44 facing (-215)
    const string WalkLinePrefix = "You know... I used to think getting close"; // R55, where the hack moved them
    static readonly Vector3 HackSpot = new(-196.5f, 3269f, PawnZ);                // hack's E65/R69 spot by the aquarium
    static readonly Vector3 HackKissShep = new(-198, 3219, 990), HackKissJames = new(-195, 3319, 985);

    static string CabinPath = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame\CookedPCConsole\BioA_Nor_100Cabin.pcc";
    static string WalkAnimPackage = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame\CookedPCConsole\BioA_Cat002_050Shuttle_LOC_INT.pcc";

    static Geometry geo;
    static Dictionary<string, HashSet<string>> available;
    static readonly HashSet<string> droppedGestures = new();

    /// <summary>Imports BIOG_HMM_DP_A.HMM_DP_WalktoNode_WalktoNode_Forward and lists it in KIS_DYN_HMM_DP_WalktoNode.</summary>
    static void EnsureWalkClip(IMEPackage pcc)
    {
        var set = pcc.Exports.First(e => e.ClassName == "BioDynamicAnimSet" && e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced == "HMM_DP_WalktoNode");
        var seqs = set.GetProperty<ArrayProperty<ObjectProperty>>("Sequences");
        if (seqs.Any(o => o.ResolveToEntry(pcc)?.ObjectName.Instanced.EndsWith("WalktoNode_Forward") == true)) return;
        using var src = MEPackageHandler.OpenMEPackage(WalkAnimPackage, forceLoadFromDisk: true);
        var srcSeq = src.Exports.First(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == "HMM_DP_WalktoNode_WalktoNode_Forward");
        var destParent = pcc.Exports.FirstOrDefault(e => e.InstancedFullPath == srcSeq.ParentInstancedFullPath)
                         ?? throw new InvalidOperationException("BIOG_HMM_DP_A package not present in destination");
        var issues = EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, srcSeq, pcc, destParent, true,
            new RelinkerOptionsPackage(), out IEntry newSeq);
        foreach (var issue in issues) Console.WriteLine("  import note: " + issue.Message);
        seqs.Add(new ObjectProperty(newSeq));
        set.WriteProperty(seqs);
        Console.WriteLine($"Imported {newSeq.InstancedFullPath} into {set.ObjectName.Instanced}");
    }

    // Candidate clips; only those whose Root bone stays within StationaryLimit cm for the whole clip are used.
    const float StationaryLimit = 4.5f;
    static readonly (string Set, string Anim, string Bank)[] Candidates =
    [
        ("HMM_AM_Talk", "AM_TalkConfident", "body"), ("HMM_AM_Talk", "AM_TalkConfident_Alt01", "body"), ("HMM_AM_Talk", "AM_TalkSpeaking_Alt02", "body"),
        ("HMM_AM_Talk", "AM_TalkGlad_Alt01", "warm"), ("HMM_AM_Talk", "AM_TalkReaction03", "warm"),
        ("HMM_AM_Talk", "AM_TalkSad", "soft"), ("HMM_AM_Talk", "AM_TalkSad_Alt01", "soft"), ("HMM_AM_Talk", "AM_TalkSad_Alt02", "soft"),
        ("HMM_DL_Gestures", "DL_2Arm_6", "hands"), ("HMM_DL_Gestures", "DL_L_Arm_03", "hands"), ("HMM_DL_Gestures", "DL_2Arm_07", "hands"),
        ("HMM_DL_Gestures", "DL_L_Arm_04", "hands"), ("HMM_DL_Gestures", "DL_L_Arm_3", "hands"),
        ("HMM_DL_StandingDefault", "DL_HandSelf", "hands"), ("HMM_DL_StandingDefault", "DL_HandOther", "hands"),
        ("HMM_DL_Shrug", "DL_Shrug01", "light"), ("HMM_DL_Shrug", "DL_Shrug02", "light"), ("HMM_AM_Towny", "AM_Reaction", "light"),
        ("HMM_DL_HeadGesture", "DL_TalkNod_Down", "nod"), ("HMM_DL_HeadGesture", "DL_TalkNod_Up", "nod"),
        ("HMM_DL_StandingDefault", "DL_HeadNod", "nod"), ("HMM_DL_StandingDefault", "DL_StrongNod", "nod"),
        ("HMM_DL_HeadGesture", "DL_HeadTilt_Left", "listen"), ("HMM_DL_HeadGesture", "DL_HeadTilt_Right", "listen"),
        ("HMM_DL_HeadGesture", "DL_Eyes_Down", "listen"), ("HMM_DL_StandingDefault", "DL_LookDown_HeadOnly", "listen"),
        ("HMM_DL_PoseBreaker", "PoseBreaker_Alt01", "shift"), ("HMM_DL_PoseBreaker", "PoseBreaker_Alt05", "shift"),
        ("HMM_AM_PistolWeightShift", "AM_WeightShift01", "shift"), ("HMM_AM_PistolWeightShift", "AM_WeightShift02", "shift"),
    ];
    static readonly Dictionary<string, List<(string, string)>> Banks = new();

    static void EnsureStationaryClips(IMEPackage pcc, string animIndex, bool dry)
    {
        var index = File.ReadLines(animIndex).Select(l => JsonDocument.Parse(l).RootElement)
            .Select(r => (Path: r.GetProperty("path").GetString(), File: r.GetProperty("file").GetString())).ToList();
        var gameDir = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame";
        var files = Directory.EnumerateFiles(gameDir, "*.pcc", SearchOption.AllDirectories).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var report = new List<string>();
        foreach (var (set, anim, bank) in Candidates)
        {
            string objName = $"{set}_{anim}";
            ExportEntry local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == objName);
            float? motion = local != null ? RootMotion(local) : null;
            ExportEntry source = null; IMEPackage srcPcc = null;
            if (local == null)
            {
                // Same-named packages exist in several DLC folders; try every copy of every indexed file until the export is found.
                foreach (var hit in index.Where(r => r.Path.EndsWith("." + objName, StringComparison.OrdinalIgnoreCase) && files.ContainsKey(r.File)))
                {
                    foreach (var path in files[hit.File])
                    {
                        var candidate = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                        var exp = candidate.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.InstancedFullPath.Equals(hit.Path, StringComparison.OrdinalIgnoreCase));
                        if (exp != null) { srcPcc = candidate; source = exp; break; }
                        candidate.Dispose();
                    }
                    if (source != null) break;
                }
                if (source == null) { report.Add($"{set}.{anim}: not found in game"); continue; }
                motion = RootMotion(source);
            }
            if (motion is null || motion > StationaryLimit)
            {
                report.Add($"{set}.{anim}: rejected (root moves {motion?.ToString("0.0") ?? "?"})");
                srcPcc?.Dispose();
                continue;
            }
            bool listed = Has(set, anim);
            if (!listed)
            {
                if (dry) { (available.TryGetValue(set, out var sq) ? sq : available[set] = new(StringComparer.OrdinalIgnoreCase)).Add(anim); report.Add($"{set}.{anim}: would import (root {motion:0.0})"); }
                else if (!AddClipToSet(pcc, set, local ?? source, local == null, report)) { srcPcc?.Dispose(); continue; }
            }
            srcPcc?.Dispose();
            if (!Banks.TryGetValue(bank, out var list)) Banks[bank] = list = new();
            list.Add((set, anim));
        }
        foreach (var r in report) Console.WriteLine("  clip " + r);
        Console.WriteLine("  stationary banks: " + string.Join("; ", Banks.Select(b => $"{b.Key}={b.Value.Count}")));
    }

    static float? RootMotion(ExportEntry seqExport)
    {
        try
        {
            var seq = ObjectBinary.From<AnimSequence>(seqExport);
            seq.DecompressAnimationData();
            int root = seq.Bones.IndexOf("Root");
            if (root < 0) return 0f; // no Root track: an upper-body clip that cannot move the character
            var pos = seq.RawAnimationData[root].Positions;
            var p0 = new Vector2(pos[0].X, pos[0].Y);
            return pos.Max(p => Vector2.Distance(new Vector2(p.X, p.Y), p0));
        }
        catch (Exception e) { Console.WriteLine($"    root scan failed for {seqExport.InstancedFullPath} in {Path.GetFileName(seqExport.FileRef.FilePath)}: {e.GetType().Name} {e.Message}"); return null; }
    }

    static bool AddClipToSet(IMEPackage pcc, string set, ExportEntry seq, bool import, List<string> report)
    {
        IEntry clip = seq;
        if (import)
        {
            var parent = pcc.Exports.FirstOrDefault(e => e.InstancedFullPath == seq.ParentInstancedFullPath);
            if (parent == null) { report.Add($"{set}.{seq.ObjectName}: no {seq.ParentInstancedFullPath} package in destination"); return false; }
            EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, seq, pcc, parent, true, new RelinkerOptionsPackage(), out clip);
        }
        var dyn = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioDynamicAnimSet" && e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced == set);
        if (dyn == null)
        {
            var template = pcc.Exports.First(e => e.ClassName == "BioDynamicAnimSet");
            dyn = EntryCloner.CloneEntry(template);
            dyn.ObjectName = new NameReference("KIS_DYN_" + set, 0);
            var props = dyn.GetProperties();
            props.AddOrReplaceProp(new NameProperty(set, "m_nmOrigSetName"));
            props.AddOrReplaceProp(new ArrayProperty<ObjectProperty>("Sequences"));
            if (((ExportEntry)clip).GetProperty<ObjectProperty>("m_pBioAnimSetData") is { } data) props.AddOrReplaceProp(new ObjectProperty(data.Value, "m_pBioAnimSetData"));
            dyn.WriteProperties(props);
            report.Add($"created KIS_DYN_{set}");
        }
        var seqs = dyn.GetProperty<ArrayProperty<ObjectProperty>>("Sequences");
        seqs.Add(new ObjectProperty(clip));
        dyn.WriteProperty(seqs);
        (available.TryGetValue(set, out var sq) ? sq : available[set] = new(StringComparer.OrdinalIgnoreCase)).Add(clip.ObjectName.Instanced[(set.Length + 1)..]);
        report.Add($"{set}.{clip.ObjectName.Instanced[(set.Length + 1)..]}: {(import ? "imported" : "listed")}");
        return true;
    }

    static bool Has(string set, string anim) => available.TryGetValue(set, out var seqs) && seqs.Contains(anim);
    static WalkClip walk;

    // ---------- Walk clip (WalktoNode_Forward root motion) ----------
    sealed class WalkClip
    {
        public float[] T; public Vector2[] Root; // local forward x, right y
        public const float StartOffset = 0.6f;
        public float End;                      // clip time where the root has stopped
        public Vector2 At(float clipTime)
        {
            if (clipTime <= T[0]) return Root[0];
            for (int i = 1; i < T.Length; i++)
                if (clipTime <= T[i]) { float a = (clipTime - T[i - 1]) / (T[i] - T[i - 1]); return Vector2.Lerp(Root[i - 1], Root[i], a); }
            return Root[^1];
        }
        public Vector2 Travel => At(End) - At(StartOffset);
        public Vector2 TravelFrom(float offset) => At(End) - At(offset);
        /// <summary>Clip time to start from so the remaining walk covers <paramref name="distance"/>.</summary>
        public float OffsetForDistance(float distance)
        {
            for (float t = 0; t < End; t += 0.01f)
                if (TravelFrom(t).Length() <= distance) return t;
            return End - 0.5f;
        }
        public static WalkClip Load(string path)
        {
            using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
            var ex = pcc.Exports.First(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced.EndsWith("WalktoNode_Forward"));
            var seq = ObjectBinary.From<AnimSequence>(ex);
            seq.DecompressAnimationData();
            float len = ex.GetProperty<FloatProperty>("SequenceLength").Value;
            int rootIdx = seq.Bones.IndexOf("Root");
            var pos = seq.RawAnimationData[rootIdx].Positions;
            var clip = new WalkClip { T = new float[pos.Count], Root = new Vector2[pos.Count] };
            for (int i = 0; i < pos.Count; i++) { clip.T[i] = i * len / (pos.Count - 1); clip.Root[i] = new Vector2(pos[i].X, pos[i].Y); }
            var final = clip.Root[^1];
            clip.End = clip.T.First(t => Vector2.Distance(clip.At(t), final) < 1.5f && t > 2);
            return clip;
        }
    }

    // Actor plan for one node: keys (constant unless marked) plus an optional root-motion walk.
    sealed class ActorPlan
    {
        public List<(float T, Vector3 Pos, float Yaw)> Keys = new();
        public List<string> Modes = new();
        public (float Start, float Rate, Vector3 From, float Yaw, float Arrive, float Offset)? Walk;
        public void Add(float t, Vector3 pos, float yaw, string mode = "CIM_Constant") { Keys.Add((t, pos, yaw)); Modes.Add(mode); }
        /// <summary>SetFacing keys: pin the actor to a BioStage mark so the conversation keeps them there between nodes.</summary>
        public List<(float T, string Bone, float Yaw)> Facing = new();
        /// <summary>Walk-in clip authored to finish on the actor origin; when set, Walk.From is only informative.</summary>
        public RootCurve Clip; public string ClipSet, ClipAnim;
        public Vector3 Visual(float t)
        {
            if (Walk is { } cw && Clip != null && t >= cw.Start && t < cw.Arrive)
                return Keys[0].Pos + Local(Clip.At(cw.Offset + (t - cw.Start) * cw.Rate), cw.Yaw);
            if (Walk is { } w && t >= w.Start && t < w.Arrive)
            {
                Vector2 d = walk.At(w.Offset + (t - w.Start) * w.Rate) - walk.At(w.Offset);
                return w.From + Local(d, w.Yaw);
            }
            var k = Keys.Last(k => k.T <= t + 1e-4f || k == Keys[0]);
            return k.Pos;
        }
    }

    static Vector3 Local(Vector2 d, float yawDeg)
    {
        float a = yawDeg * MathF.PI / 180;
        return new Vector3(d.X * MathF.Cos(a) - d.Y * MathF.Sin(a), d.X * MathF.Sin(a) + d.Y * MathF.Cos(a), 0);
    }

    // Layout: first half near Shepard's mark; second half at the hack's spot by the aquarium.
    static Vector3 JamesStart, JamesA, ShepB, JamesB;
    // Unused bones on ST_NorHen_Tali_Relationship1 moved onto our marks (E0/R0 keep using Node1/Node2/Node4).
    static readonly (string Bone, Func<Vector3> Mark)[] StageMarks = [("node6", () => ShepA), ("node5", () => JamesA), ("Node3", () => ShepB), ("node7", () => JamesB)];
    static Vector3 StageOrigin; static float StageYaw;
    static readonly Dictionary<string, float> BoneWorldYaw = new(StringComparer.OrdinalIgnoreCase);
    static string MainPackagePath;
    const string UniqueStageMesh = "ST_NorHen_JamesRomance_mesh";
    static float ApproachOffset;
    static void BuildLayout()
    {
        JamesA = ShepA + Local(new Vector2(Intimate, 0), ShepYawA);
        ApproachOffset = walk.OffsetForDistance(ApproachDistance);
        JamesStart = JamesA - Local(walk.TravelFrom(ApproachOffset), JamesYawA);
        // The hack's E65 placement after its aquarium move (kept exactly as the hack had it).
        ShepB = new Vector3(-189, 3266, 991);
        JamesB = new Vector3(-195, 3320, 991);
    }

    /// <summary>
    /// Root-motion walks keep the actor origin a full stride (At(End)) behind the arrival point while the mesh walks.
    /// Search walk directions/distances so that the origin, the visible start and the path are all on clear floor,
    /// preferring a start close to where the actor already is (any jump happens on a cut).
    /// </summary>
    /// <summary>When set, SolveWalk prefers walk directions close to this yaw (the facing wanted on arrival).</summary>
    static float? SolveFaceYaw;
    static (Vector3 Start, Vector3 Origin, float Offset, float Yaw) SolveWalk(Vector3 target, Vector3 preferredStart, float preferredDistance, float maxCheat, params Vector3[] avoid)
    {
        (Vector3, Vector3, float, float) best = default; float bestCost = float.MaxValue;
        for (float yaw = -180; yaw < 180; yaw += 5)
            foreach (float d in new[] { preferredDistance, preferredDistance * 0.85f, preferredDistance * 1.15f, preferredDistance * 0.7f, preferredDistance * 1.3f })
            {
                if (d < 60 || d > 300) continue;
                float off = walk.OffsetForDistance(d);
                Vector3 start = target - Local(walk.TravelFrom(off), yaw);
                float cheat = Vector3.Distance(Flat(start), Flat(preferredStart));
                if (cheat > maxCheat) continue;
                float cost = cheat + 0.3f * MathF.Abs(d - preferredDistance) + (SolveFaceYaw is { } fy ? 2.5f * MathF.Abs(Wrap(yaw - fy)) : 0);
                if (cost >= bestCost) continue;
                Vector3 origin = start - Local(walk.At(off), yaw);
                if (!ClearCapsule(origin) || !ClearCapsule(start)) continue;
                // Pawn capsules collide: keep this actor's (invisible) origin clear of the other actor.
                if (avoid.Any(a => Vector3.Distance(Flat(origin), Flat(a)) < 75 || Vector3.Distance(Flat(start), Flat(a)) < 60)) continue;
                bool pathOk = true;
                for (float f = 0; f <= 1.001f && pathOk; f += 0.1f) pathOk = ClearCapsule(Vector3.Lerp(start, target, f));
                if (!pathOk) continue;
                best = (start, origin, off, yaw); bestCost = cost;
            }
        if (bestCost == float.MaxValue) throw new InvalidOperationException($"no clear walk to {target}");
        return best;
    }

    /// <summary>Pawn-sized space: floor at the lower-deck height and no geometry within 34 cm from shin to head.</summary>
    static bool ClearCapsule(Vector3 pawn)
    {
        if (geo.Floor(pawn + new Vector3(0, 0, 40)) is not { } f || MathF.Abs(f - (pawn.Z - 88)) > 6) return false;
        foreach (float h in new[] { -60f, 0f, 60f })
            for (int a = 0; a < 360; a += 45)
            {
                var c = pawn + new Vector3(0, 0, h);
                var d = new Vector3(MathF.Cos(a * MathF.PI / 180), MathF.Sin(a * MathF.PI / 180), 0);
                if (geo.Raycast(c, c + d * 34) != null) return false;
            }
        return true;
    }

    /// <summary>Plans a root-motion walk from 'from' to 'to': picks the clip offset for the distance and the facing that lands exactly.</summary>
    static (float Offset, float Yaw) PlanWalk(Vector3 from, Vector3 to)
    {
        Vector3 d = Flat(to - from);
        float offset = walk.OffsetForDistance(d.Length());
        Vector2 tr = walk.TravelFrom(offset);
        float yaw = (MathF.Atan2(d.Y, d.X) - MathF.Atan2(tr.Y, tr.X)) * 180f / MathF.PI;
        return (offset, yaw);
    }

    enum Setup { Two, TwoClose, Ots, OtsTight, Dirty, Single, Ecu, Kiss, ApproachOts, WalkTrack }
    enum Move { Static, Push, Drift, Arc, Rise }
    sealed record Shot(float Start, float End, Setup Setup, bool OnPlayer, Move Move);

    sealed class NodeInfo
    {
        public string Id; public DialogueNodeExtended Node; public ExportEntry Interp; public string Text = "";
        public bool PlayerSpeaks; public float Length; public float VoStart; public int Depth; public string Pred;
        public bool AtAquarium, Walk, Approach, Kiss, KeyActors = true;
        public ActorPlan Shep, James;
        public List<Shot> Shots = new();
        public Vector3 CameraSide;
    }

    static readonly string[] FunctionalClasses =
        ["InterpTrackEvent", "InterpTrackFade", "SFXInterpTrackBlackScreen", "SFXInterpTrackMovieBink", "InterpTrackColorScale"];
    static bool IsFunctional(string cls) => FunctionalClasses.Contains(cls) || cls.Contains("Wwise") || cls.Contains("Sound") || cls.Contains("Foley");

    public static void Run(IMEPackage pcc, ConversationExtended conv, Dictionary<int, ExportEntry> starts, string[] args)
    {
        bool dry = args.Contains("--dry");
        var texts = new Dictionary<string, string>();
        foreach (var line in File.ReadLines(args[3]))
        {
            if (!line.Contains(":" + conv.ConvName + "\"")) continue;
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            texts[r.GetProperty("id").GetString()] = r.TryGetProperty("text", out var t) ? t.GetString() : "";
        }

        walk = WalkClip.Load(WalkAnimPackage);
        AnimIndexPath = Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl");
        CurrentPcc = pcc;
        MainPackagePath = args.FirstOrDefault(a => a.StartsWith("--main="))?.Substring(7)
                          ?? Path.Combine(Path.GetDirectoryName(pcc.FilePath), "BioD_Nor_143RomJames.pcc");
        if (!dry) EnsureWalkClip(pcc);
        available = AnimSets.Read(pcc);
        EnsureStationaryClips(pcc, Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl"), dry);
        if (dry && available.TryGetValue("HMM_DP_WalktoNode", out var wset)) wset.Add("WalktoNode_Forward");
        // Walk-in clips are imported at apply time; count them as available so planning keeps them.
        foreach (var anim in ApproachClips) (available.TryGetValue("HMM_DL_Turns", out var ts) ? ts : available["HMM_DL_Turns"] = new(StringComparer.OrdinalIgnoreCase)).Add(anim);
        geo = Geometry.Load(CabinPath, new Vector3(-180, 3250, 1000), 900);
        BuildLayout();
        Console.WriteLine($"walk clip stops at {walk.End:0.00}s; JamesStart {JamesStart} JamesA {JamesA} ShepA {ShepA} JamesB {JamesB} ShepB {ShepB}");
        foreach (var (name, p) in new[] { ("JamesStart", JamesStart), ("JamesA", JamesA), ("ShepA", ShepA), ("JamesB", JamesB), ("ShepB", ShepB) })
            Console.WriteLine($"  floor under {name}: {geo.Floor(p + new Vector3(0, 0, 60))}  clear: {Clearance(p)}");

        StageMarksSetup(apply: false);

        // ---------- Flow ----------
        var entries = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
        var replies = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList");
        IEnumerable<string> Next(string id)
        {
            int i = int.Parse(id[1..]);
            return id[0] == 'E'
                ? (entries[i].GetProp<ArrayProperty<StructProperty>>("ReplyListNew") ?? new ArrayProperty<StructProperty>("x")).Select(l => "R" + l.GetProp<IntProperty>("nIndex").Value)
                : (replies[i].GetProp<ArrayProperty<IntProperty>>("EntryList") ?? new ArrayProperty<IntProperty>("x")).Select(e => "E" + e.Value);
        }
        var order = new List<NodeInfo>();
        var seen = new HashSet<string> { "E0", "R0" };
        var queue = new Queue<(string, int, string)>(Next("R0").Select(n => (n, 0, "R0")));
        while (queue.Count > 0)
        {
            var (id, depth, pred) = queue.Dequeue();
            if (!seen.Add(id)) continue;
            var node = id[0] == 'E' ? conv.EntryList[int.Parse(id[1..])] : conv.ReplyList[int.Parse(id[1..])];
            var info = new NodeInfo { Id = id, Node = node, Depth = depth, Pred = pred, PlayerSpeaks = id[0] == 'R', Text = texts.GetValueOrDefault(id) ?? "" };
            info.Interp = conv.ParseSingleNodeInterpData(node, starts);
            order.Add(info);
            foreach (var n in Next(id)) queue.Enqueue((n, depth + 1, id));
        }
        foreach (var info in order.Where(o => o.Interp != null))
        {
            info.Length = info.Interp.GetProperty<FloatProperty>("InterpLength")?.Value ?? 0;
            var vo = Groups(info.Interp).Where(g => GroupName(g) == "Conversation").SelectMany(Tracks).FirstOrDefault(t => t.ClassName == "BioEvtSysTrackVOElements");
            info.VoStart = vo?.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.FirstOrDefault()?.GetProp<FloatProperty>("fTime")?.Value ?? 0;
        }
        FillEmptyEntries(pcc, conv, starts, order);
        var directed = order.Where(o => o.Interp != null && o.Length > 0.05f).ToList();
        var walkNode = directed.FirstOrDefault(o => o.Text.Trim().StartsWith(WalkLinePrefix, StringComparison.Ordinal));
        HashSet<string> Reach(string from, string blocked)
        {
            var set = new HashSet<string>(); var q = new Queue<string>(Next(from));
            while (q.Count > 0) { var x = q.Dequeue(); if (x == blocked || !set.Add(x)) continue; foreach (var n in Next(x)) q.Enqueue(n); }
            return set;
        }
        var before = walkNode == null ? new HashSet<string>() : Reach("R0", walkNode.Id);
        var after = walkNode == null ? new HashSet<string>() : Reach(walkNode.Id, null);
        Console.WriteLine($"walk node {walkNode?.Id}; nodes only after it: {after.Count(a => !before.Contains(a))}; reachable both ways: {after.Count(a => before.Contains(a))}");
        int maxDepth = Math.Max(1, order.Max(o => o.Depth));
        var keepOriginal = directed.Where(o => o == walkNode || o.Text.Trim() == "And now?").ToList();
        Console.WriteLine("kept exactly as the hack: " + string.Join(", ", keepOriginal.Select(o => $"{o.Id} \"{o.Text}\"")));
        directed = directed.Except(keepOriginal).ToList();

        // ---------- Blocking per node ----------
        foreach (var info in directed)
        {
            info.Approach = info == directed[0];
            info.Walk = false; // the aquarium move is the hack's own R55, kept verbatim
            info.AtAquarium = walkNode != null && after.Contains(info.Id) && !before.Contains(info.Id);
            info.Kiss = info.Text.Trim() == "Come here.";
            BlockNode(info);
        }

        // Only nodes where the stance changes get actor TrackMoves; holding the same pose every node fights the
        // conversation's own pawn facing and reads as jitter.
        var byId = order.ToDictionary(o => o.Id);
        NodeInfo PrevDirected(NodeInfo n)
        {
            var cur = n.Pred;
            while (cur != null && byId.TryGetValue(cur, out var pn)) { if (pn.Interp != null && pn.Length > 0.05f) return pn; cur = pn.Pred; }
            return null;
        }
        foreach (var info in directed)
        {
            var prevNode = PrevDirected(info);
            // Positions do not persist after a node's matinee ends (actors revert), so every node keys both actors at
            // the same marks the previous node left them on; nothing visibly moves at the cut.
            info.KeyActors = true;
        }

        foreach (var info in directed.Where(i => i.Walk || i.Approach))
        {
            float minD = float.MaxValue, at = 0;
            for (float t = 0; t <= info.Length; t += 0.05f)
            {
                float dd = Vector3.Distance(Flat(info.Shep.Visual(t)), Flat(info.James.Visual(t)));
                if (dd < minD) { minD = dd; at = t; }
            }
            Console.WriteLine($"{info.Id}: closest the two bodies get while moving: {minD:0} cm at {at:0.00}s");
        }

        // ---------- Shots ----------
        var lastShot = new Dictionary<string, Shot>();
        foreach (var info in directed)
        {
            Shot prev = info.Pred != null && lastShot.TryGetValue(info.Pred, out var p) ? p : null;
            PlanShots(info, maxDepth, prev);
            lastShot[info.Id] = info.Shots.Last();
        }
        foreach (var info in order.Where(o => o.Shots.Count == 0 && o.Pred != null && lastShot.ContainsKey(o.Pred))) lastShot[info.Id] = lastShot[info.Pred];

        // Solve cameras now so the plan print shows validation.
        var solved = new Dictionary<NodeInfo, List<SolvedCam>>();
        int fixedCount = 0, failed = 0;
        foreach (var info in directed)
        {
            var cams = info.Shots.Select(s => SolveCamera(info, s)).ToList();
            fixedCount += cams.Count(c => c.Adjusted); failed += cams.Count(c => !c.Valid);
            solved[info] = cams;
            string shots = string.Join(" | ", info.Shots.Zip(cams).Select(z => $"{z.First.Start:0.0}-{z.First.End:0.0} {z.First.Setup}{(z.First.Setup is Setup.Two or Setup.TwoClose or Setup.Kiss or Setup.WalkTrack ? "" : z.First.OnPlayer ? "/Shep" : "/James")} {z.First.Move}{(z.Second.Valid ? (z.Second.Adjusted ? "*" : "") : " !BLOCKED")}"));
            Console.WriteLine($"{info.Id,-4} d{info.Depth,-2} {info.Length,5:0.0}s {(info.AtAquarium ? "AQ" : "  ")} {(info.PlayerSpeaks ? "SHEP " : "JAMES")} {Trim(info.Text, 48),-50} {shots}");
        }
        Console.WriteLine($"cameras adjusted for collisions: {fixedCount}; still blocked: {failed}");
        float worst = float.MaxValue; string worstShot = "";
        foreach (var info in directed)
            for (int i = 0; i < info.Shots.Count; i++)
                foreach (var k in solved[info][i].Keys)
                    for (float t = info.Shots[i].Start; t <= info.Shots[i].End; t += 0.25f)
                    {
                        float dS = Vector3.Distance(k.Pos, Eye(info.Shep.Visual(t), true)), dJ = Vector3.Distance(k.Pos, Eye(info.James.Visual(t), false));
                        if (MathF.Min(dS, dJ) < worst) { worst = MathF.Min(dS, dJ); worstShot = $"{info.Id} shot {i} {info.Shots[i].Setup} (Shep {dS:0}, James {dJ:0})"; }
                    }
        Console.WriteLine($"closest camera-to-head distance: {worst:0} cm at {worstShot}");
        if (dry && walkNode != null) FollowWalkR55(pcc, walkNode.Interp, null, Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl"), true);
        foreach (var info in directed) Gestures(info);
        Console.WriteLine(droppedGestures.Count == 0 ? "all gesture clips are shipped in the package" : "dropped (not shipped): " + string.Join(", ", droppedGestures));
        if (dry) return;

        foreach (var info in directed.Where(i => i.James.Clip != null)) EnsureClipListed(pcc, info.James.ClipSet, info.James.ClipAnim);

        // Capture R69 kiss gestures.
        var kiss = new Dictionary<string, PropertyCollection>();
        var kissNode = directed.FirstOrDefault(o => o.Kiss);
        if (kissNode != null)
            foreach (var g in Groups(kissNode.Interp).Where(g => GroupName(g) is "Player" or "Owner"))
                if (Tracks(g).FirstOrDefault(t => t.ClassName == "BioEvtSysTrackGesture") is { } gt) kiss[GroupName(g)] = gt.GetProperties().DeepClone();

        // Templates (untouched E0 / R0).
        ExportEntry e0 = conv.ParseSingleNodeInterpData(conv.EntryList[0], starts);
        ExportEntry r0 = conv.ParseSingleNodeInterpData(conv.ReplyList[0], starts);
        var e0Groups = Groups(e0); var r0Groups = Groups(r0);
        ExportEntry tCamGroup = e0Groups.First(g => GroupName(g) == "Cam1");
        ExportEntry tMove = Tracks(tCamGroup).First(t => t.ClassName == "InterpTrackMove");
        ExportEntry tFov = Tracks(tCamGroup).First(t => t.ClassName == "InterpTrackFloatProp");
        ExportEntry tDirGroup = r0Groups.First(g => g.ClassName == "InterpGroupDirector");
        ExportEntry tDirector = Tracks(tDirGroup).First(t => t.ClassName == "InterpTrackDirector");
        ExportEntry tDof = Tracks(e0Groups.First(g => g.ClassName == "InterpGroupDirector")).First(t => t.ClassName == "BioEvtSysTrackDOF");
        ExportEntry e0Conv = e0Groups.First(g => GroupName(g) == "Conversation");
        ExportEntry tGesture = Tracks(e0Conv).First(t => t.ClassName == "BioEvtSysTrackGesture");
        ExportEntry tLookAt = Tracks(e0Conv).First(t => t.ClassName == "BioEvtSysTrackLookAt");
        ExportEntry tFacing = Tracks(e0Conv).First(t => t.ClassName == "BioEvtSysTrackSetFacing");
        ExportEntry tLighting = e0Groups.First(g => GroupName(g) == "Lighting");

        var trash = new List<IEntry>();
        foreach (var info in directed)
        {
            ExportEntry interp = info.Interp;
            var groups = Groups(interp);
            var convGroup = groups.FirstOrDefault(g => GroupName(g) == "Conversation");
            if (convGroup == null) { Console.WriteLine($"!! {info.Id}: no Conversation group"); continue; }
            var convKeep = Tracks(convGroup).Where(t => t.ClassName is "BioEvtSysTrackVOElements" or "InterpTrackFaceFX" || IsFunctional(t.ClassName)).ToList();
            trash.AddRange(Tracks(convGroup).Except(convKeep));
            SetTracks(convGroup, convKeep);
            var preserved = new List<ExportEntry>();
            foreach (var g in groups.Where(g => g != convGroup))
            {
                foreach (var t in Tracks(g)) { if (IsFunctional(t.ClassName)) preserved.Add(t); else trash.Add(t); }
                trash.Add(g);
            }

            var newGroups = new List<ExportEntry> { convGroup };
            var (pg, jg) = Gestures(info);
            var playerTracks = info.KeyActors ? new List<ExportEntry> { MakeActorMove(tMove, interp, info.Shep) } : new List<ExportEntry>();
            var ownerTracks = info.KeyActors ? new List<ExportEntry> { MakeActorMove(tMove, interp, info.James) } : new List<ExportEntry>();
            if (info.Kiss && kiss.TryGetValue("Player", out var kp)) playerTracks.Add(CloneWith(tGesture, interp, KissProps(kp, "Player")));
            else playerTracks.Add(MakeGesture(tGesture, interp, "Player", pg, info.Approach || info.Walk));
            if (info.Kiss && kiss.TryGetValue("Owner", out var ko)) ownerTracks.Add(CloneWith(tGesture, interp, KissProps(ko, "hench_marine")));
            else ownerTracks.Add(MakeGesture(tGesture, interp, "hench_marine", jg, info.Approach || info.Walk));
            var facingTracks = new List<ExportEntry>();
            if (info.Shep.Facing.Count > 0) facingTracks.Add(MakeFacing(tFacing, interp, "Player", info.Shep.Facing));
            if (info.James.Facing.Count > 0) facingTracks.Add(MakeFacing(tFacing, interp, "hench_marine", info.James.Facing));
            foreach (var ft in facingTracks) ft.Parent = convGroup;
            SetTracks(convGroup, convKeep.Concat(facingTracks).ToList());
            if (info.Approach)
            {
                // Turn off the look-ats E0/R0 left running: they fight the head gestures and cause jitter.
                playerTracks.Add(MakeLookAtOff(tLookAt, interp, "Player"));
                ownerTracks.Add(MakeLookAtOff(tLookAt, interp, "Owner"));
            }
            newGroups.Add(MakeGroup(tCamGroup, interp, "Player", "Player", playerTracks));
            newGroups.Add(MakeGroup(tCamGroup, interp, "Owner", "Owner", ownerTracks));

            string[] camTags = ["Cam1", "cam2", "Cam3"];
            var cuts = new List<(float, string)>(); var dofKeys = new List<(float, float)>();
            var cams = solved[info];
            for (int i = 0; i < info.Shots.Count; i++)
            {
                var s = info.Shots[i]; var c = cams[i];
                var keys = c.Keys.Select(k => (k.T, k.Pos, LookRot(k.Pos, k.Target))).ToList();
                newGroups.Add(MakeGroup(tCamGroup, interp, camTags[i], camTags[i], [MakeMove(tMove, interp, keys, keys.Count > 1 ? "CIM_CurveAutoClamped" : "CIM_Constant"), MakeFov(tFov, interp, c.Fov)]));
                cuts.Add((s.Start, camTags[i]));
                dofKeys.Add((s.Start, c.FocusDistance));
            }
            newGroups.Add(CloneTreeTo(tLighting, interp));
            var dirGroup = EntryCloner.CloneEntry(tDirGroup, newParentUIndex: interp.UIndex);
            Rename(dirGroup);
            var dirTracks = new List<ExportEntry> { MakeDirector(tDirector, interp, cuts), MakeDof(tDof, interp, dofKeys) };
            foreach (var t in preserved) { t.Parent = dirGroup; dirTracks.Add(t); }
            SetTracks(dirGroup, dirTracks);
            newGroups.Add(dirGroup);
            interp.WriteProperty(new ArrayProperty<ObjectProperty>(newGroups.Select(g => new ObjectProperty(g)).ToList(), "InterpGroups"));
        }

        trash.AddRange(ExtraTrash);
        var trashSet = trash.Distinct().ToHashSet();
        foreach (var info in directed)
        {
            var preload = info.Interp.GetProperty<ArrayProperty<StructProperty>>("m_aBioPreloadData");
            if (preload == null) continue;
            var kept = preload.Where(e => e.GetProp<ObjectProperty>("pObject") is not { } o || o.ResolveToEntry(pcc) is not { } ent || !trashSet.Contains(ent)).ToList();
            if (kept.Count != preload.Count) info.Interp.WriteProperty(new ArrayProperty<StructProperty>(kept, "m_aBioPreloadData"));
        }

        StageMarksSetup(apply: true);
        if (walkNode != null) FollowWalkR55(pcc, walkNode.Interp, tMove, Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl"), false);
        // E65 (kept from the hack) places both by the aquarium but never pins them to the stage, so the reply wheel
        // after it would drop them back to the first-half marks. Pin them to the aquarium bones, on the same spots.
        foreach (var kept in keepOriginal.Where(k => k != walkNode))
        {
            var cg = Groups(kept.Interp).First(g => GroupName(g) == "Conversation");
            var fs = MakeFacing(tFacing, kept.Interp, "Player", new List<(float, string, float)> { (0f, "Node3", 90f) });
            var fj = MakeFacing(tFacing, kept.Interp, "hench_marine", new List<(float, string, float)> { (0f, "node7", 270f) });
            fs.Parent = cg; fj.Parent = cg;
            SetTracks(cg, Tracks(cg).Concat(new[] { fs, fj }).ToList());
            Console.WriteLine($"{kept.Id}: pinned Shepard to Node3 and James to node7 (same spots as its move keys)");
        }

        // Remove every SeqAct_ToggleHidden that targets the player in the conversation's node sequence.
        RemovePlayerHides(pcc, (ExportEntry)conv.Sequence, trashSet);

        EntryPruner.TrashEntries(pcc, trashSet);
        Console.WriteLine($"Trashed {trashSet.Count} exports; directed {directed.Count} nodes.");
        pcc.Save();
        Console.WriteLine("Saved " + pcc.FilePath);
    }

    static readonly List<IEntry> ExtraTrash = new();
    const float EmptyEntryLength = 3f;

    /// <summary>
    /// The hack's wheel entries (E88-E92) have no ExportID, so no matinee runs while the wheel is up and the reply after
    /// each one played without its actors. BioWare always gives these nodes a matinee: clone a directed entry's
    /// event -> SeqAct_Interp -> InterpData -> EndCurrentConvNode chain under a new node ID, strip its line, and let the
    /// director block and shoot it like any other node.
    /// </summary>
    static void FillEmptyEntries(IMEPackage pcc, ConversationExtended conv, Dictionary<int, ExportEntry> starts, List<NodeInfo> order)
    {
        var empties = order.Where(o => o.Interp == null && o.Id[0] == 'E' && o.Id != "E0").ToList();
        if (empties.Count == 0) return;
        var tpl = order.First(o => o.Interp != null && o.Id[0] == 'E' && o.Id != "E0" && o.Length > 1);
        var tplEvent = starts[tpl.Node.NodeProp.GetProp<IntProperty>("nExportID").Value];
        ExportEntry Next(ExportEntry op) => (ExportEntry)op.GetProperty<ArrayProperty<StructProperty>>("OutputLinks")
            .SelectMany(o => o.GetProp<ArrayProperty<StructProperty>>("Links")).First().GetProp<ObjectProperty>("LinkedOp").ResolveToEntry(pcc);
        var tplInterp = Next(tplEvent);
        var tplEnd = Next(tplInterp);
        var seq = (ExportEntry)conv.Sequence;
        var objs = seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
        int nextId = Math.Max(177, starts.Keys.Where(k => k < 100000).Max() + 1);
        var entries = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
        void Relink(ExportEntry e, string arrayName, string innerName, string propName, IEntry from, IEntry to)
        {
            var props = e.GetProperties();
            foreach (var link in props.GetProp<ArrayProperty<StructProperty>>(arrayName) ?? new ArrayProperty<StructProperty>("x"))
            {
                if (innerName == null) continue;
                var inner = link.GetProp<ArrayProperty<StructProperty>>(innerName);
                if (inner != null)
                    foreach (var l in inner) if (l.GetProp<ObjectProperty>(propName) is { } op && op.Value == from.UIndex) op.Value = to.UIndex;
                var vars = link.GetProp<ArrayProperty<ObjectProperty>>(innerName);
                if (vars != null)
                    foreach (var v in vars) if (v.Value == from.UIndex) v.Value = to.UIndex;
            }
            e.WriteProperties(props);
        }
        foreach (var info in empties)
        {
            int id = nextId++;
            var ev = EntryCloner.CloneEntry(tplEvent);
            var act = EntryCloner.CloneEntry(tplInterp);
            var end = EntryCloner.CloneEntry(tplEnd);
            var data = EntryCloner.CloneTree(tplData(tpl));
            ev.WriteProperty(new IntProperty(id, "m_nNodeID"));
            Relink(ev, "OutputLinks", "Links", "LinkedOp", tplInterp, act);
            Relink(act, "OutputLinks", "Links", "LinkedOp", tplEnd, end);
            Relink(act, "VariableLinks", "LinkedVariables", null, tpl.Interp, data);
            var dp = data.GetProperties();
            dp.AddOrReplaceProp(new FloatProperty(EmptyEntryLength, "InterpLength"));
            dp.RemoveNamedProperty("m_aBioPreloadData");
            data.WriteProperties(dp);
            // The template's line must not play here: drop the cloned VO / FaceFX / functional tracks.
            var cg = Groups(data).First(g => GroupName(g) == "Conversation");
            foreach (var t in Tracks(cg)) ExtraTrash.Add(t);
            SetTracks(cg, new List<ExportEntry>());
            objs.Add(new ObjectProperty(ev)); objs.Add(new ObjectProperty(act)); objs.Add(new ObjectProperty(data)); objs.Add(new ObjectProperty(end));
            int idx = int.Parse(info.Id[1..]);
            entries[idx].Properties.AddOrReplaceProp(new IntProperty(id, "nExportID"));
            info.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(id, "nExportID"));
            starts[id] = ev;
            info.Interp = data; info.Length = EmptyEntryLength; info.VoStart = 0;
            Console.WriteLine($"{info.Id}: had no matinee; gave it node ID {id} ({ev.ObjectName.Instanced} -> {act.ObjectName.Instanced} -> {data.ObjectName.Instanced})");
        }
        seq.WriteProperty(objs);
        conv.Export.WriteProperties(conv.BioConvo);
    }
    static ExportEntry tplData(NodeInfo n) => n.Interp;

    static void RemovePlayerHides(IMEPackage pcc, ExportEntry sequence, HashSet<IEntry> trash)
    {
        var hides = pcc.Exports.Where(e => e.ClassName == "SeqAct_ToggleHidden" && e.IsDescendantOf(sequence)).Where(e =>
            KismetHelper.GetVariableLinks(e.GetProperties(), pcc).Any(v => v.LinkedNodes.Any(n => n.ClassName == "SeqVar_Player"))).ToList();
        if (hides.Count == 0) return;
        var hideSet = hides.Select(h => h.UIndex).ToHashSet();
        foreach (var e in pcc.Exports.Where(e => e.IsDescendantOf(sequence) && !hideSet.Contains(e.UIndex)))
        {
            var props = e.GetProperties();
            var outs = props.GetProp<ArrayProperty<StructProperty>>("OutputLinks");
            if (outs == null) continue;
            bool changed = false;
            foreach (var o in outs)
            {
                var links = o.GetProp<ArrayProperty<StructProperty>>("Links");
                if (links == null) continue;
                int before = links.Count;
                var kept = links.Where(l => !hideSet.Contains(l.GetProp<ObjectProperty>("LinkedOp")?.Value ?? 0)).ToList();
                if (kept.Count != before) { o.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(kept, "Links")); changed = true; }
            }
            if (changed) e.WriteProperties(props);
        }
        var objs = sequence.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
        var vars = hides.SelectMany(h => KismetHelper.GetVariableLinks(h.GetProperties(), pcc).SelectMany(v => v.LinkedNodes)).OfType<ExportEntry>().ToList();
        var removeSet = hideSet.Concat(vars.Where(v => v.ClassName == "SeqVar_Player").Select(v => v.UIndex)).ToHashSet();
        sequence.WriteProperty(new ArrayProperty<ObjectProperty>(objs.Where(o => !removeSet.Contains(o.Value)).ToList(), "SequenceObjects"));
        foreach (var h in hides) trash.Add(h);
        foreach (var v in vars.Where(v => v.ClassName == "SeqVar_Player")) trash.Add(v);
        Console.WriteLine($"Removed {hides.Count} player hide actions: {string.Join(", ", hides.Select(h => h.ObjectName.Instanced))}");
    }

    // ---------- Blocking ----------
    /// <summary>Camera side for the first half: perpendicular to the pair, toward the open room (south-west).</summary>
    static Vector3 SideA => Local(new Vector2(0, 1), ShepYawA);
    static float WalkRate(float offset, float available) => Math.Clamp((walk.End - offset) / Math.Max(0.5f, available), 0.85f, 1.3f);

    static void BlockNode(NodeInfo info)
    {
        var shep = new ActorPlan(); var james = new ActorPlan();
        float L = info.Length;
        if (info.Approach)
        {
            // James is already mid-stride when we cut in, and stops in front of Shepard.
            var a = PlanApproach(CurrentPcc, L);
            james.Add(0, JamesA, a.Yaw);
            if (MathF.Abs(a.Yaw - JamesYawA) > 0.5f)
            {
                // The doorway line is a few degrees off his final facing: square up to Shepard once he has stopped.
                james.Add(a.Arrive, JamesA, a.Yaw, "CIM_Linear");
                james.Add(Math.Min(a.Arrive + 0.6f, L - 0.05f), JamesA, JamesYawA);
            }
            james.Walk = (0, a.Rate, a.Start, a.Yaw, a.Arrive, a.Offset);
            james.Clip = a.Clip; james.ClipSet = "HMM_DL_Turns"; james.ClipAnim = a.Anim;
            shep.Add(0, ShepA, ShepYawA);
            shep.Facing.Add((0, "node6", ShepYawA));
            james.Facing.Add((0, "node5", JamesYawA));
            info.CameraSide = SideA;
        }
        else if (info.Walk)
        {
            // The hack's move (R55): both head to the spot by the aquarium; James leads, Shepard follows close behind,
            // then they turn to face each other.
            float cut = Math.Min(1.2f, L * 0.22f);
            var jw = SolveWalk(JamesB, JamesA, Vector3.Distance(Flat(JamesA), Flat(JamesB)), 70);
            var sw = SolveWalk(ShepB, ShepA, Vector3.Distance(Flat(ShepA), Flat(ShepB)), 70, jw.Origin, JamesB);
            float jOff = jw.Offset, jYaw = jw.Yaw, sOff = sw.Offset, sYaw = sw.Yaw;
            Console.WriteLine($"R55 walks: James from {jw.Start} (cheat {Vector3.Distance(Flat(jw.Start), Flat(JamesA)):0}) origin {jw.Origin}; Shepard from {sw.Start} (cheat {Vector3.Distance(Flat(sw.Start), Flat(ShepA)):0}) origin {sw.Origin}");
            float sStart = cut; // both start on the cut so the mid-stride start is hidden by the edit
            float jRate = WalkRate(jOff, L - cut - 0.8f), sRate = WalkRate(sOff, L - sStart - 0.8f);
            float jArrive = cut + (walk.End - jOff) / jRate, sArrive = sStart + (walk.End - sOff) / sRate;
            james.Add(0, JamesA, 0); james.Add(cut, jw.Origin, jYaw);
            james.Add(jArrive, JamesB, jYaw, "CIM_Linear"); james.Add(jArrive + 0.6f, JamesB, 270);
            james.Walk = (cut, jRate, jw.Start, jYaw, jArrive, jOff);
            shep.Add(0, ShepA, 180); shep.Add(cut, sw.Origin, sYaw);
            shep.Add(sArrive, ShepB, sYaw, "CIM_Linear"); shep.Add(sArrive + 0.6f, ShepB, 90);
            shep.Walk = (sStart, sRate, sw.Start, sYaw, sArrive, sOff);
            james.Facing.Add((jArrive + 0.6f, "node7", 270));
            shep.Facing.Add((sArrive + 0.6f, "Node3", 90));
            info.CameraSide = new Vector3(0, -1, 0);
        }
        else if (info.AtAquarium)
        {
            if (info.Kiss) { james.Add(0, HackKissJames, 270); shep.Add(0, HackKissShep, 90); } // hack's exact kiss placement
            else
            {
                james.Add(0, JamesB, 270); shep.Add(0, ShepB, 90);
                james.Facing.Add((0, "node7", 270)); shep.Facing.Add((0, "Node3", 90));
            }
            info.CameraSide = new Vector3(1, 0, 0);
        }
        else
        {
            james.Add(0, JamesA, JamesYawA); shep.Add(0, ShepA, ShepYawA);
            james.Facing.Add((0, "node5", JamesYawA)); shep.Facing.Add((0, "node6", ShepYawA));
            info.CameraSide = SideA;
        }
        info.Shep = shep; info.James = james;
    }

    // ---------- Shot planning ----------
    static readonly string[] Emotional = ["love", "lose", "alone", "together", "future", "worth", "fighting", "home", "coming back", "cracks", "hurt",
        "strength", "care", "need", "watch", "wait", "weight", "quiet", "neither did i", "glad", "james...", "come here", "finish this", "dying",
        "admit", "lean on", "carry", "hiding", "changed", "reason", "with me"];
    static readonly string[] Light2 = ["hazard pay", "paying", "credit", "seriously", "reputation", "sleeping for a week", "crack jokes", "soft",
        "obvious", "making plans", "lola", "loco", "gun", "too late", "commanding officer", "fair enough"];
    static bool Has(string text, string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    static void PlanShots(NodeInfo info, int maxDepth, Shot prev)
    {
        string text = info.Text ?? ""; float d = info.Length;
        bool emotional = Has(text, Emotional), light = Has(text, Light2);
        float progress = info.Depth / (float)maxDepth;
        int intensity = progress < 0.3f ? 0 : progress < 0.55f ? 1 : progress < 0.8f ? 2 : 3;
        if (emotional) intensity++; if (light) intensity--;
        intensity = Math.Clamp(intensity, 0, 3);
        bool sp = info.PlayerSpeaks; int h = StableHash(info.Id);
        Move M(int salt) => (StableHash(info.Id + salt) % 10) switch { 0 => Move.Static, 1 or 2 or 3 => Move.Push, 4 or 5 or 6 => Move.Drift, 7 or 8 => Move.Arc, _ => Move.Rise };

        if (info.Approach)
        {
            float arrive = info.James.Walk.Value.Arrive;
            info.Shots.Add(new Shot(0, arrive * 0.62f, Setup.ApproachOts, false, Move.Push));
            info.Shots.Add(new Shot(arrive * 0.62f, d, Setup.Two, false, Move.Push));
            return;
        }
        if (info.Walk)
        {
            float cut = info.James.Keys[1].T;
            info.Shots.Add(new Shot(0, cut, Setup.Dirty, false, Move.Push));
            info.Shots.Add(new Shot(cut, d, Setup.WalkTrack, false, Move.Drift));
            return;
        }
        if (info.Kiss)
        {
            info.Shots.Add(new Shot(0, Math.Min(1.7f, d), Setup.Dirty, true, Move.Push));
            info.Shots.Add(new Shot(Math.Min(1.7f, d), d, Setup.Kiss, true, Move.Arc));
            return;
        }
        if (string.IsNullOrWhiteSpace(text)) { info.Shots.Add(new Shot(0, d, info.AtAquarium ? Setup.TwoClose : Setup.Two, false, Move.Drift)); return; }
        if (text.Trim().StartsWith("Just the two of us.", StringComparison.Ordinal)) { info.Shots.Add(new Shot(0, d, Setup.TwoClose, sp, Move.Push)); return; }

        bool ecuOk = emotional && !light && progress >= 0.75f && !(prev != null && prev.Setup == Setup.Ecu);
        // Romance: most coverage holds both of them (two-shots, over-the-shoulders, dirty singles).
        Setup[] pool = intensity switch
        {
            0 => [Setup.Two, Setup.Ots, Setup.Ots, Setup.Dirty, Setup.TwoClose],
            1 => [Setup.Ots, Setup.Dirty, Setup.TwoClose, Setup.Ots, Setup.Two],
            2 => [Setup.OtsTight, Setup.Dirty, Setup.TwoClose, Setup.OtsTight, Setup.Single],
            _ => ecuOk ? [Setup.Ecu, Setup.OtsTight, Setup.TwoClose, Setup.Dirty] : [Setup.OtsTight, Setup.TwoClose, Setup.Dirty, Setup.Single]
        };
        Setup first = pool[h % pool.Length];
        if (prev != null && prev.Setup == first && prev.OnPlayer == sp) first = pool[(h + 1) % pool.Length];
        Setup listener = intensity >= 2 ? Setup.OtsTight : Setup.Ots;
        Setup closer = first switch { Setup.Two => Setup.TwoClose, Setup.Ots => Setup.OtsTight, Setup.TwoClose or Setup.Dirty => Setup.OtsTight, _ => ecuOk ? Setup.Ecu : Setup.Dirty };

        if (d > 6.8f)
        {
            info.Shots.Add(new Shot(0, d * 0.42f, first, sp, M(1)));
            info.Shots.Add(new Shot(d * 0.42f, d * 0.66f, listener, !sp, M(2)));
            info.Shots.Add(new Shot(d * 0.66f, d, closer, sp, Move.Push));
        }
        else if (d > 4.4f)
        {
            info.Shots.Add(new Shot(0, d * 0.62f, first, sp, M(1)));
            info.Shots.Add(new Shot(d * 0.62f, d, listener, !sp, M(2)));
        }
        else info.Shots.Add(new Shot(0, d, first, sp, d < 1.4f ? Move.Static : M(1)));
    }

    // ---------- Camera solving ----------
    sealed record CamKey(float T, Vector3 Pos, Vector3 Target);
    sealed record SolvedCam(List<CamKey> Keys, float Fov, float FocusDistance, bool Valid, bool Adjusted);

    static Vector3 Eye(Vector3 pawn, bool player) => pawn + new Vector3(0, 0, player ? PlayerEye : JamesEye);

    static SolvedCam SolveCamera(NodeInfo info, Shot s)
    {
        // Tracking shots follow the walk with several keys.
        if (s.Setup is Setup.WalkTrack or Setup.ApproachOts) return SolveTracking(info, s);

        float t0 = s.Start + 0.01f;
        Vector3 pE = Eye(info.Shep.Visual(t0), true), jE = Eye(info.James.Visual(t0), false);
        Vector3 subj = s.OnPlayer ? pE : jE, other = s.OnPlayer ? jE : pE;
        Vector3 side = SideFor(info, pE, jE);
        (Vector3 pos, Vector3 target, float height) = Base(s.Setup, subj, other, side);
        var targets = s.Setup is Setup.Single or Setup.Ecu ? new[] { subj } : new[] { subj, other };

        foreach (var (variant, adjusted) in Variants(pos, target))
        {
            var keys = MoveKeys(s, variant, target, side);
            if (keys.All(k => Valid(k.Pos, targets, info, k.T)))
            {
                float dist = Vector3.Distance(variant, target);
                return new SolvedCam(keys, FovFor(height, dist), Vector3.Distance(variant, subj), true, adjusted);
            }
        }
        // Fall back to a safer two-shot from further round the same side.
        foreach (var (variant, _) in Variants(Base(Setup.TwoClose, subj, other, side).pos, (subj + other) / 2))
        {
            var keys = MoveKeys(s, variant, (subj + other) / 2, side);
            if (keys.All(k => Valid(k.Pos, [subj, other], info, k.T)))
                return new SolvedCam(keys, FovFor(110, Vector3.Distance(variant, (subj + other) / 2)), Vector3.Distance(variant, subj), true, true);
        }
        return new SolvedCam(MoveKeys(s, pos, target, side), FovFor(height, Vector3.Distance(pos, target)), Vector3.Distance(pos, subj), false, false);
    }

    static Vector3 SideFor(NodeInfo info, Vector3 pE, Vector3 jE)
    {
        Vector3 u = Vector3.Normalize(Flat(jE - pE));
        var a = new Vector3(-u.Y, u.X, 0);
        return Vector3.Dot(a, info.CameraSide) >= 0 ? a : -a;
    }

    static (Vector3 pos, Vector3 target, float height) Base(Setup setup, Vector3 subj, Vector3 other, Vector3 side)
    {
        Vector3 toOther = Vector3.Normalize(Flat(other - subj));
        Vector3 mid = (subj + other) / 2;
        switch (setup)
        {
            case Setup.Ots: return (other + toOther * 80 + side * 58 + new Vector3(0, 0, -4), Vector3.Lerp(subj, other, 0.18f) + new Vector3(0, 0, -4), 100);
            case Setup.OtsTight: return (other + toOther * 62 + side * 50 + new Vector3(0, 0, -3), Vector3.Lerp(subj, other, 0.12f) + new Vector3(0, 0, -3), 74);
            case Setup.Dirty: return (subj + RotateTowards(toOther, side, 34) * 150 + new Vector3(0, 0, 0), subj + new Vector3(0, 0, -4) + side * 4, 74);
            case Setup.Single: return (subj + RotateTowards(toOther, side, 24) * 140 + new Vector3(0, 0, 2), subj + new Vector3(0, 0, -4), 60);
            case Setup.Ecu: return (subj + RotateTowards(toOther, side, 16) * 118 + new Vector3(0, 0, 1), subj + new Vector3(0, 0, -2), 38);
            case Setup.TwoClose: return (mid + RotateTowards(side, toOther, 12) * 165 + new Vector3(0, 0, -6), mid + new Vector3(0, 0, -6), 105);
            case Setup.Kiss: return (mid + RotateTowards(side, toOther, 8) * 175 + new Vector3(0, 0, -8), mid + new Vector3(0, 0, -5), 110);
            default: return (mid + RotateTowards(side, toOther, 18) * 235 + new Vector3(0, 0, -10), mid + new Vector3(0, 0, -10), 150);
        }
    }

    static IEnumerable<(Vector3, bool)> Variants(Vector3 pos, Vector3 target)
    {
        yield return (pos, false);
        Vector3 off = pos - target;
        foreach (float az in new[] { 8f, -8f, 16f, -16f, 24f, -24f, 32f, -32f })
            foreach (float scale in new[] { 1f, 0.88f, 0.76f })
                foreach (float dz in new[] { 0f, 8f, -6f })
                {
                    Vector3 o = Rot(new Vector3(off.X, off.Y, 0), az * MathF.PI / 180) * scale;
                    yield return (target + new Vector3(o.X, o.Y, off.Z + dz), true);
                }
    }

    static List<CamKey> MoveKeys(Shot s, Vector3 pos, Vector3 target, Vector3 side)
    {
        var keys = new List<CamKey> { new(s.Start, pos, target) };
        float len = s.End - s.Start;
        if (s.Move == Move.Static || len < 0.6f) return keys;
        Vector3 view = Vector3.Normalize(Flat(target - pos));
        Vector3 tangent = new(-view.Y, view.X, 0);
        if (StableHash(s.Start.ToString() + s.Setup) % 2 == 0) tangent = -tangent;
        Vector3 end = s.Move switch
        {
            Move.Push => Vector3.Lerp(pos, target, Math.Min(0.14f, 0.035f * len)),
            Move.Drift => pos + tangent * Math.Min(18, 4.5f * len),
            Move.Arc => target + Rot(pos - target, (StableHash(s.Setup.ToString() + s.End) % 2 == 0 ? 1 : -1) * Math.Min(7f, 1.8f * len) * MathF.PI / 180) + new Vector3(0, 0, pos.Z - target.Z) - new Vector3(0, 0, (pos - target).Z),
            Move.Rise => pos + new Vector3(0, 0, Math.Min(10, 2.5f * len)),
            _ => pos
        };
        if (s.Move == Move.Arc) end = new Vector3(end.X, end.Y, pos.Z);
        keys.Add(new CamKey(s.End, end, target));
        return keys;
    }

    static SolvedCam SolveTracking(NodeInfo info, Shot s)
    {
        // One smooth eased move per tracking shot (two keys): a gentle dolly plus a pan that follows the action.
        float t0 = s.Start, t1 = s.End;
        if (s.Setup == Setup.ApproachOts)
        {
            Vector3 pE = Eye(info.Shep.Visual(t0), true);
            Vector3 jStart = Eye(info.James.Visual(t0), false), jEnd = Eye(info.James.Visual(t1 - 0.01f), false);
            Vector3 dirToJ = Vector3.Normalize(Flat(jStart - pE));
            Vector3 side = new(0, -1, 0);
            foreach (var (pos, _) in Variants(pE - dirToJ * 75 + side * 60 + new Vector3(0, 0, -4), Vector3.Lerp(jEnd, pE, 0.15f)))
            {
                Vector3 endPos = Vector3.Lerp(pos, pE, 0.06f);
                var a = new CamKey(t0, pos, Vector3.Lerp(jStart, pE, 0.25f));
                var b = new CamKey(t1, endPos, Vector3.Lerp(jEnd, pE, 0.3f));
                bool ok = true;
                for (float t = t0; t <= t1; t += (t1 - t0) / 6)
                {
                    float f = (t - t0) / (t1 - t0);
                    ok &= Valid(Vector3.Lerp(pos, endPos, f), [Eye(info.James.Visual(t), false)], info, t);
                }
                if (ok)
                {
                    float dist = Vector3.Distance(pos, jStart);
                    return new SolvedCam([a, b], FovFor(190, Vector3.Distance(pos, jEnd)), Vector3.Distance(pos, jEnd), true, false);
                }
            }
            return new SolvedCam([new CamKey(t0, pE - dirToJ * 75 + side * 60, jStart)], 50, 200, false, false);
        }
        // Walk to the aquarium: side-on dolly that drifts with them and pans to keep both framed.
        Vector3 startMid = (Eye(info.James.Visual(t0), false) + Eye(info.Shep.Visual(t0), true)) / 2;
        Vector3 endMid = (Eye(info.James.Visual(t1 - 0.01f), false) + Eye(info.Shep.Visual(t1 - 0.01f), true)) / 2;
        Vector3 travel = endMid - startMid;
        Vector3 travelDir = Vector3.Normalize(Flat(travel));
        var dirs = new List<Vector3>();
        foreach (float deg in new[] { -90f, 90f, -60f, -120f, 60f, 120f, 0f, 30f, -30f, 180f })
            dirs.Add(Rot(travelDir, deg * MathF.PI / 180));
        foreach (var dir in dirs)
        foreach (float dist in new[] { 220f, 190f, 160f, 250f })
            foreach (float along in new[] { 0.5f, 0.4f, 0.6f })
                foreach (float oz in new[] { -8f, 4f })
                {
                    float oy = dist;
                    Vector3 basePos = startMid + travel * along + dir * dist + new Vector3(0, 0, oz);
                    Vector3 p0 = basePos - travel * 0.12f, p1 = basePos + travel * 0.12f;
                    bool ok = true;
                    for (float t = t0; t <= t1; t += (t1 - t0) / 8)
                    {
                        float f = (t - t0) / (t1 - t0);
                        Vector3 j = Eye(info.James.Visual(t), false), p = Eye(info.Shep.Visual(t), true);
                        ok &= Valid(Vector3.Lerp(p0, p1, f), [j, p], info, t);
                    }
                    if (!ok) continue;
                    float d = Vector3.Distance(p0, startMid);
                    // Frame wide enough for the whole walk from the middle of the move.
                    float span = Vector3.Distance(startMid, endMid) * 0.35f;
                    return new SolvedCam([new CamKey(t0, p0, startMid + new Vector3(0, 0, -18)), new CamKey(t1, p1, endMid + new Vector3(0, 0, -18))],
                        FovFor(MathF.Max(190, span), Vector3.Distance(basePos, (startMid + endMid) / 2)), d, true, dir != dirs[0] || along != 0.5f);
                }
        return new SolvedCam([new CamKey(t0, startMid + new Vector3(0, -230, 0), startMid)], 60, 230, false, false);
    }

    static float FovFor(float frameHeight, float distance)
    {
        float vfov = 2 * MathF.Atan(frameHeight / (2 * distance));
        return Math.Clamp(2 * MathF.Atan(MathF.Tan(vfov / 2) * 16f / 9f) * 180f / MathF.PI, 18, 72);
    }

    /// <summary>Camera may not sit in geometry, must see every target, and must stay clear of both actors' bodies.</summary>
    static bool Valid(Vector3 cam, Vector3[] targets, NodeInfo info, float t)
    {
        if (Clearance(cam) < 20) return false;
        foreach (var target in targets)
        {
            float dist = Vector3.Distance(cam, target);
            if (geo.Raycast(cam, target) is { } hit && hit.Dist < dist - 18) return false;
            // also the chest, so walls do not cut across the frame
            Vector3 chest = target - new Vector3(0, 0, 45);
            if (geo.Raycast(cam, chest) is { } hit2 && hit2.Dist < Vector3.Distance(cam, chest) - 18) return false;
        }
        // Neither actor's head or chest may cover a target's face.
        var bodies = new[] { (Eye(info.Shep.Visual(t), true)), (Eye(info.James.Visual(t), false)) };
        foreach (var target in targets)
            foreach (var head in bodies)
            {
                if (Vector3.Distance(head, target) < 5) continue;
                if (SegmentDistance(cam, target, head) < 19) return false;
                if (SegmentDistance(cam, target, head - new Vector3(0, 0, 32)) < 24) return false;
            }
        foreach (var body in new[] { info.Shep.Visual(t), info.James.Visual(t) })
        {
            float horiz = Vector2.Distance(new Vector2(cam.X, cam.Y), new Vector2(body.X, body.Y));
            if (horiz < 55 && cam.Z > body.Z - 90 && cam.Z < body.Z + 110) return false; // too close to a body: near-plane clipping / actor hidden
        }
        foreach (var head in new[] { Eye(info.Shep.Visual(t), true), Eye(info.James.Visual(t), false) })
        {
            if (Vector3.Distance(cam, head) < 65) return false;
        }
        return true;
    }

    static float SegmentDistance(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a; float t = Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        if (t >= 0.97f) return float.MaxValue; // the point is at the target itself
        return Vector3.Distance(a + ab * t, p);
    }

    static float Clearance(Vector3 p)
    {
        float best = 60;
        foreach (var d in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ * 0.0f + new Vector3(0, 0, -1) })
            if (geo.Raycast(p, p + d * 60) is { } h) best = MathF.Min(best, h.Dist);
        return best;
    }

    // ---------- Acting ----------
    // BioWare keys: weight 1 for body gestures, short blends, not one-shot, ~1.2-2s apart. Clips are limited to the
    // ones this package ships in its KIS_DYN sets; left/right look clips are left out on purpose.
    sealed record G(float T, string Set, string Anim, float Weight, float Rate = 1, float StartOffset = 0, float BlendIn = 0.2f, float BlendOut = 0.25f, bool Pose = false, bool OneShot = false);

    static (string, string)[] Bank(params string[] names)
    {
        var list = names.SelectMany(n => Banks.TryGetValue(n, out var b) ? b : new List<(string, string)>()).ToArray();
        return list.Length > 0 ? list : (Banks.TryGetValue("nod", out var nods) ? nods.ToArray() : [("HMM_DL_HeadGesture", "DL_TalkNod_Down")]);
    }
    static (string, string)[] TalkBody => Bank("body");
    static (string, string)[] TalkWarm => Bank("warm", "body");
    static (string, string)[] TalkSoft => Bank("soft");
    static (string, string)[] Hands => Bank("hands");
    static (string, string)[] Light => Bank("light");
    static (string, string)[] Nods => Bank("nod");
    static (string, string)[] Reacts => Bank("listen", "nod");
    static (string, string)[] Shifts => Banks.ContainsKey("shift") ? Bank("shift") : Bank("hands");

    static (List<G> Player, List<G> James) Gestures(NodeInfo info)
    {
        var player = new List<G>(); var james = new List<G>();
        string text = info.Text ?? "";
        bool emotional = Has(text, Emotional), light = Has(text, Light2);
        float L = info.Length;
        void AddWalk(List<G> list, ActorPlan plan)
        {
            var w = plan.Walk.Value;
            if (plan.Clip != null) { list.Add(new G(w.Start, plan.ClipSet, plan.ClipAnim, 1, w.Rate, w.Offset, 0f, 0.3f)); return; }
            list.Add(new G(w.Start, "HMM_DP_WalktoNode", "WalktoNode_Forward", 1, w.Rate, w.Offset, 0f, 0f));
            list.Add(new G(w.Arrive, "HMM_DL_StandingDefault", "DL_Idle", 1, BlendIn: 0f, BlendOut: 0.2f, Pose: true));
        }
        if (info.James.Walk != null) AddWalk(james, info.James);
        if (info.Shep.Walk != null) AddWalk(player, info.Shep);

        var speaker = info.PlayerSpeaks ? player : james;
        var listener = info.PlayerSpeaks ? james : player;
        var speakerPlan = info.PlayerSpeaks ? info.Shep : info.James;
        var listenerPlan = info.PlayerSpeaks ? info.James : info.Shep;
        float Free(ActorPlan p) => p.Walk?.Arrive + 0.4f ?? 0f;
        int h = StableHash(info.Id);
        if (!string.IsNullOrWhiteSpace(text))
        {
            // Speaker: a body talk gesture on the line, then alternating hands / nod / weight shift.
            float t = Math.Max(info.VoStart + 0.05f, Free(speakerPlan));
            int i = 0;
            while (t < L - 0.6f)
            {
                (string, string)[] bank = (i % 3) switch
                {
                    0 => light ? Light : emotional ? TalkSoft : (h % 2 == 0 ? TalkWarm : TalkBody),
                    1 => i % 2 == 1 && !emotional ? Hands : Nods,
                    _ => Shifts
                };
                var o = bank[(h + i * 7) % bank.Length];
                float weight = o.Item2.Contains("Nod") || o.Item1.Contains("HeadGesture") ? 0.7f : 1f;
                speaker.Add(new G(t, o.Item1, o.Item2, weight));
                t += 1.5f + ((h / 3 + i * 5) % 6) * 0.15f;
                i++;
            }
            // Listener: still and attentive, with an occasional nod, reaction or weight shift.
            float lt = Math.Max(1.0f, Free(listenerPlan));
            int j = 0;
            while (lt < L - 0.8f)
            {
                var bank = (j % 3) switch { 0 => Nods, 1 => light ? Light : Reacts, _ => Shifts };
                var o = bank[(h / 5 + j * 3) % bank.Length];
                listener.Add(new G(lt, o.Item1, o.Item2, o.Item1.Contains("HeadGesture") || o.Item2.Contains("Nod") ? 0.6f : 0.85f));
                lt += 2.4f + ((h / 7 + j * 3) % 6) * 0.2f;
                j++;
            }
        }
        List<G> Filter(List<G> list) => list.Where(g =>
        {
            bool ok = g.Pose ? Has(g.Set, g.Anim) || g.Anim == "DL_Idle" : Has(g.Set, g.Anim);
            if (!ok) droppedGestures.Add(g.Set + "." + g.Anim);
            return ok;
        }).OrderBy(g => g.T).ToList();
        return (Filter(player), Filter(james));
    }

    // ---------- Geometry helpers ----------
    static Vector3 RotateTowards(Vector3 from, Vector3 towards, float degrees)
    {
        float a = degrees * MathF.PI / 180f;
        Vector3 c1 = Rot(from, a), c2 = Rot(from, -a);
        return Vector3.Dot(c1, towards) >= Vector3.Dot(c2, towards) ? c1 : c2;
    }
    static Vector3 Rot(Vector3 v, float a) => new(v.X * MathF.Cos(a) - v.Y * MathF.Sin(a), v.X * MathF.Sin(a) + v.Y * MathF.Cos(a), 0);
    static Vector3 Flat(Vector3 v) => new(v.X, v.Y, 0);
    static Vector3 LookRot(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        return new Vector3(0, MathF.Atan2(d.Z, MathF.Sqrt(d.X * d.X + d.Y * d.Y)) * 180f / MathF.PI, MathF.Atan2(d.Y, d.X) * 180f / MathF.PI);
    }

    // ---------- Export authoring ----------
    static List<ExportEntry> Groups(ExportEntry interp) =>
        (interp.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups") ?? new ArrayProperty<ObjectProperty>("InterpGroups"))
        .Select(o => o.ResolveToEntry(interp.FileRef) as ExportEntry).Where(e => e != null).ToList();
    static List<ExportEntry> Tracks(ExportEntry group) =>
        (group.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks") ?? new ArrayProperty<ObjectProperty>("InterpTracks"))
        .Select(o => o.ResolveToEntry(group.FileRef) as ExportEntry).Where(e => e != null).ToList();
    static string GroupName(ExportEntry g) => g.GetProperty<NameProperty>("GroupName")?.Value.Instanced ?? (g.ClassName == "InterpGroupDirector" ? "Director" : g.ObjectName.Instanced);
    static void SetTracks(ExportEntry group, List<ExportEntry> tracks) =>
        group.WriteProperty(new ArrayProperty<ObjectProperty>(tracks.Select(t => new ObjectProperty(t)).ToList(), "InterpTracks"));

    static ExportEntry CloneWith(ExportEntry template, ExportEntry parent, PropertyCollection props)
    {
        var clone = EntryCloner.CloneEntry(template, newParentUIndex: parent.UIndex);
        Rename(clone);
        clone.WriteProperties(props);
        return clone;
    }
    static ExportEntry CloneTreeTo(ExportEntry template, ExportEntry parent)
    {
        var clone = EntryCloner.CloneTree(template);
        clone.Parent = parent;
        Rename(clone);
        foreach (var child in clone.FileRef.Exports.Where(x => x.Parent == clone)) Rename(child);
        return clone;
    }
    static ExportEntry MakeGroup(ExportEntry template, ExportEntry interp, string name, string findActor, List<ExportEntry> tracks)
    {
        var g = EntryCloner.CloneEntry(template, newParentUIndex: interp.UIndex);
        Rename(g);
        var props = g.GetProperties();
        props.AddOrReplaceProp(new NameProperty(name, "GroupName"));
        props.AddOrReplaceProp(new NameProperty(findActor, "m_nmSFXFindActor"));
        props.AddOrReplaceProp(new ArrayProperty<ObjectProperty>(tracks.Select(t => new ObjectProperty(t)).ToList(), "InterpTracks"));
        g.WriteProperties(props);
        foreach (var t in tracks) t.Parent = g;
        return g;
    }
    static StructProperty CurvePoint(StructProperty template, float t, Vector3 v, string mode)
    {
        var p = template.DeepClone();
        p.Properties.AddOrReplaceProp(new FloatProperty(t, "InVal"));
        p.Properties.AddOrReplaceProp(CommonStructs.Vector3Prop(v, "OutVal"));
        p.Properties.AddOrReplaceProp(CommonStructs.Vector3Prop(Vector3.Zero, "ArriveTangent"));
        p.Properties.AddOrReplaceProp(CommonStructs.Vector3Prop(Vector3.Zero, "LeaveTangent"));
        p.Properties.AddOrReplaceProp(new EnumProperty(mode, "EInterpCurveMode", MEGame.LE3, "InterpMode"));
        return p;
    }
    static ExportEntry MakeActorMove(ExportEntry template, ExportEntry parent, ActorPlan plan) =>
        MakeMove(template, parent, plan.Keys.Select(k => (k.T, k.Pos, new Vector3(0, 0, k.Yaw))).ToList(), "CIM_Constant", plan.Modes);
    static ExportEntry MakeMove(ExportEntry template, ExportEntry parent, List<(float T, Vector3 Pos, Vector3 Rot)> keys, string mode, List<string> modes = null)
    {
        var props = template.GetProperties().DeepClone();
        var pos = props.GetProp<StructProperty>("PosTrack");
        var rot = props.GetProp<StructProperty>("EulerTrack");
        var lookup = props.GetProp<StructProperty>("LookupTrack");
        var pTpl = pos.GetProp<ArrayProperty<StructProperty>>("Points")[0];
        var lTpl = lookup.GetProp<ArrayProperty<StructProperty>>("Points")[0];
        for (int i = 1; i < keys.Count; i++)
        {
            Vector3 prev = keys[i - 1].Rot, cur = keys[i].Rot;
            cur.X = prev.X + Wrap(cur.X - prev.X); cur.Y = prev.Y + Wrap(cur.Y - prev.Y); cur.Z = prev.Z + Wrap(cur.Z - prev.Z);
            keys[i] = (keys[i].T, keys[i].Pos, cur);
        }
        string M(int i) => modes != null && i < modes.Count ? modes[i] : mode;
        pos.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) => CurvePoint(pTpl, k.T, k.Pos, M(i))).ToList(), "Points"));
        rot.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) => CurvePoint(pTpl, k.T, k.Rot, M(i))).ToList(), "Points"));
        lookup.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
        {
            var l = lTpl.DeepClone();
            l.Properties.AddOrReplaceProp(new FloatProperty(k.T, "Time"));
            l.Properties.AddOrReplaceProp(new NameProperty("None", "GroupName"));
            return l;
        }).ToList(), "Points"));
        return CloneWith(template, parent, props);
    }
    static ExportEntry MakeFov(ExportEntry template, ExportEntry parent, float fov)
    {
        var props = template.GetProperties().DeepClone();
        var curve = props.GetProp<StructProperty>("FloatTrack");
        var tpl = curve.GetProp<ArrayProperty<StructProperty>>("Points")[0].DeepClone();
        tpl.Properties.AddOrReplaceProp(new FloatProperty(0, "InVal"));
        tpl.Properties.AddOrReplaceProp(new FloatProperty(fov, "OutVal"));
        tpl.Properties.AddOrReplaceProp(new FloatProperty(0, "ArriveTangent"));
        tpl.Properties.AddOrReplaceProp(new FloatProperty(0, "LeaveTangent"));
        tpl.Properties.AddOrReplaceProp(new EnumProperty("CIM_Constant", "EInterpCurveMode", MEGame.LE3, "InterpMode"));
        curve.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>([tpl], "Points"));
        return CloneWith(template, parent, props);
    }
    static ExportEntry MakeDirector(ExportEntry template, ExportEntry parent, List<(float T, string Cam)> cuts)
    {
        var props = template.GetProperties().DeepClone();
        var tpl = props.GetProp<ArrayProperty<StructProperty>>("CutTrack")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(cuts.Select(c =>
        {
            var k = tpl.DeepClone();
            k.Properties.AddOrReplaceProp(new NameProperty(c.Cam, "TargetCamGroup"));
            k.Properties.AddOrReplaceProp(new FloatProperty(c.T, "Time"));
            k.Properties.AddOrReplaceProp(new FloatProperty(0, "TransitionTime"));
            return k;
        }).ToList(), "CutTrack"));
        return CloneWith(template, parent, props);
    }
    static ArrayProperty<StructProperty> TrackKeys(StructProperty tpl, string keyName, IEnumerable<float> times) =>
        new(times.Select(t =>
        {
            var k = tpl.DeepClone();
            k.Properties.AddOrReplaceProp(new NameProperty(keyName, "KeyName"));
            k.Properties.AddOrReplaceProp(new FloatProperty(t, "fTime"));
            return k;
        }).ToList(), "m_aTrackKeys");
    static ExportEntry MakeDof(ExportEntry template, ExportEntry parent, List<(float T, float Dist)> keys)
    {
        var props = template.GetProperties().DeepClone();
        var dTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aDOFData")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
        {
            var d = dTpl.DeepClone();
            d.Properties.AddOrReplaceProp(new FloatProperty(k.Dist, "fFocusDistance"));
            d.Properties.AddOrReplaceProp(new FloatProperty(Math.Max(45, k.Dist * 0.35f), "fFocusInnerRadius"));
            d.Properties.AddOrReplaceProp(new FloatProperty(0, "fInterpolateSeconds"));
            d.Properties.AddOrReplaceProp(new BoolProperty(true, "bEnableDOF"));
            return d;
        }).ToList(), "m_aDOFData"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "DOF", keys.Select(k => k.T)));
        return CloneWith(template, parent, props);
    }
    static ExportEntry MakeGesture(ExportEntry template, ExportEntry parent, string actor, List<G> gestures, bool setStartingPose)
    {
        var props = template.GetProperties().DeepClone();
        var gTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aGestures")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(gestures.Select(g =>
        {
            var s = gTpl.DeepClone(); var sp = s.Properties;
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? g.Set : "None", "nmPoseSet"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? g.Anim : "None", "nmPoseAnim"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? "None" : g.Set, "nmGestureSet"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? "None" : g.Anim, "nmGestureAnim"));
            sp.AddOrReplaceProp(new NameProperty("None", "nmTransitionSet"));
            sp.AddOrReplaceProp(new NameProperty("None", "nmTransitionAnim"));
            sp.AddOrReplaceProp(new FloatProperty(g.Rate, "fPlayRate"));
            sp.AddOrReplaceProp(new FloatProperty(g.StartOffset, "fStartOffset"));
            sp.AddOrReplaceProp(new FloatProperty(0, "fEndOffset"));
            sp.AddOrReplaceProp(new FloatProperty(g.BlendIn, "fStartBlendDuration"));
            sp.AddOrReplaceProp(new FloatProperty(g.BlendOut, "fEndBlendDuration"));
            sp.AddOrReplaceProp(new FloatProperty(g.Weight, "fWeight"));
            sp.AddOrReplaceProp(new BoolProperty(g.OneShot, "bOneShotAnim"));
            sp.AddOrReplaceProp(new BoolProperty(false, "bPlayUntilNext"));
            sp.AddOrReplaceProp(new BoolProperty(false, "bChainToPrevious"));
            return s;
        }).ToList(), "m_aGestures"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "Gesture", gestures.Select(g => g.T)));
        // Only reset the idle pose where the actor's stance actually changes; elsewhere let the idle run on.
        props.AddOrReplaceProp(new NameProperty(setStartingPose ? "HMM_DL_StandingDefault" : "None", "nmStartingPoseSet"));
        props.AddOrReplaceProp(new NameProperty(setStartingPose ? "DL_Idle" : "None", "nmStartingPoseAnim"));
        props.AddOrReplaceProp(new FloatProperty(0, "m_fStartPoseOffset"));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty($"Gesture -- {actor}", "TrackTitle"));
        return CloneWith(template, parent, props);
    }
    static PropertyCollection KissProps(PropertyCollection kiss, string actor)
    {
        var props = kiss.DeepClone();
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.RemoveNamedProperty("m_eSFXFindActorMode");
        return props;
    }
    static ExportEntry MakeFacing(ExportEntry template, ExportEntry parent, string actor, List<(float T, string Bone, float Yaw)> keys)
    {
        var props = template.GetProperties().DeepClone();
        var fTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aFacingKeys")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
        {
            var f = fTpl.DeepClone();
            f.Properties.AddOrReplaceProp(new NameProperty(k.Bone, "nmStageNode"));
            // Facing = bone yaw + fOrientation (checked against R0: Node4 -19 plus -200 faces Node2).
            f.Properties.AddOrReplaceProp(new FloatProperty(Wrap(k.Yaw - BoneWorldYaw[k.Bone]), "fOrientation"));
            f.Properties.AddOrReplaceProp(new BoolProperty(true, "bApplyOrientation"));
            return f;
        }).ToList(), "m_aFacingKeys"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "Facing", keys.Select(k => k.T)));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty("Pawn Facing -- " + actor, "TrackTitle"));
        return CloneWith(template, parent, props);
    }

    /// <summary>Reads the stage transform and bone yaws; with apply=true moves the mark bones onto our blocking and saves the main package.</summary>
    static void StageMarksSetup(bool apply)
    {
        using var main = MEPackageHandler.OpenMEPackage(MainPackagePath, forceLoadFromDisk: true);
        var stage = main.Exports.First(e => e.ClassName == "BioStage" && e.GetProperty<NameProperty>("Tag")?.Value.Instanced == "ST_NorHen_Tali_Relationship1" && e.InstancedFullPath.Contains("PersistentLevel"));
        StageOrigin = CommonStructs.GetVector3(stage.GetProperty<StructProperty>("location"));
        StageYaw = (stage.GetProperty<StructProperty>("Rotation")?.GetProp<IntProperty>("Yaw")?.Value ?? 0) * 360f / 65536f;
        var meshExport = main.Exports.First(e => e.ClassName == "SkeletalMesh" && e.ObjectName.Instanced is "ST_NorHen_Tali_Relationship1_mesh" or UniqueStageMesh);
        var mesh = ObjectBinary.From<SkeletalMesh>(meshExport);
        foreach (var bone in mesh.RefSkeleton)
        {
            var q = bone.Orientation;
            BoneWorldYaw[bone.Name.Instanced] = Wrap(2 * MathF.Atan2(q.Z, q.W) * 180f / MathF.PI + StageYaw);
        }
        Console.WriteLine($"stage origin {StageOrigin} yaw {StageYaw:0.00}; Node4 yaw {BoneWorldYaw["Node4"]:0.0} (expect about -19.2), Node2 yaw {BoneWorldYaw["Node2"]:0.0} (expect about -93.4)");
        if (!apply) return;
        foreach (var (bone, mark) in StageMarks)
        {
            int i = Array.FindIndex(mesh.RefSkeleton, b => b.Name.Instanced.Equals(bone, StringComparison.OrdinalIgnoreCase));
            Vector3 world = mark();
            Vector3 d = new(world.X - StageOrigin.X, world.Y - StageOrigin.Y, 0);
            float a = -StageYaw * MathF.PI / 180;
            var local = new Vector3(d.X * MathF.Cos(a) - d.Y * MathF.Sin(a), d.X * MathF.Sin(a) + d.Y * MathF.Cos(a), mesh.RefSkeleton[i].Position.Z);
            Console.WriteLine($"  stage bone {bone}: {mesh.RefSkeleton[i].Position} -> {local} (world {world})");
            mesh.RefSkeleton[i].Position = local;
        }
        meshExport.WriteBinary(mesh);
        meshExport.ObjectName = new NameReference(UniqueStageMesh, 0);
        var comp = (ExportEntry)stage.GetProperty<ObjectProperty>("m_pMeshComp").ResolveToEntry(main);
        comp.WriteProperty(new ObjectProperty(meshExport, "SkeletalMesh"));
        Console.WriteLine($"  stage mesh renamed to {meshExport.InstancedFullPath}; {comp.InstancedFullPath}.SkeletalMesh set to it");
        main.Save();
        Console.WriteLine("Saved stage marks in " + MainPackagePath);
    }

    sealed class RootCurve
    {
        public float[] T; public Vector2[] P;
        public Vector2 At(float t)
        {
            if (t <= T[0]) return P[0];
            for (int i = 1; i < T.Length; i++)
                if (t <= T[i]) return Vector2.Lerp(P[i - 1], P[i], (t - T[i - 1]) / (T[i] - T[i - 1]));
            return P[^1];
        }
        public static RootCurve From(ExportEntry ex)
        {
            var seq = ObjectBinary.From<AnimSequence>(ex);
            seq.DecompressAnimationData();
            float len = ex.GetProperty<FloatProperty>("SequenceLength").Value;
            var pos = seq.RawAnimationData[seq.Bones.IndexOf("Root")].Positions;
            var c = new RootCurve { T = new float[pos.Count], P = new Vector2[pos.Count] };
            for (int i = 0; i < pos.Count; i++) { c.T[i] = i * len / Math.Max(1, pos.Count - 1); c.P[i] = new Vector2(pos[i].X, pos[i].Y); }
            return c;
        }
    }

    const string FollowSet = "HMM_DL_Turns", FollowAnim = "DL_ExitTurn_45L_Walk5p";
    static string AnimIndexPath;

    /// <summary>The clip's export in the package, or the first copy found in the game through the animation index (Owner must be disposed).</summary>
    static (ExportEntry Src, IMEPackage Owner) FindClip(IMEPackage pcc, string set, string anim)
    {
        var local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == $"{set}_{anim}");
        if (local != null) return (local, null);
        var hits = File.ReadLines(AnimIndexPath).Select(l => JsonDocument.Parse(l).RootElement)
            .Select(r => (Path: r.GetProperty("path").GetString(), File: r.GetProperty("file").GetString()))
            .Where(r => r.Path.EndsWith($".{set}_{anim}", StringComparison.OrdinalIgnoreCase)).ToList();
        var gameDir = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame";
        foreach (var hit in hits)
            foreach (var path in Directory.EnumerateFiles(gameDir, hit.File, SearchOption.AllDirectories))
            {
                var cand = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                var src = cand.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.InstancedFullPath.Equals(hit.Path, StringComparison.OrdinalIgnoreCase));
                if (src != null) return (src, cand);
                cand.Dispose();
            }
        throw new InvalidOperationException($"{set}_{anim} not found in the game");
    }
    static RootCurve LoadCurve(IMEPackage pcc, string set, string anim)
    {
        var (src, owner) = FindClip(pcc, set, anim);
        try { return RootCurve.From(src); } finally { owner?.Dispose(); }
    }
    static void EnsureClipListed(IMEPackage pcc, string set, string anim)
    {
        var dyn = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioDynamicAnimSet" && e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced == set);
        if (dyn != null && dyn.GetProperty<ArrayProperty<ObjectProperty>>("Sequences").Any(o => o.ResolveToEntry(pcc)?.ObjectName.Instanced == $"{set}_{anim}")) return;
        var (src, owner) = FindClip(pcc, set, anim);
        var report = new List<string>();
        AddClipToSet(pcc, set, src, owner != null, report);
        owner?.Dispose();
        foreach (var r in report) Console.WriteLine("  clip " + r);
    }

    // E44: BioWare walk-in-and-turn clips; they end on the actor origin facing forward, so James stands on his mark
    // facing Shepard for the whole node while the clip walks him in from the side and turns him to her.
    static readonly string[] ApproachClips = ["DL_EnterWalk5p_Turn90R"];
    static readonly Vector2 DoorPoint = new(-120, 3555);   // cabin door in the north wall (gap x -175..-65)
    static bool InDoorway(Vector3 p) => p.X > -175 && p.X < -65 && p.Y > 3470 && p.Y < 3650;
    static (RootCurve Clip, string Anim, float Offset, float Rate, float Arrive, Vector3 Start, float Yaw) PlanApproach(IMEPackage pcc, float L)
    {
        foreach (var anim in ApproachClips)
        {
            var c = LoadCurve(pcc, "HMM_DL_Turns", anim);
            float end = c.T[^1];
            (float Off, float Yaw, float Score) best = (0, 0, float.MaxValue);
            for (float yaw = JamesYawA - 20; yaw <= JamesYawA + 20; yaw += 1)
                for (float off = 0.8f; off < end - 1.5f; off += 0.02f)
                {
                    var start = JamesA + Local(c.At(off), yaw);
                    float score = Vector2.Distance(new Vector2(start.X, start.Y), DoorPoint) + 1.5f * MathF.Abs(yaw - JamesYawA);
                    if (score >= best.Score) continue;
                    bool ok = true;
                    for (float ct = off; ct <= end && ok; ct += 0.1f)
                    {
                        var v = JamesA + Local(c.At(ct), yaw);
                        ok = (ClearCapsule(v) || InDoorway(v)) && Vector3.Distance(Flat(v), Flat(ShepA)) >= 70;
                    }
                    if (ok) best = (off, yaw, score);
                }
            if (best.Score == float.MaxValue) continue;
            float rate = Math.Clamp((end - best.Off) / Math.Max(1f, L - 1.2f), 0.75f, 1.15f);
            float arrive = (end - best.Off) / rate;
            var s0 = JamesA + Local(c.At(best.Off), best.Yaw);
            Console.WriteLine($"E44 approach with {anim}: James starts in the doorway at {s0} ({c.At(best.Off).Length():0} cm out, clip {best.Off:0.00}s on, rate {rate:0.00}), actor yaw {best.Yaw:0} (faces Shepard at {JamesYawA}), stops turned to her at {arrive:0.0}s of {L:0.0}");
            return (c, anim, best.Off, rate, arrive, s0, best.Yaw);
        }
        throw new InvalidOperationException("no clear walk-in from the door for E44");
    }
    static IMEPackage CurrentPcc;

    /// <summary>
    /// The hack's R55 never places James, so he stood wherever the conversation left him (out of shot). Keep every
    /// track of R55 as it is and give James a held mark plus a turn-into-walk that starts after Shepard sets off,
    /// at a slower pace, ending on the hack's E65 spot without crossing Shepard's (root-motion) path.
    /// </summary>
    static void FollowWalkR55(IMEPackage pcc, ExportEntry interp, ExportEntry tMove, string animIndex, bool dry)
    {
        var groups = Groups(interp);
        var pg = groups.First(g => GroupName(g) == "Player");
        var og = groups.First(g => GroupName(g) == "Owner");
        float L = interp.GetProperty<FloatProperty>("InterpLength").Value;

        // Shepard's visible path: hack move track plus her gesture's root motion.
        var sMove = Tracks(pg).First(t => t.ClassName == "InterpTrackMove");
        var sPts = sMove.GetProperty<StructProperty>("PosTrack").GetProp<ArrayProperty<StructProperty>>("Points")
            .Select(pt => (T: pt.GetProp<FloatProperty>("InVal").Value, P: CommonStructs.GetVector3(pt.GetProp<StructProperty>("OutVal")))).ToList();
        float sYaw = CommonStructs.GetVector3(sMove.GetProperty<StructProperty>("EulerTrack").GetProp<ArrayProperty<StructProperty>>("Points")[0].GetProp<StructProperty>("OutVal")).Z;
        var sGest = Tracks(pg).First(t => t.ClassName == "BioEvtSysTrackGesture");
        var sKey = sGest.GetProperty<ArrayProperty<StructProperty>>("m_aGestures")[0];
        float sRate = sKey.GetProp<FloatProperty>("fPlayRate").Value;
        float sKeyT = sGest.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")[0].GetProp<FloatProperty>("fTime").Value;
        var sClip = RootCurve.From(pcc.Exports.First(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == $"{sKey.GetProp<NameProperty>("nmGestureSet").Value.Instanced}_{sKey.GetProp<NameProperty>("nmGestureAnim").Value.Instanced}"));
        Vector3 SActor(float t)
        {
            if (t <= sPts[0].T) return sPts[0].P;
            for (int i = 1; i < sPts.Count; i++) if (t <= sPts[i].T) return Vector3.Lerp(sPts[i - 1].P, sPts[i].P, (t - sPts[i - 1].T) / (sPts[i].T - sPts[i - 1].T));
            return sPts[^1].P;
        }
        Vector3 SVisual(float t) => SActor(t) + Local(sClip.At(Math.Max(0, t - sKeyT) * sRate) - sClip.At(0), sYaw);

        var jClip = LoadCurve(pcc, FollowSet, FollowAnim);

        // Search start time and play rate: James sets off after Shepard, walks slower, and lands on JamesB at the cut.
        Vector2 j0 = jClip.At(0);
        (float Start, float Rate, float Yaw, float MinGap, float Miss) best = default; float bestCost = float.MaxValue;
        for (float start = 1.8f; start <= 3.0f; start += 0.1f)
            for (float rate = 0.5f; rate <= 0.85f; rate += 0.025f)
            {
                float ctEnd = (L - start) * rate;
                Vector2 travel = jClip.At(ctEnd) - j0;
                float miss = MathF.Abs(travel.Length() - Vector3.Distance(Flat(JamesA), Flat(JamesB)));
                Vector3 d = Flat(JamesB - JamesA);
                float yaw = (MathF.Atan2(d.Y, d.X) - MathF.Atan2(travel.Y, travel.X)) * 180f / MathF.PI;
                Vector3 JV(float t) => JamesA + Local(jClip.At(Math.Max(0, t - start) * rate) - j0, yaw);
                float gap = float.MaxValue; bool clear = true;
                for (float t = 0; t <= L; t += 0.1f)
                {
                    gap = MathF.Min(gap, Vector3.Distance(Flat(JV(t)), Flat(SVisual(t))));
                    if (clear && t >= start) clear = ClearCapsule(JV(t) with { Z = 989 }) || ClearCapsule(JV(t) with { Z = 991 });
                }
                if (!clear || gap < 50) continue;
                float cost = miss + 40 * MathF.Abs(rate - 0.6f) + 8 * MathF.Abs(start - 2.2f) + 0.5f * MathF.Abs(Wrap(yaw - JamesYawA));
                if (cost < bestCost) { bestCost = cost; best = (start, rate, yaw, gap, miss); }
            }
        if (bestCost == float.MaxValue) throw new InvalidOperationException("no clear follow walk for James in R55");
        Console.WriteLine($"R55 James follow: {FollowAnim} from {best.Start:0.0}s at rate {best.Rate:0.000} (Shepard's gesture rate {sRate}); actor yaw {best.Yaw:0.0} (faces Shepard at {JamesYawA}); " +
                          $"ends {best.Miss:0} cm from the E65 spot; closest to Shepard {best.MinGap:0} cm; Shepard visible path {SVisual(0)} -> {SVisual(L)}");
        for (float t = 0; t <= L + 0.01f; t += 1f)
        {
            Vector3 jv = JamesA + Local(jClip.At(Math.Max(0, t - best.Start) * best.Rate) - j0, best.Yaw);
            Console.WriteLine($"   t {t:0.0}: James {jv.X:0},{jv.Y:0}  Shepard {SVisual(t).X:0},{SVisual(t).Y:0}");
        }
        if (dry) return;
        EnsureClipListed(pcc, FollowSet, FollowAnim);

        var oGest = Tracks(og).First(t => t.ClassName == "BioEvtSysTrackGesture");
        var gp = oGest.GetProperties();
        var key = gp.GetProp<ArrayProperty<StructProperty>>("m_aGestures")[0];
        key.Properties.AddOrReplaceProp(new NameProperty(FollowSet, "nmGestureSet"));
        key.Properties.AddOrReplaceProp(new NameProperty(FollowAnim, "nmGestureAnim"));
        key.Properties.AddOrReplaceProp(new FloatProperty(best.Rate, "fPlayRate"));
        key.Properties.AddOrReplaceProp(new FloatProperty(0.3f, "fStartBlendDuration"));
        key.Properties.AddOrReplaceProp(new BoolProperty(true, "bPlayUntilNext"));
        gp.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0].Properties.AddOrReplaceProp(new FloatProperty(best.Start, "fTime"));
        oGest.WriteProperties(gp);
        var plan = new ActorPlan();
        plan.Add(0, JamesA, best.Yaw);
        var move = MakeActorMove(tMove, interp, plan);
        move.Parent = og;
        SetTracks(og, Tracks(og).Append(move).ToList());
        Console.WriteLine($"R55: James held at {JamesA} (yaw {best.Yaw:0.0}) with {FollowAnim}; other R55 tracks untouched");
    }

    static ExportEntry MakeLookAtOff(ExportEntry template, ExportEntry parent, string actor)
    {
        var props = template.GetProperties().DeepClone();
        var lTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aLookAtKeys")[0].DeepClone();
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        lTpl.Properties.AddOrReplaceProp(new NameProperty("None", "nmFindActor"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(false, "bEnabled"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(false, "bInstantTransition"));
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>([lTpl], "m_aLookAtKeys"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "LookAt", [0f]));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty($"Look At -- {actor}", "TrackTitle"));
        return CloneWith(template, parent, props);
    }
    static float Wrap(float d) { d %= 360f; if (d > 180) d -= 360; if (d < -180) d += 360; return d; }
    static readonly Dictionary<string, int> NextNumber = new(StringComparer.OrdinalIgnoreCase);
    static void Rename(ExportEntry e)
    {
        string name = e.ObjectName.Name;
        if (!NextNumber.TryGetValue(name, out int n))
            n = e.FileRef.Exports.Where(x => string.Equals(x.ObjectName.Name, name, StringComparison.OrdinalIgnoreCase)).Select(x => x.ObjectName.Number).DefaultIfEmpty(0).Max() + 1;
        e.ObjectName = new NameReference(name, n);
        NextNumber[name] = n + 1;
    }
    static int StableHash(string s) { unchecked { int h = 23; foreach (char c in s) h = h * 31 + c; return Math.Abs(h); } }
    static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
