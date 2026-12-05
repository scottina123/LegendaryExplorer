p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(old, new):
    global s
    if old not in s:
        raise SystemExit('missing: ' + old[:100])
    s = s.replace(old, new)

def replace_block(start_marker, end_marker, new):
    global s
    a = s.index(start_marker); b = s.index(end_marker, a)
    s = s[:a] + new + s[b:]

# ---------- constants ----------
rep('''    const float Intimate = 60f;                       // face to face spacing''', '''    const float Intimate = 85f;                       // face to face spacing (close, not touching)
    const float ApproachDistance = 170f;              // how far James walks up to Shepard in E44''')
rep('''    const string WalkLine = "I've been thinking about after all this.";''', '''    const string WalkLinePrefix = "You know... I used to think getting close"; // R55, where the hack moved them
    static readonly Vector3 HackSpot = new(-196.5f, 3269f, PawnZ);                // hack's E65/R69 spot by the aquarium
    static readonly Vector3 HackKissShep = new(-198, 3219, 990), HackKissJames = new(-195, 3319, 985);''')

# ---------- walk clip helpers ----------
rep('''        public Vector2 Travel => At(End) - At(StartOffset);''', '''        public Vector2 Travel => At(End) - At(StartOffset);
        public Vector2 TravelFrom(float offset) => At(End) - At(offset);
        /// <summary>Clip time to start from so the remaining walk covers <paramref name="distance"/>.</summary>
        public float OffsetForDistance(float distance)
        {
            for (float t = 0; t < End; t += 0.01f)
                if (TravelFrom(t).Length() <= distance) return t;
            return End - 0.5f;
        }''')

# ---------- actor plan: per-walk offset + per-key interpolation ----------
replace_block('    // Actor plan for one node: constant keys plus an optional root-motion walk.', '    static Vector3 Local(Vector2 d, float yawDeg)', '''    // Actor plan for one node: keys (constant unless marked) plus an optional root-motion walk.
    sealed class ActorPlan
    {
        public List<(float T, Vector3 Pos, float Yaw)> Keys = new();
        public List<string> Modes = new();
        public (float Start, float Rate, Vector3 From, float Yaw, float Arrive, float Offset)? Walk;
        public void Add(float t, Vector3 pos, float yaw, string mode = "CIM_Constant") { Keys.Add((t, pos, yaw)); Modes.Add(mode); }
        public Vector3 Visual(float t)
        {
            if (Walk is { } w && t >= w.Start && t < w.Arrive)
            {
                Vector2 d = walk.At(w.Offset + (t - w.Start) * w.Rate) - walk.At(w.Offset);
                return w.From + Local(d, w.Yaw);
            }
            var k = Keys.Last(k => k.T <= t + 1e-4f || k == Keys[0]);
            return k.Pos;
        }
    }

''')

# ---------- layout ----------
replace_block('    // Layout derived from the walk clip so the steps land exactly.', '    enum Setup {', '''    // Layout: first half near Shepard's mark; second half at the hack's spot by the aquarium.
    static Vector3 JamesStart, JamesA, ShepB, JamesB;
    static float ApproachOffset;
    static void BuildLayout()
    {
        JamesA = ShepA - new Vector3(Intimate, 0, 0);
        ApproachOffset = walk.OffsetForDistance(ApproachDistance);
        JamesStart = JamesA - Local(walk.TravelFrom(ApproachOffset), 0);
        ShepB = HackSpot - new Vector3(0, Intimate / 2, 0);
        JamesB = HackSpot + new Vector3(0, Intimate / 2, 0);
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

''')

rep('''            ShepA = new Vector3(-15 + dx, 3260, PawnZ);
            BuildLayout();
            var marks = new[] { JamesStart, JamesA, ShepA, JamesW, ShepW, JamesB, ShepB };''', '''            ShepA = new Vector3(-15 + dx, 3260, PawnZ);
            BuildLayout();
            var marks = new[] { JamesStart, JamesA, ShepA, JamesB, ShepB };''')
rep('''        Console.WriteLine($"walk clip: travel {walk.Travel} by clip {walk.End:0.00}s; JamesStart {JamesStart} JamesA {JamesA} ShepA {ShepA} JamesB {JamesB} ShepB {ShepB}");''', '''        Console.WriteLine($"walk clip stops at {walk.End:0.00}s; JamesStart {JamesStart} JamesA {JamesA} ShepA {ShepA} JamesB {JamesB} ShepB {ShepB}");''')
rep('''        foreach (var (name, p) in new[] { ("JamesStart", JamesStart), ("JamesA", JamesA), ("ShepA", ShepA), ("JamesW", JamesW), ("ShepW", ShepW), ("JamesB", JamesB), ("ShepB", ShepB) })''', '''        foreach (var (name, p) in new[] { ("JamesStart", JamesStart), ("JamesA", JamesA), ("ShepA", ShepA), ("JamesB", JamesB), ("ShepB", ShepB) })''')

