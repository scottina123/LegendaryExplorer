using System;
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
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class LevelVolumeDrawingTests
{
    private static readonly Vector2[] NotchedOutline = [new(0,0), new(200,0), new(200,50), new(50,50), new(50,200), new(0,200)];

    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow(0)] [DataRow(1)] [DataRow(2)]
    public void WorkPlaneRayDrawingAndTiltedExtrusionKeepAllCoordinatesConsistent(int axis)
    {
        var plane = ModelDrawingPlane.Create(new Vector3(1200, -3400, 5000), axis, 35, 20, -15);
        var corner = new Vector2(50, 175);
        Vector3 point = plane.Point(corner);
        Assert.IsTrue(plane.IntersectRay(point + plane.Normal * 100, -plane.Normal, out Vector2 hit));
        Assert.IsTrue(Vector2.Distance(corner, hit) < 0.001);
        Assert.IsFalse(plane.IntersectRay(point + plane.Normal * 100, plane.Normal, out _));
        Assert.IsFalse(plane.IntersectRay(point + plane.Normal * 100, plane.U, out _));
        Assert.AreEqual(new Vector2(50, 175), ModelDrawingPlane.Snap(new Vector2(53, 174), 25));
        var (model, polys) = plane.Extrude(NotchedOutline, 100);
        foreach (Vector3 vertex in model.Points)
        {
            float distance = Vector3.Dot(vertex - plane.Origin, plane.Normal);
            Assert.IsTrue(MathF.Abs(distance) < 0.005 || MathF.Abs(distance - 100) < 0.005);
        }
        foreach (Poly poly in polys.Elements)
            Assert.IsTrue(poly.Vertices.All(p => MathF.Abs(Vector3.Dot(poly.Normal, p - poly.Base)) < 0.01));
        foreach (BspNode node in model.Nodes)
            Assert.IsTrue(MathF.Abs(Vector3.Dot(node.Plane.Normal, model.Points[model.Verts[node.iVertPool].pVertex]) - node.Plane.D) < 0.01);
        Assert.AreEqual(NotchedOutline.Length - 2, plane.CollisionHulls(NotchedOutline, 100).Count);
        foreach (var hull in plane.CollisionHulls(NotchedOutline, 100)) Assert.HasCount(6, hull);
    }

    [TestMethod]
    [DataRow(MEGame.LE1, "BlockingVolume")]
    [DataRow(MEGame.LE2, "BlockingVolume")]
    [DataRow(MEGame.LE3, "BlockingVolume")]
    [DataRow(MEGame.LE3, "TriggerVolume")]
    [DataRow(MEGame.LE1, "BioTriggerVolume")]
    [DataRow(MEGame.LE2, "BioTriggerVolume")]
    [DataRow(MEGame.LE3, "BioTriggerVolume")]
    [DataRow(MEGame.LE3, "PostProcessVolume")]
    [DataRow(MEGame.LE3, "LightmassImportanceVolume")]
    public void CreatedVolumeRoundTripsWithModelComponentCookedCollisionAndLevelMembership(MEGame game, string actorClass)
    {
        if (actorClass == "BlockingVolume") ConfigurePhysXSearchPath();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("DrawnLevel.pcc", game);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level");
        level.WriteBinary(Level.Create(game));
        var plane = ModelDrawingPlane.Create(new Vector3(1000, 2000, -3000), 1, 20, 30, 10);
        ExportEntry actor = DrawnVolumeBuilder.Create(level, "DrawnVolume", actorClass, plane, NotchedOutline, 150);
        using var stream = package.SaveToStream(false);
        stream.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(stream, "DrawnLevel.pcc");
        var savedActor = reopened.GetUExport(actor.UIndex);
        Assert.AreEqual(actorClass, savedActor.ClassName);
        Assert.IsTrue(ObjectBinary.From<Level>(reopened.GetUExport(level.UIndex)).Actors.Contains(savedActor.UIndex));
        Assert.AreEqual(plane.Origin, CommonStructs.GetVector3(savedActor.GetProperty<StructProperty>(ActorProxy.LocationPropertyName(game))));
        ExportEntry model = reopened.GetUExport(savedActor.GetProperty<ObjectProperty>("Brush").Value);
        ExportEntry component = reopened.GetUExport(savedActor.GetProperty<ObjectProperty>("BrushComponent").Value);
        Assert.AreEqual("Model", model.ClassName, "Drawing must use the vanilla Model class.");
        Assert.AreEqual("BrushComponent", component.ClassName);
        Assert.IsFalse(reopened.Exports.Any(e => e.ClassName == "Class"), "Do not create custom Unreal classes.");
        Assert.AreEqual(savedActor.UIndex, model.idxLink);
        Assert.AreEqual(savedActor.UIndex, component.idxLink);
        Assert.AreEqual(model.UIndex, component.GetProperty<ObjectProperty>("Brush").Value);
        Assert.AreEqual(component.UIndex, savedActor.GetProperty<ObjectProperty>("CollisionComponent").Value);

        // Component archetype must point to Default__<Class>.BrushComponent0 so AlwaysLoadOnClient/Server,
        // CollideActors, BlockNonZeroExtent, HiddenGame, and rigid-body flags are inherited properly in-game.
        Assert.IsNotNull(component.Archetype, "BrushComponent must have its class default BrushComponent0 archetype.");
        string expectedPackage = actorClass == "BioTriggerVolume" ? "SFXGame" : "Engine";
        Assert.AreEqual($"{expectedPackage}.Default__{actorClass}.BrushComponent0", component.Archetype.InstancedFullPath);

        // Do not override visibility or trigger collision flags with broken values.
        Assert.IsNull(savedActor.GetProperty<BoolProperty>("bHidden"));
        Assert.IsNull(component.GetProperty<BoolProperty>("HiddenGame"));
        Assert.IsNull(component.GetProperty<BoolProperty>("BlockNonZeroExtent"));
        if (actorClass == "PostProcessVolume")
            Assert.IsFalse(savedActor.GetProperty<BoolProperty>("bEnabled").Value);

        // NetIndex must be INDEX_NONE (-1) on created exports so it never collides with level net objects.
        Assert.AreEqual(-1, BitConverter.ToInt32(component.GetPrePropBinary(), 4));
        Assert.AreEqual(-1, BitConverter.ToInt32(model.GetPrePropBinary(), 0));

        var cachedElements = ObjectBinary.From<BrushComponent>(component).CachedPhysBrushData.CachedConvexElements;
        if (actorClass == "BlockingVolume")
        {
            Assert.HasCount(NotchedOutline.Length - 2, cachedElements);
            Assert.IsTrue(cachedElements.All(e => e.ConvexElementData.Length > 32));
            Assert.AreEqual(BrushComponent.CurrentCachedPhysBrushDataVersion,
                component.GetProperty<IntProperty>("CachedPhysBrushDataVersion")?.Value);
        }
        else
        {
            Assert.HasCount(0, cachedElements, "Non-rigid-body volumes must not store cooked PhysX data.");
            Assert.IsNull(component.GetProperty<IntProperty>("CachedPhysBrushDataVersion"));
        }

        var hulls = component.GetProperty<StructProperty>("BrushAggGeom").GetProp<ArrayProperty<StructProperty>>("ConvexElems");
        Assert.HasCount(NotchedOutline.Length - 2, hulls);
        Assert.IsTrue(hulls.All(h => h.GetProp<ArrayProperty<StructProperty>>("VertexData").Count >= 6));
        Assert.IsTrue(ModelGeometry.GetActorFaces(savedActor).Count > 0);
        // Collision prisms must not fill the missing upper-right part of the L.
        foreach (var hull in hulls)
        {
            var points = hull.GetProp<ArrayProperty<StructProperty>>("VertexData").Select(CommonStructs.GetVector3).ToArray();
            Assert.IsTrue(points.All(p => Vector3.Dot(p, plane.U) < 55) || points.All(p => Vector3.Dot(p, plane.V) < 55));
        }
    }

    [TestMethod]
    public void CenteredOriginPlacesLocationAtGeometricCenterAndPreservesWorldVertices()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("CenteredVolume.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level");
        level.WriteBinary(Level.Create(MEGame.LE3));
        var plane = ModelDrawingPlane.Create(new Vector3(100, 200, 300));
        Vector2[] shifted = NotchedOutline.Select(p => p + new Vector2(1000, 2000)).ToArray();
        ExportEntry actor = DrawnVolumeBuilder.Create(level, "AimVolume", "BioTriggerVolume", plane, shifted, 150, centerOrigin: true);

        Vector3 location = CommonStructs.GetVector3(actor.GetProperty<StructProperty>("location"));
        // Expected 3D center: origin (100,200,300) + 2D center (1100,2100) + height/2 (75) = (1200, 2300, 375).
        Assert.IsTrue(Vector3.Distance(new Vector3(1200, 2300, 375), location) < 0.001f);

        ExportEntry component = package.GetUExport(actor.GetProperty<ObjectProperty>("BrushComponent").Value);
        var hulls = component.GetProperty<StructProperty>("BrushAggGeom").GetProp<ArrayProperty<StructProperty>>("ConvexElems");
        foreach (var hull in hulls)
        {
            var worldPoints = hull.GetProp<ArrayProperty<StructProperty>>("VertexData")
                .Select(v => CommonStructs.GetVector3(v) + location)
                .ToArray();
            Assert.IsTrue(worldPoints.All(p => p.Z is >= 299.99f and <= 450.01f));
            Assert.IsTrue(worldPoints.All(p => p.X < 1155f) || worldPoints.All(p => p.Y < 2255f),
                "Centered volume must still preserve the concave notch in world space.");
        }
    }

    [TestMethod]
    [DataRow(false)] [DataRow(true)]
    public void PerspectiveDrawingStartsAtTheActualCameraEye(bool firstPerson)
    {
        var camera = new LegendaryExplorer.Tools.LevelEditor.Scene3D.SceneCamera {
            FirstPerson = firstPerson, Position = new Vector3(500, 1500, 400), FocusDepth = 1000,
            Yaw = 0.4f, Pitch = -0.3f, aspect = 2
        };
        var ray = LegendaryExplorer.Tools.LevelEditor.LevelEditor.GetVolumeDrawingRay(camera, 1000, 500, new System.Windows.Point(500, 250));
        Assert.AreEqual(camera.EyePosition, ray.Origin);
        Vector3 target = firstPerson ? camera.Position + camera.CameraForward * 1000 : camera.Position;
        var plane = ModelDrawingPlane.FromNormal(target, camera.CameraForward);
        Assert.IsTrue(plane.IntersectRay(ray.Origin, ray.Direction, out Vector2 corner));
        Assert.IsTrue(corner.Length() < 0.001f);
    }

    [TestMethod]
    public void OrthographicTopDownRayMatchesClickedPixelRegardlessOfPerspectiveAngles()
    {
        var camera = new LegendaryExplorer.Tools.LevelEditor.Scene3D.SceneCamera {
            IsOrthographic = true,
            Position = new Vector3(1200, -800, 2000),
            Yaw = 2.1f,
            Pitch = -0.35f,
            Roll = 0.2f,
            aspect = 2,
            OrthoWidth = 400
        };
        const double width = 1000, height = 500;
        var (orthoRight, _) = camera.OrthoScreenAxes;
        var center = LegendaryExplorer.Tools.LevelEditor.LevelEditor.GetVolumeDrawingRay(camera, width, height, new System.Windows.Point(500, 250));
        var right = LegendaryExplorer.Tools.LevelEditor.LevelEditor.GetVolumeDrawingRay(camera, width, height, new System.Windows.Point(750, 250));
        Assert.IsTrue(Vector3.Distance(right.Origin - center.Origin, orthoRight * 100) < 0.001f);
        Assert.AreEqual(-Vector3.UnitZ, center.Direction);
        Assert.AreEqual(-Vector3.UnitZ, right.Direction);

        // Intersecting an XY work plane below the TopDown camera must project back to the exact clicked pixel.
        var plane = ModelDrawingPlane.Create(new Vector3(0, 0, 500));
        foreach (var pixel in new[] { new System.Windows.Point(500, 250), new System.Windows.Point(180, 90), new System.Windows.Point(840, 410) })
        {
            var ray = LegendaryExplorer.Tools.LevelEditor.LevelEditor.GetVolumeDrawingRay(camera, width, height, pixel);
            Assert.IsTrue(plane.IntersectRay(ray.Origin, ray.Direction, out Vector2 corner));
            Vector3 worldHit = plane.Point(corner);
            Vector4 clip = Vector4.Transform(new Vector4(worldHit, 1), camera.ViewProjectionMatrix);
            Assert.IsTrue(clip.W > 0 && clip.Z >= 0 && clip.Z <= clip.W);
            double projectedX = (clip.X / clip.W + 1) * width / 2;
            double projectedY = (1 - clip.Y / clip.W) * height / 2;
            Assert.AreEqual(pixel.X, projectedX, 0.01);
            Assert.AreEqual(pixel.Y, projectedY, 0.01);
        }
    }

    [TestMethod]
    public void FindNearestEdgeInsertIndexInsertsBetweenExpectedCorners()
    {
        // 8-corner closed octagon/rectangle perimeter (indices 0..7, labeled 1..8).
        Vector2[] corners = [
            new(0, 0), new(100, 0), new(200, 0), new(200, 100),
            new(200, 200), new(100, 200), new(0, 200), new(0, 100)
        ];
        // Point near the edge between corner 7 (index 6: (0,200)) and corner 8 (index 7: (0,100)) -> inserts at index 7.
        int insertBetween7And8 = LegendaryExplorer.Tools.LevelEditor.LevelEditor.FindNearestEdgeInsertIndex(corners, new Vector2(5, 150));
        Assert.AreEqual(7, insertBetween7And8);

        // Point near closing edge between corner 8 (index 7: (0,100)) and corner 1 (index 0: (0,0)) -> inserts at index 8.
        int insertClosing = LegendaryExplorer.Tools.LevelEditor.LevelEditor.FindNearestEdgeInsertIndex(corners, new Vector2(5, 50));
        Assert.AreEqual(8, insertClosing);

        // Inserting a collinear midpoint along an existing edge must still extrude and build collision hulls cleanly.
        var list = NotchedOutline.ToList();
        Vector2 mid = (list[0] + list[1]) * 0.5f;
        list.Insert(1, mid);
        var plane = ModelDrawingPlane.Create(Vector3.Zero);
        var (model, _) = plane.Extrude(list, 100);
        Assert.IsTrue(model.Nodes.Length > 0);
        Assert.IsTrue(plane.CollisionHulls(list, 100).Count > 0);
    }

    [TestMethod]
    public void ConvexCollisionPrismsHaveClosedTopologyAndOutwardPlanes()
    {
        var plane = ModelDrawingPlane.Create(Vector3.Zero, 2, 35, -20, 15);
        foreach (Vector3[] vertices in plane.CollisionHulls(NotchedOutline, 100))
        {
            var hull = DrawnVolumeBuilder.BuildPrismHull(vertices);
            Assert.HasCount(5, hull.FacePlaneData);
            Assert.HasCount(4, hull.EdgeDirections);
            Assert.HasCount(6, hull.PermutedVertexData);
            foreach (var face in hull.FacePlaneData)
                Assert.IsTrue(vertices.All(v => Vector3.Dot(face.Normal, v) - face.D < 0.001f));
            Vector3 center = vertices.Aggregate(Vector3.Zero, (sum, p) => sum + p) / vertices.Length;
            var edges = new System.Collections.Generic.HashSet<(int,int)>();
            for (int i = 0; i < hull.FaceTriData.Count; i += 3)
            {
                int a = hull.FaceTriData[i], b = hull.FaceTriData[i+1], c = hull.FaceTriData[i+2];
                Vector3 outward = Vector3.Cross(vertices[c] - vertices[a], vertices[b] - vertices[a]);
                Assert.IsTrue(Vector3.Dot(outward, vertices[a] - center) > 0);
                edges.Add((a,b)); edges.Add((b,c)); edges.Add((c,a));
            }
            Assert.IsTrue(edges.All(e => edges.Contains((e.Item2,e.Item1))));
        }
    }

    [TestMethod]
    [DataRow("BlockingVolume")]
    [DataRow("TriggerVolume")]
    [DataRow("BioTriggerVolume")]
    public void DrawnVolumeInheritsRequiredInGameCollisionAndLoadFlagsFromArchetype(string actorClass)
    {
        if (MEDirectories.GetBioGamePath(MEGame.LE3) is not { } bioGame || !File.Exists(Path.Combine(bioGame, @"CookedPCConsole\SFXGame.pcc")))
        {
            Assert.Inconclusive("Installed LE3 game files are unavailable.");
            return;
        }
        if (actorClass == "BlockingVolume") ConfigurePhysXSearchPath();
        using var cache = new PackageCache();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("DrawnInGameFlags.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level");
        level.WriteBinary(Level.Create(MEGame.LE3));
        ExportEntry actor = DrawnVolumeBuilder.Create(level, "DrawnVol", actorClass,
            ModelDrawingPlane.Create(Vector3.Zero), NotchedOutline, 200, cache, centerOrigin: true);
        ExportEntry component = package.GetUExport(actor.GetProperty<ObjectProperty>("BrushComponent").Value);

        PropertyCollection effective = EffectiveLightingProperties.Read(component, cache);
        Assert.IsTrue(effective.GetProp<BoolProperty>("AlwaysLoadOnClient")?.Value == true, "BrushComponent must load on client.");
        Assert.IsTrue(effective.GetProp<BoolProperty>("AlwaysLoadOnServer")?.Value == true, "BrushComponent must load on server.");
        Assert.IsTrue(effective.GetProp<BoolProperty>("CollideActors")?.Value == true, "Volume must collide with actors.");
        Assert.IsTrue(effective.GetProp<BoolProperty>("BlockNonZeroExtent")?.Value == true, "Volume must overlap pawns (non-zero extent).");
        Assert.IsTrue(effective.GetProp<BoolProperty>("HiddenGame")?.Value == true, "Volume brush must be hidden in-game.");

        bool blocking = actorClass == "BlockingVolume";
        Assert.AreEqual(blocking, effective.GetProp<BoolProperty>("BlockActors")?.Value == true);
        Assert.AreEqual(!blocking, effective.GetProp<BoolProperty>("bDisableAllRigidBody")?.Value == true);
        if (blocking)
        {
            Assert.IsTrue(effective.GetProp<BoolProperty>("BlockRigidBody")?.Value == true);
            var binary = ObjectBinary.From<BrushComponent>(component);
            var recooked = binary.CookCachedPhysBrushData(cache);
            Assert.IsNotNull(recooked);
            Assert.HasCount(binary.CachedPhysBrushData.CachedConvexElements.Length, recooked);
        }
    }

    [TestMethod]
    public void InvalidDraftDoesNotAddActorsOrExports()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("InvalidDrawing.pcc", MEGame.LE3);
        ExportEntry level = package.CreateExport("PersistentLevel", "Level");
        level.WriteBinary(Level.Create(package.Game));
        int exports = package.ExportCount;
        Assert.ThrowsExactly<ArgumentException>(() => DrawnVolumeBuilder.Create(level, "Invalid", "BlockingVolume",
            ModelDrawingPlane.Create(Vector3.Zero), [new(0,0), new(200,200), new(0,200), new(200,0)], 100));
        Assert.AreEqual(exports, package.ExportCount);
        Assert.IsEmpty(ObjectBinary.From<Level>(level).Actors);
    }

    internal static void ConfigurePhysXSearchPath()
    {
        const string binaries = @"C:\Steam\steamapps\common\Mass Effect Legendary Edition\Game\ME3\Binaries\Win64";
        if (!File.Exists(Path.Combine(binaries, "PhysXCore64.dll"))) { Assert.Inconclusive("Installed PhysX libraries are unavailable."); return; }
        string path = Path.Combine(AppContext.BaseDirectory, "volume-drawing-native");
        Directory.CreateDirectory(path);
        foreach (string name in new[] { "PhysXCore64.dll", "PhysXCooking64.dll", "PhysXLoader64.dll" })
        {
            string source = Path.Combine(binaries, name == "PhysXLoader64.dll" ? @"PhysXLocal\PhysXLoader64.dll" : name);
            string target = Path.Combine(path, name);
            if (!File.Exists(target)) File.Copy(source, target);
        }
        string existing = AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string;
        if (existing?.Contains(path, StringComparison.OrdinalIgnoreCase) != true)
            AppContext.SetData("NATIVE_DLL_SEARCH_DIRECTORIES", path + ";" + existing);
    }
}
