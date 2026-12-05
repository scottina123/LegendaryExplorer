using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json.Nodes;
using LegendaryExplorerCore.Packages;
using LexCutscene.Dialogue;
using LexCutscene.Util;

namespace LexCutscene.Style;

/// <summary>Learns <see cref="StyleModel"/> from the cutscene corpus (and the game's FaceFX for speech timing).</summary>
static class StyleBuilder
{
    const float EyeHeight = 75; // corpus convention: eyes at pawn origin + 75 cm

    sealed class Conv
    {
        public int Number; public string Id, Name, File, Stage, OwnerTag; public bool Romance;
        public Dictionary<string, (Vector3 Pos, float Yaw)> Actors = new(StringComparer.OrdinalIgnoreCase);
    }

    sealed class NodeSummary
    {
        public string FirstState, LastState; public Vector3 FirstCam, LastCam; public bool HasCut0; public List<string> Next = new();
        public string LastPair, LastSide;
        public string FirstPair, FirstSide;
    }

    public static StyleModel Build(string corpusDir, bool phrases, Action<string> log)
    {
        var model = new StyleModel { BuiltUtc = DateTime.UtcNow.ToString("u") };
        var rng = new Rng(12345);

        // ---------- Conversations worth learning from: BioWare-made (file also ships outside mod folders), not ambient ----------
        var convs = new Dictionary<string, Conv>();
        int skippedMod = 0, skippedAmbient = 0;
        foreach (var c in Json.Lines(Path.Combine(corpusDir, "conversations.jsonl")))
        {
            if (c.B("isAmbient")) { skippedAmbient++; continue; }
            string file = c.S("file");
            bool vanillaFile = Env.GameFiles.TryGetValue(file, out var copies) && copies.Any(p => !p.Contains(@"\DLC_MOD_", StringComparison.OrdinalIgnoreCase));
            if (!vanillaFile) { skippedMod++; continue; }
            var conv = new Conv
            {
                Number = convs.Count, Id = c.S("id"), Name = c.S("name"), File = file, Stage = c.S("chosenStageContextId"),
                Romance = c.S("name").Contains("rom", StringComparison.OrdinalIgnoreCase),
            };
            convs[conv.Id] = conv;
        }
        log($"conversations: {convs.Count} BioWare-made (skipped {skippedMod} mod-only, {skippedAmbient} ambient)");
        model.Counts["conversations"] = convs.Count;

        var stageCtx = new Dictionary<string, JsonNode>();
        foreach (var s in Json.Lines(Path.Combine(corpusDir, "conversation_stages.jsonl"))) stageCtx[s.S("id")] = s;
        foreach (var conv in convs.Values)
        {
            if (conv.Stage == null || !stageCtx.TryGetValue(conv.Stage, out var ctx)) continue;
            conv.OwnerTag = ctx["links"]?.S("Owner");
            if (ctx["actors"] is JsonObject actors)
                foreach (var (name, a) in actors)
                    conv.Actors[name] = (MathX.V(a["position"]), (float)(a["rotation"]?[2] ?? 0));
            // Blocking from the stage slots: Owner and Player as BioWare placed them.
            if (conv.Actors.TryGetValue("Owner", out var o) && conv.Actors.TryGetValue("Player", out var p))
                AddBlock(model, o.Pos, o.Yaw, p.Pos, p.Yaw, 0, conv.Romance);
        }

        // ---------- Speech timing from FaceFX ----------
        var speech = new ConcurrentDictionary<string, (List<Phrase> Phrases, List<float> Stresses)>();
        if (phrases) ReadSpeech(convs.Values.ToList(), speech, log);
        model.Counts["nodesWithSpeechTiming"] = speech.Count;

        // ---------- Nodes ----------
        var ed = model.Editing;
        var perf = model.Performance;
        var shotLengths = new Dictionary<string, List<float>>();
        var linear = new List<float>(); var angular = new List<float>(); var fovRate = new List<float>(); var cutsPerSec = new List<float>();
        var allShotLen = new List<float>();
        var density = new Dictionary<string, List<float>>();
        var clipLists = new Dictionary<string, (List<float> In, List<float> Out, List<float> W, List<float> R, List<float> L, int OneShot, int Until)>();
        var listenerNodes = new Dictionary<string, (int Nodes, int With)>();
        var dofLists = new Dictionary<string, List<float[]>>();
        var moveCounts = new Dictionary<string, (int Moving, int Total)>();
        var summaries = new Dictionary<string, NodeSummary>();
        var seenSetups = new Dictionary<int, HashSet<(int, int, int, int)>>();
        int gapCuts = 0, phraseCuts = 0, afterCuts = 0, nodesUsed = 0, poseKeys = 0, reuse = 0, setups = 0, stressNear = 0, stressTotal = 0;

        foreach (var n in Json.Lines(Path.Combine(corpusDir, "nodes.jsonl")))
        {
            if (!convs.TryGetValue(n.S("conversationId") ?? "", out var conv)) continue;
            var tl = n["timeline"];
            float L = tl.F("length");
            if (L < 0.5f) continue;
            nodesUsed++;
            string nodeId = n.S("id");
            string kind = nodeId.StartsWith('R') ? "R" : "E";
            string mood = Mood.Classify(n.S("text"), n.S("stageDirection"));
            string Norm(string x) => x != null && conv.OwnerTag != null && x.Equals(conv.OwnerTag, StringComparison.OrdinalIgnoreCase) ? "Owner" : x;
            string speaker = Norm(n.S("speaker")), listener = Norm(n.S("listener"));
            var tracks = tl["tracks"]?.AsArray() ?? new JsonArray();
            speech.TryGetValue(conv.Id + "|" + nodeId, out var sp);
            float speechStart = sp.Phrases?.FirstOrDefault()?.Start
                                ?? tracks.Where(t => t.S("kind") == "vo").SelectMany(t => t["keys"].AsArray()).Select(k => k.F("t")).DefaultIfEmpty(0).Min();

            // Actor positions in this node (first key of each actor TrackMove) for partner lookup and blocking.
            var nodeActors = new Dictionary<string, List<(float T, Vector3 Pos, float Yaw)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tracks.Where(t => t.S("kind") == "actor_move"))
            {
                var keys = t["keys"].AsArray().Select(k => (k.F("t"), MathX.V(k["pos"]), (float)(k["rot"]?[2] ?? 0))).ToList();
                if (keys.Count > 0) nodeActors[Norm(t.S("actor"))] = keys;
            }
            if (nodeActors.TryGetValue("Player", out var pk) && nodeActors.Count == 2)
            {
                var other = nodeActors.First(k => k.Key != "Player").Value;
                AddBlock(model, other[0].Pos, other[0].Yaw, pk[0].Pos, pk[0].Yaw, (int)n.F("cameraIntimacy"), conv.Romance);
            }
            (Vector3 Pos, float Yaw)? ActorAt(string name, float t)
            {
                if (name == null) return null;
                if (nodeActors.TryGetValue(name, out var keys)) { var k = keys.LastOrDefault(k => k.T <= t + 0.01f); if (k == default) k = keys[0]; return (k.Pos, k.Yaw); }
                if (conv.Actors.TryGetValue(name, out var a)) return a;
                if (name == "Owner" && conv.OwnerTag != null && conv.Actors.TryGetValue(conv.OwnerTag, out a)) return a;
                return null;
            }

            // ---------- Shots ----------
            var shots = n["shots"]?.AsArray() ?? new JsonArray();
            var summary = new NodeSummary();
            summary.Next.AddRange((n["replies"]?.AsArray().Select(r => r.S("target")) ?? []).Concat(n["next"]?.AsArray().Select(x => (string)x) ?? []).Where(x => x != null));
            summaries[conv.Id + "|" + nodeId] = summary;
            int count = Math.Clamp(shots.Count == 0 ? 1 : shots.Count, 1, 6);
            string ckey = $"{kind}|{Shots.Bin(ed.LengthBins, L)}";
            if (!ed.ShotCounts.TryGetValue(ckey, out var hist)) ed.ShotCounts[ckey] = hist = new int[7];
            hist[count]++;
            summary.HasCut0 = shots.Count > 0 && shots[0].F("start") < 0.05f;
            if (shots.Count > 1)
            {
                var cuts = shots.Skip(1).Select(s => s.F("start") / L).ToArray();
                string k = shots.Count.ToString();
                if (!ed.CutPositions.TryGetValue(k, out var list)) ed.CutPositions[k] = list = new();
                if (list.Count < 4000) list.Add(cuts.Select(c => MathF.Round(c, 3)).ToArray());
                cutsPerSec.Add((shots.Count - 1) / L);
                if (sp.Phrases is { Count: > 0 })
                {
                    foreach (var s in shots.Skip(1))
                    {
                        float c = s.F("start");
                        if (c >= sp.Phrases[^1].End - 0.05f) afterCuts++;
                        else if (sp.Phrases.Any(p => c > p.Start + 0.05f && c < p.End - 0.05f)) phraseCuts++;
                        else gapCuts++;
                        float nearestEnd = sp.Phrases.Select(p => c - p.End).OrderBy(MathF.Abs).First();
                        if (MathF.Abs(nearestEnd) < 1.2f && ed.CutOffsetFromPhraseEnd.Count < 20000) ed.CutOffsetFromPhraseEnd.Add(MathF.Round(nearestEnd, 3));
                    }
                }
            }
            string prevState = null;
            for (int i = 0; i < shots.Count; i++)
            {
                var s = shots[i];
                float start = s.F("start"), end = s.F("end"), dur = end - start;
                string size = s.S("size");
                string type = s.B("twoShot") ? "two" : s.S("overShoulderOf") != null ? "ots" : "single";
                string subj = Norm(s.S("subject"));
                string role = subj == null ? "none" : subj == speaker ? "speaker" : subj == listener ? "listener" : "other";
                string state = size == null || subj == null ? "none:none:none" : Shots.State(role, type, size);
                ed.States[state] = ed.States.GetValueOrDefault(state) + 1;
                if (i == 0) Inc(ed.First, $"{kind}|{mood}", state);
                if (prevState != null) Inc(ed.Intra, prevState, state);
                prevState = state;
                if (dur > 0.05f && size != null) { (shotLengths.TryGetValue(size, out var sl) ? sl : shotLengths[size] = new()).Add(dur); allShotLen.Add(dur); }

                var wp = MathX.V(s["worldPosition"]); var wr = MathX.V(s["worldRotation"]);
                var key = ((int)MathF.Round(wp.X / 5), (int)MathF.Round(wp.Y / 5), (int)MathF.Round(wp.Z / 5), (int)MathF.Round(wr.Z / 2));
                if (!seenSetups.TryGetValue(conv.Number, out var seen)) seenSetups[conv.Number] = seen = new();
                setups++;
                if (!seen.Add(key)) reuse++;
                if (i == 0) summary.FirstCam = wp;
                summary.LastCam = wp;
                if (i == 0) { summary.FirstState = state; summary.FirstPair = s.S("linePair"); summary.FirstSide = s.S("lineSideCanonical"); }
                summary.LastState = state; summary.LastPair = s.S("linePair"); summary.LastSide = s.S("lineSideCanonical");

                // Motion stats.
                string moves = string.Join('+', s["move"]?.AsArray().Select(m => (string)m) ?? ["static"]);
                bool moving = moves != "static";
                if (size != null)
                {
                    string mk = $"{size}|{Shots.Bin(model.Motion.DurationBins, dur)}";
                    var mc = moveCounts.GetValueOrDefault(mk);
                    moveCounts[mk] = (mc.Moving + (moving ? 1 : 0), mc.Total + 1);
                }
                var md = s["moveDelta"];
                if (moving && dur > 0.3f)
                {
                    linear.Add(md.F("translation") / dur);
                    angular.Add((MathF.Abs(md.F("yaw")) + MathF.Abs(md.F("pitch"))) / dur);
                    fovRate.Add(MathF.Abs(md.F("fov")) / dur);
                }

                // Framing sample in the subject/partner line frame.
                if (role is not ("speaker" or "listener") || s["localPosition"] == null) continue;
                if (IsSitting(tracks, subj, Norm)) continue;
                var lp = MathX.V(s["localPosition"]); var lr = MathX.V(s["localRotation"]);
                float subjYaw = wr.Z - lr.Z;
                Vector3 subjOrigin = wp - MathX.Local(lp, subjYaw);
                string partner = role == "speaker" ? listener : speaker;
                if (ActorAt(partner, start) is not { } pp) continue;
                Vector3 eS = subjOrigin + new Vector3(0, 0, EyeHeight), eP = pp.Pos + new Vector3(0, 0, EyeHeight);
                Vector3 line = MathX.Flat(eP - eS);
                float D = line.Length();
                if (D < 25 || D > 900) continue;
                Vector3 u = line / D, v = new(-u.Y, u.X, 0);
                Vector3 rel = wp - eS;
                float fov = s.F("fov", 70);
                var sScr = MathX.Project(wp, wr.Y, wr.Z, fov, eS);
                if (sScr == null) continue;
                var pScr = MathX.Project(wp, wr.Y, wr.Z, fov, eP);
                model.Framing.Add(new FramingSample
                {
                    Size = size, Type = type, Role = role, Mood = mood,
                    Fwd = R(Vector3.Dot(rel, u)), Side = R(Vector3.Dot(rel, v)), Up = R(rel.Z), D = R(D),
                    RelYaw = R(MathX.Wrap(wr.Z - MathX.YawOf(u))), Pitch = R(wr.Y), Fov = R(fov),
                    Sx = R3(sScr.Value.X), Sy = R3(sScr.Value.Y),
                    Px = pScr is { } ps ? R3(ps.X) : float.NaN, Py = pScr is { } ps2 ? R3(ps2.Y) : float.NaN,
                    Dist = R(Vector3.Distance(wp, eS)), Dur = R3(dur), Move = moves,
                    Delta = moving ? [R(md.F("distance")), R(md.F("azimuth")), R(md.F("height")), R(md.F("yaw")), R(md.F("pitch")), R(md.F("fov"))] : null,
                    Conv = conv.Number,
                });
            }
            if (shots.Count > 0)
                model.Signatures.Add(new NodeSignature
                {
                    Conv = conv.Number, Node = nodeId, L = R3(L),
                    Shots = shots.SelectMany(s => new[]
                    {
                        (float)Math.Max(0, Array.IndexOf(Shots.Sizes, s.S("size") ?? "")),
                        (float)Math.Max(0, Array.IndexOf(Shots.Roles, Role(s, speaker, listener, Norm))),
                        (float)(s.B("twoShot") ? 2 : s.S("overShoulderOf") != null ? 1 : 0),
                        R3(s.F("start") / L), R(s.F("azimuth")),
                    }).ToArray(),
                });

            // ---------- Gestures ----------
            bool listenerGestured = false;
            foreach (var t in tracks.Where(t => t.S("kind") == "gesture"))
            {
                string actor = Norm(t.S("actor"));
                if (actor == "Conversation") continue;
                string role = actor == speaker ? "speaker" : actor == listener ? "listener" : "other";
                var settings = t["settings"];
                string poseSet = settings?.S("nmStartingPoseSet"), poseAnim = settings?.S("nmStartingPoseAnim");
                if (poseSet is { } ps && ps != "None" && poseAnim != "None")
                {
                    string skel = ps.Split('_')[0];
                    string stance = ps.Contains("Sit", StringComparison.OrdinalIgnoreCase) ? "sitting" : "standing";
                    Inc(perf.StartPoses, $"{skel}|{stance}", $"{ps}.{poseAnim}");
                    Inc(perf.StartPoses, $"{skel}|{stance}|{Mood.Family(mood)}", $"{ps}.{poseAnim}");
                }
                var onsets = new List<float>();
                foreach (var k in t["keys"]?.AsArray() ?? new JsonArray())
                {
                    float kt = k.F("t");
                    string set = k.S("nmGestureSet"), anim = k.S("nmGestureAnim");
                    bool pose = false;
                    if (set is null or "None") { set = k.S("nmPoseSet"); anim = k.S("nmPoseAnim"); pose = true; poseKeys++; }
                    if (set is null or "None" || anim is null or "None") continue;
                    string id = $"{set}.{anim}";
                    if (!perf.Clips.TryGetValue(id, out var cu)) perf.Clips[id] = cu = new ClipUsage();
                    cu.Count++;
                    if (role == "speaker") cu.Speaker++; else if (role == "listener") cu.Listener++;
                    if (pose) cu.Pose++;
                    cu.Moods[mood] = cu.Moods.GetValueOrDefault(mood) + 1;
                    if (!clipLists.TryGetValue(id, out var cl)) clipLists[id] = cl = (new(), new(), new(), new(), new(), 0, 0);
                    cl.In.Add(k.F("fStartBlendDuration")); cl.Out.Add(k.F("fEndBlendDuration")); cl.W.Add(k.F("fWeight", 1)); cl.R.Add(k.F("fPlayRate", 1));
                    if (k["gestureAnimLength"] != null) cl.L.Add(k.F("gestureAnimLength"));
                    clipLists[id] = (cl.In, cl.Out, cl.W, cl.R, cl.L, cl.OneShot + (k.B("bOneShotAnim") ? 1 : 0), cl.Until + (k.B("bPlayUntilNext") ? 1 : 0));
                    if (pose) continue;
                    onsets.Add(kt);
                    if (role == "speaker" && sp.Stresses is { Count: > 0 })
                    {
                        float off = sp.Stresses.Select(st => kt - st).OrderBy(MathF.Abs).First();
                        stressTotal++;
                        if (MathF.Abs(off) <= 0.5f) stressNear++;
                        if (MathF.Abs(off) < 1.5f && perf.StressOffsets.Count < 20000) perf.StressOffsets.Add(R3(off));
                    }
                }
                if (role is "speaker" or "listener")
                {
                    (density.TryGetValue(role, out var dl) ? dl : density[role] = new()).Add(onsets.Count / L);
                    onsets.Sort();
                    for (int i = 1; i < onsets.Count; i++) AddCapped(perf.Intervals, role, onsets[i] - onsets[i - 1]);
                    if (onsets.Count > 0) AddCapped(perf.FirstOnset, role, role == "speaker" ? onsets[0] - speechStart : onsets[0]);
                    if (role == "listener" && onsets.Count > 0) listenerGestured = true;
                }
            }
            var ln = listenerNodes.GetValueOrDefault(mood);
            listenerNodes[mood] = (ln.Nodes + 1, ln.With + (listenerGestured ? 1 : 0));

            // ---------- DOF ----------
            foreach (var t in tracks.Where(t => t.S("kind") == "dof"))
                foreach (var k in t["keys"]?.AsArray() ?? new JsonArray())
                {
                    float kt = k.F("t");
                    var shot = shots.LastOrDefault(s => s.F("start") <= kt + 0.05f);
                    string size = shot?.S("size") ?? "any";
                    float fd = k.F("fFocusDistance");
                    var row = new[] { fd > 1 ? k.F("fFocusInnerRadius") / fd : float.NaN, k.F("fBlurKernelSize"), k.F("fFalloffExponent"), k.F("fMaxNearBlurAmount"), k.F("fMaxFarBlurAmount"), k.B("bEnableDOF") ? 1 : 0 };
                    (dofLists.TryGetValue(size, out var dl) ? dl : dofLists[size] = new()).Add(row);
                }
        }
        log($"nodes used: {nodesUsed}; framing samples: {model.Framing.Count}");

