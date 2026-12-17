using System.Numerics;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Dialogue;
using LexCutscene.Style;
using LexCutscene.Util;
using static LexCutscene.Matinee;

namespace LexCutscene.Gen;

sealed class CheckResult
{
    public PacingReport Pacing;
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
    public static CheckResult Run(Plan plan, string compiledLoc = null, string compiledMain = null, DialogueDoc doc = null)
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
                bool hasWalk = np.Gestures.Values.Any(g => g.Keys.Any(k => k.Why is "walk" or "turn"));
                for (float t = s.Start; t <= s.End - 0.05f; t += 0.25f)
                {
                    var pose = Scene.CamAt(s, t);
                    var bodies = scene.BodiesAt(np, t);
                    if (!bodies.At.ContainsKey(s.Subject)) { fails["subject not placed"] = 1; break; }
                    if (partner != null && !bodies.At.ContainsKey(partner)) partner = null;
                    if (!solver.Valid(pose, s.Subject, partner, s.Type, bodies, out string why, allowTurning: hasWalk)) fails[why] = fails.GetValueOrDefault(why) + 1;
                    // Near-clip capsule check against every placed actor.
                    foreach (var (act, (orig, eye)) in bodies.At)
                    {
                        if (pose.Pos.Z >= orig.Z - 75f && pose.Pos.Z <= eye.Z + 18f)
                        {
                            float hd = MathX.FlatDist(pose.Pos, orig);
                            if (hd < 30f) fails[$"camera inside {act}'s body ({hd:0} cm)"] = fails.GetValueOrDefault($"camera inside {act}'s body ({hd:0} cm)") + 1;
                        }
                    }
                }
                foreach (var (why, n) in fails) res.Hard.Add($"{np.Id} {s.Start:0.0}-{s.End:0.0}s {s.Size} {s.Type} on {s.Subject}: {why} ({n} samples)");
                // Dual-height (FemShep HMF vs MaleShep HMM) headroom check when Player is framed.
                if (s.Subject.Equals("Player", StringComparison.OrdinalIgnoreCase) || (s.Type == "two" && string.Equals(partner, "Player", StringComparison.OrdinalIgnoreCase)))
                {
                    float tm = (s.Start + s.End) / 2f;
                    var poseM = Scene.CamAt(s, tm);
                    var bodiesM = scene.BodiesAt(np, tm);
                    if (bodiesM.At.TryGetValue("Player", out var pb))
                    {
                        foreach (var (label, eyeOff) in new[] { ("FemShep", 71f), ("MaleShep", 77f) })
                        {
                            var crown = new Vector3(pb.Origin.X, pb.Origin.Y, pb.Origin.Z + eyeOff + 12f);
                            var chin = new Vector3(pb.Origin.X, pb.Origin.Y, pb.Origin.Z + eyeOff - 14f);
                            var cp = MathX.Project(poseM.Pos, poseM.Pitch, poseM.Yaw, poseM.Fov, crown);
                            var np2 = MathX.Project(poseM.Pos, poseM.Pitch, poseM.Yaw, poseM.Fov, chin);
                            if (cp == null || np2 == null)
                                res.Warnings.Add($"{np.Id} {s.Size} {s.Type}: Player head off-screen at {label} height");
                            else if (MathF.Abs(cp.Value.X) > 0.96f || cp.Value.Y > 0.97f || np2.Value.Y < -0.97f)
                                res.Warnings.Add($"{np.Id} {s.Size} {s.Type}: Player head cropped at {label} height (sx={cp.Value.X:0.00}, top={cp.Value.Y:0.00})");
                        }
                    }
                }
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
            if (!string.IsNullOrWhiteSpace(np.Text) && np.Length >= 3.0f && np.Speaker != null
                && !np.Shots.Any(s => s.Subject.Equals(np.Speaker, StringComparison.OrdinalIgnoreCase) || s.Type == "two"))
                res.Warnings.Add($"{np.Id}: speaker {np.Speaker} is never shown during a {np.Length:0.0}s line");
            if (!string.IsNullOrWhiteSpace(np.Text) && np.Gestures.TryGetValue(np.Speaker ?? "", out var sg))
            {
                var on = sg.Keys.Where(k => k.Why != "walk").Select(k => k.T).OrderBy(x => x).ToList();
                Add("gestureDensity.speaker", on.Count / np.Length);
                for (int i = 1; i < on.Count; i++) Add("gestureInterval.speaker", on[i] - on[i - 1]);
            }
            // Paired moments: BioWare's placement for the clip pair (kiss/hold_hands: 98-109 cm, cheek_touch: ~65 cm, face to face).
            if (np.Moment != null && plan.Spec?.Moments.FirstOrDefault(m => m.Node == np.Id) is { } mo)
            {
                string tagA = mo.A.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? plan.OwnerTag : mo.A, tagB = mo.B.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? plan.OwnerTag : mo.B;
                if (!np.ActorKeys.TryGetValue(tagA, out var ka) || ka.Count == 0 || !np.ActorKeys.TryGetValue(tagB, out var kb) || kb.Count == 0)
                    res.Hard.Add($"{np.Id}: {mo.Kind} actors are not both placed");
                else
                {
                    Vector3 pa = new(ka[0].Pos[0], ka[0].Pos[1], ka[0].Pos[2]), pb = new(kb[0].Pos[0], kb[0].Pos[1], kb[0].Pos[2]);
                    float d = MathX.FlatDist(pa, pb);
                    float expect = mo.Spacing > 0 ? mo.Spacing : mo.Kind.Equals("cheek_touch", StringComparison.OrdinalIgnoreCase) ? 76f : 100f;
                    float face = MathF.Abs(MathX.Wrap(ka[0].Yaw - kb[0].Yaw - 180));
                    float aim = MathF.Abs(MathX.Wrap(ka[0].Yaw - MathX.YawOf(pb - pa)));
                    if (MathF.Abs(d - expect) > 12f) res.Hard.Add($"{np.Id}: {mo.Kind} pair {d:0} cm apart (expected ~{expect:0} cm)");
                    if (face > 12 || aim > 12) res.Hard.Add($"{np.Id}: {mo.Kind} pair not face to face ({face:0} deg off opposite, A {aim:0} deg off B)");
                }
                foreach (var tag in new[] { tagA, tagB })
                    if (np.Gestures.TryGetValue(tag, out var mg) && mg.Keys.FirstOrDefault(k => k.Why.StartsWith(mo.Kind, StringComparison.OrdinalIgnoreCase)) is { } mk && mk.Pose && mk.TransAnim != null && mk.BlendIn > 0.06f)
                        res.Warnings.Add($"{np.Id}: {mo.Kind} on {tag} has BlendIn={mk.BlendIn:0.00}s (use 0s with TerminateAll to prevent slide-pull)");
                // Two-actor FK contact validation for primary cheek_touch moments (skip lowering continuation tails) across HMF & HMM heights.
                if (mo.Kind.Equals("cheek_touch", StringComparison.OrdinalIgnoreCase)
                    && (mo.StartOffset ?? 0f) <= 2.0f
                    && np.ActorKeys.TryGetValue(tagA, out var cka) && cka.Count > 0
                    && np.ActorKeys.TryGetValue(tagB, out var ckb) && ckb.Count > 0
                    && np.Gestures.TryGetValue(tagA, out var cga)
                    && cga.Keys.FirstOrDefault(k => k.Why.StartsWith("cheek_touch", StringComparison.OrdinalIgnoreCase)) is { } ckaKey)
                {
                    float sp = MathX.FlatDist(V(cka[0].Pos), V(ckb[0].Pos));
                    string aSet = ckaKey.TransSet ?? ckaKey.Set;
                    string aAnim = ckaKey.TransAnim ?? ckaKey.Anim;
                    float fwd = ckaKey.RootForwardCm;
                    float sh = ckaKey.ShoulderScale > 0 ? ckaKey.ShoulderScale : 1f;
                    var ckbKey = np.Gestures.TryGetValue(tagB, out var cgb) ? cgb.Keys.FirstOrDefault(k => k.Why.StartsWith("cheek_touch", StringComparison.OrdinalIgnoreCase)) : null;
                    float bLean = ckbKey?.RootForwardCm ?? 0f;
                    float bHead = ckbKey?.HeadLeanDeg ?? 0f;
                    float recvH = plan.Actors.TryGetValue(tagB, out var bi) && bi.Skeleton.Equals("HMF", StringComparison.OrdinalIgnoreCase) ? ContactSolver.HmfHeadZ : ContactSolver.HmmHeadZ;
                    var heights = tagA.Equals("Player", StringComparison.OrdinalIgnoreCase)
                        ? new[] { ("FemShep", ContactSolver.HmfHeadZ), ("MaleShep", ContactSolver.HmmHeadZ) }
                        : new[] { (tagA, plan.Actors.TryGetValue(tagA, out var ai) && ai.Skeleton.Equals("HMF", StringComparison.OrdinalIgnoreCase) ? ContactSolver.HmfHeadZ : ContactSolver.HmmHeadZ) };
                    foreach (var (lbl, th) in heights)
                    {
                        var ev = ContactSolver.EvaluateCheekTouch(aSet, aAnim, ckaKey.TrimStart, sp, fwd, sh, bLean, bHead, th, recvH);
                        if (!ev.Available) continue;
                        if (ev.DistToHeadCenterCm < 7.0f)
                            res.Warnings.Add($"{np.Id}: cheek_touch clips partner head on {lbl} (palm {ev.DistToHeadCenterCm:0.0} cm from head center)");
                        else if (ev.DistToCheekCm > 10.5f)
                            res.Warnings.Add($"{np.Id}: cheek_touch palm misses cheek on {lbl} by {ev.DistToCheekCm:0.0} cm");
                    }
                }
                if (mo.FadeOut && np.Fade == null) res.Hard.Add($"{np.Id}: fade to black missing");
            }
            // Stationary InterpTrackMove yaw-spin check: flag large in-place rotations without a walk/turn clip.
            foreach (var (actor, akeys) in np.ActorKeys)
            {
                if (akeys.Count < 2) continue;
                bool hasWalkOrTurn = np.Gestures.TryGetValue(actor, out var ag) && ag.Keys.Any(k => k.Why is "walk" or "turn");
                for (int ki = 1; ki < akeys.Count; ki++)
                {
                    float dist = MathX.FlatDist(V(akeys[ki - 1].Pos), V(akeys[ki].Pos));
                    float dyaw = MathF.Abs(MathX.Wrap(akeys[ki].Yaw - akeys[ki - 1].Yaw));
                    if (dist < 5f && dyaw > 20f && !hasWalkOrTurn)
                        res.Warnings.Add($"{np.Id}: {actor} spins {dyaw:0} deg in place ({akeys[ki - 1].T:0.1}-{akeys[ki].T:0.1}s) without a turn clip");
                }
            }
            if (np.Novelty is { Distance: < 0.35f } nv) res.CloseToBioWare.Add($"{np.Id}: shot pattern {nv.Distance:0.00} from {nv.Nearest}");
            // Walks: the visible body must stay on clear floor and face along its travel direction.
            foreach (var (actor, g) in np.Gestures)
            {
                if (g.Keys.FirstOrDefault(k => k.Why == "walk") is { } wk)
                {
                    if (scene.Geo != null)
                        for (float t = 0; t <= np.Length; t += 0.2f)
                        {
                            var o = scene.BodiesAt(np, t).At[actor].Origin;
                            if (scene.Geo.Floor(o + new Vector3(0, 0, 40), 300) is not { } f || MathF.Abs(f - (o.Z - 88)) > 15)
                            { res.Hard.Add($"{np.Id}: {actor}'s walk leaves the floor at {t:0.0}s ({o.X:0},{o.Y:0})"); break; }
                        }
                    bool isExitTurn = wk.Anim.Contains("ExitTurn", StringComparison.OrdinalIgnoreCase);
                    float t0 = wk.T + (isExitTurn ? 0.85f : 0.08f), t1 = MathF.Min(np.Length, t0 + 0.60f);
                    if (t1 > t0 + 0.1f)
                    {
                        var b0 = scene.BodiesAt(np, t0); var b1 = scene.BodiesAt(np, t1);
                        if (b0.At.TryGetValue(actor, out var p0) && b1.At.TryGetValue(actor, out var p1) && MathX.FlatDist(p0.Origin, p1.Origin) > 15f)
                        {
                            float travelYaw = MathX.YawOf(p1.Origin - p0.Origin);
                            float faceOff = MathF.Abs(MathX.Wrap(b0.Yaw.GetValueOrDefault(actor) - travelYaw));
                            if (faceOff > 85f) res.Hard.Add($"{np.Id}: {actor} walks {faceOff:0} deg off facing direction");
                            else if (faceOff > 62f) res.Warnings.Add($"{np.Id}: {actor} starts walk {faceOff:0} deg off travel direction");
                        }
                    }
                }
                // Kinematic check: warn if speaker nods on a question line.
                if (actor.Equals(np.Speaker, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(np.Text) && np.Text.Contains('?'))
                    foreach (var k in g.Keys.Where(k => k.Why is not ("walk" or "turn")))
                        if (AnimCatalog.Get(k.Set, k.Anim, style) is { } meta && meta.Tags.Contains("head_nod"))
                            res.Warnings.Add($"{np.Id}: speaker {actor} plays head-nod clip {k.Set}.{k.Anim} on a question line");
            }
        }
        CheckPacing(plan, res, doc, compiledLoc, compiledMain);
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

