using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorerCore.Dialogue
{
    /// <summary>
    /// Contains the nested conversation structure of a BioConversation export, with extended parsing of most elements
    /// </summary>
    /// <remarks>
    /// Contains nested conversation structure
    /// - InterpData
    /// Extended Nested Collections:
    ///  - Speakers have FaceFX Objects
    ///  - DialogueNodeExtended has InterpData, WwiseStream_M, WwiseStream_F, FaceFX_ID_M, FaceFX_ID_F
    /// </remarks>
    [DebuggerDisplay("ConversationExtended {UIndex} {ConvName}")]
    public class ConversationExtended : INotifyPropertyChanged
    {
        /// <summary>The UIndex of this BioConversation</summary>
        public int UIndex => Export.UIndex;
        /// <summary>The properties of this BioConversation</summary>
        public PropertyCollection BioConvo { get; }
        /// <summary>The export for the BioConversation</summary>
        public ExportEntry Export { get; }
        /// <summary>The object name of the BioConversation</summary>
        public string ConvName { get; init; }
        /// <summary>Plain-English label for this conversation (user custom label if set, otherwise vanilla LEX summary).</summary>
        public string ConversationLabel => Export != null ? ConversationSummaryDatabase.GetDisplayLabel(Export.Game, ConvName) : null;
        /// <summary>Tooltip describing this conversation's custom label and/or built-in LEX summary.</summary>
        public string ConversationLabelToolTip => Export != null ? ConversationSummaryDatabase.FormatLabelToolTip(Export.Game, ConvName) : null;
        /// <summary>Raises property change notifications after a user edits this conversation's label.</summary>
        public void RefreshConversationLabel()
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConversationLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConversationLabelToolTip)));
        }
        /// <summary>If true, this conversation has completed a detailed parse</summary>
        public bool IsParsed { get; set; }
        /// <summary>If true, this conversation has had an initial (non-detailed) parse completed</summary>
        /// <remarks>At the moment, this property is not set when running LoadConversation(), only by the DialogueEditor class in LEX</remarks>
        public bool IsFirstParsed { get; set; }

        /// <summary>
        /// A dictionary of starting entry nodes. The m_StartingList property
        /// </summary>
        /// <remarks>
        /// Key: Index into m_StartingList array.
        /// Value: Index into <see cref="EntryList"/> collection
        /// </remarks>
        public SortedDictionary<int, int> StartingList { get; private set; } = [];
        /// <summary>The speakers defined in this conversation, including player and owner. Parsed from the m_SpeakerList or m_aSpeakerList property</summary>
        public ObservableCollectionExtended<SpeakerExtended> Speakers { get; set; }
        /// <summary>The entry (non-player) dialogue nodes in this conversation, in correct order</summary>
        public ObservableCollectionExtended<DialogueNodeExtended> EntryList { get; private set; }
        /// <summary>The reply (player) dialogue nodes in this conversation, in correct order</summary>
        public ObservableCollectionExtended<DialogueNodeExtended> ReplyList { get; private set; }
        /// <summary>The stage directions defined in this conversation</summary>
        public ObservableCollectionExtended<StageDirection> StageDirections { get; } = [];
        /// <summary>The scripted events defined for use by this BioConversation. The m_aScriptList property</summary>
        public ObservableCollectionExtended<NameReference> ScriptList { get; } = [];

        /// <summary>Reference to the WwiseBank export for this BioConversation</summary>
        public ExportEntry WwiseBank { get; set; }
        /// <summary>Reference to the matinee sequence for this BioConversation</summary>
        public IEntry Sequence { get; set; }
        /// <summary>Reference to the NonSpeaker FaceFXAnimset for this BioConversation</summary>
        public IEntry NonSpkrFFX { get; set; }

        /// <summary>
        /// Creates a ConversationExtended from a BioConversation export
        /// </summary>
        /// <param name="export">Export to parse properties from</param>
        public ConversationExtended(ExportEntry export)
        {
            Export = export;
            ConvName = export.ObjectName;
            BioConvo = export.GetProperties();
            Speakers = [];
            EntryList = [];
            ReplyList = [];
        }

        /// <summary>
        /// Copy constructor
        /// </summary>
        /// <param name="other">Conversation to copy properties from</param>
        public ConversationExtended(ConversationExtended other)
        {
            ConvName = other.ConvName;
            BioConvo = other.BioConvo;
            Export = other.Export;
            IsParsed = other.IsParsed;
            IsFirstParsed = other.IsFirstParsed;
            StartingList = other.StartingList;
            Speakers = other.Speakers;
            EntryList = other.EntryList;
            ReplyList = other.ReplyList;
            WwiseBank = other.WwiseBank;
            Sequence = other.Sequence;
            NonSpkrFFX = other.NonSpkrFFX;
            ScriptList.AddRange(other.ScriptList);
            StageDirections.AddRange(other.StageDirections);
        }

        /// <summary>
        /// Parses all conversation data from the export into this class instance
        /// </summary>
        /// <param name="tlkLookup">Lambda function used to perform TLK lookups</param>
        /// <param name="detailedParse">If true, a detailed parse will be performed. This parses additional properties, such as InterpData, for each node.</param>
        public void LoadConversation(Func<int, IMEPackage, string> tlkLookup = null, bool detailedParse = false)
        {
            ParseStartingList();
            ParseSpeakers();
            ParseEntryList(tlkLookup);
            ParseReplyList(tlkLookup);
            ParseScripts();
            ParseNSFFX();
            ParseSequence();
            ParseWwiseBank();
            ParseStageDirections(tlkLookup);
            IsFirstParsed = true;

            if (detailedParse)
            {
                DetailedParse();
            }
        }

        /// <summary>
        /// Performs a detailed parse of the BioConversation export and references. This primarily sets properties like
        /// FaceFX and InterpData on the individual <see cref="DialogueNodeExtended"/>s in the conversation.
        /// </summary>
        public void DetailedParse()
        {
            foreach (var spkr in Speakers)
            {
                spkr.FaceFX_Male = GetFaceFX(spkr.SpeakerID, true);
                spkr.FaceFX_Female = GetFaceFX(spkr.SpeakerID, false);
            }
            generateSpeakerTags();
            parseLinesInterpData();
            parseLinesFaceFX();
            parseLinesAudioStreams();
            parseLinesScripts();

            IsParsed = true;
        }

        /// <summary>
        /// Sets the <see cref="DialogueNodeExtended.SpeakerTag"/> property for each dialogue node in the conversation
        /// </summary>
        /// <remarks>Entry list, reply list, and speaker list should already be populated before calling</remarks>
        private void generateSpeakerTags()
        {
            foreach (var e in EntryList)
            {
                int spkridx = e.SpeakerIndex;
                var spkrtag = Speakers.FirstOrDefault(s => s.SpeakerID == spkridx);
                if (spkrtag != null)
                    e.SpeakerTag = spkrtag;
            }

            foreach (var r in ReplyList)
            {
                int spkridx = r.SpeakerIndex;
                var spkrtag = Speakers.FirstOrDefault(s => s.SpeakerID == spkridx);
                if (spkrtag != null)
                    r.SpeakerTag = spkrtag;
            }
        }

        /// <summary>
        /// Finds and sets the <see cref="DialogueNodeExtended.InterpData"/> for each dialogue node in the conversation
        /// </summary>
        /// <remarks>Entry list and reply list should already be populated before calling</remarks>
        private void parseLinesInterpData()
        {
            if (Sequence == null || Sequence.UIndex < 1)
                return;
            //Get sequence from convo
            //Get list of BioConvoStarts
            //Match to export id => SeqAct_Interp => Interpdata
            if (Sequence is ExportEntry)
            {
                var convStarts = GetConvNodeStarts();

                foreach (var entry in EntryList)
                {
                    try
                    {
                        entry.InterpData = ParseSingleNodeInterpData(entry, convStarts);
                    }
#if DEBUG
                    catch (Exception e)
#else
                    catch (Exception)
#endif
                    {
#if DEBUG
                        throw new Exception($"EntryList parse interpdata failed: {entry.NodeCount}", e);
#endif
                    }
                }

                foreach (var reply in ReplyList)
                {
                    try
                    {
                        reply.InterpData = ParseSingleNodeInterpData(reply, convStarts);
                    }
#if DEBUG
                    catch (Exception e)
#else
                    catch (Exception)
#endif
                    {
#if DEBUG
                        throw new Exception($"ReplyList parse interpdata failed: {reply.NodeCount}", e);
#endif
                    }
                }
            }
        }

        /// <summary>
        /// Sets the FaceFX line names for each dialogue node in the conversation
        /// </summary>
        /// <remarks>Entry list and reply list should already be populated before calling</remarks>
        private void parseLinesFaceFX()
        {
            foreach (var entry in EntryList)
            {
                if (!string.Equals(entry.Line, "No data", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.Line))
                {
                    entry.FaceFX_Female = $"FXA_{entry.LineStrRef}_F";
                    entry.FaceFX_Male = $"FXA_{entry.LineStrRef}_M";
                }
                else
                {
                    entry.FaceFX_Female = "None";
                    entry.FaceFX_Male = "None";
                }
            }

            foreach (var reply in ReplyList)
            {
                if (!string.Equals(reply.Line, "No data", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(reply.Line))
                {
                    reply.FaceFX_Female = $"FXA_{reply.LineStrRef}_F";
                    reply.FaceFX_Male = $"FXA_{reply.LineStrRef}_M";
                }
                else
                {
                    reply.FaceFX_Female = "None";
                    reply.FaceFX_Male = "None";
                }
            }
        }

        /// <summary>
        /// Maps the m_nNodeID of each BioSeqEvt_ConvNode in the conversation's matinee <see cref="Sequence"/> to that export.
        /// Build it once and pass it to <see cref="ParseSingleNodeInterpData"/> when looking up many nodes.
        /// </summary>
        /// <returns>The map, or null if <see cref="Sequence"/> is not an export</returns>
        public Dictionary<int, ExportEntry> GetConvNodeStarts()
        {
            if (Sequence is not ExportEntry sequence)
            {
                return null;
            }

            var seqobjs = sequence.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
            var convStarts = new Dictionary<int, ExportEntry>();
            if (seqobjs == null)
            {
                return convStarts;
            }
            foreach (var prop in seqobjs)
            {
                if (Sequence.FileRef.TryGetUExport(prop.Value, out var seqobj) && seqobj.ClassName == "BioSeqEvt_ConvNode")
                {
                    int key = seqobj.GetProperty<IntProperty>("m_nNodeID"); //ME3
                    if (!convStarts.ContainsKey(key))
                    {
                        convStarts.Add(key, seqobj);
                    }
                }
            }
            return convStarts;
        }

        /// <summary>
        /// Finds the InterpData export for a given DialogueNode
        /// </summary>
        /// <param name="node">Node to find InterpData for</param>
        /// <param name="convStarts">Dictionary of node <see cref="DialogueNodeExtended.ExportID"/> to SeqEvt_ConvNode exports. If null, this will be calculated.</param>
        /// <returns>InterpData export for node, null if not found</returns>
        public ExportEntry ParseSingleNodeInterpData(DialogueNodeExtended node, Dictionary<int, ExportEntry> convStarts = null)
        {
            if (Sequence == null || node == null || Sequence.UIndex < 1)
                return null;

            if (convStarts == null && Sequence is ExportEntry)
            {
                convStarts = GetConvNodeStarts();
            }

            //Match to export id => SeqAct_Interp => Interpdata
            node.ExportID = node.NodeProp.GetProp<IntProperty>("nExportID");
            if (node.ExportID != 0 && convStarts != null)
            {
                var convstart = convStarts.GetValueOrDefault(node.ExportID);
                if (convstart != null)
                {
                    // Find the interp data
                    var searchingExports = new List<ExportEntry> {convstart};
                    var seqActInterp = recursiveFindSeqActInterp(searchingExports, new List<ExportEntry>(), 10);
                    if (seqActInterp == null)
                    {
                        return null;
                    }

                    var varLinksProp = seqActInterp.GetProperty<ArrayProperty<StructProperty>>("VariableLinks");
                    if (varLinksProp != null)
                    {
                        foreach (var prop in varLinksProp)
                        {
                            var desc = prop.GetProp<StrProperty>("LinkDesc")?.Value; //ME3/ME2/ME1
                            if (desc == "Data") //ME3/ME1
                            {
                                var linkedVars = prop.GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables");
                                if (linkedVars != null && linkedVars.Count > 0)
                                {
                                    var datalink = linkedVars[0].Value;
                                    if (Sequence.FileRef.TryGetUExport(datalink, out var interpData))
                                    {
                                        return interpData;
                                    }
                                }
                                break;
                            }
                        }
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// Best-effort lightweight warm-up of the in-package StartConversation owner index.
        /// Only inspects StartConversation and BioConversation exports (does not scan all exports or open sibling files).
        /// </summary>
        public static void WarmOwnerTagCacheForPackage(IMEPackage pcc) => ConversationOwnerTagResolver.WarmPackageIndex(pcc);

        /// <summary>
        /// Invalidates cached owner tag data for a package (e.g. after edits or reloads).
        /// </summary>
        public static void InvalidateOwnerTagCache(IMEPackage pcc) => ConversationOwnerTagResolver.InvalidatePackage(pcc);

        /// <summary>
        /// Recursively searches a kismet sequence for an export of class SeqAct_Interp
        /// </summary>
        /// <param name="nodesToSearch">List of nodes to search</param>
        /// <param name="nodesSearched">List of nodes already visited</param>
        /// <param name="searchDepthRemaining">How many layers deep should be searched</param>
        /// <returns>Export of class SeqAct_Interp, or null if not found</returns>
        public ExportEntry recursiveFindSeqActInterp(List<ExportEntry> nodesToSearch, List<ExportEntry> nodesSearched, int searchDepthRemaining)
        {
            if (searchDepthRemaining <= 0)
                return null; // NOT FOUND, NO FURTHER SEARCH

            List<ExportEntry> nextNodesToSearch = new();
            foreach (var searchingExport in nodesToSearch)
            {
                if (nodesSearched.Contains(searchingExport))
                    continue; // Do not enumerate existing items we've found, if there's some sort of loop
                if (searchingExport.ClassName == "SeqAct_Interp")
                {
                    return searchingExport;
                }
                else
                {
                    nodesSearched.Add(searchingExport);
                }

                var outLinks = KismetHelper.GetOutputLinksOfNode(searchingExport);
                foreach(var outbound in outLinks)
                {
                    nextNodesToSearch.AddRange(outbound.Where(x => x.LinkedOp is ExportEntry).Select(x=>x.LinkedOp as ExportEntry));
                }
            }

            return recursiveFindSeqActInterp(nextNodesToSearch, nodesSearched, --searchDepthRemaining);
        }

        /// <summary>
        /// Finds the stream exports and sets the WwiseStream properties for each dialogue node in the conversation
        /// </summary>
        private void parseLinesAudioStreams()
        {
            try
            {
                if (Export.FileRef.Game is not (MEGame.LE1 or MEGame.ME1))
                {
                    var audioPackages = WwiseBank == null || WwiseBank.FileRef == Export.FileRef
                        ? new[] { Export.FileRef }
                        : new[] { Export.FileRef, WwiseBank.FileRef };
                    var streamLookup = new Dictionary<(int StrRef, bool IsMale), ExportEntry>();
                    foreach (var package in audioPackages)
                    {
                        foreach (var exp in package.Exports)
                        {
                            if (exp.ClassName != "WwiseStream")
                                continue;

                            IndexWwiseStreamName(exp.ObjectName.Name, exp, streamLookup);
                        }
                    }

                    foreach (var node in EntryList)
                    {
                        if (node.LineStrRef > 0)
                        {
                            node.WwiseStream_Female = streamLookup.GetValueOrDefault((node.LineStrRef, false));
                            node.WwiseStream_Male = streamLookup.GetValueOrDefault((node.LineStrRef, true));
                        }
                        else
                        {
                            node.WwiseStream_Female = null;
                            node.WwiseStream_Male = null;
                        }
                    }

                    foreach (var node in ReplyList)
                    {
                        if (node.LineStrRef > 0)
                        {
                            node.WwiseStream_Female = streamLookup.GetValueOrDefault((node.LineStrRef, false));
                            node.WwiseStream_Male = streamLookup.GetValueOrDefault((node.LineStrRef, true));
                        }
                        else
                        {
                            node.WwiseStream_Female = null;
                            node.WwiseStream_Male = null;
                        }
                    }
                }
            }
#if DEBUG
            catch (Exception e)
#else
            catch (Exception)
#endif
            {
#if DEBUG
                throw new Exception("Failure to parse wwisestreams for lines", e);
#endif
            }
        }

        private static readonly char[] WwiseStreamNameSeparators = ['_', ',', '.'];

        public static bool MatchesWwiseStreamStrRef(string name, int strRef, bool isMale)
        {
            if (string.IsNullOrEmpty(name) || strRef <= 0)
                return false;

            string genderToken = isMale ? "m" : "f";
            string[] parts = name.Split(WwiseStreamNameSeparators);
            for (int i = 1; i < parts.Length; i++)
            {
                if (parts[i].Equals(genderToken, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(parts[i - 1], NumberStyles.None, CultureInfo.InvariantCulture, out int parsedId)
                    && parsedId == strRef)
                {
                    return true;
                }
            }

            return false;
        }

        private static void IndexWwiseStreamName(string name, ExportEntry export, Dictionary<(int StrRef, bool IsMale), ExportEntry> lookup)
        {
            if (string.IsNullOrEmpty(name))
                return;

            string[] parts = name.Split(WwiseStreamNameSeparators);
            for (int i = 1; i < parts.Length; i++)
            {
                bool isMale;
                if (parts[i].Equals("m", StringComparison.OrdinalIgnoreCase))
                {
                    isMale = true;
                }
                else if (parts[i].Equals("f", StringComparison.OrdinalIgnoreCase))
                {
                    isMale = false;
                }
                else
                {
                    continue;
                }

                if (int.TryParse(parts[i - 1], NumberStyles.None, CultureInfo.InvariantCulture, out int strRef) && strRef > 0)
                {
                    lookup.TryAdd((strRef, isMale), export);
                }
            }
        }

        /// <summary>
        /// Parses each dialogue node's <see cref="DialogueNodeExtended.Script"/> property from the node's struct.
        /// Conversation entries, replies, and scripted events should be populated first
        /// </summary>
        /// <remarks>
        /// Will return early if <see cref="IsFirstParsed"/> is false and <see cref="ScriptList"/> is empty
        /// </remarks>
        /// <exception cref="Exception">Parse failure on script list</exception>
        private void parseLinesScripts()
        {
            if (IsFirstParsed || ScriptList.Count > 0)
            {
                try
                {
                    NameReference defaultScript = ScriptList.Count > 0 ? ScriptList[0] : (NameReference)"None";
                    foreach (var entry in EntryList)
                    {
                        var scriptidx = entry.NodeProp.GetProp<IntProperty>("nScriptIndex");
                        int idx = (scriptidx?.Value ?? -1) + 1;
                        entry.Script = idx >= 0 && idx < ScriptList.Count ? ScriptList[idx] : defaultScript;
                    }
                    foreach (var reply in ReplyList)
                    {
                        var scriptidx = reply.NodeProp.GetProp<IntProperty>("nScriptIndex");
                        int idx = (scriptidx?.Value ?? -1) + 1;
                        reply.Script = idx >= 0 && idx < ScriptList.Count ? ScriptList[idx] : defaultScript;
                    }
                }
#if DEBUG
                catch (Exception e)
#else
                catch (Exception)
#endif
                {
#if DEBUG
                    throw new Exception("Parse failure on script list", e);
#endif
                }
            }
        }

        /// <summary>
        /// Parses the <see cref="EntryList"/> collection from the export's m_EntryList property
        /// </summary>
        /// <param name="tlkLookup">Lambda function to use for TLK lookup</param>
        public void ParseEntryList(Func<int, IMEPackage, string> tlkLookup = null)
        {
            EntryList = new ObservableCollectionExtended<DialogueNodeExtended>();
            var entryprop = BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList");
            if (entryprop == null)
            {
                return;
            }

            int cnt = 0;

            foreach (StructProperty node in entryprop)
            {
                EntryList.Add(ParseSingleLine(node, cnt, false, tlkLookup));
                cnt++;
            }
        }

        /// <summary>
        /// Parses the <see cref="ReplyList"/> collection from the export's m_ReplyList property
        /// </summary>
        /// <param name="tlkLookup">Lambda function to use for TLK lookup</param>
        public void ParseReplyList(Func<int, IMEPackage, string> tlkLookup = null)
        {
            ReplyList = new ObservableCollectionExtended<DialogueNodeExtended>();
            var replyprop = BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList"); //ME3
            if (replyprop != null)
            {
                int cnt = 0;
                foreach (StructProperty node in replyprop)
                {
                    ReplyList.Add(ParseSingleLine(node, cnt, true, tlkLookup));
                    cnt++;
                }
            }
        }

        /// <summary>
        /// Creates a single <see cref="DialogueNodeExtended"/> from a node's StructProperty
        /// </summary>
        /// <param name="node">StructProperty of dialogue node, must be BioDialogReplyNode or BioDialogEntryNode</param>
        /// <param name="count">The array index of this node</param>
        /// <param name="isReply">True if node is reply (player) node, false if entry (non-player) node</param>
        /// <param name="tlkLookupFunc">Lambda function used to perform TLK lookups</param>
        /// <returns>New dialogue node created from the struct values</returns>
        /// <exception cref="Exception">Parse failed, likely on property lookup</exception>
        public DialogueNodeExtended ParseSingleLine(StructProperty node, int count, bool isReply, Func<int, IMEPackage, string> tlkLookupFunc = null)
        {
            int linestrref = 0;
            int spkridx = -2;
            int cond = -1;
            int param = 0;
            int transitionParam = 0;
            string line = "Unknown Reference";
            int stevent = -1;
            bool bcond = false;
            EReplyTypes eReply = EReplyTypes.REPLY_STANDARD;
            int listenerIdx = -3;
            try
            {
                linestrref = node.GetProp<StringRefProperty>("srText")?.Value ?? 0;
                line = tlkLookupFunc?.Invoke(linestrref, Export.FileRef);
                cond = node.GetProp<IntProperty>("nConditionalFunc")?.Value ?? -1;
                param = node.GetProp<IntProperty>("nConditionalParam")?.Value ?? 0;
                stevent = node.GetProp<IntProperty>("nStateTransition")?.Value ?? -1;
                transitionParam = node.GetProp<IntProperty>("nStateTransitionParam")?.Value ?? 0;
                bcond = node.GetProp<BoolProperty>("bFireConditional");
                if (isReply)
                {
                    if (node.GetProp<EnumProperty>("ReplyType") is { } replyTypeProp)
                    {
                        Enum.TryParse(replyTypeProp.Value.Name, out eReply);
                    }
                }
                else
                {
                    spkridx = node.GetProp<IntProperty>("nSpeakerIndex");
                }

                listenerIdx = node.GetProp<IntProperty>("nListenerIndex")?.Value ?? -3;
                return new DialogueNodeExtended(node, isReply, count, spkridx, linestrref, line, bcond, cond, stevent, eReply, param, transitionParam)
                {
                    Listener = listenerIdx
                };
            }
            catch (Exception e)
            {
                if (LegendaryExplorerCoreLib.IsDebug)
                {
                    throw new Exception($"List Parse failed: N{count} Reply?:{isReply}, {linestrref}, {line}, {cond}, {stevent}, {transitionParam}, {bcond}, {eReply}", e);  //Note some convos don't have replies.
                }
                return new DialogueNodeExtended(node, isReply, count, spkridx, linestrref, line, bcond, cond, stevent, eReply, param, transitionParam)
                {
                    Listener = listenerIdx
                };
            }
        }

        /// <summary>
        /// Parses the <see cref="StartingList"/> dictionary from the m_StartingList ArrayProperty in the export
        /// </summary>
        public void ParseStartingList()
        {
            StartingList = new SortedDictionary<int, int>();
            var prop = Export.GetProperty<ArrayProperty<IntProperty>>("m_StartingList"); //ME1/ME2/ME3
            if (prop != null)
            {
                int pos = 0;
                foreach (var sl in prop)
                {
                    StartingList.Add(pos, sl.Value);
                    pos++;
                }
            }
        }

        /// <summary>
        /// Populates the <see cref="Speakers"/> collection from the speaker list ArrayProperty in the export
        /// </summary>
        public void ParseSpeakers()
        {
            Speakers = new ObservableCollectionExtended<SpeakerExtended>
            {
                new SpeakerExtended(-1, "owner", null, null, 0, "No data"),
                new SpeakerExtended(-2, "player", null, null, 125303, "\"Shepard\"")
            };
            try
            {
                if (!Export.FileRef.Game.IsGame3())
                {
                    var s_speakers = BioConvo.GetProp<ArrayProperty<StructProperty>>("m_SpeakerList");
                    if (s_speakers != null)
                    {
                        for (int id = 0; id < s_speakers.Count; id++)
                        {
                            var speakerTag = s_speakers[id].GetProp<NameProperty>("sSpeakerTag")?.Value ?? default;
                            var spkr = new SpeakerExtended(id, speakerTag);
                            Speakers.Add(spkr);
                        }
                    }
                }
                else
                {
                    var a_speakers = BioConvo.GetProp<ArrayProperty<NameProperty>>("m_aSpeakerList");
                    if (a_speakers != null)
                    {
                        int id = 0;
                        foreach (NameProperty n in a_speakers)
                        {
                            var spkr = new SpeakerExtended(id, n.Value);
                            Speakers.Add(spkr);
                            id++;
                        }
                    }
                }
            }
#if DEBUG
            catch (Exception e)
#else
            catch (Exception)
#endif
            {
#if DEBUG
                throw new Exception("Speaker List Parse failed", e);
#endif
            }
        }

        /// <summary>
        /// Populates the <see cref="ScriptList"/> property from the scripted events defined in the export
        /// </summary>
        public void ParseScripts()
        {
            ScriptList.ClearEx();
            ScriptList.Add("None");
            if (Export.FileRef.Game.IsGame3())
            {
                var a_scripts = BioConvo.GetProp<ArrayProperty<NameProperty>>("m_aScriptList");
                if (a_scripts != null)
                {
                    foreach (var scriptprop in a_scripts)
                    {
                        var scriptname = scriptprop.Value;
                        ScriptList.Add(scriptname);
                    }
                }
            }
            else
            {
                var a_sscripts = BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ScriptList");
                if (a_sscripts != null)
                {
                    foreach (var scriptprop in a_sscripts)
                    {
                        var s = scriptprop.GetProp<NameProperty>("sScriptTag");
                        if (s != null)
                        {
                            ScriptList.Add(s.Value);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Sets this object's <see cref="NonSpkrFFX"/> property based on the contents of the export
        /// </summary>
        public void ParseNSFFX()
        {
            string propname = "m_pNonSpeakerFaceFXSet";
            if (Export.FileRef.Game.IsGame1())
            {
                propname = "m_pConvFaceFXSet";
            }

            var seq = BioConvo.GetProp<ObjectProperty>(propname);
            if (seq != null)
            {
                NonSpkrFFX = Export.FileRef.GetEntry(seq.Value);
            }
            else
            {
                NonSpkrFFX = null;
            }
        }
        /// <summary>
        /// Sets this object's <see cref="WwiseBank"/> property based on the contents of the export
        /// </summary>
        public void ParseWwiseBank() => ParseWwiseBank(null);

        public void ParseWwiseBank(PackageCache packageCache)
        {
            WwiseBank = null;
            if (!Export.FileRef.Game.IsGame1())
            {
                try
                {
                    using var ownedCache = packageCache == null ? new PackageCache { AlwaysOpenFromDisk = false } : null;
                    packageCache ??= ownedCache;

                    ExportEntry Resolve(IEntry entry) => entry switch
                    {
                        ExportEntry export => export,
                        ImportEntry import => EntryImporter.ResolveImport(import, packageCache),
                        _ => null
                    };

                    var eventSources = new List<(IMEPackage Package, ArrayProperty<ObjectProperty> Events)>();
                    foreach (int speaker in new[] { -1, -2, 0 })
                    {
                        var faceFX = Resolve(GetFaceFX(speaker, true));
                        if (faceFX != null)
                            eventSources.Add((faceFX.FileRef, faceFX.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues")));
                    }
                    eventSources.Add((Export.FileRef, Export.GetProperty<ArrayProperty<ObjectProperty>>("m_aMaleSoundObjects")));

                    foreach (var (package, events) in eventSources)
                    {
                        if (events == null)
                            continue;
                        foreach (var eventRef in events)
                        {
                            var audioEvent = Resolve(package.GetEntry(eventRef.Value));
                            if (audioEvent?.ClassName != "WwiseEvent")
                                continue;

                            int bankIndex = 0;
                            if (Export.Game.IsGame3())
                                bankIndex = audioEvent.GetProperty<StructProperty>("Relationships")?.GetProp<ObjectProperty>("Bank")?.Value ?? 0;
                            else if (Export.Game == MEGame.ME2)
                                bankIndex = audioEvent.GetBinaryData<WwiseEvent>().Links
                                    .SelectMany(link => link.WwiseBanks).FirstOrDefault(index => index != 0);
                            else if (Export.Game == MEGame.LE2)
                                bankIndex = audioEvent.GetProperty<ArrayProperty<StructProperty>>("References")?.FirstOrDefault()
                                    ?.GetProp<StructProperty>("Relationships")?.GetProp<ObjectProperty>("Bank")?.Value ?? 0;

                            // Indices belong to the resolved event's package, which may differ from
                            // both the conversation and FaceFX packages. Banks can be imports too.
                            var bank = Resolve(audioEvent.FileRef.GetEntry(bankIndex));
                            if (bank?.ClassName == "WwiseBank")
                            {
                                WwiseBank = bank;
                                // Detach WwiseBank's package from the temporary cache before disposing ownedCache
                                // so WwiseBank.FileRef remains usable by parseLinesAudioStreams and callers.
                                if (ownedCache != null && bank.FileRef != null && !ReferenceEquals(bank.FileRef, Export.FileRef))
                                {
                                    DetachPackageFromCache(ownedCache, bank.FileRef);
                                }
                                return;
                            }
                        }
                    }
                }
#if DEBUG
                catch (Exception e)
#else
                catch (Exception)
#endif
                {
#if DEBUG
                    throw new Exception($"WwiseBank Parse Failed. {ConvName}", e);
#endif
                }
            }
        }

        private static void DetachPackageFromCache(PackageCache cache, IMEPackage package)
        {
            foreach (var kvp in cache.Cache)
            {
                if (ReferenceEquals(kvp.Value, package))
                {
                    cache.Cache.TryRemove(kvp.Key, out _);
                    break;
                }
            }
        }

        /// <summary>
        /// Sets this object's <see cref="Sequence"/> property based on the contents of the export
        /// </summary>
        public void ParseSequence()
        {
            string propname = "MatineeSequence";
            if (Export.FileRef.Game.IsGame1())
            {
                propname = "m_pEvtSystemSeq";
            }

            var seq = BioConvo.GetProp<ObjectProperty>(propname);
            if (seq != null)
            {
                Sequence = Export.FileRef.GetEntry(seq.Value);
                if (Sequence is ImportEntry sequenceImport)
                {
                    using var resolveCache = new PackageCache { AlwaysOpenFromDisk = false };
                    Sequence = EntryImporter.ResolveImport(sequenceImport, resolveCache);
                    if (Sequence?.FileRef != null && !ReferenceEquals(Sequence.FileRef, Export.FileRef))
                    {
                        DetachPackageFromCache(resolveCache, Sequence.FileRef);
                    }
                }
            }
            else
            {
                Sequence = null;
            }
        }

        /// <summary>
        /// Attempts to resolve the owner tag from the StartConversation sequence node.
        /// Updates the owner speaker's FriendlyName with the resolved tag.
        /// </summary>
        public void ResolveOwnerTag()
        {
            var ownerSpeaker = Speakers.FirstOrDefault(s => s.SpeakerID == -1);
            if (ownerSpeaker == null)
                return;

            try
            {
                string ownerTag = null;

                if (Sequence is ExportEntry sequenceExport && sequenceExport.FileRef != null && !ReferenceEquals(sequenceExport.FileRef, Export.FileRef))
                {
                    ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                        sequenceExport.FileRef,
                        Export.ObjectName.Instanced,
                        allowSiblingFileScan: false,
                        out ownerTag);
                }

                if (string.IsNullOrEmpty(ownerTag))
                {
                    ConversationOwnerTagResolver.TryGetOwnerTagForConversation(
                        Export.FileRef,
                        Export.ObjectName.Instanced,
                        allowSiblingFileScan: true,
                        out ownerTag);
                }

                if (!string.IsNullOrEmpty(ownerTag))
                {
                    ownerSpeaker.FriendlyName = ownerTag;
                }
            }
            catch
            {
                // Silently fail - owner resolution is best-effort
            }
        }

        /// <summary>
        /// Resolves the owner tag from a StartConversation sequence action by examining its Owner variable link.
        /// </summary>
        public static string ResolveOwnerFromStartConv(ExportEntry startConvNode) =>
            ConversationOwnerTagResolver.ResolveOwnerFromStartConv(startConvNode);

        /// <summary>
        /// Resolves the "Owner" actor tag from any export that is part of a BioConversation or InterpData/Sequence tree.
        /// </summary>
        public static string ResolveOwnerTagFromExport(ExportEntry export)
        {
            ConversationOwnerTagResolver.TryGetOwnerTagForExport(export, allowSiblingFileScan: true, out var ownerTag);
            return ownerTag;
        }

        /// <summary>
        /// Checks the in-package index and cache for an owner tag without performing disk I/O.
        /// Returns true if the result is definitive (even if the resolved tag is null), or false if a background sibling scan is needed.
        /// </summary>
        public static bool TryGetCachedOwnerTag(ExportEntry export, out string ownerTag) =>
            ConversationOwnerTagResolver.TryGetOwnerTagForExport(export, allowSiblingFileScan: false, out ownerTag);

        /// <summary>
        /// Populates the <see cref="StageDirections"/> property from the m_aStageDirections property in the export.
        /// This property only exists in Game 3.
        /// </summary>
        /// <param name="tlkLookup">Lambda function used to perform TLK lookups</param>
        /// <exception cref="Exception">Unable to parse stage direction</exception>
        public void ParseStageDirections(Func<int, IMEPackage, string> tlkLookup = null)
        {
            StageDirections.ClearEx();
            if (Export.FileRef.Game.IsGame3())
            {
                var dprop = BioConvo.GetProp<ArrayProperty<StructProperty>>("m_aStageDirections"); //ME3 Only not in ME1/2
                if (dprop != null)
                {
                    foreach (var direction in dprop)
                    {
                        int strref = 0;
                        string line = "No data";
                        string action = "None";
                        try
                        {
                            var strrefprop = direction.GetProp<StringRefProperty>("srStrRef");
                            if (strrefprop != null)
                            {
                                strref = strrefprop.Value;
                                line = tlkLookup?.Invoke(strref, Export.FileRef);
                            }
                            var actionprop = direction.GetProp<StrProperty>("sText");
                            if (actionprop != null)
                            {
                                action = actionprop.Value;
                            }
                            StageDirections.Add(new StageDirection(strref, line, action));
                        }
#if DEBUG
                        catch (Exception e)
#else
                        catch (Exception)
#endif
                        {
#if DEBUG
                            throw new Exception($"stage directions parse failed {ConvName}", e);
#endif
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Gets the FaceFXAnimset entry from the export for a given speaker ID
        /// </summary>
        /// <param name="speakerID">ID of speaker to get animset for. -1 = Owner, -2 = Player</param>
        /// <param name="isMale">If true, get the male animset, otherwise get the female animset</param>
        public IEntry GetFaceFX(int speakerID, bool isMale = false)
        {
            string ffxPropName = "m_aFemaleFaceSets"; //ME2/M£3
            if (isMale)
            {
                ffxPropName = "m_aMaleFaceSets";
            }
            var ffxList = BioConvo.GetProp<ArrayProperty<ObjectProperty>>(ffxPropName);
            int speakerIdx = speakerID + 2;
            if (ffxList != null && speakerIdx >= 0 && speakerIdx < ffxList.Count)
            {
                return Export.FileRef.GetEntry(ffxList[speakerIdx].Value);
            }
            else
            {
                SpeakerExtended speaker = Speakers.FirstOrDefault(candidate => candidate.SpeakerID == speakerID);
                if (!Export.Game.IsGame3() || !Export.ObjectNameString.EndsWith("_dlg", StringComparison.OrdinalIgnoreCase) || speaker is null)
                {
                    return null;
                }
                // Some conversations in Game3 don't have the m_aFaceSets properties. This is a workaround.
                var fxaName = $"FXA_{Export.ObjectNameString[..^4]}_{speaker.SpeakerName}_{(isMale ? 'M' : 'F')}";
                foreach (var entry in Export.FileRef.Exports)
                {
                    if (string.Equals(entry.ObjectName, fxaName, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Serializes the <see cref="StartingList"/>, <see cref="EntryList"/>, <see cref="ReplyList"/>, and <see cref="Speakers"/> list
        /// to a StructProperty, optionally written to the conversation export
        /// </summary>
        /// <param name="commitToExport">If true, serialized StructProperty will be written to the export</param>
        public void SerializeNodes(bool commitToExport = true)
        {
            AutoGenerateSpeakerArrays();
            var newstartlist = new ArrayProperty<IntProperty>("m_StartingList");
            foreach ((var _, int value) in StartingList)
            {
                newstartlist.Add(value);
            }

            var newentryList = new ArrayProperty<StructProperty>("m_EntryList");
            foreach (var entry in EntryList.OrderBy(entry => entry.NodeCount))
            {
                newentryList.Add(entry.NodeProp);
            }
            var newreplyList = new ArrayProperty<StructProperty>("m_ReplyList");
            foreach (var reply in ReplyList.OrderBy(reply => reply.NodeCount))
            {
                newreplyList.Add(reply.NodeProp);
            }

            if (Export.Game.IsGame3())
            {
                var newSpeakerList = new ArrayProperty<NameProperty>( "m_aSpeakerList");
                foreach (var speaker in Speakers.OrderBy(x => x.SpeakerID))
                {
                    if (speaker.SpeakerID < 0)
                        continue; // They don't belong here
                    newSpeakerList.Add(new NameProperty(speaker.SpeakerNameRef));
                }
                BioConvo.AddOrReplaceProp(newSpeakerList);
            }
            else
            {
                var newSpeakerList = new ArrayProperty<StructProperty>("m_SpeakerList");
                foreach (var speaker in Speakers.OrderBy(x => x.SpeakerID))
                {
                    if (speaker.SpeakerID < 0)
                        continue; // They don't belong here
                    PropertyCollection ssProps = new PropertyCollection();
                    ssProps.Add(new NameProperty(speaker.SpeakerNameRef, "sSpeakerTag"));
                    var speakerStruct = new StructProperty("BioDialogSpeaker", ssProps);
                    newSpeakerList.Add(speakerStruct);
                }

                if (newSpeakerList.Count > 0)
                {
                    BioConvo.AddOrReplaceProp(newSpeakerList);
                }
                else
                {
                    BioConvo.RemoveNamedProperty(newSpeakerList.Name); // This ensures this property is removed so it reserializes the same as vanilla
                }
            }

            if (newstartlist.Count > 0)
            {
                BioConvo.AddOrReplaceProp(newstartlist);
            }
            else
            {
                BioConvo.RemoveNamedProperty(newstartlist.Name);
            }

            if (newentryList.Count > 0)
            {
                BioConvo.AddOrReplaceProp(newentryList);
            }
            else
            {
                BioConvo.RemoveNamedProperty(newentryList.Name);
            }

            if (newreplyList.Count > 0)
            {
                BioConvo.AddOrReplaceProp(newreplyList);
            }
            else
            {
                BioConvo.RemoveNamedProperty(newreplyList.Name);
            }

            if (commitToExport)
                Export.WriteProperties(BioConvo);
        }

        /// <summary>
        /// Traverses the conversation graph, setting the aSpeakerList ArrayProperty for each starting node
        /// </summary>
        /// <remarks>
        /// Properties are set in the node's <see cref="DialogueNodeExtended.NodeProp"/>
        /// </remarks>
        /// <returns>True if conversation has looping paths, false otherwise</returns>
        public bool AutoGenerateSpeakerArrays()
        {
            bool hasLoopingPaths = false;

            // Set blank speakers/listeners (each node gets its own ArrayProperty instance)
            var entriesByCount = new Dictionary<int, DialogueNodeExtended>(EntryList.Count);
            foreach (var dnode in EntryList)
            {
                dnode.NodeProp.Properties.AddOrReplaceProp(new ArrayProperty<IntProperty>("aSpeakerList"));
                entriesByCount.TryAdd(dnode.NodeCount, dnode);
            }

            var repliesByCount = new Dictionary<int, DialogueNodeExtended>(ReplyList.Count);
            foreach (var rnode in ReplyList)
            {
                repliesByCount.TryAdd(rnode.NodeCount, rnode);
            }

            // Traverse conversation graph using 3-color DFS (0=unvisited, 1=on current path, 2=finished)
            // so converging DAG branches do not falsely report cycles.
            foreach (int entryIndex in StartingList.Values)
            {
                if (!entriesByCount.TryGetValue(entryIndex, out var startNode))
                {
                    continue;
                }

                var aSpkrs = new SortedSet<int>();
                var visitState = new Dictionary<DialogueNodeExtended, byte>();
                var stack = new Stack<(DialogueNodeExtended Node, List<DialogueNodeExtended> Children, int NextChildIndex)>();

                List<DialogueNodeExtended> GetChildren(DialogueNodeExtended node)
                {
                    var children = new List<DialogueNodeExtended>();
                    if (node.IsReply)
                    {
                        var entryLinks = node.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                        if (entryLinks != null)
                        {
                            foreach (var r in entryLinks)
                            {
                                if (entriesByCount.TryGetValue(r.Value, out var targetEntry))
                                {
                                    children.Add(targetEntry);
                                }
                            }
                        }
                    }
                    else
                    {
                        var replyLinks = node.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
                        if (replyLinks != null)
                        {
                            foreach (var e in replyLinks)
                            {
                                int replyIndex = e.GetProp<IntProperty>("nIndex")?.Value ?? 0;
                                if (repliesByCount.TryGetValue(replyIndex, out var targetReply))
                                {
                                    children.Add(targetReply);
                                }
                            }
                        }
                    }
                    return children;
                }

                aSpkrs.Add(startNode.SpeakerIndex);
                visitState[startNode] = 1;
                stack.Push((startNode, GetChildren(startNode), 0));

                while (stack.Count > 0)
                {
                    var top = stack.Pop();
                    if (top.NextChildIndex < top.Children.Count)
                    {
                        var child = top.Children[top.NextChildIndex];
                        stack.Push((top.Node, top.Children, top.NextChildIndex + 1));

                        if (visitState.TryGetValue(child, out byte state))
                        {
                            if (state == 1)
                            {
                                hasLoopingPaths = true;
                            }
                        }
                        else
                        {
                            if (!child.IsReply)
                            {
                                aSpkrs.Add(child.SpeakerIndex);
                            }
                            visitState[child] = 1;
                            stack.Push((child, GetChildren(child), 0));
                        }
                    }
                    else
                    {
                        visitState[top.Node] = 2;
                    }
                }

                var newaSpkr = new ArrayProperty<IntProperty>("aSpeakerList");
                foreach (var a in aSpkrs)
                {
                    newaSpkr.Add(a);
                }
                startNode.NodeProp.Properties.AddOrReplaceProp(newaSpkr);
            }
            return hasLoopingPaths;
        }

#pragma warning disable
        public event PropertyChangedEventHandler PropertyChanged;
#pragma warning restore
    }
}
