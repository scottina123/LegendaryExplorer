using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.Unreal.PhysX;

namespace LegendaryExplorerCore.Unreal;

/// <summary>
/// Collision state of a UE3 <c>StaticMesh</c> (or <c>FracturedStaticMesh</c>).
/// Byte-backed so it serializes compactly in Asset Database records.
/// </summary>
public enum StaticMeshCollisionStatus : byte
{
    Unknown = 0,
    NoCollision = 1,
    HasCollision = 2,
    PerTriangle = 3
}

/// <summary>
/// Strategy used by <see cref="StaticMeshCollisionHelper.GenerateCollision"/>.
/// </summary>
public enum StaticMeshCollisionMode
{
    AutoConvex,
    SingleConvexHull,
    BoundingBox,
    PerTriangle
}

/// <summary>
/// Outcome of generating collision for a <c>StaticMesh</c>.
/// </summary>
public readonly record struct StaticMeshCollisionGenerationResult(
    StaticMeshCollisionStatus Status,
    int HullCount,
    ExportEntry BodySetupExport,
    bool CreatedBodySetup);

/// <summary>
/// Fast collision inspection and collision generation for UE3 <c>StaticMesh</c> / <c>FracturedStaticMesh</c> exports.
/// </summary>
public static class StaticMeshCollisionHelper
{
    public const int DefaultAutoConvexMaxHulls = 12;
    public const int MinAutoConvexMaxHulls = 2;
    public const int MaxAutoConvexMaxHulls = 32;
    private const float MinHullThickness = 2.0f;

    /// <summary>
    /// Returns true if <paramref name="export"/> is a non-default, non-trash <c>StaticMesh</c> or <c>FracturedStaticMesh</c>.
    /// </summary>
    public static bool IsSupportedStaticMeshExport(ExportEntry export) =>
        export is { IsDefaultObject: false }
        && !export.IsTrash()
        && export.ClassName is "StaticMesh" or "FracturedStaticMesh";

    /// <summary>
    /// Formats a short UI subtitle describing <paramref name="status"/>, or null when <see cref="StaticMeshCollisionStatus.Unknown"/>.
    /// </summary>
    public static string GetCollisionSubtitle(StaticMeshCollisionStatus status) => status switch
    {
        StaticMeshCollisionStatus.HasCollision => "Has collision",
        StaticMeshCollisionStatus.PerTriangle => "Has collision (per-triangle)",
        StaticMeshCollisionStatus.NoCollision => "No collision",
        _ => null
    };

    /// <summary>
    /// Fast check for the collision subtitle of <paramref name="export"/>, or null if it is not a static mesh export.
    /// </summary>
    public static string GetCollisionSubtitle(ExportEntry export)
    {
        if (!IsSupportedStaticMeshExport(export))
            return null;

        return GetCollisionSubtitle(GetCollisionStatus(export));
    }

    /// <summary>
    /// Returns a human-readable summary of the existing collision on <paramref name="export"/>
    /// (for dialogs and tooltips), e.g. "3 convex hulls", "No collision", or "Per-triangle collision".
    /// </summary>
    public static string GetCollisionSummary(ExportEntry export)
    {
        if (!IsSupportedStaticMeshExport(export))
            return "Not a StaticMesh";

        PropertyCollection props = export.GetProperties();
        ExportEntry bodySetup = ResolveBodySetupExport(export, props, propsEnd: props.EndOffset, readExportBytes: null);
        if (bodySetup is not null)
        {
            StructProperty aggGeom = bodySetup.GetProperty<StructProperty>("AggGeom");
            (int convex, int box, int sphere, int sphyl) = CountAggGeomPrimitives(aggGeom);
            int total = convex + box + sphere + sphyl;
            if (total > 0)
            {
                var parts = new List<string>(4);
                if (convex > 0) parts.Add(convex == 1 ? "1 convex hull" : $"{convex} convex hulls");
                if (box > 0) parts.Add(box == 1 ? "1 box" : $"{box} boxes");
                if (sphere > 0) parts.Add(sphere == 1 ? "1 sphere" : $"{sphere} spheres");
                if (sphyl > 0) parts.Add(sphyl == 1 ? "1 capsule" : $"{sphyl} capsules");
                return string.Join(", ", parts);
            }
        }

        if (UsesPerTriangleCollision(props))
            return "Per-triangle collision";

        return "No collision";
    }

    /// <summary>
    /// Determines whether <paramref name="export"/> has simple collision, per-triangle collision, or no collision,
    /// without deserializing LOD vertex/index buffers.
    /// </summary>
    public static StaticMeshCollisionStatus GetCollisionStatus(
        ExportEntry export,
        PropertyCollection properties = null,
        int propsEnd = -1,
        Func<ExportEntry, PropertyCollection> getOtherExportProperties = null,
        Func<int, Span<byte>, int> readExportBytes = null)
    {
        if (!IsSupportedStaticMeshExport(export))
            return StaticMeshCollisionStatus.Unknown;

        PropertyCollection props = properties ?? export.GetProperties();
        int effectivePropsEnd = propsEnd >= 0 ? propsEnd : props.EndOffset;

        ExportEntry bodySetup = ResolveBodySetupExport(export, props, effectivePropsEnd, readExportBytes);
        if (bodySetup is not null)
        {
            PropertyCollection bodyProps = getOtherExportProperties is not null
                ? getOtherExportProperties(bodySetup)
                : bodySetup.GetProperties();
            StructProperty aggGeom = bodyProps?.GetProp<StructProperty>("AggGeom");
            if (HasAnyAggGeomPrimitives(aggGeom))
                return StaticMeshCollisionStatus.HasCollision;
        }

        if (UsesPerTriangleCollision(props))
            return StaticMeshCollisionStatus.PerTriangle;

        return StaticMeshCollisionStatus.NoCollision;
    }

