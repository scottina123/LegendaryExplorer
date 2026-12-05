using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LexCutscene.Util;

namespace LexCutscene.Level;

/// <summary>An exclusion rule for cooked geometry that is not there at runtime: mesh name prefix, optional height range.</summary>
sealed class GeoExclude
{
    public string Mesh;
    public float? MinZ, MaxZ;
    public bool Matches(string name, Vector3 min, Vector3 max) =>
        name.StartsWith(Mesh, StringComparison.OrdinalIgnoreCase) && (MinZ == null || min.Z >= MinZ) && (MaxZ == null || max.Z <= MaxZ);

    /// <summary>"Name", "Name@z>895", "Name@z<100".</summary>
    public static GeoExclude Parse(string s)
    {
        var parts = s.Split('@');
        var e = new GeoExclude { Mesh = parts[0] };
        foreach (var p in parts.Skip(1))
        {
            if (p.StartsWith("z>")) e.MinZ = float.Parse(p[2..], System.Globalization.CultureInfo.InvariantCulture);
            else if (p.StartsWith("z<")) e.MaxZ = float.Parse(p[2..], System.Globalization.CultureInfo.InvariantCulture);
        }
        return e;
    }
}

/// <summary>Visible static-mesh triangles of one or more level packages, for floor, clearance and line-of-sight tests.</summary>
sealed class Geometry
{
    public readonly List<(Vector3 A, Vector3 B, Vector3 C, int Mesh)> Tris = new();
    public readonly List<(string Name, Vector3 Min, Vector3 Max, string Package)> Meshes = new();
    public readonly List<(string Class, Vector3 Pos)> NavPoints = new();
    public readonly List<string> Notes = new();
    public Vector3 Center; public float Radius;
    const float Cell = 64;
    readonly Dictionary<(int, int), List<int>> grid = new();

    /// <summary>Default exclusions: sky/lighting spheres whose shells cut through rooms.</summary>
    public static readonly GeoExclude[] DefaultExcludes = [new() { Mesh = "SphereMesh" }];

    public static Geometry Load(IEnumerable<string> packages, Vector3 center, float radius, IEnumerable<GeoExclude> excludes = null)
    {
        var geo = new Geometry { Center = center, Radius = radius };
        var ex = DefaultExcludes.Concat(excludes ?? []).ToList();
        using var cache = new PackageCache();
        foreach (var path in packages) geo.LoadPackage(Env.ResolvePackage(path), ex, cache);
        geo.BuildGrid();
        return geo;
    }

