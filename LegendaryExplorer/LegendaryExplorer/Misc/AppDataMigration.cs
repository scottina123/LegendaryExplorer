using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace LegendaryExplorer.Misc
{
    /// <summary>
    /// Gives this fork its own %APPDATA% folder. The first time it runs without one, it seeds the folder from the folder it used to
    /// share with official LEX builds, so settings, favorites, recents and caches carry over; after that the two never touch each other.
    /// </summary>
    public static class AppDataMigration
    {
        /// <summary>Large caches only this fork reads: moved (a rename on the same drive) rather than copied, since official builds never use them.</summary>
        public static readonly string[] ForkOnlyEntries = ["CutsceneCorpus", "DialogueConversationCaches"];

        /// <summary>Left in the shared folder: no current code reads it, and it holds over half a million files.</summary>
        public static readonly string[] SkippedEntries = ["LE3MaterialCompiler"];

        public const string StagingSuffix = ".migrating";

        /// <summary>
        /// Returns <paramref name="forkFolder"/> (with a trailing separator), creating and seeding it first if it doesn't exist yet.
        /// The copy goes into a staging folder that is renamed into place at the end, so an interrupted migration resumes on the next start
        /// instead of leaving a half-filled folder that looks finished.
        /// </summary>
        public static string EnsureForkFolder(string forkFolder, string sharedFolder)
        {
            forkFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(forkFolder));
            if (Directory.Exists(forkFolder))
            {
                return forkFolder + Path.DirectorySeparatorChar;
            }

            string staging = forkFolder + StagingSuffix;
            // A second LEX process (the Lightmass command line, say) starting at the same moment waits for the first migration
            using var mutex = new Mutex(false, @"Local\" + Path.GetFileName(forkFolder) + ".AppDataMigration");
            try
            {
                mutex.WaitOne();
            }
            catch (AbandonedMutexException)
            {
                // The other process died mid-migration: carry on from its staging folder
            }
            try
            {
                if (Directory.Exists(forkFolder))
                {
                    return forkFolder + Path.DirectorySeparatorChar;
                }
                if (Directory.Exists(sharedFolder) || Directory.Exists(staging))
                {
                    var stopwatch = Stopwatch.StartNew();
                    Directory.CreateDirectory(staging);
                    if (Directory.Exists(sharedFolder))
                    {
                        Seed(sharedFolder, staging);
                    }
                    MoveWithRetry(staging, forkFolder);
                    Debug.WriteLine($"Migrated LEX settings from {sharedFolder} to {forkFolder} in {stopwatch.ElapsedMilliseconds} ms");
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine($"Could not finish migrating LEX settings to {forkFolder}: {e}");
                if (!Directory.Exists(forkFolder) && Directory.Exists(staging))
                {
                    // Work from the staging folder for this session; the next start resumes the migration around what is already there
                    return staging + Path.DirectorySeparatorChar;
                }
            }
            finally
            {
                mutex.ReleaseMutex();
            }

            Directory.CreateDirectory(forkFolder);
            return forkFolder + Path.DirectorySeparatorChar;
        }

        private static void Seed(string sharedFolder, string staging)
        {
            var source = new DirectoryInfo(sharedFolder);
            foreach (var entry in source.EnumerateFileSystemInfos())
            {
                if (SkippedEntries.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)) continue;
                string target = Path.Combine(staging, entry.Name);
                try
                {
                    if (entry is DirectoryInfo dir)
                    {
                        if (ForkOnlyEntries.Contains(entry.Name, StringComparer.OrdinalIgnoreCase) && !Directory.Exists(target))
                        {
                            try
                            {
                                Directory.Move(dir.FullName, target);
                                continue;
                            }
                            catch (IOException)
                            {
                                // A different drive or a file held open: copy it instead
                            }
                            catch (UnauthorizedAccessException)
                            {
                            }
                        }
                        CopyDirectory(dir, target);
                    }
                    else if (entry is FileInfo file)
                    {
                        CopyFile(file, target);
                    }
                }
                catch (Exception e)
                {
                    Debug.WriteLine($"Skipped {entry.FullName} while migrating LEX settings: {e.Message}");
                }
            }
        }

        private static void CopyDirectory(DirectoryInfo source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var entry in source.EnumerateFileSystemInfos())
            {
                string childTarget = Path.Combine(target, entry.Name);
                try
                {
                    if (entry is DirectoryInfo dir)
                    {
                        // Don't follow junctions or symbolic links out of the folder
                        if ((dir.Attributes & FileAttributes.ReparsePoint) == 0) CopyDirectory(dir, childTarget);
                    }
                    else if (entry is FileInfo file)
                    {
                        CopyFile(file, childTarget);
                    }
                }
                catch (Exception e)
                {
                    Debug.WriteLine($"Skipped {entry.FullName} while migrating LEX settings: {e.Message}");
                }
            }
        }

        /// <summary>Never overwrites: on a resumed migration, what is already in the staging folder is newer than the shared copy.</summary>
        private static void CopyFile(FileInfo source, string target)
        {
            if (File.Exists(target)) return;
            string partial = target + StagingSuffix;
            File.Copy(source.FullName, partial, overwrite: true);
            File.Move(partial, target);
        }

        private static void MoveWithRetry(string from, string to)
        {
            // Antivirus and the search indexer briefly open newly written files, which blocks renaming their folder
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (Exception e) when (attempt < 10 && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(100 * attempt);
                }
            }
        }
    }
}
