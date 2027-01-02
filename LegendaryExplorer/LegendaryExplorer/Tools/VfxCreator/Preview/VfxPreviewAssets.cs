using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.Preview;

/// <summary>
/// The materials, textures and meshes that saving an effect would make, made in packages in memory for the preview to draw. Ones the effect takes from
/// a package unchanged are used from there.
/// </summary>
internal sealed class VfxPreviewAssets : IDisposable
{
    private const string Group = "VfxPreview";
    // Enough to undo a few edits without making anything again
    private const int UnusedSetsKept = 6;
    private const int MaterialsKeptPerSet = 64;
    private const int ExportsKept = 3000;

    /// <summary>A package with an emitter's textures, and the materials made with them</summary>
    private sealed class MaterialSet(MirrorPackage mirror, string group)
    {
        public MirrorPackage Mirror { get; } = mirror;
        public string Group { get; } = group;
        public IEntry[] Textures { get; set; }
        public bool HasBakedAlpha { get; set; }
        public Dictionary<string, PreviewMaterial> Materials { get; } = [];
        public long LastUsed { get; set; }
    }

    private sealed class PreviewMaterial
    {
        public IEntry Entry { get; init; }
        public VfxEmitterDocument GeneratedFrom { get; init; }
        public Dictionary<string, Task<VfxPreviewShaderCompiler.CompiledShaders>> Shaders { get; } = [];
        public Task<VfxPreviewShaderCompiler.CompiledShaders> Installed { get; set; }
    }

    private readonly Dictionary<string, MaterialSet> sets = [];
    private readonly Dictionary<string, (IMEPackage Package, ExportEntry Mesh, long LastUsed)> meshes = [];
    private IMEPackage package;
    private IMEPackage source;
    private IMEPackage emptyPackage;
    private MirrorPackage modules;
    private int modulesSize;
    private long useCount;
    private int groupCount;

    /// <summary>Shaders of the materials in use are still being compiled. The preview draws them without until <see cref="Changed"/></summary>
    public bool IsCompiling { get; private set; }
    /// <summary>Called with a package whose shader cache has changed</summary>
    public Action<IMEPackage> ShadersInstalled { get; init; }
    /// <summary>Raised, on the thread the materials were asked for on, when shaders have been compiled</summary>
    public event Action Changed;

    /// <param name="newPackage">The package the effect is saved to, or null</param>
    /// <param name="newSource">The package the effect was loaded from, if that's another one</param>
    public void SetPackages(IMEPackage newPackage, IMEPackage newSource, MEGame game, PreviewTextureCache textureCache)
    {
        if (newPackage is null && newSource is null)
        {
            if (emptyPackage?.Game != game)
            {
                Clear(textureCache);
                emptyPackage?.Dispose();
                emptyPackage = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreview.pcc", game);
            }
            newPackage = emptyPackage;
        }
        if (package == newPackage && source == newSource) return;
        Clear(textureCache);
        package = newPackage;
        source = newSource;
    }

    /// <summary>Where the asset an effect refers to by path is, or null</summary>
    public IEntry Find(string path) => string.IsNullOrWhiteSpace(path) ? null : package?.FindEntry(path) ?? source?.FindEntry(path);

    /// <summary>Called before asking for all the materials and meshes the effect has now</summary>
    public void BeginUpdate(PreviewTextureCache textureCache)
    {
        IsCompiling = false;
        // (each value that a slider passes through makes a material)
        foreach ((string key, MaterialSet set) in sets.Where(s => s.Value.Materials.Count >= MaterialsKeptPerSet).ToList()) Remove(key, set, textureCache);
    }

    private void Remove(string key, MaterialSet set, PreviewTextureCache textureCache)
    {
        sets.Remove(key);
        // Textures that came with a package's material are cached as the package's own
        textureCache?.Forget(set.Mirror.Package, [set.Mirror.Level]);
        set.Mirror.Dispose();
    }

