using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BinaryPack;
using LegendaryExplorer.Tools.AssetDatabase.Scanners;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.Databases;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public sealed class AssetDBPlotUpdateResult
    {
        public MEGame Game { get; init; }
        public string DatabasePath { get; init; }
        public bool Success { get; init; }
        public string ErrorMessage { get; init; }
        public AssetDB UpdatedDatabase { get; init; }
        public int ScannedCndFiles { get; init; }
        public int ScannedPackageFiles { get; init; }
        public int AddedFileEntries { get; init; }
        public int TotalTransitions { get; init; }
        public int TotalConditionals { get; init; }
        public int AddedTransitions { get; init; }
        public int AddedConditionals { get; init; }
        public int SyncedModPlotTransitions { get; init; }
        public int SyncedModPlotConditionals { get; init; }
    }

    /// <summary>
    /// Incrementally updates state transition (<c>BioStateEventMap</c>) and conditional (<c>.cnd</c> /
    /// <c>BioAutoConditionals</c>) definitions, usages, and plot paths in an existing <see cref="AssetDB"/>
    /// without running a full Asset Database regeneration.
    /// </summary>
    public static class AssetDBPlotUpdater
    {
        private static readonly HashSet<string> PackageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".u", ".upk", ".sfm", ".pcc"
        };

        private static readonly string[] PlotPackagePrefixes =
        [
            "Startup",
            "PlotManager",
            "SFXGame",
            "BioAutoConditionals"
        ];

        /// <summary>
        /// Resolves the best Asset Database game to update for the given Plot Database tab game
        /// (prefers the requested game, falling back to its OT counterpart if only the OT database exists).
        /// </summary>
        public static MEGame ResolveTargetDatabaseGame(MEGame preferredGame, Func<MEGame, string> dbPathResolver = null)
        {
            dbPathResolver ??= AssetDatabaseWindow.GetDBPath;
            if (preferredGame == MEGame.Unknown)
            {
                return MEGame.Unknown;
            }

            string preferredPath = dbPathResolver(preferredGame);
            if (!string.IsNullOrEmpty(preferredPath) && File.Exists(preferredPath))
            {
                return preferredGame;
            }

            MEGame counterpart = preferredGame.IsLEGame() ? preferredGame.ToOTVersion() : preferredGame.ToLEVersion();
            if (counterpart != preferredGame && counterpart != MEGame.Unknown)
            {
                string counterpartPath = dbPathResolver(counterpart);
                if (!string.IsNullOrEmpty(counterpartPath) && File.Exists(counterpartPath))
                {
                    return counterpart;
                }
            }

            return preferredGame;
        }

        /// <summary>
        /// Resolves the target Asset Database game from an open file path (such as a <c>.cnd</c> file),
        /// falling back to <see cref="ResolveTargetDatabaseGame"/> when the path is not inside a configured game install.
        /// </summary>
        public static MEGame ResolveTargetDatabaseGameForFile(
            string filePath,
            MEGame fallbackGame = MEGame.LE3,
            Func<MEGame, string> gamePathResolver = null,
            Func<MEGame, string> dbPathResolver = null)
        {
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                gamePathResolver ??= MEDirectories.GetDefaultGamePath;
                string normalizedFile = Path.GetFullPath(filePath);
                MEGame[] candidates = [MEGame.LE3, MEGame.ME3, MEGame.LE2, MEGame.ME2, MEGame.LE1, MEGame.ME1];
                foreach (MEGame candidate in candidates)
                {
                    string root = gamePathResolver(candidate);
                    if (string.IsNullOrWhiteSpace(root))
                    {
                        continue;
                    }

                    string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                            + Path.DirectorySeparatorChar;
                    if (normalizedFile.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }

            return ResolveTargetDatabaseGame(fallbackGame, dbPathResolver);
        }

        public static string FormatSummary(AssetDBPlotUpdateResult result)
        {
            if (result == null)
            {
                return string.Empty;
            }

            if (!result.Success)
            {
                return result.ErrorMessage ?? "Asset Database update failed.";
            }

            return $"Updated {result.Game} Asset DB: {result.TotalTransitions} transitions (+{result.AddedTransitions}), " +
                   $"{result.TotalConditionals} conditionals (+{result.AddedConditionals}) " +
                   $"(scanned {result.ScannedCndFiles} .cnd, {result.ScannedPackageFiles} pkg).";
        }

        public static Task<AssetDBPlotUpdateResult> UpdatePlotDefinitionsAsync(
            MEGame game,
            Action<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            string dbPath = AssetDatabaseWindow.GetDBPath(game);
            string gameRoot = MEDirectories.GetDefaultGamePath(game);
            return UpdatePlotDefinitionsAsync(game, dbPath, gameRoot, progress, cancellationToken);
        }

        internal static Task<AssetDBPlotUpdateResult> UpdatePlotDefinitionsAsync(
            MEGame game,
            string dbPath,
            string gameRoot,
            Action<string> progress = null,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() => UpdatePlotDefinitionsCore(game, dbPath, gameRoot, progress, cancellationToken), cancellationToken);
        }

        private static AssetDBPlotUpdateResult UpdatePlotDefinitionsCore(
            MEGame game,
            string dbPath,
            string gameRoot,
            Action<string> progress,
            CancellationToken cancellationToken)
        {
            if (!AssetDBFileUpdater.IsSupportedGame(game))
            {
                return Fail(game, dbPath, game == MEGame.Unknown
                    ? "No game is selected."
                    : $"Asset Database plot updates are not supported for {game}.");
            }

            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                return Fail(game, dbPath, $"No Asset Database found for {game}. Generate the {game} Asset Database first.");
            }

            SemaphoreSlim dbLock = AssetDBFileUpdater.GetDatabaseLock(dbPath);
            dbLock.Wait(cancellationToken);
            try
            {
                progress?.Invoke($"Loading {game} Asset Database...");
                cancellationToken.ThrowIfCancellationRequested();

                AssetDB db = LoadDatabaseArchive(game, dbPath, out string loadError);
                if (db == null)
                {
                    return Fail(game, dbPath, loadError ?? $"Failed to load {game} Asset Database.");
                }

                db.PlotUsages ??= new PlotUsageDB();
                db.FileList ??= new List<FileNameDirKeyPair>();
                db.ContentDir ??= new List<string>();
                if (db.ContentDir.Count == 0)
                {
                    db.ContentDir.Add("Unknown");
                }

                int beforeFileCount = db.FileList.Count;
                var existingTransitionIds = new HashSet<int>(db.PlotUsages.Transitions.Select(r => r.ElementID));
                var existingConditionalIds = new HashSet<int>(db.PlotUsages.Conditionals.Select(r => r.ElementID));

                var rescannedCndFileKeys = new HashSet<int>();
                var rescannedPkgFileKeys = new HashSet<int>();
                var freshDb = new ConcurrentAssetDB();
                int scannedCndFiles = 0;
                int scannedPackageFiles = 0;

                if (!string.IsNullOrWhiteSpace(gameRoot) && Directory.Exists(gameRoot))
                {
                    string fullGameRoot = Path.GetFullPath(gameRoot);
                    ScanGamePlotDefinitions(
                        game,
                        db,
                        fullGameRoot,
                        freshDb,
                        rescannedCndFileKeys,
                        rescannedPkgFileKeys,
                        out scannedCndFiles,
                        out scannedPackageFiles,
                        progress,
                        cancellationToken);
                }

                progress?.Invoke("Merging state transitions, conditionals, and plot labels...");
                cancellationToken.ThrowIfCancellationRequested();

                MergePlotUsages(
                    game,
                    db.PlotUsages,
                    freshDb,
                    rescannedCndFileKeys,
                    rescannedPkgFileKeys,
                    out int syncedModPlotTransitions,
                    out int syncedModPlotConditionals);

                db.PlotUsages.LoadPlotPaths(game);

                progress?.Invoke($"Saving updated {game} Asset Database...");
                cancellationToken.ThrowIfCancellationRequested();

                SaveDatabaseArchive(game, dbPath, db);

                int addedTransitions = db.PlotUsages.Transitions.Count(r => !existingTransitionIds.Contains(r.ElementID));
                int addedConditionals = db.PlotUsages.Conditionals.Count(r => !existingConditionalIds.Contains(r.ElementID));

                return new AssetDBPlotUpdateResult
                {
                    Game = game,
                    DatabasePath = dbPath,
                    Success = true,
                    UpdatedDatabase = db,
                    ScannedCndFiles = scannedCndFiles,
                    ScannedPackageFiles = scannedPackageFiles,
                    AddedFileEntries = db.FileList.Count - beforeFileCount,
                    TotalTransitions = db.PlotUsages.Transitions.Count,
                    TotalConditionals = db.PlotUsages.Conditionals.Count,
                    AddedTransitions = addedTransitions,
                    AddedConditionals = addedConditionals,
                    SyncedModPlotTransitions = syncedModPlotTransitions,
                    SyncedModPlotConditionals = syncedModPlotConditionals
                };
            }
            finally
            {
                dbLock.Release();
            }
        }

        private static void ScanGamePlotDefinitions(
            MEGame game,
            AssetDB db,
            string gameRoot,
            ConcurrentAssetDB freshDb,
            HashSet<int> rescannedCndFileKeys,
            HashSet<int> rescannedPkgFileKeys,
            out int scannedCndFiles,
            out int scannedPackageFiles,
            Action<string> progress,
            CancellationToken cancellationToken)
        {
            var fileKeyLock = new object();
            var fileKeyByPair = new Dictionary<(string FileName, string ContentDir), int>(FilePairComparer.Instance);
            var existingCndFileKeys = new HashSet<int>();

            for (int i = 0; i < db.FileList.Count; i++)
            {
                var entry = db.FileList[i];
                if (entry.DirectoryKey < 0 || entry.DirectoryKey >= db.ContentDir.Count)
                {
                    continue;
                }

                string contentDir = db.ContentDir[entry.DirectoryKey] ?? string.Empty;
                fileKeyByPair.TryAdd((entry.FileName, contentDir), i);

                if (entry.FileName != null && entry.FileName.EndsWith(".cnd", StringComparison.OrdinalIgnoreCase))
                {
                    existingCndFileKeys.Add(i);
                }
            }

            int GetOrAddFileKey(string fileName, string contentDir)
            {
                lock (fileKeyLock)
                {
                    var key = (fileName, contentDir);
                    if (fileKeyByPair.TryGetValue(key, out int existingKey))
                    {
                        return existingKey;
                    }

                    int dirKey = -1;
                    for (int i = 0; i < db.ContentDir.Count; i++)
                    {
                        if (string.Equals(db.ContentDir[i], contentDir, StringComparison.OrdinalIgnoreCase))
                        {
                            dirKey = i;
                            break;
                        }
                    }

                    if (dirKey < 0)
                    {
                        dirKey = db.ContentDir.Count;
                        db.ContentDir.Add(contentDir);
                    }

                    int fileKey = db.FileList.Count;
                    db.FileList.Add(new FileNameDirKeyPair(fileName, dirKey));
                    fileKeyByPair[key] = fileKey;
                    return fileKey;
                }
            }

            var knownPlotDefFileKeys = CollectKnownPlotDefinitionFileKeys(db);
            DateTime? dbGenTime = ParseGenerationDate(db.GenerationDate);
            string shaderCacheName = game.IsLEGame() ? "RefShaderCache-PC-D3D-SM5.upk" : "RefShaderCache-PC-D3D-SM3.upk";
            bool scanAutoConditionals = game.IsGame1() || game.IsGame2();

            progress?.Invoke($"Finding {game} conditional and state transition files...");
            cancellationToken.ThrowIfCancellationRequested();

            var cndTargets = new List<(string Path, string FileName, string ContentDir, int FileKey)>();
            var candidatePackages = new List<(string Path, string FileName, string ContentDir, int ExistingFileKey, bool IsKnownPlotDef)>();
            var seenOnDiskCndKeys = new HashSet<int>();
            var seenOnDiskPkgKeys = new HashSet<int>();
            var sfarContentDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string bioGameRoot = MEDirectories.GetBioGamePath(game, gameRoot);
            string scanRoot = !string.IsNullOrWhiteSpace(bioGameRoot) && Directory.Exists(bioGameRoot)
                ? bioGameRoot
                : gameRoot;

            foreach (string file in Directory.EnumerateFiles(scanRoot, "*.*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string ext = Path.GetExtension(file);
                if (string.IsNullOrEmpty(ext))
                {
                    continue;
                }

                if (ext.Equals(".sfar", StringComparison.OrdinalIgnoreCase))
                {
                    string sfarDir = GetContentDirectoryName(file);
                    if (!string.IsNullOrEmpty(sfarDir))
                    {
                        sfarContentDirs.Add(sfarDir);
                    }
                    continue;
                }

                bool isCnd = ext.Equals(".cnd", StringComparison.OrdinalIgnoreCase);
                bool isPkg = !isCnd && PackageExtensions.Contains(ext);
                if (!isCnd && !isPkg)
                {
                    continue;
                }

                string fileName = Path.GetFileName(file);
                if (isPkg && fileName.Equals(shaderCacheName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (isPkg)
                {
                    MELocalization fileLoc = file.GetUnrealLocalization();
                    if (fileLoc != db.Localization && fileLoc is not MELocalization.None)
                    {
                        continue;
                    }
                }

                string contentDir = GetContentDirectoryName(file);
                if (string.IsNullOrEmpty(contentDir))
                {
                    continue;
                }

                bool hasExisting = fileKeyByPair.TryGetValue((fileName, contentDir), out int existingKey);

                if (isCnd)
                {
                    int fileKey = hasExisting ? existingKey : GetOrAddFileKey(fileName, contentDir);
                    seenOnDiskCndKeys.Add(fileKey);
                    cndTargets.Add((file, fileName, contentDir, fileKey));
                }
                else
                {
                    if (hasExisting)
                    {
                        seenOnDiskPkgKeys.Add(existingKey);
                    }

                    bool isKnown = hasExisting && knownPlotDefFileKeys.Contains(existingKey);
                    if (isKnown || ShouldInspectPackage(file, fileName, contentDir, hasExisting, dbGenTime))
                    {
                        candidatePackages.Add((file, fileName, contentDir, hasExisting ? existingKey : -1, isKnown));
                    }
                }
            }

            // Clean up deleted .cnd files and deleted plot-definition packages (skipping ME3 SFAR-packed files).
            foreach (int fileKey in existingCndFileKeys)
            {
                if (!seenOnDiskCndKeys.Contains(fileKey) && !IsInSfarContentDir(db, fileKey, sfarContentDirs))
                {
                    rescannedCndFileKeys.Add(fileKey);
                }
            }

            foreach (int fileKey in knownPlotDefFileKeys)
            {
                if (!seenOnDiskPkgKeys.Contains(fileKey) && !IsInSfarContentDir(db, fileKey, sfarContentDirs))
                {
                    rescannedPkgFileKeys.Add(fileKey);
                }
            }

            var scanOptions = new AssetDBScanOptions(false, db.Localization);
            int maxParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8);

            // 1. Scan all .cnd files
            int cndScannedCount = 0;
            var rescannedCndBag = new ConcurrentBag<int>();
            if (cndTargets.Count > 0)
            {
                progress?.Invoke($"Scanning {cndTargets.Count} conditional (.cnd) file(s)...");
                Parallel.ForEach(
                    cndTargets,
                    new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
                    target =>
                    {
                        try
                        {
                            var scanner = new PlotUsageScanner();
                            scanner.ScanCndFile(target.Path, target.FileKey, freshDb, scanOptions);
                            rescannedCndBag.Add(target.FileKey);
                            Interlocked.Increment(ref cndScannedCount);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Error scanning CND file {target.Path}: {ex.Message}");
                        }
                    });
            }

            foreach (int key in rescannedCndBag)
            {
                rescannedCndFileKeys.Add(key);
            }

            // 2. Scan candidate packages for BioStateEventMap (and BioAutoConditionals in LE1/LE2/ME1/ME2)
            int pkgScannedCount = 0;
            var rescannedPkgBag = new ConcurrentBag<int>();

            if (candidatePackages.Count > 0)
            {
                candidatePackages.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
                // Assign deterministic FileKeys for any newly discovered candidate packages before parallel scanning.
                var indexedCandidates = new List<(string Path, string FileName, string ContentDir, int ExistingFileKey, bool IsKnownPlotDef)>(candidatePackages);
                var matchedPackages = new ConcurrentBag<(string Path, string FileName, string ContentDir, int ExistingFileKey, bool HasBioAutoConditionals)>();

                progress?.Invoke($"Scanning {indexedCandidates.Count} package(s) for state transitions{(scanAutoConditionals ? " and conditionals" : "")}...");
                Parallel.ForEach(
                    indexedCandidates,
                    new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
                    candidate =>
                    {
                        try
                        {
                            using var fs = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536, FileOptions.SequentialScan);
                            using IMEPackage pcc = MEPackageHandler.UnsafeLazyLoadForScan(fs, candidate.Path);

                            if (pcc.Game != game)
                            {
                                return;
                            }

                            if (pcc.Localization != db.Localization && pcc.Localization is not MELocalization.None)
                            {
                                return;
                            }

                            bool hasStateEventMapName = pcc.findName("BioStateEventMap") >= 0;
                            bool hasAutoConditionalsName = scanAutoConditionals && pcc.findName("BioAutoConditionals") >= 0;

                            if (!hasStateEventMapName && !hasAutoConditionalsName)
                            {
                                if (candidate.IsKnownPlotDef && candidate.ExistingFileKey >= 0)
                                {
                                    rescannedPkgBag.Add(candidate.ExistingFileKey);
                                }
                                return;
                            }

                            var matchingExports = new List<ExportEntry>();
                            bool hasBioAutoConditionals = false;
                            foreach (ExportEntry exp in pcc.Exports)
                            {
                                if (exp.IsDefaultObject)
                                {
                                    continue;
                                }

                                string cls = exp.ClassName;
                                if (hasStateEventMapName && cls == "BioStateEventMap")
                                {
                                    matchingExports.Add(exp);
                                }
                                else if (hasAutoConditionalsName && cls == "Function" && exp.ParentName == "BioAutoConditionals")
                                {
                                    matchingExports.Add(exp);
                                    hasBioAutoConditionals = true;
                                }
                            }

                            if (matchingExports.Count == 0)
                            {
                                if (candidate.IsKnownPlotDef && candidate.ExistingFileKey >= 0)
                                {
                                    rescannedPkgBag.Add(candidate.ExistingFileKey);
                                }
                                return;
                            }

                            if (candidate.ExistingFileKey < 0)
                            {
                                // Defer scanning of brand-new plot packages until deterministic FileKeys are assigned below.
                                matchedPackages.Add((candidate.Path, candidate.FileName, candidate.ContentDir, -1, hasBioAutoConditionals));
                                return;
                            }

                            int fileKey = candidate.ExistingFileKey;
                            rescannedPkgBag.Add(fileKey);

                            ILazyLoadPackage lazyPcc = PrepareLazyPackageForPlotScan(pcc, hasBioAutoConditionals);
                            (bool isDlc, bool isMod) = SingleFileScanner.ClassifyPackageOrigin(pcc.Game, candidate.Path, gameRoot);

                            var scanner = new PlotUsageScanner();
                            using var esi = new ExportScanInfo(null, candidate.Path, fileKey, isMod, isDlc, lazyPcc);
                            foreach (ExportEntry exp in matchingExports)
                            {
                                esi.SetExport(exp, exp.ClassName, precomputedPropStart: -1, isMaterialInstance: false);
                                scanner.ScanExport(esi, freshDb, scanOptions);
                            }

                            Interlocked.Increment(ref pkgScannedCount);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Error scanning plot package {candidate.Path}: {ex.Message}");
                        }
                    });

                if (!matchedPackages.IsEmpty)
                {
                    var newPlotPackages = matchedPackages
                        .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
                        .Select(p => (p.Path, FileKey: GetOrAddFileKey(p.FileName, p.ContentDir), p.HasBioAutoConditionals))
                        .ToList();

                    Parallel.ForEach(
                        newPlotPackages,
                        new ParallelOptions { MaxDegreeOfParallelism = maxParallelism, CancellationToken = cancellationToken },
                        pkg =>
                        {
                            try
                            {
                                using var fs = new FileStream(pkg.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536, FileOptions.SequentialScan);
                                using IMEPackage pcc = MEPackageHandler.UnsafeLazyLoadForScan(fs, pkg.Path);

                                ILazyLoadPackage lazyPcc = PrepareLazyPackageForPlotScan(pcc, pkg.HasBioAutoConditionals);
                                (bool isDlc, bool isMod) = SingleFileScanner.ClassifyPackageOrigin(pcc.Game, pkg.Path, gameRoot);

                                var scanner = new PlotUsageScanner();
                                using var esi = new ExportScanInfo(null, pkg.Path, pkg.FileKey, isMod, isDlc, lazyPcc);
                                foreach (ExportEntry exp in pcc.Exports)
                                {
                                    if (exp.IsDefaultObject) continue;
                                    string cls = exp.ClassName;
                                    if (cls == "BioStateEventMap" || (scanAutoConditionals && cls == "Function" && exp.ParentName == "BioAutoConditionals"))
                                    {
                                        esi.SetExport(exp, cls, precomputedPropStart: -1, isMaterialInstance: false);
                                        scanner.ScanExport(esi, freshDb, scanOptions);
                                    }
                                }

                                rescannedPkgBag.Add(pkg.FileKey);
                                Interlocked.Increment(ref pkgScannedCount);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"Error scanning new plot package {pkg.Path}: {ex.Message}");
                            }
                        });
                }
            }

            foreach (int key in rescannedPkgBag)
            {
                rescannedPkgFileKeys.Add(key);
            }

            scannedCndFiles = cndScannedCount;
            scannedPackageFiles = pkgScannedCount;
        }

        private static ILazyLoadPackage PrepareLazyPackageForPlotScan(IMEPackage pcc, bool hasBioAutoConditionals)
        {
            if (pcc is not ILazyLoadPackage lazyPcc)
            {
                return null;
            }

            if (!pcc.Endian.IsNative)
            {
                foreach (ExportEntry exp in pcc.Exports)
                {
                    lazyPcc.LoadExport(exp);
                }
                return null;
            }

            if (hasBioAutoConditionals)
            {
                foreach (ExportEntry exp in pcc.Exports)
                {
                    if (exp.IsScriptExport() || exp.IsDefaultObject)
                    {
                        lazyPcc.LoadExport(exp);
                    }
                }
            }

            return lazyPcc;
        }

        private static bool ShouldInspectPackage(
            string filePath,
            string fileName,
            string contentDir,
            bool hasExistingFileKey,
            DateTime? dbGenTime)
        {
            if (!hasExistingFileKey)
            {
                return true;
            }

            if (contentDir.StartsWith("DLC_MOD", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (string prefix in PlotPackagePrefixes)
            {
                if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (dbGenTime.HasValue)
            {
                try
                {
                    if (File.GetLastWriteTime(filePath) > dbGenTime.Value)
                    {
                        return true;
                    }
                }
                catch
                {
                    // Ignore transient timestamp read failures.
                }
            }

            return false;
        }

        private static HashSet<int> CollectKnownPlotDefinitionFileKeys(AssetDB db)
        {
            var keys = new HashSet<int>();

            if (db.PlotUsages != null)
            {
                foreach (PlotRecord rec in db.PlotUsages.Transitions)
                {
                    if (rec.BaseUsage != null && rec.BaseUsage.FileKey >= 0)
                    {
                        keys.Add(rec.BaseUsage.FileKey);
                    }
                }

                foreach (PlotRecord rec in db.PlotUsages.Conditionals)
                {
                    if (rec.BaseUsage != null
                        && rec.BaseUsage.Context == PlotUsageContext.Conditional
                        && rec.BaseUsage.FileKey >= 0)
                    {
                        keys.Add(rec.BaseUsage.FileKey);
                    }
                }

                // Also collect any overridden transition/conditional definition packages referenced by Usages.
                static void CollectUsageDefKeys(List<PlotRecord> records, HashSet<int> targetKeys)
                {
                    if (records == null) return;
                    foreach (PlotRecord rec in records)
                    {
                        if (rec?.Usages == null) continue;
                        foreach (PlotUsage usage in rec.Usages)
                        {
                            if (usage != null
                                && usage.FileKey >= 0
                                && usage.Context is PlotUsageContext.Transition or PlotUsageContext.Conditional)
                            {
                                targetKeys.Add(usage.FileKey);
                            }
                        }
                    }
                }

                CollectUsageDefKeys(db.PlotUsages.Bools, keys);
                CollectUsageDefKeys(db.PlotUsages.Ints, keys);
                CollectUsageDefKeys(db.PlotUsages.Floats, keys);
                CollectUsageDefKeys(db.PlotUsages.Transitions, keys);
                CollectUsageDefKeys(db.PlotUsages.Conditionals, keys);
            }

            if (db.ClassRecords != null)
            {
                foreach (ClassRecord cr in db.ClassRecords)
                {
                    if (cr.Class is "BioStateEventMap" or "BioAutoConditionals" && cr.Usages != null)
                    {
                        foreach (ClassUsage usage in cr.Usages)
                        {
                            if (usage.FileKey >= 0)
                            {
                                keys.Add(usage.FileKey);
                            }
                        }
                    }
                }
            }

            return keys;
        }

        private static bool IsInSfarContentDir(AssetDB db, int fileKey, HashSet<string> sfarContentDirs)
        {
            if (sfarContentDirs.Count == 0 || fileKey < 0 || fileKey >= db.FileList.Count)
            {
                return false;
            }

            int dirKey = db.FileList[fileKey].DirectoryKey;
            if (dirKey < 0 || dirKey >= db.ContentDir.Count)
            {
                return false;
            }

            return sfarContentDirs.Contains(db.ContentDir[dirKey]);
        }

        private static void MergePlotUsages(
            MEGame game,
            PlotUsageDB target,
            ConcurrentAssetDB fresh,
            HashSet<int> rescannedCndFileKeys,
            HashSet<int> rescannedPkgFileKeys,
            out int syncedModPlotTransitions,
            out int syncedModPlotConditionals)
        {
            var modTransitionIds = new HashSet<int>();
            var modConditionalIds = new HashSet<int>();
            ModPlotContainer modContainer = PlotDatabases.HasModPlotDatabase(game)
                ? PlotDatabases.GetModPlotContainerForGame(game)
                : null;
            if (modContainer?.Mods != null)
            {
                foreach (ModPlotDatabase mod in modContainer.Mods)
                {
                    foreach (int id in mod.Transitions.Keys)
                    {
                        if (id >= 0) modTransitionIds.Add(id);
                    }
                    foreach (int id in mod.Conditionals.Keys)
                    {
                        if (id >= 0) modConditionalIds.Add(id);
                    }
                }
            }

            target.Bools = MergeSimplePlotList(
                target.Bools,
                fresh.GeneratedBoolRecords,
                PlotRecordType.Bool,
                rescannedCndFileKeys,
                rescannedPkgFileKeys);

            target.Ints = MergeSimplePlotList(
                target.Ints,
                fresh.GeneratedIntRecords,
                PlotRecordType.Int,
                rescannedCndFileKeys,
                rescannedPkgFileKeys);

            target.Floats = MergeSimplePlotList(
                target.Floats,
                fresh.GeneratedFloatRecords,
                PlotRecordType.Float,
                rescannedCndFileKeys,
                rescannedPkgFileKeys);

            target.Transitions = MergeDefinitionPlotList(
                target.Transitions,
                fresh.GeneratedTransitionRecords,
                PlotRecordType.Transition,
                rescannedCndFileKeys,
                rescannedPkgFileKeys,
                modTransitionIds,
                out syncedModPlotTransitions);

            target.Conditionals = MergeDefinitionPlotList(
                target.Conditionals,
                fresh.GeneratedConditionalRecords,
                PlotRecordType.Conditional,
                rescannedCndFileKeys,
                rescannedPkgFileKeys,
                modConditionalIds,
                out syncedModPlotConditionals);
        }

        private static List<PlotRecord> MergeSimplePlotList(
            List<PlotRecord> existing,
            ConcurrentDictionary<int, PlotRecord> fresh,
            PlotRecordType type,
            HashSet<int> rescannedCndFileKeys,
            HashSet<int> rescannedPkgFileKeys)
        {
            var byId = new Dictionary<int, PlotRecord>(existing.Count + fresh.Count);
            foreach (PlotRecord rec in existing)
            {
                rec.Usages ??= new List<PlotUsage>();
                rec.Usages.RemoveAll(u => ShouldRemoveRescannedUsage(u, rescannedCndFileKeys, rescannedPkgFileKeys));
                byId[rec.ElementID] = rec;
            }

            foreach (var (id, freshRec) in fresh)
            {
                if (!byId.TryGetValue(id, out PlotRecord targetRec))
                {
                    targetRec = new PlotRecord(type, id);
                    byId[id] = targetRec;
                }

                if (freshRec.Usages is { Count: > 0 })
                {
                    targetRec.Usages.AddRange(freshRec.Usages);
                }
            }

            return byId.Values
                .Where(r => r.BaseUsage != null || (r.Usages != null && r.Usages.Count > 0))
                .OrderBy(r => r.ElementID)
                .ToList();
        }

        private static List<PlotRecord> MergeDefinitionPlotList(
            List<PlotRecord> existing,
            ConcurrentDictionary<int, PlotRecord> fresh,
            PlotRecordType type,
            HashSet<int> rescannedCndFileKeys,
            HashSet<int> rescannedPkgFileKeys,
            HashSet<int> modPlotIds,
            out int syncedModOnlyCount)
        {
            var byId = new Dictionary<int, PlotRecord>(existing.Count + fresh.Count + modPlotIds.Count);
            foreach (PlotRecord rec in existing)
            {
                rec.Usages ??= new List<PlotUsage>();
                rec.Usages.RemoveAll(u => ShouldRemoveRescannedUsage(u, rescannedCndFileKeys, rescannedPkgFileKeys));
                if (rec.BaseUsage != null && ShouldRemoveRescannedUsage(rec.BaseUsage, rescannedCndFileKeys, rescannedPkgFileKeys))
                {
                    rec.BaseUsage = null;
                }

                byId[rec.ElementID] = rec;
            }

            foreach (var (id, freshRec) in fresh)
            {
                if (!byId.TryGetValue(id, out PlotRecord targetRec))
                {
                    targetRec = new PlotRecord(type, id);
                    byId[id] = targetRec;
                }

                if (freshRec.Usages is { Count: > 0 })
                {
                    targetRec.Usages.AddRange(freshRec.Usages);
                }

                if (freshRec.BaseUsage != null &&
                    (targetRec.BaseUsage == null || freshRec.BaseUsage.FileKey >= targetRec.BaseUsage.FileKey))
                {
                    targetRec.BaseUsage = freshRec.BaseUsage;
                }
            }

            syncedModOnlyCount = 0;
            foreach (int modId in modPlotIds)
            {
                if (!byId.ContainsKey(modId))
                {
                    byId[modId] = new PlotRecord(type, modId);
                    syncedModOnlyCount++;
                }
            }

            return byId.Values
                .Where(r => r.BaseUsage != null || (r.Usages != null && r.Usages.Count > 0) || modPlotIds.Contains(r.ElementID))
                .OrderBy(r => r.ElementID)
                .ToList();
        }

        private static bool ShouldRemoveRescannedUsage(
            PlotUsage usage,
            HashSet<int> rescannedCndFileKeys,
            HashSet<int> rescannedPkgFileKeys)
        {
            return usage.Context switch
            {
                PlotUsageContext.CndFile => rescannedCndFileKeys.Contains(usage.FileKey),
                PlotUsageContext.Transition => rescannedPkgFileKeys.Contains(usage.FileKey),
                PlotUsageContext.Conditional => rescannedPkgFileKeys.Contains(usage.FileKey),
                _ => false
            };
        }

        internal static AssetDB LoadDatabaseArchive(MEGame game, string dbPath, out string error)
        {
            error = null;
            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            string expectedEntryName = $"MasterDB.{game}_{build}.bin";

            try
            {
                using var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.Name == expectedEntryName);
                if (entry == null)
                {
                    error = $"The {game} Asset Database is outdated (expected version {AssetDatabaseWindow.dbCurrentBuild}). Please regenerate it in Asset Database first.";
                    return null;
                }

                using var ms = new MemoryStream((int)entry.Length);
                using (Stream estream = entry.Open())
                {
                    estream.CopyTo(ms);
                }

                AssetDB db = BinaryConverter.Deserialize<AssetDB>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                if (db == null || db.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild)
                {
                    error = $"The {game} Asset Database is outdated (expected version {AssetDatabaseWindow.dbCurrentBuild}). Please regenerate it in Asset Database first.";
                    return null;
                }

                return db;
            }
            catch (Exception ex)
            {
                error = $"Failed to read {game} Asset Database: {ex.Message}";
                return null;
            }
        }

        internal static void SaveDatabaseArchive(MEGame game, string dbPath, AssetDB db)
        {
            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            string entryName = $"MasterDB.{game}_{build}.bin";
            string tempDbPath = $"{dbPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                using (var fileStream = new FileStream(tempDbPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536))
                using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    ZipArchiveEntry archiveEntry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
                    using Stream entryStream = archiveEntry.Open();
                    using var bufferedStream = new BufferedStream(entryStream, 65536);
                    BinaryConverter.Serialize(db, bufferedStream);
                    bufferedStream.Flush();
                }

                File.Move(tempDbPath, dbPath, overwrite: true);
                AssetDBCache.StoreSavedDatabase(dbPath, game, db);
            }
            finally
            {
                if (File.Exists(tempDbPath))
                {
                    File.Delete(tempDbPath);
                }
            }
        }

        private static DateTime? ParseGenerationDate(string generationDate)
        {
            if (string.IsNullOrWhiteSpace(generationDate))
            {
                return null;
            }

            if (DateTime.TryParse(generationDate, CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime parsed)
                || DateTime.TryParse(generationDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                return parsed;
            }

            return null;
        }

        internal static string GetContentDirectoryName(string filePath)
        {
            DirectoryInfo directory = new FileInfo(filePath).Directory;
            while (directory != null)
            {
                if (directory.Name.StartsWith("Cooked", StringComparison.OrdinalIgnoreCase))
                {
                    return directory.Parent?.Name;
                }
                directory = directory.Parent;
            }
            return null;
        }

        private static AssetDBPlotUpdateResult Fail(MEGame game, string dbPath, string message) =>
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