# ---------- which nodes are after the walk: by graph, not depth ----------
rep('''        var walkNode = directed.FirstOrDefault(o => o.Text.Trim() == WalkLine);
        int walkDepth = walkNode?.Depth ?? int.MaxValue;''', '''        var walkNode = directed.FirstOrDefault(o => o.Text.Trim().StartsWith(WalkLinePrefix, StringComparison.Ordinal));
        HashSet<string> Reach(string from, string blocked)
        {
            var set = new HashSet<string>(); var q = new Queue<string>(Next(from));
            while (q.Count > 0) { var x = q.Dequeue(); if (x == blocked || !set.Add(x)) continue; foreach (var n in Next(x)) q.Enqueue(n); }
            return set;
        }
        var before = walkNode == null ? new HashSet<string>() : Reach("R0", walkNode.Id);
        var after = walkNode == null ? new HashSet<string>() : Reach(walkNode.Id, null);
        Console.WriteLine($"walk node {walkNode?.Id}; nodes only after it: {after.Count(a => !before.Contains(a))}; reachable both ways: {after.Count(a => before.Contains(a))}");''')
rep('''            info.AtAquarium = info.Depth > walkDepth;''', '''            info.AtAquarium = walkNode != null && after.Contains(info.Id) && !before.Contains(info.Id);''')

# ---------- blocking ----------
replace_block('    // ---------- Blocking ----------', '    // ---------- Shot planning ----------', '''    // ---------- Blocking ----------
    static float WalkRate(float offset, float available) => Math.Clamp((walk.End - offset) / Math.Max(0.5f, available), 0.85f, 1.3f);

    static void BlockNode(NodeInfo info)
    {
        var shep = new ActorPlan(); var james = new ActorPlan();
        float L = info.Length;
        if (info.Approach)
        {
            // James is already mid-stride when we cut in, and stops in front of Shepard.
            float rate = WalkRate(ApproachOffset, L - 0.6f);
            float arrive = (walk.End - ApproachOffset) / rate;
            james.Add(0, JamesStart, 0);
            james.Add(arrive, JamesA, 0);
            james.Walk = (0, rate, JamesStart, 0, arrive, ApproachOffset);
            shep.Add(0, ShepA, 180);
            info.CameraSide = new Vector3(0, -1, 0);
        }
        else if (info.Walk)
        {
            // The hack's move (R55): both head to the spot by the aquarium; James leads, Shepard follows close behind,
            // then they turn to face each other.
            float cut = Math.Min(1.2f, L * 0.22f);
            var (jOff, jYaw) = PlanWalk(JamesA, JamesB);
            var (sOff, sYaw) = PlanWalk(ShepA, ShepB);
            float sStart = cut + 0.45f;
            float jRate = WalkRate(jOff, L - cut - 0.8f), sRate = WalkRate(sOff, L - sStart - 0.8f);
            float jArrive = cut + (walk.End - jOff) / jRate, sArrive = sStart + (walk.End - sOff) / sRate;
            james.Add(0, JamesA, 0); james.Add(cut, JamesA, jYaw);
            james.Add(jArrive, JamesB, jYaw, "CIM_Linear"); james.Add(jArrive + 0.6f, JamesB, 270);
            james.Walk = (cut, jRate, JamesA, jYaw, jArrive, jOff);
            shep.Add(0, ShepA, 180); shep.Add(cut, ShepA, sYaw);
            shep.Add(sArrive, ShepB, sYaw, "CIM_Linear"); shep.Add(sArrive + 0.6f, ShepB, 90);
            shep.Walk = (sStart, sRate, ShepA, sYaw, sArrive, sOff);
            info.CameraSide = new Vector3(0, -1, 0);
        }
        else if (info.AtAquarium)
        {
            if (info.Kiss) { james.Add(0, HackKissJames, 270); shep.Add(0, HackKissShep, 90); } // hack's exact kiss placement
            else { james.Add(0, JamesB, 270); shep.Add(0, ShepB, 90); }
            info.CameraSide = new Vector3(1, 0, 0);
        }
        else
        {
            james.Add(0, JamesA, 0); shep.Add(0, ShepA, 180);
            info.CameraSide = new Vector3(0, -1, 0);
        }
        info.Shep = shep; info.James = james;
    }

''')

