using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Dialogue;

LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default, null);
if (args[0] == "column") { Column.Run(args[1], args.Skip(2).ToArray()); return; }
if (args[0] == "meshlist") { MeshList.Run(args[1], args[2]); return; }
if (args[0] == "near") { Near.Run(args[1], float.Parse(args[2]), float.Parse(args[3]), float.Parse(args[4])); return; }
if (args[0] == "convevents") { foreach (var a in args.Skip(1)) ConvEvents.Run(a); return; }
if (args[0] == "idscan") { IdScan.Run(args[1], args.Skip(2).Select(int.Parse).ToArray()); return; }
if (args[0] == "setdetail") { SetDetail.Run(args[1], args[2]); return; }
if (args[0] == "enums") { EnumVals.Run(args.Skip(1).ToArray()); return; }
if (args[0] == "furniture") { Furniture.Run(args[1]); return; }
if (args[0] == "meshrefs") { MeshRefs.Run(args[1], args[2]); return; }
string path = args[1];
using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
var convExport = pcc.Exports.First(e => e.ClassName == "BioConversation" && e.ObjectName.Instanced == args[2]);
var conv = new ConversationExtended(convExport); conv.LoadConversation();
var starts = Conv.Starts(conv);
if (args[0] == "dump")
{
    foreach (var id in args.Skip(3))
    {
        var node = id[0] == 'E' ? conv.EntryList[int.Parse(id[1..])] : conv.ReplyList[int.Parse(id[1..])];
        var interp = conv.ParseSingleNodeInterpData(node, starts);
        Console.WriteLine($"######## {id} interp #{interp?.UIndex}");
        if (interp != null) Dump.Interp(interp);
    }
}
else if (args[0] == "direct") Director.Run(pcc, conv, starts, args);
else if (args[0] == "check") Check.Run(pcc);
else if (args[0] == "walksearch") WalkSearch.Run(args[3]);
else if (args[0] == "rootprobe") RootProbe.Run(args.Skip(3).ToArray());
else if (args[0] == "classprops") ClassProps.Run(args.Skip(3).ToArray());
else if (args[0] == "trace") Trace.Run(pcc, conv, starts, args.Skip(3).ToArray());
else if (args[0] == "rootscan") RootScan.Run(pcc, true);
else if (args[0] == "sets") AnimSets.Print(pcc);
else if (args[0] == "anim") AnimProbe.Run(args[3], args[4]);
else if (args[0] == "floor") FloorMap.Run(args[3]);
else if (args[0] == "geo") GeoProbe.Run(args[3]);
else if (args[0] == "refs") Refs.Run(pcc, args.Skip(3).Select(int.Parse).ToArray());

