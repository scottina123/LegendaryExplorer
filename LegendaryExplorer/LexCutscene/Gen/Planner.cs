using System.Numerics;
using System.Text.RegularExpressions;
using LexCutscene.Dialogue;
using LexCutscene.Level;
using LexCutscene.Style;
using LexCutscene.Util;

namespace LexCutscene.Gen;

/// <summary>
/// Generates a new cutscene for every node of a conversation from the agent's spec and BioWare's learned style.
/// Nothing is copied from a BioWare timeline: every value is drawn from the style distributions and solved for these
/// actors in this level.
/// </summary>
sealed partial class Planner
{
    const float PlayerEye = 72, NpcEye = 78;

    sealed class Mark { public string Name; public Vector3 Pos; public float? Yaw; public string Facing, Bone; public bool Pinned; }

    sealed class WalkPlan
    {
        public string Who, From, To, Set, Anim; public RootCurve Clip;
        public float Offset, Rate, Arrive, Yaw, FinalYaw;
        public Vector3 Dest;
        public Vector3 Visual(float t) => t >= Arrive ? Dest : Dest + MathX.Local(new Vector3(Clip.At(Offset + t * Rate), 0), Yaw);
    }

    /// <summary>What holds when a node ends: where everyone stands and what the camera last showed.</summary>
    sealed class FlowState
    {
        public Dictionary<string, string> At = new();       // actor -> mark
        public Dictionary<string, int> Sides = new();       // actor pair -> camera side of the line
        public Dictionary<string, string> Pose = new();     // actor -> "Set.Anim" idle
        public Pose EndCam; public string EndState, EndSubject; public int Beat = -1; public bool EndHeld;
        public string EndSetup; public float EndLength; public List<CamKey> EndKeys; public ShotPlan EndShot;
        public FlowState Copy() => new()
        {
            At = new(At), Sides = new(Sides), Pose = new(Pose), EndCam = EndCam?.Clone(), EndState = EndState, EndSubject = EndSubject, Beat = Beat, EndHeld = EndHeld,
            EndSetup = EndSetup, EndLength = EndLength, EndKeys = EndKeys, EndShot = EndShot,
        };
    }

    readonly Spec spec; readonly StyleModel style; readonly DialogueDoc doc; readonly Geometry geo; readonly ProbeResult probe;
    readonly Rng rng; readonly CameraSolver solver; readonly Action<string> log;
    readonly Plan plan;
    readonly Dictionary<string, Mark> marks = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> cast = new();
    readonly Dictionary<string, ActorInfo> actors = new(StringComparer.OrdinalIgnoreCase);
    readonly List<BeatSpec> beats;
    readonly Dictionary<string, int> beatOf = new();
    readonly Dictionary<int, Dictionary<string, float>> beatFacingOffset = new();
    readonly Dictionary<string, List<(string Set, string Anim, ClipUsage U)>> gestureBank = new();
    readonly HashSet<string> badClips = new();
    readonly Dictionary<string, List<string>> recentClips = new();
    readonly List<(string Key, Setup Setup, string Where, int Beat)> usedSetups = new();
    readonly HashSet<int> recentConvs = new();

    Planner(Spec spec, StyleModel style, DialogueDoc doc, Geometry geo, ProbeResult probe, ulong seed, Action<string> log)
    {
        this.spec = spec; this.style = style; this.doc = doc; this.geo = geo; this.probe = probe; this.log = log;
        rng = new Rng(seed * 0x9E3779B97F4A7C15UL + 7);
        solver = new CameraSolver(geo, style, rng);
        plan = new Plan { Conversation = doc.Conversation, Pcc = doc.LocPackage, Main = doc.MainPackage, Seed = seed, StyleBuilt = style.BuiltUtc, Spec = spec, StageTag = doc.Stage?.Tag, OwnerTag = doc.OwnerTag };
        beats = spec.Beats.Count > 0 ? spec.Beats : [new BeatSpec { Intimacy = "personal" }];
    }

    /// <summary>Loads everything the spec names and generates one plan per variant.</summary>
    public static List<Plan> Generate(Spec spec, ulong seed, int variants, Action<string> log)
    {
        var style = StyleModel.Load();
        var doc = DialogueReader.Read(spec.Pcc ?? throw new UsageException("spec.pcc (LOC package) is required"),
                                      spec.Conversation ?? throw new UsageException("spec.conversation is required"), spec.Main);
        foreach (var w in doc.Warnings) log("dialogue: " + w);
        if (doc.Stage == null) throw new UsageException("the conversation's BioStage was not found (check spec.main): actors cannot be pinned between nodes without it");
        var stageCentre = doc.Stage.Bones.Where(b => b.IsNode).Select(b => b.World).DefaultIfEmpty(doc.Stage.Origin).Aggregate(Vector3.Zero, (a, b) => a + b)
                          / Math.Max(1, doc.Stage.Bones.Count(b => b.IsNode));
        Vector3 centre = spec.Area is { } area && area.Contains(',') ? Verbs.ParseVec(area) : stageCentre;
        var excludes = spec.Exclude.Select(GeoExclude.Parse).ToList();
        if (spec.Level.Count == 0) throw new UsageException("spec.level: list the level packages the scene happens in");
        log($"loading geometry around {centre} from {string.Join(", ", spec.Level)}");
        var geo = Geometry.Load(spec.Level, centre, 1100, excludes);
        var probe = LevelProbe.Run(spec.Level, centre, 700, excludes, null, doc.Stage, geo);
        var list = new List<Plan>();
        for (int v = 0; v < Math.Max(1, variants); v++)
        {
            var p = new Planner(spec, style, doc, geo, probe, seed + (ulong)v, log).Run();
            list.Add(p);
        }
        Clips.SaveRoots();
        return list;
    }

