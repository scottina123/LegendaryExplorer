using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Represents a <c>LightComponent</c> export in a package together with its <c>LightGuid</c> and <c>LightmapGuid</c>.
/// </summary>
public sealed record LightGuidEntry(ExportEntry Export, Guid LightGuid, Guid LightmapGuid)
{
    public int UIndex => Export.UIndex;
    public string ClassName => Export.ClassName;
    public string ExportDisplayString => InterpreterLightGuidHelper.FormatExportDisplayString(Export);

    public Guid GetEffectiveGuid(bool preferLightmapGuid) =>
        preferLightmapGuid && LightmapGuid != Guid.Empty ? LightmapGuid : LightGuid;
}

/// <summary>
/// Display and navigation metadata resolved for a light-reference <c>Guid</c> struct property.
/// </summary>
public sealed record LightGuidDisplayInfo(
    string LightDisplayText,
    string GuidDisplayText,
    ExportEntry PrimaryExport,
    IReadOnlyList<ExportEntry> MatchingExports,
    string GoToToolTip);

/// <summary>
/// Represents a mesh/primitive export that excludes a light via <c>IrrelevantLights</c>,
/// <c>StaticallyIrrelevantLights</c>, or <c>ModelComponent</c> binary elements.
/// </summary>
public sealed record LightExclusionMatch(
    ExportEntry MeshExport,
    ExportEntry LightExport,
    string ExclusionSource,
    string AssetHint = null)
{
    public string FormatDisplayString(bool includeLightName)
    {
        string assetPart = string.IsNullOrEmpty(AssetHint) ? "" : $" [{AssetHint}]";
        string lightPart = includeLightName ? $" (excludes #{LightExport.UIndex} {LightExport.ObjectName.Instanced})" : "";
        return $"#{MeshExport.UIndex} {MeshExport.InstancedFullPath}{assetPart} — {ExclusionSource}{lightPart}";
    }
}

/// <summary>
/// Lazily-built index mapping light GUIDs to <c>LightComponent</c> exports in a single package.
/// </summary>
public sealed class PackageLightGuidIndex
{
    private readonly Dictionary<Guid, List<ExportEntry>> _byLightGuid;
    private readonly Dictionary<Guid, List<ExportEntry>> _byLightmapGuid;

    public IReadOnlyList<LightGuidEntry> AllLights { get; }

    private PackageLightGuidIndex(
        IReadOnlyList<LightGuidEntry> allLights,
        Dictionary<Guid, List<ExportEntry>> byLightGuid,
        Dictionary<Guid, List<ExportEntry>> byLightmapGuid)
    {
        AllLights = allLights;
        _byLightGuid = byLightGuid;
        _byLightmapGuid = byLightmapGuid;
    }

    public static PackageLightGuidIndex Build(IMEPackage package)
    {
        var allLights = new List<LightGuidEntry>();
        var byLightGuid = new Dictionary<Guid, List<ExportEntry>>();
        var byLightmapGuid = new Dictionary<Guid, List<ExportEntry>>();

        if (package is null)
        {
            return new PackageLightGuidIndex(allLights, byLightGuid, byLightmapGuid);
        }

        foreach (ExportEntry export in package.Exports)
        {
            if (export.IsDefaultObject
                || export.IsClass
                || export.ObjectFlags.Has(UnrealFlags.EObjectFlags.ArchetypeObject)
                || export.IsTrash()
                || !export.IsA("LightComponent"))
            {
                continue;
            }

            try
            {
                PropertyCollection props = export.GetProperties();
                Guid lightGuid = props.GetProp<StructProperty>("LightGuid") is { } lg && InterpreterLightGuidHelper.TryReadGuid(lg, out Guid parsedLightGuid)
                    ? parsedLightGuid
                    : Guid.Empty;
                Guid lightmapGuid = props.GetProp<StructProperty>("LightmapGuid") is { } lmg && InterpreterLightGuidHelper.TryReadGuid(lmg, out Guid parsedLightmapGuid)
                    ? parsedLightmapGuid
                    : Guid.Empty;

                allLights.Add(new LightGuidEntry(export, lightGuid, lightmapGuid));

                if (lightGuid != Guid.Empty)
                {
                    if (!byLightGuid.TryGetValue(lightGuid, out List<ExportEntry> list))
                    {
                        list = [];
                        byLightGuid[lightGuid] = list;
                    }
                    list.Add(export);
                }

                if (lightmapGuid != Guid.Empty)
                {
                    if (!byLightmapGuid.TryGetValue(lightmapGuid, out List<ExportEntry> list))
                    {
                        list = [];
                        byLightmapGuid[lightmapGuid] = list;
                    }
                    list.Add(export);
                }
            }
            catch
            {
                // Skip unreadable light exports rather than failing Interpreter parsing.
            }
        }

        return new PackageLightGuidIndex(allLights, byLightGuid, byLightmapGuid);
    }

