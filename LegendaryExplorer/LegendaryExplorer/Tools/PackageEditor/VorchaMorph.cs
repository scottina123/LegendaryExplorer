using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace LegendaryExplorer.Tools.PackageEditor;

/// <summary>
/// LE2 and LE3 share the ALN head's three vertex buffers. Vorcha.pcc contains custom
/// targets based on six Omega sculpts and an LE1 port using turian face and eye shaders.
/// </summary>
internal static class VorchaMorph
{
    private const string Group = "LEX_Vorcha";
    internal const string LibraryHead = "ALN_HED_PROBase_MDL";
    internal const string HeadPrefix = "ALN_HED_LEX_";
    internal static string LibraryPath => Path.Combine(AppContext.BaseDirectory, "Resources", "Morphs", "Vorcha.pcc");
    internal static string TattooSelector(MEGame game) => game == MEGame.LE1 ? "TUR_HED_Tatt_01" : "Tattoo_Chooser";

    internal static bool IsHead(ExportEntry head) =>
        head is { ClassName: "SkeletalMesh" } && head.Game.IsLEGame()
        && (head.ObjectName.Name.Equals(LibraryHead, StringComparison.OrdinalIgnoreCase)
            || head.ObjectName.Name.StartsWith(HeadPrefix, StringComparison.OrdinalIgnoreCase));

    internal static IMEPackage OpenTemplate(string previewPath)
    {
        using var file = File.OpenRead(LibraryPath);
        return MEPackageHandler.OpenMEPackageFromStream(file, previewPath);
    }

    internal static ExportEntry GetBundledHead(IMEPackage draft, out ExportEntry[] textures)
    {
        textures = draft.Exports.Where(e => e.ClassName == "Texture2D" && e.ParentInstancedFullPath == Group).ToArray();
        return draft.FindExport($"{Group}.{LibraryHead}", "SkeletalMesh")
            ?? throw new InvalidDataException("The bundled Vorcha head is missing.");
    }

    // Omega faces store two or four full-size buffers for a three-LOD mesh, and only
    // the first contains the sculpt. Carry that displacement over by rest position.
    internal static Vector3[][] MatchLods(ExportEntry head, Vector3[][] stored)
    {
        var lods = ObjectBinary.From<SkeletalMesh>(head).LODModels;
        if (stored.Length == lods.Length && lods.Select(l => l.VertexBufferGPUSkin.VertexData.Length)
                .SequenceEqual(stored.Select(l => l?.Length ?? 0))) return stored;

        var rest = lods.Select(l => l.VertexBufferGPUSkin.VertexData.Select(v => v.Position).ToArray()).ToArray();
        if (rest.Length == 0 || stored.FirstOrDefault()?.Length != rest[0].Length) return stored;
        var offsets = new Dictionary<Vector3, Vector3>();
        for (int i = 0; i < rest[0].Length; i++)
            offsets.TryAdd(rest[0][i], stored[0][i] - rest[0][i]);
        for (int l = 1; l < rest.Length; l++)
        {
            if (stored.ElementAtOrDefault(l) is { } custom && custom.Length == rest[l].Length && !custom.SequenceEqual(rest[l]))
            {
                rest[l] = custom;
                continue;
            }
            for (int i = 0; i < rest[l].Length; i++)
            {
                var position = rest[l][i];
                if (!offsets.TryGetValue(position, out var offset))
                    offset = offsets[rest[0].MinBy(v => Vector3.DistanceSquared(v, position))];
                rest[l][i] += offset;
            }
        }
        rest[0] = stored[0];
        return rest;
    }

    // LE3's Vorcha profiles only supply materials. Keep the LE2 feature weights available
    // in all games, including installations without an LE2 Asset Database.
    private static readonly Lazy<BioMorphReferenceFace[]> Profiles = new(() =>
    {
        using var stream = typeof(VorchaMorph).Assembly.GetManifestResourceStream("LegendaryExplorer.VorchaProfiles.json");
        return JsonSerializer.Deserialize<BioMorphReferenceFace[]>(stream);
    });

    internal static BioMorphReferenceCatalog GetCatalog(MEGame game)
    {
        string source = game == MEGame.LE3 ? "LE3/" : "LE2/";
        var faces = new List<BioMorphReferenceFace>();
        foreach (var face in Profiles.Value)
        {
            var colors = new Dictionary<string, BioMorphReferenceColor>(StringComparer.OrdinalIgnoreCase);
            // Two Omega sculpts have only partial overrides. Use their shapes but
            // choose colors only from faces carrying the full eight-parameter palette.
            if (face.SourceName.StartsWith(source, StringComparison.Ordinal) && face.ColorOverrides.Count == 8)
            {
                foreach (var (name, value) in face.ColorOverrides)
                    if (Parameter(game, name) is { } key) colors.Add(key, value);
            }
            if (face.Features.Count > 0 || colors.Count > 0)
                faces.Add(face with { ColorOverrides = colors });
        }
        return new BioMorphReferenceCatalog(BioMorphSpecies.Vorcha, faces);
    }

    // LE3 switched the eye material. The LE1 template repacks the muzzle and teeth
    // into the socket and teeth channels of its tint map.
    private static string Parameter(MEGame game, string name) => (game, name) switch
    {
        (MEGame.LE1 or MEGame.LE3, "EYE_Tint_Iris") => "EYE_Tint",
        (MEGame.LE1 or MEGame.LE3, "EYE_Glow") => null,
        (MEGame.LE1, "ALN_HED_Diff_Tint_Muzzle") => "TUR_HED_Diff_Tint_Socket",
        (MEGame.LE1, "ALN_HED_Diff_Tint_Muzzle2") => null,
        (MEGame.LE1, "ALN_HED_Diff_Tint_Teeth") => "TUR_HED_Diff_Tint_Teeth",
        (_, "Tattoo_Chooser") => TattooSelector(game),
        (MEGame.LE1, "Tattoo_Color") => "TUR_HED_Tatt_Colour",
        _ => name
    };

    internal static void ApplyDefaults(ExportEntry face)
    {
        string preset = face.Game == MEGame.LE3 ? ".face_vorcha_02" : ".face_vorcha_04";
        var defaults = GetCatalog(face.Game).Faces.Single(f => f.SourceName.EndsWith(preset, StringComparison.Ordinal));
        var colors = new ArrayProperty<StructProperty>("m_aColorOverrides");
        foreach (var (key, value) in defaults.ColorOverrides)
            colors.Add(new StructProperty("ColorParameter", false, new NameProperty(key, "nName"),
                CommonStructs.LinearColorProp(value.R, value.G, value.B, value.A, "cValue")));

        var material = face.FileRef.GetUExport(face.GetProperty<ObjectProperty>("m_oMaterialOverrides").Value);
        material.WriteProperties([colors, new ArrayProperty<StructProperty>("m_aScalarOverrides"),
            new ArrayProperty<StructProperty>("m_aTextureOverrides")]);
    }
}
