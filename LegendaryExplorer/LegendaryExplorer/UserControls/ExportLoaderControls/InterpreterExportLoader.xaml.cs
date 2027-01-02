using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.Tools.PlotDatabase;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Gammtek;
using LegendaryExplorerCore.Gammtek.Extensions;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.UnrealScript;
using static LegendaryExplorer.UserControls.ExportLoaderControls.EntryMetadataExportLoader;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using StageBoneOriginResolver = LegendaryExplorer.Tools.InterpEditor.StageBoneOriginResolver;
using StageConversationContext = LegendaryExplorer.Tools.InterpEditor.StageConversationContext;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for InterpreterExportLoader.xaml
    /// </summary>
    public partial class InterpreterExportLoader : ExportLoaderControl
    {
        public ObservableCollectionExtended<UPropertyTreeViewEntry> PropertyNodes { get; } = [];
        //Values in this list will cause the ExportToString() method to be called on an objectproperty in InterpreterExportLoader.
        //This is useful for end user when they want to view things in a list for example, but all of the items are of the 
        //same type and are not distinguishable without changing to another export, wasting a lot of time.
        //values are the class of object value being parsed
        public static readonly string[] ExportToStringConverters = ["LevelStreamingKismet", "StaticMesh", "FracturedStaticMesh", "StaticMeshComponent", "ParticleSystemComponent", "DecalComponent", "LensFlareComponent", "AnimNodeSequence", "BioAnimNodeSequence", "BioConversation"];
        public static readonly string[] IntToStringConverters = [ "WwiseEvent", "WwiseBank", "WwiseStream", "BioSeqAct_PMExecuteTransition", "BioSeqAct_PMExecuteConsequence", "BioSeqAct_PMCheckState", "BioSeqAct_PMCheckConditional", "BioSeqVar_StoryManagerInt",
                                                                "BioSeqVar_StoryManagerFloat", "BioSeqVar_StoryManagerBool", "BioSeqVar_StoryManagerStateId", "SFXSceneShopNodePlotCheck", "BioWorldInfo", "CoverLink" ];
        public ObservableCollectionExtended<IndexedName> ParentNameList { get; private set; }
        private static readonly ConcurrentDictionary<MEGame, Task<IReadOnlyList<PropActionPickerDialog.PropActionChoice>>> PropActionCatalogTasks = new();

        public bool SubstituteImageForHexBox
        {
            get => (bool)GetValue(SubstituteImageForHexBoxProperty);
            set => SetValue(SubstituteImageForHexBoxProperty, value);
        }
        public static readonly DependencyProperty SubstituteImageForHexBoxProperty = DependencyProperty.Register(
            nameof(SubstituteImageForHexBox), typeof(bool), typeof(InterpreterExportLoader), new PropertyMetadata(false, SubstituteImageForHexBoxChangedCallback));

        /// <summary>
        /// Use only for binding to prevent null bindings
        /// </summary>
        public GenericCommand NavigateToEntryCommandInternal { get; set; }

        public GenericCommand CopyPropertyCommand { get; set; }

        public GenericCommand PastePropertyCommand { get; set; }

        public RelayCommand NavigateToEntryCommand
        {
            get => (RelayCommand)GetValue(NavigateToEntryCallbackProperty);
            set => SetValue(NavigateToEntryCallbackProperty, value);
        }

        public static readonly DependencyProperty NavigateToEntryCallbackProperty = DependencyProperty.Register(
            nameof(NavigateToEntryCommand), typeof(RelayCommand), typeof(InterpreterExportLoader), new PropertyMetadata(null));

        public RelayCommand OpenEntryInNewWindowCommand
        {
            get => (RelayCommand)GetValue(OpenEntryInNewWindowCommandProperty);
            set => SetValue(OpenEntryInNewWindowCommandProperty, value);
        }

        public static readonly DependencyProperty OpenEntryInNewWindowCommandProperty = DependencyProperty.Register(
            nameof(OpenEntryInNewWindowCommand), typeof(RelayCommand), typeof(InterpreterExportLoader), new PropertyMetadata(null));

        public RelayCommand GoToObjectCommand { get; private set; }
        public RelayCommand GoToLightGuidCommand { get; private set; }
        public RelayCommand GoToMaleVoEventCommand { get; private set; }
        public RelayCommand GoToFemaleVoEventCommand { get; private set; }
        public RelayCommand GoToMaleVoStreamCommand { get; private set; }
        public RelayCommand GoToFemaleVoStreamCommand { get; private set; }

        public bool HideHexBox
        {
            get => (bool)GetValue(HideHexBoxProperty);
            set => SetValue(HideHexBoxProperty, value);
        }
        public static readonly DependencyProperty HideHexBoxProperty = DependencyProperty.Register(
            nameof(HideHexBox), typeof(bool), typeof(InterpreterExportLoader), new PropertyMetadata(false, DisableHexBoxChangedCallback));

        public bool HideTopSelector
        {
            get => (bool)GetValue(HideTopSelectorProperty);
            set => SetValue(HideTopSelectorProperty, value);
        }
        public static readonly DependencyProperty HideTopSelectorProperty = DependencyProperty.Register(
            nameof(HideTopSelector), typeof(bool), typeof(InterpreterExportLoader), new PropertyMetadata(false, HideTopSelectorChangedCallback));

        public bool ForceSimpleMode
        {
            get => (bool)GetValue(ForceSimpleModeProperty);
            set => SetValue(ForceSimpleModeProperty, value);
        }
        public static readonly DependencyProperty ForceSimpleModeProperty = DependencyProperty.Register(
            nameof(ForceSimpleMode), typeof(bool), typeof(InterpreterExportLoader), new PropertyMetadata(false, ForceSimpleModeChangedCallback));

        public int HexBoxMinWidth
        {
            get => (int)GetValue(HexBoxMinWidthProperty);
            set => SetValue(HexBoxMinWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMinWidthProperty = DependencyProperty.Register(
            nameof(HexBoxMinWidth), typeof(int), typeof(InterpreterExportLoader), new PropertyMetadata(default(int)));

        public int HexBoxMaxWidth
        {
            get => (int)GetValue(HexBoxMaxWidthProperty);
            set => SetValue(HexBoxMaxWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMaxWidthProperty = DependencyProperty.Register(
            nameof(HexBoxMaxWidth), typeof(int), typeof(InterpreterExportLoader), new PropertyMetadata(default(int)));

        public bool AdvancedView => !ForceSimpleMode && Settings.Interpreter_AdvancedDisplay;

        public bool ShowPropOffsets => !HideHexBox && AdvancedView;

        /// <summary>
        /// Controls whether an inline property write reparses the entire property tree. Hosts which already keep
        /// their scene model synchronized can disable this to preserve array expansion, selection, and scroll state.
        /// </summary>
        public bool ReloadPropertyDataAfterWrite { get; set; } = true;

        /// <summary>
        /// Opens LinkedOp selection filtered to objects in the sequence containing the loaded export, while
        /// allowing the user to reveal the full list of valid objects.
        /// </summary>
        public bool FilterLinkedOpSelectionToCurrentSequenceByDefault { get; set; }

        public bool UseAssetDatabaseOwnerFriendlyNames { get; set; } = true;

        private bool _hasUnsavedChanges;
        public bool HasUnsavedChanges
        {
            get => _hasUnsavedChanges;
            set
            {
                _hasUnsavedChanges = value;
                OnPropertyChanged();
            }
        }
        /// <summary>
        /// The current list of loaded properties that back the property tree.
        /// This is used so we can do direct object reference comparisons for things like removal
        /// </summary>
        private PropertyCollection CurrentLoadedProperties;
        private PropertyCollection OverrideLoadedProperties;
        //Values in this list will cause custom code to be fired to modify what the displayed string is for IntProperties
        //when the class matches.

        int RescanSelectionOffset;
        private HashSet<string> ExpandedNodePaths = [];
        private string SelectedNodePath;
        private readonly List<FrameworkElement> EditorSetElements = [];

        private bool isLoadingNewData;
        private int ForcedRescanOffset;
        private bool ArrayElementJustAdded;
        private string PendingAddedArrayNodePath;
        private int PendingAddedArrayElementIndex = -1;
        private bool SyncingObjectPropertyEditor;
        private int pendingPropertyWriteExportUIndex;
        private bool pendingPropertyWriteRequiresActorRebuild;
        private long propertyTreeInputVersion;
        private DispatcherOperation pendingPropertyDataReload;
        private DispatcherOperation pendingPropertyTreeSelectionRestore;
        private DispatcherOperation pendingPropertyTreeScrollRestore;
        private TextBox ObjectValueIndexTextBox => (TextBox)FindName("Value_ObjectIndex_TextBox");
        private TextBox ObjectValueDisplayTextBox => (TextBox)FindName("Value_ObjectDisplay_TextBox");
        private Button ObjectValuePickButton => (Button)FindName("Value_ObjectPick_Button");
        private List<object> CurrentObjectPropertyChoices { get; set; } = [];
        private bool stageSpecificCameraNamesResolved;
        private bool stageSpecificCameraNamesResolutionAttempted;
        private IReadOnlyList<NameReference> stageSpecificCameraNames = [];
        private string stageSpecificCameraNamesResolutionMessage;

        private long _scanGeneration;
        private UPropertyTreeViewEntry _editorSelectedNode;
        private IReadOnlyList<IndexedName> _cachedScanNameChoices;
        private bool _hasPendingColorPickerChange;

        /// <summary>
        /// Reference to the package that the property we copied from is from
        /// </summary>
        private static WeakReference<IMEPackage> CopiedPropertyPackage { get; } = new(null); // Default to null but ensure weak reference is generated.

        /// <summary>
        /// The currently copied property.
        /// </summary>
        private static Property CopiedProperty { get; set; }

        /// <summary>
        /// The currently copied root property set for an export.
        /// </summary>
        private static PropertyCollection CopiedProperties { get; set; }

        /// <summary>
        /// The class name of the export the current root property set was copied from.
        /// </summary>
        private static string CopiedPropertiesClassName { get; set; }

        public InterpreterExportLoader() : base("Properties")
        {
            LoadCommands();
            InitializeComponent();
            Interpreter_TreeView.PreviewMouseDown += PropertyTree_UserInput;
            Interpreter_TreeView.PreviewMouseWheel += PropertyTree_UserInput;
            Interpreter_TreeView.PreviewKeyDown += PropertyTree_UserInput;
            Unloaded += InterpreterVoAudio_Unloaded;
            Unloaded += QuickMetadata_Unloaded;
            HideTopSelector = Settings.Interpreter_HideTopSelector;
            HideQuickMetadataBar = Settings.Interpreter_HideQuickMetadataBar;
            Settings.StaticPropertyChanged += SettingChanged;
            EditorSetElements.Add(Value_TextBox); //str, strref, int, float, obj
            EditorSetElements.Add(ObjectValueDisplayTextBox); // Object selector display
            EditorSetElements.Add(ObjectValuePickButton); // Object selector button
            EditorSetElements.Add(ObjectValueIndexTextBox); // Object UIndex selector
            EditorSetElements.Add(Value_ComboBox); //bool, name
            EditorSetElements.Add(NameIndexPrefix_TextBlock); //nameindex
            EditorSetElements.Add(NameIndex_TextBox); //nameindex
            EditorSetElements.Add(ParsedValue_TextBlock);
            Set_Button.Visibility = Visibility.Collapsed;

            //EditorSet_Separator.Visibility = Visibility.Collapsed;
        }

        void SettingChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Settings.Interpreter_AdvancedDisplay))
            {
                OnPropertyChanged(nameof(AdvancedView));
                OnPropertyChanged(nameof(ShowPropOffsets));
            }
            else if (e.PropertyName == nameof(Settings.Interpreter_HideTopSelector))
            {
                HideTopSelector = Settings.Interpreter_HideTopSelector;
            }
            else if (e.PropertyName == nameof(Settings.Interpreter_HideQuickMetadataBar))
            {
                HideQuickMetadataBar = Settings.Interpreter_HideQuickMetadataBar;
            }
            else if (e.PropertyName == nameof(Settings.Global_UseOwnerFriendlyNames))
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(new Action(HandleOwnerFriendlyNamesSettingChanged));
                    return;
                }

                HandleOwnerFriendlyNamesSettingChanged();
            }
        }

        private void HandleOwnerFriendlyNamesSettingChanged()
        {
            if (CurrentLoadedExport == null || !UseAssetDatabaseOwnerFriendlyNames)
            {
                return;
            }

            if (ShouldRescanForOwnerFriendlyNamesSetting())
            {
                LoadExport(CurrentLoadedExport);
            }
        }

        private bool ShouldRescanForOwnerFriendlyNamesSetting()
        {
            if (CurrentLoadedExport == null)
            {
                return false;
            }

            if (CurrentLoadedExport.ClassName == "BioConversation")
            {
                return true;
            }

            return PropertiesMayDisplayOwnerFriendlyName(CurrentLoadedProperties, CurrentLoadedExport.FileRef);
        }

        private static bool PropertiesMayDisplayOwnerFriendlyName(PropertyCollection properties, IMEPackage package)
        {
            if (properties == null || package == null)
            {
                return false;
            }

            foreach (Property prop in properties)
            {
                switch (prop)
                {
                    case ObjectProperty op when op.Value > 0 && package.TryGetUExport(op.Value, out var target) && target.ClassName == "BioConversation":
                        return true;
                    case NameProperty np when np.Value.Name == "Owner" && np.Name.Name is "m_nmSFXFindActor" or "m_nmFindActor":
                        return true;
                    case StructProperty sp when PropertiesMayDisplayOwnerFriendlyName(sp.Properties, package):
                        return true;
                    case ArrayProperty<ObjectProperty> objArray:
                        foreach (var item in objArray)
                        {
                            if (item.Value > 0 && package.TryGetUExport(item.Value, out var target) && target.ClassName == "BioConversation")
                            {
                                return true;
                            }
                        }
                        break;
                    case ArrayProperty<StructProperty> structArray:
                        foreach (var item in structArray)
                        {
                            if (PropertiesMayDisplayOwnerFriendlyName(item.Properties, package))
                            {
                                return true;
                            }
                        }
                        break;
                }
            }

            return false;
        }

        private sealed class OwnerFriendlyNameDisplayContext
        {
            public bool Enabled { get; init; }
            public IReadOnlyList<string> ConversationSpeakers { get; init; }
            public string ConversationOwnerDisplayName { get; init; }
            public bool ConversationOwnerNeedsAsync { get; init; }
            public IReadOnlyList<IndexedName> SharedNameChoices { get; init; }
            public Dictionary<int, string> ExportToStringCache { get; } = [];
            public bool PersistentLevelResolved { get; set; }
            public Level CachedPersistentLevel { get; set; }
            public PackageLightGuidIndex LightGuidIndex { get; set; }
            public List<UPropertyTreeViewEntry> PendingBioConversationOwnerIntNodes { get; } = [];
            public List<(UPropertyTreeViewEntry Node, ExportEntry BioConvExport)> PendingBioConversationObjectNodes { get; } = [];
            public List<UPropertyTreeViewEntry> PendingOwnerActorNameNodes { get; } = [];
        }

        private void QueueAsyncOwnerFriendlyNameUpdates(ExportEntry loadedExport, OwnerFriendlyNameDisplayContext context, long scanGeneration)
        {
            if (loadedExport == null || context == null || !context.Enabled || !Settings.Global_UseOwnerFriendlyNames)
            {
                return;
            }

            // 1. BioConversation nSpeakerIndex / nListenerIndex == -1
            if (context.ConversationOwnerNeedsAsync && context.PendingBioConversationOwnerIntNodes.Count > 0)
            {
                var pendingNodes = context.PendingBioConversationOwnerIntNodes;
                _ = ConversationOwnerFriendlyNameResolver.ResolveConversationOwnerFriendlyNameAsync(loadedExport)
                    .ContinueWith(task =>
                    {
                        if (task.IsFaulted || task.IsCanceled)
                            return;

                        string resolved = task.Result;
                        if (string.IsNullOrWhiteSpace(resolved) || !Settings.Global_UseOwnerFriendlyNames)
                            return;

                        string display = ConversationOwnerFriendlyNameResolver.FormatOwnerDisplayName(resolved, package: loadedExport.FileRef);
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_scanGeneration != scanGeneration || !ReferenceEquals(CurrentLoadedExport, loadedExport) || !Settings.Global_UseOwnerFriendlyNames)
                                return;

                            bool changed = false;
                            foreach (var node in pendingNodes)
                            {
                                if (node.Property is IntProperty { Value: -1 })
                                {
                                    node.ParsedValue = display;
                                    changed = true;
                                }
                            }

                            if (changed && HasPropertyFilterText)
                            {
                                ApplyPropertyFilter(capturePreFilterStateIfNeeded: false);
                            }
                        }), DispatcherPriority.Background);
                    }, TaskScheduler.Default);
            }

            // 2. ObjectProperty references pointing to BioConversation exports
            if (context.PendingBioConversationObjectNodes.Count > 0)
            {
                foreach (var group in context.PendingBioConversationObjectNodes.GroupBy(item => item.BioConvExport))
                {
                    ExportEntry bioConvExport = group.Key;
                    var groupNodes = group.Select(item => item.Node).ToList();
                    _ = ConversationOwnerFriendlyNameResolver.ResolveConversationOwnerFriendlyNameAsync(bioConvExport)
                        .ContinueWith(task =>
                        {
                            if (task.IsFaulted || task.IsCanceled)
                                return;

                            string resolved = task.Result;
                            if (string.IsNullOrWhiteSpace(resolved) || !Settings.Global_UseOwnerFriendlyNames)
                                return;

                            string displayText = ConversationOwnerFriendlyNameResolver.FormatBioConversationEntryDisplayText(bioConvExport, resolved);
                            string ownerSuffix = ConversationOwnerFriendlyNameResolver.FormatOwnerDisplayName(resolved, package: bioConvExport.FileRef);
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (_scanGeneration != scanGeneration || !ReferenceEquals(CurrentLoadedExport, loadedExport) || !Settings.Global_UseOwnerFriendlyNames)
                                    return;

                                bool changed = false;
                                foreach (var node in groupNodes)
                                {
                                    if (node.Property is ObjectProperty op && op.Value == bioConvExport.UIndex)
                                    {
                                        node.ParsedValue = displayText;
                                        node.EditableValue = $"{bioConvExport.UIndex} ({ownerSuffix})";
                                        node.InlineObjectDisplayValue = $"{bioConvExport.UIndex} {displayText}";
                                        changed = true;
                                    }
                                }

                                if (changed && HasPropertyFilterText)
                                {
                                    ApplyPropertyFilter(capturePreFilterStateIfNeeded: false);
                                }
                            }), DispatcherPriority.Background);
                        }, TaskScheduler.Default);
                }
            }

            // 3. NameProperty m_nmSFXFindActor / m_nmFindActor == Owner
            if (context.PendingOwnerActorNameNodes.Count > 0)
            {
                var pendingNameNodes = context.PendingOwnerActorNameNodes;
                _ = ConversationOwnerFriendlyNameResolver.ResolveOwnerFriendlyNameForExportAsync(loadedExport)
                    .ContinueWith(task =>
                    {
                        if (task.IsFaulted || task.IsCanceled)
                            return;

                        string resolved = task.Result;
                        if (string.IsNullOrWhiteSpace(resolved) || !Settings.Global_UseOwnerFriendlyNames)
                            return;

                        string display = ActorTagLookup.FormatOwnerTag(resolved, loadedExport.FileRef, "Owner");
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (_scanGeneration != scanGeneration || !ReferenceEquals(CurrentLoadedExport, loadedExport) || !Settings.Global_UseOwnerFriendlyNames)
                                return;

                            bool changed = false;
                            foreach (var node in pendingNameNodes)
                            {
                                if (node.Property is NameProperty np && np.Value.Name == "Owner")
                                {
                                    node.ParsedValue = display;
                                    changed = true;
                                }
                            }

                            if (changed && HasPropertyFilterText)
                            {
                                ApplyPropertyFilter(capturePreFilterStateIfNeeded: false);
                            }
                        }), DispatcherPriority.Background);
                    }, TaskScheduler.Default);
            }
        }

        private static void ForceSimpleModeChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            var i = (InterpreterExportLoader)obj;
            i.OnPropertyChanged(nameof(AdvancedView));
            i.OnPropertyChanged(nameof(ShowPropOffsets));
        }

        private static void DisableHexBoxChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            var i = (InterpreterExportLoader)obj;
            if ((bool)e.NewValue)
            {
                i.hexBoxContainer.Visibility = i.HexProps_GridSplitter.Visibility = i.ToggleHexbox_Button.Visibility = i.SaveHexChange_Button.Visibility = i.HexInfoStatusBar.Visibility = Visibility.Collapsed;
                i.HexboxColumn_GridSplitter_ColumnDefinition.Width = new GridLength(0);
                i.HexboxColumnDefinition.MinWidth = 0;
                i.HexboxColumnDefinition.MaxWidth = 0;
                i.HexboxColumnDefinition.Width = new GridLength(0);
            }
            else
            {
                i.hexBoxContainer.Visibility = i.HexProps_GridSplitter.Visibility = i.ToggleHexbox_Button.Visibility = i.SaveHexChange_Button.Visibility = i.HexInfoStatusBar.Visibility = Visibility.Visible;
                i.HexboxColumnDefinition.Width = new GridLength(i.HexBoxMinWidth);
                i.HexboxColumn_GridSplitter_ColumnDefinition.Width = new GridLength(1);
                i.HexboxColumnDefinition.bind(ColumnDefinition.MinWidthProperty, i, nameof(HexBoxMinWidth));
                i.HexboxColumnDefinition.bind(ColumnDefinition.MaxWidthProperty, i, nameof(HexBoxMaxWidth));
            }
            i.OnPropertyChanged(nameof(ShowPropOffsets));
        }

        private static void HideTopSelectorChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            var i = (InterpreterExportLoader)obj;
            if (i.TopSelector_ToolBar != null)
            {
                i.TopSelector_ToolBar.Visibility = (bool)e.NewValue ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        private static void SubstituteImageForHexBoxChangedCallback(DependencyObject obj, DependencyPropertyChangedEventArgs e)
        {
            // The hex box is native WPF, so busy overlays draw over it directly. Nothing to substitute.
        }

        private UPropertyTreeViewEntry _selectedItem;
        public UPropertyTreeViewEntry SelectedItem
        {
            get => _selectedItem;
            set => SetProperty(ref _selectedItem, value);
        }

        private UPropertyTreeViewEntry _treeSelectedItem;
        public UPropertyTreeViewEntry TreeSelectedItem
        {
            get => _treeSelectedItem;
            set
            {
                if (SetProperty(ref _treeSelectedItem, value))
                {
                    OnPropertyChanged(nameof(IsStringRefSelected));
                    OnPropertyChanged(nameof(IsPlotPropertySelected));
                }
            }
        }

        public bool IsStringRefSelected => IsTlkStringRefProperty(TreeSelectedItem?.Property, TreeSelectedItem?.UPParent?.Property);
        public bool IsPlotPropertySelected => GetPlotPickerType(TreeSelectedItem?.Property, TreeSelectedItem?.UPParent?.Property, CurrentLoadedExport).HasValue;

        internal static PlotRecordType? GetPlotPickerType(Property property, Property parentProperty, ExportEntry export)
        {
            if (property is not IntProperty intProp || export == null || export.Game is MEGame.Unknown or MEGame.UDK)
            {
                return null;
            }

            string propName = intProp.Name.Name;
            if (string.IsNullOrEmpty(propName))
            {
                return null;
            }

            if (propName.Equals("m_nIndex", StringComparison.OrdinalIgnoreCase))
            {
                switch (export.ClassName)
                {
                    case "BioSeqVar_StoryManagerStateId":
                    case "BioSeqVar_StoryManagerBool":
                    case "BioSeqAct_PMCheckState":
                        return PlotRecordType.Bool;
                    case "BioSeqVar_StoryManagerInt":
                        return PlotRecordType.Int;
                    case "BioSeqVar_StoryManagerFloat":
                        return PlotRecordType.Float;
                    case "BioSeqAct_PMCheckConditional":
                        return PlotRecordType.Conditional;
                    case "BioSeqAct_PMExecuteConsequence":
                    case "BioSeqAct_PMExecuteTransition":
                        return PlotRecordType.Transition;
                    case "SFXSceneShopNodePlotCheck":
                        if (!export.IsDefaultObject)
                        {
                            ESFXSSPlotVarType varType = export.GetProperty<EnumProperty>("VarType")
                                .GetEnumValOrDefault(ESFXSSPlotVarType.PlotVar_Unset);
                            return varType switch
                            {
                                ESFXSSPlotVarType.PlotVar_Float => PlotRecordType.Float,
                                ESFXSSPlotVarType.PlotVar_Int => PlotRecordType.Int,
                                _ => PlotRecordType.Bool
                            };
                        }
                        return PlotRecordType.Bool;
                    default:
                        return PlotRecordType.Bool;
                }
            }

            if (export.ClassName == "BioWorldInfo" && propName == "Conditional")
            {
                return PlotRecordType.Conditional;
            }

            if (export.ClassName == "BioConversation")
            {
                if (propName == "nConditionalFunc")
                {
                    if (parentProperty is StructProperty parentStruct
                        && parentStruct.GetProp<BoolProperty>("bFireConditional") is { Value: false })
                    {
                        return PlotRecordType.Bool;
                    }
                    return PlotRecordType.Conditional;
                }

                if (propName == "nStateTransition")
                {
                    return PlotRecordType.Transition;
                }
            }

            if (propName is "VisibleConditional" or "UsableConditional" or "ReaperControlCondition"
                or "PlanetLandCondition" or "PlanetPlotLabelCondition" or "DisplayGAWCondition"
                or "InvasionCondition" or "DestructionCondition")
            {
                return PlotRecordType.Conditional;
            }

            return null;
        }

        internal static bool IsTlkStringRefProperty(Property property, Property parentProperty = null)
        {
            if (property is StringRefProperty)
            {
                return true;
            }

            if (property is not IntProperty)
            {
                return false;
            }

            string propertyName = property.Name.Name;
            if (string.IsNullOrWhiteSpace(propertyName) || propertyName == "None")
            {
                propertyName = parentProperty?.Name.Name;
            }

            return IsTlkStringRefPropertyName(propertyName);
        }

        private static bool IsTlkStringRefPropertyName(string propertyName) =>
            !string.IsNullOrWhiteSpace(propertyName)
            && (propertyName.Contains("StrRef", StringComparison.OrdinalIgnoreCase)
                || propertyName.Contains("StringRef", StringComparison.OrdinalIgnoreCase)
                || propertyName.Contains("StringID", StringComparison.OrdinalIgnoreCase));

        #region Commands
        public ICommand RemovePropertyCommand { get; set; }
        public ICommand AddPropertyCommand { get; set; }
        public ICommand IncrementHenchmenFloatPropertiesCommand { get; set; }
        public ICommand AddPropertiesToStructCommand { get; set; }
        public ICommand CollapseChildrenCommand { get; set; }
        public ICommand ExpandChildrenCommand { get; set; }
        public ICommand SortChildrenCommand { get; set; }
        public ICommand SortParsedArrayAscendingCommand { get; set; } //obj, name only
        public ICommand SortParsedArrayDescendingCommand { get; set; } //obj, name only
        public ICommand SortValueArrayAscendingCommand { get; set; }
        public ICommand SortValueArrayDescendingCommand { get; set; }
        public ICommand PopoutInterpreterForObjectValueCommand { get; set; }
        public ICommand MoveArrayElementUpCommand { get; set; }
        public ICommand MoveArrayElementDownCommand { get; set; }
        public ICommand MoveArrayElementToTopCommand { get; set; }
        public ICommand MoveArrayElementToBottomCommand { get; set; }
        public ICommand SaveHexChangesCommand { get; set; }
        public ICommand ToggleHexBoxCommand { get; set; }
        public ICommand ToggleTopSelectorCommand { get; set; }
        public ICommand AddArrayElementCommand { get; set; }
        public ICommand AddArrayElementAboveCommand { get; set; }
        public ICommand AddArrayElementBelowCommand { get; set; }
        public ICommand AddMultipleArrayElementsCommand { get; set; }
        public ICommand RemoveArrayElementCommand { get; set; }
        public ICommand DeleteSelectedArrayElementCommand { get; set; }
        public ICommand CloneArrayElementCommand { get; set; }
        public ICommand MultiCloneArrayElementCommand { get; set; }
        public ICommand DeleteArrayElementCommand { get; set; }
        public ICommand ClearArrayCommand { get; set; }
        public ICommand CopyValueCommand { get; set; }
        public ICommand CopyPropNameCommand { get; set; }
        public ICommand CopyUnrealScriptPropValueCommand { get; set; }
        public ICommand CopyAllPropertiesCommand { get; set; }
        public ICommand GenerateGUIDCommand { get; set; }
        public ICommand OpenInPackageEditorCommand { get; set; }
        public ICommand OpenInMeshplorerCommand { get; set; }
        public ICommand AttemptOpenImportDefinitionCommand { get; set; }
        public ICommand MatchMaterialsToSkeletalMeshCommand { get; set; }
        public ICommand SyncMeshLodMaterialArraysCommand { get; set; }
        public ICommand OpenPlotElementCommand { get; set; }
        private void LoadCommands()
        {
            AddPropertiesToStructCommand = new GenericCommand(AddPropertiesToStruct, CanAddPropertiesToStruct);
            RemovePropertyCommand = new GenericCommand(RemoveProperty, CanRemoveProperty);
            AddPropertyCommand = new GenericCommand(AddProperty, CanAddProperty);
            IncrementHenchmenFloatPropertiesCommand = new GenericCommand(IncrementHenchmenFloatProperties, CanIncrementHenchmenFloatProperties);
            CollapseChildrenCommand = new GenericCommand(CollapseChildren, CanExpandOrCollapseChildren);
            ExpandChildrenCommand = new GenericCommand(ExpandChildren, CanExpandOrCollapseChildren);
            SortChildrenCommand = new GenericCommand(SortChildren, CanSortChildren);

            SortParsedArrayAscendingCommand = new GenericCommand(SortParsedArrayAscending, CanSortArrayPropByParsedValue);
            SortParsedArrayDescendingCommand = new GenericCommand(SortParsedArrayDescending, CanSortArrayPropByParsedValue);
            SortValueArrayAscendingCommand = new GenericCommand(SortValueArrayAscending, CanSortArrayPropByValue);
            SortValueArrayDescendingCommand = new GenericCommand(SortValueArrayDescending, CanSortArrayPropByValue);
            ClearArrayCommand = new GenericCommand(ClearArray, CanClearArray);
            PopoutInterpreterForObjectValueCommand = new GenericCommand(PopoutInterpreterForObj, ObjectPropertyExportIsSelected);
            OpenInMeshplorerCommand = new GenericCommand(OpenReferenceInMeshplorer, CanOpenInMeshplorer);
            MatchMaterialsToSkeletalMeshCommand = new GenericCommand(MatchMaterialsToSkeletalMesh, CanMatchMaterialsToSkeletalMesh);
            SyncMeshLodMaterialArraysCommand = new GenericCommand(SyncMeshLodMaterialArrays, CanSyncMeshLodMaterialArrays);

            SaveHexChangesCommand = new GenericCommand(Interpreter_SaveHexChanges, IsExportLoaded);
            ToggleHexBoxCommand = new GenericCommand(ToggleHexbox);
            ToggleTopSelectorCommand = new GenericCommand(ToggleTopSelector);
            ToggleQuickMetadataBarCommand = new GenericCommand(ToggleQuickMetadataBar);
            AddArrayElementCommand = new GenericCommand(AddArrayElement, CanAddArrayElement);
            AddArrayElementAboveCommand = new GenericCommand(AddArrayElementAbove, CanAddArrayElementRelativeToSelection);
            AddArrayElementBelowCommand = new GenericCommand(AddArrayElementBelow, CanAddArrayElementRelativeToSelection);
            AddMultipleArrayElementsCommand = new GenericCommand(AddMultipleArrayElements, CanAddArrayElement);
            RemoveArrayElementCommand = new GenericCommand(RemoveArrayElement, ArrayElementIsSelected);
            DeleteSelectedArrayElementCommand = new GenericCommand(RemoveArrayElement, ArrayElementIsSelected);
            CloneArrayElementCommand = new GenericCommand(CloneArrayElement, ArrayElementIsSelected);
            MultiCloneArrayElementCommand = new GenericCommand(MultiCloneArrayElements, ArrayElementIsSelected);
            DeleteArrayElementCommand = new GenericCommand(RemoveArrayElement, ArrayElementIsSelected);
            MoveArrayElementUpCommand = new GenericCommand(MoveArrayElementUp, CanMoveArrayElementUp);
            MoveArrayElementDownCommand = new GenericCommand(MoveArrayElementDown, CanMoveArrayElementDown);
            MoveArrayElementToTopCommand = new GenericCommand(MoveArrayElementToTop, CanMoveArrayElementToTop);
            MoveArrayElementToBottomCommand = new GenericCommand(MoveArrayElementToBottom, CanMoveArrayElementToBottom);
            GenerateGUIDCommand = new GenericCommand(GenerateNewGUID, IsItemGUIDImmutable);
            NavigateToEntryCommandInternal = new GenericCommand(FireNavigateCallback, CanFireNavigateCallback);
            GoToObjectCommand = new RelayCommand(NavigateToObject, CanNavigateToObject);
            GoToLightGuidCommand = new RelayCommand(NavigateToLightGuid, CanNavigateToLightGuid);
            GoToMaleVoEventCommand = CreateVoTrackNavigationCommand(isFemale: false, stream: false);
            GoToFemaleVoEventCommand = CreateVoTrackNavigationCommand(isFemale: true, stream: false);
            GoToMaleVoStreamCommand = CreateVoTrackNavigationCommand(isFemale: false, stream: true);
            GoToFemaleVoStreamCommand = CreateVoTrackNavigationCommand(isFemale: true, stream: true);
            LoadVoAudioPlaybackCommands();
            OpenInPackageEditorCommand = new GenericCommand(OpenInPackageEditor, ObjectPropertyExportIsSelected);
            AttemptOpenImportDefinitionCommand = new GenericCommand(AttemptOpenImport, ObjectPropertyImportIsSelected);
            OpenPlotElementCommand = new GenericCommand(OpenPlotElement, CanOpenPlotElement);

            CopyValueCommand = new GenericCommand(CopyPropertyValue, CanCopyPropertyValue);
            CopyPropNameCommand = new GenericCommand(CopyPropertyName, CanCopyPropertyName);
            CopyUnrealScriptPropValueCommand = new GenericCommand(CopyUnrealScriptPropValue, CanCopyUnrealScriptPropValue);

            CopyPropertyCommand = new GenericCommand(CopyProperty, CanCopyProperty);
            CopyAllPropertiesCommand = new GenericCommand(CopyAllProperties, CanCopyAllProperties);
            PastePropertyCommand = new GenericCommand(PasteProperty, CanPasteProperty);
        }

        private bool CanOpenPlotElement()
        {
            if (CurrentLoadedExport == null
                || Interpreter_TreeView?.SelectedItem is not UPropertyTreeViewEntry
                {
                    Property: IntProperty { Value: not 0 } indexProperty,
                    UPParent.Property: null
                }
                || indexProperty.Name != "m_nIndex")
            {
                return false;
            }

            return CurrentLoadedExport.ClassName is "BioSeqAct_PMCheckState"
                or "BioSeqAct_PMCheckConditional"
                or "BioSeqAct_PMExecuteTransition";
        }

        private void OpenPlotElement()
        {
            if (!CanOpenPlotElement()
                || Interpreter_TreeView.SelectedItem is not UPropertyTreeViewEntry { Property: IntProperty indexProperty })
            {
                return;
            }

            switch (CurrentLoadedExport.ClassName)
            {
                case "BioSeqAct_PMCheckState":
                    OpenPlotDatabaseElement(PlotDatabases.FindPlotBoolByID(indexProperty.Value, Pcc.Game), "bool", indexProperty.Value);
                    break;
                case "BioSeqAct_PMCheckConditional":
                    if (Pcc.Game.IsGame3() || Pcc.Game is MEGame.LE1 or MEGame.LE2 or MEGame.ME1 or MEGame.ME2)
                    {
                        OpenConditional(indexProperty.Value);
                    }
                    else
                    {
                        OpenPlotDatabaseElement(PlotDatabases.FindPlotConditionalByID(indexProperty.Value, Pcc.Game), "conditional", indexProperty.Value);
                    }
                    break;
                case "BioSeqAct_PMExecuteTransition":
                    OpenTransition(indexProperty.Value);
                    break;
            }
        }

        private void OpenPlotDatabaseElement(PlotElement element, string elementType, int id)
        {
            if (element == null)
            {
                MessageBox.Show(Window.GetWindow(this), $"Could not find {elementType} {id} in the plot database.", "Property Interpreter", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var plotDatabase = new PlotManagerWindow(Pcc.Game, element);
            plotDatabase.Show();
        }

        private void OpenConditional(int conditionalId)
        {
            string matchedFile = BioAutoConditionalsHelper.FindConditionalFileContainingId(Pcc.Game, conditionalId);

            if (matchedFile == null)
            {
                string expectedFormat = Pcc.Game.IsGame3() ? ".cnd file" : "PlotManager or DLC Startup package";
                MessageBox.Show(Window.GetWindow(this), $"Could not find conditional {conditionalId} in any mounted {expectedFormat}.", "Property Interpreter", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var conditionalsEditor = new ConditionalsEditorWindow();
            conditionalsEditor.Show();
            conditionalsEditor.LoadFile(matchedFile, conditionalId);
        }

        private void OpenTransition(int transitionId)
        {
            string cookedPath = MEDirectories.GetCookedPath(Pcc.Game);
            static IEnumerable<string> AppendIfPathAvailable(IEnumerable<string> paths, string baseDir, string relativePath) =>
                string.IsNullOrEmpty(baseDir) ? paths : paths.Append(Path.Combine(baseDir, relativePath));

            IEnumerable<string> plotFiles = Pcc.Game switch
            {
                MEGame.ME3 or MEGame.LE3 => AppendIfPathAvailable(
                    MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                        .OrderByDescending(directory => MELoadedDLC.GetMountPriority(directory, Pcc.Game))
                        .Select(directory => Path.Combine(directory, Pcc.Game.CookedDirName(), $"Startup_{MELoadedDLC.GetDLCNameFromDir(directory)}_INT.pcc")),
                    cookedPath, "SFXGameInfoSP_SF.pcc")
                    .Where(File.Exists),
                MEGame.ME2 or MEGame.LE2 => AppendIfPathAvailable(
                    MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                        .OrderByDescending(directory => MELoadedDLC.GetMountPriority(directory, Pcc.Game))
                        .Select(directory => Path.Combine(directory, Pcc.Game.CookedDirName(), $"Startup_{MELoadedDLC.GetDLCNameFromDir(directory)}_INT.pcc")),
                    cookedPath, "Startup_INT.pcc")
                    .Where(File.Exists),
                MEGame.LE1 => AppendIfPathAvailable(
                    MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                        .OrderByDescending(directory => MELoadedDLC.GetMountPriority(directory, Pcc.Game))
                        .Select(directory => Path.Combine(directory, Pcc.Game.CookedDirName(), $"Startup_{MELoadedDLC.GetDLCNameFromDir(directory)}_INT.pcc")),
                    cookedPath, "BIOC_Materials.pcc")
                    .Where(File.Exists),
                MEGame.ME1 => AppendIfPathAvailable(
                    MELoadedDLC.GetEnabledDLCFolders(Pcc.Game)
                        .OrderByDescending(directory => MELoadedDLC.GetMountPriority(directory, Pcc.Game))
                        .Select(directory => Path.Combine(directory, Pcc.Game.CookedDirName(), $@"Packages\PlotManagerAuto{MELoadedDLC.GetDLCNameFromDir(directory)}.upk")),
                    cookedPath, @"Packages\PlotManagerAuto.upk")
                    .Where(File.Exists),
                _ => []
            };

            string matchedFile = null;
            foreach (string plotFile in plotFiles)
            {
                using IMEPackage package = MEPackageHandler.OpenMEPackage(plotFile);
                if (StateEventMapView.TryFindStateEventMap(package, out ExportEntry export)
                    && BinaryBioStateEventMap.Load(export).StateEvents.ContainsKey(transitionId))
                {
                    matchedFile = plotFile;
                    break;
                }
            }

            if (matchedFile == null)
            {
                MessageBox.Show(Window.GetWindow(this), $"Could not find transition {transitionId} in any mounted state event map.", "Property Interpreter", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var plotEditor = new PlotEditorWindow();
            plotEditor.Show();
            plotEditor.LoadFile(matchedFile);
            plotEditor.GoToStateEvent(transitionId);
        }

        private void CopyProperty()
        {
            if ((SelectedItem ?? Interpreter_TreeView?.SelectedItem as UPropertyTreeViewEntry) is UPropertyTreeViewEntry tvi && tvi.UPParent != null && tvi.UPParent.Property == null && tvi.Property is not NoneProperty)
            {
                CopiedProperty = tvi.Property.DeepClone();
                CopiedProperties = null;
                CopiedPropertiesClassName = null;
                CopiedPropertyPackage.SetTarget(CurrentLoadedExport.FileRef);
            }
        }

        private void CopyAllProperties()
        {
            if (!CanCopyAllProperties())
            {
                return;
            }

            CopiedProperties = (CurrentLoadedProperties ?? CurrentLoadedExport.GetProperties(includeNoneProperties: true)).DeepClone();
            CopiedProperty = null;
            CopiedPropertiesClassName = CurrentLoadedExport.ClassName;
            CopiedPropertyPackage.SetTarget(CurrentLoadedExport.FileRef);
        }

        private void PasteProperty()
        {
            if (!CopiedPropertyPackage.TryGetTarget(out var package)
                || CurrentLoadedExport == null
                || package != CurrentLoadedExport.FileRef)
            {
                return;
            }

            if (CopiedProperties is not null)
            {
                bool targetHasProperties = (CurrentLoadedProperties?.Any(prop => prop is not NoneProperty) == true)
                                           || CurrentLoadedExport.GetProperties().Any();
                if (targetHasProperties)
                {
                    string overwriteMessage = "This will replace all properties on this export. Properties not in the copied set will be removed.";
                    if (!string.IsNullOrEmpty(CopiedPropertiesClassName)
                        && !string.Equals(CopiedPropertiesClassName, CurrentLoadedExport.ClassName, StringComparison.Ordinal))
                    {
                        overwriteMessage += $"{Environment.NewLine}{Environment.NewLine}Copied from {CopiedPropertiesClassName}, pasting into {CurrentLoadedExport.ClassName}.";
                    }

                    var overwrite = MessageBox.Show(Window.GetWindow(this), overwriteMessage, "Overwrite warning", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
                    if (!overwrite)
                    {
                        return;
                    }
                }

                CurrentLoadedExport.WriteProperties(CopiedProperties.DeepClone());
                return;
            }

            if (CopiedProperty is null)
            {
                return;
            }

            Property propertyToPaste = CopiedProperty.DeepClone();
            Property existingProp = (CurrentLoadedProperties ?? CurrentLoadedExport.GetProperties())
                .FirstOrDefault(prop => prop.Name == propertyToPaste.Name && prop.StaticArrayIndex == propertyToPaste.StaticArrayIndex);

            if (existingProp != null)
            {
                string overwriteMessage = $"This export already has a property named {existingProp.Name}. Do you want to overwrite it?";
                var overwrite = MessageBox.Show(Window.GetWindow(this), overwriteMessage, "Overwrite warning", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
                if (!overwrite)
                {
                    return;
                }
            }

            CurrentLoadedExport.WriteProperty(propertyToPaste);
        }

        private bool CanPasteProperty()
        {
            return CurrentLoadedExport != null && CopiedPropertyPackage != null
                                               && CopiedPropertyPackage.TryGetTarget(out var package)
                                               && package == CurrentLoadedExport.FileRef
                                               && (CopiedProperty != null || CopiedProperties is not null)
                                               && CurrentLoadedExport.ClassName != @"Function"
                                               && CurrentLoadedExport.ClassName != @"Class"; // We should probably make it so you can only do it if we know it supports that property, but this is a POC
        }

        private bool CanCopyProperty()
        {
            if (CurrentLoadedExport != null && (SelectedItem ?? Interpreter_TreeView?.SelectedItem as UPropertyTreeViewEntry) is UPropertyTreeViewEntry tvi)
            {
                if (tvi.Property is NoneProperty) return false; // You cannot copy NoneProperties
                return tvi.UPParent != null && tvi.UPParent.Property == null; // Parent has no property, which means this is a root node
            }
            return false;
        }

        private bool CanCopyAllProperties()
        {
            return CurrentLoadedExport != null
                   && CurrentLoadedExport.ClassName != @"Function"
                   && CurrentLoadedExport.ClassName != @"Class"
                   && CurrentLoadedProperties?.Any(prop => prop is not NoneProperty) == true;
        }

        private void CopyUnrealScriptPropValue()
        {
            try
            {
                if (Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry { Property: ArrayPropertyBase prop })
                {
                    UnrealScriptOptionsPackage usop = new UnrealScriptOptionsPackage();
                    var lib = new FileLib(Pcc);
                    lib.Initialize(usop);//not going to check for failure since we're just decompiling
                    string value = UnrealScriptCompiler.GetPropertyLiteralValue(prop, CurrentLoadedExport, lib, usop);
                    Clipboard.SetText(value);
                }
                //clear that chonky FileLib out of memory
                MemoryAnalyzer.ForceFullGC(true);
            }
            catch
            {
                // sometimes errors occur on copy when clipboard is locked. Dont do anything
            }
        }

        private bool CanCopyUnrealScriptPropValue() => Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry { Property: ArrayPropertyBase };

        private void CopyPropertyValue()
        {
            try
            {
                if (Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry tvi && !string.IsNullOrWhiteSpace(tvi.ParsedValue))
                {
                    Clipboard.SetText(tvi.ParsedValue);
                }
            }
            catch
            {
                // sometimes errors occur on copy when clipboard is locked. Dont do anything
            }
        }

        private bool CanCopyPropertyValue()
        {
            if (Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry tvi && !string.IsNullOrWhiteSpace(tvi.ParsedValue))
            {
                return true;
            }

            return false;
        }

        private void CopyPropertyName()
        {
            try
            {
                if (Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry tvi)
                {
                    Clipboard.SetText(tvi.Property.Name.Instanced);
                }
            }
            catch
            {
                // sometimes errors occur on copy when clipboard is locked. Dont do anything
            }
        }

        private bool CanCopyPropertyName() => Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry { Property: not null };

        private void AttemptOpenImport()
        {
            if (CurrentLoadedExport != null && SelectedItem?.Property is ObjectProperty op && CurrentLoadedExport.FileRef.IsImport(op.Value))
            {
                using var packageCache = new PackageCache();
                var export = EntryImporter.ResolveImport(CurrentLoadedExport.FileRef.GetImport(op.Value), packageCache);
                if (export != null)
                {
                    var p = new PackageEditorWindow();
                    p.Show();
                    if (!export.FileRef.IsModified && !string.IsNullOrEmpty(export.FileRef.FilePath) && File.Exists(export.FileRef.FilePath))
                    {
                        p.LoadFile(export.FileRef.FilePath, export.UIndex);
                    }
                    else
                    {
                        p.LoadEntry(export);
                    }
                    p.Activate(); //bring to front        
                }
                else
                {
                    MessageBox.Show("Could not find source of this import. Make sure files are properly named.");
                }
            }
        }

        private void OpenReferenceInMeshplorer()
        {
            if (SelectedItem.Property is ObjectProperty op)
            {
                var p = new Tools.Meshplorer.MeshplorerWindow(CurrentLoadedExport.FileRef.GetUExport(op.Value));
                p.Show();
                p.Activate(); //bring to front
            }
        }

        private bool CanOpenInMeshplorer()
        {
            if (CurrentLoadedExport != null && SelectedItem?.Property is ObjectProperty op && CurrentLoadedExport.FileRef.IsUExport(op.Value))
            {
                var entry = CurrentLoadedExport.FileRef.GetUExport(op.Value);
                return MeshRenderer.CanParseStatic(entry);
            }

            return false;
        }

        private void MatchMaterialsToSkeletalMesh()
        {
            if (!TryGetSelectedSupportedSkeletalMeshComponent(out ExportEntry componentExport))
            {
                return;
            }

            MatchMaterialsToSkeletalMesh(Window.GetWindow(this), componentExport);
        }

        internal static void MatchMaterialsToSkeletalMesh(Window owner, ExportEntry componentExport)
        {
            var componentProps = componentExport.GetProperties();
            if (componentProps.GetProp<ObjectProperty>("SkeletalMesh") is not { Value: not 0 } skeletalMeshProp)
            {
                MessageBox.Show(owner, $"{componentExport.InstancedFullPath} does not reference a SkeletalMesh.");
                return;
            }

            using var cache = new PackageCache();
            var skeletalMeshExport = skeletalMeshProp.ResolveToExport(componentExport.FileRef, cache);
            if (skeletalMeshExport is null || !skeletalMeshExport.IsA("SkeletalMesh"))
            {
                MessageBox.Show(owner, $"Could not resolve the SkeletalMesh referenced by {componentExport.InstancedFullPath}.");
                return;
            }

            SkeletalMesh skeletalMeshBinary;
            try
            {
                skeletalMeshBinary = skeletalMeshExport.GetBinaryData<SkeletalMesh>();
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"Could not read SkeletalMesh materials for {skeletalMeshExport.InstancedFullPath}:{Environment.NewLine}{ex.Message}");
                return;
            }

            int slotCount = skeletalMeshBinary.Materials?.Length ?? 0;
            if (slotCount == 0)
            {
                MessageBox.Show(owner, $"{skeletalMeshExport.InstancedFullPath} has no material slots.");
                return;
            }

            var resolvedSlots = new (IEntry SourceMaterial, IEntry LocalMaterial)[slotCount];
            for (int slotIndex = 0; slotIndex < slotCount; slotIndex++)
            {
                IEntry sourceMaterialEntry = skeletalMeshExport.FileRef.GetEntry(skeletalMeshBinary.Materials[slotIndex]);
                if (sourceMaterialEntry is null)
                {
                    continue;
                }

                IEntry localMaterialEntry;
                try
                {
                    localMaterialEntry = GetOrAddLocalMaterialReference(sourceMaterialEntry, componentExport.FileRef, cache);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(owner,
                        $"Could not create or locate a local reference for material slot {slotIndex} ({sourceMaterialEntry.InstancedFullPath}).{Environment.NewLine}{ex.Message}");
                    return;
                }

                if (localMaterialEntry is null)
                {
                    MessageBox.Show(owner, $"Could not create or locate a local reference for material slot {slotIndex} ({sourceMaterialEntry.InstancedFullPath}).");
                    return;
                }

                resolvedSlots[slotIndex] = (sourceMaterialEntry, localMaterialEntry);
            }

            var materialsProp = componentProps.GetProp<ArrayProperty<ObjectProperty>>("Materials") ?? new ArrayProperty<ObjectProperty>("Materials");
            ExportEntry templateMic = materialsProp
                .Select(prop => componentExport.FileRef.GetEntry(prop.Value))
                .OfType<ExportEntry>()
                .FirstOrDefault(entry => entry.ClassName == "MaterialInstanceConstant");

            int matchedSlotCount = 0;
            int updatedMicCount = 0;
            int createdMicCount = 0;
            var usedMicUIndexes = new HashSet<int>();

            for (int slotIndex = 0; slotIndex < slotCount; slotIndex++)
            {
                (IEntry sourceMaterialEntry, IEntry localMaterialEntry) = resolvedSlots[slotIndex];
                if (sourceMaterialEntry is null)
                {
                    SetMaterialSlotReference(materialsProp, slotIndex, null);
                    matchedSlotCount++;
                    continue;
                }

                ExportEntry micExport;
                if (slotIndex < materialsProp.Count
                    && componentExport.FileRef.GetEntry(materialsProp[slotIndex].Value) is ExportEntry { ClassName: "MaterialInstanceConstant" } existingMic
                    && usedMicUIndexes.Add(existingMic.UIndex))
                {
                    micExport = existingMic;
                    UpdateMaterialInstanceConstantParent(micExport, localMaterialEntry, sourceMaterialEntry as ExportEntry, regenerateGuid: false);
                    updatedMicCount++;
                }
                else
                {
                    micExport = templateMic is not null
                        ? CloneMaterialInstanceConstant(templateMic, componentExport, localMaterialEntry, sourceMaterialEntry as ExportEntry)
                        : CreateMaterialInstanceConstant(componentExport, localMaterialEntry, sourceMaterialEntry as ExportEntry);
                    usedMicUIndexes.Add(micExport.UIndex);
                    templateMic ??= micExport;
                    createdMicCount++;
                }

                SetMaterialSlotReference(materialsProp, slotIndex, micExport);
                matchedSlotCount++;
            }

            while (materialsProp.Count > slotCount)
            {
                materialsProp.RemoveAt(materialsProp.Count - 1);
            }

            componentProps.AddOrReplaceProp(materialsProp);
            componentExport.WriteProperties(componentProps);

            MessageBox.Show(owner,
                $"Matched {matchedSlotCount} material slot{(matchedSlotCount == 1 ? string.Empty : "s")} for {componentExport.ObjectName.Instanced}.{Environment.NewLine}Updated {updatedMicCount} existing MIC{(updatedMicCount == 1 ? string.Empty : "s")} and created {createdMicCount} new MIC{(createdMicCount == 1 ? string.Empty : "s")}.",
                "Match materials to SkeletalMesh");
        }

        private bool CanMatchMaterialsToSkeletalMesh()
        {
            if (!TryGetSelectedSupportedSkeletalMeshComponent(out ExportEntry componentExport))
            {
                return false;
            }

            return CanMatchMaterialsToSkeletalMesh(componentExport);
        }

        internal static bool CanMatchMaterialsToSkeletalMesh(ExportEntry componentExport)
        {
            return componentExport is not null && componentExport.IsA("SkeletalMeshComponent");
        }

        private bool TryGetSelectedSupportedSkeletalMeshComponent(out ExportEntry componentExport)
        {
            componentExport = null;
            if (CurrentLoadedExport is null
                || SelectedItem?.Property is not ObjectProperty objectProperty
                || !CurrentLoadedExport.FileRef.IsUExport(objectProperty.Value))
            {
                return false;
            }

            componentExport = CurrentLoadedExport.FileRef.GetUExport(objectProperty.Value);
            return componentExport.IsA("SkeletalMeshComponent");
        }

        internal static IEntry GetOrAddLocalMaterialReference(IEntry sourceMaterialEntry, IMEPackage destinationPackage, PackageCache cache)
        {
            if (sourceMaterialEntry is null)
            {
                return null;
            }

            if (sourceMaterialEntry.FileRef == destinationPackage)
            {
                return sourceMaterialEntry;
            }

            var rop = new RelinkerOptionsPackage
            {
                Cache = cache,
                PortExportsAsImportsWhenPossible = true
            };

            return EntryImporter.GetOrAddCrossImportOrPackage(sourceMaterialEntry.InstancedFullPath, sourceMaterialEntry.FileRef, destinationPackage, rop);
        }

        private static ExportEntry CloneMaterialInstanceConstant(ExportEntry templateMic, ExportEntry componentExport, IEntry parentMaterialEntry, ExportEntry sourceMaterialExport)
        {
            var clone = EntryCloner.CloneEntry(templateMic, newParentUIndex: componentExport.UIndex);
            UpdateMaterialInstanceConstantParent(clone, parentMaterialEntry, sourceMaterialExport, regenerateGuid: true);
            return clone;
        }

        internal static ExportEntry CreateMaterialInstanceConstant(ExportEntry componentExport, IEntry parentMaterialEntry, ExportEntry sourceMaterialExport)
        {
            string baseName = $"{componentExport.ObjectName.Name}_MIC";
            var name = new NameReference(baseName);
            string parentPath = componentExport.InstancedFullPath;
            string testPath = $"{parentPath}.{name.Instanced}".TrimStart('.');
            int suffix = 1;
            while (componentExport.FileRef.FindEntry(testPath) != null)
            {
                suffix++;
                name = new NameReference($"{baseName}{suffix}");
                testPath = $"{parentPath}.{name.Instanced}".TrimStart('.');
            }

            var micExport = ExportCreator.CreateExport(componentExport.FileRef, name, "MaterialInstanceConstant", componentExport, indexed: false);
            if (componentExport != null)
            {
                micExport.ExportFlags |= UnrealFlags.EExportFlags.ForcedExport;
            }

            UpdateMaterialInstanceConstantParent(micExport, parentMaterialEntry, sourceMaterialExport, regenerateGuid: true);
            return micExport;
        }

        internal static void UpdateMaterialInstanceConstantParent(ExportEntry micExport, IEntry parentMaterialEntry, ExportEntry sourceMaterialExport, bool regenerateGuid)
        {
            var micProps = micExport.GetProperties();
            micProps.AddOrReplaceProp(new ObjectProperty(parentMaterialEntry, "Parent"));

            if (sourceMaterialExport?.GetProperty<StructProperty>("LightingGuid")?.DeepClone() is StructProperty parentLightingGuid)
            {
                parentLightingGuid.Name = "ParentLightingGuid";
                micProps.AddOrReplaceProp(parentLightingGuid);
            }
            else
            {
                micProps.RemoveNamedProperty("ParentLightingGuid");
            }

            if (regenerateGuid)
            {
                micProps.AddOrReplaceProp(CommonStructs.GuidProp(Guid.NewGuid(), "m_Guid"));
            }

            micExport.WriteProperties(micProps);
        }

        private static void SetMaterialSlotReference(ArrayProperty<ObjectProperty> materialsProp, int slotIndex, IEntry entry)
        {
            var property = new ObjectProperty(entry);
            if (slotIndex < materialsProp.Count)
            {
                materialsProp[slotIndex] = property;
            }
            else
            {
                materialsProp.Add(property);
            }
        }

        private void OpenInPackageEditor()
        {
            if (SelectedItem.Property is ObjectProperty op)
            {
                var p = new PackageEditorWindow();
                p.Show();
                p.LoadFile(CurrentLoadedExport.FileRef.FilePath, op.Value);
                p.Activate(); //bring to front
            }
        }

        private void FireNavigateCallback()
        {
            var objProp = (ObjectProperty)SelectedItem.Property;
            var entry = CurrentLoadedExport.FileRef.GetEntry(objProp.Value);
            NavigateToEntryCommand?.Execute(entry);
        }

        private bool CanFireNavigateCallback()
        {
            if (CurrentLoadedExport != null && NavigateToEntryCommand != null && SelectedItem is { Property: ObjectProperty op })
            {
                var entry = CurrentLoadedExport.FileRef.GetEntry(op.Value);
                return NavigateToEntryCommand.CanExecute(entry);
            }

            return false;
        }

        private IEntry GetObjectNavigationEntry(UPropertyTreeViewEntry node)
        {
            return CurrentLoadedExport != null && node?.AttachedExport == CurrentLoadedExport && node.Property is ObjectProperty property
                ? CurrentLoadedExport.FileRef.GetEntry(property.Value)
                : null;
        }

        private bool CanNavigateToObject(object parameter)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand,
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            return GetObjectNavigationEntry(parameter as UPropertyTreeViewEntry) is { } entry && command?.CanExecute(entry) == true;
        }

        private void NavigateToObject(object parameter)
        {
            NavigateToObject(parameter as UPropertyTreeViewEntry, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }

        private void NavigateToObject(UPropertyTreeViewEntry node, bool openInNewWindow)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand, openInNewWindow);
            if (GetObjectNavigationEntry(node) is { } entry && command?.CanExecute(entry) == true)
            {
                command.Execute(entry);
            }
        }

        private IEntry GetLightGuidNavigationEntry(UPropertyTreeViewEntry node)
        {
            if (CurrentLoadedExport == null
                || node?.AttachedExport != CurrentLoadedExport
                || !node.IsLightGuidReference
                || node.ResolvedLightExport is not { } lightExport)
            {
                return null;
            }

            return ReferenceEquals(lightExport.FileRef, CurrentLoadedExport.FileRef)
                   && CurrentLoadedExport.FileRef.GetEntry(lightExport.UIndex) == lightExport
                ? lightExport
                : null;
        }

        private bool CanNavigateToLightGuid(object parameter)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand,
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            return GetLightGuidNavigationEntry(parameter as UPropertyTreeViewEntry) is { } entry && command?.CanExecute(entry) == true;
        }

        private void NavigateToLightGuid(object parameter)
        {
            NavigateToLightGuid(parameter as UPropertyTreeViewEntry, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }

        private void NavigateToLightGuid(UPropertyTreeViewEntry node, bool openInNewWindow)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand, openInNewWindow);
            if (GetLightGuidNavigationEntry(node) is { } entry && command?.CanExecute(entry) == true)
            {
                command.Execute(entry);
            }
        }

        private IEntry GetVoTrackAudioNavigationEntry(UPropertyTreeViewEntry node, bool isFemale, bool stream)
        {
            if (CurrentLoadedExport == null || node?.AttachedExport != CurrentLoadedExport || !node.ShowVoTrackAudioNavigation)
            {
                return null;
            }

            var cacheKey = (node, isFemale, stream);
            if (voTrackAudioEntryCache.TryGetValue(cacheKey, out IEntry cached))
            {
                return cached;
            }

            // Navigation uses the confirmed reference, just like object-property Go to buttons.
            IEntry resolved = VoTrackAudioNavigation.FindAudioEntry(CurrentLoadedExport, node.Property, node.UPParent?.Property, isFemale, stream,
                ResolveVoTrackAudioImport);
            voTrackAudioEntryCache[cacheKey] = resolved;
            return resolved;
        }

        private RelayCommand GetVoTrackNavigationCommand(IEntry entry, bool newWindow)
        {
            var command = InterpreterEntryNavigation.GetCommand(NavigateToEntryCommand, OpenEntryInNewWindowCommand, newWindow);
            return entry != null && !ReferenceEquals(entry.FileRef, CurrentLoadedExport?.FileRef) && command?.CanExecute(entry) != true
                ? InterpreterEntryNavigation.GetCommand(null, null, true)
                : command;
        }

        private RelayCommand CreateVoTrackNavigationCommand(bool isFemale, bool stream) => new(
            parameter => NavigateToVoTrackAudio(parameter as UPropertyTreeViewEntry, isFemale, stream,
                Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)),
            parameter =>
            {
                return GetVoTrackAudioNavigationEntry(parameter as UPropertyTreeViewEntry, isFemale, stream) is { } entry
                       && GetVoTrackNavigationCommand(entry, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))?.CanExecute(entry) == true;
            });

        private void NavigateToVoTrackAudio(UPropertyTreeViewEntry node, bool isFemale, bool stream, bool openInNewWindow)
        {
            if (GetVoTrackAudioNavigationEntry(node, isFemale, stream) is { } entry
                && GetVoTrackNavigationCommand(entry, openInNewWindow) is { } command && command.CanExecute(entry))
            {
                command.Execute(entry);
            }
        }

        private bool CanAddArrayElement()
        {
            return SelectedItem != null && !SelectedItem.HasTooManyChildrenToDisplay
                && (ArrayPropertyIsSelected() || ArrayElementIsSelected());
        }

        private bool CanAddArrayElementRelativeToSelection()
        {
            return SelectedItem != null && !SelectedItem.HasTooManyChildrenToDisplay && ArrayElementIsSelected();
        }

        private void ClearArray()
        {
            if (SelectedItem?.Property != null && !SelectedItem.HasTooManyChildrenToDisplay)
            {
                var araryProperty = (ArrayPropertyBase)SelectedItem.Property;
                ForcedRescanOffset = (int)araryProperty.StartOffset;

                if (TryGetSynchronizedStructArrays(SelectedItem, araryProperty, out var syncedArrays))
                {
                    foreach (var syncedArray in syncedArrays)
                    {
                        syncedArray.Clear();
                    }
                }
                else
                {
                    araryProperty.Clear();
                }

                ResetPropertyFilterPreState();
                CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
            }
        }

        private bool CanClearArray() => SelectedItem?.Property is ArrayPropertyBase && !SelectedItem.HasTooManyChildrenToDisplay;

        private bool CanSyncMeshLodMaterialArrays()
        {
            if (CurrentLoadedExport?.ClassName != "SkeletalMesh"
                || SelectedItem?.Property is not ArrayPropertyBase arrayProperty
                || SelectedItem.HasTooManyChildrenToDisplay
                || SelectedItem.UPParent?.Property is not StructProperty { StructType: "SkeletalMeshLODInfo" })
            {
                return false;
            }

            return arrayProperty.Name.Name is "bEnableShadowCasting" or "TriangleSorting";
        }

        private void SyncMeshLodMaterialArrays()
        {
            if (!CanSyncMeshLodMaterialArrays()
                || SelectedItem?.Property is not ArrayPropertyBase arrayProperty)
            {
                return;
            }

            int materialCount = CurrentLoadedExport.GetBinaryData<SkeletalMesh>().Materials.Length;
            ForcedRescanOffset = (int)arrayProperty.StartOffset;

            switch (arrayProperty)
            {
                case ArrayProperty<BoolProperty> boolArray when boolArray.Name.Name == "bEnableShadowCasting":
                    boolArray.Clear();
                    for (int i = 0; i < materialCount; i++)
                    {
                        boolArray.Add(new BoolProperty(true));
                    }
                    break;
                case ArrayProperty<EnumProperty> enumArray when enumArray.Name.Name == "TriangleSorting":
                    enumArray.Clear();
                    for (int i = 0; i < materialCount; i++)
                    {
                        enumArray.Add(new EnumProperty(new NameReference("TRISORT_None"), new NameReference("TriangleSortOption"), Pcc.Game));
                    }
                    break;
                default:
                    return;
            }

            CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
        }

        private bool ArrayPropertyIsSelected() => SelectedItem?.Property is ArrayPropertyBase;

        private bool IsExportLoaded() => CurrentLoadedExport != null;
        private bool IsItemGUIDImmutable() => SelectedItem?.IsGuidProperty == true;
        private void GenerateNewGUID()
        {
            GenerateNewGUID(SelectedItem);
        }

        private void GenerateNewGUID(UPropertyTreeViewEntry node)
        {
            if (node?.Property is not StructProperty { IsImmutable: true, StructType: "Guid" } guidProperty)
            {
                return;
            }

            IntProperty[] guidParts =
            [
                guidProperty.GetProp<IntProperty>("A"),
                guidProperty.GetProp<IntProperty>("B"),
                guidProperty.GetProp<IntProperty>("C"),
                guidProperty.GetProp<IntProperty>("D")
            ];
            if (guidParts.Any(part => part is null))
            {
                return;
            }

            Guid newGuid = Guid.NewGuid();
            byte[] guidBytes = newGuid.ToByteArray();
            for (int i = 0; i < guidParts.Length; i++)
            {
                guidParts[i].Value = BitConverter.ToInt32(guidBytes, i * sizeof(int));
            }

            if (node.IsLightGuidReference)
            {
                RefreshLightGuidNode(node);
            }
            else
            {
                node.ParsedValue = newGuid.ToString();
            }
            foreach (UPropertyTreeViewEntry child in node.ChildrenProperties)
            {
                child.RefreshEditableValueFromProperty();
            }
            WriteCurrentLoadedProperties();
        }

        private void InlineGenerateGuidButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                ApplySelectedTreeItem(node);
                GenerateNewGUID(node);
                e.Handled = true;
            }
        }

        private void InlineAddLightGuidsButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry { Property: ArrayProperty<StructProperty> arrayProperty } arrayNode }
                || !InterpreterLightGuidHelper.IsLightGuidArrayProperty(arrayProperty)
                || CurrentLoadedExport is null
                || Pcc is null)
            {
                return;
            }

            ApplySelectedTreeItem(arrayNode);
            bool preferLightmapGuid = InterpreterLightGuidHelper.UsesLightmapGuid(arrayProperty.Name.Name);
            PackageLightGuidIndex lightIndex = PackageLightGuidIndex.Build(Pcc);
            IReadOnlyList<LightGuidEntry> selectableLights = lightIndex.GetSelectableLights(preferLightmapGuid);
            if (selectableLights.Count == 0)
            {
                string guidPropertyName = preferLightmapGuid ? "LightmapGuid/LightGuid" : "LightGuid";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"No light exports with a valid {guidPropertyName} were found in this package.",
                    $"Add Lights to {arrayProperty.Name.Name}",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                e.Handled = true;
                return;
            }

            HashSet<Guid> existingGuids = [];
            foreach (StructProperty existingStruct in arrayProperty)
            {
                if (InterpreterLightGuidHelper.TryReadGuid(existingStruct, out Guid existingGuid) && existingGuid != Guid.Empty)
                {
                    existingGuids.Add(existingGuid);
                }
            }

            var picker = new LightGuidPickerDialog(
                selectableLights,
                arrayProperty.Name.Name,
                preferLightmapGuid,
                allowMultipleSelection: true,
                owner: Window.GetWindow(this),
                existingGuids: existingGuids);
            if (picker.ShowDialog() == true && picker.SelectedLights.Count > 0)
            {
                AddLightGuidsToArray(arrayNode, picker.SelectedLights);
            }

            e.Handled = true;
        }

        private void InlineChooseLightGuidButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node }
                || !node.IsLightGuidReference
                || node.UPParent?.Property is not ArrayProperty<StructProperty> parentArray
                || CurrentLoadedExport is null
                || Pcc is null)
            {
                return;
            }

            ApplySelectedTreeItem(node);
            bool preferLightmapGuid = InterpreterLightGuidHelper.UsesLightmapGuid(parentArray.Name.Name);
            PackageLightGuidIndex lightIndex = PackageLightGuidIndex.Build(Pcc);
            IReadOnlyList<LightGuidEntry> selectableLights = lightIndex.GetSelectableLights(preferLightmapGuid);
            if (selectableLights.Count == 0)
            {
                string guidPropertyName = preferLightmapGuid ? "LightmapGuid/LightGuid" : "LightGuid";
                MessageBox.Show(
                    Window.GetWindow(this),
                    $"No light exports with a valid {guidPropertyName} were found in this package.",
                    $"Choose Light for {parentArray.Name.Name}",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                e.Handled = true;
                return;
            }

            HashSet<Guid> existingGuids = [];
            foreach (StructProperty existingStruct in parentArray)
            {
                if (!ReferenceEquals(existingStruct, node.Property)
                    && InterpreterLightGuidHelper.TryReadGuid(existingStruct, out Guid existingGuid)
                    && existingGuid != Guid.Empty)
                {
                    existingGuids.Add(existingGuid);
                }
            }

            var picker = new LightGuidPickerDialog(
                selectableLights,
                parentArray.Name.Name,
                preferLightmapGuid,
                allowMultipleSelection: false,
                owner: Window.GetWindow(this),
                existingGuids: existingGuids,
                currentLightUIndex: node.ResolvedLightExport?.UIndex);
            if (picker.ShowDialog() == true && picker.SelectedLight is { } chosen)
            {
                ApplyLightGuidToNode(node, chosen);
            }

            e.Handled = true;
        }

        internal bool AddLightGuidsToArray(UPropertyTreeViewEntry arrayNode, IReadOnlyList<LightGuidEntry> selectedLights)
        {
            if (arrayNode?.Property is not ArrayProperty<StructProperty> arrayProperty
                || !InterpreterLightGuidHelper.IsLightGuidArrayProperty(arrayProperty)
                || selectedLights is null
                || selectedLights.Count == 0
                || CurrentLoadedExport is null)
            {
                return false;
            }

            bool preferLightmapGuid = InterpreterLightGuidHelper.UsesLightmapGuid(arrayProperty.Name.Name);
            HashSet<Guid> existingGuids = [];
            foreach (StructProperty existingStruct in arrayProperty)
            {
                if (InterpreterLightGuidHelper.TryReadGuid(existingStruct, out Guid existingGuid) && existingGuid != Guid.Empty)
                {
                    existingGuids.Add(existingGuid);
                }
            }

            int addedCount = 0;
            foreach (LightGuidEntry light in selectedLights)
            {
                Guid guid = light?.GetEffectiveGuid(preferLightmapGuid) ?? Guid.Empty;
                if (guid == Guid.Empty || !existingGuids.Add(guid))
                {
                    continue;
                }

                arrayProperty.Add(CommonStructs.GuidProp(guid));
                addedCount++;
            }

            if (addedCount == 0)
            {
                return false;
            }

            ArrayElementJustAdded = true;
            PendingAddedArrayNodePath = GetNodePath(arrayNode);
            PendingAddedArrayElementIndex = arrayProperty.Count - 1;
            ResetPropertyFilterPreState();
            WriteCurrentLoadedPropertiesAndReload();
            return true;
        }

        internal bool ApplyLightGuidToNode(UPropertyTreeViewEntry node, LightGuidEntry selectedLight)
        {
            if (node?.Property is not StructProperty guidProperty
                || !node.IsLightGuidReference
                || node.UPParent?.Property is not ArrayProperty<StructProperty> parentArray
                || selectedLight is null
                || CurrentLoadedExport is null)
            {
                return false;
            }

            bool preferLightmapGuid = InterpreterLightGuidHelper.UsesLightmapGuid(parentArray.Name.Name);
            Guid newGuid = selectedLight.GetEffectiveGuid(preferLightmapGuid);
            if (newGuid == Guid.Empty || !InterpreterLightGuidHelper.WriteGuid(guidProperty, newGuid))
            {
                return false;
            }

            RefreshLightGuidNode(node);
            foreach (UPropertyTreeViewEntry child in node.ChildrenProperties)
            {
                child.RefreshEditableValueFromProperty();
            }

            WriteCurrentLoadedProperties(editedNode: node);
            CommandManager.InvalidateRequerySuggested();
            return true;
        }

        private void RefreshLightGuidNode(UPropertyTreeViewEntry node)
        {
            if (node?.Property is not StructProperty guidProperty
                || !node.IsLightGuidReference
                || node.UPParent?.Property is not ArrayProperty<StructProperty> parentArray
                || Pcc is null)
            {
                return;
            }

            bool preferLightmapGuid = InterpreterLightGuidHelper.UsesLightmapGuid(parentArray.Name.Name);
            Guid guid = InterpreterLightGuidHelper.TryReadGuid(guidProperty, out Guid parsedGuid) ? parsedGuid : Guid.Empty;
            PackageLightGuidIndex lightIndex = PackageLightGuidIndex.Build(Pcc);
            LightGuidDisplayInfo displayInfo = InterpreterLightGuidHelper.ResolveLightGuidDisplay(guid, lightIndex, preferLightmapGuid);
            node.EditableValue = displayInfo.LightDisplayText;
            node.ParsedValue = displayInfo.GuidDisplayText;
            node.ResolvedLightExport = displayInfo.PrimaryExport;
            node.LightGuidGoToToolTip = displayInfo.GoToToolTip;
        }

        private void InlineShiftInterpTrackMoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node }
                && node.ShowShiftInterpTrackMoveButton
                && CurrentLoadedExport is ExportEntry export
                && PackageEditorExperimentsM.CanShiftInterpTrackMove(export))
            {
                ApplySelectedTreeItem(node);
                if (PackageEditorExperimentsM.PromptAndShiftInterpTrackMove(export, Window.GetWindow(this))
                    && ReferenceEquals(CurrentLoadedExport, export))
                {
                    LoadExport(export);
                }
                e.Handled = true;
            }
        }

        private void InlineShiftInterpTrackPointFieldButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node }
                && node.ShowShiftInterpTrackPointFieldButton
                && CurrentLoadedExport is ExportEntry export
                && PackageEditorExperimentsM.CanShiftInterpTrackMove(export))
            {
                ApplySelectedTreeItem(node);
                string trackLabel = string.IsNullOrEmpty(node.ShiftInterpTrackPointFieldTrackName)
                    ? "Track"
                    : node.ShiftInterpTrackPointFieldTrackName;
                string propLabel = node.Property?.Name.Name ?? "Value";
                string dialogTitle = $"Shift {trackLabel} {propLabel}";

                ShiftInterpTrackDialog dialog = node.ShiftInterpTrackPointFieldKind switch
                {
                    InterpTrackPointShiftFieldKind.PositionVector => new ShiftInterpTrackDialog(
                        includeTimeOffset: false,
                        includeAnchorObjectMoves: false,
                        dialogTitle,
                        includePositionOffsets: true,
                        includeRotationOffsets: false),
                    InterpTrackPointShiftFieldKind.RotationVector => new ShiftInterpTrackDialog(
                        includeTimeOffset: false,
                        includeAnchorObjectMoves: false,
                        dialogTitle,
                        includePositionOffsets: false,
                        includeRotationOffsets: true),
                    InterpTrackPointShiftFieldKind.Time => new ShiftInterpTrackDialog(
                        includeTimeOffset: true,
                        includeAnchorObjectMoves: false,
                        dialogTitle,
                        includePositionOffsets: false,
                        includeRotationOffsets: false),
                    _ => null
                };

                if (dialog != null)
                {
                    dialog.Owner = Window.GetWindow(this);
                    if (dialog.ShowDialog() == true)
                    {
                        ApplyShiftToInterpTrackPointField(node, dialog.Parameters);
                    }
                }

                e.Handled = true;
            }
        }

        internal bool ApplyShiftToInterpTrackPointField(
            UPropertyTreeViewEntry node,
            ShiftInterpTrackParameters parameters,
            Func<InterpTrackTimestampOrderCheck, OutOfOrderTimestampShiftAction> outOfOrderResolver = null)
        {
            if (node is null || parameters is null || !node.ShowShiftInterpTrackPointFieldButton)
            {
                return false;
            }

            switch (node.ShiftInterpTrackPointFieldKind)
            {
                case InterpTrackPointShiftFieldKind.Time when node.Property is FloatProperty floatProp:
                    if (parameters.TimeOffset == 0f)
                    {
                        return false;
                    }

                    InterpTrackTimestampOrderCheck orderCheck = CheckInterpTrackPointTimestampOrder(node, floatProp, parameters.TimeOffset);
                    if (orderCheck.IsOutOfOrder)
                    {
                        OutOfOrderTimestampShiftAction action = (outOfOrderResolver ?? PromptForOutOfOrderTimestampShift)(orderCheck);
                        switch (action)
                        {
                            case OutOfOrderTimestampShiftAction.Cancel:
                                return false;
                            case OutOfOrderTimestampShiftAction.ShiftEntireTrackEquivalently:
                                if (CurrentLoadedExport is not ExportEntry export
                                    || !PackageEditorExperimentsM.CanShiftInterpTrackMove(export))
                                {
                                    return false;
                                }

                                PackageEditorExperimentsM.ShiftInterpTrackMove(export, new ShiftInterpTrackParameters
                                {
                                    TimeOffset = parameters.TimeOffset
                                });
                                if (ReferenceEquals(CurrentLoadedExport, export))
                                {
                                    LoadExport(export);
                                }
                                return true;
                            case OutOfOrderTimestampShiftAction.ProceedSingleKey:
                                break;
                            default:
                                return false;
                        }
                    }

                    floatProp.Value += parameters.TimeOffset;
                    node.RefreshEditableValueFromProperty();
                    WriteCurrentLoadedProperties(editedNode: node);
                    ApplySelectedTreeItem(node);
                    return true;

                case InterpTrackPointShiftFieldKind.PositionVector when node.Property is StructProperty vecProp:
                    return ApplyVectorShiftToPointField(node, vecProp, parameters.OffsetX, parameters.OffsetY, parameters.OffsetZ);

                case InterpTrackPointShiftFieldKind.RotationVector when node.Property is StructProperty rotVecProp:
                    return ApplyVectorShiftToPointField(node, rotVecProp, parameters.Roll, parameters.Pitch, parameters.Yaw);

                default:
                    return false;
            }
        }

        internal static InterpTrackTimestampOrderCheck CheckInterpTrackPointTimestampOrder(
            UPropertyTreeViewEntry node,
            FloatProperty floatProp,
            float timeOffset)
        {
            string trackName = string.IsNullOrEmpty(node?.ShiftInterpTrackPointFieldTrackName)
                ? "Track"
                : node.ShiftInterpTrackPointFieldTrackName;
            string propName = floatProp.Name.Name;
            float oldTime = floatProp.Value;
            float newTime = oldTime + timeOffset;

            if (node?.UPParent?.Property is not StructProperty pointStruct
                || node.UPParent.UPParent?.Property is not ArrayProperty<StructProperty> pointsArray)
            {
                return new InterpTrackTimestampOrderCheck(false, trackName, propName, -1, oldTime, newTime, null, null);
            }

            int pointIndex = pointsArray.IndexOf(pointStruct);
            if (pointIndex < 0)
            {
                pointIndex = node.UPParent.UPParent.ChildrenProperties.IndexOf(node.UPParent);
            }
            if (pointIndex < 0 || pointIndex >= pointsArray.Count)
            {
                return new InterpTrackTimestampOrderCheck(false, trackName, propName, -1, oldTime, newTime, null, null);
            }

            float? prevTime = pointIndex > 0
                ? pointsArray[pointIndex - 1].GetProp<FloatProperty>(propName)?.Value
                : null;
            float? nextTime = pointIndex + 1 < pointsArray.Count
                ? pointsArray[pointIndex + 1].GetProp<FloatProperty>(propName)?.Value
                : null;

            bool isOutOfOrder = (prevTime.HasValue && newTime < prevTime.Value)
                                || (nextTime.HasValue && newTime > nextTime.Value);
            return new InterpTrackTimestampOrderCheck(isOutOfOrder, trackName, propName, pointIndex, oldTime, newTime, prevTime, nextTime);
        }

        internal static string BuildOutOfOrderTimestampMessage(InterpTrackTimestampOrderCheck check)
        {
            bool beforePrev = check.PreviousKeyTime.HasValue && check.NewTime < check.PreviousKeyTime.Value;
            bool afterNext = check.NextKeyTime.HasValue && check.NewTime > check.NextKeyTime.Value;

            string violation = (beforePrev, afterNext) switch
            {
                (true, true) =>
                    $"moves it before Item {check.PointIndex - 1} ({check.PreviousKeyTime.Value:0.####}) and after Item {check.PointIndex + 1} ({check.NextKeyTime.Value:0.####})",
                (true, false) =>
                    $"moves it before the previous key (Item {check.PointIndex - 1} at {check.PreviousKeyTime.Value:0.####})",
                (false, true) =>
                    $"moves it after the next key (Item {check.PointIndex + 1} at {check.NextKeyTime.Value:0.####})",
                _ => "leaves the curve keys out of order"
            };

            return $"Shifting {check.TrackName} Item {check.PointIndex} {check.PropertyName} from {check.OldTime:0.####} to {check.NewTime:0.####} {violation}.";
        }

        private OutOfOrderTimestampShiftAction PromptForOutOfOrderTimestampShift(InterpTrackTimestampOrderCheck check)
        {
            float delta = check.NewTime - check.OldTime;
            string deltaText = delta.ToString("+0.####;-0.####;0", CultureInfo.InvariantCulture);

            ChoiceOption<OutOfOrderTimestampShiftAction>[] options =
            [
                new(
                    OutOfOrderTimestampShiftAction.ShiftEntireTrackEquivalently,
                    "Shift movement curve equivalently",
                    $"Apply the {deltaText} time offset to all PosTrack, EulerTrack, and LookupTrack keyframes on this InterpTrackMove to preserve key order.",
                    isDefault: true),
                new(
                    OutOfOrderTimestampShiftAction.ProceedSingleKey,
                    "Proceed with this key only",
                    $"Change only {check.TrackName} Item {check.PointIndex} {check.PropertyName} to {check.NewTime:0.####}, leaving keys out of order.")
            ];

            if (ChoiceDialog.TryShow(
                    this,
                    title: "Keyframe Out of Order",
                    message: BuildOutOfOrderTimestampMessage(check),
                    options: options,
                    out OutOfOrderTimestampShiftAction chosen,
                    heading: "Timestamp shift leaves movement curve out of order",
                    cancelText: "Cancel",
                    icon: MessageBoxImage.Warning))
            {
                return chosen;
            }

            return OutOfOrderTimestampShiftAction.Cancel;
        }

        private bool ApplyVectorShiftToPointField(UPropertyTreeViewEntry node, StructProperty vectorStruct, float deltaX, float deltaY, float deltaZ)
        {
            if (deltaX == 0f && deltaY == 0f && deltaZ == 0f)
            {
                return false;
            }

            var xProp = vectorStruct.GetProp<FloatProperty>("X");
            var yProp = vectorStruct.GetProp<FloatProperty>("Y");
            var zProp = vectorStruct.GetProp<FloatProperty>("Z");
            if (xProp == null && yProp == null && zProp == null)
            {
                return false;
            }

            if (xProp != null) xProp.Value += deltaX;
            if (yProp != null) yProp.Value += deltaY;
            if (zProp != null) zProp.Value += deltaZ;

            string parsedText = string.Join(", ", vectorStruct.Properties.Where(p => p is not NoneProperty).Select(p => p switch
            {
                FloatProperty fp => $"{p.Name}={fp.Value}",
                IntProperty ip => $"{p.Name}={ip.Value}",
                NameProperty np => $"{p.Name}={np.Value}",
                BoolProperty bp => $"{p.Name}={bp.Value}",
                _ => ""
            }));
            node.ParsedValue = $"({parsedText})";
            foreach (UPropertyTreeViewEntry child in node.ChildrenProperties)
            {
                child.RefreshEditableValueFromProperty();
            }

            WriteCurrentLoadedProperties(editedNode: node);
            ApplySelectedTreeItem(node);
            return true;
        }

        private bool ArrayElementIsSelected() => SelectedItem?.UPParent?.Property is ArrayPropertyBase;

        private bool CanMoveArrayElementUp() => ArrayElementIsSelected() && SelectedItem.UPParent.ChildrenProperties.IndexOf(SelectedItem) > 0;

        private bool CanMoveArrayElementDown()
        {
            var entries = SelectedItem?.UPParent?.ChildrenProperties;
            return entries != null && ArrayElementIsSelected() && entries.IndexOf(SelectedItem) < entries.Count - 1;
        }

        private bool CanMoveArrayElementToTop() => CanMoveArrayElementUp();

        private bool CanMoveArrayElementToBottom() => CanMoveArrayElementDown();

        private void MoveArrayElementDown() => MoveArrayElement(false);

        private void MoveArrayElementUp() => MoveArrayElement(true);

        private void MoveArrayElementToTop() => MoveArrayElementToIndex(0);

        private void MoveArrayElementToBottom()
        {
            if (SelectedItem?.UPParent?.Property is ArrayPropertyBase arrayProperty)
            {
                MoveArrayElementToIndex(arrayProperty.Count - 1);
            }
        }

        private void PopoutInterpreterForObj()
        {
            if (SelectedItem is UPropertyTreeViewEntry { Property: ObjectProperty op } && Pcc.IsUExport(op.Value))
            {
                ExportEntry export = Pcc.GetUExport(op.Value);
                var elhw = new ExportLoaderHostedWindow(new InterpreterExportLoader(), export)
                {
                    Title = $"{export.UIndex} {export.InstancedFullPath} - {Pcc.FilePath}"
                };
                elhw.Show();
            }
        }

        private bool ObjectPropertyExportIsSelected() => Pcc is not null && SelectedItem?.Property is ObjectProperty op && Pcc.IsUExport(op.Value);
        private bool ObjectPropertyImportIsSelected() => Pcc is not null && SelectedItem?.Property is ObjectProperty op && Pcc.IsImport(op.Value);

        private void SortParsedArrayAscending()
        {
            if (SelectedItem?.Property != null)
            {
                SortArrayPropertyParsed(SelectedItem.Property, true);
            }
        }

        private void SortValueArrayAscending()
        {
            if (SelectedItem?.Property != null)
            {
                SortArrayPropertyValue(SelectedItem.Property, true);
            }
        }

        private void SortValueArrayDescending()
        {
            if (SelectedItem?.Property != null)
            {
                SortArrayPropertyValue(SelectedItem.Property, false);
            }
        }

        private void SortParsedArrayDescending()
        {
            if (SelectedItem?.Property != null)
            {
                SortArrayPropertyParsed(SelectedItem.Property, false);
            }
        }

        private void SortArrayPropertyValue(Property property, bool ascending)
        {
            switch (property)
            {
                case ArrayProperty<ObjectProperty> aop:
                    aop.Values = ascending ? aop.OrderBy(x => x.Value).ToList() : aop.OrderByDescending(x => x.Value).ToList();
                    break;
                case ArrayProperty<IntProperty> aip:
                    aip.Values = ascending ? aip.OrderBy(x => x.Value).ToList() : aip.OrderByDescending(x => x.Value).ToList();
                    break;
                case ArrayProperty<FloatProperty> afp:
                    afp.Values = ascending ? afp.OrderBy(x => x.Value).ToList() : afp.OrderByDescending(x => x.Value).ToList();
                    break;
            }
            CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
        }

        private void SortArrayPropertyParsed(Property property, bool ascending)
        {
            switch (property)
            {
                case ArrayProperty<ObjectProperty> aop:

                    string FullPathKeySelector(ObjectProperty x) => Pcc.GetEntry(x.Value)?.InstancedFullPath ?? "";

                    aop.Values = ascending
                        ? aop.OrderBy(FullPathKeySelector).ToList()
                        : aop.OrderByDescending(FullPathKeySelector).ToList();
                    break;
                case ArrayProperty<NameProperty> anp:
                    anp.Values = (ascending ? anp.OrderBy(x => x.Value.Instanced) : anp.OrderByDescending(x => x.Value.Instanced)).ToList();
                    break;
            }
            CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
        }

        internal void SetHexboxSelectedOffset(int v)
        {
            if (Interpreter_Hexbox != null)
            {
                Interpreter_Hexbox.SelectionStart = v;
                Interpreter_Hexbox.SelectionLength = 1;
            }
        }

        internal bool SelectPropertyAtOffset(int offset, int? valueOffset = null, int? referencedUIndex = null)
        {
            var node = PropertyNodes.SelectMany(root => root.FlattenTree()).LastOrDefault(candidate =>
                candidate.Property is { } property && property.StartOffset == offset
                && (valueOffset is null || property.ValueOffset == valueOffset)
                && (referencedUIndex is null || property switch
                {
                    ObjectProperty objectProperty => objectProperty.Value == referencedUIndex,
                    DelegateProperty delegateProperty => delegateProperty.Value.ContainingObjectUIndex == referencedUIndex,
                    _ => false
                }));
            if (node is null)
            {
                return false;
            }

            node.ExpandParents();
            node.IsSelected = true;
            SelectedItem = node;
            SetHexboxSelectedOffset(node.Property.ValueOffset);
            return true;
        }

        private bool CanSortArrayPropByParsedValue()
        {
            return SelectedItem != null && !SelectedItem.HasTooManyChildrenToDisplay && (SelectedItem.Property is ArrayProperty<NameProperty> ||
                   SelectedItem.Property is ArrayProperty<ObjectProperty>);
        }

        private bool CanSortArrayPropByValue()
        {
            return SelectedItem != null && !SelectedItem.HasTooManyChildrenToDisplay &&
                   (SelectedItem.Property is ArrayProperty<ObjectProperty> ||
                    SelectedItem.Property is ArrayProperty<IntProperty> ||
                    SelectedItem.Property is ArrayProperty<FloatProperty>);
        }

        private void SortChildren()
        {
            if (SelectedItem == null)
            {
                return;
            }

            SelectedItem.ChildrenProperties.Sort(x => x.Property?.Name.Name ?? "");
            if (SelectedItem.Property is ArrayPropertyBase)
            {
                for (int i = 0; i < SelectedItem.ChildrenProperties.Count; i++)
                {
                    SelectedItem.ChildrenProperties[i].ArrayIndex = i;
                }
            }

            ResetPropertyFilterPreState();
        }

        private void ExpandChildren()
        {
            if (SelectedItem is UPropertyTreeViewEntry tvi)
            {
                SetChildrenExpandedStateRecursive(tvi, true);
            }
        }

        private static void SetChildrenExpandedStateRecursive(UPropertyTreeViewEntry root, bool IsExpanded)
        {
            root.IsExpanded = IsExpanded;
            foreach (UPropertyTreeViewEntry tvi in root.ChildrenProperties)
            {
                SetChildrenExpandedStateRecursive(tvi, IsExpanded);
            }
        }

        private bool CanExpandOrCollapseChildren() => SelectedItem is UPropertyTreeViewEntry tvi && tvi.ChildrenProperties.Count > 0;
        private bool CanSortChildren() => SelectedItem is UPropertyTreeViewEntry { HasTooManyChildrenToDisplay: false } tvi
                                          && tvi.ChildrenProperties.Count > 0
                                          && tvi.ChildrenProperties.All(c => c.Property != null);

        private void CollapseChildren()
        {
            if (SelectedItem != null)
            {
                SetChildrenExpandedStateRecursive(SelectedItem, false);
            }
        }

        private bool CanAddProperty()
        {
            if (CurrentLoadedExport == null || CurrentLoadedProperties == null)
            {
                return false;
            }
            if (CurrentLoadedExport.ClassName == "Class")
            {
                return false; //you can't add properties to class objects.
                              //we might want to see if the export has a NoneProperty - if it doesn't, adding properties won't work either.
                              //TODO
            }

            return true;
        }

        private bool CanIncrementHenchmenFloatProperties()
        {
            return CurrentLoadedProperties != null
                   && CurrentLoadedExport?.ClassName is "SFXSeqAct_GetHenchmenInSquad" or "SFXSeqAct_GetHenchmenInSquad_Override";
        }

        internal static bool TryParseFiniteFloat(string value, out float result)
        {
            bool parsed = float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out result)
                          || float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            return parsed && float.IsFinite(result);
        }

        private void IncrementHenchmenFloatProperties()
        {
            if (CurrentLoadedProperties == null || CurrentLoadedExport == null)
            {
                return;
            }

            string result = PromptDialog.Prompt(
                this,
                "Enter the amount to add to every float property:",
                "Increment Float Properties",
                "1",
                true,
                validator: value => TryParseFiniteFloat(value, out _)
                    ? (true, null)
                    : (false, "Enter a valid finite number."));

            if (result is null || !TryParseFiniteFloat(result, out float increment))
            {
                return;
            }

            foreach (FloatProperty floatProperty in CurrentLoadedProperties.OfType<FloatProperty>())
            {
                floatProperty.Value += increment;
            }

            WriteCurrentLoadedPropertiesAndReload();
        }

        private void AddProperty()
        {
            if (CurrentLoadedExport == null || CurrentLoadedProperties == null)
            {
                return;
            }

            var props = new List<PropNameStaticArrayIdxPair>();
            foreach (Property cProp in CurrentLoadedProperties)
            {
                //build a list we are going to the add dialog
                props.Add(new(cProp.Name, cProp.StaticArrayIndex));
            }

            AddPropertyDialog.ShowAddPropertyDialog(CurrentLoadedExport, props, Pcc.Game, AddSelectedProperty, Window.GetWindow(this));

            bool AddSelectedProperty(NameReference propName, int staticArrayIndex, PropertyInfo propInfo)
            {
                bool addedAnyProperty = TryAddRootProperty(propName, staticArrayIndex, propInfo);
                if (addedAnyProperty)
                {
                    props.Add(new(propName, staticArrayIndex));
                }

                if (staticArrayIndex == 0
                    && TryGetLinkedRootPropertyNames(propName, out List<NameReference> linkedPropertyNames))
                {
                    foreach (NameReference linkedPropertyName in linkedPropertyNames)
                    {
                        if (!RootPropertyExists(linkedPropertyName)
                            && GetRootPropertyInfo(linkedPropertyName) is PropertyInfo linkedPropInfo)
                        {
                            if (TryAddRootProperty(linkedPropertyName, 0, linkedPropInfo))
                            {
                                addedAnyProperty = true;
                                props.Add(new(linkedPropertyName, 0));
                            }
                        }
                    }
                }

                if (addedAnyProperty)
                {
                    ResetPropertyFilterPreState();
                    CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
                }

                return addedAnyProperty;
            }
        }

        private void RemoveProperty()
        {
            RemoveProperty(Interpreter_TreeView.SelectedItem as UPropertyTreeViewEntry);
        }

        private void RemoveProperty(UPropertyTreeViewEntry tvi)
        {
            if (CanRemoveProperty(tvi))
            {
                if (tvi.UPParent.UPParent == null)
                {
                    var propertiesToRemove = new List<Property> { tvi.Property };
                    if (tvi.Property.StaticArrayIndex == 0
                        && TryGetLinkedRootPropertyNames(tvi.Property.Name, out List<NameReference> linkedPropertyNames))
                    {
                        foreach (Property property in CurrentLoadedProperties)
                        {
                            if (property != tvi.Property
                                && property.StaticArrayIndex == 0
                                && linkedPropertyNames.Contains(property.Name)
                                && !propertiesToRemove.Contains(property))
                            {
                                propertiesToRemove.Add(property);
                            }
                        }
                    }

                    foreach (Property property in propertiesToRemove)
                    {
                        CurrentLoadedProperties.Remove(property);
                    }
                }
                else if (tvi.UPParent.Property is StructProperty sp) //inside struct
                {
                    sp.Properties.Remove(tvi.Property);
                }
                ResetPropertyFilterPreState();
                CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
            }
        }

        private void InlineRemovePropertyButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                ApplySelectedTreeItem(node);
                RemoveProperty(node);
            }
        }

        private bool RootPropertyExists(NameReference propertyName, int staticArrayIndex = 0)
        {
            foreach (Property property in CurrentLoadedProperties)
            {
                if (property.Name == propertyName && property.StaticArrayIndex == staticArrayIndex)
                {
                    return true;
                }
            }

            return false;
        }

        private PropertyInfo GetRootPropertyInfo(NameReference propertyName)
        {
            return GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, propertyName, CurrentLoadedExport.ClassName, containingExport: CurrentLoadedExport);
        }

        private bool TryAddRootProperty(NameReference propertyName, int staticArrayIndex, PropertyInfo propertyInfo)
        {
            if (RootPropertyExists(propertyName, staticArrayIndex))
            {
                return false;
            }

            Property newProperty = CreateProperty(propertyName, propertyInfo);
            if (newProperty == null)
            {
                return false;
            }

            newProperty.StaticArrayIndex = staticArrayIndex;
            CurrentLoadedProperties.Insert(Math.Max(0, CurrentLoadedProperties.Count - 1), newProperty);
            ForcedRescanOffset = CurrentLoadedProperties.Last().StartOffset;
            return true;
        }

        private Property CreateProperty(NameReference propertyName, PropertyInfo propertyInfo)
        {
            return propertyInfo.Type switch
            {
                PropertyType.IntProperty => new IntProperty(0, propertyName),
                PropertyType.BoolProperty => new BoolProperty(false, propertyName),
                PropertyType.FloatProperty => new FloatProperty(0.0f, propertyName),
                PropertyType.StringRefProperty => new StringRefProperty(propertyName),
                PropertyType.StrProperty => new StrProperty("", propertyName),
                PropertyType.ArrayProperty => new ArrayProperty<IntProperty>(propertyName),
                PropertyType.NameProperty => new NameProperty("None", propertyName),
                PropertyType.ByteProperty when propertyInfo.IsEnumProp() => new EnumProperty(propertyInfo.Reference, Pcc.Game, propertyName),
                PropertyType.ByteProperty => new ByteProperty(0, propertyName),
                PropertyType.BioMask4Property => new BioMask4Property(0, propertyName),
                PropertyType.ObjectProperty => new ObjectProperty(0, propertyName),
                PropertyType.DelegateProperty => new DelegateProperty("None", 0, propertyName),
                PropertyType.StructProperty => new StructProperty(propertyInfo.Reference,
                    GlobalUnrealObjectInfo.getDefaultStructValue(Pcc.Game, propertyInfo.Reference, true, CurrentLoadedExport.FileRef),
                    propertyName,
                    isImmutable: GlobalUnrealObjectInfo.IsImmutable(propertyInfo.Reference, Pcc.Game)),
                _ => null
            };
        }

        private bool TryGetLinkedRootPropertyNames(NameReference propertyName, out List<NameReference> linkedPropertyNames)
        {
            linkedPropertyNames = null;

            if (TryGetLinkedBioInterpTrackPropertyNames(propertyName, out linkedPropertyNames))
            {
                return true;
            }

            return TryGetLinkedInterpTrackMovePropertyNames(propertyName, out linkedPropertyNames);
        }

        private bool TryGetLinkedBioInterpTrackPropertyNames(NameReference propertyName, out List<NameReference> linkedPropertyNames)
        {
            linkedPropertyNames = null;

            string secondaryArrayName = GetBioInterpTrackSecondaryArrayName();
            if (secondaryArrayName == null)
            {
                return false;
            }

            if (propertyName.Name == "m_aTrackKeys")
            {
                linkedPropertyNames = [new NameReference(secondaryArrayName)];
                return true;
            }

            if (propertyName.Name == secondaryArrayName)
            {
                linkedPropertyNames = [new NameReference("m_aTrackKeys")];
                return true;
            }

            return false;
        }

        private bool TryGetLinkedInterpTrackMovePropertyNames(NameReference propertyName, out List<NameReference> linkedPropertyNames)
        {
            linkedPropertyNames = null;
            if (!string.Equals(CurrentLoadedExport?.ClassName, "InterpTrackMove", StringComparison.Ordinal))
            {
                return false;
            }

            if (propertyName.Name is not ("PosTrack" or "EulerTrack" or "LookupTrack"))
            {
                return false;
            }

            linkedPropertyNames =
            [
                new NameReference("PosTrack"),
                new NameReference("EulerTrack"),
                new NameReference("LookupTrack")
            ];
            linkedPropertyNames.RemoveAll(name => name == propertyName);
            return linkedPropertyNames.Count > 0;
        }

        private bool CanRemoveProperty()
        {
            return CanRemoveProperty(Interpreter_TreeView?.SelectedItem as UPropertyTreeViewEntry);
        }

        private static bool CanRemoveProperty(UPropertyTreeViewEntry tvi)
        {
            return tvi?.UPParent != null && tvi.Property is not null and not NoneProperty &&
                   (tvi.UPParent.UPParent == null //items with a single parent (root nodes)
                 || tvi.UPParent.Property is StructProperty { IsImmutable: false }); //properties that are part of a non-immutable StructProperty
        }

        private void AddPropertiesToStruct()
        {
            if (Interpreter_TreeView.SelectedItem is UPropertyTreeViewEntry { Property: StructProperty sp })
            {
                PropertyCollection defaultProps = GlobalUnrealObjectInfo.getDefaultStructValue(Pcc.Game, sp.StructType, true, CurrentLoadedExport.FileRef);
                foreach (Property prop in sp.Properties)
                {
                    defaultProps.AddOrReplaceProp(prop);
                }

                sp.Properties = defaultProps;
                CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
            }
        }

        private bool CanAddPropertiesToStruct()
        {
            if (Interpreter_TreeView?.SelectedItem is UPropertyTreeViewEntry { Property: StructProperty { IsImmutable: false } sp } tvi)
            {
                ClassInfo structInfo = GlobalUnrealObjectInfo.GetClassOrStructInfo(Pcc.Game, sp.StructType);
                var allProps = new List<PropNameStaticArrayIdxPair>();
                while (structInfo != null)
                {
                    foreach ((NameReference propName, PropertyInfo propInfo) in structInfo.properties)
                    {
                        if (propInfo.IsStaticArray())
                        {
                            for (int i = 0; i < propInfo.StaticArrayLength; i++)
                            {
                                allProps.Add(new PropNameStaticArrayIdxPair(propName, i));
                            }
                        }
                        else
                        {
                            allProps.Add(new PropNameStaticArrayIdxPair(propName, 0));
                        }
                    }
                    structInfo = GlobalUnrealObjectInfo.GetClassOrStructInfo(Pcc.Game, structInfo.baseClass);
                }
                HashSet<PropNameStaticArrayIdxPair> existingPropNames = tvi.ChildrenProperties.Select(t => new PropNameStaticArrayIdxPair(t.Property.Name, t.Property.StaticArrayIndex)).ToHashSet();
                if (!allProps.All(existingPropNames.Contains))
                {
                    return true;
                }
            }
            return false;
        }

        #endregion

        private void SetHexboxByteProvider(ReadOptimizedByteProvider provider)
        {
            if (Interpreter_Hexbox == null)
            {
                return;
            }

            if (Interpreter_Hexbox.ByteProvider != null)
            {
                Interpreter_Hexbox.ByteProvider.Changed -= Interpreter_Hexbox_BytesChanged;
            }

            Interpreter_Hexbox.ByteProvider = provider;

            if (provider != null)
            {
                provider.Changed += Interpreter_Hexbox_BytesChanged;
            }
        }

        private IReadOnlyList<IndexedName> GetOrCreateSharedNameChoices(IMEPackage package)
        {
            if (ParentNameList != null)
            {
                return ParentNameList;
            }

            if (package?.Names == null)
            {
                return null;
            }

            return _cachedScanNameChoices ??= package.Names.Select((nr, i) => new IndexedName(i, nr)).ToList();
        }

        /// <summary>
        /// Unloads the loaded export, if any
        /// </summary>
        public override void UnloadExport()
        {
            ClosePropertyInfoPopup();
            ClearVoTrackAudio();
            ClearTextureSidePane();
            pendingPropertyDataReload?.Abort();
            pendingPropertyDataReload = null;
            CancelPendingPropertyTreeRestores();
            _scanGeneration++;
            CurrentLoadedExport = null;
            CurrentLoadedProperties = null;
            OverrideLoadedProperties = null;
            _cachedScanNameChoices = null;
            _editorSelectedNode = null;
            _hasPendingColorPickerChange = false;
            CurrentObjectPropertyChoices = [];
            ExpandedNodePaths.Clear();
            SelectedNodePath = null;
            RescanSelectionOffset = 0;
            ForcedRescanOffset = 0;
            ArrayElementJustAdded = false;
            PendingAddedArrayNodePath = null;
            PendingAddedArrayElementIndex = -1;
            SelectedItem = null;
            TreeSelectedItem = null;
            Value_ComboBox.ItemsSource = null;
            EditorSetElements.ForEach(x => x.Visibility = Visibility.Collapsed);
            Set_Button.Visibility = Visibility.Collapsed;
            //EditorSet_Separator.Visibility = Visibility.Collapsed;
            isLoadingNewData = true;
            ((ReadOptimizedByteProvider)Interpreter_Hexbox?.ByteProvider)?.Clear();
            Interpreter_Hexbox?.Refresh();
            isLoadingNewData = false;
            HasUnsavedChanges = false;
            PropertyNodes.Clear();
            ClearPropertyFilterForUnload();
            ClearQuickMetadataFields();
        }

        /// <summary>
        /// Load a new export for display and editing in this control
        /// </summary>
        /// <param name="export"></param>
        public override void LoadExport(ExportEntry export)
        {
            LoadExportInternal(export, null);
        }

        public void LoadExport(ExportEntry export, PropertyCollection overrideProperties)
        {
            LoadExportInternal(export, overrideProperties);
        }

        private void LoadExportInternal(ExportEntry export, PropertyCollection overrideProperties)
        {
            ClearVoTrackAudio();
            pendingPropertyDataReload?.Abort();
            pendingPropertyDataReload = null;
            CancelPendingPropertyTreeRestores();
            stageSpecificCameraNamesResolved = false;
            stageSpecificCameraNamesResolutionAttempted = false;
            stageSpecificCameraNames = [];
            stageSpecificCameraNamesResolutionMessage = null;
            _hasPendingColorPickerChange = false;
            EditorSetElements.ForEach(x => x.Visibility = Visibility.Collapsed);
            Set_Button.Visibility = Visibility.Collapsed;
            //EditorSet_Separator.Visibility = Visibility.Collapsed;
            HasUnsavedChanges = false;
            Interpreter_Hexbox.UnhighlightAll();
            bool isSameExportReload = CurrentLoadedExport != null && export.FileRef == Pcc && export.UIndex == CurrentLoadedExport.UIndex;
            if (!isSameExportReload)
            {
                ClearTextureSidePane();
                ResetPropertyFilterPreState();
                SelectedNodePath = null;
                RescanSelectionOffset = 0;
                ForcedRescanOffset = 0;
                ArrayElementJustAdded = false;
                PendingAddedArrayNodePath = null;
                PendingAddedArrayElementIndex = -1;
            }
            Point? propertyTreeScrollOffset = isSameExportReload ? CapturePropertyTreeScrollOffset() : null;
            ExpandedNodePaths = isSameExportReload
                ? (_hasPreFilterExpandedState ? new HashSet<string>(_preFilterExpandedNodePaths) : CaptureExpandedNodePaths())
                : [];
            if (isSameExportReload)
            {
                SelectedNodePath ??= CaptureSelectedNodePath();
                if (SelectedItem is { Property: not null } tvi)
                {
                    RescanSelectionOffset = tvi.Property.StartOffset;
                }
            }
            if (ForcedRescanOffset != 0)
            {
                RescanSelectionOffset = ForcedRescanOffset;
                ForcedRescanOffset = 0;
            }
            //Debug.WriteLine("Selection offset: " + RescanSelectionOffset);
            CurrentLoadedExport = export;
            OverrideLoadedProperties = overrideProperties;
            isLoadingNewData = true;
            SetHexboxByteProvider(export.GetByteProvider());
            hb1_SelectionChanged(null, null); //refresh bottom text
            Interpreter_Hexbox.Select(0, 1);
            Interpreter_Hexbox.ScrollByteIntoView();
            isLoadingNewData = false;
            StartScan();
            RefreshQuickMetadataFields();
            RestorePropertyTreeScrollOffset(propertyTreeScrollOffset, export);
        }

        /// <summary>
        /// Call this when reloading the entire tree.
        /// </summary>
        private void StartScan()
        {
            _suppressTextureSidePaneUpdate = true;
            try
            {
                StartScanCore();
            }
            finally
            {
                _suppressTextureSidePaneUpdate = false;
                UpdateTextureSidePane(SelectedItem);
            }
        }

        private void StartScanCore()
        {
            long scanGeneration = ++_scanGeneration;
            ClearVoTrackAudioEntryCache();
            PropertyNodes.Clear();
            CurrentLoadedProperties = null;
            _cachedScanNameChoices = null;
            _editorSelectedNode = null;
            SelectedItem = null;
            TreeSelectedItem = null;

            if (CurrentLoadedExport.ClassName == "Class")
            {
                var topLevelTree = new UPropertyTreeViewEntry
                {
                    DisplayName = GetExportHeaderDisplayName(CurrentLoadedExport, useFullPath: false),
                    IsExpanded = true
                };

                topLevelTree.ChildrenProperties.Add(new UPropertyTreeViewEntry
                {
                    DisplayName = $"Class objects do not have properties.\nDefault properties for this class are located in the Default__{CurrentLoadedExport.ObjectName} object.",
                    UPParent = topLevelTree,
                    AdvancedModeText = "" //blank the bottom line
                });

                PropertyNodes.Add(topLevelTree);
                ApplyPropertyFilter();
            }
            else
            {
                var topLevelTree = new UPropertyTreeViewEntry
                {
                    DisplayName = GetExportHeaderDisplayName(CurrentLoadedExport, useFullPath: true),
                    IsExpanded = true
                };

                PropertyNodes.Add(topLevelTree);

                try
                {
                    CurrentLoadedProperties = (OverrideLoadedProperties ?? CurrentLoadedExport.GetProperties(includeNoneProperties: true)).DeepClone();
                    OwnerFriendlyNameDisplayContext ownerDisplayContext = CreateOwnerFriendlyNameDisplayContext(
                        CurrentLoadedExport,
                        CurrentLoadedProperties,
                        UseAssetDatabaseOwnerFriendlyNames,
                        GetOrCreateSharedNameChoices(CurrentLoadedExport.FileRef));
                    foreach (Property prop in CurrentLoadedProperties)
                    {
                        GenerateUPropertyTreeForPropertyCore(prop, topLevelTree, CurrentLoadedExport, UseAssetDatabaseOwnerFriendlyNames, "", OnUPropertyTreeViewEntry_PropertyChanged, OnUPropertyTreeViewEntry_PropertyUpdated, ownerDisplayContext);
                    }
                    QueueAsyncOwnerFriendlyNameUpdates(CurrentLoadedExport, ownerDisplayContext, scanGeneration);
                    ApplyBioEvtSysTrackPropActionChoices(topLevelTree);
                    ApplyGestureAnimationPickerButtons(topLevelTree);
                    ApplySwitchCameraStageBoneChoices(topLevelTree);
                    ApplyMeshBoneNameChoices(topLevelTree);
                    ApplyInterpTrackMoveShiftButton(topLevelTree);
                    MergeLinkedTrackRows(topLevelTree);
                    RestoreExpandedNodePaths(topLevelTree);
                }
                catch (Exception ex)
                {
                    CurrentLoadedProperties = null;
                    var errorNode = new UPropertyTreeViewEntry
                    {
                        DisplayName = $"PARSE ERROR: {ex.Message}"
                    };
                    topLevelTree.ChildrenProperties.Add(errorNode);
                }

                ApplyPropertyFilter();

                bool hasPendingAddedArrayElement = PendingAddedArrayNodePath != null;
                if (hasPendingAddedArrayElement || SelectedNodePath != null || RescanSelectionOffset != 0)
                {
                    try
                    {
                        UPropertyTreeViewEntry itemToSelect = null;
                        if (PendingAddedArrayNodePath != null)
                        {
                            var arrayNode = FindNodeByPath(topLevelTree, PendingAddedArrayNodePath);
                            if (arrayNode != null
                                && PendingAddedArrayElementIndex >= 0
                                && PendingAddedArrayElementIndex < arrayNode.ChildrenProperties.Count)
                            {
                                itemToSelect = arrayNode.ChildrenProperties[PendingAddedArrayElementIndex];
                            }
                        }

                        itemToSelect ??= FindNodeByPath(topLevelTree, SelectedNodePath)
                            ?? topLevelTree.FlattenTree().LastOrDefault(x => x.Property != null && x.Property.StartOffset == RescanSelectionOffset);
                        if (itemToSelect != null)
                        {
                            UPropertyTreeViewEntry cachedSelectedItem = itemToSelect;
                            if (ArrayElementJustAdded && PendingAddedArrayNodePath == null)
                            {
                                //Ensure we are at array level so we can choose the last item
                                if (itemToSelect.Property is not ArrayPropertyBase)
                                {
                                    itemToSelect = itemToSelect.UPParent;
                                }

                                if (itemToSelect?.ChildrenProperties.LastOrDefault() is UPropertyTreeViewEntry u)
                                {
                                    if (HasPropertyFilterText)
                                    {
                                        RevealNodeUnderActiveFilter(u);
                                    }

                                    if (IsEffectivelyVisible(u))
                                    {
                                        RestoreSelectedTreeItem(u);
                                    }
                                    return;
                                }
                            }

                            if (hasPendingAddedArrayElement && HasPropertyFilterText)
                            {
                                RevealNodeUnderActiveFilter(cachedSelectedItem);
                            }

                            if (IsEffectivelyVisible(cachedSelectedItem))
                            {
                                RestoreSelectedTreeItem(cachedSelectedItem);
                            }
                        }
                    }
                    finally
                    {
                        RescanSelectionOffset = 0;
                        ArrayElementJustAdded = false;
                        SelectedNodePath = null;
                        PendingAddedArrayNodePath = null;
                        PendingAddedArrayElementIndex = -1;
                    }
                }
                else
                {
                    ArrayElementJustAdded = false;
                }
            }
        }

        private static string GetExportHeaderDisplayName(ExportEntry export, bool useFullPath)
        {
            string objectName = useFullPath ? export.InstancedFullPath : export.ObjectName.Instanced;
            string displayName = $"Export {export.UIndex}: {objectName} ({export.ClassName})";
            if (StaticMeshCollisionHelper.GetCollisionSubtitle(export) is { } ownCollision)
            {
                displayName += $"\n{ownCollision}";
            }
            else if (StaticMeshDisplayNameResolver.ResolveStaticMeshEntry(export) is { } staticMesh)
            {
                string collision = staticMesh is ExportEntry staticMeshExport
                    ? StaticMeshCollisionHelper.GetCollisionSubtitle(staticMeshExport)
                    : null;
                displayName += collision is not null
                    ? $"\n{staticMesh.ObjectName.Instanced} ({collision})"
                    : $"\n{staticMesh.ObjectName.Instanced}";
            }

            return displayName;
        }

        private void ApplyBioEvtSysTrackPropActionChoices(UPropertyTreeViewEntry topLevelTree)
        {
            if (!CurrentLoadedExport.IsA("BioEvtSysTrackProp"))
            {
                return;
            }

            foreach (UPropertyTreeViewEntry propKeyNode in topLevelTree.FlattenTree().Where(node =>
                         node.Property is StructProperty
                         && node.UPParent?.Property is ArrayPropertyBase { Name.Name: "m_aPropKeys" }))
            {
                UPropertyTreeViewEntry propNode = propKeyNode.ChildrenProperties
                    .FirstOrDefault(node => node.Property is NameProperty { Name.Name: "nmProp" });
                UPropertyTreeViewEntry actionNode = propKeyNode.ChildrenProperties
                    .FirstOrDefault(node => node.Property is NameProperty { Name.Name: "nmAction" });
                if (propNode is null || actionNode is null)
                {
                    continue;
                }

                propNode.ShowPropActionPicker = true;
                actionNode.ShowPropActionPicker = true;
                if (propKeyNode.ChildrenProperties.FirstOrDefault(node =>
                        node.Property is ObjectProperty { Name.Name: "pActionClientEffect" }) is { } clientEffectNode)
                {
                    clientEffectNode.ShowClientEffectPicker = true;
                }
            }
        }

        private void ApplySwitchCameraStageBoneChoices(UPropertyTreeViewEntry topLevelTree)
        {
            if (CurrentLoadedExport?.IsA("BioEvtSysTrackSwitchCamera") != true)
            {
                return;
            }

            List<UPropertyTreeViewEntry> cameraNameNodes = topLevelTree.FlattenTree()
                .Where(node => node.Property is NameProperty { Name.Name: "nmStageSpecificCam" })
                .ToList();
            if (cameraNameNodes.Count == 0)
            {
                return;
            }

            IReadOnlyList<NameReference> stageBoneNames = GetStageSpecificCameraNames(
                (NameProperty)cameraNameNodes[0].Property);
            string toolTip = stageSpecificCameraNamesResolved
                ? "Camera-list bones resolved from the BioStage in the matching non-localized PCC."
                : stageSpecificCameraNamesResolutionMessage ?? "The matching BioStage bones could not be resolved.";

            foreach (UPropertyTreeViewEntry cameraNameNode in cameraNameNodes)
            {
                cameraNameNode.InlineStageBoneNameChoices = stageBoneNames;
                cameraNameNode.InlineStageBoneNameToolTip = toolTip;
            }
        }

        internal static void ApplyMeshBoneNameChoices(UPropertyTreeViewEntry topLevelTree, ExportEntry loadedExport = null)
        {
            if (topLevelTree is null)
            {
                return;
            }

            List<UPropertyTreeViewEntry> boneNameNodes = topLevelTree.FlattenTree()
                .Where(SkeletalMeshBoneHelper.IsMeshBoneNameProperty)
                .ToList();
            if (boneNameNodes.Count == 0)
            {
                return;
            }

            ExportEntry targetExport = loadedExport ?? boneNameNodes[0].AttachedExport;
            ExportEntry ownerMesh = SkeletalMeshBoneHelper.TryFindOwningSkeletalMesh(targetExport);
            IReadOnlyList<NameReference> boneNames = SkeletalMeshBoneHelper.GetBoneNames(ownerMesh);
            if (boneNames.Count == 0)
            {
                return;
            }

            string toolTip = $"Bones on {ownerMesh.ObjectName.Instanced} ({boneNames.Count} bones).";
            foreach (UPropertyTreeViewEntry boneNode in boneNameNodes)
            {
                boneNode.InlineMeshBoneNameChoices = boneNames;
                boneNode.InlineMeshBoneNameToolTip = toolTip;
            }
        }

        private void ApplyMeshBoneNameChoices(UPropertyTreeViewEntry topLevelTree) =>
            ApplyMeshBoneNameChoices(topLevelTree, CurrentLoadedExport);

        private async Task<IReadOnlyList<PropActionPickerDialog.PropActionChoice>> GetBioEvtSysTrackPropChoicesAsync()
        {
            IMEPackage pcc = Pcc;
            if (pcc is null)
            {
                return [];
            }

            MEGame game = pcc.Game;
            Task<IReadOnlyList<PropActionPickerDialog.PropActionChoice>> catalogTask = PropActionCatalogTasks.GetOrAdd(
                game,
                static requestedGame => LoadAssetDatabasePropActionChoicesAsync(requestedGame));
            IReadOnlyList<PropActionPickerDialog.PropActionChoice> installedChoices;
            try
            {
                installedChoices = await catalogTask;
            }
            catch
            {
                PropActionCatalogTasks.TryRemove(new KeyValuePair<MEGame, Task<IReadOnlyList<PropActionPickerDialog.PropActionChoice>>>(game, catalogTask));
                throw;
            }

            if (installedChoices.Count == 0)
            {
                PropActionCatalogTasks.TryRemove(new KeyValuePair<MEGame, Task<IReadOnlyList<PropActionPickerDialog.PropActionChoice>>>(game, catalogTask));
            }

            if (!ReferenceEquals(Pcc, pcc))
            {
                return [];
            }

            var choices = installedChoices.ToList();

            foreach (ExportEntry export in pcc.Exports.Where(export => export.IsA("BioEvtSysTrackProp")))
            {
                if (export.GetProperty<ArrayProperty<StructProperty>>("m_aPropKeys") is not { } propKeys)
                {
                    continue;
                }

                for (int keyIndex = 0; keyIndex < propKeys.Count; keyIndex++)
                {
                    StructProperty propKey = propKeys[keyIndex];
                    NameProperty prop = propKey.Properties.GetProp<NameProperty>("nmProp");
                    NameProperty action = propKey.Properties.GetProp<NameProperty>("nmAction");
                    ObjectProperty weaponClass = propKey.Properties.GetProp<ObjectProperty>("pWeaponClass");
                    ObjectProperty clientEffect = propKey.Properties.GetProp<ObjectProperty>("pActionClientEffect");
                    if (prop is null || action is null || prop.Value == NameReference.None || action.Value == NameReference.None)
                    {
                        continue;
                    }

                    choices.Add(new PropActionPickerDialog.PropActionChoice(
                        prop.Value.Name,
                        action.Value.Name,
                        SourcePackagePath: pcc.FilePath,
                        SourceTrackUIndex: export.UIndex,
                        SourceKeyIndex: keyIndex,
                        SourceWeaponUIndex: weaponClass?.Value ?? 0,
                        SourceClientEffectUIndex: clientEffect?.Value ?? 0,
                        SourceClientEffectPackagePath: pcc.FilePath,
                        ClientEffectPath: pcc.GetEntry(clientEffect?.Value ?? 0)?.InstancedFullPath,
                        HasEffects: propKey.Properties.Any(property =>
                            property is ObjectProperty && property.Name.Name.Contains("Effect", StringComparison.OrdinalIgnoreCase))));
                }
            }

            return choices
                .OrderBy(choice => choice.Prop, StringComparer.OrdinalIgnoreCase)
                .ThenBy(choice => choice.Action, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static async Task<IReadOnlyList<PropActionPickerDialog.PropActionChoice>> LoadAssetDatabasePropActionChoicesAsync(MEGame game)
        {
            string databasePath = AssetDatabaseWindow.GetDBPath(game);
            if (!File.Exists(databasePath))
            {
                return [];
            }

            var database = new AssetDB();
            await AssetDatabaseWindow.LoadDatabase(databasePath, game, database, CancellationToken.None);
            if (database.DatabaseVersion != AssetDatabaseWindow.dbCurrentBuild || database.PropActions.Count == 0)
            {
                return [];
            }

            Dictionary<int, string> pathIndex = await AssetDatabaseFilePathResolver.BuildIndexAsync(database, game, CancellationToken.None);

            return await Task.Run<IReadOnlyList<PropActionPickerDialog.PropActionChoice>>(() =>
            {
                string ResolvePath(int fileKey) => pathIndex.TryGetValue(fileKey, out string path) ? path : null;

                var weaponsByProp = database.PropActions
                    .Where(record => record.SourceWeaponUIndex != 0 && record.ActionName == NameReference.None.Name)
                    .GroupBy(record => record.PropName, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

                var choices = database.PropActions
                    .Where(record => record.ActionName != NameReference.None.Name)
                    .Select(record =>
                    {
                        weaponsByProp.TryGetValue(record.PropName, out PropActionRecord weaponRecord);
                        int weaponUIndex = record.SourceWeaponUIndex != 0 ? record.SourceWeaponUIndex : weaponRecord?.SourceWeaponUIndex ?? 0;
                        int weaponFileKey = record.SourceWeaponUIndex != 0 ? record.SourceFileKey : weaponRecord?.SourceFileKey ?? -1;
                        return new PropActionPickerDialog.PropActionChoice(
                            record.PropName,
                            record.ActionName,
                            SourcePackagePath: record.SourceTrackUIndex != 0 ? ResolvePath(record.SourceFileKey) : null,
                            SourceTrackUIndex: record.SourceTrackUIndex,
                            SourceKeyIndex: record.SourceKeyIndex,
                            SourceWeaponUIndex: weaponUIndex,
                            SourceWeaponPackagePath: weaponFileKey >= 0 ? ResolvePath(weaponFileKey) : null,
                            SourceClientEffectUIndex: record.SourceClientEffectUIndex,
                            SourceClientEffectPackagePath: record.SourceClientEffectUIndex != 0 ? ResolvePath(record.SourceFileKey) : null,
                            ClientEffectPath: record.ClientEffectPath,
                            HasEffects: record.HasEffects);
                    })
                    .ToList();

                var propsWithActions = new HashSet<string>(choices.Select(choice => choice.Prop), StringComparer.OrdinalIgnoreCase);
                foreach (PropActionRecord weaponRecord in weaponsByProp.Values)
                {
                    if (propsWithActions.Add(weaponRecord.PropName))
                    {
                        choices.Add(new PropActionPickerDialog.PropActionChoice(
                            weaponRecord.PropName,
                            NameReference.None.Name,
                            SourceWeaponUIndex: weaponRecord.SourceWeaponUIndex,
                            SourceWeaponPackagePath: ResolvePath(weaponRecord.SourceFileKey)));
                    }
                }

                return choices;
            });
        }

        private static void AddPropTrackChoices(
            IMEPackage package,
            string packagePath,
            List<PropActionPickerDialog.PropActionChoice> choices)
        {
            foreach (ExportEntry export in package.Exports.Where(export => export.ClassName == "BioEvtSysTrackProp" && export.IsDataLoaded()))
            {
                if (export.GetProperty<ArrayProperty<StructProperty>>("m_aPropKeys") is not { } propKeys)
                {
                    continue;
                }

                for (int keyIndex = 0; keyIndex < propKeys.Count; keyIndex++)
                {
                    StructProperty propKey = propKeys[keyIndex];
                    NameProperty prop = propKey.Properties.GetProp<NameProperty>("nmProp");
                    NameProperty action = propKey.Properties.GetProp<NameProperty>("nmAction");
                    ObjectProperty weaponClass = propKey.Properties.GetProp<ObjectProperty>("pWeaponClass");
                    ObjectProperty clientEffect = propKey.Properties.GetProp<ObjectProperty>("pActionClientEffect");
                    if (prop is null || action is null || prop.Value == NameReference.None || action.Value == NameReference.None)
                    {
                        continue;
                    }

                    choices.Add(new PropActionPickerDialog.PropActionChoice(
                        prop.Value.Name,
                        action.Value.Name,
                        SourcePackagePath: packagePath,
                        SourceTrackUIndex: export.UIndex,
                        SourceKeyIndex: keyIndex,
                        SourceWeaponUIndex: weaponClass?.Value ?? 0,
                        SourceClientEffectUIndex: clientEffect?.Value ?? 0,
                        SourceClientEffectPackagePath: packagePath,
                        ClientEffectPath: package.GetEntry(clientEffect?.Value ?? 0)?.InstancedFullPath,
                        HasEffects: propKey.Properties.Any(property =>
                            property is ObjectProperty && property.Name.Name.Contains("Effect", StringComparison.OrdinalIgnoreCase))));
                }
            }
        }

        private HashSet<string> CaptureExpandedNodePaths()
        {
            var expandedPaths = new HashSet<string>();
            foreach (UPropertyTreeViewEntry root in PropertyNodes)
            {
                CaptureExpandedNodePathsRecursive(root, string.Empty, expandedPaths);
            }

            return expandedPaths;
        }

        private static void CaptureExpandedNodePathsRecursive(UPropertyTreeViewEntry node, string nodePath, HashSet<string> expandedPaths)
        {
            if (node.IsExpanded)
            {
                expandedPaths.Add(nodePath);
            }

            int childCount = node.ChildrenProperties.Count;
            for (int i = 0; i < childCount; i++)
            {
                string childPath = nodePath.Length == 0 ? i.ToString() : $"{nodePath}.{i}";
                CaptureExpandedNodePathsRecursive(node.ChildrenProperties[i], childPath, expandedPaths);
            }
        }

        private string CaptureSelectedNodePath()
        {
            return TreeSelectedItem is { } selectedItem ? GetNodePath(selectedItem) : null;
        }

        private Point? CapturePropertyTreeScrollOffset()
        {
            return FindVisualChild<ScrollViewer>(Interpreter_TreeView) is { } scrollViewer
                ? new Point(scrollViewer.HorizontalOffset, scrollViewer.VerticalOffset)
                : null;
        }

        private void RestorePropertyTreeScrollOffset(Point? scrollOffset, ExportEntry export)
        {
            if (scrollOffset is not { } offset)
            {
                return;
            }

            long inputVersion = propertyTreeInputVersion;
            pendingPropertyTreeScrollRestore = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)(() =>
            {
                pendingPropertyTreeScrollRestore = null;
                if (propertyTreeInputVersion != inputVersion
                    || CurrentLoadedExport?.FileRef != export.FileRef
                    || CurrentLoadedExport.UIndex != export.UIndex)
                {
                    return;
                }

                if (FindVisualChild<ScrollViewer>(Interpreter_TreeView) is { } scrollViewer)
                {
                    scrollViewer.ScrollToHorizontalOffset(offset.X);
                    scrollViewer.ScrollToVerticalOffset(offset.Y);
                }
            }));
        }

        private void RestoreExpandedNodePaths(UPropertyTreeViewEntry root)
        {
            if (ExpandedNodePaths.Count == 0)
                return;

            foreach (string path in ExpandedNodePaths)
            {
                if (string.IsNullOrEmpty(path))
                {
                    root.IsExpanded = true;
                    continue;
                }

                if (FindNodeByPath(root, path) is { } node)
                {
                    node.IsExpanded = true;
                }
            }
        }

        private void RestoreSelectedTreeItem(UPropertyTreeViewEntry item)
        {
            if (item == null)
            {
                return;
            }

            item.ExpandParents();
            item.IsExpanded |= ExpandedNodePaths.Contains(GetNodePath(item));
            TreeSelectedItem = null;
            TreeSelectedItem = item;
            SelectedItem = item;
            item.IsSelected = true;

            long inputVersion = propertyTreeInputVersion;
            ExportEntry export = CurrentLoadedExport;
            pendingPropertyTreeSelectionRestore = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)(() =>
            {
                pendingPropertyTreeSelectionRestore = null;
                if (propertyTreeInputVersion != inputVersion
                    || CurrentLoadedExport is null
                    || !ReferenceEquals(CurrentLoadedExport, export))
                {
                    return;
                }

                item.ExpandParents();
                TreeSelectedItem = null;
                TreeSelectedItem = item;
                SelectedItem = item;
                item.IsSelected = true;
                Interpreter_TreeView?.Focus();
                Keyboard.Focus(Interpreter_TreeView);
            }));
        }

        private void PropertyTree_UserInput(object sender, InputEventArgs e)
        {
            CancelPendingPropertyTreeRestores();
        }

        private void CancelPendingPropertyTreeRestores()
        {
            propertyTreeInputVersion++;
            pendingPropertyTreeSelectionRestore?.Abort();
            pendingPropertyTreeSelectionRestore = null;
            pendingPropertyTreeScrollRestore?.Abort();
            pendingPropertyTreeScrollRestore = null;
        }

        private static string GetNodePath(UPropertyTreeViewEntry node)
        {
            var segments = new Stack<int>();
            for (UPropertyTreeViewEntry current = node; current.UPParent is not null; current = current.UPParent)
            {
                segments.Push(current.UPParent.ChildrenProperties.IndexOf(current));
            }

            return string.Join('.', segments);
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent is null)
            {
                return null;
            }

            for (int i = 0, childCount = VisualTreeHelper.GetChildrenCount(parent); i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match)
                {
                    return match;
                }

                if (FindVisualChild<T>(child) is { } descendant)
                {
                    return descendant;
                }
            }

            return null;
        }

        private static UPropertyTreeViewEntry FindNodeByPath(UPropertyTreeViewEntry root, string nodePath)
        {
            if (string.IsNullOrWhiteSpace(nodePath))
                return null;

            UPropertyTreeViewEntry current = root;
            foreach (string segment in nodePath.Split('.'))
            {
                if (!int.TryParse(segment, out int index)
                    || index < 0
                    || index >= current.ChildrenProperties.Count)
                {
                    return null;
                }

                current = current.ChildrenProperties[index];
            }

            return current;
        }

        private static OwnerFriendlyNameDisplayContext CreateOwnerFriendlyNameDisplayContext(
            ExportEntry export,
            PropertyCollection loadedProperties,
            bool useOwnerFriendlyNames,
            IReadOnlyList<IndexedName> sharedNameChoices = null)
        {
            if (export == null)
            {
                return null;
            }

            bool enabled = useOwnerFriendlyNames && Settings.Global_UseOwnerFriendlyNames;
            IReadOnlyList<string> speakers = null;
            string ownerDisplayName = null;
            bool needsAsync = false;

            if (export.ClassName == "BioConversation")
            {
                speakers = ConversationOwnerFriendlyNameResolver.ExtractSpeakerNames(loadedProperties, export.FileRef.Game);
                if (enabled)
                {
                    bool resolvedNow = ConversationOwnerFriendlyNameResolver.TryGetConversationOwnerFriendlyName(export, out var ownerFriendlyName);
                    needsAsync = !resolvedNow;
                    ownerDisplayName = ConversationOwnerFriendlyNameResolver.FormatOwnerDisplayName(ownerFriendlyName, package: export.FileRef);
                }
                else
                {
                    ownerDisplayName = "owner";
                }
            }

            return new OwnerFriendlyNameDisplayContext
            {
                Enabled = enabled,
                ConversationSpeakers = speakers,
                ConversationOwnerDisplayName = ownerDisplayName,
                ConversationOwnerNeedsAsync = needsAsync,
                SharedNameChoices = sharedNameChoices
            };
        }

        #region Static tree generating code (shared with BinaryInterpreterExportLoader)
        public static void GenerateUPropertyTreeForProperty(Property prop, UPropertyTreeViewEntry parent, ExportEntry export, bool useAssetDatabaseOwnerFriendlyNames = false, string displayPrefix = "", PropertyChangedEventHandler PropertyChangedHandler = null, EventHandler PropertyUpdatedHandler = null)
        {
            GenerateUPropertyTreeForPropertyCore(prop, parent, export, useAssetDatabaseOwnerFriendlyNames, displayPrefix, PropertyChangedHandler, PropertyUpdatedHandler, ownerDisplayContext: null);
        }

        private static UPropertyTreeViewEntry GenerateUPropertyTreeForPropertyCore(Property prop, UPropertyTreeViewEntry parent, ExportEntry export, bool useAssetDatabaseOwnerFriendlyNames, string displayPrefix, PropertyChangedEventHandler PropertyChangedHandler, EventHandler PropertyUpdatedHandler, OwnerFriendlyNameDisplayContext ownerDisplayContext)
        {
            var upropertyEntry = GenerateUPropertyTreeViewEntryCore(prop, parent, export, useAssetDatabaseOwnerFriendlyNames, displayPrefix, PropertyChangedHandler, PropertyUpdatedHandler, ownerDisplayContext);
            switch (prop)
            {
                case ArrayPropertyBase arrayProp:
                    {
                        int i = 0;
                        if (arrayProp.Count > 1000 && Settings.Interpreter_LimitArrayPropertySize)
                        {
                            //Too big to load reliably, users won't edit huge things like this anyways.
                            var wontshowholder = new UPropertyTreeViewEntry
                            {
                                DisplayName = "Too many children to display",
                                HasTooManyChildrenToDisplay = true,
                                AdvancedModeText = "Disable this optimization in Package Editor Options menu"
                            };
                            upropertyEntry.HasTooManyChildrenToDisplay = true;
                            upropertyEntry.ChildrenProperties.Add(wontshowholder);
                        }
                        else
                        {
                            foreach (Property listProp in arrayProp.Properties)
                            {
                                int itemIndex = i++;
                                UPropertyTreeViewEntry childEntry = GenerateUPropertyTreeForPropertyCore(listProp, upropertyEntry, export, useAssetDatabaseOwnerFriendlyNames, $" Item {itemIndex}:", PropertyChangedHandler, PropertyUpdatedHandler, ownerDisplayContext);
                                childEntry.ArrayIndex = itemIndex;
                            }
                        }
                        break;
                    }
                case StructProperty sProp:
                    {
                        foreach (var subProp in sProp.Properties)
                        {
                            GenerateUPropertyTreeForPropertyCore(subProp, upropertyEntry, export, useAssetDatabaseOwnerFriendlyNames, "", PropertyChangedHandler, PropertyUpdatedHandler, ownerDisplayContext);
                        }
                        break;
                    }
            }
            return upropertyEntry;
        }

        internal void SetParentNameList(ObservableCollectionExtended<IndexedName> namesList)
        {
            ParentNameList = namesList;
        }

        public static UPropertyTreeViewEntry GenerateUPropertyTreeViewEntry(Property prop, UPropertyTreeViewEntry parent, ExportEntry parsingExport, bool useAssetDatabaseOwnerFriendlyNames = false, string displayPrefix = "", PropertyChangedEventHandler PropertyChangedHandler = null, EventHandler PropertyUpdatedHandler = null)
        {
            return GenerateUPropertyTreeViewEntryCore(prop, parent, parsingExport, useAssetDatabaseOwnerFriendlyNames, displayPrefix, PropertyChangedHandler, PropertyUpdatedHandler, ownerDisplayContext: null);
        }

        private static UPropertyTreeViewEntry GenerateUPropertyTreeViewEntryCore(Property prop, UPropertyTreeViewEntry parent, ExportEntry parsingExport, bool useAssetDatabaseOwnerFriendlyNames, string displayPrefix, PropertyChangedEventHandler PropertyChangedHandler, EventHandler PropertyUpdatedHandler, OwnerFriendlyNameDisplayContext ownerDisplayContext)
        {
            string displayName;

            if (parent.Property is ArrayPropertyBase)
            {
                displayName = displayPrefix;
            }
            else
            {
                string propName = prop.Name.Instanced;
                int strLength = propName.Length + 1;
                if (displayPrefix.Length > 0)
                {
                    strLength += displayPrefix.Length + 1;
                }

                var propInfo = GlobalUnrealObjectInfo.GetPropertyInfo(parsingExport.FileRef.Game, prop.Name,
                    parent.Property is StructProperty sp ? sp.StructType : parsingExport.ClassName, containingExport: parsingExport);
                bool isStaticArrayProp = false;
                if (propInfo?.StaticArrayLength > 1 || prop.StaticArrayIndex > 0)
                {
                    isStaticArrayProp = true;
                    strLength += prop.StaticArrayIndex.NumDigits() + 2;
                }

                displayName = string.Create(strLength, (displayPrefix, propName, isStaticArrayProp ? prop.StaticArrayIndex : -1), (span, tuple) =>
                {
                    int pos = 0;
                    if (tuple.displayPrefix.Length > 0)
                    {
                        tuple.displayPrefix.AsSpan().CopyTo(span);
                        pos = tuple.displayPrefix.Length;
                        span[pos] = ' ';
                        ++pos;
                    }
                    tuple.propName.AsSpan().CopyTo(span.Slice(pos));
                    pos += tuple.propName.Length;
                    if (tuple.Item3 >= 0)
                    {
                        span[pos] = '[';
                        ++pos;
                        int numDigits = tuple.Item3.NumDigits();
                        ((uint)tuple.Item3).ToStrInPlace(span.Slice(pos, numDigits));
                        pos += numDigits;
                        span[pos] = ']';
                        ++pos;
                    }

                    span[pos] = ':';
                });
            }

            bool isExpanded = false;
            bool pendingOwnerIntNode = false;
            ExportEntry pendingBioConvObjectExport = null;
            bool pendingOwnerActorNameNode = false;
            string editableValue = ""; //editable value
            string parsedValue = ""; //human formatted item. Will most times be blank
            string voTrackSubtitle = "";
            ExportEntry resolvedLightExport = null;
            string lightGuidGoToToolTip = null;
            switch (prop)
            {
                case ObjectProperty op:
                    {
                        int index = op.Value;
                        var entry = parsingExport.FileRef.GetEntry(index);
                        editableValue = index.ToString();
                        if (entry != null)
                        {
                            if (useAssetDatabaseOwnerFriendlyNames)
                            {
                                parsedValue = ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(entry, out bool needsAsync);
                                if (needsAsync && entry is ExportEntry { ClassName: "BioConversation" } bioConvExport)
                                {
                                    pendingBioConvObjectExport = bioConvExport;
                                }
                            }
                            else
                            {
                                parsedValue = entry.InstancedFullPath;
                            }
                            if (index > 0 && entry is ExportEntry referencedExport)
                            {
                                string extra = GetCachedExportToString(referencedExport, useAssetDatabaseOwnerFriendlyNames, ownerDisplayContext);
                                if (!string.IsNullOrEmpty(extra))
                                {
                                    editableValue = $"{index} {extra}";
                                }
                            }
                            if (entry.ClassName == "WwiseEvent"
                                && VoTrackAudioNavigation.TryGetPlayEventStringRef(entry.ObjectName.Name, out int tlkId))
                            {
                                var tlkStr = TLKManagerWPF.GlobalFindStrRefbyID(tlkId, parsingExport.FileRef);
                                if (tlkStr != "No Data")
                                {
                                    parsedValue += $"\n{tlkStr}";
                                    if (VoTrackAudioNavigation.IsTrackAudioProperty(parsingExport, prop, parent?.Property))
                                    {
                                        voTrackSubtitle = tlkStr;
                                    }
                                }
                            }
                        }
                        else if (index == 0)
                        {
                            parsedValue = "Null";
                        }
                        else
                        {
                            parsedValue = $"Index out of bounds of {(index < 0 ? "Import" : "Export")} list";
                        }
                    }
                    break;
                case DelegateProperty dp:
                    {
                        int index = dp.Value.ContainingObjectUIndex;
                        var entry = parsingExport.FileRef.GetEntry(index);
                        editableValue = index.ToString();
                        if (entry != null)
                        {
                            parsedValue = $"{entry.InstancedFullPath}.{dp.Value.FunctionName.Instanced}";
                        }
                        else if (index == 0)
                        {
                            parsedValue = dp.Value.FunctionName.Instanced;
                        }
                        else
                        {
                            parsedValue = $"Index out of bounds of {(index < 0 ? "Import" : "Export")} list";
                        }
                    }
                    break;
                case IntProperty ip:
                    {
                        editableValue = ip.Value.ToString();
                        if (IntToStringConverters.Contains(parsingExport.ClassName)
                            || useAssetDatabaseOwnerFriendlyNames && parsingExport.ClassName == "BioConversation")
                        {
                            NameReference intPropName = prop.Name.Name ?? parent?.Property.Name.Name;
                            parsedValue = IntToString(intPropName, ip.Value, parsingExport, useAssetDatabaseOwnerFriendlyNames, ownerDisplayContext);
                            if (ownerDisplayContext is { ConversationOwnerNeedsAsync: true }
                                && ip.Value == -1
                                && parsingExport.ClassName == "BioConversation"
                                && intPropName.Name is "nSpeakerIndex" or "nListenerIndex")
                            {
                                pendingOwnerIntNode = true;
                            }
                        }
                        if (IsTlkStringRefProperty(ip, parent?.Property))
                        {
                            parsedValue = TLKManagerWPF.GlobalFindStrRefbyID(ip.Value, parsingExport.FileRef.Game, parsingExport.FileRef);
                        }

                        if (ip.Name == "VisibleConditional" || ip.Name == "UsableConditional" || ip.Name == "ReaperControlCondition" || ip.Name == "PlanetLandCondition" ||
                             ip.Name == "PlanetPlotLabelCondition" || ip.Name == "DisplayGAWCondition" || ip.Name == "InvasionCondition" || ip.Name == "DestructionCondition")
                        {
                            parsedValue = PlotDatabases.FindPlotConditionalPathByID(ip.Value, parsingExport.Game);
                        }

                        if (parent.Property is StructProperty { StructType: "Rotator" })
                        {
                            parsedValue = $"({ip.Value.UnrealRotationUnitsToDegrees():0.0######} degrees)";
                        }
                    }
                    break;
                case FloatProperty fp:
                    editableValue = fp.Value.ToString("0.########");
                    break;
                case BoolProperty bp:
                    editableValue = bp.Value.ToString(); //combobox
                    break;
                case ArrayPropertyBase ap:
                    {
                        ArrayType at = GlobalUnrealObjectInfo.GetArrayType(parsingExport.FileRef.Game, prop.Name, parent.Property is StructProperty sp ? sp.StructType : parsingExport.ClassName, parsingExport);

                        if (at is ArrayType.Struct or ArrayType.Enum or ArrayType.Object)
                        {
                            // Try to get the type of struct array
                            // This code doesn't work for nested structs as the containing class is different
                            var containingType = parent.Property is StructProperty pStructProp ? pStructProp.StructType : parsingExport.ClassName;
                            PropertyInfo p = GlobalUnrealObjectInfo.GetPropertyInfo(parsingExport.FileRef.Game, prop.Name, containingType);
                            if (p != null)
                            {
                                editableValue = $"{p.Reference} {at} array";

                                // Expanded array types
                                if (parent.Property == null && p.Reference == "TimelineEffect")
                                {
                                    isExpanded = true;
                                }
                                break;
                            }
                        }

                        if (at is ArrayType.Byte)
                        {
                            // Special converters
                            if (parsingExport.ClassName == "CoverLink" && prop.Name.Name == "Interactions" && prop is ImmutableByteArrayProperty ibap)
                            {
                                string actions = "";
                                foreach (var packedByte in ibap.Bytes)
                                {
                                    ECoverType srcType = ECoverType.CT_None;
                                    ECoverAction srcAction = ECoverAction.CA_Default;
                                    ECoverType destType = ECoverType.CT_None;
                                    ECoverAction destAction = ECoverAction.CA_Default;


                                    // --- Unpack Source (Lower 4 bits) ---
                                    srcType = (packedByte & (1 << 0)) != 0 ? ECoverType.CT_MidLevel : ECoverType.CT_Standing;

                                    // Bits 1, 2, and 3 determine SrcAction
                                    if ((packedByte & (1 << 1)) != 0) srcAction = ECoverAction.CA_LeanLeft;  // Value 3
                                    else if ((packedByte & (1 << 2)) != 0) srcAction = ECoverAction.CA_LeanRight; // Value 4
                                    else if ((packedByte & (1 << 3)) != 0) srcAction = ECoverAction.CA_PopUp;     // Value 5
                                    else srcAction = ECoverAction.CA_Default;   // Value 0

                                    // --- Unpack Destination (Upper 4 bits) ---
                                    // Bit 4 determines DestType (0 -> 1, 1 -> 2)
                                    destType = (packedByte & (1 << 4)) != 0 ? ECoverType.CT_MidLevel : ECoverType.CT_Standing;

                                    // Bits 5, 6, and 7 determine DestAction
                                    if ((packedByte & (1 << 5)) != 0) destAction = ECoverAction.CA_LeanLeft;  // Value 3
                                    else if ((packedByte & (1 << 6)) != 0) destAction = ECoverAction.CA_LeanRight; // Value 4
                                    else if ((packedByte & (1 << 7)) != 0) destAction = ECoverAction.CA_PopUp;     // Value 5
                                    else destAction = ECoverAction.CA_Default;   // Value 0

                                    // Now build the string.
                                    actions += $"[{srcType} {srcAction} -> {destType} {destAction}] ";
                                }

                                editableValue = $"{at} array - {actions}";
                                break;
                            }
                        }
                        editableValue = $"{at} array";
                    }
                    break;
                case NameProperty np:
                    editableValue = $"{parsingExport.FileRef.findName(np.Value.Name)}_{np.Value.Number}";
                    string effectiveNamePropName = parent?.Property is ArrayPropertyBase ? parent.Property.Name.Name : prop.Name.Name;
                    parsedValue = np.Value.Instanced;
                    if (useAssetDatabaseOwnerFriendlyNames
                        && Settings.Global_UseOwnerFriendlyNames
                        && np.Value.Name == "Owner"
                        && prop.Name.Name is "m_nmSFXFindActor" or "m_nmFindActor")
                    {
                        if (ConversationOwnerFriendlyNameResolver.TryGetOwnerFriendlyNameForExport(parsingExport, out var ownerTag))
                        {
                            if (!string.IsNullOrWhiteSpace(ownerTag))
                            {
                                parsedValue = ActorTagLookup.FormatOwnerTag(ownerTag, parsingExport.FileRef, "Owner");
                            }
                        }
                        else if (ownerDisplayContext != null)
                        {
                            pendingOwnerActorNameNode = true;
                        }
                    }
                    else if (ActorTagLookup.IsTagPropertyName(effectiveNamePropName))
                    {
                        parsedValue = ActorTagLookup.FormatTag(np.Value.Instanced, parsingExport.FileRef);
                    }
                    break;
                case ByteProperty bp:
                    editableValue = parsedValue = bp.Value.ToString();
                    break;
                case BioMask4Property b4p:
                    editableValue = parsedValue = b4p.Value.ToString();
                    break;
                case EnumProperty ep:
                    editableValue = ep.Value.Instanced;
                    break;
                case StringRefProperty strrefp:
                    editableValue = strrefp.Value.ToString();
                    parsedValue = TLKManagerWPF.GlobalFindStrRefbyID(strrefp.Value, parsingExport.FileRef.Game, parsingExport.FileRef);
                    break;
                case StrProperty strp:
                    editableValue = strp.Value;
                    string effectiveStrPropName = parent?.Property is ArrayPropertyBase ? parent.Property.Name.Name : prop.Name.Name;
                    if (ActorTagLookup.IsTagPropertyName(effectiveStrPropName)
                        && ActorTagLookup.TryGetTlkString(strp.Value, parsingExport.FileRef, out string strTagTlk)
                        && !string.Equals(strTagTlk, strp.Value?.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        parsedValue = strTagTlk;
                    }
                    break;
                case StructProperty sp:
                    // CUSTOM UI TEMPLATES GO HERE
                    if (sp.StructType is "Vector" or "Rotator" or "Cylinder" or "PlotStreamingElement" or "RwVector3" or "Plane")
                    {
                        string parsedText = string.Join(", ", sp.Properties.Where(x => !(x is NoneProperty)).Select(p =>
                         {
                             switch (p)
                             {
                                 case FloatProperty fp:
                                     return $"{p.Name}={fp.Value}";
                                 case IntProperty ip:
                                     return $"{p.Name}={ip.Value}";
                                 case NameProperty np:
                                     return $"{p.Name}={np.Value}";
                                 case BoolProperty bp:
                                     return $"{p.Name}={bp.Value}";
                                 default:
                                     return "";
                             }
                         }));
                        parsedValue = $"({parsedText})";
                    }
                    else if (sp.StructType == "Guid")
                    {
                        if (InterpreterLightGuidHelper.TryReadGuid(sp, out Guid guid))
                        {
                            if (InterpreterLightGuidHelper.IsLightGuidReferenceNode(sp, parent?.Property))
                            {
                                bool preferLightmapGuid = InterpreterLightGuidHelper.UsesLightmapGuid(parent.Property.Name.Name);
                                PackageLightGuidIndex lightIndex = GetOrCreateLightGuidIndex(parsingExport.FileRef, ownerDisplayContext);
                                LightGuidDisplayInfo displayInfo = InterpreterLightGuidHelper.ResolveLightGuidDisplay(guid, lightIndex, preferLightmapGuid);
                                editableValue = displayInfo.LightDisplayText;
                                parsedValue = displayInfo.GuidDisplayText;
                                resolvedLightExport = displayInfo.PrimaryExport;
                                lightGuidGoToToolTip = displayInfo.GoToToolTip;
                            }
                            else
                            {
                                parsedValue = guid.ToString();
                            }
                        }
                    }
                    else if (sp.StructType == "PlotStreamingSet")
                    {
                        parsedValue = $"({sp.Properties.GetProp<NameProperty>("VirtualChunkName")?.Value})";
                    }
                    else if (sp.StructType == "SFXVocalizationRole")
                    {
                        parsedValue = $"({sp.Properties.GetProp<ArrayProperty<StructProperty>>("Roles")?.Count ?? 0} roles)";
                    }
                    else if (sp.StructType == "TimelineEffect")
                    {
                        EnumProperty typeProp = sp.Properties.GetProp<EnumProperty>("Type");
                        FloatProperty timeIndex = sp.Properties.GetProp<FloatProperty>("TimeIndex");
                        string timelineEffectType = typeProp != null
                            ? $"{typeProp.Value} @ {timeIndex?.Value ?? 0f}s"
                            : "Unknown effect";
                        if (typeProp != null)
                        {
                            switch (typeProp.Value)
                            {
                                case "TLT_InputOn":
                                    timelineEffectType += $" {sp.Properties.GetProp<StrProperty>("InputAlias")?.Value} {sp.Properties.GetProp<DelegateProperty>("InputHandle")?.Value.FunctionName.Instanced}";
                                    break;
                                case "TLT_Function":
                                    timelineEffectType += $" {sp.Properties.GetProp<NameProperty>("Func")?.Value}()";
                                    break;
                                case "TLT_ClientEffect":
                                    timelineEffectType += $" {sp.Properties.GetProp<ObjectProperty>("RVR_CrustTemplate")?.ResolveToEntry(parsingExport.FileRef)?.InstancedFullPath}";
                                    break;
                                case "TLT_GameEffect":
                                    timelineEffectType += $" {sp.Properties.GetProp<ObjectProperty>("GameEffectClass")?.ResolveToEntry(parsingExport.FileRef)?.InstancedFullPath}";
                                    break;
                                case "TLT_Sound":
                                    timelineEffectType += $" {sp.Properties.GetProp<ObjectProperty>("Sound")?.ResolveToEntry(parsingExport.FileRef)?.InstancedFullPath}";
                                    break;
                                case "TLT_ScreenShake":
                                    timelineEffectType += $" {sp.Properties.GetProp<ObjectProperty>("ScreenShakeClass")?.ResolveToEntry(parsingExport.FileRef)?.InstancedFullPath}";
                                    break;
                                case "TLT_Rumble":
                                    timelineEffectType += $" {sp.Properties.GetProp<ObjectProperty>("RumbleClass")?.ResolveToEntry(parsingExport.FileRef)?.InstancedFullPath}";
                                    break;
                                case "TLT_Damage":
                                    timelineEffectType += $" {sp.Properties.GetProp<FloatProperty>("Damage")?.Value}";
                                    break;
                                case "TLT_AOEVisiblePawns":
                                    timelineEffectType += $" {sp.Properties.GetProp<ObjectProperty>("AOEImpactTimeline")?.ResolveToEntry(parsingExport.FileRef)?.InstancedFullPath}";
                                    break;
                            }
                        }
                        parsedValue = $"({timelineEffectType})";
                    }
                    else if (sp.StructType == "BioStreamingState")
                    {
                        editableValue = "";
                        NameProperty stateName = sp.Properties.GetProp<NameProperty>("StateName");
                        if (stateName != null && stateName.Value.Name != "None")
                        {
                            editableValue = $"{stateName.Value.Name}";
                        }

                        NameProperty inChunkName = sp.Properties.GetProp<NameProperty>("InChunkName");
                        if (inChunkName != null && inChunkName.Value.Name != "None")
                        {
                            editableValue += $" InChunkName: {inChunkName.Value.Name}";
                        }
                    }
                    else if (sp.StructType == "SeqVarLink")
                    {
                        var linkName = sp.Properties.GetProp<StrProperty>("LinkDesc");
                        if (linkName != null)
                        {
                            editableValue = $"SeqVarLink {linkName.Value}";
                        }
                    }
                    else if (sp.StructType == "BaseSliders")
                    {
                        var linkName = sp.Properties.GetProp<StrProperty>("m_sSliderName");
                        if (linkName != null)
                        {
                            editableValue = $"BaseSliders - {linkName.Value}";
                        }
                    }
                    else if (sp.StructType == "Category")
                    {
                        var linkName = sp.Properties.GetProp<StrProperty>("m_sCatName");
                        if (linkName != null)
                        {
                            editableValue = $"Category - {linkName.Value}";
                        }
                    }
                    else if (sp.StructType == "Slider")
                    {
                        var linkName = sp.Properties.GetProp<StrProperty>("m_sName");
                        if (linkName != null)
                        {
                            editableValue = $"Slider - {linkName.Value}";
                        }
                    }
                    else if (sp.StructType == "TextureParameterValue")
                    {
                        var parmName = sp.GetProp<NameProperty>("ParameterName");
                        var parmValue = sp.GetProp<ObjectProperty>("ParameterValue");

                        if (parmName != null && parmValue != null && parmValue.Value != 0 && parsingExport.FileRef.TryGetEntry(parmValue.Value, out var entry))
                        {
                            parsedValue = $" {parmName}: {entry.ObjectName.Instanced}";
                        }
                    }
                    else if (sp.StructType == "TextureParameter")
                    {
                        var parmName = sp.GetProp<NameProperty>("nName");
                        var parmValue = sp.GetProp<ObjectProperty>("m_pTexture");

                        if (parmName != null && parmValue != null && parmValue.Value != 0 && parsingExport.FileRef.TryGetEntry(parmValue.Value, out var entry))
                        {
                            parsedValue = $" {parmName}: {entry.ObjectName.Instanced}";
                        }
                    }
                    else if (sp.StructType == "ScalarParameterValue")
                    {
                        var parmValue = sp.GetProp<FloatProperty>("ParameterValue");
                        var parmName = sp.GetProp<NameProperty>("ParameterName");
                        if (parmName != null && parmValue != null)
                        {
                            parsedValue = $" {parmName}: {parmValue.Value}";
                        }
                    }
                    else if (sp.StructType == "ColorParameter")
                    {
                        //var parmValue = sp.GetProp<StructProperty>("cValue");
                        var parmName = sp.GetProp<NameProperty>("nName");
                        if (parmName != null)
                        {
                            parsedValue = $" {parmName}";
                        }
                    }
                    else if (sp.StructType == "ScalarParameter")
                    {
                        var parmValue = sp.GetProp<FloatProperty>("sValue");
                        var parmName = sp.GetProp<NameProperty>("nName");
                        if (parmName != null && parmValue != null)
                        {
                            parsedValue = $" {parmName}: {parmValue.Value}";
                        }
                    }
                    else if (sp.StructType == "VectorParameterValue")
                    {
                        var parmValue = sp.GetProp<StructProperty>("ParameterValue");
                        var parmName = sp.GetProp<NameProperty>("ParameterName");
                        if (parmName != null && parmValue != null)
                        {
                            string structParam = string.Join(", ", parmValue.Properties.Where(x => !(x is NoneProperty)).Select(p =>
                            {
                                switch (p)
                                {
                                    case FloatProperty fp:
                                        return $"{p.Name}={fp.Value}";
                                    case IntProperty ip:
                                        return $"{p.Name}={ip.Value}";
                                    default:
                                        return "";
                                }
                            }));
                            parsedValue = $" {parmName}: {structParam}";
                        }
                    }
                    else if (sp.StructType == "PowerLevelUp")
                    {
                        var powerClass = sp.GetProp<ObjectProperty>("PowerClass");
                        var rank = sp.GetProp<FloatProperty>("Rank");
                        var evolvedPowerClass = sp.GetProp<ObjectProperty>("EvolvedPowerClass");
                        string powerName = powerClass?.ResolveToEntry(parsingExport.FileRef)?.ObjectName.Instanced ?? "None";
                        parsedValue = $" {powerName} Rank {rank?.Value ?? 0f}";
                        if (evolvedPowerClass != null && evolvedPowerClass.Value != 0)
                        {
                            string evolvedName = evolvedPowerClass.ResolveToEntry(parsingExport.FileRef)?.ObjectName.Instanced ?? evolvedPowerClass.Value.ToString();
                            parsedValue += $" => {evolvedName}";
                        }
                    }
                    else if (sp.StructType == "BioStageCamera")
                    {
                        var cameraTagProp = parsingExport.Game.IsGame3() ? "nmCameraTag" : "sCameraTag";
                        var cameraTag = sp.GetProp<NameProperty>(cameraTagProp);
                        parsedValue = ActorTagLookup.FormatTag(cameraTag?.Value.Instanced ?? "", parsingExport.FileRef);
                    }
                    else if (sp.StructType == "BioStageCameraCustom")
                    {
                        var cameraTag = sp.GetProp<StrProperty>("m_sCameraName");
                        parsedValue = cameraTag?.Value ?? "";
                    }
                    else if (sp.StructType == "FireLink" && parsingExport.Game.IsLEGame())
                    {
                        var destActor = sp.GetProp<StructProperty>("TargetActor")?.GetProp<ObjectProperty>("Actor");
                        if (destActor != null)
                        {
                            var destSlot = sp.GetProp<StructProperty>("TargetActor")?.GetProp<IntProperty>("SlotIdx");
                            if (destSlot != null && destActor.Value != 0 && parsingExport.FileRef.TryGetEntry(destActor.Value, out var entry))
                            {
                                parsedValue = $"-> {entry.ObjectName.Instanced} Slot {destSlot.Value}";
                            }
                        }
                    }
                    else if (sp.StructType == "FireLinkItem" && parsingExport.Game.IsLEGame())
                    {
                        parsedValue = $"{sp.GetProp<EnumProperty>("SrcType")?.Value} {sp.GetProp<EnumProperty>("SrcAction")?.Value} -> {sp.GetProp<EnumProperty>("DestType")?.Value} {sp.GetProp<EnumProperty>("DestAction")?.Value}";
                    }
                    else if (sp.StructType == "TerrainLayer")
                    {
                        parsedValue = $"{sp.GetProp<StrProperty>("Name")?.Value}";
                    }
                    else if (sp.StructType == "FilterLimit")
                    {
                        parsedValue = $"Enabled={sp.GetProp<BoolProperty>("Enabled")?.Value ?? false}, Base={sp.GetProp<FloatProperty>("Base")?.Value ?? 0f}";
                    }
                    else if (sp.StructType == "ExpressionInput")
                    {
                        isExpanded = true;
                        parsedValue = sp.StructType;
                    }
                    else if (sp.StructType == "RvrMultiplexorEntry")
                    {
                        parsedValue = ActorTagLookup.FormatTag(sp.GetProp<NameProperty>("m_nmTag")?.Value.Instanced ?? "", parsingExport.FileRef);
                    }
                    else if (sp.StructType == "BioPropertyInfo")
                    {
                        var propertyName = sp.GetProp<NameProperty>("PropertyName")?.Value ?? "";
                        var actualPropertyName = sp.GetProp<NameProperty>("ActualPropertyName")?.Value ?? "";
                        parsedValue = $"{propertyName} ({actualPropertyName})";
                    }
                    else if (sp.StructType == "PropertyInfo")
                    {
                        parsedValue = $"{sp.GetProp<NameProperty>("PropertyName")?.Value}";
                    }
                    else if (sp.StructType is "LightingChannelContainer" or "RBCollisionChannelContainer")
                    {
                        var channels = sp.Properties.Where(p => p is BoolProperty { Value: true });
                        parsedValue = string.Join(", ", channels.Select(p => p.Name.Instanced));
                    }
                    else if (sp.StructType is "MorphFeature")
                    {
                        parsedValue = $"{sp.GetProp<NameProperty>("sFeatureName")?.Value}";
                    }
                    else if (sp.StructType is "OffsetBonePos")
                    {
                        parsedValue = $"{sp.GetProp<NameProperty>("nName")?.Value}";
                    }
                    else if (sp.StructType is "RvrCEParameterDistribution")
                    {
                        parsedValue = $"Variable: {sp.GetProp<StructProperty>("Parameter")?.GetProp<NameProperty>("Variable")?.Value}";
                    }
                    else if (sp.StructType is "SettingsPropertyPropertyMetaData")
                    {
                        parsedValue = $"ID: {sp.GetProp<IntProperty>("Id")?.Value ?? 0}, Name: {sp.GetProp<NameProperty>("Name")?.Value.Instanced} | {sp.GetProp<EnumProperty>(@"MappingType")?.Value.Instanced}";
                    }
                    else if (sp.StructType is "ArmorTypes")
                    {
                        parsedValue = $"{sp.GetProp<EnumProperty>("ArmorType")?.Value}, {sp.GetProp<ArrayProperty<StructProperty>>("Variations")?.Count ?? 0} mesh variations";
                    }
                    else if (sp.StructType is "ModelVariation")
                    {
                        parsedValue = $"{sp.GetProp<IntProperty>("NumVariations")?.Value ?? 0} material variants | {sp.GetProp<IntProperty>("MaterialsPerVariation")?.Value ?? 0} materials per variant";
                    }
                    else if (sp.StructType is "SFXOnlineComponentDescription")
                    {
                        var className = sp.GetProp<ObjectProperty>("ClassName");
                        var resolved = className != null ? parsingExport.FileRef.GetEntry(className.Value) : null;
                        var componentType = sp.GetProp<EnumProperty>("ComponentType");
                        var platform = sp.GetProp<NameProperty>("PlatformName");

                        parsedValue = $"({(platform == null || platform.Value == "None" ? "All" : platform.Value)}) {componentType?.Value} = {resolved?.ObjectName}";
                    }
                    else if (sp.StructType is "SimpleVOEvent")
                    {
                        var eventName = sp.GetProp<NameProperty>("EventName");
                        parsedValue = $"Event: {eventName?.Value.Instanced}";
                    }
                    else
                    {
                        parsedValue = sp.StructType;
                    }
                    break;
                case NoneProperty _:
                    parsedValue = "End of properties";
                    break;
            }
            var item = new UPropertyTreeViewEntry
            {
                Property = prop,
                EditableValue = editableValue,
                ParsedValue = parsedValue,
                VoTrackSubtitle = voTrackSubtitle,
                ResolvedLightExport = resolvedLightExport,
                LightGuidGoToToolTip = lightGuidGoToToolTip,
                DisplayName = displayName,
                UPParent = parent,
                AttachedExport = parsingExport,
                IsExpanded = isExpanded,
                InlineNameChoicesOverride = prop is NameProperty ? ownerDisplayContext?.SharedNameChoices : null
            };

            //Auto expand items
            if (item.Property != null && item.Property.Name == "StreamingStates")
            {
                item.IsExpanded = true;
            }

            if (PropertyChangedHandler != null)
            {
                item.PropertyChanged += PropertyChangedHandler;
            }
            if (PropertyUpdatedHandler != null)
            {
                item.PropertyUpdated += PropertyUpdatedHandler;
            }
            parent.ChildrenProperties.Add(item);

            if (ownerDisplayContext != null)
            {
                if (pendingOwnerIntNode)
                {
                    ownerDisplayContext.PendingBioConversationOwnerIntNodes.Add(item);
                }

                if (pendingBioConvObjectExport != null)
                {
                    ownerDisplayContext.PendingBioConversationObjectNodes.Add((item, pendingBioConvObjectExport));
                }

                if (pendingOwnerActorNameNode)
                {
                    ownerDisplayContext.PendingOwnerActorNameNodes.Add(item);
                }
            }

            return item;
        }

        private void OnUPropertyTreeViewEntry_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            var uptvi = (UPropertyTreeViewEntry)sender;
            switch (e.PropertyName)
            {
                case "ColorStructCode" when uptvi.Property is StructProperty { StructType: "Color" or "LinearColor" }:
                    {
                        _hasPendingColorPickerChange = true;
                        foreach (UPropertyTreeViewEntry child in uptvi.ChildrenProperties)
                        {
                            child.RefreshEditableValueFromProperty();
                        }
                        if (HasPropertyFilterText)
                        {
                            ApplyPropertyFilter(capturePreFilterStateIfNeeded: false);
                        }
                        break;
                    }
            }
        }

        private void OnUPropertyTreeViewEntry_PropertyUpdated(object sender, EventArgs e)
        {
            if (sender is not UPropertyTreeViewEntry entry || CurrentLoadedExport is null)
            {
                return;
            }

            entry.IsInlineEditing = false;
            WriteCurrentLoadedProperties(editedNode: entry);
        }

        public bool ConsumePendingPropertyWrite(ExportEntry export)
        {
            return ConsumePendingPropertyWrite(export, out _);
        }

        public bool ConsumePendingPropertyWrite(ExportEntry export, out bool requiresActorRebuild)
        {
            requiresActorRebuild = false;
            if (export is null || pendingPropertyWriteExportUIndex != export.UIndex || CurrentLoadedExport?.FileRef != export.FileRef)
            {
                return false;
            }

            pendingPropertyWriteExportUIndex = 0;
            requiresActorRebuild = pendingPropertyWriteRequiresActorRebuild;
            pendingPropertyWriteRequiresActorRebuild = false;
            return true;
        }

        private void WriteCurrentLoadedProperties(bool reloadPropertyData = true, UPropertyTreeViewEntry editedNode = null)
        {
            if (CurrentLoadedExport is null || CurrentLoadedProperties is null)
            {
                return;
            }

            ClearVoTrackAudioEntryCache();
            UPropertyTreeViewEntry targetNode = editedNode ?? SelectedItem;
            pendingPropertyWriteExportUIndex = CurrentLoadedExport.UIndex;
            pendingPropertyWriteRequiresActorRebuild = targetNode?.AssetReferenceClass is
                "StaticMesh" or "SkeletalMesh" or "ParticleSystem" or "BioMorphFace";
            bool willReload = reloadPropertyData && ReloadPropertyDataAfterWrite;
            if (willReload)
            {
                QueuePropertyDataReload(CurrentLoadedExport);
            }
            CurrentLoadedExport.WriteProperties(CurrentLoadedProperties);
            if (!willReload)
            {
                if (editedNode?.UPParent?.IsLightGuidReference == true)
                {
                    RefreshLightGuidNode(editedNode.UPParent);
                    CommandManager.InvalidateRequerySuggested();
                }
                RefreshHexboxFromCurrentExport();
                if (HasPropertyFilterText)
                {
                    ApplyPropertyFilter(capturePreFilterStateIfNeeded: false);
                }
            }
        }

        private void RefreshHexboxFromCurrentExport()
        {
            if (Interpreter_Hexbox == null || CurrentLoadedExport == null)
            {
                return;
            }

            isLoadingNewData = true;
            try
            {
                SetHexboxByteProvider(CurrentLoadedExport.GetByteProvider());
                HasUnsavedChanges = false;
                hb1_SelectionChanged(null, null);
                Interpreter_Hexbox.Refresh();
            }
            finally
            {
                isLoadingNewData = false;
            }
        }

        private void WriteCurrentLoadedPropertiesAndReload()
        {
            ExportEntry export = CurrentLoadedExport;
            WriteCurrentLoadedProperties(reloadPropertyData: false);
            if (export is not null && ReferenceEquals(CurrentLoadedExport, export))
            {
                LoadExport(export);
            }
        }

        private void ApplyGestureAnimationPickerButtons(UPropertyTreeViewEntry topLevelTree)
        {
            if (CurrentLoadedExport?.ClassName != "BioEvtSysTrackGesture")
            {
                return;
            }

            UPropertyTreeViewEntry startingPoseSetNode = topLevelTree.ChildrenProperties.FirstOrDefault(node =>
                node.Property is NameProperty { Name.Name: "nmStartingPoseSet" });
            if (startingPoseSetNode != null)
            {
                startingPoseSetNode.GestureAnimationPickerTarget = GestureAnimationTarget.StartingPose;
            }

            UPropertyTreeViewEntry gesturesNode = topLevelTree.ChildrenProperties.FirstOrDefault(node =>
                node.Property is ArrayProperty<StructProperty> { Name.Name: "m_aGestures" });
            if (gesturesNode == null)
            {
                return;
            }

            foreach (UPropertyTreeViewEntry gestureNode in gesturesNode.ChildrenProperties.Where(node =>
                         node.Property is StructProperty))
            {
                UPropertyTreeViewEntry poseSetNode = gestureNode.ChildrenProperties.FirstOrDefault(node =>
                    node.Property is NameProperty { Name.Name: "nmPoseSet" });
                if (poseSetNode != null)
                {
                    poseSetNode.GestureAnimationPickerTarget = GestureAnimationTarget.Pose;
                }

                UPropertyTreeViewEntry gestureSetNode = gestureNode.ChildrenProperties.FirstOrDefault(node =>
                    node.Property is NameProperty { Name.Name: "nmGestureSet" });
                if (gestureSetNode != null)
                {
                    gestureSetNode.GestureAnimationPickerTarget = GestureAnimationTarget.Gesture;
                }

                UPropertyTreeViewEntry transitionSetNode = gestureNode.ChildrenProperties.FirstOrDefault(node =>
                    node.Property is NameProperty { Name.Name: "nmTransitionSet" });
                if (transitionSetNode != null)
                {
                    transitionSetNode.GestureAnimationPickerTarget = GestureAnimationTarget.Transition;
                }

                ReorderGestureAnimationGroupNodes(gestureNode);
            }
        }

        private static int GetGestureAnimationDisplayRank(Property property) => property is NameProperty nameProp
            ? nameProp.Name.Name switch
            {
                "nmTransitionSet" => 0,
                "nmTransitionAnim" => 1,
                "nmPoseSet" => 2,
                "nmPoseAnim" => 3,
                "nmGestureSet" => 4,
                "nmGestureAnim" => 5,
                _ => -1
            }
            : -1;

        private static void ReorderGestureAnimationGroupNodes(UPropertyTreeViewEntry gestureNode)
        {
            var groupEntries = new List<(int Index, int Rank, UPropertyTreeViewEntry Node)>();
            for (int i = 0; i < gestureNode.ChildrenProperties.Count; i++)
            {
                UPropertyTreeViewEntry child = gestureNode.ChildrenProperties[i];
                int rank = GetGestureAnimationDisplayRank(child.Property);
                if (rank >= 0)
                {
                    groupEntries.Add((i, rank, child));
                }
            }

            if (groupEntries.Count < 2)
            {
                return;
            }

            List<UPropertyTreeViewEntry> orderedNodes = groupEntries
                .OrderBy(entry => entry.Rank)
                .ThenBy(entry => entry.Index)
                .Select(entry => entry.Node)
                .ToList();

            bool changed = false;
            for (int i = 0; i < groupEntries.Count; i++)
            {
                if (!ReferenceEquals(groupEntries[i].Node, orderedNodes[i]))
                {
                    changed = true;
                    break;
                }
            }

            if (!changed)
            {
                return;
            }

            var updatedChildren = gestureNode.ChildrenProperties.ToList();
            for (int i = 0; i < groupEntries.Count; i++)
            {
                updatedChildren[groupEntries[i].Index] = orderedNodes[i];
            }

            gestureNode.ChildrenProperties.ReplaceAll(updatedChildren);
        }

        private void QueuePropertyDataReload(ExportEntry export)
        {
            pendingPropertyDataReload?.Abort();
            pendingPropertyDataReload = Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                pendingPropertyDataReload = null;
                if (CurrentLoadedExport?.FileRef == export.FileRef && CurrentLoadedExport.UIndex == export.UIndex)
                {
                    LoadExport(export);
                }
            }));
        }

        /// <summary>
        /// Converts a value of a property into a more human readable string.
        /// This is for IntProperty.
        /// </summary>
        /// <param name="name">Name of the property</param>
        /// <param name="value">Value of the property to transform</param>
        /// <param name="export">export the property belongs to</param>
        /// <returns></returns>
        private static string IntToString(NameReference name, int value, ExportEntry export, bool useAssetDatabaseOwnerFriendlyNames = false, OwnerFriendlyNameDisplayContext ownerDisplayContext = null)
        {
            if (useAssetDatabaseOwnerFriendlyNames
                && export.ClassName == "BioConversation"
                && name.Name is "nSpeakerIndex" or "nListenerIndex")
            {
                return ConversationOwnerFriendlyNameResolver.GetConversationSpeakerDisplay(
                    export,
                    value,
                    ownerDisplayContext?.ConversationSpeakers,
                    ownerDisplayContext?.ConversationOwnerDisplayName) ?? "";
            }

            switch (export.ClassName)
            {
                case "CoverLink":
                    switch (name)
                    {
                        case "PackedProperties_CoverPairRefAndDynamicInfo": // FireLink in ME3/LE3
                            {
                                var dynamicLinkInfoIndex = (value & 0xFFFF0000) >> 16;
                                var covRefIdx = value & 0x0000FFFF;

                                var level = GetCachedPersistentLevel(export.FileRef, ownerDisplayContext);
                                if (level != null && covRefIdx >= 0 && covRefIdx < level.CoverIndexPairs.Count)
                                {
                                    var cover = level.CoverIndexPairs[covRefIdx];
                                    int coverIndexIdx = (int)cover.CoverIndexIdx;
                                    if (coverIndexIdx >= 0 && coverIndexIdx < level.CoverLinkRefs.Count)
                                    {
                                        var coverRef = level.CoverLinkRefs[coverIndexIdx];
                                        if (coverRef > 0 && export.FileRef.TryGetUExport(coverRef, out var coverExport))
                                        {
                                            return $"Cover Reference: {coverExport.ObjectName.Instanced} slot {cover.SlotIdx}, DynamicLinkInfoIndex: {dynamicLinkInfoIndex}";
                                        }
                                        if (coverRef <= 0 && coverIndexIdx < level.CrossLevelCoverGuidRefs.Count)
                                        {
                                            // It's likely a cross level reference.
                                            var coverRefGuid = level.CrossLevelCoverGuidRefs[coverIndexIdx];
                                            if (coverRefGuid != Guid.Empty)
                                            {
                                                return $"Cross Level Cover Reference: {coverRefGuid} slot {cover.SlotIdx}, DynamicLinkInfoIndex: {dynamicLinkInfoIndex}";
                                            }
                                        }
                                    }
                                }

                                return $"INVALID COVREF {covRefIdx}";
                            }
                        case "ExposedCoverPackedProperties":
                            {
                                var exposedScale = (value & 0xFFFF0000) >> 16;
                                var covRefIdx = value & 0x0000FFFF;

                                var level = GetCachedPersistentLevel(export.FileRef, ownerDisplayContext);
                                if (level != null && covRefIdx >= 0 && covRefIdx < level.CoverIndexPairs.Count)
                                {
                                    var cover = level.CoverIndexPairs[covRefIdx];
                                    int coverIndexIdx = (int)cover.CoverIndexIdx;
                                    if (coverIndexIdx >= 0 && coverIndexIdx < level.CoverLinkRefs.Count)
                                    {
                                        var coverLinkRef = level.CoverLinkRefs[coverIndexIdx];
                                        if (coverLinkRef > 0 && export.FileRef.TryGetUExport(coverLinkRef, out var coverExport))
                                        {
                                            return $"Cover Reference: {coverExport.ObjectName.Instanced} slot {cover.SlotIdx}, ExposureScale: {exposedScale}";
                                        }
                                        else
                                        {
                                            // Not entirely sure what this means. Value is 0, this is not import or export.
                                            return $"Cover Reference: <Null>, slot {cover.SlotIdx}, ExposureScale: {exposedScale}";
                                        }
                                    }
                                }

                                return $"INVALID COVREF {covRefIdx}, Exposure level: {exposedScale}";
                            }
                        case "DangerCoverPackedProperties":
                            {
                                var dangerCost = (value & 0xFFFF0000) >> 16;
                                var navRefIdx = value & 0x0000FFFF;

                                var level = GetCachedPersistentLevel(export.FileRef, ownerDisplayContext);
                                if (level != null && navRefIdx >= 0 && navRefIdx < level.NavRefs.Count)
                                {
                                    var navRef = level.NavRefs[navRefIdx];
                                    if (navRef > 0 && export.FileRef.TryGetUExport(navRef, out var navExport))
                                    {
                                        return $"Nav Reference: {navExport.ObjectName.Instanced}, Danger cost: {dangerCost}";
                                    }
                                    else
                                    {
                                        return $"Nav Reference: <Null>, Danger cost: {dangerCost}";
                                    }
                                }

                                return $"INVALID Nav {navRefIdx}, Danger cost: {dangerCost}";
                            }
                    }

                    break;
                case "WwiseEvent":
                case "WwiseBank":
                case "WwiseStream":
                    switch (name)
                    {
                        case "Id":
                            return $"(0x{value:X8})";
                    }

                    break;
                case "BioSeqVar_StoryManagerStateId":
                case "BioSeqVar_StoryManagerBool":
                case "BioSeqAct_PMCheckState":
                    if (name == "m_nIndex") return PlotDatabases.FindPlotBoolPathByID(value, export.Game);
                    break;
                case "BioSeqVar_StoryManagerInt":
                    if (name == "m_nIndex") return PlotDatabases.FindPlotIntPathByID(value, export.Game);
                    break;
                case "BioSeqVar_StoryManagerFloat":
                    if (name == "m_nIndex") return PlotDatabases.FindPlotFloatPathByID(value, export.Game);
                    break;
                case "BioSeqAct_PMCheckConditional":
                    if (name == "m_nIndex") return PlotDatabases.FindPlotConditionalPathByID(value, export.Game);
                    break;
                case "BioSeqAct_PMExecuteConsequence":
                case "BioSeqAct_PMExecuteTransition":
                    if (name == "m_nIndex") return PlotDatabases.FindPlotTransitionPathByID(value, export.Game);
                    break;
                case "BioWorldInfo":
                    if (name == "Conditional") return PlotDatabases.FindPlotConditionalPathByID(value, export.Game);
                    break;
                case "SFXSceneShopNodePlotCheck":
                    if (name == "m_nIndex" && !export.IsDefaultObject)
                    {
                        ESFXSSPlotVarType type = export.GetProperty<EnumProperty>("VarType")
                            .GetEnumValOrDefault(ESFXSSPlotVarType.PlotVar_Unset);
                        switch (type)
                        {
                            case ESFXSSPlotVarType.PlotVar_Float:
                                {
                                    return PlotDatabases.FindPlotFloatPathByID(value, export.Game);
                                }
                            case ESFXSSPlotVarType.PlotVar_State:
                                {
                                    return PlotDatabases.FindPlotBoolPathByID(value, export.Game);
                                }
                            case ESFXSSPlotVarType.PlotVar_Int:
                                {
                                    return PlotDatabases.FindPlotIntPathByID(value, export.Game);
                                }
                            default: return "";
                        }
                    }

                    break;

            }

            if (IsTlkStringRefPropertyName(name))
            {
                return TLKManagerWPF.GlobalFindStrRefbyID(value, export.FileRef.Game, export.FileRef);
            }
            return "";
        }

        private static Level GetCachedPersistentLevel(IMEPackage package, OwnerFriendlyNameDisplayContext context)
        {
            if (context != null && context.PersistentLevelResolved)
            {
                return context.CachedPersistentLevel;
            }

            Level level = null;
            if (package?.FindExport("TheWorld.PersistentLevel") is { } levelExport)
            {
                try
                {
                    level = ObjectBinary.From<Level>(levelExport);
                }
                catch
                {
                    level = null;
                }
            }

            if (context != null)
            {
                context.CachedPersistentLevel = level;
                context.PersistentLevelResolved = true;
            }

            return level;
        }

        private static PackageLightGuidIndex GetOrCreateLightGuidIndex(IMEPackage package, OwnerFriendlyNameDisplayContext context)
        {
            if (context is not null)
            {
                return context.LightGuidIndex ??= PackageLightGuidIndex.Build(package);
            }

            return PackageLightGuidIndex.Build(package);
        }

        private static string GetCachedExportToString(ExportEntry exportEntry, bool useAssetDatabaseOwnerFriendlyNames, OwnerFriendlyNameDisplayContext context)
        {
            if (exportEntry.ClassName == "BioConversation" && !useAssetDatabaseOwnerFriendlyNames)
            {
                return string.Empty;
            }

            if (context != null && context.ExportToStringCache.TryGetValue(exportEntry.UIndex, out string cached))
            {
                return cached;
            }

            string result = ExportToString(exportEntry);
            if (context != null)
            {
                context.ExportToStringCache[exportEntry.UIndex] = result;
            }

            return result;
        }

        private static string ExportToString(ExportEntry exportEntry)
        {
            switch (exportEntry.ClassName)
            {
                case "LevelStreamingKismet":
                    {
                        NameProperty prop = exportEntry.GetProperty<NameProperty>("PackageName");
                        return string.IsNullOrWhiteSpace(prop?.Value.Name) || prop.Value.Name.Equals("None", StringComparison.OrdinalIgnoreCase)
                            ? ""
                            : $"({prop.Value.Instanced})";
                    }
                case "StaticMesh":
                case "FracturedStaticMesh":
                    {
                        string collision = StaticMeshCollisionHelper.GetCollisionSubtitle(exportEntry);
                        return string.IsNullOrEmpty(collision) ? "" : $"({collision})";
                    }
                case "StaticMeshComponent":
                    {
                        ObjectProperty smprop = exportEntry.GetProperty<ObjectProperty>("StaticMesh");
                        if (smprop != null)
                        {
                            IEntry smEntry = exportEntry.FileRef.GetEntry(smprop.Value);
                            if (smEntry != null)
                            {
                                string collision = smEntry is ExportEntry smExport
                                    ? StaticMeshCollisionHelper.GetCollisionSubtitle(smExport)
                                    : null;
                                return collision is not null
                                    ? $"({smEntry.ObjectName.Instanced}) ({collision})"
                                    : $"({smEntry.ObjectName.Instanced})";
                            }
                        }
                        return "";
                    }
                case "LensFlareComponent":
                case "ParticleSystemComponent":
                    {
                        ObjectProperty smprop = exportEntry.GetProperty<ObjectProperty>("Template");
                        if (smprop != null)
                        {
                            IEntry smEntry = exportEntry.FileRef.GetEntry(smprop.Value);
                            if (smEntry != null)
                            {
                                return $"({smEntry.ObjectName.Instanced})";
                            }
                        }
                        return "";
                    }
                case "DecalComponent":
                    {
                        ObjectProperty smprop = exportEntry.GetProperty<ObjectProperty>("DecalMaterial");
                        if (smprop != null)
                        {
                            IEntry smEntry = exportEntry.FileRef.GetEntry(smprop.Value);
                            if (smEntry != null)
                            {
                                return $"({smEntry.ObjectName.Instanced})";
                            }
                        }
                        return "";
                    }
                case "AnimNodeSequence":
                case "BioAnimNodeSequence":
                    {
                        NameProperty prop = exportEntry.GetProperty<NameProperty>("AnimSeqName");
                        return $"({prop?.Value.Instanced ?? "No Name"})";
                    }
                case "BioConversation":
                    {
                        var ownerDisplay = ConversationOwnerFriendlyNameResolver.GetConversationOwnerDisplayName(exportEntry);
                        return ownerDisplay == "owner" ? string.Empty : $"({ownerDisplay})";
                    }
            }

            if (StaticMeshDisplayNameResolver.ResolveStaticMeshEntry(exportEntry) is { } staticMesh)
            {
                string collision = staticMesh is ExportEntry smExport
                    ? StaticMeshCollisionHelper.GetCollisionSubtitle(smExport)
                    : null;
                return collision is not null
                    ? $"({staticMesh.ObjectName.Instanced}) ({collision})"
                    : $"({staticMesh.ObjectName.Instanced})";
            }

            return "";
        }

        #endregion

        private void hb1_SelectionChanged(object sender, EventArgs e)
        {
            if (Interpreter_Hexbox?.ByteProvider is not ReadOptimizedByteProvider byteProvider)
            {
                return;
            }

            int start = (int)Interpreter_Hexbox.SelectionStart;
            int len = (int)Interpreter_Hexbox.SelectionLength;
            int size = (int)byteProvider.Length;

            var currentData = byteProvider.Span;
            try
            {
                if (start != -1 && start < size)
                {
                    string s = $"Byte: {currentData[start]}"; //if selection is same as size this will crash.
                    if (start <= currentData.Length - 4)
                    {
                        int val = EndianReader.ToInt32(currentData, start, Pcc.Endian);
                        s += $", Int: {val}";
                        s += $", Float: {EndianReader.ToSingle(currentData, start, Pcc.Endian)}";
                        if (Pcc.IsName(val))
                        {
                            s += $", Name: {Pcc.GetNameEntry(val)}";
                        }
                        if (Pcc.GetEntry(val) is ExportEntry exp)
                        {
                            s += $", Export: {exp.ObjectName.Instanced}";
                        }
                        else if (Pcc.GetEntry(val) is ImportEntry imp)
                        {
                            s += $", Import: {imp.ObjectName.Instanced}";
                        }
                    }
                    s += $" | Start=0x{start:X8} ";
                    if (len > 0)
                    {
                        s += $"Length=0x{len:X8} ";
                        s += $"End=0x{start + len - 1:X8}";
                    }
                    StatusBar_LeftMostText.Text = s;
                }
                else
                {
                    StatusBar_LeftMostText.Text = "Nothing Selected";
                }
            }
            catch (Exception)
            {
                // ignored
            }
        }

        public void ToggleHexbox()
        {
            if (HideHexBox)
            {
                Settings.PackageEditor_HideInterpreterHexBox = HideHexBox = false;
            }
            else
            {
                Settings.PackageEditor_HideInterpreterHexBox = HideHexBox = true;
                ToggleHexbox_Button.Visibility = Visibility.Visible;
            }
        }

        public void ToggleTopSelector()
        {
            Settings.Interpreter_HideTopSelector = HideTopSelector = !HideTopSelector;
        }

        private void Interpreter_TreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            // This runs in a delegate due to how multithread bubble-up items work with treeview.
            // Without this delegate, the item selected will randomly be a parent item instead.
            // From https://www.codeproject.com/Tips/208896/WPF-TreeView-SelectedItemChanged-called-twice
            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => UpdateHexboxPosition(e.NewValue as UPropertyTreeViewEntry)));
            ApplySelectedTreeItem((UPropertyTreeViewEntry)e.NewValue);
        }

        private void ApplySelectedTreeItem(UPropertyTreeViewEntry newSelectedItem)
        {
            UpdateEditorSelection(newSelectedItem);
            SelectedItem = newSelectedItem;
            Value_ComboBox.ToolTip = "Value for this property";
            Value_ComboBox.IsReadOnly = false;
            Value_ComboBox.IsEditable = false;
            Value_ComboBox.ItemTemplate = null;
            TextSearch.SetTextPath(Value_ComboBox, string.Empty);
            //list of visible elements for editing
            var SupportedEditorSetElements = new List<FrameworkElement>();
            if (newSelectedItem?.Property != null)
            {
                switch (newSelectedItem.Property)
                {
                    case IntProperty ip:
                        Value_TextBox.Text = ip.Value.ToString();
                        SupportedEditorSetElements.Add(Value_TextBox);
                        if (newSelectedItem.UPParent?.Property is StructProperty { StructType: "Rotator" })
                        {
                            //we support editing rotators as degrees. We will preview the raw value and enter data in degrees instead.
                            SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                            Value_TextBox.Text = $"{ip.Value.UnrealRotationUnitsToDegrees():0.0######}";
                            ParsedValue_TextBlock.Text = $"{ip.Value} (raw value)"; //raw
                        }
                        break;
                    case FloatProperty fp:
                        Value_TextBox.Text = fp.Value.ToString();
                        SupportedEditorSetElements.Add(Value_TextBox);
                        break;
                    case StrProperty strp:
                        Value_TextBox.Text = strp.Value;
                        SupportedEditorSetElements.Add(Value_TextBox);
                        break;
                    case BoolProperty bp:
                        {
                            SupportedEditorSetElements.Add(Value_ComboBox);
                            var values = new List<string> { "True", "False" };
                            Value_ComboBox.IsEditable = false;
                            Value_ComboBox.ItemsSource = values;
                            Value_ComboBox.SelectedIndex = bp.Value ? 0 : 1; //true : false
                        }
                        break;
                    case ObjectProperty op:
                        UpdateObjectComboBoxOptions(op, newSelectedItem);
                        SetObjectPropertyEditorSelection(op.Value);
                        SupportedEditorSetElements.Add(ObjectValueDisplayTextBox);
                        SupportedEditorSetElements.Add(ObjectValuePickButton);
                        SupportedEditorSetElements.Add(ObjectValueIndexTextBox);

                        // This is old implementation: Switched over in nightly 07/23/2023
                        /*
                        Value_TextBox.Text = op.Value.ToString();
                        UpdateParsedEditorValue(newSelectedItem);
                        SupportedEditorSetElements.Add(Value_TextBox);
                        SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                        */
                        break;
                    case DelegateProperty dp:
                        TextSearch.SetTextPath(Value_ComboBox, "Name");
                        Value_ComboBox.IsEditable = true;
                        Value_ComboBox.ItemsSource = GetOrCreateSharedNameChoices(Pcc);
                        Value_ComboBox.SelectedIndex = Pcc.findName(dp.Value.FunctionName.Name);
                        NameIndex_TextBox.Text = dp.Value.FunctionName.Number.ToString();

                        Value_TextBox.Text = dp.Value.ContainingObjectUIndex.ToString();
                        UpdateParsedEditorValue(newSelectedItem);
                        SupportedEditorSetElements.Add(Value_TextBox);
                        SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                        SupportedEditorSetElements.Add(Value_ComboBox);
                        SupportedEditorSetElements.Add(NameIndexPrefix_TextBlock);
                        SupportedEditorSetElements.Add(NameIndex_TextBox);
                        break;
                    case NameProperty np:
                        if (newSelectedItem.ShowMaterialParameterNamePicker)
                        {
                            TextSearch.SetTextPath(Value_ComboBox, "Instanced");
                            Value_ComboBox.IsEditable = false;
                            Value_ComboBox.ItemTemplate = (DataTemplate)FindResource("MaterialParameterNameTemplate");
                            Value_ComboBox.ItemsSource = newSelectedItem.MaterialParameterNames;
                            Value_ComboBox.SelectedItem = newSelectedItem.SelectedMaterialParameterName;
                            Value_ComboBox.ToolTip = newSelectedItem.MaterialParameterNamesStatus;
                            UpdateParsedEditorValue(newSelectedItem);
                            SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                        }
                        else if (newSelectedItem.ShowMeshBoneNamePicker)
                        {
                            TextSearch.SetTextPath(Value_ComboBox, "Instanced");
                            Value_ComboBox.IsEditable = false;
                            Value_ComboBox.ItemTemplate = (DataTemplate)FindResource("MaterialParameterNameTemplate");
                            Value_ComboBox.ItemsSource = newSelectedItem.InlineMeshBoneNameChoices;
                            Value_ComboBox.SelectedItem = newSelectedItem.SelectedMeshBoneName;
                            Value_ComboBox.ToolTip = newSelectedItem.InlineMeshBoneNameToolTip;
                            UpdateParsedEditorValue(newSelectedItem);
                            SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                        }
                        else if (IsStageSpecificCameraNameProperty(np))
                        {
                            List<NameReference> stageBoneNames = GetStageSpecificCameraNames(np).ToList();
                            TextSearch.SetTextPath(Value_ComboBox, "Name");
                            Value_ComboBox.IsEditable = false;
                            Value_ComboBox.ItemsSource = stageBoneNames;
                            Value_ComboBox.SelectedIndex = stageBoneNames.IndexOf(np.Value);
                            NameIndex_TextBox.Text = np.Value.Number.ToString(CultureInfo.InvariantCulture);
                            Value_ComboBox.ToolTip = stageSpecificCameraNamesResolved
                                ? "Camera-list bones resolved from the BioStage in the matching non-localized PCC."
                                : stageSpecificCameraNamesResolutionMessage ??
                                  "The matching BioStage bones could not be resolved.";

                            SupportedEditorSetElements.Add(NameIndexPrefix_TextBlock);
                            SupportedEditorSetElements.Add(NameIndex_TextBox);
                        }
                        else
                        {
                            TextSearch.SetTextPath(Value_ComboBox, "Name");
                            Value_ComboBox.IsEditable = true;

                            Value_ComboBox.ItemsSource = GetOrCreateSharedNameChoices(Pcc);
                            Value_ComboBox.SelectedIndex = Pcc.findName(np.Value.Name);
                            NameIndex_TextBox.Text = np.Value.Number.ToString();

                            SupportedEditorSetElements.Add(NameIndexPrefix_TextBlock);
                            SupportedEditorSetElements.Add(NameIndex_TextBox);
                        }

                        SupportedEditorSetElements.Add(Value_ComboBox);
                        break;
                    case EnumProperty ep:
                        {
                            SupportedEditorSetElements.Add(Value_ComboBox);
                            List<NameReference> values = GlobalUnrealObjectInfo.GetEnumValues(Pcc.Game, ep.EnumType, true) ?? [];
                            Value_ComboBox.IsEditable = false;
                            Value_ComboBox.ItemsSource = values;
                            int indexSelected = values.IndexOf(ep.Value);
                            Value_ComboBox.SelectedIndex = indexSelected;
                        }
                        break;
                    case ByteProperty bp:
                        Value_TextBox.Text = bp.Value.ToString();
                        SupportedEditorSetElements.Add(Value_TextBox);
                        break;
                    case BioMask4Property b4p:
                        Value_TextBox.Text = b4p.Value.ToString();
                        SupportedEditorSetElements.Add(Value_TextBox);
                        break;
                    case StringRefProperty strrefp:
                        Value_TextBox.Text = strrefp.Value.ToString();
                        SupportedEditorSetElements.Add(Value_TextBox);
                        SupportedEditorSetElements.Add(ParsedValue_TextBlock);
                        UpdateParsedEditorValue(newSelectedItem);
                        break;
                }
            }

            Set_Button.Visibility = SupportedEditorSetElements.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            //Hide the non-used controls
            foreach (FrameworkElement fe in EditorSetElements)
            {
                fe.Visibility = SupportedEditorSetElements.Contains(fe) ? Visibility.Visible : Visibility.Collapsed;
            }

            UpdateTextureSidePane(newSelectedItem);
        }

        private bool IsStageSpecificCameraNameProperty(NameProperty property) =>
            CurrentLoadedExport?.IsA("BioEvtSysTrackSwitchCamera") == true
            && property.Name == "nmStageSpecificCam";

        private void Value_ComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SelectedItem?.Property is NameProperty nameProperty
                && IsStageSpecificCameraNameProperty(nameProperty)
                && Value_ComboBox.SelectedItem is NameReference selectedBone)
            {
                NameIndex_TextBox.Text = selectedBone.Number.ToString(CultureInfo.InvariantCulture);
            }
        }

        private IReadOnlyList<NameReference> GetStageSpecificCameraNames(NameProperty currentProperty)
        {
            if (!stageSpecificCameraNamesResolutionAttempted)
            {
                stageSpecificCameraNamesResolutionAttempted = true;
                if (StageBoneOriginResolver.TrySelectContext(Window.GetWindow(this), Pcc, CurrentLoadedExport, null,
                        out StageConversationContext context, out stageSpecificCameraNamesResolutionMessage,
                        "the switch-camera track"))
                {
                    using (context)
                    {
                        var names = new List<NameReference> { new("None") };
                        foreach (NameReference name in context.StageCameraNames)
                        {
                            if (!names.Contains(name))
                            {
                                names.Add(name);
                            }
                        }

                        stageSpecificCameraNames = names;
                        stageSpecificCameraNamesResolved = names.Count > 1;
                        if (!stageSpecificCameraNamesResolved)
                        {
                            stageSpecificCameraNamesResolutionMessage =
                                $"No camera-list entries matching RefSkeleton bones were resolved from '{context.Stage.InstancedFullPath}'.";
                        }
                    }
                }
            }

            var choices = stageSpecificCameraNames.ToList();
            if (choices.Count == 0)
            {
                choices.Add(new NameReference("None"));
            }
            if (!choices.Contains(currentProperty.Value))
            {
                choices.Add(currentProperty.Value);
            }
            return choices;
        }

        private void UpdateEditorSelection(UPropertyTreeViewEntry selectedItem)
        {
            if (ReferenceEquals(_editorSelectedNode, selectedItem))
            {
                return;
            }

            if (_editorSelectedNode != null)
            {
                _editorSelectedNode.IsEditorSelected = false;
            }

            _editorSelectedNode = selectedItem;
            if (_editorSelectedNode != null)
            {
                _editorSelectedNode.IsEditorSelected = true;
            }
        }

        private void LinkedNodePanel_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: UPropertyTreeViewEntry { LinkedNode: not null } ownerNode })
            {
                ApplySelectedTreeItem(ownerNode.LinkedNode);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => UpdateHexboxPosition(ownerNode.LinkedNode)));
                BeginInlineEditOrToggleBool(ownerNode.LinkedNode, e);
                e.Handled = true;
            }
        }

        private void PropertyItem_PrimarySelectionBorder_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: UPropertyTreeViewEntry node })
            {
                BeginInlineEditOrToggleBool(node, e);
            }
        }

        private void BeginInlineEditOrToggleBool(UPropertyTreeViewEntry node, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || node?.Property is null)
            {
                return;
            }

            switch (node.Property)
            {
                case BoolProperty boolProperty:
                    boolProperty.Value = !boolProperty.Value;
                    node.EditableValue = boolProperty.Value.ToString();
                    if (ReferenceEquals(node, SelectedItem))
                    {
                        ApplySelectedTreeItem(node);
                    }
                    WriteCurrentLoadedProperties(reloadPropertyData: false, editedNode: node);
                    e.Handled = true;
                    break;
                case StrProperty when node.ShowEditableTextBlock && node.EditableType:
                    node.IsInlineEditing = true;
                    e.Handled = true;
                    break;
            }
        }

        private void SecondLinkedNodePanel_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: UPropertyTreeViewEntry { SecondLinkedNode: not null } ownerNode })
            {
                ApplySelectedTreeItem(ownerNode.SecondLinkedNode);
                Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() => UpdateHexboxPosition(ownerNode.SecondLinkedNode)));
                BeginInlineEditOrToggleBool(ownerNode.SecondLinkedNode, e);
                e.Handled = true;
            }
        }

        /// <summary>
        /// Updates the available object picker choices based on the property
        /// </summary>
        /// <param name="op"></param>
        /// <param name="uPropertyTreeViewEntry"></param>
        private void UpdateObjectComboBoxOptions(ObjectProperty op, UPropertyTreeViewEntry uPropertyTreeViewEntry)
        {
            // Find if this is contained in a struct; we use that for property type parsing, 
            // otherwise just use the class itself
            string containingClassOrStructName = CurrentLoadedExport.ClassName; // Default
            var parentProperty = uPropertyTreeViewEntry.UPParent;
            while (parentProperty != null && parentProperty.Property != null)
            {
                if (parentProperty.Property is StructProperty sp)
                {
                    containingClassOrStructName = sp.StructType;
                    break;
                }
                else if (parentProperty.Property is ArrayPropertyBase apb)
                {
                    containingClassOrStructName = apb.Reference;
                }

                parentProperty = parentProperty.UPParent;
            }

            var expectedType = GlobalUnrealObjectInfo.GetExpectedClassTypeForObjectProperty(CurrentLoadedExport, op, containingClassOrStructName, uPropertyTreeViewEntry.UPParent?.Property);
            CurrentObjectPropertyChoices = MakeAllEntriesList(expectedType, exactTypeOnly: ShouldUseExactObjectTypeSelection(op, expectedType));
        }

        private ExportEntry GetCurrentSequence()
        {
            return CurrentLoadedExport.IsA("Sequence")
                ? CurrentLoadedExport
                : CurrentLoadedExport.GetProperty<ObjectProperty>("ParentSequence")?.ResolveToEntry(Pcc) as ExportEntry;
        }

        private static bool ShouldUseExactObjectTypeSelection(ObjectProperty objectProperty, string expectedType)
        {
            return string.Equals(objectProperty?.Name.Name, "ParentSequence", StringComparison.Ordinal)
                   && string.Equals(expectedType, "Sequence", StringComparison.Ordinal);
        }

        private void SetObjectPropertyEditorSelection(int uIndex)
        {
            SyncingObjectPropertyEditor = true;
            try
            {
                ObjectValueIndexTextBox.Text = uIndex.ToString();
            }
            finally
            {
                SyncingObjectPropertyEditor = false;
            }

            UpdateObjectPropertyDisplayText();
            UpdateParsedEditorValue();
        }

        private bool TryFindObjectComboBoxItem(int uIndex, out object matchedItem)
        {
            matchedItem = null;
            if (CurrentObjectPropertyChoices is not IEnumerable items)
            {
                return false;
            }

            foreach (object item in items)
            {
                switch (item)
                {
                    case IEntry entry when entry.UIndex == uIndex:
                        matchedItem = item;
                        return true;
                    case ZeroUIndexClassEntry when uIndex == 0:
                        matchedItem = item;
                        return true;
                }
            }

            return false;
        }

        private bool TryGetObjectPropertyEditorSelection(out int uIndex, out IEntry entry, out object matchedItem, out string errorMessage)
            => TryGetObjectPropertyEditorSelection(ObjectValueIndexTextBox.Text, out uIndex, out entry, out matchedItem, out errorMessage);

        private bool TryGetObjectPropertyEditorSelection(string objectIndexText, out int uIndex, out IEntry entry, out object matchedItem, out string errorMessage)
        {
            entry = null;
            matchedItem = null;
            if (!int.TryParse(objectIndexText, out uIndex))
            {
                errorMessage = "Invalid value";
                return false;
            }

            if (uIndex == 0)
            {
                if (!TryFindObjectComboBoxItem(0, out matchedItem))
                {
                    errorMessage = "Null is not valid for this object property";
                    return false;
                }

                errorMessage = null;
                return true;
            }

            entry = Pcc.GetEntry(uIndex);
            if (entry == null)
            {
                errorMessage = "Index out of bounds of entry list";
                return false;
            }

            if (!TryFindObjectComboBoxItem(uIndex, out matchedItem))
            {
                errorMessage = $"{entry.InstancedFullPath} is not valid for this object property";
                return false;
            }

            errorMessage = null;
            return true;
        }

        private void UpdateObjectPropertyDisplayText()
        {
            if (ObjectValueDisplayTextBox == null)
            {
                return;
            }

            ObjectValueDisplayTextBox.Text = GetObjectPropertyDisplayText(ObjectValueIndexTextBox?.Text);
        }

        private static void UpdateInlineObjectPropertyDisplayText(UPropertyTreeViewEntry node, string displayText)
        {
            if (node != null)
            {
                node.InlineObjectDisplayValue = displayText;
            }
        }

        private string GetObjectPropertyDisplayText(string objectIndexText)
        {
            if (!int.TryParse(objectIndexText, out int uIndex))
            {
                return "Invalid value";
            }

            if (uIndex == 0)
            {
                return "0 Null";
            }

            IEntry entry = Pcc?.GetEntry(uIndex);
            if (entry == null)
            {
                return "Index out of bounds of entry list";
            }

            string displayPath = UseAssetDatabaseOwnerFriendlyNames
                ? ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(entry)
                : entry.InstancedFullPath;
            return $"{uIndex} {displayPath}";
        }

        private void PickObjectPropertyValue()
            => PickObjectPropertyValue(SelectedItem);

        private void PickObjectPropertyValue(UPropertyTreeViewEntry targetNode, bool commitInlineSelection = false)
        {
            if (targetNode?.Property is not ObjectProperty objectProperty || CurrentLoadedExport == null || Pcc == null)
            {
                return;
            }

            if (!commitInlineSelection)
            {
                ApplySelectedTreeItem(targetNode);
            }
            UpdateObjectComboBoxOptions(objectProperty, targetNode);

            HashSet<int> allowedEntryUIndexes = [.. CurrentObjectPropertyChoices.OfType<IEntry>().Select(entry => entry.UIndex)];
            ExportEntry currentSequence = FilterLinkedOpSelectionToCurrentSequenceByDefault
                                          && objectProperty.Name == "LinkedOp"
                ? GetCurrentSequence()
                : null;
            HashSet<int> currentSequenceObjectUIndexes = currentSequence is null
                ? null
                : [.. currentSequence.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects")?
                    .Select(sequenceObject => sequenceObject.Value) ?? []];
            bool showTexturePreview = targetNode.UPParent?.Property is StructProperty
            {
                StructType: "TextureParameterValue" or "TextureParameter"
            };
            object defaultItem = showTexturePreview
                ? objectProperty.Value == 0 ? "0 Null" : Pcc.GetEntry(objectProperty.Value)
                : null;
            var (selectedNull, selectedEntry) = EntrySelector.GetEntryWithNoOption<IEntry>(
                Window.GetWindow(this),
                Pcc,
                $"Select an object reference for {targetNode.DisplayName}.",
                predicate: entry => allowedEntryUIndexes.Contains(entry.UIndex),
                defaultItem: defaultItem,
                selectLastItemByDefault: true,
                noOptionLabel: "0 Null",
                initialFilterPredicate: currentSequenceObjectUIndexes is null
                    ? null
                    : entry => currentSequenceObjectUIndexes.Contains(entry.UIndex),
                showAllEntriesOptionLabel: "Show full LinkedOp list",
                sequencePreview: currentSequence,
                texturePreview: showTexturePreview,
                meshPreview: targetNode.AssetReferenceClass is "SkeletalMesh" or "StaticMesh");

            if (!selectedNull && selectedEntry == null)
            {
                return;
            }

            int selectedIndex = selectedNull ? 0 : selectedEntry.UIndex;
            if (ReferenceEquals(targetNode, SelectedItem))
            {
                SetObjectPropertyEditorSelection(selectedIndex);
            }

            targetNode.InlineObjectIndexValue = selectedIndex.ToString();
            UpdateInlineObjectPropertyDisplayText(targetNode, GetObjectPropertyDisplayText(targetNode.InlineObjectIndexValue));

            if (commitInlineSelection)
            {
                TryCommitInlineEditor(targetNode);
            }
        }

        private List<object> MakeAllEntriesList(string onlyOfType = null, bool exactTypeOnly = false)
        {
            var allEntriesNew = new List<object>();
            ImportEntry imp = null;

            #region Imports

            for (int i = CurrentLoadedExport.FileRef.Imports.Count - 1; i >= 0; i--)
            {
                imp = CurrentLoadedExport.FileRef.Imports[i];
                if (onlyOfType != null)
                {
                    if (exactTypeOnly)
                    {
                        if (imp.ClassName == onlyOfType)
                        {
                            allEntriesNew.Add(imp);
                        }

                        continue;
                    }

                    if (imp.IsClass)
                    {
                        if ((onlyOfType == @"Class" && imp.ClassName == @"Class") || imp.ClassName == onlyOfType || imp.InheritsFrom(onlyOfType))
                        {
                            allEntriesNew.Add(imp);
                            continue;
                        }
                    }
                    else if (imp.IsA(onlyOfType))
                    {
                        allEntriesNew.Add(imp);
                        continue;
                    }
                }
                else
                {
                    allEntriesNew.Add(imp);
                }
            }

            #endregion
            allEntriesNew.Add(ZeroUIndexClassEntry.Instance);

            #region Exports
            foreach (ExportEntry exp in CurrentLoadedExport.FileRef.Exports)
            {
                if (onlyOfType != null)
                {
                    if (exactTypeOnly)
                    {
                        if (exp.ClassName == onlyOfType)
                        {
                            allEntriesNew.Add(exp);
                        }

                        continue;
                    }

                    if (exp.IsClass)
                    {
                        if (onlyOfType == @"Class" || exp.InheritsFrom(onlyOfType))
                        {
                            allEntriesNew.Add(exp);
                            continue;
                        }
                    }
                    else if (exp.IsA(onlyOfType))
                    {
                        allEntriesNew.Add(exp);
                        continue;
                    }
                }
                else
                {
                    allEntriesNew.Add(exp);
                }
            }
            #endregion
            return allEntriesNew;
        }

        private void UpdateParsedEditorValue(UPropertyTreeViewEntry treeViewEntry = null)
        {
            UPropertyTreeViewEntry tvi = treeViewEntry ?? SelectedItem;
            if (tvi?.Property != null)
            {
                switch (tvi.Property)
                {
                    case IntProperty _:
                        if (tvi.UPParent?.Property is StructProperty property && property.StructType == "Rotator")
                        {
                            //yes it is a float - we convert raw value to floating point degrees so we use float to raw int
                            if (TryParseFiniteFloat(Value_TextBox.Text, out float degrees))
                            {
                                ParsedValue_TextBlock.Text = $"{degrees.DegreesToUnrealRotationUnits()} (raw value)";
                            }
                            else
                            {
                                ParsedValue_TextBlock.Text = "Invalid value";
                            }
                        }
                        break;
                    case DelegateProperty _:
                        {
                            if (int.TryParse(Value_TextBox.Text, out int index))
                            {
                                if (index == 0)
                                {
                                    ParsedValue_TextBlock.Text = "Null";
                                }
                                else
                                {
                                    var entry = Pcc.GetEntry(index);
                                    if (entry != null)
                                    {
                                        ParsedValue_TextBlock.Text = UseAssetDatabaseOwnerFriendlyNames
                                            ? ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(entry)
                                            : entry.InstancedFullPath;
                                    }
                                    else
                                    {
                                        ParsedValue_TextBlock.Text = "Index out of bounds of entry list";
                                    }
                                }
                            }
                            else
                            {
                                ParsedValue_TextBlock.Text = "Invalid value";
                            }
                        }
                        break;
                    case ObjectProperty _:
                        {
                            if (TryGetObjectPropertyEditorSelection(out int index, out var entry, out _, out string errorMessage))
                            {
                                ParsedValue_TextBlock.Text = index == 0
                                    ? "Null"
                                    : (UseAssetDatabaseOwnerFriendlyNames
                                        ? ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(entry)
                                        : entry.InstancedFullPath);
                            }
                            else
                            {
                                ParsedValue_TextBlock.Text = errorMessage;
                            }
                        }
                        break;
                    case StringRefProperty _:
                        {
                            if (int.TryParse(Value_TextBox.Text, out int index))
                            {
                                string str = TLKManagerWPF.GlobalFindStrRefbyID(index, CurrentLoadedExport.FileRef.Game, CurrentLoadedExport.FileRef);
                                str = str?.Replace("\n", "[\\n]");
                                if (str?.Length > 82)
                                {
                                    str = str.Substring(0, 80) + "...";
                                }
                                ParsedValue_TextBlock.Text = str?.Replace(Environment.NewLine, "[\\n]");
                            }
                            else
                            {
                                ParsedValue_TextBlock.Text = "Invalid value";
                            }
                        }
                        break;
                    case NameProperty name when tvi.ShowMaterialParameterNamePicker || tvi.ShowMeshBoneNamePicker:
                        ParsedValue_TextBlock.Text = name.Value.Instanced;
                        break;
                    case NameProperty _:
                        {
                            if (int.TryParse(Value_TextBox.Text, out int index) && int.TryParse(NameIndex_TextBox.Text, out int number))
                            {
                                if (index >= 0 && index < Pcc.Names.Count)
                                {
                                    //ParsedValue_TextBlock.Text = Pcc.getNameEntry(index) + "_" + number;
                                }
                                else
                                {
                                    ParsedValue_TextBlock.Text = "Name index out of range";
                                }
                            }
                            else
                            {
                                ParsedValue_TextBlock.Text = "Invalid value(s)";
                            }
                        }
                        break;
                }
            }
        }

        private void UpdateHexboxPosition(UPropertyTreeViewEntry newSelectedItem)
        {
            if (newSelectedItem?.Property != null
                && Interpreter_Hexbox != null
                && CurrentLoadedExport != null
                && Pcc != null
                && ReferenceEquals(newSelectedItem.AttachedExport, CurrentLoadedExport))
            {
                var hexPos = newSelectedItem.Property.ValueOffset;
                Interpreter_Hexbox.SelectionStart = hexPos;
                Interpreter_Hexbox.SelectionLength = 1; //maybe change

                Interpreter_Hexbox.UnhighlightAll();

                if (CurrentLoadedExport?.ClassName != "Class")
                {
                    if (newSelectedItem.Property is StructProperty structProp)
                    {
                        //New selected property is struct property

                        switch (newSelectedItem.UPParent.Property)
                        {
                            //If we are in an array
                            /* || newSelectedItem.Parent.Property is ArrayProperty<EnumProperty>*/
                            case ArrayProperty<StructProperty> _:
                                Interpreter_Hexbox.Highlight(structProp.StartOffset, structProp.GetLength(Pcc, true));
                                return;
                            case StructProperty structParentProp:
                                Interpreter_Hexbox.Highlight(structProp.StartOffset, structProp.GetLength(Pcc, structParentProp.IsImmutable));
                                return;
                            default:
                                Interpreter_Hexbox.Highlight(structProp.StartOffset, structProp.GetLength(Pcc));
                                break;
                        }
                    }
                    else if (newSelectedItem.Property is ArrayPropertyBase arrayProperty)
                    {
                        if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true })
                        {
                            Interpreter_Hexbox.Highlight(arrayProperty.StartOffset, arrayProperty.GetLength(Pcc, true));
                        }
                        else
                        {
                            Interpreter_Hexbox.Highlight(arrayProperty.StartOffset, arrayProperty.GetLength(Pcc));
                        }
                        return;
                    }

                    switch (newSelectedItem.Property)
                    {
                        //case NoneProperty np:
                        //    Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 4, 8);
                        //    return;
                        //case StructProperty sp:
                        //    break;
                        case ObjectProperty:
                        case FloatProperty:
                        case IntProperty:
                            {
                                switch (newSelectedItem.UPParent.Property)
                                {
                                    case StructProperty { IsImmutable: true }:
                                    case ArrayProperty<IntProperty>:
                                    case ArrayProperty<FloatProperty>:
                                    case ArrayProperty<ObjectProperty>:
                                        Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset, 4);
                                        return;
                                    default:
                                        Interpreter_Hexbox.Highlight(newSelectedItem.Property.StartOffset, newSelectedItem.Property.ValueOffset + 4 - newSelectedItem.Property.StartOffset);
                                        break;
                                }
                                break;
                            }
                        case EnumProperty ep:
                            {
                                switch (newSelectedItem.UPParent.Property)
                                {
                                    case StructProperty { IsImmutable: true }:
                                        Interpreter_Hexbox.Highlight(ep.ValueOffset, 8);
                                        return;
                                    case ArrayProperty<EnumProperty>:
                                        Interpreter_Hexbox.Highlight(ep.ValueOffset, 8);
                                        return;
                                    default:
                                        Interpreter_Hexbox.Highlight(ep.StartOffset, ep.GetLength(Pcc));
                                        return;
                                }
                            }
                        case ByteProperty bp:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<ByteProperty>)
                                {
                                    Interpreter_Hexbox.Highlight(bp.ValueOffset, 1);
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(bp.StartOffset, bp.GetLength(Pcc));
                                break;
                            }
                        case BioMask4Property b4p:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<BioMask4Property>)
                                {
                                    Interpreter_Hexbox.Highlight(b4p.ValueOffset, 1);
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(b4p.StartOffset, b4p.GetLength(Pcc));
                                break;
                            }
                        case StrProperty sp:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<StrProperty>)
                                {
                                    Interpreter_Hexbox.Highlight(sp.StartOffset, sp.GetLength(Pcc, true));
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(sp.StartOffset, sp.GetLength(Pcc));
                                break;
                            }
                        case BoolProperty boolp:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<BoolProperty>)
                                {
                                    Interpreter_Hexbox.Highlight(boolp.ValueOffset, 1);
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(boolp.StartOffset, boolp.GetLength(Pcc));
                                break;
                            }
                        case NameProperty np:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<NameProperty>)
                                {
                                    Interpreter_Hexbox.Highlight(np.ValueOffset, 8);
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(np.StartOffset, np.ValueOffset + 8 - np.StartOffset);
                                break;
                            }
                        case DelegateProperty dp:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<DelegateProperty>)
                                {
                                    Interpreter_Hexbox.Highlight(dp.ValueOffset, 12);
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(dp.StartOffset, dp.ValueOffset + 12 - dp.StartOffset);
                                break;
                            }
                        case StringRefProperty srefp:
                            {
                                if (newSelectedItem.UPParent.Property is StructProperty { IsImmutable: true } or ArrayProperty<StringRefProperty>)
                                {
                                    Interpreter_Hexbox.Highlight(srefp.ValueOffset, 4);
                                    return;
                                }
                                Interpreter_Hexbox.Highlight(srefp.StartOffset, srefp.GetLength(Pcc));
                            }
                            break;
                        case NoneProperty nonep:
                            Interpreter_Hexbox.Highlight(nonep.StartOffset, 8);
                            break;
                            //case EnumProperty ep:
                            //    Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 32, newSelectedItem.Property.GetLength(Pcc));
                            //    return;
                    }

                    //if (CurrentLoadedExport.ClassName != "Class")
                    //{
                    //    if (newSelectedItem.Property is StructProperty && newSelectedItem.Parent.Property is ArrayProperty<StructProperty> || newSelectedItem.Parent.Property is ArrayProperty<EnumProperty>)
                    //    {
                    //        Interpreter_Hexbox.Highlight(newSelectedItem.Property.StartOffset, newSelectedItem.Property.GetLength(Pcc, true));
                    //    }
                    //    else
                    //    {
                    //        Interpreter_Hexbox.Highlight(newSelectedItem.Property.StartOffset, newSelectedItem.Property.GetLength(Pcc));
                    //    }
                    //}
                    //else if (newSelectedItem.Parent.Property is ArrayProperty<IntProperty> || newSelectedItem.Parent.Property is ArrayProperty<FloatProperty> || newSelectedItem.Parent.Property is ArrayProperty<ObjectProperty>)
                    //{
                    //    Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset, 4);
                    //    return;
                    //}
                    //else if (newSelectedItem.Property is StructProperty)
                    //{
                    //    Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 40, newSelectedItem.Property.GetLength(Pcc));
                    //    return;
                    //}
                    //else
                    //{
                    //}
                    //array children
                    /*if (newSelectedItem.Parent.Property != null && newSelectedItem.Parent.Property.PropType == PropertyType.ArrayProperty)
                    {
                        if (newSelectedItem.Property is NameProperty np)
                        {
                            Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset, 8);
                        }
                        else
                        {
                            Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset, 4);
                        }
                        return;
                    }

                    else if (newSelectedItem.Parent.Property != null && newSelectedItem.Parent.Property.PropType == PropertyType.StructProperty)
                    {
                        //Determine if it is immutable or not, somehow.
                    }

                    else if (newSelectedItem.Property is StructProperty sp)
                    {
                        //struct size highlighting... not sure how to do this with this little info
                    }
                    else if (newSelectedItem.Property is NameProperty np)
                    {
                        Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 24, 32);
                    }
                    else if (newSelectedItem.Property is BoolProperty bp)
                    {
                        Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 24, 25);
                    }
                    else if (newSelectedItem.Parent.PropertyType != PropertyType.ArrayProperty.ToString())
                    {
                        Interpreter_Hexbox.Highlight(newSelectedItem.Property.ValueOffset - 24, 28);
                    }*/
                }
                Interpreter_Hexbox.Refresh();
            }
        }

        private void Interpreter_Loaded(object sender, RoutedEventArgs e)
        {
            QuickMetadata_AttachHostWindowEvents();
            SetHexboxByteProvider(Interpreter_Hexbox.ByteProvider as ReadOptimizedByteProvider ?? new ReadOptimizedByteProvider());

            Interpreter_Hexbox.SelectionStartChanged -= hb1_SelectionChanged;
            Interpreter_Hexbox.SelectionLengthChanged -= hb1_SelectionChanged;

            Interpreter_Hexbox.SelectionStartChanged += hb1_SelectionChanged;
            Interpreter_Hexbox.SelectionLengthChanged += hb1_SelectionChanged;

            Interpreter_Hexbox.InsertActiveChanged -= Interpreter_Hexbox_InsertActiveChanged;
            Interpreter_Hexbox.InsertActiveChanged += Interpreter_Hexbox_InsertActiveChanged;

            this.bind(HexBoxMinWidthProperty, Interpreter_Hexbox, nameof(Interpreter_Hexbox.MinimumContentWidth));
            this.bind(HexBoxMaxWidthProperty, Interpreter_Hexbox, nameof(Interpreter_Hexbox.MaximumContentWidth));
        }

        private void Interpreter_Hexbox_BytesChanged(object sender, EventArgs e)
        {
            if (!isLoadingNewData)
            {
                HasUnsavedChanges = true;
            }
        }

        private void Interpreter_Hexbox_InsertActiveChanged(object sender, EventArgs e)
        {
            ToggleInsertMode_Button.IsChecked = Interpreter_Hexbox.InsertActive;
        }

        private void ToggleInsertMode_Click(object sender, RoutedEventArgs e)
        {
            Interpreter_Hexbox.InsertActive = ToggleInsertMode_Button.IsChecked == true;
        }

        private void Interpreter_SaveHexChanges()
        {
            if (CurrentLoadedExport == null || Interpreter_Hexbox?.ByteProvider is not ReadOptimizedByteProvider byteProvider)
            {
                return;
            }

            HasUnsavedChanges = false;
            CurrentLoadedExport.Data = byteProvider.Span.ToArray();
        }

        public override bool CanParse(ExportEntry exportEntry)
        {
            return true;
        }

        private void SetValue_Click(object sender, RoutedEventArgs args)
        {
            //todo: set value
            bool updated = false;
            if (SelectedItem is UPropertyTreeViewEntry tvi && tvi.Property != null)
            {
                Property property = tvi.Property;
                switch (property)
                {
                    case IntProperty ip:
                        {
                            //scoped for variable re-use

                            //ROTATORS
                            if (tvi.UPParent?.Property is StructProperty structProperty && structProperty.StructType == "Rotator")
                            {
                                //yes it is a float - we convert raw value to floating point degrees so we use float to raw int
                                if (TryParseFiniteFloat(Value_TextBox.Text, out float degrees))
                                {
                                    int newUnits = degrees.DegreesToUnrealRotationUnits();
                                    if (newUnits != ip.Value)
                                    {
                                        ip.Value = newUnits;
                                        updated = true;
                                    }
                                }
                            }
                            // WwiseEvents are unsigned integers, this allows entering the value
                            else if (CurrentLoadedExport != null && CurrentLoadedExport.ClassName is "WwiseEvent" or "WwiseBank"
                                                                   && uint.TryParse(Value_TextBox.Text, out uint ui)
                                                                   && (int)ui != ip.Value)
                            {
                                ip.Value = (int)ui;
                                updated = true;
                            }
                            else if (int.TryParse(Value_TextBox.Text, out int i) && i != ip.Value)
                            {
                                ip.Value = i;
                                updated = true;
                            }
                        }
                        break;
                    case FloatProperty fp:
                        {
                            if (TryParseFiniteFloat(Value_TextBox.Text, out float f) && f != fp.Value)
                            {
                                fp.Value = f;
                                SyncInterpTrackMovePointTimesForEditedProperty(tvi, f);
                                updated = true;
                            }
                        }
                        break;
                    case BoolProperty bp:
                        if (bp.Value != (Value_ComboBox.SelectedIndex == 0))
                        {
                            bp.Value = Value_ComboBox.SelectedIndex == 0; //0 = true
                            tvi.EditableValue = bp.Value.ToString();
                            updated = true;
                        }
                        break;
                    case StrProperty sp:
                        if (sp.Value != Value_TextBox.Text)
                        {
                            sp.Value = Value_TextBox.Text;
                            updated = true;
                        }
                        break;
                    case StringRefProperty srp:
                        {
                            if (int.TryParse(Value_TextBox.Text, out int s) && s != srp.Value)
                            {
                                srp.Value = s;
                                updated = true;
                            }
                        }
                        break;
                    case ObjectProperty op:
                        {
                            if (!TryGetObjectPropertyEditorSelection(out int objectIndex, out var entry, out var matchedItem, out string errorMessage))
                            {
                                MessageBox.Show(errorMessage, "Invalid object reference", MessageBoxButton.OK, MessageBoxImage.Warning);
                                break;
                            }

                            SetObjectPropertyEditorSelection(objectIndex);
                            if (op.Value != objectIndex)
                            {
                                op.Value = objectIndex;
                                SyncLinkedOpAndLinkAction(tvi, entry);
                                updated = true;
                            }

                            // This is old implementation; switched over 07/23/2023
                            /*
                                                        if (int.TryParse(Value_TextBox.Text, out int o) && o != op.Value && (Pcc.IsEntry(o) || o == 0))
                                                        {
                                                            op.Value = o;
                                                            updated = true;
                                                        }
                             */

                        }
                        break;
                    case EnumProperty ep:
                        if (Value_ComboBox.SelectedItem is NameReference selectedEnum && ep.Value != selectedEnum)
                        {
                            ep.Value = selectedEnum;
                            updated = true;
                        }
                        break;
                    case ByteProperty bytep:
                        if (byte.TryParse(Value_TextBox.Text, out byte b) && b != bytep.Value)
                        {
                            bytep.Value = b;
                            updated = true;
                        }
                        break;
                    case BioMask4Property b4p:
                        if (byte.TryParse(Value_TextBox.Text, out byte b4) && b4 != b4p.Value)
                        {
                            b4p.Value = b4;
                            updated = true;
                        }
                        break;
                    case NameProperty namep:
                        {
                            if (SelectedItem.ShowMaterialParameterNamePicker)
                            {
                                if (Value_ComboBox.SelectedItem is NameReference selectedParameter
                                    && SelectedItem.SelectMaterialParameterName(selectedParameter))
                                    updated = SelectedItem.CommitInlineNameEdit();
                                break;
                            }
                            if (SelectedItem.ShowMeshBoneNamePicker)
                            {
                                if (Value_ComboBox.SelectedItem is NameReference selectedMeshBone
                                    && SelectedItem.SelectMeshBoneName(selectedMeshBone))
                                    updated = SelectedItem.CommitInlineNameEdit();
                                break;
                            }
                            if (IsStageSpecificCameraNameProperty(namep))
                            {
                                if (Value_ComboBox.SelectedItem is not NameReference selectedBone)
                                {
                                    break;
                                }

                                if (!int.TryParse(NameIndex_TextBox.Text, NumberStyles.Integer,
                                        CultureInfo.InvariantCulture, out int instanceIndex)
                                    || instanceIndex < 0)
                                {
                                    break;
                                }

                                var selectedValue = new NameReference(selectedBone.Name, instanceIndex);
                                if (namep.Value != selectedValue)
                                {
                                    Pcc.FindNameOrAdd(selectedBone.Name);
                                    namep.Value = selectedValue;
                                    updated = true;
                                }
                                break;
                            }

                            string input = Value_ComboBox.Text?.Trim();
                            if (string.IsNullOrWhiteSpace(input)
                                || !int.TryParse(NameIndex_TextBox.Text, out int nameIndex)
                                || nameIndex < 0)
                            {
                                break;
                            }

                            var newName = new NameReference(input, nameIndex);
                            if (namep.Value != newName)
                            {
                                int index = Pcc.FindNameOrAdd(input);
                                if (index >= 0)
                                {
                                    namep.Value = new NameReference(Pcc.GetNameEntry(index), nameIndex);
                                    updated = true;
                                }
                            }
                            break;
                        }
                    case DelegateProperty delp:
                        if (int.TryParse(Value_TextBox.Text, out int _o) && (Pcc.IsEntry(_o) || _o == 0))
                        {
                            string input = Value_ComboBox.Text?.Trim();
                            if (string.IsNullOrWhiteSpace(input)
                                || !int.TryParse(NameIndex_TextBox.Text, out int nameIndex)
                                || nameIndex < 0)
                            {
                                break;
                            }

                            var newDelegate = new ScriptDelegate(_o, new NameReference(input, nameIndex));
                            if (delp.Value != newDelegate)
                            {
                                int index = Pcc.FindNameOrAdd(input);
                                if (index >= 0)
                                {
                                    delp.Value = new ScriptDelegate(_o, new NameReference(Pcc.GetNameEntry(index), nameIndex));
                                    updated = true;
                                }
                            }
                        }
                        break;
                    default:
                        MessageBox.Show("This type cannot be set, please pester Mgamerz to fix this: " + property);
                        break;
                }
                //PropertyCollection props = CurrentLoadedExport.GetProperties();
                //props.Remove(tag);

                if (updated)
                {
                    tvi.ResetInlineEditorValues();
                    UpdateTextureSidePane(tvi);
                    //will cause a refresh from packageeditor
                    WriteCurrentLoadedProperties(reloadPropertyData: property is not BoolProperty, editedNode: tvi);
                }
                //StartScan();
            }
        }

        private static void SyncLinkedOpAndLinkAction(UPropertyTreeViewEntry treeViewEntry, IEntry linkedEntry)
        {
            if (treeViewEntry.Property is not ObjectProperty objectProperty || objectProperty.Name != "LinkedOp")
            {
                return;
            }

            if (treeViewEntry.UPParent?.Property is not StructProperty parentStruct)
            {
                return;
            }

            if (parentStruct.GetProp<NameProperty>("LinkAction") is not NameProperty linkAction)
            {
                return;
            }

            linkAction.Value = linkedEntry?.ObjectName ?? new NameReference("None");
        }

        private void Value_ObjectPick_Button_Click(object sender, RoutedEventArgs e)
        {
            PickObjectPropertyValue();
        }

        private void Value_ObjectDisplay_TextBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedItem?.Property is not ObjectProperty)
            {
                return;
            }

            PickObjectPropertyValue();
        }

        private void Value_ObjectIndex_TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (SyncingObjectPropertyEditor || SelectedItem?.Property is not ObjectProperty)
            {
                return;
            }

            UpdateObjectPropertyDisplayText();
            UpdateParsedEditorValue();
        }

        private void InlineEditor_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: UPropertyTreeViewEntry })
            {
                return;
            }

            switch (e.Key)
            {
                case Key.Enter:
                    if (TryCommitInlineEditor(sender as FrameworkElement))
                    {
                        e.Handled = true;
                    }
                    break;
                case Key.Escape when sender is FrameworkElement element:
                    if (element.Tag is UPropertyTreeViewEntry taggedNode)
                    {
                        taggedNode.CancelInlineNameEdit();
                    }
                    else if (element.DataContext is UPropertyTreeViewEntry node)
                    {
                        node.ResetInlineEditorValues();
                    }

                    e.Handled = true;
                    break;
            }
        }

        private void InlineEditorConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            TryCommitInlineEditor(sender as FrameworkElement);
        }

        private void MoviePickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node }
                || !node.ShowMoviePicker
                || node.AttachedExport is null)
            {
                return;
            }

            var picker = new MoviePickerDialog(
                node.AttachedExport.Game,
                node.InlineEditorValue,
                Window.GetWindow(this));
            if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.SelectedMovieName))
            {
                return;
            }

            node.InlineEditorValue = picker.SelectedMovieName;
            TryCommitInlineEditor(node);
        }

        private async void MaterialParameterName_DropDownOpened(object sender, EventArgs e)
        {
            if (sender is not ComboBox comboBox)
                return;

            var node = comboBox.Tag as UPropertyTreeViewEntry ?? (comboBox == Value_ComboBox ? SelectedItem : null);
            if (node?.ShowMaterialParameterNamePicker != true
                || node.AttachedExport != CurrentLoadedExport
                || node.IsMaterialParameterNamesLoading
                || node.HasMaterialParameterNamesLoaded)
                return;

            node.IsMaterialParameterNamesLoading = true;
            bool isTextureParameter = node.MaterialParameterArrayName == "TextureParameterValues";
            node.MaterialParameterNamesStatus = isTextureParameter
                ? "Loading all known texture parameters from the game's Asset Database and shader cache..."
                : "Loading parameters from this material and its parents...";
            try
            {
                var material = node.AttachedExport;
                string arrayName = node.MaterialParameterArrayName;
                IReadOnlyList<NameReference> gameTextureNames = [];
                string gameCatalogError = null;
                if (isTextureParameter)
                {
                    try
                    {
                        gameTextureNames = await GameTextureParameterCatalog.GetNamesAsync(material.Game);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        gameCatalogError = exception.Message;
                    }
                }
                if (material != CurrentLoadedExport)
                    return;
                var names = await Task.Run(() =>
                {
                    using var cache = new PackageCache();
                    return isTextureParameter
                        ? MaterialParameterCatalog.GetTextureChoices(material, gameTextureNames, cache)
                        : MaterialParameterCatalog.GetNames(material, arrayName, cache);
                });
                if (material != CurrentLoadedExport)
                    return;
                node.SetMaterialParameterNames(names);
                node.MaterialParameterNamesStatus = gameCatalogError is not null
                    ? $"Game-wide catalog unavailable: {gameCatalogError} Showing {names.Count} texture parameters from this PCC and its resolved materials."
                    : names.Count == 0
                    ? "No declared parameters of this type were found on this material."
                    : isTextureParameter
                        ? $"{names.Count} known texture parameters across the game. Selecting a name adds it to this PCC if needed. The parent material determines which parameters affect its appearance."
                        : $"{names.Count} parameters defined by this material, including imported parents. Selecting a name adds it to this PCC if needed.";
                if (SelectedItem == node)
                {
                    Value_ComboBox.ItemsSource = node.MaterialParameterNames;
                    Value_ComboBox.SelectedItem = node.SelectedMaterialParameterName;
                    Value_ComboBox.ToolTip = node.MaterialParameterNamesStatus;
                }
            }
            catch (Exception exception)
            {
                if (node.AttachedExport != CurrentLoadedExport)
                    return;
                node.SetMaterialParameterNames([], isLoaded: false);
                node.MaterialParameterNamesStatus = $"Material parameters unavailable: {exception.Message}";
                if (SelectedItem == node)
                {
                    Value_ComboBox.ItemsSource = node.MaterialParameterNames;
                    Value_ComboBox.SelectedItem = null;
                    Value_ComboBox.ToolTip = node.MaterialParameterNamesStatus;
                }
                MessageBox.Show(
                    $"The material's parameter list could not be loaded.\n\n{exception.Message}",
                    "Material parameters unavailable",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                node.IsMaterialParameterNamesLoading = false;
            }
        }

        private void MaterialParameterName_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox { Tag: UPropertyTreeViewEntry node, SelectedItem: NameReference selectedName }
                || node.IsMaterialParameterNamesLoading
                || node.AttachedExport != CurrentLoadedExport)
                return;
            node.SelectMaterialParameterName(selectedName);
        }

        private void MeshBoneName_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox { Tag: UPropertyTreeViewEntry node, SelectedItem: NameReference selectedBone }
                || node.AttachedExport != CurrentLoadedExport)
                return;
            node.SelectMeshBoneName(selectedBone);
        }

        private void GestureAnimationPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node }
                || node.GestureAnimationPickerTarget is not { } animationTarget
                || CurrentLoadedExport is not { ClassName: "BioEvtSysTrackGesture" } gestureTrack)
            {
                return;
            }

            GestureAnimationImporterDialog picker;
            if (animationTarget == GestureAnimationTarget.StartingPose)
            {
                picker = new GestureAnimationImporterDialog(
                    gestureTrack,
                    Window.GetWindow(this),
                    animationTarget);
            }
            else
            {
                if (node.UPParent is not { } gestureNode
                    || gestureNode.UPParent?.Property is not ArrayProperty<StructProperty> { Name.Name: "m_aGestures" })
                {
                    return;
                }

                int gestureIndex = gestureNode.UPParent.ChildrenProperties.IndexOf(gestureNode);
                if (gestureIndex < 0)
                {
                    return;
                }

                picker = new GestureAnimationImporterDialog(
                    gestureTrack,
                    Window.GetWindow(this),
                    gestureIndex,
                    animationTarget);
            }

            if (picker.ShowDialog() == true && ReferenceEquals(CurrentLoadedExport, gestureTrack))
            {
                LoadExport(gestureTrack);
            }
        }

        private static (string SetPropertyName, string AnimPropertyName)? GetGestureAnimationPairPropertyNames(GestureAnimationTarget animationTarget) => animationTarget switch
        {
            GestureAnimationTarget.Pose => ("nmPoseSet", "nmPoseAnim"),
            GestureAnimationTarget.Gesture => ("nmGestureSet", "nmGestureAnim"),
            GestureAnimationTarget.Transition => ("nmTransitionSet", "nmTransitionAnim"),
            GestureAnimationTarget.StartingPose => ("nmStartingPoseSet", "nmStartingPoseAnim"),
            _ => null
        };

        private void GestureAnimationClearButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry setNode }
                || setNode.GestureAnimationPickerTarget is not { } animationTarget
                || GetGestureAnimationPairPropertyNames(animationTarget) is not var (_, animPropertyName)
                || CurrentLoadedExport is not { ClassName: "BioEvtSysTrackGesture" }
                || CurrentLoadedProperties is null)
            {
                return;
            }

            PropertyCollection containerProperties;
            if (animationTarget == GestureAnimationTarget.StartingPose)
            {
                containerProperties = CurrentLoadedProperties;
            }
            else
            {
                if (setNode.UPParent?.Property is not StructProperty gestureStruct
                    || setNode.UPParent.UPParent?.Property is not ArrayProperty<StructProperty> { Name.Name: "m_aGestures" })
                {
                    return;
                }

                containerProperties = gestureStruct.Properties;
            }

            UPropertyTreeViewEntry animNode = setNode.UPParent?.ChildrenProperties.FirstOrDefault(child =>
                child.Property is NameProperty nameProp && nameProp.Name.Name == animPropertyName);

            bool updated = setNode.SetNamePropertyValue(NameReference.None);
            if (animNode is not null)
            {
                updated |= animNode.SetNamePropertyValue(NameReference.None);
            }
            else if (containerProperties?.GetProp<NameProperty>(animPropertyName) is { } animProp
                     && animProp.Value != NameReference.None)
            {
                CurrentLoadedExport.FileRef?.FindNameOrAdd(NameReference.None.Name);
                animProp.Value = NameReference.None;
                updated = true;
            }

            e.Handled = true;
            if (!updated)
            {
                return;
            }

            if (ReferenceEquals(setNode, SelectedItem) || ReferenceEquals(animNode, SelectedItem))
            {
                ApplySelectedTreeItem(SelectedItem);
            }

            WriteCurrentLoadedProperties(editedNode: setNode);
        }

        internal static (string Title, string PairNames, string Summary, string Description) GetGestureAnimationGroupInfo(GestureAnimationTarget animationTarget) => animationTarget switch
        {
            GestureAnimationTarget.StartingPose => (
                "Starting Pose",
                "nmStartingPoseSet / nmStartingPoseAnim",
                "The character's starting stance when this cutscene clip begins. Click for details.",
                "Sets how the character is standing or sitting right when this clip starts, before any gesture keys below change it.\n\n" +
                "• Keeps looping in the background while smaller gestures play on top, so the character doesn't freeze or snap to a T-pose.\n" +
                "• Use m_fStartPoseOffset (in seconds) to start partway through the idle so characters don't move in exact sync.\n" +
                "• Set both to None if the character should simply stay in whatever stance they had from the previous dialogue line."
            ),
            GestureAnimationTarget.Transition => (
                "Transition (plays 1st)",
                "nmTransitionSet / nmTransitionAnim",
                "A short bridge animation that moves the character into the new Pose. Click for details.",
                "Plays first at this keyframe to smoothly move the character from their old stance into this key's new Pose (for example, sitting down or leaning against a wall).\n\n" +
                "• Once the transition finishes, it blends directly into the Pose below.\n" +
                "• fTransBlendTime controls how smoothly it blends into the Pose (if 0, it uses fEndBlendDuration instead).\n" +
                "• Tip for LE3: transitions always start from the very beginning (0s), even if fStartOffset is set."
            ),
            GestureAnimationTarget.Pose => (
                "Pose (plays 2nd)",
                "nmPoseSet / nmPoseAnim",
                "Changes the character's main stance at this point in the clip. Click for details.",
                "Changes the character's main body stance (like standing, leaning, or sitting) at this keyframe's time, replacing the Starting Pose or any earlier Pose.\n\n" +
                "• Stays active in the background underneath later Gestures until another Pose replaces it or bTerminateAllGestures stops it.\n" +
                "• If a Transition is also set on this key, the Transition plays first and hands off into this Pose.\n" +
                "• Use fStartBlendDuration to fade in smoothly, or check bSnapToPose to switch instantly on a camera cut."
            ),
            GestureAnimationTarget.Gesture => (
                "Gesture (plays 3rd)",
                "nmGestureSet / nmGestureAnim",
                "Plays a movement or talking motion on top of the current stance. Click for details.",
                "Plays a timed action or talking motion (like gesturing with hands, nodding, or turning) on top of the character's current stance at this keyframe's time.\n\n" +
                "• Usually plays once and then blends back to the underlying stance.\n" +
                "• Timing & speed: fStartOffset / fEndOffset trim the clip, fPlayRate changes speed (1 = normal), and fWeight controls how strong the motion is.\n" +
                "• Blending & loop options: fStartBlendDuration / fEndBlendDuration control smooth fade-in/out; bPlayUntilNext keeps it going until the next key; bOneShotAnim stops it from looping."
            ),
            _ => (
                "Animation Group",
                "",
                "Click for details about this animation group.",
                ""
            )
        };

        private async void AssetPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node }
                || node.Property is not ObjectProperty
                || node.AssetReferenceClass is not ("StaticMesh" or "SkeletalMesh" or "ParticleSystem" or "BioMorphFace")
                || CurrentLoadedExport is null)
            {
                return;
            }

            Window owner = Window.GetWindow(this);
            (string FilePath, int UIndex)? selection;
            if (node.AssetReferenceClass == "SkeletalMesh")
            {
                var picker = new SkeletalMeshPickerDialog(Pcc.Game, Pcc, owner);
                selection = picker.ShowDialog() == true ? picker.SelectedResult : null;
            }
            else if (node.AssetReferenceClass == "StaticMesh")
            {
                var picker = new StaticMeshPickerDialog(Pcc.Game, Pcc, owner);
                selection = picker.ShowDialog() == true ? picker.SelectedResult : null;
            }
            else if (node.AssetReferenceClass == "ParticleSystem")
            {
                var picker = new ParticleSystemPickerDialog(Pcc.Game, Pcc, owner);
                selection = picker.ShowDialog() == true ? picker.SelectedResult : null;
            }
            else
            {
                var picker = new MorphPickerDialog(Pcc.Game, Pcc, owner);
                selection = picker.ShowDialog() == true ? picker.SelectedResult : null;
            }

            if (selection is null)
            {
                return;
            }

            IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            await Task.Delay(1).ConfigureAwait(true);
            try
            {
                AssetImportResult importResult = AssetImportHelper.GetOrImportAsset(
                    selection.Value,
                    Pcc,
                    node.AssetReferenceClass);

                node.InlineObjectIndexValue = importResult.Entry.UIndex.ToString(CultureInfo.InvariantCulture);
                UpdateInlineObjectPropertyDisplayText(node, GetObjectPropertyDisplayText(node.InlineObjectIndexValue));
                TryCommitInlineEditor(node);

                if (importResult.RelinkWarnings.Count > 0)
                {
                    string warnings = string.Join("\n", importResult.RelinkWarnings);
                    MessageBox.Show(
                        owner,
                        $"Import completed with {importResult.RelinkWarnings.Count} relink warning(s):\n{warnings}",
                        "Import Warnings");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    owner,
                    $"Failed to select {node.AssetReferenceClass}:\n{ex.Message}",
                    "Asset Import Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                IsEnabled = true;
            }
        }

        private async void PropActionPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node }
                || node.UPParent?.Property is not StructProperty propKey
                || CurrentLoadedExport is not { } targetExport
                || Pcc is not { } targetPcc)
            {
                return;
            }

            IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                IReadOnlyList<PropActionPickerDialog.PropActionChoice> choices = await GetBioEvtSysTrackPropChoicesAsync();
                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                Mouse.OverrideCursor = null;
                if (choices.Count == 0)
                {
                    MessageBox.Show(
                        $"No prop/action catalog is available for {targetPcc.Game}. Generate or rebuild that game's Asset Database, then open this picker again.",
                        "Prop/action catalog unavailable",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                ObjectProperty currentClientEffect = propKey.Properties.GetProp<ObjectProperty>("pActionClientEffect");
                var picker = new PropActionPickerDialog(
                    choices,
                    Window.GetWindow(this),
                    propKey.Properties.GetProp<NameProperty>("nmProp")?.Value.Name,
                    propKey.Properties.GetProp<NameProperty>("nmAction")?.Value.Name,
                    currentClientEffect?.Value ?? 0,
                    targetPcc.GetEntry(currentClientEffect?.Value ?? 0)?.InstancedFullPath);
                if (picker.ShowDialog() != true || picker.SelectedChoice is not { } choice)
                {
                    return;
                }

                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                PropertyCollection destinationProperties = propKey.Properties;
                FloatProperty destinationTime = destinationProperties.GetProp<FloatProperty>("fTime")?.DeepClone() as FloatProperty;
                Mouse.OverrideCursor = Cursors.Wait;

                using var packageCache = new PackageCache();
                IMEPackage sourcePackage = string.IsNullOrWhiteSpace(choice.SourcePackagePath)
                                           || string.Equals(choice.SourcePackagePath, targetPcc.FilePath, StringComparison.OrdinalIgnoreCase)
                    ? targetPcc
                    : await Task.Run(() => packageCache.GetCachedPackage(choice.SourcePackagePath));
                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                var relinkerOptions = new RelinkerOptionsPackage(packageCache)
                {
                    ImportExportDependencies = true,
                    PortImportsMemorySafe = true
                };
                PropertyCollection importedProperties = destinationProperties.DeepClone();

                if (choice.SourceTrackUIndex != 0
                    && choice.SourceKeyIndex >= 0
                    && sourcePackage?.TryGetUExport(choice.SourceTrackUIndex, out ExportEntry sourceTrack) == true
                    && sourceTrack.GetProperty<ArrayProperty<StructProperty>>("m_aPropKeys") is { } sourceKeys
                    && choice.SourceKeyIndex < sourceKeys.Count)
                {
                    importedProperties = sourceKeys[choice.SourceKeyIndex].Properties.DeepClone();
                    if (destinationTime is not null)
                    {
                        importedProperties.AddOrReplaceProp(destinationTime);
                    }

                    importedProperties.RemoveNamedProperty("pWeaponClass");
                    importedProperties.RemoveNamedProperty("pActionClientEffect");
                    if (sourcePackage != targetPcc)
                    {
                        Relinker.RelinkPropertyCollection(sourcePackage, targetPcc, importedProperties, relinkerOptions, out _);
                    }
                }

                importedProperties.AddOrReplaceProp(new NameProperty(choice.Prop, "nmProp"));
                importedProperties.AddOrReplaceProp(new NameProperty(choice.Action, "nmAction"));

                if (choice.SourceWeaponUIndex != 0)
                {
                    IMEPackage weaponPackage = string.IsNullOrWhiteSpace(choice.SourceWeaponPackagePath)
                                               || string.Equals(choice.SourceWeaponPackagePath, sourcePackage?.FilePath, StringComparison.OrdinalIgnoreCase)
                        ? sourcePackage
                        : string.Equals(choice.SourceWeaponPackagePath, targetPcc.FilePath, StringComparison.OrdinalIgnoreCase)
                            ? targetPcc
                            : await Task.Run(() => packageCache.GetCachedPackage(choice.SourceWeaponPackagePath));
                    if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                    {
                        return;
                    }

                    if (weaponPackage?.GetEntry(choice.SourceWeaponUIndex) is { } sourceWeapon)
                    {
                        IEntry targetWeapon = sourceWeapon;
                        if (weaponPackage != targetPcc)
                        {
                            IEntry targetParent = EntryExporter.PortParents(sourceWeapon, targetPcc, cache: packageCache, customROP: relinkerOptions);
                            EntryImporter.ImportAndRelinkEntries(
                                EntryImporter.PortingOption.CloneAllDependencies,
                                sourceWeapon,
                                targetPcc,
                                targetParent,
                                true,
                                relinkerOptions,
                                out targetWeapon);
                        }

                        if (targetWeapon != null)
                        {
                            importedProperties.AddOrReplaceProp(new ObjectProperty(targetWeapon.UIndex, "pWeaponClass"));
                        }
                    }
                }

                await ApplyClientEffectChoiceAsync(importedProperties, picker.SelectedClientEffectChoice, packageCache, relinkerOptions, targetExport, targetPcc);
                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                NormalizeBioPropTrackDataPropertyOrder(importedProperties);
                propKey.Properties = importedProperties;
                WriteCurrentLoadedProperties(editedNode: node);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                MessageBox.Show(Window.GetWindow(this), $"Could not apply prop/action choice:{Environment.NewLine}{ex.Message}", "Prop/action picker error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                IsEnabled = true;
            }
        }

        private async void ClientEffectPickerButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: UPropertyTreeViewEntry node }
                || node.Property is not ObjectProperty currentClientEffect
                || node.UPParent?.Property is not StructProperty propKey
                || propKey.Properties.GetProp<NameProperty>("nmProp") is not { } prop
                || CurrentLoadedExport is not { } targetExport
                || Pcc is not { } targetPcc)
            {
                return;
            }

            IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                IReadOnlyList<PropActionPickerDialog.PropActionChoice> allChoices = await GetBioEvtSysTrackPropChoicesAsync();
                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                Mouse.OverrideCursor = null;
                List<PropActionPickerDialog.PropActionChoice> choices = allChoices
                    .Where(choice => choice.Prop.Equals(prop.Value.Name, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (!choices.Any(choice => choice.SourceClientEffectUIndex != 0))
                {
                    MessageBox.Show(
                        $"No compatible pActionClientEffect catalog entries are available for {prop.Value.Name}. Rebuild the {targetPcc.Game} Asset Database, then open this picker again.",
                        "Client-effect catalog unavailable",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var picker = new PropActionPickerDialog(
                    choices,
                    Window.GetWindow(this),
                    prop.Value.Name,
                    propKey.Properties.GetProp<NameProperty>("nmAction")?.Value.Name,
                    currentClientEffect.Value,
                    targetPcc.GetEntry(currentClientEffect.Value)?.InstancedFullPath);
                if (picker.ShowDialog() != true || picker.SelectedClientEffectChoice is not { } selectedEffect)
                {
                    return;
                }

                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                Mouse.OverrideCursor = Cursors.Wait;
                using var packageCache = new PackageCache();
                var relinkerOptions = new RelinkerOptionsPackage(packageCache)
                {
                    ImportExportDependencies = true,
                    PortImportsMemorySafe = true
                };
                await ApplyClientEffectChoiceAsync(propKey.Properties, selectedEffect, packageCache, relinkerOptions, targetExport, targetPcc);
                if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                NormalizeBioPropTrackDataPropertyOrder(propKey.Properties);
                WriteCurrentLoadedProperties(editedNode: node);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                MessageBox.Show(Window.GetWindow(this), $"Could not apply client effect choice:{Environment.NewLine}{ex.Message}", "Client-effect picker error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                IsEnabled = true;
            }
        }

        private async Task ApplyClientEffectChoiceAsync(
            PropertyCollection properties,
            PropActionPickerDialog.ClientEffectChoice selectedEffect,
            PackageCache packageCache,
            RelinkerOptionsPackage relinkerOptions,
            ExportEntry targetExport,
            IMEPackage targetPcc)
        {
            if (selectedEffect is null)
            {
                return;
            }

            if (selectedEffect.SourceUIndex == 0)
            {
                properties.AddOrReplaceProp(new ObjectProperty(0, "pActionClientEffect"));
                return;
            }

            IMEPackage sourcePackage = string.IsNullOrWhiteSpace(selectedEffect.SourcePackagePath)
                                       || string.Equals(selectedEffect.SourcePackagePath, targetPcc.FilePath, StringComparison.OrdinalIgnoreCase)
                ? targetPcc
                : await Task.Run(() => packageCache.GetCachedPackage(selectedEffect.SourcePackagePath));
            if (!ReferenceEquals(CurrentLoadedExport, targetExport) || !ReferenceEquals(Pcc, targetPcc))
            {
                return;
            }

            if (sourcePackage?.GetEntry(selectedEffect.SourceUIndex) is not { } sourceEffect)
            {
                return;
            }

            IEntry targetEffect = sourceEffect;
            if (sourcePackage != targetPcc)
            {
                IEntry targetParent = EntryExporter.PortParents(sourceEffect, targetPcc, cache: packageCache, customROP: relinkerOptions);
                EntryImporter.ImportAndRelinkEntries(
                    EntryImporter.PortingOption.CloneAllDependencies,
                    sourceEffect,
                    targetPcc,
                    targetParent,
                    true,
                    relinkerOptions,
                    out targetEffect);
            }

            if (targetEffect != null)
            {
                properties.AddOrReplaceProp(new ObjectProperty(targetEffect.UIndex, "pActionClientEffect"));
            }
        }

        private static void NormalizeBioPropTrackDataPropertyOrder(PropertyCollection properties)
        {
            string[] canonicalOrder =
            [
                "fTime",
                "pWeaponClass",
                "nmProp",
                "nmAction",
                "pPropMesh",
                "pActionPartSys",
                "pActionClientEffect",
                "bEquip",
                "bForceGenericWeapon"
            ];
            Property[] orderedProperties = properties
                .OrderBy(property =>
                {
                    if (property is NoneProperty)
                    {
                        return int.MaxValue;
                    }

                    int index = Array.FindIndex(canonicalOrder, name =>
                        property.Name.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    return index >= 0 ? index : canonicalOrder.Length;
                })
                .ToArray();

            properties.Clear();
            properties.AddRange(orderedProperties);
        }

        private void PlotPickerButton_Click(object sender, RoutedEventArgs e)
        {
            UPropertyTreeViewEntry node = (sender as FrameworkElement)?.Tag as UPropertyTreeViewEntry ?? SelectedItem ?? TreeSelectedItem;
            if (CurrentLoadedExport is null || node?.Property is not IntProperty intProp)
            {
                return;
            }

            PlotRecordType? plotType = GetPlotPickerType(node.Property, node.UPParent?.Property, CurrentLoadedExport);
            if (!plotType.HasValue)
            {
                return;
            }

            int? currentId = intProp.Value >= 0 ? intProp.Value : null;
            if (!PlotPickerDialog.TryPickPlot(
                    Window.GetWindow(this),
                    CurrentLoadedExport.Game,
                    plotType.Value,
                    out int selectedPlotId,
                    out _,
                    currentId))
            {
                return;
            }

            string idText = selectedPlotId.ToString(CultureInfo.InvariantCulture);
            if ((sender as FrameworkElement)?.Tag is UPropertyTreeViewEntry)
            {
                node.InlineEditorValue = idText;
                TryCommitInlineEditor(node);
            }
            else
            {
                ApplySelectedTreeItem(node);
                Value_TextBox.Text = idText;
                SetValue_Click(null, null);
            }
        }

        private void StringRefTextLookupButton_Click(object sender, RoutedEventArgs e)
        {
            UPropertyTreeViewEntry node = (sender as FrameworkElement)?.Tag as UPropertyTreeViewEntry ?? SelectedItem ?? TreeSelectedItem;
            if (!IsTlkStringRefProperty(node?.Property, node?.UPParent?.Property) || CurrentLoadedExport is null)
            {
                return;
            }

            int? selectedStringRef = TlkStringRefSelector.SelectStringRef(Window.GetWindow(this), CurrentLoadedExport.FileRef);
            if (selectedStringRef is null)
            {
                return;
            }

            if ((sender as FrameworkElement)?.Tag is UPropertyTreeViewEntry)
            {
                node.InlineEditorValue = selectedStringRef.Value.ToString(CultureInfo.InvariantCulture);
                TryCommitInlineEditor(node);
            }
            else
            {
                ApplySelectedTreeItem(node);
                Value_TextBox.Text = selectedStringRef.Value.ToString(CultureInfo.InvariantCulture);
                SetValue_Click(null, null);
            }
        }

        private void InlineObjectDisplay_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                PickObjectPropertyValue(node, commitInlineSelection: true);
                e.Handled = true;
            }
        }

        private void InlineObjectIndex_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                UpdateInlineObjectPropertyDisplayText(node, GetObjectPropertyDisplayText(node.InlineObjectIndexValue));
            }
        }

        private bool TryCommitInlineEditor(FrameworkElement element)
        {
            UPropertyTreeViewEntry node = element?.Tag as UPropertyTreeViewEntry ?? element?.DataContext as UPropertyTreeViewEntry;
            return TryCommitInlineEditor(node);
        }

        private bool TryCommitInlineEditor(UPropertyTreeViewEntry node)
        {
            if (node?.Property is null || CurrentLoadedExport is null)
            {
                return false;
            }

            bool updated = false;
            switch (node.Property)
            {
                case IntProperty ip:
                    if (node.TryGetInlineIntValue(out int intValue) && intValue != ip.Value)
                    {
                        ip.Value = intValue;
                        updated = true;
                    }
                    break;
                case FloatProperty fp:
                    if (node.TryGetInlineFloatValue(out float floatValue) && floatValue != fp.Value)
                    {
                        fp.Value = floatValue;
                        SyncInterpTrackMovePointTimesForEditedProperty(node, floatValue);
                        updated = true;
                    }
                    break;
                case StringRefProperty strRefProperty:
                    if (node.TryGetInlineIntValue(out int stringRefValue) && stringRefValue != strRefProperty.Value)
                    {
                        strRefProperty.Value = stringRefValue;
                        updated = true;
                    }
                    break;
                case StrProperty strProperty:
                    if (node.InlineEditorValue != strProperty.Value)
                    {
                        strProperty.Value = node.InlineEditorValue ?? string.Empty;
                        updated = true;
                    }
                    break;
                case ObjectProperty op:
                    UpdateObjectComboBoxOptions(op, node);
                    if (!TryGetObjectPropertyEditorSelection(node.InlineObjectIndexValue, out int objectIndex, out var entry, out _, out string errorMessage))
                    {
                        MessageBox.Show(errorMessage, "Invalid object reference", MessageBoxButton.OK, MessageBoxImage.Warning);
                        node.ResetInlineEditorValues();
                        return false;
                    }

                    UpdateInlineObjectPropertyDisplayText(node, GetObjectPropertyDisplayText(node.InlineObjectIndexValue));
                    if (op.Value != objectIndex)
                    {
                        op.Value = objectIndex;
                        SyncLinkedOpAndLinkAction(node, entry);
                        updated = true;
                    }
                    break;
                case NameProperty _:
                    updated = node.CommitInlineNameEdit();
                    break;
                case EnumProperty ep:
                    if (node.InlineEnumValue is NameReference enumValue && enumValue != ep.Value)
                    {
                        ep.Value = enumValue;
                        updated = true;
                    }
                    break;
            }

            if (!updated)
            {
                return false;
            }

            node.ResetInlineEditorValues();
            if (ReferenceEquals(node, SelectedItem))
            {
                ApplySelectedTreeItem(node);
            }
            WriteCurrentLoadedProperties(editedNode: node);
            return true;
        }

        private void ValueTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                SetValue_Click(null, null);
            }
        }

        private void Value_TextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateParsedEditorValue();
        }

        private void AddArrayElement()
        {
            AddArrayElementsInternal(1);
        }

        private void AddArrayElementAbove()
        {
            AddArrayElementsInternal(1, insertAboveSelectedElement: true);
        }

        private void AddArrayElementBelow()
        {
            AddArrayElementsInternal(1);
        }

        private void InlineAddArrayElementAboveButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                ApplySelectedTreeItem(node);
                AddArrayElementsInternal(1, insertAboveSelectedElement: true, targetItem: node);
                e.Handled = true;
            }
        }

        private void InlineAddArrayElementBelowButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                ApplySelectedTreeItem(node);
                AddArrayElementsInternal(1, targetItem: node);
                e.Handled = true;
            }
        }

        private void InlineAddArrayElementButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry { Property: ArrayPropertyBase } node })
            {
                ApplySelectedTreeItem(node);
                AddArrayElementsInternal(1, targetItem: node);
                e.Handled = true;
            }
        }

        private void InlineMoveArrayElementButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: UPropertyTreeViewEntry node, CommandParameter: string direction })
            {
                return;
            }

            ApplySelectedTreeItem(node);
            switch (direction)
            {
                case "Up":
                    MoveArrayElement(true, node);
                    break;
                case "Down":
                    MoveArrayElement(false, node);
                    break;
                case "Top":
                    MoveArrayElementToIndex(0, node);
                    break;
                case "Bottom" when node.UPParent?.Property is ArrayPropertyBase arrayProperty:
                    MoveArrayElementToIndex(arrayProperty.Count - 1, node);
                    break;
            }
            e.Handled = true;
        }

        private void InlineDeleteArrayElementButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: UPropertyTreeViewEntry node })
            {
                ApplySelectedTreeItem(node);
                RemoveArrayElement(node);
                e.Handled = true;
            }
        }

        private void CloneArrayElement()
        {
            AddArrayElementsInternal(1, cloneSelectedElement: true);
        }

        private void AddMultipleArrayElements()
        {
            if (TryPromptForArrayElementCount("How many elements to add?", "Add Multiple Array Elements", out int count))
            {
                AddArrayElementsInternal(count);
            }
        }

        private void MultiCloneArrayElements()
        {
            if (TryPromptForArrayElementCount("How many copies to create?", "Clone Multiple Array Elements", out int count))
            {
                AddArrayElementsInternal(count, cloneSelectedElement: true);
            }
        }

        private bool TryPromptForArrayElementCount(string message, string title, out int count)
        {
            count = 0;
            string result = PromptDialog.Prompt(this, message, title, "2", selectText: true,
                validator: s =>
                {
                    if (int.TryParse(s, out int val) && val > 0 && val <= 10000)
                        return (true, null);
                    return (false, "Please enter a positive integer (max 10,000).");
                });

            return result != null && int.TryParse(result, out count) && count > 0;
        }

        private void AddArrayElementsInternal(int count, bool cloneSelectedElement = false, bool insertAboveSelectedElement = false, UPropertyTreeViewEntry targetItem = null)
        {
            if ((targetItem ?? SelectedItem ?? Interpreter_TreeView.SelectedItem) is UPropertyTreeViewEntry tvi && tvi.Property != null)
            {
                string containingType = CurrentLoadedExport.ClassName;
                ArrayPropertyBase propertyToAddItemTo;
                int insertIndex;
                if (tvi.Property is ArrayPropertyBase arrayProperty)
                {
                    propertyToAddItemTo = arrayProperty;
                    insertIndex = arrayProperty.Count;
                    ArrayElementJustAdded = true;
                    if (tvi.UPParent?.Property is StructProperty structProp)
                    {
                        containingType = structProp.StructType;
                    }
                }
                else if (tvi.UPParent?.Property is ArrayPropertyBase parentArray)
                {
                    propertyToAddItemTo = parentArray;
                    int existingIndex = tvi.UPParent.ChildrenProperties.IndexOf(tvi);
                    if (existingIndex < 0)
                    {
                        return;
                    }

                    insertIndex = insertAboveSelectedElement ? existingIndex : existingIndex + 1;
                    insertIndex = Math.Clamp(insertIndex, 0, parentArray.Count);
                    ForcedRescanOffset = (int)tvi.Property.StartOffset;
                    if (tvi.UPParent.UPParent?.Property is StructProperty structProp)
                    {
                        containingType = structProp.StructType;
                    }
                }
                else
                {
                    return;
                }

                void ClearPendingAddedState()
                {
                    ArrayElementJustAdded = false;
                    PendingAddedArrayNodePath = null;
                    PendingAddedArrayElementIndex = -1;
                }

                PendingAddedArrayNodePath = GetNodePath(tvi.Property is ArrayPropertyBase ? tvi : tvi.UPParent);
                PendingAddedArrayElementIndex = insertIndex + count - 1;

                if (TryGetSynchronizedStructArrays(tvi, propertyToAddItemTo, out var syncedArrays))
                {
                    bool isInImmutable = IsInImmutable(tvi);
                    var plannedInsertions = new List<(ArrayProperty<StructProperty> Array, int Index, StructProperty Element)>();
                    for (int i = 0; i < count; i++)
                    {
                        int currentInsertIndex = insertIndex + i;
                        int sourceIndex = cloneSelectedElement ? insertIndex - 1 : currentInsertIndex - 1;
                        foreach (var syncedArray in syncedArrays)
                        {
                            int effectiveInsertIndex = Math.Clamp(currentInsertIndex, 0, syncedArray.Count + i);
                            string syncedContainingType = syncedArray.Name.Name == "Points" ? containingType : CurrentLoadedExport.ClassName;
                            var syncedElement = cloneSelectedElement
                                ? CloneArrayElementValue(syncedArray, sourceIndex)
                                  ?? CreateStructArrayElement(syncedArray, syncedContainingType, isInImmutable, GetFallbackStructType(syncedArray, tvi), sourceIndex)
                                : CreateStructArrayElement(syncedArray, syncedContainingType, isInImmutable, GetFallbackStructType(syncedArray, tvi), sourceIndex);
                            if (syncedElement is null)
                            {
                                ClearPendingAddedState();
                                return;
                            }

                            if (!cloneSelectedElement)
                            {
                                InitializeSyncedStructArrayElement(syncedElement, syncedArray, sourceIndex);
                            }

                            plannedInsertions.Add((syncedArray, effectiveInsertIndex, syncedElement));
                        }
                    }

                    foreach (var (syncedArray, effectiveInsertIndex, syncedElement) in plannedInsertions)
                    {
                        syncedArray.Insert(Math.Clamp(effectiveInsertIndex, 0, syncedArray.Count), syncedElement);
                    }

                    ResetPropertyFilterPreState();
                    WriteCurrentLoadedPropertiesAndReload();
                    return;
                }

                for (int i = 0; i < count; i++)
                {
                    int currentInsertIndex = insertIndex + i;
                    int sourceIndex = cloneSelectedElement ? insertIndex - 1 : currentInsertIndex - 1;
                    switch (propertyToAddItemTo)
                    {
                        case ArrayProperty<NameProperty> anp:
                            anp.Insert(currentInsertIndex, CloneArrayElementValue(anp, sourceIndex) ?? new NameProperty("None"));
                            break;
                        case ArrayProperty<ObjectProperty> aop:
                            aop.Insert(currentInsertIndex, CloneArrayElementValue(aop, sourceIndex) ?? new ObjectProperty(0));
                            break;
                        case ArrayProperty<DelegateProperty> adp:
                            adp.Insert(currentInsertIndex, CloneArrayElementValue(adp, sourceIndex) ?? new DelegateProperty("None", 0));
                            break;
                        case ArrayProperty<EnumProperty> aep:
                            {
                                var enumProperty = CloneArrayElementValue(aep, sourceIndex);
                                if (enumProperty is null)
                                {
                                    PropertyInfo p = GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, aep.Name, containingType, containingExport: CurrentLoadedExport);
                                    if (string.IsNullOrEmpty(p?.Reference))
                                    {
                                        ClearPendingAddedState();
                                        return;
                                    }
                                    enumProperty = new EnumProperty(p.Reference, Pcc.Game);
                                }

                                aep.Insert(currentInsertIndex, enumProperty);
                            }
                            break;
                        case ArrayProperty<IntProperty> aip:
                            aip.Insert(currentInsertIndex, CloneArrayElementValue(aip, sourceIndex) ?? new IntProperty(0));
                            break;
                        case ArrayProperty<FloatProperty> afp:
                            afp.Insert(currentInsertIndex, CloneArrayElementValue(afp, sourceIndex) ?? new FloatProperty(0));
                            break;
                        case ArrayProperty<StrProperty> asp:
                            asp.Insert(currentInsertIndex, CloneArrayElementValue(asp, sourceIndex) ?? new StrProperty("Empty String"));
                            break;
                        case ArrayProperty<BoolProperty> abp:
                            abp.Insert(currentInsertIndex, CloneArrayElementValue(abp, sourceIndex) ?? new BoolProperty(false));
                            break;
                        case ArrayProperty<StringRefProperty> astrf:
                            astrf.Insert(currentInsertIndex, CloneArrayElementValue(astrf, sourceIndex) ?? new StringRefProperty());
                            break;
                        case ArrayProperty<ByteProperty> abyte:
                            abyte.Insert(currentInsertIndex, CloneArrayElementValue(abyte, sourceIndex) ?? new ByteProperty(0));
                            break;
                        case ArrayProperty<BioMask4Property> ab4:
                            ab4.Insert(currentInsertIndex, CloneArrayElementValue(ab4, sourceIndex) ?? new BioMask4Property(0));
                            break;
                        case ArrayProperty<StructProperty> astructp:
                            {
                                var element = CloneArrayElementValue(astructp, sourceIndex);
                                if (element is null)
                                {
                                    var isInImmutable = IsInImmutable(tvi);
                                    element = CreateStructArrayElement(astructp, containingType, isInImmutable, sourceIndex: sourceIndex);
                                }

                                if (element != null)
                                {
                                    astructp.Insert(currentInsertIndex, element);
                                }
                            }
                            break;
                        default:
                            MessageBox.Show("Can't add this property type yet.\nPlease pester Mgamerz to get it implemented");
                            ClearPendingAddedState();
                            return;
                    }
                }

                ResetPropertyFilterPreState();
                WriteCurrentLoadedPropertiesAndReload();
            }
        }

        private static T CloneArrayElementValue<T>(ArrayProperty<T> arrayProperty, int sourceIndex) where T : Property
        {
            return sourceIndex >= 0 && sourceIndex < arrayProperty.Count
                ? (T)arrayProperty[sourceIndex].DeepClone()
                : null;
        }

        private bool TryGetSynchronizedStructArrays(UPropertyTreeViewEntry tvi, ArrayPropertyBase arrayProperty, out List<ArrayProperty<StructProperty>> syncedArrays)
        {
            syncedArrays = null;

            if (arrayProperty is not ArrayProperty<StructProperty>)
            {
                return false;
            }

            if (TryGetBioInterpTrackSynchronizedStructArrays(arrayProperty, out syncedArrays))
            {
                return true;
            }

            if (TryGetInterpTrackMoveSynchronizedStructArrays(tvi, arrayProperty, out syncedArrays))
            {
                return true;
            }

            if (!string.Equals(CurrentLoadedExport?.ClassName, "InterpTrackSound", StringComparison.Ordinal))
            {
                return false;
            }

            var vectorTrack = CurrentLoadedProperties.GetProp<StructProperty>("VectorTrack");
            var points = GetOrCreateChildStructArray(vectorTrack, "Points", "InterpCurvePointVector");
            var sounds = GetOrCreateRootStructArray("Sounds", "SoundTrackKey");
            if (points is null || sounds is null)
            {
                return false;
            }

            var owningStruct = GetOwningStructProperty(tvi, arrayProperty);
            if (arrayProperty.Name.Name == "Sounds" || (arrayProperty.Name.Name == "Points" && owningStruct?.Name.Name == "VectorTrack"))
            {
                syncedArrays = [points, sounds];
                return true;
            }

            return false;
        }

        private bool TryGetBioInterpTrackSynchronizedStructArrays(ArrayPropertyBase arrayProperty, out List<ArrayProperty<StructProperty>> syncedArrays)
        {
            syncedArrays = null;
            if (CurrentLoadedExport?.IsA("BioInterpTrack") != true)
            {
                return false;
            }

            string secondaryArrayName = GetBioInterpTrackSecondaryArrayName();
            if (secondaryArrayName == null || (arrayProperty.Name.Name != "m_aTrackKeys" && arrayProperty.Name.Name != secondaryArrayName))
            {
                return false;
            }

            var trackKeys = GetOrCreateRootStructArray("m_aTrackKeys", "BioTrackKey");
            var secondaryArray = GetOrCreateRootStructArray(secondaryArrayName, null);
            if (trackKeys is null || secondaryArray is null)
            {
                return false;
            }

            syncedArrays = [trackKeys, secondaryArray];
            return true;
        }

        private string GetBioInterpTrackSecondaryArrayName()
        {
            if (CurrentLoadedExport.IsA("BioEvtSysTrackLighting")) return "m_aLightingKeys";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackLookAt")) return "m_aLookAtKeys";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackProp")) return "m_aPropKeys";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackSetFacing")) return "m_aFacingKeys";
            if (CurrentLoadedExport.IsA("SFXGameInterpTrackProcFoley")) return "m_aProcFoleyStartStopKeys";
            if (CurrentLoadedExport.IsA("SFXInterpTrackPlayFaceOnlyVO")) return "m_aFOVOKeys";
            if (CurrentLoadedExport.IsA("SFXInterpTrackToggleBase")) return "m_aToggleKeyData";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackDOF")) return "m_aDOFData";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackGesture")) return "m_aGestures";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackInterrupt")) return "m_aInterruptData";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackSubtitles")) return "m_aSubtitleData";
            if (CurrentLoadedExport.IsA("BioEvtSysTrackSwitchCamera")) return "m_aCameras";
            if (CurrentLoadedExport.IsA("BioInterpTrackRotationMode")) return "EventTrack";
            if (CurrentLoadedExport.IsA("SFXGameInterpTrackWwiseMicLock")) return "m_aMicLockKeys";
            if (CurrentLoadedExport.IsA("SFXInterpTrackAttachCrustEffect")) return "m_aCrustEffectKeyData";
            if (CurrentLoadedExport.IsA("SFXInterpTrackBlackScreen")) return "m_aBlackScreenKeyData";
            if (CurrentLoadedExport.IsA("SFXInterpTrackLightEnvQuality")) return "m_aLightEnvKeyData";
            if (CurrentLoadedExport.IsA("SFXInterpTrackMovieBase")) return "m_aMovieKeyData";
            if (CurrentLoadedExport.IsA("SFXInterpTrackSetPlayerNearClipPlane")) return "m_aNearClipKeyData";
            if (CurrentLoadedExport.IsA("SFXInterpTrackSetWeaponInstant")) return "m_aWeaponClassKeyData";
            return null;
        }

        private bool TryGetInterpTrackMoveSynchronizedStructArrays(UPropertyTreeViewEntry tvi, ArrayPropertyBase arrayProperty, out List<ArrayProperty<StructProperty>> syncedArrays)
        {
            syncedArrays = null;
            if (!string.Equals(CurrentLoadedExport?.ClassName, "InterpTrackMove", StringComparison.Ordinal))
            {
                return false;
            }

            var owningStruct = GetOwningStructProperty(tvi, arrayProperty);
            if (arrayProperty.Name.Name != "Points"
                || owningStruct?.Name.Name is not ("PosTrack" or "EulerTrack" or "LookupTrack"))
            {
                return false;
            }

            var posTrack = CurrentLoadedProperties.GetProp<StructProperty>("PosTrack");
            var eulerTrack = CurrentLoadedProperties.GetProp<StructProperty>("EulerTrack");
            var lookupTrack = CurrentLoadedProperties.GetProp<StructProperty>("LookupTrack");
            var posPoints = GetOrCreateChildStructArray(posTrack, "Points", "InterpCurvePointVector");
            var eulerPoints = GetOrCreateChildStructArray(eulerTrack, "Points", "InterpCurvePointVector");
            var lookupPoints = GetOrCreateChildStructArray(lookupTrack, "Points", "InterpLookupPoint");
            if (posPoints is null || eulerPoints is null || lookupPoints is null)
            {
                return false;
            }

            syncedArrays = [posPoints, eulerPoints, lookupPoints];
            return true;
        }

        private void SyncInterpTrackMovePointTimesForEditedProperty(UPropertyTreeViewEntry tvi, float newValue)
        {
            if (!TryGetInterpTrackMovePointPropertyContext(tvi, out int pointIndex))
            {
                return;
            }

            SyncInterpTrackMovePointTimes(pointIndex, newValue);
        }

        private bool TryGetInterpTrackMovePointPropertyContext(UPropertyTreeViewEntry tvi, out int pointIndex)
        {
            pointIndex = -1;
            if (!string.Equals(CurrentLoadedExport?.ClassName, "InterpTrackMove", StringComparison.Ordinal)
                || tvi?.Property is not FloatProperty floatProperty
                || floatProperty.Name.Name is not ("InVal" or "Time")
                || tvi.UPParent?.Property is not StructProperty
                || tvi.UPParent.UPParent?.Property is not ArrayProperty<StructProperty> pointsArray
                || pointsArray.Name.Name != "Points")
            {
                return false;
            }

            var owningStruct = tvi.UPParent.UPParent.UPParent?.Property as StructProperty;
            if (owningStruct?.Name.Name is not ("PosTrack" or "EulerTrack" or "LookupTrack"))
            {
                return false;
            }

            pointIndex = tvi.UPParent.UPParent.ChildrenProperties.IndexOf(tvi.UPParent);
            return pointIndex >= 0;
        }

        private void SyncInterpTrackMovePointTimes(int pointIndex, float newValue)
        {
            var posTrack = CurrentLoadedProperties.GetProp<StructProperty>("PosTrack");
            var eulerTrack = CurrentLoadedProperties.GetProp<StructProperty>("EulerTrack");
            var lookupTrack = CurrentLoadedProperties.GetProp<StructProperty>("LookupTrack");

            var posPoints = posTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            var eulerPoints = eulerTrack?.GetProp<ArrayProperty<StructProperty>>("Points");
            var lookupPoints = lookupTrack?.GetProp<ArrayProperty<StructProperty>>("Points");

            SetSyncedPointTime(posPoints, pointIndex, "InVal", newValue);
            SetSyncedPointTime(eulerPoints, pointIndex, "InVal", newValue);
            SetSyncedPointTime(lookupPoints, pointIndex, "Time", newValue);
        }

        private static void SetSyncedPointTime(ArrayProperty<StructProperty> pointsArray, int pointIndex, string propertyName, float newValue)
        {
            if (pointsArray == null || pointIndex < 0 || pointIndex >= pointsArray.Count)
            {
                return;
            }

            pointsArray[pointIndex].Properties.AddOrReplaceProp(new FloatProperty(newValue, propertyName));
        }

        private ArrayProperty<StructProperty> GetOrCreateRootStructArray(string arrayName, string reference)
        {
            var array = CurrentLoadedProperties.GetProp<ArrayProperty<StructProperty>>(arrayName);
            if (array is null)
            {
                array = new ArrayProperty<StructProperty>(arrayName) { Reference = reference };
                CurrentLoadedProperties.AddOrReplaceProp(array);
            }

            return array;
        }

        private static ArrayProperty<StructProperty> GetOrCreateChildStructArray(StructProperty parentStruct, string arrayName, string reference)
        {
            if (parentStruct is null)
            {
                return null;
            }

            var array = parentStruct.Properties.GetProp<ArrayProperty<StructProperty>>(arrayName);
            if (array is null)
            {
                array = new ArrayProperty<StructProperty>(arrayName) { Reference = reference };
                parentStruct.Properties.AddOrReplaceProp(array);
            }

            return array;
        }

        private static StructProperty GetOwningStructProperty(UPropertyTreeViewEntry tvi, ArrayPropertyBase arrayProperty)
        {
            if (tvi.Property == arrayProperty)
            {
                return tvi.UPParent?.Property as StructProperty;
            }

            if (tvi.UPParent?.Property == arrayProperty)
            {
                return tvi.UPParent.UPParent?.Property as StructProperty;
            }

            return null;
        }

        private static string GetFallbackStructType(ArrayProperty<StructProperty> arrayProperty, UPropertyTreeViewEntry tvi)
        {
            if (!string.IsNullOrEmpty(arrayProperty.Reference))
            {
                return arrayProperty.Reference;
            }

            return arrayProperty.Name.Name switch
            {
                "m_aGestures" => "BioGestureData",
                "m_aTrackKeys" => "BioTrackKey",
                "Sounds" => "SoundTrackKey",
                "Points" when GetOwningStructProperty(tvi, arrayProperty)?.Name.Name == "LookupTrack" => "InterpLookupPoint",
                "Points" => "InterpCurvePointVector",
                _ => null,
            };
        }

        private StructProperty CreateStructArrayElement(ArrayProperty<StructProperty> arrayProperty, string containingType, bool isInImmutable, string fallbackStructType = null, int sourceIndex = -1)
        {
            if (arrayProperty.Count > 0)
            {
                int cloneIndex = Math.Clamp(sourceIndex, 0, arrayProperty.Count - 1);
                return arrayProperty[cloneIndex].DeepClone();
            }

            string typeName = fallbackStructType;
            if (typeName is null)
            {
                PropertyInfo p = GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, arrayProperty.Name, containingType);
                if (p == null)
                {
                    ExportEntry exportToBuildFor = CurrentLoadedExport.Class as ExportEntry ?? CurrentLoadedExport;
                    ClassInfo classInfo = GlobalUnrealObjectInfo.generateClassInfo(exportToBuildFor);
                    p = GlobalUnrealObjectInfo.GetPropertyInfo(Pcc.Game, arrayProperty.Name, containingType, classInfo);
                }

                typeName = p?.Reference;
            }

            if (typeName is null)
            {
                return null;
            }

            PropertyCollection props = GlobalUnrealObjectInfo.getDefaultStructValue(Pcc.Game, typeName, true, Pcc);
            return new StructProperty(typeName, props, isImmutable: isInImmutable || GlobalUnrealObjectInfo.IsImmutable(typeName, Pcc.Game));
        }

        private static void InitializeSyncedStructArrayElement(StructProperty element, ArrayProperty<StructProperty> arrayProperty, int sourceIndex)
        {
            switch (element.StructType)
            {
                case "BioTrackKey":
                    SetIncrementedFloatPropertyFromSource(element, arrayProperty, "fTime", sourceIndex);
                    break;
                case "InterpCurvePointVector":
                    SetIncrementedFloatPropertyFromSource(element, arrayProperty, "InVal", sourceIndex);
                    break;
                case "InterpLookupPoint":
                    SetIncrementedFloatPropertyFromSource(element, arrayProperty, "Time", sourceIndex);
                    break;
            }
        }

        private static void SetIncrementedFloatPropertyFromSource(StructProperty element, ArrayProperty<StructProperty> arrayProperty, string propertyName, int sourceIndex)
        {
            float value = element.GetProp<FloatProperty>(propertyName)?.Value ?? 0f;
            if (sourceIndex >= 0 && sourceIndex < arrayProperty.Count)
            {
                value = arrayProperty[sourceIndex].GetProp<FloatProperty>(propertyName)?.Value ?? value;
            }

            if (arrayProperty.Count > 0)
            {
                value += 1f;
            }

            element.Properties.AddOrReplaceProp(new FloatProperty(value, propertyName));
        }

        private bool IsInImmutable(UPropertyTreeViewEntry tvi)
        {
            if (tvi?.Property == null)
                return false; // The root

            if (tvi.Property is StructProperty sp && sp.IsImmutable)
                return true;

            return IsInImmutable(tvi.UPParent);
        }

        private void RemoveArrayElement()
        {
            RemoveArrayElement(SelectedItem);
        }

        private void RemoveArrayElement(UPropertyTreeViewEntry node)
        {
            if (node is UPropertyTreeViewEntry tvi
             && tvi.UPParent?.Property is ArrayPropertyBase arrayProperty)
            {
                int index = tvi.UPParent.ChildrenProperties.IndexOf(tvi);
                if (index >= 0)
                {
                    if (index >= arrayProperty.Count)
                    {
                        Debug.WriteLine($"Array/tree desync while removing element. Tree index={index}, array count={arrayProperty.Count}. Rescanning tree.");
                        ForcedRescanOffset = (int)arrayProperty.StartOffset;
                        StartScan();
                        return;
                    }

                    if (arrayProperty.Properties.HasExactly(1))
                    {
                        ForcedRescanOffset = (int)arrayProperty.StartOffset;
                    }
                    else
                    {
                        ForcedRescanOffset = (int)arrayProperty[index == arrayProperty.Count - 1 ? index - 1 : index].StartOffset;
                    }

                    if (TryGetSynchronizedStructArrays(tvi, arrayProperty, out var syncedArrays))
                    {
                        foreach (var syncedArray in syncedArrays.Where(a => index < a.Count))
                        {
                            syncedArray.RemoveAt(index);
                        }
                    }
                    else
                    {
                        arrayProperty.RemoveAt(index);
                    }

                    ResetPropertyFilterPreState();
                    WriteCurrentLoadedPropertiesAndReload();
                }
                else
                {
                    Debug.WriteLine("DIDN'T REMOVE ANYTHING!");
                }
            }
        }

        public override void Dispose()
        {
            ClosePropertyInfoPopup();
            QuickMetadata_Dispose();
            DisposeVoAudioPreview();
            DisposeTextureSidePane();
            pendingPropertyDataReload?.Abort();
            pendingPropertyDataReload = null;
            CancelPendingPropertyTreeRestores();
            Settings.StaticPropertyChanged -= SettingChanged;
            _scanGeneration++;

            if (Interpreter_Hexbox != null)
            {
                if (Interpreter_Hexbox.ByteProvider != null)
                {
                    Interpreter_Hexbox.ByteProvider.Changed -= Interpreter_Hexbox_BytesChanged;
                    Interpreter_Hexbox.ByteProvider = null;
                }
                Interpreter_Hexbox.SelectionStartChanged -= hb1_SelectionChanged;
                Interpreter_Hexbox.SelectionLengthChanged -= hb1_SelectionChanged;
                Interpreter_Hexbox.InsertActiveChanged -= Interpreter_Hexbox_InsertActiveChanged;
            }

            Interpreter_Hexbox = null;
            CurrentLoadedExport = null;
            CurrentLoadedProperties = null;
            OverrideLoadedProperties = null;
            _cachedScanNameChoices = null;
            _editorSelectedNode = null;
            SelectedItem = null;
            TreeSelectedItem = null;
            ParentNameList = null;
            CurrentObjectPropertyChoices = [];
            if (Value_ComboBox != null)
            {
                Value_ComboBox.ItemsSource = null;
            }
            //needed because wpf controls can take a loong time to get garbage collected,
            //so we need to sever all links to the IMEPackage immediately if we want it to be cleaned up in a timely fashion
            ClearTree(PropertyNodes);
            PropertyNodes.Clear();
            Interpreter_TreeView = null;

            static void ClearTree(ObservableCollectionExtended<UPropertyTreeViewEntry> treeViewEntries)
            {
                foreach (UPropertyTreeViewEntry tve in treeViewEntries)
                {
                    tve.AttachedExport = null;
                    tve.InlineNameChoicesOverride = null;
                    tve.LinkedNode = null;
                    tve.SecondLinkedNode = null;
                    if (tve.ChildrenProperties.Count > 0)
                    {
                        ClearTree(tve.ChildrenProperties);
                    }
                }
            }
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                var elhw = new ExportLoaderHostedWindow(new InterpreterExportLoader(), CurrentLoadedExport)
                {
                    Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {Pcc.FilePath}"
                };
                elhw.Show();
            }
        }

        private void MoveArrayElement(bool up, UPropertyTreeViewEntry targetItem = null)
        {
            if ((targetItem ?? SelectedItem) is UPropertyTreeViewEntry tvi && tvi.Property != null && tvi.UPParent?.Property is ArrayPropertyBase arrayProperty)
            {
                int index = tvi.UPParent.ChildrenProperties.IndexOf(tvi);
                int swapIndex = up ? index - 1 : index + 1;
                if (index < 0 || swapIndex < 0 || swapIndex >= arrayProperty.Count)
                {
                    return;
                }

                SelectedNodePath = $"{GetNodePath(tvi.UPParent)}.{swapIndex}";
                ForcedRescanOffset = 0;
                if (TryGetSynchronizedStructArrays(tvi, arrayProperty, out var syncedArrays))
                {
                    foreach (var syncedArray in syncedArrays)
                    {
                        if (index < syncedArray.Count && swapIndex < syncedArray.Count)
                        {
                            syncedArray.SwapElements(index, swapIndex);
                        }
                    }

                    if (TryGetInterpTrackMoveSynchronizedStructArrays(tvi, arrayProperty, out _)
                        && arrayProperty is ArrayProperty<StructProperty> pointArray)
                    {
                        SyncInterpTrackMovePointTimesFromSourceArray(pointArray, index, swapIndex);
                    }
                }
                else
                {
                    arrayProperty.SwapElements(index, swapIndex);
                }
                ResetPropertyFilterPreState();
                WriteCurrentLoadedPropertiesAndReload();
            }
        }

        private void MoveArrayElementToIndex(int destinationIndex, UPropertyTreeViewEntry targetItem = null)
        {
            if ((targetItem ?? SelectedItem) is UPropertyTreeViewEntry tvi && tvi.Property != null && tvi.UPParent?.Property is ArrayPropertyBase arrayProperty)
            {
                int index = tvi.UPParent.ChildrenProperties.IndexOf(tvi);
                if (index < 0 || destinationIndex < 0 || destinationIndex >= arrayProperty.Count || index == destinationIndex)
                {
                    return;
                }

                SelectedNodePath = $"{GetNodePath(tvi.UPParent)}.{destinationIndex}";
                ForcedRescanOffset = 0;

                if (destinationIndex < index)
                {
                    if (TryGetSynchronizedStructArrays(tvi, arrayProperty, out var syncedArrays))
                    {
                        for (int i = index; i > destinationIndex; i--)
                        {
                            foreach (var syncedArray in syncedArrays)
                            {
                                if (i < syncedArray.Count && i - 1 >= 0)
                                {
                                    syncedArray.SwapElements(i, i - 1);
                                }
                            }
                        }

                        if (TryGetInterpTrackMoveSynchronizedStructArrays(tvi, arrayProperty, out _)
                            && arrayProperty is ArrayProperty<StructProperty> pointArray)
                        {
                            SyncInterpTrackMovePointTimesFromSourceArray(pointArray, Enumerable.Range(destinationIndex, index - destinationIndex + 1).ToArray());
                        }
                    }
                    else
                    {
                        for (int i = index; i > destinationIndex; i--)
                        {
                            arrayProperty.SwapElements(i, i - 1);
                        }
                    }
                }
                else
                {
                    if (TryGetSynchronizedStructArrays(tvi, arrayProperty, out var syncedArrays))
                    {
                        for (int i = index; i < destinationIndex; i++)
                        {
                            foreach (var syncedArray in syncedArrays)
                            {
                                if (i >= 0 && i + 1 < syncedArray.Count)
                                {
                                    syncedArray.SwapElements(i, i + 1);
                                }
                            }
                        }

                        if (TryGetInterpTrackMoveSynchronizedStructArrays(tvi, arrayProperty, out _)
                            && arrayProperty is ArrayProperty<StructProperty> pointArray)
                        {
                            SyncInterpTrackMovePointTimesFromSourceArray(pointArray, Enumerable.Range(index, destinationIndex - index + 1).ToArray());
                        }
                    }
                    else
                    {
                        for (int i = index; i < destinationIndex; i++)
                        {
                            arrayProperty.SwapElements(i, i + 1);
                        }
                    }
                }

                ResetPropertyFilterPreState();
                WriteCurrentLoadedPropertiesAndReload();
            }
        }

        private void SyncInterpTrackMovePointTimesFromSourceArray(ArrayProperty<StructProperty> sourceArray, params int[] affectedIndexes)
        {
            if (sourceArray == null || affectedIndexes == null)
            {
                return;
            }

            string sourcePropertyName = sourceArray.Reference == "InterpLookupPoint" ? "Time" : "InVal";
            foreach (int pointIndex in affectedIndexes.Distinct())
            {
                if (pointIndex < 0 || pointIndex >= sourceArray.Count)
                {
                    continue;
                }

                float syncedValue = sourceArray[pointIndex].GetProp<FloatProperty>(sourcePropertyName)?.Value ?? 0f;
                SyncInterpTrackMovePointTimes(pointIndex, syncedValue);
            }
        }

        private void ColorPicker_Closed(object sender, RoutedEventArgs e)
        {
            if (!_hasPendingColorPickerChange)
            {
                return;
            }

            _hasPendingColorPickerChange = false;
            WriteCurrentLoadedProperties(reloadPropertyData: false);
        }

        private void ApplyInterpTrackMoveShiftButton(UPropertyTreeViewEntry topLevelTree)
        {
            if (!PackageEditorExperimentsM.CanShiftInterpTrackMove(CurrentLoadedExport))
            {
                return;
            }

            UPropertyTreeViewEntry posTrackNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property is StructProperty { Name.Name: "PosTrack" });
            UPropertyTreeViewEntry eulerTrackNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property is StructProperty { Name.Name: "EulerTrack" });
            UPropertyTreeViewEntry lookupTrackNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property is StructProperty { Name.Name: "LookupTrack" });

            UPropertyTreeViewEntry targetNode = posTrackNode ?? eulerTrackNode ?? lookupTrackNode;
            if (targetNode != null)
            {
                targetNode.ShowShiftInterpTrackMoveButton = true;
            }

            ApplyInterpTrackMovePointFieldShiftButtons(posTrackNode, "PosTrack", InterpTrackPointShiftFieldKind.PositionVector);
            ApplyInterpTrackMovePointFieldShiftButtons(eulerTrackNode, "EulerTrack", InterpTrackPointShiftFieldKind.RotationVector);
            ApplyInterpTrackMovePointFieldShiftButtons(lookupTrackNode, "LookupTrack", InterpTrackPointShiftFieldKind.None);
        }

        private static void ApplyInterpTrackMovePointFieldShiftButtons(
            UPropertyTreeViewEntry trackNode,
            string trackName,
            InterpTrackPointShiftFieldKind vectorShiftKind)
        {
            if (trackNode is null)
            {
                return;
            }

            UPropertyTreeViewEntry pointsNode = trackNode.ChildrenProperties
                .FirstOrDefault(child => child.Property is ArrayProperty<StructProperty> { Name.Name: "Points" });
            if (pointsNode is null)
            {
                return;
            }

            foreach (UPropertyTreeViewEntry pointNode in pointsNode.ChildrenProperties)
            {
                foreach (UPropertyTreeViewEntry fieldNode in pointNode.ChildrenProperties)
                {
                    if (fieldNode.Property is FloatProperty { Name.Name: "InVal" or "Time" })
                    {
                        fieldNode.ShiftInterpTrackPointFieldKind = InterpTrackPointShiftFieldKind.Time;
                        fieldNode.ShiftInterpTrackPointFieldTrackName = trackName;
                    }
                    else if (vectorShiftKind != InterpTrackPointShiftFieldKind.None
                             && fieldNode.Property is StructProperty { StructType: "Vector", Name.Name: "OutVal" or "ArriveTangent" or "LeaveTangent" })
                    {
                        fieldNode.ShiftInterpTrackPointFieldKind = vectorShiftKind;
                        fieldNode.ShiftInterpTrackPointFieldTrackName = trackName;
                    }
                }
            }
        }

        private void MergeLinkedTrackRows(UPropertyTreeViewEntry topLevelTree)
        {
            if (topLevelTree is null || CurrentLoadedExport is null)
            {
                return;
            }

            if (CurrentLoadedExport.IsA("InterpTrackMove"))
            {
                MergeInterpTrackMoveRows(topLevelTree);
                return;
            }

            if (CurrentLoadedExport.IsA("BioInterpTrack") != true)
            {
                return;
            }

            string secondaryArrayName = GetBioInterpTrackSecondaryArrayName();
            if (secondaryArrayName is null)
            {
                return;
            }

            UPropertyTreeViewEntry trackKeysNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property?.Name.Name == "m_aTrackKeys");
            UPropertyTreeViewEntry secondaryNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property?.Name.Name == secondaryArrayName);
            if (trackKeysNode is null || secondaryNode is null)
            {
                return;
            }

            trackKeysNode.IsVisible = false;
            secondaryNode.LinkedNode = trackKeysNode;

            int linkedCount = Math.Min(trackKeysNode.ChildrenProperties.Count, secondaryNode.ChildrenProperties.Count);
            for (int i = 0; i < linkedCount; i++)
            {
                LinkTrackRows(secondaryNode.ChildrenProperties[i], trackKeysNode.ChildrenProperties[i]);
            }
        }

        private static void LinkTrackRows(UPropertyTreeViewEntry primaryNode, UPropertyTreeViewEntry linkedNode)
        {
            if (primaryNode is null || linkedNode is null)
            {
                return;
            }

            primaryNode.LinkedNode = linkedNode;

            int linkedCount = Math.Min(primaryNode.ChildrenProperties.Count, linkedNode.ChildrenProperties.Count);
            for (int i = 0; i < linkedCount; i++)
            {
                LinkTrackRows(primaryNode.ChildrenProperties[i], linkedNode.ChildrenProperties[i]);
            }
        }

        private static void LinkTrackRows(UPropertyTreeViewEntry primaryNode, UPropertyTreeViewEntry linkedNode, UPropertyTreeViewEntry secondLinkedNode)
        {
            if (primaryNode is null)
            {
                return;
            }

            if (linkedNode is not null)
            {
                primaryNode.LinkedNode = linkedNode;
            }

            if (secondLinkedNode is not null)
            {
                primaryNode.SecondLinkedNode = secondLinkedNode;
            }

            for (int i = 0; i < primaryNode.ChildrenProperties.Count; i++)
            {
                LinkTrackRows(
                    primaryNode.ChildrenProperties[i],
                    linkedNode?.ChildrenProperties.ElementAtOrDefault(i),
                    secondLinkedNode?.ChildrenProperties.ElementAtOrDefault(i));
            }
        }

        private static void MergeInterpTrackMoveRows(UPropertyTreeViewEntry topLevelTree)
        {
            UPropertyTreeViewEntry posTrackNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property?.Name.Name == "PosTrack");
            UPropertyTreeViewEntry eulerTrackNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property?.Name.Name == "EulerTrack");
            UPropertyTreeViewEntry lookupTrackNode = topLevelTree.ChildrenProperties.FirstOrDefault(node => node.Property?.Name.Name == "LookupTrack");
            if (posTrackNode is null || eulerTrackNode is null || lookupTrackNode is null)
            {
                return;
            }

            eulerTrackNode.IsVisible = false;
            lookupTrackNode.IsVisible = false;
            LinkTrackRows(posTrackNode, eulerTrackNode, lookupTrackNode);
        }
    }

    public enum InterpTrackPointShiftFieldKind
    {
        None,
        PositionVector,
        RotationVector,
        Time
    }

    internal enum OutOfOrderTimestampShiftAction
    {
        Cancel,
        ProceedSingleKey,
        ShiftEntireTrackEquivalently
    }

    internal readonly record struct InterpTrackTimestampOrderCheck(
        bool IsOutOfOrder,
        string TrackName,
        string PropertyName,
        int PointIndex,
        float OldTime,
        float NewTime,
        float? PreviousKeyTime,
        float? NextKeyTime);

    [DebuggerDisplay("UPropertyTreeViewEntry | {" + nameof(DisplayName) + "}")]
    public class UPropertyTreeViewEntry : NotifyPropertyChangedBase, ITreeItem
    {
        public bool HasTooManyChildrenToDisplay { get; set; }
        public ExportEntry AttachedExport;
        private string _colorStructCode;
        /// <summary>
        /// This property is used as a databinding workaround for when colorpicker is used as we can't convert back with a reference to the struct.
        /// </summary>
        public string ColorStructCode
        {
            get
            {
                if (Property is StructProperty colorStruct)
                {
                    if (colorStruct.StructType == "Color")
                    {
                        if (_colorStructCode != null) return _colorStructCode;

                        var a = colorStruct.GetProp<ByteProperty>("A");
                        var r = colorStruct.GetProp<ByteProperty>("R");
                        var g = colorStruct.GetProp<ByteProperty>("G");
                        var b = colorStruct.GetProp<ByteProperty>("B");
                        if (a == null || r == null || g == null || b == null) return null;

                        return _colorStructCode = $"#{a.Value:X2}{r.Value:X2}{g.Value:X2}{b.Value:X2}";
                    }
                    if (colorStruct.StructType == "LinearColor")
                    {
                        if (_colorStructCode != null) return _colorStructCode;

                        var a = colorStruct.GetProp<FloatProperty>("A");
                        var r = colorStruct.GetProp<FloatProperty>("R");
                        var g = colorStruct.GetProp<FloatProperty>("G");
                        var b = colorStruct.GetProp<FloatProperty>("B");
                        if (a == null || r == null || g == null || b == null) return null;

                        //The picker edits it as linear floats, without quantizing or clamping them
                        return _colorStructCode = Color.FromScRgb(a.Value, r.Value, g.Value, b.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                }

                return null;
            }
            set
            {
                if (_colorStructCode == value || string.IsNullOrWhiteSpace(value))
                {
                    return;
                }

                Color newColor;
                try
                {
                    if (new ColorConverter().ConvertFromString(null, System.Globalization.CultureInfo.InvariantCulture, value) is not Color parsedColor)
                    {
                        return;
                    }
                    newColor = parsedColor;
                }
                catch (FormatException)
                {
                    return;
                }

                if (Property is StructProperty { StructType: "Color" } colorStruct)
                {
                    var a = colorStruct.GetProp<ByteProperty>("A");
                    var r = colorStruct.GetProp<ByteProperty>("R");
                    var g = colorStruct.GetProp<ByteProperty>("G");
                    var b = colorStruct.GetProp<ByteProperty>("B");
                    if (a == null || r == null || g == null || b == null) return;

                    a.Value = newColor.A;
                    r.Value = newColor.R;
                    g.Value = newColor.G;
                    b.Value = newColor.B;

                    _colorStructCode = value;
                    OnPropertyChanged();
                }
                else if (Property is StructProperty { StructType: "LinearColor" } linColStruct)
                {
                    var a = linColStruct.GetProp<FloatProperty>("A");
                    var r = linColStruct.GetProp<FloatProperty>("R");
                    var g = linColStruct.GetProp<FloatProperty>("G");
                    var b = linColStruct.GetProp<FloatProperty>("B");
                    if (a == null || r == null || g == null || b == null) return;

                    a.Value = newColor.ScA;
                    r.Value = newColor.ScR;
                    g.Value = newColor.ScG;
                    b.Value = newColor.ScB;

                    _colorStructCode = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>What the color picker shown for a Color or LinearColor struct edits</summary>
        public LegendaryExplorer.SharedUI.Controls.ColorPickerKind ColorPickerKind => Property is StructProperty { StructType: "LinearColor" }
            ? LegendaryExplorer.SharedUI.Controls.ColorPickerKind.HdrFloat
            : LegendaryExplorer.SharedUI.Controls.ColorPickerKind.Byte;

        private bool isSelected;
        public bool IsSelected
        {
            get => isSelected;
            set => SetProperty(ref isSelected, value);
        }

        private bool isExpanded;
        public bool IsExpanded
        {
            get => isExpanded;
            set => SetProperty(ref isExpanded, value);
        }

        private bool _isBaseVisible = true;
        private bool _isVisibleByFilter = true;
        internal bool IsBaseVisible => _isBaseVisible;
        public bool IsVisible
        {
            get => _isBaseVisible && _isVisibleByFilter;
            set
            {
                bool previousVisible = IsVisible;
                _isBaseVisible = value;
                if (IsVisible != previousVisible)
                {
                    OnPropertyChanged();
                }
            }
        }

        internal bool IsVisibleByFilter
        {
            get => _isVisibleByFilter;
            set
            {
                bool previousVisible = IsVisible;
                _isVisibleByFilter = value;
                if (IsVisible != previousVisible)
                {
                    OnPropertyChanged(nameof(IsVisible));
                }
            }
        }

        private UPropertyTreeViewEntry _linkedNode;
        public UPropertyTreeViewEntry LinkedNode
        {
            get => _linkedNode;
            set
            {
                if (ReferenceEquals(_linkedNode, value))
                {
                    return;
                }

                if (_linkedNode is not null)
                {
                    _linkedNode.PropertyChanged -= LinkedNodeOnPropertyChanged;
                }

                if (SetProperty(ref _linkedNode, value))
                {
                    if (_linkedNode is not null)
                    {
                        _linkedNode.PropertyChanged += LinkedNodeOnPropertyChanged;
                    }

                    OnPropertyChanged(nameof(HasLinkedNode));
                    OnPropertyChanged(nameof(LinkedDisplayName));
                    OnPropertyChanged(nameof(LinkedEditableValue));
                    OnPropertyChanged(nameof(LinkedParsedValue));
                    OnPropertyChanged(nameof(LinkedPropertyType));
                    OnPropertyChanged(nameof(IsLinkedEditorSelected));
                    OnPropertyChanged(nameof(LinkedInlineEditorValue));
                    OnPropertyChanged(nameof(LinkedInlineObjectDisplayValue));
                    OnPropertyChanged(nameof(LinkedInlineObjectIndexValue));
                    OnPropertyChanged(nameof(LinkedInlineNameChoices));
                    OnPropertyChanged(nameof(LinkedInlineNameValue));
                    OnPropertyChanged(nameof(LinkedInlineNameIndexValue));
                    OnPropertyChanged(nameof(LinkedInlineEnumChoices));
                    OnPropertyChanged(nameof(LinkedInlineEnumValue));
                    OnPropertyChanged(nameof(ShowLinkedNumericInlineEditor));
                    OnPropertyChanged(nameof(ShowLinkedObjectInlineEditor));
                    OnPropertyChanged(nameof(ShowLinkedNameInlineEditor));
                    OnPropertyChanged(nameof(ShowLinkedEnumInlineEditor));
                    OnPropertyChanged(nameof(ShowLinkedEditableTextBlock));
                    OnPropertyChanged(nameof(ShowLinkedParsedValue));
                    OnPropertyChanged(nameof(ShowLinkedShiftInterpTrackPointFieldButton));
                }
            }
        }

        private void LinkedNodeOnPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DisplayName) or nameof(EditableValue) or nameof(ParsedValue) or nameof(PropertyType) or nameof(IsEditorSelected) or nameof(IsInlineEditing)
                or nameof(InlineEditorValue) or nameof(InlineObjectDisplayValue) or nameof(InlineObjectIndexValue) or nameof(InlineNameValue) or nameof(InlineNameIndexValue)
                or nameof(InlineEnumValue) or nameof(InlineEnumChoices)
                or nameof(ShowEditableTextBlock) or nameof(ShowNameInlineEditor) or nameof(ShowNumericInlineEditor) or nameof(ShowObjectInlineEditor) or nameof(ShowEnumInlineEditor))
            {
                switch (e.PropertyName)
                {
                    case nameof(DisplayName):
                        OnPropertyChanged(nameof(LinkedDisplayName));
                        break;
                    case nameof(EditableValue):
                        OnPropertyChanged(nameof(LinkedEditableValue));
                        break;
                    case nameof(ParsedValue):
                        OnPropertyChanged(nameof(LinkedParsedValue));
                        OnPropertyChanged(nameof(ShowLinkedParsedValue));
                        break;
                    case nameof(PropertyType):
                        OnPropertyChanged(nameof(LinkedPropertyType));
                        break;
                    case nameof(IsEditorSelected):
                        OnPropertyChanged(nameof(IsLinkedEditorSelected));
                        break;
                    case nameof(IsInlineEditing):
                        OnPropertyChanged(nameof(IsLinkedInlineEditing));
                        break;
                    case nameof(InlineEditorValue):
                        OnPropertyChanged(nameof(LinkedInlineEditorValue));
                        break;
                    case nameof(InlineObjectDisplayValue):
                        OnPropertyChanged(nameof(LinkedInlineObjectDisplayValue));
                        break;
                    case nameof(InlineObjectIndexValue):
                        OnPropertyChanged(nameof(LinkedInlineObjectIndexValue));
                        break;
                    case nameof(InlineNameValue):
                        OnPropertyChanged(nameof(LinkedInlineNameValue));
                        break;
                    case nameof(InlineNameIndexValue):
                        OnPropertyChanged(nameof(LinkedInlineNameIndexValue));
                        break;
                    case nameof(InlineEnumChoices):
                        OnPropertyChanged(nameof(LinkedInlineEnumChoices));
                        break;
                    case nameof(InlineEnumValue):
                        OnPropertyChanged(nameof(LinkedInlineEnumValue));
                        break;
                    case nameof(ShowNameInlineEditor):
                        OnPropertyChanged(nameof(ShowLinkedNameInlineEditor));
                        break;
                    case nameof(ShowNumericInlineEditor):
                        OnPropertyChanged(nameof(ShowLinkedNumericInlineEditor));
                        break;
                    case nameof(ShowObjectInlineEditor):
                        OnPropertyChanged(nameof(ShowLinkedObjectInlineEditor));
                        break;
                    case nameof(ShowEnumInlineEditor):
                        OnPropertyChanged(nameof(ShowLinkedEnumInlineEditor));
                        break;
                    case nameof(ShowEditableTextBlock):
                        OnPropertyChanged(nameof(ShowLinkedEditableTextBlock));
                        break;
                }
            }
        }

        public bool HasLinkedNode => LinkedNode is not null;
        public string LinkedDisplayName => LinkedNode?.DisplayName ?? "";
        public string LinkedEditableValue
        {
            get => LinkedNode?.EditableValue ?? "";
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.EditableValue = value;
                }
            }
        }
        public string LinkedParsedValue => LinkedNode?.ParsedValue ?? "";
        public string LinkedPropertyType => LinkedNode?.PropertyType ?? "";
        public bool IsLinkedEditorSelected => LinkedNode?.IsEditorSelected == true;
        public bool IsLinkedInlineEditable => LinkedNode?.IsInlineEditable == true;
        public bool ShowLinkedNumericInlineEditor => LinkedNode?.ShowNumericInlineEditor == true;
        public bool ShowLinkedObjectInlineEditor => LinkedNode?.ShowObjectInlineEditor == true;
        public bool ShowLinkedEditableTextBlock => LinkedNode?.ShowEditableTextBlock == true;
        public bool ShowLinkedNameInlineEditor => LinkedNode?.ShowNameInlineEditor == true;
        public bool ShowLinkedEnumInlineEditor => LinkedNode?.ShowEnumInlineEditor == true;
        public bool ShowLinkedParsedValue => LinkedNode?.ShowParsedValue == true;
        public bool ShowLinkedShiftInterpTrackPointFieldButton => LinkedNode?.ShowShiftInterpTrackPointFieldButton == true;
        public IReadOnlyList<IndexedName> LinkedInlineNameChoices => LinkedNode?.InlineNameChoices;
        public IReadOnlyList<NameReference> LinkedInlineEnumChoices => LinkedNode?.InlineEnumChoices;
        public string LinkedInlineEditorValue
        {
            get => LinkedNode?.InlineEditorValue ?? "";
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.InlineEditorValue = value;
                }
            }
        }
        public string LinkedInlineObjectDisplayValue
        {
            get => LinkedNode?.InlineObjectDisplayValue ?? "";
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.InlineObjectDisplayValue = value;
                }
            }
        }
        public string LinkedInlineObjectIndexValue
        {
            get => LinkedNode?.InlineObjectIndexValue ?? "";
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.InlineObjectIndexValue = value;
                }
            }
        }
        public string LinkedInlineNameValue
        {
            get => LinkedNode?.InlineNameValue ?? "";
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.InlineNameValue = value;
                }
            }
        }
        public string LinkedInlineNameIndexValue
        {
            get => LinkedNode?.InlineNameIndexValue ?? "";
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.InlineNameIndexValue = value;
                }
            }
        }
        public NameReference LinkedInlineEnumValue
        {
            get => LinkedNode is null ? default : LinkedNode.InlineEnumValue;
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.InlineEnumValue = value;
                }
            }
        }
        public bool IsLinkedInlineEditing
        {
            get => LinkedNode?.IsInlineEditing == true;
            set
            {
                if (LinkedNode != null)
                {
                    LinkedNode.IsInlineEditing = value;
                }
            }
        }

        private UPropertyTreeViewEntry _secondLinkedNode;
        public UPropertyTreeViewEntry SecondLinkedNode
        {
            get => _secondLinkedNode;
            set
            {
                if (ReferenceEquals(_secondLinkedNode, value))
                {
                    return;
                }

                if (_secondLinkedNode is not null)
                {
                    _secondLinkedNode.PropertyChanged -= SecondLinkedNodeOnPropertyChanged;
                }

                if (SetProperty(ref _secondLinkedNode, value))
                {
                    if (_secondLinkedNode is not null)
                    {
                        _secondLinkedNode.PropertyChanged += SecondLinkedNodeOnPropertyChanged;
                    }

                    OnPropertyChanged(nameof(HasSecondLinkedNode));
                    OnPropertyChanged(nameof(SecondLinkedDisplayName));
                    OnPropertyChanged(nameof(SecondLinkedEditableValue));
                    OnPropertyChanged(nameof(SecondLinkedParsedValue));
                    OnPropertyChanged(nameof(SecondLinkedPropertyType));
                    OnPropertyChanged(nameof(IsSecondLinkedEditorSelected));
                    OnPropertyChanged(nameof(SecondLinkedInlineEditorValue));
                    OnPropertyChanged(nameof(SecondLinkedInlineObjectDisplayValue));
                    OnPropertyChanged(nameof(SecondLinkedInlineObjectIndexValue));
                    OnPropertyChanged(nameof(SecondLinkedInlineNameChoices));
                    OnPropertyChanged(nameof(SecondLinkedInlineNameValue));
                    OnPropertyChanged(nameof(SecondLinkedInlineNameIndexValue));
                    OnPropertyChanged(nameof(SecondLinkedInlineEnumChoices));
                    OnPropertyChanged(nameof(SecondLinkedInlineEnumValue));
                    OnPropertyChanged(nameof(ShowSecondLinkedNumericInlineEditor));
                    OnPropertyChanged(nameof(ShowSecondLinkedObjectInlineEditor));
                    OnPropertyChanged(nameof(ShowSecondLinkedNameInlineEditor));
                    OnPropertyChanged(nameof(ShowSecondLinkedEnumInlineEditor));
                    OnPropertyChanged(nameof(ShowSecondLinkedEditableTextBlock));
                    OnPropertyChanged(nameof(ShowSecondLinkedParsedValue));
                    OnPropertyChanged(nameof(ShowSecondLinkedShiftInterpTrackPointFieldButton));
                }
            }
        }

        private void SecondLinkedNodeOnPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DisplayName) or nameof(EditableValue) or nameof(ParsedValue) or nameof(PropertyType) or nameof(IsEditorSelected) or nameof(IsInlineEditing)
                or nameof(InlineEditorValue) or nameof(InlineObjectDisplayValue) or nameof(InlineObjectIndexValue) or nameof(InlineNameValue) or nameof(InlineNameIndexValue)
                or nameof(InlineEnumValue) or nameof(InlineEnumChoices)
                or nameof(ShowEditableTextBlock) or nameof(ShowNameInlineEditor) or nameof(ShowNumericInlineEditor) or nameof(ShowObjectInlineEditor) or nameof(ShowEnumInlineEditor))
            {
                switch (e.PropertyName)
                {
                    case nameof(DisplayName):
                        OnPropertyChanged(nameof(SecondLinkedDisplayName));
                        break;
                    case nameof(EditableValue):
                        OnPropertyChanged(nameof(SecondLinkedEditableValue));
                        break;
                    case nameof(ParsedValue):
                        OnPropertyChanged(nameof(SecondLinkedParsedValue));
                        OnPropertyChanged(nameof(ShowSecondLinkedParsedValue));
                        break;
                    case nameof(PropertyType):
                        OnPropertyChanged(nameof(SecondLinkedPropertyType));
                        break;
                    case nameof(IsEditorSelected):
                        OnPropertyChanged(nameof(IsSecondLinkedEditorSelected));
                        break;
                    case nameof(IsInlineEditing):
                        OnPropertyChanged(nameof(IsSecondLinkedInlineEditing));
                        break;
                    case nameof(InlineEditorValue):
                        OnPropertyChanged(nameof(SecondLinkedInlineEditorValue));
                        break;
                    case nameof(InlineObjectDisplayValue):
                        OnPropertyChanged(nameof(SecondLinkedInlineObjectDisplayValue));
                        break;
                    case nameof(InlineObjectIndexValue):
                        OnPropertyChanged(nameof(SecondLinkedInlineObjectIndexValue));
                        break;
                    case nameof(InlineNameValue):
                        OnPropertyChanged(nameof(SecondLinkedInlineNameValue));
                        break;
                    case nameof(InlineNameIndexValue):
                        OnPropertyChanged(nameof(SecondLinkedInlineNameIndexValue));
                        break;
                    case nameof(InlineEnumChoices):
                        OnPropertyChanged(nameof(SecondLinkedInlineEnumChoices));
                        break;
                    case nameof(InlineEnumValue):
                        OnPropertyChanged(nameof(SecondLinkedInlineEnumValue));
                        break;
                    case nameof(ShowNameInlineEditor):
                        OnPropertyChanged(nameof(ShowSecondLinkedNameInlineEditor));
                        break;
                    case nameof(ShowNumericInlineEditor):
                        OnPropertyChanged(nameof(ShowSecondLinkedNumericInlineEditor));
                        break;
                    case nameof(ShowObjectInlineEditor):
                        OnPropertyChanged(nameof(ShowSecondLinkedObjectInlineEditor));
                        break;
                    case nameof(ShowEnumInlineEditor):
                        OnPropertyChanged(nameof(ShowSecondLinkedEnumInlineEditor));
                        break;
                    case nameof(ShowEditableTextBlock):
                        OnPropertyChanged(nameof(ShowSecondLinkedEditableTextBlock));
                        break;
                }
            }
        }

        public bool HasSecondLinkedNode => SecondLinkedNode is not null;
        public string SecondLinkedDisplayName => SecondLinkedNode?.DisplayName ?? "";
        public string SecondLinkedEditableValue
        {
            get => SecondLinkedNode?.EditableValue ?? "";
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.EditableValue = value;
                }
            }
        }
        public string SecondLinkedParsedValue => SecondLinkedNode?.ParsedValue ?? "";
        public string SecondLinkedPropertyType => SecondLinkedNode?.PropertyType ?? "";
        public bool IsSecondLinkedEditorSelected => SecondLinkedNode?.IsEditorSelected == true;
        public bool IsSecondLinkedInlineEditable => SecondLinkedNode?.IsInlineEditable == true;
        public bool ShowSecondLinkedNumericInlineEditor => SecondLinkedNode?.ShowNumericInlineEditor == true;
        public bool ShowSecondLinkedObjectInlineEditor => SecondLinkedNode?.ShowObjectInlineEditor == true;
        public bool ShowSecondLinkedEditableTextBlock => SecondLinkedNode?.ShowEditableTextBlock == true;
        public bool ShowSecondLinkedNameInlineEditor => SecondLinkedNode?.ShowNameInlineEditor == true;
        public bool ShowSecondLinkedEnumInlineEditor => SecondLinkedNode?.ShowEnumInlineEditor == true;
        public bool ShowSecondLinkedParsedValue => SecondLinkedNode?.ShowParsedValue == true;
        public bool ShowSecondLinkedShiftInterpTrackPointFieldButton => SecondLinkedNode?.ShowShiftInterpTrackPointFieldButton == true;
        public IReadOnlyList<IndexedName> SecondLinkedInlineNameChoices => SecondLinkedNode?.InlineNameChoices;
        public IReadOnlyList<NameReference> SecondLinkedInlineEnumChoices => SecondLinkedNode?.InlineEnumChoices;
        public string SecondLinkedInlineEditorValue
        {
            get => SecondLinkedNode?.InlineEditorValue ?? "";
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.InlineEditorValue = value;
                }
            }
        }
        public string SecondLinkedInlineObjectDisplayValue
        {
            get => SecondLinkedNode?.InlineObjectDisplayValue ?? "";
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.InlineObjectDisplayValue = value;
                }
            }
        }
        public string SecondLinkedInlineObjectIndexValue
        {
            get => SecondLinkedNode?.InlineObjectIndexValue ?? "";
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.InlineObjectIndexValue = value;
                }
            }
        }
        public string SecondLinkedInlineNameValue
        {
            get => SecondLinkedNode?.InlineNameValue ?? "";
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.InlineNameValue = value;
                }
            }
        }
        public string SecondLinkedInlineNameIndexValue
        {
            get => SecondLinkedNode?.InlineNameIndexValue ?? "";
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.InlineNameIndexValue = value;
                }
            }
        }
        public NameReference SecondLinkedInlineEnumValue
        {
            get => SecondLinkedNode is null ? default : SecondLinkedNode.InlineEnumValue;
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.InlineEnumValue = value;
                }
            }
        }
        public bool IsSecondLinkedInlineEditing
        {
            get => SecondLinkedNode?.IsInlineEditing == true;
            set
            {
                if (SecondLinkedNode != null)
                {
                    SecondLinkedNode.IsInlineEditing = value;
                }
            }
        }

        private bool _isEditorSelected;
        public bool IsEditorSelected
        {
            get => _isEditorSelected;
            set => SetProperty(ref _isEditorSelected, value);
        }

        private bool _isInlineEditing;
        public bool IsInlineEditing
        {
            get => _isInlineEditing;
            set
            {
                if (SetProperty(ref _isInlineEditing, value))
                {
                    if (IsRotatorIntProperty)
                    {
                        OnPropertyChanged(nameof(EditableValue));
                    }

                    if (IsNameProperty)
                    {
                        if (value)
                        {
                            ResetInlineEditorValues();
                        }

                        OnPropertyChanged(nameof(ShowEditableTextBlock));
                        OnPropertyChanged(nameof(ShowNameInlineEditor));
                    }
                }
            }
        }

        // Interface implementation
        public ITreeItem Parent
        {
            get => UPParent;
            set
            {
                if (value is UPropertyTreeViewEntry u)
                {
                    UPParent = u;
                }
            }
        }

        private bool IsRotatorIntProperty => Property is IntProperty && UPParent?.Property is StructProperty { StructType: "Rotator" };
        private bool IsNameProperty => Property is NameProperty;
        private bool IsObjectProperty => Property is ObjectProperty;
        private bool IsEnumProperty => Property is EnumProperty;
        public bool IsStringRefProperty => InterpreterExportLoader.IsTlkStringRefProperty(Property, UPParent?.Property);
        private bool? _showVoTrackAudioNavigation;
        public bool ShowVoTrackAudioNavigation => _showVoTrackAudioNavigation ??=
            AttachedExport != null
            && VoTrackAudioNavigation.IsTrackAudioProperty(AttachedExport, Property, UPParent?.Property)
            && (AttachedExport.ClassName != "BioEvtSysTrackVOElements" || UPParent?.Property == null);
        public string VoTrackSubtitle { get; set; } = "";

        public bool IsInlineEditable => Property is FloatProperty or IntProperty or StringRefProperty or StrProperty or NameProperty or EnumProperty;
        public bool IsGuidProperty => Property is StructProperty { IsImmutable: true, StructType: "Guid" };
        public bool IsLightGuidArrayProperty => InterpreterLightGuidHelper.IsLightGuidArrayProperty(Property);
        public bool IsLightGuidReference => InterpreterLightGuidHelper.IsLightGuidReferenceNode(Property, UPParent?.Property);
        public bool ShowGuidRandomizeButton => IsGuidProperty && !IsLightGuidReference;
        private ExportEntry _resolvedLightExport;
        public ExportEntry ResolvedLightExport
        {
            get => _resolvedLightExport;
            set => SetProperty(ref _resolvedLightExport, value);
        }
        private string _lightGuidGoToToolTip;
        public string LightGuidGoToToolTip
        {
            get => _lightGuidGoToToolTip;
            set => SetProperty(ref _lightGuidGoToToolTip, value);
        }
        public bool ShowShiftInterpTrackMoveButton { get; set; }
        public InterpTrackPointShiftFieldKind ShiftInterpTrackPointFieldKind { get; set; }
        public string ShiftInterpTrackPointFieldTrackName { get; set; }
        public bool ShowShiftInterpTrackPointFieldButton => ShiftInterpTrackPointFieldKind != InterpTrackPointShiftFieldKind.None;
        public string ShiftInterpTrackPointFieldToolTip => ShiftInterpTrackPointFieldKind switch
        {
            InterpTrackPointShiftFieldKind.PositionVector => $"Shift {ShiftInterpTrackPointFieldTrackName} {Property?.Name.Name} (X, Y, Z)",
            InterpTrackPointShiftFieldKind.RotationVector => $"Shift {ShiftInterpTrackPointFieldTrackName} {Property?.Name.Name} (Roll, Pitch, Yaw)",
            InterpTrackPointShiftFieldKind.Time => $"Shift {ShiftInterpTrackPointFieldTrackName} {Property?.Name.Name}",
            _ => null
        };
        public bool IsArrayProperty => Property is ArrayPropertyBase;
        public bool IsArrayElement => UPParent?.Property is ArrayPropertyBase;
        internal int ArrayIndex { get; set; } = -1;
        private int ResolveArrayIndex() => ArrayIndex >= 0 ? ArrayIndex : (UPParent?.ChildrenProperties.IndexOf(this) ?? -1);
        public bool CanMoveArrayElementUp => IsArrayElement && ResolveArrayIndex() > 0;
        public bool CanMoveArrayElementDown => IsArrayElement && ResolveArrayIndex() is int idx && idx >= 0 && idx < UPParent.ChildrenProperties.Count - 1;
        public bool IsRemovableProperty => UPParent != null && Property is not null and not NoneProperty &&
                                           (UPParent.UPParent == null || UPParent.Property is StructProperty { IsImmutable: false });
        public bool ShowNumericInlineEditor => Property is FloatProperty or IntProperty or StringRefProperty or StrProperty;
        public bool ShowMoviePicker => Property is StrProperty
                                       && Property.Name.Name.Equals("m_sMovieName", StringComparison.OrdinalIgnoreCase);
        public PlotRecordType? PlotPickerType => InterpreterExportLoader.GetPlotPickerType(Property, UPParent?.Property, AttachedExport);
        public bool ShowPlotPicker => PlotPickerType.HasValue;
        public string PlotPickerToolTip => PlotPickerType.HasValue
            ? $"Search Asset Database / Plot Database for a {PlotPickerType.Value} by semantic name, BioWare name, or plot ID"
            : null;
        public bool ShowObjectInlineEditor => IsObjectProperty;
        public bool ShowEditableTextBlock => !(ShowNumericInlineEditor || ShowNameInlineEditor || ShowObjectInlineEditor || ShowEnumInlineEditor);
        public bool ShowNameInlineEditor => IsNameProperty;
        public bool ShowPropActionPicker { get; set; }
        public bool ShowClientEffectPicker { get; set; }
        public GestureAnimationTarget? GestureAnimationPickerTarget { get; set; }
        public bool ShowGestureAnimationPicker => GestureAnimationPickerTarget.HasValue;
        public string GestureAnimationPickerButtonText => GestureAnimationPickerTarget switch
        {
            GestureAnimationTarget.Pose => "Choose pose animation...",
            GestureAnimationTarget.Gesture => "Choose gesture animation...",
            GestureAnimationTarget.Transition => "Choose transition animation...",
            GestureAnimationTarget.StartingPose => "Choose starting pose animation...",
            _ => "Choose animation..."
        };
        public bool ShowPropertyInfoButton => Property is not null and not NoneProperty;
        public string GestureAnimationClearToolTip => GestureAnimationPickerTarget switch
        {
            GestureAnimationTarget.Pose => "Set nmPoseSet and nmPoseAnim to None",
            GestureAnimationTarget.Gesture => "Set nmGestureSet and nmGestureAnim to None",
            GestureAnimationTarget.Transition => "Set nmTransitionSet and nmTransitionAnim to None",
            GestureAnimationTarget.StartingPose => "Set nmStartingPoseSet and nmStartingPoseAnim to None",
            _ => "Set this animation set/animation pair to None"
        };
        private bool _assetReferenceClassResolved;
        private string _assetReferenceClass;
        public string AssetReferenceClass
        {
            get
            {
                if (_assetReferenceClassResolved)
                {
                    return _assetReferenceClass;
                }

                if (Property is not ObjectProperty objectProperty || AttachedExport is null)
                {
                    return null;
                }

                _assetReferenceClassResolved = true;
                NameReference propertyName;
                string container;
                if (objectProperty.Name.Name is not null)
                {
                    propertyName = objectProperty.Name;
                    container = UPParent?.Property is StructProperty ownerStruct
                        ? ownerStruct.StructType
                        : AttachedExport.ClassName;
                }
                else if (UPParent?.Property is ArrayPropertyBase arrayProperty
                         && arrayProperty.Name.Name is not null)
                {
                    propertyName = arrayProperty.Name;
                    container = UPParent.UPParent?.Property is StructProperty arrayOwnerStruct
                        ? arrayOwnerStruct.StructType
                        : AttachedExport.ClassName;
                }
                else
                {
                    return null;
                }

                string reference = GlobalUnrealObjectInfo.GetPropertyInfo(
                    AttachedExport.Game,
                    propertyName,
                    container,
                    containingExport: AttachedExport)?.Reference;
                _assetReferenceClass = reference is "StaticMesh" or "SkeletalMesh" or "ParticleSystem" or "BioMorphFace"
                    ? reference
                    : null;
                return _assetReferenceClass;
            }
        }
        public bool ShowAssetPicker => AssetReferenceClass is not null;
        public string AssetPickerButtonText => AssetReferenceClass switch
        {
            "SkeletalMesh" => "Choose skeletal mesh...",
            "StaticMesh" => "Choose static mesh...",
            "BioMorphFace" => "Choose morph...",
            _ => "Choose particle system..."
        };
        public string AssetPickerToolTip => AssetReferenceClass switch
        {
            "SkeletalMesh" => $"Choose a skeletal mesh from this package or the {AttachedExport?.Game} Asset Database.",
            "StaticMesh" => $"Choose a static mesh from this package or the {AttachedExport?.Game} Asset Database.",
            "BioMorphFace" => $"Choose and preview a morph from this package or the {AttachedExport?.Game} Asset Database.",
            _ => $"Choose a particle system template from this package or the {AttachedExport?.Game} Asset Database."
        };
        public string MaterialParameterArrayName => Property is NameProperty { Name.Name: "ParameterName" }
                                                    && AttachedExport?.IsA("MaterialInstanceConstant") == true
                                                    && UPParent?.Property is StructProperty parameterStruct
                                                    && UPParent.UPParent?.Property is ArrayProperty<StructProperty> parameterArray
                                                    && (parameterArray.Name.Name, parameterStruct.StructType) is
                                                        ("ScalarParameterValues", "ScalarParameterValue") or
                                                        ("VectorParameterValues", "VectorParameterValue") or
                                                        ("TextureParameterValues", "TextureParameterValue")
            ? parameterArray.Name.Name
            : null;
        public bool ShowMaterialParameterNamePicker => MaterialParameterArrayName is not null;
        private IReadOnlyList<NameReference> _materialParameterNames = [];
        private NameReference? _stagedMaterialParameterName;
        public IReadOnlyList<NameReference> MaterialParameterNames => _materialParameterNames;
        public NameReference? SelectedMaterialParameterName
        {
            get
            {
                NameReference? selectedName = _stagedMaterialParameterName ?? (Property as NameProperty)?.Value;
                return selectedName is { } name && _materialParameterNames.Contains(name)
                    ? _materialParameterNames.First(choice => choice == name)
                    : (NameReference?)null;
            }
        }
        public bool ShowMaterialParameterPlaceholder => ShowMaterialParameterNamePicker && SelectedMaterialParameterName is null;
        public bool HasMaterialParameterNamesLoaded { get; private set; }
        public string MaterialParameterDisplayName => (Property as NameProperty)?.Value.Instanced ?? "";
        private string _materialParameterNamesStatus;
        public string MaterialParameterNamesStatus
        {
            get => _materialParameterNamesStatus ?? (MaterialParameterArrayName == "TextureParameterValues"
                ? "Open to load all known texture parameters across the game, including names absent from this PCC."
                : "Open to load parameters defined by this material and its parents, including other PCCs.");
            set => SetProperty(ref _materialParameterNamesStatus, value);
        }
        private bool _isMaterialParameterNamesLoading;
        public bool IsMaterialParameterNamesLoading
        {
            get => _isMaterialParameterNamesLoading;
            set => SetProperty(ref _isMaterialParameterNamesLoading, value);
        }
        public void SetMaterialParameterNames(IReadOnlyList<NameReference> names, bool isLoaded = true)
        {
            HasMaterialParameterNamesLoaded = isLoaded;
            _materialParameterNames = names
                .Where(name => !string.IsNullOrWhiteSpace(name.Name))
                .GroupBy(name => (name.Name.ToUpperInvariant(), name.Number))
                .Select(group => group.First())
                .OrderBy(name => name.Instanced, StringComparer.OrdinalIgnoreCase)
                .ToList();
            OnPropertyChanged(nameof(MaterialParameterNames));
            OnPropertyChanged(nameof(SelectedMaterialParameterName));
            OnPropertyChanged(nameof(ShowMaterialParameterPlaceholder));
        }
        public bool SelectMaterialParameterName(NameReference name)
        {
            if (!ShowMaterialParameterNamePicker || !_materialParameterNames.Contains(name))
                return false;
            InlineNameValue = name.Name;
            InlineNameIndexValue = name.Number.ToString(CultureInfo.InvariantCulture);
            _stagedMaterialParameterName = name;
            OnPropertyChanged(nameof(SelectedMaterialParameterName));
            OnPropertyChanged(nameof(ShowMaterialParameterPlaceholder));
            return true;
        }
        public bool ShowStageBoneNamePicker => InlineStageBoneNameChoices is { Count: > 0 };
        public bool ShowMeshBoneNamePicker => InlineMeshBoneNameChoices is { Count: > 0 };
        public bool ShowStandardNamePicker => !ShowMaterialParameterNamePicker && !ShowStageBoneNamePicker && !ShowMeshBoneNamePicker;
        public bool ShowEnumInlineEditor => IsEnumProperty;
        public bool ShowParsedValue => Property is not ObjectProperty && !string.IsNullOrWhiteSpace(ParsedValue);

        /// <summary>
        /// Used for inline editing. Return true to allow inline editing for property type
        /// </summary>
        public bool EditableType
        {
            get
            {
                if (Property == null) return false;

                switch (Property)
                {
                    //case BoolProperty _:
                    //case ByteProperty _:
                    case FloatProperty _:
                    case IntProperty _:
                    //case NameProperty _:
                    case StringRefProperty _:
                    case StrProperty _:
                        //case ObjectProperty _:
                        return true;
                    default:
                        return false;
                }
            }
        }

        public void ExpandParents()
        {
            if (UPParent != null)
            {
                UPParent.ExpandParents();
                UPParent.IsExpanded = true;
            }
        }

        /// <summary>
        /// Flattens the tree into depth first order. Use this method for searching the list.
        /// </summary>
        /// <returns></returns>
        public List<UPropertyTreeViewEntry> FlattenTree()
        {
            var nodes = new List<UPropertyTreeViewEntry> { this };
            foreach (UPropertyTreeViewEntry tve in ChildrenProperties)
            {
                nodes.AddRange(tve.FlattenTree());
            }
            return nodes;
        }

        public event EventHandler PropertyUpdated;

        public UPropertyTreeViewEntry UPParent { get; set; }

        /// <summary>
        /// The UProperty object from the export's properties that this node represents
        /// </summary>
        public Property Property { get; set; }

        /// <summary>
        /// List of children properties that link to this node.
        /// Only Struct and ArrayProperties will have this populated.
        /// </summary>
        public ObservableCollectionExtended<UPropertyTreeViewEntry> ChildrenProperties { get; } = [];
        public UPropertyTreeViewEntry(Property property, string displayName = null)
        {
            Property = property;
            DisplayName = displayName;
        }

        public UPropertyTreeViewEntry()
        {
        }

        private IReadOnlyList<IndexedName> _inlineNameChoices;
        public IReadOnlyList<IndexedName> InlineNameChoicesOverride { get; set; }
        public IReadOnlyList<IndexedName> InlineNameChoices =>
            Property is NameProperty && ShowStandardNamePicker
                ? InlineNameChoicesOverride ?? (_inlineNameChoices ??= AttachedExport?.FileRef?.Names?.Select((nr, i) => new IndexedName(i, nr)).ToList())
                : null;

        private IReadOnlyList<NameReference> _inlineStageBoneNameChoices;
        public IReadOnlyList<NameReference> InlineStageBoneNameChoices
        {
            get => _inlineStageBoneNameChoices;
            set
            {
                if (SetProperty(ref _inlineStageBoneNameChoices, value))
                {
                    OnPropertyChanged(nameof(ShowStageBoneNamePicker));
                    OnPropertyChanged(nameof(ShowStandardNamePicker));
                    OnPropertyChanged(nameof(InlineNameChoices));
                }
            }
        }

        private string _inlineStageBoneNameToolTip;
        public string InlineStageBoneNameToolTip
        {
            get => _inlineStageBoneNameToolTip;
            set => SetProperty(ref _inlineStageBoneNameToolTip, value);
        }

        private IReadOnlyList<NameReference> _inlineMeshBoneNameChoices;
        private NameReference? _stagedMeshBoneName;
        public IReadOnlyList<NameReference> InlineMeshBoneNameChoices
        {
            get => _inlineMeshBoneNameChoices;
            set
            {
                if (SetProperty(ref _inlineMeshBoneNameChoices, value))
                {
                    _stagedMeshBoneName = null;
                    OnPropertyChanged(nameof(ShowMeshBoneNamePicker));
                    OnPropertyChanged(nameof(ShowStandardNamePicker));
                    OnPropertyChanged(nameof(InlineNameChoices));
                    OnPropertyChanged(nameof(SelectedMeshBoneName));
                    OnPropertyChanged(nameof(ShowMeshBonePlaceholder));
                }
            }
        }

        private string _inlineMeshBoneNameToolTip;
        public string InlineMeshBoneNameToolTip
        {
            get => _inlineMeshBoneNameToolTip;
            set => SetProperty(ref _inlineMeshBoneNameToolTip, value);
        }

        public NameReference? SelectedMeshBoneName
        {
            get
            {
                NameReference? selectedName = _stagedMeshBoneName ?? (Property as NameProperty)?.Value;
                if (selectedName is { } name && _inlineMeshBoneNameChoices is { Count: > 0 })
                {
                    foreach (NameReference choice in _inlineMeshBoneNameChoices)
                    {
                        if (choice == name)
                        {
                            return choice;
                        }
                    }
                }
                return null;
            }
        }

        public bool ShowMeshBonePlaceholder => ShowMeshBoneNamePicker && SelectedMeshBoneName is null;
        public string MeshBoneDisplayName => (Property as NameProperty)?.Value.Instanced ?? "";

        public bool SelectMeshBoneName(NameReference boneName)
        {
            if (!ShowMeshBoneNamePicker || !_inlineMeshBoneNameChoices.Contains(boneName))
            {
                return false;
            }

            InlineNameValue = boneName.Name;
            InlineNameIndexValue = boneName.Number.ToString(CultureInfo.InvariantCulture);
            _stagedMeshBoneName = boneName;
            OnPropertyChanged(nameof(SelectedMeshBoneName));
            OnPropertyChanged(nameof(ShowMeshBonePlaceholder));
            return true;
        }

        private IReadOnlyList<NameReference> _inlineEnumChoices;
        public IReadOnlyList<NameReference> InlineEnumChoices => _inlineEnumChoices ??= Property is EnumProperty enumProperty && AttachedExport is not null
            ? GlobalUnrealObjectInfo.GetEnumValues(AttachedExport.Game, enumProperty.EnumType, true)
            : null;

        private string _inlineEditorValue;
        public string InlineEditorValue
        {
            get => _inlineEditorValue ?? Property switch
            {
                IntProperty intProp when IsRotatorIntProperty => $"{intProp.Value.UnrealRotationUnitsToDegrees():0.0######}",
                IntProperty intProp => intProp.Value.ToString(),
                FloatProperty floatProp => floatProp.Value.ToString(),
                StringRefProperty stringRefProp => stringRefProp.Value.ToString(),
                StrProperty strProp => strProp.Value,
                _ => ""
            };
            set => SetProperty(ref _inlineEditorValue, value);
        }

        private string _inlineObjectDisplayValue;
        public string InlineObjectDisplayValue
        {
            get
            {
                if (_inlineObjectDisplayValue != null)
                {
                    return _inlineObjectDisplayValue;
                }

                if (Property is not ObjectProperty objectProperty || AttachedExport?.FileRef is not IMEPackage package)
                {
                    return "";
                }

                if (objectProperty.Value == 0)
                {
                    return _inlineObjectDisplayValue = "0 Null";
                }

                return _inlineObjectDisplayValue = package.GetEntry(objectProperty.Value) is IEntry entry
                    ? $"{objectProperty.Value} {ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(entry)}"
                    : "Index out of bounds of entry list";
            }
            set => SetProperty(ref _inlineObjectDisplayValue, value);
        }

        private string _inlineObjectIndexValue;
        public string InlineObjectIndexValue
        {
            get => _inlineObjectIndexValue ?? ((Property as ObjectProperty)?.Value.ToString() ?? "0");
            set
            {
                if (SetProperty(ref _inlineObjectIndexValue, value))
                {
                    _streamingLevelPackageName = null;
                    _staticMeshCollisionSubtitle = null;
                    OnPropertyChanged(nameof(StreamingLevelPackageName));
                    OnPropertyChanged(nameof(HasStreamingLevelPackageName));
                    OnPropertyChanged(nameof(StaticMeshCollisionSubtitle));
                    OnPropertyChanged(nameof(HasStaticMeshCollisionSubtitle));
                }
            }
        }

        private string _streamingLevelPackageName;
        public string StreamingLevelPackageName
        {
            get
            {
                if (_streamingLevelPackageName != null)
                {
                    return _streamingLevelPackageName;
                }

                if (Property is not ObjectProperty
                    || UPParent?.Property is not ArrayProperty<ObjectProperty> { Name.Name: "StreamingLevels" }
                    || !int.TryParse(InlineObjectIndexValue, out int index)
                    || AttachedExport?.FileRef.GetEntry(index) is not ExportEntry streamingLevel
                    || !streamingLevel.IsA("LevelStreaming"))
                {
                    return _streamingLevelPackageName = "";
                }

                NameProperty packageName = streamingLevel.GetProperty<NameProperty>("PackageName");
                return _streamingLevelPackageName = string.IsNullOrWhiteSpace(packageName?.Value.Name) || packageName.Value.Name.Equals("None", StringComparison.OrdinalIgnoreCase)
                    ? ""
                    : packageName.Value.Instanced;
            }
        }

        public bool HasStreamingLevelPackageName => !string.IsNullOrWhiteSpace(StreamingLevelPackageName);

        private string _staticMeshCollisionSubtitle;
        public string StaticMeshCollisionSubtitle
        {
            get
            {
                if (_staticMeshCollisionSubtitle != null)
                {
                    return _staticMeshCollisionSubtitle;
                }

                if (Property is not ObjectProperty
                    || !int.TryParse(InlineObjectIndexValue, out int index)
                    || index <= 0
                    || AttachedExport?.FileRef.GetEntry(index) is not ExportEntry targetExport)
                {
                    return _staticMeshCollisionSubtitle = "";
                }

                if (StaticMeshCollisionHelper.GetCollisionSubtitle(targetExport) is { } directCollision)
                {
                    return _staticMeshCollisionSubtitle = directCollision;
                }

                if (StaticMeshDisplayNameResolver.ResolveStaticMeshEntry(targetExport) is ExportEntry resolvedStaticMesh
                    && StaticMeshCollisionHelper.GetCollisionSubtitle(resolvedStaticMesh) is { } resolvedCollision)
                {
                    return _staticMeshCollisionSubtitle = $"{resolvedStaticMesh.ObjectName.Instanced} — {resolvedCollision}";
                }

                return _staticMeshCollisionSubtitle = "";
            }
        }

        public bool HasStaticMeshCollisionSubtitle => !string.IsNullOrWhiteSpace(StaticMeshCollisionSubtitle);

        private string _inlineNameValue;
        public string InlineNameValue
        {
            get => _inlineNameValue ?? (Property as NameProperty)?.Value.Name ?? "";
            set => SetProperty(ref _inlineNameValue, value);
        }

        private string _inlineNameIndexValue;
        public string InlineNameIndexValue
        {
            get => _inlineNameIndexValue ?? ((Property as NameProperty)?.Value.Number.ToString() ?? "0");
            set => SetProperty(ref _inlineNameIndexValue, value);
        }

        private NameReference? _inlineStageBoneNameValue;
        public NameReference InlineStageBoneNameValue
        {
            get => _inlineStageBoneNameValue ?? (Property as NameProperty)?.Value ?? NameReference.None;
            set
            {
                if (!SetProperty(ref _inlineStageBoneNameValue, value))
                {
                    return;
                }

                InlineNameValue = value.Name;
                InlineNameIndexValue = value.Number.ToString(CultureInfo.InvariantCulture);
            }
        }

        private NameReference? _inlineEnumValue;
        public NameReference InlineEnumValue
        {
            get => _inlineEnumValue ?? (Property is EnumProperty enumProperty ? enumProperty.Value : default);
            set => SetProperty(ref _inlineEnumValue, value);
        }

        public void ResetInlineEditorValues()
        {
            _inlineEditorValue = Property switch
            {
                IntProperty intProp when IsRotatorIntProperty => $"{intProp.Value.UnrealRotationUnitsToDegrees():0.0######}",
                IntProperty intProp => intProp.Value.ToString(),
                FloatProperty floatProp => floatProp.Value.ToString(),
                StringRefProperty stringRefProp => stringRefProp.Value.ToString(),
                StrProperty strProp => strProp.Value,
                _ => _inlineEditorValue
            };
            OnPropertyChanged(nameof(InlineEditorValue));

            if (Property is ObjectProperty objectProperty)
            {
                _inlineObjectIndexValue = objectProperty.Value.ToString();
                _inlineObjectDisplayValue = null;
                _streamingLevelPackageName = null;
                _staticMeshCollisionSubtitle = null;
                OnPropertyChanged(nameof(InlineObjectIndexValue));
                OnPropertyChanged(nameof(InlineObjectDisplayValue));
                OnPropertyChanged(nameof(StreamingLevelPackageName));
                OnPropertyChanged(nameof(HasStreamingLevelPackageName));
                OnPropertyChanged(nameof(StaticMeshCollisionSubtitle));
                OnPropertyChanged(nameof(HasStaticMeshCollisionSubtitle));
            }

            if (Property is not NameProperty nameProperty)
            {
                if (Property is EnumProperty enumProperty)
                {
                    _inlineEnumValue = enumProperty.Value;
                    OnPropertyChanged(nameof(InlineEnumValue));
                }

                return;
            }

            _inlineNameValue = nameProperty.Value.Name;
            _inlineNameIndexValue = nameProperty.Value.Number.ToString();
            _inlineStageBoneNameValue = nameProperty.Value;
            _stagedMaterialParameterName = null;
            _stagedMeshBoneName = null;
            OnPropertyChanged(nameof(InlineNameValue));
            OnPropertyChanged(nameof(InlineNameIndexValue));
            OnPropertyChanged(nameof(InlineStageBoneNameValue));
            OnPropertyChanged(nameof(SelectedMaterialParameterName));
            OnPropertyChanged(nameof(MaterialParameterDisplayName));
            OnPropertyChanged(nameof(ShowMaterialParameterPlaceholder));
            OnPropertyChanged(nameof(SelectedMeshBoneName));
            OnPropertyChanged(nameof(MeshBoneDisplayName));
            OnPropertyChanged(nameof(ShowMeshBonePlaceholder));
        }

        public bool TryGetInlineIntValue(out int value)
        {
            if (IsRotatorIntProperty && InterpreterExportLoader.TryParseFiniteFloat(InlineEditorValue, out float degrees))
            {
                value = degrees.DegreesToUnrealRotationUnits();
                return true;
            }

            return int.TryParse(InlineEditorValue, out value);
        }

        public bool TryGetInlineFloatValue(out float value) => InterpreterExportLoader.TryParseFiniteFloat(InlineEditorValue, out value);

        public bool CommitInlineNameEdit()
        {
            if (Property is not NameProperty nameProperty || AttachedExport?.FileRef is not IMEPackage package)
            {
                return false;
            }

            string inputName = InlineNameValue?.Trim();
            if (string.IsNullOrWhiteSpace(inputName)
                || !int.TryParse(InlineNameIndexValue, out int instanceIndex)
                || instanceIndex < 0)
            {
                return false;
            }

            if (ShowMaterialParameterNamePicker)
            {
                // Keep the exact FName: a literal suffix such as "Texture_2" is not an instance number.
                var selectedName = new NameReference(inputName, instanceIndex);
                if (IsMaterialParameterNamesLoading || !_materialParameterNames.Contains(selectedName) || selectedName == nameProperty.Value)
                    return false;
                package.FindNameOrAdd(selectedName.Name);
                nameProperty.Value = selectedName;
                _editableValue = $"{package.findName(selectedName.Name)}_{selectedName.Number}";
                ParsedValue = selectedName.Instanced;
                ResetInlineEditorValues();
                OnPropertyChanged(nameof(EditableValue));
                return true;
            }

            if (ShowMeshBoneNamePicker)
            {
                var selectedBone = new NameReference(inputName, instanceIndex);
                if (!_inlineMeshBoneNameChoices.Contains(selectedBone) || selectedBone == nameProperty.Value)
                    return false;
                package.FindNameOrAdd(selectedBone.Name);
                nameProperty.Value = selectedBone;
                _editableValue = $"{package.findName(selectedBone.Name)}_{selectedBone.Number}";
                ParsedValue = selectedBone.Instanced;
                ResetInlineEditorValues();
                OnPropertyChanged(nameof(EditableValue));
                return true;
            }

            string resolvedName;
            if (int.TryParse(inputName, out int nameTableIndex))
            {
                if (nameTableIndex < 0 || nameTableIndex >= package.Names.Count)
                {
                    return false;
                }

                resolvedName = package.GetNameEntry(nameTableIndex);
            }
            else
            {
                int foundNameIndex = package.findName(inputName);
                if (foundNameIndex == -1)
                {
                    foundNameIndex = package.FindNameOrAdd(inputName);
                }

                if (foundNameIndex < 0 || foundNameIndex >= package.Names.Count)
                {
                    return false;
                }

                resolvedName = package.GetNameEntry(foundNameIndex);
            }

            var newName = new NameReference(resolvedName, instanceIndex);
            if (newName == nameProperty.Value)
            {
                ResetInlineEditorValues();
                return false;
            }

            nameProperty.Value = newName;
            _editableValue = $"{package.findName(nameProperty.Value.Name)}_{nameProperty.Value.Number}";
            ParsedValue = FormatNamePropertyParsedValue(nameProperty);
            ResetInlineEditorValues();
            OnPropertyChanged(nameof(EditableValue));
            return true;
        }

        public bool SetNamePropertyValue(NameReference newName)
        {
            if (Property is not NameProperty nameProperty || AttachedExport?.FileRef is not IMEPackage package)
            {
                return false;
            }

            int previousNameCount = package.Names.Count;
            int nameIndex = package.FindNameOrAdd(newName.Name);
            if (package.Names.Count != previousNameCount)
            {
                _inlineNameChoices = null;
                OnPropertyChanged(nameof(InlineNameChoices));
            }

            var resolvedName = new NameReference(package.GetNameEntry(nameIndex), newName.Number);
            if (resolvedName == nameProperty.Value)
            {
                ResetInlineEditorValues();
                return false;
            }

            nameProperty.Value = resolvedName;
            _editableValue = $"{nameIndex}_{resolvedName.Number}";
            ParsedValue = FormatNamePropertyParsedValue(nameProperty);
            ResetInlineEditorValues();
            OnPropertyChanged(nameof(EditableValue));
            return true;
        }

        private string FormatNamePropertyParsedValue(NameProperty nameProperty)
        {
            string effectivePropName = UPParent?.Property is ArrayPropertyBase ? UPParent.Property.Name.Name : nameProperty.Name.Name;
            return ActorTagLookup.IsTagPropertyName(effectivePropName) && AttachedExport?.FileRef is { } package
                ? ActorTagLookup.FormatTag(nameProperty.Value.Instanced, package)
                : nameProperty.Value.Instanced;
        }

        private string FormatStrPropertyParsedValue(StrProperty strProperty)
        {
            string effectivePropName = UPParent?.Property is ArrayPropertyBase ? UPParent.Property.Name.Name : strProperty.Name.Name;
            if (ActorTagLookup.IsTagPropertyName(effectivePropName)
                && AttachedExport?.FileRef is { } package
                && ActorTagLookup.TryGetTlkString(strProperty.Value, package, out string tlk)
                && !string.Equals(tlk, strProperty.Value?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return tlk;
            }

            return "";
        }

        public void CancelInlineNameEdit()
        {
            ResetInlineEditorValues();
            IsInlineEditing = false;
        }

        private string _editableValue;
        public string EditableValue
        {
            get
            {
                if (Property is IntProperty intProp && IsRotatorIntProperty && IsInlineEditing)
                {
                    return $"{intProp.Value.UnrealRotationUnitsToDegrees():0.0######}";
                }

                return _editableValue ?? "";
            }
            set
            {
                //Todo: Write property value here
                string currentValue = EditableValue;
                if (_editableValue != null && currentValue != value)
                {
                    switch (Property)
                    {
                        case IntProperty intProp:
                            if (IsRotatorIntProperty)
                            {
                                if (InterpreterExportLoader.TryParseFiniteFloat(value, out float parsedDegreesVal))
                                {
                                    intProp.Value = parsedDegreesVal.DegreesToUnrealRotationUnits();
                                    PropertyUpdated?.Invoke(this, EventArgs.Empty);
                                    HasChanges = true;
                                }
                                else
                                {
                                    return;
                                }
                            }
                            else if (int.TryParse(value, out int parsedIntVal))
                            {
                                intProp.Value = parsedIntVal;
                                PropertyUpdated?.Invoke(this, EventArgs.Empty);
                                HasChanges = true;
                            }
                            else
                            {
                                return;
                            }
                            break;
                        case FloatProperty floatProp:
                            if (InterpreterExportLoader.TryParseFiniteFloat(value, out float parsedFloatVal))
                            {
                                floatProp.Value = parsedFloatVal;
                                PropertyUpdated?.Invoke(this, EventArgs.Empty);
                                HasChanges = true;
                            }
                            else
                            {
                                return;
                            }
                            break;
                        case StrProperty strProp:
                            if (strProp.Value != value)
                            {
                                strProp.Value = value;
                                ParsedValue = FormatStrPropertyParsedValue(strProp);
                                PropertyUpdated?.Invoke(this, EventArgs.Empty);
                                HasChanges = true;
                            }
                            break;
                        case NameProperty nameProp:
                            if (TryParseInlineNamePropertyValue(value, nameProp, out string normalizedValue))
                            {
                                ParsedValue = FormatNamePropertyParsedValue(nameProp);
                                PropertyUpdated?.Invoke(this, EventArgs.Empty);
                                HasChanges = true;
                                SetProperty(ref _editableValue, normalizedValue);
                                return;
                            }

                            return;
                    }
                }
                SetProperty(ref _editableValue, Property switch
                {
                    IntProperty intProp => intProp.Value.ToString(),
                    _ => value
                });
            }
        }

        internal void RefreshEditableValueFromProperty()
        {
            string value = Property switch
            {
                IntProperty intProperty => intProperty.Value.ToString(),
                FloatProperty floatProperty => floatProperty.Value.ToString("0.########"),
                ByteProperty byteProperty => byteProperty.Value.ToString(),
                _ => _editableValue
            };
            SetProperty(ref _editableValue, value, nameof(EditableValue));
            if (Property is ByteProperty bp)
            {
                ParsedValue = bp.Value.ToString();
            }
            ResetInlineEditorValues();
        }

        private bool TryParseInlineNamePropertyValue(string value, NameProperty nameProperty, out string normalizedValue)
        {
            normalizedValue = null;

            if (AttachedExport?.FileRef is not IMEPackage package)
            {
                return false;
            }

            string input = value?.Trim();
            if (string.IsNullOrEmpty(input))
            {
                return false;
            }

            int underscoreIndex = input.LastIndexOf('_');
            string namePart = input;
            int number = nameProperty.Value.Number;
            if (underscoreIndex >= 0)
            {
                namePart = input[..underscoreIndex].Trim();
                if (!int.TryParse(input[(underscoreIndex + 1)..], out number) || number < 0)
                {
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(namePart))
            {
                return false;
            }

            string resolvedName;
            if (int.TryParse(namePart, out int nameIndex))
            {
                if (nameIndex < 0 || nameIndex >= package.Names.Count)
                {
                    return false;
                }

                resolvedName = package.GetNameEntry(nameIndex);
            }
            else
            {
                nameIndex = package.findName(namePart);
                if (nameIndex == -1)
                {
                    nameIndex = package.FindNameOrAdd(namePart);
                }

                if (nameIndex < 0 || nameIndex >= package.Names.Count)
                {
                    return false;
                }

                resolvedName = package.GetNameEntry(nameIndex);
            }

            nameProperty.Value = new NameReference(resolvedName, number);
            normalizedValue = $"{package.findName(nameProperty.Value.Name)}_{nameProperty.Value.Number}";
            return true;
        }

        private bool _hasChanges;
        public bool HasChanges
        {
            get => _hasChanges;
            set => SetProperty(ref _hasChanges, value);
        }

        private string _displayName;
        public string DisplayName
        {
            get => _displayName ?? "DisplayName for this UPropertyTreeViewItem is null!";
            set => SetProperty(ref _displayName, value);
        }

        public bool IsUpdatable = false; //set to

        private string _parsedValue;
        public string ParsedValue
        {
            get => _parsedValue ?? "";
            set
            {
                if (SetProperty(ref _parsedValue, value))
                {
                    OnPropertyChanged(nameof(ShowParsedValue));
                }
            }
        }

        /// <summary>
        /// For UI binding only (as it can return EnumProperty)
        /// </summary>
        public string RawPropertyType
        {
            get
            {
                if (Property is EnumProperty ep)
                {
                    return @"EnumProperty";
                }
                if (Property != null)
                {
                    return Property.PropType.ToString();
                }
                return "Currently loaded export";
            }
        }

        private string _propertyType;
        public string PropertyType
        {
            get
            {
                if (Property != null)
                {
                    if (_propertyType != null && Property is not ArrayPropertyBase)
                    {
                        return _propertyType;
                    }

                    string computed = Property switch
                    {
                        ArrayPropertyBase arrayProp => $"ArrayProperty - {arrayProp.Count} item{(arrayProp.Count != 1 ? "s" : "")}",
                        StructProperty sp => $"{(sp.IsImmutable ? "Immutable " : "")}StructProperty({sp.StructType})",
                        ObjectProperty op => FormatObjectPropertyType(op),
                        EnumProperty ep => $"EnumProperty ({ep.EnumType})",
                        _ => Property.PropType.ToString()
                    };

                    if (Property is not ArrayPropertyBase)
                    {
                        _propertyType = computed;
                    }
                    return computed;
                }
                if (AdvancedModeText != null)
                {
                    return AdvancedModeText;
                }
                return "Currently loaded export";
            }
        }

        private string FormatObjectPropertyType(ObjectProperty op)
        {
            string propType = op.InternalPropType.ToString();
            if (op.Name.Name != null && AttachedExport != null)
            {
                string container = UPParent?.Property is StructProperty psp ? psp.StructType : AttachedExport.ClassName;
                var type = GlobalUnrealObjectInfo.GetPropertyInfo(AttachedExport.Game, op.Name, container, containingExport: AttachedExport);
                return type != null ? $"{propType} ({type.Reference})" : $"{propType} (???)";
            }

            return propType;
        }

        private string _advancedModeText;
        public string AdvancedModeText
        {
            get => _advancedModeText;
            internal set
            {
                SetProperty(ref _advancedModeText, value);
                OnPropertyChanged(nameof(AdvancedModeText));
            }
        }
        public void PrintPretty(string indent, TextWriter str, bool last, ExportEntry associatedExport)
        {
            bool supressNewLine = false;
            if (Property != null)
            {
                str.Write(indent);
                if (last)
                {
                    str.Write("└─");
                    indent += "  ";
                }
                else
                {
                    str.Write("├─");
                    indent += "| ";
                }
                //if (Parent != null && Parent == )
                str.Write(Property.Name + ": " + EditableValue);// + " "  " (" + PropertyType + ")");

                switch (Property)
                {
                    case DelegateProperty dp:
                        str.Write($" {ParsedValue}");
                        break;
                    case ObjectProperty op:
                        {
                            //Resolve
                            string objectName = associatedExport.FileRef.GetEntryString(op.Value);
                            str.Write("  " + objectName);
                            break;
                        }
                    case NameProperty np:
                        //Resolve
                        str.Write($"  {np.Value}_{np.Value.Number}");
                        break;
                    case StringRefProperty srp:
                        {
                            if (associatedExport.FileRef.Game == MEGame.ME1)
                            {
                                //string objectName = associatedExport.FileRef.GetEntryString(srp.Value);
                                //if (InterpreterExportLoader.ME1TalkFiles == null)
                                //{
                                //    InterpreterExportLoader.ME1TalkFiles = new ME1Explorer.TalkFiles();
                                //}
                                //ParsedValue = InterpreterExportLoader.ME1TalkFiles.findDataById(srp.Value);
                                str.Write(" " + ParsedValue);
                            }

                            break;
                        }
                }

                bool isArrayPropertyTable = Property is ArrayPropertyBase;
                if (ChildrenProperties.Count > 1000 && isArrayPropertyTable)
                {
                    str.Write($" is very large array ({ChildrenProperties.Count} items) - skipping");
                    return;
                }

                if (Property.Name.Name is "CompressedTrackOffsets" or "LookupTable")
                {
                    str.Write(" - suppressed by data dumper.");
                    return;
                }
            }
            else
            {
                supressNewLine = true;
            }
            for (int i = 0; i < ChildrenProperties.Count; i++)
            {
                if (ChildrenProperties[i].Property is NoneProperty)
                {
                    continue;
                }
                if (!supressNewLine)
                {
                    str.Write("\n");
                }
                else
                {
                    supressNewLine = false;
                }
                ChildrenProperties[i].PrintPretty(indent, str, i == ChildrenProperties.Count - 1 || (i == ChildrenProperties.Count - 2 && ChildrenProperties[^1].Property is NoneProperty), associatedExport);
            }
        }

        public override string ToString()
        {
            return "UPropertyTreeViewEntry " + DisplayName;
        }
    }
}
