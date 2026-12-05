import re
p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(old, new, count=1):
    global s
    if old not in s:
        raise SystemExit('missing: ' + old[:90])
    s = s.replace(old, new, count)

# ---------- 1. Import the walk clip + validate gestures against shipped sets ----------
rep('''        walk = WalkClip.Load(WalkAnimPackage);''', '''        walk = WalkClip.Load(WalkAnimPackage);
        if (!dry) EnsureWalkClip(pcc);
        available = AnimSets.Read(pcc);
        if (dry && available.TryGetValue("HMM_DP_WalktoNode", out var wset)) wset.Add("WalktoNode_Forward");''')

rep('''    static Geometry geo;''', '''    static Geometry geo;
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

    static bool Has(string set, string anim) => available.TryGetValue(set, out var seqs) && seqs.Contains(anim);''')

# ---------- 2. Kiss alignment = hack's relative placement ----------
rep('''            if (info.Kiss) { j = JamesW + new Vector3(0, 25, 0); s = JamesW - new Vector3(0, 25, 0); }
            james.Keys.Add((0, j, -90)); shep.Keys.Add((0, s, 90));''', '''            if (info.Kiss)
            {
                // Paired kiss clips only line up with the hack's placement: 100 apart along Y, Shepard facing north,
                // James facing south and 5 lower. Shift that arrangement rigidly to the aquarium marks.
                Vector3 mid = (JamesB + ShepB) / 2;
                s = new Vector3(mid.X, mid.Y - 50, PawnZ + 1);
                j = new Vector3(mid.X, mid.Y + 50, PawnZ - 4);
            }
            james.Keys.Add((0, j, info.Kiss ? 270 : -90)); shep.Keys.Add((0, s, 90));''')

# ---------- 3. Only key actor moves where the blocking changes ----------
rep('''        public bool AtAquarium, Walk, Approach, Kiss;''', '''        public bool AtAquarium, Walk, Approach, Kiss, KeyActors = true;''')
rep('''        // ---------- Shots ----------''', '''        // Only nodes where the stance changes get actor TrackMoves; holding the same pose every node fights the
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
            info.KeyActors = info.Approach || info.Walk || info.Kiss || prevNode == null || prevNode.AtAquarium != info.AtAquarium || prevNode.Walk || prevNode.Kiss;
        }

        // ---------- Shots ----------''')
rep('''            var playerTracks = new List<ExportEntry> { MakeActorMove(tMove, interp, info.Shep) };
            var ownerTracks = new List<ExportEntry> { MakeActorMove(tMove, interp, info.James) };''', '''            var playerTracks = info.KeyActors ? new List<ExportEntry> { MakeActorMove(tMove, interp, info.Shep) } : new List<ExportEntry>();
            var ownerTracks = info.KeyActors ? new List<ExportEntry> { MakeActorMove(tMove, interp, info.James) } : new List<ExportEntry>();''')

# ---------- 4. Wider over-the-shoulders ----------
rep('''            case Setup.Ots: return (other + toOther * 85 + side * 36 + new Vector3(0, 0, -4), Vector3.Lerp(subj, other, 0.2f) + new Vector3(0, 0, -4), 100);
            case Setup.OtsTight: return (other + toOther * 62 + side * 32 + new Vector3(0, 0, -3), Vector3.Lerp(subj, other, 0.15f) + new Vector3(0, 0, -3), 72);''', '''            case Setup.Ots: return (other + toOther * 80 + side * 58 + new Vector3(0, 0, -4), Vector3.Lerp(subj, other, 0.18f) + new Vector3(0, 0, -4), 100);
            case Setup.OtsTight: return (other + toOther * 62 + side * 50 + new Vector3(0, 0, -3), Vector3.Lerp(subj, other, 0.12f) + new Vector3(0, 0, -3), 74);''')

# ---------- 5. Occlusion by the other actor ----------
rep('''        foreach (var body in new[] { info.Shep.Visual(t), info.James.Visual(t) })
        {''', '''        // Neither actor's head or chest may cover a target's face.
        var bodies = new[] { (Eye(info.Shep.Visual(t), true)), (Eye(info.James.Visual(t), false)) };
        foreach (var target in targets)
            foreach (var head in bodies)
            {
                if (Vector3.Distance(head, target) < 5) continue;
                if (SegmentDistance(cam, target, head) < 19) return false;
                if (SegmentDistance(cam, target, head - new Vector3(0, 0, 32)) < 24) return false;
            }
        foreach (var body in new[] { info.Shep.Visual(t), info.James.Visual(t) })
        {''')
rep('''    static float Clearance(Vector3 p)''', '''    static float SegmentDistance(Vector3 a, Vector3 b, Vector3 p)
    {
        Vector3 ab = b - a; float t = Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        if (t >= 0.97f) return float.MaxValue; // the point is at the target itself
        return Vector3.Distance(a + ab * t, p);
    }

    static float Clearance(Vector3 p)''')

