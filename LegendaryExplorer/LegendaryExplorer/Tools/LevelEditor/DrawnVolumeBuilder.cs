using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.Unreal.PhysX;
using static LegendaryExplorerCore.Unreal.UnrealFlags;

namespace LegendaryExplorer.Tools.LevelEditor;

internal static class DrawnVolumeBuilder
{
    private const EObjectFlags VolumeObjectFlags = EObjectFlags.Transactional | EObjectFlags.LoadForClient | EObjectFlags.LoadForServer | EObjectFlags.LoadForEdit;
    private const EObjectFlags VolumeActorFlags = VolumeObjectFlags | EObjectFlags.HasStack;

    internal static readonly IReadOnlyList<string> SupportedVolumeClasses =
        ["BlockingVolume", "TriggerVolume", "BioTriggerVolume", "PostProcessVolume", "LightmassImportanceVolume"];

    internal static ExportEntry Create(ExportEntry levelExport, string name, string actorClass,
        ModelDrawingPlane worldPlane, IReadOnlyList<Vector2> corners, float height,
        PackageCache packageCache = null, bool centerOrigin = false)
    {
        if (levelExport.ClassName != "Level" || !levelExport.Game.IsLEGame())
            throw new ArgumentException("Volume collision creation requires a Legendary Edition level.");
        if (!SupportedVolumeClasses.Contains(actorClass))
            throw new ArgumentException($"Choose a supported volume class: {string.Join(", ", SupportedVolumeClasses)}.");
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Use a volume name containing letters, numbers and underscores.");

        IReadOnlyList<Vector2> localCorners = corners;
        Vector3 actorLocation = worldPlane.Origin;
        ModelDrawingPlane localPlane = worldPlane with { Origin = Vector3.Zero };
        if (centerOrigin && corners is { Count: > 0 })
        {
            Vector2 min = corners[0], max = corners[0];
            for (int i = 1; i < corners.Count; i++)
            {
                min = Vector2.Min(min, corners[i]);
                max = Vector2.Max(max, corners[i]);
            }
            Vector2 center2D = (min + max) * 0.5f;
            if (float.IsFinite(center2D.X) && float.IsFinite(center2D.Y))
            {
                localCorners = corners.Select(c => c - center2D).ToArray();
                actorLocation = worldPlane.Point(center2D, height * 0.5f);
                localPlane = worldPlane with { Origin = -worldPlane.Normal * (height * 0.5f) };
            }
        }

        var geometry = localPlane.Extrude(localCorners, height);
        // Prepare the hulls before adding any exports. A concave outline must never be
        // reduced to a single convex hull, which would fill all its notches.
        var convex = new ArrayProperty<StructProperty>("ConvexElems");
        foreach (Vector3[] hull in localPlane.CollisionHulls(localCorners, height))
            convex.Add(BuildPrismHull(hull).GetStructProperty());
        var aggregate = new StructProperty("KAggregateGeom", new PropertyCollection { convex }, "BrushAggGeom");
        var package = levelExport.FileRef;
        var cache = packageCache ?? new PackageCache();
        ExportEntry actor = null;
        try
        {
            var (actorClassEntry, brushComponentClass, componentArchetype, hasRigidBodyCollision) =
                ResolveVolumeTypes(package, actorClass, cache);

            byte[] noNetIndex = BitConverter.GetBytes(-1);
            byte[] actorPreProp = [.. StateFrame.Create(actorClassEntry.UIndex).ToBytes(package), .. noNetIndex];
            actor = new ExportEntry(package, levelExport, package.GetNextIndexedName(name), actorPreProp)
            {
                Class = actorClassEntry,
                ObjectFlags = VolumeActorFlags
            };
            package.AddExport(actor);

            var model = new ExportEntry(package, actor, package.GetNextIndexedName("Model"), noNetIndex)
            {
                Class = package.GetEntryOrAddImport("Engine.Model", "Class"),
                ObjectFlags = VolumeObjectFlags
            };
            package.AddExport(model);

            var polys = new ExportEntry(package, model, package.GetNextIndexedName("Polys"), noNetIndex)
            {
                Class = package.GetEntryOrAddImport("Engine.Polys", "Class"),
                ObjectFlags = VolumeObjectFlags
            };
            package.AddExport(polys);

            // No template owner class (0), and INDEX_NONE (-1) as NetIndex so it cannot collide.
            byte[] componentPreProp = [0, 0, 0, 0, .. noNetIndex];
            var component = new ExportEntry(package, actor, package.GetNextIndexedName("BrushComponent"), componentPreProp)
            {
                Class = brushComponentClass,
                Archetype = componentArchetype,
                ObjectFlags = VolumeObjectFlags
            };
            package.AddExport(component);

            geometry.Model.Self = model.UIndex;
            geometry.Model.Polys = polys.UIndex;
            geometry.Polys.Owner = model.UIndex;
            foreach (var surface in geometry.Model.Surfs) surface.Actor = actor.UIndex;
            foreach (var polygon in geometry.Polys.Elements) polygon.Actor = actor.UIndex;
            model.WriteBinary(geometry.Model);
            polys.WriteBinary(geometry.Polys);

            // Keep only the actor's own references, location and tag. Collision and visibility flags
            // come from the class default and its BrushComponent0 archetype (AlwaysLoadOnClient/Server,
            // CollideActors, BlockNonZeroExtent, HiddenGame, RBChannel, bDisableAllRigidBody, etc.).
            var actorProps = new PropertyCollection
            {
                new ObjectProperty(model, "Brush"),
                new ObjectProperty(component, "BrushComponent"),
                new ObjectProperty(component, "CollisionComponent"),
                new ArrayProperty<ObjectProperty>([new ObjectProperty(component)], "Components"),
                CommonStructs.Vector3Prop(actorLocation, ActorProxy.LocationPropertyName(package.Game)),
                new NameProperty(actor.ObjectName, "Tag")
            };
            if (actorClass == "PostProcessVolume")
                actorProps.Add(new BoolProperty(false, "bEnabled"));
            actor.WriteProperties(actorProps);

            component.WritePropertiesAndBinary(new PropertyCollection
            {
                new ObjectProperty(model, "Brush"),
                aggregate,
                new ObjectProperty(0, "ReplacementPrimitive")
            }, BrushComponent.Create());

            // Cook rigid-body PhysX data only for volumes that use rigid-body collision (BlockingVolume).
            // Trigger volumes inherit bDisableAllRigidBody=True and have empty CachedPhysBrushData in shipping levels.
            if (hasRigidBodyCollision)
            {
                var physics = ObjectBinary.From<BrushComponent>(component);
                physics.RegenCachedPhysBrushData(cache);
                component.WriteBinary(physics);
            }

            Level level = ObjectBinary.From<Level>(levelExport);
            level.Actors.Add(actor.UIndex);
            levelExport.WriteBinary(level);
            return actor;
        }
        catch
        {
            if (actor != null) EntryPruner.TrashEntryAndDescendants(actor);
            throw;
        }
    }