    Plan Run()
    {
        SetupCast();
        AssignBeats();
        SetupMarks();
        StageMoments();
        AllocateBones();
        GenerateNodes();
        foreach (var (name, m) in marks)
            plan.Marks[name] = new MarkPlan { Pos = MathX.A(m.Pos), Yaw = MathF.Round(m.Yaw ?? 0, 1), Bone = m.Bone, Pinned = m.Pinned };
        foreach (var (k, v) in actors) plan.Actors[k] = v;
        plan.Notes.Add($"camera solver: {solver.Attempts} framings tried, {solver.Rejected} rejected" +
                       (solver.Reasons.Count > 0 ? " (" + string.Join("; ", solver.Reasons.OrderByDescending(r => r.Value).Take(5).Select(r => $"{r.Key} {r.Value}")) + ")" : ""));
        return plan;
    }

    // ------------------------------------------------------------------ cast, beats, marks

    void SetupCast()
    {
        foreach (var n in doc.Nodes)
            foreach (var t in new[] { n.Speaker, n.Listener })
                if (!string.IsNullOrEmpty(t) && !cast.Contains(t, StringComparer.OrdinalIgnoreCase)) cast.Add(t);
        foreach (var tag in cast)
        {
            spec.Cast.TryGetValue(tag, out var cm);
            if (cm == null && tag.Equals(doc.OwnerTag, StringComparison.OrdinalIgnoreCase)) spec.Cast.TryGetValue("Owner", out cm);
            actors[tag] = new ActorInfo { Eye = cm?.Eye ?? (tag == "Player" ? PlayerEye : NpcEye), Skeleton = cm?.Skeleton ?? "HMM" };
        }
        if (cast.Count < 2) plan.Notes.Add("only one speaking actor: shots will be singles on them");
    }

    string ResolveTag(string tag) =>
        tag.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? doc.OwnerTag
        : cast.FirstOrDefault(c => c.Equals(tag, StringComparison.OrdinalIgnoreCase)) ?? throw new UsageException($"'{tag}' is not an actor in {doc.Conversation} (cast: {string.Join(", ", cast)})");

    /// <summary>Beat ranges expand along the dialogue flow; every other node inherits the beat of the node before it.</summary>
    void AssignBeats()
    {
        for (int b = 0; b < beats.Count; b++)
            foreach (var token in beats[b].Nodes)
                foreach (var id in Expand(token)) beatOf[id] = b;
        foreach (var id in FlowOrder())
        {
            if (beatOf.ContainsKey(id)) continue;
            var n = doc.Node(id);
            var pred = n.Prev.FirstOrDefault(beatOf.ContainsKey);
            beatOf[id] = pred != null ? beatOf[pred] : 0;
        }
    }

