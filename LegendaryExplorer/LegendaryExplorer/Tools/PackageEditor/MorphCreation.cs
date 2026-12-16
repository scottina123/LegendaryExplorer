using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LegendaryExplorer.Tools.PackageEditor;

internal sealed record MorphMeshSource(string FilePath, int UIndex, bool IsMod);

internal sealed record MorphMesh(string Name, string Path, MorphMeshSource[] Sources)
{
    // Hat meshes often live in BIOG_*_HIR packages. Classify the object, not its outer packages.
    public bool IsHair { get; } = HasToken(Name, "HIR", "HAIR") || Name.StartsWith("Hair", StringComparison.OrdinalIgnoreCase);
    public bool IsGear { get; } = HasToken(Name, "HAT", "HGR", "HLM", "HLMT", "HELM", "HELMET", "VISOR", "GLASSES", "MASK", "ACC", "CAP", "GOGGLES");
    private static bool HasToken(string name, params string[] tokens) =>
        name.Split('_').Any(part => tokens.Contains(part, StringComparer.OrdinalIgnoreCase));

    public bool Matches(BioMorphSpecies species) => Name.GetBioMorphSpecies() == species;

    // The original BIOG file omits the package prefix that its cooked copies include.
    // Porting either form creates the same mesh in the destination.
    public string PortedPath
    {
        get
        {
            string file = System.IO.Path.GetFileNameWithoutExtension(Sources[0].FilePath);
            return file.StartsWith("BIOG_", StringComparison.OrdinalIgnoreCase)
                   && !Path.StartsWith("BIOG_", StringComparison.OrdinalIgnoreCase)
                ? $"{file}.{Path}" : Path;
        }
    }

    public ExportEntry PortInto(IMEPackage draft, CancellationToken token)
    {
        if (draft.FindExport(PortedPath, "SkeletalMesh") is { } existing) return existing;
        foreach (var source in Sources)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(source.FilePath)) continue;
            // Keep the source independent of open editor tabs. Even parent preparation can mutate a package.
            using var package = MEPackageHandler.OpenMEPackage(source.FilePath, forceLoadFromDisk: true);
            if (package.Game != draft.Game || !package.IsUExport(source.UIndex)) continue;
            var mesh = package.GetUExport(source.UIndex);
            if (mesh.ClassName != "SkeletalMesh" || !mesh.InstancedFullPath.Equals(Path, StringComparison.OrdinalIgnoreCase))
                continue;
            token.ThrowIfCancellationRequested();
            var issues = EntryExporter.ExportExportToPackage(mesh, draft, out var ported);
            if (issues.Count != 0 || ported is not ExportEntry { ClassName: "SkeletalMesh" } result)
                throw new InvalidDataException($"Could not copy {Name} and its dependencies. {issues.FirstOrDefault()?.Message}");
            return result;
        }
        throw new InvalidDataException($"Could not locate {Path}. Rebuild the {draft.Game} Asset Database and try again.");
    }
}

internal sealed class MorphCatalog
{
    private readonly bool useBundledVorcha;
    public IReadOnlyList<MorphMesh> Meshes { get; }
    public IReadOnlyDictionary<BioMorphSpecies, MorphMesh> Heads { get; }
    public IEnumerable<BioMorphSpecies> Species
    {
        get
        {
            foreach (var species in Heads.Keys.Order())
            {
                yield return species;
                if (species == BioMorphSpecies.Turian) yield return BioMorphSpecies.TurianFemale;
            }
            yield return BioMorphSpecies.Drell;
            if (useBundledVorcha && !Heads.ContainsKey(BioMorphSpecies.Vorcha)) yield return BioMorphSpecies.Vorcha;
            yield return BioMorphSpecies.Prothean;
        }
    }

    public MorphDraft CreateDraft(MEGame game, BioMorphSpecies species, CancellationToken token)
    {
        var source = species switch
        {
            BioMorphSpecies.Drell or BioMorphSpecies.Prothean => null,
            BioMorphSpecies.Vorcha when useBundledVorcha => null,
            BioMorphSpecies.TurianFemale => Heads[BioMorphSpecies.Turian],
            _ => Heads[species]
        };
        return new MorphDraft(game, source, token, species);
    }

