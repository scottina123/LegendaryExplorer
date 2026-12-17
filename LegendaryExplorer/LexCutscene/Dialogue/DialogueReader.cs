using System.Numerics;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK.ME2ME3;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Dialogue;

/// <summary>Everything the director needs to know about one conversation, read from its packages.</summary>
sealed class DialogueDoc
{
    public string Conversation;
    public string LocPackage, MainPackage;
    public List<SpeakerInfo> Speakers = new();
    public List<string> StartNodes = new();
    public StageInfo Stage;
    public Dictionary<string, string> Links = new();   // StartConversation variable links: Owner, Player, Node0.. -> actor tag
    public List<NodeInfo> Nodes = new();
    public List<string> Warnings = new();

    public NodeInfo Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);
    public string OwnerTag => Links.GetValueOrDefault("Owner") ?? Speakers.FirstOrDefault(s => s.Index == -1)?.Tag ?? "Owner";
}

sealed class SpeakerInfo { public int Index; public string Tag; }

sealed class NodeInfo
{
    public string Id;                 // E# entry (NPC) or R# reply (player)
    public bool IsReply;
    public string Speaker, Listener;  // actor tags ("Player" for Shepard)
    public string Text, StageDirection;
    public int StrRef;
    public string Category;           // for replies: wheel slot of the link that leads here (first one)
    public string Paraphrase;
    public List<string> Next = new(), Prev = new();
    public int ExportId, CameraIntimacy;
    public bool Skippable, NonTextLine, IsAmbient;
    public string InterpData;         // instanced path, null when the node has no matinee
    public float Length, VoStart;
    public float? SpeechEnd;          // last mouth activity (FaceFX), relative to node start
    public List<Phrase> Phrases;      // speech segments from FaceFX (relative to node start)
    public List<float> Stresses;      // emphasis peaks (relative to node start)
    public string FaceFx;
    public List<string> TrackSummary = new();
    public bool LoopsBack;            // a reply that returns to an entry already on the path (INVESTIGATE style)
    public int Depth;                 // BFS depth from the start nodes
}

sealed class Phrase { public float Start, End; }

sealed class StageInfo
{
    public string Tag, Path, MeshPath;
    public int UIndex;
    public Vector3 Origin;
    public float Yaw;
    public List<StageBone> Bones = new();
}

sealed class StageBone { public string Name; public Vector3 World; public float Yaw; public bool IsNode; }

static class DialogueReader
{
    static Dictionary<int, string> tlk;

    public static string Tlk(int id) => id > 0 && LoadTlk().TryGetValue(id, out var s) ? s : null;

