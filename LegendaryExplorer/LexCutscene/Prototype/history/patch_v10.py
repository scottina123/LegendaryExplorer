p = 'Director.cs'
s = open(p, encoding='utf-8').read()

def rep(o, n):
    global s
    if o not in s:
        raise SystemExit('missing: ' + o[:90])
    s = s.replace(o, n)

# 1. Empty wheel entries (no ExportID, no matinee) get their own matinee. Every reply that followed one lost its actors.
rep('''        var directed = order.Where(o => o.Interp != null && o.Length > 0.05f).ToList();''',
'''        FillEmptyEntries(pcc, conv, starts, order);
        var directed = order.Where(o => o.Interp != null && o.Length > 0.05f).ToList();''')

rep('''    static void RemovePlayerHides(''', '''    static readonly List<IEntry> ExtraTrash = new();
    const float EmptyEntryLength = 3f;

    /// <summary>
    /// The hack's wheel entries (E88-E92) have no ExportID, so no matinee runs while the wheel is up and the reply after
    /// each one played without its actors. BioWare always gives these nodes a matinee: clone a directed entry's
    /// event -> SeqAct_Interp -> InterpData -> EndCurrentConvNode chain under a new node ID, strip its line, and let the
    /// director block and shoot it like any other node.
    /// </summary>
    static void FillEmptyEntries(IMEPackage pcc, ConversationExtended conv, Dictionary<int, ExportEntry> starts, List<NodeInfo> order)
    {
        var empties = order.Where(o => o.Interp == null && o.Id[0] == 'E' && o.Id != "E0").ToList();
        if (empties.Count == 0) return;
        var tpl = order.First(o => o.Interp != null && o.Id[0] == 'E' && o.Id != "E0" && o.Length > 1);
        var tplEvent = starts[tpl.Node.NodeProp.GetProp<IntProperty>("nExportID").Value];
        ExportEntry Next(ExportEntry op) => (ExportEntry)op.GetProperty<ArrayProperty<StructProperty>>("OutputLinks")
            .SelectMany(o => o.GetProp<ArrayProperty<StructProperty>>("Links")).First().GetProp<ObjectProperty>("LinkedOp").ResolveToEntry(pcc);
        var tplInterp = Next(tplEvent);
        var tplEnd = Next(tplInterp);
        var seq = (ExportEntry)conv.Sequence;
        var objs = seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
        int nextId = Math.Max(177, starts.Keys.Where(k => k < 100000).Max() + 1);
        var entries = conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
        void Relink(ExportEntry e, string arrayName, string innerName, string propName, IEntry from, IEntry to)
        {
            var props = e.GetProperties();
            foreach (var link in props.GetProp<ArrayProperty<StructProperty>>(arrayName) ?? new ArrayProperty<StructProperty>("x"))
            {
                if (innerName == null) continue;
                var inner = link.GetProp<ArrayProperty<StructProperty>>(innerName);
                if (inner != null)
                    foreach (var l in inner) if (l.GetProp<ObjectProperty>(propName) is { } op && op.Value == from.UIndex) op.Value = to.UIndex;
                var vars = link.GetProp<ArrayProperty<ObjectProperty>>(innerName);
                if (vars != null)
                    foreach (var v in vars) if (v.Value == from.UIndex) v.Value = to.UIndex;
            }
            e.WriteProperties(props);
        }
        foreach (var info in empties)
        {
            int id = nextId++;
            var ev = EntryCloner.CloneEntry(tplEvent);
            var act = EntryCloner.CloneEntry(tplInterp);
            var end = EntryCloner.CloneEntry(tplEnd);
            var data = EntryCloner.CloneTree(tplData(tpl));
            ev.WriteProperty(new IntProperty(id, "m_nNodeID"));
            Relink(ev, "OutputLinks", "Links", "LinkedOp", tplInterp, act);
            Relink(act, "OutputLinks", "Links", "LinkedOp", tplEnd, end);
            Relink(act, "VariableLinks", "LinkedVariables", null, tpl.Interp, data);
            var dp = data.GetProperties();
            dp.AddOrReplaceProp(new FloatProperty(EmptyEntryLength, "InterpLength"));
            dp.RemoveNamedProperty("m_aBioPreloadData");
            data.WriteProperties(dp);
            // The template's line must not play here: drop the cloned VO / FaceFX / functional tracks.
            var cg = Groups(data).First(g => GroupName(g) == "Conversation");
            foreach (var t in Tracks(cg)) ExtraTrash.Add(t);
            SetTracks(cg, new List<ExportEntry>());
            objs.Add(new ObjectProperty(ev)); objs.Add(new ObjectProperty(act)); objs.Add(new ObjectProperty(data)); objs.Add(new ObjectProperty(end));
            int idx = int.Parse(info.Id[1..]);
            entries[idx].Properties.AddOrReplaceProp(new IntProperty(id, "nExportID"));
            info.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(id, "nExportID"));
            starts[id] = ev;
            info.Interp = data; info.Length = EmptyEntryLength; info.VoStart = 0;
            Console.WriteLine($"{info.Id}: had no matinee; gave it node ID {id} ({ev.ObjectName.Instanced} -> {act.ObjectName.Instanced} -> {data.ObjectName.Instanced})");
        }
        seq.WriteProperty(objs);
        conv.Export.WriteProperties(conv.BioConvo);
    }
    static ExportEntry tplData(NodeInfo n) => n.Interp;

    static void RemovePlayerHides(''')

# The VariableLinks "Data" entry holds an ArrayProperty<ObjectProperty> LinkedVariables: Relink handles it via innerName.
rep('''        var trashSet = trash.Distinct().ToHashSet();''', '''        trash.AddRange(ExtraTrash);
        var trashSet = trash.Distinct().ToHashSet();''')

