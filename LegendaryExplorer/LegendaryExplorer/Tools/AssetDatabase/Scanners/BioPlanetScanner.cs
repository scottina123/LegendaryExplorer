using LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners;

/// <summary>
/// Captures the scalar/vector MIC override populations actually used by BioPlanet surface and
/// cloud layers. The Asset Database consumer filters mod records out before randomization.
/// </summary>
internal sealed class BioPlanetScanner : AssetScanner
{
    public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
    {
        if (e.IsDefault || e.ClassName != "BioPlanet")
        {
            return;
        }

        ScanLayer(e, db, "PlanetMaterial", BioPlanetMaterialLayer.Planet);
        ScanLayer(e, db, "CloudMaterial", BioPlanetMaterialLayer.Cloud);
    }

    private static void ScanLayer(ExportScanInfo e, ConcurrentAssetDB db, string propertyName,
        BioPlanetMaterialLayer layer)
    {
        if (e.Properties.GetProp<ObjectProperty>(propertyName)?.ResolveToEntry(e.Export.FileRef)
            is not ExportEntry material)
        {
            return;
        }

        var scalars = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var vectors = new Dictionary<string, BioPlanetVectorParameterRecord>(StringComparer.OrdinalIgnoreCase);
        ReadMaterialOverrides(e, material, scalars, vectors, []);
        if (scalars.Count == 0 && vectors.Count == 0)
        {
            return;
        }

        var profile = new BioPlanetMaterialProfileRecord(
            e.Export.InstancedFullPath,
            material.InstancedFullPath,
            layer,
            e.FileKey,
            e.Export.UIndex,
            material.UIndex,
            e.IsMod,
            e.IsDlc,
            scalars.OrderBy(parameter => parameter.Key, StringComparer.OrdinalIgnoreCase)
                .Select(parameter => new BioPlanetScalarParameterRecord(parameter.Key, parameter.Value))
                .ToArray(),
            vectors.Values.OrderBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase).ToArray());
        db.GeneratedBioPlanetMaterials.TryAdd($"{e.FileKey}:{e.Export.UIndex}:{(byte)layer}", profile);
    }

    private static void ReadMaterialOverrides(ExportScanInfo e, ExportEntry material,
        IDictionary<string, float> scalars,
        IDictionary<string, BioPlanetVectorParameterRecord> vectors,
        HashSet<int> visited)
    {
        if (!visited.Add(material.UIndex))
        {
            return;
        }

        PropertyCollection materialProps = e.GetOtherExportProperties(material);
        if (materialProps is null)
        {
            return;
        }

        if (materialProps.GetProp<ObjectProperty>("Parent")?.ResolveToEntry(material.FileRef)
            is ExportEntry parent)
        {
            ReadMaterialOverrides(e, parent, scalars, vectors, visited);
        }

        if (materialProps.GetProp<ArrayProperty<StructProperty>>("ScalarParameterValues") is { } scalarProps)
        {
            foreach (StructProperty sp in scalarProps)
            {
                string paramName = sp?.GetProp<NameProperty>("ParameterName")?.Value.Instanced;
                FloatProperty paramValue = sp?.GetProp<FloatProperty>("ParameterValue");
                if (paramValue is not null && IsValidParameter(paramName) && float.IsFinite(paramValue.Value))
                {
                    scalars[paramName] = paramValue.Value;
                }
            }
        }

        if (materialProps.GetProp<ArrayProperty<StructProperty>>("VectorParameterValues") is { } vectorProps)
        {
            foreach (StructProperty vp in vectorProps)
            {
                string paramName = vp?.GetProp<NameProperty>("ParameterName")?.Value.Instanced;
                StructProperty color = vp?.GetProp<StructProperty>("ParameterValue");
                if (color is null || !IsValidParameter(paramName))
                {
                    continue;
                }

                float r = color.GetProp<FloatProperty>("R")?.Value ?? 0f;
                float g = color.GetProp<FloatProperty>("G")?.Value ?? 0f;
                float b = color.GetProp<FloatProperty>("B")?.Value ?? 0f;
                float a = color.GetProp<FloatProperty>("A")?.Value ?? 0f;
                if (float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b) && float.IsFinite(a))
                {
                    vectors[paramName] = new BioPlanetVectorParameterRecord(paramName, r, g, b, a);
                }
            }
        }
    }

    private static bool IsValidParameter(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.Equals(NameReference.None.Name, StringComparison.OrdinalIgnoreCase);
}