# Actor move uses per-key modes.
rep('''    static ExportEntry MakeActorMove(ExportEntry template, ExportEntry parent, ActorPlan plan) =>
        MakeMove(template, parent, plan.Keys.Select(k => (k.T, k.Pos, new Vector3(0, 0, k.Yaw))).ToList(), "CIM_Constant");''', '''    static ExportEntry MakeActorMove(ExportEntry template, ExportEntry parent, ActorPlan plan) =>
        MakeMove(template, parent, plan.Keys.Select(k => (k.T, k.Pos, new Vector3(0, 0, k.Yaw))).ToList(), "CIM_Constant", plan.Modes);''')
rep('''    static ExportEntry MakeMove(ExportEntry template, ExportEntry parent, List<(float T, Vector3 Pos, Vector3 Rot)> keys, string mode)
    {''', '''    static ExportEntry MakeMove(ExportEntry template, ExportEntry parent, List<(float T, Vector3 Pos, Vector3 Rot)> keys, string mode, List<string> modes = null)
    {''')
rep('''        pos.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k => CurvePoint(pTpl, k.T, k.Pos, mode)).ToList(), "Points"));
        rot.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k => CurvePoint(pTpl, k.T, k.Rot, mode)).ToList(), "Points"));''', '''        string M(int i) => modes != null && i < modes.Count ? modes[i] : mode;
        pos.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) => CurvePoint(pTpl, k.T, k.Pos, M(i))).ToList(), "Points"));
        rot.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) => CurvePoint(pTpl, k.T, k.Rot, M(i))).ToList(), "Points"));''')

# Walk gesture uses the walk's own clip offset.
rep('''            list.Add(new G(w.Start, "HMM_DP_WalktoNode", "WalktoNode_Forward", 1, w.Rate, WalkClip.StartOffset, 0.25f, 0f));''', '''            list.Add(new G(w.Start, "HMM_DP_WalktoNode", "WalktoNode_Forward", 1, w.Rate, w.Offset, w.Start < 0.05f ? 0f : 0.25f, 0f));''')

# ---------- stationary clip vocabulary ----------
rep('''        if (!dry) EnsureWalkClip(pcc);
        available = AnimSets.Read(pcc);''', '''        if (!dry) EnsureWalkClip(pcc);
        available = AnimSets.Read(pcc);
        EnsureStationaryClips(pcc, Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl"), dry);''')

rep('''    static bool Has(string set, string anim) =>''', '''    // Candidate clips; only those whose Root bone stays within StationaryLimit cm for the whole clip are used.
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
        var gameDir = @"C:\\Steam\\steamapps\\common\\Mass Effect Legendary Edition\\Game\\ME3\\BioGame";
        var files = Directory.EnumerateFiles(gameDir, "*.pcc", SearchOption.AllDirectories).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var report = new List<string>();
        foreach (var (set, anim, bank) in Candidates)
        {
            string objName = $"{set}_{anim}";
            ExportEntry local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == objName);
            float? motion = local != null ? RootMotion(local) : null;
            ExportEntry source = null; IMEPackage srcPcc = null;
            if (local == null)
            {
                var hit = index.FirstOrDefault(r => r.Path.EndsWith("." + objName, StringComparison.OrdinalIgnoreCase) && files.ContainsKey(r.File));
                if (hit.Path == null) { report.Add($"{set}.{anim}: not found in game"); continue; }
                srcPcc = MEPackageHandler.OpenMEPackage(files[hit.File], forceLoadFromDisk: true);
                source = srcPcc.Exports.FirstOrDefault(e => e.InstancedFullPath == hit.Path);
                motion = source != null ? RootMotion(source) : null;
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
            if (root < 0) return null;
            var pos = seq.RawAnimationData[root].Positions;
            var p0 = new Vector2(pos[0].X, pos[0].Y);
            return pos.Max(p => Vector2.Distance(new Vector2(p.X, p.Y), p0));
        }
        catch { return null; }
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

    static bool Has(string set, string anim) =>''')

# Gesture banks now come from the measured stationary clips.
replace_block('    static readonly (string, string)[] TalkBody =', '    static (List<G> Player, List<G> James) Gestures(NodeInfo info)', '''    static (string, string)[] Bank(params string[] names)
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

''')
# bank equality checks used reference equality on arrays; switch to content checks
s = s.replace('float weight = bank == Nods ? 0.7f : 1f;', 'float weight = o.Item2.Contains("Nod") || o.Item1.Contains("HeadGesture") ? 0.7f : 1f;')
s = s.replace("listener.Add(new G(lt, o.Item1, o.Item2, bank == Nods ? 0.6f : 0.85f));", 'listener.Add(new G(lt, o.Item1, o.Item2, o.Item1.Contains("HeadGesture") || o.Item2.Contains("Nod") ? 0.6f : 0.85f));')

open(p, 'w', encoding='utf-8').write(s)
print('patched v4')