    public static async Task<MorphCatalog> LoadAsync(MEGame game, CancellationToken token)
    {
        var database = new AssetDB();
        string file = AssetDatabaseWindow.GetDBPath(game);
        if (!File.Exists(file) || !await AssetDBCache.LoadIntoAsync(file, game, database, token)
            || database.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild || database.Game != game)
            throw new InvalidDataException($"Generate the current {game} database in Asset Database, then reopen Create morph.");
        var paths = await AssetDatabaseFilePathResolver.BuildIndexAsync(database, game, token);
        return await Task.Run(() => new MorphCatalog(database, paths), token);
    }

    internal MorphCatalog(AssetDB database, IReadOnlyDictionary<int, string> paths)
    {
        useBundledVorcha = database.Game == MEGame.LE1;
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long Size(string path)
        {
            if (!sizes.TryGetValue(path, out long size))
                sizes[path] = size = File.Exists(path) ? new FileInfo(path).Length : long.MaxValue;
            return size;
        }

        Meshes = database.Meshes
            .Where(m => m.IsSkeleton && !string.IsNullOrEmpty(m.MeshName) && !string.IsNullOrEmpty(m.InstancedFullPath))
            .Select(m => new MorphMesh(m.MeshName, m.InstancedFullPath, m.Usages
                .Where(u => u.UIndex > 0 && paths.ContainsKey(u.FileKey))
                .Select(u => new MorphMeshSource(paths[u.FileKey], u.UIndex, u.IsInMod))
                .Distinct().OrderBy(u => u.IsMod).ThenBy(u => Size(u.FilePath)).ToArray()))
            .Where(m => m.Sources.Length > 0)
            .GroupBy(m => m.PortedPath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(m => m.Sources[0].IsMod).ThenByDescending(m => m.Sources.Length).First())
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

        // BIOG_MORPH_FACE contains misleading names (even "Krogan" uses a human head).
        // Start at the game's neutral NPC mesh, never at an individual character's baked sculpt.
        Heads = Meshes.Where(m => m.PortedPath.Contains("_HED_PROMorph", StringComparison.OrdinalIgnoreCase)
                                  && m.Name.Equals(DefaultHead(database.Game, m.Name.GetBioMorphSpecies()), StringComparison.OrdinalIgnoreCase))
            .GroupBy(m => m.Name.GetBioMorphSpecies())
            .ToDictionary(g => g.Key, g => g.OrderBy(m => m.Sources[0].IsMod)
                .ThenByDescending(m => m.Sources.Length).First());
        if (Heads.Count == 0)
            throw new InvalidDataException($"No installed {database.Game} base heads found. Check the game path and rebuild the Asset Database.");
    }

    internal static string DefaultHead(MEGame game, BioMorphSpecies species) => species switch
    {
        BioMorphSpecies.HumanMale => "HMM_HED_PROAverage_MDL",
        BioMorphSpecies.HumanFemale => game == MEGame.LE3 ? "HMF_HED_PROBase_MDL" : "HMF_Blank_World_LOD0",
        BioMorphSpecies.Asari => "ASA_HED_PROBase_MDL",
        BioMorphSpecies.Salarian => "SAL_HED_PROBase_MDL",
        BioMorphSpecies.Turian => "TUR_HED_PROBase_MDL",
        BioMorphSpecies.Krogan => "KRO_HED_PROBase_MDL",
        BioMorphSpecies.Batarian => "BAT_HED_PROBase_MDL",
        BioMorphSpecies.Vorcha => VorchaMorph.LibraryHead,
        _ => null
    };
}

/// <summary>The preview owns a private package. Only the finished face's reference graph is imported.</summary>
internal sealed class MorphDraft : IDisposable
{
    public IMEPackage Package { get; }
    public ExportEntry Face { get; }
    private readonly ExportEntry[] bundledTextures = [];

