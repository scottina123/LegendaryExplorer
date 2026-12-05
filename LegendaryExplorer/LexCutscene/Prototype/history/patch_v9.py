p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(o, n):
    global s
    if o not in s:
        raise SystemExit('missing: ' + o[:90])
    s = s.replace(o, n)

# 1. ActorPlan can carry a clip that ends on the actor origin (EnterWalk...): the actor never moves.
rep('''        public List<(float T, string Bone, float Yaw)> Facing = new();
        public Vector3 Visual(float t)
        {
            if (Walk is { } w && t >= w.Start && t < w.Arrive)
            {''', '''        public List<(float T, string Bone, float Yaw)> Facing = new();
        /// <summary>Walk-in clip authored to finish on the actor origin; when set, Walk.From is only informative.</summary>
        public RootCurve Clip; public string ClipSet, ClipAnim;
        public Vector3 Visual(float t)
        {
            if (Walk is { } cw && Clip != null && t >= cw.Start && t < cw.Arrive)
                return Keys[0].Pos + Local(Clip.At(cw.Offset + (t - cw.Start) * cw.Rate), cw.Yaw);
            if (Walk is { } w && t >= w.Start && t < w.Arrive)
            {''')

# 2. Clip lookup shared by the approach and R55.
rep('''    const string FollowSet = "HMM_DL_Turns", FollowAnim = "DL_ExitTurn_45L_Walk5p";''',
'''    const string FollowSet = "HMM_DL_Turns", FollowAnim = "DL_ExitTurn_45L_Walk5p";
    static string AnimIndexPath;

    /// <summary>The clip's export in the package, or the first copy found in the game through the animation index (Owner must be disposed).</summary>
    static (ExportEntry Src, IMEPackage Owner) FindClip(IMEPackage pcc, string set, string anim)
    {
        var local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == $"{set}_{anim}");
        if (local != null) return (local, null);
        var hits = File.ReadLines(AnimIndexPath).Select(l => JsonDocument.Parse(l).RootElement)
            .Select(r => (Path: r.GetProperty("path").GetString(), File: r.GetProperty("file").GetString()))
            .Where(r => r.Path.EndsWith($".{set}_{anim}", StringComparison.OrdinalIgnoreCase)).ToList();
        var gameDir = @"C:\\Steam\\steamapps\\common\\Mass Effect Legendary Edition\\Game\\ME3\\BioGame";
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
    static readonly string[] ApproachClips = ["DL_EnterWalk5p_Turn45L", "DL_EnterWalk5p_Turn90L"];
    static (RootCurve Clip, string Anim, float Offset, float Rate, float Arrive, Vector3 Start) PlanApproach(IMEPackage pcc, float L)
    {
        foreach (var anim in ApproachClips)
        {
            var c = LoadCurve(pcc, "HMM_DL_Turns", anim);
            float end = c.T[^1];
            float off = 0.3f;
            while (off < end - 1 && c.At(off).Length() > ApproachDistance) off += 0.02f;
            float rate = Math.Clamp((end - off) / Math.Max(1f, L - 0.9f), 0.8f, 1.15f);
            float arrive = (end - off) / rate;
            bool ok = true; float gap = float.MaxValue;
            for (float t = 0; t <= arrive && ok; t += 0.1f)
            {
                var v = JamesA + Local(c.At(off + t * rate), JamesYawA);
                ok = ClearCapsule(v);
                gap = MathF.Min(gap, Vector3.Distance(Flat(v), Flat(ShepA)));
            }
            var start = JamesA + Local(c.At(off), JamesYawA);
            Console.WriteLine($"E44 approach with {anim}: from {start} ({c.At(off).Length():0} cm out, clip {off:0.00}s on, rate {rate:0.00}, stops turned to Shepard at {arrive:0.0}s of {L:0.0}); path clear: {ok}; closest to Shepard {gap:0} cm");
            if (ok && gap >= 70) return (c, anim, off, rate, arrive, start);
        }
        throw new InvalidOperationException("no clear walk-in for E44");
    }
    static IMEPackage CurrentPcc;''')

rep('''        // James's clip: in the package already, or found through the animation index.
        var local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == $"{FollowSet}_{FollowAnim}");
        ExportEntry source = local; IMEPackage srcPcc = null;
        if (source == null)
        {
            var hits = File.ReadLines(animIndex).Select(l => JsonDocument.Parse(l).RootElement)
                .Select(r => (Path: r.GetProperty("path").GetString(), File: r.GetProperty("file").GetString()))
                .Where(r => r.Path.EndsWith($".{FollowSet}_{FollowAnim}", StringComparison.OrdinalIgnoreCase)).ToList();
            var gameDir = @"C:\\Steam\\steamapps\\common\\Mass Effect Legendary Edition\\Game\\ME3\\BioGame";
            foreach (var hit in hits)
            {
                foreach (var path in Directory.EnumerateFiles(gameDir, hit.File, SearchOption.AllDirectories))
                {
                    var cand = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                    source = cand.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.InstancedFullPath.Equals(hit.Path, StringComparison.OrdinalIgnoreCase));
                    if (source != null) { srcPcc = cand; break; }
                    cand.Dispose();
                }
                if (source != null) break;
            }
            if (source == null) throw new InvalidOperationException($"{FollowSet}_{FollowAnim} not found");
        }
        var jClip = RootCurve.From(source);''', '''        var jClip = LoadCurve(pcc, FollowSet, FollowAnim);''')
