using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.Unreal;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public sealed class PlotReferenceItem
    {
        public string FileName { get; }
        public string ContentDir { get; }
        public int FileKey { get; }
        public int UIndex { get; }
        public bool IsMod { get; }
        public PlotUsageContext Context { get; }
        public string ContextDisplay { get; }
        public int? ContainerID { get; }
        public string ContainerLabel { get; }
        public string Tool { get; }
        public string ToolDisplayName { get; }
        public bool CanOpenInPackageEditor => !string.Equals(Tool, "PackageEd", StringComparison.Ordinal)
                                              && Context != PlotUsageContext.CndFile;

        public string PrimaryLine { get; }
        public string SecondaryLine { get; }
        public string OpenDefaultHeader => $"Open in {ToolDisplayName}";
        public string ToolTipText { get; }
        public string ClipboardText { get; }

        public PlotReferenceItem(
            string fileName,
            string contentDir,
            int fileKey,
            int uIndex,
            bool isMod,
            PlotUsageContext context,
            int? containerId,
            string containerLabel)
        {
            FileName = fileName ?? "Unknown file";
            ContentDir = contentDir ?? string.Empty;
            FileKey = fileKey;
            UIndex = uIndex;
            IsMod = isMod;
            Context = context;
            ContextDisplay = context.ToDisplayString();
            ContainerID = containerId;
            ContainerLabel = containerLabel;
            Tool = context.ToTool();
            ToolDisplayName = GetToolDisplayName(Tool);

            PrimaryLine = string.IsNullOrEmpty(ContentDir)
                ? $"{FileName}  #{UIndex}"
                : $"{FileName}  #{UIndex}   {ContentDir}";

            SecondaryLine = BuildSecondaryLine(context, ContextDisplay, containerId, containerLabel);

            string modLine = IsMod ? "\nMod file" : string.Empty;
            ToolTipText = $"{PrimaryLine}\n{SecondaryLine}{modLine}\nDouble-click to open in {ToolDisplayName}";
            ClipboardText = $"{PrimaryLine} ({SecondaryLine})";
        }

        public bool MatchesFilter(string filterText)
        {
            if (string.IsNullOrWhiteSpace(filterText))
            {
                return true;
            }

            string query = filterText.Trim();
            return PrimaryLine.Contains(query, StringComparison.OrdinalIgnoreCase)
                || SecondaryLine.Contains(query, StringComparison.OrdinalIgnoreCase)
                || ToolDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (IsMod && "mod".Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        private static string BuildSecondaryLine(PlotUsageContext context, string contextDisplay, int? containerId, string containerLabel)
        {
            if (context == PlotUsageContext.Dialogue && containerId is <= 0)
            {
                return "Dialogue";
            }

            if (!containerId.HasValue)
            {
                return contextDisplay;
            }

            string suffix = string.IsNullOrWhiteSpace(containerLabel) ? string.Empty : $" - {containerLabel}";
            return $"{contextDisplay} {containerId.Value}{suffix}";
        }

        private static string GetToolDisplayName(string tool) => tool switch
        {
            "SeqEd" => "Sequence Editor",
            "DlgEd" => "Dialogue Editor",
            "PlotEd" => "Plot Editor",
            "CndEd" => "Conditionals Editor",
            _ => "Package Editor"
        };
    }

    public sealed class PlotReferencesSnapshot
    {
        private static readonly IReadOnlyList<PlotReferenceItem> EmptyList = Array.Empty<PlotReferenceItem>();

        public MEGame Game { get; }
        public DateTime DatabaseWriteTimeUtc { get; }
        private readonly Dictionary<PlotRecordType, Dictionary<int, IReadOnlyList<PlotReferenceItem>>> _referencesByType;

        public PlotReferencesSnapshot(
            MEGame game,
            DateTime databaseWriteTimeUtc,
            Dictionary<PlotRecordType, Dictionary<int, IReadOnlyList<PlotReferenceItem>>> referencesByType)
        {
            Game = game;
            DatabaseWriteTimeUtc = databaseWriteTimeUtc;
            _referencesByType = referencesByType ?? new Dictionary<PlotRecordType, Dictionary<int, IReadOnlyList<PlotReferenceItem>>>();
        }

        public IReadOnlyList<PlotReferenceItem> GetReferences(PlotRecordType type, int elementId)
        {
            if (_referencesByType.TryGetValue(type, out Dictionary<int, IReadOnlyList<PlotReferenceItem>> byId)
                && byId.TryGetValue(elementId, out IReadOnlyList<PlotReferenceItem> list))
            {
                return list;
            }

            return EmptyList;
        }

        public static PlotReferencesSnapshot BuildFromAssetDB(AssetDB db, MEGame game, DateTime databaseWriteTimeUtc)
        {
            var byType = new Dictionary<PlotRecordType, Dictionary<int, IReadOnlyList<PlotReferenceItem>>>(5);
            if (db?.PlotUsages == null)
            {
                return new PlotReferencesSnapshot(game, databaseWriteTimeUtc, byType);
            }

            IReadOnlyList<FileNameDirKeyPair> fileList = db.FileList;
            IReadOnlyList<string> contentDirs = db.ContentDir;
            var conditionalLabels = new Dictionary<int, string>();
            var transitionLabels = new Dictionary<int, string>();

            byType[PlotRecordType.Bool] = BuildMapForRecords(db.PlotUsages.Bools, fileList, contentDirs, game, conditionalLabels, transitionLabels);
            byType[PlotRecordType.Int] = BuildMapForRecords(db.PlotUsages.Ints, fileList, contentDirs, game, conditionalLabels, transitionLabels);
            byType[PlotRecordType.Float] = BuildMapForRecords(db.PlotUsages.Floats, fileList, contentDirs, game, conditionalLabels, transitionLabels);
            byType[PlotRecordType.Conditional] = BuildMapForRecords(db.PlotUsages.Conditionals, fileList, contentDirs, game, conditionalLabels, transitionLabels);
            byType[PlotRecordType.Transition] = BuildMapForRecords(db.PlotUsages.Transitions, fileList, contentDirs, game, conditionalLabels, transitionLabels);

            return new PlotReferencesSnapshot(game, databaseWriteTimeUtc, byType);
        }

        private static Dictionary<int, IReadOnlyList<PlotReferenceItem>> BuildMapForRecords(
            List<PlotRecord> records,
            IReadOnlyList<FileNameDirKeyPair> fileList,
            IReadOnlyList<string> contentDirs,
            MEGame game,
            Dictionary<int, string> conditionalLabels,
            Dictionary<int, string> transitionLabels)
        {
            var map = new Dictionary<int, IReadOnlyList<PlotReferenceItem>>();
            if (records == null)
            {
                return map;
            }

            foreach (PlotRecord record in records)
            {
                if (record?.Usages == null || record.Usages.Count == 0)
                {
                    continue;
                }

                var items = new List<PlotReferenceItem>(record.Usages.Count);
                foreach (PlotUsage usage in record.Usages)
                {
                    if (usage == null)
                    {
                        continue;
                    }

                    string fileName = "Unknown file";
                    string contentDir = string.Empty;
                    if (fileList != null && usage.FileKey >= 0 && usage.FileKey < fileList.Count)
                    {
                        (string resolvedFileName, int dirKey) = fileList[usage.FileKey];
                        if (!string.IsNullOrEmpty(resolvedFileName))
                        {
                            fileName = resolvedFileName;
                        }

                        if (contentDirs != null && dirKey >= 0 && dirKey < contentDirs.Count)
                        {
                            contentDir = contentDirs[dirKey] ?? string.Empty;
                        }
                    }

                    string containerLabel = ResolveContainerLabel(usage, game, conditionalLabels, transitionLabels);

                    items.Add(new PlotReferenceItem(
                        fileName,
                        contentDir,
                        usage.FileKey,
                        usage.UIndex,
                        usage.IsMod,
                        usage.Context,
                        usage.ContainerID,
                        containerLabel));
                }

                if (items.Count > 0)
                {
                    map[record.ElementID] = items;
                }
            }

            return map;
        }

        private static string ResolveContainerLabel(
            PlotUsage usage,
            MEGame game,
            Dictionary<int, string> conditionalLabels,
            Dictionary<int, string> transitionLabels)
        {
            if (!usage.ContainerID.HasValue || game == MEGame.Unknown)
            {
                return usage.ContainerLabel;
            }

            int containerId = usage.ContainerID.Value;
            switch (usage.Context)
            {
                case PlotUsageContext.CndFile:
                case PlotUsageContext.Conditional:
                    if (!conditionalLabels.TryGetValue(containerId, out string condLabel))
                    {
                        condLabel = PlotDatabases.TryGetUserConditionalLabel(containerId, game, out string userLabel)
                            ? userLabel
                            : PlotDatabases.FindPlotConditionalByID(containerId, game)?.Path;
                        conditionalLabels[containerId] = condLabel;
                    }
                    return condLabel;
                case PlotUsageContext.Transition:
                    if (!transitionLabels.TryGetValue(containerId, out string transLabel))
                    {
                        transLabel = PlotDatabases.TryGetUserTransitionLabel(containerId, game, out string userLabel)
                            ? userLabel
                            : PlotDatabases.FindPlotTransitionByID(containerId, game)?.Path;
                        transitionLabels[containerId] = transLabel;
                    }
                    return transLabel;
                default:
                    return usage.ContainerLabel;
            }
        }
    }

    public sealed record PlotReferencesLoadResult(
        MEGame Game,
        PlotReferencesSnapshot Snapshot,
        string ErrorMessage,
        bool IsDatabaseMissingOrOutdated)
    {
        public bool Success => Snapshot != null && string.IsNullOrEmpty(ErrorMessage);
    }

    public static class PlotReferencesStore
    {
        private static readonly Lock Gate = new();
        private static readonly Dictionary<MEGame, (string DbPath, DateTime WriteTimeUtc, Task<PlotReferencesLoadResult> LoadTask)> Cache = [];

        static PlotReferencesStore()
        {
            PlotDatabases.UserPlotLabelChanged += (_, _, _) => ClearCache();
        }

        private static bool IsReusableCachedTask(Task<PlotReferencesLoadResult> task)
        {
            if (task.IsFaulted || task.IsCanceled)
            {
                return false;
            }

            // Do not permanently cache transient I/O errors (e.g. file lock during save).
            if (task.IsCompletedSuccessfully && !task.Result.Success && !task.Result.IsDatabaseMissingOrOutdated)
            {
                return false;
            }

            return true;
        }

        public static Task<PlotReferencesLoadResult> LoadAsync(MEGame game, bool forceReload = false)
        {
            if (game == MEGame.Unknown)
            {
                return Task.FromResult(new PlotReferencesLoadResult(
                    game,
                    null,
                    "No target game could be determined for the Asset Database.",
                    IsDatabaseMissingOrOutdated: true));
            }

            string dbPath = AssetDatabaseWindow.GetDBPath(game);
            DateTime writeTimeUtc = !string.IsNullOrEmpty(dbPath) && File.Exists(dbPath)
                ? File.GetLastWriteTimeUtc(dbPath)
                : default;

            lock (Gate)
            {
                if (!forceReload
                    && Cache.TryGetValue(game, out var cached)
                    && string.Equals(cached.DbPath, dbPath, StringComparison.OrdinalIgnoreCase)
                    && cached.WriteTimeUtc == writeTimeUtc
                    && IsReusableCachedTask(cached.LoadTask))
                {
                    return cached.LoadTask;
                }

                Task<PlotReferencesLoadResult> task = Task.Run(() => LoadFromDiskAsync(game, dbPath, writeTimeUtc));
                Cache[game] = (dbPath, writeTimeUtc, task);
                return task;
            }
        }

        public static PlotReferencesSnapshot UpdateFromDatabase(MEGame game, AssetDB updatedDb)
        {
            if (game == MEGame.Unknown || updatedDb == null)
            {
                return null;
            }

            string dbPath = AssetDatabaseWindow.GetDBPath(game);
            DateTime writeTimeUtc = !string.IsNullOrEmpty(dbPath) && File.Exists(dbPath)
                ? File.GetLastWriteTimeUtc(dbPath)
                : default;

            PlotReferencesSnapshot snapshot = PlotReferencesSnapshot.BuildFromAssetDB(updatedDb, game, writeTimeUtc);
            var completed = Task.FromResult(new PlotReferencesLoadResult(game, snapshot, null, false));
            lock (Gate)
            {
                Cache[game] = (dbPath, writeTimeUtc, completed);
            }

            return snapshot;
        }

        public static void ClearCache()
        {
            lock (Gate)
            {
                Cache.Clear();
            }
        }

        private static async Task<PlotReferencesLoadResult> LoadFromDiskAsync(MEGame game, string dbPath, DateTime writeTimeUtc)
        {
            if (writeTimeUtc == default || string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
            {
                return new PlotReferencesLoadResult(
                    game,
                    null,
                    $"No {game} Asset Database found. Generate it in Asset Database to view plot references.",
                    IsDatabaseMissingOrOutdated: true);
            }

            try
            {
                var db = new AssetDB();
                await AssetDatabaseWindow.LoadDatabase(dbPath, game, db, CancellationToken.None).ConfigureAwait(false);
                if (string.IsNullOrEmpty(db.DatabaseVersion))
                {
                    return new PlotReferencesLoadResult(
                        game,
                        null,
                        $"Could not read the {game} Asset Database.",
                        IsDatabaseMissingOrOutdated: true);
                }

                if (db.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild)
                {
                    return new PlotReferencesLoadResult(
                        game,
                        null,
                        $"The {game} Asset Database is outdated (version {db.DatabaseVersion}, expected {AssetDatabaseWindow.dbCurrentBuild}). Regenerate it in Asset Database.",
                        IsDatabaseMissingOrOutdated: true);
                }

                PlotReferencesSnapshot snapshot = PlotReferencesSnapshot.BuildFromAssetDB(db, game, writeTimeUtc);
                return new PlotReferencesLoadResult(game, snapshot, null, IsDatabaseMissingOrOutdated: false);
            }
            catch (Exception ex)
            {
                return new PlotReferencesLoadResult(
                    game,
                    null,
                    $"Failed to load {game} Asset Database: {ex.Message}",
                    IsDatabaseMissingOrOutdated: false);
            }
        }
    }

    public static class PlotReferenceLauncher
    {
        public static void OpenReference(
            Window owner,
            MEGame game,
            PlotReferenceItem reference,
            bool forcePackageEditor = false,
            Func<string, PlotReferenceItem, bool> tryHandleInCurrentWindow = null)
        {
            if (reference == null)
            {
                return;
            }

            string filePath = ResolveFilePath(game, reference.FileName, reference.ContentDir, out string errorMessage);
            if (filePath == null)
            {
                MessageBox.Show(owner, errorMessage, "Open Reference", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!forcePackageEditor && tryHandleInCurrentWindow != null && tryHandleInCurrentWindow(filePath, reference))
            {
                return;
            }

            string tool = forcePackageEditor ? "PackageEd" : reference.Tool;
            bool isSfar = filePath.EndsWith(".sfar", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(tool, "CndEd", StringComparison.Ordinal) && !isSfar)
            {
                var cndEd = new ConditionalsEditorWindow();
                cndEd.Show();
                int targetCondId = reference.Context == PlotUsageContext.Conditional && reference.ContainerID.HasValue
                    ? reference.ContainerID.Value
                    : reference.UIndex;
                if (targetCondId != 0)
                {
                    cndEd.LoadFile(filePath, targetCondId);
                }
                else
                {
                    cndEd.LoadFile(filePath);
                }
                return;
            }

            if (string.Equals(tool, "PlotEd", StringComparison.Ordinal) && !isSfar)
            {
                var plotEditor = new PlotEditorWindow();
                plotEditor.Show();
                plotEditor.LoadFile(filePath);
                if (reference.ContainerID.HasValue)
                {
                    switch (reference.Context)
                    {
                        case PlotUsageContext.Transition:
                            plotEditor.GoToStateEvent(reference.ContainerID.Value);
                            break;
                        case PlotUsageContext.Codex:
                            plotEditor.GoToCodex(reference.ContainerID.Value);
                            break;
                        case PlotUsageContext.Quest:
                            plotEditor.GoToQuest(reference.ContainerID.Value);
                            break;
                    }
                }
                return;
            }

            if (string.Equals(tool, "DlgEd", StringComparison.Ordinal) && !isSfar)
            {
                var diagEd = new DialogueEditorWindow();
                diagEd.Show();
                if (reference.UIndex != 0)
                {
                    diagEd.LoadFile(filePath, reference.UIndex);
                    if (reference.ContainerID is > 0)
                    {
                        diagEd.TrySelectStrRef(reference.ContainerID.Value);
                    }
                }
                else
                {
                    diagEd.LoadFile(filePath);
                }
                return;
            }

            using IMEPackage package = FetchPackage(filePath, reference.FileName);
            if (package == null)
            {
                MessageBox.Show(owner, $"Could not open package '{reference.FileName}'.", "Open Reference", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ExportEntry exportEntry = package.TryGetUExport(reference.UIndex, out ExportEntry foundExport) ? foundExport : null;
            if (string.Equals(tool, "SeqEd", StringComparison.Ordinal))
            {
                SequenceEditorWPF seqEd = exportEntry != null
                    ? new SequenceEditorWPF(exportEntry)
                    : new SequenceEditorWPF(package);
                seqEd.Show();
                return;
            }

            var packEditor = new PackageEditorWindow();
            packEditor.Show();
            if (reference.UIndex != 0)
            {
                packEditor.LoadPackage(package, reference.UIndex);
            }
            else
            {
                packEditor.LoadPackage(package);
            }
        }

        public static void OpenInWindowsExplorer(Window owner, MEGame game, PlotReferenceItem reference, string memoryKey = "PlotReferences.OpenFileLocation")
        {
            if (reference == null)
            {
                return;
            }

            string filePath = ResolveFilePath(game, reference.FileName, reference.ContentDir, out string errorMessage);
            if (filePath == null || !File.Exists(filePath))
            {
                MessageBox.Show(owner, errorMessage ?? $"File '{reference.FileName}' was not found.", "Open in Windows Explorer", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            DirectoryMemory.RememberExplorerLocation(memoryKey, filePath);
            LegendaryExplorerCoreUtilities.OpenAndSelectFileInExplorer(filePath);
        }

        public static void OpenAssetDatabaseWindow()
        {
            AssetDatabaseWindow existing = Application.Current?.Windows.OfType<AssetDatabaseWindow>().FirstOrDefault();
            if (existing != null)
            {
                if (existing.WindowState == WindowState.Minimized)
                {
                    existing.WindowState = WindowState.Normal;
                }
                existing.Activate();
                return;
            }

            var adbWindow = new AssetDatabaseWindow();
            adbWindow.Show();
        }

        internal static string ResolveFilePath(MEGame game, string fileName, string contentDir, out string errorMessage, Func<MEGame, string> gamePathResolver = null)
        {
            errorMessage = null;
            if (string.IsNullOrWhiteSpace(fileName))
            {
                errorMessage = "Reference has no file name.";
                return null;
            }

            gamePathResolver ??= MEDirectories.GetDefaultGamePath;
            string rootPath = gamePathResolver(game);
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                errorMessage = $"{game} has not been found. Please check your Legendary Explorer settings.";
                return null;
            }

            string directPath = TryFindDirectPath(rootPath, game, fileName, contentDir);
            if (directPath != null)
            {
                return directPath;
            }

            string foundPath = FindContentDirectoryFilePath(rootPath, game, fileName, contentDir);
            if (foundPath != null)
            {
                return foundPath;
            }

            if (game == MEGame.ME3)
            {
                string sfarPath = FindContentDirectoryFilePath(rootPath, game, "Default.sfar", contentDir);
                if (sfarPath != null)
                {
                    var dlcPackage = new DLCPackage(sfarPath);
                    if (dlcPackage.FindFileEntry(fileName) != -1)
                    {
                        return sfarPath;
                    }
                }
            }

            errorMessage = $"File '{fileName}' was not found in content directory '{contentDir}'.";
            return null;
        }

        private static string TryFindDirectPath(string rootPath, MEGame game, string fileName, string contentDir)
        {
            if (string.IsNullOrWhiteSpace(contentDir))
            {
                return null;
            }

            string cookedName = MEDirectories.CookedName(game);
            string baseGameCandidate = Path.Combine(rootPath, "BIOGame", cookedName, fileName);
            if (string.Equals(contentDir, "BIOGame", StringComparison.OrdinalIgnoreCase) && File.Exists(baseGameCandidate))
            {
                return baseGameCandidate;
            }

            string dlcRoot = MEDirectories.GetDLCPath(game, rootPath);
            if (!string.IsNullOrWhiteSpace(dlcRoot))
            {
                string directDlcCandidate = Path.Combine(dlcRoot, contentDir, cookedName, fileName);
                if (File.Exists(directDlcCandidate))
                {
                    return directDlcCandidate;
                }

                string normalizedContentDir = contentDir.NormalizeDLCFolderName();
                if (!string.IsNullOrWhiteSpace(normalizedContentDir)
                    && !string.Equals(normalizedContentDir, contentDir, StringComparison.OrdinalIgnoreCase))
                {
                    string normalizedDlcCandidate = Path.Combine(dlcRoot, normalizedContentDir, cookedName, fileName);
                    if (File.Exists(normalizedDlcCandidate))
                    {
                        return normalizedDlcCandidate;
                    }
                }
            }

            return null;
        }

        internal static bool ContentDirectoryMatchesPath(string path, string contentDir)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(contentDir))
            {
                return false;
            }

            string normalizedContentDir = contentDir.NormalizeDLCFolderName() ?? contentDir;
            string extractedContentDir = AssetDatabaseFilePathResolver.GetContentDirectoryName(path);
            if (!string.IsNullOrEmpty(extractedContentDir))
            {
                if (string.Equals(extractedContentDir, contentDir, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extractedContentDir, normalizedContentDir, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // Fallback to exact path-segment comparison (handling non-Cooked layouts such as Default.sfar).
            string normalizedPath = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            if (string.Equals(contentDir, "BIOGame", StringComparison.OrdinalIgnoreCase))
            {
                return ContainsPathSegment(normalizedPath, "BIOGame") && !ContainsPathSegment(normalizedPath, "DLC");
            }

            return ContainsPathSegment(normalizedPath, contentDir)
                || (!string.Equals(normalizedContentDir, contentDir, StringComparison.OrdinalIgnoreCase)
                    && ContainsPathSegment(normalizedPath, normalizedContentDir));
        }

        private static bool ContainsPathSegment(string normalizedPath, string segment)
        {
            int idx = 0;
            while ((idx = normalizedPath.IndexOf(segment, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool leftBoundary = idx == 0 || normalizedPath[idx - 1] == Path.DirectorySeparatorChar;
                int after = idx + segment.Length;
                bool rightBoundary = after == normalizedPath.Length || normalizedPath[after] == Path.DirectorySeparatorChar;
                if (leftBoundary && rightBoundary)
                {
                    return true;
                }

                idx += 1;
            }

            return false;
        }

        private static string FindContentDirectoryFilePath(string rootPath, MEGame game, string searchPattern, string contentDir)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(searchPattern))
            {
                return null;
            }

            if (!string.Equals(searchPattern, "Default.sfar", StringComparison.OrdinalIgnoreCase)
                && !searchPattern.Contains('*') && !searchPattern.Contains('?'))
            {
                List<string> gameFiles = MELoadedFiles.GetAllGameFiles(rootPath, game);
                foreach (string file in gameFiles)
                {
                    if (string.Equals(Path.GetFileName(file), searchPattern, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrWhiteSpace(contentDir) || ContentDirectoryMatchesPath(file, contentDir)))
                    {
                        return file;
                    }
                }
            }

            IEnumerable<string> matches = Directory.EnumerateFiles(rootPath, searchPattern, SearchOption.AllDirectories);
            return string.IsNullOrWhiteSpace(contentDir)
                ? matches.FirstOrDefault()
                : matches.FirstOrDefault(file => ContentDirectoryMatchesPath(file, contentDir));
        }

        private static IMEPackage FetchPackage(string filePath, string realFileName)
        {
            if (string.Equals(Path.GetFileName(filePath), "Default.sfar", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(realFileName))
            {
                var dlp = new DLCPackage(filePath);
                int entryIndex = dlp.FindFileEntry(realFileName);
                return entryIndex != -1
                    ? MEPackageHandler.OpenMEPackageFromStream(dlp.DecompressEntry(entryIndex), realFileName)
                    : null;
            }

            return MEPackageHandler.OpenMEPackage(filePath);
        }
    }
}
