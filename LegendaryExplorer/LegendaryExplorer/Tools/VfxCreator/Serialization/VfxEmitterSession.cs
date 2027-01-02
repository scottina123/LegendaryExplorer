using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

/// <summary>
/// Editing a particle system that was opened from an emitter. Other emitters can use the same particle system, so the first save clones it and
/// the emitter is given the clone. Later saves in the same session update that clone. The original, and what it uses, is never written to.
/// </summary>
public sealed class VfxEmitterSession
{
    private readonly IMEPackage package;
    private readonly Dictionary<int, int> clonedModules = [];
    private ExportEntry original;
    private bool isImported;

    /// <param name="emitter">The Emitter actor, or the ParticleEmitter in a particle system, that the effect was opened from</param>
    public VfxEmitterSession(ExportEntry emitter)
    {
        ArgumentNullException.ThrowIfNull(emitter);
        Emitter = emitter;
        package = emitter.FileRef;
    }

    public ExportEntry Emitter { get; }

    /// <summary>The clone this session saves to. Null until the first save.</summary>
    public ExportEntry Clone { get; private set; }

    /// <summary>The package the particle system was imported from, or null if it's in the emitter's.</summary>
    public IMEPackage SourcePackage => isImported ? original.FileRef : null;

    /// <summary>Reads the emitter's particle system, which can be in another package that the emitter's package imports it from.</summary>
    public VfxProjectDocument Load(ExportEntry particleSystem)
    {
        VfxProjectDocument document = VfxPackageReader.ReadFromExport(particleSystem);
        original = particleSystem;
        Clone = null;
        clonedModules.Clear();
        isImported = particleSystem.FileRef != package;
        if (!isImported) return document;

        // Its indexes and paths mean something else in the emitter's package
        document.EditingParticleSystemUIndex = null;
        document.DestinationGroup = new VfxProjectDocument().DestinationGroup;
        foreach (ProceduralTextureDocument texture in document.Textures)
        {
            if (texture.SourceMode == TextureSourceMode.ExistingPackageTexture) texture.ExistingPackageTextureFile ??= particleSystem.FileRef.FilePath;
        }
        foreach (VfxEmitterDocument layer in document.Emitters)
        {
            // Negative, so they're never taken for exports of this package
            layer.PreservedModuleUIndexes = layer.PreservedModuleUIndexes.Select(uIndex => -uIndex).ToList();
        }
        return document;
    }

    /// <summary>Points the document at this session's clone, making the clone if this is the first save. Call it right before each save.</summary>
    public void PrepareSave(VfxProjectDocument document)
    {
        using var cache = new PackageCache();
        if (isImported) PortImportedAssets(document, cache);

        if (Clone is not { ClassName: "ParticleSystem" })
        {
            clonedModules.Clear();
            Clone = CreateClone(document);
        }
        // An undone edit, a preset or a new effect made in this session is still this emitter's effect
        document.EditingParticleSystemUIndex = Clone.UIndex;
        document.Name = Clone.ObjectName.Instanced;
        foreach (VfxEmitterDocument layer in document.Emitters)
        {
            layer.PreservedModuleUIndexes = layer.PreservedModuleUIndexes.Select(uIndex => CloneModule(uIndex, cache)).Where(uIndex => uIndex > 0).ToList();
        }
        SeparateGeneratedAssets(document);
    }

    /// <summary>Gives the Emitter actor the saved particle system. A ParticleEmitter belongs to the original, so it has nothing to change.</summary>
    /// <returns>Whether an actor now uses the clone</returns>
    public bool AssignToEmitter(ExportEntry particleSystem)
    {
        if (!Emitter.IsA("Emitter")) return false;
        IEntry component = Emitter.GetProperty<ObjectProperty>("ParticleSystemComponent")?.ResolveToEntry(package)
            ?? Emitter.GetChildren<ExportEntry>().FirstOrDefault(child => child.IsA("ParticleSystemComponent"));
        if (component is not ExportEntry componentExport) return false;
        componentExport.WriteProperty(new ObjectProperty(particleSystem.UIndex, "Template"));
        return true;
    }

