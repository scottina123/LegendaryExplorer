using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.Sequence_Editor
{
    internal sealed record RemoteEventSearchQuery(
        string EventName,
        bool SourceIsRemoteEvent,
        int SourceUIndex,
        string SourceObjectName,
        string SourceFilePath,
        MEGame Game)
    {
        public string TargetClassName => SourceIsRemoteEvent ? RemoteEventSearch.ActivateRemoteEventClassName : RemoteEventSearch.RemoteEventClassName;
        public string TargetDisplayName => SourceIsRemoteEvent ? "ActivateRemoteEvent" : "RemoteEvent";
        public string SourceDisplayName => SourceIsRemoteEvent ? "RemoteEvent" : "ActivateRemoteEvent";
    }

    public sealed class RemoteEventSearchResult
    {
        public bool IsCurrentFile { get; init; }
        public string FilePath { get; init; }
        public string FileName { get; init; }
        public string LocationLabel { get; init; }
        public int UIndex { get; init; }
        public string ObjectName { get; init; }
        public string ClassName { get; init; }
        public string SequencePath { get; init; }
        public string InstancedFullPath { get; init; }
        public string EventName { get; init; }
        public string Comment { get; init; }

        public string ExportDisplay => $"#{UIndex} {ObjectName}";
        public string ScopeSortKey => IsCurrentFile ? "0" : "1";

        public string ToClipboardLine()
        {
            string commentPart = string.IsNullOrWhiteSpace(Comment) ? string.Empty : $" | Comment: {Comment}";
            return $"[{LocationLabel}] {FileName} | #{UIndex} {ObjectName} ({ClassName}) | {SequencePath}{commentPart}";
        }
    }

    internal readonly record struct RemoteEventScanProgress(int FilesScanned, int TotalFiles, int MatchesFound);

    internal sealed record RemoteEventLiveScanSummary(
        int FilesScanned,
        int TotalFiles,
        int LiveGameMatchesFound,
        int SkippedUnreadableCount,
        bool NoGameInstallFound,
        bool WasCanceled,
        TimeSpan Elapsed);

    internal static class RemoteEventSearch
    {
        public const string RemoteEventClassName = "SeqEvent_RemoteEvent";
        public const string ActivateRemoteEventClassName = "SeqAct_ActivateRemoteEvent";

        public static bool TryGetRemoteEventNodeKind(ExportEntry export, out bool isRemoteEvent)
        {
            isRemoteEvent = false;
            if (export == null || export.IsDefaultObject || IsInTrash(export))
            {
                return false;
            }

            if (export.ClassName == RemoteEventClassName || export.IsA(RemoteEventClassName))
            {
                isRemoteEvent = true;
                return true;
            }

            if (export.ClassName == ActivateRemoteEventClassName || export.IsA(ActivateRemoteEventClassName))
            {
                isRemoteEvent = false;
                return true;
            }

            return false;
        }

        public static bool TryGetEventName(ExportEntry export, out string eventName)
        {
            eventName = null;
            if (export == null)
            {
                return false;
            }

            try
            {
                return TryGetEventName(export.GetProperties(), out eventName);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetEventName(PropertyCollection properties, out string eventName)
        {
            eventName = null;
            if (properties == null)
            {
                return false;
            }

            string candidate = null;
            if (properties.GetProp<NameProperty>("EventName") is { } nameProp)
            {
                candidate = nameProp.Value.Instanced;
            }
            else if (properties.GetProp<StrProperty>("EventName") is { } strProp)
            {
                candidate = strProp.Value;
            }

            if (string.IsNullOrWhiteSpace(candidate) || candidate.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            eventName = candidate.Trim();
            return true;
        }

        public static bool TryCreateQuery(ExportEntry sourceExport, out RemoteEventSearchQuery query)
        {
            query = null;
            if (!TryGetRemoteEventNodeKind(sourceExport, out bool isRemoteEvent))
            {
                return false;
            }

            if (!TryGetEventName(sourceExport, out string eventName))
            {
                return false;
            }

            IMEPackage pcc = sourceExport.FileRef;
            query = new RemoteEventSearchQuery(
                EventName: eventName,
                SourceIsRemoteEvent: isRemoteEvent,
                SourceUIndex: sourceExport.UIndex,
                SourceObjectName: sourceExport.ObjectName.Instanced,
                SourceFilePath: pcc?.FilePath ?? string.Empty,
                Game: pcc?.Game ?? MEGame.Unknown);
            return true;
        }

        public static List<RemoteEventSearchResult> SearchOpenPackage(IMEPackage package, RemoteEventSearchQuery query, bool isCurrentFile)
        {
            var results = new List<RemoteEventSearchResult>();
            if (package == null || query == null || string.IsNullOrWhiteSpace(query.EventName))
            {
                return results;
            }

            string targetClassName = query.TargetClassName;
            string filePath = package.FilePath ?? string.Empty;
            string fileName = string.IsNullOrEmpty(filePath) ? "(Unsaved package)" : Path.GetFileName(filePath);
            string locationLabel = GetLocationLabel(package.Game, filePath, isCurrentFile);
            var classMatchCache = new Dictionary<int, bool>(64);

            foreach (ExportEntry export in package.Exports)
            {
                if (export.IsDefaultObject || IsInTrash(export))
                {
                    continue;
                }

                if (isCurrentFile && export.UIndex == query.SourceUIndex)
                {
                    continue;
                }

                if (!MatchesTargetClass(export, targetClassName, classMatchCache))
                {
                    continue;
                }

                PropertyCollection props;
                try
                {
                    props = export.GetProperties();
                }
                catch
                {
                    continue;
                }

                if (TryGetEventName(props, out string candidateEventName) &&
                    string.Equals(candidateEventName, query.EventName, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(CreateResult(export, props, candidateEventName, isCurrentFile, filePath, fileName, locationLabel));
                }
            }

            results.Sort((a, b) => a.UIndex.CompareTo(b.UIndex));
            return results;
        }

        public static List<RemoteEventSearchResult> ScanPackageFile(string filePath, MEGame expectedGame, RemoteEventSearchQuery query)
        {
            var results = new List<RemoteEventSearchResult>();
            if (string.IsNullOrWhiteSpace(filePath) || query == null || !File.Exists(filePath))
            {
                return results;
            }

            string targetClassName = query.TargetClassName;
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 65536, FileOptions.SequentialScan);
            using IMEPackage pcc = MEPackageHandler.UnsafeLazyLoadForScan(fs, filePath);
            if (pcc == null)
            {
                return results;
            }

            if (expectedGame != MEGame.Unknown && pcc.Game != expectedGame)
            {
                return results;
            }

            var classMatchCache = new Dictionary<int, bool>(64);
            List<ExportEntry> candidates = null;

            foreach (ExportEntry export in pcc.Exports)
            {
                if (export.IsDefaultObject || IsInTrash(export))
                {
                    continue;
                }

                if (MatchesTargetClass(export, targetClassName, classMatchCache))
                {
                    candidates ??= new List<ExportEntry>();
                    candidates.Add(export);
                }
            }

            if (candidates == null || candidates.Count == 0)
            {
                return results;
            }

            string fileName = Path.GetFileName(filePath);
            string locationLabel = GetLocationLabel(pcc.Game, filePath, isCurrentFile: false);
            ILazyLoadPackage lazyPcc = pcc as ILazyLoadPackage;
            byte[] propertyBuffer = null;

            try
            {
                foreach (ExportEntry export in candidates)
                {
                    PropertyCollection props;
                    try
                    {
                        if (lazyPcc != null && !export.IsDataLoaded())
                        {
                            int read = lazyPcc.ReadExportPropertiesIntoBuffer(export, ref propertyBuffer, out int propStart, out _, out _);
                            if (read >= 0)
                            {
                                props = export.GetPropertiesFromBuffer(propertyBuffer, 0, read, propStart);
                            }
                            else
                            {
                                lazyPcc.LoadExport(export);
                                props = export.GetProperties();
                            }
                        }
                        else
                        {
                            props = export.GetProperties();
                        }
                    }
                    catch
                    {
                        continue;
                    }

                    if (TryGetEventName(props, out string candidateEventName) &&
                        string.Equals(candidateEventName, query.EventName, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(CreateResult(export, props, candidateEventName, isCurrentFile: false, filePath, fileName, locationLabel));
                    }
                }
            }
            finally
            {
                if (propertyBuffer != null)
                {
                    ArrayPool<byte>.Shared.Return(propertyBuffer);
                }
            }

            results.Sort((a, b) => a.UIndex.CompareTo(b.UIndex));
            return results;
        }

        public static Task<RemoteEventLiveScanSummary> SearchLiveGameAsync(
            MEGame game,
            string excludeFilePath,
            RemoteEventSearchQuery query,
            IProgress<RemoteEventScanProgress> progress,
            Action<IReadOnlyList<RemoteEventSearchResult>> onMatchesFound,
            CancellationToken cancellationToken,
            IEnumerable<string> filePathsOverride = null)
        {
            return Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();

                List<string> filesToScan;
                if (filePathsOverride != null)
                {
                    filesToScan = filePathsOverride.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                }
                else
                {
                    if (game is MEGame.Unknown or MEGame.LELauncher || MEDirectories.GetBioGamePath(game) is null)
                    {
                        return new RemoteEventLiveScanSummary(0, 0, 0, 0, NoGameInstallFound: true, WasCanceled: false, sw.Elapsed);
                    }

                    filesToScan = MELoadedFiles.GetFilesLoadedInGame(game, forceReload: true).Values.ToList();
                }

                string normalizedExclude = TryGetFullPath(excludeFilePath);
                var filteredFiles = new List<string>(filesToScan.Count);
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string path in filesToScan)
                {
                    string normalized = TryGetFullPath(path);
                    if (normalized == null)
                    {
                        continue;
                    }

                    if (normalizedExclude != null && string.Equals(normalized, normalizedExclude, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (seenPaths.Add(normalized))
                    {
                        filteredFiles.Add(normalized);
                    }
                }

                filteredFiles.Sort(static (a, b) =>
                    string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));

                int totalFiles = filteredFiles.Count;
                int filesScanned = 0;
                int matchesFound = 0;
                int skippedUnreadable = 0;
                bool wasCanceled = false;
                long lastProgressReportTicks = 0;
                long minProgressIntervalTicks = Stopwatch.Frequency / 15; // ~15 updates/sec max

                progress?.Report(new RemoteEventScanProgress(0, totalFiles, 0));

                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                    CancellationToken = cancellationToken
                };

                try
                {
                    Parallel.ForEach(
                        Partitioner.Create(filteredFiles, EnumerablePartitionerOptions.NoBuffering),
                        parallelOptions,
                        filePath =>
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            try
                            {
                                List<RemoteEventSearchResult> fileMatches = ScanPackageFile(filePath, game, query);
                                if (fileMatches.Count > 0)
                                {
                                    Interlocked.Add(ref matchesFound, fileMatches.Count);
                                    onMatchesFound?.Invoke(fileMatches);
                                }
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch
                            {
                                Interlocked.Increment(ref skippedUnreadable);
                            }

                            int scanned = Interlocked.Increment(ref filesScanned);
                            if (progress != null)
                            {
                                long now = sw.ElapsedTicks;
                                long prev = Interlocked.Read(ref lastProgressReportTicks);
                                if (scanned == totalFiles || now - prev >= minProgressIntervalTicks)
                                {
                                    if (Interlocked.CompareExchange(ref lastProgressReportTicks, now, prev) == prev || scanned == totalFiles)
                                    {
                                        progress.Report(new RemoteEventScanProgress(scanned, totalFiles, Volatile.Read(ref matchesFound)));
                                    }
                                }
                            }
                        });
                }
                catch (OperationCanceledException)
                {
                    wasCanceled = true;
                }

                sw.Stop();
                progress?.Report(new RemoteEventScanProgress(filesScanned, totalFiles, matchesFound));

                return new RemoteEventLiveScanSummary(
                    FilesScanned: filesScanned,
                    TotalFiles: totalFiles,
                    LiveGameMatchesFound: matchesFound,
                    SkippedUnreadableCount: skippedUnreadable,
                    NoGameInstallFound: false,
                    WasCanceled: wasCanceled,
                    Elapsed: sw.Elapsed);
            }, CancellationToken.None);
        }

        internal static string GetLocationLabel(MEGame game, string filePath, bool isCurrentFile)
        {
            if (isCurrentFile)
            {
                return "Current File";
            }

            if (string.IsNullOrWhiteSpace(filePath))
            {
                return "Live Game";
            }

            try
            {
                string[] parts = filePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                for (int i = parts.Length - 2; i >= 0; i--)
                {
                    if (parts[i].StartsWith("DLC_", StringComparison.OrdinalIgnoreCase))
                    {
                        return parts[i];
                    }
                }

                string bioGamePath = game is not (MEGame.Unknown or MEGame.LELauncher)
                    ? MEDirectories.GetBioGamePath(game)
                    : null;
                if (!string.IsNullOrEmpty(bioGamePath))
                {
                    string normalizedFile = Path.GetFullPath(filePath);
                    string normalizedBioGame = Path.GetFullPath(bioGamePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (normalizedFile.StartsWith(normalizedBioGame, StringComparison.OrdinalIgnoreCase))
                    {
                        return "Basegame";
                    }
                }

                return Path.GetFileName(Path.GetDirectoryName(filePath)) ?? "Live Game";
            }
            catch
            {
                return "Live Game";
            }
        }

        private static bool MatchesTargetClass(ExportEntry export, string targetClassName, Dictionary<int, bool> classMatchCache)
        {
            int idxClass = export.idxClass;
            if (classMatchCache.TryGetValue(idxClass, out bool matches))
            {
                return matches;
            }

            matches = string.Equals(export.ClassName, targetClassName, StringComparison.OrdinalIgnoreCase)
                      || export.IsA(targetClassName);
            classMatchCache[idxClass] = matches;
            return matches;
        }

        private static RemoteEventSearchResult CreateResult(
            ExportEntry export,
            PropertyCollection props,
            string eventName,
            bool isCurrentFile,
            string filePath,
            string fileName,
            string locationLabel)
        {
            string comment = GetCommentText(props);
            string sequencePath = export.ParentInstancedFullPath;
            if (string.IsNullOrWhiteSpace(sequencePath))
            {
                sequencePath = "(Root)";
            }

            return new RemoteEventSearchResult
            {
                IsCurrentFile = isCurrentFile,
                FilePath = filePath,
                FileName = fileName,
                LocationLabel = locationLabel,
                UIndex = export.UIndex,
                ObjectName = export.ObjectName.Instanced,
                ClassName = export.ClassName,
                SequencePath = sequencePath,
                InstancedFullPath = export.InstancedFullPath,
                EventName = eventName,
                Comment = comment
            };
        }

        private static string GetCommentText(PropertyCollection props)
        {
            if (props?.GetProp<ArrayProperty<StrProperty>>("m_aObjComment") is { Count: > 0 } comments)
            {
                return string.Join(" | ", comments
                    .Select(c => c.Value?.Trim())
                    .Where(c => !string.IsNullOrWhiteSpace(c)));
            }

            return string.Empty;
        }

        private static bool IsInTrash(IEntry entry)
        {
            IEntry current = entry;
            while (current != null)
            {
                if (string.Equals(current.ObjectName.Name, UnrealPackageFile.TrashPackageName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                current = current.Parent;
            }

            return false;
        }

        private static string TryGetFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }
        }
    }
}
