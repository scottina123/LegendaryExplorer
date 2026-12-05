p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(o, n):
    global s
    if o not in s:
        raise SystemExit('missing: ' + o[:90])
    s = s.replace(o, n)

# 1. ActorPlan gets stage-node facing keys.
rep('''        public void Add(float t, Vector3 pos, float yaw, string mode = "CIM_Constant") { Keys.Add((t, pos, yaw)); Modes.Add(mode); }''',
'''        public void Add(float t, Vector3 pos, float yaw, string mode = "CIM_Constant") { Keys.Add((t, pos, yaw)); Modes.Add(mode); }
        /// <summary>SetFacing keys: pin the actor to a BioStage mark so the conversation keeps them there between nodes.</summary>
        public List<(float T, string Bone, float Yaw)> Facing = new();''')

# 2. Stage marks: bones we move onto our blocking.
rep('''    static Vector3 JamesStart, JamesA, ShepB, JamesB;''',
'''    static Vector3 JamesStart, JamesA, ShepB, JamesB;
    // Unused bones on ST_NorHen_Tali_Relationship1 moved onto our marks (E0/R0 keep using Node1/Node2/Node4).
    static readonly (string Bone, Func<Vector3> Mark)[] StageMarks = [("node6", () => ShepA), ("node5", () => JamesA), ("Node3", () => ShepB), ("node7", () => JamesB)];
    static Vector3 StageOrigin; static float StageYaw;
    static readonly Dictionary<string, float> BoneWorldYaw = new(StringComparer.OrdinalIgnoreCase);
    static string MainPackagePath;''')

# 3. Facing keys in blocking.
rep('''            james.Walk = (0, rate, w.Start, w.Yaw, arrive, w.Offset);
            shep.Add(0, ShepA, 180);''',
'''            james.Walk = (0, rate, w.Start, w.Yaw, arrive, w.Offset);
            shep.Add(0, ShepA, 180);
            shep.Facing.Add((0, "node6", 180));
            james.Facing.Add((arrive + 0.5f, "node5", 0));''')
rep('''            shep.Walk = (sStart, sRate, sw.Start, sYaw, sArrive, sOff);''',
'''            shep.Walk = (sStart, sRate, sw.Start, sYaw, sArrive, sOff);
            james.Facing.Add((jArrive + 0.6f, "node7", 270));
            shep.Facing.Add((sArrive + 0.6f, "Node3", 90));''')

# 4. Apply: write facing tracks.
rep('''            if (info.Approach)
            {
                // Turn off the look-ats E0/R0 left running''',
'''            if (info.Shep.Facing.Count > 0) playerTracks.Add(MakeFacing(tFacing, interp, "Player", info.Shep.Facing));
            if (info.James.Facing.Count > 0) ownerTracks.Add(MakeFacing(tFacing, interp, "hench_marine", info.James.Facing));
            if (info.Approach)
            {
                // Turn off the look-ats E0/R0 left running''')
rep('''        ExportEntry tLookAt = Tracks(e0Conv).First(t => t.ClassName == "BioEvtSysTrackLookAt");''',
'''        ExportEntry tLookAt = Tracks(e0Conv).First(t => t.ClassName == "BioEvtSysTrackLookAt");
        ExportEntry tFacing = Tracks(e0Conv).First(t => t.ClassName == "BioEvtSysTrackSetFacing");''')
