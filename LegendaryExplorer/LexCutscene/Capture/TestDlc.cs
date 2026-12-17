using System.Numerics;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LexCutscene.Util;

namespace LexCutscene.Capture;

/// <summary>A scripted key press or console command fired at a specific time (seconds) during capture.</summary>
sealed class TimedInput
{
    public double At;
    public string Key;      // space, enter, up, down, left, right, 1-6, esc
    public string Command;  // optional LE3 console command sent via CONSOLECOMMAND
}

/// <summary>What to load and play for one in-game capture.</summary>
sealed class CaptureScene
{
    /// <summary>Level packages to stream in, always loaded (art, dressing, henchman, the scene's own main package).</summary>
    public List<string> Levels = new();
    /// <summary>The scene's main package and its LOC package (paths). Copies of both go into the test DLC.</summary>
    public string Main, Loc;
    public string Conversation;
    /// <summary>Entry id -> reply id to take at that wheel. Wheels not listed take the first reply that leaves the hub.</summary>
    public Dictionary<string, string> Choices = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Where the player spawns before the conversation places everyone.</summary>
    public Vector3 Start;
    /// <summary>Optional fast-capture start node (e.g. "E44" or "R69"): jumps straight to this node.</summary>
    public string StartNode;
    [System.Text.Json.Serialization.JsonIgnore]
    public int? PreviewLead; // temporary direct link from a spoken entry to the chosen reply
    /// <summary>Optional fast-capture node count limit (0 = play entire path to end).</summary>
    public int MaxNodes;
    /// <summary>Use the original client resolution for inspecting fine movement or focus.</summary>
    public bool NativeFrames;
    /// <summary>Optional player gender override ("female" | "male") for the preview pawn and dialogue.</summary>
    public string Gender;
    /// <summary>Optional scripted keypresses/commands fired during recording (e.g. selecting wheel choices or testing line skips).</summary>
    public List<TimedInput> Inputs = new();
}

/// <summary>
/// A throwaway DLC (DLC_MOD_LexCutTest, mounted above every installed mod) that holds a tiny persistent map streaming
/// the scene's levels, plus copies of the scene packages with a remote event wired to the conversation start and the
/// wheels reduced to one auto-played reply. Remove it after every capture: while installed, its copies shadow the real
/// files.
/// </summary>
static class TestDlc
{
    public const string Name = "DLC_MOD_LexCutTest", Map = "LexCutTest", PlayEvent = "lexcut_play";
    const int MountPriority = 9900, TlkId = 99000990;

    public static string Root => Path.Combine(Env.BioGame, "DLC", Name);
    public static string Cooked => Path.Combine(Root, "CookedPCConsole");

    public sealed class Result
    {
        public string Dir;
        public List<string> Files = new();
        public List<string> Path = new();   // node ids in play order (one visit each)
        public HashSet<string> ZeroLength = new(StringComparer.OrdinalIgnoreCase); // trampoline entries stripped to 0s
        public List<string> Notes = new();
    }

    public const string HoldingMap = "LexCutHolding";

    public static Result Refresh(CaptureScene scene)
    {
        var res = new Result { Dir = Root };
        res.Files.Add(CopyMain(scene, res));
        res.Files.Add(CopyLoc(scene, res));
        return res;
    }

    public static Result Build(CaptureScene scene, bool session = false)
    {
        Env.InitLib();
        if (Directory.Exists(Root)) throw new UsageException($"Existing preview DLC at {Root}");
        Directory.CreateDirectory(Cooked);
        var res = new Result { Dir = Root };
        WriteMount();
        WriteCoalesced();
        WriteTlk();
        res.Files.Add(WriteMap(scene));
        if (session) res.Files.Add(WriteMap(scene,HoldingMap));
        res.Files.Add(CopyMain(scene, res));
        res.Files.Add(CopyLoc(scene, res));
        return res;
    }

    public static bool Remove()
    {
        if (!Directory.Exists(Root)) return false;
        Directory.Delete(Root, recursive: true);
        return true;
    }

