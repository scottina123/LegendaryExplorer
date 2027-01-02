using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BinaryPack;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    /// <summary>
    /// Thread-safe, file-stamp-validated in-memory cache and background prewarmer for <see cref="AssetDB"/> archives.
    /// Keeps the most recently loaded database strongly referenced (and older games weakly referenced)
    /// so opening Asset Database or asset pickers is instant while keeping memory usage bounded.
    /// </summary>
    public static class AssetDBCache
    {
        private readonly record struct CacheKey(string NormalizedPath, MEGame Game, string Build, DateTime LastWriteTimeUtc, long Length);

        private sealed class CachedEntry
        {
            public CacheKey Key { get; }
            public AssetDB Database { get; }
            public long PlotMetadataVersion;
            public readonly object PlotSync = new();
            private Dictionary<string, int> _actorTagStrRefs;
            private Dictionary<string, string> _conversationOwners;

            public CachedEntry(CacheKey key, AssetDB database, long plotMetadataVersion)
            {
                Key = key;
                Database = database;
                PlotMetadataVersion = plotMetadataVersion;
            }

            public Dictionary<string, int> GetActorTagStrRefs()
            {
                Dictionary<string, int> existing = Volatile.Read(ref _actorTagStrRefs);
                if (existing is not null)
                {
                    return existing;
                }

                lock (PlotSync)
                {
                    if (_actorTagStrRefs is not null)
                    {
                        return _actorTagStrRefs;
                    }

                    var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    if (Database?.Actors is not null)
                    {
                        foreach (ActorRecord actor in Database.Actors)
                        {
                            if (actor is not null
                                && actor.GameNameStrRef > 0
                                && !string.IsNullOrWhiteSpace(actor.Tag)
                                && !string.Equals(actor.Tag, "None", StringComparison.OrdinalIgnoreCase))
                            {
                                map.TryAdd(actor.Tag.Trim(), actor.GameNameStrRef);
                            }
                        }
                    }

                    Volatile.Write(ref _actorTagStrRefs, map);
                    return map;
                }
            }

            public Dictionary<string, string> GetConversationOwners()
            {
                Dictionary<string, string> existing = Volatile.Read(ref _conversationOwners);
                if (existing is not null)
                {
                    return existing;
                }

                lock (PlotSync)
                {
                    if (_conversationOwners is not null)
                    {
                        return _conversationOwners;
                    }

                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (Database?.Conversations is not null)
                    {
                        foreach (Conversation convo in Database.Conversations)
                        {
                            if (convo is not null
                                && !string.IsNullOrWhiteSpace(convo.ConvName)
                                && !string.IsNullOrWhiteSpace(convo.OwnerFriendlyName))
                            {
                                map.TryAdd(convo.ConvName.Trim(), convo.OwnerFriendlyName.Trim());
                            }
                        }
                    }

                    Volatile.Write(ref _conversationOwners, map);
                    return map;
                }
            }
        }

        private static readonly object Gate = new();
        private static readonly Dictionary<CacheKey, WeakReference<CachedEntry>> Entries = new();
        private static readonly Dictionary<CacheKey, (long RequestId, Task<CachedEntry> Task)> InFlight = new();
        private static CachedEntry _mostRecentEntry;
        private static long _plotMetadataVersion;
        private static long _cacheEpoch;
        private static long _nextRequestId;
        private static int _prewarmStarted;

        static AssetDBCache()
        {
            PlotDatabases.UserPlotLabelChanged += (_, _, _) => Interlocked.Increment(ref _plotMetadataVersion);
            PlotDatabases.UserPlotFavoriteChanged += (_, _, _, _) => Interlocked.Increment(ref _plotMetadataVersion);
            PlotDatabases.UserCustomPlotElementChanged += (_, _, _, _) => Interlocked.Increment(ref _plotMetadataVersion);
        }

        /// <summary>
        /// Resolves the game and archive path that <see cref="AssetDatabaseWindow"/> opens by default.
        /// </summary>
        public static bool TryGetDefaultStartupDatabase(out MEGame game, out string dbPath)
        {
            string savedPath = Settings.AssetDBPath;
            if (!string.IsNullOrWhiteSpace(savedPath)
                && savedPath.EndsWith("zip", StringComparison.OrdinalIgnoreCase)
                && File.Exists(savedPath)
                && Enum.TryParse(Settings.AssetDBGame, out MEGame savedGame)
                && savedGame != MEGame.Unknown
                && savedGame != MEGame.UDK)
            {
                string resolvedPath = AssetDatabaseWindow.GetDBPath(savedGame);
                if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
                {
                    game = savedGame;
                    dbPath = resolvedPath;
                    return true;
                }
            }

            MEGame defaultGame = MEGame.ME3;
            if (Enum.TryParse(Settings.AssetDB_DefaultGame, out MEGame configuredDefault)
                && configuredDefault != MEGame.Unknown
                && configuredDefault != MEGame.UDK)
            {
                defaultGame = configuredDefault;
            }

            string defaultPath = AssetDatabaseWindow.GetDBPath(defaultGame);
            if (!string.IsNullOrWhiteSpace(defaultPath) && File.Exists(defaultPath))
            {
                game = defaultGame;
                dbPath = defaultPath;
                return true;
            }

            game = MEGame.Unknown;
            dbPath = null;
            return false;
        }

        private static Task _prewarmTask;

        /// <summary>
        /// Starts a background prewarm of the default Asset Database once per process.
        /// Safe to call during application boot; does not block the UI thread.
        /// </summary>
        public static void PrewarmDefaultDatabase()
        {
            _ = PrewarmDefaultDatabaseAsync();
        }

        /// <summary>
        /// Starts (or returns) the one-time background prewarm task for the default Asset Database.
        /// </summary>
        internal static Task PrewarmDefaultDatabaseAsync()
        {
            if (Interlocked.Exchange(ref _prewarmStarted, 1) != 0)
            {
                return Volatile.Read(ref _prewarmTask) ?? Task.CompletedTask;
            }

            if (!TryGetDefaultStartupDatabase(out MEGame game, out string dbPath))
            {
                Volatile.Write(ref _prewarmTask, Task.CompletedTask);
                return Task.CompletedTask;
            }

            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            Task task = Task.Run(async () =>
            {
                try
                {
                    await GetOrLoadEntryAsync(dbPath, game, build, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Prewarm is strictly best-effort.
                }
            });
            Volatile.Write(ref _prewarmTask, task);
            return task;
        }

        /// <summary>
        /// Non-blocking lookup of a tag's <see cref="ActorRecord.GameNameStrRef"/> from any <see cref="AssetDB"/>
        /// already cached in memory for <paramref name="game"/>. Never performs disk I/O.
        /// </summary>
        public static bool TryGetCachedActorTagStrRef(MEGame game, string tag, out int strRef)
        {
            strRef = 0;
            if (game is MEGame.Unknown or MEGame.UDK || string.IsNullOrWhiteSpace(tag))
            {
                return false;
            }

            CachedEntry match = TryFindCachedEntryForGame(game);
            return match is not null && match.GetActorTagStrRefs().TryGetValue(tag.Trim(), out strRef) && strRef > 0;
        }

        /// <summary>
        /// Non-blocking lookup of a conversation's <see cref="Conversation.OwnerFriendlyName"/> from any <see cref="AssetDB"/>
        /// already cached in memory for <paramref name="game"/>. Never performs disk I/O.
        /// </summary>
        public static bool TryGetCachedConversationOwner(MEGame game, string conversationName, out string ownerTag)
        {
            ownerTag = null;
            if (game is MEGame.Unknown or MEGame.UDK || string.IsNullOrWhiteSpace(conversationName))
            {
                return false;
            }

            CachedEntry match = TryFindCachedEntryForGame(game);
            return match is not null
                   && match.GetConversationOwners().TryGetValue(conversationName.Trim(), out ownerTag)
                   && !string.IsNullOrWhiteSpace(ownerTag);
        }

        public static bool HasCachedDatabase(MEGame game) => TryFindCachedEntryForGame(game) is not null;

        public static bool HasDatabaseFileOnDisk(MEGame game)
        {
            if (game is MEGame.Unknown or MEGame.UDK)
            {
                return false;
            }

            string dbPath = AssetDatabaseWindow.GetDBPath(game);
            return !string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath);
        }

        /// <summary>
        /// Asynchronously resolves a conversation's <see cref="Conversation.OwnerFriendlyName"/> from the existing
        /// <see cref="AssetDB"/> archive for <paramref name="game"/> (reusing cache or joining startup prewarm).
        /// </summary>
        public static async Task<string> GetConversationOwnerAsync(MEGame game, string conversationName, CancellationToken cancellationToken = default)
        {
            if (game is MEGame.Unknown or MEGame.UDK || string.IsNullOrWhiteSpace(conversationName))
            {
                return null;
            }

            if (TryGetCachedConversationOwner(game, conversationName, out string cachedOwner))
            {
                return cachedOwner;
            }

            string dbPath = AssetDatabaseWindow.GetDBPath(game);
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                return null;
            }

            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            try
            {
                CachedEntry entry = await GetOrLoadEntryAsync(dbPath, game, build, cancellationToken).ConfigureAwait(false);
                if (entry is not null
                    && entry.Database?.DatabaseVersion == AssetDatabaseWindow.dbCurrentBuild
                    && entry.GetConversationOwners().TryGetValue(conversationName.Trim(), out string ownerTag)
                    && !string.IsNullOrWhiteSpace(ownerTag))
                {
                    return ownerTag;
                }
            }
            catch
            {
                // Best-effort fallback only.
            }

            return null;
        }

        private static CachedEntry TryFindCachedEntryForGame(MEGame game)
        {
            if (game is MEGame.Unknown or MEGame.UDK)
            {
                return null;
            }

            lock (Gate)
            {
                if (_mostRecentEntry is not null && _mostRecentEntry.Key.Game == game)
                {
                    return _mostRecentEntry;
                }

                foreach (var (key, weakRef) in Entries)
                {
                    if (key.Game == game && weakRef.TryGetTarget(out CachedEntry entry))
                    {
                        return entry;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Synchronously populates <paramref name="target"/> if the current on-disk archive is already cached in memory.
        /// Returns <c>true</c> on a cache hit so callers can skip busy indicators completely.
        /// </summary>
        public static bool TryPopulateFromCache(string dbPath, MEGame game, AssetDB target)
        {
            if (target is null || !TryBuildKey(dbPath, game, AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.'), out CacheKey key))
            {
                return false;
            }

            CachedEntry entry = TryGetCachedEntry(key);
            if (entry is null)
            {
                return false;
            }

            PopulateFromCachedEntry(entry, target, game);
            return true;
        }

        /// <summary>
        /// Loads <paramref name="dbPath"/> into <paramref name="target"/>, reusing a cached snapshot or
        /// joining an in-flight load (such as startup prewarm) when available.
        /// </summary>
        public static async Task<bool> LoadIntoAsync(string dbPath, MEGame game, AssetDB target, CancellationToken cancellationToken)
        {
            if (target is null)
            {
                return false;
            }

            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            if (!TryBuildKey(dbPath, game, build, out CacheKey key))
            {
                return false;
            }

            CachedEntry cached = TryGetCachedEntry(key);
            if (cached is not null)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                await Task.Run(() => EnsurePlotMetadataCurrent(cached, game), cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                PopulateFromCachedEntry(cached, target, game);
                return true;
            }

            Task<CachedEntry> loadTask = GetOrStartLoadTask(key);
            CachedEntry loaded;
            try
            {
                loaded = await loadTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            if (loaded is null || cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            // Valid current-build DBs are cached; dummy outdated-build placeholders are returned directly without caching.
            if (loaded.Database.DatabaseVersion == AssetDatabaseWindow.dbCurrentBuild)
            {
                PopulateFromCachedEntry(loaded, target, game);
            }
            else
            {
                CopyMetadataAndListsDirect(loaded.Database, target);
            }

            return true;
        }

        /// <summary>
        /// Updates the cache after a database has been saved to <paramref name="dbPath"/> so subsequent opens stay instant.
        /// </summary>
        public static void StoreSavedDatabase(string dbPath, MEGame game, AssetDB savedDb)
        {
            if (savedDb is null || savedDb.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild)
            {
                Invalidate(dbPath);
                return;
            }

            string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
            if (!TryBuildKey(dbPath, game, build, out CacheKey key))
            {
                Invalidate(dbPath);
                return;
            }

            var snapshot = new AssetDB();
            CopyIntoTarget(savedDb, snapshot);
            // Leave PlotMetadataVersion as -1 so the next consumer refreshes plot paths/labels/custom IDs under PlotSync.
            var entry = new CachedEntry(key, snapshot, -1);

            lock (Gate)
            {
                _cacheEpoch++;
                PruneAndRemovePathLocked(key.NormalizedPath);
                Entries[key] = new WeakReference<CachedEntry>(entry);
                _mostRecentEntry = entry;
            }
        }

        /// <summary>
        /// Invalidates any cached entries for <paramref name="dbPath"/>.
        /// </summary>
        public static void Invalidate(string dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                return;
            }

            string normalized = NormalizePath(dbPath);
            lock (Gate)
            {
                _cacheEpoch++;
                PruneAndRemovePathLocked(normalized);
            }
        }

        /// <summary>
        /// Clears all cached databases (primarily intended for tests or explicit memory reclamation).
        /// </summary>
        public static void Clear()
        {
            lock (Gate)
            {
                _cacheEpoch++;
                Entries.Clear();
                InFlight.Clear();
                _mostRecentEntry = null;
            }
        }

        private static async Task<CachedEntry> GetOrLoadEntryAsync(string dbPath, MEGame game, string build, CancellationToken cancellationToken)
        {
            if (!TryBuildKey(dbPath, game, build, out CacheKey key))
            {
                return null;
            }

            CachedEntry cached = TryGetCachedEntry(key);
            if (cached is not null)
            {
                return cached;
            }

            Task<CachedEntry> loadTask = GetOrStartLoadTask(key);
            return await loadTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        private static CachedEntry TryGetCachedEntry(CacheKey key)
        {
            lock (Gate)
            {
                if (_mostRecentEntry is not null && _mostRecentEntry.Key == key)
                {
                    return _mostRecentEntry;
                }

                if (Entries.TryGetValue(key, out WeakReference<CachedEntry> weak) && weak.TryGetTarget(out CachedEntry target))
                {
                    _mostRecentEntry = target;
                    return target;
                }
            }

            return null;
        }

        private static Task<CachedEntry> GetOrStartLoadTask(CacheKey key)
        {
            lock (Gate)
            {
                if (_mostRecentEntry is not null && _mostRecentEntry.Key == key)
                {
                    return Task.FromResult(_mostRecentEntry);
                }

                if (Entries.TryGetValue(key, out WeakReference<CachedEntry> weak) && weak.TryGetTarget(out CachedEntry existing))
                {
                    _mostRecentEntry = existing;
                    return Task.FromResult(existing);
                }

                if (InFlight.TryGetValue(key, out var existingEntry))
                {
                    return existingEntry.Task;
                }

                long epoch = _cacheEpoch;
                long requestId = ++_nextRequestId;
                Task<CachedEntry> task = Task.Run(() => ParseAndCache(key, epoch, requestId));
                InFlight[key] = (requestId, task);
                return task;
            }
        }

        private static CachedEntry ParseAndCache(CacheKey key, long startEpoch, long requestId)
        {
            try
            {
                AssetDB parsed = ParseArchive(key.Game, key.NormalizedPath, key.Build);
                if (parsed is null)
                {
                    return null;
                }

                if (parsed.DatabaseVersion == AssetDatabaseWindow.dbCurrentBuild)
                {
                    long version = Volatile.Read(ref _plotMetadataVersion);
                    parsed.PlotUsages.LoadPlotPaths(key.Game);
                    var entry = new CachedEntry(key, parsed, version);

                    lock (Gate)
                    {
                        if (_cacheEpoch == startEpoch)
                        {
                            PruneAndRemovePathLocked(key.NormalizedPath);
                            Entries[key] = new WeakReference<CachedEntry>(entry);
                            _mostRecentEntry = entry;
                        }
                    }

                    return entry;
                }

                // Outdated DB placeholder: return to caller so it can prompt to rebuild, but do not cache.
                return new CachedEntry(key, parsed, -1);
            }
            finally
            {
                lock (Gate)
                {
                    if (InFlight.TryGetValue(key, out var active) && active.RequestId == requestId)
                    {
                        InFlight.Remove(key);
                    }
                }
            }
        }

        private static AssetDB ParseArchive(MEGame game, string dbPath, string build)
        {
            try
            {
                using var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                string expectedEntryName = $"MasterDB.{game}_{build}.bin";
                if (archive.GetEntry(expectedEntryName) is ZipArchiveEntry entry)
                {
                    using var ms = new MemoryStream(checked((int)entry.Length));
                    using (Stream estream = entry.Open())
                    {
                        estream.CopyTo(ms);
                    }

                    return BinaryConverter.Deserialize<AssetDB>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                }

                // Wrong build - send dummy pdb back so caller can prompt the user to refresh.
                var pdb = new AssetDB();
                ZipArchiveEntry oldEntry = archive.Entries.FirstOrDefault(z => z.Name.StartsWith("Master", StringComparison.Ordinal));
                pdb.DatabaseVersion = "pre 2.0";
                if (oldEntry != null)
                {
                    string[] split = Path.GetFileNameWithoutExtension(oldEntry.Name).Split('_');
                    if (split.Length == 2)
                    {
                        pdb.DatabaseVersion = split[1];
                    }
                }
                return pdb;
            }
            catch (Exception e)
            {
                Console.WriteLine($"Error parsing DB: {e.Message}");
                return null;
            }
        }

        private static void EnsurePlotMetadataCurrent(CachedEntry entry, MEGame game)
        {
            long currentVersion = Volatile.Read(ref _plotMetadataVersion);
            if (Volatile.Read(ref entry.PlotMetadataVersion) == currentVersion)
            {
                return;
            }

            lock (entry.PlotSync)
            {
                currentVersion = Volatile.Read(ref _plotMetadataVersion);
                if (entry.PlotMetadataVersion != currentVersion)
                {
                    entry.Database.PlotUsages.LoadPlotPaths(game);
                    Volatile.Write(ref entry.PlotMetadataVersion, currentVersion);
                }
            }
        }

        private static void PopulateFromCachedEntry(CachedEntry entry, AssetDB target, MEGame game)
        {
            CopyNonPlotData(entry.Database, target);

            lock (entry.PlotSync)
            {
                long currentVersion = Volatile.Read(ref _plotMetadataVersion);
                if (entry.PlotMetadataVersion != currentVersion)
                {
                    entry.Database.PlotUsages.LoadPlotPaths(game);
                    Volatile.Write(ref entry.PlotMetadataVersion, currentVersion);
                }

                CopyPlotData(entry.Database.PlotUsages, target.PlotUsages);
            }
        }

        private static void CopyIntoTarget(AssetDB source, AssetDB target)
        {
            CopyNonPlotData(source, target);
            CopyPlotData(source.PlotUsages, target.PlotUsages);
        }

        private static void CopyNonPlotData(AssetDB source, AssetDB target)
        {
            target.Game = source.Game;
            target.GenerationDate = source.GenerationDate;
            target.DatabaseVersion = source.DatabaseVersion;
            target.Localization = source.Localization;
            target.FileList.AddRange(source.FileList);
            target.ContentDir.AddRange(source.ContentDir);
            target.ClassRecords.AddRange(source.ClassRecords);
            target.Animations.AddRange(source.Animations);
            target.Materials.AddRange(source.Materials);
            target.MaterialBoolSpecs.AddRange(source.MaterialBoolSpecs);
            target.Meshes.AddRange(source.Meshes);
            target.FaceFXAssets.AddRange(source.FaceFXAssets);
            target.Particles.AddRange(source.Particles);
            target.Textures.AddRange(source.Textures);
            target.GUIElements.AddRange(source.GUIElements);
            target.Conversations.AddRange(source.Conversations);
            target.SequenceEvents.AddRange(source.SequenceEvents);
            target.TlkStrings.AddRange(source.TlkStrings);
            target.Actors.AddRange(source.Actors);
            target.Tags.AddRange(source.Tags);
            target.GestureTracks.AddRange(source.GestureTracks);
            target.PropActions.AddRange(source.PropActions);
            target.MorphFaces.AddRange(source.MorphFaces);
            target.BioPlanetMaterials.AddRange(source.BioPlanetMaterials);

            // Clone ConvoLine shells so per-window TLK text enrichment / empty-line pruning never mutates the shared cache.
            target.Lines.EnsureCapacity(target.Lines.Count + source.Lines.Count);
            foreach (ConvoLine line in source.Lines)
            {
                target.Lines.Add(new ConvoLine(line.StrRef, line.Speaker, line.Convo) { Line = line.Line });
            }
        }

        private static void CopyPlotData(PlotUsageDB source, PlotUsageDB target)
        {
            // Clone PlotRecord shells so WPF PropertyChanged subscriptions and favorite/label UI state stay isolated per window.
            CopyPlotRecords(source.Bools, target.Bools);
            CopyPlotRecords(source.Ints, target.Ints);
            CopyPlotRecords(source.Floats, target.Floats);
            CopyPlotRecords(source.Conditionals, target.Conditionals);
            CopyPlotRecords(source.Transitions, target.Transitions);
        }

        private static void CopyPlotRecords(List<PlotRecord> source, List<PlotRecord> target)
        {
            target.EnsureCapacity(target.Count + source.Count);
            foreach (PlotRecord rec in source)
            {
                target.Add(new PlotRecord(rec.ElementType, rec.ElementID)
                {
                    Usages = rec.Usages,
                    BaseUsage = rec.BaseUsage,
                    Path = rec.Path,
                    SemanticLabel = rec.SemanticLabel,
                    FallbackPath = rec.FallbackPath,
                    LoadedGame = rec.LoadedGame,
                    LoadedLabelVersion = rec.LoadedLabelVersion,
                    IsFavorite = rec.IsFavorite
                });
            }
        }

        private static void CopyMetadataAndListsDirect(AssetDB source, AssetDB target)
        {
            target.Game = source.Game;
            target.GenerationDate = source.GenerationDate;
            target.DatabaseVersion = source.DatabaseVersion;
            target.Localization = source.Localization;
            target.FileList.AddRange(source.FileList);
            target.ContentDir.AddRange(source.ContentDir);
            target.AddRecords(source);
        }

        private static bool TryBuildKey(string dbPath, MEGame game, string build, out CacheKey key)
        {
            key = default;
            if (string.IsNullOrWhiteSpace(dbPath))
            {
                return false;
            }

            try
            {
                string normalized = NormalizePath(dbPath);
                var info = new FileInfo(normalized);
                if (!info.Exists)
                {
                    return false;
                }

                key = new CacheKey(normalized, game, build, info.LastWriteTimeUtc, info.Length);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizePath(string dbPath) => Path.GetFullPath(dbPath).ToUpperInvariant();

        private static void PruneAndRemovePathLocked(string normalizedPath)
        {
            if (_mostRecentEntry is not null && _mostRecentEntry.Key.NormalizedPath == normalizedPath)
            {
                _mostRecentEntry = null;
            }

            List<CacheKey> toRemove = null;
            foreach (var kvp in Entries)
            {
                if (kvp.Key.NormalizedPath == normalizedPath || !kvp.Value.TryGetTarget(out _))
                {
                    toRemove ??= new List<CacheKey>();
                    toRemove.Add(kvp.Key);
                }
            }

            if (toRemove is not null)
            {
                foreach (CacheKey k in toRemove)
                {
                    Entries.Remove(k);
                }
            }
        }
    }
}
