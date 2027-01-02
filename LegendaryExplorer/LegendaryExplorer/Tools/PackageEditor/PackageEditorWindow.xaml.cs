using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Interop;
using Key = System.Windows.Input.Key;
using GongSolutions.Wpf.DragDrop;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Libraries;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorerCore.Misc.ME3Tweaks;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.SharedUI.PeregrineTreeView;
using LegendaryExplorer.Tools.Meshplorer;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Shaders;
using LegendaryExplorer.Tools.MaterialEditor;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.TLK.ME1;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using LegendaryExplorerCore.UnrealScript;
using LegendaryExplorerCore.UnrealScript.Compiling.Errors;
using Microsoft.Win32;
using Microsoft.Xaml.Behaviors;
using Microsoft.WindowsAPICodePack.Dialogs;
using LegendaryExplorerCore.Audio;
using LegendaryExplorer.Packages;
using LegendaryExplorer.Tools.MaterialShaderCompilation;
using LegendaryExplorerCore.Localization;
using LegendaryExplorerCore.Pathing;
using LegendaryExplorerCore.UnrealScript.Language.Tree;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.AssetViewer;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorer.GameInterop;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using MessageBoxResult = System.Windows.MessageBoxResult;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using LegendaryExplorer.Tools.ObjectReferenceViewer;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.Tools.Dialogue_Editor.DialogueEditorExperiments;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using System.Windows.Media;
using TextureImage = LegendaryExplorerCore.Textures.Image;
using Texture2D = LegendaryExplorerCore.Unreal.Classes.Texture2D;

namespace LegendaryExplorer.Tools.PackageEditor
{
    /// <summary>
    /// Interaction logic for PackageEditorWPF.xaml
    /// </summary>
    public partial class PackageEditorWindow : WPFBase, IDropTarget, IBusyUIHost, IRecents
    {
        private readonly record struct NameArrayPathSegment(NameReference ArrayName, int? StructIndex);

        private readonly record struct NameUsagePropertyPathSegment(string PropertyName, int? ArrayIndex);

        private readonly record struct TreeViewScrollState(double HorizontalOffset, double VerticalOffset);

        private readonly record struct TextureTfcMoveResult(int MovedCount, int FailedCount, List<EntryStringPair> Messages);

        private const int SearchBatchSize = 4096;
        private const int SearchYieldThresholdMs = 16;

        private CancellationTokenSource _entrySearchCancellationTokenSource;

        private TextBox _inlineObjectNameEditor;
        private IntegerUpDown _inlineObjectNameIndexEditor;
        private Panel _inlineObjectNameEditorPanel;
        private TextBlock _inlineObjectNameDisplay;
        private TreeViewEntry _inlineObjectNameNode;
        private bool _isEndingInlineObjectNameEdit;

        private static readonly HashSet<string> CommonStringRefPropertyNames =
        [
            "m_nStrRefID",
            "nLineStrRef",
            "nStrRefID",
            "m_iStringRef",
            "m_iDescriptionStringRef",
            "m_srStringID"
        ];

        private sealed record NameArrayUsageMatch(
            ExportEntry Entry,
            string DisplayPath,
            NameReference ArrayName,
            int SourceElementIndex,
            NameReference SourceName,
            IReadOnlyList<NameArrayPathSegment> PathSegments)
        {
            public string PathKey => string.Join("/", PathSegments.Select(segment => segment.StructIndex is int index ? $"{segment.ArrayName.Instanced}[{index}]" : segment.ArrayName.Instanced).Append(ArrayName.Instanced));

            private bool TryTraversePath(PropertyCollection rootProps, out PropertyCollection targetProps)
            {
                PropertyCollection currentProps = rootProps;
                foreach (var segment in PathSegments)
                {
                    if (segment.StructIndex is int structIndex)
                    {
                        if (currentProps.GetProp<ArrayProperty<StructProperty>>(segment.ArrayName) is not { } structArray
                            || structIndex < 0
                            || structIndex >= structArray.Count)
                        {
                            targetProps = null;
                            return false;
                        }

                        currentProps = structArray[structIndex].Properties;
                    }
                    else
                    {
                        if (currentProps.GetProp<StructProperty>(segment.ArrayName) is not { } structProp)
                        {
                            targetProps = null;
                            return false;
                        }

                        currentProps = structProp.Properties;
                    }
                }

                targetProps = currentProps;
                return true;
            }

            public bool TryApply(PropertyCollection rootProps, NameReference targetName)
            {
                if (!TryTraversePath(rootProps, out PropertyCollection currentProps))
                {
                    return false;
                }

                if (currentProps.GetProp<ArrayProperty<NameProperty>>(ArrayName) is not { } nameArray)
                {
                    return false;
                }

                if (nameArray.Any(prop => prop.Value == targetName))
                {
                    return false;
                }

                int insertIndex = Math.Min(SourceElementIndex + 1, nameArray.Count);
                nameArray.Insert(insertIndex, new NameProperty(targetName));
                return true;
            }

            public bool TryRemove(PropertyCollection rootProps, NameReference targetName)
            {
                if (!TryTraversePath(rootProps, out PropertyCollection currentProps))
                {
                    return false;
                }

                if (currentProps.GetProp<ArrayProperty<NameProperty>>(ArrayName) is not { } nameArray
                    || SourceElementIndex < 0
                    || SourceElementIndex >= nameArray.Count
                    || nameArray[SourceElementIndex].Value != targetName)
                {
                    return false;
                }

                nameArray.RemoveAt(SourceElementIndex);
                return true;
            }
        }

        public enum CurrentViewMode
        {
            Names,
            Imports,
            Exports,
            Tree
        }

        public static readonly string[] ExportFileTypes =
            ["GFxMovieInfo", "BioSWF", "Texture2D", "WwiseStream", "BioTlkFile"];

        public static readonly string[] ExportIconTypes =
        [
            "GFxMovieInfo", "BioSWF", "Texture2D", "WwiseStream", "BioTlkFile",
            "World", "Package", "StaticMesh", "SkeletalMesh", "FracturedStaticMesh", "Sequence", "Material", "Function", "Class", "State",
            "TextureCube", "Bio2DA", "Bio2DANumberedRows", "DecalMaterial", "MaterialInstanceConstant"
        ];

        internal static readonly HashSet<string> ExportIconTypesSet = [.. ExportIconTypes];

        //Objects in this collection are displayed on the left list view (names, imports, exports)

        readonly Dictionary<ExportLoaderControl, TabItem> ExportLoaders = [];

        private bool _exportLoadersInitialized;
        internal InterpreterExportLoader InterpreterTab_Interpreter;
        internal EntryMetadataExportLoader MetadataTab_MetadataEditor;
        internal Bio2DAEditorWPF Bio2DATab_Bio2DAEditor;
        internal TextureViewerExportLoader EmbeddedTextureViewerTab_EmbededTextureViewer;
        internal BinaryInterpreterWPF BinaryInterpreterTab_BinaryInterpreter;
        internal MeshRenderer MeshRendererTab_MeshRenderer;
        internal BioStageEditor BioStageTab_BioStageEditor;
        internal BioMorphFaceEditor MorphEditorTab_MorphEditor;
        internal BytecodeEditor BytecodeTab_BytecodeEditor;
        internal LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.UnrealScriptIDE ScriptTab_UnrealScriptIDE;
        internal CurveEditor CurveTab_CurveEditor;
        internal CurveEditor3D Curve3DTab_CurveEditor;
        internal FaceFXAnimSetEditorControl FaceFXTab_Editor;
        internal Soundpanel SoundTab_Soundpanel;
        internal NativeScaleformExportLoader JPEXLauncherTab_JPEXLauncher;
        internal TLKEditorExportLoader TlkEditorTab_TlkEditor;
        internal MaterialGraphExportLoader MaterialGraphEditorTab_MaterialGraphLoader;
        internal LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor.MaterialEditorExportLoader MaterialEditorTab_MaterialEditorExportLoader;
        internal ShaderExportLoader MaterialViewerTab_MaterialExportLoader;
        internal BIKExternalExportLoader RADLauncherTab_BIKLauncher;
        internal CollectionActorEditorExportLoader CollectionActorEditorTab_CollectionActorEditor;
        internal ParticleSystemExportLoader ParticleSystemTab_ParticleSystemLoader;
        internal ParticleModuleExportLoader ParticleModuleTab_ParticleModuleLoader;
        internal AnimNodeExportLoader AnimNodeTab_AnimNodeLoader;
        internal ActorPreviewControl ActorPreviewTab_ActorPreviewControl;
        internal GesturePreviewExportLoader GesturePreviewTab_GesturePreview;
        internal AnimationPreviewExportLoader AnimationsTab_AnimationPreview;

        private readonly bool _enableRecents;

        private CurrentViewMode _currentView;

        public CurrentViewMode CurrentView
        {
            get => _currentView;
            set
            {
                if (SetProperty(ref _currentView, value))
                {
                    CancelEntrySearch();
                    switch (value)
                    {
                        case CurrentViewMode.Names:
                            TextSearch.SetTextPath(LeftSide_ListView, "Name");
                            ClearPreviewPane();
                            break;
                        case CurrentViewMode.Imports:
                            TextSearch.SetTextPath(LeftSide_ListView, "ObjectName");
                            break;
                        case CurrentViewMode.Exports:
                            TextSearch.SetTextPath(LeftSide_ListView, "ObjectName");
                            break;
                    }

                    RefreshView();
                }
            }
        }

        public ObservableCollectionExtended<object> LeftSideList_ItemsSource { get; } = [];

        //referenced by EntryMetaDataExportLoader's xaml, do not make private
        public ObservableCollectionExtended<IndexedName> NamesList { get; } = [];

        public ObservableCollectionExtended<TreeViewEntry> AllTreeViewNodesX { get; } = [];
        private Dictionary<int, TreeViewEntry> _treeNodesByIndex = [];
        private TreeViewEntry _indexedTreeRoot;
        public IEntry ActiveSelectedEntry => TryGetSelectedEntry(out IEntry entry) ? entry : null;
        public ObservableCollectionExtended<IEntry> BackwardsEntries { get; } = new();
        public ObservableCollectionExtended<IEntry> ForwardsEntries { get; } = new();
        private readonly HashSet<TreeViewEntry> _selectedTreeItems = [];
        private TreeViewEntry _treeSelectionAnchor;
        private bool _updatingTreeMultiSelection;

        private TreeViewEntry _selectedItem;
        public TreeViewEntry SelectedItem
        {
            get => _selectedItem;
            set
            {
                var oldEntry = _selectedItem?.Entry;
                // Some weird oddity exists in TreeView WPF where it selects the node twice when expanding stuff
                // and it makes first selection sometimes reset to nothing.
                // This is hack to make it not do that.

                // only allow selecting a null tree entry if there is no package loaded
                bool allowSelection = Pcc != null && value != null;
                if (!allowSelection && Pcc == null) allowSelection = true;

                if (allowSelection && SetProperty(ref _selectedItem, value) && !SuppressSelectionEvent)
                {
                    SyncTreeMultiSelectionWithPrimary(value);
                    OnPropertyChanged(nameof(CanRebuildBioWorldStreamingLevels));
                    //_lastSelectionEvent = now;
                    if (Pcc != null && oldEntry != null && oldEntry.UIndex != 0
                        && ReferenceEquals(oldEntry.FileRef, Pcc)
                        && Pcc.IsEntry(oldEntry.UIndex)
                        && !IsBackForwardsNavigationEvent)
                    {
                        // 0 = tree root
                        //Debug.WriteLine("Push onto backwards: " + oldIndex);
                        BackwardsEntries.Insert(0, oldEntry);
                        ForwardsEntries.Clear(); //forward list is no longer valid
                    }

                    ApplySelectionPreview();
                }
            }
        }

        private void SyncTreeMultiSelectionWithPrimary(TreeViewEntry primaryNode)
        {
            if (_updatingTreeMultiSelection || CurrentView != CurrentViewMode.Tree)
            {
                return;
            }

            if (primaryNode is null)
            {
                ClearTreeMultiSelection();
                return;
            }

            SetTreeMultiSelection([primaryNode], primaryNode, updatePrimarySelection: false, updateAnchor: false);
        }

        private void ClearTreeMultiSelection()
        {
            foreach (TreeViewEntry node in _selectedTreeItems)
            {
                node.IsMultiSelected = false;
            }

            _selectedTreeItems.Clear();
        }

        private void SetTreeMultiSelection(IEnumerable<TreeViewEntry> nodes, TreeViewEntry primaryNode, bool updatePrimarySelection, bool updateAnchor = true)
        {
            _updatingTreeMultiSelection = true;
            try
            {
                ClearTreeMultiSelection();

                foreach (TreeViewEntry node in nodes.Where(node => node is not null).Distinct())
                {
                    node.IsMultiSelected = true;
                    _selectedTreeItems.Add(node);
                }

                if (updateAnchor)
                {
                    _treeSelectionAnchor = primaryNode;
                }

                if (updatePrimarySelection && primaryNode is not null)
                {
                    primaryNode.IsProgramaticallySelecting = true;
                    SelectedItem = primaryNode;
                }
            }
            finally
            {
                _updatingTreeMultiSelection = false;
            }
        }

        private static bool IsTreeNodeVisibleForSelection(TreeViewEntry node)
        {
            if (node is null || !node.IsVisibleInTree)
            {
                return false;
            }

            for (TreeViewEntry current = node.Parent; current is not null; current = current.Parent)
            {
                if (!current.IsVisibleInTree)
                {
                    return false;
                }

                if (current.Parent is not null && !current.IsExpanded)
                {
                    return false;
                }
            }

            return true;
        }

        private List<TreeViewEntry> GetVisibleTreeNodes()
        {
            return AllTreeViewNodesX.Count == 0
                ? []
                : AllTreeViewNodesX[0].FlattenTree().Where(IsTreeNodeVisibleForSelection).ToList();
        }

        private int QueuedGotoNumber;
        private bool IsLoadingFile;
        private DispatcherOperation _pendingStringRefNavigationOperation;
        private DispatcherOperation _pendingReferenceNavigationOperation;
        private CancellationTokenSource _stringRefSearchCancellationTokenSource;
        private ListDialog _stringRefSearchResultsDialog;
        /// <summary>
        /// Caches FaceFXAnimSet export UIndex -> ObjectName so we can detect renames in HandleUpdate.
        /// </summary>
        private Dictionary<int, string> _faceFXAnimSetNameCache = [];
        private int treeLoadVersion;

        private string _searchHintText = "Object name";

        public string SearchHintText
        {
            get => _searchHintText;
            set => SetProperty(ref _searchHintText, value);
        }

        private string _gotoHintText = "UIndex";
        private string _stringRefSearchText;
        private bool SuppressSelectionEvent;

        private bool _showOnlyEditedTreeViewItems;
        private readonly HashSet<int> _comparedChangedEntryIndices = [];
        private string _selectedClassSearch;
        public string SelectedClassSearch
        {
            get => _selectedClassSearch;
            set => SetProperty(ref _selectedClassSearch, value);
        }

        public bool ShowOnlyEditedTreeViewItems
        {
            get => _showOnlyEditedTreeViewItems;
            set
            {
                if (SetProperty(ref _showOnlyEditedTreeViewItems, value))
                {
                    ApplyTreeViewEditedFilter();
                }
            }
        }

        public string GotoHintText
        {
            get => _gotoHintText;
            set => SetProperty(ref _gotoHintText, value);
        }

        public string StringRefSearchText
        {
            get => _stringRefSearchText;
            set
            {
                if (SetProperty(ref _stringRefSearchText, value))
                    ScheduleLiveFilter();
            }
        }

        public double StringRefSearchBoxWidth
        {
            get
            {
                double width = ActualWidth;
                if (width < 1250)
                {
                    return 40;
                }

                if (width < 1450)
                {
                    return 70;
                }

                if (width < 1650)
                {
                    return 100;
                }

                return 150;
            }
        }

        private bool _showExperiments = App.IsDebug || Settings.PackageEditor_ShowExperiments;
        public bool ShowExperiments
        {
            get => _showExperiments;
            set
            {
                SetProperty(ref _showExperiments, value);
                Settings.PackageEditor_ShowExperiments = value;
            }
        }

        #region Commands
        public ICommand NavigateBackCommand { get; set; }
        public ICommand NavigateForwardCommand { get; set; }
        public ICommand ForceReloadPackageCommand { get; set; }
        public ICommand ComparePackagesCommand { get; set; }
        public ICommand StructuralComparePackagesCommand { get; set; }
        public ICommand OpenOtherVersionCommand { get; set; }
        public ICommand OpenHighestMountedCommand { get; set; }
        public ICommand OpenHighestMountedLinkedFileCommand { get; set; }
        public ICommand CompareToUnmoddedCommand { get; set; }
        public ICommand StructuralCompareToUnmoddedCommand { get; set; }
        public ICommand ExportAllDataCommand { get; set; }
        public ICommand ExportBinaryDataCommand { get; set; }
        public ICommand ImportAllDataCommand { get; set; }
        public ICommand ImportBinaryDataCommand { get; set; }
        public ICommand CloneCommand { get; set; }
        public ICommand CloneTreeCommand { get; set; }
        public ICommand MultiCloneCommand { get; set; }
        public ICommand MultiCloneTreeCommand { get; set; }
        public ICommand FindEntryViaOffsetCommand { get; set; }
        public ICommand FindEntryViaBadIndexCommand { get; set; }
        public ICommand ResolveImportsTreeViewCommand { get; set; }
        public ICommand CheckForDuplicateIndexesCommand { get; set; }
        public ICommand CheckForInvalidObjectPropertiesCommand { get; set; }
        public ICommand CheckForBrokenMaterialsCommand { get; set; }
        public ICommand CheckForScriptErrorsCommand { get; set; }
        public ICommand CheckForInvalidPropertiesCommand { get; set; }
        public ICommand AuditLightmapAllocationsCommand { get; set; }
        public ICommand EditNameCommand { get; set; }
        public ICommand AddNameCommand { get; set; }
        public ICommand CopyNameCommand { get; set; }
        public ICommand FindNameUsagesCommand { get; set; }
        public ICommand ViewInAssetViewerCommand { get; set; }
        public ICommand RebuildStreamingLevelsCommand { get; set; }
        public ICommand ExportEmbeddedFileCommand { get; set; }
        public ICommand ImportEmbeddedFileCommand { get; set; }
        public ICommand ReindexCommand { get; set; }
        public ICommand TrashCommand { get; set; }
        public ICommand TrashChildrenCommand { get; set; }
        public ICommand SetIndicesInTreeToZeroCommand { get; set; }
        public ICommand PackageHeaderViewerCommand { get; set; }
        public ICommand LECLEditorCommand { get; set; }
        public ICommand CreateNewPackageGUIDCommand { get; set; }
        public ICommand RestoreExportCommand { get; set; }
        public ICommand RestoreExportTreeCommand { get; set; }
        public ICommand SetPackageAsFilenamePackageCommand { get; set; }
        public ICommand FindEntryViaTagCommand { get; set; }
        public ICommand PopoutCurrentViewCommand { get; set; }
        public ICommand BulkExportSWFCommand { get; set; }
        public ICommand BulkImportSWFCommand { get; set; }
        public ICommand OpenFileCommand { get; set; }
        public ICommand NewFileCommand { get; set; }
        public ICommand NewLevelFileCommand { get; set; }
        public ICommand SaveFileCommand { get; set; }
        public ICommand SaveAsCommand { get; set; }
        public ICommand FindCommand { get; set; }
        public ICommand SearchStringRefsCommand { get; set; }
        public ICommand FindAllClassInstancesCommand { get; set; }
        public ICommand GotoCommand { get; set; }
        public ICommand GoToLastExportCommand { get; set; }
        public ICommand FocusSelectedCommand { get; set; }
        public ICommand TabRightCommand { get; set; }
        public ICommand TabLeftCommand { get; set; }
        public ICommand FindReferencesCommand { get; set; }
        public ICommand OpenExportInCommand { get; set; }
        public ICommand CompactShaderCacheCommand { get; set; }
        public ICommand RebuildTerrainShadersCommand { get; set; }
        public ICommand GoToArchetypeCommand { get; set; }
        public ICommand ReplaceNamesCommand { get; set; }
        public ICommand NavigateToEntryCommand { get; set; }
        public ICommand OpenEntryInNewWindowCommand { get; set; }
        public ICommand ResolveImportCommand { get; set; }
        public ICommand ExtractToPackageCommand { get; set; }
        public ICommand PackageExportIsSelectedCommand { get; set; }
        public ICommand ReindexDuplicateIndexesCommand { get; set; }
        public ICommand ReplaceReferenceLinksCommand { get; set; }
        public ICommand CalculateExportMD5Command { get; set; }
        public ICommand CreateClassCommand { get; set; }
        public ICommand CreatePackageExportCommand { get; set; }
        public ICommand CreateObjectRedirectorCommand { get; set; }
        public ICommand CreateObjectReferencerCommand { get; set; }
        public ICommand CreateTextureCommand { get; set; }
        public ICommand CreateMorphCommand { get; set; }
        public ICommand CreateStaticMeshActorCommand { get; set; }
        public ICommand CreateInterpActorCommand { get; set; }
        public ICommand CreateEmitterCommand { get; set; }
        public ICommand CreateParticleSystemCommand { get; set; }
        public ICommand CreateDecalActorCommand { get; set; }
        public ICommand CreateLensFlareSourceCommand { get; set; }
        public ICommand CreatePointOfInterestCommand { get; set; }
        public ICommand CreateLightActorCommand { get; set; }
        public ICommand CreateStaticMeshCollectionActorCommand { get; set; }
        public ICommand CreateStaticLightCollectionActorCommand { get; set; }
        public ICommand DeleteEntryCommand { get; set; }
        public ICommand ExportAllPropsCommand { get; set; }
        public ICommand ApplyBulkPropEditsCommand { get; set; }
        public ICommand ViewReferenceGraphCommand { get; set; }
        public ICommand AddInterpGroupCommand { get; set; }
        public ICommand AddInterpTrackCommand { get; set; }
        public ICommand BulkEditInterpGroupsCommand { get; set; }
        public ICommand OpenGestureImporterCommand { get; set; }
        public ICommand AddGestureTrackFavoriteCommand { get; set; }
        public ICommand ShiftInterpTrackMoveCommand { get; set; }
        public ICommand GenerateCameraPresetsCommand { get; set; }
        public ICommand ShiftInterpTrackMovesInPackageCommand { get; set; }
        public ICommand ShiftInterpTrackMovesInInterpDataCommand { get; set; }
        public ICommand ShiftLevelActorsCommand { get; set; }
        public ICommand AdjustInterpTimeOffsetsCommand { get; set; }
        public ICommand AddAllAssetsToReferencerCommand { get; set; }
        public ICommand CloneTreeToFolderCommand { get; set; }
        public ICommand MatchMaterialsToSkeletalMeshCommand { get; set; }
        public ICommand OpenAssetImporterCommand { get; set; }

        private void LoadCommands()
        {
            CalculateExportMD5Command = new GenericCommand(CalculateExportMD5, ExportIsSelected);
            CompareToUnmoddedCommand = new GenericCommand(() => SharedPackageTools.ComparePackageToUnmodded(this, entryDoubleClickToTreeview), () => SharedPackageTools.CanCompareToUnmodded(this));
            StructuralCompareToUnmoddedCommand = new GenericCommand(() => SharedPackageTools.ComparePackageToUnmodded(this, entryDoubleClickToTreeview, true), () => SharedPackageTools.CanCompareToUnmodded(this));
            ComparePackagesCommand = new GenericCommand(() => SharedPackageTools.ComparePackageToAnother(this, entryDoubleClickToTreeview), PackageIsLoaded);
            StructuralComparePackagesCommand = new GenericCommand(() => SharedPackageTools.ComparePackageToAnother(this, entryDoubleClickToTreeview, true), PackageIsLoaded);
            ExportAllDataCommand = new GenericCommand(ExportAllData, ExportIsSelected);
            ExportBinaryDataCommand = new GenericCommand(ExportBinaryData, ExportIsSelected);
            ImportAllDataCommand = new GenericCommand(ImportAllData, ExportIsSelected);
            ImportBinaryDataCommand = new GenericCommand(ImportBinaryData, ExportIsSelected);
            CloneCommand = new GenericCommand(() => CloneEntry(1), EntryIsSelected);
            CloneTreeCommand = new GenericCommand(() => CloneTree(1), TreeEntryIsSelected);
            MultiCloneCommand = new GenericCommand(CloneEntryMultiple, EntryIsSelected);
            MultiCloneTreeCommand = new GenericCommand(CloneTreeMultiple, TreeEntryIsSelected);
            FindEntryViaOffsetCommand = new GenericCommand(FindEntryViaOffset, PackageIsLoaded);
            FindEntryViaBadIndexCommand = new GenericCommand(FindEntryViaBadIndex, PackageIsLoaded);
            CheckForDuplicateIndexesCommand = new GenericCommand(CheckForDuplicateIndexes, PackageIsLoaded);
            CheckForInvalidObjectPropertiesCommand = new GenericCommand(CheckForBadObjectPropertyReferences, PackageIsLoaded);
            CheckForBrokenMaterialsCommand = new GenericCommand(CheckForBrokenMaterials, IsLoadedPackageME);
            CheckForScriptErrorsCommand = new GenericCommand(CheckForScriptErrors, IsLoadedPackageME);
            CheckForInvalidPropertiesCommand = new GenericCommand(CheckForInvalidProperties, IsLoadedPackageME);
            AuditLightmapAllocationsCommand = new GenericCommand(AuditLightmapAllocations);
            EditNameCommand = new GenericCommand(EditName, NameIsSelected);
            AddNameCommand = new RelayCommand(AddName, CanAddName);
            CopyNameCommand = new GenericCommand(CopyName, NameIsSelected);
            FindNameUsagesCommand = new GenericCommand(FindNameUsages, NameIsSelected);
            ViewInAssetViewerCommand = new GenericCommand(ViewInAssetViewer, CanViewInAssetViewer);
            RebuildStreamingLevelsCommand = new GenericCommand(RebuildStreamingLevels, () => CanRebuildBioWorldStreamingLevels);
            ExportEmbeddedFileCommand = new GenericCommand(ExportEmbeddedFilePrompt, DoesSelectedItemHaveEmbeddedFile);
            ImportEmbeddedFileCommand = new GenericCommand(ImportEmbeddedFile, DoesSelectedItemHaveEmbeddedFile);
            FindReferencesCommand = new GenericCommand(FindReferencesToObject, EntryIsSelected);
            ReindexCommand = new GenericCommand(ReindexObjectByName, ExportIsSelected);
            SetIndicesInTreeToZeroCommand = new GenericCommand(SetIndicesInTreeToZero, TreeEntryIsSelected);
            TrashCommand = new GenericCommand(() => TrashEntryAndChildren(true), () => TreeEntryIsSelected());
            TrashChildrenCommand = new GenericCommand(() => TrashEntryAndChildren(false), () => TreeEntryHasChildren());
            PackageHeaderViewerCommand = new GenericCommand(ViewPackageInfo, PackageIsLoaded);
            LECLEditorCommand = new GenericCommand(EditLECLData, CanEditLECLData);
            PackageExportIsSelectedCommand = new EnableCommand(PackageExportIsSelected);
            CreateNewPackageGUIDCommand = new GenericCommand(GenerateNewGUIDForSelected, PackageExportIsSelected);
            SetPackageAsFilenamePackageCommand = new GenericCommand(SetSelectedAsFilenamePackage, PackageExportIsSelected);
            FindEntryViaTagCommand = new GenericCommand(FindEntryViaTag, PackageIsLoaded);
            PopoutCurrentViewCommand = new GenericCommand(PopoutCurrentView, ExportIsSelected);
            CompactShaderCacheCommand = new GenericCommand(CompactShaderCache, HasShaderCache);
            RebuildTerrainShadersCommand = new GenericCommand(RebuildTerrainShaders, TerrainOrTerrainMaterialIsSelected);
            GoToArchetypeCommand = new GenericCommand(GoToArchetype, CanGoToArchetype);
            ReplaceNamesCommand = new GenericCommand(SearchReplaceNames, PackageIsLoaded);
            ReindexDuplicateIndexesCommand = new GenericCommand(ReindexDuplicateIndexes, PackageIsLoaded);
            ReplaceReferenceLinksCommand = new GenericCommand(ReplaceReferenceLinks, EntryIsSelected);
            OpenFileCommand = new GenericCommand(OpenFile);
            NewFileCommand = new GenericCommand(NewFile);
            NewLevelFileCommand = new GenericCommand(NewLevelFile);
            SaveFileCommand = new GenericCommand(SaveFile, PackageIsLoaded);
            SaveAsCommand = new GenericCommand(SaveFileAs, PackageIsLoaded);
            FindCommand = new GenericCommand(FocusSearch, PackageIsLoaded);
            SearchStringRefsCommand = new GenericCommand(SearchStringRefs, CanSearchStringRefs);
            GotoCommand = new GenericCommand(FocusGoto, PackageIsLoaded);
            GoToLastExportCommand = new GenericCommand(GoToLastExport, () => Pcc?.Exports.Count > 0);
            FocusSelectedCommand = new GenericCommand(FocusSelected, CanFocusSelected);
            TabRightCommand = new GenericCommand(TabRight, PackageIsLoaded);
            TabLeftCommand = new GenericCommand(TabLeft, PackageIsLoaded);

            BulkExportSWFCommand = new GenericCommand(BulkExportSWFs, PackageIsLoaded);
            BulkImportSWFCommand = new GenericCommand(BulkImportSWFs, PackageIsLoaded);
            OpenExportInCommand = new RelayCommand(OpenExportIn, CanOpenExportIn);
            AddInterpGroupCommand = new RelayCommand(AddInterpGroup, CanAddInterpGroup);
            AddInterpTrackCommand = new GenericCommand(AddInterpTrack, CanAddInterpTrack);
            BulkEditInterpGroupsCommand = new GenericCommand(BulkEditInterpGroups, CanBulkEditInterpGroups);
            OpenGestureImporterCommand = new GenericCommand(OpenGestureImporter, CanOpenGestureImporter);
            AddGestureTrackFavoriteCommand = new GenericCommand(AddGestureTrackFavorite, CanAddGestureTrackFavorite);
            ShiftInterpTrackMoveCommand = new GenericCommand(ShiftSelectedInterpTrackMove, CanShiftInterpTrackMove);
            GenerateCameraPresetsCommand = new GenericCommand(GenerateCameraPresets, CanGenerateCameraPresets);
            ShiftInterpTrackMovesInPackageCommand = new GenericCommand(ShiftInterpTrackMovesInSelectedPackage, PackageExportIsSelected);
            ShiftInterpTrackMovesInInterpDataCommand = new GenericCommand(ShiftInterpTrackMovesInSelectedInterpData, CanBulkEditInterpGroups);
            ShiftLevelActorsCommand = new GenericCommand(ShiftSelectedLevelActors, CanShiftSelectedLevelActors);
            AdjustInterpTimeOffsetsCommand = new GenericCommand(AdjustSelectedInterpTimeOffsets, CanAdjustSelectedInterpTimeOffsets);
            AddAllAssetsToReferencerCommand = new GenericCommand(AddAllAssetsToReferencer, ObjectReferencerIsSelected);
            CloneTreeToFolderCommand = new GenericCommand(CloneTreeToFolder, ExportIsSelected);
            MatchMaterialsToSkeletalMeshCommand = new GenericCommand(MatchMaterialsToSkeletalMesh);

            NavigateToEntryCommand = new RelayCommand(NavigateToEntry, CanNavigateToEntry);
            OpenEntryInNewWindowCommand = new RelayCommand(OpenEntryInNewWindow, CanNavigateToEntry);

            ResolveImportCommand = new GenericCommand(OpenImportDefinition, ImportIsSelected);
            ResolveImportsTreeViewCommand = new GenericCommand(ResolveImportsTreeView, PackageIsLoaded);
            FindAllClassInstancesCommand = new GenericCommand(FindAllInstancesOfClass, PackageIsLoaded);
            ExtractToPackageCommand = new GenericCommand(ExtractEntryToNewPackage, ExportIsSelected);

            RestoreExportCommand = new GenericCommand(RestoreExportData, ExportIsSelected);
            RestoreExportTreeCommand = new GenericCommand(RestoreExportDataForWholeTree, ExportIsSelected);
            OpenOtherVersionCommand = new GenericCommand(OpenOtherVersion, IsLoadedPackageME);
            OpenHighestMountedCommand = new GenericCommand(OpenHighestMountedVersion, IsLoadedPackageME);
            OpenHighestMountedLinkedFileCommand = new GenericCommand(OpenHighestMountedLinkedFile, IsLoadedPackageME);

            //do not change lambda to method group here! causes runtime error
            ForceReloadPackageCommand = new GenericCommand(() => ExperimentsMenu.ForceReloadPackageWithoutSharing(), () => ShowExperiments && ExperimentsMenu.CanForceReload());

            NavigateForwardCommand = new GenericCommand(NavigateToNextEntry, () => CanNavigateSelectionHistory(ForwardsEntries));
            NavigateBackCommand = new GenericCommand(NavigateToPreviousEntry, () => CanNavigateSelectionHistory(BackwardsEntries));

            CreateClassCommand = new GenericCommand(CreateClass, IsLoadedPackageME);
            CreatePackageExportCommand = new GenericCommand(CreatePackageExport, IsLoadedPackageME);
            CreateObjectRedirectorCommand = new GenericCommand(CreateObjectRedirector, ExportIsSelected);
            CreateObjectReferencerCommand = new GenericCommand(CreateObjectReferencer, IsLoadedPackageME);
            CreateTextureCommand = new GenericCommand(CreateTexture, IsLoadedPackageME);
            CreateMorphCommand = new GenericCommand(CreateMorph, () => Pcc?.Game is MEGame.LE1 or MEGame.LE2 or MEGame.LE3);
            CreateStaticMeshActorCommand = new GenericCommand(() => CreateActorInPackage("StaticMeshActor"), IsLoadedPackageME);
            CreateInterpActorCommand = new GenericCommand(() => CreateActorInPackage("InterpActor"), IsLoadedPackageME);
            CreateEmitterCommand = new GenericCommand(CreateEmitterWithChoice, IsLoadedPackageME);
            CreateParticleSystemCommand = new GenericCommand(CreateParticleSystemWithVfxCreator, IsLoadedPackageME);
            CreateDecalActorCommand = new GenericCommand(() => CreateActorInPackage("DecalActor"), IsLoadedPackageME);
            CreateLensFlareSourceCommand = new GenericCommand(() => CreateActorInPackage("LensFlareSource"), () => Pcc != null && ActorCreator.IsSupportedLensFlareSource(Pcc.Game));
            CreatePointOfInterestCommand = new GenericCommand(() => CreateActorInPackage("SFXPointOfInterest"), () => Pcc != null && Pcc.Game.IsGame3());
            CreateLightActorCommand = new RelayCommand(
                param =>
                {
                    if (param is string lightClassName)
                    {
                        CreateActorInPackage(lightClassName);
                    }
                },
                param => Pcc != null && param is string lightClassName && ActorCreator.IsSupportedLightActorClass(Pcc.Game, lightClassName));
            CreateStaticMeshCollectionActorCommand = new GenericCommand(() => CreateBlankCollectionActor(nameof(StaticMeshCollectionActor)), IsLoadedPackageME);
            CreateStaticLightCollectionActorCommand = new GenericCommand(() => CreateBlankCollectionActor(nameof(StaticLightCollectionActor)), IsLoadedPackageME);
            DeleteEntryCommand = new GenericCommand(DeleteEntry, EntryIsSelected);

            ExportAllPropsCommand = new GenericCommand(ExportAllProps, PackageIsLoaded);
            ApplyBulkPropEditsCommand = new GenericCommand(ApplyBulkPropEdits, PackageIsLoaded);
            ViewReferenceGraphCommand = new GenericCommand(ViewReferenceGraph, EntryIsSelected);
            OpenAssetImporterCommand = new GenericCommand(OpenAssetImporter, PackageIsLoaded);
        }

        private void OpenAssetImporter()
        {
            if (Pcc == null) return;
            var targetPcc = Pcc;
            AssetDatabaseWindow.OpenForImport(this, targetPcc.Game, importItems =>
            {
                if (!IsLoaded || !ReferenceEquals(Pcc, targetPcc))
                {
                    MessageBox.Show("The target package is no longer open in this Package Editor window.", "Asset Importer");
                    return;
                }
                IsBusy = true;
                BusyText = "Importing assets...";
                Task.Run(() =>
                {
                    var allRelinkIssues = new List<EntryStringPair>();
                    using var cache = new PackageCache();
                    foreach (var item in importItems)
                    {
                        if (item.ResolvedFilePath is null) continue;
                        try
                        {
                            using var sourcePcc = MEPackageHandler.OpenMEPackage(item.ResolvedFilePath);
                            if (!sourcePcc.IsUExport(item.UIndex)) continue;
                            var sourceExport = sourcePcc.GetUExport(item.UIndex);
                            var rop = new RelinkerOptionsPackage(cache)
                            {
                                ImportExportDependencies = true,
                                PortImportsMemorySafe = true,
                            };
                            IEntry targetLink = null;
                            if (!string.IsNullOrEmpty(sourceExport.ParentFullPath))
                            {
                                targetLink = EntryImporter.GetOrAddCrossImportOrPackage(
                                    sourceExport.ParentFullPath, sourcePcc, targetPcc, rop);
                            }
                            var results = EntryImporter.ImportAndRelinkEntries(
                                EntryImporter.PortingOption.CloneAllDependencies,
                                sourceExport, targetPcc, targetLink, true, rop, out IEntry importedEntry);
                            SynchronizeImportedSequenceObjects(sourceExport, targetLink, importedEntry, rop);
                            if (results is not null)
                                allRelinkIssues.AddRange(results);
                        }
                        catch (Exception ex)
                        {
                            allRelinkIssues.Add(new EntryStringPair(
                                $"Error importing '{item.DisplayName}': {ex.Message}"));
                        }
                    }
                    return allRelinkIssues;
                }).ContinueWithOnUIThread(prevTask =>
                {
                    IsBusy = false;
                    if (prevTask.IsFaulted)
                    {
                        if (IsLoaded)
                            MessageBox.Show(this, $"Error importing assets:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Asset Importer");
                        return;
                    }
                    if (!prevTask.IsCanceled)
                    {
                        EntryImporterExtended.ShowRelinkResultsIfAny(prevTask.Result);
                    }
                });
            });
        }

        private void FindEntryViaBadIndex()
        {
            if (Pcc == null)
            {
                return;
            }

            string input = "Enter the bad export/import index that is listed in the output of Debug Logger.";
            string result = PromptDialog.Prompt(this, input, "Enter bad index");
            if (result != null)
            {
                try
                {
                    int badIndex = int.Parse(result);

                    using var decomp = Pcc.SaveToStream(false);
                    int foundOffset = -1;
                    int length = (int)decomp.Length;
                    byte[] buffer = decomp.GetBuffer();
                    var span = buffer.AsSpan(0, length);
                    for (int pos = 0; pos <= length - 4; pos++)
                    {
                        if (EndianReader.ToInt32(span, pos, Pcc.Endian) == badIndex)
                        {
                            foundOffset = pos;
                            break;
                        }
                    }

                    if (foundOffset >= 0)
                    {
                        GotoEntryViaOffset(foundOffset);
                    }
                    else
                    {
                        MessageBox.Show($"Did not find any instance of the number {badIndex} in the uncompressed package file.");
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Error: " + ex.Message);
                }
            }
        }

        private void GotoEntryViaOffset(int offset)
        {
            if (Pcc is null)
            {
                return;
            }

            for (int i = 0; i < Pcc.ImportCount; i++)
            {
                ImportEntry imp = Pcc.Imports[i];
                if (offset >= imp.HeaderOffset && offset < imp.HeaderOffset + ImportEntry.HeaderLength)
                {
                    GoToNumber(imp.UIndex);
                    Metadata_Tab.IsSelected = true;
                    MetadataTab_MetadataEditor.SetHexboxSelectedOffset(offset - imp.HeaderOffset);
                    return;
                }
            }

            foreach (ExportEntry exp in Pcc.Exports)
            {
                //header
                if (offset >= exp.HeaderOffset && offset < exp.HeaderOffset + exp.HeaderLength)
                {
                    GoToNumber(exp.UIndex);
                    Metadata_Tab.IsSelected = true;
                    MetadataTab_MetadataEditor.SetHexboxSelectedOffset(offset - exp.HeaderOffset);
                    return;
                }

                //data
                if (offset >= exp.DataOffset && offset < exp.DataOffset + exp.DataSize)
                {
                    GoToNumber(exp.UIndex);
                    int inExportDataOffset = offset - exp.DataOffset;
                    int propsEnd = exp.propsEnd();

                    if (inExportDataOffset > propsEnd && exp.DataSize > propsEnd &&
                        BinaryInterpreterTab_BinaryInterpreter.CanParse(exp))
                    {
                        BinaryInterpreterTab_BinaryInterpreter.SetHexboxSelectedOffset(inExportDataOffset);
                        BinaryInterpreter_Tab.IsSelected = true;
                    }
                    else
                    {
                        InterpreterTab_Interpreter.SetHexboxSelectedOffset(inExportDataOffset);
                        Interpreter_Tab.IsSelected = true;
                    }

                    return;
                }
            }

            MessageBox.Show($"No entry or header containing offset 0x{offset:X8} was found.");
        }

        private void ViewReferenceGraph()
        {
            if (TryGetSelectedEntry(out var entry))
            {
                var orv = new ObjectReferenceViewerWindow(entry, GetEntryDoubleClickAction());
                orv.Show();
            }
        }

        private void ViewInAssetViewer()
        {
            if (TryGetSelectedExport(out var currentExport) && AssetViewerWindow.SupportsAsset(currentExport))
            {
                AssetViewerWindow.PreviewAsset(currentExport);
            }
        }

        private void MatchMaterialsToSkeletalMesh()
        {
            if (TryGetSelectedExport(out var currentExport) && InterpreterExportLoader.CanMatchMaterialsToSkeletalMesh(currentExport))
            {
                InterpreterExportLoader.MatchMaterialsToSkeletalMesh(this, currentExport);
                Preview(true);
                return;
            }

            MessageBox.Show(this,
                "This action only works on SkeletalMeshComponent exports.",
                "Match MaterialInstanceConstants to SkeletalMesh",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private bool CanMatchMaterialsToSkeletalMesh()
        {
            return TryGetSelectedExport(out var currentExport) && InterpreterExportLoader.CanMatchMaterialsToSkeletalMesh(currentExport);
        }

        private static bool CanRestoreMaterialFromAssetDatabase(ExportEntry export)
        {
            return export is not null && (export.ClassName == "Material" || export.IsA("MaterialInstanceConstant"));
        }

        private static bool CanAddMissingTexturesToInstancesMap(ExportEntry export)
        {
            return export is { ClassName: "Level", InstancedFullPath: "TheWorld.PersistentLevel" };
        }

        private static bool CanStripLightmap(ExportEntry export)
        {
            return export is { ClassName: "StaticMeshComponent", IsDefaultObject: false };
        }

        private static bool CanStripShadowmap(ExportEntry export)
        {
            return export is { ClassName: "StaticMeshComponent", IsDefaultObject: false };
        }

        private bool CanViewInAssetViewer()
        {
            if (Pcc != null && Pcc.Game.IsLEGame() && TryGetSelectedExport(out var currentExport) && GameController.TryGetMEProcess(currentExport.Game, out _) && AssetViewerWindow.SupportsAsset(currentExport))
            {
                return true;
            }

            return false;
        }

        private void CreateMorph()
        {
            var dialog = new MorphCreatorDialog(InteractionOwner, Pcc, SelectedItem?.Entry as ExportEntry);
            if (dialog.ShowDialog() == true && dialog.CreatedMorph is { } morph)
                GoToEntry(morph.InstancedFullPath);
        }

        private void CreateTexture()
        {
            var tc = new TextureCreatorDialog(InteractionOwner, Pcc, SelectedItem?.Entry);

            tc.ShowDialog();

            if (tc.GeneratedExport != null)
            {
                GoToEntry(tc.GeneratedExport.InstancedFullPath);
            }

        }

        private void ApplyBulkPropEdits()
        {
            var d = new OpenFileDialog
            {
                Title = "Select properties file",
                Filter = "unrealscript file|*.uc",
                FileName = $"{Pcc.FileNameNoExtension}_Props.uc",
                CheckFileExists = true
            };
            if (DirectoryMemory.ShowDialog(d, InteractionOwner) is not true) return;
            var fileName = d.FileName;
            IMEPackage targetPcc = Pcc;
            SetBusy("Applying property edits");
            Task.Run(() =>
            {
                string src = File.ReadAllText(fileName);
                return UnrealScriptCompiler.CompileBulkPropertiesFile(src, targetPcc, new UnrealScriptOptionsPackage());

            }).ContinueWithOnUIThread(prevTask =>
            {
                EndBusy();
                if (!IsLoaded)
                {
                    return;
                }
                if (prevTask.IsFaulted)
                {
                    MessageBox.Show(this, $"Error applying property edits:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Error");
                    return;
                }
                if (prevTask.IsCanceled)
                {
                    return;
                }
                MessageLog log = prevTask.Result;
                if (log.HasErrors || log.HasLexErrors)
                {
                    new ListDialog(log.AllErrors.Select(msg => msg.ToString()), "Errors", "Errors occured while applying property edits!", this).Show();
                }
                else
                {
                    MessageBox.Show(this, "Property edits successfully applied!");
                }
            });
        }

        private void ExportAllProps()
        {
            if (Pcc is null)
            {
                return;
            }
            IMEPackage targetPcc = Pcc;
            string defaultFileName = $"{targetPcc.FileNameNoExtension}_Props.uc";
            SetBusy("Decompiling all properties");
            Task.Run(() =>
            {
                string src = UnrealScriptCompiler.DecompileBulkProps(targetPcc, out MessageLog log, new UnrealScriptOptionsPackage());
                if (src is null || log.HasErrors)
                {
                    return log;
                }
                return (object)src;
            }).ContinueWithOnUIThread(prevTask =>
            {
                EndBusy();
                if (!IsLoaded)
                {
                    return;
                }
                if (prevTask.IsFaulted)
                {
                    MessageBox.Show(this, $"Error decompiling properties:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Error");
                    return;
                }
                if (prevTask.IsCanceled)
                {
                    return;
                }
                switch (prevTask.Result)
                {
                    case string src:
                        {
                            var d = new SaveFileDialog
                            {
                                Title = "Save properties file",
                                Filter = "unrealscript file|*.uc",
                                FileName = defaultFileName
                            };
                            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
                            {
                                try
                                {
                                    File.WriteAllText(d.FileName, src);
                                }
                                catch (Exception ex)
                                {
                                    MessageBox.Show(this, $"Error saving properties file:\n{ex.Message}", "Error");
                                }
                            }
                            break;
                        }
                    case MessageLog log:
                        {
                            new ListDialog(log.AllErrors.Select(msg => msg.ToString()), "Errors", "Error(s) occured while decompiling properties", this).Show();
                            break;
                        }
                }
            });
        }

        private void CreateObjectReferencer()
        {
            if (Pcc.Flags.HasFlag(UnrealFlags.EPackageFlags.Map))
            {
                MessageBox.Show(@"Map packages do not use ObjectReferencer; to keep objects in memory, add root objects to ExtraReferencedObjects in TheWorld's binary.");
                return;
            }

            var objRef = Pcc.Exports.FirstOrDefault(x => x.ClassName == "ObjectReferencer" && !x.IsDefaultObject);
            if (objRef != null)
            {
                GoToEntry(objRef.InstancedFullPath);
                return;
            }

            // This part ported from Mass Effect 2 Randomizer
            using var cache = new PackageCache();
            var rop = new RelinkerOptionsPackage { Cache = cache };
            var referencer = new ExportEntry(Pcc, 0, Pcc.GetNextIndexedName("ObjectReferencer"), properties: [new ArrayProperty<ObjectProperty>("ReferencedObjects")])
            {
                Class = EntryImporter.EnsureClassIsInFile(Pcc, "ObjectReferencer", rop)
            };
            Pcc.AddExport(referencer);
            GoToEntry(referencer.InstancedFullPath);
        }

        private void DeleteEntry()
        {
            TrashEntryAndChildren();
        }

        private void CheckForScriptErrors()
        {
            if (Pcc is null)
            {
                return;
            }
            IMEPackage targetPcc = Pcc;
            BusyText = "Checking for Script errors...";
            IsBusy = true;
            Task.Run(() =>
            {
                var errors = new List<EntryStringPair>();

                var fileLib = new FileLib(targetPcc);
                using var packageCache = new PackageCache();
                UnrealScriptOptionsPackage usop = new UnrealScriptOptionsPackage { Cache = packageCache };
                if (fileLib.Initialize(usop))
                {
                    int total = targetPcc.ExportCount;
                    int lastReportedBucket = -1;
                    foreach (ExportEntry export in targetPcc.Exports)
                    {
                        int bucket = export.UIndex / 16;
                        if (bucket != lastReportedBucket)
                        {
                            lastReportedBucket = bucket;
                            BusyText = $"{export.UIndex}/{total}";
                        }
                        try
                        {
                            if (export.IsClass)
                            {
                                (_, string source) = UnrealScriptCompiler.DecompileExport(export, fileLib, usop);
                                var log = new MessageLog();

                                var (ast, _) = UnrealScriptCompiler.CompileOutlineAST(source, "Class", log, targetPcc.Game);
                                if (!log.HasErrors)
                                {
                                    UnrealScriptCompiler.CompileNewClassAST(targetPcc, (Class)ast, log, fileLib, out bool vfTableChanged, usop);
                                    if (vfTableChanged)
                                    {
                                        log.LogError("Virtual function table needs to be updated!");
                                    }
                                }
                                if (log.HasErrors)
                                {
                                    errors.Add(new EntryStringPair(export, $"#{export.UIndex,-9}\t{export.InstancedFullPath}:\n{string.Join('\n', log.AllErrors)}"));
                                }
                            }
                            else if (export.ClassName.CaseInsensitiveEquals("Function"))
                            {
                                var funcBin = export.GetBinaryData<UFunction>();
                                if (funcBin.SuperClass != 0 && (targetPcc.GetEntry(funcBin.SuperClass) is not IEntry super || super.ObjectName != export.ObjectName))
                                {
                                    errors.Add(new EntryStringPair(export, $"#{export.UIndex,-9}\t{export.InstancedFullPath}:\n SuperClass field in binary refers to an invalid entry!"));
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            errors.Add(new EntryStringPair(export, $"{export.UIndex,-9}\t{export.InstancedFullPath}: EXCEPTION while checking for errors\n{e.FlattenException()}"));
                        }
                    }
                }
                else
                {
                    errors.Add(new EntryStringPair($"FileLib failed to initialize! Errors: \n{string.Join('\n', fileLib.InitializationLog.AllErrors)}"));
                }
                return errors;
            }).ContinueWithOnUIThread(prevTask =>
            {
                IsBusy = false;
                if (!IsLoaded)
                {
                    return;
                }
                if (prevTask.IsFaulted)
                {
                    MessageBox.Show(this, $"Error checking for script errors:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Script errors");
                    return;
                }
                if (prevTask.IsCanceled)
                {
                    return;
                }
                if (prevTask.Result.IsEmpty())
                {
                    MessageBox.Show(this, "No Script Errors found!");
                }
                else
                {
                    new ListDialog(prevTask.Result, "Script errors", "", this)
                    {
                        DoubleClickEntryHandler = entryDoubleClick
                    }.Show();
                }
            });
        }

        private void CheckForInvalidProperties()
        {
            if (Pcc is null)
            {
                return;
            }
            IMEPackage targetPcc = Pcc;
            BusyText = "Checking for Property errors...";
            IsBusy = true;
            Task.Run(() =>
            {
                var errors = new List<EntryStringPair>();

                var fileLib = new FileLib(targetPcc);
                using var packageCache = new PackageCache();
                UnrealScriptOptionsPackage usop = new UnrealScriptOptionsPackage { Cache = packageCache };
                if (fileLib.Initialize(usop))
                {
                    var exports = targetPcc.Exports.Where(exp => !exp.IsScriptExport() && !exp.IsInDefaultsTree() && !exp.IsTrash()).ToList();
                    int sixteens = 0;
                    for (int i = 0; i < exports.Count; i++)
                    {
                        ExportEntry export = exports[i];
                        int t = i / 16;
                        if (t > sixteens)
                        {
                            sixteens = t;
                            BusyText = $"{i}/{exports.Count}";
                        }
                        try
                        {
                            (var node, string text) = UnrealScriptCompiler.DecompileExport(export, fileLib, usop);
                            if (node is null)
                            {
                                errors.Add(EntryStringPair.FormatMessage(export, ""));
                                continue;
                            }
                            (node, var log) = UnrealScriptCompiler.CompileDefaultProperties(export, text, fileLib, usop, true);
                            if (log.HasErrors || log.HasLexErrors)
                            {
                                errors.Add(EntryStringPair.FormatMessage(export, ""));
                            }
                        }
                        catch (Exception)
                        {
                            errors.Add(EntryStringPair.FormatMessage(export, ""));
                        }
                    }
                }
                else
                {
                    errors.Add(new EntryStringPair($"FileLib failed to initialize! Errors: \n{string.Join('\n', fileLib.InitializationLog.AllErrors)}"));
                }
                return errors;
            }).ContinueWithOnUIThread(prevTask =>
            {
                IsBusy = false;
                if (!IsLoaded)
                {
                    return;
                }
                if (prevTask.IsFaulted)
                {
                    MessageBox.Show(this, $"Error checking for property errors:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Property errors");
                    return;
                }
                if (prevTask.IsCanceled)
                {
                    return;
                }
                if (prevTask.Result.IsEmpty())
                {
                    MessageBox.Show(this, "No Property Errors found!");
                }
                else
                {
                    new ListDialog(prevTask.Result, "Property errors", "Check the Script Editor tab to see the exact error", this)
                    {
                        DoubleClickEntryHandler = entryDoubleClick
                    }.Show();
                }
            });
        }

        private void OpenOtherVersion()
        {
            var result = CrossGenHelpers.FetchOppositeGenPackage(Pcc, out var otherGen);
            if (result != null)
            {
                MessageBox.Show(result);
            }
            else
            {
                TryGetSelectedEntry(out var entry);
                PackageEditorWindow pe = new PackageEditorWindow();
                pe.LoadPackage(otherGen, goToEntry: entry?.InstancedFullPath);
                pe.Show();
            }
        }

        private void OpenHighestMountedLinkedFile()
        {
            if (Pcc is null || string.IsNullOrEmpty(Pcc.FilePath))
            {
                return;
            }

            if (MEDirectories.GetBioGamePath(Pcc.Game) is null)
            {
                MessageBox.Show($"No {Pcc.Game} installation detected!");
                return;
            }

            string currentFileName = Path.GetFileName(Pcc.FilePath);
            MELocalization currentLocalization = currentFileName.GetUnrealLocalization();

            string counterpartFilePath;
            string counterpartDescription;

            if (currentLocalization == MELocalization.None)
            {
                string locIntFileName = currentFileName.SetUnrealLocalization(Pcc.Game, MELocalization.INT, includeLOC: true);
                MELoadedFiles.TryGetHighestMountedFile(Pcc.Game, locIntFileName, out counterpartFilePath);
                counterpartDescription = "linked LOC_INT file";
            }
            else
            {
                string baseFileName = currentFileName.StripUnrealLocalization();
                MELoadedFiles.TryGetHighestMountedFile(Pcc.Game, baseFileName, out counterpartFilePath);
                counterpartDescription = "linked base file";
            }

            if (string.IsNullOrEmpty(counterpartFilePath))
            {
                MessageBox.Show($"No {counterpartDescription} was found for '{currentFileName}' in the {Pcc.Game} installation.");
                return;
            }

            if (string.Equals(Path.GetFullPath(counterpartFilePath), Path.GetFullPath(Pcc.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show($"This file is already the resolved {counterpartDescription} for '{currentFileName}'.");
                return;
            }

            TryGetSelectedEntry(out var entry);
            var pe = new PackageEditorWindow();
            pe.LoadFile(counterpartFilePath, goToEntry: entry?.InstancedFullPath);
            pe.Show();
        }

        private void OpenHighestMountedVersion()
        {
            if (Pcc is null || string.IsNullOrEmpty(Pcc.FilePath))
            {
                return;
            }

            if (MEDirectories.GetBioGamePath(Pcc.Game) is null)
            {
                MessageBox.Show($"No {Pcc.Game} installation detected!");
                return;
            }
            string fileName = Path.GetFileName(Pcc.FilePath);
            if (!MELoadedFiles.TryGetHighestMountedFile(Pcc.Game, fileName, out string filePath))
            {
                MessageBox.Show($"No file named '{fileName}' was found in the {Pcc.Game} installation.");
            }
            else if (string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(Pcc.FilePath), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show($"This is the highest mounted version of {fileName} in your {Pcc.Game} installation.");
            }
            else
            {
                TryGetSelectedEntry(out var entry);
                var pe = new PackageEditorWindow();
                pe.LoadFile(filePath, goToEntry: entry?.InstancedFullPath);
                pe.Show();
            }
        }

        // LECLData is only available on LE game files
        private bool CanEditLECLData() => Pcc != null && Pcc.Game.IsLEGame();

        private void EditLECLData()
        {
            new LECLDataEditorWindow(InteractionOwner, Pcc).ShowDialog();
        }

        private void CreatePackageExport()
        {
            var packName = PromptDialog.Prompt(this, "Enter a package name to create at the root.", "Enter package export name");
            if (string.IsNullOrWhiteSpace(packName))
                return;
            var package = ExportCreator.CreatePackageExport(Pcc, packName);
            GoToNumber(package.UIndex);
        }

        private ExportEntry ResolveLevelActorParent(ExportEntry explicitParent = null)
        {
            if (explicitParent is not null)
            {
                return explicitParent;
            }
            if (TryGetSelectedExport(out ExportEntry selectedExport) && selectedExport.ClassName == "Level")
            {
                return selectedExport;
            }
            if (Pcc?.FindExport("TheWorld.PersistentLevel") is ExportEntry { ClassName: "Level" } persistentLevel)
            {
                return persistentLevel;
            }
            if (Pcc?.Exports.FirstOrDefault(e => e.ClassName == "Level" && !e.IsDefaultObject) is { } firstLevel)
            {
                return firstLevel;
            }
            return TryGetSelectedExport(out ExportEntry fallbackExport) ? fallbackExport : null;
        }

        private void CreateEmitterWithChoice()
        {
            if (Pcc is null) return;
            var choice = Tools.VfxCreator.UI.CreateEmitterChoiceDialog.Prompt(this);
            if (choice == Tools.VfxCreator.UI.CreateEmitterWorkflowChoice.Cancel) return;

            if (choice == Tools.VfxCreator.UI.CreateEmitterWorkflowChoice.UseExistingVfx)
            {
                CreateActorInPackage("Emitter");
                return;
            }

            ExportEntry createdPsys = Tools.VfxCreator.UI.VfxCreatorWindow.OpenForAssignment(
                this, Pcc, commitButtonText: "Create ParticleSystem & Emitter");
            if (createdPsys is null) return;

            ExportEntry parent = ResolveLevelActorParent();
            bool addToLevelActors = parent?.ClassName == "Level";
            try
            {
                using var cache = new PackageCache();
                using var scope = PackageEditScope.Begin(Pcc);
                ExportEntry actor = ActorCreator.CreateEmitter(
                    Pcc,
                    parent,
                    particleSystem: createdPsys,
                    addToLevelActors: addToLevelActors,
                    componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "Emitter", componentProperty: "ParticleSystemComponent", cache: cache),
                    cache: cache);
                scope.Complete();
                GoToNumber(actor.UIndex);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"Created ParticleSystem {createdPsys.InstancedFullPath}, but failed to create Emitter actor:\n\n{ex.Message}",
                    "Create Emitter", MessageBoxButton.OK, MessageBoxImage.Warning);
                GoToNumber(createdPsys.UIndex);
            }
        }

        private void CreateParticleSystemWithVfxCreator()
        {
            if (Pcc is null) return;
            ExportEntry createdPsys = Tools.VfxCreator.UI.VfxCreatorWindow.OpenForAssignment(
                this, Pcc, commitButtonText: "Create in Package");
            if (createdPsys is not null)
            {
                GoToNumber(createdPsys.UIndex);
            }
        }

        private bool CreateActorInPackage(string className, ExportEntry explicitParent = null)
        {
            if (Pcc is null)
            {
                return false;
            }
            if (className == "SFXPointOfInterest" && !Pcc.Game.IsGame3())
            {
                return false;
            }
            if (className == "LensFlareSource" && !ActorCreator.IsSupportedLensFlareSource(Pcc.Game))
            {
                return false;
            }

            ExportEntry parent = ResolveLevelActorParent(explicitParent);
            bool addToLevelActors = parent?.ClassName == "Level";
            ExportEntry actor;
            try
            {
                using var cache = new PackageCache();
                using var scope = PackageEditScope.Begin(Pcc);
                actor = className switch
                {
                    "StaticMeshActor" => ActorCreator.CreateStaticMeshActor(
                        Pcc,
                        parent,
                        addToLevelActors: addToLevelActors,
                        componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "StaticMeshActor", componentProperty: "StaticMeshComponent", cache: cache),
                        cache: cache),
                    "InterpActor" => ActorCreator.CreateInterpActor(
                        Pcc,
                        parent,
                        addToLevelActors: addToLevelActors,
                        componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "InterpActor", componentProperty: "StaticMeshComponent", cache: cache),
                        cache: cache),
                    "Emitter" => ActorCreator.CreateEmitter(
                        Pcc,
                        parent,
                        addToLevelActors: addToLevelActors,
                        componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "Emitter", componentProperty: "ParticleSystemComponent", cache: cache),
                        cache: cache),
                    "DecalActor" => ActorCreator.CreateDecalActor(
                        Pcc,
                        parent,
                        addToLevelActors: addToLevelActors,
                        componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "DecalActor", componentProperty: "Decal", cache: cache),
                        cache: cache),
                    "LensFlareSource" => ActorCreator.CreateLensFlareSource(
                        Pcc,
                        parent,
                        addToLevelActors: addToLevelActors,
                        componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "LensFlareSource", componentProperty: "LensFlareComp", cache: cache),
                        cache: cache),
                    "SFXPointOfInterest" => ActorCreator.CreatePointOfInterest(
                        Pcc,
                        parent,
                        addToLevelActors: addToLevelActors,
                        moduleArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, "SFXPointOfInterest", subobjectName: "tempSelectionModule", cache: cache),
                        cache: cache),
                    _ when ActorCreator.IsSupportedLightActorClass(className) => ActorCreator.CreateLightActor(
                        Pcc,
                        className,
                        parent,
                        addToLevelActors: addToLevelActors,
                        componentArchetype: Tools.LevelEditor.ActorCreation.TryResolveActorSubobjectArchetype(Pcc, className, componentProperty: "LightComponent", cache: cache),
                        cache: cache),
                    _ => throw new ArgumentException($"Unsupported actor class '{className}'.", nameof(className))
                };
                scope.Complete();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"Failed to create {className}:\n\n{ex.Message}", $"Create {className}",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            GoToNumber(actor.UIndex);
            return true;
        }

        private bool CreateBlankCollectionActor(string className, ExportEntry explicitParent = null)
        {
            if (Pcc is null)
            {
                return false;
            }

            ExportEntry parent = ResolveLevelActorParent(explicitParent);
            ExportEntry collection;
            try
            {
                using var cache = new PackageCache();
                using var scope = PackageEditScope.Begin(Pcc);
                collection = StaticCollectionActor.CreateBlankCollectionActor(Pcc, className, parent, addToLevelActors: parent?.ClassName == "Level", cache: cache);
                scope.Complete();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"Failed to create {className}:\n\n{ex.Message}", $"Create {className}",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            GoToNumber(collection.UIndex);
            return true;
        }

        private void AddBlankStaticMeshCollectionActor_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry level = ResolveContextOrSelectedExport(sender);
            CreateBlankCollectionActor(nameof(StaticMeshCollectionActor), level is { ClassName: "Level" } ? level : null);
        }

        private void AddBlankStaticLightCollectionActor_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry level = ResolveContextOrSelectedExport(sender);
            CreateBlankCollectionActor(nameof(StaticLightCollectionActor), level is { ClassName: "Level" } ? level : null);
        }

        private void AddStaticMeshComponentToCollection_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry collection = ResolveContextOrSelectedExport(sender);
            AddStaticMeshComponentToCollection(collection);
        }

        private bool AddStaticMeshComponentToCollection(ExportEntry collection)
        {
            if (Pcc is null || collection is not { ClassName: nameof(StaticMeshCollectionActor), IsDefaultObject: false })
            {
                return false;
            }

            ExportEntry component;
            try
            {
                using var cache = new PackageCache();
                using var scope = PackageEditScope.Begin(Pcc);
                IEntry archetype = Tools.LevelEditor.ActorCreation.TryResolveCollectionComponentArchetype(Pcc, "StaticMeshComponent", cache);
                component = StaticCollectionActor.CreateStaticMeshComponentInCollection(collection, archetype: archetype, cache: cache);
                scope.Complete();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"Failed to create StaticMeshComponent:\n\n{ex.Message}", "Add StaticMeshComponent",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            GoToNumber(component.UIndex);
            return true;
        }

        private bool AddLightComponentToCollection(ExportEntry collection, string lightComponentClassName)
        {
            if (Pcc is null || collection is not { ClassName: nameof(StaticLightCollectionActor), IsDefaultObject: false })
            {
                return false;
            }

            ExportEntry component;
            try
            {
                using var cache = new PackageCache();
                using var scope = PackageEditScope.Begin(Pcc);
                IEntry archetype = Tools.LevelEditor.ActorCreation.TryResolveCollectionComponentArchetype(Pcc, lightComponentClassName, cache);
                component = StaticCollectionActor.CreateLightComponentInCollection(collection, lightComponentClassName, archetype: archetype, cache: cache);
                scope.Complete();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"Failed to create {lightComponentClassName}:\n\n{ex.Message}", $"Add {lightComponentClassName}",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            GoToNumber(component.UIndex);
            return true;
        }

        private ExportEntry ResolveContextOrSelectedExport(object sender)
        {
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuExport(contextMenu, out var contextExport))
            {
                return contextExport;
            }
            TryGetSelectedExport(out ExportEntry selectedExport);
            return selectedExport;
        }

        private void CreateObjectRedirector()
        {
#if DEBUG
            if (TryGetSelectedExport(out var exp))
            {
                var objRe = ExportCreator.CreateExport(exp.FileRef, exp.ObjectName, "ObjectRedirector", indexed: false);
                var objReBin = ObjectRedirector.Create();
                objReBin.DestinationObject = exp.UIndex;
                objRe.WriteBinary(objReBin);
                GoToEntry(objRe.InstancedFullPath);
            }
#endif
        }

        private void CreateClass()
        {
            IEntry parent = null;
            string fileName = Path.GetFileName(Pcc.FilePath);
            if (fileName.CaseInsensitiveEquals("Startup_INT.pcc") || !FileLib.PackagesWithTopLevelClasses(Pcc.Game).Contains(fileName, StringComparer.OrdinalIgnoreCase))
            {
                //not a base file, so classes must be within a package.

                var existingPackages = new List<ExportEntry>();
                foreach (TreeNode<IEntry, int> root in Pcc.Tree.Roots)
                {
                    if (root.Data is ExportEntry exp && exp.ClassName.CaseInsensitiveEquals("Package"))
                    {
                        existingPackages.Add(exp);
                    }
                }

                if (existingPackages.Count is 0)
                {
                    MessageBox.Show(this, "Classes must be child of a Package export. Add one to the file first.");
                    return;
                }

                IEntry defaultParent = null;
                if (TryGetSelectedExport(out var currentExport) && (currentExport.Parent is null && currentExport.ClassName == "Package" || currentExport.Parent is { ClassName: "Package" }))
                {
                    // This will match both cases given the if statement.
                    defaultParent = currentExport.Parent ?? currentExport;
                }
                else
                {
                    defaultParent = Pcc.Exports.FirstOrDefault(exp => exp.IsClass)?.Parent;
                }

                parent = EntrySelector.GetEntry<ExportEntry>(this, Pcc, "Pick a Package export your class should be a child of.",
                    exp => existingPackages.Contains(exp), defaultParent);
                if (parent is null)
                {
                    return;
                }
            }
            var className = PromptDialog.Prompt(this, "Enter the name of your class:", "Class Name", "MyClass", true);
            if (string.IsNullOrWhiteSpace(className))
            {
                return;
            }
            string fullPath = parent is null ? className : $"{parent.InstancedFullPath}.{className}";
            if (Pcc.FindEntry(fullPath) is not null)
            {
                MessageBox.Show(this, $"'{fullPath}' already exists in this file!", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            UnrealScriptOptionsPackage usop = new UnrealScriptOptionsPackage();
            var fileLib = new FileLib(Pcc);
            if (!fileLib.Initialize(usop))
            {
                var dlg = new ListDialog(fileLib.InitializationLog.AllErrors.Select(msg => msg.ToString()), "Script Error", "Could not build script database for this file!", this);
                dlg.Show();
                return;
            }
            (_, MessageLog log) = UnrealScriptCompiler.CompileClass(Pcc, $"class {className};", fileLib, usop, parent: parent);
            if (log.HasErrors)
            {
                var dlg = new ListDialog(log.AllErrors.Select(msg => msg.ToString()), "Script Error", "Could not create class!", this);
                dlg.Show();
                return;
            }
            CurrentView = CurrentViewMode.Tree;
            GoToNumber(Pcc.FindEntry(fullPath)?.UIndex ?? 0);
        }

        private void CalculateExportMD5()
        {
            if (TryGetSelectedExport(out var ee))
            {
                var hash = MD5.HashData(ee.Data);
                StringBuilder result = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    result.Append(hash[i].ToString("x2"));
                try
                {
                    Clipboard.SetText(result.ToString());
                }
                catch
                {
                    // Ignore transient clipboard lock errors.
                }
            }
        }

        private void ResolveImportsTreeView()
        {
            if (AllTreeViewNodesX.Count > 0 && Pcc is { } targetPcc)
            {
                var treeNodes = AllTreeViewNodesX[0].FlattenTree()
                    .Where(x => x.Entry is ImportEntry)
                    .Select(x => (Node: x, Import: (ImportEntry)x.Entry, Game: x.Game))
                    .ToList();
                BusyText = "Resolving imports";
                IsBusy = true;

                Task.Run(() =>
                {
                    var unresolvableImports = new List<EntryStringPair>();
                    var resolvedSubtexts = new List<(TreeViewEntry Node, string SubText)>();

                    using var cache = new PackageCache();
                    foreach (var (impTV, imp, game) in treeNodes)
                    {
                        if (imp.IsAKnownNativeClass())
                        {
                            string fullPath = imp.InstancedFullPath;
                            int dotIndex = fullPath.IndexOf('.');
                            string rootName = dotIndex > 0 ? fullPath[..dotIndex] : fullPath;
                            resolvedSubtexts.Add((impTV, $"{rootName}.{(game == MEGame.ME1 ? "u" : "pcc")} (Native)"));
                        }
                        else
                        {
                            var resolvedExp = EntryImporter.ResolveImport(imp, cache);
                            if (resolvedExp == null)
                            {
                                unresolvableImports.Add(new EntryStringPair(imp, $"Unresolvable import: {imp.InstancedFullPath}"));
                            }
                            else if (resolvedExp.FileRef.FilePath != null)
                            {
                                var fname = Path.GetFileName(resolvedExp.FileRef.FilePath);
                                resolvedSubtexts.Add((impTV, fname));
                            }
                        }
                    }

                    return (unresolvableImports, resolvedSubtexts);
                }).ContinueWithOnUIThread(task =>
                {
                    IsBusy = false;
                    if (!IsLoaded)
                    {
                        return;
                    }
                    if (task.IsFaulted)
                    {
                        MessageBox.Show(this, $"Error resolving imports:\n{task.Exception?.Flatten().InnerException?.Message}", "Resolve imports");
                        return;
                    }
                    if (task.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                    {
                        return;
                    }

                    var (unresolvableImports, resolvedSubtexts) = task.Result;
                    foreach (var (node, subText) in resolvedSubtexts)
                    {
                        if (node.Entry is not null)
                        {
                            node.SubText = subText;
                        }
                    }

                    if (unresolvableImports.Count == 0)
                    {
                        MessageBox.Show(this, "All imports resolved using Legendary Explorer's import resolution algorithm. This does not match how it works in the game and may not be accurate.");
                    }
                    else
                    {
                        ListDialog ld = new ListDialog(unresolvableImports, "Found unresolved imports",
                            "The following imports failed to resolve. This may be due to improperly named files (an issue in LEX, not in the game), or they may be incorrectly named.",
                            this) { DoubleClickEntryHandler = GetEntryDoubleClickAction() };
                        ld.Show();
                    }
                });
            }
        }

        private static void DisposeCandidateStreams(SharedPackageTools.UnmoddedCandidatesLookup candidates)
        {
            if (candidates?.SFARPackageStreams is null)
            {
                return;
            }

            foreach (Stream stream in candidates.SFARPackageStreams.Values)
            {
                stream?.Dispose();
            }
            candidates.SFARPackageStreams.Clear();
        }

        private void RestoreExportData()
        {
            RestoreExportData(restoreWholeTree: false);
        }

        private void RestoreExportDataForWholeTree()
        {
            RestoreExportData(restoreWholeTree: true);
        }

        private void RestoreExportData(bool restoreWholeTree)
        {
            if (!TryGetSelectedExport(out var selectedExport))
            {
                return;
            }

            IMEPackage targetPcc = Pcc;
            var exportsToRestore = restoreWholeTree
                ? selectedExport.GetAllDescendants().OfType<ExportEntry>().Prepend(selectedExport).ToList()
                : [selectedExport];

            if (!targetPcc.Game.IsLEGame() && !targetPcc.Game.IsOTGame())
            {
                MessageBox.Show(this, "Not a supported file for restoring export data. Only LE/OT files are supported.");
                return;
            }

            BusyText = "Finding unmodded candidates...";
            IsBusy = true;
            Task.Run(() => SharedPackageTools.GetUnmoddedCandidatesForPackage(this)).ContinueWithOnUIThread(foundCandidates =>
            {
                IsBusy = false;
                if (foundCandidates.IsFaulted)
                {
                    if (IsLoaded)
                    {
                        MessageBox.Show(this, $"Error finding unmodded candidates:\n{foundCandidates.Exception?.Flatten().InnerException?.Message}", "Restore export data");
                    }
                    return;
                }
                if (foundCandidates.IsCanceled)
                {
                    return;
                }

                var candidates = foundCandidates.Result;
                try
                {
                    if (!IsLoaded || !ReferenceEquals(Pcc, targetPcc))
                    {
                        return;
                    }

                    if (!candidates.Any())
                    {
                        MessageBox.Show(this, "Cannot find any candidates for this file!");
                        return;
                    }

                    var choices = candidates.DiskFiles.ToList(); //make new list
                    choices.AddRange(candidates.SFARPackageStreams.Select(x => x.Key));

                    var choice = SharedPackageTools.SelectUnmodifiedComparisonCandidate(this, choices);
                    if (string.IsNullOrEmpty(choice))
                    {
                        return;
                    }

                    using var restorePackage = OpenRestoreCandidatePackage(candidates, choice);
                    if (restorePackage == null)
                    {
                        MessageBox.Show(this, "Could not open the selected unmodded package.");
                        return;
                    }

                    int restoredCount = 0;
                    int skippedCount = 0;
                    foreach (var exportToRestore in exportsToRestore)
                    {
                        if (!restorePackage.IsUExport(exportToRestore.UIndex))
                        {
                            skippedCount++;
                            continue;
                        }

                        var sourceExport = restorePackage.GetUExport(exportToRestore.UIndex);
                        if (!string.Equals(sourceExport.ClassName, exportToRestore.ClassName, StringComparison.Ordinal))
                        {
                            skippedCount++;
                            continue;
                        }

                        exportToRestore.Data = sourceExport.Data;
                        restoredCount++;
                    }

                    Preview(true);
                    MessageBox.Show(this,
                        restoreWholeTree
                            ? $"Restored export data for {restoredCount} export(s). Skipped {skippedCount}."
                            : restoredCount == 1
                                ? "Restored export data."
                                : $"No export data was restored. Skipped {skippedCount}.");
                }
                finally
                {
                    DisposeCandidateStreams(candidates);
                }
            });
        }

        private IMEPackage OpenRestoreCandidatePackage(SharedPackageTools.UnmoddedCandidatesLookup candidates, string choice)
        {
            if (candidates.DiskFiles.Contains(choice))
            {
                return MEPackageHandler.OpenMEPackage(choice, forceLoadFromDisk: true);
            }

            if (candidates.SFARPackageStreams.TryGetValue(choice, out Stream packageStream))
            {
                if (packageStream.CanSeek)
                {
                    packageStream.Position = 0;
                }

                return MEPackageHandler.OpenMEPackageFromStream(packageStream, Pcc.FilePath);
            }

            return null;
        }

        private void ExtractEntryToNewPackage()
        {
            if (TryGetSelectedExport(out ExportEntry exp))
            {
                SharedPackageTools.ExtractEntryToNewPackage(exp, x => IsBusy = x, x => BusyText = x, GetEntryDoubleClickAction(), this);
            }
        }

        private void FindAllInstancesOfClass()
        {
            if (Pcc is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedClassSearch)
                && !TrySelectClassSearch("Select a class to list all instances of."))
            {
                return;
            }

            string selectedClass = SelectedClassSearch;
            var foundExports = Pcc.Exports.Where(x => x.ClassName == selectedClass).ToList();
            // Have to make new EntryStringPair as Entry can be casted into String
            ListDialog ld = new ListDialog(foundExports.Select(x => new EntryStringPair(x, x.InstancedFullPath)),
                $"Instances of {selectedClass}", $"These are all the exports in this package file that have a class of type {selectedClass}.", this)
            {
                DoubleClickEntryHandler = entryDoubleClick
            };
            ld.Show();
        }

        private void SetIndicesInTreeToZero()
        {
            if (TreeEntryIsSelected() &&
                SelectedItem is { Entry: not null } selected &&
                MessageBoxResult.Yes ==
                MessageBox.Show(
                    "Are you sure you want to do this? Removing the Indexes from objects can break things if you don't know what you're doing.",
                    "", MessageBoxButton.YesNo, MessageBoxImage.Warning))
            {
                IEnumerable<IEntry> itemsTosetIndexTo0 = selected.FlattenTree()
                    .Select(tvEntry => tvEntry.Entry)
                    .Where(entry => entry is not null);

                foreach (IEntry entry in itemsTosetIndexTo0)
                {
                    entry.indexValue = 0;
                }
            }
        }

        private void OpenImportDefinition()
        {
            if (TryGetSelectedEntry(out IEntry entry) && entry is ImportEntry curImport)
            {
                OpenImportDefinition(curImport);
            }
        }

        private void ResolveRowImport_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ImportEntry import } }
                && ReferenceEquals(import.FileRef, Pcc))
            {
                OpenImportDefinition(import);
            }
        }

        private void OpenImportDefinition(ImportEntry curImport)
        {
            BusyText = "Attempting to find source of import...";
            IsBusy = true;
            Task.Run(() =>
            {
                using var cache = new PackageCache();
                ExportEntry res = EntryImporter.ResolveImport(curImport, cache);
                return res is null ? ((string FilePath, int UIndex)?)null : (res.FileRef.FilePath, res.UIndex);
            }).ContinueWithOnUIThread(prevTask =>
            {
                IsBusy = false;
                if (prevTask.IsFaulted)
                {
                    if (IsLoaded)
                    {
                        MessageBox.Show(this, $"Error resolving import:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Resolve import");
                    }
                    return;
                }
                if (prevTask.IsCanceled)
                {
                    return;
                }
                if (prevTask.Result is { FilePath: not null } res)
                {
                    var pwpf = new PackageEditorWindow();
                    pwpf.Show();
                    pwpf.LoadFile(res.FilePath, res.UIndex);
                    pwpf.RestoreAndBringToFront();
                }
                else
                {
                    MessageBox.Show(
                        "Could not find the export that this import references.\nHas the link or name (including parents) of this import been changed?\nDo the filenames match the BioWare naming scheme if it's a BioX file?");
                }
            });
        }

        public void LoadEntry(IEntry entry)
        {
            LoadFile(entry.FileRef.FilePath, entry.UIndex);
        }

        internal void SetEmbeddedTreeScope(IReadOnlyList<TreeViewEntry> rootNodes,
            int? preferredSelectedUIndex = null)
        {
            rootNodes ??= [];
            CurrentView = CurrentViewMode.Tree;
            PackageEditorWorkspace.RowDefinitions[0].Height = new GridLength(0);
            LeftSide_ListView.Visibility = Visibility.Collapsed;
            LeftSide_TreeView.Visibility = Visibility.Visible;
            LeftSide_TreeView.ItemsSource = rootNodes;

            TreeViewEntry selectedNode = preferredSelectedUIndex.HasValue
                ? rootNodes.SelectMany(root => root.FlattenTree())
                    .FirstOrDefault(node => node.UIndex == preferredSelectedUIndex.Value)
                : null;
            selectedNode ??= rootNodes.FirstOrDefault();
            if (selectedNode is null)
            {
                ClearTreeMultiSelection();
                _treeSelectionAnchor = null;
                if (_selectedItem is not null)
                {
                    _selectedItem.IsSelected = false;
                    _selectedItem = null;
                    OnPropertyChanged(nameof(SelectedItem));
                }
                if (PackageEditorWorkspace.IsLoaded)
                {
                    ClearPreviewPane();
                }
                else
                {
                    EditorTabs.IsEnabled = false;
                    Metadata_Tab.Visibility = Visibility.Collapsed;
                    Intro_Tab.Visibility = Visibility.Visible;
                    Intro_Tab.IsSelected = true;
                }
                return;
            }

            foreach (TreeViewEntry root in rootNodes)
            {
                root.IsExpanded = true;
            }
            if (!ReferenceEquals(_selectedItem, selectedNode))
            {
                if (_selectedItem is not null)
                {
                    _selectedItem.IsSelected = false;
                }
                selectedNode.IsProgramaticallySelecting = true;
                SelectedItem = selectedNode;
            }
            selectedNode.IsSelected = true;
        }

        private void NavigateToEntry(object obj)
        {
            IEntry e = (IEntry)obj;
            bool restorePreview = CurrentView == CurrentViewMode.Names && ReferenceEquals(SelectedItem?.Entry, e);
            if (CurrentView == CurrentViewMode.Names)
            {
                CurrentView = CurrentViewMode.Tree;
            }
            if (!GoToNumber(e.UIndex))
            {
                return;
            }
            if (restorePreview)
            {
                Preview();
            }
        }

        private bool CanNavigateToEntry(object o) => o is IEntry entry && entry.FileRef == Pcc;

        private void OpenEntryInNewWindow(object obj)
        {
            if (!CanNavigateToEntry(obj) || obj is not IEntry entry)
            {
                return;
            }

            var editor = new PackageEditorWindow(enableRecents: _enableRecents);
            editor.Show();
            editor.LoadPackage(entry.FileRef, entry.UIndex);
            editor.RestoreAndBringToFront();
        }

        private void GoToArchetype()
        {
            if (TryGetSelectedExport(out ExportEntry export) && export.HasArchetype)
            {
                GoToNumber(export.Archetype.UIndex);
            }
        }

        private bool CanGoToArchetype()
        {
            return TryGetSelectedExport(out ExportEntry exp) && exp.HasArchetype;
        }

        private void GoToRowArchetype_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry { Archetype: { } archetype } } })
            {
                GoToNumber(archetype.UIndex);
            }

            e.Handled = true;
        }

        private void OpenExportIn(object obj)
        {
            if (obj is string toolName && TryGetSelectedExport(out ExportEntry exp))
            {
                // When this workspace is embedded in another window, this command is normally invoked from a
                // ContextMenu popup. Let the popup close and release mouse capture before creating the new tool;
                // otherwise its window can be placed behind the host preview while the popup blocks input.
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,
                    new Action(() => OpenExportInAfterMenuClosed(toolName, exp)));
            }
        }

        private void OpenExportInAfterMenuClosed(string toolName, ExportEntry exp)
        {
            if (exp is null || !ReferenceEquals(exp.FileRef, Pcc))
            {
                return;
            }

            switch (toolName)
            {
                case PackageEditorOpenInTools.AnimationImporterTool:
                    if (exp.ClassName == "AnimSequence")
                    {
                        ShowAndActivateTool(new AnimationImporterExporter.AnimationImporterExporterWindow(exp));
                    }
                    break;
                case PackageEditorOpenInTools.SequenceEditorTool:
                    if (PackageEditorOpenInTools.TryGetSequenceEditorTargetExport(exp, out var sequenceTarget))
                    {
                        ShowAndActivateTool(new Sequence_Editor.SequenceEditorWPF(sequenceTarget));
                    }
                    break;
                case PackageEditorOpenInTools.InterpViewerTool:
                    if (Timeline.CanParseStatic(exp))
                    {
                        var p = new InterpEditor.InterpEditorWindow();
                        ShowAndActivateTool(p);
                        p.LoadPackage(exp.FileRef);
                        if (exp.ClassName == "InterpData")
                        {
                            p.SelectedInterpData = exp;
                        }
                    }
                    break;
                case PackageEditorOpenInTools.SoundplorerTool:
                    if (Soundpanel.CanParseStatic(exp))
                    {
                        ShowAndActivateTool(new Soundplorer.SoundplorerWPF(exp));
                    }
                    break;
                case PackageEditorOpenInTools.FaceFXEditorTool:
                    if (exp.ClassName == "FaceFXAnimSet")
                    {
                        ShowAndActivateTool(new FaceFXEditor.FaceFXEditorWindow(exp));
                    }
                    break;
                case PackageEditorOpenInTools.DialogueEditorTool:
                    if (exp.ClassName == "BioConversation")
                    {
                        ShowAndActivateTool(new DialogueEditorWindow(exp));
                    }
                    break;
                case PackageEditorOpenInTools.PathfindingEditorTool:
                    if (PathfindingEditor.PathfindingEditorWindow.CanParseStatic(exp))
                    {
                        ShowAndActivateTool(new PathfindingEditor.PathfindingEditorWindow(exp));
                    }
                    break;
                case PackageEditorOpenInTools.MeshplorerTool:
                    if (MeshRenderer.CanParseStatic(exp))
                    {
                        ShowAndActivateTool(new Meshplorer.MeshplorerWindow(exp));
                    }
                    break;
                case PackageEditorOpenInTools.PlotEditorTool:
                    PlotEditorWindow.OpenExportInPlotEditor(exp);
                    break;
                case PackageEditorOpenInTools.WwiseEditorTool:
                    if (PackageEditorOpenInTools.TryGetWwiseEditorTargetExport(exp, out _))
                    {
                        ShowAndActivateTool(new WwiseEditor.WwiseEditorWindow(exp));
                    }
                    break;
                case PackageEditorOpenInTools.LevelEditorTool:
                    ShowAndActivateTool(new LevelEditor.LevelEditor(exp));
                    break;
                case PackageEditorOpenInTools.MaterialEditorTool:
                    if (MaterialEditor.MaterialGraphDocument.Supports(exp))
                    {
                        MaterialEditor.MaterialEditorWindow.Open(exp);
                    }
                    break;
                case PackageEditorOpenInTools.VfxCreatorTool:
                    if (ParticleSystemExportLoader.ResolveParticleSystemEntry(exp) is ExportEntry psysTarget)
                    {
                        ShowAndActivateTool(Tools.VfxCreator.UI.VfxCreatorWindow.OpenStandalone(Pcc, psysTarget, this, emitter: exp == psysTarget ? null : exp));
                    }
                    break;
                case PackageEditorOpenInTools.SFXGalaxyEditorTool:
                    if (PackageEditorOpenInTools.TryGetSFXGalaxyEditorTargetExport(exp, out var galaxyMapTarget))
                    {
                        ShowAndActivateTool(new LegendaryExplorer.Tools.SFXGalaxyEditor.SFXGalaxyEditorWindow(galaxyMapTarget));
                    }
                    break;
                case PackageEditorOpenInTools.GestureImporterTool:
                    OpenGestureImporter(exp);
                    break;
            }
        }

        private void OpenRowInTool_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not FrameworkElement { DataContext: ExportOpenInToolAction action } button)
            {
                return;
            }

            TreeViewEntry node = null;
            for (DependencyObject ancestor = button; ancestor != null; ancestor = VisualTreeHelper.GetParent(ancestor))
            {
                if (ancestor is TreeViewEntryContainer { DataContext: TreeViewEntry entryNode })
                {
                    node = entryNode;
                    break;
                }
            }

            if (node?.Entry is not ExportEntry export
                || !ReferenceEquals(export.FileRef, Pcc)
                || !PackageEditorOpenInTools.CanOpenExportIn(export, action.ToolName))
            {
                return;
            }

            OpenExportInAfterMenuClosed(action.ToolName, export);
        }

        private static void ShowAndActivateTool(Window toolWindow)
        {
            toolWindow.Show();
            toolWindow.Activate();
        }

        private bool CanAddInterpGroup(object obj)
        {
            if (!TryGetSelectedExport(out ExportEntry exp) || exp.ClassName != "InterpData")
            {
                return false;
            }

            if (obj is not "Director")
            {
                return true;
            }

            var interpGroups = exp.GetProperty<ArrayProperty<ObjectProperty>>("InterpGroups");
            return interpGroups?.All(groupRef => !Pcc.TryGetUExport(groupRef.Value, out ExportEntry group)
                                                 || group.ClassName is not "InterpGroupDirector" and not "InterpDirector") ?? true;
        }

        private bool CanAddInterpTrack() => TryGetSelectedExport(out ExportEntry exp) && exp.IsA("InterpGroup");

        private bool CanBulkEditInterpGroups() => TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "InterpData";

        private bool CanShiftInterpTrackMove() => TryGetSelectedExport(out ExportEntry exp)
                                                  && PackageEditorExperimentsM.CanShiftInterpTrackMove(exp);

        private bool CanGenerateCameraPresets() => TryGetSelectedExport(out ExportEntry exp)
                                                   && exp.ClassName is "InterpTrackMove" or "InterpTrackDirector";

        private bool CanOpenGestureImporter() => TryGetSelectedExport(out ExportEntry exp) && PackageEditorOpenInTools.CanOpenGestureImporter(exp);

        private bool CanAddGestureTrackFavorite() => TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "BioEvtSysTrackGesture";

        private bool CanShiftSelectedLevelActors() => TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "Level";

        private void OpenGestureImporter()
        {
            if (TryGetSelectedExport(out ExportEntry exp))
            {
                OpenGestureImporter(exp);
            }
        }

        private void OpenGestureImporter(ExportEntry exp)
        {
            if (PackageEditorOpenInTools.CanOpenGestureImporter(exp))
            {
                var dialog = new Dialogs.GestureAnimationImporterDialog(exp, InteractionOwner);
                dialog.ShowDialog();
            }
        }

        private Window InteractionOwner => Window.GetWindow(PackageEditorWorkspace) ?? Owner ?? this;

        private void AddGestureTrackFavorite()
        {
            if (TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "BioEvtSysTrackGesture")
            {
                Dialogs.GestureAnimationImporterDialog.AddGestureTrackFavorite(exp, this);
            }
        }

        private void ShiftSelectedInterpTrackMove()
        {
            if (TryGetSelectedExport(out ExportEntry exp))
            {
                PackageEditorExperimentsM.PromptAndShiftInterpTrackMove(exp, InteractionOwner);
            }
        }

        private void GenerateCameraPresets()
        {
            if (!TryGetSelectedExport(out ExportEntry exp))
            {
                return;
            }

            switch (exp.ClassName)
            {
                case "InterpTrackMove":
                    CameraPresetDialog.GenerateForTrack(this, exp);
                    break;
                case "InterpTrackDirector":
                    CameraPresetDialog.GenerateForDirector(this, exp);
                    break;
            }
        }

        private void ShiftInterpTrackMovesInSelectedPackage()
        {
            if (TryGetSelectedExport(out ExportEntry packageExp) && packageExp.ClassName == "Package")
            {
                var dialog = new ShiftInterpTrackDialog { Owner = InteractionOwner };
                if (dialog.ShowDialog() == true)
                {
                    var interpTrackMoves = Pcc.Exports.Where(x =>
                        x.ClassName == "InterpTrackMove" && x.IsDescendantOf(packageExp));

                    foreach (var trackMove in interpTrackMoves)
                    {
                        if (!dialog.Parameters.IncludeAnchorObjectMoves)
                        {
                            var moveFrame = trackMove.GetProperty<EnumProperty>("MoveFrame");
                            if (moveFrame != null && moveFrame.Value == "IMF_AnchorObject")
                                continue;
                        }

                        PackageEditorExperimentsM.ShiftInterpTrackMove(trackMove, dialog.Parameters);
                    }
                }
            }
        }

        private void ShiftSelectedLevelActors()
        {
            if (TryGetSelectedExport(out ExportEntry levelExp) && levelExp.ClassName == "Level")
            {
                var dialog = new ShiftInterpTrackDialog(false, false, "Shift Level Actors")
                {
                    Owner = InteractionOwner
                };
                if (dialog.ShowDialog() == true)
                {
                    PackageEditorExperimentsM.ShiftLevelActors(levelExp, dialog.Parameters);
                }
            }
        }

        private void ShiftInterpTrackMovesInSelectedInterpData()
        {
            if (TryGetSelectedExport(out ExportEntry interpDataExp) && interpDataExp.ClassName == "InterpData")
            {
                var dialog = new ShiftInterpTrackDialog { Owner = InteractionOwner };
                if (dialog.ShowDialog() == true)
                {
                    var interpTrackMoves = Pcc.Exports.Where(x =>
                        x.ClassName == "InterpTrackMove" && x.IsDescendantOf(interpDataExp));

                    foreach (var trackMove in interpTrackMoves)
                    {
                        if (!dialog.Parameters.IncludeAnchorObjectMoves)
                        {
                            var moveFrame = trackMove.GetProperty<EnumProperty>("MoveFrame");
                            if (moveFrame != null && moveFrame.Value == "IMF_AnchorObject")
                                continue;
                        }

                        PackageEditorExperimentsM.ShiftInterpTrackMove(trackMove, dialog.Parameters);
                    }
                }
            }
        }

        private void BulkEditInterpGroups()
        {
            if (TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "InterpData")
            {
                var dialog = new BulkInterpEditorDialog(InteractionOwner, exp);
                dialog.ShowDialog();
            }
        }

        private void AdjustSelectedInterpTimeOffsets()
        {
            if (!TryGetSelectedExport(out ExportEntry exp))
            {
                return;
            }

            if (exp.ClassName == "InterpData")
            {
                AdjustInterpTimeOffsets(timeOffset => Tools.InterpEditor.InterpTrack.ShiftTimePropertiesUnderExport(exp, timeOffset), "Adjust InterpData Time Offsets");
                return;
            }

            if (exp.IsA("InterpGroup"))
            {
                AdjustInterpTimeOffsets(timeOffset => Tools.InterpEditor.InterpTrack.ShiftTimePropertiesUnderExport(exp, timeOffset), "Adjust InterpGroup Time Offsets");
                return;
            }

            if (Tools.InterpEditor.InterpTrack.IsTimeShiftableTrack(exp))
            {
                AdjustInterpTimeOffsets(timeOffset => Tools.InterpEditor.InterpTrack.ShiftTimeProperties(exp, timeOffset), "Adjust InterpTrack Time Offsets");
            }
        }

        private void AdjustInterpTimeOffsets(Func<float, int> shiftAction, string title)
        {
            var dialog = new ShiftInterpTrackDialog(includeTimeOffset: true, includeAnchorObjectMoves: false, title, includeSpatialOffsets: false)
            {
                Owner = InteractionOwner
            };

            if (dialog.ShowDialog() == true)
            {
                shiftAction(dialog.Parameters.TimeOffset);
                Preview();
            }
        }

        private void AddInterpTrack()
        {
            if (TryGetSelectedExport(out ExportEntry exp) && exp.IsA("InterpGroup"))
            {
                AddInterpTrackTo(exp);
            }
        }

        private void AddInterpTrackTo(ExportEntry group)
        {
            if (ClassPickerDlg.GetClass(this, MatineeHelper.GetInterpTracks(group.Game), "Choose Track to Add", "Add") is ClassInfo info)
            {
                ExportEntry trackExport = MatineeHelper.AddNewTrackToGroup(group, info.ClassName);
                MatineeHelper.AddDefaultPropertiesToTrack(trackExport);
            }
        }

        private void AddInterpGroup(object obj)
        {
            if (!CanAddInterpGroup(obj) || !TryGetSelectedExport(out ExportEntry exp))
            {
                return;
            }

            AddInterpGroupTo(exp, obj);
        }

        private void AddInterpGroupTo(ExportEntry interpData, object groupType)
        {
            if (groupType is "Director")
            {
                MatineeHelper.AddNewGroupDirectorToInterpData(interpData);
                return;
            }

            if (PromptDialog.Prompt(this, "Name of InterpGroup:") is string groupName)
            {
                MatineeHelper.AddNewGroupToInterpData(interpData, groupName);
            }
        }

        private FrameworkElement _sequenceObjectInfoActiveButton;
        private FrameworkElement _sequenceObjectInfoLastClosedButton;
        private DateTime _sequenceObjectInfoClosedAtUtc;

        private void EntryClassInfoButton_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } } button)
            {
                return;
            }

            ClassHelpContent info = UnrealClassHelp.Resolve(entry);
            string userNote = UserHelpNotesStore.GetNote(info.NoteKey);
            button.ToolTip = string.IsNullOrWhiteSpace(userNote)
                ? info.Summary
                : $"{info.Summary}\nYour notes: {userNote}";
        }

        private void EntryClassInfoButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } } button
                || SequenceObjectInfo_Popup is null
                || SequenceObjectInfo_Content is null)
            {
                return;
            }

            e.Handled = true;

            if (SequenceObjectInfo_Popup.IsOpen && ReferenceEquals(_sequenceObjectInfoActiveButton, button))
            {
                CloseSequenceObjectInfoPopup();
                return;
            }

            if (ReferenceEquals(_sequenceObjectInfoLastClosedButton, button)
                && (DateTime.UtcNow - _sequenceObjectInfoClosedAtUtc).TotalMilliseconds < 250)
            {
                _sequenceObjectInfoLastClosedButton = null;
                return;
            }

            ClassHelpContent info = UnrealClassHelp.Resolve(entry);
            SequenceObjectInfo_Content.LoadContent(info.NoteKey, info.Title, info.Subtitle, info.Description);
            SequenceObjectInfo_Popup.PlacementTarget = button;
            _sequenceObjectInfoActiveButton = button;
            _sequenceObjectInfoLastClosedButton = null;
            SequenceObjectInfo_Popup.IsOpen = true;
        }

        private void SequenceObjectInfoContent_CloseRequested(object sender, EventArgs e)
        {
            CloseSequenceObjectInfoPopup();
        }

        private void SequenceObjectInfo_Popup_Closed(object sender, EventArgs e)
        {
            SequenceObjectInfo_Content?.CommitUserNotes();
            _sequenceObjectInfoLastClosedButton = _sequenceObjectInfoActiveButton;
            _sequenceObjectInfoClosedAtUtc = DateTime.UtcNow;
            _sequenceObjectInfoActiveButton = null;
        }

        private void CloseSequenceObjectInfoPopup()
        {
            SequenceObjectInfo_Content?.CommitUserNotes();
            if (SequenceObjectInfo_Popup is not null)
            {
                SequenceObjectInfo_Popup.IsOpen = false;
                SequenceObjectInfo_Popup.PlacementTarget = null;
            }
            _sequenceObjectInfoActiveButton = null;
            _sequenceObjectInfoLastClosedButton = null;
        }

        private void CreateRowEmptySubsequence_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is not FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry parentSequence } node }
                || !ReferenceEquals(parentSequence.FileRef, Pcc) || !node.CanCreateSubsequence)
            {
                return;
            }

            var sequenceName = PromptDialog.Prompt(this, "Enter a name for the new subsequence.",
                "Create Empty Subsequence", "Sequence", true);
            if (!string.IsNullOrWhiteSpace(sequenceName))
            {
                SequenceObjectCreator.CreateSequence(parentSequence, sequenceName.Trim());
                node.IsExpanded = true;
            }
        }

        private void AddRowInterpChild_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry export } node }
                && ReferenceEquals(export.FileRef, Pcc) && node.CanAddInterpChild)
            {
                if (export.ClassName == "InterpData")
                {
                    AddInterpGroupTo(export, null);
                }
                else
                {
                    AddInterpTrackTo(export);
                }
            }

            e.Handled = true;
        }

        private void AddRowCollectionComponent_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry export } node } button
                && ReferenceEquals(export.FileRef, Pcc) && node.CanAddCollectionComponent)
            {
                if (export.ClassName == nameof(StaticMeshCollectionActor))
                {
                    if (AddStaticMeshComponentToCollection(export))
                    {
                        node.IsExpanded = true;
                    }
                }
                else if (export.ClassName == nameof(StaticLightCollectionActor))
                {
                    var menu = new ContextMenu
                    {
                        PlacementTarget = button,
                        Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
                    };
                    foreach (string lightClass in StaticCollectionActor.GetSupportedLightComponentClasses(Pcc.Game))
                    {
                        string className = lightClass;
                        var item = new MenuItem { Header = $"Add {className}" };
                        item.Click += (_, _) =>
                        {
                            if (AddLightComponentToCollection(export, className))
                            {
                                node.IsExpanded = true;
                            }
                        };
                        menu.Items.Add(item);
                    }
                    if (menu.Items.Count > 0)
                    {
                        menu.IsOpen = true;
                    }
                }
            }

            e.Handled = true;
        }

        private void AddRowLevelCollection_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry export } node } button
                && ReferenceEquals(export.FileRef, Pcc) && node.CanAddLevelCollection)
            {
                var menu = new ContextMenu
                {
                    PlacementTarget = button,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
                };
                var addMeshCollectionItem = new MenuItem { Header = "Add blank StaticMeshCollectionActor" };
                addMeshCollectionItem.Click += (_, _) =>
                {
                    if (CreateBlankCollectionActor(nameof(StaticMeshCollectionActor), export))
                    {
                        node.IsExpanded = true;
                    }
                };
                menu.Items.Add(addMeshCollectionItem);

                var addLightCollectionItem = new MenuItem { Header = "Add blank StaticLightCollectionActor" };
                addLightCollectionItem.Click += (_, _) =>
                {
                    if (CreateBlankCollectionActor(nameof(StaticLightCollectionActor), export))
                    {
                        node.IsExpanded = true;
                    }
                };
                menu.Items.Add(addLightCollectionItem);

                menu.IsOpen = true;
            }

            e.Handled = true;
        }

        private void ShiftRowInterpTrackMove_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry export } node }
                && ReferenceEquals(export.FileRef, Pcc) && node.CanShiftInterpTrackMove)
            {
                PackageEditorExperimentsM.PromptAndShiftInterpTrackMove(export, InteractionOwner);
            }

            e.Handled = true;
        }

        private bool CanAdjustSelectedInterpTimeOffsets()
        {
            if (!TryGetSelectedExport(out ExportEntry exp))
            {
                return false;
            }

            if (exp.ClassName == "InterpData" || exp.IsA("InterpGroup"))
            {
                return true;
            }

            return Tools.InterpEditor.InterpTrack.IsTimeShiftableTrack(exp);
        }

        private bool CanOpenExportIn(object obj)
        {
            return obj is string toolName
                   && TryGetSelectedExport(out ExportEntry exp)
                   && PackageEditorOpenInTools.CanOpenExportIn(exp, toolName);
        }

        private void ExportEmbeddedFilePrompt()
        {
            ExportEmbeddedFile();
        }

        private void ImportEmbeddedFile()
        {
            MessageBox.Show("Import embedded file is not currently available from Package Editor.");
        }

        private void BulkExportSWFs()
        {
            var swfsInFile = Pcc.Exports.Where(x =>
                x.ClassName == (Pcc.Game == MEGame.ME1 ? "BioSWF" : "GFxMovieInfo") && !x.IsDefaultObject).ToList();
            if (swfsInFile.Count > 0)
            {
                var m = new CommonOpenFileDialog
                {
                    IsFolderPicker = true,
                    EnsurePathExists = true,
                    Title = "Select output folder"
                };
                if (DirectoryMemory.ShowDialog(m, InteractionOwner) == CommonFileDialogResult.Ok)
                {
                    string dir = m.FileName;
                    Stopwatch stopwatch = Stopwatch.StartNew(); //creates and start the instance of Stopwatch
                                                                //your sample code                    
                    foreach (var export in swfsInFile)
                    {
                        string exportFilename = $"{export.FullPath}.swf";
                        string outputPath = Path.Combine(dir, exportFilename);
                        ExportEmbeddedFile(export, outputPath);
                    }

                    stopwatch.Stop();
                    Console.WriteLine(stopwatch.ElapsedMilliseconds);
                }
            }
            else
            {
                MessageBox.Show("This file contains no scaleform exports.");
            }
        }

        private void BulkImportSWFs()
        {
            var swfsInFile = Pcc.Exports.Where(x =>
                x.ClassName == (Pcc.Game == MEGame.ME1 ? "BioSWF" : "GFxMovieInfo") && !x.IsDefaultObject).ToList();
            if (swfsInFile.Count > 0)
            {
                var m = new CommonOpenFileDialog
                {
                    IsFolderPicker = true,
                    EnsurePathExists = true,
                    Title = "Select folder of GFX/SWF files to import"
                };
                if (DirectoryMemory.ShowDialog(m, InteractionOwner) == CommonFileDialogResult.Ok)
                {
                    IMEPackage targetPcc = Pcc;
                    string dir = m.FileName;
                    var swfExportsByPath = new Dictionary<string, ExportEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (ExportEntry swfExport in swfsInFile)
                    {
                        swfExportsByPath.TryAdd(swfExport.FullPath, swfExport);
                    }

                    BusyText = "Importing SWFs";
                    IsBusy = true;
                    Task.Run(() =>
                    {
                        var loadedFiles = new List<(ExportEntry Export, string FilePath, string FullPath, byte[] Bytes, DateTime LastWriteTime)>();
                        var allfiles = new List<string>();
                        allfiles.AddRange(Directory.GetFiles(dir, "*.swf"));
                        allfiles.AddRange(Directory.GetFiles(dir, "*.gfx"));
                        foreach (string file in allfiles)
                        {
                            string fullpath = Path.GetFileNameWithoutExtension(file);
                            if (swfExportsByPath.TryGetValue(fullpath, out ExportEntry matchingExport))
                            {
                                loadedFiles.Add((matchingExport, file, fullpath, File.ReadAllBytes(file), File.GetLastWriteTime(file)));
                            }
                        }

                        return loadedFiles;
                    }).ContinueWithOnUIThread(prevTask =>
                    {
                        IsBusy = false;
                        if (!IsLoaded)
                        {
                            return;
                        }
                        if (prevTask.IsFaulted)
                        {
                            MessageBox.Show(this, $"Error importing SWFs:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Bulk Import SWFs");
                            return;
                        }
                        if (prevTask.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                        {
                            return;
                        }

                        var importedFiles = new List<EntryStringPair>();
                        foreach (var (matchingExport, file, fullpath, bytes, lastWriteTime) in prevTask.Result)
                        {
                            try
                            {
                                var props = matchingExport.GetProperties();
                                string dataPropName = matchingExport.ClassName == "GFxMovieInfo" ? "RawData" : "Data";
                                var rawData = props.GetProp<ImmutableByteArrayProperty>(dataPropName);
                                if (rawData is null)
                                {
                                    rawData = new ImmutableByteArrayProperty(bytes, dataPropName);
                                    props.Add(rawData);
                                }
                                else
                                {
                                    rawData.Bytes = bytes;
                                }

                                //Write SWF metadata
                                if (matchingExport.FileRef.Game == MEGame.ME1 ||
                                    matchingExport.FileRef.Game == MEGame.ME2)
                                {
                                    string sourceFilePropName = matchingExport.FileRef.Game != MEGame.ME1
                                        ? "SourceFile"
                                        : "SourceFilePath";
                                    StrProperty sourceFilePath = props.GetProp<StrProperty>(sourceFilePropName);
                                    if (sourceFilePath == null)
                                    {
                                        sourceFilePath = new StrProperty(file, sourceFilePropName);
                                        props.Add(sourceFilePath);
                                    }
                                    else
                                    {
                                        sourceFilePath.Value = file;
                                    }
                                }

                                if (matchingExport.FileRef.Game == MEGame.ME1)
                                {
                                    string formattedTimestamp = lastWriteTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                                    props.AddOrReplaceProp(new StrProperty(formattedTimestamp, "SourceFileTimestamp"));
                                }

                                matchingExport.WriteProperties(props);
                                importedFiles.Add(new EntryStringPair(matchingExport,
                                    $"{matchingExport.UIndex} {fullpath}"));
                            }
                            catch (Exception ex)
                            {
                                importedFiles.Add(new EntryStringPair(matchingExport,
                                    $"Error importing {fullpath}: {ex.Message}"));
                            }
                        }

                        if (importedFiles.Count == 0)
                        {
                            importedFiles.Add(new EntryStringPair((IEntry)null, "No matching filenames were found."));
                        }

                        var ld = new ListDialog(importedFiles, "Imported Files", "The following files were imported.", this)
                        {
                            DoubleClickEntryHandler = entryDoubleClick
                        };
                        ld.Show();
                    });
                }
            }
            else
            {
                MessageBox.Show("This file contains no scaleform exports.");
            }
        }

        private void TabRight()
        {
            int index = EditorTabs.SelectedIndex + 1;
            while (index < EditorTabs.Items.Count)
            {
                TabItem ti = (TabItem)EditorTabs.Items[index];
                if (ti.IsEnabled && ti.IsVisible)
                {
                    EditorTabs.SelectedIndex = index;
                    break;
                }

                index++;
            }
        }

        private void TabLeft()
        {
            int index = EditorTabs.SelectedIndex - 1;
            while (index >= 0)
            {
                TabItem ti = (TabItem)EditorTabs.Items[index];
                if (ti.IsEnabled && ti.IsVisible)
                {
                    EditorTabs.SelectedIndex = index;
                    break;
                }

                index--;
            }
        }

        private void FocusSearch()
        {
            Search_TextBox.Focus();
            Search_TextBox.SelectAll();
        }

        private CancellationTokenSource TryBeginEntrySearch()
        {
            CancelEntrySearch();
            _entrySearchCancellationTokenSource = new CancellationTokenSource();
            return _entrySearchCancellationTokenSource;
        }

        private void CancelEntrySearch()
        {
            CancellationTokenSource searchCancellation = _entrySearchCancellationTokenSource;
            _entrySearchCancellationTokenSource = null;
            searchCancellation?.Cancel();
        }

        private bool CanContinueEntrySearch(
            IMEPackage package,
            CurrentViewMode view,
            CancellationToken cancellationToken,
            TreeViewEntry treeRoot = null)
        {
            return !cancellationToken.IsCancellationRequested
                   && ReferenceEquals(Pcc, package)
                   && CurrentView == view
                   && (treeRoot is null
                       || AllTreeViewNodesX.Count > 0
                       && ReferenceEquals(AllTreeViewNodesX[0], treeRoot));
        }

        private async ValueTask<bool> ContinueEntrySearchAsync(
            int numSearched,
            Stopwatch batchTime,
            IMEPackage package,
            CurrentViewMode view,
            CancellationToken cancellationToken,
            TreeViewEntry treeRoot = null)
        {
            if (numSearched == 0 || (numSearched & (SearchBatchSize - 1)) != 0)
            {
                return true;
            }

            if (!CanContinueEntrySearch(package, view, cancellationToken, treeRoot))
            {
                return false;
            }

            if (batchTime.ElapsedMilliseconds < SearchYieldThresholdMs)
            {
                return true;
            }

            await Dispatcher.Yield(DispatcherPriority.Background);
            batchTime.Restart();
            return CanContinueEntrySearch(package, view, cancellationToken, treeRoot);
        }

        private void EndEntrySearch(CancellationTokenSource searchCancellation)
        {
            if (ReferenceEquals(_entrySearchCancellationTokenSource, searchCancellation))
            {
                _entrySearchCancellationTokenSource = null;
            }

            searchCancellation.Dispose();
        }

        private static List<(TreeViewEntry Parent, int ChildIndex)> BuildTreeWalkStack(TreeViewEntry node, TreeViewEntry root)
        {
            var stack = new List<(TreeViewEntry Parent, int ChildIndex)>();
            var visited = new HashSet<TreeViewEntry> { node };
            TreeViewEntry current = node;
            while (current is not null && !ReferenceEquals(current, root))
            {
                TreeViewEntry parent = current.Parent;
                if (parent is null || !visited.Add(parent))
                {
                    return null;
                }

                int childIndex = parent.VisibleSublinks.IndexOf(current);
                if (childIndex < 0)
                {
                    return null;
                }

                stack.Add((parent, childIndex));
                current = parent;
            }

            if (!ReferenceEquals(current, root))
            {
                return null;
            }

            stack.Reverse();
            return stack;
        }

        private static TreeViewEntry StepTreeWalk(
            TreeViewEntry current,
            List<(TreeViewEntry Parent, int ChildIndex)> stack,
            bool reverse)
        {
            if (!reverse)
            {
                ObservableCollectionExtended<TreeViewEntry> children = current.VisibleSublinks;
                if (children.Count > 0)
                {
                    stack.Add((current, 0));
                    return children[0];
                }

                while (stack.Count > 0)
                {
                    var (parent, childIndex) = stack[^1];
                    ObservableCollectionExtended<TreeViewEntry> siblings = parent.VisibleSublinks;
                    // If the tree mutated while yielding, resync the sibling index.
                    if (childIndex >= siblings.Count || !ReferenceEquals(siblings[childIndex], current))
                    {
                        childIndex = siblings.IndexOf(current);
                    }

                    int nextIndex = childIndex + 1;
                    if (childIndex >= 0 && nextIndex < siblings.Count)
                    {
                        stack[^1] = (parent, nextIndex);
                        return siblings[nextIndex];
                    }

                    stack.RemoveAt(stack.Count - 1);
                    current = parent;
                }

                return null;
            }

            if (stack.Count == 0)
            {
                return null;
            }

            var (reverseParent, currentIndex) = stack[^1];
            ObservableCollectionExtended<TreeViewEntry> reverseSiblings = reverseParent.VisibleSublinks;
            if (currentIndex >= reverseSiblings.Count || !ReferenceEquals(reverseSiblings[currentIndex], current))
            {
                currentIndex = reverseSiblings.IndexOf(current);
            }

            int previousSiblingIndex = currentIndex - 1;
            if (previousSiblingIndex < 0)
            {
                stack.RemoveAt(stack.Count - 1);
                return reverseParent;
            }

            stack[^1] = (reverseParent, previousSiblingIndex);
            TreeViewEntry previousNode = reverseSiblings[previousSiblingIndex];
            while (previousNode.VisibleSublinks.Count > 0)
            {
                ObservableCollectionExtended<TreeViewEntry> nested = previousNode.VisibleSublinks;
                int lastChildIndex = nested.Count - 1;
                stack.Add((previousNode, lastChildIndex));
                previousNode = nested[lastChildIndex];
            }

            return previousNode;
        }

        private static TreeViewEntry GetLastTreeNodeWithStack(
            TreeViewEntry root,
            List<(TreeViewEntry Parent, int ChildIndex)> stack)
        {
            stack.Clear();
            TreeViewEntry node = root;
            while (node.VisibleSublinks.Count > 0)
            {
                ObservableCollectionExtended<TreeViewEntry> nested = node.VisibleSublinks;
                int lastIndex = nested.Count - 1;
                stack.Add((node, lastIndex));
                node = nested[lastIndex];
            }

            return node;
        }

        private async Task<TreeViewEntry> FindNextTreeNodeAsync(
            TreeViewEntry selectedNode,
            bool reverse,
            Func<TreeViewEntry, bool> isMatch,
            IMEPackage package,
            CurrentViewMode view,
            CancellationToken cancellationToken)
        {
            if (AllTreeViewNodesX.Count == 0)
            {
                return null;
            }

            TreeViewEntry treeRoot = AllTreeViewNodesX[0];
            List<(TreeViewEntry Parent, int ChildIndex)> stack = selectedNode is not null
                ? BuildTreeWalkStack(selectedNode, treeRoot)
                : null;
            TreeViewEntry searchAnchor = stack is not null ? selectedNode : treeRoot;
            stack ??= [];
            int numSearched = 0;
            var batchTime = Stopwatch.StartNew();

            for (TreeViewEntry node = StepTreeWalk(searchAnchor, stack, reverse);
                 node is not null;
                 node = StepTreeWalk(node, stack, reverse))
            {
                if (!await ContinueEntrySearchAsync(numSearched++, batchTime, package, view, cancellationToken, treeRoot))
                {
                    return null;
                }

                if (isMatch(node))
                {
                    return node;
                }
            }

            stack.Clear();
            TreeViewEntry wrappedNode = reverse ? GetLastTreeNodeWithStack(treeRoot, stack) : treeRoot;
            while (wrappedNode is not null && !ReferenceEquals(wrappedNode, searchAnchor))
            {
                if (!await ContinueEntrySearchAsync(numSearched++, batchTime, package, view, cancellationToken, treeRoot))
                {
                    return null;
                }

                if (isMatch(wrappedNode))
                {
                    return wrappedNode;
                }

                wrappedNode = StepTreeWalk(wrappedNode, stack, reverse);
            }

            if (ReferenceEquals(wrappedNode, searchAnchor) && isMatch(searchAnchor))
            {
                return searchAnchor;
            }

            return null;
        }

        private void FocusGoto()
        {
            Goto_TextBox.Focus();
            Goto_TextBox.SelectAll();
        }

        internal async void SaveFileAs()
        {
            string fileFilter;
            switch (Pcc.Game)
            {
                case MEGame.ME1:
                    fileFilter = GameFileFilters.ME1SaveFileFilter;
                    break;
                case MEGame.ME2:
                case MEGame.ME3:
                    fileFilter = GameFileFilters.ME3ME2SaveFileFilter;
                    break;
                default:
                    string extension = Path.GetExtension(Pcc.FilePath);
                    fileFilter = $"*{extension}|*{extension}";
                    break;
            }

            var d = new SaveFileDialog { Filter = fileFilter, CustomPlaces = AppDirectories.GameCustomPlaces };
            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
            {
                if (!await Pcc.SaveWithMountWarningAsync(this, d.FileName)) return;
                MessageBox.Show("Done");
            }
        }

        private async void SaveFile()
        {
            if (!await Pcc.SaveWithMountWarningAsync(this)) return;
            if (GetSelected(out _))
            {
                Preview(true);
            }
        }

        private void StripShadowmap_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry export = null;
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuExport(contextMenu, out var contextExport))
            {
                export = contextExport;
            }
            else
            {
                TryGetSelectedExport(out export);
            }

            if (!CanStripShadowmap(export))
            {
                MessageBox.Show(this,
                    "This action only works on StaticMeshComponent exports.",
                    "Strip ShadowMap",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            PackageEditorExperimentsM.StripShadowmap(export);
            if (ReferenceEquals(export, SelectedItem?.Entry) || GetSelected(out int selectedIndex) && selectedIndex == export.UIndex)
            {
                Preview(true);
            }
        }

        private void OpenFile()
        {
            var d = AppDirectories.GetOpenPackageDialog();
            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
            {
#if !DEBUG
                try
                {
#endif
                LoadFile(d.FileName);
                //AddRecent(d.FileName, false);
                //SaveRecentList();
                //RefreshRecent(true, RFiles);
#if !DEBUG
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Unable to open file:\n" + ex.Message);
                }
#endif
            }
        }

        private void NewFile()
        {
            if (CreateNewPackage(InteractionOwner) is { } fileName)
                LoadFile(fileName);
        }

        internal static string CreateNewPackage(Window owner)
        {
            var gameDialog = new GameSelectionDialog(owner, "Create new package file");
            if (gameDialog.ShowDialog() == true)
            {
                MEGame game = gameDialog.SelectedGame;
                var dlg = new SaveFileDialog
                {
                    Filter = game switch
                    {
                        MEGame.ME1 => GameFileFilters.ME1SaveFileFilter,
                        MEGame.ME2 => GameFileFilters.ME3ME2SaveFileFilter,
                        MEGame.ME3 => GameFileFilters.ME3ME2SaveFileFilter,
                        _ => GameFileFilters.LESaveFileFilter
                    },
                    CustomPlaces = AppDirectories.GameCustomPlaces,
                };
                if (DirectoryMemory.ShowDialog(dlg, owner) == true)
                {
                    MEPackageHandler.CreateAndSavePackage(dlg.FileName, game);
                    return dlg.FileName;
                }
            }

            return null;
        }

        private void NewLevelFile()
        {
            if (CreateNewLevelFile(InteractionOwner) is { } fileName)
                LoadFile(fileName);
        }

        internal static string CreateNewLevelFile(Window owner)
        {
            var gameDialog = new GameSelectionDialog(owner, "Create new level file", allowLocFile: true);
            if (gameDialog.ShowDialog() == true)
            {
                MEGame game = gameDialog.SelectedGame;
                var dlg = new SaveFileDialog
                {
                    Filter = GameFileFilters.ME3ME2SaveFileFilter,
                    OverwritePrompt = true
                };
                if (game.IsLEGame())
                    dlg.Filter = GameFileFilters.LESaveFileFilter;
                if (game == MEGame.ME1)
                    dlg.Filter = GameFileFilters.ME1SaveFileFilter;

                if (DirectoryMemory.ShowDialog(dlg, owner) == true)
                {
                    (string TopPackageName, string ConversationName)? blankConversationNames = null;
                    if (gameDialog.CreateBlankConversation)
                    {
                        string defaultConversationName = Path.GetFileNameWithoutExtension(dlg.FileName);
                        blankConversationNames = gameDialog.GetBlankConversationNames(defaultConversationName);
                    }

                    string locFilePath = Path.Combine(
                        Path.GetDirectoryName(dlg.FileName)!,
                        $"{Path.GetFileNameWithoutExtension(dlg.FileName)}_LOC_INT{Path.GetExtension(dlg.FileName)}");
                    if (gameDialog.CreateLocFile
                        && File.Exists(locFilePath)
                        && MessageBox.Show($"{Path.GetFileName(locFilePath)} already exists. Overwrite it?",
                            "Create localization file", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        return null;
                    }

                    if (File.Exists(dlg.FileName))
                    {
                        File.Delete(dlg.FileName);
                    }

                    MEPackageHandler.CreateEmptyLevel(dlg.FileName, game);

                    if (gameDialog.CreateLocFile)
                    {
                        if (File.Exists(locFilePath))
                        {
                            File.Delete(locFilePath);
                        }

                        using IMEPackage locPackage = MEPackageHandler.CreateAndOpenPackage(locFilePath, game, forceLoadFromDisk: true);
                        locPackage.CreateObjectReferencer();
                        if (gameDialog.CreateBlankConversation)
                        {
                            (ExportEntry bioConversation, List<ExportEntry> referencedExports) = PackageEditorExperimentsScottina.GenerateBlankBioConversationAssets(
                                locPackage, blankConversationNames.Value.TopPackageName, blankConversationNames.Value.ConversationName);
                            locPackage.AddObjectsToReferencer(referencedExports);

                            using IMEPackage levelPackage = MEPackageHandler.OpenMEPackage(
                                dlg.FileName, forceLoadFromDisk: true);
                            var topPackageImport = new ImportEntry(
                                (ExportEntry)bioConversation.Parent, 0, levelPackage);
                            levelPackage.AddImport(topPackageImport);
                            var conversationImport = new ImportEntry(
                                bioConversation, topPackageImport.UIndex, levelPackage);
                            levelPackage.AddImport(conversationImport);
                            levelPackage.Save();
                        }
                        locPackage.Save();
                    }

                    return dlg.FileName;
                }
            }

            return null;
        }

        // This is a coupling hack for splitting the experiments class out. Probably can make this an interface though for more wide-usability
        /// <summary>
        /// Returns a method that can be used in other windows to navigate this instance of Package Editor to a specify entry
        /// </summary>
        /// <returns></returns>
        public Action<EntryStringPair> GetEntryDoubleClickAction() => entryDoubleClick;

        private void entryDoubleClick(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is { } entry
                && entry.UIndex != 0
                && ReferenceEquals(entry.FileRef, Pcc))
            {
                GoToNumber(entry.UIndex);
            }
        }

        /// <summary>
        /// Same as <see cref="entryDoubleClick"/>, but navigates to the TreeView first if you're on the names tab
        /// Used in the "Find Usages of Name" list dialog
        /// </summary>
        /// <param name="clickedItem"></param>
        private void entryDoubleClickToTreeview(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is not { } entry
                || entry.UIndex == 0
                || !ReferenceEquals(entry.FileRef, Pcc))
            {
                return;
            }

            if (CurrentView is CurrentViewMode.Names)
            {
                SearchHintText = "Object name";
                GotoHintText = "UIndex";
                CurrentView = CurrentViewMode.Tree;
            }
            entryDoubleClick(clickedItem);
        }

        private void nameUsageDoubleClick(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is not { } targetEntry
                || targetEntry.UIndex == 0
                || !ReferenceEquals(targetEntry.FileRef, Pcc)
                || !ReferenceEquals(Pcc.GetEntry(targetEntry.UIndex), targetEntry))
            {
                return;
            }

            if (CurrentView is CurrentViewMode.Names)
            {
                SearchHintText = "Object name";
                GotoHintText = "UIndex";
                CurrentView = CurrentViewMode.Tree;
            }

            if (_pendingReferenceNavigationOperation?.Status == DispatcherOperationStatus.Pending)
            {
                _pendingReferenceNavigationOperation.Abort();
            }
            CancelPendingStringRefNavigation();

            if (!GoToNumber(targetEntry.UIndex))
            {
                return;
            }

            _pendingReferenceNavigationOperation = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                _pendingReferenceNavigationOperation = null;
                if (!IsLoaded || !ReferenceEquals(targetEntry.FileRef, Pcc)
                    || !TryGetSelectedEntry(out var selectedEntry) || !ReferenceEquals(selectedEntry, targetEntry))
                {
                    return;
                }
                SelectNameUsageInRightPanel(clickedItem);
            }));
        }

        private void objectReferenceDoubleClick(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is not { } targetEntry || targetEntry.UIndex == 0
                || !ReferenceEquals(targetEntry.FileRef, Pcc)
                || !ReferenceEquals(Pcc.GetEntry(targetEntry.UIndex), targetEntry))
            {
                return;
            }
            if (CurrentView is CurrentViewMode.Names)
            {
                SearchHintText = "Object name";
                GotoHintText = "UIndex";
                CurrentView = CurrentViewMode.Tree;
            }

            if (_pendingReferenceNavigationOperation?.Status == DispatcherOperationStatus.Pending)
            {
                _pendingReferenceNavigationOperation.Abort();
            }
            CancelPendingStringRefNavigation();
            if (!GoToNumber(targetEntry.UIndex))
            {
                return;
            }

            _pendingReferenceNavigationOperation = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _pendingReferenceNavigationOperation = null;
                if (!IsLoaded || !ReferenceEquals(targetEntry.FileRef, Pcc)
                    || !TryGetSelectedEntry(out var selectedEntry) || !ReferenceEquals(selectedEntry, targetEntry))
                {
                    return;
                }
                SelectObjectReferenceInRightPanel(clickedItem);
            }));
        }

        private void stringRefUsageDoubleClick(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is not ExportEntry targetExport
                || targetExport.UIndex == 0
                || !ReferenceEquals(targetExport.FileRef, Pcc))
            {
                return;
            }

            if (CurrentView is CurrentViewMode.Names)
            {
                SearchHintText = "Object name";
                GotoHintText = "UIndex";
                CurrentView = CurrentViewMode.Tree;
            }

            CancelPendingStringRefNavigation();
            if (!GoToNumber(targetExport.UIndex))
            {
                return;
            }

            _pendingStringRefNavigationOperation = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _pendingStringRefNavigationOperation = null;
                if (!IsLoaded
                    || !ReferenceEquals(targetExport.FileRef, Pcc)
                    || InterpreterTab_Interpreter.CurrentLoadedExport is not { } loadedExport
                    || !ReferenceEquals(loadedExport.FileRef, targetExport.FileRef)
                    || loadedExport.UIndex != targetExport.UIndex)
                {
                    return;
                }

                SelectStringRefUsageInRightPanel(clickedItem);
            }));
        }

        private void CancelPendingStringRefNavigation()
        {
            if (_pendingStringRefNavigationOperation?.Status == DispatcherOperationStatus.Pending)
            {
                _pendingStringRefNavigationOperation.Abort();
            }

            _pendingStringRefNavigationOperation = null;
        }

        private void SelectNameUsageInRightPanel(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is null || clickedItem.Entry.UIndex == 0)
            {
                return;
            }

            string usageDetail = GetUsageDetail(clickedItem);
            if (string.IsNullOrWhiteSpace(usageDetail))
            {
                return;
            }

            switch (clickedItem.Entry)
            {
                case ExportEntry exportEntry:
                    if (TrySelectPropertyNameUsage(usageDetail))
                    {
                        return;
                    }

                    if (usageDetail == "Component TemplateName (0x4)")
                    {
                        BinaryInterpreter_Tab.IsSelected = true;
                        BinaryInterpreterTab_BinaryInterpreter.SetHexboxSelectedOffset(4);
                        return;
                    }

                    break;
            }
        }

        private void SelectObjectReferenceInRightPanel(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is null || clickedItem.Entry.UIndex == 0)
            {
                return;
            }

            if (clickedItem is ReferenceIssue issue)
            {
                switch (issue.Location)
                {
                    case ReferenceIssueLocation.Header when issue.Offset is int headerOffset:
                        SelectMetadataOffset(headerOffset);
                        break;
                    case ReferenceIssueLocation.Property when ReferenceEquals(issue.Entry, InterpreterTab_Interpreter.CurrentLoadedExport):
                        Interpreter_Tab.IsSelected = true;
                        if (issue.Offset is int propertyOffset)
                        {
                            InterpreterTab_Interpreter.SelectPropertyAtOffset(propertyOffset, issue.ValueOffset, issue.ReferencedUIndex);
                        }
                        break;
                    case ReferenceIssueLocation.Binary when ReferenceEquals(issue.Entry, BinaryInterpreterTab_BinaryInterpreter.CurrentLoadedExport):
                        BinaryInterpreter_Tab.IsSelected = true;
                        BinaryInterpreterTab_BinaryInterpreter.SelectReferenceIssue(issue);
                        break;
                }
                return;
            }

            string usageDetail = GetUsageDetail(clickedItem);
            if (string.IsNullOrWhiteSpace(usageDetail))
            {
                return;
            }

            if (clickedItem.Entry is not ExportEntry)
            {
                return;
            }

            if (TrySelectPropertyUsage(usageDetail, "Property: "))
            {
                return;
            }

            if (usageDetail == "Stack")
            {
                BinaryInterpreter_Tab.IsSelected = true;
                BinaryInterpreterTab_BinaryInterpreter.SetHexboxSelectedOffset(0);
                return;
            }

            if (TryParseTemplateOwnerClassUsageOffset(usageDetail, out int templateOwnerOffset))
            {
                BinaryInterpreter_Tab.IsSelected = true;
                BinaryInterpreterTab_BinaryInterpreter.SetHexboxSelectedOffset(templateOwnerOffset);
            }
        }

        private void SelectStringRefUsageInRightPanel(EntryStringPair clickedItem)
        {
            if (clickedItem?.Entry is not ExportEntry targetExport
                || targetExport.UIndex == 0
                || !ReferenceEquals(targetExport.FileRef, Pcc)
                || InterpreterTab_Interpreter.CurrentLoadedExport is not { } loadedExport
                || !ReferenceEquals(loadedExport.FileRef, targetExport.FileRef)
                || loadedExport.UIndex != targetExport.UIndex)
            {
                return;
            }

            string usageDetail = GetUsageDetail(clickedItem);
            if (string.IsNullOrWhiteSpace(usageDetail))
            {
                return;
            }

            string usagePath = ExtractUsagePath(usageDetail, "StringRef: ", "Property: ");
            if (TrySelectExportHeaderNameUsage(usagePath))
            {
                return;
            }

            TrySelectPropertyUsage(usageDetail, "StringRef: ", "Property: ");
        }

        private static string GetUsageDetail(EntryStringPair clickedItem)
        {
            if (clickedItem is NameUsageResult nameUsage)
            {
                return nameUsage.UsageDetail;
            }

            if (clickedItem?.Entry is null || string.IsNullOrEmpty(clickedItem.Message))
            {
                return null;
            }

            string expectedPrefix = $"#{clickedItem.Entry.UIndex} {clickedItem.Entry.ObjectName.Instanced}: ";
            if (clickedItem.Message.StartsWith(expectedPrefix, StringComparison.Ordinal))
            {
                return clickedItem.Message[expectedPrefix.Length..];
            }

            int separatorIndex = clickedItem.Message.IndexOf(": ", StringComparison.Ordinal);
            return separatorIndex >= 0 ? clickedItem.Message[(separatorIndex + 2)..] : null;
        }

        private bool TrySelectExportHeaderNameUsage(string usageDetail)
        {
            return usageDetail switch
            {
                "Header: Object Name" => SelectMetadataOffset(0xC),
                "Header: ComponentMap" => SelectMetadataOffset(0x28),
                _ => false
            };
        }

        private bool TrySelectExportObjectReferenceHeaderUsage(string usageDetail)
        {
            return usageDetail switch
            {
                "Header: Class" => SelectMetadataOffset(0x0),
                "Header: SuperClass" => SelectMetadataOffset(0x4),
                "Header: Archetype" => SelectMetadataOffset(0x14),
                "Header: ComponentMap" => SelectMetadataOffset(0x28),
                _ => false
            };
        }

        private bool TrySelectImportHeaderNameUsage(string usageDetail)
        {
            return usageDetail switch
            {
                "ObjectName" => SelectMetadataOffset(0x14),
                "PackageFile" => SelectMetadataOffset(0x0),
                "Class" => SelectMetadataOffset(0x8),
                _ => false
            };
        }

        private bool SelectMetadataOffset(long offset)
        {
            Metadata_Tab.IsSelected = true;
            MetadataTab_MetadataEditor.SetHexboxSelectedOffset(offset);
            return true;
        }

        private bool TrySelectPropertyNameUsage(string usageDetail)
        {
            return TrySelectPropertyUsage(usageDetail, "Property: ");
        }

        private bool TrySelectPropertyUsage(string usageDetail, params string[] propertyPrefixes)
        {
            string propertyPath = ExtractUsagePath(usageDetail, propertyPrefixes);

            if (propertyPath is null
                || InterpreterTab_Interpreter.PropertyNodes.Count == 0
                || !TryParsePropertyUsagePath(propertyPath, out var pathSegments))
            {
                return false;
            }

            UPropertyTreeViewEntry current = null;
            foreach (var segment in pathSegments)
            {
                IEnumerable<UPropertyTreeViewEntry> children = current?.ChildrenProperties
                    ?? InterpreterTab_Interpreter.PropertyNodes.SelectMany(node => node.ChildrenProperties);
                current = children.FirstOrDefault(node => node.Property?.Name.Name == segment.PropertyName);
                if (current is null)
                {
                    return false;
                }

                if (segment.ArrayIndex is int arrayIndex)
                {
                    if (arrayIndex < 0 || arrayIndex >= current.ChildrenProperties.Count)
                    {
                        return false;
                    }

                    current.IsExpanded = true;
                    current = current.ChildrenProperties[arrayIndex];
                }
            }

            if (current is null)
            {
                return false;
            }

            current.ExpandParents();
            Interpreter_Tab.IsSelected = true;
            current.IsSelected = true;
            InterpreterTab_Interpreter.SelectedItem = current;
            return true;
        }

        private static string ExtractUsagePath(string usageDetail, params string[] usagePrefixes)
        {
            if (string.IsNullOrWhiteSpace(usageDetail))
            {
                return null;
            }

            foreach (string usagePrefix in usagePrefixes)
            {
                if (!usageDetail.StartsWith(usagePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string usagePath = usageDetail[usagePrefix.Length..];
                int detailSeparatorIndex = usagePath.IndexOf(" | ", StringComparison.Ordinal);
                if (detailSeparatorIndex >= 0)
                {
                    usagePath = usagePath[..detailSeparatorIndex];
                }

                return usagePath.Trim();
            }

            return null;
        }

        private static bool TryParseTemplateOwnerClassUsageOffset(string usageDetail, out int offset)
        {
            const string prefix = "TemplateOwnerClass (Data offset 0x";
            offset = 0;
            if (!usageDetail.StartsWith(prefix, StringComparison.Ordinal) || !usageDetail.EndsWith(')'))
            {
                return false;
            }

            return int.TryParse(usageDetail[prefix.Length..^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset);
        }

        private static bool TryParsePropertyUsagePath(string usagePath, out List<NameUsagePropertyPathSegment> pathSegments)
        {
            pathSegments = null;
            if (string.IsNullOrWhiteSpace(usagePath))
            {
                return false;
            }

            string normalizedPath = usagePath.Trim();
            foreach (string suffix in new[] { " function name", " enum type", " enum value", " struct type", " name", " value" })
            {
                if (normalizedPath.EndsWith(suffix, StringComparison.Ordinal))
                {
                    normalizedPath = normalizedPath[..^suffix.Length];
                    break;
                }
            }

            normalizedPath = normalizedPath.Replace(": ", ".", StringComparison.Ordinal).Trim();
            if (string.IsNullOrWhiteSpace(normalizedPath))
            {
                return false;
            }

            var parsedSegments = new List<NameUsagePropertyPathSegment>();
            foreach (string rawSegment in normalizedPath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int bracketIndex = rawSegment.IndexOf('[');
                if (bracketIndex < 0)
                {
                    parsedSegments.Add(new NameUsagePropertyPathSegment(rawSegment, null));
                    continue;
                }

                if (!rawSegment.EndsWith(']')
                    || !int.TryParse(rawSegment[(bracketIndex + 1)..^1], out int arrayIndex))
                {
                    return false;
                }

                parsedSegments.Add(new NameUsagePropertyPathSegment(rawSegment[..bracketIndex], arrayIndex));
            }

            pathSegments = parsedSegments;
            return pathSegments.Count > 0;
        }

        private void PopoutCurrentView()
        {
            if (EditorTabs.SelectedItem is TabItem { Content: ExportLoaderControl exportLoader })
            {
                exportLoader.PopOut();
            }
        }

        private void FindEntryViaTag()
        {
            List<IndexedName> indexedList = Pcc.Names.Select((nr, i) => new IndexedName(i, nr)).ToList();

            const string input = "Select the name of the tag you are trying to find.";
            IndexedName result = NamePromptDialog.Prompt(this, input, "Select tag name", indexedList);

            if (result != null)
            {
                string searchTerm = result.Name;
                bool found = Pcc.Names.Any(x => x.CaseInsensitiveEquals(searchTerm));
                if (found)
                {
                    foreach (ExportEntry exp in Pcc.Exports)
                    {
                        try
                        {
                            var tag = exp.GetProperty<NameProperty>("Tag");
                            if (tag != null &&
                                tag.Value.Name.Equals(searchTerm, StringComparison.InvariantCultureIgnoreCase))
                            {
                                GoToNumber(exp.UIndex);
                                return;
                            }
                        }
                        catch
                        {
                            //skip
                        }
                    }
                }
                else
                {
                    MessageBox.Show(result + " is not a name in the name table.");
                    return;
                }

                MessageBox.Show("Could not find export with Tag property with value: " + result);
            }
        }

        private void SetSelectedAsFilenamePackage()
        {
            if (!TryGetSelectedExport(out ExportEntry export)) return;

            string fileName = Path.GetFileNameWithoutExtension(export.FileRef.FilePath);
            if (string.IsNullOrEmpty(fileName))
            {
                MessageBox.Show(this, "This package has no file path to derive a package name from.", "Set as filename package");
                return;
            }

            export.PackageGUID = export.FileRef.PackageGuid;
            export.ObjectName = fileName;
        }

        private void GenerateNewGUIDForSelected()
        {
            if (!TryGetSelectedExport(out ExportEntry export)) return;
            export.PackageGUID = Guid.NewGuid();
        }

        // I think this should be moved to it's own file. Like a PackageInfoWindow class.
        private void ViewPackageInfo()
        {
            var items = new List<string>();
            try
            {
                byte[] header = Pcc.getHeader();
                var ms = new MemoryStream(header);

                uint magicnum = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Magic number: 0x{magicnum:X8}");
                ushort unrealVer = ms.ReadUInt16();
                items.Add($"0x{ms.Position - 2:X2} Unreal version: {unrealVer} (0x{unrealVer:X4})");
                int licenseeVer = ms.ReadUInt16();
                items.Add($"0x{ms.Position - 2:X2} Licensee version:  {licenseeVer} (0x{licenseeVer:X4})");
                uint fullheadersize = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Full header size:  {fullheadersize} (0x{fullheadersize:X8})");
                int foldernameStrLen = ms.ReadInt32();
                items.Add($"0x{ms.Position - 4:X2} Folder name string length: {foldernameStrLen} (0x{foldernameStrLen:X8}) (Negative means Unicode)");
                long currentPosition = ms.Position;
                if (foldernameStrLen > 0)
                {
                    string str = ms.ReadStringLatin1(foldernameStrLen - 1);
                    items.Add($"0x{currentPosition:X2} Folder name:  {str}");
                    ms.ReadByte();
                }
                else
                {
                    string str = ms.ReadStringUnicodeNull(foldernameStrLen * -2);
                    items.Add($"0x{currentPosition:X2} Folder name:  {str}");
                }

                uint flags = ms.ReadUInt32();
                string flagsStr = $"0x{ms.Position - 4:X2} Flags: 0x{flags:X8} ";
                UnrealFlags.EPackageFlags flagEnum = (UnrealFlags.EPackageFlags)flags;
                var setFlags = flagEnum.MaskToList();
                foreach (var setFlag in setFlags)
                {
                    flagsStr += " " + setFlag;
                }

                items.Add(flagsStr);

                if (Pcc.Game.IsGame3() && Pcc.Flags.HasFlag(UnrealFlags.EPackageFlags.Cooked))
                {
                    uint unknown1 = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2} Unknown 1: {unknown1} (0x{unknown1:X8})");
                }

                uint nameCount = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Name Table Count: {nameCount}");

                uint nameOffset = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Name Table Offset: 0x{nameOffset:X8}");

                uint exportCount = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Export Count: {exportCount}");

                uint exportOffset = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Export Metadata Table Offset: 0x{exportOffset:X8}");

                uint importCount = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Import Count: {importCount}");

                uint importOffset = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Import Metadata Table Offset: 0x{importOffset:X8}");

                if (Pcc.Game.IsLEGame() || (Pcc.Game != MEGame.ME1 || Pcc.Platform != MEPackage.GamePlatform.Xenon))
                {
                    uint dependencyTableOffset = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2} Dependency Table Offset: 0x{dependencyTableOffset:X8} (Not used in Mass Effect games)");
                }

                if (Pcc.Game >= MEGame.ME3)
                {
                    uint importExportGuidsOffset = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2} ImportExportGuidsOffset: 0x{importExportGuidsOffset:X8} (Not used in Mass Effect games)");

                    uint unknown2 = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2} ImportGuidsCount: {unknown2} (0x{unknown2:X8}) (Not used in Mass Effect games)");

                    uint unknown3 = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2} ExportGuidsCount: {unknown3} (0x{unknown3:X8}) (Not used in Mass Effect games)");
                    uint unknown4 = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2} ThumbnailTableOffset: {unknown4} (0x{unknown4:X8}) (Not used in Mass Effect games)");
                }

                var guidBytes = new byte[16];
                ms.Read(guidBytes, 0, 16);
                items.Add($"0x{ms.Position - 16:X2} Package File GUID: {new Guid(guidBytes).ToString()}");

                uint generationsTableCount = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Generations Count: {generationsTableCount}");

                for (int i = 0; i < generationsTableCount; i++)
                {
                    uint generationExportcount = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2}   Generation #{i}: Export count: {generationExportcount}");

                    uint generationImportcount = ms.ReadUInt32();
                    items.Add($"0x{ms.Position - 4:X2}   Generation #{i}: Nametable count: {generationImportcount}");

                    uint generationNetcount = ms.ReadUInt32();
                    items.Add(
                        $"0x{ms.Position - 4:X2}   Generation #{i}: Net(worked) object count: {generationNetcount}");
                }

                uint engineVersion = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Engine Version: {engineVersion}");

                uint cookerVersion = ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} CookedContent Version: {cookerVersion}");

                if (Pcc.Game == MEGame.ME2 || Pcc.Game == MEGame.ME1)
                {
                    int unknown2 = ms.ReadInt32();
                    items.Add($"0x{ms.Position - 4:X2} Unknown 2: {unknown2} (0x{unknown2:X8})");

                    int unknown3 = ms.ReadInt32();
                    items.Add($"0x{ms.Position - 4:X2} Static 47699: {unknown3} (0x{unknown3:X8})");

                    if (Pcc.Game == MEGame.ME1)
                    {
                        int static0 = ms.ReadInt32();
                        items.Add($"0x{ms.Position - 4:X2} Static 0: {static0} (0x{static0:X8})");
                        int static1 = ms.ReadInt32();
                        items.Add($"0x{ms.Position - 4:X2} Static 1: {static1} (0x{static1:X8})");
                    }
                    else
                    {
                        int unknown4 = ms.ReadInt32();
                        items.Add($"0x{ms.Position - 4:X2} Unknown 4: {unknown4} (0x{unknown4:X8})");
                        int static1966080 = ms.ReadInt32();
                        items.Add($"0x{ms.Position - 4:X2} Static 1966080: {static1966080} (0x{static1966080:X8})");
                    }
                }

                if (Pcc.Game != MEGame.UDK)
                {
                    int unknown5 = ms.ReadInt32();
                    items.Add($"0x{ms.Position - 4:X2} Unknown 5: {unknown5} (0x{unknown5:X8})");

                    int unknown6 = ms.ReadInt32();
                    items.Add($"0x{ms.Position - 4:X2} Unknown 6: {unknown6} (0x{unknown6:X8})");
                }

                if (Pcc.Game == MEGame.ME1)
                {
                    int unknown7 = ms.ReadInt32();
                    items.Add($"0x{ms.Position - 4:X2} Unknown 7: {unknown7} (0x{unknown7:X8})");
                }

                UnrealPackageFile.CompressionType compressionType = (UnrealPackageFile.CompressionType)ms.ReadUInt32();
                items.Add($"0x{ms.Position - 4:X2} Package Compression Type: {compressionType.ToString()}");

                int numChunks = ms.ReadInt32();
                items.Add($"0x{ms.Position - 4:X2} Number of compressed chunks: {numChunks.ToString()}");

                //read package source
                //var savedPos = ms.Position;
                ms.Skip(numChunks * 16); //skip chunk table so we can find package tag

                var packageSource = ms.ReadUInt32(); //this needs to be read in so it can be properly written back out.
                items.Add($"0x{ms.Position - 4:X4} Package Source: {packageSource:X8}");

                if ((Pcc.Game == MEGame.ME2 || Pcc.Game == MEGame.ME1) && Pcc.Platform != MEPackage.GamePlatform.PS3)
                {
                    var alwaysZero1 =
                        ms.ReadUInt32(); //this needs to be read in so it can be properly written back out.
                    items.Add($"0x{ms.Position - 4:X4} Always zero: {alwaysZero1}");
                }

                if (Pcc.Game is MEGame.ME2 or MEGame.ME3 || Pcc.Game.IsLEGame() || Pcc.Platform == MEPackage.GamePlatform.PS3)
                {
                    int additionalPackagesToCookCount = ms.ReadInt32();
                    items.Add(
                        $"0x{ms.Position - 4:X4} Number of additional packages to cook: {additionalPackagesToCookCount}");
                    //var additionalPackagesToCook = new string[additionalPackagesToCookCount];
                    for (int i = 0; i < additionalPackagesToCookCount; i++)
                    {
                        var pos = ms.Position;
                        var packageStr = ms.ReadUnrealString();
                        items.Add($"0x{pos:X4} Additional package to cook: {packageStr}");
                    }
                }
            }
            catch (Exception ex)
            {
                items.Add($"Error parsing remaining package header: {ex.Message}");
            }

            new ListDialog(items, Path.GetFileName(Pcc.FilePath) + " package summary",
                "Below is information about this package from the package summary.", this).Show();
        }

        private void TrashRowTree_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } node }
                && ReferenceEquals(entry.FileRef, Pcc))
            {
                TrashEntryAndChildren(includeSelectedEntry: !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),
                    sourceNode: node, allowShiftReferenceBypass: false);
            }

            e.Handled = true;
        }

        private void TrashEntryAndChildren(bool includeSelectedEntry = true, TreeViewEntry sourceNode = null,
            bool allowShiftReferenceBypass = true)
        {
            if (CurrentView == CurrentViewMode.Tree && (sourceNode != null || TreeEntryIsSelected()))
            {
                var selected = sourceNode ?? SelectedItem ?? (TreeViewEntry)LeftSide_TreeView.SelectedItem;
                if (selected is null)
                {
                    return;
                }

                // 06/12/2022 - Change from FullPath.StartsWith() because if somehow trashed object has children (old files, bad experiments, etc) 
                // this prevents removing these items easily
                if (selected.Entry is IEntry ent && ent.ClassName == @"Package" && ent.ObjectName.Name == UnrealPackageFile.TrashPackageName)
                {
                    MessageBox.Show("Cannot trash an already trashed item.");
                    return;
                }

                bool skipReferencesCheck = allowShiftReferenceBypass && ShowExperiments &&
                    (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)); // Bypass the check if holding SHIFT

                BusyText = "Performing reference check...";
                IsBusy = true;
                IMEPackage targetPcc = Pcc;
                var treeViewScrollState = CaptureTreeViewScrollState();
                bool restoreTreeFocus = sourceNode is null || LeftSide_TreeView.IsKeyboardFocusWithin;
                // Snapshot tree entries on the UI thread before handing off to the background thread.
                IEnumerable<TreeViewEntry> treeEntriesToTrash = includeSelectedEntry
                    ? selected.FlattenTree()
                    : selected.Sublinks.SelectMany(child => child.FlattenTree());
                List<IEntry> itemsToTrash = treeEntriesToTrash
                    .Where(tvEntry => tvEntry.Entry is not null)
                    .OrderByDescending(x => x.UIndex)
                    .Select(tvEntry => tvEntry.Entry)
                    .ToList();
                Task.Run(() =>
                {
                    IEntry entryWithReferences =
                        // Requested by Khaar 05/12/2022
                        // Way to bypass references check as it slows down mass
                        // trashing of objects especially when the dev knows what they're doing
                        // Implemented by Mgamerz 05/14/2022
                        skipReferencesCheck ? null : GetExternallyReferencedEntry(itemsToTrash);
                    return (itemsToTrash, entryWithReferences);
                }).ContinueWithOnUIThread(prevTask =>
                {
                    IsBusy = false;
                    if (!IsLoaded)
                    {
                        return;
                    }
                    if (prevTask.IsFaulted)
                    {
                        MessageBox.Show(this, $"Error checking references before trashing:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Trash error");
                        return;
                    }
                    if (prevTask.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                    {
                        return;
                    }

                    (List<IEntry> trashList, IEntry entryWithReferences) = prevTask.Result;
                    if (entryWithReferences is not null)
                    {
                        MessageBoxResult messageBoxResult = LegendaryExplorer.SharedUI.ThemedMessageBox.Show(this,
                            $"#{entryWithReferences.UIndex} {entryWithReferences.InstancedFullPath} is referenced by other entries! Use the \"{FindReferencesMenuText}\" option in the context menu to see the references. " +
                            "These references will be broken if you trash it! Are you sure you want to proceed?",
                            "Trash warning", MessageBoxButton.YesNo);
                        if (messageBoxResult != MessageBoxResult.Yes)
                        {
                            return;
                        }
                    }

                    var trashedEntries = new HashSet<IEntry>(trashList);
                    bool selectionIsTrashed = SelectedItem is not null
                                              && ((includeSelectedEntry && ReferenceEquals(SelectedItem, selected))
                                                  || (SelectedItem.Entry is not null && trashedEntries.Contains(SelectedItem.Entry)));
                    TreeViewEntry replacementSelection = selectionIsTrashed
                        ? FindReplacementSelectionAfterTrash(selected, includeSelectedEntry, trashedEntries)
                        : null;

                    bool multiSelectionChanged = false;
                    foreach (TreeViewEntry node in _selectedTreeItems.ToList())
                    {
                        if ((includeSelectedEntry && ReferenceEquals(node, selected))
                            || (node.Entry is not null && trashedEntries.Contains(node.Entry)))
                        {
                            node.IsMultiSelected = false;
                            _selectedTreeItems.Remove(node);
                            multiSelectionChanged = true;
                        }
                    }

                    if (_treeSelectionAnchor is not null
                        && ((includeSelectedEntry && ReferenceEquals(_treeSelectionAnchor, selected))
                            || (_treeSelectionAnchor.Entry is not null && trashedEntries.Contains(_treeSelectionAnchor.Entry))))
                    {
                        _treeSelectionAnchor = replacementSelection ?? SelectedItem;
                    }

                    if (selectionIsTrashed && replacementSelection is not null)
                    {
                        SelectTreeNodeWithoutScrolling(replacementSelection);
                    }
                    else if (multiSelectionChanged && SelectedItem is not null && !_selectedTreeItems.Contains(SelectedItem))
                    {
                        SelectedItem.IsMultiSelected = true;
                        _selectedTreeItems.Add(SelectedItem);
                    }

                    if (FocusManager.GetFocusedElement(LeftSide_TreeView) is DependencyObject focusedInTree
                        && IsElementForTrashedNode(focusedInTree, selected, includeSelectedEntry, trashedEntries))
                    {
                        FocusManager.SetFocusedElement(LeftSide_TreeView, null);
                    }

                    foreach (ExportEntry levelActor in trashList.OfType<ExportEntry>().Where(exp => exp.ParentName == "PersistentLevel" && exp.IsA("Actor")))
                    {
                        Pcc.RemoveFromLevelActors(levelActor);
                    }
                    RemoveFromStaticCollectionActors(trashList);

                    foreach (ExportEntry sequenceObject in trashList.OfType<ExportEntry>().Where(export => export.IsA("SequenceObject")))
                    {
                        ExportEntry parentSequence = KismetHelper.GetParentSequence(sequenceObject)
                                                     ?? sequenceObject.Parent as ExportEntry;
                        KismetHelper.SynchronizeSequenceObjectMembership(sequenceObject, parentSequence, null);
                    }

                    EntryPruner.TrashEntries(Pcc, trashList);

                    SynchronizeTreeAfterTrash(trashList);

                    RestoreTreeViewViewport(treeViewScrollState, restoreFocus: restoreTreeFocus, focusSelectedContainerIfVisible: selectionIsTrashed);

                });

                static IEntry GetExternallyReferencedEntry(List<IEntry> entriesToTrash)
                {
                    if (entriesToTrash.IsEmpty())
                    {
                        return null;
                    }
                    IMEPackage pcc = entriesToTrash[0].FileRef;
                    MEGame pccGame = pcc.Game;
                    var uIndexes = new HashSet<int>(entriesToTrash.Select(entry => entry.UIndex));

                    foreach (ExportEntry exp in pcc.Exports.Except(entriesToTrash.OfType<ExportEntry>()))
                    {
                        try
                        {
                            //find header references
                            if (uIndexes.Contains(exp.idxArchetype))
                            {
                                return pcc.GetEntry(exp.idxArchetype);
                            }
                            if (uIndexes.Contains(exp.idxClass))
                            {
                                return pcc.GetEntry(exp.idxClass);
                            }
                            if (uIndexes.Contains(exp.idxSuperClass))
                            {
                                return pcc.GetEntry(exp.idxSuperClass);
                            }
                            if (exp.HasComponentMap)
                            {
                                foreach (int idx in exp.ComponentMap.Values)
                                {
                                    if (uIndexes.Contains(idx + 1))
                                    {
                                        return pcc.GetEntry(idx + 1);
                                    }
                                }
                            }

                            //find stack references
                            if (exp.HasStack)
                            {
                                if (uIndexes.TryGetValue(EndianReader.ToInt32(exp.DataReadOnly, 0, exp.FileRef.Endian), out int stack1))
                                {
                                    return pcc.GetEntry(stack1);
                                }
                                if (uIndexes.TryGetValue(EndianReader.ToInt32(exp.DataReadOnly, 4, exp.FileRef.Endian), out int stack2))
                                {
                                    return pcc.GetEntry(stack2);
                                }
                            }
                            else if (exp.TemplateOwnerClassIdx is var toci and >= 0 &&
                                     uIndexes.TryGetValue(EndianReader.ToInt32(exp.DataReadOnly, toci, exp.FileRef.Endian), out int tocuIdx))
                            {
                                return pcc.GetEntry(tocuIdx);
                            }

                            //find property references
                            if (GetReferencedEntryInProps(exp.GetProperties()) is IEntry entry)
                            {
                                return entry;
                            }

                            //find binary references
                            if (!exp.IsDefaultObject
                                && exp.ClassName != "AnimSequence" //has no UIndexes, and is expensive to deserialize
                                && ObjectBinary.From(exp) is ObjectBinary objBin)
                            {
                                var indices = new List<int>();
                                if (objBin is Level levelBin)
                                {
                                    //trashing a level object will automatically remove it from the Actor list
                                    //so we don't care if it's referenced there
                                    levelBin.ForEachUIndexExceptActorList(pccGame, new UIndexCollector(indices));
                                }
                                else
                                {
                                    objBin.ForEachUIndex(pccGame, new UIndexCollector(indices));
                                }
                                foreach (int uIndex in indices)
                                {
                                    if (uIndexes.Contains(uIndex))
                                    {
                                        return pcc.GetEntry(uIndex);
                                    }
                                }
                            }
                        }
                        catch (Exception e) //when (!App.IsDebug)
                        {
                            MessageBox.Show($"Exception occurred while reading export# {exp.UIndex}: {e.Message}");
                        }
                    }

                    return null;

                    IEntry GetReferencedEntryInProps(PropertyCollection props)
                    {
                        foreach (Property prop in props)
                        {
                            switch (prop)
                            {
                                case ObjectProperty objectProperty:
                                    if (uIndexes.Contains(objectProperty.Value))
                                    {
                                        return pcc.GetEntry(objectProperty.Value);
                                    }
                                    break;
                                case DelegateProperty delegateProperty:
                                    if (uIndexes.Contains(delegateProperty.Value.ContainingObjectUIndex))
                                    {
                                        return pcc.GetEntry(delegateProperty.Value.ContainingObjectUIndex);
                                    }
                                    break;
                                case StructProperty structProperty:
                                    if (GetReferencedEntryInProps(structProperty.Properties) is IEntry structReferencedEntry)
                                    {
                                        return structReferencedEntry;
                                    }
                                    break;
                                case ArrayProperty<ObjectProperty> arrayProperty:
                                    foreach (ObjectProperty objProp in arrayProperty)
                                    {
                                        if (uIndexes.Contains(objProp.Value))
                                        {
                                            return pcc.GetEntry(objProp.Value);
                                        }
                                    }
                                    break;
                                case ArrayProperty<StructProperty> arrayProperty:
                                    foreach (StructProperty structProp in arrayProperty)
                                    {
                                        if (GetReferencedEntryInProps(structProp.Properties) is IEntry entry)
                                        {
                                            return entry;
                                        }
                                    }
                                    break;
                            }
                        }
                        return null;
                    }
                }
            }
        }

        // ReSharper disable once MemberCanBePrivate.Global
        public static string FindReferencesMenuText => "Find references";

        private void FindRowReferences_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } }
                && ReferenceEquals(entry.FileRef, Pcc))
            {
                FindReferencesToObject(entry);
            }

            e.Handled = true;
        }

        private void FindReferencesToObject() => FindReferencesToObject(null);

        private void FindReferencesToObject(IEntry sourceEntry)
        {
            IEntry entry = sourceEntry;
            if ((entry != null || TryGetSelectedEntry(out entry)) && Pcc is { } targetPcc)
            {
                BusyText = "Finding references...";
                IsBusy = true;
                Task.Run(() => entry.GetEntriesThatReferenceThisOne()).ContinueWithOnUIThread(prevTask =>
                {
                    IsBusy = false;
                    if (!IsLoaded)
                    {
                        return;
                    }
                    if (prevTask.IsFaulted)
                    {
                        MessageBox.Show(this, $"Error finding references:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Find references");
                        return;
                    }
                    if (prevTask.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                    {
                        return;
                    }
                    var dlg = new ListDialog(
                            prevTask.Result.SelectMany(kvp => kvp.Value.Select(refName =>
                                new EntryStringPair(kvp.Key,
                                    $"#{kvp.Key.UIndex} {kvp.Key.ObjectName.Instanced}: {refName}"))).ToList(),
                            $"{prevTask.Result.Count} Objects that reference #{entry.UIndex} {entry.InstancedFullPath}",
                            "There may be additional references to this object in the unparsed binary of some objects",
                            this)
                    { DoubleClickEntryHandler = objectReferenceDoubleClick };
                    dlg.Show();
                });
            }
        }

        private void FindMeshesExcludingLight_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Parent: ContextMenu contextMenu }
                && TryGetContextMenuEntry(contextMenu, out IEntry entry)
                && entry is ExportEntry export)
            {
                FindMeshesExcludingLight(export);
            }
        }

        private void FindMeshesExcludingLight(ExportEntry sourceExport)
        {
            if (sourceExport is null || Pcc is not { } targetPcc || !InterpreterLightGuidHelper.IsLightExclusionLookupTarget(sourceExport))
            {
                return;
            }

            bool isCollection = sourceExport.ClassName == nameof(StaticLightCollectionActor);
            BusyText = isCollection
                ? "Finding meshes that exclude lights in this collection..."
                : "Finding meshes that exclude this light...";
            IsBusy = true;

            Task.Run(() =>
            {
                IReadOnlyList<LightGuidEntry> targets = InterpreterLightGuidHelper.ResolveLightGuidTargets(sourceExport);
                List<LightExclusionMatch> matches = InterpreterLightGuidHelper.FindMeshesExcludingLights(targetPcc, targets);
                return (Targets: targets, Matches: matches);
            }).ContinueWithOnUIThread(prevTask =>
            {
                IsBusy = false;
                if (!IsLoaded)
                {
                    return;
                }

                if (prevTask.IsFaulted)
                {
                    MessageBox.Show(this,
                        $"Error finding meshes excluding this light:\n{prevTask.Exception?.Flatten().InnerException?.Message}",
                        "Find meshes that exclude this light");
                    return;
                }

                if (prevTask.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                (IReadOnlyList<LightGuidEntry> targets, List<LightExclusionMatch> matches) = prevTask.Result;
                if (targets.Count == 0)
                {
                    string message = isCollection
                        ? $"#{sourceExport.UIndex} {sourceExport.InstancedFullPath} contains no LightComponent exports."
                        : $"Could not find a LightComponent for #{sourceExport.UIndex} {sourceExport.InstancedFullPath}.";
                    MessageBox.Show(this, message, "Find meshes that exclude this light", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                bool anyValidGuid = targets.Any(t => t.LightGuid != Guid.Empty || t.LightmapGuid != Guid.Empty);
                if (!anyValidGuid)
                {
                    string message = isCollection
                        ? $"None of the {targets.Count} light(s) in #{sourceExport.UIndex} {sourceExport.InstancedFullPath} have a non-empty LightGuid or LightmapGuid."
                        : $"#{targets[0].UIndex} {targets[0].Export.InstancedFullPath} has no LightGuid or LightmapGuid set.";
                    MessageBox.Show(this, message, "Find meshes that exclude this light", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                List<EntryStringPair> items = matches
                    .Select(match => new EntryStringPair(match.MeshExport, match.FormatDisplayString(includeLightName: isCollection)))
                    .ToList();

                string title = isCollection
                    ? $"{items.Count} Mesh exclusions for lights in #{sourceExport.UIndex} {sourceExport.InstancedFullPath}"
                    : $"{items.Count} Meshes excluding #{sourceExport.UIndex} {sourceExport.InstancedFullPath}";

                string guidSummary;
                if (isCollection)
                {
                    guidSummary = $"Checked {targets.Count} light(s) in this collection across IrrelevantLights, StaticallyIrrelevantLights, and BSP ModelComponent elements in this package.";
                }
                else
                {
                    LightGuidEntry single = targets[0];
                    string guidPart = single.LightmapGuid != Guid.Empty && single.LightmapGuid != single.LightGuid
                        ? $"LightGuid: {single.LightGuid} | LightmapGuid: {single.LightmapGuid}"
                        : $"LightGuid: {(single.LightGuid != Guid.Empty ? single.LightGuid : single.LightmapGuid)}";
                    guidSummary = $"{guidPart}. Double-click an entry to navigate to it in Package Editor.";
                }

                var dlg = new ListDialog(items, title, guidSummary, this)
                {
                    DoubleClickEntryHandler = objectReferenceDoubleClick
                };
                dlg.Show();
            });
        }

        private void ReindexObjectByName()
        {
            if (!TryGetSelectedExport(out ExportEntry export)) return;
            if (export.FullPath.StartsWith(UnrealPackageFile.TrashPackageName))
            {
                MessageBox.Show(
                    "Cannot reindex exports that are part of ME3ExplorerTrashPackage. All items in this package should have an object index of 0.");
                return;
            }

            ReindexObjectsByName(export, true);
        }

        private void ReindexObjectsByName(ExportEntry exp, bool showUI)
        {
            if (exp != null)
            {
                bool uiConfirm = false;
                string prefixToReindex = exp.ParentInstancedFullPath;
                //if (numItemsInFullPath > 0)
                //{
                //    prefixToReindex = prefixToReindex.Substring(0, prefixToReindex.LastIndexOf('.'));
                //}
                string objectname = exp.ObjectName.Name;
                if (showUI)
                {
                    uiConfirm = MessageBox.Show(
                        $"Confirm reindexing of all exports named {objectname} within the following package path:\n{(string.IsNullOrEmpty(prefixToReindex) ? "Package file root" : prefixToReindex)}\n\n" +
                        $"Only use this reindexing feature for items that are meant to be indexed 1 and above (and not 0) as this tool will force all items to be indexed at 1 or above.\n\n" +
                        $"Ensure this file has a backup, this operation may cause the file to stop working if you use it improperly.",
                        "Confirm Reindexing",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.Yes;
                }

                if (!showUI || uiConfirm)
                {
                    // Get list of all exports with that object name.
                    //Filter out duplicates
                    //Get their objectnames from the name list
                    //Order it ascending
                    List<ExportEntry> exports = new List<ExportEntry>();
                    foreach (ExportEntry export in Pcc.Exports)
                    {
                        if (objectname == export.ObjectName.Name && export.ParentInstancedFullPath == prefixToReindex && !export.IsClass)
                        {
                            exports.Add(export);
                        }
                    }

                    // Now we reindex
                    int index = 1; //we'll start at 1.
                    foreach (ExportEntry export in exports)
                    {
                        export.indexValue = index;
                        index++;
                    }

                    //RefreshNames();
                    //RefreshView();
                    //Preview(true);
                }

                if (showUI && uiConfirm)
                {
                    MessageBox.Show($"Objects named \"{objectname}\" under {prefixToReindex} have been reindexed.",
                        "Reindexing completed");
                }
            }
        }

        private void CopyName()
        {
            if (LeftSide_ListView.SelectedItem is IndexedName iName)
            {
                CopyName(iName);
            }
        }

        private void CopyRowName_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: IndexedName iName })
            {
                CopyName(iName);
            }
        }

        private static void CopyName(IndexedName iName)
        {
            if (iName is null)
            {
                return;
            }

            try
            {
                Clipboard.SetText(iName.Name);
            }
            catch (Exception)
            {
                //don't bother, clippy is not having it today
            }
        }

        private void FindNameUsages()
        {
            if (LeftSide_ListView.SelectedItem is IndexedName iName)
            {
                FindNameUsages(iName);
            }
        }

        private void FindRowNameUsages_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: IndexedName iName })
            {
                FindNameUsages(iName);
            }
        }

        private void FindNameUsages(IndexedName iName)
        {
            if (iName is null || Pcc is null)
            {
                return;
            }

            IMEPackage targetPcc = Pcc;
            string name = iName.Name;
            BusyText = $"Finding usages of '{name}'...";
            IsBusy = true;
            Task.Run(() =>
            {
                var usages = targetPcc.FindUsagesOfName(name);
                var matchingExports = usages.Keys.OfType<ExportEntry>().ToList();
                var addableUsages = FindAddableNameUsages(name, matchingExports);
                var movableTextureUsages = FindTextureCacheUsages(targetPcc, name, matchingExports);
                return (Usages: usages, AddableUsages: addableUsages, MovableTextureUsages: movableTextureUsages);
            }).ContinueWithOnUIThread(prevTask =>
            {
                IsBusy = false;
                if (!IsLoaded)
                {
                    return;
                }
                if (prevTask.IsFaulted)
                {
                    MessageBox.Show(this, $"Error finding usages of '{name}':\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Find usages");
                    return;
                }
                if (prevTask.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                var result = prevTask.Result;
                var dlg = new ListDialog(
                        result.Usages.SelectMany(kvp => kvp.Value.Select(refName =>
                            new NameUsageResult(kvp.Key, refName, iName.TlkText))).ToList(),
                        $"{result.Usages.Count} Objects that use '{name}'",
                        "There may be additional usages of this name in the unparsed binary of some objects", this)
                {
                    DoubleClickEntryHandler = nameUsageDoubleClick,
                    QuinaryActionText = $"Replace editable references to '{name}'",
                    QuinaryActionHandler = () => ReplaceEditableNameReferences(name, result.Usages)
                };
                if (result.AddableUsages.Count > 0)
                {
                    dlg.SecondaryActionText = $"Add another name to {result.AddableUsages.Count} matching array entr{(result.AddableUsages.Count == 1 ? "y" : "ies")}";
                    dlg.SecondaryActionHandler = () => AddNameToMatchingUsages(name, result.AddableUsages);
                    dlg.TertiaryActionText = $"Remove this name from {result.AddableUsages.Count} matching array entr{(result.AddableUsages.Count == 1 ? "y" : "ies")}";
                    dlg.TertiaryActionHandler = () => RemoveNameFromMatchingUsages(name, result.AddableUsages);
                }
                if (result.MovableTextureUsages.Count > 0)
                {
                    dlg.QuaternaryActionText = $"Move {result.MovableTextureUsages.Count} texture{(result.MovableTextureUsages.Count == 1 ? string.Empty : "s")} to another TFC";
                    dlg.QuaternaryActionHandler = () => MoveTexturesToAnotherTfc(name, result.MovableTextureUsages);
                }
                dlg.Show();
            });
        }

        private void ReplaceEditableNameReferences(string sourceName, Dictionary<IEntry, List<string>> usages)
        {
            if (Pcc is null)
            {
                return;
            }

            List<IEntry> activeEntries = usages.Keys.Where(entry => ReferenceEquals(entry?.FileRef, Pcc)).ToList();
            if (activeEntries.Count == 0)
            {
                MessageBox.Show(this, "These usage results belong to a package that is no longer open.", "Replace name references");
                return;
            }

            string replacementName = PromptDialog.Prompt(
                this,
                $"Enter the new name for editable references to '{sourceName}'. The original name-table entry will not be renamed.",
                "Replace name references",
                defaultValue: sourceName,
                selectText: true)?.Trim();
            if (string.IsNullOrEmpty(replacementName) || replacementName == sourceName)
            {
                return;
            }

            int usageCount = activeEntries.Sum(entry => usages[entry].Count);
            if (MessageBox.Show(
                    this,
                    $"Replace editable references to '{sourceName}' with '{replacementName}'?\n\nReferences stored only in binary data or read-only type metadata will be left unchanged.",
                    "Replace name references",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            int replacedCount = 0;
            int modifiedEntries = 0;
            foreach (IEntry entry in activeEntries)
            {
                int entryReplacementCount = 0;
                switch (entry)
                {
                    case ExportEntry export:
                        if (export.ObjectName.Name == sourceName)
                        {
                            export.ObjectName = ReplaceName(export.ObjectName, replacementName);
                            entryReplacementCount++;
                        }

                        if (!export.IsClass)
                        {
                            try
                            {
                                PropertyCollection properties = export.GetProperties();
                                int propReplacementCount = ReplacePropertyNameReferences(properties, sourceName, replacementName);
                                if (propReplacementCount > 0)
                                {
                                    export.WriteProperties(properties);
                                    entryReplacementCount += propReplacementCount;
                                }
                            }
                            catch
                            {
                                // Skip exports whose property block cannot be parsed cleanly.
                            }
                        }
                        break;
                    case ImportEntry import:
                        if (import.ObjectName.Name == sourceName)
                        {
                            import.ObjectName = ReplaceName(import.ObjectName, replacementName);
                            entryReplacementCount++;
                        }
                        if (import.PackageFile == sourceName)
                        {
                            import.PackageFile = replacementName;
                            entryReplacementCount++;
                        }
                        if (import.ClassName == sourceName)
                        {
                            import.ClassName = replacementName;
                            entryReplacementCount++;
                        }
                        break;
                }

                if (entryReplacementCount > 0)
                {
                    replacedCount += entryReplacementCount;
                    modifiedEntries++;
                }
            }

            if (replacedCount > 0)
            {
                RefreshNames();
                RefreshView();
                Preview(true);
            }

            int unchangedCount = Math.Max(0, usageCount - replacedCount);
            MessageBox.Show(
                this,
                $"Replaced {replacedCount} reference{(replacedCount == 1 ? string.Empty : "s")} across {modifiedEntries} entr{(modifiedEntries == 1 ? "y" : "ies")}.\n" +
                $"Left {unchangedCount} usage{(unchangedCount == 1 ? string.Empty : "s")} unchanged because they are binary-only or use read-only metadata.",
                "Replace name references",
                MessageBoxButton.OK,
                unchangedCount == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);

            static NameReference ReplaceName(NameReference currentName, string newName) => new(newName, currentName.Number);

            static int ReplacePropertyNameReferences(PropertyCollection properties, string oldName, string newName, bool isInImmutable = false)
            {
                int replacementCount = 0;
                foreach (Property property in properties)
                {
                    if (!isInImmutable && property.Name.Name == oldName)
                    {
                        property.Name = ReplaceName(property.Name, newName);
                        replacementCount++;
                    }

                    switch (property)
                    {
                        case NameProperty nameProperty when nameProperty.Value.Name == oldName:
                            nameProperty.Value = ReplaceName(nameProperty.Value, newName);
                            replacementCount++;
                            break;
                        case DelegateProperty delegateProperty when delegateProperty.Value.FunctionName.Name == oldName:
                            delegateProperty.Value = new ScriptDelegate(
                                delegateProperty.Value.ContainingObjectUIndex,
                                ReplaceName(delegateProperty.Value.FunctionName, newName));
                            replacementCount++;
                            break;
                        case EnumProperty enumProperty when enumProperty.Value.Name == oldName:
                            enumProperty.Value = ReplaceName(enumProperty.Value, newName);
                            replacementCount++;
                            break;
                        case StructProperty structProperty:
                            replacementCount += ReplacePropertyNameReferences(structProperty.Properties, oldName, newName, structProperty.IsImmutable);
                            break;
                        case ArrayProperty<NameProperty> nameArray:
                            foreach (NameProperty arrayElement in nameArray.Where(element => element.Value.Name == oldName))
                            {
                                arrayElement.Value = ReplaceName(arrayElement.Value, newName);
                                replacementCount++;
                            }
                            break;
                        case ArrayProperty<EnumProperty> enumArray:
                            foreach (EnumProperty arrayElement in enumArray.Where(element => element.Value.Name == oldName))
                            {
                                arrayElement.Value = ReplaceName(arrayElement.Value, newName);
                                replacementCount++;
                            }
                            break;
                        case ArrayProperty<StructProperty> structArray:
                            foreach (StructProperty arrayElement in structArray)
                            {
                                replacementCount += ReplacePropertyNameReferences(arrayElement.Properties, oldName, newName, arrayElement.IsImmutable);
                            }
                            break;
                    }
                }

                return replacementCount;
            }
        }

        private static List<ExportEntry> FindTextureCacheUsages(IMEPackage package, string textureCacheName, IEnumerable<ExportEntry> candidateExports = null)
        {
            if (package == null || !package.Game.IsMEGame() || package.Game == MEGame.ME1 || string.IsNullOrWhiteSpace(textureCacheName))
            {
                return [];
            }

            var matches = new List<ExportEntry>();
            foreach (ExportEntry export in (candidateExports ?? package.Exports).Where(exp => exp.IsTexture()))
            {
                try
                {
                    if (export.GetProperty<NameProperty>("TextureFileCacheName") is { } tfcProp
                        && tfcProp.Value.Name == textureCacheName)
                    {
                        matches.Add(export);
                    }
                }
                catch
                {
                    // Ignore textures that fail to parse so the rest of the package can still be processed.
                }
            }

            return matches;
        }

        private void MoveTexturesToAnotherTfc(string sourceTfcName, List<ExportEntry> textureUsages)
        {
            if (Pcc == null)
            {
                return;
            }

            if (!Pcc.Game.IsMEGame() || Pcc.Game == MEGame.ME1)
            {
                MessageBox.Show(this, "Moving textures between TFCs is only supported for ME2/ME3/LE textures.", "Move textures to another TFC");
                return;
            }

            if (textureUsages.Count == 0)
            {
                MessageBox.Show(this, $"No textures referencing '{sourceTfcName}' were found.", "Move textures to another TFC");
                return;
            }

            string preferredTfcName = GetPreferredTextureTfcName() ?? sourceTfcName;
            if (!SelectOrAddNamePromptDialog.Prompt(this,
                    "Select or add the destination TFC name. A new .tfc file will be created automatically if needed.",
                    "Move textures to another TFC",
                    Pcc,
                    out NameReference targetTfcName,
                    new NameReference(preferredTfcName)))
            {
                return;
            }

            string targetTfc = targetTfcName.Name;
            if (!targetTfc.StartsWith("Textures_", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    "TFC names must start with 'Textures_'.",
                    "Move textures to another TFC",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (string.Equals(targetTfc, sourceTfcName, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this,
                    "The selected destination TFC matches the current TFC.",
                    "Move textures to another TFC",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (MEDirectories.BasegameTFCs(Pcc.Game).Contains(targetTfc, StringComparer.InvariantCultureIgnoreCase)
                || MEDirectories.OfficialDLC(Pcc.Game).Any(dlc => $"Textures_{dlc}".Equals(targetTfc, StringComparison.InvariantCultureIgnoreCase)))
            {
                MessageBox.Show(this,
                    "Cannot move textures into a BioWare-provided TFC. Choose a different destination TFC.",
                    "Move textures to another TFC",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            IMEPackage targetPcc = Pcc;
            BusyText = $"Moving textures from '{sourceTfcName}' to '{targetTfc}'...";
            IsBusy = true;
            var texturesToMove = textureUsages
                .Where(export => ReferenceEquals(export?.FileRef, targetPcc))
                .Distinct()
                .OrderBy(export => export.UIndex)
                .ToList();

            Task.Run(() => MoveTexturesToAnotherTfcInternal(sourceTfcName, targetTfc, texturesToMove, GetDlcCookedTfcPath(targetTfc))).ContinueWithOnUIThread(task =>
            {
                IsBusy = false;

                if (!IsLoaded)
                {
                    return;
                }

                if (task.Exception != null)
                {
                    MessageBox.Show(this,
                        "Error moving textures between TFCs:\n" + task.Exception.FlattenException(),
                        "Move textures to another TFC",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                if (task.IsCanceled)
                {
                    return;
                }

                if (ReferenceEquals(Pcc, targetPcc))
                {
                    RefreshNames();
                    RefreshView();
                    if (texturesToMove.Any(export => export == SelectedItem?.Entry))
                    {
                        Preview(true);
                    }
                }

                var result = task.Result;
                string summary = $"Moved {result.MovedCount} texture{(result.MovedCount == 1 ? string.Empty : "s")} from '{sourceTfcName}' to '{targetTfc}'.";
                if (result.FailedCount > 0)
                {
                    summary += $" Failed to move {result.FailedCount}.";
                }

                if (result.Messages.Count > 0)
                {
                    new ListDialog(result.Messages,
                        "Move textures to another TFC",
                        summary,
                        this)
                    {
                        DoubleClickEntryHandler = entryDoubleClick
                    }.Show();
                }
                else
                {
                    MessageBox.Show(this,
                        summary,
                        "Move textures to another TFC",
                        MessageBoxButton.OK,
                        result.MovedCount > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
                }
            });
        }

        private TextureTfcMoveResult MoveTexturesToAnotherTfcInternal(string sourceTfcName, string targetTfcName, List<ExportEntry> texturesToMove, string targetTfcPath)
        {
            string tempDirectory = Path.Combine(Path.GetTempPath(), "LegendaryExplorer", "MoveTexturesBetweenTfcs", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);

            int movedCount = 0;
            int failedCount = 0;
            var messages = new List<EntryStringPair>();

            try
            {
                if (!string.IsNullOrWhiteSpace(targetTfcPath))
                {
                    EnsureTfcFileExists(targetTfcPath);
                }

                foreach (ExportEntry textureExport in texturesToMove)
                {
                    try
                    {
                        var texture = new Texture2D(textureExport);
                        string tempTexturePath = Path.Combine(tempDirectory, $"{textureExport.UIndex:D8}_{SanitizeFileName(textureExport.InstancedFullPath)}.tga");

                        texture.ExportToFile(tempTexturePath);

                        var props = textureExport.GetProperties();
                        TextureImage image = TextureImage.LoadFromFile(tempTexturePath, LegendaryExplorerCore.Textures.PixelFormat.ARGB);
                        List<string> replaceMessages = texture.Replace(image, props, tempTexturePath, forcedTFCName: targetTfcName, forcedTFCPath: targetTfcPath);

                        movedCount++;
                        messages.Add(new EntryStringPair(textureExport,
                            $"#{textureExport.UIndex} {textureExport.ObjectName.Instanced}: moved from '{sourceTfcName}' to '{targetTfcName}'"));

                        if (replaceMessages.Count > 0)
                        {
                            messages.AddRange(replaceMessages.Select(message =>
                                new EntryStringPair(textureExport,
                                    $"#{textureExport.UIndex} {textureExport.ObjectName.Instanced}: {message}")));
                        }
                    }
                    catch (Exception ex)
                    {
                        failedCount++;
                        messages.Add(new EntryStringPair(textureExport,
                            $"#{textureExport.UIndex} {textureExport.ObjectName.Instanced}: failed to move from '{sourceTfcName}' to '{targetTfcName}' - {ex.Message}"));
                    }
                }
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                    {
                        Directory.Delete(tempDirectory, true);
                    }
                }
                catch
                {
                    // Temporary files are best-effort cleanup only.
                }
            }

            return new TextureTfcMoveResult(movedCount, failedCount, messages);
        }

        private string GetDlcCookedTfcPath(string targetTfcName)
        {
            string cookedFolder = GetDlcCookedFolder();
            return string.IsNullOrWhiteSpace(cookedFolder) || string.IsNullOrWhiteSpace(targetTfcName)
                ? null
                : Path.Combine(cookedFolder, $"{targetTfcName}.tfc");
        }

        private string GetDlcCookedFolder()
        {
            string filePath = Pcc?.FilePath;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            string cookedName = MEDirectories.CookedName(Pcc.Game);
            for (DirectoryInfo directory = Directory.GetParent(filePath); directory != null; directory = directory.Parent)
            {
                if (directory.Name.Equals(cookedName, StringComparison.OrdinalIgnoreCase))
                {
                    return directory.FullName;
                }
            }

            return Path.GetDirectoryName(filePath);
        }

        private static void EnsureTfcFileExists(string targetTfcPath)
        {
            if (File.Exists(targetTfcPath))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetTfcPath));
            using var fs = new FileStream(targetTfcPath, FileMode.CreateNew, FileAccess.Write);
            fs.WriteGuid(Guid.NewGuid());
        }

        private string GetPreferredTextureTfcName()
        {
            string filePath = Pcc?.FilePath;
            if (string.IsNullOrWhiteSpace(filePath) || !Pcc.Game.IsMEGame() || Pcc.Game == MEGame.ME1)
            {
                return null;
            }

            string topLevelFolderName = filePath.DetermineDLCNameFromPath();
            if (string.IsNullOrWhiteSpace(topLevelFolderName))
            {
                for (DirectoryInfo directory = Directory.GetParent(filePath); directory != null; directory = directory.Parent)
                {
                    string normalizedFolderName = directory.Name.NormalizeDLCFolderName();
                    if (!string.IsNullOrWhiteSpace(normalizedFolderName))
                    {
                        topLevelFolderName = normalizedFolderName;
                        break;
                    }
                }
            }

            return string.IsNullOrWhiteSpace(topLevelFolderName)
                ? null
                : $"Textures_{topLevelFolderName}";
        }

        private static string SanitizeFileName(string value)
        {
            var invalidChars = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                builder.Append(invalidChars.Contains(c) ? '_' : c);
            }

            return builder.ToString();
        }

        private static List<NameArrayUsageMatch> FindAddableNameUsages(string sourceName, IEnumerable<ExportEntry> candidateExports)
        {
            var matches = new List<NameArrayUsageMatch>();
            foreach (ExportEntry export in candidateExports)
            {
                if (export.IsClass)
                {
                    continue;
                }

                try
                {
                    CollectAddableNameUsages(export.GetProperties(), export, sourceName, matches, [], "Property: ");
                }
                catch
                {
                    // Ignore exports that fail to parse in the same way the normal usage search does.
                }
            }

            return matches;
        }

        private static void CollectAddableNameUsages(
            PropertyCollection props,
            ExportEntry export,
            string sourceName,
            List<NameArrayUsageMatch> matches,
            List<NameArrayPathSegment> pathSegments,
            string prefix)
        {
            foreach (Property prop in props)
            {
                switch (prop)
                {
                    case StructProperty structProperty:
                        pathSegments.Add(new NameArrayPathSegment(structProperty.Name, null));
                        CollectAddableNameUsages(structProperty.Properties, export, sourceName, matches, pathSegments, $"{prefix}{structProperty.Name}: ");
                        pathSegments.RemoveAt(pathSegments.Count - 1);
                        break;
                    case ArrayProperty<NameProperty> nameArray:
                        for (int i = 0; i < nameArray.Count; i++)
                        {
                            if (nameArray[i].Value.Name == sourceName)
                            {
                                matches.Add(new NameArrayUsageMatch(export, $"{prefix}{nameArray.Name}[{i}]", nameArray.Name, i, nameArray[i].Value, [.. pathSegments]));
                            }
                        }
                        break;
                    case ArrayProperty<StructProperty> structArray:
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            pathSegments.Add(new NameArrayPathSegment(structArray.Name, i));
                            CollectAddableNameUsages(structArray[i].Properties, export, sourceName, matches, pathSegments, $"{prefix}{structArray.Name}[{i}].");
                            pathSegments.RemoveAt(pathSegments.Count - 1);
                        }
                        break;
                }
            }
        }

        private void AddNameToMatchingUsages(string sourceName, List<NameArrayUsageMatch> addableUsages)
        {
            if (Pcc is null)
            {
                return;
            }

            var activeUsages = addableUsages.Where(usage => ReferenceEquals(usage.Entry?.FileRef, Pcc)).ToList();
            if (activeUsages.Count == 0)
            {
                MessageBox.Show($"No editable name arrays referencing '{sourceName}' were found in the currently open package.", "No addable usages");
                return;
            }

            if (!NamePromptDialog.Prompt(this,
                    $"Select the specific indexed source name to match. Only locations containing that exact instanced name will be updated.",
                    "Match indexed source name",
                    Pcc,
                    out NameReference sourceIndexedName,
                    Pcc.findName(sourceName)))
            {
                return;
            }

            var filteredUsages = activeUsages.Where(usage => usage.SourceName == sourceIndexedName).ToList();
            if (filteredUsages.Count == 0)
            {
                MessageBox.Show($"No editable name arrays referencing '{sourceIndexedName.Instanced}' were found.", "No matching indexed usages");
                return;
            }

            if (!SelectOrAddNamePromptDialog.Prompt(this,
                    $"Select or add the exact name to append anywhere '{sourceIndexedName.Instanced}' is already present in a name array.",
                    "Add name to matching usages",
                    Pcc,
                    out NameReference targetName,
                    sourceIndexedName))
            {
                return;
            }

            int modifiedExports = 0;
            int addedCount = 0;
            int skippedCount = 0;

            foreach (var usageGroup in filteredUsages.GroupBy(usage => usage.Entry))
            {
                var props = usageGroup.Key.GetProperties();
                bool exportModified = false;

                foreach (var usage in usageGroup.OrderBy(usage => usage.PathKey).ThenByDescending(usage => usage.SourceElementIndex))
                {
                    if (usage.TryApply(props, targetName))
                    {
                        addedCount++;
                        exportModified = true;
                    }
                    else
                    {
                        skippedCount++;
                    }
                }

                if (exportModified)
                {
                    usageGroup.Key.WriteProperties(props);
                    modifiedExports++;
                }
            }

            if (addedCount > 0)
            {
                RefreshNames();
                RefreshView();
                Preview(true);
            }

            MessageBox.Show(
                $"Added '{targetName.Instanced}' to {addedCount} matching array entr{(addedCount == 1 ? "y" : "ies")} that contained '{sourceIndexedName.Instanced}' across {modifiedExports} export{(modifiedExports == 1 ? string.Empty : "s")}.\nSkipped {skippedCount} usage{(skippedCount == 1 ? string.Empty : "s")} that already contained the target name or could not be updated.",
                "Add name to matching usages",
                MessageBoxButton.OK,
                addedCount > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private void RemoveNameFromMatchingUsages(string sourceName, List<NameArrayUsageMatch> removableUsages)
        {
            if (Pcc is null)
            {
                return;
            }

            var activeUsages = removableUsages.Where(usage => ReferenceEquals(usage.Entry?.FileRef, Pcc)).ToList();
            if (activeUsages.Count == 0)
            {
                MessageBox.Show($"No editable name arrays referencing '{sourceName}' were found in the currently open package.", "No removable usages");
                return;
            }

            if (!NamePromptDialog.Prompt(this,
                    $"Select the specific indexed name to remove. Only exact matching instanced names will be removed from matching arrays.",
                    "Remove name from matching usages",
                    Pcc,
                    out NameReference targetName,
                    Pcc.findName(sourceName)))
            {
                return;
            }

            var filteredUsages = activeUsages.Where(usage => usage.SourceName == targetName).ToList();
            if (filteredUsages.Count == 0)
            {
                MessageBox.Show($"No editable name arrays referencing '{targetName.Instanced}' were found.", "No matching indexed usages");
                return;
            }

            int modifiedExports = 0;
            int removedCount = 0;
            int skippedCount = 0;

            foreach (var usageGroup in filteredUsages.GroupBy(usage => usage.Entry))
            {
                var props = usageGroup.Key.GetProperties();
                bool exportModified = false;

                foreach (var usage in usageGroup.OrderBy(usage => usage.PathKey).ThenByDescending(usage => usage.SourceElementIndex))
                {
                    if (usage.TryRemove(props, targetName))
                    {
                        removedCount++;
                        exportModified = true;
                    }
                    else
                    {
                        skippedCount++;
                    }
                }

                if (exportModified)
                {
                    usageGroup.Key.WriteProperties(props);
                    modifiedExports++;
                }
            }

            if (removedCount > 0)
            {
                RefreshNames();
                RefreshView();
                Preview(true);
            }

            string removedEntrySuffix = removedCount == 1 ? "y" : "ies";
            string modifiedExportSuffix = modifiedExports == 1 ? string.Empty : "s";
            string skippedUsageSuffix = skippedCount == 1 ? string.Empty : "s";
            string resultMessage = "Removed '" + targetName.Instanced + "' from " + removedCount
                + " matching array entr" + removedEntrySuffix
                + " across " + modifiedExports + " export" + modifiedExportSuffix + "."
                + Environment.NewLine
                + "Skipped " + skippedCount + " usage" + skippedUsageSuffix + " that could not be updated.";
            MessageBox.Show(
                resultMessage,
                "Remove name from matching usages",
                MessageBoxButton.OK,
                removedCount > 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }

        private bool DoesSelectedItemHaveEmbeddedFile()
        {
            if (TryGetSelectedExport(out ExportEntry export))
            {
                switch (export.ClassName)
                {
                    case "BioSWF":
                    case "GFxMovieInfo":
                    case "BioTlkFile":
                    case "SoundNodeWave":
                    case "BioSoundNodeWaveStreamingData":
                    case "FaceFXAsset":
                    case "WwiseBank":
                    case "BrushComponent":
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Exports the embedded file in the given export to the given path. If the export given is empty, the one currently selected in the tree is exported.
        /// If the given save path is null, it will prompt the user and say Done when completed in a messagebox.
        /// </summary>
        /// <param name="exp"></param>
        /// <param name="savePath"></param>
        private void ExportEmbeddedFile(ExportEntry exp = null, string savePath = null)
        {
            if (exp == null) TryGetSelectedExport(out exp);
            if (exp != null)
            {
                switch (exp.ClassName)
                {
                    case "BioSWF":
                    case "GFxMovieInfo":
                        {
                            try
                            {
                                var props = exp.GetProperties();
                                string dataPropName = exp.FileRef.Game != MEGame.ME1 ? "RawData" : "Data";
                                var DataProp = props.GetProp<ImmutableByteArrayProperty>(dataPropName);
                                byte[] data = DataProp.Bytes;

                                if (savePath == null)
                                {
                                    //GFX is scaleform extensions for SWF
                                    //SWC is Shockwave Compressed
                                    //SWF is Shockwave Flash (uncompressed)
                                    var d = new SaveFileDialog
                                    {
                                        Title = "Save SWF",
                                        FileName = exp.FullPath + ".swf",
                                        Filter = "*.swf|*.swf"
                                    };
                                    if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
                                    {
                                        File.WriteAllBytes(d.FileName, data);
                                        MessageBox.Show("Done");
                                    }
                                }
                                else
                                {
                                    File.WriteAllBytes(savePath, data);
                                }
                            }
                            catch (Exception ex)
                            {
                                MessageBox.Show("Error reading/saving SWF data:\n\n" + ex.FlattenException());
                            }

                            break;
                        }
                    case "BioTlkFile":
                        {
                            string extension = Path.GetExtension(".xml");
                            var d = new SaveFileDialog
                            {
                                Title = "Export TLK as XML",
                                FileName = exp.FullPath + ".xml",
                                Filter = $"*{extension}|*{extension}"
                            };
                            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
                            {
                                var exportingTalk = new ME1TalkFile(exp);
                                exportingTalk.SaveToXML(d.FileName);
                                MessageBox.Show("Done");
                            }

                            break;
                        }
                    case "SoundNodeWave":
                        {
                            var ob = ObjectBinary.From<SoundNodeWave>(exp);
                            if (ob.RawData == null || !ob.RawData.Any())
                            {
                                MessageBox.Show("This export has no sound data embedded in it.");
                                return;
                            }

                            var d = new CommonOpenFileDialog()
                            {
                                Title = "Select output folder for ICB/ISB",
                                IsFolderPicker = true
                            };

                            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == CommonFileDialogResult.Ok)
                            {
                                // todo: Change to ISACTBankPair?

                                // ICB
                                var outDir = d.FileName;
                                // todo: Use objectbinary when we implement it
                                var data = new MemoryStream(ob.RawData);
                                // var totalStreamingDataLen = data.ReadInt32();
                                var isbOffset = data.ReadInt32();

                                string icbName = null;

                                // ICB
                                var dataStartPos = data.Position; // RIFF start
                                var riffForDebug = data.ReadStringASCII(0x4); // get riff length
                                var riffLen = data.ReadInt32() + 0x8; // include len and RIFF
                                data.Skip(0x8); // Jump to start of unicode string
                                var strLen = data.ReadInt32();
                                icbName = data.ReadStringUnicodeNull(strLen);

                                data.Position = dataStartPos;
                                using FileStream fs = new FileStream(Path.Combine(outDir, icbName), FileMode.Create);
                                data.CopyToEx(fs, riffLen);

                                // ISB
                                data.Position = isbOffset;

                                var audioName =
                                    exp.ObjectName.Instanced.Substring(exp.ObjectName.Instanced.IndexOf(':') +
                                                                       1); // This is really weak 
                                using FileStream fs2 = new FileStream(
                                    Path.Combine(outDir,
                                        $"{Path.GetFileNameWithoutExtension(icbName)}_{audioName}.isb"),
                                    FileMode.Create);
                                data.Copy(fs2, new byte[2048]);

                                MessageBox.Show("Done");
                            }
                        }
                        break;
                    case "BioSoundNodeWaveStreamingData":
                        {
                            var d = new CommonOpenFileDialog
                            {
                                Title = "Select output folder for ICB/Stripped ISB",
                                IsFolderPicker = true
                            };
                            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == CommonFileDialogResult.Ok)
                            {
                                // ICB
                                var outDir = d.FileName;

                                var bsnwsd = ObjectBinary.From<BioSoundNodeWaveStreamingData>(exp);
                                var icbBank = bsnwsd?.BankPair?.ICBBank;
                                var isbBank = bsnwsd?.BankPair?.ISBBank;
                                if (icbBank is null || isbBank is null)
                                {
                                    MessageBox.Show("This export does not contain valid ICB/ISB streaming bank data.");
                                    break;
                                }

                                var icbName = icbBank.BankChunks?.OfType<TitleBankChunk>().FirstOrDefault()?.Value;
                                string baseName = !string.IsNullOrWhiteSpace(icbName)
                                    ? Path.GetFileNameWithoutExtension(icbName)
                                    : SanitizeFileName(exp.ObjectName.Instanced);

                                using var fs =
                                    new FileStream(
                                        Path.Combine(outDir, baseName + ".icb"),
                                        FileMode.Create);
                                icbBank.Write(fs);
                                // ISB
                                using var fs2 =
                                    new FileStream(
                                        Path.Combine(outDir, baseName + ".isb"),
                                        FileMode.Create);
                                isbBank.Write(fs2);

                                MessageBox.Show("Done");
                            }

                            break;
                        }
                    case "FaceFXAsset":
                        {
                            var d = new SaveFileDialog
                            {
                                Title = "Save Face FX Asset",
                                FileName = exp.FullPath + ".fxa",
                                Filter = "*.fxa|*.fxa"
                            };
                            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
                            {
                                var data = new MemoryStream(exp.GetBinaryData());
                                data.Skip(0x4);
                                using FileStream fs = new FileStream(d.FileName, FileMode.Create);
                                data.CopyToEx(fs, (int)data.Length - 4);
                                MessageBox.Show("Done");
                            }

                            break;
                        }
                    case "WwiseBank":
                        {
                            var wdiag = new SaveFileDialog
                            {
                                Title = "WwiseBank file",
                                FileName = exp.FullPath + ".bnk",
                                Filter = "*.bnk|*.bnk"
                            };
                            if (DirectoryMemory.ShowDialog(wdiag, InteractionOwner) == true)
                            {
                                var data = new MemoryStream(exp.GetBinaryData());
                                if (exp.Game.IsGame3())
                                {
                                    data.Skip(0x10);
                                }
                                else if (exp.Game.IsGame2())
                                {
                                    data.Skip(0x18);
                                }

                                using FileStream fs = new FileStream(wdiag.FileName, FileMode.Create);
                                data.CopyTo(fs);
                                MessageBox.Show("Done");
                            }
                        }
                        break;
                    case "BrushComponent":
                        {
                            var cachedConv = ObjectBinary.From<BrushComponent>(exp);
                            if (cachedConv.CachedPhysBrushData == null ||
                                cachedConv.CachedPhysBrushData.CachedConvexElements == null ||
                                cachedConv.CachedPhysBrushData.CachedConvexElements.Length == 0)
                            {
                                MessageBox.Show("This BrushComponent doesn't have a cached convex hull");
                                break;
                            }

                            var saveDiag = new SaveFileDialog
                            {
                                Title = "Cached Convex Hull Data",
                                FileName = exp.InstancedFullPath + ".phys",
                                Filter = "*.phys|*.phys"
                            };
                            if (DirectoryMemory.ShowDialog(saveDiag, InteractionOwner) == true)
                            {
                                File.WriteAllBytes(saveDiag.FileName, cachedConv.CachedPhysBrushData.CachedConvexElements[0].ConvexElementData);
                                MessageBox.Show("Done");
                            }
                        }
                        break;
                }
            }
        }

        private void RebuildStreamingLevels()
        {
            try
            {
                var levelStreamingKismets = new List<ExportEntry>();
                ExportEntry bioworldinfo = null;
                foreach (ExportEntry exp in Pcc.Exports)
                {
                    switch (exp.ClassName)
                    {
                        case "BioWorldInfo" when exp.ObjectName == "BioWorldInfo":
                            bioworldinfo = exp;
                            continue;
                        case "LevelStreamingKismet" when exp.ObjectName == "LevelStreamingKismet":
                            levelStreamingKismets.Add(exp);
                            continue;
                    }
                }

                levelStreamingKismets = [.. levelStreamingKismets.OrderBy(o => o.GetProperty<NameProperty>("PackageName")?.Value.Instanced ?? string.Empty)];
                if (bioworldinfo != null)
                {
                    var streamingLevelsProp =
                        bioworldinfo.GetProperty<ArrayProperty<ObjectProperty>>("StreamingLevels") ??
                        new ArrayProperty<ObjectProperty>("StreamingLevels");

                    streamingLevelsProp.Clear();
                    foreach (ExportEntry exp in levelStreamingKismets)
                    {
                        streamingLevelsProp.Add(new ObjectProperty(exp.UIndex));
                    }

                    bioworldinfo.WriteProperty(streamingLevelsProp);
                    MessageBox.Show("Done.");
                }
                else
                {
                    MessageBox.Show("No BioWorldInfo object found in this file.");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error setting streaming levels:\n" + ex.Message);
            }
        }

        private void AddName(object obj)
        {
            if (Pcc is null)
            {
                return;
            }

            const string input = "Enter a new name.";
            string result = PromptDialog.Prompt(this, input, "Enter new name");
            if (!string.IsNullOrEmpty(result))
            {
                if (result.Contains('.'))
                {
                    var sContinue = MessageBox.Show("Names should not contain the '.' unless they are referencing a memory path of an object - these names will break significant amounts of tooling. Do you want to continue to add this name?", ". character breaks LEX", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                    if (sContinue != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }
                bool alreadyExisted = Pcc.findName(result) >= 0;
                int idx = Pcc.FindNameOrAdd(result);
                if (CurrentView == CurrentViewMode.Names)
                {
                    if (!alreadyExisted && idx >= NamesList.Count)
                    {
                        RefreshNames();
                        RefreshLeftSideList();
                    }

                    if (idx >= 0 && idx < NamesList.Count)
                    {
                        IndexedName targetName = NamesList[idx];
                        LeftSide_ListView.SelectedItem = targetName;
                        LeftSide_ListView.ScrollIntoView(targetName);
                    }
                }

                if (alreadyExisted)
                {
                    MessageBox.Show($"{result} already exists in this package file.\nName index: {idx} (0x{idx:X8})",
                        "Name already exists");
                }
                else
                {
                    MessageBox.Show($"{result} has been added as a name.\nName index: {idx} (0x{idx:X8})",
                        "Name added");
                }
            }
        }

        private bool CanAddName(object obj)
        {
            if (obj is string parameter)
            {
                if (parameter == "FromContextMenu")
                {
                    //Ensure we are on names view - used for menu item
                    return PackageIsLoaded() && CurrentView == CurrentViewMode.Names;
                }
            }

            return PackageIsLoaded();
        }

        private bool TreeEntryIsSelected()
        {
            return CurrentView == CurrentViewMode.Tree && EntryIsSelected();
        }

        private bool TreeEntryHasChildren()
        {
            return TreeEntryIsSelected() && LeftSide_TreeView.SelectedItem is TreeViewEntry { Sublinks.Count: > 0 };
        }

        private bool NameIsSelected() =>
            CurrentView == CurrentViewMode.Names && LeftSide_ListView.SelectedItem is IndexedName;

        private void EditName()
        {
            if (LeftSide_ListView.SelectedItem is IndexedName iName)
            {
                EditName(iName);
            }
        }

        private void EditRowName_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: IndexedName iName })
            {
                EditName(iName);
            }
        }

        private void EditName(IndexedName iName)
        {
            if (iName is null || Pcc is null || iName.Index < 0 || iName.Index >= Pcc.NameCount)
            {
                return;
            }

            string name = iName.Name;
            string input = $"Enter a new name to replace this name ({name}) with.";
            string result =
                PromptDialog.Prompt(this, input, "Enter new name", defaultValue: name, selectText: true);
            if (!string.IsNullOrEmpty(result))
            {
                // Before renaming in the name table, find FaceFXAnimSet exports
                // that use this name, so we can update their internal binary names
                List<ExportEntry> affectedFxaExports = null;
                if (Pcc.Game is not MEGame.ME1)
                {
                    affectedFxaExports = Pcc.Exports
                        .Where(exp => exp.ClassName == "FaceFXAnimSet" && exp.ObjectName.Name == name)
                        .ToList();
                }

                Pcc.replaceName(iName.Index, result);

                // Update FaceFXAnimSet internal binary names to match
                if (affectedFxaExports is { Count: > 0 })
                {
                    UpdateFaceFXAnimSetBinaryNames(affectedFxaExports, name, result);
                }
            }
        }

        /// <summary>
        /// Updates the internal binary names of FaceFXAnimSet exports after a rename.
        /// FaceFXAnimSet stores names internally as strings separate from the name table,
        /// so they must be updated explicitly.
        /// </summary>
        private void UpdateFaceFXAnimSetBinaryNames(List<ExportEntry> fxaExports, string oldName, string newName)
        {
            foreach (var fxaExport in fxaExports)
            {
                try
                {
                    string oldInternalName = oldName;
                    string newInternalName = newName;

                    // FaceFXAnimSet binary stores names without the _M/_F suffix
                    if (oldInternalName.Length >= 2 && oldInternalName[^2..].ToLower() is "_m" or "_f")
                    {
                        oldInternalName = oldInternalName[..^2];
                    }
                    if (newInternalName.Length >= 2 && newInternalName[^2..].ToLower() is "_m" or "_f")
                    {
                        newInternalName = newInternalName[..^2];
                    }

                    var faceFXAnimSet = fxaExport.GetBinaryData<FaceFXAnimSet>();

                    // Update the internal Names list
                    faceFXAnimSet.Names = faceFXAnimSet.Names
                        .Select(n => n == oldInternalName ? newInternalName : n)
                        .ToList();

                    // Update line paths for sound event references
                    var eventRefs = fxaExport.GetProperty<ArrayProperty<ObjectProperty>>("ReferencedSoundCues");
                    if (eventRefs != null)
                    {
                        foreach (var line in faceFXAnimSet.Lines)
                        {
                            if (Pcc.Game.IsGame1())
                            {
                                line.ID = line.ID?.Replace(oldName, newName);
                            }

                            ExportEntry soundEvent;
                            if (Pcc.Game is MEGame.ME2)
                            {
                                if (string.IsNullOrEmpty(line.Path)) continue;
                                soundEvent = Pcc.FindExport(line.Path.Replace(oldName, newName, StringComparison.OrdinalIgnoreCase));
                            }
                            else
                            {
                                if (line.Index < 0 || line.Index >= eventRefs.Count || !Pcc.TryGetUExport(eventRefs[line.Index].Value, out soundEvent)) continue;
                            }

                            if (soundEvent == null) continue;
                            line.Path = soundEvent.FullPath;
                        }
                    }

                    fxaExport.WriteBinary(faceFXAnimSet);
                }
                catch
                {
                    // Skip if binary parsing fails
                }
            }
        }

        private void SearchReplaceNames()
        {
            string searchstr = PromptDialog.Prompt(this, "Input text to be replaced:", "Search and Replace Names",
                defaultValue: "search text", selectText: true);
            if (string.IsNullOrEmpty(searchstr))
                return;

            string replacestr = PromptDialog.Prompt(this, "Input new text:", "Search and Replace Names",
                defaultValue: "replacement text", selectText: true);
            if (string.IsNullOrEmpty(replacestr))
                return;

            var wdlg = MessageBox.Show(
                $"This will replace every name containing the text \"{searchstr}\" with a new name containing \"{replacestr}\".\n" +
                $"This may break any properties, or links containing this string. Please confirm.", "WARNING:",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (wdlg == MessageBoxResult.Cancel)
                return;
            int count = 0;
            for (int i = 0; i < Pcc.Names.Count; i++)
            {
                string name = Pcc.Names[i];
                if (name.Contains(searchstr))
                {
                    var newName = name.Replace(searchstr, replacestr);
                    Pcc.replaceName(i, newName);
                    count++;
                }
            }

            RefreshNames();
            RefreshView();
            Preview(true);
            MessageBox.Show($"{count} names were amended.", "Search and Replace Names", MessageBoxButton.OK);
        }

        private void CheckForBadObjectPropertyReferences() => ShowReferenceIssues();

        internal void ShowReferenceIssues(IEnumerable<EntryStringPair> issues = null)
        {
            if (Pcc == null)
            {
                return;
            }

            if (OwnedWindows.OfType<ReferenceIssuesDialog>().FirstOrDefault() is { } existingDialog)
            {
                if (issues is null)
                    existingDialog.RefreshIssues();
                else
                    existingDialog.SetIssues(issues);
                existingDialog.RestoreAndBringToFront();
                return;
            }

            if (issues is null)
            {
                ReferenceCheckPackage rcp = new ReferenceCheckPackage();
                EntryChecker.CheckReferences(rcp, Pcc, LECLocalizationShim.NonLocalizedStringConverter);
                issues = rcp.GetBlockingErrors().Concat(rcp.GetSignificantIssues()).ToList();
            }

            if (issues.Any())
            {
                var lw = new ReferenceIssuesDialog(this, Pcc, issues, objectReferenceDoubleClick, () => Preview(true));
                lw.Show();
            }
            else
            {
                MessageBox.Show(
                    "No referencing issues were found. Note that this is a best-effort check and may not be 100% accurate and does not account for imports being preloaded in memory before package load.",
                    "Check complete");
            }
        }

        private void CheckForBrokenMaterials()
        {
            if (Pcc == null)
            {
                return;
            }

            var brokenMaterials = ShaderCacheManipulator.GetBrokenMaterials(Pcc);
            if (brokenMaterials.Any())
            {
                var lw = new ListDialog(brokenMaterials.Select(exp => new EntryStringPair(exp)), $"Broken Materials in {Pcc.FilePath}",
                        "The following Materials or MaterialInstances have no corresponding entry in either the local or global shader cache.",
                        this)
                { DoubleClickEntryHandler = entryDoubleClick };
                lw.Show();
            }
            else
            {
                MessageBox.Show("No broken materials were found.",
                    "Check complete");
            }
        }

        private void CheckForDuplicateIndexes() => ShowDuplicateIssues();

        private void AuditLightmapAllocations()
        {
            Tools.LightmassBaker.LightmapAllocationAuditWindow.OpenForPackage(this, Pcc);
        }

        internal DuplicateIssuesDialog ShowDuplicateIssues(IEnumerable<EntryStringPair> issues = null)
        {
            if (Pcc == null)
            {
                return null;
            }

            if (OwnedWindows.OfType<DuplicateIssuesDialog>().FirstOrDefault() is { } existingDialog)
            {
                if (issues is null)
                    existingDialog.RefreshIssues();
                else
                    existingDialog.SetIssues(issues);
                existingDialog.RestoreAndBringToFront();
                return existingDialog;
            }

            if (issues is null)
            {
                try
                {
                    issues = EntryChecker.CheckForDuplicateIndices(Pcc);
                }
                catch (Exception ex)
                {
                    issues = [new EntryStringPair($"Duplicate index checking could not finish: {ex.Message}")];
                }
            }

            if (issues.Any())
            {
                var dialog = new DuplicateIssuesDialog(this, Pcc, issues, entryDoubleClick, () => Preview(true));
                dialog.Show();
                return dialog;
            }

            MessageBox.Show("No duplicate indexes were found.", "Indexing OK");
            return null;
        }

        private void ReindexDuplicateIndexes() => ShowDuplicateIssues()?.ConfirmAndFixDuplicateIssues();

        private void FindEntryViaOffset()
        {
            if (Pcc == null)
            {
                return;
            }

            string input = "Enter an offset (in hex, e.g. 2FA360) to find what entry contains that offset.";
            string result = PromptDialog.Prompt(this, input, "Enter offset");
            if (result != null)
            {
                try
                {
                    int offsetDec = int.Parse(result, NumberStyles.HexNumber);
                    GotoEntryViaOffset(offsetDec);
                    }
                catch (Exception ex)
                {
                    MessageBox.Show("Error: " + ex.Message);
                }
            }
        }

        private void CloneRowTree_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } }
                && ReferenceEquals(entry.FileRef, Pcc))
            {
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    CloneTreeMultiple(entry);
                }
                else
                {
                    CloneTree(1, entry);
                }
            }

            e.Handled = true;
        }

        private void CloneTree(int numClones, IEntry sourceEntry = null)
        {
            IEntry entry = sourceEntry;
            if (CurrentView == CurrentViewMode.Tree && (entry != null || TryGetSelectedEntry(out entry)))
            {
                if (!TryGetAssetCloneOptions(entry, numClones, out bool cloneDependencies, out string nameSuffix))
                {
                    return;
                }
                int lastTreeRoot = 0;
                bool? addToInterpList = null;
                string wwiseFallbackWarning = null;
                var clonedTreeRoots = new List<IEntry>(numClones);
                for (int i = 0; i < numClones; i++)
                {
                    IEntry newTreeRoot;
                    try
                    {
                        newTreeRoot = CloneEntryWithAssetOptions(entry, nameSuffix, cloneDependencies, cloneTree: true, out string fallbackWarning);
                        wwiseFallbackWarning ??= fallbackWarning;
                    }
                    catch (Exception ex) when (entry is ExportEntry { ClassName: "WwiseEvent" })
                    {
                        MessageBox.Show(this,
                            $"Failed to clone WwiseEvent '{entry.ObjectName.Instanced}':\n\n{ex.Message}",
                            "WwiseEvent Clone Failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        break;
                    }
                    clonedTreeRoots.Add(newTreeRoot);
                    foreach (ExportEntry clonedSequenceObject in newTreeRoot.GetAllDescendants()
                                 .Prepend(newTreeRoot)
                                 .OfType<ExportEntry>()
                                 .Where(export => export.IsA("SequenceObject")))
                    {
                        KismetHelper.SynchronizeSequenceObjectMembership(
                            clonedSequenceObject,
                            null,
                            clonedSequenceObject.Parent as ExportEntry);
                    }
                    TryAddToPersistentLevel(newTreeRoot);
                    TryAddToStaticCollectionActor(newTreeRoot, entry);
                    addToInterpList ??= ShouldAddToInterpList(entry);
                    if (addToInterpList == true)
                    {
                        AddToInterpList(newTreeRoot);
                    }
                    lastTreeRoot = newTreeRoot.UIndex;
                }
                TryAddToStreamingLevelsList(clonedTreeRoots);
                if (lastTreeRoot != 0)
                {
                    GoToNumber(lastTreeRoot);
                }
                ShowWwiseEventCloneFallbackWarningIfNeeded(wwiseFallbackWarning);
            }
        }

        private void CloneEntryMultiple()
        {
            var result = PromptDialog.Prompt(this, "How many times do you want to clone this entry?", "Multiple entry cloning", "2", true);
            if (int.TryParse(result, out var howManyTimes) && howManyTimes > 0)
            {
                CloneEntry(howManyTimes);
            }
        }

        private void CloneTreeMultiple() => CloneTreeMultiple(null);

        private void CloneTreeMultiple(IEntry sourceEntry)
        {
            var result = PromptDialog.Prompt(this, "How many times do you want to clone this tree?", "Multiple tree cloning", "2", true);
            if (int.TryParse(result, out var howManyTimes) && howManyTimes > 0)
            {
                CloneTree(howManyTimes, sourceEntry);
            }
        }

        private void CloneTreeToFolder()
        {
            if (!TryGetSelectedExport(out ExportEntry sourceExport))
                return;

            var dlg = new CommonOpenFileDialog
            {
                IsFolderPicker = true,
                EnsurePathExists = true,
                Title = "Select destination folder containing PCC files"
            };

            if (DirectoryMemory.ShowDialog(dlg, InteractionOwner) != CommonFileDialogResult.Ok)
                return;

            string targetFolder = dlg.FileName;

            var filterDlg = new Dialogs.CloneTreeFileFilterDialog(InteractionOwner);
            if (filterDlg.ShowDialog() != true)
                return;

            var filterMode = filterDlg.SelectedMode;

            string extension = string.IsNullOrWhiteSpace(Pcc.FilePath) ? ".pcc" : Path.GetExtension(Pcc.FilePath);
            if (string.IsNullOrWhiteSpace(extension))
            {
                extension = ".pcc";
            }
            string sourceFullPath = string.IsNullOrWhiteSpace(Pcc.FilePath) ? null : Path.GetFullPath(Pcc.FilePath);
            var pccFiles = Directory.GetFiles(targetFolder, $"*{extension}", SearchOption.TopDirectoryOnly)
                .Where(f => sourceFullPath is null || !string.Equals(Path.GetFullPath(f), sourceFullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (filterMode == Dialogs.CloneTreeFileFilterDialog.FileFilterMode.LocOnly)
            {
                pccFiles = pccFiles.Where(f => Path.GetFileNameWithoutExtension(f).Contains("_LOC_", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            else if (filterMode == Dialogs.CloneTreeFileFilterDialog.FileFilterMode.BaseOnly)
            {
                pccFiles = pccFiles.Where(f => !Path.GetFileNameWithoutExtension(f).Contains("_LOC_", StringComparison.OrdinalIgnoreCase)).ToList();
            }

            string filterLabel = filterMode switch
            {
                Dialogs.CloneTreeFileFilterDialog.FileFilterMode.LocOnly => "LOC",
                Dialogs.CloneTreeFileFilterDialog.FileFilterMode.BaseOnly => "base (non-LOC)",
                _ => ""
            };

            if (pccFiles.Count == 0)
            {
                MessageBox.Show(this, string.IsNullOrEmpty(filterLabel)
                    ? "No PCC files found in the selected folder."
                    : $"No {filterLabel} PCC files found in the selected folder.",
                    "Clone Tree to Folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirmResult = MessageBox.Show(this,
                $"This will clone the export tree rooted at:\n\n{sourceExport.InstancedFullPath}\n\ninto {pccFiles.Count} file(s) in:\n{targetFolder}\n\nProceed?",
                "Confirm Clone Tree to Folder",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirmResult != MessageBoxResult.Yes)
                return;

            // Detect if the tree being cloned contains any FaceFXAnimSet exports
            bool treeContainsFxa = false;
            var allEntries = new List<IEntry> { sourceExport };
            allEntries.AddRange(sourceExport.GetAllDescendants());
            var fxaExports = allEntries.OfType<ExportEntry>().Where(e => e.ClassName == "FaceFXAnimSet").ToList();
            treeContainsFxa = fxaExports.Count > 0;

            // If FaceFXAnimSets are being cloned to LOC files, offer to add speakers to conversations
            bool addSpeakersToConvos = false;
            bool? localizeSpeakerFaceFxInConvos = null;
            string speakerTag = null;
            string maleFxaIFP = null;
            string femaleFxaIFP = null;

            if (treeContainsFxa && filterMode != Dialogs.CloneTreeFileFilterDialog.FileFilterMode.BaseOnly)
            {
                var addSpeakerResult = MessageBox.Show(this,
                    "The cloned tree contains FaceFXAnimSet export(s).\n\n" +
                    "Would you like to add a speaker with these shared FXAs to all conversations in each target file?",
                    "Add Speaker to Conversations",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (addSpeakerResult == MessageBoxResult.Yes)
                {
                    var defaultMaleFxa = fxaExports.FirstOrDefault(e => e.InstancedFullPath.EndsWith("_m", StringComparison.OrdinalIgnoreCase));
                    var defaultFemaleFxa = fxaExports.FirstOrDefault(e => e.InstancedFullPath.EndsWith("_f", StringComparison.OrdinalIgnoreCase));
                    var speakerSelections = DialogueEditorExperimentsM.PromptForSharedFxaSelectionAndSpeakerTag(this, Pcc, defaultMaleFxa, defaultFemaleFxa);
                    if (speakerSelections is null)
                    {
                        return;
                    }

                    var (newTag, maleFxa, femaleFxa) = speakerSelections.Value;

                    speakerTag = newTag;
                    maleFxaIFP = maleFxa.InstancedFullPath;
                    femaleFxaIFP = femaleFxa.InstancedFullPath;
                    addSpeakersToConvos = true;
                }
            }

            IsBusy = true;
            BusyText = "Cloning tree to folder...";

            var sourcePackage = Pcc;
            var sourceEntry = sourceExport;

            Task.Run(() =>
            {
                var errors = new List<string>();
                int successCount = 0;
                using var sharedCache = new PackageCache();

                for (int i = 0; i < pccFiles.Count; i++)
                {
                    string pccFile = pccFiles[i];
                    try
                    {
                        using var destPackage = MEPackageHandler.OpenMEPackage(pccFile, forceLoadFromDisk: true);
                        using var rop = new RelinkerOptionsPackage
                        {
                            ImportExportDependencies = true,
                            Cache = sharedCache
                        };

                        IEntry parentInDest = null;
                        if (sourceEntry.Parent != null)
                        {
                            parentInDest = destPackage.FindEntry(sourceEntry.Parent.InstancedFullPath);
                            parentInDest ??= EntryExporter.PortParents(sourceEntry, destPackage, cache: rop.Cache, customROP: rop);
                        }

                        rop.CrossPackageMap.Clear();
                        MapParentSequenceToDestination(sourceEntry, parentInDest, rop);
                        var relinkResults = EntryImporter.ImportAndRelinkEntries(
                            EntryImporter.PortingOption.CloneTreeAsChild,
                            sourceEntry,
                            destPackage,
                            parentInDest,
                            true,
                            rop,
                            out IEntry clonedEntry);

                        SynchronizeImportedSequenceObjects(sourceEntry, parentInDest, clonedEntry, rop);

                        if (relinkResults.Any())
                        {
                            errors.Add($"{Path.GetFileName(pccFile)}: {relinkResults.Count} relink issue(s)");
                        }

                        if (addSpeakersToConvos)
                        {
                            int convosModified = DialogueEditorExperimentsM.AddSpeakerWithSharedFXAToAllConvos(
                                destPackage, speakerTag, maleFxaIFP, femaleFxaIFP);
                            if (convosModified < 0)
                            {
                                errors.Add($"{Path.GetFileName(pccFile)}: Could not find FXA export(s) for speaker assignment");
                            }
                            else if (convosModified > 0)
                            {
                                if (!localizeSpeakerFaceFxInConvos.HasValue)
                                {
                                    localizeSpeakerFaceFxInConvos = Dispatcher.Invoke(() =>
                                        MessageBox.Show(this,
                                            "The speaker tag was added to BioConversations. Would you also like to localize that speaker's FaceFX for all BioConversations in each target file?",
                                            "Localize Speaker FaceFX",
                                            MessageBoxButton.YesNo,
                                            MessageBoxImage.Question) == MessageBoxResult.Yes);
                                }

                                if (localizeSpeakerFaceFxInConvos == true)
                                {
                                    DialogueEditorExperimentsS.LocalizeSpeakerFaceFXForAllConversations(destPackage, speakerTag);
                                }
                            }
                        }

                        destPackage.Save();
                        successCount++;

                        Dispatcher.Invoke(() => BusyText = $"Cloning tree to folder... ({i + 1}/{pccFiles.Count})");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{Path.GetFileName(pccFile)}: {ex.Message}");
                    }
                }

                return (successCount, errors);
            }).ContinueWithOnUIThread(task =>
            {
                IsBusy = false;
                if (!IsLoaded)
                {
                    return;
                }
                if (task.IsFaulted)
                {
                    MessageBox.Show(this, $"Error cloning tree to folder:\n{task.Exception?.Flatten().InnerException?.Message}", "Clone Tree to Folder");
                    return;
                }
                if (task.IsCanceled)
                {
                    return;
                }
                var (successCount, errors) = task.Result;

                if (errors.Count > 0)
                {
                    var dlg = new ListDialog(
                        errors.Select(e => new EntryStringPair(e)).ToList(),
                        $"Cloned to {successCount}/{pccFiles.Count} files with issues",
                        "The following issues occurred during cloning:",
                        this);
                    dlg.Show();
                }
                else
                {
                    MessageBox.Show(this,
                        $"Successfully cloned export tree into {successCount} file(s).",
                        "Clone Tree to Folder", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            });
        }

        private void CloneEntry(int numClones)
        {
            if (TryGetSelectedEntry(out IEntry entry))
            {
                if (!TryGetAssetCloneOptions(entry, numClones, out bool cloneDependencies, out string nameSuffix))
                {
                    return;
                }
                int lastClonedUIndex = 0;
                bool? addToInterpList = null;
                string wwiseFallbackWarning = null;
                var clonedEntries = new List<IEntry>(numClones);
                for (int i = 0; i < numClones; i++)
                {
                    IEntry newEntry;
                    try
                    {
                        newEntry = CloneEntryWithAssetOptions(entry, nameSuffix, cloneDependencies, cloneTree: false, out string fallbackWarning);
                        wwiseFallbackWarning ??= fallbackWarning;
                    }
                    catch (Exception ex) when (entry is ExportEntry { ClassName: "WwiseEvent" })
                    {
                        MessageBox.Show(this,
                            $"Failed to clone WwiseEvent '{entry.ObjectName.Instanced}':\n\n{ex.Message}",
                            "WwiseEvent Clone Failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        break;
                    }
                    clonedEntries.Add(newEntry);
                    if (newEntry is ExportEntry clonedExport)
                    {
                        KismetHelper.SynchronizeSequenceObjectMembership(clonedExport, null, clonedExport.Parent as ExportEntry);
                    }
                    TryAddToPersistentLevel(newEntry);
                    TryAddToStaticCollectionActor(newEntry, entry);
                    addToInterpList ??= ShouldAddToInterpList(entry);
                    if (addToInterpList == true)
                    {
                        AddToInterpList(newEntry);
                    }
                    lastClonedUIndex = newEntry.UIndex;
                }
                TryAddToStreamingLevelsList(clonedEntries);
                if (lastClonedUIndex != 0)
                {
                    GoToNumber(lastClonedUIndex);
                }
                ShowWwiseEventCloneFallbackWarningIfNeeded(wwiseFallbackWarning);
            }
        }

        private static bool IsMeshForMaterialCloning(ExportEntry export)
        {
            return !export.IsDefaultObject && (export.IsA("SkeletalMesh") || export.IsA("StaticMesh"));
        }

        private static bool IsWwiseEventForCloning(ExportEntry export)
        {
            return !export.IsDefaultObject
                   && export.ClassName == "WwiseEvent"
                   && WwisePackageSync.IsSupportedGame(export.Game);
        }

        private static IEntry CloneEntryWithAssetOptions(IEntry entry, string nameSuffix, bool cloneDependencies, bool cloneTree, out string wwiseFallbackWarning)
        {
            wwiseFallbackWarning = null;
            if (entry is ExportEntry export)
            {
                if (export.IsA("MaterialInstanceConstant"))
                {
                    return EntryCloner.CloneMaterialInstance(export, nameSuffix, cloneDependencies, cloneTree);
                }
                if (IsMeshForMaterialCloning(export))
                {
                    return EntryCloner.CloneMesh(export, nameSuffix, cloneDependencies, cloneTree);
                }
                if (IsWwiseEventForCloning(export))
                {
                    WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(export, nameSuffix, cloneTree);
                    if (!result.RegisteredInBank)
                    {
                        wwiseFallbackWarning = result.FallbackReason;
                    }
                    return result.ClonedEvent;
                }
            }
            return cloneTree ? EntryCloner.CloneTree(entry) : EntryCloner.CloneEntry(entry);
        }

        private void ShowWwiseEventCloneFallbackWarningIfNeeded(string fallbackWarning)
        {
            if (string.IsNullOrEmpty(fallbackWarning))
            {
                return;
            }

            MessageBox.Show(this,
                $"The WwiseEvent export was cloned, but it could not be registered as a unique event in a local WwiseBank:\n\n{fallbackWarning}",
                "WwiseEvent Clone",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private bool TryGetAssetCloneOptions(IEntry entry, int numClones, out bool cloneDependencies, out string nameSuffix)
        {
            cloneDependencies = false;
            nameSuffix = null;
            if (entry is not ExportEntry export)
            {
                return true;
            }

            if (IsMeshForMaterialCloning(export))
            {
                var info = EntryCloner.GetMeshMaterialCloneInfo(export);
                var meshDialog = new CloneMeshDialog(InteractionOwner, export.ClassName, info, numClones);
                if (meshDialog.ShowDialog() != true)
                {
                    return false;
                }
                cloneDependencies = meshDialog.CloneMaterialsAndTextures;
                nameSuffix = meshDialog.NameSuffix;
                return true;
            }

            if (!export.IsA("MaterialInstanceConstant"))
            {
                return true;
            }

            var textures = EntryCloner.GetMaterialInstanceTextureReferences(export);
            var dialog = new CloneMaterialInstanceDialog(InteractionOwner,
                textures.OfType<ExportEntry>().Count(), textures.OfType<ImportEntry>().Count(), numClones);
            if (dialog.ShowDialog() != true)
            {
                return false;
            }

            cloneDependencies = dialog.CloneTextures;
            nameSuffix = dialog.NameSuffix;
            return true;
        }

        private static void MapParentSequenceToDestination(IEntry sourceEntry, IEntry destinationEntry, RelinkerOptionsPackage rop)
        {
            if (sourceEntry is not ExportEntry sourceExport
                || !sourceExport.IsA("SequenceObject")
                || sourceExport.GetProperty<ObjectProperty>("ParentSequence")?.ResolveToEntry(sourceExport.FileRef) is not ExportEntry sourceParentSequence
                || destinationEntry is not ExportEntry destinationExport)
            {
                return;
            }

            ExportEntry destinationSequence = destinationExport.IsA("Sequence")
                ? destinationExport
                : destinationExport.GetProperty<ObjectProperty>("ParentSequence")?.ResolveToEntry(destinationExport.FileRef) as ExportEntry;
            if (destinationSequence == null)
            {
                return;
            }

            rop.CrossPackageMap[sourceParentSequence] = destinationSequence;
            rop.RelinkMapEntriesToSkip.Add(sourceParentSequence);
        }

        private static void SynchronizeImportedSequenceObjects(IEntry sourceEntry, IEntry destinationEntry, IEntry importedEntry, RelinkerOptionsPackage rop)
        {
            if (sourceEntry is not ExportEntry sourceExport || !sourceExport.IsA("SequenceObject"))
            {
                return;
            }

            ExportEntry sourceSequence = KismetHelper.GetParentSequence(sourceExport);
            if (sourceSequence is null)
            {
                return;
            }

            ExportEntry destinationSequence = destinationEntry as ExportEntry;
            if (destinationSequence is not null && !destinationSequence.IsA("Sequence"))
            {
                destinationSequence = KismetHelper.GetParentSequence(destinationSequence);
            }

            destinationSequence ??= (importedEntry as ExportEntry)?.Parent as ExportEntry;
            if (destinationSequence is null || !destinationSequence.IsA("Sequence"))
            {
                return;
            }

            var importedSequenceObjects = rop.CrossPackageMap
                .Where(pair => pair.Key is ExportEntry mappedSource
                               && mappedSource.IsA("SequenceObject")
                               && KismetHelper.GetParentSequence(mappedSource) == sourceSequence
                               && pair.Value is ExportEntry)
                .Select(pair => (ExportEntry)pair.Value)
                .Append(importedEntry as ExportEntry)
                .Where(export => export?.IsA("SequenceObject") == true)
                .Distinct();

            foreach (ExportEntry importedSequenceObject in importedSequenceObjects)
            {
                importedSequenceObject.idxLink = destinationSequence.UIndex;
                KismetHelper.SynchronizeSequenceObjectMembership(importedSequenceObject, null, destinationSequence);
            }
        }

        /// <summary>
        /// Prompts the user to add a cloned entry to the parent's InterpTracks or InterpGroups list.
        /// Returns true if the user chose Yes, false otherwise.
        /// </summary>
        private bool ShouldAddToInterpList(IEntry originalEntry)
        {
            if (originalEntry.Parent is ExportEntry parentExport)
            {
                if (parentExport.IsA("InterpGroup"))
                {
                    return MessageBox.Show(this,
                        "The cloned object is under an InterpGroup. Would you like to add it to the InterpTracks list?",
                        "Add to InterpTracks",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                }

                if (parentExport.IsA("InterpData"))
                {
                    return MessageBox.Show(this,
                        "The cloned object is under an InterpData. Would you like to add it to the InterpGroups list?",
                        "Add to InterpGroups",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
                }
            }

            return false;
        }

        /// <summary>
        /// Adds a cloned entry to its parent's InterpTracks or InterpGroups list.
        /// </summary>
        private void AddToInterpList(IEntry newEntry)
        {
            if (newEntry.Parent is ExportEntry parentExport)
            {
                if (parentExport.IsA("InterpGroup"))
                {
                    var props = parentExport.GetProperties();
                    var tracksProp = props.GetProp<ArrayProperty<ObjectProperty>>("InterpTracks") ?? new ArrayProperty<ObjectProperty>("InterpTracks");
                    tracksProp.Add(new ObjectProperty(newEntry));
                    props.AddOrReplaceProp(tracksProp);
                    parentExport.WriteProperties(props);
                }
                else if (parentExport.IsA("InterpData"))
                {
                    var props = parentExport.GetProperties();
                    var groupsProp = props.GetProp<ArrayProperty<ObjectProperty>>("InterpGroups") ?? new ArrayProperty<ObjectProperty>("InterpGroups");
                    groupsProp.Add(new ObjectProperty(newEntry));
                    props.AddOrReplaceProp(groupsProp);
                    parentExport.WriteProperties(props);
                }
            }
        }

        private bool TryAddToPersistentLevel(params IEntry[] newEntries) =>
            TryAddToPersistentLevel((IEnumerable<IEntry>)newEntries);

        private bool TryAddToPersistentLevel(IEnumerable<IEntry> newEntries)
        {
            ExportEntry[] actorsToAdd = newEntries.OfType<ExportEntry>()
                .Where(exp => exp.Parent?.ClassName == "Level" && exp.IsA("Actor")).ToArray();
            int num = actorsToAdd.Length;
            if (num > 0 && Pcc.AddToLevelActorsIfNotThere(actorsToAdd))
            {
                return true;
            }

            return false;
        }

        private void TryAddToStreamingLevelsList(IEnumerable<IEntry> newEntries)
        {
            if (!newEntries.OfType<ExportEntry>().Any(exp => exp.ClassName == "LevelStreamingKismet" && exp.ObjectName == "LevelStreamingKismet") ||
                !Pcc.Exports.Any(exp => exp.ClassName == "BioWorldInfo" && exp.ObjectName == "BioWorldInfo"))
            {
                return;
            }

            try
            {
                LegendaryExplorer.Misc.ExperimentsTools.SharedMethods.RebuildStreamingLevels(Pcc);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    $"The LevelStreamingKismet was cloned, but BioWorldInfo.StreamingLevels could not be updated:\n{ex.Message}",
                    "StreamingLevels update failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private bool TryAddToStaticCollectionActor(IEntry newEntry, IEntry originalEntry)
        {
            if (newEntry is ExportEntry
                {
                    Parent: ExportEntry
                    {
                        ClassName: nameof(StaticMeshCollectionActor) or nameof(StaticLightCollectionActor)
                    } scaExp
                } &&
                ObjectBinary.From(scaExp) is StaticCollectionActor scaBin)
            {
                var componentsProp = scaExp.GetProperty<ArrayProperty<ObjectProperty>>(scaBin.ComponentPropName);
                if (componentsProp == null)
                {
                    return false;
                }

                int originalIndex = componentsProp.IndexOf(new ObjectProperty(originalEntry));
                if (originalIndex < 0 || scaBin.LocalToWorldTransforms == null || originalIndex >= scaBin.LocalToWorldTransforms.Count)
                {
                    return false;
                }
                componentsProp.Add(new ObjectProperty(newEntry));
                scaExp.WriteProperty(componentsProp);

                scaBin.LocalToWorldTransforms.Add(scaBin.LocalToWorldTransforms[originalIndex]);
                scaExp.WriteBinary(scaBin);
                return true;
            }
            return false;
        }

        private void RemoveFromStaticCollectionActors(IEnumerable<IEntry> entriesToTrash)
        {
            var itemsToTrash = entriesToTrash.OfType<ExportEntry>().ToList();
            if (itemsToTrash.Count == 0)
            {
                return;
            }

            var entriesToTrashSet = itemsToTrash.Cast<IEntry>().ToHashSet();
            foreach (var componentGroup in itemsToTrash
                         .Where(exp => exp.Parent is ExportEntry
                         {
                             ClassName: nameof(StaticMeshCollectionActor) or nameof(StaticLightCollectionActor)
                         } parent && !entriesToTrashSet.Contains(parent))
                         .GroupBy(exp => (ExportEntry)exp.Parent))
            {
                ExportEntry scaExp = componentGroup.Key;
                if (ObjectBinary.From(scaExp) is not StaticCollectionActor scaBin)
                {
                    continue;
                }

                var componentsProp = scaExp.GetProperty<ArrayProperty<ObjectProperty>>(scaBin.ComponentPropName);
                if (componentsProp == null || componentsProp.Count == 0)
                {
                    continue;
                }

                HashSet<int> componentUIndexes = [.. componentGroup.Select(exp => exp.UIndex)];
                List<int> indicesToRemove = [];
                for (int i = 0; i < componentsProp.Count; i++)
                {
                    if (componentUIndexes.Contains(componentsProp[i].Value))
                    {
                        indicesToRemove.Add(i);
                    }
                }

                if (indicesToRemove.Count == 0)
                {
                    continue;
                }

                for (int i = indicesToRemove.Count - 1; i >= 0; i--)
                {
                    int indexToRemove = indicesToRemove[i];
                    componentsProp.RemoveAt(indexToRemove);
                    if (scaBin.Components != null && indexToRemove < scaBin.Components.Count)
                    {
                        scaBin.Components.RemoveAt(indexToRemove);
                    }

                    if (scaBin.LocalToWorldTransforms != null && indexToRemove < scaBin.LocalToWorldTransforms.Count)
                    {
                        scaBin.LocalToWorldTransforms.RemoveAt(indexToRemove);
                    }
                }

                scaExp.WriteProperty(componentsProp);
                scaExp.WriteBinary(scaBin);
            }
        }

        private void ImportBinaryData() => ImportExpData(true);

        private void ImportAllData() => ImportExpData(false);

        private void ImportExpData(bool binaryOnly)
        {
            if (!TryGetSelectedExport(out ExportEntry export))
            {
                return;
            }

            OpenFileDialog d = new OpenFileDialog
            {
                Filter = "*.bin|*.bin",
                FileName = export.ObjectName.Instanced + ".bin",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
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
            }
        }

        private void ExportBinaryData() => ExportExpData(true);

        private void ExportAllData() => ExportExpData(false);

        private void ExportExpData(bool binaryOnly)
        {
            if (!TryGetSelectedExport(out ExportEntry export))
            {
                return;
            }

            SaveFileDialog d = new SaveFileDialog
            {
                Filter = "*.bin|*.bin",
                FileName = export.ObjectName.Instanced + ".bin"
            };
            if (DirectoryMemory.ShowDialog(d, InteractionOwner) == true)
            {
                File.WriteAllBytes(d.FileName, binaryOnly ? export.GetBinaryData() : export.Data);
                MessageBox.Show("Done.");
            }
        }

        private bool ExportIsSelected() => TryGetSelectedExport(out _);

        private List<IEntry> GetSelectedLinkableEntries()
        {
            if (CurrentView == CurrentViewMode.Tree)
            {
                var treeEntries = _selectedTreeItems
                    .Select(node => node.Entry)
                    .Where(entry => entry?.FileRef == Pcc)
                    .Distinct()
                    .ToList();
                if (treeEntries.Count > 0)
                {
                    return treeEntries;
                }

                return SelectedItem?.Entry is { FileRef: not null } selectedEntry && selectedEntry.FileRef == Pcc
                    ? [selectedEntry]
                    : [];
            }

            if (CurrentView is not (CurrentViewMode.Imports or CurrentViewMode.Exports))
            {
                return [];
            }

            return LeftSide_ListView.SelectedItems
                .OfType<IEntry>()
                .Where(entry => entry.FileRef == Pcc)
                .Distinct()
                .ToList();
        }

        private static bool WouldCreateLinkCycle(IEntry entry, int newLink)
        {
            if (entry is null || newLink == 0)
            {
                return false;
            }

            if (newLink == entry.UIndex)
            {
                return true;
            }

            IMEPackage pcc = entry.FileRef;
            if (pcc is null)
            {
                return false;
            }

            var visited = new HashSet<int> { entry.UIndex };
            int current = newLink;
            while (current != 0)
            {
                if (!visited.Add(current))
                {
                    return current == entry.UIndex;
                }

                IEntry currentEntry = pcc.GetEntry(current);
                if (currentEntry is null)
                {
                    break;
                }

                current = currentEntry.idxLink;
            }

            return false;
        }

        private static bool IsSelfOrDescendantOfAny(IEntry candidate, HashSet<int> ancestorUIndexes)
        {
            var visited = new HashSet<int>();
            IEntry current = candidate;
            while (current is not null && visited.Add(current.UIndex))
            {
                if (ancestorUIndexes.Contains(current.UIndex))
                {
                    return true;
                }

                current = current.Parent;
            }

            return false;
        }

        private static bool WouldCreateTreeCycle(TreeViewEntry node, TreeViewEntry proposedParent)
        {
            var visited = new HashSet<TreeViewEntry>();
            for (TreeViewEntry current = proposedParent; current is not null && visited.Add(current); current = current.Parent)
            {
                if (ReferenceEquals(current, node))
                {
                    return true;
                }
            }

            return false;
        }

        private void ChangeEntryLink(IEntry entry, int newLink)
        {
            if (entry is null || entry.idxLink == newLink)
            {
                return;
            }

            if (WouldCreateLinkCycle(entry, newLink))
            {
                throw new InvalidOperationException("Cannot link an entry under itself or one of its descendants.");
            }

            if (entry is not ExportEntry exportEntry)
            {
                entry.idxLink = newLink;
                return;
            }

            ExportEntry oldParent = exportEntry.Parent as ExportEntry;
            ExportEntry newParent = newLink > 0 ? exportEntry.FileRef.GetEntry(newLink) as ExportEntry : null;
            if (oldParent is not null || newParent is not null)
            {
                foreach (ExportEntry movedExport in KismetHelper.MoveConnectedSequenceObjects(exportEntry, oldParent, newParent))
                {
                    if (newLink < 0)
                    {
                        // MoveConnectedSequenceObjects sets idxLink to newParent?.UIndex ?? 0; preserve non-export parent links.
                        movedExport.idxLink = newLink;
                    }
                    MatineeHelper.RemoveFromParentInterpList(movedExport, oldParent);
                    MatineeHelper.AddToParentInterpList(movedExport);
                    StaticCollectionActor.SynchronizeCollectionMembership(movedExport, oldParent, newParent);
                }
            }
            else
            {
                exportEntry.idxLink = newLink;
            }
        }

        private void SynchronizeTreeParentLinks(IEnumerable<TreeViewEntry> nodes, IReadOnlyDictionary<int, TreeViewEntry> nodesByIndex)
        {
            var parentsToSort = new HashSet<TreeViewEntry>();
            bool wasSuppressingSelection = SuppressSelectionEvent;
            SuppressSelectionEvent = true;
            RequestBringIntoViewEventHandler suppressBringIntoView = static (_, args) => args.Handled = true;
            LeftSide_TreeView?.AddHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView, handledEventsToo: false);
            try
            {
                foreach (TreeViewEntry node in nodes)
                {
                    if (node.Entry is null)
                    {
                        continue;
                    }

                    // Header edits can change sort priority without changing the parent link.
                    parentsToSort.Add(node);
                    if (node.Parent is not null)
                    {
                        parentsToSort.Add(node.Parent);
                    }

                    if (node.Parent?.UIndex == node.Entry.idxLink
                        || !nodesByIndex.TryGetValue(node.Entry.idxLink, out TreeViewEntry newParent)
                        || WouldCreateTreeCycle(node, newParent))
                    {
                        continue;
                    }

                    node.Parent?.Sublinks.Remove(node);
                    node.Parent = newParent;
                    newParent.Sublinks.Add(node);
                    parentsToSort.Add(newParent);
                }

                foreach (TreeViewEntry parent in parentsToSort)
                {
                    parent.SortChildren();
                }
            }
            finally
            {
                LeftSide_TreeView?.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView);
                SuppressSelectionEvent = wasSuppressingSelection;
            }
        }

        internal async Task RestoreSelectionAfterLinkChangeAsync(List<IEntry> movedEntries)
        {
            IMEPackage package = Pcc;
            if (package is null)
            {
                return;
            }

            movedEntries = movedEntries.Where(entry => ReferenceEquals(entry?.FileRef, package)).Distinct().ToList();
            if (movedEntries.Count == 0)
            {
                return;
            }

            switch (CurrentView)
            {
                case CurrentViewMode.Tree:
                    if (AllTreeViewNodesX.Count == 0)
                    {
                        return;
                    }

                    TreeViewEntry root = AllTreeViewNodesX[0];
                    var nodes = root.FlattenTree();
                    var nodesByIndex = new Dictionary<int, TreeViewEntry>(nodes.Count);
                    foreach (TreeViewEntry node in nodes)
                    {
                        nodesByIndex[node.UIndex] = node;
                    }
                    // Package header notifications are queued. Update the model now so
                    // navigation follows the new path even before those notifications arrive.
                    SynchronizeTreeParentLinks(nodes, nodesByIndex);
                    await UpdateLiveFilterAsync(debounce: false);
                    if (!ReferenceEquals(package, Pcc) || CurrentView != CurrentViewMode.Tree
                        || AllTreeViewNodesX.Count == 0 || !ReferenceEquals(root, AllTreeViewNodesX[0]))
                    {
                        return;
                    }

                    ApplyTreeViewEditedFilter();
                    var movedNodes = movedEntries
                        .Select(entry => nodesByIndex.GetValueOrDefault(entry.UIndex))
                        .Where(node => node?.Entry is not null && ReferenceEquals(node.Entry.FileRef, package))
                        .Distinct()
                        .ToList();
                    if (movedNodes.Count == 0)
                    {
                        return;
                    }

                    TreeViewEntry primaryNode = movedNodes[0];
                    foreach (TreeViewEntry node in movedNodes)
                    {
                        node.ExpandParents();
                    }
                    SetTreeMultiSelection(movedNodes, primaryNode, updatePrimarySelection: true);

                    var selectionBehavior = Interaction.GetBehaviors(LeftSide_TreeView)
                        .OfType<NodeTreeSelectionBehavior>().FirstOrDefault();
                    if (selectionBehavior is not null)
                    {
                        // Removing the old container can clear the behavior's selection.
                        // Keep its binding and explicitly reveal even an unchanged selected node.
                        selectionBehavior.SetCurrentValue(NodeTreeSelectionBehavior.SelectedItemProperty, primaryNode);
                        await selectionBehavior.BringSelectedItemIntoViewAsync();
                    }

                    if (ReferenceEquals(package, Pcc) && CurrentView == CurrentViewMode.Tree
                        && ReferenceEquals(SelectedItem, primaryNode))
                    {
                        if (TryGetTreeViewItem(primaryNode, out TreeViewItem item))
                        {
                            item.Focus();
                            // An expanded item can be taller than the viewport. Reveal
                            // its header rather than its entire subtree after focusing.
                            FrameworkElement header = item.Template?.FindName("PART_Header", item) as FrameworkElement
                                ?? FindVisualChild<TreeViewEntryContainer>(item);
                            header?.BringIntoView();
                        }
                        else
                        {
                            LeftSide_TreeView.Focus();
                        }
                    }
                    break;
                case CurrentViewMode.Imports:
                case CurrentViewMode.Exports:
                    LeftSide_ListView.SelectedItems.Clear();
                    foreach (IEntry entry in movedEntries)
                    {
                        if (LeftSideList_ItemsSource.Contains(entry))
                        {
                            LeftSide_ListView.SelectedItems.Add(entry);
                        }
                    }

                    LeftSide_ListView.Focus();
                    Keyboard.Focus(LeftSide_ListView);
                    if (LeftSideList_ItemsSource.Contains(movedEntries[0]))
                    {
                        LeftSide_ListView.ScrollIntoView(movedEntries[0]);
                    }
                    break;
            }
        }

        private bool TryGetTreeViewItem(TreeViewEntry node, out TreeViewItem treeViewItem)
        {
            treeViewItem = null;
            if (node is null)
            {
                return false;
            }

            var nodeDynasty = new List<TreeViewEntry> { node };
            var visited = new HashSet<TreeViewEntry> { node };
            for (TreeViewEntry parent = node.Parent; parent is not null && visited.Add(parent); parent = parent.Parent)
            {
                nodeDynasty.Insert(0, parent);
            }

            ItemsControl currentParent = LeftSide_TreeView;
            foreach (TreeViewEntry currentNode in nodeDynasty)
            {
                currentParent.UpdateLayout();
                treeViewItem = currentParent.ItemContainerGenerator.ContainerFromItem(currentNode) as TreeViewItem;
                if (treeViewItem is null)
                {
                    return false;
                }

                currentParent = treeViewItem;
            }

            return treeViewItem is not null;
        }

        private async void ChangeRowLinks_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } }
                && ReferenceEquals(entry.FileRef, Pcc))
            {
                await ChangeEntryLinksAsync([entry]);
            }
        }

        private async void ChangeLinksForSelectedEntries_Click(object sender, RoutedEventArgs e) =>
            await ChangeEntryLinksAsync(GetSelectedLinkableEntries());

        private async Task ChangeEntryLinksAsync(List<IEntry> selectedEntries)
        {
            if (Pcc == null)
            {
                return;
            }

            if (selectedEntries.Count == 0)
            {
                return;
            }

            var selectedUIndexes = selectedEntries.Select(entry => entry.UIndex).ToHashSet();
            var (selectedPackageRoot, selectedEntry) = EntrySelector.GetEntryWithNoOption<IEntry>(
                this,
                Pcc,
                $"Select the new link for {selectedEntries.Count} selected entr{(selectedEntries.Count == 1 ? "y" : "ies")}.",
                entry => !IsSelfOrDescendantOfAny(entry, selectedUIndexes));
            if (!selectedPackageRoot && selectedEntry is null)
            {
                return;
            }

            int newLink = selectedPackageRoot ? 0 : selectedEntry.UIndex;
            int updatedCount = 0;
            var failedEntries = new List<EntryStringPair>();

            foreach (IEntry entry in selectedEntries.OrderBy(entry => entry.UIndex))
            {
                try
                {
                    ChangeEntryLink(entry, newLink);
                    updatedCount++;
                }
                catch (Exception ex)
                {
                    failedEntries.Add(new EntryStringPair(entry,
                        $"#{entry.UIndex} {entry.InstancedFullPath}: {ex.Message}"));
                }
            }

            RefreshView();
            LeftSide_ListView.UpdateLayout();
            ApplySelectionPreview();

            if (failedEntries.Count > 0)
            {
                string targetText = selectedPackageRoot ? "the package root" : $"#{selectedEntry.UIndex} {selectedEntry.InstancedFullPath}";
                string summary = $"Changed the link for {updatedCount} entr{(updatedCount == 1 ? "y" : "ies")} to {targetText}. Failed to update {failedEntries.Count}.";
                new ListDialog(failedEntries,
                    "Change links of selected objects",
                    summary,
                    this)
                {
                    DoubleClickEntryHandler = entryDoubleClick
                }.Show();
            }

            await RestoreSelectionAfterLinkChangeAsync(selectedEntries);
        }

        private bool PackageExportIsSelected()
        {
            TryGetSelectedEntry(out IEntry entry);
            return entry?.ClassName == "Package";
        }

        public bool CanRebuildBioWorldStreamingLevels => TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "BioWorldInfo" && exp.ObjectName == "BioWorldInfo";

        private bool ObjectReferencerIsSelected() => TryGetSelectedExport(out ExportEntry exp) && exp.ClassName == "ObjectReferencer";

        private void AddAllAssetsToReferencer() => PackageEditorExperimentsK.AddAllAssetsToReferencer(this);

        private bool ImportIsSelected() => TryGetSelectedImport(out _);

        private bool EntryIsSelected() => TryGetSelectedEntry(out _);

        private bool PackageIsLoaded() => Pcc != null;

        private bool CanSearchStringRefs() => Pcc != null && _stringRefSearchCancellationTokenSource is null;

        #endregion

        public PackageEditorWindow() : this(submitTelemetry: true) { }

        public PackageEditorWindow(bool submitTelemetry = true, bool enableRecents = true) : base("Package Editor", submitTelemetry)
        {
            _enableRecents = enableRecents;
            CurrentView = CurrentViewMode.Tree;
            LoadCommands();

            InitializeComponent();
            DataContext = this;
            ((FrameworkElement)Resources["EntryContextMenu"]).DataContext = this;

            foreach (TabItem tab in EditorTabs.Items.OfType<TabItem>())
            {
                if (tab != Intro_Tab)
                {
                    tab.Visibility = Visibility.Collapsed;
                }
            }
            Intro_Tab.IsSelected = true;

            if (enableRecents)
                RecentsController.InitRecentControl(Toolname, Recents_MenuItem, fileName => LoadFile(fileName));
            TLKManagerWPF.StaticPropertyChanged += TlkManager_StaticPropertyChanged;
            ConversationSummaryDatabase.LabelsChanged += OnConversationLabelsChanged;
            SequenceSummaryDatabase.LabelsChanged += OnSequenceLabelsChanged;
            _liveFilteringInitialized = true;
            Settings.StaticPropertyChanged += LiveFilterSettingChanged;
            Closed += (_, _) =>
            {
                _liveFilteringInitialized = false;
                CancelLiveFilter();
                Settings.StaticPropertyChanged -= LiveFilterSettingChanged;
                TLKManagerWPF.StaticPropertyChanged -= TlkManager_StaticPropertyChanged;
                ConversationSummaryDatabase.LabelsChanged -= OnConversationLabelsChanged;
                SequenceSummaryDatabase.LabelsChanged -= OnSequenceLabelsChanged;
            };
        }

        private void RegisterExportLoaderTab(TabItem tab, string name, ExportLoaderControl loader)
        {
            loader.Name = name;
            tab.Content = loader;
            ExportLoaders[loader] = tab;
            if (FindName(name) is null)
            {
                RegisterName(name, loader);
            }
        }

        /// <summary>
        /// Lazily constructs and attaches all hidden export loader tabs the first time a package is loaded,
        /// keeping empty Package Editor startup fast when opened from the main menu.
        /// </summary>
        private void EnsureExportLoadersInitialized()
        {
            if (_exportLoadersInitialized)
            {
                return;
            }

            _exportLoadersInitialized = true;

            InterpreterTab_Interpreter = new InterpreterExportLoader
            {
                NavigateToEntryCommand = (RelayCommand)NavigateToEntryCommand,
                OpenEntryInNewWindowCommand = (RelayCommand)OpenEntryInNewWindowCommand,
                UseAssetDatabaseOwnerFriendlyNames = true,
                HideHexBox = Settings.PackageEditor_HideInterpreterHexBox
            };
            InterpreterTab_Interpreter.bind(InterpreterExportLoader.SubstituteImageForHexBoxProperty, this, nameof(IsBusy));
            InterpreterTab_Interpreter.SetParentNameList(NamesList);
            InterpreterTab_Interpreter.ToggleHexbox_Button.Visibility = Visibility.Visible;
            RegisterExportLoaderTab(Interpreter_Tab, nameof(InterpreterTab_Interpreter), InterpreterTab_Interpreter);

            MetadataTab_MetadataEditor = new EntryMetadataExportLoader();
            MetadataTab_MetadataEditor.bind(EntryMetadataExportLoader.SubstituteImageForHexBoxProperty, this, nameof(IsBusy));
            RegisterExportLoaderTab(Metadata_Tab, nameof(MetadataTab_MetadataEditor), MetadataTab_MetadataEditor);

            SoundTab_Soundpanel = new Soundpanel { HostingControl = this };
            SoundTab_Soundpanel.NavigationRequested += Soundpanel_NavigationRequested;
            RegisterExportLoaderTab(Sound_Tab, nameof(SoundTab_Soundpanel), SoundTab_Soundpanel);

            CurveTab_CurveEditor = new CurveEditor();
            RegisterExportLoaderTab(CurveEditor_Tab, nameof(CurveTab_CurveEditor), CurveTab_CurveEditor);

            Curve3DTab_CurveEditor = new CurveEditor3D();
            RegisterExportLoaderTab(CurveEditor3D_Tab, nameof(Curve3DTab_CurveEditor), Curve3DTab_CurveEditor);

            FaceFXTab_Editor = new FaceFXAnimSetEditorControl();
            RegisterExportLoaderTab(FaceFXAnimSet_Tab, nameof(FaceFXTab_Editor), FaceFXTab_Editor);

            Bio2DATab_Bio2DAEditor = new Bio2DAEditorWPF();
            Bio2DATab_Bio2DAEditor.SetParentNameList(NamesList);
            RegisterExportLoaderTab(Bio2DAViewer_Tab, nameof(Bio2DATab_Bio2DAEditor), Bio2DATab_Bio2DAEditor);

            BytecodeTab_BytecodeEditor = new BytecodeEditor();
            BytecodeTab_BytecodeEditor.bind(BytecodeEditor.SubstituteImageForHexBoxProperty, this, nameof(IsBusy));
            RegisterExportLoaderTab(Bytecode_Tab, nameof(BytecodeTab_BytecodeEditor), BytecodeTab_BytecodeEditor);

            BinaryInterpreterTab_BinaryInterpreter = new BinaryInterpreterWPF
            {
                NavigateToEntryCommand = (RelayCommand)NavigateToEntryCommand,
                OpenEntryInNewWindowCommand = (RelayCommand)OpenEntryInNewWindowCommand,
                HostingControl = this
            };
            BinaryInterpreterTab_BinaryInterpreter.bind(BinaryInterpreterWPF.SubstituteImageForHexBoxProperty, this, nameof(IsBusy));
            BinaryInterpreterTab_BinaryInterpreter.SetParentNameList(NamesList);
            RegisterExportLoaderTab(BinaryInterpreter_Tab, nameof(BinaryInterpreterTab_BinaryInterpreter), BinaryInterpreterTab_BinaryInterpreter);

            EmbeddedTextureViewerTab_EmbededTextureViewer = new TextureViewerExportLoader { HostingControl = this };
            RegisterExportLoaderTab(EmbeddedTextureViewer_Tab, nameof(EmbeddedTextureViewerTab_EmbededTextureViewer), EmbeddedTextureViewerTab_EmbededTextureViewer);

            CollectionActorEditorTab_CollectionActorEditor = new CollectionActorEditorExportLoader();
            RegisterExportLoaderTab(CollectionActorEditor_Tab, nameof(CollectionActorEditorTab_CollectionActorEditor), CollectionActorEditorTab_CollectionActorEditor);

            ParticleSystemTab_ParticleSystemLoader = new ParticleSystemExportLoader();
            RegisterExportLoaderTab(ParticleSystem_Tab, nameof(ParticleSystemTab_ParticleSystemLoader), ParticleSystemTab_ParticleSystemLoader);

            ParticleModuleTab_ParticleModuleLoader = new ParticleModuleExportLoader();
            RegisterExportLoaderTab(ParticleModule_Tab, nameof(ParticleModuleTab_ParticleModuleLoader), ParticleModuleTab_ParticleModuleLoader);

            MeshRendererTab_MeshRenderer = new MeshRenderer { ShowMeshTools = true, AllowSocketEditing = true };
            RegisterExportLoaderTab(MeshRenderer_Tab, nameof(MeshRendererTab_MeshRenderer), MeshRendererTab_MeshRenderer);

            BioStageTab_BioStageEditor = new BioStageEditor();
            RegisterExportLoaderTab(BioStageEditor_Tab, nameof(BioStageTab_BioStageEditor), BioStageTab_BioStageEditor);

            MorphEditorTab_MorphEditor = new BioMorphFaceEditor();
            RegisterExportLoaderTab(MorphEditor_Tab, nameof(MorphEditorTab_MorphEditor), MorphEditorTab_MorphEditor);

            JPEXLauncherTab_JPEXLauncher = new NativeScaleformExportLoader();
            RegisterExportLoaderTab(JPEXLauncher_Tab, nameof(JPEXLauncherTab_JPEXLauncher), JPEXLauncherTab_JPEXLauncher);

            TlkEditorTab_TlkEditor = new TLKEditorExportLoader();
            RegisterExportLoaderTab(TlkEditor_Tab, nameof(TlkEditorTab_TlkEditor), TlkEditorTab_TlkEditor);

            MaterialGraphEditorTab_MaterialGraphLoader = new MaterialGraphExportLoader();
            RegisterExportLoaderTab(MaterialGraphEditor_Tab, nameof(MaterialGraphEditorTab_MaterialGraphLoader), MaterialGraphEditorTab_MaterialGraphLoader);

            MaterialEditorTab_MaterialEditorExportLoader = new LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor.MaterialEditorExportLoader
            {
                ExcludeGraphEditorMaterials = true
            };
            RegisterExportLoaderTab(MaterialEditor_Tab, nameof(MaterialEditorTab_MaterialEditorExportLoader), MaterialEditorTab_MaterialEditorExportLoader);

            MaterialViewerTab_MaterialExportLoader = new ShaderExportLoader();
            RegisterExportLoaderTab(MaterialViewer_Tab, nameof(MaterialViewerTab_MaterialExportLoader), MaterialViewerTab_MaterialExportLoader);

            ScriptTab_UnrealScriptIDE = new LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.UnrealScriptIDE();
            RegisterExportLoaderTab(Script_Tab, nameof(ScriptTab_UnrealScriptIDE), ScriptTab_UnrealScriptIDE);

            RADLauncherTab_BIKLauncher = new BIKExternalExportLoader();
            RegisterExportLoaderTab(RADLaunch_Tab, nameof(RADLauncherTab_BIKLauncher), RADLauncherTab_BIKLauncher);

            AnimNodeTab_AnimNodeLoader = new AnimNodeExportLoader
            {
                NavigateToEntryCommand = (RelayCommand)NavigateToEntryCommand
            };
            RegisterExportLoaderTab(AnimNode_Tab, nameof(AnimNodeTab_AnimNodeLoader), AnimNodeTab_AnimNodeLoader);

            ActorPreviewTab_ActorPreviewControl = new ActorPreviewControl();
            RegisterExportLoaderTab(ActorPreview_Tab, nameof(ActorPreviewTab_ActorPreviewControl), ActorPreviewTab_ActorPreviewControl);

            GesturePreviewTab_GesturePreview = new GesturePreviewExportLoader();
            RegisterExportLoaderTab(GesturePreview_Tab, nameof(GesturePreviewTab_GesturePreview), GesturePreviewTab_GesturePreview);

            AnimationsTab_AnimationPreview = new AnimationPreviewExportLoader();
            RegisterExportLoaderTab(Animations_Tab, nameof(AnimationsTab_AnimationPreview), AnimationsTab_AnimationPreview);
        }

        /// <summary>
        /// Opens an existing package object, that may have been loaded from somewhere else.
        /// </summary>
        /// <param name="package"></param>
        /// <param name="goToIndex"></param>
        /// <param name="goToEntry"></param>
        /// <param name="preserveExistingTreeUntilLoaded"></param>
        public void LoadPackage(IMEPackage package, int goToIndex = 0, string goToEntry = null,
            bool preserveExistingTreeUntilLoaded = false)
        {
            if (JPEXLauncherTab_JPEXLauncher?.CanClose() == false) return;
            if (MaterialGraphEditorTab_MaterialGraphLoader?.ConfirmLeave(null) == false) return;
            JPEXLauncherTab_JPEXLauncher?.ClearPackageDrafts();
            // Todo: Maybe prompt if there are pending changes to the current package?
            var packageFilePath = package.FilePath;
            try
            {
                preloadPackage(Path.GetFileName(packageFilePath), 0,
                    preserveExistingTreeUntilLoaded); // Package is already loaded.
                RegisterPackage(package);
                _selectedItem = null; // We change the backing data so we don't fire off a tree event since it checks if Pcc is null.
                if (goToIndex == 0 && !string.IsNullOrWhiteSpace(goToEntry))
                {
                    goToIndex = Pcc.FindEntry(goToEntry)?.UIndex ?? 0;
                }

                postloadPackage(packageFilePath, goToIndex);
                if (_enableRecents && File.Exists(packageFilePath))
                {
                    RecentsController.AddRecent(packageFilePath, false, Pcc?.Game);
                }
            }
            catch (Exception e) when (!App.IsDebug)
            {
                StatusBar_LeftMostText.Text = "Failed to load " + Path.GetFileName(packageFilePath);
                MessageBox.Show($"Error loading {Path.GetFileName(packageFilePath)}:\n{e.Message}");
                IsLoadingFile = false;
                IsBusy = false;
                IsBusyTaskbar = false;
                //throw e;
            }
        }

        public void LoadFile(string s, int goToIndex = 0, string goToEntry = null)
        {
            if (JPEXLauncherTab_JPEXLauncher?.CanClose() == false) return;
            if (MaterialGraphEditorTab_MaterialGraphLoader?.ConfirmLeave(null) == false) return;
            JPEXLauncherTab_JPEXLauncher?.ClearPackageDrafts();
            // Todo: Maybe prompt if there are pending changes to the current package?
            try
            {
                preloadPackage(Path.GetFileName(s), new FileInfo(s).Length);
                LoadMEPackage(s);
                _selectedItem = null; // We change the backing data so we don't fire off a tree event since it checks if Pcc is null.
                if (goToIndex == 0 && !string.IsNullOrWhiteSpace(goToEntry))
                {
                    goToIndex = Pcc.FindEntry(goToEntry)?.UIndex ?? 0;
                }
                postloadPackage(s, goToIndex);

                if (_enableRecents)
                {
                    RecentsController.AddRecent(s, false, Pcc?.Game);
                }
            }
            catch (Exception e) when (!App.IsDebug)
            {
                StatusBar_LeftMostText.Text = "Failed to load " + Path.GetFileName(s);
                MessageBox.Show($"Error loading {Path.GetFileName(s)}:\n{e.Message}");
                IsLoadingFile = false;
                IsBusy = false;
                IsBusyTaskbar = false;
                //throw e;
            }
        }

        /// <summary>
        /// Call once the MEPackage has been loaded and set
        /// </summary>
        private void postloadPackage(string filePath, int goToIndex = 0)
        {
            EnsureExportLoadersInitialized();
            _comparedChangedEntryIndices.Clear();
            RefreshView();
            InitStuff();
            StatusBar_LeftMostText.Text = GetStatusBarText(includeMountWarning: false);
            Title = filePath;
            InterpreterTab_Interpreter.UnloadExport();

            QueuedGotoNumber = goToIndex;

            BuildFaceFXNameCache();
            InitializeTreeView();
        }

        /// <summary>
        /// Builds the FaceFXAnimSet name cache for detecting renames.
        /// </summary>
        private void BuildFaceFXNameCache()
        {
            _faceFXAnimSetNameCache.Clear();
            if (Pcc is not null && Pcc.Game is not MEGame.ME1)
            {
                foreach (var exp in Pcc.Exports)
                {
                    if (exp.ClassName == "FaceFXAnimSet")
                    {
                        _faceFXAnimSetNameCache[exp.UIndex] = exp.ObjectName.Name;
                    }
                }
            }
        }

        /// <summary>
        /// Call this before loading an ME Package to clear the UI up and show the loading interface
        /// </summary>
        /// <param name="loadingName"></param>
        /// <param name="loadingSize"></param>
        private void preloadPackage(string loadingName, long loadingSize,
            bool preserveExistingTreeUntilLoaded = false)
        {
            EndInlineObjectNameEdit(commit: false);
            CancelLiveFilter();
            _liveFilterView = null;
            LiveFilterMatches = null;
            ApplyTreeViewEditedFilter();
            CancelEntrySearch();
            CancelStringRefSearch();
            CancelPendingStringRefNavigation();
            CloseStringRefSearchResults();
            ClearTreeMultiSelection();
            _treeSelectionAnchor = null;
            treeLoadVersion++; // Ignore completion of a previous package's background tree build.
            BusyText = $"Loading {loadingName}";
            IsBusy = true;
            IsLoadingFile = true;
            foreach (KeyValuePair<ExportLoaderControl, TabItem> entry in ExportLoaders)
            {
                entry.Value.Visibility = Visibility.Collapsed;
            }

            Metadata_Tab.Visibility = Visibility.Collapsed;
            Intro_Tab.Visibility = Visibility.Visible;
            Intro_Tab.IsSelected = true;

            if (!preserveExistingTreeUntilLoaded)
            {
                ResetTreeView();
            }
            NamesList.ClearEx();
            SelectedClassSearch = null;
            BackwardsEntries.ClearEx();
            ForwardsEntries.ClearEx();
            StatusBar_LeftMostText.Text = $"Loading {loadingName} ({FileSize.FormatSize(loadingSize)})";
            //Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle, null);
        }

        private Dictionary<int, TreeViewEntry> GetTreeNodeIndex()
        {
            if (AllTreeViewNodesX.Count == 0)
            {
                _treeNodesByIndex.Clear();
                _indexedTreeRoot = null;
                return _treeNodesByIndex;
            }

            TreeViewEntry root = AllTreeViewNodesX[0];
            if (!ReferenceEquals(_indexedTreeRoot, root))
            {
                _treeNodesByIndex.Clear();
                foreach (TreeViewEntry node in root.FlattenTree())
                {
                    _treeNodesByIndex[node.UIndex] = node;
                }
                _indexedTreeRoot = root;
            }

            return _treeNodesByIndex;
        }

        private void InitializeTreeViewBackground_Completed(Task<(List<TreeViewEntry> Roots, Dictionary<int, TreeViewEntry> Index)> prevTask)
        {
            try
            {
                var (nodes, index) = prevTask.GetAwaiter().GetResult();
                ResetTreeView();
                AllTreeViewNodesX.AddRange(nodes);
                _treeNodesByIndex = index;
                _indexedTreeRoot = nodes.Count > 0 ? nodes[0] : null;

                IsLoadingFile = false;
                if (QueuedGotoNumber != 0)
                {
                    int target = QueuedGotoNumber;
                    QueuedGotoNumber = 0;
                    BusyText = $"Navigating to {target}";
                    // Realize the tree's containers directly. Waiting for ApplicationIdle can starve
                    // indefinitely while another window (such as the Level Editor) keeps rendering.
                    LeftSide_TreeView.UpdateLayout();
                    bool navigated = GoToNumber(target);
                    if (!Settings.PackageEditor_LiveFiltering)
                    {
                        _suppressLiveFilterTextChanged = true;
                        try
                        {
                            Goto_TextBox.Text = target.ToString();
                        }
                        finally
                        {
                            _suppressLiveFilterTextChanged = false;
                        }
                    }
                    if (navigated && target > 0 && Intro_Tab.IsSelected && Interpreter_Tab.Visibility == Visibility.Visible)
                        Interpreter_Tab.IsSelected = true;
                }
            }
            catch (Exception e)
            {
                QueuedGotoNumber = 0;
                StatusBar_LeftMostText.Text = "Could not finish loading the package tree";
                Debug.WriteLine(e);
                MessageBox.Show(this, $"Could not finish loading the package tree:\n{e.Message}", "Package Editor");
            }
            finally
            {
                IsLoadingFile = false;
                IsBusy = false;
                IsBusyTaskbar = false;
            }
            ScheduleLiveFilter();
        }

        private static (List<TreeViewEntry> Roots, Dictionary<int, TreeViewEntry> Index) InitializeTreeViewBackground(
            IMEPackage package,
            ExportEntry[] exports,
            ImportEntry[] imports)
        {
            var rootEntry = new TreeViewEntry(null, Path.GetFileName(package.FilePath)) { IsExpanded = true, PackageRef = package };
            var allNodes = new List<TreeViewEntry>(1 + exports.Length + imports.Length) { rootEntry };
            var indexMap = new Dictionary<int, TreeViewEntry>(1 + exports.Length + imports.Length) { [0] = rootEntry };

            try
            {
                foreach (ExportEntry exp in exports)
                {
                    var node = new TreeViewEntry(exp);
                    allNodes.Add(node);
                    indexMap[exp.UIndex] = node;
                }

                foreach (ImportEntry imp in imports)
                {
                    var node = new TreeViewEntry(imp);
                    allNodes.Add(node);
                    indexMap[imp.UIndex] = node;
                }

                // Configure parent links safely, guarding against out-of-range or cyclic idxLink values.
                // Order: 0 = Root, [1..exports.Length] = Exports, [exports.Length+1..] = Imports
                for (int i = 1; i < allNodes.Count; i++)
                {
                    TreeViewEntry entry = allNodes[i];
                    int tvLink = entry.Entry.idxLink;
                    TreeViewEntry parent = rootEntry;
                    if (tvLink > 0 && tvLink <= exports.Length)
                    {
                        parent = allNodes[tvLink];
                    }
                    else if (tvLink < 0)
                    {
                        long importOffset = -(long)tvLink;
                        if (importOffset <= imports.Length)
                        {
                            parent = allNodes[exports.Length + (int)importOffset];
                        }
                    }

                    if (WouldCreateTreeCycle(entry, parent))
                    {
                        parent = rootEntry;
                    }

                    parent.Sublinks.Add(entry);
                    entry.Parent = parent;
                }

                foreach (TreeViewEntry node in allNodes)
                {
                    node.SortChildren(preserveSelection: false);
                }

                return ([rootEntry], indexMap);
            }
            catch
            {
                foreach (TreeViewEntry node in allNodes)
                {
                    node.Dispose();
                }

                throw;
            }
        }

        private void InitializeTreeView()
        {
            int version = ++treeLoadVersion;
            var package = Pcc;
            if (package == null)
            {
                IsLoadingFile = false;
                IsBusy = false;
                return;
            }
            IsBusy = true;
            IsLoadingFile = true;
            BusyText = "Loading " + Path.GetFileName(package.FilePath);

            // Snapshot the export and import tables on the UI thread before handing off to the background builder.
            ExportEntry[] exportsSnapshot = package.Exports.ToArray();
            ImportEntry[] importsSnapshot = package.Imports.ToArray();

            Task.Run(() => InitializeTreeViewBackground(package, exportsSnapshot, importsSnapshot))
                .ContinueWithOnUIThread(task =>
                {
                    if (version == treeLoadVersion && ReferenceEquals(Pcc, package))
                        InitializeTreeViewBackground_Completed(task);
                    else if (task.Exception is { } exception)
                        Debug.WriteLine(exception); // Observe failures from superseded loads too.
                    else if (task.IsCompletedSuccessfully)
                        foreach (var root in task.Result.Roots)
                            foreach (var node in root.FlattenTree())
                                node.Dispose(); // Discarded nodes must release their package event subscriptions.
                });
        }

        private void RefreshLeftSideList()
        {
            if (Pcc == null || CurrentView == CurrentViewMode.Tree)
            {
                return;
            }

            List<object> previousSelection = LeftSide_ListView.SelectedItems.Cast<object>().ToList();
            bool applyLiveFilter = HasActiveLiveFilterForView(CurrentView);

            IEnumerable<object> sourceItems = CurrentView switch
            {
                CurrentViewMode.Names => NamesList,
                CurrentViewMode.Imports => Pcc.Imports,
                CurrentViewMode.Exports => Pcc.Exports,
                _ => []
            };

            if (applyLiveFilter)
            {
                sourceItems = sourceItems.Where(item => LiveFilterMatches.Contains(item));
            }

            LeftSideList_ItemsSource.ReplaceAll(sourceItems);

            if (previousSelection.Count > 0 && LeftSideList_ItemsSource.Count > 0)
            {
                var visibleSet = new HashSet<object>(LeftSideList_ItemsSource);
                foreach (object item in previousSelection)
                {
                    if (visibleSet.Contains(item))
                    {
                        LeftSide_ListView.SelectedItems.Add(item);
                    }
                }
            }
        }

        /// <summary>
        /// Updates the data bindings for tree/list view and changes visibility of the tree/list view depending on what the current view mode is.
        /// </summary>
        private void RefreshView()
        {
            if (Pcc == null)
            {
                return;
            }

            EnsureExportLoadersInitialized();

            if (CurrentView == CurrentViewMode.Tree)
            {
                LeftSide_ListView.Visibility = Visibility.Collapsed;
                LeftSide_TreeView.Visibility = Visibility.Visible;
            }
            else
            {
                RefreshLeftSideList();
                LeftSide_ListView.Visibility = Visibility.Visible;
                LeftSide_TreeView.Visibility = Visibility.Collapsed;
            }
            ScheduleLiveFilter();
        }

        public void InitStuff()
        {
            if (Pcc == null)
                return;

            MetadataTab_MetadataEditor.LoadPccData(Pcc);
            RefreshNames();
            if (CurrentView != CurrentViewMode.Tree)
            {
                RefreshView(); //Tree will initialize itself in thread
            }
        }

        private void TreeView_Click(object sender, RoutedEventArgs e)
        {
            SearchHintText = "Object name";
            GotoHintText = "UIndex";
            CurrentView = CurrentViewMode.Tree;
        }

        private void NamesView_Click(object sender, RoutedEventArgs e)
        {
            SearchHintText = "Name / TLK text";
            GotoHintText = "Index";
            CurrentView = CurrentViewMode.Names;
        }

        private void ImportsView_Click(object sender, RoutedEventArgs e)
        {
            SearchHintText = "Object name";
            GotoHintText = "UIndex";
            CurrentView = CurrentViewMode.Imports;
        }

        private void ExportsView_Click(object sender, RoutedEventArgs e)
        {
            SearchHintText = "Object name";
            GotoHintText = "UIndex";
            CurrentView = CurrentViewMode.Exports;
        }

        /// <summary>
        /// Gets the selected entry uindex in the left side view.
        /// </summary>
        /// <param name="n">int that will be updated to point to the selected entry index. Will return 0 if nothing was selected (check the return value for false).</param>
        /// <returns>True if an item was selected, false if nothing was selected.</returns>
        public bool GetSelected(out int n)
        {
            n = 0;
            if (Pcc is null)
            {
                return false;
            }
            switch (CurrentView)
            {
                case CurrentViewMode.Tree when SelectedItem is TreeViewEntry selected:
                    n = selected.UIndex;
                    return true;
                case CurrentViewMode.Exports when LeftSide_ListView.SelectedItem is ExportEntry selectedExport:
                    n = selectedExport.UIndex;
                    return true;
                case CurrentViewMode.Imports when LeftSide_ListView.SelectedItem is ImportEntry selectedImport:
                    n = selectedImport.UIndex;
                    return true;
                case CurrentViewMode.Names:
                default:
                    return false;
            }
        }

        private bool TryGetSelectedEntry(out IEntry entry)
        {
            if (GetSelected(out int uIndex) && Pcc.IsEntry(uIndex))
            {
                entry = Pcc.GetEntry(uIndex);
                return true;
            }

            entry = null;
            return false;
        }

        internal bool TryGetSelectedExport([NotNullWhen(true)] out ExportEntry export)
        {
            if (GetSelected(out int uIndex) && Pcc.IsUExport(uIndex))
            {
                export = Pcc.GetUExport(uIndex);
                return true;
            }

            export = null;
            return false;
        }

        private bool TryGetSelectedImport([NotNullWhen(true)] out ImportEntry import)
        {
            if (GetSelected(out int uIndex) && Pcc.IsImport(uIndex))
            {
                import = Pcc.GetImport(uIndex);
                return true;
            }

            import = null;
            return false;
        }

        private static string GetEntryPreviewText(IEntry entry, out bool needsAsyncResolution)
        {
            return ConversationOwnerFriendlyNameResolver.GetEntryDisplayText(entry, out needsAsyncResolution) ?? string.Empty;
        }

        private void UpdateGotoPreviewForEntry(IEntry entry, string expectedGotoText)
        {
            Goto_Preview_TextBox.Text = GetEntryPreviewText(entry, out bool needsAsyncResolution);
            if (!needsAsyncResolution || entry is not ExportEntry { ClassName: "BioConversation" } convExport)
            {
                return;
            }

            IMEPackage capturedPackage = Pcc;
            _ = ConversationOwnerFriendlyNameResolver.ResolveConversationOwnerFriendlyNameAsync(convExport)
                .ContinueWith(task =>
                {
                    if (task.IsFaulted || task.IsCanceled)
                        return;

                    string resolved = task.Result;
                    if (string.IsNullOrWhiteSpace(resolved) || !Settings.Global_UseOwnerFriendlyNames)
                        return;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (ReferenceEquals(Pcc, capturedPackage)
                            && Settings.Global_UseOwnerFriendlyNames
                            && CurrentView != CurrentViewMode.Names
                            && string.Equals(Goto_TextBox.Text, expectedGotoText, StringComparison.Ordinal))
                        {
                            Goto_Preview_TextBox.Text = ConversationOwnerFriendlyNameResolver.FormatBioConversationEntryDisplayText(convExport, resolved) ?? string.Empty;
                        }
                    }));
                }, TaskScheduler.Default);
        }

        private void RefreshOwnerFriendlyNamesUI()
        {
            if (Pcc == null)
            {
                return;
            }

            if (AllTreeViewNodesX.Any)
            {
                foreach (TreeViewEntry tv in AllTreeViewNodesX[0].FlattenTree())
                {
                    tv.RefreshSubTextIfLoaded();
                }
            }

            if (CurrentView != CurrentViewMode.Names
                && !string.IsNullOrEmpty(Goto_TextBox.Text)
                && int.TryParse(Goto_TextBox.Text, out int index)
                && index != 0
                && Pcc.GetEntry(index) is IEntry entry)
            {
                UpdateGotoPreviewForEntry(entry, Goto_TextBox.Text);
            }
        }

        public override void HandleUpdate(List<PackageUpdate> updates)
        {
            ScheduleLiveFilter();
            TabItem selectedEditorTab = EditorTabs?.SelectedItem as TabItem;
            MaterialGraphEditorTab_MaterialGraphLoader?.PackageChanged(updates);

            List<PackageChange> changes = updates.ConvertAll(x => x.Change);
            if (changes.Any(x => x.HasFlag(PackageChange.Export)))
            {
                ConversationOwnerFriendlyNameResolver.InvalidatePackage(Pcc);
                ConversationSummaryDatabase.InvalidatePackage(Pcc);
            }
            if (changes.Any(x => x.HasFlag(PackageChange.Name)))
            {
                foreach (ExportLoaderControl elc in ExportLoaders.Keys)
                {
                    elc.SignalNamelistAboutToUpdate();
                }

                RefreshNames(updates.Where(x => x.Change.HasFlag(PackageChange.Name)).ToList());
                foreach (ExportLoaderControl elc in ExportLoaders.Keys)
                {
                    elc.SignalNamelistChanged();
                }
            }

            List<int> removedUIndexes = updates
                .Where(x => x.Change is PackageChange.ExportRemove or PackageChange.ImportRemove)
                .Select(x => x.Index)
                .Distinct()
                .ToList();
            if (removedUIndexes.Count > 0)
            {
                BuildFaceFXNameCache();
                bool canUpdateTreeInPlace = CurrentView == CurrentViewMode.Tree
                                            && AllTreeViewNodesX.Count > 0
                                            && removedUIndexes.All(uIdx =>
                                                (uIdx > 0 && uIdx > Pcc.ExportCount)
                                                || (uIdx < 0 && -uIdx > Pcc.ImportCount));
                if (!canUpdateTreeInPlace)
                {
                    InitializeTreeView();
                    if (CurrentView is CurrentViewMode.Imports or CurrentViewMode.Exports)
                    {
                        RefreshLeftSideList();
                    }
                    MetadataTab_MetadataEditor?.RefreshAllEntriesList(Pcc);
                    Preview();
                    return;
                }

                Dictionary<int, TreeViewEntry> removalMap = GetTreeNodeIndex();
                bool selectedWasRemoved = SelectedItem is not null && removedUIndexes.Contains(SelectedItem.UIndex);
                if (selectedWasRemoved)
                {
                    TreeViewEntry replacement = FindReplacementSelectionAfterTrash(SelectedItem, includeSelectedEntry: true, []);
                    if (replacement is not null)
                    {
                        SelectTreeNodeWithoutScrolling(replacement);
                    }
                }

                RemoveTreeNodesInPlace(removedUIndexes, removalMap);
                MetadataTab_MetadataEditor?.RefreshAllEntriesList(Pcc);
            }

            IMEPackage capturedPackage = Pcc;
            bool hasImportChanges = changes.Any(x => x.HasFlag(PackageChange.Import));
            bool hasExportNonDataChanges =
                changes.Any(x => x != PackageChange.ExportData && x.HasFlag(PackageChange.Export));
            bool hasNameEdits = changes.Any(x => x == PackageChange.NameEdit);
            bool hasSelection = GetSelected(out int selectedEntryUIndex);

            List<PackageUpdate> addedChanges = [.. updates.Where(x => x.Change.HasFlag(PackageChange.EntryAdd)).OrderBy(x => x.Index)];
            HashSet<int> headerChanges = updates.Where(x => x.Change.HasFlag(PackageChange.EntryHeader)).Select(x => x.Index).ToHashSet();

            Dictionary<int, TreeViewEntry> uindexMap = AllTreeViewNodesX.Count > 0 && (addedChanges.Count != 0 || headerChanges.Count != 0)
                ? GetTreeNodeIndex()
                : null;

            if (addedChanges.Count > 0)
            {
                MetadataTab_MetadataEditor?.RefreshAllEntriesList(Pcc);

                // Track newly added FaceFXAnimSet exports in the name cache
                if (Pcc.Game is not MEGame.ME1)
                {
                    foreach (var change in addedChanges)
                    {
                        if (change.Index > 0 && change.Index <= Pcc.ExportCount)
                        {
                            var exp = Pcc.GetUExport(change.Index);
                            if (exp.ClassName == "FaceFXAnimSet")
                            {
                                _faceFXAnimSetNameCache[exp.UIndex] = exp.ObjectName.Name;
                            }
                        }
                    }
                }

                if (uindexMap is not null)
                {
                    // Find nodes that haven't been generated and added yet
                    List<IEntry> entriesToAdd = [];
                    foreach (PackageUpdate change in addedChanges)
                    {
                        IEntry entry = Pcc.GetEntry(change.Index);
                        if (entry is not null && !uindexMap.ContainsKey(entry.UIndex))
                        {
                            entriesToAdd.Add(entry);
                        }
                    }

                    // Generate new nodes
                    var nodesToSortChildrenFor = new HashSet<TreeViewEntry>();
                    // Might have to loop a few times if it contains children before parents
                    while (entriesToAdd.Count != 0)
                    {
                        var orphans = new List<IEntry>();
                        foreach (IEntry entry in entriesToAdd)
                        {
                            if (uindexMap.TryGetValue(entry.idxLink, out TreeViewEntry parent))
                            {
                                var newEntry = new TreeViewEntry(entry) { Parent = parent };
                                parent.Sublinks.Add(newEntry);
                                nodesToSortChildrenFor.Add(parent);
                                uindexMap[entry.UIndex] = newEntry;
                            }
                            else
                            {
                                orphans.Add(entry);
                            }
                        }

                        if (orphans.Count == entriesToAdd.Count)
                        {
                            // Actual orphans
                            Debug.WriteLine("Unable to attach new items to parents.");
                            break;
                        }

                        entriesToAdd = orphans;
                    }

                    bool wasSuppressingSelection = SuppressSelectionEvent;
                    SuppressSelectionEvent = true;
                    try
                    {
                        foreach (TreeViewEntry parent in nodesToSortChildrenFor)
                        {
                            parent.SortChildren();
                        }
                    }
                    finally
                    {
                        SuppressSelectionEvent = wasSuppressingSelection;
                    }
                }
            }

            bool selectedReparentedToNonTrash = false;
            if (headerChanges.Count > 0)
            {
                // Update FaceFXAnimSet binary names when ObjectName changes via metadata editor
                if (Pcc.Game is not MEGame.ME1)
                {
                    foreach (int uIdx in headerChanges)
                    {
                        if (uIdx > 0 && uIdx <= Pcc.ExportCount)
                        {
                            var exp = Pcc.GetUExport(uIdx);
                            if (exp.ClassName == "FaceFXAnimSet" &&
                                _faceFXAnimSetNameCache.TryGetValue(uIdx, out string oldName) &&
                                oldName != exp.ObjectName.Name)
                            {
                                UpdateFaceFXAnimSetBinaryNames([exp], oldName, exp.ObjectName.Name);
                                _faceFXAnimSetNameCache[uIdx] = exp.ObjectName.Name;
                            }
                        }
                    }
                }

                if (uindexMap is not null)
                {
                    TreeViewEntry selectedParentBeforeSync = SelectedItem?.Parent;
                    var tviWithChangedHeaders = new List<TreeViewEntry>(headerChanges.Count);
                    var newlyTrashedEntries = new HashSet<IEntry>();
                    foreach (int uIdx in headerChanges)
                    {
                        if (uIdx != 0 && uindexMap.TryGetValue(uIdx, out TreeViewEntry tv) && tv.Entry is not null)
                        {
                            tv.RefreshDisplayName();
                            if (tv.Entry.IsTrash() && tv.Parent?.UIndex != tv.Entry.idxLink)
                            {
                                tv.IsExpanded = false;
                                newlyTrashedEntries.Add(tv.Entry);
                            }
                            tviWithChangedHeaders.Add(tv);
                        }
                    }

                    // If an external tool trashed the currently selected entry, move selection to a
                    // surviving non-trash sibling/ancestor before reparenting it into ME3ExplorerTrashPackage.
                    if (CurrentView == CurrentViewMode.Tree
                        && SelectedItem?.Entry is { } selectedEntry
                        && newlyTrashedEntries.Contains(selectedEntry))
                    {
                        TreeViewEntry replacement = FindReplacementSelectionAfterTrash(SelectedItem, includeSelectedEntry: true, newlyTrashedEntries);
                        if (replacement is not null)
                        {
                            SelectTreeNodeWithoutScrolling(replacement);
                            selectedParentBeforeSync = SelectedItem?.Parent;
                        }
                    }

                    SynchronizeTreeParentLinks(tviWithChangedHeaders, uindexMap);
                    selectedReparentedToNonTrash = SelectedItem is not null
                                                   && !ReferenceEquals(SelectedItem.Parent, selectedParentBeforeSync)
                                                   && !IsTrashTreeEntry(SelectedItem);
                }

                if (MetadataTab_MetadataEditor?.CurrentLoadedEntry is { } metadataEntry)
                {
                    if (headerChanges.Contains(metadataEntry.UIndex) && !MetadataTab_MetadataEditor.HexChanged)
                    {
                        switch (metadataEntry)
                        {
                            case ExportEntry exp:
                                MetadataTab_MetadataEditor.LoadExport(exp);
                                break;
                            case ImportEntry imp:
                                MetadataTab_MetadataEditor.LoadImport(imp);
                                break;
                        }
                    }
                    else
                    {
                        MetadataTab_MetadataEditor.RefreshAllEntriesList(Pcc);
                    }
                }

                if (InterpreterTab_Interpreter?.CurrentLoadedExport != null)
                {
                    InterpreterTab_Interpreter.RefreshQuickMetadataFields();
                }
            }

            if (hasNameEdits && CurrentView == CurrentViewMode.Tree && AllTreeViewNodesX.Count > 0)
            {
                // Renaming a Name table entry can change any export/import display name referencing it.
                foreach (TreeViewEntry tv in AllTreeViewNodesX[0].FlattenTree())
                {
                    tv.RefreshDisplayName();
                }
            }

            if (CurrentView == CurrentViewMode.Imports && hasImportChanges ||
                CurrentView == CurrentViewMode.Exports && hasExportNonDataChanges ||
                CurrentView == CurrentViewMode.Tree && (hasImportChanges || hasExportNonDataChanges))
            {
                if (CurrentView == CurrentViewMode.Tree && (ShowOnlyEditedTreeViewItems || HasActiveLiveFilterForView(CurrentViewMode.Tree)))
                {
                    ApplyTreeViewEditedFilter();
                }

                RefreshView();
                if (QueuedGotoNumber != 0 && GoToNumber(QueuedGotoNumber))
                {
                    QueuedGotoNumber = 0;
                }
                else if (hasSelection && this.IsForegroundWindow()
                         && (CurrentView != CurrentViewMode.Tree || selectedReparentedToNonTrash))
                {
                    GoToNumber(selectedEntryUIndex);
                }
            }

            if (CurrentView is CurrentViewMode.Exports or CurrentViewMode.Tree && hasSelection &&
                updates.Contains(new PackageUpdate(PackageChange.ExportData, selectedEntryUIndex)))
            {
                if (Pcc.GetEntry(selectedEntryUIndex) is not ExportEntry selectedExport
                    || !InterpreterTab_Interpreter.ConsumePendingPropertyWrite(selectedExport))
                {
                    Preview(true);
                }
            }

            if (selectedEditorTab is not null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (IsLoaded
                        && ReferenceEquals(Pcc, capturedPackage)
                        && (!hasSelection || (GetSelected(out int currentUIndex) && currentUIndex == selectedEntryUIndex))
                        && EditorTabs.Items.Contains(selectedEditorTab)
                        && selectedEditorTab.IsEnabled
                        && selectedEditorTab.Visibility == Visibility.Visible)
                    {
                        EditorTabs.SelectedItem = selectedEditorTab;
                    }
                }));
            }
        }

        private void TlkManager_StaticPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // TLK Manager raises reload notifications from its worker thread.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Pcc == null || NamesList.Count != Pcc.NameCount || e.PropertyName != $"{Pcc.Game}LastReloaded")
                {
                    return;
                }

                var selectedIndices = LeftSide_ListView.SelectedItems.OfType<IndexedName>()
                    .Select(name => name.Index).ToList();
                RefreshNames();
                ScheduleLiveFilter();
                if (CurrentView == CurrentViewMode.Names)
                {
                    RefreshLeftSideList();
                    foreach (int index in selectedIndices)
                    {
                        if (index < NamesList.Count && LeftSideList_ItemsSource.Contains(NamesList[index]))
                        {
                            LeftSide_ListView.SelectedItems.Add(NamesList[index]);
                        }
                    }
                }
            }));
        }

        private void RefreshNames(List<PackageUpdate> updates = null)
        {
            var tlkLookup = new NameTlkLookup(Pcc);
            if (updates == null)
            {
                //initial loading
                //we don't update the left side with this
                NamesList.ReplaceAll(Pcc.Names.Select((name, i) =>
                    tlkLookup.CreateName(i, name))); //we replaceall so we don't add one by one and trigger tons of notifications
            }
            else
            {
                //only modify the list; process NameAdd before NameEdit at the same index
                updates = [.. updates.OrderBy(x => x.Index).ThenBy(x => x.Change == PackageChange.NameAdd ? 0 : 1)];
                bool anyUpdated = false;
                foreach (PackageUpdate update in updates)
                {
                    if (update.Index < 0 || update.Index >= Pcc.NameCount)
                    {
                        continue;
                    }

                    if (update.Change == PackageChange.NameAdd) //names are 0 indexed
                    {
                        while (NamesList.Count < update.Index)
                        {
                            int fillIndex = NamesList.Count;
                            NamesList.Add(tlkLookup.CreateName(fillIndex, Pcc.Names[fillIndex]));
                        }

                        var nr = Pcc.Names[update.Index];
                        var indexedName = tlkLookup.CreateName(update.Index, nr);
                        if (update.Index < NamesList.Count)
                        {
                            NamesList[update.Index] = indexedName;
                        }
                        else
                        {
                            NamesList.Add(indexedName);
                        }

                        while (NamesList.Count > Pcc.NameCount)
                        {
                            NamesList.RemoveAt(NamesList.Count - 1);
                        }

                        anyUpdated = true;
                    }
                    else if (update.Change == PackageChange.NameEdit)
                    {
                        while (NamesList.Count <= update.Index)
                        {
                            int fillIndex = NamesList.Count;
                            NamesList.Add(tlkLookup.CreateName(fillIndex, Pcc.Names[fillIndex]));
                        }

                        IndexedName indexed = tlkLookup.CreateName(update.Index, Pcc.Names[update.Index]);
                        NamesList[update.Index] = indexed;
                        anyUpdated = true;
                    }
                }

                if (anyUpdated && CurrentView == CurrentViewMode.Names)
                {
                    RefreshLeftSideList();
                }
            }
        }

        /// <summary>
        /// Listbox selected item changed
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void LeftSide_SelectedItemChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (CurrentView == CurrentViewMode.Names)
            {
                return;
            }

            ApplySelectionPreview();
        }

        private void LeftSide_ListView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not ListBoxItem && source != null)
            {
                source = source is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            if (source is not ListBoxItem item)
            {
                return;
            }

            if (!item.IsSelected)
            {
                LeftSide_ListView.SelectedItems.Clear();
                item.IsSelected = true;
            }

            item.Focus();
        }

        private void TreeEntryContainer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Let inline buttons handle their own click without changing the row selection.
            for (DependencyObject source = e.OriginalSource as Visual; source != null && source != sender; source = VisualTreeHelper.GetParent(source))
            {
                if (source is System.Windows.Controls.Primitives.ButtonBase)
                {
                    return;
                }
            }

            if (_inlineObjectNameEditor?.IsMouseOver == true || _inlineObjectNameIndexEditor?.IsMouseOver == true)
            {
                return;
            }

            if (sender is not FrameworkElement { DataContext: TreeViewEntry clickedNode })
            {
                return;
            }

            bool ctrlPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            bool shiftPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

            if (shiftPressed && _treeSelectionAnchor is not null)
            {
                var visibleNodes = GetVisibleTreeNodes();
                int anchorIndex = visibleNodes.IndexOf(_treeSelectionAnchor);
                int clickedIndex = visibleNodes.IndexOf(clickedNode);
                if (anchorIndex >= 0 && clickedIndex >= 0)
                {
                    int start = Math.Min(anchorIndex, clickedIndex);
                    int end = Math.Max(anchorIndex, clickedIndex);
                    SetTreeMultiSelection(visibleNodes.Skip(start).Take(end - start + 1), clickedNode, updatePrimarySelection: true);
                    e.Handled = true;
                    return;
                }
            }

            if (ctrlPressed)
            {
                var newSelection = _selectedTreeItems.ToList();
                bool removedClickedNode = newSelection.Remove(clickedNode);
                if (!removedClickedNode)
                {
                    newSelection.Add(clickedNode);
                }

                TreeViewEntry primaryNode = clickedNode;
                if (newSelection.Count == 0)
                {
                    newSelection.Add(clickedNode);
                }
                else if (removedClickedNode)
                {
                    primaryNode = newSelection[0];
                }

                SetTreeMultiSelection(newSelection, primaryNode, updatePrimarySelection: true);
                e.Handled = true;
                return;
            }

            SetTreeMultiSelection([clickedNode], clickedNode, updatePrimarySelection: true);
        }

        private void RenameObject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Parent: ContextMenu contextMenu }
                || !TryGetContextMenuEntry(contextMenu, out var entry)
                || entry is null
                || contextMenu.PlacementTarget is not FrameworkElement { DataContext: TreeViewEntry node } placementTarget)
            {
                return;
            }

            BeginInlineObjectNameEdit(placementTarget, node);
        }

        private void RenameRowObject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: { } entry } node } button
                && ReferenceEquals(entry.FileRef, Pcc))
            {
                for (DependencyObject ancestor = button; ancestor != null; ancestor = VisualTreeHelper.GetParent(ancestor))
                {
                    if (ancestor is TreeViewEntryContainer row)
                    {
                        BeginInlineObjectNameEdit(row, node);
                        break;
                    }
                }
            }

            e.Handled = true;
        }

        private void BeginInlineObjectNameEdit(FrameworkElement placementTarget, TreeViewEntry node)
        {
            if (node.Entry is not { } entry || !EndInlineObjectNameEdit(commit: true))
            {
                return;
            }

            TextBlock display = FindVisualChildByName<TextBlock>(placementTarget, "ObjectNameDisplay");
            Panel editorPanel = FindVisualChildByName<Panel>(placementTarget, "ObjectNameEditorPanel");
            TextBox nameEditor = FindVisualChildByName<TextBox>(placementTarget, "ObjectNameEditor");
            IntegerUpDown indexEditor = FindVisualChildByName<IntegerUpDown>(placementTarget, "ObjectNameIndexEditor");
            if (display is null || editorPanel is null || nameEditor is null || indexEditor is null)
            {
                return;
            }

            _inlineObjectNameEditor = nameEditor;
            _inlineObjectNameIndexEditor = indexEditor;
            _inlineObjectNameEditorPanel = editorPanel;
            _inlineObjectNameDisplay = display;
            _inlineObjectNameNode = node;

            nameEditor.Text = entry.ObjectName.Name;
            indexEditor.Value = entry.ObjectName.Number > 0 ? entry.ObjectName.Number - 1 : null;
            display.Visibility = Visibility.Collapsed;
            editorPanel.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_inlineObjectNameEditor == nameEditor)
                {
                    nameEditor.Focus();
                    nameEditor.SelectAll();
                }
            }));
        }

        private void PackageEditor_CommitRenameOnOutsideClick(object sender, MouseButtonEventArgs e)
        {
            if (_inlineObjectNameEditor is null || _isEndingInlineObjectNameEdit
                || e.OriginalSource is Visual source
                && (source == _inlineObjectNameEditor || _inlineObjectNameEditor.IsAncestorOf(source)
                    || source == _inlineObjectNameIndexEditor || _inlineObjectNameIndexEditor.IsAncestorOf(source)))
            {
                return;
            }

            // Blank areas do not take keyboard focus, so commit before the click is processed.
            if (!EndInlineObjectNameEdit(commit: true))
            {
                e.Handled = true;
            }
        }

        private void PackageEditor_CommitRenameOnDeactivated(object sender, EventArgs e)
        {
            EndInlineObjectNameEdit(commit: true);
        }

        private void ObjectNameEditor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender != _inlineObjectNameEditor && sender != _inlineObjectNameIndexEditor)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = EndInlineObjectNameEdit(commit: true);
            }
            else if (e.Key == Key.Escape)
            {
                EndInlineObjectNameEdit(commit: false);
                e.Handled = true;
            }
        }

        private void ObjectNameEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_isEndingInlineObjectNameEdit)
            {
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (_inlineObjectNameEditor?.IsKeyboardFocusWithin != true
                    && _inlineObjectNameIndexEditor?.IsKeyboardFocusWithin != true)
                {
                    EndInlineObjectNameEdit(commit: true);
                }
            }));
        }

        private bool EndInlineObjectNameEdit(bool commit)
        {
            if (_inlineObjectNameEditor is null)
            {
                return true;
            }
            if (_isEndingInlineObjectNameEdit)
            {
                return false;
            }

            _isEndingInlineObjectNameEdit = true;
            try
            {
                TextBox nameEditor = _inlineObjectNameEditor;
                IntegerUpDown indexEditor = _inlineObjectNameIndexEditor;
                Panel editorPanel = _inlineObjectNameEditorPanel;
                TextBlock display = _inlineObjectNameDisplay;
                TreeViewEntry node = _inlineObjectNameNode;

                if (commit && string.IsNullOrWhiteSpace(nameEditor.Text))
                {
                    MessageBox.Show(this, "Object names cannot be empty.", "Invalid object name", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        if (_inlineObjectNameEditor == nameEditor)
                        {
                            nameEditor.Focus();
                            nameEditor.SelectAll();
                        }
                    }));
                    return false;
                }

                if (commit && !indexEditor.CommitInput())
                {
                    MessageBox.Show(this, "The object index must be a whole number from 0 to 2147483646, or empty for None.",
                        "Invalid object index", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                    {
                        if (_inlineObjectNameIndexEditor == indexEditor)
                        {
                            indexEditor.Focus();
                        }
                    }));
                    return false;
                }

                _inlineObjectNameEditor = null;
                _inlineObjectNameIndexEditor = null;
                _inlineObjectNameEditorPanel = null;
                _inlineObjectNameDisplay = null;
                _inlineObjectNameNode = null;
                editorPanel.Visibility = Visibility.Collapsed;
                display.Visibility = Visibility.Visible;

                if (commit && node?.Entry is { } entry && ReferenceEquals(entry.FileRef, Pcc))
                {
                    NameReference newName = new(nameEditor.Text.Trim(), indexEditor.Value is { } uiIndex ? uiIndex + 1 : 0);
                    if (entry.ObjectName != newName)
                    {
                        entry.ObjectName = newName;
                        node.RefreshDisplayName();
                    }
                }

                return true;
            }
            finally
            {
                _isEndingInlineObjectNameEdit = false;
            }
        }

        private static T FindVisualChildByName<T>(DependencyObject parent, string name) where T : FrameworkElement
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T element && element.Name == name)
                {
                    return element;
                }

                if (FindVisualChildByName<T>(child, name) is { } descendant)
                {
                    return descendant;
                }
            }

            return null;
        }

        private void TreeEntryContainer_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: TreeViewEntry clickedNode })
            {
                return;
            }

            if (_selectedTreeItems.Contains(clickedNode))
            {
                clickedNode.IsProgramaticallySelecting = true;
                SelectedItem = clickedNode;
                return;
            }

            SetTreeMultiSelection([clickedNode], clickedNode, updatePrimarySelection: true);
        }

        private void ApplySelectionPreview()
        {
            OnPropertyChanged(nameof(ActiveSelectedEntry));
            Preview();
        }

        private void ClearPreviewPane()
        {
            OnPropertyChanged(nameof(ActiveSelectedEntry));
            foreach (ExportLoaderControl exportLoader in ExportLoaders.Keys)
            {
                exportLoader.UnloadExport();
            }

            EditorTabs.IsEnabled = false;
            Metadata_Tab.Visibility = Visibility.Collapsed;
            MetadataTab_MetadataEditor?.ClearMetadataPane();
            Intro_Tab.Visibility = Visibility.Visible;
            Intro_Tab.IsSelected = true;
        }

        /// <summary>
        /// Prepares the right side of PackageEditorWPF for the current selected entry.
        /// This may take a moment if the data that is being loaded is large or complex.
        /// </summary>
        /// <param name="isRefresh">true if this is just a refresh of the currently-loaded export</param>
        private void Preview(bool isRefresh = false)
        {
            // Leaving the material being edited drops its edits that haven't been applied: if the user doesn't agree, it's selected again
            if (MaterialGraphEditorTab_MaterialGraphLoader?.ConfirmLeave(TryGetSelectedEntry(out IEntry next) ? next : null) == false)
            {
                int material = MaterialGraphEditorTab_MaterialGraphLoader.EditedMaterial.UIndex;
                Dispatcher.BeginInvoke(() => GoToNumber(material));
                return;
            }

            if (!TryGetSelectedEntry(out IEntry selectedEntry))
            {
                ClearPreviewPane();
                return;
            }

            EnsureExportLoadersInitialized();

            EditorTabs.IsEnabled = true;
            Metadata_Tab.Visibility = Visibility.Visible;
            Intro_Tab.Visibility = Visibility.Collapsed;
            //Debug.WriteLine("New selection: " + n);
            if (CurrentView is CurrentViewMode.Imports or CurrentViewMode.Exports or CurrentViewMode.Tree)
            {
                Interpreter_Tab.IsEnabled = selectedEntry is ExportEntry;
                if (selectedEntry is ExportEntry exportEntry)
                {
                    foreach ((ExportLoaderControl exportLoader, TabItem tab) in ExportLoaders)
                    {
                        try
                        {
                            if (exportLoader.CanParse(exportEntry))
                            {
                                exportLoader.LoadExport(exportEntry);
                                tab.Visibility = Visibility.Visible;
                            }
                            else
                            {
                                tab.Visibility = Visibility.Collapsed;
                                exportLoader.UnloadExport();
                            }
                        }
                        catch (Exception e)
                        {
                            new ExceptionHandlerDialog(e) { Owner = InteractionOwner }.ShowDialog();
                        }
                    }

                    if (Interpreter_Tab.IsSelected && exportEntry.ClassName == "Class")
                    {
                        //We are on interpreter tab, selecting class. Switch to binary interpreter as interpreter will never be useful
                        BinaryInterpreter_Tab.IsSelected = true;
                    }
                    if (Interpreter_Tab.IsSelected && Bytecode_Tab.Visibility == Visibility.Visible)
                    {
                        Bytecode_Tab.IsSelected = true;
                    }
                }
                else if (selectedEntry is ImportEntry importEntry)
                {
                    MetadataTab_MetadataEditor.LoadImport(importEntry);
                    foreach (KeyValuePair<ExportLoaderControl, TabItem> entry in ExportLoaders)
                    {
                        if (entry.Key != MetadataTab_MetadataEditor)
                        {
                            entry.Value.Visibility = Visibility.Collapsed;
                            entry.Key.UnloadExport();
                        }
                    }

                    Metadata_Tab.IsSelected = true;
                }

                //CHECK THE CURRENT TAB IS VISIBLE/ENABLED. IF NOT, CHOOSE FIRST TAB THAT IS 
                var currentTab = EditorTabs.SelectedItem as TabItem;
                if (currentTab is null || !currentTab.IsEnabled || currentTab.Visibility != Visibility.Visible)
                {
                    int index = 0;
                    while (index < EditorTabs.Items.Count)
                    {
                        if (EditorTabs.Items[index] is TabItem ti && ti.IsEnabled && ti.Visibility == Visibility.Visible)
                        {
                            EditorTabs.SelectedIndex = index;
                            break;
                        }

                        index++;
                    }
                }
            }
        }

        /// <summary>
        /// Handler for when the Goto button is clicked
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void GotoButton_Clicked(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(Goto_TextBox.Text, out int n))
            {
                GoToNumber(n);
            }
        }

        private bool CanFocusSelected() => Pcc is not null && !IsLoadingFile && !IsBusy
            && (CurrentView == CurrentViewMode.Tree
                ? SelectedItem?.Entry is not null
                : LeftSide_ListView.SelectedItem is not null);

        private async void FocusSelected()
        {
            if (!CanFocusSelected())
            {
                return;
            }

            var selectedEntry = CurrentView == CurrentViewMode.Tree
                ? SelectedItem.Entry
                : LeftSide_ListView.SelectedItem as IEntry;
            if (selectedEntry is ExportEntry
                && EditorTabs.SelectedItem is TabItem { Content: ExportLoaderControl { CurrentLoadedExport: not null } preview })
            {
                preview.FocusPreview();
            }

            if (CurrentView == CurrentViewMode.Tree)
            {
                var selectionBehavior = Interaction.GetBehaviors(LeftSide_TreeView)
                    .OfType<NodeTreeSelectionBehavior>().FirstOrDefault();
                if (selectionBehavior is not null)
                {
                    await selectionBehavior.BringSelectedItemIntoViewAsync();
                }
            }
            else
            {
                LeftSide_ListView.ScrollIntoView(LeftSide_ListView.SelectedItem);
            }
        }

        private void GoToLastExport()
        {
            if (Pcc?.Exports.LastOrDefault() is not { } lastExport)
            {
                return;
            }

            CurrentView = CurrentViewMode.Tree;
            GoToNumber(lastExport.UIndex);
        }

        private void SelectAndRevealTreeNode(TreeViewEntry node)
        {
            if (node is null)
            {
                return;
            }

            node.IsProgramaticallySelecting = true;
            if (!ReferenceEquals(SelectedItem, node))
            {
                SelectedItem = node;
                return;
            }

            BringSelectedTreeNodeIntoView();
        }

        private void SelectTreeNodeWithoutScrolling(TreeViewEntry node)
        {
            if (node is null || ReferenceEquals(SelectedItem, node))
            {
                return;
            }

            node.IsProgramaticallySelecting = true;
            node.SuppressBringIntoView = true;
            SelectedItem = node;
        }

        private static bool IsTrashTreeEntry(TreeViewEntry node)
        {
            if (node?.Entry is not { } entry)
            {
                return false;
            }

            if (entry.IsTrash())
            {
                return true;
            }

            for (TreeViewEntry ancestor = node.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (ancestor.Entry?.ObjectName.Name == UnrealPackageFile.TrashPackageName)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsElementForTrashedNode(
            DependencyObject element,
            TreeViewEntry trashedRoot,
            bool includeSelectedEntry,
            HashSet<IEntry> trashedEntries)
        {
            for (DependencyObject current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is FrameworkElement { DataContext: TreeViewEntry node })
                {
                    return (includeSelectedEntry && ReferenceEquals(node, trashedRoot))
                           || (node.Entry is not null && trashedEntries.Contains(node.Entry));
                }
            }

            return false;
        }

        private TreeViewEntry FindReplacementSelectionAfterTrash(
            TreeViewEntry trashedRoot,
            bool includeSelectedEntry,
            HashSet<IEntry> trashedEntries)
        {
            bool IsValidReplacement(TreeViewEntry candidate) =>
                candidate is not null
                && candidate.IsVisibleInTree
                && (candidate.Entry is null || (!trashedEntries.Contains(candidate.Entry) && !IsTrashTreeEntry(candidate)));

            if (!includeSelectedEntry && IsValidReplacement(trashedRoot))
            {
                return trashedRoot;
            }

            if (trashedRoot.Parent is { } parent)
            {
                IList<TreeViewEntry> siblings = parent.VisibleSublinks;
                int currentIndex = siblings.IndexOf(trashedRoot);
                if (currentIndex < 0 && !ReferenceEquals(siblings, parent.Sublinks))
                {
                    siblings = parent.Sublinks;
                    currentIndex = siblings.IndexOf(trashedRoot);
                }

                if (currentIndex >= 0)
                {
                    // Prefer the immediate next visible non-trash sibling (the item shifting into this slot).
                    if (currentIndex + 1 < siblings.Count && IsValidReplacement(siblings[currentIndex + 1]))
                    {
                        return siblings[currentIndex + 1];
                    }

                    // Otherwise prefer the immediate previous visible non-trash sibling instead of jumping past trash.
                    if (currentIndex - 1 >= 0 && IsValidReplacement(siblings[currentIndex - 1]))
                    {
                        return siblings[currentIndex - 1];
                    }

                    for (int i = currentIndex + 2; i < siblings.Count; i++)
                    {
                        if (IsValidReplacement(siblings[i]))
                        {
                            return siblings[i];
                        }
                    }

                    for (int i = currentIndex - 2; i >= 0; i--)
                    {
                        if (IsValidReplacement(siblings[i]))
                        {
                            return siblings[i];
                        }
                    }
                }
            }

            for (TreeViewEntry ancestor = trashedRoot.Parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                if (ancestor.Entry is not null && IsValidReplacement(ancestor))
                {
                    return ancestor;
                }
            }

            return AllTreeViewNodesX.Count > 0 ? AllTreeViewNodesX[0] : null;
        }

        private void RemoveTreeNodesInPlace(IEnumerable<int> removedUIndexes, Dictionary<int, TreeViewEntry> uindexMap)
        {
            if (AllTreeViewNodesX.Count == 0 || uindexMap is null)
            {
                return;
            }

            var nodesToRemove = new List<TreeViewEntry>();
            var removedSet = new HashSet<TreeViewEntry>();
            foreach (int uIdx in removedUIndexes)
            {
                if (uIdx != 0 && uindexMap.TryGetValue(uIdx, out TreeViewEntry node) && removedSet.Add(node))
                {
                    nodesToRemove.Add(node);
                }
            }

            if (nodesToRemove.Count == 0)
            {
                return;
            }

            TreeViewEntry root = AllTreeViewNodesX[0];
            var parentsToSort = new HashSet<TreeViewEntry>();
            bool wasSuppressingSelection = SuppressSelectionEvent;
            SuppressSelectionEvent = true;
            RequestBringIntoViewEventHandler suppressBringIntoView = static (_, args) => args.Handled = true;
            LeftSide_TreeView.AddHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView, handledEventsToo: false);
            try
            {
                foreach (TreeViewEntry node in nodesToRemove)
                {
                    // Reparent any surviving children before detaching the removed node.
                    foreach (TreeViewEntry child in node.Sublinks.ToList())
                    {
                        if (removedSet.Contains(child))
                        {
                            continue;
                        }

                        TreeViewEntry newParent = child.Entry is not null
                                                  && uindexMap.TryGetValue(child.Entry.idxLink, out TreeViewEntry linkedParent)
                                                  && !removedSet.Contains(linkedParent)
                                                  && !WouldCreateTreeCycle(child, linkedParent)
                            ? linkedParent
                            : root;
                        node.Sublinks.Remove(child);
                        child.Parent = newParent;
                        newParent.Sublinks.Add(child);
                        parentsToSort.Add(newParent);
                    }

                    if (node.Parent is { } parent)
                    {
                        parent.Sublinks.Remove(node);
                        if (!removedSet.Contains(parent))
                        {
                            parentsToSort.Add(parent);
                        }
                    }

                    uindexMap.Remove(node.UIndex);
                    node.IsMultiSelected = false;
                    _selectedTreeItems.Remove(node);
                    if (ReferenceEquals(_treeSelectionAnchor, node))
                    {
                        _treeSelectionAnchor = SelectedItem;
                    }

                    node.Dispose();
                }

                foreach (TreeViewEntry parent in parentsToSort)
                {
                    parent.SortChildren();
                }
            }
            finally
            {
                LeftSide_TreeView.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView);
                SuppressSelectionEvent = wasSuppressingSelection;
            }
        }

        private void SynchronizeTreeAfterTrash(IReadOnlyCollection<IEntry> trashList)
        {
            if (CurrentView != CurrentViewMode.Tree || AllTreeViewNodesX.Count == 0 || Pcc is null)
            {
                return;
            }

            Dictionary<int, TreeViewEntry> uindexMap = GetTreeNodeIndex();
            var candidatesToInspect = new HashSet<TreeViewEntry>();
            foreach (IEntry entry in trashList)
            {
                if (uindexMap.TryGetValue(entry.UIndex, out TreeViewEntry node))
                {
                    candidatesToInspect.Add(node);
                }
            }

            // Include existing trash package nodes in case RemoveTrailingTrash swapped or deleted them.
            foreach (TreeViewEntry rootChild in AllTreeViewNodesX[0].Sublinks)
            {
                if (rootChild.Entry?.ObjectName.Name == UnrealPackageFile.TrashPackageName
                    || (rootChild.Entry is not null && (!Pcc.IsEntry(rootChild.UIndex) || !ReferenceEquals(Pcc.GetEntry(rootChild.UIndex), rootChild.Entry))))
                {
                    foreach (TreeViewEntry descendant in rootChild.FlattenTree())
                    {
                        candidatesToInspect.Add(descendant);
                    }
                }
            }

            var removedUIndexes = new List<int>();
            var nodesToSync = new List<TreeViewEntry>();
            foreach (TreeViewEntry node in candidatesToInspect)
            {
                if (node.Entry is null)
                {
                    continue;
                }

                if (!Pcc.IsEntry(node.UIndex) || !ReferenceEquals(Pcc.GetEntry(node.UIndex), node.Entry))
                {
                    removedUIndexes.Add(node.UIndex);
                }
                else
                {
                    nodesToSync.Add(node);
                }
            }

            if (removedUIndexes.Count > 0)
            {
                RemoveTreeNodesInPlace(removedUIndexes, uindexMap);
            }

            // Attach any newly created entries (e.g. a newly created ME3ExplorerTrashPackage or Core.Package import).
            var newEntries = new List<IEntry>();
            for (int uIdx = Pcc.ExportCount; uIdx >= 1 && !uindexMap.ContainsKey(uIdx); uIdx--)
            {
                newEntries.Add(Pcc.GetUExport(uIdx));
            }
            for (int uIdx = -Pcc.ImportCount; uIdx <= -1 && !uindexMap.ContainsKey(uIdx); uIdx++)
            {
                newEntries.Add(Pcc.GetImport(uIdx));
            }

            RequestBringIntoViewEventHandler suppressBringIntoView = static (_, args) => args.Handled = true;
            LeftSide_TreeView.AddHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView, handledEventsToo: false);
            try
            {
                if (newEntries.Count > 0)
                {
                    var parentsToSort = new HashSet<TreeViewEntry>();
                    List<IEntry> entriesToAdd = newEntries;
                    while (entriesToAdd.Count != 0)
                    {
                        var orphans = new List<IEntry>();
                        foreach (IEntry entry in entriesToAdd)
                        {
                            if (uindexMap.TryGetValue(entry.idxLink, out TreeViewEntry parent))
                            {
                                var newNode = new TreeViewEntry(entry) { Parent = parent };
                                parent.Sublinks.Add(newNode);
                                parentsToSort.Add(parent);
                                uindexMap[entry.UIndex] = newNode;
                            }
                            else
                            {
                                orphans.Add(entry);
                            }
                        }

                        if (orphans.Count == entriesToAdd.Count)
                        {
                            break;
                        }

                        entriesToAdd = orphans;
                    }

                    bool wasSuppressingSelection = SuppressSelectionEvent;
                    SuppressSelectionEvent = true;
                    try
                    {
                        foreach (TreeViewEntry parent in parentsToSort)
                        {
                            parent.SortChildren();
                        }
                    }
                    finally
                    {
                        SuppressSelectionEvent = wasSuppressingSelection;
                    }
                }

                foreach (TreeViewEntry node in nodesToSync)
                {
                    if (node.Entry is not null)
                    {
                        if (node.Entry.IsTrash())
                        {
                            node.IsExpanded = false;
                        }
                        node.RefreshDisplayName();
                    }
                }

                if (nodesToSync.Count > 0)
                {
                    SynchronizeTreeParentLinks(nodesToSync, uindexMap);
                }

                if (ShowOnlyEditedTreeViewItems || HasActiveLiveFilterForView(CurrentViewMode.Tree))
                {
                    ApplyTreeViewEditedFilter();
                }
            }
            finally
            {
                LeftSide_TreeView.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView);
            }
        }

        private void BringSelectedTreeNodeIntoView()
        {
            if (CurrentView != CurrentViewMode.Tree)
            {
                return;
            }

            var selectionBehavior = Interaction.GetBehaviors(LeftSide_TreeView)
                .OfType<NodeTreeSelectionBehavior>().FirstOrDefault();
            if (selectionBehavior is not null)
            {
                _ = selectionBehavior.BringSelectedItemIntoViewAsync();
            }
        }

        /// <summary>
        /// Selects the entry that corresponds to the given index
        /// </summary>
        /// <param name="entryIndex">Unreal-indexed entry number</param>
        public bool GoToNumber(int entryIndex)
        {
            if (Pcc is null)
            {
                return false;
            }

            if (entryIndex == 0 && CurrentView != CurrentViewMode.Names)
            {
                return false; //PackageEditorWPF uses Unreal Indexing for entries
            }

            if (IsLoadingFile)
            {
                QueuedGotoNumber = entryIndex;
                return false;
            }

            switch (CurrentView)
            {
                case CurrentViewMode.Tree:
                    {
                        if (AllTreeViewNodesX.Count == 0)
                        {
                            QueuedGotoNumber = entryIndex;
                            return false;
                        }

                        if (GetTreeNodeIndex().TryGetValue(entryIndex, out TreeViewEntry selectNode)
                            && selectNode.Entry != null)
                        {
                            SelectAndRevealTreeNode(selectNode);
                            return true;
                        }

                        // Entry may have been added to Pcc before its queued PackageUpdate arrives.
                        if (Pcc.IsEntry(entryIndex))
                        {
                            QueuedGotoNumber = entryIndex;
                        }
                        break;
                    }
                case CurrentViewMode.Exports:
                case CurrentViewMode.Imports:
                    {
                        //Check bounds
                        var entry = Pcc.GetEntry(entryIndex);
                        if (entry != null)
                        {
                            //UI switch
                            if (CurrentView == CurrentViewMode.Exports && entry is ImportEntry)
                            {
                                CurrentView = CurrentViewMode.Imports;
                            }
                            else if (CurrentView == CurrentViewMode.Imports && entry is ExportEntry)
                            {
                                CurrentView = CurrentViewMode.Exports;
                            }

                            if (LeftSideList_ItemsSource.Contains(entry))
                            {
                                LeftSide_ListView.SelectedItem = entry;
                                LeftSide_ListView.ScrollIntoView(entry);
                                return true;
                            }
                        }

                        break;
                    }
                case CurrentViewMode.Names when entryIndex >= 0 && entryIndex < NamesList.Count:
                    //Names
                    IndexedName targetName = NamesList[entryIndex];
                    if (LeftSideList_ItemsSource.Contains(targetName))
                    {
                        LeftSide_ListView.SelectedItem = targetName;
                        LeftSide_ListView.ScrollIntoView(targetName);
                        return true;
                    }
                    break;
            }

            return false;
        }

        public bool GoToEntry(string instancedFullPath)
        {
            if (Pcc == null || instancedFullPath == null) return false;
            if (Pcc.FindEntry(instancedFullPath) is IEntry entry)
            {
                CurrentView = CurrentViewMode.Tree;
                return GoToNumber(entry.UIndex);
            }
            return false;
        }

        /// <summary>
        /// Handler for the keyup event while the Goto Textbox is focused. It will issue the Goto button function when the enter key is pressed.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Goto_TextBox_KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return && !e.IsRepeat)
            {
                GotoButton_Clicked(null, null);
            }
            else
            {
                if (Goto_TextBox.Text.Length == 0)
                {
                    Goto_Preview_TextBox.Text = "";
                    return;
                }

                if (int.TryParse(Goto_TextBox.Text, out int index))
                {
                    if (CurrentView == CurrentViewMode.Names)
                    {
                        if (index >= 0 && index < Pcc.NameCount)
                        {
                            Goto_Preview_TextBox.Text = Pcc.GetNameEntry(index);
                        }
                        else
                        {
                            Goto_Preview_TextBox.Text = "Invalid value";
                        }
                    }
                    else
                    {
                        if (index == 0)
                        {
                            Goto_Preview_TextBox.Text = "Invalid value";
                        }
                        else
                        {
                            var entry = Pcc.GetEntry(index);
                            if (entry != null)
                            {
                                UpdateGotoPreviewForEntry(entry, Goto_TextBox.Text);
                            }
                            else
                            {
                                Goto_Preview_TextBox.Text = "Index out of bounds of entry list";
                            }
                        }
                    }
                }
                else
                {
                    Goto_Preview_TextBox.Text = "Invalid value";
                }
            }
        }

        private async void SearchStringRefs()
        {
            IMEPackage searchPackage = Pcc;
            if (searchPackage == null || _stringRefSearchCancellationTokenSource is not null)
            {
                return;
            }

            string searchTerm = StringRefSearchText?.Trim();
            if (string.IsNullOrWhiteSpace(searchTerm))
            {
                return;
            }

            CancelPendingStringRefNavigation();
            CloseStringRefSearchResults();
            var cancellationTokenSource = new CancellationTokenSource();
            _stringRefSearchCancellationTokenSource = cancellationTokenSource;
            CommandManager.InvalidateRequerySuggested();
            BusyText = $"Searching string refs for '{searchTerm}'...";
            IsBusy = true;
            try
            {
                ExportEntry[] exportsSnapshot = searchPackage.Exports.ToArray();
                List<EntryStringPair> results = await Task.Run(
                    () => FindStringRefUsages(exportsSnapshot, searchTerm, cancellationTokenSource.Token),
                    cancellationTokenSource.Token);

                if (cancellationTokenSource.IsCancellationRequested
                    || !IsLoaded
                    || !ReferenceEquals(searchPackage, Pcc))
                {
                    return;
                }

                if (results.Count == 0)
                {
                    MessageBox.Show(this, $"No StringRef usages matching '{searchTerm}' were found.", "StringRef search");
                    return;
                }

                CloseStringRefSearchResults();
                var resultsDialog = new ListDialog(
                    results,
                    $"{results.Count} StringRef match{(results.Count == 1 ? string.Empty : "es")}",
                    "Double-click a result to navigate to the owning export and property.",
                    this)
                {
                    DoubleClickEntryHandler = stringRefUsageDoubleClick
                };
                _stringRefSearchResultsDialog = resultsDialog;
                resultsDialog.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_stringRefSearchResultsDialog, resultsDialog))
                    {
                        _stringRefSearchResultsDialog = null;
                    }
                };
                resultsDialog.Show();
            }
            catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
            {
                // A new package is loading or the Package Editor is closing.
            }
            catch (Exception exception)
            {
                if (IsLoaded && ReferenceEquals(searchPackage, Pcc))
                {
                    new ExceptionHandlerDialog(exception) { Owner = InteractionOwner }.ShowDialog();
                }
            }
            finally
            {
                if (ReferenceEquals(_stringRefSearchCancellationTokenSource, cancellationTokenSource))
                {
                    _stringRefSearchCancellationTokenSource = null;
                    IsBusy = false;
                    CommandManager.InvalidateRequerySuggested();
                }

                cancellationTokenSource.Dispose();
            }
        }

        private List<EntryStringPair> FindStringRefUsages(ExportEntry[] exports, string searchTerm, CancellationToken cancellationToken)
        {
            var results = new List<EntryStringPair>();
            var resolvedTextCache = new Dictionary<int, string>();
            int? exactStringRef = int.TryParse(searchTerm, out int parsedStringRef) ? parsedStringRef : null;

            foreach (ExportEntry export in exports)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CollectExportStringRefUsages(export, results, searchTerm, exactStringRef, resolvedTextCache, cancellationToken);
            }

            return results
                .OrderBy(result => result.Entry?.UIndex ?? int.MaxValue)
                .ThenBy(result => result.Message, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void CollectExportStringRefUsages(ExportEntry export, List<EntryStringPair> results,
            string searchTerm, int? exactStringRef, Dictionary<int, string> resolvedTextCache, CancellationToken cancellationToken)
        {
            try
            {
                CollectDerivedStringRefUsages(export, results, searchTerm, exactStringRef, resolvedTextCache, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Ignore exports that fail to parse so search can continue through the package.
            }

            try
            {
                CollectStringRefUsages(export.GetProperties(), export, results, searchTerm, exactStringRef, string.Empty, resolvedTextCache, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Ignore exports that fail to parse so search can continue through the package.
            }
        }

        private void CollectStringRefUsages(
            PropertyCollection props,
            ExportEntry export,
            List<EntryStringPair> results,
            string searchTerm,
            int? exactStringRef,
            string pathPrefix,
            Dictionary<int, string> resolvedTextCache,
            CancellationToken cancellationToken)
        {
            foreach (Property prop in props)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (prop)
                {
                    case StructProperty structProperty:
                        CollectStringRefUsages(structProperty.Properties, export, results, searchTerm, exactStringRef, $"{pathPrefix}{structProperty.Name}.", resolvedTextCache, cancellationToken);
                        break;
                    case ArrayProperty<StructProperty> structArray:
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            CollectStringRefUsages(structArray[i].Properties, export, results, searchTerm, exactStringRef, $"{pathPrefix}{structArray.Name}[{i}].", resolvedTextCache, cancellationToken);
                        }
                        break;
                    case ArrayProperty<StringRefProperty> stringRefArray:
                        for (int i = 0; i < stringRefArray.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            AddStringRefUsage(results, export, $"{pathPrefix}{stringRefArray.Name}[{i}] value", stringRefArray[i].Value, searchTerm, exactStringRef, resolvedTextCache);
                        }
                        break;
                    case StringRefProperty stringRefProperty:
                        AddStringRefUsage(results, export, $"{pathPrefix}{stringRefProperty.Name} value", stringRefProperty.Value, searchTerm, exactStringRef, resolvedTextCache);
                        break;
                    case IntProperty intProperty when IsStringRefIntProperty(intProperty):
                        AddStringRefUsage(results, export, $"{pathPrefix}{intProperty.Name} value", intProperty.Value, searchTerm, exactStringRef, resolvedTextCache);
                        break;
                }
            }
        }

        private void CollectDerivedStringRefUsages(
            ExportEntry export,
            List<EntryStringPair> results,
            string searchTerm,
            int? exactStringRef,
            Dictionary<int, string> resolvedTextCache,
            CancellationToken cancellationToken)
        {
            IEnumerable<int> stringRefs = export.ClassName switch
            {
                "WwiseEvent" => TryParseWwiseEventSubtitleStringRef(export.ObjectName.Name, out int stringRef) ? [stringRef] : [],
                "WwiseStream" => EnumerateEncodedSubtitleStringRefs(export.ObjectName.Name),
                "SoundNodeWave" or "SoundCue" => EnumerateEncodedSubtitleStringRefs(export.ObjectName.Instanced),
                _ => []
            };

            foreach (int stringRef in stringRefs.Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddStringRefUsage(results, export, "Header: Object Name", stringRef, searchTerm, exactStringRef, resolvedTextCache);
            }
        }

        private static bool TryParseWwiseEventSubtitleStringRef(string objectName, out int stringRef)
        {
            stringRef = 0;
            if (string.IsNullOrWhiteSpace(objectName) || !objectName.StartsWith("VO_", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string parsed = objectName[3..];
            int nextUnderscore = parsed.IndexOf('_');
            if (nextUnderscore > 0)
            {
                parsed = parsed[..nextUnderscore];
            }

            return int.TryParse(parsed, out stringRef) && stringRef > 0;
        }

        private static IEnumerable<int> EnumerateEncodedSubtitleStringRefs(string objectName)
        {
            if (string.IsNullOrWhiteSpace(objectName))
            {
                yield break;
            }

            foreach (string segment in objectName.Split('_', ','))
            {
                if (int.TryParse(segment, out int stringRef) && stringRef > 0)
                {
                    yield return stringRef;
                }
            }
        }

        private void AddStringRefUsage(
            List<EntryStringPair> results,
            ExportEntry export,
            string propertyPath,
            int stringRef,
            string searchTerm,
            int? exactStringRef,
            Dictionary<int, string> resolvedTextCache)
        {
            if (stringRef <= 0)
            {
                return;
            }

            if (exactStringRef.HasValue && stringRef != exactStringRef.Value)
            {
                return;
            }

            string resolvedText = ResolveStringRefSearchText(export, stringRef, resolvedTextCache);
            bool matches = exactStringRef.HasValue
                || !string.IsNullOrWhiteSpace(resolvedText)
                   && resolvedText.Contains(searchTerm, StringComparison.OrdinalIgnoreCase);

            if (!matches)
            {
                return;
            }

            string message = $"#{export.UIndex} {export.ObjectName.Instanced}: StringRef: {propertyPath} | {stringRef}";
            if (!string.IsNullOrWhiteSpace(resolvedText))
            {
                message += $" | {resolvedText.Replace("\r", string.Empty).Replace("\n", " ")}";
            }

            results.Add(new EntryStringPair(export, message));
        }

        private static bool IsStringRefIntProperty(IntProperty intProperty)
        {
            string propertyName = intProperty.Name.Name;
            return !string.IsNullOrWhiteSpace(propertyName)
                && (CommonStringRefPropertyNames.Contains(propertyName)
                    || propertyName.Contains("StrRef", StringComparison.OrdinalIgnoreCase)
                    || propertyName.Contains("StringRef", StringComparison.OrdinalIgnoreCase)
                    || propertyName.Contains("StringID", StringComparison.OrdinalIgnoreCase));
        }

        private static string ResolveStringRefSearchText(ExportEntry export, int stringRef, Dictionary<int, string> resolvedTextCache)
        {
            if (resolvedTextCache.TryGetValue(stringRef, out string resolvedText))
            {
                return resolvedText;
            }

            resolvedText = TLKManagerWPF.GlobalFindStrRefbyID(stringRef, export.FileRef);
            if (resolvedText == "No Data")
            {
                resolvedText = null;
            }

            resolvedTextCache[stringRef] = resolvedText;
            return resolvedText;
        }

        /// <summary>
        /// Drag/drop dragover handler for the entry list treeview
        /// </summary>
        /// <param name="dropInfo"></param>
        void IDropTarget.DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.Data is TreeViewEntry { Parent: not null })
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Highlight;
                dropInfo.Effects = DragDropEffects.Copy;
            }
            else if (dropInfo.Data is PropertyDragPayload propertyPayload
                     && dropInfo.TargetItem is TreeViewEntry { Entry: ExportEntry targetExport }
                     && InterpreterPropertyDragDropHelper.CanDropPropertyOnExport(propertyPayload, targetExport, isDebugBuild: App.IsDebug))
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Highlight;
                dropInfo.Effects = DragDropEffects.Copy;
            }
            else
            {
                dropInfo.Effects = DragDropEffects.None;
            }
        }

        /// <summary>
        /// Drop handler for the entry list treeview
        /// </summary>
        /// <param name="dropInfo"></param>
        void IDropTarget.Drop(IDropInfo dropInfo)
        {
            if (dropInfo.TargetItem is TreeViewEntry propertyTargetItem
                && propertyTargetItem.Entry is ExportEntry propertyTargetExport
                && dropInfo.Data is PropertyDragPayload propertyPayload)
            {
                int prevExportCount = Pcc?.ExportCount ?? 0;
                int prevImportCount = Pcc?.ImportCount ?? 0;
                PropertyDropResult result = InterpreterPropertyDragDropHelper.ApplyPropertyDropToExport(
                    propertyPayload,
                    propertyTargetExport,
                    App.IsDebug);

                if (!result.Success)
                {
                    if (!string.IsNullOrEmpty(result.ErrorMessage))
                    {
                        MessageBox.Show(this, result.ErrorMessage, "Property Drag & Drop", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    return;
                }

                if (Pcc != null && (Pcc.ExportCount != prevExportCount || Pcc.ImportCount != prevImportCount))
                {
                    RefreshView();
                }

                if (result.RelinkIssues.Count > 0)
                {
                    var ld = new ListDialog(
                        result.RelinkIssues,
                        "Relink report",
                        "The property was copied, but some referenced objects reported relinking issues.",
                        this)
                    { DoubleClickEntryHandler = entryDoubleClick };
                    ld.Show();
                }

                return;
            }

            if (dropInfo.TargetItem is TreeViewEntry targetItem && dropInfo.Data is TreeViewEntry sourceItem &&
                sourceItem.Parent != null)
            {
                var dragInfo = dropInfo.DragInfo;
                var sourceWindow = Window.GetWindow(dragInfo.VisualSource) as PackageEditorWindow;
                if (targetItem.Game.IsLEGame() != sourceItem.Game.IsLEGame() &&
                    !App.IsDebug &&
                    sourceItem.Entry.Game != MEGame.UDK) // allow UDK -> OT and LE)
                {
                    MessageBox.Show(
                        "Cannot port assets between Original Trilogy (OT) games and Legendary Edition (LE) games in release builds of Legendary Explorer.", "Cannot port asset", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                // 07/06/2022
                // Holding shift will allow to drag an export to another link in the same package
                // Check if the path of the target and the source is the same. If so, offer to merge instead
                var isShiftHeld = Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift);
                var isSamePackageDrop = (targetItem.Entry != null && sourceItem.Entry.FileRef == targetItem.Entry.FileRef) // entry to entry
                                        || (targetItem.PackageRef != null && sourceItem.Entry.FileRef == targetItem.PackageRef); // entry to root

                if (sourceItem == targetItem || (isSamePackageDrop && !isShiftHeld))
                {
                    return; // ignore
                }

                if (isSamePackageDrop && isShiftHeld)
                {
                    int targetUIndex = targetItem?.Entry?.UIndex ?? 0;
                    if (WouldCreateLinkCycle(sourceItem.Entry, targetUIndex))
                    {
                        MessageBox.Show(this, "Cannot link an entry under itself or one of its descendants.", "Change link");
                        return;
                    }
                    ChangeEntryLink(sourceItem.Entry, targetUIndex);
                    return;
                }

                var portingOption = TreeMergeDialog.GetMergeType(sourceWindow, this, sourceItem, targetItem, Pcc.Game, out bool rebuildMaterials);

                if (portingOption.PortingOptionChosen == EntryImporter.PortingOption.Cancel)
                {
                    return;
                }

                if (sourceItem.Entry.FileRef == null)
                {
                    return;
                }

                IEntry sourceEntry = sourceItem.Entry;
                IEntry targetLinkEntry = targetItem.Entry;

                // Load the object DB if games are different (check before mutating sourceEntry)
                string objectDBPath = AppDirectories.GetObjectDatabasePath(targetItem.Game);
                bool shouldUseDonors = portingOption.PortUsingDonors && sourceEntry.Game != targetItem.Game && sourceEntry.Game != MEGame.UDK;
                ObjectInstanceDB objectDB = null;
                if (shouldUseDonors)
                {
                    if (File.Exists(objectDBPath))
                    {
                        using FileStream fs = File.OpenRead(objectDBPath);
                        objectDB = ObjectInstanceDB.Deserialize(targetItem.Game, fs);
                    }
                    else
                    {
                        var result = MessageBox.Show("Port With Donors checkbox was selected, but no object database was found! Continue operation without donors?",
                            "No object database", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                        if (result is not MessageBoxResult.Yes)
                        {
                            return;
                        }
                    }
                }

                int originalIndex = -1;
                bool hadChanges = false;
                bool hadHeaderChanges = false;
                if (portingOption.PortingOptionChosen != EntryImporter.PortingOption.ReplaceSingular
                    && portingOption.PortingOptionChosen != EntryImporter.PortingOption.ReplaceSingularWithRelink
                    && Pcc.FindEntry(sourceEntry.InstancedFullPath) != null)
                {
                    // It's a duplicate. Adjust index temporarily for porting, as identical inbound paths would resolve to the existing entry.
                    originalIndex = sourceEntry.indexValue;
                    hadChanges = sourceEntry.EntryHasPendingChanges;
                    hadHeaderChanges = sourceEntry.HeaderChanged;
                    sourceEntry.indexValue = Pcc.GetNextIndexedName(sourceEntry.ObjectName).Number;
                }

                // To profile this, run dotTrace and attach to the process, make sure to choose option to profile via API
                //MeasureProfiler.StartCollectingData(); // Start profiling
                //var sw = new Stopwatch();
                //sw.Start();

                int numExports = Pcc.ExportCount;
                var portErrors = new List<string>();
                //Import!
                // (kept until the fork's recompile of ported materials, which reads what they were ported from through it, is done)
                var portCache = new PackageCache();
                bool recompiling = false;
                try
                {
                    bool forkRecompiles = LE3MaterialRecompiler.CanRecompile(Pcc.Game, out _);
                    using var rop = new RelinkerOptionsPackage
                    {
                        ErrorOccurredCallback = portErrors.Add,
                        // (they're rebuilt below, which reports what can't be: upstream's graph rebuild, then the fork's recompile)
                        ForceAllowMaterialPorting = rebuildMaterials || forkRecompiles,
                        IsCrossGame = sourceEntry.Game != targetItem.Game && sourceEntry.Game != MEGame.UDK,
                        Cache = portCache,
                        TargetGameDonorDB = objectDB,
                        ImportExportDependencies = portingOption.PortingOptionChosen is EntryImporter.PortingOption.CloneAllDependencies
                            or EntryImporter.PortingOption.ReplaceSingularWithRelink,
                        GenerateImportsForGlobalFiles = portingOption.PortGlobalsAsImports,
                        PortImportsMemorySafe = portingOption.PortExportsMemorySafe,
                        PortExportsAsImportsWhenPossible = portingOption.PortExportsAsImportsWhenPossible,
                    };

                    if (portingOption.PortingOptionChosen is not EntryImporter.PortingOption.ReplaceSingular
                        and not EntryImporter.PortingOption.ReplaceSingularWithRelink)
                    {
                        MapParentSequenceToDestination(sourceEntry, targetLinkEntry, rop);
                    }

                    var relinkResults = EntryImporter.ImportAndRelinkEntries(portingOption.PortingOptionChosen, sourceEntry, Pcc,
                        targetLinkEntry, true, rop, out IEntry newEntry);

                    if (newEntry is ExportEntry importedExport
                        && portingOption.PortingOptionChosen is not EntryImporter.PortingOption.ReplaceSingular
                            and not EntryImporter.PortingOption.ReplaceSingularWithRelink)
                    {
                        SynchronizeImportedSequenceObjects(sourceEntry, targetLinkEntry, importedExport, rop);
                    }

                    if (sourceEntry is ExportEntry { ClassName: "BioEvtSysTrackGesture" } sourceGestureTrack
                        && newEntry is ExportEntry destinationGestureTrack)
                    {
                        relinkResults.AddRange(MatineeHelper.CloneGestureTrackAnimSets(sourceGestureTrack, destinationGestureTrack, rop));
                    }

                    if (originalIndex >= 0)
                    {
                        //index was temporarily adjusted for porting. restore state
                        sourceEntry.indexValue = originalIndex;
                        sourceEntry.HeaderChanged = hadHeaderChanges;
                        sourceEntry.EntryHasPendingChanges = hadChanges;
                        originalIndex = -1;
                    }

                    var importedEntries = Pcc.Exports.Skip(numExports).Cast<IEntry>().ToList();
                    if (portingOption.MoveDlcModTexturesToCurrentDlcTfc)
                    {
                        var portedTextures = importedEntries
                            .OfType<ExportEntry>()
                            .Where(export => export.IsTexture())
                            .ToList();
                        if (newEntry is ExportEntry newTexture
                            && newTexture.IsTexture()
                            && !portedTextures.Contains(newTexture))
                        {
                            portedTextures.Add(newTexture);
                        }

                        var textureMoveSummary = PackageEditorExperimentsScottina.MoveDlcModTextureReferencesToCurrentDlcTfc(Pcc, portedTextures);
                        relinkResults.AddRange(textureMoveSummary.Failures.Select(failure => new EntryStringPair(failure)));
                    }

                    TryAddToPersistentLevel(importedEntries);
                    TryAddToStreamingLevelsList(importedEntries);

                    if (portingOption.PortingOptionChosen is not EntryImporter.PortingOption.ReplaceSingular
                        and not EntryImporter.PortingOption.ReplaceSingularWithRelink
                        && newEntry != null
                        && ShouldAddToInterpList(newEntry))
                    {
                        AddToInterpList(newEntry);
                    }

                    if (targetLinkEntry is ExportEntry targetLink && newEntry is ExportEntry newExp
                        && StaticCollectionActor.IsCompatibleComponent(targetLink, newExp))
                    {
                        System.Numerics.Matrix4x4? transform = null;
                        if (sourceEntry is ExportEntry sourceExport && sourceExport.Parent is ExportEntry sourceLink)
                        {
                            if (StaticCollectionActor.IsStaticCollectionActor(sourceLink)
                                && ObjectBinary.From(sourceLink) is StaticCollectionActor sourceCollectionBin)
                            {
                                int sourceIndex = sourceCollectionBin.Components.IndexOf(sourceExport.UIndex);
                                if (sourceIndex >= 0 && sourceIndex < sourceCollectionBin.LocalToWorldTransforms.Count)
                                {
                                    transform = sourceCollectionBin.LocalToWorldTransforms[sourceIndex];
                                }
                            }
                            else if (!sourceLink.IsDefaultObject && !sourceLink.IsClass && sourceLink.IsA("Actor"))
                            {
                                transform = ActorUtils.GetLocalToWorld(sourceLink);
                            }
                        }

                        StaticCollectionActor.AddComponent(targetLink, newExp, transform);
                    }

                    //sw.Stop();
                    //MessageBox.Show($"Took {sw.ElapsedMilliseconds}ms");
                    //MeasureProfiler.SaveData(); // End profiling
                    string rebuilt = "";
                    // Materials upstream's rebuild left without shaders (for a reason other than a cancel), for the fork's recompile to try
                    var fallback = new HashSet<ExportEntry>();
                    bool rebuildRan = false;
                    // (what the port made, and what Replace data replaced)
                    var made = Pcc.Exports.Skip(numExports).ToList();
                    if (portingOption.PortingOptionChosen is EntryImporter.PortingOption.ReplaceSingular or EntryImporter.PortingOption.ReplaceSingularWithRelink &&
                        targetLinkEntry is ExportEntry replaced)
                        made.Add(replaced);
                    if (rebuildMaterials && CrossGameMaterialRebuild.Find(Pcc, rop, made) is { } rebuild)
                    {
                        using (rebuild)
                        {
                            rebuildRan = true;
                            string stopped = "stopped";
                            try
                            {
                                if (rebuild.Outcomes.Count < rebuild.Count && !ShaderBuildDialog.Run(this, "Rebuilding ported materials", rebuild.RunAsync))
                                    stopped = "was cancelled";
                            }
                            catch (Exception error) when (error is not OutOfMemoryException)
                            {
                                relinkResults.Add(new EntryStringPair($"Rebuilding ported materials stopped: {error.Message}"));
                            }
                            bool cancelled = stopped == "was cancelled";
                            string Fallback(ExportEntry ported)
                            {
                                if (!forkRecompiles || ported.ClassName == "Terrain") return "";
                                fallback.Add(ported);
                                return " LEX's shader-recovery recompile tries it next.";
                            }
                            foreach (var (ported, problem) in rebuild.Outcomes.Where(o => o.Problem != null))
                            {
                                bool cancelledHere = cancelled && problem.Contains("cancelled", StringComparison.Ordinal);
                                relinkResults.Add(new EntryStringPair(ported, $"Shaders not rebuilt: {ported.InstancedFullPath}: {problem}{(cancelledHere ? "" : Fallback(ported))}"));
                            }
                            var unreached = rebuild.Unreached.ToList();
                            foreach (var ported in unreached)
                                relinkResults.Add(new EntryStringPair(ported, $"Shaders not rebuilt: {ported.InstancedFullPath}: the rebuild {stopped} before reaching it.{(cancelled ? "" : Fallback(ported))}"));
                            int done = rebuild.Outcomes.Count(o => o.Problem == null), left = unreached.Count;
                            rebuilt = $"\n\nRebuilt the shaders of {done} of the {rebuild.Count} materials, instances and terrains ported from {sourceEntry.Game}." +
                                      (left == 0 ? "" : $" {left} {(left == 1 ? "wasn't" : "weren't")} reached: the rebuild {stopped}.");
                        }
                    }
                    relinkResults.InsertRange(0, portErrors.Select(message => new EntryStringPair(message)));
                    if (relinkResults.Count > 0)
                    {
                        var ld = new ListDialog(relinkResults, "Relink report",
                            "The following items reported relinking issues." + rebuilt, this)
                        { DoubleClickEntryHandler = entryDoubleClick };
                        ld.Show();
                    }
                    else if (rebuilt.Length > 0)
                    {
                        MessageBox.Show(this, "Items have been ported and relinked with no reported issues." + rebuilt, "Port");
                    }

                    RefreshView();
                    if (newEntry != null)
                    {
                        GoToNumber(newEntry.UIndex);
                    }

                    // The fork's recompile (shader recovery from the source game's shipped shaders): the fallback for what upstream's rebuild couldn't
                    // do, and the whole job for cross-game ports it doesn't cover (other than between LE games of different families)
                    if (rop.IsCrossGame && (!rebuildRan || fallback.Count > 0))
                    {
                        var portedMaterials = rebuildRan ? fallback.ToList() : importedEntries.OfType<ExportEntry>().ToList();
                        if (!rebuildRan && newEntry is ExportEntry replacedExport && !portedMaterials.Contains(replacedExport)) portedMaterials.Add(replacedExport);
                        // Ported exports back to what they were ported from (imports the source only referenced resolved to their exports):
                        // a stripped graph is recovered from the source game's shaders
                        var portedFrom = LE3MaterialRecompiler.PortedSources(rop);
                        // Destination-game donors that came with their shaders are already this game's materials
                        portedMaterials = portedMaterials.Where(m => LE3MaterialRecompiler.NeedsRecompileAfterPort(m, portedFrom.GetValueOrDefault(m))).ToList();
                        recompiling = RecompilePortedMaterials(portedMaterials, sourceEntry.Game, portedFrom, portCache);
                    }
                }
                finally
                {
                    if (originalIndex >= 0)
                    {
                        sourceEntry.indexValue = originalIndex;
                        sourceEntry.HeaderChanged = hadHeaderChanges;
                        sourceEntry.EntryHasPendingChanges = hadChanges;
                    }
                    if (!recompiling)
                    {
                        portCache.Dispose();
                    }
                }
            }
        }

        /// <summary>
        /// Materials ported from another game keep that game's shader map, which this game can't use, so it draws the default
        /// (checkerboard) material in their place. Recompiles them for this package's game and installs the shaders in its
        /// SeekFreeShaderCache, setting the usage flags the package draws them with first.
        /// </summary>
        /// <returns>Whether a recompile was started, which disposes <paramref name="whenDone"/> when it ends.</returns>
        private bool RecompilePortedMaterials(List<ExportEntry> portedExports, MEGame sourceGame, IReadOnlyDictionary<ExportEntry, ExportEntry> portedFrom,
            IDisposable whenDone) =>
            RecompileMaterials(portedExports, sourceGame, "ported material", portedFrom, whenDone);

        /// <summary>
        /// Recompiles <paramref name="exports"/>' Materials, DecalMaterials and static-permutation MaterialInstances for this package's game
        /// in the background, installing their shaders in its SeekFreeShaderCache, and reports each one.
        /// </summary>
        /// <param name="sourceGame">The game they were ported from, if they were: LE1/LE2 materials keep static lighting on by default.</param>
        /// <param name="noun">What to call them in messages ("ported material", "material").</param>
        /// <param name="portedFrom">For ported materials, the export each came from (whose shipped shaders a stripped graph is recovered from).</param>
        /// <param name="whenDone">Disposed when the recompile ends, if one is started (what <paramref name="portedFrom"/>'s exports are read through).</param>
        /// <returns>Whether a recompile was started.</returns>
        public bool RecompileMaterials(IEnumerable<ExportEntry> exports, MEGame? sourceGame, string noun, IReadOnlyDictionary<ExportEntry, ExportEntry> portedFrom = null,
            IDisposable whenDone = null)
        {
            var materials = exports.Where(e => !e.IsDefaultObject && (e.ClassName is "Material" or "DecalMaterial" ||
                e.IsA("MaterialInstance") && e.GetProperty<BoolProperty>("bHasStaticPermutationResource")?.Value == true)).Distinct().ToList();
            if (materials.Count == 0) return false;
            IMEPackage package = Pcc;
            if (!LE3MaterialRecompiler.CanRecompile(package.Game, out string reason))
            {
                new ListDialog(materials.Select(m => new EntryStringPair(m, $"{m.InstancedFullPath}: no {package.Game} shaders")),
                    "Ported materials need shaders",
                    $"{materials.Count} {noun}{(materials.Count == 1 ? " has" : "s have")} no {package.Game} shaders, so the game will draw the default material in {(materials.Count == 1 ? "its" : "their")} place. {reason}",
                    this) { DoubleClickEntryHandler = entryDoubleClick }.Show();
                return false;
            }

            IsBusy = true;
            BusyText = $"Recompiling {materials.Count} {noun}{(materials.Count == 1 ? "" : "s")} for {package.Game}...";
            var progress = new Progress<string>(text => BusyText = text);
            Task.Run(() =>
            {
                var recompiler = new LE3MaterialRecompiler();
                var scanned = recompiler.ScanUses(package);
                // LE1 and LE2 materials are used with static lighting unless they say otherwise; LE3's aren't. Keep what the
                // material meant in its own game, so it can still go on a lightmapped mesh here.
                bool staticLightingByDefault = sourceGame is MEGame.LE1 or MEGame.LE2 or MEGame.ME1 or MEGame.ME2;
                IEnumerable<LE3MaterialUsage> Uses(ExportEntry baseMaterial)
                {
                    var uses = scanned.TryGetValue(baseMaterial, out var found) ? found.ToList() : [];
                    if (staticLightingByDefault && baseMaterial.GetProperty<BoolProperty>("bUsedWithStaticLighting") == null &&
                        baseMaterial.GetProperty<EnumProperty>("LightingModel")?.Value.Name != "MLM_Unlit")
                        uses.AddRange(LE3MaterialUsageAdvisor.LightmappedStaticMesh(simpleLightMaps: false));
                    return uses;
                }
                return recompiler.Recompile(materials, Uses, progress, sourceOf: m => portedFrom != null && portedFrom.TryGetValue(m, out var from) ? from : null);
            }).ContinueWithOnUIThread(task =>
            {
                if (ReferenceEquals(Pcc, package))
                {
                    IsBusy = false;
                }
                whenDone?.Dispose();
                if (!IsLoaded)
                {
                    return;
                }
                if (task.Exception is { } exception)
                {
                    MessageBox.Show(this, $"Recompiling the {noun}s failed:\n{exception.Flatten().InnerException?.Message}", "Material recompile", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                if (task.IsCanceled)
                {
                    return;
                }
                var outcomes = task.Result;
                int failed = outcomes.Count(o => !o.Success);
                new ListDialog(outcomes.OrderBy(o => o.Success).Select(o => new EntryStringPair(o.Material, o.ToString())),
                    "Material recompile report",
                    failed == 0
                        ? $"Recompiled {outcomes.Count} {noun}{(outcomes.Count == 1 ? "" : "s")} for {package.Game} and added their shaders to this package's SeekFreeShaderCache."
                        : $"{failed} of {outcomes.Count} {noun}{(outcomes.Count == 1 ? "" : "s")} couldn't be recompiled for {package.Game}; the game draws the default material in their place.",
                    this) { DoubleClickEntryHandler = entryDoubleClick }.Show();
            });
            return true;
        }

        private async Task FindNextObjectByClassAsync(string searchClass, bool reverse)
        {
            if (Pcc == null || string.IsNullOrWhiteSpace(searchClass))
            {
                return;
            }

            IMEPackage package = Pcc;
            CurrentViewMode view = CurrentView;
            CancellationTokenSource searchCancellation = TryBeginEntrySearch();
            if (searchCancellation is null)
            {
                return;
            }

            CancellationToken cancellationToken = searchCancellation.Token;

            void LoopFunc(ref int integer, int count)
            {
                if (reverse)
                {
                    integer--;
                }
                else
                {
                    integer++;
                }

                if (integer < 0)
                {
                    integer = count - 1;
                }
                else if (integer >= count)
                {
                    integer = 0;
                }
            }

            try
            {
                if (view == CurrentViewMode.Tree)
                {
                    TreeViewEntry selectedNode = SelectedItem;
                    TreeViewEntry matchingNode = await FindNextTreeNodeAsync(
                        selectedNode,
                        reverse,
                        node => node.Entry?.ClassName == searchClass
                            && node.IsVisibleInTree
                            && MatchesLiveFilterForView(node.Entry, CurrentViewMode.Tree),
                        package,
                        view,
                        cancellationToken);
                    if (matchingNode is not null)
                    {
                        SelectAndRevealTreeNode(matchingNode);
                    }

                    return;
                }
                else if (view is CurrentViewMode.Exports or CurrentViewMode.Imports)
                {
                    int count = LeftSideList_ItemsSource.Count;
                    if (count == 0)
                    {
                        return;
                    }
                    int index = LeftSide_ListView.SelectedIndex;
                    LoopFunc(ref index, count);
                    var batchTime = Stopwatch.StartNew();
                    for (int numSearched = 0;
                         numSearched < count;
                         LoopFunc(ref index, count), numSearched++)
                    {
                        if (LeftSideList_ItemsSource.Count != count
                            || !await ContinueEntrySearchAsync(numSearched, batchTime, package, view, cancellationToken))
                        {
                            return;
                        }

                        if (LeftSideList_ItemsSource[index] is IEntry entry && entry.ClassName == searchClass)
                        {
                            LeftSide_ListView.SelectedIndex = index;
                            LeftSide_ListView.ScrollIntoView(entry);
                            return;
                        }
                    }
                }
            }
            finally
            {
                EndEntrySearch(searchCancellation);
            }
        }

        private async void FindObjectByClass_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedClassSearch))
            {
                await SelectClassSearchAsync(runSearchAfterSelection: true);
                return;
            }

            await FindNextObjectByClassAsync(SelectedClassSearch, Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
        }

        private async void FindPreviousObjectByClass_Click(object sender, RoutedEventArgs e)
        {
            ClassSearch_SplitButton.IsOpen = false;
            if (Pcc == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedClassSearch)
                && !await SelectClassSearchAsync(runSearchAfterSelection: false))
            {
                return;
            }

            await FindNextObjectByClassAsync(SelectedClassSearch, reverse: true);
        }

        private void FindAllClassInstances_Click(object sender, RoutedEventArgs e)
        {
            ClassSearch_SplitButton.IsOpen = false;
            FindAllInstancesOfClass();
        }

        private async void SelectedClass_TextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            await SelectClassSearchAsync(runSearchAfterSelection: true);
        }

        private async Task<bool> SelectClassSearchAsync(bool runSearchAfterSelection)
        {
            if (!TrySelectClassSearch("Select a class to find."))
            {
                return false;
            }

            string chosenClass = SelectedClassSearch;
            if (runSearchAfterSelection)
            {
                await FindNextObjectByClassAsync(chosenClass, Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
            }

            return true;
        }

        private bool TrySelectClassSearch(string prompt)
        {
            if (Pcc == null)
            {
                return false;
            }

            IEnumerable<string> classNames = CurrentView switch
            {
                CurrentViewMode.Imports => Pcc.Imports.Select(x => x.ClassName),
                CurrentViewMode.Tree => Pcc.Exports.Select(x => x.ClassName).Concat(Pcc.Imports.Select(x => x.ClassName)),
                _ => Pcc.Exports.Select(x => x.ClassName)
            };
            var classes = classNames
                .NonNull()
                .Distinct()
                .OrderBy(p => p)
                .ToList();
            if (classes.Count == 0)
            {
                return false;
            }

            string chosenClass = StringSelectorDialog.GetValue(
                this,
                prompt,
                "Class selector",
                classes,
                string.IsNullOrWhiteSpace(SelectedClassSearch) ? classes.FirstOrDefault() : SelectedClassSearch);
            if (string.IsNullOrWhiteSpace(chosenClass))
            {
                return false;
            }

            SelectedClassSearch = chosenClass;
            return true;
        }

        /// <summary>
        /// Click handler for the search button.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void SearchButton_Clicked(object sender, RoutedEventArgs e)
        {
            await SearchAsync(Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
        }

        /// <summary>
        /// Key handler for the search box. This listens for the enter key.
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void Searchbox_OnKeyUpHandler(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return)
            {
                await SearchAsync(Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift));
            }
        }

        /// <summary>
        /// Finds the next entry matching the object name and optional Metadata object index.
        /// </summary>
        private async Task SearchAsync(bool reverseSearch)
        {
            if (Pcc == null)
            {
                return;
            }

            IMEPackage package = Pcc;
            CurrentViewMode view = CurrentView;
            int start = LeftSide_ListView.SelectedIndex;
            string searchTerm = Search_TextBox.Text.Trim();
            string uiIndexText = view == CurrentViewMode.Names ? string.Empty : ObjectUiIndex_TextBox.Text.Trim();
            int? uiIndex = null;
            if (uiIndexText.Length > 0)
            {
                if (!int.TryParse(uiIndexText, out int parsedUiIndex) || parsedUiIndex < 0)
                    return;
                uiIndex = parsedUiIndex;
            }
            if (searchTerm.Length == 0 && !uiIndex.HasValue)
                return;

            // If live filtering is enabled and waiting on its typing debounce, apply it now
            // so Enter searches the current filtered view instead of getting shifted 250ms later.
            if (Settings.PackageEditor_LiveFiltering && _liveFilterCancellation is not null)
            {
                await UpdateLiveFilterAsync(debounce: false);
                if (!ReferenceEquals(Pcc, package) || CurrentView != view)
                {
                    return;
                }

                start = LeftSide_ListView.SelectedIndex;
            }

            CancellationTokenSource searchCancellation = TryBeginEntrySearch();
            if (searchCancellation is null)
            {
                return;
            }

            CancellationToken cancellationToken = searchCancellation.Token;
            bool searchTermMayMatchSuffix = searchTerm.Length > 0 && SearchTermMayMatchNumericSuffix(searchTerm);

            void LoopFunc(ref int integer, int count)
            {
                if (reverseSearch)
                {
                    integer--;
                }
                else
                {
                    integer++;
                }

                if (integer < 0)
                {
                    integer = count - 1;
                }
                else if (integer >= count)
                {
                    integer = 0;
                }
            }

            try
            {
                if (view == CurrentViewMode.Names)
                {
                    int count = LeftSideList_ItemsSource.Count;
                    if (count == 0)
                    {
                        return;
                    }
                    LoopFunc(ref start, count);
                    var batchTime = Stopwatch.StartNew();
                    for (int i = start, numSearched = 0;
                         numSearched < count;
                         LoopFunc(ref i, count), numSearched++)
                    {
                        if (LeftSideList_ItemsSource.Count != count
                            || !await ContinueEntrySearchAsync(numSearched, batchTime, package, view, cancellationToken))
                        {
                            return;
                        }

                        if (LeftSideList_ItemsSource[i] is IndexedName indexedName
                            && NameTlkLookup.MatchesSearch(indexedName, searchTerm))
                        {
                            LeftSide_ListView.SelectedIndex = i;
                            LeftSide_ListView.ScrollIntoView(indexedName);
                            return;
                        }
                    }
                }

                if (view is CurrentViewMode.Imports or CurrentViewMode.Exports)
                {
                    int count = LeftSideList_ItemsSource.Count;
                    if (count == 0)
                    {
                        return;
                    }
                    LoopFunc(ref start, count);
                    var batchTime = Stopwatch.StartNew();
                    for (int i = start, numSearched = 0;
                         numSearched < count;
                         LoopFunc(ref i, count), numSearched++)
                    {
                        if (LeftSideList_ItemsSource.Count != count
                            || !await ContinueEntrySearchAsync(numSearched, batchTime, package, view, cancellationToken))
                        {
                            return;
                        }

                        if (LeftSideList_ItemsSource[i] is IEntry entry
                            && (!uiIndex.HasValue || MatchesObjectUiIndex(entry, uiIndex.Value))
                            && (searchTerm.Length == 0 || MatchesObjectName(entry.ObjectName, searchTerm, searchTermMayMatchSuffix)))
                        {
                            LeftSide_ListView.SelectedIndex = i;
                            LeftSide_ListView.ScrollIntoView(entry);
                            return;
                        }
                    }
                }

                if (view == CurrentViewMode.Tree && AllTreeViewNodesX.Count > 0)
                {
                    TreeViewEntry selectedNode = SelectedItem;
                    TreeViewEntry matchingNode = await FindNextTreeNodeAsync(
                        selectedNode,
                        reverseSearch,
                        node => node.Entry != null
                            && node.IsVisibleInTree
                            && MatchesLiveFilterForView(node.Entry, CurrentViewMode.Tree)
                            && (!uiIndex.HasValue || MatchesObjectUiIndex(node.Entry, uiIndex.Value))
                            && (searchTerm.Length == 0 || MatchesObjectName(node.Entry.ObjectName, searchTerm, searchTermMayMatchSuffix)),
                        package,
                        view,
                        cancellationToken);
                    if (matchingNode is not null)
                    {
                        SelectAndRevealTreeNode(matchingNode);
                    }

                    return;
                }
            }
            finally
            {
                EndEntrySearch(searchCancellation);
            }
        }

        private static bool MatchesObjectUiIndex(IEntry entry, int uiIndex) =>
            entry.ObjectName.Number == uiIndex;

        internal static bool SearchTermMayMatchNumericSuffix(string searchTerm)
        {
            foreach (char c in searchTerm)
            {
                if (c == '_' || (c >= '0' && c <= '9'))
                {
                    return true;
                }
            }

            return false;
        }

        internal static bool MatchesObjectName(NameReference objectName, string searchTerm, bool searchTermMayMatchSuffix)
        {
            string baseName = objectName.Name;
            if (baseName is null)
            {
                return false;
            }

            if (baseName.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (objectName.Number <= 0 || !searchTermMayMatchSuffix)
            {
                return false;
            }

            int instancedLength = objectName.GetInstancedLength();
            if (instancedLength < searchTerm.Length)
            {
                return false;
            }

            if (instancedLength <= 256)
            {
                Span<char> buffer = stackalloc char[instancedLength];
                baseName.AsSpan().CopyTo(buffer);
                buffer[baseName.Length] = '_';
                if (((uint)(objectName.Number - 1)).TryFormat(buffer[(baseName.Length + 1)..], out int written))
                {
                    return buffer[..(baseName.Length + 1 + written)].Contains(searchTerm.AsSpan(), StringComparison.OrdinalIgnoreCase);
                }
            }

            return objectName.Instanced.Contains(searchTerm, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSupportedDroppedPackageFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return false;
            }

            string ext = Path.GetExtension(path);
            return ext.Equals(".u", StringComparison.OrdinalIgnoreCase)
                   || ext.Equals(".upk", StringComparison.OrdinalIgnoreCase)
                   || ext.Equals(".pcc", StringComparison.OrdinalIgnoreCase)
                   || ext.Equals(".sfm", StringComparison.OrdinalIgnoreCase)
                   || ext.Equals(".xxx", StringComparison.OrdinalIgnoreCase)
                   || ext.Equals(".udk", StringComparison.OrdinalIgnoreCase);
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
                    && IsSupportedDroppedPackageFile(files[0]))
                {
                    LoadFile(files[0]);
                }
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files
                    || !IsSupportedDroppedPackageFile(files[0]))
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                }
            }
        }

        private void TouchComfyMode_Clicked(object sender, RoutedEventArgs e)
        {
            Settings.PackageEditor_TouchComfyMode = !Settings.PackageEditor_TouchComfyMode;
            TouchComfySettings.ModeSwitched();
        }

        private void ShowImpExpPrefix_Clicked(object sender, RoutedEventArgs e)
        {
            Settings.PackageEditor_ShowImpExpPrefix =
                !Settings.PackageEditor_ShowImpExpPrefix;
            if (Enumerable.Any(AllTreeViewNodesX))
            {
                AllTreeViewNodesX[0].FlattenTree().ForEach(x => x.RefreshDisplayName());
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Draft checks precede WPFBase's Closing handlers, which remove bindings and tear the window down once it lets it close.
            if (ExportLoaders.Keys.Any(loader => !loader.CanClose()) || MaterialGraphEditorTab_MaterialGraphLoader?.ConfirmLeave(null) == false)
            {
                e.Cancel = true;
                LegendaryExplorer.MainWindow.LEXMainWindow.IsAllowedToClose = false;
                return;
            }
            base.OnClosing(e);
        }

        private void PackageEditorWPF_Closing(object sender, CancelEventArgs e)
        {
            if (!e.Cancel)
            {
                EndInlineObjectNameEdit(commit: false);
                CancelLiveFilter();
                CancelEntrySearch();
                CancelStringRefSearch();
                CancelPendingStringRefNavigation();
                CloseStringRefSearchResults();
                treeLoadVersion++;
                SoundTab_Soundpanel?.FreeAudioResources();
                foreach (ExportLoaderControl el in ExportLoaders.Keys)
                {
                    el.Dispose(); //Remove hosted winforms references
                }

                LeftSideList_ItemsSource.ClearEx();
                ResetTreeView();
                RecentsController?.Dispose();
            }
        }

        private void CancelStringRefSearch()
        {
            CancellationTokenSource cancellationTokenSource = _stringRefSearchCancellationTokenSource;
            _stringRefSearchCancellationTokenSource = null;
            cancellationTokenSource?.Cancel();
            CommandManager.InvalidateRequerySuggested();
        }

        private void CloseStringRefSearchResults()
        {
            ListDialog resultsDialog = _stringRefSearchResultsDialog;
            _stringRefSearchResultsDialog = null;
            if (resultsDialog?.IsLoaded == true)
            {
                resultsDialog.Close();
            }
        }

        private void ResetTreeView()
        {
            EndInlineObjectNameEdit(commit: false);
            _expansionBeforeLiveFilter = null;
            _treeNodesByIndex.Clear();
            _indexedTreeRoot = null;
            ClearTreeMultiSelection();
            _treeSelectionAnchor = null;
            if (AllTreeViewNodesX.Count > 0)
            {
                foreach (TreeViewEntry tv in AllTreeViewNodesX[0].FlattenTree())
                {
                    tv.Dispose();
                }
            }
            AllTreeViewNodesX.ClearEx();
        }

        private TreeViewScrollState? CaptureTreeViewScrollState()
        {
            if (CurrentView != CurrentViewMode.Tree)
            {
                return null;
            }

            var scrollViewer = FindVisualChild<ScrollViewer>(LeftSide_TreeView);
            return scrollViewer is null
                ? null
                : new TreeViewScrollState(scrollViewer.HorizontalOffset, scrollViewer.VerticalOffset);
        }

        private void RestoreTreeViewViewport(
            TreeViewScrollState? scrollState,
            bool restoreFocus = true,
            bool focusSelectedContainerIfVisible = false)
        {
            if (scrollState is not { } state || CurrentView != CurrentViewMode.Tree)
            {
                return;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                if (!IsLoaded || CurrentView != CurrentViewMode.Tree)
                {
                    return;
                }

                ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>(LeftSide_TreeView);
                if (scrollViewer is not null)
                {
                    scrollViewer.ScrollToHorizontalOffset(state.HorizontalOffset);
                    scrollViewer.ScrollToVerticalOffset(state.VerticalOffset);
                }

                if (!restoreFocus)
                {
                    return;
                }

                RequestBringIntoViewEventHandler suppressBringIntoView = static (_, args) => args.Handled = true;
                LeftSide_TreeView.AddHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView, handledEventsToo: false);
                try
                {
                    if (focusSelectedContainerIfVisible
                        && SelectedItem is { } selectedNode
                        && TryGetTreeViewItem(selectedNode, out TreeViewItem selectedContainer)
                        && IsTreeViewItemVisibleInViewport(selectedContainer, scrollViewer))
                    {
                        selectedContainer.Focus();
                        Keyboard.Focus(selectedContainer);
                    }
                    else
                    {
                        LeftSide_TreeView.Focus();
                        Keyboard.Focus(LeftSide_TreeView);
                    }
                }
                finally
                {
                    LeftSide_TreeView.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView);
                }
            }));
        }

        private bool IsTreeViewItemVisibleInViewport(TreeViewItem item, ScrollViewer scrollViewer)
        {
            if (item is null || !item.IsLoaded)
            {
                return false;
            }

            FrameworkElement header = item.Template?.FindName("PART_Header", item) as FrameworkElement ?? item;
            FrameworkElement viewport = scrollViewer?.Template?.FindName("PART_ScrollContentPresenter", scrollViewer) as FrameworkElement
                                        ?? (FrameworkElement)scrollViewer
                                        ?? LeftSide_TreeView;
            if (viewport is null || viewport.ActualHeight <= 0 || header.ActualHeight <= 0 || !viewport.IsAncestorOf(header))
            {
                return false;
            }

            Point topLeft = header.TranslatePoint(new Point(0, 0), viewport);
            return topLeft.Y >= -0.5 && topLeft.Y + header.ActualHeight <= viewport.ActualHeight + 0.5;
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

        private void OpenIn_Clicked(object sender, RoutedEventArgs e)
        {
            var myValue = (string)((MenuItem)sender).Tag;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,
                new Action(() => OpenInAfterMenuClosed(myValue)));
        }

        private void OpenInAfterMenuClosed(string myValue)
        {
            if (Pcc is null)
            {
                return;
            }

            // Each tool gets this window's package, not its file path: a package from an SFAR or memory has no file that leads to it
            switch (myValue)
            {
                case "AnimationImporter":
                    var animationImporter = new AnimationImporterExporter.AnimationImporterExporterWindow();
                    ShowAndActivateTool(animationImporter);
                    animationImporter.LoadPackage(Pcc);
                    break;
                case "DialogueEditor":
                    var dialogueEditor = new DialogueEditorWindow();
                    ShowAndActivateTool(dialogueEditor);
                    dialogueEditor.LoadPackage(Pcc);
                    break;
                case "FaceFXEditor":
                    var facefxEditor = new FaceFXEditor.FaceFXEditorWindow();
                    ShowAndActivateTool(facefxEditor);
                    facefxEditor.LoadPackage(Pcc);
                    break;
                case "InterpEditor":
                    var interpEditor = new InterpEditor.InterpEditorWindow();
                    ShowAndActivateTool(interpEditor);
                    interpEditor.LoadPackage(Pcc);
                    break;
                case "LevelEditor":
                    ShowAndActivateTool(new LevelEditor.LevelEditor(Pcc));
                    break;
                case "MaterialEditor":
                    MaterialEditorWindow.Open(Pcc);
                    break;
                case "VfxCreator":
                    ShowAndActivateTool(Tools.VfxCreator.UI.VfxCreatorWindow.OpenStandalone(Pcc, owner: this));
                    break;
                case "Meshplorer":
                    var meshplorer = new MeshplorerWindow();
                    ShowAndActivateTool(meshplorer);
                    meshplorer.LoadPackage(Pcc);
                    break;
                case "PathfindingEditor":
                    ShowAndActivateTool(new PathfindingEditor.PathfindingEditorWindow(Pcc));
                    break;
                case "SequenceEditor":
                    ShowAndActivateTool(new Sequence_Editor.SequenceEditorWPF(Pcc));
                    break;
                case "SoundplorerWPF":
                    var soundplorer = new Soundplorer.SoundplorerWPF();
                    ShowAndActivateTool(soundplorer);
                    soundplorer.LoadPackage(Pcc);
                    break;
                case "WwiseEditor":
                    var wwiseEditor = new WwiseEditor.WwiseEditorWindow();
                    ShowAndActivateTool(wwiseEditor);
                    wwiseEditor.LoadPackage(Pcc);
                    break;
            }
        }

        private void MatchMaterialsToSkeletalMesh_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement { DataContext: var dataContext } } })
            {
                MatchMaterialsToSkeletalMesh();
                return;
            }

            ExportEntry export = dataContext switch
            {
                ExportEntry exportEntry => exportEntry,
                TreeViewEntry { Entry: ExportEntry exportEntry } => exportEntry,
                _ => null
            };

            if (export is null)
            {
                MatchMaterialsToSkeletalMesh();
                return;
            }

            if (!InterpreterExportLoader.CanMatchMaterialsToSkeletalMesh(export))
            {
                MessageBox.Show(this,
                    "This action only works on SkeletalMeshComponent exports.",
                    "Match MaterialInstanceConstants to SkeletalMesh",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            InterpreterExportLoader.MatchMaterialsToSkeletalMesh(this, export);
            if (ReferenceEquals(export, SelectedItem?.Entry) || GetSelected(out int selectedIndex) && selectedIndex == export.UIndex)
            {
                Preview(true);
            }
        }

        private void RestoreMaterialFromAssetDatabase_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry export = null;
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuExport(contextMenu, out var contextExport))
            {
                export = contextExport;
            }
            else
            {
                TryGetSelectedExport(out export);
            }

            if (!CanRestoreMaterialFromAssetDatabase(export))
            {
                MessageBox.Show(this,
                    "This action only works on Material and MaterialInstanceConstant exports.",
                    "Restore from Asset Database material",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            PackageEditorExperimentsScottina.RestoreMaterialFromChosenAssetDatabase(this, export, () =>
            {
                if (ReferenceEquals(export, SelectedItem?.Entry) || GetSelected(out int selectedIndex) && selectedIndex == export.UIndex)
                {
                    Preview(true);
                }
            });
        }

        private void AddMissingTexturesToInstancesMap_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry export = null;
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuExport(contextMenu, out var contextExport))
            {
                export = contextExport;
            }
            else
            {
                TryGetSelectedExport(out export);
            }

            if (!CanAddMissingTexturesToInstancesMap(export))
            {
                MessageBox.Show(this,
                    "This action only works on TheWorld.PersistentLevel.",
                    "Add missing textures to TextureToInstancesMap",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            IMEPackage targetPcc = Pcc;
            IsBusy = true;
            BusyText = "Adding missing textures to TextureToInstancesMap...";
            Task.Run(() => LevelTools.AddMissingTexturesToInstancesMap(targetPcc, TieredPackageCache.GetGlobalPackageCache(targetPcc.Game))).ContinueWithOnUIThread(task =>
            {
                if (ReferenceEquals(Pcc, targetPcc))
                {
                    IsBusy = false;
                }

                if (!IsLoaded)
                {
                    return;
                }

                if (task.Exception is not null)
                {
                    MessageBox.Show(this,
                        "Error adding missing textures to TextureToInstancesMap:\n" + task.Exception.FlattenException(),
                        "Add missing textures to TextureToInstancesMap",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                if (task.IsCanceled || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                if (ReferenceEquals(export, SelectedItem?.Entry) || GetSelected(out int selectedIndex) && selectedIndex == export.UIndex)
                {
                    Preview(true);
                }

                int addedCount = task.Result;
                MessageBox.Show(this,
                    addedCount > 0
                        ? $"Added {addedCount} missing texture entr{(addedCount == 1 ? "y" : "ies")} to PersistentLevel.TextureToInstancesMap."
                        : "No missing streamed textures were found to add to PersistentLevel.TextureToInstancesMap.",
                    "Add missing textures to TextureToInstancesMap",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            });
        }

        /// <summary>
        /// Upgrade to Actor: makes the selected collection member (a StaticMeshComponent or light component of a StaticMeshCollectionActor or
        /// StaticLightCollectionActor) the actor it was cooked from, as the Level Editor's Upgrade to Actor does on commit (CollectionMemberUpgrade)
        /// </summary>
        private void UpgradeToActor_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry export = null;
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuExport(contextMenu, out var contextExport))
            {
                export = contextExport;
            }
            else
            {
                TryGetSelectedExport(out export);
            }
            if (export is null || !Tools.LevelEditor.CollectionMemberUpgrade.IsCollectionMember(export))
            {
                MessageBox.Show(this, "Select a member of a StaticMeshCollectionActor or StaticLightCollectionActor.", "Upgrade to Actor",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ExportEntry actor;
            try
            {
                using var cache = new PackageCache();
                actor = Tools.LevelEditor.CollectionMemberUpgrade.UpgradeInPackage(export, cache);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"{export.ObjectName.Instanced} couldn't be upgraded to an actor:\n\n{error.Message}", "Upgrade to Actor",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            GoToNumber(actor.UIndex);
        }

        private List<ExportEntry> GetBlockingVolumeTargetsForContextMenu(ContextMenu contextMenu)
        {
            if (Pcc is null || CurrentView != CurrentViewMode.Tree)
            {
                return [];
            }

            ExportEntry clickedExport = null;
            if (contextMenu is not null)
            {
                TryGetContextMenuExport(contextMenu, out clickedExport);
            }

            var selectedExports = GetSelectedLinkableEntries()
                .OfType<ExportEntry>()
                .ToList();

            IEnumerable<ExportEntry> candidates;
            if (clickedExport is not null && !selectedExports.Contains(clickedExport))
            {
                candidates = [clickedExport];
            }
            else if (selectedExports.Count > 0)
            {
                candidates = selectedExports;
            }
            else if (clickedExport is not null)
            {
                candidates = [clickedExport];
            }
            else
            {
                return [];
            }

            return Tools.LevelEditor.ActorVolumeGenerator.FilterAndDeduplicateExports(candidates);
        }

        private async void GenerateBlockingVolume_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc is null)
            {
                return;
            }

            var contextMenu = sender is MenuItem { Parent: ContextMenu menu } ? menu : null;
            List<ExportEntry> targets = GetBlockingVolumeTargetsForContextMenu(contextMenu);
            if (targets.Count == 0)
            {
                MessageBox.Show(this,
                    "Select a Legendary Edition actor or mesh component (Pawn, SFXStuntActor, StaticMeshActor, InterpActor, SkeletalMeshActor, or StaticMeshComponent) inside a Level.",
                    "Generate Blocking Volume",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            IMEPackage targetPcc = Pcc;
            IsBusy = true;
            BusyText = targets.Count == 1
                ? $"Generating BlockingVolume for {targets[0].ObjectName.Instanced}..."
                : $"Generating BlockingVolumes for {targets.Count} selections...";

            var created = new List<ExportEntry>(targets.Count);
            var failures = new List<string>();
            try
            {
                await Task.Yield();
                if (!ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                using var cache = new PackageCache();
                foreach (ExportEntry target in targets)
                {
                    try
                    {
                        ExportEntry volume = Tools.LevelEditor.ActorVolumeGenerator.CreateBlockingVolumeInPackage(target, cache);
                        created.Add(volume);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        failures.Add($"{target.ObjectName.Instanced}: {error.Message}");
                    }
                }
            }
            finally
            {
                if (ReferenceEquals(Pcc, targetPcc))
                {
                    IsBusy = false;
                }
            }

            if (created.Count > 0)
            {
                GoToNumber(created[0].UIndex);
            }

            if (failures.Count > 0)
            {
                string summary = created.Count > 0
                    ? $"Generated {created.Count} BlockingVolume(s), but skipped {failures.Count} selection(s):\n\n{string.Join("\n", failures.Take(10))}"
                    : $"Could not generate BlockingVolume:\n\n{string.Join("\n", failures.Take(10))}";
                MessageBox.Show(this, summary, "Generate Blocking Volume", MessageBoxButton.OK,
                    created.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Error);
            }
        }

        private List<ExportEntry> GetStaticMeshCollisionTargetsForContextMenu(ContextMenu contextMenu)
        {
            if (Pcc is null || CurrentView is not (CurrentViewMode.Tree or CurrentViewMode.Exports))
            {
                return [];
            }

            ExportEntry clickedExport = null;
            if (contextMenu is not null)
            {
                TryGetContextMenuExport(contextMenu, out clickedExport);
            }

            List<ExportEntry> selectedExports = CurrentView == CurrentViewMode.Tree
                ? GetSelectedLinkableEntries().OfType<ExportEntry>().ToList()
                : (TryGetSelectedExport(out ExportEntry selExp) ? [selExp] : []);

            IEnumerable<ExportEntry> candidates;
            if (clickedExport is not null && !selectedExports.Contains(clickedExport))
            {
                candidates = [clickedExport];
            }
            else if (selectedExports.Count > 0)
            {
                candidates = selectedExports;
            }
            else if (clickedExport is not null)
            {
                candidates = [clickedExport];
            }
            else
            {
                return [];
            }

            var result = new List<ExportEntry>();
            var seen = new HashSet<int>();
            foreach (ExportEntry exp in candidates)
            {
                if (StaticMeshCollisionHelper.IsSupportedStaticMeshExport(exp) && seen.Add(exp.UIndex))
                {
                    result.Add(exp);
                }
            }
            return result;
        }

        private async void GenerateStaticMeshCollision_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc is null)
            {
                return;
            }

            var contextMenu = sender is MenuItem { Parent: ContextMenu menu } ? menu : null;
            List<ExportEntry> targets = GetStaticMeshCollisionTargetsForContextMenu(contextMenu);
            if (targets.Count == 0)
            {
                return;
            }

            var dialog = new GenerateStaticMeshCollisionDialog(this, targets);
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            IMEPackage targetPcc = Pcc;
            StaticMeshCollisionMode mode = dialog.SelectedMode;
            int maxHulls = dialog.MaxHulls;

            IsBusy = true;
            BusyText = targets.Count == 1
                ? $"Generating collision for {targets[0].ObjectName.Instanced}..."
                : $"Generating collision for {targets.Count} static meshes...";

            var succeeded = new List<(ExportEntry Export, StaticMeshCollisionGenerationResult Result)>(targets.Count);
            var failures = new List<string>();
            try
            {
                await Task.Yield();
                if (!ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                using var cache = new PackageCache();
                foreach (ExportEntry target in targets)
                {
                    try
                    {
                        var result = StaticMeshCollisionHelper.GenerateCollision(target, mode, maxHulls, cache);
                        succeeded.Add((target, result));
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        failures.Add($"{target.ObjectName.Instanced}: {error.Message}");
                    }
                }
            }
            finally
            {
                if (ReferenceEquals(Pcc, targetPcc))
                {
                    IsBusy = false;
                }
            }

            if (!ReferenceEquals(Pcc, targetPcc))
            {
                return;
            }

            if (succeeded.Count > 0)
            {
                if (AllTreeViewNodesX.Count > 0)
                {
                    Dictionary<int, TreeViewEntry> nodeMap = GetTreeNodeIndex();
                    foreach (var (exp, _) in succeeded)
                    {
                        if (nodeMap.TryGetValue(exp.UIndex, out TreeViewEntry node))
                        {
                            node.RefreshSubText();
                        }
                    }
                }

                if (TryGetSelectedExport(out ExportEntry currentSelected)
                    && succeeded.Any(s => ReferenceEquals(s.Export, currentSelected)))
                {
                    Preview(isRefresh: true);
                }
            }

            if (failures.Count > 0)
            {
                string summary = succeeded.Count > 0
                    ? $"Generated collision for {succeeded.Count} static mesh(es), but skipped {failures.Count}:\n\n{string.Join("\n", failures.Take(10))}"
                    : $"Could not generate collision:\n\n{string.Join("\n", failures.Take(10))}";
                MessageBox.Show(this, summary, "Generate Collision", MessageBoxButton.OK,
                    succeeded.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Error);
            }
        }

        private void StripLightmap_Click(object sender, RoutedEventArgs e)
        {
            ExportEntry export = null;
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuExport(contextMenu, out var contextExport))
            {
                export = contextExport;
            }
            else
            {
                TryGetSelectedExport(out export);
            }

            if (!CanStripLightmap(export))
            {
                MessageBox.Show(this,
                    "This action only works on StaticMeshComponent exports.",
                    "Strip LightMap",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            PackageEditorExperimentsM.StripLightmap(export);
            if (ReferenceEquals(export, SelectedItem?.Entry) || GetSelected(out int selectedIndex) && selectedIndex == export.UIndex)
            {
                Preview(true);
            }
        }

        private void CopyFullPath_Click(object sender, RoutedEventArgs e)
        {
            IEntry entry = null;
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuEntry(contextMenu, out var contextEntry))
            {
                entry = contextEntry;
            }
            else
            {
                TryGetSelectedEntry(out entry);
            }

            if (entry is not null)
            {
                try
                {
                    Clipboard.SetText(entry.InstancedFullPath);
                }
                catch
                {
                    // Ignore transient clipboard lock errors.
                }
            }
        }

        private void CopyObjectName_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Parent: ContextMenu contextMenu } && TryGetContextMenuEntry(contextMenu, out var entry))
            {
                try
                {
                    Clipboard.SetText(entry.ObjectName.Instanced);
                }
                catch
                {
                    // Ignore transient clipboard lock errors.
                }
            }
        }

        private void EntryContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu contextMenu)
            {
                return;
            }

            var changeLinksMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "ChangeLinksForSelectedEntries"));

            var matchMicMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "MatchMaterialsToSkeletalMesh"));
            var restoreMaterialMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "RestoreMaterialFromAssetDatabase"));
            var addMissingTexturesMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "AddMissingTexturesToInstancesMap"));
            var stripLightmapMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "StripLightmap"));
            var stripShadowmapMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "StripShadowmap"));
            var copyObjectNameMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "CopyObjectName"));
            var copyFullPathMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "CopyFullPath"));
            var renameObjectMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "RenameObject"));
            var editConversationLabelMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "EditConversationLabel"));
            var editSequenceLabelMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "EditSequenceLabel"));
            var goToWwiseStreamMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "GoToWwiseStream"));
            var goToWwiseEventMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "GoToWwiseEvent"));
            var editWwiseAudioMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "EditWwiseAudioSettings"));
            var createStopWwiseEventMenuItem = contextMenu.Items
                .OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, "CreateStopWwiseEvent"));
            if (changeLinksMenuItem is null && matchMicMenuItem is null && restoreMaterialMenuItem is null && addMissingTexturesMenuItem is null && stripLightmapMenuItem is null && stripShadowmapMenuItem is null && copyObjectNameMenuItem is null && copyFullPathMenuItem is null && renameObjectMenuItem is null && goToWwiseStreamMenuItem is null && goToWwiseEventMenuItem is null && editWwiseAudioMenuItem is null && createStopWwiseEventMenuItem is null)
            {
                return;
            }

            bool hasEntry = TryGetContextMenuEntry(contextMenu, out var entry);
            ExportEntry export = entry as ExportEntry;
            bool hasExport = export is not null;

            if (renameObjectMenuItem is not null)
            {
                renameObjectMenuItem.Visibility = CurrentView == CurrentViewMode.Tree && hasEntry
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            bool hasConversationTarget = hasEntry && ConversationLabelService.TryResolveConversationName(entry, out _);
            if (editConversationLabelMenuItem is not null)
            {
                editConversationLabelMenuItem.Visibility = hasConversationTarget
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (editSequenceLabelMenuItem is not null)
            {
                editSequenceLabelMenuItem.Visibility = hasEntry && !hasConversationTarget && SequenceLabelService.TryResolveSequenceEntry(entry, out _)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (changeLinksMenuItem is not null)
            {
                changeLinksMenuItem.Visibility = GetSelectedLinkableEntries().Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (copyFullPathMenuItem is not null)
            {
                copyFullPathMenuItem.Visibility = hasEntry
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (copyObjectNameMenuItem is not null)
            {
                copyObjectNameMenuItem.Visibility = hasEntry
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (matchMicMenuItem is not null)
            {
                matchMicMenuItem.Visibility = hasExport && InterpreterExportLoader.CanMatchMaterialsToSkeletalMesh(export)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (restoreMaterialMenuItem is not null)
            {
                restoreMaterialMenuItem.Visibility = hasExport && CanRestoreMaterialFromAssetDatabase(export)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (addMissingTexturesMenuItem is not null)
            {
                addMissingTexturesMenuItem.Visibility = hasExport && CanAddMissingTexturesToInstancesMap(export)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (stripLightmapMenuItem is not null)
            {
                stripLightmapMenuItem.Visibility = hasExport && CanStripLightmap(export)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (stripShadowmapMenuItem is not null)
            {
                stripShadowmapMenuItem.Visibility = hasExport && CanStripShadowmap(export)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "FindMeshesExcludingLight")) is { } findExcludingMeshesItem)
            {
                if (hasExport && InterpreterLightGuidHelper.IsLightExclusionLookupTarget(export))
                {
                    findExcludingMeshesItem.Header = export.ClassName == nameof(StaticLightCollectionActor)
                        ? "Find meshes that exclude lights in this collection"
                        : "Find meshes that exclude this light";
                    findExcludingMeshesItem.Visibility = Visibility.Visible;
                }
                else
                {
                    findExcludingMeshesItem.Visibility = Visibility.Collapsed;
                }
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "UpgradeToActor")) is { } upgradeToActorMenuItem)
            {
                upgradeToActorMenuItem.Visibility = hasExport && Tools.LevelEditor.CollectionMemberUpgrade.IsCollectionMember(export)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "GenerateBlockingVolume")) is { } generateVolumeMenuItem)
            {
                List<ExportEntry> volumeTargets = GetBlockingVolumeTargetsForContextMenu(contextMenu);
                if (volumeTargets.Count > 0)
                {
                    generateVolumeMenuItem.Header = volumeTargets.Count == 1
                        ? "Generate Blocking Volume"
                        : $"Generate Blocking Volumes ({volumeTargets.Count})";
                    generateVolumeMenuItem.Visibility = Visibility.Visible;
                }
                else
                {
                    generateVolumeMenuItem.Visibility = Visibility.Collapsed;
                }
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "GenerateStaticMeshCollision")) is { } generateCollisionMenuItem)
            {
                List<ExportEntry> collisionTargets = GetStaticMeshCollisionTargetsForContextMenu(contextMenu);
                if (collisionTargets.Count > 0)
                {
                    generateCollisionMenuItem.Header = collisionTargets.Count == 1
                        ? "Generate Collision..."
                        : $"Generate Collision ({collisionTargets.Count})...";
                    generateCollisionMenuItem.Visibility = Visibility.Visible;
                }
                else
                {
                    generateCollisionMenuItem.Visibility = Visibility.Collapsed;
                }
            }

            bool isLevelExport = hasExport && export.ClassName == "Level" && !export.IsDefaultObject;
            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "AddBlankStaticMeshCollectionActor")) is { } addBlankSmcaItem)
            {
                addBlankSmcaItem.Visibility = isLevelExport ? Visibility.Visible : Visibility.Collapsed;
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "AddBlankStaticLightCollectionActor")) is { } addBlankSlcaItem)
            {
                addBlankSlcaItem.Visibility = isLevelExport ? Visibility.Visible : Visibility.Collapsed;
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "AddStaticMeshComponentToCollection")) is { } addSmcItem)
            {
                addSmcItem.Visibility = hasExport && export.ClassName == nameof(StaticMeshCollectionActor) && !export.IsDefaultObject
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item => Equals(item.Tag, "AddLightComponentToCollection")) is { } addLightSubmenu)
            {
                addLightSubmenu.Items.Clear();
                if (hasExport && export.ClassName == nameof(StaticLightCollectionActor) && !export.IsDefaultObject && Pcc is not null)
                {
                    ExportEntry targetCollection = export;
                    foreach (string lightClass in StaticCollectionActor.GetSupportedLightComponentClasses(Pcc.Game))
                    {
                        string className = lightClass;
                        var lightItem = new MenuItem { Header = className };
                        lightItem.Click += (_, _) => AddLightComponentToCollection(targetCollection, className);
                        addLightSubmenu.Items.Add(lightItem);
                    }
                    addLightSubmenu.Visibility = addLightSubmenu.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    addLightSubmenu.Visibility = Visibility.Collapsed;
                }
            }

            if (goToWwiseStreamMenuItem is not null)
            {
                ConfigureWwiseStreamNavigationMenu(goToWwiseStreamMenuItem, export);
            }

            if (goToWwiseEventMenuItem is not null)
            {
                ConfigureWwiseEventNavigationMenu(goToWwiseEventMenuItem, export);
            }

            if (editWwiseAudioMenuItem is not null)
            {
                ConfigureEditWwiseAudioSettingsMenu(editWwiseAudioMenuItem, export);
            }

            if (createStopWwiseEventMenuItem is not null)
            {
                ConfigureCreateStopWwiseEventMenu(createStopWwiseEventMenuItem, export);
            }
        }

        private void EditConversationLabel_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null || sender is not MenuItem { Parent: ContextMenu contextMenu })
            {
                return;
            }

            if (TryGetContextMenuEntry(contextMenu, out IEntry entry)
                && ConversationLabelService.TryResolveConversationName(entry, out string convName))
            {
                ConversationLabelService.EditConversationLabel(this, Pcc.Game, convName);
            }
        }

        private void EditSequenceLabel_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null || sender is not MenuItem { Parent: ContextMenu contextMenu })
            {
                return;
            }

            if (TryGetContextMenuEntry(contextMenu, out IEntry entry))
            {
                SequenceLabelService.EditSequenceLabel(this, entry);
            }
        }

        private void OnSequenceLabelsChanged(MEGame changedGame, string sequenceKey)
        {
            if (Pcc == null || SequenceSummaryDatabase.GetGameNumber(Pcc.Game) != SequenceSummaryDatabase.GetGameNumber(changedGame))
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (Pcc == null)
                {
                    return;
                }

                if (AllTreeViewNodesX.Count > 0)
                {
                    foreach (TreeViewEntry tv in AllTreeViewNodesX[0].FlattenTree())
                    {
                        if (tv.Entry != null
                            && string.Equals(SequenceSummaryDatabase.GetSequenceKey(tv.Entry), sequenceKey, StringComparison.OrdinalIgnoreCase))
                        {
                            tv.RefreshConversationLabel();
                        }
                    }
                }

                if (CurrentView is CurrentViewMode.Exports or CurrentViewMode.Imports)
                {
                    LeftSide_ListView.Items.Refresh();
                }
            }, DispatcherPriority.Background);
        }

        private void OnConversationLabelsChanged(MEGame changedGame, string conversationName)
        {
            if (Pcc == null || ConversationSummaryDatabase.GetGameNumber(Pcc.Game) != ConversationSummaryDatabase.GetGameNumber(changedGame))
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (Pcc == null)
                {
                    return;
                }

                if (AllTreeViewNodesX.Count > 0)
                {
                    foreach (TreeViewEntry tv in AllTreeViewNodesX[0].FlattenTree())
                    {
                        if (tv.Entry != null
                            && ConversationLabelService.TryResolveConversationName(tv.Entry, out string convName)
                            && string.Equals(convName, conversationName, StringComparison.OrdinalIgnoreCase))
                        {
                            tv.RefreshConversationLabel();
                        }
                    }
                }

                if (CurrentView is CurrentViewMode.Exports or CurrentViewMode.Imports)
                {
                    LeftSide_ListView.Items.Refresh();
                }
            }, DispatcherPriority.Background);
        }

        private void ConfigureCreateStopWwiseEventMenu(MenuItem menuItem, ExportEntry contextExport)
        {
            menuItem.CommandParameter = null;
            if (contextExport is null || !IsWwiseEventForCloning(contextExport))
            {
                menuItem.Visibility = Visibility.Collapsed;
                return;
            }

            menuItem.CommandParameter = contextExport;
            menuItem.Visibility = Visibility.Visible;
        }

        private void CreateStopWwiseEvent_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc is null
                || sender is not MenuItem { CommandParameter: ExportEntry sourceEvent }
                || !ReferenceEquals(sourceEvent.FileRef, Pcc))
            {
                return;
            }

            try
            {
                WwiseStopEventResult result = WwisePackageSync.CreateStopEventForWwiseEvent(sourceEvent);
                GoToNumber(result.StopEvent.UIndex);
                if (result.AlreadyExisted)
                {
                    MessageBox.Show(this,
                        $"A Stop WwiseEvent ('{result.StopEvent.ObjectName.Instanced}') already exists for '{sourceEvent.ObjectName.Instanced}'.",
                        "Create Stop WwiseEvent",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    $"Could not create a Stop WwiseEvent for '{sourceEvent.ObjectName.Instanced}':\n\n{ex.Message}",
                    "Create Stop WwiseEvent",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                e.Handled = true;
            }
        }

        private void ConfigureEditWwiseAudioSettingsMenu(MenuItem menuItem, ExportEntry contextExport)
        {
            menuItem.CommandParameter = null;
            menuItem.Header = "Edit Wwise audio settings...";

            if (!WwiseAudioSettingsSession.IsSupportedTargetExport(contextExport))
            {
                menuItem.Visibility = Visibility.Collapsed;
                return;
            }

            List<ExportEntry> selectedTargets = GetSelectedLinkableEntries()
                .OfType<ExportEntry>()
                .Where(WwiseAudioSettingsSession.IsSupportedTargetExport)
                .Distinct()
                .ToList();

            if (!selectedTargets.Contains(contextExport))
            {
                selectedTargets = [contextExport];
            }

            menuItem.CommandParameter = selectedTargets;
            menuItem.Header = selectedTargets.Count > 1
                ? $"Edit Wwise audio settings ({selectedTargets.Count} selected)..."
                : "Edit Wwise audio settings...";
            menuItem.Visibility = Visibility.Visible;
        }

        private void EditRowWwiseAudioSettings_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement { DataContext: TreeViewEntry { Entry: ExportEntry export } }
                && ReferenceEquals(export.FileRef, Pcc)
                && WwiseAudioSettingsSession.IsSupportedTargetExport(export))
            {
                OpenEditWwiseAudioSettings([export]);
            }
        }

        private void EditWwiseAudioSettings_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc is null || sender is not MenuItem { CommandParameter: IReadOnlyList<ExportEntry> targets } || targets.Count == 0)
            {
                return;
            }

            try
            {
                OpenEditWwiseAudioSettings(targets);
            }
            finally
            {
                e.Handled = true;
            }
        }

        private void OpenEditWwiseAudioSettings(IReadOnlyList<ExportEntry> targets)
        {
            if (Pcc is null || targets is null || targets.Count == 0)
            {
                return;
            }

            try
            {
                var session = WwiseAudioSettingsSession.Create(Pcc, targets);
                if (session.TargetBanks.Count == 0 || session.AllItems.Count == 0)
                {
                    string reason = session.Warnings.Count > 0
                        ? string.Join(Environment.NewLine, session.Warnings)
                        : "No editable version-134 Wwise audio nodes were found for the selected export(s).";
                    MessageBox.Show(this, reason, "Edit Wwise Audio Settings", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var dialog = new WwiseAudioSettingsDialog(session)
                {
                    Owner = this
                };
                if (dialog.ShowDialog() == true && dialog.ApplyResult is { ModifiedNodeCount: > 0 } result)
                {
                    BusyText = null;
                    string stopNote = result.CreatedStopEvents > 0
                        ? $", created {result.CreatedStopEvents} stop event(s)"
                        : string.Empty;
                    Debug.WriteLine($"Updated {result.ModifiedNodeCount} Wwise node(s) across {result.ModifiedBankCount} bank(s){stopNote}.");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not open Wwise audio settings:\n\n{ex.Message}",
                    "Edit Wwise Audio Settings", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ConfigureWwiseStreamNavigationMenu(MenuItem menuItem, ExportEntry export)
        {
            menuItem.Items.Clear();
            menuItem.CommandParameter = null;

            if (export?.ClassName != "WwiseEvent")
            {
                menuItem.Visibility = Visibility.Collapsed;
                return;
            }

            IReadOnlyList<ExportEntry> streams = WwiseHelper.GetReferencedWwiseStreams(export);
            menuItem.Visibility = streams.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ExportEntry matchingStream = WwiseHelper.GetMatchingReferencedWwiseStream(export, streams);
            if (matchingStream is not null)
            {
                menuItem.CommandParameter = matchingStream;
                menuItem.ToolTip = $"Go to {matchingStream.InstancedFullPath}";
                return;
            }

            menuItem.ToolTip = "Choose a WwiseStream referenced by this WwiseEvent";

            foreach (ExportEntry stream in streams)
            {
                var streamMenuItem = new MenuItem
                {
                    Header = $"(Exp) {stream.UIndex} {stream.InstancedFullPath}",
                    CommandParameter = stream,
                    ToolTip = "Go to this WwiseStream"
                };
                streamMenuItem.Click += GoToWwiseStream_Click;
                menuItem.Items.Add(streamMenuItem);
            }
        }

        private void GoToWwiseStream_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { CommandParameter: ExportEntry stream }
                && ReferenceEquals(stream.FileRef, Pcc))
            {
                GoToNumber(stream.UIndex);
                e.Handled = true;
            }
        }

        private void ConfigureWwiseEventNavigationMenu(MenuItem menuItem, ExportEntry export)
        {
            menuItem.Items.Clear();
            menuItem.CommandParameter = null;
            menuItem.Header = "Go to WwiseEvent";

            if (export?.ClassName != "WwiseStream")
            {
                menuItem.Visibility = Visibility.Collapsed;
                return;
            }

            IReadOnlyList<ExportEntry> matchingEvents = WwiseHelper.GetMatchingWwiseEvents(export);
            menuItem.Visibility = matchingEvents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (matchingEvents.Count == 1)
            {
                ExportEntry matchingEvent = matchingEvents[0];
                string gender = GetWwiseEventGenderLabel(matchingEvent);
                menuItem.Header = gender is null ? "Go to WwiseEvent" : $"Go to {gender} WwiseEvent";
                menuItem.CommandParameter = matchingEvent;
                menuItem.ToolTip = $"Go to {matchingEvent.InstancedFullPath}";
                return;
            }

            menuItem.ToolTip = "Choose a WwiseEvent that plays this WwiseStream";
            foreach (ExportEntry wwiseEvent in matchingEvents)
            {
                string gender = GetWwiseEventGenderLabel(wwiseEvent);
                var eventMenuItem = new MenuItem
                {
                    Header = $"{(gender is null ? string.Empty : $"{char.ToUpperInvariant(gender[0])}{gender[1..]}: ")}(Exp) {wwiseEvent.UIndex} {wwiseEvent.InstancedFullPath}",
                    CommandParameter = wwiseEvent,
                    ToolTip = "Go to this WwiseEvent"
                };
                eventMenuItem.Click += GoToWwiseEvent_Click;
                menuItem.Items.Add(eventMenuItem);
            }
        }

        private static string GetWwiseEventGenderLabel(ExportEntry wwiseEvent)
        {
            string[] nameParts = wwiseEvent.ObjectName.Name.Split('_');
            for (int i = 0; i < nameParts.Length - 1; i++)
            {
                if (!int.TryParse(nameParts[i], out _))
                {
                    continue;
                }

                if (nameParts[i + 1].Equals("f", StringComparison.OrdinalIgnoreCase))
                {
                    return "female";
                }

                if (nameParts[i + 1].Equals("m", StringComparison.OrdinalIgnoreCase))
                {
                    return "male";
                }
            }

            return null;
        }

        private void GoToWwiseEvent_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { CommandParameter: ExportEntry wwiseEvent }
                && ReferenceEquals(wwiseEvent.FileRef, Pcc))
            {
                GoToNumber(wwiseEvent.UIndex);
                e.Handled = true;
            }
        }

        private void Soundpanel_NavigationRequested(ExportEntry export)
        {
            if (ReferenceEquals(export?.FileRef, Pcc))
            {
                GoToNumber(export.UIndex);
            }
        }

        private static bool TryGetContextMenuEntry(ContextMenu contextMenu, out IEntry entry)
        {
            object dataContext = (contextMenu.PlacementTarget as FrameworkElement)?.DataContext;
            entry = dataContext switch
            {
                IEntry packageEntry => packageEntry,
                TreeViewEntry { Entry: IEntry packageEntry } => packageEntry,
                _ => null
            };

            return entry is not null;
        }

        private static bool TryGetContextMenuExport(ContextMenu contextMenu, out ExportEntry export)
        {
            export = TryGetContextMenuEntry(contextMenu, out var entry)
                ? entry as ExportEntry
                : null;

            return export is not null;
        }

        private void HexConverterMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (File.Exists(AppDirectories.HexConverterPath))
            {
                Process.Start(AppDirectories.HexConverterPath, $"--theme {Settings.Global_Theme}");
            }
            else
            {
                new HexConverter.MainWindow().Show();
            }
        }

        private void BinaryInterpreterWPF_AlwaysAutoParse_Click(object sender, RoutedEventArgs e)
        {
            //BinaryInterpreterWPF_AlwaysAutoParse_MenuItem.IsChecked = !BinaryInterpreterWPF_AlwaysAutoParse_MenuItem.IsChecked;
            Settings.BinaryInterpreter_SkipAutoParseSizeCheck = !Settings.BinaryInterpreter_SkipAutoParseSizeCheck;
        }

        private void AssociatePCCSFM_Clicked(object sender, RoutedEventArgs e)
        {
            FileAssociations.AssociatePCCSFM();
        }

        private void AssociateUPKUDK_Clicked(object sender, RoutedEventArgs e)
        {
            FileAssociations.AssociateUPKUDK();
        }

        private void AssociateOtherFiles_Clicked(object sender, RoutedEventArgs e)
        {
            FileAssociations.AssociateOthers();
        }

        private void TLKManagerWPF_MenuItem_Click(object sender, RoutedEventArgs e)
        {
            new TlkManagerNS.TLKManagerWPF().Show();
        }

        private void PropertyParsing_UnknownArrayAsObj_Click(object sender, RoutedEventArgs e)
        {
            Settings.Global_PropertyParsing_ParseUnknownArrayTypeAsObject =
                !Settings.Global_PropertyParsing_ParseUnknownArrayTypeAsObject;
        }

        private void MountEditor_Click(object sender, RoutedEventArgs e)
        {
            new MountEditor.MountEditorWindow().Show();
        }

        private void EmbeddedTextureViewer_AutoLoad_Click(object sender, RoutedEventArgs e)
        {
            Settings.TextureViewer_AutoLoadMip =
                !Settings.TextureViewer_AutoLoadMip;
        }

        private void InterpreterWPF_AdvancedMode_Click(object sender, RoutedEventArgs e)
        {
            Settings.Interpreter_AdvancedDisplay =
                !Settings.Interpreter_AdvancedDisplay;
        }

        private void InterpreterWPF_Colorize_MenuItem_Click(object sender, RoutedEventArgs e)
        {
            Settings.Interpreter_Colorize = !Settings.Interpreter_Colorize;
        }

        private void InterpreterWPF_ArrayPropertySizeLimit_MenuItem_Click(object sender, RoutedEventArgs e)
        {
            Settings.Interpreter_LimitArrayPropertySize =
                !Settings.Interpreter_LimitArrayPropertySize;
        }

        private void ShowExportIcons_Click(object sender, RoutedEventArgs e)
        {
            Settings.PackageEditor_ShowExportTypeIcons =
                !Settings.PackageEditor_ShowExportTypeIcons;

            // this triggers binding updates
            LeftSide_TreeView.DataContext = null;
            LeftSide_TreeView.DataContext = this;
        }

        private async void ShowOnlyEditedTreeViewItems_Clicked(object sender, RoutedEventArgs e)
        {
            if (ShowOnlyEditedTreeViewItems)
            {
                ShowOnlyEditedTreeViewItems = false;
                return;
            }

            if (!SharedPackageTools.CanCompareToUnmodded(this))
            {
                MessageBox.Show(this, "Can only compare packages from the Original Trilogy or Legendary Edition.",
                    "Can't compare", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            IMEPackage targetPcc = Pcc;
            IsBusy = true;
            BusyText = "Finding unmodded candidates...";
            SharedPackageTools.UnmoddedCandidatesLookup foundCandidates;
            try
            {
                foundCandidates = await Task.Run(() => SharedPackageTools.GetUnmoddedCandidatesForPackage(this));
            }
            catch (Exception ex)
            {
                if (IsLoaded)
                {
                    MessageBox.Show(this, $"Error finding unmodded candidates:\n{ex.Message}", "Error comparing packages");
                }
                return;
            }
            finally
            {
                IsBusy = false;
            }

            try
            {
                if (!IsLoaded || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                if (!foundCandidates.Any())
                {
                    MessageBox.Show(this, "Cannot find any candidates for this file!");
                    return;
                }

                var choices = foundCandidates.DiskFiles.ToList();
                choices.AddRange(foundCandidates.SFARPackageStreams.Select(x => x.Key));

                var choice = SharedPackageTools.SelectUnmodifiedComparisonCandidate(this, choices);
                if (string.IsNullOrEmpty(choice))
                {
                    return;
                }

                using var comparePackage = OpenRestoreCandidatePackage(foundCandidates, choice);
                if (comparePackage == null)
                {
                    MessageBox.Show(this, "Could not open the selected unmodded package.");
                    return;
                }

                IsBusy = true;
                BusyText = "Comparing packages...";
                List<EntryStringPair> results;
                try
                {
                    results = await Task.Run(() => targetPcc.CompareToPackage(comparePackage));
                }
                catch (Exception ex)
                {
                    if (IsLoaded)
                    {
                        MessageBox.Show(this, ex.Message, "Error comparing packages");
                    }
                    return;
                }
                finally
                {
                    IsBusy = false;
                }

                if (!IsLoaded || !ReferenceEquals(Pcc, targetPcc))
                {
                    return;
                }

                SetComparedChangedEntries(results);

                if (_comparedChangedEntryIndices.Count == 0)
                {
                    MessageBox.Show(this, "No changes between names/imports/exports were found between the files.", "Packages seem identical");
                    return;
                }

                ShowOnlyEditedTreeViewItems = true;
                CurrentView = CurrentViewMode.Tree;
            }
            finally
            {
                DisposeCandidateStreams(foundCandidates);
            }
        }

        private bool HasShaderCache() => PackageIsLoaded() && Pcc.Exports.Any(exp => exp.ClassName == "ShaderCache");

        //a Legendary Edition terrain, or a terrain material (whose terrains in the package are rebuilt)
        private bool TerrainOrTerrainMaterialIsSelected() => TryGetSelectedExport(out var export) && export.Game.IsLEGame() &&
            !export.IsDefaultObject && export.ClassName is "Terrain" or "TerrainMaterial";

        /// <summary>
        /// Compiles every cached material (FTerrainMaterialResource) of the selected terrain, or of the package's terrains whose layers use the selected
        /// terrain material, from their layers' base materials, and writes them and their shaders to the package
        /// </summary>
        private void RebuildTerrainShaders()
        {
            if (!TryGetSelectedExport(out var selected)) return;
            const string title = "Rebuild Terrain Shaders";
            TerrainMaterialBuild build = null;
            try
            {
                List<ExportEntry> terrains = selected.ClassName == "Terrain" ? [selected] : TerrainMaterialBuild.TerrainsOf(Pcc).Where(terrain =>
                    MaterialShaderCompiler.EnumerateTerrainWeightedLayers(terrain, e => e as ExportEntry, out _).Any(l => l.TerrainMaterial == selected)).ToList();
                if (terrains.Count == 0)
                {
                    MessageBox.Show(this, $"No terrain in this package uses {selected.ObjectName.Instanced}.", title);
                    return;
                }
                build = TerrainMaterialBuild.Stage(Pcc, terrains, TerrainMaterialBuildScope.Full, new() { AllMasks = true });
                if (build.IsEmpty)
                {
                    MessageBox.Show(this, $"{string.Join(", ", terrains.Select(t => t.ObjectName.Instanced))} {(terrains.Count == 1 ? "has" : "have")} no cached materials to rebuild.", title);
                    return;
                }
                var compiling = build;
                if (!ShaderBuildDialog.Run(this, title, (progress, token) => Task.Run(() => compiling.CompileAsync(progress, token), token))) return;
                build.Apply(Pcc);
                MessageBox.Show(this, $"Rebuilt {build.ResourceCount} cached material{(build.ResourceCount == 1 ? "" : "s")} of {string.Join(", ", build.Terrains.Select(t => t.ObjectName.Instanced))}.", title);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                MessageBox.Show(this, $"Nothing was changed: {error.Message}", title);
            }
            finally
            {
                build?.Dispose();
            }
        }

        private void CompactShaderCache()
        {
            if (Pcc is null)
            {
                return;
            }

            IMEPackage targetPcc = Pcc;
            IsBusy = true;
            BusyText = "Compacting local ShaderCaches";
            Task.Run(() => ShaderCacheManipulator.CompactSeekFreeShaderCaches(targetPcc)).ContinueWithOnUIThread(task =>
            {
                if (ReferenceEquals(Pcc, targetPcc))
                {
                    IsBusy = false;
                }
                if (task.IsFaulted && IsLoaded)
                {
                    MessageBox.Show(this, $"Error compacting ShaderCaches:\n{task.Exception?.Flatten().InnerException?.Message}", "Compact SeekFreeShaderCache");
                }
            });
        }

        private void ShowExportMetadataInTree_Clicked(object sender, RoutedEventArgs e)
        {
            Settings.PackageEditor_ShowTreeEntrySubText =
                !Settings.PackageEditor_ShowTreeEntrySubText;
            if (AllTreeViewNodesX.Any)
            {
                foreach (TreeViewEntry tv in AllTreeViewNodesX[0].FlattenTree())
                {
                    tv.RefreshSubText();
                }
            }
        }

        private void ApplyTreeViewEditedFilter()
        {
            if (!AllTreeViewNodesX.Any)
            {
                return;
            }

            PreserveLiveFilterExpansion();
            bool hasTreeLiveFilter = HasActiveLiveFilterForView(CurrentViewMode.Tree);
            bool filterActive = ShowOnlyEditedTreeViewItems || hasTreeLiveFilter;
            UpdateTreeViewEditedVisibility(AllTreeViewNodesX[0], new HashSet<TreeViewEntry>(), hasTreeLiveFilter, filterActive, isRoot: true);
        }

        private bool UpdateTreeViewEditedVisibility(
            TreeViewEntry node,
            HashSet<TreeViewEntry> visited,
            bool hasTreeLiveFilter,
            bool filterActive,
            bool isRoot = false)
        {
            if (node is null || !visited.Add(node))
            {
                return false;
            }

            bool hasVisibleDescendant = false;
            foreach (TreeViewEntry child in node.Sublinks)
            {
                hasVisibleDescendant |= UpdateTreeViewEditedVisibility(child, visited, hasTreeLiveFilter, filterActive);
            }

            bool isEditedEntry = ShowOnlyEditedTreeViewItems && IsEditedTreeEntry(node.Entry);

            bool isVisible = isRoot
                             || ((!ShowOnlyEditedTreeViewItems || isEditedEntry) && (!hasTreeLiveFilter || MatchesLiveFilter(node.Entry)))
                             || hasVisibleDescendant;
            node.IsVisibleInTree = isVisible;
            node.UpdateVisibleSublinks(filterActive);

            if (filterActive)
            {
                node.IsExpanded = isRoot || hasVisibleDescendant;
            }

            return isVisible;
        }

        internal void SetComparedChangedEntries(IEnumerable<EntryStringPair> results)
        {
            _comparedChangedEntryIndices.Clear();

            if (results != null)
            {
                foreach (int uIndex in results
                             .Select(result => result.Entry)
                             .Where(entry => entry?.FileRef == Pcc && entry.UIndex != 0)
                             .Select(entry => entry.UIndex)
                             .Distinct())
                {
                    _comparedChangedEntryIndices.Add(uIndex);
                }
            }

            ApplyTreeViewEditedFilter();
        }

        private bool IsEditedTreeEntry(IEntry entry)
        {
            return entry is not null
                && (entry.EntryHasPendingChanges || _comparedChangedEntryIndices.Contains(entry.UIndex));
        }

        private void Window_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton.Equals(MouseButton.XButton1))
                NavigateToPreviousEntry();
            if (e.ChangedButton.Equals(MouseButton.XButton2))
                NavigateToNextEntry();
        }

        private void PackageEditorWPF_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            OnPropertyChanged(nameof(StringRefSearchBoxWidth));
        }

        private void NavigateToNextEntry()
        {
            NavigateSelectionHistory(backwards: false);
        }

        public bool IsBackForwardsNavigationEvent = false;

        private void NavigateToPreviousEntry()
        {
            NavigateSelectionHistory(backwards: true);
        }

        private bool IsSelectionHistoryEntryAvailable(IEntry entry)
        {
            return Pcc != null && entry != null && entry.FileRef == Pcc && ReferenceEquals(Pcc.GetEntry(entry.UIndex), entry);
        }

        private bool CanNavigateSelectionHistory(IEnumerable<IEntry> history)
        {
            return CurrentView == CurrentViewMode.Tree && !IsLoadingFile && history.Any(IsSelectionHistoryEntryAvailable);
        }

        private void SelectionHistoryMenu_Opened(object sender, RoutedEventArgs e)
        {
            var menu = (ContextMenu)sender;
            bool backwards = Equals(menu.Tag, "Back");
            var history = backwards ? BackwardsEntries : ForwardsEntries;
            menu.Items.Clear();
            if (!CanNavigateSelectionHistory(history))
            {
                return;
            }

            for (int index = 0; index < history.Count && menu.Items.Count < 10; index++)
            {
                var entry = history[index];
                if (!IsSelectionHistoryEntryAvailable(entry))
                {
                    continue;
                }

                string label = $"#{entry.UIndex} {entry.InstancedFullPath}";
                int targetIndex = index;
                menu.Items.Add(new MenuItem
                {
                    Header = new TextBlock { Text = label, MaxWidth = 500, TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = label,
                    Command = new GenericCommand(() => NavigateSelectionHistory(backwards, targetIndex))
                });
            }
        }

        private void NavigateSelectionHistory(bool backwards, int? historyIndex = null)
        {
            var source = backwards ? BackwardsEntries : ForwardsEntries;
            var destination = backwards ? ForwardsEntries : BackwardsEntries;
            int targetIndex = historyIndex ?? source.FindIndex(IsSelectionHistoryEntryAvailable);
            if (!CanNavigateSelectionHistory(source) || targetIndex < 0 || targetIndex >= source.Count
                || !IsSelectionHistoryEntryAvailable(source[targetIndex]) || AllTreeViewNodesX.Count == 0)
            {
                return;
            }

            var currentEntry = SelectedItem?.Entry;
            IsBackForwardsNavigationEvent = true;
            try
            {
                if (!GoToNumber(source[targetIndex].UIndex))
                {
                    return;
                }

                if (IsSelectionHistoryEntryAvailable(currentEntry))
                {
                    destination.Insert(0, currentEntry);
                }

                // Move every crossed entry to the opposite history in browser navigation order.
                for (int index = 0; index <= targetIndex; index++)
                {
                    var entry = source[0];
                    source.RemoveAt(0);
                    if (index < targetIndex && IsSelectionHistoryEntryAvailable(entry))
                    {
                        destination.Insert(0, entry);
                    }
                }
            }
            finally
            {
                IsBackForwardsNavigationEvent = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void ReplaceReferenceLinks()
        {
            if (TryGetSelectedEntry(out IEntry selectedEntry))
            {
                var replacement = EntrySelector.GetEntry<IEntry>(this, Pcc, "Select replacement reference (search by UIndex, name, class, or full path)");
                if (replacement == null || replacement.UIndex == 0)
                    return;

                IMEPackage targetPcc = Pcc;
                BusyText = "Replacing references...";
                IsBusy = true;

#pragma warning disable CS0618 // Kept for exact replacement count reported in the UI dialog
                Task.Run(() => selectedEntry.ReplaceAllReferencesToThisOne(replacement)).ContinueWithOnUIThread(
#pragma warning restore CS0618
                    prevTask =>
                    {
                        if (ReferenceEquals(Pcc, targetPcc))
                        {
                            IsBusy = false;
                        }
                        if (!IsLoaded)
                        {
                            return;
                        }
                        if (prevTask.IsFaulted)
                        {
                            MessageBox.Show(this, $"Error replacing references:\n{prevTask.Exception?.Flatten().InnerException?.Message}", "Replace references");
                            return;
                        }
                        if (!prevTask.IsCanceled)
                        {
                            MessageBox.Show(this, $"Replaced {prevTask.Result} reference links.");
                        }
                    });
            }
        }

        public void LoadFileFromStream(Stream packageStream, string associatedFilePath, int goToIndex = 0, string goToEntry = null)
        {
            if (JPEXLauncherTab_JPEXLauncher?.CanClose() == false) return;
            if (MaterialGraphEditorTab_MaterialGraphLoader?.ConfirmLeave(null) == false) return;
            JPEXLauncherTab_JPEXLauncher?.ClearPackageDrafts();
            // Todo: Maybe prompt if there are pending changes to the current package?
            try
            {
                preloadPackage(Path.GetFileName(associatedFilePath), packageStream.Length);
                LoadMEPackage(packageStream, associatedFilePath);
                _selectedItem = null; // We change the backing data so we don't fire off a tree event since it checks if Pcc is null.
                if (goToIndex == 0 && !string.IsNullOrWhiteSpace(goToEntry))
                {
                    goToIndex = Pcc.FindEntry(goToEntry)?.UIndex ?? 0;
                }
                postloadPackage(associatedFilePath, goToIndex);

                // Loading from stream is not supported for saving or direct loading.
                // RecentsController.AddRecent(s, false, Pcc?.Game);
                // RecentsController.SaveRecentList(true);
            }
            catch (Exception e) when (!App.IsDebug)
            {
                StatusBar_LeftMostText.Text = "Failed to load " + associatedFilePath;
                MessageBox.Show($"Error loading {associatedFilePath}:\n{e.Message}");
                IsLoadingFile = false;
                IsBusy = false;
                IsBusyTaskbar = false;
                //throw e;
            }
        }

        public void PropogateRecentsChange(string propogationSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            if (_enableRecents)
            {
                RecentsController.PropogateRecentsChange(false, newRecents);
            }
        }

        public string Toolname => "PackageEditor";
    }
}
