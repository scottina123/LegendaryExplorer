using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Dialogue;
using LexCutscene.Gen;
using LexCutscene.Util;

namespace LexCutscene;

static class Studio
{
    public static string Run(string verb, Args a)
    {
        DialogueDoc Dialogue() => DialogueReader.Read(a.Require("pcc"), a.Require("conv"), a.Get("main"));
        string Result(object v) => Verbs.Emit(a, Json.Write(v));
        switch (verb)
        {
            case "controls": return Result(Capture.Rehearsal.Controls());
            case "session": return Json.Write(Capture.Rehearsal.Run(a));
            case "branches": return Json.Write(Capture.Rehearsal.Branches(a));
            case "compare": return Json.Write(Capture.Rehearsal.Compare(a));
            case "assets":
                {
                    using var p = Env.Open(Env.ResolvePackage(a.Require("pcc")));
                    return Result(p.Exports.Where(e => (e.ClassName is "SkeletalMesh" or "WwiseStream" or "FaceFXAnimSet" or "BioMorphFace")
                        && e.InstancedFullPath.Contains(a.Get("query") ?? "", StringComparison.OrdinalIgnoreCase)).Select(e =>
                        {
                            var mesh = e.ClassName == "SkeletalMesh" ? ObjectBinary.From<SkeletalMesh>(e) : null;
                            return new
                            {
                                export = e.UIndex,
                                e.ClassName,
                                path = e.InstancedFullPath,
                                lods = mesh?.LODModels.Select(l => l.NumVertices),
                                bones = a.Flag("bones") ? mesh?.RefSkeleton.Select(b => new { name = b.Name.Instanced, parent = mesh.RefSkeleton[b.ParentIndex].Name.Instanced, position = MathX.A(b.Position) }) : null,
                                channels = e.ClassName == "FaceFXAnimSet" ? ObjectBinary.From<FaceFXAnimSet>(e).Names.Where(s => !s.StartsWith("m_") && !s.StartsWith("FXA_")) : null
                            };
                        }).ToList());
                }
            case "sample":
            case "rig-preview":
            case "audit":
                {
                    var plan = Json.ReadFile<Plan>(a.Require("plan"));
                    if (a.Get("cast") is { } file)
                    {
                        foreach (var (tag, member) in Json.ReadFile<Dictionary<string, CastMember>>(file))
                        {
                            string key = tag == plan.OwnerTag && plan.Spec.Cast.ContainsKey("Owner") ? "Owner" : tag;
                            if (tag == "Owner" && plan.Spec.Cast.ContainsKey(plan.OwnerTag)) key = plan.OwnerTag;
                            if (!plan.Actors.ContainsKey(tag == "Owner" ? plan.OwnerTag : tag)) throw new UsageException($"Unknown actor {tag}");
                            var c = plan.Spec.Cast.TryGetValue(key, out var existing) ? existing : plan.Spec.Cast[key] = new();
                            c.Meshes = member.Meshes ?? c.Meshes;
                            c.Landmarks = member.Landmarks ?? c.Landmarks;
                        }
                    }
                    string loc = a.Get("pcc"), main = a.Get("main") ?? plan.Main;
                    var doc = DialogueReader.Read(loc ?? plan.Pcc, plan.Conversation, main);
                    using var pkg = Env.Open(loc ?? plan.Pcc);
                    var rig = new Rig(plan, pkg, loc == null ? null : doc);
                    var skins = plan.Actors.Keys.SelectMany(actor => (rig.Cast(actor)?.Meshes ?? []).Select(m => new Skin(rig, actor, m))).ToList();
                    int fps = Math.Clamp(a.Int("fps", 24), 1, 60);
                    if (verb == "audit") return Result(Audit.Run(plan, rig, doc, loc, main, fps, a.Get("node")));
                    var n = plan.Nodes.FirstOrDefault(n => n.Id == a.Require("node") && !n.Keep) ?? throw new UsageException("Expected a generated node");
                    if (verb == "rig-preview") return RigPreview.Write(plan, rig, n, skins, fps, a.Require("out"), a.Flag("geometry"));
                    float time = a.Float("time", 0);
                    return Result(n.Gestures.Keys.Select(actor =>
                    {
                        var body = rig.At(n, actor, time);
                        return new { actor, body.EyeAngle, bones = body.World.ToDictionary(p => p.Key, p => MathX.A(p.Value.P)), rig.Warnings };
                    }).ToList());
                }
            case "voice":
                return Result(Voice.Read(a.Require("pcc"), Dialogue().Node(a.Require("node")) ?? throw new UsageException("Unknown node"),
                    new() { Wave = a.Get("wave"), Words = a.Get("words"), Gender = a.Get("gender"), Stream = a.Int("stream", 0) }));
            case "profile":
                return Result(Profile(a.Require("actor"), a.Get("corpus"), a.Get("corpus") == null ? Dialogue() : null));
            default: throw new UsageException($"Unknown command '{verb}'\n{Verbs.Usage}");
        }
    }