    static Dictionary<int, string> LoadTlk()
    {
        if (tlk != null) return tlk;
        Env.InitLib();
        tlk = new Dictionary<int, string>();
        var files = LegendaryExplorerCore.GameFilesystem.MELoadedFiles
            .GetFilesLoadedInGame(MEGame.LE3, includeModDLC: true, additionalExtensions: [".tlk"])
            .Values.Where(f => f.EndsWith("_INT.tlk", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Contains(@"\DLC\", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        foreach (var f in files)
        {
            try
            {
                foreach (var sr in new ME2ME3TalkFile(f).StringRefs)
                    if (sr.Data != null) tlk[sr.StringID] = sr.Data;
            }
            catch { /* broken mod TLK */ }
        }
        return tlk;
    }

    public static DialogueDoc Read(string locPackage, string convName, string mainPackage = null)
    {
        locPackage = Env.ResolvePackage(locPackage);
        using var pcc = Env.Open(locPackage);
        var convExport = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced.Equals(convName, StringComparison.OrdinalIgnoreCase))
                         ?? throw new UsageException($"no BioConversation {convName} in {locPackage}");
        var conv = new ConversationExtended(convExport);
        conv.LoadConversation((id, _) => Tlk(id), detailedParse: true);

        var doc = new DialogueDoc { Conversation = convExport.ObjectName.Instanced, LocPackage = locPackage };
        foreach (var s in conv.Speakers) doc.Speakers.Add(new SpeakerInfo { Index = s.SpeakerID, Tag = s.SpeakerName });
        doc.MainPackage = mainPackage != null ? Env.ResolvePackage(mainPackage) : GuessMain(locPackage);
        if (doc.MainPackage != null) ReadStage(doc);
        else doc.Warnings.Add("main (non-LOC) package not found: stage and actor links unknown");

        var starts = ConvStarts(conv);
        string Tag(int speakerIndex) => speakerIndex switch
        {
            -2 => "Player",
            -1 => doc.OwnerTag,
            _ => conv.Speakers.FirstOrDefault(s => s.SpeakerID == speakerIndex)?.SpeakerName ?? $"Speaker{speakerIndex}"
        };

        var entries = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
        var replies = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList");
        var byId = new Dictionary<string, NodeInfo>();
        foreach (var (list, isReply) in new[] { (conv.EntryList, false), (conv.ReplyList, true) })
        {
            for (int i = 0; i < list.Count; i++)
            {
                var n = list[i];
                var info = new NodeInfo
                {
                    Id = (isReply ? "R" : "E") + i,
                    IsReply = isReply,
                    Text = n.Line ?? Tlk(n.LineStrRef) ?? "",
                    StrRef = n.LineStrRef,
                    ExportId = n.ExportID,
                    CameraIntimacy = n.CameraIntimacy,
                    Skippable = n.IsSkippable,
                    NonTextLine = n.IsNonTextLine,
                    IsAmbient = n.IsAmbient,
                    FaceFx = n.LineStrRef > 0 ? $"FXA_{n.LineStrRef}_M" : null,
                };
                info.Speaker = isReply ? "Player" : Tag(n.SpeakerIndex);
                info.Listener = n.Listener == -3 ? (isReply ? doc.OwnerTag : "Player") : Tag(n.Listener);
                if (info.Text == "No data") info.Text = "";
                var interp = n.InterpData ?? conv.ParseSingleNodeInterpData(n, starts);
                if (interp != null)
                {
                    info.InterpData = interp.InstancedFullPath;
                    info.Length = interp.GetProperty<FloatProperty>("InterpLength")?.Value ?? n.InterpLength;
                    ReadTracks(interp, info);
                }
                byId[info.Id] = info;
                doc.Nodes.Add(info);
            }
        }

        // Links: entry -> replies (with wheel category), reply -> entries.
        for (int i = 0; i < entries.Count; i++)
        {
            var from = byId["E" + i];
            foreach (var link in entries[i].GetProp<ArrayProperty<StructProperty>>("ReplyListNew") ?? new ArrayProperty<StructProperty>("x"))
            {
                string to = "R" + link.GetProp<IntProperty>("nIndex").Value;
                if (!byId.TryGetValue(to, out var target)) continue;
                from.Next.Add(to);
                target.Prev.Add(from.Id);
                target.Category ??= link.GetProp<EnumProperty>("Category")?.Value.Instanced;
                target.Paraphrase ??= Tlk(link.GetProp<StringRefProperty>("srParaphrase")?.Value ?? 0);
            }
        }
        for (int i = 0; i < replies.Count; i++)
        {
            var from = byId["R" + i];
            foreach (var e in replies[i].GetProp<ArrayProperty<IntProperty>>("EntryList") ?? new ArrayProperty<IntProperty>("x"))
            {
                string to = "E" + e.Value;
                if (!byId.TryGetValue(to, out var target)) continue;
                from.Next.Add(to);
                target.Prev.Add(from.Id);
            }
        }
        foreach (var kv in conv.StartingList) doc.StartNodes.Add("E" + kv.Value);
        doc.StartNodes = doc.StartNodes.Distinct().ToList();

        foreach (var sd in conv.StageDirections)
            foreach (var n in doc.Nodes.Where(n => sd.StageStrRef > 0 && n.StrRef == sd.StageStrRef))
                n.StageDirection = sd.Direction;

        // Depth and loop-backs along every path from the start nodes.
        var depth = new Dictionary<string, int>();
        var queue = new Queue<string>();
        foreach (var s in doc.StartNodes) { depth[s] = 0; queue.Enqueue(s); }
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var nx in byId[id].Next)
                if (!depth.ContainsKey(nx)) { depth[nx] = depth[id] + 1; queue.Enqueue(nx); }
        }
        foreach (var n in doc.Nodes)
        {
            n.Depth = depth.GetValueOrDefault(n.Id, -1);
            n.LoopsBack = n.Next.Any(nx => depth.TryGetValue(nx, out int d) && n.Depth >= 0 && d <= n.Depth);
        }

        ReadFaceFx(conv, doc);
        return doc;
    }