static class Conv
{
    public static Dictionary<int, ExportEntry> Starts(ConversationExtended conv)
    {
        var d = new Dictionary<int, ExportEntry>();
        var seq = (ExportEntry)conv.Sequence;
        foreach (var o in seq.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects"))
            if (o.ResolveToEntry(seq.FileRef) is ExportEntry e && e.ClassName == "BioSeqEvt_ConvNode")
                d.TryAdd(e.GetProperty<IntProperty>("m_nNodeID")?.Value ?? -1, e);
        return d;
    }
}
static class Check
{
    public static void Run(IMEPackage pcc)
    {
        var dups = pcc.Exports.Where(e => e.ClassName != "Package" && !e.InstancedFullPath.Contains("Trash", StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.InstancedFullPath, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
        Console.WriteLine($"exports {pcc.ExportCount}, duplicate paths {dups.Count}");
        foreach (var g in dups.Take(10)) Console.WriteLine("  dup " + g.Key);
        int broken = 0;
        foreach (var e in pcc.Exports.Where(e => e.ClassName is "InterpData" or "InterpGroup" or "InterpGroupDirector"))
            foreach (var p in e.GetProperties().OfType<ArrayProperty<ObjectProperty>>())
                foreach (var o in p) if (o.Value != 0 && (o.ResolveToEntry(pcc) is not ExportEntry t || t.ClassName == "Package")) broken++;
        Console.WriteLine($"broken group/track references {broken}");
    }
}
static class Refs
{
    public static void Run(IMEPackage pcc, int[] targets)
    {
        foreach (var e in pcc.Exports.Where(x => x.ClassName != "Package"))
        {
            var outs = e.GetProperty<ArrayProperty<StructProperty>>("OutputLinks");
            if (outs == null) continue;
            foreach (var o in outs)
                foreach (var l in o.GetProp<ArrayProperty<StructProperty>>("Links") ?? new ArrayProperty<StructProperty>("x"))
                {
                    int op = l.GetProp<ObjectProperty>("LinkedOp")?.Value ?? 0;
                    if (targets.Contains(op))
                        Console.WriteLine($"#{e.UIndex} {e.ClassName} {e.ObjectName.Instanced} out '{o.GetProp<StrProperty>("LinkDesc")?.Value}' -> #{op} input {l.GetProp<IntProperty>("InputLinkIdx")?.Value} | {e.GetProperty<IntProperty>("m_nNodeID")?.Value} {e.GetProperty<StrProperty>("ObjComment")?.Value}");
                }
        }
    }
}
static class GeoProbe
{
    public static void Run(string cabin)
    {
        var c = new System.Numerics.Vector3(-60, 3330, 1060);
        var geo = Geometry.Load(cabin, c, 1500);
        Console.WriteLine($"tris {geo.Tris.Count}, meshes {geo.Meshes.Count}");
        foreach (var m in geo.Meshes.Where(m => m.Name.Contains("quar", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("fish", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("tank", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("bed", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("desk", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("couch", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("sofa", StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine($"  {m.Name} min {m.Min} max {m.Max}");
        foreach (var p in new[] { new System.Numerics.Vector3(-14, 3349, 1100), new System.Numerics.Vector3(-165, 3464, 1100), new System.Numerics.Vector3(-150, 3400, 1100), new System.Numerics.Vector3(-160, 3190, 1100), new System.Numerics.Vector3(-75, 3250, 1100) })
            Console.WriteLine($"floor at {p.X},{p.Y}: {geo.Floor(p)}");
        for (int a = 0; a < 360; a += 30)
        {
            var d = new System.Numerics.Vector3(MathF.Cos(a * MathF.PI / 180), MathF.Sin(a * MathF.PI / 180), 0);
            var h = geo.Raycast(c, c + d * 2000);
            Console.WriteLine($"  dir {a,3}: {(h is { } x ? $"{x.Dist:0} {geo.MeshName(x.Mesh)}" : "MISS")}");
        }
    }
}
static class FloorMap
{
    public static void Run(string cabin)
    {
        var geo = Geometry.Load(cabin, new System.Numerics.Vector3(-150, 3250, 1100), 1500);
        Console.WriteLine("floor z by (x,y); '.'=901 lower, 'U'=1051 upper, '#'=other/blocked, ' '=none");
        Console.Write("      ");
        for (int x = -560; x <= 200; x += 20) Console.Write(x % 100 == 0 ? "|" : " ");
        Console.WriteLine();
        for (int y = 3600; y >= 2700; y -= 20)
        {
            Console.Write($"{y,5} ");
            for (int x = -560; x <= 200; x += 20)
            {
                var f = geo.Floor(new System.Numerics.Vector3(x, y, 1115), 400);
                char ch = f is null ? ' ' : MathF.Abs(f.Value - 901) < 3 ? '.' : MathF.Abs(f.Value - 1051) < 3 ? 'U' : (f.Value > 960 ? (char)('a' + Math.Clamp((int)((f.Value - 960) / 15), 0, 9)) : '#');
                Console.Write(ch);
            }
            Console.WriteLine();
        }
    }
}
static class AnimProbe
{
    public static void Run(string file, string name)
    {
        using var pcc = MEPackageHandler.OpenMEPackage(file, forceLoadFromDisk: true);
        var ex = pcc.Exports.First(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced.EndsWith(name));
        var seq = LegendaryExplorerCore.Unreal.BinaryConverters.ObjectBinary.From<LegendaryExplorerCore.Unreal.BinaryConverters.AnimSequence>(ex);
        seq.DecompressAnimationData();
        float len = ex.GetProperty<FloatProperty>("SequenceLength").Value;
        int frames = ex.GetProperty<IntProperty>("NumFrames").Value;
        Console.WriteLine($"{ex.InstancedFullPath} len {len} frames {frames} bones {seq.Bones.Count}: {string.Join(",", seq.Bones.Take(12))}");
        var tracks = seq.RawAnimationData;
        int[] watch = Enumerable.Range(0, seq.Bones.Count).Where(i => i <= 1 || seq.Bones[i].Contains("foot", StringComparison.OrdinalIgnoreCase) || seq.Bones[i].Contains("Pelvis", StringComparison.OrdinalIgnoreCase)).ToArray();
        Console.WriteLine("bones watched: " + string.Join(",", watch.Select(i => $"{i}:{seq.Bones[i]}(pos keys {tracks[i].Positions.Count})")));
        for (int f = 0; f < frames; f += 10)
        {
            float t = f * len / (frames - 1);
            Console.WriteLine($"t {t,5:0.00} " + string.Join(" | ", watch.Select(i => { var p = tracks[i].Positions; var v = p[Math.Min(f, p.Count - 1)]; return $"{seq.Bones[i]} {v.X:0} {v.Y:0} {v.Z:0}"; })));
        }
    }
}
static class AnimSets
{
    public static Dictionary<string, HashSet<string>> Read(IMEPackage pcc)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in pcc.Exports.Where(e => e.ClassName == "BioDynamicAnimSet"))
        {
            string set = e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced;
            if (set == null) continue;
            if (!map.TryGetValue(set, out var seqs)) map[set] = seqs = new(StringComparer.OrdinalIgnoreCase);
            foreach (var o in e.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") ?? new ArrayProperty<ObjectProperty>("x"))
            {
                var ent = o.ResolveToEntry(pcc);
                string seqName = ent is ExportEntry ex ? ex.GetProperty<NameProperty>("SequenceName")?.Value.Instanced : null;
                seqName ??= ent?.ObjectName.Instanced.StartsWith(set + "_") == true ? ent.ObjectName.Instanced[(set.Length + 1)..] : ent?.ObjectName.Instanced;
                if (seqName != null) seqs.Add(seqName);
            }
        }
        return map;
    }
    public static void Print(IMEPackage pcc) { foreach (var (k, v) in Read(pcc).OrderBy(p => p.Key)) Console.WriteLine($"{k}: {string.Join(", ", v.OrderBy(x => x))}"); }
}
static class RootScan
{
    public static Dictionary<string, (float Max, float Final)> Run(IMEPackage pcc, bool print)
    {
        var res = new Dictionary<string, (float, float)>(StringComparer.OrdinalIgnoreCase);
        foreach (var ex in pcc.Exports.Where(e => e.ClassName == "AnimSequence"))
        {
            try
            {
                var seq = LegendaryExplorerCore.Unreal.BinaryConverters.ObjectBinary.From<LegendaryExplorerCore.Unreal.BinaryConverters.AnimSequence>(ex);
                seq.DecompressAnimationData();
                int root = seq.Bones.IndexOf("Root");
                if (root < 0) continue;
                var pos = seq.RawAnimationData[root].Positions;
                var p0 = new System.Numerics.Vector2(pos[0].X, pos[0].Y);
                float max = pos.Max(p => System.Numerics.Vector2.Distance(new(p.X, p.Y), p0));
                float fin = System.Numerics.Vector2.Distance(new(pos[^1].X, pos[^1].Y), p0);
                res[ex.ObjectName.Instanced] = (max, fin);
                if (print) Console.WriteLine($"{max,7:0.0} {fin,7:0.0}  {ex.ObjectName.Instanced}");
            }
            catch (Exception e) { if (print) Console.WriteLine($"   ERR {ex.ObjectName.Instanced}: {e.Message}"); }
        }
        return res;
    }
}
static class Trace
{
    // Follows a conversation node's BioSeqEvt_ConvNode outputs through the sequence and prints every action reached.
    public static void Run(IMEPackage pcc, ConversationExtended conv, Dictionary<int, ExportEntry> starts, string[] ids)
    {
        foreach (var id in ids)
        {
            var node = id[0] == 'E' ? conv.EntryList[int.Parse(id[1..])] : conv.ReplyList[int.Parse(id[1..])];
            int exportId = node.NodeProp.GetProp<IntProperty>("nExportID")?.Value ?? 0;
            Console.WriteLine($"## {id} nExportID {exportId} event: {(starts.TryGetValue(exportId, out var ev) ? $"#{ev.UIndex}" : "NONE")}");
            if (ev == null) continue;
            var seen = new HashSet<int>(); var q = new Queue<(ExportEntry, int)>(); q.Enqueue((ev, 0));
            while (q.Count > 0)
            {
                var (e, depth) = q.Dequeue();
                if (!seen.Add(e.UIndex) || depth > 6) continue;
                var vars = LegendaryExplorerCore.Kismet.KismetHelper.GetVariableLinks(e.GetProperties(), pcc)
                    .Select(v => $"{v.LinkDesc}=[{string.Join(",", v.LinkedNodes.Select(n => n is ExportEntry x ? $"{x.ClassName}:{x.GetProperty<NameProperty>("m_sObjectTagToFind")?.Value.Instanced ?? x.GetProperty<StrProperty>("m_sObjectTagToFind")?.Value ?? x.ObjectName.Instanced}" : n?.ObjectName.Instanced))}]");
                Console.WriteLine($"{new string(' ', depth * 2)}#{e.UIndex} {e.ClassName} {e.ObjectName.Instanced}  {string.Join(" ", vars)}");
                foreach (var o in e.GetProperty<ArrayProperty<StructProperty>>("OutputLinks") ?? new ArrayProperty<StructProperty>("x"))
                    foreach (var l in o.GetProp<ArrayProperty<StructProperty>>("Links") ?? new ArrayProperty<StructProperty>("x"))
                        if (l.GetProp<ObjectProperty>("LinkedOp")?.ResolveToEntry(pcc) is ExportEntry next) q.Enqueue((next, depth + 1));
            }
        }
    }
}
static class ClassProps
{
    public static void Run(string[] classes)
    {
        foreach (var c in classes)
        {
            var info = LegendaryExplorerCore.Unreal.ObjectInfo.GlobalUnrealObjectInfo.GetClassOrStructInfo(MEGame.LE3, c);
            Console.WriteLine($"== {c} : {info?.baseClass}");
            for (var cur = info; cur != null; cur = cur.baseClass == null ? null : LegendaryExplorerCore.Unreal.ObjectInfo.GlobalUnrealObjectInfo.GetClassOrStructInfo(MEGame.LE3, cur.baseClass))
            {
                Console.WriteLine($"  [{cur.ClassName}] " + string.Join(", ", cur.properties.Select(p => $"{p.Key}:{p.Value.Type}")));
                if (cur.ClassName is "SequenceAction" or "SequenceOp") break;
            }
        }
    }
}
static class WalkSearch
{
    // Measures root travel of every HMM walk/step/pace clip in the game index, to find a short start-walk-stop clip.
    public static void Run(string animIndex)
    {
        var gameDir = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame";
        var files = Directory.EnumerateFiles(gameDir, "*.pcc", SearchOption.AllDirectories).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var rows = File.ReadLines(animIndex).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement)
            .Select(r => (Path: r.GetProperty("path").GetString(), File: r.GetProperty("file").GetString(), Len: r.GetProperty("length").GetSingle()))
            .Where(r => r.Path.Contains(".HMM_") && System.Text.RegularExpressions.Regex.IsMatch(r.Path, "Walk|Step|Pace|Stride|Approach|MoveStart|MoveStop|Forward", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .GroupBy(r => r.Path).Select(g => g.First()).ToList();
        foreach (var r in rows)
        {
            if (!files.TryGetValue(r.File, out var paths)) continue;
            foreach (var path in paths)
            {
                using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                var ex = pcc.Exports.FirstOrDefault(e => e.ClassName == "AnimSequence" && e.InstancedFullPath == r.Path);
                if (ex == null) continue;
                try
                {
                    var seq = LegendaryExplorerCore.Unreal.BinaryConverters.ObjectBinary.From<LegendaryExplorerCore.Unreal.BinaryConverters.AnimSequence>(ex);
                    seq.DecompressAnimationData();
                    int root = seq.Bones.IndexOf("Root");
                    if (root < 0) { Console.WriteLine($"   no-root {r.Path}"); break; }
                    var pos = seq.RawAnimationData[root].Positions;
                    var p0 = pos[0]; var pn = pos[^1];
                    float fin = MathF.Sqrt((pn.X - p0.X) * (pn.X - p0.X) + (pn.Y - p0.Y) * (pn.Y - p0.Y));
                    float max = pos.Max(p => MathF.Sqrt((p.X - p0.X) * (p.X - p0.X) + (p.Y - p0.Y) * (p.Y - p0.Y)));
                    // start/end speed (first/last 5 frames) to see if it starts and ends at rest
                    float dt = r.Len / (pos.Count - 1);
                    float v0 = pos.Count > 6 ? MathF.Sqrt(MathF.Pow(pos[5].X - p0.X, 2) + MathF.Pow(pos[5].Y - p0.Y, 2)) / (5 * dt) : 0;
                    float v1 = pos.Count > 6 ? MathF.Sqrt(MathF.Pow(pn.X - pos[^6].X, 2) + MathF.Pow(pn.Y - pos[^6].Y, 2)) / (5 * dt) : 0;
                    Console.WriteLine($"{fin,7:0} {max,7:0} len {r.Len,5:0.0} v0 {v0,5:0} v1 {v1,5:0} dir ({pn.X - p0.X:0},{pn.Y - p0.Y:0})  {r.Path}  [{r.File}]");
                }
                catch (Exception e) { Console.WriteLine($"   err {r.Path}: {e.Message}"); }
                break;
            }
        }
    }
}
static class RootProbe
{
    // Prints Root bone position and yaw over time for clips matched by name suffix, from the first package that has each.
    public static void Run(string[] specs)
    {
        foreach (var spec in specs)
        {
            var parts = spec.Split('|');
            using var pcc = MEPackageHandler.OpenMEPackage(parts[0], forceLoadFromDisk: true);
            var ex = pcc.Exports.First(e => e.ClassName == "AnimSequence" && e.ObjectName.Instanced.EndsWith(parts[1]));
            var seq = LegendaryExplorerCore.Unreal.BinaryConverters.ObjectBinary.From<LegendaryExplorerCore.Unreal.BinaryConverters.AnimSequence>(ex);
            seq.DecompressAnimationData();
            float len = ex.GetProperty<FloatProperty>("SequenceLength").Value;
            int root = seq.Bones.IndexOf("Root");
            Console.WriteLine($"== {ex.InstancedFullPath} len {len:0.00} rootIdx {root} bone0 {seq.Bones[0]}");
            if (root < 0) continue;
            var tr = seq.RawAnimationData[root];
            int n = Math.Max(tr.Positions.Count, tr.Rotations.Count);
            for (int i = 0; i < n; i += Math.Max(1, n / 25))
            {
                var p = tr.Positions[Math.Min(i, tr.Positions.Count - 1)];
                var q = tr.Rotations[Math.Min(i, tr.Rotations.Count - 1)];
                float yaw = 2 * MathF.Atan2(q.Z, q.W) * 180 / MathF.PI;
                Console.WriteLine($"  t {i * len / Math.Max(1, n - 1),5:0.00}  pos {p.X,7:0.0} {p.Y,7:0.0}  yaw {yaw,7:0.0}");
            }
            var pl = tr.Positions[^1]; var ql = tr.Rotations[^1];
            Console.WriteLine($"  end pos {pl.X:0.0} {pl.Y:0.0} yaw {2 * MathF.Atan2(ql.Z, ql.W) * 180 / MathF.PI:0.0}");
        }
    }
}
static class MeshRefs
{
    public static void Run(string path, string meshName)
    {
        using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
        foreach (var m in pcc.Exports.Where(e => e.ObjectName.Instanced.Contains(meshName)))
            Console.WriteLine($"export #{m.UIndex} {m.ClassName} {m.InstancedFullPath} flags {m.ExportFlags}");
        foreach (var m in pcc.Imports.Where(e => e.ObjectName.Instanced.Contains(meshName)))
            Console.WriteLine($"import #{m.UIndex} {m.ClassName} {m.InstancedFullPath}");
        var target = pcc.Exports.FirstOrDefault(e => e.ClassName == "SkeletalMesh" && e.ObjectName.Instanced == meshName);
        if (target == null) return;
        foreach (var e in pcc.Exports)
        {
            var props = e.GetProperties();
            foreach (var p in props.OfType<ObjectProperty>().Where(p => p.Value == target.UIndex))
                Console.WriteLine($"  ref from #{e.UIndex} {e.ClassName} {e.InstancedFullPath} .{p.Name} archetype {e.Archetype?.InstancedFullPath}");
        }
        foreach (var st in pcc.Exports.Where(e => e.ClassName == "BioStage"))
        {
            var comp = st.GetProperty<ObjectProperty>("m_pMeshComp")?.ResolveToEntry(pcc) as ExportEntry;
            Console.WriteLine($"stage #{st.UIndex} {st.InstancedFullPath} tag {st.GetProperty<NameProperty>("Tag")?.Value} comp #{comp?.UIndex} {comp?.InstancedFullPath} mesh={comp?.GetProperty<ObjectProperty>("SkeletalMesh")?.ResolveToEntry(pcc)?.InstancedFullPath} archetype {st.Archetype?.InstancedFullPath}");
        }
    }
}
static class Column
{
    // Every surface along a vertical line (top to bottom) with mesh names, at each "x,y" given.
    public static void Run(string cabin, string[] pts)
    {
        var geo = Geometry.Load(cabin, new System.Numerics.Vector3(-150, 3350, 1000), 1200);
        foreach (var s in pts)
        {
            var xy = s.Split(',').Select(float.Parse).ToArray();
            Console.Write($"({xy[0]},{xy[1]}):");
            float z = 1400;
            while (z > 850)
            {
                var h = geo.Raycast(new System.Numerics.Vector3(xy[0], xy[1], z), new System.Numerics.Vector3(xy[0], xy[1], 850));
                if (h is not { } x) break;
                float hz = z - x.Dist;
                Console.Write($"  {hz:0} {geo.MeshName(x.Mesh).Split('.').Last()}");
                z = hz - 1;
            }
            Console.WriteLine();
        }
    }
}
static class MeshList
{
    public static void Run(string cabin, string name)
    {
        var geo = Geometry.Load(cabin, new System.Numerics.Vector3(-150, 3350, 1000), 1200);
        foreach (var g in geo.Meshes.Select((m, i) => (m, i)).Where(x => x.m.Name.Contains(name)).OrderBy(x => x.m.Min.Z))
            Console.WriteLine($"#{g.i} {g.m.Name} min {g.m.Min} max {g.m.Max}");
    }
}
static class Near
{
    public static void Run(string cabin, float x, float y, float r)
    {
        var geo = Geometry.Load(cabin, new System.Numerics.Vector3(x, y, 1000), 800);
        foreach (var g in geo.Meshes.Select((m, i) => (m, i)).Where(q => q.m.Min.X - r < x && q.m.Max.X + r > x && q.m.Min.Y - r < y && q.m.Max.Y + r > y && q.m.Min.Z < 1150 && q.m.Max.Z > 905))
            Console.WriteLine($"#{g.i} {g.m.Name} min {g.m.Min} max {g.m.Max}");
    }
}
static class ConvEvents
{
    // Lists BioSeqEvt_ConvNode node IDs in a package, with the conversation sequence they live in.
    public static void Run(string path)
    {
        using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
        var evs = pcc.Exports.Where(e => e.ClassName == "BioSeqEvt_ConvNode").Select(e => (Id: e.GetProperty<IntProperty>("m_nNodeID")?.Value ?? -1, e)).OrderBy(x => x.Id).ToList();
        Console.WriteLine($"{System.IO.Path.GetFileName(path)}: {evs.Count} ConvNode events; convs: {string.Join(",", pcc.Exports.Where(e => e.ClassName == "BioConversation").Select(e => e.ObjectName.Instanced))}");
        foreach (var g in evs.GroupBy(x => x.e.Parent?.InstancedFullPath))
            Console.WriteLine($"  {g.Key}: ids {string.Join(",", g.Select(x => x.Id))}");
    }
}
static class IdScan
{
    public static void Run(string root, int[] ids)
    {
        var set = ids.ToHashSet();
        foreach (var path in Directory.EnumerateFiles(root, "*.pcc", SearchOption.AllDirectories).Where(p => System.IO.Path.GetFileName(p).StartsWith("Bio", StringComparison.OrdinalIgnoreCase) && System.IO.Path.GetFileName(p).Contains("Nor", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                var hits = pcc.Exports.Where(e => e.ClassName == "BioSeqEvt_ConvNode").Select(e => (Id: e.GetProperty<IntProperty>("m_nNodeID")?.Value ?? -1, e)).Where(x => set.Contains(x.Id)).ToList();
                if (hits.Count > 0) Console.WriteLine($"{path.Replace(root, "")}: " + string.Join("; ", hits.GroupBy(h => h.e.Parent?.InstancedFullPath).Select(g => $"{g.Key} [{string.Join(",", g.Select(h => h.Id).OrderBy(i => i))}]")));
            }
            catch (Exception ex) { Console.WriteLine($"ERR {path}: {ex.Message}"); }
        }
    }
}
static class SetDetail
{
    public static void Run(string path, string set)
    {
        using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
        foreach (var d in pcc.Exports.Where(e => e.ClassName == "BioDynamicAnimSet" && e.GetProperty<NameProperty>("m_nmOrigSetName")?.Value.Instanced == set))
        {
            Console.WriteLine($"#{d.UIndex} {d.InstancedFullPath} data={d.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.ResolveToEntry(pcc)?.InstancedFullPath}");
            foreach (var o in d.GetProperty<ArrayProperty<ObjectProperty>>("Sequences"))
            {
                var s = o.ResolveToEntry(pcc);
                var se = s as ExportEntry;
                Console.WriteLine($"   {o.Value} {s?.InstancedFullPath} {(s is ImportEntry ? "IMPORT" : "")} seqName={se?.GetProperty<NameProperty>("SequenceName")?.Value} data={se?.GetProperty<ObjectProperty>("m_pBioAnimSetData")?.ResolveToEntry(pcc)?.InstancedFullPath} len={se?.GetProperty<FloatProperty>("SequenceLength")?.Value}");
            }
        }
    }
}
static class EnumVals
{
    public static void Run(string[] names)
    {
        foreach (var n in names)
            Console.WriteLine($"{n}: {string.Join(", ", LegendaryExplorerCore.Unreal.ObjectInfo.GlobalUnrealObjectInfo.GetEnumValues(MEGame.LE3, n) ?? new List<NameReference>())}");
    }
}
static class Furniture
{
    public static void Run(string cabin)
    {
        var geo = Geometry.Load(cabin, new System.Numerics.Vector3(-150, 3350, 1000), 700);
        foreach (var g in geo.Meshes.Select((m, i) => (m, i)).Where(q => q.m.Max.Z > 905 && q.m.Min.Z < 1250 && q.m.Max.X > -500 && q.m.Min.X < 250 && q.m.Max.Y > 3000 && q.m.Min.Y < 3650 && (q.m.Max.X - q.m.Min.X) < 900 && (q.m.Max.Y - q.m.Min.Y) < 900).OrderBy(q => q.m.Name))
            Console.WriteLine($"{g.m.Name,-40} x {g.m.Min.X,6:0}..{g.m.Max.X,6:0}  y {g.m.Min.Y,6:0}..{g.m.Max.Y,6:0}  z {g.m.Min.Z,5:0}..{g.m.Max.Z,5:0}");
    }
}
