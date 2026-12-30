using System;
using System.Collections.Generic;
using System.IO;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Newtonsoft.Json;

namespace LegendaryExplorerCore.Kismet
{
    /// <summary>
    /// Resolved label metadata for a Kismet Sequence: user custom label (if any) and built-in LEX vanilla summary (if any).
    /// </summary>
    public readonly record struct SequenceLabelInfo(
        string SequenceKey,
        string SequenceDisplayName,
        string UserLabel,
        string DefaultSummary)
    {
        public bool HasUserLabel => !string.IsNullOrWhiteSpace(UserLabel);
        public bool HasDefaultSummary => !string.IsNullOrWhiteSpace(DefaultSummary);
        public string DisplayLabel => HasUserLabel ? UserLabel : DefaultSummary;
        public bool HasDisplayLabel => !string.IsNullOrWhiteSpace(DisplayLabel);
    }

    /// <summary>
    /// Provides plain-English summaries for vanilla Kismet Sequences (base game and official DLCs, excluding DLC mods)
    /// and persists user-authored custom sequence labels (which override vanilla LEX summaries and label mod/custom sequences).
    /// </summary>
    public static class SequenceSummaryDatabase
    {
        private const string EmbeddedArchiveName = "SequenceSummaries.zip";
        private const string EmbeddedJsonEntryName = "vanilla_sequences.json";
        private const string UserLabelsFileName = "user_sequence_labels.json";
        private const string WorldLevelPrefix = "TheWorld.PersistentLevel.";

        private static readonly object DefaultLock = new();
        private static Dictionary<int, Dictionary<string, string>> _defaultByName;
        private static Dictionary<int, Dictionary<string, Dictionary<string, string>>> _defaultByFile;

        private static readonly object UserLock = new();
        private static readonly Dictionary<int, Dictionary<string, string>> UserLabelsByGame = new();
        private static string _userLabelsAppDataFolder;
        private static bool _userLabelsLoaded;

        /// <summary>
        /// Fired after a user custom sequence label is added, edited, or cleared.
        /// Arguments are (game, sequenceKey).
        /// </summary>
        public static event Action<MEGame, string> LabelsChanged;

        public static int GetGameNumber(MEGame game) => ConversationSummaryDatabase.GetGameNumber(game);

