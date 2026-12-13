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
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> DatabaseLocks = new(StringComparer.OrdinalIgnoreCase);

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

            SemaphoreSlim dbLock = DatabaseLocks.GetOrAdd(Path.GetFullPath(dbPath), static _ => new SemaphoreSlim(1, 1));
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

                var filesToScan = new List<(string FilePath, string FileName, string ContentDir, int FileKey)>();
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

                    string contentDir = AssetDBPlotUpdater.GetContentDirectoryName(fullPath);
                    if (string.IsNullOrWhiteSpace(contentDir))
                    {
                        skippedFileNames.Add(fileName);
                        skippedReasons.Add($"{fileName} is not inside a CookedPC / CookedPCConsole folder.");
                        continue;
                    }

                    bool isCnd = fullPath.EndsWith(".cnd", StringComparison.OrdinalIgnoreCase);
                    bool isBin = !isCnd && fullPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase);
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

                    int fileKey = GetOrAddFileKey(fileName, contentDir);
                    filesToScan.Add((fullPath, fileName, contentDir, fileKey));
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

                for (int i = 0; i < filesToScan.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (fullPath, fileName, contentDir, fileKey) = filesToScan[i];
                    progress?.Invoke(filesToScan.Count == 1
                        ? $"Scanning {fileName}..."
                        : $"Scanning {fileName} ({i + 1}/{filesToScan.Count})...");

                    var scanner = new SingleFileScanner(fullPath, fileKey, scanOptions);
                    scanner.DumpPackageFile(game, freshConcurrentDb);

                    rescannedFileKeys.Add(fileKey);
                    rescannedFilePaths.Add(fullPath);
                    rescannedFilePairs.Add((fileName, contentDir));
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
                    ScannedFiles = filesToScan.Select(f => f.FileName).ToList(),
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
            var byName = new Dictionary<string, ClassRecord>(StringComparer.Ordinal);
            var remainingUsageLists = new Dictionary<string, List<ClassUsage>>(StringComparer.Ordinal);

            if (existing != null)
            {
                foreach (ClassRecord cr in existing)
                {
                    if (string.IsNullOrEmpty(cr?.Class))
                    {
                        continue;
                    }

                    var keptUsages = (cr.Usages ?? []).Where(u => !rescannedFileKeys.Contains(u.FileKey)).ToList();
                    if (rescannedFileKeys.Contains(cr.DefinitionFile))
                    {
                        cr.DefinitionFile = -1;
                        cr.DefinitionUIndex = 0;
                        cr.SuperClass = null;
                    }

                    byName[cr.Class] = cr;
                    remainingUsageLists[cr.Class] = keptUsages;
                }
            }

            if (fresh != null)
            {
                foreach (ClassRecord freshRec in fresh)
                {
                    if (string.IsNullOrEmpty(freshRec?.Class))
                    {
                        continue;
                    }

                    if (!byName.TryGetValue(freshRec.Class, out ClassRecord target))
                    {
                        byName[freshRec.Class] = freshRec;
                        remainingUsageLists[freshRec.Class] = [.. freshRec.Usages ?? []];
                        continue;
                    }

                    if (freshRec.DefinitionFile >= 0 && target.DefinitionFile < 0)
                    {
                        target.DefinitionFile = freshRec.DefinitionFile;
                        target.DefinitionUIndex = freshRec.DefinitionUIndex;
                        target.SuperClass = freshRec.SuperClass;
                    }

                    if (freshRec.PropertyRecords is { Length: > 0 })
                    {
                        if (target.PropertyRecords is not { Length: > 0 })
                        {
                            target.PropertyRecords = freshRec.PropertyRecords;
                        }
                        else
                        {
                            var propsByName = new Dictionary<string, PropertyRecord>(target.PropertyRecords.Length + freshRec.PropertyRecords.Length, StringComparer.Ordinal);
                            foreach (PropertyRecord prop in target.PropertyRecords)
                            {
                                propsByName.TryAdd(prop.Property, prop);
                            }
                            foreach (PropertyRecord prop in freshRec.PropertyRecords)
                            {
                                propsByName.TryAdd(prop.Property, prop);
                            }
                            target.PropertyRecords = propsByName.Values.ToArray();
                        }
                    }

                    if (freshRec.Usages is { Length: > 0 })
                    {
                        remainingUsageLists[freshRec.Class].AddRange(freshRec.Usages);
                    }
                }
            }

            var result = new List<ClassRecord>(byName.Count);
            foreach (var (className, rec) in byName)
            {
                List<ClassUsage> usages = remainingUsageLists[className];
                if (usages.Count == 0 && rec.DefinitionFile < 0)
                {
                    continue;
                }

                rec.Usages = usages.ToArray();
                rec.IsModOnly = rec.Usages.Length > 0 && rec.Usages.All(u => u.IsMod);
                result.Add(rec);
            }

            return result.OrderBy(x => x.Class).ToList();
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
            var resolvedTargets = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, material) in materials)
            {
                material.UsedOn = ResolveMaterialUsageTargets(key, material, materials, resolvedTargets, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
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

            string[] localTargets = materialRecord.UsedOn ?? [];
            if (string.IsNullOrWhiteSpace(materialRecord.ParentMaterialKey)
                || !materials.TryGetValue(materialRecord.ParentMaterialKey, out MaterialRecord parentMaterial))
            {
                return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets);
            }

            string[] parentTargets = ResolveMaterialUsageTargets(materialRecord.ParentMaterialKey, parentMaterial, materials, resolvedTargets, visitedKeys);
            return resolvedTargets[materialKey] = NormalizeMaterialUsageTargets(localTargets.Concat(parentTargets));
        }

        private static string[] NormalizeMaterialUsageTargets(IEnumerable<string> usageTargets) =>
            (usageTargets ?? [])
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(target => target, StringComparer.OrdinalIgnoreCase)
                .ToArray();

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
                    }
                    else
                    {
                        target.Usages.AddRange(freshUsages);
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
                    byKey[key] = rec;
                    if (rec.Usages.Count > 0)
                    {
                        hadOtherUsages.Add(key);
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

            if (existing != null)
            {
                foreach (TagRecord rec in existing)
                {
                    if (rec == null || string.IsNullOrEmpty(rec.Tag)) continue;
                    rec.Usages ??= new List<TagUsage>();
                    rec.Usages.RemoveAll(u => rescannedFileKeys.Contains(u.FileKey));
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
                }
            }

            var result = byTag.Values
                .Where(t => t.Usages is { Count: > 0 })
                .OrderBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (TagRecord tag in result)
            {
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
            existing.Bools = MergePlotRecordList(existing.Bools, fresh?.Bools, PlotRecordType.Bool, rescannedFileKeys);
            existing.Ints = MergePlotRecordList(existing.Ints, fresh?.Ints, PlotRecordType.Int, rescannedFileKeys);
            existing.Floats = MergePlotRecordList(existing.Floats, fresh?.Floats, PlotRecordType.Float, rescannedFileKeys);
            existing.Conditionals = MergePlotRecordList(existing.Conditionals, fresh?.Conditionals, PlotRecordType.Conditional, rescannedFileKeys);
            existing.Transitions = MergePlotRecordList(existing.Transitions, fresh?.Transitions, PlotRecordType.Transition, rescannedFileKeys);
            existing.LoadPlotPaths(game);
        }

        private static List<PlotRecord> MergePlotRecordList(
            List<PlotRecord> existing,
            List<PlotRecord> fresh,
            PlotRecordType type,
            HashSet<int> rescannedFileKeys)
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
                .Where(r => r.BaseUsage != null || r.Usages is { Count: > 0 })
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
