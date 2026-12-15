using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace LegendaryExplorer.Tools.PackageEditor;

/// <summary>
/// Thane's LE2 and LE3 heads share all four vertex buffers. Drell.pcc holds his mesh, sockets,
/// the fitted targets and complete mip chains. The small per-game packages supply native shader
/// dependencies. LE1 pairs the Wrex three-map face shader with the humanoid eye shader.
/// </summary>
internal static class DrellMorph
{
    internal const string Group = "LEX_Drell";
    internal const string HeadPrefix = "DRL_HED_LEX_";
    internal const string LibraryHead = HeadPrefix + "Base_MDL";
    internal const string FaceMaterialPath = Group + ".DRL_HED_LEX_Face_MAT";
    internal const string IrisParameter = "EYE_Iris_Colour_Vector";
    internal static readonly string[] Tones = DrellSkinTint.Presets.Keys.ToArray();
    internal static string LibraryPath => Path.Combine(AppContext.BaseDirectory, "Resources", "Morphs", "Drell.pcc");
    internal static string DiffuseParameter(MEGame game) => game == MEGame.LE1 ? "Wrex_Diff" : "Diff";
    internal static string SkinPath(string tone) => $"{Group}.DRL_Head_Diff_{tone}";

    internal static bool IsHead(ExportEntry head) =>
        head is { ClassName: "SkeletalMesh" } && head.Game.IsLEGame()
        && head.ObjectName.Name.StartsWith(HeadPrefix, StringComparison.OrdinalIgnoreCase)
        && head.ParentInstancedFullPath.Equals(Group, StringComparison.OrdinalIgnoreCase);

    internal static IMEPackage OpenTemplate(MEGame game, string previewPath)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Resources", "Morphs", $"Drell_{game}.pcc");
        using var file = File.OpenRead(path);
        var draft = MEPackageHandler.OpenMEPackageFromStream(file, previewPath);
        if (draft.Game == game) return draft;
        draft.Dispose();
        throw new InvalidDataException($"Incorrect game for Drell material template {path}.");
    }

    internal static ExportEntry Create(IMEPackage draft, CancellationToken token, out ExportEntry[] bundledTextures)
    {
        using var library = MEPackageHandler.OpenMEPackage(LibraryPath, forceLoadFromDisk: true);
        var group = draft.FindExport(Group, "Package");
        var source = library.FindExport($"{Group}.{LibraryHead}", "SkeletalMesh");
        var faceMaterial = draft.FindExport(FaceMaterialPath, "MaterialInstanceConstant");
        var eyes = draft.FindExport(Group + ".DRL_HED_LEX_Eye_MAT", "MaterialInstanceConstant");
        if (group == null || source == null || faceMaterial == null || eyes == null)
            throw new InvalidDataException("The bundled Drell mesh or materials are missing.");

        var textures = new List<ExportEntry>();
        ExportEntry Copy(string path)
        {
            token.ThrowIfCancellationRequested();
            var texture = library.FindExport(path, "Texture2D")
                ?? throw new InvalidDataException($"Missing Drell texture {path}.");
            var copy = MorphDraft.CopyTexture(texture, group);
            textures.Add(copy);
            return copy;
        }

        string normalSuffix = draft.Game == MEGame.LE3 ? "" : "_BC5";
        string diffuse = DiffuseParameter(draft.Game);
        var green = Copy(SkinPath(Tones[0]));
        var colors = new ArrayProperty<StructProperty>("m_aColorOverrides");
        foreach (var material in new[] { faceMaterial, eyes })
        {
            var properties = material.GetProperties();
            var parameters = properties.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues");
            foreach (var parameter in parameters)
            {
                var key = parameter.GetProp<NameProperty>("ParameterName").Value.Name;
                var texture = key switch
                {
                    "Diff" or "Wrex_Diff" => green,
                    "Normal" or "Wrex_Norm" => Copy(Group + ".DRL_Head_Norm" + normalSuffix),
                    "Spec" => Copy(Group + ".DRL_Head_Spec"),
                    // LE1 expects specular color and gloss in alpha, not the Drell channel mask.
                    "Wrex_Spec" => Copy(Group + ".DRL_Head_Spec_LE1"),
                    "EYE_Diff" => Copy(Group + ".DRL_Eye_Diff"),
                    "EYE_Mask" => Copy(Group + ".DRL_Eye_Mask"),
                    "EYE_Iris_Norm" => Copy(Group + ".DRL_Eye_Iris_Norm" + normalSuffix),
                    "EYE_Lens_Norm" => Copy(Group + ".DRL_Eye_Lens_Norm" + normalSuffix),
                    _ => throw new InvalidDataException($"Unrecognized Drell texture parameter {key}.")
                };
                parameter.GetProp<ObjectProperty>("ParameterValue").Value = texture.UIndex;
            }

            if (material == faceMaterial)
            {
                // Keep the other swatches reachable through the dependency graph. A saved face
                // can then change skin without another import or another cache append.
                var original = parameters.Single(p => p.GetProp<NameProperty>("ParameterName").Value == diffuse);
                foreach (string tone in Tones.Skip(1))
                {
                    var alternate = original.DeepClone();
                    alternate.GetProp<NameProperty>("ParameterName").Value = $"DRL_Skin_{tone}";
                    alternate.GetProp<ObjectProperty>("ParameterValue").Value = Copy(SkinPath(tone)).UIndex;
                    alternate.Properties.AddOrReplaceProp(Guid.Empty.ToGuidStructProp("ExpressionGUID"));
                    parameters.Add(alternate);
                }
            }
            foreach (var vector in properties.GetProp<ArrayProperty<StructProperty>>("VectorParameterValues")?.AsEnumerable() ?? [])
            {
                string key = vector.GetProp<NameProperty>("ParameterName").Value.Name;
                if (key is not (IrisParameter or "EYE_White_Colour_Vector" or "TMIS_COLOR")) continue;
                var c = CommonStructs.GetLinearColor(vector.GetProp<StructProperty>("ParameterValue"));
                if (draft.Game == MEGame.LE1 && key == IrisParameter) c = new LinearColor(.54f, .74f, .07f, 1);
                colors.Add(new StructProperty("ColorParameter", false, new NameProperty(key, "nName"),
                    CommonStructs.LinearColorProp(c.R, c.G, c.B, c.A, "cValue")));
            }
            material.WriteProperties(properties);
        }

        using var cache = new PackageCache();
        using var options = new RelinkerOptionsPackage { Cache = cache, ImportExportDependencies = true };
        var issues = EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies,
            source, draft, group, true, options, out var entry);
        if (issues.Count != 0 || entry is not ExportEntry head)
            throw new InvalidDataException($"Could not import the Drell head. {issues.FirstOrDefault()?.Message}");
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        mesh.Materials = [faceMaterial.UIndex, eyes.UIndex];
        head.WriteBinary(mesh);

        var face = MorphDraft.CreateFace(head);
        var materialOverride = draft.GetUExport(face.GetProperty<ObjectProperty>("m_oMaterialOverrides").Value);
        materialOverride.WriteProperties([colors, new ArrayProperty<StructProperty>("m_aScalarOverrides"),
            new ArrayProperty<StructProperty>([new StructProperty("TextureParameter", false,
                new NameProperty(diffuse, "nName"), new ObjectProperty(green, "m_pTexture"))], "m_aTextureOverrides")]);
        bundledTextures = textures.ToArray();
        return face;
    }
}
