using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.AssetDatabase;

/// <summary>
/// Resolves asset-database file keys without repeatedly walking the game installation.
/// </summary>
public static class AssetDatabaseFilePathResolver
{
        public static Task<Dictionary<int, string>> BuildIndexAsync(AssetDB database, MEGame game,
            CancellationToken cancellationToken)
        {
            if (database is null)
            {
                return Task.FromResult(new Dictionary<int, string>());
            }

            // Snapshot FileList and ContentDir on the caller's thread so background traversal cannot race with Clear/Reload.
            FileNameDirKeyPair[] fileListSnapshot = database.FileList.ToArray();
            string[] contentDirSnapshot = database.ContentDir.ToArray();

            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                string gamePath = MEDirectories.GetDefaultGamePath(game);
                if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath))
                {
                    return new Dictionary<int, string>();
                }

                // GetAllGameFiles performs one cached traversal. Resolving each selection with
                // Directory.EnumerateFiles(..., AllDirectories) made every click walk the install again.
                List<string> installedFiles = MELoadedFiles.GetAllGameFiles(gamePath, game);
                cancellationToken.ThrowIfCancellationRequested();
                return BuildIndex(fileListSnapshot, contentDirSnapshot, installedFiles, cancellationToken);
            }, cancellationToken);
        }

        internal static Dictionary<int, string> BuildIndex(IReadOnlyList<FileNameDirKeyPair> databaseFiles,
            IReadOnlyList<string> contentDirectories, IEnumerable<string> installedFiles,
            CancellationToken cancellationToken = default)
        {
            var resolvedPaths = new Dictionary<int, string>();
            if (databaseFiles is null || contentDirectories is null || installedFiles is null)
            {
                return resolvedPaths;
            }

            var pathByContentAndFile = new Dictionary<(string ContentDir, string FileName), string>(ContentFileKeyComparer.Instance);
            foreach (string path in installedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                string fileName = Path.GetFileName(path);
                if (string.IsNullOrEmpty(fileName))
                {
                    continue;
                }

                string contentDirectory = GetContentDirectoryName(path);
                if (!string.IsNullOrEmpty(contentDirectory))
                {
                    pathByContentAndFile.TryAdd((contentDirectory, fileName), path);
                }
            }

            for (int fileKey = 0; fileKey < databaseFiles.Count; fileKey++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileNameDirKeyPair databaseFile = databaseFiles[fileKey];
                if (databaseFile is null
                    || string.IsNullOrEmpty(databaseFile.FileName)
                    || databaseFile.DirectoryKey < 0
                    || databaseFile.DirectoryKey >= contentDirectories.Count)
                {
                    continue;
                }

                string contentDirectory = contentDirectories[databaseFile.DirectoryKey];
                if (string.IsNullOrEmpty(contentDirectory))
                {
                    continue;
                }

                if (pathByContentAndFile.TryGetValue((contentDirectory, databaseFile.FileName), out string match))
                {
                    resolvedPaths[fileKey] = match;
                }
            }

            return resolvedPaths;
        }

        internal static string GetContentDirectoryName(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
            {
                return null;
            }

            ReadOnlySpan<char> span = filePath.AsSpan();
            int end = LastSeparatorIndex(span);
            while (end > 0)
            {
                int start = LastSeparatorIndex(span[..end]);
                ReadOnlySpan<char> segment = span.Slice(start + 1, end - start - 1);
                if (segment.StartsWith("Cooked", StringComparison.OrdinalIgnoreCase))
                {
                    if (start <= 0)
                    {
                        return null;
                    }
                    int parentStart = LastSeparatorIndex(span[..start]);
                    ReadOnlySpan<char> parentSegment = span.Slice(parentStart + 1, start - parentStart - 1);
                    return parentSegment.Length > 0 ? parentSegment.ToString() : null;
                }

                end = start;
            }

            return null;
        }

        private static int LastSeparatorIndex(ReadOnlySpan<char> path)
        {
            for (int i = path.Length - 1; i >= 0; i--)
            {
                char c = path[i];
                if (c == '\\' || c == '/')
                {
                    return i;
                }
            }
            return -1;
        }

        private sealed class ContentFileKeyComparer : IEqualityComparer<(string ContentDir, string FileName)>
        {
            public static readonly ContentFileKeyComparer Instance = new();

            public bool Equals((string ContentDir, string FileName) x, (string ContentDir, string FileName) y) =>
                string.Equals(x.ContentDir, y.ContentDir, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.FileName, y.FileName, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string ContentDir, string FileName) obj) =>
                HashCode.Combine(
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ContentDir),
                    StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FileName));
        }
}
