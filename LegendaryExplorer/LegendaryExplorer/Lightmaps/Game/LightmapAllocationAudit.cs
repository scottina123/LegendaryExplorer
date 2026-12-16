using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Lightmaps.Game;

/// <summary>Configurable thresholds for <see cref="LightmapAllocationAuditor"/>.</summary>
public sealed record LightmapAuditOptions
{
    /// <summary>Maximum per-component difference in CoordinateScale and CoordinateBias for two allocations to count as exact duplicates.</summary>
    public float CoordinateTolerance { get; init; } = 1e-4f;

    /// <summary>Minimum intersection extent (in atlas texels) along both X and Y axes for a potential overlap when atlas dimensions are known.</summary>
    public float OverlapMinPixels { get; init; } = 0.5f;

    /// <summary>Fallback minimum normalized UV intersection along both X and Y axes when atlas dimensions are unknown.</summary>
    public float NormalizedOverlapTolerance { get; init; } = 1e-3f;
}

public enum LightmapConflictType
{
    ExactDuplicate,
    PotentialOverlap
}

public enum TextureIdentityKind
{
    /// <summary>Matched by external TFC file name, TFC GUID, top external mip offset, compressed size, and dimensions.</summary>
    TfcStream,
    /// <summary>Matched by non-empty binary UTexture2D.TextureGuid and dimensions.</summary>
    TextureGuid,
    /// <summary>Resolved from an ImportEntry to an ExportEntry in another scanned package.</summary>
    ResolvedImport,
    /// <summary>Qualified ImportEntry pointing to an external package not included in the scan.</summary>
    ExternalImport,
    /// <summary>Package-local export without a TFC stream or non-empty TextureGuid; only matches within the same package.</summary>
    PackageLocal,
    /// <summary>Unresolved or invalid texture reference; isolated and never matched.</summary>
    Unresolved
}

public enum LightmapAuditDiagnosticKind
{
    ParseError,
    InvalidTextureReference,
    MissingTextureReference,
    InvalidCoordinates,
    UnresolvedImport,
    ExternalImportDimensionsUnknown,
    AmbiguousTextureIdentity
}

public sealed record LightmapAuditDiagnostic(
    LightmapAuditDiagnosticKind Kind,
    string PackageFileName,
    string ComponentPath,
    int ExportIndex,
    string Message);

public readonly record struct TfcMipSignature(int DataOffset, int CompressedSize, int UncompressedSize, int SizeX, int SizeY);

public sealed record ResolvedTextureResource(
    string CanonicalKey,
    TextureIdentityKind IdentityKind,
    int SlotIndex,
    int RawUIndex,
    string SourcePackageKey,
    string SourcePackageFileName,
    string ObjectName,
    string InstancedFullPath,
    int Width,
    int Height,
    Guid TextureGuid,
    string TfcName,
    Guid TfcFileGuid,
    TfcMipSignature? TopExternalMip)
{
    public string DimensionsText => Width > 0 && Height > 0 ? $"{Width}x{Height}" : "Unknown";

    public string IdentitySummary => IdentityKind switch
    {
        TextureIdentityKind.TfcStream when TopExternalMip is { } m => $"TFC {TfcName} @ {m.DataOffset} ({DimensionsText})",
        TextureIdentityKind.TextureGuid => $"GUID {TextureGuid:D} ({DimensionsText})",
        TextureIdentityKind.ResolvedImport => $"Resolved import ({DimensionsText})",
        TextureIdentityKind.ExternalImport => $"External import {InstancedFullPath} (size unknown)",
        TextureIdentityKind.PackageLocal => $"Package-local {SourcePackageFileName}#{RawUIndex} ({DimensionsText})",
        _ => $"Unresolved #{RawUIndex}"
    };
}

/// <summary>Normalized and pixel-space bounding box of a 2D lightmap allocation.</summary>
public readonly record struct LightmapRegionBounds(
    float MinU,
    float MinV,
    float MaxU,
    float MaxV,
    int AtlasWidth,
    int AtlasHeight)
{
    public bool HasPixelDimensions => AtlasWidth > 0 && AtlasHeight > 0;
    public float MinPxX => MinU * AtlasWidth;
    public float MinPxY => MinV * AtlasHeight;
    public float MaxPxX => MaxU * AtlasWidth;
    public float MaxPxY => MaxV * AtlasHeight;
    public float WidthPx => (MaxU - MinU) * AtlasWidth;
    public float HeightPx => (MaxV - MinV) * AtlasHeight;

    public static LightmapRegionBounds FromTransform(Vector2 scale, Vector2 bias, int width, int height)
    {
        float u0 = bias.X;
        float u1 = bias.X + scale.X;
        float v0 = bias.Y;
        float v1 = bias.Y + scale.Y;
        return new LightmapRegionBounds(
            MathF.Min(u0, u1),
            MathF.Min(v0, v1),
            MathF.Max(u0, u1),
            MathF.Max(v0, v1),
            width,
            height);
    }

    public string FormatSummary(Vector2 scale, Vector2 bias)
    {
        if (HasPixelDimensions)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"[{MinPxX:0.#}, {MinPxY:0.#}]..[{MaxPxX:0.#}, {MaxPxY:0.#}] ({WidthPx:0.#}x{HeightPx:0.#} px)");
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"UV [{MinU:0.#####}, {MinV:0.#####}]..[{MaxU:0.#####}, {MaxV:0.#####}] (scale {scale.X:0.#####}, {scale.Y:0.#####})");
    }
}

/// <summary>Extracted read-only 2D lightmap allocation for one StaticMeshComponent LOD.</summary>
public sealed record LightmapAllocationRecord(
    string PackageKey,
    string PackageFilePath,
    string PackageFileName,
    int ComponentUIndex,
    string ComponentName,
    string ComponentFullPath,
    string ActorName,
    string ActorFullPath,
    string ActorClassName,
    int ActorUIndex,
    string StaticMeshName,
    string StaticMeshFullPath,
    int LodIndex,
    ELightMapType LightMapType,
    Vector2 CoordinateScale,
    Vector2 CoordinateBias,
    IReadOnlyList<ResolvedTextureResource> Textures)
{
    public string ComponentKey => $"{PackageKey}#{ComponentUIndex}";
    public string AllocationKey => $"{PackageKey}#{ComponentUIndex}:LOD{LodIndex}";
    public string ShortLabel => $"{PackageFileName} #{ComponentUIndex} {ComponentName} (LOD{LodIndex})";
}

/// <summary>Compact reference to another component participating in a conflict, supporting direct navigation.</summary>
public sealed record ConflictingComponentReference(
    string PackageFilePath,
    string PackageFileName,
    int ComponentUIndex,
    string ActorName,
    string ComponentName,
    string ComponentFullPath,
    int LodIndex,
    string AtlasRegion)
{
    public string DisplayLabel => $"{PackageFileName} #{ComponentUIndex} {ActorName}.{ComponentName} (LOD{LodIndex})";
}

