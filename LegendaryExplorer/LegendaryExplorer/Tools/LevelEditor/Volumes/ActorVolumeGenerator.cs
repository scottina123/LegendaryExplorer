using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.Unreal.PhysX;
using static LegendaryExplorerCore.Unreal.UnrealFlags;

namespace LegendaryExplorer.Tools.LevelEditor;

/// <summary>
/// Generates tight, shape-matched <c>BlockingVolume</c> actors around selected actors or mesh
/// components (pawns, stunt actors, static mesh actors, interp actors, skeletal mesh actors, and
/// static/skeletal mesh components), usable from both Package Editor and Level Editor.
/// </summary>
internal static class ActorVolumeGenerator
{
    private const EObjectFlags VolumeObjectFlags =
        EObjectFlags.Transactional | EObjectFlags.LoadForClient | EObjectFlags.LoadForServer | EObjectFlags.LoadForEdit;
    private const EObjectFlags VolumeActorFlags = VolumeObjectFlags | EObjectFlags.HasStack;

    /// <summary>
    /// Standard UE3 BlockingVolume color (bright yellow-gold) shown via console commands
    /// (<c>show volumes</c> / <c>show collision</c>) and in LEX while remaining hidden in normal gameplay.
    /// </summary>
    internal static readonly Color DefaultBlockingVolumeColor = Color.FromArgb(255, 255, 255, 100);

    private static readonly string[] SupportedActorBaseClasses =
    [
        "Pawn",
        "SFXStuntActor",
        "SkeletalMeshActor",
        "StaticMeshActorBase",
        "StaticMeshActor",
        "DynamicSMActor",
        "InterpActor",
        "BioArtPlaceable"
    ];

    #region Target Eligibility

    /// <summary>
    /// Fast check for whether <paramref name="export"/> is an eligible actor or mesh component in an LE
    /// level package for generating a BlockingVolume from its mesh geometry.
    /// </summary>
    public static bool IsSupportedExport(ExportEntry export)
    {
        if (export is null || export.IsDefaultObject || export.IsTrash() || !export.Game.IsLEGame())
            return false;
        if (FindOwningLevel(export) is null)
            return false;

        if (export.IsA("StaticMeshComponent") || export.IsA("SkeletalMeshComponent"))
            return true;

        if (!export.IsA("Actor"))
            return false;
        if (export.IsA("Volume") || export.IsA("Brush") || export.IsA("Light") || export.IsA("Terrain")
            || export.IsA("StaticMeshCollectionActor") || export.IsA("StaticLightCollectionActor"))
            return false;

        foreach (string baseClass in SupportedActorBaseClasses)
        {
            if (export.IsA(baseClass))
                return true;
        }

        // Also allow any other non-volume actor that owns a direct StaticMeshComponent or SkeletalMeshComponent.
        return export.FileRef.Exports.Any(child =>
            child.Parent == export && !child.IsDefaultObject && !child.IsTrash()
            && (child.IsA("StaticMeshComponent") || child.IsA("SkeletalMeshComponent")));
    }

    /// <summary>
    /// Fast check for whether <paramref name="actor"/> in Level Editor can have a BlockingVolume
    /// generated around it.
    /// </summary>
    public static bool IsSupportedActor(ActorProxy actor)
    {
        if (actor is null || actor.IsDisposed || actor.PendingDeletion is not null || actor.IsVolume)
            return false;
        if (actor is TerrainProxy or ILightProxy)
            return false;
        if (actor.Package?.Game.IsLEGame() != true)
            return false;
        if (actor.OwningFile is not { IsReadOnly: false })
            return false;

        if (actor.Export is { } export && IsSupportedExport(export))
            return true;

        return actor.Components.Any(c => c is StaticMeshComponentProxy or SkeletalMeshComponentProxy);
    }

    /// <summary>
    /// Filters to supported exports and drops redundant child components when their owning actor is
    /// already selected, so multi-selecting an actor and its components produces one volume per actor.
    /// </summary>
    public static List<ExportEntry> FilterAndDeduplicateExports(IEnumerable<ExportEntry> exports)
    {
        var supported = exports?.Where(IsSupportedExport).Distinct().ToList() ?? [];
        if (supported.Count <= 1) return supported;

        var selectedSet = supported.ToHashSet();
        var result = new List<ExportEntry>(supported.Count);
        foreach (var export in supported)
        {
            bool ancestorSelected = false;
            for (IEntry parent = export.Parent; parent is ExportEntry parentExport; parent = parentExport.Parent)
            {
                if (selectedSet.Contains(parentExport))
                {
                    ancestorSelected = true;
                    break;
                }
            }
            if (!ancestorSelected) result.Add(export);
        }
        return result;
    }

    /// <summary>Walks up <paramref name="export"/>'s parent chain to find its owning <c>Level</c> export.</summary>
    public static ExportEntry FindOwningLevel(ExportEntry export)
    {
        for (IEntry current = export?.Parent; current is ExportEntry parent; current = parent.Parent)
        {
            if (parent.ClassName == "Level" && !parent.IsDefaultObject)
                return parent;
        }
        return null;
    }

    #endregion

    #region BlockingVolume Creation (Package Editor & Level Editor)

