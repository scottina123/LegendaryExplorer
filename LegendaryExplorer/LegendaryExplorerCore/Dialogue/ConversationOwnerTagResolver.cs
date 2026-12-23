using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorerCore.Dialogue
{
    /// <summary>
    /// Fast, memory-bounded, package-based resolver for BioConversation owner actor tags.
    /// Indexes StartConversation exports once per open package using a weak table (no memory leaks)
    /// and resolves localized/split conversation files via strictly bounded lazy sibling package scans
    /// without requiring an Asset Database scan.
    /// </summary>
    public static class ConversationOwnerTagResolver
    {
        private const int MaxExternalFileCacheEntries = 128;
        private const int MaxSiblingFilesToScan = 8;

        private static readonly HashSet<string> StartConversationClassNames = new(StringComparer.Ordinal)
        {
            "BioSeqAct_StartConversation",
            "SFXSeqAct_StartConversation",
            "SFXSeqAct_StartAmbientConv"
        };

        private static readonly HashSet<string> GenericPackagePrefixes = new(StringComparer.OrdinalIgnoreCase)
        {
            "BioD", "BioA", "BioP", "BioS", "BioH", "BioG", "BioV", "SFX"
        };

        private static readonly HashSet<string> IgnoredConversationTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "dlg", "conv", "bio", "sfx", "loc", "int", "deu", "fra", "ita", "esn", "pol", "rus", "jpn",
            "ambient", "amb", "main", "node", "data", "seq", "sequence"
        };

        private static readonly ConditionalWeakTable<IMEPackage, PackageOwnerIndex> PackageOwnerIndexes = new();
        private static readonly object ExternalCacheLock = new();
        private static readonly Dictionary<string, ExternalFileCacheEntry> ExternalFileCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> ExternalFileCacheOrder = new();

        private static readonly HashSet<string> GenericSequenceNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "Node_Data_Sequence", "Main_Sequence", "Sequence"
        };

        private sealed class ExternalFileCacheEntry
        {
            public DateTime LastWriteTimeUtc { get; init; }
            public Dictionary<string, string> ConvNameToOwner { get; init; }
            public LinkedListNode<string> OrderNode { get; set; }
        }

        private sealed class PackageOwnerIndex
        {
            public readonly object BuildLock = new();
            public readonly object SiblingScanLock = new();
            public volatile bool IsBuilt;
            public volatile bool InterpDataMapBuilt;

            public Dictionary<string, string> ConvNameToOwner = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<int, List<(string ConvName, string OwnerTag)>> SequenceToStartConvs = [];
            public Dictionary<int, string> SequenceUIndexToConvName = [];
            public Dictionary<string, string> SequenceFullPathToConvName = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> SequenceNameToConvName = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<int, string> InterpDataToConvName = [];
            public string SingleBioConversationName;
            public int BioConversationCount;

            // Cached per-sequence property lookups to avoid re-deserializing Sequence exports repeatedly.
            public readonly ConcurrentDictionary<int, string> SequenceObjNames = new();
            public readonly ConcurrentDictionary<int, int> SequenceParentUIndices = new();

            // Lock-free reads from UI thread; empty string represents a negative cache entry.
            public readonly ConcurrentDictionary<string, string> ResolvedConvOwners = new(StringComparer.OrdinalIgnoreCase);
            public readonly ConcurrentDictionary<int, string> ResolvedExportOwners = new();
        }

        /// <summary>
        /// Builds the lightweight in-package StartConversation index for <paramref name="pcc"/> without opening sibling files.
        /// </summary>
        public static void WarmPackageIndex(IMEPackage pcc)
        {
            if (pcc == null)
                return;

            try
            {
                GetOrBuildPackageIndex(pcc);
            }
            catch
            {
                // Best-effort warm-up
            }
        }

        /// <summary>
        /// Invalidates cached owner tag data for <paramref name="pcc"/> (e.g. after package edits or reload).
        /// </summary>
        public static void InvalidatePackage(IMEPackage pcc)
        {
            if (pcc == null)
                return;

            PackageOwnerIndexes.Remove(pcc);

            string filePath = pcc.FilePath;
            if (!string.IsNullOrEmpty(filePath))
            {
                RemoveFromExternalCache(filePath);
            }
        }

        /// <summary>
        /// Clears the bounded external sibling-file cache (intended for tests or manual cache resets).
        /// </summary>
        public static void ClearExternalFileCache()
        {
            lock (ExternalCacheLock)
            {
                ExternalFileCache.Clear();
                ExternalFileCacheOrder.Clear();
            }
        }

        /// <summary>
        /// Resolves the owner tag from a StartConversation sequence action by examining its Owner variable link.
        /// </summary>
        public static string ResolveOwnerFromStartConv(ExportEntry startConvNode)
        {
            if (startConvNode?.FileRef == null)
                return null;

            return ResolveOwnerFromStartConvCore(startConvNode, props: null, lazyPcc: null);
        }

        /// <summary>
        /// Attempts to get the owner tag for a conversation in <paramref name="pcc"/>.
        /// When <paramref name="allowSiblingFileScan"/> is false, performs ZERO disk I/O (only checks the open
        /// package index and already-cached sibling scan results). Returns true if the result is definitive
        /// (found or already known to be absent), or false if a background sibling scan has not run yet.
        /// </summary>
        public static bool TryGetOwnerTagForConversation(
            IMEPackage pcc,
            string conversationName,
            bool allowSiblingFileScan,
            out string ownerTag)
        {
            ownerTag = null;
            if (pcc == null || string.IsNullOrWhiteSpace(conversationName))
            {
                return true;
            }

            try
            {
                var index = GetOrBuildPackageIndex(pcc);

                // 1. In-package StartConversation index (O(1), zero disk I/O)
                if (index.ConvNameToOwner.TryGetValue(conversationName, out var inPkgOwner)
                    && !string.IsNullOrWhiteSpace(inPkgOwner))
                {
                    ownerTag = inPkgOwner;
                    return true;
                }

                // 2. Previously resolved (or negative-cached) sibling lookup result (lock-free, zero disk I/O)
                if (index.ResolvedConvOwners.TryGetValue(conversationName, out var cachedOwner))
                {
                    ownerTag = string.IsNullOrEmpty(cachedOwner) ? null : cachedOwner;
                    return true;
                }

                // 3. No file path on disk -> cannot scan sibling files
                if (string.IsNullOrWhiteSpace(pcc.FilePath))
                {
                    return true;
                }

                if (!allowSiblingFileScan)
                {
                    return false;
                }

                // 4. Bounded lazy sibling-file scan (serialized per open package, never blocks UI-thread cache reads)
                lock (index.SiblingScanLock)
                {
                    if (index.ResolvedConvOwners.TryGetValue(conversationName, out cachedOwner))
                    {
                        ownerTag = string.IsNullOrEmpty(cachedOwner) ? null : cachedOwner;
                        return true;
                    }

                    string siblingOwner = ResolveConversationOwnerFromSiblingFiles(pcc, conversationName, index);
                    index.ResolvedConvOwners[conversationName] = siblingOwner ?? string.Empty;
                    ownerTag = siblingOwner;
                    return true;
                }
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// Attempts to get the owner tag for any export (a BioConversation, or an InterpTrack/InterpGroup/InterpData/Sequence
        /// export inside a conversation). When <paramref name="allowSiblingFileScan"/> is false, performs ZERO disk I/O.
        /// </summary>
        public static bool TryGetOwnerTagForExport(
            ExportEntry export,
            bool allowSiblingFileScan,
            out string ownerTag)
        {
            ownerTag = null;
            if (export?.FileRef == null)
            {
                return true;
            }

            IMEPackage pcc = export.FileRef;
            if (export.ClassName == "BioConversation")
            {
                return TryGetOwnerTagForConversation(pcc, export.ObjectName.Instanced, allowSiblingFileScan, out ownerTag);
            }

            try
            {
                var index = GetOrBuildPackageIndex(pcc);

                if (index.ResolvedExportOwners.TryGetValue(export.UIndex, out var cachedOwner))
                {
                    ownerTag = string.IsNullOrEmpty(cachedOwner) ? null : cachedOwner;
                    return true;
                }

                // Walk up the parent chain (pure metadata idxLink traversal, zero property reads).
                int interpDataUIndex = 0;
                List<ExportEntry> ancestorSequences = null;
                ExportEntry current = export;
                int guard = 0;
                while (current != null && guard++ < 64)
                {
                    if (interpDataUIndex == 0 && current.ClassName == "InterpData")
                    {
                        interpDataUIndex = current.UIndex;
                    }

                    if (current.ClassName == "Sequence" || current.IsA("Sequence"))
                    {
                        ancestorSequences ??= [];
                        ancestorSequences.Add(current);
                    }

                    if (current.idxLink > 0 && pcc.IsUExport(current.idxLink))
                    {
                        current = pcc.GetUExport(current.idxLink);
                    }
                    else
                    {
                        break;
                    }
                }

                // Determine conversation name via package index.
                string conversationName = null;
                if (interpDataUIndex > 0)
                {
                    EnsureInterpDataMapBuilt(pcc, index);
                    index.InterpDataToConvName.TryGetValue(interpDataUIndex, out conversationName);
                }

                if (string.IsNullOrEmpty(conversationName) && ancestorSequences != null)
                {
                    foreach (var seq in ancestorSequences)
                    {
                        if (TryMatchSequenceConversation(index, seq, out conversationName))
                        {
                            break;
                        }

                        // Check ObjName on MatineeSequence (often matches the conversation name even when BioConversation is an import).
                        if (index.ConvNameToOwner.Count > 0)
                        {
                            string objName = GetCachedSequenceObjName(index, seq);
                            if (!string.IsNullOrWhiteSpace(objName) && index.ConvNameToOwner.ContainsKey(objName))
                            {
                                conversationName = objName;
                                break;
                            }
                        }
                    }
                }

                // Check sequence-local StartConversation nodes (this sequence and its parent sequence).
                if (ancestorSequences != null && index.SequenceToStartConvs.Count > 0)
                {
                    foreach (var seq in ancestorSequences)
                    {
                        if (TryResolveFromSequenceStartConvs(pcc, index, seq, conversationName, out var seqOwner))
                        {
                            index.ResolvedExportOwners[export.UIndex] = seqOwner;
                            ownerTag = seqOwner;
                            return true;
                        }
                    }
                }

                // If we still don't have a conversation name, use the sole BioConversation in the package if unambiguous.
                if (string.IsNullOrEmpty(conversationName) && index.BioConversationCount == 1)
                {
                    conversationName = index.SingleBioConversationName;
                }

                if (string.IsNullOrEmpty(conversationName))
                {
                    // Cannot determine which conversation this export belongs to; do not blindly match an arbitrary conversation.
                    index.ResolvedExportOwners[export.UIndex] = string.Empty;
                    return true;
                }

                if (!TryGetOwnerTagForConversation(pcc, conversationName, allowSiblingFileScan, out var convOwner))
                {
                    return false;
                }

                index.ResolvedExportOwners[export.UIndex] = convOwner ?? string.Empty;
                ownerTag = convOwner;
                return true;
            }
            catch
            {
                return true;
            }
        }

        private static bool TryMatchSequenceConversation(PackageOwnerIndex index, ExportEntry seq, out string conversationName)
        {
            if (index.SequenceUIndexToConvName.TryGetValue(seq.UIndex, out conversationName))
                return true;

            if (index.SequenceFullPathToConvName.TryGetValue(seq.InstancedFullPath, out conversationName))
                return true;

            if (index.SequenceNameToConvName.TryGetValue(seq.ObjectName.Instanced, out conversationName)
                && !string.IsNullOrEmpty(conversationName))
            {
                return true;
            }

            conversationName = null;
            return false;
        }

        private static string GetCachedSequenceObjName(PackageOwnerIndex index, ExportEntry seq)
        {
            return index.SequenceObjNames.GetOrAdd(seq.UIndex, _ => seq.GetProperty<StrProperty>("ObjName")?.Value ?? string.Empty);
        }

        private static int GetCachedSequenceParentUIndex(PackageOwnerIndex index, ExportEntry seq)
        {
            return index.SequenceParentUIndices.GetOrAdd(seq.UIndex, _ => seq.GetProperty<ObjectProperty>("ParentSequence")?.Value ?? 0);
        }

        private static bool TryResolveFromSequenceStartConvs(
            IMEPackage pcc,
            PackageOwnerIndex index,
            ExportEntry sequence,
            string conversationName,
            out string ownerTag)
        {
            if (index.SequenceToStartConvs.Count == 0)
            {
                ownerTag = null;
                return false;
            }

            if (TryMatchSequenceStartConvList(index, sequence.UIndex, conversationName, out ownerTag))
                return true;

            int parentSeqUIndex = GetCachedSequenceParentUIndex(index, sequence);
            if (parentSeqUIndex > 0 && pcc.IsUExport(parentSeqUIndex))
            {
                if (TryMatchSequenceStartConvList(index, parentSeqUIndex, conversationName, out ownerTag))
                    return true;
            }

            ownerTag = null;
            return false;
        }

        private static bool TryMatchSequenceStartConvList(
            PackageOwnerIndex index,
            int sequenceUIndex,
            string conversationName,
            out string ownerTag)
        {
            if (index.SequenceToStartConvs.TryGetValue(sequenceUIndex, out var entries) && entries.Count > 0)
            {
                if (!string.IsNullOrEmpty(conversationName))
                {
                    foreach (var (convName, tag) in entries)
                    {
                        if (!string.IsNullOrEmpty(tag)
                            && string.Equals(convName, conversationName, StringComparison.OrdinalIgnoreCase))
                        {
                            ownerTag = tag;
                            return true;
                        }
                    }
                }
                else
                {
                    // Unambiguous single StartConversation (or all share the same owner tag) in this sequence.
                    string uniqueTag = null;
                    bool ambiguous = false;
                    foreach (var (_, tag) in entries)
                    {
                        if (string.IsNullOrEmpty(tag))
                            continue;

                        if (uniqueTag == null)
                        {
                            uniqueTag = tag;
                        }
                        else if (!string.Equals(uniqueTag, tag, StringComparison.OrdinalIgnoreCase))
                        {
                            ambiguous = true;
                            break;
                        }
                    }

                    if (!ambiguous && !string.IsNullOrEmpty(uniqueTag))
                    {
                        ownerTag = uniqueTag;
                        return true;
                    }
                }
            }

            ownerTag = null;
            return false;
        }

        private static PackageOwnerIndex GetOrBuildPackageIndex(IMEPackage pcc)
        {
            var index = PackageOwnerIndexes.GetOrCreateValue(pcc);
            if (index.IsBuilt)
                return index;

            lock (index.BuildLock)
            {
                if (index.IsBuilt)
                    return index;

                string matineeSeqPropName = pcc.Game.IsGame1() ? "m_pEvtSystemSeq" : "MatineeSequence";

                var convNameToOwner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var sequenceToStartConvs = new Dictionary<int, List<(string ConvName, string OwnerTag)>>();
                var sequenceUIndexToConvName = new Dictionary<int, string>();
                var sequenceFullPathToConvName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var sequenceNameToConvName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                string singleBioConversationName = null;
                int bioConversationCount = 0;

                var exports = pcc.Exports;
                int exportCount = exports.Count;
                for (int i = 0; i < exportCount; i++)
                {
                    ExportEntry exp;
                    try
                    {
                        if (i >= exports.Count)
                            break;
                        exp = exports[i];
                    }
                    catch
                    {
                        break;
                    }

                    if (exp == null || exp.IsDefaultObject)
                        continue;

                    string className = exp.ClassName;
                    if (StartConversationClassNames.Contains(className))
                    {
                        try
                        {
                            var props = exp.GetProperties();
                            var convProp = props.GetProp<ObjectProperty>("Conv");
                            if (convProp == null || convProp.Value == 0)
                                continue;

                            var convEntry = pcc.GetEntry(convProp.Value);
                            string convName = convEntry?.ObjectName.Instanced;
                            if (string.IsNullOrWhiteSpace(convName))
                                continue;

                            string ownerTag = ResolveOwnerFromStartConvCore(exp, props, lazyPcc: null);
                            if (string.IsNullOrWhiteSpace(ownerTag))
                                continue;

                            convNameToOwner.TryAdd(convName, ownerTag);

                            int parentSeqUIndex = exp.idxLink;
                            if (parentSeqUIndex <= 0)
                            {
                                parentSeqUIndex = props.GetProp<ObjectProperty>("ParentSequence")?.Value ?? 0;
                            }

                            if (parentSeqUIndex > 0)
                            {
                                if (!sequenceToStartConvs.TryGetValue(parentSeqUIndex, out var list))
                                {
                                    list = [];
                                    sequenceToStartConvs[parentSeqUIndex] = list;
                                }

                                list.Add((convName, ownerTag));
                            }
                        }
                        catch
                        {
                            // Skip malformed exports
                        }
                    }
                    else if (className == "BioConversation")
                    {
                        string convName = exp.ObjectName.Instanced;
                        bioConversationCount++;
                        singleBioConversationName = bioConversationCount == 1 ? convName : null;

                        try
                        {
                            var seqProp = exp.GetProperty<ObjectProperty>(matineeSeqPropName);
                            if (seqProp != null && seqProp.Value != 0)
                            {
                                var seqEntry = pcc.GetEntry(seqProp.Value);
                                if (seqEntry is ExportEntry seqExport)
                                {
                                    sequenceUIndexToConvName.TryAdd(seqExport.UIndex, convName);
                                }

                                if (seqEntry != null)
                                {
                                    string seqFullPath = seqEntry.InstancedFullPath;
                                    if (!string.IsNullOrWhiteSpace(seqFullPath))
                                    {
                                        sequenceFullPathToConvName.TryAdd(seqFullPath, convName);
                                    }

                                    string seqShortName = seqEntry.ObjectName.Instanced;
                                    if (!string.IsNullOrWhiteSpace(seqShortName) && !GenericSequenceNames.Contains(seqShortName))
                                    {
                                        if (sequenceNameToConvName.TryGetValue(seqShortName, out string existingConv))
                                        {
                                            if (!string.Equals(existingConv, convName, StringComparison.OrdinalIgnoreCase))
                                            {
                                                // Ambiguous short name shared by multiple conversations -> invalidate
                                                sequenceNameToConvName[seqShortName] = string.Empty;
                                            }
                                        }
                                        else
                                        {
                                            sequenceNameToConvName[seqShortName] = convName;
                                        }
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // Skip malformed exports
                        }
                    }
                }

                index.ConvNameToOwner = convNameToOwner;
                index.SequenceToStartConvs = sequenceToStartConvs;
                index.SequenceUIndexToConvName = sequenceUIndexToConvName;
                index.SequenceFullPathToConvName = sequenceFullPathToConvName;
                index.SequenceNameToConvName = sequenceNameToConvName;
                index.BioConversationCount = bioConversationCount;
                index.SingleBioConversationName = singleBioConversationName;
                index.IsBuilt = true;
                return index;
            }
        }

        private static void EnsureInterpDataMapBuilt(IMEPackage pcc, PackageOwnerIndex index)
        {
            if (index.InterpDataMapBuilt)
                return;

            lock (index.BuildLock)
            {
                if (index.InterpDataMapBuilt)
                    return;

                var interpDataToConvName = new Dictionary<int, string>();
                var exports = pcc.Exports;
                int exportCount = exports.Count;
                for (int i = 0; i < exportCount; i++)
                {
                    ExportEntry exp;
                    try
                    {
                        if (i >= exports.Count)
                            break;
                        exp = exports[i];
                    }
                    catch
                    {
                        break;
                    }

                    if (exp == null || exp.IsDefaultObject || exp.ClassName != "SeqAct_Interp")
                        continue;

                    if (exp.idxLink <= 0 || !pcc.IsUExport(exp.idxLink))
                        continue;

                    string convName = null;
                    ExportEntry seqCursor = pcc.GetUExport(exp.idxLink);
                    int seqGuard = 0;
                    while (seqCursor != null && seqGuard++ < 32)
                    {
                        if (seqCursor.ClassName == "Sequence" || seqCursor.IsA("Sequence"))
                        {
                            if (TryMatchSequenceConversation(index, seqCursor, out convName))
                            {
                                break;
                            }
                        }

                        if (seqCursor.idxLink > 0 && pcc.IsUExport(seqCursor.idxLink))
                            seqCursor = pcc.GetUExport(seqCursor.idxLink);
                        else
                            break;
                    }

                    if (string.IsNullOrEmpty(convName))
                        continue;

                    try
                    {
                        var varLinks = exp.GetProperty<ArrayProperty<StructProperty>>("VariableLinks");
                        if (varLinks == null)
                            continue;

                        foreach (var varLink in varLinks)
                        {
                            if (varLink.GetProp<StrProperty>("LinkDesc")?.Value != "Data")
                                continue;

                            var linkedVars = varLink.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                            if (linkedVars == null)
                                continue;

                            foreach (var lv in linkedVars)
                            {
                                if (lv.Value > 0)
                                {
                                    interpDataToConvName.TryAdd(lv.Value, convName);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Skip malformed exports
                    }
                }

                index.InterpDataToConvName = interpDataToConvName;
                index.InterpDataMapBuilt = true;
            }
        }

        private static string ResolveConversationOwnerFromSiblingFiles(
            IMEPackage pcc,
            string conversationName,
            PackageOwnerIndex index)
        {
            var candidates = GetCandidateSiblingFiles(pcc.FilePath, pcc.Game, conversationName);
            foreach (var candidatePath in candidates)
            {
                var convMap = GetOrScanExternalPackageOwners(candidatePath, pcc.Game);
                if (convMap == null || convMap.Count == 0)
                    continue;

                // Populate all discovered conversations from this sibling into the open package's cache
                // so a multi-conversation _LOC_ file only touches disk once.
                foreach (var (discoveredConv, discoveredOwner) in convMap)
                {
                    if (!string.IsNullOrWhiteSpace(discoveredOwner))
                    {
                        index.ResolvedConvOwners.AddOrUpdate(
                            discoveredConv,
                            discoveredOwner,
                            (_, existing) => string.IsNullOrEmpty(existing) ? discoveredOwner : existing);
                    }
                }

                if (convMap.TryGetValue(conversationName, out var matchedOwner)
                    && !string.IsNullOrWhiteSpace(matchedOwner))
                {
                    return matchedOwner;
                }
            }

            return null;
        }

        /// <summary>
        /// Computes a strictly bounded, prioritized list of likely sibling package paths that may hold
        /// the StartConversation action for a conversation in <paramref name="currentFilePath"/>.
        /// </summary>
        internal static List<string> GetCandidateSiblingFiles(string currentFilePath, MEGame game, string conversationName)
        {
            var results = new List<string>(MaxSiblingFilesToScan);
            if (string.IsNullOrWhiteSpace(currentFilePath))
                return results;

            string currentFullPath = NormalizePathForCache(currentFilePath);
            string ext = Path.GetExtension(currentFilePath);
            string[] candidateExtensions = game == MEGame.ME1
                ? new[] { ".sfm", ".upk", ".u" }
                : new[] { ext };
            string dir = Path.GetDirectoryName(currentFilePath);
            string currentNoExt = Path.GetFileNameWithoutExtension(currentFilePath);
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { currentFullPath };

            IReadOnlyDictionary<string, string> gameFiles = null;
            try
            {
                gameFiles = MELoadedFiles.GetFilesLoadedInGame(game, forceUseCached: true);
            }
            catch
            {
                // Game directory might not be configured (e.g. unit tests or standalone packages).
            }

            void TryAddPath(string path)
            {
                if (results.Count >= MaxSiblingFilesToScan || string.IsNullOrWhiteSpace(path))
                    return;

                string normalized = NormalizePathForCache(path);
                if (seenPaths.Add(normalized) && File.Exists(normalized))
                {
                    results.Add(normalized);
                }
            }

            void TryAddByFileName(string fileName)
            {
                if (results.Count >= MaxSiblingFilesToScan || string.IsNullOrWhiteSpace(fileName))
                    return;

                if (!string.IsNullOrEmpty(dir))
                {
                    TryAddPath(Path.Combine(dir, fileName));
                }

                if (gameFiles != null && TryGetGameFilePath(gameFiles, fileName, out var mountedPath))
                {
                    TryAddPath(mountedPath);
                }
            }

            void TryAddByBaseName(string baseName)
            {
                foreach (string candExt in candidateExtensions)
                {
                    TryAddByFileName(baseName + candExt);
                }
            }

            // Priority 1: Exact _LOC_<LANG> base file (e.g. BioD_Nor_203b_LOC_INT.pcc -> BioD_Nor_203b.pcc)
            string baseNoExt = currentNoExt;
            int locIdx = currentNoExt.LastIndexOf("_LOC_", StringComparison.OrdinalIgnoreCase);
            if (locIdx > 0)
            {
                baseNoExt = currentNoExt[..locIdx];
                TryAddByBaseName(baseNoExt);
            }

            // Priority 2: Voice/dialogue split variants (_v_ -> _d_ or stripped)
            int voiceMarkerIdx = baseNoExt.IndexOf("_v_", StringComparison.OrdinalIgnoreCase);
            if (voiceMarkerIdx > 0)
            {
                string dVariant = string.Concat(baseNoExt.AsSpan(0, voiceMarkerIdx), "_d_", baseNoExt.AsSpan(voiceMarkerIdx + 3));
                string strippedVariant = string.Concat(baseNoExt.AsSpan(0, voiceMarkerIdx), "_", baseNoExt.AsSpan(voiceMarkerIdx + 3));
                string prefixVariant = baseNoExt[..voiceMarkerIdx];
                TryAddByBaseName(dVariant);
                TryAddByBaseName(strippedVariant);
                TryAddByBaseName(prefixVariant);
            }

            if (results.Count >= MaxSiblingFilesToScan)
                return results;

            // Priority 3: Narrow same-level sibling files (strictly matching >= 3 underscore segments or exact sub-level prefix,
            // never matching generic prefixes like "BioD_").
            string[] baseSegments = baseNoExt.Split('_', StringSplitOptions.RemoveEmptyEntries);
            HashSet<string> convTokens = ExtractMeaningfulTokens(conversationName);
            var scoredCandidates = new List<(string Path, int Score, int LengthDiff)>();

            void ConsiderCandidate(string candidatePath, string candidateNoExt)
            {
                if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(candidateNoExt))
                    return;

                if (IsRelatedSiblingFileName(baseNoExt, baseSegments, candidateNoExt, convTokens, out int score))
                {
                    string normalized = NormalizePathForCache(candidatePath);
                    if (!seenPaths.Contains(normalized))
                    {
                        scoredCandidates.Add((normalized, score, Math.Abs(candidateNoExt.Length - baseNoExt.Length)));
                    }
                }
            }

            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                try
                {
                    foreach (string candExt in candidateExtensions)
                    {
                        foreach (string localFile in Directory.EnumerateFiles(dir, "*" + candExt))
                        {
                            ConsiderCandidate(localFile, Path.GetFileNameWithoutExtension(localFile));
                        }
                    }
                }
                catch
                {
                    // Directory access may fail
                }
            }

            if (gameFiles != null)
            {
                foreach (var (gameFileName, gameFilePath) in gameFiles)
                {
                    string gfExt = Path.GetExtension(gameFileName);
                    bool extMatches = false;
                    foreach (string candExt in candidateExtensions)
                    {
                        if (string.Equals(gfExt, candExt, StringComparison.OrdinalIgnoreCase))
                        {
                            extMatches = true;
                            break;
                        }
                    }
                    if (!extMatches)
                        continue;

                    ConsiderCandidate(gameFilePath, Path.GetFileNameWithoutExtension(gameFileName));
                }
            }

            foreach (var candidate in scoredCandidates
                         .OrderByDescending(c => c.Score)
                         .ThenBy(c => c.LengthDiff))
            {
                if (results.Count >= MaxSiblingFilesToScan)
                    break;

                TryAddPath(candidate.Path);
            }

            return results;
        }

        internal static bool IsRelatedSiblingFileName(
            string baseNoExt,
            string[] baseSegments,
            string candidateNoExt,
            HashSet<string> convTokens,
            out int score)
        {
            score = 0;
            if (baseSegments.Length < 2)
                return false;

            // Localized packages do not hold the base level's StartConversation sequence when searching from another file.
            if (candidateNoExt.Contains("_LOC_", StringComparison.OrdinalIgnoreCase))
                return false;

            string[] candSegments = candidateNoExt.Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (candSegments.Length < 2)
                return false;

            // Skip known non-dialogue package prefixes.
            if (candSegments[0].Equals("BioH", StringComparison.OrdinalIgnoreCase)
                || candSegments[0].Equals("BioG", StringComparison.OrdinalIgnoreCase)
                || candSegments[0].Equals("BioV", StringComparison.OrdinalIgnoreCase)
                || candSegments[0].Equals("Startup", StringComparison.OrdinalIgnoreCase)
                || candidateNoExt.StartsWith("SFXWeapon", StringComparison.OrdinalIgnoreCase)
                || candidateNoExt.StartsWith("SFXCharacterClass", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int matchingSegments = 0;
            int minSegments = Math.Min(baseSegments.Length, candSegments.Length);
            while (matchingSegments < minSegments
                   && string.Equals(baseSegments[matchingSegments], candSegments[matchingSegments], StringComparison.OrdinalIgnoreCase))
            {
                matchingSegments++;
            }

            // Never match on 0 or 1 segment (e.g. "BioD_" alone would match hundreds of unrelated level files!).
            if (matchingSegments < 2)
                return false;

            // If segment 0 is a generic package prefix (BioD, BioA, BioP, BioS, SFX), require at least 3 matching segments
            // (prefix + area + sub-area), OR an exact full-prefix match against a 2-segment parent/child level name,
            // OR a conversation-name token match within the same area (matchingSegments == 2).
            bool startsWithGenericPrefix = GenericPackagePrefixes.Contains(baseSegments[0]);
            bool hasConvTokenMatch = false;
            if (convTokens is { Count: > 0 })
            {
                for (int i = matchingSegments; i < candSegments.Length; i++)
                {
                    if (convTokens.Contains(candSegments[i]))
                    {
                        hasConvTokenMatch = true;
                        break;
                    }
                }
            }

            if (startsWithGenericPrefix && matchingSegments == 2)
            {
                bool isParentOrExactPrefix = candSegments.Length == 2 || baseSegments.Length == 2;
                if (!isParentOrExactPrefix && !hasConvTokenMatch)
                    return false;
            }

            score = matchingSegments * 100 + (hasConvTokenMatch ? 50 : 0);
            if (string.Equals(candidateNoExt, baseNoExt, StringComparison.OrdinalIgnoreCase))
            {
                score += 200;
            }

            return true;
        }

        private static HashSet<string> ExtractMeaningfulTokens(string conversationName)
        {
            if (string.IsNullOrWhiteSpace(conversationName))
                return null;

            HashSet<string> tokens = null;
            foreach (string part in conversationName.Split('_', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length < 3 || IgnoredConversationTokens.Contains(part))
                    continue;

                tokens ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                tokens.Add(part);
            }

            return tokens;
        }

        private static Dictionary<string, string> GetOrScanExternalPackageOwners(string fullPath, MEGame expectedGame)
        {
            string normalized = NormalizePathForCache(fullPath);
            DateTime writeTimeUtc;
            try
            {
                writeTimeUtc = File.GetLastWriteTimeUtc(normalized);
            }
            catch
            {
                return null;
            }

            lock (ExternalCacheLock)
            {
                if (ExternalFileCache.TryGetValue(normalized, out var cached)
                    && cached.LastWriteTimeUtc == writeTimeUtc)
                {
                    // Touch LRU
                    if (cached.OrderNode != null)
                    {
                        ExternalFileCacheOrder.Remove(cached.OrderNode);
                        ExternalFileCacheOrder.AddFirst(cached.OrderNode);
                    }

                    return cached.ConvNameToOwner;
                }
            }

            var scanned = ScanExternalPackageForStartConversations(normalized, expectedGame);
            if (scanned == null)
                return null;

            lock (ExternalCacheLock)
            {
                if (ExternalFileCache.TryGetValue(normalized, out var existing))
                {
                    if (existing.LastWriteTimeUtc > writeTimeUtc)
                    {
                        return existing.ConvNameToOwner;
                    }

                    if (existing.OrderNode != null)
                    {
                        ExternalFileCacheOrder.Remove(existing.OrderNode);
                    }
                }

                var node = ExternalFileCacheOrder.AddFirst(normalized);
                ExternalFileCache[normalized] = new ExternalFileCacheEntry
                {
                    LastWriteTimeUtc = writeTimeUtc,
                    ConvNameToOwner = scanned,
                    OrderNode = node
                };

                while (ExternalFileCache.Count > MaxExternalFileCacheEntries && ExternalFileCacheOrder.Last != null)
                {
                    string oldestKey = ExternalFileCacheOrder.Last.Value;
                    ExternalFileCacheOrder.RemoveLast();
                    ExternalFileCache.Remove(oldestKey);
                }
            }

            return scanned;
        }

        private static Dictionary<string, string> ScanExternalPackageForStartConversations(string fullPath, MEGame expectedGame)
        {
            try
            {
                using var fs = new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 65536,
                    FileOptions.SequentialScan);

                using IMEPackage pcc = MEPackageHandler.UnsafeLazyLoadForScan(fs, fullPath);
                if (pcc == null || pcc.Game != expectedGame)
                    return null;

                // Fast NameTable check without allocating nameLookupTable (preserves ReadOnlyScan fast path):
                // if none of the StartConversation classes exist in this package, skip reading any export data bytes.
                bool hasStartConvName = false;
                var names = pcc.Names;
                for (int i = 0; i < names.Count; i++)
                {
                    if (StartConversationClassNames.Contains(names[i]))
                    {
                        hasStartConvName = true;
                        break;
                    }
                }
                if (!hasStartConvName)
                {
                    return [];
                }

                ILazyLoadPackage lazyPcc = pcc as ILazyLoadPackage;
                var convNameToOwner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (var exp in pcc.Exports)
                {
                    if (exp.IsDefaultObject || !StartConversationClassNames.Contains(exp.ClassName))
                        continue;

                    try
                    {
                        lazyPcc?.LoadExport(exp, loadParents: false);

                        var props = exp.GetProperties();
                        var convProp = props.GetProp<ObjectProperty>("Conv");
                        if (convProp == null || convProp.Value == 0)
                            continue;

                        var convEntry = pcc.GetEntry(convProp.Value);
                        string convName = convEntry?.ObjectName.Instanced;
                        if (string.IsNullOrWhiteSpace(convName) || convNameToOwner.ContainsKey(convName))
                            continue;

                        string ownerTag = ResolveOwnerFromStartConvCore(exp, props, lazyPcc);
                        if (!string.IsNullOrWhiteSpace(ownerTag))
                        {
                            convNameToOwner[convName] = ownerTag;
                        }
                    }
                    catch
                    {
                        // Skip malformed export
                    }
                }

                return convNameToOwner;
            }
            catch
            {
                return null;
            }
        }

        private static string ResolveOwnerFromStartConvCore(ExportEntry startConvNode, PropertyCollection props, ILazyLoadPackage lazyPcc)
        {
            int ownerObjIdx = GetFirstLinkedVariableIndex(props ?? startConvNode.GetProperties(), "Owner");
            return ResolveTagFromVariableExport(startConvNode.FileRef, ownerObjIdx, lazyPcc);
        }

        private static int GetFirstLinkedVariableIndex(PropertyCollection props, params string[] linkDescriptions)
        {
            var links = props?.GetProp<ArrayProperty<StructProperty>>("VariableLinks");
            if (links == null)
                return 0;

            foreach (var linkDescription in linkDescriptions)
            {
                foreach (var link in links)
                {
                    var desc = link.GetProp<StrProperty>("LinkDesc");
                    if (!string.Equals(desc?.Value, linkDescription, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var linkedVars = link.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                    if (linkedVars is { Count: > 0 })
                    {
                        return linkedVars[0].Value;
                    }
                }
            }

            return 0;
        }

        private static string ResolveTagFromVariableExport(IMEPackage pcc, int ownerObjIdx, ILazyLoadPackage lazyPcc)
        {
            if (pcc == null || ownerObjIdx <= 0 || !pcc.IsUExport(ownerObjIdx))
                return null;

            ExportEntry ownerVar = pcc.GetUExport(ownerObjIdx);
            lazyPcc?.LoadExport(ownerVar, loadParents: false);

            switch (ownerVar.ClassName)
            {
                case "SeqVar_Object":
                {
                    var objValue = ownerVar.GetProperty<ObjectProperty>("ObjValue");
                    if (objValue != null && objValue.Value > 0 && pcc.IsUExport(objValue.Value))
                    {
                        var actor = pcc.GetUExport(objValue.Value);
                        lazyPcc?.LoadExport(actor, loadParents: false);

                        var tag = actor.GetProperty<NameProperty>("Tag");
                        if (tag != null && !string.IsNullOrWhiteSpace(tag.Value.Instanced)
                            && !string.Equals(tag.Value.Name, "None", StringComparison.OrdinalIgnoreCase))
                        {
                            return tag.Value.Instanced;
                        }

                        if (actor.HasArchetype && actor.Archetype is ExportEntry archetype)
                        {
                            if (lazyPcc != null && ReferenceEquals(archetype.FileRef, pcc))
                            {
                                lazyPcc.LoadExport(archetype, loadParents: false);
                            }

                            var archTag = archetype.GetProperty<NameProperty>("Tag");
                            if (archTag != null && !string.IsNullOrWhiteSpace(archTag.Value.Instanced)
                                && !string.Equals(archTag.Value.Name, "None", StringComparison.OrdinalIgnoreCase))
                            {
                                return archTag.Value.Instanced;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(actor.ObjectName.Instanced))
                        {
                            return actor.ObjectName.Instanced;
                        }
                    }
                    break;
                }
                case "BioSeqVar_ObjectFindByTag":
                {
                    var tagProp = ownerVar.GetProperty<Property>("m_sObjectTagToFind");
                    string tagValue = tagProp switch
                    {
                        NameProperty np => np.Value.Instanced,
                        StrProperty sp => sp.Value,
                        _ => null
                    };
                    if (!string.IsNullOrWhiteSpace(tagValue)
                        && !string.Equals(tagValue, "None", StringComparison.OrdinalIgnoreCase))
                    {
                        return tagValue;
                    }
                    break;
                }
                case "SeqVar_Player":
                    return "Player";
                case "SeqVar_Named":
                {
                    var findVarName = ownerVar.GetProperty<NameProperty>("FindVarName")?.Value.Instanced;
                    if (!string.IsNullOrWhiteSpace(findVarName)
                        && !string.Equals(findVarName, "None", StringComparison.OrdinalIgnoreCase))
                    {
                        return findVarName;
                    }
                    break;
                }
            }

            return null;
        }

        private static bool TryGetGameFilePath(IReadOnlyDictionary<string, string> gameFiles, string fileName, out string filePath)
        {
            if (gameFiles.TryGetValue(fileName, out filePath))
                return true;

            if (gameFiles is CaseInsensitiveDictionary<string>)
                return false;

            foreach (var kvp in gameFiles)
            {
                if (string.Equals(kvp.Key, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    filePath = kvp.Value;
                    return true;
                }
            }

            filePath = null;
            return false;
        }

        private static void RemoveFromExternalCache(string filePath)
        {
            string normalized = NormalizePathForCache(filePath);
            lock (ExternalCacheLock)
            {
                if (ExternalFileCache.Remove(normalized, out var entry) && entry.OrderNode != null)
                {
                    ExternalFileCacheOrder.Remove(entry.OrderNode);
                }
            }
        }

        private static string NormalizePathForCache(string filePath)
        {
            try
            {
                return Path.GetFullPath(filePath);
            }
            catch
            {
                return filePath;
            }
        }
    }
}