/// <summary>One consolidated conflict group (an exact duplicate group or a potential overlap between two allocation clusters).</summary>
public sealed record LightmapConflictGroup(
    string GroupId,
    LightmapConflictType ConflictType,
    IReadOnlyList<ResolvedTextureResource> MatchedTextures,
    bool IsPartialTextureMatch,
    IReadOnlyList<LightmapAllocationRecord> PrimaryAllocations,
    IReadOnlyList<LightmapAllocationRecord> OverlappingAllocations,
    float OverlapWidthPx,
    float OverlapHeightPx,
    float OverlapWidthUv,
    float OverlapHeightUv,
    int AtlasWidth,
    int AtlasHeight)
{
    public int DistinctComponentCount =>
        PrimaryAllocations.Concat(OverlappingAllocations)
            .Select(a => a.ComponentKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

    public string OverlapDescription
    {
        get
        {
            if (ConflictType == LightmapConflictType.ExactDuplicate)
                return "Exact match";
            if (AtlasWidth > 0 && AtlasHeight > 0)
                return string.Create(CultureInfo.InvariantCulture, $"{OverlapWidthPx:0.#}x{OverlapHeightPx:0.#} px");
            return string.Create(CultureInfo.InvariantCulture, $"{OverlapWidthUv:0.#####}x{OverlapHeightUv:0.#####} UV");
        }
    }
}

/// <summary>One table row representing an affected component LOD in a detected conflict.</summary>
public sealed record LightmapConflictRow(
    string GroupId,
    int GroupSize,
    LightmapConflictType ConflictType,
    string PackageFilePath,
    string PackageFileName,
    string ActorName,
    string ActorFullPath,
    string ComponentName,
    string ComponentFullPath,
    int ExportIndex,
    string StaticMeshName,
    string StaticMeshFullPath,
    int LodIndex,
    ELightMapType LightMapType,
    string MatchedLightmapTextures,
    bool IsPartialTextureMatch,
    string AllLightmapTextures,
    string AtlasDimensions,
    Vector2 CoordinateScale,
    Vector2 CoordinateBias,
    string AtlasRegion,
    string OverlapRegion,
    string ConflictingComponentsSummary,
    IReadOnlyList<ConflictingComponentReference> ConflictingComponents,
    IReadOnlyList<ResolvedTextureResource> MatchedTextureDetails,
    IReadOnlyList<ResolvedTextureResource> AllTextureDetails)
{
    public string ConflictTypeDisplay => ConflictType == LightmapConflictType.ExactDuplicate
        ? "Exact duplicate"
        : "Potential overlap";

    public string GroupDisplay => $"{GroupId} ({GroupSize})";

    public string CoordinateScaleText => string.Create(CultureInfo.InvariantCulture, $"({CoordinateScale.X:0.######}, {CoordinateScale.Y:0.######})");
    public string CoordinateBiasText => string.Create(CultureInfo.InvariantCulture, $"({CoordinateBias.X:0.######}, {CoordinateBias.Y:0.######})");
}

public sealed record LightmapAuditSummary(
    int PackagesScanned,
    int ComponentsScanned,
    int Audited2DLodCount,
    int SkippedNon2DLodCount,
    int ExactDuplicateGroupCount,
    int PotentialOverlapGroupCount,
    int TotalConflictRowCount,
    IReadOnlyDictionary<ELightMapType, int> LightMapTypeCounts);

public sealed record LightmapAuditReport(
    LightmapAuditSummary Summary,
    IReadOnlyList<LightmapConflictGroup> Groups,
    IReadOnlyList<LightmapConflictRow> Rows,
    IReadOnlyList<LightmapAuditDiagnostic> Diagnostics);

/// <summary>
/// Read-only audit that inspects StaticMeshComponent (and SplineMeshComponent) binary LODData
/// across one or more cooked packages to detect exact duplicate and potentially overlapping
/// baked 2D lightmap atlas allocations.
/// </summary>
public static class LightmapAllocationAuditor
{
    public static LightmapAuditReport AuditPackages(
        IEnumerable<IMEPackage> packages,
        LightmapAuditOptions options = null,
        IProgress<string> progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var opts = options ?? new LightmapAuditOptions();

        var collector = new AuditCollector(opts);
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int memoryIndex = 0;

        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (package == null) continue;

            string pkgKey = BuildPackageKey(package.FilePath, ref memoryIndex);
            if (!seenKeys.Add(pkgKey)) continue;

            progress?.Report($"Scanning {Path.GetFileName(package.FilePath) ?? pkgKey}...");
            collector.CollectPackage(package, pkgKey, cancellationToken);
        }

        progress?.Report("Resolving lightmap texture identities and checking conflicts...");
        return collector.BuildReport(cancellationToken);
    }

    public static LightmapAuditReport AuditFiles(
        IEnumerable<string> packageFilePaths,
        IReadOnlyDictionary<string, IMEPackage> alreadyOpenPackages = null,
        LightmapAuditOptions options = null,
        IProgress<string> progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packageFilePaths);
        var opts = options ?? new LightmapAuditOptions();

        var openByPath = new Dictionary<string, IMEPackage>(StringComparer.OrdinalIgnoreCase);
        if (alreadyOpenPackages != null)
        {
            foreach (var kv in alreadyOpenPackages)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value != null)
                    openByPath[NormalizePath(kv.Key)] = kv.Value;
            }
        }

        var collector = new AuditCollector(opts);
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctPaths = new List<string>();
        foreach (var rawPath in packageFilePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            string fullPath = NormalizePath(rawPath);
            if (seenPaths.Add(fullPath))
                distinctPaths.Add(fullPath);
        }

        for (int i = 0; i < distinctPaths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = distinctPaths[i];
            string fileName = Path.GetFileName(path);
            progress?.Report($"Scanning ({i + 1}/{distinctPaths.Count}) {fileName}...");

            if (openByPath.TryGetValue(path, out var openPkg))
            {
                collector.CollectPackage(openPkg, path, cancellationToken);
                continue;
            }

            if (!File.Exists(path))
            {
                collector.AddDiagnostic(new LightmapAuditDiagnostic(
                    LightmapAuditDiagnosticKind.ParseError,
                    fileName,
                    "",
                    0,
                    $"Package file not found: {path}"));
                continue;
            }

            try
            {
                using var pcc = MEPackageHandler.OpenMEPackage(path, forceLoadFromDisk: true);
                collector.CollectPackage(pcc, path, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                collector.AddDiagnostic(new LightmapAuditDiagnostic(
                    LightmapAuditDiagnosticKind.ParseError,
                    fileName,
                    "",
                    0,
                    $"Failed to open package: {ex.Message}"));
            }
        }

        progress?.Report("Resolving lightmap texture identities and checking conflicts...");
        return collector.BuildReport(cancellationToken);
    }

    private static string BuildPackageKey(string filePath, ref int memoryIndex)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
            return NormalizePath(filePath);
        memoryIndex++;
        return $"memory://{memoryIndex}";
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }

    private sealed class AuditCollector(LightmapAuditOptions options)
    {
        private readonly List<PendingAllocation> pendingAllocations = [];
        private readonly Dictionary<(string PackageKey, int UIndex), ExtractedTextureExport> exportTexturesByKey = [];
        private readonly Dictionary<(string PackageNameNoExt, string InnerPath), List<ExtractedTextureExport>> exportTexturesByLookup =
            new(PackagePathComparer.Instance);
        private readonly List<ExtractedTextureImport> importTextures = [];
        private readonly List<LightmapAuditDiagnostic> diagnostics = [];
        private readonly HashSet<string> scannedPackageNamesNoExt = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<ELightMapType, int> lightMapTypeCounts = [];

        private int packagesScanned;
        private int componentsScanned;
        private int audited2DLodCount;
        private int skippedNon2DLodCount;

        public void AddDiagnostic(LightmapAuditDiagnostic diagnostic) => diagnostics.Add(diagnostic);

        public void CollectPackage(IMEPackage package, string packageKey, CancellationToken ct)
        {
            packagesScanned++;
            string filePath = package.FilePath ?? "";
            string fileName = !string.IsNullOrWhiteSpace(filePath) ? Path.GetFileName(filePath) : packageKey;
            string packageNameNoExt = !string.IsNullOrWhiteSpace(filePath)
                ? Path.GetFileNameWithoutExtension(filePath)
                : packageKey;
            scannedPackageNamesNoExt.Add(packageNameNoExt);

            var collectionOwners = BuildCollectionOwnerMap(package, fileName, ct);

            // Index texture exports in this package so imports from other scanned packages can resolve to them.
            var seenTextureUIndexes = new HashSet<int>();
            foreach (var export in package.Exports)
            {
                ct.ThrowIfCancellationRequested();
                if (export.IsDefaultObject) continue;
                if (export.ClassName is "LightMapTexture2D" or "Texture2D" or "ShadowMapTexture2D")
                {
                    var texMeta = ExtractTextureExport(package, packageKey, fileName, packageNameNoExt, export);
                    exportTexturesByKey[(packageKey, export.UIndex)] = texMeta;
                    seenTextureUIndexes.Add(export.UIndex);
                    RegisterExportLookup(packageNameNoExt, texMeta);
                }
            }

            foreach (var export in package.Exports)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsAuditableStaticMeshComponent(export)) continue;

                componentsScanned++;

                StaticMeshComponent smc;
                try
                {
                    smc = ObjectBinary.From<StaticMeshComponent>(export);
                }
                catch (Exception ex)
                {
                    diagnostics.Add(new LightmapAuditDiagnostic(
                        LightmapAuditDiagnosticKind.ParseError,
                        fileName,
                        export.InstancedFullPath,
                        export.UIndex,
                        $"Failed to parse StaticMeshComponent binary: {ex.Message}"));
                    continue;
                }

                if (smc.LODData == null || smc.LODData.Length == 0)
                {
                    IncrementTypeCount(ELightMapType.LMT_None);
                    skippedNon2DLodCount++;
                    continue;
                }

                var owner = ResolveOwnerActor(export, collectionOwners);
                var (meshName, meshFullPath) = ResolveStaticMesh(package, export);

                for (int lodIndex = 0; lodIndex < smc.LODData.Length; lodIndex++)
                {
                    ct.ThrowIfCancellationRequested();
                    var lodInfo = smc.LODData[lodIndex];
                    var lightMap = lodInfo?.LightMap;
                    var lmType = lightMap?.LightMapType ?? ELightMapType.LMT_None;
                    IncrementTypeCount(lmType);

                    if (!TryExtract2DLightMap(lightMap, out var scale, out var bias, out var rawSlots))
                    {
                        skippedNon2DLodCount++;
                        continue;
                    }

                    if (!IsValidTransform(scale, bias))
                    {
                        diagnostics.Add(new LightmapAuditDiagnostic(
                            LightmapAuditDiagnosticKind.InvalidCoordinates,
                            fileName,
                            export.InstancedFullPath,
                            export.UIndex,
                            $"LOD{lodIndex} has invalid or degenerate lightmap coordinates: scale=({scale.X}, {scale.Y}), bias=({bias.X}, {bias.Y})."));
                        skippedNon2DLodCount++;
                        continue;
                    }

                    if (rawSlots.Count == 0)
                    {
                        diagnostics.Add(new LightmapAuditDiagnostic(
                            LightmapAuditDiagnosticKind.MissingTextureReference,
                            fileName,
                            export.InstancedFullPath,
                            export.UIndex,
                            $"LOD{lodIndex} ({lmType}) has no lightmap texture references."));
                        skippedNon2DLodCount++;
                        continue;
                    }

                    var slotRefs = new List<PendingTextureSlot>(rawSlots.Count);
                    foreach (var (slotIndex, rawUIndex) in rawSlots)
                    {
                        var entry = package.GetEntry(rawUIndex);
                        if (entry == null)
                        {
                            diagnostics.Add(new LightmapAuditDiagnostic(
                                LightmapAuditDiagnosticKind.InvalidTextureReference,
                                fileName,
                                export.InstancedFullPath,
                                export.UIndex,
                                $"LOD{lodIndex} Texture{slotIndex} references invalid UIndex {rawUIndex}."));
                            slotRefs.Add(new PendingTextureSlot(slotIndex, rawUIndex, null, null, IsInvalid: true));
                            continue;
                        }

                        if (entry is ExportEntry texExport)
                        {
                            if (!exportTexturesByKey.TryGetValue((packageKey, texExport.UIndex), out var texMeta))
                            {
                                texMeta = ExtractTextureExport(package, packageKey, fileName, packageNameNoExt, texExport);
                                exportTexturesByKey[(packageKey, texExport.UIndex)] = texMeta;
                                if (seenTextureUIndexes.Add(texExport.UIndex))
                                    RegisterExportLookup(packageNameNoExt, texMeta);
                            }

                            slotRefs.Add(new PendingTextureSlot(slotIndex, rawUIndex, texMeta, null, IsInvalid: false));
                        }
                        else if (entry is ImportEntry texImport)
                        {
                            var impMeta = ExtractTextureImport(packageKey, fileName, texImport);
                            importTextures.Add(impMeta);
                            slotRefs.Add(new PendingTextureSlot(slotIndex, rawUIndex, null, impMeta, IsInvalid: false));
                        }
                    }

                    audited2DLodCount++;
                    pendingAllocations.Add(new PendingAllocation(
                        packageKey,
                        filePath,
                        fileName,
                        export.UIndex,
                        export.ObjectName.Instanced,
                        export.InstancedFullPath,
                        owner?.ObjectName.Instanced ?? "(None)",
                        owner?.InstancedFullPath ?? "",
                        owner?.ClassName ?? "",
                        owner?.UIndex ?? 0,
                        meshName,
                        meshFullPath,
                        lodIndex,
                        lmType,
                        scale,
                        bias,
                        slotRefs));
                }
            }
        }

        public LightmapAuditReport BuildReport(CancellationToken ct)
        {
            // Phase 1: Assign canonical identities to all extracted texture exports.
            var exportIdentityByKey = new Dictionary<(string PackageKey, int UIndex), CanonicalTextureInfo>();
            var referencedExportKeys = new HashSet<(string PackageKey, int UIndex)>();
            foreach (var pending in pendingAllocations)
            {
                foreach (var slot in pending.Slots)
                {
                    if (slot.ExportMeta != null)
                        referencedExportKeys.Add((slot.ExportMeta.SourcePackageKey, slot.ExportMeta.UIndex));
                }
            }

            var tfcGuidConflicts = new Dictionary<Guid, List<(ExtractedTextureExport Meta, string CanonicalKey)>>();
            var localExportsByPath = new Dictionary<string, List<ExtractedTextureExport>>(StringComparer.OrdinalIgnoreCase);

            foreach (var kv in exportTexturesByKey)
            {
                ct.ThrowIfCancellationRequested();
                var meta = kv.Value;
                CanonicalTextureInfo canonical = BuildExportCanonicalInfo(meta);
                exportIdentityByKey[kv.Key] = canonical;

                if (!referencedExportKeys.Contains(kv.Key))
                    continue;

                if (canonical.IdentityKind == TextureIdentityKind.TfcStream && meta.TextureGuid != Guid.Empty)
                {
                    if (!tfcGuidConflicts.TryGetValue(meta.TextureGuid, out var entries))
                        tfcGuidConflicts[meta.TextureGuid] = entries = [];
                    entries.Add((meta, canonical.CanonicalKey));
                }

                if (canonical.IdentityKind == TextureIdentityKind.PackageLocal)
                {
                    if (!localExportsByPath.TryGetValue(meta.InstancedFullPath, out var list))
                        localExportsByPath[meta.InstancedFullPath] = list = [];
                    list.Add(meta);
                }
            }

            // Detect ambiguities among lightmap-referenced textures:
            // 1) Identically named PackageLocal lightmap textures across multiple packages without GUID or TFC.
            foreach (var kv in localExportsByPath)
            {
                var distinctPackages = kv.Value.Select(e => e.SourcePackageKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinctPackages.Count > 1)
                {
                    string pkgList = string.Join(", ", kv.Value.Select(e => e.SourcePackageFileName).Distinct(StringComparer.OrdinalIgnoreCase));
                    diagnostics.Add(new LightmapAuditDiagnostic(
                        LightmapAuditDiagnosticKind.AmbiguousTextureIdentity,
                        pkgList,
                        kv.Key,
                        0,
                        $"Lightmap texture '{kv.Key}' appears in multiple packages ({pkgList}) without a TextureGuid or TFC stream reference. Cross-package identity cannot be verified; each package copy was audited separately."));
                }
            }

            // 2) Same TextureGuid pointing to different TFC stream offsets among referenced lightmap textures.
            foreach (var kv in tfcGuidConflicts)
            {
                var distinctKeys = kv.Value.Select(v => v.CanonicalKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinctKeys.Count > 1)
                {
                    string pkgList = string.Join(", ", kv.Value.Select(v => v.Meta.SourcePackageFileName).Distinct(StringComparer.OrdinalIgnoreCase));
                    string texNames = string.Join(", ", kv.Value.Select(v => v.Meta.ObjectName).Distinct(StringComparer.OrdinalIgnoreCase).Take(4));
                    diagnostics.Add(new LightmapAuditDiagnostic(
                        LightmapAuditDiagnosticKind.AmbiguousTextureIdentity,
                        pkgList,
                        texNames,
                        0,
                        $"Lightmap TextureGuid {kv.Key:D} is associated with {distinctKeys.Count} different TFC stream locations ({texNames}); treated as distinct resources."));
                }
            }

            // Phase 2: Resolve allocations and group slot occurrences by CanonicalKey.
            var externalImportNoted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buckets = new Dictionary<string, List<SlotOccurrence>>(StringComparer.OrdinalIgnoreCase);

            foreach (var pending in pendingAllocations)
            {
                ct.ThrowIfCancellationRequested();
                var resolvedTextures = new List<ResolvedTextureResource>(pending.Slots.Count);

                foreach (var slot in pending.Slots)
                {
                    if (slot.IsInvalid)
                    {
                        resolvedTextures.Add(new ResolvedTextureResource(
                            $"invalid:{pending.PackageKey}#{slot.RawUIndex}",
                            TextureIdentityKind.Unresolved,
                            slot.SlotIndex,
                            slot.RawUIndex,
                            pending.PackageKey,
                            pending.PackageFileName,
                            $"Invalid#{slot.RawUIndex}",
                            $"Invalid#{slot.RawUIndex}",
                            0, 0, Guid.Empty, null, Guid.Empty, null));
                        continue;
                    }

                    if (slot.ExportMeta != null)
                    {
                        var canonical = exportIdentityByKey[(slot.ExportMeta.SourcePackageKey, slot.ExportMeta.UIndex)];
                        resolvedTextures.Add(new ResolvedTextureResource(
                            canonical.CanonicalKey,
                            canonical.IdentityKind,
                            slot.SlotIndex,
                            slot.RawUIndex,
                            slot.ExportMeta.SourcePackageKey,
                            slot.ExportMeta.SourcePackageFileName,
                            slot.ExportMeta.ObjectName,
                            slot.ExportMeta.InstancedFullPath,
                            slot.ExportMeta.Width,
                            slot.ExportMeta.Height,
                            slot.ExportMeta.TextureGuid,
                            slot.ExportMeta.TfcName,
                            slot.ExportMeta.TfcFileGuid,
                            slot.ExportMeta.TopExternalMip));
                    }
                    else if (slot.ImportMeta != null)
                    {
                        var resolved = ResolveImportTexture(slot.ImportMeta, slot.SlotIndex, exportIdentityByKey, pending, externalImportNoted);
                        resolvedTextures.Add(resolved);
                    }
                }

                var record = new LightmapAllocationRecord(
                    pending.PackageKey,
                    pending.PackageFilePath,
                    pending.PackageFileName,
                    pending.ComponentUIndex,
                    pending.ComponentName,
                    pending.ComponentFullPath,
                    pending.ActorName,
                    pending.ActorFullPath,
                    pending.ActorClassName,
                    pending.ActorUIndex,
                    pending.StaticMeshName,
                    pending.StaticMeshFullPath,
                    pending.LodIndex,
                    pending.LightMapType,
                    pending.CoordinateScale,
                    pending.CoordinateBias,
                    resolvedTextures);

                // Add one SlotOccurrence per unique CanonicalKey referenced by this allocation.
                var seenBucketsForAlloc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var tex in resolvedTextures)
                {
                    if (tex.IdentityKind == TextureIdentityKind.Unresolved) continue;
                    if (!seenBucketsForAlloc.Add(tex.CanonicalKey)) continue;

                    if (!buckets.TryGetValue(tex.CanonicalKey, out var list))
                        buckets[tex.CanonicalKey] = list = [];
                    list.Add(new SlotOccurrence(record, tex));
                }
            }

            // Phase 3: Detect exact duplicates and potential overlaps independently per canonical texture bucket.
            var rawExactConflicts = new List<RawExactConflict>();
            var rawOverlapConflicts = new List<RawOverlapConflict>();

            foreach (var kv in buckets)
            {
                ct.ThrowIfCancellationRequested();
                var occurrences = kv.Value;
                if (occurrences.Count < 2) continue;

                AnalyzeTextureBucket(occurrences, rawExactConflicts, rawOverlapConflicts, ct);
            }

            // Phase 4: Consolidate conflicts across matching texture slots (e.g. Texture1 + Texture2).
            var consolidatedGroups = ConsolidateConflicts(rawExactConflicts, rawOverlapConflicts);

            // Phase 5: Build table rows.
            var rows = BuildConflictRows(consolidatedGroups);

            int exactGroupCount = consolidatedGroups.Count(g => g.ConflictType == LightmapConflictType.ExactDuplicate);
            int overlapGroupCount = consolidatedGroups.Count(g => g.ConflictType == LightmapConflictType.PotentialOverlap);

            var summary = new LightmapAuditSummary(
                packagesScanned,
                componentsScanned,
                audited2DLodCount,
                skippedNon2DLodCount,
                exactGroupCount,
                overlapGroupCount,
                rows.Count,
                new Dictionary<ELightMapType, int>(lightMapTypeCounts));

            return new LightmapAuditReport(summary, consolidatedGroups, rows, diagnostics);
        }

        private ResolvedTextureResource ResolveImportTexture(
            ExtractedTextureImport imp,
            int slotIndex,
            Dictionary<(string PackageKey, int UIndex), CanonicalTextureInfo> exportIdentityByKey,
            PendingAllocation pending,
            HashSet<string> externalImportNoted)
        {
            if (string.IsNullOrEmpty(imp.RootPackageName))
            {
                diagnostics.Add(new LightmapAuditDiagnostic(
                    LightmapAuditDiagnosticKind.AmbiguousTextureIdentity,
                    pending.PackageFileName,
                    pending.ComponentFullPath,
                    pending.ComponentUIndex,
                    $"LOD{pending.LodIndex} Texture{slotIndex} import '{imp.InstancedFullPath}' has no root package qualifier; identity cannot be reliably established."));

                return new ResolvedTextureResource(
                    $"unresolved:{imp.SourcePackageKey}#{imp.UIndex}",
                    TextureIdentityKind.Unresolved,
                    slotIndex,
                    imp.UIndex,
                    imp.SourcePackageKey,
                    imp.SourcePackageFileName,
                    imp.ObjectName,
                    imp.InstancedFullPath,
                    0, 0, Guid.Empty, null, Guid.Empty, null);
            }

            if (scannedPackageNamesNoExt.Contains(imp.RootPackageName))
            {
                if (exportTexturesByLookup.TryGetValue((imp.RootPackageName, imp.InnerPath), out var matches)
                    || exportTexturesByLookup.TryGetValue((imp.RootPackageName, imp.InstancedFullPath), out matches))
                {
                    if (matches.Count == 1)
                    {
                        var target = matches[0];
                        var canonical = exportIdentityByKey[(target.SourcePackageKey, target.UIndex)];
                        return new ResolvedTextureResource(
                            canonical.CanonicalKey,
                            TextureIdentityKind.ResolvedImport,
                            slotIndex,
                            imp.UIndex,
                            imp.SourcePackageKey,
                            imp.SourcePackageFileName,
                            imp.ObjectName,
                            imp.InstancedFullPath,
                            target.Width,
                            target.Height,
                            target.TextureGuid,
                            target.TfcName,
                            target.TfcFileGuid,
                            target.TopExternalMip);
                    }

                    // Multiple scanned packages with the same filename? Ambiguous unless they share the same canonical key.
                    var distinctCanonical = matches
                        .Select(m => exportIdentityByKey[(m.SourcePackageKey, m.UIndex)].CanonicalKey)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (distinctCanonical.Count == 1)
                    {
                        var target = matches[0];
                        return new ResolvedTextureResource(
                            distinctCanonical[0],
                            TextureIdentityKind.ResolvedImport,
                            slotIndex,
                            imp.UIndex,
                            imp.SourcePackageKey,
                            imp.SourcePackageFileName,
                            imp.ObjectName,
                            imp.InstancedFullPath,
                            target.Width,
                            target.Height,
                            target.TextureGuid,
                            target.TfcName,
                            target.TfcFileGuid,
                            target.TopExternalMip);
                    }

                    diagnostics.Add(new LightmapAuditDiagnostic(
                        LightmapAuditDiagnosticKind.AmbiguousTextureIdentity,
                        pending.PackageFileName,
                        pending.ComponentFullPath,
                        pending.ComponentUIndex,
                        $"LOD{pending.LodIndex} Texture{slotIndex} import '{imp.InstancedFullPath}' matched multiple distinct exports across scanned packages."));

                    return new ResolvedTextureResource(
                        $"unresolved:{imp.SourcePackageKey}#{imp.UIndex}",
                        TextureIdentityKind.Unresolved,
                        slotIndex,
                        imp.UIndex,
                        imp.SourcePackageKey,
                        imp.SourcePackageFileName,
                        imp.ObjectName,
                        imp.InstancedFullPath,
                        0, 0, Guid.Empty, null, Guid.Empty, null);
                }

                diagnostics.Add(new LightmapAuditDiagnostic(
                    LightmapAuditDiagnosticKind.UnresolvedImport,
                    pending.PackageFileName,
                    pending.ComponentFullPath,
                    pending.ComponentUIndex,
                    $"LOD{pending.LodIndex} Texture{slotIndex} import '{imp.InstancedFullPath}' could not be resolved in scanned package '{imp.RootPackageName}'."));

                return new ResolvedTextureResource(
                    $"unresolved:{imp.SourcePackageKey}#{imp.UIndex}",
                    TextureIdentityKind.Unresolved,
                    slotIndex,
                    imp.UIndex,
                    imp.SourcePackageKey,
                    imp.SourcePackageFileName,
                    imp.ObjectName,
                    imp.InstancedFullPath,
                    0, 0, Guid.Empty, null, Guid.Empty, null);
            }

            // External package not in the scanned set: qualified import path is a reliable shared key among external imports,
            // though pixel dimensions are unknown.
            if (externalImportNoted.Add(imp.InstancedFullPath))
            {
                diagnostics.Add(new LightmapAuditDiagnostic(
                    LightmapAuditDiagnosticKind.ExternalImportDimensionsUnknown,
                    pending.PackageFileName,
                    pending.ComponentFullPath,
                    pending.ComponentUIndex,
                    $"Imported lightmap texture '{imp.InstancedFullPath}' resides in unscanned package '{imp.RootPackageName}'. Exact duplicates will still be matched by import path, and overlaps will use normalized UV tolerance."));
            }

            return new ResolvedTextureResource(
                $"import:{imp.InstancedFullPath.ToLowerInvariant()}",
                TextureIdentityKind.ExternalImport,
                slotIndex,
                imp.UIndex,
                imp.SourcePackageKey,
                imp.SourcePackageFileName,
                imp.ObjectName,
                imp.InstancedFullPath,
                0, 0, Guid.Empty, null, Guid.Empty, null);
        }

        private void AnalyzeTextureBucket(
            List<SlotOccurrence> occurrences,
            List<RawExactConflict> rawExactConflicts,
            List<RawOverlapConflict> rawOverlapConflicts,
            CancellationToken ct)
        {
            int n = occurrences.Count;
            // Determine atlas dimensions from any occurrence that knows them.
            int atlasW = 0, atlasH = 0;
            foreach (var occ in occurrences)
            {
                if (occ.Texture.Width > 0 && occ.Texture.Height > 0)
                {
                    atlasW = occ.Texture.Width;
                    atlasH = occ.Texture.Height;
                    break;
                }
            }

            // Sort by Bias.X so exact-duplicate clustering only inspects a narrow tolerance window.
            occurrences.Sort((a, b) =>
            {
                int c = a.Allocation.CoordinateBias.X.CompareTo(b.Allocation.CoordinateBias.X);
                if (c != 0) return c;
                c = a.Allocation.CoordinateBias.Y.CompareTo(b.Allocation.CoordinateBias.Y);
                if (c != 0) return c;
                c = a.Allocation.CoordinateScale.X.CompareTo(b.Allocation.CoordinateScale.X);
                if (c != 0) return c;
                return a.Allocation.CoordinateScale.Y.CompareTo(b.Allocation.CoordinateScale.Y);
            });

            var uf = new UnionFind(n);
            float tol = Math.Max(0f, options.CoordinateTolerance);

            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                var a = occurrences[i].Allocation;
                for (int j = i + 1; j < n; j++)
                {
                    var b = occurrences[j].Allocation;
                    if (b.CoordinateBias.X - a.CoordinateBias.X > tol)
                        break;

                    if (MathF.Abs(b.CoordinateBias.Y - a.CoordinateBias.Y) <= tol
                        && MathF.Abs(b.CoordinateScale.X - a.CoordinateScale.X) <= tol
                        && MathF.Abs(b.CoordinateScale.Y - a.CoordinateScale.Y) <= tol)
                    {
                        uf.Union(i, j);
                    }
                }
            }

            // Build exact-duplicate clusters.
            var clusterMap = new Dictionary<int, List<SlotOccurrence>>();
            for (int i = 0; i < n; i++)
            {
                int root = uf.Find(i);
                if (!clusterMap.TryGetValue(root, out var list))
                    clusterMap[root] = list = [];
                list.Add(occurrences[i]);
            }

            var clusters = new List<ExactCluster>(clusterMap.Count);
            foreach (var members in clusterMap.Values)
            {
                var distinctComponents = new HashSet<string>(
                    members.Select(m => m.Allocation.ComponentKey),
                    StringComparer.OrdinalIgnoreCase);

                var first = members[0];
                var bounds = LightmapRegionBounds.FromTransform(
                    first.Allocation.CoordinateScale,
                    first.Allocation.CoordinateBias,
                    atlasW,
                    atlasH);

                var cluster = new ExactCluster(members, distinctComponents, bounds);
                clusters.Add(cluster);

                if (distinctComponents.Count >= 2)
                {
                    rawExactConflicts.Add(new RawExactConflict(
                        first.Texture,
                        members.Select(m => m.Allocation).ToList()));
                }
            }

            if (clusters.Count < 2)
                return;

            // Sweep-line on MinU across clusters to detect potential overlaps without quadratic blowup.
            clusters.Sort((a, b) =>
            {
                int c = a.Bounds.MinU.CompareTo(b.Bounds.MinU);
                return c != 0 ? c : a.Bounds.MinV.CompareTo(b.Bounds.MinV);
            });

            bool hasPixelDims = atlasW > 0 && atlasH > 0;
            float minOverlapPx = Math.Max(0f, options.OverlapMinPixels);
            float minOverlapUv = Math.Max(0f, options.NormalizedOverlapTolerance);
            float pruneMarginU = hasPixelDims ? Math.Max(0f, (minOverlapPx - 1e-3f) / atlasW) : Math.Max(0f, minOverlapUv - 1e-6f);

            var active = new List<ExactCluster>();
            foreach (var curr in clusters)
            {
                ct.ThrowIfCancellationRequested();

                // Prune clusters whose MaxU cannot overlap curr.MinU by the required threshold.
                for (int k = active.Count - 1; k >= 0; k--)
                {
                    if (active[k].Bounds.MaxU <= curr.Bounds.MinU + pruneMarginU)
                        active.RemoveAt(k);
                }

                foreach (var other in active)
                {
                    float overlapU = MathF.Min(curr.Bounds.MaxU, other.Bounds.MaxU) - MathF.Max(curr.Bounds.MinU, other.Bounds.MinU);
                    if (overlapU <= 0f) continue;

                    float overlapV = MathF.Min(curr.Bounds.MaxV, other.Bounds.MaxV) - MathF.Max(curr.Bounds.MinV, other.Bounds.MinV);
                    if (overlapV <= 0f) continue;

                    float overlapPxX = hasPixelDims ? overlapU * atlasW : 0f;
                    float overlapPxY = hasPixelDims ? overlapV * atlasH : 0f;

                    bool significant = hasPixelDims
                        ? overlapPxX >= minOverlapPx - 1e-4f && overlapPxY >= minOverlapPx - 1e-4f
                        : overlapU >= minOverlapUv - 1e-6f && overlapV >= minOverlapUv - 1e-6f;

                    if (!significant) continue;

                    // Ensure at least two distinct placed component instances are involved (not merely LOD0 vs LOD1 of the same component).
                    if (!HasDistinctComponentPair(curr.DistinctComponents, other.DistinctComponents))
                        continue;

                    rawOverlapConflicts.Add(new RawOverlapConflict(
                        curr.Members[0].Texture,
                        other.Members.Select(m => m.Allocation).ToList(),
                        curr.Members.Select(m => m.Allocation).ToList(),
                        overlapPxX,
                        overlapPxY,
                        overlapU,
                        overlapV,
                        atlasW,
                        atlasH));
                }

                active.Add(curr);
            }
        }

        private static bool HasDistinctComponentPair(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count > 1 || b.Count > 1) return true;
            if (a.Count == 0 || b.Count == 0) return false;
            return !a.SetEquals(b);
        }

        private static List<LightmapConflictGroup> ConsolidateConflicts(
            List<RawExactConflict> rawExact,
            List<RawOverlapConflict> rawOverlap)
        {
            var groups = new List<LightmapConflictGroup>();

            // Consolidate exact duplicates sharing the exact same participating allocations across multiple texture slots.
            var exactByParticipants = new Dictionary<string, (List<LightmapAllocationRecord> Allocs, List<ResolvedTextureResource> Textures)>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in rawExact)
            {
                var ordered = item.Allocations
                    .OrderBy(a => a.PackageFileName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.ComponentUIndex)
                    .ThenBy(a => a.LodIndex)
                    .ToList();
                string key = string.Join("|", ordered.Select(a => a.AllocationKey));
                if (!exactByParticipants.TryGetValue(key, out var entry))
                {
                    exactByParticipants[key] = entry = (ordered, []);
                }

                if (entry.Textures.All(t => !string.Equals(t.CanonicalKey, item.Texture.CanonicalKey, StringComparison.OrdinalIgnoreCase)))
                    entry.Textures.Add(item.Texture);
            }

            var sortedExact = exactByParticipants.Values
                .OrderBy(e => e.Allocs[0].PackageFileName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Textures[0].ObjectName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.Allocs[0].ComponentUIndex)
                .ToList();

            int dupNum = 0;
            foreach (var (allocs, textures) in sortedExact)
            {
                dupNum++;
                textures.Sort((a, b) => a.SlotIndex != b.SlotIndex
                    ? a.SlotIndex.CompareTo(b.SlotIndex)
                    : string.Compare(a.ObjectName, b.ObjectName, StringComparison.OrdinalIgnoreCase));

                bool partialMatch = IsPartialMatch(allocs, textures);
                int w = textures.FirstOrDefault(t => t.Width > 0)?.Width ?? 0;
                int h = textures.FirstOrDefault(t => t.Height > 0)?.Height ?? 0;

                groups.Add(new LightmapConflictGroup(
                    $"DUP-{dupNum:D3}",
                    LightmapConflictType.ExactDuplicate,
                    textures,
                    partialMatch,
                    allocs,
                    [],
                    0f, 0f, 0f, 0f,
                    w, h));
            }

            // Consolidate potential overlaps sharing the exact same two allocation clusters across multiple texture slots.
            var overlapByPair = new Dictionary<string, ConsolidatedOverlapBuilder>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in rawOverlap)
            {
                var sideA = item.SideA
                    .OrderBy(a => a.PackageFileName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.ComponentUIndex)
                    .ThenBy(a => a.LodIndex)
                    .ToList();
                var sideB = item.SideB
                    .OrderBy(a => a.PackageFileName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.ComponentUIndex)
                    .ThenBy(a => a.LodIndex)
                    .ToList();

                string keyA = string.Join("|", sideA.Select(a => a.AllocationKey));
                string keyB = string.Join("|", sideB.Select(a => a.AllocationKey));
                if (string.Compare(keyA, keyB, StringComparison.OrdinalIgnoreCase) > 0)
                {
                    (sideA, sideB) = (sideB, sideA);
                    (keyA, keyB) = (keyB, keyA);
                }

                string pairKey = $"{keyA}||{keyB}";
                if (!overlapByPair.TryGetValue(pairKey, out var builder))
                {
                    overlapByPair[pairKey] = builder = new ConsolidatedOverlapBuilder(
                        sideA, sideB,
                        item.OverlapWidthPx, item.OverlapHeightPx,
                        item.OverlapWidthUv, item.OverlapHeightUv,
                        item.AtlasWidth, item.AtlasHeight);
                }

                if (builder.Textures.All(t => !string.Equals(t.CanonicalKey, item.Texture.CanonicalKey, StringComparison.OrdinalIgnoreCase)))
                    builder.Textures.Add(item.Texture);
            }

            var sortedOverlaps = overlapByPair.Values
                .OrderBy(b => b.SideA[0].PackageFileName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.Textures[0].ObjectName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(b => b.SideA[0].ComponentUIndex)
                .ToList();

            int ovlNum = 0;
            foreach (var b in sortedOverlaps)
            {
                ovlNum++;
                b.Textures.Sort((x, y) => x.SlotIndex != y.SlotIndex
                    ? x.SlotIndex.CompareTo(y.SlotIndex)
                    : string.Compare(x.ObjectName, y.ObjectName, StringComparison.OrdinalIgnoreCase));

                bool partialMatch = IsPartialMatch(b.SideA.Concat(b.SideB), b.Textures);
                groups.Add(new LightmapConflictGroup(
                    $"OVL-{ovlNum:D3}",
                    LightmapConflictType.PotentialOverlap,
                    b.Textures,
                    partialMatch,
                    b.SideA,
                    b.SideB,
                    b.OverlapWidthPx,
                    b.OverlapHeightPx,
                    b.OverlapWidthUv,
                    b.OverlapHeightUv,
                    b.AtlasWidth,
                    b.AtlasHeight));
            }

            return groups;
        }

        private static bool IsPartialMatch(IEnumerable<LightmapAllocationRecord> allocations, IReadOnlyList<ResolvedTextureResource> matchedTextures)
        {
            var matchedKeys = matchedTextures.Select(t => t.CanonicalKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var alloc in allocations)
            {
                foreach (var tex in alloc.Textures)
                {
                    if (tex.IdentityKind != TextureIdentityKind.Unresolved && !matchedKeys.Contains(tex.CanonicalKey))
                        return true;
                }
            }

            return false;
        }

        private static List<LightmapConflictRow> BuildConflictRows(List<LightmapConflictGroup> groups)
        {
            var rows = new List<LightmapConflictRow>();
            foreach (var group in groups)
            {
                int groupSize = group.DistinctComponentCount;
                string dimsText = group.AtlasWidth > 0 && group.AtlasHeight > 0
                    ? $"{group.AtlasWidth}x{group.AtlasHeight}"
                    : "Unknown";
                string matchedText = FormatTextureList(group.MatchedTextures, group.IsPartialTextureMatch);

                if (group.ConflictType == LightmapConflictType.ExactDuplicate)
                {
                    foreach (var alloc in group.PrimaryAllocations)
                    {
                        var others = group.PrimaryAllocations
                            .Where(other => !string.Equals(other.ComponentKey, alloc.ComponentKey, StringComparison.OrdinalIgnoreCase))
                            .Select(other => ToConflictingRef(other, group.AtlasWidth, group.AtlasHeight))
                            .ToList();

                        if (others.Count == 0) continue;

                        rows.Add(CreateRow(group, groupSize, alloc, matchedText, dimsText, others));
                    }
                }
                else
                {
                    foreach (var alloc in group.PrimaryAllocations)
                    {
                        var others = group.OverlappingAllocations
                            .Where(other => !string.Equals(other.ComponentKey, alloc.ComponentKey, StringComparison.OrdinalIgnoreCase))
                            .Select(other => ToConflictingRef(other, group.AtlasWidth, group.AtlasHeight))
                            .ToList();

                        if (others.Count == 0) continue;

                        rows.Add(CreateRow(group, groupSize, alloc, matchedText, dimsText, others));
                    }

                    foreach (var alloc in group.OverlappingAllocations)
                    {
                        var others = group.PrimaryAllocations
                            .Where(other => !string.Equals(other.ComponentKey, alloc.ComponentKey, StringComparison.OrdinalIgnoreCase))
                            .Select(other => ToConflictingRef(other, group.AtlasWidth, group.AtlasHeight))
                            .ToList();

                        if (others.Count == 0) continue;

                        rows.Add(CreateRow(group, groupSize, alloc, matchedText, dimsText, others));
                    }
                }
            }

            return rows;
        }

        private static LightmapConflictRow CreateRow(
            LightmapConflictGroup group,
            int groupSize,
            LightmapAllocationRecord alloc,
            string matchedText,
            string dimsText,
            List<ConflictingComponentReference> others)
        {
            var bounds = LightmapRegionBounds.FromTransform(alloc.CoordinateScale, alloc.CoordinateBias, group.AtlasWidth, group.AtlasHeight);
            string regionText = bounds.FormatSummary(alloc.CoordinateScale, alloc.CoordinateBias);
            string allTexText = string.Join(", ", alloc.Textures.Select(t => $"T{t.SlotIndex}:{t.ObjectName}"));

            return new LightmapConflictRow(
                group.GroupId,
                groupSize,
                group.ConflictType,
                alloc.PackageFilePath,
                alloc.PackageFileName,
                alloc.ActorName,
                alloc.ActorFullPath,
                alloc.ComponentName,
                alloc.ComponentFullPath,
                alloc.ComponentUIndex,
                alloc.StaticMeshName,
                alloc.StaticMeshFullPath,
                alloc.LodIndex,
                alloc.LightMapType,
                matchedText,
                group.IsPartialTextureMatch,
                allTexText,
                dimsText,
                alloc.CoordinateScale,
                alloc.CoordinateBias,
                regionText,
                group.OverlapDescription,
                FormatConflictingSummary(others, alloc.PackageFileName),
                others,
                group.MatchedTextures,
                alloc.Textures);
        }

        private static ConflictingComponentReference ToConflictingRef(LightmapAllocationRecord alloc, int atlasW, int atlasH)
        {
            var bounds = LightmapRegionBounds.FromTransform(alloc.CoordinateScale, alloc.CoordinateBias, atlasW, atlasH);
            return new ConflictingComponentReference(
                alloc.PackageFilePath,
                alloc.PackageFileName,
                alloc.ComponentUIndex,
                alloc.ActorName,
                alloc.ComponentName,
                alloc.ComponentFullPath,
                alloc.LodIndex,
                bounds.FormatSummary(alloc.CoordinateScale, alloc.CoordinateBias));
        }

        private static string FormatTextureList(IReadOnlyList<ResolvedTextureResource> textures, bool isPartial)
        {
            string names = string.Join(", ", textures.Select(t => t.ObjectName));
            if (isPartial)
            {
                string slots = string.Join("+", textures.Select(t => $"T{t.SlotIndex}").Distinct());
                return $"[{slots} only] {names}";
            }

            return names;
        }

        private static string FormatConflictingSummary(IReadOnlyList<ConflictingComponentReference> others, string currentPackageFileName)
        {
            const int maxListed = 3;
            var parts = new List<string>(Math.Min(maxListed, others.Count));
            for (int i = 0; i < others.Count && i < maxListed; i++)
            {
                var o = others[i];
                bool samePkg = string.Equals(o.PackageFileName, currentPackageFileName, StringComparison.OrdinalIgnoreCase);
                parts.Add(samePkg
                    ? $"#{o.ComponentUIndex} {o.ComponentName}"
                    : $"{o.PackageFileName} #{o.ComponentUIndex} {o.ComponentName}");
            }

            string joined = string.Join(", ", parts);
            if (others.Count > maxListed)
                joined += $" (+{others.Count - maxListed} more)";
            return joined;
        }

        private static CanonicalTextureInfo BuildExportCanonicalInfo(ExtractedTextureExport meta)
        {
            if (!string.IsNullOrWhiteSpace(meta.TfcName)
                && !meta.TfcName.Equals("None", StringComparison.OrdinalIgnoreCase)
                && meta.TopExternalMip is { DataOffset: >= 0, CompressedSize: > 0 } extMip)
            {
                string key = $"tfc:{meta.TfcName.ToLowerInvariant()}:{meta.TfcFileGuid:N}:{extMip.DataOffset}:{extMip.CompressedSize}:{meta.Width}x{meta.Height}";
                return new CanonicalTextureInfo(key, TextureIdentityKind.TfcStream);
            }

            if (meta.TextureGuid != Guid.Empty)
            {
                string key = $"guid:{meta.TextureGuid:N}:{meta.Width}x{meta.Height}";
                return new CanonicalTextureInfo(key, TextureIdentityKind.TextureGuid);
            }

            return new CanonicalTextureInfo($"local:{meta.SourcePackageKey}#{meta.UIndex}", TextureIdentityKind.PackageLocal);
        }

        private void RegisterExportLookup(string packageNameNoExt, ExtractedTextureExport texMeta)
        {
            var key = (packageNameNoExt, texMeta.InstancedFullPath);
            if (!exportTexturesByLookup.TryGetValue(key, out var list))
                exportTexturesByLookup[key] = list = [];
            list.Add(texMeta);
        }

        private Dictionary<int, ExportEntry> BuildCollectionOwnerMap(IMEPackage package, string fileName, CancellationToken ct)
        {
            var map = new Dictionary<int, ExportEntry>();
            foreach (var export in package.Exports)
            {
                ct.ThrowIfCancellationRequested();
                if (export.ClassName != "StaticMeshCollectionActor" || export.IsDefaultObject) continue;
                try
                {
                    var collection = ObjectBinary.From<StaticMeshCollectionActor>(export);
                    if (collection.Components == null) continue;
                    foreach (int uIndex in collection.Components)
                    {
                        if (uIndex > 0)
                            map.TryAdd(uIndex, export);
                    }
                }
                catch (Exception ex)
                {
                    diagnostics.Add(new LightmapAuditDiagnostic(
                        LightmapAuditDiagnosticKind.ParseError,
                        fileName,
                        export.InstancedFullPath,
                        export.UIndex,
                        $"Failed to parse StaticMeshCollectionActor binary: {ex.Message}"));
                }
            }

            return map;
        }

        private static bool IsAuditableStaticMeshComponent(ExportEntry export)
        {
            if (export.ClassName is not ("StaticMeshComponent" or "SplineMeshComponent"))
                return false;
            if (export.IsDefaultObject)
                return false;
            if (export.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.ClassDefaultObject)
                || export.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.ArchetypeObject))
                return false;
            return true;
        }

        private static ExportEntry ResolveOwnerActor(ExportEntry component, Dictionary<int, ExportEntry> collectionOwners)
        {
            if (collectionOwners.TryGetValue(component.UIndex, out var collectionActor))
                return collectionActor;
            if (component.Parent is ExportEntry parent)
                return parent;
            return null;
        }

        private static (string Name, string FullPath) ResolveStaticMesh(IMEPackage package, ExportEntry component)
        {
            var visited = new HashSet<int>();
            ExportEntry current = component;
            while (current != null && visited.Add(current.UIndex))
            {
                try
                {
                    var prop = current.GetProperty<ObjectProperty>("StaticMesh");
                    if (prop != null && prop.Value != 0)
                    {
                        var entry = package.GetEntry(prop.Value);
                        if (entry != null)
                            return (entry.ObjectName.Instanced, entry.InstancedFullPath);
                        return ($"Invalid#{prop.Value}", $"Invalid#{prop.Value}");
                    }
                }
                catch (Exception)
                {
                    break;
                }

                current = current.Archetype as ExportEntry;
            }

            return ("(None)", "");
        }

        private static bool TryExtract2DLightMap(
            LightMap lightMap,
            out Vector2 scale,
            out Vector2 bias,
            out List<(int SlotIndex, int UIndex)> textureSlots)
        {
            scale = default;
            bias = default;
            textureSlots = null;

            switch (lightMap)
            {
                case LightMap_2D lm2d:
                    scale = lm2d.CoordinateScale;
                    bias = lm2d.CoordinateBias;
                    textureSlots = new List<(int, int)>(4);
                    if (lm2d.Texture1 != 0) textureSlots.Add((1, lm2d.Texture1));
                    if (lm2d.Texture2 != 0) textureSlots.Add((2, lm2d.Texture2));
                    if (lm2d.Texture3 != 0) textureSlots.Add((3, lm2d.Texture3));
                    if (lm2d.Texture4 != 0) textureSlots.Add((4, lm2d.Texture4));
                    return true;

                case LightMap_4or6 lm46:
                    scale = lm46.CoordinateScale;
                    bias = lm46.CoordinateBias;
                    textureSlots = new List<(int, int)>(3);
                    if (lm46.Texture1 != 0) textureSlots.Add((1, lm46.Texture1));
                    if (lm46.Texture2 != 0) textureSlots.Add((2, lm46.Texture2));
                    if (lm46.Texture3 != 0) textureSlots.Add((3, lm46.Texture3));
                    return true;

                default:
                    return false;
            }
        }

        private static bool IsValidTransform(Vector2 scale, Vector2 bias) =>
            float.IsFinite(scale.X) && float.IsFinite(scale.Y)
            && float.IsFinite(bias.X) && float.IsFinite(bias.Y)
            && MathF.Abs(scale.X) > 0f && MathF.Abs(scale.Y) > 0f;

        private ExtractedTextureExport ExtractTextureExport(
            IMEPackage package,
            string packageKey,
            string fileName,
            string packageNameNoExt,
            ExportEntry texExport)
        {
            int width = 0, height = 0;
            string tfcName = null;
            Guid tfcFileGuid = Guid.Empty;
            Guid textureGuid = Guid.Empty;
            TfcMipSignature? topExternalMip = null;

            try
            {
                var props = texExport.GetProperties();
                width = props.GetProp<IntProperty>("SizeX")?.Value ?? 0;
                height = props.GetProp<IntProperty>("SizeY")?.Value ?? 0;
                tfcName = props.GetProp<NameProperty>("TextureFileCacheName")?.Value.Name;
                if (props.GetProp<StructProperty>("TFCFileGuid") is { } tfcGuidProp)
                    tfcFileGuid = CommonStructs.GetGuid(tfcGuidProp);
            }
            catch (Exception ex)
            {
                diagnostics.Add(new LightmapAuditDiagnostic(
                    LightmapAuditDiagnosticKind.ParseError,
                    fileName,
                    texExport.InstancedFullPath,
                    texExport.UIndex,
                    $"Failed to read texture properties: {ex.Message}"));
            }

            try
            {
                var ut2d = ObjectBinary.From<UTexture2D>(texExport);
                textureGuid = ut2d.TextureGuid;
                if (ut2d.Mips != null)
                {
                    foreach (var mip in ut2d.Mips)
                    {
                        if (mip.StorageType == StorageTypes.empty)
                            continue;

                        if (width <= 0 && mip.SizeX > 0) width = mip.SizeX;
                        if (height <= 0 && mip.SizeY > 0) height = mip.SizeY;

                        bool isExternal = ((int)mip.StorageType & (int)StorageFlags.externalFile) != 0;
                        if (isExternal && topExternalMip == null && mip.DataOffset >= 0 && mip.CompressedSize > 0)
                        {
                            topExternalMip = new TfcMipSignature(
                                mip.DataOffset,
                                mip.CompressedSize,
                                mip.UncompressedSize,
                                mip.SizeX,
                                mip.SizeY);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Texture binary might be empty or stubbed in synthetic fixtures; properties still work.
            }

            return new ExtractedTextureExport(
                packageKey,
                fileName,
                packageNameNoExt,
                texExport.UIndex,
                texExport.ObjectName.Instanced,
                texExport.InstancedFullPath,
                width,
                height,
                textureGuid,
                tfcName,
                tfcFileGuid,
                topExternalMip);
        }

        private static ExtractedTextureImport ExtractTextureImport(string packageKey, string fileName, ImportEntry import)
        {
            // Walk up to the root package entry of the import chain.
            IEntry root = import;
            while (root.Parent != null)
                root = root.Parent;

            string rootPackage = root != import ? root.ObjectName.Instanced : "";
            string fullPath = import.InstancedFullPath;
            string innerPath = "";
            if (!string.IsNullOrEmpty(rootPackage)
                && fullPath.StartsWith(rootPackage + ".", StringComparison.OrdinalIgnoreCase))
            {
                innerPath = fullPath[(rootPackage.Length + 1)..];
            }

            return new ExtractedTextureImport(
                packageKey,
                fileName,
                import.UIndex,
                import.ObjectName.Instanced,
                fullPath,
                rootPackage,
                innerPath);
        }

        private void IncrementTypeCount(ELightMapType type) =>
            lightMapTypeCounts[type] = lightMapTypeCounts.GetValueOrDefault(type) + 1;
    }

    private sealed record ExtractedTextureExport(
        string SourcePackageKey,
        string SourcePackageFileName,
        string SourcePackageNameNoExt,
        int UIndex,
        string ObjectName,
        string InstancedFullPath,
        int Width,
        int Height,
        Guid TextureGuid,
        string TfcName,
        Guid TfcFileGuid,
        TfcMipSignature? TopExternalMip);

    private sealed record ExtractedTextureImport(
        string SourcePackageKey,
        string SourcePackageFileName,
        int UIndex,
        string ObjectName,
        string InstancedFullPath,
        string RootPackageName,
        string InnerPath);

    private readonly record struct CanonicalTextureInfo(string CanonicalKey, TextureIdentityKind IdentityKind);

    private sealed record PendingTextureSlot(
        int SlotIndex,
        int RawUIndex,
        ExtractedTextureExport ExportMeta,
        ExtractedTextureImport ImportMeta,
        bool IsInvalid);

    private sealed record PendingAllocation(
        string PackageKey,
        string PackageFilePath,
        string PackageFileName,
        int ComponentUIndex,
        string ComponentName,
        string ComponentFullPath,
        string ActorName,
        string ActorFullPath,
        string ActorClassName,
        int ActorUIndex,
        string StaticMeshName,
        string StaticMeshFullPath,
        int LodIndex,
        ELightMapType LightMapType,
        Vector2 CoordinateScale,
        Vector2 CoordinateBias,
        List<PendingTextureSlot> Slots);

    private sealed record SlotOccurrence(LightmapAllocationRecord Allocation, ResolvedTextureResource Texture);

    private sealed record ExactCluster(
        List<SlotOccurrence> Members,
        HashSet<string> DistinctComponents,
        LightmapRegionBounds Bounds);

    private sealed record RawExactConflict(
        ResolvedTextureResource Texture,
        List<LightmapAllocationRecord> Allocations);

    private sealed record RawOverlapConflict(
        ResolvedTextureResource Texture,
        List<LightmapAllocationRecord> SideA,
        List<LightmapAllocationRecord> SideB,
        float OverlapWidthPx,
        float OverlapHeightPx,
        float OverlapWidthUv,
        float OverlapHeightUv,
        int AtlasWidth,
        int AtlasHeight);

    private sealed class ConsolidatedOverlapBuilder(
        List<LightmapAllocationRecord> sideA,
        List<LightmapAllocationRecord> sideB,
        float overlapWidthPx,
        float overlapHeightPx,
        float overlapWidthUv,
        float overlapHeightUv,
        int atlasWidth,
        int atlasHeight)
    {
        public List<LightmapAllocationRecord> SideA { get; } = sideA;
        public List<LightmapAllocationRecord> SideB { get; } = sideB;
        public List<ResolvedTextureResource> Textures { get; } = [];
        public float OverlapWidthPx { get; } = overlapWidthPx;
        public float OverlapHeightPx { get; } = overlapHeightPx;
        public float OverlapWidthUv { get; } = overlapWidthUv;
        public float OverlapHeightUv { get; } = overlapHeightUv;
        public int AtlasWidth { get; } = atlasWidth;
        public int AtlasHeight { get; } = atlasHeight;
    }

    private sealed class PackagePathComparer : IEqualityComparer<(string PackageNameNoExt, string InnerPath)>
    {
        public static readonly PackagePathComparer Instance = new();

        public bool Equals((string PackageNameNoExt, string InnerPath) x, (string PackageNameNoExt, string InnerPath) y) =>
            string.Equals(x.PackageNameNoExt, y.PackageNameNoExt, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.InnerPath, y.InnerPath, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string PackageNameNoExt, string InnerPath) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.PackageNameNoExt ?? ""),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.InnerPath ?? ""));
    }

    private sealed class UnionFind
    {
        private readonly int[] parent;
        private readonly int[] rank;

        public UnionFind(int count)
        {
            parent = new int[count];
            rank = new int[count];
            for (int i = 0; i < count; i++) parent[i] = i;
        }

        public int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        public void Union(int a, int b)
        {
            int ra = Find(a);
            int rb = Find(b);
            if (ra == rb) return;
            if (rank[ra] < rank[rb]) (ra, rb) = (rb, ra);
            parent[rb] = ra;
            if (rank[ra] == rank[rb]) rank[ra]++;
        }
    }
}

