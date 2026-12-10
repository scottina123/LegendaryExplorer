using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    /// <summary>
    /// Per-package forward-pass gesture track collector. Captures BioConversation, Sequence, BioSeqEvt_ConvNode,
    /// and SeqAct_Interp metadata during the forward export scan so resolving each gesture track's NodeStrRef
    /// does not trigger backward seeks or redundant Oodle block decompressions on lazy-loaded packages.
    /// </summary>
    internal sealed class PackageGestureScanner
    {
        private readonly bool _needsConversationLookup;
        private readonly string _seqPropName;
        private readonly List<(string Key, GestureTrackRecord Record, int InterpDataUIndex)> _pendingTracks;
        private readonly List<(int SeqRef, List<(int ExportId, int StrRef)> Nodes)> _conversations;
        private readonly Dictionary<int, int[]> _sequenceObjects;
        private readonly Dictionary<int, (int? NodeId, int[] OutboundUIndexes)> _convNodes;
        private readonly Dictionary<int, int> _interpDataBySeqActInterp;

        public PackageGestureScanner(IMEPackage package, bool hasBioConversations)
        {
            _needsConversationLookup = hasBioConversations;
            _seqPropName = package.Game.IsGame1() ? "m_pEvtSystemSeq" : "MatineeSequence";
            if (_needsConversationLookup)
            {
                _pendingTracks = [];
                _conversations = [];
                _sequenceObjects = [];
                _convNodes = [];
                _interpDataBySeqActInterp = [];
            }
        }

        public bool NeedsConversationLookup => _needsConversationLookup;

        public void OnExport(ExportScanInfo e, ConcurrentAssetDB db)
        {
            string className = e.ClassName;
            if (className == "BioEvtSysTrackGesture")
            {
                if (e.IsDefault) return;
                ScanGestureTrack(e, db);
                return;
            }

            if (!_needsConversationLookup)
            {
                return;
            }

            switch (className)
            {
                case "BioConversation":
                    CaptureConversation(e);
                    break;
                case "Sequence":
                    CaptureSequence(e);
                    break;
                case "BioSeqEvt_ConvNode":
                    CaptureConvNode(e);
                    break;
                case "SeqAct_Interp":
                    CaptureSeqActInterp(e);
                    break;
            }
        }

        private void ScanGestureTrack(ExportScanInfo e, ConcurrentAssetDB db)
        {
            PropertyCollection props = e.Properties;
            var gesturesProp = props.GetProp<ArrayProperty<StructProperty>>("m_aGestures");
            List<GestureDataRecord> gestures;
            if (gesturesProp is { Count: > 0 })
            {
                gestures = new List<GestureDataRecord>(gesturesProp.Count);
                foreach (StructProperty gesture in gesturesProp)
                {
                    PropertyCollection gp = gesture.Properties;
                    gestures.Add(new GestureDataRecord(
                        GetName(gp, "nmPoseSet"),
                        GetName(gp, "nmPoseAnim"),
                        GetName(gp, "nmGestureSet"),
                        GetName(gp, "nmGestureAnim"),
                        GetName(gp, "nmTransitionSet"),
                        GetName(gp, "nmTransitionAnim")));
                }
            }
            else
            {
                gestures = [];
            }

            var record = new GestureTrackRecord(
                e.ObjectNameInstanced,
                0,
                GetName(props, "nmStartingPoseSet"),
                GetName(props, "nmStartingPoseAnim"),
                gestures,
                e.IsMod);
            record.Usages.Add(new GestureTrackUsage(e.FileKey, e.Export.UIndex, e.IsMod));
            string key = $"{e.FileKey}:{e.Export.UIndex}";

            if (!_needsConversationLookup)
            {
                db.GeneratedGestureTracks.TryAdd(key, record);
                return;
            }

            int interpDataUIndex = GestureTrackScanner.GetInterpData(e.Export)?.UIndex ?? 0;
            _pendingTracks.Add((key, record, interpDataUIndex));
        }

        private void CaptureConversation(ExportScanInfo e)
        {
            try
            {
                PropertyCollection props = e.Properties;
                var entryList = props.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
                var replyList = props.GetProp<ArrayProperty<StructProperty>>("m_ReplyList");
                if ((entryList is null || entryList.Count == 0) && (replyList is null || replyList.Count == 0))
                {
                    return;
                }

                var seqProp = props.GetProp<ObjectProperty>(_seqPropName);
                if (seqProp is null || seqProp.Value == 0)
                {
                    return;
                }

                var nodes = new List<(int ExportId, int StrRef)>((entryList?.Count ?? 0) + (replyList?.Count ?? 0));
                if (entryList is not null)
                {
                    foreach (StructProperty node in entryList)
                    {
                        int strRef = node.GetProp<StringRefProperty>("srText")?.Value ?? 0;
                        int exportId = node.GetProp<IntProperty>("nExportID")?.Value ?? 0;
                        if (strRef > 0 && exportId != 0)
                        {
                            nodes.Add((exportId, strRef));
                        }
                    }
                }
                if (replyList is not null)
                {
                    foreach (StructProperty node in replyList)
                    {
                        int strRef = node.GetProp<StringRefProperty>("srText")?.Value ?? 0;
                        int exportId = node.GetProp<IntProperty>("nExportID")?.Value ?? 0;
                        if (strRef > 0 && exportId != 0)
                        {
                            nodes.Add((exportId, strRef));
                        }
                    }
                }

                if (nodes.Count > 0)
                {
                    _conversations.Add((seqProp.Value, nodes));
                }
            }
            catch
            {
                // Malformed conversations should not prevent the rest of the package from being indexed.
            }
        }

        private void CaptureSequence(ExportScanInfo e)
        {
            try
            {
                var seqObjs = e.Properties.GetProp<ArrayProperty<ObjectProperty>>("SequenceObjects");
                if (seqObjs is { Count: > 0 })
                {
                    int[] ids = new int[seqObjs.Count];
                    for (int i = 0; i < seqObjs.Count; i++)
                    {
                        ids[i] = seqObjs[i].Value;
                    }
                    _sequenceObjects[e.Export.UIndex] = ids;
                }
            }
            catch
            {
            }
        }

        private void CaptureConvNode(ExportScanInfo e)
        {
            try
            {
                PropertyCollection props = e.Properties;
                int? nodeId = props.GetProp<IntProperty>("m_nNodeID")?.Value;
                int[] outbound = ExtractOutboundUIndexes(props);
                _convNodes[e.Export.UIndex] = (nodeId, outbound);
            }
            catch
            {
            }
        }

        private void CaptureSeqActInterp(ExportScanInfo e)
        {
            try
            {
                int dataLink = ExtractInterpDataUIndex(e.Properties);
                if (dataLink > 0)
                {
                    _interpDataBySeqActInterp[e.Export.UIndex] = dataLink;
                }
            }
            catch
            {
            }
        }

        public void CompletePackageScan(IMEPackage package, ExportScanInfo esi, ConcurrentAssetDB db)
        {
            if (!_needsConversationLookup || _pendingTracks.Count == 0)
            {
                return;
            }

            Dictionary<int, int> nodeStrRefs = BuildNodeStrRefs(package, esi);
            foreach (var (key, record, interpDataUIndex) in _pendingTracks)
            {
                if (interpDataUIndex > 0)
                {
                    record.NodeStrRef = nodeStrRefs.GetValueOrDefault(interpDataUIndex);
                }
                db.GeneratedGestureTracks.TryAdd(key, record);
            }
        }

        private Dictionary<int, int> BuildNodeStrRefs(IMEPackage package, ExportScanInfo esi)
        {
            var nodeStrRefs = new Dictionary<int, int>();
            if (_conversations.Count == 0)
            {
                return nodeStrRefs;
            }

            Dictionary<int, int[]> extraOutLinksCache = null;

            foreach (var (seqRef, nodes) in _conversations)
            {
                try
                {
                    IEntry seqEntry = package.GetEntry(seqRef);
                    if (seqEntry is ImportEntry seqImport)
                    {
                        seqEntry = EntryImporter.ResolveImport(seqImport, null);
                    }
                    if (seqEntry is not ExportEntry sequence || sequence.UIndex < 1)
                    {
                        continue;
                    }

                    bool samePackage = ReferenceEquals(sequence.FileRef, package);
                    IMEPackage seqPackage = sequence.FileRef;

                    int[] seqObjIds;
                    if (samePackage)
                    {
                        if (!_sequenceObjects.TryGetValue(sequence.UIndex, out seqObjIds))
                        {
                            continue;
                        }
                    }
                    else
                    {
                        var extSeqObjs = sequence.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
                        if (extSeqObjs is null || extSeqObjs.Count == 0) continue;
                        seqObjIds = new int[extSeqObjs.Count];
                        for (int i = 0; i < extSeqObjs.Count; i++) seqObjIds[i] = extSeqObjs[i].Value;
                    }

                    var convStarts = new Dictionary<int, int>();
                    foreach (int uIdx in seqObjIds)
                    {
                        if (samePackage)
                        {
                            if (_convNodes.TryGetValue(uIdx, out var cn) && cn.NodeId.HasValue)
                            {
                                convStarts.TryAdd(cn.NodeId.Value, uIdx);
                            }
                        }
                        else if (seqPackage.TryGetUExport(uIdx, out var seqobj) && seqobj.ClassName == "BioSeqEvt_ConvNode")
                        {
                            var nodeIdProp = seqobj.GetProperty<IntProperty>("m_nNodeID");
                            if (nodeIdProp is not null)
                            {
                                convStarts.TryAdd(nodeIdProp.Value, uIdx);
                            }
                        }
                    }

                    if (convStarts.Count == 0)
                    {
                        continue;
                    }

                    foreach (var (exportId, strRef) in nodes)
                    {
                        if (!convStarts.TryGetValue(exportId, out int startUIndex))
                        {
                            continue;
                        }

                        int seqActInterpUIndex = FindSeqActInterpUIndex(
                            startUIndex, seqPackage, samePackage, esi, ref extraOutLinksCache);
                        if (seqActInterpUIndex <= 0)
                        {
                            continue;
                        }

                        int interpDataUIndex = 0;
                        if (samePackage)
                        {
                            _interpDataBySeqActInterp.TryGetValue(seqActInterpUIndex, out interpDataUIndex);
                        }
                        else if (seqPackage.TryGetUExport(seqActInterpUIndex, out var extInterp))
                        {
                            interpDataUIndex = ExtractInterpDataUIndex(extInterp.GetProperties());
                        }

                        if (interpDataUIndex > 0 && seqPackage.TryGetUExport(interpDataUIndex, out _))
                        {
                            nodeStrRefs.TryAdd(interpDataUIndex, strRef);
                        }
                    }
                }
                catch
                {
                }
            }

            return nodeStrRefs;
        }

        private int FindSeqActInterpUIndex(
            int startUIndex,
            IMEPackage seqPackage,
            bool samePackage,
            ExportScanInfo esi,
            ref Dictionary<int, int[]> extraOutLinksCache)
        {
            // Fast path: 98%+ of BioSeqEvt_ConvNode link directly to SeqAct_Interp at depth 1.
            int[] firstOut = GetOutboundUIndexes(startUIndex, seqPackage, samePackage, esi, ref extraOutLinksCache);
            if (firstOut is null || firstOut.Length == 0)
            {
                return 0;
            }
            for (int i = 0; i < firstOut.Length; i++)
            {
                int target = firstOut[i];
                if (samePackage)
                {
                    if (_interpDataBySeqActInterp.ContainsKey(target))
                    {
                        return target;
                    }
                }
                if (seqPackage.TryGetUExport(target, out var exp) && exp.ClassName == "SeqAct_Interp")
                {
                    return target;
                }
            }

            // General BFS for remaining depths (original searchDepthRemaining = 10, depth 10 checked startNode, depth 9 checked firstOut)
            var visited = new HashSet<int> { startUIndex };
            var currentLayer = new List<int>(firstOut.Length);
            foreach (int u in firstOut)
            {
                if (u > 0 && seqPackage.TryGetUExport(u, out _))
                {
                    currentLayer.Add(u);
                }
            }

            for (int depthRemaining = 9; depthRemaining > 0 && currentLayer.Count > 0; depthRemaining--)
            {
                List<int> nextLayer = null;
                foreach (int uIdx in currentLayer)
                {
                    if (!seqPackage.TryGetUExport(uIdx, out var exp))
                    {
                        continue;
                    }
                    if (exp.ClassName == "SeqAct_Interp")
                    {
                        return uIdx;
                    }
                    if (!visited.Add(uIdx))
                    {
                        continue;
                    }

                    int[] linked = GetOutboundUIndexes(uIdx, seqPackage, samePackage, esi, ref extraOutLinksCache);
                    if (linked is { Length: > 0 })
                    {
                        nextLayer ??= [];
                        foreach (int next in linked)
                        {
                            if (next > 0)
                            {
                                nextLayer.Add(next);
                            }
                        }
                    }
                }

                if (nextLayer is null)
                {
                    break;
                }
                currentLayer = nextLayer;
            }

            return 0;
        }

        private int[] GetOutboundUIndexes(
            int uIndex,
            IMEPackage seqPackage,
            bool samePackage,
            ExportScanInfo esi,
            ref Dictionary<int, int[]> extraOutLinksCache)
        {
            if (samePackage && _convNodes.TryGetValue(uIndex, out var cn))
            {
                return cn.OutboundUIndexes;
            }

            extraOutLinksCache ??= [];
            if (extraOutLinksCache.TryGetValue(uIndex, out int[] cached))
            {
                return cached;
            }

            int[] result = null;
            if (seqPackage.TryGetUExport(uIndex, out var exp))
            {
                PropertyCollection props = samePackage && esi is not null
                    ? esi.GetOtherExportProperties(exp)
                    : exp.GetProperties();
                result = ExtractOutboundUIndexes(props);
            }

            extraOutLinksCache[uIndex] = result;
            return result;
        }

        internal static int[] ExtractOutboundUIndexes(PropertyCollection props)
        {
            var outlinksProp = props?.GetProp<ArrayProperty<StructProperty>>("OutputLinks");
            if (outlinksProp is null || outlinksProp.Count == 0)
            {
                return null;
            }

            List<int> results = null;
            foreach (StructProperty ol in outlinksProp)
            {
                var links = ol.GetProp<ArrayProperty<StructProperty>>("Links");
                if (links is null) continue;
                foreach (StructProperty link in links)
                {
                    var linkedOpProp = link.GetProp<ObjectProperty>("LinkedOp");
                    if (linkedOpProp is not null && linkedOpProp.Value > 0)
                    {
                        results ??= [];
                        results.Add(linkedOpProp.Value);
                    }
                }
            }

            return results?.ToArray();
        }

        internal static int ExtractInterpDataUIndex(PropertyCollection props)
        {
            var varLinksProp = props?.GetProp<ArrayProperty<StructProperty>>("VariableLinks");
            if (varLinksProp is null)
            {
                return 0;
            }

            foreach (StructProperty prop in varLinksProp)
            {
                var desc = prop.GetProp<StrProperty>("LinkDesc")?.Value;
                if (desc == "Data")
                {
                    var linkedVars = prop.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                    if (linkedVars is { Count: > 0 })
                    {
                        return linkedVars[0].Value;
                    }
                    break;
                }
            }

            return 0;
        }

        private static string GetName(PropertyCollection properties, string propertyName) =>
            properties.GetProp<NameProperty>(propertyName)?.Value.Instanced ?? "None";
    }

    internal sealed class GestureTrackScanner : AssetScanner
    {
        private static readonly ConditionalWeakTable<IMEPackage, Dictionary<int, int>> NodeStrRefsByInterpData = new();

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.IsDefault || e.ClassName != "BioEvtSysTrackGesture")
            {
                return;
            }

            var gestures = e.Properties.GetProp<ArrayProperty<StructProperty>>("m_aGestures")?
                .Select(gesture => new GestureDataRecord(
                    GetName(gesture.Properties, "nmPoseSet"),
                    GetName(gesture.Properties, "nmPoseAnim"),
                    GetName(gesture.Properties, "nmGestureSet"),
                    GetName(gesture.Properties, "nmGestureAnim"),
                    GetName(gesture.Properties, "nmTransitionSet"),
                    GetName(gesture.Properties, "nmTransitionAnim")))
                .ToList() ?? [];

            var record = new GestureTrackRecord(
                e.ObjectNameInstanced,
                GetNodeStrRef(e.Export, e.GetOtherExportProperties),
                GetName(e.Properties, "nmStartingPoseSet"),
                GetName(e.Properties, "nmStartingPoseAnim"),
                gestures,
                e.IsMod);
            record.Usages.Add(new GestureTrackUsage(e.FileKey, e.Export.UIndex, e.IsMod));
            db.GeneratedGestureTracks.TryAdd($"{e.FileKey}:{e.Export.UIndex}", record);
        }

        internal static int GetNodeStrRef(ExportEntry gestureTrack) => GetNodeStrRef(gestureTrack, null);

        internal static int GetNodeStrRef(ExportEntry gestureTrack, Func<ExportEntry, PropertyCollection> getProps)
        {
            var interpData = GetInterpData(gestureTrack);
            if (interpData == null)
            {
                return 0;
            }

            IMEPackage package = gestureTrack.FileRef;
            if (!NodeStrRefsByInterpData.TryGetValue(package, out Dictionary<int, int> nodeStrRefs))
            {
                nodeStrRefs = BuildNodeStrRefLookup(package, getProps);
                NodeStrRefsByInterpData.AddOrUpdate(package, nodeStrRefs);
            }

            return nodeStrRefs.GetValueOrDefault(interpData.UIndex);
        }

        internal static ExportEntry GetInterpData(ExportEntry gestureTrack)
        {
            IEntry current = gestureTrack.Parent;
            while (current is ExportEntry export)
            {
                if (export.ClassName == "InterpData")
                {
                    return export;
                }

                current = export.Parent;
            }

            return null;
        }

        private static Dictionary<int, int> BuildNodeStrRefLookup(IMEPackage package, Func<ExportEntry, PropertyCollection> getProps)
        {
            PropertyCollection ReadProps(ExportEntry exp) =>
                getProps is not null && ReferenceEquals(exp.FileRef, package) ? getProps(exp) : exp.GetProperties();

            Dictionary<int, int> nodeStrRefs = [];
            string seqPropName = package.Game.IsGame1() ? "m_pEvtSystemSeq" : "MatineeSequence";

            foreach (var conversationExport in package.Exports)
            {
                if (conversationExport.ClassName != "BioConversation")
                {
                    continue;
                }

                try
                {
                    PropertyCollection convProps = ReadProps(conversationExport);
                    var entryList = convProps.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
                    var replyList = convProps.GetProp<ArrayProperty<StructProperty>>("m_ReplyList");
                    if ((entryList is null || entryList.Count == 0) && (replyList is null || replyList.Count == 0))
                    {
                        continue;
                    }

                    var seqProp = convProps.GetProp<ObjectProperty>(seqPropName);
                    if (seqProp is null || seqProp.Value == 0)
                    {
                        continue;
                    }

                    IEntry seqEntry = package.GetEntry(seqProp.Value);
                    if (seqEntry is ImportEntry seqImport)
                    {
                        seqEntry = EntryImporter.ResolveImport(seqImport, null);
                    }
                    if (seqEntry is not ExportEntry sequence || sequence.UIndex < 1)
                    {
                        continue;
                    }

                    IMEPackage seqPackage = sequence.FileRef;
                    PropertyCollection seqProps = ReadProps(sequence);
                    var seqObjs = seqProps.GetProp<ArrayProperty<ObjectProperty>>("SequenceObjects");
                    if (seqObjs is null || seqObjs.Count == 0)
                    {
                        continue;
                    }

                    var convStarts = new Dictionary<int, ExportEntry>();
                    foreach (var objProp in seqObjs)
                    {
                        if (!seqPackage.TryGetUExport(objProp.Value, out var seqobj))
                        {
                            continue;
                        }
                        if (seqobj.ClassName == "BioSeqEvt_ConvNode")
                        {
                            var nodeIdProp = ReadProps(seqobj).GetProp<IntProperty>("m_nNodeID");
                            if (nodeIdProp is not null)
                            {
                                convStarts.TryAdd(nodeIdProp.Value, seqobj);
                            }
                        }
                    }

                    if (convStarts.Count == 0)
                    {
                        continue;
                    }

                    var outLinksCache = new Dictionary<int, int[]>();
                    var interpDataCache = new Dictionary<int, int>();

                    if (entryList is not null)
                    {
                        foreach (var node in entryList)
                        {
                            MapNodeInterpData(node, convStarts, seqPackage, ReadProps, outLinksCache, interpDataCache, nodeStrRefs);
                        }
                    }

                    if (replyList is not null)
                    {
                        foreach (var node in replyList)
                        {
                            MapNodeInterpData(node, convStarts, seqPackage, ReadProps, outLinksCache, interpDataCache, nodeStrRefs);
                        }
                    }
                }
                catch
                {
                }
            }

            return nodeStrRefs;
        }

        private static void MapNodeInterpData(
            StructProperty node,
            Dictionary<int, ExportEntry> convStarts,
            IMEPackage seqPackage,
            Func<ExportEntry, PropertyCollection> readProps,
            Dictionary<int, int[]> outLinksCache,
            Dictionary<int, int> interpDataCache,
            Dictionary<int, int> nodeStrRefs)
        {
            int strRef = node.GetProp<StringRefProperty>("srText")?.Value ?? 0;
            if (strRef <= 0) return;

            var exportIdProp = node.GetProp<IntProperty>("nExportID");
            if (exportIdProp is null || exportIdProp.Value == 0) return;

            if (!convStarts.TryGetValue(exportIdProp.Value, out var convstart)) return;

            var currentLayer = new List<ExportEntry> { convstart };
            var visited = new HashSet<int>();
            ExportEntry seqActInterp = null;

            for (int depthRemaining = 10; depthRemaining > 0 && currentLayer.Count > 0; depthRemaining--)
            {
                List<ExportEntry> nextLayer = null;
                foreach (var searchingExport in currentLayer)
                {
                    if (searchingExport.ClassName == "SeqAct_Interp")
                    {
                        seqActInterp = searchingExport;
                        break;
                    }
                    if (!visited.Add(searchingExport.UIndex)) continue;

                    if (!outLinksCache.TryGetValue(searchingExport.UIndex, out int[] linked))
                    {
                        linked = PackageGestureScanner.ExtractOutboundUIndexes(readProps(searchingExport));
                        outLinksCache[searchingExport.UIndex] = linked;
                    }
                    if (linked is { Length: > 0 })
                    {
                        nextLayer ??= [];
                        foreach (int u in linked)
                        {
                            if (seqPackage.TryGetUExport(u, out var target)) nextLayer.Add(target);
                        }
                    }
                }
                if (seqActInterp is not null || nextLayer is null) break;
                currentLayer = nextLayer;
            }

            if (seqActInterp is null) return;

            if (!interpDataCache.TryGetValue(seqActInterp.UIndex, out int interpDataUIndex))
            {
                interpDataUIndex = PackageGestureScanner.ExtractInterpDataUIndex(readProps(seqActInterp));
                interpDataCache[seqActInterp.UIndex] = interpDataUIndex;
            }

            if (interpDataUIndex > 0 && seqPackage.TryGetUExport(interpDataUIndex, out _))
            {
                nodeStrRefs.TryAdd(interpDataUIndex, strRef);
            }
        }

        private static string GetName(PropertyCollection properties, string propertyName) =>
            properties.GetProp<NameProperty>(propertyName)?.Value.Instanced ?? "None";
    }
}
