using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.PhysX;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class ActorVolumeGeneratorTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    #region Standard Shape Selection Tests

    [TestMethod]
    public void CubeAndRectangularBoxChooseBoxShape()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        var tris = CreateBoxTriangles(new Vector3(100, 200, 300), new Vector3(300, 500, 500));
        var shape = ActorVolumeGeometry.GenerateFromTriangles(tris);

        Assert.AreEqual(StandardVolumeShapeKind.Box, shape.ShapeKind);
        Assert.HasCount(1, shape.Hulls);
        Assert.HasCount(8, shape.Hulls[0].VertexData);
        Assert.IsTrue(Vector3.Distance(new Vector3(200, 350, 400), shape.Origin) < 0.01f);
        Assert.IsTrue(IsPointInsideAnyHull(shape, new Vector3(200, 350, 400)));
        Assert.IsFalse(IsPointInsideAnyHull(shape, new Vector3(50, 350, 400)));
        Assert.IsFalse(IsPointInsideAnyHull(shape, new Vector3(200, 350, 520)));
    }

    [TestMethod]
    public void RotatedRectangularWallProducesAlignedRotatedBox()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        var localTris = CreateBoxTriangles(new Vector3(-200, -20, 0), new Vector3(200, 20, 180));
        Matrix4x4 actorWorld = ActorUtils.ComposeLocalToWorld(
            new Vector3(1000, -500, 200),
            new Rotator(0, 8192, 0), // 45 degrees yaw
            Vector3.One);

        var worldTris = localTris
            .Select(t => (Vector3.Transform(t.A, actorWorld), Vector3.Transform(t.B, actorWorld), Vector3.Transform(t.C, actorWorld)))
            .ToList();

        var shape = ActorVolumeGeometry.GenerateFromTriangles(worldTris, actorWorld);
        Assert.AreEqual(StandardVolumeShapeKind.Box, shape.ShapeKind);
        Assert.HasCount(1, shape.Hulls);
        Assert.HasCount(8, shape.Hulls[0].VertexData);

        // Inside the rotated wall -> solid.
        Assert.IsTrue(IsPointInsideAnyHull(shape, Vector3.Transform(new Vector3(150, 0, 90), actorWorld)));
        // Just beside the rotated wall (would have been inside a world-AABB!) -> NOT solid.
        Assert.IsFalse(IsPointInsideAnyHull(shape, Vector3.Transform(new Vector3(150, 50, 90), actorWorld)));
    }

    [TestMethod]
    public void UprightPillarAndHorizontalPipeChooseCylinderShape()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();

        // Upright pillar (Z axis cylinder, radius 50, height 220)
        var pillarTris = CreateCylinderTriangles(radius: 50f, height: 220f, sides: 24, axis: 2, center: new Vector3(300, -200, 110));
        var pillarShape = ActorVolumeGeometry.GenerateFromTriangles(pillarTris);
        Assert.AreEqual(StandardVolumeShapeKind.Cylinder, pillarShape.ShapeKind);
        Assert.HasCount(1, pillarShape.Hulls);
        Assert.IsTrue(IsPointInsideAnyHull(pillarShape, new Vector3(300, -200, 110)));
        // Corner of bounding box outside the cylinder circle (dx=48, dy=48 -> dist=67.9 > 50) -> NOT blocked!
        Assert.IsFalse(IsPointInsideAnyHull(pillarShape, new Vector3(348, -152, 110)));

        // Horizontal pipe lying along X axis (radius 30, length 300)
        var pipeTris = CreateCylinderTriangles(radius: 30f, height: 300f, sides: 24, axis: 0, center: new Vector3(0, 0, 50));
        var pipeShape = ActorVolumeGeometry.GenerateFromTriangles(pipeTris);
        Assert.AreEqual(StandardVolumeShapeKind.Cylinder, pipeShape.ShapeKind);
        Assert.HasCount(1, pipeShape.Hulls);
        Assert.IsTrue(IsPointInsideAnyHull(pipeShape, new Vector3(0, 0, 50)));
        // Corner outside the pipe's YZ circle -> NOT blocked!
        Assert.IsFalse(IsPointInsideAnyHull(pipeShape, new Vector3(0, 29, 79)));
    }

    [TestMethod]
    public void SlopedRampAndStairsChooseWedgeShape()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        // Pure ramp rising along +X from Z=0 at X=0 to Z=100 at X=200.
        Vector3 p000 = new(0, 0, 0), p100 = new(200, 0, 0), p110 = new(200, 100, 0), p010 = new(0, 100, 0);
        Vector3 p101 = new(200, 0, 100), p111 = new(200, 100, 100);
        List<(Vector3, Vector3, Vector3)> rampTris =
        [
            (p000, p110, p100), (p000, p010, p110),
            (p100, p110, p111), (p100, p111, p101),
            (p000, p101, p111), (p000, p111, p010),
            (p000, p100, p101), (p010, p111, p110)
        ];

        var rampShape = ActorVolumeGeometry.GenerateFromTriangles(rampTris);
        Assert.AreEqual(StandardVolumeShapeKind.Wedge, rampShape.ShapeKind);
        Assert.HasCount(1, rampShape.Hulls);
        Assert.HasCount(6, rampShape.Hulls[0].VertexData);
        Assert.IsTrue(IsPointInsideAnyHull(rampShape, new Vector3(150, 50, 30)));
        Assert.IsFalse(IsPointInsideAnyHull(rampShape, new Vector3(30, 50, 80)));

        // 8-step staircase -> smooth walkable trapezoidal wedge ramp.
        var stairTris = new List<(Vector3, Vector3, Vector3)>();
        for (int step = 0; step < 8; step++)
        {
            float x0 = step * 30f;
            float z1 = (step + 1) * 18f;
            stairTris.AddRange(CreateBoxTriangles(new Vector3(x0, 0, 0), new Vector3(x0 + 30f, 120f, z1)));
        }
        var stairShape = ActorVolumeGeometry.GenerateFromTriangles(stairTris);
        Assert.AreEqual(StandardVolumeShapeKind.Wedge, stairShape.ShapeKind);
        Assert.HasCount(1, stairShape.Hulls);
        Assert.IsFalse(IsPointInsideAnyHull(stairShape, new Vector3(20, 60, 120)));
    }

    [TestMethod]
    public void SphericalBoulderChoosesSphereShape()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        var sphereTris = CreateSphereTriangles(radius: 80f, center: new Vector3(0, 0, 100));
        var shape = ActorVolumeGeometry.GenerateFromTriangles(sphereTris);

        Assert.AreEqual(StandardVolumeShapeKind.Sphere, shape.ShapeKind);
        Assert.HasCount(1, shape.Hulls);
        Assert.IsTrue(IsPointInsideAnyHull(shape, new Vector3(0, 0, 100)));
        // Corner of bounding box (70, 70, 170 -> dist 121 > 80) -> NOT blocked!
        Assert.IsFalse(IsPointInsideAnyHull(shape, new Vector3(70, 70, 170)));
    }

    [TestMethod]
    public void PaperThinWalkableFloorsPadDownwardKeepingExactTopZ()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        const float floorZ = 500f;

        // 1) Rectangular paper-thin floor -> Box padded downward.
        Vector3 a = new(0, 0, floorZ), b = new(300, 0, floorZ), c = new(300, 200, floorZ), d = new(0, 200, floorZ);
        var rectFloor = ActorVolumeGeometry.GenerateFromTriangles([(a, b, c), (a, c, d)]);
        Assert.AreEqual(StandardVolumeShapeKind.Box, rectFloor.ShapeKind);
        Assert.HasCount(1, rectFloor.Hulls);
        float maxRectZ = rectFloor.Hulls[0].VertexData.Max(v => v.Z + rectFloor.Origin.Z);
        float minRectZ = rectFloor.Hulls[0].VertexData.Min(v => v.Z + rectFloor.Origin.Z);
        Assert.AreEqual(floorZ, maxRectZ, 0.05f, "Walkable floor top must remain at exact mesh top Z.");
        Assert.IsTrue(maxRectZ - minRectZ >= 3.9f, "Thin walkable floor must be padded downward so Shepard cannot fall through.");

        // 2) Circular paper-thin platform -> Cylinder padded downward.
        var roundTris = new List<(Vector3, Vector3, Vector3)>();
        const int segs = 24;
        Vector3 center = new(0, 0, floorZ);
        for (int i = 0; i < segs; i++)
        {
            float t0 = i * (2f * MathF.PI / segs);
            float t1 = (i + 1) * (2f * MathF.PI / segs);
            roundTris.Add((center, new Vector3(100f * MathF.Cos(t0), 100f * MathF.Sin(t0), floorZ),
                new Vector3(100f * MathF.Cos(t1), 100f * MathF.Sin(t1), floorZ)));
        }
        var roundFloor = ActorVolumeGeometry.GenerateFromTriangles(roundTris);
        Assert.AreEqual(StandardVolumeShapeKind.Cylinder, roundFloor.ShapeKind);
        Assert.HasCount(1, roundFloor.Hulls);
        float maxRoundZ = roundFloor.Hulls[0].VertexData.Max(v => v.Z + roundFloor.Origin.Z);
        float minRoundZ = roundFloor.Hulls[0].VertexData.Min(v => v.Z + roundFloor.Origin.Z);
        Assert.AreEqual(floorZ, maxRoundZ, 0.05f);
        Assert.IsTrue(maxRoundZ - minRoundZ >= 3.9f);
    }

    #endregion

    #region Package Editor Actor & Component Generation Tests

    [TestMethod]
    [DataRow(MEGame.LE1)]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void StaticMeshActorAndInterpActorGenerateValidColoredBlockingVolume(MEGame game)
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("ActorVolTest.pcc", game);
        ExportEntry level = CreateLevel(package);
        ExportEntry mesh = CreateStaticMeshExport(package, "TestCrate", new Vector3(-50, -50, 0), new Vector3(50, 50, 100));

        foreach (string actorClass in new[] { "StaticMeshActor", "InterpActor" })
        {
            ExportEntry actor = CreateStaticMeshBasedActor(package, level, actorClass, mesh, new Vector3(1000, 2000, 300));
            Assert.IsTrue(ActorVolumeGenerator.IsSupportedExport(actor));

            ExportEntry volume = ActorVolumeGenerator.CreateBlockingVolumeInPackage(actor);

            Assert.AreEqual("BlockingVolume", volume.ClassName);
            Assert.AreEqual(level, volume.Parent);
            Assert.IsTrue(ObjectBinary.From<Level>(level).Actors.Contains(volume.UIndex));

            // Location should be centered on the crate: (1000, 2000, 350).
            Vector3 loc = CommonStructs.GetVector3(volume.GetProperty<StructProperty>(ActorProxy.LocationPropertyName(game)));
            Assert.IsTrue(Vector3.Distance(new Vector3(1000, 2000, 350), loc) < 0.1f);

            // Colors visible via console command & LEX, hidden in normal gameplay.
            Assert.IsTrue(volume.GetProperty<BoolProperty>("bColored")?.Value == true, "BlockingVolume must have bColored=True.");
            var brushColor = volume.GetProperty<StructProperty>("BrushColor");
            Assert.IsNotNull(brushColor, "BlockingVolume must have BrushColor set.");
            Assert.AreEqual((byte)255, brushColor.GetProp<ByteProperty>("A")?.Value);
            Assert.IsNull(volume.GetProperty<BoolProperty>("bHidden"), "Actor bHidden must remain default so console show volumes renders it.");

            ExportEntry brushComp = package.GetUExport(volume.GetProperty<ObjectProperty>("BrushComponent").Value);
            Assert.AreEqual("BrushComponent", brushComp.ClassName);
            Assert.IsNull(brushComp.GetProperty<BoolProperty>("HiddenGame"), "HiddenGame must inherit True from BrushComponent0 archetype.");
            Assert.IsNotNull(brushComp.Archetype);
            Assert.AreEqual("Engine.Default__BlockingVolume.BrushComponent0", brushComp.Archetype.InstancedFullPath);

            // Must have BrushAggGeom convex hulls readable by VolumeShape AND cooked PhysX collision.
            var aggGeom = brushComp.GetProperty<StructProperty>("BrushAggGeom");
            Assert.IsNotNull(aggGeom);
            var volumeShape = VolumeShape.Read(aggGeom);
            Assert.HasCount(1, volumeShape.Pieces, "Generated standard BlockingVolume should be a single clean piece.");

            var cachedElements = ObjectBinary.From<BrushComponent>(brushComp).CachedPhysBrushData.CachedConvexElements;
            Assert.HasCount(1, cachedElements, "BlockingVolume must have cooked PhysX collision data.");
            Assert.AreEqual(BrushComponent.CurrentCachedPhysBrushDataVersion,
                brushComp.GetProperty<IntProperty>("CachedPhysBrushDataVersion")?.Value);
        }
    }

    [TestMethod]
    public void StaticMeshCollectionComponentUsesCollectionWorldTransform()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("SmcaVolTest.pcc", MEGame.LE3);
        ExportEntry level = CreateLevel(package);
        ExportEntry mesh = CreateStaticMeshExport(package, "ColMesh", new Vector3(-25, -25, 0), new Vector3(25, 25, 80));

        ExportEntry smca = package.CreateExport("StaticMeshCollectionActor_0", "StaticMeshCollectionActor", level);
        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", smca);
        smc.WritePropertiesAndBinary([new ObjectProperty(mesh, "StaticMesh")], StaticMeshComponent.Create());

        Matrix4x4 worldTransform = ActorUtils.ComposeLocalToWorld(new Vector3(-400, 900, 120), default, new Vector3(2, 2, 2));
        smca.WriteProperties([new ArrayProperty<ObjectProperty>([new ObjectProperty(smc)], "StaticMeshComponents")]);
        smca.WriteBinary(new StaticMeshCollectionActor
        {
            Export = smca,
            Components = [smc.UIndex],
            LocalToWorldTransforms = [worldTransform]
        });

        Assert.IsTrue(ActorVolumeGenerator.IsSupportedExport(smc));
        Assert.IsFalse(ActorVolumeGenerator.IsSupportedExport(smca), "The collection actor itself should not be treated as a single mesh target.");

        ExportEntry volume = ActorVolumeGenerator.CreateBlockingVolumeInPackage(smc);
        Assert.AreEqual(level, volume.Parent);
        // Mesh Z is 0..80 scaled by 2 => 0..160, translated by +120 => Z 120..280 => center Z = 200.
        Vector3 loc = CommonStructs.GetVector3(volume.GetProperty<StructProperty>("location"));
        Assert.IsTrue(Vector3.Distance(new Vector3(-400, 900, 200), loc) < 0.2f, $"Unexpected volume center {loc}.");
    }

    [TestMethod]
    public void PawnStuntActorAndSkeletalMeshActorCombineAllMeshComponents()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("MultiCompCharTest.pcc", MEGame.LE3);
        ExportEntry level = CreateLevel(package);

        // Separate cylindrical skeletal meshes for body (Z 0..140), head (Z 140..170), hair (Z 165..185), headgear (Z 170..195).
        ExportEntry bodySkm = CreateCylindricalSkeletalMeshExport(package, "BodySkm", radius: 24f, minZ: 0f, maxZ: 140f);
        ExportEntry headSkm = CreateCylindricalSkeletalMeshExport(package, "HeadSkm", radius: 12f, minZ: 140f, maxZ: 170f);
        ExportEntry hairSkm = CreateCylindricalSkeletalMeshExport(package, "HairSkm", radius: 14f, minZ: 165f, maxZ: 185f);
        ExportEntry gearSkm = CreateCylindricalSkeletalMeshExport(package, "GearSkm", radius: 15f, minZ: 170f, maxZ: 195f);

        // 1) BioPawn with Mesh + HeadMesh + m_oHairMesh + m_oHeadGearMesh (attached via ParentAnimComponent).
        ExportEntry pawn = package.CreateExport("BioPawn_0", "BioPawn", level);
        ExportEntry pawnBody = CreateSkeletalMeshComponentExport(package, pawn, "BodySMC", bodySkm, translation: new Vector3(0, 0, -88));
        ExportEntry pawnHead = CreateSkeletalMeshComponentExport(package, pawn, "HeadSMC", headSkm, parentAnim: pawnBody);
        ExportEntry pawnHair = CreateSkeletalMeshComponentExport(package, pawn, "HairSMC", hairSkm, parentAnim: pawnBody);
        ExportEntry pawnGear = CreateSkeletalMeshComponentExport(package, pawn, "GearSMC", gearSkm, parentAnim: pawnBody);
        pawn.WriteProperties([
            CommonStructs.Vector3Prop(new Vector3(500, 600, 100), "location"),
            new ObjectProperty(pawnBody, "Mesh"),
            new ObjectProperty(pawnHead, "HeadMesh"),
            new ObjectProperty(pawnHair, "m_oHairMesh"),
            new ObjectProperty(pawnGear, "m_oHeadGearMesh")
        ]);

        Assert.IsTrue(ActorVolumeGenerator.IsSupportedExport(pawn));
        ExportEntry pawnVolume = ActorVolumeGenerator.CreateBlockingVolumeInPackage(pawn);
        var (pawnMinZ, pawnMaxZ) = GetWorldZRange(pawnVolume);
        // Actor Z=100 + Body translation -88 => Z base = 12. Body..Gear spans 0..195 => world Z 12..207!
        Assert.AreEqual(12f, pawnMinZ, 0.5f, "BioPawn volume should start at feet (BodySMC).");
        Assert.AreEqual(207f, pawnMaxZ, 0.5f, "BioPawn volume should include HeadSMC, HairSMC, and GearSMC.");
        // Cylindrical character meshes should automatically pick a clean 12-sided cylinder (24 vertices).
        Assert.AreEqual(24, GetFirstHullVertexCount(pawnVolume));

        // 2) SFXStuntActor (BodyMesh with implicit default -88 Z offset + HeadMesh + HairMesh + HeadGearMesh).
        ExportEntry stunt = package.CreateExport("SFXStuntActor_0", "SFXStuntActor", level);
        ExportEntry stuntBody = CreateSkeletalMeshComponentExport(package, stunt, "BodyMesh", bodySkm);
        ExportEntry stuntHead = CreateSkeletalMeshComponentExport(package, stunt, "HeadMesh", headSkm, parentAnim: stuntBody);
        ExportEntry stuntHair = CreateSkeletalMeshComponentExport(package, stunt, "HairMesh", hairSkm, parentAnim: stuntBody);
        ExportEntry stuntGear = CreateSkeletalMeshComponentExport(package, stunt, "HeadGearMesh", gearSkm, parentAnim: stuntBody);
        stunt.WriteProperties([
            CommonStructs.Vector3Prop(new Vector3(100, 200, 100), "location"),
            new ObjectProperty(stuntBody, "BodyMesh"),
            new ObjectProperty(stuntHead, "HeadMesh"),
            new ObjectProperty(stuntHair, "HairMesh"),
            new ObjectProperty(stuntGear, "HeadGearMesh")
        ]);

        Assert.IsTrue(ActorVolumeGenerator.IsSupportedExport(stunt));
        ExportEntry stuntVolume = ActorVolumeGenerator.CreateBlockingVolumeInPackage(stunt);
        var (stuntMinZ, stuntMaxZ) = GetWorldZRange(stuntVolume);
        Assert.AreEqual(12f, stuntMinZ, 0.5f, "SFXStuntActor volume should apply default BodyMesh -88 Z offset.");
        Assert.AreEqual(207f, stuntMaxZ, 0.5f, "SFXStuntActor volume should encompass all four skeletal mesh components.");

        // 3) SFXSkeletalMeshActor.
        ExportEntry skmActor = package.CreateExport("SFXSkeletalMeshActor_0", "SFXSkeletalMeshActor", level);
        ExportEntry skmBody = CreateSkeletalMeshComponentExport(package, skmActor, "SkeletalMeshComponent_0", bodySkm);
        ExportEntry skmHead = CreateSkeletalMeshComponentExport(package, skmActor, "HeadMesh", headSkm, parentAnim: skmBody);
        ExportEntry skmHair = CreateSkeletalMeshComponentExport(package, skmActor, "HairMesh", hairSkm, parentAnim: skmBody);
        ExportEntry skmGear = CreateSkeletalMeshComponentExport(package, skmActor, "HeadGearMesh", gearSkm, parentAnim: skmBody);
        skmActor.WriteProperties([
            CommonStructs.Vector3Prop(new Vector3(0, 0, 50), "location"),
            new ObjectProperty(skmBody, "SkeletalMeshComponent"),
            new ObjectProperty(skmHead, "HeadMesh"),
            new ObjectProperty(skmHair, "HairMesh"),
            new ObjectProperty(skmGear, "HeadGearMesh")
        ]);

        Assert.IsTrue(ActorVolumeGenerator.IsSupportedExport(skmActor));
        ExportEntry skmVolume = ActorVolumeGenerator.CreateBlockingVolumeInPackage(skmActor);
        var (skmMinZ, skmMaxZ) = GetWorldZRange(skmVolume);
        Assert.AreEqual(50f, skmMinZ, 0.5f);
        Assert.AreEqual(245f, skmMaxZ, 0.5f);
    }

    [TestMethod]
    public void PreferUprightNeverChoosesHorizontalCylinderOrWedgeOnWidePose()
    {
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();
        // Simulated T-pose silhouette: narrow X depth (40), wide Y wingspan (132), tall Z height (170).
        // Without PreferUpright, an X-axis horizontal cylinder (a sideways wheel in YZ) could beat Box.
        var tris = new List<(Vector3, Vector3, Vector3)>();
        tris.AddRange(CreateBoxTriangles(new Vector3(-18, -20, 0), new Vector3(18, 20, 170)));
        tris.AddRange(CreateBoxTriangles(new Vector3(-10, -66, 125), new Vector3(10, 66, 145)));

        var shape = ActorVolumeGeometry.GenerateFromTriangles(tris, options: ActorVolumeGeometry.GenerationOptions.Default with { PreferUpright = true });
        Assert.IsTrue(shape.ShapeKind is StandardVolumeShapeKind.Box or StandardVolumeShapeKind.Cylinder);
        Assert.HasCount(1, shape.Hulls);
        // Every hull vertex's Z must be at the top or bottom plane (upright prism, never a sideways rolling wheel).
        var zValues = shape.Hulls[0].VertexData.Select(v => MathF.Round(v.Z, 1)).Distinct().ToList();
        Assert.HasCount(2, zValues, $"Upright shape should only have top and bottom Z planes, got {zValues.Count} distinct Z values.");
    }

    [TestMethod]
    public void RealAnimatedSkeletalMeshActorMatchesPosedPositionAndStaysUpright()
    {
        const string dlcFile = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\BioGame\DLC\DLC_MOD_JamesR\CookedPCConsole\BioD_CitHub_Dock.pcc";
        if (!File.Exists(dlcFile))
        {
            Assert.Inconclusive("DLC_MOD_JamesR BioD_CitHub_Dock.pcc is not present.");
            return;
        }
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();

        using var pcc = MEPackageHandler.OpenMEPackage(dlcFile);
        if (!pcc.TryGetUExport(12332, out ExportEntry skmActor) || skmActor.ClassName != "SFXSkeletalMeshActor")
        {
            Assert.Inconclusive("Expected SFXSkeletalMeshActor export 12332 not found.");
            return;
        }

        using var cache = new PackageCache();
        var (tris, splitRot) = ActorVolumeGenerator.ExtractWorldTrianglesFromExport(skmActor, cache);
        Assert.IsTrue(tris.Count > 0);

        var opts = ActorVolumeGeometry.GenerationOptions.Default with { PreferUpright = true };
        var shape = ActorVolumeGeometry.GenerateFromTriangles(tris, splitRot, opts);

        // With WI_SittingCommunicator (Root at ~<111.7, 4.2, -30.9>), rotated by Yaw=-33792 (~-185.6 deg, facing -X),
        // the sitting character's world origin shifts ~111 units along -X (from -15034 to ~-15140) and sits lower in Z!
        Vector3 actorLoc = CommonStructs.GetVector3(skmActor.GetProperty<StructProperty>("location"));
        float horizontalShift = Vector2.Distance(new Vector2(actorLoc.X, actorLoc.Y), new Vector2(shape.Origin.X, shape.Origin.Y));
        Assert.IsTrue(horizontalShift > 60f, $"Expected sitting animation root offset to shift volume center (was only {horizontalShift:F1} UU from actor location; origin={shape.Origin}, actor={actorLoc}).");

        // Must be upright (only 2 Z planes: bottom and top), NOT a sideways wheel!
        var zPlanes = shape.Hulls[0].VertexData.Select(v => MathF.Round(v.Z, 1)).Distinct().ToList();
        Assert.HasCount(2, zPlanes, $"Generated volume for SFXSkeletalMeshActor must be upright (2 Z planes), got {zPlanes.Count}.");

        // Sitting character width should NOT be the 132 UU T-pose wingspan!
        var verts = shape.Hulls[0].VertexData;
        float spanX = verts.Max(v => v.X) - verts.Min(v => v.X);
        float spanY = verts.Max(v => v.Y) - verts.Min(v => v.Y);
        float maxHorizontalSpan = MathF.Max(spanX, spanY);
        Assert.IsTrue(maxHorizontalSpan < 110f, $"Sitting character should not have T-pose wingspan (got {maxHorizontalSpan:F1} UU).");
    }

    [TestMethod]
    public void FilterAndDeduplicateDropsRedundantChildComponentsAndUnsupportedTypes()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("DedupTest.pcc", MEGame.LE3);
        ExportEntry level = CreateLevel(package);
        ExportEntry mesh = CreateStaticMeshExport(package, "Box", new Vector3(-10, -10, -10), new Vector3(10, 10, 10));
        ExportEntry sma = CreateStaticMeshBasedActor(package, level, "StaticMeshActor", mesh, Vector3.Zero);
        ExportEntry smc = package.GetUExport(sma.GetProperty<ObjectProperty>("StaticMeshComponent").Value);
        ExportEntry existingVol = package.CreateExport("BlockingVolume_0", "BlockingVolume", level);
        ExportEntry light = package.CreateExport("PointLight_0", "PointLight", level);

        var filtered = ActorVolumeGenerator.FilterAndDeduplicateExports([sma, smc, existingVol, light, level]);
        Assert.HasCount(1, filtered);
        Assert.AreEqual(sma, filtered[0]);

        // Selecting just the child StaticMeshComponent by itself is still supported.
        var componentOnly = ActorVolumeGenerator.FilterAndDeduplicateExports([smc]);
        Assert.HasCount(1, componentOnly);
        Assert.AreEqual(smc, componentOnly[0]);
    }

    [TestMethod]
    public void GeneratedBlockingVolumeInheritsRequiredInGameBlockingAndHiddenFlags()
    {
        if (MEDirectories.GetBioGamePath(MEGame.LE3) is not { } bioGame || !File.Exists(Path.Combine(bioGame, @"CookedPCConsole\SFXGame.pcc")))
        {
            Assert.Inconclusive("Installed LE3 game files are unavailable.");
            return;
        }
        LevelVolumeDrawingTests.ConfigurePhysXSearchPath();

        using var cache = new PackageCache();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("InGameBlockingFlags.pcc", MEGame.LE3);
        ExportEntry level = CreateLevel(package);
        ExportEntry floorMesh = CreateStaticMeshExport(package, "FloorPlatform", new Vector3(-200, -200, -10), new Vector3(200, 200, 0));
        ExportEntry floorActor = CreateStaticMeshBasedActor(package, level, "StaticMeshActor", floorMesh, new Vector3(0, 0, 500));

        ExportEntry volume = ActorVolumeGenerator.CreateBlockingVolumeInPackage(floorActor, cache);
        ExportEntry brushComp = package.GetUExport(volume.GetProperty<ObjectProperty>("BrushComponent").Value);

        PropertyCollection effectiveComp = EffectiveLightingProperties.Read(brushComp, cache);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("AlwaysLoadOnClient")?.Value == true);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("AlwaysLoadOnServer")?.Value == true);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("CollideActors")?.Value == true);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("BlockActors")?.Value == true);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("BlockNonZeroExtent")?.Value == true);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("BlockRigidBody")?.Value == true);
        Assert.IsTrue(effectiveComp.GetProp<BoolProperty>("HiddenGame")?.Value == true, "Volume must be hidden in normal gameplay.");
        Assert.AreNotEqual(true, effectiveComp.GetProp<BoolProperty>("bDisableAllRigidBody")?.Value);

        Assert.IsTrue(volume.GetProperty<BoolProperty>("bColored")?.Value == true);
        Assert.IsNotNull(volume.GetProperty<StructProperty>("BrushColor"));

        var binary = ObjectBinary.From<BrushComponent>(brushComp);
        var recooked = binary.CookCachedPhysBrushData(cache);
        Assert.IsNotNull(recooked);
        Assert.HasCount(binary.CachedPhysBrushData.CachedConvexElements.Length, recooked);
    }

    #endregion

    #region Helpers

    private static ExportEntry CreateLevel(IMEPackage package)
    {
        ExportEntry level = package.CreateExport("PersistentLevel", "Level");
        level.WriteBinary(Level.Create(package.Game));
        return level;
    }

    private static ExportEntry CreateStaticMeshBasedActor(IMEPackage package, ExportEntry level, string actorClass, ExportEntry mesh, Vector3 location)
    {
        ExportEntry actor = package.CreateExport($"{actorClass}_0", actorClass, level);
        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", actor);
        smc.WritePropertiesAndBinary([new ObjectProperty(mesh, "StaticMesh")], StaticMeshComponent.Create());
        actor.WriteProperties([
            CommonStructs.Vector3Prop(location, ActorProxy.LocationPropertyName(package.Game)),
            new ObjectProperty(smc, "StaticMeshComponent"),
            new ObjectProperty(smc, "CollisionComponent")
        ]);
        return actor;
    }

    private static ExportEntry CreateSkeletalMeshComponentExport(IMEPackage package, ExportEntry parent, string name, ExportEntry skm,
        Vector3? translation = null, ExportEntry parentAnim = null)
    {
        ExportEntry comp = package.CreateExport(name, "SkeletalMeshComponent", parent);
        var props = new PropertyCollection { new ObjectProperty(skm, "SkeletalMesh") };
        if (translation is { } t) props.Add(CommonStructs.Vector3Prop(t, "Translation"));
        if (parentAnim is not null) props.Add(new ObjectProperty(parentAnim, "ParentAnimComponent"));
        comp.WriteProperties(props);
        return comp;
    }

    private static ExportEntry CreateStaticMeshExport(IMEPackage package, string name, Vector3 min, Vector3 max)
    {
        var (verts, indices) = CreateBoxMeshData(min, max);
        var stm = StaticMesh.Create();
        stm.LODModels =
        [
            new StaticMeshRenderData
            {
                RawTriangles = [],
                Elements = [],
                NumVertices = (uint)verts.Length,
                PositionVertexBuffer = new PositionVertexBuffer { Stride = 12, NumVertices = (uint)verts.Length, VertexData = verts },
                VertexBuffer = new StaticMeshVertexBuffer
                {
                    NumTexCoords = 1,
                    NumVertices = (uint)verts.Length,
                    bUseFullPrecisionUVs = true,
                    VertexData = Enumerable.Range(0, verts.Length)
                        .Select(_ => new StaticMeshVertexBuffer.StaticMeshFullVertex { FullPrecisionUVs = [Vector2.Zero] })
                        .ToArray()
                },
                ShadowExtrusionVertexBuffer = new ExtrusionVertexBuffer { Stride = 4, VertexData = [] },
                IndexBuffer = indices,
                WireframeIndexBuffer = [],
                Edges = [],
                ShadowTriangleDoubleSided = []
            }
        ];
        stm.Bounds = new BoxSphereBounds { Origin = (min + max) * 0.5f, BoxExtent = (max - min) * 0.5f, SphereRadius = ((max - min) * 0.5f).Length() };
        ExportEntry export = package.CreateExport(name, "StaticMesh");
        export.WriteBinary(stm);
        return export;
    }

    private static ExportEntry CreateCylindricalSkeletalMeshExport(IMEPackage package, string name, float radius, float minZ, float maxZ)
    {
        const int sides = 16;
        var verts = new Vector3[sides * 2];
        for (int i = 0; i < sides; i++)
        {
            float a = i * (2f * MathF.PI / sides);
            float x = radius * MathF.Cos(a);
            float y = radius * MathF.Sin(a);
            verts[i] = new Vector3(x, y, minZ);
            verts[sides + i] = new Vector3(x, y, maxZ);
        }
        var indices = new List<ushort>();
        for (int i = 0; i < sides; i++)
        {
            int next = (i + 1) % sides;
            indices.AddRange([(ushort)i, (ushort)next, (ushort)(sides + next), (ushort)i, (ushort)(sides + next), (ushort)(sides + i)]);
        }

        var skm = SkeletalMesh.Create();
        skm.Bounds = new BoxSphereBounds
        {
            Origin = new Vector3(0, 0, (minZ + maxZ) * 0.5f),
            BoxExtent = new Vector3(radius, radius, (maxZ - minZ) * 0.5f),
            SphereRadius = MathF.Sqrt(radius * radius + ((maxZ - minZ) * 0.5f) * ((maxZ - minZ) * 0.5f))
        };
        skm.LODModels =
        [
            new StaticLODModel
            {
                NumVertices = (uint)verts.Length,
                IndexBuffer = [.. indices],
                VertexBufferGPUSkin = new SkeletalMeshVertexBuffer
                {
                    bUseFullPrecisionUVs = true,
                    VertexData = verts.Select(v => new GPUSkinVertex { Position = v }).ToArray()
                },
                Sections = [],
                Chunks = [],
                ActiveBoneIndices = [],
                RequiredBones = []
            }
        ];
        ExportEntry export = package.CreateExport(name, "SkeletalMesh");
        export.WriteBinary(skm);
        return export;
    }

    private static (Vector3[] Vertices, ushort[] Indices) CreateBoxMeshData(Vector3 min, Vector3 max)
    {
        Vector3[] v =
        [
            new(min.X, min.Y, min.Z), new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z),
            new(min.X, min.Y, max.Z), new(max.X, min.Y, max.Z), new(max.X, max.Y, max.Z), new(min.X, max.Y, max.Z)
        ];
        ushort[] idx =
        [
            0, 2, 1, 0, 3, 2,
            4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4,
            2, 3, 7, 2, 7, 6,
            0, 4, 7, 0, 7, 3,
            1, 2, 6, 1, 6, 5
        ];
        return (v, idx);
    }

    private static List<(Vector3 A, Vector3 B, Vector3 C)> CreateBoxTriangles(Vector3 min, Vector3 max)
    {
        var (v, idx) = CreateBoxMeshData(min, max);
        var tris = new List<(Vector3, Vector3, Vector3)>(idx.Length / 3);
        for (int i = 0; i < idx.Length; i += 3)
            tris.Add((v[idx[i]], v[idx[i + 1]], v[idx[i + 2]]));
        return tris;
    }

    private static List<(Vector3 A, Vector3 B, Vector3 C)> CreateCylinderTriangles(float radius, float height, int sides, int axis, Vector3 center)
    {
        float half = height * 0.5f;
        Vector3 MakePt(float a, float u, float v) => axis switch
        {
            0 => center + new Vector3(a, u, v),
            1 => center + new Vector3(u, a, v),
            _ => center + new Vector3(u, v, a)
        };
        var bot = new Vector3[sides];
        var top = new Vector3[sides];
        for (int i = 0; i < sides; i++)
        {
            float ang = i * (2f * MathF.PI / sides);
            float u = radius * MathF.Cos(ang), v = radius * MathF.Sin(ang);
            bot[i] = MakePt(-half, u, v);
            top[i] = MakePt(half, u, v);
        }
        var tris = new List<(Vector3, Vector3, Vector3)>();
        Vector3 cBot = MakePt(-half, 0, 0), cTop = MakePt(half, 0, 0);
        for (int i = 0; i < sides; i++)
        {
            int next = (i + 1) % sides;
            tris.Add((bot[i], bot[next], top[next]));
            tris.Add((bot[i], top[next], top[i]));
            tris.Add((cBot, bot[next], bot[i]));
            tris.Add((cTop, top[i], top[next]));
        }
        return tris;
    }

    private static List<(Vector3 A, Vector3 B, Vector3 C)> CreateSphereTriangles(float radius, Vector3 center, int latSteps = 12, int lonSteps = 24)
    {
        Vector3 Pt(int lat, int lon)
        {
            float phi = -MathF.PI * 0.5f + MathF.PI * lat / latSteps;
            float theta = 2f * MathF.PI * lon / lonSteps;
            return center + radius * new Vector3(MathF.Cos(phi) * MathF.Cos(theta), MathF.Cos(phi) * MathF.Sin(theta), MathF.Sin(phi));
        }
        var tris = new List<(Vector3, Vector3, Vector3)>();
        for (int lat = 0; lat < latSteps; lat++)
        for (int lon = 0; lon < lonSteps; lon++)
        {
            Vector3 p00 = Pt(lat, lon), p10 = Pt(lat + 1, lon), p11 = Pt(lat + 1, lon + 1), p01 = Pt(lat, lon + 1);
            if (lat > 0) tris.Add((p00, p01, p11));
            if (lat + 1 < latSteps) tris.Add((p00, p11, p10));
        }
        return tris;
    }

    private static bool IsPointInsideAnyHull(ActorVolumeGeometry.GeneratedVolumeShape shape, Vector3 worldPoint, float tolerance = 0.05f)
    {
        Vector3 local = worldPoint - shape.Origin;
        foreach (KConvexElem hull in shape.Hulls)
        {
            if (hull.FacePlaneData.Count < 4) continue;
            bool inside = true;
            foreach (Plane plane in hull.FacePlaneData)
            {
                if (Vector3.Dot(plane.Normal, local) - plane.D > tolerance)
                {
                    inside = false;
                    break;
                }
            }
            if (inside) return true;
        }
        return false;
    }

    private static (float MinZ, float MaxZ) GetWorldZRange(ExportEntry volume)
    {
        Vector3 loc = CommonStructs.GetVector3(volume.GetProperty<StructProperty>(ActorProxy.LocationPropertyName(volume.Game)));
        ExportEntry comp = volume.FileRef.GetUExport(volume.GetProperty<ObjectProperty>("BrushComponent").Value);
        var elems = comp.GetProperty<StructProperty>("BrushAggGeom").GetProp<ArrayProperty<StructProperty>>("ConvexElems");
        float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        foreach (var elem in elems)
        {
            foreach (var v in elem.GetProp<ArrayProperty<StructProperty>>("VertexData"))
            {
                float wz = CommonStructs.GetVector3(v).Z + loc.Z;
                if (wz < minZ) minZ = wz;
                if (wz > maxZ) maxZ = wz;
            }
        }
        return (minZ, maxZ);
    }

    private static int GetFirstHullVertexCount(ExportEntry volume)
    {
        ExportEntry comp = volume.FileRef.GetUExport(volume.GetProperty<ObjectProperty>("BrushComponent").Value);
        var elems = comp.GetProperty<StructProperty>("BrushAggGeom").GetProp<ArrayProperty<StructProperty>>("ConvexElems");
        return elems[0].GetProp<ArrayProperty<StructProperty>>("VertexData").Count;
    }

    #endregion
}
