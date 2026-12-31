using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.Databases;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public sealed class AssetDBFileUpdateResult
    {
        public MEGame Game { get; init; }
        public string DatabasePath { get; init; }
        public bool Success { get; init; }
        public string ErrorMessage { get; init; }
        public AssetDB UpdatedDatabase { get; init; }
        public IReadOnlyList<string> ScannedFiles { get; init; } = [];
        public IReadOnlyList<string> SkippedFiles { get; init; } = [];
        public int AddedFileEntries { get; init; }
    }

    /// <summary>
    /// Incrementally updates an existing <see cref="AssetDB"/> for one or more specific package files,
    /// rescanning every asset type in those files and merging the results without regenerating the entire database.
    /// </summary>
    public static class AssetDBFileUpdater
    {
        internal static readonly ConcurrentDictionary<string, SemaphoreSlim> DatabaseLocks = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> SupportedFileExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pcc", ".u", ".upk", ".sfm", ".cnd", ".bin"
        };

        internal static SemaphoreSlim GetDatabaseLock(string dbPath) =>
            DatabaseLocks.GetOrAdd(Path.GetFullPath(dbPath), static _ => new SemaphoreSlim(1, 1));

        public static bool IsSupportedGame(MEGame game) =>
            game is MEGame.ME1 or MEGame.ME2 or MEGame.ME3 or MEGame.LE1 or MEGame.LE2 or MEGame.LE3;

        public static string FormatSummary(AssetDBFileUpdateResult result)
        {
            if (result == null)
            {
                return string.Empty;
            }

            if (!result.Success)
            {
                return result.ErrorMessage ?? "Asset Database update failed.";
            }

            string targetLabel = result.ScannedFiles.Count == 1
                ? result.ScannedFiles[0]
                : $"{result.ScannedFiles.Count} files";
            string skippedSuffix = result.SkippedFiles.Count > 0
                ? $" ({result.SkippedFiles.Count} skipped)"
                : string.Empty;
            return $"Updated {result.Game} Asset DB for {targetLabel}{skippedSuffix}.";
        }

        public static Task<AssetDBFileUpdateResult> UpdateFileAsync(
            MEGame game,
            string filePath,
            Action<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            return UpdateFilesAsync(game, string.IsNullOrWhiteSpace(filePath) ? [] : [filePath], progress, cancellationToken);
        }

        public static Task<AssetDBFileUpdateResult> UpdateFilesAsync(
            MEGame game,
            IEnumerable<string> filePaths,
            Action<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            string dbPath = AssetDatabaseWindow.GetDBPath(game);
            return UpdateFilesAsync(game, dbPath, filePaths, progress, cancellationToken);
        }

        internal static Task<AssetDBFileUpdateResult> UpdateFilesAsync(
            MEGame game,
            string dbPath,
            IEnumerable<string> filePaths,
            Action<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            List<string> pathList = (filePaths ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Task.Run(() => UpdateFilesCore(game, dbPath, pathList, progress, cancellationToken), cancellationToken);
        }

        private static AssetDBFileUpdateResult UpdateFilesCore(
            MEGame game,
            string dbPath,
            List<string> filePaths,
            Action<string> progress,
            CancellationToken cancellationToken)
        {
            if (!IsSupportedGame(game))
            {
                return Fail(game, dbPath, $"Asset Database updates are not supported for {game} files.");
            }

            if (filePaths.Count == 0)
            {
                return Fail(game, dbPath, "No saved package file is available to scan. Save the file to disk first.");
            }

            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                return Fail(game, dbPath, $"No Asset Database found for {game}. Generate the {game} Asset Database first.");
            }

            SemaphoreSlim dbLock = GetDatabaseLock(dbPath);
            dbLock.Wait(cancellationToken);
            try
            {
                progress?.Invoke($"Loading {game} Asset Database...");
                cancellationToken.ThrowIfCancellationRequested();

                AssetDB db = AssetDBPlotUpdater.LoadDatabaseArchive(game, dbPath, out string loadError);
                if (db == null)
                {
                    return Fail(game, dbPath, loadError ?? $"Failed to load {game} Asset Database.");
                }

                db.FileList ??= new List<FileNameDirKeyPair>();
                db.ContentDir ??= new List<string>();
                db.PlotUsages ??= new PlotUsageDB();
                if (db.ContentDir.Count == 0)
                {
                    db.ContentDir.Add("Unknown");
                }

                int beforeFileCount = db.FileList.Count;
                var fileKeyByPair = new Dictionary<(string FileName, string ContentDir), int>(FilePairComparer.Instance);
                for (int i = 0; i < db.FileList.Count; i++)
                {
                    FileNameDirKeyPair entry = db.FileList[i];
                    if (entry.DirectoryKey < 0 || entry.DirectoryKey >= db.ContentDir.Count)
                    {
                        continue;
                    }

                    string existingContentDir = db.ContentDir[entry.DirectoryKey] ?? string.Empty;
                    fileKeyByPair.TryAdd((entry.FileName, existingContentDir), i);
                }

                int GetOrAddFileKey(string fileName, string contentDir)
                {
                    var key = (fileName, contentDir);
                    if (fileKeyByPair.TryGetValue(key, out int existingKey))
                    {
                        return existingKey;
                    }

                    int dirKey = db.ContentDir.FindIndex(d => string.Equals(d, contentDir, StringComparison.OrdinalIgnoreCase));
                    if (dirKey < 0)
                    {
                        dirKey = db.ContentDir.Count;
                        db.ContentDir.Add(contentDir);
                    }

                    int newFileKey = db.FileList.Count;
                    db.FileList.Add(new FileNameDirKeyPair(fileName, dirKey));
                    fileKeyByPair[key] = newFileKey;
                    return newFileKey;
                }

                var filesToScan = new List<(string FilePath, string FileName, string ContentDir)>();
                var seenFilePairs = new HashSet<(string FileName, string ContentDir)>(FilePairComparer.Instance);
                var skippedReasons = new List<string>();
                var skippedFileNames = new List<string>();

                foreach (string fullPath in filePaths)
                {
                    string fileName = Path.GetFileName(fullPath);
                    if (!File.Exists(fullPath))
                    {
                        skippedFileNames.Add(fileName);
                        skippedReasons.Add($"{fileName} does not exist on disk.");
                        continue;
                    }

                    string ext = Path.GetExtension(fullPath);
                    if (string.IsNullOrEmpty(ext) || !SupportedFileExtensions.Contains(ext))
                    {
                        skippedFileNames.Add(fileName);
                        skippedReasons.Add($"{fileName} is not a supported package, conditional, or coalesced file.");
                        continue;
                    }

                    string contentDir = AssetDBPlotUpdater.GetContentDirectoryName(fullPath);
                    if (string.IsNullOrWhiteSpace(contentDir))
                    {
                        skippedFileNames.Add(fileName);
                        skippedReasons.Add($"{fileName} is not inside a CookedPC / CookedPCConsole folder.");
                        continue;
                    }

                    bool isCnd = ext.Equals(".cnd", StringComparison.OrdinalIgnoreCase);
                    bool isBin = !isCnd && ext.Equals(".bin", StringComparison.OrdinalIgnoreCase);
                    if (!isCnd && !isBin)
                    {
                        MELocalization fileLoc = fullPath.GetUnrealLocalization();
                        if (fileLoc != db.Localization && fileLoc is not MELocalization.None)
                        {
                            skippedFileNames.Add(fileName);
                            skippedReasons.Add($"{fileName} has localization {fileLoc}, which does not match the {game} Asset Database localization ({db.Localization}).");
                            continue;
                        }
                    }

                    if (!seenFilePairs.Add((fileName, contentDir)))
                    {
                        skippedFileNames.Add(fileName);
                        skippedReasons.Add($"{fileName} ({contentDir}) was already included in this update batch.");
                        continue;
                    }

                    filesToScan.Add((fullPath, fileName, contentDir));
                }

                if (filesToScan.Count == 0)
                {
                    string reason = skippedReasons.Count > 0
                        ? string.Join("\n", skippedReasons)
                        : "No supported files were found to scan.";
                    return Fail(game, dbPath, reason);
                }

                bool scanCrc = db.Textures != null
                               && db.Textures.Any(t => !string.IsNullOrEmpty(t.CRC)
                                                       && !string.Equals(t.CRC, "n/a", StringComparison.OrdinalIgnoreCase));
                var scanOptions = new AssetDBScanOptions(scanCrc, db.Localization);
                var freshConcurrentDb = new ConcurrentAssetDB();
                var rescannedFileKeys = new HashSet<int>();
                var rescannedFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rescannedFilePairs = new HashSet<(string FileName, string ContentDir)>(FilePairComparer.Instance);
                var scannedFileNames = new List<string>(filesToScan.Count);

                for (int i = 0; i < filesToScan.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (fullPath, fileName, contentDir) = filesToScan[i];
                    progress?.Invoke(filesToScan.Count == 1
                        ? $"Scanning {fileName}..."
                        : $"Scanning {fileName} ({i + 1}/{filesToScan.Count})...");

                    bool existedBefore = fileKeyByPair.TryGetValue((fileName, contentDir), out int existingFileKey);
                    int fileKey = existedBefore ? existingFileKey : GetOrAddFileKey(fileName, contentDir);
                    int contentDirCountBefore = db.ContentDir.Count;

                    var scanner = new SingleFileScanner(fullPath, fileKey, scanOptions);
                    bool scanned;
                    using (cancellationToken.Register(() => scanner.DumpCanceled = true))
                    {
                        scanned = scanner.DumpPackageFile(game, freshConcurrentDb);
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    if (!scanned)
                    {
                        // Roll back newly added FileList entry if this file was skipped (e.g., wrong game/localization).
                        if (!existedBefore && fileKey == db.FileList.Count - 1)
                        {
                            db.FileList.RemoveAt(fileKey);
                            fileKeyByPair.Remove((fileName, contentDir));
                            if (db.ContentDir.Count > contentDirCountBefore)
                            {
                                db.ContentDir.RemoveAt(db.ContentDir.Count - 1);
                            }
                        }

                        skippedFileNames.Add(fileName);
                        skippedReasons.Add($"{fileName} was skipped because its game or localization did not match the {game} Asset Database.");
                        continue;
                    }

                    scannedFileNames.Add(fileName);
                    rescannedFileKeys.Add(fileKey);
                    rescannedFilePaths.Add(fullPath);
                    rescannedFilePairs.Add((fileName, contentDir));
                }

                if (scannedFileNames.Count == 0)
                {
                    string reason = skippedReasons.Count > 0
                        ? string.Join("\n", skippedReasons)
                        : "No matching files were scanned.";
                    return Fail(game, dbPath, reason);
                }

                progress?.Invoke($"Merging records into {game} Asset Database...");
                cancellationToken.ThrowIfCancellationRequested();

                AssetDB freshDb = freshConcurrentDb.CollateDataBase();
                MergeScannedFilesIntoDatabase(db, freshDb, rescannedFileKeys, rescannedFilePaths, rescannedFilePairs, game);

                progress?.Invoke($"Saving updated {game} Asset Database...");
                cancellationToken.ThrowIfCancellationRequested();

                AssetDBPlotUpdater.SaveDatabaseArchive(game, dbPath, db);

                return new AssetDBFileUpdateResult
                {
                    Game = game,
                    DatabasePath = dbPath,
                    Success = true,
                    UpdatedDatabase = db,
                    ScannedFiles = scannedFileNames,
                    SkippedFiles = skippedFileNames,
                    AddedFileEntries = db.FileList.Count - beforeFileCount
                };
            }
            finally
            {
                dbLock.Release();
            }
        }

        internal static void MergeScannedFilesIntoDatabase(
            AssetDB db,
            AssetDB freshDb,
            HashSet<int> rescannedFileKeys,
            HashSet<string> rescannedFilePaths,
            HashSet<(string FileName, string ContentDir)> rescannedFilePairs,
            MEGame game)
        {
            db.ClassRecords = MergeClassRecords(db.ClassRecords, freshDb.ClassRecords, rescannedFileKeys);
            db.Materials = MergeMaterialRecords(db.Materials, freshDb.Materials, rescannedFileKeys);
            db.MaterialBoolSpecs = MergeMaterialBoolSpecs(db.MaterialBoolSpecs, freshDb.MaterialBoolSpecs);
            db.Animations = MergeAnimationRecords(db.Animations, freshDb.Animations, rescannedFileKeys);
            db.Meshes = MergeMeshRecords(db.Meshes, freshDb.Meshes, rescannedFileKeys);
            db.FaceFXAssets = MergeFaceFXAssetRecords(db.FaceFXAssets, freshDb.FaceFXAssets, rescannedFileKeys);
            db.Particles = MergeParticleRecords(db.Particles, freshDb.Particles, rescannedFileKeys);
            db.Textures = MergeTextureRecords(db.Textures, freshDb.Textures, rescannedFileKeys);
            db.GUIElements = MergeGuiRecords(db.GUIElements, freshDb.GUIElements, rescannedFileKeys);
            MergeConversationsAndLines(db, freshDb, rescannedFileKeys, rescannedFilePaths, rescannedFilePairs);
            db.SequenceEvents = MergeSequenceEventRecords(db.SequenceEvents, freshDb.SequenceEvents, rescannedFileKeys);
            db.TlkStrings = MergeTlkRecords(db.TlkStrings, freshDb.TlkStrings, rescannedFileKeys);
            db.Actors = MergeActorRecords(db.Actors, freshDb.Actors, rescannedFileKeys);
            db.Tags = MergeTagRecords(db.Tags, freshDb.Tags, rescannedFileKeys);
            db.GestureTracks = MergeGestureTrackRecords(db.GestureTracks, freshDb.GestureTracks, rescannedFileKeys);
            db.PropActions = MergePropActionRecords(db.PropActions, freshDb.PropActions, rescannedFileKeys);
            db.MorphFaces = MergeMorphFaceRecords(db.MorphFaces, freshDb.MorphFaces, rescannedFileKeys);
            db.BioPlanetMaterials = MergeBioPlanetRecords(db.BioPlanetMaterials, freshDb.BioPlanetMaterials, rescannedFileKeys);
            MergePlotUsages(db.PlotUsages, freshDb.PlotUsages, rescannedFileKeys, game);
        }

        private static List<ClassRecord> MergeClassRecords(
            List<ClassRecord> existing,
            List<ClassRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var freshByName = new Dictionary<string, ClassRecord>(fresh?.Count ?? 0, StringComparer.Ordinal);
            if (fresh != null)
            {
                foreach (ClassRecord freshRec in fresh)
                {
                    if (!string.IsNullOrEmpty(freshRec?.Class))
                    {
                        freshByName[freshRec.Class] = freshRec;
                    }
                }
            }

            var result = new List<ClassRecord>((existing?.Count ?? 0) + freshByName.Count);
            var seenNames = new HashSet<string>(existing?.Count ?? 0, StringComparer.Ordinal);

            if (existing != null)
            {
                foreach (ClassRecord cr in existing)
                {
                    if (string.IsNullOrEmpty(cr?.Class))
                    {
                        continue;
                    }

                    seenNames.Add(cr.Class);
                    bool hasFresh = freshByName.TryGetValue(cr.Class, out ClassRecord freshRec);
                    bool defRescanned = rescannedFileKeys.Contains(cr.DefinitionFile);

                    ClassUsage[] existingUsages = cr.Usages ?? [];
                    bool anyUsageRescanned = false;
                    for (int i = 0; i < existingUsages.Length; i++)
                    {
                        if (rescannedFileKeys.Contains(existingUsages[i].FileKey))
                        {
                            anyUsageRescanned = true;
                            break;
                        }
                    }

                    // Fast path: untouched class record — keep existing array with zero allocations.
                    if (!hasFresh && !defRescanned && !anyUsageRescanned)
                    {
                        if (existingUsages.Length > 0 || cr.DefinitionFile >= 0)
                        {
                            result.Add(cr);
                        }
                        continue;
                    }

                    if (defRescanned)
                    {
                        cr.DefinitionFile = -1;
                        cr.DefinitionUIndex = 0;
                        cr.SuperClass = null;
                    }

                    int keptCount = existingUsages.Length;
                    if (anyUsageRescanned)
                    {
                        keptCount = 0;
                        for (int i = 0; i < existingUsages.Length; i++)
                        {
                            if (!rescannedFileKeys.Contains(existingUsages[i].FileKey))
                            {
                                keptCount++;
                            }
                        }
                    }

                    // If this class only existed in rescanned files, replace it completely with freshRec (avoiding stale PropertyRecords).
                    if (keptCount == 0 && cr.DefinitionFile < 0)
                    {
                        if (hasFresh)
                        {
                            ClassUsage[] freshUsages = freshRec.Usages ?? [];
                            if (freshUsages.Length > 0 || freshRec.DefinitionFile >= 0)
                            {
                                freshRec.IsModOnly = ComputeAllMod(freshUsages);
                                result.Add(freshRec);
                            }
                        }
                        continue;
                    }

                    int freshUsageCount = hasFresh && freshRec.Usages is not null ? freshRec.Usages.Length : 0;
                    ClassUsage[] mergedUsages;
                    if (!anyUsageRescanned && freshUsageCount == 0)
                    {
                        mergedUsages = existingUsages;
                    }
                    else
                    {
                        mergedUsages = new ClassUsage[keptCount + freshUsageCount];
                        int writeIdx = 0;
                        if (anyUsageRescanned)
                        {
                            for (int i = 0; i < existingUsages.Length; i++)
                            {
                                if (!rescannedFileKeys.Contains(existingUsages[i].FileKey))
                                {
                                    mergedUsages[writeIdx++] = existingUsages[i];
                                }
                            }
                        }
                        else if (keptCount > 0)
                        {
                            Array.Copy(existingUsages, 0, mergedUsages, 0, keptCount);
                            writeIdx = keptCount;
                        }

                        if (freshUsageCount > 0)
                        {
                            Array.Copy(freshRec.Usages, 0, mergedUsages, writeIdx, freshUsageCount);
                        }
                    }

                    if (hasFresh)
                    {
                        if (freshRec.DefinitionFile >= 0 && cr.DefinitionFile < 0)
                        {
                            cr.DefinitionFile = freshRec.DefinitionFile;
                            cr.DefinitionUIndex = freshRec.DefinitionUIndex;
                            cr.SuperClass = freshRec.SuperClass;
                        }

                        if (freshRec.PropertyRecords is { Length: > 0 })
                        {
                            if (cr.PropertyRecords is not { Length: > 0 })
                            {
                                cr.PropertyRecords = freshRec.PropertyRecords;
                            }
                            else
                            {
                                var propsByName = new Dictionary<string, PropertyRecord>(cr.PropertyRecords.Length + freshRec.PropertyRecords.Length, StringComparer.Ordinal);
                                foreach (PropertyRecord prop in cr.PropertyRecords)
                                {
                                    propsByName.TryAdd(prop.Property, prop);
                                }
                                foreach (PropertyRecord prop in freshRec.PropertyRecords)
                                {
                                    propsByName.TryAdd(prop.Property, prop);
                                }
                                cr.PropertyRecords = propsByName.Values.ToArray();
                            }
                        }
                    }

                    cr.Usages = mergedUsages;
                    cr.IsModOnly = ComputeAllMod(mergedUsages);
                    result.Add(cr);
                }
            }

            foreach (var (className, freshRec) in freshByName)
            {
                if (!seenNames.Add(className))
                {
                    continue;
                }

                ClassUsage[] freshUsages = freshRec.Usages ?? [];
                if (freshUsages.Length == 0 && freshRec.DefinitionFile < 0)
                {
                    continue;
                }

                freshRec.Usages = freshUsages;
                freshRec.IsModOnly = ComputeAllMod(freshUsages);
                result.Add(freshRec);
            }

            result.Sort(static (a, b) => string.Compare(a.Class, b.Class, StringComparison.CurrentCulture));
            return result;
        }

        private static bool ComputeAllMod(ClassUsage[] usages)
        {
            if (usages.Length == 0)
            {
                return false;
            }
            for (int i = 0; i < usages.Length; i++)
            {
                if (!usages[i].IsMod)
                {
                    return false;
                }
            }
            return true;
        }

        private static string GetMaterialKey(MaterialRecord m) =>
            !string.IsNullOrEmpty(m.InstancedFullPath)
                ? m.InstancedFullPath.ToLowerInvariant()
                : $"name:{m.MaterialName}\0{m.ParentPackage}\0{m.ClassName}".ToLowerInvariant();

        private static List<MaterialRecord> MergeMaterialRecords(
            List<MaterialRecord> existing,
            List<MaterialRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, MaterialRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (MaterialRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<MatUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = GetMaterialKey(rec);
                    byKey[key] = rec;
                    if (rec.Usages.Count > 0)
                    {
                        hadOtherUsages.Add(key);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (MaterialRecord freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    string key = GetMaterialKey(freshRec);
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;

                    if (!byKey.TryGetValue(key, out MaterialRecord target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                        if (freshRec.UsedOn is { Length: > 0 })
                        {
                            target.UsedOn = NormalizeMaterialUsageTargets((target.UsedOn ?? []).Concat(freshRec.UsedOn));
                        }
                        if (string.IsNullOrWhiteSpace(target.ParentMaterialKey) && !string.IsNullOrWhiteSpace(freshRec.ParentMaterialKey))
                        {
                            target.ParentMaterialKey = freshRec.ParentMaterialKey;
                        }
                        if (string.IsNullOrWhiteSpace(target.ParentPath) && !string.IsNullOrWhiteSpace(freshRec.ParentPath))
                        {
                            target.ParentPath = freshRec.ParentPath;
                        }
                    }
                }
            }

            var kept = new Dictionary<string, MaterialRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, mat) in byKey)
            {
                if (mat.Usages == null || mat.Usages.Count == 0)
                {
                    continue;
                }

                mat.IsDLCOnly = mat.Usages.All(u => u.IsInDLC);
                kept[key] = mat;
            }

            ResolveMaterialUsageTargets(kept);
            return kept.Values.OrderBy(x => x.MaterialName).ToList();
        }

        private static void ResolveMaterialUsageTargets(Dictionary<string, MaterialRecord> materials)
        {
            var resolvedTargets = new Dictionary<string, string[]>(materials.Count, StringComparer.OrdinalIgnoreCase);
            var visitedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, material) in materials)
            {
                if (resolvedTargets.TryGetValue(key, out string[] cachedTargets))
                {
                    material.UsedOn = cachedTargets;
                    continue;
                }

                visitedKeys.Clear();
                material.UsedOn = ResolveMaterialUsageTargets(key, material, materials, resolvedTargets, visitedKeys);
            }
        }

        private static string[] ResolveMaterialUsageTargets(
            string materialKey,
            MaterialRecord materialRecord,
            Dictionary<string, MaterialRecord> materials,
            Dictionary<string, string[]> resolvedTargets,
            HashSet<string> visitedKeys)
        {
            if (resolvedTargets.TryGetValue(materialKey, out string[] cachedTargets))
            {
                return cachedTargets;
            }

            if (!visitedKeys.Add(materialKey))
            {
                return materialRecord.UsedOn ?? [];
            }

            try
            {
                string[] localTargets = materialRecord.UsedOn ?? [];
                if (string.IsNullOrWhiteSpace(materialRecord.ParentMaterialKey)
                    || !materials.TryGetValue(materialRecord.ParentMaterialKey, out MaterialRecord parentMaterial))
                {
                    return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets);
                }

                string[] parentTargets = ResolveMaterialUsageTargets(materialRecord.ParentMaterialKey, parentMaterial, materials, resolvedTargets, visitedKeys);
                if (localTargets.Length == 0)
                {
                    return resolvedTargets[materialKey] = parentTargets;
                }
                if (parentTargets.Length == 0)
                {
                    return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets);
                }
                return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets.Concat(parentTargets));
            }
            finally
            {
                visitedKeys.Remove(materialKey);
            }
        }

        private static string[] NormalizeMaterialUsageTargets(IEnumerable<string> usageTargets)
        {
            if (usageTargets is null || (usageTargets is string[] arr && arr.Length == 0))
            {
                return [];
            }
            return usageTargets
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static List<MaterialBoolSpec> MergeMaterialBoolSpecs(
            List<MaterialBoolSpec> existing,
            List<MaterialBoolSpec> fresh)
        {
            var byName = new Dictionary<string, MaterialBoolSpec>(StringComparer.Ordinal);
            if (existing != null)
            {
                foreach (MaterialBoolSpec spec in existing)
                {
                    if (!string.IsNullOrEmpty(spec?.FilterName))
                    {
                        byName.TryAdd(spec.FilterName, spec);
                    }
                }
            }
            if (fresh != null)
            {
                foreach (MaterialBoolSpec spec in fresh)
                {
                    if (!string.IsNullOrEmpty(spec?.FilterName))
                    {
                        byName.TryAdd(spec.FilterName, spec);
                    }
                }
            }
            return byName.Values.OrderBy(x => x.FilterName).ToList();
        }

        private static string GetAnimationKey(AnimationRecord a) =>
            $"{a.AnimSequence}\0{a.SeqName}\0{a.AnimData}\0{a.IsAmbPerf}";

        private static List<AnimationRecord> MergeAnimationRecords(
            List<AnimationRecord> existing,
            List<AnimationRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, AnimationRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (AnimationRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<AnimUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = GetAnimationKey(rec);
                    if (rec.Usages.Count > 0)
                    {
                        if (!byKey.TryGetValue(key, out AnimationRecord existingForKey))
                        {
                            byKey[key] = rec;
                        }
                        else
                        {
                            existingForKey.Usages.AddRange(rec.Usages);
                        }
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        byKey.TryAdd(key, rec);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (AnimationRecord freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;
                    string key = GetAnimationKey(freshRec);

                    if (!byKey.TryGetValue(key, out AnimationRecord target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                    }
                }
            }

            var result = byKey.Values.Where(a => a.Usages is { Count: > 0 }).OrderBy(x => x.AnimSequence).ToList();
            foreach (AnimationRecord anim in result)
            {
                anim.IsModOnly = anim.Usages.All(u => u.IsInMod);
            }
            return result;
        }

        private static string GetMeshKey(MeshRecord m) =>
            !string.IsNullOrEmpty(m.InstancedFullPath)
                ? m.InstancedFullPath.ToLowerInvariant()
                : $"name:{m.MeshName}\0{m.IsSkeleton}".ToLowerInvariant();

        private static List<MeshRecord> MergeMeshRecords(
            List<MeshRecord> existing,
            List<MeshRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, MeshRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (MeshRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<MeshUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = GetMeshKey(rec);
                    byKey[key] = rec;
                    if (rec.Usages.Count > 0)
                    {
                        hadOtherUsages.Add(key);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (MeshRecord freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;
                    string key = GetMeshKey(freshRec);

                    if (!byKey.TryGetValue(key, out MeshRecord target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                        if (!freshRec.IsSkeleton && freshRec.CollisionStatus != StaticMeshCollisionStatus.Unknown)
                        {
                            target.CollisionStatus = freshRec.CollisionStatus;
                        }
                    }
                }
            }

            var result = byKey.Values.Where(m => m.Usages is { Count: > 0 }).OrderBy(x => x.MeshName).ToList();
            foreach (MeshRecord mesh in result)
            {
                mesh.IsModOnly = mesh.Usages.All(u => u.IsInMod);
            }
            return result;
        }

        private static List<FaceFXAssetRecord> MergeFaceFXAssetRecords(
            List<FaceFXAssetRecord> existing,
            List<FaceFXAssetRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, FaceFXAssetRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (FaceFXAssetRecord rec in existing)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.InstancedFullPath)) continue;
                    rec.Usages ??= new List<FaceFXAssetUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = rec.InstancedFullPath;
                    if (rec.Usages.Count > 0)
                    {
                        if (!byKey.TryGetValue(key, out FaceFXAssetRecord existingForKey))
                        {
                            byKey[key] = rec;
                        }
                        else
                        {
                            existingForKey.Usages.AddRange(rec.Usages);
                        }
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        byKey.TryAdd(key, rec);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (FaceFXAssetRecord freshRec in fresh)
                {
                    if (freshRec == null || string.IsNullOrEmpty(freshRec.InstancedFullPath)) continue;
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;
                    string key = freshRec.InstancedFullPath;

                    if (!byKey.TryGetValue(key, out FaceFXAssetRecord target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                    }
                }
            }

            var result = byKey.Values.Where(f => f.Usages is { Count: > 0 }).OrderBy(x => x.InstancedFullPath).ToList();
            foreach (FaceFXAssetRecord rec in result)
            {
                rec.IsModOnly = rec.Usages.All(u => u.IsInMod);
            }
            return result;
        }

        private static string GetParticleKey(ParticleSysRecord p) =>
            !string.IsNullOrEmpty(p.InstancedFullPath)
                ? p.InstancedFullPath.ToLowerInvariant()
                : $"name:{p.PSName}\0{p.ParentPackage}\0{p.VFXType}".ToLowerInvariant();

        private static List<ParticleSysRecord> MergeParticleRecords(
            List<ParticleSysRecord> existing,
            List<ParticleSysRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, ParticleSysRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (ParticleSysRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<ParticleSysUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = GetParticleKey(rec);
                    byKey[key] = rec;
                    if (rec.Usages.Count > 0)
                    {
                        hadOtherUsages.Add(key);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (ParticleSysRecord freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;
                    string key = GetParticleKey(freshRec);

                    if (!byKey.TryGetValue(key, out ParticleSysRecord target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                    }
                }
            }

            var result = byKey.Values.Where(p => p.Usages is { Count: > 0 }).OrderBy(x => x.PSName).ToList();
            foreach (ParticleSysRecord ps in result)
            {
                ps.IsModOnly = ps.Usages.All(u => u.IsInMod);
                ps.IsDLCOnly = ps.Usages.All(u => u.IsInDLC);
            }
            return result;
        }

        private static string GetTextureKey(TextureRecord t) =>
            !string.IsNullOrEmpty(t.InstancedFullPath)
                ? t.InstancedFullPath.ToLowerInvariant()
                : $"name:{t.TextureName}\0{t.ParentPackage}\0{t.ClassName}".ToLowerInvariant();

        private static List<TextureRecord> MergeTextureRecords(
            List<TextureRecord> existing,
            List<TextureRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, TextureRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (TextureRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<TextureUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = GetTextureKey(rec);
                    byKey[key] = rec;
                    if (rec.Usages.Count > 0)
                    {
                        hadOtherUsages.Add(key);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (TextureRecord freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;
                    string key = GetTextureKey(freshRec);

                    if (!byKey.TryGetValue(key, out TextureRecord target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                    }
                }
            }

            var result = byKey.Values.Where(t => t.Usages is { Count: > 0 }).OrderBy(x => x.TextureName).ToList();
            foreach (TextureRecord tex in result)
            {
                tex.IsModOnly = tex.Usages.All(u => u.IsInMod);
                tex.IsDLCOnly = tex.Usages.All(u => u.IsInDLC);
            }
            return result;
        }

        private static List<GUIElement> MergeGuiRecords(
            List<GUIElement> existing,
            List<GUIElement> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, GUIElement>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (GUIElement rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<GUIUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = rec.GUIName ?? string.Empty;
                    if (rec.Usages.Count > 0)
                    {
                        if (!byKey.TryGetValue(key, out GUIElement existingForKey))
                        {
                            byKey[key] = rec;
                        }
                        else
                        {
                            existingForKey.Usages.AddRange(rec.Usages);
                        }
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        byKey.TryAdd(key, rec);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (GUIElement freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    var freshUsages = DeduplicateUsages(freshRec.Usages);
                    if (freshUsages.Count == 0) continue;
                    string key = freshRec.GUIName ?? string.Empty;

                    if (!byKey.TryGetValue(key, out GUIElement target) || !hadOtherUsages.Contains(key))
                    {
                        freshRec.Usages = freshUsages;
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
                    }
                }
            }

            var result = byKey.Values.Where(g => g.Usages is { Count: > 0 }).OrderBy(x => x.GUIName).ToList();
            foreach (GUIElement gui in result)
            {
                gui.IsModOnly = gui.Usages.All(u => u.IsInMod);
            }
            return result;
        }

        private static void MergeConversationsAndLines(
            AssetDB db,
            AssetDB freshDb,
            HashSet<int> rescannedFileKeys,
            HashSet<string> rescannedFilePaths,
            HashSet<(string FileName, string ContentDir)> rescannedFilePairs)
        {
            var byKey = new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase);
            var rescannedConvoNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (db.Conversations != null)
            {
                foreach (Conversation convo in db.Conversations)
                {
                    if (convo == null) continue;
                    string key = convo.ConvName ?? string.Empty;

                    if (convo.ConvFile is { FileKey: >= 0 } && rescannedFileKeys.Contains(convo.ConvFile.FileKey))
                    {
                        if (!string.IsNullOrEmpty(convo.ConvName))
                        {
                            rescannedConvoNames.Add(convo.ConvName);
                        }
                        convo.ConvFile = new FileKeyExportPair(-1, 0);
                        convo.IsAmbient = false;
                        convo.StageDirections = new List<ConversationStageDirection>();
                    }

                    if (MatchesRescannedPackagePath(convo.PackageName, rescannedFilePaths, rescannedFilePairs))
                    {
                        convo.PackageName = null;
                        convo.ConversationExportIndex = 0;
                        convo.OwnerObjectRef = 0;
                        convo.OwnerFriendlyName = null;
                    }

                    byKey[key] = convo;
                }
            }

            if (freshDb.Conversations != null)
            {
                foreach (Conversation freshConvo in freshDb.Conversations)
                {
                    if (freshConvo == null) continue;
                    string key = freshConvo.ConvName ?? string.Empty;

                    if (!byKey.TryGetValue(key, out Conversation target))
                    {
                        byKey[key] = freshConvo;
                        if (freshConvo.ConvFile is { FileKey: >= 0 } && !string.IsNullOrEmpty(freshConvo.ConvName))
                        {
                            rescannedConvoNames.Add(freshConvo.ConvName);
                        }
                        continue;
                    }

                    if (freshConvo.ConvFile is { FileKey: >= 0 })
                    {
                        target.ConvName = freshConvo.ConvName;
                        target.IsAmbient = freshConvo.IsAmbient;
                        target.ConvFile = freshConvo.ConvFile;
                        target.StageDirections = freshConvo.StageDirections ?? new List<ConversationStageDirection>();
                        if (!string.IsNullOrEmpty(freshConvo.ConvName))
                        {
                            rescannedConvoNames.Add(freshConvo.ConvName);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(freshConvo.PackageName))
                    {
                        target.PackageName = freshConvo.PackageName;
                        target.ConversationExportIndex = freshConvo.ConversationExportIndex;
                        target.OwnerObjectRef = freshConvo.OwnerObjectRef;
                        target.OwnerFriendlyName = freshConvo.OwnerFriendlyName;
                    }
                }
            }

            db.Conversations = byKey.Values
                .Where(c => (c.ConvFile != null && c.ConvFile.FileKey >= 0) || !string.IsNullOrWhiteSpace(c.PackageName))
                .ToList();

            var linesByStrRef = new Dictionary<int, ConvoLine>();
            if (db.Lines != null)
            {
                foreach (ConvoLine line in db.Lines)
                {
                    if (line == null) continue;
                    if (!string.IsNullOrEmpty(line.Convo) && rescannedConvoNames.Contains(line.Convo))
                    {
                        continue;
                    }
                    linesByStrRef[line.StrRef] = line;
                }
            }

            if (freshDb.Lines != null)
            {
                foreach (ConvoLine freshLine in freshDb.Lines)
                {
                    if (freshLine == null) continue;
                    linesByStrRef[freshLine.StrRef] = freshLine;
                }
            }

            db.Lines = linesByStrRef.Values.OrderBy(x => x.StrRef).ToList();
        }

        private static bool MatchesRescannedPackagePath(
            string packagePath,
            HashSet<string> rescannedFilePaths,
            HashSet<(string FileName, string ContentDir)> rescannedFilePairs)
        {
            if (string.IsNullOrWhiteSpace(packagePath))
            {
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(packagePath);
                if (rescannedFilePaths.Contains(fullPath))
                {
                    return true;
                }
            }
            catch
            {
                // Fall back to filename + content directory matching below.
            }

            string fileName = Path.GetFileName(packagePath);
            string contentDir = AssetDBPlotUpdater.GetContentDirectoryName(packagePath);
            return !string.IsNullOrEmpty(fileName)
                   && !string.IsNullOrEmpty(contentDir)
                   && rescannedFilePairs.Contains((fileName, contentDir));
        }

        private static List<SequenceEventRecord> MergeSequenceEventRecords(
            List<SequenceEventRecord> existing,
            List<SequenceEventRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<(SequenceEventType, string), SequenceEventRecord>();

            if (existing != null)
            {
                foreach (SequenceEventRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<SequenceEventUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    var key = (rec.EventType, (rec.SequenceEventValue ?? string.Empty).ToLowerInvariant());
                    byKey[key] = rec;
                }
            }

            if (fresh != null)
            {
                foreach (SequenceEventRecord freshRec in fresh)
                {
                    if (freshRec == null || freshRec.Usages is not { Count: > 0 }) continue;
                    var key = (freshRec.EventType, (freshRec.SequenceEventValue ?? string.Empty).ToLowerInvariant());
                    if (!byKey.TryGetValue(key, out SequenceEventRecord target))
                    {
                        byKey[key] = freshRec;
                    }
                    else
                    {
                        target.Usages.AddRange(freshRec.Usages);
                    }
                }
            }

            var result = byKey.Values
                .Where(r => r.Usages is { Count: > 0 })
                .OrderBy(x => x.EventType)
                .ThenBy(x => x.SequenceEventValue, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (SequenceEventRecord rec in result)
            {
                rec.IsModOnly = rec.Usages.All(u => u.IsInMod);
                rec.IsDLCOnly = rec.Usages.All(u => u.IsInDLC);
            }
            return result;
        }

        private static List<TlkStringRecord> MergeTlkRecords(
            List<TlkStringRecord> existing,
            List<TlkStringRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byId = new Dictionary<int, TlkStringRecord>();

            if (existing != null)
            {
                foreach (TlkStringRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<TlkUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    byId[rec.StringID] = rec;
                }
            }

            if (fresh != null)
            {
                foreach (TlkStringRecord freshRec in fresh)
                {
                    if (freshRec == null || freshRec.Usages is not { Count: > 0 }) continue;
                    if (!byId.TryGetValue(freshRec.StringID, out TlkStringRecord target))
                    {
                        byId[freshRec.StringID] = freshRec;
                    }
                    else
                    {
                        target.Usages.AddRange(freshRec.Usages);
                    }
                }
            }

            return byId.Values
                .Where(r => r.Usages is { Count: > 0 })
                .OrderBy(x => x.StringID)
                .ToList();
        }

        private static string GetActorKey(ActorRecord a) =>
            $"{a.ActorName}\0{a.Tag}\0{(int)a.ActorType}";

        private static List<ActorRecord> MergeActorRecords(
            List<ActorRecord> existing,
            List<ActorRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byKey = new Dictionary<string, ActorRecord>(StringComparer.OrdinalIgnoreCase);
            var hadOtherUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (ActorRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<ActorUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    string key = GetActorKey(rec);
                    if (rec.Usages.Count > 0)
                    {
                        if (!byKey.TryGetValue(key, out ActorRecord existingForKey))
                        {
                            byKey[key] = rec;
                        }
                        else
                        {
                            existingForKey.Usages.AddRange(rec.Usages);
                        }
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        byKey.TryAdd(key, rec);
                    }
                }
            }

            if (fresh != null)
            {
                foreach (ActorRecord freshRec in fresh)
                {
                    if (freshRec == null || freshRec.Usages is not { Count: > 0 }) continue;
                    string key = GetActorKey(freshRec);

                    if (!byKey.TryGetValue(key, out ActorRecord target) || !hadOtherUsages.Contains(key))
                    {
                        byKey[key] = freshRec;
                        hadOtherUsages.Add(key);
                    }
                    else
                    {
                        target.Usages.AddRange(freshRec.Usages);
                    }
                }
            }

            var result = byKey.Values
                .Where(a => a.Usages is { Count: > 0 })
                .OrderBy(x => x.ActorName, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (ActorRecord actor in result)
            {
                actor.IsModOnly = actor.Usages.All(u => u.IsInMod);
            }
            return result;
        }

        private static List<TagRecord> MergeTagRecords(
            List<TagRecord> existing,
            List<TagRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var byTag = new Dictionary<string, TagRecord>(StringComparer.OrdinalIgnoreCase);
            var modifiedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (existing != null)
            {
                foreach (TagRecord rec in existing)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.Tag)) continue;
                    rec.Usages ??= new List<TagUsage>();
                    if (rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey)) > 0)
                    {
                        modifiedTags.Add(rec.Tag);
                    }
                    byTag[rec.Tag] = rec;
                }
            }

            if (fresh != null)
            {
                foreach (TagRecord freshRec in fresh)
                {
                    if (freshRec == null || string.IsNullOrEmpty(freshRec.Tag) || freshRec.Usages is not { Count: > 0 }) continue;
                    if (!byTag.TryGetValue(freshRec.Tag, out TagRecord target))
                    {
                        byTag[freshRec.Tag] = freshRec;
                    }
                    else
                    {
                        target.Usages.AddRange(freshRec.Usages);
                    }
                    modifiedTags.Add(freshRec.Tag);
                }
            }

            var result = byTag.Values
                .Where(t => t.Usages is { Count: > 0 })
                .OrderBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (TagRecord tag in result)
            {
                if (!modifiedTags.Contains(tag.Tag))
                {
                    continue;
                }

                tag.Usages = tag.Usages
                    .OrderBy(usage => usage.FileKey)
                    .ThenBy(usage => usage.UIndex)
                    .ThenBy(usage => usage.Context)
                    .ToList();
                tag.IsModOnly = tag.Usages.Count > 0 && tag.Usages.All(usage => usage.IsInMod);
            }
            return result;
        }

        private static List<GestureTrackRecord> MergeGestureTrackRecords(
            List<GestureTrackRecord> existing,
            List<GestureTrackRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var kept = new List<GestureTrackRecord>();
            if (existing != null)
            {
                foreach (GestureTrackRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<GestureTrackUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    if (rec.Usages.Count > 0)
                    {
                        rec.IsModOnly = rec.Usages.All(u => u.IsInMod);
                        kept.Add(rec);
                    }
                }
            }

            if (fresh != null)
            {
                kept.AddRange(fresh.Where(r => r?.Usages is { Count: > 0 }));
            }

            return kept.OrderBy(x => x.TrackName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<PropActionRecord> MergePropActionRecords(
            List<PropActionRecord> existing,
            List<PropActionRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var kept = new List<PropActionRecord>();
            if (existing != null)
            {
                foreach (PropActionRecord rec in existing)
                {
                    if (rec == null) continue;
                    if (rescannedFileKeys.Contains(rec.SourceFileKey))
                    {
                        continue;
                    }
                    kept.Add(rec);
                }
            }

            if (fresh != null)
            {
                kept.AddRange(fresh.Where(r => r != null));
            }

            return kept
                .OrderBy(x => x.PropName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.ActionName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.SourceFileKey)
                .ThenBy(x => x.SourceTrackUIndex)
                .ThenBy(x => x.SourceKeyIndex)
                .ToList();
        }

        private static List<BioMorphFaceRecord> MergeMorphFaceRecords(
            List<BioMorphFaceRecord> existing,
            List<BioMorphFaceRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var kept = new List<BioMorphFaceRecord>();
            if (existing != null)
            {
                kept.AddRange(existing.Where(r => r != null && !rescannedFileKeys.Contains(r.FileKey)));
            }
            if (fresh != null)
            {
                kept.AddRange(fresh.Where(r => r != null));
            }

            return kept
                .OrderBy(face => face.Species)
                .ThenBy(face => face.BaseHeadName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(face => face.MorphName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(face => face.FileKey)
                .ThenBy(face => face.UIndex)
                .ToList();
        }

        private static List<BioPlanetMaterialProfileRecord> MergeBioPlanetRecords(
            List<BioPlanetMaterialProfileRecord> existing,
            List<BioPlanetMaterialProfileRecord> fresh,
            HashSet<int> rescannedFileKeys)
        {
            var kept = new List<BioPlanetMaterialProfileRecord>();
            if (existing != null)
            {
                kept.AddRange(existing.Where(r => r != null && !rescannedFileKeys.Contains(r.FileKey)));
            }
            if (fresh != null)
            {
                kept.AddRange(fresh.Where(r => r != null));
            }

            return kept
                .OrderBy(profile => profile.Layer)
                .ThenBy(profile => profile.PlanetName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(profile => profile.FileKey)
                .ThenBy(profile => profile.PlanetUIndex)
                .ToList();
        }

        private static void MergePlotUsages(
            PlotUsageDB existing,
            PlotUsageDB fresh,
            HashSet<int> rescannedFileKeys,
            MEGame game)
        {
            HashSet<int> modConditionalIds = null;
            HashSet<int> modTransitionIds = null;
            if (PlotDatabases.HasModPlotDatabase(game))
            {
                ModPlotContainer modContainer = PlotDatabases.GetModPlotContainerForGame(game);
                if (modContainer?.Mods != null)
                {
                    modConditionalIds = new HashSet<int>();
                    modTransitionIds = new HashSet<int>();
                    foreach (ModPlotDatabase mod in modContainer.Mods)
                    {
                        foreach (int id in mod.Conditionals.Keys)
                        {
                            if (id >= 0) modConditionalIds.Add(id);
                        }
                        foreach (int id in mod.Transitions.Keys)
                        {
                            if (id >= 0) modTransitionIds.Add(id);
                        }
                    }
                }
            }

            existing.Bools = MergePlotRecordList(existing.Bools, fresh?.Bools, PlotRecordType.Bool, rescannedFileKeys, preservedIds: null);
            existing.Ints = MergePlotRecordList(existing.Ints, fresh?.Ints, PlotRecordType.Int, rescannedFileKeys, preservedIds: null);
            existing.Floats = MergePlotRecordList(existing.Floats, fresh?.Floats, PlotRecordType.Float, rescannedFileKeys, preservedIds: null);
            existing.Conditionals = MergePlotRecordList(existing.Conditionals, fresh?.Conditionals, PlotRecordType.Conditional, rescannedFileKeys, modConditionalIds);
            existing.Transitions = MergePlotRecordList(existing.Transitions, fresh?.Transitions, PlotRecordType.Transition, rescannedFileKeys, modTransitionIds);
            existing.LoadPlotPaths(game);
        }

        private static List<PlotRecord> MergePlotRecordList(
            List<PlotRecord> existing,
            List<PlotRecord> fresh,
            PlotRecordType type,
            HashSet<int> rescannedFileKeys,
            HashSet<int> preservedIds)
        {
            var byId = new Dictionary<int, PlotRecord>();

            if (existing != null)
            {
                foreach (PlotRecord rec in existing)
                {
                    if (rec == null) continue;
                    rec.Usages ??= new List<PlotUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
                    if (rec.BaseUsage != null && rescannedFileKeys.Contains(rec.BaseUsage.FileKey))
                    {
                        rec.BaseUsage = null;
                    }
                    byId[rec.ElementID] = rec;
                }
            }

            if (fresh != null)
            {
                foreach (PlotRecord freshRec in fresh)
                {
                    if (freshRec == null) continue;
                    if (!byId.TryGetValue(freshRec.ElementID, out PlotRecord target))
                    {
                        target = new PlotRecord(type, freshRec.ElementID);
                        byId[freshRec.ElementID] = target;
                    }

                    if (freshRec.Usages is { Count: > 0 })
                    {
                        target.Usages.AddRange(freshRec.Usages);
                    }

                    if (freshRec.BaseUsage != null
                        && (target.BaseUsage == null || freshRec.BaseUsage.FileKey >= target.BaseUsage.FileKey))
                    {
                        target.BaseUsage = freshRec.BaseUsage;
                    }
                }
            }

            return byId.Values
                .Where(r => r.BaseUsage != null
                            || r.Usages is { Count: > 0 }
                            || (preservedIds != null && preservedIds.Contains(r.ElementID)))
                .OrderBy(r => r.ElementID)
                .ToList();
        }

        private static List<TUsage> DeduplicateUsages<TUsage>(List<TUsage> usages) where TUsage : IAssetUsage
        {
            if (usages == null || usages.Count == 0)
            {
                return [];
            }

            var seen = new HashSet<(int FileKey, int UIndex)>();
            var deduped = new List<TUsage>(usages.Count);
            foreach (TUsage usage in usages)
            {
                if (seen.Add((usage.FileKey, usage.UIndex)))
                {
                    deduped.Add(usage);
                }
            }
            return deduped;
        }

        private static AssetDBFileUpdateResult Fail(MEGame game, string dbPath, string message) =>
            new()
            {
                Game = game,
                DatabasePath = dbPath,
                Success = false,
                ErrorMessage = message
            };

        private sealed class FilePairComparer : IEqualityComparer<(string FileName, string ContentDir)>
        {
            public static readonly FilePairComparer Instance = new();

            public bool Equals((string FileName, string ContentDir) x, (string FileName, string ContentDir) y) =>
                string.Equals(x.FileName, y.FileName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ContentDir, y.ContentDir, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string FileName, string ContentDir) obj) =>
                HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FileName ?? string.Empty),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ContentDir ?? string.Empty));
        }
    }
}
