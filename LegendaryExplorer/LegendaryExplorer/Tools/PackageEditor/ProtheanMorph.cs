using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.Tools.PackageEditor;

/// <summary>
/// The shared library contains Javik's head, three LODs of fitted targets, the skin
/// mask and complete textures. Each game supplies its own face and four-eye shaders.
/// </summary>
internal static class ProtheanMorph
{
    internal const string Group = "LEX_Prothean";
    internal const string HeadPrefix = "PRN_HED_LEX_";
    internal const string LibraryHead = HeadPrefix + "Base_MDL";
    internal const string FaceMaterialPath = Group + ".PRN_HED_LEX_Face_MAT";
    internal const string Diffuse = Group + ".PRN_Head_Diff";
    internal const string Mask = Group + ".PRN_Skin_Mask";
    internal static string LibraryPath => Path.Combine(AppContext.BaseDirectory, "Resources", "Morphs", "Prothean.pcc");

    internal static readonly IReadOnlyDictionary<string, Color> Presets = new Dictionary<string, Color>
    {
        ["Teal"] = Color.FromRgb(68, 165, 171),
        ["Jade"] = Color.FromRgb(103, 163, 94),
        ["Cobalt"] = Color.FromRgb(68, 118, 192),
        ["Violet"] = Color.FromRgb(145, 96, 179),
        ["Amber"] = Color.FromRgb(206, 157, 71),
        ["Copper"] = Color.FromRgb(186, 100, 71),
        ["Pearl"] = Color.FromRgb(184, 185, 175)
    };

    internal static readonly string[] Tones = Presets.Keys.ToArray();
    internal static readonly string[] Patterns = ["Natural", "Bands", "Rosettes", "Speckles"];
    internal static readonly MorphSkin DefaultSkin = new(Presets["Teal"], "Natural", Color.FromRgb(42, 29, 49));

    internal static bool IsHead(ExportEntry head) =>
        head is { ClassName: "SkeletalMesh" } && head.Game.IsLEGame()
        && (head.ObjectName.Name.Equals("PRN_HED_PRO_MDL", StringComparison.OrdinalIgnoreCase)
            || head.ObjectName.Name.StartsWith(HeadPrefix, StringComparison.OrdinalIgnoreCase));

    internal static ExportEntry Create(IMEPackage draft, CancellationToken token, out ExportEntry[] bundledTextures)
    {
        using var library = MEPackageHandler.OpenMEPackage(LibraryPath, forceLoadFromDisk: true);
        var group = draft.FindExport(Group, "Package");
        var source = library.FindExport($"{Group}.{LibraryHead}", "SkeletalMesh");
        var material = draft.FindExport(FaceMaterialPath, "MaterialInstanceConstant");
        var eyes = draft.FindExport(Group + ".PRN_HED_LEX_Eye_MAT", "MaterialInstanceConstant");
        if (group == null || source == null || material == null || eyes == null)
            throw new InvalidDataException("The bundled Prothean mesh or materials are missing.");

        var textures = new List<ExportEntry>();
        string normal = draft.Game == MEGame.LE3 ? "" : "_BC5";
        foreach (var slot in new[] { material, eyes })
        {
            var props = slot.GetProperties();
            foreach (var parameter in props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues"))
            {
                token.ThrowIfCancellationRequested();
                string key = parameter.GetProp<NameProperty>("ParameterName").Value.Name;
                string name = key switch
                {
                    "Diff" or "Wrex_Diff" => "Head_Diff",
                    "NORM" or "Normal" or "Wrex_Norm" => "Head_Norm" + normal,
                    "Spec" => "Head_Spec",
                    "Wrex_Spec" => "Head_Spec_LE1",
                    "KRO_EYE_Diff" => "Eye_Diff",
                    "KRO_Eye_Mask" => "Eye_Mask",
                    "KRO_Eye_Spec" => "Eye_Spec",
                    "KRO_EYE_Iris_Norm" => "Eye_Iris_Norm" + normal,
                    "KRO_EYE_Lens_Norm" => "Eye_Lens_Norm" + normal,
                    _ => throw new InvalidDataException($"Unknown Prothean texture parameter {key}.")
                };
                var original = library.FindExport($"{Group}.PRN_{name}", "Texture2D")
                    ?? throw new InvalidDataException($"Missing Prothean texture {name}.");
                var texture = MorphDraft.CopyTexture(original, group);
                parameter.GetProp<ObjectProperty>("ParameterValue").Value = texture.UIndex;
                textures.Add(texture);
            }
            slot.WriteProperties(props);
        }

        var head = MorphDraft.ImportBundledHead(source, group, material, eyes);
        var face = MorphDraft.CreateFace(head);
        var overrides = draft.GetUExport(face.GetProperty<ObjectProperty>("m_oMaterialOverrides").Value);
        var iris = eyes.GetProperty<ArrayProperty<StructProperty>>("VectorParameterValues")
            .Single(p => p.GetProp<NameProperty>("ParameterName").Value == "EYE_Tint");
        var c = CommonStructs.GetLinearColor(iris.GetProp<StructProperty>("ParameterValue"));
        overrides.WriteProperties([
            new ArrayProperty<StructProperty>([new StructProperty("ColorParameter", false,
                new NameProperty("EYE_Tint", "nName"), CommonStructs.LinearColorProp(c.R, c.G, c.B, c.A, "cValue"))], "m_aColorOverrides"),
            new ArrayProperty<StructProperty>("m_aScalarOverrides"),
            new ArrayProperty<StructProperty>([new StructProperty("TextureParameter", false,
                new NameProperty(MorphSkin.DiffuseParameter(draft.Game), "nName"),
                new ObjectProperty(draft.FindExport(Diffuse), "m_pTexture"))], "m_aTextureOverrides")]);
        bundledTextures = textures.ToArray();
        return face;
    }
}