    private static bool UsesPerTriangleCollision(PropertyCollection props)
    {
        if (props is null) return false;
        // PropertyCollection.GetProp matches case-insensitively, covering both UseSimpleBoxCollision and UseSimpleboxCollision.
        return props.GetProp<BoolProperty>("UseSimpleBoxCollision")?.Value == false
               || props.GetProp<BoolProperty>("UseSimpleRigidBodyCollision")?.Value == false;
    }

    private static ExportEntry ResolveBodySetupExport(
        ExportEntry staticMeshExport,
        PropertyCollection props,
        int propsEnd,
        Func<int, Span<byte>, int> readExportBytes)
    {
        IMEPackage pcc = staticMeshExport.FileRef;
        if (pcc is null)
            return null;

        int bodySetupUIndex = props?.GetProp<ObjectProperty>("BodySetup")?.Value ?? 0;
        if (bodySetupUIndex == 0 && propsEnd >= 4)
        {
            // Binary layout of StaticMesh starts with BoxSphereBounds (Origin: 12, BoxExtent: 12, SphereRadius: 4 = 28 bytes)
            // followed immediately by UIndex BodySetup (4 bytes).
            int offset = propsEnd + 28;
            Span<byte> intBuf = stackalloc byte[4];
            int bytesRead = 0;
            if (readExportBytes is not null)
            {
                bytesRead = readExportBytes(offset, intBuf);
            }
            else if (staticMeshExport.IsDataLoaded())
            {
                ReadOnlySpan<byte> data = staticMeshExport.DataReadOnly;
                if (offset >= 0 && offset + 4 <= data.Length)
                {
                    data.Slice(offset, 4).CopyTo(intBuf);
                    bytesRead = 4;
                }
            }

            if (bytesRead == 4)
            {
                bodySetupUIndex = pcc.Endian == Endian.Big
                    ? BinaryPrimitives.ReadInt32BigEndian(intBuf)
                    : BinaryPrimitives.ReadInt32LittleEndian(intBuf);
            }
        }

        if (bodySetupUIndex > 0
            && pcc.TryGetUExport(bodySetupUIndex, out ExportEntry bodySetup)
            && !bodySetup.IsDefaultObject
            && !bodySetup.IsTrash())
        {
            return bodySetup;
        }

        return null;
    }

    private static (int Convex, int Box, int Sphere, int Sphyl) CountAggGeomPrimitives(StructProperty aggGeom)
    {
        if (aggGeom is null)
            return (0, 0, 0, 0);

        int convex = aggGeom.GetProp<ArrayProperty<StructProperty>>("ConvexElems")?.Count ?? 0;
        int box = aggGeom.GetProp<ArrayProperty<StructProperty>>("BoxElems")?.Count ?? 0;
        int sphere = aggGeom.GetProp<ArrayProperty<StructProperty>>("SphereElems")?.Count ?? 0;
        int sphyl = aggGeom.GetProp<ArrayProperty<StructProperty>>("SphylElems")?.Count ?? 0;
        return (convex, box, sphere, sphyl);
    }

    private static bool HasAnyAggGeomPrimitives(StructProperty aggGeom)
    {
        (int convex, int box, int sphere, int sphyl) = CountAggGeomPrimitives(aggGeom);
        return convex > 0 || box > 0 || sphere > 0 || sphyl > 0;
    }

