using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LegendaryExplorer.Tools.PackageEditor;

/// <summary>
/// The library holds TUF_HED_PROa_MDL and TUH_HED_PROa_Eye_Mat1a from BioD_CitCas_440Garrus,
/// the face parameters and complete cooked mip chains. Each game supplies its native turian shaders.
/// The targets were fitted from 48 LE3 turian face profiles, then transferred by position to all
/// three female LODs. Male vertex indices and head-spike movements do not apply to this mesh.
/// </summary>
internal static class TurianFemaleMorph
{
    private const string Group = "LEX_TurianFemale";
    internal const string LibraryHead = "TUF_HED_PROBase_MDL";
    internal const string HeadPath = Group + "." + LibraryHead;
    private const string HeadPrefix = "TUF_HED_LEX_";
    internal const string FaceMaterialPath = Group + ".TUF_HED_PROBase_MAT_1a";
    internal const string LegacyDiffuse = Group + ".TUF_HED_PROa_Diff";
    internal const string CleanDiffuse = Group + ".TUF_HED_PROa_Diff_Clean";
    internal const string TattooMask = Group + ".TUF_HED_PROa_TattooMask";
    internal const string NoTattoo = Group + ".TUF_HED_PROa_NoTattoo";
    internal static string LibraryPath => Path.Combine(AppContext.BaseDirectory, "Resources", "Morphs", "TurianFemale.pcc");

    internal static bool IsHead(ExportEntry head) =>
        head is { ClassName: "SkeletalMesh" } && head.Game.IsLEGame()
        && (head.InstancedFullPath.Equals(HeadPath, StringComparison.OrdinalIgnoreCase)
            || head.ObjectName.Name.StartsWith(HeadPrefix, StringComparison.OrdinalIgnoreCase)
            && head.ObjectName.Name.EndsWith("_MDL", StringComparison.OrdinalIgnoreCase)
            && head.ParentInstancedFullPath.Equals(Group, StringComparison.OrdinalIgnoreCase));

    internal static string UniqueHeadName(IMEPackage destination, string morphName)
    {
        // Separate even identically named morphs in different PCCs while sharing textures and materials.
        string name;
        do
        {
            name = $"{HeadPrefix}{morphName}_{Guid.NewGuid().ToString("N")[..12]}_MDL";
        } while (destination.FindEntry($"{Group}.{name}") != null);
        return name;
    }

    internal static void AdaptRandomizedMaterials(Dictionary<string, float> scalars, Dictionary<string, LinearColor> colors)
    {
        // The male profiles select channels in different masks. Keep the female mask selectors
        // and the user's tattoo state. Zero skin specular power lights the entire female head.
        foreach (string key in scalars.Keys.ToArray())
            if (!key.Equals("TUR_HED_Diffuse02_Scalar", StringComparison.OrdinalIgnoreCase)) scalars.Remove(key);
        scalars["TUR_HED_Spwr_Skin_Scalar"] = 1f;
        scalars["TUR_HED_Spwr_Bone_Scalar"] = 1f;

        foreach (string key in colors.Keys.ToArray())
        {
            if (!RandomizedTints.Contains(key)) colors.Remove(key);
        }

        // The female tattoo covers a much larger area. Scale bright paint in linear space
        // without changing its hue or dimming darker paints.
        const float maxPaint = 0.24f;
        if (colors.TryGetValue("TUR_HED_Tatt_Colour", out var paint))
        {
            float peak = Math.Max(paint.R, Math.Max(paint.G, paint.B));
            if (peak > maxPaint)
            {
                float scale = maxPaint / peak;
                colors["TUR_HED_Tatt_Colour"] = new LinearColor(paint.R * scale, paint.G * scale, paint.B * scale, paint.A);
            }
        }
    }

    private static readonly HashSet<string> RandomizedTints = new(StringComparer.OrdinalIgnoreCase)
    {
        "SkinTone", "EYE_Tint", "TUR_HED_Diff_02_Colour", "TUR_HED_Diff_Tint_Bone",
        "TUR_HED_Diff_Tint_Socket", "TUR_HED_Diff_Tint_Teeth", "TUR_HED_Tatt_Colour"
    };

    internal static ExportEntry Create(ExportEntry nativeHead, out ExportEntry[] bundledTextures)
    {
        var draft = nativeHead.FileRef;
        using var library = MEPackageHandler.OpenMEPackage(LibraryPath, forceLoadFromDisk: true);
        var source = library.FindExport(HeadPath, "SkeletalMesh");
        var defaults = library.FindExport("TurianFemale.BioMaterialOverride", "BioMaterialOverride").GetProperties();
        var group = draft.CreatePackageExport(Group);
        var textures = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);