    void LoadPackage(string packagePath, List<GeoExclude> excludes, PackageCache cache)
    {
        using var pcc = Env.Open(packagePath);
        string pkgName = Path.GetFileName(packagePath);
        var meshCache = new Dictionary<int, (Vector3[] V, int[] I, string Name)>();
        int skipped = 0;

        (Vector3[] V, int[] I, string Name)? Mesh(ExportEntry component)
        {
            var mp = component.GetProperty<ObjectProperty>("StaticMesh");
            if (mp == null || mp.Value == 0) return null;
            int key = mp.Value;
            if (meshCache.TryGetValue(key, out var data)) return data.V == null ? null : data;
            var entry = mp.ResolveToEntry(pcc);
            ExportEntry mesh = entry as ExportEntry ?? (entry is ImportEntry imp ? EntryImporter.ResolveImport(imp, cache) : null);
            try
            {
                var sm = ObjectBinary.From<StaticMesh>(mesh);
                var lod = sm.LODModels[0];
                data = (lod.PositionVertexBuffer.VertexData, lod.IndexBuffer.Select(i => (int)i).ToArray(), mesh.ObjectName.Instanced);
            }
            catch { data = (null, null, mesh?.ObjectName.Instanced); }
            meshCache[key] = data;
            return data.V == null ? null : data;
        }

        void Add(Matrix4x4 world, (Vector3[] V, int[] I, string Name) m)
        {
            var verts = m.V.Select(v => Vector3.Transform(v, world)).ToArray();
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            foreach (var v in verts) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
            float half = Vector2.Distance(new Vector2(min.X, min.Y), new Vector2(max.X, max.Y)) / 2;
            if (Vector2.Distance(new Vector2((min.X + max.X) / 2, (min.Y + max.Y) / 2), new Vector2(Center.X, Center.Y)) > Radius + half) return;
            if (excludes.Any(e => e.Matches(m.Name, min, max))) { skipped++; return; }
            int meshIndex = Meshes.Count;
            Meshes.Add((m.Name, min, max, pkgName));
            for (int i = 0; i + 2 < m.I.Length; i += 3)
                Tris.Add((verts[m.I[i]], verts[m.I[i + 1]], verts[m.I[i + 2]], meshIndex));
        }

        var level = pcc.Exports.FirstOrDefault(x => x.ClassName == "Level");
        foreach (var actor in pcc.Exports.Where(e => e.ClassName is "StaticMeshActor" or "InterpActor" or "BioInert" or "BioUseable" or "BioDoor" && !e.IsDefaultObject && (level == null || e.IsDescendantOf(level))))
        {
            var props = actor.GetProperties();
            if (props.GetProp<BoolProperty>("bHidden")?.Value == true) continue;
            var comp = props.GetProp<ObjectProperty>("StaticMeshComponent")?.ResolveToEntry(pcc) as ExportEntry;
            if (comp == null) continue;
            var cp = comp.GetProperties();
            if (cp.GetProp<BoolProperty>("HiddenGame")?.Value == true) continue;
            var m = Mesh(comp);
            if (m == null) continue;
            Matrix4x4 world = ActorUtils.GetLocalToWorld(actor);
            if (cp.GetProp<StructProperty>("Translation") != null || cp.GetProp<StructProperty>("Rotation") != null || cp.GetProp<FloatProperty>("Scale") != null || cp.GetProp<StructProperty>("Scale3D") != null)
            {
                var tr = cp.GetProp<StructProperty>("Translation") is { } tt ? CommonStructs.GetVector3(tt) : Vector3.Zero;
                var rot = cp.GetProp<StructProperty>("Rotation") is { } rr ? CommonStructs.GetRotator(rr) : new Rotator(0, 0, 0);
                var sc = (cp.GetProp<StructProperty>("Scale3D") is { } s3 ? CommonStructs.GetVector3(s3) : Vector3.One) * (cp.GetProp<FloatProperty>("Scale")?.Value ?? 1);
                world = ActorUtils.ComposeLocalToWorld(tr, rot, sc) * world;
            }
            Add(world, m.Value);
        }
        foreach (var sca in pcc.Exports.Where(e => e.ClassName == "StaticMeshCollectionActor" && !e.IsDefaultObject))
        {
            var bin = ObjectBinary.From<StaticMeshCollectionActor>(sca);
            for (int i = 0; i < bin.Components.Count && i < bin.LocalToWorldTransforms.Count; i++)
            {
                if (pcc.GetEntry(bin.Components[i]) is not ExportEntry comp) continue;
                if (comp.GetProperty<BoolProperty>("HiddenGame")?.Value == true) continue;
                var m = Mesh(comp);
                if (m == null) continue;
                Add(bin.LocalToWorldTransforms[i], m.Value);
            }
        }
        foreach (var nav in pcc.Exports.Where(e => e.ClassName is "PathNode" or "BioPathPoint" or "CoverLink" or "PlayerStart" or "SFXNav_LargeBoostNode" or "SFXNav_LargeMantleNode" && !e.IsDefaultObject))
        {
            if (nav.GetProperty<StructProperty>("location") is not { } loc) continue;
            var p = CommonStructs.GetVector3(loc);
            if (MathX.FlatDist(p, Center) <= Radius) NavPoints.Add((nav.ClassName, p));
        }
        if (skipped > 0) Notes.Add($"{pkgName}: excluded {skipped} mesh instances by rule");
    }

