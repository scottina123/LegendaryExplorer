using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;

namespace LegendaryExplorerCore.Textures
{
    public enum TFCCompactStrategy
    {
        /// <summary>
        /// Relocates chunks from the tail of the TFC into earlier interior gaps (or slides the tail down),
        /// minimizing the number of PCC files whose offsets must be updated.
        /// </summary>
        TailPack,

        /// <summary>
        /// Packs all live chunks contiguously starting at offset 16 for maximum size reduction,
        /// updating only the PCC files whose offsets changed.
        /// </summary>
        FullCompact
    }

    public sealed class TFCChunkReference
    {
        public string PackagePath { get; init; }
        public int ExportUIndex { get; init; }
        public string ExportPath { get; init; }
        public string ObjectName { get; init; }
        public string ClassName { get; init; }
        /// <summary>Index into <see cref="UTexture2D.Mips"/>, or -1 for <see cref="TextureMovie"/>.</summary>
        public int MipIndex { get; init; }
        public bool IsMovie { get; init; }
        public StorageTypes StorageType { get; init; }
        public long Offset { get; init; }
        public int Length { get; init; }
        public int UncompressedSize { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public string PixelFormat { get; init; }
        public MEGame Game { get; init; }
        public bool HasGuidProperty { get; init; }
        public bool GuidMatches { get; init; }
    }

    public sealed class TFCPhysicalChunk
    {
        public long Offset { get; init; }
        public int Length { get; init; }
        public long End => Offset + Length;
        public bool IsMovie { get; init; }
        public List<TFCChunkReference> References { get; init; } = [];
    }

    public sealed class TFCTextureMipSpan
    {
        public int MipIndex { get; init; }
        public long Offset { get; init; }
        public int CompressedSize { get; init; }
        public int UncompressedSize { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public StorageTypes StorageType { get; init; }
    }

    public sealed class TFCPackageReference
    {
        public string PackagePath { get; init; }
        public string PackageFileName => Path.GetFileName(PackagePath);
        public int ExportUIndex { get; init; }
        public string ExportPath { get; init; }
        public bool HasGuidProperty { get; init; }
        public bool GuidMatches { get; init; }
        public string GuidStatus => !HasGuidProperty ? "No GUID" : (GuidMatches ? "OK" : "GUID Mismatch");
        public string OffsetsSummary { get; init; }
        public MEGame Game { get; init; }
    }

    public sealed class TFCTextureEntry
    {
        public string ObjectName { get; init; }
        public string InstancedFullPath { get; init; }
        public string ClassName { get; init; }
        public bool IsMovie { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public string DimensionsDisplay => IsMovie ? "Movie (Bink)" : $"{Width}x{Height}";
        public string PixelFormat { get; init; }
        public MEGame Game { get; init; }
        public List<TFCTextureMipSpan> Mips { get; init; } = [];
        public List<TFCPackageReference> References { get; init; } = [];
        public int TfcMipCount => Mips.Count;
        public long TotalTfcBytes => Mips.Sum(m => (long)m.CompressedSize);
        public long FirstOffset => Mips.Count > 0 ? Mips.Min(m => m.Offset) : 0;
        public string FirstOffsetHex => $"0x{FirstOffset:X8}";
        public int ReferenceCount => References.Count;
        public bool HasGuidMismatch => References.Any(r => r.HasGuidProperty && !r.GuidMatches);
        public string StatusText => HasGuidMismatch ? "GUID Mismatch" : "OK";
        public TFCPackageReference PrimaryReference =>
            References.FirstOrDefault(r => r.GuidMatches) ?? References.FirstOrDefault();
    }

    public sealed class TFCUnusedRegion
    {
        public long Offset { get; init; }
        public long Length { get; init; }
        public long End => Offset + Length;
        public bool IsTrailing { get; init; }
        public long NonZeroBytes { get; init; }
    }

    public sealed class TFCScanWarning
    {
        public string PackagePath { get; init; }
        public string Message { get; init; }
    }

    public sealed class TFCScanResult
    {
        public const int HeaderSize = 16;

        public string TfcPath { get; init; }
        public string TfcName { get; init; }
        public Guid TfcGuid { get; init; }
        public long FileSize { get; init; }
        public List<string> ScannedFolders { get; init; } = [];
        public int ScannedPackageCount { get; init; }
        public MEGame DetectedGame { get; init; }
        public List<TFCTextureEntry> Textures { get; init; } = [];
        public List<TFCPhysicalChunk> PhysicalChunks { get; init; } = [];
        public List<TFCUnusedRegion> UnusedRegions { get; init; } = [];
        public List<TFCScanWarning> Warnings { get; init; } = [];
        public bool HasOverlappingChunks { get; init; }
        public bool HasUnreadablePackages { get; init; }
        public bool HasGuidMismatches => Textures.Any(t => t.HasGuidMismatch);

        public long EndOfUsedData => PhysicalChunks.Count > 0
            ? Math.Max(HeaderSize, PhysicalChunks.Max(c => c.End))
            : HeaderSize;

        public long TrailingUnusedBytes => UnusedRegions.Where(r => r.IsTrailing).Sum(r => r.Length);
        public long InteriorUnusedBytes => UnusedRegions.Where(r => !r.IsTrailing).Sum(r => r.Length);
        public long InteriorNonZeroUnusedBytes => UnusedRegions.Where(r => !r.IsTrailing).Sum(r => r.NonZeroBytes);
        public int InteriorGapCount => UnusedRegions.Count(r => !r.IsTrailing);
        public long TotalUnusedBytes => TrailingUnusedBytes + InteriorUnusedBytes;
        public long UsedBytes => Math.Max(0, FileSize - TotalUnusedBytes);
    }

    public sealed class TFCCleanResult
    {
        public long OriginalSize { get; init; }
        public long NewSize { get; init; }
        public long TruncatedBytes => Math.Max(0, OriginalSize - NewSize);
        public long ZeroedInteriorBytes { get; init; }
        public string BackupTfcPath { get; init; }
        public List<string> UpdatedTocFiles { get; init; } = [];
    }

    public sealed class TFCChunkPlacement
    {
        public TFCPhysicalChunk Chunk { get; init; }
        public long OldOffset => Chunk.Offset;
        public long NewOffset { get; init; }
        public int Length => Chunk.Length;
        public bool IsDeduplicatedAlias { get; init; }
        public bool Moved => NewOffset != OldOffset;
    }

    public sealed class TFCCompactPlan
    {
        public TFCCompactStrategy Strategy { get; init; }
        public bool Deduplicated { get; init; }
        public long OriginalSize { get; init; }
        public long NewSize { get; init; }
        public long BytesSaved => Math.Max(0, OriginalSize - NewSize);
        public int TotalChunkCount { get; init; }
        public int MovedChunkCount { get; init; }
        public int DeduplicatedChunkCount { get; init; }
        public List<TFCChunkPlacement> Placements { get; init; } = [];
        public List<string> AffectedPackages { get; init; } = [];
        public int TotalScannedPackages { get; init; }
        public long RemainingInteriorUnusedBytes { get; init; }
    }

