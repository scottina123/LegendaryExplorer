using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.UnrealScript;
using LegendaryExplorerCore.UnrealScript.Compiling.Errors;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorer.Tools.ConditionalsEditor.NodeView;
using Microsoft.Win32;
using LegendaryExplorer.SharedUI.Controls;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using MessageBoxResult = System.Windows.MessageBoxResult;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace LegendaryExplorer.Tools.ConditionalsEditor
{
    /// <summary>
    /// Interaction logic for ConditionalsEditorWindow.xaml
    /// </summary>
    public partial class ConditionalsEditorWindow : TrackingNotifyPropertyChangedWindowBase, IRecents
    {
        #region DependencyProperties

        public int HexBoxMinWidth
        {
            get => (int)GetValue(HexBoxMinWidthProperty);
            set => SetValue(HexBoxMinWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMinWidthProperty = DependencyProperty.Register(
            nameof(HexBoxMinWidth), typeof(int), typeof(ConditionalsEditorWindow), new PropertyMetadata(default(int)));

        public int HexBoxMaxWidth
        {
            get => (int)GetValue(HexBoxMaxWidthProperty);
            set => SetValue(HexBoxMaxWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMaxWidthProperty = DependencyProperty.Register(
            nameof(HexBoxMaxWidth), typeof(int), typeof(ConditionalsEditorWindow), new PropertyMetadata(default(int)));

        public bool HideHexBox
        {
            get => (bool)GetValue(HideHexBoxProperty);
            set => SetValue(HideHexBoxProperty, value);
        }
        public static readonly DependencyProperty HideHexBoxProperty = DependencyProperty.Register(
            nameof(HideHexBox), typeof(bool), typeof(ConditionalsEditorWindow), new PropertyMetadata(false, (obj, e) =>
            {
                var window = (ConditionalsEditorWindow)obj;
                if ((bool)e.NewValue)
                {
                    window.hexboxContainer.Visibility = window.HexProps_GridSplitter.Visibility = Visibility.Collapsed;
                    window.HexboxColumn_GridSplitter_ColumnDefinition.Width = new GridLength(0);
                    window.HexboxColumnDefinition.MinWidth = 0;
                    window.HexboxColumnDefinition.MaxWidth = 0;
                    window.HexboxColumnDefinition.Width = new GridLength(0);
                }
                else
                {
                    window.hexboxContainer.Visibility = window.HexProps_GridSplitter.Visibility = Visibility.Visible;
                    window.HexboxColumnDefinition.Width = new GridLength(window.HexBoxMinWidth);
                    window.HexboxColumn_GridSplitter_ColumnDefinition.Width = new GridLength(1);
                    window.HexboxColumnDefinition.bind(ColumnDefinition.MinWidthProperty, window, nameof(HexBoxMinWidth));
                    window.HexboxColumnDefinition.bind(ColumnDefinition.MaxWidthProperty, window, nameof(HexBoxMaxWidth));
                }
            }));

        #endregion

        public const string CNDFileFilter = "ME3/LE3 conditional file|*.cnd";
        public const string PackageFileFilter = "LE1/LE2 conditional package (*.pcc)|*.pcc|ME1/ME2 conditional package (*.pcc;*.u;*.upk)|*.pcc;*.u;*.upk";
        public const string AllConditionalsFileFilter = "All conditional files (*.cnd;*.pcc;*.u;*.upk)|*.cnd;*.pcc;*.u;*.upk|ME3/LE3 conditional file (*.cnd)|*.cnd|LE1/LE2 conditional package (*.pcc)|*.pcc";
        private const string ConditionalsDragFormat = "LegendaryExplorer.ConditionalsEditor.Conditional";
        private static readonly string[] VanillaConditionalFiles =
        [
            "Conditionals.cnd",
            "ConditionalsDLC_EXP_Pack001.cnd",
            "ConditionalsDLC_EXP_Pack002.cnd",
            "ConditionalsDLC_EXP_Pack003.cnd",
            "ConditionalsDLC_CON_END.cnd",
            "ConditionalsDLC_HEN_PR.cnd",
            "ConditionalsDLC_Shared.cnd"
        ];

        private readonly Guid _windowInstanceId = Guid.NewGuid();
        private Point? _conditionalsDragStartPoint;
        private CondListEntry _draggedConditional;
        private bool _isDisplayingCondition;
        private bool _isInitializingGraphView;
        private bool _isSyncingViewModeRadio;
        private bool _isUpdatingLabelTextBox;
        private bool _hasDeletedEntries;
        private bool _isClosing;
        private double _referencesPaneWidth = 280;
        private int _referencesLoadVersion;
        private bool _isLoadingReferences;
        private bool _isReferencesDbMissingOrOutdated;
        private string _referencesLoadError;
        private MEGame _referencesTargetGame = MEGame.LE3;
        private PlotReferencesSnapshot _referencesSnapshot;
        private IReadOnlyList<PlotReferenceItem> _allSelectedCondReferences = Array.Empty<PlotReferenceItem>();

        public ObservableCollectionExtended<CondListEntry> Conditionals { get; } = new();
        public ObservableCollectionExtended<PlotReferenceItem> FilteredCondReferences { get; } = new();

        private CondListEntry _selectedCond;
        public CondListEntry SelectedCond
        {
            get => _selectedCond;
            set
            {
                CommitPendingLabelEdit();
                CaptureActiveDraft();
                if (SetProperty(ref _selectedCond, value))
                {
                    SyncLabelTextBox();
                    if (_selectedCond is null)
                    {
                        _isDisplayingCondition = true;
                        ConditionalTextBox.Text = "";
                        _isDisplayingCondition = false;
                        hexBox.ByteProvider = new ReadOptimizedByteProvider();
                        GraphViewControl.DataContext = null;
                        NodeViewControl.DataContext = null;
                        compilationMsgBox.Clear();
                    }
                    else
                    {
                        if (_activeViewMode == ConditionalEditorViewMode.Graph)
                        {
                            SwitchToGraphView();
                        }
                        else if (_activeViewMode == ConditionalEditorViewMode.Nodes)
                        {
                            SwitchToNodeView();
                        }
                        DisplayCondition();
                        compilationMsgBox.Text = _selectedCond.CompilationErrors ?? string.Empty;
                    }
                    RefreshSelectedConditionalReferences();
                }
            }
        }

        private CNDFile _file;
        public CNDFile File
        {
            get => _file;
            set
            {
                if (SetProperty(ref _file, value))
                {
                    OnPropertyChanged(nameof(IsFileLoaded));
                    OnPropertyChanged(nameof(IsPackageMode));
                    OnPropertyChanged(nameof(CurrentGame));
                    UpdateReferencesPaneLayout();
                    UpdateReferencesPresentation();
                }
            }
        }

        private IMEPackage _packageFile;
        public IMEPackage PackageFile
        {
            get => _packageFile;
            private set
            {
                if (SetProperty(ref _packageFile, value))
                {
                    OnPropertyChanged(nameof(IsFileLoaded));
                    OnPropertyChanged(nameof(IsPackageMode));
                    OnPropertyChanged(nameof(CurrentGame));
                    UpdateReferencesPaneLayout();
                    UpdateReferencesPresentation();
                }
            }
        }

        private ExportEntry _conditionalsClassExport;
        private FileLib _packageFileLib;
        private UnrealScriptOptionsPackage _packageUsop;

        public bool IsFileLoaded => File != null || PackageFile != null;
        public bool IsPackageMode => PackageFile != null;
        public MEGame CurrentGame => PackageFile != null
            ? PackageFile.Game
            : AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(CurrentFilePath, MEGame.LE3);

        private string _currentFileName;
        public string CurrentFileName
        {
            get => _currentFileName;
            set => SetProperty(ref _currentFileName, value);
        }

        private string _currentFilePath;
        public string CurrentFilePath
        {
            get => _currentFilePath;
            set
            {
                if (SetProperty(ref _currentFilePath, value))
                {
                    OnPropertyChanged(nameof(CurrentLastSavedText));
                }
            }
        }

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

        private string _assetDbUpdateStatus;
        public string AssetDbUpdateStatus
        {
            get => _assetDbUpdateStatus;
            set => SetProperty(ref _assetDbUpdateStatus, value);
        }

        private bool _showReferencesPane;
        public bool ShowReferencesPane
        {
            get => _showReferencesPane;
            set
            {
                if (SetProperty(ref _showReferencesPane, value))
                {
                    if (IsLoaded)
                    {
                        Settings.ConditionalsEditor_ShowReferencesPane = value;
                        Settings.Save();
                    }
                    UpdateReferencesPaneLayout();
                    if (value && IsFileLoaded && !_isLoadingReferences)
                    {
                        EnsureReferencesLoadedForCurrentFile(forceReload: false);
                    }
                }
            }
        }

        private string _referencesFilterText = string.Empty;
        public string ReferencesFilterText
        {
            get => _referencesFilterText;
            set
            {
                if (SetProperty(ref _referencesFilterText, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(HasReferencesFilterText));
                    ApplyReferencesFilter();
                }
            }
        }

        public bool HasReferencesFilterText => !string.IsNullOrWhiteSpace(ReferencesFilterText);

        private PlotReferenceItem _selectedCondReference;
        public PlotReferenceItem SelectedCondReference
        {
            get => _selectedCondReference;
            set => SetProperty(ref _selectedCondReference, value);
        }

        private string _referencesToggleText = "References";
        public string ReferencesToggleText
        {
            get => _referencesToggleText;
            set => SetProperty(ref _referencesToggleText, value);
        }

        private string _referencesHeaderText = "References";
        public string ReferencesHeaderText
        {
            get => _referencesHeaderText;
            set => SetProperty(ref _referencesHeaderText, value);
        }

        private string _referencesHeaderToolTip = "Shows all files in the Asset Database that reference this conditional";
        public string ReferencesHeaderToolTip
        {
            get => _referencesHeaderToolTip;
            set => SetProperty(ref _referencesHeaderToolTip, value);
        }

        private string _referencesStatusMessage;
        public string ReferencesStatusMessage
        {
            get => _referencesStatusMessage;
            set
            {
                if (SetProperty(ref _referencesStatusMessage, value))
                {
                    OnPropertyChanged(nameof(HasReferencesStatusMessage));
                    OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                }
            }
        }

        public bool HasReferencesStatusMessage => !string.IsNullOrEmpty(ReferencesStatusMessage);

        public bool ShowOpenAssetDatabaseAction => _isReferencesDbMissingOrOutdated && HasReferencesStatusMessage;

        private string _referencesFooterText = "Asset Database";
        public string ReferencesFooterText
        {
            get => _referencesFooterText;
            set => SetProperty(ref _referencesFooterText, value);
        }

        private string _conditionalsFilterText = string.Empty;
        public string ConditionalsFilterText
        {
            get => _conditionalsFilterText;
            set
            {
                if (SetProperty(ref _conditionalsFilterText, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(HasConditionalsFilterText));
                    RefreshConditionalsFilter();
                }
            }
        }

        public bool HasConditionalsFilterText => !string.IsNullOrWhiteSpace(ConditionalsFilterText);

        private bool _filterConditionalIds = true;
        public bool FilterConditionalIds
        {
            get => _filterConditionalIds;
            set
            {
                if (SetProperty(ref _filterConditionalIds, value))
                {
                    RefreshConditionalsFilter();
                }
            }
        }

        private bool _filterBiowareNames = true;
        public bool FilterBiowareNames
        {
            get => _filterBiowareNames;
            set
            {
                if (SetProperty(ref _filterBiowareNames, value))
                {
                    RefreshConditionalsFilter();
                }
            }
        }

        private bool _filterSemanticNames = true;
        public bool FilterSemanticNames
        {
            get => _filterSemanticNames;
            set
            {
                if (SetProperty(ref _filterSemanticNames, value))
                {
                    RefreshConditionalsFilter();
                }
            }
        }

        public string CurrentLastSavedText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(CurrentFilePath) && System.IO.File.Exists(CurrentFilePath))
                {
                    return $"Last saved at {System.IO.File.GetLastWriteTime(CurrentFilePath):G}";
                }

                return string.Empty;
            }
        }

        public ConditionalsEditorWindow() : base("Conditionals Editor", true)
        {
            _showReferencesPane = Settings.ConditionalsEditor_ShowReferencesPane;
            LoadCommands();
            InitializeComponent();
            HideHexBox = true;
            PopulateVanillaConditionalsMenu();
            RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile, AllConditionalsFileFilter);
            UpdateReferencesPaneLayout();
            UpdateReferencesPresentation();
        }

        private void PopulateVanillaConditionalsMenu()
        {
            var le3Menu = new MenuItem { Header = "LE3 (.cnd)" };
            foreach (string fileName in VanillaConditionalFiles)
            {
                var menuItem = new MenuItem
                {
                    Header = fileName,
                    Tag = fileName
                };
                menuItem.Click += VanillaConditionalMenuItem_Click;
                le3Menu.Items.Add(menuItem);
            }
            VanillaConditionals_MenuItem.Items.Add(le3Menu);

            var le2Menu = new MenuItem { Header = "LE2 (PlotManager / DLC Startup)" };
            le2Menu.Items.Add(new MenuItem { Header = "Loading...", IsEnabled = false });
            le2Menu.SubmenuOpened += (_, _) => PopulatePackageConditionalsSubmenu(le2Menu, MEGame.LE2);
            VanillaConditionals_MenuItem.Items.Add(le2Menu);

            var le1Menu = new MenuItem { Header = "LE1 (PlotManager)" };
            le1Menu.Items.Add(new MenuItem { Header = "Loading...", IsEnabled = false });
            le1Menu.SubmenuOpened += (_, _) => PopulatePackageConditionalsSubmenu(le1Menu, MEGame.LE1);
            VanillaConditionals_MenuItem.Items.Add(le1Menu);
        }

        private void PopulatePackageConditionalsSubmenu(MenuItem parentMenu, MEGame game)
        {
            parentMenu.Items.Clear();

            string gamePath = MEDirectories.GetDefaultGamePath(game);
            if (string.IsNullOrWhiteSpace(gamePath) || !Directory.Exists(gamePath))
            {
                parentMenu.Items.Add(new MenuItem
                {
                    Header = $"({game} install path not configured)",
                    IsEnabled = false
                });
                return;
            }

            List<string> officialCandidates = BioAutoConditionalsHelper.EnumerateConditionalPackagesForGame(game, includeModDlc: false);
            var officialPaths = new HashSet<string>(officialCandidates, StringComparer.OrdinalIgnoreCase);

            var basegameItems = new List<string>();
            var officialDlcItems = new List<string>();
            foreach (string path in officialCandidates)
            {
                if (!BioAutoConditionalsHelper.PackageContainsConditionals(path))
                {
                    continue;
                }

                string contentDir = AssetDatabaseFilePathResolver.GetContentDirectoryName(path);
                if (string.IsNullOrEmpty(contentDir) || contentDir.Equals("BIOGame", StringComparison.OrdinalIgnoreCase))
                {
                    basegameItems.Add(path);
                }
                else
                {
                    officialDlcItems.Add(path);
                }
            }

            foreach (string path in basegameItems)
            {
                AddPackageMenuItem(parentMenu, Path.GetFileName(path), path);
            }

            if (officialDlcItems.Count > 0)
            {
                if (basegameItems.Count > 0)
                {
                    parentMenu.Items.Add(new Separator());
                }

                foreach (string path in officialDlcItems.OrderBy(p => AssetDatabaseFilePathResolver.GetContentDirectoryName(p), StringComparer.OrdinalIgnoreCase))
                {
                    string dlcName = AssetDatabaseFilePathResolver.GetContentDirectoryName(path);
                    AddPackageMenuItem(parentMenu, $"{dlcName} — {Path.GetFileName(path)}", path);
                }
            }

            List<string> modDlcItems = BioAutoConditionalsHelper.EnumerateConditionalPackagesForGame(game, includeModDlc: true)
                .Where(p => !officialPaths.Contains(p) && BioAutoConditionalsHelper.PackageContainsConditionals(p))
                .OrderBy(p => AssetDatabaseFilePathResolver.GetContentDirectoryName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (modDlcItems.Count > 0)
            {
                parentMenu.Items.Add(new Separator());
                var modSubmenu = new MenuItem { Header = "Installed Mod DLCs" };
                foreach (string path in modDlcItems)
                {
                    string dlcName = AssetDatabaseFilePathResolver.GetContentDirectoryName(path);
                    string label = string.IsNullOrEmpty(dlcName)
                        ? Path.GetFileName(path)
                        : $"{dlcName} — {Path.GetFileName(path)}";
                    AddPackageMenuItem(modSubmenu, label, path);
                }
                parentMenu.Items.Add(modSubmenu);
            }

            if (parentMenu.Items.Count == 0)
            {
                parentMenu.Items.Add(new MenuItem
                {
                    Header = $"(No {game} conditional packages found)",
                    IsEnabled = false
                });
            }
        }

        private void AddPackageMenuItem(MenuItem parentMenu, string header, string filePath)
        {
            var item = new MenuItem
            {
                Header = header.Replace("_", "__"),
                Tag = filePath,
                ToolTip = filePath
            };
            item.Click += VanillaPackageMenuItem_Click;
            parentMenu.Items.Add(item);
        }

        private void VanillaPackageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { Tag: string filePath } && System.IO.File.Exists(filePath))
            {
                LoadFile(filePath);
            }
        }

        private static bool TryFindVanillaConditionalFile(string fileName, out string filePath)
        {
            var loadedFiles = MELoadedFiles.GetFilesLoadedInGame(
                MEGame.LE3,
                forceReload: true,
                additionalExtensions: [".cnd"],
                includeModDLC: false);
            return loadedFiles.TryGetValue(fileName, out filePath);
        }

        private void VanillaConditionalMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string fileName })
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(MEDirectories.GetDefaultGamePath(MEGame.LE3)))
            {
                MessageBox.Show(this,
                    "Vanilla conditional files require a configured Mass Effect Legendary Edition 3 install path.",
                    "Conditionals Editor",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (!TryFindVanillaConditionalFile(fileName, out string filePath))
            {
                MessageBox.Show(this,
                    $"Could not locate '{fileName}' in the configured Mass Effect Legendary Edition 3 installation.",
                    "Conditionals Editor",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            LoadFile(filePath);
        }

        private void ConditionalsEditorWindow_OnLoaded(object sender, RoutedEventArgs e)
        {
            hexBox.ByteProvider = new ReadOptimizedByteProvider();
            this.bind(HexBoxMinWidthProperty, hexBox, nameof(hexBox.MinimumContentWidth));
            this.bind(HexBoxMaxWidthProperty, hexBox, nameof(hexBox.MaximumContentWidth));

            hexBox.InsertActiveChanged += HexBox_InsertActiveChanged;

            GraphViewControl.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(GraphView_OnEdited));
            GraphViewControl.AddHandler(ComboBox.SelectionChangedEvent, new SelectionChangedEventHandler(GraphView_OnEdited));
            GraphViewControl.AddHandler(Button.ClickEvent, new RoutedEventHandler(GraphView_OnButtonClicked));
            GraphViewControl.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(GraphView_OnEdited));
            GraphViewControl.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(GraphView_OnEdited));
            GraphViewControl.AddHandler(ConditionDragDropBehavior.NodeDroppedEvent, new RoutedEventHandler(GraphView_OnEdited));
            NodeViewControl.GraphModified += NodeView_OnGraphModified;
            PlotDatabases.UserPlotLabelChanged += OnUserPlotLabelChanged;

            ConditionalEditorViewMode initialMode = ResolveInitialViewMode();
            ApplyViewMode(initialMode, saveSetting: false);
        }

        private void OnUserPlotLabelChanged(MEGame changedGame, PlotElementType elementType, int plotId)
        {
            if (_isClosing || !IsFileLoaded || !PlotElementLabelHelper.MatchesGame(CurrentGame, changedGame))
            {
                return;
            }

            void Apply()
            {
                if (_isClosing || !IsFileLoaded)
                {
                    return;
                }

                if (elementType == PlotElementType.Conditional)
                {
                    bool matchedSelected = false;
                    foreach (CondListEntry entry in Conditionals.Where(c => c.ID == plotId))
                    {
                        entry.RefreshPlotLabelInfo();
                        if (ReferenceEquals(entry, _selectedCond))
                        {
                            matchedSelected = true;
                        }
                    }

                    if (matchedSelected)
                    {
                        SyncLabelTextBox();
                    }

                    if (HasConditionalsFilterText)
                    {
                        RefreshConditionalsFilter();
                    }
                    return;
                }

                if (elementType is PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState
                    or PlotElementType.Integer or PlotElementType.Float)
                {
                    foreach (CondListEntry entry in Conditionals)
                    {
                        entry.NodeGraphViewModel?.RefreshPlotLabels(changedGame, elementType, plotId);
                        entry.GraphViewModel?.RefreshPlotLabels(changedGame, elementType, plotId);
                        if (entry.DraftGraphViewModel != null && !ReferenceEquals(entry.DraftGraphViewModel, entry.GraphViewModel))
                        {
                            entry.DraftGraphViewModel.RefreshPlotLabels(changedGame, elementType, plotId);
                        }
                    }
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                Dispatcher.BeginInvoke(Apply);
            }
        }

        private void HexBox_InsertActiveChanged(object sender, EventArgs e)
        {
            ToggleInsertMode_Button.IsChecked = hexBox.InsertActive;
        }

        private void ToggleInsertMode_Click(object sender, RoutedEventArgs e)
        {
            hexBox.InsertActive = ToggleInsertMode_Button.IsChecked == true;
        }

        public ICommand OpenCommand { get; set; }
        public ICommand NewFileCommand { get; set; }
        public ICommand SaveCommand { get; set; }
        public ICommand SaveAsCommand { get; set; }
        public ICommand CompileCommand { get; set; }
        public ICommand CompileAllModifiedCommand { get; set; }
        public ICommand CloneCommand { get; set; }
        public ICommand ChangeIDCommand { get; set; }
        public ICommand SetLabelCommand { get; set; }
        public ICommand ClearLabelCommand { get; set; }
        public ICommand DeleteCommand { get; set; }
        public ICommand ToggleHexBoxCommand { get; set; }
        public ICommand SaveHexChangesCommand { get; set; }
        public ICommand SearchCommand { get; set; }
        public ICommand SearchAgainCommand { get; set; }
        public ICommand AddBlankCommand { get; set; }
        public ICommand OpenCurrentFileLocationCommand { get; set; }
        public ICommand CopyCurrentFileNameCommand { get; set; }
        public ICommand UpdateAssetDBCommand { get; set; }
        public ICommand OpenSelectedReferenceCommand { get; set; }
        public ICommand OpenSelectedReferenceInPackageEditorCommand { get; set; }
        public ICommand OpenSelectedReferenceInExplorerCommand { get; set; }
        public ICommand CopySelectedReferenceCommand { get; set; }
        public ICommand CopyAllReferencesCommand { get; set; }
        public ICommand RefreshReferencesCommand { get; set; }
        public ICommand OpenAssetDatabaseCommand { get; set; }
        public ICommand ClearReferencesFilterCommand { get; set; }
        public ICommand ClearConditionalsFilterCommand { get; set; }

        private void LoadCommands()
        {
            OpenCommand = new GenericCommand(OpenFile);
            NewFileCommand = new GenericCommand(NewFile);
            SaveCommand = new GenericCommand(Save, FileIsLoaded);
            SaveAsCommand = new GenericCommand(SaveAs, FileIsLoaded);
            CompileCommand = new GenericCommand(Compile, CanCompile);
            CompileAllModifiedCommand = new GenericCommand(CompileAllModified, HasModifiedDrafts);
            CloneCommand = new GenericCommand(CloneEntry, EntryIsSelected);
            ChangeIDCommand = new GenericCommand(ChangeID, EntryIsSelected);
            SetLabelCommand = new GenericCommand(SetLabel, CanEditSelectedLabel);
            ClearLabelCommand = new GenericCommand(ClearLabel, CanClearSelectedLabel);
            DeleteCommand = new GenericCommand(DeleteEntry, EntryIsSelected);
            ToggleHexBoxCommand = new GenericCommand(ToggleHexBox, FileIsLoaded);
            SaveHexChangesCommand = new GenericCommand(SaveHexChanges, EntryIsSelected);
            SearchCommand = new GenericCommand(SearchPrompt, FileIsLoaded);
            SearchAgainCommand = new GenericCommand(Search, CanSearchAgain);
            AddBlankCommand = new GenericCommand(AddBlankConditional, FileIsLoaded);
            OpenCurrentFileLocationCommand = new GenericCommand(OpenCurrentFileLocation, CanOpenCurrentFileLocation);
            CopyCurrentFileNameCommand = new GenericCommand(CopyCurrentFileName, CanCopyCurrentFileName);
            UpdateAssetDBCommand = new GenericCommand(UpdateAssetDatabase, () => !IsBusy);
            OpenSelectedReferenceCommand = new GenericCommand(() => OpenSelectedReference(forcePackageEditor: false), HasSelectedReference);
            OpenSelectedReferenceInPackageEditorCommand = new GenericCommand(() => OpenSelectedReference(forcePackageEditor: true), CanOpenSelectedReferenceInPackageEditor);
            OpenSelectedReferenceInExplorerCommand = new GenericCommand(OpenSelectedReferenceInExplorer, HasSelectedReference);
            CopySelectedReferenceCommand = new GenericCommand(CopySelectedReference, HasSelectedReference);
            CopyAllReferencesCommand = new GenericCommand(CopyAllReferences, HasVisibleReferences);
            RefreshReferencesCommand = new GenericCommand(() => EnsureReferencesLoadedForCurrentFile(forceReload: true), () => FileIsLoaded() && !_isLoadingReferences);
            OpenAssetDatabaseCommand = new GenericCommand(OpenAssetDatabase);
            ClearReferencesFilterCommand = new GenericCommand(() => ReferencesFilterText = string.Empty, () => HasReferencesFilterText);
            ClearConditionalsFilterCommand = new GenericCommand(() => ConditionalsFilterText = string.Empty, () => HasConditionalsFilterText);
        }

        private async void UpdateAssetDatabase()
        {
            if (IsBusy)
            {
                return;
            }

            CommitPendingLabelEdit();
            CaptureActiveDraft();

            if (IsFileLoaded && (_hasDeletedEntries || Conditionals.Any(c => c.HasUnsavedChanges)))
            {
                MessageBoxResult saveChoice = MessageBox.Show(
                    this,
                    $"{Path.GetFileName(CurrentFilePath ?? File?.FilePath) ?? "This conditionals file"} has unsaved changes. Save before updating the Asset Database?",
                    "Update Asset Database",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (saveChoice == MessageBoxResult.Cancel)
                {
                    return;
                }

                if (saveChoice == MessageBoxResult.Yes && !TrySave())
                {
                    return;
                }
            }

            MEGame targetGame = CurrentGame;

            IsBusy = true;
            BusyText = $"Updating {targetGame} Asset Database...";
            CommandManager.InvalidateRequerySuggested();

            try
            {
                AssetDBPlotUpdateResult result = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(
                    targetGame,
                    status => Dispatcher.BeginInvoke(() => BusyText = status));

                if (!result.Success)
                {
                    AssetDbUpdateStatus = result.ErrorMessage;
                    MessageBox.Show(this, result.ErrorMessage, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                AssetDatabaseWindow.RefreshOpenWindowsPlotData(targetGame, result.UpdatedDatabase);
                PlotReferencesSnapshot updatedSnapshot = PlotReferencesStore.UpdateFromDatabase(targetGame, result.UpdatedDatabase);
                if (updatedSnapshot != null)
                {
                    ApplyReferencesLoadResult(new PlotReferencesLoadResult(targetGame, updatedSnapshot, null, IsDatabaseMissingOrOutdated: false));
                }
                string summary = AssetDBPlotUpdater.FormatSummary(result);
                AssetDbUpdateStatus = summary;
                if (IsFileLoaded && compilationMsgBox != null)
                {
                    compilationMsgBox.Text = summary;
                }
            }
            catch (Exception ex)
            {
                AssetDbUpdateStatus = $"Failed to update {targetGame} Asset Database.";
                MessageBox.Show(
                    this,
                    $"Failed to update {targetGame} Asset Database:\n\n{ex.FlattenException()}",
                    "Update Asset Database",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                IsBusy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool CanSearchAgain() => FileIsLoaded() && !string.IsNullOrEmpty(searchText);

        private void Search()
        {
            foreach (CondListEntry entry in Conditionals.AfterThenBefore(SelectedCond))
            {
                try
                {
                    string text = GetConditionText(entry);
                    string entryPlotPath = entry.PlotPath ?? "";
                    if (text.Contains(searchText, StringComparison.OrdinalIgnoreCase) || entryPlotPath.Contains(searchText, StringComparison.OrdinalIgnoreCase))
                    {
                        EnsureEntryVisibleInFilter(entry);
                        SelectedCond = entry;
                        ConditionalsListBox.ScrollIntoView(entry);
                        return;
                    }
                }
                catch
                {
                    //
                }
            }

            MessageBox.Show($"'{searchText}' was not found!");
        }

        private string searchText = "";
        private void SearchPrompt()
        {
            var s = PromptDialog.Prompt(this, "Input string to search for", "Search Input", searchText, true);
            if (s is not null)
            {
                searchText = s;
                if (searchText is not "")
                {
                    Search();
                }
            }
        }

        private void SaveHexChanges()
        {
            if (SelectedCond is not null)
            {
                var newData = ((ReadOptimizedByteProvider)hexBox.ByteProvider).Span;
                if (SelectedCond.IsPackageConditional)
                {
                    var uFunc = SelectedCond.FunctionExport.GetBinaryData<UFunction>();
                    byte[] originalData = uFunc.ScriptBytes ?? Array.Empty<byte>();
                    if (!newData.SequenceEqual(originalData))
                    {
                        uFunc.ScriptBytes = newData.ToArray();
                        SelectedCond.FunctionExport.WriteBinary(uFunc);
                        SelectedCond.CachedDecompiledScript = null;
                        SelectedCond.IsModified = true;
                        SelectedCond.ClearDraft();
                        SelectedCond.SetGraphViewModel(null, preserveGraphView: false);
                        DisplayCondition();
                        if (_activeViewMode == ConditionalEditorViewMode.Graph)
                        {
                            SwitchToGraphView();
                        }
                        else if (_activeViewMode == ConditionalEditorViewMode.Nodes)
                        {
                            SwitchToNodeView();
                        }
                    }
                    return;
                }

                var originalCndData = _selectedCond.Conditional.Data;
                if (!newData.SequenceEqual(originalCndData))
                {
                    _selectedCond.Conditional.Data = newData.ToArray();
                    _selectedCond.IsModified = true;
                    _selectedCond.ClearDraft();
                    _selectedCond.SetGraphViewModel(null, preserveGraphView: false);
                    DisplayCondition();
                    if (_activeViewMode == ConditionalEditorViewMode.Graph)
                    {
                        SwitchToGraphView();
                    }
                    else if (_activeViewMode == ConditionalEditorViewMode.Nodes)
                    {
                        SwitchToNodeView();
                    }
                }
            }
        }

        private void ToggleHexBox()
        {
            HideHexBox = !HideHexBox;
        }

        private void ChangeID()
        {
            if (PromptDialog.Prompt(this, "Enter new ID", defaultValue: SelectedCond.ID.ToString(), selectText: true) is string txt)
            {
                if (int.TryParse(txt, out int newID) && newID > 0)
                {
                    if (newID == SelectedCond.ID)
                    {
                        return;
                    }

                    if (SelectedCond.IsPackageConditional)
                    {
                        if (Conditionals.Any(c => c != SelectedCond && c.ID == newID))
                        {
                            MessageBox.Show(this, $"Conditional F{newID} already exists in this package!", "Duplicate Conditional ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }

                        CaptureActiveDraft();
                        BioAutoConditionalsHelper.RenameConditionalFunction(SelectedCond.FunctionExport, _conditionalsClassExport, newID);
                        SelectedCond.CachedDecompiledScript = null;
                        if (SelectedCond.DraftText is not null)
                        {
                            SelectedCond.DraftText = BioAutoConditionalsHelper.RewriteFunctionIdInScript(SelectedCond.DraftText, newID);
                        }
                        SelectedCond.ID = newID;
                        DisplayCondition();
                    }
                    else
                    {
                        SelectedCond.ID = newID;
                    }

                    SyncLabelTextBox();
                    RefreshSelectedConditionalReferences();
                    RefreshConditionalsFilter();
                }
                else
                {
                    MessageBox.Show($"'{txt}' is not a positive integer!");
                }
            }
        }

        private bool CanEditSelectedLabel() => SelectedCond is not null;

        private bool CanClearSelectedLabel() => SelectedCond is { HasUserPlotLabel: true };

        private void SetLabel()
        {
            if (SelectedCond is null)
            {
                return;
            }

            string fallbackLine = !string.IsNullOrEmpty(SelectedCond.FallbackPlotPath)
                ? $"\nFallback (BioWare / Plot Database): {SelectedCond.FallbackPlotPath}"
                : string.Empty;
            string prompt = $"Enter semantic label for conditional {SelectedCond.ID} (leave blank to clear):{fallbackLine}";
            if (PromptDialog.Prompt(this, prompt, "Set Conditional Label", SelectedCond.PlotLabel ?? string.Empty, selectText: true) is string label)
            {
                ApplyLabelToEntry(SelectedCond, label);
            }
        }

        private void ClearLabel()
        {
            if (SelectedCond is { HasUserPlotLabel: true })
            {
                ApplyLabelToEntry(SelectedCond, string.Empty);
            }
        }

        private void SyncLabelTextBox()
        {
            if (ConditionalLabelTextBox is null)
            {
                return;
            }

            _isUpdatingLabelTextBox = true;
            try
            {
                ConditionalLabelTextBox.Text = _selectedCond?.PlotLabel ?? string.Empty;
            }
            finally
            {
                _isUpdatingLabelTextBox = false;
            }
        }

        private void CommitPendingLabelEdit()
        {
            if (_isUpdatingLabelTextBox || _selectedCond is null || ConditionalLabelTextBox is null)
            {
                return;
            }

            string editedText = ConditionalLabelTextBox.Text?.Trim() ?? string.Empty;
            string currentLabel = _selectedCond.PlotLabel ?? string.Empty;
            if (!string.Equals(editedText, currentLabel, StringComparison.Ordinal))
            {
                ApplyLabelToEntry(_selectedCond, editedText);
            }
        }

        private void ApplyLabelToEntry(CondListEntry entry, string newLabel)
        {
            ConditionalLabelInfo updatedInfo = ConditionalLabelStore.SetUserLabel(entry.ID, newLabel, CurrentGame);

            foreach (CondListEntry matching in Conditionals.Where(c => c.ID == entry.ID))
            {
                matching.ApplyPlotLabelInfo(updatedInfo);
            }

            if (ReferenceEquals(entry, _selectedCond))
            {
                SyncLabelTextBox();
                if (string.IsNullOrEmpty(entry.CompilationErrors))
                {
                    compilationMsgBox.Text = updatedInfo.HasUserLabel
                        ? $"Saved semantic label '{updatedInfo.UserLabel}' for conditional {entry.ID}."
                        : !string.IsNullOrEmpty(updatedInfo.FallbackPath)
                            ? $"Cleared user label for conditional {entry.ID} (using fallback: {updatedInfo.FallbackPath})."
                            : $"Cleared label for conditional {entry.ID}.";
                }
            }

            if (HasConditionalsFilterText)
            {
                RefreshConditionalsFilter();
            }
        }

        private void ConditionalLabelTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitPendingLabelEdit();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                SyncLabelTextBox();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void ConditionalLabelTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitPendingLabelEdit();
        }

        private void DeleteEntry()
        {
            if (SelectedCond is null)
            {
                return;
            }

            CondListEntry toDelete = SelectedCond;
            if (toDelete.IsPackageConditional)
            {
                BioAutoConditionalsHelper.DeleteConditionalFunction(toDelete.FunctionExport, _conditionalsClassExport);
            }

            if (Conditionals.Remove(toDelete))
            {
                _hasDeletedEntries = true;
            }
        }

        private void CloneEntry()
        {
            if (PromptDialog.Prompt(this, "Enter ID for new entry", defaultValue: SelectedCond.ID.ToString(), selectText: true) is string txt)
            {
                if (int.TryParse(txt, out int newID) && newID > 0)
                {
                    if (IsPackageMode)
                    {
                        if (Conditionals.Any(c => c.ID == newID))
                        {
                            MessageBox.Show(this, $"Conditional F{newID} already exists in this package!", "Duplicate Conditional ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }

                        CaptureActiveDraft();
                        string sourceScript = BioAutoConditionalsHelper.RewriteFunctionIdInScript(GetConditionText(SelectedCond), newID);
                        (ExportEntry createdExport, MessageLog log) = BioAutoConditionalsHelper.CreateAndCompileConditionalFunction(
                            PackageFile, _conditionalsClassExport, _packageFileLib, _packageUsop, newID, sourceScript);
                        if (createdExport == null)
                        {
                            MessageBox.Show(this, $"Could not clone conditional F{SelectedCond.ID} to F{newID}:\n\n{log}", "Clone Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }

                        var newPkgCond = new CondListEntry(newID, createdExport, PackageFile.Game)
                        {
                            IsModified = true
                        };
                        Conditionals.Add(newPkgCond);
                        EnsureEntryVisibleInFilter(newPkgCond);
                        SelectedCond = newPkgCond;
                        ConditionalsListBox.ScrollIntoView(SelectedCond);
                        return;
                    }

                    var newCond = new CondListEntry(new CNDFile.ConditionalEntry
                    {
                        Data = SelectedCond.Conditional.Data.ArrayClone(),
                        ID = newID
                    })
                    {
                        IsModified = true
                    };
                    Conditionals.Add(newCond);
                    EnsureEntryVisibleInFilter(newCond);
                    SelectedCond = newCond;
                    ConditionalsListBox.ScrollIntoView(SelectedCond);
                }
                else
                {
                    MessageBox.Show($"'{txt}' is not a positive integer!");
                }
            }
        }

        private bool EntryIsSelected() => SelectedCond is not null;

        private void Save()
        {
            TrySave();
        }

        internal bool TrySave()
        {
            if (PrepareDraftsForSave() && Validate())
            {
                if (IsPackageMode)
                {
                    SaveFile();
                    return true;
                }

                if (File.FilePath is null)
                {
                    // Unsaved new file
                    var d = new SaveFileDialog { Filter = CNDFileFilter };
                    if (DirectoryMemory.ShowDialog(d) == false) return false;
                    File.FilePath = d.FileName;
                    CurrentFileName = Path.GetFileName(d.FileName);
                    CurrentFilePath = d.FileName;
                    RecentsController.AddRecent(d.FileName, false, null); // Can we infer game this file is for?
                    RecentsController.SaveRecentList(true);
                    Title = d.FileName;
                }

                SaveFile();
                return true;
            }

            return false;
        }

        private void SaveAs()
        {
            if (PrepareDraftsForSave() && Validate())
            {
                var d = new SaveFileDialog
                {
                    Filter = IsPackageMode ? PackageFileFilter : CNDFileFilter,
                    FileName = CurrentFileName ?? string.Empty
                };
                if (DirectoryMemory.ShowDialog(d) == true)
                {
                    SaveFile(d.FileName);
                    MessageBox.Show(this, "Done.");
                }
            }
        }

        private void SaveFile(string filePath = null)
        {
            if (IsPackageMode)
            {
                BioAutoConditionalsHelper.RefreshConditionalsClassMetadata(_conditionalsClassExport);
                if (filePath is null)
                {
                    PackageFile.Save();
                }
                else
                {
                    PackageFile.Save(filePath);
                }
                OnPropertyChanged(nameof(CurrentLastSavedText));

                if (filePath is null)
                {
                    _hasDeletedEntries = false;
                    foreach (CondListEntry listEntry in Conditionals)
                    {
                        listEntry.IsModified = false;
                    }
                }
                return;
            }

            File.ConditionalEntries.Clear();
            File.ConditionalEntries.AddRange(Conditionals.Select(c => c.Conditional).OrderBy(c => c.ID));
            File.ToFile(filePath);
            OnPropertyChanged(nameof(CurrentLastSavedText));

            //don't reset modified state on save as
            if (filePath is null)
            {
                _hasDeletedEntries = false;
                foreach (CondListEntry listEntry in Conditionals)
                {
                    listEntry.IsModified = false;
                }
            }
        }

        private bool Validate()
        {
            if (IsPackageMode)
            {
                foreach (CondListEntry entry in Conditionals)
                {
                    if (entry.HasDraftErrors)
                    {
                        MessageBox.Show($"Cannot save this file: Conditional {entry.ID} has compilation errors!", "Broken Conditional!", MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }
                }
                return true;
            }

            int id = 0;
            try
            {
                foreach (CondListEntry entry in Conditionals)
                {
                    id = entry.ID;
                    entry.Conditional.Decompile();
                }
            }
            catch
            {
                MessageBox.Show($"Cannot save this file: Conditional {id} is malformed!", "Broken Conditional!", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            return true;
        }

        private bool FileIsLoaded() => IsFileLoaded;

        private void OpenFile()
        {
            var d = new OpenFileDialog
            {
                Filter = AllConditionalsFileFilter,
                Title = "Open Conditionals file (.cnd or LE1/LE2 PlotManager/Startup .pcc)",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(d) == true)
            {
                try
                {
                    LoadFile(d.FileName);
                }
                catch (Exception ex) when (!App.IsDebug)
                {
                    MessageBox.Show(this, "Unable to open file:\n" + ex.Message);
                }
            }
        }

        private void Compile()
        {
            if (SelectedCond is not null)
            {
                CaptureActiveDraft();
                CompileEntry(SelectedCond, true);
            }
        }

        private void CompileAllModified()
        {
            CaptureActiveDraft();
            var failures = new List<CondListEntry>();
            foreach (CondListEntry entry in Conditionals.Where(c => c.HasDraft).ToList())
            {
                if (!CompileEntry(entry, entry == SelectedCond))
                {
                    failures.Add(entry);
                }
            }

            if (failures.Count > 0)
            {
                NavigateToCompileFailure(failures[0]);
                var failedIds = failures.Select(f => $"{f.ID}: {f.CompilationErrors}").ToList();
                new ListDialog(failedIds, "Compilation Errors", "These modified conditionals failed to compile:", this).Show();
            }
            else
            {
                compilationMsgBox.Text = "All modified conditionals compiled!";
            }
        }

        private bool PrepareDraftsForSave()
        {
            CaptureActiveDraft();
            if (IsPackageMode)
            {
                var pkgFailures = new List<CondListEntry>();
                foreach (CondListEntry entry in Conditionals.Where(c => c.HasDraft).ToList())
                {
                    if (!CompileEntry(entry, entry == SelectedCond))
                    {
                        pkgFailures.Add(entry);
                    }
                }

                if (pkgFailures.Count > 0)
                {
                    NavigateToCompileFailure(pkgFailures[0]);
                    return false;
                }

                return true;
            }

            var compiledDrafts = new Dictionary<CondListEntry, (byte[] Data, ConditionGraphRootViewModel GraphRoot)>();
            var failures = new List<CondListEntry>();

            foreach (CondListEntry entry in Conditionals.Where(c => c.HasDraft).ToList())
            {
                if (!TryGetCompileText(entry, out string textToCompile, out ConditionGraphRootViewModel graphRoot, out string validationError))
                {
                    SetCompilationError(entry, validationError);
                    failures.Add(entry);
                    continue;
                }

                string message = entry.TryCompileText(textToCompile, out bool error, out byte[] compiledData);
                if (error)
                {
                    SetCompilationError(entry, message);
                    failures.Add(entry);
                    continue;
                }

                entry.HasDraftErrors = false;
                entry.CompilationErrors = null;
                compiledDrafts[entry] = (compiledData, graphRoot);
            }

            if (failures.Count > 0)
            {
                NavigateToCompileFailure(failures[0]);
                return false;
            }

            foreach ((CondListEntry entry, (byte[] data, ConditionGraphRootViewModel graphRoot)) in compiledDrafts)
            {
                ApplyCompiledDraft(entry, data, graphRoot);
            }

            return true;
        }

        private bool CompileEntry(CondListEntry entry, bool updateEditor)
        {
            if (!TryGetCompileText(entry, out string textToCompile, out ConditionGraphRootViewModel graphRoot, out string validationError))
            {
                SetCompilationError(entry, validationError);
                if (updateEditor)
                {
                    compilationMsgBox.Text = validationError;
                }
                return false;
            }

            if (entry.IsPackageConditional)
            {
                string pkgMessage = CompilePackageEntry(entry, textToCompile, graphRoot, out bool pkgError);
                if (pkgError)
                {
                    SetCompilationError(entry, pkgMessage);
                    if (updateEditor)
                    {
                        compilationMsgBox.Text = pkgMessage;
                    }
                    return false;
                }

                if (updateEditor)
                {
                    compilationMsgBox.Text = pkgMessage;
                    DisplayCondition();
                }
                return true;
            }

            string message = entry.TryCompileText(textToCompile, out bool error, out byte[] compiledData);
            if (error)
            {
                SetCompilationError(entry, message);
                if (updateEditor)
                {
                    compilationMsgBox.Text = message;
                }
                return false;
            }

            ApplyCompiledDraft(entry, compiledData, graphRoot);
            if (updateEditor)
            {
                compilationMsgBox.Text = message;
                // Don't re-parse the graph after compile. The graph is the user's
                // source of truth while in graph view. Re-parsing from the compiled
                // data would lose sub-groups with a single child because the bytecode
                // format cannot represent single-operand &&/|| groups.
                DisplayCondition();
            }
            return true;
        }

        private string CompilePackageEntry(CondListEntry entry, string scriptText, ConditionGraphRootViewModel graphRoot, out bool error)
        {
            if (_packageFileLib == null || !_packageFileLib.IsInitialized)
            {
                error = true;
                return "Compilation Error!\nUnrealScript FileLib is not initialized for this package.";
            }

            byte[] originalData = entry.FunctionExport.Data;
            NameReference originalName = entry.FunctionExport.ObjectName;
            try
            {
                (_, MessageLog log) = UnrealScriptCompiler.CompileFunction(entry.FunctionExport, scriptText, _packageFileLib, _packageUsop);
                if (log.HasErrors || log.HasLexErrors)
                {
                    entry.FunctionExport.ObjectName = originalName;
                    entry.FunctionExport.Data = originalData;
                    error = true;
                    return $"Compilation Error!\n{log}";
                }

                if (!entry.FunctionExport.ObjectName.Equals(originalName))
                {
                    if (BioAutoConditionalsHelper.TryParseConditionalFunctionId(entry.FunctionExport.ObjectName.Name, out int newId))
                    {
                        if (Conditionals.Any(c => c != entry && c.ID == newId))
                        {
                            entry.FunctionExport.ObjectName = originalName;
                            entry.FunctionExport.Data = originalData;
                            error = true;
                            return $"Compilation Error!\nConditional F{newId} already exists in this package.";
                        }
                        entry.ID = newId;
                    }
                    BioAutoConditionalsHelper.RefreshConditionalsClassMetadata(_conditionalsClassExport);
                }

                if (!originalData.AsSpan().SequenceEqual(entry.FunctionExport.Data) || !originalName.Equals(entry.FunctionExport.ObjectName))
                {
                    entry.IsModified = true;
                }

                entry.CachedDecompiledScript = DecompilePackageFunction(entry.FunctionExport);
                entry.SetGraphViewModel(graphRoot, graphRoot is not null);
                entry.ClearDraft();
                error = false;
                return "Compiled!";
            }
            catch (Exception e)
            {
                entry.FunctionExport.ObjectName = originalName;
                entry.FunctionExport.Data = originalData;
                error = true;
                return $"Compilation Error!\n{e.GetType().Name}: {e.Message}";
            }
        }

        private bool TryGetCompileText(CondListEntry entry, out string textToCompile, out ConditionGraphRootViewModel graphRoot, out string validationError)
        {
            graphRoot = entry.DraftGraphViewModel;
            if (graphRoot is not null)
            {
                if (!graphRoot.IsFullyParsed)
                {
                    textToCompile = null;
                    validationError = "This expression is too complex for the graph editor. Switch to text view to edit it.";
                    return false;
                }
                if (!graphRoot.TryValidate(out validationError))
                {
                    textToCompile = null;
                    return false;
                }

                string serialized = graphRoot.Serialize();
                textToCompile = entry.IsPackageConditional
                    ? BioAutoConditionalsHelper.BuildConditionalFunctionScript(entry.ID, serialized)
                    : serialized;
                validationError = null;
                return true;
            }

            textToCompile = entry.DraftText ?? DecompileEntry(entry);
            validationError = null;
            return true;
        }

        private void ApplyCompiledDraft(CondListEntry entry, byte[] compiledData, ConditionGraphRootViewModel graphRoot)
        {
            byte[] original = entry.Conditional.Data;
            entry.Conditional.Data = compiledData;
            if (!original.AsSpan().SequenceEqual(compiledData))
            {
                entry.IsModified = true;
            }

            entry.SetGraphViewModel(graphRoot, graphRoot is not null);
            entry.ClearDraft();
        }

        private void SetCompilationError(CondListEntry entry, string message)
        {
            entry.HasDraftErrors = true;
            entry.CompilationErrors = message;
        }

        private void NavigateToCompileFailure(CondListEntry entry)
        {
            EnsureEntryVisibleInFilter(entry);
            SelectedCond = entry;
            ConditionalsListBox.ScrollIntoView(entry);
            compilationMsgBox.Text = entry.CompilationErrors ?? string.Empty;
        }

        private void DisplayCondition()
        {
            try
            {
                hexBox.ByteProvider = new ReadOptimizedByteProvider(_selectedCond.GetRawBytes());
                _isDisplayingCondition = true;
                ConditionalTextBox.Text = GetConditionText(_selectedCond);
            }
            catch (Exception e)
            {
                _isDisplayingCondition = true;
                ConditionalTextBox.Text = $"ERROR! COULD NOT DECOMPILE!\n{e.FlattenException()}";
            }
            finally
            {
                _isDisplayingCondition = false;
            }
        }

        private string DecompilePackageFunction(ExportEntry functionExport)
        {
            if (functionExport == null || _packageFileLib == null || !_packageFileLib.IsInitialized)
            {
                return string.Empty;
            }

            (_, string text) = UnrealScriptCompiler.DecompileExport(functionExport, _packageFileLib, _packageUsop);
            return text ?? string.Empty;
        }

        private string DecompileEntry(CondListEntry entry)
        {
            if (entry.IsPackageConditional)
            {
                return entry.CachedDecompiledScript ??= DecompilePackageFunction(entry.FunctionExport);
            }

            return entry.Conditional.Decompile();
        }

        private string GetConditionText(CondListEntry entry)
        {
            if (entry.DraftText is not null)
            {
                return entry.DraftText;
            }

            if (entry.DraftGraphViewModel is not null)
            {
                string serialized = entry.DraftGraphViewModel.Serialize();
                return entry.IsPackageConditional
                    ? BioAutoConditionalsHelper.BuildConditionalFunctionScript(entry.ID, serialized)
                    : serialized;
            }

            return DecompileEntry(entry);
        }

        private bool CanCompile()
        {
            return SelectedCond is not null && (IsVisualGraphModeActive || !string.IsNullOrWhiteSpace(ConditionalTextBox.Text));
        }

        private bool HasModifiedDrafts() => Conditionals.Any(c => c.HasDraft);

        private void DisposePackageResources()
        {
            _packageFileLib?.Dispose();
            _packageFileLib = null;
            _packageUsop = null;
            _conditionalsClassExport = null;
            if (_packageFile != null)
            {
                IMEPackage oldPackage = _packageFile;
                PackageFile = null;
                oldPackage.Dispose();
            }
        }

        public void LoadFile(string filePath, int cndId)
        {
            LoadFile(filePath);
            SelectedCond = Conditionals.FirstOrDefault(c => c.ID == cndId);
            if (SelectedCond != null)
            {
                ConditionalsListBox.ScrollIntoView(SelectedCond);
            }
        }

        public void LoadFile(string filePath)
        {
            ConditionalsFilterText = string.Empty;
            Conditionals.ClearEx();
            SelectedCond = null;
            _hasDeletedEntries = false;
            DisposePackageResources();
            File = null;

            if (BioAutoConditionalsHelper.IsPackageFilePath(filePath))
            {
                LoadPackageFile(filePath);
                return;
            }

            try
            {
                File = CNDFile.FromFile(filePath);
                RecentsController.AddRecent(filePath, false, null); // Can we infer game this file is for?
                RecentsController.SaveRecentList(true);
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message);

                File = null;
                CurrentFileName = null;
                CurrentFilePath = null;
                Title = "";
                return;
            }

            CurrentFileName = Path.GetFileName(filePath);
            CurrentFilePath = filePath;
            Title = filePath;
            Conditionals.AddRange(File.ConditionalEntries.OrderBy(c => c.ID).Select(c => new CondListEntry(c)));
            if (ShowReferencesPane)
            {
                EnsureReferencesLoadedForCurrentFile(forceReload: false);
            }
        }

        private void LoadPackageFile(string filePath)
        {
            IMEPackage pcc = null;
            FileLib fileLib = null;
            try
            {
                pcc = MEPackageHandler.OpenMEPackage(filePath);
                ExportEntry condClass = BioAutoConditionalsHelper.FindConditionalsClass(pcc);
                if (condClass == null)
                {
                    pcc.Dispose();
                    MessageBox.Show(
                        this,
                        $"'{Path.GetFileName(filePath)}' does not contain a {BioAutoConditionalsHelper.BioAutoConditionalsClassName} class.\n\n" +
                        "For LE1/LE2 conditionals, open PlotManager.pcc, PlotManagerDLC_*.pcc, or a DLC Startup_*_INT.pcc package.",
                        "Conditionals Editor",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    CurrentFileName = null;
                    CurrentFilePath = null;
                    Title = "";
                    return;
                }

                var usop = new UnrealScriptOptionsPackage();
                fileLib = new FileLib(pcc);
                if (!fileLib.Initialize(usop))
                {
                    string details = fileLib.InitializationLog?.ToString();
                    fileLib.Dispose();
                    pcc.Dispose();
                    MessageBox.Show(
                        this,
                        $"Could not initialize the UnrealScript compiler for '{Path.GetFileName(filePath)}' ({pcc.Game}).\n" +
                        $"Ensure your {pcc.Game} game directory is configured in Legendary Explorer settings." +
                        (string.IsNullOrWhiteSpace(details) ? string.Empty : $"\n\n{details}"),
                        "Conditionals Editor",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    CurrentFileName = null;
                    CurrentFilePath = null;
                    Title = "";
                    return;
                }

                _conditionalsClassExport = condClass;
                _packageFileLib = fileLib;
                _packageUsop = usop;
                CurrentFileName = Path.GetFileName(filePath);
                CurrentFilePath = filePath;
                Title = filePath;
                PackageFile = pcc;

                RecentsController.AddRecent(filePath, false, pcc.Game);
                RecentsController.SaveRecentList(true);

                List<(int Id, ExportEntry Export)> functions = BioAutoConditionalsHelper.GetConditionalFunctionExports(pcc, condClass);
                Conditionals.AddRange(functions.Select(f => new CondListEntry(f.Id, f.Export, pcc.Game)));
                if (ShowReferencesPane)
                {
                    EnsureReferencesLoadedForCurrentFile(forceReload: false);
                }
            }
            catch (Exception e)
            {
                fileLib?.Dispose();
                pcc?.Dispose();
                _conditionalsClassExport = null;
                _packageFileLib = null;
                _packageUsop = null;
                PackageFile = null;
                CurrentFileName = null;
                CurrentFilePath = null;
                Title = "";
                MessageBox.Show(e.Message);
            }
        }

        private void NewFile()
        {
            var d = new SaveFileDialog { Filter = CNDFileFilter };
            if (DirectoryMemory.ShowDialog(d) == false)
            {
                return;
            }

            if (FileIsLoaded() && !TrySave())
            {
                return;
            }

            DisposePackageResources();
            File = new CNDFile
            {
                ConditionalEntries = new List<CNDFile.ConditionalEntry>(),
                FilePath = d.FileName
            };
            CurrentFileName = Path.GetFileName(d.FileName);
            CurrentFilePath = d.FileName;
            RecentsController.AddRecent(d.FileName, false, null); // Can we infer game this file is for?
            RecentsController.SaveRecentList(true);
            Title = d.FileName;
            ConditionalsFilterText = string.Empty;
            Conditionals.Clear();
            SelectedCond = null;
            _hasDeletedEntries = false;
            SaveFile();
            if (ShowReferencesPane)
            {
                EnsureReferencesLoadedForCurrentFile(forceReload: false);
            }
        }

        private bool CanOpenCurrentFileLocation()
        {
            return !string.IsNullOrWhiteSpace(CurrentFilePath) && System.IO.File.Exists(CurrentFilePath);
        }

        private void OpenCurrentFileLocation()
        {
            if (!string.IsNullOrWhiteSpace(CurrentFilePath))
            {
                DirectoryMemory.RememberExplorerLocation("ConditionalsEditor.OpenCurrentFileLocation", CurrentFilePath);
                LegendaryExplorerCoreUtilities.OpenAndSelectFileInExplorer(CurrentFilePath);
            }
        }

        private bool CanCopyCurrentFileName()
        {
            return !string.IsNullOrWhiteSpace(CurrentFilePath);
        }

        private void CopyCurrentFileName()
        {
            if (!string.IsNullOrWhiteSpace(CurrentFilePath))
            {
                Clipboard.SetText(Path.GetFileName(CurrentFilePath));
            }
        }

        private void AddBlankConditional()
        {
            int nextId = (Conditionals.LastOrDefault()?.ID ?? 0) + 1;
            if (PromptDialog.Prompt(this, "Enter ID for new entry", defaultValue: nextId.ToString(), selectText: true) is string txt)
            {
                if (int.TryParse(txt, out int newID) && newID > 0)
                {
                    if (IsPackageMode)
                    {
                        if (Conditionals.Any(c => c.ID == newID))
                        {
                            MessageBox.Show(this, $"Conditional F{newID} already exists in this package!", "Duplicate Conditional ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }

                        string blankScript = BioAutoConditionalsHelper.BuildConditionalFunctionScript(newID, "FALSE");
                        (ExportEntry createdExport, MessageLog log) = BioAutoConditionalsHelper.CreateAndCompileConditionalFunction(
                            PackageFile, _conditionalsClassExport, _packageFileLib, _packageUsop, newID, blankScript);
                        if (createdExport == null)
                        {
                            MessageBox.Show(this, $"Could not create conditional F{newID}:\n\n{log}", "Add Conditional Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }

                        var newPkgCond = new CondListEntry(newID, createdExport, PackageFile.Game)
                        {
                            IsModified = true
                        };
                        Conditionals.Add(newPkgCond);
                        EnsureEntryVisibleInFilter(newPkgCond);
                        SelectedCond = newPkgCond;
                        ConditionalsListBox.ScrollIntoView(SelectedCond);
                        return;
                    }

                    var newCond = new CondListEntry(new CNDFile.ConditionalEntry
                    {
                        Data = ME3ConditionalsCompiler.Compile("Bool false"),
                        ID = newID
                    })
                    {
                        IsModified = true
                    };
                    if (Conditionals.Any(c => c.ID == newCond.ID))
                    {
                        var wdlg = MessageBox.Show("This conditional ID already exists in this file. Continue?", "Warning", MessageBoxButton.OKCancel);
                        if (wdlg == MessageBoxResult.Cancel)
                            return;
                    }
                    Conditionals.Add(newCond);
                    EnsureEntryVisibleInFilter(newCond);
                    SelectedCond = newCond;
                    ConditionalsListBox.ScrollIntoView(SelectedCond);
                }
                else
                {
                    MessageBox.Show($"'{txt}' is not a positive integer!");
                }
            }
        }

        public void PropogateRecentsChange(string propogationSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            RecentsController.PropogateRecentsChange(false, newRecents);
        }

        public string Toolname => "ConditionalsEditor";

        private void ConditionalsEditorWindow_OnClosing(object sender, CancelEventArgs e)
        {
            if (e.Cancel)
                return;
            CommitPendingLabelEdit();
            if ((_hasDeletedEntries || Conditionals.Any(c => c.HasUnsavedChanges)) &&
                MessageBoxResult.No == MessageBox.Show($"{Path.GetFileName(CurrentFilePath ?? File?.FilePath) ?? "Untitled file"} has unsaved changes. Do you really want to close Conditionals Editor?",
                                                       "Unsaved changes", MessageBoxButton.YesNo))
            {
                e.Cancel = true;
                return;
            }

            _isClosing = true;
            PlotDatabases.UserPlotLabelChanged -= OnUserPlotLabelChanged;
            foreach (CondListEntry entry in Conditionals)
            {
                entry.NodeGraphViewModel?.DisposeSubscriptions();
            }
            DisposePackageResources();
            RecentsController?.Dispose();
            hexBox = null;
        }

        private void ConditionalTextBox_OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isDisplayingCondition && SelectedCond is not null)
            {
                SelectedCond.SetDraftText(ConditionalTextBox.Text);
            }
        }

        private void ConditionalsListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _conditionalsDragStartPoint = e.GetPosition(ConditionalsListBox);
            _draggedConditional = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as CondListEntry;
        }

        private void ConditionalsListBox_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _conditionalsDragStartPoint is null || _draggedConditional is null)
            {
                return;
            }

            Point currentPosition = e.GetPosition(ConditionalsListBox);
            Vector dragDelta = _conditionalsDragStartPoint.Value - currentPosition;
            if (Math.Abs(dragDelta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(dragDelta.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            var draggedConditional = _draggedConditional;
            _conditionalsDragStartPoint = null;
            _draggedConditional = null;

            byte[] cndBytes = draggedConditional.Conditional?.Data?.ArrayClone();
            string scriptText = draggedConditional.IsPackageConditional ? GetConditionText(draggedConditional) : null;
            var data = new DataObject(ConditionalsDragFormat, new ConditionalDragData(_windowInstanceId, draggedConditional.ID, cndBytes, scriptText, draggedConditional.Game));
            DragDrop.DoDragDrop(ConditionalsListBox, data, DragDropEffects.Copy);
        }

        private void ConditionalsListBox_DragOver(object sender, DragEventArgs e)
        {
            if (!IsFileLoaded || !e.Data.GetDataPresent(ConditionalsDragFormat) || e.Data.GetData(ConditionalsDragFormat) is not ConditionalDragData dragData)
            {
                return;
            }

            e.Effects = dragData.SourceWindowId == _windowInstanceId ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        }

        private void ConditionalsListBox_Drop(object sender, DragEventArgs e)
        {
            if (!IsFileLoaded || !e.Data.GetDataPresent(ConditionalsDragFormat) || e.Data.GetData(ConditionalsDragFormat) is not ConditionalDragData dragData)
            {
                return;
            }

            e.Handled = true;
            if (dragData.SourceWindowId == _windowInstanceId)
            {
                return;
            }

            int insertIndex = GetDropIndex(e.GetPosition(ConditionalsListBox));

            if (IsPackageMode)
            {
                if (Conditionals.Any(c => c.ID == dragData.ID))
                {
                    MessageBox.Show(this, $"Conditional F{dragData.ID} already exists in this package!", "Duplicate Conditional ID", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                string scriptToCompile = dragData.ScriptText;
                if (string.IsNullOrWhiteSpace(scriptToCompile) && dragData.Data != null)
                {
                    // Convert dragged .cnd conditional to UnrealScript via graph AST
                    string cndDecompiled = new CNDFile.ConditionalEntry { Data = dragData.Data }.Decompile();
                    ConditionGraphRootViewModel converted = ConditionGraphRootViewModel.FromDecompiledText(cndDecompiled);
                    ConvertGraphSyntax(converted, PackageFile.Game, ConditionalSyntaxMode.UnrealScript);
                    scriptToCompile = BioAutoConditionalsHelper.BuildConditionalFunctionScript(dragData.ID, converted.Serialize());
                }

                if (string.IsNullOrWhiteSpace(scriptToCompile))
                {
                    return;
                }

                (ExportEntry createdExport, MessageLog log) = BioAutoConditionalsHelper.CreateAndCompileConditionalFunction(
                    PackageFile, _conditionalsClassExport, _packageFileLib, _packageUsop, dragData.ID, scriptToCompile);
                if (createdExport == null)
                {
                    MessageBox.Show(this, $"Could not copy conditional F{dragData.ID} into this package:\n\n{log}", "Copy Conditional Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                var newPkgCond = new CondListEntry(dragData.ID, createdExport, PackageFile.Game)
                {
                    IsModified = true
                };
                Conditionals.Insert(insertIndex, newPkgCond);
                EnsureEntryVisibleInFilter(newPkgCond);
                SelectedCond = newPkgCond;
                ConditionalsListBox.ScrollIntoView(newPkgCond);
                return;
            }

            byte[] targetCndData = dragData.Data?.ArrayClone();
            if (targetCndData == null && !string.IsNullOrWhiteSpace(dragData.ScriptText))
            {
                try
                {
                    ConditionGraphRootViewModel converted = ConditionGraphRootViewModel.FromUnrealScript(dragData.ScriptText, dragData.SourceGame);
                    if (!converted.IsFullyParsed)
                    {
                        MessageBox.Show(this, "This UnrealScript conditional is too complex to convert automatically to .cnd format.", "Copy Conditional Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    ConvertGraphSyntax(converted, MEGame.LE3, ConditionalSyntaxMode.Cnd);
                    targetCndData = ME3ConditionalsCompiler.Compile(converted.Serialize());
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Could not convert UnrealScript conditional to .cnd format:\n\n{ex.Message}", "Copy Conditional Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
            }

            if (targetCndData == null)
            {
                return;
            }

            var newCond = new CondListEntry(new CNDFile.ConditionalEntry
            {
                Data = targetCndData,
                ID = dragData.ID
            })
            {
                IsModified = true
            };

            if (Conditionals.Any(c => c.ID == newCond.ID))
            {
                var wdlg = MessageBox.Show("This conditional ID already exists in this file. Continue?", "Warning", MessageBoxButton.OKCancel);
                if (wdlg == MessageBoxResult.Cancel)
                {
                    return;
                }
            }

            Conditionals.Insert(insertIndex, newCond);
            EnsureEntryVisibleInFilter(newCond);
            SelectedCond = newCond;
            ConditionalsListBox.ScrollIntoView(newCond);
        }

        private static void ConvertGraphSyntax(ConditionGraphRootViewModel root, MEGame targetGame, ConditionalSyntaxMode targetMode)
        {
            if (root == null) return;
            root.Game = targetGame;
            root.SyntaxMode = targetMode;
            if (root.RootGroup != null)
            {
                ConvertNodeSyntax(root.RootGroup, targetGame, targetMode);
            }
        }

        private static void ConvertNodeSyntax(ConditionNodeViewModel node, MEGame targetGame, ConditionalSyntaxMode targetMode)
        {
            switch (node)
            {
                case ConditionGroupViewModel group:
                    group.Game = targetGame;
                    group.SyntaxMode = targetMode;
                    foreach (var child in group.Children)
                    {
                        ConvertNodeSyntax(child, targetGame, targetMode);
                    }
                    break;
                case ConditionLeafViewModel leaf:
                    leaf.Game = targetGame;
                    leaf.SyntaxMode = targetMode;
                    break;
                case ConditionBoolLiteralViewModel lit:
                    lit.SyntaxMode = targetMode;
                    break;
                case ConditionFunctionViewModel fn:
                    fn.SyntaxMode = targetMode;
                    break;
                case ConditionComparisonViewModel cmp:
                    cmp.SyntaxMode = targetMode;
                    ConvertExprSyntax(cmp.LeftSide, targetGame, targetMode);
                    ConvertExprSyntax(cmp.RightSide, targetGame, targetMode);
                    break;
            }
        }

        private static void ConvertExprSyntax(ExpressionNodeViewModel expr, MEGame targetGame, ConditionalSyntaxMode targetMode)
        {
            switch (expr)
            {
                case PlotRefExpressionViewModel plotRef:
                    plotRef.Game = targetGame;
                    plotRef.SyntaxMode = targetMode;
                    break;
                case FunctionExpressionViewModel fn:
                    fn.SyntaxMode = targetMode;
                    break;
                case ArithmeticExpressionViewModel arith:
                    foreach (var op in arith.Operands)
                    {
                        ConvertExprSyntax(op, targetGame, targetMode);
                    }
                    break;
            }
        }

        private int GetDropIndex(Point dropPosition)
        {
            var dropTarget = FindVisualParent<ListBoxItem>(ConditionalsListBox.InputHitTest(dropPosition) as DependencyObject);
            if (dropTarget?.DataContext is not CondListEntry targetEntry)
            {
                return Conditionals.Count;
            }

            int index = Conditionals.IndexOf(targetEntry);
            Point itemTopLeft = dropTarget.TranslatePoint(new Point(), ConditionalsListBox);
            if (dropPosition.Y - itemTopLeft.Y > dropTarget.ActualHeight / 2)
            {
                index++;
            }

            return Math.Min(index, Conditionals.Count);
        }

        private static T FindVisualParent<T>(DependencyObject source) where T : DependencyObject
        {
            while (source is not null)
            {
                if (source is T typedSource)
                {
                    return typedSource;
                }

                source = VisualTreeHelper.GetParent(source);
            }

            return null;
        }

        public class CondListEntry : NotifyPropertyChangedBase
        {
            private bool _isModified;
            public bool IsModified
            {
                get => _isModified;
                set
                {
                    if (SetProperty(ref _isModified, value))
                    {
                        OnPropertyChanged(nameof(HasUnsavedChanges));
                    }
                }
            }

            public bool HasUnsavedChanges => IsModified || HasDraft;

            private string _draftText;
            public string DraftText
            {
                get => _draftText;
                set
                {
                    if (SetProperty(ref _draftText, value))
                    {
                        OnPropertyChanged(nameof(HasDraft));
                        OnPropertyChanged(nameof(HasUnsavedChanges));
                    }
                }
            }

            public bool HasDraft => DraftText is not null || DraftGraphViewModel is not null;

            public ConditionGraphRootViewModel DraftGraphViewModel { get; private set; }

            private bool _hasDraftErrors;
            public bool HasDraftErrors
            {
                get => _hasDraftErrors;
                set => SetProperty(ref _hasDraftErrors, value);
            }

            private string _compilationErrors;
            public string CompilationErrors
            {
                get => _compilationErrors;
                set => SetProperty(ref _compilationErrors, value);
            }

            public void SetDraftText(string text)
            {
                DraftGraphViewModel = null;
                GraphViewModel = null;
                PreserveGraphView = false;
                NodeGraphViewModel?.DisposeSubscriptions();
                NodeGraphViewModel = null;
                DraftText = text;
                OnPropertyChanged(nameof(HasDraft));
                OnPropertyChanged(nameof(HasUnsavedChanges));
            }

            public void SetDraftGraph(ConditionGraphRootViewModel graphRoot)
            {
                DraftGraphViewModel = graphRoot;
                DraftText = null;
                OnPropertyChanged(nameof(HasDraft));
                OnPropertyChanged(nameof(HasUnsavedChanges));
            }

            public void ClearDraft()
            {
                DraftGraphViewModel = null;
                DraftText = null;
                HasDraftErrors = false;
                CompilationErrors = null;
                OnPropertyChanged(nameof(HasDraft));
                OnPropertyChanged(nameof(HasUnsavedChanges));
            }

            private int _iD;
            public int ID
            {
                get => _iD;
                set
                {
                    if (SetProperty(ref _iD, value))
                    {
                        IsModified = true;
                        if (Conditional != null)
                        {
                            Conditional.ID = value;
                        }
                        RefreshPlotLabelInfo();
                    }
                }
            }

            private string _plotPath;
            public string PlotPath
            {
                get => _plotPath;
                set => SetProperty(ref _plotPath, value);
            }

            private string _plotLabel;
            public string PlotLabel
            {
                get => _plotLabel;
                set
                {
                    if (SetProperty(ref _plotLabel, value))
                    {
                        OnPropertyChanged(nameof(HasUserPlotLabel));
                    }
                }
            }

            private string _fallbackPlotPath;
            public string FallbackPlotPath
            {
                get => _fallbackPlotPath;
                set => SetProperty(ref _fallbackPlotPath, value);
            }

            private string _plotLabelWatermark = "Add semantic label...";
            public string PlotLabelWatermark
            {
                get => _plotLabelWatermark;
                set => SetProperty(ref _plotLabelWatermark, value);
            }

            private string _plotLabelToolTip;
            public string PlotLabelToolTip
            {
                get => _plotLabelToolTip;
                set => SetProperty(ref _plotLabelToolTip, value);
            }

            public bool HasUserPlotLabel => !string.IsNullOrWhiteSpace(PlotLabel);

            public CNDFile.ConditionalEntry Conditional;

            public ExportEntry FunctionExport { get; set; }

            public MEGame Game { get; }

            public bool IsPackageConditional => FunctionExport != null;

            internal string CachedDecompiledScript { get; set; }

            public ConditionGraphRootViewModel GraphViewModel { get; set; }

            public ConditionNodeGraphViewModel NodeGraphViewModel { get; set; }

            public bool PreserveGraphView { get; set; }

            public string GraphViewBaselineText { get; private set; }

            public CondListEntry(CNDFile.ConditionalEntry conditional)
            {
                Conditional = conditional;
                Game = MEGame.LE3;
                _iD = conditional.ID;
                RefreshPlotLabelInfo();
            }

            public CondListEntry(int id, ExportEntry functionExport, MEGame game)
            {
                FunctionExport = functionExport;
                Game = game;
                _iD = id;
                RefreshPlotLabelInfo();
            }

            public byte[] GetRawBytes()
            {
                if (IsPackageConditional)
                {
                    return FunctionExport.GetBinaryData<UFunction>().ScriptBytes ?? Array.Empty<byte>();
                }

                return Conditional?.Data ?? Array.Empty<byte>();
            }

            public void RefreshPlotLabelInfo()
            {
                ApplyPlotLabelInfo(ConditionalLabelStore.GetLabelInfo(_iD, Game));
            }

            internal void ApplyPlotLabelInfo(ConditionalLabelInfo info)
            {
                PlotPath = info.DisplayPath;
                PlotLabel = info.UserLabel;
                FallbackPlotPath = info.FallbackPath;
                PlotLabelWatermark = !string.IsNullOrEmpty(info.FallbackPath)
                    ? $"Fallback: {info.FallbackPath} (type to override)"
                    : "Add semantic label...";
                PlotLabelToolTip = info.HasUserLabel
                    ? !string.IsNullOrEmpty(info.FallbackPath)
                        ? $"User semantic label (overrides BioWare / Plot Database: {info.FallbackPath}) — press Enter to save"
                        : "User semantic label — press Enter to save"
                    : !string.IsNullOrEmpty(info.FallbackPath)
                        ? $"Using BioWare / Plot Database fallback: {info.FallbackPath} — type a name and press Enter to override"
                        : "Type a semantic label and press Enter to save";
            }

            public void SetGraphViewModel(ConditionGraphRootViewModel graphRoot, bool preserveGraphView)
            {
                if (!ReferenceEquals(GraphViewModel, graphRoot))
                {
                    NodeGraphViewModel?.DisposeSubscriptions();
                    NodeGraphViewModel = null;
                }
                GraphViewModel = graphRoot;
                PreserveGraphView = preserveGraphView;
                GraphViewBaselineText = graphRoot?.GetStateSignature();
            }

            public void EnsureGraphViewBaseline(ConditionGraphRootViewModel graphRoot)
            {
                GraphViewBaselineText ??= graphRoot?.GetStateSignature();
            }

            public bool HasGraphViewChanges(ConditionGraphRootViewModel graphRoot)
            {
                EnsureGraphViewBaseline(graphRoot);
                string currentSignature = graphRoot?.GetStateSignature();
                return !string.Equals(currentSignature, GraphViewBaselineText, StringComparison.Ordinal);
            }

            public string TryCompileText(string text, out bool error, out byte[] compiledData)
            {
                compiledData = null;
                try
                {
                    compiledData = ME3ConditionalsCompiler.Compile(text);
                    //the compiler is somewhat... lacking, in proper validation, so we use decompiler to see if compilation
                    //produced something useful (it should throw if there's an error)
                    new CNDFile.ConditionalEntry { Data = compiledData }.Decompile();
                }
                catch (Exception e)
                {
                    error = true;
                    return $"Compilation Error!\n{e.GetType().Name}: {e.Message}";
                }

                error = false;
                return "Compiled!";
            }

            public string Compile(string text, out bool error)
            {
                var original = Conditional.Data;
                try
                {
                    Conditional.Compile(text);
                    //the compiler is somewhat... lacking, in proper validation, so we use decompiler to see if compilation
                    //produced something useful (it should throw if there's an error)
                    Conditional.Decompile();
                }
                catch (Exception e)
                {
                    Conditional.Data = original;
                    error = true;
                    return $"Compilation Error!\n{e.GetType().Name}: {e.Message}";
                }
                if (!original.AsSpan().SequenceEqual(Conditional.Data))
                {
                    IsModified = true;
                }

                error = false;
                return "Compiled!";
            }
        }

        [Serializable]
        private sealed class ConditionalDragData
        {
            public Guid SourceWindowId { get; }
            public int ID { get; }
            public byte[] Data { get; }
            public string ScriptText { get; }
            public MEGame SourceGame { get; }

            public ConditionalDragData(Guid sourceWindowId, int id, byte[] data, string scriptText = null, MEGame sourceGame = MEGame.LE3)
            {
                SourceWindowId = sourceWindowId;
                ID = id;
                Data = data;
                ScriptText = scriptText;
                SourceGame = sourceGame;
            }
        }

        private enum ConditionalEditorViewMode
        {
            Text,
            Graph,
            Nodes
        }

        private ConditionalEditorViewMode _activeViewMode = ConditionalEditorViewMode.Text;
        private bool IsVisualGraphModeActive => _activeViewMode is ConditionalEditorViewMode.Graph or ConditionalEditorViewMode.Nodes;

        private static ConditionalEditorViewMode ResolveInitialViewMode()
        {
            string saved = Settings.ConditionalsEditor_DefaultView;
            if (!string.IsNullOrWhiteSpace(saved) && Enum.TryParse(saved, ignoreCase: true, out ConditionalEditorViewMode parsed))
            {
                return parsed;
            }

            return Settings.ConditionalsEditor_DefaultGraphView
                ? ConditionalEditorViewMode.Graph
                : ConditionalEditorViewMode.Text;
        }

        private void ViewModeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_isSyncingViewModeRadio || !IsLoaded)
            {
                return;
            }

            ConditionalEditorViewMode requestedMode = sender == NodeViewRadio
                ? ConditionalEditorViewMode.Nodes
                : sender == GraphViewRadio
                    ? ConditionalEditorViewMode.Graph
                    : ConditionalEditorViewMode.Text;

            ApplyViewMode(requestedMode, saveSetting: true);
        }

        private void SyncViewModeRadios(ConditionalEditorViewMode mode)
        {
            _isSyncingViewModeRadio = true;
            try
            {
                if (TextViewRadio != null) TextViewRadio.IsChecked = mode == ConditionalEditorViewMode.Text;
                if (GraphViewRadio != null) GraphViewRadio.IsChecked = mode == ConditionalEditorViewMode.Graph;
                if (NodeViewRadio != null) NodeViewRadio.IsChecked = mode == ConditionalEditorViewMode.Nodes;
            }
            finally
            {
                _isSyncingViewModeRadio = false;
            }
        }

        private void ApplyViewMode(ConditionalEditorViewMode mode, bool saveSetting)
        {
            CaptureActiveDraft();
            _activeViewMode = mode;
            SyncViewModeRadios(mode);

            bool succeeded = true;
            switch (mode)
            {
                case ConditionalEditorViewMode.Graph:
                    succeeded = SwitchToGraphView();
                    break;
                case ConditionalEditorViewMode.Nodes:
                    succeeded = SwitchToNodeView();
                    break;
                default:
                    SwitchToTextView();
                    break;
            }

            if (!succeeded)
            {
                _activeViewMode = ConditionalEditorViewMode.Text;
                SyncViewModeRadios(ConditionalEditorViewMode.Text);
                SwitchToTextView();
            }

            if (saveSetting)
            {
                Settings.ConditionalsEditor_DefaultView = _activeViewMode.ToString();
                Settings.ConditionalsEditor_DefaultGraphView = _activeViewMode == ConditionalEditorViewMode.Graph;
                Settings.Save();
            }
        }

        private ConditionGraphRootViewModel GetOrCreateGraphViewModel(CondListEntry entry)
        {
            if (entry.DraftGraphViewModel != null)
            {
                entry.EnsureGraphViewBaseline(entry.DraftGraphViewModel);
                return entry.DraftGraphViewModel;
            }

            if (entry.PreserveGraphView && entry.GraphViewModel != null)
            {
                entry.EnsureGraphViewBaseline(entry.GraphViewModel);
                return entry.GraphViewModel;
            }

            string text = GetConditionText(entry);
            ConditionGraphRootViewModel graphRoot = entry.IsPackageConditional
                ? ConditionGraphRootViewModel.FromUnrealScript(text, entry.Game)
                : ConditionGraphRootViewModel.FromDecompiledText(text);
            entry.SetGraphViewModel(graphRoot, preserveGraphView: false);
            return graphRoot;
        }

        private bool SwitchToGraphView()
        {
            if (SelectedCond == null)
            {
                TextViewPanel.Visibility = Visibility.Collapsed;
                NodeViewControl.Visibility = Visibility.Collapsed;
                GraphViewControl.Visibility = Visibility.Visible;
                return true;
            }

            try
            {
                _isInitializingGraphView = true;
                ConditionGraphRootViewModel graphRoot = GetOrCreateGraphViewModel(SelectedCond);
                GraphViewControl.DataContext = graphRoot;
                TextViewPanel.Visibility = Visibility.Collapsed;
                NodeViewControl.Visibility = Visibility.Collapsed;
                GraphViewControl.Visibility = Visibility.Visible;
                return true;
            }
            catch (Exception ex)
            {
                compilationMsgBox.Text = $"Failed to parse conditional for graph view: {ex.Message}";
                return false;
            }
            finally
            {
                _isInitializingGraphView = false;
            }
        }

        private bool SwitchToNodeView()
        {
            if (SelectedCond == null)
            {
                TextViewPanel.Visibility = Visibility.Collapsed;
                GraphViewControl.Visibility = Visibility.Collapsed;
                NodeViewControl.Visibility = Visibility.Visible;
                return true;
            }

            try
            {
                _isInitializingGraphView = true;
                ConditionGraphRootViewModel graphRoot = GetOrCreateGraphViewModel(SelectedCond);
                if (SelectedCond.NodeGraphViewModel == null || !ReferenceEquals(SelectedCond.NodeGraphViewModel.GraphRoot, graphRoot))
                {
                    SelectedCond.NodeGraphViewModel?.DisposeSubscriptions();
                    SelectedCond.NodeGraphViewModel = new ConditionNodeGraphViewModel(graphRoot);
                }
                else
                {
                    SelectedCond.NodeGraphViewModel.SyncFromUnderlyingModel();
                }

                NodeViewControl.DataContext = SelectedCond.NodeGraphViewModel;
                TextViewPanel.Visibility = Visibility.Collapsed;
                GraphViewControl.Visibility = Visibility.Collapsed;
                NodeViewControl.Visibility = Visibility.Visible;
                return true;
            }
            catch (Exception ex)
            {
                compilationMsgBox.Text = $"Failed to parse conditional for node view: {ex.Message}";
                return false;
            }
            finally
            {
                _isInitializingGraphView = false;
            }
        }

        private void SwitchToTextView()
        {
            TextViewPanel.Visibility = Visibility.Visible;
            GraphViewControl.Visibility = Visibility.Collapsed;
            NodeViewControl.Visibility = Visibility.Collapsed;

            if (SelectedCond != null)
            {
                DisplayCondition();
            }
        }

        private ConditionGraphRootViewModel GetActiveVisualGraphRoot()
        {
            return _activeViewMode switch
            {
                ConditionalEditorViewMode.Graph => GraphViewControl?.DataContext as ConditionGraphRootViewModel,
                ConditionalEditorViewMode.Nodes => (NodeViewControl?.DataContext as ConditionNodeGraphViewModel)?.GraphRoot,
                _ => null
            };
        }

        private void CaptureActiveDraft()
        {
            if (SelectedCond is null)
            {
                return;
            }

            ConditionGraphRootViewModel graphRoot = GetActiveVisualGraphRoot();
            if (graphRoot is not null && (SelectedCond.HasDraft || SelectedCond.HasGraphViewChanges(graphRoot)))
            {
                SelectedCond.SetDraftGraph(graphRoot);
            }
        }

        private void GraphView_OnButtonClicked(object sender, RoutedEventArgs e)
        {
            if (_isDisplayingCondition || _isInitializingGraphView || _activeViewMode != ConditionalEditorViewMode.Graph || SelectedCond is null)
            {
                return;
            }

            var entry = SelectedCond;
            if (GraphViewControl.DataContext is not ConditionGraphRootViewModel graphRoot)
            {
                return;
            }

            // Button.ClickEvent fires before Button.Command executes in WPF, so defer
            // draft detection until after the command has mutated the graph ViewModel.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_activeViewMode == ConditionalEditorViewMode.Graph && ReferenceEquals(SelectedCond, entry) &&
                    ReferenceEquals(GraphViewControl.DataContext, graphRoot))
                {
                    MarkGraphDraftIfChanged(entry, graphRoot);
                }
            });
        }

        private void GraphView_OnEdited(object sender, RoutedEventArgs e)
        {
            if (!_isDisplayingCondition && !_isInitializingGraphView && _activeViewMode == ConditionalEditorViewMode.Graph &&
                SelectedCond is not null && GraphViewControl.DataContext is ConditionGraphRootViewModel graphRoot)
            {
                MarkGraphDraftIfChanged(SelectedCond, graphRoot);
            }
        }

        private void ConditionalsEditorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_activeViewMode != ConditionalEditorViewMode.Nodes ||
                NodeViewControl?.DataContext is not ConditionNodeGraphViewModel { IsFullyParsed: true } nodeVm ||
                e.OriginalSource is TextBoxBase ||
                Keyboard.FocusedElement is TextBoxBase)
            {
                return;
            }

            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (nodeVm.Undo())
                {
                    e.Handled = true;
                }
            }
            else if ((e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) ||
                     (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                if (nodeVm.Redo())
                {
                    e.Handled = true;
                }
            }
        }

        private void NodeView_OnGraphModified(object sender, EventArgs e)
        {
            if (!_isDisplayingCondition && !_isInitializingGraphView && _activeViewMode == ConditionalEditorViewMode.Nodes &&
                SelectedCond is not null && NodeViewControl.DataContext is ConditionNodeGraphViewModel nodeVm)
            {
                if (SelectedCond.HasDraft && SelectedCond.DraftText is null && !SelectedCond.HasGraphViewChanges(nodeVm.GraphRoot))
                {
                    SelectedCond.ClearDraft();
                }
                else
                {
                    MarkGraphDraftIfChanged(SelectedCond, nodeVm.GraphRoot);
                }
            }
        }

        private static void MarkGraphDraftIfChanged(CondListEntry entry, ConditionGraphRootViewModel graphRoot)
        {
            if (!entry.HasDraft && !entry.HasGraphViewChanges(graphRoot))
            {
                return;
            }

            entry.SetDraftGraph(graphRoot);
        }

        private void RecompileAll_Click(object sender, RoutedEventArgs e)
        {
            var modified = new List<string>();
            foreach (CondListEntry condListEntry in Conditionals)
            {
                if (condListEntry.IsPackageConditional)
                {
                    CompilePackageEntry(condListEntry, DecompileEntry(condListEntry), null, out bool pkgError);
                    if (pkgError)
                    {
                        modified.Add(condListEntry.ID.ToString());
                    }
                }
                else
                {
                    condListEntry.Compile(condListEntry.Conditional.Decompile(), out bool error);
                    if (error)
                    {
                        modified.Add(condListEntry.ID.ToString());
                    }
                }
            }

            modified.AddRange(Conditionals.Where(c => c.IsModified).Select(c => c.ID.ToString()).ToList());

            if (modified.Any())
            {
                new ListDialog(modified, "Modified Conditionals", "These conditionals did not recompile properly!", this).Show();
            }
            else
            {
                MessageBox.Show("All conditionals recompiled identically!");
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // Note that you can have more than one file.
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files == null || files.Length == 0 || !BioAutoConditionalsHelper.IsSupportedConditionalFilePath(files[0]))
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                }
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // Note that you can have more than one file.
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                LoadFile(files[0]);
            }
        }

        #region Asset Database References Side Pane

        private bool HasSelectedReference() => SelectedCondReference != null;

        private bool CanOpenSelectedReferenceInPackageEditor() => SelectedCondReference is { CanOpenInPackageEditor: true };

        private bool HasVisibleReferences() => FilteredCondReferences.Count > 0;

        private void UpdateReferencesPaneLayout()
        {
            if (ReferencesPane == null || ReferencesPaneSplitter == null || ReferencesPaneColumn == null || ReferencesSplitterColumn == null)
            {
                return;
            }

            bool show = IsFileLoaded && ShowReferencesPane;
            if (show)
            {
                ReferencesSplitterColumn.Width = new GridLength(5);
                ReferencesPaneColumn.MinWidth = 180;
                ReferencesPaneColumn.Width = new GridLength(Math.Max(180, _referencesPaneWidth));
                ReferencesPaneSplitter.Visibility = Visibility.Visible;
                ReferencesPane.Visibility = Visibility.Visible;
            }
            else
            {
                if (ReferencesPane.Visibility == Visibility.Visible && ReferencesPaneColumn.ActualWidth >= 180)
                {
                    _referencesPaneWidth = ReferencesPaneColumn.ActualWidth;
                }

                ReferencesPaneSplitter.Visibility = Visibility.Collapsed;
                ReferencesPane.Visibility = Visibility.Collapsed;
                ReferencesSplitterColumn.Width = new GridLength(0);
                ReferencesPaneColumn.MinWidth = 0;
                ReferencesPaneColumn.Width = new GridLength(0);
            }
        }

        private void ReferencesPaneSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
        {
            if (ReferencesPaneColumn != null && ReferencesPaneColumn.ActualWidth >= 180)
            {
                _referencesPaneWidth = ReferencesPaneColumn.ActualWidth;
            }
        }

        private async void EnsureReferencesLoadedForCurrentFile(bool forceReload)
        {
            if (_isClosing || !IsFileLoaded)
            {
                return;
            }

            MEGame targetGame = CurrentGame;
            int loadVersion = ++_referencesLoadVersion;

            if (!forceReload && _referencesSnapshot != null && _referencesSnapshot.Game == targetGame)
            {
                // Check if database on disk changed since this snapshot was loaded
                string dbPath = AssetDatabaseWindow.GetDBPath(targetGame);
                DateTime currentWrite = !string.IsNullOrEmpty(dbPath) && System.IO.File.Exists(dbPath)
                    ? System.IO.File.GetLastWriteTimeUtc(dbPath)
                    : default;
                if (currentWrite == _referencesSnapshot.DatabaseWriteTimeUtc)
                {
                    _referencesTargetGame = targetGame;
                    RefreshSelectedConditionalReferences();
                    return;
                }
            }

            _referencesTargetGame = targetGame;
            _isLoadingReferences = true;
            _referencesLoadError = null;
            _isReferencesDbMissingOrOutdated = false;
            UpdateReferencesPresentation();
            CommandManager.InvalidateRequerySuggested();

            PlotReferencesLoadResult result = await PlotReferencesStore.LoadAsync(targetGame, forceReload);
            if (_isClosing || loadVersion != _referencesLoadVersion)
            {
                return;
            }

            ApplyReferencesLoadResult(result);
        }

        internal void ApplyReferencesLoadResult(PlotReferencesLoadResult result)
        {
            _isLoadingReferences = false;
            if (result == null)
            {
                _referencesSnapshot = null;
                _referencesLoadError = "Failed to load Asset Database references.";
                _isReferencesDbMissingOrOutdated = false;
            }
            else
            {
                _referencesTargetGame = result.Game;
                _referencesSnapshot = result.Snapshot;
                _referencesLoadError = result.ErrorMessage;
                _isReferencesDbMissingOrOutdated = result.IsDatabaseMissingOrOutdated;
            }

            RefreshSelectedConditionalReferences();
            CommandManager.InvalidateRequerySuggested();
        }

        private void RefreshSelectedConditionalReferences()
        {
            if (SelectedCond == null || _referencesSnapshot == null)
            {
                _allSelectedCondReferences = Array.Empty<PlotReferenceItem>();
            }
            else
            {
                _allSelectedCondReferences = _referencesSnapshot.GetReferences(PlotRecordType.Conditional, SelectedCond.ID);
            }

            ApplyReferencesFilter();
        }

        private void ApplyReferencesFilter()
        {
            FilteredCondReferences.ClearEx();
            if (_allSelectedCondReferences.Count > 0)
            {
                if (string.IsNullOrWhiteSpace(ReferencesFilterText))
                {
                    FilteredCondReferences.AddRange(_allSelectedCondReferences);
                }
                else
                {
                    FilteredCondReferences.AddRange(_allSelectedCondReferences.Where(r => r.MatchesFilter(ReferencesFilterText)));
                }
            }

            if (SelectedCondReference != null && !FilteredCondReferences.Contains(SelectedCondReference))
            {
                SelectedCondReference = null;
            }

            UpdateReferencesPresentation();
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateReferencesPresentation()
        {
            int totalCount = _allSelectedCondReferences.Count;
            int visibleCount = FilteredCondReferences.Count;
            string gameLabel = _referencesTargetGame != MEGame.Unknown ? _referencesTargetGame.ToString() : "Asset";

            if (_isLoadingReferences)
            {
                ReferencesToggleText = "References (...)";
                ReferencesHeaderText = "References";
                ReferencesHeaderToolTip = $"Loading {gameLabel} Asset Database...";
                ReferencesStatusMessage = $"Loading {gameLabel} Asset Database...";
                ReferencesFooterText = $"Loading {gameLabel} Asset DB...";
                OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                return;
            }

            if (!string.IsNullOrEmpty(_referencesLoadError))
            {
                ReferencesToggleText = "References";
                ReferencesHeaderText = "References";
                ReferencesHeaderToolTip = _referencesLoadError;
                ReferencesStatusMessage = _referencesLoadError;
                ReferencesFooterText = $"{gameLabel} Asset DB unavailable";
                OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                return;
            }

            if (SelectedCond == null)
            {
                ReferencesToggleText = "References";
                ReferencesHeaderText = "References";
                ReferencesHeaderToolTip = $"References from {gameLabel} Asset Database";
                ReferencesStatusMessage = "Select a conditional to view its Asset Database references.";
                ReferencesFooterText = _referencesSnapshot != null ? $"{gameLabel} Asset DB" : "Asset Database";
                OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
                return;
            }

            ReferencesToggleText = _referencesSnapshot != null
                ? $"References ({totalCount})"
                : "References";

            ReferencesHeaderText = HasReferencesFilterText && visibleCount != totalCount
                ? $"References ({visibleCount} / {totalCount})"
                : $"References ({totalCount})";

            ReferencesHeaderToolTip = $"Shows everywhere conditional {SelectedCond.ID} is referenced in the {gameLabel} Asset Database.\nDouble-click or right-click a reference to open it in the relevant tool.";

            if (_referencesSnapshot == null)
            {
                ReferencesStatusMessage = "Asset Database references have not been loaded yet.";
            }
            else if (totalCount == 0)
            {
                ReferencesStatusMessage = $"No references found in {gameLabel} Asset Database for conditional {SelectedCond.ID}.";
            }
            else if (visibleCount == 0)
            {
                ReferencesStatusMessage = "No references match the current filter.";
            }
            else
            {
                ReferencesStatusMessage = null;
            }

            ReferencesFooterText = totalCount > 0 && _allSelectedCondReferences.Any(r => r.IsMod)
                ? $"{gameLabel} Asset DB • Mod files in red • Double-click to open"
                : $"{gameLabel} Asset DB • Double-click to open";
            OnPropertyChanged(nameof(ShowOpenAssetDatabaseAction));
        }

        private void ReferencesListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            ListBoxItem item = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item != null)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private void ReferencesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            ListBoxItem item = FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item?.DataContext is PlotReferenceItem clickedReference)
            {
                SelectedCondReference = clickedReference;
                OpenSelectedReference(forcePackageEditor: false);
                e.Handled = true;
            }
        }

        private void OpenSelectedReference(bool forcePackageEditor)
        {
            if (SelectedCondReference == null)
            {
                return;
            }

            PlotReferenceLauncher.OpenReference(
                this,
                _referencesTargetGame,
                SelectedCondReference,
                forcePackageEditor,
                tryHandleInCurrentWindow: (resolvedPath, reference) =>
                {
                    bool isConditionalRef = string.Equals(reference.Tool, "CndEd", StringComparison.Ordinal)
                        || reference.Context == PlotUsageContext.Conditional;
                    if (!isConditionalRef
                        || string.IsNullOrWhiteSpace(CurrentFilePath)
                        || !string.Equals(Path.GetFullPath(resolvedPath), Path.GetFullPath(CurrentFilePath), StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    int targetId = reference.Context == PlotUsageContext.Conditional && reference.ContainerID.HasValue
                        ? reference.ContainerID.Value
                        : reference.UIndex;
                    CondListEntry match = Conditionals.FirstOrDefault(c => c.ID == targetId);
                    if (match == null)
                    {
                        return false;
                    }

                    EnsureEntryVisibleInFilter(match);
                    SelectedCond = match;
                    ConditionalsListBox.ScrollIntoView(match);
                    return true;
                });
        }

        internal bool MatchesConditionalsFilter(CondListEntry entry)
        {
            if (entry == null)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(ConditionalsFilterText))
            {
                return true;
            }

            string query = ConditionalsFilterText.Trim();
            if (FilterConditionalIds && entry.ID.ToString().Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (FilterBiowareNames
                && !string.IsNullOrWhiteSpace(entry.FallbackPlotPath)
                && entry.FallbackPlotPath.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (FilterSemanticNames
                && !string.IsNullOrWhiteSpace(entry.PlotLabel)
                && entry.PlotLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private void RefreshConditionalsFilter()
        {
            ICollectionView view = CollectionViewSource.GetDefaultView(Conditionals);
            if (view == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(ConditionalsFilterText))
            {
                view.Filter = null;
            }
            else
            {
                view.Filter = item => item is CondListEntry entry && MatchesConditionalsFilter(entry);
            }

            view.Refresh();

            if (SelectedCond != null && !MatchesConditionalsFilter(SelectedCond))
            {
                SelectedCond = view.Cast<CondListEntry>().FirstOrDefault();
            }
            else if (SelectedCond == null)
            {
                SelectedCond = view.Cast<CondListEntry>().FirstOrDefault();
            }

            CommandManager.InvalidateRequerySuggested();
        }

        private void EnsureEntryVisibleInFilter(CondListEntry entry)
        {
            if (entry != null && HasConditionalsFilterText && !MatchesConditionalsFilter(entry))
            {
                ConditionalsFilterText = string.Empty;
            }
        }

        private void OpenSelectedReferenceInExplorer()
        {
            if (SelectedCondReference != null)
            {
                PlotReferenceLauncher.OpenInWindowsExplorer(this, _referencesTargetGame, SelectedCondReference, "ConditionalsEditor.OpenReferenceFileLocation");
            }
        }

        private void CopySelectedReference()
        {
            if (SelectedCondReference != null)
            {
                Clipboard.SetText(SelectedCondReference.ClipboardText);
            }
        }

        private void CopyAllReferences()
        {
            if (FilteredCondReferences.Count == 0)
            {
                return;
            }

            var sb = new StringBuilder();
            foreach (PlotReferenceItem reference in FilteredCondReferences)
            {
                sb.AppendLine(reference.ClipboardText);
            }
            Clipboard.SetText(sb.ToString().TrimEnd());
        }

        private void OpenAssetDatabase()
        {
            PlotReferenceLauncher.OpenAssetDatabaseWindow();
        }

        #endregion
    }
}