    void BuildGrid()
    {
        for (int i = 0; i < Tris.Count; i++)
        {
            var (a, b, c, _) = Tris[i];
            int x0 = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) / Cell), x1 = (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) / Cell);
            int y0 = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) / Cell), y1 = (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) / Cell);
            if ((x1 - x0 + 1) * (y1 - y0 + 1) > 900) { x1 = Math.Min(x1, x0 + 29); y1 = Math.Min(y1, y0 + 29); }
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                {
                    if (!grid.TryGetValue((x, y), out var list)) grid[(x, y)] = list = new();
                    list.Add(i);
                }
        }
    }

    /// <summary>First hit along the segment (distance from 'from'), or null.</summary>
    public (float Dist, int Mesh)? Raycast(Vector3 from, Vector3 to)
    {
        Vector3 dir = to - from; float len = dir.Length(); if (len < 1e-3f) return null; dir /= len;
        HashSet<int> tested = null;
        (float, int)? best = null;
        int steps = (int)(len / (Cell / 2)) + 1;
        (int, int) lastCell = (int.MinValue, int.MinValue);
        for (int s = 0; s <= steps; s++)
        {
            Vector3 p = from + dir * (len * s / steps);
            var cell = ((int)MathF.Floor(p.X / Cell), (int)MathF.Floor(p.Y / Cell));
            if (cell == lastCell) continue;
            lastCell = cell;
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!grid.TryGetValue((cell.Item1 + dx, cell.Item2 + dy), out var list)) continue;
                    tested ??= new HashSet<int>();
                    foreach (int i in list)
                    {
                        if (!tested.Add(i)) continue;
                        var (a, b, c, m) = Tris[i];
                        if (Intersect(from, dir, a, b, c, out float t) && t > 0.5f && t < len && (best == null || t < best.Value.Item1)) best = (t, m);
                    }
                }
            if (best != null && best.Value.Item1 < len * s / steps - Cell) break;
        }
        return best;
    }

    /// <summary>Hit distance and surface normal along a ray (for rendering), or null.</summary>
    public (float Dist, Vector3 Normal)? RaycastNormal(Vector3 from, Vector3 dir, float maxLen)
    {
        var hit = RaycastTri(from, from + dir * maxLen);
        if (hit == null) return null;
        var (a, b, c, _) = Tris[hit.Value.Tri];
        var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
        if (Vector3.Dot(n, dir) > 0) n = -n;
        return (hit.Value.Dist, n);
    }

    (float Dist, int Tri)? RaycastTri(Vector3 from, Vector3 to)
    {
        Vector3 dir = to - from; float len = dir.Length(); if (len < 1e-3f) return null; dir /= len;
        var tested = new HashSet<int>();
        (float, int)? best = null;
        int steps = (int)(len / (Cell / 2)) + 1;
        for (int s = 0; s <= steps; s++)
        {
            Vector3 p = from + dir * (len * s / steps);
            int cx = (int)MathF.Floor(p.X / Cell), cy = (int)MathF.Floor(p.Y / Cell);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!grid.TryGetValue((cx + dx, cy + dy), out var list)) continue;
                    foreach (int i in list)
                    {
                        if (!tested.Add(i)) continue;
                        var (a, b, c, _) = Tris[i];
                        if (Intersect(from, dir, a, b, c, out float t) && t > 0.5f && t < len && (best == null || t < best.Value.Item1)) best = (t, i);
                    }
                }
            if (best != null && best.Value.Item1 < len * s / steps - Cell) break;
        }
        return best;
    }

    static bool Intersect(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0;
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-7f) return false;
        float inv = 1 / det; Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv; if (u < 0 || u > 1) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv; if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(e2, q) * inv;
        return t > 0;
    }

    /// <summary>Floor height under a point (casts down from 'from').</summary>
    public float? Floor(Vector3 from, float depth = 400) => Raycast(from, from - new Vector3(0, 0, depth)) is { } h ? from.Z - h.Dist : null;

    /// <summary>Distance to the nearest geometry along 16 horizontal rays at shin, waist and head height (max 'range').</summary>
    public float Clearance(Vector3 floorPoint, float range = 120)
    {
        float best = range;
        foreach (float h in new[] { 30f, 95f, 165f })
            for (int a = 0; a < 360; a += 22)
            {
                var c = floorPoint + new Vector3(0, 0, h);
                if (Raycast(c, c + MathX.Dir(a) * range) is { } hit) best = MathF.Min(best, hit.Dist);
            }
        return best;
    }

    /// <summary>Distance to geometry around a camera position, in 6 axis directions (max 60).</summary>
    public float CameraClearance(Vector3 p)
    {
        float best = 60;
        foreach (var d in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
            if (Raycast(p, p + d * 60) is { } h) best = MathF.Min(best, h.Dist);
        return best;
    }

    public bool LineOfSight(Vector3 a, Vector3 b, float slack = 18) => Raycast(a, b) is not { } hit || hit.Dist >= Vector3.Distance(a, b) - slack;

    public string MeshName(int i) => Meshes[i].Name;
}