    static void WriteMount()
    {
        // Any LE3 mod's Mount.dlc has the right layout; ours only changes priority and TLK id.
        string donor = Directory.GetDirectories(Path.Combine(Env.BioGame, "DLC"), "DLC_MOD_*")
                           .Select(d => Path.Combine(d, "CookedPCConsole", "Mount.dlc")).FirstOrDefault(File.Exists)
                       ?? throw new InvalidOperationException("no installed LE3 mod to copy a Mount.dlc layout from");
        var mf = new MountFile(donor) { MountPriority = MountPriority, TLKID = TlkId };
        using var fs = File.Create(Path.Combine(Cooked, "Mount.dlc"));
        mf.WriteMountFileToStream(fs);
    }

    /// <summary>
    /// The DLC's coalesced config. LE3 stalls at start-up on a mounted DLC without one. Ours only registers the DLC's
    /// cook paths, like the smallest installed mods do.
    /// </summary>
    static void WriteCoalesced()
    {
        string Asset(string id, string sections) =>
            $"""
             <?xml version="1.0" encoding="utf-8"?>
             <CoalesceAsset id="{id}" name="{id.ToLowerInvariant()}.ini" source="..\..\biogame\config\{id.ToLowerInvariant()}.ini">
               {sections}
             </CoalesceAsset>
             """;
        string engine = $"""
            <Sections>
                <Section name="configuration">
                  <Property name="basedon" type="2">..\..\BIOGame\DLC\{Name}\Config\DefaultEngine.ini</Property>
                </Section>
                <Section name="core.system">
                  <Property name="cookpaths">
                    <Value type="1">null</Value>
                    <Value type="2">..\..\BIOGame\DLC\{Name}\Content</Value>
                    <Value type="2">..\..\BIOGame\DLC\{Name}\Script</Value>
                  </Property>
                </Section>
              </Sections>
            """;
        var files = new Dictionary<string, string>();
        foreach (var id in new[] { "BioAI", "BioCredits", "BioDifficulty", "BioEngine", "BioGame", "BioInput", "BioUI", "BioWeapon" })
            files[id + ".xml"] = Asset(id, id == "BioEngine" ? engine : "<Sections />");
        using var ms = LegendaryExplorerCore.Coalesced.CoalescedConverter.CompileFromMemory(files);
        File.WriteAllBytes(Path.Combine(Cooked, $"Default_{Name}.bin"), ms.ToArray());
    }

    /// <summary>One string (the DLC's name) under the mount's TLK id, in every language file the game looks for.</summary>
    static void WriteTlk()
    {
        foreach (var lang in new[] { "INT", "DEU", "ESN", "FRA", "ITA", "JPN", "POL", "RUS" })
            LegendaryExplorerCore.TLK.ME2ME3.HuffmanCompression.SaveToTlkFile(Path.Combine(Cooked, $"{Name}_{lang}.tlk"),
                [new LegendaryExplorerCore.TLK.TLKStringRef(TlkId, "LexCut Test")]);
    }