        // ---------- Cross-node transitions, holds, line crossing ----------
        int holds = 0, holdChances = 0, cross = 0, crossChances = 0;
        foreach (var (key, s) in summaries)
        {
            string convId = key[..key.LastIndexOf('|')];
            foreach (var nx in s.Next)
            {
                if (!summaries.TryGetValue(convId + "|" + nx, out var t) || s.LastState == null) continue;
                if (t.FirstState != null) Inc(ed.Inter, s.LastState, t.FirstState);
                holdChances++;
                if (!t.HasCut0 || (t.FirstState != null && Vector3.Distance(t.FirstCam, s.LastCam) < 5)) holds++;
                if (s.LastPair != null && s.LastPair == t.FirstPair && s.LastSide != null && t.FirstSide != null)
                {
                    crossChances++;
                    if (s.LastSide != t.FirstSide) cross++;
                }
            }
        }
        ed.HoldAcrossNodes = holdChances > 0 ? (float)holds / holdChances : 0;
        ed.SetupReuse = setups > 0 ? (float)reuse / setups : 0;
        ed.LineCross = crossChances > 0 ? (float)cross / crossChances : 0;
        int cutTotal = gapCuts + phraseCuts + afterCuts;
        ed.GapCutRate = cutTotal > 0 ? (float)gapCuts / cutTotal : 0;
        ed.AfterSpeechCutRate = cutTotal > 0 ? (float)afterCuts / cutTotal : 0;
        foreach (var (size, list) in shotLengths) ed.ShotLength[size] = Pct.Of(list);
        foreach (var (k, (moving, total)) in moveCounts) if (total >= 10) model.Motion.MoveRate[k] = (float)moving / total;

