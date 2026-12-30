using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Newtonsoft.Json;

namespace LegendaryExplorerCore.Dialogue
{
    /// <summary>
    /// Resolved label metadata for a BioConversation: user override (if any) and built-in LEX vanilla summary (if any).
    /// </summary>
    public readonly record struct ConversationLabelInfo(string ConversationName, string UserLabel, string DefaultSummary)
    {
        public bool HasUserLabel => !string.IsNullOrWhiteSpace(UserLabel);
        public bool HasDefaultSummary => !string.IsNullOrWhiteSpace(DefaultSummary);
        public string DisplayLabel => HasUserLabel ? UserLabel : DefaultSummary;
        public bool HasDisplayLabel => !string.IsNullOrWhiteSpace(DisplayLabel);
    }

    /// <summary>
    /// Provides plain-English summaries for vanilla BioConversations (base game and official DLCs, excluding DLC mods)
    /// and persists user-authored custom labels (which override the default LEX summary for vanilla conversations and
    /// provide labels for DLC mod conversations).
    /// </summary>
    public static class ConversationSummaryDatabase
    {
        private const string EmbeddedArchiveName = "ConversationSummaries.zip";
        private const string EmbeddedJsonEntryName = "vanilla_summaries.json";
        private const string UserLabelsFileName = "user_conversation_labels.json";

        private static readonly object DefaultLock = new();
        private static Dictionary<int, Dictionary<string, string>> _defaultSummariesByGame;

        private static readonly object UserLock = new();
        private static readonly Dictionary<int, Dictionary<string, string>> UserLabelsByGame = new();
        private static string _userLabelsAppDataFolder;
        private static bool _userLabelsLoaded;

        private static readonly ConditionalWeakTable<IMEPackage, PackageConversationIndex> PackageIndexCache = new();

        /// <summary>
        /// Fired after a user custom label for a conversation is added, edited, or cleared.
        /// Arguments are (game, conversationName).
        /// </summary>
        public static event Action<MEGame, string> LabelsChanged;

        /// <summary>
        /// Maps any ME/LE game enum to its trilogy game number (1, 2, or 3), or 0 if unsupported.
        /// </summary>
        public static int GetGameNumber(MEGame game)
        {
            if (game.IsGame1()) return 1;
            if (game.IsGame2()) return 2;
            if (game.IsGame3()) return 3;
            return 0;
        }