    static string WriteMap(CaptureScene scene, string mapName = Map)
    {
        using var map = MEPackageHandler.OpenMEPackageFromStream(MEPackageHandler.CreateEmptyLevelStream(mapName, MEGame.LE3), mapName + ".pcc");
        var world = map.Exports.First(e => e.ClassName == "World");
        var level = map.Exports.First(e => e.ClassName == "Level");
        var info = map.Exports.First(e => e.ClassName == "BioWorldInfo");
        // LE3 streams through BioWorldInfo's streaming states, not always-loaded levels: LevelStreamingKismet entries
        // plus a BioTriggerStream whose default state (StateName None) makes them visible, as BioP_Nor's
        // "streamvol_alwaysLoaded" does.
        var rop = new RelinkerOptionsPackage();
        var lsClass = EntryImporter.EnsureClassIsInFile(map, "LevelStreamingKismet", rop);
        var streaming = new ArrayProperty<ObjectProperty>("StreamingLevels");
        var levels = scene.Levels.Append(scene.Main).Select(Path.GetFileNameWithoutExtension).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // Normandy conversations cut to Cam1/cam2/Cam3... which live in BioD_Nor.pcc; include it automatically so
        // captures of Normandy levels never silently stay on the gameplay camera.
        if (levels.Any(l => l.Contains("_Nor_", StringComparison.OrdinalIgnoreCase))
            && !levels.Contains("BioD_Nor", StringComparer.OrdinalIgnoreCase))
        {
            levels.Insert(0, "BioD_Nor");
        }
        // Casual squadmate packages (BioH_*_NC) require their base BioH_* package (holding the actual BioPawn)
        // plus BioP_Global_NC when streamed standalone in LexCutTest.
        foreach (var nc in levels.Where(l => l.StartsWith("BioH_", StringComparison.OrdinalIgnoreCase) && l.EndsWith("_NC", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            string baseHench = nc[..^3];
            if (!levels.Any(l => l.Equals(baseHench, StringComparison.OrdinalIgnoreCase)) && Env.TryResolvePackage(baseHench) != null)
                levels.Insert(levels.IndexOf(nc), baseHench);
        }
        if (mapName == HoldingMap) levels.Clear();
        foreach (var lv in levels)
        {
            var ls = new ExportEntry(map, world, map.GetNextIndexedName("LevelStreamingKismet"),
                                     properties: new PropertyCollection { new NameProperty(lv, "PackageName") })
            { Class = lsClass };
            map.AddExport(ls);
            streaming.Add(new ObjectProperty(ls));
        }
        info.WriteProperty(streaming);
        // Squad members wear their casual outfits on the Normandy.
        info.WriteProperty(new BoolProperty(true, "bUseCasualAppearance"));

        using var norP = Env.Open(Env.ResolvePackage("BioP_Nor"));
        var trigSrc = norP.Exports.First(e => e.ClassName == "BioTriggerStream" && e.GetProperty<NameProperty>("Tag")?.Value.Instanced == "streamvol_alwaysLoaded");
        EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, trigSrc, map, level, true, new RelinkerOptionsPackage(), out var trig);
        var trigExp = (ExportEntry)trig;
        var states = trigExp.GetProperty<ArrayProperty<StructProperty>>("StreamingStates");
        var state = states[0];
        state.Properties.AddOrReplaceProp(new NameProperty("None", "StateName"));
        state.Properties.AddOrReplaceProp(new NameProperty("None", "InChunkName"));
        state.Properties.AddOrReplaceProp(new ArrayProperty<NameProperty>(levels.Select(l => new NameProperty(l)).ToList(), "VisibleChunkNames"));
        state.Properties.AddOrReplaceProp(new ArrayProperty<NameProperty>("LoadChunkNames"));
        trigExp.WriteProperty(new ArrayProperty<StructProperty>([state], "StreamingStates"));
        trigExp.WriteProperty(CommonStructs.Vector3Prop(scene.Start, "location"));
        map.AddToLevelActorsIfNotThere(trigExp);

        // A start location, ported from the Normandy's own map, moved to the scene.
        var src = norP.Exports.First(e => e.ClassName == "BioStartLocation");
        EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, src, map, level, true, new RelinkerOptionsPackage(), out var start);
        var startExp = (ExportEntry)start;
        startExp.RemoveProperty("Location"); startExp.WriteProperty(CommonStructs.Vector3Prop(scene.Start, "location"));
        map.AddToLevelActorsIfNotThere(startExp);

        string path = Path.Combine(Cooked, mapName + ".pcc");
        map.Save(path);
        return path;
    }

