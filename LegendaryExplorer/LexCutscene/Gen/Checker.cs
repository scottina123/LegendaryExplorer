using System.Numerics;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;
using static LexCutscene.Matinee;

namespace LexCutscene.Gen;

sealed class CheckResult
{
    public bool Ok;
    public List<string> Hard = new();                    // must fix: the scene would look broken
    public List<string> Warnings = new();
    public Dictionary<string, StyleMeasure> Style = new(); // ours against BioWare's 5th-95th percentile
    public List<string> CloseToBioWare = new();
    public List<string> Package = new();                 // problems found reading the compiled package back
}

sealed class StyleMeasure
{
    public int N; public float Median, BioWareP5, BioWareP50, BioWareP95; public float OutsideShare;
}

/// <summary>Hard (geometry, visibility), style (BioWare's ranges) and novelty checks for a plan; optionally the compiled package.</summary>
static class Checker
{
    public static CheckResult Run(Plan plan, string compiledLoc = null, string compiledMain = null)
    {
        var res = new CheckResult();
        var style = StyleModel.Load();
        var scene = Scene.Load(plan);
        var solver = new CameraSolver(scene.Geo, style, new Rng(1));
        var values = new Dictionary<string, List<float>>();
        void Add(string k, float v) { if (!float.IsNaN(v)) (values.TryGetValue(k, out var l) ? l : values[k] = new()).Add(v); }

        foreach (var np in plan.Nodes.Where(n => !n.Keep))
        {
            foreach (var s in np.Shots)
            {
                string partner = Scene.Partner(np, s.Subject);
                var fails = new Dictionary<string, int>();
                for (float t = s.Start; t <= s.End - 0.05f; t += 0.25f)
                {
                    var pose = Scene.CamAt(s, t);
                    var bodies = scene.BodiesAt(np, t);
                    if (!bodies.At.ContainsKey(s.Subject)) { fails["subject not placed"] = 1; break; }
                    if (partner != null && !bodies.At.ContainsKey(partner)) partner = null;
                    if (!solver.Valid(pose, s.Subject, partner, s.Type, bodies, out string why)) fails[why] = fails.GetValueOrDefault(why) + 1;
                }
                foreach (var (why, n) in fails) res.Hard.Add($"{np.Id} {s.Start:0.0}-{s.End:0.0}s {s.Size} {s.Type} on {s.Subject}: {why} ({n} samples)");
                float dur = s.End - s.Start;
                Add("shotLength", dur);
                if (s.Keys.Count > 1 && dur > 0.3f)
                {
                    float path = 0;
                    for (int i = 1; i < s.Keys.Count; i++) path += Vector3.Distance(V(s.Keys[i].Pos), V(s.Keys[i - 1].Pos));
                    Add("cameraLinearSpeed", path / dur);
                    Add("fovRate", MathF.Abs(s.FovEnd - s.Fov) / dur);
                }
            }
            if (np.Shots.Count > 1) Add("cutsPerSecond", (np.Shots.Count - 1) / np.Length);
            if (!string.IsNullOrWhiteSpace(np.Text) && np.Gestures.TryGetValue(np.Speaker ?? "", out var sg))
            {
                var on = sg.Keys.Where(k => k.Why != "walk").Select(k => k.T).OrderBy(x => x).ToList();
                Add("gestureDensity.speaker", on.Count / np.Length);
                for (int i = 1; i < on.Count; i++) Add("gestureInterval.speaker", on[i] - on[i - 1]);
            }
            // Paired moments: BioWare's placement for the clip pair (98-109 cm, face to face within 10 degrees).
            if (np.Moment != null && plan.Spec?.Moments.FirstOrDefault(m => m.Node == np.Id) is { } mo)
            {
                string tagA = mo.A.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? plan.OwnerTag : mo.A, tagB = mo.B.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? plan.OwnerTag : mo.B;
                var bodies = scene.BodiesAt(np, mo.At);
                if (!bodies.At.TryGetValue(tagA, out var pa) || !bodies.At.TryGetValue(tagB, out var pb)) res.Hard.Add($"{np.Id}: {mo.Kind} actors are not both placed");
                else
                {
                    float d = MathX.FlatDist(pa.Origin, pb.Origin);
                    float face = MathF.Abs(MathX.Wrap(bodies.Yaw.GetValueOrDefault(tagA) - bodies.Yaw.GetValueOrDefault(tagB) - 180));
                    float aim = MathF.Abs(MathX.Wrap(bodies.Yaw.GetValueOrDefault(tagA) - MathX.YawOf(pb.Origin - pa.Origin)));
                    if (d is < 90 or > 112) res.Hard.Add($"{np.Id}: {mo.Kind} pair {d:0} cm apart (BioWare: 98-109)");
                    if (face > 12 || aim > 12) res.Hard.Add($"{np.Id}: {mo.Kind} pair not face to face ({face:0} deg off opposite, A {aim:0} deg off B)");
                }
                if (mo.FadeOut && np.Fade == null) res.Hard.Add($"{np.Id}: fade to black missing");
            }
            if (np.Novelty is { Distance: < 0.35f } nv) res.CloseToBioWare.Add($"{np.Id}: shot pattern {nv.Distance:0.00} from {nv.Nearest}");
            // Walks: the visible body must stay on clear floor.
            foreach (var (actor, g) in np.Gestures)
                if (g.Keys.Any(k => k.Why == "walk") && scene.Geo != null)
                    for (float t = 0; t <= np.Length; t += 0.2f)
                    {
                        var o = scene.BodiesAt(np, t).At[actor].Origin;
                        if (scene.Geo.Floor(o + new Vector3(0, 0, 40), 300) is not { } f || MathF.Abs(f - (o.Z - 88)) > 15)
                        { res.Hard.Add($"{np.Id}: {actor}'s walk leaves the floor at {t:0.0}s ({o.X:0},{o.Y:0})"); break; }
                    }
        }
        foreach (var (k, list) in values)
        {
            if (!style.Metrics.TryGetValue(k, out var p) || p.N == 0) continue;
            list.Sort();
            res.Style[k] = new StyleMeasure
            {
                N = list.Count, Median = MathF.Round(MathX.Percentile(list, 0.5f), 3), BioWareP5 = p.P5, BioWareP50 = p.P50, BioWareP95 = p.P95,
                OutsideShare = MathF.Round(list.Count(v => !p.Inside(v)) / (float)list.Count, 3),
            };
            if (res.Style[k].OutsideShare > 0.15f) res.Warnings.Add($"{k}: {res.Style[k].OutsideShare:P0} of values outside BioWare's 5th-95th percentile");
        }
        if (compiledLoc != null) CheckPackage(plan, compiledLoc, compiledMain, res);
        res.Ok = res.Hard.Count == 0 && res.Package.Count == 0;
        return res;
    }