rep('''    static ExportEntry MakeLookAtOff(''', '''    static ExportEntry MakeFacing(ExportEntry template, ExportEntry parent, string actor, List<(float T, string Bone, float Yaw)> keys)
    {
        var props = template.GetProperties().DeepClone();
        var fTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aFacingKeys")[0];
        var kTpl = props.GetProp<ArrayProperty<StructProperty>>("m_aTrackKeys")[0];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(keys.Select(k =>
        {
            var f = fTpl.DeepClone();
            f.Properties.AddOrReplaceProp(new NameProperty(k.Bone, "nmStageNode"));
            // Facing = bone yaw + fOrientation (checked against R0: Node4 -19 plus -200 faces Node2).
            f.Properties.AddOrReplaceProp(new FloatProperty(Wrap(k.Yaw - BoneWorldYaw[k.Bone]), "fOrientation"));
            f.Properties.AddOrReplaceProp(new BoolProperty(true, "bApplyOrientation"));
            return f;
        }).ToList(), "m_aFacingKeys"));
        props.AddOrReplaceProp(TrackKeys(kTpl, "Facing", keys.Select(k => k.T)));
        props.AddOrReplaceProp(new NameProperty(actor, "m_nmFindActor"));
        props.AddOrReplaceProp(new StrProperty("Pawn Facing -- " + actor, "TrackTitle"));
        return CloneWith(template, parent, props);
    }

    /// <summary>Reads the stage transform and bone yaws; with apply=true moves the mark bones onto our blocking and saves the main package.</summary>
    static void StageMarksSetup(bool apply)
    {
        using var main = MEPackageHandler.OpenMEPackage(MainPackagePath, forceLoadFromDisk: true);
        var stage = main.Exports.First(e => e.ClassName == "BioStage" && e.GetProperty<NameProperty>("Tag")?.Value.Instanced == "ST_NorHen_Tali_Relationship1" && e.InstancedFullPath.Contains("PersistentLevel"));
        StageOrigin = CommonStructs.GetVector3(stage.GetProperty<StructProperty>("location"));
        StageYaw = (stage.GetProperty<StructProperty>("Rotation")?.GetProp<IntProperty>("Yaw")?.Value ?? 0) * 360f / 65536f;
        var meshExport = main.Exports.First(e => e.ClassName == "SkeletalMesh" && e.ObjectName.Instanced == "ST_NorHen_Tali_Relationship1_mesh");
        var mesh = ObjectBinary.From<SkeletalMesh>(meshExport);
        foreach (var bone in mesh.RefSkeleton)
        {
            var q = bone.Orientation;
            BoneWorldYaw[bone.Name.Instanced] = Wrap(2 * MathF.Atan2(q.Z, q.W) * 180f / MathF.PI + StageYaw);
        }
        Console.WriteLine($"stage origin {StageOrigin} yaw {StageYaw:0.00}; Node4 yaw {BoneWorldYaw["Node4"]:0.0} (expect about -19.2), Node2 yaw {BoneWorldYaw["Node2"]:0.0} (expect about -93.4)");
        if (!apply) return;
        foreach (var (bone, mark) in StageMarks)
        {
            int i = Array.FindIndex(mesh.RefSkeleton, b => b.Name.Instanced.Equals(bone, StringComparison.OrdinalIgnoreCase));
            Vector3 world = mark();
            Vector3 d = new(world.X - StageOrigin.X, world.Y - StageOrigin.Y, 0);
            float a = -StageYaw * MathF.PI / 180;
            var local = new Vector3(d.X * MathF.Cos(a) - d.Y * MathF.Sin(a), d.X * MathF.Sin(a) + d.Y * MathF.Cos(a), mesh.RefSkeleton[i].Position.Z);
            Console.WriteLine($"  stage bone {bone}: {mesh.RefSkeleton[i].Position} -> {local} (world {world})");
            mesh.RefSkeleton[i].Position = local;
        }
        meshExport.WriteBinary(mesh);
        main.Save();
        Console.WriteLine("Saved stage marks in " + MainPackagePath);
    }

    static ExportEntry MakeLookAtOff(''')

# 5. Setup early (yaws needed for facing), apply on real runs.
rep('''        walk = WalkClip.Load(WalkAnimPackage);''', '''        walk = WalkClip.Load(WalkAnimPackage);
        MainPackagePath = args.FirstOrDefault(a => a.StartsWith("--main="))?.Substring(7)
                          ?? Path.Combine(Path.GetDirectoryName(pcc.FilePath), "BioD_Nor_143RomJames.pcc");''')
rep('''        // ---------- Flow ----------''', '''        StageMarksSetup(apply: false);

        // ---------- Flow ----------''')
rep('''        // Remove every SeqAct_ToggleHidden that targets the player in the conversation's node sequence.''',
'''        StageMarksSetup(apply: true);

        // Remove every SeqAct_ToggleHidden that targets the player in the conversation's node sequence.''')
open(p, 'w', encoding='utf-8').write(s)
print('patched v6')