    static void CheckPacing(Plan plan, CheckResult res, DialogueDoc doc, string loc, string main)
    {
        if (doc == null)
        {
            try { doc = DialogueReader.Read(loc ?? plan.Pcc, plan.Conversation, main ?? plan.Main); }
            catch (Exception e) when (e is IOException or UsageException or UnauthorizedAccessException)
            {
                res.Warnings.Add($"No dialogue graph for camera pacing ({e.Message}). Checking each line in isolation.");
                doc = new DialogueDoc { Nodes = plan.Nodes.Select(n => new NodeInfo { Id = n.Id }).ToList() };
            }
        }
        res.Pacing = CameraPacing.Review(plan, doc, CheckJump);
        foreach (var issue in res.Pacing.Issues) res.Warnings.Add(issue.Reason);

        // Use the same playback edges as the duration check, including chains of skipped nodes.
        void CheckJump(NodePlan pred, NodePlan next)
        {
            static string StagingKey(NodePlan np) => string.Join("|", np.Facing.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value.LastOrDefault()?.Bone}"));
            if (StagingKey(pred) != StagingKey(next) || pred.Fade != null) return;
            var a = Scene.CamAt(pred.Shots[^1], pred.Shots[^1].End);
            var b = Scene.CamAt(next.Shots[0], next.Shots[0].Start);
            float dPos = Vector3.Distance(a.Pos, b.Pos);
            float dot = Vector3.Dot(MathX.Forward(a.Pitch, a.Yaw), MathX.Forward(b.Pitch, b.Yaw));
            float dAng = MathF.Acos(Math.Clamp(dot, -1f, 1f)) * MathX.Deg;
            float dFov = MathF.Abs(b.Fov - a.Fov);
            if (dPos < 4f && dAng < 2f && dFov < 1f) return;
            if (dPos < 45f && dAng < 24f && dFov < 5f)
                res.Warnings.Add($"{pred.Id} -> {next.Id}: jump cut (dPos={dPos:0} cm, dAng={dAng:0} deg, dFov={dFov:0.0})");
        }
    }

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
            // Post-compile BioStage static wheel camera validator: verify LOD0.RequiredBones safety, UE3 FName
            // trailing-number splitting, archetype/instance SkeletalMesh parity, and paired + fallback Cam tags.
            if (stage != null && plan.Nodes.Any(n => !n.Keep && n.IsWheelHub && n.Shots.Count > 0))
            {
                var comp = stage.GetProperty<ObjectProperty>("m_pMeshComp")?.ResolveToEntry(m) as ExportEntry
                           ?? m.Exports.FirstOrDefault(e => e.Parent == stage && e.ClassName == "SkeletalMeshComponent");
                var skExp = comp?.GetProperty<ObjectProperty>("SkeletalMesh")?.ResolveToEntry(m) as ExportEntry;
                if (skExp == null)
                    res.Package.Add($"BioStage {plan.StageTag}: missing SkeletalMesh on {comp?.ObjectName.Instanced}");
                else
                {
                    if (stage.Archetype is ExportEntry stageArch && stageArch.FileRef == m && m.Exports.Count(e => e.Archetype == stageArch) == 1)
                    {
                        var archComp = stageArch.GetProperty<ObjectProperty>("m_pMeshComp")?.ResolveToEntry(m) as ExportEntry
                                       ?? m.Exports.FirstOrDefault(e => e.Parent == stageArch && e.ClassName == "SkeletalMeshComponent");
                        var archSk = archComp?.GetProperty<ObjectProperty>("SkeletalMesh")?.ResolveToEntry(m) as ExportEntry;
                        if (archSk != skExp)
                            res.Package.Add($"BioStage {plan.StageTag}: archetype mesh ({archSk?.ObjectName.Instanced}) differs from instance mesh ({skExp.ObjectName.Instanced})");
                    }
                    var sk = ObjectBinary.From<SkeletalMesh>(skExp);
                    int reqBones = sk.LODModels is { Length: > 0 } ? sk.LODModels[0].RequiredBones.Length : 0;
                    if (reqBones > 0 && sk.RefSkeleton.Length > reqBones)
                        res.Package.Add($"BioStage {plan.StageTag}: RefSkeleton has {sk.RefSkeleton.Length} bones > LOD0.RequiredBones ({reqBones}) - static wheel cameras will teleport outside the level");
                    var camProps = stage.GetProperty<ArrayProperty<StructProperty>>("m_aCameraList") ?? new("m_aCameraList");
                    var stageBin = ObjectBinary.From<BioStage>(stage);
                    var skNames = sk.RefSkeleton.ToDictionary(b => b.Name.Instanced, b => b.Name, StringComparer.OrdinalIgnoreCase);
                    var propNames = camProps.Select(c => c.GetProp<NameProperty>("nmCameraTag")?.Value).Where(n => n.HasValue).ToDictionary(n => n.Value.Instanced, n => n.Value, StringComparer.OrdinalIgnoreCase);
                    var binNames = stageBin.CameraList.Keys.ToDictionary(k => k.Instanced, k => k, StringComparer.OrdinalIgnoreCase);
                    static string BoneNum(string b) => !string.IsNullOrEmpty(b) && b.StartsWith("node", StringComparison.OrdinalIgnoreCase) && b.Length > 4 && b[4..].All(char.IsDigit) ? b[4..] : null;
                    string oTag = plan.OwnerTag ?? plan.Actors.Keys.FirstOrDefault(k => !k.Equals("Player", StringComparison.OrdinalIgnoreCase));
                    foreach (var hub in plan.Nodes.Where(n => !n.Keep && n.IsWheelHub && n.Shots.Count > 0))
                    {
                        string pNum = BoneNum(hub.Facing.TryGetValue("Player", out var pf) && pf.Count > 0 ? pf[^1].Bone : null);
                        string oNum = BoneNum(oTag != null && hub.Facing.TryGetValue(oTag, out var of) && of.Count > 0 ? of[^1].Bone : null);
                        if (pNum == null || oNum == null) continue;
                        foreach (var tag in new[] { $"Cam{pNum}_{oNum}_1", $"Cam{pNum}_0_1" })
                        {
                            if (!skNames.TryGetValue(tag, out var skn)) res.Package.Add($"{hub.Id}: BioStage mesh missing wheel camera bone {tag}");
                            else if (skn.Number == 0) res.Package.Add($"{hub.Id}: BioStage bone {tag} has FName Number=0 (must use FromInstancedString for ME3 lookup)");
                            if (!propNames.TryGetValue(tag, out var pn) || !binNames.TryGetValue(tag, out var bn))
                                res.Package.Add($"{hub.Id}: BioStage m_aCameraList/binary missing wheel camera {tag}");
                            else if (pn.Number == 0 || bn.Number == 0)
                                res.Package.Add($"{hub.Id}: BioStage camera {tag} has FName Number=0");
                        }
                    }
                }
            }
        }
        using var pcc = MEPackageHandler.OpenMEPackage(loc, forceLoadFromDisk: true);
        var convExport = pcc.Exports.First(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced.Equals(plan.Conversation, StringComparison.OrdinalIgnoreCase));
        var conv = new ConversationExtended(convExport);
        conv.LoadConversation(null, false);
        var starts = DialogueReader.ConvStarts(conv);
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in pcc.Exports.Where(e => e.ClassName == "BioDynamicAnimSet"))
        {
            string set = d.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced ?? "";
            foreach (var o in d.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") ?? new("x"))
                if (o.ResolveToEntry(pcc) is IEntry entry)
                {
                    listed.Add(entry.ObjectName.Instanced);
                    if (entry is ExportEntry e && e.GetProperty<NameProperty>("SequenceName")?.Value.Instanced is { } sn)
                        listed.Add($"{set}.{sn}");
                }
        }
        bool HasClip(string set, string anim) => listed.Contains(Clips.ObjectName(set, anim)) || listed.Contains($"{set}.{anim}");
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
            // Collapse same-camera wheel-reply reinforcement keys (t <= 0.40s) before comparing shot count.
            int logicalCuts = 0;
            for (int ci = 0; ci < cuts.Count; ci++)
            {
                bool reinforce = ci > 0 && (cuts[ci].GetProp<FloatProperty>("Time")?.Value ?? 99) <= 0.40f
                    && string.Equals(cuts[ci].GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced,
                                     cuts[ci - 1].GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced, StringComparison.OrdinalIgnoreCase);
                if (reinforce) continue;
                float actual = cuts[ci].GetProp<FloatProperty>("Time")?.Value ?? -1;
                if (logicalCuts < np.Shots.Count && Math.Abs(actual-np.Shots[logicalCuts].Start)>.025f)
                    res.Package.Add($"{np.Id}: cut {logicalCuts+1} at {actual:0.000}s, expected {np.Shots[logicalCuts].Start:0.000}s");
                logicalCuts++;
            }
            if (logicalCuts != np.Shots.Count) res.Package.Add($"{np.Id}: {logicalCuts} cuts written for {np.Shots.Count} shots");
            var direction=plan.Spec?.Directions.GetValueOrDefault(np.Id);
            if (direction?.FaceCurves?.Count > 0 || np.Gaze?.Any(q => q.EyePitch.HasValue) == true)
            {
                int checkedLines = 0;
                foreach (bool male in new[] { false, true })
                {
                    if (conv.GetFaceFX(node.IsReply ? -2 : node.SpeakerIndex, male) is not ExportEntry fx || fx.FileRef != pcc) continue;
                    string name = $"FXA_{node.LineStrRef}_{(male ? "M" : "F")}";
                    var set = ObjectBinary.From<FaceFXAnimSet>(fx);
                    var line = set.Lines.FirstOrDefault(l => l.NameAsString.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (line == null) continue;
                    checkedLines++;
                    if (line.NumKeys.Count != line.AnimationNames.Count || line.NumKeys.Sum() != line.Points.Count)
                    {
                        res.Package.Add($"{np.Id}: invalid FaceFX point counts on {name}");
                        continue;
                    }
                    int Curve(string s) => line.AnimationNames.FindIndex(i => set.Names[i].Equals(s, StringComparison.OrdinalIgnoreCase));
                    if (np.Gaze?.Any(q => q.EyePitch.HasValue) == true && Curve("Gaze_Eye_Pitch") < 0)
                        res.Package.Add($"{np.Id}: missing gaze pitch on {name}");
                    foreach (var (channel, points) in direction?.FaceCurves ?? [])
                    {
                        int index = Curve(channel);
                        int first = line.NumKeys.Take(index).Sum();
                        if (index < 0 || line.NumKeys[index] != points.Count || points.Where((k,i) =>
                            Math.Abs(line.Points[first+i].time - k.T) > .002f || Math.Abs(line.Points[first+i].weight - k.Value) > .002f).Any())
                            res.Package.Add($"{np.Id}: FaceFX {channel} differs on {name}");
                    }
                }
                if (checkedLines == 0) res.Package.Add($"{np.Id}: no local FaceFX line for the authored performance");
            }
            if (direction?.DualFocus==true || direction?.FocusKeys!=null)
            {
                var track=groups.SelectMany(Tracks).FirstOrDefault(t=>t.ClassName=="BioEvtSysTrackDOF");
                var keys=track?.GetProperty<ArrayProperty<StructProperty>>("m_aDOFData");
                var times=track?.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
                if (keys?.Count!=np.Dof.Count || times?.Count!=np.Dof.Count) res.Package.Add($"{np.Id}: missing or incomplete focus track");
                else for (int i=0;i<keys.Count;i++)
                {
                    var k=np.Dof[i];
                    bool Diff(string field,float expected) => Math.Abs((keys[i].GetProp<FloatProperty>(field)?.Value ?? -99)-expected)>.01f;
                    if (Diff("fFocusDistance",k.Focus) || Diff("fFocusInnerRadius",k.Inner) || Diff("fInterpolateSeconds",k.InterpolateSeconds)
                        || Diff("fBlurKernelSize",k.Blur) || Math.Abs((times[i].GetProp<FloatProperty>("fTime")?.Value ?? -1)-k.T)>.01f)
                        res.Package.Add($"{np.Id}: focus key {i+1} differs from plan");
                }
            }
            foreach (var cues in (np.Gaze ?? []).GroupBy(q=>q.Actor))
            {
                string Name(string tag) => tag==plan.OwnerTag ? "Owner" : tag;
                var track=groups.SelectMany(Tracks).FirstOrDefault(t=>t.ClassName=="BioEvtSysTrackLookAt" &&
                    t.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced==Name(cues.Key));
                var times=track?.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys");
                var keys=track?.GetProperty<ArrayProperty<StructProperty>>("m_aLookAtKeys");
                foreach (var q in cues)
                {
                    int i=times?.ToList().FindIndex(t=>Math.Abs((t.GetProp<FloatProperty>("fTime")?.Value ?? -1)-q.T)<.01f) ?? -1;
                    if (i<0 || keys==null || i>=keys.Count || keys[i].GetProp<BoolProperty>("bEnabled")?.Value!=(q.Target!="none")
                        || q.Target!="none" && keys[i].GetProp<NameProperty>("nmFindActor")?.Value.Instanced!=Name(q.Target))
                        res.Package.Add($"{np.Id}: {q.Actor} gaze differs at {q.T:0.00}s");
                }
            }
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
                            && !HasClip(set, anim)) res.Package.Add($"{np.Id}: clip {set}.{anim} is not in any BioDynamicAnimSet");
                if (t.GetProperty<NameProperty>("nmStartingPoseSet")?.Value.Instanced is { } ps && ps != "None"
                    && !HasClip(ps, t.GetProperty<NameProperty>("nmStartingPoseAnim")?.Value.Instanced ?? "")) res.Package.Add($"{np.Id}: idle {ps} is not in any BioDynamicAnimSet");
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
