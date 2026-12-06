using System.Numerics;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LexCutscene.Dialogue;
using LexCutscene.Util;
using static LexCutscene.Matinee;

namespace LexCutscene.Gen;

sealed class CompileResult
{
    public string Loc, Main;
    public List<string> Backups = new(), Log = new(), Warnings = new();
    public int Nodes, Shots, Gestures, ClipsImported, ClipsListed, MatineesCreated, Trashed;
}

/// <summary>
/// Writes a plan into the conversation's packages: per node, new camera groups, a director with cuts and DOF, actor
/// groups with move and gesture tracks, and SetFacing keys that pin actors to stage bones; the stage's bones are moved
/// onto the plan's marks on a uniquely named copy of its mesh. VO, FaceFX, events, fades, audio and unrelated groups
/// (lighting, props) are kept.
/// </summary>
sealed class Compiler
{
    readonly Plan plan; readonly CompileResult res = new();
    IMEPackage pcc;
    ConversationExtended conv;
    Dictionary<int, ExportEntry> starts;
    readonly Dictionary<string, float> boneYaw = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<IEntry> trash = new();
    ExportEntry tCamGroup, tMove, tFov, tDirGroup, tDirector, tNearClip, tDof, tGesture, tFacing, tLookAt, tFade, tBlack, tLightingGroup;
    bool tNearClipFromPcc;
    readonly List<ExportEntry> tLightingTracks = new();
    readonly Dictionary<int, float[]> rigLumCache = new();
    readonly Dictionary<string, float> lastActorYaw = new(StringComparer.OrdinalIgnoreCase);
    List<string> camNames;
    void Log(string s) { res.Log.Add(s); Console.Error.WriteLine(s); }
    void Warn(string s) { res.Warnings.Add(s); Console.Error.WriteLine("warning: " + s); }

    Compiler(Plan plan) { this.plan = plan; }

    /// <summary>
    /// outDir: write copies of both packages there (default). inPlace: back the originals up next to themselves and
    /// overwrite them.
    /// </summary>
    public static CompileResult Run(Plan plan, string outDir, bool inPlace) => new Compiler(plan).Compile(outDir, inPlace);

    CompileResult Compile(string outDir, bool inPlace)
    {
        Env.InitLib();
        string loc = Env.ResolvePackage(plan.Pcc), main = Env.ResolvePackage(plan.Main);
        if (inPlace)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            foreach (var p in new[] { loc, main })
            {
                string bak = $"{p}.lexcut-{stamp}.bak";
                File.Copy(p, bak);
                res.Backups.Add(bak);
            }
        }
        else
        {
            Directory.CreateDirectory(outDir);
            string l2 = Path.Combine(outDir, Path.GetFileName(loc)), m2 = Path.Combine(outDir, Path.GetFileName(main));
            if (!SamePath(l2, loc)) File.Copy(loc, l2, true);
            if (!SamePath(m2, main)) File.Copy(main, m2, true);
            loc = l2; main = m2;
        }
        res.Loc = loc; res.Main = main;