    /// <summary>
    /// Gives modules that the VFX Creator can't edit to the package the preview's particle systems are written in. Negative indexes are of the
    /// package the effect was loaded from.
    /// </summary>
    /// <returns>That package, or null if no emitter has any</returns>
    public IMEPackage BringModules(List<VfxEmitterDocument> emitters, List<string> warnings)
    {
        if (!emitters.Any(e => e.HasPreservedModules)) return null;
        IMEPackage from = emitters.Any(e => e.PreservedModuleUIndexes.Any(uIndex => uIndex < 0)) ? source : package;
        if (from is null) return null;
        if (modules is not null && (modules.Level != from || modules.Package.ExportCount > ExportsKept + modulesSize))
        {
            modules.Dispose();
            modules = null;
        }
        modules ??= new MirrorPackage(from, shaderMaps: true);
        for (int i = 0; i < emitters.Count; i++)
        {
            if (!emitters[i].HasPreservedModules) continue;
            emitters[i] = emitters[i].Clone();
            var brought = new List<int>();
            foreach (int uIndex in emitters[i].PreservedModuleUIndexes)
            {
                if (uIndex < 0 != (from == source && from != package) || !from.TryGetUExport(Math.Abs(uIndex), out ExportEntry module)) continue;
                try
                {
                    int before = modules.Package.ExportCount;
                    brought.Add(modules.Bring(module).UIndex);
                    modulesSize += modules.Package.ExportCount - before;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    warnings.Add($"{emitters[i].Name}: {module.ClassName} isn't in the preview ({exception.Message})");
                }
            }
            emitters[i].PreservedModuleUIndexes = brought;
        }
        return modules.Package;
    }

    /// <summary>The material an emitter would be saved with</summary>
    /// <param name="definition">What the preview draws the emitter as, which decides the shaders its material needs</param>
    public IEntry GetMaterial(VfxProjectDocument document, VfxEmitterDocument emitter, VfxEmitterDefinition definition, out string warning)
    {
        warning = null;
        VfxMaterialAssignment mat = emitter.Material;
        IEntry existing = mat.SourceKind == VfxMaterialSourceKind.ExistingPackageMaterial ? Find(mat.ExistingMaterialPath) : null;
        bool replacesTexture = existing is not null && document.ShowsAnotherTexture(mat);
        if (existing is not null && !replacesTexture) return existing;

        try
        {
            MaterialSet set = GetSet(document, emitter, existing ?? (mat.SourceKind == VfxMaterialSourceKind.MaterialInstance ? Find(mat.ParentMaterialPath) : null));
            PreviewMaterial material = GetMaterial(document, emitter, set, existing is not null);
            if (material.GeneratedFrom is not null && material.Entry is ExportEntry export && export.Game.IsLEGame())
            {
                warning = PrepareShaders(export, material, set, definition);
            }
            return material.Entry;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            warning = $"{emitter.Name}: its material couldn't be previewed ({exception.Message})";
            return existing;
        }
    }

    private MaterialSet GetSet(VfxProjectDocument document, VfxEmitterDocument emitter, IEntry baseMaterial)
    {
        VfxMaterialAssignment mat = emitter.Material;
        ProceduralTextureDocument[] textures = [document.FindTexture(mat.DiffuseTextureId), document.FindTexture(mat.NormalTextureId), document.FindTexture(mat.DistortionTextureId)];
        string key = string.Join("\n", textures.Select(KeyOf).Append(mat.ExistingDiffuseTexturePath).Append(mat.ExistingNormalTexturePath)
            .Append(baseMaterial is null ? "" : $"{baseMaterial.FileRef.FilePath}|{baseMaterial.UIndex}|{mat.OpacitySource}"));
        if (sets.TryGetValue(key, out MaterialSet set))
        {
            set.LastUsed = ++useCount;
            return set;
        }

        IMEPackage level = baseMaterial?.FileRef ?? package ?? source;
        // The renderer tells textures apart by their paths, so each set has a group of its own
        set = new MaterialSet(new MirrorPackage(level, shaderMaps: true), $"{Group}{++groupCount}") { LastUsed = ++useCount };
        try
        {
            if (baseMaterial is not null) set.Mirror.Bring(baseMaterial);
            IMEPackage target = set.Mirror.Package;
            IEntry parent = VfxPackageGenerator.ResolveOrCreatePackageGroup(target, set.Group);
            var made = new Dictionary<Guid, IEntry>();
            set.Textures = new IEntry[3];
            string[] paths = [mat.ExistingDiffuseTexturePath, mat.ExistingNormalTexturePath, null];
            for (int i = 0; i < textures.Length; i++)
            {
                if (textures[i] is not { } texture)
                {
                    set.Textures[i] = BringFrom(set.Mirror, Find(paths[i]));
                    continue;
                }
                if (!made.TryGetValue(texture.Id, out IEntry entry))
                {
                    // As when saving, a package's texture is only copied if it's changed
                    if (texture.SourceMode == TextureSourceMode.ExistingPackageTexture && texture.Variation.IsNone)
                    {
                        entry = BringFrom(set.Mirror, Find(texture.ExistingPackageTexturePath));
                    }
                    made[texture.Id] = entry ??= ProceduralTextureEngine.CreateOrUpdateTexture2DExport(target, texture, parent, $"Texture{i}", sourcePackage: SourceOf(texture));
                }
                set.Textures[i] = entry;
            }
        }
        catch
        {
            set.Mirror.Dispose();
            throw;
        }
        sets.Add(key, set);
        return set;

        static string KeyOf(ProceduralTextureDocument texture) => texture is null ? "" : JsonSerializer.Serialize(texture);
    }