/// <summary>Exports <see cref="LightmapAuditReport"/> rows to RFC 4180 CSV.</summary>
public static class LightmapAllocationAuditCsvExporter
{
    private static readonly string[] Headers =
    [
        "ConflictType",
        "GroupId",
        "GroupSize",
        "Package",
        "PackagePath",
        "Actor",
        "Component",
        "ComponentPath",
        "ExportIndex",
        "StaticMesh",
        "StaticMeshPath",
        "LOD",
        "LightMapType",
        "MatchedLightmapTextures",
        "PartialTextureMatch",
        "AllLightmapTextures",
        "AtlasDimensions",
        "CoordinateScaleX",
        "CoordinateScaleY",
        "CoordinateBiasX",
        "CoordinateBiasY",
        "AtlasRegion",
        "OverlapRegion",
        "ConflictingComponents"
    ];

    public static string ToCsv(IEnumerable<LightmapConflictRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Headers));
        foreach (var row in rows)
        {
            string conflictingFull = string.Join("; ", row.ConflictingComponents.Select(c => c.DisplayLabel));
            string[] fields =
            [
                row.ConflictTypeDisplay,
                row.GroupId,
                row.GroupSize.ToString(CultureInfo.InvariantCulture),
                row.PackageFileName,
                row.PackageFilePath,
                row.ActorName,
                row.ComponentName,
                row.ComponentFullPath,
                row.ExportIndex.ToString(CultureInfo.InvariantCulture),
                row.StaticMeshName,
                row.StaticMeshFullPath,
                row.LodIndex.ToString(CultureInfo.InvariantCulture),
                row.LightMapType.ToString(),
                row.MatchedLightmapTextures,
                row.IsPartialTextureMatch ? "Yes" : "No",
                row.AllLightmapTextures,
                row.AtlasDimensions,
                row.CoordinateScale.X.ToString("G9", CultureInfo.InvariantCulture),
                row.CoordinateScale.Y.ToString("G9", CultureInfo.InvariantCulture),
                row.CoordinateBias.X.ToString("G9", CultureInfo.InvariantCulture),
                row.CoordinateBias.Y.ToString("G9", CultureInfo.InvariantCulture),
                row.AtlasRegion,
                row.OverlapRegion,
                conflictingFull
            ];

            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(EscapeCsv(fields[i]));
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteCsv(string filePath, IEnumerable<LightmapConflictRow> rows) =>
        File.WriteAllText(filePath, ToCsv(rows), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0) return value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
