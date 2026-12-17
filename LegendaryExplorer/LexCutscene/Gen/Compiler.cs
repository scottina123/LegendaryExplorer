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
    public PacingReport Pacing;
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
    readonly Dictionary<GestureKey, string> derivedAnims = new();
    readonly Dictionary<GesturePlan, string> derivedStartPoses = new();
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
        // Recheck edited plans, including ones created before the pacing report existed.
        res.Pacing = CameraPacing.Review(plan, DialogueReader.Read(loc, plan.Conversation, main));
        if (res.Pacing.Issues.Count > 0) Log($"Camera pacing: {res.Pacing.Issues.Count} for review");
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
        WriteWheelCameras(main, stage, sk, info);
        target.WriteBinary(sk);
        comp.WriteProperty(new ObjectProperty(target, "SkeletalMesh"));
        if (stage.Archetype is ExportEntry stageArch && stageArch.FileRef == main && main.Exports.Count(e => e.Archetype == stageArch) == 1)
        {
            var archComp = stageArch.GetProperty<ObjectProperty>("m_pMeshComp")?.ResolveToEntry(main) as ExportEntry
                           ?? main.Exports.FirstOrDefault(e => e.Parent == stageArch && e.ClassName == "SkeletalMeshComponent");
            archComp?.WriteProperty(new ObjectProperty(target, "SkeletalMesh"));
        }
        main.Save();
        Log($"stage {plan.StageTag}: bones moved on {target.InstancedFullPath}; {comp.InstancedFullPath}.SkeletalMesh set to it");
    }

    /// <summary>
    /// Writes static BioStage wheel cameras (Cam{PlayerNode}_{PartnerNode}_{Intimacy}) onto the stage's unique
    /// SkeletalMesh and BioStage m_aCameraList (both property and ME3 binary) so dialogue wheels display cinematic
    /// two-shots of both actors instead of falling back to ME3's default Shepard face close-up.
    /// </summary>
    void WriteWheelCameras(IMEPackage main, ExportEntry stage, SkeletalMesh sk, StageInfo info)
    {
        var hubs = plan.Nodes.Where(n => !n.Keep && n.IsWheelHub && n.Shots.Count > 0).ToList();
        if (hubs.Count == 0 || sk.RefSkeleton.Length == 0) return;

        // Match BioStageEditor.xaml.cs / StageBoneOriginResolver.cs exact stage + root bone transform.
        static int DegToUru(float deg) => (int)MathF.Round(deg * 65536f / 360f);
        Matrix4x4 stageTransform = new Rotator(0, DegToUru(info.Yaw), 0).ToRotationMatrix() * Matrix4x4.CreateTranslation(info.Origin);
        Matrix4x4 rootLocal = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(sk.RefSkeleton[0].Orientation)) * Matrix4x4.CreateTranslation(sk.RefSkeleton[0].Position);
        Matrix4x4 parentWorld = rootLocal * stageTransform;
        if (!Matrix4x4.Invert(parentWorld, out Matrix4x4 worldToParent)) return;
        if (!Matrix4x4.Decompose(parentWorld, out _, out Quaternion parentRot, out _)) return;
        Matrix4x4 parentRotMat = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(parentRot));
        if (!Matrix4x4.Invert(parentRotMat, out Matrix4x4 invParentRot)) return;

        // Collect existing m_aCameraList entries from stage or its archetype so kept nodes preserve their cameras.
        var arch = stage.Archetype as ExportEntry;
        var camArray = stage.GetProperty<ArrayProperty<StructProperty>>("m_aCameraList")?.DeepClone()
                       ?? arch?.GetProperty<ArrayProperty<StructProperty>>("m_aCameraList")?.DeepClone()
                       ?? new ArrayProperty<StructProperty>("m_aCameraList");
        var stageBin = ObjectBinary.From<BioStage>(stage) ?? BioStage.Create();
        if (stageBin.CameraList.Count == 0 && arch != null)
        {
            var archBin = ObjectBinary.From<BioStage>(arch);
            if (archBin != null)
                foreach (var kv in archBin.CameraList) stageBin.CameraList.Add(kv.Key, kv.Value.DeepClone());
        }
        var existingTags = new HashSet<string>(
            camArray.Select(c => c.GetProp<NameProperty>("nmCameraTag")?.Value.Instanced).Where(s => !string.IsNullOrEmpty(s)),
            StringComparer.OrdinalIgnoreCase);

        static string BoneNum(string bone)
        {
            if (string.IsNullOrEmpty(bone) || !bone.StartsWith("node", StringComparison.OrdinalIgnoreCase)) return null;
            string digits = bone[4..];
            return digits.Length > 0 && digits.All(char.IsDigit) ? digits : null;
        }

        // Collect free non-skinned bone slots ALREADY inside RefSkeleton (0..N-1) so we NEVER append bones beyond
        // LOD0.RequiredBones (which causes UE3 UpdateSkelPose to leave SpaceBases uninitialized and teleport static
        // wheel cameras outside the level) and NEVER mutate LODModels[i].RequiredBones.
        var usedStageBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in plan.Marks.Values)
            if (!string.IsNullOrEmpty(m.Bone)) usedStageBones.Add(m.Bone);
        foreach (var n in plan.Nodes)
            foreach (var list in n.Facing.Values)
                foreach (var f in list)
                    if (!string.IsNullOrEmpty(f.Bone)) usedStageBones.Add(f.Bone);

        var skinnedIndices = new HashSet<int> { 0 };
        if (sk.LODModels != null)
        {
            foreach (var lod in sk.LODModels)
            {
                if (lod.ActiveBoneIndices != null)
                    foreach (ushort bi in lod.ActiveBoneIndices) skinnedIndices.Add(bi);
                if (lod.Chunks != null)
                    foreach (var ch in lod.Chunks)
                        if (ch.BoneMap != null)
                            foreach (ushort bi in ch.BoneMap) skinnedIndices.Add(bi);
            }
        }

        // Prioritize existing Cam* bones first, then unused non-skinned Pup*/node* bones inside 0..RefSkeleton.Length-1.
        var freeSlots = Enumerable.Range(1, sk.RefSkeleton.Length - 1)
            .Where(i => !skinnedIndices.Contains(i) && !usedStageBones.Contains(sk.RefSkeleton[i].Name.Instanced))
            .OrderBy(i => sk.RefSkeleton[i].Name.Instanced.StartsWith("Cam", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(i => i)
            .ToList();

        // Group unique (pNum, oNum) wheel stagings so duplicate hubs sharing the same staging (e.g. E88 & E89) share slots.
        var uniqueHubs = new List<(NodePlan Hub, string PNum, string ONum, string PBone, string OBone)>();
        var seenPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hub in hubs)
        {
            string pBone = hub.Facing.TryGetValue("Player", out var pf) && pf.Count > 0 ? pf[^1].Bone : null;
            string oTag = plan.OwnerTag ?? plan.Actors.Keys.FirstOrDefault(k => !k.Equals("Player", StringComparison.OrdinalIgnoreCase));
            string oBone = oTag != null && hub.Facing.TryGetValue(oTag, out var of) && of.Count > 0 ? of[^1].Bone : null;
            string pNum = BoneNum(pBone), oNum = BoneNum(oBone);
            if (pNum == null || oNum == null) continue;
            if (seenPairs.Add($"{pNum}_{oNum}")) uniqueHubs.Add((hub, pNum, oNum, pBone, oBone));
        }
        if (uniqueHubs.Count == 0) return;

        // Build prioritized tag assignments round-robin across hubs: primary Player_Owner (_1 and _2) plus single-actor
        // Player_0 (_1 and _2, matching BioWare's Cam{N}_0_{I} convention) before reverse Owner_Player tags so limited
        // non-skinned bone slots cover both paired and fallback wheel lookups for every staging.
        var assignments = new List<(string Tag, NodePlan Hub, string PBone, string OBone)>();
        var wantedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Func<string, string, string>[] patterns =
        [
            (p, o) => $"Cam{p}_{o}_1",
            (p, o) => $"Cam{p}_0_1",
            (p, o) => $"Cam{p}_{o}_2",
            (p, o) => $"Cam{p}_0_2",
            (p, o) => $"Cam{o}_{p}_1",
            (p, o) => $"Cam{o}_{p}_2",
        ];
        foreach (var pat in patterns)
            foreach (var uh in uniqueHubs)
            {
                string tag = pat(uh.PNum, uh.ONum);
                if (wantedTags.Add(tag)) assignments.Add((tag, uh.Hub, uh.PBone, uh.OBone));
            }

        // Remove any repurposed original Cam* tags from camArray/stageBin so stale entries aren't left orphaned.
        var replacedOldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var placed = new List<(int BoneIdx, string Tag, NodePlan Hub)>();

        // Reserve matching bones before assigning new tags. On an already directed stage a later
        // match could otherwise reclaim a slot we just assigned to a different wheel.
        var selected = assignments.Take(freeSlots.Count).ToList();
        var reserved = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tag, _, _, _) in selected)
        {
            int idx = Array.FindIndex(sk.RefSkeleton, b => b.Name.Instanced.Equals(tag, StringComparison.OrdinalIgnoreCase));
            if (idx > 0 && freeSlots.Remove(idx)) reserved[tag] = idx;
        }
        foreach (var (tag, hub, _, _) in selected)
        {
            if (!reserved.TryGetValue(tag, out int targetIdx))
            {
                targetIdx = freeSlots[0];
                freeSlots.RemoveAt(0);
                replacedOldNames.Add(sk.RefSkeleton[targetIdx].Name.Instanced);
            }
            placed.Add((targetIdx, tag, hub));
        }
        if (placed.Count == 0) return;

        // Clean out entries whose original bones were repurposed, then write the fresh BioStageCamera entries.
        var keptPropCams = camArray.Where(c =>
        {
            string t = c.GetProp<NameProperty>("nmCameraTag")?.Value.Instanced ?? "";
            return !replacedOldNames.Contains(t) && !placed.Any(x => x.Tag.Equals(t, StringComparison.OrdinalIgnoreCase));
        }).ToList();
        camArray = new ArrayProperty<StructProperty>(keptPropCams, "m_aCameraList");
        var freshBin = BioStage.Create();
        foreach (var kv in stageBin.CameraList)
            if (!replacedOldNames.Contains(kv.Key.Instanced) && !placed.Any(x => x.Tag.Equals(kv.Key.Instanced, StringComparison.OrdinalIgnoreCase)))
                freshBin.CameraList.Add(kv.Key, kv.Value);
        stageBin = freshBin;

        foreach (var (targetIdx, tag, hub) in placed)
        {
            var shot = hub.Shots[^1];
            var camKey = shot.Keys[^1];
            Vector3 camPos = V(camKey.Pos);
            float pitch = camKey.Rot[1], yaw = camKey.Rot[2], fov = camKey.Fov;
            float focusDist = hub.Dof is { Count: > 0 } ? Math.Clamp(hub.Dof[^1].Focus, 120f, 300f) : 220f;
            float focusInner = 80f;

            Vector3 localPos = Vector3.Transform(camPos, worldToParent);
            Matrix4x4 desiredWorld = new Rotator(DegToUru(pitch), DegToUru(yaw), 0).ToRotationMatrix();
            Quaternion localRot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(desiredWorld * invParentRot));

            // UE3 splits trailing "_<n>" into FName(base, n+1) at runtime (e.g. "Cam3_2_1" -> ("Cam3_2", 2));
            // writing ("Cam3_2_1", 0) fails FName equality inside ME3's BioStage camera lookup.
            var nameRef = NameReference.FromInstancedString(tag);
            main.FindNameOrAdd(nameRef.Name);
            sk.RefSkeleton[targetIdx].Name = nameRef;
            sk.RefSkeleton[targetIdx].Position = localPos;
            sk.RefSkeleton[targetIdx].Orientation = localRot;
            sk.RefSkeleton[targetIdx].ParentIndex = 0;

            PropertyCollection MakeCamProps(bool includeTag)
            {
                var dofProps = new PropertyCollection
                {
                    new FloatProperty(focusInner, "fFocusInnerRadius"),
                    new FloatProperty(focusDist, "fFocusDistance"),
                    new BoolProperty(true, "bEnable"),
                };
                var props = new PropertyCollection
                {
                    new StructProperty("BioStageDOFData", dofProps, "tDOFData")
                };
                if (includeTag) props.Add(new NameProperty(nameRef, "nmCameraTag"));
                props.Add(new FloatProperty(fov, "fFov"));
                props.Add(new FloatProperty(10f, "fNearPlane"));
                props.Add(new FloatProperty(0f, "fHeightDelta"));
                props.Add(new FloatProperty(0f, "fPitchDelta"));
                props.Add(new FloatProperty(0f, "fYawDelta"));
                props.Add(new BoolProperty(true, "bDisableHeightAdjustment"));
                return props;
            }
            camArray.Add(new StructProperty("BioStageCamera", MakeCamProps(true)));
            stageBin.CameraList.Add(nameRef, MakeCamProps(false));
        }
        foreach (var uh in uniqueHubs)
        {
            var camKey = uh.Hub.Shots[^1].Keys[^1];
            Log($"wheel cameras for {uh.Hub.Id} ({uh.PBone}/{uh.OBone}): two-shot FOV {camKey.Fov:0.0} at ({camKey.Pos[0]:0},{camKey.Pos[1]:0},{camKey.Pos[2]:0})");
        }

        // Reparent any children of repurposed bones cleanly to root (0), keeping RefSkeleton.Length & LOD0 untouched.
        var repurposedIndices = placed.Select(p => p.BoneIdx).ToHashSet();
        for (int i = 0; i < sk.RefSkeleton.Length; i++)
        {
            if (i > 0 && repurposedIndices.Contains(sk.RefSkeleton[i].ParentIndex)) sk.RefSkeleton[i].ParentIndex = 0;
            sk.RefSkeleton[i].NumChildren = 0;
        }
        sk.NameIndexMap.Clear();
        for (int i = 0; i < sk.RefSkeleton.Length; i++)
        {
            int p = sk.RefSkeleton[i].ParentIndex;
            if (i > 0 && p >= 0 && p < sk.RefSkeleton.Length) sk.RefSkeleton[p].NumChildren++;
            sk.NameIndexMap[sk.RefSkeleton[i].Name] = i;
        }
        stage.WriteProperty(camArray);
        stage.WriteBinary(stageBin);
        if (arch != null && arch.FileRef == main && main.Exports.Count(e => e.Archetype == arch) == 1)
        {
            arch.WriteProperty(camArray.DeepClone());
            arch.WriteBinary(stageBin);
        }
        Log($"wrote {placed.Count} in-place static wheel cameras to {stage.ObjectName.Instanced} ({sk.RefSkeleton.Length} stage bones preserved)");
        DisableBackgroundSceneCaptures(main);
    }

    /// <summary>
    /// Guards static BioStage wheel cameras against stray active SceneCapture2DActors in co-loaded cabin mods
    /// (e.g. Project Variety's BioD_Nor_104CabinExtras SceneCapCam), whose 512x512 RTT_Global_512 leaks onto screen
    /// (0,0) in LE3 whenever a static BioStage camera activates. Safe no-op when no matching actor exists.
    /// </summary>
    void DisableBackgroundSceneCaptures(IMEPackage main)
    {
        const string comment = "LexCut: disable stray SceneCapCam during wheel cameras";
        var starts = main.Exports.Where(e => e.ClassName.EndsWith("StartConversation")
            && e.GetProperty<ObjectProperty>("Conv")?.ResolveToEntry(main)?.ObjectName.Instanced
                .Equals(plan.Conversation, StringComparison.OrdinalIgnoreCase) == true).ToList();
        int wired = 0;
        foreach (var sc in starts)
        {
            var seq = KismetHelper.GetParentSequence(sc);
            if (seq == null) continue;
            var ops = (seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects") ?? new("x"))
                .Select(o => o.ResolveToEntry(main) as ExportEntry).Where(o => o != null).ToList();
            if (ops.Any(o => o.ClassName == "SeqAct_Toggle" && o.GetProperty<ArrayProperty<StrProperty>>("m_aObjComment")?.Any(c => c.Value == comment) == true))
                continue;

            var preds = new List<(ExportEntry Op, string OutDesc)>();
            foreach (var o in ops)
            {
                var outs = o.GetProperty<ArrayProperty<StructProperty>>("OutputLinks");
                if (outs == null) continue;
                foreach (var ol in outs)
                {
                    var links = ol.GetProp<ArrayProperty<StructProperty>>("Links");
                    if (links == null || !links.Any(l => l.GetProp<ObjectProperty>("LinkedOp")?.Value == sc.UIndex)) continue;
                    string desc = ol.GetProp<StrProperty>("LinkDesc")?.Value ?? "Out";
                    preds.Add((o, desc));
                }
            }
            if (preds.Count == 0) continue;

            var toggle = SequenceObjectCreator.CreateSequenceObject(seq, "SeqAct_Toggle");
            toggle.WriteProperty(new ArrayProperty<StrProperty>([new StrProperty(comment)], "m_aObjComment"));
            var findVar = SequenceObjectCreator.CreateSequenceObject(seq, "BioSeqVar_ObjectFindByTag");
            findVar.WriteProperty(new StrProperty("SceneCapCam", "m_sObjectTagToFind"));
            KismetHelper.CreateVariableLink(toggle, "Target", findVar);
            foreach (var (pred, outDesc) in preds)
                KismetHelper.CreateOutputLink(pred, outDesc, toggle, 1); // InputLinks[1] = Turn Off
            wired++;
        }
        if (wired > 0) Log($"wired {wired} SceneCapCam Turn-Off guard(s) for {plan.Conversation}");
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
            EnsureClips();
            PrepareDerivedClips();
            if (plan.Spec?.Directions.Values.Any(d => d.Contacts?.Count > 0) == true)
            {
                var rig = new Rig(plan,pcc) { Derived = derivedAnims };
                foreach (var actor in plan.Actors.Keys)
                    foreach (var m in rig.Cast(actor)?.Meshes ?? []) _ = new Skin(rig,actor,m);
                MotionEdits.Solve(plan,rig);
                PrepareDerivedClips(contactsOnly:true);
            }
            var firstNodes = new HashSet<string>(FirstGenerated());
            bool convDirty = false;
            var entryList = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
            foreach (var np in plan.Nodes.Where(n => !n.Keep))
            {
                var interp = created.GetValueOrDefault(np.Id) ?? Interp(np.Id);
                if (interp == null) { Warn($"{np.Id}: no matinee to write into"); continue; }
                WriteNode(np, interp, firstNodes.Contains(np.Id));
                if (plan.Spec?.Directions?.TryGetValue(np.Id, out var dir) == true &&
                    (dir.Expression is { Count: > 0 } || dir.BlinkAt.HasValue || dir.FaceCurves?.Count > 0 || dir.BlinkOnGlance ||
                     np.Gaze?.Any(q=>q.EyePitch.HasValue)==true))
                    WriteExpression(np, dir, interp);
                // On dialogue-wheel hubs, set nCameraIntimacy = 2 so ME3's BioCameraBehaviorConversation selects our
                // static BioStage Cam{P}_{O}_2 two-shot camera rather than a tight single close-up on Shepard.
                if (np.IsWheelHub && np.Id[0] == 'E' && entryList != null)
                {
                    int idx = int.Parse(np.Id[1..]);
                    if (idx >= 0 && idx < entryList.Count)
                    {
                        int cur = entryList[idx].Properties.GetProp<IntProperty>("nCameraIntimacy")?.Value ?? 0;
                        if (cur != 2)
                        {
                            entryList[idx].Properties.AddOrReplaceProp(new IntProperty(2, "nCameraIntimacy"));
                            convDirty = true;
                        }
                    }
                }
                res.Nodes++;
            }
            if (convDirty) conv.Export.WriteProperties(conv.BioConvo);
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

    // FaceFX time is relative to the VO event, including when a scene has a silent lead-in.
    // Append only expression channels. Existing phonemes, blinks and eyebrow curves stay intact.
    void WriteExpression(NodePlan np, NodeDirection dir, ExportEntry interp)
    {
        var node = Node(np.Id);
        var vo = Groups(interp).SelectMany(Tracks).FirstOrDefault(t => t.ClassName == "BioEvtSysTrackVOElements");
        float start = vo?.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")?.FirstOrDefault()?.GetProp<FloatProperty>("fTime")?.Value ?? 0;
        float onset = dir.ExpressionAt;
        float end = MathF.Min(np.Length - start - 0.05f, np.SpeechEnd - start + 0.95f);
        if (dir.Expression is { Count: > 0 } && (onset < 0 || end - onset < 0.45f))
            throw new UsageException($"{np.Id}: expressionAt leaves too little time for the expression");
        float rise = MathF.Min(0.48f, (end - onset) * 0.32f);
        foreach (bool male in new[] { false, true })
        {
            string name = $"FXA_{node.LineStrRef}_{(male ? "M" : "F")}";
            if (conv.GetFaceFX(node.IsReply ? -2 : node.SpeakerIndex, male) is not ExportEntry fx || fx.FileRef != pcc)
            {
                Warn($"{np.Id}: no local FaceFX set for {name}");
                continue;
            }
            var set = ObjectBinary.From<FaceFXAnimSet>(fx);
            var line = set.Lines.FirstOrDefault(l => l.NameAsString.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (line == null) { Warn($"{np.Id}: no FaceFX line {name}"); continue; }
            var curves = new Dictionary<string,List<FaceKey>>(dir.FaceCurves ?? [], StringComparer.OrdinalIgnoreCase);
            if (np.Gaze?.Any(q=>q.EyePitch.HasValue)==true)
            {
                var points=new List<FaceKey> { new() };
                foreach (var q in np.Gaze.Where(q=>q.EyePitch.HasValue))
                {
                    float pitchStart=Math.Max(0,q.T-start);
                    float finish=pitchStart+Math.Max(.03f,q.Ease);
                    if (pitchStart<points[^1].T || finish>=np.Length-start)
                        throw new UsageException($"{np.Id}: eyePitch cues overlap or fall outside VO");
                    if (pitchStart>points[^1].T) points.Add(new() { T=pitchStart,Value=points[^1].Value });
                    points.Add(new() { T=finish,Value=q.EyePitch.Value });
                }
                if (points[^1].Value!=0) points.Add(new() { T=Math.Min(np.Length-start,points[^1].T+.25f),Value=0 });
                curves.Add("Gaze_Eye_Pitch",points);
            }
            if (dir.BlinkOnGlance && dir.BlinkAt == null && !curves.ContainsKey("Blink"))
            {
                var points = new List<FaceKey>();
                foreach (var q in np.Gaze?.Where(x => x.Actor == np.Speaker) ?? [])
                {
                    float t = q.T - start - .05f;
                    if (t < 0 || t + .25f > np.Length - start || points.Count > 0 && t < points[^1].T + .65f) continue;
                    points.AddRange([new() { T = t }, new() { T = t+.075f, Value = 1 }, new() { T = t+.11f, Value = .96f }, new() { T = t+.25f }]);
                }
                if (points.Count > 0 && !line.AnimationNames.Any(i => set.Names[i] == "Blink")) curves.Add("Blink",points);
            }
            foreach (var (channel, points) in curves)
            {
                int index = set.Names.FindIndex(s => s.Equals(channel, StringComparison.OrdinalIgnoreCase));
                if (index < 0 || !(channel.StartsWith("E_",StringComparison.OrdinalIgnoreCase) ||
                    channel is "Blink" or "Gaze_Eye_Pitch" or "Gaze_Eye_Yaw" or "Eye_Pitch" or "Eye_Yaw" or "Eyebrow_Raise") ||
                    points.Count < 2 || points.Any(k => k.T < 0 || k.T > np.Length-start || Math.Abs(k.Value) > 1) ||
                    points.Zip(points.Skip(1)).Any(pair => pair.First.T >= pair.Second.T))
                    throw new UsageException($"{np.Id}: invalid or unavailable FaceFX curve {channel} on {name}");
                int old = line.AnimationNames.IndexOf(index);
                if (old >= 0)
                {
                    line.Points.RemoveRange(line.NumKeys.Take(old).Sum(), line.NumKeys[old]);
                    line.AnimationNames.RemoveAt(old);
                    line.NumKeys.RemoveAt(old);
                }
                line.AnimationNames.Add(index);
                line.NumKeys.Add(points.Count);
                foreach (var k in points) line.Points.Add(new FaceFXControlPoint { time = k.T, weight = k.Value });
            }
            if (dir.BlinkAt is float blink)
            {
                int idx = set.Names.FindIndex(s => s.Equals("Blink", StringComparison.OrdinalIgnoreCase));
                float openAt = dir.BlinkUntil ?? blink + 0.11f;
                if (idx < 0 || blink < 0 || openAt < blink + 0.11f || openAt + 0.15f > np.Length - start)
                    throw new UsageException($"{np.Id}: missing Blink channel or invalid blink time on {name}");
                if (!line.AnimationNames.Contains(idx))
                {
                    line.AnimationNames.Add(idx);
                    line.NumKeys.Add(4);
                    line.Points.Add(new FaceFXControlPoint { time = blink });
                    line.Points.Add(new FaceFXControlPoint { time = blink + 0.075f, weight = 1 });
                    line.Points.Add(new FaceFXControlPoint { time = openAt, weight = 0.96f });
                    line.Points.Add(new FaceFXControlPoint { time = openAt + 0.15f });
                }
            }
            foreach (var (channel, weight) in dir.Expression ?? [])
            {
                int idx = set.Names.FindIndex(s => s.Equals(channel, StringComparison.OrdinalIgnoreCase));
                if (!channel.StartsWith("E_", StringComparison.OrdinalIgnoreCase) || idx < 0 || weight is <= 0 or > 1)
                    throw new UsageException($"{np.Id}: use an existing E_ expression in {fx.ObjectName} with weight (0, 1], got {channel} at {weight}");
                if (line.AnimationNames.Contains(idx)) { Warn($"{name}: keeping existing {channel}"); continue; }
                line.AnimationNames.Add(idx);
                line.NumKeys.Add(4);
                line.Points.Add(new FaceFXControlPoint { time = onset });
                line.Points.Add(new FaceFXControlPoint { time = onset + rise, weight = weight });
                line.Points.Add(new FaceFXControlPoint { time = end - rise, weight = weight * 0.83f });
                line.Points.Add(new FaceFXControlPoint { time = end });
            }
            fx.WriteBinary(set);
        }
    }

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
                // Position changes (delayed follow-walks) and mocap 180-turn keys step atomically with CIM_Constant
                // so the root-motion clip itself performs the travel/rotation; plain in-place turns use smooth
                // CIM_CurveAutoClamped ease-in/ease-out so actors never jerk or jitter when turning to face each other.
                var turnTimes = np.Gestures.TryGetValue(actor, out var gpTurn)
                    ? gpTurn.Keys.Where(g => g.Why == "turn").Select(g => g.T).ToList()
                    : [];
                var modes = ak.Select((k, i) =>
                    i < ak.Count - 1
                    && Vector3.Distance(V(ak[i].Pos), V(ak[i + 1].Pos)) < 1f
                    && MathF.Abs(MathX.Wrap(ak[i].Yaw - ak[i + 1].Yaw)) > 0.5f
                    && !turnTimes.Any(tt => MathF.Abs(tt - ak[i + 1].T) < 0.02f)
                        ? "CIM_CurveAutoClamped" : "CIM_Constant").ToList();
                tracks.Add(MakeMove(interp, ak.Select(k => (k.T, V(k.Pos), new Vector3(0, 0, k.Yaw))).ToList(), modes));
            }
            if (np.Gestures.TryGetValue(actor, out var gp))
            {
                tracks.Add(MakeGesture(interp, actor, gp));
                res.Gestures += gp.Keys.Count;
            }
            if (np.Gaze?.Any(q => q.Actor == actor) == true)
            {
                if (tLookAt == null) throw new UsageException($"{np.Id}: missing LookAt template");
                var cues = np.Gaze.Where(q => q.Actor == actor).OrderBy(q => q.T).ToList();
                if (cues[0].T > 0) cues.Insert(0,new() { Actor = actor, Target = np.LookAt.GetValueOrDefault(actor) ?? "none" });
                tracks.Add(MakeGaze(interp, FindActorName(actor), cues));
            }
            else if (tLookAt != null && np.LookAt.TryGetValue(actor, out var target))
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
        // overwrite an early director cut. Reinforce through 0.35s so the directed camera locks in cleanly.
        if (np.AfterWheel && cuts.Count > 0 && cuts[0].T <= 0.01f)
        {
            float nextCut = cuts.Count > 1 ? cuts[1].T : np.Length;
            string cam0 = cuts[0].Cam;
            if (nextCut > 0.45f) cuts.Insert(1, (0.35f, cam0));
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
            if (length > 0.45f) times.Add(0.35f);
            if (length > 0.85f) times.Add(0.70f);
        }
        else if (length > 0.20f)
        {
            times.Add(0.10f);
        }
        var props = tNearClip.GetProperties().DeepClone();
        var dTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aNearClipKeyData")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(times.Select(_ =>
        {
            var d = dTpl.DeepClone();
            d.Properties.AddOrReplaceProp(new FloatProperty(5f, "m_fValue"));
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
            p.AddOrReplaceProp(new FloatProperty(k.InterpolateSeconds, "fInterpolateSeconds"));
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
            string derived = derivedAnims.GetValueOrDefault(g);
            bool derivedOnTrans = derived != null && g.Pose && g.TransAnim != null;
            string gestureAnim = !g.Pose ? (derived ?? g.Anim) : "None";
            string transAnim = derivedOnTrans ? derived : (g.TransAnim ?? "None");
            float startOff = derived != null && (g.TrimStart > 0.05f || g.BridgeFromAnim != null) ? 0f : g.StartOffset;
            var s = gTpl.DeepClone(); var sp = s.Properties;
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? g.Set : "None", "nmPoseSet"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? (derivedOnTrans ? g.Anim : derived ?? g.Anim) : "None", "nmPoseAnim"));
            sp.AddOrReplaceProp(new NameProperty(g.Pose ? "None" : g.Set, "nmGestureSet"));
            sp.AddOrReplaceProp(new NameProperty(gestureAnim, "nmGestureAnim"));
            sp.AddOrReplaceProp(new NameProperty(g.TransSet ?? "None", "nmTransitionSet"));
            sp.AddOrReplaceProp(new NameProperty(transAnim, "nmTransitionAnim"));
            sp.AddOrReplaceProp(new FloatProperty(g.Rate, "fPlayRate"));
            sp.AddOrReplaceProp(new FloatProperty(startOff, "fStartOffset"));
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
        props.AddOrReplaceProp(new NameProperty(derivedStartPoses.GetValueOrDefault(gp) ?? gp.StartPoseAnim ?? "None", "nmStartingPoseAnim"));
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

            var member = plan.Spec.Cast.GetValueOrDefault(actorKey)
                ?? (actorKey == plan.OwnerTag ? plan.Spec.Cast.GetValueOrDefault("Owner") : null);
            if (member?.KeyLight is float keyMin)
                BoostScale(k.Properties, "KeyLight_Scale_Red", "KeyLight_Scale_Green", "KeyLight_Scale_Blue", keyMin);
            if (member?.FillLight is float fillMin)
                BoostScale(k.Properties, "FillLight_Scale_Red", "FillLight_Scale_Green", "FillLight_Scale_Blue", fillMin);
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

    ExportEntry MakeGaze(ExportEntry parent, string actor, List<GazeCue> cues)
    {
        var props = tLookAt.GetProperties().DeepClone();
        var template = props.GetProp<ArrayProperty<StructProperty>>("m_aLookAtKeys")[0];
        var times = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        var keys = cues.Select(q => {
            var key = template.DeepClone();
            key.Properties.AddOrReplaceProp(new NameProperty(q.Target == "none" ? "None" : FindActorName(q.Target), "nmFindActor"));
            key.Properties.AddOrReplaceProp(new BoolProperty(q.Target != "none", "bEnabled"));
            key.Properties.AddOrReplaceProp(new BoolProperty(q.Ease <= 0, "bInstantTransition"));
            key.Properties.AddOrReplaceProp(new BoolProperty(false, "bLockedToTarget"));
            return key;
        }).ToList();
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys,"m_aLookAtKeys"));
        props.AddOrReplaceProp(TrackKeys(times,"LookAt",cues.Select(q => q.T)));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty($"Look At -- {actor}", "TrackTitle"));
        return CloneWith(tLookAt,parent,props);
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
            .SelectMany(g => g.Keys.Select(k => (k.Set, k.Anim))
                .Concat(g.Keys.Where(k => k.TransSet != null).Select(k => (Set: k.TransSet, Anim: k.TransAnim)))
                .Concat(g.Keys.Where(k => k.BridgeFromSet != null && k.BridgeFromAnim != null).Select(k => (Set: k.BridgeFromSet, Anim: k.BridgeFromAnim)))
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
        if (!seqs.Any(o => o.Value == clip.UIndex))
        {
            seqs.Add(new ObjectProperty(clip));
            dyn.WriteProperty(seqs);
            res.ClipsListed++;
            Log($"clip {set}.{anim} {(import ? "imported" : "listed")}");
        }
    }

    /// <summary>
    /// Synthesizes derived AnimSequence exports for GestureKeys that request pose bridging (e.g. hold_hands -> kiss
    /// without dropping hands), exact start-trimming (including Pose=true TransAnims where LE3 ignores fStartOffset),
    /// forward Root.X reach envelopes (for close contact beyond pawn collision radius), or shoulder elevation tuning.
    /// </summary>
    void PrepareDerivedClips(bool contactsOnly = false)
    {
        var keys = plan.Nodes.Where(n => !n.Keep).SelectMany(n => n.Gestures.Values).SelectMany(g => g.Keys)
            .Where(k => !contactsOnly || k.Adjustments?.Count > 0)
            .Where(k => k.Stride != null || k.Adjustments?.Count > 0 || k.BridgeFromAnim != null || k.TrimStart > 0.05f || k.KissReachCm > 0 || k.EyeScale != 1f
                || k.CheekOutCm > 0 || k.CheekDropCm > 0 || MathF.Abs(k.RootForwardCm) > 0.1f || k.ShoulderScale > 0.01f
                || MathF.Abs(k.HeadLeanDeg) > 0.5f || k.TargetLengthSec > 0.1f || MathF.Abs(k.TurnAlignDeg) > 1f)
            .ToList();
        var slowPoses = plan.Nodes.Where(n => !n.Keep).SelectMany(n => n.Gestures.Values)
            .Where(g => !string.IsNullOrEmpty(g.StartPoseSet) && !string.IsNullOrEmpty(g.StartPoseAnim) && g.StartPoseRate is > 0.2f and < 0.98f)
            .ToList();
        if (keys.Count == 0 && slowPoses.Count == 0) return;

        var seqExp = conv.Sequence as ExportEntry;
        var built = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        ExportEntry FindAnimInPcc(string set, string anim, bool importIfMissing = false)
        {
            string objName = Clips.ObjectName(set, anim);
            var dyn = pcc.Exports.FirstOrDefault(e => e.ClassName == "BioDynamicAnimSet"
                && (seqExp == null || e.Parent == seqExp)
                && e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced.Equals(set, StringComparison.OrdinalIgnoreCase) == true);
            if (dyn != null)
            {
                foreach (var o in dyn.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") ?? new("x"))
                    if (o.ResolveToEntry(pcc) is ExportEntry exp
                        && (exp.ObjectName.Instanced.Equals(objName, StringComparison.OrdinalIgnoreCase)
                            || exp.GetProperty<NameProperty>("SequenceName")?.Value.Instanced.Equals(anim, StringComparison.OrdinalIgnoreCase) == true))
                        return exp;
            }
            var local = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence"
                && (e.ObjectName.Instanced.Equals(objName, StringComparison.OrdinalIgnoreCase)
                    || e.GetProperty<NameProperty>("SequenceName")?.Value.Instanced.Equals(anim, StringComparison.OrdinalIgnoreCase) == true));
            if (local != null || !importIfMissing) return local;

            // Source clip may be an ImportEntry (e.g. HMM_DL_StandingDefault.DL_Idle from BIOG_HMM_DL_A); import a
            // local export copy from the game files so we can clone and derive from it cleanly.
            try
            {
                var (src, owner) = Clips.Find(pcc, set, anim);
                try
                {
                    if (owner == null) return src;
                    var parent = EnsurePackagePath(src.ParentInstancedFullPath);
                    EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, src, pcc, parent, true, new RelinkerOptionsPackage(), out IEntry imported);
                    return imported as ExportEntry;
                }
                finally { owner?.Dispose(); }
            }
            catch { return null; }
        }

        // Synthesize calm, slower-paced looping standing idle StartPoses (stretching SequenceLength cleanly).
        foreach (var gp in slowPoses)
        {
            int pct = Math.Clamp((int)MathF.Round(gp.StartPoseRate * 100), 30, 95);
            string derivedAnim = $"{gp.StartPoseAnim}_LC_Sp{pct}";
            string cacheKey = $"{gp.StartPoseSet}.{derivedAnim}";
            if (built.TryGetValue(cacheKey, out var existing)) { derivedStartPoses[gp] = existing; continue; }
            if (FindAnimInPcc(gp.StartPoseSet, derivedAnim) is { } alreadySlow)
            {
                AddClipToSet(gp.StartPoseSet, derivedAnim, alreadySlow, import: false);
                built[cacheKey] = derivedAnim;
                derivedStartPoses[gp] = derivedAnim;
                continue;
            }

            var srcExp = FindAnimInPcc(gp.StartPoseSet, gp.StartPoseAnim, importIfMissing: true);
            if (srcExp == null) continue;
            try
            {
                var cloned = EntryCloner.CloneEntry(srcExp);
                cloned.ObjectName = new NameReference($"{gp.StartPoseSet}_{derivedAnim}", 0);
                var seq = ObjectBinary.From<AnimSequence>(cloned);
                seq.DecompressAnimationData();
                if (seq.NumFrames < 2 || seq.SequenceLength <= 0.05f) { trash.Add(cloned); continue; }
                seq.SequenceLength = MathF.Round(seq.SequenceLength / (pct / 100f), 4);
                seq.Name = new NameReference(derivedAnim, 0);
                seq.CompressedAnimationData = [];
                var newProps = seq.CompressAnimationDataAndUpdateProperties();
                cloned.WritePropertiesAndBinary(newProps, seq);
                AddClipToSet(gp.StartPoseSet, derivedAnim, cloned, import: false);
                built[cacheKey] = derivedAnim;
                derivedStartPoses[gp] = derivedAnim;
                Log($"derived slow idle {gp.StartPoseSet}.{derivedAnim} ({seq.NumFrames}f, {seq.SequenceLength:0.00}s, {pct}%)");
            }
            catch (Exception e)
            {
                Warn($"derived slow idle {gp.StartPoseSet}.{derivedAnim}: {e.Message}");
            }
        }

        foreach (var k in keys)
        {
            bool onTrans = k.Pose && !string.IsNullOrEmpty(k.TransSet) && !string.IsNullOrEmpty(k.TransAnim);
            string set = onTrans ? k.TransSet : k.Set;
            string anim = onTrans ? k.TransAnim : k.Anim;
            if (string.IsNullOrEmpty(set) || string.IsNullOrEmpty(anim)) continue;

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(k.BridgeFromAnim)) parts.Add($"Br{Math.Clamp((int)MathF.Round((k.BridgeDuration > 0 ? k.BridgeDuration : 0.60f) * 100), 10, 999)}");
            if (k.BridgeFromTime is float phase) parts.Add($"At{MathF.Round(phase * 100)}_V{MathF.Round(k.Rate * 100)}");
            if (k.KissReachCm > 0) parts.Add($"Kr{(int)MathF.Round(k.KissReachCm * 1000)}");
            if (k.TrimStart > 0.05f) parts.Add($"T{(int)MathF.Round(k.TrimStart * 100)}");
            if (MathF.Abs(k.RootForwardCm) > 0.1f) parts.Add($"R{(int)MathF.Round(k.RootForwardCm * 10)}");
            if (k.ShoulderScale > 0.01f) parts.Add($"S{(int)MathF.Round(k.ShoulderScale * 100)}");
            if (k.CheekOutCm > 0) parts.Add($"Co{(int)MathF.Round(k.CheekOutCm * 100)}");
            if (k.CheekDropCm > 0) parts.Add($"Cd{(int)MathF.Round(k.CheekDropCm * 100)}");
            if (k.EyeScale != 1f) parts.Add($"Eye{(int)MathF.Round(k.EyeScale * 1000)}");
            if (MathF.Abs(k.HeadLeanDeg) > 0.5f) parts.Add($"HL{(int)MathF.Round(k.HeadLeanDeg)}");
            if (k.TargetLengthSec > 0.1f) parts.Add($"L{(int)MathF.Round(k.TargetLengthSec * 100)}");
            if (MathF.Abs(k.TurnAlignDeg) > 1f) parts.Add($"TA{(int)MathF.Round(k.TurnAlignDeg)}");
            if (k.Stride != null || k.Adjustments?.Count > 0)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(Json.Write(new { k.Stride, k.Adjustments, k.StartOffset },false));
                parts.Add("M"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..16]);
            }
            string suffix = string.Join("_", parts);
            string derivedAnim = $"{anim}_LC_{suffix}";
            string cacheKey = $"{set}.{derivedAnim}";
            if (built.TryGetValue(cacheKey, out var existing)) { derivedAnims[k] = existing; continue; }
            if (FindAnimInPcc(set, derivedAnim) is { } alreadyDerived)
            {
                AddClipToSet(set, derivedAnim, alreadyDerived, import: false);
                built[cacheKey] = derivedAnim;
                derivedAnims[k] = derivedAnim;
                continue;
            }

            var srcExp = FindAnimInPcc(set, anim, importIfMissing: true);
            if (srcExp == null) { Warn($"derived clip {set}.{derivedAnim}: source {set}.{anim} not found in package"); continue; }

            AnimSequence fromSeq = null;
            if (!string.IsNullOrEmpty(k.BridgeFromSet) && !string.IsNullOrEmpty(k.BridgeFromAnim))
            {
                var fromExp = FindAnimInPcc(k.BridgeFromSet, k.BridgeFromAnim, importIfMissing: true);
                if (fromExp != null)
                {
                    fromSeq = ObjectBinary.From<AnimSequence>(fromExp);
                    fromSeq.DecompressAnimationData();
                }
                else Warn($"derived clip {set}.{derivedAnim}: bridge source {k.BridgeFromSet}.{k.BridgeFromAnim} not found");
            }

            try
            {
                var cloned = EntryCloner.CloneEntry(srcExp);
                cloned.ObjectName = new NameReference($"{set}_{derivedAnim}", 0);
                var seq = ObjectBinary.From<AnimSequence>(cloned);
                seq.DecompressAnimationData();
                int nFrames = seq.NumFrames;
                if (k.TargetLengthSec > 0.1f) seq.SequenceLength = k.TargetLengthSec;
                float seqLen = seq.SequenceLength;
                if (nFrames < 2 || seqLen <= 0.01f) { trash.Add(cloned); continue; }

                // 1. Optional smooth forward Root.X reach envelope (bell curve over [0.12..0.34] -> [0.34..0.70] -> [0.70..0.92]).
                if (MathF.Abs(k.RootForwardCm) > 0.1f)
                {
                    int rIdx = seq.Bones.FindIndex(b => b.Equals("Root", StringComparison.OrdinalIgnoreCase));
                    if (rIdx >= 0 && rIdx < seq.RawAnimationData.Count)
                    {
                        var rt = seq.RawAnimationData[rIdx];
                        if (rt.Positions.Count == 1)
                            rt.Positions = Enumerable.Repeat(rt.Positions[0], nFrames).ToList();
                        if (rt.Positions.Count >= nFrames)
                        {
                            float baseX = rt.Positions[0].X;
                            for (int f = 0; f < nFrames; f++)
                            {
                                float u = f / (float)(nFrames - 1);
                                float env = SmoothBell(u, 0.12f, 0.34f, 0.70f, 0.92f);
                                if (env <= 0f) continue;
                                var pos = rt.Positions[f];
                                // When reaching forward (+), also cancel any backward Root.X drift in the source mocap.
                                float pullback = k.RootForwardCm > 0 ? MathF.Max(0f, baseX - pos.X) : 0f;
                                pos.X += (k.RootForwardCm + pullback) * env;
                                rt.Positions[f] = pos;
                            }
                        }
                    }
                }

                // 2. Optional shoulder elevation attenuation relative to neutral frame 0 (lowers high arm reaches cleanly).
                if (k.ShoulderScale > 0.01f && k.ShoulderScale < 0.999f)
                {
                    foreach (var boneName in new[] { "LeftShoulder", "RightShoulder" })
                    {
                        int bi = seq.Bones.FindIndex(b => b.Equals(boneName, StringComparison.OrdinalIgnoreCase));
                        if (bi < 0 || bi >= seq.RawAnimationData.Count) continue;
                        var tr = seq.RawAnimationData[bi];
                        if (tr.Rotations.Count < 2) continue;
                        var q0 = tr.Rotations[0];
                        for (int f = 1; f < tr.Rotations.Count; f++)
                            tr.Rotations[f] = Quaternion.Normalize(Quaternion.Slerp(q0, tr.Rotations[f], k.ShoulderScale));
                    }
                }

                // 2b. Optional smooth head/neck cheek-lean envelope (+deg around local +X tilts right cheek into palm).
                if (MathF.Abs(k.HeadLeanDeg) > 0.5f)
                {
                    foreach (var (boneName, share) in new[] { ("Head", 1.0f), ("Neck", 0.35f) })
                    {
                        int bi = seq.Bones.FindIndex(b => b.Equals(boneName, StringComparison.OrdinalIgnoreCase));
                        if (bi < 0 || bi >= seq.RawAnimationData.Count) continue;
                        var tr = seq.RawAnimationData[bi];
                        if (tr.Rotations.Count == 1)
                            tr.Rotations = Enumerable.Repeat(tr.Rotations[0], nFrames).ToList();
                        if (tr.Rotations.Count < nFrames) continue;
                        for (int f = 0; f < nFrames; f++)
                        {
                            float u = f / (float)(nFrames - 1);
                            float env = SmoothBell(u, 0.16f, 0.36f, 0.72f, 0.92f);
                            if (env <= 0f) continue;
                            float rad = k.HeadLeanDeg * share * env * MathX.Rad;
                            var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, rad);
                            tr.Rotations[f] = Quaternion.Normalize(Quaternion.Multiply(tilt, tr.Rotations[f]));
                        }
                    }
                }

                // 2c. Optional Root yaw retargeting for mocap turn clips (e.g. DL_Turn90L/R_Enter -> toStandingDefault):
                // remaps the clip's natural mocap yaw progression to start at TurnAlignDeg (matching the walk's arrival
                // facing with zero snap) and land cleanly at 0 deg (matching DL_Idle on FinalYaw).
                if (MathF.Abs(k.TurnAlignDeg) > 1f)
                {
                    int rIdx = seq.Bones.FindIndex(b => b.Equals("Root", StringComparison.OrdinalIgnoreCase));
                    if (rIdx >= 0 && rIdx < seq.RawAnimationData.Count)
                    {
                        var rt = seq.RawAnimationData[rIdx];
                        if (rt.Rotations.Count == 1) rt.Rotations = Enumerable.Repeat(rt.Rotations[0], nFrames).ToList();
                        if (rt.Positions.Count == 1) rt.Positions = Enumerable.Repeat(rt.Positions[0], nFrames).ToList();
                        if (rt.Rotations.Count >= nFrames)
                        {
                            static float UnrealYawOf(Quaternion q) =>
                                MathX.Wrap(-MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.Y * q.Y + q.Z * q.Z)) * MathX.Deg);

                            float rawYaw0 = UnrealYawOf(rt.Rotations[0]);
                            float rawYawEnd = UnrealYawOf(rt.Rotations[nFrames - 1]);
                            float rawSpan = MathX.Wrap(rawYawEnd - rawYaw0);
                            for (int f = 0; f < nFrames; f++)
                            {
                                float rawYaw = UnrealYawOf(rt.Rotations[f]);
                                float p = MathF.Abs(rawSpan) > 5f
                                    ? Math.Clamp(MathX.Wrap(rawYaw - rawYaw0) / rawSpan, 0f, 1f)
                                    : f / (float)(nFrames - 1);
                                float wantYaw = k.TurnAlignDeg * (1f - p);
                                float dYaw = MathX.Wrap(wantYaw - rawYaw);
                                // UE3 bone quaternions are right-handed relative to Unreal +Yaw (CW), so +dYaw rotates by -dYaw around +Z.
                                var qDelta = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -dYaw * MathX.Rad);
                                rt.Rotations[f] = Quaternion.Normalize(Quaternion.Multiply(qDelta, rt.Rotations[f]));
                                if (f < rt.Positions.Count)
                                {
                                    var pos = rt.Positions[f];
                                    var rotXY = MathX.Local(new Vector3(pos.X, pos.Y, 0), dYaw);
                                    rt.Positions[f] = new Vector3(rotXY.X, rotXY.Y, pos.Z);
                                }
                            }
                        }
                    }
                }

                if (k.KissReachCm > 0) ContactSolver.ApplyKissReach(seq, k.KissReachCm);
                if (k.CheekOutCm > 0 || k.CheekDropCm > 0)
                    ContactSolver.AdjustCheekHand(seq, k.CheekOutCm, k.CheekDropCm);
                if (k.EyeScale != 1f)
                {
                    // HMM dialogue gestures have an absolute eye pose even on frame zero.
                    // Use the neutral human eye rotation and leave the eyelid tracks alone.
                    var bones = Clips.ResolveBones(srcExp, seq);
                    var rest = new Quaternion(0.5f, -0.5f, -0.5f, 0.5f);
                    foreach (string name in new[] { "Eye_Left", "Eye_Right" })
                    {
                        int index = bones.FindIndex(b => b.Equals(name, StringComparison.OrdinalIgnoreCase));
                        if (index < 0) throw new InvalidDataException($"Missing {name} on {anim}");
                        var rotations = seq.RawAnimationData[index].Rotations;
                        for (int f = 0; f < rotations.Count; f++)
                            rotations[f] = Quaternion.Normalize(Quaternion.Slerp(rest, rotations[f], k.EyeScale));
                    }
                }

                // 3. Optional pose bridge and start trim. Sample the outgoing loop at its normal
                // speed even if the incoming clip is slowed down. Both actors use the same clock.
                int startFrame = k.TrimStart > 0.05f ? Math.Clamp((int)MathF.Round(k.TrimStart / seqLen * (nFrames - 1)), 0, nFrames - 2) : 0;
                if (fromSeq != null || startFrame > 0)
                {
                    int newFrames = nFrames - startFrame;
                    float fps = (nFrames - 1) / seqLen;
                    float bridgeDur = k.BridgeDuration > 0.05f ? k.BridgeDuration : 0.60f;
                    int bridgeFrames = fromSeq != null ? Math.Clamp(1 + (int)MathF.Round(bridgeDur * fps), 2, newFrames) : 0;
                    (int a, int b, float t) Outgoing(int i, int count)
                    {
                        if (count <= 1 || k.BridgeFromTime == null || fromSeq.SequenceLength <= 0) return (0, 0, 0f);
                        float seconds = k.BridgeFromTime.Value + i / (fps * k.Rate);
                        float frame = seconds % fromSeq.SequenceLength / fromSeq.SequenceLength * (count - 1);
                        return ((int)frame, Math.Min((int)frame + 1, count - 1), frame - (int)frame);
                    }
                    var fromBoneMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    if (fromSeq != null)
                        for (int i = 0; i < fromSeq.Bones.Count; i++) fromBoneMap[fromSeq.Bones[i]] = i;

                    for (int bi = 0; bi < seq.RawAnimationData.Count; bi++)
                    {
                        var tr = seq.RawAnimationData[bi];
                        AnimTrack ftr = (fromSeq != null && bi < seq.Bones.Count && fromBoneMap.TryGetValue(seq.Bones[bi], out int fbi) && fbi < fromSeq.RawAnimationData.Count)
                            ? fromSeq.RawAnimationData[fbi] : null;

                        if (tr.Positions.Count > 0)
                        {
                            bool canBridgePos = ftr != null && ftr.Positions.Count > 0 && bridgeFrames > 0;
                            if (tr.Positions.Count == 1 && (!canBridgePos || (ftr.Positions.Count == 1 && Vector3.Distance(ftr.Positions[0], tr.Positions[0]) < 0.01f)))
                            {
                                // Keep single constant position key untouched.
                            }
                            else
                            {
                                var np = new List<Vector3>(newFrames);
                                for (int i = 0; i < newFrames; i++)
                                {
                                    Vector3 toP = tr.Positions[Math.Min(startFrame + i, tr.Positions.Count - 1)];
                                    if (canBridgePos && i < bridgeFrames)
                                    {
                                        float u = i / (float)(bridgeFrames - 1);
                                        float a = u * u * (3f - 2f * u);
                                        var (lo, hi, t) = Outgoing(i, ftr.Positions.Count);
                                        var from = Vector3.Lerp(ftr.Positions[lo], ftr.Positions[hi], t);
                                        toP = Vector3.Lerp(from, toP, a);
                                    }
                                    np.Add(toP);
                                }
                                tr.Positions = np;
                            }
                        }

                        if (tr.Rotations.Count > 0)
                        {
                            bool canBridgeRot = ftr != null && ftr.Rotations.Count > 0 && bridgeFrames > 0;
                            if (tr.Rotations.Count == 1 && (!canBridgeRot || (ftr.Rotations.Count == 1 && MathF.Abs(Quaternion.Dot(ftr.Rotations[0], tr.Rotations[0])) > 0.9999f)))
                            {
                                // Keep single constant rotation key untouched.
                            }
                            else
                            {
                                var nr = new List<Quaternion>(newFrames);
                                for (int i = 0; i < newFrames; i++)
                                {
                                    Quaternion toR = tr.Rotations[Math.Min(startFrame + i, tr.Rotations.Count - 1)];
                                    if (canBridgeRot && i < bridgeFrames)
                                    {
                                        float u = i / (float)(bridgeFrames - 1);
                                        float a = u * u * (3f - 2f * u);
                                        var (lo, hi, t) = Outgoing(i, ftr.Rotations.Count);
                                        var from = Quaternion.Slerp(ftr.Rotations[lo], ftr.Rotations[hi], t);
                                        toR = Quaternion.Normalize(Quaternion.Slerp(from, toR, a));
                                    }
                                    nr.Add(toR);
                                }
                                tr.Rotations = nr;
                            }
                        }
                    }

                    seq.NumFrames = newFrames;
                    seq.SequenceLength = MathF.Round((newFrames - 1) / fps, 4);
                }

                seq.Name = new NameReference(derivedAnim, 0);
                if (k.Stride != null || k.Adjustments?.Count > 0)
                {
                    seq.Bones = Clips.ResolveBones(srcExp,seq);
                    MotionEdits.Apply(seq,k);
                }
                // Clear compressed buffer so CompressAnimationDataAndUpdateProperties encodes our edited RawAnimationData.
                seq.CompressedAnimationData = [];
                var newProps = seq.CompressAnimationDataAndUpdateProperties();
                cloned.WritePropertiesAndBinary(newProps, seq);
                AddClipToSet(set, derivedAnim, cloned, import: false);
                built[cacheKey] = derivedAnim;
                derivedAnims[k] = derivedAnim;
                Log($"derived clip {set}.{derivedAnim} ({seq.NumFrames}f, {seq.SequenceLength:0.00}s)");
            }
            catch (Exception e)
            {
                if (k.Stride != null || k.Adjustments?.Count > 0) throw;
                Warn($"derived clip {set}.{derivedAnim}: {e.Message}");
            }
        }

        static float SmoothBell(float u, float t0, float t1, float t2, float t3)
        {
            if (u <= t0 || u >= t3) return 0f;
            if (u < t1) { float x = (u - t0) / (t1 - t0); return x * x * (3f - 2f * x); }
            if (u <= t2) return 1f;
            float y = (t3 - u) / (t3 - t2);
            return y * y * (3f - 2f * y);
        }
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
