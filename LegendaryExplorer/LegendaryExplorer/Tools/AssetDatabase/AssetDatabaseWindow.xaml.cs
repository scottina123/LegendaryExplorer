using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Dataflow;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using Microsoft.Win32;
using AnimSequence = LegendaryExplorerCore.Unreal.BinaryConverters.AnimSequence;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.TLK;
using Microsoft.WindowsAPICodePack.Taskbar;
using BinaryPack;
using LegendaryExplorer.GameInterop;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.Tools.CoalescedEditor;
using LegendaryExplorer.Tools.AssetDatabase.Filters;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.AssetViewer;
using LegendaryExplorer.Tools.LiveLevelEditor;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.PlotDatabase;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.MaterialEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Memory;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using Microsoft.WindowsAPICodePack.Dialogs;
using TerraFX.Interop.Windows;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using TextureFilter = LegendaryExplorer.Tools.AssetDatabase.Filters.TextureFilter;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    /// <summary>
    /// Interaction logic for AssetDB
    /// </summary>
    public partial class AssetDatabaseWindow : TrackingNotifyPropertyChangedWindowBase, IGestureNodeTlkResolver
    {
        private sealed class ConversationLoadContext : IDisposable
        {
            private readonly IDisposable[] _resources;

            public ConversationLoadContext(ConversationExtended conversationData, params IDisposable[] resources)
            {
                ConversationData = conversationData;
                _resources = resources ?? [];
            }

            public ConversationExtended ConversationData { get; }

            public void Dispose()
            {
                foreach (var resource in _resources)
                {
                    resource?.Dispose();
                }
            }
        }

        public sealed class TlkDisplayRecord
        {
            public int StringID { get; init; }

            public string ParsedValue { get; init; }

            public string SourceName { get; init; }

            public List<TlkUsage> Usages { get; init; } = [];

            public string DisplayValue => string.IsNullOrWhiteSpace(ParsedValue) ? "No Data" : ParsedValue;
        }

        public sealed class ConvoLineUsageDisplayItem
        {
            public string FileName { get; init; }

            public string Location { get; init; }
        }

        public sealed class LineUsageExpansionState : INotifyPropertyChanged
        {
            private bool _isExpanded;

            public bool IsExpanded
            {
                get => _isExpanded;
                set
                {
                    if (_isExpanded != value)
                    {
                        _isExpanded = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                    }
                }
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }

        public sealed class ConvoLineUsageDisplayGroup
        {
            public ConvoLineUsageDisplayItem FirstItem { get; init; }

            public IReadOnlyList<ConvoLineUsageDisplayItem> RemainingItems { get; init; } = Array.Empty<ConvoLineUsageDisplayItem>();

            public LineUsageExpansionState ExpansionState { get; init; } = new();

            public bool HasAdditionalItems => RemainingItems.Count > 0;

            public string ExpandLabel => HasAdditionalItems ? $"Show {RemainingItems.Count} more" : string.Empty;
        }

        public sealed class MaterialTextureFilterCriterion : INotifyPropertyChanged
        {
            private string _typeLabel = "Texture Type:";
            private string _selectedTextureType = AllMaterialTextureTypeFilterOption;
            private string _selectedTextureCount = AllMaterialTextureCountFilterOption;
            private string _selectedTextureParameter = AllMaterialTextureParameterFilterOption;
            private bool _canRemove;

            public event PropertyChangedEventHandler PropertyChanged;

            public ObservableCollectionExtended<string> CountFilters { get; } = new();

            public ObservableCollectionExtended<string> ParameterFilters { get; } = new();

            public string TypeLabel
            {
                get => _typeLabel;
                set
                {
                    if (_typeLabel != value)
                    {
                        _typeLabel = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TypeLabel)));
                    }
                }
            }

            public string SelectedTextureType
            {
                get => _selectedTextureType;
                set
                {
                    if (_selectedTextureType != value)
                    {
                        _selectedTextureType = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTextureType)));
                    }
                }
            }

            public string SelectedTextureCount
            {
                get => _selectedTextureCount;
                set
                {
                    if (_selectedTextureCount != value)
                    {
                        _selectedTextureCount = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTextureCount)));
                    }
                }
            }

            public string SelectedTextureParameter
            {
                get => _selectedTextureParameter;
                set
                {
                    if (_selectedTextureParameter != value)
                    {
                        _selectedTextureParameter = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedTextureParameter)));
                    }
                }
            }

            public bool CanRemove
            {
                get => _canRemove;
                set
                {
                    if (_canRemove != value)
                    {
                        _canRemove = value;
                        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRemove)));
                    }
                }
            }
        }

        public sealed class GestureFilterCriterion : INotifyPropertyChanged
        {
            private string _groupLabel = "Gesture 1:";
            private string _poseSet;
            private string _poseAnim;
            private string _gestureSet;
            private string _gestureAnim;
            private string _transitionSet;
            private string _transitionAnim;
            private bool _canRemove;

            public event PropertyChangedEventHandler PropertyChanged;

            public string GroupLabel
            {
                get => _groupLabel;
                set => SetField(ref _groupLabel, value, nameof(GroupLabel));
            }

            public string PoseSet
            {
                get => _poseSet;
                set => SetField(ref _poseSet, value, nameof(PoseSet));
            }

            public string PoseAnim
            {
                get => _poseAnim;
                set => SetField(ref _poseAnim, value, nameof(PoseAnim));
            }

            public string GestureSet
            {
                get => _gestureSet;
                set => SetField(ref _gestureSet, value, nameof(GestureSet));
            }

            public string GestureAnim
            {
                get => _gestureAnim;
                set => SetField(ref _gestureAnim, value, nameof(GestureAnim));
            }

            public string TransitionSet
            {
                get => _transitionSet;
                set => SetField(ref _transitionSet, value, nameof(TransitionSet));
            }

            public string TransitionAnim
            {
                get => _transitionAnim;
                set => SetField(ref _transitionAnim, value, nameof(TransitionAnim));
            }

            public bool CanRemove
            {
                get => _canRemove;
                set => SetField(ref _canRemove, value, nameof(CanRemove));
            }

            public bool HasValues => !string.IsNullOrWhiteSpace(PoseSet)
                                     || !string.IsNullOrWhiteSpace(PoseAnim)
                                     || !string.IsNullOrWhiteSpace(GestureSet)
                                     || !string.IsNullOrWhiteSpace(GestureAnim)
                                     || !string.IsNullOrWhiteSpace(TransitionSet)
                                     || !string.IsNullOrWhiteSpace(TransitionAnim);

            private void SetField<T>(ref T field, T value, string propertyName)
            {
                if (!EqualityComparer<T>.Default.Equals(field, value))
                {
                    field = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
                }
            }
        }

        #region Declarations
        // v19.0: Index BioConversation stage directions for every game.
        // v20.0 (upstream v10.0): Meshes, materials and particle systems record their instanced full path, and materials their class and parent's path, for the Level Editor's asset pickers.
        // v21.0 (upstream v11): Texture picks require full paths and class names.
        // v22.0 (upstream v12-13): Materials record IsEffectsVariant (RvrEffectsMaterialUser), and FaceFXAssets are recorded for the FaceFX editor's animation preview picker.
        // v23.0: MeshRecord stores StaticMesh collision status for subtitles in Asset Database, Asset Importer, and mesh pickers.
        public const string dbCurrentBuild = "23.0"; //If changes are made that invalidate old databases edit this.

        private int previousView { get; set; }
        private readonly ConditionalWeakTable<ConvoLine, LineUsageExpansionState> _lineUsageExpansionStates = new();
        private readonly bool _isMaterialSelectionMode;
        private readonly bool _selectMaterialInstancesOnly;
        private readonly string _initialMaterialSearchText;
        private Action<MaterialSelectionResult> _materialSelectionHandler;
        private readonly bool _isImportMode;
        private readonly bool _importMeshesOnly;
        private Action<IReadOnlyList<AssetImportQueueItem>> _importCallback;
        private int _currentView;
        public int currentView
        {
            get => _currentView;
            set
            {
                previousView = _currentView;
                SetProperty(ref _currentView, value);
            }
        }

        public bool IsMaterialSelectionMode => _isMaterialSelectionMode;

        public bool HasSelectedMaterialRecord => lstbx_Materials?.SelectedItem is MaterialRecord;

        public string MaterialSelectionPrompt => _selectMaterialInstancesOnly
            ? "Select the donor MaterialInstanceConstant to restore from."
            : "Select the donor Material to restore from.";

        public MaterialSelectionResult SelectedMaterialDialogResult { get; private set; }

        public bool IsImportMode => _isImportMode;
        public ObservableCollectionExtended<AssetImportQueueItem> ImportQueue { get; } = new();
        public bool HasImportQueueItems => ImportQueue.Count > 0;

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set => SetProperty(ref _isBusy, value);
        }
        private string _busyText;
        public string BusyText
        {
            get => _busyText;
            set => SetProperty(ref _busyText, value);
        }
        private string _busyHeader;
        public string BusyHeader
        {
            get => _busyHeader;
            set => SetProperty(ref _busyHeader, value);
        }
        private string _filterText = string.Empty;
        public string FilterText
        {
            get => _filterText;
            set => SetProperty(ref _filterText, value);
        }
        private string _filterWatermark = "Search";
        public string FilterWatermark
        {
            get => _filterWatermark;
            set => SetProperty(ref _filterWatermark, value);
        }
        private string _usageFilterText = string.Empty;
        private DispatcherTimer _morphUsageFilterDebounceTimer;
        public string UsageFilterText
        {
            get => _usageFilterText;
            set
            {
                if (SetProperty(ref _usageFilterText, value))
                {
                    // AssetUsagesPanel instances already refresh via their FilterText DependencyProperty binding;
                    // only refresh non-panel usage ListBoxes on the active tab.
                    if (currentView == 1)
                    {
                        RefreshUsageView(lstbx_Usages);
                    }
                    else if (currentView == 9)
                    {
                        RefreshUsageView(lstbx_PlotUsages);
                    }
                    else if (currentView == 15)
                    {
                        ScheduleMorphPreviewReload();
                    }
                }
            }
        }

        private void ScheduleMorphPreviewReload()
        {
            if (_morphUsageFilterDebounceTimer is null)
            {
                _morphUsageFilterDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                _morphUsageFilterDebounceTimer.Tick += (_, _) =>
                {
                    _morphUsageFilterDebounceTimer.Stop();
                    if (!_isClosing && currentView == 15)
                    {
                        LoadMorphPreview();
                    }
                };
            }
            _morphUsageFilterDebounceTimer.Stop();
            _morphUsageFilterDebounceTimer.Start();
        }
        private bool _showUsageFilter;
        public bool ShowUsageFilter
        {
            get => _showUsageFilter;
            set => SetProperty(ref _showUsageFilter, value);
        }
        private bool _showTrackPropFilters;
        public bool ShowTrackPropFilters
        {
            get => _showTrackPropFilters;
            set => SetProperty(ref _showTrackPropFilters, value);
        }
        private bool _BusyBarInd;
        public bool BusyBarInd
        {
            get => _BusyBarInd;
            set => SetProperty(ref _BusyBarInd, value);
        }
        public MEGame currentGame;
        public MEGame CurrentGame
        {
            get => currentGame;
            set
            {
                if (SetProperty(ref currentGame, value))
                {
                    bool effectFilterSelected = SelectedVfxTypeFilter == VfxTypeFilters[2];
                    AssetFilters.SetGame(value);
                    VfxTypeFilters[2] = AssetFilters.VfxEffectFilterName;
                    if (effectFilterSelected)
                    {
                        SelectedVfxTypeFilter = AssetFilters.VfxEffectFilterName;
                    }
                }
            }
        }

        private MELocalization _localization = MELocalization.INT;
        public MELocalization Localization
        {
            get => _localization;
            set => SetProperty(ref _localization, value);
        }

        public ObservableCollectionExtended<MELocalization> AvailableLocalizations { get; set; } = new()
        {
            MELocalization.INT,
            MELocalization.DEU,
            MELocalization.FRA,
            MELocalization.ITA,
            MELocalization.POL,
            MELocalization.RUS
        };

        private string CurrentDBPath { get; set; }
        private (string DatabasePath, MEGame Game, string AmbPerfPath)? sessionPreferencesBeforePreset;
        public AssetDB CurrentDataBase { get; } = new();
        private string _morphPreviewStatus = "Select a morph to preview.";
        public string MorphPreviewStatus
        {
            get => _morphPreviewStatus;
            private set => SetProperty(ref _morphPreviewStatus, value);
        }
        private readonly Dictionary<string, Conversation> _conversationLookup = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string FileName, string Location)> _convoFileInfoCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherTimer _lineSearchDebounceTimer;
        private Task<LineSearchIndex> _lineSearchIndexTask;
        private CancellationTokenSource _lineSearchIndexCancellation = new();
        private CancellationTokenSource _lineSearchCancellation;
        private int _lineSearchVersion;
        private HashSet<ConvoLine> _lineSearchMatches;
        internal Task PendingLineSearch { get; private set; } = Task.CompletedTask;
        private bool _isLineSearchRunning;
        public bool IsLineSearchRunning
        {
            get => _isLineSearchRunning;
            private set => SetProperty(ref _isLineSearchRunning, value);
        }

        public FileListSpecification FileListFilter { get; } = new();
        public AssetFilters AssetFilters { get; private set; }

        public ObservableCollectionExtended<FileDirPair> FileListExtended { get; } = new();
        public ObservableCollectionExtended<string> MeshTypeFilters { get; } = new()
        {
            AllMeshFilterOption,
            SkeletalMeshFilterOption,
            StaticMeshFilterOption
        };
        public ObservableCollectionExtended<string> VfxTypeFilters { get; } = new()
        {
            AllVfxFilterOption,
            ParticleSystemFilterOption,
            ClientEffectFilterOption
        };
        public ObservableCollectionExtended<string> AnimationTypeFilters { get; } = new()
        {
            AllAnimationFilterOption,
            NormalAnimationFilterOption,
            AmbientPerformanceFilterOption
        };
        public ObservableCollectionExtended<string> MaterialTypeFilters { get; } = new()
        {
            AllMaterialFilterOption,
            NormalMaterialFilterOption,
            MaterialInstanceConstantFilterOption
        };
        public ObservableCollectionExtended<string> MaterialUsageFilters { get; } = new();
        public ObservableCollectionExtended<string> MaterialTextureTypeFilters { get; } = new();
        public ObservableCollectionExtended<MaterialTextureFilterCriterion> MaterialTextureCriteria { get; } = new();
        public IReadOnlyList<string> TextureCategoryFilters { get; } = TextureFilter.Categories;
        public ObservableCollectionExtended<string> TextureTypeFilters { get; } = new();
        public ObservableCollectionExtended<string> TextureSizeFilters { get; } = new();
        public ObservableCollectionExtended<string> SequenceEventTypeFilters { get; } = new()
        {
            AllSequenceEventFilterOption,
            ActivateRemoteEventFilterOption,
            ConsoleCommandFilterOption,
            RemoteEventFilterOption,
            ConsoleEventFilterOption
        };
        public ObservableCollectionExtended<string> LineSearchColumns { get; } = new()
        {
            AllLineSearchColumnsOption,
            SpeakerLineSearchColumn,
            TlkStringRefLineSearchColumn,
            LineTextSearchColumn,
            LineConversationSearchColumn,
            FileLineSearchColumn,
            LocationLineSearchColumn
        };
        public ObservableCollectionExtended<string> TlkSourceFilters { get; } = new();
        public ObservableCollectionExtended<TlkDisplayRecord> DisplayedTlkStrings { get; } = new();
        public ObservableCollectionExtended<string> ActorTypeFilters { get; } = new()
        {
            AllActorTypeFilterOption,
            StuntActorFilterOption,
            SkeletalMeshActorFilterOption,
            PawnFilterOption,
            PointOfInterestFilterOption
        };
        public ObservableCollectionExtended<GestureFilterCriterion> GestureCriteria { get; } = new();

        private string _gestureStartingPoseSet;
        public string GestureStartingPoseSet
        {
            get => _gestureStartingPoseSet;
            set
            {
                if (SetProperty(ref _gestureStartingPoseSet, value))
                {
                    Filter();
                }
            }
        }

        private string _gestureStartingPoseAnim;
        public string GestureStartingPoseAnim
        {
            get => _gestureStartingPoseAnim;
            set
            {
                if (SetProperty(ref _gestureStartingPoseAnim, value))
                {
                    Filter();
                }
            }
        }

        private string _gestureNodeTlkFilter;
        public string GestureNodeTlkFilter
        {
            get => _gestureNodeTlkFilter;
            set
            {
                if (SetProperty(ref _gestureNodeTlkFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _trackPropNameFilter;
        public string TrackPropNameFilter
        {
            get => _trackPropNameFilter;
            set
            {
                if (SetProperty(ref _trackPropNameFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _trackActionNameFilter;
        public string TrackActionNameFilter
        {
            get => _trackActionNameFilter;
            set
            {
                if (SetProperty(ref _trackActionNameFilter, value))
                {
                    Filter();
                }
            }
        }

        private const string AllMeshFilterOption = "All";
        private const string SkeletalMeshFilterOption = "Skeletal Meshes";
        private const string StaticMeshFilterOption = "Static Meshes";
        private const string AllVfxFilterOption = "All";
        private const string ParticleSystemFilterOption = "Particle Systems";
        private const string ClientEffectFilterOption = "Client Effects";
        private const string AllAnimationFilterOption = "All";
        private const string NormalAnimationFilterOption = "Normal Animations";
        private const string AmbientPerformanceFilterOption = "Ambient Performances";
        private const string AllMaterialFilterOption = "All";
        private const string NormalMaterialFilterOption = "Normal Materials";
        private const string MaterialInstanceConstantFilterOption = "MaterialInstanceConstant";
        private const string MaterialUsageFilterDelimiter = ", ";
        private const string AllMaterialTextureTypeFilterOption = "All";
        private const string AllMaterialTextureCountFilterOption = "All";
        private const string AllMaterialTextureParameterFilterOption = "All";
        private const string AllTextureFilterOption = "All";
        private const string AllSequenceEventFilterOption = "All";
        private const string ActivateRemoteEventFilterOption = "Activate Remote Events";
        private const string ConsoleCommandFilterOption = "Console Commands";
        private const string RemoteEventFilterOption = "Remote Events";
        private const string ConsoleEventFilterOption = "Console Events";
        private const string AllLineSearchColumnsOption = "All Columns";
        private const string SpeakerLineSearchColumn = "Speaker";
        private const string TlkStringRefLineSearchColumn = "TLK String Ref";
        private const string LineTextSearchColumn = "Line";
        private const string LineConversationSearchColumn = "Line Conversation";
        private const string FileLineSearchColumn = "File";
        private const string LocationLineSearchColumn = "Location";
        private const string AllTlkSourceFilterOption = "All TLKs";
        private const string AllTlkStringsFilterOption = "All Strings";

        private const string AllActorTypeFilterOption = "All";
        private const string StuntActorFilterOption = "SFXStuntActor";
        private const string SkeletalMeshActorFilterOption = "SFXSkeletalMeshActor";
        private const string PawnFilterOption = "SFXPawn";
        private const string PointOfInterestFilterOption = "SFXPointOfInterest";

        public sealed record MaterialSelectionResult(MaterialRecord Material);

        public sealed class AssetImportQueueItem
        {
            public string DisplayName { get; init; }
            public string AssetType { get; init; }
            public int FileKey { get; init; }
            public int UIndex { get; init; }
            public string ResolvedFilePath { get; init; }
        }

        private enum OutdatedDatabaseAction
        {
            Cancel,
            RebuildCurrentGame,
            RebuildAllGames
        }

        private string _selectedMeshTypeFilter = AllMeshFilterOption;
        public string SelectedMeshTypeFilter
        {
            get => _selectedMeshTypeFilter;
            set
            {
                if (SetProperty(ref _selectedMeshTypeFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _selectedTlkSourceFilter = AllTlkSourceFilterOption;
        public string SelectedTlkSourceFilter
        {
            get => _selectedTlkSourceFilter;
            set
            {
                if (SetProperty(ref _selectedTlkSourceFilter, value))
                {
                    RefreshTlkDisplayRecords();
                }
            }
        }

        private TlkDisplayRecord _selectedTlkString;
        public TlkDisplayRecord SelectedTlkString
        {
            get => _selectedTlkString;
            set
            {
                if (SetProperty(ref _selectedTlkString, value))
                {
                    tlkUsagesPanel?.RefreshFilter();
                }
            }
        }

        private string _selectedActorTypeFilter = AllActorTypeFilterOption;
        public string SelectedActorTypeFilter
        {
            get => _selectedActorTypeFilter;
            set
            {
                if (SetProperty(ref _selectedActorTypeFilter, value))
                {
                    Filter();
                }
            }
        }

        private bool _searchActorsByTag;
        public bool SearchActorsByTag
        {
            get => _searchActorsByTag;
            set
            {
                if (SetProperty(ref _searchActorsByTag, value))
                {
                    OnPropertyChanged(nameof(ActorResultsHeader));
                    UpdateActorFilterWatermark();
                    Filter();
                }
            }
        }

        public string ActorResultsHeader => SearchActorsByTag ? "Tags" : "Actors";

        private readonly List<(string SourceName, Dictionary<int, string> Values)> _loadedTlkSources = [];
        private readonly Dictionary<int, string> _mergedTlkValues = [];
        private readonly Dictionary<int, TlkStringRecord> _tlkUsageLookup = [];
        private bool _hasLoadedGestureTlkValues;
        private int _gestureTlkVersion;
        public int GestureTlkVersion
        {
            get => _gestureTlkVersion;
            private set => SetProperty(ref _gestureTlkVersion, value);
        }
        private bool _materialFiltersDirty;
        private bool _textureFiltersDirty;
        private bool _morphFacesDirty;

        internal MaterialEditorExportLoader MaterialEditorExportLoader_Control { get; private set; }
        internal MeshRenderer MeshRendererTab_MeshRenderer { get; private set; }
        internal TextureViewerExportLoader EmbeddedTextureViewerTab_EmbeddedTextureViewer { get; private set; }
        internal BIKExternalExportLoader BIKExternalExportLoaderTab_BIKExternalExportLoader { get; private set; }
        internal Soundpanel SoundpanelWPF_ADB { get; private set; }
        internal GesturePreviewExportLoader GesturePreviewControl { get; private set; }
        internal BioMorphFaceEditor MorphPreviewControl { get; private set; }

        private MaterialEditorExportLoader EnsureMaterialEditorControl()
        {
            if (MaterialEditorExportLoader_Control == null && MaterialEditorHost != null)
            {
                MaterialEditorExportLoader_Control = new MaterialEditorExportLoader
                {
                    IsReadOnly = true,
                    ShowSaveBar = false,
                    AlwaysLoadData = true
                };
                MaterialEditorHost.Content = MaterialEditorExportLoader_Control;
            }
            return MaterialEditorExportLoader_Control;
        }

        private MeshRenderer EnsureMeshRendererControl()
        {
            if (MeshRendererTab_MeshRenderer == null && MeshRendererHost != null)
            {
                MeshRendererTab_MeshRenderer = new MeshRenderer { Visibility = Visibility.Visible };
                MeshRendererHost.Content = MeshRendererTab_MeshRenderer;
            }
            return MeshRendererTab_MeshRenderer;
        }

        private TextureViewerExportLoader EnsureTextureViewerControl()
        {
            if (EmbeddedTextureViewerTab_EmbeddedTextureViewer == null && EmbeddedTextureViewerHost != null)
            {
                EmbeddedTextureViewerTab_EmbeddedTextureViewer = new TextureViewerExportLoader
                {
                    ViewerModeOnly = true,
                    Visibility = Visibility.Visible
                };
                EmbeddedTextureViewerHost.Content = EmbeddedTextureViewerTab_EmbeddedTextureViewer;
            }
            return EmbeddedTextureViewerTab_EmbeddedTextureViewer;
        }

        internal BIKExternalExportLoader EnsureBikExternalControl()
        {
            if (BIKExternalExportLoaderTab_BIKExternalExportLoader == null && BIKExternalExportLoaderHost != null)
            {
                BIKExternalExportLoaderTab_BIKExternalExportLoader = new BIKExternalExportLoader
                {
                    ViewerModeOnly = true,
                    Visibility = Visibility.Visible
                };
                BIKExternalExportLoaderHost.Content = BIKExternalExportLoaderTab_BIKExternalExportLoader;
            }
            return BIKExternalExportLoaderTab_BIKExternalExportLoader;
        }

        private Soundpanel EnsureSoundpanelControl()
        {
            if (SoundpanelWPF_ADB == null && SoundpanelHost != null)
            {
                SoundpanelWPF_ADB = new Soundpanel { PlayBackOnlyMode = true };
                SoundpanelHost.Content = SoundpanelWPF_ADB;
            }
            return SoundpanelWPF_ADB;
        }

        private GesturePreviewExportLoader EnsureGesturePreviewControl()
        {
            if (GesturePreviewControl == null && GesturePreviewHost != null)
            {
                GesturePreviewControl = new GesturePreviewExportLoader();
                GesturePreviewHost.Content = GesturePreviewControl;
            }
            return GesturePreviewControl;
        }

        private BioMorphFaceEditor EnsureMorphPreviewControl()
        {
            if (MorphPreviewControl == null && MorphPreviewHost != null)
            {
                MorphPreviewControl = new BioMorphFaceEditor { IsMorphEditorReadOnly = true };
                MorphPreviewHost.Content = MorphPreviewControl;
            }
            return MorphPreviewControl;
        }
        private int _tlkLoadVersion;
        private CancellationTokenSource _tlkLoadCts;
        private int _ambPerfLoadVersion;
        private static readonly ConcurrentDictionary<(MEGame Game, MELocalization Localization), (List<(string SourceName, Dictionary<int, string> Values)> Sources, Dictionary<int, string> Merged)> CachedGameTlks = new();

        private string _selectedSequenceEventTypeFilter = AllSequenceEventFilterOption;
        public string SelectedSequenceEventTypeFilter
        {
            get => _selectedSequenceEventTypeFilter;
            set
            {
                if (SetProperty(ref _selectedSequenceEventTypeFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _selectedMaterialTextureNameFilter = string.Empty;
        public string SelectedMaterialTextureNameFilter
        {
            get => _selectedMaterialTextureNameFilter;
            set
            {
                if (SetProperty(ref _selectedMaterialTextureNameFilter, value))
                {
                    Filter();
                }
            }
        }

        private bool _isRefreshingMaterialTextureFilters;
        private bool _isRefreshingMaterialUsageFilters;

        private string _selectedMaterialTypeFilter = AllMaterialFilterOption;
        public string SelectedMaterialTypeFilter
        {
            get => _selectedMaterialTypeFilter;
            set
            {
                if (SetProperty(ref _selectedMaterialTypeFilter, value))
                {
                    ApplyMaterialTypeFilter();
                    RefreshMaterialTextureDropdownFilters(preserveSelections: true);
                    Filter();
                }
            }
        }

        private string _selectedMaterialUsageFilters = string.Empty;
        private HashSet<string> _cachedMaterialUsageFilterSet = new(StringComparer.OrdinalIgnoreCase);
        public string SelectedMaterialUsageFilters
        {
            get => _selectedMaterialUsageFilters;
            set
            {
                if (SetProperty(ref _selectedMaterialUsageFilters, value))
                {
                    _cachedMaterialUsageFilterSet = ParseSelectedMaterialUsageFilters(value);
                    if (_isRefreshingMaterialUsageFilters)
                    {
                        return;
                    }

                    RefreshMaterialTextureDropdownFilters(preserveSelections: true);
                    Filter();
                }
            }
        }

        private string _selectedAnimationTypeFilter = AllAnimationFilterOption;
        public string SelectedAnimationTypeFilter
        {
            get => _selectedAnimationTypeFilter;
            set
            {
                if (SetProperty(ref _selectedAnimationTypeFilter, value))
                {
                    ApplyAnimationTypeFilter();
                    Filter();
                }
            }
        }

        private string _selectedVfxTypeFilter = AllVfxFilterOption;
        public string SelectedVfxTypeFilter
        {
            get => _selectedVfxTypeFilter;
            set
            {
                if (SetProperty(ref _selectedVfxTypeFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _selectedTextureCategoryFilter = TextureFilter.AllCategory;
        public string SelectedTextureCategoryFilter
        {
            get => _selectedTextureCategoryFilter;
            set
            {
                if (SetProperty(ref _selectedTextureCategoryFilter, value))
                {
                    RefreshTextureDropdownFilters(resetCategory: false);
                    Filter();
                }
            }
        }

        private string _selectedTextureTypeFilter = AllTextureFilterOption;
        public string SelectedTextureTypeFilter
        {
            get => _selectedTextureTypeFilter;
            set
            {
                if (SetProperty(ref _selectedTextureTypeFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _selectedTextureSizeFilter = AllTextureFilterOption;
        public string SelectedTextureSizeFilter
        {
            get => _selectedTextureSizeFilter;
            set
            {
                if (SetProperty(ref _selectedTextureSizeFilter, value))
                {
                    Filter();
                }
            }
        }

        private string _selectedLineSearchColumn = AllLineSearchColumnsOption;
        public string SelectedLineSearchColumn
        {
            get => _selectedLineSearchColumn;
            set
            {
                if (SetProperty(ref _selectedLineSearchColumn, value))
                {
                    ScheduleLineSearchFilter();
                }
            }
        }

        private string _lineSearchText;
        public string LineSearchText
        {
            get => _lineSearchText;
            set
            {
                if (SetProperty(ref _lineSearchText, value))
                {
                    ScheduleLineSearchFilter();
                }
            }
        }

        private FrameworkElement _classInfoActiveButton;
        private FrameworkElement _classInfoLastClosedButton;
        private DateTime _classInfoClosedAtUtc;

        private void ClassRecordInfoButton_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: ClassRecord classRecord } button)
            {
                return;
            }

            ClassHelpContent info = UnrealClassHelp.ResolveClass(CurrentGame, classRecord.Class, classRecord.SuperClass);
            string userNote = UserHelpNotesStore.GetNote(info.NoteKey);
            button.ToolTip = string.IsNullOrWhiteSpace(userNote)
                ? info.Summary
                : $"{info.Summary}\nYour notes: {userNote}";
        }

        private void ClassRecordInfoButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: ClassRecord classRecord } button)
            {
                return;
            }

            e.Handled = true;
            ClassHelpContent info = UnrealClassHelp.ResolveClass(CurrentGame, classRecord.Class, classRecord.SuperClass);
            ToggleOrShowClassInfoPopup(button, info.NoteKey, info.Title, info.Subtitle, info.Description);
        }

        private void ClassPropertyInfoButton_ToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: PropertyRecord propRecord } button)
            {
                return;
            }

            PropertyHelpContent info = InterpreterPropertyHelp.ResolveClassProperty(
                CurrentGame,
                SelectedClass?.Class,
                propRecord.Property,
                propRecord.Type);
            string userNote = UserHelpNotesStore.GetNote(info.NoteKey);
            button.ToolTip = string.IsNullOrWhiteSpace(userNote)
                ? info.Summary
                : $"{info.Summary}\nYour notes: {userNote}";
        }

        private void ClassPropertyInfoButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: PropertyRecord propRecord } button)
            {
                return;
            }

            e.Handled = true;
            PropertyHelpContent info = InterpreterPropertyHelp.ResolveClassProperty(
                CurrentGame,
                SelectedClass?.Class,
                propRecord.Property,
                propRecord.Type);
            ToggleOrShowClassInfoPopup(button, info.NoteKey, info.Title, info.Subtitle, info.Description);
        }

        private void ToggleOrShowClassInfoPopup(FrameworkElement button, string noteKey, string title, string subtitle, string description)
        {
            if (ClassInfo_Popup is null || ClassInfo_Content is null)
            {
                return;
            }

            if (ClassInfo_Popup.IsOpen && ReferenceEquals(_classInfoActiveButton, button))
            {
                CloseClassInfoPopup();
                return;
            }

            if (ReferenceEquals(_classInfoLastClosedButton, button)
                && (DateTime.UtcNow - _classInfoClosedAtUtc).TotalMilliseconds < 250)
            {
                _classInfoLastClosedButton = null;
                return;
            }

            ClassInfo_Content.LoadContent(noteKey, title, subtitle, description);
            ClassInfo_Popup.PlacementTarget = button;
            _classInfoActiveButton = button;
            _classInfoLastClosedButton = null;
            ClassInfo_Popup.IsOpen = true;
        }

        private void ClassInfoContent_CloseRequested(object sender, EventArgs e)
        {
            CloseClassInfoPopup();
        }

        private void ClassInfo_Popup_Closed(object sender, EventArgs e)
        {
            ClassInfo_Content?.CommitUserNotes();
            _classInfoLastClosedButton = _classInfoActiveButton;
            _classInfoClosedAtUtc = DateTime.UtcNow;
            _classInfoActiveButton = null;
        }

        private void CloseClassInfoPopup()
        {
            ClassInfo_Content?.CommitUserNotes();
            if (ClassInfo_Popup is not null)
            {
                ClassInfo_Popup.IsOpen = false;
                ClassInfo_Popup.PlacementTarget = null;
            }
            _classInfoActiveButton = null;
            _classInfoLastClosedButton = null;
        }

        private ClassRecord _selectedClass;
        public ClassRecord SelectedClass
        {
            get => _selectedClass;
            set
            {
                if (SetProperty(ref _selectedClass, value))
                {
                    UpdateSelectedClassUsages();
                }
            }
        }

        private ICollection<ClassUsage> _selectedClassUsages;
        public ICollection<ClassUsage> SelectedClassUsages
        {
            get => _selectedClassUsages;
            set => SetProperty(ref _selectedClassUsages, value);
        }

        private bool _showAllClassUsages;
        public bool ShowAllClassUsages
        {
            get => _showAllClassUsages;
            set
            {
                if (SetProperty(ref _showAllClassUsages, value))
                {
                    UpdateSelectedClassUsages();
                }
            }
        }

        public ObservableCollectionExtended<PlotUsage> SelectedPlotUsages { get; set; } = new();

        public record FileDirPair(string FileName, string Directory, int Mount);

        private ConcurrentAssetDB GeneratedDB = new();

        /// <summary>
        /// All items in the queue
        /// </summary>
        private List<SingleFileScanner> AllDumpingItems;

        private CancellationTokenSource _lineTlkCts;
        private int _lineTlkVersion;
        private Dictionary<int, string> _filePathIndex;
        private CancellationTokenSource _filePathIndexCts;
        private bool _suppressFilter;
        private System.Runtime.CompilerServices.ConditionalWeakTable<ConvoLine, ConvoLineUsageDisplayGroup> _lineUsageDisplayCache = new();

        private ActionBlock<SingleFileScanner> ProcessingQueue;
        /// <summary>
        /// Cancelation of dumping
        /// </summary>
        private bool DumpCanceled;

        /// <summary>
        /// used to switch queue countdown on
        /// </summary>
        public bool isProcessing;
        private CancellationTokenSource cancelloading;
        private bool _isGeneratingAllDatabases;
        private readonly Dictionary<MEGame, string> _allGamesProgressStatus = new();
        private string _currentOverallOperationText;
        public string CurrentOverallOperationText
        {
            get => _currentOverallOperationText;
            set => SetProperty(ref _currentOverallOperationText, value);
        }
        private int _overallProgressValue;
        public int OverallProgressValue
        {
            get => _overallProgressValue;
            set
            {
                if (SetProperty(ref _overallProgressValue, value) && OverallProgressMaximum > 0)
                {
                    TaskbarHelper.SetProgress(value, OverallProgressMaximum);
                }
            }
        }

        private int _overallProgressMaximum;
        public int OverallProgressMaximum
        {
            get => _overallProgressMaximum;
            set => SetProperty(ref _overallProgressMaximum, value);
        }
        private IMEPackage meshPcc;
        private IMEPackage textPcc;
        private Stream textPccStream;
        private IMEPackage audioPcc;
        private IMEPackage animPcc;
        private IMEPackage materialPreviewPcc;
        private IMEPackage vfxPreviewPcc;
        private IMEPackage morphPreviewPcc;
        private MEGame? _animPreviewActorGame;
        private readonly List<MorphFaceAsset> _morphFaceAssets = [];
        private MorphFaceUsage _morphPreviewUsage;
        private List<MeshRecord> _animPreviewMeshes = [];
        private readonly Dictionary<PreviewActorModelComponent, MeshRecord> _selectedAnimPreviewMeshes = [];
        private List<MeshRecord> _vfxPreviewMeshes = [];
        private readonly Dictionary<PreviewActorModelComponent, MeshRecord> _selectedVfxPreviewMeshes = [];
        private readonly Dictionary<PreviewActorModelComponent, IMEPackage> _vfxPreviewActorPackages = [];
        private Dictionary<string, List<MaterialRecord>> _vfxMaterialFallbackIndex;
        private Dictionary<string, List<TextureRecord>> _vfxTextureFallbackIndex;
        private (MEGame Game, int MaterialCount, int TextureCount, MaterialRecord FirstMaterial, TextureRecord FirstTexture) _vfxFallbackIndexKey;
        private MEGame? _vfxPreviewActorGame;
        private IMEPackage gesturePreviewPcc;
        private readonly PackageCache _animPreviewPackageCache = new();
        private readonly PackageCache _animPreviewMeshPackageCache = new();
        private IMEPackage _ambPerfMasterPcc;
        private const string AmbientLeFolderName = "AmbientLE";
        private const string AmbientLePackageName = "AmbientLE3.pcc";
        private List<AmbPerfStep> _ambPerfAnimQueue;
        private int _ambPerfAnimIndex;
        private int _ambPerfVersion;
        private int _ambPerfZeroDurationSteps;

        private string _ambPerfMasterPccPath;
        public string AmbPerfMasterPccPath
        {
            get => _ambPerfMasterPccPath;
            set => SetProperty(ref _ambPerfMasterPccPath, value);
        }
        private GridViewColumnHeader _lastHeaderClicked = null;
        private ListSortDirection _lastDirection = ListSortDirection.Ascending;

        private Tuple<string, string, int, string, bool> _currentConvo = new(null, null, -1, null, false); //ConvoName, FileName, export, contentdir, isAmbient
        public Tuple<string, string, int, string, bool> CurrentConvo
        {
            get => _currentConvo;
            set => SetProperty(ref _currentConvo, value);
        }
        public sealed record SpeakerFilterItem(string Tag, string Display)
        {
            public override string ToString() => Display;
        }

        public ObservableCollectionExtended<SpeakerFilterItem> SpeakerList { get; } = new();
        public ObservableCollectionExtended<string> AllGamesScanProgress { get; } = new();
        private bool _isGettingTLKs;
        public bool IsGettingTLKs
        {
            get => _isGettingTLKs;
            set => SetProperty(ref _isGettingTLKs, value);
        }
        public const string CustomListDesc = "Custom File Lists allow the database to be filtered so only assets that are in certain files or groups of files are shown. Lists can be saved/reloaded.";
        public ICommand GenerateDBCommand { get; set; }
        public ICommand GenerateAllDBCommand { get; set; }
        public ICommand GenerateCutsceneCorpusCommand { get; set; }
        public ICommand RebuildCutsceneCorpusCommand { get; set; }
        public ICommand OpenCutsceneCorpusFolderCommand { get; set; }
        public ICommand SaveDBCommand { get; set; }
        public ICommand SwitchMECommand { get; set; }
        public ICommand CancelDumpCommand { get; set; }
        public ICommand OpenSourcePkgCommand { get; set; }
        public ICommand GoToSuperclassCommand { get; set; }
        public ICommand OpenUsagePkgCommand { get; set; }
        public ICommand OpenInAnimViewerCommand { get; set; }
        public ICommand ExportToPSACommand { get; set; }
        public ICommand OpenInAnimationImporterCommand { get; set; }
        public ICommand OpenInLevelEditorCommand { get; set; }
        public ICommand SetFilterCommand { get; set; }
        public ICommand SetCRCCommand { get; set; }
        public ICommand FilterFilesCommand { get; set; }
        public ICommand LoadFileListCommand { get; set; }
        public ICommand SaveFileListCommand { get; set; }
        public ICommand EditFileListCommand { get; set; }
        public ICommand CopyToClipboardCommand { get; set; }
        public ICommand OpenInWindowsExplorerCommand { get; set; }
        public ICommand OpenInPlotDBCommand { get; set; }
        public ICommand OpenPEDefinitionCommand { get; set; }
        public ICommand TogglePlotFavoriteCommand { get; set; }
        public ICommand AddPlotElementCommand { get; set; }
        public ICommand RemoveCustomPlotElementCommand { get; set; }
        public ICommand NewPlotCategoryCommand { get; set; }
        public ICommand RenamePlotCategoryCommand { get; set; }
        public ICommand DeletePlotCategoryCommand { get; set; }
        public ICommand ExportPlotsToExcelCommand { get; set; }
        public ICommand SetPlotSemanticLabelCommand { get; set; }
        public ICommand ClearPlotSemanticLabelCommand { get; set; }

        private const string BuiltInFavoritesCategoryDisplay = "★ Favorites";
        public ObservableCollectionExtended<string> PlotCategoryNames { get; } = new() { BuiltInFavoritesCategoryDisplay };

        private string _selectedPlotCategory = BuiltInFavoritesCategoryDisplay;
        public string SelectedPlotCategory
        {
            get => _selectedPlotCategory;
            set
            {
                string next = string.IsNullOrWhiteSpace(value) ? BuiltInFavoritesCategoryDisplay : value;
                if (SetProperty(ref _selectedPlotCategory, next))
                {
                    RefreshFavoritePlotCollections(CurrentGame, refreshCategoryNames: false);
                    if (currentView == 9 && tabCtrl_plotUsage?.SelectedIndex == 5)
                    {
                        Filter();
                        PlotRecord selectedRecord = GetSelectedPlotRecord();
                        SelectedPlotUsages.Clear();
                        if (selectedRecord != null)
                        {
                            SelectedPlotUsages.AddRange(selectedRecord.Usages);
                        }
                        RefreshUsageView(lstbx_PlotUsages);
                        SyncSelectedPlotSemanticLabel();
                    }
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        private bool IsCustomPlotCategorySelected =>
            !string.IsNullOrWhiteSpace(SelectedPlotCategory)
            && !string.Equals(SelectedPlotCategory, BuiltInFavoritesCategoryDisplay, StringComparison.Ordinal);

        public string AddPlotElementButtonText => GetActivePlotRecordType() switch
        {
            PlotRecordType.Bool => "+ Add Bool",
            PlotRecordType.Int => "+ Add Int",
            PlotRecordType.Float => "+ Add Float",
            PlotRecordType.Transition => "+ Add Transition",
            PlotRecordType.Conditional => "+ Add Conditional",
            _ => "+ Add Plot"
        };

        public List<PlotRecord> FavoritePlotBools { get; } = new();
        public List<PlotRecord> FavoritePlotInts { get; } = new();
        public List<PlotRecord> FavoritePlotFloats { get; } = new();
        public List<PlotRecord> FavoritePlotTransitions { get; } = new();
        public List<PlotRecord> FavoritePlotConditionals { get; } = new();

        private PlotRecord _semanticLabelTargetRecord;
        private bool _isUpdatingPlotSemanticLabelTextBox;
        private bool _hasSelectedPlotSemanticLabel;
        private string _plotSemanticLabelWatermark = "Add semantic label (saved locally without modifying game files)...";
        private string _plotSemanticLabelToolTip;

        public bool CanEditPlotSemanticLabel =>
            currentView == 9
            && CurrentGame != MEGame.Unknown
            && GetSelectedPlotRecord() != null;

        public bool HasSelectedPlotSemanticLabel
        {
            get => _hasSelectedPlotSemanticLabel;
            set => SetProperty(ref _hasSelectedPlotSemanticLabel, value);
        }

        public string PlotSemanticLabelWatermark
        {
            get => _plotSemanticLabelWatermark;
            set => SetProperty(ref _plotSemanticLabelWatermark, value);
        }

        public string PlotSemanticLabelToolTip
        {
            get => _plotSemanticLabelToolTip;
            set => SetProperty(ref _plotSemanticLabelToolTip, value);
        }
        public ICommand ChangeLocalizationCommand { get; set; }
        public ICommand BrowseAmbPerfMasterPccCommand { get; set; }
        public ICommand ClearAmbPerfMasterPccCommand { get; set; }
        public ICommand AddToImportQueueCommand { get; set; }
        public ICommand RemoveFromQueueCommand { get; set; }
        public ICommand ImportAllCommand { get; set; }

        private bool CanCancelDump()
        {
            if (_cutsceneCorpusCancellation is not null)
            {
                return !_cutsceneCorpusCancellation.IsCancellationRequested;
            }
            return ProcessingQueue != null && ProcessingQueue.Completion.Status == TaskStatus.WaitingForActivation && !DumpCanceled;
        }

        private bool IsClassSelected(object obj)
        {
            return currentView == 1 && lstbx_Classes?.SelectedIndex >= 0;
        }

        private bool IsUsageSelected(object obj)
        {
            return (currentView == 1 && lstbx_Usages?.SelectedIndex >= 0)
                || (currentView == 2 && materialsUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 3 && meshesUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 4 && texturesUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 5 && animationsUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 6 && vfxUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 7 && guiUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 8 && lstbx_Lines?.SelectedIndex >= 0)
                || (currentView == 9 && lstbx_PlotUsages?.SelectedIndex >= 0)
                || (currentView == 10 && sequenceEventsUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 11 && tlkUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 12 && actorsUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 13 && gestureTracksUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 14 && trackPropsUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 15 && morphUsagesPanel?.SelectedIndex >= 0)
                || (currentView == 0 && lstbx_Files?.SelectedItems.OfType<FileDirPair>().Any(IsNotCND) == true);
        }

        private bool CanOpenInLevelEditor() =>
            CurrentGame.IsLEGame() && currentView == 0 && lstbx_Files.SelectedItems.OfType<FileDirPair>().Any(IsNotCND);

        private bool IsNotCND(object obj)
        {
            if (obj != null && obj is FileDirPair fdp)
            {
                return !fdp.FileName.EndsWith(".cnd", StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }

        private bool CanSetFilter(object obj)
        {
            if (obj is "") // This makes the LODGroups submenu work.
            {
                return true;
            }
            // If we did a better job of MVVM we wouldn't need to do this much reflection, but I just want it to work
            // IE we could put the command on the AssetFilter or on the AssetSpecification
            var tabIndex = obj switch
            {
                IAssetSpecification<ClassRecord> => 1,
                IAssetSpecification<MaterialRecord> => 2,
                IAssetSpecification<MeshRecord> => 3,
                IAssetSpecification<TextureRecord> => 4,
                IAssetSpecification<AnimationRecord> => 5,
                IAssetSpecification<ParticleSysRecord> => 6,
                _ => -1
            };

            return currentView == tabIndex;
        }

        private bool CanUseAnimViewer(object obj)
        {
            return currentView == 5
                && CurrentGame == MEGame.ME3
                && lstbx_Anims?.SelectedIndex >= 0
                && !((lstbx_Anims?.SelectedItem as AnimationRecord)?.IsAmbPerf ?? true);
        }

        private bool IsAnimSequenceSelected() => currentView == 5 && lstbx_Anims.SelectedIndex >= 0 && !((lstbx_Anims.SelectedItem as AnimationRecord)?.IsAmbPerf ?? true);

        private bool IsPlotElementSelected() => GetSelectedPlotRecord() != null;

        #endregion

        #region Startup/Exit

        public AssetDatabaseWindow() : base("Asset Database", true)
        {
            LoadCommands();
            AssetFilters = new AssetFilters(FileListFilter);

            //Get default db / game
            CurrentDBPath = Settings.AssetDBPath;
            Enum.TryParse(Settings.AssetDBGame, out MEGame game);
            CurrentGame = game;

            _lineSearchDebounceTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };

            _lineSearchDebounceTimer.Tick += (_, _) =>
            {
                _lineSearchDebounceTimer.Stop();
                if (currentView == 8)
                {
                    Filter();
                }
            };

            ImportQueue.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasImportQueueItems));
            EnsureMaterialTextureCriteria();
            EnsureGestureCriteria();
            InitializeComponent();
            InitializeCopyNameMenus();
            AnimPreviewControl.SceneViewer.ResourcesCreated += AnimPreview_ResourcesCreated;
            ScottinaPreset.Applied += OnScottinaPresetApplied;
            PlotDatabases.UserPlotLabelChanged += OnUserPlotLabelChanged;
            PlotDatabases.UserPlotFavoriteChanged += OnUserPlotFavoriteChanged;
            PlotDatabases.UserCustomPlotElementChanged += OnUserCustomPlotElementChanged;
            PlotDatabases.UserPlotCategoriesChanged += OnUserPlotCategoriesChanged;
        }

        public AssetDatabaseWindow(MEGame game, bool materialSelectionMode, bool selectMaterialInstancesOnly, string initialMaterialSearchText = null) : this()
        {
            CurrentGame = game;
            _isMaterialSelectionMode = materialSelectionMode;
            _selectMaterialInstancesOnly = selectMaterialInstancesOnly;
            _initialMaterialSearchText = initialMaterialSearchText?.Trim();
        }

        private AssetDatabaseWindow(MEGame game, Action<IReadOnlyList<AssetImportQueueItem>> importCallback, bool meshesOnly) : this()
        {
            CurrentGame = game;
            _isImportMode = true;
            _importMeshesOnly = meshesOnly;
            _importCallback = importCallback;
            OnPropertyChanged(nameof(IsImportMode));
        }

        public static void ShowMaterialPicker(Window owner, MEGame game, bool selectMaterialInstancesOnly, Action<MaterialSelectionResult> onMaterialSelected, string initialMaterialSearchText = null)
        {
            var picker = new AssetDatabaseWindow(game, true, selectMaterialInstancesOnly, initialMaterialSearchText)
            {
                Owner = owner,
                WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
            };

            picker._materialSelectionHandler = onMaterialSelected;
            picker.Show();
            picker.Activate();
        }

        public static void OpenForImport(Window owner, MEGame game, Action<IReadOnlyList<AssetImportQueueItem>> callback, bool meshesOnly = false)
        {
            var importer = new AssetDatabaseWindow(game, callback, meshesOnly)
            {
                Owner = owner,
                WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
            };
            importer.Show();
            importer.Activate();
        }

        //the game to open on, in place of the last one used
        private readonly MEGame? openOnGame;

        /// <summary>Opens on <paramref name="game"/>'s database, or on its lack of one</summary>
        public AssetDatabaseWindow(MEGame game) : this()
        {
            openOnGame = game;
        }

        private bool CanRunDatabaseCommand() => !IsBusy && !isProcessing && _cutsceneCorpusCancellation is null;

        private void LoadCommands()
        {
            GenerateDBCommand = new GenericCommand(GenerateDatabase, CanRunDatabaseCommand);
            GenerateAllDBCommand = new GenericCommand(GenerateAllDatabases, CanRunDatabaseCommand);
            GenerateCutsceneCorpusCommand = new GenericCommand(() => GenerateCutsceneCorpus(rebuild: false), () => _cutsceneCorpusCancellation is null && !isProcessing && !IsBusy);
            RebuildCutsceneCorpusCommand = new GenericCommand(() => GenerateCutsceneCorpus(rebuild: true), () => _cutsceneCorpusCancellation is null && !isProcessing && !IsBusy);
            OpenCutsceneCorpusFolderCommand = new GenericCommand(() => OpenCutsceneCorpusFolder());
            SaveDBCommand = new GenericCommand(SaveDatabase, CanRunDatabaseCommand);
            SetFilterCommand = new RelayCommand(SetFilters, CanSetFilter);
            SwitchMECommand = new RelayCommand(SwitchGame,
                param => CanRunDatabaseCommand() && (!_importMeshesOnly || Equals(param, CurrentGame.ToString())));
            CancelDumpCommand = new RelayCommand(CancelDump, _ => CanCancelDump());
            OpenSourcePkgCommand = new RelayCommand(OpenSourcePkg, IsClassSelected);
            GoToSuperclassCommand = new RelayCommand(GoToSuperClass, IsClassSelected);
            OpenUsagePkgCommand = new RelayCommand(OpenUsagePkg, IsUsageSelected);
            SetCRCCommand = new RelayCommand(SetCRCScan);
            OpenInAnimViewerCommand = new RelayCommand(OpenInAnimViewer, CanUseAnimViewer);
            ExportToPSACommand = new GenericCommand(ExportToPSA, IsAnimSequenceSelected);
            OpenInAnimationImporterCommand = new GenericCommand(OpenInAnimationImporter, IsAnimSequenceSelected);
            OpenInLevelEditorCommand = new GenericCommand(OpenInLevelEditor, CanOpenInLevelEditor);
            FilterFilesCommand = new RelayCommand(SetFilters);
            LoadFileListCommand = new GenericCommand(LoadCustomFileList);
            SaveFileListCommand = new GenericCommand(SaveCustomFileList);
            EditFileListCommand = new RelayCommand(EditCustomFileList);
            CopyToClipboardCommand = new RelayCommand(CopyStringToClipboard, _ => lstbx_Lines?.SelectedItem is ConvoLine);
            OpenInWindowsExplorerCommand = new RelayCommand(OpenFileInWindowsExplorer, IsUsageSelected);
            OpenInPlotDBCommand = new GenericCommand(OpenInPlotDB, IsPlotElementSelected);
            OpenPEDefinitionCommand = new GenericCommand(OpenPEDefinitionInToolset, IsPlotElementSelected);
            TogglePlotFavoriteCommand = new GenericCommand(ToggleSelectedPlotFavorite, () => CanEditPlotSemanticLabel);
            AddPlotElementCommand = new GenericCommand(AddPlotElementFromInputs, CanAddPlotElement);
            RemoveCustomPlotElementCommand = new GenericCommand(RemoveSelectedCustomPlotElement, CanRemoveSelectedCustomPlotElement);
            NewPlotCategoryCommand = new GenericCommand(CreateNewPlotCategory, CanAddPlotElement);
            RenamePlotCategoryCommand = new GenericCommand(RenameSelectedPlotCategory, () => CanAddPlotElement() && IsCustomPlotCategorySelected);
            DeletePlotCategoryCommand = new GenericCommand(DeleteSelectedPlotCategory, () => CanAddPlotElement() && IsCustomPlotCategorySelected);
            ExportPlotsToExcelCommand = new GenericCommand(ExportPlotsToExcel, CanAddPlotElement);
            SetPlotSemanticLabelCommand = new GenericCommand(PromptSetPlotSemanticLabel, () => CanEditPlotSemanticLabel);
            ClearPlotSemanticLabelCommand = new GenericCommand(ClearPlotSemanticLabel, () => CanEditPlotSemanticLabel && HasSelectedPlotSemanticLabel);
            ChangeLocalizationCommand = new RelayCommand((e) => { Localization = (MELocalization)e; });
            BrowseAmbPerfMasterPccCommand = new GenericCommand(BrowseAmbPerfMasterPcc);
            ClearAmbPerfMasterPccCommand = new GenericCommand(ClearAmbPerfMasterPcc, () => AmbPerfMasterPccPath != null);
            AddToImportQueueCommand = new GenericCommand(AddCurrentSelectionToImportQueue, CanAddToImportQueue);
            RemoveFromQueueCommand = new RelayCommand(RemoveFromImportQueue);
            ImportAllCommand = new GenericCommand(ExecuteImportAll, () => HasImportQueueItems);
        }

        private void AssetDB_Loaded(object sender, RoutedEventArgs e)
        {
            if (openOnGame is { } requestedGame)
            {
                SwitchGame(requestedGame.ToString());
            }
            else if (_isImportMode || (CurrentDBPath != null && CurrentDBPath.EndsWith("zip") && File.Exists(CurrentDBPath) && CurrentGame != MEGame.Unknown && CurrentGame != MEGame.UDK))
            {
                SwitchGame(CurrentGame.ToString());
            }
            else
            {
                CurrentDBPath = null;
                var gameDbToLoad = "ME3";
                if (Enum.TryParse<MEGame>(Settings.AssetDB_DefaultGame, out var game))
                {
                    gameDbToLoad = game.ToString();
                }
                SwitchGame(gameDbToLoad);
            }

            if (_isMaterialSelectionMode)
            {
                ConfigureMaterialSelectionMode();
            }

            if (_isImportMode)
            {
                ConfigureImportMode();
            }

            Activate();
        }

        private void OnScottinaPresetApplied(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => OnScottinaPresetApplied(sender, e));
                return;
            }

            // Keep the loaded database and preview package available for this session.
            // Their unchanged values must not replace the restored launch preferences.
            sessionPreferencesBeforePreset = (CurrentDBPath, CurrentGame, AmbPerfMasterPccPath);
            foreach (var materialClass in AssetFilters.MaterialFilter.Types.OfType<MaterialClassSpec>()
                         .Where(specification => !specification.IsMaterial))
            {
                materialClass.IsSelected = Settings.AssetDB_HideMICs;
            }
            if (currentView == 2) Filter();
        }

        private bool _isClosing;

        private void AssetDB_Closing(object sender, CancelEventArgs e)
        {
            if (e.Cancel || _isClosing)
                return;

            _isClosing = true;
            CloseClassInfoPopup();
            CancelDump(null);
            cancelloading?.Cancel();
            cancelloading?.Dispose();
            cancelloading = null;
            CancelPendingLineTlkLoad();
            CancelPendingFilePathIndexBuild();
            CancelPendingTlkLoad();
            _ambPerfVersion++;
            _ambPerfLoadVersion++;
            CommitPendingPlotSemanticLabelEdit();
            _lineSearchDebounceTimer?.Stop();
            _morphUsageFilterDebounceTimer?.Stop();
            InvalidateLineSearchIndex();
            ScottinaPreset.Applied -= OnScottinaPresetApplied;
            PlotDatabases.UserPlotLabelChanged -= OnUserPlotLabelChanged;
            PlotDatabases.UserPlotFavoriteChanged -= OnUserPlotFavoriteChanged;
            PlotDatabases.UserCustomPlotElementChanged -= OnUserCustomPlotElementChanged;
            PlotDatabases.UserPlotCategoriesChanged -= OnUserPlotCategoriesChanged;
            // An already-open database can keep its current session without replacing
            // the restored defaults when LEX closes. Subsequent user changes still save.
            if (sessionPreferencesBeforePreset is not { } previous || previous.DatabasePath != CurrentDBPath)
                Settings.AssetDBPath = CurrentDBPath;
            if (sessionPreferencesBeforePreset is not { } previousGame || previousGame.Game != CurrentGame)
                Settings.AssetDBGame = CurrentGame.ToString();
            if (sessionPreferencesBeforePreset is not { } previousAmbPerf || previousAmbPerf.AmbPerfPath != AmbPerfMasterPccPath)
                Settings.AssetDB_AmbPerfMasterPccPath = AmbPerfMasterPccPath ?? "";

            // Clearing the database refreshes selections. Do that while preview controls
            // are alive, after stopping movie playback and preventing preview reloads.
            BIKExternalExportLoaderTab_BIKExternalExportLoader?.UnloadExport();
            ClearDataBase();

            MeshRendererTab_MeshRenderer?.Dispose();
            UnloadMorphPreview();
            SoundpanelWPF_ADB?.Dispose();
            BIKExternalExportLoaderTab_BIKExternalExportLoader?.Dispose();
            EmbeddedTextureViewerTab_EmbeddedTextureViewer?.Dispose();
            MaterialEditorExportLoader_Control?.Dispose();
            if (AnimPreviewControl != null)
            {
                AnimPreviewControl.SceneViewer.ResourcesCreated -= AnimPreview_ResourcesCreated;
                AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;
            }
            _ambPerfVersion++;
            _ambPerfAnimQueue = null;
            AnimPreviewControl?.Dispose();
            GesturePreviewControl?.UnloadExport();
            GesturePreviewControl?.Dispose();
            VfxPreview?.Dispose();
            DisposeVfxPreviewActorPackages();

            audioPcc?.Dispose();
            meshPcc?.Dispose();
            textPcc?.Dispose();
            textPccStream?.Dispose();
            animPcc?.Dispose();
            materialPreviewPcc?.Dispose();
            gesturePreviewPcc?.Dispose();
            vfxPreviewPcc?.Dispose();
            _animPreviewPackageCache.Dispose();
            _animPreviewMeshPackageCache.Dispose();
            _ambPerfMasterPcc?.Dispose();

            audioPcc = null;
            meshPcc = null;
            textPcc = null;
            textPccStream = null;
            animPcc = null;
            materialPreviewPcc = null;
            gesturePreviewPcc = null;
            vfxPreviewPcc = null;
            morphPreviewPcc = null;
            _ambPerfMasterPcc = null;
            AmbPerfMasterPccPath = null;

            MorphPreviewControl?.Dispose();
        }

        private void VFX_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (btn_VfxPreviewToggle?.IsChecked == true)
            {
                LoadVfxPreview();
            }
            else
            {
                UnloadVfxPreview();
            }
        }

        private void VfxPreviewEnabled_Changed(object sender, RoutedEventArgs e)
        {
            if (btn_VfxPreviewToggle.IsChecked == true)
            {
                LoadVfxPreview();
            }
            else
            {
                UnloadVfxPreview();
            }
        }

        private void LoadVfxPreview()
        {
            UnloadVfxPreview();

            if (btn_VfxPreviewToggle?.IsChecked != true)
            {
                return;
            }

            if (lstbx_Particles.SelectedItem is not ParticleSysRecord record)
            {
                return;
            }

            IEnumerable<ParticleSysUsage> usages = record.Usages
                .OrderBy(candidate => candidate.IsInMod)
                .ThenBy(candidate => candidate.IsInDLC);
            Exception lastException = null;
            foreach (ParticleSysUsage usage in usages)
            {
                string filePath = GetFilePath(usage.FileKey);
                if (!File.Exists(filePath))
                {
                    continue;
                }

                IMEPackage candidatePackage = null;
                try
                {
                    candidatePackage = MEPackageHandler.OpenMEPackage(filePath);
                    ExportEntry export = candidatePackage.TryGetUExport(usage.UIndex, out ExportEntry indexedExport)
                        && IsMatchingVfxExport(indexedExport, record)
                            ? indexedExport
                            : candidatePackage.Exports.FirstOrDefault(candidate => IsMatchingVfxExport(candidate, record));
                    if (export is null)
                    {
                        continue;
                    }

                    vfxPreviewPcc = candidatePackage;
                    candidatePackage = null;
                    VfxPreview.LoadExport(export, ResolveVfxImportFallbacks);
                    return;
                }
                catch (Exception exception)
                {
                    lastException = exception;
                    Debug.WriteLine($"Unable to preview VFX {record.PSName} from {filePath}: {exception.FlattenException()}");
                }
                finally
                {
                    candidatePackage?.Dispose();
                }
            }

            string warning = lastException is null
                ? $"{record.PSName} could not be found at any recorded usage. The Asset Database entry may be stale; rescan the database to refresh package indices."
                : $"{record.PSName} could not be loaded from any recorded usage: {lastException.Message}";
            VfxPreview.ShowUnavailable(warning);
        }

        private static bool IsMatchingVfxExport(ExportEntry export, ParticleSysRecord record)
        {
            string expectedClass = record.VFXType switch
            {
                ParticleSysRecord.VFXClass.ParticleSystem => "ParticleSystem",
                ParticleSysRecord.VFXClass.RvrClientEffect => "RvrClientEffect",
                _ => "BioVFXTemplate"
            };
            return export?.ClassName == expectedClass
                && string.Equals(export.ObjectName.Instanced, record.PSName, StringComparison.Ordinal);
        }

        private void EnsureVfxFallbackIndices()
        {
            var key = (
                CurrentGame,
                CurrentDataBase.Materials.Count,
                CurrentDataBase.Textures.Count,
                CurrentDataBase.Materials.Count > 0 ? CurrentDataBase.Materials[0] : null,
                CurrentDataBase.Textures.Count > 0 ? CurrentDataBase.Textures[0] : null);
            if (_vfxMaterialFallbackIndex is not null && _vfxTextureFallbackIndex is not null && _vfxFallbackIndexKey == key)
            {
                return;
            }

            var materials = new Dictionary<string, List<MaterialRecord>>(CurrentDataBase.Materials.Count, StringComparer.OrdinalIgnoreCase);
            foreach (MaterialRecord material in CurrentDataBase.Materials)
            {
                string path = GetVfxMaterialPath(material);
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (!materials.TryGetValue(path, out List<MaterialRecord> list))
                {
                    materials[path] = list = [];
                }
                list.Add(material);
            }

            var textures = new Dictionary<string, List<TextureRecord>>(CurrentDataBase.Textures.Count, StringComparer.OrdinalIgnoreCase);
            foreach (TextureRecord texture in CurrentDataBase.Textures)
            {
                string path = GetVfxTexturePath(texture);
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (!textures.TryGetValue(path, out List<TextureRecord> list))
                {
                    textures[path] = list = [];
                }
                list.Add(texture);
            }

            _vfxMaterialFallbackIndex = materials;
            _vfxTextureFallbackIndex = textures;
            _vfxFallbackIndexKey = key;
        }

        private IEnumerable<VfxImportFallback> ResolveVfxImportFallbacks(ImportEntry import)
        {
            string importPath = import?.InstancedFullPath;
            if (string.IsNullOrWhiteSpace(importPath))
            {
                yield break;
            }

            EnsureVfxFallbackIndices();
            if (_vfxMaterialFallbackIndex.TryGetValue(importPath, out List<MaterialRecord> matchingMaterials))
            {
                foreach (MatUsage usage in matchingMaterials.SelectMany(material => material.Usages)
                             .Where(usage => usage.FileKey >= 0 && usage.FileKey < FileListExtended.Count)
                             .OrderBy(usage => usage.IsInDLC))
                {
                    string filePath = GetFilePath(usage.FileKey);
                    if (File.Exists(filePath))
                    {
                        yield return new VfxImportFallback(filePath, usage.UIndex);
                    }
                }
            }

            if (import.ClassName.StartsWith("Texture", StringComparison.Ordinal)
                && _vfxTextureFallbackIndex.TryGetValue(importPath, out List<TextureRecord> matchingTextures))
            {
                foreach (TextureUsage usage in matchingTextures.SelectMany(texture => texture.Usages)
                             .Where(usage => usage.FileKey >= 0 && usage.FileKey < FileListExtended.Count)
                             .OrderBy(usage => usage.IsInDLC))
                {
                    string filePath = GetFilePath(usage.FileKey);
                    if (File.Exists(filePath))
                    {
                        yield return new VfxImportFallback(filePath, usage.UIndex);
                    }
                }
            }
        }

        public static string GetVfxMaterialPath(MaterialRecord material)
        {
            string parent = material?.ParentPackage?.Replace('\\', '.').Replace('/', '.').Trim('.');
            return string.IsNullOrWhiteSpace(parent) ? material?.MaterialName : $"{parent}.{material.MaterialName}";
        }

        public static string GetVfxTexturePath(TextureRecord texture)
        {
            string parent = texture?.ParentPackage?.Replace('\\', '.').Replace('/', '.').Trim('.');
            return string.IsNullOrWhiteSpace(parent) ? texture?.TextureName : $"{parent}.{texture.TextureName}";
        }

        private void UnloadVfxPreview()
        {
            VfxPreview?.UnloadExport();
            vfxPreviewPcc?.Dispose();
            vfxPreviewPcc = null;
        }

        #endregion

        #region Database I/O

        /// <summary>
        /// Load the database or a particular database table.
        /// </summary>
        /// <param name="currentDbPath"></param>
        /// <param name="game"></param>
        /// <param name="database"></param>
        /// <param name="cancelloadingToken"></param>
        /// <param name="dbTable">Table parameter returns a database with only that table in it. Master = all.</param>
        /// <returns></returns>
        public static async Task LoadDatabase(string currentDbPath, MEGame game, AssetDB database, CancellationToken cancelloadingToken)
        {
            await AssetDBCache.LoadIntoAsync(currentDbPath, game, database, cancelloadingToken).ConfigureAwait(false);
        }

        private async void SaveDatabase()
        {
            try
            {
                await SaveDatabaseAsync();
            }
            catch (Exception ex)
            {
                if (!_isClosing)
                {
                    MessageBox.Show(this, $"Failed to save database:\n\n{ex.FlattenException()}", "Save Database", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async Task SaveDatabaseAsync(bool preserveBusyState = false, bool suppressFinalSummary = false)
        {
            if (!preserveBusyState)
            {
                BusyHeader = "Saving database";
                BusyText = "Please wait...";
                BusyBarInd = true;
                IsBusy = true;
                CurrentOverallOperationText = "Database saving...";
            }

            string tempDbPath = $"{CurrentDBPath}.{Guid.NewGuid():N}.tmp";
            bool saved = false;
            try
            {
                await using (var fileStream = new FileStream(tempDbPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536))
                {
                    using (var archive = new ZipArchive(fileStream, ZipArchiveMode.Create, true))
                    {
                        string build = dbCurrentBuild.Trim(' ', '*', '.');
                        ZipArchiveEntry archiveEntry = archive.CreateEntry($"MasterDB.{CurrentGame}_{build}.bin", CompressionLevel.Fastest);
                        await using Stream entryStream = archiveEntry.Open();
                        await using var bufferedStream = new BufferedStream(entryStream, 65536);
                        await Task.Run(() =>
                        {
                            BinaryConverter.Serialize(CurrentDataBase, bufferedStream);
                            bufferedStream.Flush();
                        });
                    }
                }

                File.Move(tempDbPath, CurrentDBPath, true);
                AssetDBCache.StoreSavedDatabase(CurrentDBPath, CurrentGame, CurrentDataBase);
                saved = true;
            }
            finally
            {
                if (File.Exists(tempDbPath))
                {
                    try { File.Delete(tempDbPath); } catch { }
                }
                if (!preserveBusyState)
                {
                    IsBusy = false;
                }
            }

            if (saved && !_isClosing)
            {
                menu_SaveXEmptyLines.IsEnabled = false;
                CurrentOverallOperationText = "Database saved.";
                if (!preserveBusyState)
                {
                    await Task.Delay(3000);
                    if (!_isClosing && !suppressFinalSummary)
                    {
                        CurrentOverallOperationText = GetDatabaseSummaryText();
                    }
                }
            }
        }

        private string GetDatabaseSummaryText()
        {
            return $"Database generated {CurrentDataBase.GenerationDate} Classes: {CurrentDataBase.ClassRecords.Count} Animations: {CurrentDataBase.Animations.Count} Materials: {CurrentDataBase.Materials.Count} Meshes: {CurrentDataBase.Meshes.Count} Particles: {CurrentDataBase.Particles.Count} Textures: {CurrentDataBase.Textures.Count} Elements: {CurrentDataBase.GUIElements.Count} Lines: {CurrentDataBase.Lines.Count} Sequence Events: {CurrentDataBase.SequenceEvents.Count} TLKs: {CurrentDataBase.TlkStrings.Count} Actors: {CurrentDataBase.Actors.Count} Tags: {CurrentDataBase.Tags.Count} Gesture Tracks: {CurrentDataBase.GestureTracks.Count} Track Props: {CurrentDataBase.PropActions.Count} Morph Faces: {CurrentDataBase.MorphFaces.Count} BioPlanet Materials: {CurrentDataBase.BioPlanetMaterials.Count}";
        }

        private void RefreshTlkLookup()
        {
            InvalidateLineSearchIndex();
            _tlkUsageLookup.Clear();
            foreach (var tlkRecord in CurrentDataBase.TlkStrings)
            {
                _tlkUsageLookup[tlkRecord.StringID] = new TlkStringRecord(tlkRecord.StringID)
                {
                    Usages = tlkRecord.Usages.ToList()
                };
            }

            foreach (var line in CurrentDataBase.Lines)
            {
                if (line.StrRef <= 0 || !TryGetConversation(line.Convo, out var conversation))
                {
                    continue;
                }

                InferTlkUsageFlags(conversation.ConvFile.FileKey, out bool isInDlc, out bool isInMod);
                AddTlkUsageToLookup(line.StrRef, new TlkUsage(
                    conversation.ConvFile.FileKey,
                    conversation.ConvFile.UIndex,
                    isInDlc,
                    isInMod,
                    TlkUsageContext.Package,
                    null,
                    null,
                    $"Conversation: {line.Convo}"));
            }
        }

        private void CancelPendingTlkLoad()
        {
            _tlkLoadVersion++;
            _tlkLoadCts?.Cancel();
            _tlkLoadCts?.Dispose();
            _tlkLoadCts = null;
        }

        private static (List<(string SourceName, Dictionary<int, string> Values)> Sources, Dictionary<int, string> Merged) LoadGameTlkSources(
            MEGame game,
            MELocalization localization,
            bool forceReload = false)
        {
            var cacheKey = (game, localization);
            if (!forceReload && CachedGameTlks.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            var sources = new List<(string SourceName, Dictionary<int, string> Values)>();
            var merged = new Dictionary<int, string>();

            var gamePath = MEDirectories.GetDefaultGamePath(game);
            if (!string.IsNullOrWhiteSpace(gamePath) && Directory.Exists(gamePath))
            {
                var talkFiles = game.IsGame1()
                    ? TLKSystem.LoadTLKs(game, localization, male: false, gamePath)
                        .Concat(TLKSystem.LoadTLKs(game, localization, male: true, gamePath))
                    : TLKSystem.LoadTLKs(game, localization, male: true, gamePath);

                foreach (var talkFile in talkFiles)
                {
                    var values = new Dictionary<int, string>();
                    foreach (var sr in talkFile.StringRefs)
                    {
                        if (sr.StringID > 0)
                        {
                            values[sr.StringID] = NormalizeTlkText(sr.Data);
                        }
                    }

                    if (values.Count == 0)
                    {
                        continue;
                    }

                    var sourceName = GetTlkSourceDisplayName(talkFile.Source);
                    sources.Add((sourceName, values));
                    foreach (var (stringId, parsedValue) in values)
                    {
                        merged[stringId] = parsedValue;
                    }
                }
            }

            var result = (sources, merged);
            CachedGameTlks[cacheKey] = result;
            return result;
        }

        private static Dictionary<int, TlkStringRecord> BuildTlkUsageLookup(
            TlkStringRecord[] tlkStrings,
            ConvoLine[] lines,
            Dictionary<string, Conversation> conversationLookup,
            FileDirPair[] files)
        {
            var lookup = new Dictionary<int, TlkStringRecord>(tlkStrings.Length);
            foreach (var tlkRecord in tlkStrings)
            {
                lookup[tlkRecord.StringID] = new TlkStringRecord(tlkRecord.StringID)
                {
                    Usages = tlkRecord.Usages.ToList()
                };
            }

            foreach (var line in lines)
            {
                if (line.StrRef <= 0 || string.IsNullOrWhiteSpace(line.Convo) || !conversationLookup.TryGetValue(line.Convo, out var conversation))
                {
                    continue;
                }

                InferTlkUsageFlags(files, conversation.ConvFile.FileKey, out bool isInDlc, out bool isInMod);
                var usage = new TlkUsage(
                    conversation.ConvFile.FileKey,
                    conversation.ConvFile.UIndex,
                    isInDlc,
                    isInMod,
                    TlkUsageContext.Package,
                    null,
                    null,
                    $"Conversation: {line.Convo}");

                if (!lookup.TryGetValue(line.StrRef, out var record))
                {
                    record = new TlkStringRecord(line.StrRef);
                    lookup[line.StrRef] = record;
                }

                if (!record.Usages.Contains(usage))
                {
                    record.Usages.Add(usage);
                }
            }

            return lookup;
        }

        private static List<TlkDisplayRecord> BuildMergedTlkDisplayRecords(
            List<(string SourceName, Dictionary<int, string> Values)> loadedSources,
            Dictionary<int, string> mergedValues,
            Dictionary<int, TlkStringRecord> usageLookup)
        {
            var sourceById = new Dictionary<int, string>(mergedValues.Count);
            foreach (var (sourceName, values) in loadedSources)
            {
                foreach (int id in values.Keys)
                {
                    sourceById[id] = sourceName;
                }
            }

            var keys = mergedValues.Keys.Concat(usageLookup.Keys).Distinct().OrderBy(key => key);
            var records = new List<TlkDisplayRecord>(mergedValues.Count);
            foreach (int key in keys)
            {
                mergedValues.TryGetValue(key, out var parsedValue);
                if (!HasTlkData(parsedValue))
                {
                    continue;
                }

                records.Add(new TlkDisplayRecord
                {
                    StringID = key,
                    ParsedValue = parsedValue,
                    SourceName = sourceById.TryGetValue(key, out var src) ? src : AllTlkSourceFilterOption,
                    Usages = usageLookup.TryGetValue(key, out var tlkRecord) ? tlkRecord.Usages : []
                });
            }

            return records;
        }

        private void StartLoadTlkDataAsync(MEGame game, MELocalization localization, bool forceReload = false)
        {
            CancelPendingTlkLoad();
            int version = _tlkLoadVersion;
            var cts = _tlkLoadCts = new CancellationTokenSource();
            CancellationToken token = cts.Token;

            _loadedTlkSources.Clear();
            _mergedTlkValues.Clear();
            _tlkUsageLookup.Clear();
            ResetGestureTrackTlkStrings();
            TlkSourceFilters.ReplaceAll([AllTlkSourceFilterOption, AllTlkStringsFilterOption]);
            SelectedTlkSourceFilter = AllTlkSourceFilterOption;
            DisplayedTlkStrings.ClearEx();
            SelectedTlkString = null;

            // Snapshot immutable/list references on the UI thread before handing off to background worker.
            TlkStringRecord[] tlkSnapshot = CurrentDataBase.TlkStrings.ToArray();
            ConvoLine[] linesSnapshot = CurrentDataBase.Lines.ToArray();
            var convoSnapshot = new Dictionary<string, Conversation>(_conversationLookup, StringComparer.OrdinalIgnoreCase);
            FileDirPair[] filesSnapshot = FileListExtended.ToArray();

            Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var (sources, merged) = LoadGameTlkSources(game, localization, forceReload);
                token.ThrowIfCancellationRequested();
                var usageLookup = BuildTlkUsageLookup(tlkSnapshot, linesSnapshot, convoSnapshot, filesSnapshot);
                token.ThrowIfCancellationRequested();
                var records = BuildMergedTlkDisplayRecords(sources, merged, usageLookup);
                var sourceFilterNames = new List<string>(2 + sources.Count) { AllTlkSourceFilterOption, AllTlkStringsFilterOption };
                var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (sourceName, _) in sources)
                {
                    if (seenSources.Add(sourceName))
                    {
                        sourceFilterNames.Add(sourceName);
                    }
                }
                return (sources, merged, usageLookup, records, sourceFilterNames);
            }, token).ContinueWithOnUIThread(task =>
            {
                if (task.IsCanceled || task.IsFaulted || token.IsCancellationRequested || _isClosing || version != _tlkLoadVersion || CurrentGame != game)
                {
                    return;
                }

                var (sources, merged, usageLookup, records, sourceFilterNames) = task.Result;
                _loadedTlkSources.Clear();
                _loadedTlkSources.AddRange(sources);
                _mergedTlkValues.Clear();
                foreach (var kvp in merged)
                {
                    _mergedTlkValues[kvp.Key] = kvp.Value;
                }
                _tlkUsageLookup.Clear();
                foreach (var kvp in usageLookup)
                {
                    _tlkUsageLookup[kvp.Key] = kvp.Value;
                }

                InvalidateLineSearchIndex();
                RefreshGestureTrackTlkStrings();
                TlkSourceFilters.ReplaceAll(sourceFilterNames);
                if (string.Equals(SelectedTlkSourceFilter, AllTlkSourceFilterOption, StringComparison.OrdinalIgnoreCase))
                {
                    DisplayedTlkStrings.ReplaceAll(records);
                    SelectedTlkString = DisplayedTlkStrings.Count > 0 ? DisplayedTlkStrings[0] : null;
                }
                else
                {
                    RefreshTlkDisplayRecords();
                }

                if (currentView is 8 or 11 or 12 or 13)
                {
                    Filter();
                }
            });
        }

        private void LoadTlkData(bool forceReload = false)
        {
            CancelPendingTlkLoad();
            _loadedTlkSources.Clear();
            _mergedTlkValues.Clear();
            RefreshTlkLookup();

            TlkSourceFilters.ReplaceAll([AllTlkSourceFilterOption, AllTlkStringsFilterOption]);
            SelectedTlkSourceFilter = AllTlkSourceFilterOption;

            var (sources, merged) = LoadGameTlkSources(CurrentGame, Localization, forceReload);
            _loadedTlkSources.AddRange(sources);
            foreach (var (stringId, parsedValue) in merged)
            {
                _mergedTlkValues[stringId] = parsedValue;
            }

            RefreshGestureTrackTlkStrings();
            TlkSourceFilters.ReplaceAll([AllTlkSourceFilterOption, AllTlkStringsFilterOption, .. _loadedTlkSources.Select(source => source.SourceName).Distinct(StringComparer.OrdinalIgnoreCase)]);
            RefreshTlkDisplayRecords();
        }

        private void RefreshTlkDisplayRecords()
        {
            Dictionary<int, string> sourceValues = null;
            bool showAllStrings = string.Equals(SelectedTlkSourceFilter, AllTlkStringsFilterOption, StringComparison.OrdinalIgnoreCase);
            bool showMergedTlks = string.Equals(SelectedTlkSourceFilter, AllTlkSourceFilterOption, StringComparison.OrdinalIgnoreCase);
            if (!showMergedTlks && !showAllStrings)
            {
                sourceValues = _loadedTlkSources.FirstOrDefault(source => string.Equals(source.SourceName, SelectedTlkSourceFilter, StringComparison.OrdinalIgnoreCase)).Values;
            }

            var previousSelection = SelectedTlkString?.StringID;
            var keys = sourceValues is null
                ? _mergedTlkValues.Keys.Concat(_tlkUsageLookup.Keys).Distinct().OrderBy(key => key)
                : sourceValues.Keys.OrderBy(key => key);
            var records = keys
                .Select(key => new TlkDisplayRecord
                {
                    StringID = key,
                    ParsedValue = (sourceValues ?? _mergedTlkValues).TryGetValue(key, out var parsedValue) ? parsedValue : null,
                    SourceName = sourceValues == null ? GetMergedTlkSourceName(key) : SelectedTlkSourceFilter,
                    Usages = _tlkUsageLookup.TryGetValue(key, out var tlkRecord) ? tlkRecord.Usages : []
                })
                .Where(record => !showMergedTlks || HasTlkData(record.ParsedValue))
                .ToList();

            DisplayedTlkStrings.ReplaceAll(records);
            Filter();

            if (previousSelection.HasValue)
            {
                SelectedTlkString = DisplayedTlkStrings.FirstOrDefault(record => record.StringID == previousSelection.Value);
            }
            else if (DisplayedTlkStrings.Count > 0)
            {
                SelectedTlkString = DisplayedTlkStrings[0];
            }
            else
            {
                SelectedTlkString = null;
            }
        }

        private static bool HasTlkData(string value) =>
            !string.IsNullOrWhiteSpace(value)
            && !string.Equals(value, "No Data", StringComparison.OrdinalIgnoreCase);

        private void ResetGestureTrackTlkStrings()
        {
            _hasLoadedGestureTlkValues = false;
            GestureTlkVersion++;
        }

        private void RefreshGestureTrackTlkStrings()
        {
            _hasLoadedGestureTlkValues = true;
            GestureTlkVersion++;
        }

        public string GetGestureNodeTlkString(GestureTrackRecord track)
        {
            if (!_hasLoadedGestureTlkValues || track is null || track.NodeStrRef <= 0)
            {
                return string.Empty;
            }

            return _mergedTlkValues.TryGetValue(track.NodeStrRef, out string tlkText)
                ? tlkText ?? string.Empty
                : $"TLK #{track.NodeStrRef}";
        }

        private string GetMergedTlkSourceName(int stringId)
        {
            for (int i = _loadedTlkSources.Count - 1; i >= 0; i--)
            {
                if (_loadedTlkSources[i].Values.ContainsKey(stringId))
                {
                    return _loadedTlkSources[i].SourceName;
                }
            }

            return AllTlkSourceFilterOption;
        }

        private static string GetTlkSourceDisplayName(string source)
        {
            return string.IsNullOrWhiteSpace(source) ? "Unknown TLK" : Path.GetFileName(source);
        }

        private static string NormalizeTlkText(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || string.Equals(text, "No Data", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (text.Length >= 2 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '“' && text[^1] == '”')))
            {
                return text[1..^1];
            }

            return text;
        }

        private void AddTlkUsageToLookup(int stringId, TlkUsage usage)
        {
            if (!_tlkUsageLookup.TryGetValue(stringId, out var tlkRecord))
            {
                tlkRecord = new TlkStringRecord(stringId);
                _tlkUsageLookup[stringId] = tlkRecord;
            }

            if (!tlkRecord.Usages.Contains(usage))
            {
                tlkRecord.Usages.Add(usage);
            }
        }

        private void InferTlkUsageFlags(int fileKey, out bool isInDlc, out bool isInMod)
        {
            InferTlkUsageFlags(FileListExtended, fileKey, out isInDlc, out isInMod);
        }

        private static void InferTlkUsageFlags(IReadOnlyList<FileDirPair> files, int fileKey, out bool isInDlc, out bool isInMod)
        {
            isInDlc = false;
            isInMod = false;

            if (fileKey < 0 || fileKey >= files.Count)
            {
                return;
            }

            var directory = files[fileKey].Directory ?? string.Empty;
            isInMod = directory.Contains("DLC_MOD", StringComparison.OrdinalIgnoreCase)
                      || directory.Contains(@"CookedPCConsole\Mods", StringComparison.OrdinalIgnoreCase)
                      || directory.Contains(@"CookedPC\Mods", StringComparison.OrdinalIgnoreCase);
            isInDlc = !isInMod && directory.Contains("DLC_", StringComparison.OrdinalIgnoreCase);
        }

        public void ClearDataBase()
        {
            CancelPendingTlkLoad();
            InvalidateLineSearchIndex();
            _materialFiltersDirty = false;
            _textureFiltersDirty = false;
            _morphFacesDirty = false;
            CurrentDataBase.Clear();
            ClearFavoritePlotCollections();
            _morphFaceAssets.Clear();
            _suppressFilter = true;
            try
            {
                CurrentDataBase.Game = CurrentGame;
                CurrentDataBase.Localization = Localization;
                IsGettingTLKs = false;
                _animPreviewActorGame = null;
                _filePathIndex = null;
                _lineUsageDisplayCache = new();
                _conversationLookup.Clear();
                _convoFileInfoCache.Clear();
                FileListExtended.ClearEx();
                FileListFilter.CustomFileList.Clear();
                FileListFilter.IsSelected = false;
                expander_CustomFiles.IsExpanded = false;
                SpeakerList.ClearEx();
                SelectedMeshTypeFilter = AllMeshFilterOption;
                SelectedVfxTypeFilter = AllVfxFilterOption;
                SelectedAnimationTypeFilter = AllAnimationFilterOption;
                SelectedMaterialTypeFilter = AllMaterialFilterOption;
                SelectedMaterialTextureNameFilter = string.Empty;
                RefreshMaterialUsageDropdownFilters();
                RefreshMaterialTextureDropdownFilters();
                RefreshTextureDropdownFilters();
                SelectedSequenceEventTypeFilter = AllSequenceEventFilterOption;
                SelectedActorTypeFilter = AllActorTypeFilterOption;
                SearchActorsByTag = false;
                FilterText = string.Empty;
                _loadedTlkSources.Clear();
                _mergedTlkValues.Clear();
                _tlkUsageLookup.Clear();
                ResetGestureTrackTlkStrings();
                TlkSourceFilters.ReplaceAll([AllTlkSourceFilterOption, AllTlkStringsFilterOption]);
                DisplayedTlkStrings.ClearEx();
                SelectedTlkString = null;
            }
            finally
            {
                _suppressFilter = false;
            }
            Filter();
        }

        private void RebuildConversationLookup()
        {
            InvalidateLineSearchIndex();
            _conversationLookup.Clear();
            _convoFileInfoCache.Clear();

            foreach (var conversation in CurrentDataBase.Conversations)
            {
                if (!string.IsNullOrWhiteSpace(conversation.ConvName) && !_conversationLookup.ContainsKey(conversation.ConvName))
                {
                    _conversationLookup[conversation.ConvName] = conversation;
                }
            }
        }

        private bool TryGetConversation(string convoName, out Conversation conversation)
        {
            conversation = null;
            return !string.IsNullOrWhiteSpace(convoName) && _conversationLookup.TryGetValue(convoName, out conversation);
        }

        public string GetSpeakerDisplay(ConvoLine line)
        {
            if (line == null)
            {
                return null;
            }

            if (string.Equals(line.Speaker, "Owner", StringComparison.OrdinalIgnoreCase))
            {
                var ownerName = GetConversationOwnerFriendlyName(line);
                if (string.IsNullOrWhiteSpace(ownerName))
                {
                    return line.Speaker;
                }

                return ActorTagLookup.FormatOwnerTag(ownerName, CurrentGame, ownerLabel: line.Speaker);
            }

            return ActorTagLookup.FormatTag(line.Speaker, CurrentGame);
        }

        private string GetSpeakerDisplayForSearch(ConvoLine line) => GetSpeakerDisplay(line);

        private string GetSpeakerFilterValue(ConvoLine line)
        {
            if (line == null || !string.Equals(line.Speaker, "Owner", StringComparison.OrdinalIgnoreCase))
            {
                return line?.Speaker;
            }

            return GetConversationOwnerFriendlyName(line) ?? line.Speaker;
        }

        private string GetConversationOwnerFriendlyName(ConvoLine line)
        {
            if (line == null || !TryGetConversation(line.Convo, out var conversation))
            {
                return null;
            }

            return string.IsNullOrWhiteSpace(conversation.OwnerFriendlyName)
                ? null
                : conversation.OwnerFriendlyName;
        }

        private string GetSelectedSpeakerFilterTag() =>
            cmbbx_filterSpkrs?.SelectedItem switch
            {
                SpeakerFilterItem item => item.Tag,
                string raw => raw,
                _ => null
            };

        private void RefreshSpeakerList()
        {
            string selectedSpeaker = GetSelectedSpeakerFilterTag();
            MEGame game = CurrentGame;
            var speakers = CurrentDataBase.Lines
                .SelectMany(line =>
                {
                    var values = new List<string>(2) { line.Speaker };
                    var filterValue = GetSpeakerFilterValue(line);
                    if (!string.IsNullOrWhiteSpace(filterValue)
                        && !string.Equals(filterValue, line.Speaker, StringComparison.CurrentCultureIgnoreCase))
                    {
                        values.Add(filterValue);
                    }

                    return values;
                })
                .Where(speaker => !string.IsNullOrWhiteSpace(speaker))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(speaker => speaker, StringComparer.CurrentCultureIgnoreCase)
                .Select(speaker => new SpeakerFilterItem(speaker, ActorTagLookup.FormatTag(speaker, game)))
                .ToList();

            SpeakerList.ReplaceAll(speakers);

            if (!string.IsNullOrWhiteSpace(selectedSpeaker))
            {
                SpeakerFilterItem match = speakers.FirstOrDefault(s => string.Equals(s.Tag, selectedSpeaker, StringComparison.CurrentCultureIgnoreCase));
                if (match is not null)
                {
                    cmbbx_filterSpkrs.SelectedItem = match;
                }
            }
        }

        private void RefreshLinesView()
        {
            if (currentView != 8)
            {
                return;
            }

            CollectionViewSource.GetDefaultView(lstbx_Lines.ItemsSource)?.Refresh();
        }

        private void ScheduleLineSearchFilter()
        {
            CancelPendingLineSearch();
            if (currentView != 8)
            {
                Filter();
                return;
            }

            _lineSearchDebounceTimer.Stop();
            IsLineSearchRunning = true;
            _lineSearchDebounceTimer.Start();
        }

        private void CancelPendingLineSearch()
        {
            _lineSearchVersion++;
            _lineSearchCancellation?.Cancel();
            _lineSearchCancellation?.Dispose();
            _lineSearchCancellation = null;
        }

        private void InvalidateLineSearchIndex()
        {
            CancelPendingLineSearch();
            IsLineSearchRunning = false;
            _lineSearchIndexCancellation.Cancel();
            _lineSearchIndexCancellation.Dispose();
            _lineSearchIndexCancellation = new CancellationTokenSource();
            _lineSearchIndexTask = null;
            _lineSearchMatches = null;
            _lineUsageDisplayCache = new();
        }

        private Task<LineSearchIndex> GetLineSearchIndexAsync()
        {
            if (_lineSearchIndexTask != null) return _lineSearchIndexTask;
            // Snapshot on the UI thread; workers only see immutable strings, records, and arrays.
            var lines = CurrentDataBase.Lines.Select(line => new LineSearchIndex.SourceLine(
                line, line.StrRef, line.Speaker, line.DisplayLine, line.Convo)).ToArray();
            var files = FileListExtended.ToArray();
            var conversations = _conversationLookup.ToDictionary(pair => pair.Key,
                pair => new LineSearchIndex.SourceConversation(pair.Value.ConvFile.FileKey, pair.Value.OwnerFriendlyName),
                StringComparer.OrdinalIgnoreCase);
            var usages = _tlkUsageLookup.ToDictionary(pair => pair.Key, pair => pair.Value.Usages.ToArray());
            MEGame game = CurrentGame;
            CancellationToken token = _lineSearchIndexCancellation.Token;
            return _lineSearchIndexTask = Task.Run(() => LineSearchIndex.Build(lines, files, conversations, usages, token, game), token);
        }

        private async Task FilterLinesAsync()
        {
            _lineSearchDebounceTimer.Stop();
            CancelPendingLineSearch();
            if (_isClosing) return;
            int version = _lineSearchVersion;
            var cancellation = _lineSearchCancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            string text = LineSearchText;
            string column = SelectedLineSearchColumn;
            string speaker = GetSelectedSpeakerFilterTag();
            IsLineSearchRunning = true;
            try
            {
                HashSet<ConvoLine> matches = null;
                if (!string.IsNullOrWhiteSpace(text) || speaker != null)
                {
                    LineSearchIndex index = await GetLineSearchIndexAsync().WaitAsync(token);
                    matches = await Task.Run(() => index.Search(text, column, speaker, token), token);
                }
                if (token.IsCancellationRequested || version != _lineSearchVersion || _isClosing || currentView != 8) return;
                _lineSearchMatches = matches;
                // WPF only checks membership here; text matching and file resolution ran on a worker.
                ICollectionView view = CollectionViewSource.GetDefaultView(CurrentDataBase.Lines);
                view.Filter = LineFilter;
                lstbx_Lines.ItemsSource = view;
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (version == _lineSearchVersion) IsLineSearchRunning = false;
            }
        }

        private static IMEPackage OpenOwnerResolverPackage(string packageName)
        {
            if (File.Exists(packageName))
            {
                return MEPackageHandler.OpenMEPackage(Path.GetFullPath(packageName));
            }

            if (!Enum.TryParse(Settings.AssetDBGame, out MEGame game) || game == MEGame.Unknown)
            {
                return null;
            }

            if (MELoadedFiles.TryGetHighestMountedFile(game, Path.GetFileName(packageName), out var mountedFilePath))
            {
                return MEPackageHandler.OpenMEPackage(mountedFilePath);
            }

            if (game != MEGame.ME3)
            {
                return null;
            }

            var gameRoot = MEDirectories.GetDefaultGamePath(game);
            if (string.IsNullOrWhiteSpace(gameRoot))
            {
                return null;
            }

            var relativePackagePath = packageName.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var packageDirectory = Directory.GetParent(Path.Combine(gameRoot, relativePackagePath));
            if (packageDirectory == null)
            {
                return null;
            }

            var sfarPath = Path.Combine(packageDirectory.FullName, "Default.sfar");
            if (!File.Exists(sfarPath))
            {
                return null;
            }

            var dlcPackage = new DLCPackage(sfarPath);
            var sfarEntryIndex = dlcPackage.FindFileEntry(Path.GetFileName(packageName));
            return sfarEntryIndex == -1
                ? null
                : MEPackageHandler.OpenMEPackageFromStream(dlcPackage.DecompressEntry(sfarEntryIndex), packageName);
        }

        private void ApplyMaterialTypeFilter()
        {
            if (AssetFilters?.MaterialFilter?.Types is null)
            {
                return;
            }

            var hideMaterials = AssetFilters.MaterialFilter.Types
                .OfType<MaterialClassSpec>()
                .FirstOrDefault(spec => spec.IsMaterial);
            var hideMaterialInstances = AssetFilters.MaterialFilter.Types
                .OfType<MaterialClassSpec>()
                .FirstOrDefault(spec => !spec.IsMaterial);

            if (hideMaterials is null || hideMaterialInstances is null)
            {
                return;
            }

            hideMaterials.IsSelected = SelectedMaterialTypeFilter == MaterialInstanceConstantFilterOption;
            hideMaterialInstances.IsSelected = SelectedMaterialTypeFilter == NormalMaterialFilterOption;
        }

        private IEnumerable<MaterialRecord> GetMaterialTextureDropdownSource()
        {
            if (AssetFilters?.MaterialFilter is null)
            {
                return CurrentDataBase.Materials.Where(material => MatchesMaterialUsageFilter(material, SelectedMaterialUsageFilters));
            }

            return CurrentDataBase.Materials.Where(material => AssetFilters.MaterialFilter.Filter(material)
                && MatchesMaterialUsageFilter(material, SelectedMaterialUsageFilters));
        }

        private void RefreshMaterialUsageDropdownFilters(bool preserveSelection = false)
        {
            var previousSelection = preserveSelection ? SelectedMaterialUsageFilters : null;
            var usageFilters = CurrentDataBase.Materials
                .SelectMany(material => material.UsedOn ?? [])
                .Where(usage => !string.IsNullOrWhiteSpace(usage))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(usage => usage, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var selectedUsageFilters = ParseSelectedMaterialUsageFilters(previousSelection)
                .Where(selectedUsage => usageFilters.Contains(selectedUsage, StringComparer.OrdinalIgnoreCase))
                .ToList();

            _isRefreshingMaterialUsageFilters = true;
            try
            {
                MaterialUsageFilters.ReplaceAll(usageFilters);
                SelectedMaterialUsageFilters = string.Join(MaterialUsageFilterDelimiter, selectedUsageFilters);
            }
            finally
            {
                _isRefreshingMaterialUsageFilters = false;
            }
        }

        private void RefreshMaterialTextureDropdownFilters(bool preserveSelections = false)
        {
            var previousSelections = MaterialTextureCriteria
                .Select(criterion => (TextureType: criterion.SelectedTextureType, TextureCount: criterion.SelectedTextureCount, TextureParameter: criterion.SelectedTextureParameter))
                .ToList();
            var materialSource = GetMaterialTextureDropdownSource().ToList();
            // MaterialFilter.GetTextureParameterType always classifies into one of the known texture parameter types.
            var textureTypeFilters = new[] { AllMaterialTextureTypeFilterOption }
                .Concat(MaterialFilter.GetKnownTextureParameterTypes().OrderBy(type => type, StringComparer.OrdinalIgnoreCase))
                .ToList();

            _isRefreshingMaterialTextureFilters = true;
            try
            {
                MaterialTextureTypeFilters.ReplaceAll(textureTypeFilters);
                EnsureMaterialTextureCriteria();

                for (int i = 0; i < MaterialTextureCriteria.Count; i++)
                {
                    var criterion = MaterialTextureCriteria[i];
                    (string TextureType, string TextureCount, string TextureParameter) previousSelection = preserveSelections && i < previousSelections.Count
                        ? previousSelections[i]
                        : (AllMaterialTextureTypeFilterOption, AllMaterialTextureCountFilterOption, AllMaterialTextureParameterFilterOption);
                    criterion.SelectedTextureType = textureTypeFilters.Contains(previousSelection.TextureType, StringComparer.OrdinalIgnoreCase)
                        ? previousSelection.TextureType
                        : AllMaterialTextureTypeFilterOption;
                    RefreshMaterialTextureCountFilters(criterion, preserveSelections, previousSelection.TextureCount, materialSource);
                    RefreshMaterialTextureParameterFilters(criterion, preserveSelections, previousSelection.TextureParameter, materialSource);
                }

                UpdateMaterialTextureCriteriaMetadata();
            }
            finally
            {
                _isRefreshingMaterialTextureFilters = false;
            }

            Filter();
        }

        private void RefreshMaterialTextureCountFilters(MaterialTextureFilterCriterion criterion, bool preserveSelections = false, string previousCountSelection = null, List<MaterialRecord> precomputedSource = null)
        {
            var materialSource = precomputedSource ?? GetMaterialTextureDropdownSource().ToList();
            var textureCountFilters = new[] { AllMaterialTextureCountFilterOption }.Concat(materialSource
                .Select(material => GetMaterialTextureCountForFilter(material, criterion.SelectedTextureType))
                .Distinct()
                .OrderBy(count => count)
                .Select(count => count.ToString()))
                .ToList();

            criterion.CountFilters.ReplaceAll(textureCountFilters);
            criterion.SelectedTextureCount = preserveSelections && !string.IsNullOrWhiteSpace(previousCountSelection)
                                              && textureCountFilters.Contains(previousCountSelection, StringComparer.OrdinalIgnoreCase)
                ? previousCountSelection
                : AllMaterialTextureCountFilterOption;
        }

        private void RefreshMaterialTextureParameterFilters(MaterialTextureFilterCriterion criterion, bool preserveSelections = false, string previousParameterSelection = null, List<MaterialRecord> precomputedSource = null)
        {
            var materialSource = precomputedSource ?? GetMaterialTextureDropdownSource().ToList();
            var textureParameterFilters = new[] { AllMaterialTextureParameterFilterOption }.Concat(MaterialFilter.GetTextureParameterNames(materialSource, criterion.SelectedTextureType)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
                .ToList();

            criterion.ParameterFilters.ReplaceAll(textureParameterFilters);
            criterion.SelectedTextureParameter = preserveSelections && !string.IsNullOrWhiteSpace(previousParameterSelection)
                                                   && textureParameterFilters.Contains(previousParameterSelection, StringComparer.OrdinalIgnoreCase)
                ? previousParameterSelection
                : AllMaterialTextureParameterFilterOption;
        }

        private void EnsureMaterialTextureCriteria()
        {
            if (MaterialTextureCriteria.Count == 0)
            {
                AddMaterialTextureCriterion();
            }
            else
            {
                UpdateMaterialTextureCriteriaMetadata();
            }
        }

        private void AddMaterialTextureCriterion()
        {
            var criterion = new MaterialTextureFilterCriterion();
            criterion.PropertyChanged += MaterialTextureCriterion_PropertyChanged;
            MaterialTextureCriteria.Add(criterion);
            UpdateMaterialTextureCriteriaMetadata();
            RefreshMaterialTextureCountFilters(criterion);
            RefreshMaterialTextureParameterFilters(criterion);
        }

        private void RemoveMaterialTextureCriterion(MaterialTextureFilterCriterion criterion)
        {
            if (criterion is null)
            {
                return;
            }

            criterion.PropertyChanged -= MaterialTextureCriterion_PropertyChanged;
            MaterialTextureCriteria.Remove(criterion);
            EnsureMaterialTextureCriteria();
            Filter();
        }

        private void UpdateMaterialTextureCriteriaMetadata()
        {
            for (int i = 0; i < MaterialTextureCriteria.Count; i++)
            {
                MaterialTextureCriteria[i].TypeLabel = i == 0 ? "Texture Type:" : "And Type:";
                MaterialTextureCriteria[i].CanRemove = MaterialTextureCriteria.Count > 1;
            }
        }

        private void MaterialTextureCriterion_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_isRefreshingMaterialTextureFilters || sender is not MaterialTextureFilterCriterion criterion)
            {
                return;
            }

            if (e.PropertyName == nameof(MaterialTextureFilterCriterion.SelectedTextureType))
            {
                _isRefreshingMaterialTextureFilters = true;
                try
                {
                    RefreshMaterialTextureCountFilters(criterion, preserveSelections: true, previousCountSelection: criterion.SelectedTextureCount);
                    RefreshMaterialTextureParameterFilters(criterion, preserveSelections: true, previousParameterSelection: criterion.SelectedTextureParameter);
                }
                finally
                {
                    _isRefreshingMaterialTextureFilters = false;
                }
            }

            Filter();
        }

        private void AddMaterialTextureCriterion_Click(object sender, RoutedEventArgs e)
        {
            AddMaterialTextureCriterion();
        }

        private void RemoveMaterialTextureCriterion_Click(object sender, RoutedEventArgs e)
        {
            RemoveMaterialTextureCriterion((sender as FrameworkElement)?.Tag as MaterialTextureFilterCriterion);
        }

        private void EnsureGestureCriteria()
        {
            if (GestureCriteria.Count == 0)
            {
                AddGestureCriterion();
            }
            else
            {
                UpdateGestureCriteriaMetadata();
            }
        }

        private void AddGestureCriterion()
        {
            var criterion = new GestureFilterCriterion();
            criterion.PropertyChanged += GestureCriterion_PropertyChanged;
            GestureCriteria.Add(criterion);
            UpdateGestureCriteriaMetadata();
        }

        private void RemoveGestureCriterion(GestureFilterCriterion criterion)
        {
            if (criterion is null)
            {
                return;
            }

            criterion.PropertyChanged -= GestureCriterion_PropertyChanged;
            GestureCriteria.Remove(criterion);
            EnsureGestureCriteria();
            Filter();
        }

        private void UpdateGestureCriteriaMetadata()
        {
            for (int i = 0; i < GestureCriteria.Count; i++)
            {
                GestureCriteria[i].GroupLabel = $"Gesture {i + 1}:";
                GestureCriteria[i].CanRemove = GestureCriteria.Count > 1;
            }
        }

        private void GestureCriterion_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not nameof(GestureFilterCriterion.GroupLabel) and not nameof(GestureFilterCriterion.CanRemove))
            {
                Filter();
            }
        }

        private void AddGestureCriterion_Click(object sender, RoutedEventArgs e)
        {
            AddGestureCriterion();
        }

        private void RemoveGestureCriterion_Click(object sender, RoutedEventArgs e)
        {
            RemoveGestureCriterion((sender as FrameworkElement)?.Tag as GestureFilterCriterion);
        }

        private void BrowseGestureFilterValue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string category)
            {
                return;
            }

            string currentValue = category == "StartingPoseSet" ? GestureStartingPoseSet : GestureStartingPoseAnim;
            string selectedValue = SelectGestureFilterValue(category, currentValue);
            if (string.IsNullOrEmpty(selectedValue))
            {
                return;
            }

            if (category == "StartingPoseSet")
            {
                GestureStartingPoseSet = selectedValue;
            }
            else
            {
                GestureStartingPoseAnim = selectedValue;
            }
        }

        private void BrowseGestureCriterionValue_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string category, CommandParameter: GestureFilterCriterion criterion })
            {
                return;
            }

            string currentValue = category switch
            {
                "PoseSet" => criterion.PoseSet,
                "PoseAnim" => criterion.PoseAnim,
                "GestureSet" => criterion.GestureSet,
                "GestureAnim" => criterion.GestureAnim,
                "TransitionSet" => criterion.TransitionSet,
                "TransitionAnim" => criterion.TransitionAnim,
                _ => null,
            };
            string selectedValue = SelectGestureFilterValue(category, currentValue);
            if (string.IsNullOrEmpty(selectedValue))
            {
                return;
            }

            switch (category)
            {
                case "PoseSet": criterion.PoseSet = selectedValue; break;
                case "PoseAnim": criterion.PoseAnim = selectedValue; break;
                case "GestureSet": criterion.GestureSet = selectedValue; break;
                case "GestureAnim": criterion.GestureAnim = selectedValue; break;
                case "TransitionSet": criterion.TransitionSet = selectedValue; break;
                case "TransitionAnim": criterion.TransitionAnim = selectedValue; break;
            }
        }

        private string SelectGestureFilterValue(string category, string currentValue)
        {
            IEnumerable<string> values = category switch
            {
                "StartingPoseSet" => CurrentDataBase.GestureTracks.Select(track => track.StartingPoseSet),
                "StartingPoseAnim" => CurrentDataBase.GestureTracks.Select(track => track.StartingPoseAnim),
                "PoseSet" => CurrentDataBase.GestureTracks.SelectMany(track => track.Gestures).Select(gesture => gesture.PoseSet),
                "PoseAnim" => CurrentDataBase.GestureTracks.SelectMany(track => track.Gestures).Select(gesture => gesture.PoseAnim),
                "GestureSet" => CurrentDataBase.GestureTracks.SelectMany(track => track.Gestures).Select(gesture => gesture.GestureSet),
                "GestureAnim" => CurrentDataBase.GestureTracks.SelectMany(track => track.Gestures).Select(gesture => gesture.GestureAnim),
                "TransitionSet" => CurrentDataBase.GestureTracks.SelectMany(track => track.Gestures).Select(gesture => gesture.TransitionSet),
                "TransitionAnim" => CurrentDataBase.GestureTracks.SelectMany(track => track.Gestures).Select(gesture => gesture.TransitionAnim),
                _ => [],
            };
            List<string> options = values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return StringSelectorDialog.GetValue(
                this,
                $"Search or scroll to select a {GetGestureFilterCategoryLabel(category)}.",
                $"Select {GetGestureFilterCategoryLabel(category)}",
                options,
                currentValue);
        }

        private void BrowseTrackPropFilterValue_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.Tag is not string category)
            {
                return;
            }

            bool selectPropName = category == "PropName";
            IEnumerable<string> values = selectPropName
                ? CurrentDataBase.PropActions.Select(propAction => propAction.PropName)
                : CurrentDataBase.PropActions.Select(propAction => propAction.ActionName);
            List<string> options = values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToList();
            string label = selectPropName ? "nmProp" : "nmAction";
            string currentValue = selectPropName ? TrackPropNameFilter : TrackActionNameFilter;
            string selectedValue = StringSelectorDialog.GetValue(
                this,
                $"Search or scroll to select an {label} name.",
                $"Select {label}",
                options,
                currentValue);

            if (string.IsNullOrEmpty(selectedValue))
            {
                return;
            }

            if (selectPropName)
            {
                TrackPropNameFilter = selectedValue;
            }
            else
            {
                TrackActionNameFilter = selectedValue;
            }
        }

        private static string GetGestureFilterCategoryLabel(string category) => category switch
        {
            "StartingPoseSet" => "starting pose set",
            "StartingPoseAnim" => "starting pose animation",
            "PoseSet" => "pose set",
            "PoseAnim" => "pose animation",
            "GestureSet" => "gesture set",
            "GestureAnim" => "gesture animation",
            "TransitionSet" => "transition set",
            "TransitionAnim" => "transition animation",
            _ => "gesture value",
        };

        private static int GetMaterialTextureCountForFilter(MaterialRecord material, string textureTypeFilter)
        {
            if (string.Equals(textureTypeFilter, AllMaterialTextureTypeFilterOption, StringComparison.OrdinalIgnoreCase))
            {
                return MaterialFilter.GetTextureParameterTypeCount(material);
            }

            return MaterialFilter.GetTextureParameterTypeCount(material, textureTypeFilter);
        }

        private static IEnumerable<MatSetting> GetMaterialTextureSettingsForFilter(MaterialRecord material, string textureTypeFilter)
        {
            var textureSettings = MaterialFilter.GetTextureSettings(material);
            if (string.Equals(textureTypeFilter, AllMaterialTextureTypeFilterOption, StringComparison.OrdinalIgnoreCase))
            {
                return textureSettings;
            }

            return textureSettings.Where(setting => string.Equals(MaterialFilter.GetTextureParameterType(setting), textureTypeFilter, StringComparison.OrdinalIgnoreCase));
        }

        private static bool MatchesMaterialTextureCriterion(MaterialRecord material, string textureTypeFilter, string textureCountFilter, string textureParameterFilter)
        {
            bool allTypes = string.Equals(textureTypeFilter, AllMaterialTextureTypeFilterOption, StringComparison.OrdinalIgnoreCase);
            bool allCounts = string.Equals(textureCountFilter, AllMaterialTextureCountFilterOption, StringComparison.OrdinalIgnoreCase);
            bool allParams = string.Equals(textureParameterFilter, AllMaterialTextureParameterFilterOption, StringComparison.OrdinalIgnoreCase);
            if (allTypes && allCounts && allParams)
            {
                return true;
            }

            int expectedCount = -1;
            if (!allCounts && !int.TryParse(textureCountFilter, out expectedCount))
            {
                return false;
            }

            int textureCount = 0;
            bool parameterMatched = allParams;
            List<MatSetting> settings = material?.MatSettings;
            if (settings is not null)
            {
                for (int i = 0; i < settings.Count; i++)
                {
                    MatSetting setting = settings[i];
                    if (setting is not { Name: not null, Parm1: not null }
                        || !setting.Name.Contains("Texture", StringComparison.OrdinalIgnoreCase)
                        || string.IsNullOrWhiteSpace(setting.Parm1))
                    {
                        continue;
                    }

                    if (!allTypes && !string.Equals(MaterialFilter.GetTextureParameterType(setting), textureTypeFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    textureCount++;
                    if (!parameterMatched && string.Equals(MaterialFilter.GetTextureParameterName(setting), textureParameterFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        parameterMatched = true;
                    }
                }
            }

            if (!parameterMatched)
            {
                return false;
            }

            if (!allTypes && allCounts)
            {
                return textureCount > 0;
            }

            if (allCounts)
            {
                return true;
            }

            return textureCount == expectedCount;
        }

        private static bool MatchesMaterialTextureNameFilter(MaterialRecord material, string textureNameFilter)
        {
            if (string.IsNullOrWhiteSpace(textureNameFilter))
            {
                return true;
            }

            List<MatSetting> settings = material?.MatSettings;
            if (settings is null)
            {
                return false;
            }

            for (int i = 0; i < settings.Count; i++)
            {
                MatSetting setting = settings[i];
                if (setting is { Name: not null, Parm1: not null, Parm2: not null }
                    && setting.Name.Contains("Texture", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(setting.Parm1)
                    && setting.Parm2.Contains(textureNameFilter, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private bool MaterialTabFilter(object obj)
        {
            if (obj is not MaterialRecord materialRecord)
            {
                return false;
            }

            if (!AssetFilters.MaterialFilter.Filter(materialRecord))
            {
                return false;
            }

            if (!MatchesMaterialUsageFilterSet(materialRecord, _cachedMaterialUsageFilterSet))
            {
                return false;
            }

            if (!MatchesMaterialTextureNameFilter(materialRecord, SelectedMaterialTextureNameFilter))
            {
                return false;
            }

            for (int i = 0; i < MaterialTextureCriteria.Count; i++)
            {
                var criterion = MaterialTextureCriteria[i];
                if (!MatchesMaterialTextureCriterion(materialRecord, criterion.SelectedTextureType, criterion.SelectedTextureCount, criterion.SelectedTextureParameter))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool MatchesMaterialUsageFilterSet(MaterialRecord material, HashSet<string> selectedUsageFilters)
        {
            if (selectedUsageFilters is null || selectedUsageFilters.Count == 0)
            {
                return true;
            }
            string[] usedOn = material?.UsedOn;
            if (usedOn is null)
            {
                return false;
            }
            for (int i = 0; i < usedOn.Length; i++)
            {
                if (selectedUsageFilters.Contains(usedOn[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool MatchesMaterialUsageFilter(MaterialRecord material, string usageFilters)
        {
            var selectedUsageFilters = ParseSelectedMaterialUsageFilters(usageFilters);
            return MatchesMaterialUsageFilterSet(material, selectedUsageFilters);
        }

        private static HashSet<string> ParseSelectedMaterialUsageFilters(string usageFilters)
        {
            return string.IsNullOrWhiteSpace(usageFilters)
                ? []
                : usageFilters.Split([MaterialUsageFilterDelimiter], StringSplitOptions.RemoveEmptyEntries)
                    .Select(filter => filter.Trim())
                    .Where(filter => !string.IsNullOrWhiteSpace(filter))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private void ApplyAnimationTypeFilter()
        {
            if (AssetFilters?.AnimationFilter?.Filters is null)
            {
                return;
            }

            var normalFilter = AssetFilters.AnimationFilter.Filters
                .FirstOrDefault(f => f.FilterName == "Only Animations");
            var perfFilter = AssetFilters.AnimationFilter.Filters
                .FirstOrDefault(f => f.FilterName == "Only Performances (ME3)");

            if (normalFilter is null || perfFilter is null)
            {
                return;
            }

            normalFilter.IsSelected = SelectedAnimationTypeFilter == NormalAnimationFilterOption;
            perfFilter.IsSelected = SelectedAnimationTypeFilter == AmbientPerformanceFilterOption;
        }

        private bool MeshTabFilter(object obj)
        {
            if (obj is not MeshRecord meshRecord)
            {
                return false;
            }

            if (!AssetFilters.MeshFilter.Filter(meshRecord))
            {
                return false;
            }

            return SelectedMeshTypeFilter switch
            {
                SkeletalMeshFilterOption => meshRecord.IsSkeleton,
                StaticMeshFilterOption => !meshRecord.IsSkeleton,
                _ => true
            };
        }

        private bool VfxTabFilter(object obj)
        {
            if (obj is not ParticleSysRecord particleRecord)
            {
                return false;
            }

            if (!AssetFilters.ParticleFilter.Filter(particleRecord))
            {
                return false;
            }

            return SelectedVfxTypeFilter switch
            {
                ParticleSystemFilterOption => particleRecord.VFXType == ParticleSysRecord.VFXClass.ParticleSystem,
                var effectType when effectType == AssetFilters.VfxEffectFilterName => particleRecord.VFXType == AssetFilters.VfxEffectClass,
                _ => true
            };
        }

        private void RefreshTextureDropdownFilters(bool resetCategory = true)
        {
            if (resetCategory)
            {
                _selectedTextureCategoryFilter = TextureFilter.AllCategory;
                OnPropertyChanged(nameof(SelectedTextureCategoryFilter));
            }

            var textures = CurrentDataBase.Textures
                .Where(texture => TextureFilter.MatchesCategory(texture, SelectedTextureCategoryFilter))
                .ToList();
            TextureTypeFilters.ClearEx();
            TextureSizeFilters.ClearEx();

            TextureTypeFilters.Add(AllTextureFilterOption);
            TextureTypeFilters.AddRange(textures
                .Select(t => t.CFormat)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase));

            TextureSizeFilters.Add(AllTextureFilterOption);
            TextureSizeFilters.AddRange(textures
                .Select(t => new { t.SizeX, t.SizeY, Display = $"{t.SizeX}x{t.SizeY}" })
                .GroupBy(t => t.Display, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.First().SizeX)
                .ThenBy(g => g.First().SizeY)
                .Select(g => g.Key));

            SelectedTextureTypeFilter = AllTextureFilterOption;
            SelectedTextureSizeFilter = AllTextureFilterOption;
        }

        private bool TextureTabFilter(object obj)
        {
            if (obj is not TextureRecord textureRecord)
            {
                return false;
            }

            if (!AssetFilters.TextureFilter.Filter(textureRecord)
                || !TextureFilter.MatchesCategory(textureRecord, SelectedTextureCategoryFilter))
            {
                return false;
            }

            if (!string.Equals(SelectedTextureTypeFilter, AllTextureFilterOption, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(textureRecord.CFormat, SelectedTextureTypeFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (string.Equals(SelectedTextureSizeFilter, AllTextureFilterOption, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var textureSize = $"{textureRecord.SizeX}x{textureRecord.SizeY}";
            return string.Equals(textureSize, SelectedTextureSizeFilter, StringComparison.OrdinalIgnoreCase);
        }

        private void CancelPendingLineTlkLoad()
        {
            _lineTlkVersion++;
            _lineTlkCts?.Cancel();
            _lineTlkCts?.Dispose();
            _lineTlkCts = null;
            IsGettingTLKs = false;
        }

        private void CancelPendingFilePathIndexBuild()
        {
            _filePathIndexCts?.Cancel();
            _filePathIndexCts?.Dispose();
            _filePathIndexCts = null;
        }

        private void StartBuildFilePathIndexAsync(MEGame targetGame)
        {
            CancelPendingFilePathIndexBuild();
            _filePathIndex = null;
            if (CurrentDataBase is null || CurrentDataBase.FileList.Count == 0)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _filePathIndexCts = cts;
            CancellationToken token = cts.Token;
            AssetDatabaseFilePathResolver.BuildIndexAsync(CurrentDataBase, targetGame, token)
                .ContinueWithOnUIThread(task =>
                {
                    if (token.IsCancellationRequested || _isClosing || CurrentGame != targetGame || !task.IsCompletedSuccessfully)
                    {
                        return;
                    }
                    _filePathIndex = task.Result;
                });
        }

        private void GetConvoLinesBackground()
        {
            CancelPendingLineTlkLoad();
            if (CurrentGame.IsGame1())
            {
                RefreshSpeakerList();
                return;
            }
#if DEBUG
            System.Diagnostics.Debug.WriteLine("Line worker getting Strings from TLK");
#endif
            IsGettingTLKs = true;
            int version = _lineTlkVersion;
            var cts = new CancellationTokenSource();
            _lineTlkCts = cts;
            CancellationToken token = cts.Token;

            ConvoLine[] snapshot = CurrentDataBase.Lines.ToArray();
            MEGame targetGame = CurrentGame;

            Task.Run(() => ResolveLineStringsOffThread(snapshot, targetGame, token), token)
                .ContinueWithOnUIThread(task =>
                {
                    if (_isClosing || version != _lineTlkVersion || targetGame != CurrentGame)
                    {
                        return;
                    }

                    if (task.IsCanceled || task.IsFaulted)
                    {
                        IsGettingTLKs = false;
                        CommandManager.InvalidateRequerySuggested();
                        return;
                    }

                    string[] resolved = task.Result;
                    for (int i = 0; i < snapshot.Length && i < resolved.Length; i++)
                    {
                        snapshot[i].Line = resolved[i];
                    }

                    CommandManager.InvalidateRequerySuggested();

                    int lineCountWithEmptyLines = CurrentDataBase.Lines.Count;
                    CurrentDataBase.Lines.RemoveAll(l => l.Line == "No Data");
                    int numEmptyLines = lineCountWithEmptyLines - CurrentDataBase.Lines.Count;

                    RefreshSpeakerList();
                    if (numEmptyLines > 0)
                    {
                        menu_SaveXEmptyLines.IsEnabled = true;
                    }
                    IsGettingTLKs = false;
                    InvalidateLineSearchIndex();
                    if (!_isClosing && currentView == 8)
                    {
                        _ = GetLineSearchIndexAsync();
                        Filter();
                    }
                    if (CurrentDataBase.Lines.Count == 0)
                    {
                        MessageBox.Show("Line list is empty! Make sure you have TLKs loaded in TLK Manager.");
                    }
#if DEBUG
                    System.Diagnostics.Debug.WriteLine($"ADB: {numEmptyLines} empty lines");
                    System.Diagnostics.Debug.WriteLine("Line worker done");
#endif
                });
        }

        private static string[] ResolveLineStringsOffThread(ConvoLine[] lines, MEGame game, CancellationToken token)
        {
            var resolved = new string[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                int strRef = lines[i].StrRef;
                resolved[i] = game switch
                {
                    MEGame.ME2 => ME2TalkFiles.FindDataById(strRef),
                    MEGame.ME3 => ME3TalkFiles.FindDataById(strRef),
                    MEGame.LE2 => LE2TalkFiles.FindDataById(strRef),
                    MEGame.LE3 => LE3TalkFiles.FindDataById(strRef),
                    MEGame.LMP => LMPTalkFiles.FindDataById(strRef),
                    _ => lines[i].Line
                };
            }
            return resolved;
        }

        #endregion

        #region UserCommands

        public void GenerateDatabase()
        {
            var shouldGenerate = MessageBox.Show($"Generate a new database for {CurrentGame}?", "Generating new DB", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            if (shouldGenerate)
            {
                ScanGame();
            }
        }

        public async void GenerateAllDatabases()
        {
            var shouldGenerate = MessageBox.Show("Generate new databases for all games?", "Generating all databases", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            if (!shouldGenerate)
            {
                return;
            }

            var originalGame = CurrentGame;
            var originalCurrentView = currentView;
            _isGeneratingAllDatabases = true;
            InitializeAllGamesScanProgress();

            BusyHeader = "Generating databases for all games";
            BusyText = "Preparing scans...";
            BusyBarInd = false;
            IsBusy = true;
            TopDock.IsEnabled = false;
            MidDock.IsEnabled = false;

            try
            {
                foreach (var game in DatabaseGenerationGames)
                {
                    if (_isClosing || DumpCanceled)
                    {
                        break;
                    }

                    string rootPath = MEDirectories.GetDefaultGamePath(game);
                    if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                    {
                        SetAllGamesScanStatus(game, "Skipped (game not found)");
                        continue;
                    }

                    SetAllGamesScanStatus(game, "Queued");

                    try
                    {
                        await ScanGameAsync(game, updateUiAfterScan: false, showCompletionMessage: false, preserveBusyState: true, manageWindowState: false, showMissingGameMessage: false);
                        if (!DumpCanceled && !_isClosing)
                        {
                            SetAllGamesScanStatus(game, "Completed");
                        }
                    }
                    catch (Exception ex)
                    {
                        SetAllGamesScanStatus(game, $"Failed ({ex.GetBaseException().Message})");
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_isClosing)
                {
                    MessageBox.Show(this, $"All database generation failed:\n\n{ex.FlattenException()}", "All database generation failed", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            finally
            {
                _isGeneratingAllDatabases = false;
                IsBusy = false;
                TopDock.IsEnabled = true;
                MidDock.IsEnabled = true;
                CommandManager.InvalidateRequerySuggested();
            }

            if (_isClosing)
            {
                return;
            }

            if (originalGame != MEGame.Unknown)
            {
                SwitchGame(GetSwitchGameParameter(originalGame));
                currentView = originalCurrentView;
            }

            string summary = string.Join("\n", AllGamesScanProgress);
            MessageBox.Show(this, summary, "All database generation finished", MessageBoxButton.OK, MessageBoxImage.Information);
            ClearAllGamesScanProgress();
        }

        public void SwitchGame(object param)
        {
            var p = param as string;
            // Cancel any in-flight database/TLK/path-index loads BEFORE clearing CurrentDataBase.
            cancelloading?.Cancel();
            cancelloading?.Dispose();
            cancelloading = null;
            CancelPendingLineTlkLoad();
            CancelPendingFilePathIndexBuild();
            CancelPendingTlkLoad();

            UnloadMorphPreview();
            UnloadGesturePreview();
            btn_GesturePreviewToggle.IsChecked = false;
            btn_GesturePreviewToggle.Content = "Toggle Gesture Preview";
            UnloadVfxPreview();
            DisposeVfxPreviewActorPackages();
            if (btn_VfxPreviewToggle != null) btn_VfxPreviewToggle.IsChecked = false;
            switchME1_menu.IsChecked = false;
            switchME2_menu.IsChecked = false;
            switchME3_menu.IsChecked = false;
            switchLE1_menu.IsChecked = false;
            switchLE2_menu.IsChecked = false;
            switchLE3_menu.IsChecked = false;
            switchLMP_menu.IsChecked = false;
            ClearDataBase();
            currentView = _isImportMode ? (_importMeshesOnly ? 3 : 2) : 0;
            MeshRendererTab_MeshRenderer?.UnloadExport();
            meshPcc?.Dispose();
            meshPcc = null;
            btn_MeshRenderToggle.IsChecked = false;
            btn_MeshRenderToggle.Content = "Toggle Mesh Rendering";
            EmbeddedTextureViewerTab_EmbeddedTextureViewer?.UnloadExport();
            BIKExternalExportLoaderTab_BIKExternalExportLoader?.UnloadExport();
            textPcc?.Dispose();
            textPcc = null;
            textPccStream?.Dispose();
            textPccStream = null;
            btn_TextRenderToggle.IsChecked = false;
            btn_TextRenderToggle.Content = "Toggle Texture Rendering";
            TearDownAnimationPreview();
            RestoreAmbPerfMasterPccAsync();
            btn_AnimPreviewToggle.IsChecked = false;
            btn_AnimPreviewToggle.Content = "Toggle Animation Preview";
            MaterialEditorExportLoader_Control?.UnloadExport();
            materialPreviewPcc?.Dispose();
            materialPreviewPcc = null;
            SoundpanelWPF_ADB?.UnloadExport();
            audioPcc?.Dispose();
            audioPcc = null;
            SoundpanelWPF_ADB?.FreeAudioResources();
            btn_LinePlaybackToggle.IsChecked = false;
            btn_LinePlaybackToggle.IsEnabled = true;
            tabCtrl_plotUsage.SelectedIndex = 0;
            if (tabCtrl_plotFavorites != null)
            {
                tabCtrl_plotFavorites.SelectedIndex = 0;
            }
            SelectedPlotUsages.ClearEx();
            lstbx_PlotBool.SelectedIndex = -1;
            lstbx_PlotInt.SelectedIndex = -1;
            lstbx_PlotFloat.SelectedIndex = -1;
            lstbx_PlotTrans.SelectedIndex = -1;
            lstbx_PlotCond.SelectedIndex = -1;
            if (lstbx_FavPlotBool != null) lstbx_FavPlotBool.SelectedIndex = -1;
            if (lstbx_FavPlotInt != null) lstbx_FavPlotInt.SelectedIndex = -1;
            if (lstbx_FavPlotFloat != null) lstbx_FavPlotFloat.SelectedIndex = -1;
            if (lstbx_FavPlotTrans != null) lstbx_FavPlotTrans.SelectedIndex = -1;
            if (lstbx_FavPlotCond != null) lstbx_FavPlotCond.SelectedIndex = -1;
            bool updateDefaultDB = CurrentGame != MEGame.Unknown;
            switch (p)
            {
                case "ME1":
                    CurrentGame = MEGame.ME1;
                    switchME1_menu.IsChecked = true;
                    break;
                case "ME2":
                    CurrentGame = MEGame.ME2;
                    switchME2_menu.IsChecked = true;
                    break;
                case "ME3":
                    CurrentGame = MEGame.ME3;
                    switchME3_menu.IsChecked = true;
                    break;
                case "LE1":
                    CurrentGame = MEGame.LE1;
                    switchLE1_menu.IsChecked = true;
                    break;
                case "LE2":
                    CurrentGame = MEGame.LE2;
                    switchLE2_menu.IsChecked = true;
                    break;
                case "LE3":
                    CurrentGame = MEGame.LE3;
                    switchLE3_menu.IsChecked = true;
                    break;
                case "LMP":
                    CurrentGame = MEGame.LMP;
                    switchLMP_menu.IsChecked = true;
                    break;
            }

            if (updateDefaultDB)
            {
                Settings.AssetDB_DefaultGame = CurrentGame.ToString();
            }
            CurrentDBPath = GetDBPath(CurrentGame);

            if (CurrentDBPath != null && File.Exists(CurrentDBPath))
            {
                Settings.AssetDBGame = CurrentGame.ToString();
                cancelloading = new CancellationTokenSource();
                CancellationToken loadToken = cancelloading.Token;
                MEGame targetGame = CurrentGame;
                var start = DateTime.UtcNow;

                // Fast path: if the current on-disk archive is already cached in memory (e.g. startup prewarm
                // or previously opened in this session), populate immediately without flashing a busy overlay.
                if (AssetDBCache.TryPopulateFromCache(CurrentDBPath, targetGame, CurrentDataBase))
                {
                    FinishLoadingCurrentDatabase(start);
                    return;
                }

                CurrentOverallOperationText = "Loading database";
                BusyHeader = $"Loading database for {targetGame}";
                BusyText = "Please wait...";
                BusyBarInd = true;
                IsBusy = true;
                // Load into a dedicated AssetDB off-thread so rapid game switches never race on CurrentDataBase.
                var stagedDb = new AssetDB();
                LoadDatabase(CurrentDBPath, targetGame, stagedDb, loadToken).ContinueWithOnUIThread(prevTask =>
                {
                    if (loadToken.IsCancellationRequested || _isClosing || CurrentGame != targetGame)
                    {
                        return;
                    }

                    if (prevTask.IsFaulted)
                    {
                        IsBusy = false;
                        CurrentOverallOperationText = "Failed to load database.";
                        string errMsg = prevTask.Exception?.GetBaseException().Message ?? "Unknown error";
                        MessageBox.Show(this, $"Failed to load {targetGame} database:\n\n{errMsg}", "Asset Database", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    CopyLoadedDatabaseIntoCurrent(stagedDb);

                    if (CurrentDataBase.DatabaseVersion == null || CurrentDataBase.DatabaseVersion != dbCurrentBuild)
                    {
                        var warn = PromptOutdatedDatabaseAction(CurrentDataBase.DatabaseVersion, dbCurrentBuild);
                        if (warn == OutdatedDatabaseAction.Cancel)
                        {
                            ClearDataBase();
                            IsBusy = false;
                        }
                        else if (warn == OutdatedDatabaseAction.RebuildAllGames)
                        {
                            GenerateAllDatabases();
                        }
                        else
                        {
                            ScanGame();
                        }
                    }
                    else
                    {
                        FinishLoadingCurrentDatabase(start);
                    }
                });
            }
            else
            {
                IsBusy = false;
                CurrentOverallOperationText = "No database found.";
            }
        }

        private void CopyLoadedDatabaseIntoCurrent(AssetDB stagedDb)
        {
            CurrentDataBase.Clear();
            CurrentDataBase.Game = stagedDb.Game;
            CurrentDataBase.GenerationDate = stagedDb.GenerationDate;
            CurrentDataBase.DatabaseVersion = stagedDb.DatabaseVersion;
            CurrentDataBase.Localization = stagedDb.Localization;
            CurrentDataBase.FileList.AddRange(stagedDb.FileList);
            CurrentDataBase.ContentDir.AddRange(stagedDb.ContentDir);
            CurrentDataBase.AddRecords(stagedDb);
        }

        private void FinishLoadingCurrentDatabase(DateTime start)
        {
            var dlcs = MELoadedDLC.GetDLCNamesWithMounts(CurrentGame);
            dlcs["BioGame"] = 0;
            var fileEntries = new List<FileDirPair>(CurrentDataBase.FileList.Count);
            foreach ((string fileName, int directoryKey) in CurrentDataBase.FileList)
            {
                var cd = CurrentDataBase.ContentDir[directoryKey];
                int mount = -1;
                if (!dlcs.TryGetValue(cd, out mount))
                {
                    mount = -1;
                    string normalizedContentDir = cd.NormalizeDLCFolderName();
                    if (!string.IsNullOrWhiteSpace(normalizedContentDir) && !dlcs.TryGetValue(normalizedContentDir, out mount))
                    {
                        mount = -1;
                    }
                }
                fileEntries.Add(new(fileName, cd, mount));
            }
            FileListExtended.ReplaceAll(fileEntries);

            Localization = CurrentDataBase.Localization;
            RebuildConversationLookup();
            AssetFilters.MaterialFilter.LoadFromDatabase(CurrentDataBase);
            RefreshFavoritePlotCollections(CurrentGame);

            // Defer non-active tab dropdown/asset preparation until those tabs are actually opened.
            _materialFiltersDirty = true;
            _textureFiltersDirty = true;
            _morphFacesDirty = true;
            if (currentView == 2 || _isMaterialSelectionMode)
            {
                EnsureMaterialFiltersLoaded();
            }
            if (currentView == 4)
            {
                EnsureTextureFiltersLoaded();
            }
            if (currentView == 15)
            {
                EnsureMorphFacesLoaded();
            }

            IsBusy = false;
            CurrentOverallOperationText = $"Database generated {CurrentDataBase.GenerationDate} Classes: {CurrentDataBase.ClassRecords.Count} " +
                                          $"Animations: {CurrentDataBase.Animations.Count} Materials: {CurrentDataBase.Materials.Count} Meshes: {CurrentDataBase.Meshes.Count} " +
                                          $"Particles: {CurrentDataBase.Particles.Count} Textures: {CurrentDataBase.Textures.Count} Elements: {CurrentDataBase.GUIElements.Count} " +
                                          $"Lines: {CurrentDataBase.Lines.Count} TLKs: {CurrentDataBase.TlkStrings.Count} Actors: {CurrentDataBase.Actors.Count} " +
                                          $"Tags: {CurrentDataBase.Tags.Count} Gesture Tracks: {CurrentDataBase.GestureTracks.Count} Track Props: {CurrentDataBase.PropActions.Count} " +
                                          $"Morph Faces: {CurrentDataBase.MorphFaces.Count} BioPlanet Materials: {CurrentDataBase.BioPlanetMaterials.Count}";
#if DEBUG
            var end = DateTime.UtcNow;
            double length = (end - start).TotalMilliseconds;
            CurrentOverallOperationText = $"{CurrentOverallOperationText} LoadTime: {length:F1}ms";
#endif

            StartBuildFilePathIndexAsync(CurrentGame);
            StartLoadTlkDataAsync(CurrentGame, Localization);
            GetConvoLinesBackground();

            if (_isMaterialSelectionMode)
            {
                ConfigureMaterialSelectionMode();
            }
        }

        private void EnsureMaterialFiltersLoaded()
        {
            if (!_materialFiltersDirty)
            {
                return;
            }

            _materialFiltersDirty = false;
            RefreshMaterialUsageDropdownFilters();
            RefreshMaterialTextureDropdownFilters();
        }

        private void EnsureTextureFiltersLoaded()
        {
            if (!_textureFiltersDirty)
            {
                return;
            }

            _textureFiltersDirty = false;
            RefreshTextureDropdownFilters();
        }

        private void EnsureMorphFacesLoaded()
        {
            if (!_morphFacesDirty)
            {
                return;
            }

            _morphFacesDirty = false;
            RebuildMorphFaceAssets();
        }

        public static string GetDBPath(MEGame game)
        {
            return Path.Combine(AppDirectories.AppDataFolder, $"AssetDB{game}.zip");
        }

        /// <summary>
        /// Refreshes any currently open <see cref="AssetDatabaseWindow"/> showing <paramref name="game"/>
        /// after an incremental plot update has been saved to disk.
        /// </summary>
        public static void RefreshOpenWindowsPlotData(MEGame game, AssetDB updatedDb)
        {
            if (updatedDb == null || Application.Current == null)
            {
                return;
            }

            void Apply()
            {
                foreach (AssetDatabaseWindow window in Application.Current.Windows.OfType<AssetDatabaseWindow>())
                {
                    if (window.CurrentGame == game && !window.IsBusy)
                    {
                        window.ApplyUpdatedPlotData(updatedDb);
                    }
                }
            }

            if (Application.Current.Dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                Application.Current.Dispatcher.BeginInvoke(Apply);
            }
        }

        /// <summary>
        /// Refreshes any currently open <see cref="AssetDatabaseWindow"/> showing <paramref name="game"/>
        /// after an incremental full-file update has been saved to disk.
        /// </summary>
        public static void RefreshOpenWindows(MEGame game, AssetDB updatedDb)
        {
            if (updatedDb == null || Application.Current == null)
            {
                return;
            }

            void Apply()
            {
                foreach (AssetDatabaseWindow window in Application.Current.Windows.OfType<AssetDatabaseWindow>())
                {
                    if (window.CurrentGame == game && !window.IsBusy)
                    {
                        window.ApplyUpdatedDatabase(updatedDb);
                    }
                }
            }

            if (Application.Current.Dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                Application.Current.Dispatcher.BeginInvoke(Apply);
            }
        }

        /// <summary>
        /// Refreshes TLK strings, conversation line text, and gesture track TLK text in any currently open
        /// <see cref="AssetDatabaseWindow"/> showing <paramref name="game"/>.
        /// </summary>
        public static void RefreshOpenWindowsTlkData(MEGame game)
        {
            if (game == MEGame.Unknown)
            {
                return;
            }

            foreach (var key in CachedGameTlks.Keys.Where(k => k.Game == game).ToList())
            {
                CachedGameTlks.TryRemove(key, out _);
            }

            if (Application.Current == null)
            {
                return;
            }

            void Apply()
            {
                foreach (AssetDatabaseWindow window in Application.Current.Windows.OfType<AssetDatabaseWindow>())
                {
                    if (window.CurrentGame == game && !window.IsBusy)
                    {
                        window.ApplyUpdatedTlkData();
                    }
                }
            }

            if (Application.Current.Dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                Application.Current.Dispatcher.BeginInvoke(Apply);
            }
        }

        private void OnUserPlotLabelChanged(MEGame changedGame, PlotElementType elementType, int plotId)
        {
            if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            if (CurrentGame.ToLEVersion() != changedGame.ToLEVersion())
            {
                return;
            }

            void Refresh()
            {
                if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null)
                {
                    return;
                }

                List<PlotRecord> primaryList = elementType switch
                {
                    PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState => CurrentDataBase.PlotUsages.Bools,
                    PlotElementType.Integer => CurrentDataBase.PlotUsages.Ints,
                    PlotElementType.Float => CurrentDataBase.PlotUsages.Floats,
                    PlotElementType.Conditional => CurrentDataBase.PlotUsages.Conditionals,
                    PlotElementType.Transition or PlotElementType.Consequence => CurrentDataBase.PlotUsages.Transitions,
                    _ => null
                };
                if (primaryList == null)
                {
                    return;
                }

                PlotRecord matchingRecord = primaryList.FirstOrDefault(r => r.ElementID == plotId);
                if (matchingRecord != null)
                {
                    matchingRecord.LoadPath(CurrentGame);
                    CollectionViewSource.GetDefaultView(primaryList)?.Refresh();
                }

                List<PlotRecord> favoriteList = GetFavoritePlotListForElementType(elementType);
                if (favoriteList != null)
                {
                    PlotRecord matchingFavorite = favoriteList.FirstOrDefault(r => r.ElementID == plotId);
                    if (matchingFavorite != null && !ReferenceEquals(matchingFavorite, matchingRecord))
                    {
                        matchingFavorite.LoadPath(CurrentGame);
                    }
                    CollectionViewSource.GetDefaultView(favoriteList)?.Refresh();
                }

                bool isConditional = elementType == PlotElementType.Conditional;
                bool isTransition = elementType is PlotElementType.Transition or PlotElementType.Consequence;

                // Refresh any PlotUsage container labels referencing this conditional or transition ID.
                bool updatedAnySelectedUsage = false;
                if (isConditional || isTransition)
                {
                    foreach (PlotRecord rec in CurrentDataBase.PlotUsages.Bools
                                 .Concat(CurrentDataBase.PlotUsages.Ints)
                                 .Concat(CurrentDataBase.PlotUsages.Floats)
                                 .Concat(CurrentDataBase.PlotUsages.Transitions)
                                 .Concat(CurrentDataBase.PlotUsages.Conditionals))
                    {
                        if (rec.Usages == null)
                        {
                            continue;
                        }

                        foreach (PlotUsage usage in rec.Usages)
                        {
                            if (usage.ContainerID != plotId)
                            {
                                continue;
                            }

                            bool contextMatches = isConditional
                                ? usage.Context is PlotUsageContext.CndFile or PlotUsageContext.Conditional
                                : usage.Context == PlotUsageContext.Transition;
                            if (contextMatches)
                            {
                                usage.LoadContainerLabel(CurrentGame);
                            }
                        }
                    }

                    if (SelectedPlotUsages.Count > 0)
                    {
                        foreach (PlotUsage usage in SelectedPlotUsages)
                        {
                            if (usage.ContainerID == plotId)
                            {
                                usage.LoadContainerLabel(CurrentGame);
                                updatedAnySelectedUsage = true;
                            }
                        }
                    }
                }

                if (currentView == 9)
                {
                    Filter();
                    if (updatedAnySelectedUsage)
                    {
                        RefreshUsageView(lstbx_PlotUsages);
                    }
                    SyncSelectedPlotSemanticLabel();
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke(Refresh);
            }
        }

        private void AppendNewFileEntries(AssetDB updatedDb)
        {
            if (updatedDb == null || CurrentDataBase == null)
            {
                return;
            }

            // Append any newly discovered ContentDir and FileList entries without disturbing existing FileKeys.
            if (updatedDb.ContentDir != null && updatedDb.ContentDir.Count > CurrentDataBase.ContentDir.Count)
            {
                for (int i = CurrentDataBase.ContentDir.Count; i < updatedDb.ContentDir.Count; i++)
                {
                    CurrentDataBase.ContentDir.Add(updatedDb.ContentDir[i]);
                }
            }

            if (updatedDb.FileList != null && updatedDb.FileList.Count > CurrentDataBase.FileList.Count)
            {
                var dlcs = MELoadedDLC.GetDLCNamesWithMounts(CurrentGame);
                dlcs.TryAdd("BioGame", 0);
                for (int i = CurrentDataBase.FileList.Count; i < updatedDb.FileList.Count; i++)
                {
                    FileNameDirKeyPair entry = updatedDb.FileList[i];
                    CurrentDataBase.FileList.Add(entry);

                    string cd = entry.DirectoryKey >= 0 && entry.DirectoryKey < CurrentDataBase.ContentDir.Count
                        ? CurrentDataBase.ContentDir[entry.DirectoryKey]
                        : "Unknown";
                    int mount = -1;
                    if (!dlcs.TryGetValue(cd, out mount))
                    {
                        string normalizedContentDir = cd.NormalizeDLCFolderName();
                        if (!string.IsNullOrWhiteSpace(normalizedContentDir))
                        {
                            dlcs.TryGetValue(normalizedContentDir, out mount);
                        }
                    }

                    FileListExtended.Add(new FileDirPair(entry.FileName, cd, mount));
                }
            }
        }

        private static void ReplaceListInPlace<T>(List<T> target, List<T> source)
        {
            target.Clear();
            if (source != null)
            {
                target.AddRange(source);
            }
        }

        private async void ApplyUpdatedTlkData()
        {
            if (_isClosing || CurrentDataBase == null)
            {
                return;
            }

            try
            {
                StartLoadTlkDataAsync(CurrentGame, Localization, forceReload: true);

                if (!CurrentGame.IsGame1() && !IsGettingTLKs)
                {
                    if (!string.IsNullOrWhiteSpace(CurrentDBPath) && File.Exists(CurrentDBPath))
                    {
                        MEGame game = CurrentGame;
                        string dbPath = CurrentDBPath;
                        List<ConvoLine> diskLines = await Task.Run(() =>
                        {
                            AssetDB diskDb = AssetDBPlotUpdater.LoadDatabaseArchive(game, dbPath, out _);
                            return diskDb?.Lines;
                        });

                        if (_isClosing || CurrentGame != game)
                        {
                            return;
                        }

                        if (diskLines is { Count: > 0 } && diskLines.Count > CurrentDataBase.Lines.Count)
                        {
                            var existingStrRefs = new HashSet<int>(CurrentDataBase.Lines.Select(l => l.StrRef));
                            bool added = false;
                            foreach (ConvoLine diskLine in diskLines)
                            {
                                if (diskLine != null && existingStrRefs.Add(diskLine.StrRef))
                                {
                                    CurrentDataBase.Lines.Add(diskLine);
                                    added = true;
                                }
                            }

                            if (added)
                            {
                                CurrentDataBase.Lines.Sort((a, b) => a.StrRef.CompareTo(b.StrRef));
                                CollectionViewSource.GetDefaultView(CurrentDataBase.Lines)?.Refresh();
                            }
                        }
                    }

                    if (!_isClosing && !IsGettingTLKs)
                    {
                        GetConvoLinesBackground();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error applying updated TLK data: {ex.FlattenException()}");
            }
        }

        private void ApplyUpdatedDatabase(AssetDB updatedDb)
        {
            if (updatedDb == null || CurrentDataBase == null)
            {
                return;
            }

            AppendNewFileEntries(updatedDb);

            ReplaceListInPlace(CurrentDataBase.ClassRecords, updatedDb.ClassRecords);
            ReplaceListInPlace(CurrentDataBase.Materials, updatedDb.Materials);
            ReplaceListInPlace(CurrentDataBase.MaterialBoolSpecs, updatedDb.MaterialBoolSpecs);
            ReplaceListInPlace(CurrentDataBase.Animations, updatedDb.Animations);
            ReplaceListInPlace(CurrentDataBase.Meshes, updatedDb.Meshes);
            ReplaceListInPlace(CurrentDataBase.FaceFXAssets, updatedDb.FaceFXAssets);
            ReplaceListInPlace(CurrentDataBase.Particles, updatedDb.Particles);
            ReplaceListInPlace(CurrentDataBase.Textures, updatedDb.Textures);
            ReplaceListInPlace(CurrentDataBase.GUIElements, updatedDb.GUIElements);
            ReplaceListInPlace(CurrentDataBase.Conversations, updatedDb.Conversations);
            ReplaceListInPlace(CurrentDataBase.Lines, updatedDb.Lines);
            ReplaceListInPlace(CurrentDataBase.SequenceEvents, updatedDb.SequenceEvents);
            ReplaceListInPlace(CurrentDataBase.TlkStrings, updatedDb.TlkStrings);
            ReplaceListInPlace(CurrentDataBase.Actors, updatedDb.Actors);
            ReplaceListInPlace(CurrentDataBase.Tags, updatedDb.Tags);
            ReplaceListInPlace(CurrentDataBase.GestureTracks, updatedDb.GestureTracks);
            ReplaceListInPlace(CurrentDataBase.PropActions, updatedDb.PropActions);
            ReplaceListInPlace(CurrentDataBase.MorphFaces, updatedDb.MorphFaces);
            ReplaceListInPlace(CurrentDataBase.BioPlanetMaterials, updatedDb.BioPlanetMaterials);

            CurrentDataBase.PlotUsages ??= new PlotUsageDB();
            if (updatedDb.PlotUsages != null)
            {
                ReplaceListInPlace(CurrentDataBase.PlotUsages.Bools, updatedDb.PlotUsages.Bools);
                ReplaceListInPlace(CurrentDataBase.PlotUsages.Ints, updatedDb.PlotUsages.Ints);
                ReplaceListInPlace(CurrentDataBase.PlotUsages.Floats, updatedDb.PlotUsages.Floats);
                ReplaceListInPlace(CurrentDataBase.PlotUsages.Transitions, updatedDb.PlotUsages.Transitions);
                ReplaceListInPlace(CurrentDataBase.PlotUsages.Conditionals, updatedDb.PlotUsages.Conditionals);
            }
            CurrentDataBase.PlotUsages.LoadPlotPaths(CurrentGame);

            InvalidateLineSearchIndex();
            _lineUsageDisplayCache = new();
            _convoFileInfoCache.Clear();
            RebuildConversationLookup();
            StartBuildFilePathIndexAsync(CurrentGame);
            _materialFiltersDirty = false;
            _textureFiltersDirty = false;
            _morphFacesDirty = false;
            RebuildMorphFaceAssets();
            AssetFilters.MaterialFilter.LoadFromDatabase(CurrentDataBase);
            RefreshMaterialUsageDropdownFilters();
            RefreshMaterialTextureDropdownFilters();
            RefreshTextureDropdownFilters();
            StartLoadTlkDataAsync(CurrentGame, Localization);
            RefreshFavoritePlotCollections(CurrentGame);

            CollectionViewSource.GetDefaultView(CurrentDataBase.ClassRecords)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.Materials)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.Meshes)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.Textures)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.Animations)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.Particles)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.GUIElements)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.Lines)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.SequenceEvents)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Bools)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Ints)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Floats)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Transitions)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Conditionals)?.Refresh();

            Filter();
            CurrentOverallOperationText = GetDatabaseSummaryText();

            if (!IsGettingTLKs)
            {
                GetConvoLinesBackground();
            }
        }

        private void ApplyUpdatedPlotData(AssetDB updatedDb)
        {
            if (updatedDb?.PlotUsages == null || CurrentDataBase == null)
            {
                return;
            }

            PlotRecord previouslySelected = GetSelectedPlotRecord();
            PlotRecordType? selectedType = previouslySelected?.ElementType;
            int? selectedId = previouslySelected?.ElementID;

            AppendNewFileEntries(updatedDb);

            CurrentDataBase.PlotUsages ??= new PlotUsageDB();
            ReplaceListInPlace(CurrentDataBase.PlotUsages.Bools, updatedDb.PlotUsages.Bools);
            ReplaceListInPlace(CurrentDataBase.PlotUsages.Ints, updatedDb.PlotUsages.Ints);
            ReplaceListInPlace(CurrentDataBase.PlotUsages.Floats, updatedDb.PlotUsages.Floats);
            ReplaceListInPlace(CurrentDataBase.PlotUsages.Transitions, updatedDb.PlotUsages.Transitions);
            ReplaceListInPlace(CurrentDataBase.PlotUsages.Conditionals, updatedDb.PlotUsages.Conditionals);
            CurrentDataBase.PlotUsages.LoadPlotPaths(CurrentGame);

            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Bools)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Ints)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Floats)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Transitions)?.Refresh();
            CollectionViewSource.GetDefaultView(CurrentDataBase.PlotUsages.Conditionals)?.Refresh();
            RefreshFavoritePlotCollections(CurrentGame);

            if (currentView == 9)
            {
                Filter();
                ListBoxScroll activeListBox = GetSelectedPlotListBox();
                List<PlotRecord> activeSource = GetSelectedPlotSource();
                if (activeListBox != null && activeSource != null && selectedType.HasValue && selectedId.HasValue)
                {
                    PlotRecord reselected = activeSource.FirstOrDefault(r => r.ElementType == selectedType.Value && r.ElementID == selectedId.Value);
                    activeListBox.SelectedItem = reselected;
                    SelectedPlotUsages.Clear();
                    if (reselected != null)
                    {
                        SelectedPlotUsages.AddRange(reselected.Usages);
                    }
                    RefreshUsageView(lstbx_PlotUsages);
                }
            }
        }

        private static readonly MEGame[] DatabaseGenerationGames =
        {
            MEGame.ME1,
            MEGame.ME2,
            MEGame.ME3,
            MEGame.LE1,
            MEGame.LE2,
            MEGame.LE3
        };

        private static string GetSwitchGameParameter(MEGame game) => game.ToString();

        private void RefreshAllGamesScanProgress()
        {
            AllGamesScanProgress.ReplaceAll(DatabaseGenerationGames.Select(game =>
            {
                string status = _allGamesProgressStatus.TryGetValue(game, out var value) ? value : "Pending";
                return $"{game}: {status}";
            }));
        }

        private void SetAllGamesScanStatus(MEGame game, string status)
        {
            _allGamesProgressStatus[game] = status;
            RefreshAllGamesScanProgress();
        }

        private void InitializeAllGamesScanProgress()
        {
            _allGamesProgressStatus.Clear();
            foreach (var game in DatabaseGenerationGames)
            {
                _allGamesProgressStatus[game] = "Pending";
            }

            RefreshAllGamesScanProgress();
        }

        private void ClearAllGamesScanProgress()
        {
            _allGamesProgressStatus.Clear();
            AllGamesScanProgress.ClearEx();
        }

        private ListBoxScroll GetSelectedPlotListBox()
        {
            if (currentView == 9)
            {
                return tabCtrl_plotUsage.SelectedIndex switch
                {
                    0 => lstbx_PlotBool,
                    1 => lstbx_PlotInt,
                    2 => lstbx_PlotFloat,
                    3 => lstbx_PlotTrans,
                    4 => lstbx_PlotCond,
                    5 => tabCtrl_plotFavorites?.SelectedIndex switch
                    {
                        0 => lstbx_FavPlotBool,
                        1 => lstbx_FavPlotInt,
                        2 => lstbx_FavPlotFloat,
                        3 => lstbx_FavPlotTrans,
                        4 => lstbx_FavPlotCond,
                        _ => lstbx_FavPlotBool
                    },
                    _ => null
                };
            }

            return null;
        }

        private PlotRecord GetSelectedPlotRecord()
        {
            var lstbx = GetSelectedPlotListBox();
            if (lstbx is { SelectedIndex: > -1 })
            {
                return (PlotRecord)lstbx.SelectedItem;
            }
            return null;
        }

        private List<PlotRecord> GetSelectedPlotSource()
        {
            if (currentView == 9 && CurrentDataBase.PlotUsages != null)
            {
                return tabCtrl_plotUsage.SelectedIndex switch
                {
                    0 => CurrentDataBase.PlotUsages.Bools,
                    1 => CurrentDataBase.PlotUsages.Ints,
                    2 => CurrentDataBase.PlotUsages.Floats,
                    3 => CurrentDataBase.PlotUsages.Transitions,
                    4 => CurrentDataBase.PlotUsages.Conditionals,
                    5 => tabCtrl_plotFavorites?.SelectedIndex switch
                    {
                        0 => FavoritePlotBools,
                        1 => FavoritePlotInts,
                        2 => FavoritePlotFloats,
                        3 => FavoritePlotTransitions,
                        4 => FavoritePlotConditionals,
                        _ => FavoritePlotBools
                    },
                    _ => null
                };
            }

            return null;
        }

        private List<PlotRecord> GetFavoritePlotListForElementType(PlotElementType elementType) => elementType switch
        {
            PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState => FavoritePlotBools,
            PlotElementType.Integer => FavoritePlotInts,
            PlotElementType.Float => FavoritePlotFloats,
            PlotElementType.Transition or PlotElementType.Consequence => FavoritePlotTransitions,
            PlotElementType.Conditional => FavoritePlotConditionals,
            _ => null
        };

        private void ClearFavoritePlotCollections()
        {
            FavoritePlotBools.Clear();
            FavoritePlotInts.Clear();
            FavoritePlotFloats.Clear();
            FavoritePlotTransitions.Clear();
            FavoritePlotConditionals.Clear();
            CollectionViewSource.GetDefaultView(FavoritePlotBools)?.Refresh();
            CollectionViewSource.GetDefaultView(FavoritePlotInts)?.Refresh();
            CollectionViewSource.GetDefaultView(FavoritePlotFloats)?.Refresh();
            CollectionViewSource.GetDefaultView(FavoritePlotTransitions)?.Refresh();
            CollectionViewSource.GetDefaultView(FavoritePlotConditionals)?.Refresh();
        }

        private void RefreshPlotCategoryNames(MEGame game, string preferredSelection = null)
        {
            string targetSelection = preferredSelection ?? _selectedPlotCategory ?? BuiltInFavoritesCategoryDisplay;
            var names = new List<string> { BuiltInFavoritesCategoryDisplay };
            if (game is not (MEGame.Unknown or MEGame.UDK))
            {
                names.AddRange(PlotDatabases.GetPlotCategoryNames(game));
            }

            PlotCategoryNames.ReplaceAll(names);

            string resolvedSelection = names.FirstOrDefault(n => string.Equals(n, targetSelection, StringComparison.OrdinalIgnoreCase))
                ?? BuiltInFavoritesCategoryDisplay;
            if (!string.Equals(_selectedPlotCategory, resolvedSelection, StringComparison.Ordinal))
            {
                _selectedPlotCategory = resolvedSelection;
                OnPropertyChanged(nameof(SelectedPlotCategory));
            }
            CommandManager.InvalidateRequerySuggested();
        }

        private void RefreshFavoritePlotCollections(MEGame game, bool refreshCategoryNames = true)
        {
            if (refreshCategoryNames)
            {
                RefreshPlotCategoryNames(game);
            }

            if (game == MEGame.Unknown || CurrentDataBase?.PlotUsages == null)
            {
                ClearFavoritePlotCollections();
                return;
            }

            string customCategory = IsCustomPlotCategorySelected ? SelectedPlotCategory : null;
            RebuildFavoritePlotList(FavoritePlotBools, CurrentDataBase.PlotUsages.Bools, PlotRecordType.Bool, game, customCategory);
            RebuildFavoritePlotList(FavoritePlotInts, CurrentDataBase.PlotUsages.Ints, PlotRecordType.Int, game, customCategory);
            RebuildFavoritePlotList(FavoritePlotFloats, CurrentDataBase.PlotUsages.Floats, PlotRecordType.Float, game, customCategory);
            RebuildFavoritePlotList(FavoritePlotTransitions, CurrentDataBase.PlotUsages.Transitions, PlotRecordType.Transition, game, customCategory);
            RebuildFavoritePlotList(FavoritePlotConditionals, CurrentDataBase.PlotUsages.Conditionals, PlotRecordType.Conditional, game, customCategory);
        }

        private static void RebuildFavoritePlotList(
            List<PlotRecord> target,
            List<PlotRecord> sourceRecords,
            PlotRecordType recordType,
            MEGame game,
            string customCategoryName = null)
        {
            PlotElementType elementType = recordType.ToPlotElementType();
            var favoriteIds = new HashSet<int>(PlotDatabases.GetFavoritePlotIDs(elementType, game));
            HashSet<int> memberIds = string.IsNullOrEmpty(customCategoryName)
                ? favoriteIds
                : new HashSet<int>(PlotDatabases.GetPlotCategoryIDs(customCategoryName, elementType, game));
            var byId = new Dictionary<int, PlotRecord>();

            if (sourceRecords != null)
            {
                foreach (PlotRecord rec in sourceRecords)
                {
                    rec.IsFavorite = favoriteIds.Contains(rec.ElementID);
                    if (memberIds.Contains(rec.ElementID))
                    {
                        byId[rec.ElementID] = rec;
                    }
                }
            }

            foreach (int memberId in memberIds)
            {
                if (!byId.ContainsKey(memberId))
                {
                    var synthetic = new PlotRecord(recordType, memberId);
                    synthetic.LoadPath(game);
                    byId[memberId] = synthetic;
                }
            }

            target.Clear();
            target.AddRange(byId.Values.OrderBy(r => r.ElementID));
            CollectionViewSource.GetDefaultView(target)?.Refresh();
        }

        private void OnUserPlotFavoriteChanged(MEGame changedGame, PlotElementType elementType, int plotId, bool isFavorite)
        {
            if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            if (CurrentGame.ToLEVersion() != changedGame.ToLEVersion())
            {
                return;
            }

            void Refresh()
            {
                if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null)
                {
                    return;
                }

                (List<PlotRecord> primaryList, List<PlotRecord> favoriteList, PlotRecordType recordType) = elementType switch
                {
                    PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState => (CurrentDataBase.PlotUsages.Bools, FavoritePlotBools, PlotRecordType.Bool),
                    PlotElementType.Integer => (CurrentDataBase.PlotUsages.Ints, FavoritePlotInts, PlotRecordType.Int),
                    PlotElementType.Float => (CurrentDataBase.PlotUsages.Floats, FavoritePlotFloats, PlotRecordType.Float),
                    PlotElementType.Transition or PlotElementType.Consequence => (CurrentDataBase.PlotUsages.Transitions, FavoritePlotTransitions, PlotRecordType.Transition),
                    PlotElementType.Conditional => (CurrentDataBase.PlotUsages.Conditionals, FavoritePlotConditionals, PlotRecordType.Conditional),
                    _ => (null, null, PlotRecordType.Bool)
                };

                if (primaryList == null || favoriteList == null)
                {
                    return;
                }

                PlotRecord matchingPrimary = primaryList.FirstOrDefault(r => r.ElementID == plotId);
                if (matchingPrimary != null)
                {
                    matchingPrimary.IsFavorite = isFavorite;
                }

                string customCategory = IsCustomPlotCategorySelected ? SelectedPlotCategory : null;
                RebuildFavoritePlotList(favoriteList, primaryList, recordType, CurrentGame, customCategory);

                if (currentView == 9 && tabCtrl_plotUsage?.SelectedIndex == 5)
                {
                    Filter();
                    PlotRecord selected = GetSelectedPlotRecord();
                    SelectedPlotUsages.Clear();
                    if (selected != null)
                    {
                        SelectedPlotUsages.AddRange(selected.Usages);
                    }
                    RefreshUsageView(lstbx_PlotUsages);
                    SyncSelectedPlotSemanticLabel();
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke(Refresh);
            }
        }

        private void TogglePlotFavorite_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (CurrentGame == MEGame.Unknown)
            {
                return;
            }

            if ((sender as FrameworkElement)?.DataContext is PlotRecord record)
            {
                PlotDatabases.TogglePlotFavorite(record.ElementID, record.ElementType.ToPlotElementType(), CurrentGame, AppDirectories.AppDataFolder);
            }
        }

        private void ToggleSelectedPlotFavorite()
        {
            PlotRecord selected = GetSelectedPlotRecord();
            if (selected == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            PlotDatabases.TogglePlotFavorite(selected.ElementID, selected.ElementType.ToPlotElementType(), CurrentGame, AppDirectories.AppDataFolder);
        }

        private PlotRecordType GetActivePlotRecordType()
        {
            if (tabCtrl_plotUsage == null)
            {
                return PlotRecordType.Bool;
            }

            int idx = tabCtrl_plotUsage.SelectedIndex;
            if (idx == 5)
            {
                idx = tabCtrl_plotFavorites?.SelectedIndex ?? 0;
            }

            return idx switch
            {
                0 => PlotRecordType.Bool,
                1 => PlotRecordType.Int,
                2 => PlotRecordType.Float,
                3 => PlotRecordType.Transition,
                4 => PlotRecordType.Conditional,
                _ => PlotRecordType.Bool
            };
        }

        private bool CanAddPlotElement() => CurrentGame is not (MEGame.Unknown or MEGame.UDK) && !IsBusy;

        private bool CanRemoveSelectedCustomPlotElement()
        {
            PlotRecord selected = GetSelectedPlotRecord();
            return selected != null
                && CurrentGame is not (MEGame.Unknown or MEGame.UDK)
                && (selected.Usages == null || selected.Usages.Count == 0)
                && PlotDatabases.IsUserCustomPlotElement(selected.ElementID, selected.ElementType.ToPlotElementType(), CurrentGame);
        }

        private void AddPlotElementInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (CanAddPlotElement())
                {
                    AddPlotElementFromInputs();
                }
                e.Handled = true;
            }
        }

        private const int MaxBatchAddPlotRangeSize = 10000;
        private const int ConfirmBatchAddPlotRangeThreshold = 1000;

        internal static bool TryParsePlotIdRange(string startInput, string endInput, out int startId, out int endId, out string errorMessage)
        {
            startId = 0;
            endId = 0;
            errorMessage = null;

            string rawStart = startInput?.Trim() ?? string.Empty;
            string rawEnd = endInput?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(rawStart))
            {
                errorMessage = "Enter a valid non-negative numeric plot ID (or range such as 350-360).";
                return false;
            }

            // Support inline range syntax in the first box: "350-360", "350..360", or "350 to 360"
            string[] inlineParts = null;
            if (rawStart.Contains("..", StringComparison.Ordinal))
            {
                inlineParts = rawStart.Split([".."], StringSplitOptions.None);
            }
            else if (rawStart.Contains('-'))
            {
                // Avoid misinterpreting a leading negative sign (e.g. "-5") as a range separator
                int dashIdx = rawStart.IndexOf('-', 1);
                if (dashIdx > 0)
                {
                    inlineParts = [rawStart[..dashIdx], rawStart[(dashIdx + 1)..]];
                }
            }
            else
            {
                int toIdx = rawStart.IndexOf(" to ", StringComparison.OrdinalIgnoreCase);
                if (toIdx > 0)
                {
                    inlineParts = [rawStart[..toIdx], rawStart[(toIdx + 4)..]];
                }
            }

            if (inlineParts != null)
            {
                if (!string.IsNullOrEmpty(rawEnd))
                {
                    errorMessage = "Specify a range either in the first box (e.g. 350-360) OR using the To box, not both.";
                    return false;
                }

                if (inlineParts.Length != 2
                    || !int.TryParse(inlineParts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out startId)
                    || !int.TryParse(inlineParts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out endId)
                    || startId < 0
                    || endId < 0)
                {
                    errorMessage = "Enter valid non-negative numeric start and end plot IDs (e.g. 350-360).";
                    return false;
                }
            }
            else
            {
                if (!int.TryParse(rawStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out startId) || startId < 0)
                {
                    errorMessage = "Enter a valid non-negative numeric plot ID.";
                    return false;
                }

                if (string.IsNullOrEmpty(rawEnd))
                {
                    endId = startId;
                }
                else if (!int.TryParse(rawEnd, NumberStyles.Integer, CultureInfo.InvariantCulture, out endId) || endId < 0)
                {
                    errorMessage = "Enter a valid non-negative numeric end plot ID.";
                    return false;
                }
            }

            if (endId < startId)
            {
                errorMessage = $"End ID ({endId}) must be greater than or equal to Start ID ({startId}).";
                return false;
            }

            long count = (long)endId - startId + 1;
            if (count > MaxBatchAddPlotRangeSize)
            {
                errorMessage = $"Range is too large ({count:N0} items). Maximum allowed at once is {MaxBatchAddPlotRangeSize:N0}.";
                return false;
            }

            return true;
        }

        internal static string FormatLabelForPlotId(string labelInput, int plotId, bool isRange)
        {
            string trimmed = labelInput?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return null;
            }

            if (!isRange)
            {
                return trimmed;
            }

            string idText = plotId.ToString(CultureInfo.InvariantCulture);
            return trimmed.Contains("{id}", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Replace("{id}", idText, StringComparison.OrdinalIgnoreCase)
                : $"{trimmed} {idText}";
        }

        private void AddPlotElementFromInputs()
        {
            if (!CanAddPlotElement() || CurrentDataBase?.PlotUsages == null || AddPlotElementIdTextBox == null)
            {
                return;
            }

            if (!TryParsePlotIdRange(AddPlotElementIdTextBox.Text, AddPlotElementEndIdTextBox?.Text, out int startId, out int endId, out string parseError))
            {
                MessageBox.Show(this, parseError, "Invalid Plot ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                AddPlotElementIdTextBox.Focus();
                AddPlotElementIdTextBox.SelectAll();
                return;
            }

            PlotRecordType targetType = GetActivePlotRecordType();
            PlotElementType elementType = targetType.ToPlotElementType();
            int count = endId - startId + 1;
            bool isRange = count > 1;

            if (count > ConfirmBatchAddPlotRangeThreshold
                && MessageBox.Show(
                    this,
                    $"Add {count:N0} {targetType} plot elements ({startId} through {endId})?",
                    "Add Plot Range",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            string labelInput = AddPlotElementLabelTextBox?.Text?.Trim();
            bool addingOnFavoritesTab = tabCtrl_plotUsage?.SelectedIndex == 5;
            var ids = new List<int>(count);
            for (int id = startId; id <= endId; id++)
            {
                ids.Add(id);
            }

            var existingIds = new HashSet<int>(CurrentDataBase.PlotUsages.GetListForType(targetType).Select(r => r.ElementID));
            int existingInRange = ids.Count(id => existingIds.Contains(id));

            PlotDatabases.AddUserCustomPlotElements(ids, elementType, CurrentGame, AppDirectories.AppDataFolder);

            if (!string.IsNullOrEmpty(labelInput))
            {
                foreach (int id in ids)
                {
                    string formattedLabel = FormatLabelForPlotId(labelInput, id, isRange);
                    PlotDatabases.SetUserPlotLabel(id, elementType, CurrentGame, formattedLabel, AppDirectories.AppDataFolder);
                }
            }

            if (addingOnFavoritesTab)
            {
                if (IsCustomPlotCategorySelected)
                {
                    PlotDatabases.SetPlotsInCategory(SelectedPlotCategory, ids, elementType, CurrentGame, true, AppDirectories.AppDataFolder);
                }
                else
                {
                    PlotDatabases.SetPlotFavorites(ids, elementType, CurrentGame, true, AppDirectories.AppDataFolder);
                }
            }

            CurrentDataBase.PlotUsages.EnsurePlotRecords(targetType, ids, CurrentGame);
            List<PlotRecord> primaryList = CurrentDataBase.PlotUsages.GetListForType(targetType);
            CollectionViewSource.GetDefaultView(primaryList)?.Refresh();
            RefreshFavoritePlotCollections(CurrentGame, refreshCategoryNames: false);

            PlotRecord firstRecord = primaryList.FirstOrDefault(r => r.ElementID == startId);
            if (!string.IsNullOrWhiteSpace(FilterText) && firstRecord != null && !AssetFilters.PlotElementFilter.Filter(firstRecord))
            {
                FilterText = string.Empty;
            }

            Filter();

            ListBoxScroll activeListBox = GetSelectedPlotListBox();
            List<PlotRecord> activeSource = GetSelectedPlotSource();
            PlotRecord toSelect = activeSource?.FirstOrDefault(r => r.ElementID == startId) ?? firstRecord;
            if (activeListBox != null && toSelect != null)
            {
                activeListBox.SelectedItem = toSelect;
                activeListBox.ScrollIntoView(toSelect);
            }

            SelectedPlotUsages.Clear();
            if (toSelect?.Usages != null)
            {
                SelectedPlotUsages.AddRange(toSelect.Usages);
            }
            RefreshUsageView(lstbx_PlotUsages);
            SyncSelectedPlotSemanticLabel();

            AddPlotElementIdTextBox.Text = string.Empty;
            if (AddPlotElementEndIdTextBox != null)
            {
                AddPlotElementEndIdTextBox.Text = string.Empty;
            }
            if (AddPlotElementLabelTextBox != null)
            {
                AddPlotElementLabelTextBox.Text = string.Empty;
            }
            AddPlotElementIdTextBox.Focus();

            if (!isRange)
            {
                string verb = existingInRange > 0 ? "Selected existing" : "Added";
                CurrentOverallOperationText = $"{verb} {targetType} {startId}{(string.IsNullOrEmpty(firstRecord?.Path) ? string.Empty : $" - {firstRecord.Path}")}";
            }
            else
            {
                int newlyAdded = count - existingInRange;
                CurrentOverallOperationText = existingInRange > 0
                    ? $"Added {newlyAdded:N0} new {targetType} elements ({existingInRange:N0} already existed) in range {startId}-{endId}"
                    : $"Added {count:N0} {targetType} elements ({startId}-{endId})";
            }
        }

        private void RemoveSelectedCustomPlotElement()
        {
            PlotRecord selected = GetSelectedPlotRecord();
            if (selected == null || !CanRemoveSelectedCustomPlotElement())
            {
                return;
            }

            PlotRecordType recordType = selected.ElementType;
            int plotId = selected.ElementID;
            PlotElementType elementType = recordType.ToPlotElementType();

            PlotDatabases.RemoveUserCustomPlotElement(plotId, elementType, CurrentGame, AppDirectories.AppDataFolder);
            PlotDatabases.SetPlotFavorite(plotId, elementType, CurrentGame, false, AppDirectories.AppDataFolder);

            List<PlotRecord> primaryList = CurrentDataBase.PlotUsages.GetListForType(recordType);
            primaryList.RemoveAll(r => r.ElementID == plotId && (r.Usages == null || r.Usages.Count == 0));
            CollectionViewSource.GetDefaultView(primaryList)?.Refresh();
            RefreshFavoritePlotCollections(CurrentGame);

            if (currentView == 9)
            {
                Filter();
                PlotRecord next = GetSelectedPlotRecord();
                SelectedPlotUsages.Clear();
                if (next?.Usages != null)
                {
                    SelectedPlotUsages.AddRange(next.Usages);
                }
                RefreshUsageView(lstbx_PlotUsages);
                SyncSelectedPlotSemanticLabel();
            }

            CurrentOverallOperationText = $"Removed custom {recordType} {plotId}";
        }

        private void CreateNewPlotCategory()
        {
            if (!CanAddPlotElement())
            {
                return;
            }

            string entered = PromptDialog.Prompt(
                this,
                $"Enter a name for the new {CurrentGame} plot category:",
                "New Plot Category",
                string.Empty,
                selectText: true);
            string trimmed = entered?.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return;
            }

            if (!PlotDatabases.CreatePlotCategory(trimmed, CurrentGame, AppDirectories.AppDataFolder))
            {
                MessageBox.Show(this, $"Could not create category \"{trimmed}\". It may already exist or use a reserved name.", "New Plot Category", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RefreshPlotCategoryNames(CurrentGame, trimmed);
            SelectedPlotCategory = trimmed;
            CurrentOverallOperationText = $"Created plot category \"{trimmed}\"";
        }

        private void RenameSelectedPlotCategory()
        {
            if (!CanAddPlotElement() || !IsCustomPlotCategorySelected)
            {
                return;
            }

            string oldName = SelectedPlotCategory;
            string entered = PromptDialog.Prompt(
                this,
                $"Enter a new name for plot category \"{oldName}\":",
                "Rename Plot Category",
                oldName,
                selectText: true);
            string trimmed = entered?.Trim();
            if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, oldName, StringComparison.Ordinal))
            {
                return;
            }

            if (!PlotDatabases.RenamePlotCategory(oldName, trimmed, CurrentGame, AppDirectories.AppDataFolder))
            {
                MessageBox.Show(this, $"Could not rename category to \"{trimmed}\". That name may already exist or be reserved.", "Rename Plot Category", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RefreshPlotCategoryNames(CurrentGame, trimmed);
            SelectedPlotCategory = trimmed;
            CurrentOverallOperationText = $"Renamed plot category \"{oldName}\" to \"{trimmed}\"";
        }

        private void DeleteSelectedPlotCategory()
        {
            if (!CanAddPlotElement() || !IsCustomPlotCategorySelected)
            {
                return;
            }

            string categoryName = SelectedPlotCategory;
            if (MessageBox.Show(
                    this,
                    $"Delete plot category \"{categoryName}\"?\n(Plot elements and their semantic labels will not be deleted.)",
                    "Delete Plot Category",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return;
            }

            if (PlotDatabases.DeletePlotCategory(categoryName, CurrentGame, AppDirectories.AppDataFolder))
            {
                RefreshPlotCategoryNames(CurrentGame, BuiltInFavoritesCategoryDisplay);
                SelectedPlotCategory = BuiltInFavoritesCategoryDisplay;
                CurrentOverallOperationText = $"Deleted plot category \"{categoryName}\"";
            }
        }

        private void OnUserPlotCategoriesChanged(MEGame changedGame)
        {
            if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            if (CurrentGame.ToLEVersion() != changedGame.ToLEVersion())
            {
                return;
            }

            void Refresh()
            {
                if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null)
                {
                    return;
                }

                RefreshFavoritePlotCollections(CurrentGame, refreshCategoryNames: true);
                if (currentView == 9 && tabCtrl_plotUsage?.SelectedIndex == 5)
                {
                    Filter();
                    PlotRecord selected = GetSelectedPlotRecord();
                    SelectedPlotUsages.Clear();
                    if (selected != null)
                    {
                        SelectedPlotUsages.AddRange(selected.Usages);
                    }
                    RefreshUsageView(lstbx_PlotUsages);
                    SyncSelectedPlotSemanticLabel();
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke(Refresh);
            }
        }

        private void PlotElementContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            UsageToolsContextMenu_Opened(sender, e);

            if (sender is not ContextMenu menu)
            {
                return;
            }

            MenuItem categoriesMenu = menu.Items.OfType<MenuItem>()
                .FirstOrDefault(m => string.Equals(m.Tag as string, "PlotCategoriesMenu", StringComparison.Ordinal));
            if (categoriesMenu == null)
            {
                return;
            }

            PopulatePlotCategoriesSubmenu(categoriesMenu.Items, GetSelectedPlotRecord(), includeFavoritesToggle: false);
        }

        private void PlotCategoriesButton_Click(object sender, RoutedEventArgs e)
        {
            PlotRecord record = GetSelectedPlotRecord();
            if (record == null || CurrentGame is MEGame.Unknown or MEGame.UDK || sender is not Button btn)
            {
                return;
            }

            var menu = new ContextMenu();
            PopulatePlotCategoriesSubmenu(menu.Items, record, includeFavoritesToggle: true);
            menu.PlacementTarget = btn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            menu.IsOpen = true;
        }

        private void PopulatePlotCategoriesSubmenu(ItemCollection targetItems, PlotRecord record, bool includeFavoritesToggle)
        {
            targetItems.Clear();
            if (record == null || CurrentGame is MEGame.Unknown or MEGame.UDK)
            {
                return;
            }

            PlotElementType elementType = record.ElementType.ToPlotElementType();
            int plotId = record.ElementID;

            if (includeFavoritesToggle)
            {
                var favItem = new MenuItem
                {
                    Header = BuiltInFavoritesCategoryDisplay,
                    IsCheckable = true,
                    IsChecked = PlotDatabases.IsPlotFavorite(plotId, elementType, CurrentGame)
                };
                favItem.Click += (_, _) =>
                    PlotDatabases.TogglePlotFavorite(plotId, elementType, CurrentGame, AppDirectories.AppDataFolder);
                targetItems.Add(favItem);
            }

            IReadOnlyList<string> categoryNames = PlotDatabases.GetPlotCategoryNames(CurrentGame);
            if (includeFavoritesToggle && categoryNames.Count > 0)
            {
                targetItems.Add(new Separator());
            }

            foreach (string categoryName in categoryNames)
            {
                string capturedCategory = categoryName;
                var catItem = new MenuItem
                {
                    Header = capturedCategory,
                    IsCheckable = true,
                    IsChecked = PlotDatabases.IsPlotInCategory(capturedCategory, plotId, elementType, CurrentGame)
                };
                catItem.Click += (_, _) =>
                    PlotDatabases.TogglePlotInCategory(capturedCategory, plotId, elementType, CurrentGame, AppDirectories.AppDataFolder);
                targetItems.Add(catItem);
            }

            if (categoryNames.Count > 0 || includeFavoritesToggle)
            {
                targetItems.Add(new Separator());
            }

            var addNewItem = new MenuItem { Header = "+ New Category..." };
            addNewItem.Click += (_, _) =>
            {
                string entered = PromptDialog.Prompt(
                    this,
                    $"Create a new {CurrentGame} category and add {record.ElementType} {plotId} to it:",
                    "New Plot Category",
                    string.Empty,
                    selectText: true);
                string trimmed = entered?.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    return;
                }

                if (!PlotDatabases.CreatePlotCategory(trimmed, CurrentGame, AppDirectories.AppDataFolder)
                    && !PlotDatabases.GetPlotCategoryNames(CurrentGame).Any(c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    MessageBox.Show(this, $"Could not create category \"{trimmed}\".", "New Plot Category", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                PlotDatabases.SetPlotInCategory(trimmed, plotId, elementType, CurrentGame, true, AppDirectories.AppDataFolder);
                CurrentOverallOperationText = $"Added {record.ElementType} {plotId} to category \"{trimmed}\"";
            };
            targetItems.Add(addNewItem);
        }

        private async void ExportPlotsToExcel()
        {
            if (!CanAddPlotElement())
            {
                return;
            }

            CommitPendingPlotSemanticLabelEdit();

            var saveDlg = new SaveFileDialog
            {
                Title = $"Export {CurrentGame} Plot Elements to Excel",
                Filter = "Excel Workbook (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                FileName = $"{CurrentGame}_PlotElements.xlsx"
            };

            if (saveDlg.ShowDialog(this) != true)
            {
                return;
            }

            string outputPath = saveDlg.FileName;
            MEGame game = CurrentGame;
            PlotUsageDB plotUsages = CurrentDataBase?.PlotUsages;

            IsBusy = true;
            BusyHeader = "Exporting Plot Elements";
            BusyText = $"Writing {game} plot elements to Excel...";
            try
            {
                AssetDBPlotExcelExportResult result = await Task.Run(() =>
                    AssetDBPlotExcelExporter.ExportToExcel(outputPath, game, plotUsages));

                CurrentOverallOperationText = $"Exported {result.TotalRows:N0} {game} plot elements to {Path.GetFileName(outputPath)}";
                string categorySummary = result.CustomCategorySheetCount > 0
                    ? $"\nCustom category sheets: {result.CustomCategorySheetCount}"
                    : string.Empty;

                MessageBox.Show(
                    this,
                    $"Exported {result.TotalRows:N0} {game} plot elements to:\n{outputPath}\n\n" +
                    $"Bools: {result.BoolCount:N0}\n" +
                    $"Ints: {result.IntCount:N0}\n" +
                    $"Floats: {result.FloatCount:N0}\n" +
                    $"Transitions: {result.TransitionCount:N0}\n" +
                    $"Conditionals: {result.ConditionalCount:N0}\n" +
                    $"Favorites: {result.FavoriteCount:N0}{categorySummary}",
                    "Export Plot Elements to Excel",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to export plot elements to Excel:\n{ex.Message}", "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void OnUserCustomPlotElementChanged(MEGame changedGame, PlotElementType elementType, int plotId, bool added)
        {
            if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            if (CurrentGame.ToLEVersion() != changedGame.ToLEVersion())
            {
                return;
            }

            void Refresh()
            {
                if (_isClosing || IsBusy || CurrentDataBase?.PlotUsages == null)
                {
                    return;
                }

                PlotRecordType? recordType = elementType switch
                {
                    PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState => PlotRecordType.Bool,
                    PlotElementType.Integer => PlotRecordType.Int,
                    PlotElementType.Float => PlotRecordType.Float,
                    PlotElementType.Transition or PlotElementType.Consequence => PlotRecordType.Transition,
                    PlotElementType.Conditional => PlotRecordType.Conditional,
                    _ => null
                };
                if (!recordType.HasValue)
                {
                    return;
                }

                List<PlotRecord> primaryList = CurrentDataBase.PlotUsages.GetListForType(recordType.Value);
                if (added)
                {
                    CurrentDataBase.PlotUsages.MergeUserCustomPlotElements(CurrentGame);
                    CurrentDataBase.PlotUsages.EnsurePlotRecord(recordType.Value, plotId, CurrentGame, out _);
                }
                else
                {
                    primaryList.RemoveAll(r => r.ElementID == plotId && (r.Usages == null || r.Usages.Count == 0));
                }

                CollectionViewSource.GetDefaultView(primaryList)?.Refresh();
                RefreshFavoritePlotCollections(CurrentGame);

                if (currentView == 9)
                {
                    Filter();
                    SyncSelectedPlotSemanticLabel();
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke(Refresh);
            }
        }

        private void GoToSuperClass(object obj)
        {
            var cr = (ClassRecord)lstbx_Classes.SelectedItem;
            var sClass = cr.SuperClass;
            if (sClass == null)
            {
                MessageBox.Show("SuperClass unknown.");
                return;
            }
            if (FilterText != null)
            {
                FilterText = string.Empty;
                Filter();
            }
            var scidx = CurrentDataBase.ClassRecords.IndexOf(CurrentDataBase.ClassRecords.FirstOrDefault(r => r.Class == sClass));
            if (scidx >= 0)
            {
                lstbx_Classes.SelectedIndex = scidx;
            }
            else
            {
                MessageBox.Show("SuperClass not found.");
            }
        }

        private (string, string, int, int) GetSelectedUsageInfo()
        {
            string usagepkg = null;
            string contentdir = null;
            int usagemount = 0;
            int usageUID = 0;
            if (lstbx_Usages.SelectedIndex >= 0 && currentView == 1)
            {
                var c = (ClassUsage)lstbx_Usages.SelectedItem;
                (usagepkg, contentdir, usagemount) = FileListExtended[c.FileKey];
                usageUID = c.UIndex;
            }
            else if (GetSelectedPanelUsage(currentView) is IAssetUsage usage)
            {
                (usagepkg, contentdir, usagemount) = FileListExtended[usage.FileKey];
                usageUID = usage.UIndex;
            }
            else if (lstbx_Lines.SelectedIndex >= 0 && currentView == 8)
            {
                var lu = (ConvoLine)lstbx_Lines.SelectedItem;
                usagepkg = CurrentConvo.Item2;
                contentdir = CurrentConvo.Item4;
                usageUID = CurrentConvo.Item3;
            }
            else if (lstbx_PlotUsages.SelectedIndex >= 0 && currentView == 9)
            {
                var pu = (PlotUsage)lstbx_PlotUsages.SelectedItem;
                (usagepkg, contentdir, usagemount) = FileListExtended[pu.FileKey];
                usageUID = pu.UIndex;
            }
            else if (lstbx_Files.SelectedIndex >= 0 && currentView == 0)
            {
                (usagepkg, contentdir, usagemount) = (FileDirPair)lstbx_Files.SelectedItem;
            }
            else if (tlkUsagesPanel?.SelectedIndex >= 0 && currentView == 11)
            {
                var tu = (TlkUsage)tlkUsagesPanel.SelectedItem;
                (usagepkg, contentdir, usagemount) = FileListExtended[tu.FileKey];
                usageUID = tu.UIndex;
            }

            return (usagepkg, contentdir, usagemount, usageUID);
        }

        private static string GetToolDisplayName(string tool) => tool switch
        {
            "Meshplorer" => "Meshplorer",
            "PathEd" => "Pathfinding Editor",
            "DlgEd" => "Dialogue Editor",
            "SeqEd" => "Sequence Editor",
            "MatEd" => "Material Editor",
            "SoundExplorer" => "Sound Explorer",
            "CndEd" => "Conditionals Editor",
            _ => "Package Editor"
        };

        private void OpenUsagePkg(object obj)
        {
            var tool = obj as string;
            if (currentView == 0)
            {
                var selectedFiles = lstbx_Files.SelectedItems.OfType<FileDirPair>().Where(IsNotCND).ToList();
                if (selectedFiles.Count > 5 && MessageBox.Show(this,
                        $"Are you sure you want to open {selectedFiles.Count} {GetToolDisplayName(tool)} windows?",
                        "Open multiple files", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }
                foreach (var file in selectedFiles)
                {
                    OpenInToolkit(tool, GetFilePath(file.FileName, file.Directory), realFileName: file.FileName);
                }
                return;
            }

            if (lstbx_Usages.SelectedIndex >= 0 && currentView == 1 && lstbx_Usages.SelectedItem is IAssetUsage classUsage)
            {
                OpenUsageItem(classUsage, tool);
                return;
            }

            if (lstbx_PlotUsages.SelectedIndex >= 0 && currentView == 9 && lstbx_PlotUsages.SelectedItem is PlotUsage plotUsage)
            {
                OpenUsageItem(plotUsage, tool);
                return;
            }

            if (tlkUsagesPanel?.SelectedIndex >= 0 && currentView == 11 && tlkUsagesPanel.SelectedItem is TlkUsage tlkUsage)
            {
                OpenUsageItem(tlkUsage, tool);
                return;
            }

            if (GetSelectedPanelUsage(currentView) is IAssetUsage panelUsage)
            {
                OpenUsageItem(panelUsage, tool);
                return;
            }

            string usagepkg = null;
            int usageUID = 0;
            int strRef = 0;
            string contentdir = null;

            (usagepkg, contentdir, _, usageUID) = GetSelectedUsageInfo();

            if (lstbx_Lines.SelectedIndex >= 0 && currentView == 8)
            {
                var lu = (ConvoLine)lstbx_Lines.SelectedItem;
                strRef = lu.StrRef;
            }

            if (usagepkg == null)
            {
                MessageBox.Show("File not found.");
                return;
            }

            OpenInToolkit(tool, GetFilePath(usagepkg, contentdir), usageUID, strRef, realFileName: usagepkg);
        }

        internal string GetUsageFileName(IAssetUsage usage) =>
            usage is not null ? GetSourceFileName(usage.FileKey) : null;

        internal bool TryGetUsageFileInfo(IAssetUsage usage, out string fileName, out string contentDir)
        {
            if (usage is not null && usage.FileKey >= 0 && usage.FileKey < FileListExtended.Count)
            {
                (fileName, contentDir, _) = FileListExtended[usage.FileKey];
                return !string.IsNullOrWhiteSpace(fileName) && contentDir is not null;
            }

            fileName = null;
            contentDir = null;
            return false;
        }

        internal void OpenUsageItem(IAssetUsage usage, string tool = null)
        {
            if (!TryGetUsageFileInfo(usage, out string usagepkg, out string contentdir))
            {
                MessageBox.Show("File not found.");
                return;
            }

            int usageUID = usage.UIndex;
            int strRef = 0;

            if (usage is PlotUsage pu)
            {
                string resolvedTool = string.IsNullOrEmpty(tool) ? pu.Context.ToTool() : tool;
                if (string.Equals(resolvedTool, "LevelEd", StringComparison.OrdinalIgnoreCase))
                {
                    OpenUsageInLevelEditor(usagepkg, contentdir);
                    return;
                }
                if (string.Equals(resolvedTool, "PlotEd", StringComparison.OrdinalIgnoreCase))
                {
                    OpenInPlotEditor(GetFilePath(usagepkg, contentdir), pu);
                    return;
                }
                if (string.Equals(resolvedTool, "DlgEd", StringComparison.OrdinalIgnoreCase) && pu.ContainerID.HasValue)
                {
                    strRef = pu.ContainerID.Value;
                }
                if (string.Equals(resolvedTool, "CndEd", StringComparison.OrdinalIgnoreCase)
                    && pu.Context == PlotUsageContext.Conditional
                    && pu.ContainerID.HasValue)
                {
                    usageUID = pu.ContainerID.Value;
                }

                OpenInToolkit(resolvedTool, GetFilePath(usagepkg, contentdir), usageUID, strRef, realFileName: usagepkg);
                return;
            }

            if (usage is TlkUsage tu)
            {
                OpenTlkUsage(tu, tool);
                return;
            }

            if (string.Equals(tool, "LevelEd", StringComparison.OrdinalIgnoreCase))
            {
                OpenUsageInLevelEditor(usagepkg, contentdir);
                return;
            }

            OpenInToolkit(tool, GetFilePath(usagepkg, contentdir), usageUID, strRef, realFileName: usagepkg);
        }

        private void OpenTlkUsage(TlkUsage usage, string tool = null)
        {
            if (!TryGetUsageFileInfo(usage, out string fileName, out string contentDir))
            {
                return;
            }

            var filePath = GetFilePath(fileName, contentDir);
            if (filePath == null)
            {
                return;
            }

            int stringId = SelectedTlkString?.StringID ?? 0;

            if (!string.IsNullOrEmpty(tool))
            {
                if (string.Equals(tool, "CoalescedEd", StringComparison.OrdinalIgnoreCase))
                {
                    OpenCoalescedUsage(filePath, usage.InnerFileName, stringId);
                    return;
                }
                if (string.Equals(tool, "LevelEd", StringComparison.OrdinalIgnoreCase))
                {
                    OpenUsageInLevelEditor(fileName, contentDir);
                    return;
                }
                if (string.Equals(tool, "PlotEd", StringComparison.OrdinalIgnoreCase))
                {
                    var plotContext = usage.Context == TlkUsageContext.Quest ? PlotUsageContext.Quest : PlotUsageContext.Codex;
                    OpenInPlotEditor(filePath, new PlotUsage(usage.FileKey, usage.UIndex, usage.IsInMod, plotContext, usage.ContainerID));
                    return;
                }

                OpenInToolkit(tool, filePath, usage.UIndex, stringId, realFileName: fileName);
                return;
            }

            if (!string.IsNullOrWhiteSpace(usage.ReferenceName)
                && usage.ReferenceName.StartsWith("Conversation:", StringComparison.OrdinalIgnoreCase))
            {
                OpenInToolkit("DlgEd", filePath, usage.UIndex, stringId, realFileName: fileName);
                return;
            }

            switch (usage.Context)
            {
                case TlkUsageContext.Codex:
                    OpenInPlotEditor(filePath, new PlotUsage(usage.FileKey, usage.UIndex, usage.IsInMod, PlotUsageContext.Codex, usage.ContainerID));
                    return;
                case TlkUsageContext.Quest:
                    OpenInPlotEditor(filePath, new PlotUsage(usage.FileKey, usage.UIndex, usage.IsInMod, PlotUsageContext.Quest, usage.ContainerID));
                    return;
                case TlkUsageContext.Coalesced:
                    OpenCoalescedUsage(filePath, usage.InnerFileName, stringId);
                    return;
                default:
                    OpenInToolkit("PackageEditor", filePath, usage.UIndex, realFileName: fileName);
                    return;
            }
        }

        private void OpenUsageInLevelEditor(string fileName, string contentDir)
        {
            if (!CurrentGame.IsLEGame())
            {
                return;
            }

            string filePath = GetFilePath(fileName, contentDir);
            if (filePath != null)
            {
                new LevelEditor.LevelEditor([filePath]).Show();
            }
        }

        internal void OpenUsageInWindowsExplorer(IAssetUsage usage)
        {
            if (TryGetUsageFileInfo(usage, out string filename, out string contentDir))
            {
                OpenFileInWindowsExplorer(filename, contentDir);
            }
        }

        internal IReadOnlyList<(string Header, string ToolKey, string IconResourceKey, string ToolTip)> GetOtherToolsForUsage(IAssetUsage usage)
        {
            if (!TryGetUsageFileInfo(usage, out string fileName, out _))
            {
                return Array.Empty<(string, string, string, string)>();
            }

            var items = new List<(string Header, string ToolKey, string IconResourceKey, string ToolTip)>();

            if (fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(("Open in Coalesced Editor", "CoalescedEd", "CoalescedEditorMenuIcon", "Opens this file in Coalesced Editor."));
                return items;
            }

            if (fileName.EndsWith(".cnd", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(("Open in Conditionals Editor", "CndEd", "ConditionalsEditorMenuIcon", "Opens this file in Conditionals Editor."));
                return items;
            }

            items.Add(("Open in Package Editor", "PackageEditor", "PackageEditorMenuIcon", "Opens this usage in Package Editor."));
            if (CurrentGame.IsLEGame())
            {
                items.Add(("Open in Level Editor", "LevelEd", "LevelEditorMenuIcon", "Opens this file in Level Editor."));
            }
            items.Add(("Open in Sequence Editor", "SeqEd", "SequenceEditorMenuIcon", "Opens this usage in Sequence Editor."));
            items.Add(("Open in Meshplorer", "Meshplorer", "MeshplorerMenuIcon", "Opens this usage in Meshplorer."));
            items.Add(("Open in Material Editor", "MatEd", "MaterialEditorMenuIcon", "Opens this usage in Material Editor."));
            items.Add(("Open in Pathfinding Editor", "PathEd", "PathfindingEditorMenuIcon", "Opens this file in Pathfinding Editor."));
            items.Add(("Open in Dialogue Editor", "DlgEd", "DialogueEditorMenuIcon", "Opens this usage in Dialogue Editor."));
            items.Add(("Open in Sound Explorer", "SoundExplorer", "SoundplorerMenuIcon", "Opens this file in Sound Explorer."));

            if (usage is PlotUsage { Context: PlotUsageContext.Transition or PlotUsageContext.Codex or PlotUsageContext.Quest }
                || usage is TlkUsage { Context: TlkUsageContext.Codex or TlkUsageContext.Quest })
            {
                items.Add(("Open in Plot Editor", "PlotEd", "PlotEditorMenuIcon", "Opens this usage in Plot Editor."));
            }

            return items;
        }

        internal ContextMenu CreateOpenUsageInOtherToolsMenu(IAssetUsage usage)
        {
            var menu = new ContextMenu();
            foreach (var (header, toolKey, iconKey, toolTip) in GetOtherToolsForUsage(usage))
            {
                var menuItem = new MenuItem
                {
                    Header = header,
                    Icon = TryFindResource(iconKey),
                    ToolTip = toolTip,
                    Tag = toolKey
                };
                menuItem.Click += (_, _) => OpenUsageItem(usage, toolKey);
                menu.Items.Add(menuItem);
            }
            return menu;
        }

        internal void ShowOpenUsageInOtherToolsMenu(FrameworkElement anchor, IAssetUsage usage)
        {
            var menu = CreateOpenUsageInOtherToolsMenu(usage);
            if (menu.Items.Count == 0)
            {
                return;
            }

            menu.PlacementTarget = anchor;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void UsageListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not ListBoxItem && source != null)
            {
                source = VisualTreeHelper.GetParent(source);
            }

            if (source is ListBoxItem item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private static IAssetUsage SelectUsageListBoxRow(object sender)
        {
            if (sender is not DependencyObject dep)
            {
                return null;
            }

            DependencyObject current = dep;
            while (current is not null && current is not ListBoxItem)
            {
                current = VisualTreeHelper.GetParent(current);
            }

            if (current is ListBoxItem item)
            {
                item.IsSelected = true;
                return item.Content as IAssetUsage;
            }

            return (sender as FrameworkElement)?.DataContext as IAssetUsage;
        }

        private void UsageListBox_OpenUsageInlineButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (SelectUsageListBoxRow(sender) is IAssetUsage usage)
            {
                OpenUsageItem(usage);
            }
        }

        private void UsageListBox_OpenInOtherToolsInlineButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement anchor && SelectUsageListBoxRow(sender) is IAssetUsage usage)
            {
                ShowOpenUsageInOtherToolsMenu(anchor, usage);
            }
        }

        private void UsageListBox_OpenInExplorerInlineButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (SelectUsageListBoxRow(sender) is IAssetUsage usage)
            {
                OpenUsageInWindowsExplorer(usage);
            }
        }

        private static void OpenCoalescedUsage(string filePath, string innerFileName, int stringId)
        {
            var coalescedEditor = Application.Current.Windows.OfType<CoalescedEditorWindow>().FirstOrDefault() ?? new CoalescedEditorWindow();
            if (!coalescedEditor.IsVisible)
            {
                coalescedEditor.Show();
            }

            coalescedEditor.NavigateToReference(filePath, innerFileName, stringId > 0 ? stringId.ToString() : null);
            coalescedEditor.Activate();
        }

        private void OpenInLevelEditor()
        {
            var selectedFiles = lstbx_Files.SelectedItems.OfType<FileDirPair>().Where(IsNotCND).ToList();
            if (selectedFiles.Count > 15 && MessageBox.Show(this,
                    $"Are you sure you want to open {selectedFiles.Count} files in Level Editor at once? This may use a large amount of memory and be non-performant.",
                    "Open multiple files", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }
            var files = selectedFiles.Select(file => GetFilePath(file.FileName, file.Directory)).Where(path => path != null).ToList();
            if (files.Count > 0)
            {
                new LevelEditor.LevelEditor(files).Show();
            }
        }
        private void OpenSourcePkg(object obj)
        {
            var cr = (ClassRecord)lstbx_Classes.SelectedItem;
            var sourcepkg = cr.DefinitionFile;
            var sourceexp = cr.DefinitionUIndex;

            if (sourcepkg < 0)
            {
                MessageBox.Show("Definition file unknown.");
                return;
            }
            (string filename, string dir, _) = FileListExtended[sourcepkg];

            OpenInToolkit("PackageEditor", GetFilePath(filename, dir), sourceexp);
        }

        private string GetFilePath(string filename, string contentdir, bool showMessages = true)
        {
            string rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);

            if (rootPath == null || !Directory.Exists(rootPath))
            {
                if (showMessages)
                {
                    MessageBox.Show($"{CurrentGame} has not been found. Please check your Legendary Explorer settings");
                }
                return null;
            }

            string filePath = ResolveFilePathFast(CurrentGame, rootPath, filename, contentdir, _filePathIndex, CurrentDataBase);
            if (filePath == null)
            {
                if (showMessages)
                {
                    MessageBox.Show($"File {filename} not found in content directory {contentdir}.");
                }
                return null;
            }

            return filePath;
        }

        private static string ResolveFilePathFast(
            MEGame game,
            string rootPath,
            string filename,
            string contentdir,
            Dictionary<int, string> filePathIndex,
            AssetDB db)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(filename) || !Directory.Exists(rootPath))
            {
                return null;
            }

            if (filePathIndex is { Count: > 0 } && db?.FileList is not null && db.ContentDir is not null)
            {
                for (int i = 0; i < db.FileList.Count; i++)
                {
                    FileNameDirKeyPair entry = db.FileList[i];
                    if (entry.DirectoryKey >= 0 && entry.DirectoryKey < db.ContentDir.Count
                        && string.Equals(entry.FileName, filename, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(db.ContentDir[entry.DirectoryKey], contentdir, StringComparison.OrdinalIgnoreCase)
                        && filePathIndex.TryGetValue(i, out string indexedPath)
                        && File.Exists(indexedPath))
                    {
                        return indexedPath;
                    }
                }
            }

            string resolved = PlotReferenceLauncher.ResolveFilePath(game, filename, contentdir, out _, _ => rootPath);
            if (resolved is not null)
            {
                return resolved;
            }

            return FindContentDirectoryFilePath(rootPath, filename, contentdir);
        }

        /// <summary>
        /// Fetches a package from disk or SFAR. When done from disk, a reference is created, so you must dispose of it when done to decrement the reference.
        /// </summary>
        /// <param name="filePath"></param>
        /// <param name="fileIndex"></param>
        /// <returns></returns>
        private IMEPackage fetchPackage(string filePath, int? fileIndex, string realFilename)
        {
            if (Path.GetFileName(filePath) == "Default.sfar" && (fileIndex != null || realFilename != null))
            {
                // Must open sfar
                if (fileIndex != null)
                {
                    // Get name of package in SFAR.
                    (string filename, string contentdir, int mount) = FileListExtended[fileIndex.Value];
                    realFilename = filename;
                }

                DLCPackage dlp = new DLCPackage(filePath);
                var dlpFile = dlp.FindFileEntry(realFilename);
                if (dlpFile != -1)
                {
                    return MEPackageHandler.OpenMEPackageFromStream(dlp.DecompressEntry(dlpFile), realFilename);
                }

                return null; // File not found.
            }
            else
            {
                return MEPackageHandler.OpenMEPackage(filePath);
            }
        }

        private void OpenInToolkit(string tool, string filePath, int uindex = 0, int strRef = 0, int? fileIndex = null, string realFileName = null)
        {
            if (filePath == null)
                return; // Do nothing.

            if (filePath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                OpenCoalescedUsage(filePath, null, strRef);
                return;
            }


            IMEPackage package = null;
            ExportEntry exportEntry = null;
            if (tool != "CndEd") // don't try to OpenMEPackage on a .cnd file
            {
                package = fetchPackage(filePath, fileIndex, realFileName);

                if (package == null)
                {
                    if (fileIndex != null)
                    {
                        var (name, dir, mount) = FileListExtended[fileIndex.Value];
                        filePath = name;
                    }
                    MessageBox.Show($"Could not locate file: {filePath}");
                    return;
                }

                if (package.TryGetUExport(uindex, out var goodExport)) exportEntry = goodExport;
            }

            // The tool gets the package, not filePath, as one from an SFAR has no file of its own.
            // Windows that defer registration until Loaded retain their own queued reference in their constructor.
            try
            {
                switch (tool)
                {
                    case "Meshplorer":
                        var meshPlorer = new Meshplorer.MeshplorerWindow();
                        meshPlorer.Show();
                        meshPlorer.LoadPackage(package, uindex);
                        break;
                    case "PathEd":
                        new PathfindingEditor.PathfindingEditorWindow(package).Show();
                        break;
                    case "DlgEd":
                        var diagEd = new DialogueEditor.DialogueEditorWindow();
                        diagEd.Show();
                        diagEd.LoadPackage(package, uindex);
                        if (uindex != 0 && strRef != 0) diagEd.TrySelectStrRef(strRef);
                        break;
                    case "SeqEd":
                        var seqEd = exportEntry is not null ? new Sequence_Editor.SequenceEditorWPF(exportEntry) : new Sequence_Editor.SequenceEditorWPF(package);
                        seqEd.Show();
                        break;
                    case "MatEd":
                        if (exportEntry is not null && MaterialEditor.MaterialGraphDocument.Supports(exportEntry))
                            MaterialEditor.MaterialEditorWindow.Open(exportEntry);
                        else
                            MaterialEditor.MaterialEditorWindow.Open(package);
                        break;
                    case "SoundExplorer":
                        var soundplorer = new Soundplorer.SoundplorerWPF();
                        soundplorer.Show();
                        soundplorer.LoadPackage(package);
                        break;
                    case "CndEd":
                        var cndEd = new ConditionalsEditor.ConditionalsEditorWindow();
                        cndEd.Show();
                        if (uindex != 0)
                        {
                            cndEd.LoadFile(filePath, uindex);
                        }
                        else
                        {
                            cndEd.LoadFile(filePath);
                        }

                        break;
                    default:
                        var packEditor = new PackageEditor.PackageEditorWindow();
                        packEditor.Show();
                        packEditor.LoadPackage(package, uindex);
                        break;
                }
            }
            finally
            {
                package?.Dispose();
            }
        }

        /// <summary>
        /// Open in Toolkit with some extra logic to go directly to a transition/quest/codex
        /// </summary>
        /// <param name="filePath"></param>
        /// <param name="usage"></param>
        private void OpenInPlotEditor(string filePath, PlotUsage usage)
        {
            if (filePath == null)
                return;
            var plotEditor = new PlotEditor.PlotEditorWindow();
            plotEditor.Show();
            plotEditor.LoadFile(filePath);
            if (usage.ContainerID.HasValue)
            {
                switch (usage.Context)
                {
                    case PlotUsageContext.Transition:
                        plotEditor.GoToStateEvent(usage.ContainerID.Value);
                        break;
                    case PlotUsageContext.Codex:
                        plotEditor.GoToCodex(usage.ContainerID.Value);
                        break;
                    case PlotUsageContext.Quest:
                        plotEditor.GoToQuest(usage.ContainerID.Value);
                        break;
                    case PlotUsageContext.BoolTaskEval:
                    case PlotUsageContext.IntTaskEval:
                    case PlotUsageContext.FloatTaskEval:
                    default:
                        break;
                }
            }
        }

        private void OpenFileInWindowsExplorer(object obj)
        {
            var (filename, contentDir, _, _) = GetSelectedUsageInfo();
            OpenFileInWindowsExplorer(filename, contentDir);
        }

        private void OpenFileInWindowsExplorer(string filename, string contentDir)
        {
            if (filename is null || contentDir is null)
            {
                return;
            }

            string filePath = GetFilePath(filename, contentDir);
            if (File.Exists(filePath))
            {
                DirectoryMemory.RememberExplorerLocation("AssetDatabase.OpenUsageFileLocation", filePath);
                string cmd = "explorer.exe";
                string arg = "/select, " + filePath;
                System.Diagnostics.Process.Start(cmd, arg);
            }
        }

        private void CopyLineUsageFileName_Click(object sender, RoutedEventArgs e)
        {
            if (TryGetLineUsageContext(sender, out var usage, out _)
                && !string.IsNullOrWhiteSpace(usage.FileName))
            {
                CopyTextToClipboard(usage.FileName);
            }
        }

        private void CopyLineUsageLocation_Click(object sender, RoutedEventArgs e)
        {
            if (TryGetLineUsageContext(sender, out var usage, out _)
                && !string.IsNullOrWhiteSpace(usage.Location))
            {
                CopyTextToClipboard(usage.Location);
            }
        }

        private void OpenLineUsageInPackageEditor_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetLineUsageContext(sender, out var usage, out _))
            {
                return;
            }

            OpenInToolkit("PackageEditor", GetFilePath(usage.FileName, usage.Location), realFileName: usage.FileName);
        }

        private void OpenLineUsageInDialogueEditor_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetLineUsageContext(sender, out _, out var line)
                || !TryGetLineConversationTarget(line, out var fileName, out var contentDir, out var uIndex))
            {
                return;
            }

            OpenInToolkit("DlgEd", GetFilePath(fileName, contentDir), uIndex, line.StrRef, realFileName: fileName);
        }

        private void OpenLineUsageInWindowsExplorer_Click(object sender, RoutedEventArgs e)
        {
            if (TryGetLineUsageContext(sender, out var usage, out _))
            {
                OpenFileInWindowsExplorer(usage.FileName, usage.Location);
            }
        }

        private bool TryGetLineUsageContext(object sender, out ConvoLineUsageDisplayItem usage, out ConvoLine line)
        {
            usage = null;
            line = null;

            if (sender is not FrameworkElement element
                || element.Parent is not ContextMenu contextMenu
                || contextMenu.PlacementTarget is not FrameworkElement placementTarget)
            {
                return false;
            }

            usage = placementTarget.Tag as ConvoLineUsageDisplayItem
                ?? placementTarget.DataContext as ConvoLineUsageDisplayItem
                ?? (placementTarget.DataContext as ConvoLineUsageDisplayGroup)?.FirstItem;
            line = FindVisualAncestor<ListViewItem>(placementTarget)?.DataContext as ConvoLine
                ?? lstbx_Lines?.SelectedItem as ConvoLine;
            return usage != null;
        }

        private bool TryGetLineConversationTarget(ConvoLine line, out string fileName, out string contentDir, out int uIndex)
        {
            fileName = null;
            contentDir = null;
            uIndex = 0;

            if (line == null || !TryGetConversation(line.Convo, out var conversation))
            {
                return false;
            }

            int fileKey = conversation.ConvFile.FileKey;
            if (fileKey < 0 || fileKey >= CurrentDataBase.FileList.Count)
            {
                return false;
            }

            (fileName, int directoryKey) = CurrentDataBase.FileList[fileKey];
            if (directoryKey < 0 || directoryKey >= CurrentDataBase.ContentDir.Count)
            {
                return false;
            }

            contentDir = CurrentDataBase.ContentDir[directoryKey];
            uIndex = conversation.ConvFile.UIndex;
            return !string.IsNullOrWhiteSpace(fileName) && !string.IsNullOrWhiteSpace(contentDir) && uIndex > 0;
        }

        private static T FindVisualAncestor<T>(DependencyObject source) where T : DependencyObject
        {
            while (source != null)
            {
                if (source is T target)
                {
                    return target;
                }

                source = VisualTreeHelper.GetParent(source);
            }

            return null;
        }

        private void OpenInPlotDB()
        {
            var record = GetSelectedPlotRecord();
            var plotElement = PlotDatabases.FindPlotElementFromID(record.ElementID, record.ElementType.ToPlotElementType(), CurrentGame);
            var plotDB = new PlotManagerWindow(CurrentGame.ToLEVersion(), plotElement);
            plotDB.Show();
            plotDB.SelectPlotElement(plotElement, CurrentGame.ToLEVersion());
            //plotDB.NoAutoSelection = false;
        }

        private void OpenPEDefinitionInToolset()
        {
            var record = GetSelectedPlotRecord();

            if (record.ElementType is PlotRecordType.Conditional or PlotRecordType.Transition && record.BaseUsage != null)
            {
                (string usagepkg, string contentdir, int usagemount) = FileListExtended[record.BaseUsage.FileKey];
                int usageUID = record.BaseUsage.UIndex;
                if (record.BaseUsage.Context is PlotUsageContext.Conditional)
                {
                    OpenInToolkit("CndEd", GetFilePath(usagepkg, contentdir), record.ElementID);
                }
                else if (record.BaseUsage.Context is PlotUsageContext.Transition)
                {
                    OpenInPlotEditor(GetFilePath(usagepkg, contentdir), record.BaseUsage);
                }
                else if (record.BaseUsage.Context is PlotUsageContext.CndFile)
                {
                    OpenInToolkit("CndEd", GetFilePath(usagepkg, contentdir), usageUID);
                }
            }
        }

        private void TabControl_SelectionChanged(object sender, SelectionChangedEventArgs e) //Fires if Tab moves away
        {
            e.Handled = true;

            if (currentView != previousView)
            {
                FilterText = string.Empty;
                UsageFilterText = string.Empty;
                ShowUsageFilter = currentView is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 9 or 10 or 11 or 12 or 13 or 14 or 15;
                ShowTrackPropFilters = currentView == 14;
                switch (currentView)
                {
                    case 2:
                        EnsureMaterialFiltersLoaded();
                        break;
                    case 4:
                        EnsureTextureFiltersLoaded();
                        break;
                    case 15:
                        EnsureMorphFacesLoaded();
                        break;
                }
                Filter();
                switch (currentView)
                {
                    case 2:
                        if (MaterialTextureTypeFilters.Count <= 1 && CurrentDataBase.Materials.Count > 0)
                        {
                            RefreshMaterialTextureDropdownFilters();
                        }
                        FilterWatermark = "Search (by material name or parent package)";
                        break;
                    case 4:
                        FilterWatermark = "Search (by texture name, package, type, size, or CRC if compiled)";
                        break;
                    case 0:
                        FilterWatermark = "Search (by filename or source directory)";
                        break;
                    case 9:
                        FilterWatermark = "Search (by plot ID, semantic name, or plot path)";
                        SyncSelectedPlotSemanticLabel();
                        break;
                    case 10:
                        FilterWatermark = "Search (by event name, command text, or type)";
                        break;
                    case 11:
                        FilterWatermark = "Search (by TLK string id, parsed value, or source)";
                        break;
                    case 12:
                        UpdateActorFilterWatermark();
                        break;
                    case 13:
                        FilterWatermark = "Search (by track, pose, gesture, or transition name)";
                        break;
                    case 14:
                        FilterWatermark = "Search (by nmProp or nmAction)";
                        break;
                    case 15:
                        FilterWatermark = "Search (by morph, base head, species, feature, or source file)";
                        break;
                    default:
                        FilterWatermark = "Search";
                        break;
                }

                RefreshUsageViews();

                if (previousView == 3)
                {
                    ToggleRenderMesh();
                    btn_MeshRenderToggle.IsChecked = false;
                    btn_MeshRenderToggle.Content = "Toggle Mesh Rendering";
                }

                if (previousView == 4)
                {
                    ToggleRenderTexture();
                    btn_TextRenderToggle.IsChecked = false;
                    btn_TextRenderToggle.Content = "Toggle Texture Rendering";
                }

                if (previousView == 5)
                {
                    TearDownAnimationPreview();
                    btn_AnimPreviewToggle.IsChecked = false;
                    btn_AnimPreviewToggle.Content = "Toggle Animation Preview";
                }

                if (previousView == 6)
                {
                    UnloadVfxPreview();
                    if (btn_VfxPreviewToggle != null) btn_VfxPreviewToggle.IsChecked = false;
                }

                if (previousView == 13)
                {
                    UnloadGesturePreview();
                    btn_GesturePreviewToggle.IsChecked = false;
                    btn_GesturePreviewToggle.Content = "Toggle Gesture Preview";
                }

                if (previousView == 15)
                {
                    UnloadMorphPreview();
                    MorphPreviewStatus = "Select a morph to preview.";
                }

                if (currentView == 15)
                {
                    LoadMorphPreview();
                }

                if (currentView == 0)
                {
                    menu_OpenUsage.Header = "Open File";
                    menu_OpenUsage.Icon = TryFindResource("PackageEditorMenuIcon");
                }

                if (previousView == 0)
                {
                    menu_OpenUsage.Header = "Open Usage";
                    menu_OpenUsage.Icon = TryFindResource("OpenUsageMenuIcon");
                }
                previousView = currentView;
            }
        }

        private void ConfigureMaterialSelectionMode()
        {
            Title = _selectMaterialInstancesOnly ? "Select donor MaterialInstanceConstant" : "Select donor Material";
            FilterWatermark = _selectMaterialInstancesOnly ? "Search donor MaterialInstanceConstants" : "Search donor materials";

            if (MainTabControl != null)
            {
                for (int i = 0; i < MainTabControl.Items.Count; i++)
                {
                    if (MainTabControl.Items[i] is TabItem tab)
                    {
                        tab.Visibility = i == 2 ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
            }

            currentView = 2;
            SelectedMaterialTypeFilter = _selectMaterialInstancesOnly ? MaterialInstanceConstantFilterOption : NormalMaterialFilterOption;
            FilterText = _initialMaterialSearchText ?? string.Empty;
            Filter();

            if (lstbx_Materials?.SelectedItem is null && lstbx_Materials?.Items.Count > 0)
            {
                lstbx_Materials.SelectedIndex = 0;
            }
        }

        private void ConfigureImportMode()
        {
            Title = _importMeshesOnly ? "Mesh Importer — Select skeletal or static meshes" : "Asset Importer — Select assets to import";
            FilterWatermark = _importMeshesOnly ? "Search meshes" : "Search assets";
            var allowedTabs = _importMeshesOnly ? new HashSet<int> { 3 } : new HashSet<int> { 2, 3, 4, 6 };
            if (MainTabControl != null)
            {
                for (int i = 0; i < MainTabControl.Items.Count; i++)
                {
                    if (MainTabControl.Items[i] is TabItem tab)
                    {
                        tab.Visibility = allowedTabs.Contains(i) ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
            }
            currentView = _importMeshesOnly ? 3 : 2;
        }

        private bool CanAddToImportQueue() =>
            _isImportMode && (!_importMeshesOnly || currentView == 3) && (
                (currentView == 2 && lstbx_Materials?.SelectedItem is MaterialRecord) ||
                (currentView == 3 && lstbx_Meshes?.SelectedItem is MeshRecord) ||
                (currentView == 4 && lstbx_Textures?.SelectedItem is TextureRecord) ||
                (currentView == 6 && lstbx_Particles?.SelectedItem is ParticleSysRecord));

        private void AddCurrentSelectionToImportQueue()
        {
            AssetImportQueueItem item = null;
            if (currentView == 2 && lstbx_Materials?.SelectedItem is MaterialRecord mat)
            {
                var u = mat.Usages.FirstOrDefault();
                if (u == null) return;
                var path = GetFilePathSilent(FileListExtended[u.FileKey].FileName, FileListExtended[u.FileKey].Directory);
                if (path == null) return;
                item = new AssetImportQueueItem { DisplayName = mat.DisplayString, AssetType = "Material", FileKey = u.FileKey, UIndex = u.UIndex, ResolvedFilePath = path };
            }
            else if (currentView == 3 && lstbx_Meshes?.SelectedItem is MeshRecord mesh)
            {
                var u = mesh.Usages.FirstOrDefault();
                if (u == null) return;
                var path = GetFilePathSilent(FileListExtended[u.FileKey].FileName, FileListExtended[u.FileKey].Directory);
                if (path == null) return;
                item = new AssetImportQueueItem { DisplayName = mesh.DisplayString, AssetType = "Mesh", FileKey = u.FileKey, UIndex = u.UIndex, ResolvedFilePath = path };
            }
            else if (currentView == 4 && lstbx_Textures?.SelectedItem is TextureRecord tex)
            {
                var u = tex.Usages.FirstOrDefault();
                if (u == null) return;
                var path = GetFilePathSilent(FileListExtended[u.FileKey].FileName, FileListExtended[u.FileKey].Directory);
                if (path == null) return;
                item = new AssetImportQueueItem { DisplayName = tex.TextureName, AssetType = "Texture", FileKey = u.FileKey, UIndex = u.UIndex, ResolvedFilePath = path };
            }
            else if (currentView == 6 && lstbx_Particles?.SelectedItem is ParticleSysRecord ps)
            {
                var u = ps.Usages.FirstOrDefault();
                if (u == null) return;
                var path = GetFilePathSilent(FileListExtended[u.FileKey].FileName, FileListExtended[u.FileKey].Directory);
                if (path == null) return;
                item = new AssetImportQueueItem { DisplayName = ps.DisplayString, AssetType = "VFX", FileKey = u.FileKey, UIndex = u.UIndex, ResolvedFilePath = path };
            }
            if (item != null && !ImportQueue.Any(q => q.FileKey == item.FileKey && q.UIndex == item.UIndex))
            {
                ImportQueue.Add(item);
            }
        }

        private void RemoveFromImportQueue(object obj)
        {
            if (obj is AssetImportQueueItem item)
            {
                ImportQueue.Remove(item);
            }
        }

        private void ExecuteImportAll()
        {
            if (ImportQueue.Count == 0) return;
            var items = ImportQueue.ToList();
            _importCallback?.Invoke(items);
            Close();
        }

        private void CancelImportButton_Click(object sender, RoutedEventArgs e) => Close();

        private string GetFilePathSilent(string filename, string contentdir)
        {
            string rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);
            if (string.IsNullOrEmpty(rootPath) || !Directory.Exists(rootPath))
                return null;
            return Directory.EnumerateFiles(rootPath, filename, SearchOption.AllDirectories)
                            .FirstOrDefault(f => f.Contains(contentdir, StringComparison.OrdinalIgnoreCase));
        }

        private void lstbx_Meshes_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 3 && lstbx_Meshes.SelectedIndex >= 0)
            {
                ToggleRenderMesh();
            }
        }

        private void lstbx_Textures_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 4)
            {
                ToggleRenderTexture();
            }
        }

        private void lstbx_Anims_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 5)
            {
                ToggleRenderAnimation();
            }
        }

        private void lstbx_GestureTracks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 13)
            {
                ToggleGesturePreview();
            }
        }

        private void lstbx_MorphFaces_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 15)
            {
                LoadMorphPreview();
            }
        }

        private void RebuildMorphFaceAssets()
        {
            _morphFaceAssets.Clear();
            _morphFaceAssets.AddRange(MorphFaceAsset.GroupRecords(CurrentDataBase.MorphFaces));
        }

        private void morphUsagesPanel_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 15)
            {
                LoadMorphPreview();
            }
        }

        private string GetSourceFileName(int fileKey) => fileKey >= 0 && fileKey < FileListExtended.Count
            ? FileListExtended[fileKey].FileName
            : null;

        private bool IsMorphFileIncluded(int fileKey) =>
            !FileListFilter.IsSelected || FileListFilter.CustomFileList.ContainsKey(fileKey);

        private void LoadMorphPreview()
        {
            if (lstbx_MorphFaces?.SelectedItem is not MorphFaceAsset asset)
            {
                UnloadMorphPreview();
                MorphPreviewStatus = "Select a morph to preview.";
                return;
            }

            var usage = morphUsagesPanel?.SelectedItem as MorphFaceUsage;
            if (usage is null || !asset.Usages.Contains(usage))
            {
                usage = asset.GetMatchingUsages(FilterText, GetSourceFileName, IsMorphFileIncluded)
                    .FirstOrDefault(candidate => UsageMatchesSearch(candidate, UsageFilterText));
            }

            if (usage is not null && usage == _morphPreviewUsage)
            {
                return;
            }

            UnloadMorphPreview();
            if (usage is null)
            {
                MorphPreviewStatus = "Select a morph usage to preview.";
                return;
            }

            BioMorphFaceRecord morph = usage.Morph;
            if (morph.FileKey < 0 || morph.FileKey >= FileListExtended.Count)
            {
                MorphPreviewStatus = "The morph's source file is not present in this database.";
                return;
            }

            string filePath = GetFilePath(morph.FileKey);
            if (string.IsNullOrWhiteSpace(filePath))
            {
                MorphPreviewStatus = "The morph's source package could not be found in the game installation.";
                return;
            }

            var (fileName, _, _) = FileListExtended[morph.FileKey];
            try
            {
                IMEPackage package = fetchPackage(filePath, morph.FileKey, fileName);
                if (package is null)
                {
                    MorphPreviewStatus = "The morph's source package could not be opened.";
                    return;
                }

                BioMorphFaceEditor morphPreview = EnsureMorphPreviewControl();
                if (!package.TryGetUExport(morph.UIndex, out ExportEntry export)
                    || morphPreview is null
                    || !morphPreview.CanParse(export))
                {
                    package.Dispose();
                    MorphPreviewStatus = $"Export #{morph.UIndex} is not a previewable BioMorphFace.";
                    return;
                }

                morphPreviewPcc = package;
                MorphPreviewStatus = null;
                morphPreview.LoadExport(export);
                _morphPreviewUsage = usage;
            }
            catch (Exception exception)
            {
                UnloadMorphPreview();
                MorphPreviewStatus = $"Could not preview this morph: {exception.GetBaseException().Message}";
            }
        }

        private void UnloadMorphPreview()
        {
            MorphPreviewControl?.UnloadExport();
            morphPreviewPcc?.Dispose();
            morphPreviewPcc = null;
            _morphPreviewUsage = null;
        }

        private void lstbx_Lines_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 8 && lstbx_Lines.SelectedIndex >= 0)
            {
                if (UpdateCurrentConvoForLine(lstbx_Lines.SelectedItem as ConvoLine))
                {
                    ToggleLinePlayback();
                    return;
                }
            }
            CurrentConvo = new Tuple<string, string, int, string, bool>(null, null, 0, null, false);
        }

        private bool UpdateCurrentConvoForLine(ConvoLine line)
        {
            if (line == null)
            {
                return false;
            }

            var convo = CurrentDataBase.Conversations.FirstOrDefault(x => x.ConvName == line.Convo);
            if (convo == null)
            {
                return false;
            }

            (string fileName, int directoryKey) = CurrentDataBase.FileList[convo.ConvFile.FileKey];
            CurrentConvo = new Tuple<string, string, int, string, bool>(convo.ConvName, fileName, convo.ConvFile.UIndex, CurrentDataBase.ContentDir[directoryKey], convo.IsAmbient);
            return true;
        }

        private void lstbx_Lines_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not ListViewItem && source != null)
            {
                source = VisualTreeHelper.GetParent(source);
            }

            if (source is ListViewItem item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private void PETabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, tabCtrl_plotUsage))
            {
                return;
            }

            e.Handled = true;
            OnPropertyChanged(nameof(AddPlotElementButtonText));
            if (currentView == 9)
            {
                CommitPendingPlotSemanticLabelEdit();
                FilterText = string.Empty;
                Filter();
                PlotRecord selectedRecord = GetSelectedPlotRecord();
                SelectedPlotUsages.Clear();
                if (selectedRecord != null)
                {
                    SelectedPlotUsages.AddRange(selectedRecord.Usages);
                }
                RefreshUsageView(lstbx_PlotUsages);
                SyncSelectedPlotSemanticLabel();
            }
        }

        private void PEFavoritesTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, tabCtrl_plotFavorites))
            {
                return;
            }

            e.Handled = true;
            OnPropertyChanged(nameof(AddPlotElementButtonText));
            if (currentView == 9 && tabCtrl_plotUsage?.SelectedIndex == 5)
            {
                CommitPendingPlotSemanticLabelEdit();
                FilterText = string.Empty;
                Filter();
                PlotRecord selectedRecord = GetSelectedPlotRecord();
                SelectedPlotUsages.Clear();
                if (selectedRecord != null)
                {
                    SelectedPlotUsages.AddRange(selectedRecord.Usages);
                }
                RefreshUsageView(lstbx_PlotUsages);
                SyncSelectedPlotSemanticLabel();
            }
        }

        private void lstbx_PlotElement_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            if (currentView == 9)
            {
                CommitPendingPlotSemanticLabelEdit();
                PlotRecord selectedRecord = GetSelectedPlotRecord();
                SelectedPlotUsages.Clear();
                if (selectedRecord != null)
                {
                    SelectedPlotUsages.AddRange(selectedRecord.Usages);
                }

                RefreshUsageView(lstbx_PlotUsages);
                SyncSelectedPlotSemanticLabel();
            }
        }

        private void SyncSelectedPlotSemanticLabel()
        {
            PlotRecord selected = currentView == 9 ? GetSelectedPlotRecord() : null;
            bool editable = CurrentGame != MEGame.Unknown && selected != null;
            _semanticLabelTargetRecord = editable ? selected : null;
            OnPropertyChanged(nameof(CanEditPlotSemanticLabel));

            if (PlotSemanticLabelTextBox == null)
            {
                return;
            }

            if (!editable)
            {
                _isUpdatingPlotSemanticLabelTextBox = true;
                try
                {
                    PlotSemanticLabelTextBox.Text = string.Empty;
                }
                finally
                {
                    _isUpdatingPlotSemanticLabelTextBox = false;
                }
                HasSelectedPlotSemanticLabel = false;
                PlotSemanticLabelWatermark = "Add semantic label (saved locally without modifying game files)...";
                PlotSemanticLabelToolTip = null;
                CommandManager.InvalidateRequerySuggested();
                return;
            }

            PlotElementType elementType = selected.ElementType.ToPlotElementType();
            bool hasUserLabel = PlotDatabases.TryGetUserPlotLabel(selected.ElementID, elementType, CurrentGame, out string userLabel);

            _isUpdatingPlotSemanticLabelTextBox = true;
            try
            {
                PlotSemanticLabelTextBox.Text = userLabel ?? string.Empty;
            }
            finally
            {
                _isUpdatingPlotSemanticLabelTextBox = false;
            }

            HasSelectedPlotSemanticLabel = hasUserLabel;
            string fallback = selected.FallbackPath;
            PlotSemanticLabelWatermark = !string.IsNullOrEmpty(fallback)
                ? $"Fallback: {fallback} (type to override locally)"
                : "Add semantic label (saved locally without modifying game files)...";
            PlotSemanticLabelToolTip = hasUserLabel
                ? $"User semantic label (takes priority over BioWare / Plot Database: {fallback}) — press Enter to save"
                : $"Using BioWare / Plot Database fallback: {fallback} — type a name and press Enter to override locally";
            CommandManager.InvalidateRequerySuggested();
        }

        private void CommitPendingPlotSemanticLabelEdit()
        {
            if (_isUpdatingPlotSemanticLabelTextBox || _semanticLabelTargetRecord == null || CurrentGame == MEGame.Unknown || PlotSemanticLabelTextBox == null)
            {
                return;
            }

            PlotRecord target = _semanticLabelTargetRecord;
            string edited = PlotSemanticLabelTextBox.Text?.Trim() ?? string.Empty;
            PlotElementType elementType = target.ElementType.ToPlotElementType();
            PlotDatabases.TryGetUserPlotLabel(target.ElementID, elementType, CurrentGame, out string currentLabel);
            currentLabel ??= string.Empty;

            if (string.Equals(edited, currentLabel, StringComparison.Ordinal))
            {
                return;
            }

            PlotDatabases.SetUserPlotLabel(target.ElementID, elementType, CurrentGame, edited, AppDirectories.AppDataFolder);
        }

        private void PromptSetPlotSemanticLabel()
        {
            PlotRecord selected = GetSelectedPlotRecord();
            if (selected == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            PlotElementType elementType = selected.ElementType.ToPlotElementType();
            PlotDatabases.TryGetUserPlotLabel(selected.ElementID, elementType, CurrentGame, out string current);
            string fallback = string.IsNullOrEmpty(selected.FallbackPath) ? "(none)" : selected.FallbackPath;
            string entered = PromptDialog.Prompt(
                this,
                $"Enter a semantic label for {selected.ElementType} {selected.ElementID}.\nSaved locally without modifying game files.\nLeave blank to revert to BioWare / Plot Database fallback ({fallback}).",
                $"Set {selected.ElementType} Semantic Label",
                current ?? string.Empty,
                selectText: true);
            if (entered != null)
            {
                PlotDatabases.SetUserPlotLabel(selected.ElementID, elementType, CurrentGame, entered, AppDirectories.AppDataFolder);
            }
        }

        private void ClearPlotSemanticLabel()
        {
            PlotRecord selected = GetSelectedPlotRecord();
            if (selected == null || CurrentGame == MEGame.Unknown)
            {
                return;
            }

            PlotDatabases.SetUserPlotLabel(selected.ElementID, selected.ElementType.ToPlotElementType(), CurrentGame, string.Empty, AppDirectories.AppDataFolder);
        }

        private void PlotSemanticLabelTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitPendingPlotSemanticLabelEdit();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                SyncSelectedPlotSemanticLabel();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void PlotSemanticLabelTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitPendingPlotSemanticLabelEdit();
        }

        private void btn_TextRenderToggle_Click(object sender, RoutedEventArgs e)
        {
            ToggleRenderTexture();
            if (btn_TextRenderToggle.IsChecked == true)
            {
                btn_TextRenderToggle.Content = "Untoggle Texture Rendering";
            }
            else
            {
                btn_TextRenderToggle.Content = "Toggle Texture Rendering";
            }
        }

        private void btn_MeshRenderToggle_Click(object sender, RoutedEventArgs e)
        {
            ToggleRenderMesh();
            if (btn_MeshRenderToggle.IsChecked == true)
            {
                btn_MeshRenderToggle.Content = "Untoggle Mesh Rendering";
            }
            else
            {
                btn_MeshRenderToggle.Content = "Toggle Mesh Rendering";
            }
        }

        private void btn_AnimPreviewToggle_Click(object sender, RoutedEventArgs e)
        {
            ToggleRenderAnimation();
            if (btn_AnimPreviewToggle.IsChecked == true)
            {
                btn_AnimPreviewToggle.Content = "Untoggle Animation Preview";
            }
            else
            {
                btn_AnimPreviewToggle.Content = "Toggle Animation Preview";
            }
        }

        private void btn_GesturePreviewToggle_Click(object sender, RoutedEventArgs e)
        {
            ToggleGesturePreview();
            btn_GesturePreviewToggle.Content = btn_GesturePreviewToggle.IsChecked == true
                ? "Untoggle Gesture Preview"
                : "Toggle Gesture Preview";
        }

        private void btn_LinePlaybackToggle_Click(object sender, RoutedEventArgs e)
        {
            ToggleLinePlayback();
        }

        private void PlayMaleLineAudio_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectedLineAudio(0);
        }

        private void PlayFemaleLineAudio_Click(object sender, RoutedEventArgs e)
        {
            PlaySelectedLineAudio(1);
        }

        private void ExtractMaleLineAudio_Click(object sender, RoutedEventArgs e)
        {
            ExtractSelectedLineAudio(0);
        }

        private void ExtractMaleLineAudioWithEffects_Click(object sender, RoutedEventArgs e)
        {
            ExtractSelectedLineAudio(0, applyEffects: true);
        }

        private void ExtractFemaleLineAudio_Click(object sender, RoutedEventArgs e)
        {
            ExtractSelectedLineAudio(1);
        }

        private void ExtractFemaleLineAudioWithEffects_Click(object sender, RoutedEventArgs e)
        {
            ExtractSelectedLineAudio(1, applyEffects: true);
        }

        private void ExtractFilteredLinesAudio_Click(object sender, RoutedEventArgs e)
        {
            if (currentView != 8)
            {
                return;
            }

            var visibleLines = lstbx_Lines.Items.Cast<ConvoLine>().ToList();
            if (visibleLines.Count == 0)
            {
                MessageBox.Show(this, "There are no shown lines to extract audio from.", "Extract Filtered Audio", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (cmbbx_filterSpkrs.SelectedIndex < 0 && string.IsNullOrWhiteSpace(LineSearchText))
            {
                MessageBox.Show(this, "Apply a speaker filter or line search first.", "Extract Filtered Audio", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!PromptAudioGenderSelection(out bool extractMale, out bool extractFemale, out bool singleFolder, out bool skipMods, out bool applyEffects, out bool skipDuplicates, out var outputMode))
            {
                return;
            }

            MEGame targetGame = CurrentGame;
            string rootPath = MEDirectories.GetDefaultGamePath(targetGame);
            FileNameDirKeyPair[] fileListSnapshot = CurrentDataBase.FileList.ToArray();
            string[] contentDirSnapshot = CurrentDataBase.ContentDir.ToArray();
            Dictionary<int, string> filePathIndexSnapshot = _filePathIndex;

            var nonModLoadedFiles = skipMods ? TryGetNonModLoadedFiles(targetGame, rootPath) : null;

            // Resolve each conversation's source on the UI thread; with skipMods, fall back to the highest-mounted BioWare DLC or basegame copy and drop mod-only ones.
            var conversationsToExtract = ResolveConversationsForAudioExtraction(
                visibleLines,
                CurrentDataBase.Conversations,
                fileListSnapshot,
                contentDirSnapshot,
                targetGame,
                rootPath,
                skipMods,
                nonModLoadedFiles,
                out int skippedModConversations,
                out var resolvedNonModPackagePaths);
            if (conversationsToExtract.Count == 0)
            {
                MessageBox.Show(this,
                    skippedModConversations > 0
                        ? $"All {skippedModConversations} conversation(s) for the shown lines come from DLC_MOD folders, so nothing was extracted."
                        : "None of the shown lines could be matched to a conversation.",
                    "Extract Filtered Audio", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new CommonOpenFileDialog
            {
                IsFolderPicker = true,
                EnsurePathExists = true,
                Title = "Select Output Folder for Filtered Audio"
            };
            if (DirectoryMemory.ShowDialog(dlg, this) != CommonFileDialogResult.Ok)
            {
                return;
            }

            string outputFolder = dlg.FileName;
            bool includeText = outputMode == Audio.AudioExtractionOutputMode.IndividualFiles &&
                MessageBox.Show(this,
                    "Include dialogue text in filenames?",
                    "Filename Options",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes;

            string combinedLabel = GetSelectedSpeakerFilterTag();
            if (string.IsNullOrWhiteSpace(combinedLabel))
            {
                var distinctSpeakers = visibleLines
                    .Select(GetSpeakerExtractionLabel)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.CurrentCultureIgnoreCase)
                    .Take(2)
                    .ToList();
                combinedLabel = distinctSpeakers.Count == 1 ? distinctSpeakers[0] : "filtered_audio";
            }

            BusyHeader = "Extracting filtered line audio";
            BusyBarInd = true;
            IsBusy = true;
            BusyText = "Preparing to extract audio...";

            Task.Run(() => ExtractFilteredLinesAudio(visibleLines, conversationsToExtract, outputFolder, includeText, extractMale, extractFemale, singleFolder, applyEffects, skipDuplicates, targetGame, rootPath, fileListSnapshot, contentDirSnapshot, filePathIndexSnapshot, outputMode, combinedLabel, skipMods: skipMods, resolvedNonModPackagePaths: resolvedNonModPackagePaths, nonModLoadedFiles: nonModLoadedFiles))
                .ContinueWithOnUIThread(task =>
                {
                    if (_isClosing)
                    {
                        return;
                    }

                    IsBusy = false;
                    if (task.IsFaulted)
                    {
                        MessageBox.Show(this,
                            $"Error during extraction:\n{task.Exception?.InnerException?.Message ?? task.Exception?.Message}",
                            "Extraction Error",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        return;
                    }

                    var result = task.Result;
                    string skippedDuplicatesText = result.DuplicatesSkipped > 0 ? $"\nDuplicate audio files skipped: {result.DuplicatesSkipped}" : string.Empty;
                    string skippedText = skippedModConversations > 0 ? $"\nDLC_MOD conversations skipped: {skippedModConversations}" : string.Empty;
                    string audioSummary = outputMode == Audio.AudioExtractionOutputMode.IndividualFiles
                        ? $"Audio files extracted: {result.AudioFilesExtracted}"
                        : $"Audio clips combined: {result.AudioFilesExtracted}\nOutput files written: {result.OutputFilesWritten}";
                    MessageBox.Show(this,
                        $"Extraction complete!\nConversations processed: {result.ConversationsProcessed}\n{audioSummary}{skippedDuplicatesText}{skippedText}",
                        "Extraction Complete",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                });
        }

        private void PlaySelectedLineAudio(int genderTabIndex)
        {
            if (currentView != 8 || lstbx_Lines.SelectedIndex < 0)
            {
                return;
            }

            if (!UpdateCurrentConvoForLine(lstbx_Lines.SelectedItem as ConvoLine))
            {
                return;
            }

            btn_LinePlaybackToggle.IsChecked = true;

            if (genderTabs.SelectedIndex != genderTabIndex)
            {
                genderTabs.SelectedIndex = genderTabIndex;
            }

            ToggleLinePlayback(startPlayback: true);
        }

        private void ExtractSelectedLineAudio(int genderTabIndex, bool applyEffects = false)
        {
            if (currentView != 8 || lstbx_Lines.SelectedIndex < 0)
            {
                return;
            }

            if (!UpdateCurrentConvoForLine(lstbx_Lines.SelectedItem as ConvoLine))
            {
                return;
            }

            btn_LinePlaybackToggle.IsChecked = true;

            if (genderTabs.SelectedIndex != genderTabIndex)
            {
                genderTabs.SelectedIndex = genderTabIndex;
            }

            ToggleLinePlayback();

            ICommand exportCommand = applyEffects
                ? SoundpanelWPF_ADB?.ExportAudioWithEffectsCommand
                : SoundpanelWPF_ADB?.ExportAudioCommand;
            if (exportCommand?.CanExecute(null) == true)
            {
                exportCommand.Execute(null);
            }
        }

        // Remembered for the session so repeated extractions keep the same layout.
        private static bool extractLineAudioToSingleFolder;
        private static bool extractLineAudioSkipMods = true;
        private static bool extractLineAudioApplyEffects;
        private static bool extractLineAudioSkipDuplicates = true;
        private static Audio.AudioExtractionOutputMode extractLineAudioOutputMode = Audio.AudioExtractionOutputMode.IndividualFiles;

        internal static (Window Dialog, CheckBox SingleFolderCheckBox, CheckBox SkipModsCheckBox, CheckBox ApplyEffectsCheckBox, CheckBox SkipDuplicatesCheckBox, AudioExtractionOutputModeUI.OutputModeSelector OutputModeSelector, Func<string> GetGenderChoice)
            CreateAudioExtractionOptionsDialog(Window owner, bool initialSingleFolder, bool initialSkipMods, bool initialApplyEffects, bool initialSkipDuplicates,
                Audio.AudioExtractionOutputMode initialOutputMode = Audio.AudioExtractionOutputMode.IndividualFiles)
        {
            var genderDialog = new Window
            {
                Title = "Select Genders",
                Width = 420,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow
            };
            genderDialog.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);
            genderDialog.SetResourceReference(Window.ForegroundProperty, SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(genderDialog);

            string genderChoice = null;

            var textBlock = new TextBlock
            {
                Text = "Which audio files would you like to extract?",
                Margin = new Thickness(10, 15, 10, 10),
                TextWrapping = TextWrapping.Wrap
            };
            textBlock.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 10)
            };

            var bothBtn = new Button { Content = "Both", Width = 70, Margin = new Thickness(5) };
            var maleBtn = new Button { Content = "Male", Width = 70, Margin = new Thickness(5) };
            var femaleBtn = new Button { Content = "Female", Width = 70, Margin = new Thickness(5) };
            var cancelBtn = new Button { Content = "Cancel", Width = 70, Margin = new Thickness(5), IsCancel = true };

            bothBtn.Click += (_, _) => { genderChoice = "both"; genderDialog.DialogResult = true; };
            maleBtn.Click += (_, _) => { genderChoice = "male"; genderDialog.DialogResult = true; };
            femaleBtn.Click += (_, _) => { genderChoice = "female"; genderDialog.DialogResult = true; };

            buttonPanel.Children.Add(bothBtn);
            buttonPanel.Children.Add(maleBtn);
            buttonPanel.Children.Add(femaleBtn);
            buttonPanel.Children.Add(cancelBtn);

            CheckBox MakeOptionCheckBox(string text, bool isChecked, string toolTip)
            {
                var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
                label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);
                return new CheckBox
                {
                    Content = label,
                    IsChecked = isChecked,
                    Margin = new Thickness(10, 0, 10, 6),
                    VerticalContentAlignment = VerticalAlignment.Top,
                    ToolTip = toolTip
                };
            }

            var singleFolderCheckBox = MakeOptionCheckBox(
                "Put all audio in one folder (no per-conversation subfolders)",
                initialSingleFolder,
                "Writes every file directly into the chosen folder. Filenames are prefixed with the conversation name so lines from different conversations don't overwrite each other.");
            var skipModsCheckBox = MakeOptionCheckBox(
                "Skip audio from DLC_MOD folders",
                initialSkipMods,
                "Ignores conversations that only exist in mod DLC folders (DLC_MOD_*). If a mod overrides a basegame or BioWare DLC file, the highest-mounted BioWare DLC or basegame copy is used instead.");
            var skipDuplicatesCheckBox = MakeOptionCheckBox(
                "Skip duplicate audio files (same-named WwiseStreams)",
                initialSkipDuplicates,
                "Extracts each WwiseStream (or Game 1 SoundNodeWave) name only once across all conversations and files, skipping later duplicates.");
            var applyEffectsCheckBox = MakeOptionCheckBox(
                "Apply Wwise / ISACT bank effects",
                initialApplyEffects,
                "Applies Wwise (LE2/LE3) or ISACT (LE1) bank effects to extracted audio. Uncheck to extract raw dry audio without bank effects.");

            singleFolderCheckBox.IsEnabled = initialOutputMode == Audio.AudioExtractionOutputMode.IndividualFiles;
            var outputModeSelector = AudioExtractionOutputModeUI.CreateSelector(
                initialOutputMode,
                mode => singleFolderCheckBox.IsEnabled = mode == Audio.AudioExtractionOutputMode.IndividualFiles);

            var mainPanel = new StackPanel();
            mainPanel.Children.Add(textBlock);
            mainPanel.Children.Add(outputModeSelector.Panel);
            mainPanel.Children.Add(singleFolderCheckBox);
            mainPanel.Children.Add(skipModsCheckBox);
            mainPanel.Children.Add(skipDuplicatesCheckBox);
            mainPanel.Children.Add(applyEffectsCheckBox);
            mainPanel.Children.Add(buttonPanel);
            genderDialog.Content = mainPanel;

            return (genderDialog, singleFolderCheckBox, skipModsCheckBox, applyEffectsCheckBox, skipDuplicatesCheckBox, outputModeSelector, () => genderChoice);
        }

        private bool PromptAudioGenderSelection(out bool extractMale, out bool extractFemale, out bool singleFolder, out bool skipMods, out bool applyEffects, out bool skipDuplicates, out Audio.AudioExtractionOutputMode outputMode)
        {
            extractMale = true;
            extractFemale = true;
            singleFolder = extractLineAudioToSingleFolder;
            skipMods = extractLineAudioSkipMods;
            applyEffects = extractLineAudioApplyEffects;
            skipDuplicates = extractLineAudioSkipDuplicates;
            outputMode = extractLineAudioOutputMode;

            var (genderDialog, singleFolderCheckBox, skipModsCheckBox, applyEffectsCheckBox, skipDuplicatesCheckBox, outputModeSelector, getGenderChoice) =
                CreateAudioExtractionOptionsDialog(this, extractLineAudioToSingleFolder, extractLineAudioSkipMods, extractLineAudioApplyEffects, extractLineAudioSkipDuplicates, extractLineAudioOutputMode);

            if (genderDialog.ShowDialog() != true)
            {
                return false;
            }

            string genderChoice = getGenderChoice();
            extractMale = genderChoice is "both" or "male";
            extractFemale = genderChoice is "both" or "female";
            singleFolder = extractLineAudioToSingleFolder = singleFolderCheckBox.IsChecked == true;
            skipMods = extractLineAudioSkipMods = skipModsCheckBox.IsChecked == true;
            applyEffects = extractLineAudioApplyEffects = applyEffectsCheckBox.IsChecked == true;
            skipDuplicates = extractLineAudioSkipDuplicates = skipDuplicatesCheckBox.IsChecked == true;
            outputMode = extractLineAudioOutputMode = outputModeSelector.GetSelectedMode();
            return true;
        }

        private OutdatedDatabaseAction PromptOutdatedDatabaseAction(string currentVersion, string requiredVersion)
        {
            var actionDialog = new Window
            {
                Title = "Database Out of Date",
                Width = 440,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow
            };
            actionDialog.SetResourceReference(Window.BackgroundProperty, SystemColors.WindowBrushKey);
            actionDialog.SetResourceReference(Window.ForegroundProperty, SystemColors.WindowTextBrushKey);
            CustomWindowChrome.ApplyCustomChrome(actionDialog);

            OutdatedDatabaseAction selectedAction = OutdatedDatabaseAction.Cancel;

            var textBlock = new TextBlock
            {
                Text = $"This database is out of date (v {currentVersion} versus v {requiredVersion}).\nA new version is required. Choose what to rebuild:",
                Margin = new Thickness(10, 15, 10, 10),
                TextWrapping = TextWrapping.Wrap,
                Width = 390
            };
            textBlock.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);

            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 10)
            };

            var currentGameBtn = new Button { Content = "Rebuild Current Game", MinWidth = 150, Margin = new Thickness(5) };
            var allGamesBtn = new Button { Content = "Rebuild All Games", MinWidth = 150, Margin = new Thickness(5) };
            var cancelBtn = new Button { Content = "Cancel", MinWidth = 90, Margin = new Thickness(5), IsCancel = true };

            currentGameBtn.Click += (_, _) =>
            {
                selectedAction = OutdatedDatabaseAction.RebuildCurrentGame;
                actionDialog.DialogResult = true;
            };
            allGamesBtn.Click += (_, _) =>
            {
                selectedAction = OutdatedDatabaseAction.RebuildAllGames;
                actionDialog.DialogResult = true;
            };

            buttonPanel.Children.Add(currentGameBtn);
            buttonPanel.Children.Add(allGamesBtn);
            buttonPanel.Children.Add(cancelBtn);

            var mainPanel = new StackPanel();
            mainPanel.Children.Add(textBlock);
            mainPanel.Children.Add(buttonPanel);
            actionDialog.Content = mainPanel;

            return actionDialog.ShowDialog() == true ? selectedAction : OutdatedDatabaseAction.Cancel;
        }

        internal static Dictionary<string, Conversation> ResolveConversationsForAudioExtraction(
            IReadOnlyList<ConvoLine> visibleLines,
            IEnumerable<Conversation> allConversations,
            IReadOnlyList<FileNameDirKeyPair> fileList,
            IReadOnlyList<string> contentDirs,
            MEGame targetGame,
            string rootPath,
            bool skipMods,
            IReadOnlyDictionary<string, string> nonModLoadedFiles,
            out int skippedModConversations,
            out Dictionary<string, string> resolvedNonModPackagePaths)
        {
            skippedModConversations = 0;
            resolvedNonModPackagePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var neededNames = new HashSet<string>(
                visibleLines.Select(line => line.Convo).Where(name => !string.IsNullOrWhiteSpace(name)),
                StringComparer.OrdinalIgnoreCase);
            var resolved = new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase);

            var conversationsByName = new Dictionary<string, List<Conversation>>(StringComparer.OrdinalIgnoreCase);
            foreach (var conversation in allConversations)
            {
                if (conversation?.ConvName == null || !neededNames.Contains(conversation.ConvName))
                {
                    continue;
                }

                if (!conversationsByName.TryGetValue(conversation.ConvName, out var list))
                {
                    list = [];
                    conversationsByName[conversation.ConvName] = list;
                }

                list.Add(conversation);
            }

            if (!skipMods)
            {
                foreach (var (name, list) in conversationsByName)
                {
                    resolved[name] = list[0];
                }

                return resolved;
            }

            var officialDlcMounts = BuildOfficialDlcMountPriorities(targetGame, rootPath);

            // Map each filename to its highest-mounted non-mod (BioWare official DLC or basegame) FileList entry.
            var bestNonModFileKeysByName = new Dictionary<string, (int FileKey, string ContentDir, int Priority)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < fileList.Count; i++)
            {
                var (fileName, dirKey) = fileList[i];
                if (string.IsNullOrWhiteSpace(fileName) || dirKey < 0 || dirKey >= contentDirs.Count)
                {
                    continue;
                }

                string contentDir = contentDirs[dirKey];
                if (IsModContentDir(contentDir, targetGame))
                {
                    continue;
                }

                int priority = GetNonModContentDirPriority(contentDir, targetGame, officialDlcMounts);
                if (!bestNonModFileKeysByName.TryGetValue(fileName, out var existing) || priority > existing.Priority)
                {
                    bestNonModFileKeysByName[fileName] = (i, contentDir, priority);
                }
            }

            foreach (var (convName, candidates) in conversationsByName)
            {
                Conversation bestNonModConv = null;
                int bestNonModConvPriority = -1;

                foreach (var candidate in candidates)
                {
                    if (IsConversationFromModDlc(candidate, fileList, contentDirs, targetGame))
                    {
                        continue;
                    }

                    int priority = GetConversationNonModPriority(candidate, fileList, contentDirs, targetGame, officialDlcMounts);
                    if (bestNonModConv == null || priority > bestNonModConvPriority)
                    {
                        bestNonModConv = candidate;
                        bestNonModConvPriority = priority;
                    }
                }

                if (bestNonModConv != null)
                {
                    // Even if AssetDB recorded a basegame or lower BioWare DLC copy, check if a higher-mounted
                    // official BioWare DLC also ships this file so we extract from the highest non-mod mount.
                    string fileName = TryGetConversationFileName(bestNonModConv, fileList);
                    if (!string.IsNullOrWhiteSpace(fileName)
                        && TryFindBestNonModFallback(fileName, bestNonModFileKeysByName, nonModLoadedFiles, targetGame, officialDlcMounts, out int fallbackFileKey, out string fallbackDiskPath, out int fallbackPriority)
                        && fallbackPriority > bestNonModConvPriority)
                    {
                        if (!string.IsNullOrWhiteSpace(fallbackDiskPath))
                        {
                            resolvedNonModPackagePaths[convName] = fallbackDiskPath;
                        }

                        resolved[convName] = CloneConversationWithFileKey(bestNonModConv, fallbackFileKey);
                    }
                    else
                    {
                        resolved[convName] = bestNonModConv;
                    }

                    continue;
                }

                // Every AssetDB conversation record for convName points into a DLC_MOD folder.
                // If the file exists in a lower-mounted BioWare official DLC or basegame, extract from that copy instead of skipping.
                Conversation resolvedFallback = null;
                string resolvedFallbackPath = null;
                int bestFallbackPriority = -1;

                foreach (var modCandidate in candidates)
                {
                    string fileName = TryGetConversationFileName(modCandidate, fileList);
                    if (string.IsNullOrWhiteSpace(fileName))
                    {
                        continue;
                    }

                    if (TryFindBestNonModFallback(fileName, bestNonModFileKeysByName, nonModLoadedFiles, targetGame, officialDlcMounts, out int fallbackFileKey, out string fallbackDiskPath, out int fallbackPriority)
                        && fallbackPriority > bestFallbackPriority)
                    {
                        bestFallbackPriority = fallbackPriority;
                        resolvedFallback = CloneConversationWithFileKey(modCandidate, fallbackFileKey);
                        resolvedFallbackPath = fallbackDiskPath;
                    }
                }

                if (resolvedFallback != null)
                {
                    if (!string.IsNullOrWhiteSpace(resolvedFallbackPath))
                    {
                        resolvedNonModPackagePaths[convName] = resolvedFallbackPath;
                    }

                    resolved[convName] = resolvedFallback;
                }
                else
                {
                    skippedModConversations++;
                }
            }

            return resolved;
        }

        private static bool TryFindBestNonModFallback(
            string fileName,
            IReadOnlyDictionary<string, (int FileKey, string ContentDir, int Priority)> bestNonModFileKeysByName,
            IReadOnlyDictionary<string, string> nonModLoadedFiles,
            MEGame targetGame,
            IReadOnlyDictionary<string, int> officialDlcMounts,
            out int fallbackFileKey,
            out string fallbackDiskPath,
            out int bestPriority)
        {
            fallbackFileKey = -1;
            fallbackDiskPath = null;
            bestPriority = -1;

            bool hasDb = bestNonModFileKeysByName.TryGetValue(fileName, out var dbEntry);
            string diskPath = null;
            bool hasDisk = nonModLoadedFiles != null
                && nonModLoadedFiles.TryGetValue(fileName, out diskPath)
                && File.Exists(diskPath)
                && !IsModDlcPath(diskPath, targetGame);

            if (!hasDb && !hasDisk)
            {
                return false;
            }

            int dbPriority = hasDb ? dbEntry.Priority : -1;
            int diskPriority = hasDisk ? GetNonModPathPriority(diskPath, targetGame, officialDlcMounts) : -1;

            if (hasDisk && (!hasDb || diskPriority >= dbPriority))
            {
                fallbackFileKey = hasDb ? dbEntry.FileKey : -1;
                fallbackDiskPath = diskPath;
                bestPriority = diskPriority;
                return true;
            }

            fallbackFileKey = dbEntry.FileKey;
            fallbackDiskPath = null;
            bestPriority = dbPriority;
            return true;
        }

        private static Conversation CloneConversationWithFileKey(Conversation source, int fileKey) =>
            new(
                source.ConvName,
                source.IsAmbient,
                new FileKeyExportPair(fileKey, 0),
                source.PackageName,
                source.ConversationExportIndex,
                source.OwnerObjectRef,
                source.OwnerFriendlyName,
                source.StageDirections);

        private static string TryGetConversationFileName(Conversation conversation, IReadOnlyList<FileNameDirKeyPair> fileList)
        {
            int fileKey = conversation.ConvFile.FileKey;
            if (fileKey >= 0 && fileKey < fileList.Count && !string.IsNullOrWhiteSpace(fileList[fileKey].FileName))
            {
                return fileList[fileKey].FileName;
            }

            return !string.IsNullOrWhiteSpace(conversation.PackageName)
                ? Path.GetFileName(conversation.PackageName)
                : null;
        }

        internal static bool IsModContentDir(string contentDir, MEGame game)
        {
            if (string.IsNullOrWhiteSpace(contentDir))
            {
                return false;
            }

            if (contentDir.Contains("DLC_MOD", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (contentDir.StartsWith("DLC_", StringComparison.OrdinalIgnoreCase)
                || contentDir.StartsWith("OFFDLC_", StringComparison.OrdinalIgnoreCase))
            {
                string normalized = contentDir.NormalizeDLCFolderName() ?? contentDir;
                if (game != MEGame.Unknown && !MELoadedDLC.IsOfficialDLC(normalized, game))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsModDlcPath(string path, MEGame game)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            foreach (string segment in path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (IsModContentDir(segment, game))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsConversationFromModDlc(
            Conversation conversation,
            IReadOnlyList<FileNameDirKeyPair> fileList,
            IReadOnlyList<string> contentDirs,
            MEGame game)
        {
            int fileKey = conversation.ConvFile.FileKey;
            if (fileKey < 0 || fileKey >= fileList.Count)
            {
                return IsModDlcPath(conversation.PackageName, game);
            }

            int directoryKey = fileList[fileKey].DirectoryKey;
            if (directoryKey < 0 || directoryKey >= contentDirs.Count)
            {
                return false;
            }

            return IsModContentDir(contentDirs[directoryKey], game);
        }

        private static Dictionary<string, int> BuildOfficialDlcMountPriorities(MEGame game, string rootPath)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (game == MEGame.Unknown || string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                return result;
            }

            foreach (string dlcDir in MELoadedDLC.GetOfficialDLCFolders(game, rootPath))
            {
                string dlcName = Path.GetFileName(dlcDir);
                if (!string.IsNullOrWhiteSpace(dlcName))
                {
                    result[dlcName] = MELoadedDLC.GetMountPriority(dlcDir, game);
                }
            }

            return result;
        }

        private static int GetNonModContentDirPriority(string contentDir, MEGame game, IReadOnlyDictionary<string, int> officialDlcMounts)
        {
            if (string.IsNullOrWhiteSpace(contentDir))
            {
                return 0;
            }

            string normalized = contentDir.NormalizeDLCFolderName() ?? contentDir;
            if (officialDlcMounts != null && officialDlcMounts.TryGetValue(normalized, out int mount) && mount > 0)
            {
                return mount;
            }

            if (game != MEGame.Unknown)
            {
                var official = MEDirectories.OfficialDLC(game);
                for (int i = 0; i < official.Count; i++)
                {
                    if (string.Equals(official[i], normalized, StringComparison.OrdinalIgnoreCase))
                    {
                        return 1 + i;
                    }
                }
            }

            return 0;
        }

        private static int GetNonModPathPriority(string path, MEGame game, IReadOnlyDictionary<string, int> officialDlcMounts)
        {
            string contentDir = AssetDatabaseFilePathResolver.GetContentDirectoryName(path);
            return GetNonModContentDirPriority(contentDir, game, officialDlcMounts);
        }

        private static int GetConversationNonModPriority(
            Conversation conversation,
            IReadOnlyList<FileNameDirKeyPair> fileList,
            IReadOnlyList<string> contentDirs,
            MEGame game,
            IReadOnlyDictionary<string, int> officialDlcMounts)
        {
            int fileKey = conversation.ConvFile.FileKey;
            if (fileKey < 0 || fileKey >= fileList.Count)
            {
                return 0;
            }

            int directoryKey = fileList[fileKey].DirectoryKey;
            if (directoryKey < 0 || directoryKey >= contentDirs.Count)
            {
                return 0;
            }

            return GetNonModContentDirPriority(contentDirs[directoryKey], game, officialDlcMounts);
        }

        private static IReadOnlyDictionary<string, string> TryGetNonModLoadedFiles(MEGame targetGame, string rootPath)
        {
            if (targetGame == MEGame.Unknown || string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                return null;
            }

            try
            {
                string cookedPath = MEDirectories.GetCookedPath(targetGame, rootPath);
                if (string.IsNullOrWhiteSpace(cookedPath) || !Directory.Exists(cookedPath))
                {
                    return null;
                }

                return MELoadedFiles.GetFilesLoadedInGame(targetGame, forceReload: true, includeAFCs: true, gameRootOverride: rootPath, includeModDLC: false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to enumerate non-mod game files for {targetGame} at '{rootPath}': {ex.Message}");
                return null;
            }
        }

        private static string ResolveNonModAfcPath(WwiseStream stream, MEGame game, IReadOnlyDictionary<string, string> nonModLoadedFiles)
        {
            if (stream == null || stream.IsPCCStored || string.IsNullOrWhiteSpace(stream.Filename))
            {
                return null;
            }

            string afcFilename = stream.Filename + ".afc";
            string packagePath = stream.Export?.FileRef?.FilePath;
            if (!string.IsNullOrWhiteSpace(packagePath) && !IsModDlcPath(packagePath, game))
            {
                string packageDir = Path.GetDirectoryName(packagePath);
                if (!string.IsNullOrWhiteSpace(packageDir))
                {
                    string localPath = Path.Combine(packageDir, afcFilename);
                    if (File.Exists(localPath))
                    {
                        return localPath;
                    }
                }

                string cooked = game is MEGame.ME2 ? "CookedPC" : "CookedPCConsole";
                int cookedIdx = packagePath.IndexOf(cooked, StringComparison.OrdinalIgnoreCase);
                if (cookedIdx >= 0)
                {
                    string topCookedAfc = Path.Combine(packagePath[..cookedIdx], cooked, afcFilename);
                    if (File.Exists(topCookedAfc))
                    {
                        return topCookedAfc;
                    }
                }
            }

            if (nonModLoadedFiles != null
                && nonModLoadedFiles.TryGetValue(afcFilename, out string nonModAfc)
                && File.Exists(nonModAfc)
                && !IsModDlcPath(nonModAfc, game))
            {
                return nonModAfc;
            }

            // Return empty string (not null) so WwiseAudio.ReadRaw does not fall back to GetPathToAFC() which includes DLC_MOD.
            return string.Empty;
        }

        internal (int ConversationsProcessed, int AudioFilesExtracted, int DuplicatesSkipped, int OutputFilesWritten) ExtractFilteredLinesAudio(
            List<ConvoLine> visibleLines,
            Dictionary<string, Conversation> conversations,
            string outputFolder,
            bool includeText,
            bool extractMale,
            bool extractFemale,
            bool singleFolder,
            bool applyEffects,
            bool skipDuplicates,
            MEGame targetGame,
            string rootPath,
            FileNameDirKeyPair[] fileListSnapshot,
            string[] contentDirSnapshot,
            Dictionary<int, string> filePathIndexSnapshot,
            Audio.AudioExtractionOutputMode outputMode = Audio.AudioExtractionOutputMode.IndividualFiles,
            string combinedBaseLabel = null,
            long maxSplitFileSizeBytes = Audio.WaveAudioConcatenator.DefaultMaxSplitFileSizeBytes,
            bool skipMods = false,
            IReadOnlyDictionary<string, string> resolvedNonModPackagePaths = null,
            IReadOnlyDictionary<string, string> nonModLoadedFiles = null)
        {
            int conversationsProcessed = 0;
            int audioFilesExtracted = 0;
            int duplicatesSkipped = 0;
            var game1Extractor = new Game1LineAudioExtractor(skipMods); // caches ISB paths across conversations
            var extractedAudioNames = skipDuplicates ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            Func<WwiseStream, string> afcPathResolver = skipMods
                ? stream => ResolveNonModAfcPath(stream, targetGame, nonModLoadedFiles)
                : null;

            Audio.WaveAudioConcatenator concatenator = null;
            if (outputMode != Audio.AudioExtractionOutputMode.IndividualFiles)
            {
                string label = combinedBaseLabel;
                if (string.IsNullOrWhiteSpace(label))
                {
                    var distinctSpeakers = visibleLines
                        .Select(GetSpeakerExtractionLabel)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct(StringComparer.CurrentCultureIgnoreCase)
                        .Take(2)
                        .ToList();
                    label = distinctSpeakers.Count == 1 ? distinctSpeakers[0] : "filtered_audio";
                }

                string combinedBaseName = Audio.WaveAudioConcatenator.BuildCombinedBaseFileName(label, extractMale, extractFemale);
                concatenator = new Audio.WaveAudioConcatenator(outputFolder, combinedBaseName, outputMode, maxSplitFileSizeBytes);
            }

            using (concatenator)
            {
                foreach (var conversationGroup in visibleLines
                             .GroupBy(line => line.Convo, StringComparer.OrdinalIgnoreCase))
                {
                    if (_isClosing)
                    {
                        break;
                    }

                    if (conversationGroup.Key == null || !conversations.TryGetValue(conversationGroup.Key, out var conversation))
                    {
                        continue;
                    }

                    string explicitNonModPath = null;
                    resolvedNonModPackagePaths?.TryGetValue(conversationGroup.Key, out explicitNonModPath);

                    using var conversationContext = TryCreateConversationLoadContextForExtraction(
                        conversation, targetGame, rootPath, fileListSnapshot, contentDirSnapshot, filePathIndexSnapshot,
                        skipMods, explicitNonModPath);
                    if (conversationContext == null)
                    {
                        continue;
                    }

                    var convoData = conversationContext.ConversationData;
                    convoData.LoadConversation(TLKManagerWPF.GlobalFindStrRefbyID, true);

                    int extractedForConversation = 0;
                    foreach (var speakerGroup in conversationGroup
                                 .GroupBy(line => GetSpeakerExtractionLabel(line), StringComparer.CurrentCultureIgnoreCase))
                    {
                        var matchingNodes = speakerGroup
                            .SelectMany(line => FindMatchingDialogueNodes(convoData, line))
                            .DistinctBy(node => (node.IsReply, node.NodeCount, node.LineStrRef))
                            .ToList();

                        if (matchingNodes.Count == 0)
                        {
                            continue;
                        }

                        string convoName = SanitizePathSegment(conversationGroup.Key);
                        var convoFolder = singleFolder || concatenator != null ? outputFolder : Path.Combine(outputFolder, convoName);

                        extractedForConversation += DialogueEditorWindow.ExtractAudioFilesForSpeaker(
                            matchingNodes,
                            speakerGroup.Key,
                            includeText,
                            extractMale,
                            extractFemale,
                            convoFolder,
                            singleFolder ? $"{convoName}_" : null,
                            convoData.Export.FileRef,
                            game1Extractor,
                            applyEffects,
                            extractedAudioNames,
                            () => duplicatesSkipped++,
                            concatenator,
                            afcPathResolver);
                    }

                    if (extractedForConversation > 0)
                    {
                        conversationsProcessed++;
                        audioFilesExtracted += extractedForConversation;
                    }

                    int convCount = conversationsProcessed;
                    int fileCount = audioFilesExtracted;
                    if (!_isClosing)
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (!_isClosing)
                            {
                                string countLabel = concatenator == null ? $"Audio files: {fileCount}" : $"Audio clips combined: {fileCount}";
                                BusyText = $"Extracting audio...\nConversations: {convCount}\n{countLabel}";
                            }
                        });
                    }
                }

                concatenator?.Complete();
                int outputFilesWritten = concatenator != null ? concatenator.OutputFiles.Count : audioFilesExtracted;
                return (conversationsProcessed, audioFilesExtracted, duplicatesSkipped, outputFilesWritten);
            }
        }

        private ConversationLoadContext TryCreateConversationLoadContextForExtraction(
            Conversation conversation,
            MEGame targetGame,
            string rootPath,
            FileNameDirKeyPair[] fileListSnapshot,
            string[] contentDirSnapshot,
            Dictionary<int, string> filePathIndexSnapshot,
            bool skipMods = false,
            string explicitNonModPath = null)
        {
            if (conversation == null)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(explicitNonModPath) && File.Exists(explicitNonModPath))
            {
                string fileName = TryGetConversationFileName(conversation, fileListSnapshot) ?? Path.GetFileName(explicitNonModPath);
                if (TryOpenPackageFilePath(explicitNonModPath, fileName, out var explicitPackage)
                    && TryResolveConversationExport(explicitPackage, conversation, out var explicitExport))
                {
                    return new ConversationLoadContext(new ConversationExtended(explicitExport), explicitPackage);
                }

                explicitPackage?.Dispose();
            }

            if (TryOpenConversationPackageOffThread(conversation, targetGame, rootPath, fileListSnapshot, contentDirSnapshot, filePathIndexSnapshot, skipMods, out var conversationPackage)
                && TryResolveConversationExport(conversationPackage, conversation, out var conversationExport))
            {
                return new ConversationLoadContext(new ConversationExtended(conversationExport), conversationPackage);
            }

            conversationPackage?.Dispose();

            if (!skipMods && TryResolveConversationExportFromStartConversation(conversation, out var resolvedConversationExport, out var startConversationPackage, out var packageCache))
            {
                return new ConversationLoadContext(new ConversationExtended(resolvedConversationExport), startConversationPackage, packageCache);
            }

            return null;
        }

        private static bool TryOpenConversationPackageOffThread(
            Conversation conversation,
            MEGame targetGame,
            string rootPath,
            FileNameDirKeyPair[] fileListSnapshot,
            string[] contentDirSnapshot,
            Dictionary<int, string> filePathIndexSnapshot,
            bool skipMods,
            out IMEPackage package)
        {
            package = null;
            int fileKey = conversation.ConvFile.FileKey;
            if (fileKey < 0 || fileKey >= fileListSnapshot.Length)
            {
                return false;
            }

            var (fileName, directoryKey) = fileListSnapshot[fileKey];
            if (directoryKey < 0 || directoryKey >= contentDirSnapshot.Length)
            {
                return false;
            }

            string contentDir = contentDirSnapshot[directoryKey];
            if (skipMods && IsModContentDir(contentDir, targetGame))
            {
                return false;
            }

            string filePath = null;
            if (filePathIndexSnapshot is not null && filePathIndexSnapshot.TryGetValue(fileKey, out string indexed) && File.Exists(indexed))
            {
                filePath = indexed;
            }
            else if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
            {
                filePath = PlotReferenceLauncher.ResolveFilePath(targetGame, fileName, contentDir, out _, _ => rootPath)
                           ?? FindContentDirectoryFilePath(rootPath, fileName, contentDir);
            }

            if (string.IsNullOrWhiteSpace(filePath) || (skipMods && IsModDlcPath(filePath, targetGame)))
            {
                return false;
            }

            return TryOpenPackageFilePath(filePath, fileName, out package);
        }

        private static bool TryOpenPackageFilePath(string filePath, string fileName, out IMEPackage package)
        {
            package = null;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            if (string.Equals(Path.GetFileName(filePath), "Default.sfar", StringComparison.OrdinalIgnoreCase))
            {
                var dlp = new DLCPackage(filePath);
                int dlpFile = dlp.FindFileEntry(fileName);
                if (dlpFile != -1)
                {
                    package = MEPackageHandler.OpenMEPackageFromStream(dlp.DecompressEntry(dlpFile), fileName);
                }
            }
            else
            {
                package = MEPackageHandler.OpenMEPackage(filePath);
            }

            return package != null;
        }

        private IEnumerable<DialogueNodeExtended> FindMatchingDialogueNodes(ConversationExtended convoData, ConvoLine line)
        {
            if (line == null)
            {
                return Array.Empty<DialogueNodeExtended>();
            }

            if (string.Equals(line.Speaker, "Shepard", StringComparison.OrdinalIgnoreCase))
            {
                return convoData.ReplyList.Where(node => node.LineStrRef == line.StrRef);
            }

            if (string.Equals(line.Speaker, "Owner", StringComparison.OrdinalIgnoreCase))
            {
                return convoData.EntryList.Where(node => node.LineStrRef == line.StrRef
                    && string.Equals(node.SpeakerTag?.SpeakerName, "owner", StringComparison.OrdinalIgnoreCase));
            }

            return convoData.EntryList.Where(node => node.LineStrRef == line.StrRef
                && string.Equals(node.SpeakerTag?.SpeakerName, line.Speaker, StringComparison.OrdinalIgnoreCase));
        }

        private string GetSpeakerExtractionLabel(ConvoLine line) => GetSpeakerFilterValue(line) ?? line?.Speaker ?? "speaker";

        private ConversationLoadContext TryCreateConversationLoadContext(Conversation conversation)
        {
            if (conversation == null)
            {
                return null;
            }

            if (TryOpenConversationPackage(conversation, out var conversationPackage)
                && TryResolveConversationExport(conversationPackage, conversation, out var conversationExport))
            {
                return new ConversationLoadContext(new ConversationExtended(conversationExport), conversationPackage);
            }

            conversationPackage?.Dispose();

            if (TryResolveConversationExportFromStartConversation(conversation, out var resolvedConversationExport, out var startConversationPackage, out var packageCache))
            {
                return new ConversationLoadContext(new ConversationExtended(resolvedConversationExport), startConversationPackage, packageCache);
            }

            startConversationPackage?.Dispose();
            packageCache?.Dispose();
            return null;
        }

        private bool TryResolveConversationExport(IMEPackage package, Conversation conversation, out ExportEntry conversationExport)
        {
            conversationExport = null;
            if (package == null || conversation == null)
            {
                return false;
            }

            if (conversation.ConvFile.UIndex > 0
                && package.TryGetUExport(conversation.ConvFile.UIndex, out var indexedExport)
                && IsMatchingConversationExport(indexedExport, conversation.ConvName))
            {
                conversationExport = indexedExport;
                return true;
            }

            conversationExport = package.Exports.FirstOrDefault(export => IsMatchingConversationExport(export, conversation.ConvName));
            return conversationExport != null;
        }

        private bool TryResolveConversationExportFromStartConversation(Conversation conversation, out ExportEntry conversationExport, out IMEPackage startConversationPackage, out PackageCache packageCache)
        {
            conversationExport = null;
            startConversationPackage = null;
            packageCache = null;

            if (conversation == null || string.IsNullOrWhiteSpace(conversation.PackageName) || conversation.ConversationExportIndex <= 0)
            {
                return false;
            }

            startConversationPackage = OpenOwnerResolverPackage(conversation.PackageName);
            if (startConversationPackage == null
                || !startConversationPackage.TryGetUExport(conversation.ConversationExportIndex, out var startConversationExport))
            {
                return false;
            }

            var conversationRef = startConversationExport.GetProperty<ObjectProperty>("Conv");
            if (conversationRef == null || conversationRef.Value == 0)
            {
                return false;
            }

            if (conversationRef.Value > 0
                && startConversationPackage.TryGetUExport(conversationRef.Value, out var localConversationExport)
                && IsMatchingConversationExport(localConversationExport, conversation.ConvName))
            {
                conversationExport = localConversationExport;
                return true;
            }

            packageCache = new PackageCache();
            conversationExport = ResolveToExport(startConversationPackage, conversationRef.Value, packageCache);
            if (!IsMatchingConversationExport(conversationExport, conversation.ConvName))
            {
                conversationExport = null;
                return false;
            }

            return true;
        }

        private static bool IsMatchingConversationExport(ExportEntry export, string conversationName)
        {
            return export?.ClassName == "BioConversation"
                && string.Equals(export.ObjectName.Instanced, conversationName, StringComparison.OrdinalIgnoreCase);
        }

        private bool TryOpenConversationPackage(Conversation conversation, out IMEPackage package)
        {
            package = null;
            if (conversation == null || conversation.ConvFile.FileKey < 0 || conversation.ConvFile.FileKey >= CurrentDataBase.FileList.Count)
            {
                return false;
            }

            var (fileName, directoryKey) = CurrentDataBase.FileList[conversation.ConvFile.FileKey];
            var contentDir = CurrentDataBase.ContentDir[directoryKey];
            var filePath = GetFilePath(fileName, contentDir);
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return false;
            }

            package = fetchPackage(filePath, conversation.ConvFile.FileKey, fileName);
            return package != null;
        }

        private IMEPackage OpenConversationPackage(Conversation conversation)
        {
            if (conversation == null || conversation.ConvFile.FileKey < 0 || conversation.ConvFile.FileKey >= CurrentDataBase.FileList.Count)
            {
                return null;
            }

            var (fileName, _) = CurrentDataBase.FileList[conversation.ConvFile.FileKey];
            return OpenOwnerResolverPackage(fileName);
        }

        private static string SanitizePathSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "Conversation";
            }

            foreach (char invalidChar in Path.GetInvalidFileNameChars())
            {
                value = value.Replace(invalidChar, '_');
            }

            return value;
        }

        private void ToggleRenderMesh()
        {
            if (btn_MeshRenderToggle.IsChecked != true || currentView != 3
                || lstbx_Meshes.SelectedItem is not MeshRecord { Usages.Count: > 0 } selecteditem)
            {
                MeshRendererTab_MeshRenderer?.UnloadExport();
                meshPcc?.Dispose();
                meshPcc = null;
                return;
            }

            string rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);
            if (rootPath == null)
            {
                MessageBox.Show($"{CurrentGame} has not been found. Please check your Legendary Explorer settings");
                return;
            }

            if (meshPcc != null) //unload existing file
            {
                MeshRendererTab_MeshRenderer?.UnloadExport();
                meshPcc.Dispose();
                meshPcc = null;
            }

            var filekey = selecteditem.Usages[0].FileKey;
            var uexpIdx = selecteditem.Usages[0].UIndex;
            string resolvedPath = GetFilePath(filekey);
            if (resolvedPath != null)
            {
                var pcc = fetchPackage(resolvedPath, filekey, null);
                if (pcc != null)
                {
                    if (pcc.TryGetUExport(uexpIdx, out var meshExp) && meshExp.ObjectName == selecteditem.MeshName)
                    {
                        meshPcc = pcc;
                        EnsureMeshRendererControl()?.LoadExport(meshExp);
                        return;
                    }
                    pcc.Dispose();
                }
            }

            var (filename, dirKey) = CurrentDataBase.FileList[filekey];
            var cdir = CurrentDataBase.ContentDir[dirKey];
            string searchPattern = $"{filename}.*";
            var files = Directory.GetFiles(rootPath, searchPattern, SearchOption.AllDirectories);
            if (files.IsEmpty())
            {
                MessageBox.Show($"File {filename} not found.");
                return;
            }

            foreach (var filePath in files) //handle cases of mods/dlc having same file.
            {
                if (!ContentDirectoryMatchesPath(filePath, cdir))
                {
                    continue;
                }
                var candidatePcc = MEPackageHandler.OpenMEPackage(filePath);
                if (candidatePcc.TryGetUExport(uexpIdx, out var meshExp) && meshExp.ObjectName == selecteditem.MeshName)
                {
                    meshPcc = candidatePcc;
                    EnsureMeshRendererControl()?.LoadExport(meshExp);
                    break;
                }
                candidatePcc.Dispose();
            }
        }

        private void AnimPreview_ResourcesCreated(object sender, EventArgs e)
        {
            if (!_isClosing && currentView == 5 && btn_AnimPreviewToggle.IsChecked == true && lstbx_Anims.SelectedIndex >= 0)
            {
                ToggleRenderAnimation();
            }
        }

        private void StopAmbPerfPlayback()
        {
            if (AnimPreviewControl != null)
            {
                AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;
            }
            _ambPerfVersion++;
            _ambPerfAnimQueue = null;
            _ambPerfAnimIndex = 0;
            _ambPerfZeroDurationSteps = 0;
        }

        private void TearDownAnimationPreview()
        {
            StopAmbPerfPlayback();
            AnimPreviewControl?.Clear();
            animPcc?.Dispose();
            animPcc = null;
            _animPreviewPackageCache.ReleasePackages();
            _animPreviewMeshPackageCache.ReleasePackages();
        }

        private bool IsAnimPreviewViewportReady() =>
            AnimPreviewControl?.SceneViewer?.Context is { IsReady: true };

        private string GetAnimPreviewErrorText() =>
            (AnimPreviewControl?.SceneViewer?.Context as LegendaryExplorer.Tools.LevelEditor.Scene3D.MeshRenderContext)?.ErrorText;

        private void ToggleRenderAnimation()
        {
            bool showAnim = btn_AnimPreviewToggle.IsChecked == true
                && lstbx_Anims.SelectedIndex >= 0
                && currentView == 5;

            if (!showAnim)
            {
                TearDownAnimationPreview();
                return;
            }

            if (!IsAnimPreviewViewportReady())
            {
                return;
            }

            StopAmbPerfPlayback();
            animPcc?.Dispose();
            animPcc = null;
            _animPreviewPackageCache.ReleasePackages();

            if (lstbx_Anims.SelectedItem is not AnimationRecord anim || !anim.Usages.Any())
            {
                AnimPreviewControl.ClearAnimation();
                return;
            }

            ExportEntry animExp = null;
            if (anim.IsAmbPerf && TryOpenAmbientLeAnimationPackage(anim, out var ambientLePackage, out var ambientLeExport))
            {
                animPcc = ambientLePackage;
                animExp = ambientLeExport;
            }
            else
            {
                // Find the first usage that resolves to a readable package and valid export;
                // skips over uninstalled mods or unreadable files without crashing.
                foreach (var (fileListIndex, animUIndex, _) in anim.Usages)
                {
                    string filePath = GetFilePath(fileListIndex);
                    if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                    {
                        continue;
                    }

                    IMEPackage candidate = null;
                    try
                    {
                        candidate = MEPackageHandler.OpenMEPackage(filePath);
                        if (candidate.IsUExport(animUIndex))
                        {
                            animPcc = candidate;
                            animExp = candidate.GetUExport(animUIndex);
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Could not open animation package '{filePath}': {ex.Message}");
                    }
                    finally
                    {
                        if (!ReferenceEquals(candidate, animPcc))
                        {
                            candidate?.Dispose();
                        }
                    }
                }
            }

            if (animExp == null)
            {
                AnimPreviewControl.ClearAnimation();
                return;
            }

            // Only load skeletal meshes if the preview actor isn't already loaded; switching between
            // animations in the list should reuse the loaded Body/Head/Hair and preserve camera framing.
            if (AnimPreviewControl.CurrentMesh == null)
            {
                LoadSkeletalMeshForAnimPreview();
            }

            if (AnimPreviewControl.CurrentMesh == null)
            {
                return;
            }

            if (anim.IsAmbPerf)
            {
                _ambPerfAnimQueue = BuildAmbPerfStepSequence(animExp, _animPreviewPackageCache);
                _ambPerfAnimIndex = 0;
                _ambPerfZeroDurationSteps = 0;

                if (_ambPerfAnimQueue.Count == 0)
                {
                    AnimPreviewControl.ClearAnimation();
                    return;
                }

                AmbPerfStep firstStep = _ambPerfAnimQueue[0];
                if (_ambPerfAnimQueue.Count == 1)
                {
                    AnimPreviewControl.LoadAnimSequence(firstStep.AnimExport);
                }
                else
                {
                    AnimPreviewControl.LoadAnimSequenceNonLooping(firstStep.AnimExport);
                }

                if (!string.IsNullOrEmpty(GetAnimPreviewErrorText()))
                {
                    return;
                }

                AnimPreviewControl.Play();
                if (_ambPerfAnimQueue.Count > 1)
                {
                    AnimPreviewControl.AnimationCompleted += OnAmbPerfStepCompleted;
                }
            }
            else
            {
                AnimPreviewControl.LoadAnimSequence(animExp);
                if (string.IsNullOrEmpty(GetAnimPreviewErrorText()))
                {
                    AnimPreviewControl.Play();
                }
            }
        }

        private void ToggleGesturePreview()
        {
            if (btn_GesturePreviewToggle.IsChecked != true
                || currentView != 13
                || lstbx_GestureTracks.SelectedItem is not GestureTrackRecord track)
            {
                UnloadGesturePreview();
                return;
            }

            foreach (var usage in track.Usages)
            {
                string filePath = null;
                IMEPackage package = null;
                try
                {
                    filePath = GetFilePath(usage.FileKey);
                    if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                    {
                        continue;
                    }

                    package = MEPackageHandler.OpenMEPackage(filePath);
                    if (!package.IsUExport(usage.UIndex))
                    {
                        continue;
                    }

                    var gestureTrack = package.GetUExport(usage.UIndex);
                    GesturePreviewExportLoader gesturePreview = EnsureGesturePreviewControl();
                    if (gesturePreview is null || !gesturePreview.CanParse(gestureTrack))
                    {
                        continue;
                    }

                    // Load directly without calling UnloadExport() first so GesturePreviewExportLoader
                    // reuses already-loaded Body/Head/Hair meshes across track switches in the same game.
                    IMEPackage previousPackage = gesturePreviewPcc;
                    gesturePreviewPcc = package;
                    gesturePreview.LoadExport(gestureTrack);
                    previousPackage?.Dispose();
                    return;
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"Could not load gesture preview from {filePath}: {exception.Message}");
                }
                finally
                {
                    if (!ReferenceEquals(package, gesturePreviewPcc))
                    {
                        package?.Dispose();
                    }
                }
            }

            UnloadGesturePreview();
        }

        private void UnloadGesturePreview()
        {
            GesturePreviewControl?.UnloadExport();
            gesturePreviewPcc?.Dispose();
            gesturePreviewPcc = null;
        }

        private static bool TryOpenAmbientLeAnimationPackage(AnimationRecord anim, out IMEPackage package, out ExportEntry animationExport)
        {
            package = null;
            animationExport = null;

            var ambientLePackagePath = GetAmbientLePackagePath();
            if (string.IsNullOrWhiteSpace(ambientLePackagePath))
            {
                return false;
            }

            try
            {
                package = MEPackageHandler.OpenMEPackage(ambientLePackagePath);
                animationExport = package.Exports.FirstOrDefault(export =>
                    export.ClassName == "SFXAmbPerfGameData"
                    && string.Equals(export.ObjectName.Instanced, anim.AnimSequence, StringComparison.OrdinalIgnoreCase));

                if (animationExport != null)
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not open AmbientLE package '{ambientLePackagePath}': {ex.Message}");
            }

            package?.Dispose();
            package = null;
            return false;
        }

        private static string GetAmbientLePackagePath()
        {
            var currentDirectory = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (currentDirectory != null)
            {
                var candidatePath = Path.Combine(currentDirectory.FullName, AmbientLeFolderName, AmbientLePackageName);
                if (File.Exists(candidatePath))
                {
                    return candidatePath;
                }

                currentDirectory = currentDirectory.Parent;
            }

            return null;
        }

        private void RestoreAmbPerfMasterPccAsync()
        {
            string savedPath = Settings.AssetDB_AmbPerfMasterPccPath;
            if (string.IsNullOrEmpty(savedPath) || !File.Exists(savedPath))
            {
                _ambPerfLoadVersion++;
                _ambPerfMasterPcc?.Dispose();
                _ambPerfMasterPcc = null;
                AmbPerfMasterPccPath = null;
                return;
            }

            if (_ambPerfMasterPcc != null && string.Equals(AmbPerfMasterPccPath, savedPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _ambPerfMasterPcc?.Dispose();
            _ambPerfMasterPcc = null;
            AmbPerfMasterPccPath = savedPath;
            int version = ++_ambPerfLoadVersion;

            Task.Run(() =>
            {
                try
                {
                    return MEPackageHandler.OpenMEPackage(savedPath);
                }
                catch
                {
                    return null;
                }
            }).ContinueWithOnUIThread(task =>
            {
                IMEPackage opened = task.IsCompletedSuccessfully ? task.Result : null;
                if (_isClosing || version != _ambPerfLoadVersion)
                {
                    opened?.Dispose();
                    return;
                }

                if (opened != null)
                {
                    _ambPerfMasterPcc?.Dispose();
                    _ambPerfMasterPcc = opened;
                }
                else
                {
                    _ambPerfMasterPcc = null;
                    AmbPerfMasterPccPath = null;
                    Settings.AssetDB_AmbPerfMasterPccPath = "";
                }
            });
        }

        private void BrowseAmbPerfMasterPcc()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Master PCC for Ambient Performances",
                Filter = "Package files (*.pcc;*.sfm;*.upk;*.u)|*.pcc;*.sfm;*.upk;*.u|All files (*.*)|*.*"
            };

            string rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);
            if (rootPath != null && Directory.Exists(rootPath))
            {
                dlg.InitialDirectory = rootPath;
            }

            if (DirectoryMemory.ShowDialog(dlg) == true)
            {
                // Dispose previous master PCC if any
                _ambPerfMasterPcc?.Dispose();
                _ambPerfMasterPcc = null;

                try
                {
                    _ambPerfMasterPcc = MEPackageHandler.OpenMEPackage(dlg.FileName);
                    AmbPerfMasterPccPath = dlg.FileName;
                    Settings.AssetDB_AmbPerfMasterPccPath = dlg.FileName;

                    // Re-render if currently previewing an ambient performance
                    if (btn_AnimPreviewToggle.IsChecked == true
                        && lstbx_Anims.SelectedIndex >= 0
                        && lstbx_Anims.SelectedItem is AnimationRecord { IsAmbPerf: true })
                    {
                        ToggleRenderAnimation();
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to open package: {ex.Message}");
                    _ambPerfMasterPcc = null;
                    AmbPerfMasterPccPath = null;
                    Settings.AssetDB_AmbPerfMasterPccPath = "";
                }
            }
        }

        private void ClearAmbPerfMasterPcc()
        {
            _ambPerfMasterPcc?.Dispose();
            _ambPerfMasterPcc = null;
            AmbPerfMasterPccPath = null;
            Settings.AssetDB_AmbPerfMasterPccPath = "";

            // Re-render if currently previewing an ambient performance
            if (btn_AnimPreviewToggle.IsChecked == true
                && lstbx_Anims.SelectedIndex >= 0
                && lstbx_Anims.SelectedItem is AnimationRecord { IsAmbPerf: true })
            {
                ToggleRenderAnimation();
            }
        }

        /// <summary>
        /// Called when a non-looping ambient performance animation step reaches its end.
        /// Crossfades into the next step in the pose graph sequence.
        /// </summary>
        private void OnAmbPerfStepCompleted()
        {
            if (_isClosing || _ambPerfAnimQueue == null || _ambPerfAnimQueue.Count <= 1) return;

            // Immediately unsubscribe to prevent re-entry
            AnimPreviewControl.AnimationCompleted -= OnAmbPerfStepCompleted;

            _ambPerfAnimIndex = (_ambPerfAnimIndex + 1) % _ambPerfAnimQueue.Count;
            var expectedVersion = _ambPerfVersion;
            _ = Dispatcher.InvokeAsync(() =>
            {
                // Discard if the user switched to a different animation or tore down the preview while this was queued
                if (_isClosing || currentView != 5 || btn_AnimPreviewToggle.IsChecked != true
                    || _ambPerfVersion != expectedVersion || _ambPerfAnimQueue == null || _ambPerfAnimIndex >= _ambPerfAnimQueue.Count)
                {
                    return;
                }

                AmbPerfStep step = _ambPerfAnimQueue[_ambPerfAnimIndex];
                float stepLength = step.AnimExport.GetProperty<FloatProperty>("SequenceLength")?.Value ?? 0f;
                if (stepLength <= 0f)
                {
                    _ambPerfZeroDurationSteps++;
                    if (_ambPerfZeroDurationSteps >= _ambPerfAnimQueue.Count)
                    {
                        AnimPreviewControl.Pause();
                        return;
                    }
                }
                else
                {
                    _ambPerfZeroDurationSteps = 0;
                }

                if (step.BlendInTime > 0f)
                {
                    AnimPreviewControl.CrossfadeToAnimSequence(step.AnimExport, step.BlendInTime);
                }
                else
                {
                    AnimPreviewControl.LoadAnimSequenceNonLooping(step.AnimExport);
                    AnimPreviewControl.Play();
                }

                if (string.IsNullOrEmpty(GetAnimPreviewErrorText()))
                {
                    AnimPreviewControl.AnimationCompleted += OnAmbPerfStepCompleted;
                }
            });
        }

        private static List<AmbPerfStep> BuildAmbPerfStepSequence(ExportEntry ambPerfExport, PackageCache cache) =>
            AmbPerfSequenceHelper.BuildStepSequence(ambPerfExport, cache);

        private static ExportEntry ResolveToExport(IMEPackage pkg, int uIndex, PackageCache cache) =>
            AmbPerfSequenceHelper.ResolveToExport(pkg, uIndex, cache);

        private void AnimPreview_SelectMesh_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string componentName }
                || !Enum.TryParse(componentName, out PreviewActorModelComponent component)) return;
            _selectedAnimPreviewMeshes.TryGetValue(component, out MeshRecord current);
            MeshRecord selected = PreviewActorModelDefaults.SelectMesh(this, _animPreviewMeshes, component, current?.MeshName,
                PreviewActorModelDefaults.CreateMeshPreviewResolver(_animPreviewMeshes, CurrentDataBase, GetFilePath));
            if (selected is null) return;
            _selectedAnimPreviewMeshes[component] = selected;
            GetAnimPreviewMeshTextBox(component).Text = selected.MeshName;
            if (btn_AnimPreviewToggle.IsChecked == true && currentView == 5 && IsAnimPreviewViewportReady())
            {
                LoadSkeletalMeshForAnimPreview(component, false);
                if (component == PreviewActorModelComponent.Body && lstbx_Anims.SelectedIndex >= 0)
                {
                    ToggleRenderAnimation();
                }
            }
        }

        private void LoadSkeletalMeshForAnimPreview(bool baseGameOnly = false)
        {
            if (!IsAnimPreviewViewportReady()) return;

            foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
            {
                LoadSkeletalMeshForAnimPreview(component, baseGameOnly);
            }
        }

        private void LoadSkeletalMeshForAnimPreview(PreviewActorModelComponent component, bool baseGameOnly)
        {
            if (!IsAnimPreviewViewportReady()) return;

            if (_selectedAnimPreviewMeshes.TryGetValue(component, out MeshRecord meshRecord))
            {
                if (meshRecord is null || PreviewActorModelDefaults.IsNone(meshRecord))
                {
                    AnimPreviewControl.ClearSkeletalMesh(component);
                    return;
                }
                if (!meshRecord.Usages.Any())
                {
                    AnimPreviewControl.ClearSkeletalMesh(component);
                    return;
                }

                // Find the first usage that resolves to a readable package and valid SkeletalMesh export.
                // Keep the package cached while the preview uses it so co-located Body/Head/Hair open
                // the PCC once and In-Game Shaders never read from a disposed package.
                foreach (var (fileKey, uIndex, _) in PreviewActorModelDefaults.GetUsages(meshRecord, CurrentDataBase, baseGameOnly))
                {
                    string filePath = GetFilePath(fileKey);
                    if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                    {
                        continue;
                    }

                    try
                    {
                        IMEPackage meshPackage = _animPreviewMeshPackageCache.GetCachedPackage(filePath, true);
                        if (meshPackage != null && meshPackage.TryGetUExport(uIndex, out ExportEntry meshExport)
                            && meshExport.ClassName == "SkeletalMesh")
                        {
                            AnimPreviewControl.LoadSkeletalMesh(component, meshExport);
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Could not load animation preview mesh '{meshRecord.MeshName}' from '{filePath}': {ex.Message}");
                    }
                }

                // No resolvable usage found; clear this component slot.
                AnimPreviewControl.ClearSkeletalMesh(component);
            }
        }

        private TextBox GetAnimPreviewMeshTextBox(PreviewActorModelComponent component) => component switch
        {
            PreviewActorModelComponent.Body => txt_AnimPreviewMesh,
            PreviewActorModelComponent.Head => txt_AnimPreviewHeadMesh,
            PreviewActorModelComponent.Hair => txt_AnimPreviewHairMesh,
            _ => throw new ArgumentOutOfRangeException(nameof(component))
        };

        private void SetAnimPreviewMeshItems(IReadOnlyList<MeshRecord> meshes)
        {
            _animPreviewMeshes = meshes.ToList();
            _selectedAnimPreviewMeshes.Clear();
        }

        private void ResetAnimPreviewModels_Click(object sender, RoutedEventArgs e)
        {
            ResetAnimPreviewModels(reloadActivePreview: true);
        }

        private void ResetAnimPreviewModels(bool reloadActivePreview = true)
        {
            IReadOnlyList<MeshRecord> meshes = _animPreviewMeshes.Count > 0
                ? _animPreviewMeshes
                : CurrentDataBase.Meshes.Where(mesh => mesh.IsSkeleton).ToList();
            foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
            {
                MeshRecord mesh = PreviewActorModelDefaults.FindDefaultMesh(meshes, CurrentDataBase, component, CurrentGame);
                _selectedAnimPreviewMeshes[component] = mesh;
                GetAnimPreviewMeshTextBox(component).Text = mesh?.MeshName ?? PreviewActorModelDefaults.NoneMeshName;
            }

            if (reloadActivePreview && btn_AnimPreviewToggle.IsChecked == true && currentView == 5 && IsAnimPreviewViewportReady())
            {
                AnimPreviewControl.Clear();
                _animPreviewMeshPackageCache.ReleasePackages();
                LoadSkeletalMeshForAnimPreview(baseGameOnly: false);
                if (lstbx_Anims.SelectedIndex >= 0)
                {
                    ToggleRenderAnimation();
                }
            }
        }

        private void VfxPreview_SelectMesh_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string componentName }
                || !Enum.TryParse(componentName, out PreviewActorModelComponent component)) return;
            _selectedVfxPreviewMeshes.TryGetValue(component, out MeshRecord current);
            MeshRecord selected = PreviewActorModelDefaults.SelectMesh(this, _vfxPreviewMeshes, component, current?.MeshName);
            if (selected is null) return;
            _selectedVfxPreviewMeshes[component] = selected;
            GetVfxPreviewMeshTextBox(component).Text = selected.MeshName;
            LoadSkeletalMeshForVfxPreview(component, false);
        }

        private void LoadSkeletalMeshForVfxPreview(PreviewActorModelComponent component, bool baseGameOnly, bool allowDeferred = true)
        {
            if (!VfxPreview.RenderContext.IsReady)
            {
                if (allowDeferred)
                {
                    Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,
                        () => LoadSkeletalMeshForVfxPreview(component, baseGameOnly, false));
                }
                return;
            }
            if (!_selectedVfxPreviewMeshes.TryGetValue(component, out MeshRecord meshRecord))
            {
                ClearVfxActorMeshAndPackage(component);
                return;
            }
            if (PreviewActorModelDefaults.IsNone(meshRecord))
            {
                ClearVfxActorMeshAndPackage(component);
                return;
            }

            string filePath = null;
            int uIndex = 0;
            foreach (var (fileKey, usageUIndex, _) in PreviewActorModelDefaults.GetUsages(
                         meshRecord, CurrentDataBase, baseGameOnly))
            {
                filePath = GetFilePath(fileKey);
                if (filePath is not null)
                {
                    uIndex = usageUIndex;
                    break;
                }
            }
            if (filePath is null)
            {
                ClearVfxActorMeshAndPackage(component);
                return;
            }

            IMEPackage meshPackage = MEPackageHandler.OpenMEPackage(filePath);
            if (meshPackage.TryGetUExport(uIndex, out ExportEntry meshExport))
            {
                // Keep the actor package open while its skeletal mesh & materials remain referenced by
                // VfxPreviewRenderContext (needed for Rvr material effect overrides and Clear actor effects).
                if (_vfxPreviewActorPackages.Remove(component, out IMEPackage previousPackage))
                {
                    previousPackage.Dispose();
                }
                _vfxPreviewActorPackages[component] = meshPackage;
                VfxPreview.LoadActorMesh(component, meshExport);
            }
            else
            {
                meshPackage.Dispose();
                ClearVfxActorMeshAndPackage(component);
            }
        }

        private void ClearVfxActorMeshAndPackage(PreviewActorModelComponent component)
        {
            VfxPreview.ClearActorMesh(component);
            if (component == PreviewActorModelComponent.Body)
            {
                DisposeVfxPreviewActorPackages();
            }
            else if (_vfxPreviewActorPackages.Remove(component, out IMEPackage previousPackage))
            {
                previousPackage.Dispose();
            }
        }

        private void DisposeVfxPreviewActorPackages()
        {
            foreach (IMEPackage package in _vfxPreviewActorPackages.Values)
            {
                package?.Dispose();
            }
            _vfxPreviewActorPackages.Clear();
        }

        private TextBox GetVfxPreviewMeshTextBox(PreviewActorModelComponent component) => component switch
        {
            PreviewActorModelComponent.Body => txt_VfxPreviewBodyMesh,
            PreviewActorModelComponent.Head => txt_VfxPreviewHeadMesh,
            PreviewActorModelComponent.Hair => txt_VfxPreviewHairMesh,
            _ => throw new ArgumentOutOfRangeException(nameof(component))
        };

        private void ResetVfxPreviewModels_Click(object sender, RoutedEventArgs e) => ResetVfxPreviewModels();

        private void ResetVfxPreviewModels()
        {
            foreach (PreviewActorModelComponent component in Enum.GetValues<PreviewActorModelComponent>())
            {
                MeshRecord mesh = PreviewActorModelDefaults.FindDefaultMesh(
                    _vfxPreviewMeshes, CurrentDataBase, component, CurrentGame);
                if (mesh is null && component == PreviewActorModelComponent.Body)
                {
                    mesh = _vfxPreviewMeshes.FirstOrDefault(candidate =>
                               PreviewActorModelDefaults.GetUsages(candidate, CurrentDataBase, true).Any())
                           ?? _vfxPreviewMeshes.FirstOrDefault();
                }
                if (mesh is null && component is not PreviewActorModelComponent.Body)
                {
                    mesh = new MeshRecord(PreviewActorModelDefaults.NoneMeshName, false, false, 0);
                }
                _selectedVfxPreviewMeshes[component] = mesh;
                GetVfxPreviewMeshTextBox(component).Text = mesh?.MeshName ?? PreviewActorModelDefaults.NoneMeshName;
                if (mesh is not null)
                {
                    bool hasBaseGameUsage = PreviewActorModelDefaults.GetUsages(
                        mesh, CurrentDataBase, true).Any();
                    LoadSkeletalMeshForVfxPreview(component, hasBaseGameUsage);
                }
                else
                {
                    ClearVfxActorMeshAndPackage(component);
                }
            }
        }

        private void ToggleRenderTexture()
        {
            if (_isClosing)
            {
                return;
            }

            EmbeddedTextureViewerTab_EmbeddedTextureViewer?.UnloadExport();
            BIKExternalExportLoaderTab_BIKExternalExportLoader?.UnloadExport();
            if (EmbeddedTextureViewerHost != null) EmbeddedTextureViewerHost.Visibility = Visibility.Visible;
            if (BIKExternalExportLoaderHost != null) BIKExternalExportLoaderHost.Visibility = Visibility.Collapsed;
            textPcc?.Dispose();
            textPcc = null;
            textPccStream?.Dispose();
            textPccStream = null;

            if (btn_TextRenderToggle.IsChecked != true || currentView != 4 ||
                lstbx_Textures.SelectedItem is not TextureRecord { Usages.Count: > 0 } selecteditem)
                return;

            var (filekey, uIndex, _, _) = selecteditem.Usages[0];
            bool isCube = selecteditem.CFormat == "TextureCube";
            var (filename, dirKey) = CurrentDataBase.FileList[filekey];
            string rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);
            var cdir = CurrentDataBase.ContentDir[dirKey];
            if (rootPath == null)
            {
                MessageBox.Show($"{CurrentGame} has not been found. Please check your Legendary Explorer settings");
                return;
            }

            IEnumerable<string> candidatePaths;
            string fastPath = GetFilePath(filekey);
            if (fastPath != null && !fastPath.EndsWith(".sfar", StringComparison.OrdinalIgnoreCase))
            {
                candidatePaths = [fastPath];
            }
            else
            {
                var foundFiles = Directory.GetFiles(rootPath, $"{filename}.*", SearchOption.AllDirectories);
                if (foundFiles.IsEmpty())
                {
                    MessageBox.Show($"File {filename} not found.");
                    return;
                }
                candidatePaths = foundFiles.Where(fp => ContentDirectoryMatchesPath(fp, cdir));
            }

            foreach (var filePath in candidatePaths) //handle cases of mods/dlc having same file.
            {
                // Keep the stream alive as long as textPcc lives for UnsafeLazyLoadFromStream.
                Stream stream = isCube ? File.OpenRead(filePath) : null;
                IMEPackage package = null;
                try
                {
                    package = isCube
                        ? MEPackageHandler.UnsafeLazyLoadFromStream(stream, filePath)
                        : MEPackageHandler.UnsafePartialLoad(filePath, export => export.UIndex == uIndex);

                    if (!package.TryGetUExport(uIndex, out var export) || !MatchesTextureRecord(selecteditem, export))
                        continue;

                    if (export.ClassName == "TextureMovie")
                    {
                        EnsureBikExternalControl()?.LoadExport(export);
                        if (BIKExternalExportLoaderHost != null) BIKExternalExportLoaderHost.Visibility = Visibility.Visible;
                        if (EmbeddedTextureViewerHost != null) EmbeddedTextureViewerHost.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        EnsureTextureViewerControl()?.LoadExport(export);
                        if (EmbeddedTextureViewerHost != null) EmbeddedTextureViewerHost.Visibility = Visibility.Visible;
                        if (BIKExternalExportLoaderHost != null) BIKExternalExportLoaderHost.Visibility = Visibility.Collapsed;
                    }

                    textPcc = package;
                    textPccStream = stream;
                    return;
                }
                finally
                {
                    if (textPcc != package)
                    {
                        package?.Dispose();
                        stream?.Dispose();
                    }
                }
            }
        }

        private static bool MatchesTextureRecord(TextureRecord record, ExportEntry export)
        {
            if (record.CFormat == "TextureCube")
            {
                if (export.ClassName != "TextureCube") return false;
            }
            else if (record.CFormat == "TextureMovie")
            {
                if (export.ClassName != "TextureMovie") return false;
            }
            else if (!export.IsTexture())
            {
                return false;
            }

            if (!string.IsNullOrEmpty(record.InstancedFullPath))
                return string.Equals(record.InstancedFullPath, export.InstancedFullPath, StringComparison.OrdinalIgnoreCase);

            // Older databases may have only the display name, which the scanner prefixes for cube faces.
            string name = export.ObjectName.Instanced;
            return record.TextureName == name || record.TextureName == export.ObjectNameString ||
                (export.Parent is { ClassName: "TextureCube" } cube && record.TextureName == $"{cube.ObjectName}_{name}");
        }

        private void ToggleLinePlayback(bool startPlayback = false)
        {
            bool showAudio = btn_LinePlaybackToggle.IsChecked == true && lstbx_Lines.SelectedIndex >= 0 && CurrentConvo.Item1 != null && currentView == 8;

            if (!showAudio)
            {
                SoundpanelWPF_ADB?.UnloadExport();
                audioPcc?.Dispose();
                audioPcc = null;
                return;
            }

            var selecteditem = (ConvoLine)lstbx_Lines.SelectedItem;
            var filename = CurrentConvo.Item2;
            var cdir = CurrentConvo.Item4;
            string rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);
            if (rootPath == null)
            {
                MessageBox.Show($"{CurrentGame} has not been found. Please check your Legendary Explorer settings");
                return;
            }

            string searchWav = $"{selecteditem.StrRef}_m";
            if (genderTabs.SelectedIndex == 1)
                searchWav = $"{selecteditem.StrRef}_f";

            if (audioPcc != null)
            {
                string loadedFileName = Path.GetFileName(audioPcc.FilePath);
                if (string.Equals(loadedFileName, CurrentConvo.Item2, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileNameWithoutExtension(audioPcc.FilePath), CurrentConvo.Item2, StringComparison.OrdinalIgnoreCase))
                {
                    var stream = currentGame.IsGame1()
                        ? audioPcc.Exports.FirstOrDefault(x => x.ClassName == "SoundNodeWave" && x.InstancedFullPath.EndsWith(searchWav, StringComparison.OrdinalIgnoreCase))
                        : audioPcc.Exports.FirstOrDefault(x => x.ClassName == "WwiseStream" && x.ObjectNameString.Contains(searchWav, StringComparison.OrdinalIgnoreCase));
                    if (stream != null)
                    {
                        Soundpanel soundpanel = EnsureSoundpanelControl();
                        soundpanel?.LoadExport(stream);
                        if (startPlayback)
                        {
                            soundpanel?.StartPlayingCurrentSelection();
                        }
                        return;
                    }
                }
                SoundpanelWPF_ADB?.UnloadExport();
                audioPcc.Dispose();
                audioPcc = null;
            }

            IEnumerable<string> candidateFiles;
            string fastPath = ResolveFilePathFast(CurrentGame, rootPath, filename, cdir, _filePathIndex, CurrentDataBase);
            if (fastPath != null && !fastPath.EndsWith(".sfar", StringComparison.OrdinalIgnoreCase))
            {
                candidateFiles = [fastPath];
            }
            else
            {
                var foundFiles = Directory.GetFiles(rootPath, $"{filename}.*", SearchOption.AllDirectories);
                if (foundFiles.IsEmpty())
                {
                    MessageBox.Show($"File {filename} not found.");
                    return;
                }
                candidateFiles = foundFiles.Where(fp => ContentDirectoryMatchesPath(fp, cdir));
            }

            foreach (var filePath in candidateFiles) //handle cases of mods/dlc having same file.
            {
                var candidatePcc = MEPackageHandler.OpenMEPackage(filePath);
                ExportEntry stream = currentGame.IsGame1()
                    ? candidatePcc.Exports.FirstOrDefault(x => x.ClassName == "SoundNodeWave" && x.InstancedFullPath.EndsWith(searchWav, StringComparison.OrdinalIgnoreCase))
                    : candidatePcc.Exports.FirstOrDefault(x => x.ClassName == "WwiseStream" && x.ObjectNameString.Contains(searchWav, StringComparison.OrdinalIgnoreCase));
                if (stream != null)
                {
                    audioPcc = candidatePcc;
                    Soundpanel soundpanel = EnsureSoundpanelControl();
                    soundpanel?.LoadExport(stream);
                    if (startPlayback)
                    {
                        soundpanel?.StartPlayingCurrentSelection();
                    }
                    break;
                }
                candidatePcc.Dispose();
            }
        }

        private void SetCRCScan(object obj)
        {
            if (menu_checkCRC.IsChecked)
            {
                menu_checkCRC.IsChecked = false;
            }
            else
            {
                var crcdlg = MessageBox.Show("Do you want to turn on CRC checking? This will significantly increase scan times.", "Asset Database", MessageBoxButton.YesNo);
                if (crcdlg == MessageBoxResult.Yes)
                {
                    menu_checkCRC.IsChecked = true;
                }
            }
        }

        private void OpenInAnimViewer(object obj)
        {
            if (lstbx_Anims.SelectedItem is AnimationRecord anim)
            {
                if (!Application.Current.Windows.OfType<AnimationViewer.AnimationViewerWindow>().Any())
                {
                    var av = new AnimationViewer.AnimationViewerWindow(CurrentDataBase, anim);
                    av.Show();
                }
                else
                {
                    var aexp = Application.Current.Windows.OfType<AnimationViewer.AnimationViewerWindow>().First();
                    if (aexp.ReadyToView)
                    {
                        aexp.LoadAnimation(anim);
                    }
                    else
                    {
                        aexp.AnimQueuedForFocus = anim;
                    }
                    aexp.Focus();
                }
            }
        }

        private void ExportToPSA()
        {
            if (lstbx_Anims.SelectedItem is AnimationRecord anim && anim.Usages.Any())
            {
                var (fileListIndex, animUIndex, _) = anim.Usages[0];
                string filePath = GetFilePath(fileListIndex);
                if (string.IsNullOrEmpty(filePath))
                {
                    MessageBox.Show(this, "Could not locate package file on disk.", "PSA Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                using IMEPackage pcc = MEPackageHandler.OpenMEPackage(filePath);
                if (pcc.IsUExport(animUIndex) && pcc.GetUExport(animUIndex) is ExportEntry animSeqExp && ObjectBinary.From(animSeqExp) is AnimSequence animSequence)
                {
                    var dlg = new SaveFileDialog
                    {
                        Filter = AnimationImporterExporter.AnimationImporterExporterWindow.PSAFilter,
                        FileName = $"{anim.SeqName}.psa",
                        AddExtension = true
                    };
                    if (DirectoryMemory.ShowDialog(dlg) == true)
                    {
                        PSA.CreateFrom(animSequence).ToFile(dlg.FileName);
                        MessageBox.Show("Done!", "PSA Export", MessageBoxButton.OK);
                    }
                }
            }
        }

        private void OpenInAnimationImporter()
        {
            if (lstbx_Anims.SelectedItem is AnimationRecord anim && anim.Usages.Any())
            {
                (int fileListIndex, int animUIndex, bool _) = anim.Usages[0];
                string filePath = GetFilePath(fileListIndex);
                if (string.IsNullOrEmpty(filePath))
                {
                    MessageBox.Show(this, "Could not locate package file on disk.", "Animation Importer", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var animImporter = new AnimationImporterExporter.AnimationImporterExporterWindow(filePath, animUIndex);
                animImporter.Show();
                animImporter.Activate();
            }
        }

        private string GetFilePath(int fileListIndex)
        {
            if (fileListIndex < 0 || fileListIndex >= FileListExtended.Count)
            {
                return null;
            }

            if (_filePathIndex != null && _filePathIndex.TryGetValue(fileListIndex, out string indexedPath) && File.Exists(indexedPath))
            {
                return indexedPath;
            }

            (string filename, string contentdir, int mount) = FileListExtended[fileListIndex];
            var rootPath = MEDirectories.GetDefaultGamePath(CurrentGame);
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                return null;
            }

            string fastResolved = PlotReferenceLauncher.ResolveFilePath(CurrentGame, filename, contentdir, out _, _ => rootPath);
            if (fastResolved != null)
            {
                return fastResolved;
            }

            var retFile = FindContentDirectoryFilePath(rootPath, $"{filename}.*", contentdir);
            if (retFile != null)
                return retFile;
            if (CurrentGame == MEGame.ME3)
            {
                foreach (string sfar in EnumerateContentDirectoryCandidates(MEDirectories.GetDLCPath(MEGame.ME3), contentdir)
                             .Select(path => Path.Combine(path, "CookedPCConsole", "Default.sfar"))
                             .Where(File.Exists))
                {
                    DLCPackage dlp = new DLCPackage(sfar);
                    var dlpFile = dlp.FindFileEntry(filename);
                    if (dlpFile != -1)
                    {
                        // Technically we should check this is not an override by checking the uindex, but I don't care.
                        return sfar; // It's in the SFAR
                    }
                }
            }

            return null;
        }

        private static bool ContentDirectoryMatchesPath(string path, string contentDir) =>
            PlotReferenceLauncher.ContentDirectoryMatchesPath(path, contentDir);

        private static IEnumerable<string> EnumerateContentDirectoryCandidates(string dlcRootPath, string contentDir)
        {
            if (string.IsNullOrWhiteSpace(dlcRootPath) || string.IsNullOrWhiteSpace(contentDir) || !Directory.Exists(dlcRootPath))
            {
                return Enumerable.Empty<string>();
            }

            string normalizedContentDir = contentDir.NormalizeDLCFolderName() ?? contentDir;
            return Directory.EnumerateDirectories(dlcRootPath)
                .Where(dir =>
                {
                    string folderName = Path.GetFileName(dir);
                    string normalizedFolderName = folderName.NormalizeDLCFolderName() ?? folderName;
                    return string.Equals(folderName, contentDir, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(normalizedFolderName, normalizedContentDir, StringComparison.OrdinalIgnoreCase);
                });
        }

        private static string FindContentDirectoryFilePath(string rootPath, string searchPattern, string contentDir)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(searchPattern) || string.IsNullOrWhiteSpace(contentDir))
            {
                return null;
            }

            return Directory.EnumerateFiles(rootPath, searchPattern, SearchOption.AllDirectories)
                .FirstOrDefault(file => ContentDirectoryMatchesPath(file, contentDir));
        }

        private void genderTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (currentView == 8 && (btn_LinePlaybackToggle.IsChecked ?? false))
            {
                ToggleLinePlayback();
                ;
            }
        }

        private void InitializeCopyNameMenus()
        {
            var copyCommand = new RelayCommand(value => CopyTextToClipboard((string)value),
                value => !string.IsNullOrWhiteSpace(value as string));

            void AddCopyMenuItem<T>(ListBox list, string header, Func<T, string> getName)
            {
                var copy = new MenuItem { Header = header, Command = copyCommand };
                list.ContextMenu ??= new ContextMenu();
                list.ContextMenu.Items.Insert(0, copy);
                list.ContextMenuOpening += (_, e) =>
                {
                    // In a multi-selection the clicked row can differ from SelectedItem.
                    var row = list.ContainerFromElement(e.OriginalSource as DependencyObject) as ListBoxItem;
                    var item = row?.Content ?? (e.CursorLeft == -1 ? list.SelectedItem : null);
                    copy.CommandParameter = item is T record ? getName(record) : null;
                };
            }

            void AddCopyName<T>(ListBox list, Func<T, string> getName) =>
                AddCopyMenuItem(list, "Copy Name", getName);

            AddCopyName<FileDirPair>(lstbx_Files, file => file.FileName);
            AddCopyName<KeyValuePair<int, string>>(lstbx_CustomFiles, file => GetSourceFileName(file.Key));
            AddCopyName<ClassRecord>(lstbx_Classes, record => record.Class);
            AddCopyMenuItem<IAssetUsage>(lstbx_Usages, "Copy File Name", GetUsageFileName);
            AddCopyMenuItem<IAssetUsage>(lstbx_PlotUsages, "Copy File Name", GetUsageFileName);
            AddCopyName<MaterialRecord>(lstbx_Materials, material => material.MaterialName);
            AddCopyName<MeshRecord>(lstbx_Meshes, mesh => mesh.MeshName);
            AddCopyName<TextureRecord>(lstbx_Textures, texture => texture.TextureName);
            AddCopyName<AnimationRecord>(lstbx_Anims, animation => animation.AnimSequence);
            AddCopyName<ParticleSysRecord>(lstbx_Particles, effect => effect.PSName);
            AddCopyName<GUIElement>(lstbx_Scaleform, gui => gui.GUIName);
            AddCopyName<ConvoLine>(lstbx_Lines, GetSpeakerFilterValue);
            AddCopyName<SequenceEventRecord>(lstbx_SequenceEvents, entry => entry.SequenceEventValue);
            AddCopyName<TlkDisplayRecord>(lstbx_TlkStrings, tlk => tlk.StringID.ToString(CultureInfo.InvariantCulture));
            AddCopyName<IAssetRecord>(lstbx_Actors, record => record switch
            {
                ActorRecord actor => actor.SearchDisplayName,
                TagRecord tag => tag.SearchDisplayName,
                _ => null
            });
            AddCopyName<GestureTrackRecord>(lstbx_GestureTracks, track => track.TrackName);
            AddCopyName<PropActionRecord>(lstbx_TrackProps, prop => prop.PropName);
            AddCopyName<MorphFaceAsset>(lstbx_MorphFaces, morph => morph.MorphName);

            foreach (var list in new[]
            {
                lstbx_PlotBool, lstbx_PlotInt, lstbx_PlotFloat, lstbx_PlotTrans, lstbx_PlotCond,
                lstbx_FavPlotBool, lstbx_FavPlotInt, lstbx_FavPlotFloat, lstbx_FavPlotTrans, lstbx_FavPlotCond
            })
            {
                AddCopyName<PlotRecord>(list, plot => string.IsNullOrWhiteSpace(plot.Path)
                    ? plot.ElementID.ToString(CultureInfo.InvariantCulture)
                    : plot.Path);
            }
        }

        private void CopyStringToClipboard(object obj)
        {
            if (obj is not string cmd || lstbx_Lines?.SelectedItem is not ConvoLine selectedLine)
                return;

            string copytext = cmd switch
            {
                "Line" => selectedLine.DisplayLine,
                "StrRef" => selectedLine.StrRef.ToString(),
                _ => null
            };

            if (copytext != null)
            {
                CopyTextToClipboard(copytext);
            }
        }

        #endregion

        #region Filters

        bool LineFilter(object d)
        {
            return d is ConvoLine line && (_lineSearchMatches == null || _lineSearchMatches.Contains(line));
        }

        private bool ContainsText(string source, string searchText)
        {
            return !string.IsNullOrEmpty(source) && source.Contains(searchText, StringComparison.CurrentCultureIgnoreCase);
        }

        private bool TlkTabFilter(object obj)
        {
            if (obj is not TlkDisplayRecord tlkRecord)
            {
                return false;
            }

            return string.IsNullOrWhiteSpace(FilterText)
                   || ContainsText(tlkRecord.StringID.ToString(), FilterText)
                   || ContainsText(tlkRecord.DisplayValue, FilterText)
                   || ContainsText(tlkRecord.SourceName, FilterText);
        }

        public string GetUsageDisplayText(object usage)
        {
            if (usage is TlkUsage tlkUsage)
            {
                var baseText = TryGetUsageKeys(tlkUsage, out int tlkFileKey, out int tlkUIndex)
                    && tlkFileKey >= 0
                    && tlkFileKey < FileListExtended.Count
                    ? $"{FileListExtended[tlkFileKey].FileName}  # {tlkUIndex}   {FileListExtended[tlkFileKey].Directory}"
                    : usage.ToString();
                return $"{baseText} {tlkUsage.ReferenceDisplay} {tlkUsage.InnerFileName}";
            }

            if (usage is TagUsage tagUsage)
            {
                var baseText = TryGetUsageKeys(tagUsage, out int tagFileKey, out int tagUIndex)
                    && tagFileKey >= 0
                    && tagFileKey < FileListExtended.Count
                    ? $"{FileListExtended[tagFileKey].FileName}  # {tagUIndex}   {FileListExtended[tagFileKey].Directory}"
                    : usage.ToString();
                return $"{baseText} {tagUsage.ContextDisplay} {tagUsage.ObjectName} {tagUsage.ClassName} {tagUsage.Reference}";
            }

            if (usage is PlotUsage plotUsage)
            {
                var baseText = TryGetUsageKeys(plotUsage, out int plotFileKey, out int plotUIndex)
                    && plotFileKey >= 0
                    && plotFileKey < FileListExtended.Count
                    ? $"{FileListExtended[plotFileKey].FileName}  # {plotUIndex}   {FileListExtended[plotFileKey].Directory}"
                    : usage.ToString();
                string containerText = plotUsage.ContainerID.HasValue ? plotUsage.ContainerID.Value.ToString() : string.Empty;
                return $"{baseText} {plotUsage.ContextDisplayString} {containerText} {plotUsage.ContainerLabel} {plotUsage.ContainerFallbackLabel}";
            }

            if (!TryGetUsageKeys(usage, out int fileKey, out int uIndex)
                || fileKey < 0
                || fileKey >= FileListExtended.Count)
            {
                return usage?.ToString() ?? string.Empty;
            }

            var (fileName, directory, _) = FileListExtended[fileKey];
            return $"{fileName}  # {uIndex}   {directory} ";
        }

        public bool UsageMatchesSearch(object usage, string searchText)
        {
            return string.IsNullOrWhiteSpace(searchText) || ContainsText(GetUsageDisplayText(usage), searchText);
        }

        private static bool TryGetUsageKeys(object usage, out int fileKey, out int uIndex)
        {
            fileKey = -1;
            uIndex = 0;

            if (usage is IAssetUsage assetUsage)
            {
                fileKey = assetUsage.FileKey;
                uIndex = assetUsage.UIndex;
                return true;
            }

            var usageType = usage?.GetType();
            var fileKeyProperty = usageType?.GetProperty(nameof(IAssetUsage.FileKey));
            var uIndexProperty = usageType?.GetProperty(nameof(IAssetUsage.UIndex));
            if (fileKeyProperty?.PropertyType == typeof(int)
                && uIndexProperty?.PropertyType == typeof(int)
                && fileKeyProperty.GetValue(usage) is int reflectedFileKey
                && uIndexProperty.GetValue(usage) is int reflectedUIndex)
            {
                fileKey = reflectedFileKey;
                uIndex = reflectedUIndex;
                return true;
            }

            return false;
        }

        private void RefreshUsageViews()
        {
            switch (currentView)
            {
                case 1: RefreshUsageView(lstbx_Usages); break;
                case 2: materialsUsagesPanel?.RefreshFilter(); break;
                case 3: meshesUsagesPanel?.RefreshFilter(); break;
                case 4: texturesUsagesPanel?.RefreshFilter(); break;
                case 5: animationsUsagesPanel?.RefreshFilter(); break;
                case 6: vfxUsagesPanel?.RefreshFilter(); break;
                case 7: guiUsagesPanel?.RefreshFilter(); break;
                case 9: RefreshUsageView(lstbx_PlotUsages); break;
                case 10: sequenceEventsUsagesPanel?.RefreshFilter(); break;
                case 11: tlkUsagesPanel?.RefreshFilter(); break;
                case 12: actorsUsagesPanel?.RefreshFilter(); break;
                case 13: gestureTracksUsagesPanel?.RefreshFilter(); break;
                case 14: trackPropsUsagesPanel?.RefreshFilter(); break;
                case 15: morphUsagesPanel?.RefreshFilter(); break;
            }
        }

        private void RefreshUsageView(ItemsControl listControl)
        {
            if (listControl?.ItemsSource == null)
            {
                return;
            }

            var view = CollectionViewSource.GetDefaultView(listControl.ItemsSource);
            if (view == null)
            {
                return;
            }

            string filter = UsageFilterText;
            if (string.IsNullOrWhiteSpace(filter))
            {
                if (view.Filter != null)
                {
                    view.Filter = null;
                }
            }
            else
            {
                view.Filter = item => UsageMatchesSearch(item, filter);
            }
        }

        public string GetLineFileDisplay(ConvoLine line)
        {
            if (_lineSearchIndexTask is { IsCompletedSuccessfully: true }
                && _lineSearchIndexTask.Result.TryGetUsageText(line, out string files, out _)) return files;
            return GetLineUsageDisplay(line, static file => file.FileName);
        }

        public string GetLineLocationDisplay(ConvoLine line)
        {
            if (_lineSearchIndexTask is { IsCompletedSuccessfully: true }
                && _lineSearchIndexTask.Result.TryGetUsageText(line, out _, out string locations)) return locations;
            return GetLineUsageDisplay(line, static file => file.Directory);
        }

        public ConvoLineUsageDisplayGroup GetLineUsageEntries(ConvoLine line)
        {
            if (line is not null && _lineUsageDisplayCache.TryGetValue(line, out var cachedGroup))
            {
                return cachedGroup;
            }

            var entries = GetLineUsageFiles(line)
                .Select(file => new ConvoLineUsageDisplayItem
                {
                    FileName = file.FileName,
                    Location = file.Directory
                })
                .ToList();

            var group = new ConvoLineUsageDisplayGroup
            {
                FirstItem = entries.FirstOrDefault(),
                RemainingItems = entries.Count > 1 ? entries.Skip(1).ToList() : Array.Empty<ConvoLineUsageDisplayItem>(),
                ExpansionState = line is null
                    ? new LineUsageExpansionState()
                    : _lineUsageExpansionStates.GetValue(line, static _ => new LineUsageExpansionState())
            };

            if (line is not null)
            {
                _lineUsageDisplayCache.AddOrUpdate(line, group);
            }

            return group;
        }

        private string GetLineUsageDisplay(ConvoLine line, Func<FileDirPair, string> selector)
        {
            if (line == null)
            {
                return null;
            }

            var usageValues = GetLineUsageFiles(line)
                .Select(selector)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            return usageValues.Count == 0 ? null : string.Join(", ", usageValues);
        }

        private IEnumerable<FileDirPair> GetLineUsageFiles(ConvoLine line)
        {
            if (line == null)
            {
                return Array.Empty<FileDirPair>();
            }

            var fileKeys = new HashSet<int>();
            if (line.StrRef > 0 && _tlkUsageLookup.TryGetValue(line.StrRef, out var tlkRecord))
            {
                foreach (var usage in tlkRecord.Usages)
                {
                    if (usage.FileKey >= 0 && usage.FileKey < FileListExtended.Count)
                    {
                        fileKeys.Add(usage.FileKey);
                    }
                }
            }

            if (fileKeys.Count == 0
                && !string.IsNullOrWhiteSpace(line.Convo)
                && TryGetConversation(line.Convo, out var convo)
                && convo.ConvFile is { FileKey: >= 0 }
                && convo.ConvFile.FileKey < FileListExtended.Count)
            {
                fileKeys.Add(convo.ConvFile.FileKey);
            }

            if (fileKeys.Count == 0)
            {
                return Array.Empty<FileDirPair>();
            }

            if (fileKeys.Count == 1)
            {
                foreach (int onlyKey in fileKeys)
                {
                    return [FileListExtended[onlyKey]];
                }
            }

            return fileKeys
                .OrderBy(fileKey => FileListExtended[fileKey].FileName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(fileKey => FileListExtended[fileKey].Directory, StringComparer.CurrentCultureIgnoreCase)
                .Select(fileKey => FileListExtended[fileKey]);
        }

        private string GetConvoFileValue(string convoName)
        {
            if (!TryGetConvoFileInfo(convoName, out var fileName, out _))
            {
                return null;
            }

            return fileName;
        }

        private string GetConvoLocationValue(string convoName)
        {
            if (!TryGetConvoFileInfo(convoName, out _, out var location))
            {
                return null;
            }

            return location;
        }

        private bool TryGetConvoFileInfo(string convoName, out string fileName, out string location)
        {
            fileName = null;
            location = null;

            if (string.IsNullOrEmpty(convoName))
            {
                return false;
            }

            if (_convoFileInfoCache.TryGetValue(convoName, out var cachedInfo))
            {
                fileName = cachedInfo.FileName;
                location = cachedInfo.Location;
                return fileName != null;
            }

            if (!TryGetConversation(convoName, out var convo))
            {
                _convoFileInfoCache[convoName] = (null, null);
                return false;
            }

            int fileKey = convo.ConvFile.FileKey;
            if (fileKey < 0 || fileKey >= FileListExtended.Count)
            {
                _convoFileInfoCache[convoName] = (null, null);
                return false;
            }

            fileName = FileListExtended[fileKey].FileName;
            location = FileListExtended[fileKey].Directory;
            _convoFileInfoCache[convoName] = (fileName, location);
            return true;
        }

        private IComparer CreateLineSortComparer(string header, ListSortDirection direction)
        {
            int directionMultiplier = direction == ListSortDirection.Ascending ? 1 : -1;
            return Comparer<object>.Create((left, right) => directionMultiplier * CompareLines(left as ConvoLine, right as ConvoLine, header));
        }

        private int CompareLines(ConvoLine left, ConvoLine right, string header)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            int comparison = header switch
            {
                SpeakerLineSearchColumn => CompareLineValues(GetSpeakerDisplayForSearch(left), GetSpeakerDisplayForSearch(right)),
                TlkStringRefLineSearchColumn => left.StrRef.CompareTo(right.StrRef),
                LineTextSearchColumn => CompareLineValues(left.DisplayLine, right.DisplayLine),
                LineConversationSearchColumn => CompareLineValues(left.Convo, right.Convo),
                FileLineSearchColumn => CompareLineValues(GetLineFileDisplay(left), GetLineFileDisplay(right)),
                LocationLineSearchColumn => CompareLineValues(GetLineLocationDisplay(left), GetLineLocationDisplay(right)),
                _ => 0
            };

            if (comparison != 0)
            {
                return comparison;
            }

            comparison = CompareLineValues(left.Convo, right.Convo);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.StrRef.CompareTo(right.StrRef);
            if (comparison != 0)
            {
                return comparison;
            }

            return CompareLineValues(left.DisplayLine, right.DisplayLine);
        }

        private static int CompareLineValues(string left, string right)
        {
            return StringComparer.CurrentCultureIgnoreCase.Compare(left ?? string.Empty, right ?? string.Empty);
        }

        private bool FileFilter(object d)
        {
            bool showthis = true;
            var f = (FileDirPair)d;
            var t = FilterText;
            if (!string.IsNullOrEmpty(t))
            {
                showthis = f.FileName.Contains(t, StringComparison.CurrentCultureIgnoreCase);
                if (!showthis)
                {
                    showthis = f.Directory.Contains(t, StringComparison.CurrentCultureIgnoreCase);
                }
            }
            return showthis;
        }

        private bool SequenceEventTabFilter(object obj)
        {
            if (obj is not SequenceEventRecord sequenceEventRecord)
            {
                return false;
            }

            if (!AssetFilters.SequenceEventFilter.Filter(sequenceEventRecord))
            {
                return false;
            }

            return SelectedSequenceEventTypeFilter switch
            {
                ActivateRemoteEventFilterOption => sequenceEventRecord.EventType == SequenceEventType.ActivateRemoteEvent,
                ConsoleCommandFilterOption => sequenceEventRecord.EventType == SequenceEventType.ConsoleCommand,
                RemoteEventFilterOption => sequenceEventRecord.EventType == SequenceEventType.RemoteEvent,
                ConsoleEventFilterOption => sequenceEventRecord.EventType == SequenceEventType.ConsoleEvent,
                _ => true
            };
        }

        private bool ActorTabFilter(object obj)
        {
            if (obj is TagRecord tagRecord)
            {
                return string.IsNullOrWhiteSpace(FilterText)
                    || ContainsText(tagRecord.Tag, FilterText)
                    || (ActorTagLookup.TryGetTlkString(tagRecord.Tag, CurrentGame, out string tagTlk)
                        && ContainsText(tagTlk, FilterText));
            }

            if (obj is not ActorRecord actorRecord)
            {
                return false;
            }

            if (!string.Equals(SelectedActorTypeFilter, AllActorTypeFilterOption, StringComparison.OrdinalIgnoreCase))
            {
                bool typeMatch = SelectedActorTypeFilter switch
                {
                    StuntActorFilterOption => actorRecord.ActorType == ActorType.StuntActor,
                    SkeletalMeshActorFilterOption => actorRecord.ActorType == ActorType.SkeletalMeshActor,
                    PawnFilterOption => actorRecord.ActorType == ActorType.Pawn,
                    PointOfInterestFilterOption => actorRecord.ActorType == ActorType.PointOfInterest,
                    _ => true
                };
                if (!typeMatch)
                {
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(FilterText))
            {
                return true;
            }

            if (ContainsText(actorRecord.ActorName, FilterText))
            {
                return true;
            }

            if (ContainsText(actorRecord.Tag, FilterText))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(actorRecord.Tag)
                && ActorTagLookup.TryGetTlkString(actorRecord.Tag, CurrentGame, out string actorTagTlk)
                && ContainsText(actorTagTlk, FilterText))
            {
                return true;
            }

            if (actorRecord.GameNameStrRef > 0 && ContainsText(actorRecord.GameNameStrRef.ToString(), FilterText))
            {
                return true;
            }

            if (actorRecord.GameNameStrRef > 0
                && _mergedTlkValues.TryGetValue(actorRecord.GameNameStrRef, out var friendlyName)
                && ContainsText(friendlyName, FilterText))
            {
                return true;
            }

            return false;
        }

        private bool GestureTrackTabFilter(object obj)
        {
            if (obj is not GestureTrackRecord track
                || !MatchesGestureValue(track.StartingPoseSet, GestureStartingPoseSet)
                || !MatchesGestureValue(track.StartingPoseAnim, GestureStartingPoseAnim)
                || !MatchesGestureNodeTlk(track, GestureNodeTlkFilter))
            {
                return false;
            }

            foreach (var criterion in GestureCriteria.Where(criterion => criterion.HasValues))
            {
                if (!track.Gestures.Any(gesture => MatchesGestureCriterion(gesture, criterion)))
                {
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(FilterText))
            {
                return true;
            }

            return ContainsText(track.TrackName, FilterText)
                   || (track.NodeStrRef > 0 && ContainsText(track.NodeStrRef.ToString(), FilterText))
                   || ContainsText(GetGestureNodeTlkString(track), FilterText)
                   || ContainsText(track.StartingPoseSet, FilterText)
                   || ContainsText(track.StartingPoseAnim, FilterText)
                   || track.Gestures.Any(gesture => ContainsText(gesture.PoseSet, FilterText)
                                                    || ContainsText(gesture.PoseAnim, FilterText)
                                                    || ContainsText(gesture.GestureSet, FilterText)
                                                    || ContainsText(gesture.GestureAnim, FilterText)
                                                    || ContainsText(gesture.TransitionSet, FilterText)
                                                    || ContainsText(gesture.TransitionAnim, FilterText));
        }

        private bool TrackPropTabFilter(object obj)
        {
            return obj is PropActionRecord propAction
                   && (string.IsNullOrWhiteSpace(TrackPropNameFilter)
                       || ContainsText(propAction.PropName, TrackPropNameFilter.Trim()))
                   && (string.IsNullOrWhiteSpace(TrackActionNameFilter)
                       || ContainsText(propAction.ActionName, TrackActionNameFilter.Trim()))
                   && (string.IsNullOrWhiteSpace(FilterText)
                       || ContainsText(propAction.PropName, FilterText)
                       || ContainsText(propAction.ActionName, FilterText));
        }

        private bool MorphFaceTabFilter(object obj)
        {
            return obj is MorphFaceAsset asset
                   && asset.GetMatchingUsages(FilterText, GetSourceFileName, IsMorphFileIncluded).Any();
        }

        private bool MatchesGestureNodeTlk(GestureTrackRecord track, string filter)
        {
            return string.IsNullOrWhiteSpace(filter)
                   || ContainsText(GetGestureNodeTlkString(track), filter.Trim())
                   || (track.NodeStrRef > 0 && ContainsText(track.NodeStrRef.ToString(), filter.Trim()));
        }

        private bool MatchesGestureCriterion(GestureDataRecord gesture, GestureFilterCriterion criterion)
        {
            return MatchesGestureValue(gesture.PoseSet, criterion.PoseSet)
                   && MatchesGestureValue(gesture.PoseAnim, criterion.PoseAnim)
                   && MatchesGestureValue(gesture.GestureSet, criterion.GestureSet)
                   && MatchesGestureValue(gesture.GestureAnim, criterion.GestureAnim)
                   && MatchesGestureValue(gesture.TransitionSet, criterion.TransitionSet)
                   && MatchesGestureValue(gesture.TransitionAnim, criterion.TransitionAnim);
        }

        private bool MatchesGestureValue(string value, string filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            string trimmedFilter = filter.Trim();
            return string.Equals(trimmedFilter, "None", StringComparison.OrdinalIgnoreCase)
                ? string.Equals(value, "None", StringComparison.OrdinalIgnoreCase)
                : ContainsText(value, trimmedFilter);
        }

        private void Filter()
        {
            if (_suppressFilter)
            {
                return;
            }

            AssetFilters.SetSearch(FilterText);
            switch (currentView)
            {
                case 1: //Classes
                    ICollectionView viewC = CollectionViewSource.GetDefaultView(CurrentDataBase.ClassRecords);
                    viewC.Filter = AssetFilters.ClassFilter.Filter;
                    lstbx_Classes.ItemsSource = viewC;
                    break;
                case 2: //Materials
                    ICollectionView viewM = CollectionViewSource.GetDefaultView(CurrentDataBase.Materials);
                    viewM.Filter = MaterialTabFilter;
                    lstbx_Materials.ItemsSource = viewM;
                    break;
                case 3: //Meshes
                    ICollectionView viewS = CollectionViewSource.GetDefaultView(CurrentDataBase.Meshes);
                    viewS.Filter = MeshTabFilter;
                    lstbx_Meshes.ItemsSource = viewS;
                    break;
                case 4: //Textures
                    ICollectionView viewT = CollectionViewSource.GetDefaultView(CurrentDataBase.Textures);
                    viewT.Filter = TextureTabFilter;
                    lstbx_Textures.ItemsSource = viewT;
                    break;
                case 5: //Animations
                    ICollectionView viewA = CollectionViewSource.GetDefaultView(CurrentDataBase.Animations);
                    viewA.Filter = AssetFilters.AnimationFilter.Filter;
                    lstbx_Anims.ItemsSource = viewA;
                    if (_animPreviewActorGame != CurrentGame || _animPreviewMeshes.Count == 0)
                    {
                        List<MeshRecord> meshRecords = CurrentDataBase.Meshes.Where(m => m.IsSkeleton).ToList();
                        SetAnimPreviewMeshItems(meshRecords);
                        _animPreviewActorGame = CurrentGame;
                        ResetAnimPreviewModels(reloadActivePreview: false);
                    }
                    break;
                case 6: //Particles
                    ICollectionView viewP = CollectionViewSource.GetDefaultView(CurrentDataBase.Particles);
                    viewP.Filter = VfxTabFilter;
                    lstbx_Particles.ItemsSource = viewP;
                    if (_vfxPreviewActorGame != CurrentGame || _vfxPreviewMeshes.Count == 0)
                    {
                        _vfxPreviewMeshes = CurrentDataBase.Meshes.Where(mesh => mesh.IsSkeleton).ToList();
                        _selectedVfxPreviewMeshes.Clear();
                        _vfxPreviewActorGame = CurrentGame;
                        ResetVfxPreviewModels();
                    }
                    break;
                case 7: //Scaleform
                    ICollectionView viewG = CollectionViewSource.GetDefaultView(CurrentDataBase.GUIElements);
                    viewG.Filter = AssetFilters.GUIFilter.Filter;
                    lstbx_Scaleform.ItemsSource = viewG;
                    break;
                case 8: //Lines
                    PendingLineSearch = FilterLinesAsync();
                    break;
                case 9: // PlotElements
                    var lstbx = GetSelectedPlotListBox();
                    var plotSource = GetSelectedPlotSource();
                    if (plotSource is null || lstbx is null) break;
                    ICollectionView viewPE = CollectionViewSource.GetDefaultView(plotSource);
                    viewPE.Filter = AssetFilters.PlotElementFilter.Filter;
                    lstbx.ItemsSource = viewPE;
                    break;
                case 10: // SequenceEvents
                    ICollectionView viewSE = CollectionViewSource.GetDefaultView(CurrentDataBase.SequenceEvents);
                    viewSE.Filter = SequenceEventTabFilter;
                    lstbx_SequenceEvents.ItemsSource = viewSE;
                    break;
                case 11: // TLK Strings
                    ICollectionView viewTlk = CollectionViewSource.GetDefaultView(DisplayedTlkStrings);
                    viewTlk.Filter = TlkTabFilter;
                    lstbx_TlkStrings.ItemsSource = viewTlk;
                    break;
                case 12: // Actors
                    ICollectionView viewAct = CollectionViewSource.GetDefaultView(
                        SearchActorsByTag ? CurrentDataBase.Tags : CurrentDataBase.Actors);
                    viewAct.Filter = ActorTabFilter;
                    lstbx_Actors.ItemsSource = viewAct;
                    break;
                case 13: // Gesture Tracks
                    ICollectionView viewGT = CollectionViewSource.GetDefaultView(CurrentDataBase.GestureTracks);
                    viewGT.Filter = GestureTrackTabFilter;
                    lstbx_GestureTracks.ItemsSource = viewGT;
                    break;
                case 14: // Track Props
                    ICollectionView viewTP = CollectionViewSource.GetDefaultView(CurrentDataBase.PropActions);
                    viewTP.Filter = TrackPropTabFilter;
                    lstbx_TrackProps.ItemsSource = viewTP;
                    break;
                case 15: // Morph Faces
                    ICollectionView viewMF = CollectionViewSource.GetDefaultView(_morphFaceAssets);
                    viewMF.Filter = MorphFaceTabFilter;
                    lstbx_MorphFaces.ItemsSource = viewMF;
                    break;
                default: //Files
                    lstbx_Files.Items.Filter = FileFilter;
                    break;
            }
        }

        private void UpdateActorFilterWatermark()
        {
            if (currentView == 12)
            {
                FilterWatermark = SearchActorsByTag
                    ? "Search tags"
                    : "Search (by export name, tag, or game name)";
            }
        }

        private void SetFilters(object obj)
        {
            if (!AssetFilters.ToggleFilter(obj))
            {
                var param = obj as string;
                switch (param)
                {
                    case "CustFiles":
                        if (FileListFilter.IsSelected)
                        {
                            btn_custFilter.Content = "Filtered";
                            expander_CustomFiles.IsExpanded = true;
                        }
                        else
                        {
                            btn_custFilter.Content = "Filter";
                            if (FileListFilter.CustomFileList.IsEmpty())
                                expander_CustomFiles.IsExpanded = false;
                        }
                        break;
                    default:
                        break;
                }
            }
            Filter();
        }

        private void FilterBox_KeyUp(object sender, KeyEventArgs e)
        {
            if (IsGettingTLKs && currentView == 8)
            {
                MessageBox.Show("Currently parsing TLK line data. Please wait.", "Asset Database", MessageBoxButton.OK);
                return;
            }
            Filter();
        }

        private void views_ColumnHeader_Click(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is GridViewColumnHeader headerClicked)
            {
                if (headerClicked.Role != GridViewColumnHeaderRole.Padding)
                {
                    ListSortDirection direction;
                    if (headerClicked != _lastHeaderClicked)
                    {
                        direction = ListSortDirection.Ascending;
                    }
                    else
                    {
                        if (_lastDirection == ListSortDirection.Ascending)
                        {
                            direction = ListSortDirection.Descending;
                        }
                        else
                        {
                            direction = ListSortDirection.Ascending;
                        }
                    }

                    string primarySort;
                    string secondarySort;
                    switch (currentView)
                    {
                        case 0:
                            ICollectionView dataView = CollectionViewSource.GetDefaultView(lstbx_Files.ItemsSource);
                            primarySort = "Directory";
                            secondarySort = "FileName";
                            var header = headerClicked.Column.Header.ToString();
                            switch (header)
                            {
                                case "File":
                                case "FileName":
                                    primarySort = "FileName";
                                    secondarySort = "Directory";
                                    break;
                                case "Mount":
                                    primarySort = "Mount";
                                    secondarySort = "FileName";
                                    break;
                            }

                            dataView.SortDescriptions.Clear();
                            dataView.SortDescriptions.Add(new SortDescription(primarySort, direction));
                            dataView.SortDescriptions.Add(new SortDescription(secondarySort, direction));
                            dataView.Refresh();
                            lstbx_Files.ItemsSource = dataView;
                            break;
                        case 8:
                            ICollectionView linedataView = CollectionViewSource.GetDefaultView(lstbx_Lines.ItemsSource);
                            linedataView.SortDescriptions.Clear();
                            if (linedataView is ListCollectionView listCollectionView)
                            {
                                listCollectionView.CustomSort = CreateLineSortComparer(headerClicked.Column.Header?.ToString(), direction);
                            }
                            linedataView.Refresh();
                            lstbx_Lines.ItemsSource = linedataView;
                            break;
                        default:
                            return;
                    }

                    if (direction == ListSortDirection.Ascending)
                    {
                        headerClicked.Column.HeaderTemplate = Resources["HeaderTemplateArrowUp"] as DataTemplate;
                    }
                    else
                    {
                        headerClicked.Column.HeaderTemplate = Resources["HeaderTemplateArrowDown"] as DataTemplate;
                    }

                    // Remove arrow from previously sorted header
                    if (_lastHeaderClicked != null && _lastHeaderClicked != headerClicked)
                    {
                        _lastHeaderClicked.Column.HeaderTemplate = null;
                    }

                    _lastHeaderClicked = headerClicked;
                    _lastDirection = direction;
                }
            }
        }

        private void cmbbx_filterSpkrs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            e.Handled = true;
            ScheduleLineSearchFilter();
        }

        private void ClearSpeakerFilter_Click(object sender, RoutedEventArgs e)
        {
            cmbbx_filterSpkrs.IsDropDownOpen = false;
            cmbbx_filterSpkrs.SelectedIndex = -1;
            cmbbx_filterSpkrs.Text = string.Empty;
            ScheduleLineSearchFilter();
        }

        private void SaveCustomFileList()
        {
            if (FileListFilter.CustomFileList.IsEmpty())
            {
                MessageBox.Show("You cannot save an empty file list.", "Save File List", MessageBoxButton.OK);
                return;
            }

            string directory = Path.GetDirectoryName(CurrentDBPath);

            SaveFileDialog d = new()
            {
                Filter = $"*.txt|*.txt",
                InitialDirectory = directory,
                FileName = $"ADB_{CurrentGame}_*.txt",
                AddExtension = true
            };
            if (DirectoryMemory.ShowDialog(d) == true)
            {
                using TextWriter tw = new StreamWriter(d.FileName);
                foreach (KeyValuePair<int, string> file in FileListFilter.CustomFileList)
                {
                    tw.WriteLine($"{file.Value} {file.Key}");
                }
                MessageBox.Show("Done.");
            }
        }

        private void LoadCustomFileList()
        {
            string directory = Path.GetDirectoryName(CurrentDBPath);
            OpenFileDialog d = new()
            {
                Filter = $"*.txt|*.txt",
                InitialDirectory = directory,
                FileName = $"ADB_{CurrentGame}_*.txt",
                AddExtension = true
            };
            if (DirectoryMemory.ShowDialog(d) == true)
            {
                var nameslist = new List<string>();
                using (TextReader tr = new StreamReader(d.FileName))
                {
                    string name;
                    while ((name = tr.ReadLine()) != null)
                    {
                        nameslist.Add(name);
                    }
                }

                var cdlg = MessageBox.Show($"Replace current list with these names:\n{string.Join("\n", nameslist)}", "Asset Database", MessageBoxButton.YesNo);
                if (cdlg == MessageBoxResult.No)
                    return;
                FileListFilter.CustomFileList.Clear();
                var errorlist = new List<string>();
                foreach (var n in nameslist)
                {
                    string[] parts = n.Split(' ');
                    if (parts.Length >= 2)
                    {
                        FileDirPair fdp = null;
                        int key = -1;
                        var (fileName, fileDir) = (parts[0], parts[1]);
                        if (parts.Length > 2 && int.TryParse(parts[2], out key) && key >= 0 && key < FileListExtended.Count)
                        {
                            fdp = FileListExtended[key];
                            if (fdp.FileName != fileName || fdp.Directory != fileDir) fdp = null;
                        }

                        if (fdp is null)
                        {
                            fdp = FileListExtended.FirstOrDefault(t => t.FileName == fileName && t.Directory == fileDir);
                            key = fdp is not null ? FileListExtended.IndexOf(fdp) : -1;
                        }

                        if (fdp is not null && key >= 0)
                        {
                            if (!FileListFilter.CustomFileList.ContainsKey(key))
                            {
                                FileListFilter.CustomFileList.Add(key, $"{fdp.FileName} {fdp.Directory}");
                            }
                            continue;
                        }
                    }
                    errorlist.Add(n);
                }

                if (!errorlist.IsEmpty())
                {
                    MessageBox.Show($"The following files are not in the {CurrentGame} database:\n{string.Join(", ", errorlist)}");
                }
            }
        }

        private void EditCustomFileList(object obj)
        {
            var action = obj as string;
            int FileKey = -1;
            switch (action)
            {
                case "Add":
                    if (lstbx_Usages.SelectedIndex >= 0 && currentView == 1)
                    {
                        var c = (ClassUsage)lstbx_Usages.SelectedItem;
                        FileKey = c.FileKey;
                    }
                    else if (GetSelectedPanelUsage(currentView) is IAssetUsage panelUsage)
                    {
                        FileKey = panelUsage.FileKey;
                    }
                    else if (lstbx_Lines.SelectedIndex >= 0 && currentView == 8)
                    {
                        FileKey = FileListExtended.FindIndex(f => f.FileName == CurrentConvo.Item2);
                    }
                    else if (currentView == 9 && lstbx_PlotUsages.SelectedIndex >= 0)
                    {
                        var pu = (PlotUsage)lstbx_PlotUsages.SelectedItem;
                        FileKey = pu.FileKey;
                    }
                    else if (lstbx_Files.SelectedIndex >= 0 && currentView == 0)
                    {
                        foreach (var fr in lstbx_Files.SelectedItems)
                        {
                            var fileref = (FileDirPair)fr;
                            FileKey = FileListExtended.IndexOf(fileref);
                            if (!FileListFilter.CustomFileList.ContainsKey(FileKey))
                            {
                                var file = FileListExtended[FileKey];
                                FileListFilter.CustomFileList.Add(FileKey, $"{file.FileName} {file.Directory}");
                            }
                        }
                        FileKey = -1;
                    }
                    if (!expander_CustomFiles.IsExpanded)
                        expander_CustomFiles.IsExpanded = true;
                    if (FileKey >= 0 && !FileListFilter.CustomFileList.ContainsKey(FileKey))
                    {
                        var file = FileListExtended[FileKey];
                        FileListFilter.CustomFileList.Add(FileKey, $"{file.FileName} {file.Directory}");
                    }
                    SortedDictionary<int, string> orderlist = new SortedDictionary<int, string>();
                    foreach (KeyValuePair<int, string> file in FileListFilter.CustomFileList)
                    {
                        orderlist.Add(file.Key, file.Value);
                    }
                    FileListFilter.CustomFileList.Clear();
                    FileListFilter.CustomFileList.AddRange(orderlist);
                    break;
                case "Remove":
                    if (lstbx_CustomFiles.SelectedIndex >= 0 && currentView == 0)
                    {
                        var cf = (KeyValuePair<int, string>)lstbx_CustomFiles.SelectedItem;
                        FileKey = cf.Key;
                    }
                    if (FileKey >= 0 && FileListFilter.CustomFileList.ContainsKey(FileKey))
                        FileListFilter.CustomFileList.Remove(FileKey);
                    break;
                case "Clear":
                    FileListFilter.CustomFileList.Clear();
                    break;
                default:
                    break;
            }
            Filter();
        }

        public void UpdateSelectedClassUsages()
        {
            if (ShowAllClassUsages)
            {
                SelectedClassUsages = SelectedClass?.Usages.OrderBy(u => u.FileKey).ToList();
            }
            else
            {
                SelectedClassUsages = SelectedClass?.Usages.OrderBy(u => u.FileKey).Aggregate(new List<ClassUsage>(), (list, usage) =>
                {
                    if (list.Count == 0 || usage.IsDefault || list[list.Count - 1].FileKey != usage.FileKey)
                    {
                        list.Add(usage);
                    }

                    return list;
                });
            }

            RefreshUsageView(lstbx_Usages);
        }

        #endregion

        #region Scan

        // 05/02/2025 - Add .sfar
        private static List<string> SupportedFileExtensions = new List<string> { ".u", ".upk", ".sfm", ".pcc", ".cnd", ".sfar", ".bin" };

        private async void ScanGame()
        {
            try
            {
                await ScanGameAsync(CurrentGame);
            }
            catch (Exception ex)
            {
                if (!_isClosing)
                {
                    MessageBox.Show(this, $"Database generation failed:\n\n{ex.FlattenException()}", "Asset Database", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private async Task ScanGameAsync(MEGame game, bool updateUiAfterScan = true, bool showCompletionMessage = true, bool preserveBusyState = false, bool manageWindowState = true, bool showMissingGameMessage = true)
        {
            string rootPath = MEDirectories.GetDefaultGamePath(game);

            if (rootPath == null || !Directory.Exists(rootPath))
            {
                if (showMissingGameMessage)
                {
                    MessageBox.Show($"{game} has not been found. Please check your Legendary Explorer settings");
                }
                return;
            }

            rootPath = Path.GetFullPath(rootPath);

            string ShaderCacheName = game.IsLEGame() ? "RefShaderCache-PC-D3D-SM5.upk" : "RefShaderCache-PC-D3D-SM3.upk";
            List<string> files = Directory.GetFiles(rootPath, "*.*", SearchOption.AllDirectories)
                .Where(s => SupportedFileExtensions.Contains(Path.GetExtension(s.ToLower()))
                            && !s.EndsWith(ShaderCacheName))
                .ToList();

            await dumpPackages(files, game, updateUiAfterScan, showCompletionMessage, preserveBusyState, manageWindowState);
        }

        /// <summary>
        /// How many packages to scan at once. Property-only lazy scanning keeps per-package memory low (~300-400 MB
        /// peak per concurrent scan), so the count scales with available physical memory and processor count up to 24
        /// (past ~24 threads, GC and shared dictionary contention eat up further gains).
        /// </summary>
        private static int GetScanThreadCount()
        {
            const long bytesPerScan = 384L * 1024 * 1024;
            int minimum = Math.Clamp(Environment.ProcessorCount, 1, 4);
            int maximum = Math.Clamp(Environment.ProcessorCount, 1, 24);
            try
            {
                var status = new MemoryStatusEx { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatusEx>() };
                if (!GlobalMemoryStatusEx(ref status) || status.ullAvailPhys == 0)
                {
                    return minimum;
                }
                return (int)Math.Clamp((long)(status.ullAvailPhys / bytesPerScan), minimum, maximum);
            }
            catch
            {
                return minimum;
            }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [System.Runtime.InteropServices.LibraryImport("kernel32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

        private async Task dumpPackages(List<string> files, MEGame game, bool updateUiAfterScan = true, bool showCompletionMessage = true, bool preserveBusyState = false, bool manageWindowState = true)
        {
            var beginTime = DateTime.Now;
            if (manageWindowState)
            {
                TopDock.IsEnabled = false;
                MidDock.IsEnabled = false;
            }

            CurrentGame = game;
            CurrentDBPath = GetDBPath(game);
            OverallProgressMaximum = files.Count;
            OverallProgressValue = 0;
            BusyBarInd = false;
            CurrentOverallOperationText = $"Generating database for {game}...";
            bool scanCRC = menu_checkCRC.IsChecked;

            //Clear database
            ClearDataBase();
            CurrentDataBase.GenerationDate = beginTime.ToString();
            CurrentDataBase.DatabaseVersion = dbCurrentBuild;

            GeneratedDB.Clear();

            //Build filelists
            CurrentDataBase.ContentDir.Add("Unknown");
            var fileKeys = new List<(int, string)>();
            files = files.OrderBy(Path.GetFileName, StringComparer.InvariantCultureIgnoreCase).ToList();
            foreach (var f in files)
            {
                var ext = Path.GetExtension(f);
                if (ext != ".sfar")
                {
                    // File on disk.
                    var contdir = GetContentPath(new DirectoryInfo(f));
                    if (contdir == null)
                    {
                        continue;
                    }
                    var dirkey = CurrentDataBase.ContentDir.IndexOf(contdir.Name);
                    if (dirkey < 0)
                    {
                        dirkey = CurrentDataBase.ContentDir.Count;
                        CurrentDataBase.ContentDir.Add(contdir.Name);
                    }
                    var filekey = CurrentDataBase.FileList.Count;
                    CurrentDataBase.FileList.Add(new(Path.GetFileName(f), dirkey));
                    fileKeys.Add((filekey, f));
                }
                else
                {
                    // ME3 DLC package.
                    var contdir = GetContentPath(new DirectoryInfo(f));
                    if (contdir == null)
                    {
                        continue;
                    }
                    var dirkey = CurrentDataBase.ContentDir.IndexOf(contdir.Name);
                    if (dirkey < 0)
                    {
                        dirkey = CurrentDataBase.ContentDir.Count;
                        CurrentDataBase.ContentDir.Add(contdir.Name);
                    }

                    DLCPackage dlc = new DLCPackage(f);
                    foreach (var entry in dlc.Files.Where(s => SupportedFileExtensions.Contains(Path.GetExtension(s.FileName.ToLower()))))
                    {
                        var filekey = CurrentDataBase.FileList.Count;
                        CurrentDataBase.FileList.Add(new(Path.GetFileName(entry.FileName), dirkey));
                        fileKeys.Add((filekey, entry.FileName));
                        OverallProgressMaximum++;
                    }
                }
            }

            //Shuffle filekeys randomly to avoid localizations concurrently accessing
            //int n = fileKeys.Count;
            //var rng = new Random();
            //while (n > 1)
            //{
            //    n--;
            //    int k = rng.Next(n + 1);
            //    var value = fileKeys[k];
            //    fileKeys[k] = fileKeys[n];
            //    fileKeys[n] = value;
            //}

            IsBusy = true;
            BusyHeader = $"Generating database for {game}";
            int completedFiles = 0;
            int totalFiles = fileKeys.Count;
            OverallProgressMaximum = totalFiles;
            long lastUiUpdateTick = 0;
            ProcessingQueue = new ActionBlock<SingleFileScanner>(x =>
            {
                if (x.DumpCanceled)
                {
                    return;
                }
                x.DumpPackageFile(game, GeneratedDB);
                int done = Interlocked.Increment(ref completedFiles);
                long now = Environment.TickCount64;
                long prev = Volatile.Read(ref lastUiUpdateTick);
                // Throttle UI updates to ~10 Hz (plus final file) so ConcurrentDictionary.Count locks and taskbar
                // COM calls do not contend with worker threads when scanning hundreds of packages per second.
                if (done == totalFiles || (now - prev >= 100 && Interlocked.CompareExchange(ref lastUiUpdateTick, now, prev) == prev))
                {
                    string progressSummary = GeneratedDB.GetProgressString();
                    Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (done < OverallProgressValue)
                        {
                            return;
                        }
                        OverallProgressValue = done;
                        string currentStatus = $"Scanning {done}/{totalFiles} files";
                        if (_isGeneratingAllDatabases)
                        {
                            SetAllGamesScanStatus(game, currentStatus);
                        }

                        BusyText = $"{game}: {currentStatus}\n\n{progressSummary}";
                    });
                }
            }, new ExecutionDataflowBlockOptions { MaxDegreeOfParallelism = GetScanThreadCount() });

            AllDumpingItems = new List<SingleFileScanner>();
            var scanOptions = new AssetDBScanOptions(scanCRC, CurrentDataBase.Localization);
            foreach (var fkey in fileKeys)
            {
                var threadtask = new SingleFileScanner(fkey.Item2, fkey.Item1, scanOptions);
                AllDumpingItems.Add(threadtask); //For setting cancelation value
                ProcessingQueue.Post(threadtask); // Post all items to the block
            }

            Exception caughtException = null;
            bool wasCanceled = false;
            isProcessing = true;
            try
            {
                ProcessingQueue.Complete(); // Signal completion
                CommandManager.InvalidateRequerySuggested();
                await ProcessingQueue.Completion;
            }
            catch (Exception e)
            {
                caughtException = e;
            }
            finally
            {
                wasCanceled = DumpCanceled || _isClosing;
                if (DumpCanceled)
                {
                    DumpCanceled = false;
                    BusyHeader = "Dump canceled. ";
                    if (_isGeneratingAllDatabases)
                    {
                        SetAllGamesScanStatus(game, "Canceled");
                    }
                }
                else
                {
                    OverallProgressValue = 100;
                    OverallProgressMaximum = 100;
                    BusyHeader = "Dump completed. ";
                }

                TaskbarHelper.SetProgressState(TaskbarProgressBarState.NoProgress);
            }

            if (caughtException != null || wasCanceled)
            {
                GeneratedDB.Clear();
                CurrentOverallOperationText = wasCanceled ? "Database generation canceled" : "Database generation failed";
                if (!preserveBusyState)
                {
                    IsBusy = false;
                }
                isProcessing = false;
                if (manageWindowState)
                {
                    TopDock.IsEnabled = true;
                    MidDock.IsEnabled = true;
                }
                CommandManager.InvalidateRequerySuggested();
                if (caughtException != null && !wasCanceled)
                {
                    throw caughtException;
                }
                return;
            }

            BusyHeader += "Collating and sorting the database";
            BusyText = "Please wait...";
            BusyBarInd = true;
            if (_isGeneratingAllDatabases)
            {
                SetAllGamesScanStatus(game, "Collating and sorting");
            }
            CommandManager.InvalidateRequerySuggested();

            try
            {
                AssetDB pdb = await Task.Run(GeneratedDB.CollateDataBase);
                GeneratedDB.Clear();
                if (_isClosing)
                {
                    return;
                }

                //Add and sort Classes
                CurrentDataBase.AddRecords(pdb);
                _lineUsageDisplayCache = new();
                RebuildConversationLookup();
                RebuildMorphFaceAssets();

                if (updateUiAfterScan)
                {
                    var dlcs = MELoadedDLC.GetDLCNamesWithMounts(game);
                    dlcs["BioGame"] = 0;
                    var fileEntries = new List<FileDirPair>(CurrentDataBase.FileList.Count);
                    foreach ((string fileName, int directoryKey) in CurrentDataBase.FileList)
                    {
                        var cd = CurrentDataBase.ContentDir[directoryKey];
                        int mount = -1;
                        if (!dlcs.TryGetValue(cd, out mount))
                        {
                            mount = -1;
                        }
                        fileEntries.Add(new(fileName, cd, mount));
                    }
                    FileListExtended.ReplaceAll(fileEntries);
                    StartBuildFilePathIndexAsync(game);

                    AssetFilters.MaterialFilter.LoadFromDatabase(CurrentDataBase);
                    RefreshMaterialUsageDropdownFilters();
                    RefreshMaterialTextureDropdownFilters();
                    RefreshTextureDropdownFilters();
                    StartLoadTlkDataAsync(game, Localization);
                }

                Settings.AssetDBGame = CurrentDataBase.Game.ToString();
                if (_isGeneratingAllDatabases)
                {
                    SetAllGamesScanStatus(game, "Saving database");
                }

                await SaveDatabaseAsync(preserveBusyState, suppressFinalSummary: preserveBusyState || !updateUiAfterScan);
            }
            finally
            {
                isProcessing = false;
                if (manageWindowState)
                {
                    TopDock.IsEnabled = true;
                    MidDock.IsEnabled = true;
                }
                if (!preserveBusyState)
                {
                    IsBusy = false;
                }
                CommandManager.InvalidateRequerySuggested();
            }

            if (_isClosing)
            {
                return;
            }

            var elapsed = DateTime.Now - beginTime;
            if (showCompletionMessage)
            {
                MessageBox.Show(this, $"{game} Database generated in {elapsed:mm\\:ss}");
            }

            MemoryAnalyzer.ForceFullGC(true);
            if (updateUiAfterScan)
            {
                // 08/27/2023 - Removed !IsGame1() check on GetConvoLinesBackground()
                GetConvoLinesBackground();
                CurrentDataBase.PlotUsages.LoadPlotPaths(game);
                RefreshFavoritePlotCollections(game);
            }
        }

        #region Cutscene corpus

        private CancellationTokenSource _cutsceneCorpusCancellation;

        /// <summary>
        /// Separate from the asset database scan: writes the LE3 cutscene corpus (JSONL files for agents) to a folder.
        /// </summary>
        private async void GenerateCutsceneCorpus(bool rebuild)
        {
            if (_cutsceneCorpusCancellation is not null || isProcessing)
            {
                return;
            }

            string outputDirectory = CutsceneCorpus.CutsceneCorpusBuilder.DefaultOutputDirectory(MEGame.LE3);
            MessageBoxResult choice = MessageBox.Show(this,
                $"Build the LE3 cutscene corpus in:\n{outputDirectory}\n\n" +
                (rebuild ? "Every package will be rescanned.\n\n" : "Unchanged packages are reused from the last run.\n\n") +
                "Yes = use this folder, No = choose another folder, Cancel = stop.",
                "Cutscene Corpus", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Cancel)
            {
                return;
            }
            if (choice == MessageBoxResult.No)
            {
                var folderDialog = new OpenFolderDialog { Title = "Cutscene corpus output folder", Multiselect = false };
                if (folderDialog.ShowDialog(this) != true)
                {
                    return;
                }
                outputDirectory = folderDialog.FolderName;
            }

            _cutsceneCorpusCancellation = new CancellationTokenSource();
            TopDock.IsEnabled = false;
            MidDock.IsEnabled = false;
            IsBusy = true;
            BusyHeader = "Building cutscene corpus (LE3)";
            BusyText = "Starting...";
            BusyBarInd = true;
            CommandManager.InvalidateRequerySuggested();
            var progress = new Progress<string>(message => BusyText = message);
            try
            {
                CutsceneCorpus.CorpusManifest manifest = await CutsceneCorpus.CutsceneCorpusBuilder.BuildAsync(
                    new CutsceneCorpus.CutsceneCorpusOptions
                    {
                        Game = MEGame.LE3,
                        OutputDirectory = outputDirectory,
                        UseCache = !rebuild
                    }, progress, _cutsceneCorpusCancellation.Token);

                if (!_isClosing)
                {
                    string counts = string.Join("\n", manifest.Counts.Select(pair => $"{pair.Key}: {pair.Value:N0}"));
                    MessageBoxResult open = MessageBox.Show(this,
                        $"Cutscene corpus written in {manifest.ScanSeconds:0}s ({manifest.FilesScanned} packages scanned, {manifest.FilesFromCache} from cache, {manifest.ErrorCount} errors).\n\n{counts}\n\nOpen the folder?",
                        "Cutscene Corpus", MessageBoxButton.YesNo, MessageBoxImage.Information);
                    if (open == MessageBoxResult.Yes)
                    {
                        OpenCutsceneCorpusFolder(outputDirectory);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                if (!_isClosing)
                {
                    MessageBox.Show(this, "Cutscene corpus build canceled. Packages already scanned are cached for the next run.",
                        "Cutscene Corpus", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception exception)
            {
                if (!_isClosing)
                {
                    MessageBox.Show(this, $"Cutscene corpus build failed:\n{exception.Message}", "Cutscene Corpus",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            finally
            {
                _cutsceneCorpusCancellation.Dispose();
                _cutsceneCorpusCancellation = null;
                IsBusy = false;
                BusyBarInd = false;
                TopDock.IsEnabled = true;
                MidDock.IsEnabled = true;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private static void OpenCutsceneCorpusFolder(string directory = null)
        {
            directory ??= CutsceneCorpus.CutsceneCorpusBuilder.DefaultOutputDirectory(MEGame.LE3);
            Directory.CreateDirectory(directory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
        }

        #endregion

        private void CancelDump(object obj)
        {
            _cutsceneCorpusCancellation?.Cancel();
            DumpCanceled = true;
            AllDumpingItems?.ForEach(x => x.DumpCanceled = true);
            CommandManager.InvalidateRequerySuggested(); //Refresh commands
        }

        public void CopyUsagesFromPanel(AssetUsagesPanel panel)
        {
            if (panel == null || FileListExtended == null || !FileListExtended.Any())
                return;

            IEnumerable<IAssetUsage> usages = panel.internalListBox?.Items.OfType<IAssetUsage>()
                ?? panel.UsagesSource as IEnumerable<IAssetUsage>;
            if (usages == null)
                return;

            var text = string.Join("\n", usages
                .Where(x => x.FileKey >= 0 && x.FileKey < FileListExtended.Count)
                .Select(x => FileListExtended[x.FileKey]?.FileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Distinct());
            CopyTextToClipboard(text);
        }

        internal static void CopyTextToClipboard(string text)
        {
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Error copying to clipboard", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private IAssetUsage GetSelectedPanelUsage(int view)
        {
            return view switch
            {
                2 => materialsUsagesPanel.SelectedItem as IAssetUsage,
                3 => meshesUsagesPanel.SelectedItem as IAssetUsage,
                4 => texturesUsagesPanel.SelectedItem as IAssetUsage,
                5 => animationsUsagesPanel.SelectedItem as IAssetUsage,
                6 => vfxUsagesPanel.SelectedItem as IAssetUsage,
                7 => guiUsagesPanel.SelectedItem as IAssetUsage,
                10 => sequenceEventsUsagesPanel.SelectedItem as IAssetUsage,
                12 => actorsUsagesPanel.SelectedItem as IAssetUsage,
                13 => gestureTracksUsagesPanel.SelectedItem as IAssetUsage,
                14 => trackPropsUsagesPanel.SelectedItem as IAssetUsage,
                15 => morphUsagesPanel.SelectedItem as IAssetUsage,
                _ => null
            };
        }


        private void Animation_PlayInAssetViewer(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.DataContext is AnimationRecord ar)
            {
                var usage = ar.AssetUsages.FirstOrDefault();
                if (usage == null) return;
                var fpath = GetFilePath(usage.FileKey);
                if (GameController.IsGameOpen(CurrentGame) && !string.IsNullOrEmpty(fpath) && File.Exists(fpath))
                {
                    Debug.WriteLine($"File exists: {fpath}");
                    using var package = MEPackageHandler.OpenMEPackage(fpath);
                    if (package.TryGetUExport(usage.UIndex, out var export) && AssetViewerWindow.SupportsAsset(export))
                    {
                        AssetViewerWindow.PreviewAsset(export);
                    }
                }
                else
                {
                    Debug.WriteLine($"File doesn't exist: {fpath}");
                }
            }
        }

        private void VFX_PlayInAssetViewer(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.DataContext is ParticleSysRecord psr)
            {
                var usage = psr.AssetUsages.FirstOrDefault();
                if (usage == null) return;
                var fpath = GetFilePath(usage.FileKey);
                if (GameController.IsGameOpen(CurrentGame) && !string.IsNullOrEmpty(fpath) && File.Exists(fpath))
                {
                    Debug.WriteLine($"File exists: {fpath}");
                    using var package = MEPackageHandler.OpenMEPackage(fpath);
                    if (package.TryGetUExport(usage.UIndex, out var export) && AssetViewerWindow.SupportsAsset(export))
                    {
                        AssetViewerWindow.PreviewAsset(export);
                    }
                }
                else
                {
                    Debug.WriteLine($"File doesn't exist: {fpath}");
                }
            }
        }

        private void Mesh_PlayInAssetViewer(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.DataContext is MeshRecord psr)
            {
                var usage = psr.AssetUsages.FirstOrDefault();
                if (usage == null) return;
                var fpath = GetFilePath(usage.FileKey);
                if (GameController.IsGameOpen(CurrentGame) && !string.IsNullOrEmpty(fpath) && File.Exists(fpath))
                {
                    Debug.WriteLine($"File exists: {fpath}");
                    using var package = MEPackageHandler.OpenMEPackage(fpath);
                    if (package.TryGetUExport(usage.UIndex, out var export) && AssetViewerWindow.SupportsAsset(export))
                    {
                        AssetViewerWindow.PreviewAsset(export);
                    }
                }
                else
                {
                    Debug.WriteLine($"File doesn't exist: {fpath}");
                }
            }
        }

        private void SelectedMaterial_Changed(object sender, SelectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(HasSelectedMaterialRecord));
            MaterialEditorExportLoader_Control?.UnloadExport();
            materialPreviewPcc?.Dispose();
            materialPreviewPcc = null;
            if (sender is ListBoxScroll lbs && lbs.SelectedItem is MaterialRecord mr)
            {
                var usage = mr.Usages.FirstOrDefault();
                if (usage != null)
                {
                    var (fileListIndex, expUIndex, _) = usage;
                    string filePath = GetFilePath(fileListIndex);
                    if (string.IsNullOrEmpty(filePath))
                    {
                        return;
                    }
                    var pcc = fetchPackage(filePath, fileListIndex, null);
                    if (pcc != null)
                    {
                        MaterialEditorExportLoader materialEditor = EnsureMaterialEditorControl();
                        if (materialEditor != null && pcc.IsUExport(expUIndex) && pcc.GetUExport(expUIndex) is ExportEntry exp && materialEditor.CanParse(exp))
                        {
                            // Keep package alive while MaterialEditorExportLoader holds CurrentLoadedExport and runs async checks.
                            materialPreviewPcc = pcc;
                            materialEditor.LoadExport(exp);
                        }
                        else
                        {
                            pcc.Dispose();
                        }
                    }
                    else
                    {
                        MessageBox.Show($"File not found: {filePath}");
                    }
                }
            }
        }

        private void SelectedMaterial_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_isMaterialSelectionMode)
            {
                ConfirmSelectedMaterial();
            }
        }

        private void SelectMaterialButton_Click(object sender, RoutedEventArgs e)
        {
            ConfirmSelectedMaterial();
        }

        private void CancelMaterialSelectionButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ConfirmSelectedMaterial()
        {
            if (lstbx_Materials?.SelectedItem is not MaterialRecord materialRecord)
            {
                return;
            }

            SelectedMaterialDialogResult = new MaterialSelectionResult(materialRecord);

            if (_isMaterialSelectionMode)
            {
                _materialSelectionHandler?.Invoke(SelectedMaterialDialogResult);
                Close();
                return;
            }

            DialogResult = true;
        }

        private void Material_LoadInLiveMaterialEditor(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.DataContext is MaterialRecord mr && LELiveLevelEditorWindow.Instance(CurrentGame) != null)
            {
                var usage = mr.AssetUsages.FirstOrDefault();
                if (usage == null) return;
                var fpath = GetFilePath(usage.FileKey);
                if (GameController.IsGameOpen(CurrentGame) && !string.IsNullOrEmpty(fpath) && File.Exists(fpath))
                {
                    using var package = MEPackageHandler.OpenMEPackage(fpath);
                    if (package.TryGetUExport(usage.UIndex, out var export))
                    {
                        LELiveLevelEditorWindow.Instance(CurrentGame).SetCustomMaterial(export);
                    }
                }
                else
                {
                    Debug.WriteLine($"File doesn't exist: {fpath}");
                }
            }
        }

        private DirectoryInfo GetContentPath(DirectoryInfo directory)
        {
            if (directory == null)
            {
                return null;
            }
            var parent = directory.Parent;
            if (!directory.Name.StartsWith("Cooked"))
            {
                return GetContentPath(parent);
            }
            else
            {
                return parent;
            }
        }

        #endregion
    }

    public class FileIndexToNameConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is null || values.Length < 3
                || values[0] is not int fileindex
                || values[2] is not int export)
            {
                return string.Empty;
            }
            var listofFiles = values[1] as ObservableCollectionExtended<AssetDatabaseWindow.FileDirPair>;
            if (listofFiles == null || fileindex < 0 || fileindex >= listofFiles.Count || listofFiles.Count == 0)
            {
                return "Error: file name not found";
            }
            (string fileName, string directory, int mount) = listofFiles[fileindex];
            string suffix = values.Length > 3 && values[3] is TagUsage tagUsage
                ? $" — {tagUsage.ObjectName} ({tagUsage.ClassName}, {tagUsage.ContextDisplay}: {tagUsage.Reference})"
                : string.Empty;
            return $"{fileName}  # {export}   {directory}{suffix} ";
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return null; //not needed
        }
    }

    public class ConvoLineSpeakerConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values[0] is not ConvoLine line || values[1] is not AssetDatabaseWindow window)
            {
                return values[0] is ConvoLine fallbackLine ? fallbackLine.Speaker : string.Empty;
            }

            return window.GetSpeakerDisplay(line) ?? line.Speaker;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return null;
        }
    }

    public class TagDisplayConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is null || values.Length == 0 || values[0] is not string tag || string.IsNullOrWhiteSpace(tag))
            {
                return string.Empty;
            }

            MEGame game = values.Length > 1 && values[1] is MEGame parsedGame ? parsedGame : MEGame.Unknown;
            return ActorTagLookup.FormatTag(tag, game);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => null;
    }

    public class ActorOrTagListDisplayConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is null || values.Length == 0)
            {
                return string.Empty;
            }

            MEGame game = values.Length > 1 && values[1] is MEGame parsedGame ? parsedGame : MEGame.Unknown;
            return values[0] switch
            {
                TagRecord tagRecord => ActorTagLookup.FormatTag(tagRecord.Tag, game),
                ActorRecord actorRecord => actorRecord.SearchDisplayName,
                _ => string.Empty
            };
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => null;
    }

    public class ConvoLineFileConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length >= 2
                && values[0] is ConvoLine line
                && values[1] is AssetDatabaseWindow window)
            {
                return string.Equals(parameter as string, "Location", StringComparison.OrdinalIgnoreCase)
                    ? window.GetLineLocationDisplay(line) ?? string.Empty
                    : window.GetLineFileDisplay(line) ?? string.Empty;
            }

            return "";
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return null;
        }
    }

    public interface IGestureNodeTlkResolver
    {
        string GetGestureNodeTlkString(GestureTrackRecord track);
    }

    public class GestureTrackNodeTlkConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is null || values.Length < 2
                || values[0] is not GestureTrackRecord track
                || values[1] is not IGestureNodeTlkResolver resolver)
            {
                return string.Empty;
            }

            return resolver.GetGestureNodeTlkString(track) ?? string.Empty;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return null;
        }
    }

    public class ConvoLineUsageEntriesConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length >= 2
                && values[0] is ConvoLine line
                && values[1] is AssetDatabaseWindow window)
            {
                return window.GetLineUsageEntries(line);
            }

            return new AssetDatabaseWindow.ConvoLineUsageDisplayGroup();
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return null;
        }
    }

}