        perf.StressAligned = stressTotal > 0 ? (float)stressNear / stressTotal : 0;
        foreach (var (role, list) in density) perf.Density[role] = Pct.Of(list);
        foreach (var (mood, (nodes, with)) in listenerNodes) if (nodes > 20) perf.ListenerGestureRate[mood] = (float)with / nodes;
        perf.PoseChangeRate = nodesUsed > 0 ? (float)poseKeys / nodesUsed : 0;
        foreach (var (id, cl) in clipLists)
        {
            var cu = perf.Clips[id];
            cu.BlendIn = Median(cl.In); cu.BlendOut = Median(cl.Out); cu.Weight = Median(cl.W); cu.Rate = Median(cl.R); cu.Length = Median(cl.L);
            cu.OneShot = (float)cl.OneShot / cu.Count; cu.PlayUntilNext = (float)cl.Until / cu.Count;
        }
        foreach (var (size, rows) in dofLists)
            model.Dof[size] = new DofSetting
            {
                InnerRatio = Median(rows.Select(r => r[0]).ToList()), BlurKernel = Median(rows.Select(r => r[1]).ToList()), Falloff = Median(rows.Select(r => r[2]).ToList()),
                MaxNear = Median(rows.Select(r => r[3]).ToList()), MaxFar = Median(rows.Select(r => r[4]).ToList()), Enabled = rows.Average(r => r[5]),
            };