    private static (IEntry ActorClass, IEntry BrushComponentClass, IEntry ComponentArchetype, bool HasRigidBodyCollision)
        ResolveVolumeTypes(IMEPackage package, string actorClass, PackageCache cache)
    {
        bool rigidBody = actorClass == "BlockingVolume";
        try
        {
            if (ActorCreation.FindClass(package, actorClass, cache) is { } foundClass
                && ActorCreation.ComponentTemplate(foundClass, "BrushComponent", cache) is { } template)
            {
                IEntry importedClass = ActorCreation.ImportOf(foundClass, package);
                IEntry importedBrushClass = ActorCreation.ImportOf(template.Class, package);
                IEntry importedArchetype = ActorCreation.ImportOf(template, package);
                var effective = EffectiveLightingProperties.Read(template, cache);
                rigidBody = effective.GetProp<BoolProperty>("bDisableAllRigidBody")?.Value != true;
                return (importedClass, importedBrushClass, importedArchetype, rigidBody);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to standard Engine/SFXGame imports when game files are unavailable (e.g. offline tests).
        }

        var classInfo = GlobalUnrealObjectInfo.GetClassOrStructInfo(package.Game, actorClass);
        string sourcePackage = !string.IsNullOrEmpty(classInfo?.pccPath)
            ? Path.GetFileNameWithoutExtension(classInfo.pccPath)
            : (actorClass == "BioTriggerVolume" ? "SFXGame" : "Engine");

        IEntry fallbackClass = package.GetEntryOrAddImport($"{sourcePackage}.{actorClass}", "Class");
        IEntry fallbackBrushClass = package.GetEntryOrAddImport("Engine.BrushComponent", "Class");
        package.GetEntryOrAddImport(sourcePackage, "Package");
        package.GetEntryOrAddImport($"{sourcePackage}.Default__{actorClass}", actorClass, sourcePackage);
        IEntry fallbackArchetype = package.GetEntryOrAddImport($"{sourcePackage}.Default__{actorClass}.BrushComponent0", "BrushComponent", "Engine");
        return (fallbackClass, fallbackBrushClass, fallbackArchetype, rigidBody);
    }

    // These hulls are known triangular prisms, so their complete UE collision topology
    // can be built directly. PhysX cooks their point clouds separately for runtime use.
    internal static KConvexElem BuildPrismHull(Vector3[] vertices)
    {
        if (vertices.Length != 6) throw new ArgumentException("A triangular prism needs six vertices.");
        var hull = new KConvexElem();
        hull.VertexData.AddRange(vertices);
        foreach (Vector3 vertex in vertices) hull.ElemBox.Add(vertex);
        Vector3 center = vertices.Aggregate(Vector3.Zero, (sum, p) => sum + p) / vertices.Length;
        int[] indices = [0,2,1, 3,4,5, 0,1,4, 0,4,3, 1,2,5, 1,5,4, 2,0,3, 2,3,5];
        for (int i = 0; i < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            Vector3 cross = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
            if (cross.LengthSquared() < 1e-10f || !float.IsFinite(cross.X) || !float.IsFinite(cross.Y) || !float.IsFinite(cross.Z))
                throw new ArgumentException("A collision prism has a degenerate face. Move corners apart or increase height.");
            Vector3 normal = Vector3.Normalize(cross);
            if (Vector3.Dot(normal, vertices[a] - center) < 0) { (b, c) = (c, b); normal = -normal; }
            // KConvexElem uses clockwise Unreal indices and outward face planes.
            hull.FaceTriData.AddRange([a, c, b]);
            AddDirection(hull.FaceNormalDirections, normal);
            var plane = new Plane(normal, Vector3.Dot(normal, vertices[a]));
            if (!hull.FacePlaneData.Any(p => Vector3.Dot(p.Normal, normal) > 0.9999f && MathF.Abs(p.D - plane.D) < 0.001f))
                hull.FacePlaneData.Add(plane);
        }
        // Only add true convex prism edges (between non-parallel faces), matching PhysXSDK.GenerateHullData.
        ReadOnlySpan<(int A, int B)> prismEdges = [(0, 1), (1, 2), (2, 0), (3, 4), (4, 5), (5, 3), (0, 3), (1, 4), (2, 5)];
        foreach (var (a, b) in prismEdges)
        {
            Vector3 edge = vertices[b] - vertices[a];
            if (edge.LengthSquared() > 1e-10f) AddDirection(hull.EdgeDirections, Vector3.Normalize(edge));
        }
        for (int i = 0; i < vertices.Length; i += 4)
        {
            Vector3 a = vertices[i], b = vertices[Math.Min(i + 1, vertices.Length - 1)];
            Vector3 c = i + 2 < vertices.Length ? vertices[i + 2] : a;
            Vector3 d = i + 3 < vertices.Length ? vertices[i + 3] : a;
            hull.PermutedVertexData.Add(new Plane(a.X, b.X, c.X, d.X));
            hull.PermutedVertexData.Add(new Plane(a.Y, b.Y, c.Y, d.Y));
            hull.PermutedVertexData.Add(new Plane(a.Z, b.Z, c.Z, d.Z));
        }
        return hull;
        static void AddDirection(List<Vector3> directions, Vector3 direction)
        {
            if (!directions.Any(d => MathF.Abs(Vector3.Dot(d, direction)) > 0.9999f)) directions.Add(direction);
        }
    }
}