    IEnumerable<string> Expand(string token)
    {
        var parts = token.Split(["..", "-"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 1) { if (doc.Node(parts[0]) == null) throw new UsageException($"beat node {parts[0]} is not in the conversation"); return parts; }
        string from = parts[0], to = parts[1];
        if (doc.Node(from) == null || doc.Node(to) == null) throw new UsageException($"beat range {token}: unknown node");
        var fwd = Reach(from, n => n.Next); var back = Reach(to, n => n.Prev);
        var both = fwd.Where(back.Contains).ToList();
        if (both.Count == 0) throw new UsageException($"beat range {token}: {to} is not reachable from {from}");
        return both;
    }

    HashSet<string> Reach(string start, Func<NodeInfo, List<string>> edges)
    {
        var seen = new HashSet<string> { start }; var q = new Queue<string>(); q.Enqueue(start);
        while (q.Count > 0) foreach (var nx in edges(doc.Node(q.Dequeue())) ?? []) if (doc.Node(nx) != null && seen.Add(nx)) q.Enqueue(nx);
        return seen;
    }

    /// <summary>Breadth-first from the start nodes, then anything unreachable.</summary>
    List<string> FlowOrder()
    {
        var order = new List<string>(); var seen = new HashSet<string>(); var q = new Queue<string>(doc.StartNodes);
        while (q.Count > 0)
        {
            var id = q.Dequeue();
            if (doc.Node(id) == null || !seen.Add(id)) continue;
            order.Add(id);
            foreach (var nx in doc.Node(id).Next) q.Enqueue(nx);
        }
        order.AddRange(doc.Nodes.Select(n => n.Id).Where(seen.Add));
        return order;
    }

    void SetupMarks()
    {
        foreach (var (name, ms) in spec.Marks)
        {
            Vector3 pos;
            if (ms.Bone != null)
            {
                var bone = doc.Stage.Bones.FirstOrDefault(b => b.IsNode && b.Name.Equals(ms.Bone, StringComparison.OrdinalIgnoreCase))
                           ?? throw new UsageException($"mark {name}: the stage has no actor bone {ms.Bone} ({string.Join(", ", doc.Stage.Bones.Where(b => b.IsNode).Select(b => b.Name))})");
                var snapped = SnapPawn(bone.World);
                marks[name] = new Mark { Name = name, Pos = new Vector3(bone.World.X, bone.World.Y, snapped.Z), Yaw = ms.Yaw, Facing = ms.Facing, Bone = bone.Name, Pinned = true };
                continue;
            }
            if (ms.Spot != null)
            {
                var spot = probe.Spots.FirstOrDefault(s => s.Id.Equals(ms.Spot, StringComparison.OrdinalIgnoreCase))
                           ?? throw new UsageException($"mark {name}: no probe spot {ms.Spot}");
                pos = V(spot.Pos);
            }
            else if (ms.Pos is { Length: >= 2 }) pos = SnapPawn(new Vector3(ms.Pos[0], ms.Pos[1], ms.Pos.Length > 2 ? ms.Pos[2] : probe.PawnZ));
            else throw new UsageException($"mark {name}: give pos or spot");
            if (!Capsule(pos)) plan.Notes.Add($"mark {name} at {Fmt(pos)}: geometry within a body's width (check the probe map)");
            marks[name] = new Mark { Name = name, Pos = pos, Yaw = ms.Yaw, Facing = ms.Facing };
        }
        // Opening blocking: actors the first beat doesn't place get marks from BioWare's spacing for its intimacy.
        var first = beats[beatOf.GetValueOrDefault(FlowOrder().First())];
        var placed = (first.Blocking ?? new()).ToDictionary(k => ResolveTag(k.Key), k => k.Value);
        foreach (var (actor, mark) in placed)
            if (!marks.ContainsKey(mark)) throw new UsageException($"beat blocking puts {actor} on unknown mark '{mark}'");
        var missing = cast.Where(c => !placed.ContainsKey(c)).ToList();
        if (missing.Count > 0) AutoBlock(missing, placed, first.Intimacy);
        openingBlocking = cast.ToDictionary(c => c, c => placed.TryGetValue(c, out var m) ? m : "auto_" + c);
    }

    Dictionary<string, string> openingBlocking;

    static (float Lo, float Hi) Band(string intimacy) => (intimacy ?? "personal").ToLowerInvariant() switch
    {
        "intimate" => (40, 80),
        "close" => (65, 115),
        "social" => (150, 260),
        _ => (100, 170),
    };

    /// <summary>Places actors with BioWare's conversational spacing and facing, where there is floor and room for cameras.</summary>
    void AutoBlock(List<string> missing, Dictionary<string, string> placed, string intimacy)
    {
        var (lo, hi) = Band(intimacy);
        bool romance = doc.Conversation.Contains("rom", StringComparison.OrdinalIgnoreCase);
        var samples = style.Blocking.Samples.Where(s => s.D >= lo && s.D <= hi).ToList();
        var pref = samples.Where(s => s.Romance == romance).ToList();
        if (pref.Count >= 10) samples = pref;
        var sample = samples.Count > 0 ? samples[rng.Int(samples.Count)] : new BlockSample { D = (lo + hi) / 2 };
        float D = sample.D;
        Vector3 area = spec.Area is { } a && !a.Contains(',') ? V(probe.Spots.FirstOrDefault(s => s.Id.Equals(a, StringComparison.OrdinalIgnoreCase))?.Pos ?? probe.Center)
                       : V(probe.Center);
        // Anchor: an already placed actor, else candidate centres from the probe.
        var anchors = placed.Count > 0 ? [marks[placed.Values.First()].Pos]
            : probe.Spots.Select(s => V(s.Pos)).Where(p => MathX.FlatDist(p, area) < 450).OrderBy(p => MathX.FlatDist(p, area)).Take(14).Prepend(SnapPawn(area)).ToList();
        string a0 = missing[0], a1 = missing.Count > 1 ? missing[1] : null;
        (Vector3 P0, Vector3 P1, float Axis, float Score) best = default; best.Score = float.MinValue;
        foreach (var c in anchors)
            for (float axis = 0; axis < 360; axis += 15)
            {
                Vector3 p0, p1;
                if (placed.Count > 0) { p1 = c; p0 = SnapPawn(c + MathX.Dir(axis) * D); }
                else { p0 = SnapPawn(c - MathX.Dir(axis) * D / 2); p1 = SnapPawn(c + MathX.Dir(axis) * D / 2); }
                if (MathF.Abs(p0.Z - probe.PawnZ) > 25 || MathF.Abs(p1.Z - probe.PawnZ) > 25) continue;
                if (!Capsule(p0) || (a1 != null || placed.Count > 0) && !Capsule(p1)) continue;
                float score = CameraRoom(p0, p1) - 0.25f * MathX.FlatDist((p0 + p1) / 2, area) / 10;
                if (score > best.Score) best = (p0, p1, axis, score);
            }
        if (best.Score == float.MinValue) throw new UsageException($"no free floor for a {intimacy ?? "personal"} conversation near {Fmt(area)}: give marks in the spec (see the probe map)");
        marks["auto_" + a0] = new Mark { Name = "auto_" + a0, Pos = best.P0 };
        if (a1 != null) marks["auto_" + a1] = new Mark { Name = "auto_" + a1, Pos = best.P1 };
        plan.Notes.Add($"auto blocking: {D:0} cm apart ({intimacy ?? "personal"}), camera room score {best.Score:0.0}");
        // Further actors: beside the pair, facing its middle.
        var mid = (best.P0 + best.P1) / 2; var perp = MathX.Dir(best.Axis + 90);
        for (int i = 2; i < missing.Count; i++)
        {
            Vector3 p = default; bool ok = false;
            foreach (float s in new[] { 1f, -1f })
                foreach (float d in new[] { D * 0.9f, D * 1.2f, D * 1.5f })
                {
                    p = SnapPawn(mid + perp * s * d);
                    if (Capsule(p) && MathF.Abs(p.Z - probe.PawnZ) < 25) { ok = true; break; }
                }
            if (!ok) plan.Notes.Add($"no clear floor for {missing[i]} beside the pair; placed anyway");
            marks["auto_" + missing[i]] = new Mark { Name = "auto_" + missing[i], Pos = p };
        }
    }

    /// <summary>How much clear, unobstructed space there is for cameras on both sides of the line between two actors.</summary>
    float CameraRoom(Vector3 a, Vector3 b)
    {
        if (geo == null) return 0;
        Vector3 eA = a + new Vector3(0, 0, NpcEye), eB = b + new Vector3(0, 0, NpcEye);
        Vector3 u = Vector3.Normalize(MathX.Flat(eB - eA)); Vector3 v = new(-u.Y, u.X, 0);
        float total = 0, worst = float.MaxValue;
        foreach (int side in new[] { 1, -1 })
        {
            float ok = 0;
            foreach (float along in new[] { -0.4f, 0.2f, 0.5f, 0.8f, 1.4f })
                foreach (float off in new[] { 110f, 180f, 260f })
                {
                    var cam = Vector3.Lerp(eA, eB, along) + v * side * off + new Vector3(0, 0, -5);
                    if (geo.CameraClearance(cam) >= 25 && geo.LineOfSight(cam, eA) && geo.LineOfSight(cam, eB)) ok++;
                }
            total += ok; worst = MathF.Min(worst, ok);
        }
        return total + worst;
    }

    void AllocateBones()
    {
        // Pinned marks keep their bone where it is (kept nodes stand actors on it); the rest take the free bones.
        var pinned = marks.Values.Where(m => m.Pinned).Select(m => m.Bone).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = doc.Stage.Bones.Where(b => b.IsNode && !pinned.Contains(b.Name)).Select(b => b.Name).ToList();
        var order = marks.Values.Where(m => !m.Pinned).OrderBy(m => m.Name.StartsWith("auto_") ? 0 : 1).ToList();
        if (order.Count > free.Count)
            throw new UsageException($"{order.Count} marks but the stage {doc.Stage.Tag} has only {free.Count} actor bones ({string.Join(", ", free)}): use fewer marks");
        for (int i = 0; i < order.Count; i++) order[i].Bone = free[i];
    }

    // ------------------------------------------------------------------ nodes

    void GenerateNodes()
    {
        var states = new Dictionary<string, FlowState>();
        var keep = new HashSet<string>(spec.Keep);
        var reachable = new HashSet<string>(doc.StartNodes.Where(s => doc.Node(s) != null).SelectMany(s => Reach(s, x => x.Next)));
        var opening = new FlowState { At = new(openingBlocking) };
        foreach (var id in FlowOrder())
        {
            var n = doc.Node(id);
            if (!reachable.Contains(id))
            {
                // Leftovers no start node leads to never play: leave them exactly as they are.
                plan.Nodes.Add(new NodePlan { Id = id, Speaker = n.Speaker, Listener = n.Listener, Text = n.Text, Keep = true, Beat = beatOf[id], Notes = { "unreachable from the start nodes: left as is" } });
                continue;
            }
            var pred = n.Prev.FirstOrDefault(states.ContainsKey);
            var start = pred != null ? states[pred].Copy() : opening.Copy();
            // Several ways in, or the player just chose from the wheel: always a fresh shot.
            if (n.Prev.Count > 1 || (pred != null && doc.Node(pred).Next.Count > 1)) start.EndCam = null;
            if (n.IsReply && n.InterpData == null)
            {
                // A reply with no matinee passes straight through to the next entry: nothing plays, nothing to direct.
                plan.Nodes.Add(new NodePlan { Id = id, Speaker = n.Speaker, Listener = n.Listener, Text = n.Text, Keep = true, Beat = beatOf[id], Notes = { "pass-through reply (no matinee)" } });
                states[id] = start;
                continue;
            }
            if (keep.Contains(id))
            {
                plan.Nodes.Add(new NodePlan { Id = id, Speaker = n.Speaker, Listener = n.Listener, Text = n.Text, Keep = true, Length = n.Length, Beat = beatOf[id] });
                start.EndCam = null;
                states[id] = start;
                continue;
            }
            var (np, end) = PlanNode(n, start);
            plan.Nodes.Add(np);
            states[id] = end;
        }
    }

    (NodePlan, FlowState) PlanNode(NodeInfo n, FlowState start)
    {
        int b = beatOf[n.Id];
        var beat = beats[b];
        var st = start.Copy();
        string mood = Mood.Classify(n.Text, n.StageDirection);
        // The beat's mood is the director's reading of the whole scene: a line keeps its own mood only within the same
        // family (a single word like "damn" must not turn a tender line angry).
        string beatMood = beat.Mood?.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(Mood.All.Contains);
        if (beatMood != null && (mood == "neutral" || Mood.Family(mood) != Mood.Family(beatMood))) mood = beatMood;
        var np = new NodePlan
        {
            Id = n.Id, Speaker = n.Speaker, Listener = n.Listener, Text = n.Text, Mood = mood, Intimacy = beat.Intimacy ?? "personal", Beat = b,
            CreateMatinee = n.InterpData == null,
        };
        np.Length = n.InterpData != null && n.Length > 0.3f ? n.Length
            : MathF.Max(n.Text is { Length: > 0 } ? 1.5f : 1.0f, (n.SpeechEnd ?? 0) + 0.5f);
        np.SpeechStart = n.Phrases is { Count: > 0 } ? n.Phrases[0].Start : n.VoStart;
        np.SpeechEnd = n.SpeechEnd ?? (n.Text is { Length: > 0 } ? np.Length - 0.3f : np.SpeechStart);
        if (np.CreateMatinee) np.Notes.Add($"no matinee: one will be created ({np.Length:0.0}s)");

        // Blocking for this node: the beat's assignments on entering a new beat, else where the flow left everyone.
        bool newBeat = st.Beat != b;
        if (newBeat && beat.Blocking != null)
            foreach (var (actor, mark) in beat.Blocking)
            {
                string tag = ResolveTag(actor);
                if (!marks.ContainsKey(mark)) throw new UsageException($"beat {b}: unknown mark '{mark}'");
                if (st.At.GetValueOrDefault(tag) != mark && !beat.Walks.Any(w => ResolveTag(w.Who) == tag))
                {
                    np.Notes.Add($"{tag} moves to {mark} on the cut into {n.Id}");
                    st.EndCam = null;
                }
                st.At[tag] = mark;
            }
        var walks = new Dictionary<string, WalkPlan>();
        foreach (var w in beat.Walks.Where(w => w.Node == n.Id || (w.Node == null && newBeat)))
        {
            string tag = ResolveTag(w.Who);
            if (!marks.ContainsKey(w.To)) throw new UsageException($"walk: unknown mark '{w.To}'");
            string from = start.At.GetValueOrDefault(tag);
            st.At[tag] = w.To;
            var wp = from == null || from == w.To ? null : PlanWalk(tag, from, w.To, st, np);
            if (wp != null) walks[tag] = wp;
        }
        if (walks.Count > 0) st.EndCam = null;

        // Facing: towards the other actors of this node, with BioWare's habitual offsets (fixed for the beat).
        var yaw = new Dictionary<string, float>();
        foreach (var a in cast)
        {
            var m = marks[st.At[a]];
            if (m.Yaw is { } fixedYaw) { yaw[a] = fixedYaw; continue; }
            if (m.Facing != null && marks.TryGetValue(m.Facing, out var fm)) { yaw[a] = MathX.YawOf(fm.Pos - m.Pos); continue; }
            string focus = a == n.Speaker ? n.Listener : n.Speaker;
            var others = (focus != null && focus != a ? [focus] : cast.Where(c => c != a)).Select(c => marks[st.At[c]].Pos).ToList();
            if (others.Count == 0) { yaw[a] = 0; continue; }
            var target = others.Aggregate(Vector3.Zero, (x, y) => x + y) / others.Count;
            yaw[a] = MathX.Wrap(MathX.YawOf(target - m.Pos) + FacingOffset(b, a));
        }
        // Keep a listener turned to whoever they faced last if they are not part of this exchange (less pivoting).
        foreach (var a in cast)
        {
            var key = new List<ActorKey> { new() { T = 0, Pos = MathX.A(marks[st.At[a]].Pos), Yaw = MathF.Round(yaw[a], 1) } };
            var facing = new FacingKey { T = 0, Mark = st.At[a], Bone = marks[st.At[a]].Bone, Yaw = MathF.Round(yaw[a], 1) };
            if (walks.TryGetValue(a, out var w))
            {
                w.FinalYaw = yaw[a];
                key = [new() { T = 0, Pos = MathX.A(w.Dest), Yaw = MathF.Round(w.Yaw, 1) }];
                if (MathF.Abs(MathX.Wrap(w.Yaw - w.FinalYaw)) > 0.5f)
                {
                    key.Add(new() { T = MathF.Round(w.Arrive, 3), Pos = MathX.A(w.Dest), Yaw = MathF.Round(w.Yaw, 1) });
                    key.Add(new() { T = MathF.Round(MathF.Min(w.Arrive + 0.9f, np.Length - 0.05f), 3), Pos = MathX.A(w.Dest), Yaw = MathF.Round(w.FinalYaw, 1) });
                }
            }
            np.ActorKeys[a] = key;
            np.Facing[a] = [facing];
        }
        if (newBeat && b > 0 && rng.Chance(style.Editing.LineCross)) st.Sides.Clear();

        Bodies BodiesAt(float t)
        {
            var bodies = new Bodies();
            foreach (var a in cast)
            {
                Vector3 o = walks.TryGetValue(a, out var w) ? w.Visual(t) : marks[st.At[a]].Pos;
                bodies.At[a] = (o, o + new Vector3(0, 0, actors[a].Eye));
                if (w == null || t >= w.Arrive + 0.9f) bodies.Yaw[a] = yaw[a]; // mid-walk the clip turns them: no face rule
            }
            return bodies;
        }

        var moment = spec.Moments.FirstOrDefault(m => m.Node.Equals(n.Id, StringComparison.OrdinalIgnoreCase));
        if (moment != null) PlanMomentShots(n, np, st, moment, BodiesAt);
        else PlanCoverage(n, np, st, BodiesAt, walks);
        PlanPerformance(n, np, st, beat, newBeat, walks);
        if (moment != null) PlanMomentPerformance(np, moment);
        np.Novelty = Novelty(np, yaw);
        st.Beat = b;
        return (np, st);
    }

    float FacingOffset(int beat, string actor)
    {
        if (!beatFacingOffset.TryGetValue(beat, out var d)) beatFacingOffset[beat] = d = new();
        if (!d.TryGetValue(actor, out var off))
        {
            var s = style.Blocking.Samples;
            off = s.Count == 0 ? 0 : Math.Clamp(s[rng.Int(s.Count)].FaceA, -20, 20);
            d[actor] = off;
        }
        return off;
    }

    // ------------------------------------------------------------------ editing and cameras

    void PlanShots(NodeInfo n, NodePlan np, FlowState st, BeatSpec beat, Func<float, Bodies> bodiesAt, Dictionary<string, WalkPlan> walks)
    {
        var ed = style.Editing;
        float L = np.Length;
        string kind = n.IsReply ? "R" : "E";
        string speaker = n.Speaker, listener = n.Listener != n.Speaker ? n.Listener : null;
        listener ??= cast.FirstOrDefault(c => c != speaker);

        // Hold across the node boundary: BioWare often lets the camera run on into the next line.
        bool hold = st.EndCam != null && !st.EndHeld && walks.Count == 0 && rng.Chance(ed.HoldAcrossNodes) && (st.EndSubject == speaker || st.EndSubject == listener);

        // How many shots, and where the cuts fall relative to the speech.
        var hist = ed.ShotCounts.GetValueOrDefault($"{kind}|{Shots.Bin(ed.LengthBins, L)}");
        int count = hist == null ? 1 : Math.Max(1, rng.Weighted(hist.Select((c, i) => i == 0 ? 0f : c).ToList()));
        count = Math.Clamp(count, 1, Math.Max(1, (int)(L / 1.4f)));
        // A frame held over from the previous line on the listener cuts to the speaker within a longer line.
        if (hold && st.EndSubject != speaker && L >= 3f) count = Math.Max(count, 2);
        var cuts = CutTimes(n, np, count);
        // A walk is covered by its own wide shot; cut once the walker has arrived (BioWare's walk-in pattern).
        if (walks.Count > 0)
        {
            float arrive = walks.Values.Max(w => w.Arrive) + 0.3f;
            cuts.RemoveAll(c => c < arrive + 1.0f);
            if (arrive < L - 1.2f) cuts.Insert(0, MathF.Round(arrive, 3));
        }
        var times = new List<float> { 0 }; times.AddRange(cuts); times.Add(L);

        string prevState = st.EndState;
        for (int i = 0; i < times.Count - 1; i++)
        {
            float t0 = times[i], t1 = times[i + 1];
            ShotPlan shot = null;
            if (i == 0 && hold)
            {
                var held = new Setup { Start = st.EndCam.Clone(), Key = st.EndState + "@" + st.EndSubject };
                var scr = MathX.Project(held.Start.Pos, held.Start.Pitch, held.Start.Yaw, held.Start.Fov, bodiesAt(0).Eye(st.EndSubject));
                if (scr is { } s) { held.Sx = s.X; held.Sy = s.Y; }
                string[] parts = st.EndState.Split(':');
                string subj = st.EndSubject, partner = subj == speaker ? listener : speaker;
                if (solver.ValidOverTime(held, subj, partner, parts[1], bodiesAt, t0, t1, out _))
                {
                    string role = subj == speaker ? "speaker" : "listener";
                    shot = MakeShot(held, Shots.State(role, parts[1], parts[2]), subj, t0, t1, bodiesAt);
                    shot.Held = true;
                }
            }
            shot ??= SolveShot(n, np, st, beat, i == 0 ? prevState : null, i == 0, prevState, speaker, listener, bodiesAt, t0, t1, walks);
            if (shot == null)
            {
                if (np.Shots.Count > 0) { np.Shots[^1].End = t1; np.Notes.Add($"no valid camera for the shot at {t0:0.0}s: previous shot extended"); continue; }
                throw new InvalidOperationException($"{n.Id}: no valid camera found for any framing (check marks and level exclusions)");
            }
            np.Shots.Add(shot);
            prevState = Shots.State(shot.Role, shot.Type, shot.Size);
        }
        FinishShots(np, st, bodiesAt);
    }

    /// <summary>What the next node inherits from the last shot, and depth of field per shot.</summary>
    void FinishShots(NodePlan np, FlowState st, Func<float, Bodies> bodiesAt)
    {
        var last = np.Shots[^1];
        st.EndHeld = np.Shots.Count == 1 && last.Held; // never hold the same frame across three lines
        st.EndState = Shots.State(last.Role, last.Type, last.Size);
        st.EndSubject = last.Subject;
        var lk = last.Keys[^1];
        st.EndCam = new Pose { Pos = V(lk.Pos), Pitch = lk.Rot[1], Yaw = lk.Rot[2], Fov = lk.Fov };

        // Depth of field per shot, BioWare's median settings for the shot size.
        foreach (var s in np.Shots)
        {
            if (!style.Dof.TryGetValue(s.Size, out var d) && !style.Dof.TryGetValue("any", out d)) continue;
            if (d.Enabled < 0.5f) continue;
            var k = s.Keys[0];
            float focus = Vector3.Distance(V(k.Pos), bodiesAt(s.Start).Eye(s.Subject));
            np.Dof.Add(new DofKey
            {
                T = s.Start, Focus = MathF.Round(focus, 1), Inner = MathF.Round(focus * Nz(d.InnerRatio, 0.25f), 1), Blur = Nz(d.BlurKernel, 2),
                Falloff = Nz(d.Falloff, 1), MaxNear = Nz(d.MaxNear, 1), MaxFar = Nz(d.MaxFar, 1),
            });
        }
    }

    ShotPlan SolveShot(NodeInfo n, NodePlan np, FlowState st, BeatSpec beat, string fromState, bool first, string prevInNode,
                       string speaker, string listener, Func<float, Bodies> bodiesAt, float t0, float t1, Dictionary<string, WalkPlan> walks)
    {
        var ed = style.Editing;
        string kind = n.IsReply ? "R" : "E";
        Dictionary<string, int> table = null;
        if (first && fromState != null) ed.Inter.TryGetValue(fromState, out table);
        if (first && (table == null || table.Values.Sum() < 20))
            table = ed.First.GetValueOrDefault($"{kind}|{np.Mood}") is { } f && f.Values.Sum() >= 20 ? f
                : Merge(ed.First.Where(k => k.Key.StartsWith(kind + "|")).Select(k => k.Value));
        if (!first && prevInNode != null) ed.Intra.TryGetValue(prevInNode, out table);
        table ??= ed.States;
        var allowed = new HashSet<string>(beat.Allow.Count > 0 ? beat.Allow : Shots.Sizes);
        foreach (var x in beat.Avoid) allowed.Remove(x);
        // Someone walking during this shot: BioWare frames the move medium or wider, never a close-up chasing a face.
        if (walks.Values.Any(w => w.Arrive > t0 + 0.2f) && allowed.Overlaps(["MS", "MWS", "FS", "WS"])) allowed.IntersectWith(["MS", "MWS", "FS", "WS"]);
        var options = Candidates(table, allowed, listener != null).ToList();
        if (options.Sum(o => o.W) < 1) options = Candidates(ed.States, allowed, listener != null).ToList();
        var tried = new HashSet<string>();
        bool reuseRoll = rng.Chance(ed.SetupReuse);
        string where = string.Join(";", cast.Select(c => st.At[c])) + (walks.Count > 0 ? "|walk" + n.Id : "");
        for (int attempt = 0; attempt < 10 && options.Count > tried.Count; attempt++)
        {
            var pool = options.Where(o => !tried.Contains(o.State)).ToList();
            var pick = pool[rng.Weighted(pool.Select(o => o.State == prevInNode ? o.W * 0.3f : o.W).ToList())];
            tried.Add(pick.State);
            var (role, type, size) = Split(pick.State);
            string subject = role == "speaker" ? speaker : listener;
            string partner = role == "speaker" ? listener : speaker;
            if (subject == null) continue;
            string pairKey = partner == null ? subject : string.Join("|", new[] { subject, partner }.Order(StringComparer.Ordinal));
            string lineA = pairKey.Split('|')[0];
            int side = st.Sides.GetValueOrDefault(pairKey);

            Setup setup = null; bool reused = false;
            if (reuseRoll)
            {
                var prior = usedSetups.LastOrDefault(u => u.Key == pick.State + "@" + subject && u.Where == where && u.Beat == np.Beat);
                if (prior.Setup != null)
                {
                    var still = new Setup { Key = prior.Key, Start = prior.Setup.Start.Clone(), Sample = prior.Setup.Sample, Sx = prior.Setup.Sx, Sy = prior.Setup.Sy, Mirrored = prior.Setup.Mirrored };
                    if (solver.ValidOverTime(still, subject, partner, type, bodiesAt, t0, t1, out _)) { setup = still; reused = true; }
                }
            }
            if (setup == null)
            {
                bool walking = walks.Count > 0;
                setup = solver.Solve(role, type, size, np.Mood, subject, partner, lineA, side, bodiesAt, t0, t1, allowMove: !walking, recentConvs);
            }
            if (setup == null) continue;
            if (setup.Sample != null) { recentConvs.Add(setup.Sample.Conv); if (recentConvs.Count > 12) recentConvs.Remove(recentConvs.First()); }
            if (partner != null)
            {
                var b0 = bodiesAt(t0);
                Vector3 eA = b0.Eye(lineA), eB = b0.Eye(lineA == subject ? partner : subject);
                Vector3 u = MathX.Flat(eB - eA); Vector3 v = new(-u.Y, u.X, 0);
                st.Sides[pairKey] = MathF.Sign(Vector3.Dot(setup.Start.Pos - eA, v));
            }
            if (!reused) usedSetups.Add((pick.State + "@" + subject, setup, where, np.Beat));
            var shot = MakeShot(setup, pick.State, subject, t0, t1, bodiesAt);
            shot.Reused = reused;
            return shot;
        }
        return null;
    }

    ShotPlan MakeShot(Setup setup, string state, string subject, float t0, float t1, Func<float, Bodies> bodiesAt)
    {
        var (role, type, size) = Split(state);
        var shot = new ShotPlan
        {
            Start = MathF.Round(t0, 3), End = MathF.Round(t1, 3), Subject = subject, Role = role, Type = type, Size = size,
            Move = setup.End != null ? setup.Move : "static", Setup = setup.Key, Profile = setup.Profile, Mirrored = setup.Mirrored,
            Screen = [MathF.Round(setup.Sx, 3), MathF.Round(setup.Sy, 3)],
        };
        // A subject that walks makes even a static setup pan: key it densely so the curve follows them.
        bool moving = setup.End != null || bodiesAt(t0).At[subject].Origin != bodiesAt(t1).At[subject].Origin;
        int steps = moving ? Math.Clamp((int)MathF.Ceiling((t1 - t0) / 0.3f), 4, 20) : 0;
        for (int k = 0; k <= steps; k++)
        {
            float t = steps == 0 ? t0 : t0 + (t1 - t0) * k / steps;
            var p = solver.PoseAt(setup, subject, bodiesAt, t0, t1, t);
            shot.Keys.Add(new CamKey { T = MathF.Round(t, 3), Pos = MathX.A(p.Pos), Rot = [0, MathF.Round(p.Pitch, 2), MathF.Round(p.Yaw, 2)], Fov = MathF.Round(p.Fov, 2) });
        }
        shot.Fov = shot.Keys[0].Fov; shot.FovEnd = shot.Keys[^1].Fov;
        return shot;
    }

    IEnumerable<(string State, float W)> Candidates(Dictionary<string, int> table, HashSet<string> sizes, bool hasListener)
    {
        rareBelow ??= style.Editing.States.Values.Sum() * 0.002f;
        foreach (var (state, c) in table)
        {
            if (style.Editing.States.GetValueOrDefault(state) < rareBelow) continue; // framings BioWare almost never used
            var (role, type, size) = Split(state);
            if (role is not ("speaker" or "listener") || !sizes.Contains(size) || !Shots.Types.Contains(type)) continue;
            if (!hasListener && (role != "speaker" || type != "single")) continue;
            yield return (state, c);
        }
    }

    float? rareBelow;

    static Dictionary<string, int> Merge(IEnumerable<Dictionary<string, int>> tables)
    {
        var d = new Dictionary<string, int>();
        foreach (var t in tables) foreach (var (k, v) in t) d[k] = d.GetValueOrDefault(k) + v;
        return d;
    }

    static (string Role, string Type, string Size) Split(string state)
    {
        var p = state.Split(':');
        return (p[0], p.Length > 1 ? p[1] : "single", p.Length > 2 ? p[2] : "MS");
    }

    /// <summary>Internal cut times: BioWare's normalised cut positions, then placed against phrase breaks the way BioWare cuts.</summary>
    List<float> CutTimes(NodeInfo n, NodePlan np, int count)
    {
        var ed = style.Editing;
        float L = np.Length;
        var phrases = n.Phrases ?? [];
        for (; count > 1; count--)
        {
            if (!ed.CutPositions.TryGetValue(count.ToString(), out var samples) || samples.Count == 0) continue;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                var pos = samples[rng.Int(samples.Count)];
                var cuts = new List<float>();
                foreach (var c in pos)
                {
                    float t = c * L + rng.Gauss() * 0.03f * L;
                    if (phrases.Count > 0)
                    {
                        float r = rng.Float();
                        if (r < ed.AfterSpeechCutRate && phrases[^1].End < L - 1) t = phrases[^1].End + MathF.Abs(Offset());
                        else if (r < ed.AfterSpeechCutRate + ed.GapCutRate && phrases.Count > 1)
                        {
                            // Into the nearest pause between phrases.
                            int j = Enumerable.Range(0, phrases.Count - 1).OrderBy(k => MathF.Abs(phrases[k].End - t)).First();
                            float gapStart = phrases[j].End, gapEnd = phrases[j + 1].Start;
                            t = Math.Clamp(gapStart + Offset(), gapStart - 0.15f, MathF.Max(gapStart, gapEnd - 0.05f));
                        }
                    }
                    cuts.Add(MathF.Round(t, 3));
                }
                cuts.Sort();
                var all = new List<float> { 0 }; all.AddRange(cuts); all.Add(L);
                bool ok = true;
                for (int k = 1; k < all.Count && ok; k++) ok = all[k] - all[k - 1] >= 1.1f;
                if (ok) return cuts;
            }
        }
        return [];

        float Offset() => ed.CutOffsetFromPhraseEnd.Count == 0 ? 0.2f : Math.Clamp(ed.CutOffsetFromPhraseEnd[rng.Int(ed.CutOffsetFromPhraseEnd.Count)], -0.4f, 0.8f);
    }

