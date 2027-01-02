using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.VfxCreator.Meshes;

/// <summary>
/// Makes the StaticMesh of a mesh particle emitter: generates a shape, or reshapes a package's mesh. The viewport and the saved export both
/// use the result, so they show the same mesh. Generated shapes are one unit long, so a particle's size is its length, as it is for sprites.
/// </summary>
public static class VfxMeshBuilder
{
    private readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector3 Tangent, Vector2 UV);

    private sealed class Geometry
    {
        public readonly List<Vertex> Vertices = [];
        public readonly List<ushort> Indices = [];

        /// <summary>Adds a triangle that faces <paramref name="outward"/>, with flat shading and a box-projected texture.</summary>
        public void AddFlat(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a);
            if (normal.LengthSquared() < 1e-12f) return;
            normal = Vector3.Normalize(normal);
            if (Vector3.Dot(normal, outward) < 0f)
            {
                (b, c, normal) = (c, b, -normal);
            }

            Vector3 abs = Vector3.Abs(normal);
            (Vector3 uAxis, Vector3 vAxis) = abs.Z >= abs.X && abs.Z >= abs.Y ? (Vector3.UnitX, Vector3.UnitY)
                : abs.Y >= abs.X ? (Vector3.UnitX, Vector3.UnitZ)
                : (Vector3.UnitY, Vector3.UnitZ);
            Vector3 tangent = Vector3.Normalize(uAxis - (normal * Vector3.Dot(uAxis, normal)));
            int first = Vertices.Count;
            foreach (Vector3 p in (ReadOnlySpan<Vector3>)[a, b, c])
            {
                Vertices.Add(new Vertex(p, normal, tangent, new Vector2(Vector3.Dot(p, uAxis) + 0.5f, Vector3.Dot(p, vAxis) + 0.5f)));
            }
            AddTriangle(first, first + 1, first + 2);
        }

        /// <summary>A flat face in small pieces, so that it can bend.</summary>
        public void AddFace(Vector3 a, Vector3 b, Vector3 c, Vector3 outward, int splits = 2)
        {
            if (splits == 0)
            {
                AddFlat(a, b, c, outward);
                return;
            }
            Vector3 ab = (a + b) * 0.5f, bc = (b + c) * 0.5f, ca = (c + a) * 0.5f;
            AddFace(a, ab, ca, outward, splits - 1);
            AddFace(ab, b, bc, outward, splits - 1);
            AddFace(ca, bc, c, outward, splits - 1);
            AddFace(ab, bc, ca, outward, splits - 1);
        }

        /// <summary>Takes counterclockwise corners. The game's front faces are clockwise.</summary>
        public void AddTriangle(int a, int b, int c)
        {
            Indices.Add((ushort)a);
            Indices.Add((ushort)c);
            Indices.Add((ushort)b);
        }
    }

    /// <summary>Whether the emitter's mesh has to be made, rather than being a package's mesh as it is.</summary>
    public static bool NeedsNewMesh(VfxEmitterDocument emitter)
        => emitter.RenderMode == VfxCreatorRenderMode.Mesh
           && (string.IsNullOrWhiteSpace(emitter.MeshAssetPath) || !emitter.MeshShape.IsUndeformed);

    /// <returns>Null if the emitter uses a package mesh that can't be read.</returns>
    public static StaticMesh Build(VfxEmitterDocument emitter, IMEPackage package)
    {
        if (string.IsNullOrWhiteSpace(emitter.MeshAssetPath))
        {
            return Generate(emitter.MeshShape, backFaces: !emitter.Material.TwoSided);
        }

        using var cache = new PackageCache();
        if (VfxMaterialReader.Resolve(package?.FindEntry(emitter.MeshAssetPath), cache) is not { ClassName: "StaticMesh" } export) return null;
        StaticMesh mesh = ObjectBinary.From<StaticMesh>(export);
        if (mesh.LODModels is not { Length: > 0 } || mesh.LODModels[0].IndexBuffer is not { Length: > 0 }) return null;
        if (!emitter.MeshShape.IsUndeformed) Deform(mesh, emitter.MeshShape);
        return mesh;
    }

    public static StaticMesh Generate(VfxMeshShapeSettings settings, bool backFaces)
    {
        Geometry geometry = settings.Shape switch
        {
            VfxMeshShape.Petal => Sheet(backFaces,
                t => (0.40f * MathF.Sin(MathF.PI * MathF.Pow(t, 0.75f))) + 0.025f,
                (t, y) => (0.9f * y * y) + (0.55f * (t - 0.35f) * (t - 0.35f))),
            VfxMeshShape.Leaf => Sheet(backFaces,
                t => (0.38f * MathF.Sin(MathF.PI * t) * MathF.Pow(1f - (t * 0.35f), 0.7f)) + 0.03f,
                (t, y) => (0.35f * Math.Abs(y)) - (0.45f * (t - 0.4f) * (t - 0.4f))),
            VfxMeshShape.Shard => Shard(settings.Seed),
            VfxMeshShape.Rock => Rock(settings.Seed),
            VfxMeshShape.Crystal => Crystal(settings.Seed),
            _ => Debris(settings.Seed)
        };
        StaticMesh mesh = ToStaticMesh(geometry);
        if (settings.IsUndeformed) return mesh;
        Deform(mesh, settings);
        if (settings.Shape is not (VfxMeshShape.Petal or VfxMeshShape.Leaf)) FlattenFaces(mesh.LODModels[0]);
        return mesh;
    }

    /// <summary>Gives every face its own normal again, after reshaping. Only for meshes whose faces don't share vertices.</summary>
    private static void FlattenFaces(StaticMeshRenderData lod)
    {
        Vector3[] positions = lod.PositionVertexBuffer.VertexData;
        StaticMeshVertexBuffer.StaticMeshFullVertex[] surface = lod.VertexBuffer.VertexData;
        for (int i = 0; i < lod.IndexBuffer.Length; i += 3)
        {
            Vector3 a = positions[lod.IndexBuffer[i]];
            Vector3 normal = Vector3.Cross(positions[lod.IndexBuffer[i + 2]] - a, positions[lod.IndexBuffer[i + 1]] - a);
            for (int k = 0; k < 3; k++)
            {
                ref StaticMeshVertexBuffer.StaticMeshFullVertex vertex = ref surface[lod.IndexBuffer[i + k]];
                vertex.TangentZ = PackNormal(SafeNormalize(normal, (Vector3)vertex.TangentZ), vertex.TangentZ.W);
            }
        }
    }

    /// <summary>
    /// A curved, petal-like surface. Its texture lies flat over it (up the texture is toward the stem), so a petal or leaf texture fits the
    /// petal or leaf mesh.
    /// </summary>
    private static Geometry Sheet(bool backFaces, Func<float, float> halfWidth, Func<float, float, float> height)
    {
        const int along = 14, across = 8;
        Vector3 Position(float t, float s)
        {
            float y = s * halfWidth(Math.Clamp(t, 0f, 1f));
            return new Vector3(t - 0.5f, y, height(t, y));
        }

        var geometry = new Geometry();
        for (int i = 0; i <= along; i++)
        {
            for (int j = 0; j <= across; j++)
            {
                float t = i / (float)along, s = (j / (float)across * 2f) - 1f;
                const float e = 0.01f;
                Vector3 position = Position(t, s);
                Vector3 alongTangent = Vector3.Normalize(Position(t + e, s) - Position(t - e, s));
                Vector3 normal = Vector3.Normalize(Vector3.Cross(alongTangent, Position(t, s + e) - Position(t, s - e)));
                geometry.Vertices.Add(new Vertex(position, normal, alongTangent, new Vector2(position.Y + 0.5f, t)));
            }
        }

        int front = geometry.Vertices.Count;
        if (backFaces)
        {
            geometry.Vertices.AddRange(geometry.Vertices.Select(v => v with { Normal = -v.Normal }).ToList());
        }
        for (int i = 0; i < along; i++)
        {
            for (int j = 0; j < across; j++)
            {
                int a = (i * (across + 1)) + j, b = a + across + 1, c = b + 1, d = a + 1;
                geometry.AddTriangle(a, b, c);
                geometry.AddTriangle(a, c, d);
                if (!backFaces) continue;
                geometry.AddTriangle(front + a, front + c, front + b);
                geometry.AddTriangle(front + a, front + d, front + c);
            }
        }
        return geometry;
    }

    private static Geometry Rock(int seed)
    {
        var points = new List<Vector3>();
        float g = (1f + MathF.Sqrt(5f)) / 2f;
        foreach (float a in (ReadOnlySpan<float>)[-1f, 1f])
        {
            foreach (float b in (ReadOnlySpan<float>)[-g, g])
            {
                points.Add(Vector3.Normalize(new(a, b, 0f)));
                points.Add(Vector3.Normalize(new(0f, a, b)));
                points.Add(Vector3.Normalize(new(b, 0f, a)));
            }
        }

        Vector3 Push(Vector3 p)
        {
            float coarse = ProceduralNoiseMath.Perlin3D((p.X * 1.6f) + 11f, (p.Y * 1.6f) + 11f, (p.Z * 1.6f) + 11f, 0, 0, 0, seed);
            float fine = ProceduralNoiseMath.Perlin3D((p.X * 4f) + 23f, (p.Y * 4f) + 23f, (p.Z * 4f) + 23f, 0, 0, 0, seed + 31);
            return p * (0.5f * (0.55f + (0.75f * coarse) + (0.22f * (fine - 0.5f)))) * new Vector3(1f, 0.85f, 0.7f);
        }

        // The icosahedron's faces are the corners that are all one edge apart
        float edge = Vector3.Distance(points[0], points.Skip(1).MinBy(p => Vector3.DistanceSquared(points[0], p))) * 1.1f;
        var geometry = new Geometry();
        for (int i = 0; i < points.Count; i++)
        for (int j = i + 1; j < points.Count; j++)
        for (int k = j + 1; k < points.Count; k++)
        {
            Vector3 a = points[i], b = points[j], c = points[k];
            if (Vector3.Distance(a, b) > edge || Vector3.Distance(b, c) > edge || Vector3.Distance(a, c) > edge) continue;
            Split(a, b, c, 2);
        }
        return geometry;

        void Split(Vector3 a, Vector3 b, Vector3 c, int depth)
        {
            if (depth == 0)
            {
                geometry.AddFlat(Push(a), Push(b), Push(c), a + b + c);
                return;
            }
            Vector3 ab = Vector3.Normalize(a + b), bc = Vector3.Normalize(b + c), ca = Vector3.Normalize(c + a);
            Split(a, ab, ca, depth - 1);
            Split(ab, b, bc, depth - 1);
            Split(ca, bc, c, depth - 1);
            Split(ab, bc, ca, depth - 1);
        }
    }

    /// <summary>A flat splinter with sharp edges.</summary>
    private static Geometry Shard(int seed)
    {
        var random = new SeededRandom(seed);
        int corners = 4 + (int)(random.Next() * 3f);
        var outline = new Vector3[corners];
        for (int i = 0; i < corners; i++)
        {
            float angle = (i + (random.Next() * 0.7f)) / corners * MathF.Tau;
            float radius = 0.5f * (0.6f + (0.4f * random.Next()));
            outline[i] = new Vector3(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius * 0.6f, 0f);
        }
        Vector3 top = new((random.Next() - 0.5f) * 0.25f, (random.Next() - 0.5f) * 0.12f, 0.05f);
        Vector3 bottom = new((random.Next() - 0.5f) * 0.25f, (random.Next() - 0.5f) * 0.12f, -0.05f);

        var geometry = new Geometry();
        for (int i = 0; i < corners; i++)
        {
            Vector3 a = outline[i], b = outline[(i + 1) % corners];
            geometry.AddFace(a, b, top, Vector3.UnitZ);
            geometry.AddFace(a, b, bottom, -Vector3.UnitZ);
        }
        return geometry;
    }

    /// <summary>A six-sided column along X with a point at each end.</summary>
    private static Geometry Crystal(int seed)
    {
        var random = new SeededRandom(seed);
        const int sides = 6;
        var low = new Vector3[sides];
        var high = new Vector3[sides];
        for (int i = 0; i < sides; i++)
        {
            float angle = (i + (random.Next() * 0.35f)) / sides * MathF.Tau;
            float radius = 0.11f + (0.05f * random.Next());
            var around = new Vector3(0f, MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
            low[i] = around + new Vector3(-0.36f + (0.08f * random.Next()), 0f, 0f);
            high[i] = (around * 0.9f) + new Vector3(0.18f + (0.12f * random.Next()), 0f, 0f);
        }
        Vector3 tail = new(-0.5f, 0f, 0f);
        Vector3 tip = new(0.5f, (random.Next() - 0.5f) * 0.08f, (random.Next() - 0.5f) * 0.08f);

        var geometry = new Geometry();
        for (int i = 0; i < sides; i++)
        {
            int n = (i + 1) % sides;
            Vector3 outward = low[i] + low[n] with { X = low[i].X };
            outward.X = 0f;
            geometry.AddFace(low[i], low[n], high[n], outward);
            geometry.AddFace(low[i], high[n], high[i], outward);
            geometry.AddFace(high[i], high[n], tip, outward + new Vector3(0.1f, 0f, 0f));
            geometry.AddFace(low[i], low[n], tail, outward - new Vector3(0.1f, 0f, 0f));
        }
        return geometry;
    }

    /// <summary>A broken block.</summary>
    private static Geometry Debris(int seed)
    {
        var random = new SeededRandom(seed);
        var corners = new Vector3[8];
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = new((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f);
            corners[i] = corner * new Vector3(0.5f, 0.34f, 0.22f) * new Vector3(
                0.6f + (0.4f * random.Next()), 0.6f + (0.4f * random.Next()), 0.6f + (0.4f * random.Next()));
        }

        var geometry = new Geometry();
        ReadOnlySpan<int> faces = [0, 1, 3, 2, 4, 5, 7, 6, 0, 1, 5, 4, 2, 3, 7, 6, 0, 2, 6, 4, 1, 3, 7, 5];
        for (int f = 0; f < faces.Length; f += 4)
        {
            Vector3 a = corners[faces[f]], b = corners[faces[f + 1]], c = corners[faces[f + 2]], d = corners[faces[f + 3]];
            geometry.AddFace(a, b, c, a + b + c + d);
            geometry.AddFace(a, c, d, a + b + c + d);
        }
        return geometry;
    }

    private static StaticMesh ToStaticMesh(Geometry geometry)
    {
        ushort[] indices = [.. geometry.Indices];
        Vector3[] positions = [.. geometry.Vertices.Select(v => v.Position)];
        var lod = new StaticMeshRenderData
        {
            Edges = [],
            RawTriangles = [],
            ColorVertexBuffer = new ColorVertexBuffer(),
            ShadowTriangleDoubleSided = [],
            WireframeIndexBuffer = [],
            NumVertices = (uint)positions.Length,
            ShadowExtrusionVertexBuffer = new ExtrusionVertexBuffer { Stride = 4, VertexData = [] },
            PositionVertexBuffer = new PositionVertexBuffer { NumVertices = (uint)positions.Length, Stride = 12, unk = 1, VertexData = positions },
            VertexBuffer = new StaticMeshVertexBuffer
            {
                bUseFullPrecisionUVs = false,
                NumTexCoords = 1,
                NumVertices = (uint)positions.Length,
                Stride = 16,
                VertexData = [.. geometry.Vertices.Select(v => new StaticMeshVertexBuffer.StaticMeshFullVertex
                {
                    TangentX = (PackedNormal)v.Tangent,
                    TangentZ = PackNormal(v.Normal, 255),
                    HalfPrecisionUVs = [(Vector2DHalf)v.UV]
                })]
            },
            IndexBuffer = indices,
            Elements =
            [
                new StaticMeshElement
                {
                    bEnableShadowCasting = true,
                    EnableCollision = true,
                    OldEnableCollision = true,
                    FirstIndex = 0,
                    NumTriangles = (uint)(indices.Length / 3),
                    MinVertexIndex = 0,
                    MaxVertexIndex = (uint)(positions.Length - 1),
                    Fragments = [new FragmentRange(0, indices.Length / 3)]
                }
            ]
        };

        StaticMesh mesh = StaticMesh.Create();
        mesh.LightingGuid = Guid.NewGuid();
        mesh.LODModels = [lod];
        UpdateBoundsAndCollision(mesh);
        return mesh;
    }

    private static void Deform(StaticMesh mesh, VfxMeshShapeSettings settings)
    {
        Vector3[] first = mesh.LODModels[0].PositionVertexBuffer.VertexData;
        if (first.Length == 0) return;
        Vector3 min = first.Aggregate(Vector3.Min), max = first.Aggregate(Vector3.Max);
        Vector3 center = (min + max) * 0.5f, size = max - min;
        float length = Math.Max(size.X, Math.Max(size.Y, size.Z));
        if (length <= 0f) return;
        // Less across a thin mesh, or one side would come through the other
        Vector3 roughness = Vector3.Max(size / length, new Vector3(0.1f)) * settings.Irregularity * 0.35f;

        // A thick mesh can't be bent as tightly before its inside runs into itself
        float halfThickness = size.Z / length * 0.5f * settings.StretchZ;
        float curve = settings.Bend * Math.Min(MathF.PI, 0.7f / Math.Max(halfThickness, 0.01f));

        Vector3 Move(Vector3 position)
        {
            Vector3 p = (position - center) / length;
            if (settings.Irregularity > 0f)
            {
                Vector3 n = (p * 2.4f) + new Vector3(37f);
                p += roughness * new Vector3(
                    ProceduralNoiseMath.Perlin3D(n.X, n.Y, n.Z, 0, 0, 0, settings.Seed + 101) - 0.5f,
                    ProceduralNoiseMath.Perlin3D(n.X, n.Y, n.Z, 0, 0, 0, settings.Seed + 211) - 0.5f,
                    ProceduralNoiseMath.Perlin3D(n.X, n.Y, n.Z, 0, 0, 0, settings.Seed + 307) - 0.5f);
            }
            p *= settings.Stretch;
            if (settings.Twist != 0f)
            {
                p = Vector3.Transform(p, Quaternion.CreateFromAxisAngle(Vector3.UnitX, settings.Twist * MathF.PI * p.X));
            }
            if (MathF.Abs(curve) > 0.001f)
            {
                float radius = 1f / curve;
                float angle = p.X * curve;
                p = new Vector3((radius - p.Z) * MathF.Sin(angle), p.Y, radius - ((radius - p.Z) * MathF.Cos(angle)));
            }
            return center + (p * length);
        }

        foreach (StaticMeshRenderData lod in mesh.LODModels)
        {
            Vector3[] positions = lod.PositionVertexBuffer.VertexData;
            StaticMeshVertexBuffer.StaticMeshFullVertex[] surface = lod.VertexBuffer.VertexData;
            float step = length * 0.002f;
            for (int i = 0; i < positions.Length; i++)
            {
                Vector3 position = positions[i], moved = Move(position);
                positions[i] = moved;
                if (i >= surface.Length) continue;

                // Turn the normal with the surface around it
                Vector3 normal = SafeNormalize((Vector3)surface[i].TangentZ, Vector3.UnitZ);
                Vector3 tangent = (Vector3)surface[i].TangentX;
                tangent = SafeNormalize(tangent - (normal * Vector3.Dot(tangent, normal)),
                    Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY)));
                Vector3 movedTangent = SafeNormalize(Move(position + (tangent * step)) - moved, tangent);
                Vector3 movedSide = Move(position + (Vector3.Cross(normal, tangent) * step)) - moved;
                surface[i].TangentX = (PackedNormal)movedTangent;
                surface[i].TangentZ = PackNormal(SafeNormalize(Vector3.Cross(movedTangent, movedSide), normal), surface[i].TangentZ.W);
            }
        }
        UpdateBoundsAndCollision(mesh);
    }

    private static void UpdateBoundsAndCollision(StaticMesh mesh)
    {
        StaticMeshRenderData lod = mesh.LODModels[0];
        Vector3[] positions = lod.PositionVertexBuffer.VertexData;
        Vector3 min = positions.Aggregate(Vector3.Min), max = positions.Aggregate(Vector3.Max);
        Vector3 origin = (min + max) * 0.5f;
        mesh.Bounds = new BoxSphereBounds
        {
            Origin = origin,
            BoxExtent = (max - min) * 0.5f,
            SphereRadius = positions.Max(p => Vector3.Distance(p, origin))
        };
        mesh.BodySetup = 0;

        var triangles = new kDOPCollisionTriangle[lod.IndexBuffer.Length / 3];
        for (int i = 0; i < triangles.Length; i++)
        {
            int material = lod.Elements.FirstOrDefault(e => i * 3 >= e.FirstIndex && i * 3 < e.FirstIndex + (e.NumTriangles * 3))?.MaterialIndex ?? 0;
            triangles[i] = new kDOPCollisionTriangle(lod.IndexBuffer[i * 3], lod.IndexBuffer[(i * 3) + 1], lod.IndexBuffer[(i * 3) + 2], (ushort)material);
        }
        mesh.kDOPTreeME3UDKLE = KDOPTreeBuilder.ToCompact(triangles, positions);
    }

    /// <summary>Creates a StaticMesh export, or updates the one with that name.</summary>
    public static ExportEntry CreateOrUpdateExport(IMEPackage package, StaticMesh mesh, IEntry parent, string name, IEntry material)
    {
        ExportEntry export = package.Exports.FirstOrDefault(e => e.ClassName == "StaticMesh" && e.Parent == parent
            && string.Equals(e.ObjectName.Instanced, name, StringComparison.OrdinalIgnoreCase));
        export ??= package.CreateExport(NameReference.FromInstancedString(name), "StaticMesh", parent, indexed: false);
        export.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;

        foreach (StaticMeshElement element in mesh.LODModels.SelectMany(l => l.Elements))
        {
            element.Material = material?.UIndex ?? 0;
        }
        PropertyCollection props = export.GetProperties();
        props.RemoveNamedProperty("BodySetup");
        props.AddOrReplaceProp(new BoolProperty(true, "UseSimpleBoxCollision"));
        export.WritePropertiesAndBinary(props, mesh);
        return export;
    }

    private static PackedNormal PackNormal(Vector3 normal, byte w)
    {
        var packed = (PackedNormal)normal;
        return new PackedNormal(packed.X, packed.Y, packed.Z, w);
    }

    private static Vector3 SafeNormalize(Vector3 value, Vector3 fallback)
        => value.LengthSquared() is > 1e-12f and < float.PositiveInfinity ? Vector3.Normalize(value) : fallback;

    private sealed class SeededRandom(int seed)
    {
        private int index;
        public float Next() => ProceduralNoiseMath.HashFloat(index++, 17, 43, seed);
    }
}
