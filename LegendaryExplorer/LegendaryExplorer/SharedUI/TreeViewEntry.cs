using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.ME1.Unreal.UnhoodBytecode;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.SharedUI
{
    [DebuggerDisplay("TreeViewEntry {" + nameof(DisplayName) + "}")]
    public sealed class TreeViewEntry : NotifyPropertyChangedBase, IDisposable
    {
        /// <summary>
        /// Dumps packages in the global cache for looking up defaults
        /// </summary>
        public static void ClearCache() => DefaultsLookupCache.ReleasePackages();

        // Consider a global tiered package cache 10/16/2024 Mgamerz
        private static readonly PackageCache DefaultsLookupCache = new() { CacheMaxSize = 3 }; // Don't let cache get big.

        public bool IsProgramaticallySelecting;
        public bool SuppressBringIntoView;

        private bool isSelected;
        public bool IsSelected
        {
            get => isSelected;
            set => SetProperty(ref isSelected, value);
        }

        private bool _isMultiSelected;
        public bool IsMultiSelected
        {
            get => _isMultiSelected;
            set => SetProperty(ref _isMultiSelected, value);
        }

        /// <summary>
        /// Returns the game that this entry node is tied to
        /// </summary>
        public MEGame Game => PackageRef?.Game ?? Entry?.Game ?? MEGame.Unknown;

        /*   {
              /* if (!IsProgramaticallySelecting && isSelected != value)
               {
                   //user is selecting
                   isSelected = value;
                   OnPropertyChanged();
                   return;
               }
               // build a priority queue of dispatcher operations

               // All operations relating to tree item expansion are added with priority = DispatcherPriority.ContextIdle, so that they are
               // sorted before any operations relating to selection (which have priority = DispatcherPriority.ApplicationIdle).
               // This ensures that the visual container for all items are created before any selection operation is carried out.
               // First expand all ancestors of the selected item - those closest to the root first
               // Expanding a node will scroll as many of its children as possible into view - see perTreeViewItemHelper, but these scrolling
               // operations will be added to the queue after all of the parent expansions.
               if (value)
               {
                   var ancestorsToExpand = new Stack<TreeViewEntry>();

                   var parent = Parent;
                   while (parent != null)
                   {
                       if (!parent.IsExpanded)
                           ancestorsToExpand.Push(parent);

                       parent = parent.Parent;
                   }

                   while (ancestorsToExpand.Any())
                   {
                       var parentToExpand = ancestorsToExpand.Pop();
                       DispatcherHelper.AddToQueue(() => parentToExpand.IsExpanded = true, DispatcherPriority.ContextIdle);
                   }
               }

               //cancel if we're currently selected.
               if (isSelected == value)
                   return;

               // Set the item's selected state - use DispatcherPriority.ApplicationIdle so this operation is executed after all
               // expansion operations, no matter when they were added to the queue.
               // Selecting a node will also scroll it into view - see perTreeViewItemHelper
               DispatcherHelper.AddToQueue(() =>
               {
                   if (value != isSelected)
                   {
                       this.isSelected = value;
                       OnPropertyChanged(nameof(IsSelected));
                       IsProgramaticallySelecting = false;
                   }
               }, DispatcherPriority.ApplicationIdle);

               // note that by rule, a TreeView can only have one selected item, but this is handled automatically by 
               // the control - we aren't required to manually unselect the previously selected item.

               // execute all of the queued operations in descending DipatecherPriority order (expansion before selection)
               var unused = DispatcherHelper.ProcessQueueAsync();
           }
       }*/

        private bool isExpanded;
        public bool IsExpanded
        {
            get => this.isExpanded;
            set => SetProperty(ref isExpanded, value);
        }

        private bool _isVisibleInTree = true;
        public bool IsVisibleInTree
        {
            get => _isVisibleInTree;
            set => SetProperty(ref _isVisibleInTree, value);
        }

        public void ExpandParents()
        {
            var ancestors = new Stack<TreeViewEntry>();
            var visited = new HashSet<TreeViewEntry> { this };
            for (TreeViewEntry parent = Parent; parent != null && visited.Add(parent); parent = parent.Parent)
            {
                ancestors.Push(parent);
            }

            while (ancestors.Count > 0)
            {
                ancestors.Pop().IsExpanded = true;
            }
        }

        /// <summary>
        /// Flattens the tree into depth first order. Use this method for searching the list.
        /// </summary>
        /// <returns></returns>
        public List<TreeViewEntry> FlattenTree()
        {
            var nodes = new List<TreeViewEntry>();
            var nodesToVisit = new Stack<TreeViewEntry>();
            var visited = new HashSet<TreeViewEntry> { this };
            nodesToVisit.Push(this);

            while (nodesToVisit.Count > 0)
            {
                TreeViewEntry node = nodesToVisit.Pop();
                nodes.Add(node);

                // Push in reverse so the resulting depth-first order remains the
                // same as the order exposed by Sublinks.
                for (int i = node.Sublinks.Count - 1; i >= 0; i--)
                {
                    TreeViewEntry child = node.Sublinks[i];
                    if (child is not null && visited.Add(child))
                    {
                        nodesToVisit.Push(child);
                    }
                }
            }

            return nodes;
        }

        public TreeViewEntry Parent { get; set; }

        /// <summary>
        /// The entry object from the file that this node represents
        /// </summary>
        public IEntry Entry { get; set; }

        public bool HasArchetype => Entry is ExportEntry { HasArchetype: true };

        public bool CanCreateSubsequence => Entry is ExportEntry { IsDefaultObject: false } export
                                            && export.IsA("Sequence");

        public bool IsSequenceObject => Entry is not null && SequenceObjectHelp.IsSequenceObject(Entry);

        public bool CanAddInterpChild => Entry is ExportEntry export
                                         && (export.ClassName == "InterpData" || export.IsA("InterpGroup"));

        public string AddInterpChildToolTip => Entry?.ClassName == "InterpData"
            ? "Add InterpGroup to InterpData" : "Add InterpTrack to group";

        public bool CanAddCollectionComponent => Entry is ExportEntry export
                                                 && StaticCollectionActor.IsStaticCollectionActor(export);

        public string AddCollectionComponentToolTip => Entry?.ClassName == nameof(StaticMeshCollectionActor)
            ? "Add StaticMeshComponent to collection"
            : "Add LightComponent to collection";

        public bool CanAddLevelCollection => Entry is ExportEntry { IsDefaultObject: false, ClassName: "Level" };

        public bool CanShiftInterpTrackMove => PackageEditorExperimentsM.CanShiftInterpTrackMove(Entry);

        public bool CanEditWwiseAudioSettings => Entry is ExportEntry export
                                                 && WwiseAudioSettingsSession.IsSupportedTargetExport(export);

        private IReadOnlyList<ExportOpenInToolAction> _openInToolActions;
        public IReadOnlyList<ExportOpenInToolAction> OpenInToolActions =>
            _openInToolActions ??= PackageEditorOpenInTools.GetAvailableActions(Entry);

        public bool HasOpenInToolActions => OpenInToolActions.Count > 0;

        /// <summary>
        /// Only used on the root node - used to tell what package this entry represent the root for
        /// </summary>
        public IMEPackage PackageRef { get; set; }

        /// <summary>
        /// List of entries that link to this node
        /// </summary>
        public ObservableCollectionExtended<TreeViewEntry> Sublinks { get; set; }

        private ObservableCollectionExtended<TreeViewEntry> _visibleSublinks;

        /// <summary>
        /// Filtered child collection bound by virtualized tree views so hidden nodes do not
        /// allocate collapsed containers. Returns <see cref="Sublinks"/> directly when unfiltered.
        /// </summary>
        public ObservableCollectionExtended<TreeViewEntry> VisibleSublinks => _visibleSublinks ?? Sublinks;

        internal void UpdateVisibleSublinks(bool filterActive)
        {
            if (!filterActive)
            {
                if (_visibleSublinks is not null)
                {
                    _visibleSublinks = null;
                    OnPropertyChanged(nameof(VisibleSublinks));
                }
                return;
            }

            int totalCount = Sublinks.Count;
            int visibleCount = 0;
            for (int i = 0; i < totalCount; i++)
            {
                if (Sublinks[i].IsVisibleInTree)
                {
                    visibleCount++;
                }
            }

            if (visibleCount == totalCount)
            {
                if (_visibleSublinks is not null)
                {
                    _visibleSublinks = null;
                    OnPropertyChanged(nameof(VisibleSublinks));
                }
                return;
            }

            var filtered = new List<TreeViewEntry>(visibleCount);
            for (int i = 0; i < totalCount; i++)
            {
                TreeViewEntry child = Sublinks[i];
                if (child.IsVisibleInTree)
                {
                    filtered.Add(child);
                }
            }

            if (_visibleSublinks is null)
            {
                _visibleSublinks = new ObservableCollectionExtended<TreeViewEntry>(filtered);
                OnPropertyChanged(nameof(VisibleSublinks));
            }
            else if (!HasSameSequence(_visibleSublinks, filtered))
            {
                _visibleSublinks.ReplaceAll(filtered);
            }
        }

        private static bool HasSameSequence(IList<TreeViewEntry> existing, List<TreeViewEntry> updated)
        {
            if (existing.Count != updated.Count)
            {
                return false;
            }

            for (int i = 0; i < updated.Count; i++)
            {
                if (!ReferenceEquals(existing[i], updated[i]))
                {
                    return false;
                }
            }

            return true;
        }
        private readonly bool _alwaysShowSubText;

        /// <param name="alwaysShowSubText">Show entry metadata regardless of the Package Editor subtitle preference.</param>
        public TreeViewEntry(IEntry entry, string displayName = null, bool alwaysShowSubText = false)
        {
            Entry = entry;
            DisplayName = displayName;
            _alwaysShowSubText = alwaysShowSubText;
            Sublinks = new ObservableCollectionExtended<TreeViewEntry>();

            // Events don't work in interface without method to raise changes
            // so we just attach to each
            if (Entry is ImportEntry imp)
            {
                imp.PropertyChanged += TVEntryPropertyChanged;
            }
            else if (Entry is ExportEntry exp)
            {
                exp.PropertyChanged += TVEntryPropertyChanged;
            }
        }

        private void TVEntryPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ExportEntry.HeaderChanged))
            {
                _cachedDisplayName = null;
                OnPropertyChanged(nameof(HasArchetype));
                OnPropertyChanged(nameof(CanCreateSubsequence));
                OnPropertyChanged(nameof(IsSequenceObject));
                OnPropertyChanged(nameof(CanAddInterpChild));
                OnPropertyChanged(nameof(AddInterpChildToolTip));
                OnPropertyChanged(nameof(CanAddCollectionComponent));
                OnPropertyChanged(nameof(AddCollectionComponentToolTip));
                OnPropertyChanged(nameof(CanAddLevelCollection));
                OnPropertyChanged(nameof(CanShiftInterpTrackMove));
                OnPropertyChanged(nameof(CanEditWwiseAudioSettings));
                RefreshOpenInToolActions();
            }
            else if (e.PropertyName == nameof(ExportEntry.DataChanged)
                     && Entry is ExportEntry export)
            {
                if (BinaryInterpreterWPF.IsNativePropertyType(export.ClassName))
                {
                    _cachedDisplayName = null;
                }
                if (PackageEditorOpenInTools.DependsOnExportData(export))
                {
                    RefreshOpenInToolActions();
                }
            }

            if (_alwaysShowSubText || Settings.PackageEditor_ShowTreeEntrySubText)
            {
                RefreshSubText();
                if (Entry is ExportEntry { ClassName: "RB_BodySetup" })
                {
                    Parent?.RefreshSubTextIfLoaded();
                }
            }
        }

        private void RefreshOpenInToolActions()
        {
            _openInToolActions = null;
            OnPropertyChanged(nameof(OpenInToolActions));
            OnPropertyChanged(nameof(HasOpenInToolActions));
        }

        public void RefreshDisplayName()
        {
            _cachedDisplayName = null;
            OnPropertyChanged(nameof(DisplayName));
        }

        public string ConversationLabel => Entry != null ? SequenceLabelService.GetUnifiedSubtitle(Entry) : null;

        public void RefreshConversationLabel()
        {
            OnPropertyChanged(nameof(ConversationLabel));
            RefreshSubTextIfLoaded();
        }

        public void RefreshSubText()
        {
            _subTextVersion++;
            loadedSubtext = false;
            SubText = null;
        }

        public void RefreshSubTextIfLoaded()
        {
            if (loadedSubtext)
            {
                RefreshSubText();
            }
        }

        private readonly string _displayName;
        private string _cachedDisplayName;
        private bool _cachedShowImpExpPrefix;
        public string DisplayName
        {
            get
            {
                try
                {
                    if (_displayName != null) return _displayName;
                    bool showImpExpPrefix = Settings.PackageEditor_ShowImpExpPrefix;
                    if (_cachedDisplayName != null && _cachedShowImpExpPrefix == showImpExpPrefix)
                    {
                        return _cachedDisplayName;
                    }

                    if (Entry == null) return string.Empty;
                    string returnvalue = $"{UIndex} {Entry.ObjectName.Instanced}";
                    if (showImpExpPrefix)
                    {
                        string type = UIndex < 0 ? "(Imp) " : "(Exp) ";
                        returnvalue = type + returnvalue;
                    }

                    string className = Entry.ClassName;
                    if (Entry is ExportEntry exp && BinaryInterpreterWPF.IsNativePropertyType(className))
                    {
                        // We can't do this in the subtext setter since:
                        // 1. Users might have that off
                        // 2. The display property is Init-Only
                        try
                        {
                            var bin = ObjectBinary.From<UBoolProperty>(exp);
                            if (bin.ArraySize > 1)
                                className += $"[{bin.ArraySize}]";
                        }
                        catch
                        {
                            // Truncated or malformed native property export; display base class name.
                        }
                    }
                    returnvalue += $"({className})";
                    _cachedShowImpExpPrefix = showImpExpPrefix;
                    _cachedDisplayName = returnvalue;
                    return returnvalue;
                }
                catch (Exception)
                {
                    return "ERROR GETTING DISPLAY NAME!";
                }
            }
            init { _displayName = value; OnPropertyChanged(); }
        }

        private bool loadedSubtext = false;
        private int _subTextVersion;
        private string _subtext;
        public string SubText
        {
            get
            {
                if (!_alwaysShowSubText && !Settings.PackageEditor_ShowTreeEntrySubText) return null;
                try
                {
                    if (loadedSubtext) return _subtext;
                    if (Entry == null) return null;
                    if (Entry is ExportEntry ee)
                    {
                        if (ee.IsDefaultObject) return null; // We don't have subtext on defaults.
                        // Lazily parse the export's property block once per SubText computation
                        // rather than re-deserializing it for every property lookup below.
                        PropertyCollection cachedProps = null;
                        PropertyCollection GetExportProps() => cachedProps ??= ee.GetProperties(packageCache: DefaultsLookupCache);
                        string className = ee.ClassName;
                        bool isNativeProperty = BinaryInterpreterWPF.IsNativePropertyType(className);
                        bool hasStandardProperties = !ee.IsClass && !isNativeProperty && className is not ("Function" or "Const");

                        //Parse as export
                        switch (className)
                        {
                            case "Function":
                                {
                                    //check if exec
                                    var data = ee.DataReadOnly;
                                    if (Entry.FileRef.Game == MEGame.ME3 || Entry.FileRef.Platform == MEPackage.GamePlatform.PS3 || Entry.Game.IsLEGame())
                                    {
                                        var flagOffset = Entry.Game.IsGame3() || Entry.FileRef.Platform == MEPackage.GamePlatform.PS3 ? 4 : 12;
                                        if (data.Length >= flagOffset)
                                        {
                                            var flags = EndianReader.ToInt32(data, data.Length - flagOffset, ee.FileRef.Endian);
                                            var fs = new FlagValues(flags, UE3FunctionReader._flagSet);
                                            _subtext = "";
                                            if (fs.HasFlag("Static"))
                                            {
                                                _subtext = "Static";
                                            }
                                            if (fs.HasFlag("Native"))
                                            {
                                                if (_subtext != "") _subtext += " ";
                                                _subtext += "Native";
                                                var nativeBackOffset = !Entry.FileRef.Game.IsGame3() ? 3 : 2; // can be ps3 me1/me2
                                                int nativeOffset = data.Length - nativeBackOffset - flagOffset;
                                                if (nativeOffset >= 0 && nativeOffset + 2 <= data.Length)
                                                {
                                                    var nativeIndex = EndianReader.ToInt16(data, nativeOffset, ee.FileRef.Endian);
                                                    if (nativeIndex > 0)
                                                    {
                                                        _subtext += ", index " + nativeIndex;
                                                    }
                                                }
                                            }

                                            if (fs.HasFlag("Exec"))
                                            {
                                                if (_subtext != "") _subtext += " ";
                                                _subtext += "Exec - console command";
                                            }

                                            if (_subtext == "") _subtext = null;
                                        }
                                    }
                                    else if (Entry.Game.IsOTGame() || Entry.Game is MEGame.UDK) // ME1 / ME2
                                    {
                                        //This could be -14 if it's defined as Net... we would have to decompile the whole function to know though...
                                        if (data.Length >= 12)
                                        {
                                            var flags = EndianReader.ToInt32(data, data.Length - 12, ee.FileRef.Endian);
                                            var fs = new FlagValues(flags, UE3FunctionReader._flagSet);
                                            if (fs.HasFlag("Exec"))
                                            {
                                                _subtext = "Exec - console command";
                                            }
                                            else if (fs.HasFlag("Native"))
                                            {
                                                var nativeBackOffset = ee.FileRef.Game == MEGame.ME3 ? 6 : 7;
                                                if (ee.Game is MEGame.UDK || ee.Game < MEGame.ME3 && ee.FileRef.Platform != MEPackage.GamePlatform.PS3)
                                                {
                                                    nativeBackOffset = 0xF;
                                                }
                                                int nativeOffset = data.Length - nativeBackOffset;
                                                if (nativeOffset >= 0 && nativeOffset + 2 <= data.Length)
                                                {
                                                    var nativeIndex = EndianReader.ToInt16(data, nativeOffset,
                                                        ee.FileRef.Endian);
                                                    if (nativeIndex > 0)
                                                    {
                                                        _subtext = "Native, index " + nativeIndex;
                                                    }
                                                    else
                                                    {
                                                        _subtext = "Native";
                                                    }
                                                }
                                                else
                                                {
                                                    _subtext = "Native";
                                                }
                                            }
                                        }
                                    }

                                    if (Entry.ObjectName.Name.StartsWith("F") &&
                                        Entry.ParentName.Equals("BioAutoConditionals", StringComparison.OrdinalIgnoreCase) &&
                                        int.TryParse(Entry.ObjectName.Name.Substring(1), out int id))
                                    {
                                        _subtext = PlotDatabases.FindPlotConditionalPathByID(id, Entry.Game);
                                    }

                                    break;
                                }
                            case "Const":
                                {
                                    var data = ee.DataReadOnly;
                                    int strOffset = Entry.Game is MEGame.UDK ? 0x10 : 0x14;
                                    if (data.Length >= strOffset + 4)
                                    {
                                        //This is kind of a hack. 
                                        var value = EndianReader.ReadUnrealString(data, strOffset, ee.FileRef.Endian);
                                        _subtext = "Value: " + value;
                                    }
                                    break;
                                }
                            case "ByteProperty":
                            case "StructProperty":
                            case "ObjectProperty":
                            case "ComponentProperty":
                                {
                                    // Objects of this type
                                    var data = ee.DataReadOnly;
                                    int typeOffset = Entry.FileRef.Platform == MEPackage.GamePlatform.PC ? Entry.Game is MEGame.UDK ? 0x28 : 0x2C : 0x20;
                                    if (data.Length >= typeOffset + 4)
                                    {
                                        var typeRef = EndianReader.ToInt32(data, typeOffset, ee.FileRef.Endian);
                                        if (ee.FileRef.TryGetEntry(typeRef, out var type))
                                        {
                                            _subtext = type.ObjectName;
                                        }
                                    }
                                    break;
                                }
                            case "ClassProperty":
                                {
                                    var data = ee.DataReadOnly;
                                    if (data.Length >= 4)
                                    {
                                        var typeRef = EndianReader.ToInt32(data, data.Length - 4, ee.FileRef.Endian);
                                        if (ee.FileRef.TryGetEntry(typeRef, out var type))
                                        {
                                            _subtext = $"Class: {type.ObjectName}";
                                        }
                                    }
                                    break;
                                }
                            case "Texture2D":
                                {
                                    var properties = GetExportProps();
                                    var sizeX = properties.GetProp<IntProperty>("SizeX");
                                    var sizeY = properties.GetProp<IntProperty>("SizeY");
                                    _subtext = $"{sizeX?.Value}x{sizeY?.Value}";
                                    break;
                                }
                            case "StaticMesh":
                            case "FracturedStaticMesh":
                                {
                                    _subtext = StaticMeshCollisionHelper.GetCollisionSubtitle(ee);
                                    break;
                                }
                            case "ParticleSpriteEmitter":
                                {
                                    var emitterName = GetExportProps().GetProp<NameProperty>("EmitterName");
                                    if (emitterName != null)
                                    {
                                        _subtext = emitterName.Value.Instanced;
                                    }
                                }
                                break;
                            case "SFXGalaxy":
                            case "SFXSystem":
                            case "SFXCluster":
                                {
                                    var objName = GetExportProps().GetProp<StringRefProperty>("DisplayName");
                                    if (objName != null)
                                    {
                                        var dispName = TLKManagerWPF.GlobalFindStrRefbyID(objName.Value, ee.Game);
                                        if (dispName != @"No Data")
                                        {
                                            _subtext = dispName;
                                        }
                                    }
                                }
                                break;
                            case "InterpData":
                                {
                                    _subtext = ResolveInterpDataSubtitle(ee, GetExportProps());
                                }
                                break;
                            case "BioEvtSysTrackSubtitles":
                            case "InterpTrackWwiseEvent":
                                {
                                    var lines = new List<string>();
                                    AddInterpTrackSubtitleLines(ee, lines, GetExportProps());
                                    _subtext = lines.Count > 0
                                        ? string.Join("\n", className == "InterpTrackWwiseEvent" ? lines.Distinct() : lines)
                                        : null;
                                }
                                break;
                            case "SFXInterpTrackPlayFaceOnlyVO":
                                {
                                    var fovoKeys = GetExportProps().GetProp<ArrayProperty<StructProperty>>("m_aFOVOKeys");
                                    if (fovoKeys != null)
                                    {
                                        var lines = new List<string>();
                                        foreach (var key in fovoKeys)
                                        {
                                            int strRef = key.GetProp<IntProperty>("nLineStrRef");
                                            if (strRef != 0)
                                            {
                                                var tlkStr = TLKManagerWPF.GlobalFindStrRefbyID(strRef, ee.FileRef);
                                                if (tlkStr != "No Data")
                                                {
                                                    lines.Add(tlkStr);
                                                }
                                            }
                                        }
                                        if (lines.Count > 0)
                                        {
                                            _subtext = string.Join("\n", lines);
                                        }
                                    }
                                }
                                break;
                            case "BioSeqAct_FaceOnlyVO":
                                {
                                    var strRefProp = GetExportProps().GetProp<IntProperty>("m_nStrRefID");
                                    if (strRefProp != null && strRefProp.Value != 0)
                                    {
                                        var tlkStr = TLKManagerWPF.GlobalFindStrRefbyID(strRefProp.Value, ee.FileRef);
                                        if (tlkStr != "No Data")
                                        {
                                            _subtext = tlkStr;
                                        }
                                    }
                                }
                                break;
                            case "BioEvtSysTrackVOElements":
                                {
                                    var strRefProp = GetExportProps().GetProp<IntProperty>("m_nStrRefID");
                                    if (strRefProp != null && strRefProp.Value != 0)
                                    {
                                        var tlkStr = TLKManagerWPF.GlobalFindStrRefbyID(strRefProp.Value, ee.FileRef);
                                        if (tlkStr != "No Data")
                                        {
                                            _subtext = tlkStr;
                                        }
                                    }
                                }
                                break;
                            case "BioConversation":
                                {
                                    string conversationLabel = ConversationLabelService.GetDisplayLabel(ee.Game, ee.ObjectName.Instanced);
                                    if (!string.IsNullOrWhiteSpace(conversationLabel))
                                    {
                                        _subtext = conversationLabel;
                                    }

                                    if (Settings.Global_UseOwnerFriendlyNames)
                                    {
                                        if (ConversationOwnerFriendlyNameResolver.TryGetConversationOwnerFriendlyName(ee, out var ownerFriendlyName))
                                        {
                                            if (!string.IsNullOrWhiteSpace(ownerFriendlyName))
                                            {
                                                string ownerLine = ActorTagLookup.FormatOwnerTag(ownerFriendlyName, ee.FileRef);
                                                _subtext = string.IsNullOrEmpty(_subtext) ? ownerLine : $"{_subtext}\n{ownerLine}";
                                            }
                                        }
                                        else
                                        {
                                            var capturedExport = ee;
                                            int capturedSubTextVersion = _subTextVersion;
                                            _ = ConversationOwnerFriendlyNameResolver.ResolveConversationOwnerFriendlyNameAsync(capturedExport)
                                                .ContinueWith(task =>
                                                {
                                                    if (task.IsFaulted || task.IsCanceled)
                                                        return;

                                                    var resolved = task.Result;
                                                    if (!string.IsNullOrWhiteSpace(resolved) && Settings.Global_UseOwnerFriendlyNames)
                                                    {
                                                        string ownerLine = ActorTagLookup.FormatOwnerTag(resolved, capturedExport.FileRef);
                                                        Application.Current?.Dispatcher?.BeginInvoke(() =>
                                                        {
                                                            if (Settings.Global_UseOwnerFriendlyNames &&
                                                                ReferenceEquals(Entry, capturedExport) &&
                                                                _subTextVersion == capturedSubTextVersion &&
                                                                (_subtext == null || !_subtext.Contains("owner (", StringComparison.Ordinal)))
                                                            {
                                                                _subtext = string.IsNullOrEmpty(_subtext) ? ownerLine : $"{_subtext}\n{ownerLine}";
                                                                OnPropertyChanged(nameof(SubText));
                                                            }
                                                        }, DispatcherPriority.Background);
                                                    }
                                                }, TaskScheduler.Default);
                                        }
                                    }
                                }
                                break;
                            case "BioSeqAct_StartConversation":
                            case "SFXSeqAct_StartConversation":
                            case "SeqAct_StartConversation":
                            case "SFXSeqAct_StartAmbientConv":
                                {
                                    if (ConversationLabelService.TryResolveConversationName(ee, out string convName))
                                    {
                                        string label = ConversationLabelService.GetDisplayLabel(ee.Game, convName);
                                        _subtext = !string.IsNullOrWhiteSpace(label)
                                            ? $"{convName}\n{label}"
                                            : convName;
                                    }
                                }
                                break;
                        }

                        if (hasStandardProperties)
                        {
                            PropertyCollection props = GetExportProps();
                            var findActor = props.GetProp<NameProperty>("m_nmSFXFindActor")
                                         ?? props.GetProp<NameProperty>("m_nmFindActor");
                            if (findActor != null && findActor.Value.Name != "None")
                            {
                                string actorName = findActor.Value.Instanced;
                                if (string.Equals(actorName, "Owner", StringComparison.OrdinalIgnoreCase) && Settings.Global_UseOwnerFriendlyNames)
                                {
                                    if (ConversationOwnerFriendlyNameResolver.TryGetOwnerFriendlyNameForExport(ee, out var cachedOwnerTag))
                                    {
                                        if (!string.IsNullOrEmpty(cachedOwnerTag))
                                        {
                                            actorName = ActorTagLookup.FormatOwnerTag(cachedOwnerTag, ee.FileRef, actorName);
                                        }
                                    }
                                    else
                                    {
                                        // Resolve in background (deduplicated) and surgically update the subtext
                                        // without re-computing the entire subtext (avoids layout thrashing)
                                        var capturedExport = ee;
                                        string capturedActorName = actorName;
                                        int capturedSubTextVersion = _subTextVersion;
                                        _ = ConversationOwnerFriendlyNameResolver.ResolveOwnerFriendlyNameForExportAsync(capturedExport)
                                            .ContinueWith(task =>
                                            {
                                                if (task.IsFaulted || task.IsCanceled)
                                                    return;

                                                var resolved = task.Result;
                                                if (!string.IsNullOrEmpty(resolved) && Settings.Global_UseOwnerFriendlyNames)
                                                {
                                                    var resolvedName = ActorTagLookup.FormatOwnerTag(resolved, capturedExport.FileRef, capturedActorName);
                                                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                                                    {
                                                        // Only update if subtext still starts with unresolved "Owner"
                                                        if (Settings.Global_UseOwnerFriendlyNames &&
                                                            ReferenceEquals(Entry, capturedExport) &&
                                                            _subTextVersion == capturedSubTextVersion &&
                                                            _subtext != null &&
                                                            _subtext.StartsWith(capturedActorName, StringComparison.OrdinalIgnoreCase) &&
                                                            !_subtext.StartsWith($"{capturedActorName} (", StringComparison.OrdinalIgnoreCase))
                                                        {
                                                            _subtext = resolvedName + _subtext.Substring(capturedActorName.Length);
                                                            OnPropertyChanged(nameof(SubText));
                                                        }
                                                    }, DispatcherPriority.Background);
                                                }
                                            }, TaskScheduler.Default);
                                    }
                                }
                                else
                                {
                                    actorName = ActorTagLookup.FormatTag(actorName, ee.FileRef);
                                }

                                _subtext = _subtext != null
                                    ? actorName + "\n" + _subtext
                                    : actorName;
                            }

                            var groupName = props.GetProp<NameProperty>("GroupName");
                            if (groupName != null && groupName.Value.Name != "None")
                            {
                                string formattedGroupName = ActorTagLookup.FormatTag(groupName.Value.Instanced, ee.FileRef);
                                _subtext = _subtext != null
                                    ? _subtext + "\n" + formattedGroupName
                                    : formattedGroupName;
                            }

                            if (_subtext == null && ee.IsA("SequenceObject"))
                            {
                                _subtext = SequenceLabelService.GetUnifiedSubtitle(ee);
                                if (_subtext == null)
                                {
                                    string findByTag = props.GetProp<NameProperty>("m_sObjectTagToFind")?.Value.Instanced
                                                       ?? props.GetProp<StrProperty>("m_sObjectTagToFind")?.Value
                                                       ?? props.GetProp<NameProperty>("m_sActorTagToFind")?.Value.Instanced
                                                       ?? props.GetProp<StrProperty>("m_sActorTagToFind")?.Value;
                                    if (!string.IsNullOrWhiteSpace(findByTag)
                                        && !string.Equals(findByTag, "None", StringComparison.OrdinalIgnoreCase))
                                    {
                                        _subtext = ActorTagLookup.FormatTag(findByTag, ee.FileRef);
                                    }
                                    else
                                    {
                                        _subtext = props.GetProp<StrProperty>("ObjName")?.Value;
                                        if (_subtext == ee.ObjectName.Instanced)
                                            _subtext = null; // Don't display it if it's the same.
                                    }
                                }
                            }

                            if (_subtext == null && IsUnderSfxSystem(ee))
                            {
                                _subtext = ResolveGalaxyMapDisplayName(ee, props);
                            }

                            NameProperty tag = props.GetProp<NameProperty>("Tag");
                            bool resolvedTagTlk = false;
                            if (tag != null && tag.Value.Name != "None" && tag.Value.Name != Entry.ObjectName)
                            {
                                resolvedTagTlk = ActorTagLookup.TryGetTlkString(tag.Value.Instanced, ee.FileRef, out _);
                                _subtext = ActorTagLookup.FormatTag(tag.Value.Instanced, ee.FileRef);
                            }

                            // Emitter actor names are generally just numbered placeholders. Show the actual
                            // particle-system template so the export is identifiable without expanding its component.
                            if (ee.IsA("Emitter")
                                && ParticleSystemExportLoader.ResolveParticleSystemEntry(ee) is { } particleSystem)
                            {
                                _subtext = particleSystem.ObjectName.Instanced;
                            }

                            // Static-mesh actor/component names are usually generic numbered placeholders.
                            // Show the mesh asset they use so they can be identified without expanding them.
                            if (StaticMeshDisplayNameResolver.ResolveStaticMeshEntry(ee) is { } staticMesh)
                            {
                                _subtext = staticMesh.ObjectName.Instanced;
                            }

                            if (ee.IsA("LevelStreaming"))
                            {
                                var packageName = props.GetProp<NameProperty>("PackageName");
                                if (!string.IsNullOrWhiteSpace(packageName?.Value.Name)
                                    && !string.Equals(packageName.Value.Name, "None", StringComparison.OrdinalIgnoreCase))
                                {
                                    _subtext = packageName.Value.Instanced;
                                }
                            }

                            ExportEntry persistentArchetype = ee.ParentName == "PersistentLevel"
                                && className is "SFXStuntActor" or "BioStage"
                                ? ee.Archetype as ExportEntry
                                : null;
                            NameProperty inheritedTag = persistentArchetype != null && (tag == null || tag.Value.Name == "None")
                                ? persistentArchetype.GetProperty<NameProperty>("Tag", DefaultsLookupCache)
                                : null;
                            if (!resolvedTagTlk && inheritedTag != null && inheritedTag.Value.Name != "None")
                            {
                                resolvedTagTlk = ActorTagLookup.TryGetTlkString(inheritedTag.Value.Instanced, ee.FileRef, out _);
                            }

                            if (!resolvedTagTlk
                                && className is "SFXPointOfInterest" or "SFXStuntActor" or "SFXSimpleUseModule"
                                && ResolveUseModuleGameName(ee, props) is { } gameName)
                            {
                                _subtext = _subtext != null
                                    ? $"{_subtext}\n{gameName}"
                                    : gameName;
                            }

                            if (persistentArchetype != null)
                            {
                                string archetypeSubtext = persistentArchetype.ObjectName.Instanced;
                                if (inheritedTag != null && inheritedTag.Value.Name != "None")
                                {
                                    archetypeSubtext += $"\nInherited: {ActorTagLookup.FormatTag(inheritedTag.Value.Instanced, ee.FileRef)}";
                                }

                                _subtext = _subtext != null
                                    ? $"{_subtext}\n{archetypeSubtext}"
                                    : archetypeSubtext;
                            }
                        }
                        else if (isNativeProperty)
                        {
                            AddPropertyFlags(ee);
                        }
                    }

                    if (_subtext == null)
                    {
                        // Parse if export or import
                        switch (Entry.ClassName)
                        {
                            case "WwiseEvent":
                                {
                                    //parse out tlk id?
                                    if (Entry.ObjectName.Name.StartsWith("VO_"))
                                    {
                                        var parsing = Entry.ObjectName.Name.Substring(3);
                                        var nextUnderScore = parsing.IndexOf("_");
                                        if (nextUnderScore > 0)
                                        {
                                            parsing = parsing.Substring(0, nextUnderScore);
                                            if (int.TryParse(parsing, out var parsedInt))
                                            {
                                                //Lookup TLK
                                                var data = TLKManagerWPF.GlobalFindStrRefbyID(parsedInt, Entry.FileRef);
                                                if (data != "No Data")
                                                {
                                                    _subtext = data;
                                                }
                                            }
                                        }
                                    }

                                    break;
                                }
                            case "WwiseStream":
                                {
                                    //parse out tlk id?
                                    var splits = Entry.ObjectName.Name.Split('_', ',');
                                    for (int i = splits.Length - 1; i > 0; i--)
                                    {
                                        //backwards is faster
                                        if (int.TryParse(splits[i], out var parsed))
                                        {
                                            //Lookup TLK
                                            var data = TLKManagerWPF.GlobalFindStrRefbyID(parsed, Entry.FileRef);
                                            if (data != "No Data")
                                            {
                                                _subtext = data;
                                                break;
                                            }
                                        }
                                    }

                                    break;
                                }
                            case "SoundNodeWave":
                            case "SoundCue":
                                {
                                    //parse out tlk id?
                                    // 11/02/2024 - Have to do instances as in Game1 only male strings (suffixed with _M) get treated as unique base names
                                    // So audio:VO_123456 and audio:VO_123456_M have different base names!
                                    var splits = Entry.ObjectName.Instanced.Split('_', ',');
                                    for (int i = splits.Length - 1; i > 0; i--)
                                    {
                                        //backwards is faster
                                        if (int.TryParse(splits[i], out var parsed))
                                        {
                                            //Lookup TLK
                                            var data = TLKManagerWPF.GlobalFindStrRefbyID(parsed, Entry.FileRef);
                                            if (data != "No Data")
                                            {
                                                _subtext = data;
                                                break;
                                            }
                                        }
                                    }

                                    break;
                                }
                            case "BioConversation":
                            case "Package":
                            case "Sequence":
                            case "PrefabSequence":
                            case "SequenceReference":
                            case "FaceFXAnimSet":
                            case "FaceFXAsset":
                            case "SeqVar_Object":
                                {
                                    _subtext = SequenceLabelService.GetUnifiedSubtitle(Entry);
                                    break;
                                }
                        }
                    }

                    loadedSubtext = true;
                    return _subtext;
                }
                catch (Exception)
                {
                    loadedSubtext = true;
                    _subtext = "ERROR GETTING SUBTEXT!";
                    return "ERROR GETTING SUBTEXT!";
                }
            }
            set { _subtext = value; OnPropertyChanged(); }
        }

        private static string ResolveUseModuleGameName(ExportEntry export, PropertyCollection exportProps = null)
        {
            if (FindUseModuleGameName(export, new HashSet<string>(StringComparer.OrdinalIgnoreCase), exportProps) is not { } gameName)
            {
                return null;
            }

            string text = TLKManagerWPF.GlobalFindStrRefbyID(gameName.StrRef, gameName.Source.FileRef);
            if (text == null || text == "No Data")
            {
                return null;
            }

            return gameName.Inherited ? $"Inherited: {text}" : text;
        }

        private static (int StrRef, ExportEntry Source, bool Inherited)? FindUseModuleGameName(
            ExportEntry export, HashSet<string> visited, PropertyCollection exportProps = null)
        {
            if (!visited.Add($"{export.FileRef.FilePath}:{export.UIndex}"))
            {
                return null;
            }

            PropertyCollection props = exportProps ?? export.GetProperties(packageCache: DefaultsLookupCache);
            int strRef = GetUseModuleGameNameStrRef(props);
            if (strRef > 0)
            {
                return (strRef, export, false);
            }

            if (props.GetProp<ArrayProperty<ObjectProperty>>("Modules") is { } modules)
            {
                var useModules = new List<(ExportEntry Module, PropertyCollection Props)>();
                foreach (var moduleRef in modules)
                {
                    if (moduleRef.ResolveToExport(export.FileRef, DefaultsLookupCache) is { ClassName: "SFXSimpleUseModule" } module)
                    {
                        PropertyCollection moduleProps = module.GetProperties(packageCache: DefaultsLookupCache);
                        strRef = GetUseModuleGameNameStrRef(moduleProps);
                        if (strRef > 0)
                        {
                            return (strRef, module, false);
                        }
                        useModules.Add((module, moduleProps));
                    }
                }
                foreach (var (module, moduleProps) in useModules)
                {
                    if (FindUseModuleGameName(module, visited, moduleProps) is { } moduleGameName)
                    {
                        return moduleGameName;
                    }
                }
            }

            // Instances often serialize only their overrides, so the display name can live
            // on either the module's archetype or the actor's inherited module list.
            if (new ObjectProperty(export.idxArchetype).ResolveToExport(export.FileRef, DefaultsLookupCache) is { } archetype
                && FindUseModuleGameName(archetype, visited) is { } inheritedGameName)
            {
                return (inheritedGameName.StrRef, inheritedGameName.Source, true);
            }

            return null;
        }

        private static int GetUseModuleGameNameStrRef(PropertyCollection props) =>
            props.GetProp<StringRefProperty>("m_srGameName")?.Value
            ?? props.GetProp<IntProperty>("m_srGameName")?.Value
            ?? 0;

        private bool AddPropertyFlags(ExportEntry ee)
        {
            if (BinaryInterpreterWPF.IsNativePropertyType(Entry.ClassName))
            {
                var objectFlags = ee.GetPropertyFlags();
                if (objectFlags != null)
                {
                    if (objectFlags.Value.HasFlag(UnrealFlags.EPropertyFlags.Config))
                    {
                        if (_subtext != null)
                        {
                            _subtext = " Config, " + _subtext;
                        }
                        else
                        {
                            _subtext = "Config";
                        }
                    }
                }
                else
                {
                    // Bool is the most common subset so we parse the export as this to access the actual data.
                    // Lots of common properties won't have a stack
                    try
                    {
                        var bin = ObjectBinary.From<UBoolProperty>(ee);
                        if (bin.PropertyFlags.HasFlag(UnrealFlags.EPropertyFlags.Config))
                        {
                            if (_subtext != null)
                            {
                                _subtext = " Config, " + _subtext;
                            }
                            else
                            {
                                _subtext = "Config";
                            }
                        }
                    }
                    catch
                    {
                        // Truncated or malformed native property binary; omit Config flag.
                    }
                }

                return true;
            }

            return false;
        }

        private bool IsUnderSfxSystem(IEntry entry)
        {
            var visited = new HashSet<IEntry>();
            for (IEntry current = entry; current != null && visited.Add(current); current = current.Parent)
            {
                if (current.ClassName.StartsWith("SFXSystem", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private string ResolveGalaxyMapDisplayName(ExportEntry ee, PropertyCollection props = null)
        {
            props ??= ee.GetProperties(packageCache: DefaultsLookupCache);
            string[] candidateNames = ["DisplayName", "SystemName", "ClusterName", "PlanetName", "RelayName", "Name", "NameStrRef"];

            string subtitle = ResolveDisplayNameFromProperties(ee, props, candidateNames);
            if (!string.IsNullOrWhiteSpace(subtitle))
                return subtitle;

            subtitle = ResolveDisplayNameFromPropertyTree(ee, props);
            if (!string.IsNullOrWhiteSpace(subtitle))
                return subtitle;

            if (props.GetProp<ObjectProperty>("Appearance")?.ResolveToExport(ee.FileRef, DefaultsLookupCache) is ExportEntry appearanceExport)
            {
                PropertyCollection appearanceProps = appearanceExport.GetProperties();

                subtitle = ResolveDisplayNameFromProperties(ee, appearanceProps, candidateNames);
                if (!string.IsNullOrWhiteSpace(subtitle))
                    return subtitle;

                subtitle = ResolveDisplayNameFromPropertyTree(ee, appearanceProps);
                if (!string.IsNullOrWhiteSpace(subtitle))
                    return subtitle;
            }

            return null;
        }

        private string ResolveDisplayNameFromProperties(ExportEntry ee, PropertyCollection props, IEnumerable<string> propertyNames)
        {
            if (props is null)
                return null;

            foreach (string propName in propertyNames)
            {
                string strValue = props.GetProp<StrProperty>(propName)?.Value;
                if (IsUsefulDisplayName(ee, strValue))
                    return strValue.Trim();

                string nameValue = props.GetProp<NameProperty>(propName)?.Value.Instanced;
                if (IsUsefulDisplayName(ee, nameValue))
                    return nameValue.Trim();

                int strRef = props.GetProp<StringRefProperty>(propName)?.Value
                             ?? props.GetProp<IntProperty>(propName)?.Value
                             ?? 0;
                if (strRef <= 0)
                    continue;

                string resolved = ResolveDisplayNameStringRef(ee, strRef);
                if (IsUsefulDisplayName(ee, resolved))
                    return resolved.Trim();
            }

            return null;
        }

        private string ResolveDisplayNameFromPropertyTree(ExportEntry ee, PropertyCollection props)
        {
            if (props is null)
                return null;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string candidate in EnumerateDisplayNameCandidates(ee, props, 0, seen))
            {
                if (IsUsefulDisplayName(ee, candidate))
                    return candidate.Trim();
            }

            return null;
        }

        private IEnumerable<string> EnumerateDisplayNameCandidates(ExportEntry ee, PropertyCollection props, int depth, HashSet<string> seen)
        {
            if (props is null || depth > 4)
                yield break;

            foreach (Property prop in props)
            {
                string propName = prop.Name.Instanced;
                bool looksLikeDisplayName = propName.Contains("name", StringComparison.OrdinalIgnoreCase)
                                            || propName.Contains("display", StringComparison.OrdinalIgnoreCase)
                                            || propName.Contains("title", StringComparison.OrdinalIgnoreCase)
                                            || propName.Contains("label", StringComparison.OrdinalIgnoreCase);

                switch (prop)
                {
                    case StrProperty strProp when looksLikeDisplayName:
                        if (seen.Add(strProp.Value ?? string.Empty))
                            yield return strProp.Value;
                        break;

                    case NameProperty nameProp when looksLikeDisplayName:
                        if (seen.Add(nameProp.Value.Instanced ?? string.Empty))
                            yield return nameProp.Value.Instanced;
                        break;

                    case StringRefProperty stringRefProp when looksLikeDisplayName || propName.Contains("strref", StringComparison.OrdinalIgnoreCase):
                    {
                        string resolved = ResolveDisplayNameStringRef(ee, stringRefProp.Value);
                        if (seen.Add(resolved ?? string.Empty))
                            yield return resolved;
                        break;
                    }

                    case IntProperty intProp when propName.Contains("strref", StringComparison.OrdinalIgnoreCase):
                    {
                        string resolved = ResolveDisplayNameStringRef(ee, intProp.Value);
                        if (seen.Add(resolved ?? string.Empty))
                            yield return resolved;
                        break;
                    }

                    case StructProperty structProp:
                        foreach (string nested in EnumerateDisplayNameCandidates(ee, structProp.Properties, depth + 1, seen))
                            yield return nested;
                        break;

                    case ArrayPropertyBase arrayProp:
                        foreach (Property item in arrayProp.Properties)
                        {
                            if (item is StructProperty itemStruct)
                            {
                                foreach (string nested in EnumerateDisplayNameCandidates(ee, itemStruct.Properties, depth + 1, seen))
                                    yield return nested;
                            }
                            else if (item is StrProperty itemStr && looksLikeDisplayName)
                            {
                                if (seen.Add(itemStr.Value ?? string.Empty))
                                    yield return itemStr.Value;
                            }
                            else if (item is NameProperty itemName && looksLikeDisplayName)
                            {
                                if (seen.Add(itemName.Value.Instanced ?? string.Empty))
                                    yield return itemName.Value.Instanced;
                            }
                            else if (item is StringRefProperty itemStringRef)
                            {
                                string resolved = ResolveDisplayNameStringRef(ee, itemStringRef.Value);
                                if (seen.Add(resolved ?? string.Empty))
                                    yield return resolved;
                            }
                        }
                        break;
                }
            }
        }

        private string ResolveDisplayNameStringRef(ExportEntry ee, int strRef)
        {
            if (strRef <= 0)
                return null;

            string resolved = TLKManagerWPF.GlobalFindStrRefbyID(strRef, ee.FileRef);
            return resolved == "No Data" ? null : resolved;
        }

        private string ResolveInterpDataSubtitle(ExportEntry interpData, PropertyCollection interpDataProps = null)
        {
            var lines = new List<string>();
            var interpGroups = (interpDataProps ?? interpData.GetProperties(packageCache: DefaultsLookupCache))
                .GetProp<ArrayProperty<ObjectProperty>>("InterpGroups");
            if (interpGroups == null)
            {
                return null;
            }

            foreach (var groupRef in interpGroups)
            {
                if (!interpData.FileRef.TryGetUExport(groupRef.Value, out ExportEntry group))
                {
                    continue;
                }

                var interpTracks = group.GetProperty<ArrayProperty<ObjectProperty>>("InterpTracks");
                if (interpTracks == null)
                {
                    continue;
                }

                foreach (var trackRef in interpTracks)
                {
                    if (!interpData.FileRef.TryGetUExport(trackRef.Value, out ExportEntry track))
                    {
                        continue;
                    }

                    AddInterpTrackSubtitleLines(track, lines);
                }
            }

            return lines.Count > 0 ? string.Join("\n", lines.Distinct()) : null;
        }

        private void AddInterpTrackSubtitleLines(ExportEntry track, List<string> lines, PropertyCollection trackProps = null)
        {
            foreach (int stringRef in EnumerateInterpTrackStringRefs(track, trackProps))
            {
                string resolved = ResolveDisplayNameStringRef(track, stringRef);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    lines.Add(resolved);
                }
            }
        }

        private static IEnumerable<int> EnumerateInterpTrackStringRefs(ExportEntry track, PropertyCollection trackProps = null)
        {
            switch (track.ClassName)
            {
                case "BioEvtSysTrackVOElements":
                    yield return (trackProps ?? track.GetProperties(packageCache: DefaultsLookupCache)).GetProp<IntProperty>("m_nStrRefID")?.Value ?? 0;
                    break;
                case "BioEvtSysTrackSubtitles":
                    var subtitleData = (trackProps ?? track.GetProperties(packageCache: DefaultsLookupCache)).GetProp<ArrayProperty<StructProperty>>("m_aSubtitleData");
                    if (subtitleData != null)
                    {
                        foreach (var subtitle in subtitleData)
                        {
                            yield return subtitle.GetProp<IntProperty>("nStrRefID")?.Value ?? 0;
                        }
                    }
                    break;
                case "InterpTrackWwiseEvent":
                    var wwiseEvents = (trackProps ?? track.GetProperties(packageCache: DefaultsLookupCache)).GetProp<ArrayProperty<StructProperty>>("WwiseEvents");
                    if (wwiseEvents != null)
                    {
                        foreach (var wwiseEvent in wwiseEvents)
                        {
                            var eventRef = wwiseEvent.GetProp<ObjectProperty>("Event");
                            if (eventRef != null
                                && track.FileRef.TryGetEntry(eventRef.Value, out var eventEntry)
                                && eventEntry.ClassName == "WwiseEvent"
                                && VoTrackAudioNavigation.TryGetPlayEventStringRef(eventEntry.ObjectName.Name, out int stringRef))
                            {
                                yield return stringRef;
                            }
                        }
                    }
                    break;
            }
        }

        private bool IsUsefulDisplayName(ExportEntry ee, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            string trimmed = value.Trim();
            if (string.Equals(trimmed, ee.ObjectName.Instanced, StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.Equals(trimmed, ee.ClassName, StringComparison.OrdinalIgnoreCase))
                return false;

            if (trimmed.StartsWith("SFX", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("Bio", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("Default__", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        public int UIndex => Entry?.UIndex ?? 0;

        /// <summary>
        /// Returns true if this entry is an ImportEntry, used for XAML DataTrigger binding
        /// </summary>
        public bool IsImport => Entry is ImportEntry;

        public override string ToString()
        {
            return "TreeViewEntry " + DisplayName;
        }

        /// <summary>
        /// Sorts exports before imports, with the main Sequence and BioWorldInfo first under PersistentLevel.
        /// </summary>
        internal void SortChildren(bool preserveSelection = true)
        {
            if (Sublinks.Count <= 1)
            {
                if (_visibleSublinks is not null)
                {
                    UpdateVisibleSublinks(filterActive: true);
                }
                return;
            }

            TreeViewEntry mainSequence = null;
            TreeViewEntry bioWorldInfo = null;
            if (Entry is ExportEntry { ClassName: "Level", ObjectName.Name: "PersistentLevel" })
            {
                // Pin only one sequence so BioWorldInfo stays second even if other sequences exist.
                TreeViewEntry firstFallbackSequence = null;
                foreach (TreeViewEntry child in Sublinks)
                {
                    if (child.Entry is not ExportEntry childExport)
                    {
                        continue;
                    }

                    if (childExport.ClassName == "Sequence")
                    {
                        if (childExport.ObjectName.Name == "Main_Sequence")
                        {
                            if (mainSequence is null || childExport.UIndex < mainSequence.UIndex)
                            {
                                mainSequence = child;
                            }
                        }
                        else if (firstFallbackSequence is null || childExport.UIndex < firstFallbackSequence.UIndex)
                        {
                            firstFallbackSequence = child;
                        }
                    }
                    else if (childExport.ClassName == "BioWorldInfo"
                             && (bioWorldInfo is null || childExport.UIndex < bioWorldInfo.UIndex))
                    {
                        bioWorldInfo = child;
                    }
                }

                mainSequence ??= firstFallbackSequence;
            }

            var desiredOrder = new List<TreeViewEntry>(Sublinks.Count);
            desiredOrder.AddRange(Sublinks
                .Where(x => x.Entry is { UIndex: > 0 })
                .OrderBy(x => ReferenceEquals(x, mainSequence) ? -3 : ReferenceEquals(x, bioWorldInfo) ? -2 : GetExportSortPriority(x))
                .ThenBy(x => x.UIndex));
            desiredOrder.AddRange(Sublinks
                .Where(x => x.Entry is { UIndex: < 0 })
                .OrderByDescending(x => x.UIndex));
            foreach (TreeViewEntry other in Sublinks)
            {
                if (other.Entry is null || other.Entry.UIndex == 0)
                {
                    desiredOrder.Add(other);
                }
            }

            bool alreadySorted = true;
            for (int i = 0; i < desiredOrder.Count; i++)
            {
                if (!ReferenceEquals(Sublinks[i], desiredOrder[i]))
                {
                    alreadySorted = false;
                    break;
                }
            }

            if (alreadySorted)
            {
                return;
            }

            if (!preserveSelection)
            {
                Sublinks.ReplaceAll(desiredOrder);
                if (_visibleSublinks is not null)
                {
                    UpdateVisibleSublinks(filterActive: true);
                }
                return;
            }

            // Move existing rows so re-sorting after header edits preserves the selection.
            for (int i = 0; i < desiredOrder.Count; i++)
            {
                if (!ReferenceEquals(Sublinks[i], desiredOrder[i]))
                {
                    int currentIndex = Sublinks.IndexOf(desiredOrder[i]);
                    if (currentIndex >= 0)
                    {
                        Sublinks.Move(currentIndex, i);
                    }
                }
            }

            if (_visibleSublinks is not null)
            {
                UpdateVisibleSublinks(filterActive: true);
            }
        }

        private static int GetExportSortPriority(TreeViewEntry entry)
        {
            return entry.Entry is ExportEntry { ClassName: "World", ObjectName.Name: "TheWorld" } ? -1 : 0;
        }

        public void Dispose()
        {
            _subTextVersion++;
            _cachedDisplayName = null;
            _visibleSublinks = null;
            PackageRef = null;
            if (Entry is not null)
            {
                Entry.PropertyChanged -= TVEntryPropertyChanged;
                Entry = null;
            }
        }
    }
}