    static void ReadTracks(ExportEntry interp, NodeInfo info)
    {
        foreach (var g in Matinee.Groups(interp))
        {
            string gname = Matinee.GroupName(g);
            foreach (var t in Matinee.Tracks(g))
            {
                info.TrackSummary.Add($"{gname}/{t.ClassName}");
                if (t.ClassName == "BioEvtSysTrackVOElements")
                    info.VoStart = t.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.FirstOrDefault()?.GetProp<FloatProperty>("fTime")?.Value ?? 0;
            }
        }
    }

    public static Dictionary<int, ExportEntry> ConvStarts(ConversationExtended conv)
    {
        var d = new Dictionary<int, ExportEntry>();
        if (conv.Sequence is not ExportEntry seq) return d;
        foreach (var o in seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects") ?? new ArrayProperty<ObjectProperty>("x"))
            if (o.ResolveToEntry(seq.FileRef) is ExportEntry e && e.ClassName == "BioSeqEvt_ConvNode")
                d.TryAdd(e.GetProperty<IntProperty>("m_nNodeID")?.Value ?? -1, e);
        return d;
    }

    static string GuessMain(string loc)
    {
        string name = Path.GetFileNameWithoutExtension(loc);
        int i = name.IndexOf("_LOC_", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        string candidate = Path.Combine(Path.GetDirectoryName(loc), name[..i] + ".pcc");
        if (File.Exists(candidate)) return candidate;
        try { return Env.ResolvePackage(name[..i]); } catch { return null; }
    }

    static readonly string[] StartConvClasses = ["BioSeqAct_StartConversation", "SFXSeqAct_StartConversation", "SFXSeqAct_StartAmbientConv"];

    /// <summary>Finds the StartConversation for this conversation in the main package, its actor links and its BioStage.</summary>
    static void ReadStage(DialogueDoc doc)
    {
        using var main = Env.Open(doc.MainPackage);
        foreach (var sc in main.Exports.Where(e => StartConvClasses.Contains(e.ClassName)))
        {
            var links = KismetHelper.GetVariableLinks(sc.GetProperties(), main);
            bool ours = links.Any(l => l.LinkedNodes.OfType<ExportEntry>().Any(v =>
                v.GetProperty<ObjectProperty>("ObjValue")?.ResolveToEntry(main)?.ObjectName.Instanced.Equals(doc.Conversation, StringComparison.OrdinalIgnoreCase) == true))
                || sc.GetProperty<ObjectProperty>("Conv")?.ResolveToEntry(main)?.ObjectName.Instanced.Equals(doc.Conversation, StringComparison.OrdinalIgnoreCase) == true;
            if (!ours) continue;
            ExportEntry stage = null;
            foreach (var l in links)
            {
                foreach (var v in l.LinkedNodes.OfType<ExportEntry>())
                {
                    if (v.ClassName == "SeqVar_Player") { doc.Links[l.LinkDesc] = "Player"; continue; }
                    if (v.GetProperty<StrProperty>("m_sObjectTagToFind")?.Value is { Length: > 0 } findTag) { doc.Links[l.LinkDesc] = findTag; continue; }
                    if (v.GetProperty<NameProperty>("m_sObjectTagToFind")?.Value.Instanced is { Length: > 0 } findName && findName != "None") { doc.Links[l.LinkDesc] = findName; continue; }
                    var obj = v.GetProperty<ObjectProperty>("ObjValue")?.ResolveToEntry(main) as ExportEntry;
                    if (obj == null) continue;
                    if (obj.ClassName == "BioStage") { stage = obj; continue; }
                    if (obj.ClassName == "BioConversation") continue;
                    string tag = obj.GetProperty<NameProperty>("Tag")?.Value.Instanced ?? obj.ObjectName.Instanced;
                    doc.Links[l.LinkDesc] = tag;
                }
            }
            if (!doc.Links.ContainsKey("Owner"))
            {
                try { if (ConversationExtended.ResolveOwnerFromStartConv(sc) is { Length: > 0 } owner) doc.Links["Owner"] = owner; } catch { }
            }
            if (stage != null) doc.Stage = ReadStageActor(stage);
            break;
        }
        if (doc.Stage == null) doc.Warnings.Add($"no StartConversation with a BioStage for {doc.Conversation} in {Path.GetFileName(doc.MainPackage)}");
    }

    public static StageInfo ReadStageActor(ExportEntry stage)
    {
        var pcc = stage.FileRef;
        var info = new StageInfo
        {
            Tag = stage.GetProperty<NameProperty>("Tag")?.Value.Instanced,
            Path = stage.InstancedFullPath,
            UIndex = stage.UIndex,
            Origin = stage.GetProperty<StructProperty>("location") is { } loc ? CommonStructs.GetVector3(loc) : Vector3.Zero,
            Yaw = (stage.GetProperty<StructProperty>("Rotation")?.GetProp<IntProperty>("Yaw")?.Value ?? 0) * 360f / 65536f,
        };
        var cache = new PackageCache();
        var comp = Archetyped(stage, "m_pMeshComp", cache);
        ExportEntry mesh = comp != null ? Archetyped(comp, "SkeletalMesh", cache) : null;
        if (mesh == null) return info;
        info.MeshPath = mesh.InstancedFullPath;
        var sk = ObjectBinary.From<SkeletalMesh>(mesh);
        var worldPos = new Vector3[sk.RefSkeleton.Length];
        var worldRot = new Quaternion[sk.RefSkeleton.Length];
        var stageRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, info.Yaw * MathX.Rad);
        for (int i = 0; i < sk.RefSkeleton.Length; i++)
        {
            var b = sk.RefSkeleton[i];
            var q = new Quaternion(b.Orientation.X, b.Orientation.Y, b.Orientation.Z, b.Orientation.W);
            if (i == 0 || b.ParentIndex == i) { worldRot[i] = stageRot; worldPos[i] = info.Origin; }
            else
            {
                int p = b.ParentIndex;
                worldRot[i] = Quaternion.Normalize(worldRot[p] * q);
                worldPos[i] = worldPos[p] + Vector3.Transform(b.Position, worldRot[p]);
            }
            float yaw = 2 * MathF.Atan2(worldRot[i].Z, worldRot[i].W) * MathX.Deg;
            string name = b.Name.Instanced;
            info.Bones.Add(new StageBone
            {
                Name = name,
                World = worldPos[i],
                Yaw = MathX.Wrap(yaw),
                IsNode = name.StartsWith("node", StringComparison.OrdinalIgnoreCase) || name.StartsWith("pup", StringComparison.OrdinalIgnoreCase),
            });
        }
        return info;
    }

    /// <summary>
    /// Speech timing for every node of a conversation (no TLK, no stage): node id -> phrases and stresses relative to
    /// node start. Used by the style builder over the whole game.
    /// </summary>
    public static Dictionary<string, (List<Phrase> Phrases, List<float> Stresses)> SpeechTiming(ExportEntry convExport)
    {
        var result = new Dictionary<string, (List<Phrase>, List<float>)>();
        var conv = new ConversationExtended(convExport);
        conv.LoadConversation(null, detailedParse: false);
        var starts = ConvStarts(conv);
        var sets = new Dictionary<int, FaceFXAnimSet>();
        FaceFXAnimSet SetFor(int speaker)
        {
            if (sets.TryGetValue(speaker, out var s)) return s;
            try { s = conv.GetFaceFX(speaker, isMale: true) is ExportEntry e ? ObjectBinary.From<FaceFXAnimSet>(e) : null; } catch { s = null; }
            return sets[speaker] = s;
        }
        foreach (var (list, isReply) in new[] { (conv.EntryList, false), (conv.ReplyList, true) })
        {
            for (int i = 0; i < list.Count; i++)
            {
                var n = list[i];
                string fx = DefaultFaceFxName(conv, n);
                if (string.IsNullOrEmpty(fx)) continue;
                var set = SetFor(isReply ? -2 : n.SpeakerIndex) ?? SetFor(-1);
                var line = set?.Lines.FirstOrDefault(l => l.NameAsString.Equals(fx, StringComparison.OrdinalIgnoreCase));
                if (line == null) continue;
                float vo = 0;
                try
                {
                    var interp = conv.ParseSingleNodeInterpData(n, starts);
                    if (interp != null)
                        foreach (var g in Matinee.Groups(interp))
                            foreach (var t in Matinee.Tracks(g).Where(t => t.ClassName == "BioEvtSysTrackVOElements"))
                                vo = t.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.FirstOrDefault()?.GetProp<FloatProperty>("fTime")?.Value ?? 0;
                }
                catch { }
                var a = FaceFxActivity.Analyze(set, line);
                result[(isReply ? "R" : "E") + i] = (a.Phrases.Select(p => new Phrase { Start = p.Start + vo, End = p.End + vo }).ToList(), a.Stresses.Select(t => t + vo).ToList());
            }
        }
        return result;
    }

    /// <summary>LE3 FaceFX line names are FXA_{strref}_M / _F (as LEX's DetailedParse names them).</summary>
    static string DefaultFaceFxName(ConversationExtended conv, DialogueNodeExtended n) => n.LineStrRef > 0 ? $"FXA_{n.LineStrRef}_M" : null;

    /// <summary>An object property from the export or, when unset there, from its archetype chain (imports resolved).</summary>
    public static ExportEntry Archetyped(ExportEntry export, string prop, PackageCache cache)
    {
        for (int guard = 0; export != null && guard < 8; guard++)
        {
            if (export.GetProperty<ObjectProperty>(prop) is { Value: not 0 } op)
                return Resolve(op.ResolveToEntry(export.FileRef), cache);
            export = Resolve(export.Archetype, cache);
        }
        return null;
    }

    public static ExportEntry Resolve(IEntry entry, PackageCache cache) => entry switch
    {
        ExportEntry e => e,
        ImportEntry i => LegendaryExplorerCore.Packages.CloningImportingAndRelinking.EntryImporter.ResolveImport(i, cache),
        _ => null
    };

    /// <summary>Speech segments and emphasis peaks from each line's FaceFX curves.</summary>
    static void ReadFaceFx(ConversationExtended conv, DialogueDoc doc)
    {
        var sets = new Dictionary<int, FaceFXAnimSet>();
        FaceFXAnimSet SetFor(int speaker)
        {
            if (sets.TryGetValue(speaker, out var s)) return s;
            try { s = conv.GetFaceFX(speaker, isMale: true) is ExportEntry e ? ObjectBinary.From<FaceFXAnimSet>(e) : null; }
            catch { s = null; }
            return sets[speaker] = s;
        }
        int SpeakerIndex(NodeInfo n) => n.IsReply ? -2 : doc.Speakers.FirstOrDefault(s => s.Tag == n.Speaker)?.Index ?? -1;
        foreach (var n in doc.Nodes.Where(n => !string.IsNullOrEmpty(n.FaceFx)))
        {
            var set = SetFor(SpeakerIndex(n)) ?? SetFor(-1);
            var line = set?.Lines.FirstOrDefault(l => l.NameAsString.Equals(n.FaceFx, StringComparison.OrdinalIgnoreCase));
            if (line == null) continue;
            var a = FaceFxActivity.Analyze(set, line);
            n.Phrases = a.Phrases.Select(p => new Phrase { Start = p.Start + n.VoStart, End = p.End + n.VoStart }).ToList();
            n.Stresses = a.Stresses.Select(t => t + n.VoStart).ToList();
            n.SpeechEnd = n.Phrases.Count > 0 ? n.Phrases[^1].End : null;
        }
    }
}

/// <summary>Mouth activity from FaceFX curves: where speech runs, where it pauses, where it peaks.</summary>
static class FaceFxActivity
{
    // Curves that are not mouth shapes.
    static readonly string[] NonMouth = ["blink", "brow", "eye", "head", "squint", "emotion", "neck", "lid", "gaze", "look", "smile", "frown", "anger", "fear", "sad", "happy", "disgust", "surprise"];