        /// <summary>
        /// Normalizes an entry's InstancedFullPath by stripping the standard TheWorld.PersistentLevel. prefix.
        /// </summary>
        public static string NormalizeSequencePath(string instancedFullPath)
        {
            if (string.IsNullOrWhiteSpace(instancedFullPath))
            {
                return string.Empty;
            }

            string trimmed = instancedFullPath.Trim();
            if (trimmed.StartsWith(WorldLevelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[WorldLevelPrefix.Length..];
            }

            return trimmed;
        }

        /// <summary>
        /// Resolves a Sequence, PrefabSequence, or SequenceReference entry to its underlying Sequence entry.
        /// </summary>
        public static bool TryResolveSequenceEntry(IEntry entry, out IEntry sequenceEntry)
        {
            sequenceEntry = null;
            if (entry?.FileRef == null || GetGameNumber(entry.Game) == 0)
            {
                return false;
            }

            if (entry is ExportEntry { IsDefaultObject: true })
            {
                return false;
            }

            if (entry.ClassName is "Sequence" or "PrefabSequence")
            {
                sequenceEntry = entry;
                return true;
            }

            if (entry is ExportEntry seqRefExport && string.Equals(seqRefExport.ClassName, "SequenceReference", StringComparison.OrdinalIgnoreCase))
            {
                var refProp = seqRefExport.GetProperty<ObjectProperty>("oSequenceReference");
                if (refProp != null && refProp.Value != 0 && seqRefExport.FileRef.TryGetEntry(refProp.Value, out IEntry target)
                    && target.ClassName is "Sequence" or "PrefabSequence")
                {
                    sequenceEntry = target;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Computes the canonical storage key ("FileNameWithoutExt|NormalizedSeqPath") for a sequence entry.
        /// </summary>
        public static string GetSequenceKey(IEntry entry)
        {
            if (!TryResolveSequenceEntry(entry, out IEntry seq))
            {
                return null;
            }

            string fileName = !string.IsNullOrWhiteSpace(seq.FileRef?.FilePath)
                ? Path.GetFileNameWithoutExtension(seq.FileRef.FilePath)
                : string.Empty;
            string normPath = NormalizeSequencePath(seq.InstancedFullPath);
            if (string.IsNullOrWhiteSpace(normPath))
            {
                return null;
            }

            return $"{fileName}|{normPath}";
        }

        /// <summary>
        /// Loads user custom sequence labels from <paramref name="appDataFolder"/>.
        /// </summary>
        public static void LoadUserLabels(string appDataFolder)
        {
            lock (UserLock)
            {
                if (_userLabelsLoaded && string.Equals(_userLabelsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                _userLabelsAppDataFolder = appDataFolder;
                _userLabelsLoaded = true;
                UserLabelsByGame.Clear();

                string filePath = GetUserLabelsFilePath(appDataFolder);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                try
                {
                    string json = File.ReadAllText(filePath);
                    var raw = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, string>>>(json);
                    if (raw == null)
                    {
                        return;
                    }

                    foreach (var (gameKey, entries) in raw)
                    {
                        if (!int.TryParse(gameKey, out int gameNumber) || gameNumber is < 1 or > 3 || entries == null)
                        {
                            continue;
                        }

                        var clean = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (seqKey, label) in entries)
                        {
                            string k = seqKey?.Trim();
                            string v = label?.Trim();
                            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                            {
                                clean[k] = v;
                            }
                        }

                        if (clean.Count > 0)
                        {
                            UserLabelsByGame[gameNumber] = clean;
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable or malformed user label files.
                }
            }
        }

        /// <summary>
        /// Gets the built-in plain-English vanilla LEX summary for a sequence by game, file name, normalized path, and object name.
        /// </summary>
        public static string GetDefaultSummary(MEGame game, string fileName, string sequencePath, string sequenceObjectName = null)
        {
            int gameNumber = GetGameNumber(game);
            if (gameNumber == 0)
            {
                return null;
            }

            EnsureDefaultSummariesLoaded();
            string normPath = NormalizeSequencePath(sequencePath);
            string baseFile = !string.IsNullOrWhiteSpace(fileName) ? Path.GetFileNameWithoutExtension(fileName.Trim()) : string.Empty;

            lock (DefaultLock)
            {
                if (!string.IsNullOrEmpty(baseFile)
                    && !string.IsNullOrEmpty(normPath)
                    && _defaultByFile != null
                    && _defaultByFile.TryGetValue(gameNumber, out var files)
                    && files.TryGetValue(baseFile, out var pathMap)
                    && pathMap.TryGetValue(normPath, out string exactSummary)
                    && !string.IsNullOrWhiteSpace(exactSummary))
                {
                    return exactSummary;
                }

                string nameLookup = !string.IsNullOrWhiteSpace(sequenceObjectName)
                    ? sequenceObjectName.Trim()
                    : ExtractLeafName(normPath);

                if (!string.IsNullOrEmpty(nameLookup)
                    && _defaultByName != null
                    && _defaultByName.TryGetValue(gameNumber, out var nameMap)
                    && nameMap.TryGetValue(nameLookup, out string sharedSummary)
                    && !string.IsNullOrWhiteSpace(sharedSummary))
                {
                    return sharedSummary;
                }
            }

            return null;
        }

        public static string GetDefaultSummary(IEntry entry)
        {
            if (!TryResolveSequenceEntry(entry, out IEntry seq))
            {
                return null;
            }

            string fileName = !string.IsNullOrWhiteSpace(seq.FileRef?.FilePath)
                ? Path.GetFileNameWithoutExtension(seq.FileRef.FilePath)
                : string.Empty;

            return GetDefaultSummary(seq.Game, fileName, seq.InstancedFullPath, seq.ObjectName.Instanced);
        }

        public static string GetUserLabel(MEGame game, string sequenceKey)
        {
            int gameNumber = GetGameNumber(game);
            if (gameNumber == 0 || string.IsNullOrWhiteSpace(sequenceKey))
            {
                return null;
            }

            lock (UserLock)
            {
                if (UserLabelsByGame.TryGetValue(gameNumber, out var map)
                    && map.TryGetValue(sequenceKey.Trim(), out string label)
                    && !string.IsNullOrWhiteSpace(label))
                {
                    return label;
                }
            }

            return null;
        }

        public static string GetUserLabel(IEntry entry)
        {
            string key = GetSequenceKey(entry);
            return key != null ? GetUserLabel(entry.Game, key) : null;
        }

        /// <summary>
        /// Gets the effective sequence label for <paramref name="entry"/>:
        /// user custom sequence label -> built-in vanilla LEX sequence summary -> null.
        /// </summary>
        public static string GetDisplayLabel(IEntry entry)
        {
            if (!TryResolveSequenceEntry(entry, out IEntry seq))
            {
                return null;
            }

            string userLabel = GetUserLabel(seq);
            if (!string.IsNullOrWhiteSpace(userLabel))
            {
                return userLabel;
            }

            return GetDefaultSummary(seq);
        }

        public static SequenceLabelInfo GetLabelInfo(IEntry entry)
        {
            if (!TryResolveSequenceEntry(entry, out IEntry seq))
            {
                return new SequenceLabelInfo(string.Empty, string.Empty, null, null);
            }

            string key = GetSequenceKey(seq) ?? string.Empty;
            string displayName = NormalizeSequencePath(seq.InstancedFullPath);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                displayName = seq.ObjectName.Instanced;
            }

            return new SequenceLabelInfo(
                key,
                displayName,
                GetUserLabel(seq.Game, key),
                GetDefaultSummary(seq));
        }

        public static SequenceLabelInfo SetUserLabel(
            MEGame game,
            string sequenceKey,
            string label,
            string appDataFolder = null,
            string displayName = null,
            string defaultSummary = null)
        {
            int gameNumber = GetGameNumber(game);
            if (gameNumber == 0 || string.IsNullOrWhiteSpace(sequenceKey))
            {
                return new SequenceLabelInfo(sequenceKey ?? string.Empty, displayName ?? string.Empty, null, defaultSummary);
            }

            string normalizedKey = sequenceKey.Trim();
            string trimmed = label?.Trim();
            bool changed = false;

            lock (UserLock)
            {
                if (!string.IsNullOrWhiteSpace(appDataFolder))
                {
                    if (!_userLabelsLoaded || !string.Equals(_userLabelsAppDataFolder, appDataFolder, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadUserLabels(appDataFolder);
                    }
                }

                string existing = UserLabelsByGame.TryGetValue(gameNumber, out var existingMap)
                                  && existingMap.TryGetValue(normalizedKey, out string cur)
                    ? cur
                    : null;

                if (string.IsNullOrEmpty(trimmed))
                {
                    if (existing != null)
                    {
                        existingMap.Remove(normalizedKey);
                        if (existingMap.Count == 0)
                        {
                            UserLabelsByGame.Remove(gameNumber);
                        }
                        changed = true;
                    }
                }
                else
                {
                    if (!string.Equals(existing, trimmed, StringComparison.Ordinal))
                    {
                        if (!UserLabelsByGame.TryGetValue(gameNumber, out var map))
                        {
                            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            UserLabelsByGame[gameNumber] = map;
                        }
                        map[normalizedKey] = trimmed;
                        changed = true;
                    }
                }

                if (changed)
                {
                    SaveUserLabelsLocked();
                }
            }

            if (changed)
            {
                LabelsChanged?.Invoke(game, normalizedKey);
            }

            return new SequenceLabelInfo(
                normalizedKey,
                displayName ?? normalizedKey,
                GetUserLabel(game, normalizedKey),
                defaultSummary);
        }

        public static SequenceLabelInfo SetUserLabel(IEntry entry, string label, string appDataFolder = null)
        {
            if (!TryResolveSequenceEntry(entry, out IEntry seq))
            {
                return new SequenceLabelInfo(string.Empty, string.Empty, null, null);
            }

            string key = GetSequenceKey(seq);
            string displayName = NormalizeSequencePath(seq.InstancedFullPath);
            string defaultSummary = GetDefaultSummary(seq);
            return SetUserLabel(seq.Game, key, label, appDataFolder, displayName, defaultSummary);
        }

        public static string FormatLabelToolTip(IEntry entry)
        {
            SequenceLabelInfo info = GetLabelInfo(entry);
            if (string.IsNullOrWhiteSpace(info.SequenceDisplayName))
            {
                return null;
            }

            if (info.HasUserLabel && info.HasDefaultSummary)
            {
                return $"{info.SequenceDisplayName}\nCustom label: {info.UserLabel}\nDefault LEX summary: {info.DefaultSummary}";
            }

            if (info.HasUserLabel)
            {
                return $"{info.SequenceDisplayName}\nCustom label: {info.UserLabel}";
            }

            if (info.HasDefaultSummary)
            {
                return $"{info.SequenceDisplayName}\n{info.DefaultSummary}";
            }

            return null;
        }

        private static string ExtractLeafName(string normPath)
        {
            if (string.IsNullOrWhiteSpace(normPath))
            {
                return string.Empty;
            }

            int lastDot = normPath.LastIndexOf('.');
            return lastDot >= 0 && lastDot + 1 < normPath.Length ? normPath[(lastDot + 1)..] : normPath;
        }

        private static string GetUserLabelsFilePath(string appDataFolder) =>
            string.IsNullOrWhiteSpace(appDataFolder) ? null : Path.Combine(appDataFolder, UserLabelsFileName);

        private static void SaveUserLabelsLocked()
        {
            string filePath = GetUserLabelsFilePath(_userLabelsAppDataFolder);
            if (string.IsNullOrEmpty(filePath))
            {
                return;
            }

            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var ordered = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
                foreach (var (gameNumber, map) in UserLabelsByGame)
                {
                    if (map.Count == 0)
                    {
                        continue;
                    }

                    var sortedMap = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in map)
                    {
                        sortedMap[k] = v;
                    }

                    ordered[gameNumber.ToString()] = sortedMap;
                }

                string json = JsonConvert.SerializeObject(ordered, Formatting.Indented);
                string tempPath = filePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, filePath, overwrite: true);
            }
            catch
            {
                // Ignore transient IO failures.
            }
        }

        private static void EnsureDefaultSummariesLoaded()
        {
            if (_defaultByFile != null && _defaultByName != null)
            {
                return;
            }

            lock (DefaultLock)
            {
                if (_defaultByFile != null && _defaultByName != null)
                {
                    return;
                }

                _defaultByName = new Dictionary<int, Dictionary<string, string>>();
                _defaultByFile = new Dictionary<int, Dictionary<string, Dictionary<string, string>>>();
                try
                {
                    string json = LegendaryExplorerCoreUtilities.LoadStringFromCompressedResource(
                        EmbeddedArchiveName,
                        EmbeddedJsonEntryName);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        PopulateDefaultSummariesFromJsonLocked(json);
                    }
                }
                catch
                {
                    // Keep empty dictionaries if embedded resource is not present.
                }
            }
        }

        private sealed class SerializedSequenceSummaries
        {
            [JsonProperty("byName")]
            public Dictionary<string, Dictionary<string, string>> ByName { get; set; }

            [JsonProperty("byFile")]
            public Dictionary<string, Dictionary<string, Dictionary<string, string>>> ByFile { get; set; }
        }

        private static void PopulateDefaultSummariesFromJsonLocked(string json)
        {
            _defaultByName = new Dictionary<int, Dictionary<string, string>>();
            _defaultByFile = new Dictionary<int, Dictionary<string, Dictionary<string, string>>>();

            var parsed = JsonConvert.DeserializeObject<SerializedSequenceSummaries>(json);
            if (parsed == null)
            {
                return;
            }

            if (parsed.ByName != null)
            {
                foreach (var (gameKey, entries) in parsed.ByName)
                {
                    if (!int.TryParse(gameKey, out int gameNumber) || gameNumber is < 1 or > 3 || entries == null)
                    {
                        continue;
                    }

                    var map = new Dictionary<string, string>(entries.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var (name, summary) in entries)
                    {
                        string k = name?.Trim();
                        string v = summary?.Trim();
                        if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                        {
                            map[k] = v;
                        }
                    }

                    _defaultByName[gameNumber] = map;
                }
            }

            if (parsed.ByFile != null)
            {
                foreach (var (gameKey, files) in parsed.ByFile)
                {
                    if (!int.TryParse(gameKey, out int gameNumber) || gameNumber is < 1 or > 3 || files == null)
                    {
                        continue;
                    }

                    var fileMap = new Dictionary<string, Dictionary<string, string>>(files.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var (fileName, pathEntries) in files)
                    {
                        if (string.IsNullOrWhiteSpace(fileName) || pathEntries == null)
                        {
                            continue;
                        }

                        var pathMap = new Dictionary<string, string>(pathEntries.Count, StringComparer.OrdinalIgnoreCase);
                        foreach (var (seqPath, summary) in pathEntries)
                        {
                            string k = NormalizeSequencePath(seqPath);
                            string v = summary?.Trim();
                            if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
                            {
                                pathMap[k] = v;
                            }
                        }

                        if (pathMap.Count > 0)
                        {
                            fileMap[fileName.Trim()] = pathMap;
                        }
                    }

                    _defaultByFile[gameNumber] = fileMap;
                }
            }
        }

        internal static void ResetForTests(string defaultSummariesJson = null)
        {
            lock (UserLock)
            {
                UserLabelsByGame.Clear();
                _userLabelsAppDataFolder = null;
                _userLabelsLoaded = false;
            }

            lock (DefaultLock)
            {
                if (defaultSummariesJson != null)
                {
                    PopulateDefaultSummariesFromJsonLocked(defaultSummariesJson);
                }
                else
                {
                    _defaultByName = null;
                    _defaultByFile = null;
                }
            }
        }
    }
}