    /// <summary>
    /// Generates collision for <paramref name="staticMeshExport"/> using LOD 0 geometry,
    /// creating or updating its child <c>RB_BodySetup</c> (for convex/box modes) or configuring
    /// per-triangle kDOP collision (for <see cref="StaticMeshCollisionMode.PerTriangle"/>).
    /// </summary>
    public static StaticMeshCollisionGenerationResult GenerateCollision(
        ExportEntry staticMeshExport,
        StaticMeshCollisionMode mode = StaticMeshCollisionMode.AutoConvex,
        int maxHulls = DefaultAutoConvexMaxHulls,
        PackageCache cache = null)
    {
        if (!IsSupportedStaticMeshExport(staticMeshExport))
            throw new ArgumentException("Export must be a non-default StaticMesh or FracturedStaticMesh.", nameof(staticMeshExport));

        IMEPackage pcc = staticMeshExport.FileRef;
        bool isFractured = staticMeshExport.ClassName == "FracturedStaticMesh";
        StaticMesh stm = isFractured
            ? ObjectBinary.From<FracturedStaticMesh>(staticMeshExport)
            : ObjectBinary.From<StaticMesh>(staticMeshExport);

        if (stm.LODModels is not { Length: > 0 } lods)
            throw new InvalidOperationException($"'{staticMeshExport.ObjectName.Instanced}' has no LOD geometry.");

        StaticMeshRenderData lod0 = lods[0];
        Vector3[] vertices = lod0.PositionVertexBuffer?.VertexData;
        ushort[] indices = lod0.IndexBuffer;
        if (vertices is not { Length: >= 3 } || indices is not { Length: >= 3 })
            throw new InvalidOperationException($"'{staticMeshExport.ObjectName.Instanced}' has no valid LOD0 vertices or triangles.");

        var triangles = ExtractValidTriangles(vertices, indices);
        if (triangles.Count == 0)
            throw new InvalidOperationException($"'{staticMeshExport.ObjectName.Instanced}' has no non-degenerate LOD0 triangles.");

        PropertyCollection props = staticMeshExport.GetProperties();
        string boxPropName = ResolveUseSimpleBoxCollisionName(pcc.Game, props);

        if (mode == StaticMeshCollisionMode.PerTriangle)
        {
            stm.BodySetup = 0;
            props.RemoveNamedProperty("BodySetup");
            props.AddOrReplaceProp(new BoolProperty(false, boxPropName));
            props.AddOrReplaceProp(new BoolProperty(false, "UseSimpleRigidBodyCollision"));
            EnsureLod0ElementsCollide(lod0, enableAll: true);
            RebuildCompactKdopTreeIfSupported(pcc.Game, stm, lod0);
            staticMeshExport.WritePropertiesAndBinary(props, stm);
            InvalidateLevelStaticMeshCollisionCache(pcc, staticMeshExport.UIndex);
            return new StaticMeshCollisionGenerationResult(StaticMeshCollisionStatus.PerTriangle, 0, null, false);
        }

        int clampedMaxHulls = Math.Clamp(maxHulls, MinAutoConvexMaxHulls, MaxAutoConvexMaxHulls);
        List<KConvexElem> hulls = mode switch
        {
            StaticMeshCollisionMode.BoundingBox => [BuildBoundingBoxHull(triangles)],
            StaticMeshCollisionMode.SingleConvexHull => [BuildSingleConvexHull(triangles)],
            _ => BuildAutoConvexHulls(triangles, clampedMaxHulls)
        };

        if (hulls.Count == 0)
            throw new InvalidOperationException($"Could not construct a valid convex collision hull for '{staticMeshExport.ObjectName.Instanced}'.");

        ExportEntry existingBodySetup = ResolveBodySetupExport(staticMeshExport, props, props.EndOffset, readExportBytes: null);
        // Only reuse an existing RB_BodySetup if it is owned by this StaticMesh (its direct child),
        // so we never clobber a shared BodySetup used by another mesh.
        bool reuseExisting = existingBodySetup is not null
                             && existingBodySetup.ClassName == "RB_BodySetup"
                             && ReferenceEquals(existingBodySetup.Parent, staticMeshExport);

        ExportEntry bodySetupExport = reuseExisting
            ? existingBodySetup
            : CreateChildBodySetupExport(pcc, staticMeshExport, cache);

        PropertyCollection bodyProps = reuseExisting
            ? bodySetupExport.GetProperties()
            : [];

        bodyProps.AddOrReplaceProp(BuildAggGeomProperty(pcc, hulls, cache));
        bodySetupExport.WritePropertiesAndBinary(bodyProps, RB_BodySetup.Create());

        stm.BodySetup = bodySetupExport.UIndex;
        props.AddOrReplaceProp(new ObjectProperty(bodySetupExport.UIndex, "BodySetup"));
        props.AddOrReplaceProp(new BoolProperty(true, boxPropName));
        props.AddOrReplaceProp(new BoolProperty(true, "UseSimpleRigidBodyCollision"));

        EnsureLod0ElementsCollide(lod0, enableAll: false);
        if (pcc.Game >= MEGame.ME3 && stm.kDOPTreeME3UDKLE?.Triangles is not { Length: > 0 })
        {
            RebuildCompactKdopTreeIfSupported(pcc.Game, stm, lod0);
        }

        staticMeshExport.WritePropertiesAndBinary(props, stm);
        InvalidateLevelStaticMeshCollisionCache(pcc, staticMeshExport.UIndex);

        return new StaticMeshCollisionGenerationResult(
            StaticMeshCollisionStatus.HasCollision,
            hulls.Count,
            bodySetupExport,
            CreatedBodySetup: !reuseExisting);
    }

    private static string ResolveUseSimpleBoxCollisionName(MEGame game, PropertyCollection existingProps)
    {
        if (existingProps?.GetProp<BoolProperty>("UseSimpleBoxCollision") is { } existing)
            return existing.Name.Name;

        return game is MEGame.LE1 or MEGame.LE2 ? "UseSimpleboxCollision" : "UseSimpleBoxCollision";
    }

    private static ExportEntry CreateChildBodySetupExport(IMEPackage pcc, ExportEntry staticMeshExport, PackageCache cache)
    {
        bool hasUnindexed = pcc.Exports.Any(e => ReferenceEquals(e.Parent, staticMeshExport)
                                                 && string.Equals(e.ObjectName.Instanced, "RB_BodySetup", StringComparison.OrdinalIgnoreCase));
        ExportEntry bodySetup = pcc.CreateExport("RB_BodySetup", "RB_BodySetup", staticMeshExport, indexed: hasUnindexed, cache: cache);
        bodySetup.ObjectFlags |= UnrealFlags.EObjectFlags.Transactional | UnrealFlags.EObjectFlags.LoadForClient | UnrealFlags.EObjectFlags.LoadForServer | UnrealFlags.EObjectFlags.LoadForEdit;
        return bodySetup;
    }

    private static StructProperty BuildAggGeomProperty(IMEPackage pcc, IReadOnlyList<KConvexElem> hulls, PackageCache cache)
    {
        var convexElems = new ArrayProperty<StructProperty>("ConvexElems");
        foreach (KConvexElem hull in hulls)
        {
            convexElems.Add(hull.GetStructProperty());
        }

        PropertyCollection aggProps;
        try
        {
            aggProps = GlobalUnrealObjectInfo.getDefaultStructValue(pcc.Game, "KAggregateGeom", true, pcc, cache);
            aggProps.AddOrReplaceProp(convexElems);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            aggProps = [convexElems];
        }

        return new StructProperty("KAggregateGeom", aggProps, "AggGeom");
    }

    private static void EnsureLod0ElementsCollide(StaticMeshRenderData lod0, bool enableAll)
    {
        if (lod0.Elements is not { Length: > 0 } elements)
            return;

        if (!enableAll && elements.Any(e => e.EnableCollision || e.OldEnableCollision))
            return;

        foreach (StaticMeshElement element in elements)
        {
            element.EnableCollision = true;
            element.OldEnableCollision = true;
        }
    }