    /// <summary>The scene's main package with a remote event that starts its conversation.</summary>
    static string CopyMain(CaptureScene scene, Result res)
    {
        using var pcc = Env.Open(scene.Main);
        var starts = pcc.Exports.Where(e => e.ClassName.EndsWith("StartConversation")
                                            && e.GetProperty<ObjectProperty>("Conv")?.ResolveToEntry(pcc)?.ObjectName.Instanced is { } c
                                            && c.Equals(scene.Conversation, StringComparison.OrdinalIgnoreCase)).ToList();
        if (starts.Count == 0) throw new InvalidOperationException($"{Path.GetFileName(scene.Main)} has no StartConversation for {scene.Conversation}");
        foreach (var sc in starts)
        {
            var seq = KismetHelper.GetParentSequence(sc);
            var ev = SequenceObjectCreator.CreateSequenceObject(seq, "SeqEvent_RemoteEvent");
            ev.WriteProperty(new NameProperty(PlayEvent, "EventName"));
            ev.WriteProperty(new IntProperty(0, "MaxTriggerCount"));
            // Start from the actions that ready the actors (SetActive on the henchman, unhide, teleport, stunt-actor
            // setup) when they lead straight into the conversation, as the level's own Kismet does: firing
            // StartConversation alone leaves an inactive owner and the conversation plays with no stage or cameras.
            var (target, input) = PreparingStart(seq, sc);
            KismetHelper.CreateOutputLink(ev, "Out", target, input);
            res.Notes.Add($"remote event {PlayEvent} -> {target.InstancedFullPath}" + (target != sc ? $" (readies the actors, then {sc.ObjectName.Instanced})" : ""));
        }
        string path = Path.Combine(Cooked, Path.GetFileName(scene.Main));
        pcc.Save(path);
        return path;
    }

    static readonly string[] Preparing = ["SetActive", "ToggleHidden", "Teleport", "SetActorLocation", "Stunt", "Appearance", "SetLocation", "Spawn", "ActorFactory", "Delay", "WwisePostEvent", "SetFacing"];