        WriteStage(main);
        WriteConversation(loc);
        return res;
    }

    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ stage

    /// <summary>Moves the stage bones the plan uses onto its marks, on a copy of the mesh no other stage shares.</summary>
    void WriteStage(string mainPath)
    {
        using var main = MEPackageHandler.OpenMEPackage(mainPath, forceLoadFromDisk: true);
        var stage = main.Exports.FirstOrDefault(e => e.ClassName == "BioStage" && e.GetProperty<NameProperty>("Tag")?.Value.Instanced == plan.StageTag && e.InstancedFullPath.Contains("PersistentLevel"))
                    ?? main.Exports.FirstOrDefault(e => e.ClassName == "BioStage" && e.GetProperty<NameProperty>("Tag")?.Value.Instanced == plan.StageTag)
                    ?? throw new InvalidOperationException($"BioStage {plan.StageTag} not found in {mainPath}");
        var comp = stage.GetProperty<ObjectProperty>("m_pMeshComp")?.ResolveToEntry(main) as ExportEntry
                   ?? main.Exports.FirstOrDefault(e => e.Parent == stage && e.ClassName == "SkeletalMeshComponent")
                   ?? throw new InvalidOperationException($"{stage.InstancedFullPath} has no mesh component of its own to point at a new mesh");
        using var cache = new PackageCache();
        var mesh = DialogueReader.Archetyped(comp, "SkeletalMesh", cache) ?? throw new InvalidOperationException("stage mesh not found");
        string unique = $"ST_LexCut_{plan.Conversation}_mesh";
        ExportEntry target;
        if (mesh.FileRef == main && mesh.ObjectName.Instanced == unique) target = mesh;
        else if (mesh.FileRef == main)
        {
            target = EntryCloner.CloneEntry(mesh);
            target.ObjectName = new NameReference(unique, 0);
        }
        else
        {
            EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, mesh, main, null, true, new RelinkerOptionsPackage { Cache = cache }, out IEntry imported);
            target = (ExportEntry)imported;
            target.ObjectName = new NameReference(unique, 0);
        }
        var sk = ObjectBinary.From<SkeletalMesh>(target);
        var info = DialogueReader.ReadStageActor(stage); // uses the current mesh: world transforms before our edit
        var origin = info.Origin;
        var stageRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, info.Yaw * MathX.Rad);
        var worldPos = new Vector3[sk.RefSkeleton.Length]; var worldRot = new Quaternion[sk.RefSkeleton.Length];
        for (int i = 0; i < sk.RefSkeleton.Length; i++)
        {
            var b = sk.RefSkeleton[i];
            var q = new Quaternion(b.Orientation.X, b.Orientation.Y, b.Orientation.Z, b.Orientation.W);
            if (i == 0 || b.ParentIndex == i) { worldRot[i] = stageRot; worldPos[i] = origin; }
            else { worldRot[i] = Quaternion.Normalize(worldRot[b.ParentIndex] * q); worldPos[i] = worldPos[b.ParentIndex] + Vector3.Transform(b.Position, worldRot[b.ParentIndex]); }
            boneYaw[b.Name.Instanced] = MathX.Wrap(2 * MathF.Atan2(worldRot[i].Z, worldRot[i].W) * MathX.Deg);
        }
        foreach (var (name, m) in plan.Marks)
        {
            if (m.Bone == null || m.Pinned) continue;
            int i = Array.FindIndex(sk.RefSkeleton, b => b.Name.Instanced.Equals(m.Bone, StringComparison.OrdinalIgnoreCase));
            if (i <= 0) { Warn($"mark {name}: stage bone {m.Bone} not found"); continue; }
            int p = sk.RefSkeleton[i].ParentIndex;
            var want = new Vector3(m.Pos[0], m.Pos[1], worldPos[i].Z); // bones keep their height; the pawn stands on the floor
            var local = Vector3.Transform(want - worldPos[p], Quaternion.Inverse(worldRot[p]));
            Log($"stage bone {m.Bone} -> mark {name} ({want.X:0},{want.Y:0}); was ({worldPos[i].X:0},{worldPos[i].Y:0})");
            sk.RefSkeleton[i].Position = local;
        }
        target.WriteBinary(sk);
        comp.WriteProperty(new ObjectProperty(target, "SkeletalMesh"));
        main.Save();
        Log($"stage {plan.StageTag}: bones moved on {target.InstancedFullPath}; {comp.InstancedFullPath}.SkeletalMesh set to it");
    }

    // ------------------------------------------------------------------ conversation

    void WriteConversation(string locPath)
    {
        pcc = MEPackageHandler.OpenMEPackage(locPath, forceLoadFromDisk: true);
        try
        {
            var convExport = pcc.Exports.First(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced.Equals(plan.Conversation, StringComparison.OrdinalIgnoreCase));
            conv = new ConversationExtended(convExport);
            conv.LoadConversation(null, detailedParse: false);
            starts = DialogueReader.ConvStarts(conv);
            FindTemplates();
            var created = CreateMissingMatinees();
            var firstNodes = new HashSet<string>(FirstGenerated());
            bool convDirty = false;
            var entryList = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
            foreach (var np in plan.Nodes.Where(n => !n.Keep))
            {
                var interp = created.GetValueOrDefault(np.Id) ?? Interp(np.Id);
                if (interp == null) { Warn($"{np.Id}: no matinee to write into"); continue; }
                WriteNode(np, interp, firstNodes.Contains(np.Id));
                // On silent dialogue-wheel hubs, ME3 activates its procedural BioCameraBehaviorConversation while
                // waiting for the player; bumping nCameraIntimacy from 1 (tight ECU) to 2 (personal) prevents the
                // procedural wheel camera from clipping into a nearby partner when actors stand close together.
                if (np.IsWheelHub && string.IsNullOrWhiteSpace(np.Text) && np.Id[0] == 'E' && entryList != null)
                {
                    int idx = int.Parse(np.Id[1..]);
                    if (idx >= 0 && idx < entryList.Count)
                    {
                        int cur = entryList[idx].Properties.GetProp<IntProperty>("nCameraIntimacy")?.Value ?? 0;
                        if (cur == 1)
                        {
                            entryList[idx].Properties.AddOrReplaceProp(new IntProperty(2, "nCameraIntimacy"));
                            convDirty = true;
                        }
                    }
                }
                res.Nodes++;
            }
            if (convDirty) conv.Export.WriteProperties(conv.BioConvo);
            EnsureClips();
            RemovePlayerHides();
            CleanPreload();
            res.Trashed = trash.Count;
            EntryPruner.TrashEntries(pcc, trash);
            pcc.Save();
            Log($"wrote {res.Nodes} nodes, {res.Shots} shots, {res.Gestures} gesture keys; {res.MatineesCreated} matinees created; {res.Trashed} old exports trashed");
        }
        finally { pcc.Dispose(); }
    }

    DialogueNodeExtended Node(string id) => id[0] == 'E' ? conv.EntryList[int.Parse(id[1..])] : conv.ReplyList[int.Parse(id[1..])];
    ExportEntry Interp(string id) => Node(id) is { } n ? n.InterpData ?? conv.ParseSingleNodeInterpData(n, starts) : null;

    /// <summary>Generated nodes entered from outside the plan (start nodes or after kept nodes): they reset leftover look-ats.</summary>
    IEnumerable<string> FirstGenerated()
    {
        var byId = plan.Nodes.ToDictionary(n => n.Id);
        foreach (var np in plan.Nodes.Where(n => !n.Keep))
        {
            var preds = conv.EntryList.Concat(conv.ReplyList).Where(n => Next(n).Contains(np.Id)).Select(Id).ToList();
            if (preds.Count == 0 || preds.Any(p => !byId.TryGetValue(p, out var pp) || (pp.Keep && pp.Notes.Count == 0))) yield return np.Id;
        }
    }

    static string Id(DialogueNodeExtended n) => (n.IsReply ? "R" : "E") + n.NodeCount;
    IEnumerable<string> Next(DialogueNodeExtended n) => n.IsReply
        ? (n.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList") ?? new("x")).Select(e => "E" + e.Value)
        : (n.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew") ?? new("x")).Select(l => "R" + l.GetProp<IntProperty>("nIndex").Value);

    void FindTemplates()
    {
        var interps = pcc.Exports.Where(e => e.ClassName == "InterpData").ToList();
        var allGroups = interps.SelectMany(Groups).ToList();
        var allTracks = allGroups.SelectMany(g => Tracks(g).Select(t => (g, t))).ToList();
        (tCamGroup, tMove) = allTracks.FirstOrDefault(x => x.g.ClassName == "InterpGroup" && x.t.ClassName == "InterpTrackMove"
                                                          && x.t.GetProperty<StructProperty>("PosTrack")?.GetProp<ArrayProperty<StructProperty>>("Points")?.Count > 0);
        tFov = allTracks.FirstOrDefault(x => x.t.ClassName == "InterpTrackFloatProp" && x.t.GetProperty<StructProperty>("FloatTrack")?.GetProp<ArrayProperty<StructProperty>>("Points")?.Count > 0).t;
        (tDirGroup, tDirector) = allTracks.FirstOrDefault(x => x.t.ClassName == "InterpTrackDirector" && x.t.GetProperty<ArrayProperty<StructProperty>>("CutTrack")?.Count > 0);
        tDof = Has("BioEvtSysTrackDOF", "m_aDOFData");
        tNearClip = Has("SFXInterpTrackSetPlayerNearClipPlane", "m_aNearClipKeyData");
        tNearClipFromPcc = tNearClip != null;
        tGesture = Has("BioEvtSysTrackGesture", "m_aGestures");
        tFacing = Has("BioEvtSysTrackSetFacing", "m_aFacingKeys");
        tLookAt = Has("BioEvtSysTrackLookAt", "m_aLookAtKeys");
        tFade = allTracks.FirstOrDefault(x => x.t.ClassName == "InterpTrackFade").t;
        tBlack = allTracks.FirstOrDefault(x => x.t.ClassName == "SFXInterpTrackBlackScreen" && x.t.GetProperty<ArrayProperty<StructProperty>>("m_aBlackScreenKeyData")?.Count > 0).t;
        // Find a cinematic lighting group from this conversation (if any) so we can keep faces consistently lit across nodes.
        var convInterps = plan.Nodes.Select(n => Interp(n.Id)).Where(i => i != null).Distinct().ToList();
        var lightGroup = convInterps.SelectMany(Groups).FirstOrDefault(g => Tracks(g).Any(t => t.ClassName == "BioEvtSysTrackLighting" && (t.GetProperty<ArrayProperty<StructProperty>>("m_aLightingKeys")?.Count ?? 0) > 0))
                         ?? allGroups.FirstOrDefault(g => Tracks(g).Any(t => t.ClassName == "BioEvtSysTrackLighting" && (t.GetProperty<ArrayProperty<StructProperty>>("m_aLightingKeys")?.Count ?? 0) > 0));
        if (lightGroup != null)
        {
            tLightingGroup = lightGroup;
            foreach (var lt in Tracks(lightGroup).Where(t => t.ClassName == "BioEvtSysTrackLighting" && (t.GetProperty<ArrayProperty<StructProperty>>("m_aLightingKeys")?.Count ?? 0) > 0))
                tLightingTracks.Add(lt);
        }
        if (plan.Nodes.Any(n => n.Fade != null && !n.Keep) && (tFade == null || tBlack == null))
            throw new InvalidOperationException("a fade to black needs an InterpTrackFade and a keyed SFXInterpTrackBlackScreen in the package to copy");
        ExportEntry Has(string cls, string array) => allTracks.FirstOrDefault(x => x.t.ClassName == cls && x.t.GetProperty<ArrayProperty<StructProperty>>(array)?.Count > 0 && x.t.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.Count > 0).t;
        var missing = new List<string>();
        if (tMove == null) missing.Add("InterpTrackMove"); if (tFov == null) missing.Add("FOV InterpTrackFloatProp");
        if (tDirector == null) missing.Add("InterpTrackDirector"); if (tGesture == null) missing.Add("BioEvtSysTrackGesture");
        if (tFacing == null) missing.Add("BioEvtSysTrackSetFacing");
        if (missing.Count > 0) throw new InvalidOperationException($"{Path.GetFileName(pcc.FilePath)} has no {string.Join(", ", missing)} to use as a template");
        if (tDof == null) Warn("no BioEvtSysTrackDOF in the package: depth of field is not written");
        // Cameras: a camera group finds a stage camera by m_nmSFXFindActor (Cam1, cam2, Cam3 ...) and the director cuts
        // to it by group name. Use the stage cameras this package's matinees already cut to, one group per camera.
        var cutTargets = new HashSet<(ExportEntry Interp, string Group)>();
        foreach (var interp in interps)
            foreach (var d in Groups(interp).Where(g => g.ClassName == "InterpGroupDirector").SelectMany(Tracks).Where(t => t.ClassName == "InterpTrackDirector"))
                foreach (var k in d.GetProperty<ArrayProperty<StructProperty>>("CutTrack") ?? new("x"))
                    if (k.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced is { } n) cutTargets.Add((interp, n.ToLowerInvariant()));
        camNames = interps.SelectMany(i => Groups(i).Where(g => cutTargets.Contains((i, GroupName(g).ToLowerInvariant()))))
            .Select(g => g.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced)
            .Where(n => n is { Length: > 0 } && n != "None" && n != "Player" && n != "Owner")
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(6).ToList();
        if (camNames.Count == 0) { camNames = ["cam2", "Cam3", "Cam1"]; Warn("no camera find-actor names in the package's matinees: using cam2/Cam3/Cam1"); }
        else if (camNames.Count > 1 && camNames[0].Equals("Cam1", StringComparison.OrdinalIgnoreCase))
        {
            // Prefer cam2/Cam3 ahead of Cam1 when multiple stage cameras exist: some DLC/mod levels (e.g. Normandy
            // cabin extras) place a second CameraActor tagged Cam1, whereas cam2/Cam3 are unambiguous.
            string first = camNames[0];
            camNames.RemoveAt(0);
            camNames.Add(first);
        }
        Log($"camera groups: {string.Join(", ", camNames)}");
    }

    // ------------------------------------------------------------------ nodes without a matinee

    /// <summary>
    /// Entries without a matinee leave actors off their marks while the wheel is up. Give each one a matinee: clone a
    /// directed entry's event -> SeqAct_Interp -> InterpData -> EndCurrentConvNode chain under a new node ID with its
    /// line removed.
    /// </summary>
    Dictionary<string, ExportEntry> CreateMissingMatinees()
    {
        var made = new Dictionary<string, ExportEntry>();
        var todo = plan.Nodes.Where(n => n.CreateMatinee && !n.Keep && n.Id[0] == 'E').ToList();
        if (todo.Count == 0) return made;
        var tpl = plan.Nodes.Where(n => !n.Keep && !n.CreateMatinee && n.Id[0] == 'E' && n.Length > 1)
                      .Select(n => (Node: Node(n.Id), Interp: Interp(n.Id))).FirstOrDefault(x => x.Interp != null && starts.ContainsKey(x.Node.ExportID));
        if (tpl.Node == null) { Warn("no directed entry to copy a matinee chain from: nodes without a matinee left as they are"); return made; }
        var tplEvent = starts[tpl.Node.ExportID];
        var tplAct = NextOp(tplEvent); var tplEnd = NextOp(tplAct);
        var seq = (ExportEntry)conv.Sequence;
        var objs = seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
        int nextId = starts.Keys.Where(k => k < 100000).DefaultIfEmpty(0).Max() + 1;
        var entries = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
        foreach (var np in todo)
        {
            int id = nextId++;
            var ev = EntryCloner.CloneEntry(tplEvent); var act = EntryCloner.CloneEntry(tplAct); var end = EntryCloner.CloneEntry(tplEnd);
            var data = EntryCloner.CloneTree(tpl.Interp);
            ev.WriteProperty(new IntProperty(id, "m_nNodeID"));
            Relink(ev, "OutputLinks", "Links", "LinkedOp", tplAct, act);
            Relink(act, "OutputLinks", "Links", "LinkedOp", tplEnd, end);
            Relink(act, "VariableLinks", "LinkedVariables", null, tpl.Interp, data);
            var dp = data.GetProperties();
            dp.AddOrReplaceProp(new FloatProperty(np.Length, "InterpLength"));
            dp.RemoveNamedProperty("m_aBioPreloadData");
            data.WriteProperties(dp);
            // The template's line must not play here.
            if (Groups(data).FirstOrDefault(g => GroupName(g) == "Conversation") is { } cg) { foreach (var t in Tracks(cg)) trash.Add(t); SetTracks(cg, []); }
            objs.Add(new ObjectProperty(ev)); objs.Add(new ObjectProperty(act)); objs.Add(new ObjectProperty(data)); objs.Add(new ObjectProperty(end));
            entries[int.Parse(np.Id[1..])].Properties.AddOrReplaceProp(new IntProperty(id, "nExportID"));
            starts[id] = ev;
            made[np.Id] = data;
            res.MatineesCreated++;
            Log($"{np.Id}: new matinee (node ID {id}, {np.Length:0.0}s)");
        }
        seq.WriteProperty(objs);
        conv.Export.WriteProperties(conv.BioConvo);
        return made;

        ExportEntry NextOp(ExportEntry op) => (ExportEntry)op.GetProperty<ArrayProperty<StructProperty>>("OutputLinks")
            .SelectMany(o => o.GetProp<ArrayProperty<StructProperty>>("Links")).First().GetProp<ObjectProperty>("LinkedOp").ResolveToEntry(pcc);
    }

    static void Relink(ExportEntry e, string arrayName, string innerName, string propName, IEntry from, IEntry to)
    {
        var props = e.GetProperties();
        foreach (var link in props.GetProp<ArrayProperty<StructProperty>>(arrayName) ?? new("x"))
        {
            if (propName != null && link.GetProp<ArrayProperty<StructProperty>>(innerName) is { } inner)
                foreach (var l in inner) if (l.GetProp<ObjectProperty>(propName) is { } op && op.Value == from.UIndex) op.Value = to.UIndex;
            if (propName == null && link.GetProp<ArrayProperty<ObjectProperty>>(innerName) is { } vars)
                foreach (var v in vars) if (v.Value == from.UIndex) v.Value = to.UIndex;
        }
        e.WriteProperties(props);
    }

    // ------------------------------------------------------------------ one node

    /// <summary>Group find-actor names: the conversation's owner is "Owner", Shepard "Player", anyone else their tag.</summary>
    string FindActorName(string tag) => tag == "Player" ? "Player" : tag.Equals(plan.OwnerTag, StringComparison.OrdinalIgnoreCase) ? "Owner" : tag;

    void WriteNode(NodePlan np, ExportEntry interp, bool resetLookAts)
    {
        var groups = Groups(interp);
        var convGroup = groups.FirstOrDefault(g => GroupName(g) == "Conversation");
        if (convGroup == null) { Warn($"{np.Id}: matinee has no Conversation group; skipped"); return; }
        var director = groups.FirstOrDefault(g => g.ClassName == "InterpGroupDirector");
        var cutCams = director == null ? new HashSet<string>() : Tracks(director).Where(t => t.ClassName == "InterpTrackDirector")
            .SelectMany(t => t.GetProperty<ArrayProperty<StructProperty>>("CutTrack") ?? new("x"))
            .Select(k => k.GetProp<NameProperty>("TargetCamGroup")?.Value.Instanced).Where(n => n != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var actorNames = plan.Actors.Keys.SelectMany(a => new[] { a, FindActorName(a) }).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Keep: VO, FaceFX and functional tracks; groups for other things (lighting, props, extras).
        var convKeep = Tracks(convGroup).Where(t => IsFunctional(t.ClassName)).ToList();
        foreach (var t in Tracks(convGroup).Except(convKeep)) trash.Add(t);
        var moved = new List<ExportEntry>();
        var keptGroups = new List<ExportEntry>();
        foreach (var g in groups.Where(g => g != convGroup))
        {
            string name = GroupName(g), find = g.GetProperty<NameProperty>("m_nmSFXFindActor")?.Value.Instanced;
            bool ours = g == director || cutCams.Contains(name) || camNames.Contains(name, StringComparer.OrdinalIgnoreCase)
                        || actorNames.Contains(name) || (find != null && actorNames.Contains(find));
            if (!ours)
            {
                // Other groups (lighting, extras, "Acting") stay, minus anything that drives our actors or the camera.
                var tracks = Tracks(g);
                var drop = tracks.Where(t => DrivesOurs(t, find ?? name, actorNames)).ToList();
                if (drop.Count == 0) { keptGroups.Add(g); continue; }
                foreach (var t in drop) trash.Add(t);
                if (drop.Count == tracks.Count) { trash.Add(g); continue; }
                SetTracks(g, tracks.Except(drop));
                keptGroups.Add(g);
                continue;
            }
            foreach (var t in Tracks(g)) { if (IsFunctional(t.ClassName)) moved.Add(t); else trash.Add(t); }
            trash.Add(g);
        }

        var newGroups = new List<ExportEntry> { convGroup };
        var facingTracks = new List<ExportEntry>();
        foreach (var (actor, keys) in np.Facing)
        {
            var fk = keys.Where(k => k.Bone != null && boneYaw.ContainsKey(k.Bone)).ToList();
            if (fk.Count > 0) facingTracks.Add(MakeFacing(interp, actor, fk));
        }
        SetTracks(convGroup, convKeep.Concat(facingTracks));

        foreach (var actor in plan.Actors.Keys)
        {
            var tracks = new List<ExportEntry>();
            if (np.ActorKeys.TryGetValue(actor, out var ak) && ak.Count > 0)
            {
                // Position changes (delayed follow-walks) and mocap 180-turn keys must step atomically with CIM_Constant
                // so the root-motion clip itself performs the travel/rotation; only plain in-place turns use CIM_Linear.
                var turnTimes = np.Gestures.TryGetValue(actor, out var gpTurn)
                    ? gpTurn.Keys.Where(g => g.Why == "turn").Select(g => g.T).ToList()
                    : [];
                var modes = ak.Select((k, i) =>
                    i < ak.Count - 1
                    && Vector3.Distance(V(ak[i].Pos), V(ak[i + 1].Pos)) < 1f
                    && MathF.Abs(MathX.Wrap(ak[i].Yaw - ak[i + 1].Yaw)) > 0.5f
                    && !turnTimes.Any(tt => MathF.Abs(tt - ak[i + 1].T) < 0.02f)
                        ? "CIM_Linear" : "CIM_Constant").ToList();
                tracks.Add(MakeMove(interp, ak.Select(k => (k.T, V(k.Pos), new Vector3(0, 0, k.Yaw))).ToList(), modes));
            }
            if (np.Gestures.TryGetValue(actor, out var gp))
            {
                tracks.Add(MakeGesture(interp, actor, gp));
                res.Gestures += gp.Keys.Count;
            }
            if (tLookAt != null && np.LookAt.TryGetValue(actor, out var target))
            {
                if (target.Equals("none", StringComparison.OrdinalIgnoreCase)) tracks.Add(MakeLookAtOff(interp, FindActorName(actor)));
                else tracks.Add(MakeLookAt(interp, FindActorName(actor), FindActorName(target)));
            }
            else if (resetLookAts && tLookAt != null) tracks.Add(MakeLookAtOff(interp, FindActorName(actor)));
            if (tracks.Count > 0) newGroups.Add(MakeGroup(tCamGroup, interp, FindActorName(actor), FindActorName(actor), tracks));
        }

        // Cameras: one group per shot; a node with more shots than camera names reuses a group, jumping on the cut.
        var cuts = new List<(float T, string Cam)>();
        var perCam = new Dictionary<string, List<(float T, Vector3 Pos, Vector3 Rot, float Fov, bool Hold)>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < np.Shots.Count; i++)
        {
            var s = np.Shots[i];
            string cam = camNames[i % camNames.Count];
            if (!perCam.TryGetValue(cam, out var list)) perCam[cam] = list = new();
            for (int k = 0; k < s.Keys.Count; k++)
            {
                // Moves start before their cut; never before this group's previous shot has finished with it.
                float t = s.Keys[k].T;
                if (list.Count > 0 && t <= list[^1].T + 0.02f) t = MathF.Min(list[^1].T + 0.02f, s.Start);
                if (list.Count > 0 && t <= list[^1].T) list.RemoveAt(list.Count - 1);
                list.Add((t, V(s.Keys[k].Pos), new Vector3(s.Keys[k].Rot[0], s.Keys[k].Rot[1], s.Keys[k].Rot[2]), s.Keys[k].Fov, k == s.Keys.Count - 1));
            }
            cuts.Add((s.Start, cam));
            res.Shots++;
        }
        foreach (var (cam, keys) in perCam)
        {
            // Linear camera interpolation matches Scene.CamAt exactly and prevents S-curve snaps on held shots.
            var modes = keys.Select(k => k.Hold ? "CIM_Constant" : "CIM_Linear").ToList();
            var move = MakeMove(interp, keys.Select(k => (k.T, k.Pos, k.Rot)).ToList(), modes);
            var fov = MakeFov(interp, keys.Select(k => (k.T, k.Fov)).ToList(), modes);
            newGroups.Add(MakeGroup(tCamGroup, interp, cam, cam, [move, fov]));
        }
        foreach (var actor in plan.Actors.Keys)
        {
            if (np.ActorKeys.TryGetValue(actor, out var akYaw) && akYaw.Count > 0) lastActorYaw[actor] = akYaw[^1].Yaw;
            else if (np.Facing.TryGetValue(actor, out var fkYaw) && fkYaw.Count > 0) lastActorYaw[actor] = fkYaw[^1].Yaw;
        }
        newGroups.AddRange(keptGroups);
        // Tune and propagate cinematic actor lighting so faces are evenly front-3/4 lit for the actual blocking.
        if (plan.Spec?.Lighting != false)
        {
            var existingLights = keptGroups.SelectMany(Tracks).Where(t => t.ClassName == "BioEvtSysTrackLighting").ToList();
            if (existingLights.Count > 0)
            {
                foreach (var lt in existingLights) TuneLightingTrack(lt, np);
            }
            else if (tLightingGroup != null && tLightingTracks.Count > 0)
            {
                var clonedLights = tLightingTracks.Select(lt => MakeLighting(interp, lt, np)).ToList();
                var lg = EntryCloner.CloneEntry(tLightingGroup, newParentUIndex: interp.UIndex);
                Rename(lg);
                var lProps = lg.GetProperties();
                lProps.AddOrReplaceProp(new ArrayProperty<ObjectProperty>(clonedLights.Select(t => new ObjectProperty(t)).ToList(), "InterpTracks"));
                lg.WriteProperties(lProps);
                foreach (var t in clonedLights) t.Parent = lg;
                newGroups.Add(lg);
            }
        }

        // On dialogue-wheel replies, ME3's BioCameraBehaviorConversation exits wheel-wait after frame 0 and can
        // overwrite a single t=0 director cut. Adding reinforcing cut keys at 0.05s and 0.15s guarantees the directed
        // camera immediately locks in without any visible hitch.
        if (np.AfterWheel && cuts.Count > 0 && cuts[0].T <= 0.01f)
        {
            float nextCut = cuts.Count > 1 ? cuts[1].T : np.Length;
            string cam0 = cuts[0].Cam;
            if (nextCut > 0.25f) cuts.Insert(1, (0.15f, cam0));
            if (nextCut > 0.12f) cuts.Insert(1, (0.05f, cam0));
        }
        var dirGroup = EntryCloner.CloneEntry(tDirGroup, newParentUIndex: interp.UIndex);
        Rename(dirGroup);
        var dirTracks = new List<ExportEntry> { MakeDirector(interp, cuts) };
        if (MakeNearClip(dirGroup, np.AfterWheel, np.Length) is { } nearClipTrack) dirTracks.Add(nearClipTrack);
        if (tDof != null && np.Dof.Count > 0) dirTracks.Add(MakeDof(interp, np.Dof));
        if (np.Fade != null)
        {
            // Our fade replaces the node's old fades and black screens (and events named after them).
            var old = moved.Where(t => t.ClassName is "InterpTrackFade" or "SFXInterpTrackBlackScreen"
                || t.ClassName == "InterpTrackEvent" && (t.GetProperty<ArrayProperty<StructProperty>>("EventTrack") ?? new("x"))
                       .All(e => e.GetProp<NameProperty>("EventName")?.Value.Instanced.StartsWith("SFXInterpTrackBlackScreen") == true)).ToList();
            foreach (var t in old) { moved.Remove(t); trash.Add(t); }
            dirTracks.Add(MakeFade(interp, np.Fade[0], np.Fade[1]));
            dirTracks.Add(MakeBlackScreen(interp, MathF.Min(np.Fade[1] + 0.05f, np.Length - 0.05f)));
        }
        dirTracks.AddRange(moved);
        SetTracks(dirGroup, dirTracks);
        newGroups.Add(dirGroup);
        SetGroups(interp, newGroups);
        if (np.CreateMatinee || (np.Moment != null && np.Fade != null)) interp.WriteProperty(new FloatProperty(np.Length, "InterpLength"));
    }

    static bool DrivesOurs(ExportEntry t, string groupActor, HashSet<string> actorNames)
    {
        if (t.ClassName is "BioEvtSysTrackSwitchCamera" or "InterpTrackDirector" or "BioEvtSysTrackDOF" or "SFXInterpTrackSetPlayerNearClipPlane") return true;
        if (t.ClassName is not ("BioEvtSysTrackGesture" or "BioEvtSysTrackSetFacing" or "BioEvtSysTrackLookAt" or "InterpTrackMove" or "BioEvtSysTrackProp")) return false;
        string find = t.GetProperty<NameProperty>("m_nmFindActor")?.Value.Instanced;
        return actorNames.Contains(find is { Length: > 0 } && find != "None" ? find : groupActor);
    }

    // ------------------------------------------------------------------ track writers (ported from the director prototype)

    ExportEntry MakeGroup(ExportEntry template, ExportEntry interp, string name, string findActor, List<ExportEntry> tracks)
    {
        var g = EntryCloner.CloneEntry(template, newParentUIndex: interp.UIndex);
        Rename(g);
        var props = g.GetProperties();
        props.AddOrReplaceProp(new NameProperty(name, "GroupName"));
        props.AddOrReplaceProp(new NameProperty(findActor, "m_nmSFXFindActor"));
        props.AddOrReplaceProp(new ArrayProperty<ObjectProperty>(tracks.Select(t => new ObjectProperty(t)).ToList(), "InterpTracks"));
        g.WriteProperties(props);
        foreach (var t in tracks) t.Parent = g;
        return g;
    }

    static StructProperty CurvePoint(StructProperty template, float t, Vector3 v, Vector3 tangent, string mode)
    {
        var p = template.DeepClone();
        p.Properties.AddOrReplaceProp(new FloatProperty(t, "InVal"));
        p.Properties.AddOrReplaceProp(CommonStructs.Vector3Prop(v, "OutVal"));
        p.Properties.AddOrReplaceProp(CommonStructs.Vector3Prop(tangent, "ArriveTangent"));
        p.Properties.AddOrReplaceProp(CommonStructs.Vector3Prop(tangent, "LeaveTangent"));
        p.Properties.AddOrReplaceProp(new EnumProperty(mode, "EInterpCurveMode", MEGame.LE3, "InterpMode"));
        return p;
    }

    /// <summary>The tangents Unreal's editor stores for auto curves (see <see cref="Curve"/>).</summary>
    public static float[] AutoTangents(IReadOnlyList<float> t, IReadOnlyList<float> v, IReadOnlyList<string> modes) => Curve.Tangents(t, v, modes);

    static Vector3[] AutoTangents(IReadOnlyList<float> t, IReadOnlyList<Vector3> v, IReadOnlyList<string> modes)
    {
        var x = AutoTangents(t, v.Select(p => p.X).ToList(), modes);
        var y = AutoTangents(t, v.Select(p => p.Y).ToList(), modes);
        var z = AutoTangents(t, v.Select(p => p.Z).ToList(), modes);
        return Enumerable.Range(0, t.Count).Select(i => new Vector3(x[i], y[i], z[i])).ToArray();
    }

    /// <summary>Move track with explicit tangents so the game plays exactly the curve the plan sampled.</summary>
    ExportEntry MakeMove(ExportEntry parent, List<(float T, Vector3 Pos, Vector3 Rot)> keys, List<string> modes)
    {
        var props = tMove.GetProperties().DeepClone();
        var pos = props.GetProp<StructProperty>("PosTrack"); var rot = props.GetProp<StructProperty>("EulerTrack"); var lookup = props.GetProp<StructProperty>("LookupTrack");
        var pTpl = pos.GetProp<ArrayProperty<StructProperty>>("Points")[0];
        var lTpl = lookup.GetProp<ArrayProperty<StructProperty>>("Points")?.FirstOrDefault();
        for (int i = 1; i < keys.Count; i++)
        {
            Vector3 prev = keys[i - 1].Rot, cur = keys[i].Rot;
            keys[i] = (keys[i].T, keys[i].Pos, new Vector3(prev.X + MathX.Wrap(cur.X - prev.X), prev.Y + MathX.Wrap(cur.Y - prev.Y), prev.Z + MathX.Wrap(cur.Z - prev.Z)));
        }
        var times = keys.Select(k => k.T).ToList();
        var posTan = AutoTangents(times, keys.Select(k => k.Pos).ToList(), modes);
        var rotTan = AutoTangents(times, keys.Select(k => k.Rot).ToList(), modes);
        pos.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) => CurvePoint(pTpl, k.T, k.Pos, posTan[i], modes[i])).ToList(), "Points"));
        rot.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) => CurvePoint(pTpl, k.T, k.Rot, rotTan[i], modes[i])).ToList(), "Points"));
        if (lTpl != null)
            lookup.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
            {
                var l = lTpl.DeepClone();
                l.Properties.AddOrReplaceProp(new FloatProperty(k.T, "Time"));
                l.Properties.AddOrReplaceProp(new NameProperty("None", "GroupName"));
                return l;
            }).ToList(), "Points"));
        props.RemoveNamedProperty("bUseQuatInterpolation");
        return CloneWith(tMove, parent, props);
    }

    ExportEntry MakeFov(ExportEntry parent, List<(float T, float Fov)> keys, List<string> modes)
    {
        var props = tFov.GetProperties().DeepClone();
        var curve = props.GetProp<StructProperty>("FloatTrack");
        var tpl = curve.GetProp<ArrayProperty<StructProperty>>("Points")[0];
        var tan = AutoTangents(keys.Select(k => k.T).ToList(), keys.Select(k => k.Fov).ToList(), modes);
        curve.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select((k, i) =>
        {
            var p = tpl.DeepClone();
            p.Properties.AddOrReplaceProp(new FloatProperty(k.T, "InVal"));
            p.Properties.AddOrReplaceProp(new FloatProperty(k.Fov, "OutVal"));
            p.Properties.AddOrReplaceProp(new FloatProperty(tan[i], "ArriveTangent"));
            p.Properties.AddOrReplaceProp(new FloatProperty(tan[i], "LeaveTangent"));
            p.Properties.AddOrReplaceProp(new EnumProperty(modes[i], "EInterpCurveMode", MEGame.LE3, "InterpMode"));
            return p;
        }).ToList(), "Points"));
        return CloneWith(tFov, parent, props);
    }

    ExportEntry MakeDirector(ExportEntry parent, List<(float T, string Cam)> cuts)
    {
        var props = tDirector.GetProperties().DeepClone();
        var tpl = props.GetProp<ArrayProperty<StructProperty>>("CutTrack")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(cuts.Select(c =>
        {
            var k = tpl.DeepClone();
            k.Properties.AddOrReplaceProp(new NameProperty(c.Cam, "TargetCamGroup"));
            k.Properties.AddOrReplaceProp(new FloatProperty(c.T, "Time"));
            k.Properties.AddOrReplaceProp(new FloatProperty(0, "TransitionTime"));
            return k;
        }).ToList(), "CutTrack"));
        return CloneWith(tDirector, parent, props);
    }

    /// <summary>
    /// Forces PlayerCamera's near-clip plane back to Unreal's 10 cm default. Dialogue wheels activate
    /// SFXModule_Conversation (m_fNearClip = 170 cm), which otherwise stays stuck on wheel-reply nodes and slices
    /// close-up faces/bodies when the director cuts directly to a stage camera.
    /// </summary>
    ExportEntry MakeNearClip(ExportEntry dirGroup, bool afterWheel, float length)
    {
        bool reuseImported = false;
        if (tNearClip == null)
        {
            string cooked = Path.Combine(Env.BioGame, "CookedPCConsole");
            foreach (var cand in new[] { "BioD_Nor_204Kro001_Intro_LOC_INT.pcc", "BioD_Cat003_780FinalConvos_LOC_INT.pcc", "BioD_ProEar_120WalkA_LOC_INT.pcc", "BioD_End001_110LoadInterior_LOC_INT.pcc" })
            {
                string path = Path.Combine(cooked, cand);
                if (!File.Exists(path)) continue;
                using var srcPkg = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                var src = srcPkg.Exports.FirstOrDefault(e => e.ClassName == "SFXInterpTrackSetPlayerNearClipPlane"
                    && (e.GetProperty<ArrayProperty<StructProperty>>("m_aNearClipKeyData")?.Count ?? 0) > 0
                    && (e.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.Count ?? 0) > 0);
                if (src == null) continue;
                EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, src, pcc, dirGroup, true, new RelinkerOptionsPackage(), out IEntry imported);
                tNearClip = (ExportEntry)imported;
                Rename(tNearClip);
                reuseImported = true;
                Log($"imported SFXInterpTrackSetPlayerNearClipPlane template from {cand}");
                break;
            }
            if (tNearClip == null)
            {
                Warn("no SFXInterpTrackSetPlayerNearClipPlane template found in game files: near-clip plane reset not written");
                return null;
            }
        }

        var times = new List<float> { 0f };
        if (afterWheel)
        {
            if (length > 0.12f) times.Add(0.05f);
            if (length > 0.25f) times.Add(0.15f);
            if (length > 0.45f) times.Add(0.30f);
        }
        var props = tNearClip.GetProperties().DeepClone();
        var dTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aNearClipKeyData")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(times.Select(_ =>
        {
            var d = dTpl.DeepClone();
            d.Properties.AddOrReplaceProp(new FloatProperty(10f, "m_fValue"));
            d.Properties.AddOrReplaceProp(new BoolProperty(false, "m_bUseDefaultValue"));
            return d;
        }).ToList(), "m_aNearClipKeyData"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "PlayerNearClip", times));
        if (reuseImported && !tNearClipFromPcc)
        {
            tNearClip.WriteProperties(props);
            return tNearClip;
        }
        return CloneWith(tNearClip, dirGroup, props);
    }

    static ArrayProperty<StructProperty> TrackKeys(StructProperty tpl, string keyName, IEnumerable<float> times) =>
        new(times.Select(t =>
        {
            var k = tpl.DeepClone();
            k.Properties.AddOrReplaceProp(new NameProperty(keyName, "KeyName"));
            k.Properties.AddOrReplaceProp(new FloatProperty(t, "fTime"));
            return k;
        }).ToList(), "m_aTrackKeys");

    ExportEntry MakeDof(ExportEntry parent, List<DofKey> keys)
    {
        var props = tDof.GetProperties().DeepClone();
        var dTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aDOFData")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
        {
            var d = dTpl.DeepClone(); var p = d.Properties;
            p.AddOrReplaceProp(new FloatProperty(k.Focus, "fFocusDistance"));
            p.AddOrReplaceProp(new FloatProperty(k.Inner, "fFocusInnerRadius"));
            p.AddOrReplaceProp(new FloatProperty(k.Blur, "fBlurKernelSize"));
            p.AddOrReplaceProp(new FloatProperty(k.Falloff, "fFalloffExponent"));
            p.AddOrReplaceProp(new FloatProperty(k.MaxNear, "fMaxNearBlurAmount"));
            p.AddOrReplaceProp(new FloatProperty(k.MaxFar, "fMaxFarBlurAmount"));
            p.AddOrReplaceProp(new FloatProperty(0, "fInterpolateSeconds"));
            p.AddOrReplaceProp(new BoolProperty(true, "bEnableDOF"));
            return d;
        }).ToList(), "m_aDOFData"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "DOF", keys.Select(k => k.T)));
        return CloneWith(tDof, parent, props);
    }

    ExportEntry MakeGesture(ExportEntry parent, string actor, GesturePlan gp)
    {
        var props = tGesture.GetProperties().DeepClone();
        var gTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aGestures")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(gp.Keys.Select(g =>
        {
            var s = gTpl.DeepClone(); var sp = s.Properties;
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? g.Set : "None", "nmPoseSet"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? g.Anim : "None", "nmPoseAnim"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? "None" : g.Set, "nmGestureSet"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? "None" : g.Anim, "nmGestureAnim"));
            sp.AddOrReplaceProp(new NameProperty(g.TransSet ?? "None", "nmTransitionSet"));
            sp.AddOrReplaceProp(new NameProperty(g.TransAnim ?? "None", "nmTransitionAnim"));
            sp.AddOrReplaceProp(new FloatProperty(g.Rate, "fPlayRate"));
            sp.AddOrReplaceProp(new FloatProperty(g.StartOffset, "fStartOffset"));
            sp.AddOrReplaceProp(new FloatProperty(0, "fEndOffset"));
            sp.AddOrReplaceProp(new FloatProperty(g.BlendIn, "fStartBlendDuration"));
            sp.AddOrReplaceProp(new FloatProperty(g.BlendOut, "fEndBlendDuration"));
            sp.AddOrReplaceProp(new FloatProperty(g.Weight, "fWeight"));
            sp.AddOrReplaceProp(new FloatProperty(0, "fTransBlendTime"));
            sp.AddOrReplaceProp(new BoolProperty(g.OneShot, "bOneShotAnim"));
            sp.AddOrReplaceProp(new BoolProperty(g.PlayUntilNext, "bPlayUntilNext"));
            sp.AddOrReplaceProp(new BoolProperty(false, "bChainToPrevious"));
            sp.AddOrReplaceProp(new BoolProperty(g.TerminateAll, "bTerminateAllGestures"));
            sp.AddOrReplaceProp(new BoolProperty(false, "bSnapToPose"));
            sp.AddOrReplaceProp(new BoolProperty(false, "bUseDynAnimSets"));
            return s;
        }).ToList(), "m_aGestures"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "Gesture", gp.Keys.Select(g => g.T)));
        props.AddOrReplaceProp(new NameProperty(gp.StartPoseSet ?? "None", "nmStartingPoseSet"));
        props.AddOrReplaceProp(new NameProperty(gp.StartPoseAnim ?? "None", "nmStartingPoseAnim"));
        props.AddOrReplaceProp(new FloatProperty(gp.StartPoseOffset, "m_fStartPoseOffset"));
        props.AddOrReplaceProp(new BoolProperty(true, "m_bUseDynamicAnimsets"));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty($"Gesture -- {actor}", "TrackTitle"));
        return CloneWith(tGesture, parent, props);
    }

    ExportEntry MakeLighting(ExportEntry parent, ExportEntry template, NodePlan np)
    {
        var props = template.GetProperties().DeepClone();
        var keys = props.GetProp<ArrayProperty<StructProperty>>("m_aLightingKeys");
        var tkeys = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys");
        if (keys is { Count: > 0 } && tkeys is { Count: > 0 })
        {
            var firstKey = keys[0].DeepClone();
            props.AddOrReplaceProp(new ArrayProperty<StructProperty>([firstKey], "m_aLightingKeys"));
            props.AddOrReplaceProp(TrackKeys(tkeys[0], "Lighting", [0f]));
        }
        TuneLightingProps(props, np);
        return CloneWith(template, parent, props);
    }

    void TuneLightingTrack(ExportEntry track, NodePlan np)
    {
        var props = track.GetProperties().DeepClone();
        if (TuneLightingProps(props, np)) track.WriteProperties(props);
    }

    /// <summary>
    /// Re-orients BioEvtSysTrackLighting's SFXLightRig about Z using LE3's exact SH rotation so each actor receives
    /// balanced 3/4 Rembrandt key lighting on their face regardless of how the scene was re-blocked, lifting dim rigs
    /// and adding a subtle rim light if absent.
    /// </summary>
    bool TuneLightingProps(PropertyCollection props, NodePlan np)
    {
        string findActor = props.GetProp<NameProperty>("m_nmFindActor")?.Value.Instanced;
        if (string.IsNullOrEmpty(findActor)) return false;
        string actorKey = findActor.Equals("Player", StringComparison.OrdinalIgnoreCase) ? "Player"
            : findActor.Equals("Owner", StringComparison.OrdinalIgnoreCase) ? plan.OwnerTag
            : plan.Actors.Keys.FirstOrDefault(k => k.Equals(findActor, StringComparison.OrdinalIgnoreCase));
        if (actorKey == null || !TryActorYaw(np, actorKey, out float actorYaw)) return false;

        var keys = props.GetProp<ArrayProperty<StructProperty>>("m_aLightingKeys");
        if (keys == null || keys.Count == 0) return false;
        bool changed = false;
        foreach (var k in keys)
        {
            var rigRef = k.Properties.GetProp<ObjectProperty>("LightRig");
            if (rigRef == null || rigRef.Value <= 0) continue;
            var sh = GetRigLuminanceSH(rigRef.Value);
            if (sh == null) continue;

            var (bestDeg, faceLum, l0) = SolveOptimalRigOrientation(sh, actorYaw);
            k.Properties.AddOrReplaceProp(new FloatProperty(bestDeg, "LightRigOrientation"));

            // Gently lift dim rigs (e.g. Shep_Cabin, L0=0.13) so neither actor drops into crushed shadows against
            // bright backgrounds, matching BioWare's Normandy cabin fill/bounce scales.
            if (faceLum > 0.03f && faceLum < 0.28f)
            {
                float keyBoost = Math.Clamp(0.28f / faceLum, 1f, 1.65f);
                BoostScale(k.Properties, "KeyLight_Scale_Red", "KeyLight_Scale_Green", "KeyLight_Scale_Blue", keyBoost);
            }
            if (l0 < 0.18f)
            {
                BoostScale(k.Properties, "FillLight_Scale_Red", "FillLight_Scale_Green", "FillLight_Scale_Blue", 2.0f);
                float bounce = k.Properties.GetProp<FloatProperty>("BouncedLightingIntensity")?.Value ?? 0.3f;
                if (bounce < 0.55f) k.Properties.AddOrReplaceProp(new FloatProperty(0.55f, "BouncedLightingIntensity"));
                float wrap = k.Properties.GetProp<FloatProperty>("WrapLightingIndirectMultiplier")?.Value ?? 1f;
                if (wrap < 1.35f) k.Properties.AddOrReplaceProp(new FloatProperty(1.35f, "WrapLightingIndirectMultiplier"));
            }

            // Add subtle rim separation if the template turned rim lighting off completely.
            float rim = k.Properties.GetProp<FloatProperty>("RimLightScale")?.Value ?? 0f;
            if (rim < 0.05f)
            {
                k.Properties.AddOrReplaceProp(new FloatProperty(0.45f, "RimLightScale"));
                k.Properties.AddOrReplaceProp(new FloatProperty(-28f, "RimLightYaw"));
                k.Properties.AddOrReplaceProp(new FloatProperty(25f, "RimLightPitch"));
            }
            changed = true;
        }
        return changed;
    }

    bool TryActorYaw(NodePlan np, string actorKey, out float yaw)
    {
        if (np.ActorKeys.TryGetValue(actorKey, out var ak) && ak.Count > 0) { yaw = ak[^1].Yaw; return true; }
        if (np.Facing.TryGetValue(actorKey, out var fk) && fk.Count > 0) { yaw = fk[^1].Yaw; return true; }
        return lastActorYaw.TryGetValue(actorKey, out yaw);
    }

    static void BoostScale(PropertyCollection p, string rName, string gName, string bName, float targetMin)
    {
        float r = p.GetProp<FloatProperty>(rName)?.Value ?? 1f;
        float g = p.GetProp<FloatProperty>(gName)?.Value ?? 1f;
        float b = p.GetProp<FloatProperty>(bName)?.Value ?? 1f;
        float cur = MathF.Max(r, MathF.Max(g, b));
        if (cur <= 0.01f || cur >= targetMin) return;
        float mult = targetMin / cur;
        p.AddOrReplaceProp(new FloatProperty(MathF.Round(r * mult, 3), rName));
        p.AddOrReplaceProp(new FloatProperty(MathF.Round(g * mult, 3), gName));
        p.AddOrReplaceProp(new FloatProperty(MathF.Round(b * mult, 3), bName));
    }

    float[] GetRigLuminanceSH(int uIndex)
    {
        if (rigLumCache.TryGetValue(uIndex, out var cached)) return cached;
        if (pcc.GetEntry(uIndex) is not ExportEntry rig || rig.GetProperty<StructProperty>("LightEnvironment") is not { } env)
        {
            rigLumCache[uIndex] = null;
            return null;
        }
        float[] r = ReadShChannel(env, "R"), g = ReadShChannel(env, "G"), b = ReadShChannel(env, "B");
        var lum = new float[9];
        for (int i = 0; i < 9; i++) lum[i] = 0.30f * r[i] + 0.59f * g[i] + 0.11f * b[i];
        rigLumCache[uIndex] = lum;
        return lum;

        static float[] ReadShChannel(StructProperty rgb, string name)
        {
            var ch = new float[9];
            if (rgb.Properties.GetProp<StructProperty>(name) is { } sub)
                foreach (var f in sub.Properties.OfType<FloatProperty>())
                    if (f.Name == "V" && f.StaticArrayIndex >= 0 && f.StaticArrayIndex < 9) ch[f.StaticArrayIndex] = f.Value;
            return ch;
        }
    }

    static (float Deg, float FaceLum, float L0) SolveOptimalRigOrientation(float[] sh, float actorYawDeg)
    {
        float bestScore = float.NegativeInfinity, bestDeg = 0f, bestFace = 0.2f;
        Span<float> rot = stackalloc float[9];
        const float elev = 22f * MathX.Rad;
        (float ez, float er) = MathF.SinCos(elev);
        for (int deg = 0; deg < 360; deg += 5)
        {
            // LE3's exact SH rotation about Z (matching BioLightRig.RotateZ, RVA 0xb6050).
            float a = deg * MathX.Rad;
            (float s, float c) = MathF.SinCos(a);
            (float s2, float c2) = MathF.SinCos(2f * a);
            rot[0] = sh[0];
            rot[1] = sh[1] * c - sh[2] * s;
            rot[2] = sh[2];
            rot[3] = sh[3] * c + sh[1] * s;
            rot[4] = sh[4] * c2 - sh[8] * s2;
            rot[5] = sh[5] * c - sh[6] * s;
            rot[6] = sh[6];
            rot[7] = sh[7] * c + sh[5] * s;
            rot[8] = sh[8] * c2 + sh[4] * s2;

            // Evaluate SH irradiance across the front of the face and both cheeks (3/4 Rembrandt balance).
            float iF = EvalSH(rot, actorYawDeg, er, ez);
            float iR = EvalSH(rot, actorYawDeg + 35f, er, ez);
            float iL = EvalSH(rot, actorYawDeg - 35f, er, ez);
            float score = iF + 0.50f * MathF.Min(iR, iL) + 0.30f * MathF.Max(iR, iL);
            if (score > bestScore) { bestScore = score; bestDeg = deg; bestFace = MathF.Max(iF, 0.5f * (iR + iL)); }
        }
        return (bestDeg, bestFace, sh[0]);

        static float EvalSH(ReadOnlySpan<float> rot, float yawDeg, float er, float ez)
        {
            (float sy, float cy) = MathF.SinCos(yawDeg * MathX.Rad);
            float vx = er * cy, vy = er * sy, vz = ez;
            return 0.28209479f * rot[0]
                 - 0.48860299f * vy * rot[1]
                 + 0.48860299f * vz * rot[2]
                 - 0.48860299f * vx * rot[3]
                 + 1.0925480f * vx * vy * rot[4]
                 - 1.0925480f * vy * vz * rot[5]
                 + (0.94617593f * vz * vz - 0.31539199f) * rot[6]
                 - 1.0925480f * vx * vz * rot[7]
                 + 0.54627401f * (vx * vx - vy * vy) * rot[8];
        }
    }

    /// <summary>Screen fade 0 -> 1 between two times (BioWare's ending fade).</summary>
    ExportEntry MakeFade(ExportEntry parent, float from, float to)
    {
        var props = tFade.GetProperties().DeepClone();
        var tpl = tFov.GetProperty<StructProperty>("FloatTrack").GetProp<ArrayProperty<StructProperty>>("Points")[0];
        var points = new[] { (from, 0f), (to, 1f) }.Select(k =>
        {
            var p = tpl.DeepClone();
            p.Properties.AddOrReplaceProp(new FloatProperty(k.Item1, "InVal"));
            p.Properties.AddOrReplaceProp(new FloatProperty(k.Item2, "OutVal"));
            p.Properties.AddOrReplaceProp(new FloatProperty(0, "ArriveTangent"));
            p.Properties.AddOrReplaceProp(new FloatProperty(0, "LeaveTangent"));
            p.Properties.AddOrReplaceProp(new EnumProperty("CIM_CurveAutoClamped", "EInterpCurveMode", MEGame.LE3, "InterpMode"));
            return p;
        }).ToList();
        var curve = props.GetProp<StructProperty>("FloatTrack");
        if (curve == null)
        {
            curve = tFov.GetProperty<StructProperty>("FloatTrack").DeepClone();
            curve.Name = new NameReference("FloatTrack");
            props.AddOrReplaceProp(curve);
        }
        curve.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(points, "Points"));
        return CloneWith(tFade, parent, props);
    }

    /// <summary>Turns the black screen on so the screen stays black after the conversation ends.</summary>
    ExportEntry MakeBlackScreen(ExportEntry parent, float t)
    {
        var props = tBlack.GetProperties().DeepClone();
        var dTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aBlackScreenKeyData")[0].DeepClone();
        if (dTpl.Properties.GetProp<EnumProperty>("BlackScreenState") is not { } state) throw new InvalidOperationException("black screen template has no BlackScreenState");
        state.Value = new NameReference("BlackScreenAction_TurnBlackOn");
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>([dTpl], "m_aBlackScreenKeyData"));
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(TrackKeys(kTpl, "BlackScreen", [t]));
        return CloneWith(tBlack, parent, props);
    }

    /// <summary>Pins an actor to a stage bone: facing = bone yaw + fOrientation.</summary>
    ExportEntry MakeFacing(ExportEntry parent, string actor, List<FacingKey> keys)
    {
        var props = tFacing.GetProperties().DeepClone();
        var fTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aFacingKeys")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
        {
            var f = fTpl.DeepClone();
            f.Properties.AddOrReplaceProp(new NameProperty(k.Bone, "nmStageNode"));
            f.Properties.AddOrReplaceProp(new FloatProperty(MathX.Wrap(k.Yaw - boneYaw[k.Bone]), "fOrientation"));
            f.Properties.AddOrReplaceProp(new BoolProperty(true, "bApplyOrientation"));
            return f;
        }).ToList(), "m_aFacingKeys"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "Facing", keys.Select(k => k.T)));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty("Pawn Facing -- " + actor, "TrackTitle"));
        return CloneWith(tFacing, parent, props);
    }

    /// <summary>The actor's head and eyes follow the target from the node's start (BioWare keys a LookAt with every walk).</summary>
    ExportEntry MakeLookAt(ExportEntry parent, string actor, string target)
    {
        var props = tLookAt.GetProperties().DeepClone();
        var lTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aLookAtKeys")[0].DeepClone();
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        lTpl.Properties.AddOrReplaceProp(new NameProperty(target, "nmFindActor"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(true, "bEnabled"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(false, "bInstantTransition"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(false, "bLockedToTarget"));
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>([lTpl], "m_aLookAtKeys"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "LookAt", [0f]));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty($"Look At -- {actor}", "TrackTitle"));
        return CloneWith(tLookAt, parent, props);
    }

    ExportEntry MakeLookAtOff(ExportEntry parent, string actor)
    {
        var props = tLookAt.GetProperties().DeepClone();
        var lTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aLookAtKeys")[0].DeepClone();
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        lTpl.Properties.AddOrReplaceProp(new NameProperty("None", "nmFindActor"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(false, "bEnabled"));
        lTpl.Properties.AddOrReplaceProp(new BoolProperty(false, "bInstantTransition"));
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>([lTpl], "m_aLookAtKeys"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "LookAt", [0f]));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty($"Look At -- {actor}", "TrackTitle"));
        return CloneWith(tLookAt, parent, props);
    }

    // ------------------------------------------------------------------ clips, hides, preload

    /// <summary>Every clip the plan plays must be listed in a BioDynamicAnimSet of the package; missing ones are imported.</summary>
    void EnsureClips()
    {
        var wanted = plan.Nodes.SelectMany(n => n.Gestures.Values)
            .SelectMany(g => g.Keys.Select(k => (k.Set, k.Anim)).Concat(g.Keys.Where(k => k.TransSet != null).Select(k => (Set: k.TransSet, Anim: k.TransAnim)))
                .Concat(g.StartPoseSet != null ? [(g.StartPoseSet, g.StartPoseAnim)] : []))
            .Where(c => c.Set != null && c.Anim != null).Distinct().ToList();
        var seqExp = conv.Sequence as ExportEntry;
        var dyn = pcc.Exports.Where(e => e.ClassName == "BioDynamicAnimSet" && (seqExp == null || e.Parent == seqExp)).ToList();
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dyn)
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
        foreach (var (set, anim) in wanted)
        {
            string name = Clips.ObjectName(set, anim);
            if (listed.Contains(name) || listed.Contains($"{set}.{anim}")) continue;
            try
            {
                var (src, owner) = Clips.Find(pcc, set, anim);
                try { AddClipToSet(set, anim, src, owner != null); }
                finally { owner?.Dispose(); }
                listed.Add(name);
                listed.Add($"{set}.{anim}");
            }
            catch (Exception e) { Warn($"clip {set}.{anim}: {e.Message} (the gesture will not play)"); }
        }
    }

    void AddClipToSet(string set, string anim, ExportEntry seq, bool import)
    {
        IEntry clip = seq;
        if (import)
        {
            var parent = EnsurePackagePath(seq.ParentInstancedFullPath);
            EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, seq, pcc, parent, true, new RelinkerOptionsPackage(), out clip);
            res.ClipsImported++;
        }
        var seqExp = conv.Sequence as ExportEntry;
        var dyn = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioDynamicAnimSet"
            && (seqExp == null || e.Parent == seqExp)
            && e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced.Equals(set, StringComparison.OrdinalIgnoreCase) == true);
        if (dyn == null)
        {
            var template = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioDynamicAnimSet" && (seqExp == null || e.Parent == seqExp))
                           ?? pcc.Exports.FirstOrDefault(e => e.ClassName == "BioDynamicAnimSet")
                           ?? throw new InvalidOperationException("no BioDynamicAnimSet in the package to copy");
            dyn = EntryCloner.CloneEntry(template, newParentUIndex: seqExp?.UIndex ?? template.idxLink);
            dyn.ObjectName = new NameReference("KIS_DYN_" + set, 0);
            var props = dyn.GetProperties();
            props.AddOrReplaceProp(new NameProperty(set, "m_nmOrigSetName"));
            props.AddOrReplaceProp(new ArrayProperty<ObjectProperty>("Sequences"));
            if (((ExportEntry)clip).GetProperty<ObjectProperty>("m_pBioAnimSetData") is { } data) props.AddOrReplaceProp(new ObjectProperty(data.Value, "m_pBioAnimSetData"));
            dyn.WriteProperties(props);
            // Register new BioDynamicAnimSet in the conversation Sequence's m_aSFXSharedAnimsets so LE3 loads it at runtime.
            if (seqExp != null)
            {
                var shared = seqExp.GetProperty<ArrayProperty<ObjectProperty>>("m_aSFXSharedAnimsets") ?? new("m_aSFXSharedAnimsets");
                if (!shared.Any(o => o.Value == dyn.UIndex))
                {
                    shared.Add(new ObjectProperty(dyn));
                    seqExp.WriteProperty(shared);
                }
            }
        }
        var seqs = dyn.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") ?? new("Sequences");
        seqs.Add(new ObjectProperty(clip));
        dyn.WriteProperty(seqs);
        res.ClipsListed++;
        Log($"clip {set}.{anim} {(import ? "imported" : "listed")}");
    }

    IEntry EnsurePackagePath(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (pcc.FindEntry(path) is { } found) return found;
        int dot = path.LastIndexOf('.');
        IEntry parent = dot > 0 ? EnsurePackagePath(path[..dot]) : null;
        return pcc.CreatePackageExport(new NameReference(path[(dot + 1)..]), parent);
    }

    /// <summary>Player ToggleHidden actions in the conversation's sequence would hide Shepard on our shots.</summary>
    void RemovePlayerHides()
    {
        if (conv.Sequence is not ExportEntry sequence) return;
        var hides = pcc.Exports.Where(e => e.ClassName == "SeqAct_ToggleHidden" && e.IsDescendantOf(sequence))
            .Where(e => KismetHelper.GetVariableLinks(e.GetProperties(), pcc).Any(v => v.LinkedNodes.Any(n => n.ClassName == "SeqVar_Player"))).ToList();
        if (hides.Count == 0) return;
        var hideSet = hides.Select(h => h.UIndex).ToHashSet();
        foreach (var e in pcc.Exports.Where(e => e.IsDescendantOf(sequence) && !hideSet.Contains(e.UIndex)))
        {
            var props = e.GetProperties();
            if (props.GetProp<ArrayProperty<StructProperty>>("OutputLinks") is not { } outs) continue;
            bool changed = false;
            foreach (var o in outs)
            {
                if (o.GetProp<ArrayProperty<StructProperty>>("Links") is not { } links) continue;
                var kept = links.Where(l => !hideSet.Contains(l.GetProp<ObjectProperty>("LinkedOp")?.Value ?? 0)).ToList();
                if (kept.Count != links.Count) { o.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(kept, "Links")); changed = true; }
            }
            if (changed) e.WriteProperties(props);
        }
        var vars = hides.SelectMany(h => KismetHelper.GetVariableLinks(h.GetProperties(), pcc).SelectMany(v => v.LinkedNodes)).OfType<ExportEntry>().Where(v => v.ClassName == "SeqVar_Player").ToList();
        var removeSet = hideSet.Concat(vars.Select(v => v.UIndex)).ToHashSet();
        var objs = sequence.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
        sequence.WriteProperty(new ArrayProperty<ObjectProperty>(objs.Where(o => !removeSet.Contains(o.Value)).ToList(), "SequenceObjects"));
        foreach (var h in hides) trash.Add(h);
        foreach (var v in vars) trash.Add(v);
        Log($"removed {hides.Count} player hide actions");
    }

    void CleanPreload()
    {
        foreach (var interp in pcc.Exports.Where(e => e.ClassName == "InterpData"))
        {
            var preload = interp.GetProperty<ArrayProperty<StructProperty>>("m_aBioPreloadData");
            if (preload == null) continue;
            var kept = preload.Where(e => e.GetProp<ObjectProperty>("pObject") is not { } o || o.ResolveToEntry(pcc) is not { } ent || !trash.Contains(ent)).ToList();
            if (kept.Count != preload.Count) interp.WriteProperty(new ArrayProperty<StructProperty>(kept, "m_aBioPreloadData"));
        }
    }

    static Vector3 V(float[] a) => new(a[0], a[1], a[2]);
}