    public sealed class TFCCompactResult
    {
        public TFCCompactStrategy Strategy { get; init; }
        public long OriginalSize { get; init; }
        public long NewSize { get; init; }
        public long BytesSaved => Math.Max(0, OriginalSize - NewSize);
        public int MovedChunkCount { get; init; }
        public int ModifiedPackageCount { get; init; }
        public List<string> ModifiedPackages { get; init; } = [];
        public string BackupTfcPath { get; init; }
        public List<string> BackupPackagePaths { get; init; } = [];
        public List<string> UpdatedTocFiles { get; init; } = [];
    }

    public sealed class TFCBatchExtractResult
    {
        public int ExtractedCount { get; init; }
        public List<(string TextureName, string Error)> Failures { get; init; } = [];
    }

    /// <summary>
    /// Core analysis, extraction, no-PCC-edit cleanup, and minimal-impact in-place compaction engine for TFC files.
    /// </summary>
    public static class TFCEditorService
    {
        private const int IoBufferSize = 64 * 1024;
        private const int CopyBufferSize = 256 * 1024;

        /// <summary>
        /// Infers the default primary folder (live DLC root or containing folder) to scan when opening a TFC file.
        /// </summary>
        public static string DetectDefaultScanFolder(string tfcPath)
        {
            if (string.IsNullOrWhiteSpace(tfcPath))
                return null;

            string dir = Path.GetDirectoryName(Path.GetFullPath(tfcPath));
            if (string.IsNullOrEmpty(dir))
                return null;

            string dirName = Path.GetFileName(dir);
            if (dirName.Equals("CookedPCConsole", StringComparison.OrdinalIgnoreCase) ||
                dirName.Equals("CookedPC", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent))
                {
                    string parentName = Path.GetFileName(parent);
                    if (parentName.StartsWith("DLC_", StringComparison.OrdinalIgnoreCase) ||
                        File.Exists(Path.Combine(dir, "Mount.dlc")) ||
                        File.Exists(Path.Combine(parent, "PCConsoleTOC.bin")))
                    {
                        return parent;
                    }
                }
            }

            return dir;
        }

