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
using LegendaryExplorerCore.Unreal;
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

        public ObservableCollectionExtended<CondListEntry> Conditionals { get; } = new();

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
                }
            }
        }

        private CNDFile _file;
        public CNDFile File
        {
            get => _file;
            set => SetProperty(ref _file, value);
        }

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
            LoadCommands();
            InitializeComponent();
            HideHexBox = true;
            PopulateVanillaConditionalsMenu();
            RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile, CNDFileFilter);
        }

        private void PopulateVanillaConditionalsMenu()
        {
            foreach (string fileName in VanillaConditionalFiles)
            {
                var menuItem = new MenuItem
                {
                    Header = fileName,
                    Tag = fileName
                };
                menuItem.Click += VanillaConditionalMenuItem_Click;
                VanillaConditionals_MenuItem.Items.Add(menuItem);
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

            ConditionalEditorViewMode initialMode = ResolveInitialViewMode();
            ApplyViewMode(initialMode, saveSetting: false);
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
        }

        private async void UpdateAssetDatabase()
        {
            if (IsBusy)
            {
                return;
            }

            CommitPendingLabelEdit();
            CaptureActiveDraft();

            if (File != null && (_hasDeletedEntries || Conditionals.Any(c => c.HasUnsavedChanges)))
            {
                MessageBoxResult saveChoice = MessageBox.Show(
                    this,
                    $"{Path.GetFileName(File.FilePath) ?? "This conditionals file"} has unsaved changes. Save before updating the Asset Database?",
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

            MEGame targetGame = AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(CurrentFilePath, MEGame.LE3);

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
                string summary = AssetDBPlotUpdater.FormatSummary(result);
                AssetDbUpdateStatus = summary;
                if (File != null && compilationMsgBox != null)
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
                var originalData = _selectedCond.Conditional.Data;
                var newData = ((ReadOptimizedByteProvider)hexBox.ByteProvider).Span;
                if (!newData.SequenceEqual(originalData))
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
                    SelectedCond.ID = newID;
                    SyncLabelTextBox();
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
            ConditionalLabelInfo updatedInfo = ConditionalLabelStore.SetUserLabel(entry.ID, newLabel, MEGame.LE3);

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
            if (Conditionals.Remove(SelectedCond))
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
                    var newCond = new CondListEntry(new CNDFile.ConditionalEntry
                    {
                        Data = SelectedCond.Conditional.Data.ArrayClone(),
                        ID = newID
                    })
                    {
                        IsModified = true
                    };
                    Conditionals.Add(newCond);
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

        private bool TrySave()
        {
            if (PrepareDraftsForSave() && Validate())
            {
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
                    Title = $"Conditionals Editor - {d.FileName}";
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
                var d = new SaveFileDialog { Filter = CNDFileFilter };
                if (DirectoryMemory.ShowDialog(d) == true)
                {
                    SaveFile(d.FileName);
                    MessageBox.Show(this, "Done.");
                }
            }
        }

        private void SaveFile(string filePath = null)
        {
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

        private bool FileIsLoaded() => File is not null;

        private void OpenFile()
        {
            var d = new OpenFileDialog
            {
                Filter = CNDFileFilter,
                Title = "Open Conditionals file",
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

                textToCompile = graphRoot.Serialize();
                validationError = null;
                return true;
            }

            textToCompile = entry.DraftText ?? entry.Conditional.Decompile();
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
            SelectedCond = entry;
            ConditionalsListBox.ScrollIntoView(entry);
            compilationMsgBox.Text = entry.CompilationErrors ?? string.Empty;
        }

        private void DisplayCondition()
        {
            try
            {
                hexBox.ByteProvider = new ReadOptimizedByteProvider(_selectedCond.Conditional.Data);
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

        private static string GetConditionText(CondListEntry entry)
        {
            if (entry.DraftText is not null)
            {
                return entry.DraftText;
            }

            if (entry.DraftGraphViewModel is not null)
            {
                return entry.DraftGraphViewModel.Serialize();
            }

            return entry.Conditional.Decompile();
        }

        private bool CanCompile()
        {
            return SelectedCond is not null && (IsVisualGraphModeActive || !string.IsNullOrWhiteSpace(ConditionalTextBox.Text));
        }

        private bool HasModifiedDrafts() => Conditionals.Any(c => c.HasDraft);

        public void LoadFile(string filePath, int cndId)
        {
            LoadFile(filePath);
            SelectedCond = Conditionals.FirstOrDefault(c => c.ID == cndId);
            ConditionalsListBox.ScrollIntoView(SelectedCond);
        }

        public void LoadFile(string filePath)
        {
            Conditionals.ClearEx();
            SelectedCond = null;
            _hasDeletedEntries = false;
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
                Title = "Conditionals Editor";
                return;
            }

            CurrentFileName = Path.GetFileName(filePath);
            CurrentFilePath = filePath;
            Title = $"Conditionals Editor - {filePath}";
            Conditionals.AddRange(File.ConditionalEntries.OrderBy(c => c.ID).Select(c => new CondListEntry(c)));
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

            File = new CNDFile
            {
                ConditionalEntries = new List<CNDFile.ConditionalEntry>(),
                FilePath = d.FileName
            };
            CurrentFileName = Path.GetFileName(d.FileName);
            CurrentFilePath = d.FileName;
            RecentsController.AddRecent(d.FileName, false, null); // Can we infer game this file is for?
            RecentsController.SaveRecentList(true);
            Title = $"Conditionals Editor - {d.FileName}";
            Conditionals.Clear();
            SelectedCond = null;
            _hasDeletedEntries = false;
            SaveFile();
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
            int? nextId = Conditionals.LastOrDefault()?.ID + 1;
            if (PromptDialog.Prompt(this, "Enter ID for new entry", defaultValue: nextId?.ToString(), selectText: true) is string txt)
            {
                if (int.TryParse(txt, out int newID) && newID > 0)
                {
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
                MessageBoxResult.No == MessageBox.Show($"{Path.GetFileName(File?.FilePath) ?? "Untitled file"} has unsaved changes. Do you really want to close Conditionals Editor?",
                                                       "Unsaved changes", MessageBoxButton.YesNo))
            {
                e.Cancel = true;
                return;
            }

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

            var data = new DataObject(ConditionalsDragFormat, new ConditionalDragData(_windowInstanceId, draggedConditional.ID, draggedConditional.Conditional.Data.ArrayClone()));
            DragDrop.DoDragDrop(ConditionalsListBox, data, DragDropEffects.Copy);
        }

        private void ConditionalsListBox_DragOver(object sender, DragEventArgs e)
        {
            if (File is null || !e.Data.GetDataPresent(ConditionalsDragFormat) || e.Data.GetData(ConditionalsDragFormat) is not ConditionalDragData dragData)
            {
                return;
            }

            e.Effects = dragData.SourceWindowId == _windowInstanceId ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        }

        private void ConditionalsListBox_Drop(object sender, DragEventArgs e)
        {
            if (File is null || !e.Data.GetDataPresent(ConditionalsDragFormat) || e.Data.GetData(ConditionalsDragFormat) is not ConditionalDragData dragData)
            {
                return;
            }

            e.Handled = true;
            if (dragData.SourceWindowId == _windowInstanceId)
            {
                return;
            }

            var newCond = new CondListEntry(new CNDFile.ConditionalEntry
            {
                Data = dragData.Data.ArrayClone(),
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

            int insertIndex = GetDropIndex(e.GetPosition(ConditionalsListBox));
            Conditionals.Insert(insertIndex, newCond);
            SelectedCond = newCond;
            ConditionalsListBox.ScrollIntoView(newCond);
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
                        Conditional.ID = value;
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

            public ConditionGraphRootViewModel GraphViewModel { get; set; }

            public ConditionNodeGraphViewModel NodeGraphViewModel { get; set; }

            public bool PreserveGraphView { get; set; }

            public string GraphViewBaselineText { get; private set; }

            public CondListEntry(CNDFile.ConditionalEntry conditional)
            {
                Conditional = conditional;
                _iD = conditional.ID;
                RefreshPlotLabelInfo();
            }

            public void RefreshPlotLabelInfo()
            {
                ApplyPlotLabelInfo(ConditionalLabelStore.GetLabelInfo(_iD));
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

            public ConditionalDragData(Guid sourceWindowId, int id, byte[] data)
            {
                SourceWindowId = sourceWindowId;
                ID = id;
                Data = data;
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
            var graphRoot = ConditionGraphRootViewModel.FromDecompiledText(text);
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

        private void NodeView_OnGraphModified(object sender, EventArgs e)
        {
            if (!_isDisplayingCondition && !_isInitializingGraphView && _activeViewMode == ConditionalEditorViewMode.Nodes &&
                SelectedCond is not null && NodeViewControl.DataContext is ConditionNodeGraphViewModel nodeVm)
            {
                MarkGraphDraftIfChanged(SelectedCond, nodeVm.GraphRoot);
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
                condListEntry.Compile(condListEntry.Conditional.Decompile(), out bool error);
                if (error)
                {
                    modified.Add(condListEntry.ID.ToString());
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
                string ext = Path.GetExtension(files[0]).ToLower();
                if (ext != ".cnd")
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
    }
}