    public IReadOnlyList<ExportEntry> FindMatchingLights(Guid guid, bool preferLightmapGuid)
    {
        if (guid == Guid.Empty)
        {
            return [];
        }

        if (preferLightmapGuid)
        {
            if (_byLightmapGuid.TryGetValue(guid, out List<ExportEntry> lightmapMatches))
            {
                return lightmapMatches;
            }
            if (_byLightGuid.TryGetValue(guid, out List<ExportEntry> fallbackMatches))
            {
                return fallbackMatches;
            }
            return [];
        }

        return _byLightGuid.TryGetValue(guid, out List<ExportEntry> matches)
            ? matches
            : [];
    }

    public IReadOnlyList<LightGuidEntry> GetSelectableLights(bool preferLightmapGuid) =>
        AllLights.Where(entry => entry.GetEffectiveGuid(preferLightmapGuid) != Guid.Empty).ToList();
}

/// <summary>
/// Helpers for displaying, navigating, and editing UE3 light GUID arrays (<c>IrrelevantLights</c>,
/// <c>StaticallyIrrelevantLights</c>, and <c>StaticallyRelevantLights</c>) in Interpreter.
/// </summary>
public static class InterpreterLightGuidHelper
{
    public static bool IsLightGuidArrayName(string propertyName) =>
        propertyName is "IrrelevantLights" or "StaticallyIrrelevantLights" or "StaticallyRelevantLights";

    public static bool UsesLightmapGuid(string propertyName) =>
        propertyName is "StaticallyIrrelevantLights" or "StaticallyRelevantLights";

    public static bool IsLightGuidArrayProperty(Property property) =>
        property is ArrayProperty<StructProperty> arrayProperty && IsLightGuidArrayName(arrayProperty.Name.Name);

    public static bool IsLightGuidReferenceNode(Property property, Property parentProperty) =>
        property is StructProperty { StructType: "Guid" } && IsLightGuidArrayProperty(parentProperty);

    public static string FormatExportDisplayString(ExportEntry export) =>
        export is null ? "" : $"{export.UIndex} {export.InstancedFullPath}";

    public static bool TryReadGuid(StructProperty guidProperty, out Guid guid)
    {
        guid = Guid.Empty;
        if (guidProperty is null)
        {
            return false;
        }

        IntProperty a;
        IntProperty b;
        IntProperty c;
        IntProperty d;
        if (guidProperty.Properties.Count >= 4
            && guidProperty.Properties[0] is IntProperty p0 && p0.Name.Name == "A"
            && guidProperty.Properties[1] is IntProperty p1 && p1.Name.Name == "B"
            && guidProperty.Properties[2] is IntProperty p2 && p2.Name.Name == "C"
            && guidProperty.Properties[3] is IntProperty p3 && p3.Name.Name == "D")
        {
            a = p0;
            b = p1;
            c = p2;
            d = p3;
        }
        else
        {
            a = guidProperty.GetProp<IntProperty>("A");
            b = guidProperty.GetProp<IntProperty>("B");
            c = guidProperty.GetProp<IntProperty>("C");
            d = guidProperty.GetProp<IntProperty>("D");
            if (a is null || b is null || c is null || d is null)
            {
                return false;
            }
        }

        Span<byte> bytes = stackalloc byte[16];
        int va = a.Value;
        int vb = b.Value;
        int vc = c.Value;
        int vd = d.Value;
        MemoryMarshal.Write(bytes.Slice(0, 4), in va);
        MemoryMarshal.Write(bytes.Slice(4, 4), in vb);
        MemoryMarshal.Write(bytes.Slice(8, 4), in vc);
        MemoryMarshal.Write(bytes.Slice(12, 4), in vd);
        guid = new Guid(bytes);
        return true;
    }

