using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorer.Tools.MaterialShaderCompilation;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Shaders;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Material = LegendaryExplorerCore.Unreal.BinaryConverters.Material;

namespace LegendaryExplorer.Tools.VfxCreator.Preview;

/// <summary>
/// Compiles the few shaders the VFX preview draws a generated material with. Materials that differ only in their parameters' values or their textures'
/// pixels have the same shaders, so those are compiled once.
/// </summary>
internal static class VfxPreviewShaderCompiler
{
    /// <param name="Textures">For each of the compiled material's textures, in order: 0 diffuse, 1 normal, 2 distortion</param>
    /// <param name="Error">Why there are no shaders. Null if there are</param>
    internal sealed record CompiledShaders(Guid Id, MaterialShaderCompileResult Result, int[] Textures, string Error)
    {
        public static CompiledShaders Failed(string error) => new(Guid.Empty, null, [], error);

        /// <summary>Gives a material, which was generated with the same graph, these shaders.</summary>
        public void Install(ExportEntry material, IReadOnlyList<IEntry> textures)
        {
            var (cacheExport, cache) = MaterialShaderBuilds.ShaderCacheOf(material.FileRef);
            var key = (StaticParameterSet)Id;
            if (!cache.MaterialShaderMaps.ContainsKey(key))
            {
                MaterialShaderBuilds.MergeFragment(cache, Result.Fragment.Cache, key, Id, material.Game);
                cacheExport.WriteBinary(cache);
            }
            var binary = material.GetBinaryData<Material>();
            binary.SM3MaterialResource = MaterialResourceBuilder.Build(Result.Translation, Id, Textures.Select(slot => textures[slot].UIndex).ToArray());
            material.WriteBinary(binary);
        }
    }

    private static readonly ConcurrentDictionary<string, Lazy<Task<CompiledShaders>>> Compiled = new();

    /// <summary>Starts compiling in the background, unless these shaders already have been. Called on the thread that owns the textures' package</summary>
    /// <param name="emitter">The emitter the material was generated from (<see cref="VfxMaterialBuildOutcome.GeneratedFrom"/>)</param>
    /// <param name="textures">Its diffuse, normal and distortion textures, each of which can be null</param>
    public static Task<CompiledShaders> CompileAsync(MEGame game, VfxEmitterDocument emitter, IReadOnlyList<IEntry> textures, string vertexFactory)
    {
        if (MaterialShaderBuilds.FindShaderDirectory(game) is not { } shaderDirectory)
        {
            return Task.FromResult(CompiledShaders.Failed($"Set LEX's {game} installation path to see new materials with the game's shaders."));
        }

        VfxEmitterDocument source = emitter.Clone();
        // Textures used twice have to stay the same one
        int[] slots = textures.Select((texture, i) => texture is null ? -1 : textures.Take(i).ToList().IndexOf(texture) is >= 0 and int first ? first : i).ToArray();
        MaterialShaderCompiler.TextureCompilationMetadata[] metadata = textures
            .Select(texture => texture is null ? null : VfxMaterialGenerator.ReadTextureMetadata(texture)).ToArray();
        VfxMaterialAssignment mat = source.Material;
        string key = string.Join("|", game, vertexFactory, source.RenderMode, source.SubImagesHorizontal > 1 || source.SubImagesVertical > 1, source.DisableDepthTest,
            mat.BlendMode, mat.IsUnlit, mat.TwoSided, mat.OpacityMaskClipValue, mat.DistortionStrength > 0.001f, string.Join(",", slots),
            string.Join(",", textures.Select(t => t is null ? "" : TextureKey(t))));
        return Compiled.GetOrAdd(key, _ => new(() => Task.Run(() => Compile(game, source, slots, metadata, vertexFactory, shaderDirectory)))).Value;
    }

    private static string TextureKey(IEntry texture) => texture is not ExportEntry export ? texture.ClassName
        : string.Join(":", export.ClassName, export.GetProperty<LegendaryExplorerCore.Unreal.EnumProperty>("Format")?.Value.Name,
            export.GetProperty<LegendaryExplorerCore.Unreal.EnumProperty>("CompressionSettings")?.Value.Name);

    private static async Task<CompiledShaders> Compile(MEGame game, VfxEmitterDocument emitter, int[] slots,
        MaterialShaderCompiler.TextureCompilationMetadata[] metadata, string vertexFactory, string shaderDirectory)
    {
        try
        {
            // In a package of its own, because the preview's is used on another thread
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewShaders.pcc", game);
            IEntry[] textures = slots.Select(slot => slot < 0 ? null : package.GetEntryOrAddImport($"VfxPreviewTextures.Texture{slot}", "Texture2D")).ToArray();
            ExportEntry material = VfxMaterialGenerator.CreateParticleMaterialExport(package, emitter, null, textures[0], textures[1], textures[2]);
            var snapshot = LE3ShaderSourceSnapshot.FromDirectory(shaderDirectory, 1252);
            Guid id = Guid.NewGuid();
            MaterialShaderCompileResult result = await new MaterialShaderCompilationService(new() { Enabled = true }).CompileMaterialAsync(new()
            {
                Material = material,
                Resource = material.GetBinaryData<Material>().SM3MaterialResource,
                ResourceId = id,
                FriendlyName = material.MemoryFullPath,
                SourceProvider = () => snapshot,
                GetTextureMetadata = entry => Array.IndexOf(textures, entry) is >= 0 and int slot ? metadata[slot] : null,
                SelectJobs = target => target.VertexFactoryTypeName == vertexFactory && MaterialRenderProxy.ShaderTypeNames.Contains(target.ShaderTypeName)
            });
            if (result.Outcome != MaterialShaderCompileOutcome.SucceededFragment || result.IsZeroJobPlan)
            {
                return CompiledShaders.Failed(result.Errors.FirstOrDefault() ?? result.Exception?.Message ?? "The material has no shaders the preview can draw with.");
            }
            return new CompiledShaders(id, result,
                result.Fragment.UniformExpressionTextures.Select(uIndex => Array.FindIndex(textures, t => t?.UIndex == uIndex)).ToArray(), null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return CompiledShaders.Failed(exception.Message);
        }
    }
}
