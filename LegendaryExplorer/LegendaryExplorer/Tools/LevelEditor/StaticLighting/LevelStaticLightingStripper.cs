using System;
using System.Collections.Generic;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.LevelEditor;

/// <summary>Counts of components modified by a level-wide static lighting strip pass.</summary>
public readonly record struct LevelStaticLightingStripResult(
    int LightMapComponentsStripped,
    int ShadowMapComponentsStripped,
    int ComponentsModified)
{
    public static LevelStaticLightingStripResult operator +(LevelStaticLightingStripResult a, LevelStaticLightingStripResult b) =>
        new(a.LightMapComponentsStripped + b.LightMapComponentsStripped,
            a.ShadowMapComponentsStripped + b.ShadowMapComponentsStripped,
            a.ComponentsModified + b.ComponentsModified);
}

/// <summary>
/// Strips precomputed lightmaps and/or shadowmaps from every static lighting component in a level package
/// (StaticMeshComponent and its binary subclasses, BSP ModelComponents, and TerrainComponents).
/// </summary>
public static class LevelStaticLightingStripper
{
    public static LevelStaticLightingStripResult Strip(IMEPackage package, bool stripLightMaps, bool stripShadowMaps)
    {
        if (package is null || (!stripLightMaps && !stripShadowMaps))
            return default;

        int lightMapComponents = 0;
        int shadowMapComponents = 0;
        int modifiedComponents = 0;

        foreach (ExportEntry export in package.Exports)
        {
            if (export.IsDefaultObject || export.ObjectFlags.Has(UnrealFlags.EObjectFlags.ArchetypeObject))
                continue;

            bool strippedLightMap = false;
            bool strippedShadowMap = false;

            switch (export.ClassName)
            {
                case "StaticMeshComponent":
                case "SplineMeshComponent":
                case "InteractiveFoliageComponent":
                case "FracturedStaticMeshComponent":
                case "FracturedSkinnedMeshComponent":
                case "CoverMeshComponent":
                    StripStaticMeshComponent(export, stripLightMaps, stripShadowMaps, out strippedLightMap, out strippedShadowMap);
                    break;

                case "ModelComponent":
                    StripModelComponent(export, stripLightMaps, stripShadowMaps, out strippedLightMap, out strippedShadowMap);
                    break;

                case "TerrainComponent":
                    StripTerrainComponent(export, stripLightMaps, stripShadowMaps, out strippedLightMap, out strippedShadowMap);
                    break;
            }

            if (strippedLightMap) lightMapComponents++;
            if (strippedShadowMap) shadowMapComponents++;
            if (strippedLightMap || strippedShadowMap) modifiedComponents++;
        }

        return new LevelStaticLightingStripResult(lightMapComponents, shadowMapComponents, modifiedComponents);
    }

    private static void StripStaticMeshComponent(
        ExportEntry export,
        bool stripLightMaps,
        bool stripShadowMaps,
        out bool strippedLightMap,
        out bool strippedShadowMap)
    {
        strippedLightMap = false;
        strippedShadowMap = false;

        var smc = ObjectBinary.From<StaticMeshComponent>(export);
        if (smc?.LODData is not { Length: > 0 })
            return;

        foreach (StaticMeshComponentLODInfo lod in smc.LODData)
        {
            if (stripLightMaps && lod.LightMap is { LightMapType: not ELightMapType.LMT_None })
            {
                lod.LightMap = new LightMap();
                strippedLightMap = true;
            }

            if (stripShadowMaps && (lod.ShadowMaps is { Length: > 0 } || lod.ShadowVertexBuffers is { Length: > 0 }))
            {
                lod.ShadowMaps = [];
                lod.ShadowVertexBuffers = [];
                strippedShadowMap = true;
            }
        }

        if (strippedLightMap || strippedShadowMap)
        {
            PropertyCollection props = export.GetProperties();
            if (props.RemoveNamedProperty("IrrelevantLights"))
            {
                export.WritePropertiesAndBinary(props, smc);
            }
            else
            {
                export.WriteBinary(smc);
            }
        }
    }

    private static void StripModelComponent(
        ExportEntry export,
        bool stripLightMaps,
        bool stripShadowMaps,
        out bool strippedLightMap,
        out bool strippedShadowMap)
    {
        strippedLightMap = false;
        strippedShadowMap = false;

        var mc = ObjectBinary.From<ModelComponent>(export);
        if (mc?.Elements is not { Length: > 0 })
            return;

        foreach (ModelElement element in mc.Elements)
        {
            if (stripLightMaps && element.LightMap is { LightMapType: not ELightMapType.LMT_None })
            {
                element.LightMap = new LightMap();
                strippedLightMap = true;
            }

            if (stripShadowMaps && element.ShadowMaps is { Length: > 0 })
            {
                element.ShadowMaps = [];
                strippedShadowMap = true;
            }
        }

        if (strippedLightMap || strippedShadowMap)
            export.WriteBinary(mc);
    }

    private static void StripTerrainComponent(
        ExportEntry export,
        bool stripLightMaps,
        bool stripShadowMaps,
        out bool strippedLightMap,
        out bool strippedShadowMap)
    {
        strippedLightMap = false;
        strippedShadowMap = false;

        if (stripLightMaps)
        {
            var tc = ObjectBinary.From<TerrainComponent>(export);
            if (tc?.LightMap is { LightMapType: not ELightMapType.LMT_None })
            {
                tc.LightMap = new LightMap();
                export.WriteBinary(tc);
                strippedLightMap = true;
            }
        }

        if (stripShadowMaps)
        {
            PropertyCollection props = export.GetProperties();
            if (props.GetProp<ArrayProperty<ObjectProperty>>("ShadowMaps") is { Count: > 0 })
            {
                props.RemoveNamedProperty("ShadowMaps");
                export.WriteProperties(props);
                strippedShadowMap = true;
            }
        }
    }

    public static string FormatSummary(
        LevelStaticLightingStripResult result,
        int levelCount,
        bool strippedLightMaps,
        bool strippedShadowMaps)
    {
        string levelPhrase = levelCount == 1 ? "the selected level" : $"{levelCount} selected levels";
        if (result.ComponentsModified == 0)
        {
            string target = (strippedLightMaps, strippedShadowMaps) switch
            {
                (true, true) => "lightmaps or shadowmaps",
                (true, false) => "lightmaps",
                (false, true) => "shadowmaps",
                _ => "static lighting"
            };
            return $"No {target} were found to strip in {levelPhrase}.";
        }

        var parts = new List<string>(2);
        if (strippedLightMaps)
            parts.Add($"lightmaps from {FormatComponents(result.LightMapComponentsStripped)}");
        if (strippedShadowMaps)
            parts.Add($"shadowmaps from {FormatComponents(result.ShadowMapComponentsStripped)}");

        string scope = levelCount == 1 ? "in 1 level" : $"across {levelCount} levels";
        return $"Stripped {string.Join(" and ", parts)} {scope}.\n\nUse Save All (or Save Individual File) to write the modified packages to disk.";
    }

    private static string FormatComponents(int count) => count == 1 ? "1 component" : $"{count:N0} components";
}