    public static bool WriteGuid(StructProperty guidProperty, Guid guid)
    {
        if (guidProperty is null)
        {
            return false;
        }

        IntProperty[] parts =
        [
            guidProperty.GetProp<IntProperty>("A"),
            guidProperty.GetProp<IntProperty>("B"),
            guidProperty.GetProp<IntProperty>("C"),
            guidProperty.GetProp<IntProperty>("D")
        ];
        if (parts.Any(part => part is null))
        {
            return false;
        }

        byte[] bytes = guid.ToByteArray();
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i].Value = BitConverter.ToInt32(bytes, i * sizeof(int));
        }

        return true;
    }

    public static LightGuidDisplayInfo ResolveLightGuidDisplay(Guid guid, PackageLightGuidIndex index, bool preferLightmapGuid)
    {
        if (guid == Guid.Empty)
        {
            return new LightGuidDisplayInfo(
                LightDisplayText: "",
                GuidDisplayText: $"{guid} (Empty GUID)",
                PrimaryExport: null,
                MatchingExports: [],
                GoToToolTip: "Empty GUID. Choose a light export from this package to assign its GUID.");
        }

        IReadOnlyList<ExportEntry> matches = index?.FindMatchingLights(guid, preferLightmapGuid) ?? [];
        if (matches.Count > 0)
        {
            ExportEntry primary = matches[0];
            string primaryLabel = FormatExportDisplayString(primary);
            string displayText = matches.Count == 1
                ? primaryLabel
                : $"{primaryLabel} (+{matches.Count - 1} more)";
            string toolTip = matches.Count == 1
                ? $"Open {primaryLabel} in Package Editor. Outside Package Editor or with Shift-click, open a new window."
                : $"Open {primaryLabel} in Package Editor. Outside Package Editor or with Shift-click, open a new window.\n\nMultiple lights share this GUID:\n{string.Join("\n", matches.Select(FormatExportDisplayString))}";

            return new LightGuidDisplayInfo(
                LightDisplayText: displayText,
                GuidDisplayText: $"({guid})",
                PrimaryExport: primary,
                MatchingExports: matches,
                GoToToolTip: toolTip);
        }

        return new LightGuidDisplayInfo(
            LightDisplayText: "",
            GuidDisplayText: $"{guid} (Not in this package)",
            PrimaryExport: null,
            MatchingExports: [],
            GoToToolTip: "No matching light export was found in this package (it may belong to another streaming level).");
    }

    public static bool IsLightExclusionLookupTarget(ExportEntry export)
    {
        if (export is null
            || export.IsDefaultObject
            || export.IsClass
            || export.ObjectFlags.Has(UnrealFlags.EObjectFlags.ArchetypeObject)
            || export.IsTrash())
        {
            return false;
        }

        return export.IsA("LightComponent")
               || export.IsA("Light")
               || export.ClassName == nameof(StaticLightCollectionActor);
    }

    public static IReadOnlyList<LightGuidEntry> ResolveLightGuidTargets(ExportEntry export)
    {
        if (!IsLightExclusionLookupTarget(export))
        {
            return [];
        }

        if (export.IsA("LightComponent"))
        {
            return TryCreateLightGuidEntry(export, out LightGuidEntry entry) ? [entry] : [];
        }

        if (export.IsA("Light"))
        {
            ExportEntry component = ResolveLightActorComponent(export);
            return component is not null && TryCreateLightGuidEntry(component, out LightGuidEntry entry)
                ? [entry]
                : [];
        }

        if (export.ClassName == nameof(StaticLightCollectionActor))
        {
            var results = new List<LightGuidEntry>();
            var seen = new HashSet<int>();

            try
            {
                StaticLightCollectionActor collection = export.GetBinaryData<StaticLightCollectionActor>();
                if (collection?.Components is not null)
                {
                    foreach (int uIndex in collection.Components)
                    {
                        if (export.FileRef.TryGetUExport(uIndex, out ExportEntry comp)
                            && seen.Add(comp.UIndex)
                            && IsValidLightComponentExport(comp)
                            && TryCreateLightGuidEntry(comp, out LightGuidEntry entry))
                        {
                            results.Add(entry);
                        }
                    }
                }
            }
            catch
            {
                // Fall through to child exports if collection binary is unreadable.
            }

            foreach (ExportEntry child in export.GetChildren().OfType<ExportEntry>())
            {
                if (seen.Add(child.UIndex)
                    && IsValidLightComponentExport(child)
                    && TryCreateLightGuidEntry(child, out LightGuidEntry entry))
                {
                    results.Add(entry);
                }
            }

            return results;
        }

        return [];
    }

    public static List<LightExclusionMatch> FindMeshesExcludingLights(IMEPackage package, IReadOnlyList<LightGuidEntry> lights)
    {
        var matches = new List<LightExclusionMatch>();
        if (package is null || lights is null || lights.Count == 0)
        {
            return matches;
        }

        var byLightGuid = new Dictionary<Guid, List<LightGuidEntry>>();
        var byLightmapOrLightGuid = new Dictionary<Guid, List<LightGuidEntry>>();

        foreach (LightGuidEntry light in lights)
        {
            if (light is null)
            {
                continue;
            }

            if (light.LightGuid != Guid.Empty)
            {
                AddGuidTarget(byLightGuid, light.LightGuid, light);
                AddGuidTarget(byLightmapOrLightGuid, light.LightGuid, light);
            }

            if (light.LightmapGuid != Guid.Empty && light.LightmapGuid != light.LightGuid)
            {
                AddGuidTarget(byLightmapOrLightGuid, light.LightmapGuid, light);
            }
        }

        if (byLightGuid.Count == 0 && byLightmapOrLightGuid.Count == 0)
        {
            return matches;
        }

        foreach (ExportEntry candidate in package.Exports)
        {
            if (candidate.IsDefaultObject
                || candidate.IsClass
                || candidate.ObjectFlags.Has(UnrealFlags.EObjectFlags.ArchetypeObject)
                || candidate.IsTrash()
                || !candidate.IsA("PrimitiveComponent"))
            {
                continue;
            }

            string assetHint = null;
            try
            {
                PropertyCollection props = candidate.GetProperties();
                assetHint = GetPrimitiveAssetHint(candidate, props);

                if (byLightGuid.Count > 0
                    && props.GetProp<ArrayProperty<StructProperty>>("IrrelevantLights") is { Count: > 0 } irrelevantLights)
                {
                    var matchedLights = new HashSet<int>();
                    foreach (StructProperty guidProp in irrelevantLights)
                    {
                        if (TryReadGuid(guidProp, out Guid guid)
                            && byLightGuid.TryGetValue(guid, out List<LightGuidEntry> hitLights))
                        {
                            foreach (LightGuidEntry hitLight in hitLights)
                            {
                                if (matchedLights.Add(hitLight.UIndex))
                                {
                                    matches.Add(new LightExclusionMatch(candidate, hitLight.Export, "IrrelevantLights", assetHint));
                                }
                            }
                        }
                    }
                }

                if (byLightmapOrLightGuid.Count > 0
                    && props.GetProp<ArrayProperty<StructProperty>>("StaticallyIrrelevantLights") is { Count: > 0 } statIrrelLights)
                {
                    var matchedLights = new HashSet<int>();
                    foreach (StructProperty guidProp in statIrrelLights)
                    {
                        if (TryReadGuid(guidProp, out Guid guid)
                            && byLightmapOrLightGuid.TryGetValue(guid, out List<LightGuidEntry> hitLights))
                        {
                            foreach (LightGuidEntry hitLight in hitLights)
                            {
                                if (matchedLights.Add(hitLight.UIndex))
                                {
                                    matches.Add(new LightExclusionMatch(candidate, hitLight.Export, "StaticallyIrrelevantLights", assetHint));
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Skip unreadable primitive properties rather than failing the scan.
            }

            if (byLightGuid.Count > 0 && candidate.IsA("ModelComponent"))
            {
                try
                {
                    ModelComponent mc = candidate.GetBinaryData<ModelComponent>();
                    if (mc?.Elements is { Length: > 0 })
                    {
                        var perLightElements = new Dictionary<int, (ExportEntry LightExport, List<int> Elements)>();
                        for (int i = 0; i < mc.Elements.Length; i++)
                        {
                            Guid[] elementIrrel = mc.Elements[i].IrrelevantLights;
                            if (elementIrrel is null || elementIrrel.Length == 0)
                            {
                                continue;
                            }

                            var seenInElement = new HashSet<int>();
                            foreach (Guid guid in elementIrrel)
                            {
                                if (byLightGuid.TryGetValue(guid, out List<LightGuidEntry> hitLights))
                                {
                                    foreach (LightGuidEntry hitLight in hitLights)
                                    {
                                        if (!seenInElement.Add(hitLight.UIndex))
                                        {
                                            continue;
                                        }

                                        if (!perLightElements.TryGetValue(hitLight.UIndex, out var entry))
                                        {
                                            entry = (hitLight.Export, []);
                                            perLightElements[hitLight.UIndex] = entry;
                                        }
                                        entry.Elements.Add(i);
                                    }
                                }
                            }
                        }

                        foreach ((ExportEntry lightExport, List<int> elementIndices) in perLightElements.Values)
                        {
                            string elemText = elementIndices.Count == 1
                                ? $"ModelComponent Element[{elementIndices[0]}].IrrelevantLights"
                                : $"ModelComponent Elements[{string.Join(", ", elementIndices)}].IrrelevantLights";
                            matches.Add(new LightExclusionMatch(candidate, lightExport, elemText, assetHint));
                        }
                    }
                }
                catch
                {
                    // Skip unreadable ModelComponent binary rather than failing the scan.
                }
            }
        }

        return matches;
    }

    private static void AddGuidTarget(Dictionary<Guid, List<LightGuidEntry>> map, Guid guid, LightGuidEntry light)
    {
        if (!map.TryGetValue(guid, out List<LightGuidEntry> list))
        {
            list = [];
            map[guid] = list;
        }
        if (list.All(existing => existing.UIndex != light.UIndex))
        {
            list.Add(light);
        }
    }

    private static bool IsValidLightComponentExport(ExportEntry export) =>
        export is not null
        && !export.IsDefaultObject
        && !export.IsClass
        && !export.ObjectFlags.Has(UnrealFlags.EObjectFlags.ArchetypeObject)
        && !export.IsTrash()
        && export.IsA("LightComponent");

    private static ExportEntry ResolveLightActorComponent(ExportEntry actorExport)
    {
        try
        {
            if (actorExport.GetProperty<ObjectProperty>("LightComponent")?.ResolveToEntry(actorExport.FileRef) is ExportEntry comp
                && IsValidLightComponentExport(comp))
            {
                return comp;
            }
        }
        catch
        {
            // Fall through to child lookup.
        }

        return actorExport.GetChildren()
            .OfType<ExportEntry>()
            .FirstOrDefault(IsValidLightComponentExport);
    }

    private static bool TryCreateLightGuidEntry(ExportEntry lightComponent, out LightGuidEntry entry)
    {
        entry = null;
        try
        {
            PropertyCollection props = lightComponent.GetProperties();
            Guid lightGuid = props.GetProp<StructProperty>("LightGuid") is { } lg && TryReadGuid(lg, out Guid parsedLightGuid)
                ? parsedLightGuid
                : Guid.Empty;
            Guid lightmapGuid = props.GetProp<StructProperty>("LightmapGuid") is { } lmg && TryReadGuid(lmg, out Guid parsedLightmapGuid)
                ? parsedLightmapGuid
                : Guid.Empty;
            entry = new LightGuidEntry(lightComponent, lightGuid, lightmapGuid);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetPrimitiveAssetHint(ExportEntry candidate, PropertyCollection props)
    {
        if (props.GetProp<ObjectProperty>("StaticMesh")?.ResolveToEntry(candidate.FileRef) is { } staticMesh)
        {
            return staticMesh.ObjectName.Instanced;
        }

        if (props.GetProp<ObjectProperty>("SkeletalMesh")?.ResolveToEntry(candidate.FileRef) is { } skeletalMesh)
        {
            return skeletalMesh.ObjectName.Instanced;
        }

        return null;
    }
}