    // ------------------------------------------------------------------ walks

    /// <summary>
    /// BioWare enter-walk clips (walk in, turn, stop on the actor origin facing forward): the actor is keyed on the
    /// destination for the whole node and the clip's root motion carries the visible body from the previous mark.
    /// The clip, start offset and facing are searched so the visible start lands on the previous mark along clear floor.
    /// </summary>
    WalkPlan PlanWalk(string who, string from, string to, FlowState st, NodePlan np)
    {
        string skel = actors[who].Skeleton;
        // Clips that walk in and stop on the actor's origin: the DL enter-walks, the tail of the long wander walk
        // (a short approach that decelerates into a stop) and the half-turn steps.
        var families = new List<(string Set, string Anim)>();
        foreach (var (set, prefix) in new[] { ($"{skel}_DL_Turns", "DL_EnterWalk"), ($"{skel}_AM_Wander", "Wander_LongWalkEnter"), ($"{skel}_DL_Turns", "HalfTurn180") })
            foreach (var nm in Clips.Search(nm => nm.StartsWith(set + "_" + prefix, StringComparison.OrdinalIgnoreCase)))
                if (!nm.EndsWith("_NoArms", StringComparison.OrdinalIgnoreCase)) families.Add((set, nm[(set.Length + 1)..]));
        if (families.Count == 0) { np.Notes.Add($"no {skel} enter-walk clips in the animation index: {who} moves to {to} on the cut"); return null; }
        Vector3 A = marks[from].Pos, B = marks[to].Pos;
        var others = cast.Where(c => c != who).Select(c => marks[st.At[c]].Pos).ToList();
        float wantYaw = others.Count > 0 ? MathX.YawOf(others.Aggregate(Vector3.Zero, (x, y) => x + y) / others.Count - B) : MathX.YawOf(B - A);
        WalkPlan best = null; float bestCost = float.MaxValue, reach = float.MaxValue;
        int blockedByLevel = 0, blockedByActor = 0;
        foreach (var (set, anim) in families)
        {
            var c = Clips.Root(set, anim);
            if (c == null || c.T.Length < 4 || c.At(c.Length).Length() > 20) continue; // must finish on the origin
            // The clip ends facing its own forward: arrive within 15 degrees of facing the partner, so the arrival turn
            // stays BioWare-sized (median 11 degrees) instead of a spin on the spot.
            for (float yaw = wantYaw - 15; yaw <= wantYaw + 15; yaw += 1.5f)
                for (float off = 0; off < c.Length - 1.0f; off += 0.05f)
                {
                    var start = B + MathX.Local(new Vector3(c.At(off), 0), yaw);
                    float miss0 = MathX.FlatDist(start, A);
                    reach = MathF.Min(reach, miss0);
                    // Prefer starting from a standstill (offset 0) and a small arrival turn.
                    float cost = miss0 + 0.8f * MathF.Abs(MathX.Wrap(yaw - wantYaw)) + (off > 0.1f ? 6 : 0);
                    if (cost >= bestCost || miss0 > 30) continue;
                    bool ok = true;
                    for (float ct = off; ct <= c.Length && ok; ct += 0.15f)
                    {
                        var p = B + MathX.Local(new Vector3(c.At(ct), 0), yaw);
                        if (!Capsule(p)) { ok = false; blockedByLevel++; }
                        else if (others.Any(o => MathX.FlatDist(o, p) < 55)) { ok = false; blockedByActor++; }
                    }
                    if (!ok) continue;
                    bestCost = cost;
                    best = new WalkPlan { Who = who, From = from, To = to, Set = set, Anim = anim, Clip = c, Offset = off, Yaw = yaw, Dest = B };
                }
        }
        if (best == null)
        {
            np.Notes.Add(reach > 30
                ? $"no {skel} enter-walk reaches from {from} to {to} ({MathX.FlatDist(A, B):0} cm; closest start {reach:0} cm off): {who} moves on the cut. Move the marks."
                : $"walks from {from} to {to} are blocked ({blockedByLevel} paths through level geometry, {blockedByActor} through another actor): {who} moves on the cut");
            return null;
        }
        float remaining = best.Clip.Length - best.Offset;
        // Natural pace: play at authored speed unless the line is a little short or long for it.
        best.Rate = Math.Clamp(remaining / MathF.Max(1f, np.Length - 0.8f), 0.92f, 1.08f);
        best.Arrive = remaining / best.Rate;
        float miss = MathX.FlatDist(best.Visual(0), A);
        np.Notes.Add($"{who} walks {from} -> {to} with {best.Set}.{best.Anim} (from {best.Offset:0.00}s at rate {best.Rate:0.00}, arrives {best.Arrive:0.0}s; starts {miss:0} cm from the mark)");
        if (best.Arrive > np.Length) np.Notes.Add($"{who}'s walk outlasts {np.Id} ({best.Arrive:0.0}s > {np.Length:0.0}s): they finish it on the cut");
        np.Gestures.TryAdd(who, new GesturePlan());
        np.Gestures[who].Keys.Add(new GestureKey
        {
            // A clip entered mid-stride blends in from the idle instead of popping.
            T = 0, Set = best.Set, Anim = best.Anim, Rate = MathF.Round(best.Rate, 3), StartOffset = MathF.Round(best.Offset, 3),
            BlendIn = best.Offset > 0.1f ? 0.35f : 0.15f, BlendOut = 0.4f, Why = "walk",
        });
        // The walker looks at whoever they walk to, from the first step (BioWare keys LookAt with the walk clip).
        if (others.Count > 0) np.LookAt[who] = cast.First(c => c != who);
        return best;
    }

    bool Capsule(Vector3 pawn)
    {
        if (geo == null) return true;
        if (geo.Floor(pawn + new Vector3(0, 0, 40), 300) is not { } f || MathF.Abs(f - (pawn.Z - LevelProbe.PawnAboveFloor)) > 12) return false;
        foreach (float h in new[] { -60f, 0f, 60f })
            for (int a = 0; a < 360; a += 45)
            {
                var c = pawn + new Vector3(0, 0, h);
                if (geo.Raycast(c, c + MathX.Dir(a) * 34) != null) return false;
            }
        return true;
    }

    Vector3 SnapPawn(Vector3 p)
    {
        float? f = geo?.Floor(new Vector3(p.X, p.Y, probe.FloorZ + 150), 400);
        return new Vector3(p.X, p.Y, (f ?? probe.FloorZ) + LevelProbe.PawnAboveFloor);
    }

    // ------------------------------------------------------------------ helpers

    static Vector3 V(float[] a) => new(a[0], a[1], a.Length > 2 ? a[2] : 0);
    static string Fmt(Vector3 v) => $"{v.X:0},{v.Y:0},{v.Z:0}";
    static float Nz(float v, float fallback) => float.IsNaN(v) ? fallback : v;
}