    public MorphDraft(MEGame game, MorphMesh source, CancellationToken token, BioMorphSpecies species = BioMorphSpecies.Unknown)
    {
        if (game is not (MEGame.LE1 or MEGame.LE2 or MEGame.LE3)) throw new ArgumentOutOfRangeException(nameof(game));
        token.ThrowIfCancellationRequested();
        string path = $"MorphPreview_{Guid.NewGuid():N}.pcc";
        bool bundledVorcha = species == BioMorphSpecies.Vorcha && game == MEGame.LE1;
        Package = species switch
        {
            BioMorphSpecies.Drell or BioMorphSpecies.Prothean => OpenTemplate(species, game, path),
            BioMorphSpecies.Vorcha when bundledVorcha => VorchaMorph.OpenTemplate(path),
            _ => MEPackageHandler.CreateMemoryEmptyPackage(path, game)
        };
        try
        {
            if (species == BioMorphSpecies.Drell)
            {
                Face = DrellMorph.Create(Package, token, out bundledTextures);
                return;
            }
            if (species == BioMorphSpecies.Prothean)
            {
                Face = ProtheanMorph.Create(Package, token, out bundledTextures);
                return;
            }
            var head = bundledVorcha ? VorchaMorph.GetBundledHead(Package, out bundledTextures) : source.PortInto(Package, token);
            token.ThrowIfCancellationRequested();
            Face = species == BioMorphSpecies.TurianFemale ? TurianFemaleMorph.Create(head, out bundledTextures) : CreateFace(head);
            if (species == BioMorphSpecies.Vorcha) VorchaMorph.ApplyDefaults(Face);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static IMEPackage OpenTemplate(BioMorphSpecies species, MEGame game, string previewPath)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Resources", "Morphs", $"{species}_{game}.pcc");
        using var file = File.OpenRead(path);
        var draft = MEPackageHandler.OpenMEPackageFromStream(file, previewPath);
        if (draft.Game == game) return draft;
        draft.Dispose();
        throw new InvalidDataException($"Incorrect game for {species} material template {path}.");
    }

    internal static ExportEntry ImportBundledHead(ExportEntry source, ExportEntry group, ExportEntry faceMaterial, ExportEntry eyes)
    {
        using var cache = new PackageCache();
        using var options = new RelinkerOptionsPackage { Cache = cache, ImportExportDependencies = true };
        var issues = EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies,
            source, group.FileRef, group, true, options, out var entry);
        if (issues.Count != 0 || entry is not ExportEntry head)
            throw new InvalidDataException($"Could not import {source.ObjectName}. {issues.FirstOrDefault()?.Message}");
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        mesh.Materials = [faceMaterial.UIndex, eyes.UIndex];
        head.WriteBinary(mesh);
        return head;
    }

    internal static ExportEntry CopyTexture(ExportEntry original, ExportEntry group)
    {
        var texture = group.FileRef.CreateExport(original.ObjectName, "Texture2D", group, indexed: false);
        texture.ObjectFlags = original.ObjectFlags;
        // Include the LE1/LE2 source-art header without decoding the cooked mip chain.
        var binary = ObjectBinary.From<UTexture2D>(original);
        binary.SourceArt = [];
        texture.WritePropertiesAndBinary(original.GetProperties(), binary);
        return texture;
    }

    internal static ExportEntry CreateFace(ExportEntry head)
    {
        var mesh = ObjectBinary.From<SkeletalMesh>(head);
        var lods = mesh.LODModels.Select(lod => lod.VertexBufferGPUSkin.VertexData.Select(v => v.Position).ToArray()).ToArray();
        if (lods.Length == 0 || lods.Any(l => l.Length == 0))
            throw new InvalidDataException("The base head has no usable vertex data.");

        // The face is the headBase subtree. Some species also carry a full body skeleton.
        var facial = new HashSet<int>();
        var bones = new ArrayProperty<StructProperty>("m_aFinalSkeleton");
        for (int i = 0; i < mesh.RefSkeleton.Length; i++)
        {
            var bone = mesh.RefSkeleton[i];
            if (!bone.Name.Name.Equals("headBase", StringComparison.OrdinalIgnoreCase) && !facial.Contains(bone.ParentIndex))
                continue;
            facial.Add(i);
            bones.Add(new StructProperty("OffsetBonePos", false, new NameProperty(bone.Name, "nName"),
                CommonStructs.Vector3Prop(bone.Position, "vPos")));
        }
        if (bones.Count == 0) throw new InvalidDataException("The base head has no facial skeleton.");

        var package = head.FileRef;
        var face = package.CreateExport("NewMorph", "BioMorphFace", indexed: false);
        face.ObjectFlags |= UnrealFlags.EObjectFlags.Public | UnrealFlags.EObjectFlags.Standalone;
        var material = package.CreateExport("BioMaterialOverride", "BioMaterialOverride", face, indexed: false);
        material.ObjectFlags |= UnrealFlags.EObjectFlags.Public;
        var props = new PropertyCollection
        {
            new ObjectProperty(head, "m_oBaseHead"),
            new ObjectProperty(material, "m_oMaterialOverrides"),
            new ObjectProperty(0, "m_oHairMesh"),
            new ArrayProperty<ObjectProperty>("m_oOtherMeshes"),
            new ArrayProperty<StructProperty>("m_aMorphFeatures"),
            bones
        };
        if (package.Game == MEGame.LE3) props.Add(new IntProperty(20, "m_nInternalMorphFaceContentVersion"));
        face.WritePropertiesAndBinary(props, new BioMorphFace { LODs = lods });
        return face;
    }

