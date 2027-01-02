using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

/// <summary>
/// Reads how a package's own material draws a particle (its texture, blend mode and lighting), so that an effect that uses it looks the
/// same in the VFX Creator's viewport as in the game.
/// </summary>
public static class VfxMaterialReader
{
    /// <summary>
    /// Fills in <paramref name="assignment"/> from the package material it names, and adds the material's texture to
    /// <paramref name="document"/>'s textures. The material itself stays assigned.
    /// </summary>
    /// <returns>False if the material or its texture couldn't be found.</returns>
    public static bool Apply(IMEPackage package, VfxProjectDocument document, VfxEmitterDocument emitter, PackageCache cache = null)
    {
        VfxMaterialAssignment assignment = emitter.Material;
        if (package is null || string.IsNullOrWhiteSpace(assignment.ExistingMaterialPath)) return false;

        using PackageCache ownCache = cache is null ? new PackageCache() : null;
        cache ??= ownCache;
        assignment.DiffuseTextureId = assignment.MaterialTextureId = null;
        List<ExportEntry> chain = ReadChain(package.FindEntry(assignment.ExistingMaterialPath), cache);
        if (chain.Count == 0) return false;

        PropertyCollection baseProps = chain[^1].GetProperties();
        assignment.BlendMode = ToBlendMode(baseProps.GetProp<EnumProperty>("BlendMode")?.Value.Name);
        assignment.IsUnlit = baseProps.GetProp<EnumProperty>("LightingModel")?.Value.Name == "MLM_Unlit";
        assignment.TwoSided = baseProps.GetProp<BoolProperty>("TwoSided")?.Value == true;
        assignment.OpacityMaskClipValue = baseProps.GetProp<FloatProperty>("OpacityMaskClipValue")?.Value ?? 0.333f;
        emitter.DisableDepthTest = baseProps.GetProp<BoolProperty>("bDisableDepthTest")?.Value == true;
        assignment.EmissiveIntensity = ReadScalar(chain, "EmissiveIntensity", cache) ?? 1f;
        assignment.OpacityScale = ReadScalar(chain, "OpacityScale", cache) ?? 1f;

        if (Resolve(FindTexture(chain, cache), cache) is not { } textureExport) return false;
        ProceduralTextureDocument texture = AddTexture(package, document, textureExport);
        if (emitter.SubImagesHorizontal > 1 || emitter.SubImagesVertical > 1)
        {
            (texture.Variation.Columns, texture.Variation.Rows) = (emitter.SubImagesHorizontal, emitter.SubImagesVertical);
        }
        assignment.DiffuseTextureId = assignment.MaterialTextureId = texture.Id;
        assignment.OpacitySource = ReadOpacitySource(baseProps, assignment.BlendMode, texture, package);
        return true;
    }

    /// <summary>
    /// The material parameter that holds the texture the material draws, so that a MaterialInstance can replace it. Null if the texture is
    /// built into the material.
    /// </summary>
    public static NameReference? FindTextureParameter(IEntry material)
    {
        using var cache = new PackageCache();
        List<ExportEntry> chain = ReadChain(material, cache);
        if (FindTexture(chain, cache) is not { } texture) return null;
        bool Matches(IEntry entry) => entry is not null && string.Equals(entry.InstancedFullPath, texture.InstancedFullPath, StringComparison.OrdinalIgnoreCase);

        foreach (ExportEntry link in chain)
        {
            PropertyCollection props = link.GetProperties();
            if (props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues")
                    ?.FirstOrDefault(p => Matches(p.GetProp<ObjectProperty>("ParameterValue")?.ResolveToEntry(link.FileRef)))
                    ?.GetProp<NameProperty>("ParameterName") is { } parameter)
            {
                return parameter.Value;
            }
            if (Expressions(link, props, cache).FirstOrDefault(e => e.ClassName.Contains("TextureSampleParameter", StringComparison.Ordinal)
                    && Matches(e.GetProperty<ObjectProperty>("Texture")?.ResolveToEntry(e.FileRef)))
                    ?.GetProperty<NameProperty>("ParameterName") is { } expression)
            {
                return expression.Value;
            }
            foreach ((NameReference name, IEntry defaultTexture) in CompiledMaterialParameterNames.GetTextureParameters(link, cache))
            {
                if (Matches(defaultTexture)) return name;
            }
        }
        return null;
    }