    /// <summary>A package's texture is read from the package itself, because the mirror only has what was brought to it</summary>
    private IMEPackage SourceOf(ProceduralTextureDocument texture) => Find(texture.ExistingPackageTexturePath)?.FileRef ?? package ?? source;

    private static IEntry BringFrom(MirrorPackage mirror, IEntry entry) => entry is null || entry.FileRef != mirror.Level ? null : mirror.Bring(entry);

    private PreviewMaterial GetMaterial(VfxProjectDocument document, VfxEmitterDocument emitter, MaterialSet set, bool replacesTexture)
    {
        VfxEmitterDocument copy = emitter.Clone();
        copy.Material.SavedCopy = null;
        string key = JsonSerializer.Serialize(new
        {
            copy.Material, copy.RenderMode, copy.SubImagesHorizontal, copy.SubImagesVertical, copy.EmissiveIntensity, copy.Opacity, copy.DisableDepthTest
        });
        if (set.Materials.TryGetValue(key, out PreviewMaterial material)) return material;

        string name = $"Material{set.Materials.Count}";
        copy.Material.MaterialName = name;
        IEntry parent = VfxPackageGenerator.ResolveOrCreatePackageGroup(set.Mirror.Package, set.Group);
        var replacement = replacesTexture
            ? new VfxMaterialTextureReplacement(_ => name, alpha =>
            {
                if (set.HasBakedAlpha || alpha == VfxOpacitySource.TextureAlpha || set.Textures[0] is not ExportEntry { Parent: var owner } || owner != parent
                    || document.FindTexture(emitter.Material.DiffuseTextureId) is not { SourceMode: TextureSourceMode.ExistingPackageTexture } texture) return;
                ProceduralTextureEngine.CreateOrUpdateTexture2DExport(set.Mirror.Package, texture, parent, "Texture0", alpha, SourceOf(texture));
                set.HasBakedAlpha = true;
            })
            : null;
        // (it doesn't wait for anything without shaders to compile)
        VfxMaterialBuildOutcome outcome = VfxMaterialGenerator.CreateOrResolveMaterialAsync(set.Mirror.Package, copy, parent,
            set.Textures[0], set.Textures[1], set.Textures[2], compileShaders: false, replacement: replacement).GetAwaiter().GetResult();
        material = new PreviewMaterial { Entry = outcome.MaterialEntry, GeneratedFrom = outcome.GeneratedFrom };
        set.Materials.Add(key, material);
        return material;
    }