    internal static string ValidateName(IMEPackage destination, ExportEntry parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !(char.IsLetter(name[0]) || name[0] == '_')
            || name.Any(c => !char.IsLetterOrDigit(c) && c != '_')
            || name.Equals("None", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Default__", StringComparison.OrdinalIgnoreCase))
            return "Enter a morph name using letters, numbers and underscores, starting with a letter or underscore.";
        string path = parent == null ? name : $"{parent.InstancedFullPath}.{name}";
        return destination.FindEntry(path) == null ? null : $"An entry named {path} already exists.";
    }

    public ExportEntry Import(IMEPackage destination, ExportEntry parent, string name)
    {
        if (destination.Game != Package.Game || destination == Package
            || parent != null && (parent.FileRef != destination || parent.ClassName != "Package"))
            throw new ArgumentException("Select a package in the same game.");
        if (ValidateName(destination, parent, name) is { } error) throw new InvalidDataException(error);
        var props = Face.GetProperties();
        var material = props.GetProp<ObjectProperty>("m_oMaterialOverrides").ResolveToEntry(Package) as ExportEntry;
        var textures = new List<ExportEntry>(bundledTextures);
        foreach (var texture in material.GetProperty<ArrayProperty<StructProperty>>("m_aTextureOverrides")?.AsEnumerable() ?? [])
        {
            var value = texture.GetProp<ObjectProperty>("m_pTexture");
            if (value is not { Value: not 0 }) continue;
            if (value.ResolveToEntry(Package) is not ExportEntry asset || !asset.IsTexture())
                throw new InvalidDataException($"Texture {texture.GetProp<NameProperty>("nName")?.Value} must reference a texture in the preview package.");
            // Tints are baked after the draft is created. Include only the chosen one.
            if (MorphSkin.Parse(asset.InstancedFullPath) != null && !textures.Contains(asset))
                textures.Add(asset);
        }

        // ImportAndRelinkEntries also checks the source's root path when given a destination
        // parent. A private temporary name avoids silently reusing an unrelated root object.
        bool dependencyConflict = Package.FindEntry(name) is { } existing && existing != Face;
        if (dependencyConflict && parent == null)
            throw new InvalidDataException("The export name conflicts with a dependency. Choose a different name.");
        Face.ObjectName = new NameReference(dependencyConflict || destination.FindEntry(name) != null
            ? $"MorphDraft_{Guid.NewGuid():N}" : name);
        var head = props.GetProp<ObjectProperty>("m_oBaseHead").ResolveToEntry(Package) as ExportEntry;
        bool vorcha = VorchaMorph.IsHead(head);
        if (bundledTextures.Length == 0 && !vorcha) return ImportFace(destination, parent, name);

        // Name the draft mesh before relinking so the importer cannot bind to a previous face's mesh.
        var originalName = head.ObjectName;
        try
        {
            string prefix = vorcha ? VorchaMorph.HeadPrefix
                : ProtheanMorph.IsHead(head) ? ProtheanMorph.HeadPrefix
                : DrellMorph.IsHead(head) ? DrellMorph.HeadPrefix : TurianFemaleMorph.HeadPrefix;
            string uniqueName;
            do
            {
                uniqueName = $"{prefix}{name}_{Guid.NewGuid().ToString("N")[..12]}_MDL";
            } while (destination.FindEntry($"{head.ParentInstancedFullPath}.{uniqueName}") != null);
            head.ObjectName = uniqueName;
            return MorphTextureCache.Import(destination, textures, () => ImportFace(destination, parent, name));
        }
        finally
        {
            head.ObjectName = originalName;
        }
    }

    private ExportEntry ImportFace(IMEPackage destination, ExportEntry parent, string name)
    {
        using var cache = new PackageCache();
        using var options = new RelinkerOptionsPackage { Cache = cache, ImportExportDependencies = true };
        var issues = EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies,
            Face, destination, parent, true, options, out var entry);
        if (issues.Count != 0 || entry is not ExportEntry { ClassName: "BioMorphFace" } result)
            throw new InvalidDataException($"Morph import failed. {issues.FirstOrDefault()?.Message}");
        result.ObjectName = new NameReference(name);
        return result;
    }

    public void Dispose() => Package.Dispose();
}
