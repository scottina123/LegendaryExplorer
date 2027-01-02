using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.Sequence_Editor;

internal readonly record struct DialogueNavigationTarget(
    ExportEntry ConversationExport,
    ImportEntry ConversationImport,
    string ExternalPackageFilePath,
    int ExternalConversationUIndex,
    int? NodeExportId)
{
    public bool IsValid => ConversationExport != null
        || ConversationImport != null
        || (!string.IsNullOrEmpty(ExternalPackageFilePath) && ExternalConversationUIndex > 0);
}

/// <summary>
/// Resolves associated BioConversation exports and dialogue node ExportIDs from Sequence Editor
/// sequences and Kismet dialogue nodes (ConvNode, SeqAct_Interp, InterpData, EndCurrentConvNode,
/// StartConversation, and StartAmbientConv).
/// </summary>
internal static class SequenceDialogueNavigation
{
    private const int MaxBacktrackDepth = 32;

    private sealed record CounterpartConversationInfo(
        int UIndex,
        string ObjectName,
        string ParentObjectName,
        int ResRefId,
        string SequenceInstancedFullPath,
        string SequenceParentName);

    private sealed class CounterpartCacheEntry
    {
        public string FilePath { get; init; }
        public DateTime LastWriteTimeUtc { get; init; }
        public List<CounterpartConversationInfo> Conversations { get; init; }
    }

    private static readonly ConditionalWeakTable<IMEPackage, CounterpartCacheEntry> CounterpartCache = new();

    public static void InvalidatePackage(IMEPackage package)
    {
        if (package != null)
        {
            CounterpartCache.Remove(package);
        }
    }

    public static bool IsConvNodeClass(string className) =>
        className is "BioSeqEvt_ConvNode" or "SFXSeqEvt_ConvNode";

    public static bool IsDialogueNodeClass(string className) =>
        IsConvNodeClass(className)
        || className is "SeqAct_Interp" or "InterpData" or "BioSeqAct_EndCurrentConvNode";

    public static bool IsStartConversationClass(string className) =>
        !string.IsNullOrEmpty(className)
        && (className.EndsWith("SeqAct_StartConversation", StringComparison.Ordinal)
            || className.EndsWith("StartAmbientConv", StringComparison.Ordinal));

    /// <summary>
    /// Resolves the BioConversation associated with a Sequence (or SequenceReference) in the sequences tree or graph.
    /// </summary>
    public static bool TryResolveForSequence(ExportEntry sequenceExport, out DialogueNavigationTarget target)
    {
        target = default;
        if (sequenceExport?.FileRef == null || sequenceExport.IsDefaultObject)
        {
            return false;
        }

        ExportEntry unwrapped = UnwrapSequence(sequenceExport);
        if (unwrapped == null || !unwrapped.IsA("Sequence"))
        {
            return false;
        }

        return TryResolveConversationForSequence(unwrapped, convNode: null, nodeExportId: null, out target);
    }

    /// <summary>
    /// Resolves the BioConversation (and target dialogue node ExportID, when applicable) for a sequence object node.
    /// </summary>
    public static bool TryResolveForNode(ExportEntry nodeExport, out DialogueNavigationTarget target)
    {
        target = default;
        if (nodeExport?.FileRef == null || nodeExport.IsDefaultObject)
        {
            return false;
        }

        IMEPackage pcc = nodeExport.FileRef;
        string className = nodeExport.ClassName;

        if (IsStartConversationClass(className))
        {
            PropertyCollection props = nodeExport.GetProperties();
            ObjectProperty convProp = props.GetProp<ObjectProperty>("Conv") ?? props.GetProp<ObjectProperty>("m_oConv");
            if (convProp != null && convProp.Value != 0)
            {
                if (pcc.TryGetUExport(convProp.Value, out ExportEntry convExp))
                {
                    target = new DialogueNavigationTarget(convExp, null, null, 0, null);
                    return true;
                }

                if (pcc.IsImport(convProp.Value))
                {
                    target = new DialogueNavigationTarget(null, pcc.GetImport(convProp.Value), null, 0, null);
                    return true;
                }
            }

            return false;
        }

        if (className == "SequenceReference" || nodeExport.IsA("Sequence"))
        {
            return TryResolveForSequence(nodeExport, out target);
        }

        if (!IsDialogueNodeClass(className))
        {
            return false;
        }

        ExportEntry convNode = FindOwningConvNode(nodeExport);
        int? nodeExportId = null;
        if (convNode != null)
        {
            int rawNodeId = convNode.GetProperty<IntProperty>("m_nNodeID")?.Value ?? 0;
            if (rawNodeId != 0)
            {
                nodeExportId = rawNodeId;
            }
        }

        ExportEntry owningSequence = GetOwningSequence(convNode ?? nodeExport);
        if (owningSequence == null)
        {
            return false;
        }

        return TryResolveConversationForSequence(owningSequence, convNode, nodeExportId, out target);
    }