rep('''        if (dry) { srcPcc?.Dispose(); return; }

        if (local == null)
        {
            var report = new List<string>();
            AddClipToSet(pcc, FollowSet, source, true, report);
            foreach (var r in report) Console.WriteLine("  clip " + r);
        }
        srcPcc?.Dispose();
''', '''        if (dry) return;
        EnsureClipListed(pcc, FollowSet, FollowAnim);
''')

# 3. Approach blocking.
rep('''            SolveFaceYaw = JamesYawA;
            var w = SolveWalk(JamesA, JamesA - new Vector3(ApproachDistance, 0, 0), ApproachDistance, 300, ShepA);
            SolveFaceYaw = null;
            Console.WriteLine($"E44 approach: James visibly starts at {w.Start} walking yaw {w.Yaw:0} (origin {w.Origin}), stops at {JamesA}"); // from the open floor to the west; the north wall is right behind him
            float rate = WalkRate(w.Offset, L - 0.6f);
            float arrive = (walk.End - w.Offset) / rate;
            // The clip starts mid-stride: its Root is already At(offset) ahead of the actor, so the actor origin sits behind.
            james.Add(0, w.Origin, w.Yaw);
            float turn = Math.Clamp(MathF.Abs(Wrap(JamesYawA - w.Yaw)) / 90f, 0.4f, 1f); // about 0.9 s for a quarter turn
            james.Add(arrive, JamesA, w.Yaw, "CIM_Linear"); james.Add(arrive + turn, JamesA, JamesYawA);
            james.Walk = (0, rate, w.Start, w.Yaw, arrive, w.Offset);
            shep.Add(0, ShepA, ShepYawA);
            shep.Facing.Add((0, "node6", ShepYawA));
            james.Facing.Add((Math.Min(arrive + turn, L - 0.05f), "node5", JamesYawA));
            info.CameraSide = SideA;''', '''            var a = PlanApproach(CurrentPcc, L);
            james.Add(0, JamesA, JamesYawA);
            james.Walk = (0, a.Rate, a.Start, JamesYawA, a.Arrive, a.Offset);
            james.Clip = a.Clip; james.ClipSet = "HMM_DL_Turns"; james.ClipAnim = a.Anim;
            shep.Add(0, ShepA, ShepYawA);
            shep.Facing.Add((0, "node6", ShepYawA));
            james.Facing.Add((0, "node5", JamesYawA));
            info.CameraSide = SideA;''')

# 4. Gestures: the walk-in clip ends standing on the mark, so it simply blends into the idle.
rep('''            var w = plan.Walk.Value;
            list.Add(new G(w.Start, "HMM_DP_WalktoNode", "WalktoNode_Forward", 1, w.Rate, w.Offset, 0f, 0f));''', '''            var w = plan.Walk.Value;
            if (plan.Clip != null) { list.Add(new G(w.Start, plan.ClipSet, plan.ClipAnim, 1, w.Rate, w.Offset, 0f, 0.3f)); return; }
            list.Add(new G(w.Start, "HMM_DP_WalktoNode", "WalktoNode_Forward", 1, w.Rate, w.Offset, 0f, 0f));''')

# 5. Wiring: index path, package, availability, import.
rep('''        walk = WalkClip.Load(WalkAnimPackage);''', '''        walk = WalkClip.Load(WalkAnimPackage);
        AnimIndexPath = Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl");
        CurrentPcc = pcc;''')
rep('''        if (dry && available.TryGetValue("HMM_DP_WalktoNode", out var wset)) wset.Add("WalktoNode_Forward");''',
'''        if (dry && available.TryGetValue("HMM_DP_WalktoNode", out var wset)) wset.Add("WalktoNode_Forward");
        // Walk-in clips are imported at apply time; count them as available so planning keeps them.
        foreach (var anim in ApproachClips) (available.TryGetValue("HMM_DL_Turns", out var ts) ? ts : available["HMM_DL_Turns"] = new(StringComparer.OrdinalIgnoreCase)).Add(anim);''')
rep('''        // Capture R69 kiss gestures.''', '''        foreach (var info in directed.Where(i => i.James.Clip != null)) EnsureClipListed(pcc, info.James.ClipSet, info.James.ClipAnim);

        // Capture R69 kiss gestures.''')
open(p, 'w', encoding='utf-8').write(s)
print('patched v9')