# ---------- 6. Smooth walk / approach cameras: one eased move ----------
start = s.index('    static SolvedCam SolveTracking(NodeInfo info, Shot s)')
end = s.index('    static float FovFor(')
s = s[:start] + '''    static SolvedCam SolveTracking(NodeInfo info, Shot s)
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
        foreach (float oy in new[] { -230f, -205f, -180f, -160f })
            foreach (float along in new[] { 0.45f, 0.55f, 0.35f, 0.65f })
                foreach (float oz in new[] { -8f, 4f })
                {
                    Vector3 basePos = startMid + travel * along + new Vector3(0, oy, oz);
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
                        FovFor(MathF.Max(190, span), Vector3.Distance(basePos, (startMid + endMid) / 2)), d, true, oy != -230f || along != 0.45f);
                }
        return new SolvedCam([new CamKey(t0, startMid + new Vector3(0, -230, 0), startMid)], 60, 230, false, false);
    }

''' + s[end:]

# ---------- 7. Acting: BioWare key settings, shipped clips only, no left/right head turns ----------
start = s.index('    // ---------- Acting ----------')
end = s.index('    // ---------- Geometry helpers ----------')
s = s[:start] + '''    // ---------- Acting ----------
    // BioWare keys: weight 1 for body gestures, short blends, not one-shot, ~1.2-2s apart. Clips are limited to the
    // ones this package ships in its KIS_DYN sets; left/right look clips are left out on purpose.
    sealed record G(float T, string Set, string Anim, float Weight, float Rate = 1, float StartOffset = 0, float BlendIn = 0.2f, float BlendOut = 0.25f, bool Pose = false, bool OneShot = false);

    static readonly (string, string)[] TalkBody = [("HMM_AM_Talk", "AM_TalkSpeaking"), ("HMM_AM_Talk", "AM_TalkSpeaking_Alt01"), ("HMM_AM_Talk", "AM_TalkSpeaking_Alt02"), ("HMM_AM_Talk", "AM_TalkConfident"), ("HMM_AM_Talk", "AM_TalkConfident_Alt01")];
    static readonly (string, string)[] TalkWarm = [("HMM_AM_Talk", "AM_TalkGlad"), ("HMM_AM_Talk", "AM_TalkGlad_Alt01"), ("HMM_AM_Talk", "AM_TalkGlad_Alt02"), ("HMM_AM_Talk", "AM_TalkFlirting")];
    static readonly (string, string)[] TalkSoft = [("HMM_AM_Talk", "AM_TalkSad"), ("HMM_AM_Talk", "AM_TalkSad_Alt01"), ("HMM_AM_Talk", "AM_TalkSad_Alt02"), ("HMM_AM_Talk", "AM_TalkNervous")];
    static readonly (string, string)[] Hands = [("HMM_DL_StandingDefault", "DL_HandOther"), ("HMM_DL_Gestures", "DL_L_Arm_03"), ("HMM_DL_Gestures", "DL_2Arm_6"), ("HMM_DL_Gestures", "DL_2Arm_07")];
    static readonly (string, string)[] Light = [("HMM_DL_Shrug", "DL_Shrug01"), ("HMM_AM_Towny", "AM_Laughing"), ("HMM_DL_EmoStates", "DL_EmoHappy")];
    static readonly (string, string)[] Nods = [("HMM_DL_HeadGesture", "DL_TalkNod_Down"), ("HMM_DL_StandingDefault", "DL_StrongNod")];
    static readonly (string, string)[] Reacts = [("HMM_AM_Talk", "AM_TalkReaction02"), ("HMM_AM_Talk", "AM_TalkReaction03"), ("HMM_AM_Towny", "AM_Reaction")];
    static readonly (string, string)[] Shifts = [("HMM_AM_PistolWeightShift", "AM_WeightShift02"), ("HMM_AM_PistolWeightShift", "AM_WeightShift03"), ("HMM_AM_PistolWeightShift", "AM_WeightShift05"), ("HMM_DL_PoseBreaker", "PoseBreaker_Alt02"), ("HMM_DL_PoseBreaker", "PoseBreaker_Alt04")];

    static (List<G> Player, List<G> James) Gestures(NodeInfo info)
    {
        var player = new List<G>(); var james = new List<G>();
        string text = info.Text ?? "";
        bool emotional = Has(text, Emotional), light = Has(text, Light2);
        float L = info.Length;
        void AddWalk(List<G> list, ActorPlan plan)
        {
            var w = plan.Walk.Value;
            list.Add(new G(w.Start, "HMM_DP_WalktoNode", "WalktoNode_Forward", 1, w.Rate, WalkClip.StartOffset, 0.25f, 0f));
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
                float weight = bank == Nods ? 0.7f : 1f;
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
                listener.Add(new G(lt, o.Item1, o.Item2, bank == Nods ? 0.6f : 0.85f));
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

''' + s[end:]
# 'Light' name collides with the line classifier array; rename that one.
s = s.replace('''    static readonly string[] Light = ["hazard pay"''', '''    static readonly string[] Light2 = ["hazard pay"''')
s = s.replace('''bool emotional = Has(text, Emotional), light = Has(text, Light);''', '''bool emotional = Has(text, Emotional), light = Has(text, Light2);''')

# report dropped gestures after planning
rep('''        Console.WriteLine($"cameras adjusted for collisions: {fixedCount}; still blocked: {failed}");''', '''        Console.WriteLine($"cameras adjusted for collisions: {fixedCount}; still blocked: {failed}");
        foreach (var info in directed) Gestures(info);
        Console.WriteLine(droppedGestures.Count == 0 ? "all gesture clips are shipped in the package" : "dropped (not shipped): " + string.Join(", ", droppedGestures));''')
open(p, 'w', encoding='utf-8').write(s)
print('patched')