        ExportEntry CopyTexture(ExportEntry original)
        {
            var texture = draft.CreateExport(original.ObjectName, "Texture2D", group, indexed: false);
            texture.ObjectFlags = original.ObjectFlags;
            // Re-serialize to include the LE1/LE2 source-art header without decoding the mip chain.
            var binary = ObjectBinary.From<UTexture2D>(original);
            binary.SourceArt = [];
            texture.WritePropertiesAndBinary(original.GetProperties(), binary);
            return texture;
        }

        foreach (var item in defaults.GetProp<ArrayProperty<StructProperty>>("m_aTextureOverrides"))
        {
            var name = item.GetProp<NameProperty>("nName");
            var reference = item.GetProp<ObjectProperty>("m_pTexture");
            var original = library.GetUExport(reference.Value);
            if (draft.Game != MEGame.LE3)
            {
                if (name.Value == "EYE_Diff") name.Value = "TUR_EYE_Diff";
                if (name.Value == "TUR_HED_Norm") original = library.FindExport(Group + ".TUF_HED_PROa_Norm_BC5");
            }

            var texture = CopyTexture(original);
            textures.Add(name.Value.Name, texture);
            reference.Value = texture.UIndex;
        }
        bundledTextures = [.. textures.Values];

        var nativeMaterials = ObjectBinary.From<SkeletalMesh>(nativeHead).Materials;
        var templateMaterials = ObjectBinary.From<SkeletalMesh>(source).Materials;
        if (nativeMaterials.Length < templateMaterials.Length)
            throw new InvalidDataException("The base turian head needs both face and eye materials.");
        // The male region mask cuts through the female markings. The face override enables the
        // tattoo over the same UVs. A single resident black block disables it in all three shaders.
        textures.Add("TUR_HED_Mask", textures["TUR_HED_Tatt"]);
        textures["TUR_HED_Tatt"] = CopyTexture(library.FindExport(NoTattoo));
        using var cache = new PackageCache();
        using var options = new RelinkerOptionsPackage { Cache = cache, ImportExportDependencies = true };
        for (int slot = 0; slot < templateMaterials.Length; slot++)
        {
            var template = library.GetUExport(templateMaterials[slot]);
            if (draft.GetEntry(nativeMaterials[slot]) is not ExportEntry { ClassName: "MaterialInstanceConstant" } native)
                throw new InvalidDataException($"Missing turian material for slot {slot}.");
            var material = EntryCloner.CloneEntry(native, incrementIndex: false, newParentUIndex: group.UIndex);
            material.ObjectName = template.ObjectName;
            var props = material.GetProperties();
            var parameters = props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues")
                ?? throw new InvalidDataException($"Missing texture parameters on {native.ObjectName}.");
            foreach (var parameter in parameters)
            {
                string key = parameter.GetProp<NameProperty>("ParameterName").Value.Name;
                if (textures.Remove(key, out var texture))
                    parameter.GetProp<ObjectProperty>("ParameterValue").Value = texture.UIndex;
            }
            // The LE3 eye uses the CitCas values directly. Earlier games have extra eye parameters.
            foreach (string kind in new[] { "VectorParameterValues", "ScalarParameterValues" })
            {
                var values = props.GetProp<ArrayProperty<StructProperty>>(kind);
                foreach (var value in template.GetProperty<ArrayProperty<StructProperty>>(kind))
                {
                    string name = value.GetProp<NameProperty>("ParameterName").Value.Name;
                    var nativeValue = values?.FirstOrDefault(p => p.GetProp<NameProperty>("ParameterName").Value == name);
                    if (nativeValue != null)
                        nativeValue.Properties.AddOrReplaceProp(value.Properties.First(p => p.Name == "ParameterValue"));
                }
            }
            props.AddOrReplaceProp(template.GetProperty<StructProperty>("m_Guid"));
            props.AddOrReplaceProp(template.GetProperty<StructProperty>("LightingGuid"));
            material.WriteProperties(props);
            options.CrossPackageMap[template] = material;
            options.RelinkMapEntriesToSkip.Add(template);
        }
        if (textures.Count != 0)
            throw new InvalidDataException($"The base turian materials lack {string.Join(", ", textures.Keys)}.");

        var issues = EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies,
            source, draft, group, true, options, out var entry);
        if (issues.Count != 0 || entry is not ExportEntry head)
            throw new InvalidDataException($"Could not import the female turian head. {issues.FirstOrDefault()?.Message}");

        var face = MorphDraft.CreateFace(head);
        draft.GetUExport(face.GetProperty<ObjectProperty>("m_oMaterialOverrides").Value).WriteProperties(defaults);
        return face;
    }
}