    private static void RebuildCompactKdopTreeIfSupported(MEGame game, StaticMesh stm, StaticMeshRenderData lod0)
    {
        if (game < MEGame.ME3 || lod0.IndexBuffer is not { Length: >= 3 } indices || lod0.PositionVertexBuffer?.VertexData is not { Length: >= 3 } verts)
            return;

        var tris = new List<kDOPCollisionTriangle>(indices.Length / 3);
        if (lod0.Elements is { Length: > 0 } elements)
        {
            foreach (StaticMeshElement element in elements)
            {
                if (!element.EnableCollision && !element.OldEnableCollision)
                    continue;

                int start = (int)element.FirstIndex;
                int end = Math.Min(indices.Length, start + (int)element.NumTriangles * 3);
                ushort matIdx = (ushort)Math.Max(0, element.MaterialIndex);
                for (int i = start; i + 2 < end; i += 3)
                {
                    ushort a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    if (a < verts.Length && b < verts.Length && c < verts.Length)
                    {
                        tris.Add(new kDOPCollisionTriangle(a, b, c, matIdx));
                    }
                }
            }
        }

        if (tris.Count == 0)
        {
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                ushort a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (a < verts.Length && b < verts.Length && c < verts.Length)
                {
                    tris.Add(new kDOPCollisionTriangle(a, b, c, 0));
                }
            }
        }