    /// <summary>
    /// Materializes a resolved <see cref="DialogueNavigationTarget"/> into an actual BioConversation <see cref="ExportEntry"/>.
    /// If an external package had to be opened, it is returned in <paramref name="openedPackage"/> so the caller can dispose it
    /// after constructing <see cref="DialogueEditor.DialogueEditorWindow"/>.
    /// </summary>
    public static bool TryMaterializeConversationExport(
        DialogueNavigationTarget target,
        out ExportEntry conversationExport,
        out IMEPackage openedPackage)
    {
        conversationExport = null;
        openedPackage = null;

        if (target.ConversationExport != null)
        {
            conversationExport = target.ConversationExport;
            return true;
        }

        if (!string.IsNullOrEmpty(target.ExternalPackageFilePath)
            && target.ExternalConversationUIndex > 0
            && File.Exists(target.ExternalPackageFilePath))
        {
            IMEPackage externalPkg = MEPackageHandler.OpenMEPackage(target.ExternalPackageFilePath);
            if (externalPkg.TryGetUExport(target.ExternalConversationUIndex, out ExportEntry convExp)
                && convExp.IsA("BioConversation"))
            {
                conversationExport = convExp;
                openedPackage = externalPkg;
                return true;
            }

            externalPkg.Dispose();
            return false;
        }

        if (target.ConversationImport != null)
        {
            ImportEntry convImport = target.ConversationImport;
            IMEPackage sourcePcc = convImport.FileRef;

            if (sourcePcc != null && TryGetCounterpartPackagePath(sourcePcc, out string counterpartPath))
            {
                IMEPackage counterpartPkg = MEPackageHandler.OpenMEPackage(counterpartPath);
                ExportEntry convExp = counterpartPkg.Exports.FirstOrDefault(x =>
                    x.IsA("BioConversation")
                    && string.Equals(x.InstancedFullPath, convImport.InstancedFullPath, StringComparison.OrdinalIgnoreCase))
                    ?? counterpartPkg.Exports.FirstOrDefault(x =>
                        x.IsA("BioConversation")
                        && x.ObjectName == convImport.ObjectName);
                if (convExp != null)
                {
                    conversationExport = convExp;
                    openedPackage = counterpartPkg;
                    return true;
                }

                counterpartPkg.Dispose();
            }

            using var resolveCache = new PackageCache();
            if (EntryImporter.ResolveImport(convImport, resolveCache) is ExportEntry resolvedExport
                && !string.IsNullOrEmpty(resolvedExport.FileRef?.FilePath))
            {
                IMEPackage resolvedPkg = MEPackageHandler.OpenMEPackage(resolvedExport.FileRef.FilePath);
                if (resolvedPkg.TryGetUExport(resolvedExport.UIndex, out ExportEntry convExp)
                    && convExp.IsA("BioConversation"))
                {
                    conversationExport = convExp;
                    openedPackage = resolvedPkg;
                    return true;
                }

                resolvedPkg.Dispose();
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the BioSeqEvt_ConvNode associated with a ConvNode, SeqAct_Interp, InterpData, or BioSeqAct_EndCurrentConvNode.
    /// </summary>
    internal static ExportEntry FindOwningConvNode(ExportEntry nodeExport)
    {
        if (nodeExport?.FileRef == null)
        {
            return null;
        }

        string className = nodeExport.ClassName;
        if (IsConvNodeClass(className))
        {
            return nodeExport;
        }

        if (className == "InterpData")
        {
            foreach (ExportEntry interp in FindReferencingInterps(nodeExport))
            {
                if (FindUpstreamConvNode(interp) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        if (className is "SeqAct_Interp" or "BioSeqAct_EndCurrentConvNode")
        {
            return FindUpstreamConvNode(nodeExport);
        }

        return null;
    }

    private static IEnumerable<ExportEntry> FindReferencingInterps(ExportEntry interpData)
    {
        var yielded = new HashSet<int>();
        ExportEntry parentSeq = GetOwningSequence(interpData);
        if (parentSeq != null)
        {
            var seqObjects = KismetHelper.GetSequenceObjects(parentSeq).OfType<ExportEntry>().ToList();
            var fallbackMatches = new List<ExportEntry>();

            foreach (ExportEntry seqObj in seqObjects)
            {
                if (seqObj.ClassName != "SeqAct_Interp")
                {
                    continue;
                }

                ArrayProperty<StructProperty> varLinks = seqObj.GetProperty<ArrayProperty<StructProperty>>("VariableLinks");
                if (varLinks == null)
                {
                    continue;
                }

                bool matchedData = false;
                bool matchedAny = false;
                foreach (StructProperty link in varLinks)
                {
                    ArrayProperty<ObjectProperty> linkedVars = link.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                    if (linkedVars != null && linkedVars.Any(v => v.Value == interpData.UIndex))
                    {
                        matchedAny = true;
                        string desc = link.GetProp<StrProperty>("LinkDesc")?.Value;
                        if (string.Equals(desc, "Data", StringComparison.OrdinalIgnoreCase))
                        {
                            matchedData = true;
                            break;
                        }
                    }
                }

                if (matchedData && yielded.Add(seqObj.UIndex))
                {
                    yield return seqObj;
                }
                else if (matchedAny)
                {
                    fallbackMatches.Add(seqObj);
                }
            }

            foreach (ExportEntry fallback in fallbackMatches)
            {
                if (yielded.Add(fallback.UIndex))
                {
                    yield return fallback;
                }
            }
        }

        if (yielded.Count > 0)
        {
            yield break;
        }

        foreach (IEntry referencer in interpData.GetEntriesThatReferenceThisOne().Keys)
        {
            if (referencer is ExportEntry { ClassName: "SeqAct_Interp" } interp && yielded.Add(interp.UIndex))
            {
                yield return interp;
            }
        }
    }

    private static ExportEntry FindUpstreamConvNode(ExportEntry startNode)
    {
        if (startNode?.FileRef == null)
        {
            return null;
        }

        var incomingCache = new Dictionary<int, Dictionary<int, List<ExportEntry>>>();
        var visited = new HashSet<int> { startNode.UIndex };
        var queue = new Queue<(ExportEntry Node, int Depth)>();
        queue.Enqueue((startNode, 0));

        while (queue.Count > 0)
        {
            (ExportEntry current, int depth) = queue.Dequeue();
            if (depth >= MaxBacktrackDepth)
            {
                continue;
            }

            ExportEntry seq = GetOwningSequence(current);
            if (seq == null)
            {
                continue;
            }

            Dictionary<int, List<ExportEntry>> incomingMap = GetIncomingLinksMap(seq, incomingCache);
            if (incomingMap.TryGetValue(current.UIndex, out List<ExportEntry> predecessors))
            {
                foreach (ExportEntry predecessor in predecessors)
                {
                    if (!visited.Add(predecessor.UIndex))
                    {
                        continue;
                    }

                    if (IsConvNodeClass(predecessor.ClassName))
                    {
                        return predecessor;
                    }

                    queue.Enqueue((predecessor, depth + 1));
                }
            }

            // If a nested subsequence starts via SeqEvent_SequenceActivated, continue backtracking
            // from the subsequence node (or its SequenceReference wrapper) in the parent sequence.
            if (current.ClassName == "SeqEvent_SequenceActivated")
            {
                ExportEntry wrapperOrSeq = GetSequenceWrapperOrSelf(seq);
                if (wrapperOrSeq != null && visited.Add(wrapperOrSeq.UIndex))
                {
                    queue.Enqueue((wrapperOrSeq, depth + 1));
                }
            }
        }

        return null;
    }

    private static Dictionary<int, List<ExportEntry>> GetIncomingLinksMap(
        ExportEntry sequence,
        Dictionary<int, Dictionary<int, List<ExportEntry>>> cache)
    {
        if (cache.TryGetValue(sequence.UIndex, out Dictionary<int, List<ExportEntry>> existing))
        {
            return existing;
        }

        var map = new Dictionary<int, List<ExportEntry>>();
        foreach (ExportEntry seqObj in KismetHelper.GetSequenceObjects(sequence).OfType<ExportEntry>())
        {
            var outputLinks = KismetHelper.GetOutputLinksOfNode(seqObj);
            foreach (List<OutputLink> linkList in outputLinks)
            {
                foreach (OutputLink link in linkList)
                {
                    if (link.LinkedOp is ExportEntry target)
                    {
                        if (!map.TryGetValue(target.UIndex, out List<ExportEntry> sources))
                        {
                            sources = [];
                            map[target.UIndex] = sources;
                        }

                        if (!sources.Contains(seqObj))
                        {
                            sources.Add(seqObj);
                        }
                    }
                }
            }
        }

        cache[sequence.UIndex] = map;
        return map;
    }

    private static bool TryResolveConversationForSequence(
        ExportEntry sequence,
        ExportEntry convNode,
        int? nodeExportId,
        out DialogueNavigationTarget target)
    {
        target = default;
        IMEPackage pcc = sequence.FileRef;
        if (pcc == null)
        {
            return false;
        }

        List<ExportEntry> ancestorSequences = CollectAncestorSequences(sequence);
        var ancestorUIndices = new HashSet<int>();
        foreach (ExportEntry ancestor in ancestorSequences)
        {
            ancestorUIndices.Add(ancestor.UIndex);
            ExportEntry wrapper = GetSequenceWrapperOrSelf(ancestor);
            if (wrapper != null)
            {
                ancestorUIndices.Add(wrapper.UIndex);
            }
        }

        int convResRefId = convNode?.GetProperty<IntProperty>("m_nConvResRefID")?.Value ?? 0;

        // 1. Search in-package BioConversation exports.
        var convExports = pcc.Exports.Where(e => !e.IsDefaultObject && e.IsA("BioConversation")).ToList();
        if (convExports.Count > 0)
        {
            // 1a. Direct MatineeSequence / m_pEvtSystemSeq / m_oSequence reference match.
            foreach (ExportEntry convExp in convExports)
            {
                int seqRefUIndex = GetConversationSequenceReferenceUIndex(convExp);
                if (seqRefUIndex > 0 && ancestorUIndices.Contains(seqRefUIndex))
                {
                    target = new DialogueNavigationTarget(convExp, null, null, 0, nodeExportId);
                    return true;
                }
            }

            // 1b. Match via m_nConvResRefID -> BioConversation.m_nResRefID.
            int effectiveResRefId = convResRefId != 0 ? convResRefId : TryFindResRefIdInSequence(sequence);
            if (effectiveResRefId != 0)
            {
                foreach (ExportEntry convExp in convExports)
                {
                    if (convExp.GetProperty<IntProperty>("m_nResRefID")?.Value == effectiveResRefId)
                    {
                        target = new DialogueNavigationTarget(convExp, null, null, 0, nodeExportId);
                        return true;
                    }
                }
            }

            // 1c. Sibling BioConversation in the same non-root Package as the sequence (or an ancestor sequence).
            foreach (ExportEntry ancestor in ancestorSequences)
            {
                if (ancestor.idxLink > 0 && ancestor.Parent?.ClassName == "Package")
                {
                    ExportEntry siblingConv = convExports.FirstOrDefault(c => c.idxLink == ancestor.idxLink);
                    if (siblingConv != null)
                    {
                        target = new DialogueNavigationTarget(siblingConv, null, null, 0, nodeExportId);
                        return true;
                    }
                }
            }

            // 1d. If we have a specific nodeExportId from a ConvNode, match against BioConversation node nExportIDs.
            if (nodeExportId.HasValue && nodeExportId.Value != 0)
            {
                List<ExportEntry> matchingConvs = convExports
                    .Where(c => ConversationContainsNodeExportId(c, nodeExportId.Value))
                    .ToList();
                if (matchingConvs.Count == 1)
                {
                    target = new DialogueNavigationTarget(matchingConvs[0], null, null, 0, nodeExportId);
                    return true;
                }
            }
        }

        // 2. Search in-package BioConversation imports (e.g. base file importing BioConversation from _LOC_INT).
        var convImports = pcc.Imports.Where(i => string.Equals(i.ClassName, "BioConversation", StringComparison.OrdinalIgnoreCase)).ToList();
        if (convImports.Count > 0)
        {
            foreach (ExportEntry ancestor in ancestorSequences)
            {
                if (ancestor.idxLink != 0 && ancestor.Parent?.ClassName == "Package")
                {
                    ImportEntry siblingImport = convImports.FirstOrDefault(i => i.idxLink == ancestor.idxLink);
                    if (siblingImport != null)
                    {
                        target = new DialogueNavigationTarget(null, siblingImport, null, 0, nodeExportId);
                        return true;
                    }
                }

                if (ConversationSummaryDatabase.TryResolveConversationName(ancestor, out string resolvedName))
                {
                    ImportEntry namedImport = convImports.FirstOrDefault(i =>
                        string.Equals(i.ObjectName.Instanced, resolvedName, StringComparison.OrdinalIgnoreCase));
                    if (namedImport != null)
                    {
                        target = new DialogueNavigationTarget(null, namedImport, null, 0, nodeExportId);
                        return true;
                    }
                }
            }
        }

        // 3. Cross-file lookup in linked base <-> _LOC_INT counterpart package (e.g. ME1/LE1 Node_Data_Sequence in _LOC_INT).
        // Only inspect counterpart files when the sequence actually looks like a conversation sequence.
        if (LooksLikeConversationSequence(ancestorSequences, convNode))
        {
            int effectiveResRefId = convResRefId != 0 ? convResRefId : TryFindResRefIdInSequence(sequence);
            if (TryResolveFromCounterpartPackage(pcc, ancestorSequences, effectiveResRefId, nodeExportId, out target))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeConversationSequence(List<ExportEntry> ancestorSequences, ExportEntry convNode)
    {
        if (convNode != null)
        {
            return true;
        }

        foreach (ExportEntry seq in ancestorSequences)
        {
            if (seq.ObjectName.Name.Equals("Node_Data_Sequence", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (ConversationSummaryDatabase.TryResolveConversationName(seq, out _))
            {
                return true;
            }

            if (KismetHelper.GetSequenceObjects(seq).OfType<ExportEntry>().Any(e => IsConvNodeClass(e.ClassName)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryResolveFromCounterpartPackage(
        IMEPackage pcc,
        List<ExportEntry> ancestorSequences,
        int convResRefId,
        int? nodeExportId,
        out DialogueNavigationTarget target)
    {
        target = default;
        if (!TryGetCounterpartPackagePath(pcc, out string counterpartPath))
        {
            return false;
        }

        List<CounterpartConversationInfo> conversations = GetCounterpartConversations(pcc, counterpartPath);
        if (conversations == null || conversations.Count == 0)
        {
            return false;
        }

        // 3a. Exact sequence InstancedFullPath match against counterpart BioConversation's MatineeSequence/m_pEvtSystemSeq.
        foreach (ExportEntry ancestor in ancestorSequences)
        {
            string fullPath = ancestor.InstancedFullPath;
            if (!string.IsNullOrEmpty(fullPath))
            {
                CounterpartConversationInfo match = conversations.FirstOrDefault(c =>
                    !string.IsNullOrEmpty(c.SequenceInstancedFullPath)
                    && string.Equals(c.SequenceInstancedFullPath, fullPath, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    target = new DialogueNavigationTarget(null, null, counterpartPath, match.UIndex, nodeExportId);
                    return true;
                }
            }
        }

        // 3b. Match via m_nConvResRefID == m_nResRefID.
        if (convResRefId != 0)
        {
            CounterpartConversationInfo match = conversations.FirstOrDefault(c => c.ResRefId == convResRefId);
            if (match != null)
            {
                target = new DialogueNavigationTarget(null, null, counterpartPath, match.UIndex, nodeExportId);
                return true;
            }
        }

        // 3c. Match via parent Package name or ME1/LE1 "_N" -> "_dlg" naming convention.
        foreach (ExportEntry ancestor in ancestorSequences)
        {
            string parentName = ancestor.Parent?.ClassName == "Package" ? ancestor.Parent.ObjectName.Instanced : null;
            if (!string.IsNullOrEmpty(parentName))
            {
                CounterpartConversationInfo match = conversations.FirstOrDefault(c =>
                    string.Equals(c.ParentObjectName, parentName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.SequenceParentName, parentName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    target = new DialogueNavigationTarget(null, null, counterpartPath, match.UIndex, nodeExportId);
                    return true;
                }

                if (parentName.EndsWith("_N", StringComparison.OrdinalIgnoreCase))
                {
                    string dlgCandidate = parentName[..^2] + "_dlg";
                    match = conversations.FirstOrDefault(c =>
                        string.Equals(c.ObjectName, dlgCandidate, StringComparison.OrdinalIgnoreCase));
                    if (match != null)
                    {
                        target = new DialogueNavigationTarget(null, null, counterpartPath, match.UIndex, nodeExportId);
                        return true;
                    }
                }
            }

            if (ConversationSummaryDatabase.TryResolveConversationName(ancestor, out string resolvedName))
            {
                CounterpartConversationInfo match = conversations.FirstOrDefault(c =>
                    string.Equals(c.ObjectName, resolvedName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    target = new DialogueNavigationTarget(null, null, counterpartPath, match.UIndex, nodeExportId);
                    return true;
                }
            }
        }

        return false;
    }

    private static List<CounterpartConversationInfo> GetCounterpartConversations(IMEPackage pcc, string counterpartPath)
    {
        try
        {
            DateTime lastWrite = File.GetLastWriteTimeUtc(counterpartPath);
            if (CounterpartCache.TryGetValue(pcc, out CounterpartCacheEntry cached)
                && string.Equals(cached.FilePath, counterpartPath, StringComparison.OrdinalIgnoreCase)
                && cached.LastWriteTimeUtc == lastWrite)
            {
                return cached.Conversations;
            }

            var list = new List<CounterpartConversationInfo>();
            using IMEPackage counterpartPkg = MEPackageHandler.OpenMEPackage(counterpartPath, forceLoadFromDisk: false);
            foreach (ExportEntry convExp in counterpartPkg.Exports)
            {
                if (convExp.IsDefaultObject || !convExp.IsA("BioConversation"))
                {
                    continue;
                }

                int resRefId = convExp.GetProperty<IntProperty>("m_nResRefID")?.Value ?? 0;
                int seqRefUIndex = GetConversationSequenceReferenceUIndex(convExp);
                IEntry seqEntry = seqRefUIndex != 0 ? counterpartPkg.GetEntry(seqRefUIndex) : null;
                list.Add(new CounterpartConversationInfo(
                    convExp.UIndex,
                    convExp.ObjectName.Instanced,
                    convExp.Parent?.ObjectName.Instanced,
                    resRefId,
                    seqEntry?.InstancedFullPath,
                    seqEntry?.Parent?.ObjectName.Instanced));
            }

            CounterpartCache.Remove(pcc);
            CounterpartCache.Add(pcc, new CounterpartCacheEntry
            {
                FilePath = counterpartPath,
                LastWriteTimeUtc = lastWrite,
                Conversations = list
            });
            return list;
        }
        catch
        {
            return null;
        }
    }

    internal static bool TryGetCounterpartPackagePath(IMEPackage pcc, out string counterpartPath)
    {
        counterpartPath = null;
        if (pcc == null || string.IsNullOrWhiteSpace(pcc.FilePath))
        {
            return false;
        }

        string currentFileName = Path.GetFileName(pcc.FilePath);
        if (string.IsNullOrEmpty(currentFileName))
        {
            return false;
        }

        string dir = Path.GetDirectoryName(pcc.FilePath);
        MELocalization currentLocalization = currentFileName.GetUnrealLocalization();
        string counterpartFileName = currentLocalization == MELocalization.None
            ? currentFileName.SetUnrealLocalization(pcc.Game, MELocalization.INT, includeLOC: true)
            : currentFileName.StripUnrealLocalization();

        if (string.IsNullOrEmpty(counterpartFileName)
            || string.Equals(counterpartFileName, currentFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(dir))
        {
            string sameDirPath = Path.Combine(dir, counterpartFileName);
            if (File.Exists(sameDirPath))
            {
                counterpartPath = sameDirPath;
                return true;
            }
        }

        if (pcc.Game.IsMEGame()
            && MEDirectories.GetBioGamePath(pcc.Game) is not null
            && MELoadedFiles.TryGetHighestMountedFile(pcc.Game, counterpartFileName, out string mountedPath)
            && File.Exists(mountedPath))
        {
            counterpartPath = mountedPath;
            return true;
        }

        return false;
    }

    private static int GetConversationSequenceReferenceUIndex(ExportEntry convExp)
    {
        string primaryProp = convExp.Game.IsGame1() ? "m_pEvtSystemSeq" : "MatineeSequence";
        int value = convExp.GetProperty<ObjectProperty>(primaryProp)?.Value ?? 0;
        if (value != 0)
        {
            return value;
        }

        string secondaryProp = convExp.Game.IsGame1() ? "MatineeSequence" : "m_pEvtSystemSeq";
        value = convExp.GetProperty<ObjectProperty>(secondaryProp)?.Value ?? 0;
        if (value != 0)
        {
            return value;
        }

        return convExp.GetProperty<ObjectProperty>("m_oSequence")?.Value ?? 0;
    }

    private static int TryFindResRefIdInSequence(ExportEntry sequence)
    {
        int foundId = 0;
        foreach (ExportEntry seqObj in KismetHelper.GetSequenceObjects(sequence).OfType<ExportEntry>())
        {
            if (!IsConvNodeClass(seqObj.ClassName))
            {
                continue;
            }

            int resRefId = seqObj.GetProperty<IntProperty>("m_nConvResRefID")?.Value ?? 0;
            if (resRefId == 0)
            {
                continue;
            }

            if (foundId == 0)
            {
                foundId = resRefId;
            }
            else if (foundId != resRefId)
            {
                // Ambiguous: sequence contains ConvNodes from multiple conversations.
                return 0;
            }
        }

        return foundId;
    }

    private static bool ConversationContainsNodeExportId(ExportEntry convExp, int nodeExportId)
    {
        PropertyCollection props = convExp.GetProperties();
        if (NodeListContainsExportId(props.GetProp<ArrayProperty<StructProperty>>("m_EntryList"), nodeExportId))
        {
            return true;
        }

        return NodeListContainsExportId(props.GetProp<ArrayProperty<StructProperty>>("m_ReplyList"), nodeExportId);
    }

    private static bool NodeListContainsExportId(ArrayProperty<StructProperty> list, int nodeExportId)
    {
        if (list == null)
        {
            return false;
        }

        foreach (StructProperty node in list)
        {
            if (node.GetProp<IntProperty>("nExportID")?.Value == nodeExportId)
            {
                return true;
            }
        }

        return false;
    }

    private static ExportEntry UnwrapSequence(ExportEntry export)
    {
        if (export == null)
        {
            return null;
        }

        if (export.ClassName == "SequenceReference"
            && export.GetProperty<ObjectProperty>("oSequenceReference") is { Value: > 0 } seqRef
            && export.FileRef.TryGetUExport(seqRef.Value, out ExportEntry referencedSeq))
        {
            return referencedSeq;
        }

        return export;
    }

    private static ExportEntry GetSequenceWrapperOrSelf(ExportEntry sequence)
    {
        if (sequence == null)
        {
            return null;
        }

        return sequence.Parent is ExportEntry { ClassName: "SequenceReference" } reference
               && reference.GetProperty<ObjectProperty>("oSequenceReference")?.Value == sequence.UIndex
            ? reference
            : sequence;
    }

    private static ExportEntry GetOwningSequence(ExportEntry export)
    {
        if (export == null)
        {
            return null;
        }

        ExportEntry parent = KismetHelper.GetParentSequence(export);
        if (parent != null)
        {
            return parent;
        }

        return export.Parent is ExportEntry parentExp && parentExp.IsA("Sequence")
            ? parentExp
            : null;
    }

    private static List<ExportEntry> CollectAncestorSequences(ExportEntry sequence)
    {
        var result = new List<ExportEntry>();
        var visited = new HashSet<int>();
        ExportEntry current = sequence;
        int guard = 0;

        while (current != null && guard++ < 64 && visited.Add(current.UIndex))
        {
            result.Add(current);

            ExportEntry wrapperOrSelf = GetSequenceWrapperOrSelf(current);
            ExportEntry next = KismetHelper.GetParentSequence(wrapperOrSelf);
            if (next == null && wrapperOrSelf?.Parent is ExportEntry parentExp && parentExp.IsA("Sequence"))
            {
                next = parentExp;
            }

            current = next;
        }

        return result;
    }
}