    /// <summary>The earliest op in an unbroken chain of actor-readying actions that ends in the conversation start.</summary>
    static (ExportEntry Op, int Input) PreparingStart(ExportEntry seq, ExportEntry start)
    {
        var ops = (seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects") ?? new("x"))
            .Select(o => o.ResolveToEntry(seq.FileRef) as ExportEntry).Where(o => o != null).ToList();
        ExportEntry cur = start; int input = 0;
        for (int step = 0; step < 6; step++)
        {
            var pred = ops.SelectMany(o => KismetHelper.GetOutputLinksOfNode(o).SelectMany(l => l).Where(l => l.LinkedOp == cur).Select(l => (Op: o, l.InputLinkIdx)))
                          .FirstOrDefault(p => Preparing.Any(k => p.Op.ClassName.Contains(k, StringComparison.OrdinalIgnoreCase)));
            if (pred.Op == null) break;
            cur = pred.Op; input = 0;
        }
        return (cur, input);
    }

    /// <summary>The LOC package with every wheel cut to one reply that plays without the wheel.</summary>
    static string CopyLoc(CaptureScene scene, Result res)
    {
        using var pcc = Env.Open(scene.Loc);
        var conv = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced.Equals(scene.Conversation, StringComparison.OrdinalIgnoreCase))
                   ?? throw new InvalidOperationException($"{Path.GetFileName(scene.Loc)} has no conversation {scene.Conversation}");
        var props = conv.GetProperties();
        var entries = props.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
        var replies = props.GetProp<ArrayProperty<StructProperty>>("m_ReplyList");
        List<int> Next(StructProperty reply) => reply.GetProp<ArrayProperty<IntProperty>>("EntryList")?.Select(i => i.Value).ToList() ?? [];
        List<StructProperty> Links(int e) => entries[e].GetProp<ArrayProperty<StructProperty>>("ReplyListNew")?.ToList() ?? [];

        // Does a reply lead back to entry e (so taking it at every visit would loop forever)?
        bool LoopsTo(int reply, int e)
        {
            var seen = new HashSet<int>(); var stack = new Stack<int>(Next(replies[reply]));
            while (stack.Count > 0)
            {
                int x = stack.Pop();
                if (x == e) return true;
                if (!seen.Add(x)) continue;
                foreach (var l in Links(x)) foreach (var y in Next(replies[l.GetProp<IntProperty>("nIndex").Value])) stack.Push(y);
            }
            return false;
        }

        // Optional fast-capture jump: start directly at StartNode (E# or R#).
        int? forcedStartEntry = null;
        if (!string.IsNullOrWhiteSpace(scene.StartNode))
        {
            string sn = scene.StartNode.Trim().ToUpperInvariant();
            if (sn.Length >= 2 && sn[0] == 'E' && int.TryParse(sn[1..], out int se) && se >= 0 && se < entries.Count)
            {
                forcedStartEntry = se;
                entries[se].Properties.AddOrReplaceProp(new IntProperty(-1, "nConditionalFunc"));
                entries[se].Properties.AddOrReplaceProp(new IntProperty(0, "nConditionalParam"));
                entries[se].Properties.AddOrReplaceProp(new BoolProperty(false, "bFireConditional"));
                props.AddOrReplaceProp(new ArrayProperty<IntProperty>([new IntProperty(se)], "m_StartingList"));
                res.Notes.Add($"fast-capture: jumped directly to {sn}");
            }
            else if (sn.Length >= 2 && sn[0] == 'R' && int.TryParse(sn[1..], out int sr) && sr >= 0 && sr < replies.Count)
            {
                // Find an entry that already links to sr (or fall back to the first starting entry and retarget a cloned link).
                // Keep its real nExportID intact: ME3 requires the starting entry to have a valid matinee export ID to enter conversation mode.
                int pe = scene.PreviewLead ?? -1; StructProperty pickLink = null;
                if (pe >= 0)
                {
                    pickLink = Links(pe).FirstOrDefault()?.DeepClone() ?? throw new UsageException("No reply link on spoken lead-in");
                    pickLink.Properties.AddOrReplaceProp(new IntProperty(sr, "nIndex"));
                }
                for (int e = 0; e < entries.Count && pe < 0; e++)
                    foreach (var l in Links(e))
                        if (l.GetProp<IntProperty>("nIndex")?.Value == sr) { pe = e; pickLink = l; break; }
                if (pe < 0)
                {
                    pe = props.GetProp<ArrayProperty<IntProperty>>("m_StartingList")?.FirstOrDefault()?.Value ?? 0;
                    pickLink = entries.SelectMany((_, ei) => Links(ei)).FirstOrDefault()?.DeepClone()
                               ?? throw new UsageException($"fast-capture: cannot link entry to {sn}");
                    pickLink.Properties.AddOrReplaceProp(new IntProperty(sr, "nIndex"));
                }
                pickLink.Properties.AddOrReplaceProp(new StringRefProperty(0, "srParaphrase"));
                pickLink.Properties.AddOrReplaceProp(new StrProperty("", "sParaphrase"));
                pickLink.Properties.AddOrReplaceProp(new EnumProperty("REPLY_CATEGORY_DEFAULT", "EReplyCategory", MEGame.LE3, "Category"));
                entries[pe].Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>([pickLink], "ReplyListNew"));
                entries[pe].Properties.AddOrReplaceProp(new IntProperty(-1, "nConditionalFunc"));
                entries[pe].Properties.AddOrReplaceProp(new IntProperty(0, "nConditionalParam"));
                entries[pe].Properties.AddOrReplaceProp(new BoolProperty(false, "bFireConditional"));
                replies[sr].Properties.AddOrReplaceProp(new IntProperty(-1, "nConditionalFunc"));
                replies[sr].Properties.AddOrReplaceProp(new IntProperty(0, "nConditionalParam"));
                replies[sr].Properties.AddOrReplaceProp(new BoolProperty(false, "bFireConditional"));
                forcedStartEntry = pe;
                // Lead-in entry pe plays first so the conversation stage & actor marks initialize cleanly, then R# plays.
                // Count R# (not pe) as node 1 toward MaxNodes.
                props.AddOrReplaceProp(new ArrayProperty<IntProperty>([new IntProperty(pe)], "m_StartingList"));
                res.Notes.Add($"fast-capture: lead-in E{pe} -> {sn}");
            }
            else throw new UsageException($"fast-capture: invalid StartNode '{scene.StartNode}' (expected E# or R#)");
        }