        /// <summary>
        /// Loads user custom conversation labels from <paramref name="appDataFolder"/>.
        /// Safe to call multiple times; reloads if the folder path changes.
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
                        foreach (var (convName, label) in entries)
                        {
                            string key = convName?.Trim();
                            string val = label?.Trim();
                            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
                            {
                                clean[key] = val;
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
        /// Gets the built-in plain-English vanilla LEX summary for a conversation, or null if not a vanilla conversation.
        /// </summary>
        public static string GetDefaultSummary(MEGame game, string conversationName)
        {
            int gameNumber = GetGameNumber(game);
            string normalized = NormalizeConversationName(conversationName);
            if (gameNumber == 0 || normalized == null)
            {
                return null;
            }

            EnsureDefaultSummariesLoaded();
            lock (DefaultLock)
            {
                if (_defaultSummariesByGame != null
                    && _defaultSummariesByGame.TryGetValue(gameNumber, out var map)
                    && map.TryGetValue(normalized, out string summary)
                    && !string.IsNullOrWhiteSpace(summary))
                {
                    return summary;
                }
            }

            return null;
        }

        /// <summary>
        /// Gets the user-defined custom label for a conversation, or null if none is set.
        /// </summary>
        public static string GetUserLabel(MEGame game, string conversationName)
        {
            int gameNumber = GetGameNumber(game);
            string normalized = NormalizeConversationName(conversationName);
            if (gameNumber == 0 || normalized == null)
            {
                return null;
            }

            lock (UserLock)
            {
                if (UserLabelsByGame.TryGetValue(gameNumber, out var map)
                    && map.TryGetValue(normalized, out string label)
                    && !string.IsNullOrWhiteSpace(label))
                {
                    return label;
                }
            }

            return null;
        }

        /// <summary>
        /// Gets the effective label to display: user custom label if set, otherwise default LEX vanilla summary, otherwise null.
        /// </summary>
        public static string GetDisplayLabel(MEGame game, string conversationName)
        {
            string userLabel = GetUserLabel(game, conversationName);
            if (!string.IsNullOrWhiteSpace(userLabel))
            {
                return userLabel;
            }

            return GetDefaultSummary(game, conversationName);
        }

        /// <summary>
        /// Returns both user custom label and default LEX vanilla summary for <paramref name="conversationName"/>.
        /// </summary>
        public static ConversationLabelInfo GetLabelInfo(MEGame game, string conversationName)
        {
            string normalized = NormalizeConversationName(conversationName) ?? string.Empty;
            if (string.IsNullOrEmpty(normalized))
            {
                return new ConversationLabelInfo(string.Empty, null, null);
            }

            return new ConversationLabelInfo(
                normalized,
                GetUserLabel(game, normalized),
                GetDefaultSummary(game, normalized));
        }

        /// <summary>
        /// Saves or clears (when <paramref name="label"/> is null/whitespace) a user custom label for a conversation.
        /// </summary>
        public static ConversationLabelInfo SetUserLabel(
            MEGame game,
            string conversationName,
            string label,
            string appDataFolder = null)
        {
            int gameNumber = GetGameNumber(game);
            string normalized = NormalizeConversationName(conversationName);
            if (gameNumber == 0 || normalized == null)
            {
                return new ConversationLabelInfo(conversationName ?? string.Empty, null, null);
            }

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
                                  && existingMap.TryGetValue(normalized, out string cur)
                    ? cur
                    : null;

                if (string.IsNullOrEmpty(trimmed))
                {
                    if (existing != null)
                    {
                        existingMap.Remove(normalized);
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
                        map[normalized] = trimmed;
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
                LabelsChanged?.Invoke(game, normalized);
            }

            return GetLabelInfo(game, normalized);
        }

        /// <summary>
        /// Invalidates cached per-package conversation association metadata after package edits.
        /// </summary>
        public static void InvalidatePackage(IMEPackage package)
        {
            if (package != null)
            {
                PackageIndexCache.Remove(package);
            }
        }

        /// <summary>
        /// Resolves the associated BioConversation internal name for an entry across Package Editor,
        /// Dialogue Editor, Sequence Editor, and FaceFX Editor.
        /// Supports BioConversation exports/imports, enclosing conversation Packages, conversation Sequences,
        /// FaceFXAnimSets/FaceFXAssets, StartConversation sequence actions, and SeqVar_Object referencing a BioConversation.
        /// </summary>
        public static bool TryResolveConversationName(IEntry entry, out string conversationName)
        {
            conversationName = null;
            if (entry?.FileRef == null)
            {
                return false;
            }

            MEGame game = entry.Game;
            if (GetGameNumber(game) == 0)
            {
                return false;
            }

            string className = entry.ClassName;
            if (string.Equals(className, "BioConversation", StringComparison.OrdinalIgnoreCase))
            {
                conversationName = entry.ObjectName.Instanced;
                return !string.IsNullOrWhiteSpace(conversationName);
            }

            if (entry is ExportEntry exportEntry)
            {
                if (className is "BioSeqAct_StartConversation" or "SFXSeqAct_StartConversation" or "SeqAct_StartConversation" or "SFXSeqAct_StartAmbientConv")
                {
                    var props = exportEntry.GetProperties();
                    var convProp = props.GetProp<ObjectProperty>("Conv") ?? props.GetProp<ObjectProperty>("m_oConv");
                    if (convProp != null && convProp.Value != 0 && exportEntry.FileRef.TryGetEntry(convProp.Value, out IEntry convEntry))
                    {
                        conversationName = convEntry.ObjectName.Instanced;
                        return !string.IsNullOrWhiteSpace(conversationName);
                    }
                    return false;
                }

                if (className == "SeqVar_Object")
                {
                    var objValue = exportEntry.GetProperty<ObjectProperty>("ObjValue");
                    if (objValue != null && objValue.Value != 0
                        && exportEntry.FileRef.TryGetEntry(objValue.Value, out IEntry target)
                        && string.Equals(target.ClassName, "BioConversation", StringComparison.OrdinalIgnoreCase))
                    {
                        conversationName = target.ObjectName.Instanced;
                        return !string.IsNullOrWhiteSpace(conversationName);
                    }
                    return false;
                }
            }

            var index = GetOrBuildPackageIndex(entry.FileRef);

            if (string.Equals(className, "Package", StringComparison.OrdinalIgnoreCase))
            {
                if (index.ConversationByParentUIndex.TryGetValue(entry.UIndex, out string directConv))
                {
                    conversationName = directConv;
                    return true;
                }

                string pkgName = entry.ObjectName.Instanced;
                if (!string.IsNullOrWhiteSpace(pkgName)
                    && index.PackagesWithConversationAssets.Contains(entry.UIndex)
                    && HasKnownLabelOrLooksLikeConversation(game, pkgName))
                {
                    conversationName = pkgName;
                    return true;
                }

                return false;
            }

            if (className is "Sequence" or "PrefabSequence")
            {
                if (index.ConversationBySequenceUIndex.TryGetValue(entry.UIndex, out string referencedConv))
                {
                    conversationName = referencedConv;
                    return true;
                }

                // Check enclosing package hierarchy for a sibling BioConversation or known conversation name
                for (IEntry parent = entry.Parent; parent != null; parent = parent.Parent)
                {
                    if (index.ConversationByParentUIndex.TryGetValue(parent.UIndex, out string parentConv))
                    {
                        conversationName = parentConv;
                        return true;
                    }

                    string parentName = parent.ObjectName.Instanced;
                    if (!string.IsNullOrWhiteSpace(parentName))
                    {
                        if (HasAnyLabel(game, parentName))
                        {
                            conversationName = parentName;
                            return true;
                        }

                        // ME1/LE1 conversation Node_Data_Sequence packages often end in "_N" while the BioConversation ends in "_dlg"
                        if (parentName.EndsWith("_N", StringComparison.OrdinalIgnoreCase))
                        {
                            string dlgCandidate = parentName[..^2] + "_dlg";
                            if (HasAnyLabel(game, dlgCandidate))
                            {
                                conversationName = dlgCandidate;
                                return true;
                            }
                        }
                    }
                }

                string seqName = entry.ObjectName.Instanced;
                if (!string.IsNullOrWhiteSpace(seqName)
                    && (index.ConversationNamesInPackage.Contains(seqName) || HasAnyLabel(game, seqName)))
                {
                    conversationName = seqName;
                    return true;
                }

                return false;
            }

            if (className is "FaceFXAnimSet" or "FaceFXAsset")
            {
                // 1. Direct parent package with a sibling BioConversation (most common: <conv>.FXA_<conv>_*)
                for (IEntry parent = entry.Parent; parent != null; parent = parent.Parent)
                {
                    if (index.ConversationByParentUIndex.TryGetValue(parent.UIndex, out string parentConv))
                    {
                        conversationName = parentConv;
                        return true;
                    }

                    string parentName = parent.ObjectName.Instanced;
                    if (!string.IsNullOrWhiteSpace(parentName) && HasKnownLabelOrLooksLikeConversation(game, parentName))
                    {
                        conversationName = parentName;
                        return true;
                    }
                }

                // 2. Match FXA_<convName>_<role> pattern against conversations in package or known conversation database
                if (TryExtractConversationNameFromFaceFXName(entry.ObjectName.Instanced, game, index.ConversationNamesInPackage, out string fromName))
                {
                    conversationName = fromName;
                    return true;
                }

                return false;
            }

            return false;
        }

        /// <summary>
        /// Convenience helper: resolves the entry's associated conversation name and returns its display label (or null).
        /// </summary>
        public static string GetDisplayLabelForEntry(IEntry entry)
        {
            return TryResolveConversationName(entry, out string convName)
                ? GetDisplayLabel(entry.Game, convName)
                : null;
        }

        /// <summary>
        /// Formats a rich tooltip showing the internal conversation name, active label, and (if overridden) the default LEX summary.
        /// </summary>
        public static string FormatLabelToolTip(MEGame game, string conversationName)
        {
            ConversationLabelInfo info = GetLabelInfo(game, conversationName);
            if (string.IsNullOrWhiteSpace(info.ConversationName))
            {
                return null;
            }

            if (info.HasUserLabel && info.HasDefaultSummary)
            {
                return $"{info.ConversationName}\nCustom label: {info.UserLabel}\nDefault LEX summary: {info.DefaultSummary}";
            }

            if (info.HasUserLabel)
            {
                return $"{info.ConversationName}\nCustom label: {info.UserLabel}";
            }

            if (info.HasDefaultSummary)
            {
                return $"{info.ConversationName}\n{info.DefaultSummary}";
            }

            return null;
        }

        private static bool HasAnyLabel(MEGame game, string name) =>
            !string.IsNullOrWhiteSpace(GetDisplayLabel(game, name));

        private static bool HasKnownLabelOrLooksLikeConversation(MEGame game, string name)
        {
            if (HasAnyLabel(game, name))
            {
                return true;
            }

            return name.EndsWith("_dlg", StringComparison.OrdinalIgnoreCase)
                   || name.EndsWith("_d", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryExtractConversationNameFromFaceFXName(
            string ffxName,
            MEGame game,
            HashSet<string> packageConversations,
            out string conversationName)
        {
            conversationName = null;
            if (string.IsNullOrWhiteSpace(ffxName))
            {
                return false;
            }

            string candidate = ffxName;
            if (candidate.StartsWith("FXA_", StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate[4..];
            }

            // First check exact prefix match against any BioConversation present in the same package (longest first)
            string bestPkgMatch = null;
            foreach (string conv in packageConversations)
            {
                if (candidate.Equals(conv, StringComparison.OrdinalIgnoreCase)
                    || (candidate.StartsWith(conv, StringComparison.OrdinalIgnoreCase)
                        && candidate.Length > conv.Length
                        && candidate[conv.Length] == '_'))
                {
                    if (bestPkgMatch == null || conv.Length > bestPkgMatch.Length)
                    {
                        bestPkgMatch = conv;
                    }
                }
            }

            if (bestPkgMatch != null)
            {
                conversationName = bestPkgMatch;
                return true;
            }

            // Next trim trailing underscore segments and check against known user/default labels
            string probe = candidate;
            while (true)
            {
                if (HasAnyLabel(game, probe))
                {
                    conversationName = probe;
                    return true;
                }

                int lastUnderscore = probe.LastIndexOf('_');
                if (lastUnderscore <= 0)
                {
                    break;
                }

                probe = probe[..lastUnderscore];
            }

            return false;
        }

        private static PackageConversationIndex GetOrBuildPackageIndex(IMEPackage package)
        {
            return PackageIndexCache.GetValue(package, static pkg => BuildPackageIndex(pkg));
        }

        private static PackageConversationIndex BuildPackageIndex(IMEPackage pkg)
        {
            var index = new PackageConversationIndex();
            var convExports = new List<ExportEntry>();

            foreach (ExportEntry exp in pkg.Exports)
            {
                if (string.Equals(exp.ClassName, "BioConversation", StringComparison.OrdinalIgnoreCase))
                {
                    string name = exp.ObjectName.Instanced;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        index.ConversationNamesInPackage.Add(name);
                        if (exp.idxLink != 0)
                        {
                            index.ConversationByParentUIndex.TryAdd(exp.idxLink, name);
                        }
                        convExports.Add(exp);
                    }
                }
                else if (exp.ClassName is "FaceFXAnimSet" or "FaceFXAsset"
                         || (exp.ClassName == "Sequence" && exp.ObjectName.Name.Equals("Node_Data_Sequence", StringComparison.OrdinalIgnoreCase)))
                {
                    if (exp.idxLink != 0)
                    {
                        index.PackagesWithConversationAssets.Add(exp.idxLink);
                    }
                }
            }

            foreach (ImportEntry imp in pkg.Imports)
            {
                if (string.Equals(imp.ClassName, "BioConversation", StringComparison.OrdinalIgnoreCase))
                {
                    string name = imp.ObjectName.Instanced;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        index.ConversationNamesInPackage.Add(name);
                        if (imp.idxLink != 0)
                        {
                            index.ConversationByParentUIndex.TryAdd(imp.idxLink, name);
                        }
                    }
                }
            }

            // Map BioConversation -> m_oSequence only when the sequence isn't already under the conversation's parent package
            foreach (ExportEntry convExp in convExports)
            {
                try
                {
                    var seqProp = convExp.GetProperty<ObjectProperty>("m_oSequence");
                    if (seqProp != null && seqProp.Value != 0)
                    {
                        index.ConversationBySequenceUIndex.TryAdd(seqProp.Value, convExp.ObjectName.Instanced);
                    }
                }
                catch
                {
                    // Ignore malformed/partial exports
                }
            }

            return index;
        }

        private sealed class PackageConversationIndex
        {
            public HashSet<string> ConversationNamesInPackage { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<int, string> ConversationByParentUIndex { get; } = new();
            public Dictionary<int, string> ConversationBySequenceUIndex { get; } = new();
            public HashSet<int> PackagesWithConversationAssets { get; } = new();
        }

        private static string NormalizeConversationName(string conversationName)
        {
            if (string.IsNullOrWhiteSpace(conversationName))
            {
                return null;
            }

            return conversationName.Trim();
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
                // Ignore transient IO failures so saving a label never crashes an editor.
            }
        }

        private static void EnsureDefaultSummariesLoaded()
        {
            if (_defaultSummariesByGame != null)
            {
                return;
            }

            lock (DefaultLock)
            {
                if (_defaultSummariesByGame != null)
                {
                    return;
                }

                _defaultSummariesByGame = new Dictionary<int, Dictionary<string, string>>();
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
                    // Keep empty dictionary if embedded resource is absent during partial builds.
                }
            }
        }

        private static void PopulateDefaultSummariesFromJsonLocked(string json)
        {
            _defaultSummariesByGame = new Dictionary<int, Dictionary<string, string>>();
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

                var map = new Dictionary<string, string>(entries.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var (convName, summary) in entries)
                {
                    string key = convName?.Trim();
                    string val = summary?.Trim();
                    if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(val))
                    {
                        map[key] = val;
                    }
                }

                _defaultSummariesByGame[gameNumber] = map;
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
                    _defaultSummariesByGame = null;
                }
            }
        }
    }
}