    private ExportEntry CreateClone(VfxProjectDocument document)
    {
        string name = VfxMaterialGenerator.SanitizeAssetName(document.Name, "FX_CustomVFX");
        if (original is not null && !isImported)
        {
            // Its emitters are written anew when it's saved
            ExportEntry clone = EntryCloner.CloneEntry(original);
            string group = clone.ParentInstancedFullPath;
            if (package.FindEntry(string.IsNullOrEmpty(group) ? name : $"{group}.{name}") is null) clone.ObjectName = NameReference.FromInstancedString(name);
            PropertyCollection properties = clone.GetProperties();
            properties.RemoveNamedProperty("Emitters");
            properties.RemoveNamedProperty("CurveEdSetup");
            clone.WriteProperties(properties);
            return clone;
        }

        IEntry parent = VfxPackageGenerator.ResolveOrCreatePackageGroup(package, document.DestinationGroup);
        string path = parent is null ? name : $"{parent.InstancedFullPath}.{name}";
        return package.CreateExport(NameReference.FromInstancedString(name), "ParticleSystem", parent, indexed: package.FindEntry(path) is not null);
    }

    /// <summary>Modules the VFX Creator can't edit are kept as they are, in the clone.</summary>
    private int CloneModule(int uIndex, PackageCache cache)
    {
        if (clonedModules.ContainsValue(uIndex)) return uIndex;
        if (clonedModules.TryGetValue(uIndex, out int existing)) return existing;

        ExportEntry clone;
        if (uIndex < 0)
        {
            if (!original.FileRef.TryGetUExport(-uIndex, out ExportEntry source)) return 0;
            EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneTreeAsChild, source, package, Clone, true,
                new RelinkerOptionsPackage { Cache = cache }, out IEntry ported);
            clone = ported as ExportEntry;
        }
        else
        {
            if (!package.TryGetUExport(uIndex, out ExportEntry source)) return 0;
            clone = EntryCloner.CloneTree(source);
            clone.Parent = Clone;
        }
        if (clone is null) return 0;
        clonedModules[uIndex] = clone.UIndex;
        return clone.UIndex;
    }

    private void PortImportedAssets(VfxProjectDocument document, PackageCache cache)
    {
        foreach (VfxEmitterDocument layer in document.Emitters)
        {
            VfxMaterialAssignment material = layer.Material;
            if (material.SourceKind == VfxMaterialSourceKind.ExistingPackageMaterial) material.ExistingMaterialPath = Port(material.ExistingMaterialPath);
            layer.MeshAssetPath = Port(layer.MeshAssetPath);
            layer.UnusedMaterialPath = Port(layer.UnusedMaterialPath);
        }

        string Port(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || package.FindEntry(path) is not null) return path;
            ExportEntry source = original.FileRef.FindEntry(path) switch
            {
                ExportEntry export => export,
                ImportEntry import => EntryImporter.ResolveImport(import, cache),
                _ => null
            };
            if (source is null) return path;
            EntryExporter.ExportExportToPackage(source, package, out IEntry ported, cache);
            return ported?.InstancedFullPath ?? path;
        }
    }

    /// <summary>
    /// Generated textures and materials replace ones of the same name, which the original could be using. So the clone's go in groups of its own.
    /// </summary>
    public static void SeparateGeneratedAssets(VfxProjectDocument document)
    {
        bool generates = false;
        foreach (VfxEmitterDocument layer in document.Emitters)
        {
            VfxMaterialAssignment material = layer.Material;
            bool hasGeneratedTexture = document.FindTexture(material.DiffuseTextureId) is { SourceMode: not TextureSourceMode.ExistingPackageTexture };
            if (material.SourceKind != VfxMaterialSourceKind.ExistingPackageMaterial || hasGeneratedTexture) generates = true;
            // The original's material keeps the texture it has, so the clone needs a material of its own to show another
            if (hasGeneratedTexture && material.MaterialTextureId == material.DiffuseTextureId) material.MaterialTextureId = Guid.Empty;
        }
        if (!generates) return;
        document.TexturesSubgroup = Separate(document.TexturesSubgroup);
        document.MaterialsSubgroup = Separate(document.MaterialsSubgroup);

        string Separate(string group) => group == document.Name || group?.EndsWith("." + document.Name, StringComparison.Ordinal) == true ? group
            : string.IsNullOrWhiteSpace(group) ? document.Name : $"{group}.{document.Name}";
    }
}