        stm.kDOPTreeME3UDKLE = KDOPTreeBuilder.ToCompact([.. tris], verts);
    }

    /// <summary>
    /// Removes stale level-cooked static mesh physics cache entries for <paramref name="staticMeshUIndex"/>
    /// so the engine cooks from the updated collision on load instead of reusing outdated hulls.
    /// </summary>
    private static void InvalidateLevelStaticMeshCollisionCache(IMEPackage pcc, int staticMeshUIndex)
    {
        foreach (ExportEntry levelExport in pcc.Exports)
        {
            if (levelExport.IsDefaultObject || levelExport.ClassName != "Level")
                continue;

            try
            {
                Level level = levelExport.GetBinaryData<Level>();
                bool removed = false;
                if (level.CachedPhysSMDataMap is not null && level.CachedPhysSMDataMap.Remove(staticMeshUIndex))
                    removed = true;
                if (level.CachedPhysPerTriSMDataMap is not null && level.CachedPhysPerTriSMDataMap.Remove(staticMeshUIndex))
                    removed = true;

                if (removed)
                {
                    levelExport.WriteBinary(level);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Non-fatal if a non-standard Level binary cannot be updated.
            }
        }
    }

    #region Geometry & Hull Generation

    private readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C)
    {
        public Vector3 Centroid => (A + B + C) * (1f / 3f);
        public float Area => Vector3.Cross(B - A, C - A).Length() * 0.5f;
    }

    private static List<Tri> ExtractValidTriangles(Vector3[] vertices, ushort[] indices)
    {
        var result = new List<Tri>(indices.Length / 3);
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            ushort ia = indices[i], ib = indices[i + 1], ic = indices[i + 2];
            if (ia >= vertices.Length || ib >= vertices.Length || ic >= vertices.Length)
                continue;

            Vector3 a = vertices[ia], b = vertices[ib], c = vertices[ic];
            if (!IsFinite(a) || !IsFinite(b) || !IsFinite(c))
                continue;

            Vector3 cross = Vector3.Cross(b - a, c - a);
            if (!IsFinite(cross) || cross.LengthSquared() < 1e-8f)
                continue;

            result.Add(new Tri(a, b, c));
        }

        return result;
    }

    private static KConvexElem BuildBoundingBoxHull(List<Tri> triangles)
    {
        (Vector3 min, Vector3 max) = ComputeBounds(triangles);
        (min, max) = EnsureMinimumBounds(min, max, MinHullThickness);
        Vector3[] corners = BuildBoxVertices(min, max);
        return TryBuildKConvexElem(corners) ?? ConvexVolumeGeometry.BuildHull(corners);
    }

    private static KConvexElem BuildSingleConvexHull(List<Tri> triangles)
    {
        Vector3[] points = CollectDeduplicatedPoints(triangles);
        return BuildRobustConvexHull(points, triangles);
    }

    /// <summary>
    /// Top-down concavity-driven convex decomposition:
    /// splits concave triangle sets (such as archways, doorways, L-walls, corridors, and stairs)
    /// along axis-aligned and principal-axis planes that maximally reduce combined hull volume,
    /// clipping straddling triangles cleanly to the split plane. Already-convex shapes stop immediately as 1 hull.
    /// </summary>
    private static List<KConvexElem> BuildAutoConvexHulls(List<Tri> triangles, int maxHulls)
    {
        List<List<Tri>> clusters = SplitIntoMajorComponents(triangles, maxHulls);
        var clusterData = new List<HullCluster>(clusters.Count);

        foreach (List<Tri> clusterTris in clusters)
        {
            if (TryCreateHullCluster(clusterTris) is { } cluster)
                clusterData.Add(cluster);
        }

        if (clusterData.Count == 0)
            return [BuildSingleConvexHull(triangles)];

        // Iteratively split the cluster whose best plane cut yields the largest absolute volume reduction,
        // stopping once no split saves meaningful empty space or maxHulls is reached.
        const double MinRelativeSavings = 0.14;
        const int MaxSplitDepth = 10;

        while (clusterData.Count < maxHulls)
        {
            int bestClusterIdx = -1;
            double bestAbsoluteSavings = 0;
            HullCluster bestLeft = null;
            HullCluster bestRight = null;

            for (int i = 0; i < clusterData.Count; i++)
            {
                HullCluster c = clusterData[i];
                if (c.SplitEvaluated)
                {
                    if (c.BestSavings > bestAbsoluteSavings && c.BestLeft is not null && c.BestRight is not null)
                    {
                        bestAbsoluteSavings = c.BestSavings;
                        bestClusterIdx = i;
                        bestLeft = c.BestLeft;
                        bestRight = c.BestRight;
                    }
                    continue;
                }

                c.SplitEvaluated = true;
                if (c.Depth >= MaxSplitDepth || c.Triangles.Count < 4 || c.Volume <= 1.0)
                    continue;

                if (TryFindBestSplit(c, MinRelativeSavings, out HullCluster left, out HullCluster right, out double savings))
                {
                    c.BestLeft = left;
                    c.BestRight = right;
                    c.BestSavings = savings;
                    if (savings > bestAbsoluteSavings)
                    {
                        bestAbsoluteSavings = savings;
                        bestClusterIdx = i;
                        bestLeft = left;
                        bestRight = right;
                    }
                }
            }

            if (bestClusterIdx < 0 || bestLeft is null || bestRight is null)
                break;

            clusterData[bestClusterIdx] = bestLeft;
            clusterData.Add(bestRight);
        }

        var result = new List<KConvexElem>(clusterData.Count);
        foreach (HullCluster cluster in clusterData)
        {
            if (cluster.Hull is not null)
                result.Add(cluster.Hull);
        }

        return result.Count > 0 ? result : [BuildSingleConvexHull(triangles)];
    }

    private sealed class HullCluster
    {
        public List<Tri> Triangles { get; init; }
        public Vector3 Min { get; init; }
        public Vector3 Max { get; init; }
        public KConvexElem Hull { get; init; }
        public double Volume { get; init; }
        public int Depth { get; init; }
        public bool SplitEvaluated { get; set; }
        public HullCluster BestLeft { get; set; }
        public HullCluster BestRight { get; set; }
        public double BestSavings { get; set; }
    }

    private static HullCluster TryCreateHullCluster(List<Tri> triangles, int depth = 0)
    {
        if (triangles is not { Count: > 0 })
            return null;

        (Vector3 min, Vector3 max) = ComputeBounds(triangles);
        Vector3[] points = CollectDeduplicatedPoints(triangles);
        KConvexElem hull = BuildRobustConvexHull(points, triangles);
        if (hull is null)
            return null;

        return new HullCluster
        {
            Triangles = triangles,
            Min = min,
            Max = max,
            Hull = hull,
            Volume = ComputeConvexElemVolume(hull),
            Depth = depth
        };
    }

    private static bool TryFindBestSplit(
        HullCluster cluster,
        double minRelativeSavings,
        out HullCluster bestLeft,
        out HullCluster bestRight,
        out double bestSavings)
    {
        bestLeft = null;
        bestRight = null;
        bestSavings = 0;

        Vector3 extent = cluster.Max - cluster.Min;
        float maxExtent = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
        if (maxExtent < MinHullThickness * 2f)
            return false;

        // Candidate split directions: the 3 world axes (captures virtually all architectural
        // doorways, arches, L-walls, corridors, stairs, and crates) plus 2 diagonal axes in XY.
        ReadOnlySpan<Vector3> axes =
        [
            Vector3.UnitX,
            Vector3.UnitY,
            Vector3.UnitZ,
            Vector3.Normalize(new Vector3(1, 1, 0)),
            Vector3.Normalize(new Vector3(1, -1, 0))
        ];

        // Evaluate candidate cut fractions along each axis using fast AABB/quantized hull volume,
        // then verify the winning split with exact KConvexElem hulls.
        Vector3 bestAxis = default;
        float bestPlaneD = 0;
        double bestEstimatedSavings = 0;

        const int SampleBins = 9;
        Span<float> candidates = stackalloc float[SampleBins];
        for (int a = 0; a < axes.Length; a++)
        {
            Vector3 axis = axes[a];
            float minProj = float.PositiveInfinity;
            float maxProj = float.NegativeInfinity;
            foreach (Tri t in cluster.Triangles)
            {
                float pa = Vector3.Dot(t.A, axis);
                float pb = Vector3.Dot(t.B, axis);
                float pc = Vector3.Dot(t.C, axis);
                float tMin = MathF.Min(pa, MathF.Min(pb, pc));
                float tMax = MathF.Max(pa, MathF.Max(pb, pc));
                if (tMin < minProj) minProj = tMin;
                if (tMax > maxProj) maxProj = tMax;
            }

            float span = maxProj - minProj;
            if (span < MinHullThickness * 2f)
                continue;

            for (int s = 0; s < SampleBins; s++)
            {
                candidates[s] = minProj + span * ((s + 1f) / (SampleBins + 1f));
            }

            foreach (float planeD in candidates)
            {
                (Vector3 lMin, Vector3 lMax, int lCount, Vector3 rMin, Vector3 rMax, int rCount) =
                    EstimateSplitBounds(cluster.Triangles, axis, planeD);
                if (lCount < 2 || rCount < 2)
                    continue;

                double estLeftVol = BoxVolume(lMin, lMax);
                double estRightVol = BoxVolume(rMin, rMax);
                double wholeBoxVol = BoxVolume(cluster.Min, cluster.Max);
                double referenceVol = Math.Min(cluster.Volume, wholeBoxVol);
                if (referenceVol <= 1.0)
                    continue;

                // Prefer splits whose combined child bounds shrink substantially vs the parent.
                double estSavings = cluster.Volume - (estLeftVol + estRightVol);
                if (estSavings > bestEstimatedSavings)
                {
                    bestEstimatedSavings = estSavings;
                    bestAxis = axis;
                    bestPlaneD = planeD;
                }
            }
        }

        // Also try exact median/concavity cuts on the 3 primary axes if box estimation was tight
        // (e.g. a hollow diagonal or rotated L-shape where AABB overestimates child hulls).
        var splitsToVerify = new List<(Vector3 Axis, float D)>(4);
        if (bestEstimatedSavings > 0)
        {
            splitsToVerify.Add((bestAxis, bestPlaneD));
        }

        // Always test mid-splits along the longest 2 axes in case child convex hulls are much tighter than their AABBs.
        int[] orderedAxes = [0, 1, 2];
        Array.Sort(orderedAxes, (i, j) => GetAxis(extent, j).CompareTo(GetAxis(extent, i)));
        for (int k = 0; k < 2; k++)
        {
            int axIdx = orderedAxes[k];
            if (GetAxis(extent, axIdx) < MinHullThickness * 2f) continue;
            Vector3 ax = axIdx == 0 ? Vector3.UnitX : axIdx == 1 ? Vector3.UnitY : Vector3.UnitZ;
            float mid = (GetAxis(cluster.Min, axIdx) + GetAxis(cluster.Max, axIdx)) * 0.5f;
            if (!splitsToVerify.Any(s => s.Axis == ax && MathF.Abs(s.D - mid) < 0.5f))
                splitsToVerify.Add((ax, mid));
        }

        foreach (var (axis, planeD) in splitsToVerify)
        {
            SplitTrianglesByPlane(cluster.Triangles, axis, planeD, out List<Tri> leftTris, out List<Tri> rightTris);
            if (leftTris.Count < 2 || rightTris.Count < 2)
                continue;

            HullCluster left = TryCreateHullCluster(leftTris, cluster.Depth + 1);
            HullCluster right = TryCreateHullCluster(rightTris, cluster.Depth + 1);
            if (left is null || right is null)
                continue;

            double savings = cluster.Volume - (left.Volume + right.Volume);
            if (savings > bestSavings && savings >= cluster.Volume * minRelativeSavings)
            {
                bestSavings = savings;
                bestLeft = left;
                bestRight = right;
            }
        }

        return bestLeft is not null && bestRight is not null;
    }

    private static (Vector3 LMin, Vector3 LMax, int LCount, Vector3 RMin, Vector3 RMax, int RCount)
        EstimateSplitBounds(List<Tri> triangles, Vector3 normal, float planeD)
    {
        Vector3 lMin = new(float.PositiveInfinity), lMax = new(float.NegativeInfinity);
        Vector3 rMin = new(float.PositiveInfinity), rMax = new(float.NegativeInfinity);
        int lCount = 0, rCount = 0;
        const float eps = 1e-3f;

        foreach (Tri t in triangles)
        {
            float da = Vector3.Dot(t.A, normal) - planeD;
            float db = Vector3.Dot(t.B, normal) - planeD;
            float dc = Vector3.Dot(t.C, normal) - planeD;

            if (da <= eps && db <= eps && dc <= eps)
            {
                ExpandBounds(ref lMin, ref lMax, t.A);
                ExpandBounds(ref lMin, ref lMax, t.B);
                ExpandBounds(ref lMin, ref lMax, t.C);
                lCount++;
            }
            else if (da >= -eps && db >= -eps && dc >= -eps)
            {
                ExpandBounds(ref rMin, ref rMax, t.A);
                ExpandBounds(ref rMin, ref rMax, t.B);
                ExpandBounds(ref rMin, ref rMax, t.C);
                rCount++;
            }
            else
            {
                // Straddling triangle: clip its vertices so bounds stay exact at the cut plane.
                AccumulateClippedVertex(t.A, da, t.B, db, ref lMin, ref lMax, ref rMin, ref rMax);
                AccumulateClippedVertex(t.B, db, t.C, dc, ref lMin, ref lMax, ref rMin, ref rMax);
                AccumulateClippedVertex(t.C, dc, t.A, da, ref lMin, ref lMax, ref rMin, ref rMax);
                lCount++;
                rCount++;
            }
        }

        return (lMin, lMax, lCount, rMin, rMax, rCount);
    }

    private static void AccumulateClippedVertex(
        Vector3 p0, float d0, Vector3 p1, float d1,
        ref Vector3 lMin, ref Vector3 lMax, ref Vector3 rMin, ref Vector3 rMax)
    {
        if (d0 <= 0) ExpandBounds(ref lMin, ref lMax, p0);
        if (d0 >= 0) ExpandBounds(ref rMin, ref rMax, p0);
        if ((d0 < 0 && d1 > 0) || (d0 > 0 && d1 < 0))
        {
            float t = Math.Clamp(d0 / (d0 - d1), 0f, 1f);
            Vector3 mid = Vector3.Lerp(p0, p1, t);
            ExpandBounds(ref lMin, ref lMax, mid);
            ExpandBounds(ref rMin, ref rMax, mid);
        }
    }

    private static void SplitTrianglesByPlane(
        List<Tri> triangles, Vector3 normal, float planeD,
        out List<Tri> left, out List<Tri> right)
    {
        left = new List<Tri>(triangles.Count / 2 + 4);
        right = new List<Tri>(triangles.Count / 2 + 4);
        const float eps = 1e-3f;

        Span<Vector3> poly = stackalloc Vector3[3];
        Span<float> dists = stackalloc float[3];
        Span<Vector3> leftVerts = stackalloc Vector3[4];
        Span<Vector3> rightVerts = stackalloc Vector3[4];

        foreach (Tri tri in triangles)
        {
            float da = Vector3.Dot(tri.A, normal) - planeD;
            float db = Vector3.Dot(tri.B, normal) - planeD;
            float dc = Vector3.Dot(tri.C, normal) - planeD;

            if (da <= eps && db <= eps && dc <= eps)
            {
                left.Add(tri);
                continue;
            }
            if (da >= -eps && db >= -eps && dc >= -eps)
            {
                right.Add(tri);
                continue;
            }

            poly[0] = tri.A; poly[1] = tri.B; poly[2] = tri.C;
            dists[0] = da; dists[1] = db; dists[2] = dc;
            int lCount = 0, rCount = 0;

            for (int i = 0; i < 3; i++)
            {
                int next = (i + 1) % 3;
                Vector3 v0 = poly[i], v1 = poly[next];
                float d0 = dists[i], d1 = dists[next];
                bool inLeft0 = d0 <= 0f;
                bool inLeft1 = d1 <= 0f;

                if (inLeft0) leftVerts[lCount++] = v0;
                else rightVerts[rCount++] = v0;

                if (inLeft0 != inLeft1 && MathF.Abs(d0 - d1) > 1e-6f)
                {
                    float t = Math.Clamp(d0 / (d0 - d1), 0f, 1f);
                    Vector3 cut = Vector3.Lerp(v0, v1, t);
                    leftVerts[lCount++] = cut;
                    rightVerts[rCount++] = cut;
                }
            }

            AppendPolygonAsTriangles(leftVerts[..lCount], left);
            AppendPolygonAsTriangles(rightVerts[..rCount], right);
        }
    }

    private static void AppendPolygonAsTriangles(ReadOnlySpan<Vector3> verts, List<Tri> output)
    {
        if (verts.Length < 3) return;
        for (int i = 1; i + 1 < verts.Length; i++)
        {
            Vector3 a = verts[0], b = verts[i], c = verts[i + 1];
            if (Vector3.Cross(b - a, c - a).LengthSquared() >= 1e-8f)
                output.Add(new Tri(a, b, c));
        }
    }

    /// <summary>
    /// Groups triangles into spatial connected components by welded vertices, merging tiny
    /// detached details into the nearest major component so small bolts/rivets don't consume hulls.
    /// </summary>
    private static List<List<Tri>> SplitIntoMajorComponents(List<Tri> triangles, int maxComponents)
    {
        int n = triangles.Count;
        if (n <= 4 || maxComponents <= 1)
            return [triangles];

        int[] parent = new int[n];
        for (int i = 0; i < n; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) parent[ra] = rb;
        }

        var vertOwner = new Dictionary<(long, long, long), int>(n);
        for (int i = 0; i < n; i++)
        {
            Tri t = triangles[i];
            ConnectVertex(QuantizeKey(t.A), i, vertOwner, Union);
            ConnectVertex(QuantizeKey(t.B), i, vertOwner, Union);
            ConnectVertex(QuantizeKey(t.C), i, vertOwner, Union);
        }

        var groups = new Dictionary<int, List<Tri>>();
        for (int i = 0; i < n; i++)
        {
            int root = Find(i);
            if (!groups.TryGetValue(root, out List<Tri> list))
            {
                list = [];
                groups[root] = list;
            }
            list.Add(triangles[i]);
        }

        if (groups.Count <= 1)
            return [triangles];

        // Compute AABB volume and centroid of each component; merge tiny or excess components into nearest major ones.
        var compInfos = groups.Values
            .Select(list =>
            {
                (Vector3 min, Vector3 max) = ComputeBounds(list);
                return (Triangles: list, Min: min, Max: max, Center: (min + max) * 0.5f, Vol: BoxVolume(min, max));
            })
            .OrderByDescending(c => c.Vol)
            .ToList();

        double totalVol = compInfos.Sum(c => c.Vol);
        int keepLimit = Math.Max(1, Math.Min(maxComponents, 8));
        var major = new List<(List<Tri> Triangles, Vector3 Center)>(keepLimit);

        for (int i = 0; i < compInfos.Count; i++)
        {
            var c = compInfos[i];
            bool isMajor = major.Count == 0 || (major.Count < keepLimit && c.Vol >= totalVol * 0.03);
            if (isMajor)
            {
                major.Add((c.Triangles, c.Center));
            }
            else
            {
                int nearest = 0;
                float bestDist = float.PositiveInfinity;
                for (int m = 0; m < major.Count; m++)
                {
                    float d = Vector3.DistanceSquared(c.Center, major[m].Center);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        nearest = m;
                    }
                }
                major[nearest].Triangles.AddRange(c.Triangles);
            }
        }

        // Only keep separate components if separating them actually saves bounding volume over a single combined hull.
        if (major.Count > 1)
        {
            (Vector3 allMin, Vector3 allMax) = ComputeBounds(triangles);
            double wholeBoxVol = BoxVolume(allMin, allMax);
            double splitBoxVol = major.Sum(m =>
            {
                (Vector3 min, Vector3 max) = ComputeBounds(m.Triangles);
                return BoxVolume(min, max);
            });
            if (splitBoxVol >= wholeBoxVol * 0.92)
                return [triangles];
        }

        return major.Select(m => m.Triangles).ToList();
    }

    private static void ConnectVertex((long, long, long) key, int triIndex, Dictionary<(long, long, long), int> owner, Action<int, int> union)
    {
        if (owner.TryGetValue(key, out int existing))
            union(existing, triIndex);
        else
            owner[key] = triIndex;
    }

    private static KConvexElem BuildRobustConvexHull(Vector3[] points, List<Tri> triangles)
    {
        (Vector3 min, Vector3 max) = ComputeBounds(triangles);
        Vector3 span = max - min;
        bool isFlatOrThin = span.X < MinHullThickness || span.Y < MinHullThickness || span.Z < MinHullThickness;

        if (!isFlatOrThin && points.Length >= 4)
        {
            if (TryBuildKConvexElem(points) is { } direct)
                return direct;

            // If point cloud was too dense for pure-managed fallback (>256 hull vertices),
            // reduce to directional extremes (26-DOP / 66-direction extremes) and build a crisp enclosing hull.
            Vector3[] reduced = ExtractExtremePoints(points);
            if (reduced.Length >= 4 && TryBuildKConvexElem(reduced) is { } reducedHull)
                return reducedHull;
        }

        (Vector3 paddedMin, Vector3 paddedMax) = EnsureMinimumBounds(min, max, MinHullThickness);
        Vector3[] boxCorners = BuildBoxVertices(paddedMin, paddedMax);
        return TryBuildKConvexElem(boxCorners) ?? ConvexVolumeGeometry.BuildHull(boxCorners);
    }

    private static KConvexElem TryBuildKConvexElem(Vector3[] vertices)
    {
        if (vertices is not { Length: >= 4 })
            return null;

        try
        {
            KConvexElem elem = KConvexElem.CreateFromHull(vertices);
            if (elem.VertexData.Count >= 4 && elem.FaceTriData.Count >= 12 && elem.FacePlaneData.Count >= 4)
                return elem;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to pure-managed convex hull builder when PhysX DLLs are unavailable.
        }

        try
        {
            KConvexElem fallback = ConvexVolumeGeometry.BuildHull(vertices);
            if (fallback.VertexData.Count >= 4 && fallback.FaceTriData.Count >= 12 && fallback.FacePlaneData.Count >= 4)
                return fallback;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }

        return null;
    }

    /// <summary>
    /// Selects extremal vertices along 26 cardinal/edge/corner directions (guaranteed <= 52 vertices,
    /// well within PhysX's 256-vertex convex hull limit) for high-poly curved meshes when PhysX is unavailable.
    /// </summary>
    private static Vector3[] ExtractExtremePoints(Vector3[] points)
    {
        var selected = new HashSet<int>();
        for (int x = -1; x <= 1; x++)
        {
            for (int y = -1; y <= 1; y++)
            {
                for (int z = -1; z <= 1; z++)
                {
                    if (x == 0 && y == 0 && z == 0) continue;
                    Vector3 dir = new(x, y, z);
                    int bestIdx = 0;
                    float bestDot = float.NegativeInfinity;
                    for (int i = 0; i < points.Length; i++)
                    {
                        float dot = Vector3.Dot(points[i], dir);
                        if (dot > bestDot)
                        {
                            bestDot = dot;
                            bestIdx = i;
                        }
                    }
                    selected.Add(bestIdx);
                }
            }
        }

        var result = new Vector3[selected.Count];
        int k = 0;
        foreach (int idx in selected)
            result[k++] = points[idx];
        return result;
    }

    private static double ComputeConvexElemVolume(KConvexElem hull)
    {
        if (hull?.VertexData is not { Count: >= 4 } verts || hull.FaceTriData is not { Count: >= 12 } tris)
            return 0;

        Vector3 pivot = verts[0];
        double signed6Vol = 0;
        for (int i = 0; i + 2 < tris.Count; i += 3)
        {
            int ia = tris[i], ib = tris[i + 1], ic = tris[i + 2];
            if ((uint)ia >= verts.Count || (uint)ib >= verts.Count || (uint)ic >= verts.Count)
                continue;

            Vector3 a = verts[ia] - pivot;
            Vector3 b = verts[ib] - pivot;
            Vector3 c = verts[ic] - pivot;
            signed6Vol += Vector3.Dot(a, Vector3.Cross(b, c));
        }

        return Math.Abs(signed6Vol) / 6.0;
    }

    private static Vector3[] CollectDeduplicatedPoints(List<Tri> triangles)
    {
        var seen = new HashSet<(long, long, long)>(triangles.Count);
        var points = new List<Vector3>(triangles.Count);

        void TryAdd(Vector3 p)
        {
            if (seen.Add(QuantizeKey(p)))
                points.Add(p);
        }

        foreach (Tri t in triangles)
        {
            TryAdd(t.A);
            TryAdd(t.B);
            TryAdd(t.C);
        }

        return [.. points];
    }

    private static (long, long, long) QuantizeKey(Vector3 p) =>
        ((long)MathF.Round(p.X * 20f), (long)MathF.Round(p.Y * 20f), (long)MathF.Round(p.Z * 20f));

    private static (Vector3 Min, Vector3 Max) ComputeBounds(List<Tri> triangles)
    {
        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        foreach (Tri t in triangles)
        {
            ExpandBounds(ref min, ref max, t.A);
            ExpandBounds(ref min, ref max, t.B);
            ExpandBounds(ref min, ref max, t.C);
        }
        return (min, max);
    }

    private static void ExpandBounds(ref Vector3 min, ref Vector3 max, Vector3 p)
    {
        min = Vector3.Min(min, p);
        max = Vector3.Max(max, p);
    }

    private static (Vector3 Min, Vector3 Max) EnsureMinimumBounds(Vector3 min, Vector3 max, float minThickness)
    {
        Vector3 span = max - min;
        if (span.X < minThickness)
        {
            float pad = (minThickness - span.X) * 0.5f;
            min.X -= pad;
            max.X += pad;
        }
        if (span.Y < minThickness)
        {
            float pad = (minThickness - span.Y) * 0.5f;
            min.Y -= pad;
            max.Y += pad;
        }
        if (span.Z < minThickness)
        {
            // Keep top surface of flat floor meshes at exact mesh Z by expanding downward.
            min.Z -= minThickness - span.Z;
        }
        return (min, max);
    }

    private static Vector3[] BuildBoxVertices(Vector3 min, Vector3 max) =>
    [
        new(min.X, min.Y, min.Z),
        new(max.X, min.Y, min.Z),
        new(max.X, max.Y, min.Z),
        new(min.X, max.Y, min.Z),
        new(min.X, min.Y, max.Z),
        new(max.X, min.Y, max.Z),
        new(max.X, max.Y, max.Z),
        new(min.X, max.Y, max.Z)
    ];

    private static double BoxVolume(Vector3 min, Vector3 max)
    {
        if (min.X > max.X || min.Y > max.Y || min.Z > max.Z)
            return 0;

        double dx = Math.Max(0, max.X - min.X);
        double dy = Math.Max(0, max.Y - min.Y);
        double dz = Math.Max(0, max.Z - min.Z);
        return dx * dy * dz;
    }

    private static float GetAxis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    #endregion
}
