using LegendaryExplorer.Dialogs;
using LegendaryExplorer.DialogueEditor.DialogueEditorExperiments;
using LegendaryExplorer.Tools.Dialogue_Editor.DialogueEditorExperiments;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.Dialogue_Editor;
using LegendaryExplorer.Tools.FaceFXEditor;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.ObjectReferenceViewer;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.Soundplorer;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.UnrealExtensions.Classes;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorer.Packages;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using GongSolutions.Wpf.DragDrop;
using Newtonsoft.Json;
using Piccolo;
using Piccolo.Event;
using Piccolo.Nodes;
using Microsoft.WindowsAPICodePack.Dialogs;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using LegendaryExplorerCore.Sound.Wwise;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using static LegendaryExplorer.Tools.TlkManagerNS.TLKManagerWPF;
using Key = System.Windows.Input.Key;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using LegendaryExplorer.SharedUI.Controls;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using MessageBoxResult = System.Windows.MessageBoxResult;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using WindowStartupLocation = System.Windows.WindowStartupLocation;

namespace LegendaryExplorer.DialogueEditor
{
    /// <summary>
    /// Interaction logic for DialogueEditorWindow.xaml
    /// </summary>
    public partial class DialogueEditorWindow : WPFBase, IRecents, IDropTarget
    {
        private static readonly System.Windows.Data.IValueConverter ReplyCategoryBrushConverter = new ReplyCategoryToBrushConverter();
        private static readonly System.Windows.Data.IValueConverter ReplyCategoryDisplayConverter = new ReplyCategoryToDisplayConverter();
        #region Declarations
        private struct SaveData
        {
            public int index;
            public float X;
            public float Y;

            public SaveData(int i) : this()
            {
                index = i;
            }
        }

        private static bool TryParseCameraOrigin(string text, out CameraOrigin origin)
        {
            origin = default;
            string[] values = text?.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];
            if (values.Length != 6
                || !values.All(value => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
            {
                return false;
            }

            float[] parsed = values.Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            origin = new CameraOrigin(new Vector3(parsed[0], parsed[1], parsed[2]), new Vector3(parsed[3], parsed[4], parsed[5]));
            return true;
        }

        private bool TryResolveCrossEditorCameraOrigin(
            CrossEditorCameraOriginSelection selection,
            out CameraOrigin origin)
        {
            origin = default;
            if (selection?.Recenter != true)
            {
                return false;
            }
            if (selection.Mode == CameraAnchorMode.ManualOrigin)
            {
                origin = selection.ManualOrigin;
                return true;
            }
            if (selection.Mode == CameraAnchorMode.StageBoneOrigin)
            {
                origin = selection.ManualOrigin;
                return true;
            }
            if (selection.DestinationNode == null)
            {
                MessageBox.Show("Select a destination conversation node for actor-based camera origin resolution.",
                    "Camera Origin Unavailable",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var context = new CameraActorAnchorContext(SelectedConv, selection.DestinationNode,
                SelectedSpeakerList.Select(speaker => speaker.SpeakerName).ToArray());
            ActorSceneStatePath[] paths = CameraActorSceneStateResolver.ResolvePaths(context, selection.ActorTags)
                .Where(path => selection.ActorTags.All(path.ActorTransforms.ContainsKey))
                .ToArray();
            if (paths.Length == 0)
            {
                MessageBoxResult useStage = MessageBox.Show(this,
                    $"No matching TrackMove or initial actor transform was found for: {string.Join(", ", selection.ActorTags)}.{Environment.NewLine}{Environment.NewLine}Use a linked BioStage bone origin instead?",
                    "Actor Transform Not Found", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (useStage == MessageBoxResult.Yes)
                {
                    if (TrySelectCrossEditorStageOrigin(selection.DestinationNode, out origin, true))
                    {
                        selection.Mode = CameraAnchorMode.StageBoneOrigin;
                        selection.ManualOrigin = origin;
                        return true;
                    }
                }
                return false;
            }

            ActorSceneStatePath path = paths[0];
            if (paths.Skip(1).Any(candidate =>
                    !CameraActorAnchorResolver.HaveEquivalentTransforms(path, candidate, selection.ActorTags)))
            {
                var choices = paths
                    .GroupBy(FormatActorPathChoice, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
                string selectedChoice = StringSelectorDialog.GetValue(this,
                    "Incoming conversation paths resolve different actor transforms. Choose the path used for camera re-centering.",
                    "Choose Actor Transform Path", choices.Keys);
                if (string.IsNullOrEmpty(selectedChoice) || !choices.TryGetValue(selectedChoice, out path))
                {
                    return false;
                }
            }

            ActorAnchorResolution resolution = CameraActorAnchorResolver.Resolve(path, selection.ActorTags, selection.PrimaryActorTag);
            if (resolution == null)
            {
                return false;
            }
            origin = resolution.Origin;
            return true;
        }

        private bool TrySelectCrossEditorStageOrigin(DialogueNodeExtended destinationNode, out CameraOrigin origin,
            bool showErrors, string actorLabel = null)
        {
            ExportEntry contextExport = destinationNode?.InterpData ?? SelectedConv?.Export;
            bool resolved = StageBoneOriginResolver.TrySelectOrigin(this, Pcc, contextExport, SelectedConv,
                out origin, out string message, actorLabel);
            if (!resolved && showErrors && !string.IsNullOrWhiteSpace(message))
            {
                MessageBox.Show(this, message, "Stage Origin Unavailable", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return resolved;
        }

        private static string FormatActorPathChoice(ActorSceneStatePath path) =>
            $"{path.PathId} | " + string.Join("; ", path.ActorTransforms.Values.Select(transform =>
                $"{transform.ActorTag}: ({transform.Location.X:0.##}, {transform.Location.Y:0.##}, {transform.Location.Z:0.##}) from {transform.SourceDescription}"));

        private enum ESaveViewMode
        {
            AutoSave,
            ManualSave,
            AutoGenerate
        }

        private enum ELayoutMode
        {
            Column,
            Waterfall,
            AdvancedColumn
        }

        internal enum CloneInsertionPosition
        {
            Top,
            SecondTop,
            ThirdTop,
            ThirdBottom,
            SecondBottom,
            Bottom
        }

        internal enum SpeakerNodeCloneInsertionPosition
        {
            AboveClone,
            BelowClone,
            TopOfList,
            BottomOfList
        }

        internal sealed class CloneDialogueNodeOptions
        {
            internal bool CloneLinks { get; init; }
            internal int LinkInsertionIndex { get; init; }
            internal bool CloneStartNode { get; init; }
            internal int StartInsertionIndex { get; init; }
            internal List<DiagEdEdge> InputEdges { get; init; } = [];
            internal int? NodeInsertionIndex { get; init; }
            internal SpeakerExtended ReplacementSpeaker { get; init; }
        }

        private sealed class BulkCloneIncomingLinkSnapshot
        {
            internal DialogueNodeExtended SourceNode { get; init; }
            internal int MatchingTargetOrdinal { get; init; }
            internal Property SourceLinkProperty { get; init; }
        }

        private sealed class BulkCloneStartLinkSnapshot
        {
            internal int MatchingTargetOrdinal { get; init; }
        }

        private sealed class CrossEditorParticipantOption
        {
            internal SpeakerExtended Speaker { get; init; }
            internal bool KeepSource { get; init; }
            internal string DisplayName { get; init; }

            public override string ToString() => DisplayName;
        }

        private sealed class CrossEditorParticipantSelection
        {
            internal CrossEditorParticipantOption Speaker { get; init; }
            internal CrossEditorParticipantOption Listener { get; init; }
            internal CrossEditorCopyMode CopyMode { get; init; }
            internal CrossEditorCameraOriginSelection CameraOrigin { get; init; }
        }

        private sealed class CrossEditorCameraOriginSelection
        {
            internal bool Recenter { get; init; }
            internal CameraAnchorMode Mode { get; set; }
            internal DialogueNodeExtended DestinationNode { get; init; }
            internal CameraOrigin ManualOrigin { get; set; }
            internal string[] ActorTags { get; init; } = [];
            internal string PrimaryActorTag { get; init; }
        }

        private sealed record CrossEditorNodeOption(DialogueNodeExtended Node, string DisplayName)
        {
            public override string ToString() => DisplayName;
        }

        private sealed class CrossEditorCopySelection
        {
            internal CrossEditorCopyMode CopyMode { get; init; }
            internal Dictionary<int, CrossEditorParticipantOption> Participants { get; init; } = [];
        }

        private sealed class CrossEditorBranchCopyResult
        {
            internal Dictionary<DialogueNodeExtended, DialogueNodeExtended> CopiedNodes { get; } = [];
            internal HashSet<ExportEntry> ImportedInterpData { get; } = [];
            internal List<EntryStringPair> RelinkResults { get; } = [];
        }

        private enum CrossEditorCopyMode
        {
            SingleNode,
            ForwardBranch,
            EntireBranch
        }

        private readonly ConvGraphEditor graphEditor;
        public ObservableCollectionExtended<IEntry> FFXAnimsets { get; } = new();
        public ObservableCollectionExtended<ConversationExtended> Conversations { get; } = new();

        private string _conversationsFilterText = string.Empty;
        public string ConversationsFilterText
        {
            get => _conversationsFilterText;
            private set => SetProperty(ref _conversationsFilterText, value);
        }

        private void ConversationsSearchBox_TextChanged(LegendaryExplorer.SharedUI.Controls.SearchBox sender, string newText)
        {
            ConversationsFilterText = newText?.Trim() ?? string.Empty;
        }
        public ExportEntry CurrentLoadedExport;
        public ObservableCollectionExtended<SpeakerExtended> SelectedSpeakerList { get; } = new();
        public ObservableCollectionExtended<SpeakerExtended> ListenersList { get; } = new();
        public ObservableCollectionExtended<TreeViewEntry> InterpDataTreeNodes { get; } = new();
        private ExportEntry loadedInterpDataEditorExport;
        public ObservableCollectionExtended<ReplyChoiceNode> InlineLinkEditorLinks { get; } = new();
        private DialogueNodeExtended _SelectedDialogueNode;
        public DialogueNodeExtended SelectedDialogueNode
        {
            get => _SelectedDialogueNode;
            set
            {
                if (ReferenceEquals(_SelectedDialogueNode, value))
                {
                    return;
                }

                if (_SelectedDialogueNode != null)
                {
                    _SelectedDialogueNode.PropertyChanged -= NodePropertyChanged;
                }

                if (SetProperty(ref _SelectedDialogueNode, value) && _SelectedDialogueNode != null)
                {
                    _SelectedDialogueNode.PropertyChanged += NodePropertyChanged;
                }
            }
        }

        internal Dictionary<string, (bool checksExpanded, bool transitionsExpanded, bool matineeExpanded)> PlotSectionStates { get; } = new();

        private static List<DialogueNodeExtended> GetCrossEditorNodesToCopy(
            ConversationExtended sourceConversation,
            DialogueNodeExtended sourceNode,
            CrossEditorCopyMode copyMode)
        {
            if (copyMode == CrossEditorCopyMode.SingleNode)
            {
                return [sourceNode];
            }

            var allNodes = sourceConversation.EntryList.Concat(sourceConversation.ReplyList).ToList();
            var outgoing = allNodes.ToDictionary(node => node, node => GetOutgoingDialogueNodes(sourceConversation, node));
            Dictionary<DialogueNodeExtended, List<DialogueNodeExtended>> incoming = null;
            if (copyMode == CrossEditorCopyMode.EntireBranch)
            {
                incoming = allNodes.ToDictionary(node => node, _ => new List<DialogueNodeExtended>());
                foreach ((DialogueNodeExtended node, List<DialogueNodeExtended> targets) in outgoing)
                {
                    foreach (DialogueNodeExtended target in targets)
                    {
                        incoming[target].Add(node);
                    }
                }
            }

            var result = new List<DialogueNodeExtended>();
            var visited = new HashSet<DialogueNodeExtended>();
            var pending = new Queue<DialogueNodeExtended>();
            pending.Enqueue(sourceNode);
            while (pending.TryDequeue(out DialogueNodeExtended node))
            {
                if (!visited.Add(node))
                {
                    continue;
                }

                result.Add(node);
                foreach (DialogueNodeExtended target in outgoing[node])
                {
                    pending.Enqueue(target);
                }

                if (incoming != null)
                {
                    foreach (DialogueNodeExtended source in incoming[node])
                    {
                        pending.Enqueue(source);
                    }
                }
            }

            return result;
        }

        private static List<DialogueNodeExtended> GetOutgoingDialogueNodes(
            ConversationExtended conversation,
            DialogueNodeExtended node)
        {
            if (node.IsReply)
            {
                return node.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")?
                    .Where(reference => reference.Value >= 0 && reference.Value < conversation.EntryList.Count)
                    .Select(reference => conversation.EntryList[reference.Value])
                    .ToList() ?? [];
            }

            return node.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")?
                .Select(reference => reference.GetProp<IntProperty>("nIndex")?.Value ?? -1)
                .Where(index => index >= 0 && index < conversation.ReplyList.Count)
                .Select(index => conversation.ReplyList[index])
                .ToList() ?? [];
        }

        private Dictionary<int, CrossEditorParticipantOption> BuildCrossEditorParticipantMap(
            DialogueEditorWindow sourceEditor,
            IReadOnlyCollection<DialogueNodeExtended> sourceNodes,
            DialogueNodeExtended draggedNode,
            CrossEditorParticipantSelection draggedNodeSelection)
        {
            int draggedSpeakerId = draggedNode.IsReply ? -2 : draggedNode.SpeakerIndex;
            var participantMap = new Dictionary<int, CrossEditorParticipantOption>
            {
                [draggedSpeakerId] = draggedNodeSelection.Speaker
            };
            if (draggedNode.Listener != draggedSpeakerId)
            {
                participantMap[draggedNode.Listener] = draggedNodeSelection.Listener;
            }

            foreach (int participantId in sourceNodes
                         .SelectMany(node => new[] { node.IsReply ? -2 : node.SpeakerIndex, node.Listener })
                         .Distinct())
            {
                if (participantMap.ContainsKey(participantId))
                {
                    continue;
                }

                SpeakerExtended destinationSpecialParticipant = participantId < 0
                    ? SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == participantId)
                    : null;
                if (destinationSpecialParticipant != null)
                {
                    participantMap[participantId] = new CrossEditorParticipantOption
                    {
                        Speaker = destinationSpecialParticipant,
                        DisplayName = destinationSpecialParticipant.DisplayName
                    };
                    continue;
                }

                SpeakerExtended sourceParticipant = sourceEditor.SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == participantId)
                                                    ?? new SpeakerExtended(participantId, $"Speaker {participantId}");
                participantMap[participantId] = new CrossEditorParticipantOption
                {
                    Speaker = sourceParticipant,
                    KeepSource = true,
                    DisplayName = $"Keep source: {sourceParticipant.DisplayName}"
                };
            }

            return participantMap;
        }

        private CrossEditorBranchCopyResult CopyCrossEditorBranchNodes(
            DialogueEditorWindow sourceEditor,
            IReadOnlyCollection<DialogueNodeExtended> sourceNodes,
            IReadOnlyDictionary<int, CrossEditorParticipantOption> participantMap)
        {
            var result = new CrossEditorBranchCopyResult();
            var destinationParticipants = participantMap.ToDictionary(
                pair => pair.Key,
                pair => ResolveCrossEditorParticipant(pair.Value));
            int nextExportId = SelectedConv.EntryList.Concat(SelectedConv.ReplyList)
                .Select(node => node.ExportID)
                .DefaultIfEmpty(0)
                .Max() + 1;

            foreach (DialogueNodeExtended sourceNode in sourceNodes)
            {
                DialogueEditorExperimentsE.CrossEditorSequenceImportResult importResult = null;
                if (sourceNode.InterpData != null)
                {
                    importResult = DialogueEditorExperimentsE.ImportNodeSequence(
                        sourceEditor,
                        sourceNode,
                        this);
                    if (importResult?.InterpData == null || importResult.ConvNode == null)
                    {
                        continue;
                    }
                }

                int newExportId = nextExportId++;
                if (importResult?.ConvNode != null)
                {
                    importResult.ConvNode.WriteProperty(new IntProperty(newExportId, "m_nNodeID"));
                    if (SelectedConv.BioConvo.GetProp<IntProperty>("m_nResRefID") is { } destinationResRef)
                    {
                        importResult.ConvNode.WriteProperty(new IntProperty(destinationResRef.Value, "m_nConvResRefID"));
                    }
                }

                int speakerId = sourceNode.IsReply ? -2 : sourceNode.SpeakerIndex;
                DialogueNodeExtended copiedNode = AddCrossEditorDialogueNode(
                    sourceNode,
                    destinationParticipants[speakerId],
                    destinationParticipants[sourceNode.Listener],
                    importResult?.InterpData,
                    newExportId,
                    persistConversation: false);
                if (copiedNode != null)
                {
                    result.CopiedNodes[sourceNode] = copiedNode;
                }
                if (importResult?.InterpData != null)
                {
                    result.ImportedInterpData.Add(importResult.InterpData);
                }
                if (importResult != null)
                {
                    result.RelinkResults.AddRange(importResult.RelinkResults);
                }
            }

            foreach ((int participantId, CrossEditorParticipantOption option) in participantMap)
            {
                CopyRetainedParticipantFaceFx(option, destinationParticipants[participantId]);
            }
            SaveSpeakersToProperties(SelectedSpeakerList);
            return result;
        }

        private void RecenterCopiedTrackMoves(CrossEditorBranchCopyResult copyResult, CrossEditorCameraOriginSelection selection)
        {
            if (!TryResolveCrossEditorCameraOrigin(selection, out CameraOrigin origin))
            {
                return;
            }

            List<string> errors = [];
            var importedInterpDataSet = copyResult.ImportedInterpData;
            if (importedInterpDataSet.Count > 0)
            {
                foreach (ExportEntry export in Pcc.Exports)
                {
                    if (export.ClassName != "InterpTrackMove")
                    {
                        continue;
                    }

                    bool isInImported = false;
                    for (IEntry parent = export.Parent; parent is ExportEntry parentExp; parent = parentExp.Parent)
                    {
                        if (importedInterpDataSet.Contains(parentExp))
                        {
                            isInImported = true;
                            break;
                        }
                    }

                    if (isInImported && !CameraPresetTrackCapture.TryRecenter(export, origin, out string error))
                    {
                        errors.Add($"{export.InstancedFullPath}: {error}");
                    }
                }
            }

            if (errors.Count > 0)
            {
                MessageBox.Show(string.Join(Environment.NewLine, errors.Take(20)),
                    "Some Camera TrackMoves Were Not Re-centered", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static void RestoreCrossEditorBranchLinks(
            IReadOnlyDictionary<DialogueNodeExtended, DialogueNodeExtended> copiedNodes,
            ConversationExtended sourceConversation)
        {
            foreach ((DialogueNodeExtended sourceNode, DialogueNodeExtended copiedNode) in copiedNodes)
            {
                if (sourceNode.IsReply)
                {
                    var copiedEntryLinks = new ArrayProperty<IntProperty>("EntryList");
                    ArrayProperty<IntProperty> sourceEntryLinks = sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                    foreach (IntProperty sourceLink in sourceEntryLinks ?? Enumerable.Empty<IntProperty>())
                    {
                        if (sourceLink.Value >= 0
                            && sourceLink.Value < sourceConversation.EntryList.Count
                            && copiedNodes.TryGetValue(sourceConversation.EntryList[sourceLink.Value], out DialogueNodeExtended copiedTarget))
                        {
                            copiedEntryLinks.Add(new IntProperty(copiedTarget.NodeCount));
                        }
                    }
                    copiedNode.NodeProp.Properties.AddOrReplaceProp(copiedEntryLinks);
                    continue;
                }

                var copiedReplyLinks = new ArrayProperty<StructProperty>("ReplyListNew");
                ArrayProperty<StructProperty> sourceReplyLinks = sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
                foreach (StructProperty sourceLink in sourceReplyLinks ?? Enumerable.Empty<StructProperty>())
                {
                    IntProperty sourceTargetIndex = sourceLink.GetProp<IntProperty>("nIndex");
                    if (sourceTargetIndex?.Value >= 0
                        && sourceTargetIndex.Value < sourceConversation.ReplyList.Count
                        && copiedNodes.TryGetValue(sourceConversation.ReplyList[sourceTargetIndex.Value], out DialogueNodeExtended copiedTarget))
                    {
                        StructProperty copiedLink = sourceLink.DeepClone();
                        copiedLink.Properties.AddOrReplaceProp(new IntProperty(copiedTarget.NodeCount, "nIndex"));
                        copiedReplyLinks.Add(copiedLink);
                    }
                }
                copiedNode.NodeProp.Properties.AddOrReplaceProp(copiedReplyLinks);
            }
        }
        private DialogueNodeExtended MirrorDialogueNode;
        private bool IsLocalUpdate; //Used to prevent uneccessary UI updates.
        //SPEAKERS
        private SpeakerExtended _SelectedSpeaker;
        public SpeakerExtended SelectedSpeaker
        {
            get => _SelectedSpeaker;
            set
            {
                if (SetProperty(ref _SelectedSpeaker, value))
                {
                    OnPropertyChanged(nameof(CanEditSelectedSpeakerFaceFX));
                    NotifySelectedSpeakerFaceFXChanged();
                }
            }
        }
        public bool CanEditSelectedSpeakerFaceFX => SelectedSpeaker?.SpeakerID >= -2;
        public string SelectedSpeakerMaleFaceFXDisplay => GetSpeakerFaceFXDisplayText(SelectedSpeaker?.FaceFX_Male);
        public string SelectedSpeakerFemaleFaceFXDisplay => GetSpeakerFaceFXDisplayText(SelectedSpeaker?.FaceFX_Female);
        private readonly Dictionary<string, int> SelectedStarts = new();

        private int forcedSelectStart = -1;
        private string _SelectedScript = "None";
        public string SelectedScript
        {
            get => _SelectedScript;
            set => SetProperty(ref _SelectedScript, value);
        }
        #region ConvoBox //Conversation Box Links
        private ConversationExtended _SelectedConv;
        public ConversationExtended SelectedConv
        {
            get => _SelectedConv;
            set => SetProperty(ref _SelectedConv, value);
        }
        private string _level;
        public string Level
        {
            get => _level;
            set => SetProperty(ref _level, value);
        }
        private int CurrentUIMode = -1; //Sets which panel is up.
        #endregion ConvoBox//Conversation Box Links

        private BlockingCollection<ConversationExtended> BackQueue;
        private BackgroundWorker BackParser;
        private CancellationTokenSource backParseCts;
        private readonly CancellationTokenSource windowClosedCts = new();
        private bool isWindowClosing;
        private bool suppressColorPickerRefresh;
        private Dictionary<int, List<ExportEntry>> cachedInterpChildrenByParent;
        private IMEPackage cachedInterpChildrenPcc;
        private int suppressedPackageUpdateDepth;
        private readonly bool persistUserState;
        private int suppressInterpDataInterpreterUnloadDepth;
        private DispatcherOperation pendingInterpDataEditorsReload;
        private SequenceEditorWPF embeddedSequenceEditor;
        private bool NoUIRefresh; //stops graph refresh on update.
        // FOR GRAPHING
        public ObservableCollectionExtended<DObj> CurrentObjects { get; } = new();
        public ObservableCollectionExtended<DObj> SelectedObjects { get; } = new();
        private sealed record SelectionHistoryEntry(int ConversationUIndex, StructProperty NodeProperty, bool IsReply);
        private readonly List<SelectionHistoryEntry> selectionHistory = [];
        private int selectionHistoryIndex = -1;
        private bool suppressSelectionHistory;
        private readonly List<SaveData> extraSaveData = new();
        private bool panToSelection = true;
        private DiagNode inlineLinkEditorNode;
        private bool inlineLinkEditorIsReply;
        private bool inlineLinkEditorColumnsAreReply;
        private bool inlineLinkEditorNeedsSave;
        private bool suppressGotoSelectionNavigate;
        private int clipboardStatusVersion;
        private readonly Dictionary<string, DataGridLength> inlineLinkEditorColumnWidths = new();
        private readonly Dictionary<int, List<DObj>> conversationGraphCache = new();
        private readonly Dictionary<int, (float X, float Y, float ViewScale)> conversationGraphViewStates = new();
        private CancellationTokenSource ownerFriendlyNameCts;
        private int? speakerNodeFilterSpeakerId;
        private bool hideUnrelatedConnectionsOnSelection = true;
        private System.Windows.Forms.TextBox inlineLineStrRefEditor;
        private System.Drawing.Font inlineLineStrRefEditorFont;
        private DiagNode inlineLineStrRefNode;
        private bool inlineLineStrRefEditClosing;
        private System.Windows.Forms.Control inlinePlotFieldEditor;
        private System.Drawing.Font inlinePlotFieldEditorFont;
        private DiagNode inlinePlotFieldNode;
        private PlotFieldEditorInfo inlinePlotFieldInfo;
        private bool inlinePlotFieldEditClosing;
        private ExportEntry ExportQueuedForFocusing;
        private int? NodeExportIdQueuedForFocusing;
        public string CurrentFile;
        public string JSONpath;
        private List<SaveData> SavedPositions;

        public static readonly string DialogueEditorDataFolder = Path.Combine(AppDirectories.AppDataFolder, @"DialogueEditor\");
        public static readonly string OptionsPath = Path.Combine(DialogueEditorDataFolder, "DialogueEditorOptions.JSON");
        public static readonly string ME3ViewsPath = Path.Combine(DialogueEditorDataFolder, @"ME3DialogueViews\");
        public static readonly string ME2ViewsPath = Path.Combine(DialogueEditorDataFolder, @"ME2DialogueViews\");
        public static readonly string ME1ViewsPath = Path.Combine(DialogueEditorDataFolder, @"ME1DialogueViews\");
        internal static string ActorDatabasePath
        {
            get => ActorTagLookup.ActorDatabasePath;
            set => ActorTagLookup.ActorDatabasePath = value;
        }

        private string _statusText;
        public string StatusText
        {
            get => _statusText;
            set
            {
                string packageStatus = GetStatusBarText(includeMountWarning: false);
                string statusText = string.IsNullOrWhiteSpace(packageStatus)
                    ? value
                    : string.IsNullOrWhiteSpace(value) ? packageStatus : $"{packageStatus} {value}";
                SetProperty(ref _statusText, statusText);
            }
        }
        private ELayoutMode LayoutMode; //0 = column, 1 = waterfall.
        private ESaveViewMode SaveViewMode; //0 = auto save, 1 = manual save, 2 = autogenerate.
        public float StartPoDStarts;
        public float StartPoDiagNodes;
        public float StartPoDReplyNodes;
        private int _RowSpace = 200;
        public int RowSpace { get => _RowSpace; set => SetProperty(ref _RowSpace, value); }
        private int _ColumnSpacee = 200;
        public int ColumnSpace { get => _ColumnSpacee; set => SetProperty(ref _ColumnSpacee, value); }
        private int _WaterfallSpace = 40;
        public int WaterfallSpace { get => _WaterfallSpace; set => SetProperty(ref _WaterfallSpace, value); }

        private Color _graphBackgroundColor = Color.FromArgb(30, 30, 30);
        public Color GraphBackgroundColor
        {
            get => _graphBackgroundColor;
            set
            {
                if (_graphBackgroundColor != value)
                {
                    _graphBackgroundColor = value;
                    DObj.graphBackgroundColor = value;
                    if (graphEditor != null)
                    {
                        graphEditor.BackColor = value;
                        if (CurrentObjects.Any())
                        {
                            RefreshView();
                        }
                    }
                }
            }
        }

        private Color _boxColor = Color.FromArgb(140, 140, 140);
        public Color BoxColor
        {
            get => _boxColor;
            set
            {
                if (_boxColor != value)
                {
                    _boxColor = value;
                    DObj.boxColor = value;
                    UpdateNodeBrush();
                    if (CurrentObjects.Any())
                    {
                        RefreshView();
                    }
                }
            }
        }

        public ICommand OpenCommand { get; set; }
        public ICommand SaveCommand { get; set; }
        public ICommand SaveAsCommand { get; set; }
        public ICommand SaveImageCommand { get; set; }
        public ICommand SaveViewCommand { get; set; }
        public ICommand GoToCommand { get; set; }
        public ICommand AutoLayoutCommand { get; set; }
        public ICommand LoadTLKManagerCommand { get; set; }
        public ICommand OpenInCommand { get; set; }
        public ICommand SpeakerMoveUpCommand { get; set; }
        public ICommand SpeakerMoveDownCommand { get; set; }
        public ICommand AddSpeakerCommand { get; set; }
        public ICommand DeleteSpeakerCommand { get; set; }
        public ICommand ChangeNameCommand { get; set; }
        public ICommand CloneSpeakerNodesCommand { get; set; }
        public ICommand InlineRenameSpeakerCommand { get; set; }
        public ICommand InlineCloneSpeakerNodesCommand { get; set; }
        public ICommand InlineExtractSpeakerAudioCommand { get; set; }
        public ICommand InlineDeleteSpeakerCommand { get; set; }
        public ICommand ChangeLineSizeCommand { get; set; }
        public ICommand StartUpCommand { get; set; }
        public ICommand StartDownCommand { get; set; }
        public ICommand StartAddCommand { get; set; }
        public ICommand StartDeleteCommand { get; set; }
        public ICommand StartEditCommand { get; set; }
        public ICommand ScriptAddCommand { get; set; }
        public ICommand ScriptDeleteCommand { get; set; }
        public ICommand NodeEditCommand { get; set; }
        public ICommand NodeAddCommand { get; set; }
        public ICommand CreateEntryWithSequenceCommand { get; set; }
        public ICommand CreateReplyWithSequenceCommand { get; set; }
        public ICommand BulkCreateDialogueNodesCommand { get; set; }
        public ICommand CloneNodeAndSequenceCommand { get; set; }
        public ICommand UpdateInterpLengthCommand { get; set; }
        public ICommand UpdateVOElementsAndInterpCommentCommand { get; set; }
        public ICommand NodeRemoveCommand { get; set; }
        public ICommand NodeDeleteAllLinksCommand { get; set; }
        public ICommand TestPathsCommand { get; set; }
        public ICommand ClearAllPlotDataCommand { get; set; }
        public ICommand PickPlotCommand { get; set; }
        public ICommand MakeAllDialogueSkippableCommand { get; set; }
        public ICommand MakeAllDialogueUnskippableCommand { get; set; }
        public ICommand BulkChangeConnectionStrRefCommand { get; set; }
        public ICommand CopySpeakerLinesFromFolderCommand { get; set; }
        public ICommand DefaultColorsCommand { get; set; }
        public ICommand StageDirectionsModCommand { get; set; }
        public ICommand RecenterCommand { get; set; }
        public ICommand FocusSelectedNodeCommand { get; set; }
        public ICommand UpdateLayoutDefaultsCommand { get; set; }
        public ICommand SearchCommand { get; set; }
        public ICommand CopyToClipboardCommand { get; set; }
        public ICommand ForceRefreshCommand { get; set; }
        public ICommand NavigateSelectionBackCommand { get; set; }
        public ICommand NavigateSelectionForwardCommand { get; set; }
        public ICommand GenerateBlankBioConversationCommand { get; set; }
        public ICommand ExtractSpeakerAudioCommand { get; set; }
        public ICommand LocalizeSpeakerFaceFXCommand { get; set; }
        public ICommand ImportSpeakerFaceFXAudioCommand { get; set; }
        public ICommand BulkEditInterpGroupsCommand { get; set; }
        private bool copiedOutgoingConnectionsAreReplyNode;
        private List<ReplyChoiceNode> copiedOutgoingConnections;
        private bool HasWwbank(object param)
        {
            return SelectedConv?.WwiseBank != null;
        }
        private bool HasFFXNS(object param)
        {
            return SelectedConv?.NonSpkrFFX != null;
        }
        private bool SpkrCanMoveUp(object param)
        {
            return SelectedSpeaker != null && SelectedSpeaker.SpeakerID > 0;
        }
        private bool SpkrCanMoveDown(object param)
        {
            return SelectedSpeaker != null && SelectedSpeaker.SpeakerID >= 0 && SelectedSpeaker.SpeakerID + 3 < SelectedSpeakerList.Count;
        }
        private bool HasActiveSpkr()
        {
            return Speakers_ListBox.SelectedIndex >= 2;
        }
        private bool LineHasInterpData()
        {
            return SelectedDialogueNode?.InterpData != null;
        }

        private void PreviewDialogueNode_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedConv is null || SelectedDialogueNode?.InterpData is not ExportEntry interpData)
            {
                return;
            }

            ExportEntry previewTrackMove = CurveEditor3D.FindDialoguePreviewTrackMove(interpData) ?? interpData;

            var options = new DialoguePreviewLevelPicker(Pcc.Game, SelectedConv, SelectedDialogueNode,
                includeCache: false) { Owner = this };
            if (options.ShowDialog() != true)
            {
                return;
            }

            if (!StageBoneOriginResolver.TrySelectContext(this, Pcc, interpData, SelectedConv,
                    out StageConversationContext stageContext, out string stageMessage))
            {
                MessageBox.Show(this, stageMessage, "Conversation Stage Unavailable", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            List<CurveEditor3D.DialogueNodePreviewActor> actors = BuildDialogueConversationPreviewActors(
                SelectedConv, SelectedDialogueNode, stageContext, options.HenchmanAssignments,
                conversationPreview: false);
            var preview = new CurveEditor3D();
            preview.ConfigureDialogueNodePreview(SelectedConv, SelectedDialogueNode, actors,
                options.SelectedLevelPaths, stageContext, options.PlayerSelection, options.HenchmanAssignments,
                options.SelectedCameraPreset);
            var window = new ExportLoaderHostedWindow(preview, previewTrackMove)
            {
                Title = $"Dialogue Node Preview - {(SelectedDialogueNode.IsReply ? "Reply" : "Entry")} {SelectedDialogueNode.NodeCount}",
            };
            window.Show();
        }
        private bool StartCanMoveUp(object param)
        {
            return SelectedConv != null && Start_ListBox.SelectedIndex > 0;
        }
        private bool StartCanMoveDown(object param)
        {
            return SelectedConv != null && Start_ListBox.SelectedIndex >= 0 && Start_ListBox.SelectedIndex < Start_ListBox.Items.Count - 1;
        }
        private bool StartCanDelete()
        {
            return SelectedConv != null && Start_ListBox.SelectedIndex >= 0 && Start_ListBox.Items.Count > 1;
        }
        private bool ScriptCanDelete()
        {
            return SelectedConv != null && Script_ListBox.SelectedIndex > 0;
        }
        #endregion Declarations

        #region Startup/Exit
        public DialogueEditorWindow() : this(true)
        {
        }

        internal DialogueEditorWindow(bool initializeUserState) : base("Dialogue Editor")
        {
            persistUserState = initializeUserState;
            LoadCommands();
            SelectedObjects.CollectionChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
            StatusText = string.Empty;
            SelectedSpeaker = new SpeakerExtended(-3, "None");

            InitializeComponent();
            SortBottomViewportTabsAlphabetically();
            SelectBottomViewportTab("Speaker Details", ConversationDetailsTab);
            InlineLinkEditor_DataGrid.ItemsSource = InlineLinkEditorLinks;
            InlineLinkEditor_DataGrid.MouseDoubleClick += InlineLinkEditor_DataGrid_MouseDoubleClick;
            if (initializeUserState)
            {
                RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile);
            }

            // Apply theme-appropriate colors based on current dark mode setting
            ApplyThemeDefaults();

            // Subscribe to theme changes to update graph colors dynamically
            ThemeManager.ThemeChanged += OnThemeChanged;
            Settings.StaticPropertyChanged += OnGlobalSettingChanged;
            ConversationLabelService.EnsureLoaded();
            ConversationSummaryDatabase.LabelsChanged += OnConversationLabelsChanged;

            graphEditor = (ConvGraphEditor)GraphHost.Child;
            graphEditor.Owner = this;
            graphEditor.BackColor = GraphBackgroundColor;
            graphEditor.Camera.MouseDown += backMouseDown_Handler;
            graphEditor.Camera.MouseUp += back_MouseUp;
            graphEditor.Camera.ViewTransformChanged += graphEditor_ViewTransformChanged;

            this.graphEditor.Click += graphEditor_Click;
            this.graphEditor.DragDrop += DialogueEditor_DragDrop;
            this.graphEditor.DragEnter += DialogueEditor_DragEnter;

            Node_Combo_GUIStyle.ItemsSource = Enums.GetValues<EConvGUIStyles>();
            Node_Combo_ReplyType.ItemsSource = Enums.GetValues<EReplyTypes>();
            HideUnrelatedConnectionsOnSelection_MenuItem.IsChecked = hideUnrelatedConnectionsOnSelection;
            RebuildSpeakerNodeFilterMenu();
            LoadSavedOptions();
            if (persistUserState)
            {
                ScottinaPreset.Applied += OnScottinaPresetApplied;
            }
        }

        private void LoadSavedOptions()
        {
            // Detect if theme changed while editor was closed so we skip stale saved colors
            bool themeChangedWhileEditorClosed = false;
            bool hasSavedOptions = persistUserState && File.Exists(OptionsPath);
            Dictionary<string, object> options = null;
            if (hasSavedOptions)
            {
                try
                {
                    options = JsonConvert.DeserializeObject<Dictionary<string, object>>(File.ReadAllText(OptionsPath));
                }
                catch
                {
                    options = null;
                }
                if (options == null)
                {
                    hasSavedOptions = false;
                }
            }

            suppressColorPickerRefresh = true;
            try
            {
            if (hasSavedOptions) //Handle options
            {
                if (options.TryGetValue("LastTheme", out var lastThemeValue))
                {
                    themeChangedWhileEditorClosed = !string.Equals(
                        lastThemeValue?.ToString(), Settings.Global_Theme, StringComparison.OrdinalIgnoreCase);
                }
                else if (options.TryGetValue("LastThemeDarkMode", out var legacyThemeValue)
                         && bool.TryParse(legacyThemeValue?.ToString(), out var lastThemeDarkMode))
                {
                    string migratedTheme = lastThemeDarkMode ? AppTheme.Dark.ToString() : AppTheme.Light.ToString();
                    themeChangedWhileEditorClosed = !string.Equals(
                        migratedTheme, Settings.Global_Theme, StringComparison.OrdinalIgnoreCase);
                }
                if (options.TryGetValue("LineTextSize", out var lineTextSizeValue) && lineTextSizeValue != null)
                {
                    ChangeLineSize(lineTextSizeValue);
                }
                // Only load saved color settings if the theme hasn't changed since last save.
                // If theme changed, the correct colors were already set by ThemeManager.ApplyGraphEditorTheme
                // and ApplyThemeDefaults above — loading stale colors would override them.
                if (!themeChangedWhileEditorClosed)
                {
                    if (options.ContainsKey("LineTextColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["LineTextColor"]);
                        DBox.lineColor = c;
                        ClrPcker_Line.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("LinkTextColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["LinkTextColor"]);
                        DObj.linkTextColor = c;
                        ClrPcker_LinkText.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("ParaIntRColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["ParaIntRColor"]);
                        DObj.paraintColor = c;
                        ClrPcker_ParaInt.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("RenIntRColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["RenIntRColor"]);
                        DObj.renintColor = c;
                        ClrPcker_RenInt.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("AgreeRColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["AgreeRColor"]);
                        DObj.agreeColor = c;
                        ClrPcker_Agree.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("DisagreeRColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["DisagreeRColor"]);
                        DObj.disagreeColor = c;
                        ClrPcker_Disagree.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("FriendlyRColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["FriendlyRColor"]);
                        DObj.friendlyColor = c;
                        ClrPcker_Friendly.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("HostileRColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["HostileRColor"]);
                        DObj.hostileColor = c;
                        ClrPcker_Hostile.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("ConnectionColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["ConnectionColor"]);
                        DObj.connectionColor = c;
                        ClrPcker_Connection.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("EntryPenColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["EntryPenColor"]);
                        DObj.entryPenColor = c;
                        ClrPcker_EntryPen.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("EntryColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["EntryColor"]);
                        DObj.entryColor = c;
                        ClrPcker_Entry.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("ReplyColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["ReplyColor"]);
                        DObj.replyColor = c;
                        ClrPcker_Reply.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("ReplyPenColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["ReplyPenColor"]);
                        DObj.replyPenColor = c;
                        ClrPcker_ReplyPen.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("GraphBackgroundColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["GraphBackgroundColor"]);
                        // Migrate only known historic defaults. Deliberately chosen custom
                        // viewport colours continue to round-trip through the options file.
                        if (ThemeManager.IsModernDark && IsLegacyGraphBackground(c))
                        {
                            c = ThemeManager.DarkCanvasDrawingColor;
                        }
                        GraphBackgroundColor = c;
                        ClrPcker_GraphBackground.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("BoxColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["BoxColor"]);
                        BoxColor = c;
                        ClrPcker_BoxColor.SelectedColor = c.ToWPFColor();
                    }
                    if (options.ContainsKey("BoxTextColor"))
                    {
                        var c = ColorTranslator.FromHtml((string)options["BoxTextColor"]);
                        DObj.boxTextColor = c;
                        ClrPcker_BoxText.SelectedColor = c.ToWPFColor();
                    }
                }
                if (options.ContainsKey("AutoSaveMode"))
                {
                    int.TryParse(options["AutoSaveMode"].ToString(), out int a);
                    SaveViewMode = (ESaveViewMode)a;
                }
                if (options.ContainsKey("LayoutMode"))
                {
                    int.TryParse(options["LayoutMode"].ToString(), out int l);
                    LayoutMode = (ELayoutMode)l;
                }
                if (options.ContainsKey("RowSpace"))
                {
                    int.TryParse(options["RowSpace"].ToString(), out int rs);
                    RowSpace = rs;
                }
                if (options.ContainsKey("ColumnSpace"))
                {
                    int.TryParse(options["ColumnSpace"].ToString(), out int cs);
                    ColumnSpace = cs;
                }
                if (options.ContainsKey("WaterfallSpace"))
                {
                    int.TryParse(options["WaterfallSpace"].ToString(), out int ws);
                    WaterfallSpace = ws;
                }
                if (options.ContainsKey("LinesAtTop"))
                    ShowLinesOnTop_MenuItem.IsChecked = (bool)options["LinesAtTop"];
                if (options.ContainsKey("OutputNumbers"))
                    HideEntryOutput_MenuItem.IsChecked = (bool)options["OutputNumbers"];
                if (options.ContainsKey("HideUnrelatedConnectionsOnSelection"))
                    HideUnrelatedConnectionsOnSelection_MenuItem.IsChecked = (bool)options["HideUnrelatedConnectionsOnSelection"];
            }
            // If theme changed while editor was closed, or no options file exists,
            // sync color pickers to the current (correct) static color values.
            // ApplyThemeDefaults() + ThemeManager already set the right static colors.
            if (themeChangedWhileEditorClosed || !hasSavedOptions)
            {
                Menu_LineSize_10.IsChecked = true;
                ClrPcker_Line.SelectedColor = DBox.lineColor.ToWPFColor();
                ClrPcker_LinkText.SelectedColor = DObj.linkTextColor.ToWPFColor();
                ClrPcker_ParaInt.SelectedColor = DObj.paraintColor.ToWPFColor();
                ClrPcker_RenInt.SelectedColor = DObj.renintColor.ToWPFColor();
                ClrPcker_Agree.SelectedColor = DObj.agreeColor.ToWPFColor();
                ClrPcker_Disagree.SelectedColor = DObj.disagreeColor.ToWPFColor();
                ClrPcker_Friendly.SelectedColor = DObj.friendlyColor.ToWPFColor();
                ClrPcker_Hostile.SelectedColor = DObj.hostileColor.ToWPFColor();
                ClrPcker_Connection.SelectedColor = DObj.connectionColor.ToWPFColor();
                ClrPcker_Entry.SelectedColor = DObj.entryColor.ToWPFColor();
                ClrPcker_EntryPen.SelectedColor = DObj.entryPenColor.ToWPFColor();
                ClrPcker_Reply.SelectedColor = DObj.replyColor.ToWPFColor();
                ClrPcker_ReplyPen.SelectedColor = DObj.replyPenColor.ToWPFColor();
                ClrPcker_GraphBackground.SelectedColor = GraphBackgroundColor.ToWPFColor();
                ClrPcker_BoxColor.SelectedColor = BoxColor.ToWPFColor();
                ClrPcker_BoxText.SelectedColor = DObj.boxTextColor.ToWPFColor();
                // Also update instance fields to match theme-set static fields
                _graphBackgroundColor = DObj.graphBackgroundColor;
                if (graphEditor != null) graphEditor.BackColor = _graphBackgroundColor;
                _boxColor = DObj.boxColor;
                UpdateNodeBrush();
            }

            UpdateLayoutDefaults("startup");
            }
            finally
            {
                suppressColorPickerRefresh = false;
            }
        }

        private void OnScottinaPresetApplied(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => OnScottinaPresetApplied(sender, e));
                return;
            }

            LoadSavedOptions();
            graphEditor.BackColor = GraphBackgroundColor;
            UpdateNodeBrush();
            if (CurrentObjects.Any())
            {
                RefreshView();
            }
        }

        private void SortBottomViewportTabsAlphabetically()
        {
            var selectedTab = BottomViewportTabControl?.SelectedItem as TabItem;
            var orderedTabs = BottomViewportTabControl?.Items
                .OfType<TabItem>()
                .OrderBy(t => t.Header?.ToString(), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (orderedTabs == null || orderedTabs.Count == 0)
            {
                return;
            }

            BottomViewportTabControl.Items.Clear();
            foreach (var tab in orderedTabs)
            {
                BottomViewportTabControl.Items.Add(tab);
            }

            if (selectedTab != null && orderedTabs.Contains(selectedTab))
            {
                BottomViewportTabControl.SelectedItem = selectedTab;
            }
        }

        private void SelectBottomViewportTab(string header, TabItem fallbackTab = null)
        {
            if (BottomViewportTabControl == null)
            {
                return;
            }

            BottomViewportTabControl.SelectedItem = BottomViewportTabControl.Items
                .OfType<TabItem>()
                .FirstOrDefault(t => string.Equals(t.Header?.ToString(), header, StringComparison.CurrentCulture))
                ?? fallbackTab;
        }

        private void BottomViewportTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source == BottomViewportTabControl && BottomViewportTabControl.SelectedItem == SequenceEditorTab)
            {
                UpdateEmbeddedSequenceEditor();
            }
        }

        private void UpdateEmbeddedSequenceEditor()
        {
            if (Pcc == null || SequenceEditorTab?.IsSelected != true)
            {
                return;
            }

            if (embeddedSequenceEditor == null)
            {
                embeddedSequenceEditor = new SequenceEditorWPF();
                SequenceEditorHost.Content = embeddedSequenceEditor.TakeContentForEmbedding();
            }

            embeddedSequenceEditor.LoadEmbeddedPackage(Pcc, SelectedDialogueNode?.InterpData);
        }

        public DialogueEditorWindow(ExportEntry export) : this(export, null)
        {
        }

        public DialogueEditorWindow(ExportEntry export, int? nodeExportId) : this()
        {
            QueuePackageForLoad(export.FileRef);
            ExportQueuedForFocusing = export;
            NodeExportIdQueuedForFocusing = nodeExportId is not null and not 0 ? nodeExportId : null;
        }
        private void LoadCommands()
        {
            OpenCommand = new GenericCommand(OpenPackage);
            SaveCommand = new GenericCommand(SavePackage, PackageIsLoaded);
            SaveAsCommand = new GenericCommand(SavePackageAs, PackageIsLoaded);
            SaveViewCommand = new GenericCommand(() => saveView(), () => CurrentObjects.Any);
            SaveImageCommand = new GenericCommand(SaveImage, () => CurrentObjects.Any);
            AutoLayoutCommand = new GenericCommand(AutoLayout, () => CurrentObjects.Any);
            GoToCommand = new GenericCommand(GoToBoxOpen);
            NavigateSelectionBackCommand = new GenericCommand(() => NavigateSelectionHistory(-1), () => FindSelectionHistoryIndex(-1) >= 0);
            NavigateSelectionForwardCommand = new GenericCommand(() => NavigateSelectionHistory(1), () => FindSelectionHistoryIndex(1) >= 0);
            LoadTLKManagerCommand = new GenericCommand(LoadTLKManager);
            OpenInCommand = new RelayCommand(OpenInAction, CanOpenIn);
            SpeakerMoveUpCommand = new RelayCommand(SpeakerMoveAction, SpkrCanMoveUp);
            SpeakerMoveDownCommand = new RelayCommand(SpeakerMoveAction, SpkrCanMoveDown);
            AddSpeakerCommand = new GenericCommand(SpeakerAdd, () => SelectedConv != null && Pcc != null);
            DeleteSpeakerCommand = new GenericCommand(SpeakerDelete, HasActiveSpkr);
            ChangeNameCommand = new GenericCommand(SpeakerGoToName, HasActiveSpkr);
            CloneSpeakerNodesCommand = new RelayCommand(CloneSpeakerNodes, CanCloneSpeakerNodes);
            InlineRenameSpeakerCommand = new RelayCommand(InlineRenameSpeaker, CanModifySpeakerRow);
            InlineCloneSpeakerNodesCommand = new RelayCommand(OpenInlineCloneSpeakerNodesMenu, CanOpenInlineCloneSpeakerNodesMenu);
            InlineExtractSpeakerAudioCommand = new RelayCommand(InlineExtractSpeakerAudio, CanExtractSpeakerRowAudio);
            InlineDeleteSpeakerCommand = new RelayCommand(InlineDeleteSpeaker, CanModifySpeakerRow);
            ChangeLineSizeCommand = new RelayCommand(ChangeLineSize);
            StartUpCommand = new RelayCommand(StartMoveAction, StartCanMoveUp);
            StartDownCommand = new RelayCommand(StartMoveAction, StartCanMoveDown);
            StartAddCommand = new RelayCommand(StartAddEdit, _ => SelectedConv != null && SelectedConv.EntryList.Count > 0);
            StartDeleteCommand = new GenericCommand(StartDelete, StartCanDelete);
            StartEditCommand = new RelayCommand(StartAddEdit, _ => SelectedConv != null && Start_ListBox.SelectedIndex >= 0 && SelectedConv.EntryList.Count > 0);
            ScriptAddCommand = new GenericCommand(Script_Add);
            ScriptDeleteCommand = new GenericCommand(Script_Delete, ScriptCanDelete);
            NodeEditCommand = new RelayCommand(DialogueNode_OpenLinkEditor);
            NodeAddCommand = new RelayCommand(DialogueNode_Add);
            CreateEntryWithSequenceCommand = new GenericCommand(() => OpenSingleDialogueNodeCreator(isReply: false), () => SelectedConv != null);
            CreateReplyWithSequenceCommand = new GenericCommand(() => OpenSingleDialogueNodeCreator(isReply: true), () => SelectedConv != null);
            BulkCreateDialogueNodesCommand = new GenericCommand(OpenBulkDialogueNodeCreator, () => SelectedConv != null);
            CloneNodeAndSequenceCommand = new GenericCommand(() => DialogueEditorExperimentsE.CloneNodeAndSequence(this), LineHasInterpData);
            UpdateInterpLengthCommand = new GenericCommand(() => DialogueEditorExperimentsE.UpdateInterpLengthExperiment(this), LineHasInterpData);
            UpdateVOElementsAndInterpCommentCommand = new GenericCommand(() => DialogueEditorExperimentsE.UpdateVOAndCommentExperiment(this), LineHasInterpData);
            NodeRemoveCommand = new RelayCommand(DialogueNode_Delete, _ => SelectedConv != null && SelectedDialogueNode != null);
            NodeDeleteAllLinksCommand = new RelayCommand(DialogueNode_DeleteLinks);
            StageDirectionsModCommand = new RelayCommand(StageDirections_Modify);
            TestPathsCommand = new GenericCommand(TestPaths);
            ClearAllPlotDataCommand = new GenericCommand(ClearAllPlotData, () => SelectedConv != null);
            PickPlotCommand = new RelayCommand(PickDialoguePlot, _ => SelectedDialogueNode != null && Pcc != null);
            MakeAllDialogueSkippableCommand = new GenericCommand(MakeAllDialogueSkippable, () => SelectedConv != null);
            MakeAllDialogueUnskippableCommand = new GenericCommand(MakeAllDialogueUnskippable, () => SelectedConv != null);
            BulkChangeConnectionStrRefCommand = new GenericCommand(BulkChangeConnectionStrRef, () => SelectedConv != null);
            CopySpeakerLinesFromFolderCommand = new GenericCommand(CopySpeakerLinesFromFolder);
            DefaultColorsCommand = new GenericCommand(ResetColorsToDefault);
            RecenterCommand = new GenericCommand(graphEditor_PanTo);
            FocusSelectedNodeCommand = new GenericCommand(FocusSelectedNode,
                () => graphEditor?.Camera != null && SelectedObjects.Any(obj => CurrentObjects.Contains(obj) && obj.Visible));
            UpdateLayoutDefaultsCommand = new RelayCommand(UpdateLayoutDefaults);
            SearchCommand = new GenericCommand(SearchDialogue, () => CurrentObjects.Any);
            CopyToClipboardCommand = new RelayCommand(CopyStringToClipboard);
            ForceRefreshCommand = new RelayCommand(ForceRefresh, _ => Pcc != null);
            GenerateBlankBioConversationCommand = new GenericCommand(GenerateBlankBioConversation, CanGenerateBlankBioConversation);
            ExtractSpeakerAudioCommand = new GenericCommand(ExtractSpeakerAudio, () => SelectedSpeaker != null && SelectedSpeaker.SpeakerID >= -2);
            LocalizeSpeakerFaceFXCommand = new GenericCommand(() => DialogueEditorExperimentsS.LocalizeSpeakerFaceFX(this), () => SelectedSpeaker != null && SelectedSpeaker.SpeakerID >= -2 && SelectedConv != null);
            ImportSpeakerFaceFXAudioCommand = new RelayCommand(ImportSpeakerFaceFXAudio, CanImportSpeakerFaceFXAudio);
            BulkEditInterpGroupsCommand = new GenericCommand(OpenBulkInterpEditor, LineHasInterpData);
        }

        /// <summary>
        /// Applies theme-appropriate default colors based on the current dark mode setting.
        /// Called when user switches themes - overrides any user customizations.
        /// User can then customize colors again via color pickers.
        /// </summary>
        private void ApplyThemeDefaults()
        {
            bool isDarkMode = Settings.Global_DarkMode_Enabled;

            if (isDarkMode && DarkThemePalette.Current is { } palette)
            {
                // Shared dark-theme palette (Dark or Modern Dark)
                DBox.lineColor = DarkThemePalette.DialogueLine;
                DObj.linkTextColor = DarkThemePalette.DialogueLinkText;
                DObj.paraintColor = DarkThemePalette.DialogueParaint;
                DObj.renintColor = DarkThemePalette.DialogueRenint;
                DObj.agreeColor = DarkThemePalette.DialogueAgree;
                DObj.disagreeColor = DarkThemePalette.DialogueDisagree;
                DObj.friendlyColor = DarkThemePalette.DialogueFriendly;
                DObj.hostileColor = DarkThemePalette.DialogueHostile;
                DObj.connectionColor = palette.GraphConnection;
                DObj.entryColor = DarkThemePalette.DialogueEntry;
                DObj.entryPenColor = DarkThemePalette.DialogueEntryPen;
                DObj.replyColor = DarkThemePalette.DialogueReply;
                DObj.replyPenColor = DarkThemePalette.DialogueReplyPen;
                GraphBackgroundColor = palette.Canvas;
                BoxColor = palette.GraphNode;
                DObj.boxTextColor = palette.GraphText;
            }
            else
            {
                // Light theme defaults - matching the classic Dialogue Editor look
                DBox.lineColor = Color.White;  // White for spoken line text
                DObj.linkTextColor = Color.Black;  // Black for link text in light mode
                DObj.paraintColor = Color.Blue;
                DObj.renintColor = Color.Red;
                DObj.agreeColor = Color.DodgerBlue;
                DObj.disagreeColor = Color.Tomato;
                DObj.friendlyColor = Color.FromArgb(3, 3, 116);  // Dark blue
                DObj.hostileColor = Color.FromArgb(116, 3, 3);  // Dark red
                DObj.connectionColor = Color.Black;  // Black connection lines for light mode
                DObj.entryColor = Color.FromArgb(218, 165, 32);  // Goldenrod for entry headers
                DObj.entryPenColor = Color.Black;
                DObj.replyColor = Color.FromArgb(64, 224, 208);  // Turquoise for reply headers
                DObj.replyPenColor = Color.Black;
                GraphBackgroundColor = Color.FromArgb(115, 115, 115);  // Gray background
                BoxColor = Color.FromArgb(80, 80, 80);  // Dark gray node boxes
                DObj.boxTextColor = Color.White;
            }
        }

        private static bool IsLegacyGraphBackground(Color color) =>
            color == Color.FromArgb(64, 64, 64)
            || color == Color.FromArgb(115, 115, 115)
            || color == Color.FromArgb(30, 30, 30);

        /// <summary>
        /// Handles theme changes from the ThemeManager.
        /// Resets graph colors to theme defaults when user switches between light/dark mode.
        /// </summary>
        private void OnThemeChanged(object sender, bool isDarkMode)
        {
            // Ensure we're on the UI thread
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => OnThemeChanged(sender, isDarkMode)));
                return;
            }

            // Apply theme defaults (overrides any user customizations)
            ApplyThemeDefaults();

            // Update the graph editor background
            if (graphEditor != null)
            {
                graphEditor.BackColor = GraphBackgroundColor;
            }

            // Update node brush
            UpdateNodeBrush();

            // Update color pickers to reflect the new theme colors without triggering 16 redundant RefreshView calls
            suppressColorPickerRefresh = true;
            try
            {
                ClrPcker_Line.SelectedColor = DBox.lineColor.ToWPFColor();
                ClrPcker_LinkText.SelectedColor = DObj.linkTextColor.ToWPFColor();
                ClrPcker_ParaInt.SelectedColor = DObj.paraintColor.ToWPFColor();
                ClrPcker_RenInt.SelectedColor = DObj.renintColor.ToWPFColor();
                ClrPcker_Agree.SelectedColor = DObj.agreeColor.ToWPFColor();
                ClrPcker_Disagree.SelectedColor = DObj.disagreeColor.ToWPFColor();
                ClrPcker_Friendly.SelectedColor = DObj.friendlyColor.ToWPFColor();
                ClrPcker_Hostile.SelectedColor = DObj.hostileColor.ToWPFColor();
                ClrPcker_Connection.SelectedColor = DObj.connectionColor.ToWPFColor();
                ClrPcker_Entry.SelectedColor = DObj.entryColor.ToWPFColor();
                ClrPcker_EntryPen.SelectedColor = DObj.entryPenColor.ToWPFColor();
                ClrPcker_Reply.SelectedColor = DObj.replyColor.ToWPFColor();
                ClrPcker_ReplyPen.SelectedColor = DObj.replyPenColor.ToWPFColor();
                ClrPcker_GraphBackground.SelectedColor = GraphBackgroundColor.ToWPFColor();
                ClrPcker_BoxColor.SelectedColor = BoxColor.ToWPFColor();
                ClrPcker_BoxText.SelectedColor = DObj.boxTextColor.ToWPFColor();
            }
            finally
            {
                suppressColorPickerRefresh = false;
            }

            // Refresh the view if there are objects loaded
            if (CurrentObjects.Any())
            {
                RefreshView();
            }
        }

        private void DialogueEditorWPF_Loaded(object sender, RoutedEventArgs e)
        {
            if (HasQueuedPackage)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    //Wait for all children to finish loading
                    LoadQueuedPackage(package => LoadPackage(package));

                    if (ExportQueuedForFocusing != null && ExportQueuedForFocusing.ClassName == "BioConversation")
                    {
                        Conversations_ListBox.SelectedItem = Conversations.FirstOrDefault(x => x.Export.UIndex == ExportQueuedForFocusing.UIndex);
                        ExportQueuedForFocusing = null;

                        if (!TryFocusQueuedDialogueNode())
                        {
                            SetUIMode(0, true);
                            if (SelectedConv?.IsFirstParsed == true)
                            {
                                NodeExportIdQueuedForFocusing = null;
                            }
                        }
                    }

                    Activate();
                }));
            }
        }
        private async void SavePackageAs()
        {
            if (Pcc == null)
            {
                return;
            }
            try
            {
                string extension = Path.GetExtension(Pcc.FilePath);
                SaveFileDialog d = new() { Filter = $"*{extension}|*{extension}" };
                if (DirectoryMemory.ShowDialog(d) == true)
                {
                    if (!await Pcc.SaveWithMountWarningAsync(this, d.FileName)) return;
                    MessageBox.Show("Done.");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving package:\n{ex.Message}", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private async void SavePackage()
        {
            if (Pcc == null)
            {
                return;
            }
            try
            {
                if (!await Pcc.SaveWithMountWarningAsync(this)) return;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error saving package:\n{ex.Message}", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void DialogueEditorWPF_Closing(object sender, CancelEventArgs e)
        {
            if (e.Cancel)
                return;

            isWindowClosing = true;
            windowClosedCts.Cancel();

            if (persistUserState)
            {
                if (AutoSaveView_MenuItem.IsChecked)
                    saveView();

                var options = new Dictionary<string, object>
                {
                    {"LineTextSize", DBox.LineScaleOption},
                    {"LineTextColor", ColorTranslator.ToHtml(DBox.lineColor)},
                    {"LinkTextColor", ColorTranslator.ToHtml(DObj.linkTextColor)},
                    {"ParaIntRColor", ColorTranslator.ToHtml(DObj.paraintColor)},
                    {"RenIntRColor", ColorTranslator.ToHtml(DObj.renintColor)},
                    {"AgreeRColor", ColorTranslator.ToHtml(DObj.agreeColor)},
                    {"DisagreeRColor", ColorTranslator.ToHtml(DObj.disagreeColor)},
                    {"FriendlyRColor", ColorTranslator.ToHtml(DObj.friendlyColor)},
                    {"HostileRColor", ColorTranslator.ToHtml(DObj.hostileColor)},
                    {"ConnectionColor", ColorTranslator.ToHtml(DObj.connectionColor)},
                    {"EntryColor", ColorTranslator.ToHtml(DObj.entryColor)},
                    {"ReplyColor", ColorTranslator.ToHtml(DObj.replyColor)},
                    {"EntryPenColor", ColorTranslator.ToHtml(DObj.entryPenColor)},
                    {"ReplyPenColor", ColorTranslator.ToHtml(DObj.replyPenColor)},
                    {"GraphBackgroundColor", ColorTranslator.ToHtml(DObj.graphBackgroundColor)},
                    {"BoxColor", ColorTranslator.ToHtml(DObj.boxColor)},
                    {"BoxTextColor", ColorTranslator.ToHtml(DObj.boxTextColor)},
                    {"LinesAtTop", DBox.LinesAtTop},
                    {"OutputNumbers", DObj.OutputNumbers},
                    {"HideUnrelatedConnectionsOnSelection", hideUnrelatedConnectionsOnSelection},
                    {"AutoSaveMode", (int)SaveViewMode},
                    {"LayoutMode", (int)LayoutMode},
                    {"RowSpace", RowSpace},
                    {"ColumnSpace", ColumnSpace},
                    {"WaterfallSpace", WaterfallSpace},
                    {"LastTheme", Settings.Global_Theme},
                    {"LastThemeDarkMode", Settings.Global_DarkMode_Enabled},
                };
                try
                {
                    if (!Directory.Exists(DialogueEditorDataFolder))
                        Directory.CreateDirectory(DialogueEditorDataFolder);
                    string tempPath = $"{OptionsPath}.{Guid.NewGuid():N}.tmp";
                    File.WriteAllText(tempPath, JsonConvert.SerializeObject(options));
                    File.Move(tempPath, OptionsPath, true);
                }
                catch
                {
                    // Best-effort options persistence on close
                }
            }

            // Unsubscribe from theme/settings changes and cancel background work synchronously
            ThemeManager.ThemeChanged -= OnThemeChanged;
            Settings.StaticPropertyChanged -= OnGlobalSettingChanged;
            ConversationSummaryDatabase.LabelsChanged -= OnConversationLabelsChanged;
            ScottinaPreset.Applied -= OnScottinaPresetApplied;
            CancelPendingOwnerFriendlyNameResolution();
            CancelPendingBackParse();
            pendingInterpDataEditorsReload?.Abort();
            pendingInterpDataEditorsReload = null;

            EndInlineLineStrRefEdit(false);
            EndInlinePlotFieldEdit(false);
            SelectedDialogueNode = null;
            MirrorDialogueNode = null;
            NodeExportIdQueuedForFocusing = null;

            // Clean up graph objects, cache, and embedded editors to prevent leaks
            graphEditor.Camera.MouseDown -= backMouseDown_Handler;
            graphEditor.Camera.MouseUp -= back_MouseUp;
            graphEditor.Camera.ViewTransformChanged -= graphEditor_ViewTransformChanged;
            graphEditor.Click -= graphEditor_Click;
            graphEditor.DragDrop -= DialogueEditor_DragDrop;
            graphEditor.DragEnter -= DialogueEditor_DragEnter;
            ClearConversationGraphCache(disposeAll: true);
            DisposeGraphObjects(CurrentObjects);
            CurrentObjects.Clear();
            SelectedObjects.Clear();
            PlotSectionStates.Clear();
            InvalidateInterpChildrenCache();

            embeddedSequenceEditor?.DisposeEmbeddedContent();
            embeddedSequenceEditor = null;
            SequenceEditorHost.Content = null;

            graphEditor.Dispose();
            ClearInterpDataTree();
            Properties_InterpreterWPF.Dispose();
            InterpData_InterpreterWPF.Dispose();
            InterpData_MetadataEditor.Dispose();
            InterpData_CurveEditor.Dispose();
            InterpData_CurveEditor3D.Dispose();
            SoundpanelWPF_F.Dispose();
            SoundpanelWPF_M.Dispose();
            FaceFXAnimSetEditorControl_F.Dispose();
            FaceFXAnimSetEditorControl_M.Dispose();
            GraphHost.Child = null; //This seems to be required to clear OnChildGotFocus handler from WinFormsHost
            GraphHost.Dispose();
            windowClosedCts.Dispose();
            DataContext = null;
            DispatcherHelper.EmptyQueue();
            RecentsController?.Dispose();
        }

        private void graphEditor_ViewTransformChanged(object sender, PPropertyEventArgs e)
        {
            if (inlineLineStrRefNode != null)
            {
                UpdateInlineLineStrRefEditorPosition(inlineLineStrRefNode);
            }
            if (inlinePlotFieldNode != null)
            {
                UpdateInlinePlotFieldEditorPosition(inlinePlotFieldNode);
            }
        }

        private void OpenPackage()
        {
            OpenFileDialog d = AppDirectories.GetOpenPackageDialog();
            if (DirectoryMemory.ShowDialog(d) == true)
            {
                try
                {
                    LoadFile(d.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Unable to open file:\n" + ex.Message);
                }
            }
        }
        private bool PackageIsLoaded()
        {
            //System.Diagnostics.Debug.WriteLine("Package Is Loaded.");
            return Pcc != null;
        }

        public void LoadFile(string fileName, int uIndex)
        {
            LoadFile(fileName);
            SelectConversation(uIndex);
        }

        public void LoadFile(string fileName) => Load(fileName, null);

        /// <summary>Opens <paramref name="package"/>, which another tool has open, and selects its conversation <paramref name="uIndex"/>, if given</summary>
        public void LoadPackage(IMEPackage package, int uIndex = 0)
        {
            Load(package.FilePath, package);
            SelectConversation(uIndex);
        }

        private void SelectConversation(int uIndex)
        {
            var convo = Conversations.FirstOrDefault(c => c.UIndex == uIndex);
            if (convo != null)
            {
                Conversations_ListBox.SelectedItem = convo;
            }
        }

        private void Load(string fileName, IMEPackage package)
        {
            CancelPendingOwnerFriendlyNameResolution();
            CancelPendingBackParse();
            ClearSelectionHistory();
            EndInlineLineStrRefEdit(false);
            EndInlinePlotFieldEdit(false);
            ClearConversationGraphCache(disposeAll: true);
            DisposeGraphObjects(CurrentObjects);
            CurrentObjects.Clear();
            PlotSectionStates.Clear();
            InvalidateInterpChildrenCache();
            try
            {
                speakerNodeFilterSpeakerId = null;
                Conversations.ClearEx();
                SelectedSpeakerList.ClearEx();
                SelectedObjects.ClearEx();
                SelectedDialogueNode = null;
                MirrorDialogueNode = null;
                SelectedConv = null;

                LoadMEPackage(fileName, package);
                CurrentFile = Path.GetFileName(fileName);
                LoadConversations();
                if (Conversations.IsEmpty())
                {
                    UnloadFile();
                    MessageBox.Show("This file does not contain any Conversations!");
                    return;
                }
                FirstParse();
                RightBarColumn.Width = new GridLength(0);
                graphEditor.nodeLayer.RemoveAllChildren();
                graphEditor.edgeLayer.RemoveAllChildren();

                RecentsController.AddRecent(fileName, false, Pcc?.Game);
                RecentsController.SaveRecentList(true);

                Title = fileName;
                StatusText = null;

                string pccFileName = Path.GetFileName(Pcc.FilePath) ?? string.Empty;
                string pccBaseName = Path.GetFileNameWithoutExtension(pccFileName);
                string pccExt = Path.GetExtension(pccFileName);
                if (Pcc.Game.IsGame1())
                {
                    Level = Pcc.Localization == MELocalization.None && !string.IsNullOrEmpty(pccBaseName)
                        ? $"{pccBaseName}_LOC_INT{pccExt}"
                        : pccFileName;
                }
                else
                {
                    int locIndex = pccBaseName.LastIndexOf("_LOC_", StringComparison.OrdinalIgnoreCase);
                    Level = locIndex > 0
                        ? $"{pccBaseName[..locIndex]}.pcc"
                        : pccFileName;
                }

                //Build Animset list
                FFXAnimsets.ClearEx();
                foreach (var exp in Pcc.Exports.Where(exp => exp.ClassName == "FaceFXAnimSet"))
                {
                    FFXAnimsets.Add(exp);
                }

                UpdateEmbeddedSequenceEditor();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error:\n" + ex.Message);
                Title = "";
                UnloadFile();
            }
        }
        private void UnloadFile()
        {
            CancelPendingOwnerFriendlyNameResolution();
            CancelPendingBackParse();
            pendingInterpDataEditorsReload?.Abort();
            pendingInterpDataEditorsReload = null;
            ClearSelectionHistory();
            RightBarColumn.Width = new GridLength(0);
            speakerNodeFilterSpeakerId = null;
            EndInlineLineStrRefEdit(false);
            EndInlinePlotFieldEdit(false);
            SelectedDialogueNode = null;
            MirrorDialogueNode = null;
            NodeExportIdQueuedForFocusing = null;
            SelectedObjects.ClearEx();
            SelectedConv = null;
            CurrentLoadedExport = null;
            Conversations.ClearEx();
            ConversationsSearchBox?.Clear();
            ConversationsFilterText = string.Empty;
            SelectedSpeakerList.ClearEx();
            RebuildSpeakerNodeFilterMenu();
            Properties_InterpreterWPF.UnloadExport();
            UnloadInterpDataEditors();
            SoundpanelWPF_F.UnloadExport();
            SoundpanelWPF_M.UnloadExport();
            FaceFXAnimSetEditorControl_F.UnloadExport();
            FaceFXAnimSetEditorControl_M.UnloadExport();
            ClearInlineLinkEditor();
            ClearInterpDataTree();
            ClearConversationGraphCache(disposeAll: true);
            DisposeGraphObjects(CurrentObjects);
            CurrentObjects.Clear();
            PlotSectionStates.Clear();
            InvalidateInterpChildrenCache();
            graphEditor.nodeLayer.RemoveAllChildren();
            graphEditor.edgeLayer.RemoveAllChildren();
            CurrentFile = null;
            UnLoadMEPackage();
            StatusText = string.Empty;
        }
        #endregion Startup/Exit

        #region Parsing
        private void LoadConversations()
        {
            Conversations.ClearEx();
            foreach (var exp in Pcc.Exports.Where(exp => exp.ClassName.Equals("BioConversation")))
            {
                Conversations.Add(new ConversationExtended(exp));
            }
        }

        private bool CanGenerateBlankBioConversation()
        {
            return Pcc != null && PackageEditorExperimentsScottina.SupportsBlankBioConversation(Pcc.Game);
        }

        private void GenerateBlankBioConversation()
        {
            if (Pcc == null)
            {
                return;
            }

            if (!CanGenerateBlankBioConversation())
            {
                MessageBox.Show(this,
                    "Blank BioConversation generation is available for LE1, LE2, LE3, and ME3 packages.",
                    "Generate Blank BioConversation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            (string TopPackageName, string ConversationName, string CustomLabel)? names =
                PackageEditorExperimentsScottina.PromptForBlankBioConversationNames(this);
            if (names == null)
            {
                return;
            }

            string topPackageName = names.Value.TopPackageName;
            string conversationName = names.Value.ConversationName;
            string customLabel = names.Value.CustomLabel;

            if (Pcc.FindExport(topPackageName, "Package") != null)
            {
                MessageBox.Show(this,
                    $"A top-level package named '{topPackageName}' already exists. Choose a new name to avoid modifying existing assets.",
                    "Generate Blank BioConversation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                (ExportEntry bioConversation, List<ExportEntry> referencedExports) =
                    PackageEditorExperimentsScottina.GenerateBlankBioConversationAssets(
                        Pcc, topPackageName, conversationName);

                ConversationSummaryDatabase.InvalidatePackage(Pcc);
                if (!string.IsNullOrWhiteSpace(customLabel))
                {
                    ConversationLabelService.SetUserLabel(Pcc.Game, bioConversation.ObjectName.Instanced, customLabel);
                }

                var conversation = new ConversationExtended(bioConversation);
                conversation.LoadConversation(TLKLookup, detailedParse: true);
                conversation.IsFirstParsed = true;
                ApplyOwnerFriendlyName(conversation);
                Conversations.Add(conversation);

                foreach (ExportEntry export in referencedExports.Where(export => export.ClassName == "FaceFXAnimSet"))
                {
                    FFXAnimsets.Add(export);
                }

                Conversations_ListBox.SelectedItem = conversation;
                MessageBox.Show(this,
                    $"Created '{bioConversation.InstancedFullPath}' with blank player, owner, and non-speaker FaceFX assets.",
                    "Generate Blank BioConversation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    ex.FlattenException(),
                    "Generate Blank BioConversation",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        private void CancelPendingBackParse()
        {
            try
            {
                backParseCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                BackQueue?.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }

            BackParser?.CancelAsync();
            backParseCts = null;
            BackQueue = null;
            BackParser = null;
        }

        private async void FirstParse()
        {
            CancelPendingBackParse();
            var localCts = new CancellationTokenSource();
            var localQueue = new BlockingCollection<ConversationExtended>();
            var localWorker = new BackgroundWorker
            {
                WorkerReportsProgress = true,
                WorkerSupportsCancellation = true
            };
            backParseCts = localCts;
            BackQueue = localQueue;
            BackParser = localWorker;

            CancellationToken ct = localCts.Token;
            localWorker.DoWork += (_, _) => BackParse(localQueue, ct);
            localWorker.RunWorkerCompleted += (_, _) =>
            {
                localQueue.Dispose();
                localCts.Dispose();
                localWorker.Dispose();
#if DEBUG
                Debug.WriteLine("BackParse Done");
#endif
            };
            localWorker.RunWorkerAsync();

            try
            {
                if (!TLKLoader.TlkFirstLoadDone)
                {
                    bool waitingfortlks = true;
                    while (waitingfortlks && !ct.IsCancellationRequested && !isWindowClosing)
                    {
                        waitingfortlks = await CheckProcess(100, TLKLoader.TlkFirstLoadDone, true);
                    }
                }

                if (ct.IsCancellationRequested || isWindowClosing || Pcc == null)
                {
                    return;
                }

                if (SelectedConv != null && SelectedConv.IsFirstParsed == false) //Get Active setup pronto.
                {
                    SelectedConv.ParseStartingList();
                    SelectedConv.ParseSpeakers();
                    ApplyOwnerFriendlyName(SelectedConv);
                    GenerateSpeakerList();
                    SelectedConv.ParseEntryList(TLKLookup);
                    SelectedConv.ParseReplyList(TLKLookup);
                    SelectedConv.ParseScripts();
                    SelectedConv.ParseNSFFX();
                    SelectedConv.ParseSequence();
                    if (ApplyOwnerFriendlyName(SelectedConv))
                    {
                        RefreshOwnerSpeakerUi(rebuildGraph: false);
                    }
                    SelectedConv.ParseWwiseBank();
                    SelectedConv.ParseStageDirections(TLKLookup);

                    SelectedConv.IsFirstParsed = true;
                    SelectedConv.DetailedParse();
                    if (NodeExportIdQueuedForFocusing.HasValue)
                    {
                        RefreshView();
                        if (!TryFocusQueuedDialogueNode())
                        {
                            NodeExportIdQueuedForFocusing = null;
                        }
                    }
                }

                foreach (var conv in Conversations.Where(conv => conv.IsFirstParsed == false).ToList()) //Get Speakers entry and replies plus convo data first
                {
                    if (ct.IsCancellationRequested || isWindowClosing || Pcc == null)
                    {
                        break;
                    }

                    conv.ParseStartingList();
                    conv.ParseSpeakers();
                    ApplyOwnerFriendlyName(conv);
                    conv.ParseEntryList(TLKLookup);
                    conv.ParseReplyList(TLKLookup);
                    conv.ParseScripts();
                    conv.ParseNSFFX();
                    conv.ParseSequence();
                    conv.ParseWwiseBank();
                    conv.ParseStageDirections(TLKLookup);
                    conv.IsFirstParsed = true;

                    if (!conv.IsParsed && !localQueue.IsAddingCompleted)
                    {
                        localQueue.Add(conv);
                    }
                }
#if DEBUG
                Debug.WriteLine("FirstParse Done");
#endif
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                // Cancelled or closed during parse
            }
            finally
            {
                try
                {
                    if (!localQueue.IsAddingCompleted)
                    {
                        localQueue.CompleteAdding();
                    }
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        public static string GetReplyCategoryDisplayText(EReplyCategory category)
        {
            return category switch
            {
                EReplyCategory.REPLY_CATEGORY_DEFAULT => "Default (Right Middle)",
                EReplyCategory.REPLY_CATEGORY_AGREE => "Agree (Right Top)",
                EReplyCategory.REPLY_CATEGORY_DISAGREE => "Disagree (Right Bottom)",
                EReplyCategory.REPLY_CATEGORY_FRIENDLY => "Friendly (Left Top)",
                EReplyCategory.REPLY_CATEGORY_HOSTILE => "Hostile (Left Bottom)",
                EReplyCategory.REPLY_CATEGORY_INVESTIGATE => "Investigate (Left Middle)",
                EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT => "Paragon Interrupt",
                EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT => "Renegade Interrupt",
                _ => category.ToString()
            };
        }

        public static string GetReplyCategoryDisplayText(string category)
        {
            return Enum.TryParse(category, out EReplyCategory replyCategory)
                ? GetReplyCategoryDisplayText(replyCategory)
                : category;
        }

        internal void EnsureInterruptTrackForReplyCategory(DialogueNodeExtended sourceNode, string replyCategory)
        {
            if (!Enum.TryParse(replyCategory, out EReplyCategory category)
                || category is not EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT
                    and not EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT
                || sourceNode?.InterpData is not ExportEntry interpData
                || Pcc == null)
            {
                return;
            }

            ExportEntry directorGroup = null;
            var interpGroups = interpData.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups");
            if (interpGroups != null)
            {
                foreach (var groupRef in interpGroups)
                {
                    if (!Pcc.TryGetUExport(groupRef.Value, out ExportEntry group)
                        || group.ClassName is not "InterpGroupDirector" and not "InterpDirector")
                    {
                        continue;
                    }

                    directorGroup ??= group;
                    var interpTracks = group.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks");
                    if (interpTracks?.Any(trackRef => Pcc.TryGetUExport(trackRef.Value, out ExportEntry track)
                                                      && track.IsA("BioEvtSysTrackInterrupt")) == true)
                    {
                        return;
                    }
                }
            }

            directorGroup ??= MatineeHelper.AddNewGroupDirectorToInterpData(interpData);
            ExportEntry interruptTrack = MatineeHelper.AddNewTrackToGroup(directorGroup, "BioEvtSysTrackInterrupt");
            MatineeHelper.AddDefaultPropertiesToTrack(interruptTrack);
        }


        private static void BackParse(BlockingCollection<ConversationExtended> queue, CancellationToken ct)
        {
#if DEBUG
            Debug.WriteLine("BackParse Starting");
#endif
            try
            {
                foreach (var conv in queue.GetConsumingEnumerable(ct))
                {
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    conv.DetailedParse();
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled due to reload/unload/close
            }
        }

        private string TLKLookup(int id, IMEPackage package)
        {
            return GetDisplayTlkText(id, package);
        }

        private void CancelPendingOwnerFriendlyNameResolution()
        {
            var cts = Interlocked.Exchange(ref ownerFriendlyNameCts, null);
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                finally
                {
                    cts.Dispose();
                }
            }
        }

        private CancellationToken ResetOwnerFriendlyNameCancellationToken()
        {
            CancelPendingOwnerFriendlyNameResolution();
            var cts = new CancellationTokenSource();
            ownerFriendlyNameCts = cts;
            return cts.Token;
        }

        private CancellationToken GetOrCreateOwnerFriendlyNameCancellationToken()
        {
            return (ownerFriendlyNameCts ??= new CancellationTokenSource()).Token;
        }

        private void OnGlobalSettingChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(Settings.Global_UseOwnerFriendlyNames))
            {
                return;
            }

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => RefreshOwnerFriendlyNamesForSettingChange()));
                return;
            }

            RefreshOwnerFriendlyNamesForSettingChange();
        }

        private void RefreshOwnerFriendlyNamesForSettingChange()
        {
            if (Pcc == null)
            {
                return;
            }

            ResetOwnerFriendlyNameCancellationToken();

            bool anySpeakerChanged = false;
            foreach (var conv in Conversations)
            {
                if (conv.IsFirstParsed)
                {
                    anySpeakerChanged |= ApplyOwnerFriendlyName(conv, queueAsyncIfNeeded: true);
                }
            }

            if (SelectedConv != null)
            {
                anySpeakerChanged |= ApplyOwnerFriendlyName(SelectedConv, queueAsyncIfNeeded: true);
            }

            foreach (var root in InterpDataTreeNodes)
            {
                foreach (var tv in root.FlattenTree())
                {
                    tv.RefreshSubTextIfLoaded();
                }
            }

            if (anySpeakerChanged)
            {
                ClearConversationGraphCache();
                if (SelectedConv != null)
                {
                    RefreshOwnerSpeakerUi(rebuildGraph: true);
                }
            }
        }

        private void RefreshOwnerSpeakerUi(bool rebuildGraph)
        {
            RebuildSpeakerNodeFilterMenu();
            Speakers_ListBox?.Items.Refresh();
            Node_Combo_Spkr?.Items.Refresh();
            Node_Combo_Lstnr?.Items.Refresh();

            if (rebuildGraph && SelectedConv != null && CurrentObjects.Count > 0)
            {
                GenerateGraph(true);
            }
        }

        private static void PopulateSpeakerFriendlyNames(ConversationExtended conversation)
        {
            if (conversation?.Export?.FileRef is not IMEPackage package || conversation.Speakers == null)
            {
                return;
            }

            foreach (SpeakerExtended speaker in conversation.Speakers)
            {
                if (speaker == null || speaker.SpeakerID < 0)
                {
                    continue;
                }

                if (speaker.StrRefID <= 0)
                {
                    int strRefId = LookupTagRef(speaker.SpeakerName, package.Game);
                    if (strRefId > 0)
                    {
                        speaker.StrRefID = strRefId;
                        speaker.FriendlyName = GlobalFindStrRefbyID(strRefId, package);
                    }
                }
                else if (string.IsNullOrWhiteSpace(speaker.FriendlyName))
                {
                    speaker.FriendlyName = GlobalFindStrRefbyID(speaker.StrRefID, package);
                }
            }
        }

        private bool ApplyOwnerFriendlyName(ConversationExtended conversation, bool queueAsyncIfNeeded = true)
        {
            if (conversation?.Export?.FileRef == null || conversation.Speakers == null)
            {
                return false;
            }

            PopulateSpeakerFriendlyNames(conversation);

            var ownerSpeaker = conversation.Speakers.FirstOrDefault(speaker => speaker.SpeakerID == -1);
            if (ownerSpeaker == null)
            {
                return false;
            }

            string previousFriendlyName = ownerSpeaker.FriendlyName;
            string defaultFriendlyName = ownerSpeaker.StrRefID > 0
                ? GlobalFindStrRefbyID(ownerSpeaker.StrRefID, conversation.Export.FileRef)
                : null;

            if (!Settings.Global_UseOwnerFriendlyNames)
            {
                ownerSpeaker.FriendlyName = defaultFriendlyName;
                return !string.Equals(previousFriendlyName, ownerSpeaker.FriendlyName, StringComparison.Ordinal);
            }

            string ownerFriendlyName = null;
            bool resolvedNow = false;

            if (conversation.Sequence is ExportEntry seqExport
                && seqExport.FileRef != null
                && !ReferenceEquals(seqExport.FileRef, conversation.Export.FileRef))
            {
                ConversationOwnerFriendlyNameResolver.TryGetConversationOwnerFriendlyName(
                    seqExport.FileRef,
                    conversation.ConvName,
                    out ownerFriendlyName);
                resolvedNow = !string.IsNullOrWhiteSpace(ownerFriendlyName);
            }

            if (!resolvedNow)
            {
                resolvedNow = ConversationOwnerFriendlyNameResolver.TryGetConversationOwnerFriendlyName(
                    conversation.Export,
                    out ownerFriendlyName);
            }

            if (!string.IsNullOrWhiteSpace(ownerFriendlyName))
            {
                ownerSpeaker.FriendlyName = ActorTagLookup.FormatTagInline(ownerFriendlyName, conversation.Export.FileRef);
                return !string.Equals(previousFriendlyName, ownerSpeaker.FriendlyName, StringComparison.Ordinal);
            }

            if (resolvedNow)
            {
                ownerSpeaker.FriendlyName = defaultFriendlyName;
                return !string.Equals(previousFriendlyName, ownerSpeaker.FriendlyName, StringComparison.Ordinal);
            }

            if (queueAsyncIfNeeded)
            {
                QueueAsyncOwnerFriendlyNameResolution(conversation);
            }

            return false;
        }

        private async void QueueAsyncOwnerFriendlyNameResolution(ConversationExtended conversation)
        {
            if (conversation?.Export?.FileRef is not IMEPackage capturedPackage || !Settings.Global_UseOwnerFriendlyNames)
            {
                return;
            }

            CancellationToken token = GetOrCreateOwnerFriendlyNameCancellationToken();
            string resolved;
            try
            {
                resolved = await ConversationOwnerFriendlyNameResolver.ResolveConversationOwnerFriendlyNameAsync(
                    conversation.Export,
                    token);
            }
            catch
            {
                return;
            }

            if (token.IsCancellationRequested
                || !ReferenceEquals(Pcc, capturedPackage)
                || !Settings.Global_UseOwnerFriendlyNames
                || string.IsNullOrWhiteSpace(resolved))
            {
                return;
            }

            string formattedResolved = ActorTagLookup.FormatTagInline(resolved, capturedPackage);
            bool sourceChanged = false;
            bool changedSelected = false;
            var sourceOwner = conversation.Speakers?.FirstOrDefault(s => s.SpeakerID == -1);
            if (sourceOwner != null && !string.Equals(sourceOwner.FriendlyName, formattedResolved, StringComparison.Ordinal))
            {
                sourceOwner.FriendlyName = formattedResolved;
                sourceChanged = true;
                RemoveConversationGraphCache([conversation.UIndex]);
            }

            if (SelectedConv != null && SelectedConv.UIndex == conversation.UIndex)
            {
                var selectedOwner = SelectedConv.Speakers?.FirstOrDefault(s => s.SpeakerID == -1);
                if (selectedOwner != null && !string.Equals(selectedOwner.FriendlyName, formattedResolved, StringComparison.Ordinal))
                {
                    selectedOwner.FriendlyName = formattedResolved;
                    changedSelected = true;
                }
                else if (sourceChanged && ReferenceEquals(sourceOwner, selectedOwner))
                {
                    changedSelected = true;
                }

                var listOwner = SelectedSpeakerList.FirstOrDefault(s => s.SpeakerID == -1);
                if (listOwner != null && !string.Equals(listOwner.FriendlyName, formattedResolved, StringComparison.Ordinal))
                {
                    listOwner.FriendlyName = formattedResolved;
                    changedSelected = true;
                }
            }

            if (changedSelected)
            {
                RemoveConversationGraphCache([conversation.UIndex]);
                RefreshOwnerSpeakerUi(rebuildGraph: true);
            }
        }

        private static string GetDisplayTlkText(int id, IMEPackage package)
        {
            return RemoveWrappingQuotes(GlobalFindStrRefbyID(id, package));
        }

        private void GenerateSpeakerList()
        {
            PopulateSpeakerFriendlyNames(SelectedConv);
            SelectedSpeakerList.ClearEx();

            foreach (var spkr in SelectedConv.Speakers)
            {
                SelectedSpeakerList.Add(spkr);
            }

            RebuildListenersList();
            RebuildSpeakerNodeFilterMenu();
        }

        private void RebuildListenersList()
        {
            ListenersList.ClearEx();
            ListenersList.Add(new SpeakerExtended(-3, "None"));
            foreach (var spkr in SelectedSpeakerList)
            {
                ListenersList.Add(spkr);
            }
        }

        private bool NodeMatchesSpeakerNodeFilter(DiagNode node)
        {
            if (!speakerNodeFilterSpeakerId.HasValue || node?.Node == null)
            {
                return false;
            }

            int speakerId = speakerNodeFilterSpeakerId.Value;
            return node.Node.SpeakerIndex == speakerId || node.Node.SpeakerTag?.SpeakerID == speakerId;
        }

        private HashSet<DiagNode> GetSpeakerNodeFilterMatchedNodes()
        {
            return speakerNodeFilterSpeakerId.HasValue
                ? CurrentObjects.OfType<DiagNode>().Where(NodeMatchesSpeakerNodeFilter).ToHashSet()
                : null;
        }

        private HashSet<DObj> GetSpeakerNodeFilterVisibleObjects(HashSet<DiagNode> matchedNodes)
        {
            if (matchedNodes == null)
            {
                return null;
            }

            HashSet<DObj> visibleObjects = matchedNodes.Cast<DObj>().ToHashSet();

            if (graphEditor?.edgeLayer == null)
            {
                return visibleObjects;
            }

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                var originNode = edge.originator as DiagNode;
                DObj endOwner = edge.GetEndOwner();
                var endNode = endOwner as DiagNode;

                if ((originNode != null && matchedNodes.Contains(originNode))
                    || (endNode != null && matchedNodes.Contains(endNode)))
                {
                    if (edge.originator != null)
                    {
                        visibleObjects.Add(edge.originator);
                    }

                    if (endOwner != null)
                    {
                        visibleObjects.Add(endOwner);
                    }
                }
            }

            return visibleObjects;
        }

        private void RebuildSpeakerNodeFilterMenu()
        {
            if (FindName("SpeakerNodeFilter_MenuItem") is not MenuItem speakerNodeFilterMenuItem)
            {
                return;
            }

            speakerNodeFilterMenuItem.Items.Clear();
            speakerNodeFilterMenuItem.IsEnabled = SelectedConv != null && SelectedSpeakerList.Count > 0;

            var offItem = new MenuItem
            {
                Header = "Off",
                IsCheckable = true,
                IsChecked = !speakerNodeFilterSpeakerId.HasValue
            };
            offItem.Click += SpeakerNodeFilterOff_Click;
            speakerNodeFilterMenuItem.Items.Add(offItem);

            if (SelectedSpeakerList.Count == 0)
            {
                return;
            }

            speakerNodeFilterMenuItem.Items.Add(new Separator());
            foreach (SpeakerExtended speaker in SelectedSpeakerList)
            {
                var item = new MenuItem
                {
                    Header = $"{speaker.SpeakerID}: {speaker.DisplayName}",
                    IsCheckable = true,
                    IsChecked = speakerNodeFilterSpeakerId == speaker.SpeakerID,
                    Tag = speaker.SpeakerID
                };
                item.Click += SpeakerNodeFilterSpeaker_Click;
                speakerNodeFilterMenuItem.Items.Add(item);
            }
        }

        private void SpeakerNodeFilterOff_Click(object sender, RoutedEventArgs e)
        {
            speakerNodeFilterSpeakerId = null;
            RebuildSpeakerNodeFilterMenu();
            UpdateSelectedConnectionHighlighting();
            graphEditor?.Refresh();
        }

        private void SpeakerNodeFilterSpeaker_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menuItem || menuItem.Tag is not int speakerId)
            {
                return;
            }

            speakerNodeFilterSpeakerId = speakerNodeFilterSpeakerId == speakerId ? null : speakerId;
            RebuildSpeakerNodeFilterMenu();
            UpdateSelectedConnectionHighlighting();
            graphEditor?.Refresh();
        }

        private void ApplySpeakerNodeHighlighting()
        {
            int selectedSpeakerId = SelectedSpeaker?.SpeakerID ?? -3;
            bool shouldHighlight = SelectedConv != null && selectedSpeakerId >= -2;

            foreach (var diagNode in CurrentObjects.OfType<DiagNode>())
            {
                diagNode.IsSpeakerHighlighted = shouldHighlight
                    && (diagNode.Node?.SpeakerIndex == selectedSpeakerId
                        || diagNode.Node?.SpeakerTag?.SpeakerID == selectedSpeakerId);
            }

            UpdateSelectedConnectionHighlighting();
        }

        private void UpdateSelectedConnectionHighlighting()
        {
            if (graphEditor?.edgeLayer == null)
            {
                return;
            }

            HashSet<DiagNode> matchedSpeakerNodes = GetSpeakerNodeFilterMatchedNodes();
            HashSet<DObj> speakerVisibleObjects = GetSpeakerNodeFilterVisibleObjects(matchedSpeakerNodes);
            if (speakerVisibleObjects != null && SelectedObjects.Any(obj => !speakerVisibleObjects.Contains(obj)))
            {
                ClearGraphSelection();
                return;
            }

            foreach (DObj graphObject in CurrentObjects)
            {
                bool isVisible = speakerVisibleObjects?.Contains(graphObject) ?? true;
                graphObject.Visible = isVisible;
                graphObject.Pickable = isVisible;
            }

            HashSet<DObj> selectedGraphObjects = SelectedObjects.OfType<DObj>().ToHashSet();
            bool hasSelection = selectedGraphObjects.Count > 0;

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                bool isStartConnection = edge.originator is DStart;
                bool matchesSpeakerFilter = speakerVisibleObjects == null
                    || ((edge.originator is DiagNode originNode && matchedSpeakerNodes.Contains(originNode))
                        || (edge.GetEndOwner() is DiagNode endNode && matchedSpeakerNodes.Contains(endNode)));
                bool isConnectedToSelection = hasSelection
                    && (selectedGraphObjects.Contains(edge.originator)
                        || selectedGraphObjects.Contains(edge.GetEndOwner()));

                edge.Visible = matchesSpeakerFilter
                    && (isStartConnection || !hideUnrelatedConnectionsOnSelection || !hasSelection || isConnectedToSelection);
                edge.Pickable = edge.Visible;
                edge.ApplyVisualState(isConnectedToSelection, matchesSpeakerFilter && !isStartConnection && hasSelection && !isConnectedToSelection);
            }
        }

        private void ParseNodeData(DialogueNodeExtended node)
        {
            try
            {
                var nodeprop = node.NodeProp;
                node.Listener = nodeprop.GetProp<IntProperty>("nListenerIndex");  //ME3//ME2//ME1
                if (node.IsReply)
                {
                    node.IsSkippable = false; //ME3/
                    node.IsUnskippable = nodeprop.GetProp<BoolProperty>("bUnskippable");
                }
                else
                {
                    node.IsSkippable = nodeprop.GetProp<BoolProperty>("bSkippable"); //ME3/
                    node.IsUnskippable = false;
                }
                node.ConditionalParam = nodeprop.GetProp<IntProperty>("nConditionalParam");
                node.TransitionParam = nodeprop.GetProp<IntProperty>("nStateTransitionParam");
                node.CameraIntimacy = nodeprop.GetProp<IntProperty>("nCameraIntimacy");
                node.ExportID = nodeprop.GetProp<IntProperty>("nExportID");
                node.IsAmbient = nodeprop.GetProp<BoolProperty>("bAmbient");
                node.IsNonTextLine = nodeprop.GetProp<BoolProperty>("bNonTextLine");
                node.IgnoreBodyGesture = nodeprop.GetProp<BoolProperty>("bIgnoreBodyGestures");
                node.GUIStyle = nodeprop.GetProp<EnumProperty>("eGUIStyle") is { } guiStyleProp
                    && Enum.TryParse<EConvGUIStyles>(guiStyleProp.Value.Name, out var parsedGuiStyle)
                    ? parsedGuiStyle
                    : EConvGUIStyles.GUI_STYLE_NONE;
                bool isNotGame3Reply = true;
                if (Pcc.Game.IsGame3())
                {
                    node.HideSubtitle = nodeprop.GetProp<BoolProperty>("bAlwaysHideSubtitle");
                    if (node.IsReply)
                    {
                        isNotGame3Reply = false;
                        node.IsDefaultAction = nodeprop.GetProp<BoolProperty>("bIsDefaultAction");
                        node.IsMajorDecision = nodeprop.GetProp<BoolProperty>("bIsMajorDecision");
                    }
                }
                if (isNotGame3Reply)
                {
                    //cannot set these unconditionally earlier, since the propertychanged event will alter the nodeProp, overwriting the real value!
                    node.IsDefaultAction = false;
                    node.IsMajorDecision = false;
                }

                var lengthprop = node.InterpData?.GetProperty<FloatProperty>("InterpLength");
                if (lengthprop != null)
                {
                    node.InterpLength = lengthprop.Value;
                }

                if (node.FiresConditional)
                {
                    node.ConditionalPlotPath = PlotDatabases.FindPlotConditionalPathByID(node.ConditionalOrBool, Pcc.Game);
                }
                else
                {
                    node.ConditionalPlotPath = PlotDatabases.FindPlotBoolPathByID(node.ConditionalOrBool, Pcc.Game);
                }
                node.TransitionPlotPath = PlotDatabases.FindPlotTransitionPathByID(node.Transition, Pcc.Game);
            }
            catch (Exception e) when (App.IsDebug)
            {
                throw new Exception("DiagNodeParse Failed.", e);
            }
        }

        public int ParseActorsNames(ConversationExtended conv, string tag)
        {
            if (Pcc.Game.IsGame1())
            {
                try
                {
                    ExportEntry actor = Pcc.Exports.FirstOrDefault(xp =>
                        xp.ClassName == "BioPawn" && xp.GetProperty<NameProperty>("Tag")?.Value.Instanced == tag);
                    if (actor == null)
                        return 0;
                    var behav = actor.GetProperty<ObjectProperty>("m_oBehavior");
                    if (behav == null || !Pcc.TryGetUExport(behav.Value, out var behavExp))
                        return 0;
                    var set = behavExp.GetProperty<ObjectProperty>("m_oActorType");
                    if (set == null || !Pcc.TryGetUExport(set.Value, out var setExp))
                        return 0;
                    var strrefprop = setExp.GetProperty<StringRefProperty>("ActorGameNameStrRef");
                    if (strrefprop != null)
                    {
                        return strrefprop.Value;
                    }
                }
                catch
                {
                    return -2;
                }
            }

            // ME2/ME3 need to load non-LOC file.  Or parse a JSON.

            return 0;
        }
        #endregion Parsing

        #region RecreateToFile
        public static void PushConvoToFile(ConversationExtended convo)
        {
            convo.Export.WriteProperties(convo.BioConvo);
        }
        public void PushLocalGraphChanges(DiagNode obj, bool persistConversation = true)
        {
            IsLocalUpdate = true;
            if (persistConversation)
            {
                RecreateNodesToProperties(SelectedConv);
            }

            float newX = obj.X + obj.OffsetX;
            float newY = obj.Y + obj.OffsetY;
            obj.SyncIdentityFromNode();
            obj.RemoveConnections();
            obj.RemoveAllChildren();
            obj.GetOutputLinks(obj.Node);
            obj.Layout(newX, newY);
            obj.RecreateConnections(CurrentObjects);

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }

            UpdateSelectedConnectionHighlighting();
            if (inlineLinkEditorNode?.NodeUID == obj.NodeUID)
            {
                LoadInlineLinkEditor(obj);
            }
            graphEditor.Refresh();
        }

        public void RetargetStartLinkInPlace(DStart start, DiagNodeEntry end)
        {
            if (start == null || end == null || SelectedConv == null || !SelectedConv.StartingList.ContainsKey(start.Order))
            {
                return;
            }

            IsLocalUpdate = true;
            SelectedConv.StartingList[start.Order] = end.Node.NodeCount;
            start.RetargetLinkInPlace(end);
            RecreateNodesToProperties(SelectedConv);
            Start_ListBoxUpdate();
            UpdateSelectedConnectionHighlighting();
            graphEditor.Refresh();
        }

        private void RemoveGraphObject(DObj obj)
        {
            if (obj == null)
            {
                return;
            }

            obj.MouseDown -= node_MouseDown;
            obj.Click -= node_Click;
            SelectedObjects.Remove(obj);

            switch (obj)
            {
                case DiagNode diagNode:
                    diagNode.RemoveConnections();
                    diagNode.InputEdges.Clear();
                    break;
                case DStart startNode:
                    startNode.RemoveConnections();
                    break;
            }

            graphEditor.nodeLayer.RemoveChild(obj);
            CurrentObjects.Remove(obj);
            obj.Dispose();
        }

        private void RebuildStartNodesInPlace(IReadOnlyDictionary<int, PointF> preferredPositions = null)
        {
            var existingStarts = CurrentObjects.OfType<DStart>().OrderBy(s => s.Order).ToList();
            var startPositions = existingStarts.ToDictionary(s => s.Order, s => new PointF(s.X + s.OffsetX, s.Y + s.OffsetY));
            var rebuiltStarts = new List<DStart>();

            if (preferredPositions != null)
            {
                foreach (var preferredPosition in preferredPositions)
                {
                    startPositions[preferredPosition.Key] = preferredPosition.Value;
                }
            }

            foreach (var start in existingStarts)
            {
                RemoveGraphObject(start);
            }

            foreach (var startLink in SelectedConv.StartingList.OrderBy(kvp => kvp.Key))
            {
                PointF position = startPositions.TryGetValue(startLink.Key, out var savedPosition)
                    ? savedPosition
                    : new PointF(0, startLink.Key * 127);

                var startNode = new DStart(this, startLink.Key, startLink.Value, position.X, position.Y, graphEditor);
                CurrentObjects.Add(startNode);
                graphEditor.addNode(startNode);
                startNode.MouseDown += node_MouseDown;
                startNode.Click += node_Click;
                rebuiltStarts.Add(startNode);
            }

            foreach (var startNode in rebuiltStarts)
            {
                startNode.RecreateConnections(CurrentObjects);
            }

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }
        }

        private PointF GetNewDialogueNodePosition(bool isReply, DiagNode anchorNode = null)
        {
            if (graphEditor?.Camera != null)
            {
                RectangleF viewBounds = graphEditor.Camera.ViewBounds;
                const float defaultNodeWidth = 220f;
                const float defaultNodeHeight = 140f;
                return new PointF(
                    viewBounds.X + ((viewBounds.Width - defaultNodeWidth) / 2f),
                    viewBounds.Y + ((viewBounds.Height - defaultNodeHeight) / 2f));
            }

            if (anchorNode != null)
            {
                return new PointF(anchorNode.X + anchorNode.OffsetX + 100, anchorNode.Y + anchorNode.OffsetY + 150);
            }

            var existingNodes = CurrentObjects
                .OfType<DiagNode>()
                .Where(node => node.Node.IsReply == isReply)
                .OrderBy(node => node.Y + node.OffsetY)
                .ToList();

            if (existingNodes.Count > 0)
            {
                var columnNode = existingNodes[0];
                return new PointF(
                    columnNode.X + columnNode.OffsetX,
                    existingNodes.Max(node => node.GlobalFullBounds.Bottom) + 25);
            }

            return isReply ? new PointF(500, 20) : new PointF(250, 0);
        }

        private PointF GetNewStartNodePosition(int startOrder, int targetEntryIndex)
        {
            var targetNode = CurrentObjects
                .OfType<DiagNode>()
                .FirstOrDefault(node => !node.Node.IsReply && node.Node.NodeCount == targetEntryIndex);

            if (targetNode != null)
            {
                RectangleF targetBounds = targetNode.GlobalFullBounds;
                const float horizontalPadding = 90f;
                return new PointF(targetBounds.Left - targetBounds.Width - horizontalPadding, targetBounds.Top);
            }

            if (graphEditor?.Camera != null)
            {
                RectangleF viewBounds = graphEditor.Camera.ViewBounds;
                return new PointF(viewBounds.X, viewBounds.Y + (viewBounds.Height / 2f));
            }

            return new PointF(0, startOrder * 127);
        }

        private void AddDialogueNodeToGraphInPlace(DiagNode node, PointF position, bool centerView = true, bool createConnections = true, bool refreshGraph = true)
        {
            if (node == null)
            {
                return;
            }

            CurrentObjects.Add(node);
            node.Layout(position.X, position.Y);
            graphEditor.addNode(node);
            node.SetOffset(position.X, position.Y);
            node.MouseDown += node_MouseDown;
            node.Click += node_Click;
            if (createConnections)
            {
                node.RecreateConnections(CurrentObjects);
            }

            if (refreshGraph)
            {
                foreach (DiagEdEdge edge in graphEditor.edgeLayer)
                {
                    ConvGraphEditor.UpdateEdge(edge);
                }

                if (centerView)
                {
                    graphEditor.Camera.AnimateViewToCenterBounds(node.GlobalFullBounds, false, 500);
                }

                ApplySpeakerNodeHighlighting();
                UpdateSelectedConnectionHighlighting();
                graphEditor.Refresh();
            }
        }

        private void ApplyStartMutationInPlace(IReadOnlyDictionary<int, PointF> preferredPositions = null)
        {
            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);
            RebuildStartNodesInPlace(preferredPositions);
            Start_ListBoxUpdate();

            if (inlineLinkEditorNode != null)
            {
                LoadInlineLinkEditor(inlineLinkEditorNode);
            }

            UpdateSelectedConnectionHighlighting();
            graphEditor.Refresh();
        }

        private DialogueNodeExtended AddDialogueNodeInPlace(bool isReply, int? lineStrRef = null, EReplyTypes? replyType = null,
            int entrySpeakerIndex = -1, int? entryListenerIndex = null, PointF? preferredPosition = null, bool selectNode = true,
            bool persistAndRefresh = true)
        {
            if (SelectedConv == null)
            {
                return null;
            }

            var anchorNode = SelectedObjects.OfType<DiagNode>().FirstOrDefault();
            PointF position = preferredPosition ?? GetNewDialogueNodePosition(isReply, anchorNode);
            int newIndex;
            DiagNode graphNode;
            DialogueNodeExtended nodeExtended;

            if (isReply)
            {
                PropertyCollection newprop = GlobalUnrealObjectInfo.getDefaultStructValue(Pcc.Game, "BioDialogReplyNode", true, Pcc);
                var props = SelectedConv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList") ??
                            new ArrayProperty<StructProperty>("m_ReplyList");
                newprop.AddOrReplaceProp(new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", Pcc.Game, "eGUIStyle"));
                newprop.AddOrReplaceProp(new EnumProperty((replyType ?? EReplyTypes.REPLY_STANDARD).ToString(), "EReplyTypes", Pcc.Game, "ReplyType"));
                if (lineStrRef.HasValue)
                {
                    newprop.AddOrReplaceProp(new StringRefProperty(lineStrRef.Value, "srText"));
                }
                newprop.GetProp<IntProperty>("nScriptIndex").Value = -1;
                newprop.GetProp<BoolProperty>("bFireConditional").Value = true;
                newprop.GetProp<IntProperty>("nConditionalFunc").Value = -1;
                newprop.GetProp<IntProperty>("nConditionalParam").Value = -1;
                newprop.GetProp<IntProperty>("nStateTransition").Value = -1;
                newprop.GetProp<IntProperty>("nStateTransitionParam").Value = -1;
                newprop.GetProp<IntProperty>("nCameraIntimacy").Value = 1;
                props.Add(new StructProperty("BioDialogReplyNode", newprop));
                SelectedConv.BioConvo.AddOrReplaceProp(props);

                newIndex = SelectedConv.ReplyList.Count;
                nodeExtended = SelectedConv.ParseSingleLine(props[newIndex], newIndex, true, TLKLookup);
                InitializeDialogueNodeDerivedData(nodeExtended);
                SelectedConv.ReplyList.Add(nodeExtended);

                if (persistAndRefresh)
                {
                    IsLocalUpdate = true;
                    RecreateNodesToProperties(SelectedConv);
                }
                graphNode = new DiagNodeReply(this, nodeExtended, position.X, position.Y, graphEditor);
            }
            else
            {
                PropertyCollection newprop = GlobalUnrealObjectInfo.getDefaultStructValue(Pcc.Game, "BioDialogEntryNode", true, Pcc);
                var props = SelectedConv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList") ??
                            new ArrayProperty<StructProperty>("m_EntryList");
                newprop.AddOrReplaceProp(new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", Pcc.Game, "eGUIStyle"));
                if (lineStrRef.HasValue)
                {
                    newprop.AddOrReplaceProp(new StringRefProperty(lineStrRef.Value, "srText"));
                }
                newprop.GetProp<IntProperty>("nSpeakerIndex").Value = entrySpeakerIndex;
                if (entryListenerIndex.HasValue)
                {
                    newprop.GetProp<IntProperty>("nListenerIndex").Value = entryListenerIndex.Value;
                }
                newprop.GetProp<IntProperty>("nScriptIndex").Value = -1;
                newprop.GetProp<BoolProperty>("bFireConditional").Value = true;
                newprop.GetProp<IntProperty>("nConditionalFunc").Value = -1;
                newprop.GetProp<IntProperty>("nConditionalParam").Value = -1;
                newprop.GetProp<IntProperty>("nStateTransition").Value = -1;
                newprop.GetProp<IntProperty>("nStateTransitionParam").Value = -1;
                newprop.GetProp<IntProperty>("nCameraIntimacy").Value = 1;
                props.Add(new StructProperty("BioDialogEntryNode", newprop));
                SelectedConv.BioConvo.AddOrReplaceProp(props);

                newIndex = SelectedConv.EntryList.Count;
                nodeExtended = SelectedConv.ParseSingleLine(props[newIndex], newIndex, false, TLKLookup);
                InitializeDialogueNodeDerivedData(nodeExtended);
                SelectedConv.EntryList.Add(nodeExtended);

                if (persistAndRefresh)
                {
                    IsLocalUpdate = true;
                    RecreateNodesToProperties(SelectedConv);
                }
                graphNode = new DiagNodeEntry(this, nodeExtended, position.X, position.Y, graphEditor);
            }

            AddDialogueNodeToGraphInPlace(graphNode, position, centerView: false, createConnections: persistAndRefresh, refreshGraph: persistAndRefresh);
            if (selectNode)
            {
                DialogueNode_SelectByIndex(newIndex, isReply);
            }

            return nodeExtended;
        }

        private void OpenBulkDialogueNodeCreator()
        {
            if (SelectedConv == null || Pcc == null)
            {
                return;
            }

            var dialog = new BulkDialogueNodeCreatorDialog(this);
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var createdNodes = new List<DialogueNodeExtended>();
            var createdEntryNodes = new List<DialogueNodeExtended>();
            var createdReplyNodes = new List<DialogueNodeExtended>();
            RectangleF viewBounds = graphEditor.Camera.ViewBounds;
            const float nodeWidth = 220f;
            float entryX = viewBounds.Left + (viewBounds.Width * 0.25f) - (nodeWidth / 2f);
            float replyX = viewBounds.Left + (viewBounds.Width * 0.75f) - (nodeWidth / 2f);
            float topY = viewBounds.Top + 25f;
            var usedExportIds = SelectedConv.EntryList
                .Concat(SelectedConv.ReplyList)
                .Where(node => node.ExportID > 0)
                .Select(node => node.ExportID)
                .ToHashSet();

            using (SuppressPackageUpdates())
            {
                foreach (BulkDialogueNodeRow row in dialog.NodesToCreate)
                {
                    if (row.EntryTlk.HasValue)
                    {
                        DialogueNodeExtended entryNode = AddDialogueNodeInPlace(isReply: false, lineStrRef: row.EntryTlk.Value,
                            entrySpeakerIndex: -1, entryListenerIndex: -2,
                            preferredPosition: new PointF(entryX, topY), selectNode: false, persistAndRefresh: false);
                        createdEntryNodes.Add(entryNode);
                        createdNodes.Add(entryNode);
                    }

                    if (row.ReplyTlk.HasValue)
                    {
                        DialogueNodeExtended replyNode = AddDialogueNodeInPlace(isReply: true, lineStrRef: row.ReplyTlk.Value,
                            preferredPosition: new PointF(replyX, topY), selectNode: false, persistAndRefresh: false);
                        createdReplyNodes.Add(replyNode);
                        createdNodes.Add(replyNode);
                    }
                }

                DialogueEditorExperimentsE.CreateNodesSequence(Pcc, SelectedConv, 100, createdNodes, usedExportIds,
                    dialog.CustomGroupsToCreate, dialog.OwnerFindActor);
                foreach (DialogueNodeExtended node in createdNodes)
                {
                    DialogueEditorExperimentsE.UpdateInterpLength(node, true, FaceFXAnimSetEditorControl_F, FaceFXAnimSetEditorControl_M);
                }

                RecreateNodesToProperties(SelectedConv);
            }

            foreach (DialogueNodeExtended node in createdEntryNodes.AsEnumerable().Reverse())
            {
                CurrentObjects.OfType<DiagNode>().FirstOrDefault(graphNode => ReferenceEquals(graphNode.Node, node))?.MoveToFront();
            }

            foreach (DialogueNodeExtended node in createdReplyNodes.AsEnumerable().Reverse())
            {
                CurrentObjects.OfType<DiagNode>().FirstOrDefault(graphNode => ReferenceEquals(graphNode.Node, node))?.MoveToFront();
            }

            ApplySpeakerNodeHighlighting();
            UpdateSelectedConnectionHighlighting();
            graphEditor.Refresh();
            MessageBox.Show(this,
                $"Created {createdNodes.Count} dialogue node{(createdNodes.Count == 1 ? string.Empty : "s")} with sequence data and FXA-based InterpLengths.",
                "Bulk Dialogue Node Creator", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OpenSingleDialogueNodeCreator(bool isReply)
        {
            if (SelectedConv == null || Pcc == null)
            {
                return;
            }

            var dialog = new SingleDialogueNodeCreatorDialog(this, isReply, Pcc);
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            var usedExportIds = SelectedConv.EntryList
                .Concat(SelectedConv.ReplyList)
                .Where(node => node.ExportID > 0)
                .Select(node => node.ExportID)
                .ToHashSet();

            DialogueNodeExtended createdNode;
            using (SuppressPackageUpdates())
            {
                createdNode = isReply
                    ? AddDialogueNodeInPlace(isReply: true, lineStrRef: dialog.NodeTlk, selectNode: false)
                    : AddDialogueNodeInPlace(isReply: false, lineStrRef: dialog.NodeTlk,
                        entrySpeakerIndex: -1, entryListenerIndex: -2, selectNode: false);

                DialogueEditorExperimentsE.CreateNodesSequence(Pcc, SelectedConv, 100, [createdNode], usedExportIds,
                    ownerFindActor: dialog.OwnerFindActor);
                DialogueEditorExperimentsE.UpdateInterpLength(createdNode, true, FaceFXAnimSetEditorControl_F, FaceFXAnimSetEditorControl_M);
                RecreateNodesToProperties(SelectedConv);
            }

            DialogueNode_SelectByIndex(createdNode.NodeCount, isReply);
            ApplySpeakerNodeHighlighting();
            UpdateSelectedConnectionHighlighting();
            graphEditor.Refresh();
        }

        private void RebuildGraphInPlace(bool rebuildStarts = false)
        {
            foreach (var graphObject in CurrentObjects.OfType<DBox>().ToList())
            {
                graphObject.RemoveConnections();
            }

            graphEditor.edgeLayer.RemoveAllChildren();

            foreach (var diagNode in CurrentObjects.OfType<DiagNode>())
            {
                diagNode.InputEdges.Clear();
            }

            if (rebuildStarts)
            {
                RebuildStartNodesInPlace();
            }

            foreach (var diagNode in CurrentObjects.OfType<DiagNode>().ToList())
            {
                float x = diagNode.X + diagNode.OffsetX;
                float y = diagNode.Y + diagNode.OffsetY;
                bool wasSelected = diagNode.IsSelected;

                diagNode.SyncIdentityFromNode();
                diagNode.RemoveAllChildren();
                diagNode.GetOutputLinks(diagNode.Node);
                diagNode.Layout(x, y);
                diagNode.IsSelected = wasSelected;
            }

            var nodesById = BuildDiagNodeLookup();
            foreach (var graphObject in CurrentObjects.OfType<DBox>())
            {
                graphObject.RecreateConnections(nodesById);
            }

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }

            UpdateSelectedConnectionHighlighting();
            graphEditor.Refresh();
        }

        private void ReindexConversationNodeCounts()
        {
            for (int i = 0; i < SelectedConv.EntryList.Count; i++)
            {
                SelectedConv.EntryList[i].NodeCount = i;
            }

            for (int i = 0; i < SelectedConv.ReplyList.Count; i++)
            {
                SelectedConv.ReplyList[i].NodeCount = i;
            }
        }

        private void ShiftConversationLinksForInsertedNode(bool insertedNodeIsReply, int insertionIndex)
        {
            if (SelectedConv == null)
            {
                return;
            }

            if (insertedNodeIsReply)
            {
                foreach (var entry in SelectedConv.EntryList)
                {
                    var replyLinksProp = entry.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
                    if (replyLinksProp == null)
                    {
                        continue;
                    }

                    foreach (var link in replyLinksProp)
                    {
                        var linkIndex = link.GetProp<IntProperty>("nIndex");
                        if (linkIndex != null && linkIndex.Value >= insertionIndex)
                        {
                            linkIndex.Value++;
                        }
                    }
                }
            }
            else
            {
                foreach (var reply in SelectedConv.ReplyList)
                {
                    var entryLinksProp = reply.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                    if (entryLinksProp == null)
                    {
                        continue;
                    }

                    foreach (var link in entryLinksProp)
                    {
                        if (link.Value >= insertionIndex)
                        {
                            link.Value++;
                        }
                    }
                }

                foreach ((int key, int val) in SelectedConv.StartingList.ToList())
                {
                    if (val >= insertionIndex)
                    {
                        SelectedConv.StartingList[key] = val + 1;
                    }
                }
            }
        }

        private void SaveSpeakersToProperties(IEnumerable<SpeakerExtended> speakerCollection)
        {
            try
            {
                var m_aSpeakerList = new ArrayProperty<NameProperty>("m_aSpeakerList");
                var m_SpeakerList = new ArrayProperty<StructProperty>("m_SpeakerList");
                var m_aMaleFaceSets = new ArrayProperty<ObjectProperty>("m_aMaleFaceSets");
                var m_aFemaleFaceSets = new ArrayProperty<ObjectProperty>("m_aFemaleFaceSets");

                foreach (SpeakerExtended spkr in speakerCollection)
                {
                    if (spkr.SpeakerID >= 0)
                    {
                        if (Pcc.Game.IsGame3())
                        {
                            m_aSpeakerList.Add(new NameProperty(spkr.SpeakerNameRef, "m_aSpeakerList"));
                        }
                        else
                        {
                            m_SpeakerList.Add(new StructProperty("BioDialogSpeaker", new PropertyCollection
                            {
                                new NameProperty(spkr.SpeakerNameRef, "sSpeakerTag"),
                                new NoneProperty()
                            }));
                        }
                    }

                    m_aMaleFaceSets.Add(new ObjectProperty(spkr.FaceFX_Male));
                    m_aFemaleFaceSets.Add(new ObjectProperty(spkr.FaceFX_Female));
                }

                if (Pcc.Game.IsGame3())
                {
                    if (m_aSpeakerList.Count > 0)
                    {
                        SelectedConv.BioConvo.AddOrReplaceProp(m_aSpeakerList);
                    }
                    else
                    {
                        SelectedConv.BioConvo.RemoveNamedProperty(m_aSpeakerList.Name);
                    }
                }
                else
                {
                    if (m_SpeakerList.Count > 0)
                    {
                        SelectedConv.BioConvo.AddOrReplaceProp(m_SpeakerList);
                    }
                    else
                    {
                        SelectedConv.BioConvo.RemoveNamedProperty(m_SpeakerList.Name);
                    }
                }
                if (m_aMaleFaceSets.Count > 0)
                {
                    SelectedConv.BioConvo.AddOrReplaceProp(m_aMaleFaceSets);
                }
                if (m_aFemaleFaceSets.Count > 0)
                {
                    SelectedConv.BioConvo.AddOrReplaceProp(m_aFemaleFaceSets);
                }
                PushConvoToFile(SelectedConv);
            }
            catch (Exception e)
            {
                MessageBox.Show($"Speaksave FAILED. {e}");
            }
        }
        public void RecreateNodesToProperties(ConversationExtended conv, bool pushtofile = true)
        {
            conv.SerializeNodes(pushtofile);
        }

        private void PickDialoguePlot(object param)
        {
            if (SelectedDialogueNode == null || Pcc == null)
            {
                return;
            }

            string targetField = param as string;
            if (string.Equals(targetField, "Transition", StringComparison.Ordinal))
            {
                int? currentId = SelectedDialogueNode.Transition >= 0 ? SelectedDialogueNode.Transition : null;
                if (PlotPickerDialog.TryPickPlot(this, Pcc.Game, PlotRecordType.Transition, out int selectedId, out _, currentId))
                {
                    SelectedDialogueNode.Transition = selectedId;
                }
            }
            else
            {
                PlotRecordType initialType = SelectedDialogueNode.FiresConditional
                    ? PlotRecordType.Conditional
                    : PlotRecordType.Bool;
                int? currentId = SelectedDialogueNode.ConditionalOrBool >= 0 ? SelectedDialogueNode.ConditionalOrBool : null;
                if (PlotPickerDialog.TryPickPlot(this, Pcc.Game, initialType, out int selectedId, out PlotRecordType selectedType, currentId))
                {
                    if (selectedType == PlotRecordType.Conditional && !SelectedDialogueNode.FiresConditional)
                    {
                        SelectedDialogueNode.FiresConditional = true;
                    }
                    else if (selectedType == PlotRecordType.Bool && SelectedDialogueNode.FiresConditional)
                    {
                        SelectedDialogueNode.FiresConditional = false;
                    }

                    SelectedDialogueNode.ConditionalOrBool = selectedId;
                }
            }
        }

        private void ClearAllPlotData()
        {
            if (SelectedConv == null || MessageBox.Show(
                    "Clear all plot checks and plot transitions from every node in this conversation?",
                    "Clear Plot Data",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning) != MessageBoxResult.OK)
            {
                return;
            }

            foreach (var node in SelectedConv.EntryList.Concat(SelectedConv.ReplyList))
            {
                node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(-1, "nConditionalFunc"));
                node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(-1, "nConditionalParam"));
                node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(-1, "nStateTransition"));
                node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(-1, "nStateTransitionParam"));
            }

            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);
            ForceRefreshPreserveLayout();
        }

        private void MakeAllDialogueSkippable()
        {
            if (SelectedConv == null || MessageBox.Show(
                    "Make every entry skippable and every reply not unskippable in this conversation?",
                    "Make All Dialogue Skippable",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning) != MessageBoxResult.OK)
            {
                return;
            }

            foreach (var entry in SelectedConv.EntryList)
            {
                entry.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(true, "bSkippable"));
            }

            foreach (var reply in SelectedConv.ReplyList)
            {
                reply.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(false, "bUnskippable"));
            }

            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);
            ForceRefreshPreserveLayout();
        }

        private void MakeAllDialogueUnskippable()
        {
            if (SelectedConv == null || MessageBox.Show(
                    "Make every entry non-skippable and every reply unskippable in this conversation?",
                    "Make All Dialogue Unskippable",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning) != MessageBoxResult.OK)
            {
                return;
            }

            foreach (var entry in SelectedConv.EntryList)
            {
                entry.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(false, "bSkippable"));
            }

            foreach (var reply in SelectedConv.ReplyList)
            {
                reply.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(true, "bUnskippable"));
            }

            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);
            ForceRefreshPreserveLayout();
        }

        private void BulkChangeConnectionStrRef()
        {
            if (SelectedConv == null || !PromptForBulkConnectionStrRef(out int targetReplyIndex, out int replacementStrRef))
            {
                return;
            }

            int changedConnectionCount = 0;
            foreach (var entry in SelectedConv.EntryList)
            {
                var replyLinks = entry.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
                if (replyLinks == null)
                {
                    continue;
                }

                foreach (var link in replyLinks)
                {
                    if (link.GetProp<IntProperty>("nIndex")?.Value != targetReplyIndex)
                    {
                        continue;
                    }

                    link.Properties.AddOrReplaceProp(new StringRefProperty(replacementStrRef, "srParaphrase"));
                    changedConnectionCount++;
                }
            }

            if (changedConnectionCount == 0)
            {
                MessageBox.Show(this, $"No entry connections target R{targetReplyIndex}.", "Bulk Change Connection TLK String Reference", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);
            ForceRefreshPreserveLayout();
            MessageBox.Show(this, $"Changed {changedConnectionCount} connection TLK string reference{(changedConnectionCount == 1 ? string.Empty : "s")} targeting R{targetReplyIndex}.", "Bulk Change Connection TLK String Reference", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private bool PromptForBulkConnectionStrRef(out int targetReplyIndex, out int replacementStrRef)
        {
            targetReplyIndex = -1;
            replacementStrRef = 0;
            if (SelectedConv?.ReplyList.Count is null or 0)
            {
                MessageBox.Show(this, "The selected conversation has no reply nodes.", "Bulk Change Connection TLK String Reference", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            var dialog = new Window
            {
                Title = "Bulk Change Connection TLK String Reference",
                Width = 620,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            var rootPanel = new StackPanel { Margin = new Thickness(18) };
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Change the dialogue-wheel TLK string reference on every entry connection targeting the selected reply.",
                Margin = new Thickness(0, 0, 0, 12),
                TextWrapping = TextWrapping.Wrap
            });

            rootPanel.Children.Add(new TextBlock
            {
                Text = "Target reply",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var replyComboBox = new ComboBox { Margin = new Thickness(0, 0, 0, 4) };
            foreach (var reply in SelectedConv.ReplyList)
            {
                replyComboBox.Items.Add(new ComboBoxItem
                {
                    Content = $"R{reply.NodeCount}: {reply.LineStrRef} {RemoveWrappingQuotes(reply.Line)}",
                    Tag = reply.NodeCount
                });
            }

            int initialReplyIndex = SelectedDialogueNode?.IsReply == true ? SelectedDialogueNode.NodeCount : 0;
            replyComboBox.SelectedItem = replyComboBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (int)item.Tag == initialReplyIndex)
                                         ?? replyComboBox.Items[0];
            rootPanel.Children.Add(replyComboBox);

            var connectionCountText = new TextBlock { Margin = new Thickness(0, 0, 0, 12) };
            void UpdateConnectionCount()
            {
                int selectedReplyIndex = (replyComboBox.SelectedItem as ComboBoxItem)?.Tag as int? ?? -1;
                int connectionCount = SelectedConv.EntryList.Sum(entry => entry.NodeProp
                    .GetProp<ArrayProperty<StructProperty>>("ReplyListNew")?
                    .Count(link => link.GetProp<IntProperty>("nIndex")?.Value == selectedReplyIndex) ?? 0);
                connectionCountText.Text = $"Matching incoming connections: {connectionCount}";
            }
            replyComboBox.SelectionChanged += (_, _) => UpdateConnectionCount();
            UpdateConnectionCount();
            rootPanel.Children.Add(connectionCountText);

            rootPanel.Children.Add(new TextBlock
            {
                Text = "Replacement TLK string reference",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var strRefTextBox = new TextBox();
            var strRefInput = TlkStringRefSelector.CreatePickerInput(dialog, Pcc, strRefTextBox);
            strRefInput.Margin = new Thickness(0, 0, 0, 4);
            var tlkPreview = new TextBlock
            {
                Margin = new Thickness(0, 0, 0, 18),
                TextWrapping = TextWrapping.Wrap
            };
            void UpdateTlkPreview()
            {
                tlkPreview.Text = int.TryParse(strRefTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int strRef) && strRef > 0
                    ? RemoveWrappingQuotes(GlobalFindStrRefbyID(strRef, Pcc))
                    : "Enter a positive TLK string reference.";
            }
            strRefTextBox.TextChanged += (_, _) => UpdateTlkPreview();
            UpdateTlkPreview();
            rootPanel.Children.Add(strRefInput);
            rootPanel.Children.Add(tlkPreview);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var okButton = new Button
            {
                Content = "Change All",
                IsDefault = true,
                MinWidth = 120,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            };
            int selectedTargetReplyIndex = -1;
            int selectedReplacementStrRef = 0;
            okButton.Click += (_, _) =>
            {
                if (replyComboBox.SelectedItem is not ComboBoxItem { Tag: int replyIndex })
                {
                    System.Windows.MessageBox.Show(dialog, "Select a target reply.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!int.TryParse(strRefTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int strRef) || strRef <= 0)
                {
                    System.Windows.MessageBox.Show(dialog, "The replacement TLK string reference must be a positive whole number.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                selectedTargetReplyIndex = replyIndex;
                selectedReplacementStrRef = strRef;
                dialog.DialogResult = true;
            };
            var cancelButton = new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 120,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            };
            cancelButton.Click += (_, _) => dialog.DialogResult = false;
            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(cancelButton);
            rootPanel.Children.Add(buttonPanel);

            dialog.Content = rootPanel;
            if (dialog.ShowDialog() != true)
            {
                return false;
            }

            targetReplyIndex = selectedTargetReplyIndex;
            replacementStrRef = selectedReplacementStrRef;
            return true;
        }

        private async void CopySpeakerLinesFromFolder()
        {
            var options = PromptForSpeakerLineFolderOptions();
            if (!options.HasValue)
            {
                return;
            }

            var (folderPath, speakerTag) = options.Value;
            CancellationToken ct = windowClosedCts.Token;
            try
            {
                while (!TLKLoader.TlkFirstLoadDone && !ct.IsCancellationRequested && !isWindowClosing)
                {
                    await Task.Delay(100, ct);
                }

                if (ct.IsCancellationRequested || isWindowClosing)
                {
                    return;
                }

                StatusText = $"Scanning packages for speaker tag '{speakerTag}'...";
                var scanResult = await Task.Run(() =>
                {
                    var supportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        ".pcc",
                        ".upk",
                        ".u",
                        ".sfm"
                    };
                    var sections = new List<(string ConversationName, List<string> Lines)>();
                    var processedConversationNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int failedPackageCount = 0;
                    var packagePaths = Directory.EnumerateFiles(folderPath, "*.*", SearchOption.AllDirectories)
                        .Where(path => supportedExtensions.Contains(Path.GetExtension(path)))
                        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

                    foreach (string packagePath in packagePaths)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using IMEPackage package = MEPackageHandler.OpenMEPackage(packagePath, forceLoadFromDisk: true);
                            foreach (ExportEntry conversationExport in package.Exports
                                         .Where(export => export.ClassName == "BioConversation")
                                         .OrderBy(export => export.ObjectName.Instanced, StringComparer.OrdinalIgnoreCase))
                            {
                                if (!processedConversationNames.Add(conversationExport.ObjectName.Instanced))
                                {
                                    continue;
                                }

                                var conversation = new ConversationExtended(conversationExport);
                                conversation.ParseSpeakers();
                                var speakerIds = conversation.Speakers
                                    .Where(speaker => string.Equals(speaker.SpeakerName, speakerTag, StringComparison.OrdinalIgnoreCase))
                                    .Select(speaker => speaker.SpeakerID)
                                    .ToHashSet();
                                if (speakerIds.Count == 0)
                                {
                                    continue;
                                }

                                conversation.ParseEntryList(TLKLookup);
                                conversation.ParseReplyList(TLKLookup);
                                var lines = conversation.EntryList
                                    .Concat(conversation.ReplyList)
                                    .Where(node => speakerIds.Contains(node.SpeakerIndex))
                                    .Select(node => NormalizeTlkLineForClipboard(node.Line))
                                    .ToList();
                                if (lines.Count > 0)
                                {
                                    sections.Add((conversationExport.ObjectName.Instanced, lines));
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception e)
                        {
                            failedPackageCount++;
                            Debug.WriteLine($"Failed to scan package '{packagePath}' for speaker lines: {e.Message}");
                        }
                    }

                    return (Sections: sections, FailedPackageCount: failedPackageCount);
                }, ct);

                if (ct.IsCancellationRequested || isWindowClosing)
                {
                    return;
                }

                if (scanResult.Sections.Count == 0)
                {
                    StatusText = "No matching speaker lines found";
                    MessageBox.Show(this,
                        $"No dialogue lines using speaker tag '{speakerTag}' were found in the selected folder.",
                        "Copy Speaker Lines from Folder",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                string clipboardText = string.Join(
                    Environment.NewLine + Environment.NewLine,
                    scanResult.Sections.Select(section =>
                        $"=== {section.ConversationName} ==={Environment.NewLine}{string.Join(Environment.NewLine, section.Lines)}"));
                Clipboard.SetText(clipboardText);
                int lineCount = scanResult.Sections.Sum(section => section.Lines.Count);
                StatusText = $"Copied {lineCount} speaker lines from {scanResult.Sections.Count} conversations";

                string skippedPackageMessage = scanResult.FailedPackageCount > 0
                    ? $" {scanResult.FailedPackageCount} unreadable package file{(scanResult.FailedPackageCount == 1 ? " was" : "s were")} skipped."
                    : string.Empty;
                MessageBox.Show(this,
                    $"Copied {lineCount} line{(lineCount == 1 ? string.Empty : "s")} from {scanResult.Sections.Count} BioConversation section{(scanResult.Sections.Count == 1 ? string.Empty : "s")} to the clipboard.{skippedPackageMessage}",
                    "Copy Speaker Lines from Folder",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                // Window closed while scanning
            }
            catch (Exception ex)
            {
                if (!isWindowClosing)
                {
                    StatusText = "Speaker line scan failed";
                    MessageBox.Show(this,
                        $"Failed to copy speaker lines: {ex.Message}",
                        "Copy Speaker Lines from Folder",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
        }

        private static string NormalizeTlkLineForClipboard(string line)
        {
            return Regex.Replace(line ?? string.Empty, @"\r\n|\r|\n", " ");
        }

        private (string FolderPath, string SpeakerTag)? PromptForSpeakerLineFolderOptions()
        {
            var dialog = new Window
            {
                Title = "Copy Speaker Lines from Folder",
                Width = 700,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            var rootPanel = new StackPanel { Margin = new Thickness(18) };
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Copy every dialogue line using the specified speaker tag from BioConversations in the selected folder and its subfolders.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Speaker tag",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var speakerTagTextBox = new TextBox
            {
                Text = SelectedSpeaker?.SpeakerName ?? string.Empty,
                Margin = new Thickness(0, 0, 0, 12)
            };
            rootPanel.Children.Add(speakerTagTextBox);
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Package folder",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });

            var folderGrid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var folderTextBox = new TextBox
            {
                Text = Path.GetDirectoryName(Pcc?.FilePath) ?? string.Empty,
                MinWidth = 500
            };
            var browseButton = new Button
            {
                Content = "Browse...",
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            };
            browseButton.Click += (_, _) =>
            {
                var folderDialog = new CommonOpenFileDialog("Select folder containing package files")
                {
                    IsFolderPicker = true
                };
                if (Directory.Exists(folderTextBox.Text))
                {
                    folderDialog.InitialDirectory = folderTextBox.Text;
                }

                if (DirectoryMemory.ShowDialog(folderDialog, dialog, folderTextBox.Text) == CommonFileDialogResult.Ok)
                {
                    folderTextBox.Text = folderDialog.FileName;
                }
            };
            Grid.SetColumn(browseButton, 1);
            folderGrid.Children.Add(folderTextBox);
            folderGrid.Children.Add(browseButton);
            rootPanel.Children.Add(folderGrid);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            var copyButton = new Button
            {
                Content = "Copy Lines",
                IsDefault = true,
                MinWidth = 120,
                Padding = new Thickness(10, 6, 10, 6)
            };
            copyButton.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(speakerTagTextBox.Text))
                {
                    System.Windows.MessageBox.Show(dialog, "Enter a speaker tag.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!Directory.Exists(folderTextBox.Text))
                {
                    System.Windows.MessageBox.Show(dialog, "Select an existing package folder.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                dialog.DialogResult = true;
            };
            buttonPanel.Children.Add(copyButton);
            buttonPanel.Children.Add(new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 120,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            });
            rootPanel.Children.Add(buttonPanel);
            dialog.Content = rootPanel;

            return dialog.ShowDialog() == true
                ? (Path.GetFullPath(folderTextBox.Text), speakerTagTextBox.Text.Trim())
                : null;
        }

        private void SaveScriptsToProperties(ConversationExtended conv, bool pushtofile = true)
        {
            if (Pcc.Game.IsGame3())
            {
                var newscriptList = new ArrayProperty<NameProperty>("m_aScriptList");
                foreach (var script in conv.ScriptList)
                {
                    if (script.Name != "None")
                    {
                        newscriptList.Add(new NameProperty(script, "m_aScriptList"));
                    }
                }
                if (newscriptList.Count > 0)
                {
                    conv.BioConvo.AddOrReplaceProp(newscriptList);
                }
                else
                {
                    conv.BioConvo.TryReplaceProp(newscriptList);
                }
            }
            else
            {
                var newscriptList = new ArrayProperty<StructProperty>("m_ScriptList");
                foreach (var script in conv.ScriptList)
                {
                    if (script.Name != "None")
                    {
                        newscriptList.Add(new StructProperty("BioDialogScript", new PropertyCollection
                        {
                            new NameProperty(script, "sScriptTag"),
                            new NoneProperty()
                        }));
                    }
                }
                if (newscriptList.Count > 0)
                {
                    conv.BioConvo.AddOrReplaceProp(newscriptList);
                }
                else
                {
                    conv.BioConvo.TryReplaceProp(newscriptList);
                }
            }
            if (pushtofile)
            {
                PushConvoToFile(conv);
            }
        }
        private static void SaveStageDirectionsToProperties(ConversationExtended conv)
        {
            var aStageDirs = new ArrayProperty<StructProperty>("m_aStageDirections");
            foreach (var stageD in conv.StageDirections)
            {
                var p = new PropertyCollection();
                p.AddOrReplaceProp(new StrProperty(stageD.Direction, "sText"));
                p.AddOrReplaceProp(new StringRefProperty(stageD.StageStrRef, "srStrRef"));
                p.AddOrReplaceProp(new NoneProperty());
                aStageDirs.Add(new StructProperty("BioStageDirection", p));
            }
            conv.BioConvo.AddOrReplaceProp(aStageDirs);
            PushConvoToFile(conv);
        }

        private void ReindexSelectedSpeakerIds()
        {
            int speakerId = 0;
            foreach (SpeakerExtended speaker in SelectedSpeakerList.Where(speaker => speaker.SpeakerID >= 0))
            {
                speaker.SpeakerID = speakerId++;
            }
        }

        private void RebindConversationNodeSpeakers()
        {
            if (SelectedConv == null)
            {
                return;
            }

            foreach (var node in SelectedConv.EntryList)
            {
                node.SpeakerTag = SelectedConv.Speakers.FirstOrDefault(s => s.SpeakerID == node.SpeakerIndex);
            }

            foreach (var node in SelectedConv.ReplyList)
            {
                node.SpeakerTag = SelectedConv.Speakers.FirstOrDefault(s => s.SpeakerID == node.SpeakerIndex);
            }
        }

        private void SyncSelectedConversationSpeakerCache()
        {
            if (SelectedConv == null)
            {
                return;
            }

            var cachedConversation = Conversations.FirstOrDefault(c => c.UIndex == SelectedConv.UIndex);
            if (cachedConversation == null || ReferenceEquals(cachedConversation, SelectedConv))
            {
                return;
            }

            cachedConversation.Speakers = SelectedConv.Speakers;
        }

        private void RefreshSpeakerStateInPlace(bool rebuildGraphInPlace = false, bool refreshSelectedNodeAssets = true)
        {
            if (SelectedConv == null)
            {
                return;
            }

            SelectedConv.Speakers = new ObservableCollectionExtended<SpeakerExtended>(SelectedSpeakerList);
            SyncSelectedConversationSpeakerCache();
            RebuildListenersList();
            RebuildSpeakerNodeFilterMenu();
            RebindConversationNodeSpeakers();

            Speakers_ListBox.Items.Refresh();
            Node_Combo_Spkr.Items.Refresh();
            Node_Combo_Lstnr.Items.Refresh();

            if (SelectedDialogueNode != null)
            {
                SelectedDialogueNode.SpeakerTag = SelectedConv.Speakers.FirstOrDefault(s => s.SpeakerID == SelectedDialogueNode.SpeakerIndex);
                if (refreshSelectedNodeAssets)
                {
                    RefreshExportLoaders();
                }
            }

            if (rebuildGraphInPlace)
            {
                RebuildGraphInPlace();
            }

            NotifySelectedSpeakerFaceFXChanged();
            ApplySpeakerNodeHighlighting();
            UpdateSelectedConnectionHighlighting();
            graphEditor?.Refresh();
        }

        private void SaveSpeakerChangesInPlace(bool rebuildGraphInPlace = false, bool refreshSelectedNodeAssets = true, bool reindexSpeakerIds = false)
        {
            if (SelectedConv == null)
            {
                return;
            }

            if (reindexSpeakerIds)
            {
                ReindexSelectedSpeakerIds();
            }

            SelectedConv.Speakers = new ObservableCollectionExtended<SpeakerExtended>(SelectedSpeakerList);
            IsLocalUpdate = true;
            SaveSpeakersToProperties(SelectedSpeakerList);
            RefreshSpeakerStateInPlace(rebuildGraphInPlace, refreshSelectedNodeAssets);
        }

        public void ApplyLocalizedSpeakerFaceFXInPlace(ExportEntry newMaleFaceFx, ExportEntry newFemaleFaceFx)
        {
            if (SelectedConv == null || SelectedSpeaker == null)
            {
                return;
            }

            SpeakerExtended speaker = SelectedSpeakerList.FirstOrDefault(candidate => candidate.SpeakerID == SelectedSpeaker.SpeakerID);
            if (speaker is null)
            {
                return;
            }

            if (newMaleFaceFx != null)
            {
                SelectedSpeaker.FaceFX_Male = newMaleFaceFx;
                speaker.FaceFX_Male = newMaleFaceFx;
                if (!FFXAnimsets.OfType<IEntry>().Any(x => x.UIndex == newMaleFaceFx.UIndex))
                {
                    FFXAnimsets.Add(newMaleFaceFx);
                }
            }

            if (newFemaleFaceFx != null)
            {
                SelectedSpeaker.FaceFX_Female = newFemaleFaceFx;
                speaker.FaceFX_Female = newFemaleFaceFx;
                if (!FFXAnimsets.OfType<IEntry>().Any(x => x.UIndex == newFemaleFaceFx.UIndex))
                {
                    FFXAnimsets.Add(newFemaleFaceFx);
                }
            }

            RefreshSpeakerStateInPlace(refreshSelectedNodeAssets: true);
        }

        private void NotifySelectedSpeakerFaceFXChanged()
        {
            OnPropertyChanged(nameof(SelectedSpeakerMaleFaceFXDisplay));
            OnPropertyChanged(nameof(SelectedSpeakerFemaleFaceFXDisplay));
        }

        private static string GetSpeakerFaceFXDisplayText(IEntry faceFx)
        {
            return faceFx == null ? "None" : $"#{faceFx.UIndex} {faceFx.ObjectName.Instanced}";
        }
        #endregion RecreateToFile

        #region Handling-updates
        public override void HandleUpdate(List<PackageUpdate> updates)
        {
            if (Pcc == null)
            {
                IsLocalUpdate = false;
                return;
            }

            if (updates.Any(update => update.Change != PackageChange.ExportData))
            {
                InvalidateInterpChildrenCache();
            }

            if (IsLocalUpdate || suppressedPackageUpdateDepth > 0)
            {
                if (SelectedConv?.Export != null)
                {
                    Properties_InterpreterWPF.LoadExport(SelectedConv.Export);
                }
                if (suppressedPackageUpdateDepth == 0)
                {
                    IsLocalUpdate = false;
                }
                return;
            }

            List<PackageUpdate> relevantUpdates = updates.Where(x => x.Change.HasFlag(PackageChange.Export)).ToList();
            if (relevantUpdates.Count > 0)
            {
                ConversationOwnerFriendlyNameResolver.InvalidatePackage(Pcc);
            }
            if (updates.Any(update => update.Change != PackageChange.ExportData))
            {
                InterpData_MetadataEditor.LoadPccData(Pcc);
            }

            HashSet<int> updatedExportIndexes = relevantUpdates.Select(x => x.Index).ToHashSet();

            if (InterpDataTreeNodes.Count > 0)
            {
                var interpTreeIndexes = InterpDataTreeNodes
                    .SelectMany(root => root.FlattenTree())
                    .Select(node => node.UIndex)
                    .ToHashSet();
                List<PackageUpdate> interpTreeUpdates = relevantUpdates
                    .Where(update => interpTreeIndexes.Contains(update.Index))
                    .ToList();

                if (interpTreeUpdates.Any(update => update.Change != PackageChange.ExportData))
                {
                    RefreshInterpDataTreePreserveState();
                }
                else if (GetSelectedInterpDataTreeExport() is ExportEntry selectedInterpExport
                         && interpTreeUpdates.Any(update => update.Index == selectedInterpExport.UIndex))
                {
                    if (!InterpData_InterpreterWPF.ConsumePendingPropertyWrite(selectedInterpExport))
                    {
                        QueueInterpDataEditorsReload(selectedInterpExport.UIndex);
                    }
                }
            }

            if (SelectedConv != null && CurrentLoadedExport?.ClassName != "BioConversation")
            {
                //loaded convo is no longer a convo
                SelectedDialogueNode = null;
                MirrorDialogueNode = null;
                SelectedConv = null;
                SelectedSpeakerList.ClearEx();
                Conversations_ListBox.SelectedIndex = -1;
                ClearConversationGraphCache(disposeAll: true);
                DisposeGraphObjects(CurrentObjects);
                CurrentObjects.Clear();
                graphEditor.nodeLayer.RemoveAllChildren();
                graphEditor.edgeLayer.RemoveAllChildren();
                Properties_InterpreterWPF.UnloadExport();
                UnloadInterpDataEditors();
                SoundpanelWPF_F.UnloadExport();
                SoundpanelWPF_M.UnloadExport();
                FaceFXAnimSetEditorControl_F.UnloadExport();
                FaceFXAnimSetEditorControl_M.UnloadExport();
                ClearInterpDataTree();
                LoadConversations();
                return;
            }

            List<int> updatedConvos = relevantUpdates
                .Select(x => x.Index)
                .Where(update => Pcc.GetEntry(update)?.ClassName == "BioConversation")
                .Distinct()
                .ToList();

            // Remove any previously listed conversations whose export was deleted or trashed
            for (int i = Conversations.Count - 1; i >= 0; i--)
            {
                int uIndex = Conversations[i].UIndex;
                if (updatedExportIndexes.Contains(uIndex) && Pcc.GetEntry(uIndex)?.ClassName != "BioConversation")
                {
                    RemoveConversationGraphCache([uIndex]);
                    Conversations.RemoveAt(i);
                }
            }

            if (relevantUpdates.Select(x => x.Index).Any(update => Pcc.GetEntry(update)?.ClassName == "FaceFXAnimSet"))
            {
                FFXAnimsets.Clear(); //REBUILD ANIMSET LIST IF NEW ONES and Rerun parsing of speakers.
                foreach (var exp in Pcc.Exports.Where(exp => exp.ClassName == "FaceFXAnimSet"))
                {
                    FFXAnimsets.Add(exp);
                }

                if (SelectedConv != null && !updatedConvos.Contains(SelectedConv.Export.UIndex))
                {
                    updatedConvos.Add(SelectedConv.Export.UIndex);
                }
            }

            RemoveConversationGraphCache(updatedConvos);

            if (SelectedDialogueNode != null) //Update any changes to live dialogue node
            {
                if (SelectedDialogueNode.InterpData != null && updatedExportIndexes.Contains(SelectedDialogueNode.InterpData.UIndex))
                {
                    if (SelectedDialogueNode.InterpData.ClassName == "InterpData")
                    {
                        var lengthprop = SelectedDialogueNode.InterpData.GetProperty<FloatProperty>("InterpLength");
                        if (lengthprop != null)
                        {
                            if (MirrorDialogueNode != null)
                            {
                                MirrorDialogueNode.InterpLength = lengthprop.Value;
                            }
                            SelectedDialogueNode.InterpLength = lengthprop.Value;
                        }
                    }
                }
            }

            if (updatedConvos.IsEmpty())
                return;

            int cSelectedIdx = Conversations_ListBox.SelectedIndex;
            int sSelectedIdx = Speakers_ListBox.SelectedIndex;
            foreach (var uxp in updatedConvos)
            {
                int index = Conversations.FindIndex(i => i.UIndex == uxp);
                if (index >= 0)
                {
                    Conversations.RemoveAt(index);
                    if (Pcc.GetEntry(uxp) is ExportEntry exp)
                    {
                        Conversations.Insert(index, new ConversationExtended(exp));
                    }
                }
                else if (Pcc.GetEntry(uxp) is ExportEntry newExp)
                {
                    Conversations.Add(new ConversationExtended(newExp));
                }
            }

            FirstParse();
            if (cSelectedIdx >= 0 && cSelectedIdx < Conversations.Count)
            {
                Conversations_ListBox.SelectedIndex = cSelectedIdx;
            }
            if (sSelectedIdx >= 0 && sSelectedIdx < SelectedSpeakerList.Count)
            {
                Speakers_ListBox.SelectedIndex = sSelectedIdx;
            }
            if (!NoUIRefresh)
            {
                RefreshView();
                SetUIMode(CurrentUIMode, true);
                DialogueNode_SelectByIndex(-1);
            }
            NoUIRefresh = false;
        }

        public void NodePropertyChanged(object sender, PropertyChangedEventArgs e) //update handler for selecteddiagnode.
        {
            if (sender == null || SelectedConv == null || SelectedDialogueNode == null || MirrorDialogueNode == null
                || !ReferenceEquals(sender, SelectedDialogueNode))
                return;

            // DialogueNodeExtended also contains parsed references, display-only values, and graph UI state.
            // PropertyChanged.Fody raises notifications for those properties too, but none of them belongs in
            // the serialized conversation node. Ignore them before the generic persistence path below so merely
            // navigating the editor cannot mark the conversation as modified.
            if (e.PropertyName is not (
                nameof(DialogueNodeExtended.Listener)
                or nameof(DialogueNodeExtended.SpeakerIndex)
                or nameof(DialogueNodeExtended.LineStrRef)
                or nameof(DialogueNodeExtended.ExportID)
                or nameof(DialogueNodeExtended.ConditionalOrBool)
                or nameof(DialogueNodeExtended.ConditionalParam)
                or nameof(DialogueNodeExtended.Transition)
                or nameof(DialogueNodeExtended.TransitionParam)
                or nameof(DialogueNodeExtended.InterpLength)
                or nameof(DialogueNodeExtended.CameraIntimacy)
                or nameof(DialogueNodeExtended.FiresConditional)
                or nameof(DialogueNodeExtended.IsAmbient)
                or nameof(DialogueNodeExtended.IsNonTextLine)
                or nameof(DialogueNodeExtended.IgnoreBodyGesture)
                or nameof(DialogueNodeExtended.Script)
                or nameof(DialogueNodeExtended.GUIStyle)
                or nameof(DialogueNodeExtended.HideSubtitle)
                or nameof(DialogueNodeExtended.IsSkippable)
                or nameof(DialogueNodeExtended.IsUnskippable)
                or nameof(DialogueNodeExtended.ReplyType)
                or nameof(DialogueNodeExtended.IsDefaultAction)
                or nameof(DialogueNodeExtended.IsMajorDecision)))
            {
                return;
            }

            var diagnode = (DialogueNodeExtended)sender;  //THIS IS A GATE TO CHECK IF VALUES HAVE CHANGED
            var newvalue = diagnode.GetType().GetProperty(e.PropertyName).GetValue(diagnode, null);
            var oldvalue = MirrorDialogueNode.GetType().GetProperty(e.PropertyName).GetValue(MirrorDialogueNode, null);
            if (oldvalue == null || newvalue == null || newvalue.ToString() == oldvalue.ToString())
            {
                return;
            }
            MirrorDialogueNode.GetType().GetProperty(e.PropertyName).SetValue(MirrorDialogueNode, newvalue);
            //IF PASS THEN RECREATE NODE
            var node = SelectedDialogueNode;
            var prop = node.NodeProp;
            IsLocalUpdate = true;  //Full reparse of changed convo not needed.

            var needsRefresh = false; //Controls if refresh chart (auto happens on full parse)
            var needsNodeRefresh = false;
            var needsPlotSectionRefresh = false;

            switch (e.PropertyName)         // Props in both replies and entries. All Games.
            {
                case "Listener":
                    var nListenerIndex = new IntProperty(node.Listener, "nListenerIndex");
                    prop.Properties.AddOrReplaceProp(nListenerIndex);
                    needsNodeRefresh = true;
                    break;
                case "SpeakerIndex":
                    node.SpeakerTag = SelectedSpeakerList.FirstOrDefault(s => s.SpeakerID == node.SpeakerIndex);
                    needsNodeRefresh = true;
                    break;
                case "LineStrRef":
                    var srText = new StringRefProperty(node.LineStrRef, "srText");
                    prop.Properties.AddOrReplaceProp(srText);
                    ApplyLineStrRefChange(node);
                    return;
                case "ExportID":
                    var nExportID = new IntProperty(node.ExportID, "nExportID");
                    prop.Properties.AddOrReplaceProp(nExportID);
                    ApplyExportIdChange(node);
                    return;
                case "ConditionalOrBool":
                    var nConditionalFunc = new IntProperty(node.ConditionalOrBool, "nConditionalFunc");
                    prop.Properties.AddOrReplaceProp(nConditionalFunc);
                    node.ConditionalPlotPath = node.FiresConditional
                        ? PlotDatabases.FindPlotConditionalPathByID(node.ConditionalOrBool, Pcc.Game)
                        : PlotDatabases.FindPlotBoolPathByID(node.ConditionalOrBool, Pcc.Game);
                    needsPlotSectionRefresh = true;
                    break;
                case "ConditionalParam":
                    var nConditionalParam = new IntProperty(node.ConditionalParam, "nConditionalParam");
                    prop.Properties.AddOrReplaceProp(nConditionalParam);
                    needsPlotSectionRefresh = true;
                    break;
                case "Transition":
                    var nStateTransition = new IntProperty(node.Transition, "nStateTransition");
                    prop.Properties.AddOrReplaceProp(nStateTransition);
                    node.TransitionPlotPath = PlotDatabases.FindPlotTransitionPathByID(node.Transition, Pcc.Game);
                    needsPlotSectionRefresh = true;
                    break;
                case "TransitionParam":
                    var nStateTransitionParam = new IntProperty(node.TransitionParam, "nStateTransitionParam");
                    prop.Properties.AddOrReplaceProp(nStateTransitionParam);
                    needsPlotSectionRefresh = true;
                    break;
                case "InterpLength":
                    if (node.InterpData != null)
                    {
                        node.InterpData.WriteProperty(new FloatProperty(node.InterpLength, "InterpLength"));
                    }
                    RefreshNodePlotSectionsInGraph(node);
                    return;
                case "CameraIntimacy":
                    var CameraIntimacy = new IntProperty(node.CameraIntimacy, "nCameraIntimacy");
                    prop.Properties.AddOrReplaceProp(CameraIntimacy);
                    break;
                case "FiresConditional":
                    var bFireConditional = new BoolProperty(node.FiresConditional, "bFireConditional");
                    prop.Properties.AddOrReplaceProp(bFireConditional);
                    node.ConditionalPlotPath = node.FiresConditional
                        ? PlotDatabases.FindPlotConditionalPathByID(node.ConditionalOrBool, Pcc.Game)
                        : PlotDatabases.FindPlotBoolPathByID(node.ConditionalOrBool, Pcc.Game);
                    needsPlotSectionRefresh = true;
                    break;
                case "IsAmbient":
                    var bAmbient = new BoolProperty(node.IsAmbient, "bAmbient");
                    prop.Properties.AddOrReplaceProp(bAmbient);
                    break;
                case "IsNonTextLine":
                    var bNonTextLine = new BoolProperty(node.IsNonTextLine, "bNonTextLine");
                    prop.Properties.AddOrReplaceProp(bNonTextLine);
                    break;
                case "IgnoreBodyGesture":
                    var bIgnoreBodyGestures = new BoolProperty(node.IgnoreBodyGesture, "bIgnoreBodyGestures");
                    prop.Properties.AddOrReplaceProp(bIgnoreBodyGestures);
                    break;
                case "Script":
                    int foundScriptIdx = SelectedConv.ScriptList.FindIndex(s => s == node.Script);
                    var scriptidx = foundScriptIdx >= 0 ? foundScriptIdx - 1 : -1;
                    var nScriptIndex = new IntProperty(scriptidx, "nScriptIndex");
                    prop.Properties.AddOrReplaceProp(nScriptIndex);
                    break;
                case "GUIStyle":
                    var EGUIStyles = new EnumProperty(node.GUIStyle.ToString(), "EConvGUIStyles", Pcc.Game, "eGUIStyle");
                    prop.Properties.AddOrReplaceProp(EGUIStyles);
                    break;
                default:
                    break;
            }
            //Skip SText
            if (Pcc.Game.IsGame3() && e.PropertyName == "HideSubtitle")
            {
                var bAlwaysHideSubtitle = new BoolProperty(node.HideSubtitle, "bAlwaysHideSubtitle");
                prop.Properties.AddOrReplaceProp(bAlwaysHideSubtitle);
            }

            if (!SelectedDialogueNode.IsReply)
            {
                //Ignore replylist for now
                //Ignore aSpeakerList  <-- autorecreated
                var nSpeakerIndex = new IntProperty(node.SpeakerIndex, "nSpeakerIndex");
                prop.Properties.AddOrReplaceProp(nSpeakerIndex);
                var bSkippable = new BoolProperty(node.IsSkippable, "bSkippable");
                prop.Properties.AddOrReplaceProp(bSkippable);
            }
            else
            {
                //Ignore Entry List
                var bUnskippable = new BoolProperty(node.IsUnskippable, "bUnskippable");
                prop.Properties.AddOrReplaceProp(bUnskippable);
                if (e.PropertyName == "ReplyType")
                {
                    var ReplyType = new EnumProperty(node.ReplyType.ToString(), "EReplyTypes", Pcc.Game, "ReplyType");
                    prop.Properties.AddOrReplaceProp(ReplyType);
                    needsRefresh = true;
                }

                if (Pcc.Game.IsGame3() && (e.PropertyName == "IsDefaultAction" || e.PropertyName == "IsMajorDecision"))
                {
                    var bIsDefaultAction = new BoolProperty(node.IsDefaultAction, "bIsDefaultAction");
                    prop.Properties.AddOrReplaceProp(bIsDefaultAction);
                    var bIsMajorDecision = new BoolProperty(node.IsMajorDecision, "bIsMajorDecision");
                    prop.Properties.AddOrReplaceProp(bIsMajorDecision);
                }
            }

            RecreateNodesToProperties(SelectedConv);

            if (needsPlotSectionRefresh)
            {
                RefreshNodePlotSectionsInGraph(node);
            }
            else if (needsNodeRefresh)
            {
                RefreshNodeInGraph(node, persistConversation: false);
            }
            else if (needsRefresh)
                RefreshView();
        }

        #endregion Handling-updates

        #region CreateGraph

        public void GenerateGraph(bool regenerate = false)
        {
            if (regenerate)
            {
                saveView(false);
            }
            else if (File.Exists(JSONpath) && SaveViewMode != ESaveViewMode.AutoGenerate)
            {
                try
                {
                    SavedPositions = JsonConvert.DeserializeObject<List<SaveData>>(File.ReadAllText(JSONpath)) ?? [];
                }
                catch
                {
                    SavedPositions = [];
                }
            }
            else
            {
                SavedPositions = [];
            }
            extraSaveData.Clear();

            // Dispose replaced graph objects if they are not still retained in conversationGraphCache for another conversation
            if (SelectedConv != null)
            {
                conversationGraphCache.Remove(SelectedConv.UIndex);
                conversationGraphViewStates.Remove(SelectedConv.UIndex);
            }
            DisposeUncachedGraphObjects(CurrentObjects);
            SelectedObjects.ClearEx();
            CurrentObjects.ClearEx();
            graphEditor.nodeLayer.RemoveAllChildren();
            graphEditor.edgeLayer.RemoveAllChildren();
            StartPoDStarts = 0;
            StartPoDiagNodes = 0;
            StartPoDReplyNodes = 20;
            if (SelectedConv == null)
                return;

            LoadDialogueObjects();
            Layout(useTransientSavedPositions: regenerate);
            graphEditor.Enabled = true;
            graphEditor.UseWaitCursor = false;
            foreach (DObj o in CurrentObjects)
            {
                o.MouseDown += node_MouseDown;
                o.Click += node_Click;
            }

            ApplySpeakerNodeHighlighting();

            graphEditor.Camera.X = 0;
            graphEditor.Camera.Y = 0;
            if (!regenerate && (SavedPositions.IsEmpty() || SaveViewMode == ESaveViewMode.AutoGenerate))
            {
                AutoLayout();
            }

            UpdateSelectedConnectionHighlighting();
            CacheCurrentConversationGraphState();
        }

        private void DisposeGraphObjects(IEnumerable<DObj> objects)
        {
            if (objects == null)
            {
                return;
            }
            foreach (DObj obj in objects.ToList())
            {
                obj.MouseDown -= node_MouseDown;
                obj.Click -= node_Click;
                obj.Dispose();
            }
        }

        private void DisposeUncachedGraphObjects(IEnumerable<DObj> objects)
        {
            if (objects == null)
            {
                return;
            }
            HashSet<DObj> retained = null;
            if (conversationGraphCache.Count > 0)
            {
                retained = new HashSet<DObj>(ReferenceEqualityComparer.Instance);
                foreach (var list in conversationGraphCache.Values)
                {
                    foreach (DObj obj in list)
                    {
                        retained.Add(obj);
                    }
                }
            }

            foreach (DObj obj in objects.ToList())
            {
                if (retained != null && retained.Contains(obj))
                {
                    continue;
                }
                obj.MouseDown -= node_MouseDown;
                obj.Click -= node_Click;
                obj.Dispose();
            }
        }

        private Dictionary<int, DiagNode> BuildDiagNodeLookup()
        {
            var lookup = new Dictionary<int, DiagNode>(CurrentObjects.Count);
            for (int i = 0; i < CurrentObjects.Count; i++)
            {
                if (CurrentObjects[i] is DiagNode diagNode)
                {
                    lookup.TryAdd(diagNode.NodeID, diagNode);
                }
            }
            return lookup;
        }

        private void CacheCurrentConversationGraphState()
        {
            if (SelectedConv == null || CurrentObjects.Count == 0 || graphEditor == null)
            {
                return;
            }

            conversationGraphCache[SelectedConv.UIndex] = CurrentObjects.ToList();
            conversationGraphViewStates[SelectedConv.UIndex] = (graphEditor.Camera.X, graphEditor.Camera.Y, graphEditor.Camera.ViewScale);
        }

        private void ClearConversationGraphCache(bool disposeAll = false)
        {
            if (conversationGraphCache.Count > 0)
            {
                HashSet<DObj> activeObjects = disposeAll ? null : new HashSet<DObj>(CurrentObjects, ReferenceEqualityComparer.Instance);
                foreach (var list in conversationGraphCache.Values)
                {
                    foreach (DObj obj in list)
                    {
                        if (activeObjects != null && activeObjects.Contains(obj))
                        {
                            continue;
                        }
                        obj.MouseDown -= node_MouseDown;
                        obj.Click -= node_Click;
                        obj.Dispose();
                    }
                }
            }
            conversationGraphCache.Clear();
            conversationGraphViewStates.Clear();
        }

        private void RemoveConversationGraphCache(IEnumerable<int> conversationUIndexes)
        {
            HashSet<DObj> activeObjects = new(CurrentObjects, ReferenceEqualityComparer.Instance);
            foreach (int conversationUIndex in conversationUIndexes.Distinct())
            {
                if (conversationGraphCache.Remove(conversationUIndex, out var cachedList))
                {
                    foreach (DObj obj in cachedList)
                    {
                        if (!activeObjects.Contains(obj))
                        {
                            obj.MouseDown -= node_MouseDown;
                            obj.Click -= node_Click;
                            obj.Dispose();
                        }
                    }
                }
                conversationGraphViewStates.Remove(conversationUIndex);
            }
        }

        private bool TryRestoreConversationGraphFromCache()
        {
            if (SelectedConv == null || !conversationGraphCache.TryGetValue(SelectedConv.UIndex, out var cachedObjects) || cachedObjects.Count == 0)
            {
                return false;
            }

            foreach (var selectedObject in SelectedObjects)
            {
                selectedObject.IsSelected = false;
            }

            SelectedObjects.ClearEx();
            CurrentObjects.ClearEx();
            graphEditor.nodeLayer.RemoveAllChildren();
            graphEditor.edgeLayer.RemoveAllChildren();

            foreach (var graphObject in cachedObjects)
            {
                graphObject.IsSelected = false;
                CurrentObjects.Add(graphObject);
                graphEditor.addNode(graphObject);
            }

            foreach (var graphObject in CurrentObjects.OfType<DBox>())
            {
                graphObject.RemoveConnections();
            }

            foreach (var diagNode in CurrentObjects.OfType<DiagNode>())
            {
                diagNode.InputEdges.Clear();
            }

            var nodesById = BuildDiagNodeLookup();
            foreach (var graphObject in CurrentObjects.OfType<DBox>())
            {
                graphObject.RecreateConnections(nodesById);
            }

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }

            if (conversationGraphViewStates.TryGetValue(SelectedConv.UIndex, out var viewState))
            {
                graphEditor.Camera.ViewScale = viewState.ViewScale;
                graphEditor.Camera.X = viewState.X;
                graphEditor.Camera.Y = viewState.Y;
            }

            graphEditor.Enabled = true;
            graphEditor.UseWaitCursor = false;
            ApplySpeakerNodeHighlighting();
            UpdateSelectedConnectionHighlighting();
            graphEditor.Refresh();
            return true;
        }
        public bool LoadDialogueObjects()
        {
            float x = 0;
            float y = 0;
            int ecnt = SelectedConv.EntryList.Count;
            int rcnt = SelectedConv.ReplyList.Count;
            int max = Math.Max(ecnt, rcnt);

            foreach (var startLink in SelectedConv.StartingList.OrderBy(kvp => kvp.Key))
            {
                var newstart = new DStart(this, startLink.Key, startLink.Value, x, y, graphEditor);
                CurrentObjects.Add(newstart);
            }

            for (int n = 0; n < max; n++)
            {
                if (n < ecnt)
                {
                    CurrentObjects.Add(new DiagNodeEntry(this, SelectedConv.EntryList[n], x, y, graphEditor));
                }

                if (n < rcnt)
                {
                    CurrentObjects.Add(new DiagNodeReply(this, SelectedConv.ReplyList[n], x, y, graphEditor));
                }
            }

            return true;
        }
        public void Layout(bool useTransientSavedPositions = false)
        {
            if (CurrentObjects != null && CurrentObjects.Any())
            {
                var nodesById = BuildDiagNodeLookup();
                foreach (DObj obj in CurrentObjects)
                {
                    graphEditor.addNode(obj);
                }

                foreach (DObj obj in CurrentObjects)
                {
                    obj.CreateConnections(nodesById);
                }

                Dictionary<int, SaveData> savedPositionsByUid = null;
                if (SavedPositions != null && SavedPositions.Count > 0 && (SaveViewMode != ESaveViewMode.AutoGenerate || useTransientSavedPositions))
                {
                    savedPositionsByUid = new Dictionary<int, SaveData>(SavedPositions.Count);
                    foreach (var pos in SavedPositions)
                    {
                        savedPositionsByUid.TryAdd(pos.index, pos);
                    }
                }

                foreach (DObj obj in CurrentObjects)
                {
                    if (savedPositionsByUid != null && savedPositionsByUid.TryGetValue(obj.NodeUID, out SaveData savedInfo))
                    {
                        obj.Layout(savedInfo.X, savedInfo.Y);
                    }
                    else
                    {
                        switch (obj)
                        {
                            case DStart dStart:
                                float ystart = Math.Max(0, dStart.StartNumber) * 127;
                                obj.Layout(0, ystart);
                                break;
                            case DiagNodeReply _:
                                obj.Layout(500, StartPoDReplyNodes);
                                StartPoDReplyNodes += obj.Height + 25;
                                break;
                            case DiagNode _:
                                obj.Layout(250, StartPoDiagNodes);
                                StartPoDiagNodes += obj.Height + 25;
                                break;

                        }
                    }
                }

                foreach (DiagEdEdge edge in graphEditor.edgeLayer)
                {
                    ConvGraphEditor.UpdateEdge(edge);
                }
            }
        }

        public IDisposable SuppressPackageUpdates()
        {
            suppressedPackageUpdateDepth++;
            return new SuppressPackageUpdatesScope(this);
        }

        public IDisposable SuppressPackageUpdatesAndDeferLocalUpdateReset()
        {
            IsLocalUpdate = true;
            return SuppressPackageUpdates();
        }

        private void ReleaseSuppressedPackageUpdates()
        {
            if (suppressedPackageUpdateDepth > 0)
            {
                suppressedPackageUpdateDepth--;
            }
        }

        private sealed class SuppressPackageUpdatesScope : IDisposable
        {
            private DialogueEditorWindow owner;

            public SuppressPackageUpdatesScope(DialogueEditorWindow owner)
            {
                this.owner = owner;
            }

            public void Dispose()
            {
                owner?.ReleaseSuppressedPackageUpdates();
                owner = null;
            }
        }
        private void AutoLayout()
        {
            switch (LayoutMode)
            {
                case ELayoutMode.Waterfall:
                    AutoLayout_Waterfall();
                    break;
                case ELayoutMode.AdvancedColumn:
                    AutoLayout_AdvancedColumn();
                    break;
                default:
                    AutoLayout_SimpleColumn();
                    break;
            }
        }
        private void AutoLayout_SimpleColumn()
        {
            if (CurrentObjects != null && CurrentObjects.Any())
            {
                foreach (DObj obj in CurrentObjects)
                {
                    obj.SetOffset(0, 0); //remove existing positioning
                }

                const float HORIZONTAL_SPACING = 400;
                float VERTICAL_SPACING = 30;
                if (ShowLinesOnTop_MenuItem.IsChecked)
                    VERTICAL_SPACING = 45;

                var layoutEntries = new Queue<DiagNodeEntry>();
                var layoutReplies = new Queue<DiagNodeReply>();
                var layoutStartsList = new List<DStart>();
                foreach (var obj in CurrentObjects)
                {
                    switch (obj)
                    {
                        case DStart dStart:
                            layoutStartsList.Add(dStart);
                            break;
                        case DiagNodeReply diagNodeReply:
                            layoutReplies.Enqueue(diagNodeReply);
                            break;
                        case DiagNodeEntry diagNodeEntry:
                            layoutEntries.Enqueue(diagNodeEntry);
                            break;
                    }
                }
                layoutStartsList.Sort((a, b) =>
                {
                    int cmp = a.StartNumber.CompareTo(b.StartNumber);
                    return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
                });
                var layoutStarts = new Queue<DStart>(layoutStartsList);

                StartPoDStarts = 0;
                float addheight = 0;
                int currentrow = 0;
                while (layoutEntries.Count > 0 || layoutReplies.Count > 0 || layoutStarts.Count > 0)
                {
                    if (layoutStarts.Count > 0 && (layoutStarts.Peek().StartNumber <= currentrow || (layoutEntries.Count == 0 && layoutReplies.Count == 0)))
                    {
                        DStart start = layoutStarts.Dequeue();
                        start.SetOffset(0, StartPoDStarts);
                        if (start.Height > addheight)
                        {
                            addheight = start.Height;
                        }
                    }

                    if (layoutEntries.Count > 0)
                    {
                        DiagNodeEntry entry = layoutEntries.Dequeue();
                        entry.SetOffset(HORIZONTAL_SPACING, StartPoDStarts);
                        if (entry.Height > addheight)
                        {
                            addheight = entry.Height;
                        }
                    }

                    if (layoutReplies.Count > 0)
                    {
                        DiagNodeReply reply = layoutReplies.Dequeue();
                        reply.SetOffset(HORIZONTAL_SPACING * 2, StartPoDStarts + 30);
                        if (reply.Height > addheight)
                        {
                            addheight = reply.Height;
                        }
                    }

                    //Adjust height of next start
                    StartPoDStarts += addheight + VERTICAL_SPACING;
                    addheight = 0;
                    currentrow++;
                }

                EnsureLayoutHasNoOverlaps();

                foreach (DiagEdEdge edge in graphEditor.edgeLayer)
                {
                    ConvGraphEditor.UpdateEdge(edge);
                }
            }
        }
        private void AutoLayout_AdvancedColumn()
        {
            foreach (DObj obj in CurrentObjects)
            {
                obj.SetOffset(0, 0); //remove existing positioning
            }
            int rowAt = 0;
            int maxEntryRow = -1;
            int maxReplyRow = -1;
            int maxStartrow = -1;
            float maxobjHeight = 0;
            float rowShift = 0;
            float COLUMN_SPACING = float.TryParse(ColumnSpace.ToString(), out float clmSp) ? clmSp + 150 : 350;
            float WATERFALL_SPACING = float.TryParse(WaterfallSpace.ToString(), out float wSp) ? wSp : 40;
            float ROW_SPACING = float.TryParse(RowSpace.ToString(), out float rowSp) ? rowSp : 200;
            var visitedNodes = new HashSet<int>();
            var queuedBranchNodeIds = new HashSet<int>();
            Queue<DStart> startNodes = new(CurrentObjects.OfType<DStart>().OrderBy(s => s.Order));
            Dictionary<int, DiagNode> remainingNodesByUid = new();
            List<DiagNode> orderedNodes = CurrentObjects.OfType<DiagNode>().OrderBy(n => n.NodeUID).ToList();
            foreach (var n in orderedNodes)
            {
                remainingNodesByUid.TryAdd(n.NodeUID, n);
            }
            var BranchQueue = new Queue<DiagNode>();

            while (remainingNodesByUid.Count > 0)
            {
                if (startNodes.Count > 0)
                {
                    DStart firstNode = startNodes.Dequeue();
                    if (maxEntryRow <= maxReplyRow) // means finished on reply
                    {
                        maxStartrow = maxReplyRow + 1; //start next row.
                    }
                    else
                    {
                        maxStartrow = maxEntryRow + 1;
                    }

                    firstNode.SetOffset(0, maxStartrow * ROW_SPACING + rowShift);
                    visitedNodes.Add(firstNode.NodeUID);
                    remainingNodesByUid.TryGetValue(firstNode.StartNumber, out DiagNode nextNode);
                    if (nextNode != null && !visitedNodes.Contains(nextNode.NodeUID))
                    {
                        while (!(nextNode == null && BranchQueue.IsEmpty()))
                        {
                            var thisNode = nextNode;
                            nextNode = null;
                            if (thisNode != null && !visitedNodes.Contains(thisNode.NodeUID))
                            {
                                int r = 0;
                                if (!thisNode.Node.IsReply)
                                {
                                    if (maxobjHeight > ROW_SPACING) //On entry set spacing for this row
                                    {
                                        rowShift += maxobjHeight + 30 - ROW_SPACING;
                                    }

                                    if (maxEntryRow >= rowAt)
                                        rowAt = maxEntryRow + 1;

                                    r = 1000; //Conversion factor from nIndex to NodeUID to link to reply
                                    thisNode.SetOffset(COLUMN_SPACING, rowAt * ROW_SPACING + rowShift);
                                    maxEntryRow = rowAt;
                                    maxobjHeight = thisNode.Height;
                                }
                                else
                                {
                                    if (maxReplyRow >= rowAt)
                                        rowAt = maxReplyRow + 1;

                                    thisNode.SetOffset(2 * COLUMN_SPACING, rowAt * ROW_SPACING + rowShift + WATERFALL_SPACING);
                                    maxReplyRow = rowAt;
                                    rowAt++;  //After reply go to next row.
                                    if (thisNode.Height > maxobjHeight)
                                    {
                                        maxobjHeight = thisNode.Height;
                                    }
                                }
                                visitedNodes.Add(thisNode.NodeUID);
                                remainingNodesByUid.Remove(thisNode.NodeUID);
                                if (thisNode.Links.Count != 0)
                                {
                                    for (int i = 0; i < thisNode.Links.Count; i++)
                                    {
                                        if (!remainingNodesByUid.TryGetValue(thisNode.Links[i].Index + r, out var targetNode)
                                            || visitedNodes.Contains(targetNode.NodeUID)
                                            || queuedBranchNodeIds.Contains(targetNode.NodeUID))
                                        {
                                            continue;
                                        }

                                        if (nextNode == null)
                                        {
                                            nextNode = targetNode;
                                            continue;
                                        }

                                        BranchQueue.Enqueue(targetNode);
                                        queuedBranchNodeIds.Add(targetNode.NodeUID);
                                    }
                                }
                            }
                            else if (!BranchQueue.IsEmpty())//REACHED END OF BRANCH PULL nextNode from STACK
                            {
                                nextNode = BranchQueue.Dequeue();
                                queuedBranchNodeIds.Remove(nextNode.NodeUID);
                                if (visitedNodes.Contains(nextNode.NodeUID)) //if nextnode is already up, make sure stack is pulled again without moving down.
                                {
                                    nextNode = null;
                                }
                            }
                            else
                            {
                                rowAt++;
                            }
                        }
                    }
                }
                else //everything else is orphan.
                {
                    int orphanStartRow = Math.Max(0, Math.Max(maxEntryRow, maxReplyRow) + 1);
                    int orphanrowEntry = orphanStartRow;
                    int orphanrowReply = orphanStartRow;
                    foreach (var obj in orderedNodes)
                    {
                        if (!remainingNodesByUid.ContainsKey(obj.NodeUID))
                        {
                            continue;
                        }
                        if (obj.Node.IsReply)
                        {
                            obj.SetOffset(2 * COLUMN_SPACING, orphanrowReply * ROW_SPACING + rowShift + WATERFALL_SPACING);
                            orphanrowReply++;
                        }
                        else
                        {
                            obj.SetOffset(1 * COLUMN_SPACING, orphanrowEntry * ROW_SPACING + rowShift);
                            orphanrowEntry++;
                        }
                    }
                    break;
                }
            }

            EnsureLayoutHasNoOverlaps();

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }
        }
        private void AutoLayout_Waterfall()
        {
            foreach (DObj obj in CurrentObjects)
            {
                obj.SetOffset(0, 0); //remove existing positioning
            }

            const float COLUMN_GAP = 24f;
            const float ROW_GAP = 12f;

            var visitedNodes = new HashSet<int>();
            List<DStart> startNodes = CurrentObjects.OfType<DStart>().OrderBy(n => n.Order).ToList();
            var allNodes = CurrentObjects.OfType<DiagNode>().OrderBy(n => n.NodeUID).ToDictionary(n => n.NodeUID);
            var queuedBranchNodeIds = new HashSet<int>();

            // Pass 1: Assign logical (column, row) to every node via graph traversal.
            // Primary outgoing link continues on the same row; secondary links get new rows.
            var nodeLogicalPos = new Dictionary<int, (int col, int row)>();
            var startLogicalPos = new Dictionary<int, (int col, int row)>();
            int maxUsedRow = -1;
            int nextFreeRow = 0;

            static int GetTargetUid(DiagNode src, ReplyChoiceNode link) =>
                src.Node.IsReply ? link.Index : link.Index + 1000;

            foreach (var startNode in startNodes)
            {
                int startRow = Math.Max(nextFreeRow, maxUsedRow + 1);
                startLogicalPos[startNode.Order] = (0, startRow);
                maxUsedRow = Math.Max(maxUsedRow, startRow);
                visitedNodes.Add(startNode.NodeUID);

                if (!allNodes.TryGetValue(startNode.StartNumber, out var nextNode)
                    || visitedNodes.Contains(nextNode.NodeUID))
                {
                    nextFreeRow = maxUsedRow + 1;
                    continue;
                }

                var branchStack = new Stack<(DiagNode node, int col, int row)>();
                int nextBranchRow = startRow;
                int colAt = 1;
                int rowAt = startRow;

                while (nextNode != null || branchStack.Count > 0)
                {
                    if (nextNode == null)
                    {
                        while (branchStack.Count > 0)
                        {
                            var b = branchStack.Pop();
                            queuedBranchNodeIds.Remove(b.node.NodeUID);
                            if (!visitedNodes.Contains(b.node.NodeUID))
                            {
                                nextNode = b.node;
                                colAt = b.col;
                                rowAt = b.row;
                                break;
                            }
                        }
                        if (nextNode == null) break;
                    }

                    if (visitedNodes.Contains(nextNode.NodeUID))
                    {
                        nextNode = null;
                        continue;
                    }

                    var current = nextNode;
                    nodeLogicalPos[current.NodeUID] = (colAt, rowAt);
                    maxUsedRow = Math.Max(maxUsedRow, rowAt);
                    visitedNodes.Add(current.NodeUID);

                    int nextCol = colAt + 1;
                    nextNode = null;

                    var deferredBranches = new List<(DiagNode node, int col, int row)>();
                    foreach (var link in current.Links)
                    {
                        int uid = GetTargetUid(current, link);
                        if (!allNodes.TryGetValue(uid, out var target)
                            || visitedNodes.Contains(target.NodeUID)
                            || queuedBranchNodeIds.Contains(target.NodeUID))
                        {
                            continue;
                        }

                        if (nextNode == null)
                        {
                            nextNode = target;
                            continue;
                        }

                        nextBranchRow = Math.Max(nextBranchRow + 1, maxUsedRow + 1);
                        deferredBranches.Add((target, nextCol, nextBranchRow));
                    }

                    for (int i = deferredBranches.Count - 1; i >= 0; i--)
                    {
                        var deferredBranch = deferredBranches[i];
                        if (queuedBranchNodeIds.Add(deferredBranch.node.NodeUID))
                        {
                            branchStack.Push(deferredBranch);
                        }
                    }

                    colAt = nextCol;
                }

                nextFreeRow = maxUsedRow + 1;
            }

            // Orphan nodes
            int orphanRow = Math.Max(nextFreeRow, maxUsedRow + 1);
            foreach (var node in allNodes.Values
                         .Where(n => !visitedNodes.Contains(n.NodeUID))
                         .OrderBy(n => n.NodeUID))
            {
                nodeLogicalPos[node.NodeUID] = (node.Node.IsReply ? 2 : 1, orphanRow);
                maxUsedRow = Math.Max(maxUsedRow, orphanRow);
                orphanRow++;
            }

            // Pass 2: Apply compact measured spacing so rows stay horizontal without overlap.
            var columnWidths = new Dictionary<int, float>();
            var rowHeights = new Dictionary<int, float>();

            foreach (var startNode in startNodes)
            {
                if (!startLogicalPos.TryGetValue(startNode.Order, out var sp))
                    continue;

                float width = startNode.Bounds.Width;
                float height = startNode.Bounds.Height;
                if (!columnWidths.TryGetValue(sp.col, out float currentColumnWidth) || width > currentColumnWidth)
                    columnWidths[sp.col] = width;
                if (!rowHeights.TryGetValue(sp.row, out float currentRowHeight) || height > currentRowHeight)
                    rowHeights[sp.row] = height;
            }

            foreach (var (uid, (col, row)) in nodeLogicalPos)
            {
                if (!allNodes.TryGetValue(uid, out var node))
                    continue;

                float width = node.Bounds.Width;
                float height = node.Bounds.Height;
                if (!columnWidths.TryGetValue(col, out float currentColumnWidth) || width > currentColumnWidth)
                    columnWidths[col] = width;
                if (!rowHeights.TryGetValue(row, out float currentRowHeight) || height > currentRowHeight)
                    rowHeights[row] = height;
            }

            int maxCol = Math.Max(columnWidths.Keys.DefaultIfEmpty(0).Max(), startLogicalPos.Values.DefaultIfEmpty().Max(p => p.col));
            int maxRow = Math.Max(rowHeights.Keys.DefaultIfEmpty(0).Max(), Math.Max(startLogicalPos.Values.DefaultIfEmpty().Max(p => p.row), nodeLogicalPos.Values.DefaultIfEmpty().Max(p => p.row)));

            var columnX = new float[maxCol + 1];
            for (int col = 1; col <= maxCol; col++)
            {
                float previousWidth = columnWidths.TryGetValue(col - 1, out float w) ? w : 160f;
                columnX[col] = columnX[col - 1] + previousWidth + COLUMN_GAP;
            }

            var rowY = new float[maxRow + 1];
            for (int row = 1; row <= maxRow; row++)
            {
                float previousHeight = rowHeights.TryGetValue(row - 1, out float h) ? h : 100f;
                rowY[row] = rowY[row - 1] + previousHeight + ROW_GAP;
            }

            foreach (var startNode in startNodes)
            {
                if (startLogicalPos.TryGetValue(startNode.Order, out var sp))
                    startNode.SetOffset(columnX[sp.col], rowY[sp.row]);
            }

            foreach (var (uid, (col, row)) in nodeLogicalPos)
            {
                if (!allNodes.TryGetValue(uid, out var node)) continue;
                node.SetOffset(columnX[col], rowY[row]);
            }

            // Do NOT call EnsureLayoutHasNoOverlaps here: that function only pushes nodes
            // downward and would collapse the intentional horizontal waterfall rows.

            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }
        }

        private void EnsureLayoutHasNoOverlaps()
        {
            const float overlapPadding = 8f;
            var positionedNodes = CurrentObjects
                .Where(o => o is DiagNode or DStart)
                .OrderBy(o => o.GlobalFullBounds.Left)
                .ThenBy(o => o.GlobalFullBounds.Top)
                .ToList();

            var settledNodes = new List<DObj>(positionedNodes.Count);
            foreach (var node in positionedNodes)
            {
                bool moved;
                int safetyCounter = 0;
                do
                {
                    moved = false;
                    float shiftDown = 0f;
                    var nodeBounds = node.GlobalFullBounds;

                    foreach (var settledNode in settledNodes)
                    {
                        var settledBounds = settledNode.GlobalFullBounds;
                        bool horizontalOverlap = nodeBounds.Left < settledBounds.Right + overlapPadding
                                                 && nodeBounds.Right + overlapPadding > settledBounds.Left;
                        if (!horizontalOverlap)
                        {
                            continue;
                        }

                        bool verticalOverlap = nodeBounds.Top < settledBounds.Bottom + overlapPadding
                                               && nodeBounds.Bottom + overlapPadding > settledBounds.Top;
                        if (!verticalOverlap)
                        {
                            continue;
                        }

                        float thisShift = settledBounds.Bottom + overlapPadding - nodeBounds.Top;
                        if (thisShift > shiftDown)
                        {
                            shiftDown = thisShift;
                        }
                    }

                    if (shiftDown > 0)
                    {
                        node.OffsetBy(0, shiftDown);
                        moved = true;
                    }
                } while (moved && ++safetyCounter < positionedNodes.Count + 4);

                settledNodes.Add(node);
            }
        }

        private void RefreshViewCore(bool preserveLayout)
        {
            if (SelectedConv != null)
            {
                Properties_InterpreterWPF.LoadExport(CurrentLoadedExport);
                if (SelectedDialogueNode != null)
                {
                    RefreshExportLoaders();
                }

                GenerateGraph(preserveLayout);
                if (SaveViewMode != ESaveViewMode.AutoGenerate)
                {
                    saveView(false);
                }
            }
        }

        public void RefreshView()
        {
            RefreshViewCore(false);
        }

        private void RefreshViewPreserveLayout()
        {
            RefreshViewCore(true);
        }

        /// <summary>
        /// Deferred graph refresh safe to call from Piccolo event handlers.
        /// Rebuilds the graph on the next message pump cycle to avoid re-entrancy.
        /// </summary>
        public void ForceRefreshFromGraph()
        {
            graphEditor?.BeginInvoke(RefreshView);
        }

        public void OpenPlotToolFromGraph(DiagNode node, bool isTransition)
        {
            if (node == null)
            {
                return;
            }

            if (DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply) != null)
            {
                OpenInAction(isTransition ? "PlotDbTrans" : "PlotDbCnd");
            }
        }

        private void ClearGraphSelection()
        {
            foreach (var oldselection in SelectedObjects)
            {
                oldselection.IsSelected = false;
            }

            SelectedObjects.ClearEx();
            Start_ListBox.SelectedIndex = -1;

            SelectedDialogueNode = null;
            MirrorDialogueNode = null;
            UpdateEmbeddedSequenceEditor();

            EndInlineLineStrRefEdit(false);
            EndInlinePlotFieldEdit(false);
            ClearInlineLinkEditor();
            ClearInterpDataTree();
            SoundpanelWPF_F.UnloadExport();
            SoundpanelWPF_M.UnloadExport();
            FaceFXAnimSetEditorControl_F.UnloadExport();
            FaceFXAnimSetEditorControl_M.UnloadExport();
            SoundpanelFemaleControl.Visibility = Visibility.Hidden;
            SoundpanelMaleControl.Visibility = Visibility.Hidden;

            SetUIMode(0, true);
            UpdateSelectedConnectionHighlighting();
            graphEditor?.Refresh();
        }

        private void RefreshExportLoaders()
        {
            BuildInterpDataTree();
            LoadInlineLinkEditor(SelectedObjects.FirstOrDefault() as DiagNode);

            if (SelectedDialogueNode.WwiseStream_Female == null)
            {
                SoundpanelFemaleControl.Visibility = Visibility.Hidden;
                SoundpanelWPF_F.UnloadExport();
            }
            else
            {
                SoundpanelFemaleControl.Visibility = Visibility.Visible;
                SoundpanelWPF_F.LoadExport(SelectedDialogueNode.WwiseStream_Female);
            }

            if (SelectedDialogueNode.WwiseStream_Male == null)
            {
                SoundpanelMaleControl.Visibility = Visibility.Hidden;
                SoundpanelWPF_M.UnloadExport();
            }
            else
            {
                SoundpanelMaleControl.Visibility = Visibility.Visible;
                SoundpanelWPF_M.LoadExport(SelectedDialogueNode.WwiseStream_Male);
            }

            if (SelectedDialogueNode.SpeakerTag?.FaceFX_Female is ExportEntry faceFX_f)
            {
                FaceFXAnimSetEditorControl_F.LoadExport(faceFX_f);
                FaceFXAnimSetEditorControl_F.SelectLineByName(SelectedDialogueNode.FaceFX_Female);
            }
            else
            {
                FaceFXAnimSetEditorControl_F.UnloadExport();
            }

            if (SelectedDialogueNode.SpeakerTag?.FaceFX_Male is ExportEntry faceFX_m)
            {
                FaceFXAnimSetEditorControl_M.LoadExport(faceFX_m);
                FaceFXAnimSetEditorControl_M.SelectLineByName(SelectedDialogueNode.FaceFX_Male);
            }
            else
            {
                FaceFXAnimSetEditorControl_M.UnloadExport();
            }
        }

        public void RefreshSelectedNodeAfterInterpMutation(int? preferredInterpSelectionUIndex = null)
        {
            if (SelectedDialogueNode == null)
            {
                return;
            }

            if (SelectedDialogueNode.InterpData?.GetProperty<FloatProperty>("InterpLength") is FloatProperty lengthprop)
            {
                if (MirrorDialogueNode != null)
                {
                    MirrorDialogueNode.InterpLength = lengthprop.Value;
                }
                SelectedDialogueNode.InterpLength = lengthprop.Value;
            }

            if (CurrentLoadedExport != null)
            {
                Properties_InterpreterWPF.LoadExport(CurrentLoadedExport);
            }

            RefreshInterpDataTreePreserveState(preferredInterpSelectionUIndex ?? GetSelectedInterpDataTreeExport()?.UIndex ?? SelectedDialogueNode.InterpData?.UIndex);
            LoadInlineLinkEditor(SelectedObjects.FirstOrDefault() as DiagNode);
        }

        private void InvalidateInterpChildrenCache()
        {
            cachedInterpChildrenByParent = null;
            cachedInterpChildrenPcc = null;
        }

        private Dictionary<int, List<ExportEntry>> GetOrBuildInterpChildrenByParent()
        {
            if (cachedInterpChildrenByParent != null && ReferenceEquals(cachedInterpChildrenPcc, Pcc))
            {
                return cachedInterpChildrenByParent;
            }

            var map = new Dictionary<int, List<ExportEntry>>();
            foreach (ExportEntry export in Pcc.Exports)
            {
                if (!map.TryGetValue(export.idxLink, out var children))
                {
                    children = [];
                    map[export.idxLink] = children;
                }
                children.Add(export);
            }

            cachedInterpChildrenByParent = map;
            cachedInterpChildrenPcc = Pcc;
            return map;
        }

        private void BuildInterpDataTree(bool selectRoot = true)
        {
            ClearInterpDataTree();

            if (SelectedDialogueNode?.InterpData is not ExportEntry interpDataExport || Pcc == null)
            {
                UnloadInterpDataEditors();
                return;
            }

            InterpData_MetadataEditor.LoadPccData(Pcc);

            var childrenByParent = GetOrBuildInterpChildrenByParent();

            var root = BuildInterpDataTreeNode(interpDataExport, null, new HashSet<int>(), childrenByParent);
            if (root == null)
            {
                UnloadInterpDataEditors();
                return;
            }

            root.IsExpanded = true;
            InterpDataTreeNodes.Add(root);
            if (selectRoot)
            {
                root.IsSelected = true;
                LoadInterpDataEditors(interpDataExport);
            }
        }

        private TreeViewEntry BuildInterpDataTreeNode(ExportEntry exportEntry, TreeViewEntry parent, HashSet<int> visitedUIndexes, IReadOnlyDictionary<int, List<ExportEntry>> childrenByParent)
        {
            if (!visitedUIndexes.Add(exportEntry.UIndex))
            {
                return null;
            }

            var node = new TreeViewEntry(exportEntry) { Parent = parent };
            if (!childrenByParent.TryGetValue(exportEntry.UIndex, out var children))
            {
                return node;
            }

            foreach (var child in children)
            {
                var childNode = BuildInterpDataTreeNode(child, node, visitedUIndexes, childrenByParent);
                if (childNode != null)
                {
                    node.Sublinks.Add(childNode);
                }
            }

            return node;
        }

        private void ClearInterpDataTree()
        {
            _interpDataContextExport = null;
            foreach (var root in InterpDataTreeNodes.ToList())
            {
                foreach (var node in root.FlattenTree())
                {
                    node.Dispose();
                }
            }

            InterpDataTreeNodes.ClearEx();
            UnloadInterpDataEditors();
        }

        private ExportEntry GetSelectedInterpDataTreeExport()
        {
            return InterpDataTreeView?.SelectedItem is TreeViewEntry { Entry: ExportEntry export } ? export : null;
        }

        private ExportEntry _interpDataContextExport;

        private void InterpDataTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            _interpDataContextExport = null;
            if (e.NewValue is TreeViewEntry { Entry: ExportEntry export })
            {
                if (!ReferenceEquals(export, loadedInterpDataEditorExport))
                {
                    LoadInterpDataEditors(export);
                }
            }
            else if (suppressInterpDataInterpreterUnloadDepth == 0)
            {
                UnloadInterpDataEditors();
            }
        }

        private void LoadInterpDataEditors(ExportEntry export)
        {
            bool isMoveTrack = export.ClassName == "InterpTrackMove";
            InterpData_CurveEditorTab.IsEnabled = isMoveTrack && InterpData_CurveEditor.CanParse(export);
            InterpData_CurveEditor3DTab.IsEnabled = isMoveTrack && InterpData_CurveEditor3D.CanParse(export);

            if (InterpDataEditorTabControl.SelectedItem is TabItem selectedTab && !selectedTab.IsEnabled)
            {
                InterpDataEditorTabControl.SelectedItem = InterpData_InterpreterTab;
            }

            LoadActiveInterpDataEditor(export);
            loadedInterpDataEditorExport = export;
        }

        private void LoadActiveInterpDataEditor(ExportEntry export)
        {
            if (InterpDataEditorTabControl.SelectedItem == InterpData_MetadataEditorTab)
            {
                InterpData_MetadataEditor.LoadExport(export);
            }
            else if (InterpDataEditorTabControl.SelectedItem == InterpData_CurveEditorTab)
            {
                InterpData_CurveEditor.LoadExport(export);
            }
            else if (InterpDataEditorTabControl.SelectedItem == InterpData_CurveEditor3DTab)
            {
                InterpData_CurveEditor3D.ConfigureTrackAnchorConversation(SelectedConv, SelectedDialogueNode);
                InterpData_CurveEditor3D.LoadExport(export);
            }
            else
            {
                InterpData_InterpreterWPF.LoadExport(export);
            }
        }

        private void InterpDataEditorTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source == InterpDataEditorTabControl && GetSelectedInterpDataTreeExport() is ExportEntry selectedExport)
            {
                LoadActiveInterpDataEditor(selectedExport);
            }
        }

        private void QueueInterpDataEditorsReload(int exportUIndex)
        {
            pendingInterpDataEditorsReload?.Abort();
            pendingInterpDataEditorsReload = Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                pendingInterpDataEditorsReload = null;
                if (GetSelectedInterpDataTreeExport() is ExportEntry selectedExport && selectedExport.UIndex == exportUIndex)
                {
                    LoadInterpDataEditors(selectedExport);
                }
            }));
        }

        private void UnloadInterpDataEditors()
        {
            loadedInterpDataEditorExport = null;
            InterpData_InterpreterWPF.UnloadExport();
            InterpData_MetadataEditor.UnloadExport();
            InterpData_CurveEditor.UnloadExport();
            InterpData_CurveEditor3D.UnloadExport();
            InterpData_CurveEditorTab.IsEnabled = false;
            InterpData_CurveEditor3DTab.IsEnabled = false;
        }

        private void RefreshInterpDataTreePreserveState(int? preferredSelectedUIndex = null)
        {
            var expanded = InterpDataTreeNodes
                .SelectMany(root => root.FlattenTree())
                .Where(node => node.IsExpanded && node.Entry is ExportEntry)
                .Select(node => node.UIndex)
                .ToHashSet();

            int? selectedUIndex = preferredSelectedUIndex;
            if (!selectedUIndex.HasValue && InterpDataTreeView?.SelectedItem is TreeViewEntry selected && selected.Entry is ExportEntry)
            {
                selectedUIndex = selected.UIndex;
            }

            suppressInterpDataInterpreterUnloadDepth++;
            try
            {
                BuildInterpDataTree(selectRoot: false);

                TreeViewEntry selectedNode = null;
                foreach (var node in InterpDataTreeNodes.SelectMany(root => root.FlattenTree()))
                {
                    if (expanded.Contains(node.UIndex))
                    {
                        node.IsExpanded = true;
                    }

                    if (selectedUIndex.HasValue && node.UIndex == selectedUIndex.Value)
                    {
                        selectedNode = node;
                    }
                }

                selectedNode ??= InterpDataTreeNodes.FirstOrDefault();
                if (selectedNode != null)
                {
                    selectedNode.IsSelected = true;
                    selectedNode.ExpandParents();
                }
            }
            finally
            {
                suppressInterpDataInterpreterUnloadDepth--;
            }
        }

        private void InterpDataTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not TreeViewItem && source != null)
            {
                source = System.Windows.Media.VisualTreeHelper.GetParent(source);
            }

            if (source is TreeViewItem item)
            {
                item.IsSelected = true;
                item.Focus();
                _interpDataContextExport = item.DataContext is TreeViewEntry { Entry: ExportEntry export } ? export : null;
            }
            else
            {
                _interpDataContextExport = null;
            }
        }

        private void InterpDataTreeContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu menu)
            {
                return;
            }

            var selectedExport = _interpDataContextExport ?? GetSelectedInterpDataTreeExport();
            bool isInterpData = selectedExport?.ClassName == "InterpData";
            bool isInterpTrackMove = selectedExport?.ClassName == "InterpTrackMove";
            bool isInterpTrackDirector = selectedExport?.ClassName == "InterpTrackDirector";
            bool isGestureTrack = selectedExport?.ClassName is "BioEvtSysTrackGesture" or "SFXModule_Gestures" or "SFXSkeletalMeshActor";

            SetContextMenuItemVisibility(menu, "ShiftInterpTrackMovesInInterpData", isInterpData ? Visibility.Visible : Visibility.Collapsed);
            SetContextMenuItemVisibility(menu, "ShiftSelectedInterpTrackMove", isInterpTrackMove ? Visibility.Visible : Visibility.Collapsed);
            SetContextMenuItemVisibility(menu, "GenerateCameraPresets", isInterpTrackMove || isInterpTrackDirector ? Visibility.Visible : Visibility.Collapsed);
            SetContextMenuItemVisibility(menu, "OpenGestureAnimationImporter", isGestureTrack ? Visibility.Visible : Visibility.Collapsed);
        }

        private static void SetContextMenuItemVisibility(ItemsControl parent, string tag, Visibility visibility)
        {
            foreach (var item in parent.Items)
            {
                if (item is MenuItem menuItem)
                {
                    if ((menuItem.Tag as string) == tag)
                    {
                        menuItem.Visibility = visibility;
                    }

                    if (menuItem.Items.Count > 0)
                    {
                        SetContextMenuItemVisibility(menuItem, tag, visibility);
                    }
                }
            }
        }

        private static IEntry GetTopLevelEntry(IEntry entry)
        {
            if (entry == null)
            {
                return null;
            }

            while (entry.HasParent)
            {
                entry = entry.Parent;
            }

            return entry;
        }

        private IEntry GetTopLevelConversationEntry(ConversationExtended conversation)
        {
            return GetTopLevelEntry(conversation?.Export);
        }

        private static bool IsEntryDescendantOrSame(IEntry entry, IEntry ancestor)
        {
            if (entry == null || ancestor == null)
            {
                return false;
            }

            IEntry current = entry;
            while (current != null)
            {
                if (current == ancestor)
                {
                    return true;
                }

                current = current.Parent;
            }

            return false;
        }

        private List<ExportEntry> GetBioConversationsUnderEntry(IEntry rootEntry)
        {
            return Pcc?.Exports
                .Where(exp => exp.ClassName == "BioConversation" && IsEntryDescendantOrSame(exp, rootEntry))
                .ToList() ?? [];
        }

        private PortingOptions GetConversationPortingOptions(IEntry sourceEntry, IEntry targetEntry)
        {
            var treeMergeDialog = new TreeMergeDialog(sourceEntry, targetEntry, Pcc.Game)
            {
                Owner = this
            };

            treeMergeDialog.ShowDialog();
            treeMergeDialog.PortingOption.PortUsingDonors = treeMergeDialog.PortUsingDonors;
            treeMergeDialog.PortingOption.PortGlobalsAsImports = treeMergeDialog.PortGlobalsAsImports;
            treeMergeDialog.PortingOption.PortExportsAsImportsWhenPossible = treeMergeDialog.PortExportsAsImportsWhenPossible;
            treeMergeDialog.PortingOption.PortExportsMemorySafe = treeMergeDialog.PortExportsMemorySafe;
            return treeMergeDialog.PortingOption;
        }

        private int? GetPreferredConversationSelectionUIndex(IEntry rootEntry, int? fallbackConversationUIndex = null)
        {
            var importedConversation = GetBioConversationsUnderEntry(rootEntry).FirstOrDefault();
            return importedConversation?.UIndex ?? fallbackConversationUIndex;
        }

        private static List<IEntry> GetEntryTree(IEntry rootEntry)
        {
            if (rootEntry == null)
            {
                return [];
            }

            return [rootEntry, .. rootEntry.GetAllDescendants()];
        }

        private static string GetRelativeEntryPath(IEntry rootEntry, IEntry entry)
        {
            if (rootEntry == null || entry == null)
            {
                return null;
            }

            if (ReferenceEquals(rootEntry, entry))
            {
                return string.Empty;
            }

            string rootPath = rootEntry.InstancedFullPath;
            string entryPath = entry.InstancedFullPath;
            if (string.IsNullOrEmpty(rootPath) || string.IsNullOrEmpty(entryPath))
            {
                return entryPath;
            }

            return entryPath.StartsWith(rootPath + ".", StringComparison.OrdinalIgnoreCase)
                ? entryPath[(rootPath.Length + 1)..]
                : entryPath;
        }

        private static Dictionary<string, IEntry> BuildRelativeEntryPathMap(IEntry rootEntry)
        {
            return GetEntryTree(rootEntry)
                .GroupBy(entry => GetRelativeEntryPath(rootEntry, entry), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        }

        private static List<(IEntry Entry, string RelativePath, string LookupKey)> BuildReplacementSnapshot(IEntry rootEntry)
        {
            return GetEntryTree(rootEntry)
                .Select(entry =>
                    (
                        Entry: entry,
                        RelativePath: GetRelativeEntryPath(rootEntry, entry),
                        LookupKey: GetEntryReplacementLookupKey(entry)
                    ))
                .ToList();
        }

        private static int? TryGetWwiseEventStrRef(IEntry entry)
        {
            if (entry?.ClassName != "WwiseEvent")
            {
                return null;
            }

            string objectName = entry.ObjectName.Name;
            if (!objectName.StartsWith("VO_", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string parsing = objectName[3..];
            int nextUnderscore = parsing.IndexOf('_');
            if (nextUnderscore <= 0)
            {
                return null;
            }

            return int.TryParse(parsing[..nextUnderscore], out int parsedInt) ? parsedInt : null;
        }

        private static int? TryGetWwiseStreamStrRef(IEntry entry)
        {
            if (entry?.ClassName != "WwiseStream")
            {
                return null;
            }

            string[] splits = entry.ObjectName.Name.Split('_', ',');
            for (int i = splits.Length - 1; i >= 0; i--)
            {
                if (int.TryParse(splits[i], out int parsedInt))
                {
                    return parsedInt;
                }
            }

            return null;
        }

        private static string GetAudioGenderToken(IEntry entry)
        {
            string objectName = entry?.ObjectName.Name ?? string.Empty;
            if (objectName.Contains("_f_", StringComparison.OrdinalIgnoreCase))
            {
                return "f";
            }

            if (objectName.Contains("_m_", StringComparison.OrdinalIgnoreCase))
            {
                return "m";
            }

            return string.Empty;
        }

        private static string NormalizeReplacementLookupText(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            text = RemoveWrappingQuotes(text);
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private static string GetEntryReplacementLookupKey(IEntry entry)
        {
            if (entry?.FileRef == null)
            {
                return null;
            }

            int? strRef = entry.ClassName switch
            {
                "WwiseEvent" => TryGetWwiseEventStrRef(entry),
                "WwiseStream" => TryGetWwiseStreamStrRef(entry),
                _ => null
            };

            if (!strRef.HasValue)
            {
                return null;
            }

            string tlkText = NormalizeReplacementLookupText(GlobalFindStrRefbyID(strRef.Value, entry.FileRef));
            if (string.IsNullOrWhiteSpace(tlkText) || tlkText == "No Data")
            {
                tlkText = strRef.Value.ToString();
            }

            return $"{entry.ClassName}|{GetAudioGenderToken(entry)}|{tlkText}";
        }

        private static Dictionary<string, IEntry> BuildReplacementLookupKeyMap(IEntry rootEntry)
        {
            return GetEntryTree(rootEntry)
                .Select(entry => (entry, key: GetEntryReplacementLookupKey(entry)))
                .Where(item => !string.IsNullOrWhiteSpace(item.key))
                .GroupBy(item => item.key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().entry, StringComparer.OrdinalIgnoreCase);
        }

        private static ListenableDictionary<IEntry, IEntry> BuildReplacementRelinkMap(List<(IEntry Entry, string RelativePath, string LookupKey)> oldEntrySnapshot, IEntry sourceRootEntry, RelinkerOptionsPackage rop)
        {
            var relinkMap = new ListenableDictionary<IEntry, IEntry>();
            if (oldEntrySnapshot == null || sourceRootEntry == null || rop?.CrossPackageMap == null)
            {
                return relinkMap;
            }

            var sourceEntriesByRelativePath = BuildRelativeEntryPathMap(sourceRootEntry);
            var sourceEntriesByLookupKey = BuildReplacementLookupKeyMap(sourceRootEntry);

            foreach (var snapshot in oldEntrySnapshot)
            {
                IEntry oldEntry = snapshot.Entry;
                IEntry sourceEntry = null;

                if (snapshot.RelativePath != null)
                {
                    sourceEntriesByRelativePath.TryGetValue(snapshot.RelativePath, out sourceEntry);
                }

                if (sourceEntry == null)
                {
                    string lookupKey = snapshot.LookupKey;
                    if (!string.IsNullOrWhiteSpace(lookupKey))
                    {
                        sourceEntriesByLookupKey.TryGetValue(lookupKey, out sourceEntry);
                    }
                }

                if (sourceEntry == null
                    || !rop.CrossPackageMap.TryGetValue(sourceEntry, out IEntry newEntry)
                    || newEntry == null
                    || ReferenceEquals(oldEntry, newEntry))
                {
                    continue;
                }

                relinkMap[oldEntry] = newEntry;
            }

            return relinkMap;
        }

        private void RefreshConversationsAfterStructureChange(int? preferredConversationUIndex = null)
        {
            int? targetConversationUIndex = preferredConversationUIndex ?? SelectedConv?.UIndex;

            LoadConversations();
            FirstParse();

            if (targetConversationUIndex.HasValue)
            {
                var conversation = Conversations.FirstOrDefault(c => c.UIndex == targetConversationUIndex.Value);
                if (conversation != null)
                {
                    Conversations_ListBox.SelectedItem = conversation;
                    return;
                }
            }

            if (Conversations.Count > 0)
            {
                Conversations_ListBox.SelectedIndex = 0;
            }
            else
            {
                UnloadFile();
            }
        }

        private void ImportConversationTopLevelPackage(ConversationExtended sourceConversation, ConversationExtended targetConversation)
        {
            if (sourceConversation?.Export?.FileRef == null || Pcc == null)
            {
                return;
            }

            IEntry sourceEntry = GetTopLevelConversationEntry(sourceConversation);
            IEntry targetEntry = GetTopLevelConversationEntry(targetConversation);
            if (sourceEntry == null)
            {
                return;
            }

            if (sourceEntry.FileRef == Pcc)
            {
                return;
            }

            if (targetEntry == sourceEntry)
            {
                return;
            }

            if (sourceEntry.Game.IsLEGame() != Pcc.Game.IsLEGame() && !App.IsDebug && sourceEntry.Game != MEGame.UDK)
            {
                MessageBox.Show(
                    "Cannot port assets between Original Trilogy (OT) games and Legendary Edition (LE) games in release builds of Legendary Explorer.",
                    "Cannot port asset",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            var portingOption = GetConversationPortingOptions(sourceEntry, targetEntry);
            if (portingOption.PortingOptionChosen == EntryImporter.PortingOption.Cancel)
            {
                return;
            }

            string objectDBPath = AppDirectories.GetObjectDatabasePath(Pcc.Game);
            bool shouldUseDonors = portingOption.PortUsingDonors && sourceEntry.Game != Pcc.Game && sourceEntry.Game != MEGame.UDK;
            ObjectInstanceDB objectDB = null;
            if (shouldUseDonors)
            {
                if (File.Exists(objectDBPath))
                {
                    using FileStream fs = File.OpenRead(objectDBPath);
                    objectDB = ObjectInstanceDB.Deserialize(Pcc.Game, fs);
                }
                else if (MessageBox.Show(
                             "Port With Donors checkbox was selected, but no object database was found! Continue operation without donors?",
                             "No object database",
                             MessageBoxButton.YesNo,
                             MessageBoxImage.Warning,
                             MessageBoxResult.No) is not MessageBoxResult.Yes)
                {
                    return;
                }
            }

            int originalIndex = -1;
            bool hadChanges = false;
            bool hadHeaderChanges = false;
            if (portingOption.PortingOptionChosen != EntryImporter.PortingOption.ReplaceSingular
                && portingOption.PortingOptionChosen != EntryImporter.PortingOption.ReplaceSingularWithRelink
                && Pcc.FindEntry(sourceEntry.InstancedFullPath) != null)
            {
                originalIndex = sourceEntry.indexValue;
                hadChanges = sourceEntry.EntryHasPendingChanges;
                hadHeaderChanges = sourceEntry.HeaderChanged;
                sourceEntry.indexValue = Pcc.GetNextIndexedName(sourceEntry.ObjectName).Number;
            }

            List<EntryStringPair> relinkResults;
            IEntry newEntry;
            try
            {
                using var packageCache = new PackageCache();
                var rop = new RelinkerOptionsPackage
                {
                    IsCrossGame = sourceEntry.Game != Pcc.Game && sourceEntry.Game != MEGame.UDK,
                    Cache = packageCache,
                    TargetGameDonorDB = objectDB,
                    ImportExportDependencies = portingOption.PortingOptionChosen is EntryImporter.PortingOption.CloneAllDependencies
                        or EntryImporter.PortingOption.ReplaceSingularWithRelink,
                    GenerateImportsForGlobalFiles = portingOption.PortGlobalsAsImports,
                    PortImportsMemorySafe = portingOption.PortExportsMemorySafe,
                    PortExportsAsImportsWhenPossible = portingOption.PortExportsAsImportsWhenPossible,
                };

                relinkResults = EntryImporter.ImportAndRelinkEntries(portingOption.PortingOptionChosen, sourceEntry, Pcc,
                    targetEntry, true, rop, out newEntry);
            }
            finally
            {
                if (originalIndex >= 0)
                {
                    sourceEntry.indexValue = originalIndex;
                    sourceEntry.HeaderChanged = hadHeaderChanges;
                    sourceEntry.EntryHasPendingChanges = hadChanges;
                }
            }

            RefreshConversationsAfterStructureChange(GetPreferredConversationSelectionUIndex(newEntry, targetConversation?.UIndex));

            if ((relinkResults?.Count ?? 0) > 0)
            {
                new ListDialog(relinkResults, "Relink report",
                    "The following items reported relinking issues.", this).Show();
            }
        }

        private bool TopLevelEntryHasChildren(IEntry entry)
        {
            return entry != null
                   && (Pcc.Exports.Any(x => x.idxLink == entry.UIndex)
                       || Pcc.Imports.Any(x => x.idxLink == entry.UIndex));
        }

        private ExportEntry CloneTopLevelConversationPackage(ConversationExtended conversation)
        {
            if (GetTopLevelConversationEntry(conversation) is not ExportEntry export)
            {
                return null;
            }

            return TopLevelEntryHasChildren(export)
                ? EntryCloner.CloneTree(export)
                : EntryCloner.CloneEntry(export);
        }

        private sealed record ConversationReplacementCandidate(string FilePath, int UIndex, string TopLevelEntryPath)
        {
            public override string ToString()
            {
                return $"{Path.GetFileName(FilePath)} - #{UIndex} {TopLevelEntryPath}";
            }
        }

        private static List<ConversationReplacementCandidate> GetReplacementConversationCandidates(
            string currentPccFilePath,
            MEGame expectedGame,
            string selectedConversationName,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(currentPccFilePath) || string.IsNullOrWhiteSpace(selectedConversationName))
            {
                return [];
            }

            string currentDirectory = Path.GetDirectoryName(currentPccFilePath);
            if (string.IsNullOrWhiteSpace(currentDirectory) || !Directory.Exists(currentDirectory))
            {
                return [];
            }

            var supportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".pcc",
                ".upk",
                ".u",
                ".sfm"
            };

            var candidates = new List<ConversationReplacementCandidate>();
            foreach (string filePath in Directory.EnumerateFiles(currentDirectory)
                         .Where(path => !path.Equals(currentPccFilePath, StringComparison.OrdinalIgnoreCase)
                                        && supportedExtensions.Contains(Path.GetExtension(path)))
                         .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                    using IMEPackage package = MEPackageHandler.UnsafeLazyLoadForScan(fs, filePath);
                    if (package == null || package.Game != expectedGame)
                    {
                        continue;
                    }

                    foreach (var export in package.Exports.Where(exp => exp.ClassName == "BioConversation"
                                                                         && string.Equals(exp.ObjectName.Instanced, selectedConversationName, StringComparison.OrdinalIgnoreCase)))
                    {
                        IEntry topLevelEntry = GetTopLevelEntry(export);
                        candidates.Add(new ConversationReplacementCandidate(filePath, export.UIndex, topLevelEntry?.InstancedFullPath ?? export.InstancedFullPath));
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    Debug.WriteLine($"Failed to scan package '{filePath}' for replacement conversations: {e.Message}");
                }
            }

            return candidates;
        }

        private ConversationReplacementCandidate PickReplacementConversationCandidate(ConversationExtended conversation, List<ConversationReplacementCandidate> candidates)
        {
            if (conversation?.Export == null || Pcc == null || candidates == null || candidates.Count == 0)
            {
                return null;
            }

            return EntrySelector.GetItem(
                this,
                candidates
                    .OrderBy(candidate => Path.GetFileName(candidate.FilePath), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(candidate => candidate.TopLevelEntryPath, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                "Choose the same-named BioConversation to import.",
                candidates[0],
                searchHelpText: "Search by package file name or top-level path");
        }

        private static HashSet<int> GetReferencedObjectUIndexes(IEntry entry, bool includeStructuralReferences = true)
        {
            var references = new HashSet<int>();
            if (entry?.FileRef == null)
            {
                return references;
            }

            IMEPackage package = entry.FileRef;
            MEGame game = package.Game;

            void AddReference(int uIndex)
            {
                if (uIndex != 0 && uIndex != entry.UIndex && package.IsEntry(uIndex))
                {
                    references.Add(uIndex);
                }
            }

            static void AddPropertyReferences(PropertyCollection props, ExportEntry exp, Action<int> addReference)
            {
                if (props == null)
                {
                    return;
                }

                foreach (Property prop in props)
                {
                    switch (prop)
                    {
                        case ObjectProperty objectProperty:
                            addReference(objectProperty.Value);
                            break;
                        case DelegateProperty delegateProperty:
                            addReference(delegateProperty.Value.ContainingObjectUIndex);
                            break;
                        case StructProperty structProperty:
                            AddPropertyReferences(structProperty.Properties, exp, addReference);
                            break;
                        case ArrayProperty<ObjectProperty> objectArray:
                            foreach (ObjectProperty objectProp in objectArray)
                            {
                                addReference(objectProp.Value);
                            }
                            break;
                        case ArrayProperty<StructProperty> structArray:
                            foreach (StructProperty structProp in structArray)
                            {
                                AddPropertyReferences(structProp.Properties, exp, addReference);
                            }
                            break;
                    }
                }
            }

            switch (entry)
            {
                case ImportEntry:
                    if (includeStructuralReferences)
                    {
                        AddReference(entry.idxLink);
                    }
                    break;
                case ExportEntry exp:
                    try
                    {
                        if (includeStructuralReferences)
                        {
                            AddReference(exp.idxLink);
                            AddReference(exp.idxArchetype);
                            AddReference(exp.idxClass);
                            AddReference(exp.idxSuperClass);
                        }

                        if (exp.HasComponentMap)
                        {
                            foreach ((_, int value) in exp.ComponentMap)
                            {
                                AddReference(value);
                            }
                        }

                        if (includeStructuralReferences && !exp.HasStack && exp.TemplateOwnerClassIdx is >= 0)
                        {
                            AddReference(exp.TemplateOwnerClassIdx);
                        }

                        AddPropertyReferences(exp.GetProperties(), exp, AddReference);

                        if (!exp.IsDefaultObject
                            && exp.ClassName != "AnimSequence"
                            && ObjectBinary.From(exp) is ObjectBinary objBin)
                        {
                            objBin.ForEachUIndex(game, new ReferencedObjectCollector(exp, references));
                        }
                    }
                    catch
                    {
                    }
                    break;
            }

            return references;
        }

        private readonly struct ReferencedObjectCollector(IEntry entry, HashSet<int> references) : IUIndexAction
        {
            public void Invoke(ref int uIndex, string propName)
            {
                if (uIndex != 0 && uIndex != entry.UIndex && entry.FileRef.IsEntry(uIndex))
                {
                    references.Add(uIndex);
                }
            }
        }

        private List<IEntry> GetExternalReferencedEntries(IEntry topLevelEntry)
        {
            if (topLevelEntry?.FileRef == null)
            {
                return [];
            }

            IMEPackage package = topLevelEntry.FileRef;
            HashSet<int> topLevelTreeUIndexes = [topLevelEntry.UIndex, .. topLevelEntry.GetAllDescendants().Select(x => x.UIndex).Where(x => x > 0)];
            HashSet<int> visitedUIndexes = [];
            HashSet<IEntry> externalEntries = [];
            Stack<IEntry> entriesToProcess = new([topLevelEntry, .. topLevelEntry.GetAllDescendants()]);

            while (entriesToProcess.Count > 0)
            {
                IEntry currentEntry = entriesToProcess.Pop();
                if (currentEntry == null || !visitedUIndexes.Add(currentEntry.UIndex))
                {
                    continue;
                }

                foreach (int referencedUIndex in GetReferencedObjectUIndexes(currentEntry, includeStructuralReferences: false))
                {
                    if (!package.TryGetEntry(referencedUIndex, out IEntry referencedEntry)
                        || topLevelTreeUIndexes.Contains(referencedEntry.UIndex)
                        || referencedEntry.IsTrash())
                    {
                        continue;
                    }

                    if (externalEntries.Add(referencedEntry))
                    {
                        entriesToProcess.Push(referencedEntry);
                    }
                }
            }

            return externalEntries
                .OrderBy(entry => entry.InstancedFullPath.Count(c => c == '.'))
                .ThenBy(entry => entry.InstancedFullPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private List<IEntry> GetConversationEntriesToTrash(ConversationExtended conversation, bool includeExternalReferencedPackages = false)
        {
            IEntry topLevelEntry = GetTopLevelConversationEntry(conversation);
            if (topLevelEntry == null)
            {
                return [];
            }

            HashSet<IEntry> itemsToTrash = [];

            void AddEntryAndDescendants(IEntry entry)
            {
                if (entry == null || !ReferenceEquals(entry.FileRef, Pcc))
                {
                    return;
                }

                itemsToTrash.Add(entry);
                foreach (var descendant in entry.GetAllDescendants())
                {
                    itemsToTrash.Add(descendant);
                }
            }

            AddEntryAndDescendants(topLevelEntry);

            if (!includeExternalReferencedPackages)
            {
                return itemsToTrash.ToList();
            }

            foreach (IEntry referencedEntry in GetExternalReferencedEntries(topLevelEntry))
            {
                itemsToTrash.Add(referencedEntry);
            }

            return itemsToTrash.ToList();
        }

        private bool TrashTopLevelConversationPackage(ConversationExtended conversation, bool confirm = true, bool refreshAfter = true, bool includeExternalReferencedPackages = false)
        {
            IEntry topLevelEntry = GetTopLevelConversationEntry(conversation);
            if (topLevelEntry == null)
            {
                return false;
            }

            if (confirm && MessageBox.Show(
                    includeExternalReferencedPackages
                        ? $"Trash top-level package '{topLevelEntry.InstancedFullPath}', all of its children, and all externally referenced packages used by this conversation?"
                        : $"Trash top-level package '{topLevelEntry.InstancedFullPath}' and all of its children?",
                    "Confirm trash",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) is not MessageBoxResult.Yes)
            {
                return false;
            }

            var itemsToTrash = GetConversationEntriesToTrash(conversation, includeExternalReferencedPackages);
            if (itemsToTrash.Count == 0)
            {
                return false;
            }

            EntryPruner.TrashEntries(Pcc, itemsToTrash);
            if (refreshAfter)
            {
                RefreshConversationsAfterStructureChange();
            }

            return true;
        }

        private IEntry CloneTopLevelConversationPackageFromSource(IEntry sourceEntry)
        {
            if (sourceEntry?.FileRef == null || Pcc == null)
            {
                return null;
            }

            if (sourceEntry.Game.IsLEGame() != Pcc.Game.IsLEGame() && !App.IsDebug && sourceEntry.Game != MEGame.UDK)
            {
                MessageBox.Show(
                    "Cannot port assets between Original Trilogy (OT) games and Legendary Edition (LE) games in release builds of Legendary Explorer.",
                    "Cannot port asset",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return null;
            }

            using var packageCache = new PackageCache();
            var rop = new RelinkerOptionsPackage
            {
                IsCrossGame = sourceEntry.Game != Pcc.Game && sourceEntry.Game != MEGame.UDK,
                Cache = packageCache,
                ImportExportDependencies = true,
                GenerateImportsForGlobalFiles = true,
                PortImportsMemorySafe = true,
                PortExportsAsImportsWhenPossible = true,
            };

            var relinkResults = EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, sourceEntry, Pcc,
                null, true, rop, out IEntry newEntry);

            if ((relinkResults?.Count ?? 0) > 0)
            {
                new ListDialog(relinkResults, "Relink report",
                    "The following items reported relinking issues.", this).Show();
            }

            return newEntry;
        }

        private void ReplaceTopLevelConversationPackage(ConversationExtended targetConversation, ConversationReplacementCandidate replacementCandidate)
        {
            if (targetConversation?.Export == null || replacementCandidate == null || Pcc == null)
            {
                return;
            }

            IEntry newEntry = null;
            IEntry targetTopLevelEntry = GetTopLevelConversationEntry(targetConversation);
            var targetReplacementSnapshot = BuildReplacementSnapshot(targetTopLevelEntry);
            try
            {
                using IMEPackage sourcePackage = MEPackageHandler.OpenMEPackage(replacementCandidate.FilePath, forceLoadFromDisk: true);
                if (sourcePackage.GetEntry(replacementCandidate.UIndex) is not ExportEntry sourceConversationExport
                    || sourceConversationExport.ClassName != "BioConversation")
                {
                    MessageBox.Show("The selected replacement conversation could not be loaded.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                IEntry sourceTopLevelEntry = GetTopLevelEntry(sourceConversationExport);
                if (sourceTopLevelEntry == null)
                {
                    return;
                }

                if (targetTopLevelEntry == null)
                {
                    return;
                }

                if (sourceTopLevelEntry.Game.IsLEGame() != Pcc.Game.IsLEGame() && !App.IsDebug && sourceTopLevelEntry.Game != MEGame.UDK)
                {
                    MessageBox.Show(
                        "Cannot port assets between Original Trilogy (OT) games and Legendary Edition (LE) games in release builds of Legendary Explorer.",
                        "Cannot port asset",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                using var packageCache = new PackageCache();
                var relinkOptions = new RelinkerOptionsPackage
                {
                    IsCrossGame = sourceTopLevelEntry.Game != Pcc.Game && sourceTopLevelEntry.Game != MEGame.UDK,
                    Cache = packageCache,
                    ImportExportDependencies = true,
                    GenerateImportsForGlobalFiles = true,
                    PortImportsMemorySafe = true,
                    PortExportsAsImportsWhenPossible = true,
                };

                if (!TrashTopLevelConversationPackage(targetConversation, confirm: false, refreshAfter: false))
                {
                    return;
                }

                EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, sourceTopLevelEntry, Pcc,
                    null, true, relinkOptions, out newEntry);

                var replacementRelinkMap = BuildReplacementRelinkMap(targetReplacementSnapshot, sourceTopLevelEntry, relinkOptions);
                if (replacementRelinkMap.Count > 0)
                {
                    Relinker.RelinkSamePackage(Pcc, replacementRelinkMap);
                }

                if ((relinkOptions.RelinkReport?.Count ?? 0) > 0)
                {
                    new ListDialog(relinkOptions.RelinkReport, "Relink report",
                        "The following items reported relinking issues.", this).Show();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Unable to replace conversation:\n{ex.Message}", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                RefreshConversationsAfterStructureChange(GetPreferredConversationSelectionUIndex(newEntry));
            }
        }

        private void Conversations_ListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not ListBoxItem && source != null)
            {
                source = System.Windows.Media.VisualTreeHelper.GetParent(source);
            }

            if (source is ListBoxItem item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private void PreviewDialogueConversation_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedConv is null)
            {
                return;
            }

            DialogueNodeExtended[] startNodes = SelectedConv.StartingList.Values
                .Distinct()
                .Where(index => index >= 0 && index < SelectedConv.EntryList.Count)
                .Select(index => SelectedConv.EntryList[index])
                .ToArray();
            if (startNodes.Length == 0)
            {
                startNodes = SelectedConv.EntryList.ToArray();
            }
            if (startNodes.Length == 0)
            {
                MessageBox.Show(this, "This BioConversation has no entry nodes to preview.",
                    "Conversation Preview Unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            Dictionary<string, DialogueNodeExtended> choices = startNodes.ToDictionary(
                node => $"E{node.NodeCount}: {(string.IsNullOrWhiteSpace(node.Line) ? $"StrRef {node.LineStrRef}" : node.Line)}",
                node => node,
                StringComparer.Ordinal);
            string selectedChoice = StringSelectorDialog.GetValue(this, "Choose the entry node where playback should begin:",
                "Conversation Preview Start Node", choices.Keys);
            if (string.IsNullOrWhiteSpace(selectedChoice))
            {
                return;
            }

            OpenDialogueConversationPreview(choices[selectedChoice]);
        }

        private void PreviewDialogueConversationFromNode_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedConv is not null && SelectedDialogueNode is not null)
            {
                OpenDialogueConversationPreview(SelectedDialogueNode);
            }
        }

        private void PreviewDialogueConversationFromStart_Click(object sender, RoutedEventArgs e)
        {
            DStart selectedStart = SelectedObjects.OfType<DStart>().FirstOrDefault();
            if (SelectedConv is null || selectedStart is null
                                     || selectedStart.StartNumber < 0
                                     || selectedStart.StartNumber >= SelectedConv.EntryList.Count)
            {
                MessageBox.Show(this, "The selected start node does not link to a valid dialogue entry.",
                    "Conversation Preview Unavailable", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            OpenDialogueConversationPreview(SelectedConv.EntryList[selectedStart.StartNumber]);
        }

        private void OpenDialogueConversationPreview(DialogueNodeExtended startNode)
        {
            if (SelectedConv is null || startNode is null)
            {
                return;
            }

            var options = new DialoguePreviewLevelPicker(Pcc.Game, SelectedConv, startNode, includeCache: true)
            {
                Owner = this,
            };
            if (options.ShowDialog() != true)
            {
                return;
            }

            if (!StageBoneOriginResolver.TrySelectContext(this, Pcc, startNode.InterpData ?? SelectedConv.Export,
                    SelectedConv, out StageConversationContext stageContext, out string stageMessage))
            {
                MessageBox.Show(this, stageMessage, "Conversation Stage Unavailable", MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            List<CurveEditor3D.DialogueNodePreviewActor> actors = BuildDialogueConversationPreviewActors(
                SelectedConv, startNode, stageContext, options.HenchmanAssignments,
                conversationPreview: true);
            ExportEntry previewTrackMove = CurveEditor3D.FindDialoguePreviewTrackMove(startNode.InterpData)
                ?? SelectedConv.EntryList.Concat(SelectedConv.ReplyList)
                    .Select(node => CurveEditor3D.FindDialoguePreviewTrackMove(node.InterpData))
                    .FirstOrDefault(track => track is not null)
                ?? startNode.InterpData
                ?? SelectedConv.Export;

            var preview = new CurveEditor3D();
            preview.ConfigureDialogueConversationPreview(SelectedConv, startNode, actors,
                options.SelectedLevelPaths, stageContext, options.PlayerSelection,
                options.HenchmanAssignments, cachePreset: null, newCacheLabel: null,
                options.SelectedCameraPreset);
            var window = new ExportLoaderHostedWindow(preview, previewTrackMove)
            {
                Title = $"Dialogue Conversation Preview - {SelectedConv.Export.ObjectName.Instanced} - {(startNode.IsReply ? "R" : "E")}{startNode.NodeCount}"
            };
            window.Show();
        }

        private List<CurveEditor3D.DialogueNodePreviewActor> BuildDialogueConversationPreviewActors(
            ConversationExtended conversation,
            DialogueNodeExtended startNode,
            StageConversationContext stageContext,
            IReadOnlyDictionary<string, string> henchmanAssignments,
            bool conversationPreview) => CurveEditor3D.BuildDialoguePreviewActors(conversation, startNode,
            stageContext, henchmanAssignments, conversationPreview).ToList();

        private void Conversations_EditLabel_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null)
            {
                return;
            }

            ConversationExtended conv = Conversations_ListBox.SelectedItem as ConversationExtended ?? SelectedConv;
            if (conv == null || string.IsNullOrWhiteSpace(conv.ConvName))
            {
                return;
            }

            ConversationLabelService.EditConversationLabel(this, Pcc.Game, conv.ConvName);
        }

        private void SelectedConversation_EditLabel_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null || SelectedConv == null || string.IsNullOrWhiteSpace(SelectedConv.ConvName))
            {
                return;
            }

            ConversationLabelService.EditConversationLabel(this, Pcc.Game, SelectedConv.ConvName);
        }

        private void OnConversationLabelsChanged(MEGame changedGame, string conversationName)
        {
            if (isWindowClosing || Pcc == null
                || ConversationSummaryDatabase.GetGameNumber(Pcc.Game) != ConversationSummaryDatabase.GetGameNumber(changedGame))
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (isWindowClosing || Pcc == null)
                {
                    return;
                }

                foreach (ConversationExtended conv in Conversations)
                {
                    if (string.Equals(conv.ConvName, conversationName, StringComparison.OrdinalIgnoreCase))
                    {
                        conv.RefreshConversationLabel();
                    }
                }

                if (SelectedConv != null && string.Equals(SelectedConv.ConvName, conversationName, StringComparison.OrdinalIgnoreCase))
                {
                    SelectedConv.RefreshConversationLabel();
                }
            }, DispatcherPriority.Background);
        }

        private void Conversations_CloneTopLevelPackage_Click(object sender, RoutedEventArgs e)
        {
            if (Conversations_ListBox.SelectedItem is not ConversationExtended conversation)
            {
                return;
            }

            var clonedEntry = CloneTopLevelConversationPackage(conversation);
            if (clonedEntry != null)
            {
                RefreshConversationsAfterStructureChange(GetPreferredConversationSelectionUIndex(clonedEntry));
            }
        }

        private void Conversations_MultiCloneTopLevelPackage_Click(object sender, RoutedEventArgs e)
        {
            if (Conversations_ListBox.SelectedItem is not ConversationExtended conversation)
            {
                return;
            }

            var result = PromptDialog.Prompt(this, "How many times do you want to clone this top-level package?", "Multiple package cloning", "2", true);
            if (!int.TryParse(result, out int count) || count <= 0)
            {
                return;
            }

            ExportEntry lastClone = null;
            for (int i = 0; i < count; i++)
            {
                lastClone = CloneTopLevelConversationPackage(conversation);
            }

            if (lastClone != null)
            {
                RefreshConversationsAfterStructureChange(GetPreferredConversationSelectionUIndex(lastClone));
            }
        }

        private async void Conversations_ReplaceTopLevelPackage_Click(object sender, RoutedEventArgs e)
        {
            if (Conversations_ListBox.SelectedItem is not ConversationExtended conversation || Pcc == null || conversation.Export == null)
            {
                return;
            }

            string currentPccPath = Pcc.FilePath;
            MEGame expectedGame = Pcc.Game;
            string conversationName = conversation.Export.ObjectName.Instanced;
            IMEPackage expectedPcc = Pcc;

            List<ConversationReplacementCandidate> candidates;
            BusyText = $"Scanning folder for '{conversationName}'...";
            IsBusy = true;
            try
            {
                candidates = await Task.Run(() =>
                    GetReplacementConversationCandidates(currentPccPath, expectedGame, conversationName, windowClosedCts.Token),
                    windowClosedCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!isWindowClosing)
                {
                    MessageBox.Show($"Failed to scan folder for replacement conversations:\n{ex.Message}", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }
            finally
            {
                IsBusy = false;
            }

            if (isWindowClosing || !ReferenceEquals(Pcc, expectedPcc))
            {
                return;
            }

            if (candidates.Count == 0)
            {
                MessageBox.Show($"No same-named BioConversation named '{conversationName}' was found in another file in this folder.", "Dialogue Editor");
                return;
            }

            ConversationReplacementCandidate replacementCandidate = PickReplacementConversationCandidate(conversation, candidates);

            if (replacementCandidate == null)
            {
                return;
            }

            IEntry topLevelEntry = GetTopLevelConversationEntry(conversation);
            if (topLevelEntry == null)
            {
                return;
            }

            if (MessageBox.Show(
                    $"Replace top-level package '{topLevelEntry.InstancedFullPath}' with '{replacementCandidate.TopLevelEntryPath}' from '{Path.GetFileName(replacementCandidate.FilePath)}'?",
                    "Confirm replacement",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) is not MessageBoxResult.Yes)
            {
                return;
            }

            ReplaceTopLevelConversationPackage(conversation, replacementCandidate);
        }

        private void Conversations_TrashTopLevelPackage_Click(object sender, RoutedEventArgs e)
        {
            if (Conversations_ListBox.SelectedItem is not ConversationExtended conversation)
            {
                return;
            }

            TrashTopLevelConversationPackage(conversation);
        }

        void IDropTarget.DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.Data is ConversationExtended sourceConversation)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Highlight;
                dropInfo.Effects = sourceConversation.Export?.FileRef != null && sourceConversation.Export.FileRef != Pcc
                    ? DragDropEffects.Copy
                    : DragDropEffects.None;
                return;
            }

            if (dropInfo.TargetItem is TreeViewEntry targetItem && dropInfo.Data is TreeViewEntry { Parent: not null } sourceItem)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Highlight;
                bool isSamePackageDrop = sourceItem.Entry?.FileRef == Pcc;
                bool isShiftHeld = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
                if (isSamePackageDrop && isShiftHeld)
                {
                    dropInfo.Effects = IsEntryDescendantOrSame(targetItem.Entry, sourceItem.Entry)
                        ? DragDropEffects.None
                        : DragDropEffects.Move;
                }
                else
                {
                    dropInfo.Effects = DragDropEffects.Copy;
                }
            }
        }

        void IDropTarget.Drop(IDropInfo dropInfo)
        {
            if (dropInfo.Data is ConversationExtended sourceConversation)
            {
                ImportConversationTopLevelPackage(sourceConversation, dropInfo.TargetItem as ConversationExtended);
                return;
            }

            if (dropInfo.TargetItem is not TreeViewEntry targetItem || dropInfo.Data is not TreeViewEntry { Parent: not null } sourceItem)
            {
                return;
            }

            IEntry sourceEntry = sourceItem.Entry;
            IEntry targetEntry = targetItem.Entry;
            if (sourceItem == targetItem || sourceEntry == null || targetEntry == null)
            {
                return;
            }

            bool isShiftHeld = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
            bool isSamePackageDrop = sourceEntry.FileRef == targetEntry.FileRef;
            if (isSamePackageDrop && !isShiftHeld)
            {
                return;
            }

            if (isSamePackageDrop && isShiftHeld)
            {
                if (IsEntryDescendantOrSame(targetEntry, sourceEntry))
                {
                    return;
                }

                var oldParent = sourceEntry.Parent as ExportEntry;
                sourceEntry.idxLink = targetEntry.UIndex;
                if (oldParent != sourceEntry.Parent)
                {
                    MatineeHelper.RemoveFromParentInterpList(sourceEntry, oldParent);
                    if (ShouldAddToInterpList(sourceEntry))
                    {
                        AddToInterpList(sourceEntry);
                    }
                }

                RefreshInterpDataTreePreserveState(sourceEntry.UIndex);
                return;
            }

            if (targetEntry.Game.IsLEGame() != sourceEntry.Game.IsLEGame() && !App.IsDebug && sourceEntry.Game != MEGame.UDK)
            {
                MessageBox.Show(
                    "Cannot port assets between Original Trilogy (OT) games and Legendary Edition (LE) games in release builds of Legendary Explorer.",
                    "Cannot port asset",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            var treeMergeDialog = new TreeMergeDialog(sourceEntry, targetEntry, Pcc.Game);
            if (treeMergeDialog.Owner == null)
            {
                treeMergeDialog.Owner = this;
            }

            treeMergeDialog.ShowDialog();
            var portingOption = treeMergeDialog.PortingOption;
            portingOption.PortUsingDonors = treeMergeDialog.PortUsingDonors;
            portingOption.PortGlobalsAsImports = treeMergeDialog.PortGlobalsAsImports;
            portingOption.PortExportsAsImportsWhenPossible = treeMergeDialog.PortExportsAsImportsWhenPossible;
            portingOption.PortExportsMemorySafe = treeMergeDialog.PortExportsMemorySafe;
            if (portingOption.PortingOptionChosen == EntryImporter.PortingOption.Cancel)
            {
                return;
            }

            IEntry targetLinkEntry = targetEntry;

            string objectDBPath = AppDirectories.GetObjectDatabasePath(targetEntry.Game);
            bool shouldUseDonors = portingOption.PortUsingDonors && sourceEntry.Game != targetEntry.Game && sourceEntry.Game != MEGame.UDK;
            ObjectInstanceDB objectDB = null;
            if (shouldUseDonors)
            {
                if (File.Exists(objectDBPath))
                {
                    using FileStream fs = File.OpenRead(objectDBPath);
                    objectDB = ObjectInstanceDB.Deserialize(targetEntry.Game, fs);
                }
                else if (MessageBox.Show(
                             "Port With Donors checkbox was selected, but no object database was found! Continue operation without donors?",
                             "No object database",
                             MessageBoxButton.YesNo,
                             MessageBoxImage.Warning,
                             MessageBoxResult.No) is not MessageBoxResult.Yes)
                {
                    return;
                }
            }

            int originalIndex = -1;
            bool hadChanges = false;
            bool hadHeaderChanges = false;
            if (portingOption.PortingOptionChosen != EntryImporter.PortingOption.ReplaceSingular
                && portingOption.PortingOptionChosen != EntryImporter.PortingOption.ReplaceSingularWithRelink
                && targetEntry.FileRef.FindEntry(sourceEntry.InstancedFullPath) != null)
            {
                originalIndex = sourceEntry.indexValue;
                hadChanges = sourceEntry.EntryHasPendingChanges;
                hadHeaderChanges = sourceEntry.HeaderChanged;
                sourceEntry.indexValue = targetEntry.FileRef.GetNextIndexedName(sourceEntry.ObjectName).Number;
            }

            List<EntryStringPair> relinkResults;
            IEntry newEntry;
            try
            {
                using var packageCache = new PackageCache();
                var rop = new RelinkerOptionsPackage
                {
                    IsCrossGame = sourceEntry.Game != targetEntry.Game && sourceEntry.Game != MEGame.UDK,
                    Cache = packageCache,
                    TargetGameDonorDB = objectDB,
                    ImportExportDependencies = portingOption.PortingOptionChosen is EntryImporter.PortingOption.CloneAllDependencies
                        or EntryImporter.PortingOption.ReplaceSingularWithRelink,
                    GenerateImportsForGlobalFiles = portingOption.PortGlobalsAsImports,
                    PortImportsMemorySafe = portingOption.PortExportsMemorySafe,
                    PortExportsAsImportsWhenPossible = portingOption.PortExportsAsImportsWhenPossible,
                };

                relinkResults = EntryImporter.ImportAndRelinkEntries(portingOption.PortingOptionChosen, sourceEntry, Pcc,
                    targetLinkEntry, true, rop, out newEntry);
            }
            finally
            {
                if (originalIndex >= 0)
                {
                    sourceEntry.indexValue = originalIndex;
                    sourceEntry.HeaderChanged = hadHeaderChanges;
                    sourceEntry.EntryHasPendingChanges = hadChanges;
                }
            }

            if (portingOption.PortingOptionChosen is not EntryImporter.PortingOption.ReplaceSingular
                and not EntryImporter.PortingOption.ReplaceSingularWithRelink
                && newEntry != null
                && ShouldAddToInterpList(newEntry))
            {
                AddToInterpList(newEntry);
            }

            RefreshInterpDataTreePreserveState(newEntry?.UIndex ?? targetEntry.UIndex);

            if ((relinkResults?.Count ?? 0) > 0)
            {
                new ListDialog(relinkResults, "Relink report",
                    "The following items reported relinking issues.", this).Show();
            }
        }

        private void InterpDataTree_OpenInPackageEditor_Click(object sender, RoutedEventArgs e)
        {
            if (GetSelectedInterpDataTreeExport() is ExportEntry export)
            {
                OpenPackageEditorForInterpDataExport(export);
            }
        }

        private void InterpDataTree_OpenInSequenceEditor_Click(object sender, RoutedEventArgs e)
        {
            if (GetSelectedInterpDataTreeExport() is ExportEntry export)
            {
                OpenInToolkit("SequenceEditor", export.UIndex, Path.GetFileName(export.FileRef.FilePath));
            }
        }

        private void InterpDataTree_OpenInInterpEditor_Click(object sender, RoutedEventArgs e)
        {
            if (GetSelectedInterpDataTreeExport() is ExportEntry export)
            {
                OpenInInterpViewer_Clicked(export);
            }
        }

        private void InterpDataTree_CopyUIndex_Click(object sender, RoutedEventArgs e)
        {
            if (GetSelectedInterpDataTreeExport() is ExportEntry export)
            {
                Clipboard.SetText(export.UIndex.ToString());
            }
        }

        private void InterpDataTree_ShiftRowInterpTrackMove_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry export } node }
                && node.CanShiftInterpTrackMove
                && PackageEditorExperimentsM.PromptAndShiftInterpTrackMove(export, this))
            {
                RefreshInterpDataTreePreserveState(export.UIndex);
            }

            e.Handled = true;
        }

        private void InterpDataTree_PackageEditorAction_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string actionName })
            {
                return;
            }

            if ((_interpDataContextExport ?? GetSelectedInterpDataTreeExport()) is not ExportEntry export)
            {
                return;
            }

            _interpDataContextExport = null;
            ExecuteInterpDataTreeAction(actionName, export);
        }

        private void ExecuteInterpDataTreeAction(string actionName, ExportEntry export)
        {
            switch (actionName)
            {
                case "ViewReferenceGraph":
                {
                    var referenceViewer = new ObjectReferenceViewerWindow(export, null);
                    ShowWindowAtFront(referenceViewer);
                    break;
                }
                case "AddInterpTrack":
                    if (!export.IsA("InterpGroup"))
                    {
                        MessageBox.Show(this, "Select an InterpGroup to add a track.");
                        return;
                    }

                    if (ClassPickerDlg.GetClass(this, MatineeHelper.GetInterpTracks(export.Game), "Choose Track to Add", "Add") is ClassInfo info)
                    {
                        ExportEntry trackExport = MatineeHelper.AddNewTrackToGroup(export, info.ClassName);
                        MatineeHelper.AddDefaultPropertiesToTrack(trackExport);
                        RefreshInterpDataTreePreserveState(trackExport.UIndex);
                    }
                    break;
                case "ShiftInterpTrackMovesInInterpData":
                    if (export.ClassName == "InterpData")
                    {
                        var dialog = new ShiftInterpTrackDialog();
                        if (dialog.ShowDialog() == true)
                        {
                            var interpTrackMoves = export.FileRef.Exports.Where(x => x.ClassName == "InterpTrackMove" && x.IsDescendantOf(export));
                            foreach (var trackMove in interpTrackMoves)
                            {
                                if (!dialog.Parameters.IncludeAnchorObjectMoves)
                                {
                                    var moveFrame = trackMove.GetProperty<EnumProperty>("MoveFrame");
                                    if (moveFrame != null && moveFrame.Value == "IMF_AnchorObject")
                                    {
                                        continue;
                                    }
                                }

                                PackageEditorExperimentsM.ShiftInterpTrackMove(trackMove, dialog.Parameters);
                            }

                            RefreshInterpDataTreePreserveState(export.UIndex);
                        }
                    }
                    break;
                case "ShiftSelectedInterpTrackMove":
                    if (PackageEditorExperimentsM.PromptAndShiftInterpTrackMove(export, this))
                    {
                        RefreshInterpDataTreePreserveState(export.UIndex);
                    }
                    break;
                case "GenerateCameraPresets":
                    var actorAnchorContext = SelectedConv is not null && SelectedDialogueNode is not null
                        ? new CameraActorAnchorContext(SelectedConv, SelectedDialogueNode,
                            SelectedSpeakerList.Select(speaker => speaker.SpeakerName).ToArray())
                        : null;
                    bool cameraPresetApplied = export.ClassName switch
                    {
                        "InterpTrackMove" => CameraPresetDialog.GenerateForTrack(this, export, actorAnchorContext: actorAnchorContext),
                        "InterpTrackDirector" => CameraPresetDialog.GenerateForDirector(this, export, actorAnchorContext: actorAnchorContext),
                        _ => false
                    };
                    if (cameraPresetApplied)
                    {
                        RefreshInterpDataTreePreserveState(export.UIndex);
                    }
                    break;
                case "OpenGestureAnimationImporter":
                    if (export.ClassName is "BioEvtSysTrackGesture" or "SFXModule_Gestures" or "SFXSkeletalMeshActor")
                    {
                        var dialog = new GestureAnimationImporterDialog(export, this);
                        dialog.ShowDialog();
                    }
                    break;
                case "FindReferences":
                {
                    IMEPackage expectedPcc = Pcc;
                    BusyText = "Finding references...";
                    IsBusy = true;
                    Task.Run(() => export.GetEntriesThatReferenceThisOne()).ContinueWithOnUIThread(prevTask =>
                    {
                        IsBusy = false;
                        if (isWindowClosing || !ReferenceEquals(Pcc, expectedPcc))
                        {
                            return;
                        }
                        if (prevTask.IsFaulted)
                        {
                            MessageBox.Show(this, $"Failed to find references: {prevTask.Exception?.GetBaseException().Message}",
                                "Find References", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }

                        var dlg = new ListDialog(
                            prevTask.Result.SelectMany(kvp => kvp.Value.Select(refName =>
                                new EntryStringPair(kvp.Key, $"#{kvp.Key.UIndex} {kvp.Key.ObjectName.Instanced}: {refName}"))).ToList(),
                            $"{prevTask.Result.Count} Objects that reference #{export.UIndex} {export.InstancedFullPath}",
                            "There may be additional references to this object in the unparsed binary of some objects",
                            this);
                        dlg.Show();
                    });
                    break;
                }
                case "Reindex":
                    if (export.FullPath.StartsWith(UnrealPackageFile.TrashPackageName))
                    {
                        MessageBox.Show("Cannot reindex exports that are part of trash package.");
                        return;
                    }

                    string prefixToReindex = export.ParentInstancedFullPath;
                    string objectName = export.ObjectName.Name;
                    if (MessageBox.Show(
                            $"Confirm reindexing of all exports named {objectName} within:\n{(string.IsNullOrEmpty(prefixToReindex) ? "Package file root" : prefixToReindex)}",
                            "Confirm Reindexing", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    {
                        int index = 1;
                        foreach (ExportEntry e in export.FileRef.Exports)
                        {
                            if (objectName == e.ObjectName.Name && e.ParentInstancedFullPath == prefixToReindex && !e.IsClass)
                            {
                                e.indexValue = index++;
                            }
                        }
                        RefreshInterpDataTreePreserveState(export.UIndex);
                    }
                    break;
                case "ExtractToFile":
                    SharedPackageTools.ExtractEntryToNewPackage(export, x => IsBusy = x, x => BusyText = x, null, this);
                    break;
                case "Clone":
                {
                    var newEntry = EntryCloner.CloneEntry(export);
                    if (ShouldAddToInterpList(export))
                    {
                        AddToInterpList(newEntry);
                    }
                    RefreshInterpDataTreePreserveState(newEntry?.UIndex);
                    break;
                }
                case "CloneTree":
                {
                    var newTreeRoot = EntryCloner.CloneTree(export);
                    if (ShouldAddToInterpList(export))
                    {
                        AddToInterpList(newTreeRoot);
                    }
                    RefreshInterpDataTreePreserveState(newTreeRoot?.UIndex);
                    break;
                }
                case "MultiClone":
                {
                    var result = PromptDialog.Prompt(this, "How many times do you want to clone this entry?", "Multiple entry cloning", "2", true);
                    if (int.TryParse(result, out var count) && count > 0)
                    {
                        int lastUIndex = export.UIndex;
                        bool addToInterpList = ShouldAddToInterpList(export);
                        for (int i = 0; i < count; i++)
                        {
                            var newEntry = EntryCloner.CloneEntry(export);
                            if (addToInterpList)
                            {
                                AddToInterpList(newEntry);
                            }
                            lastUIndex = newEntry.UIndex;
                        }
                        RefreshInterpDataTreePreserveState(lastUIndex);
                    }
                    break;
                }
                case "MultiCloneTree":
                {
                    var result = PromptDialog.Prompt(this, "How many times do you want to clone this tree?", "Multiple tree cloning", "2", true);
                    if (int.TryParse(result, out var count) && count > 0)
                    {
                        int lastUIndex = export.UIndex;
                        bool addToInterpList = ShouldAddToInterpList(export);
                        for (int i = 0; i < count; i++)
                        {
                            var newTreeRoot = EntryCloner.CloneTree(export);
                            if (addToInterpList)
                            {
                                AddToInterpList(newTreeRoot);
                            }
                            lastUIndex = newTreeRoot.UIndex;
                        }
                        RefreshInterpDataTreePreserveState(lastUIndex);
                    }
                    break;
                }
                case "RestoreExport":
                {
                    IMEPackage expectedPcc = Pcc;
                    BusyText = "Searching for unmodified package candidates...";
                    IsBusy = true;
                    Task.Run(() => SharedPackageTools.GetUnmoddedCandidatesForPackage(this)).ContinueWithOnUIThread(foundCandidates =>
                    {
                        IsBusy = false;
                        if (foundCandidates.IsFaulted)
                        {
                            if (!isWindowClosing)
                            {
                                MessageBox.Show(this, $"Failed to search for unmodded candidates: {foundCandidates.Exception?.GetBaseException().Message}",
                                    "Restore Export", MessageBoxButton.OK, MessageBoxImage.Error);
                            }
                            return;
                        }

                        var candidates = foundCandidates.Result;
                        try
                        {
                            if (isWindowClosing || !ReferenceEquals(Pcc, expectedPcc) || !ReferenceEquals(export.FileRef, Pcc))
                            {
                                return;
                            }

                            if (!candidates.Any())
                            {
                                MessageBox.Show(this, "Cannot find any candidates for this file!");
                                return;
                            }

                            var choices = candidates.DiskFiles.ToList();
                            choices.AddRange(candidates.SFARPackageStreams.Select(x => x.Key));
                            var choice = InputComboBoxDialog.GetValue(this, "Choose file to compare to:", "Unmodified file comparison", choices, choices.Last());
                            if (string.IsNullOrEmpty(choice))
                            {
                                return;
                            }

                            using IMEPackage restorePackage = candidates.SFARPackageStreams.TryGetValue(choice, out var sfarStream)
                                ? MEPackageHandler.OpenMEPackageFromStream(sfarStream)
                                : MEPackageHandler.OpenMEPackage(choice, forceLoadFromDisk: true);

                            if (!restorePackage.TryGetUExport(export.UIndex, out ExportEntry sourceExport))
                            {
                                MessageBox.Show(this, $"Export #{export.UIndex} does not exist in the selected unmodified package.",
                                    "Restore Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }

                            if (sourceExport.ClassName != export.ClassName)
                            {
                                MessageBox.Show(this,
                                    $"Export #{export.UIndex} class mismatch: expected '{export.ClassName}' but found '{sourceExport.ClassName}'.",
                                    "Restore Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }

                            export.Data = sourceExport.Data;
                            RefreshInterpDataTreePreserveState(export.UIndex);
                        }
                        catch (Exception ex)
                        {
                            if (!isWindowClosing)
                            {
                                MessageBox.Show(this, $"Failed to restore export: {ex.Message}",
                                    "Restore Export", MessageBoxButton.OK, MessageBoxImage.Error);
                            }
                        }
                        finally
                        {
                            if (candidates?.SFARPackageStreams != null)
                            {
                                foreach (var sfarStream in candidates.SFARPackageStreams.Values)
                                {
                                    sfarStream?.Dispose();
                                }
                            }
                        }
                    });
                    break;
                }
                case "Trash":
                {
                    TreeViewEntry targetNode = InterpDataTreeNodes
                        .SelectMany(root => root.FlattenTree())
                        .FirstOrDefault(node => ReferenceEquals(node.Entry, export))
                        ?? InterpDataTreeView?.SelectedItem as TreeViewEntry;
                    if (targetNode != null)
                    {
                        int fallbackUIndex = targetNode.Parent?.UIndex ?? export.UIndex;
                        if (targetNode.Parent?.Entry is ExportEntry parentExport && targetNode.Entry != null)
                        {
                            MatineeHelper.RemoveFromParentInterpList(targetNode.Entry, parentExport);
                        }
                        bool trashingRootInterpData = SelectedDialogueNode != null && ReferenceEquals(targetNode.Entry, SelectedDialogueNode.InterpData);
                        var itemsToTrash = targetNode.FlattenTree().Select(tv => tv.Entry).Where(x => x is not null).ToList();
                        EntryPruner.TrashEntries(export.FileRef, itemsToTrash);
                        if (trashingRootInterpData)
                        {
                            SelectedDialogueNode.InterpData = null;
                            ClearInterpDataTree();
                        }
                        else
                        {
                            RefreshInterpDataTreePreserveState(fallbackUIndex);
                        }
                    }
                    break;
                }
                case "SetIndicesInTreeToZero":
                    if (InterpDataTreeView?.SelectedItem is TreeViewEntry selectedForZero)
                    {
                        foreach (var entry in selectedForZero.FlattenTree().Select(tv => tv.Entry).Where(x => x is not null))
                        {
                            entry.indexValue = 0;
                        }
                        RefreshInterpDataTreePreserveState(selectedForZero.UIndex);
                    }
                    break;
                case "ExportAllData":
                case "ExportBinaryData":
                {
                    bool binaryOnly = actionName == "ExportBinaryData";
                    var d = new SaveFileDialog { Filter = "*.bin|*.bin", FileName = export.ObjectName.Instanced + ".bin" };
                    if (DirectoryMemory.ShowDialog(d) == true)
                    {
                        File.WriteAllBytes(d.FileName, binaryOnly ? export.GetBinaryData() : export.Data);
                        MessageBox.Show("Done.");
                    }
                    break;
                }
                case "ImportAllData":
                case "ImportBinaryData":
                {
                    bool binaryOnly = actionName == "ImportBinaryData";
                    var d = new OpenFileDialog { Filter = "*.bin|*.bin", FileName = export.ObjectName.Instanced + ".bin", CustomPlaces = AppDirectories.GameCustomPlaces };
                    if (DirectoryMemory.ShowDialog(d) == true)
                    {
                        byte[] data = File.ReadAllBytes(d.FileName);
                        if (binaryOnly)
                        {
                            export.WriteBinary(data);
                        }
                        else
                        {
                            export.Data = data;
                        }
                        MessageBox.Show("Done.");
                        RefreshInterpDataTreePreserveState(export.UIndex);
                    }
                    break;
                }
                case "GenerateExportMd5":
                {
                    var hash = MD5.HashData(export.Data);
                    var result = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++)
                    {
                        result.Append(hash[i].ToString("x2"));
                    }
                    Clipboard.SetText(result.ToString());
                    break;
                }
                case "ExportEmbeddedFile":
                case "ImportEmbeddedFile":
                    MessageBox.Show(this, "Embedded file import/export is not available directly in Dialogue Editor for this context.");
                    break;
            }
        }

        private bool ShouldAddToInterpList(IEntry originalEntry)
        {
            if (originalEntry.Parent is not ExportEntry parentExport)
            {
                return false;
            }

            if (parentExport.IsA("InterpGroup"))
            {
                return MessageBox.Show(this,
                    "The cloned object is under an InterpGroup. Would you like to add it to the InterpTracks list?",
                    "Add to InterpTracks",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes;
            }

            if (parentExport.IsA("InterpData"))
            {
                return MessageBox.Show(this,
                    "The cloned object is under an InterpData. Would you like to add it to the InterpGroups list?",
                    "Add to InterpGroups",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes;
            }

            return false;
        }

        private static void AddToInterpList(IEntry newEntry)
        {
            MatineeHelper.AddToParentInterpList(newEntry);
        }

        private void OpenPackageEditorForInterpDataExport(ExportEntry export, string packageEditorAction = null)
        {
            var packageEditor = new PackageEditorWindow(false)
            {
                Owner = this
            };

            packageEditor.Show();
            packageEditor.LoadFile(export.FileRef.FilePath, export.UIndex);

            if (string.IsNullOrWhiteSpace(packageEditorAction))
            {
                return;
            }

            packageEditor.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (packageEditor.Pcc?.GetEntry(export.UIndex) is IEntry selectedEntry && packageEditor.NavigateToEntryCommand?.CanExecute(selectedEntry) == true)
                {
                    packageEditor.NavigateToEntryCommand.Execute(selectedEntry);
                }

                ICommand actionCommand = packageEditorAction switch
                {
                    "ViewReferenceGraph" => packageEditor.ViewReferenceGraphCommand,
                    "AddInterpTrack" => packageEditor.AddInterpTrackCommand,
                    "ShiftInterpTrackMovesInInterpData" => packageEditor.ShiftInterpTrackMovesInInterpDataCommand,
                    "FindReferences" => packageEditor.FindReferencesCommand,
                    "Reindex" => packageEditor.ReindexCommand,
                    "ExtractToFile" => packageEditor.ExtractToPackageCommand,
                    "Clone" => packageEditor.CloneCommand,
                    "CloneTree" => packageEditor.CloneTreeCommand,
                    "MultiClone" => packageEditor.MultiCloneCommand,
                    "MultiCloneTree" => packageEditor.MultiCloneTreeCommand,
                    "RestoreExport" => packageEditor.RestoreExportCommand,
                    "Trash" => packageEditor.TrashCommand,
                    "SetIndicesInTreeToZero" => packageEditor.SetIndicesInTreeToZeroCommand,
                    "ExportEmbeddedFile" => packageEditor.ExportEmbeddedFileCommand,
                    "ExportAllData" => packageEditor.ExportAllDataCommand,
                    "ExportBinaryData" => packageEditor.ExportBinaryDataCommand,
                    "ImportEmbeddedFile" => packageEditor.ImportEmbeddedFileCommand,
                    "ImportAllData" => packageEditor.ImportAllDataCommand,
                    "ImportBinaryData" => packageEditor.ImportBinaryDataCommand,
                    "GenerateExportMd5" => packageEditor.CalculateExportMD5Command,
                    _ => null
                };

                if (actionCommand?.CanExecute(null) == true)
                {
                    actionCommand.Execute(null);
                }
            }), DispatcherPriority.ApplicationIdle);
        }

        #endregion CreateGraph  

        #region UIHandling-items
        /// <summary>
        /// Sets UI to 0 = Convo (default), 1=Speakers, 2=Node.
        /// </summary>
        private void SetUIMode(int mode, bool force = false)
        {
            if (mode == CurrentUIMode && !force)
            {
                return;
            }
            CurrentUIMode = mode;

            StageDirections_Tab.Visibility = Pcc?.Game.IsGame3() == true ? Visibility.Visible : Visibility.Collapsed;

            Node_Panel.Visibility = Visibility.Collapsed;
            switch (CurrentUIMode)
            {
                case 1:
                    SelectBottomViewportTab("Speaker Details", ConversationDetailsTab);
                    break;
                case 2:
                    Node_Panel.Visibility = Visibility.Visible;
                    break;
                case 3:
                    BottomViewportTabControl.SelectedItem = StartingNodesTab;
                    break;
                default:
                    SelectBottomViewportTab("Speaker Details", ConversationDetailsTab);
                    break;

            }
        }
        private void ListBox_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBox box)
            {
                switch (box.Name)
                {
                    case "Speakers_ListBox":
                        SetUIMode(1, true);
                        break;
                    default:
                        SetUIMode(0, true);
                        break;
                }
            }
        }

        private void ConversationList_SelectedItemChanged(object sender, SelectionChangedEventArgs e)
        {
            EndInlineLineStrRefEdit(false);
            EndInlinePlotFieldEdit(false);

            if (AutoSaveView_MenuItem.IsChecked)
            {
                saveView();
            }

            CacheCurrentConversationGraphState();

            bool shouldPanGraph = true;

            if (Conversations_ListBox.SelectedIndex < 0)
            {
                speakerNodeFilterSpeakerId = null;
                SelectedConv = null;
                SelectedDialogueNode = null;
                MirrorDialogueNode = null;
                SelectedSpeakerList.ClearEx();
                RebuildSpeakerNodeFilterMenu();
                Properties_InterpreterWPF.UnloadExport();
                SoundpanelWPF_F.UnloadExport();
                SoundpanelWPF_M.UnloadExport();
                FaceFXAnimSetEditorControl_F.UnloadExport();
                FaceFXAnimSetEditorControl_M.UnloadExport();
                ClearInterpDataTree();
                ClearInlineLinkEditor();
            }
            else
            {
                speakerNodeFilterSpeakerId = null;
                SelectedDialogueNode = null; //Before convos change make sure no properties fire.
                MirrorDialogueNode = null;
                graphEditor.Enabled = false;
                graphEditor.UseWaitCursor = true;
                var nconv = Conversations[Conversations_ListBox.SelectedIndex];
                SelectedConv = new ConversationExtended(nconv);
                ApplyOwnerFriendlyName(SelectedConv);

                CurrentLoadedExport = SelectedConv.Export;
                SetupConvJSON(CurrentLoadedExport);
                if (Pcc.Game.IsGame1())
                {
                    LevelHeader.Text = "Audio/Matinee File:";
                    LevelHeader.ToolTip = "File that contains the audio and cutscene data for the conversation";
                    Level_Textbox.ToolTip = "File that contains the audio and cutscene data for the conversation";
                    OpenLevelPackEd_Button.ToolTip = "Open Audio/Matinee File in Package Editor";
                    OpenLevelSeqEd_Button.ToolTip = "Open Audio/Matinee File in Sequence Editor";
                }
                else
                {
                    LevelHeader.Text = "Level:";
                    LevelHeader.ToolTip = "File with the level and sequence that uses the conversation.";
                    Level_Textbox.ToolTip = "File with the level and sequence that uses the conversation.";
                    OpenLevelPackEd_Button.ToolTip = "Open level in Package Editor";
                    OpenLevelSeqEd_Button.ToolTip = "Open level in Sequence Editor";
                }

                GenerateSpeakerList();
                if (TryRestoreConversationGraphFromCache())
                {
                    Properties_InterpreterWPF.LoadExport(CurrentLoadedExport);
                    shouldPanGraph = false;
                }
                else
                {
                    RefreshView();
                }

                Start_ListBoxUpdate();

            }
            if (shouldPanGraph)
            {
                graphEditor_PanTo();
            }
        }
        private void Convo_NSFFX_DropDownClosed(object sender, EventArgs e)
        {
            if (SelectedConv == null || Pcc == null || FFXAnimsets.Count < 1
                || Conversations_ListBox.SelectedIndex < 0 || Conversations_ListBox.SelectedIndex >= Conversations.Count
                || ComboBox_Conv_NSFFX.SelectedIndex < 0 || ComboBox_Conv_NSFFX.SelectedIndex >= FFXAnimsets.Count)
                return;

            string propName = Pcc.Game.IsGame1() ? "m_pConvFaceFXSet" : "m_pNonSpeakerFaceFXSet";
            IEntry selectedAnimset = FFXAnimsets[ComboBox_Conv_NSFFX.SelectedIndex];
            int currentValue = SelectedConv.BioConvo.GetProp<ObjectProperty>(propName)?.Value ?? 0;
            if (currentValue != selectedAnimset.UIndex)
            {
                SelectedConv.NonSpkrFFX = selectedAnimset;
                Conversations[Conversations_ListBox.SelectedIndex].NonSpkrFFX = selectedAnimset;
                SelectedConv.BioConvo.AddOrReplaceProp(new ObjectProperty(selectedAnimset, propName));
                PushConvoToFile(SelectedConv);
            }
        }
        private void SetupConvJSON(ExportEntry export)
        {
            string objectName = Regex.Replace(export.ObjectName.Name, @"[<>:""/\\|?*]", "");
            string viewsPath = ME3ViewsPath;
            switch (Pcc.Game)
            {
                case MEGame.ME2:
                    viewsPath = ME2ViewsPath;
                    break;
                case MEGame.ME1:
                    viewsPath = ME1ViewsPath;
                    break;
                case MEGame.LE2:
                    viewsPath = ME2ViewsPath;
                    break;
                case MEGame.LE1:
                    viewsPath = ME1ViewsPath;
                    break;
            }

            JSONpath = Path.Combine(viewsPath, $"{CurrentFile}.#{export.UIndex - 1}{objectName}.JSON");
        }

        private void Speakers_ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!SelectedSpeakerList.IsEmpty())
            {
                if (Speakers_ListBox.SelectedIndex >= 0)
                {
                    if (SelectedSpeaker.SpeakerID >= 0 && SelectedSpeaker.StrRefID <= 0)
                    {
                        int lookedUpStrRef = LookupTagRef(SelectedSpeaker.SpeakerName, Pcc?.Game ?? MEGame.Unknown);
                        SelectedSpeaker.StrRefID = lookedUpStrRef;
                        SelectedSpeaker.FriendlyName = GlobalFindStrRefbyID(SelectedSpeaker.StrRefID, Pcc);
                    }

                    TextBox_Speaker_Name.IsEnabled = SelectedSpeaker.SpeakerID >= 0;
                }
                else
                {
                    SelectedSpeaker = SelectedSpeakerList[0];
                }

                ApplySpeakerNodeHighlighting();
                graphEditor?.Refresh();
            }
        }

        private void Speakers_ListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not ListBoxItem && source != null)
            {
                source = source is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            if (source is ListBoxItem item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private bool SelectSpeaker(SpeakerExtended speaker)
        {
            if (speaker == null || SelectedConv == null)
            {
                return false;
            }

            int index = SelectedSpeakerList.IndexOf(speaker);
            if (index < 0)
            {
                return false;
            }

            SelectedSpeaker = speaker;
            if (Speakers_ListBox != null && Speakers_ListBox.SelectedIndex != index)
            {
                Speakers_ListBox.SelectedIndex = index;
            }

            return true;
        }

        private bool CanModifySpeakerRow(object param)
        {
            return SelectedConv != null && param is SpeakerExtended speaker && speaker.SpeakerID >= 0;
        }

        private bool CanExtractSpeakerRowAudio(object param)
        {
            return SelectedConv != null && param is SpeakerExtended speaker && speaker.SpeakerID >= -2;
        }

        private void InlineRenameSpeaker(object param)
        {
            if (param is not SpeakerExtended speaker || speaker.SpeakerID < 0 || !SelectSpeaker(speaker))
            {
                return;
            }

            TextBox_Speaker_Name.IsEnabled = true;
            SpeakerGoToName();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(SpeakerGoToName));
        }

        private bool CanOpenInlineCloneSpeakerNodesMenu(object param)
        {
            SpeakerExtended speaker = param switch
            {
                SpeakerExtended directSpeaker => directSpeaker,
                FrameworkElement { DataContext: SpeakerExtended elementSpeaker } => elementSpeaker,
                _ => null
            };
            return CanCloneSpeakerNodesForSpeaker(speaker);
        }

        internal ContextMenu BuildCloneSpeakerNodesContextMenu(FrameworkElement anchor)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                DataContext = this
            };
            menu.Items.Add(new MenuItem { Header = "Above Clone", Command = CloneSpeakerNodesCommand, CommandParameter = "AboveClone" });
            menu.Items.Add(new MenuItem { Header = "Below Clone", Command = CloneSpeakerNodesCommand, CommandParameter = "BelowClone" });
            menu.Items.Add(new MenuItem { Header = "Top of List", Command = CloneSpeakerNodesCommand, CommandParameter = "TopOfList" });
            menu.Items.Add(new MenuItem { Header = "Bottom of List", Command = CloneSpeakerNodesCommand, CommandParameter = "BottomOfList" });
            return menu;
        }

        private void OpenInlineCloneSpeakerNodesMenu(object param)
        {
            if (param is not FrameworkElement anchor
                || anchor.DataContext is not SpeakerExtended speaker
                || !CanCloneSpeakerNodesForSpeaker(speaker)
                || !SelectSpeaker(speaker))
            {
                return;
            }

            ContextMenu menu = BuildCloneSpeakerNodesContextMenu(anchor);
            menu.IsOpen = true;
        }

        private void InlineExtractSpeakerAudio(object param)
        {
            if (param is not SpeakerExtended speaker || speaker.SpeakerID < -2 || !SelectSpeaker(speaker))
            {
                return;
            }

            ExtractSpeakerAudio();
        }

        private void InlineDeleteSpeaker(object param)
        {
            if (param is not SpeakerExtended speaker || speaker.SpeakerID < 0 || !SelectSpeaker(speaker))
            {
                return;
            }

            SpeakerDelete();
        }
        private void RemapConversationSpeakerIndices(IReadOnlyDictionary<int, int> oldToNewSpeakerId)
        {
            if (SelectedConv == null || oldToNewSpeakerId == null || oldToNewSpeakerId.Count == 0)
            {
                return;
            }

            foreach (var node in SelectedConv.EntryList)
            {
                if (oldToNewSpeakerId.TryGetValue(node.SpeakerIndex, out int newSpeakerId) && newSpeakerId != node.SpeakerIndex)
                {
                    if (ReferenceEquals(node, SelectedDialogueNode) && MirrorDialogueNode != null)
                    {
                        MirrorDialogueNode.SpeakerIndex = newSpeakerId;
                    }
                    node.SpeakerIndex = newSpeakerId;
                    node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newSpeakerId, "nSpeakerIndex"));
                }

                if (oldToNewSpeakerId.TryGetValue(node.Listener, out int newListenerId) && newListenerId != node.Listener)
                {
                    if (ReferenceEquals(node, SelectedDialogueNode) && MirrorDialogueNode != null)
                    {
                        MirrorDialogueNode.Listener = newListenerId;
                    }
                    node.Listener = newListenerId;
                    node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newListenerId, "nListenerIndex"));
                }
            }

            foreach (var node in SelectedConv.ReplyList)
            {
                if (oldToNewSpeakerId.TryGetValue(node.Listener, out int newListenerId) && newListenerId != node.Listener)
                {
                    if (ReferenceEquals(node, SelectedDialogueNode) && MirrorDialogueNode != null)
                    {
                        MirrorDialogueNode.Listener = newListenerId;
                    }
                    node.Listener = newListenerId;
                    node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newListenerId, "nListenerIndex"));
                }
            }
        }

        private void SpeakerMoveAction(object obj)
        {
            if (SelectedConv == null)
            {
                return;
            }

            SpkrUpButton.IsEnabled = false;
            SpkrDownButton.IsEnabled = false;
            try
            {
                string direction = obj as string;
                int n = direction == "Up" ? -1 : 1; // Movement default is down the list (higher n)

                int selectedIndex = Speakers_ListBox.SelectedIndex;
                int targetIndex = selectedIndex + n;
                if (selectedIndex < 2 || selectedIndex >= SelectedSpeakerList.Count
                    || targetIndex < 2 || targetIndex >= SelectedSpeakerList.Count)
                {
                    return;
                }

                int oldSelectedSpeakerId = SelectedSpeakerList[selectedIndex].SpeakerID;
                int oldTargetSpeakerId = SelectedSpeakerList[targetIndex].SpeakerID;

                Speakers_ListBox.SelectedIndex = -1;

                var OldSpkrList = new ObservableCollectionExtended<SpeakerExtended>(SelectedSpeakerList);
                SelectedSpeakerList.ClearEx();

                var itemToMove = OldSpkrList[selectedIndex];
                itemToMove.SpeakerID = targetIndex - 2;
                OldSpkrList[targetIndex].SpeakerID = selectedIndex - 2;
                OldSpkrList.RemoveAt(selectedIndex);
                OldSpkrList.Insert(targetIndex, itemToMove);

                foreach (var spkr in OldSpkrList)
                {
                    SelectedSpeakerList.Add(spkr);
                }
                SelectedConv.Speakers = new ObservableCollectionExtended<SpeakerExtended>(SelectedSpeakerList);

                var speakerRemap = new Dictionary<int, int>
                {
                    [oldSelectedSpeakerId] = targetIndex - 2,
                    [oldTargetSpeakerId] = selectedIndex - 2
                };
                RemapConversationSpeakerIndices(speakerRemap);

                Speakers_ListBox.SelectedIndex = targetIndex;
                RecreateNodesToProperties(SelectedConv, pushtofile: false);
                SaveSpeakerChangesInPlace(rebuildGraphInPlace: true, reindexSpeakerIds: true);
            }
            finally
            {
                SpkrUpButton.IsEnabled = true;
                SpkrDownButton.IsEnabled = true;
            }
        }
        private void PickSpeakerFaceFX(bool isMale)
        {
            if (!CanEditSelectedSpeakerFaceFX || SelectedConv == null || Pcc == null || SelectedSpeaker == null)
            {
                return;
            }

            var selectedFaceFx = EntrySelector.GetEntry<ExportEntry>(
                this,
                Pcc,
                $"Select the {(isMale ? "male" : "female")} FaceFX animation set for speaker '{SelectedSpeaker.SpeakerName}'.",
                exp => exp.ClassName == "FaceFXAnimSet",
                selectLastItemByDefault: true);

            var currentFaceFx = isMale ? SelectedSpeaker.FaceFX_Male : SelectedSpeaker.FaceFX_Female;
            if (selectedFaceFx == null || selectedFaceFx == currentFaceFx)
            {
                return;
            }

            SpeakerExtended speaker = SelectedSpeakerList.FirstOrDefault(candidate => candidate.SpeakerID == SelectedSpeaker.SpeakerID);
            if (speaker is null)
            {
                return;
            }

            if (isMale)
            {
                SelectedSpeaker.FaceFX_Male = selectedFaceFx;
                speaker.FaceFX_Male = selectedFaceFx;
            }
            else
            {
                SelectedSpeaker.FaceFX_Female = selectedFaceFx;
                speaker.FaceFX_Female = selectedFaceFx;
            }

            SaveSpeakerChangesInPlace();
        }

        private void PickSpeakerFaceFXMale_Click(object sender, RoutedEventArgs e)
        {
            PickSpeakerFaceFX(true);
        }

        private void PickSpeakerFaceFXFemale_Click(object sender, RoutedEventArgs e)
        {
            PickSpeakerFaceFX(false);
        }

        private void SelectedSpeakerMaleFaceFXDisplay_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (CanEditSelectedSpeakerFaceFX)
            {
                PickSpeakerFaceFX(true);
            }
        }

        private void SelectedSpeakerFemaleFaceFXDisplay_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (CanEditSelectedSpeakerFaceFX)
            {
                PickSpeakerFaceFX(false);
            }
        }

        private bool CanImportSpeakerFaceFXAudio(object obj)
        {
            return SelectedSpeaker != null
                && Pcc != null
                && SelectedSpeaker.FaceFX_Male is ExportEntry faceFx
                && faceFx.ClassName == "FaceFXAnimSet";
        }

        private void ImportSpeakerFaceFXAudio(object obj)
        {
            if (!CanImportSpeakerFaceFXAudio(obj))
            {
                return;
            }

            if (SelectedSpeaker.FaceFX_Male is not ExportEntry faceFx)
            {
                return;
            }

            FaceFXAnimSetEditorControl_M.LoadExport(faceFx);
            FaceFXAnimSetEditorControl_M.ImportAudioIntoMirroredFaceFXAssets();
        }

        private void EnterName_Speaker_KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                int selectedIndex = Speakers_ListBox.SelectedIndex;
                if (SelectedSpeaker == null || selectedIndex < 0 || selectedIndex >= SelectedSpeakerList.Count)
                {
                    return;
                }

                var dlg = MessageBox.Show("Do you want to change this actor's tag?", "Confirm", MessageBoxButton.YesNo);
                if (dlg == MessageBoxResult.Yes)
                {
                    Keyboard.ClearFocus();
                    SelectedSpeakerList[selectedIndex].SpeakerNameRef = SelectedSpeaker.SpeakerNameRef;
                    SelectedSpeaker.StrRefID = LookupTagRef(SelectedSpeaker.SpeakerName, Pcc?.Game ?? MEGame.Unknown);
                    SelectedSpeaker.FriendlyName = GlobalFindStrRefbyID(SelectedSpeakerList[selectedIndex].StrRefID, Pcc);

                    SaveSpeakerChangesInPlace(rebuildGraphInPlace: true);
                }
            }
        }

        private (NameReference SpeakerName, ExportEntry MaleFaceFX, ExportEntry FemaleFaceFX, bool CreateFaceFX)? PromptForNewSpeaker()
        {
            if (Pcc == null)
            {
                return null;
            }

            var dialog = new Window
            {
                Title = "Add a speaker",
                Width = 640,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            ExportEntry selectedMaleFaceFx = null;
            ExportEntry selectedFemaleFaceFx = null;

            var actorTagTextBox = new TextBox
            {
                Margin = new Thickness(0, 4, 0, 0),
                MinWidth = 360
            };

            var maleFaceFxTextBox = new TextBox
            {
                Margin = new Thickness(0, 4, 8, 0),
                IsReadOnly = true,
                Text = "None"
            };

            var femaleFaceFxTextBox = new TextBox
            {
                Margin = new Thickness(0, 4, 8, 0),
                IsReadOnly = true,
                Text = "None"
            };

            var createFaceFxCheckBox = new CheckBox
            {
                Content = "Create male and female FaceFX sets",
                IsChecked = true,
                Margin = new Thickness(0, 12, 0, 0)
            };

            var okButton = new Button
            {
                Content = "OK",
                IsDefault = true,
                IsEnabled = false,
                MinWidth = 90,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            };

            void UpdateOkState()
            {
                okButton.IsEnabled = !string.IsNullOrWhiteSpace(actorTagTextBox.Text)
                    && (createFaceFxCheckBox.IsChecked == true
                        || selectedMaleFaceFx != null && selectedFemaleFaceFx != null);
            }

            Button CreateFaceFxSelectButton(bool isMale, TextBox targetTextBox)
            {
                var button = new Button
                {
                    Content = "Select...",
                    MinWidth = 90,
                    Margin = new Thickness(0, 4, 0, 0),
                    Padding = new Thickness(10, 4, 10, 4),
                    IsEnabled = false
                };

                createFaceFxCheckBox.Checked += (_, _) => button.IsEnabled = false;
                createFaceFxCheckBox.Unchecked += (_, _) => button.IsEnabled = true;

                button.Click += (_, _) =>
                {
                    var currentSelection = isMale ? selectedMaleFaceFx : selectedFemaleFaceFx;
                    var selectedFaceFx = EntrySelector.GetEntry<ExportEntry>(
                        dialog,
                        Pcc,
                        $"Select the {(isMale ? "male" : "female")} FaceFX animation set for the new speaker.",
                        exp => exp.ClassName == "FaceFXAnimSet",
                        currentSelection,
                        selectLastItemByDefault: true);

                    if (selectedFaceFx == null)
                    {
                        return;
                    }

                    if (isMale)
                    {
                        selectedMaleFaceFx = selectedFaceFx;
                    }
                    else
                    {
                        selectedFemaleFaceFx = selectedFaceFx;
                    }

                    targetTextBox.Text = GetSpeakerFaceFXDisplayText(selectedFaceFx);
                    UpdateOkState();
                };

                return button;
            }

            actorTagTextBox.TextChanged += (_, _) => UpdateOkState();
            createFaceFxCheckBox.Checked += (_, _) => UpdateOkState();
            createFaceFxCheckBox.Unchecked += (_, _) => UpdateOkState();
            okButton.Click += (_, _) => dialog.DialogResult = true;

            var rootPanel = new StackPanel
            {
                Margin = new Thickness(18)
            };

            var actorTagPanel = new StackPanel();
            actorTagPanel.Children.Add(new TextBlock
            {
                Text = "Actor's tag"
            });
            actorTagPanel.Children.Add(actorTagTextBox);
            rootPanel.Children.Add(actorTagPanel);
            rootPanel.Children.Add(createFaceFxCheckBox);

            Grid CreateFaceFxRow(string label, TextBox displayTextBox, bool isMale)
            {
                var grid = new Grid
                {
                    Margin = new Thickness(0, 12, 0, 0)
                };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var labelBlock = new TextBlock
                {
                    Text = label,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                Grid.SetColumn(labelBlock, 0);
                grid.Children.Add(labelBlock);

                Grid.SetColumn(displayTextBox, 1);
                grid.Children.Add(displayTextBox);

                var selectButton = CreateFaceFxSelectButton(isMale, displayTextBox);
                Grid.SetColumn(selectButton, 2);
                grid.Children.Add(selectButton);

                return grid;
            }

            rootPanel.Children.Add(CreateFaceFxRow("Male FaceFX", maleFaceFxTextBox, isMale: true));
            rootPanel.Children.Add(CreateFaceFxRow("Female FaceFX", femaleFaceFxTextBox, isMale: false));
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Uncheck automatic creation to select existing FaceFX sets. Both selections are then required.",
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };

            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 90,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            });

            rootPanel.Children.Add(buttonPanel);
            dialog.Content = rootPanel;

            if (dialog.ShowDialog() != true)
            {
                return null;
            }

            return (
                NameReference.FromInstancedString(actorTagTextBox.Text.Trim()),
                selectedMaleFaceFx,
                selectedFemaleFaceFx,
                createFaceFxCheckBox.IsChecked == true);
        }

        private (SpeakerExtended ReplacementSpeaker, Dictionary<DialogueNodeExtended, int> LineStrRefs, bool? UpdateInterpLengthsByFxa, Dictionary<string, string> InterpNameReplacements)? PromptForBulkCloneSpeakerOptions(SpeakerExtended sourceSpeaker, List<DialogueNodeExtended> sourceNodes)
        {
            var replacementSpeakers = SelectedSpeakerList
                .Where(speaker => speaker.SpeakerID != sourceSpeaker.SpeakerID)
                .ToList();
            if (replacementSpeakers.Count == 0)
            {
                MessageBox.Show("There are no other speaker tags available to use as the replacement.", "Clone Speaker Nodes", MessageBoxButton.OK);
                return null;
            }

            var dialog = new Window
            {
                Title = "Clone speaker nodes",
                Width = 900,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            var speakerComboBox = new ComboBox
            {
                ItemsSource = replacementSpeakers,
                SelectedIndex = replacementSpeakers.Count - 1,
                Margin = new Thickness(0, 4, 0, 0),
                MinWidth = 300,
                DisplayMemberPath = nameof(SpeakerExtended.DisplayName)
            };

            var tlkRows = new List<(DialogueNodeExtended Node, TextBox TextBox, TextBlock Preview)>();

            var rootPanel = new StackPanel
            {
                Margin = new Thickness(18)
            };
            rootPanel.Children.Add(new TextBlock
            {
                Text = $"Clone nodes using '{sourceSpeaker.DisplayName}' and change cloned nodes to:",
                TextWrapping = TextWrapping.Wrap
            });
            rootPanel.Children.Add(speakerComboBox);

            rootPanel.Children.Add(new TextBlock
            {
                Text = "TLK string mapping for cloned nodes:",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 18, 0, 6)
            });

            var mappingGrid = new Grid();
            mappingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mappingGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mappingGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            void CopyTlkLinesToClipboard(IEnumerable<string> lines)
            {
                string clipboardText = string.Join(Environment.NewLine,
                    lines.Select(NormalizeTlkLineForClipboard));
                Clipboard.SetText(clipboardText);
            }

            Grid CreateTlkHeader(string text, RoutedEventHandler copyHandler, Thickness margin)
            {
                var header = new Grid { Margin = margin };
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(new TextBlock
                {
                    Text = text,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var copyButton = new Button
                {
                    Content = "Copy lines",
                    Padding = new Thickness(8, 2, 8, 2)
                };
                copyButton.Click += copyHandler;
                Grid.SetColumn(copyButton, 1);
                header.Children.Add(copyButton);
                return header;
            }

            var originalHeader = CreateTlkHeader("Original TLK String",
                (_, _) => CopyTlkLinesToClipboard(sourceNodes.Select(node => node.Line)),
                new Thickness(0, 0, 8, 4));
            var clonedHeader = CreateTlkHeader("Cloned TLK String",
                (_, _) => CopyTlkLinesToClipboard(tlkRows.Select(row => row.Preview.Text)),
                new Thickness(8, 0, 0, 4));
            Grid.SetColumn(originalHeader, 0);
            Grid.SetColumn(clonedHeader, 1);
            mappingGrid.Children.Add(originalHeader);
            mappingGrid.Children.Add(clonedHeader);

            for (int i = 0; i < sourceNodes.Count; i++)
            {
                DialogueNodeExtended sourceNode = sourceNodes[i];
                int rowIndex = i + 1;
                mappingGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var originalText = new TextBlock
                {
                    Text = $"E{sourceNode.NodeCount}: {sourceNode.LineStrRef}\n{sourceNode.Line}",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 8, 8)
                };
                Grid.SetColumn(originalText, 0);
                Grid.SetRow(originalText, rowIndex);
                mappingGrid.Children.Add(originalText);

                var clonedPanel = new StackPanel
                {
                    Margin = new Thickness(8, 4, 0, 8)
                };
                var clonedTextBox = new TextBox
                {
                    Text = sourceNode.LineStrRef.ToString(CultureInfo.InvariantCulture),
                    MinWidth = 180
                };
                var clonedPreview = new TextBlock
                {
                    Text = sourceNode.Line,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                };
                clonedTextBox.TextChanged += (_, _) =>
                {
                    clonedPreview.Text = int.TryParse(clonedTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lineStrRef)
                        ? GetDisplayTlkText(lineStrRef, Pcc)
                        : "Invalid TLK string ref";
                };
                clonedPanel.Children.Add(clonedTextBox);
                clonedPanel.Children.Add(clonedPreview);
                Grid.SetColumn(clonedPanel, 1);
                Grid.SetRow(clonedPanel, rowIndex);
                mappingGrid.Children.Add(clonedPanel);
                tlkRows.Add((sourceNode, clonedTextBox, clonedPreview));
            }

            rootPanel.Children.Add(new ScrollViewer
            {
                Content = mappingGrid,
                MaxHeight = 480,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });

            var sequentialTlkPanel = new Grid
            {
                Margin = new Thickness(0, 8, 0, 0)
            };
            sequentialTlkPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sequentialTlkPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sequentialTlkPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sequentialTlkLabel = new TextBlock
            {
                Text = "Starting cloned TLK string ref:",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var sequentialTlkTextBox = new TextBox
            {
                MinWidth = 180
            };
            var applySequentialTlkButton = new Button
            {
                Content = "Apply sequential refs",
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            };
            applySequentialTlkButton.Click += (_, _) =>
            {
                if (!int.TryParse(sequentialTlkTextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int startingStrRef)
                    || startingStrRef <= 0)
                {
                    System.Windows.MessageBox.Show(dialog,
                        "Enter a positive starting TLK string reference.",
                        "Clone Speaker Nodes",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                if (tlkRows.Count > 0 && startingStrRef > int.MaxValue - (tlkRows.Count - 1))
                {
                    System.Windows.MessageBox.Show(dialog,
                        "The starting TLK string reference is too large for the number of cloned nodes.",
                        "Clone Speaker Nodes",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                for (int i = 0; i < tlkRows.Count; i++)
                {
                    tlkRows[i].TextBox.Text = (startingStrRef + i).ToString(CultureInfo.InvariantCulture);
                }
            };
            Grid.SetColumn(sequentialTlkTextBox, 1);
            Grid.SetColumn(applySequentialTlkButton, 2);
            sequentialTlkPanel.Children.Add(sequentialTlkLabel);
            sequentialTlkPanel.Children.Add(sequentialTlkTextBox);
            sequentialTlkPanel.Children.Add(applySequentialTlkButton);
            rootPanel.Children.Add(sequentialTlkPanel);
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Fills the cloned TLK column from the starting reference, increasing each following node by 1.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });

            var updateInterpLengthsCheckBox = new CheckBox
            {
                Content = "Update cloned InterpLengths after cloning",
                IsChecked = true,
                Margin = new Thickness(0, 18, 0, 6)
            };
            var interpLengthOptionsPanel = new StackPanel
            {
                Margin = new Thickness(18, 0, 0, 0)
            };
            var byFxaRadioButton = new RadioButton
            {
                Content = "Calculate by FXA length",
                IsChecked = true,
                GroupName = "BulkCloneInterpLengthMode"
            };
            var byAudioRadioButton = new RadioButton
            {
                Content = "Calculate by audio length",
                GroupName = "BulkCloneInterpLengthMode",
                Margin = new Thickness(0, 4, 0, 0)
            };
            updateInterpLengthsCheckBox.Checked += (_, _) => interpLengthOptionsPanel.IsEnabled = true;
            updateInterpLengthsCheckBox.Unchecked += (_, _) => interpLengthOptionsPanel.IsEnabled = false;
            interpLengthOptionsPanel.Children.Add(byFxaRadioButton);
            interpLengthOptionsPanel.Children.Add(byAudioRadioButton);
            rootPanel.Children.Add(updateInterpLengthsCheckBox);
            rootPanel.Children.Add(interpLengthOptionsPanel);

            rootPanel.Children.Add(new TextBlock
            {
                Text = "Interp name replacements:",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 18, 0, 6)
            });
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Enter original and new names to replace in every matching name property under each cloned InterpData.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var interpNameReplacementRows = new List<(TextBox OriginalTextBox, TextBox NewTextBox)>();
            var interpNameReplacementGrid = new Grid();
            interpNameReplacementGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            interpNameReplacementGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            interpNameReplacementGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            interpNameReplacementGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var originalInterpNameHeader = new TextBlock
            {
                Text = "Original",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 8, 4)
            };
            var newInterpNameHeader = new TextBlock
            {
                Text = "New",
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(8, 0, 8, 4)
            };
            Grid.SetColumn(originalInterpNameHeader, 0);
            Grid.SetColumn(newInterpNameHeader, 1);
            interpNameReplacementGrid.Children.Add(originalInterpNameHeader);
            interpNameReplacementGrid.Children.Add(newInterpNameHeader);

            void AddInterpNameReplacementRow(string originalName = "", string newName = "")
            {
                int rowIndex = interpNameReplacementGrid.RowDefinitions.Count;
                interpNameReplacementGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var originalTextBox = new TextBox
                {
                    Text = originalName,
                    Margin = new Thickness(0, 2, 8, 2),
                    MinWidth = 220
                };
                var newTextBox = new TextBox
                {
                    Text = newName,
                    Margin = new Thickness(8, 2, 8, 2),
                    MinWidth = 220
                };
                var removeButton = new Button
                {
                    Content = "Remove",
                    Margin = new Thickness(0, 2, 0, 2),
                    Padding = new Thickness(8, 2, 8, 2)
                };
                removeButton.Click += (_, _) =>
                {
                    originalTextBox.Text = string.Empty;
                    newTextBox.Text = string.Empty;
                    originalTextBox.Visibility = Visibility.Collapsed;
                    newTextBox.Visibility = Visibility.Collapsed;
                    removeButton.Visibility = Visibility.Collapsed;
                };
                Grid.SetColumn(originalTextBox, 0);
                Grid.SetRow(originalTextBox, rowIndex);
                Grid.SetColumn(newTextBox, 1);
                Grid.SetRow(newTextBox, rowIndex);
                Grid.SetColumn(removeButton, 2);
                Grid.SetRow(removeButton, rowIndex);
                interpNameReplacementGrid.Children.Add(originalTextBox);
                interpNameReplacementGrid.Children.Add(newTextBox);
                interpNameReplacementGrid.Children.Add(removeButton);
                interpNameReplacementRows.Add((originalTextBox, newTextBox));
            }

            var rememberedInterpNameReplacements = DecodeRememberedBulkCloneInterpReplacements();
            if (Settings.DialogueEditor_RememberBulkCloneInterpReplacements && rememberedInterpNameReplacements.Count > 0)
            {
                foreach (var rememberedReplacement in rememberedInterpNameReplacements)
                {
                    AddInterpNameReplacementRow(rememberedReplacement.Key, rememberedReplacement.Value);
                }
            }
            else
            {
                AddInterpNameReplacementRow();
            }

            rootPanel.Children.Add(interpNameReplacementGrid);
            var addInterpReplacementButton = new Button
            {
                Content = "Add interp name replacement",
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            };
            addInterpReplacementButton.Click += (_, _) => AddInterpNameReplacementRow();
            rootPanel.Children.Add(addInterpReplacementButton);

            var rememberInterpReplacementsCheckBox = new CheckBox
            {
                Content = "Remember interp name replacements across sessions",
                IsChecked = Settings.DialogueEditor_RememberBulkCloneInterpReplacements,
                Margin = new Thickness(0, 8, 0, 0)
            };
            rootPanel.Children.Add(rememberInterpReplacementsCheckBox);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var okButton = new Button
            {
                Content = "OK",
                IsDefault = true,
                MinWidth = 90,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            };
            Dictionary<DialogueNodeExtended, int> selectedLineStrRefs = null;
            bool? selectedUpdateInterpLengthsByFxa = null;
            Dictionary<string, string> selectedInterpNameReplacements = null;
            Dictionary<string, string> GetInterpNameReplacementsFromRows()
            {
                var replacements = new Dictionary<string, string>();
                foreach (var row in interpNameReplacementRows)
                {
                    string originalName = row.OriginalTextBox.Text;
                    if (!string.IsNullOrEmpty(originalName))
                    {
                        replacements[originalName] = row.NewTextBox.Text ?? string.Empty;
                    }
                }

                return replacements;
            }

            void PersistRememberedInterpNameReplacements()
            {
                if (rememberInterpReplacementsCheckBox.IsChecked == true)
                {
                    Settings.DialogueEditor_RememberBulkCloneInterpReplacements = true;
                    Settings.DialogueEditor_BulkCloneInterpReplacements = EncodeRememberedBulkCloneInterpReplacements(GetInterpNameReplacementsFromRows());
                }
                else
                {
                    Settings.DialogueEditor_RememberBulkCloneInterpReplacements = false;
                    Settings.DialogueEditor_BulkCloneInterpReplacements = [];
                }
            }

            dialog.Closing += (_, _) => PersistRememberedInterpNameReplacements();

            okButton.Click += (_, _) =>
            {
                var lineStrRefs = new Dictionary<DialogueNodeExtended, int>();
                foreach (var row in tlkRows)
                {
                    if (!int.TryParse(row.TextBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lineStrRef))
                    {
                        MessageBox.Show($"'{row.TextBox.Text}' is not a valid TLK string ref.", "Clone Speaker Nodes", MessageBoxButton.OK);
                        return;
                    }

                    lineStrRefs[row.Node] = lineStrRef;
                }

                selectedLineStrRefs = lineStrRefs;
                selectedUpdateInterpLengthsByFxa = updateInterpLengthsCheckBox.IsChecked == true
                    ? byFxaRadioButton.IsChecked == true
                    : null;
                selectedInterpNameReplacements = GetInterpNameReplacementsFromRows();

                dialog.DialogResult = true;
            };
            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 90,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            });

            rootPanel.Children.Add(buttonPanel);
            dialog.Content = rootPanel;

            return dialog.ShowDialog() == true && speakerComboBox.SelectedItem is SpeakerExtended replacementSpeaker
                ? (replacementSpeaker, selectedLineStrRefs ?? [], selectedUpdateInterpLengthsByFxa, selectedInterpNameReplacements ?? [])
                : null;
        }

        private void SpeakerAdd()
        {
            if (SelectedConv == null || Pcc == null)
                return;

            int maxID = SelectedSpeakerList.Select(x => x.SpeakerID).DefaultIfEmpty(-1).Max();
            var newSpeaker = PromptForNewSpeaker();
            if (!newSpeaker.HasValue)
                return;

            var (speakerName, maleFaceFx, femaleFaceFx, createFaceFx) = newSpeaker.Value;
            Pcc.FindNameOrAdd(speakerName.Name);
            if (createFaceFx)
            {
                maleFaceFx = CreateBlankSpeakerFaceFx(speakerName.Instanced, isMale: true);
                femaleFaceFx = CreateBlankSpeakerFaceFx(speakerName.Instanced, isMale: false);
            }

            int strRefId = LookupTagRef(speakerName.Instanced, Pcc?.Game ?? MEGame.Unknown);
            string friendlyName = strRefId > 0 ? GlobalFindStrRefbyID(strRefId, Pcc) : "No Data";
            SelectedSpeakerList.Add(new SpeakerExtended(maxID + 1, speakerName, maleFaceFx, femaleFaceFx, strRefId, friendlyName));
            SaveSpeakerChangesInPlace(reindexSpeakerIds: true);
            Speakers_ListBox.SelectedIndex = SelectedSpeakerList.Count - 1;
        }

        private ExportEntry CreateBlankSpeakerFaceFx(string speakerName, bool isMale)
        {
            IEntry topPackage = SelectedConv.Export;
            while (topPackage.HasParent)
            {
                topPackage = topPackage.Parent;
            }

            string faceFxName = $"{topPackage.ObjectName.Instanced}_{speakerName}_{(isMale ? "M" : "F")}";
            ExportEntry faceFx = ExportCreator.CreateExport(Pcc, faceFxName, "FaceFXAnimSet", SelectedConv.Export.Parent, indexed: false);
            faceFx.WritePropertiesAndBinary(new PropertyCollection(), FaceFXAnimSet.Create(Pcc.Game));
            FFXAnimsets.Add(faceFx);
            return faceFx;
        }
        private void SpeakerDelete()
        {
            if (SelectedConv == null)
                return;

            var deleteTarget = Speakers_ListBox.SelectedIndex;
            if (deleteTarget < 2 || deleteTarget >= SelectedSpeakerList.Count)
            {
                MessageBox.Show("Owner and Player speakers cannot be deleted.", "Dialogue Editor");
                return;
            }

            string delName = SelectedSpeakerList[deleteTarget].SpeakerName;
            int delID = SelectedSpeakerList[deleteTarget].SpeakerID;
            var dlg = MessageBox.Show($"Are you sure you want to delete {delID} : {delName}? ", "Warning: Speaker Deletion", MessageBoxButton.OKCancel);

            if (dlg != MessageBoxResult.OK)
                return;

            foreach (var node in SelectedConv.EntryList)
            {
                if (node.SpeakerIndex == delID || node.Listener == delID)
                {
                    MessageBox.Show("Deletion Aborted.\r\nSpeakers referenced as speaker or listener by active dialogue nodes cannot be deleted.", "Dialogue Editor", MessageBoxButton.OK);
                    return;
                }
            }

            foreach (var node in SelectedConv.ReplyList)
            {
                if (node.SpeakerIndex == delID || node.Listener == delID)
                {
                    MessageBox.Show("Deletion Aborted.\r\nSpeakers referenced as speaker or listener by active dialogue nodes cannot be deleted.", "Dialogue Editor", MessageBoxButton.OK);
                    return;
                }
            }

            // Build speaker ID remap for all speakers shifted down by deletion
            var speakerRemap = new Dictionary<int, int>();
            for (int i = deleteTarget + 1; i < SelectedSpeakerList.Count; i++)
            {
                int oldId = SelectedSpeakerList[i].SpeakerID;
                int newId = i - 1 - 2; // new list position minus Owner/Player
                if (oldId != newId)
                {
                    speakerRemap[oldId] = newId;
                }
            }

            SelectedConv.Speakers.RemoveAt(deleteTarget);
            SelectedSpeakerList.RemoveAt(deleteTarget);
            RemapConversationSpeakerIndices(speakerRemap);
            RecreateNodesToProperties(SelectedConv, pushtofile: false);
            SaveSpeakerChangesInPlace(rebuildGraphInPlace: true, reindexSpeakerIds: true);
            Speakers_ListBox.SelectedIndex = Math.Min(deleteTarget, SelectedSpeakerList.Count - 1);
        }
        private void SpeakerGoToName()
        {
            TextBox_Speaker_Name.Focus();
            TextBox_Speaker_Name.CaretIndex = TextBox_Speaker_Name.Text.Length;
        }

        private const char BulkCloneInterpReplacementSeparator = '\u001F';

        private static Dictionary<string, string> DecodeRememberedBulkCloneInterpReplacements()
        {
            var replacements = new Dictionary<string, string>();
            foreach (string encodedReplacement in Settings.DialogueEditor_BulkCloneInterpReplacements ?? [])
            {
                if (string.IsNullOrEmpty(encodedReplacement))
                {
                    continue;
                }

                int separatorIndex = encodedReplacement.IndexOf(BulkCloneInterpReplacementSeparator);
                if (separatorIndex <= 0)
                {
                    continue;
                }

                string originalName = encodedReplacement[..separatorIndex];
                string newName = encodedReplacement[(separatorIndex + 1)..];
                replacements[originalName] = newName;
            }

            return replacements;
        }

        private static List<string> EncodeRememberedBulkCloneInterpReplacements(Dictionary<string, string> replacements)
        {
            return replacements
                .Where(kvp => !string.IsNullOrEmpty(kvp.Key))
                .Select(kvp => $"{kvp.Key}{BulkCloneInterpReplacementSeparator}{kvp.Value ?? string.Empty}")
                .ToList();
        }

        private bool CanCloneSpeakerNodesForSpeaker(SpeakerExtended speaker)
        {
            return Pcc != null
                && SelectedConv != null
                && speaker != null
                && speaker.SpeakerID >= -2
                && SelectedConv.EntryList.Any(node => node.SpeakerIndex == speaker.SpeakerID && node.InterpData != null);
        }

        private bool CanCloneSpeakerNodes(object obj)
        {
            return CanCloneSpeakerNodesForSpeaker(SelectedSpeaker);
        }

        private void CloneSpeakerNodes(object obj)
        {
            if (SelectedConv == null || SelectedSpeaker == null)
            {
                return;
            }

            if (!Enum.TryParse(obj as string, out SpeakerNodeCloneInsertionPosition insertionPosition))
            {
                insertionPosition = SpeakerNodeCloneInsertionPosition.BelowClone;
            }

            var sourceSpeaker = SelectedSpeaker;
            var sourceNodes = SelectedConv.EntryList
                .Where(node => node.SpeakerIndex == sourceSpeaker.SpeakerID && node.InterpData != null)
                .ToList();
            if (sourceNodes.Count == 0)
            {
                MessageBox.Show($"No entry nodes with InterpData use the speaker tag '{sourceSpeaker.DisplayName}'.", "Clone Speaker Nodes", MessageBoxButton.OK);
                return;
            }

            var cloneOptionsResult = PromptForBulkCloneSpeakerOptions(sourceSpeaker, sourceNodes);
            if (!cloneOptionsResult.HasValue)
            {
                return;
            }

            var (replacementSpeaker, lineStrRefs, updateInterpLengthsByFxa, interpNameReplacements) = cloneOptionsResult.Value;

            var orderedSourceNodes = insertionPosition == SpeakerNodeCloneInsertionPosition.TopOfList
                ? sourceNodes.AsEnumerable().Reverse().ToList()
                : sourceNodes;
            int clonedCount = 0;
            int skippedCount = 0;
            var faceOnlyVoNodes = new List<DialogueNodeExtended>();
            var incomingLinkSnapshots = CreateBulkCloneIncomingLinkSnapshots(sourceNodes);
            var startLinkSnapshots = CreateBulkCloneStartLinkSnapshots(sourceNodes);

            using var _ = SuppressPackageUpdates();
            foreach (DialogueNodeExtended sourceNode in orderedSourceNodes)
            {
                int sourceIndex = SelectedConv.EntryList.IndexOf(sourceNode);
                if (sourceIndex < 0)
                {
                    skippedCount++;
                    continue;
                }

                if (sourceNode.InterpData == null)
                {
                    skippedCount++;
                    continue;
                }

                int insertionIndex = insertionPosition switch
                {
                    SpeakerNodeCloneInsertionPosition.AboveClone => sourceIndex,
                    SpeakerNodeCloneInsertionPosition.BelowClone => sourceIndex + 1,
                    SpeakerNodeCloneInsertionPosition.TopOfList => 0,
                    SpeakerNodeCloneInsertionPosition.BottomOfList => SelectedConv.EntryList.Count,
                    _ => sourceIndex + 1
                };

                DiagNode sourceGraphNode = CurrentObjects.OfType<DiagNode>().FirstOrDefault(node => ReferenceEquals(node.Node, sourceNode));
                if (sourceGraphNode != null)
                {
                    DialogueNode_Selected(sourceGraphNode);
                }
                else
                {
                    SelectDialogueNodeByIndex(sourceNode.NodeCount, sourceNode.IsReply);
                    sourceGraphNode = SelectedObjects.OfType<DiagNode>().FirstOrDefault();
                }

                var cloneOptions = new CloneDialogueNodeOptions
                {
                    CloneLinks = true,
                    InputEdges = [],
                    NodeInsertionIndex = insertionIndex,
                    ReplacementSpeaker = replacementSpeaker
                };

                DialogueNodeExtended clonedNode = DialogueEditorExperimentsE.CloneNodeAndSequence(this, cloneOptions, showSuccessMessage: false);
                if (clonedNode == null)
                {
                    skippedCount++;
                    continue;
                }

                CloneBulkIncomingLinks(sourceNode, clonedNode, incomingLinkSnapshots, insertionPosition);
                CloneBulkStartLinks(sourceNode, clonedNode, startLinkSnapshots, insertionPosition);

                bool tlkChanged = false;
                if (lineStrRefs.TryGetValue(sourceNode, out int clonedLineStrRef))
                {
                    tlkChanged = clonedLineStrRef != sourceNode.LineStrRef;
                    clonedNode.LineStrRef = clonedLineStrRef;
                    clonedNode.NodeProp.Properties.AddOrReplaceProp(new StringRefProperty(clonedLineStrRef, "srText"));
                    UpdateNodeLineDerivedData(clonedNode);
                    DialogueEditorExperimentsE.UpdateVOAndComment(clonedNode);
                }

                if (interpNameReplacements.Count > 0)
                {
                    BulkInterpEditorDialog.ApplyNameReplacementsToInterpData(clonedNode.InterpData, interpNameReplacements);
                }

                if (tlkChanged && updateInterpLengthsByFxa.HasValue)
                {
                    DialogueEditorExperimentsE.UpdateInterpLength(clonedNode, updateInterpLengthsByFxa.Value, FaceFXAnimSetEditorControl_F, FaceFXAnimSetEditorControl_M);
                    clonedNode.InterpLength = clonedNode.InterpData?.GetProperty<FloatProperty>("InterpLength")?.Value ?? clonedNode.InterpLength;
                }

                if (InterpDataContainsFaceOnlyVoTrack(clonedNode.InterpData))
                {
                    faceOnlyVoNodes.Add(clonedNode);
                }

                clonedCount++;
            }

            RecreateNodesToProperties(SelectedConv);
            RebuildGraphInPlace(rebuildStarts: true);
            SelectedSpeaker = replacementSpeaker;
            ApplySpeakerNodeHighlighting();

            string skippedText = skippedCount > 0 ? $" {skippedCount} node(s) were skipped." : string.Empty;
            MessageBox.Show($"Cloned {clonedCount} node(s) from '{sourceSpeaker.DisplayName}' to '{replacementSpeaker.DisplayName}'.{skippedText}", "Clone Speaker Nodes", MessageBoxButton.OK);
            ShowFaceOnlyVoBulkCloneWarning(faceOnlyVoNodes);
        }

        private Dictionary<DialogueNodeExtended, List<BulkCloneIncomingLinkSnapshot>> CreateBulkCloneIncomingLinkSnapshots(IEnumerable<DialogueNodeExtended> sourceNodes)
        {
            var snapshots = new Dictionary<DialogueNodeExtended, List<BulkCloneIncomingLinkSnapshot>>();
            foreach (var sourceNode in sourceNodes)
            {
                var sourceGraphNode = CurrentObjects.OfType<DiagNode>().FirstOrDefault(node => ReferenceEquals(node.Node, sourceNode));
                if (sourceGraphNode == null)
                {
                    continue;
                }

                foreach (var edge in sourceGraphNode.InputEdges)
                {
                    if (edge.originator is not DiagNode inputNode)
                    {
                        continue;
                    }

                    int sourceLinkIndex = inputNode.Outlinks.FindIndex(outlink => outlink.Edges.Contains(edge));
                    Property sourceLinkProperty = GetLinkPropertyAt(inputNode.Node, sourceLinkIndex);
                    if (sourceLinkIndex < 0 || sourceLinkProperty == null)
                    {
                        continue;
                    }

                    if (!snapshots.TryGetValue(sourceNode, out var nodeSnapshots))
                    {
                        nodeSnapshots = [];
                        snapshots[sourceNode] = nodeSnapshots;
                    }

                    nodeSnapshots.Add(new BulkCloneIncomingLinkSnapshot
                    {
                        SourceNode = inputNode.Node,
                        MatchingTargetOrdinal = GetMatchingLinkOrdinal(inputNode.Node, sourceNode, sourceLinkIndex),
                        SourceLinkProperty = sourceLinkProperty.DeepClone()
                    });
                }
            }

            return snapshots;
        }

        private Dictionary<DialogueNodeExtended, List<BulkCloneStartLinkSnapshot>> CreateBulkCloneStartLinkSnapshots(IEnumerable<DialogueNodeExtended> sourceNodes)
        {
            var snapshots = new Dictionary<DialogueNodeExtended, List<BulkCloneStartLinkSnapshot>>();
            foreach (var sourceNode in sourceNodes)
            {
                int matchingTargetOrdinal = 0;
                foreach (var startLink in SelectedConv.StartingList.OrderBy(kvp => kvp.Key))
                {
                    if (startLink.Value != sourceNode.NodeCount)
                    {
                        continue;
                    }

                    if (!snapshots.TryGetValue(sourceNode, out var nodeSnapshots))
                    {
                        nodeSnapshots = [];
                        snapshots[sourceNode] = nodeSnapshots;
                    }

                    nodeSnapshots.Add(new BulkCloneStartLinkSnapshot
                    {
                        MatchingTargetOrdinal = matchingTargetOrdinal
                    });
                    matchingTargetOrdinal++;
                }
            }

            return snapshots;
        }

        private void CloneBulkIncomingLinks(
            DialogueNodeExtended sourceNode,
            DialogueNodeExtended clonedNode,
            Dictionary<DialogueNodeExtended, List<BulkCloneIncomingLinkSnapshot>> incomingLinkSnapshots,
            SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            if (!incomingLinkSnapshots.TryGetValue(sourceNode, out var nodeSnapshots))
            {
                return;
            }

            foreach (var snapshot in nodeSnapshots)
            {
                int sourceLinkIndex = FindCurrentLinkIndex(snapshot.SourceNode, sourceNode, snapshot.MatchingTargetOrdinal);
                int insertionIndex = GetBulkCloneRelativeInsertionIndex(sourceLinkIndex, insertionPosition);
                CloneIncomingLinkToNode(snapshot.SourceNode, snapshot.SourceLinkProperty, clonedNode, insertionIndex);
            }
        }

        private void CloneBulkStartLinks(
            DialogueNodeExtended sourceNode,
            DialogueNodeExtended clonedNode,
            Dictionary<DialogueNodeExtended, List<BulkCloneStartLinkSnapshot>> startLinkSnapshots,
            SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            if (!startLinkSnapshots.TryGetValue(sourceNode, out var nodeSnapshots))
            {
                return;
            }

            foreach (var snapshot in nodeSnapshots)
            {
                int sourceStartIndex = FindCurrentStartIndex(sourceNode, snapshot.MatchingTargetOrdinal);
                int insertionIndex = GetBulkCloneRelativeInsertionIndex(sourceStartIndex, insertionPosition);
                AddStartNodeForEntry(clonedNode.NodeCount, insertionIndex);
            }
        }

        private static Property GetLinkPropertyAt(DialogueNodeExtended sourceNode, int linkIndex)
        {
            if (sourceNode == null || linkIndex < 0)
            {
                return null;
            }

            if (sourceNode.IsReply)
            {
                var entryList = sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                return linkIndex < entryList?.Count ? entryList[linkIndex] : null;
            }

            var replyList = sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
            return linkIndex < replyList?.Count ? replyList[linkIndex] : null;
        }

        private static int GetMatchingLinkOrdinal(DialogueNodeExtended linkSourceNode, DialogueNodeExtended targetNode, int sourceLinkIndex)
        {
            int matchingTargetOrdinal = 0;
            for (int i = 0; i < sourceLinkIndex; i++)
            {
                if (GetLinkTargetIndex(linkSourceNode, i) == targetNode.NodeCount)
                {
                    matchingTargetOrdinal++;
                }
            }

            return matchingTargetOrdinal;
        }

        private static int FindCurrentLinkIndex(DialogueNodeExtended linkSourceNode, DialogueNodeExtended targetNode, int matchingTargetOrdinal)
        {
            int currentOrdinal = 0;
            int linkCount = GetLinkCount(linkSourceNode);
            for (int i = 0; i < linkCount; i++)
            {
                if (GetLinkTargetIndex(linkSourceNode, i) != targetNode.NodeCount)
                {
                    continue;
                }

                if (currentOrdinal == matchingTargetOrdinal)
                {
                    return i;
                }

                currentOrdinal++;
            }

            return -1;
        }

        private int FindCurrentStartIndex(DialogueNodeExtended targetNode, int matchingTargetOrdinal)
        {
            int currentOrdinal = 0;
            foreach (var startLink in SelectedConv.StartingList.OrderBy(kvp => kvp.Key))
            {
                if (startLink.Value != targetNode.NodeCount)
                {
                    continue;
                }

                if (currentOrdinal == matchingTargetOrdinal)
                {
                    return startLink.Key;
                }

                currentOrdinal++;
            }

            return -1;
        }

        private static int GetBulkCloneRelativeInsertionIndex(int sourceIndex, SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            return insertionPosition switch
            {
                SpeakerNodeCloneInsertionPosition.TopOfList => 0,
                SpeakerNodeCloneInsertionPosition.BottomOfList => int.MaxValue,
                SpeakerNodeCloneInsertionPosition.AboveClone => sourceIndex >= 0 ? sourceIndex : 0,
                _ => sourceIndex >= 0 ? sourceIndex + 1 : int.MaxValue
            };
        }

        private static int GetLinkCount(DialogueNodeExtended sourceNode)
        {
            if (sourceNode == null)
            {
                return 0;
            }

            return sourceNode.IsReply
                ? sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")?.Count ?? 0
                : sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")?.Count ?? 0;
        }

        private static int GetLinkTargetIndex(DialogueNodeExtended sourceNode, int linkIndex)
        {
            if (sourceNode == null || linkIndex < 0)
            {
                return -1;
            }

            if (sourceNode.IsReply)
            {
                var entryList = sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                return linkIndex < entryList?.Count ? entryList[linkIndex].Value : -1;
            }

            var replyList = sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
            return linkIndex < replyList?.Count ? replyList[linkIndex].GetProp<IntProperty>("nIndex")?.Value ?? -1 : -1;
        }

        private void CloneIncomingLinkToNode(DialogueNodeExtended sourceNode, Property sourceLinkProperty, DialogueNodeExtended targetNode, int insertionIndex)
        {
            if (sourceNode == null || sourceLinkProperty == null || targetNode == null)
            {
                return;
            }

            if (sourceNode.IsReply)
            {
                var entryList = sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")
                                ?? new ArrayProperty<IntProperty>("EntryList");
                var clonedLink = sourceLinkProperty is IntProperty intProperty
                    ? (IntProperty)intProperty.DeepClone()
                    : new IntProperty(targetNode.NodeCount);
                clonedLink.Value = targetNode.NodeCount;
                entryList.Insert(GetCloneInsertionIndex(entryList.Count, insertionIndex), clonedLink);
                sourceNode.NodeProp.Properties.AddOrReplaceProp(entryList);
            }
            else
            {
                var replyList = sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")
                                ?? new ArrayProperty<StructProperty>("ReplyListNew");
                StructProperty clonedLink;
                if (sourceLinkProperty is StructProperty structProperty)
                {
                    clonedLink = (StructProperty)structProperty.DeepClone();
                    clonedLink.Properties.AddOrReplaceProp(new IntProperty(targetNode.NodeCount, "nIndex"));
                }
                else
                {
                    clonedLink = new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                    {
                        new IntProperty(targetNode.NodeCount, "nIndex"),
                        new StringRefProperty(663399, "srParaphrase"),
                        new StrProperty(string.Empty, "sParaphrase"),
                        new EnumProperty("REPLY_CATEGORY_DEFAULT", "EReplyCategory", Pcc.Game, "Category"),
                        new NoneProperty()
                    });
                }

                replyList.Insert(GetCloneInsertionIndex(replyList.Count, insertionIndex), clonedLink);
                sourceNode.NodeProp.Properties.AddOrReplaceProp(replyList);
            }
        }

        private static int GetBulkCloneLinkInsertionIndex(DiagNode sourceGraphNode, List<DiagEdEdge> inputEdges, SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            return insertionPosition switch
            {
                SpeakerNodeCloneInsertionPosition.TopOfList => 0,
                SpeakerNodeCloneInsertionPosition.BottomOfList => int.MaxValue,
                _ => GetBulkCloneRelativeLinkInsertionIndex(sourceGraphNode, inputEdges, insertionPosition)
            };
        }

        private static int GetBulkCloneRelativeLinkInsertionIndex(DiagNode sourceGraphNode, List<DiagEdEdge> inputEdges, SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            foreach (var inputEdge in inputEdges)
            {
                if (inputEdge.originator is not DiagNode inputNode)
                {
                    continue;
                }

                int sourceLinkIndex = inputNode.Outlinks.FindIndex(outlink => outlink.Edges.Contains(inputEdge));
                if (sourceLinkIndex >= 0)
                {
                    return insertionPosition == SpeakerNodeCloneInsertionPosition.AboveClone
                        ? sourceLinkIndex
                        : sourceLinkIndex + 1;
                }
            }

            return insertionPosition == SpeakerNodeCloneInsertionPosition.AboveClone
                ? 0
                : sourceGraphNode?.InputEdges.Count ?? int.MaxValue;
        }

        private int GetBulkCloneStartInsertionIndex(DiagNode sourceGraphNode, SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            return insertionPosition switch
            {
                SpeakerNodeCloneInsertionPosition.TopOfList => 0,
                SpeakerNodeCloneInsertionPosition.BottomOfList => SelectedConv?.StartingList.Count ?? int.MaxValue,
                _ => GetBulkCloneRelativeStartInsertionIndex(sourceGraphNode, insertionPosition)
            };
        }

        private int GetBulkCloneRelativeStartInsertionIndex(DiagNode sourceGraphNode, SpeakerNodeCloneInsertionPosition insertionPosition)
        {
            var sourceStart = sourceGraphNode?.InputEdges
                .Select(edge => edge.originator)
                .OfType<DStart>()
                .OrderBy(start => start.Order)
                .FirstOrDefault();

            if (sourceStart == null)
            {
                return insertionPosition == SpeakerNodeCloneInsertionPosition.AboveClone
                    ? 0
                    : SelectedConv?.StartingList.Count ?? int.MaxValue;
            }

            return insertionPosition == SpeakerNodeCloneInsertionPosition.AboveClone
                ? sourceStart.Order
                : sourceStart.Order + 1;
        }

        private bool InterpDataContainsFaceOnlyVoTrack(ExportEntry interpData)
        {
            if (interpData == null || Pcc == null)
            {
                return false;
            }

            var interpGroups = interpData.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups");
            if (interpGroups == null)
            {
                return false;
            }

            foreach (var groupRef in interpGroups)
            {
                if (!Pcc.TryGetUExport(groupRef.Value, out ExportEntry interpGroup))
                {
                    continue;
                }

                var interpTracks = interpGroup.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks");
                if (interpTracks == null)
                {
                    continue;
                }

                foreach (var trackRef in interpTracks)
                {
                    if (Pcc.TryGetUExport(trackRef.Value, out ExportEntry track)
                        && track.IsA("SFXInterpTrackPlayFaceOnlyVO"))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ShowFaceOnlyVoBulkCloneWarning(List<DialogueNodeExtended> faceOnlyVoNodes)
        {
            if (faceOnlyVoNodes.Count == 0)
            {
                return;
            }

            var dialog = new Window
            {
                Title = "FaceOnlyVO tracks detected",
                Width = 560,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            var rootPanel = new StackPanel
            {
                Margin = new Thickness(18)
            };
            rootPanel.Children.Add(new TextBlock
            {
                Text = $"{faceOnlyVoNodes.Count} node(s) contain FaceOnlyVO tracks—verify timing manually.",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });
            rootPanel.Children.Add(new TextBlock
            {
                Text = "Click a node below to select it in the graph:",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });

            int expectedConvUIndex = SelectedConv?.UIndex ?? 0;
            IMEPackage expectedPcc = Pcc;
            var nodePanel = new StackPanel();
            foreach (DialogueNodeExtended node in faceOnlyVoNodes)
            {
                int nodeCount = node.NodeCount;
                bool isReply = node.IsReply;
                var nodeButton = new Button
                {
                    Content = $"E{nodeCount}: {node.LineStrRef} {node.Line}",
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 2, 0, 2),
                    Padding = new Thickness(8, 4, 8, 4)
                };
                nodeButton.Click += (_, _) =>
                {
                    if (!isWindowClosing && ReferenceEquals(Pcc, expectedPcc) && SelectedConv?.UIndex == expectedConvUIndex)
                    {
                        SelectDialogueNodeByIndex(nodeCount, isReply, centerView: true);
                    }
                };
                nodePanel.Children.Add(nodeButton);
            }

            rootPanel.Children.Add(new ScrollViewer
            {
                Content = nodePanel,
                MaxHeight = 320,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });

            var closeButton = new Button
            {
                Content = "Close",
                IsDefault = true,
                IsCancel = true,
                MinWidth = 90,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0),
                Padding = new Thickness(10, 4, 10, 4)
            };
            closeButton.Click += (_, _) => dialog.Close();
            rootPanel.Children.Add(closeButton);

            dialog.Content = rootPanel;
            dialog.Show();
        }

        private static int LookupTagRef(string actortag, MEGame game = MEGame.Unknown) =>
            ActorTagLookup.LookupStrRef(actortag, game);

        private void EditBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var editbox = (TextBox)sender;
            editbox.BorderThickness = new Thickness(2, 2, 2, 2);
            editbox.SetResourceReference(TextBox.BackgroundProperty, System.Windows.SystemColors.HighlightBrushKey);
            editbox.SetResourceReference(TextBox.ForegroundProperty, System.Windows.SystemColors.HighlightTextBrushKey);
        }
        private void EditBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var editbox = (TextBox)sender;
            editbox.BorderThickness = new Thickness(0, 0, 0, 0);
            editbox.SetResourceReference(TextBox.BackgroundProperty, System.Windows.SystemColors.ControlBrushKey);
            editbox.SetResourceReference(TextBox.ForegroundProperty, System.Windows.SystemColors.ControlTextBrushKey);
        }
        private void EditBox_CommitAndLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox textBox)
            {
                textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            }

            EditBox_LostKeyboardFocus(sender, e);
        }
        private void EditBox_Node_KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Escape)
            {
                var tbox = (TextBox)sender;
                Keyboard.ClearFocus();
                var be = tbox.GetBindingExpression(TextBox.TextProperty);
                switch (e.Key)
                {
                    case Key.Enter:
                        be?.UpdateSource();
                        break;
                    case Key.Escape:
                        be?.UpdateTarget();
                        break;
                }
            }
        }
        private static readonly Regex NonNumericEditRegex = new("[^0-9-]", RegexOptions.Compiled);

        private void NumberValidationEditBox(object sender, TextCompositionEventArgs e)
        {
            e.Handled = NonNumericEditRegex.IsMatch(e.Text);
        }

        private void Start_ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var start = CurrentObjects.OfType<DStart>().FirstOrDefault(s => s.Order == Start_ListBox.SelectedIndex);
            if (start == null)
                return;

            foreach (var oldselection in SelectedObjects)
            {
                oldselection.IsSelected = false;
            }
            SelectedObjects.ClearEx();
            start.IsSelected = true;
            SelectedObjects.Add(start);
            panToSelection = false;
        }

        private void Start_ListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (Start_ListBox.SelectedIndex < 0)
            {
                return;
            }

            var start = CurrentObjects.OfType<DStart>().FirstOrDefault(s => s.Order == Start_ListBox.SelectedIndex);
            if (start == null || graphEditor?.Camera == null)
            {
                return;
            }

            SelectGraphObjectByUid(start.NodeUID);
            graphEditor.Camera.AnimateViewToCenterBounds(start.GlobalFullBounds, false, 100);
            graphEditor.Refresh();
        }

        private void AddStartNodeForEntry(int entryIndex, bool insertAtTop = false)
        {
            AddStartNodeForEntry(entryIndex, insertAtTop ? 0 : int.MaxValue);
        }

        private void AddStartNodeForEntry(int entryIndex, int insertionIndex)
        {
            if (SelectedConv == null)
            {
                return;
            }

            var existingStartPositions = CurrentObjects
                .OfType<DStart>()
                .OrderBy(start => start.Order)
                .Select(start => new PointF(start.X + start.OffsetX, start.Y + start.OffsetY))
                .ToList();

            var orderedStarts = SelectedConv.StartingList
                .OrderBy(kvp => kvp.Key)
                .Select(kvp => kvp.Value)
                .ToList();

            insertionIndex = GetCloneInsertionIndex(orderedStarts.Count, insertionIndex);
            orderedStarts.Insert(insertionIndex, entryIndex);
            SelectedConv.StartingList.Clear();
            for (int i = 0; i < orderedStarts.Count; i++)
            {
                SelectedConv.StartingList.Add(i, orderedStarts[i]);
            }

            forcedSelectStart = insertionIndex;

            var preferredPositions = new Dictionary<int, PointF>
            {
                [insertionIndex] = GetNewStartNodePosition(insertionIndex, entryIndex)
            };

            int existingPositionIndex = 0;
            for (int i = 0; i < orderedStarts.Count; i++)
            {
                if (i == insertionIndex)
                {
                    continue;
                }

                if (existingPositionIndex < existingStartPositions.Count)
                {
                    preferredPositions[i] = existingStartPositions[existingPositionIndex++];
                }
            }

            ApplyStartMutationInPlace(preferredPositions);
        }

        private void EntryNode_CreateStart_Click(object sender, RoutedEventArgs e)
        {
            var selectedEntryNode = SelectedObjects
                .OfType<DiagNode>()
                .FirstOrDefault(node => !node.Node.IsReply)
                ?? CurrentObjects
                    .OfType<DiagNode>()
                    .FirstOrDefault(node => node.IsSelected && !node.Node.IsReply);

            if (selectedEntryNode == null)
            {
                return;
            }

            int? insertionIndex = PromptForCloneInsertionIndex(
                "Choose where the new start node should be inserted in the start node list.",
                SelectedConv?.StartingList.Count ?? 0);
            if (!insertionIndex.HasValue)
            {
                return;
            }

            AddStartNodeForEntry(selectedEntryNode.Node.NodeCount, insertionIndex.Value);
        }

        private void StartAddEdit(object param)
        {
            if (SelectedConv == null || SelectedConv.EntryList.Count == 0)
            {
                return;
            }

            var p = param as string;
            int newKey = SelectedConv.StartingList.Count;
            int f = 0;
            if (p == "Edit")
            {
                int selectedIndex = Start_ListBox.SelectedIndex;
                var orderedStarts = SelectedConv.StartingList.OrderBy(kvp => kvp.Key).ToList();
                if (selectedIndex < 0 || selectedIndex >= orderedStarts.Count)
                {
                    return;
                }
                newKey = orderedStarts[selectedIndex].Key;
                f = orderedStarts[selectedIndex].Value;
            }

            var links = new List<string>();
            foreach (var entry in SelectedConv.EntryList)
            {
                links.Add($"{entry.NodeCount}: {entry.LineStrRef} {entry.Line}");
            }
            string defaultSelection = f >= 0 && f < links.Count ? links[f] : links[0];
            var sdlg = InputComboBoxDialog.GetValue(this, "Pick an entry node to link to", "Entry selector", links, defaultSelection, false);

            if (string.IsNullOrEmpty(sdlg))
                return;

            var newVal = links.FindIndex(sdlg.Equals);
            if (newVal < 0)
                return;

            if (p == "Edit")
            {
                SelectedConv.StartingList[newKey] = newVal;
            }
            else
            {
                AddStartNodeForEntry(newVal);
                return;
            }

            forcedSelectStart = newKey;
            ApplyStartMutationInPlace();
        }
        private void StartDelete()
        {
            if (SelectedConv == null)
            {
                return;
            }

            int selectedIndex = Start_ListBox.SelectedIndex;
            var orderedStarts = SelectedConv.StartingList
                .OrderBy(kvp => kvp.Key)
                .Select(kvp => kvp.Value)
                .ToList();
            if (selectedIndex < 0 || selectedIndex >= orderedStarts.Count)
            {
                return;
            }

            orderedStarts.RemoveAt(selectedIndex);
            SelectedConv.StartingList.Clear();
            for (int i = 0; i < orderedStarts.Count; i++)
            {
                SelectedConv.StartingList.Add(i, orderedStarts[i]);
            }
            ApplyStartMutationInPlace();
        }
        private void StartMoveAction(object obj)
        {
            StartTopButton.IsEnabled = false;
            StartUpButton.IsEnabled = false;
            StartDownButton.IsEnabled = false;
            StartBottomButton.IsEnabled = false;

            try
            {
                string direction = obj as string;
                int selectedIndex = Start_ListBox.SelectedIndex;
                if (SelectedConv == null || selectedIndex < 0)
                {
                    return;
                }

                var orderedStarts = SelectedConv.StartingList
                    .OrderBy(kvp => kvp.Key)
                    .Select(kvp => kvp.Value)
                    .ToList();

                int targetIndex = direction switch
                {
                    "Top" => 0,
                    "Up" => selectedIndex - 1,
                    "Bottom" => orderedStarts.Count - 1,
                    _ => selectedIndex + 1
                };

                if (targetIndex < 0 || targetIndex >= orderedStarts.Count || targetIndex == selectedIndex)
                {
                    return;
                }

                Start_ListBox.SelectedIndex = -1;

                int selectedValue = orderedStarts[selectedIndex];
                orderedStarts.RemoveAt(selectedIndex);
                orderedStarts.Insert(targetIndex, selectedValue);

                SelectedConv.StartingList.Clear();
                for (int i = 0; i < orderedStarts.Count; i++)
                {
                    SelectedConv.StartingList.Add(i, orderedStarts[i]);
                }

                forcedSelectStart = targetIndex;
                ApplyStartMutationInPlace();
            }
            finally
            {
                StartTopButton.IsEnabled = true;
                StartUpButton.IsEnabled = true;
                StartDownButton.IsEnabled = true;
                StartBottomButton.IsEnabled = true;
            }
        }
        private void Start_ListBoxUpdate()
        {
            var i = Start_ListBox.SelectedIndex;
            Start_ListBox.SelectedIndex = -1;
            Start_ListBox.ItemsSource = null;
            SelectedStarts.Clear();
            foreach (var s in SelectedConv.StartingList)
            {
                SelectedStarts.Add(AddOrdinal(s.Key + 1), s.Value);
            }
            Start_ListBox.ItemsSource = SelectedStarts;
            if (forcedSelectStart > -1)
            {
                Start_ListBox.SelectedIndex = forcedSelectStart;
                forcedSelectStart = -1;
                Start_ListBox.Focus();
            }
            else
            {
                Start_ListBox.SelectedIndex = i;
            }
            panToSelection = false;
        }

        private void Script_Add()
        {
            if (SelectOrAddNamePromptDialog.Prompt(this, "Enter the new script name", "Add a script", Pcc, out NameReference result))
            {
                SelectedConv.ScriptList.Add(result);
                SaveScriptsToProperties(SelectedConv);
            }
        }
        private void Script_Delete()
        {
            if (SelectedConv == null || Script_ListBox.SelectedItem is not NameReference script2remove)
                return;

            int selectedListIndex = Script_ListBox.SelectedIndex;
            if (selectedListIndex <= 0 || selectedListIndex >= SelectedConv.ScriptList.Count)
                return;

            var cdlg = MessageBox.Show("Are you sure you want to delete this script reference?", "Confirm", MessageBoxButton.OKCancel);
            if (cdlg != MessageBoxResult.OK)
                return;

            // CHECK IF ANY LINES REFERENCE THIS SCRIPT.
            int removedScriptIndex = selectedListIndex - 1;
            bool hasreferences = SelectedConv.EntryList.Any(e => e.Script == script2remove || (e.NodeProp.GetProp<IntProperty>("nScriptIndex")?.Value ?? -1) == removedScriptIndex)
                              || SelectedConv.ReplyList.Any(r => r.Script == script2remove || (r.NodeProp.GetProp<IntProperty>("nScriptIndex")?.Value ?? -1) == removedScriptIndex);

            if (hasreferences)
            {
                MessageBox.Show("There are lines that reference this script.\r\nPlease remove all references before deleting", "Warning", MessageBoxButton.OK);
                return;
            }

            SelectedConv.ScriptList.RemoveAt(selectedListIndex);

            // Shift nScriptIndex down by 1 for all nodes referencing scripts after the deleted index
            foreach (var node in SelectedConv.EntryList.Concat(SelectedConv.ReplyList))
            {
                var scriptProp = node.NodeProp.GetProp<IntProperty>("nScriptIndex");
                if (scriptProp != null && scriptProp.Value > removedScriptIndex)
                {
                    scriptProp.Value--;
                }
            }

            SaveScriptsToProperties(SelectedConv, false);
            RecreateNodesToProperties(SelectedConv);
        }

        private void RecordSelectedNodeHistory(DialogueNodeExtended node)
        {
            if (suppressSelectionHistory || SelectedConv == null || node == null)
            {
                return;
            }

            var entry = new SelectionHistoryEntry(SelectedConv.UIndex, node.NodeProp, node.IsReply);
            if (selectionHistoryIndex >= 0
                && selectionHistory[selectionHistoryIndex].ConversationUIndex == entry.ConversationUIndex
                && ReferenceEquals(selectionHistory[selectionHistoryIndex].NodeProperty, entry.NodeProperty))
            {
                return;
            }

            if (selectionHistoryIndex < selectionHistory.Count - 1)
            {
                selectionHistory.RemoveRange(selectionHistoryIndex + 1, selectionHistory.Count - selectionHistoryIndex - 1);
            }

            selectionHistory.Add(entry);
            selectionHistoryIndex = selectionHistory.Count - 1;
            CommandManager.InvalidateRequerySuggested();
        }

        private ConversationExtended GetSelectionHistoryConversation(SelectionHistoryEntry entry)
        {
            return SelectedConv?.UIndex == entry.ConversationUIndex
                ? SelectedConv
                : Conversations.FirstOrDefault(conversation => conversation.UIndex == entry.ConversationUIndex);
        }

        private DialogueNodeExtended GetSelectionHistoryNode(SelectionHistoryEntry entry)
        {
            var conversation = GetSelectionHistoryConversation(entry);
            var nodes = entry.IsReply ? conversation?.ReplyList : conversation?.EntryList;
            // Use the node's property identity so inserting or deleting nodes cannot redirect history.
            return nodes?.FirstOrDefault(node => ReferenceEquals(node.NodeProp, entry.NodeProperty));
        }

        private int FindSelectionHistoryIndex(int step, int? startIndex = null)
        {
            if (Pcc == null)
            {
                return -1;
            }

            for (int index = (startIndex ?? selectionHistoryIndex) + step; index >= 0 && index < selectionHistory.Count; index += step)
            {
                if (GetSelectionHistoryNode(selectionHistory[index]) != null)
                {
                    return index;
                }
            }

            return -1;
        }

        private void NavigateSelectionHistory(int step)
        {
            NavigateToSelectionHistoryIndex(FindSelectionHistoryIndex(step));
        }

        private void SelectionHistoryMenu_Opened(object sender, RoutedEventArgs e)
        {
            var menu = (ContextMenu)sender;
            int step = Equals(menu.Tag, "Back") ? -1 : 1;
            menu.Items.Clear();
            for (int index = FindSelectionHistoryIndex(step); index >= 0 && menu.Items.Count < 10;
                 index = FindSelectionHistoryIndex(step, index))
            {
                var entry = selectionHistory[index];
                var conversation = GetSelectionHistoryConversation(entry);
                var node = GetSelectionHistoryNode(entry);
                string line = Regex.Replace(node.Line ?? string.Empty, @"\s+", " ").Trim();
                string label = $"{conversation.ConvName}: {(node.IsReply ? "Reply" : "Entry")} {node.NodeCount}";
                label += string.IsNullOrEmpty(line) ? $" (TLK {node.LineStrRef})" : $" — {line}";
                int targetIndex = index;
                menu.Items.Add(new MenuItem
                {
                    Header = new TextBlock { Text = label, MaxWidth = 500, TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = label,
                    Command = new GenericCommand(() => NavigateToSelectionHistoryIndex(targetIndex))
                });
            }
        }

        private void NavigateToSelectionHistoryIndex(int targetIndex)
        {
            if (Pcc == null || targetIndex < 0 || targetIndex >= selectionHistory.Count
                || GetSelectionHistoryNode(selectionHistory[targetIndex]) == null)
            {
                return;
            }

            var entry = selectionHistory[targetIndex];
            suppressSelectionHistory = true;
            try
            {
                if (SelectedConv?.UIndex != entry.ConversationUIndex)
                {
                    Conversations_ListBox.SelectedItem = GetSelectionHistoryConversation(entry);
                }

                var graphNode = CurrentObjects.OfType<DiagNode>()
                    .FirstOrDefault(node => ReferenceEquals(node.Node.NodeProp, entry.NodeProperty));
                if (graphNode == null)
                {
                    return;
                }

                if (!graphNode.Visible && speakerNodeFilterSpeakerId.HasValue)
                {
                    SpeakerNodeFilterOff_Click(null, null);
                }

                DialogueNode_Selected(graphNode);
                graphEditor.Camera.AnimateViewToCenterBounds(graphNode.GlobalFullBounds, false, 100);
                graphEditor.Refresh();
                selectionHistoryIndex = targetIndex;
            }
            finally
            {
                suppressSelectionHistory = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void ClearSelectionHistory()
        {
            selectionHistory.Clear();
            selectionHistoryIndex = -1;
            CommandManager.InvalidateRequerySuggested();
        }

        private DiagNode DialogueNode_SelectByIndex(int index, bool isreply = false)
        {
            if (SelectedObjects.Count > 0 && index == -1) //In this case pull up first selected object on list.
            {
                if (SelectedObjects[0] is DiagNode d)
                {
                    //Get redrawn node to keep in focus
                    var dnode = CurrentObjects.OfType<DiagNode>().FirstOrDefault(o => o.Node.NodeCount == d.Node.NodeCount && o.Node.IsReply == d.Node.IsReply);

                    if (dnode != null)
                    {
                        DialogueNode_Selected(dnode);
                        return dnode;
                    }
                }
            }
            else if (index >= 0)
            {
                var dnode = CurrentObjects.OfType<DiagNode>().FirstOrDefault(o => o.Node.NodeCount == index && o.Node.IsReply == isreply);

                if (dnode != null)
                {
                    DialogueNode_Selected(dnode);
                    return dnode;
                }
            }

            return null;
        }

        public DObj SelectGraphObjectByUid(int nodeUid, bool centerView = false)
        {
            var targetObject = CurrentObjects.FirstOrDefault(o => o.NodeUID == nodeUid);
            switch (targetObject)
            {
                case DiagNode diagNode:
                    DialogueNode_Selected(diagNode);
                    break;
                case DStart startNode:
                    foreach (var oldselection in SelectedObjects)
                    {
                        oldselection.IsSelected = false;
                    }

                    SelectedObjects.ClearEx();
                    startNode.IsSelected = true;
                    SelectedObjects.Add(startNode);
                    Start_ListBox.SelectedIndex = startNode.Order;
                    SetUIMode(3, false);
                    break;
                default:
                    return null;
            }

            if (centerView && graphEditor != null)
            {
                graphEditor.Camera.AnimateViewToCenterBounds(targetObject.GlobalFullBounds, false, 100);
                graphEditor.Refresh();
            }

            return targetObject;
        }

        public DiagNode SelectDialogueNodeByIndex(int index, bool isReply = false, bool centerView = false)
        {
            var node = index == -1
                ? DialogueNode_SelectByIndex(index, isReply)
                : SelectGraphObjectByUid(index + (isReply ? 1000 : 0), centerView) as DiagNode;

            if (index == -1 && centerView && node != null && graphEditor != null)
            {
                graphEditor.Camera.AnimateViewToCenterBounds(node.GlobalFullBounds, false, 100);
                graphEditor.Refresh();
            }

            return node;
        }

        public DiagNode SelectDialogueNodeByExportId(int exportId, bool centerView = false)
        {
            if (exportId == 0 || SelectedConv == null)
            {
                return null;
            }

            DiagNode match = CurrentObjects.OfType<DiagNode>().FirstOrDefault(dnode =>
            {
                int id = dnode.Node.ExportID != 0
                    ? dnode.Node.ExportID
                    : dnode.Node.NodeProp?.GetProp<IntProperty>("nExportID")?.Value ?? 0;
                return id == exportId;
            });

            if (match == null)
            {
                return null;
            }

            if (!SelectedConv.IsParsed)
            {
                SelectedConv.DetailedParse();
            }

            DialogueNode_Selected(match);
            if (centerView && graphEditor != null)
            {
                graphEditor.Camera.AnimateViewToCenterBounds(match.GlobalFullBounds, false, 0);
                graphEditor.Refresh();
            }

            return match;
        }

        private bool TryFocusQueuedDialogueNode()
        {
            if (!NodeExportIdQueuedForFocusing.HasValue || SelectedConv == null)
            {
                return false;
            }

            int targetExportId = NodeExportIdQueuedForFocusing.Value;
            DiagNode matched = SelectDialogueNodeByExportId(targetExportId, centerView: true);
            if (matched == null)
            {
                return false;
            }

            NodeExportIdQueuedForFocusing = null;
            int targetNodeUid = matched.NodeUID;
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (isWindowClosing || Pcc == null || SelectedConv == null)
                {
                    return;
                }

                if (CurrentObjects.OfType<DiagNode>().FirstOrDefault(o => o.NodeUID == targetNodeUid) is { } targetNode)
                {
                    graphEditor.Camera.AnimateViewToCenterBounds(targetNode.GlobalFullBounds, false, 0);
                    graphEditor.Refresh();
                }
            }));
            return true;
        }

        private void DialogueNode_Selected(DiagNode obj)
        {
            SetUIMode(2);
            foreach (var oldselection in SelectedObjects)
            {
                oldselection.IsSelected = false;
            }
            SelectedObjects.ClearEx();
            obj.IsSelected = true;
            SelectedObjects.Add(obj);

            bool wasSubscribed = ReferenceEquals(_SelectedDialogueNode, obj.Node);
            if (wasSubscribed)
            {
                obj.Node.PropertyChanged -= NodePropertyChanged;
            }
            try
            {
                ParseNodeData(obj.Node);
                MirrorDialogueNode = new DialogueNodeExtended(obj.Node);  //Setup gate before subscribing
                SelectedDialogueNode = obj.Node;
            }
            finally
            {
                if (wasSubscribed && ReferenceEquals(_SelectedDialogueNode, obj.Node))
                {
                    obj.Node.PropertyChanged += NodePropertyChanged;
                }
            }

            Node_Combo_Spkr.IsEnabled = true; //Enable/disable boxes

            Node_CB_HideSubs.IsEnabled = false;
            Node_CB_ESkippable.IsEnabled = false;
            Node_CB_RMajor.IsEnabled = false;
            Node_CB_RDefault.IsEnabled = false;
            Node_CB_RUnskippable.IsEnabled = false;
            Node_Combo_ReplyType.IsEnabled = false;

            if (Pcc.Game.IsGame3())
            {
                Node_CB_HideSubs.IsEnabled = true;
            }

            if (SelectedDialogueNode.IsReply)
            {
                Node_Text_Type.Text = "Reply Node";
                Node_Combo_Spkr.IsEnabled = false;
                Node_CB_RUnskippable.IsEnabled = true;
                Node_Combo_ReplyType.IsEnabled = true;
                if (Pcc.Game.IsGame3())
                {
                    Node_CB_RMajor.IsEnabled = true;
                    Node_CB_RDefault.IsEnabled = true;
                }
            }
            else
            {
                Node_Text_Type.Text = "Entry Node";
                Node_CB_ESkippable.IsEnabled = true;
            }

            RefreshExportLoaders();
            UpdateEmbeddedSequenceEditor();

            if (SelectedDialogueNode.FiresConditional)
                Node_Text_Cnd.Text = "Conditional: ";
            else
                Node_Text_Cnd.Text = "Bool: ";

            UpdateSelectedConnectionHighlighting();
            graphEditor?.Refresh();

            RecordSelectedNodeHistory(SelectedDialogueNode);
        }

        public void UpdateNodeSpeakerFromGraph(DialogueNodeExtended node, int speakerId)
        {
            if (node == null || SelectedConv == null || node.SpeakerIndex == speakerId)
            {
                return;
            }

            node.SpeakerIndex = speakerId;
            node.SpeakerTag = SelectedSpeakerList.FirstOrDefault(s => s.SpeakerID == speakerId);
            node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(speakerId, "nSpeakerIndex"));

            RecreateNodesToProperties(SelectedConv);
            RefreshNodeInGraph(node, persistConversation: false);
        }

        public void UpdateNodeListenerFromGraph(DialogueNodeExtended node, int listenerId)
        {
            if (node == null || SelectedConv == null || node.Listener == listenerId)
            {
                return;
            }

            node.Listener = listenerId;
            node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(listenerId, "nListenerIndex"));

            RecreateNodesToProperties(SelectedConv);
            RefreshNodeInGraph(node, persistConversation: false);
        }

        public void UpdateNodeLineStrRefFromGraph(DialogueNodeExtended node, int lineStrRef)
        {
            if (node == null || SelectedConv == null || node.LineStrRef == lineStrRef)
            {
                return;
            }

            node.LineStrRef = lineStrRef;
            node.NodeProp.Properties.AddOrReplaceProp(new StringRefProperty(lineStrRef, "srText"));

            ApplyLineStrRefChange(node);
        }

        public void SelectNodeLineStrRefFromTlkText(DiagNode graphNode)
        {
            if (graphNode?.Node is null || SelectedConv is null)
            {
                return;
            }

            EndInlineLineStrRefEdit(false);
            int? selectedStringRef = TlkStringRefSelector.SelectStringRef(this, Pcc);
            if (selectedStringRef.HasValue)
            {
                UpdateNodeLineStrRefFromGraph(graphNode.Node, selectedStringRef.Value);
            }
        }

        public void SelectGraphOutgoingLinkStrRefFromTlkText(DiagNode graphNode, int linkIndex)
        {
            if (graphNode?.Node.IsReply != false || SelectedConv == null)
            {
                return;
            }

            var replyLinks = graphNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
            if (replyLinks == null || linkIndex < 0 || linkIndex >= replyLinks.Count)
            {
                return;
            }

            EndInlineLineStrRefEdit(false);
            if (TlkStringRefSelector.SelectStringRef(this, Pcc) is not int stringRef || stringRef <= 0
                || replyLinks[linkIndex].GetProp<StringRefProperty>("srParaphrase")?.Value == stringRef)
            {
                return;
            }

            replyLinks[linkIndex].Properties.AddOrReplaceProp(new StringRefProperty(stringRef, "srParaphrase"));
            PushLocalGraphChanges(graphNode);
        }

        public void UpdateNodeExportIdFromGraph(DialogueNodeExtended node, int exportId)
        {
            if (node == null || SelectedConv == null || node.ExportID == exportId)
            {
                return;
            }

            node.ExportID = exportId;
            node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(exportId, "nExportID"));

            ApplyExportIdChange(node);
        }

        public void ToggleNodeFiresConditionalFromGraph(DialogueNodeExtended node)
        {
            if (node == null || SelectedConv == null)
            {
                return;
            }

            node.FiresConditional = !node.FiresConditional;
            node.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(node.FiresConditional, "bFireConditional"));
            node.ConditionalPlotPath = node.FiresConditional
                ? PlotDatabases.FindPlotConditionalPathByID(node.ConditionalOrBool, Pcc.Game)
                : PlotDatabases.FindPlotBoolPathByID(node.ConditionalOrBool, Pcc.Game);

            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);
            RefreshNodePlotSectionsInGraph(node);
        }

        private void ApplyLineStrRefChange(DialogueNodeExtended node)
        {
            UpdateNodeLineDerivedData(node);
            DialogueEditorExperimentsE.UpdateVOAndComment(node);

            var graphNode = CurrentObjects
                .OfType<DiagNode>()
                .FirstOrDefault(o => o.Node.NodeCount == node.NodeCount && o.Node.IsReply == node.IsReply);

            if (graphNode != null)
            {
                PushLocalGraphChanges(graphNode);
            }
            else
            {
                IsLocalUpdate = true;
                RecreateNodesToProperties(SelectedConv);
            }

            DialogueNode_SelectByIndex(node.NodeCount, node.IsReply);
            ApplySpeakerNodeHighlighting();
        }

        private void ApplyExportIdChange(DialogueNodeExtended node)
        {
            if (node == null || SelectedConv == null)
            {
                return;
            }

            node.InterpData = SelectedConv.ParseSingleNodeInterpData(node);
            node.InterpLength = node.InterpData?.GetProperty<FloatProperty>("InterpLength")?.Value ?? 0f;

            var graphNode = CurrentObjects
                .OfType<DiagNode>()
                .FirstOrDefault(o => o.Node.NodeCount == node.NodeCount && o.Node.IsReply == node.IsReply);

            if (graphNode != null)
            {
                PushLocalGraphChanges(graphNode);
            }
            else
            {
                IsLocalUpdate = true;
                RecreateNodesToProperties(SelectedConv);
            }

            DialogueNode_SelectByIndex(node.NodeCount, node.IsReply);
            ApplySpeakerNodeHighlighting();
        }

        private void RefreshNodePlotSectionsInGraph(DialogueNodeExtended node)
        {
            if (node == null)
            {
                return;
            }

            var graphNode = CurrentObjects
                .OfType<DiagNode>()
                .FirstOrDefault(o => o.Node.NodeCount == node.NodeCount && o.Node.IsReply == node.IsReply);

            if (graphNode != null)
            {
                graphNode.RefreshPlotSectionsInPlace();
                graphEditor?.Refresh();
            }

            DialogueNode_SelectByIndex(node.NodeCount, node.IsReply);
            ApplySpeakerNodeHighlighting();
        }

        private void UpdateNodeLineDerivedData(DialogueNodeExtended node)
        {
            if (node == null || Pcc == null)
            {
                return;
            }

            node.Line = GetDisplayTlkText(node.LineStrRef, Pcc);

            if (!string.Equals(node.Line, "No data", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(node.Line))
            {
                node.FaceFX_Female = $"FXA_{node.LineStrRef}_F";
                node.FaceFX_Male = $"FXA_{node.LineStrRef}_M";
            }
            else
            {
                node.FaceFX_Female = "None";
                node.FaceFX_Male = "None";
            }

            if (Pcc.Game is MEGame.LE1 or MEGame.ME1 || node.LineStrRef <= 0)
            {
                node.WwiseStream_Female = null;
                node.WwiseStream_Male = null;
                return;
            }

            ExportEntry femaleStream = null;
            ExportEntry maleStream = null;
            IMEPackage bankPackage = SelectedConv?.WwiseBank?.FileRef;
            IMEPackage[] audioPackages = bankPackage == null || ReferenceEquals(bankPackage, Pcc)
                ? [Pcc]
                : [Pcc, bankPackage];
            foreach (IMEPackage audioPackage in audioPackages)
            {
                foreach (ExportEntry exp in audioPackage.Exports)
                {
                    if (exp.ClassName != "WwiseStream")
                    {
                        continue;
                    }

                    if (femaleStream == null && ConversationExtended.MatchesWwiseStreamStrRef(exp.ObjectName.Name, node.LineStrRef, isMale: false))
                    {
                        femaleStream = exp;
                    }
                    else if (maleStream == null && ConversationExtended.MatchesWwiseStreamStrRef(exp.ObjectName.Name, node.LineStrRef, isMale: true))
                    {
                        maleStream = exp;
                    }

                    if (femaleStream != null && maleStream != null)
                    {
                        break;
                    }
                }

                if (femaleStream != null && maleStream != null)
                {
                    break;
                }
            }
            node.WwiseStream_Female = femaleStream;
            node.WwiseStream_Male = maleStream;
        }

        private void InitializeDialogueNodeDerivedData(DialogueNodeExtended node)
        {
            if (node == null || SelectedConv == null)
            {
                return;
            }

            node.SpeakerTag = SelectedConv.Speakers.FirstOrDefault(s => s.SpeakerID == node.SpeakerIndex);
            UpdateNodeLineDerivedData(node);

            int scriptIndex = node.NodeProp.GetProp<IntProperty>("nScriptIndex")?.Value ?? -1;
            int resolvedScriptIndex = scriptIndex + 1;
            if (resolvedScriptIndex >= 0 && resolvedScriptIndex < SelectedConv.ScriptList.Count)
            {
                node.Script = SelectedConv.ScriptList[resolvedScriptIndex];
            }
        }

        private void RefreshNodeInGraph(DialogueNodeExtended node, bool persistConversation = true)
        {
            if (node == null)
            {
                return;
            }

            var graphNode = CurrentObjects
                .OfType<DiagNode>()
                .FirstOrDefault(o => o.Node.NodeCount == node.NodeCount && o.Node.IsReply == node.IsReply);

            if (graphNode != null)
            {
                PushLocalGraphChanges(graphNode, persistConversation);
            }
            else if (persistConversation)
            {
                IsLocalUpdate = true;
                RecreateNodesToProperties(SelectedConv);
            }

            DialogueNode_SelectByIndex(node.NodeCount, node.IsReply);
        }

        public void BeginInlineLineStrRefEdit(DiagNode node, System.Drawing.Point editorScreenPoint, float editorWidth, float editorHeight, PointF clickOffsetInEditor)
        {
            if (node == null || graphEditor == null)
            {
                return;
            }

            EndInlineLineStrRefEdit(false);

            inlineLineStrRefNode = node;
            var editor = new System.Windows.Forms.TextBox
            {
                Text = node.Node.LineStrRef.ToString(),
                BorderStyle = System.Windows.Forms.BorderStyle.None,
                Multiline = false,
                ShortcutsEnabled = true
            };
            inlineLineStrRefEditor = editor;

            if (Settings.Global_DarkMode_Enabled)
            {
                editor.BackColor = System.Drawing.Color.FromArgb(45, 45, 48);
                editor.ForeColor = System.Drawing.Color.FromArgb(224, 224, 224);
            }

            editor.KeyDown += (_, e) =>
            {
                if (e.KeyCode == System.Windows.Forms.Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    EndInlineLineStrRefEdit(true);
                }
                else if (e.KeyCode == System.Windows.Forms.Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    EndInlineLineStrRefEdit(false);
                }
            };

            editor.LostFocus += (_, _) => EndInlineLineStrRefEdit(true);

            graphEditor.Controls.Add(editor);
            if (editor.IsDisposed || inlineLineStrRefEditor != editor)
            {
                return;
            }

            UpdateInlineLineStrRefEditorPosition(node);

            editor.BringToFront();
            editor.Focus();
            editor.SelectAll();
        }

        public void UpdateInlineLineStrRefEditorPosition(DiagNode node)
        {
            if (node == null || inlineLineStrRefEditor == null || inlineLineStrRefNode != node)
            {
                return;
            }

            Rectangle bounds = node.GetLineStrRefEditorViewBounds();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                inlineLineStrRefEditor.Visible = false;
                return;
            }

            inlineLineStrRefEditor.Visible = true;
            inlineLineStrRefEditor.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);

            float viewScale = graphEditor.Camera.ViewScale;
            float fontSize = Math.Max(AppTypography.GraphFontSize * viewScale, 1f);
            if (inlineLineStrRefEditor.Font.Size != fontSize || inlineLineStrRefEditor.Font.Unit != System.Drawing.GraphicsUnit.Pixel)
            {
                var newFont = AppTypography.CreateGraphDrawingFont(fontSize);
                var oldFont = inlineLineStrRefEditorFont;
                inlineLineStrRefEditor.Font = newFont;
                inlineLineStrRefEditorFont = newFont;
                oldFont?.Dispose();
            }
        }

        private void EndInlineLineStrRefEdit(bool commit)
        {
            if (inlineLineStrRefEditClosing)
            {
                return;
            }

            var editor = inlineLineStrRefEditor;
            if (editor == null)
            {
                return;
            }

            inlineLineStrRefEditClosing = true;
            try
            {
                string text = editor.Text;
                var node = inlineLineStrRefNode;

                if (graphEditor?.Controls.Contains(editor) == true)
                {
                    graphEditor.Controls.Remove(editor);
                }
                editor.Dispose();
                inlineLineStrRefEditorFont?.Dispose();
                inlineLineStrRefEditorFont = null;
                inlineLineStrRefEditor = null;
                inlineLineStrRefNode = null;

                if (!commit || node == null)
                {
                    if (node != null && !isWindowClosing)
                    {
                        graphEditor?.Refresh();
                        DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply);
                    }
                    else if (!isWindowClosing)
                    {
                        graphEditor?.Refresh();
                    }
                    return;
                }

                if (int.TryParse(text, out int newRef))
                {
                    bool valueChanged = node.Node.LineStrRef != newRef;
                    UpdateNodeLineStrRefFromGraph(node.Node, newRef);
                    if (!valueChanged)
                    {
                        graphEditor?.Refresh();
                        DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply);
                    }
                }
                else
                {
                    graphEditor?.Refresh();
                    DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply);
                }
            }
            finally
            {
                inlineLineStrRefEditClosing = false;
            }
        }

        /// <summary>
        /// Opens a single inline control over a specific plot field in the graph node,
        /// exactly like the TLK string ref inline editor. For FiresConditional, spawns a ComboBox dropdown.
        /// For all other fields, spawns a TextBox.
        /// </summary>
        public void BeginInlinePlotFieldEdit(DiagNode node, PlotFieldEditorInfo fieldInfo)
        {
            if (node == null || graphEditor == null || fieldInfo == null)
                return;

            EndInlinePlotFieldEdit(false);

            inlinePlotFieldNode = node;
            inlinePlotFieldInfo = fieldInfo;

            System.Windows.Forms.Control editor;

            if (fieldInfo.FieldTag == "FiresConditional")
            {
                var combo = new System.Windows.Forms.ComboBox
                {
                    DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList,
                    FlatStyle = System.Windows.Forms.FlatStyle.Flat
                };
                combo.Items.AddRange(["Bool", "Conditional"]);
                combo.SelectedIndex = node.Node.FiresConditional ? 1 : 0;

                if (Settings.Global_DarkMode_Enabled)
                {
                    combo.BackColor = System.Drawing.Color.FromArgb(45, 45, 48);
                    combo.ForeColor = System.Drawing.Color.FromArgb(224, 224, 224);
                }

                // Commit on selection change — deferred to avoid re-entrancy during ComboBox event handling
                combo.SelectedIndexChanged += (_, _) =>
                {
                    if (combo.IsHandleCreated && !combo.IsDisposed)
                        combo.BeginInvoke(() => EndInlinePlotFieldEdit(true));
                };
                combo.KeyDown += (_, e) =>
                {
                    if (e.KeyCode == System.Windows.Forms.Keys.Escape)
                    {
                        e.SuppressKeyPress = true;
                        EndInlinePlotFieldEdit(false);
                    }
                };
                combo.LostFocus += (_, _) =>
                {
                    if (combo.IsHandleCreated && !combo.IsDisposed)
                        combo.BeginInvoke(() => EndInlinePlotFieldEdit(true));
                };
                editor = combo;
            }
            else
            {
                string currentValue = fieldInfo.FieldTag switch
                {
                    "ConditionalOrBool" => node.Node.ConditionalOrBool.ToString(),
                    "ConditionalParam" => node.Node.ConditionalParam.ToString(),
                    "Transition" => node.Node.Transition.ToString(),
                    "TransitionParam" => node.Node.TransitionParam.ToString(),
                    "InterpLength" => node.Node.InterpLength.ToString("0.###", CultureInfo.InvariantCulture),
                    "ExportID" => node.Node.ExportID.ToString(),
                    "CameraIntimacy" => node.Node.CameraIntimacy.ToString(),
                    _ => ""
                };

                var textBox = new System.Windows.Forms.TextBox
                {
                    Text = currentValue,
                    BorderStyle = System.Windows.Forms.BorderStyle.None,
                    Multiline = false,
                    ShortcutsEnabled = true
                };

                if (Settings.Global_DarkMode_Enabled)
                {
                    textBox.BackColor = System.Drawing.Color.FromArgb(45, 45, 48);
                    textBox.ForeColor = System.Drawing.Color.FromArgb(224, 224, 224);
                }

                textBox.KeyDown += (_, e) =>
                {
                    if (e.KeyCode == System.Windows.Forms.Keys.Enter)
                    {
                        e.SuppressKeyPress = true;
                        EndInlinePlotFieldEdit(true);
                    }
                    else if (e.KeyCode == System.Windows.Forms.Keys.Escape)
                    {
                        e.SuppressKeyPress = true;
                        EndInlinePlotFieldEdit(false);
                    }
                };
                textBox.LostFocus += (_, _) => EndInlinePlotFieldEdit(true);
                editor = textBox;
            }

            inlinePlotFieldEditor = editor;

            graphEditor.Controls.Add(editor);
            if (editor.IsDisposed || inlinePlotFieldEditor != editor)
                return;

            UpdateInlinePlotFieldEditorPosition(node);

            editor.BringToFront();
            editor.Focus();
            if (editor is System.Windows.Forms.TextBox tb)
                tb.SelectAll();
            if (editor is System.Windows.Forms.ComboBox cb)
                cb.DroppedDown = true;
        }

        public void UpdateInlinePlotFieldEditorPosition(DiagNode node)
        {
            if (node == null || inlinePlotFieldEditor == null || inlinePlotFieldNode != node || inlinePlotFieldInfo == null)
                return;

            Rectangle bounds = node.GetPlotFieldEditorViewBounds(inlinePlotFieldInfo);
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                inlinePlotFieldEditor.Visible = false;
                return;
            }

            inlinePlotFieldEditor.Visible = true;
            inlinePlotFieldEditor.SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);

            float viewScale = graphEditor.Camera.ViewScale;
            float fontSize = Math.Max(AppTypography.GraphFontSize * viewScale, 1f);
            if (inlinePlotFieldEditor.Font.Size != fontSize || inlinePlotFieldEditor.Font.Unit != System.Drawing.GraphicsUnit.Pixel)
            {
                var newFont = AppTypography.CreateGraphDrawingFont(fontSize);
                var oldFont = inlinePlotFieldEditorFont;
                inlinePlotFieldEditor.Font = newFont;
                inlinePlotFieldEditorFont = newFont;
                oldFont?.Dispose();
            }
        }

        internal void CancelInlinePlotFieldEditForNode(DiagNode node)
        {
            if (node != null && ReferenceEquals(inlinePlotFieldNode, node))
            {
                EndInlinePlotFieldEdit(false);
            }
        }

        private void EndInlinePlotFieldEdit(bool commit)
        {
            if (inlinePlotFieldEditClosing)
                return;

            var editor = inlinePlotFieldEditor;
            if (editor == null)
                return;

            inlinePlotFieldEditClosing = true;
            try
            {
                var node = inlinePlotFieldNode;
                var fieldInfo = inlinePlotFieldInfo;

                // Read value before disposing
                string text = null;
                int comboIndex = -1;
                if (editor is System.Windows.Forms.TextBox tb)
                    text = tb.Text;
                else if (editor is System.Windows.Forms.ComboBox cb)
                    comboIndex = cb.SelectedIndex;

                if (graphEditor?.Controls.Contains(editor) == true)
                    graphEditor.Controls.Remove(editor);
                editor.Dispose();
                inlinePlotFieldEditorFont?.Dispose();
                inlinePlotFieldEditorFont = null;
                inlinePlotFieldEditor = null;
                inlinePlotFieldNode = null;
                inlinePlotFieldInfo = null;

                if (!commit || node == null || fieldInfo == null)
                {
                    if (node != null && !isWindowClosing)
                    {
                        graphEditor?.Refresh();
                        DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply);
                    }
                    return;
                }

                bool changed = false;
                bool requiresConversationRewrite = true;

                if (fieldInfo.FieldTag == "FiresConditional")
                {
                    if (comboIndex >= 0)
                    {
                        bool newFiresConditional = comboIndex == 1;
                        if (node.Node.FiresConditional != newFiresConditional)
                        {
                            node.Node.FiresConditional = newFiresConditional;
                            node.Node.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(newFiresConditional, "bFireConditional"));
                            // Refresh the plot path with the new type
                            if (newFiresConditional)
                                node.Node.ConditionalPlotPath = PlotDatabases.FindPlotConditionalPathByID(node.Node.ConditionalOrBool, Pcc.Game);
                            else
                                node.Node.ConditionalPlotPath = PlotDatabases.FindPlotBoolPathByID(node.Node.ConditionalOrBool, Pcc.Game);
                            changed = true;
                        }
                    }
                }
                else if (fieldInfo.FieldTag == "InterpLength")
                {
                    bool parsedFloat = float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out float newFloat)
                                       || float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out newFloat);
                    if (parsedFloat && node.Node.InterpData != null && Math.Abs(node.Node.InterpLength - newFloat) > 0.0001f)
                    {
                        if (ReferenceEquals(node.Node, SelectedDialogueNode) && MirrorDialogueNode != null)
                        {
                            MirrorDialogueNode.InterpLength = newFloat;
                        }
                        node.Node.InterpLength = newFloat;
                        node.Node.InterpData.WriteProperty(new FloatProperty(newFloat, "InterpLength"));
                        changed = true;
                        requiresConversationRewrite = false;
                    }
                }
                else if (int.TryParse(text, out int newValue))
                {
                    switch (fieldInfo.FieldTag)
                    {
                        case "ConditionalOrBool":
                            if (node.Node.ConditionalOrBool != newValue)
                            {
                                node.Node.ConditionalOrBool = newValue;
                                node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newValue, "nConditionalFunc"));
                                if (node.Node.FiresConditional)
                                    node.Node.ConditionalPlotPath = PlotDatabases.FindPlotConditionalPathByID(newValue, Pcc.Game);
                                else
                                    node.Node.ConditionalPlotPath = PlotDatabases.FindPlotBoolPathByID(newValue, Pcc.Game);
                                changed = true;
                            }
                            break;
                        case "ConditionalParam":
                            if (node.Node.ConditionalParam != newValue)
                            {
                                node.Node.ConditionalParam = newValue;
                                node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newValue, "nConditionalParam"));
                                changed = true;
                            }
                            break;
                        case "Transition":
                            if (node.Node.Transition != newValue)
                            {
                                node.Node.Transition = newValue;
                                node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newValue, "nStateTransition"));
                                node.Node.TransitionPlotPath = PlotDatabases.FindPlotTransitionPathByID(newValue, Pcc.Game);
                                changed = true;
                            }
                            break;
                        case "TransitionParam":
                            if (node.Node.TransitionParam != newValue)
                            {
                                node.Node.TransitionParam = newValue;
                                node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newValue, "nStateTransitionParam"));
                                changed = true;
                            }
                            break;
                        case "CameraIntimacy":
                            if (node.Node.CameraIntimacy != newValue)
                            {
                                node.Node.CameraIntimacy = newValue;
                                node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(newValue, "nCameraIntimacy"));
                                changed = true;
                            }
                            break;
                        case "ExportID":
                            if (node.Node.ExportID != newValue)
                            {
                                UpdateNodeExportIdFromGraph(node.Node, newValue);
                                return;
                            }
                            break;
                    }
                }

                if (changed)
                {
                    if (requiresConversationRewrite)
                    {
                        IsLocalUpdate = true;
                        RecreateNodesToProperties(SelectedConv);
                    }
                    RefreshNodePlotSectionsInGraph(node.Node);
                }
                else
                {
                    graphEditor?.Refresh();
                    DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply);
                }
            }
            finally
            {
                inlinePlotFieldEditClosing = false;
            }
        }

        public void PickNodePlotFromGraph(DiagNode node, bool isTransition)
        {
            if (node?.Node == null || Pcc == null || SelectedConv == null)
            {
                return;
            }

            EndInlinePlotFieldEdit(false);
            DialogueNode_SelectByIndex(node.Node.NodeCount, node.Node.IsReply);

            bool changed = false;
            if (isTransition)
            {
                int? currentId = node.Node.Transition >= 0 ? node.Node.Transition : null;
                if (!PlotPickerDialog.TryPickPlot(this, Pcc.Game, PlotRecordType.Transition, out int selectedId, out _, currentId))
                {
                    return;
                }

                if (node.Node.Transition != selectedId)
                {
                    node.Node.Transition = selectedId;
                    node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(selectedId, "nStateTransition"));
                    node.Node.TransitionPlotPath = PlotDatabases.FindPlotTransitionPathByID(selectedId, Pcc.Game);
                    changed = true;
                }
            }
            else
            {
                PlotRecordType initialType = node.Node.FiresConditional ? PlotRecordType.Conditional : PlotRecordType.Bool;
                int? currentId = node.Node.ConditionalOrBool >= 0 ? node.Node.ConditionalOrBool : null;
                if (!PlotPickerDialog.TryPickPlot(this, Pcc.Game, initialType, out int selectedId, out PlotRecordType selectedType, currentId))
                {
                    return;
                }

                bool newFiresConditional = selectedType switch
                {
                    PlotRecordType.Conditional => true,
                    PlotRecordType.Bool => false,
                    _ => node.Node.FiresConditional
                };

                if (node.Node.FiresConditional != newFiresConditional)
                {
                    node.Node.FiresConditional = newFiresConditional;
                    node.Node.NodeProp.Properties.AddOrReplaceProp(new BoolProperty(newFiresConditional, "bFireConditional"));
                    changed = true;
                }

                if (node.Node.ConditionalOrBool != selectedId || changed)
                {
                    node.Node.ConditionalOrBool = selectedId;
                    node.Node.NodeProp.Properties.AddOrReplaceProp(new IntProperty(selectedId, "nConditionalFunc"));
                    node.Node.ConditionalPlotPath = node.Node.FiresConditional
                        ? PlotDatabases.FindPlotConditionalPathByID(selectedId, Pcc.Game)
                        : PlotDatabases.FindPlotBoolPathByID(selectedId, Pcc.Game);
                    changed = true;
                }
            }

            if (changed)
            {
                IsLocalUpdate = true;
                RecreateNodesToProperties(SelectedConv);
                RefreshNodePlotSectionsInGraph(node.Node);
            }
        }

        private void DialogueNode_OpenLinkEditor(object obj)
        {
            if (SelectedObjects.FirstOrDefault() is not DiagNode node)
            {
                return;
            }

            LoadInlineLinkEditor(node);
            BottomViewportTabControl.SelectedItem = LinkEditorTab;
        }

        private void ClearInlineLinkEditor()
        {
            inlineLinkEditorNode = null;
            inlineLinkEditorNeedsSave = false;
            InlineLinkEditorLinks.ClearEx();
            InlineLinkEditor_LineText.Text = string.Empty;
        }

        private void LoadInlineLinkEditor(DiagNode node)
        {
            if (node == null)
            {
                ClearInlineLinkEditor();
                return;
            }

            if (inlineLinkEditorNeedsSave && inlineLinkEditorNode != null && inlineLinkEditorNode != node)
            {
                SaveInlineLinkEditorChanges(false);
            }

            CacheInlineLinkEditorColumnWidths();
            inlineLinkEditorNode = node;
            inlineLinkEditorIsReply = node.Node.IsReply;
            inlineLinkEditorNeedsSave = false;

            InlineLinkEditor_LineText.Text = node.Node.Line;
            BuildInlineLinkEditorColumns();
            RebuildInlineLinkEditorRows(node.Links.OrderBy(link => link.Order));
        }

        private void BuildInlineLinkEditorColumns()
        {
            while (InlineLinkEditor_DataGrid.Columns.Count > 5)
            {
                InlineLinkEditor_DataGrid.Columns.RemoveAt(5);
            }
            inlineLinkEditorColumnsAreReply = inlineLinkEditorIsReply;

            var readOnlyBrush = (System.Windows.Media.Brush)FindResource("ReadOnlyColumnTextBrush");

            var ordinalColumn = new DataGridTextColumn
            {
                Header = "#",
                Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.Ordinal)),
                Width = 30,
                IsReadOnly = true,
                Foreground = readOnlyBrush
            };
            ApplyInlineLinkEditorColumnWidth(ordinalColumn);
            InlineLinkEditor_DataGrid.Columns.Add(ordinalColumn);

            var linkColumn = new DataGridTextColumn
            {
                Header = "Link",
                Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.NodeIDLink)),
                IsReadOnly = true,
                Width = 40,
                FontWeight = FontWeights.Heavy
            };
            ApplyInlineLinkEditorColumnWidth(linkColumn);
            InlineLinkEditor_DataGrid.Columns.Add(linkColumn);

            if (!inlineLinkEditorIsReply)
            {
                var guiStrRefColumn = new DataGridTextColumn
                {
                    Header = "GUI StrRef",
                    Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.ReplyStrRef)),
                    IsReadOnly = false,
                    Width = 70,
                    FontWeight = FontWeights.Bold
                };
                ApplyInlineLinkEditorColumnWidth(guiStrRefColumn);
                InlineLinkEditor_DataGrid.Columns.Add(guiStrRefColumn);

                var choiceLineColumn = new DataGridTemplateColumn
                {
                    Header = "GUI Choice Line",
                    Width = 120
                };

                var choiceLineTemplate = new DataTemplate();
                var choiceLineTextBlock = new FrameworkElementFactory(typeof(TextBlock));
                choiceLineTextBlock.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ReplyChoiceNode.ReplyLine)));
                choiceLineTextBlock.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(ReplyChoiceNode.RCategory)) { Converter = ReplyCategoryBrushConverter });
                choiceLineTextBlock.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
                choiceLineTextBlock.SetValue(TextBlock.MarginProperty, new Thickness(2));
                choiceLineTemplate.VisualTree = choiceLineTextBlock;
                choiceLineColumn.CellTemplate = choiceLineTemplate;
                ApplyInlineLinkEditorColumnWidth(choiceLineColumn);
                InlineLinkEditor_DataGrid.Columns.Add(choiceLineColumn);

                var categoryValues = GetInlineReplyCategoryValues();
                var categoryColumn = new DataGridTemplateColumn
                {
                    Header = "GUI Category",
                    Width = 150
                };

                var cellTemplate = new DataTemplate();
                var cellTextBlock = new FrameworkElementFactory(typeof(TextBlock));
                cellTextBlock.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ReplyChoiceNode.RCategory)) { Converter = ReplyCategoryDisplayConverter });
                cellTextBlock.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(ReplyChoiceNode.RCategory)) { Converter = ReplyCategoryBrushConverter });
                cellTextBlock.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
                cellTextBlock.SetValue(TextBlock.MarginProperty, new Thickness(2));
                cellTemplate.VisualTree = cellTextBlock;
                categoryColumn.CellTemplate = cellTemplate;

                var editTemplate = new DataTemplate();
                var comboBoxFactory = new FrameworkElementFactory(typeof(ComboBox));
                comboBoxFactory.SetValue(ComboBox.ItemsSourceProperty, categoryValues);
                comboBoxFactory.SetBinding(ComboBox.SelectedItemProperty, new System.Windows.Data.Binding(nameof(ReplyChoiceNode.RCategory))
                {
                    UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged
                });

                var comboItemTemplate = new DataTemplate();
                var comboItemTextBlock = new FrameworkElementFactory(typeof(TextBlock));
                comboItemTextBlock.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Converter = ReplyCategoryDisplayConverter });
                comboItemTextBlock.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding { Converter = ReplyCategoryBrushConverter });
                comboItemTemplate.VisualTree = comboItemTextBlock;
                comboBoxFactory.SetValue(ComboBox.ItemTemplateProperty, comboItemTemplate);

                comboBoxFactory.SetValue(ComboBox.IsDropDownOpenProperty, true);
                editTemplate.VisualTree = comboBoxFactory;
                categoryColumn.CellEditingTemplate = editTemplate;

                ApplyInlineLinkEditorColumnWidth(categoryColumn);
                InlineLinkEditor_DataGrid.Columns.Add(categoryColumn);
            }

            var targetCheckColumn = new DataGridTextColumn
            {
                Header = "Target Check",
                Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.TgtFireCnd)),
                IsReadOnly = true,
                Width = 80,
                Foreground = readOnlyBrush
            };
            ApplyInlineLinkEditorColumnWidth(targetCheckColumn);
            InlineLinkEditor_DataGrid.Columns.Add(targetCheckColumn);

            var plotCheckColumn = new DataGridTextColumn
            {
                Header = "Plot Check",
                Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.TgtCondition)),
                IsReadOnly = true,
                Width = 65,
                Foreground = readOnlyBrush
            };
            ApplyInlineLinkEditorColumnWidth(plotCheckColumn);
            InlineLinkEditor_DataGrid.Columns.Add(plotCheckColumn);

            var speakerColumn = new DataGridTextColumn
            {
                Header = "Speaker",
                Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.TgtSpeaker)),
                IsReadOnly = true,
                Width = inlineLinkEditorIsReply ? 100 : 60,
                Foreground = readOnlyBrush
            };
            ApplyInlineLinkEditorColumnWidth(speakerColumn);
            InlineLinkEditor_DataGrid.Columns.Add(speakerColumn);

            var targetLineColumn = new DataGridTextColumn
            {
                Header = "Target Line",
                Binding = new System.Windows.Data.Binding(nameof(ReplyChoiceNode.TgtLine)),
                IsReadOnly = true,
                Foreground = readOnlyBrush
            };
            ApplyInlineLinkEditorColumnWidth(targetLineColumn);
            InlineLinkEditor_DataGrid.Columns.Add(targetLineColumn);

            var goToTargetColumn = new DataGridTemplateColumn
            {
                Header = "Go",
                Width = 50
            };

            var goToTargetTemplate = new DataTemplate();
            var goToTargetButton = new FrameworkElementFactory(typeof(Button));
            goToTargetButton.SetValue(Button.ContentProperty, "Go");
            goToTargetButton.SetValue(Button.MarginProperty, new Thickness(2));
            goToTargetButton.AddHandler(Button.ClickEvent, new RoutedEventHandler(InlineLinkEditor_GoToTarget_Click));
            goToTargetTemplate.VisualTree = goToTargetButton;
            goToTargetColumn.CellTemplate = goToTargetTemplate;
            ApplyInlineLinkEditorColumnWidth(goToTargetColumn);
            InlineLinkEditor_DataGrid.Columns.Add(goToTargetColumn);
        }

        private void CacheInlineLinkEditorColumnWidths()
        {
            foreach (var column in InlineLinkEditor_DataGrid.Columns.Skip(5))
            {
                if (column.Header is string header)
                {
                    inlineLinkEditorColumnWidths[GetInlineLinkEditorColumnWidthKey(header, inlineLinkEditorColumnsAreReply)] = column.Width;
                }
            }
        }

        private void ApplyInlineLinkEditorColumnWidth(DataGridColumn column)
        {
            if (column.Header is string header && inlineLinkEditorColumnWidths.TryGetValue(GetInlineLinkEditorColumnWidthKey(header, inlineLinkEditorIsReply), out DataGridLength width))
            {
                column.Width = width;
            }
        }

        private static string GetInlineLinkEditorColumnWidthKey(string header, bool isReply)
        {
            return $"{(isReply ? "Reply" : "Entry")}::{header}";
        }

        private static ReplyChoiceNode CreateLinkSectionDivider(string label)
        {
            return new ReplyChoiceNode
            {
                IsDividerRow = true,
                NodeIDLink = label,
                Ordinal = string.Empty,
                TgtFireCnd = string.Empty,
                TgtLine = string.Empty,
                TgtSpeaker = string.Empty,
                ReplyLine = string.Empty
            };
        }

        private static string GetDialogueNodeLinkLabel(DiagNode node)
        {
            return $"{(node.Node.IsReply ? "R" : "E")}{node.Node.NodeCount}";
        }

        private static int GetLinkedTargetNodeUid(DiagNode sourceNode, ReplyChoiceNode link)
        {
            return sourceNode.Node.IsReply ? link.Index : link.Index + 1000;
        }

        private ReplyChoiceNode CreateIncomingLinkRow(DiagNode sourceNode, ReplyChoiceNode sourceLink)
        {
            return new ReplyChoiceNode(sourceLink)
            {
                IsIncomingConnection = true,
                NavigationNodeUid = sourceNode.NodeUID,
                Ordinal = "In",
                NodeIDLink = GetDialogueNodeLinkLabel(sourceNode),
                TgtFireCnd = sourceNode.Node.FiresConditional ? "Conditional" : "Bool",
                TgtCondition = sourceNode.Node.ConditionalOrBool,
                TgtLine = sourceNode.Node.Line,
                TgtSpeaker = sourceNode.Node.SpeakerTag?.SpeakerName ?? "Unknown"
            };
        }

        private static ReplyChoiceNode CreateIncomingStartRow(int startOrder, int targetNodeIndex)
        {
            return new ReplyChoiceNode
            {
                IsIncomingConnection = true,
                NavigationNodeUid = 2000 + targetNodeIndex,
                Ordinal = "In",
                NodeIDLink = $"{AddOrdinal(startOrder + 1)} Start",
                TgtLine = $"Start node -> E{targetNodeIndex}",
                TgtFireCnd = string.Empty,
                TgtSpeaker = string.Empty,
                ReplyLine = string.Empty
            };
        }

        private List<ReplyChoiceNode> GetInlineEditableLinks()
        {
            return InlineLinkEditorLinks.Where(link => link.IsEditableLink).OrderBy(link => link.Order).ToList();
        }

        private List<ReplyChoiceNode> GetIncomingInlineLinkRows(DiagNode node)
        {
            List<ReplyChoiceNode> incomingRows = [];

            if (!node.Node.IsReply)
            {
                foreach (var startLink in SelectedConv.StartingList.Where(kvp => kvp.Value == node.Node.NodeCount).OrderBy(kvp => kvp.Key))
                {
                    incomingRows.Add(CreateIncomingStartRow(startLink.Key, startLink.Value));
                }
            }

            foreach (var sourceNode in CurrentObjects.OfType<DiagNode>().OrderBy(o => o.NodeUID))
            {
                foreach (var sourceLink in sourceNode.Links.OrderBy(link => link.Order))
                {
                    if (GetLinkedTargetNodeUid(sourceNode, sourceLink) == node.NodeUID)
                    {
                        incomingRows.Add(CreateIncomingLinkRow(sourceNode, sourceLink));
                    }
                }
            }

            return incomingRows;
        }

        private static int GetCloneInsertionIndex(int itemCount, CloneInsertionPosition insertionPosition)
        {
            return insertionPosition switch
            {
                CloneInsertionPosition.Top => 0,
                CloneInsertionPosition.SecondTop => Math.Min(1, itemCount),
                CloneInsertionPosition.ThirdTop => Math.Min(2, itemCount),
                CloneInsertionPosition.ThirdBottom => Math.Max(itemCount - 2, 0),
                CloneInsertionPosition.SecondBottom => Math.Max(itemCount - 1, 0),
                _ => itemCount
            };
        }

        private static int GetCloneInsertionIndex(int itemCount, int insertionIndex)
        {
            return Math.Clamp(insertionIndex, 0, itemCount);
        }

        private static string GetCloneInsertionIndexDisplayText(int insertionIndex, int itemCount)
        {
            if (insertionIndex <= 0)
            {
                return "Top";
            }

            if (insertionIndex >= itemCount)
            {
                return "Bottom";
            }

            return $"{AddOrdinal(insertionIndex + 1)} from top";
        }

        private int? PromptForCloneInsertionIndex(string promptText, int itemCount)
        {
            var dialog = new Window
            {
                Title = "Clone Node",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            int? selectedInsertionIndex = null;

            Button CreateChoiceButton(int insertionIndex)
            {
                var button = new Button
                {
                    Content = GetCloneInsertionIndexDisplayText(insertionIndex, itemCount),
                    MinWidth = 120,
                    Margin = new Thickness(6),
                    Padding = new Thickness(10, 6, 10, 6)
                };
                button.Click += (_, _) =>
                {
                    selectedInsertionIndex = insertionIndex;
                    dialog.DialogResult = true;
                };
                return button;
            }

            var promptBlock = new TextBlock
            {
                Text = promptText,
                Margin = new Thickness(18, 18, 18, 12),
                TextWrapping = TextWrapping.Wrap
            };
            promptBlock.SetResourceReference(TextBlock.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);

            var optionPanel = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 12)
            };
            for (int insertionIndex = 0; insertionIndex <= itemCount; insertionIndex++)
            {
                optionPanel.Children.Add(CreateChoiceButton(insertionIndex));
            }

            var cancelButton = new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 120,
                Margin = new Thickness(6),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var rootPanel = new StackPanel();
            rootPanel.Children.Add(promptBlock);
            rootPanel.Children.Add(optionPanel);
            rootPanel.Children.Add(cancelButton);

            dialog.Content = rootPanel;
            return dialog.ShowDialog() == true ? selectedInsertionIndex : null;
        }

        internal int? PromptForLinkInsertionIndex(string promptText, int itemCount)
        {
            return PromptForCloneInsertionIndex(promptText, itemCount);
        }

        private (bool CloneLinks, int InsertionIndex)? PromptForCloneLinksOptions(int existingOutgoingLinkCount)
        {
            var dialog = new Window
            {
                Title = "Clone Node",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            bool cloneLinks = false;
            int selectedInsertionIndex = 0;

            var promptBlock = new TextBlock
            {
                Text = "Clone links as well?",
                Margin = new Thickness(18, 18, 18, 12),
                TextWrapping = TextWrapping.Wrap
            };
            promptBlock.SetResourceReference(TextBlock.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);

            var optionHeader = new TextBlock
            {
                Text = "Insert cloned links at:",
                Margin = new Thickness(18, 0, 18, 8),
                FontWeight = FontWeights.SemiBold
            };
            optionHeader.SetResourceReference(TextBlock.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);

            var checkBoxes = new List<CheckBox>();

            CheckBox CreateOptionCheckBox(int insertionIndex)
            {
                var checkBox = new CheckBox
                {
                    Content = GetCloneInsertionIndexDisplayText(insertionIndex, existingOutgoingLinkCount),
                    Margin = new Thickness(6),
                    IsChecked = insertionIndex == 0
                };
                checkBox.Checked += (_, _) =>
                {
                    selectedInsertionIndex = insertionIndex;
                    foreach (var otherCheckBox in checkBoxes)
                    {
                        if (!ReferenceEquals(otherCheckBox, checkBox))
                        {
                            otherCheckBox.IsChecked = false;
                        }
                    }
                };
                checkBox.Unchecked += (_, _) =>
                {
                    if (checkBoxes.All(cb => cb.IsChecked != true))
                    {
                        checkBox.IsChecked = true;
                    }
                };
                checkBoxes.Add(checkBox);
                return checkBox;
            }

            var optionPanel = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 12)
            };
            for (int insertionIndex = 0; insertionIndex <= existingOutgoingLinkCount; insertionIndex++)
            {
                optionPanel.Children.Add(CreateOptionCheckBox(insertionIndex));
            }

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(12, 0, 12, 18)
            };

            var yesButton = new Button
            {
                Content = "Yes",
                MinWidth = 120,
                Margin = new Thickness(6),
                Padding = new Thickness(10, 6, 10, 6)
            };
            yesButton.Click += (_, _) =>
            {
                cloneLinks = true;
                dialog.DialogResult = true;
            };

            var noButton = new Button
            {
                Content = "No",
                MinWidth = 120,
                Margin = new Thickness(6),
                Padding = new Thickness(10, 6, 10, 6)
            };
            noButton.Click += (_, _) =>
            {
                cloneLinks = false;
                dialog.DialogResult = true;
            };

            var cancelButton = new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 120,
                Margin = new Thickness(6),
                Padding = new Thickness(10, 6, 10, 6)
            };
            cancelButton.Click += (_, _) => dialog.DialogResult = false;

            buttonPanel.Children.Add(yesButton);
            buttonPanel.Children.Add(noButton);
            buttonPanel.Children.Add(cancelButton);

            var rootPanel = new StackPanel();
            rootPanel.Children.Add(promptBlock);
            rootPanel.Children.Add(optionHeader);
            rootPanel.Children.Add(optionPanel);
            rootPanel.Children.Add(buttonPanel);

            dialog.Content = rootPanel;
            return dialog.ShowDialog() == true
                ? (cloneLinks, selectedInsertionIndex)
                : null;
        }

        internal CloneDialogueNodeOptions PromptForCloneDialogueNodeOptions(string command, DiagNode diagNode)
        {
            if (command is not "CloneReply" and not "CloneEntry" || diagNode == null)
            {
                return new CloneDialogueNodeOptions();
            }

            int maxSourceOutgoingLinkCount = diagNode.InputEdges
                .Select(edge => edge.originator)
                .OfType<DiagNode>()
                .Select(node => node.Links.Count)
                .DefaultIfEmpty(0)
                .Max();

            var cloneLinkOptions = PromptForCloneLinksOptions(maxSourceOutgoingLinkCount);
            if (!cloneLinkOptions.HasValue)
            {
                return null;
            }

            var cloneLinkOptionsValue = cloneLinkOptions.Value;
            var inputEdges = new List<DiagEdEdge>();
            bool cloneStartNode = false;
            int clonedStartInsertionIndex = 0;

            if (cloneLinkOptionsValue.Item1)
            {
                foreach (var edge in diagNode.InputEdges)
                {
                    if (edge.originator is DiagNode)
                    {
                        inputEdges.Add(edge);
                    }
                    else if (command == "CloneEntry" && edge.originator is DStart)
                    {
                        cloneStartNode = true;
                    }
                }

                if (cloneStartNode)
                {
                    int? insertionPosition = PromptForCloneInsertionIndex(
                        "Choose where the cloned start node should be inserted in the start node list.",
                        SelectedConv?.StartingList.Count ?? 0);
                    if (!insertionPosition.HasValue)
                    {
                        return null;
                    }

                    clonedStartInsertionIndex = insertionPosition.Value;
                }
            }

            return new CloneDialogueNodeOptions
            {
                CloneLinks = cloneLinkOptionsValue.Item1,
                LinkInsertionIndex = cloneLinkOptionsValue.Item2,
                CloneStartNode = cloneStartNode,
                StartInsertionIndex = clonedStartInsertionIndex,
                InputEdges = inputEdges
            };
        }

        internal DialogueLinkEditDialogResult PromptForNewEntryLinkOptions(DiagNode startNode, DiagNode endNode)
        {
            if (startNode == null || endNode == null)
            {
                return null;
            }

            string selectedTarget = $"{endNode.Node.NodeCount}: {endNode.Node.LineStrRef} {endNode.Node.Line}";
            var existingLinks = startNode.Links.OrderBy(link => link.Order).Select(link => new ReplyChoiceNode(link)).ToList();
            var tempLinks = new List<ReplyChoiceNode>(existingLinks)
            {
                new ReplyChoiceNode(endNode.Node.NodeCount, string.Empty, 663399, EReplyCategory.REPLY_CATEGORY_DEFAULT, GlobalFindStrRefbyID(663399, Pcc))
                {
                    Order = existingLinks.Count
                }
            };

            var dialog = new Window
            {
                Title = "Create Link",
                Width = 760,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);

            int selectedInsertionIndex = 0;
            int replyStrRef = 663399;
            string selectedCategory = EReplyCategory.REPLY_CATEGORY_DEFAULT.ToString();

            var rootPanel = new StackPanel { Margin = new Thickness(18) };

            var promptBlock = new TextBlock
            {
                Text = $"Choose where the new link to R{endNode.Node.NodeCount} should be inserted.",
                Margin = new Thickness(0, 0, 0, 12),
                TextWrapping = TextWrapping.Wrap
            };
            rootPanel.Children.Add(promptBlock);

            var optionHeader = new TextBlock
            {
                Text = "Insert new link at:",
                Margin = new Thickness(0, 0, 0, 8),
                FontWeight = FontWeights.SemiBold
            };
            rootPanel.Children.Add(optionHeader);

            var checkBoxes = new List<CheckBox>();
            CheckBox CreateOptionCheckBox(int insertionIndex)
            {
                var checkBox = new CheckBox
                {
                    Content = GetCloneInsertionIndexDisplayText(insertionIndex, existingLinks.Count),
                    Margin = new Thickness(6),
                    IsChecked = insertionIndex == 0
                };
                checkBox.Checked += (_, _) =>
                {
                    selectedInsertionIndex = insertionIndex;
                    foreach (var otherCheckBox in checkBoxes)
                    {
                        if (!ReferenceEquals(otherCheckBox, checkBox))
                        {
                            otherCheckBox.IsChecked = false;
                        }
                    }
                };
                checkBox.Unchecked += (_, _) =>
                {
                    if (checkBoxes.All(cb => cb.IsChecked != true))
                    {
                        checkBox.IsChecked = true;
                    }
                };
                checkBoxes.Add(checkBox);
                return checkBox;
            }

            var optionPanel = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            };
            for (int insertionIndex = 0; insertionIndex <= existingLinks.Count; insertionIndex++)
            {
                optionPanel.Children.Add(CreateOptionCheckBox(insertionIndex));
            }
            rootPanel.Children.Add(optionPanel);

            var tlkPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            tlkPanel.Children.Add(new TextBlock
            {
                Text = "Dialogue wheel TLK string reference",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var replyStrRefTextBox = new TextBox { Text = replyStrRef.ToString(CultureInfo.InvariantCulture) };
            var replyPreviewTextBlock = new TextBlock
            {
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            void UpdateReplyPreview()
            {
                if (int.TryParse(replyStrRefTextBox.Text, out int parsedStrRef) && parsedStrRef > 0)
                {
                    replyPreviewTextBlock.Text = RemoveWrappingQuotes(GlobalFindStrRefbyID(parsedStrRef, Pcc));
                }
                else
                {
                    replyPreviewTextBlock.Text = "No Data";
                }
            }
            replyStrRefTextBox.TextChanged += (_, _) => UpdateReplyPreview();
            UpdateReplyPreview();
            tlkPanel.Children.Add(TlkStringRefSelector.CreatePickerInput(dialog, Pcc, replyStrRefTextBox));
            tlkPanel.Children.Add(replyPreviewTextBlock);
            rootPanel.Children.Add(tlkPanel);

            var categoryPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
            categoryPanel.Children.Add(new TextBlock
            {
                Text = "Dialogue wheel category",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var categoryComboBox = new ComboBox();
            foreach (var category in GetInlineReplyCategoryValues())
            {
                var categoryBrush = ReplyCategoryBrushConverter.Convert(category, typeof(System.Windows.Media.Brush), null, CultureInfo.CurrentCulture) as System.Windows.Media.Brush
                    ?? System.Windows.Media.Brushes.Black;
                categoryComboBox.Items.Add(new ComboBoxItem
                {
                    Content = new TextBlock
                    {
                        Text = GetReplyCategoryDisplayText(category),
                        Foreground = categoryBrush
                    },
                    Tag = category.ToString(),
                    Foreground = categoryBrush
                });
            }
            categoryComboBox.SelectedItem = categoryComboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, selectedCategory, StringComparison.Ordinal));
            categoryPanel.Children.Add(categoryComboBox);
            rootPanel.Children.Add(categoryPanel);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var okButton = new Button
            {
                Content = "OK",
                IsDefault = true,
                MinWidth = 120,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            };
            okButton.Click += (_, _) =>
            {
                if (!int.TryParse(replyStrRefTextBox.Text, out replyStrRef) || replyStrRef <= 0)
                {
                    System.Windows.MessageBox.Show(dialog, "The string reference must be a positive whole number.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                selectedCategory = (categoryComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
                if (string.IsNullOrWhiteSpace(selectedCategory))
                {
                    System.Windows.MessageBox.Show(dialog, "Select a dialogue wheel category.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                dialog.DialogResult = true;
            };

            var cancelButton = new Button
            {
                Content = "Cancel",
                IsCancel = true,
                MinWidth = 120,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(10, 6, 10, 6)
            };
            cancelButton.Click += (_, _) => dialog.DialogResult = false;

            buttonPanel.Children.Add(okButton);
            buttonPanel.Children.Add(cancelButton);
            rootPanel.Children.Add(buttonPanel);

            dialog.Content = rootPanel;
            if (dialog.ShowDialog() != true)
            {
                return null;
            }

            return new DialogueLinkEditDialogResult(selectedTarget, replyStrRef, selectedCategory, selectedInsertionIndex);
        }

        private void CloneIncomingLinkToNode(DiagEdEdge sourceEdge, DiagNode targetNode, bool insertAtTop)
        {
            CloneIncomingLinkToNode(sourceEdge, targetNode, insertAtTop ? 0 : int.MaxValue);
        }

        private void CloneIncomingLinkToNode(DiagEdEdge sourceEdge, DiagNode targetNode, int insertionIndex)
        {
            if (sourceEdge?.originator is not DiagNode sourceNode || targetNode == null)
            {
                return;
            }

            int sourceLinkIndex = sourceNode.Outlinks.FindIndex(outlink => outlink.Edges.Contains(sourceEdge));
            if (sourceLinkIndex < 0)
            {
                return;
            }

            if (sourceNode.Node.IsReply)
            {
                var entryList = sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")
                                ?? new ArrayProperty<IntProperty>("EntryList");
                var clonedLink = sourceLinkIndex < entryList.Count
                    ? (IntProperty)entryList[sourceLinkIndex].DeepClone()
                    : new IntProperty(targetNode.NodeID);
                clonedLink.Value = targetNode.NodeID;
                entryList.Insert(GetCloneInsertionIndex(entryList.Count, insertionIndex), clonedLink);
                sourceNode.NodeProp.Properties.AddOrReplaceProp(entryList);
            }
            else
            {
                var replyList = sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")
                                ?? new ArrayProperty<StructProperty>("ReplyListNew");
                StructProperty clonedLink;
                if (sourceLinkIndex < replyList.Count)
                {
                    clonedLink = (StructProperty)replyList[sourceLinkIndex].DeepClone();
                    clonedLink.Properties.AddOrReplaceProp(new IntProperty(targetNode.NodeID - 1000, "nIndex"));
                }
                else
                {
                    clonedLink = new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                    {
                        new IntProperty(targetNode.NodeID - 1000, "nIndex"),
                        new StringRefProperty(663399, "srParaphrase"),
                        new StrProperty(string.Empty, "sParaphrase"),
                        new EnumProperty("REPLY_CATEGORY_DEFAULT", "EReplyCategory", Pcc.Game, "Category"),
                        new NoneProperty()
                    });
                }

                replyList.Insert(GetCloneInsertionIndex(replyList.Count, insertionIndex), clonedLink);
                sourceNode.NodeProp.Properties.AddOrReplaceProp(replyList);
            }
        }

        private void RebuildInlineLinkEditorRows(IEnumerable<ReplyChoiceNode> editableLinks = null, ReplyChoiceNode selectedLink = null)
        {
            if (inlineLinkEditorNode == null)
            {
                InlineLinkEditorLinks.ClearEx();
                return;
            }

            var outgoingLinks = (editableLinks ?? GetInlineEditableLinks()).OrderBy(link => link.Order).ToList();
            var incomingRows = GetIncomingInlineLinkRows(inlineLinkEditorNode);

            InlineLinkEditorLinks.ClearEx();

            if (incomingRows.Count > 0)
            {
                InlineLinkEditorLinks.Add(CreateLinkSectionDivider("Incoming"));
                foreach (var incomingRow in incomingRows)
                {
                    InlineLinkEditorLinks.Add(incomingRow);
                }
            }

            InlineLinkEditorLinks.Add(CreateLinkSectionDivider("Outgoing"));
            foreach (var outgoingLink in outgoingLinks)
            {
                ParseInlineLink(outgoingLink);
                InlineLinkEditorLinks.Add(outgoingLink);
            }

            if (selectedLink != null)
            {
                InlineLinkEditor_DataGrid.SelectedItem = InlineLinkEditorLinks.FirstOrDefault(link => ReferenceEquals(link, selectedLink));
            }
        }

        private void ParseInlineLink(ReplyChoiceNode link) => ParseInlineLink(link, inlineLinkEditorIsReply);

        private void ParseInlineLink(ReplyChoiceNode link, bool sourceNodeIsReply)
        {
            string nodePrefix = sourceNodeIsReply ? "E" : "R";
            int targetUID = sourceNodeIsReply ? link.Index : link.Index + 1000;
            link.IsIncomingConnection = false;
            link.IsDividerRow = false;
            link.NavigationNodeUid = targetUID;
            link.NodeIDLink = $"{nodePrefix}{link.Index}";
            link.ReplyLine = GetDisplayTlkText(link.ReplyStrRef, Pcc);

            var targetNode = CurrentObjects.OfType<DiagNode>().FirstOrDefault(t => t.NodeUID == targetUID);
            if (targetNode is null)
            {
                link.TgtFireCnd = "Unknown";
                link.TgtCondition = 0;
                link.TgtLine = "<target node not found>";
                link.TgtSpeaker = "Unknown";
                link.Ordinal = AddOrdinal(link.Order + 1);
                return;
            }

            link.TgtFireCnd = targetNode.Node.FiresConditional ? "Conditional" : "Bool";
            link.TgtCondition = targetNode.Node.ConditionalOrBool;
            link.TgtLine = targetNode.Node.Line;
            link.Ordinal = AddOrdinal(link.Order + 1);
            link.TgtSpeaker = targetNode.Node.SpeakerTag?.SpeakerName ?? "Unknown";
        }

        private void InlineLinkEditor_Apply_Click(object sender, RoutedEventArgs e)
        {
            SaveInlineLinkEditorChanges();
        }

        private void SaveInlineLinkEditorChanges(bool focusEditedNode = true)
        {
            if (!inlineLinkEditorNeedsSave || inlineLinkEditorNode is null)
            {
                return;
            }

            var editableLinks = GetInlineEditableLinks();
            WriteEditableLinksToNodeProperties(inlineLinkEditorNode, editableLinks);

            int nodeCount = inlineLinkEditorNode.Node.NodeCount;
            bool isReply = inlineLinkEditorNode.Node.IsReply;
            inlineLinkEditorNeedsSave = false;
            PushLocalGraphChanges(inlineLinkEditorNode);

            if (focusEditedNode)
            {
                var refreshedNode = SelectDialogueNodeByIndex(nodeCount, isReply);
                LoadInlineLinkEditor(refreshedNode);
                BottomViewportTabControl.SelectedItem = LinkEditorTab;
            }
        }

        private void InlineLinkEditor_Delete_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ReplyChoiceNode { IsEditableLink: true } link)
            {
                InlineLinkEditor_DataGrid.SelectedItem = link;
                InlineLinkEditorLinks.Remove(link);
                ReOrderInlineLinkEditorLinks();
                inlineLinkEditorNeedsSave = true;
            }
        }

        private void InlineLinkEditor_Clone_Click(object sender, RoutedEventArgs e)
        {
            if (InlineLinkEditor_DataGrid.SelectedItem is not ReplyChoiceNode { IsEditableLink: true } selectedLink)
            {
                return;
            }

            var editableLinks = GetInlineEditableLinks();
            editableLinks.Add(new ReplyChoiceNode(selectedLink) { Order = editableLinks.Count });
            RebuildInlineLinkEditorRows(editableLinks, selectedLink);
            inlineLinkEditorNeedsSave = true;
        }

        private void InlineLinkEditor_Move_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ReplyChoiceNode { IsEditableLink: true } selectedLink)
            {
                InlineLinkEditor_DataGrid.SelectedItem = selectedLink;
            }

            if (InlineLinkEditor_DataGrid.SelectedIndex < 0 || sender is not Button button || button.CommandParameter is not string direction)
            {
                return;
            }

            if (InlineLinkEditor_DataGrid.SelectedItem is not ReplyChoiceNode { IsEditableLink: true } moveLink)
            {
                return;
            }

            var editableLinks = GetInlineEditableLinks();
            int moveLinkID = editableLinks.IndexOf(moveLink);
            if ((moveLinkID == 0 && direction is "Up" or "Top") || (moveLinkID >= editableLinks.Count - 1 && direction is "Down" or "Bottom"))
            {
                return;
            }

            int numSwaps = direction switch
            {
                "Top" => moveLinkID,
                "Bottom" => editableLinks.Count - 1 - moveLinkID,
                _ => 1
            };

            int swapDir = direction is "Up" or "Top" ? -1 : 1;
            for (int i = 0; Math.Abs(i) < numSwaps; i += swapDir)
            {
                ReplyChoiceNode moveNode = editableLinks[moveLinkID];
                ReplyChoiceNode swapNode = editableLinks[moveLinkID + i + swapDir];
                (moveNode.Order, swapNode.Order) = (swapNode.Order, moveNode.Order);
            }

            ReOrderInlineLinkEditorLinks();
            inlineLinkEditorNeedsSave = true;
        }

        private void InlineLinkEditor_Edit_Click(object sender, RoutedEventArgs e)
        {
            EditInlineSelectedLink();
        }

        private void InlineLinkEditor_GoToTarget_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ReplyChoiceNode { HasNavigationTarget: true } targetLink)
            {
                InlineLinkEditor_DataGrid.SelectedItem = targetLink;
                SelectGraphObjectByUid(targetLink.NavigationNodeUid, centerView: true);
                BottomViewportTabControl.SelectedItem = LinkEditorTab;
            }
        }

        private void InlineLinkEditor_DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            EditInlineSelectedLink();
        }

        private void EditInlineSelectedLink()
        {
            if (InlineLinkEditor_DataGrid.SelectedItem is not ReplyChoiceNode { IsEditableLink: true } editLink)
            {
                return;
            }

            var editableLinks = GetInlineEditableLinks();
            if (!TryEditDialogueLink(editLink, inlineLinkEditorIsReply, editableLinks))
            {
                return;
            }

            ParseInlineLink(editLink);
            ReOrderInlineLinkEditorLinks(editLink);
            inlineLinkEditorNeedsSave = true;
            SaveInlineLinkEditorChanges(focusEditedNode: false);
        }

        public void EditGraphOutgoingLink(DiagNode node, int linkIndex)
        {
            if (node == null || linkIndex < 0 || linkIndex >= node.Links.Count)
            {
                return;
            }

            DialogueNode_Selected(node);

            var editLink = node.Links[linkIndex];
            var editableLinks = node.Links.OrderBy(link => link.Order).ToList();
            if (!TryEditDialogueLink(editLink, node.Node.IsReply, editableLinks))
            {
                return;
            }

            WriteEditableLinksToNodeProperties(node, editableLinks);
            PushLocalGraphChanges(node);

            if (inlineLinkEditorNode?.NodeUID == node.NodeUID)
            {
                LoadInlineLinkEditor(node);
                BottomViewportTabControl.SelectedItem = LinkEditorTab;
            }
        }

        private bool TryEditDialogueLink(ReplyChoiceNode editLink, bool sourceNodeIsReply, IList<ReplyChoiceNode> editableLinks)
        {
            if (editLink is not { IsEditableLink: true })
            {
                return false;
            }

            if (editableLinks == null || !editableLinks.Contains(editLink))
            {
                editableLinks = [editLink];
            }

            foreach (var link in editableLinks)
            {
                ParseInlineLink(link, sourceNodeIsReply);
            }

            var links = new List<string>();
            int currentTarget = editLink.Index;
            if (sourceNodeIsReply)
            {
                foreach (var entry in SelectedConv.EntryList)
                {
                    links.Add($"{entry.NodeCount}: {entry.LineStrRef} {entry.Line}");
                }
            }
            else
            {
                foreach (var entry in SelectedConv.ReplyList)
                {
                    links.Add($"{entry.NodeCount}: {entry.LineStrRef} {entry.Line}");
                }
            }

            string currentSelection = currentTarget >= 0 && currentTarget < links.Count ? links[currentTarget] : links.FirstOrDefault();
            if (currentSelection is null)
            {
                return false;
            }

            if (!DialogueLinkEditDialog.TryEditLink(
                    this,
                    Pcc,
                    links,
                    currentSelection,
                    editableLinks.Select(link => DialogueLinkEditDialog.CreateOrderDisplayItem(link, sourceNodeIsReply)),
                    editableLinks.IndexOf(editLink),
                    !sourceNodeIsReply,
                    editLink.ReplyStrRef,
                    id => GlobalFindStrRefbyID(id, Pcc),
                    GetInlineReplyCategoryValues().Select(v => v.ToString()),
                    editLink.RCategory.ToString(),
                    out var dialogResult))
            {
                return false;
            }

            editLink.Index = links.FindIndex(dialogResult.SelectedTarget.Equals);
            if (!sourceNodeIsReply)
            {
                editLink.ReplyStrRef = dialogResult.ReplyStrRef;
                editLink.RCategory = Enums.Parse<EReplyCategory>(dialogResult.SelectedCategory);
            }

            MoveEditableLinkToOrder(editableLinks, editLink, dialogResult.SelectedOrder);

            return true;
        }

        internal static void MoveEditableLinkToOrder(IList<ReplyChoiceNode> editableLinks, ReplyChoiceNode editedLink, int targetOrder)
        {
            if (editableLinks == null || editedLink == null || editableLinks.Count == 0)
            {
                return;
            }

            var orderedLinks = editableLinks.OrderBy(link => link.Order).ToList();
            int currentIndex = orderedLinks.IndexOf(editedLink);
            if (currentIndex < 0)
            {
                return;
            }

            targetOrder = Math.Clamp(targetOrder, 0, orderedLinks.Count - 1);
            if (currentIndex != targetOrder)
            {
                orderedLinks.RemoveAt(currentIndex);
                orderedLinks.Insert(targetOrder, editedLink);
            }

            for (int i = 0; i < orderedLinks.Count; i++)
            {
                orderedLinks[i].Order = i;
                orderedLinks[i].Ordinal = AddOrdinal(i + 1);
            }
        }

        internal static string BuildLinkOrderDisplayText(ReplyChoiceNode link, bool sourceNodeIsReply)
        {
            if (link == null)
            {
                return string.Empty;
            }

            string summary = sourceNodeIsReply
                ? link.TgtLine
                : $"{link.ReplyStrRef} {link.ReplyLine}";

            string categoryLabel = null;
            if (!sourceNodeIsReply)
            {
                categoryLabel = $"{GetReplyCategoryAcronym(link.RCategory)} - {GetReplyCategoryDisplayText(link.RCategory)}";
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = link.TgtLine;
            }

            if (string.IsNullOrWhiteSpace(summary))
            {
                summary = link.NodeIDLink;
            }

            summary = Regex.Replace(summary ?? string.Empty, @"\s+", " ").Trim();
            return string.IsNullOrWhiteSpace(categoryLabel)
                ? $"{AddOrdinal(link.Order + 1)} - {link.NodeIDLink}: {summary}"
                : $"{AddOrdinal(link.Order + 1)} - {link.NodeIDLink} [{categoryLabel}]: {summary}";
        }

        public static string GetReplyCategoryAcronym(EReplyCategory category)
        {
            return category switch
            {
                EReplyCategory.REPLY_CATEGORY_DEFAULT => "D",
                EReplyCategory.REPLY_CATEGORY_AGREE => "A",
                EReplyCategory.REPLY_CATEGORY_DISAGREE => "DI",
                EReplyCategory.REPLY_CATEGORY_FRIENDLY => "F",
                EReplyCategory.REPLY_CATEGORY_HOSTILE => "H",
                EReplyCategory.REPLY_CATEGORY_INVESTIGATE => "I",
                EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT => "RI",
                EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT => "PI",
                _ => "D"
            };
        }

        private void WriteEditableLinksToNodeProperties(DiagNode node, IEnumerable<ReplyChoiceNode> editableLinks)
        {
            if (node == null)
            {
                return;
            }

            var orderedLinks = editableLinks?.OrderBy(link => link.Order).ToList() ?? [];
            if (node.Node.IsReply)
            {
                node.NodeProp.Properties.AddOrReplaceProp(new ArrayProperty<IntProperty>(orderedLinks.Select(link => new IntProperty(link.Index)), "EntryList"));
            }
            else
            {
                node.NodeProp.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(orderedLinks.Select(link =>
                    new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                    {
                        new IntProperty(link.Index, "nIndex"),
                        new StringRefProperty(link.ReplyStrRef, "srParaphrase"),
                        new StrProperty("", "sParaphrase"),
                        new EnumProperty(link.RCategory.ToString(), "EReplyCategory", Pcc.Game, "Category"),
                        new NoneProperty()
                    })
                ), "ReplyListNew"));

                var interruptLink = orderedLinks.FirstOrDefault(link => link.RCategory is EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT
                    or EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT);
                if (interruptLink != null)
                {
                    EnsureInterruptTrackForReplyCategory(node.Node, interruptLink.RCategory.ToString());
                }
            }
        }

        private void ReOrderInlineLinkEditorLinks(ReplyChoiceNode selectedLink = null)
        {
            var editableLinks = GetInlineEditableLinks().OrderBy(link => link.Order).ToList();
            int order = 0;
            foreach (var link in editableLinks)
            {
                link.Order = order;
                link.Ordinal = AddOrdinal(link.Order + 1);
                order++;
            }

            RebuildInlineLinkEditorRows(editableLinks, selectedLink);
            InlineLinkEditor_DataGrid.Items.Refresh();
        }

        private void InlineLinkEditor_DataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction == DataGridEditAction.Cancel)
            {
                return;
            }

            DiagNode expectedNode = inlineLinkEditorNode;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (isWindowClosing || Pcc == null || expectedNode == null || !ReferenceEquals(inlineLinkEditorNode, expectedNode))
                {
                    return;
                }

                if (e.Row.Item is ReplyChoiceNode link)
                {
                    if (!link.IsEditableLink)
                    {
                        return;
                    }

                    ParseInlineLink(link);
                    inlineLinkEditorNeedsSave = true;
                    ReOrderInlineLinkEditorLinks(link);
                    SaveInlineLinkEditorChanges(focusEditedNode: false);
                }
            }), DispatcherPriority.Background);
        }

        private EReplyCategory[] GetInlineReplyCategoryValues()
        {
            if (Pcc.Game.IsGame1())
            {
                return new[]
                {
                    EReplyCategory.REPLY_CATEGORY_DEFAULT,
                    EReplyCategory.REPLY_CATEGORY_AGREE,
                    EReplyCategory.REPLY_CATEGORY_DISAGREE,
                    EReplyCategory.REPLY_CATEGORY_FRIENDLY,
                    EReplyCategory.REPLY_CATEGORY_HOSTILE,
                    EReplyCategory.REPLY_CATEGORY_INVESTIGATE,
                };
            }

            return Enums.GetValues<EReplyCategory>();
        }

        private sealed class ReplyCategoryToBrushConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                var category = value is EReplyCategory eReplyCategory ? eReplyCategory : EReplyCategory.REPLY_CATEGORY_DEFAULT;
                var color = category switch
                {
                    EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT => DObj.paraintColor,
                    EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT => DObj.renintColor,
                    EReplyCategory.REPLY_CATEGORY_AGREE => DObj.agreeColor,
                    EReplyCategory.REPLY_CATEGORY_DISAGREE => DObj.disagreeColor,
                    EReplyCategory.REPLY_CATEGORY_FRIENDLY => DObj.friendlyColor,
                    EReplyCategory.REPLY_CATEGORY_HOSTILE => DObj.hostileColor,
                    _ => DObj.connectionColor
                };

                return new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            {
                throw new NotSupportedException();
            }
        }

        private sealed class ReplyCategoryToDisplayConverter : System.Windows.Data.IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                var category = value is EReplyCategory eReplyCategory ? eReplyCategory : EReplyCategory.REPLY_CATEGORY_DEFAULT;
                return GetReplyCategoryDisplayText(category);
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            {
                throw new NotSupportedException();
            }
        }

        internal DialogueNodeExtended CloneDialogueNodeInPlace(string command, CloneDialogueNodeOptions cloneOptions = null)
        {
            if (command == "AddReply")
            {
                AddDialogueNodeInPlace(isReply: true);
                return SelectedDialogueNode;
            }

            if (command == "AddAutoContinueReply")
            {
                AddDialogueNodeInPlace(isReply: true, lineStrRef: 599768, replyType: EReplyTypes.REPLY_AUTOCONTINUE);
                return SelectedDialogueNode;
            }

            if (command == "AddEntry")
            {
                AddDialogueNodeInPlace(isReply: false);
                return SelectedDialogueNode;
            }

            if (command == "AddNoDataEntry")
            {
                AddDialogueNodeInPlace(isReply: false, lineStrRef: 599754, entrySpeakerIndex: -1, entryListenerIndex: -2);
                return SelectedDialogueNode;
            }

            if (SelectedConv == null || SelectedDialogueNode == null || SelectedObjects.Count is 0 || SelectedObjects[0] is not DiagNode diagNode)
            {
                return null;
            }

            float newX = diagNode.OffsetX + 100;
            float newY = diagNode.OffsetY + 150;
            int newIndex = 0;

            DiagNode node = null;
            bool isReply = false;
            bool insertedMidList = false;
            bool cloneLinks = false;
            int clonedLinkInsertionIndex = 0;
            bool cloneStartNode = false;
            int clonedStartInsertionIndex = 0;
            List<DiagEdEdge> inputEdges = [];
            SpeakerExtended replacementSpeaker = null;
            int? nodeInsertionIndex = null;
            if (command is "CloneReply" or "CloneEntry")
            {
                cloneOptions ??= PromptForCloneDialogueNodeOptions(command, diagNode);
                if (cloneOptions == null)
                {
                    return null;
                }

                if (cloneOptions.CloneLinks)
                {
                    cloneLinks = true;
                    clonedLinkInsertionIndex = cloneOptions.LinkInsertionIndex;
                    cloneStartNode = cloneOptions.CloneStartNode;
                    clonedStartInsertionIndex = cloneOptions.StartInsertionIndex;
                    inputEdges = cloneOptions.InputEdges ?? [];
                }

                replacementSpeaker = cloneOptions.ReplacementSpeaker;
                nodeInsertionIndex = cloneOptions.NodeInsertionIndex;
            }

            // Snapshot incoming edge source link indices before any mutation or graph rebuild.
            var incomingLinksBySource = new Dictionary<DiagNode, List<int>>();
            if (cloneLinks)
            {
                foreach (var inputEdge in inputEdges)
                {
                    if (inputEdge?.originator is DiagNode sourceNode)
                    {
                        int sourceLinkIndex = sourceNode.Outlinks.FindIndex(outlink => outlink.Edges.Contains(inputEdge));
                        if (sourceLinkIndex >= 0)
                        {
                            if (!incomingLinksBySource.TryGetValue(sourceNode, out var linkIndices))
                            {
                                linkIndices = [];
                                incomingLinksBySource[sourceNode] = linkIndices;
                            }
                            linkIndices.Add(sourceLinkIndex);
                        }
                    }
                }
            }

            IsLocalUpdate = true;
            panToSelection = false;
            graphEditor.Enabled = false;
            graphEditor.UseWaitCursor = true;
            try
            {
                if (command == "CloneReply")
                {
                    isReply = true;
                    int originalReplyCount = SelectedConv.ReplyList.Count;
                    newIndex = GetCloneInsertionIndex(originalReplyCount, nodeInsertionIndex ?? originalReplyCount);
                    insertedMidList = newIndex < originalReplyCount;
                    var replyprop = SelectedConv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList")
                                    ?? new ArrayProperty<StructProperty>("m_ReplyList");
                    string typeName = "BioDialogReplyNode";
                    PropertyCollection props = new();
                    foreach (var op in SelectedDialogueNode.NodeProp.Properties)
                    {
                        if (!cloneLinks && op.Name.Name == "EntryList")
                        {
                            props.AddOrReplaceProp(new ArrayProperty<IntProperty>(op.Name));
                            continue;
                        }
                        props.AddOrReplaceProp(op.DeepClone());
                    }
                    props.AddOrReplaceProp(new NoneProperty());
                    replyprop.Insert(newIndex, new StructProperty(typeName, props));
                    var nodeExtended = SelectedConv.ParseSingleLine(replyprop[newIndex], newIndex, isReply, TLKLookup);
                    nodeExtended.InterpData = SelectedDialogueNode.InterpData;
                    nodeExtended.InterpLength = SelectedDialogueNode.InterpLength;
                    nodeExtended.Line = SelectedDialogueNode.Line;
                    nodeExtended.SpeakerIndex = replacementSpeaker?.SpeakerID ?? SelectedDialogueNode.SpeakerIndex;
                    nodeExtended.SpeakerTag = replacementSpeaker ?? SelectedDialogueNode.SpeakerTag;
                    nodeExtended.WwiseStream_Female = SelectedDialogueNode.WwiseStream_Female;
                    nodeExtended.WwiseStream_Male = SelectedDialogueNode.WwiseStream_Male;
                    nodeExtended.FaceFX_Female = SelectedDialogueNode.FaceFX_Female;
                    nodeExtended.FaceFX_Male = SelectedDialogueNode.FaceFX_Male;
                    SelectedConv.ReplyList.Insert(newIndex, nodeExtended);
                    if (insertedMidList)
                    {
                        ShiftConversationLinksForInsertedNode(insertedNodeIsReply: true, newIndex);
                    }
                    ReindexConversationNodeCounts();
                    RecreateNodesToProperties(SelectedConv, pushtofile: false);
                    node = new DiagNodeReply(this, SelectedConv.ReplyList[newIndex], newX, newY, graphEditor);
                }
                else if (command == "CloneEntry")
                {
                    int originalEntryCount = SelectedConv.EntryList.Count;
                    newIndex = GetCloneInsertionIndex(originalEntryCount, nodeInsertionIndex ?? originalEntryCount);
                    insertedMidList = newIndex < originalEntryCount;
                    var entryprop = SelectedConv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_EntryList")
                                    ?? new ArrayProperty<StructProperty>("m_EntryList");
                    string typeName = "BioDialogEntryNode";
                    PropertyCollection props = new();
                    foreach (var op in SelectedDialogueNode.NodeProp.Properties)
                    {
                        if (!cloneLinks && op.Name.Name == "ReplyListNew")
                        {
                            props.AddOrReplaceProp(new ArrayProperty<StructProperty>(op.Name));
                            continue;
                        }
                        props.AddOrReplaceProp(op.DeepClone());
                    }
                    if (replacementSpeaker != null)
                    {
                        props.AddOrReplaceProp(new IntProperty(replacementSpeaker.SpeakerID, "nSpeakerIndex"));
                    }
                    props.AddOrReplaceProp(new NoneProperty());
                    entryprop.Insert(newIndex, new StructProperty(typeName, props));
                    var nodeExtended = SelectedConv.ParseSingleLine(entryprop[newIndex], newIndex, isReply, TLKLookup);
                    nodeExtended.InterpData = SelectedDialogueNode.InterpData;
                    nodeExtended.InterpLength = SelectedDialogueNode.InterpLength;
                    nodeExtended.Line = SelectedDialogueNode.Line;
                    nodeExtended.SpeakerIndex = replacementSpeaker?.SpeakerID ?? SelectedDialogueNode.SpeakerIndex;
                    nodeExtended.SpeakerTag = replacementSpeaker ?? SelectedDialogueNode.SpeakerTag;
                    nodeExtended.WwiseStream_Female = SelectedDialogueNode.WwiseStream_Female;
                    nodeExtended.WwiseStream_Male = SelectedDialogueNode.WwiseStream_Male;
                    nodeExtended.FaceFX_Female = SelectedDialogueNode.FaceFX_Female;
                    nodeExtended.FaceFX_Male = SelectedDialogueNode.FaceFX_Male;
                    SelectedConv.EntryList.Insert(newIndex, nodeExtended);
                    if (insertedMidList)
                    {
                        ShiftConversationLinksForInsertedNode(insertedNodeIsReply: false, newIndex);
                    }
                    ReindexConversationNodeCounts();
                    RecreateNodesToProperties(SelectedConv, pushtofile: false);
                    node = new DiagNodeEntry(this, SelectedConv.EntryList[newIndex], newX, newY, graphEditor);
                }
                if (node == null)
                {
                    return null;
                }

                AddDialogueNodeToGraphInPlace(node, new PointF(newX, newY), centerView: false);

                if (cloneLinks)
                {
                    using var suppressedPackageUpdates = SuppressPackageUpdates();
                    foreach ((DiagNode sourceNode, List<int> sourceLinkIndices) in incomingLinksBySource)
                    {
                        if (sourceNode.Node.IsReply)
                        {
                            var entryList = sourceNode.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList")
                                            ?? new ArrayProperty<IntProperty>("EntryList");
                            var clonedItems = new List<IntProperty>(sourceLinkIndices.Count);
                            foreach (int sourceLinkIndex in sourceLinkIndices)
                            {
                                var clonedLink = sourceLinkIndex < entryList.Count
                                    ? (IntProperty)entryList[sourceLinkIndex].DeepClone()
                                    : new IntProperty(node.NodeID);
                                clonedLink.Value = node.NodeID;
                                clonedItems.Add(clonedLink);
                            }
                            int baseInsertIdx = GetCloneInsertionIndex(entryList.Count, clonedLinkInsertionIndex);
                            for (int i = 0; i < clonedItems.Count; i++)
                            {
                                entryList.Insert(baseInsertIdx + i, clonedItems[i]);
                            }
                            sourceNode.NodeProp.Properties.AddOrReplaceProp(entryList);
                        }
                        else
                        {
                            var replyList = sourceNode.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew")
                                            ?? new ArrayProperty<StructProperty>("ReplyListNew");
                            var clonedItems = new List<StructProperty>(sourceLinkIndices.Count);
                            foreach (int sourceLinkIndex in sourceLinkIndices)
                            {
                                StructProperty clonedLink;
                                if (sourceLinkIndex < replyList.Count)
                                {
                                    clonedLink = (StructProperty)replyList[sourceLinkIndex].DeepClone();
                                    clonedLink.Properties.AddOrReplaceProp(new IntProperty(node.NodeID - 1000, "nIndex"));
                                }
                                else
                                {
                                    clonedLink = new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                                    {
                                        new IntProperty(node.NodeID - 1000, "nIndex"),
                                        new StringRefProperty(663399, "srParaphrase"),
                                        new StrProperty(string.Empty, "sParaphrase"),
                                        new EnumProperty("REPLY_CATEGORY_DEFAULT", "EReplyCategory", Pcc.Game, "Category"),
                                        new NoneProperty()
                                    });
                                }
                                clonedItems.Add(clonedLink);
                            }
                            int baseInsertIdx = GetCloneInsertionIndex(replyList.Count, clonedLinkInsertionIndex);
                            for (int i = 0; i < clonedItems.Count; i++)
                            {
                                replyList.Insert(baseInsertIdx + i, clonedItems[i]);
                            }
                            sourceNode.NodeProp.Properties.AddOrReplaceProp(replyList);
                        }

                        if (!insertedMidList)
                        {
                            PushLocalGraphChanges(sourceNode, persistConversation: false);
                        }
                    }

                    if (insertedMidList)
                    {
                        RebuildGraphInPlace(rebuildStarts: !isReply);
                    }

                    RecreateNodesToProperties(SelectedConv);

                    if (cloneStartNode)
                    {
                        AddStartNodeForEntry(newIndex, clonedStartInsertionIndex);
                    }
                }
                else
                {
                    if (insertedMidList)
                    {
                        RebuildGraphInPlace(rebuildStarts: !isReply);
                    }
                    PushConvoToFile(SelectedConv);
                }

                DialogueNode_SelectByIndex(newIndex, isReply);
            }
            finally
            {
                graphEditor.Enabled = true;
                graphEditor.UseWaitCursor = false;
            }

            if (node != null)
            {
                graphEditor.Camera.AnimateViewToCenterBounds(node.GlobalFullBounds, false, 500);
            }

            return node?.Node;
        }

        private void DialogueNode_Add(object obj)
        {
            if (obj is string command)
            {
                CloneDialogueNodeInPlace(command);
            }
        }
        private void DialogueNode_DeleteLinks(object obj)
        {
            if (SelectedDialogueNode == null || SelectedConv == null)
            {
                return;
            }

            DiagNode selectedGraphNode = SelectedObjects.OfType<DiagNode>()
                .FirstOrDefault(node => ReferenceEquals(node.Node, SelectedDialogueNode))
                ?? CurrentObjects.OfType<DiagNode>()
                    .FirstOrDefault(node => ReferenceEquals(node.Node, SelectedDialogueNode));
            if (selectedGraphNode == null)
            {
                return;
            }

            var removalsBySource = new Dictionary<DiagNode, HashSet<int>>();

            void AddRemoval(DiagNode source, int linkIndex)
            {
                if (source == null || linkIndex < 0)
                {
                    return;
                }

                if (!removalsBySource.TryGetValue(source, out HashSet<int> linkIndices))
                {
                    linkIndices = [];
                    removalsBySource[source] = linkIndices;
                }
                linkIndices.Add(linkIndex);
            }

            for (int i = 0; i < selectedGraphNode.Outlinks.Count; i++)
            {
                if (selectedGraphNode.Outlinks[i].Links.Count > 0)
                {
                    AddRemoval(selectedGraphNode, i);
                }
            }

            foreach (DiagEdEdge inputEdge in selectedGraphNode.InputEdges.Distinct().ToArray())
            {
                if (inputEdge.originator is DiagNode source)
                {
                    AddRemoval(source, source.FindOutlinkIndex(inputEdge));
                }
            }

            foreach ((DiagNode source, HashSet<int> linkIndices) in removalsBySource)
            {
                source.RemoveOutlinks(linkIndices);
            }

            if (inlineLinkEditorNode?.NodeUID == selectedGraphNode.NodeUID)
            {
                LoadInlineLinkEditor(selectedGraphNode);
            }
        }

        private void CopyOutgoingConnections_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedObjects.FirstOrDefault() is not DiagNode selectedNode)
            {
                return;
            }

            copiedOutgoingConnectionsAreReplyNode = selectedNode.Node.IsReply;
            copiedOutgoingConnections = selectedNode.Links
                .OrderBy(link => link.Order)
                .Select(link => new ReplyChoiceNode(link) { Order = link.Order })
                .ToList();

            StatusBar_OtherText.Text = $"Copied {copiedOutgoingConnections.Count} outgoing connection(s).";
        }

        private void PasteOutgoingConnections_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedConv == null || Pcc == null || SelectedObjects.FirstOrDefault() is not DiagNode selectedNode)
            {
                return;
            }

            if (copiedOutgoingConnections == null)
            {
                MessageBox.Show("No outgoing connections have been copied yet.", "Dialogue Editor");
                return;
            }

            if (copiedOutgoingConnectionsAreReplyNode != selectedNode.Node.IsReply)
            {
                MessageBox.Show("Outgoing connections can only be pasted onto the same node type.", "Dialogue Editor");
                return;
            }

            int targetListCount = selectedNode.Node.IsReply ? SelectedConv.EntryList.Count : SelectedConv.ReplyList.Count;
            var validLinks = copiedOutgoingConnections
                .Where(link => link.Index >= 0 && link.Index < targetListCount)
                .ToList();
            int skippedCount = copiedOutgoingConnections.Count - validLinks.Count;
            if (copiedOutgoingConnections.Count > 0 && validLinks.Count == 0)
            {
                MessageBox.Show("None of the copied outgoing connections point to a valid node in this conversation.", "Dialogue Editor");
                return;
            }

            if (selectedNode.Node.IsReply)
            {
                selectedNode.NodeProp.Properties.AddOrReplaceProp(new ArrayProperty<IntProperty>(validLinks.Select(link => new IntProperty(link.Index)), "EntryList"));
            }
            else
            {
                selectedNode.NodeProp.Properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(validLinks.Select(link =>
                    new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                    {
                        new IntProperty(link.Index, "nIndex"),
                        new StringRefProperty(link.ReplyStrRef, "srParaphrase"),
                        new StrProperty(link.Paraphrase ?? string.Empty, "sParaphrase"),
                        new EnumProperty(link.RCategory.ToString(), "EReplyCategory", Pcc.Game, "Category"),
                        new NoneProperty()
                    })
                ), "ReplyListNew"));

                var interruptLink = validLinks.FirstOrDefault(link => link.RCategory is EReplyCategory.REPLY_CATEGORY_PARAGON_INTERRUPT
                    or EReplyCategory.REPLY_CATEGORY_RENEGADE_INTERRUPT);
                if (interruptLink != null)
                {
                    EnsureInterruptTrackForReplyCategory(selectedNode.Node, interruptLink.RCategory.ToString());
                }
            }

            PushLocalGraphChanges(selectedNode);
            LoadInlineLinkEditor(selectedNode);
            BottomViewportTabControl.SelectedItem = LinkEditorTab;
            StatusBar_OtherText.Text = skippedCount > 0
                ? $"Pasted {validLinks.Count} outgoing connection(s) ({skippedCount} out-of-range skipped)."
                : $"Pasted {validLinks.Count} outgoing connection(s).";
        }
        private void DialogueNode_Delete(object obj)
        {
            if (SelectedDialogueNode == null || SelectedConv == null)
            {
                return;
            }

            //Warn
            var wdlg = MessageBox.Show("Do you want to remove this dialogue node?", "Warning", MessageBoxButton.OKCancel);
            if (wdlg == MessageBoxResult.Cancel)
                return;

            if (SelectedDialogueNode.IsReply == false && SelectedConv.EntryList.Count <= 1)
            {
                MessageBox.Show("Each conversation must have a minimum of one entry node.", "Warning", MessageBoxButton.OK);
                return;
            }

            var deleteNode = SelectedDialogueNode;
            var deleteGraphNode = CurrentObjects.OfType<DiagNode>().FirstOrDefault(n => n.Node.NodeCount == deleteNode.NodeCount && n.Node.IsReply == deleteNode.IsReply);
            SelectedDialogueNode = null;
            SelectedObjects.ClearEx();
            int deleteID = deleteNode.NodeCount;
            if (deleteNode.IsReply)
            {
                foreach (var entry in SelectedConv.EntryList)
                {
                    var newReplyLinksProp = new ArrayProperty<StructProperty>("ReplyListNew");
                    var oldReplyLinksProp = entry.NodeProp.GetProp<ArrayProperty<StructProperty>>("ReplyListNew");
                    if (oldReplyLinksProp != null)
                    {
                        foreach (var link in oldReplyLinksProp)
                        {
                            var linkIndexProp = link.GetProp<IntProperty>("nIndex");
                            if (linkIndexProp == null)
                            {
                                continue;
                            }
                            var linkval = linkIndexProp.Value;
                            if (linkval != deleteID)
                            {
                                if (linkval > deleteID)
                                {
                                    linkval -= 1;
                                }
                                var newip = new IntProperty(linkval, "nIndex");
                                link.Properties.AddOrReplaceProp(newip);
                                newReplyLinksProp.Add(link);
                            }
                        }
                    }

                    entry.NodeProp.Properties.AddOrReplaceProp(newReplyLinksProp);
                }
                if (deleteID >= 0 && deleteID < SelectedConv.ReplyList.Count)
                {
                    SelectedConv.ReplyList.RemoveAt(deleteID);
                }
            }
            else
            {
                foreach (var reply in SelectedConv.ReplyList)
                {
                    var oldEntryLinksProp = reply.NodeProp.GetProp<ArrayProperty<IntProperty>>("EntryList");
                    var newEntryLinksProp = new ArrayProperty<IntProperty>("EntryList");
                    if (oldEntryLinksProp != null)
                    {
                        foreach (var r in oldEntryLinksProp)
                        {
                            if (r.Value != deleteID)
                            {
                                if (r.Value > deleteID)
                                {
                                    r.Value -= 1;
                                }
                                newEntryLinksProp.Add(r);
                            }
                        }
                    }
                    reply.NodeProp.Properties.AddOrReplaceProp(newEntryLinksProp);
                }

                var newStartList = new SortedDictionary<int, int>();
                int nextStartKey = 0;
                foreach ((_, int val) in SelectedConv.StartingList.OrderBy(kvp => kvp.Key))
                {
                    if (val > deleteID)
                    {
                        newStartList.Add(nextStartKey++, val - 1);
                    }
                    else if (val < deleteID)
                    {
                        newStartList.Add(nextStartKey++, val);
                    }
                }
                if (deleteID >= 0 && deleteID < SelectedConv.EntryList.Count)
                {
                    SelectedConv.EntryList.RemoveAt(deleteID);
                }
                if (newStartList.Count == 0 && SelectedConv.EntryList.Count > 0)
                {
                    newStartList.Add(0, 0);
                }
                SelectedConv.StartingList.Clear();
                foreach (var ns in newStartList)
                {
                    SelectedConv.StartingList.Add(ns.Key, ns.Value);
                }
            }

            ReindexConversationNodeCounts();
            IsLocalUpdate = true;
            RecreateNodesToProperties(SelectedConv);

            if (deleteGraphNode != null)
            {
                RemoveGraphObject(deleteGraphNode);
            }

            RebuildGraphInPlace(rebuildStarts: !deleteNode.IsReply);
            if (ReferenceEquals(inlineLinkEditorNode, deleteGraphNode))
            {
                ClearInlineLinkEditor();
            }
            else if (inlineLinkEditorNode != null)
            {
                LoadInlineLinkEditor(inlineLinkEditorNode);
            }
            Start_ListBoxUpdate();
        }

        private void StageDirections_TextChanged(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Escape)
            {
                var tbox = (TextBox)sender;
                Keyboard.ClearFocus();
                var be = tbox.GetBindingExpression(TextBox.TextProperty);
                switch (e.Key)
                {
                    case Key.Enter:
                        be?.UpdateSource();
                        SaveStageDirectionsToProperties(SelectedConv);
                        break;
                    case Key.Escape:
                        be?.UpdateTarget();
                        break;
                }
            }
        }
        private void StageDirections_Modify(object obj)
        {
            if (SelectedConv == null)
            {
                return;
            }

            string command = obj as string;
            if (command == "Add")
            {
                int strRef = 0;
                bool isNumber = false;
                while (!isNumber || strRef <= 0)
                {
                    var sdlg = new PromptDialog("Enter the TLK String Reference for the direction:", "Add a Stage Direction", "0");
                    sdlg.ShowDialog();
                    if (sdlg.ResponseText == null || sdlg.ResponseText == "0")
                        return;
                    isNumber = int.TryParse(sdlg.ResponseText, out strRef);
                    if (!isNumber || strRef <= 0)
                    {
                        var wdlg = MessageBox.Show("The string reference must be a positive whole number.", "Dialogue Editor", MessageBoxButton.OKCancel);
                        if (wdlg == MessageBoxResult.Cancel)
                            return;
                    }
                }

                SelectedConv.StageDirections.Add(new StageDirection(strRef, GetDisplayTlkText(strRef, Pcc), "Add direction"));
                SaveStageDirectionsToProperties(SelectedConv);
            }
            else if (command == "Delete" && StageDirs_ListBox.SelectedIndex >= 0 && StageDirs_ListBox.SelectedIndex < SelectedConv.StageDirections.Count)
            {
                SelectedConv.StageDirections.RemoveAt(StageDirs_ListBox.SelectedIndex);
                SaveStageDirectionsToProperties(SelectedConv);
            }
            else if (command == "Goto" && StageDirs_ListBox.SelectedIndex >= 0 && StageDirs_ListBox.SelectedIndex < SelectedConv.StageDirections.Count)
            {
                GoToSelectedStageDirection();
            }
        }

        private void StageDirs_ListBox_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            GoToSelectedStageDirection();
        }

        private void GoToSelectedStageDirection()
        {
            var selectedIndex = StageDirs_ListBox.SelectedIndex;
            if (selectedIndex >= -0)
            {
                var selectedDirection = SelectedConv.StageDirections[StageDirs_ListBox.SelectedIndex];
                TrySelectStrRef(selectedDirection.StageStrRef, suppressErrorMessageBox: true);
            }
        }

        #endregion

        #region UIHandling-graph

        private void node_Click(object sender, PInputEventArgs e)
        {
            if (e.Shift && e.PickedNode is DObj dObj)
            {
                dObj.IsSelected = true;
                if (!SelectedObjects.Contains(dObj))
                {
                    SelectedObjects.Add(dObj);
                }
                UpdateSelectedConnectionHighlighting();
                graphEditor?.Refresh();
            }
            else if (sender is DiagNode obj)
            {
                SetUIMode(2, false);
                if (e.Button != System.Windows.Forms.MouseButtons.Left && obj.GlobalFullBounds == obj.posAtDragStart)
                {
                    if (!e.Shift && !e.Control)
                    {
                        if (SelectedObjects.Count == 1 && obj.IsSelected) return;
                        panToSelection = false;
                        if (SelectedObjects.Count > 1)
                        {
                            panToSelection = false;
                        }
                    }
                }
                else
                {
                    DialogueNode_Selected(obj);
                }
            }
            else if (sender is DStart start)
            {
                foreach (var oldselection in SelectedObjects)
                {
                    oldselection.IsSelected = false;
                }
                SelectedObjects.ClearEx();
                start.IsSelected = true;
                SelectedObjects.Add(start);

                Start_ListBox.SelectedIndex = start.Order;
                SetUIMode(3, false);
                UpdateSelectedConnectionHighlighting();
                graphEditor?.Refresh();
            }
        }
        private void graphEditor_Click(object sender, EventArgs e)
        {
            graphEditor.Focus();
        }
        private void FocusSelectedNode()
        {
            if (graphEditor?.Camera == null)
            {
                return;
            }

            var selectedNodes = SelectedObjects.Where(obj => CurrentObjects.Contains(obj) && obj.Visible).ToList();
            if (selectedNodes.Count == 0)
            {
                return;
            }

            if (selectedNodes.Count == 1)
            {
                graphEditor.Camera.AnimateViewToCenterBounds(selectedNodes[0].GlobalFullBounds, false, 100);
            }
            else
            {
                RectangleF boundingBox = selectedNodes.Select(obj => obj.GlobalFullBounds).BoundingRect();
                graphEditor.Camera.AnimateViewToCenterBounds(boundingBox, true, 200);
            }

            graphEditor.Refresh();
        }
        private void graphEditor_PanTo()
        {
            var PanObjects = new ObservableCollectionExtended<DObj>();
            PanObjects.AddRange(CurrentObjects.Take(5));

            if (PanObjects.Any())
            {
                if (panToSelection)
                {
                    if (PanObjects.Count == 1)
                    {
                        graphEditor.Camera.AnimateViewToCenterBounds(PanObjects[0].GlobalFullBounds, false, 100);
                    }
                    else
                    {
                        RectangleF boundingBox = PanObjects.Select(obj => obj.GlobalFullBounds).BoundingRect();
                        graphEditor.Camera.AnimateViewToCenterBounds(boundingBox, true, 200);
                    }
                }
            }

            panToSelection = true;
            graphEditor.Refresh();
        }
        private void DialogueEditor_DragEnter(object sender, System.Windows.Forms.DragEventArgs e)
        {
            if (e.Data.GetData(typeof(DialogueNodeDragData)) is DialogueNodeDragData nodeDragData)
            {
                e.Effect = nodeDragData.SourceEditor != this && SelectedConv != null
                    ? System.Windows.Forms.DragDropEffects.Copy
                    : System.Windows.Forms.DragDropEffects.None;
            }
            else if (e.Data.GetDataPresent(System.Windows.Forms.DataFormats.FileDrop))
                e.Effect = System.Windows.Forms.DragDropEffects.All;
            else
                e.Effect = System.Windows.Forms.DragDropEffects.None;
        }
        private void DialogueEditor_DragDrop(object sender, System.Windows.Forms.DragEventArgs e)
        {
            if (e.Data.GetData(typeof(DialogueNodeDragData)) is DialogueNodeDragData nodeDragData)
            {
                CopyDialogueNodeFromEditor(nodeDragData);
            }
            else if (e.Data.GetData(System.Windows.Forms.DataFormats.FileDrop) is string[] DroppedFiles)
            {
                if (DroppedFiles.Any())
                {
                    LoadFile(DroppedFiles[0]);
                }
            }
        }

        private void CopyDialogueNodeFromEditor(DialogueNodeDragData nodeDragData)
        {
            if (nodeDragData?.SourceEditor?.Pcc == null || Pcc == null || nodeDragData.SourceEditor == this || nodeDragData.SourceNode == null || SelectedConv == null)
            {
                return;
            }

            if (!nodeDragData.TryConsume())
            {
                return;
            }

            if (nodeDragData.SourceEditor.Pcc.Game.IsLEGame() != Pcc.Game.IsLEGame()
                && !App.IsDebug
                && nodeDragData.SourceEditor.Pcc.Game != MEGame.UDK)
            {
                MessageBox.Show(
                    "Cannot copy dialogue nodes between Original Trilogy (OT) games and Legendary Edition (LE) games in release builds of Legendary Explorer.",
                    "Cannot copy dialogue node",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            CrossEditorParticipantSelection participantSelection = PromptForCrossEditorParticipants(nodeDragData);
            if (participantSelection?.Speaker?.Speaker == null || participantSelection.Listener?.Speaker == null)
            {
                return;
            }

            using var suppressedPackageUpdates = SuppressPackageUpdatesAndDeferLocalUpdateReset();
            List<DialogueNodeExtended> sourceNodes = GetCrossEditorNodesToCopy(
                nodeDragData.SourceEditor.SelectedConv,
                nodeDragData.SourceNode,
                participantSelection.CopyMode);
            Dictionary<int, CrossEditorParticipantOption> participantMap = BuildCrossEditorParticipantMap(
                nodeDragData.SourceEditor,
                sourceNodes,
                nodeDragData.SourceNode,
                participantSelection);
            CrossEditorBranchCopyResult copyResult = CopyCrossEditorBranchNodes(
                nodeDragData.SourceEditor,
                sourceNodes,
                participantMap);
            RestoreCrossEditorBranchLinks(copyResult.CopiedNodes, nodeDragData.SourceEditor.SelectedConv);
            RecreateNodesToProperties(SelectedConv);
            if (participantSelection.CameraOrigin?.Recenter == true)
            {
                RecenterCopiedTrackMoves(copyResult, participantSelection.CameraOrigin);
            }
            if (!copyResult.CopiedNodes.TryGetValue(nodeDragData.SourceNode, out DialogueNodeExtended copiedNode))
            {
                MessageBox.Show(
                    "The node's sequence could not be imported or linked to the destination conversation.",
                    "Copy dialogue node",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            var copiedGraphNodes = new List<DiagNode>();
            foreach (DialogueNodeExtended branchNode in copyResult.CopiedNodes.Values)
            {
                PointF branchNodePosition = GetNewDialogueNodePosition(branchNode.IsReply);
                DiagNode branchGraphNode = branchNode.IsReply
                    ? new DiagNodeReply(this, branchNode, branchNodePosition.X, branchNodePosition.Y, graphEditor)
                    : new DiagNodeEntry(this, branchNode, branchNodePosition.X, branchNodePosition.Y, graphEditor);
                copiedGraphNodes.Add(branchGraphNode);
                AddDialogueNodeToGraphInPlace(branchGraphNode, branchNodePosition, centerView: false, createConnections: false);
            }
            foreach (DiagNode copiedGraphNode in copiedGraphNodes)
            {
                copiedGraphNode.RecreateConnections(CurrentObjects);
            }
            foreach (DiagEdEdge edge in graphEditor.edgeLayer)
            {
                ConvGraphEditor.UpdateEdge(edge);
            }
            graphEditor.Refresh();
            SelectDialogueNodeByIndex(copiedNode.NodeCount, copiedNode.IsReply, centerView: true);
            CacheCurrentConversationGraphState();
            StatusBar_OtherText.Text = copyResult.CopiedNodes.Count == 1
                ? $"Copied node as ExportID {copiedNode.ExportID} from another Dialogue Editor."
                : $"Copied {copyResult.CopiedNodes.Count} branch nodes from another Dialogue Editor.";

            if (copyResult.RelinkResults.Count > 0)
            {
                List<EntryStringPair> distinctRelinkResults = copyResult.RelinkResults
                    .GroupBy(result => result.Message, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToList();
                const int maxDisplayedRelinkResults = 200;
                bool reportWasLimited = distinctRelinkResults.Count > maxDisplayedRelinkResults;
                new ListDialog(
                    distinctRelinkResults.Take(maxDisplayedRelinkResults),
                    "Dialogue node copy relink report",
                    reportWasLimited
                        ? $"The node was copied with {distinctRelinkResults.Count} distinct relinking issues. Showing the first {maxDisplayedRelinkResults}."
                        : "The node was copied, but the following items reported relinking issues.",
                    this).Show();
            }
        }

        private void SaveDialogueNodeToLibrary_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedConv == null || SelectedDialogueNode == null)
            {
                return;
            }

            string defaultName = $"{(SelectedDialogueNode.IsReply ? "Reply" : "Entry")} {SelectedDialogueNode.NodeCount}: {SelectedDialogueNode.Line}";
            string name = PromptDialog.Prompt(this, "Saved node name:", "Save Dialogue Node to Library", defaultName)?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return;
            }

            try
            {
                SavedDialogueNodeLibrary.Capture(SelectedConv, SelectedDialogueNode, name);
                StatusBar_OtherText.Text = $"Saved '{name}' to the dialogue node library.";
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, $"The dialogue node could not be saved.\n\n{exception.Message}",
                    "Save Dialogue Node", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenSavedDialogueNodeLibrary_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedConv == null || Pcc == null)
            {
                return;
            }

            var dialog = new SavedDialogueNodeLibraryDialog(Pcc.Game) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedNode != null)
            {
                ApplySavedDialogueNode(dialog.SelectedNode);
            }
        }

        private void ApplySavedDialogueNode(SavedDialogueNode savedItem)
        {
            try
            {
                using var snapshot = SavedDialogueNodeLibrary.OpenSnapshot(savedItem);
                DialogueNodeExtended sourceNode = snapshot.Node;
                SpeakerExtended sourceSpeaker = snapshot.Conversation.Speakers.FirstOrDefault(speaker => speaker.SpeakerID == sourceNode.SpeakerIndex)
                                                ?? sourceNode.SpeakerTag
                                                ?? new SpeakerExtended(sourceNode.SpeakerIndex, $"Speaker {sourceNode.SpeakerIndex}");
                SpeakerExtended sourceListener = snapshot.Conversation.Speakers.FirstOrDefault(speaker => speaker.SpeakerID == sourceNode.Listener)
                                                 ?? new SpeakerExtended(sourceNode.Listener, sourceNode.Listener == -3 ? "None" : $"Listener {sourceNode.Listener}");
                CrossEditorParticipantSelection importSelection = PromptForCrossEditorParticipants(
                    new DialogueNodeDragData(this, sourceNode),
                    templateImport: true,
                    sourceSpeakerOverride: sourceSpeaker,
                    sourceListenerOverride: sourceListener);
                if (importSelection?.Speaker?.Speaker == null || importSelection.Listener?.Speaker == null)
                {
                    return;
                }
                CameraOrigin? appliedOrigin = null;
                if (importSelection.CameraOrigin?.Recenter == true)
                {
                    if (!TryResolveCrossEditorCameraOrigin(importSelection.CameraOrigin, out CameraOrigin resolvedOrigin))
                    {
                        return;
                    }
                    appliedOrigin = resolvedOrigin;
                }

                using var suppressedPackageUpdates = SuppressPackageUpdatesAndDeferLocalUpdateReset();
                SpeakerExtended destinationSpeaker = sourceNode.IsReply
                    ? SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == -2)
                    : ResolveCrossEditorParticipant(importSelection.Speaker);
                SpeakerExtended destinationListener = ResolveCrossEditorParticipant(importSelection.Listener);
                if (destinationSpeaker == null || destinationListener == null)
                {
                    return;
                }

                DialogueEditorExperimentsE.CrossEditorSequenceImportResult importResult = sourceNode.InterpData == null
                    ? null
                    : DialogueEditorExperimentsE.ImportNodeSequence(snapshot.Conversation, snapshot.Package, sourceNode, this);
                if (sourceNode.InterpData != null && (importResult?.InterpData == null || importResult.ConvNode == null))
                {
                    throw new InvalidOperationException("The saved node's sequence could not be imported into this conversation.");
                }

                int newExportId = SelectedConv.EntryList.Concat(SelectedConv.ReplyList)
                    .Select(node => node.ExportID).DefaultIfEmpty(0).Max() + 1;
                if (importResult?.ConvNode != null)
                {
                    importResult.ConvNode.WriteProperty(new IntProperty(newExportId, "m_nNodeID"));
                    if (SelectedConv.BioConvo.GetProp<IntProperty>("m_nResRefID") is { } destinationResRef)
                    {
                        importResult.ConvNode.WriteProperty(new IntProperty(destinationResRef.Value, "m_nConvResRefID"));
                    }
                }

                DialogueNodeExtended copiedNode = AddCrossEditorDialogueNode(sourceNode, destinationSpeaker,
                    destinationListener, importResult?.InterpData, newExportId, persistConversation: false);
                if (copiedNode == null)
                {
                    throw new InvalidOperationException("The saved node could not be added to the destination conversation.");
                }
                if (appliedOrigin.HasValue && importResult?.InterpData != null)
                {
                    List<string> errors = [];
                    foreach (ExportEntry trackMove in Pcc.Exports.Where(export => export.ClassName == "InterpTrackMove"
                                 && export.IsDescendantOf(importResult.InterpData)))
                    {
                        if (!CameraPresetTrackCapture.TryRecenter(trackMove, appliedOrigin.Value, out string error))
                        {
                            errors.Add($"{trackMove.InstancedFullPath}: {error}");
                        }
                    }
                    if (errors.Count > 0)
                    {
                        MessageBox.Show(this, string.Join(Environment.NewLine, errors.Take(20)),
                            "Some Imported Camera TrackMoves Were Not Re-centered",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                UpdateNodeLineDerivedData(copiedNode);
                CopyRetainedParticipantFaceFx(importSelection.Speaker, destinationSpeaker);
                if (!ReferenceEquals(destinationListener, destinationSpeaker))
                {
                    CopyRetainedParticipantFaceFx(importSelection.Listener, destinationListener);
                }
                SaveSpeakersToProperties(SelectedSpeakerList);
                RecreateNodesToProperties(SelectedConv);

                PointF position = GetNewDialogueNodePosition(copiedNode.IsReply);
                DiagNode graphNode = copiedNode.IsReply
                    ? new DiagNodeReply(this, copiedNode, position.X, position.Y, graphEditor)
                    : new DiagNodeEntry(this, copiedNode, position.X, position.Y, graphEditor);
                AddDialogueNodeToGraphInPlace(graphNode, position, centerView: false, createConnections: false);
                graphNode.RecreateConnections(CurrentObjects);
                graphEditor.Refresh();
                SelectDialogueNodeByIndex(copiedNode.NodeCount, copiedNode.IsReply, centerView: true);
                CacheCurrentConversationGraphState();
                StatusBar_OtherText.Text = $"Inserted saved node '{savedItem.Name}' as ExportID {newExportId}.";

                if (importResult?.RelinkResults.Count > 0)
                {
                    new ListDialog(importResult.RelinkResults, "Saved node relink report",
                        "The node was inserted, but the following items reported relinking issues.", this).Show();
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, $"The saved dialogue node could not be inserted.\n\n{exception.Message}",
                    "Insert Saved Dialogue Node", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private bool PromptForSavedNodeParticipants(
            DialogueNodeExtended sourceNode,
            SpeakerExtended sourceSpeaker,
            SpeakerExtended sourceListener,
            out CrossEditorParticipantOption speakerOption,
            out CrossEditorParticipantOption listenerOption)
        {
            speakerOption = null;
            listenerOption = null;
            List<CrossEditorParticipantOption> CreateOptions(SpeakerExtended source, bool includeNone)
            {
                var options = new List<CrossEditorParticipantOption>
                {
                    new() { Speaker = source, KeepSource = true, DisplayName = $"Keep saved: {source.DisplayName}" }
                };
                if (includeNone && SelectedSpeakerList.All(speaker => speaker.SpeakerID != -3))
                {
                    options.Add(new CrossEditorParticipantOption { Speaker = new SpeakerExtended(-3, "None"), DisplayName = "None" });
                }
                options.AddRange(SelectedSpeakerList.Select(speaker => new CrossEditorParticipantOption
                {
                    Speaker = speaker,
                    DisplayName = speaker.DisplayName
                }));
                return options;
            }

            List<CrossEditorParticipantOption> speakerOptions = CreateOptions(sourceSpeaker, false);
            List<CrossEditorParticipantOption> listenerOptions = CreateOptions(sourceListener, true);
            int defaultSpeakerId = sourceNode.IsReply ? -2 : -1;
            int defaultListenerId = sourceNode.IsReply ? -3 : -2;
            var speakerComboBox = new ComboBox
            {
                ItemsSource = speakerOptions,
                SelectedItem = speakerOptions.FirstOrDefault(option => !option.KeepSource && option.Speaker?.SpeakerID == defaultSpeakerId),
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4),
                IsEnabled = !sourceNode.IsReply
            };
            var listenerComboBox = new ComboBox
            {
                ItemsSource = listenerOptions,
                SelectedItem = listenerOptions.FirstOrDefault(option => !option.KeepSource && option.Speaker?.SpeakerID == defaultListenerId),
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4)
            };
            var dialog = new Window
            {
                Title = "Insert Saved Dialogue Node",
                Owner = this,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            CustomWindowChrome.ApplyCustomChrome(dialog);
            var grid = new Grid { Margin = new Thickness(16) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void AddRow(string label, Control control, int row)
            {
                var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(text, row);
                grid.Children.Add(text);
                Grid.SetRow(control, row);
                Grid.SetColumn(control, 1);
                grid.Children.Add(control);
            }
            AddRow("Speaker:", speakerComboBox, 0);
            AddRow("Listener:", listenerComboBox, 1);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var insertButton = new Button { Content = "Insert", IsDefault = true, MinWidth = 90, Padding = new Thickness(10, 4, 10, 4) };
            insertButton.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(insertButton);
            buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) });
            Grid.SetRow(buttons, 2);
            Grid.SetColumnSpan(buttons, 2);
            grid.Children.Add(buttons);
            dialog.Content = grid;
            if (dialog.ShowDialog() != true)
            {
                return false;
            }
            speakerOption = sourceNode.IsReply
                ? new CrossEditorParticipantOption { Speaker = SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == -2), DisplayName = "Player" }
                : speakerComboBox.SelectedItem as CrossEditorParticipantOption;
            listenerOption = listenerComboBox.SelectedItem as CrossEditorParticipantOption;
            return speakerOption?.Speaker != null && listenerOption?.Speaker != null;
        }

        private void CopyRetainedParticipantFaceFx(CrossEditorParticipantOption option, SpeakerExtended destinationSpeaker)
        {
            if (option?.KeepSource != true || option.Speaker == null || destinationSpeaker == null)
            {
                return;
            }

            IEntry topLevelPackage = SelectedConv.Export;
            while (topLevelPackage.HasParent)
            {
                topLevelPackage = topLevelPackage.Parent;
            }

            string baseName = $"{topLevelPackage.ObjectName.Name}_{option.Speaker.SpeakerNameRef.Name}";
            if (option.Speaker.FaceFX_Male is ExportEntry sourceMaleFaceFx)
            {
                destinationSpeaker.FaceFX_Male = DialogueEditorExperimentsS.ImportFaceFXWithAudio(
                    Pcc,
                    sourceMaleFaceFx,
                    SelectedConv.Export.Parent,
                    $"{baseName}_M");
            }
            if (option.Speaker.FaceFX_Female is ExportEntry sourceFemaleFaceFx)
            {
                destinationSpeaker.FaceFX_Female = DialogueEditorExperimentsS.ImportFaceFXWithAudio(
                    Pcc,
                    sourceFemaleFaceFx,
                    SelectedConv.Export.Parent,
                    $"{baseName}_F");
            }

            if (destinationSpeaker.FaceFX_Male != null && FFXAnimsets.All(entry => entry.UIndex != destinationSpeaker.FaceFX_Male.UIndex))
            {
                FFXAnimsets.Add(destinationSpeaker.FaceFX_Male);
            }
            if (destinationSpeaker.FaceFX_Female != null && FFXAnimsets.All(entry => entry.UIndex != destinationSpeaker.FaceFX_Female.UIndex))
            {
                FFXAnimsets.Add(destinationSpeaker.FaceFX_Female);
            }
        }

        private DialogueNodeExtended AddCrossEditorDialogueNode(
            DialogueNodeExtended sourceNode,
            SpeakerExtended destinationSpeaker,
            SpeakerExtended destinationListener,
            ExportEntry importedInterpData,
            int newExportId,
            bool persistConversation = true)
        {
            PropertyCollection properties = new();
            foreach (Property property in sourceNode.NodeProp.Properties)
            {
                if (property.Name.Name == "EntryList")
                {
                    properties.AddOrReplaceProp(new ArrayProperty<IntProperty>(property.Name));
                }
                else if (property.Name.Name == "ReplyListNew")
                {
                    properties.AddOrReplaceProp(new ArrayProperty<StructProperty>(property.Name));
                }
                else
                {
                    properties.AddOrReplaceProp(property.DeepClone());
                }
            }

            properties.AddOrReplaceProp(new IntProperty(newExportId, "nExportID"));
            properties.AddOrReplaceProp(new IntProperty(destinationListener.SpeakerID, "nListenerIndex"));
            if (!sourceNode.IsReply)
            {
                properties.AddOrReplaceProp(new IntProperty(destinationSpeaker.SpeakerID, "nSpeakerIndex"));
            }
            properties.AddOrReplaceProp(new NoneProperty());

            string listPropertyName = sourceNode.IsReply ? "m_ReplyList" : "m_EntryList";
            string structTypeName = sourceNode.IsReply ? "BioDialogReplyNode" : "BioDialogEntryNode";
            ArrayProperty<StructProperty> nodeListProperty = SelectedConv.BioConvo.GetProp<ArrayProperty<StructProperty>>(listPropertyName);
            if (nodeListProperty == null)
            {
                return null;
            }

            int nodeIndex = nodeListProperty.Count;
            var nodeProperty = new StructProperty(structTypeName, properties);
            nodeListProperty.Add(nodeProperty);
            DialogueNodeExtended copiedNode = SelectedConv.ParseSingleLine(nodeProperty, nodeIndex, sourceNode.IsReply, TLKLookup);
            copiedNode.InterpData = importedInterpData;
            copiedNode.InterpLength = importedInterpData?.GetProperty<FloatProperty>("InterpLength")?.Value ?? sourceNode.InterpLength;
            copiedNode.Line = sourceNode.Line;
            copiedNode.SpeakerIndex = sourceNode.IsReply ? -2 : destinationSpeaker.SpeakerID;
            copiedNode.SpeakerTag = sourceNode.IsReply
                ? SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == -2)
                : destinationSpeaker;
            copiedNode.Listener = destinationListener.SpeakerID;
            copiedNode.ExportID = newExportId;

            if (sourceNode.IsReply)
            {
                SelectedConv.ReplyList.Add(copiedNode);
            }
            else
            {
                SelectedConv.EntryList.Add(copiedNode);
            }

            if (persistConversation)
            {
                SaveSpeakersToProperties(SelectedSpeakerList);
                RecreateNodesToProperties(SelectedConv);
            }
            return copiedNode;
        }

        private CrossEditorParticipantSelection PromptForCrossEditorParticipants(
            DialogueNodeDragData nodeDragData,
            bool templateImport = false,
            SpeakerExtended sourceSpeakerOverride = null,
            SpeakerExtended sourceListenerOverride = null)
        {
            DialogueNodeExtended sourceNode = nodeDragData.SourceNode;
            DialogueEditorWindow sourceEditor = nodeDragData.SourceEditor;
            SpeakerExtended sourceSpeaker = sourceSpeakerOverride
                                                    ?? sourceEditor.SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == sourceNode.SpeakerIndex)
                                                    ?? sourceNode.SpeakerTag
                                                    ?? new SpeakerExtended(sourceNode.SpeakerIndex, $"Speaker {sourceNode.SpeakerIndex}");
            SpeakerExtended sourceListener = sourceListenerOverride
                                                     ?? sourceEditor.SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == sourceNode.Listener)
                                                     ?? new SpeakerExtended(sourceNode.Listener, sourceNode.Listener == -3 ? "None" : $"Listener {sourceNode.Listener}");

            var speakerOptions = CreateParticipantOptions(sourceSpeaker, includeNone: false);
            var listenerOptions = CreateParticipantOptions(sourceListener, includeNone: true);
            int defaultSpeakerId = sourceNode.IsReply ? -2 : -1;
            int defaultListenerId = sourceNode.IsReply ? -3 : -2;
            var speakerComboBox = new ComboBox
            {
                ItemsSource = speakerOptions,
                SelectedItem = speakerOptions.FirstOrDefault(option => !option.KeepSource && option.Speaker?.SpeakerID == defaultSpeakerId),
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4),
                IsEnabled = !sourceNode.IsReply
            };
            var listenerComboBox = new ComboBox
            {
                ItemsSource = listenerOptions,
                SelectedItem = listenerOptions.FirstOrDefault(option => !option.KeepSource && option.Speaker?.SpeakerID == defaultListenerId),
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4)
            };
            var recenterCheckBox = new CheckBox
            {
                Content = templateImport ? "Re-center imported camera TrackMoves" : "Re-center copied camera TrackMoves",
                Margin = new Thickness(0, 8, 0, 4)
            };
            var originModeComboBox = new ComboBox
            {
                ItemsSource = new[] { "Custom origin", "Actor focus", "Multi-actor focus", "Stage bone location" },
                SelectedIndex = 0,
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4),
                IsEnabled = false
            };
            var applyActorOriginButton = new Button
            {
                Content = "Apply Actor Origin",
                Margin = new Thickness(8, 4, 0, 4),
                Padding = new Thickness(10, 4, 10, 4),
                IsEnabled = false
            };
            var chooseTrackMoveOriginButton = new Button
            {
                Content = "Choose TrackMove Key from PCC",
                Margin = new Thickness(8, 4, 0, 4),
                Padding = new Thickness(10, 4, 10, 4),
                ToolTip = "Choose an origin key from an InterpTrackMove in the destination PCC",
                IsEnabled = false,
                Visibility = templateImport ? Visibility.Collapsed : Visibility.Visible
            };
            var originModePanel = new StackPanel { Orientation = Orientation.Horizontal };
            originModePanel.Children.Add(originModeComboBox);
            originModePanel.Children.Add(applyActorOriginButton);
            originModePanel.Children.Add(chooseTrackMoveOriginButton);
            List<CrossEditorNodeOption> originNodeOptions = SelectedConv.EntryList.Concat(SelectedConv.ReplyList)
                .Select(node => new CrossEditorNodeOption(node, $"{(node.IsReply ? 'R' : 'E')}{node.NodeCount}: {node.Line}"))
                .ToList();
            var originNodeSearchBox = new TextBox
            {
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 2),
                ToolTip = "Search destination nodes"
            };
            var originNodeListBox = new ListBox
            {
                ItemsSource = originNodeOptions,
                MinWidth = 360,
                MaxHeight = 160,
                Margin = new Thickness(8, 2, 0, 4)
            };
            originNodeListBox.SelectedIndex = originNodeOptions.Count > 0 ? 0 : -1;
            originNodeSearchBox.TextChanged += (_, _) =>
            {
                string searchText = originNodeSearchBox.Text.Trim();
                List<CrossEditorNodeOption> filteredOptions = string.IsNullOrEmpty(searchText)
                    ? originNodeOptions
                    : originNodeOptions.Where(option => option.DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase)).ToList();
                originNodeListBox.ItemsSource = filteredOptions;
                originNodeListBox.SelectedIndex = filteredOptions.Count > 0 ? 0 : -1;
            };
            var originNodePanel = new StackPanel { IsEnabled = false };
            originNodePanel.Children.Add(originNodeSearchBox);
            originNodePanel.Children.Add(originNodeListBox);
            string[] actorTags = SelectedSpeakerList
                .Select(speaker => speaker.SpeakerName)
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var singleActorComboBox = new ComboBox
            {
                ItemsSource = actorTags,
                IsEditable = true,
                IsTextSearchEnabled = true,
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4)
            };
            var actorListBox = new ListBox
            {
                ItemsSource = actorTags,
                SelectionMode = SelectionMode.Multiple,
                MinWidth = 360,
                MaxHeight = 110,
                Margin = new Thickness(8, 4, 0, 4),
                IsEnabled = false
            };
            var additionalActorTagsTextBox = new TextBox
            {
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4),
                ToolTip = "Optional exact actor tags separated by commas, semicolons, or new lines"
            };
            var primaryActorComboBox = new ComboBox
            {
                ItemsSource = actorTags,
                IsEditable = true,
                IsTextSearchEnabled = true,
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4),
                IsEnabled = false
            };
            TextBox originXTextBox = CreateOriginTextBox();
            TextBox originYTextBox = CreateOriginTextBox();
            TextBox originZTextBox = CreateOriginTextBox();
            TextBox originRollTextBox = CreateOriginTextBox();
            TextBox originPitchTextBox = CreateOriginTextBox();
            TextBox originYawTextBox = CreateOriginTextBox();
            bool stageOriginSelected = false;
            var singleActorPanel = new Grid { Visibility = Visibility.Collapsed };
            singleActorPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            singleActorPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var singleActorLabel = new TextBlock { Text = "Actor tag:", VerticalAlignment = VerticalAlignment.Center };
            singleActorPanel.Children.Add(singleActorLabel);
            Grid.SetColumn(singleActorComboBox, 1);
            singleActorPanel.Children.Add(singleActorComboBox);
            var multipleActorsPanel = new Grid { Visibility = Visibility.Collapsed };
            multipleActorsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            multipleActorsPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 3; i++) multipleActorsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddPanelRow(multipleActorsPanel, "Scene speakers:", actorListBox, 0);
            AddPanelRow(multipleActorsPanel, "Additional tags:", additionalActorTagsTextBox, 1);
            AddPanelRow(multipleActorsPanel, "Primary actor:", primaryActorComboBox, 2);
            var originFieldsPanel = new UniformGrid { Columns = 6, Margin = new Thickness(0, 4, 0, 4) };
            AddOriginField(originFieldsPanel, "Origin X", originXTextBox);
            AddOriginField(originFieldsPanel, "Origin Y", originYTextBox);
            AddOriginField(originFieldsPanel, "Origin Z", originZTextBox);
            AddOriginField(originFieldsPanel, "Roll (X)", originRollTextBox);
            AddOriginField(originFieldsPanel, "Pitch (Y)", originPitchTextBox);
            AddOriginField(originFieldsPanel, "Yaw (Z)", originYawTextBox);
            void UpdateCameraOriginControls()
            {
                bool enabled = recenterCheckBox.IsChecked == true;
                bool custom = originModeComboBox.SelectedIndex == 0;
                bool actorBased = originModeComboBox.SelectedIndex is 1 or 2;
                originModeComboBox.IsEnabled = enabled;
                applyActorOriginButton.IsEnabled = enabled && !custom;
                applyActorOriginButton.Content = originModeComboBox.SelectedIndex == 3 ? "Choose Stage and Bone" : "Apply Actor Origin";
                chooseTrackMoveOriginButton.IsEnabled = enabled && custom;
                originNodePanel.IsEnabled = enabled && actorBased;
                singleActorPanel.Visibility = enabled && originModeComboBox.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                multipleActorsPanel.Visibility = enabled && originModeComboBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
                actorListBox.IsEnabled = enabled && originModeComboBox.SelectedIndex == 2;
                additionalActorTagsTextBox.IsEnabled = actorListBox.IsEnabled;
                primaryActorComboBox.IsEnabled = actorListBox.IsEnabled;
                foreach (TextBox textBox in new[] { originXTextBox, originYTextBox, originZTextBox, originRollTextBox, originPitchTextBox, originYawTextBox })
                {
                    textBox.IsEnabled = enabled && custom;
                }
            }
            recenterCheckBox.Checked += (_, _) => UpdateCameraOriginControls();
            recenterCheckBox.Unchecked += (_, _) => UpdateCameraOriginControls();
            originModeComboBox.SelectionChanged += (_, _) => UpdateCameraOriginControls();
            applyActorOriginButton.Click += (_, _) =>
            {
                if (originModeComboBox.SelectedIndex == 3)
                {
                    DialogueNodeExtended stageDestinationNode = (originNodeListBox.SelectedItem as CrossEditorNodeOption)?.Node;
                    if (TrySelectCrossEditorStageOrigin(stageDestinationNode, out CameraOrigin stageOrigin, true))
                    {
                        SetCameraOrigin(stageOrigin);
                        stageOriginSelected = true;
                    }
                    return;
                }

                string[] selectedActorTags = GetSelectedCameraActorTags();
                int requiredActors = originModeComboBox.SelectedIndex == 2 ? 2 : 1;
                if (selectedActorTags.Length < requiredActors)
                {
                    MessageBox.Show(requiredActors == 2
                            ? "Select at least two actor tags for multi-actor focus."
                            : "Select an actor tag for actor focus.",
                        "Actor Focus Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (originNodeListBox.SelectedItem is not CrossEditorNodeOption destinationNode)
                {
                    MessageBox.Show("Select a destination conversation node to resolve actor transforms.",
                        "Destination Node Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var selection = new CrossEditorCameraOriginSelection
                {
                    Recenter = true,
                    Mode = (CameraAnchorMode)originModeComboBox.SelectedIndex,
                    DestinationNode = destinationNode.Node,
                    ActorTags = selectedActorTags,
                    PrimaryActorTag = primaryActorComboBox.Text.Trim()
                };
                if (TryResolveCrossEditorCameraOrigin(selection, out CameraOrigin resolvedOrigin))
                {
                    SetCameraOrigin(resolvedOrigin);
                    if (selection.Mode == CameraAnchorMode.StageBoneOrigin)
                    {
                        originModeComboBox.SelectedIndex = 3;
                        stageOriginSelected = true;
                    }
                }
            };
            var copyModeComboBox = new ComboBox
            {
                ItemsSource = new[]
                {
                    "Single node",
                    "Forward branch",
                    "Entire connected branch"
                },
                SelectedIndex = 0,
                MinWidth = 360,
                Margin = new Thickness(8, 4, 0, 4)
            };

            var dialog = new Window
            {
                Title = templateImport ? "Import Saved Dialogue Node" : "Copy Dialogue Node Participants",
                Owner = this,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false
            };
            dialog.SetResourceReference(Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            dialog.SetResourceReference(Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(dialog);
            chooseTrackMoveOriginButton.Click += (_, _) =>
            {
                var picker = new TrackMoveOriginPicker(Pcc)
                {
                    Owner = dialog
                };
                if (picker.ShowDialog() == true)
                {
                    originModeComboBox.SelectedIndex = 0;
                    SetCameraOrigin(picker.SelectedOrigin);
                }
            };

            var grid = new Grid { Margin = new Thickness(16) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 11; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var prompt = new TextBlock
            {
                Text = templateImport
                    ? "Choose destination participants and optionally re-center camera TrackMoves while applying this saved node."
                    : "Choose destination participants. Keeping a source participant adds it to the destination conversation and copies its FaceFX.",
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 560,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetColumnSpan(prompt, 2);
            grid.Children.Add(prompt);

            var speakerLabel = new TextBlock { Text = "Speaker:", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(speakerLabel, 1);
            grid.Children.Add(speakerLabel);
            Grid.SetRow(speakerComboBox, 1);
            Grid.SetColumn(speakerComboBox, 1);
            grid.Children.Add(speakerComboBox);

            var listenerLabel = new TextBlock { Text = "Listener:", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(listenerLabel, 2);
            grid.Children.Add(listenerLabel);
            Grid.SetRow(listenerComboBox, 2);
            Grid.SetColumn(listenerComboBox, 1);
            grid.Children.Add(listenerComboBox);

            var copyModeLabel = new TextBlock { Text = "Copy:", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(copyModeLabel, 3);
            grid.Children.Add(copyModeLabel);
            Grid.SetRow(copyModeComboBox, 3);
            Grid.SetColumn(copyModeComboBox, 1);
            grid.Children.Add(copyModeComboBox);

            if (templateImport)
            {
                copyModeLabel.Visibility = Visibility.Collapsed;
                copyModeComboBox.Visibility = Visibility.Collapsed;
            }

            Grid.SetRow(recenterCheckBox, 4);
            Grid.SetColumnSpan(recenterCheckBox, 2);
            grid.Children.Add(recenterCheckBox);
            AddCameraOriginRow("Origin mode:", originModePanel, 5);
            AddCameraOriginRow("Base on destination node:", originNodePanel, 6);
            Grid.SetRow(singleActorPanel, 7);
            Grid.SetColumnSpan(singleActorPanel, 2);
            grid.Children.Add(singleActorPanel);
            Grid.SetRow(multipleActorsPanel, 8);
            Grid.SetColumnSpan(multipleActorsPanel, 2);
            grid.Children.Add(multipleActorsPanel);
            Grid.SetRow(originFieldsPanel, 9);
            Grid.SetColumnSpan(originFieldsPanel, 2);
            grid.Children.Add(originFieldsPanel);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var copyButton = new Button { Content = templateImport ? "Import" : "Copy", IsDefault = true, MinWidth = 90, Padding = new Thickness(10, 4, 10, 4) };
            copyButton.Click += (_, _) =>
            {
                if (recenterCheckBox.IsChecked == true
                    && originModeComboBox.SelectedIndex == 0
                    && !TryReadCameraOrigin(out _))
                {
                    MessageBox.Show("Enter the custom origin as X, Y, Z, Roll, Pitch, Yaw.",
                        "Invalid Camera Origin", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                string[] selectedActorTags = GetSelectedCameraActorTags();
                int requiredActors = originModeComboBox.SelectedIndex == 2 ? 2 : 1;
                if (recenterCheckBox.IsChecked == true
                    && originModeComboBox.SelectedIndex is 1 or 2
                    && selectedActorTags.Length < requiredActors)
                {
                    MessageBox.Show(requiredActors == 2
                            ? "Select at least two actor tags for multi-actor focus."
                            : "Select an actor tag for actor focus.",
                        "Actor Focus Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (recenterCheckBox.IsChecked == true
                    && originModeComboBox.SelectedIndex is 1 or 2
                    && originNodeListBox.SelectedItem is not CrossEditorNodeOption)
                {
                    MessageBox.Show("Select a destination conversation node to resolve actor transforms.",
                        "Destination Node Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (recenterCheckBox.IsChecked == true
                    && originModeComboBox.SelectedIndex == 3
                    && !stageOriginSelected)
                {
                    MessageBox.Show("Choose the linked BioStage and RefSkeleton bone before continuing.",
                        "Stage Origin Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                dialog.DialogResult = true;
            };
            buttons.Children.Add(copyButton);
            buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) });
            Grid.SetRow(buttons, 10);
            Grid.SetColumnSpan(buttons, 2);
            grid.Children.Add(buttons);
            dialog.Content = grid;

            if (dialog.ShowDialog() != true)
            {
                return null;
            }

            return new CrossEditorParticipantSelection
            {
                Speaker = sourceNode.IsReply
                    ? new CrossEditorParticipantOption { Speaker = SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerID == -2), DisplayName = "Player" }
                    : speakerComboBox.SelectedItem as CrossEditorParticipantOption,
                Listener = listenerComboBox.SelectedItem as CrossEditorParticipantOption,
                CopyMode = (CrossEditorCopyMode)copyModeComboBox.SelectedIndex,
                CameraOrigin = new CrossEditorCameraOriginSelection
                {
                    Recenter = recenterCheckBox.IsChecked == true,
                    Mode = (CameraAnchorMode)originModeComboBox.SelectedIndex,
                    DestinationNode = (originNodeListBox.SelectedItem as CrossEditorNodeOption)?.Node,
                    ManualOrigin = TryReadCameraOrigin(out CameraOrigin manualOrigin)
                        ? manualOrigin
                        : default,
                    ActorTags = GetSelectedCameraActorTags(),
                    PrimaryActorTag = primaryActorComboBox.Text.Trim()
                }
            };

            bool TryReadCameraOrigin(out CameraOrigin origin)
            {
                origin = default;
                if (!TryReadFloat(originXTextBox, out float x)
                    || !TryReadFloat(originYTextBox, out float y)
                    || !TryReadFloat(originZTextBox, out float z)
                    || !TryReadFloat(originRollTextBox, out float roll)
                    || !TryReadFloat(originPitchTextBox, out float pitch)
                    || !TryReadFloat(originYawTextBox, out float yaw))
                {
                    return false;
                }
                origin = new CameraOrigin(new Vector3(x, y, z), new Vector3(roll, pitch, yaw));
                return true;
            }

            void SetCameraOrigin(CameraOrigin origin)
            {
                originXTextBox.Text = origin.Location.X.ToString("0.######", CultureInfo.InvariantCulture);
                originYTextBox.Text = origin.Location.Y.ToString("0.######", CultureInfo.InvariantCulture);
                originZTextBox.Text = origin.Location.Z.ToString("0.######", CultureInfo.InvariantCulture);
                originRollTextBox.Text = origin.Rotation.X.ToString("0.######", CultureInfo.InvariantCulture);
                originPitchTextBox.Text = origin.Rotation.Y.ToString("0.######", CultureInfo.InvariantCulture);
                originYawTextBox.Text = origin.Rotation.Z.ToString("0.######", CultureInfo.InvariantCulture);
            }

            string[] GetSelectedCameraActorTags()
            {
                if (originModeComboBox.SelectedIndex == 1)
                {
                    string actorTag = singleActorComboBox.Text.Trim();
                    return string.IsNullOrEmpty(actorTag) ? [] : [actorTag];
                }
                return actorListBox.SelectedItems.Cast<string>()
                    .Concat(additionalActorTagsTextBox.Text.Split([',', ';', '\r', '\n'],
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            static bool TryReadFloat(TextBox textBox, out float value) =>
                float.TryParse(textBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

            static TextBox CreateOriginTextBox() => new()
            {
                Text = "0",
                MinWidth = 90,
                Padding = new Thickness(4),
                Margin = new Thickness(3),
                IsEnabled = false
            };

            static void AddOriginField(Panel panel, string label, TextBox textBox)
            {
                var stack = new StackPanel { Margin = new Thickness(3) };
                stack.Children.Add(new TextBlock { Text = label });
                stack.Children.Add(textBox);
                panel.Children.Add(stack);
            }

            static void AddPanelRow(Grid panel, string label, Control control, int row)
            {
                var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(text, row);
                panel.Children.Add(text);
                Grid.SetRow(control, row);
                Grid.SetColumn(control, 1);
                panel.Children.Add(control);
            }

            void AddCameraOriginRow(string label, FrameworkElement control, int row)
            {
                var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(text, row);
                grid.Children.Add(text);
                Grid.SetRow(control, row);
                Grid.SetColumn(control, 1);
                grid.Children.Add(control);
            }

            List<CrossEditorParticipantOption> CreateParticipantOptions(SpeakerExtended sourceParticipant, bool includeNone)
            {
                var options = new List<CrossEditorParticipantOption>
                {
                    new()
                    {
                        Speaker = sourceParticipant,
                        KeepSource = true,
                        DisplayName = $"Keep source: {sourceParticipant.DisplayName}"
                    }
                };
                if (includeNone && SelectedSpeakerList.All(speaker => speaker.SpeakerID != -3))
                {
                    options.Add(new CrossEditorParticipantOption
                    {
                        Speaker = new SpeakerExtended(-3, "None"),
                        DisplayName = "None"
                    });
                }
                options.AddRange(SelectedSpeakerList.Select(speaker => new CrossEditorParticipantOption
                {
                    Speaker = speaker,
                    DisplayName = speaker.DisplayName
                }));
                return options;
            }
        }

        private SpeakerExtended ResolveCrossEditorParticipant(CrossEditorParticipantOption option)
        {
            if (option?.Speaker == null || !option.KeepSource || option.Speaker.SpeakerID < 0)
            {
                return option?.Speaker;
            }

            SpeakerExtended existingSpeaker = SelectedSpeakerList.FirstOrDefault(speaker => speaker.SpeakerNameRef == option.Speaker.SpeakerNameRef);
            if (existingSpeaker != null)
            {
                return existingSpeaker;
            }

            int speakerId = SelectedSpeakerList.Where(speaker => speaker.SpeakerID >= 0).Select(speaker => speaker.SpeakerID).DefaultIfEmpty(-1).Max() + 1;
            var retainedSpeaker = new SpeakerExtended(speakerId, option.Speaker.SpeakerNameRef, null, null, option.Speaker.StrRefID, option.Speaker.FriendlyName);
            SelectedSpeakerList.Add(retainedSpeaker);
            return retainedSpeaker;
        }
        private void saveView(bool toFile = true)
        {
            if (CurrentObjects.Count == 0)
                return;
            SavedPositions = new List<SaveData>();
            foreach (DObj obj in CurrentObjects)
            {
                if (obj.Pickable)
                {
                    SavedPositions.Add(new SaveData
                    {
                        index = obj.NodeUID,
                        X = obj.X + obj.Offset.X,
                        Y = obj.Y + obj.Offset.Y
                    });
                }
            }

            SavedPositions.AddRange(extraSaveData);
            extraSaveData.Clear();

            if (toFile)
            {
                string outputFile = JsonConvert.SerializeObject(SavedPositions);
                if (!Directory.Exists(Path.GetDirectoryName(JSONpath)))
                    Directory.CreateDirectory(Path.GetDirectoryName(JSONpath));
                File.WriteAllText(JSONpath, outputFile);
                SavedPositions.Clear();
            }
        }
        protected void node_MouseDown(object sender, PInputEventArgs e)
        {
            if (sender is DObj obj)
            {
                obj.posAtDragStart = obj.GlobalFullBounds;
                if (e.Button == System.Windows.Forms.MouseButtons.Right)
                {
                    panToSelection = false;
                    OpenNodeContextMenu(obj);
                }
                else if (e.Shift || e.Control)
                {
                    panToSelection = false;
                }
                else if (!obj.IsSelected)
                {
                    foreach (var oldselection in SelectedObjects)
                    {
                        oldselection.IsSelected = false;
                    }
                    SelectedObjects.ClearEx();
                    panToSelection = false;
                }
            }
        }

        private void backMouseDown_Handler(object sender, PInputEventArgs e)
        {
            if (!(e.PickedNode is PCamera) || SelectedConv == null) return;

            if (e.Button == System.Windows.Forms.MouseButtons.Left)
            {
                ClearGraphSelection();
            }
            else if (e.Button == System.Windows.Forms.MouseButtons.Right)
            {
                if (FindResource("graphBackgroundContextMenu") is ContextMenu contextMenu)
                {
                    contextMenu.DataContext = this;
                    contextMenu.IsOpen = true;
                    graphEditor.DisableDragging();
                    e.Handled = true;
                }
            }
        }
        private void back_MouseUp(object sender, PInputEventArgs e)
        {
            //var nodesToSelect = graphEditor.OfType<DObj>();
            //foreach (DObj DObj in nodesToSelect)
            //{
            //    panToSelection = false;
            //    .SelectedItems.Add(DObj);
            //}
        }

        #endregion UIHandling-graph

        #region UIHandling-menus
        private void ApplySingleCameraPreset_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.InterpData is not ExportEntry interpData)
            {
                return;
            }
            ExportEntry group = SelectCameraGroup(interpData, "Choose the group whose camera track should be modified:",
                "Apply Single-Camera Preset");
            if (group is null)
            {
                return;
            }

            if (CameraPresetDialog.GenerateForGroup(this, group, actorAnchorContext: GetCameraActorAnchorContext()))
            {
                RefreshSelectedNodeAfterInterpMutation(group.UIndex);
            }
        }

        private void ApplyMulticamCameraPreset_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.InterpData is not ExportEntry interpData)
            {
                return;
            }

            if (CameraPresetDialog.GenerateForInterpData(this, interpData, actorAnchorContext: GetCameraActorAnchorContext()))
            {
                RefreshSelectedNodeAfterInterpMutation(interpData.UIndex);
            }
        }

        private void SaveSingleCameraPreset_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.InterpData is not ExportEntry interpData)
            {
                return;
            }

            ExportEntry group = SelectCameraGroup(interpData, "Choose the group whose camera track should be saved:",
                "Save Single-Camera Preset");
            if (group is not null)
            {
                CameraPresetDialog.SaveGroupAsPreset(this, group);
            }
        }

        private void SaveMulticamCameraPreset_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.InterpData is ExportEntry interpData)
            {
                CameraPresetDialog.SaveInterpDataAsMulticamPreset(this, interpData);
            }
        }

        private ExportEntry SelectCameraGroup(ExportEntry interpData, string prompt, string title)
        {
            ExportEntry[] groups = interpData.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups")?
                .Select(reference => interpData.FileRef.TryGetUExport(reference.Value, out ExportEntry group) ? group : null)
                .Where(group => group?.ClassName == "InterpGroup")
                .ToArray() ?? [];
            if (groups.Length == 0)
            {
                MessageBox.Show("This node's InterpData has no camera-compatible groups.", "No Interp Groups",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            var choices = groups.ToDictionary(
                group => $"{group.GetProperty<NameProperty>("GroupName")?.Value.Instanced ?? group.ObjectName.Instanced} ({group.UIndex})",
                group => group,
                StringComparer.Ordinal);
            string selectedGroup = StringSelectorDialog.GetValue(this, prompt, title, choices.Keys);
            return choices.GetValueOrDefault(selectedGroup);
        }

        private CameraActorAnchorContext GetCameraActorAnchorContext() =>
            SelectedConv is not null && SelectedDialogueNode is not null
                ? new CameraActorAnchorContext(SelectedConv, SelectedDialogueNode,
                    SelectedSpeakerList.Select(speaker => speaker.SpeakerName).ToArray())
                : null;

        private static string GetDialogueGraphNodeLabel(DiagNode node) =>
            node is DiagNodeReply ? $"R{node.NodeID - 1000}" : $"E{node.NodeID}";

        internal Func<string, string, string, IReadOnlyList<ChoiceOption<int>>, int?> BreakConnectionChoicePromptOverride;
        internal Action<string> BreakConnectionNoticeOverride;

        private sealed record DialogueBreakableConnection(
            string Label,
            string Description,
            DiagNode SourceNode,
            int OutlinkIndex,
            int? StartOrder);

        internal void PromptOrBreakConnectionFromGraph(DialogueBreakConnectionRequest request)
        {
            if (request?.Node == null || SelectedConv == null)
            {
                return;
            }

            List<DialogueBreakableConnection> entries = CollectDialogueBreakableConnections(request, out string heading, out string nodeLabel, out string pinLabel);
            if (entries.Count == 0)
            {
                return;
            }

            if (entries.Count == 1)
            {
                RemoveDialogueBreakableConnections(request.Node as DiagNode, entries);
                return;
            }

            const int breakAllValue = -1;
            var options = new List<ChoiceOption<int>>(entries.Count + 1);
            for (int i = 0; i < entries.Count; i++)
            {
                options.Add(new ChoiceOption<int>(i, entries[i].Label, entries[i].Description));
            }
            options.Add(new ChoiceOption<int>(
                breakAllValue,
                $"Break all {entries.Count} connections",
                $"Remove every connection on \"{pinLabel}\""));

            string message = $"{nodeLabel} — {pinLabel} has {entries.Count} connections. Choose which connection to break:";

            int? selection = BreakConnectionChoicePromptOverride != null
                ? BreakConnectionChoicePromptOverride("Break Connection", heading, message, options)
                : (ChoiceDialog.TryShow(
                    Window.GetWindow(GraphHost) ?? (Control)this,
                    "Break Connection",
                    message,
                    options,
                    out int chosen,
                    heading: heading,
                    cancelText: "Cancel")
                    ? chosen
                    : null);

            if (selection == null)
            {
                return;
            }

            if (selection.Value == breakAllValue)
            {
                RemoveDialogueBreakableConnections(request.Node as DiagNode, entries);
            }
            else if (selection.Value >= 0 && selection.Value < entries.Count)
            {
                RemoveDialogueBreakableConnections(request.Node as DiagNode, [entries[selection.Value]]);
            }
        }

        private List<DialogueBreakableConnection> CollectDialogueBreakableConnections(
            DialogueBreakConnectionRequest request,
            out string heading,
            out string nodeLabel,
            out string pinLabel)
        {
            var entries = new List<DialogueBreakableConnection>();
            heading = "Break Connection";
            nodeLabel = request.Node is DiagNode dn ? GetDialogueGraphNodeLabel(dn) : request.Node.ListName;
            pinLabel = string.IsNullOrWhiteSpace(request.PinDesc) ? "Connection" : request.PinDesc;

            switch (request.Kind)
            {
                case DialogueConnectionKind.Output when request.Node is DStart startNode:
                    {
                        heading = "Break Start Connection";
                        nodeLabel = startNode.ListName;
                        pinLabel = $"Out {startNode.StartNumber}";
                        if (SelectedConv.StartingList.ContainsKey(startNode.Order))
                        {
                            entries.Add(new DialogueBreakableConnection(
                                $"E{startNode.StartNumber}",
                                startNode.ListName,
                                null,
                                -1,
                                startNode.Order));
                        }
                        break;
                    }

                case DialogueConnectionKind.Output when request.Node is DiagNode diagNode
                                                        && request.PinIndex >= 0
                                                        && request.PinIndex < diagNode.Outlinks.Count:
                    {
                        DBox.OutputLink outLink = diagNode.Outlinks[request.PinIndex];
                        heading = "Break Outgoing Connection";
                        pinLabel = string.IsNullOrWhiteSpace(outLink.Desc) ? $"Output {request.PinIndex + 1}" : outLink.Desc;
                        for (int j = 0; j < outLink.Links.Count; j++)
                        {
                            int targetNodeId = outLink.Links[j];
                            string targetLabel = targetNodeId >= 1000 ? $"R{targetNodeId - 1000}" : $"E{targetNodeId}";
                            DiagNode targetObj = CurrentObjects.OfType<DiagNode>().FirstOrDefault(n => n.NodeID == targetNodeId);
                            string description = !string.IsNullOrWhiteSpace(outLink.Detail)
                                ? outLink.Detail
                                : targetObj?.Node?.Line;
                            entries.Add(new DialogueBreakableConnection(
                                targetLabel,
                                string.IsNullOrWhiteSpace(description) ? null : description,
                                diagNode,
                                request.PinIndex,
                                null));
                        }
                        break;
                    }

                case DialogueConnectionKind.Input when request.Node is DiagNode targetNode
                                                       && targetNode.InLinks != null
                                                       && request.PinIndex >= 0
                                                       && request.PinIndex < targetNode.InLinks.Count:
                    {
                        DBox.InputLink inputLink = targetNode.InLinks[request.PinIndex];
                        pinLabel = string.IsNullOrWhiteSpace(inputLink.Desc) ? "In" : inputLink.Desc;
                        heading = string.Equals(pinLabel, "Start", StringComparison.OrdinalIgnoreCase)
                            ? "Break Start Connection"
                            : "Break Incoming Connection";

                        foreach (DiagEdEdge edge in inputLink.Edges.Distinct())
                        {
                            if (edge?.originator is DStart startNode)
                            {
                                if (SelectedConv.StartingList.ContainsKey(startNode.Order))
                                {
                                    entries.Add(new DialogueBreakableConnection(
                                        startNode.ListName,
                                        $"Start order #{startNode.Order + 1}",
                                        null,
                                        -1,
                                        startNode.Order));
                                }
                            }
                            else if (edge?.originator is DiagNode sourceNode)
                            {
                                int outlinkIdx = sourceNode.FindOutlinkIndex(edge);
                                if (outlinkIdx < 0)
                                {
                                    continue;
                                }

                                string sourceLabel = GetDialogueGraphNodeLabel(sourceNode);
                                string itemLabel;
                                string itemDesc;
                                if (sourceNode is DiagNodeEntry entrySource && outlinkIdx < entrySource.Outlinks.Count)
                                {
                                    DBox.OutputLink outLink = entrySource.Outlinks[outlinkIdx];
                                    string category = DObj.GetReplyCategoryAcronym(outLink.RCat);
                                    itemLabel = $"{sourceLabel} — Link #{outlinkIdx + 1} ({category})";
                                    string paraphrase = !string.IsNullOrWhiteSpace(outLink.Detail)
                                        ? outLink.Detail
                                        : (outlinkIdx < entrySource.Links.Count ? entrySource.Links[outlinkIdx].ReplyLine : null);
                                    itemDesc = !string.IsNullOrWhiteSpace(paraphrase)
                                        ? paraphrase
                                        : entrySource.Node?.Line;
                                }
                                else
                                {
                                    itemLabel = $"{sourceLabel} — Link #{outlinkIdx + 1}";
                                    itemDesc = sourceNode.Node?.Line;
                                }

                                entries.Add(new DialogueBreakableConnection(
                                    itemLabel,
                                    string.IsNullOrWhiteSpace(itemDesc) ? null : itemDesc,
                                    sourceNode,
                                    outlinkIdx,
                                    null));
                            }
                        }
                        break;
                    }
            }

            return entries;
        }

        private void RemoveDialogueBreakableConnections(DiagNode targetNode, IReadOnlyList<DialogueBreakableConnection> toRemove)
        {
            List<int> startOrdersToRemove = toRemove
                .Where(item => item.StartOrder.HasValue)
                .Select(item => item.StartOrder.Value)
                .Distinct()
                .ToList();

            if (startOrdersToRemove.Count > 0)
            {
                RemoveStartOrders(startOrdersToRemove);
            }

            foreach (IGrouping<DiagNode, DialogueBreakableConnection> sourceGroup in toRemove
                         .Where(item => item.SourceNode != null && item.OutlinkIndex >= 0)
                         .GroupBy(item => item.SourceNode))
            {
                sourceGroup.Key.RemoveOutlinks(sourceGroup.Select(item => item.OutlinkIndex));
            }

            if (targetNode != null && inlineLinkEditorNode?.NodeUID == targetNode.NodeUID)
            {
                LoadInlineLinkEditor(targetNode);
            }
        }

        private void RemoveStartOrders(IReadOnlyCollection<int> ordersToRemove)
        {
            if (SelectedConv == null || ordersToRemove.Count == 0)
            {
                return;
            }

            var removeSet = ordersToRemove.Where(order => SelectedConv.StartingList.ContainsKey(order)).ToHashSet();
            if (removeSet.Count == 0)
            {
                return;
            }

            if (SelectedConv.StartingList.Count - removeSet.Count < 1)
            {
                const string message = "A conversation must retain at least one start node.";
                if (BreakConnectionNoticeOverride != null)
                {
                    BreakConnectionNoticeOverride(message);
                }
                else
                {
                    MessageBox.Show(message, "Dialogue Editor");
                }
                return;
            }

            var existingStartPositions = CurrentObjects
                .OfType<DStart>()
                .ToDictionary(s => s.Order, s => new PointF(s.X + s.OffsetX, s.Y + s.OffsetY));

            var remainingStarts = SelectedConv.StartingList
                .OrderBy(kvp => kvp.Key)
                .Where(kvp => !removeSet.Contains(kvp.Key))
                .ToList();

            var preferredPositions = new Dictionary<int, PointF>();
            SelectedConv.StartingList.Clear();
            for (int i = 0; i < remainingStarts.Count; i++)
            {
                SelectedConv.StartingList.Add(i, remainingStarts[i].Value);
                if (existingStartPositions.TryGetValue(remainingStarts[i].Key, out PointF oldPos))
                {
                    preferredPositions[i] = oldPos;
                }
            }

            ApplyStartMutationInPlace(preferredPositions);
        }

        private void PopulateDialogueNodeBreakLinksMenu(
            ContextMenu contextMenu,
            DiagNode node,
            string breakLinksMenuName,
            string inputLinksMenuName,
            string outputLinksMenuName,
            string breakAllLinksMenuName)
        {
            if (contextMenu.GetChild(breakLinksMenuName) is not MenuItem breakLinksMenuItem
                || breakLinksMenuItem.GetChild(inputLinksMenuName) is not MenuItem inputLinksMenuItem
                || breakLinksMenuItem.GetChild(outputLinksMenuName) is not MenuItem outputLinksMenuItem
                || breakLinksMenuItem.GetChild(breakAllLinksMenuName) is not MenuItem breakAllLinksMenuItem)
            {
                return;
            }

            inputLinksMenuItem.Items.Clear();
            outputLinksMenuItem.Items.Clear();

            foreach (DiagEdEdge edge in node.InputEdges.Distinct().ToArray())
            {
                // Start links are managed by the start-node editor because a conversation must retain a start.
                if (edge.originator is not DiagNode source || source.FindOutlinkIndex(edge) < 0)
                {
                    continue;
                }

                var item = new MenuItem
                {
                    Header = $"Break link from {GetDialogueGraphNodeLabel(source)} to {GetDialogueGraphNodeLabel(node)}"
                };
                item.Click += (_, _) =>
                {
                    source.RemoveOutlink(edge);
                    if (inlineLinkEditorNode?.NodeUID == node.NodeUID)
                    {
                        LoadInlineLinkEditor(node);
                    }
                };
                inputLinksMenuItem.Items.Add(item);
            }

            for (int i = 0; i < node.Outlinks.Count; i++)
            {
                for (int j = 0; j < node.Outlinks[i].Links.Count; j++)
                {
                    int targetNodeId = node.Outlinks[i].Links[j];
                    string targetLabel = targetNodeId >= 1000 ? $"R{targetNodeId - 1000}" : $"E{targetNodeId}";
                    var item = new MenuItem
                    {
                        Header = $"Break link from {GetDialogueGraphNodeLabel(node)} to {targetLabel}"
                    };
                    int linkConnection = i;
                    int linkIndex = j;
                    item.Click += (_, _) => node.RemoveOutlink(linkConnection, linkIndex);
                    outputLinksMenuItem.Items.Add(item);
                }
            }

            inputLinksMenuItem.Visibility = inputLinksMenuItem.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            outputLinksMenuItem.Visibility = outputLinksMenuItem.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            bool hasLinks = inputLinksMenuItem.Items.Count > 0 || outputLinksMenuItem.Items.Count > 0;
            breakLinksMenuItem.Visibility = hasLinks ? Visibility.Visible : Visibility.Collapsed;
            breakAllLinksMenuItem.Visibility = hasLinks ? Visibility.Visible : Visibility.Collapsed;
        }

        public void OpenNodeContextMenu(DObj obj)
        {
            if (obj is DStart dStart)
            {
                if (FindResource("startnodeContextMenu") is ContextMenu contextMenu)
                {
                    foreach (var oldselection in SelectedObjects)
                    {
                        oldselection.IsSelected = false;
                    }
                    SelectedObjects.ClearEx();
                    dStart.IsSelected = true;
                    SelectedObjects.Add(dStart);

                    Start_ListBox.SelectedIndex = dStart.Order;
                    SetUIMode(3, false);
                    contextMenu.DataContext = this;
                    contextMenu.IsOpen = true;
                    graphEditor.DisableDragging();
                }
            }
            else if (obj is DiagNodeReply dreply)
            {
                if (FindResource("replynodeContextMenu") is ContextMenu contextMenu)
                {
                    if (contextMenu.GetChild("replyPasteOutgoingConnectionsMenuItem") is MenuItem replyPasteMenuItem)
                    {
                        replyPasteMenuItem.IsEnabled = copiedOutgoingConnections != null && copiedOutgoingConnectionsAreReplyNode;
                    }
                    if (contextMenu.GetChild("replyLinkEditContextMenu") is MenuItem editHeader)
                    {
                        editHeader.Background = new System.Windows.Media.SolidColorBrush(DObj.replyColor.ToWPFColor());
                    }
                    PopulateDialogueNodeBreakLinksMenu(contextMenu, dreply, "breakLinksMenuItem", "inputLinksMenuItem", "outputLinksMenuItem", "breakAllLinksMenuItem");
                    DialogueNode_Selected(dreply);
                    contextMenu.DataContext = this;
                    contextMenu.IsOpen = true;
                    graphEditor.DisableDragging();
                }
            }
            else if (obj is DiagNodeEntry dentry)
            {
                if (FindResource("entrynodeContextMenu") is ContextMenu contextMenu)
                {
                    if (contextMenu.GetChild("entryPasteOutgoingConnectionsMenuItem") is MenuItem entryPasteMenuItem)
                    {
                        entryPasteMenuItem.IsEnabled = copiedOutgoingConnections != null && !copiedOutgoingConnectionsAreReplyNode;
                    }
                    if (contextMenu.GetChild("entryLinkEditContextMenu") is MenuItem editHeader)
                    {
                        editHeader.Background = new System.Windows.Media.SolidColorBrush(DObj.entryColor.ToWPFColor());
                    }

                    PopulateDialogueNodeBreakLinksMenu(contextMenu, dentry, "ebreakLinksMenuItem", "einputLinksMenuItem", "eoutputLinksMenuItem", "ebreakAllLinksMenuItem");
                    DialogueNode_Selected(dentry);
                    contextMenu.DataContext = this;
                    contextMenu.IsOpen = true;
                    graphEditor.DisableDragging();
                }
            }
        }
        private void ContextMenu_Closed(object sender, RoutedEventArgs e)
        {
            graphEditor.AllowDragging();
            Focus(); //this will make window bindings work, as context menu is not part of the visual tree, and focus will be on there if the user clicked it.
        }
        private void GotoButton_Click(object sender, RoutedEventArgs e)
        {
            GotoPopup.IsOpen = !GotoPopup.IsOpen;
        }

        private void DialogueEditorWPF_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (GotoPopup.IsOpen && !GotoButton.IsMouseOver && GotoPopup.Child?.IsMouseOver != true)
            {
                GotoPopup.IsOpen = false;
            }
        }

        private void GotoPopup_Opened(object sender, EventArgs e)
        {
            GotoSearchBox.Clear();
            suppressGotoSelectionNavigate = true;
            try
            {
                GotoList.SelectedItem = null;
            }
            finally
            {
                suppressGotoSelectionNavigate = false;
            }
            GotoSearchBox.Focus();
        }

        private void GotoSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ICollectionView view = CollectionViewSource.GetDefaultView(GotoList.ItemsSource);
            string searchText = GotoSearchBox.Text;
            view.Filter = item => string.IsNullOrWhiteSpace(searchText)
                                  || item is DObj obj
                                  && obj.ListName.Contains(searchText, StringComparison.CurrentCultureIgnoreCase);
        }

        private void GotoSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                GotoPopup.IsOpen = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Down && GotoList.Items.Count > 0)
            {
                suppressGotoSelectionNavigate = true;
                try
                {
                    GotoList.SelectedIndex = 0;
                    GotoList.Focus();
                    if (GotoList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem firstItem)
                    {
                        firstItem.Focus();
                    }
                }
                finally
                {
                    suppressGotoSelectionNavigate = false;
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && GotoList.Items.Count > 0)
            {
                GoToObject(GotoList.SelectedItem ?? GotoList.Items[0]);
                e.Handled = true;
            }
        }

        private void GotoList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                GotoPopup.IsOpen = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && GotoList.SelectedItem != null)
            {
                GoToObject(GotoList.SelectedItem);
                e.Handled = true;
            }
        }

        private void GotoList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressGotoSelectionNavigate || GotoList.SelectedItem == null)
            {
                return;
            }

            if (Mouse.LeftButton == MouseButtonState.Pressed)
            {
                GoToObject(GotoList.SelectedItem);
            }
        }

        private void GoToObject(object selectedItem)
        {
            if (selectedItem is DiagNode dnode)
            {
                DialogueNode_Selected(dnode);
            }
            if (selectedItem is DObj o)
            {
                graphEditor.Camera.AnimateViewToCenterBounds(o.GlobalFullBounds, false, 100);
                graphEditor.Refresh();
            }

            GotoPopup.IsOpen = false;
        }
        private void UpdateLayoutDefaults(object obj)
        {
            string command = obj as string;
            bool needsRegen = false;
            bool forceRegen = false;
            switch (command)
            {
                case "Lay_Manual":
                    SaveViewMode = ESaveViewMode.ManualSave;
                    break;
                case "Lay_AutoSave":
                    SaveViewMode = 0;
                    if (CurrentObjects.Any())
                    {
                        SetupConvJSON(SelectedConv.Export);
                    }
                    break;
                case "Lay_AutoGen":
                    SaveViewMode = ESaveViewMode.AutoGenerate;
                    break;
                case "Auto_Column":
                    LayoutMode = 0;
                    needsRegen = true;
                    break;
                case "Auto_Waterfall":
                    LayoutMode = ELayoutMode.Waterfall;
                    needsRegen = true;
                    break;
                case "Auto_AdvColumn":
                    LayoutMode = ELayoutMode.AdvancedColumn;
                    needsRegen = true;
                    break;
                case "Toggle_Output":
                    DObj.OutputNumbers = HideEntryOutput_MenuItem.IsChecked;
                    forceRegen = true;
                    break;
                case "Toggle_LineAtTop":
                    DBox.LinesAtTop = ShowLinesOnTop_MenuItem.IsChecked;
                    forceRegen = true;
                    break;
                case "Toggle_HideUnrelatedConnectionsOnSelection":
                    hideUnrelatedConnectionsOnSelection = HideUnrelatedConnectionsOnSelection_MenuItem.IsChecked;
                    break;
                default:
                    break;
            }
            ManualSaveView_MenuItem.IsChecked = false;
            AutoGenView_MenuItem.IsChecked = false;
            AutoSaveView_MenuItem.IsChecked = false;
            Waterfall_MenuItem.IsChecked = false;
            Column_MenuItem.IsChecked = false;
            AdvColumn_MenuItem.IsChecked = false;
            switch (SaveViewMode)
            {
                case ESaveViewMode.ManualSave:
                    ManualSaveView_MenuItem.IsChecked = true;
                    break;
                case ESaveViewMode.AutoGenerate:
                    AutoGenView_MenuItem.IsChecked = true;
                    break;
                default: //in case non valid reset
                    AutoSaveView_MenuItem.IsChecked = true;
                    SaveViewMode = 0;
                    break;
            }
            switch (LayoutMode)
            {
                case ELayoutMode.Waterfall:
                    Waterfall_MenuItem.IsChecked = true;
                    break;
                case ELayoutMode.AdvancedColumn:
                    AdvColumn_MenuItem.IsChecked = true;
                    break;
                default: //in case non valid reset
                    Column_MenuItem.IsChecked = true;
                    LayoutMode = 0;
                    break;
            }
            DBox.LinesAtTop = ShowLinesOnTop_MenuItem.IsChecked;
            DObj.OutputNumbers = HideEntryOutput_MenuItem.IsChecked;
            hideUnrelatedConnectionsOnSelection = HideUnrelatedConnectionsOnSelection_MenuItem.IsChecked;

            if (CurrentObjects.Any() && ((needsRegen && SaveViewMode == ESaveViewMode.AutoGenerate) || forceRegen))
            {
                RefreshView();
            }

            UpdateSelectedConnectionHighlighting();
            graphEditor?.Refresh();
        }
        private void GenderTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source is TabControl tabctrl)
            {
                faceFXEditorTabControl.SelectedIndex = tabctrl.SelectedIndex;
            }
        }
        private void TestPaths()
        {
            if (SelectedConv.AutoGenerateSpeakerArrays())
            {
                MessageBox.Show("There are possible looping pathways to this conversation.\r\nThis can be a problem unless the player has control of the loop via choices.", "Dialogue Editor");
            }
            else
            {
                MessageBox.Show("No looping paths in the conversation.", "Dialogue Editor");
            }
        }

        //TEMPORARY UNTIL NEW BUILD
        private void OpenInInterpViewer_Clicked(ExportEntry exportEntry)
        {
            var p = new InterpEditorWindow();
            ShowWindowAtFront(p);
            p.LoadFile(exportEntry.FileRef.FilePath);
            if (exportEntry.ObjectName == "InterpData")
            {
                p.SelectedInterpData = exportEntry;
            }
        }

        private void OpenInAction(object obj)
        {
            string tool = obj as string;
            switch (tool)
            {
                case "PackEdLvl":
                    if (TryGetBaseConversationReferenceTarget(Level, out string basePackagePath, out int basePackageTargetUIndex))
                    {
                        OpenInToolkit("PackageEditor", basePackageTargetUIndex, basePackagePath);
                    }
                    else
                    {
                        OpenInToolkit("PackageEditor", 0, Level);
                    }
                    break;
                case "PackEdConv":
                    if (SelectedConv != null)
                    {
                        OpenInToolkit("PackageEditor", SelectedConv.UIndex);
                    }
                    break;
                case "PackEdLine":
                    if (SelectedDialogueNode?.InterpData != null)
                    {
                        OpenInToolkit("PackageEditor", SelectedDialogueNode.InterpData.UIndex, SelectedDialogueNode.InterpData.FileRef.FilePath);
                    }
                    break;
                case "PackEd_StreamM":
                    if (SelectedDialogueNode?.WwiseStream_Male != null)
                    {
                        OpenInToolkit("PackageEditor", SelectedDialogueNode.WwiseStream_Male.UIndex, SelectedDialogueNode.WwiseStream_Male.FileRef.FilePath);
                    }
                    break;
                case "PackEd_StreamF":
                    if (SelectedDialogueNode?.WwiseStream_Female != null)
                    {
                        OpenInToolkit("PackageEditor", SelectedDialogueNode.WwiseStream_Female.UIndex, SelectedDialogueNode.WwiseStream_Female.FileRef.FilePath);
                    }
                    break;
                case "PackEdFaceFXSpkrM":
                    if (SelectedSpeaker?.FaceFX_Male != null)
                    {
                        OpenInToolkit("PackageEditor", SelectedSpeaker.FaceFX_Male.UIndex);
                    }
                    break;
                case "PackEdFaceFXSpkrF":
                    if (SelectedSpeaker?.FaceFX_Female != null)
                    {
                        OpenInToolkit("PackageEditor", SelectedSpeaker.FaceFX_Female.UIndex);
                    }
                    break;
                case "SeqEdLvl":
                    if (TryGetBaseConversationReferenceTarget(Level, out string baseSequencePath, out int baseSequenceTargetUIndex))
                    {
                        OpenInToolkit("SequenceEditor", baseSequenceTargetUIndex, baseSequencePath);
                    }
                    else
                    {
                        OpenInToolkit("SequenceEditor", 0, Level);
                    }
                    break;
                case "SeqEdNode":
                    if (SelectedConv?.Sequence != null)
                    {
                        if (SelectedConv.Sequence.UIndex < 0)
                        {
                            OpenInToolkit("SequenceEditor", 0, Level);
                        }
                        else
                        {
                            OpenInToolkit("SequenceEditor", SelectedConv.Sequence.UIndex);
                        }
                    }
                    break;
                case "SeqEdLine":
                    if (SelectedDialogueNode?.InterpData != null)
                    {
                        OpenInToolkit("SequenceEditor", SelectedDialogueNode.InterpData.UIndex, SelectedDialogueNode.InterpData.FileRef.FilePath);
                    }
                    break;
                case "FaceFXNS":
                    if (SelectedConv?.NonSpkrFFX != null)
                    {
                        OpenInToolkit("FaceFXEditor", SelectedConv.NonSpkrFFX.UIndex);
                    }
                    break;
                case "FaceFXSpkrM":
                    if (SelectedSpeaker.FaceFX_Male != null)
                    {
                        if (Pcc.IsImport(SelectedSpeaker.FaceFX_Male.UIndex))
                        {
                            OpenInToolkit("FaceFXEditor", 0,
                                Level); //CAN SEND TO THE CORRECT EXPORT IN THE NEW FILE LOAD?
                        }
                        else
                        {
                            OpenInToolkit("FaceFXEditor", SelectedSpeaker.FaceFX_Male.UIndex);
                        }
                    }
                    break;
                case "FaceFXSpkrF":
                    if (SelectedSpeaker.FaceFX_Female != null)
                    {
                        if (Pcc.IsImport(SelectedSpeaker.FaceFX_Female.UIndex))
                        {
                            OpenInToolkit("FaceFXEditor", 0, Level);
                        }
                        else
                        {
                            OpenInToolkit("FaceFXEditor", SelectedSpeaker.FaceFX_Female.UIndex);
                        }
                    }
                    break;
                case "FaceFXLineM":
                    if (SelectedDialogueNode.SpeakerTag?.FaceFX_Male != null)
                    {
                        OpenInToolkit("FaceFXEditor", SelectedDialogueNode.SpeakerTag.FaceFX_Male.UIndex, null, SelectedDialogueNode.FaceFX_Male);
                    }
                    break;
                case "FaceFXLineF":
                    if (SelectedDialogueNode.SpeakerTag?.FaceFX_Female != null)
                    {
                        OpenInToolkit("FaceFXEditor", SelectedDialogueNode.SpeakerTag.FaceFX_Female.UIndex, null,
                            SelectedDialogueNode.FaceFX_Female);
                    }
                    break;
                case "SoundP_Bank":
                    if (SelectedConv.WwiseBank != null)
                    {
                        ShowWindowAtFront(new SoundplorerWPF(SelectedConv.WwiseBank));
                    }
                    break;
                case "SoundP_StreamM":
                    if (SelectedDialogueNode?.WwiseStream_Male != null)
                    {
                        ShowWindowAtFront(new SoundplorerWPF(SelectedDialogueNode.WwiseStream_Male));
                    }
                    break;
                case "SoundP_StreamF":
                    if (SelectedDialogueNode?.WwiseStream_Female != null)
                    {
                        ShowWindowAtFront(new SoundplorerWPF(SelectedDialogueNode.WwiseStream_Female));
                    }
                    break;
                case "InterpEdLine":
                    if (SelectedDialogueNode.InterpData != null)
                    {
                        OpenInInterpViewer_Clicked(SelectedDialogueNode.InterpData);
                    }
                    break;
                case "PlotDbCnd":
                    {
                        int cndId = SelectedDialogueNode.ConditionalOrBool;
                        if (cndId > 0)
                        {
                            if (SelectedDialogueNode.FiresConditional && (Pcc.Game.IsGame3() || Pcc.Game is MEGame.LE1 or MEGame.LE2 or MEGame.ME1 or MEGame.ME2))
                            {
                                string matchedFile = BioAutoConditionalsHelper.FindConditionalFileContainingId(Pcc.Game, cndId);

                                if (matchedFile != null)
                                {
                                    var cndEd = new ConditionalsEditorWindow();
                                    cndEd.Show();
                                    cndEd.LoadFile(matchedFile, cndId);
                                }
                                else
                                {
                                    string expectedFormat = Pcc.Game.IsGame3() ? ".cnd file" : "PlotManager or DLC Startup package";
                                    MessageBox.Show($"Could not find conditional {cndId} in any mounted {expectedFormat}.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                                }
                            }
                            else
                            {
                                // Bool or non-Game3 conditional: open in Plot Database
                                PlotElement element = SelectedDialogueNode.FiresConditional
                                    ? PlotDatabases.FindPlotConditionalByID(cndId, Pcc.Game)
                                    : PlotDatabases.FindPlotBoolByID(cndId, Pcc.Game);
                                if (element != null)
                                {
                                    var plotDb = new Tools.PlotDatabase.PlotManagerWindow(Pcc.Game, element);
                                    plotDb.Show();
                                }
                                else
                                {
                                    MessageBox.Show($"Could not find {(SelectedDialogueNode.FiresConditional ? "conditional" : "bool")} {cndId} in the plot database.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                                }
                            }
                        }
                    }
                    break;
                case "PlotDbTrans":
                    {
                        int transId = SelectedDialogueNode.Transition;
                        if (transId > 0)
                        {
                            IEnumerable<string> plotFiles = Pcc.Game switch
                            {
                                MEGame.ME3 or MEGame.LE3 => MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                                    .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, Pcc.Game))
                                    .Select(dir => Path.Combine(dir, Pcc.Game.CookedDirName(), $"Startup_{MELoadedDLC.GetDLCNameFromDir(dir)}_INT.pcc"))
                                    .Append(Path.Combine(MEDirectories.GetCookedPath(Pcc.Game), "SFXGameInfoSP_SF.pcc"))
                                    .Where(File.Exists),
                                MEGame.ME2 or MEGame.LE2 => MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                                    .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, Pcc.Game))
                                    .Select(dir => Path.Combine(dir, Pcc.Game.CookedDirName(), $"Startup_{MELoadedDLC.GetDLCNameFromDir(dir)}_INT.pcc"))
                                    .Append(Path.Combine(MEDirectories.GetCookedPath(Pcc.Game), "Startup_INT.pcc"))
                                    .Where(File.Exists),
                                MEGame.LE1 => MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                                    .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, Pcc.Game))
                                    .SelectMany(dir =>
                                    {
                                        string cookedDir = Path.Combine(dir, Pcc.Game.CookedDirName());
                                        string dlcName = MELoadedDLC.GetDLCNameFromDir(dir);
                                        return new[]
                                        {
                                            Path.Combine(cookedDir, $"Startup_{dlcName}_INT.pcc"),
                                            Path.Combine(cookedDir, $"Startup_{dlcName}.pcc")
                                        };
                                    })
                                    .Append(Path.Combine(MEDirectories.GetCookedPath(Pcc.Game), "BIOC_Materials.pcc"))
                                    .Where(File.Exists),
                                MEGame.ME1 => MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                                    .OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, Pcc.Game))
                                    .Select(dir => Path.Combine(dir, Pcc.Game.CookedDirName(), $@"Packages\PlotManagerAuto{MELoadedDLC.GetDLCNameFromDir(dir)}.upk"))
                                    .Append(Path.Combine(MEDirectories.GetCookedPath(Pcc.Game), @"Packages\PlotManagerAuto.upk"))
                                    .Where(File.Exists),
                                _ => Enumerable.Empty<string>()
                            };

                            string matchedFile = null;
                            foreach (var plotFile in plotFiles)
                            {
                                using IMEPackage pcc = MEPackageHandler.OpenMEPackage(plotFile);
                                if (StateEventMapView.TryFindStateEventMap(pcc, out ExportEntry export))
                                {
                                    var stateEventMap = BinaryBioStateEventMap.Load(export);
                                    if (stateEventMap.StateEvents.ContainsKey(transId))
                                    {
                                        matchedFile = plotFile;
                                        break;
                                    }
                                }
                            }

                            if (matchedFile != null)
                            {
                                var plotEd = new PlotEditorWindow();
                                plotEd.Show();
                                plotEd.LoadFile(matchedFile);
                                plotEd.GoToStateEvent(transId);
                            }
                            else
                            {
                                MessageBox.Show($"Could not find transition {transId} in any mounted state event map.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                            }
                        }
                    }
                    break;
                default:
                    OpenInToolkit(tool);
                    break;
            }
        }

        private bool CanOpenIn(object obj)
        {
            string tool = obj as string;
            return tool switch
            {
                "PackEdLvl" => Pcc != null && !string.IsNullOrWhiteSpace(Level),
                "PackEdConv" => Pcc != null && SelectedConv != null,
                "PackEdLine" => SelectedDialogueNode?.InterpData != null,
                "PackEd_StreamM" => SelectedDialogueNode?.WwiseStream_Male != null,
                "PackEd_StreamF" => SelectedDialogueNode?.WwiseStream_Female != null,
                "PackEdFaceFXSpkrM" => SelectedSpeaker?.FaceFX_Male != null,
                "PackEdFaceFXSpkrF" => SelectedSpeaker?.FaceFX_Female != null,
                "SeqEdLvl" => Pcc != null && !string.IsNullOrWhiteSpace(Level),
                "SeqEdNode" => Pcc != null && SelectedConv?.Sequence != null,
                "SeqEdLine" => SelectedDialogueNode?.InterpData != null,
                "FaceFXNS" => SelectedConv?.NonSpkrFFX != null,
                "FaceFXSpkrM" => SelectedSpeaker?.FaceFX_Male != null,
                "FaceFXSpkrF" => SelectedSpeaker?.FaceFX_Female != null,
                "FaceFXLineM" => SelectedDialogueNode?.SpeakerTag?.FaceFX_Male != null,
                "FaceFXLineF" => SelectedDialogueNode?.SpeakerTag?.FaceFX_Female != null,
                "SoundP_Bank" => SelectedConv?.WwiseBank != null,
                "SoundP_StreamM" => SelectedDialogueNode?.WwiseStream_Male != null,
                "SoundP_StreamF" => SelectedDialogueNode?.WwiseStream_Female != null,
                "InterpEdLine" => SelectedDialogueNode?.InterpData != null,
                "PlotDbCnd" => Pcc != null && SelectedDialogueNode != null && SelectedDialogueNode.ConditionalOrBool > 0,
                "PlotDbTrans" => Pcc != null && SelectedDialogueNode != null && SelectedDialogueNode.Transition > 0,
                _ => Pcc != null
            };
        }

        private bool TryGetBaseConversationReferenceTarget(string filename, out string filePath, out int targetUIndex)
        {
            filePath = null;
            targetUIndex = 0;

            if (SelectedConv?.Export == null || string.IsNullOrWhiteSpace(filename) || !TryResolveToolkitFilePath(filename, out filePath))
            {
                return false;
            }

            try
            {
                using IMEPackage basePackage = MEPackageHandler.OpenMEPackage(filePath, forceLoadFromDisk: true);
                IEntry conversationEntry = basePackage.Imports.FirstOrDefault(imp => imp.ClassName == "BioConversation"
                                                                                      && string.Equals(imp.InstancedFullPath, SelectedConv.Export.InstancedFullPath, StringComparison.OrdinalIgnoreCase));
                conversationEntry ??= basePackage.Imports.FirstOrDefault(imp => imp.ClassName == "BioConversation"
                                                                                && string.Equals(imp.ObjectName.Instanced, SelectedConv.Export.ObjectName.Instanced, StringComparison.OrdinalIgnoreCase));
                conversationEntry ??= basePackage.Exports.FirstOrDefault(exp => exp.ClassName == "BioConversation"
                                                                                && string.Equals(exp.InstancedFullPath, SelectedConv.Export.InstancedFullPath, StringComparison.OrdinalIgnoreCase));
                conversationEntry ??= basePackage.Exports.FirstOrDefault(exp => exp.ClassName == "BioConversation"
                                                                                && string.Equals(exp.ObjectName.Instanced, SelectedConv.Export.ObjectName.Instanced, StringComparison.OrdinalIgnoreCase));

                if (conversationEntry == null)
                {
                    return false;
                }

                targetUIndex = conversationEntry.GetEntriesThatReferenceThisOne()
                    .Keys
                    .OfType<ExportEntry>()
                    .OrderBy(exp => exp.UIndex)
                    .Select(exp => exp.UIndex)
                    .FirstOrDefault();

                return targetUIndex > 0;
            }
            catch (Exception ex) when (!App.IsDebug)
            {
                Debug.WriteLine($"Failed to resolve base conversation reference target in '{filePath}': {ex.Message}");
                return false;
            }
        }

        private static void ShowWindowAtFront(System.Windows.Window targetWindow)
        {
            if (targetWindow == null)
            {
                return;
            }

            if (!targetWindow.IsVisible)
            {
                targetWindow.Show();
            }

            targetWindow.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (!targetWindow.IsVisible)
                {
                    return;
                }

                if (targetWindow.WindowState == System.Windows.WindowState.Minimized)
                {
                    targetWindow.WindowState = System.Windows.WindowState.Normal;
                }

                bool wasTopmost = targetWindow.Topmost;
                targetWindow.Topmost = true;
                targetWindow.Activate();
                targetWindow.Focus();
                targetWindow.Topmost = wasTopmost;
            }));
        }

        private void OpenInToolkit(string tool, int uIndex = 0, string filename = null, string param = null)
        {
            if (!TryResolveToolkitFilePath(filename, out string filePath))
            {
                return;
            }

            switch (tool)
            {

                case "FaceFXEditor":
                    if (Pcc.IsUExport(uIndex) && param != null)
                    {
                        var faceFxEditor = new FaceFXEditorWindow(Pcc.GetUExport(uIndex), param);
                        ShowWindowAtFront(faceFxEditor);
                    }
                    else if (Pcc.IsUExport(uIndex))
                    {
                        var faceFxEditor = new FaceFXEditorWindow(Pcc.GetUExport(uIndex));
                        ShowWindowAtFront(faceFxEditor);
                    }
                    else
                    {
                        var facefxEditor = new FaceFXEditorWindow();
                        facefxEditor.LoadFile(filePath);
                        ShowWindowAtFront(facefxEditor);
                    }
                    break;
                case "PackageEditor":
                    var packEditor = new PackageEditorWindow();
                    if (Pcc.IsUExport(uIndex) && filePath == Pcc.FilePath)
                    {
                        packEditor.LoadFile(Pcc.FilePath, uIndex);
                    }
                    else
                    {
                        packEditor.LoadFile(filePath, uIndex);
                    }
                    ShowWindowAtFront(packEditor);
                    break;
                case "SoundplorerWPF":
                    if (Pcc.TryGetUExport(uIndex, out ExportEntry soundplorerExp))
                    {
                        var soundplorer = new SoundplorerWPF(soundplorerExp);
                        ShowWindowAtFront(soundplorer);
                    }
                    else
                    {
                        var soundplorerWPF = new SoundplorerWPF();
                        soundplorerWPF.LoadFile(Pcc.FilePath);
                        ShowWindowAtFront(soundplorerWPF);
                    }
                    break;
                case "SequenceEditor":
                    if (Pcc.IsUExport(uIndex) && filePath == Pcc.FilePath)
                    {
                        var sequenceEditor = new SequenceEditorWPF(Pcc.GetUExport(uIndex));
                        ShowWindowAtFront(sequenceEditor);
                    }
                    else
                    {
                        var seqEditor = new SequenceEditorWPF();
                        if (uIndex != 0)
                        {
                            seqEditor.LoadFileAndGoTo(filePath, uIndex);
                        }
                        else seqEditor.LoadFile(filePath);
                        ShowWindowAtFront(seqEditor);
                    }
                    break;
            }
        }

        private bool TryResolveToolkitFilePath(string filename, out string filePath)
        {
            filePath = null;
            if (filename == null)
            {
                filePath = Pcc.FilePath;
                return true;
            }

            if (File.Exists(filename))
            {
                filePath = filename;
                return true;
            }

            if (MELoadedFiles.TryGetHighestMountedFile(Pcc.Game, filename, out filePath))
            {
                return true;
            }

            string pccDir = Path.GetDirectoryName(Pcc?.FilePath);
            if (!string.IsNullOrEmpty(pccDir))
            {
                filePath = Path.Combine(pccDir, filename);
                if (File.Exists(filePath))
                {
                    return true;
                }
            }

            string rootPath = Pcc.Game switch
            {
                MEGame.ME1 => ME1Directory.DefaultGamePath,
                MEGame.ME2 => ME2Directory.DefaultGamePath,
                MEGame.ME3 => ME3Directory.DefaultGamePath,
                MEGame.LE1 => LE1Directory.DefaultGamePath,
                MEGame.LE2 => LE2Directory.DefaultGamePath,
                MEGame.LE3 => LE3Directory.DefaultGamePath,
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
            {
                filePath = Directory.EnumerateFiles(rootPath, filename, SearchOption.AllDirectories).FirstOrDefault();
                if (filePath != null)
                {
                    var dlg = MessageBox.Show($"Opening level at {filePath}", "Dialogue Editor", MessageBoxButton.OKCancel);
                    if (dlg != MessageBoxResult.Cancel)
                    {
                        return true;
                    }
                }
            }

            MessageBox.Show($"File {filename} not found.");
            filePath = null;
            return false;
        }

        public void TrySelectStrRef(int strRef, bool suppressErrorMessageBox = false)
        {
            var selectedObj = SelectedObjects.FirstOrDefault();
            DiagNode tgt = CurrentObjects.AfterThenBefore(selectedObj).OfType<DiagNode>().FirstOrDefault(d => d.Node.LineStrRef == strRef);
            if (tgt != null)
            {
                DialogueNode_Selected(tgt);
                graphEditor.Camera.AnimateViewToCenterBounds(tgt.GlobalFullBounds, false, 100);
                graphEditor.Refresh();
            }
            else if (suppressErrorMessageBox == false)
            {
                MessageBox.Show($"StringRef \"{strRef}\" not found");
            }
        }

        private string searchtext = "";
        private void SearchDialogue()
        {
            const string input = "Enter a TLK StringRef or the part of a line.";
            searchtext = PromptDialog.Prompt(this, input, "Search Dialogue", searchtext, true);

            if (!string.IsNullOrEmpty(searchtext))
            {
                var selectedObj = SelectedObjects.FirstOrDefault();
                DiagNode tgt = CurrentObjects.AfterThenBefore(selectedObj).OfType<DiagNode>().FirstOrDefault(d => d.Node.LineStrRef.ToString().Contains(searchtext)
                                                                                                               || (d.Node.Line?.Contains(searchtext, StringComparison.InvariantCultureIgnoreCase) ?? false));
                if (tgt != null)
                {
                    DialogueNode_Selected(tgt);
                    graphEditor.Camera.AnimateViewToCenterBounds(tgt.GlobalFullBounds, false, 100);
                    graphEditor.Refresh();
                }
                else
                {
                    MessageBox.Show($"\"{searchtext}\" not found");
                }
            }
        }
        private void GoToBoxOpen()
        {
            GotoPopup.IsOpen = !GotoPopup.IsOpen;
        }
        private static void LoadTLKManager()
        {
            if (!Application.Current.Windows.OfType<TLKManagerWPF>().Any())
            {
                var m = new TLKManagerWPF();
                ShowWindowAtFront(m);
            }
            else
            {
                ShowWindowAtFront(Application.Current.Windows.OfType<TLKManagerWPF>().First());
            }
        }

        private void PopulateAddAllToReferencerItems(ItemCollection items)
        {
            items.Clear();

            if (Pcc == null)
            {
                return;
            }

            if (!Pcc.Exports.Any(exp => !exp.IsTrash() && exp.ClassName != "ObjectReferencer"))
            {
                items.Add(new MenuItem
                {
                    Header = "No eligible exports in package",
                    IsEnabled = false
                });
                return;
            }

            var defaultReferencerItem = new MenuItem
            {
                Header = "Default ObjectReferencer",
                Tag = "default"
            };
            defaultReferencerItem.Click += AddAllToReferencer_Target_Click;
            items.Add(defaultReferencerItem);

            if (!Pcc.Game.IsGame2())
            {
                var startupReferencerItem = new MenuItem
                {
                    Header = "CombinedStartupReferencer",
                    Tag = "startup"
                };
                startupReferencerItem.Click += AddAllToReferencer_Target_Click;
                items.Add(startupReferencerItem);
            }

            var customReferencerItem = new MenuItem
            {
                Header = "Custom named ObjectReferencer...",
                Tag = "custom"
            };
            customReferencerItem.Click += AddAllToReferencer_Target_Click;
            items.Add(customReferencerItem);

            var existingReferencers = Pcc.Exports
                .Where(exp => exp.ClassName == "ObjectReferencer" && exp.Parent == null && !exp.IsTrash())
                .OrderBy(exp => exp.ObjectName.Instanced, StringComparer.OrdinalIgnoreCase)
                .ThenBy(exp => exp.UIndex)
                .ToList();

            if (existingReferencers.Count > 0)
            {
                items.Add(new Separator());
                foreach (var referencer in existingReferencers)
                {
                    var referencerItem = new MenuItem
                    {
                        Header = $"{referencer.ObjectName.Instanced} (#{referencer.UIndex})",
                        Tag = referencer
                    };
                    referencerItem.Click += AddAllToReferencer_Target_Click;
                    items.Add(referencerItem);
                }
            }
        }

        private void AddAllToReferencer_MenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menuItem)
            {
                return;
            }

            if (menuItem.ContextMenu is not ContextMenu contextMenu)
            {
                return;
            }

            PopulateAddAllToReferencerItems(contextMenu.Items);
            contextMenu.PlacementTarget = menuItem;
            contextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            contextMenu.IsOpen = true;
            e.Handled = true;
        }

        private void AddAllToReferencer_Target_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null || sender is not MenuItem menuItem)
            {
                return;
            }

            ExportEntry referencer = menuItem.Tag switch
            {
                ExportEntry existingReferencer => existingReferencer,
                "default" => Pcc.CreateObjectReferencer(),
                "startup" => Pcc.CreateObjectReferencer(isStartupPackage: true),
                "custom" => CreateNamedObjectReferencer(),
                _ => null
            };

            if (referencer == null)
            {
                return;
            }

            var exportsToReference = GetExportsForObjectReferencer(referencer);
            if (exportsToReference.Count == 0)
            {
                MessageBox.Show("No eligible exports were found to add to the selected referencer.", "Dialogue Editor");
                return;
            }

            var referencedObjects = referencer.GetProperties()?.GetProp<ArrayProperty<ObjectProperty>>("ReferencedObjects")
                                    ?? new ArrayProperty<ObjectProperty>("ReferencedObjects");
            referencedObjects.Clear();
            referencedObjects.AddRange(exportsToReference.Select(x => new ObjectProperty(x)));
            referencer.WriteProperty(referencedObjects);
        }

        private ExportEntry CreateNamedObjectReferencer()
        {
            var customName = PromptDialog.Prompt(this, "Enter a custom suffix/name for the ObjectReferencer.", "Create named ObjectReferencer", "", true);
            if (string.IsNullOrWhiteSpace(customName))
            {
                return null;
            }

            return Pcc.CreateObjectReferencer(objectReferencerName: customName.Trim());
        }

        private static readonly HashSet<string> SeekfreeReferencerClasses = new(StringComparer.Ordinal)
        {
            "BioConversation",
            "FaceFXAnimSet",
            "Material",
            "MaterialInstanceConstant",
            "Sequence",
            "SkeletalMesh",
            "SkeletalMeshSocket",
            "Texture2D",
            "WwiseBank",
            "WwiseStream",
            "WwiseEvent"
        };

        private List<ExportEntry> GetExportsForObjectReferencer(ExportEntry referencer)
        {
            if (Pcc == null)
            {
                return [];
            }

            var exportsToReference = new List<ExportEntry>();
            foreach (var export in Pcc.Exports)
            {
                if (!export.IsTrash() && export.UIndex != referencer?.UIndex && SeekfreeReferencerClasses.Contains(export.ClassName))
                {
                    exportsToReference.Add(export);
                }
            }

            return exportsToReference;
        }

        private void SaveImage()
        {
            if (CurrentObjects.Count == 0 || CurrentLoadedExport == null)
                return;
            string objectName = Regex.Replace(CurrentLoadedExport.ObjectName.Name, @"[<>:""/\\|?*]", "");
            var d = new SaveFileDialog
            {
                Filter = "PNG Files (*.png)|*.png",
                FileName = $"{CurrentFile}.{objectName}"
            };
            if (DirectoryMemory.ShowDialog(d) == true)
            {
                PNode r = graphEditor.Root;
                RectangleF rr = r.GlobalFullBounds;
                PNode p = PPath.CreateRectangle(rr.X, rr.Y, rr.Width, rr.Height);
                p.Brush = Brushes.White;
                graphEditor.addBack(p);
                graphEditor.Camera.Visible = false;
                try
                {
                    using System.Drawing.Image image = graphEditor.Root.ToImage();
                    image.Save(d.FileName, ImageFormat.Png);
                }
                finally
                {
                    graphEditor.Camera.Visible = true;
                    graphEditor.backLayer.RemoveAllChildren();
                }
                MessageBox.Show("Done.");
            }
        }
        private void ChangeLineSize(object obj)
        {
            string cmd;
            if (obj is string strCmd)
            {
                cmd = strCmd;
            }
            else if (obj is double or float or int or long or decimal)
            {
                int scaled = (int)Math.Round(Convert.ToDouble(obj, CultureInfo.InvariantCulture) * 10);
                cmd = scaled.ToString("00", CultureInfo.InvariantCulture);
            }
            else if (File.Exists(OptionsPath))
            {
                try
                {
                    var options = JsonConvert.DeserializeObject<Dictionary<string, object>>(File.ReadAllText(OptionsPath));
                    cmd = options != null && options.TryGetValue("LineTextSize", out var val) && val != null
                        ? ((int)Math.Round(Convert.ToDouble(val, CultureInfo.InvariantCulture) * 10)).ToString("00", CultureInfo.InvariantCulture)
                        : "10";
                }
                catch
                {
                    cmd = "10";
                }
            }
            else
            {
                cmd = "10";
            }

            Menu_LineSize_00.IsChecked = false;
            Menu_LineSize_15.IsChecked = false;
            Menu_LineSize_20.IsChecked = false;
            Menu_LineSize_10.IsChecked = false;
            switch (cmd)
            {
                case "0":
                case "00":
                    Menu_LineSize_00.IsChecked = true;
                    DBox.LineScaleOption = 0f;
                    break;
                case "15":
                    Menu_LineSize_15.IsChecked = true;
                    DBox.LineScaleOption = 1.5f;
                    break;
                case "20":
                    Menu_LineSize_20.IsChecked = true;
                    DBox.LineScaleOption = 2.0f;
                    break;
                default:
                    DBox.LineScaleOption = 1.0f;
                    Menu_LineSize_10.IsChecked = true;
                    break;
            }
            if (!suppressColorPickerRefresh)
            {
                RefreshView();
            }
        }
        private void ChangeLineColor(object sender, RoutedPropertyChangedEventArgs<System.Windows.Media.Color?> e)
        {
            if (suppressColorPickerRefresh)
            {
                return;
            }
            var source = (LegendaryExplorer.SharedUI.Controls.ColorPicker)sender;
            if (e.NewValue is not null)
            {
                var newcolor = e.NewValue.Value;
                switch (source.Name)
                {
                    case "ClrPcker_Line":
                        DBox.lineColor = newcolor.ToWinformsColor();
                        break;
                    case "ClrPcker_LinkText":
                        DObj.linkTextColor = newcolor.ToWinformsColor();
                        break;
                    case "ClrPcker_ParaInt":
                        DObj.paraintColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_RenInt":
                        DObj.renintColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Agree":
                        DObj.agreeColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Disagree":
                        DObj.disagreeColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Friendly":
                        DObj.friendlyColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Hostile":
                        DObj.hostileColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Connection":
                        DObj.connectionColor = newcolor.ToWinformsColor();
                        break;
                    case "ClrPcker_EntryPen":
                        DObj.entryPenColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_ReplyPen":
                        DObj.replyPenColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Entry":
                        DObj.entryColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_Reply":
                        DObj.replyColor = newcolor.ToWinformsColor(); ;
                        break;
                    case "ClrPcker_GraphBackground":
                        GraphBackgroundColor = newcolor.ToWinformsColor();
                        break;
                    case "ClrPcker_BoxColor":
                        BoxColor = newcolor.ToWinformsColor();
                        break;
                    case "ClrPcker_BoxText":
                        DObj.boxTextColor = newcolor.ToWinformsColor(); ;
                        break;
                }
                RefreshView();
            }
        }
        private void UpdateNodeBrush()
        {
            ClearConversationGraphCache();
            DObj._nodeBrush?.Dispose();
            DObj._nodeBrush = new System.Drawing.SolidBrush(DObj.boxColor);
            DObj._titleBoxBrush = new System.Drawing.SolidBrush(DObj.boxColor);
        }
        private void ResetColorsToDefault()
        {
            var cdlg = MessageBox.Show("Do you wish to reset the color scheme?", "Dialogue Editor", MessageBoxButton.OKCancel);
            if (cdlg == MessageBoxResult.Cancel)
                return;

            // Apply theme-appropriate defaults
            ApplyThemeDefaults();

            // Update node brush
            UpdateNodeBrush();

            // Update color pickers to reflect the new colors without triggering 16 redundant refreshes
            suppressColorPickerRefresh = true;
            try
            {
                ClrPcker_Line.SelectedColor = DBox.lineColor.ToWPFColor();
                ClrPcker_LinkText.SelectedColor = DObj.linkTextColor.ToWPFColor();
                ClrPcker_ParaInt.SelectedColor = DObj.paraintColor.ToWPFColor();
                ClrPcker_RenInt.SelectedColor = DObj.renintColor.ToWPFColor();
                ClrPcker_Agree.SelectedColor = DObj.agreeColor.ToWPFColor();
                ClrPcker_Disagree.SelectedColor = DObj.disagreeColor.ToWPFColor();
                ClrPcker_Friendly.SelectedColor = DObj.friendlyColor.ToWPFColor();
                ClrPcker_Hostile.SelectedColor = DObj.hostileColor.ToWPFColor();
                ClrPcker_Connection.SelectedColor = DObj.connectionColor.ToWPFColor();
                ClrPcker_Entry.SelectedColor = DObj.entryColor.ToWPFColor();
                ClrPcker_EntryPen.SelectedColor = DObj.entryPenColor.ToWPFColor();
                ClrPcker_Reply.SelectedColor = DObj.replyColor.ToWPFColor();
                ClrPcker_ReplyPen.SelectedColor = DObj.replyPenColor.ToWPFColor();
                ClrPcker_GraphBackground.SelectedColor = GraphBackgroundColor.ToWPFColor();
                ClrPcker_BoxColor.SelectedColor = BoxColor.ToWPFColor();
                ClrPcker_BoxText.SelectedColor = DObj.boxTextColor.ToWPFColor();
            }
            finally
            {
                suppressColorPickerRefresh = false;
            }
            RefreshView();
        }
        private void Spacing_ValueChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue == e.OldValue)
            {
                return;
            }
            RefreshView();
        }
        private void CopyStringToClipboard_Click(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(sender, Node_Text_LineString))
            {
                CopyStringToClipboard("Line");
            }
            else if (ReferenceEquals(sender, Interpdata_TxtBx))
            {
                CopyStringToClipboard("ItpDta");
            }
        }
        private async void CopyStringToClipboard(object obj)
        {
            if (obj is not string cmd || SelectedDialogueNode == null)
                return;
            string copytext = null;
            switch (cmd)
            {
                case "Line":
                    copytext = SelectedDialogueNode.Line;
                    break;
                case "LineNoQuotes":
                    copytext = RemoveWrappingQuotes(SelectedDialogueNode.Line);
                    break;
                case "ItpDta":
                    copytext = SelectedDialogueNode.InterpData?.UIndex.ToString();
                    break;
            }

            if (copytext == null)
                return;

            try
            {
                Clipboard.SetText(copytext);
            }
            catch (Exception ex)
            {
                StatusBar_OtherText.Text = $"Could not access clipboard: {ex.Message}";
                return;
            }

            int version = ++clipboardStatusVersion;
            var otext = StatusBar_OtherText.Text == "Copied to Clipboard." ? string.Empty : StatusBar_OtherText.Text;
            StatusBar_OtherText.Text = "Copied to Clipboard.";
            try
            {
                await Task.Delay(4000, windowClosedCts.Token);
                if (!isWindowClosing && clipboardStatusVersion == version)
                {
                    StatusBar_OtherText.Text = otext;
                }
            }
            catch (OperationCanceledException)
            {
                // Window closed
            }
        }

        private static string RemoveWrappingQuotes(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length < 2)
            {
                return text;
            }

            return text[0] switch
            {
                '"' when text[^1] == '"' => text[1..^1],
                '“' when text[^1] == '”' => text[1..^1],
                _ => text
            };
        }

        private void ForceRefreshCore(bool preserveLayout)
        {
            if (Pcc == null)
            {
                return;
            }

            EndInlineLineStrRefEdit(false);
            EndInlinePlotFieldEdit(false);
            ClearConversationGraphCache();
            InvalidateInterpChildrenCache();

            SelectedSpeakerList.ClearEx();
            SelectedObjects.ClearEx();
            var reselectedNodeID = SelectedDialogueNode?.NodeCount ?? -1;
            var reselectedNodeReply = SelectedDialogueNode?.IsReply ?? false;
            SelectedDialogueNode = null;
            if (SelectedConv is not null)
            {
                SelectedConv.IsFirstParsed = false;
                SelectedConv.IsParsed = false;
            }
            FirstParse();
            FFXAnimsets.ClearEx();
            foreach (var exp in Pcc.Exports.Where(exp => exp.ClassName == "FaceFXAnimSet"))
            {
                FFXAnimsets.Add(exp);
            }

            if (preserveLayout)
            {
                RefreshViewPreserveLayout();
            }
            else
            {
                RefreshView();
            }

            if (reselectedNodeID >= 0)
            {
                DialogueNode_SelectByIndex(reselectedNodeID, reselectedNodeReply);
            }
        }

        private void ForceRefresh(object obj)
        {
            ForceRefreshCore(false);
        }

        private void ForceRefreshPreserveLayout()
        {
            ForceRefreshCore(true);
        }

        #endregion

        private static Audio.AudioExtractionOutputMode extractSpeakerAudioOutputMode = Audio.AudioExtractionOutputMode.IndividualFiles;

        internal static (System.Windows.Window Dialog, System.Windows.Controls.CheckBox ApplyEffectsCheckBox, AudioExtractionOutputModeUI.OutputModeSelector OutputModeSelector, Func<string> GetGenderChoice)
            CreateSpeakerAudioExtractionOptionsDialog(
                System.Windows.Window owner,
                int maleAudioCount,
                int femaleAudioCount,
                bool initialApplyEffects,
                Audio.AudioExtractionOutputMode initialOutputMode)
        {
            var genderDialog = new System.Windows.Window
            {
                Title = "Select Genders",
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow
            };
            genderDialog.SetResourceReference(System.Windows.Window.BackgroundProperty, System.Windows.SystemColors.WindowBrushKey);
            genderDialog.SetResourceReference(System.Windows.Window.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(genderDialog);

            string genderChoice = null;

            var textBlock = new System.Windows.Controls.TextBlock
            {
                Text = $"Which audio files would you like to extract?\n\n" +
                       $"Male files available: {maleAudioCount}\n" +
                       $"Female files available: {femaleAudioCount}",
                Margin = new Thickness(10, 15, 10, 10),
                TextWrapping = TextWrapping.Wrap
            };
            textBlock.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);

            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 10)
            };

            var bothBtn = new System.Windows.Controls.Button { Content = "Both", Width = 70, Margin = new Thickness(5) };
            var maleBtn = new System.Windows.Controls.Button { Content = "Male", Width = 70, Margin = new Thickness(5) };
            var femaleBtn = new System.Windows.Controls.Button { Content = "Female", Width = 70, Margin = new Thickness(5) };
            var cancelBtn = new System.Windows.Controls.Button { Content = "Cancel", Width = 70, Margin = new Thickness(5), IsCancel = true };

            bothBtn.Click += (_, _) => { genderChoice = "both"; genderDialog.DialogResult = true; };
            maleBtn.Click += (_, _) => { genderChoice = "male"; genderDialog.DialogResult = true; };
            femaleBtn.Click += (_, _) => { genderChoice = "female"; genderDialog.DialogResult = true; };

            buttonPanel.Children.Add(bothBtn);
            buttonPanel.Children.Add(maleBtn);
            buttonPanel.Children.Add(femaleBtn);
            buttonPanel.Children.Add(cancelBtn);

            var outputModeSelector = AudioExtractionOutputModeUI.CreateSelector(initialOutputMode);

            var applyEffectsCheckBox = new System.Windows.Controls.CheckBox
            {
                Content = "Apply Wwise / ISACT bank effects",
                IsChecked = initialApplyEffects,
                Margin = new Thickness(10, 0, 10, 6)
            };
            applyEffectsCheckBox.SetResourceReference(System.Windows.Controls.CheckBox.ForegroundProperty, System.Windows.SystemColors.WindowTextBrushKey);

            var mainPanel = new System.Windows.Controls.StackPanel();
            mainPanel.Children.Add(textBlock);
            mainPanel.Children.Add(outputModeSelector.Panel);
            mainPanel.Children.Add(applyEffectsCheckBox);
            mainPanel.Children.Add(buttonPanel);
            genderDialog.Content = mainPanel;

            return (genderDialog, applyEffectsCheckBox, outputModeSelector, () => genderChoice);
        }

        private void ExtractSpeakerAudio()
        {
            if (SelectedSpeaker == null || SelectedSpeaker.SpeakerID < -2 || SelectedConv == null)
                return;

            // Get all dialogue nodes for this speaker (Player/-2 can speak on both Reply and Entry nodes)
            List<DialogueNodeExtended> speakerEntries;
            if (SelectedSpeaker.SpeakerID == -2)
            {
                speakerEntries = SelectedConv.ReplyList.Where(e => e.SpeakerIndex == SelectedSpeaker.SpeakerID)
                    .Concat(SelectedConv.EntryList.Where(e => e.SpeakerIndex == SelectedSpeaker.SpeakerID))
                    .ToList();
            }
            else
            {
                speakerEntries = SelectedConv.EntryList.Where(e => e.SpeakerIndex == SelectedSpeaker.SpeakerID).ToList();
            }

            if (!speakerEntries.Any())
            {
                MessageBox.Show($"No dialogue lines found for speaker '{SelectedSpeaker.SpeakerName}'.", "Dialogue Editor");
                return;
            }

            IMEPackage audioPackage = SelectedConv?.Export?.FileRef ?? Pcc;
            bool isGame1 = audioPackage?.Game.IsGame1() == true;
            Game1LineAudioExtractor game1Extractor = isGame1 ? new Game1LineAudioExtractor() : null;

            // Count available audio files
            int maleAudioCount = isGame1
                ? speakerEntries.Count(e => e.WwiseStream_Male != null || game1Extractor.FindSoundNodeWave(audioPackage, e.LineStrRef, true) != null)
                : speakerEntries.Count(e => e.WwiseStream_Male != null);
            int femaleAudioCount = isGame1
                ? speakerEntries.Count(e => e.WwiseStream_Female != null || game1Extractor.FindSoundNodeWave(audioPackage, e.LineStrRef, false) != null)
                : speakerEntries.Count(e => e.WwiseStream_Female != null);

            if (maleAudioCount == 0 && femaleAudioCount == 0)
            {
                MessageBox.Show($"No audio files found for speaker '{SelectedSpeaker.SpeakerName}'.", "Dialogue Editor");
                return;
            }

            var (genderDialog, applyEffectsCheckBox, outputModeSelector, getGenderChoice) =
                CreateSpeakerAudioExtractionOptionsDialog(this, maleAudioCount, femaleAudioCount, false, extractSpeakerAudioOutputMode);

            if (genderDialog.ShowDialog() != true)
                return;

            string genderChoice = getGenderChoice();
            bool extractMale = genderChoice is "both" or "male";
            bool extractFemale = genderChoice is "both" or "female";
            bool applyEffects = applyEffectsCheckBox.IsChecked == true;
            var outputMode = extractSpeakerAudioOutputMode = outputModeSelector.GetSelectedMode();

            bool includeDialogueText = false;
            if (outputMode == Audio.AudioExtractionOutputMode.IndividualFiles)
            {
                var includeDialogueResult = MessageBox.Show(
                    "Include dialogue text in the filenames?\n\n" +
                    "Yes - Filenames will include a shortened version of the spoken line\n" +
                    "No - Filenames will only include entry number and string reference",
                    "Include Dialogue Text",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                includeDialogueText = includeDialogueResult == MessageBoxResult.Yes;
            }

            // Ask user to select folder
            using var folderDialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = $"Select folder to extract audio for '{SelectedSpeaker.SpeakerName}'",
                ShowNewFolderButton = true
            };

            if (DirectoryMemory.ShowDialog(folderDialog) != System.Windows.Forms.DialogResult.OK)
                return;

            try
            {
                if (outputMode == Audio.AudioExtractionOutputMode.IndividualFiles)
                {
                    ExtractAudioFilesForSpeaker(speakerEntries, SelectedSpeaker.SpeakerName, includeDialogueText, extractMale, extractFemale, folderDialog.SelectedPath,
                        audioPackage: audioPackage, game1Extractor: game1Extractor, applyEffects: applyEffects);
                }
                else
                {
                    string baseName = Audio.WaveAudioConcatenator.BuildCombinedBaseFileName(SelectedSpeaker.SpeakerName, extractMale, extractFemale);
                    using var concatenator = new Audio.WaveAudioConcatenator(folderDialog.SelectedPath, baseName, outputMode);
                    ExtractAudioFilesForSpeaker(speakerEntries, SelectedSpeaker.SpeakerName, includeDialogueText: false, extractMale, extractFemale, folderDialog.SelectedPath,
                        audioPackage: audioPackage, game1Extractor: game1Extractor, applyEffects: applyEffects, audioConcatenator: concatenator);
                    concatenator.Complete();
                }

                // Open the folder in File Explorer
                Process.Start(new ProcessStartInfo
                {
                    FileName = folderDialog.SelectedPath,
                    UseShellExecute = true,
                    Verb = "open"
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error extracting audio: {ex.Message}", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Extracts audio files for a given speaker's dialogue entries and saves them to the specified output folder. 
        /// Filenames are generated based on the speaker name, entry number, string reference, and optionally 
        /// include a shortened version of the dialogue text. When <paramref name="audioConcatenator"/> is provided,
        /// clips are appended sequentially into the concatenator instead of written as separate files.
        /// </summary>
        /// <param name="speakerEntries"></param>
        /// <param name="tag"></param>
        /// <param name="includeDialogueText"></param>
        /// <param name="extractMale">Whether to extract male audio files</param>
        /// <param name="extractFemale">Whether to extract female audio files</param>
        /// <param name="outputFolder"></param>
        /// <returns></returns>
        /// <param name="audioPackage">Package to search for ME1/LE1 SoundNodeWave line audio (Game 1 nodes have no WwiseStreams)</param>
        /// <param name="game1Extractor">Reuse one across a batch so streaming banks and ISB paths are cached</param>
        /// <param name="applyEffects">Whether to apply Wwise / ISACT bank effects when exporting</param>
        /// <param name="extractedAudioNames">Optional set of already-extracted audio export names (e.g. WwiseStream names) used to skip duplicates across files</param>
        /// <param name="onDuplicateSkipped">Optional callback invoked each time a duplicate audio stream is skipped</param>
        /// <param name="audioConcatenator">Optional concatenator to write all clips sequentially into unified or size-split WAV file(s)</param>
        /// <param name="afcPathResolver">Optional resolver returning the AFC path to read for a streamed WwiseStream (return empty string to block fallback when skipping mods)</param>
        public static int ExtractAudioFilesForSpeaker(List<DialogueNodeExtended> speakerEntries, string tag, bool includeDialogueText, bool extractMale, bool extractFemale, string outputFolder, string fileNamePrefix = null,
            IMEPackage audioPackage = null, Game1LineAudioExtractor game1Extractor = null, bool applyEffects = false,
            HashSet<string> extractedAudioNames = null, Action onDuplicateSkipped = null,
            Audio.WaveAudioConcatenator audioConcatenator = null,
            Func<WwiseStream, string> afcPathResolver = null)
        {
            int extractedCount = 0;
            bool outputFolderCreated = false;
            string speakerName = Regex.Replace(tag, @"[<>:""/\\|?*]", "_");
            bool isGame1 = audioPackage?.Game.IsGame1() == true;
            if (isGame1)
            {
                game1Extractor ??= new Game1LineAudioExtractor();
            }

            void EnsureOutputFolder()
            {
                if (!outputFolderCreated)
                {
                    Directory.CreateDirectory(outputFolder);
                    outputFolderCreated = true;
                }
            }

            bool TryExtractWwise(ExportEntry wwiseStream, string fileName)
            {
                string streamName = wwiseStream.ObjectName.Instanced;
                if (extractedAudioNames != null && extractedAudioNames.Contains(streamName))
                {
                    onDuplicateSkipped?.Invoke();
                    return false;
                }

                if (audioConcatenator != null)
                {
                    using var waveStream = DecodeWwiseAudioToStream(wwiseStream, applyEffects, afcPathResolver);
                    if (waveStream == null || !audioConcatenator.AppendWaveStream(waveStream))
                    {
                        return false;
                    }
                }
                else
                {
                    EnsureOutputFolder();
                    if (!ExtractWwiseAudio(wwiseStream, fileName, applyEffects, afcPathResolver))
                    {
                        return false;
                    }
                }

                extractedAudioNames?.Add(streamName);
                return true;
            }

            bool ExtractGame1(DialogueNodeExtended entry, bool isMale, string fileName)
            {
                var wave = game1Extractor.FindSoundNodeWave(audioPackage, entry.LineStrRef, isMale);
                if (wave == null)
                {
                    return false;
                }

                string waveName = wave.ObjectName.Instanced;
                if (extractedAudioNames != null && extractedAudioNames.Contains(waveName))
                {
                    onDuplicateSkipped?.Invoke();
                    return false;
                }

                if (audioConcatenator != null)
                {
                    using var waveStream = game1Extractor.DecodeToWavStream(wave, applyEffects);
                    if (waveStream == null || !audioConcatenator.AppendWaveStream(waveStream))
                    {
                        return false;
                    }
                }
                else
                {
                    EnsureOutputFolder();
                    if (!game1Extractor.ExtractToWav(wave, fileName, applyEffects))
                    {
                        return false;
                    }
                }

                extractedAudioNames?.Add(waveName);
                return true;
            }

            foreach (var entry in speakerEntries)
            {
                string nodePrefix = entry.IsReply ? "R" : "E";
                string baseFileName = $"{fileNamePrefix}{speakerName}_{nodePrefix}{entry.NodeCount}_SR{entry.LineStrRef}";

                // Add dialogue text if requested
                if (audioConcatenator == null && includeDialogueText && !string.IsNullOrWhiteSpace(entry.Line))
                {
                    // Truncate to 40 characters and sanitize for filename
                    string dialogueText = entry.Line.Length > 40 ? entry.Line.Substring(0, 40) : entry.Line;
                    dialogueText = Regex.Replace(dialogueText, @"[<>:""/\\|?*]", "_");
                    dialogueText = dialogueText.Replace('\n', ' ').Replace('\r', ' ').Trim();
                    baseFileName += $"_{dialogueText}";
                }

                // Extract male audio
                if (extractMale)
                {
                    string maleFileName = audioConcatenator == null ? Path.Combine(outputFolder, $"{baseFileName}_M.wav") : null;
                    if (entry.WwiseStream_Male != null ? TryExtractWwise(entry.WwiseStream_Male, maleFileName)
                        : isGame1 && ExtractGame1(entry, true, maleFileName))
                    {
                        extractedCount++;
                    }
                }

                // Extract female audio
                if (extractFemale)
                {
                    string femaleFileName = audioConcatenator == null ? Path.Combine(outputFolder, $"{baseFileName}_F.wav") : null;
                    if (entry.WwiseStream_Female != null ? TryExtractWwise(entry.WwiseStream_Female, femaleFileName)
                        : isGame1 && ExtractGame1(entry, false, femaleFileName))
                    {
                        extractedCount++;
                    }
                }
            }

            return extractedCount;
        }

        private static MemoryStream DecodeWwiseAudioToStream(ExportEntry wwiseStream, bool applyEffects = false, Func<WwiseStream, string> afcPathResolver = null)
        {
            try
            {
                var streamBinary = wwiseStream.GetBinaryData<WwiseStream>();
                string afcPath = streamBinary.IsPCCStored ? null : afcPathResolver?.Invoke(streamBinary);
                byte[] media = streamBinary.ReadRaw(afcPath);
                if (applyEffects)
                {
                    var resolved = Audio.BankAudioEffects.Resolve(wwiseStream);
                    if (resolved.HasEffects)
                    {
                        using var dryWave = WwiseAudio.DecodeWave(media);
                        byte[] effected = Audio.BankAudioEffects.RenderWaveWithEffects(dryWave, resolved);
                        return new MemoryStream(effected, writable: false);
                    }
                }

                return WwiseAudio.DecodeWave(media);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to decode audio from {wwiseStream.InstancedFullPath}: {ex.Message}");
            }
            return null;
        }

        private static bool ExtractWwiseAudio(ExportEntry wwiseStream, string outputPath, bool applyEffects = false, Func<WwiseStream, string> afcPathResolver = null)
        {
            try
            {
                var streamBinary = wwiseStream.GetBinaryData<WwiseStream>();
                string afcPath = streamBinary.IsPCCStored ? null : afcPathResolver?.Invoke(streamBinary);
                byte[] media = streamBinary.ReadRaw(afcPath);
                if (applyEffects)
                    Audio.BankAudioEffects.ExportWwiseWaveWithEffects(wwiseStream, 0u, media, outputPath);
                else
                    WwiseAudio.ExportWave(media, outputPath);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to extract audio from {wwiseStream.InstancedFullPath}: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Opens the bulk InterpGroup editor dialog for the currently selected dialogue node.
        /// </summary>
        private void OpenBulkInterpEditor()
        {
            if (SelectedDialogueNode?.InterpData == null || SelectedConv == null)
            {
                MessageBox.Show("No InterpData available for this node.", "Dialogue Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int? selectedInterpUIndex = GetSelectedInterpDataTreeExport()?.UIndex ?? SelectedDialogueNode.InterpData.UIndex;
            using var _ = SuppressPackageUpdates();
            var dialog = new BulkInterpEditorDialog(this, SelectedDialogueNode, SelectedConv);
            dialog.ShowDialog();
            if (dialog.ChangesApplied)
            {
                RefreshSelectedNodeAfterInterpMutation(selectedInterpUIndex);
            }
        }

        #region Helpers
        public static string AddOrdinal(int num)
        {
            if (num <= 0) return num.ToString();
            switch (num % 100)
            {
                case 11:
                case 12:
                case 13:
                    return num + "th";
            }
            switch (num % 10)
            {
                case 1:
                    return num + "st";
                case 2:
                    return num + "nd";
                case 3:
                    return num + "rd";
                default:
                    return num + "th";
            }
        }
        /// <summary>
        /// Wait for bool condition to switch to false. Used for async delay. Await until awaitforfalse and awaitfortrue are synchronised or straight delay.
        /// </summary>
        /// <param name="waitforfalse">condition</param>
        /// <param name="waitfortrue">condition</param>
        /// <param name="delay">Delay in milliseconds.</param>
        /// <returns></returns>
        public async Task<bool> CheckProcess(int delay, bool waitforfalse = false, bool waitfortrue = true)
        {
            if (waitforfalse == waitfortrue)
            {
                return false;
            }

            await Task.Delay(new TimeSpan(0, 0, 0, 0, delay));
            return true;
        }

        #endregion Helpers

        #region Assets Tab Audio
        private void PlayAudioM_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.WwiseStream_Male != null)
            {
                SoundpanelWPF_M.StartOrPausePlaying();
            }
        }

        private void PlayAudioWithEffectsM_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.WwiseStream_Male != null)
            {
                SoundpanelWPF_M.PlayWithEffects();
            }
        }

        private void PlayAudioF_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.WwiseStream_Female != null)
            {
                SoundpanelWPF_F.StartOrPausePlaying();
            }
        }

        private void PlayAudioWithEffectsF_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.WwiseStream_Female != null)
            {
                SoundpanelWPF_F.PlayWithEffects();
            }
        }

        private async void ReplaceAudioM_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.WwiseStream_Male != null)
            {
                await SoundpanelWPF_M.ReplaceAudioFromWave();
            }
        }

        private async void ReplaceAudioF_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedDialogueNode?.WwiseStream_Female != null)
            {
                await SoundpanelWPF_F.ReplaceAudioFromWave();
            }
        }
        #endregion

        #region IRecents interface
        public void PropogateRecentsChange(string propogationSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            RecentsController.PropogateRecentsChange(false, newRecents);
        }

        public string Toolname => "DialogueEditor";
        #endregion
    }

    public sealed class DialogueConversationFilterVisibilityConverter : System.Windows.Data.IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        {
            if (values.Length < 4 || values[2] is not int uIndex)
            {
                return Visibility.Visible;
            }

            string filter = (values[3] as string)?.Trim();
            if (string.IsNullOrEmpty(filter))
            {
                return Visibility.Visible;
            }

            bool isExplicitIndex = filter.StartsWith('#');
            string indexText = isExplicitIndex ? filter[1..] : filter;
            if (int.TryParse(indexText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int exportId))
            {
                if (uIndex == exportId)
                {
                    return Visibility.Visible;
                }
                if (isExplicitIndex)
                {
                    return Visibility.Collapsed;
                }
            }

            string convName = values[0] as string;
            string label = values[1] as string;
            bool matches = convName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true
                           || label?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;
            return matches ? Visibility.Visible : Visibility.Collapsed;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }
}