    /// <summary>
    /// Generates a shape-matched <c>BlockingVolume</c> directly in the package around
    /// <paramref name="targetExport"/>, cooks its PhysX rigid-body collision, and registers it in
    /// <c>Level.Actors</c>. Used by Package Editor.
    /// </summary>
    public static ExportEntry CreateBlockingVolumeInPackage(
        ExportEntry targetExport,
        PackageCache packageCache = null,
        ActorVolumeGeometry.GenerationOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(targetExport);
        if (!targetExport.Game.IsLEGame())
            throw new InvalidOperationException("BlockingVolume generation is only supported for Legendary Edition packages.");

        ExportEntry levelExport = FindOwningLevel(targetExport)
            ?? throw new InvalidOperationException($"{targetExport.ObjectName.Instanced} is not inside a Level.");

        var cache = packageCache ?? new PackageCache();
        var (triangles, splitRotation) = ExtractWorldTrianglesFromExport(targetExport, cache);
        if (triangles.Count == 0)
            throw new InvalidOperationException($"No mesh geometry could be resolved for {targetExport.ObjectName.Instanced}.");

        var effectiveOptions = options ?? (IsUprightCharacterTarget(targetExport)
            ? ActorVolumeGeometry.GenerationOptions.Default with { PreferUpright = true }
            : ActorVolumeGeometry.GenerationOptions.Default);
        var generated = ActorVolumeGeometry.GenerateFromTriangles(triangles, splitRotation, effectiveOptions);
        return CreateBlockingVolumeExport(levelExport, generated, cache);
    }

    /// <summary>
    /// Creates an uncommitted, undoable draft <see cref="BrushProxy"/> (<c>BlockingVolume</c>) in Level
    /// Editor wrapped tightly around <paramref name="targetActor"/>.
    /// </summary>
    internal static BrushProxy CreateBlockingVolumeDraft(
        IActorEditorContext editor,
        ActorProxy targetActor,
        ActorVolumeGeometry.GenerationOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(targetActor);

        OpenLevelFile file = targetActor.OwningFile
            ?? throw new InvalidOperationException($"{targetActor.ActorName} has no owning level file.");
        var cache = editor.RenderContext.PackageCache;

        if (ActorCreation.PlacementRefusal(file, "BlockingVolume", cache) is { } refusal)
            throw new InvalidOperationException(refusal);
        if (ActorCreation.Refusal(file, "BlockingVolume", cache, out IEntry actorClass) is { } classRefusal)
            throw new InvalidOperationException(classRefusal);
        ExportEntry template = ActorCreation.ComponentTemplate(actorClass, "BrushComponent", cache)
            ?? throw new InvalidOperationException("BlockingVolume's class default has no BrushComponent template.");

        var (triangles, splitRotation) = ExtractWorldTrianglesFromActorProxy(targetActor, cache);
        if (triangles.Count == 0)
            throw new InvalidOperationException($"No mesh geometry could be resolved for {targetActor.ActorName}.");

        var effectiveOptions = options ?? (IsUprightCharacterTarget(targetActor)
            ? ActorVolumeGeometry.GenerationOptions.Default with { PreferUpright = true }
            : ActorVolumeGeometry.GenerationOptions.Default);
        var generated = ActorVolumeGeometry.GenerateFromTriangles(triangles, splitRotation, effectiveOptions);
        var package = file.Package;
        StructProperty aggGeom = BuildBrushAggGeom(package, generated.Hulls, cache);
        Color volumeColor = ResolveBlockingVolumeColor(actorClass, cache);

        var props = new PropertyCollection
        {
            CommonStructs.Vector3Prop(generated.Origin, ActorProxy.LocationPropertyName(package.Game)),
            new NameProperty("BlockingVolume", "Tag"),
            new BoolProperty(true, "bColored"),
            CommonStructs.ColorProp(volumeColor, "BrushColor")
        };

        var registry = editor.RenderContext.Registry;
        var record = registry.CreateDraft(package, actorClass, registry.ProposeName(package, "BlockingVolume"), isSpline: false, isLoft: false);
        BrushProxy draft = null;
        try
        {
            draft = new BrushProxy(editor, record, props, template, aggGeom)
            {
                OwningFile = file
            };
            return draft;
        }
        catch
        {
            draft?.Dispose();
            registry.Discard(record.Id);
            throw;
        }
    }