        /// <summary>
        /// Infers all default folders to scan for a TFC file: its primary DLC/containing folder, plus any
        /// sibling installed <c>DLC_MOD_*</c> folders in the same parent directory (e.g. multi-part DLCs
        /// like Project Variety 1/2/3 and installed compatibility patches that cross-reference each other's TFCs).
        /// </summary>
        public static List<string> DetectDefaultScanFolders(string tfcPath)
        {
            var result = new List<string>();
            string primary = DetectDefaultScanFolder(tfcPath);
            if (string.IsNullOrEmpty(primary))
                return result;

            result.Add(primary);

            string primaryName = Path.GetFileName(primary);
            if (primaryName.StartsWith("DLC_", StringComparison.OrdinalIgnoreCase))
            {
                string dlcParent = Path.GetDirectoryName(primary);
                if (!string.IsNullOrEmpty(dlcParent) && Directory.Exists(dlcParent))
                {
                    try
                    {
                        foreach (string sibling in Directory.EnumerateDirectories(dlcParent)
                                     .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                        {
                            if (string.Equals(sibling, primary, StringComparison.OrdinalIgnoreCase))
                                continue;
                            string siblingName = Path.GetFileName(sibling);
                            if (siblingName.StartsWith("DLC_MOD_", StringComparison.OrdinalIgnoreCase))
                            {
                                result.Add(sibling);
                            }
                        }
                    }
                    catch
                    {
                        // Best-effort sibling discovery
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Returns true if the TFC appears to be an official BioWare basegame or official DLC TFC.
        /// </summary>
        public static bool IsOfficialOrBasegameTfc(string tfcPath, MEGame detectedGame)
        {
            if (string.IsNullOrWhiteSpace(tfcPath))
                return false;

            string tfcName = Path.GetFileNameWithoutExtension(tfcPath);
            IEnumerable<MEGame> gamesToCheck = detectedGame != MEGame.Unknown
                ? [detectedGame]
                : [MEGame.LE3, MEGame.LE2, MEGame.LE1, MEGame.ME3, MEGame.ME2];

            foreach (MEGame game in gamesToCheck)
            {
                if (game is MEGame.ME1 or MEGame.UDK or MEGame.Unknown)
                    continue;

                var basegameTfcs = MEDirectories.BasegameTFCs(game);
                if (basegameTfcs != null && basegameTfcs.Any(x => x.Equals(tfcName, StringComparison.OrdinalIgnoreCase)))
                    return true;

                var officialDlcs = MEDirectories.OfficialDLC(game);
                if (officialDlcs != null)
                {
                    foreach (string dlc in officialDlcs)
                    {
                        if (tfcName.Contains(dlc, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Scans all package files in <paramref name="scanFolders"/> to discover every texture and movie
        /// referencing <paramref name="tfcPath"/>, along with exact used and unused byte ranges.
        /// </summary>
        public static TFCScanResult ScanTfc(
            string tfcPath,
            IEnumerable<string> scanFolders,
            Action<string, int, int> progress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(tfcPath) || !File.Exists(tfcPath))
                throw new FileNotFoundException("TFC file not found.", tfcPath);

            string fullTfcPath = Path.GetFullPath(tfcPath);
            string tfcName = Path.GetFileNameWithoutExtension(fullTfcPath);

            Guid tfcGuid;
            long fileSize;
            using (var fs = new FileStream(fullTfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fileSize = fs.Length;
                if (fileSize < TFCScanResult.HeaderSize)
                    throw new InvalidDataException($"'{Path.GetFileName(fullTfcPath)}' is smaller than the 16-byte TFC GUID header ({fileSize} bytes).");
                tfcGuid = fs.ReadGuid();
            }

            var normalizedFolders = new List<string>();
            var warnings = new ConcurrentBag<TFCScanWarning>();
            var seenFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string rawFolder in scanFolders ?? [])
            {
                if (string.IsNullOrWhiteSpace(rawFolder))
                    continue;
                string normalized = Path.GetFullPath(rawFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!seenFolders.Add(normalized))
                    continue;
                if (!Directory.Exists(normalized))
                {
                    warnings.Add(new TFCScanWarning { PackagePath = normalized, Message = "Scan folder does not exist." });
                    continue;
                }
                normalizedFolders.Add(normalized);
            }

            progress?.Invoke("Enumerating package files...", 0, 0);

            var packagePaths = new List<string>();
            var seenPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in normalizedFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
                    {
                        if (!file.RepresentsPackageFilePath())
                            continue;
                        string fullPkg = Path.GetFullPath(file);
                        if (seenPackages.Add(fullPkg))
                            packagePaths.Add(fullPkg);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add(new TFCScanWarning { PackagePath = folder, Message = $"Failed to enumerate folder: {ex.Message}" });
                }
            }

            var validRefs = new ConcurrentBag<TFCChunkReference>();
            var detectedGames = new ConcurrentDictionary<MEGame, int>();
            int unreadablePackages = 0;
            int totalPackages = packagePaths.Count;
            int scannedCount = 0;
            int lastReported = 0;
            object progressLock = new();

            progress?.Invoke($"Scanning {totalPackages} package(s)...", 0, totalPackages);

            Parallel.ForEach(
                packagePaths,
                new ParallelOptions { CancellationToken = cancellationToken },
                packagePath =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using IMEPackage package = MEPackageHandler.UnsafePartialLoad(
                            packagePath,
                            e => e.IsTexture() || e.ClassName == "TextureMovie");

                        if (package.Game != MEGame.Unknown)
                            detectedGames.AddOrUpdate(package.Game, 1, (_, c) => c + 1);

                        if (package.Game > MEGame.ME1)
                        {
                            ScanPackageExports(package, packagePath, tfcName, tfcGuid, fileSize, validRefs, warnings);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref unreadablePackages);
                        warnings.Add(new TFCScanWarning
                        {
                            PackagePath = packagePath,
                            Message = $"Could not read package: {ex.Message}"
                        });
                    }

                    int done = Interlocked.Increment(ref scannedCount);
                    if (progress != null && (done == totalPackages || done % 8 == 0))
                    {
                        lock (progressLock)
                        {
                            if (done > lastReported)
                            {
                                lastReported = done;
                                progress.Invoke($"Scanning packages ({done}/{totalPackages})...", done, totalPackages);
                            }
                        }
                    }
                });

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Invoke("Analyzing TFC layout...", totalPackages, totalPackages);

            var allRefs = validRefs.ToList();
            var physicalChunks = BuildPhysicalChunks(allRefs, out bool hasOverlappingChunks, warnings);
            var unusedRegions = BuildUnusedRegions(fullTfcPath, fileSize, physicalChunks, cancellationToken);
            var textures = BuildTextureEntries(allRefs);

            MEGame detectedGame = detectedGames.Count > 0
                ? detectedGames.OrderByDescending(kv => kv.Value).First().Key
                : MEGame.Unknown;

            return new TFCScanResult
            {
                TfcPath = fullTfcPath,
                TfcName = tfcName,
                TfcGuid = tfcGuid,
                FileSize = fileSize,
                ScannedFolders = normalizedFolders,
                ScannedPackageCount = totalPackages,
                DetectedGame = detectedGame,
                Textures = textures,
                PhysicalChunks = physicalChunks,
                UnusedRegions = unusedRegions,
                Warnings = warnings.OrderBy(w => w.PackagePath, StringComparer.OrdinalIgnoreCase).ToList(),
                HasOverlappingChunks = hasOverlappingChunks,
                HasUnreadablePackages = unreadablePackages > 0
            };
        }

        private static void ScanPackageExports(
            IMEPackage package,
            string packagePath,
            string tfcName,
            Guid tfcGuid,
            long fileSize,
            ConcurrentBag<TFCChunkReference> validRefs,
            ConcurrentBag<TFCScanWarning> warnings)
        {
            foreach (ExportEntry export in package.Exports)
            {
                if (export.IsDefaultObject || !export.IsDataLoaded())
                    continue;

                bool isTex = export.IsTexture();
                bool isMovie = !isTex && export.ClassName == "TextureMovie";
                if (!isTex && !isMovie)
                    continue;

                PropertyCollection props;
                try
                {
                    props = export.GetProperties();
                }
                catch (Exception ex)
                {
                    warnings.Add(new TFCScanWarning
                    {
                        PackagePath = packagePath,
                        Message = $"Failed to parse properties on {export.InstancedFullPath} (#{export.UIndex}): {ex.Message}"
                    });
                    continue;
                }

                string exportTfcName = props.GetProp<NameProperty>("TextureFileCacheName")?.Value.Name;
                if (!string.Equals(exportTfcName, tfcName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var guidProp = props.GetProp<StructProperty>("TFCFileGuid");
                bool hasGuid = guidProp != null;
                bool guidMatches = !hasGuid || CommonStructs.GetGuid(guidProp) == tfcGuid;

                if (isTex)
                {
                    UTexture2D binary;
                    try
                    {
                        binary = ObjectBinary.From<UTexture2D>(export);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add(new TFCScanWarning
                        {
                            PackagePath = packagePath,
                            Message = $"Failed to read Texture2D binary on {export.InstancedFullPath} (#{export.UIndex}): {ex.Message}"
                        });
                        continue;
                    }

                    string format = props.GetProp<EnumProperty>("Format")?.Value.Name ?? "Unknown";
                    int texWidth = props.GetProp<IntProperty>("SizeX")?.Value ?? 0;
                    int texHeight = props.GetProp<IntProperty>("SizeY")?.Value ?? 0;

                    for (int mipIndex = 0; mipIndex < binary.Mips.Count; mipIndex++)
                    {
                        var mip = binary.Mips[mipIndex];
                        if (mip.StorageType == StorageTypes.empty || mip.IsLocallyStored)
                            continue;

                        if (((int)mip.StorageType & (int)StorageFlags.externalFile) == 0)
                            continue;

                        int byteLength = mip.StorageType == StorageTypes.extUnc
                            ? (mip.UncompressedSize > 0 ? mip.UncompressedSize : mip.CompressedSize)
                            : mip.CompressedSize;

                        long offset = mip.DataOffset;
                        if (offset < TFCScanResult.HeaderSize || byteLength <= 0 || offset + byteLength > fileSize)
                        {
                            warnings.Add(new TFCScanWarning
                            {
                                PackagePath = packagePath,
                                Message = $"Out-of-bounds mip offset on {export.InstancedFullPath} (#{export.UIndex}, mip {mipIndex}): offset 0x{offset:X}, size {byteLength} (TFC size {fileSize})."
                            });
                            continue;
                        }

                        validRefs.Add(new TFCChunkReference
                        {
                            PackagePath = packagePath,
                            ExportUIndex = export.UIndex,
                            ExportPath = export.InstancedFullPath,
                            ObjectName = export.ObjectName.Instanced,
                            ClassName = export.ClassName,
                            MipIndex = mipIndex,
                            IsMovie = false,
                            StorageType = mip.StorageType,
                            Offset = offset,
                            Length = byteLength,
                            UncompressedSize = mip.UncompressedSize,
                            Width = mip.SizeX > 0 ? mip.SizeX : texWidth,
                            Height = mip.SizeY > 0 ? mip.SizeY : texHeight,
                            PixelFormat = format,
                            Game = package.Game,
                            HasGuidProperty = hasGuid,
                            GuidMatches = guidMatches
                        });
                    }
                }
                else
                {
                    TextureMovie movie;
                    try
                    {
                        movie = ObjectBinary.From<TextureMovie>(export);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add(new TFCScanWarning
                        {
                            PackagePath = packagePath,
                            Message = $"Failed to read TextureMovie binary on {export.InstancedFullPath} (#{export.UIndex}): {ex.Message}"
                        });
                        continue;
                    }

                    if (!movie.IsExternal || movie.DataSize <= 0)
                        continue;

                    long offset = movie.DataOffset;
                    if (offset < TFCScanResult.HeaderSize || offset + movie.DataSize > fileSize)
                    {
                        warnings.Add(new TFCScanWarning
                        {
                            PackagePath = packagePath,
                            Message = $"Out-of-bounds TextureMovie offset on {export.InstancedFullPath} (#{export.UIndex}): offset 0x{offset:X}, size {movie.DataSize} (TFC size {fileSize})."
                        });
                        continue;
                    }

                    validRefs.Add(new TFCChunkReference
                    {
                        PackagePath = packagePath,
                        ExportUIndex = export.UIndex,
                        ExportPath = export.InstancedFullPath,
                        ObjectName = export.ObjectName.Instanced,
                        ClassName = export.ClassName,
                        MipIndex = -1,
                        IsMovie = true,
                        StorageType = StorageTypes.extUnc,
                        Offset = offset,
                        Length = movie.DataSize,
                        UncompressedSize = movie.DataSize,
                        Width = props.GetProp<IntProperty>("SizeX")?.Value ?? 0,
                        Height = props.GetProp<IntProperty>("SizeY")?.Value ?? 0,
                        PixelFormat = "Bink Movie",
                        Game = package.Game,
                        HasGuidProperty = hasGuid,
                        GuidMatches = guidMatches
                    });
                }
            }
        }

        private static List<TFCPhysicalChunk> BuildPhysicalChunks(
            List<TFCChunkReference> allRefs,
            out bool hasOverlappingChunks,
            ConcurrentBag<TFCScanWarning> warnings)
        {
            hasOverlappingChunks = false;
            var chunks = allRefs
                .GroupBy(r => (r.Offset, r.Length))
                .Select(g => new TFCPhysicalChunk
                {
                    Offset = g.Key.Offset,
                    Length = g.Key.Length,
                    IsMovie = g.Any(r => r.IsMovie),
                    References = g.OrderBy(r => r.PackagePath, StringComparer.OrdinalIgnoreCase)
                                  .ThenBy(r => r.ExportUIndex)
                                  .ThenBy(r => r.MipIndex)
                                  .ToList()
                })
                .OrderBy(c => c.Offset)
                .ThenBy(c => c.Length)
                .ToList();

            long runningMaxEnd = TFCScanResult.HeaderSize;
            for (int i = 0; i < chunks.Count; i++)
            {
                if (i > 0 && chunks[i].Offset < runningMaxEnd)
                {
                    hasOverlappingChunks = true;
                    warnings.Add(new TFCScanWarning
                    {
                        PackagePath = chunks[i].References[0].PackagePath,
                        Message = $"Overlapping TFC byte ranges detected at offset 0x{chunks[i].Offset:X8} (length {chunks[i].Length}). In-place compaction is disabled for safety."
                    });
                }
                if (chunks[i].End > runningMaxEnd)
                    runningMaxEnd = chunks[i].End;
            }

            return chunks;
        }

        private static List<TFCUnusedRegion> BuildUnusedRegions(
            string tfcPath,
            long fileSize,
            List<TFCPhysicalChunk> sortedChunks,
            CancellationToken cancellationToken)
        {
            var rawGaps = new List<(long Start, long End)>();
            long cursor = TFCScanResult.HeaderSize;

            foreach (var chunk in sortedChunks)
            {
                if (chunk.Offset > cursor)
                    rawGaps.Add((cursor, chunk.Offset));
                if (chunk.End > cursor)
                    cursor = chunk.End;
            }

            if (cursor < fileSize)
                rawGaps.Add((cursor, fileSize));

            var regions = new List<TFCUnusedRegion>(rawGaps.Count);
            if (rawGaps.Count == 0)
                return regions;

            byte[] buffer = new byte[IoBufferSize];
            using var fs = new FileStream(tfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            foreach (var (start, end) in rawGaps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long length = end - start;
                bool isTrailing = end == fileSize;
                long nonZero = 0;

                if (!isTrailing)
                {
                    fs.Position = start;
                    long remaining = length;
                    while (remaining > 0)
                    {
                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int read = fs.Read(buffer, 0, toRead);
                        if (read <= 0)
                            break;
                        for (int i = 0; i < read; i++)
                        {
                            if (buffer[i] != 0)
                                nonZero++;
                        }
                        remaining -= read;
                    }
                }

                regions.Add(new TFCUnusedRegion
                {
                    Offset = start,
                    Length = length,
                    IsTrailing = isTrailing,
                    NonZeroBytes = nonZero
                });
            }

            return regions;
        }

        private static List<TFCTextureEntry> BuildTextureEntries(List<TFCChunkReference> allRefs)
        {
            // First group references into per-(Package, ExportUIndex) export records
            var exportInstances = allRefs
                .GroupBy(r => (r.PackagePath.ToLowerInvariant(), r.ExportUIndex))
                .Select(g =>
                {
                    var mips = g.OrderBy(r => r.MipIndex).ToList();
                    var first = mips[0];
                    string offsetSig = string.Join(",", mips.Select(m => $"{m.Offset}:{m.Length}"));
                    return new
                    {
                        First = first,
                        Mips = mips,
                        OffsetSignature = offsetSig
                    };
                })
                .ToList();

            // Group identical exports across packages by (InstancedFullPath, ClassName, OffsetSignature)
            var entries = exportInstances
                .GroupBy(x => (x.First.ExportPath.ToLowerInvariant(), x.First.ClassName, x.OffsetSignature))
                .Select(g =>
                {
                    var sample = g.First();
                    var mips = sample.Mips.Select(m => new TFCTextureMipSpan
                    {
                        MipIndex = m.MipIndex,
                        Offset = m.Offset,
                        CompressedSize = m.Length,
                        UncompressedSize = m.UncompressedSize,
                        Width = m.Width,
                        Height = m.Height,
                        StorageType = m.StorageType
                    }).ToList();

                    var references = g.Select(inst => new TFCPackageReference
                    {
                        PackagePath = inst.First.PackagePath,
                        ExportUIndex = inst.First.ExportUIndex,
                        ExportPath = inst.First.ExportPath,
                        HasGuidProperty = inst.First.HasGuidProperty,
                        GuidMatches = inst.First.GuidMatches,
                        OffsetsSummary = string.Join(", ", inst.Mips.Select(m => $"0x{m.Offset:X}")),
                        Game = inst.First.Game
                    })
                    .OrderBy(r => r.PackagePath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.ExportUIndex)
                    .ToList();

                    return new TFCTextureEntry
                    {
                        ObjectName = sample.First.ObjectName,
                        InstancedFullPath = sample.First.ExportPath,
                        ClassName = sample.First.ClassName,
                        IsMovie = sample.First.IsMovie,
                        Width = mips.Max(m => m.Width),
                        Height = mips.Max(m => m.Height),
                        PixelFormat = sample.First.PixelFormat,
                        Game = sample.First.Game,
                        Mips = mips,
                        References = references
                    };
                })
                .OrderBy(e => e.FirstOffset)
                .ThenBy(e => e.ObjectName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return entries;
        }

        /// <summary>
        /// Reads and decompresses a mip directly from <paramref name="tfcPath"/> (or from the export if locally stored)
        /// and saves it to <paramref name="outputPath"/>. For TextureMovie, writes the raw Bink bytes.
        /// </summary>
        public static void ExtractEntryToFile(TFCTextureEntry entry, string tfcPath, string outputPath)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (string.IsNullOrWhiteSpace(tfcPath) || !File.Exists(tfcPath))
                throw new FileNotFoundException("TFC file not found.", tfcPath);
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("Output path must be specified.", nameof(outputPath));

            string outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir))
                Directory.CreateDirectory(outDir);

            if (entry.IsMovie)
            {
                var span = entry.Mips.FirstOrDefault()
                    ?? throw new InvalidDataException($"TextureMovie '{entry.ObjectName}' has no external TFC data.");
                using var fs = new FileStream(tfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                fs.Position = span.Offset;
                byte[] data = fs.ReadToBuffer(span.CompressedSize);
                File.WriteAllBytes(outputPath, data);
                return;
            }

            var primary = entry.PrimaryReference
                ?? throw new InvalidOperationException($"Texture '{entry.ObjectName}' has no referencing package.");

            using IMEPackage package = MEPackageHandler.UnsafePartialLoad(
                primary.PackagePath,
                e => e.UIndex == primary.ExportUIndex);
            ExportEntry export = package.GetUExport(primary.ExportUIndex);
            var tex2d = new Texture2D(export);
            Texture2DMipInfo topMip = tex2d.GetTopMip()
                ?? throw new InvalidOperationException($"Texture '{entry.ObjectName}' has no non-empty mips.");

            byte[] imageBytes = ReadMipFromExplicitTfc(topMip, package.Game, tfcPath);
            PixelFormat pixelFormat = Image.getPixelFormatType(tex2d.TextureFormat);
            TexConverter.SaveTexture(imageBytes, (uint)topMip.width, (uint)topMip.height, pixelFormat, outputPath);
        }

        /// <summary>
        /// Reads a texture mip's decompressed bytes, forcing external mips whose cache matches
        /// <paramref name="explicitTfcPath"/> to read straight from that file on disk.
        /// </summary>
        public static byte[] ReadMipFromExplicitTfc(Texture2DMipInfo mip, MEGame game, string explicitTfcPath)
        {
            if (mip == null) throw new ArgumentNullException(nameof(mip));

            bool isExternal = mip.storageType != StorageTypes.empty &&
                              ((int)mip.storageType & (int)StorageFlags.externalFile) != 0;

            if (isExternal && !string.IsNullOrWhiteSpace(explicitTfcPath) && File.Exists(explicitTfcPath))
            {
                string explicitName = Path.GetFileNameWithoutExtension(explicitTfcPath);
                if (string.Equals(mip.TextureCacheName, explicitName, StringComparison.OrdinalIgnoreCase))
                {
                    byte[] imageBytes = new byte[mip.uncompressedSize];
                    using (var fs = new FileStream(explicitTfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        fs.Seek(mip.externalOffset, SeekOrigin.Begin);
                        if (mip.storageType is StorageTypes.extLZO or StorageTypes.extZlib or StorageTypes.extOodle or StorageTypes.extLZMA)
                        {
                            TextureCompression.DecompressTexture(imageBytes, fs, mip.storageType, mip.uncompressedSize, mip.compressedSize);
                        }
                        else
                        {
                            fs.ReadExactly(imageBytes.AsSpan(0, mip.uncompressedSize));
                        }
                    }

                    if (mip.Export?.FileRef.Platform == MEPackage.GamePlatform.WiiU)
                    {
                        string fmt = mip.Export.GetProperty<EnumProperty>("Format")?.Value.Name;
                        imageBytes = GX2Tiling.Untile(imageBytes, mip.width, mip.height, Image.getPixelFormatType(fmt));
                    }
                    else if (mip.Export?.FileRef.Platform == MEPackage.GamePlatform.Xenon)
                    {
                        string fmt = mip.Export.GetProperty<EnumProperty>("Format")?.Value.Name;
                        imageBytes = Xbox360Tiling.Untile(imageBytes, mip.width, mip.height, Image.getPixelFormatType(fmt));
                    }

                    return imageBytes;
                }
            }

            List<string> additionalTfcs = !string.IsNullOrWhiteSpace(explicitTfcPath) ? [explicitTfcPath] : null;
            return Texture2D.GetTextureData(mip, game, additionalTFCs: additionalTfcs);
        }

        /// <summary>
        /// Batch extracts a list of TFC entries into <paramref name="outputDirectory"/>.
        /// </summary>
        public static TFCBatchExtractResult ExtractEntriesBatch(
            IReadOnlyList<TFCTextureEntry> entries,
            string tfcPath,
            string outputDirectory,
            string imageExtension = ".png",
            Action<string, int, int> progress = null,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(outputDirectory);
            if (!imageExtension.StartsWith('.'))
                imageExtension = "." + imageExtension;

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failures = new List<(string TextureName, string Error)>();
            int extracted = 0;

            for (int i = 0; i < entries.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[i];
                progress?.Invoke($"Extracting {entry.ObjectName} ({i + 1}/{entries.Count})...", i, entries.Count);

                string ext = entry.IsMovie ? ".bik" : imageExtension;
                string safeBase = SanitizeFileName(entry.ObjectName);
                string fileName = safeBase + ext;
                int suffix = 2;
                while (!usedNames.Add(fileName))
                {
                    fileName = $"{safeBase}_{suffix}{ext}";
                    suffix++;
                }

                string outPath = Path.Combine(outputDirectory, fileName);
                try
                {
                    ExtractEntryToFile(entry, tfcPath, outPath);
                    extracted++;
                }
                catch (Exception ex)
                {
                    failures.Add((entry.InstancedFullPath, ex.Message));
                }
            }

            progress?.Invoke($"Extracted {extracted}/{entries.Count} item(s).", entries.Count, entries.Count);
            return new TFCBatchExtractResult
            {
                ExtractedCount = extracted,
                Failures = failures
            };
        }

        /// <summary>
        /// Option 1: Cleans unused TFC data without modifying any PCC files.
        /// Truncates trailing unused bytes and optionally zero-fills interior unused gaps.
        /// </summary>
        public static TFCCleanResult CleanUnusedNoPccEdits(
            TFCScanResult scan,
            bool zeroInteriorGaps = true,
            bool updateToc = true,
            Action<string, int, int> progress = null,
            CancellationToken cancellationToken = default,
            bool createBackup = false)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            VerifyTfcUnchanged(scan);

            string backupPath = null;
            if (createBackup)
            {
                progress?.Invoke($"Creating backup of {Path.GetFileName(scan.TfcPath)}...", 0, 0);
                backupPath = CreateBackupFile(scan.TfcPath, cancellationToken);
            }

            long zeroedBytes = 0;
            long targetSize = Math.Max(TFCScanResult.HeaderSize, scan.EndOfUsedData);

            var interiorRegionsToZero = zeroInteriorGaps
                ? scan.UnusedRegions.Where(r => !r.IsTrailing && r.NonZeroBytes > 0).ToList()
                : [];

            int totalSteps = interiorRegionsToZero.Count + (targetSize < scan.FileSize ? 1 : 0);
            int currentStep = 0;

            using (var fs = new FileStream(scan.TfcPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (interiorRegionsToZero.Count > 0)
                {
                    byte[] zeros = new byte[IoBufferSize];
                    foreach (var region in interiorRegionsToZero)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        progress?.Invoke($"Zero-filling interior gap {currentStep + 1}/{interiorRegionsToZero.Count}...", currentStep, totalSteps);
                        fs.Position = region.Offset;
                        long remaining = region.Length;
                        while (remaining > 0)
                        {
                            int toWrite = (int)Math.Min(zeros.Length, remaining);
                            fs.Write(zeros, 0, toWrite);
                            remaining -= toWrite;
                        }
                        zeroedBytes += region.Length;
                        currentStep++;
                    }
                }

                if (targetSize < fs.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Invoke("Truncating trailing unused bytes...", currentStep, Math.Max(1, totalSteps));
                    fs.SetLength(targetSize);
                }

                fs.Flush(flushToDisk: true);
            }

            long newSize = new FileInfo(scan.TfcPath).Length;
            var updatedTocs = new List<string>();
            if (updateToc && newSize != scan.FileSize)
            {
                progress?.Invoke("Updating PCConsoleTOC.bin...", totalSteps, Math.Max(1, totalSteps));
                updatedTocs = UpdateExistingTocsForPaths([scan.TfcPath], scan.DetectedGame);
            }

            return new TFCCleanResult
            {
                OriginalSize = scan.FileSize,
                NewSize = newSize,
                ZeroedInteriorBytes = zeroedBytes,
                BackupTfcPath = backupPath,
                UpdatedTocFiles = updatedTocs
            };
        }

        /// <summary>
        /// Computes an exact compaction plan in memory without modifying any files on disk.
        /// </summary>
        public static TFCCompactPlan PlanCompaction(
            TFCScanResult scan,
            TFCCompactStrategy strategy,
            bool deduplicateIdenticalChunks = false,
            CancellationToken cancellationToken = default)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (scan.HasOverlappingChunks)
                throw new InvalidOperationException("Cannot compact a TFC with overlapping chunk ranges.");

            List<TFCChunkPlacement> placements = strategy switch
            {
                TFCCompactStrategy.TailPack => PlanTailPack(scan.PhysicalChunks, cancellationToken),
                TFCCompactStrategy.FullCompact => PlanFullCompact(scan, deduplicateIdenticalChunks, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(strategy))
            };

            long newSize = placements.Count > 0
                ? Math.Max(TFCScanResult.HeaderSize, placements.Max(p => p.NewOffset + p.Length))
                : TFCScanResult.HeaderSize;

            // Compute any remaining interior unused bytes after placement (possible in TailPack)
            long remainingInterior = ComputeRemainingInteriorUnused(placements, newSize);

            var movedPlacements = placements.Where(p => p.Moved).ToList();
            var affectedPackages = movedPlacements
                .SelectMany(p => p.Chunk.References)
                .Select(r => r.PackagePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new TFCCompactPlan
            {
                Strategy = strategy,
                Deduplicated = strategy == TFCCompactStrategy.FullCompact && deduplicateIdenticalChunks,
                OriginalSize = scan.FileSize,
                NewSize = newSize,
                TotalChunkCount = scan.PhysicalChunks.Count,
                MovedChunkCount = movedPlacements.Count,
                DeduplicatedChunkCount = placements.Count(p => p.IsDeduplicatedAlias),
                Placements = placements,
                AffectedPackages = affectedPackages,
                TotalScannedPackages = scan.ScannedPackageCount,
                RemainingInteriorUnusedBytes = remainingInterior
            };
        }

        private static List<TFCChunkPlacement> PlanTailPack(
            List<TFCPhysicalChunk> sortedChunks,
            CancellationToken cancellationToken)
        {
            if (sortedChunks.Count == 0)
                return [];

            // Working set of placed intervals sorted by CurrentOffset
            var working = sortedChunks
                .Select(c => new MutablePlacement { Chunk = c, CurrentOffset = c.Offset })
                .ToList();

            while (working.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Always operate on the highest-offset chunk at the tail
                int tailIdx = working.Count - 1;
                var tail = working[tailIdx];
                long prevEnd = tailIdx == 0 ? TFCScanResult.HeaderSize : working[tailIdx - 1].End;

                // Find best-fit earlier gap strictly before tail that can hold tail.Length
                long bestGapStart = -1;
                long bestGapLength = long.MaxValue;
                int bestInsertIndex = -1;

                long cursor = TFCScanResult.HeaderSize;
                for (int i = 0; i < tailIdx; i++)
                {
                    long gapStart = cursor;
                    long gapLen = working[i].CurrentOffset - gapStart;
                    if (gapLen >= tail.Length && gapLen < bestGapLength)
                    {
                        bestGapStart = gapStart;
                        bestGapLength = gapLen;
                        bestInsertIndex = i;
                    }
                    cursor = working[i].End;
                }

                // Also consider the gap immediately before tail (sliding tail down)
                long adjacentGapLen = tail.CurrentOffset - prevEnd;
                if (bestGapStart >= 0)
                {
                    // Move tail into the earlier best-fit gap
                    working.RemoveAt(tailIdx);
                    tail.CurrentOffset = bestGapStart;
                    working.Insert(bestInsertIndex, tail);
                    continue;
                }

                if (adjacentGapLen > 0)
                {
                    // Slide tail straight down to close the gap immediately before it
                    tail.CurrentOffset = prevEnd;
                    // Still the tail chunk; now no gap precedes it, so check if another earlier gap fits?
                    // None fit (bestGapStart < 0), so we are done!
                    break;
                }

                // Tail chunk is flush against the previous chunk and doesn't fit in any earlier gap.
                break;
            }

            return working
                .OrderBy(w => w.CurrentOffset)
                .Select(w => new TFCChunkPlacement
                {
                    Chunk = w.Chunk,
                    NewOffset = w.CurrentOffset,
                    IsDeduplicatedAlias = false
                })
                .ToList();
        }

        private static List<TFCChunkPlacement> PlanFullCompact(
            TFCScanResult scan,
            bool deduplicateIdenticalChunks,
            CancellationToken cancellationToken)
        {
            var placements = new List<TFCChunkPlacement>(scan.PhysicalChunks.Count);
            if (scan.PhysicalChunks.Count == 0)
                return placements;

            Dictionary<(int Length, string Hash), long> seenPayloads = deduplicateIdenticalChunks
                ? new Dictionary<(int, string), long>()
                : null;

            FileStream fs = deduplicateIdenticalChunks
                ? new FileStream(scan.TfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
                : null;

            try
            {
                long writePos = TFCScanResult.HeaderSize;
                foreach (var chunk in scan.PhysicalChunks)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (deduplicateIdenticalChunks && fs != null)
                    {
                        fs.Position = chunk.Offset;
                        byte[] payload = fs.ReadToBuffer(chunk.Length);
                        string hash = Convert.ToHexString(SHA256.HashData(payload));
                        var key = (chunk.Length, hash);
                        if (seenPayloads.TryGetValue(key, out long existingOffset))
                        {
                            placements.Add(new TFCChunkPlacement
                            {
                                Chunk = chunk,
                                NewOffset = existingOffset,
                                IsDeduplicatedAlias = true
                            });
                            continue;
                        }
                        seenPayloads[key] = writePos;
                    }

                    placements.Add(new TFCChunkPlacement
                    {
                        Chunk = chunk,
                        NewOffset = writePos,
                        IsDeduplicatedAlias = false
                    });
                    writePos += chunk.Length;
                }
            }
            finally
            {
                fs?.Dispose();
            }

            return placements;
        }

        private static long ComputeRemainingInteriorUnused(List<TFCChunkPlacement> placements, long newSize)
        {
            var uniqueIntervals = placements
                .Where(p => !p.IsDeduplicatedAlias)
                .OrderBy(p => p.NewOffset)
                .ToList();

            long unused = 0;
            long cursor = TFCScanResult.HeaderSize;
            foreach (var p in uniqueIntervals)
            {
                if (p.NewOffset > cursor)
                    unused += p.NewOffset - cursor;
                long end = p.NewOffset + p.Length;
                if (end > cursor)
                    cursor = end;
            }
            if (cursor < newSize)
                unused += newSize - cursor;
            return unused;
        }

        /// <summary>
        /// Option 3: Executes an in-place compaction plan, preserving the TFC filename and GUID,
        /// and modifying ONLY the affected PCC files (staged to temp files first for crash safety).
        /// </summary>
        public static TFCCompactResult CompactInPlace(
            TFCScanResult scan,
            TFCCompactPlan plan,
            bool zeroRemainingGaps = true,
            bool updateToc = true,
            Action<string, int, int> progress = null,
            CancellationToken cancellationToken = default,
            bool createBackup = false)
        {
            if (scan == null) throw new ArgumentNullException(nameof(scan));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (scan.HasOverlappingChunks)
                throw new InvalidOperationException("Cannot compact a TFC with overlapping chunk ranges.");

            VerifyTfcUnchanged(scan);

            if (plan.NewSize > int.MaxValue)
                throw new IOException($"Planned TFC size ({plan.NewSize} bytes) exceeds the 2 GiB signed 32-bit offset limit.");

            string tempTfcPath = scan.TfcPath + ".tfceditor.tmp";
            var stagedPackages = new List<(string OriginalPath, string TempPath)>();
            string backupTfcPath = null;
            var backupPkgPaths = new List<string>();

            try
            {
                // Stage 1: Build compacted TFC in a temp file
                var physicalWrites = plan.Placements
                    .Where(p => !p.IsDeduplicatedAlias)
                    .OrderBy(p => p.NewOffset)
                    .ToList();

                int totalWorkSteps = physicalWrites.Count + plan.AffectedPackages.Count + 1;
                int completedSteps = 0;

                progress?.Invoke("Writing compacted TFC...", 0, totalWorkSteps);

                using (var srcStream = new FileStream(scan.TfcPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var dstStream = new FileStream(tempTfcPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    dstStream.WriteGuid(scan.TfcGuid);

                    byte[] copyBuffer = new byte[CopyBufferSize];
                    byte[] zeroBuffer = new byte[IoBufferSize];

                    foreach (var placement in physicalWrites)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (dstStream.Position < placement.NewOffset)
                        {
                            long gapLen = placement.NewOffset - dstStream.Position;
                            if (zeroRemainingGaps)
                            {
                                WriteZeros(dstStream, gapLen, zeroBuffer);
                            }
                            else
                            {
                                // Preserve original bytes at those offsets when not zero-filling
                                CopyRange(srcStream, dstStream, dstStream.Position, gapLen, copyBuffer);
                            }
                        }

                        if (dstStream.Position != placement.NewOffset)
                            throw new InvalidDataException($"Compaction write cursor mismatch: expected 0x{placement.NewOffset:X}, actual 0x{dstStream.Position:X}.");

                        CopyRange(srcStream, dstStream, placement.OldOffset, placement.Length, copyBuffer);

                        completedSteps++;
                        if (completedSteps % 16 == 0 || completedSteps == physicalWrites.Count)
                        {
                            progress?.Invoke($"Writing compacted TFC ({completedSteps}/{physicalWrites.Count} chunks)...", completedSteps, totalWorkSteps);
                        }
                    }

                    if (dstStream.Length < plan.NewSize)
                    {
                        WriteZeros(dstStream, plan.NewSize - dstStream.Length, zeroBuffer);
                    }

                    dstStream.Flush(flushToDisk: true);
                }

                long writtenTfcLength = new FileInfo(tempTfcPath).Length;
                if (writtenTfcLength != plan.NewSize)
                    throw new IOException($"Staged TFC length ({writtenTfcLength}) did not match planned length ({plan.NewSize}).");

                // Stage 2: Update ONLY affected PCC files into temp files first
                var movesByPackage = new Dictionary<string, List<(TFCChunkReference Ref, long NewOffset)>>(StringComparer.OrdinalIgnoreCase);
                foreach (var placement in plan.Placements.Where(p => p.Moved))
                {
                    foreach (var reference in placement.Chunk.References)
                    {
                        if (!movesByPackage.TryGetValue(reference.PackagePath, out var list))
                        {
                            list = [];
                            movesByPackage[reference.PackagePath] = list;
                        }
                        list.Add((reference, placement.NewOffset));
                    }
                }

                int pkgIndex = 0;
                foreach (string packagePath in plan.AffectedPackages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    pkgIndex++;
                    progress?.Invoke($"Updating package {Path.GetFileName(packagePath)} ({pkgIndex}/{plan.AffectedPackages.Count})...",
                        physicalWrites.Count + pkgIndex, totalWorkSteps);

                    if (!movesByPackage.TryGetValue(packagePath, out var refsToUpdate) || refsToUpdate.Count == 0)
                        continue;

                    using IMEPackage package = MEPackageHandler.OpenMEPackage(packagePath, forceLoadFromDisk: true);
                    foreach (var exportGroup in refsToUpdate.GroupBy(x => x.Ref.ExportUIndex))
                    {
                        ExportEntry export = package.GetUExport(exportGroup.Key);
                        var firstRef = exportGroup.First().Ref;
                        if (!string.Equals(export.InstancedFullPath, firstRef.ExportPath, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException(
                                $"Export #{exportGroup.Key} in '{packagePath}' changed from '{firstRef.ExportPath}' to '{export.InstancedFullPath}' since scanning. Aborting compaction.");
                        }

                        if (firstRef.IsMovie)
                        {
                            var movie = (TextureMovie)ObjectBinary.From(export);
                            var move = exportGroup.First();
                            if (movie.DataOffset != move.Ref.Offset)
                            {
                                throw new InvalidDataException(
                                    $"TextureMovie '{export.InstancedFullPath}' offset changed since scanning (expected 0x{move.Ref.Offset:X}, found 0x{movie.DataOffset:X}).");
                            }
                            movie.DataOffset = checked((int)move.NewOffset);
                            export.WriteBinary(movie);
                        }
                        else
                        {
                            var tex2d = (UTexture2D)ObjectBinary.From(export);
                            foreach (var (r, newOffset) in exportGroup)
                            {
                                if (r.MipIndex < 0 || r.MipIndex >= tex2d.Mips.Count)
                                {
                                    throw new InvalidDataException(
                                        $"Mip index {r.MipIndex} out of range on '{export.InstancedFullPath}' in '{packagePath}'.");
                                }
                                var mip = tex2d.Mips[r.MipIndex];
                                if (mip.DataOffset != r.Offset)
                                {
                                    throw new InvalidDataException(
                                        $"Texture '{export.InstancedFullPath}' mip {r.MipIndex} offset changed since scanning (expected 0x{r.Offset:X}, found 0x{mip.DataOffset:X}).");
                                }
                                mip.DataOffset = checked((int)newOffset);
                            }
                            export.WriteBinary(tex2d);
                        }
                    }

                    string tempPkgPath = packagePath + ".tfceditor.tmp";
                    package.Save(tempPkgPath);
                    stagedPackages.Add((packagePath, tempPkgPath));
                }

                // Stage 3: Commit all staged files atomically (optionally keeping originals as .bak)
                progress?.Invoke("Committing compacted TFC and updated packages...", totalWorkSteps, totalWorkSteps);
                if (createBackup)
                {
                    backupTfcPath = GetNonClobberingBackupPath(scan.TfcPath);
                    File.Move(scan.TfcPath, backupTfcPath);
                }
                File.Move(tempTfcPath, scan.TfcPath, overwrite: true);
                tempTfcPath = null;

                foreach (var (origPath, tmpPath) in stagedPackages)
                {
                    if (createBackup)
                    {
                        string pkgBak = GetNonClobberingBackupPath(origPath);
                        File.Move(origPath, pkgBak);
                        backupPkgPaths.Add(pkgBak);
                    }
                    File.Move(tmpPath, origPath, overwrite: true);
                }
                stagedPackages.Clear();
            }
            finally
            {
                if (tempTfcPath != null && File.Exists(tempTfcPath))
                {
                    try { File.Delete(tempTfcPath); } catch { /* best-effort cleanup */ }
                }
                foreach (var (_, tmpPath) in stagedPackages)
                {
                    if (File.Exists(tmpPath))
                    {
                        try { File.Delete(tmpPath); } catch { /* best-effort cleanup */ }
                    }
                }
            }

            var updatedTocs = new List<string>();
            if (updateToc)
            {
                var pathsToCheck = new List<string>(plan.AffectedPackages.Count + 1) { scan.TfcPath };
                pathsToCheck.AddRange(plan.AffectedPackages);
                updatedTocs = UpdateExistingTocsForPaths(pathsToCheck, scan.DetectedGame);
            }

            return new TFCCompactResult
            {
                Strategy = plan.Strategy,
                OriginalSize = plan.OriginalSize,
                NewSize = new FileInfo(scan.TfcPath).Length,
                MovedChunkCount = plan.MovedChunkCount,
                ModifiedPackageCount = plan.AffectedPackages.Count,
                ModifiedPackages = plan.AffectedPackages.ToList(),
                BackupTfcPath = backupTfcPath,
                BackupPackagePaths = backupPkgPaths,
                UpdatedTocFiles = updatedTocs
            };
        }

        private static string GetNonClobberingBackupPath(string originalPath)
        {
            string defaultBak = originalPath + ".bak";
            if (!File.Exists(defaultBak))
                return defaultBak;

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string stampedBak = $"{originalPath}.{stamp}.bak";
            int counter = 2;
            while (File.Exists(stampedBak))
            {
                stampedBak = $"{originalPath}.{stamp}_{counter}.bak";
                counter++;
            }
            return stampedBak;
        }

        private static string CreateBackupFile(string sourcePath, CancellationToken cancellationToken)
        {
            var fi = new FileInfo(sourcePath);
            string root = Path.GetPathRoot(fi.FullName);
            if (!string.IsNullOrEmpty(root))
            {
                try
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.AvailableFreeSpace < fi.Length + (64L * 1024 * 1024))
                    {
                        throw new IOException(
                            $"Not enough free disk space on {drive.Name} to create backup of '{fi.Name}' " +
                            $"(needs {FileSize.FormatSize(fi.Length)}, available {FileSize.FormatSize(drive.AvailableFreeSpace)}).");
                    }
                }
                catch (IOException)
                {
                    throw;
                }
                catch
                {
                    // Ignore DriveInfo failures on UNC/special paths
                }
            }

            string backupPath = GetNonClobberingBackupPath(sourcePath);
            byte[] buffer = new byte[CopyBufferSize];
            try
            {
                using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var dst = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    dst.Write(buffer, 0, read);
                }
                dst.Flush(flushToDisk: true);
            }
            catch
            {
                if (File.Exists(backupPath))
                {
                    try { File.Delete(backupPath); } catch { /* best-effort cleanup */ }
                }
                throw;
            }
            return backupPath;
        }

        private static void VerifyTfcUnchanged(TFCScanResult scan)
        {
            if (!File.Exists(scan.TfcPath))
                throw new FileNotFoundException("TFC file no longer exists on disk.", scan.TfcPath);

            using var fs = new FileStream(scan.TfcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length != scan.FileSize)
            {
                throw new InvalidOperationException(
                    $"TFC file size changed since scanning (was {scan.FileSize:N0} bytes, now {fs.Length:N0} bytes). Please rescan before cleaning or compacting.");
            }
            Guid currentGuid = fs.ReadGuid();
            if (currentGuid != scan.TfcGuid)
            {
                throw new InvalidOperationException("TFC GUID header changed since scanning. Please rescan before cleaning or compacting.");
            }
        }

        private static void WriteZeros(Stream dst, long count, byte[] zeroBuffer)
        {
            long remaining = count;
            while (remaining > 0)
            {
                int toWrite = (int)Math.Min(zeroBuffer.Length, remaining);
                dst.Write(zeroBuffer, 0, toWrite);
                remaining -= toWrite;
            }
        }

        private static void CopyRange(Stream src, Stream dst, long srcOffset, long length, byte[] buffer)
        {
            src.Position = srcOffset;
            long remaining = length;
            while (remaining > 0)
            {
                int toRead = (int)Math.Min(buffer.Length, remaining);
                int read = src.Read(buffer, 0, toRead);
                if (read <= 0)
                    throw new EndOfStreamException($"Unexpected end of TFC at offset 0x{src.Position:X}.");
                dst.Write(buffer, 0, read);
                remaining -= read;
            }
        }

        /// <summary>
        /// Updates existing PCConsoleTOC.bin files in any DLC root folders containing the modified files.
        /// Only updates TOC files that already exist and only for games that use TOCs (ME3/LE1/LE2/LE3).
        /// </summary>
        public static List<string> UpdateExistingTocsForPaths(IEnumerable<string> filePaths, MEGame game)
        {
            var updated = new List<string>();
            if (game is MEGame.Unknown or MEGame.UDK or MEGame.ME1 or MEGame.ME2)
                return updated;

            var candidateDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string filePath in filePaths)
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    continue;
                string dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
                // Walk up at most 3 levels looking for a DLC folder containing PCConsoleTOC.bin
                for (int depth = 0; depth < 3 && !string.IsNullOrEmpty(dir); depth++)
                {
                    string tocPath = Path.Combine(dir, "PCConsoleTOC.bin");
                    string folderName = Path.GetFileName(dir);
                    if (File.Exists(tocPath) && folderName.StartsWith("DLC_", StringComparison.OrdinalIgnoreCase))
                    {
                        candidateDirs.Add(dir);
                        break;
                    }
                    dir = Path.GetDirectoryName(dir);
                }
            }

            foreach (string dlcDir in candidateDirs)
            {
                string tocPath = Path.Combine(dlcDir, "PCConsoleTOC.bin");
                using MemoryStream tocStream = TOCCreator.CreateDLCTOCForDirectory(dlcDir, game);
                tocStream.WriteToFile(tocPath);
                updated.Add(tocPath);
            }

            return updated;
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Texture";
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                    chars[i] = '_';
            }
            return new string(chars);
        }

        private sealed class MutablePlacement
        {
            public TFCPhysicalChunk Chunk;
            public long CurrentOffset;
            public int Length => Chunk.Length;
            public long End => CurrentOffset + Length;
        }
    }
}
