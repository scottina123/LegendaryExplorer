using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.Unreal.PhysX;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class StaticMeshCollisionHelperTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void GetCollisionStatus_DetectsNoCollision_SimpleCollision_PerTriangle_AndBinaryBodySetup()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("CollisionStatus.pcc", MEGame.LE3);

        ExportEntry noCollision = CreateCubeStaticMesh(pcc, "SM_NoCollision");
        Assert.AreEqual(StaticMeshCollisionStatus.NoCollision, StaticMeshCollisionHelper.GetCollisionStatus(noCollision));
        Assert.AreEqual("No collision", StaticMeshCollisionHelper.GetCollisionSubtitle(noCollision));

        // Empty BodySetup (no AggGeom elements) still counts as NoCollision.
        ExportEntry emptyBody = pcc.CreateExport("RB_BodySetup", "RB_BodySetup", noCollision, indexed: false);
        emptyBody.WriteBinary(RB_BodySetup.Create());
        noCollision.WriteProperty(new ObjectProperty(emptyBody, "BodySetup"));
        Assert.AreEqual(StaticMeshCollisionStatus.NoCollision, StaticMeshCollisionHelper.GetCollisionStatus(noCollision));

        // Adding a BoxElem in AggGeom switches it to HasCollision.
        PropertyCollection boxElemProps = GlobalUnrealObjectInfo.getDefaultStructValue(MEGame.LE3, "KBoxElem", true, pcc);
        emptyBody.WriteProperty(new StructProperty("KAggregateGeom", new PropertyCollection
        {
            new ArrayProperty<StructProperty>("BoxElems")
            {
                new("KBoxElem", boxElemProps)
            }
        }, "AggGeom"));
        Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, StaticMeshCollisionHelper.GetCollisionStatus(noCollision));
        Assert.AreEqual("Has collision", StaticMeshCollisionHelper.GetCollisionSubtitle(noCollision));
        Assert.AreEqual("1 box", StaticMeshCollisionHelper.GetCollisionSummary(noCollision));

        // Binary-only BodySetup reference (no BodySetup property) is also detected via fast 4-byte binary peek.
        ExportEntry binaryOnly = CreateCubeStaticMesh(pcc, "SM_BinaryBodySetup");
        ExportEntry binaryBody = pcc.CreateExport("RB_BodySetup", "RB_BodySetup", binaryOnly, indexed: false);
        PropertyCollection sphereElemProps = GlobalUnrealObjectInfo.getDefaultStructValue(MEGame.LE3, "KSphereElem", true, pcc);
        binaryBody.WritePropertiesAndBinary(new PropertyCollection
        {
            new StructProperty("KAggregateGeom", new PropertyCollection
            {
                new ArrayProperty<StructProperty>("SphereElems")
                {
                    new("KSphereElem", sphereElemProps)
                }
            }, "AggGeom")
        }, RB_BodySetup.Create());
        StaticMesh binMesh = ObjectBinary.From<StaticMesh>(binaryOnly);
        binMesh.BodySetup = binaryBody.UIndex;
        binaryOnly.WriteBinary(binMesh);
        Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, StaticMeshCollisionHelper.GetCollisionStatus(binaryOnly));

        // Per-triangle collision when UseSimpleBoxCollision is explicitly false (case-insensitive for LE1/LE2).
        ExportEntry perTri = CreateCubeStaticMesh(pcc, "SM_PerTri");
        perTri.WriteProperty(new BoolProperty(false, "UseSimpleboxCollision"));
        Assert.AreEqual(StaticMeshCollisionStatus.PerTriangle, StaticMeshCollisionHelper.GetCollisionStatus(perTri));
        Assert.AreEqual("Has collision (per-triangle)", StaticMeshCollisionHelper.GetCollisionSubtitle(perTri));

        // Non-StaticMesh exports return Unknown / null.
        ExportEntry skel = pcc.CreateExport("SKM_Test", "SkeletalMesh", indexed: false);
        Assert.AreEqual(StaticMeshCollisionStatus.Unknown, StaticMeshCollisionHelper.GetCollisionStatus(skel));
        Assert.IsNull(StaticMeshCollisionHelper.GetCollisionSubtitle(skel));
    }

    [TestMethod]
    [DataRow(MEGame.ME1)]
    [DataRow(MEGame.ME2)]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void GenerateCollision_BoundingBox_CreatesValidBodySetupAcrossGames(MEGame game)
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("GenBox.pcc", game);
        ExportEntry mesh = CreateCubeStaticMesh(pcc, "SM_Box");

        StaticMeshCollisionGenerationResult result = StaticMeshCollisionHelper.GenerateCollision(
            mesh, StaticMeshCollisionMode.BoundingBox);

        Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, result.Status);
        Assert.AreEqual(1, result.HullCount);
        Assert.IsTrue(result.CreatedBodySetup);
        Assert.IsNotNull(result.BodySetupExport);
        Assert.AreSame(mesh, result.BodySetupExport.Parent);
        Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, StaticMeshCollisionHelper.GetCollisionStatus(mesh));
        Assert.AreEqual(result.BodySetupExport.UIndex, mesh.GetProperty<ObjectProperty>("BodySetup")?.Value);
        Assert.AreEqual(result.BodySetupExport.UIndex, ObjectBinary.From<StaticMesh>(mesh).BodySetup);
        Assert.IsTrue(mesh.GetProperty<BoolProperty>("UseSimpleBoxCollision")?.Value);
        Assert.IsTrue(mesh.GetProperty<BoolProperty>("UseSimpleRigidBodyCollision")?.Value);

        ArrayProperty<StructProperty> hulls = result.BodySetupExport
            .GetProperty<StructProperty>("AggGeom")
            ?.GetProp<ArrayProperty<StructProperty>>("ConvexElems");
        Assert.IsNotNull(hulls);
        Assert.HasCount(1, hulls);
        Assert.IsGreaterThanOrEqualTo(8, hulls[0].GetProp<ArrayProperty<StructProperty>>("VertexData").Count);
    }

    [TestMethod]
    public void GenerateCollision_AutoConvex_KeepsConvexCubeAsSingleHull_AndDecomposesArchwayWithOpenDoorway()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("GenAutoConvex.pcc", MEGame.LE3);

        // 1. Solid cube stays 1 crisp hull.
        ExportEntry cube = CreateCubeStaticMesh(pcc, "SM_SolidCube");
        StaticMeshCollisionGenerationResult cubeResult = StaticMeshCollisionHelper.GenerateCollision(
            cube, StaticMeshCollisionMode.AutoConvex);
        Assert.AreEqual(1, cubeResult.HullCount);

        // 2. Concave archway (left pillar + right pillar + top lintel, with open central doorway)
        // must decompose into multiple convex hulls leaving the center of the doorway unblocked.
        ExportEntry arch = CreateArchwayStaticMesh(pcc, "SM_Archway");
        StaticMeshCollisionGenerationResult archResult = StaticMeshCollisionHelper.GenerateCollision(
            arch, StaticMeshCollisionMode.AutoConvex, maxHulls: 12);

        Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, archResult.Status);
        Assert.IsGreaterThanOrEqualTo(2, archResult.HullCount, "Archway should decompose into multiple convex hulls.");

        ArrayProperty<StructProperty> hulls = archResult.BodySetupExport
            .GetProperty<StructProperty>("AggGeom")
            ?.GetProp<ArrayProperty<StructProperty>>("ConvexElems");
        Assert.IsNotNull(hulls);
        Assert.AreEqual(archResult.HullCount, hulls.Count);

        // Center of the doorway opening (X=0, Y=0, Z=80) must NOT be inside any generated convex hull.
        Vector3 doorwayCenter = new(0, 0, 80);
        Assert.IsFalse(IsPointInsideAnyHull(doorwayCenter, hulls),
            "Doorway opening should remain clear for actors to pass through.");

        // Solid points inside left pillar, right pillar, and top lintel MUST each be enclosed by a hull.
        Assert.IsTrue(IsPointInsideAnyHull(new Vector3(-110, 0, 80), hulls), "Left pillar should be covered by collision.");
        Assert.IsTrue(IsPointInsideAnyHull(new Vector3(110, 0, 80), hulls), "Right pillar should be covered by collision.");
        Assert.IsTrue(IsPointInsideAnyHull(new Vector3(0, 0, 220), hulls), "Top lintel should be covered by collision.");
    }

    [TestMethod]
    public void GenerateCollision_ReusesOwnedBodySetup_DoesNotClobberSharedBodySetup_AndSupportsPerTriangle()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("GenReuse.pcc", MEGame.LE3);
        ExportEntry mesh = CreateCubeStaticMesh(pcc, "SM_Reuse");

        StaticMeshCollisionGenerationResult first = StaticMeshCollisionHelper.GenerateCollision(
            mesh, StaticMeshCollisionMode.BoundingBox);
        Assert.IsTrue(first.CreatedBodySetup);

        // Regenerating reuses the owned child RB_BodySetup export.
        StaticMeshCollisionGenerationResult second = StaticMeshCollisionHelper.GenerateCollision(
            mesh, StaticMeshCollisionMode.SingleConvexHull);
        Assert.IsFalse(second.CreatedBodySetup);
        Assert.AreEqual(first.BodySetupExport.UIndex, second.BodySetupExport.UIndex);

        // Shared non-child BodySetup is NOT overwritten; a new child export is created instead.
        ExportEntry mesh2 = CreateCubeStaticMesh(pcc, "SM_Shared");
        mesh2.WriteProperty(new ObjectProperty(first.BodySetupExport, "BodySetup"));
        StaticMeshCollisionGenerationResult mesh2Result = StaticMeshCollisionHelper.GenerateCollision(
            mesh2, StaticMeshCollisionMode.BoundingBox);
        Assert.IsTrue(mesh2Result.CreatedBodySetup);
        Assert.AreNotEqual(first.BodySetupExport.UIndex, mesh2Result.BodySetupExport.UIndex);
        Assert.AreSame(mesh2, mesh2Result.BodySetupExport.Parent);

        // Switching to PerTriangle clears BodySetup and rebuilds compact kDOP tree.
        StaticMeshCollisionGenerationResult perTri = StaticMeshCollisionHelper.GenerateCollision(
            mesh, StaticMeshCollisionMode.PerTriangle);
        Assert.AreEqual(StaticMeshCollisionStatus.PerTriangle, perTri.Status);
        Assert.AreEqual(0, ObjectBinary.From<StaticMesh>(mesh).BodySetup);
        Assert.IsNull(mesh.GetProperty<ObjectProperty>("BodySetup"));
        Assert.IsFalse(mesh.GetProperty<BoolProperty>("UseSimpleBoxCollision")?.Value);
        Assert.IsFalse(mesh.GetProperty<BoolProperty>("UseSimpleRigidBodyCollision")?.Value);
        Assert.IsNotEmpty(ObjectBinary.From<StaticMesh>(mesh).kDOPTreeME3UDKLE.Triangles);
    }

    [TestMethod]
    public void GenerateCollision_FlatFloorPlane_PadsThicknessDownward_AndInvalidatesLevelCache()
    {
        using IMEPackage pcc = MEPackageHandler.CreateMemoryEmptyPackage("GenFlat.pcc", MEGame.LE3);
        ExportEntry floor = CreateFlatFloorStaticMesh(pcc, "SM_FlatFloor", z: 100f);

        // Add a Level with a stale cached physics entry for this mesh.
        ExportEntry levelExport = pcc.CreateExport("PersistentLevel", "Level", indexed: false);
        Level level = Level.Create(MEGame.LE3);
        level.CachedPhysSMDataMap.Add(floor.UIndex, new CachedPhysSMData { Scale3D = Vector3.One, CachedDataIndex = 0 });
        level.CachedPhysSMDataStore.Add(new KCachedConvexData { CachedConvexElements = [] });
        levelExport.WriteBinary(level);

        StaticMeshCollisionGenerationResult result = StaticMeshCollisionHelper.GenerateCollision(
            floor, StaticMeshCollisionMode.AutoConvex);

        Assert.AreEqual(StaticMeshCollisionStatus.HasCollision, result.Status);
        Assert.AreEqual(1, result.HullCount);

        StructProperty elemBox = result.BodySetupExport
            .GetProperty<StructProperty>("AggGeom")
            .GetProp<ArrayProperty<StructProperty>>("ConvexElems")[0]
            .GetProp<StructProperty>("ElemBox");
        Vector3 max = CommonStructs.GetVector3(elemBox.GetProp<StructProperty>("Max"));
        Vector3 min = CommonStructs.GetVector3(elemBox.GetProp<StructProperty>("Min"));
        Assert.AreEqual(100f, max.Z, 0.01f, "Top walkable surface Z should stay at exact mesh Z.");
        Assert.IsLessThan(99f, min.Z, "Thin floor should be padded downward.");

        Level updatedLevel = levelExport.GetBinaryData<Level>();
        Assert.IsFalse(updatedLevel.CachedPhysSMDataMap.ContainsKey(floor.UIndex),
            "Stale CachedPhysSMDataMap entries for the regenerated StaticMesh should be cleared.");
    }

    private static bool IsPointInsideAnyHull(Vector3 point, ArrayProperty<StructProperty> hulls)
    {
        foreach (StructProperty hull in hulls)
        {
            ArrayProperty<StructProperty> planes = hull.GetProp<ArrayProperty<StructProperty>>("FacePlaneData");
            if (planes is null || planes.Count < 4) continue;
            bool inside = true;
            foreach (StructProperty planeProp in planes)
            {
                float x = planeProp.GetProp<FloatProperty>("X").Value;
                float y = planeProp.GetProp<FloatProperty>("Y").Value;
                float z = planeProp.GetProp<FloatProperty>("Z").Value;
                float w = planeProp.GetProp<FloatProperty>("W").Value;
                if (x * point.X + y * point.Y + z * point.Z - w > 0.05f)
                {
                    inside = false;
                    break;
                }
            }
            if (inside) return true;
        }
        return false;
    }

    private static ExportEntry CreateCubeStaticMesh(IMEPackage pcc, string name)
    {
        var verts = new List<Vector3>();
        var indices = new List<ushort>();
        AppendBoxGeometry(verts, indices, new Vector3(-50, -50, 0), new Vector3(50, 50, 100));
        return BuildStaticMeshExport(pcc, name, [.. verts], [.. indices]);
    }

    private static ExportEntry CreateArchwayStaticMesh(IMEPackage pcc, string name)
    {
        var verts = new List<Vector3>();
        var indices = new List<ushort>();
        // Left pillar: X in [-140, -80], Y in [-30, 30], Z in [0, 200]
        AppendBoxGeometry(verts, indices, new Vector3(-140, -30, 0), new Vector3(-80, 30, 200));
        // Right pillar: X in [80, 140], Y in [-30, 30], Z in [0, 200]
        AppendBoxGeometry(verts, indices, new Vector3(80, -30, 0), new Vector3(140, 30, 200));
        // Top lintel: X in [-140, 140], Y in [-30, 30], Z in [200, 250]
        AppendBoxGeometry(verts, indices, new Vector3(-140, -30, 200), new Vector3(140, 30, 250));
        return BuildStaticMeshExport(pcc, name, [.. verts], [.. indices]);
    }

    private static ExportEntry CreateFlatFloorStaticMesh(IMEPackage pcc, string name, float z)
    {
        Vector3[] verts =
        [
            new(-100, -100, z),
            new(100, -100, z),
            new(100, 100, z),
            new(-100, 100, z)
        ];
        ushort[] indices = [0, 1, 2, 0, 2, 3];
        return BuildStaticMeshExport(pcc, name, verts, indices);
    }

    private static void AppendBoxGeometry(List<Vector3> verts, List<ushort> indices, Vector3 min, Vector3 max)
    {
        ushort baseIdx = (ushort)verts.Count;
        verts.AddRange([
            new(min.X, min.Y, min.Z),
            new(max.X, min.Y, min.Z),
            new(max.X, max.Y, min.Z),
            new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z),
            new(max.X, min.Y, max.Z),
            new(max.X, max.Y, max.Z),
            new(min.X, max.Y, max.Z)
        ]);
        ushort[] boxTris =
        [
            0, 2, 1, 0, 3, 2, // -Z
            4, 5, 6, 4, 6, 7, // +Z
            0, 1, 5, 0, 5, 4, // -Y
            2, 3, 7, 2, 7, 6, // +Y
            0, 4, 7, 0, 7, 3, // -X
            1, 2, 6, 1, 6, 5  // +X
        ];
        foreach (ushort i in boxTris)
            indices.Add((ushort)(baseIdx + i));
    }

    private static ExportEntry BuildStaticMeshExport(IMEPackage pcc, string name, Vector3[] verts, ushort[] indices)
    {
        ExportEntry export = pcc.CreateExport(name, "StaticMesh", indexed: false);
        var sm = StaticMesh.Create();
        var fullVerts = new StaticMeshVertexBuffer.StaticMeshFullVertex[verts.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            fullVerts[i] = new StaticMeshVertexBuffer.StaticMeshFullVertex
            {
                TangentX = new PackedNormal(255, 128, 128, 128),
                TangentZ = new PackedNormal(128, 128, 255, 255),
                HalfPrecisionUVs = [new Vector2DHalf(0, 0)]
            };
        }

        var lod = new StaticMeshRenderData
        {
            RawTriangles = [],
            Elements =
            [
                new StaticMeshElement
                {
                    EnableCollision = true,
                    OldEnableCollision = true,
                    bEnableShadowCasting = true,
                    FirstIndex = 0,
                    NumTriangles = (uint)(indices.Length / 3),
                    MinVertexIndex = 0,
                    MaxVertexIndex = (uint)(verts.Length - 1),
                    MaterialIndex = 0,
                    Fragments = [new FragmentRange(0, indices.Length / 3)]
                }
            ],
            PositionVertexBuffer = new PositionVertexBuffer
            {
                Stride = 12,
                NumVertices = (uint)verts.Length,
                VertexData = verts
            },
            VertexBuffer = new StaticMeshVertexBuffer
            {
                NumTexCoords = 1,
                NumVertices = (uint)verts.Length,
                bUseFullPrecisionUVs = false,
                VertexData = fullVerts
            },
            ColorVertexBuffer = pcc.Game >= MEGame.ME3 ? new ColorVertexBuffer() : null,
            ShadowExtrusionVertexBuffer = new ExtrusionVertexBuffer { Stride = 4, VertexData = [] },
            NumVertices = (uint)verts.Length,
            IndexBuffer = indices,
            WireframeIndexBuffer = [],
            Edges = [],
            ShadowTriangleDoubleSided = [],
            xmlFile = []
        };
        sm.LODModels = [lod];
        if (pcc.Game < MEGame.ME3)
        {
            sm.kDOPTreeME1ME2 = new kDOPTree { Nodes = [], Triangles = [] };
            sm.kDOPTreeME3UDKLE = null;
        }
        export.WriteBinary(sm);
        return export;
    }
}