    static Vector3 V(float[] a) => new(a[0], a[1], a[2]);

    /// <summary>Reads the compiled package back: broken references, director cuts to missing groups, unknown bones, unlisted clips.</summary>
    static void CheckPackage(Plan plan, string loc, string main, CheckResult res)
    {
        Env.InitLib();
        var bones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (main != null)
        {
            using var m = MEPackageHandler.OpenMEPackage(main, forceLoadFromDisk: true);
            var stage = m.Exports.FirstOrDefault(e => e.ClassName == "BioStage" && e.GetProperty<NameProperty>("Tag")?.Value.Instanced == plan.StageTag && e.InstancedFullPath.Contains("PersistentLevel"));
            if (stage == null) res.Package.Add($"stage {plan.StageTag} missing from {Path.GetFileName(main)}");
            else foreach (var b in DialogueReader.ReadStageActor(stage).Bones) bones.Add(b.Name);
            foreach (var (name, mk) in plan.Marks)
                if (stage != null && DialogueReader.ReadStageActor(stage).Bones.FirstOrDefault(b => b.Name.Equals(mk.Bone, StringComparison.OrdinalIgnoreCase)) is { } bone
                    && MathX.FlatDist(bone.World, V(mk.Pos)) > 2)
                    res.Package.Add($"stage bone {mk.Bone} is {MathX.FlatDist(bone.World, V(mk.Pos)):0} cm from mark {name}: the stage edit did not take");
        }
        using var pcc = MEPackageHandler.OpenMEPackage(loc, forceLoadFromDisk: true);
        var convExport = pcc.Exports.First(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced.Equals(plan.Conversation, StringComparison.OrdinalIgnoreCase));
        var conv = new ConversationExtended(convExport);
        conv.LoadConversation(null, false);
        var starts = DialogueReader.ConvStarts(conv);
        var listed = pcc.Exports.Where(e => e.ClassName == "BioDynamicAnimSet")
            .SelectMany(d => d.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") ?? new("x")).Select(o => o.ResolveToEntry(pcc)?.ObjectName.Instanced)
            .Where(n => n != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var np in plan.Nodes.Where(n => !n.Keep))
        {
            var node = np.Id[0] == 'E' ? conv.EntryList[int.Parse(np.Id[1..])] : conv.ReplyList[int.Parse(np.Id[1..])];
            var interp = conv.ParseSingleNodeInterpData(node, starts);
            if (interp == null) { res.Package.Add($"{np.Id}: no matinee"); continue; }
            var groups = Groups(interp);
            var names = groups.Select(GroupName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
                foreach (var o in g.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks") ?? new("x"))
                    if (o.Value != 0 && o.ResolveToEntry(pcc) is not ExportEntry t) res.Package.Add($"{np.Id}: group {GroupName(g)} references a missing track");
                    else if (o.ResolveToEntry(pcc) is ExportEntry tr && tr.Parent != g) res.Package.Add($"{np.Id}: track {tr.ObjectName.Instanced} is not parented to its group {GroupName(g)}");
            var dir = groups.FirstOrDefault(g => g.ClassName == "InterpGroupDirector");
            var cuts = dir == null ? [] : Tracks(dir).Where(t => t.ClassName == "InterpTrackDirector").SelectMany(t => t.GetProperty<ArrayProperty<StructProperty>>("CutTrack") ?? new("x")).ToList();
            if (cuts.Count != np.Shots.Count) res.Package.Add($"{np.Id}: {cuts.Count} cuts written for {np.Shots.Count} shots");
            foreach (var c in cuts)
                if (c.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced is { } cam && !names.Contains(cam)) res.Package.Add($"{np.Id}: director cuts to {cam}, which is not a group");
            foreach (var t in groups.SelectMany(Tracks).Where(t => t.ClassName == "BioEvtSysTrackSetFacing"))
                foreach (var f in t.GetProperty<ArrayProperty<StructProperty>>("m_aFacingKeys") ?? new("x"))
                    if (f.GetProp<NameProperty>("nmStageNode")?.Value.Instanced is { } bn && bones.Count > 0 && !bones.Contains(bn)) res.Package.Add($"{np.Id}: SetFacing on unknown stage bone {bn}");
            if (np.Fade != null)
            {
                var dt = dir == null ? [] : Tracks(dir);
                if (!dt.Any(t => t.ClassName == "InterpTrackFade" && t.GetProperty<StructProperty>("FloatTrack")?.GetProp<ArrayProperty<StructProperty>>("Points")?.Count == 2))
                    res.Package.Add($"{np.Id}: fade track missing");
                if (!dt.Any(t => t.ClassName == "SFXInterpTrackBlackScreen")) res.Package.Add($"{np.Id}: black screen track missing");
            }
            foreach (var t in groups.SelectMany(Tracks).Where(t => t.ClassName == "BioEvtSysTrackGesture"))
            {
                foreach (var g in t.GetProperty<ArrayProperty<StructProperty>>("m_aGestures") ?? new("x"))
                    foreach (var (sk, ak) in new[] { ("nmGestureSet", "nmGestureAnim"), ("nmPoseSet", "nmPoseAnim"), ("nmTransitionSet", "nmTransitionAnim") })
                        if (g.GetProp<NameProperty>(sk)?.Value.Instanced is { } set && set != "None" && g.GetProp<NameProperty>(ak)?.Value.Instanced is { } anim
                            && !listed.Contains(Clips.ObjectName(set, anim))) res.Package.Add($"{np.Id}: clip {set}.{anim} is not in any BioDynamicAnimSet");
                if (t.GetProperty<NameProperty>("nmStartingPoseSet")?.Value.Instanced is { } ps && ps != "None"
                    && !listed.Contains(Clips.ObjectName(ps, t.GetProperty<NameProperty>("nmStartingPoseAnim")?.Value.Instanced ?? ""))) res.Package.Add($"{np.Id}: idle {ps} is not in any BioDynamicAnimSet");
            }
        }
        // Every entry that leads to the wheel needs a matinee, or actors fall off their marks while it is up.
        var played = plan.Nodes.Where(n => !(n.Keep && n.Notes.Any(x => x.StartsWith("unreachable")))).Select(n => n.Id).ToHashSet();
        foreach (var e in conv.EntryList)
        {
            if (!played.Contains("E" + e.NodeCount)) continue;
            bool toWheel = (e.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")?.Count ?? 0) > 1;
            if (toWheel && conv.ParseSingleNodeInterpData(e, starts) == null) res.Package.Add($"E{e.NodeCount}: leads to the wheel but has no matinee");
        }
        if (conv.Sequence is ExportEntry seq)
        {
            int hides = pcc.Exports.Count(e => e.ClassName == "SeqAct_ToggleHidden" && e.IsDescendantOf(seq)
                && LegendaryExplorerCore.Kismet.KismetHelper.GetVariableLinks(e.GetProperties(), pcc).Any(v => v.LinkedNodes.Any(n => n.ClassName == "SeqVar_Player")));
            if (hides > 0) res.Package.Add($"{hides} SeqAct_ToggleHidden on the player remain in the conversation sequence");
        }
        var dupes = pcc.Exports.Where(e => !e.InstancedFullPath.StartsWith("ME3ExplorerTrashPackage", StringComparison.OrdinalIgnoreCase)).GroupBy(e => e.InstancedFullPath, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).Take(5).ToList();
        foreach (var d in dupes) res.Package.Add($"duplicate export path {d}");
    }
}