    private string PrepareShaders(ExportEntry export, PreviewMaterial material, MaterialSet set, VfxEmitterDefinition definition)
    {
        string factory = definition.RenderMode switch
        {
            VfxEmitterRenderMode.Mesh => MaterialRenderProxy.VERTEX_FACTORY_TYPE_NAME,
            VfxEmitterRenderMode.Beam or VfxEmitterRenderMode.Trail => VfxGameShaderRenderer.SelectBeamTrailVertexFactory(definition),
            _ => VfxGameShaderRenderer.SelectSpriteVertexFactory(definition)
        };
        if (!material.Shaders.TryGetValue(factory, out Task<VfxPreviewShaderCompiler.CompiledShaders> compile))
        {
            material.Shaders[factory] = compile = VfxPreviewShaderCompiler.CompileAsync(export.Game, material.GeneratedFrom, set.Textures, factory);
            if (!compile.IsCompleted) NotifyWhenDone(compile);
        }
        if (!compile.IsCompleted)
        {
            IsCompiling = true;
            return null;
        }
        if (compile.Result.Error is { } error) return $"The shaders of {export.ObjectName.Instanced} couldn't be compiled for the preview: {error}";
        if (material.Installed != compile)
        {
            compile.Result.Install(export, set.Textures);
            material.Installed = compile;
            ShadersInstalled?.Invoke(export.FileRef);
        }
        return null;
    }

    private async void NotifyWhenDone(Task compile)
    {
        // (it never fails: an error is a result)
        await compile;
        if (!disposed) Changed?.Invoke();
    }

    /// <summary>The mesh an emitter would be saved with, or null</summary>
    public IEntry GetMesh(VfxEmitterDocument emitter, out string warning)
    {
        warning = null;
        IEntry packageMesh = Find(emitter.MeshAssetPath);
        if (!VfxMeshBuilder.NeedsNewMesh(emitter) || (package ?? source).Game is MEGame.ME1 or MEGame.ME2 or MEGame.UDK)
        {
            if (packageMesh is null) warning = $"{emitter.Name}: Mesh '{emitter.MeshAssetPath}' was not found.";
            return packageMesh;
        }
        IMEPackage from = packageMesh?.FileRef ?? package ?? source;
        string key = $"{emitter.MeshAssetPath}|{emitter.MeshShape.Key}|{from.FilePath}|{(packageMesh as ExportEntry)?.DataSize}|{emitter.Material.TwoSided}";
        if (!meshes.TryGetValue(key, out var made))
        {
            try
            {
                if (VfxMeshBuilder.Build(emitter, from) is not { } mesh)
                {
                    warning = $"{emitter.Name}: Mesh '{emitter.MeshAssetPath}' couldn't be read, so it isn't reshaped.";
                    return packageMesh;
                }
                IMEPackage target = MEPackageHandler.CreateMemoryEmptyPackage("VfxPreviewMesh.pcc", from.Game);
                made = (target, VfxMeshBuilder.CreateOrUpdateExport(target, mesh, null, $"Mesh{++groupCount}", null), 0);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                warning = $"{emitter.Name}: its mesh couldn't be made ({exception.Message})";
                return packageMesh;
            }
        }
        meshes[key] = made with { LastUsed = ++useCount };
        return made.Mesh;
    }

    /// <summary>Lets go of what hasn't been used for a while. Called when the preview has been given what <see cref="GetMaterial"/> returned since</summary>
    /// <param name="inUse">How many emitters it has</param>
    public void Trim(int inUse, PreviewTextureCache textureCache)
    {
        foreach ((string key, MaterialSet set) in sets.OrderByDescending(s => s.Value.LastUsed).Skip(inUse + UnusedSetsKept).ToList())
        {
            Remove(key, set, textureCache);
        }
        foreach ((string key, var made) in meshes.OrderByDescending(m => m.Value.LastUsed).Skip(inUse + UnusedSetsKept).ToList())
        {
            meshes.Remove(key);
            made.Package.Dispose();
        }
    }

    private void Clear(PreviewTextureCache textureCache)
    {
        foreach ((string key, MaterialSet set) in sets.ToList()) Remove(key, set, textureCache);
        modules?.Dispose();
        modules = null;
        modulesSize = 0;
        foreach (var made in meshes.Values) made.Package.Dispose();
        meshes.Clear();
    }

    private bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Clear(null);
        emptyPackage?.Dispose();
    }
}
