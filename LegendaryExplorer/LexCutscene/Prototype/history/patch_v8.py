p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(o, n):
    global s
    if o not in s:
        raise SystemExit('missing: ' + o[:90])
    s = s.replace(o, n)

# 1. First half on the hack's E44 spot, so R55 (kept verbatim) starts exactly where E44 leaves Shepard.
rep('''    static Vector3 ShepA = new(-15, 3260, PawnZ); // Shepard's mark for the first half (shifted onto clean floor at runtime)''',
'''    static Vector3 ShepA = new(-120, 3436, 991);  // the hack's E44 spot for Shepard: its R55 walk starts here
    const float ShepYawA = 145f, JamesYawA = -35f; // face to face along the hack's E44 facing (-215)''')
rep('''        JamesA = ShepA - new Vector3(Intimate, 0, 0);
        ApproachOffset = walk.OffsetForDistance(ApproachDistance);
        JamesStart = JamesA - Local(walk.TravelFrom(ApproachOffset), 0);''',
'''        JamesA = ShepA + Local(new Vector2(Intimate, 0), ShepYawA);
        ApproachOffset = walk.OffsetForDistance(ApproachDistance);
        JamesStart = JamesA - Local(walk.TravelFrom(ApproachOffset), JamesYawA);''')
rep('''        // Slide the whole layout east until every mark stands on the lower floor (901) with room around it.
        for (float dx = 0; dx <= 80; dx += 5)
        {
            ShepA = new Vector3(-15 + dx, 3260, PawnZ);
            BuildLayout();
            var marks = new[] { JamesStart, JamesA, ShepA, JamesB, ShepB };
            if (marks.All(m => geo.Floor(m + new Vector3(0, 0, 60)) is { } f && MathF.Abs(f - 901) < 3 && Clearance(m + new Vector3(0, 0, 10)) >= 30)) break;
        }''',
'''        BuildLayout();''')

# 2. Blocking uses the new axis.
rep('''            var w = SolveWalk(JamesA, JamesA - new Vector3(ApproachDistance, 0, 0), ApproachDistance, 120, ShepA);''',
'''            var w = SolveWalk(JamesA, JamesA - Local(new Vector2(ApproachDistance, 0), JamesYawA), ApproachDistance, 120, ShepA);''')
rep('''            james.Add(arrive, JamesA, w.Yaw, "CIM_Linear"); james.Add(arrive + 0.5f, JamesA, 0);
            james.Walk = (0, rate, w.Start, w.Yaw, arrive, w.Offset);
            shep.Add(0, ShepA, 180);
            shep.Facing.Add((0, "node6", 180));
            james.Facing.Add((arrive + 0.5f, "node5", 0));
            info.CameraSide = new Vector3(0, -1, 0);''',
'''            james.Add(arrive, JamesA, w.Yaw, "CIM_Linear"); james.Add(arrive + 0.5f, JamesA, JamesYawA);
            james.Walk = (0, rate, w.Start, w.Yaw, arrive, w.Offset);
            shep.Add(0, ShepA, ShepYawA);
            shep.Facing.Add((0, "node6", ShepYawA));
            james.Facing.Add((Math.Min(arrive + 0.5f, L - 0.05f), "node5", JamesYawA));
            info.CameraSide = SideA;''')
rep('''            james.Add(0, JamesA, 0); shep.Add(0, ShepA, 180);
            james.Facing.Add((0, "node5", 0)); shep.Facing.Add((0, "node6", 180));
            info.CameraSide = new Vector3(0, -1, 0);''',
'''            james.Add(0, JamesA, JamesYawA); shep.Add(0, ShepA, ShepYawA);
            james.Facing.Add((0, "node5", JamesYawA)); shep.Facing.Add((0, "node6", ShepYawA));
            info.CameraSide = SideA;''')
rep('''    static float WalkRate(float offset, float available)''',
'''    /// <summary>Camera side for the first half: perpendicular to the pair, toward the open room (south-west).</summary>
    static Vector3 SideA => Local(new Vector2(0, 1), ShepYawA);
    static float WalkRate(float offset, float available)''')

# 3. Stage marks: the level stage inherits its mesh from a forced-export archetype that the vanilla
#    BioD_Nor_100CabinConv also contains, so the game used the vanilla bones. Give our mesh a unique name and
#    point the level stage's own component at it.
rep('''        var meshExport = main.Exports.First(e => e.ClassName == "SkeletalMesh" && e.ObjectName.Instanced == "ST_NorHen_Tali_Relationship1_mesh");''',
'''        var meshExport = main.Exports.First(e => e.ClassName == "SkeletalMesh" && e.ObjectName.Instanced is "ST_NorHen_Tali_Relationship1_mesh" or UniqueStageMesh);''')
rep('''        meshExport.WriteBinary(mesh);
        main.Save();''',
'''        meshExport.WriteBinary(mesh);
        meshExport.ObjectName = new NameReference(UniqueStageMesh, 0);
        var comp = (ExportEntry)stage.GetProperty<ObjectProperty>("m_pMeshComp").ResolveToEntry(main);
        comp.WriteProperty(new ObjectProperty(meshExport, "SkeletalMesh"));
        Console.WriteLine($"  stage mesh renamed to {meshExport.InstancedFullPath}; {comp.InstancedFullPath}.SkeletalMesh set to it");
        main.Save();''')
rep('''    static string MainPackagePath;''', '''    static string MainPackagePath;
    const string UniqueStageMesh = "ST_NorHen_JamesRomance_mesh";''')

# 4. R55 (kept verbatim) gets James: he turns and follows Shepard more slowly, with a turn-into-walk clip.
rep('''        StageMarksSetup(apply: true);

        // Remove every''', '''        StageMarksSetup(apply: true);
        if (walkNode != null) FollowWalkR55(pcc, walkNode.Interp, tMove, Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl"), false);

        // Remove every''')
rep('''        foreach (var info in directed) Gestures(info);
        Console.WriteLine(droppedGestures.Count''', '''        if (dry && walkNode != null) FollowWalkR55(pcc, walkNode.Interp, null, Path.Combine(Path.GetDirectoryName(args[3]), "animations.jsonl"), true);
        foreach (var info in directed) Gestures(info);
        Console.WriteLine(droppedGestures.Count''')

rep('''    static ExportEntry MakeLookAtOff(''', '''    sealed class RootCurve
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

        // James's clip: in the package already, or found through the animation index.
        var local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced == $"{FollowSet}_{FollowAnim}");
        ExportEntry source = local; IMEPackage srcPcc = null;
        if (source == null)
        {
            var hits = File.ReadLines(animIndex).Select(l => JsonDocument.Parse(l).RootElement)
                .Select(r => (Path: r.GetProperty("path").GetString(), File: r.GetProperty("file").GetString()))
                .Where(r => r.Path.EndsWith($".{FollowSet}_{FollowAnim}", StringComparison.OrdinalIgnoreCase)).ToList();
            var gameDir = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame";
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
        var jClip = RootCurve.From(source);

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
                float cost = miss + 40 * MathF.Abs(rate - 0.65f) + 8 * MathF.Abs(start - 2.4f) + 0.5f * MathF.Abs(Wrap(yaw - JamesYawA));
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
        if (dry) { srcPcc?.Dispose(); return; }

        if (local == null)
        {
            var report = new List<string>();
            AddClipToSet(pcc, FollowSet, source, true, report);
            foreach (var r in report) Console.WriteLine("  clip " + r);
        }
        srcPcc?.Dispose();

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

    static ExportEntry MakeLookAtOff(''')
open(p, 'w', encoding='utf-8').write(s)
print('patched v8')