    internal static ExportEntry CreateBlockingVolumeExport(
        ExportEntry levelExport,
        ActorVolumeGeometry.GeneratedVolumeShape generated,
        PackageCache cache)
    {
        if (levelExport.ClassName != "Level" || !levelExport.Game.IsLEGame())
            throw new ArgumentException("BlockingVolume creation requires a Legendary Edition Level export.");
        if (generated.Hulls is not { Count: > 0 })
            throw new ArgumentException("At least one convex hull is required to create a BlockingVolume.");

        IMEPackage package = levelExport.FileRef;
        ExportEntry actor = null;
        try
        {
            var (actorClassEntry, brushComponentClass, componentArchetype, sourceClassEntry) =
                ResolveBlockingVolumeTypes(package, cache);

            byte[] noNetIndex = BitConverter.GetBytes(-1);
            byte[] actorPreProp = [.. StateFrame.Create(actorClassEntry.UIndex).ToBytes(package), .. noNetIndex];
            actor = new ExportEntry(package, levelExport, package.GetNextIndexedName("BlockingVolume"), actorPreProp)
            {
                Class = actorClassEntry,
                ObjectFlags = VolumeActorFlags
            };
            package.AddExport(actor);

            ExportEntry brush = BrushProxy.EmptyBrush(levelExport, actor);

            // No template owner class (0), and INDEX_NONE (-1) as NetIndex so it cannot collide.
            byte[] componentPreProp = [0, 0, 0, 0, .. noNetIndex];
            var component = new ExportEntry(package, actor, package.GetNextIndexedName("BrushComponent"), componentPreProp)
            {
                Class = brushComponentClass,
                Archetype = componentArchetype,
                ObjectFlags = VolumeObjectFlags
            };
            package.AddExport(component);

            StructProperty aggGeom = BuildBrushAggGeom(package, generated.Hulls, cache);
            Color volumeColor = ResolveBlockingVolumeColor(sourceClassEntry ?? actorClassEntry, cache);

            // Keep bHidden unset and HiddenGame inherited (true) from Default__BlockingVolume.BrushComponent0
            // so the volume is invisible in normal gameplay, while bColored + BrushColor display it in LEX
            // and via console commands (show volumes / show collision). Blocking collision flags
            // (bCollideActors, bBlockActors, bWorldGeometry, bCanStepUpOn, CollideActors, BlockActors,
            // BlockNonZeroExtent, BlockRigidBody, RBChannel) are inherited from Default__BlockingVolume.
            var actorProps = new PropertyCollection
            {
                new ObjectProperty(brush, "Brush"),
                new ObjectProperty(component, "BrushComponent"),
                new ObjectProperty(component, "CollisionComponent"),
                new ArrayProperty<ObjectProperty>([new ObjectProperty(component)], "Components"),
                CommonStructs.Vector3Prop(generated.Origin, ActorProxy.LocationPropertyName(package.Game)),
                new NameProperty(actor.ObjectName, "Tag"),
                new BoolProperty(true, "bColored"),
                CommonStructs.ColorProp(volumeColor, "BrushColor")
            };
            actor.WriteProperties(actorProps);

            component.WritePropertiesAndBinary(new PropertyCollection
            {
                new ObjectProperty(brush, "Brush"),
                aggGeom,
                new ObjectProperty(0, "ReplacementPrimitive")
            }, BrushComponent.Create());

            // Cook rigid-body PhysX data for BlockingVolume collision (required so the engine does not
            // discard hulls on load against the empty shared brush model).
            var physics = ObjectBinary.From<BrushComponent>(component);
            physics.RegenCachedPhysBrushData(cache);
            component.WriteBinary(physics);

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

    private static StructProperty BuildBrushAggGeom(IMEPackage package, IReadOnlyList<KConvexElem> hulls, PackageCache cache)
    {
        var convexElems = new ArrayProperty<StructProperty>("ConvexElems");
        foreach (var hull in hulls)
            convexElems.Add(hull.GetStructProperty());

        PropertyCollection aggProps;
        try
        {
            aggProps = GlobalUnrealObjectInfo.getDefaultStructValue(package.Game, "KAggregateGeom", true, package, cache);
            aggProps.AddOrReplaceProp(convexElems);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            aggProps = [convexElems];
        }
        return new StructProperty("KAggregateGeom", aggProps, "BrushAggGeom");
    }

    private static Color ResolveBlockingVolumeColor(IEntry volumeClass, PackageCache cache)
    {
        try
        {
            if (volumeClass is not null
                && EffectiveLightingProperties.ClassDefaultProperty<BoolProperty>(volumeClass, null, "bColored", cache)?.Value == true
                && EffectiveLightingProperties.ClassDefaultProperty<StructProperty>(volumeClass, null, "BrushColor", cache) is { } colorProp)
            {
                byte r = colorProp.GetProp<ByteProperty>("R")?.Value ?? 0;
                byte g = colorProp.GetProp<ByteProperty>("G")?.Value ?? 0;
                byte b = colorProp.GetProp<ByteProperty>("B")?.Value ?? 0;
                if (r > 0 || g > 0 || b > 0)
                    return Color.FromArgb(255, r, g, b);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to DefaultBlockingVolumeColor when game files aren't available.
        }
        return DefaultBlockingVolumeColor;
    }

    private static (IEntry ActorClass, IEntry BrushComponentClass, IEntry ComponentArchetype, IEntry SourceClass)
        ResolveBlockingVolumeTypes(IMEPackage package, PackageCache cache)
    {
        try
        {
            if (ActorCreation.FindClass(package, "BlockingVolume", cache) is { } foundClass
                && ActorCreation.ComponentTemplate(foundClass, "BrushComponent", cache) is { } template)
            {
                IEntry importedClass = ActorCreation.ImportOf(foundClass, package);
                IEntry importedBrushClass = ActorCreation.ImportOf(template.Class, package);
                IEntry importedArchetype = ActorCreation.ImportOf(template, package);
                return (importedClass, importedBrushClass, importedArchetype, foundClass);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to standard Engine imports when game files are unavailable (e.g. offline tests).
        }

        IEntry fallbackClass = package.GetEntryOrAddImport("Engine.BlockingVolume", "Class");
        IEntry fallbackBrushClass = package.GetEntryOrAddImport("Engine.BrushComponent", "Class");
        package.GetEntryOrAddImport("Engine", "Package");
        package.GetEntryOrAddImport("Engine.Default__BlockingVolume", "BlockingVolume", "Engine");
        IEntry fallbackArchetype = package.GetEntryOrAddImport("Engine.Default__BlockingVolume.BrushComponent0", "BrushComponent", "Engine");
        return (fallbackClass, fallbackBrushClass, fallbackArchetype, null);
    }

    #endregion

    #region World-Space Mesh Extraction

    internal static (List<(Vector3 A, Vector3 B, Vector3 C)> Triangles, Matrix4x4 SplitRotation)
        ExtractWorldTrianglesFromActorProxy(ActorProxy actor, PackageCache cache)
    {
        var triangles = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        var coveredExports = new HashSet<ExportEntry>();

        foreach (var component in actor.Components)
        {
            if (component is StaticMeshComponentProxy smc)
            {
                if (smc.Export is { } exp && !smc.IsStandIn) coveredExports.Add(exp);
                if (smc.TryCopyRenderedTriangles(triangles))
                    continue;
                ExportEntry meshExport = smc.StaticMeshExport
                    ?? (smc.Export is { } componentExport && !smc.IsStandIn
                        ? EffectiveLightingProperties.ResolveReference(componentExport, "StaticMesh", cache)
                        : null);
                if (meshExport is not null)
                {
                    SplineMeshDeformation deformation = smc is SplineMeshComponentProxy
                        ? TryReadSplineDeformation(smc.Properties, meshExport)
                        : null;
                    AppendStaticMeshTriangles(triangles, meshExport, smc.LocalToWorld, deformation);
                }
            }
            else if (component is SkeletalMeshComponentProxy skmc)
            {
                if (skmc.Export is { } exp && !skmc.IsStandIn) coveredExports.Add(exp);
                if (skmc.TryCopyPosedTriangles(triangles))
                    continue;
                if (skmc.Export is { } componentExport && !skmc.IsStandIn
                    && EffectiveLightingProperties.ResolveReference(componentExport, "SkeletalMesh", cache) is { } skmExport)
                {
                    AppendSkeletalMeshTriangles(triangles, skmExport, skmc.LocalToWorld);
                }
            }
        }

        // Also capture any extra mesh components owned by the actor export that the proxy didn't explicitly load
        // (for instance custom components on mod actor subclasses).
        if (actor.Export is { } actorExport && actorExport.IsA("Actor") && !actor.IsCollectionMember)
        {
            var extraComponents = CollectActorMeshComponents(actorExport, cache)
                .Where(c => !coveredExports.Contains(c))
                .ToList();
            if (extraComponents.Count > 0)
            {
                var worldTransforms = ResolveActorComponentTransforms(actorExport, actor.LocalToWorld,
                    CollectActorMeshComponents(actorExport, cache), cache);
                foreach (var extra in extraComponents)
                {
                    if (worldTransforms.TryGetValue(extra, out Matrix4x4 l2w))
                        AppendComponentTriangles(triangles, extra, l2w, cache);
                }
            }
        }

        return (triangles, actor.LocalToWorld);
    }

    internal static (List<(Vector3 A, Vector3 B, Vector3 C)> Triangles, Matrix4x4 SplitRotation)
        ExtractWorldTrianglesFromExport(ExportEntry targetExport, PackageCache cache)
    {
        var triangles = new List<(Vector3 A, Vector3 B, Vector3 C)>();

        if (targetExport.IsA("StaticMeshComponent"))
        {
            Matrix4x4 l2w = ResolveStandaloneComponentWorldMatrix(targetExport, cache);
            AppendComponentTriangles(triangles, targetExport, l2w, cache);
            return (triangles, l2w);
        }

        if (targetExport.IsA("SkeletalMeshComponent"))
        {
            Matrix4x4 l2w = ResolveStandaloneComponentWorldMatrix(targetExport, cache);
            ExportEntry parentActor = targetExport.Parent as ExportEntry;
            SkeletalPoseContext pose = TryCreateActorPoseContext(parentActor, [targetExport], cache);
            AppendComponentTriangles(triangles, targetExport, l2w, cache, pose);
            return (triangles, l2w);
        }

        // Actor export (Pawn, BioPawn, SFXStuntActor, SkeletalMeshActor, SFXSkeletalMeshActor,
        // StaticMeshActor, InterpActor, DynamicSMActor, BioArtPlaceable, etc.):
        Matrix4x4 actorWorld = GetActorWorldMatrix(targetExport, cache);
        var components = CollectActorMeshComponents(targetExport, cache);
        var transforms = ResolveActorComponentTransforms(targetExport, actorWorld, components, cache);
        SkeletalPoseContext actorPose = TryCreateActorPoseContext(targetExport, components, cache);

        foreach (var component in components)
        {
            if (transforms.TryGetValue(component, out Matrix4x4 l2w))
                AppendComponentTriangles(triangles, component, l2w, cache, actorPose);
        }

        return (triangles, actorWorld);
    }

    private static Matrix4x4 GetActorWorldMatrix(ExportEntry actorExport, PackageCache cache)
    {
        PropertyCollection props = actorExport.GetCondensedProperties(cache, resolveImports: true, mergeStructs: true);
        return ActorUtils.GetLocalToWorld(props);
    }

    private static Matrix4x4 ResolveStandaloneComponentWorldMatrix(ExportEntry componentExport, PackageCache cache)
    {
        // Member of a StaticMeshCollectionActor: its world transform is stored in the collection binary.
        if (componentExport.Parent is ExportEntry { ClassName: "StaticMeshCollectionActor" } smcaExport)
        {
            var smca = ObjectBinary.From<StaticMeshCollectionActor>(smcaExport);
            int idx = smca.Components.FindIndex(uIdx => uIdx == componentExport.UIndex);
            if (idx >= 0 && idx < smca.LocalToWorldTransforms.Count)
                return smca.LocalToWorldTransforms[idx];
        }

        // Child of a regular Actor: resolve using the actor's full component transform chain (including ParentAnimComponent).
        if (componentExport.Parent is ExportEntry parentActor && parentActor.IsA("Actor"))
        {
            Matrix4x4 actorWorld = GetActorWorldMatrix(parentActor, cache);
            var components = CollectActorMeshComponents(parentActor, cache);
            if (!components.Contains(componentExport)) components.Add(componentExport);
            var transforms = ResolveActorComponentTransforms(parentActor, actorWorld, components, cache);
            if (transforms.TryGetValue(componentExport, out Matrix4x4 resolved))
                return resolved;
        }

        PropertyCollection props = componentExport.GetCondensedProperties(cache, resolveImports: true, mergeStructs: true);
        return ComposeComponentTransform(props, Matrix4x4.Identity);
    }

    private static List<ExportEntry> CollectActorMeshComponents(ExportEntry actorExport, PackageCache cache)
    {
        var ordered = new List<ExportEntry>();
        var seen = new HashSet<ExportEntry>();

        void TryAdd(IEntry entry)
        {
            if (entry is ExportEntry exp && !exp.IsDefaultObject && !exp.IsTrash()
                && (exp.IsA("StaticMeshComponent") || exp.IsA("SkeletalMeshComponent"))
                && seen.Add(exp))
            {
                ordered.Add(exp);
            }
        }

        PropertyCollection props = actorExport.GetCondensedProperties(cache, resolveImports: true, mergeStructs: false);
        IMEPackage pcc = actorExport.FileRef;

        // Prioritize primary body/mesh properties first so ParentAnimComponent targets come before attached parts.
        ReadOnlySpan<string> primaryPropNames = ["BodyMesh", "Mesh", "SkeletalMeshComponent", "StaticMeshComponent"];
        foreach (string propName in primaryPropNames)
        {
            if (props.GetProp<ObjectProperty>(propName) is { Value: > 0 } objProp)
                TryAdd(pcc.GetEntry(objProp.Value));
        }

        // All ObjectProperty references (HeadMesh, m_oHeadMesh, HairMesh, m_oHairMesh, HeadGearMesh, m_oHeadGearMesh,
        // m_oVisorMesh, m_oFacePlateMesh, etc.).
        foreach (var objProp in props.OfType<ObjectProperty>())
        {
            if (objProp.Value > 0) TryAdd(pcc.GetEntry(objProp.Value));
        }

        // All ArrayProperty<ObjectProperty> references (Components, m_aoAccessories, etc.).
        foreach (var arrProp in props.OfType<ArrayProperty<ObjectProperty>>())
        {
            foreach (var objProp in arrProp)
            {
                if (objProp.Value > 0) TryAdd(pcc.GetEntry(objProp.Value));
            }
        }

        // Any direct child mesh component exports under this actor.
        foreach (var child in pcc.Exports)
        {
            if (child.Parent == actorExport) TryAdd(child);
        }

        return ordered;
    }

    private static Dictionary<ExportEntry, Matrix4x4> ResolveActorComponentTransforms(
        ExportEntry actorExport,
        Matrix4x4 actorWorld,
        List<ExportEntry> components,
        PackageCache cache)
    {
        var propMap = new Dictionary<ExportEntry, PropertyCollection>(components.Count);
        foreach (var cmp in components)
            propMap[cmp] = cmp.GetCondensedProperties(cache, resolveImports: true, mergeStructs: true);

        bool isStuntActor = actorExport.IsA("SFXStuntActor");
        int stuntBodyMeshUIndex = isStuntActor
            ? actorExport.GetProperty<ObjectProperty>("BodyMesh")?.Value ?? 0
            : 0;

        var resolved = new Dictionary<ExportEntry, Matrix4x4>(components.Count);
        var visiting = new HashSet<ExportEntry>();

        Matrix4x4 Resolve(ExportEntry cmp)
        {
            if (resolved.TryGetValue(cmp, out Matrix4x4 existing)) return existing;
            if (!visiting.Add(cmp)) return actorWorld;

            PropertyCollection props = propMap.TryGetValue(cmp, out var p)
                ? p
                : cmp.GetCondensedProperties(cache, resolveImports: true, mergeStructs: true);

            // SkeletalMeshComponent: ParentAnimComponent with bTransformFromAnimParent inherits parent's exact LocalToWorld.
            if (cmp.IsA("SkeletalMeshComponent"))
            {
                bool transformFromAnimParent = props.GetProp<Property>("bTransformFromAnimParent") switch
                {
                    BoolProperty flag => flag.Value,
                    IntProperty flag => flag.Value != 0,
                    _ => true
                };
                if (transformFromAnimParent
                    && props.GetProp<ObjectProperty>("ParentAnimComponent")?.ResolveToEntry(cmp.FileRef) is ExportEntry animParent
                    && animParent != cmp)
                {
                    Matrix4x4 parentL2W = Resolve(animParent);
                    resolved[cmp] = parentL2W;
                    visiting.Remove(cmp);
                    return parentL2W;
                }
            }

            Vector3? translationOverride = null;
            if (isStuntActor && (cmp.UIndex == stuntBodyMeshUIndex
                    || cmp.ObjectName.Name.Contains("Body", StringComparison.OrdinalIgnoreCase)))
            {
                Vector3 t = props.GetProp<StructProperty>("Translation") is { } tp
                    ? CommonStructs.GetVector3(tp) : Vector3.Zero;
                if (t == Vector3.Zero)
                {
                    // Matches SFXStuntActorProxy: BodyMesh default translation when CDO defaults aren't available.
                    translationOverride = new Vector3(0, 0, -88);
                }
            }

            Matrix4x4 result = ComposeComponentTransform(props, actorWorld, translationOverride);
            resolved[cmp] = result;
            visiting.Remove(cmp);
            return result;
        }

        foreach (var cmp in components) Resolve(cmp);
        return resolved;
    }

    private static Matrix4x4 ComposeComponentTransform(PropertyCollection props, Matrix4x4 parentWorld, Vector3? translationOverride = null)
    {
        float scale = props.GetProp<FloatProperty>("Scale")?.Value ?? 1f;
        Vector3 scale3D = props.GetProp<StructProperty>("Scale3D") is { } s3 ? CommonStructs.GetVector3(s3) : Vector3.One;
        Vector3 translation = translationOverride ?? (props.GetProp<StructProperty>("Translation") is { } t ? CommonStructs.GetVector3(t) : Vector3.Zero);
        Rotator rotation = props.GetProp<StructProperty>("Rotation") is { } r ? CommonStructs.GetRotator(r) : default;

        bool absoluteTranslation = props.GetProp<BoolProperty>("AbsoluteTranslation")?.Value ?? false;
        bool absoluteRotation = props.GetProp<BoolProperty>("AbsoluteRotation")?.Value ?? false;
        bool absoluteScale = props.GetProp<BoolProperty>("AbsoluteScale")?.Value ?? false;

        Matrix4x4 parentMatrix = parentWorld;
        if (absoluteTranslation)
            parentMatrix.Translation = Vector3.Zero;
        if (absoluteRotation || absoluteScale)
        {
            Vector3 x = parentMatrix.GetAxis(0);
            Vector3 y = parentMatrix.GetAxis(1);
            Vector3 z = parentMatrix.GetAxis(2);
            if (absoluteScale)
            {
                x = x.Normal();
                y = y.Normal();
                z = z.Normal();
            }
            if (absoluteRotation)
            {
                x = new Vector3(x.Length(), 0, 0);
                y = new Vector3(0, y.Length(), 0);
                z = new Vector3(0, 0, z.Length());
            }
            parentMatrix[0, 0] = x.X; parentMatrix[0, 1] = x.Y; parentMatrix[0, 2] = x.Z;
            parentMatrix[1, 0] = y.X; parentMatrix[1, 1] = y.Y; parentMatrix[1, 2] = y.Z;
            parentMatrix[2, 0] = z.X; parentMatrix[2, 1] = z.Y; parentMatrix[2, 2] = z.Z;
        }

        return ActorUtils.ComposeLocalToWorld(translation, rotation, scale * scale3D) * parentMatrix;
    }

    private sealed record SkeletalPoseContext(
        ExportEntry PrimaryComponent,
        SkeletalMesh PrimaryMesh,
        AnimSequencePlayer AnimPlayer);

    private static bool IsUprightCharacterTarget(ExportEntry export) =>
        export is not null
        && (export.IsA("Pawn") || export.IsA("SFXStuntActor") || export.IsA("SkeletalMeshActor") || export.IsA("SkeletalMeshComponent"));

    private static bool IsUprightCharacterTarget(ActorProxy actor) =>
        actor is PawnProxy or SFXStuntActorProxy or SkeletalMeshActorProxy
        || (actor?.Export is { } export && IsUprightCharacterTarget(export))
        || (actor?.Components.Any(c => c is SkeletalMeshComponentProxy) == true
            && !actor.Components.Any(c => c is StaticMeshComponentProxy));

    private static SkeletalPoseContext TryCreateActorPoseContext(
        ExportEntry actorExport,
        IReadOnlyList<ExportEntry> components,
        PackageCache cache)
    {
        if (actorExport is null || components is not { Count: > 0 }) return null;

        // Primary skeletal component is the first SkeletalMeshComponent (BodyMesh / Mesh / SkeletalMeshComponent0).
        ExportEntry primaryComponent = components.FirstOrDefault(c => c.IsA("SkeletalMeshComponent"));
        if (primaryComponent is null) return null;

        var (sequence, poseTime) = ResolveConfiguredAnimation(actorExport, primaryComponent, cache);
        if (sequence is null) return null;

        ExportEntry primaryMeshExport = ResolveMeshReference(primaryComponent, "SkeletalMesh", cache);
        if (primaryMeshExport is null) return null;

        try
        {
            SkeletalMesh primaryMesh = ObjectBinary.From<SkeletalMesh>(primaryMeshExport);
            if (primaryMesh?.RefSkeleton is not { Length: > 0 }) return null;

            if (sequence.RawAnimationData is null)
                sequence.DecompressAnimationData();

            if (sequence.Bones is null || !primaryMesh.RefSkeleton.Any(b => sequence.Bones.Any(bn => bn.Equals(b.Name.Instanced, StringComparison.OrdinalIgnoreCase))))
                return null;

            var player = new AnimSequencePlayer(primaryMesh);
            player.SetAnimation(sequence, cache, animationDataIsPrepared: true);
            player.SetCurrentTime(poseTime);
            return new SkeletalPoseContext(primaryComponent, primaryMesh, player);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static (AnimSequence Sequence, float PoseTime) ResolveConfiguredAnimation(
        ExportEntry actorExport,
        ExportEntry primaryComponent,
        PackageCache cache)
    {
        // 1) SkeletalMeshComponent.Animations (AnimNodeSequence / BioAnimNodeSequence) + AnimSets
        IMEPackage pkg = primaryComponent.FileRef;
        PropertyCollection cmpProps = primaryComponent.GetProperties();
        ExportEntry animNode = cmpProps.GetProp<ObjectProperty>("Animations")?.ResolveToEntry(pkg) as ExportEntry
            ?? pkg.Exports.FirstOrDefault(e => e.Parent == primaryComponent
                && e.ClassName is "AnimNodeSequence" or "BioAnimNodeSequence");

        if (animNode is not null)
        {
            PropertyCollection nodeProps = animNode.GetCondensedProperties(cache, resolveImports: true, mergeStructs: false);
            NameReference animName = nodeProps.GetProp<NameProperty>("AnimSeqName")?.Value ?? NameReference.None;
            if (!string.IsNullOrWhiteSpace(animName.Name) && !animName.Name.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                var animSetUIndexes = cmpProps.GetProp<ArrayProperty<ObjectProperty>>("AnimSets")?
                    .Where(r => r.Value != 0)
                    .Select(r => r.Value)
                    .ToList() ?? [];
                if (animSetUIndexes.Count == 0)
                {
                    animSetUIndexes.AddRange(pkg.Exports
                        .Where(e => e.Parent == primaryComponent && e.ClassName is "AnimSet" or "BioDynamicAnimSet")
                        .Select(e => e.UIndex));
                }

                if (FindAnimSequenceInSets(pkg, animSetUIndexes, animName, cache) is { } seq)
                {
                    float? configuredTime = nodeProps.GetProp<FloatProperty>("CurrentTime")?.Value;
                    float poseTime = configuredTime is { } t && float.IsFinite(t) && t >= 0f
                        ? (seq.SequenceLength > 0f ? Math.Clamp(t, 0f, seq.SequenceLength) : t)
                        : seq.SequenceLength * ActorPreviewAnimation.RepresentativePoseFraction;
                    return (seq, poseTime);
                }
            }
        }

        // 2) SFXStuntActor / Pawn SFXModule_Gestures default pose
        if (actorExport.IsA("SFXStuntActor") || actorExport.IsA("Pawn"))
        {
            IMEPackage actorPkg = actorExport.FileRef;
            ExportEntry gestureModule = null;
            if (actorExport.GetProperty<ArrayProperty<ObjectProperty>>("Modules") is { } modules)
            {
                foreach (var modRef in modules)
                {
                    if (modRef.ResolveToEntry(actorPkg) is ExportEntry { ClassName: "SFXModule_Gestures" } candidate)
                    {
                        gestureModule = candidate;
                        break;
                    }
                }
            }
            gestureModule ??= actorPkg.Exports.FirstOrDefault(e => e.Parent == actorExport && e.ClassName == "SFXModule_Gestures");

            if (gestureModule is not null)
            {
                PropertyCollection gestProps = gestureModule.GetCondensedProperties(cache, resolveImports: true, mergeStructs: false);
                NameReference animName = gestProps.GetProp<NameProperty>("m_nmDefaultPoseAnim")?.Value ?? NameReference.None;
                if (!string.IsNullOrWhiteSpace(animName.Name) && !animName.Name.Equals("None", StringComparison.OrdinalIgnoreCase))
                {
                    var animSetUIndexes = new List<int>();
                    if (gestProps.GetProp<ObjectProperty>("m_pDefaultPoseSet") is { Value: not 0 } defaultSet)
                        animSetUIndexes.Add(defaultSet.Value);
                    if (animSetUIndexes.Count == 0)
                    {
                        animSetUIndexes.AddRange(actorPkg.Exports
                            .Where(e => e.Parent == gestureModule && e.ClassName is "AnimSet" or "BioDynamicAnimSet")
                            .Select(e => e.UIndex));
                    }

                    if (FindAnimSequenceInSets(actorPkg, animSetUIndexes, animName, cache) is { } seq)
                        return (seq, seq.SequenceLength * ActorPreviewAnimation.RepresentativePoseFraction);
                }
            }
        }

        return (null, 0f);
    }

    private static AnimSequence FindAnimSequenceInSets(
        IMEPackage sourcePackage,
        IReadOnlyList<int> animSetUIndexes,
        NameReference animationName,
        PackageCache cache)
    {
        foreach (int animSetUIndex in animSetUIndexes)
        {
            if (animSetUIndex == 0) continue;
            ExportEntry animSet = ResolveEntryToExport(sourcePackage.GetEntry(animSetUIndex), cache);
            if (animSet?.GetProperty<ArrayProperty<ObjectProperty>>("Sequences") is not { } sequences)
                continue;

            foreach (ObjectProperty seqRef in sequences)
            {
                ExportEntry seqExport = ResolveEntryToExport(animSet.FileRef.GetEntry(seqRef.Value), cache);
                if (seqExport?.ClassName != "AnimSequence") continue;
                NameReference seqName = seqExport.GetProperty<NameProperty>("SequenceName")?.Value ?? seqExport.ObjectName;
                if (seqName.Name.Equals(animationName.Name, StringComparison.OrdinalIgnoreCase))
                    return ObjectBinary.From<AnimSequence>(seqExport);
            }
        }
        return null;
    }

    private static ExportEntry ResolveEntryToExport(IEntry entry, PackageCache cache) => entry switch
    {
        ExportEntry export => export,
        ImportEntry import => EntryImporter.ResolveImport(import, cache),
        _ => null
    };

    private static void AppendComponentTriangles(
        List<(Vector3 A, Vector3 B, Vector3 C)> triangles,
        ExportEntry componentExport,
        Matrix4x4 localToWorld,
        PackageCache cache,
        SkeletalPoseContext pose = null)
    {
        if (componentExport.IsA("StaticMeshComponent"))
        {
            ExportEntry meshExport = ResolveMeshReference(componentExport, "StaticMesh", cache);
            if (meshExport is null) return;
            SplineMeshDeformation deformation = componentExport.IsA("SplineMeshComponent")
                ? TryReadSplineDeformation(componentExport.GetCondensedProperties(cache, resolveImports: true, mergeStructs: true), meshExport)
                : null;
            AppendStaticMeshTriangles(triangles, meshExport, localToWorld, deformation);
        }
        else if (componentExport.IsA("SkeletalMeshComponent"))
        {
            ExportEntry meshExport = ResolveMeshReference(componentExport, "SkeletalMesh", cache);
            if (meshExport is null) return;
            AppendSkeletalMeshTriangles(triangles, meshExport, localToWorld, componentExport, pose);
        }
    }

    private static ExportEntry ResolveMeshReference(ExportEntry componentExport, string propertyName, PackageCache cache)
    {
        try
        {
            if (EffectiveLightingProperties.ResolveReference(componentExport, propertyName, cache) is { } resolved)
                return resolved;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fall back to direct property lookup on the export if external archetype packages aren't available.
        }

        if (componentExport.GetProperty<ObjectProperty>(propertyName) is { Value: not 0 } objProp)
        {
            IEntry entry = componentExport.FileRef.GetEntry(objProp.Value);
            return entry switch
            {
                ExportEntry export => export,
                ImportEntry import => EntryImporter.ResolveImport(import, cache),
                _ => null
            };
        }
        return null;
    }

    private static SplineMeshDeformation TryReadSplineDeformation(PropertyCollection componentProps, ExportEntry meshExport)
    {
        try
        {
            var stm = ObjectBinary.From<StaticMesh>(meshExport);
            return SplineMeshDeformation.Read(componentProps, stm.Bounds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static void AppendStaticMeshTriangles(
        List<(Vector3 A, Vector3 B, Vector3 C)> output,
        ExportEntry meshExport,
        Matrix4x4 localToWorld,
        SplineMeshDeformation deformation)
    {
        StaticMesh stm = ObjectBinary.From<StaticMesh>(meshExport);
        if (stm?.LODModels is not { Length: > 0 }) return;
        StaticMeshRenderData lod = stm.LODModels[0];
        Vector3[] positions = lod.PositionVertexBuffer?.VertexData;
        if (positions is not { Length: > 0 }) return;

        var worldPositions = new Vector3[positions.Length];
        for (int i = 0; i < positions.Length; i++)
        {
            Vector3 p = positions[i];
            if (deformation is not null)
                (p, _, _) = deformation.Deform(p, Vector3.UnitX, Vector4.UnitZ);
            worldPositions[i] = Vector3.Transform(p, localToWorld);
        }

        if (lod.IndexBuffer is { Length: >= 3 } indices)
        {
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                int i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
                if ((uint)i0 >= (uint)worldPositions.Length || (uint)i1 >= (uint)worldPositions.Length || (uint)i2 >= (uint)worldPositions.Length)
                    continue;
                output.Add((worldPositions[i0], worldPositions[i1], worldPositions[i2]));
            }
            return;
        }

        kDOPCollisionTriangle[] kdop = meshExport.Game >= MEGame.ME3
            ? stm.kDOPTreeME3UDKLE?.Triangles
            : stm.kDOPTreeME1ME2?.Triangles;
        if (kdop is { Length: > 0 })
        {
            foreach (var tri in kdop)
            {
                if ((uint)tri.Vertex1 >= (uint)worldPositions.Length || (uint)tri.Vertex2 >= (uint)worldPositions.Length || (uint)tri.Vertex3 >= (uint)worldPositions.Length)
                    continue;
                output.Add((worldPositions[tri.Vertex1], worldPositions[tri.Vertex2], worldPositions[tri.Vertex3]));
            }
        }
    }

    private static void AppendSkeletalMeshTriangles(
        List<(Vector3 A, Vector3 B, Vector3 C)> output,
        ExportEntry meshExport,
        Matrix4x4 localToWorld,
        ExportEntry componentExport = null,
        SkeletalPoseContext pose = null)
    {
        SkeletalMesh skm = ObjectBinary.From<SkeletalMesh>(meshExport);
        if (skm?.LODModels is not { Length: > 0 }) return;
        var lod = skm.LODModels[0];

        Vector3[] localPositions = null;
        if (pose is not null && skm.RefSkeleton is { Length: > 0 })
        {
            try
            {
                bool isPrimary = componentExport == pose.PrimaryComponent;
                bool followsPrimary = isPrimary
                    || componentExport?.GetProperty<ObjectProperty>("ParentAnimComponent")?.ResolveToEntry(componentExport.FileRef) == pose.PrimaryComponent;
                if (followsPrimary)
                {
                    using var renderer = new SkinnedMeshRenderer();
                    if (isPrimary)
                        renderer.BuildFromSkeletalMesh(meshExport.Game, lod);
                    else
                        renderer.BuildFromSkeletalMesh(meshExport.Game, lod, skm.RefSkeleton, pose.PrimaryMesh.RefSkeleton);
                    localPositions = renderer.ComputeSkinnedPositions(pose.AnimPlayer);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                localPositions = null;
            }
        }

        Vector3[] worldPositions;
        if (localPositions is { Length: > 0 })
        {
            worldPositions = new Vector3[localPositions.Length];
            for (int i = 0; i < localPositions.Length; i++)
                worldPositions[i] = Vector3.Transform(localPositions[i], localToWorld);
        }
        else if (meshExport.Game == MEGame.ME1)
        {
            var src = lod.ME1VertexBufferGPUSkin;
            if (src is not { Length: > 0 }) return;
            worldPositions = new Vector3[src.Length];
            for (int i = 0; i < src.Length; i++)
                worldPositions[i] = Vector3.Transform(src[i].Position, localToWorld);
        }
        else
        {
            var src = lod.VertexBufferGPUSkin?.VertexData;
            if (src is not { Length: > 0 }) return;
            worldPositions = new Vector3[src.Length];
            for (int i = 0; i < src.Length; i++)
                worldPositions[i] = Vector3.Transform(src[i].Position, localToWorld);
        }

        if (lod.IndexBuffer is not { Length: >= 3 } indices) return;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int i0 = indices[i], i1 = indices[i + 1], i2 = indices[i + 2];
            if ((uint)i0 >= (uint)worldPositions.Length || (uint)i1 >= (uint)worldPositions.Length || (uint)i2 >= (uint)worldPositions.Length)
                continue;
            output.Add((worldPositions[i0], worldPositions[i1], worldPositions[i2]));
        }
    }

    #endregion
}