        for (int e = 0; e < entries.Count; e++)
        {
            var links = Links(e);
            if (links.Count <= 1) continue;
            int Idx(StructProperty l) => l.GetProp<IntProperty>("nIndex").Value;
            if (scene.Choices.TryGetValue("E" + e, out var want) && want.Equals("WHEEL", StringComparison.OrdinalIgnoreCase))
            {
                res.Notes.Add($"E{e}: kept dialogue wheel open ({links.Count} choices)");
                continue;
            }
            StructProperty pick = want != null
                ? links.FirstOrDefault(l => "R" + Idx(l) == want) ?? throw new UsageException($"choice E{e}={want}: not a reply of E{e}")
                : links.FirstOrDefault(l => !LoopsTo(Idx(l), e)) ?? links[0];
            pick.Properties.AddOrReplaceProp(new StringRefProperty(0, "srParaphrase"));
            pick.Properties.AddOrReplaceProp(new StrProperty("", "sParaphrase"));
            pick.Properties.AddOrReplaceProp(new EnumProperty("REPLY_CATEGORY_DEFAULT", "EReplyCategory", MEGame.LE3, "Category"));
            entries[e].Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>([pick], "ReplyListNew"));
            if (want != null)
            {
                replies[Idx(pick)].Properties.AddOrReplaceProp(new IntProperty(-1, "nConditionalFunc"));
                replies[Idx(pick)].Properties.AddOrReplaceProp(new BoolProperty(false, "bFireConditional"));
            }
            res.Notes.Add($"E{e}: plays R{Idx(pick)}");
        }

        // A scripted route may also choose an entry behind a conditional reply.
        foreach (var (key,target) in scene.Choices.Where(p=>p.Key.StartsWith("R",StringComparison.OrdinalIgnoreCase)))
        {
            if (!int.TryParse(key.AsSpan(1),out int index) || index<0 || index>=replies.Count ||
                !target.StartsWith('E') || !int.TryParse(target.AsSpan(1),out int e) || !Next(replies[index]).Contains(e))
                throw new UsageException($"Invalid branch {key} to {target}");
            replies[index].Properties.AddOrReplaceProp(new ArrayProperty<IntProperty>([new IntProperty(e)],"EntryList"));
            entries[e].Properties.AddOrReplaceProp(new IntProperty(-1,"nConditionalFunc"));
            entries[e].Properties.AddOrReplaceProp(new BoolProperty(false,"bFireConditional"));
        }
        // The path the linearised conversation takes (first start node, first entry of each reply).
        // When MaxNodes > 0, cut the chain cleanly right after MaxNodes played nodes so LE3 finishes quickly.
        var startList = props.GetProp<ArrayProperty<IntProperty>>("m_StartingList");
        int? cur = forcedStartEntry ?? startList?.FirstOrDefault()?.Value;
        var visited = new HashSet<int>();
        int kept = 0;
        bool skipFirstEntryCount = !string.IsNullOrWhiteSpace(scene.StartNode) && scene.StartNode.Trim().StartsWith("R", StringComparison.OrdinalIgnoreCase);
        while (cur is int ce && visited.Add(ce))
        {
            string eid = "E" + ce;
            res.Path.Add(eid);
            if (!(skipFirstEntryCount && res.Path.Count == 1)) kept++;
            if (scene.MaxNodes > 0 && kept >= scene.MaxNodes)
            {
                entries[ce].Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>("ReplyListNew"));
                res.Notes.Add($"fast-capture: truncated after {eid} ({kept} nodes)");
                break;
            }
            var curLinks = Links(ce);
            if (curLinks.Count > 1) break; // wheel intentionally kept open
            var l = curLinks.FirstOrDefault();
            if (l == null) break;
            int r = l.GetProp<IntProperty>("nIndex").Value;
            string rid = "R" + r;
            res.Path.Add(rid);
            kept++;
            if (scene.MaxNodes > 0 && kept >= scene.MaxNodes)
            {
                replies[r].Properties.AddOrReplaceProp(new ArrayProperty<IntProperty>("EntryList"));
                res.Notes.Add($"fast-capture: truncated after {rid} ({kept} nodes)");
                break;
            }
            cur = Next(replies[r]).Cast<int?>().FirstOrDefault();
        }
        conv.WriteProperties(props);
        string path = Path.Combine(Cooked, Path.GetFileName(scene.Loc));
        pcc.Save(path);
        return path;
    }
}