# 2. Empty entries hold a quiet two-shot while the wheel is up.
rep('''        if (text.Trim().StartsWith("Just the two of us.", StringComparison.Ordinal))''',
'''        if (string.IsNullOrWhiteSpace(text)) { info.Shots.Add(new Shot(0, d, info.AtAquarium ? Setup.TwoClose : Setup.Two, false, Move.Drift)); return; }
        if (text.Trim().StartsWith("Just the two of us.", StringComparison.Ordinal))''')

# 3. James comes in through the cabin door (north wall, x -175..-65) and turns right to face Shepard.
rep('''    static readonly string[] ApproachClips = ["DL_EnterWalk5p_Turn45L", "DL_EnterWalk5p_Turn90L"];
    static (RootCurve Clip, string Anim, float Offset, float Rate, float Arrive, Vector3 Start) PlanApproach(IMEPackage pcc, float L)
    {
        foreach (var anim in ApproachClips)
        {
            var c = LoadCurve(pcc, "HMM_DL_Turns", anim);
            float end = c.T[^1];
            float off = 0.3f;
            while (off < end - 1 && c.At(off).Length() > ApproachDistance) off += 0.02f;
            float rate = Math.Clamp((end - off) / Math.Max(1f, L - 0.9f), 0.8f, 1.15f);
            float arrive = (end - off) / rate;
            bool ok = true; float gap = float.MaxValue;
            for (float t = 0; t <= arrive && ok; t += 0.1f)
            {
                var v = JamesA + Local(c.At(off + t * rate), JamesYawA);
                ok = ClearCapsule(v);
                gap = MathF.Min(gap, Vector3.Distance(Flat(v), Flat(ShepA)));
            }
            var start = JamesA + Local(c.At(off), JamesYawA);
            Console.WriteLine($"E44 approach with {anim}: from {start} ({c.At(off).Length():0} cm out, clip {off:0.00}s on, rate {rate:0.00}, stops turned to Shepard at {arrive:0.0}s of {L:0.0}); path clear: {ok}; closest to Shepard {gap:0} cm");
            if (ok && gap >= 70) return (c, anim, off, rate, arrive, start);
        }
        throw new InvalidOperationException("no clear walk-in for E44");
    }''', '''    static readonly string[] ApproachClips = ["DL_EnterWalk5p_Turn90R"];
    static readonly Vector2 DoorPoint = new(-120, 3555);   // cabin door in the north wall (gap x -175..-65)
    static bool InDoorway(Vector3 p) => p.X > -175 && p.X < -65 && p.Y > 3470 && p.Y < 3650;
    static (RootCurve Clip, string Anim, float Offset, float Rate, float Arrive, Vector3 Start, float Yaw) PlanApproach(IMEPackage pcc, float L)
    {
        foreach (var anim in ApproachClips)
        {
            var c = LoadCurve(pcc, "HMM_DL_Turns", anim);
            float end = c.T[^1];
            (float Off, float Yaw, float Score) best = (0, 0, float.MaxValue);
            for (float yaw = JamesYawA - 20; yaw <= JamesYawA + 20; yaw += 1)
                for (float off = 0.8f; off < end - 1.5f; off += 0.02f)
                {
                    var start = JamesA + Local(c.At(off), yaw);
                    float score = Vector2.Distance(new Vector2(start.X, start.Y), DoorPoint) + 1.5f * MathF.Abs(yaw - JamesYawA);
                    if (score >= best.Score) continue;
                    bool ok = true;
                    for (float ct = off; ct <= end && ok; ct += 0.1f)
                    {
                        var v = JamesA + Local(c.At(ct), yaw);
                        ok = (ClearCapsule(v) || InDoorway(v)) && Vector3.Distance(Flat(v), Flat(ShepA)) >= 70;
                    }
                    if (ok) best = (off, yaw, score);
                }
            if (best.Score == float.MaxValue) continue;
            float rate = Math.Clamp((end - best.Off) / Math.Max(1f, L - 1.2f), 0.75f, 1.15f);
            float arrive = (end - best.Off) / rate;
            var s0 = JamesA + Local(c.At(best.Off), best.Yaw);
            Console.WriteLine($"E44 approach with {anim}: James starts in the doorway at {s0} ({c.At(best.Off).Length():0} cm out, clip {best.Off:0.00}s on, rate {rate:0.00}), actor yaw {best.Yaw:0} (faces Shepard at {JamesYawA}), stops turned to her at {arrive:0.0}s of {L:0.0}");
            return (c, anim, best.Off, rate, arrive, s0, best.Yaw);
        }
        throw new InvalidOperationException("no clear walk-in from the door for E44");
    }''')

rep('''            var a = PlanApproach(CurrentPcc, L);
            james.Add(0, JamesA, JamesYawA);
            james.Walk = (0, a.Rate, a.Start, JamesYawA, a.Arrive, a.Offset);''', '''            var a = PlanApproach(CurrentPcc, L);
            james.Add(0, JamesA, a.Yaw);
            if (MathF.Abs(a.Yaw - JamesYawA) > 0.5f)
            {
                // The doorway line is a few degrees off his final facing: square up to Shepard once he has stopped.
                james.Add(a.Arrive, JamesA, a.Yaw, "CIM_Linear");
                james.Add(Math.Min(a.Arrive + 0.6f, L - 0.05f), JamesA, JamesYawA);
            }
            james.Walk = (0, a.Rate, a.Start, a.Yaw, a.Arrive, a.Offset);''')
open(p, 'w', encoding='utf-8').write(s)
print('patched v10')
