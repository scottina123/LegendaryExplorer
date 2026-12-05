using System.Numerics;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

/// <summary>Visible static-mesh triangles of a level package, for line-of-sight and floor tests.</summary>
sealed class Geometry
{
    public readonly List<(Vector3 A, Vector3 B, Vector3 C, int Mesh)> Tris = new();
    public readonly List<(string Name, Vector3 Min, Vector3 Max)> Meshes = new();
    // Uniform grid over XY for speed.
    const float Cell = 64;
    readonly Dictionary<(int, int), List<int>> grid = new();

    public static Geometry Load(string packagePath, Vector3 center, float radius)
    {
        var geo = new Geometry();
        using var cache = new PackageCache();
        using var pcc = MEPackageHandler.OpenMEPackage(packagePath, forceLoadFromDisk: true);
        var meshCache = new Dictionary<int, (Vector3[] V, ushort[] I, string Name)>();

        (Vector3[] V, ushort[] I, string Name)? Mesh(ExportEntry component)
        {
            var mp = component.GetProperty<ObjectProperty>("StaticMesh");
            if (mp == null || mp.Value == 0) return null;
            var entry = mp.ResolveToEntry(pcc);
            ExportEntry mesh = entry as ExportEntry ?? (entry is ImportEntry imp ? EntryImporter.ResolveImport(imp, cache) : null);
            if (mesh == null) return null;
            int key = mp.Value;
            if (!meshCache.TryGetValue(key, out var data))
            {
                try
                {
                    var sm = ObjectBinary.From<StaticMesh>(mesh);
                    var lod = sm.LODModels[0];
                    data = (lod.PositionVertexBuffer.VertexData, lod.IndexBuffer, mesh.ObjectName.Instanced);
                }
                catch { data = (null, null, mesh.ObjectName.Instanced); }
                meshCache[key] = data;
            }
            return data.V == null ? null : data;
        }

        void Add(Matrix4x4 world, (Vector3[] V, ushort[] I, string Name) m, bool hidden)
        {
            if (hidden) return;
            var verts = m.V.Select(v => Vector3.Transform(v, world)).ToArray();
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            foreach (var v in verts) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
            if (Vector2.Distance(new Vector2((min.X + max.X) / 2, (min.Y + max.Y) / 2), new Vector2(center.X, center.Y)) > radius + Vector2.Distance(new Vector2(min.X, min.Y), new Vector2(max.X, max.Y)) / 2) return;
            // Floor-panel boxes stacked above the cabin floor (z 901-1345, north half) are not there at runtime: the
            // hack's in-game E44 camera sits inside one and BioWare's own Node2 puts James on the 901 floor under them.
            if (m.Name.StartsWith("Nor_Floor_8x4") && min.Z >= 895) return;
            // 16 m sky/lighting spheres centred outside the cabin; their shells cut through the room.
            if (m.Name == "SphereMesh") return;
            int meshIndex = geo.Meshes.Count;
            geo.Meshes.Add((m.Name, min, max));
            for (int i = 0; i + 2 < m.I.Length; i += 3)
                geo.Tris.Add((verts[m.I[i]], verts[m.I[i + 1]], verts[m.I[i + 2]], meshIndex));
        }

        foreach (var actor in pcc.Exports.Where(e => e.ClassName is "StaticMeshActor" or "InterpActor" && !e.IsDefaultObject))
        {
            var props = actor.GetProperties();
            if (props.GetProp<BoolProperty>("bHidden")?.Value == true) continue;
            var comp = props.GetProp<ObjectProperty>("StaticMeshComponent")?.ResolveToEntry(pcc) as ExportEntry;
            if (comp == null) continue;
            var m = Mesh(comp);
            if (m == null) continue;
            Matrix4x4 world = ActorUtils.GetLocalToWorld(actor);
            var cp = comp.GetProperties();
            if (cp.GetProp<StructProperty>("Translation") is { } t || cp.GetProp<StructProperty>("Rotation") != null || cp.GetProp<FloatProperty>("Scale") != null || cp.GetProp<StructProperty>("Scale3D") != null)
            {
                var tr = cp.GetProp<StructProperty>("Translation") is { } tt ? CommonStructs.GetVector3(tt) : Vector3.Zero;
                var rot = cp.GetProp<StructProperty>("Rotation") is { } rr ? CommonStructs.GetRotator(rr) : new Rotator(0, 0, 0);
                var sc = (cp.GetProp<StructProperty>("Scale3D") is { } s3 ? CommonStructs.GetVector3(s3) : Vector3.One) * (cp.GetProp<FloatProperty>("Scale")?.Value ?? 1);
                world = ActorUtils.ComposeLocalToWorld(tr, rot, sc) * world;
            }
            Add(world, m.Value, cp.GetProp<BoolProperty>("HiddenGame")?.Value == true);
        }
        foreach (var sca in pcc.Exports.Where(e => e.ClassName == "StaticMeshCollectionActor" && !e.IsDefaultObject))
        {
            var bin = ObjectBinary.From<StaticMeshCollectionActor>(sca);
            for (int i = 0; i < bin.Components.Count && i < bin.LocalToWorldTransforms.Count; i++)
            {
                if (pcc.GetEntry(bin.Components[i]) is not ExportEntry comp) continue;
                var m = Mesh(comp);
                if (m == null) continue;
                Add(bin.LocalToWorldTransforms[i], m.Value, comp.GetProperty<BoolProperty>("HiddenGame")?.Value == true);
            }
        }

        for (int i = 0; i < geo.Tris.Count; i++)
        {
            var (a, b, c, _) = geo.Tris[i];
            int x0 = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) / Cell), x1 = (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) / Cell);
            int y0 = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) / Cell), y1 = (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) / Cell);
            if ((x1 - x0) * (y1 - y0) > 400) { x1 = x0 + 20; y1 = y0 + 20; }
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                {
                    if (!geo.grid.TryGetValue((x, y), out var list)) geo.grid[(x, y)] = list = new();
                    list.Add(i);
                }
        }
        return geo;
    }

    /// <summary>First hit along the segment (distance from 'from'), or null.</summary>
    public (float Dist, int Mesh)? Raycast(Vector3 from, Vector3 to)
    {
        Vector3 dir = to - from; float len = dir.Length(); if (len < 1e-3f) return null; dir /= len;
        var tested = new HashSet<int>();
        (float, int)? best = null;
        int steps = (int)(len / (Cell / 2)) + 1;
        for (int s = 0; s <= steps; s++)
        {
            Vector3 p = from + dir * (len * s / steps);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (!grid.TryGetValue(((int)MathF.Floor(p.X / Cell) + dx, (int)MathF.Floor(p.Y / Cell) + dy), out var list)) continue;
                    foreach (int i in list)
                    {
                        if (!tested.Add(i)) continue;
                        var (a, b, c, m) = Tris[i];
                        if (Intersect(from, dir, a, b, c, out float t) && t > 0.5f && t < len && (best == null || t < best.Value.Item1)) best = (t, m);
                    }
                }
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

    public string MeshName(int i) => Meshes[i].Name;
}