    public static IEnumerable<(string Actor, ExportEntry Track)> Tracks(IMEPackage pkg, DialogueDoc doc, NodeInfo node)
    {
        if (node?.InterpData == null || pkg.FindExport(node.InterpData) is not { } interp) yield break;
        IEnumerable<ExportEntry> Refs(ExportEntry exp, string name) =>
            exp.GetProperty<ArrayProperty<ObjectProperty>>(name)?.Select(o => o.ResolveToEntry(pkg)).OfType<ExportEntry>() ?? [];
        foreach (var tr in Refs(interp, "InterpGroups").SelectMany(g => Refs(g, "InterpTracks")))
        {
            var actor = tr.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced ?? "";
            yield return (actor.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? doc.OwnerTag : actor, tr);
        }
    }

    static PerformanceProfile Profile(string actor, string corpus, DialogueDoc doc)
    {
        if (actor == "Owner" && doc != null) actor = doc.OwnerTag;
        var p = new PerformanceProfile { Name = actor };
        var speaker = new List<float>();
        var listener = new List<float>();
        var weights = new List<float>();
        int active = 0;
        bool IsActor(string tag) => actor.Equals(tag, StringComparison.OrdinalIgnoreCase);
        void Count(Dictionary<string, float> map, string name) => map[name] = map.GetValueOrDefault(name) + 1;
        void Pose(string set, string anim)
        {
            if (Valid(set, anim)) Count(p.Poses, set + "." + anim);
        }
        bool Valid(string set, string anim) => set is not (null or "" or "None") && anim is not (null or "" or "None");
        void Gesture(string set, string anim, float rate, float weight, bool speaks)
        {
            if (!Valid(set, anim)) return;
            string clip = set + "." + anim.Split("_LC_")[0];
            Count(p.Clips, clip);
            Count(speaks ? p.SpeakerClips : p.ListenerClips, clip);
            (speaks ? speaker : listener).Add(rate > 0 ? rate : 1);
            weights.Add(weight > 0 ? weight : 1);
        }
        if (corpus != null)
        {
            var owners = new Dictionary<string, string>();
            string contexts = Path.Combine(corpus, "conversation_stages.jsonl");
            string conversations = Path.Combine(corpus, "conversations.jsonl");
            if (File.Exists(contexts) && File.Exists(conversations))
            {
                var stages = Json.Lines(contexts).ToDictionary(x => x.S("id"), x => x["links"].S("Owner"));
                foreach (var row in Json.Lines(conversations))
                    if (!row.B("isAmbient") && Env.GameFiles.TryGetValue(row.S("file"), out var copies) &&
                        copies.Any(path => !path.Contains(@"\DLC_MOD_", StringComparison.OrdinalIgnoreCase)))
                        owners[row.S("id")] = stages.GetValueOrDefault(row.S("chosenStageContextId") ?? "");
            }
            foreach (var n in Json.Lines(Path.Combine(corpus, "nodes.jsonl")))
            {
                string id = n.S("conversationId") ?? "";
                if (owners.Count > 0 && !owners.ContainsKey(id)) continue;
                bool Matches(string tag) => IsActor(tag) || tag == "Owner" && IsActor(owners.GetValueOrDefault(id));
                bool speaks = Matches(n.S("speaker"));
                if (!speaks && !Matches(n.S("listener"))) continue;
                p.Lines++;
                int before = weights.Count;
                Count(p.Moods, Style.Mood.Classify(n.S("text"), n.S("stageDirection")));
                foreach (var t in n["timeline"]?["tracks"]?.AsArray() ?? [])
                {
                    if (t.S("kind") != "gesture" || !Matches(t.S("actor"))) continue;
                    Pose(t["settings"].S("nmStartingPoseSet"), t["settings"].S("nmStartingPoseAnim"));
                    foreach (var k in t["keys"]?.AsArray() ?? [])
                        Gesture(k.S("nmGestureSet"), k.S("nmGestureAnim"), k.F("fPlayRate", 1), k.F("fWeight", 1), speaks);
                }
                if (weights.Count > before) active++;
            }
        }
        else
        {
            using var pkg = Env.Open(doc.LocPackage);
            var dialogue = doc.Nodes.Where(n => IsActor(n.Speaker) || IsActor(n.Listener)).ToList();
            var ids = dialogue.Where(n => IsActor(n.Speaker)).Select(n => n.StrRef).ToHashSet();
            foreach (var fx in pkg.Exports.Where(e => e.ClassName == "FaceFXAnimSet"))
            {
                var set = ObjectBinary.From<FaceFXAnimSet>(fx);
                foreach (var l in set.Lines)
                {
                    if (!int.TryParse(l.NameAsString?.Split('_').ElementAtOrDefault(1), out int id) || !ids.Contains(id)) continue;
                    foreach (var index in l.AnimationNames)
                        if (set.Names[index].StartsWith("E_")) Count(p.Expressions, set.Names[index]);
                }
            }
            foreach (var n in dialogue)
            {
                p.Lines++;
                int before = weights.Count;
                Count(p.Moods, Style.Mood.Classify(n.Text, n.StageDirection));
                foreach (var (tag, t) in Tracks(pkg, doc, n))
                {
                    if (t.ClassName != "BioEvtSysTrackGesture" || !IsActor(tag)) continue;
                    Pose(t.GetProperty<NameProperty>("nmStartingPoseSet")?.Value.Instanced, t.GetProperty<NameProperty>("nmStartingPoseAnim")?.Value.Instanced);
                    foreach (var k in t.GetProperty<ArrayProperty<StructProperty>>("m_aGestures")?.AsEnumerable() ?? [])
                        Gesture(k.GetProp<NameProperty>("nmGestureSet")?.Value.Instanced, k.GetProp<NameProperty>("nmGestureAnim")?.Value.Instanced,
                            k.GetProp<FloatProperty>("fPlayRate")?.Value ?? 1, k.GetProp<FloatProperty>("fWeight")?.Value ?? 1, IsActor(n.Speaker));
                }
                if (weights.Count > before) active++;
            }
        }
        if (p.Lines == 0) throw new UsageException($"No dialogue for {actor}");
        p.SpeakerRate = speaker.DefaultIfEmpty(1).Average();
        p.ListenerRate = listener.DefaultIfEmpty(1).Average();
        p.Weight = weights.DefaultIfEmpty(1).Average();
        p.Frequency = active / (float)p.Lines;
        p.Skeleton = p.Poses.Concat(p.Clips).OrderByDescending(x => x.Value).Select(x => x.Key.Split('_')[0]).FirstOrDefault(s => s is "HMM" or "HMF");
        return p;
    }
}