    public static (List<(float Start, float End)> Phrases, List<float> Stresses) Analyze(FaceFXAnimSet set, FaceFXLine line)
    {
        const float dt = 0.05f;
        var curves = new List<List<FaceFXControlPoint>>();
        int offset = 0;
        for (int c = 0; c < line.AnimationNames.Count; c++)
        {
            int n = line.NumKeys[c];
            string name = set.Names[line.AnimationNames[c]].ToLowerInvariant();
            if (!name.StartsWith("e_", StringComparison.Ordinal) && !NonMouth.Any(name.Contains))
                curves.Add(line.Points.GetRange(offset, n));
            offset += n;
        }
        float end = curves.Where(c => c.Count > 0).Select(c => c[^1].time).DefaultIfEmpty(0).Max();
        int samples = (int)(end / dt) + 1;
        var act = new float[samples];
        foreach (var c in curves)
            for (int i = 0; i < samples; i++) act[i] += Eval(c, i * dt);
        float peak = act.DefaultIfEmpty(0).Max();
        var phrases = new List<(float, float)>();
        var stresses = new List<float>();
        if (peak <= 0) return (phrases, stresses);
        float on = peak * 0.12f;
        // Speech runs where activity is above threshold; gaps shorter than 0.22 s are within a phrase.
        float? start = null; float lastOn = 0;
        for (int i = 0; i < samples; i++)
        {
            float t = i * dt;
            if (act[i] >= on)
            {
                if (start == null) start = t;
                else if (t - lastOn > 0.22f) { phrases.Add((start.Value, lastOn)); start = t; }
                lastOn = t;
            }
        }
        if (start != null) phrases.Add((start.Value, lastOn));
        phrases.RemoveAll(p => p.Item2 - p.Item1 < 0.12f);
        // Stresses: local maxima above 70% of the line's peak, at least 0.35 s apart.
        for (int i = 2; i < samples - 2; i++)
        {
            if (act[i] < peak * 0.7f || act[i] < act[i - 1] || act[i] < act[i + 1] || act[i] < act[i - 2] || act[i] < act[i + 2]) continue;
            float t = i * dt;
            if (stresses.Count > 0 && t - stresses[^1] < 0.35f) { if (act[i] > act[(int)(stresses[^1] / dt)]) stresses[^1] = t; continue; }
            stresses.Add(t);
        }
        return (phrases, stresses);
    }

    static float Eval(List<FaceFXControlPoint> pts, float t)
    {
        if (pts.Count == 0) return 0;
        if (t <= pts[0].time) return pts[0].weight;
        for (int i = 1; i < pts.Count; i++)
        {
            if (t > pts[i].time) continue;
            var a = pts[i - 1]; var b = pts[i];
            float span = b.time - a.time;
            if (span <= 1e-5f) return b.weight;
            float u = (t - a.time) / span;
            float h00 = 2 * u * u * u - 3 * u * u + 1, h10 = u * u * u - 2 * u * u + u, h01 = -2 * u * u * u + 3 * u * u, h11 = u * u * u - u * u;
            return h00 * a.weight + h10 * span * a.leaveTangent + h01 * b.weight + h11 * span * b.inTangent;
        }
        return pts[^1].weight;
    }
}