    private static ProceduralTextureDocument AddTexture(IMEPackage package, VfxProjectDocument document, ExportEntry textureExport)
    {
        string path = textureExport.InstancedFullPath;
        string file = textureExport.FileRef == package ? null : textureExport.FileRef.FilePath;
        ProceduralTextureDocument texture = document.Textures.FirstOrDefault(t => t.SourceMode == TextureSourceMode.ExistingPackageTexture
            && t.Variation.IsNone
            && string.Equals(t.ExistingPackageTexturePath, path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(t.ExistingPackageTextureFile, file, StringComparison.OrdinalIgnoreCase));
        if (texture is not null) return texture;

        texture = new ProceduralTextureDocument
        {
            Name = textureExport.ObjectName.Instanced,
            SourceMode = TextureSourceMode.ExistingPackageTexture,
            ExistingPackageTexturePath = path,
            ExistingPackageTextureFile = file,
            Resolution = Math.Max(textureExport.GetProperty<IntProperty>("SizeX")?.Value ?? 256, textureExport.GetProperty<IntProperty>("SizeY")?.Value ?? 256)
        };
        document.Textures.Add(texture);
        return texture;
    }

    /// <summary>The material and its parents: any MaterialInstances, then the Material if it could be found.</summary>
    private static List<ExportEntry> ReadChain(IEntry material, PackageCache cache)
    {
        var chain = new List<ExportEntry>();
        ExportEntry current = Resolve(material, cache);
        while (current is not null && !chain.Contains(current) && chain.Count < 16)
        {
            chain.Add(current);
            current = Resolve(current.GetProperty<ObjectProperty>("Parent")?.ResolveToEntry(current.FileRef), cache);
        }
        return chain;
    }

    public static ExportEntry Resolve(IEntry entry, PackageCache cache)
    {
        if (entry is not ImportEntry import) return entry as ExportEntry;
        try
        {
            return EntryImporter.ResolveImport(import, cache);
        }
        catch (Exception)
        {
            // The game isn't installed, or the file that has it isn't one that's searched
            return null;
        }
    }

    private static float? ReadScalar(List<ExportEntry> chain, string name, PackageCache cache)
    {
        foreach (ExportEntry material in chain)
        {
            PropertyCollection props = material.GetProperties();
            if (props.GetProp<ArrayProperty<StructProperty>>("ScalarParameterValues")
                    ?.FirstOrDefault(p => p.GetProp<NameProperty>("ParameterName")?.Value.Name == name)
                    ?.GetProp<FloatProperty>("ParameterValue") is { } value)
            {
                return value.Value;
            }
            foreach (ExportEntry expression in Expressions(material, props, cache))
            {
                if (expression.ClassName == "MaterialExpressionScalarParameter" && expression.GetProperty<NameProperty>("ParameterName")?.Value.Name == name)
                {
                    return expression.GetProperty<FloatProperty>("DefaultValue")?.Value ?? 0f;
                }
            }
        }
        return null;
    }

    private static IEntry FindTexture(List<ExportEntry> chain, PackageCache cache)
    {
        foreach (ExportEntry material in chain)
        {
            PropertyCollection props = material.GetProperties();
            IEnumerable<IEntry> candidates = props.GetProp<ArrayProperty<StructProperty>>("TextureParameterValues")
                ?.Select(p => p.GetProp<ObjectProperty>("ParameterValue")?.ResolveToEntry(material.FileRef)) ?? [];

            if (material.ClassName is "Material" or "DecalMaterial")
            {
                MaterialResource resource = ObjectBinary.From<Material>(material).SM3MaterialResource;
                candidates = candidates.Concat(resource.UniformExpressionTextures.Select(material.FileRef.GetEntry));
                if (resource.TextureDependencyLengthMap is { } dependencies)
                {
                    candidates = candidates.Concat(dependencies.Select(d => material.FileRef.GetEntry(d.Key)));
                }
                candidates = candidates.Concat(Expressions(material, props, cache)
                    .Select(e => e.GetProperty<ObjectProperty>("Texture")?.ResolveToEntry(e.FileRef)));
            }

            if (VfxPreviewRenderContext.SelectParticleTexture(candidates.Where(t => t?.ClassName is "Texture2D" or "TextureFlipBook").Distinct(), material) is { } texture)
            {
                return texture;
            }
        }
        return null;
    }

    private static IEnumerable<ExportEntry> Expressions(ExportEntry material, PropertyCollection props, PackageCache cache)
        => props.GetProp<ArrayProperty<ObjectProperty>>("Expressions")
            ?.Select(r => Resolve(r.ResolveToEntry(material.FileRef), cache)).Where(e => e is not null) ?? [];

    private static VfxBlendMode ToBlendMode(string name) => name switch
    {
        // UE3's default: cooked materials leave it out
        null or "BLEND_Opaque" => VfxBlendMode.Opaque,
        "BLEND_Masked" => VfxBlendMode.Masked,
        "BLEND_Additive" => VfxBlendMode.Additive,
        "BLEND_Modulate" => VfxBlendMode.Modulate,
        "BLEND_ModulateAndAdd" => VfxBlendMode.ModulateAndAdd,
        "BLEND_SoftMasked" => VfxBlendMode.SoftMasked,
        "BLEND_AlphaComposite" => VfxBlendMode.AlphaComposite,
        _ => VfxBlendMode.Translucent
    };

    private static VfxOpacitySource ReadOpacitySource(PropertyCollection baseProps, VfxBlendMode blendMode, ProceduralTextureDocument texture, IMEPackage package)
    {
        if (blendMode == VfxBlendMode.Opaque) return VfxOpacitySource.One;

        StructProperty input = baseProps.GetProp<StructProperty>(blendMode == VfxBlendMode.Masked ? "OpacityMask" : "Opacity");
        if (input is not null && (input.GetProp<ObjectProperty>("Expression")?.Value ?? 0) != 0)
        {
            bool Mask(string name) => (input.GetProp<IntProperty>(name)?.Value ?? 0) != 0;
            if (Mask("MaskR")) return VfxOpacitySource.TextureRed;
            if (Mask("MaskG")) return VfxOpacitySource.TextureGreen;
            if (Mask("MaskB")) return VfxOpacitySource.TextureBlue;
        }

        // Many particle textures have no alpha of their own; their black background is what shouldn't show
        var (pixels, _, _) = ProceduralTextureEngine.RenderToBgra(texture, package, maxResolutionOverride: 128);
        bool opaque = true;
        for (int i = 3; i < pixels.Length && opaque; i += 4) opaque = pixels[i] == 255;
        return VfxPreviewRenderContext.ApplyTextureOpacityFallback(VfxOpacitySource.TextureAlpha, blendMode, !opaque,
            VfxPreviewRenderContext.ShouldUseLuminanceForOpacity(pixels));
    }
}