        model.Metrics["shotLength"] = Pct.Of(allShotLen);
        model.Metrics["cutsPerSecond"] = Pct.Of(cutsPerSec);
        model.Metrics["cameraLinearSpeed"] = Pct.Of(linear);
        model.Metrics["cameraAngularSpeed"] = Pct.Of(angular);
        model.Metrics["fovRate"] = Pct.Of(fovRate);
        foreach (var (role, list) in perf.Intervals) model.Metrics[$"gestureInterval.{role}"] = Pct.Of(list);
        foreach (var (role, p) in perf.Density) model.Metrics[$"gestureDensity.{role}"] = p;
        model.Metrics["blockingDistance"] = Pct.Of(model.Blocking.Samples.Select(b => b.D));

        // ---------- Motion profiles ----------
        BuildProfiles(Path.Combine(corpusDir, "camera_moves.jsonl"), model.Motion, log);

        model.Counts["nodes"] = nodesUsed;
        model.Counts["framingSamples"] = model.Framing.Count;
        model.Counts["signatures"] = model.Signatures.Count;
        model.Counts["clips"] = perf.Clips.Count;
        model.Counts["blockingSamples"] = model.Blocking.Samples.Count;
        model.Counts["internalCuts"] = cutTotal;
        return model;
    }

    static string Role(JsonNode s, string speaker, string listener, Func<string, string> norm)
    {
        string subj = norm(s.S("subject"));
        return subj == null ? "other" : subj == speaker ? "speaker" : subj == listener ? "listener" : "other";
    }

    static bool IsSitting(JsonArray tracks, string actor, Func<string, string> norm) =>
        tracks.Any(t => t.S("kind") == "gesture" && norm(t.S("actor")) == actor &&
                        (t["settings"]?.S("nmStartingPoseSet") ?? "").Contains("Sit", StringComparison.OrdinalIgnoreCase));

    static void AddBlock(StyleModel model, Vector3 a, float yawA, Vector3 b, float yawB, int intimacy, bool romance)
    {
        float d = MathX.FlatDist(a, b);
        if (d < 30 || d > 600) return;
        float bearingAB = MathX.YawOf(b - a), bearingBA = MathX.YawOf(a - b);
        model.Blocking.Samples.Add(new BlockSample
        {
            D = R(d), FaceA = R(MathX.Wrap(yawA - bearingAB)), FaceB = R(MathX.Wrap(yawB - bearingBA)), Intimacy = intimacy, Romance = romance,
        });
    }

    static void ReadSpeech(List<Conv> convs, ConcurrentDictionary<string, (List<Phrase>, List<float>)> speech, Action<string> log)
    {
        Env.InitLib();
        var byFile = convs.GroupBy(c => c.File).ToList();
        int done = 0;
        Parallel.ForEach(byFile, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6) }, group =>
        {
            try
            {
                string path = Env.ResolvePackage(group.Key);
                using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                foreach (var conv in group)
                {
                    var export = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced == conv.Name);
                    if (export == null) continue;
                    try
                    {
                        foreach (var (node, timing) in DialogueReader.SpeechTiming(export))
                            speech[conv.Id + "|" + node] = timing;
                    }
                    catch { }
                }
            }
            catch { }
            int d = Interlocked.Increment(ref done);
            if (d % 100 == 0) log($"  speech timing: {d}/{byFile.Count} files");
        });
    }

    /// <summary>Clusters BioWare camera moves into normalised progress curves (how a move accelerates and settles).</summary>
    static void BuildProfiles(string path, MotionModel motion, Action<string> log)
    {
        const int N = 21;
        var curves = new List<(float[] P, float Dur)>();
        foreach (var r in Json.Lines(path))
        {
            var keys = r["localKeys"]?.AsArray();
            if (keys == null || keys.Count < 2) continue;
            var k = keys.Select(x => (T: x.F("t"), P: MathX.V(x["position"]), Rot: MathX.V(x["rotation"]), Mode: x.S("interp"), Arr: MathX.V(x["arriveTangent"]), Lv: MathX.V(x["leaveTangent"]))).ToList();
            // Split into segments at constant keys (holds/cuts) and at jumps.
            int start = 0;
            for (int i = 1; i <= k.Count; i++)
            {
                bool split = i == k.Count || k[i - 1].Mode == "CIM_Constant"
                             || (Vector3.Distance(k[i].P, k[i - 1].P) > 40 && k[i].T - k[i - 1].T < 0.3f);
                if (!split) continue;
                int end = i - 1;
                if (end > start)
                {
                    float t0 = k[start].T, t1 = k[end].T;
                    if (t1 - t0 >= 0.8f)
                    {
                        var pts = new Vector3[41];
                        for (int s = 0; s <= 40; s++)
                        {
                            float t = t0 + (t1 - t0) * s / 40f;
                            int j = start; while (j < end - 1 && k[j + 1].T < t) j++;
                            float diff = k[j + 1].T - k[j].T, a = diff > 1e-4f ? (t - k[j].T) / diff : 1;
                            pts[s] = k[j].Mode is "CIM_Linear" ? Vector3.Lerp(k[j].P, k[j + 1].P, a)
                                : Hermite(k[j].P, k[j].Lv * diff, k[j + 1].P, k[j + 1].Arr * diff, a);
                        }
                        var arc = new float[41];
                        for (int s = 1; s <= 40; s++) arc[s] = arc[s - 1] + Vector3.Distance(pts[s], pts[s - 1]);
                        if (arc[40] >= 8)
                        {
                            var prof = new float[N];
                            for (int s = 0; s < N; s++) prof[s] = arc[s * 2] / arc[40];
                            curves.Add((prof, t1 - t0));
                        }
                    }
                }
                start = i;
            }
        }
        log($"camera move segments: {curves.Count}");
        // k-means (k=6) on the progress curves, seeded deterministically across the spread of mid-point progress.
        int K = 6;
        var sorted = curves.OrderBy(c => c.P[N / 2]).ToList();
        var cents = Enumerable.Range(0, K).Select(i => (float[])sorted[(int)((i + 0.5f) / K * (sorted.Count - 1))].P.Clone()).ToList();
        var assign = new int[curves.Count];
        for (int iter = 0; iter < 25; iter++)
        {
            for (int c = 0; c < curves.Count; c++)
            {
                float best = float.MaxValue;
                for (int j = 0; j < K; j++)
                {
                    float d = 0; for (int s = 0; s < N; s++) { float x = curves[c].P[s] - cents[j][s]; d += x * x; }
                    if (d < best) { best = d; assign[c] = j; }
                }
            }
            for (int j = 0; j < K; j++)
            {
                var members = Enumerable.Range(0, curves.Count).Where(c => assign[c] == j).ToList();
                if (members.Count == 0) continue;
                for (int s = 0; s < N; s++) cents[j][s] = members.Average(c => curves[c].P[s]);
            }
        }
        for (int j = 0; j < K; j++)
        {
            var members = Enumerable.Range(0, curves.Count).Where(c => assign[c] == j).ToList();
            if (members.Count == 0) continue;
            // Force exact ends and monotonic progress.
            var c = cents[j]; c[0] = 0; c[^1] = 1; for (int s = 1; s < N; s++) c[s] = Math.Max(c[s], c[s - 1]);
            motion.Profiles.Add(c.Select(x => MathF.Round(x, 4)).ToArray());
            motion.ProfileWeights.Add((float)members.Count / curves.Count);
            motion.ProfileDurations.Add(Median(members.Select(m => curves[m].Dur).ToList()));
        }
    }

    static Vector3 Hermite(Vector3 p0, Vector3 t0, Vector3 p1, Vector3 t1, float a)
    {
        float a2 = a * a, a3 = a2 * a;
        return (2 * a3 - 3 * a2 + 1) * p0 + (a3 - 2 * a2 + a) * t0 + (-2 * a3 + 3 * a2) * p1 + (a3 - a2) * t1;
    }

    static void Inc(Dictionary<string, Dictionary<string, int>> d, string from, string to)
    {
        if (!d.TryGetValue(from, out var inner)) d[from] = inner = new();
        inner[to] = inner.GetValueOrDefault(to) + 1;
    }

    static void AddCapped(Dictionary<string, List<float>> d, string key, float v, int cap = 20000)
    {
        if (!d.TryGetValue(key, out var list)) d[key] = list = new();
        if (list.Count < cap) list.Add(R3(v));
    }

    static float Median(List<float> v)
    {
        var s = v.Where(x => !float.IsNaN(x)).OrderBy(x => x).ToList();
        return s.Count == 0 ? float.NaN : MathF.Round(MathX.Percentile(s, 0.5f), 3);
    }

    static float R(float v) => MathF.Round(v, 1);
    static float R3(float v) => MathF.Round(v, 3);
}
