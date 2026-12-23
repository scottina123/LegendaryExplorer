using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Highlighting.Xshd;
using ICSharpCode.AvalonEdit.Rendering;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.ConditionalsEditor;
using LegendaryExplorer.Tools.PlotDatabase;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.PlotElements;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.Unreal;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.CoalescedEditor
{
    /// <summary>
    /// A direct in-editor coalesced file editor that opens .bin files without extracting to XML.
    /// </summary>
    public partial class CoalescedEditorWindow : TrackingNotifyPropertyChangedWindowBase, IRecents
    {
        private readonly string StateFilePath;
        public string Toolname { get; }
        private const string DefaultGame3ManifestBaseName = "Coalesced";
        private static readonly TimeSpan SearchRegexTimeout = TimeSpan.FromMilliseconds(500);
        private static readonly Regex TlkReferenceRegex = new(@"\b\d{5,10}\b", RegexOptions.Compiled);
        private static readonly Regex PlotAssignmentRegex = new(@"(?<key>\b[A-Za-z_][A-Za-z0-9_]*\b)\s*=\s*(?<id>\d+)", RegexOptions.Compiled);
        private static readonly Regex PlotXmlPropertyRegex = new(@"<Property\s+name=\""(?<key>[^\""]+)\""[^>]*>\s*(?<id>\d+)\s*</Property>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly ConcurrentDictionary<string, PlotElementType[]> PlotKeyTypesCache = new(StringComparer.OrdinalIgnoreCase);

        public ObservableCollection<OpenCoalescedFile> OpenFiles { get; } = new();

        private OpenCoalescedFile _selectedFile;
        public OpenCoalescedFile SelectedFile
        {
            get => _selectedFile;
            set
            {
                if (!ReferenceEquals(_selectedFile, value))
                {
                    if (!_isRestoringState && _selectedFile != null)
                    {
                        CaptureCurrentEditorViewState();
                        _selectedFile.SyncDirtyDocuments();
                    }

                    if (SetProperty(ref _selectedFile, value))
                    {
                        OnSelectedFileChanged();
                        CommandManager.InvalidateRequerySuggested();
                    }
                }
            }
        }

        private string _statusText = "Ready";
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        private bool _isFindReplaceVisible;
        public bool IsFindReplaceVisible
        {
            get => _isFindReplaceVisible;
            set
            {
                if (SetProperty(ref _isFindReplaceVisible, value) && value)
                {
                    UpdateSearchStatus();
                }
            }
        }

        private string _findText;
        public string FindText
        {
            get => _findText;
            set
            {
                if (SetProperty(ref _findText, value))
                {
                    ResetSearchState();
                    if (IsFindReplaceVisible)
                        UpdateSearchStatus();
                }
            }
        }

        private string _replaceText = string.Empty;
        public string ReplaceText
        {
            get => _replaceText;
            set => SetProperty(ref _replaceText, value);
        }

        private bool _findMatchCase;
        public bool FindMatchCase
        {
            get => _findMatchCase;
            set
            {
                if (SetProperty(ref _findMatchCase, value))
                {
                    ResetSearchState();
                    if (IsFindReplaceVisible)
                        UpdateSearchStatus();
                }
            }
        }

        private bool _findWholeWord;
        public bool FindWholeWord
        {
            get => _findWholeWord;
            set
            {
                if (SetProperty(ref _findWholeWord, value))
                {
                    ResetSearchState();
                    if (IsFindReplaceVisible)
                        UpdateSearchStatus();
                }
            }
        }

        private bool _findUseRegex;
        public bool FindUseRegex
        {
            get => _findUseRegex;
            set
            {
                if (SetProperty(ref _findUseRegex, value))
                {
                    ResetSearchState();
                    if (IsFindReplaceVisible)
                        UpdateSearchStatus();
                }
            }
        }

        private bool _findWrapAround = true;
        public bool FindWrapAround
        {
            get => _findWrapAround;
            set => SetProperty(ref _findWrapAround, value);
        }

        private string _searchStatusText = "Enter text to search.";
        public string SearchStatusText
        {
            get => _searchStatusText;
            set => SetProperty(ref _searchStatusText, value);
        }

        private bool _showTlkBoxes = true;
        public bool ShowTlkBoxes
        {
            get => _showTlkBoxes;
            set
            {
                if (!SetProperty(ref _showTlkBoxes, value))
                    return;

                InvalidateAnnotationCache();
                if (!_isRestoringState)
                {
                    UpdateTlkInlineAnnotations();
                    ResetSearchState();
                    if (IsFindReplaceVisible)
                        UpdateSearchStatus();
                    SaveOpenFilesList();
                }
            }
        }

        public ICommand OpenFileCommand { get; set; }
        public ICommand SaveCommand { get; set; }
        public ICommand SaveAsCommand { get; set; }
        public ICommand ExportToFolderCommand { get; set; }
        public ICommand CloseTabCommand { get; set; }
        public ICommand ShowFindReplaceCommand { get; set; }
        public ICommand ShowReplaceCommand { get; set; }
        public ICommand FindNextCommand { get; set; }
        public ICommand FindPreviousCommand { get; set; }
        public ICommand ReplaceCommand { get; set; }
        public ICommand ReplaceAllCommand { get; set; }
        public ICommand CloseFindReplaceCommand { get; set; }

        private bool _suppressEditorEvents;
        private bool _isRestoringState;
        private bool _isApplyingSearchMatch;
        private readonly XmlTagMatchRenderer _xmlTagMatchRenderer = new();
        private readonly SelectionMatchRenderer _selectionMatchRenderer = new();
        private readonly TlkInlineAnnotationGenerator _tlkInlineAnnotationGenerator;
        private readonly DispatcherTimer _editDebounceTimer;
        private TextDocument _subscribedDocument;
        private CoalescedSearchMatch? _currentSearchMatch;
        private Point _tabDragStartPoint;
        private OpenCoalescedFile _tabDragSource;
        private bool _pendingSessionRestore;
        private bool _isWindowClosed;
        private int _viewStateRestoreVersion;
        private bool _preserveSearchStatusOnNextDebounce;

        // Cached XML comment/CDATA presence for fast tag matching
        private TextDocument _cachedXmlTriviaDocument;
        private ITextSourceVersion _cachedXmlTriviaVersion;
        private bool _cachedXmlHasCommentsOrCData;

        // Cached TLK/plot annotations for the current document snapshot
        private TextDocument _cachedAnnotationsDocument;
        private ITextSourceVersion _cachedAnnotationsVersion;
        private MEGame _cachedAnnotationsGame;
        private bool _cachedAnnotationsShowTlkBoxes;
        private List<ResolvedTlkAnnotation> _cachedAnnotations;

        public CoalescedEditorWindow() : this("CoalescedEditor",
            Path.Combine(AppDirectories.AppDataFolder, "CoalescedEditorState.json"), restoreSession: true)
        {
        }

        internal CoalescedEditorWindow(string recentsToolName, string stateFilePath, bool restoreSession)
            : base("Coalesced Editor", true)
        {
            Toolname = recentsToolName;
            StateFilePath = stateFilePath;
            _tlkInlineAnnotationGenerator = new TlkInlineAnnotationGenerator(SelectTlkStringRef);
            _editDebounceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _editDebounceTimer.Tick += EditDebounceTimer_Tick;
            LoadCommands();
            InitializeComponent();
            DataContext = this;
            RecentsController.ConfigureGameTabs(new[] { MEGame.ME3, MEGame.LE3 }, MEGame.LE3);
            RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadCoalescedFile,
                "Coalesced files (*.bin)|*.bin");
            TextEditor.PreviewMouseRightButtonDown += TextEditor_PreviewMouseRightButtonDown;
            TextEditor.TextArea.TextView.BackgroundRenderers.Add(_xmlTagMatchRenderer);
            TextEditor.TextArea.TextView.BackgroundRenderers.Add(_selectionMatchRenderer);
            TextEditor.TextArea.TextView.ElementGenerators.Add(_tlkInlineAnnotationGenerator);
            TextEditor.TextChanged += TextEditor_TextChanged;
            TextEditor.TextArea.Caret.PositionChanged += TextArea_Caret_PositionChanged;
            TextEditor.TextArea.SelectionChanged += TextArea_SelectionChanged;
            AttachDocumentChangedHandler(TextEditor.Document);
            if (restoreSession)
            {
                _pendingSessionRestore = true;
                Loaded += CoalescedEditorWindow_Loaded;
            }
            UpdateWelcomeVisibility();
            ScottinaPreset.Applied += OnScottinaPresetApplied;
            ThemeManager.ThemeChanged += OnThemeChanged;
        }

        private void CoalescedEditorWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= CoalescedEditorWindow_Loaded;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, RestoreSessionIfPending);
        }

        private void RestoreSessionIfPending()
        {
            if (!_pendingSessionRestore || _isWindowClosed)
            {
                return;
            }

            _pendingSessionRestore = false;
            bool hasHistory = File.Exists(Path.Combine(AppDirectories.AppDataFolder, Toolname, "RECENTFILES"));
            RestoreOpenFiles();
            if (!hasHistory && OpenFiles.Count > 0)
            {
                // Seed the first history from existing tabs; later restores keep saved MRU order.
                var restoredRecents = OpenFiles.OrderByDescending(file => file == SelectedFile).Select(file =>
                {
                    MEGame game = GetFileGame(file.FilePath);
                    return new RecentsControl.RecentItem(file.FilePath, game == MEGame.Unknown ? null : game);
                }).ToArray();
                RecentsController.PropogateRecentsChange(false, restoredRecents);
                RecentsController.SaveRecentList(true);
            }
            UpdateWelcomeVisibility();
        }

        private void LoadCommands()
        {
            OpenFileCommand = new GenericCommand(OpenFile);
            SaveCommand = new GenericCommand(SaveCurrentFile, () => SelectedFile != null);
            SaveAsCommand = new GenericCommand(SaveCurrentFileAs, () => SelectedFile != null);
            ExportToFolderCommand = new GenericCommand(ExportToFolder, () => SelectedFile != null);
            CloseTabCommand = new GenericCommand(CloseCurrentTab, () => SelectedFile != null);
            ShowFindReplaceCommand = new GenericCommand(() => ShowFindReplace(focusReplace: false), () => SelectedFile != null);
            ShowReplaceCommand = new GenericCommand(() => ShowFindReplace(focusReplace: true), () => SelectedFile != null);
            FindNextCommand = new GenericCommand(FindNext, () => SelectedFile != null);
            FindPreviousCommand = new GenericCommand(FindPrevious, () => SelectedFile != null);
            ReplaceCommand = new GenericCommand(ReplaceCurrent, () => SelectedFile != null);
            ReplaceAllCommand = new GenericCommand(ReplaceAll, () => SelectedFile != null);
            CloseFindReplaceCommand = new GenericCommand(CloseFindReplace);
        }

        private void OpenFile()
        {
            var dlg = new CommonOpenFileDialog("Open Coalesced File");
            dlg.Filters.Add(new CommonFileDialogFilter("Coalesced Files", "*.bin"));
            if (DirectoryMemory.ShowDialog(dlg, this, global::LegendaryExplorer.Misc.AppSettings.Settings.CoalescedEditor_SourcePath) != CommonFileDialogResult.Ok)
                return;

            LoadCoalescedFile(dlg.FileName);
        }

        private void EditorContextMenu_Cut_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TextEditor?.Focus();
                TextEditor?.Cut();
            }
            catch (ExternalException)
            {
                StatusText = "Unable to access clipboard.";
            }
        }

        private void EditorContextMenu_Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TextEditor?.Focus();
                TextEditor?.Copy();
            }
            catch (ExternalException)
            {
                StatusText = "Unable to access clipboard.";
            }
        }

        private void EditorContextMenu_Paste_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TextEditor?.Focus();
                TextEditor?.Paste();
            }
            catch (ExternalException)
            {
                StatusText = "Unable to access clipboard.";
            }
        }

        private void EditorContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu contextMenu)
                return;

            // Remove previously added dynamic items
            for (int i = contextMenu.Items.Count - 1; i >= 0; i--)
            {
                if (contextMenu.Items[i] is FrameworkElement { Tag: "PlotNav" })
                    contextMenu.Items.RemoveAt(i);
            }

            if (TextEditor?.Document == null)
                return;

            var game = GetSelectedFileGame();
            if (game == MEGame.Unknown)
                return;

            var reference = FindPlotReferenceAtCaret();
            if (reference == null)
                return;

            var (key, plotId) = reference.Value;
            var inferredTypes = GetPlotElementTypesForKey(key);
            var (resolvedType, plotElement) = TryResolvePlotElement(inferredTypes, plotId, game);

            // If nothing was inferred from the key and nothing resolved from the database, nothing to show
            if (inferredTypes.Length == 0 && resolvedType == null)
                return;

            bool addedSeparator = false;
            void EnsureSeparator()
            {
                if (!addedSeparator)
                {
                    contextMenu.Items.Add(new Separator { Tag = "PlotNav" });
                    addedSeparator = true;
                }
            }

            // Offer CND editor if the key name suggests a conditional OR the database resolved it as one
            bool isConditional = Array.IndexOf(inferredTypes, PlotElementType.Conditional) >= 0 || resolvedType == PlotElementType.Conditional;
            if (isConditional && game.IsGame3())
            {
                EnsureSeparator();
                int capturedId = plotId;
                var capturedGame = game;
                var cndItem = new MenuItem
                {
                    Header = $"Open Conditional {plotId} in Conditionals Editor",
                    Icon = TryFindResource("ConditionalsEditorMenuIcon"),
                    Tag = "PlotNav"
                };
                cndItem.Click += (_, _) => OpenConditionalInEditor(capturedId, capturedGame);
                contextMenu.Items.Add(cndItem);
            }

            if (plotElement != null)
            {
                EnsureSeparator();
                var capturedElement = plotElement;
                var capturedGame = game;
                var displayType = resolvedType ?? inferredTypes.FirstOrDefault();
                var dbItem = new MenuItem
                {
                    Header = $"Open {displayType} {plotId} in Plot Database",
                    Icon = TryFindResource("PlotDatabaseMenuIcon"),
                    Tag = "PlotNav"
                };
                dbItem.Click += (_, _) => OpenPlotElementInDatabase(capturedElement, capturedGame);
                contextMenu.Items.Add(dbItem);
            }
        }

        private (string key, int plotId)? FindPlotReferenceAtCaret()
        {
            var document = TextEditor?.Document;
            if (document == null)
                return null;

            int caretOffset = Math.Clamp(TextEditor.CaretOffset, 0, document.TextLength);
            var line = document.GetLineByOffset(caretOffset);
            string lineText = document.GetText(line.Offset, line.Length);
            int lineRelativeOffset = caretOffset - line.Offset;

            // Try matches where the caret is within the match range
            foreach (Match match in PlotAssignmentRegex.Matches(lineText))
            {
                if (lineRelativeOffset < match.Index || lineRelativeOffset > match.Index + match.Length)
                    continue;

                if (int.TryParse(match.Groups["id"].Value, out int plotId))
                    return (match.Groups["key"].Value, plotId);
            }

            foreach (Match match in PlotXmlPropertyRegex.Matches(lineText))
            {
                var idGroup = match.Groups["id"];
                if (lineRelativeOffset < idGroup.Index || lineRelativeOffset > idGroup.Index + idGroup.Length)
                    continue;

                if (int.TryParse(idGroup.Value, out int plotId))
                    return (match.Groups["key"].Value, plotId);
            }

            return null;
        }

        private static (PlotElementType? resolvedType, PlotElement plotElement) TryResolvePlotElement(IReadOnlyList<PlotElementType> inferredTypes, int plotId, MEGame game)
        {
            // First try types inferred from key name
            foreach (var plotType in inferredTypes)
            {
                var element = PlotDatabases.FindPlotElementFromID(plotId, plotType, game);
                if (element != null)
                    return (plotType, element);
            }

            // Fall back to trying common types when key name is unrecognized
            PlotElementType[] fallbackTypes = [PlotElementType.Conditional, PlotElementType.Integer, PlotElementType.State, PlotElementType.Float, PlotElementType.Transition];
            foreach (var plotType in fallbackTypes)
            {
                if (inferredTypes.Contains(plotType))
                    continue;

                var element = PlotDatabases.FindPlotElementFromID(plotId, plotType, game);
                if (element != null)
                    return (plotType, element);
            }

            return (null, null);
        }

        private async void OpenConditionalInEditor(int conditionalId, MEGame game)
        {
            StatusText = $"Searching mounted .cnd files for conditional {conditionalId}...";
            string matchedFile = null;
            try
            {
                matchedFile = await Task.Run(() => FindMountedConditionalFile(conditionalId, game));
            }
            catch (Exception ex)
            {
                if (!_isWindowClosed)
                {
                    StatusText = $"Error searching conditionals: {ex.Message}";
                    MessageBox.Show(this, $"Failed to search mounted .cnd files:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            if (_isWindowClosed)
                return;

            if (matchedFile != null)
            {
                StatusText = $"Opened conditional {conditionalId} from {Path.GetFileName(matchedFile)}.";
                var cndEd = new ConditionalsEditorWindow();
                cndEd.Show();
                cndEd.LoadFile(matchedFile, conditionalId);
            }
            else
            {
                StatusText = $"Conditional {conditionalId} not found in mounted .cnd files.";
                MessageBox.Show(this, $"Could not find conditional {conditionalId} in any mounted .cnd file.");
            }
        }

        private static string FindMountedConditionalFile(int conditionalId, MEGame game)
        {
            var cookedDirs = new List<string>();
            var dlcFolders = MELoadedDLC.GetEnabledDLCFolders(game);
            if (dlcFolders != null)
            {
                foreach (var dir in dlcFolders.OrderByDescending(dir => MELoadedDLC.GetMountPriority(dir, game)))
                {
                    if (string.IsNullOrWhiteSpace(dir))
                        continue;

                    var cooked = Path.Combine(dir, game.CookedDirName());
                    if (Directory.Exists(cooked))
                        cookedDirs.Add(cooked);
                }
            }

            var baseCooked = MEDirectories.GetCookedPath(game);
            if (!string.IsNullOrWhiteSpace(baseCooked) && Directory.Exists(baseCooked))
                cookedDirs.Add(baseCooked);

            foreach (var dir in cookedDirs)
            {
                IEnumerable<string> cndFiles;
                try
                {
                    cndFiles = Directory.EnumerateFiles(dir, "*.cnd");
                }
                catch
                {
                    continue;
                }

                foreach (var cndFile in cndFiles)
                {
                    try
                    {
                        var cnd = CNDFile.FromFile(cndFile);
                        if (cnd?.ConditionalEntries?.Any(c => c.ID == conditionalId) == true)
                            return cndFile;
                    }
                    catch
                    {
                        // Skip unreadable or malformed .cnd files and keep searching.
                    }
                }
            }

            return null;
        }

        private static void OpenPlotElementInDatabase(PlotElement element, MEGame game)
        {
            var plotDb = new PlotManagerWindow(game, element);
            plotDb.Show();
        }

        public void LoadCoalescedFile(string filePath)
        {
            if (!_isRestoringState && _pendingSessionRestore)
            {
                RestoreSessionIfPending();
            }

            LoadCoalescedFileInternal(filePath, selectAfterLoad: true, showErrors: true);
        }

        private OpenCoalescedFile LoadCoalescedFileInternal(string filePath, bool selectAfterLoad, bool showErrors)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    StatusText = $"File not found: {filePath}";
                    return null;
                }

                // Check if already open
                var existing = OpenFiles.FirstOrDefault(f => f.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    if (selectAfterLoad)
                    {
                        SelectedFile = existing;
                        if (!_isRestoringState) AddRecentFile(filePath);
                        StatusText = $"Switched to already-open file: {Path.GetFileName(filePath)}";
                    }
                    return existing;
                }

                using var fs = File.OpenRead(filePath);
                bool isGame3 = CoalescedConverter.IsGame3Coalesced(fs);
                var coalFile = new OpenCoalescedFile { FilePath = filePath, IsGame3 = isGame3 };

                if (isGame3)
                {
                    var xmlMap = CoalescedConverter.DecompileGame3ToMemory(fs);
                    var manifestName = GetUniqueGame3ManifestFileName(filePath, xmlMap);
                    coalFile.ManifestFileName = manifestName;
                    coalFile.FileNames.Add(manifestName);
                    coalFile.FileContents[manifestName] = BuildGame3ManifestXml(filePath, xmlMap.Keys);

                    foreach (var kvp in xmlMap.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        coalFile.FileNames.Add(kvp.Key);
                        coalFile.FileContents[kvp.Key] = kvp.Value;
                    }
                }
                else
                {
                    var name = Path.GetFileName(filePath);
                    var iniMap = CoalescedConverter.DecompileLE1LE2ToMemory(fs, name);
                    foreach (var kvp in iniMap.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        coalFile.FileNames.Add(kvp.Key);
                        coalFile.FileContents[kvp.Key] = IniToDisplayString(kvp.Value);
                    }
                }

                if (coalFile.FileNames.Count > 0)
                    coalFile.SelectedFileName = isGame3 && coalFile.FileNames.Count > 1 ? coalFile.FileNames[1] : coalFile.FileNames[0];

                coalFile.LastSaved = File.GetLastWriteTime(filePath);
                coalFile.HasUnsavedChanges = false;

                OpenFiles.Add(coalFile);
                if (selectAfterLoad)
                {
                    SelectedFile = coalFile;
                    UpdateWelcomeVisibility();
                    StatusText = $"Opened: {Path.GetFileName(filePath)} ({coalFile.FileNames.Count} files)";
                    if (!_isRestoringState) AddRecentFile(filePath);
                }

                return coalFile;
            }
            catch (Exception ex)
            {
                StatusText = $"Error opening file: {ex.Message}";
                if (showErrors)
                {
                    MessageBox.Show(this, $"Failed to open coalesced file:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return null;
            }
        }

        public void NavigateToReference(string filePath, string innerFileName, string searchText)
        {
            LoadCoalescedFile(filePath);

            var openFile = OpenFiles.FirstOrDefault(f => f.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase));
            if (openFile == null)
            {
                return;
            }

            SelectedFile = openFile;
            bool hasSearchText = !string.IsNullOrWhiteSpace(searchText);
            if (!string.IsNullOrWhiteSpace(innerFileName))
            {
                var matchingInnerFile = openFile.FileNames.FirstOrDefault(name => name.Equals(innerFileName, StringComparison.OrdinalIgnoreCase));
                if (matchingInnerFile != null)
                {
                    CaptureCurrentEditorViewState();
                    openFile.SyncDirtyDocuments();
                    _suppressEditorEvents = true;
                    try
                    {
                        openFile.SelectedFileName = matchingInnerFile;
                        FileListBox.SelectedItem = matchingInnerFile;
                        UpdateEditorContent(restoreViewState: !hasSearchText);
                    }
                    finally
                    {
                        _suppressEditorEvents = false;
                    }
                }
            }

            if (!hasSearchText || TextEditor?.Document == null || TextEditor.Document.TextLength == 0)
            {
                return;
            }

            string text = TextEditor.Document.Text;
            int matchIndex = FindReferenceMatchIndex(text, searchText);
            if (matchIndex < 0)
            {
                return;
            }

            // Cancel any pending async scroll restore so it cannot override this navigation target.
            _viewStateRestoreVersion++;
            TextEditor.Select(matchIndex, searchText.Length);
            var location = TextEditor.Document.GetLocation(matchIndex);
            TextEditor.ScrollToLine(location.Line);
            TextEditor.Focus();
        }

        private static int FindReferenceMatchIndex(string text, string searchText)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(searchText))
                return -1;

            // For purely numeric references (such as TLK IDs), prefer a whole-number boundary match.
            if (searchText.All(char.IsDigit))
            {
                int searchFrom = 0;
                while (searchFrom < text.Length)
                {
                    int idx = text.IndexOf(searchText, searchFrom, StringComparison.Ordinal);
                    if (idx < 0)
                        break;

                    bool leftOk = idx == 0 || !char.IsDigit(text[idx - 1]);
                    int endIdx = idx + searchText.Length;
                    bool rightOk = endIdx >= text.Length || !char.IsDigit(text[endIdx]);
                    if (leftOk && rightOk)
                        return idx;

                    searchFrom = idx + 1;
                }
            }

            return text.IndexOf(searchText, StringComparison.OrdinalIgnoreCase);
        }

        private void SaveCurrentFile()
        {
            if (SelectedFile == null) return;
            SaveCoalescedFile(SelectedFile, SelectedFile.FilePath);
        }

        private void SaveCurrentFileAs()
        {
            if (SelectedFile == null) return;

            var dlg = new SaveFileDialog
            {
                Filter = "Coalesced Binary Files (*.bin)|*.bin",
                FileName = Path.GetFileName(SelectedFile.FilePath),
                InitialDirectory = Path.GetDirectoryName(SelectedFile.FilePath)
            };

            if (DirectoryMemory.ShowDialog(dlg) != true)
                return;

            var existingOther = OpenFiles.FirstOrDefault(f =>
                !ReferenceEquals(f, SelectedFile) &&
                f.FilePath.Equals(dlg.FileName, StringComparison.OrdinalIgnoreCase));
            if (existingOther != null)
            {
                MessageBox.Show(this,
                    $"'{Path.GetFileName(dlg.FileName)}' is already open in another tab. Close that tab first before overwriting it.",
                    "File Already Open", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (SaveCoalescedFile(SelectedFile, dlg.FileName))
            {
                SelectedFile.FilePath = dlg.FileName;
                InvalidateAnnotationCache();
                UpdateTlkInlineAnnotations();
            }
        }

        private bool SaveCoalescedFile(OpenCoalescedFile coalFile, string destinationPath)
        {
            string tempFilePath = null;
            try
            {
                coalFile.SyncDirtyDocuments();

                using MemoryStream ms = coalFile.IsGame3
                    ? CompileGame3CoalescedFromMemory(coalFile, destinationPath)
                    : CompileLE1LE2CoalescedFromMemory(coalFile, destinationPath);

                string destDir = Path.GetDirectoryName(Path.GetFullPath(destinationPath));
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);

                // Write to a sibling temp file first so I/O failures never truncate/corrupt the existing .bin.
                tempFilePath = Path.Combine(destDir ?? string.Empty, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
                using (var outFs = File.Create(tempFilePath))
                {
                    ms.Position = 0;
                    ms.CopyTo(outFs);
                    outFs.Flush(true);
                }

                File.Move(tempFilePath, destinationPath, overwrite: true);
                tempFilePath = null;

                coalFile.LastSaved = File.GetLastWriteTime(destinationPath);
                coalFile.HasUnsavedChanges = false;
                StatusText = $"Saved: {Path.GetFileName(destinationPath)}";
                AddRecentFile(destinationPath);
                return true;
            }
            catch (Exception ex)
            {
                StatusText = $"Error saving: {ex.Message}";
                MessageBox.Show(this, $"Failed to save coalesced file:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                if (tempFilePath != null)
                {
                    try { File.Delete(tempFilePath); } catch { }
                }
            }
        }

        private static MemoryStream CompileLE1LE2CoalescedFromMemory(OpenCoalescedFile coalFile, string destinationPath)
        {
            var iniMap = new Dictionary<string, DuplicatingIni>(StringComparer.OrdinalIgnoreCase);
            foreach (var fileName in GetOrderedInnerFileNames(coalFile))
            {
                if (coalFile.FileContents.TryGetValue(fileName, out var text))
                {
                    iniMap[fileName] = DisplayStringToIni(text, fileName);
                }
            }

            var loc = destinationPath.GetUnrealLocalization();
            if (loc == MELocalization.None)
                loc = MELocalization.INT;

            return CoalescedConverter.CompileLE1LE2FromMemory(iniMap, loc);
        }

        private static IEnumerable<string> GetOrderedInnerFileNames(OpenCoalescedFile coalFile)
        {
            var yielded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fileName in coalFile.FileNames)
            {
                if (yielded.Add(fileName))
                    yield return fileName;
            }

            foreach (var fileName in coalFile.FileContents.Keys)
            {
                if (yielded.Add(fileName))
                    yield return fileName;
            }
        }

        private void ExportToFolder()
        {
            if (SelectedFile == null) return;

            var dlg = new CommonOpenFileDialog("Select Export Destination Folder")
            {
                IsFolderPicker = true
            };

            if (DirectoryMemory.ShowDialog(dlg, this) != CommonFileDialogResult.Ok)
                return;

            try
            {
                SelectedFile.SyncDirtyDocuments();
                var destPath = dlg.FileName;

                if (SelectedFile.IsGame3)
                {
                    Directory.CreateDirectory(destPath);
                    if (!TryGetGame3ManifestFileName(SelectedFile, out var manifestName))
                    {
                        manifestName = GetUniqueGame3ManifestFileName(SelectedFile.FilePath, SelectedFile.FileContents);
                    }

                    if (!SelectedFile.FileContents.ContainsKey(manifestName))
                    {
                        var assetNames = SelectedFile.FileContents.Keys.Where(name => !name.Equals(manifestName, StringComparison.OrdinalIgnoreCase));
                        WriteFileWithinDirectory(destPath, manifestName, BuildGame3ManifestXml(SelectedFile.FilePath, assetNames));
                    }

                    foreach (var fileName in GetOrderedInnerFileNames(SelectedFile))
                    {
                        if (SelectedFile.FileContents.TryGetValue(fileName, out var content))
                        {
                            WriteFileWithinDirectory(destPath, fileName, content);
                        }
                    }
                }
                else
                {
                    var bundle = new LECoalescedBundle(Path.GetFileName(SelectedFile.FilePath));
                    foreach (var fileName in GetOrderedInnerFileNames(SelectedFile))
                    {
                        if (SelectedFile.FileContents.TryGetValue(fileName, out var text))
                        {
                            bundle.Files[fileName] = DisplayStringToIni(text, fileName);
                        }
                    }
                    bundle.WriteToDirectory(destPath);
                }

                StatusText = $"Exported to: {destPath}";
            }
            catch (Exception ex)
            {
                StatusText = $"Error exporting: {ex.Message}";
                MessageBox.Show(this, $"Failed to export:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CloseCurrentTab()
        {
            if (SelectedFile == null) return;
            CloseTab(SelectedFile);
        }

        private void CloseTab(OpenCoalescedFile file)
        {
            if (file == null) return;

            if (ReferenceEquals(SelectedFile, file))
            {
                CaptureCurrentEditorViewState();
                file.SyncDirtyDocuments();
            }

            if (file.HasUnsavedChanges)
            {
                var result = MessageBox.Show(this, $"'{file.DisplayName}' has unsaved changes. Save before closing?",
                    "Unsaved Changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

                if (result == MessageBoxResult.Cancel) return;
                if (result == MessageBoxResult.Yes && !SaveCoalescedFile(file, file.FilePath))
                {
                    return;
                }
            }

            int idx = OpenFiles.IndexOf(file);
            if (idx < 0) return;

            bool wasSelected = ReferenceEquals(SelectedFile, file);
            OpenFiles.RemoveAt(idx);
            file.ClearDocuments();

            if (wasSelected)
            {
                SelectedFile = OpenFiles.Count > 0
                    ? OpenFiles[Math.Min(idx, OpenFiles.Count - 1)]
                    : null;
            }

            UpdateWelcomeVisibility();
            StatusText = "Ready";
        }

        private void CloseTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is OpenCoalescedFile file)
            {
                CloseTab(file);
            }
        }

        private void TabHeader_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: OpenCoalescedFile file })
                return;

            if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null)
            {
                _tabDragSource = null;
                return;
            }

            _tabDragStartPoint = e.GetPosition(this);
            _tabDragSource = file;
        }

        private void TabHeader_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _tabDragSource == null || sender is not FrameworkElement fe || !ReferenceEquals(fe.Tag, _tabDragSource))
                return;

            Point currentPosition = e.GetPosition(this);
            if (Math.Abs(currentPosition.X - _tabDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(currentPosition.Y - _tabDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            var dragSource = _tabDragSource;
            _tabDragSource = null;
            try
            {
                DragDrop.DoDragDrop(fe, new DataObject(typeof(OpenCoalescedFile), dragSource), DragDropEffects.Move);
            }
            finally
            {
                _tabDragSource = null;
            }
        }

        private void TabHeader_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _tabDragSource = null;
        }

        private void TabHeader_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(typeof(OpenCoalescedFile)) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private void TabHeader_Drop(object sender, DragEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: OpenCoalescedFile targetFile } ||
                e.Data.GetData(typeof(OpenCoalescedFile)) is not OpenCoalescedFile sourceFile ||
                ReferenceEquals(sourceFile, targetFile))
            {
                return;
            }

            int sourceIndex = OpenFiles.IndexOf(sourceFile);
            int targetIndex = OpenFiles.IndexOf(targetFile);
            if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
                return;

            OpenFiles.Move(sourceIndex, targetIndex);
            SelectedFile = sourceFile;
            SaveOpenFilesList();
            e.Handled = true;
        }

        private static T FindAncestor<T>(DependencyObject dependencyObject) where T : DependencyObject
        {
            while (dependencyObject != null)
            {
                if (dependencyObject is T found)
                    return found;

                dependencyObject = dependencyObject switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(dependencyObject),
                    _ => LogicalTreeHelper.GetParent(dependencyObject)
                };
            }

            return null;
        }

        private void UpdateWelcomeVisibility()
        {
            if (RecentsController != null)
                RecentsController.Visibility = OpenFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (ContentArea != null)
                ContentArea.Visibility = OpenFiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (FilesTabControl != null)
                FilesTabControl.Visibility = OpenFiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (OpenFiles.Count == 0)
                IsFindReplaceVisible = false;
        }

        #region Editor Content Management

        private void AttachDocumentChangedHandler(TextDocument document)
        {
            if (ReferenceEquals(_subscribedDocument, document))
                return;

            if (_subscribedDocument != null)
                _subscribedDocument.Changed -= Document_Changed;

            _subscribedDocument = document;

            if (_subscribedDocument != null)
                _subscribedDocument.Changed += Document_Changed;
        }

        private void Document_Changed(object sender, DocumentChangeEventArgs e)
        {
            if (_suppressEditorEvents)
                return;

            InvalidateAnnotationCache();
            _tlkInlineAnnotationGenerator.ApplyDocumentChange(e);

            if (SelectedFile?.SelectedFileName != null)
            {
                SelectedFile.MarkDocumentDirty(SelectedFile.SelectedFileName);
            }
        }

        private void EditDebounceTimer_Tick(object sender, EventArgs e)
        {
            _editDebounceTimer.Stop();
            if (_isWindowClosed)
                return;

            SelectedFile?.SyncDirtyDocuments();
            UpdateTlkInlineAnnotations();
            if (IsFindReplaceVisible)
            {
                if (_preserveSearchStatusOnNextDebounce)
                    _preserveSearchStatusOnNextDebounce = false;
                else
                    UpdateSearchStatus();
            }
        }

        private void OnSelectedFileChanged()
        {
            if (FileListBox == null || TextEditor == null) return;

            _editDebounceTimer.Stop();
            InvalidateAnnotationCache();
            _suppressEditorEvents = true;
            try
            {
                if (_selectedFile != null)
                {
                    FileListBox.ItemsSource = _selectedFile.FileNames;
                    FileListBox.SelectedItem = _selectedFile.SelectedFileName;
                }
                else
                {
                    FileListBox.ItemsSource = null;
                    FileListBox.SelectedItem = null;
                }
                UpdateEditorContent();
            }
            finally
            {
                _suppressEditorEvents = false;
            }
        }

        private void FileListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEditorEvents) return;
            if (SelectedFile != null && FileListBox.SelectedItem is string selectedFile)
            {
                _editDebounceTimer.Stop();
                CaptureCurrentEditorViewState();
                SelectedFile.SyncDirtyDocuments();
                SelectedFile.SelectedFileName = selectedFile;
                _suppressEditorEvents = true;
                try { UpdateEditorContent(); }
                finally { _suppressEditorEvents = false; }
            }
        }

        private void UpdateEditorContent(bool restoreViewState = true)
        {
            bool wasSuppressed = _suppressEditorEvents;
            _suppressEditorEvents = true;
            _editDebounceTimer.Stop();
            InvalidateAnnotationCache();
            try
            {
                if (SelectedFile?.SelectedFileName != null &&
                    SelectedFile.FileContents.ContainsKey(SelectedFile.SelectedFileName))
                {
                    var doc = SelectedFile.GetOrCreateDocument(SelectedFile.SelectedFileName);
                    TextEditor.Document = doc;
                    AttachDocumentChangedHandler(doc);
                    TextEditor.SyntaxHighlighting = SelectedFile.IsGame3
                        ? GetXmlHighlighting()
                        : GetIniHighlighting();
                    SelectedFileHeader.Text = SelectedFile.SelectedFileName;
                }
                else
                {
                    var emptyDoc = new TextDocument();
                    TextEditor.Document = emptyDoc;
                    AttachDocumentChangedHandler(emptyDoc);
                    TextEditor.SyntaxHighlighting = null;
                    SelectedFileHeader.Text = "(no file selected)";
                }

                _xmlTagMatchRenderer.Clear();
                _selectionMatchRenderer.Clear();
                UpdateTlkInlineAnnotations();
                if (restoreViewState)
                {
                    RestoreCurrentEditorViewState();
                }
                else
                {
                    _viewStateRestoreVersion++;
                }
                UpdateXmlTagMatchHighlight();
                UpdateSelectionMatchHighlight();
                ResetSearchState();
                if (IsFindReplaceVisible)
                    UpdateSearchStatus();
            }
            finally
            {
                _suppressEditorEvents = wasSuppressed;
            }
        }

        private void TextEditor_TextChanged(object sender, EventArgs e)
        {
            if (_suppressEditorEvents) return;
            if (SelectedFile?.SelectedFileName != null)
            {
                SelectedFile.MarkDocumentDirty(SelectedFile.SelectedFileName);
            }

            InvalidateAnnotationCache();
            _preserveSearchStatusOnNextDebounce = false;
            _xmlTagMatchRenderer.Clear();
            _selectionMatchRenderer.Clear();
            UpdateXmlTagMatchHighlight();
            UpdateSelectionMatchHighlight();
            ResetSearchState();

            _editDebounceTimer.Stop();
            _editDebounceTimer.Start();
        }

        private void TextEditor_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (TextEditor?.Document == null)
                return;

            var position = TextEditor.GetPositionFromPoint(e.GetPosition(TextEditor));
            if (!position.HasValue)
                return;

            int offset = TextEditor.Document.GetOffset(position.Value.Location);
            bool insideSelection = TextEditor.SelectionLength > 0 &&
                                   offset >= TextEditor.SelectionStart &&
                                   offset <= TextEditor.SelectionStart + TextEditor.SelectionLength;
            if (!insideSelection)
            {
                TextEditor.CaretOffset = offset;
            }
        }

        private void TextEditor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && IsFindReplaceVisible)
            {
                CloseFindReplace();
                e.Handled = true;
            }
        }

        private void TextArea_Caret_PositionChanged(object sender, EventArgs e)
        {
            if (_suppressEditorEvents)
                return;

            if (!_isApplyingSearchMatch)
                ResetSearchState();

            UpdateXmlTagMatchHighlight();
        }

        private void TextArea_SelectionChanged(object sender, EventArgs e)
        {
            if (_suppressEditorEvents)
                return;

            if (!_isApplyingSearchMatch)
                ResetSearchState();

            UpdateSelectionMatchHighlight();
        }

        private void UpdateXmlTagMatchHighlight()
        {
            var document = TextEditor?.Document;
            if (document is null || SelectedFile?.IsGame3 != true)
            {
                _xmlTagMatchRenderer.Clear();
                return;
            }

            var caretOffset = TextEditor.CaretOffset;
            var match = FindMatchingXmlTagPair(document, caretOffset, () => DocumentHasXmlCommentsOrCData(document));
            if (match is null)
            {
                _xmlTagMatchRenderer.Clear();
                return;
            }

            _xmlTagMatchRenderer.SetMatches(match.Value.openIndex, match.Value.openLength, match.Value.closeIndex, match.Value.closeLength);
        }

        private bool DocumentHasXmlCommentsOrCData(TextDocument document)
        {
            var version = document.Version;
            if (ReferenceEquals(_cachedXmlTriviaDocument, document) &&
                _cachedXmlTriviaVersion != null &&
                version != null &&
                _cachedXmlTriviaVersion.CompareAge(version) == 0)
            {
                return _cachedXmlHasCommentsOrCData;
            }

            bool hasTrivia = IndexOfString(document, "<!--", 0) >= 0 || IndexOfString(document, "<![CDATA[", 0) >= 0;
            _cachedXmlTriviaDocument = document;
            _cachedXmlTriviaVersion = version;
            _cachedXmlHasCommentsOrCData = hasTrivia;
            return hasTrivia;
        }

        private void UpdateSelectionMatchHighlight()
        {
            var document = TextEditor?.Document;
            if (document is null)
            {
                _selectionMatchRenderer.Clear();
                return;
            }

            var selection = TextEditor.TextArea.Selection;
            if (selection is null || selection.IsEmpty || selection is RectangleSelection)
            {
                _selectionMatchRenderer.Clear();
                return;
            }

            int selectionStart = TextEditor.SelectionStart;
            int selectionLength = TextEditor.SelectionLength;
            if (selectionLength <= 0 || selectionStart < 0 || selectionStart + selectionLength > document.TextLength)
            {
                _selectionMatchRenderer.Clear();
                return;
            }

            string selectedText = document.GetText(selectionStart, selectionLength);
            if (string.IsNullOrWhiteSpace(selectedText) || selectedText.Contains('\r') || selectedText.Contains('\n'))
            {
                _selectionMatchRenderer.Clear();
                return;
            }

            var segments = new List<(int Offset, int Length)>();
            int docLength = document.TextLength;
            int startIndex = 0;

            while (startIndex <= docLength - selectedText.Length)
            {
                int matchIndex = document.IndexOf(selectedText, startIndex, docLength - startIndex, StringComparison.Ordinal);
                if (matchIndex < 0)
                    break;

                if (matchIndex != selectionStart)
                {
                    segments.Add((matchIndex, selectedText.Length));
                }

                startIndex = matchIndex + selectedText.Length;
            }

            _selectionMatchRenderer.SetMatches(segments);
        }

        internal static (int openIndex, int openLength, int closeIndex, int closeLength)? FindMatchingXmlTagPair(string text, int caretOffset)
        {
            if (string.IsNullOrEmpty(text))
                return null;

            return FindMatchingXmlTagPair(new StringTextSource(text), caretOffset, null);
        }

        private static (int openIndex, int openLength, int closeIndex, int closeLength)? FindMatchingXmlTagPair(ITextSource source, int caretOffset, Func<bool> hasCommentsOrCData)
        {
            if (source == null || source.TextLength == 0)
                return null;

            int len = source.TextLength;
            caretOffset = Math.Clamp(caretOffset, 0, len);

            // Fast check: determine if the caret is inside or adjacent to a valid XML element tag.
            int tagStart = -1;
            int tagEnd = -1;
            string tagName = null;
            bool isClosing = false;
            bool isSelfClosing = false;

            if (caretOffset < len && source.GetCharAt(caretOffset) == '<' &&
                TryParseXmlTag(source, caretOffset, out tagEnd, out tagName, out isClosing, out isSelfClosing))
            {
                tagStart = caretOffset;
            }
            else
            {
                const int maxBackwardTagScan = 16384;
                int scanMin = Math.Max(0, caretOffset - maxBackwardTagScan);
                for (int i = Math.Min(caretOffset - 1, len - 1); i >= scanMin; i--)
                {
                    if (source.GetCharAt(i) == '<')
                    {
                        if (TryParseXmlTag(source, i, out int parsedEnd, out string parsedName, out bool parsedClosing, out bool parsedSelfClosing) &&
                            caretOffset >= i && caretOffset <= parsedEnd)
                        {
                            tagStart = i;
                            tagEnd = parsedEnd;
                            tagName = parsedName;
                            isClosing = parsedClosing;
                            isSelfClosing = parsedSelfClosing;
                        }
                        break;
                    }
                }
            }

            if (tagStart < 0 || isSelfClosing || string.IsNullOrEmpty(tagName))
                return null;

            if ((hasCommentsOrCData == null || hasCommentsOrCData()) && IsInsideXmlCommentOrCData(source, tagStart))
                return null;

            if (!isClosing)
            {
                int depth = 1;
                int pos = tagEnd;
                while (pos < len)
                {
                    int lt = IndexOfChar(source, '<', pos);
                    if (lt < 0)
                        return null;

                    if (StartsWithAt(source, lt, "<!--"))
                    {
                        int closeComment = IndexOfString(source, "-->", lt + 4);
                        if (closeComment < 0)
                            return null;
                        pos = closeComment + 3;
                        continue;
                    }

                    if (StartsWithAt(source, lt, "<![CDATA["))
                    {
                        int closeCData = IndexOfString(source, "]]>", lt + 9);
                        if (closeCData < 0)
                            return null;
                        pos = closeCData + 3;
                        continue;
                    }

                    if (StartsWithAt(source, lt, "<?"))
                    {
                        int closePi = IndexOfString(source, "?>", lt + 2);
                        if (closePi < 0)
                            return null;
                        pos = closePi + 2;
                        continue;
                    }

                    if (TryParseXmlTag(source, lt, out int nextEnd, out string nextName, out bool nextIsClosing, out bool nextSelfClosing))
                    {
                        pos = nextEnd;
                        if (!nextSelfClosing && nextName.Equals(tagName, StringComparison.Ordinal))
                        {
                            if (!nextIsClosing)
                            {
                                depth++;
                            }
                            else
                            {
                                depth--;
                                if (depth == 0)
                                    return (tagStart, tagEnd - tagStart, lt, nextEnd - lt);
                            }
                        }
                    }
                    else
                    {
                        pos = lt + 1;
                    }
                }

                return null;
            }
            else
            {
                int depth = 1;
                int pos = tagStart - 1;
                while (pos >= 0)
                {
                    int gt = LastIndexOfChar(source, '>', pos);
                    if (gt < 0)
                        return null;

                    if (EndsWithAt(source, gt, "-->"))
                    {
                        int openComment = LastIndexOfString(source, "<!--", gt - 3);
                        if (openComment < 0)
                            return null;
                        pos = openComment - 1;
                        continue;
                    }

                    if (EndsWithAt(source, gt, "]]>"))
                    {
                        int openCData = LastIndexOfString(source, "<![CDATA[", gt - 3);
                        if (openCData < 0)
                            return null;
                        pos = openCData - 1;
                        continue;
                    }

                    if (EndsWithAt(source, gt, "?>"))
                    {
                        int openPi = LastIndexOfString(source, "<?", gt - 2);
                        if (openPi < 0)
                            return null;
                        pos = openPi - 1;
                        continue;
                    }

                    int lt = LastIndexOfChar(source, '<', gt - 1);
                    if (lt < 0)
                        return null;

                    if (TryParseXmlTag(source, lt, out int parsedEnd, out string prevName, out bool prevIsClosing, out bool prevSelfClosing) &&
                        parsedEnd == gt + 1)
                    {
                        pos = lt - 1;
                        if (!prevSelfClosing && prevName.Equals(tagName, StringComparison.Ordinal))
                        {
                            if (prevIsClosing)
                            {
                                depth++;
                            }
                            else
                            {
                                depth--;
                                if (depth == 0)
                                    return (lt, parsedEnd - lt, tagStart, tagEnd - tagStart);
                            }
                        }
                    }
                    else
                    {
                        pos = gt - 1;
                    }
                }

                return null;
            }
        }

        private static bool TryParseXmlTag(ITextSource source, int ltIndex, out int endIndex, out string name, out bool isClosing, out bool isSelfClosing)
        {
            endIndex = -1;
            name = null;
            isClosing = false;
            isSelfClosing = false;

            int len = source.TextLength;
            if (ltIndex < 0 || ltIndex >= len || source.GetCharAt(ltIndex) != '<')
                return false;

            int pos = ltIndex + 1;
            if (pos >= len)
                return false;

            char first = source.GetCharAt(pos);
            if (first == '!' || first == '?')
                return false;

            if (first == '/')
            {
                isClosing = true;
                pos++;
                if (pos >= len)
                    return false;
            }

            int nameStart = pos;
            char c = source.GetCharAt(pos);
            if (!IsXmlNameStartChar(c))
                return false;

            pos++;
            while (pos < len && IsXmlNameChar(source.GetCharAt(pos)))
                pos++;

            int nameEnd = pos;
            if (pos >= len)
                return false;

            char afterName = source.GetCharAt(pos);
            if (afterName != '>' && afterName != '/' && !char.IsWhiteSpace(afterName))
                return false;

            char quote = '\0';
            while (pos < len)
            {
                char ch = source.GetCharAt(pos);
                if (quote != '\0')
                {
                    if (ch == quote)
                        quote = '\0';
                }
                else if (ch == '"' || ch == '\'')
                {
                    quote = ch;
                }
                else if (ch == '<')
                {
                    return false;
                }
                else if (ch == '>')
                {
                    endIndex = pos + 1;
                    if (!isClosing)
                    {
                        int back = pos - 1;
                        while (back >= nameEnd && char.IsWhiteSpace(source.GetCharAt(back)))
                            back--;
                        isSelfClosing = back >= nameEnd && source.GetCharAt(back) == '/';
                    }
                    name = source.GetText(nameStart, nameEnd - nameStart);
                    return true;
                }

                pos++;
            }

            return false;
        }

        private static bool IsInsideXmlCommentOrCData(ITextSource source, int offset)
        {
            int lastCommentOpen = LastIndexOfString(source, "<!--", offset - 1);
            if (lastCommentOpen >= 0)
            {
                int lastCommentClose = LastIndexOfString(source, "-->", offset - 1);
                if (lastCommentClose < lastCommentOpen)
                    return true;
            }

            int lastCDataOpen = LastIndexOfString(source, "<![CDATA[", offset - 1);
            if (lastCDataOpen >= 0)
            {
                int lastCDataClose = LastIndexOfString(source, "]]>", offset - 1);
                if (lastCDataClose < lastCDataOpen)
                    return true;
            }

            return false;
        }

        private static bool IsXmlNameStartChar(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';

        private static bool IsXmlNameChar(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == ':' || c == '-' || c == '.';

        private static int IndexOfChar(ITextSource source, char target, int startIndex)
        {
            if (startIndex < 0) startIndex = 0;
            int count = source.TextLength - startIndex;
            return count > 0 ? source.IndexOf(target, startIndex, count) : -1;
        }

        private static int LastIndexOfChar(ITextSource source, char target, int fromIndex)
        {
            int count = Math.Min(fromIndex + 1, source.TextLength);
            return count > 0 ? source.LastIndexOf(target, 0, count) : -1;
        }

        private static bool StartsWithAt(ITextSource source, int index, string value)
        {
            if (index < 0 || index + value.Length > source.TextLength)
                return false;
            for (int i = 0; i < value.Length; i++)
            {
                if (source.GetCharAt(index + i) != value[i])
                    return false;
            }
            return true;
        }

        private static bool EndsWithAt(ITextSource source, int endInclusive, string value)
        {
            int start = endInclusive - value.Length + 1;
            return StartsWithAt(source, start, value);
        }

        private static int IndexOfString(ITextSource source, string value, int startIndex)
        {
            if (startIndex < 0) startIndex = 0;
            int count = source.TextLength - startIndex;
            return count >= value.Length ? source.IndexOf(value, startIndex, count, StringComparison.Ordinal) : -1;
        }

        private static int LastIndexOfString(ITextSource source, string value, int fromIndex)
        {
            int endExclusive = Math.Min(fromIndex + value.Length, source.TextLength);
            return endExclusive >= value.Length ? source.LastIndexOf(value, 0, endExclusive, StringComparison.Ordinal) : -1;
        }

        #endregion

        #region Find and Replace

        private readonly record struct TextReplacement(int StartOffset, int Length, string ReplacementText);
        private readonly record struct ResolvedTlkAnnotation(int AnchorOffset, int AnchorLength, string Text, bool IsTlkReference = false);
        private readonly record struct CoalescedSearchMatch(int AnchorOffset, int AnchorLength, int SortOffset, int SortSubOffset, int MatchLength, bool IsFriendly);

        private void ShowFindReplace(bool focusReplace = false)
        {
            if (SelectedFile == null || TextEditor == null)
                return;

            IsFindReplaceVisible = true;
            if (!string.IsNullOrEmpty(TextEditor.SelectedText) && !TextEditor.SelectedText.Contains('\n') && !TextEditor.SelectedText.Contains('\r'))
                FindText = TextEditor.SelectedText;
            else
                UpdateSearchStatus();

            var targetBox = focusReplace && !string.IsNullOrEmpty(FindText) ? ReplaceTextBox : FindTextBox;
            Dispatcher.InvokeAsync(() =>
            {
                if (!_isWindowClosed && IsFindReplaceVisible)
                {
                    targetBox.Focus();
                    targetBox.SelectAll();
                }
            });
        }

        private void CloseFindReplace()
        {
            IsFindReplaceVisible = false;
            TextEditor?.Focus();
        }

        private void FindNext()
        {
            FindNextInternal(searchBackward: false);
        }

        private void FindPrevious()
        {
            FindNextInternal(searchBackward: true);
        }

        private bool FindNextInternal(bool searchBackward, bool updateStatusOnNotFound = true)
        {
            if (TextEditor?.Document == null)
                return false;

            if (!TryCreateSearchRegex(out var regex, updateStatusOnError: true))
                return false;

            var text = TextEditor.Document.Text;
            if (string.IsNullOrEmpty(text))
            {
                if (updateStatusOnNotFound)
                {
                    SearchStatusText = "Current document is empty.";
                    StatusText = SearchStatusText;
                }
                return false;
            }

            List<CoalescedSearchMatch> matches;
            try
            {
                matches = GetSearchMatches(regex, text);
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Search timed out (pattern too complex).";
                StatusText = SearchStatusText;
                return false;
            }

            if (matches.Count == 0)
            {
                if (updateStatusOnNotFound)
                {
                    SearchStatusText = "Text not found in current document.";
                    StatusText = SearchStatusText;
                }
                return false;
            }

            CoalescedSearchMatch? match = searchBackward
                ? FindPreviousSearchMatch(matches)
                : FindNextSearchMatch(matches);

            if (match is null)
            {
                if (updateStatusOnNotFound)
                {
                    SearchStatusText = "Text not found in current document.";
                    StatusText = SearchStatusText;
                }
                return false;
            }

            ApplySearchMatch(match.Value);
            var location = TextEditor.Document.GetLocation(match.Value.AnchorOffset);
            StatusText = match.Value.IsFriendly
                ? $"Found in resolved reference text at line {location.Line}, column {location.Column}."
                : $"Found at line {location.Line}, column {location.Column}.";
            SearchStatusText = BuildMatchCountText(matches.Count);
            return true;
        }

        private void ReplaceCurrent()
        {
            if (TextEditor?.Document == null)
                return;

            if (!TryCreateSearchRegex(out var regex, updateStatusOnError: true))
                return;

            if (_currentSearchMatch is { IsFriendly: true })
            {
                SearchStatusText = "Resolved reference text is read-only.";
                StatusText = SearchStatusText;
                return;
            }

            Match selectedMatch;
            try
            {
                if (!TryGetSelectedMatch(regex, out selectedMatch))
                {
                    if (!FindNextInternal(searchBackward: false))
                        return;

                    if (_currentSearchMatch is { IsFriendly: true })
                    {
                        SearchStatusText = "Resolved reference text is read-only.";
                        StatusText = SearchStatusText;
                        return;
                    }

                    if (!TryGetSelectedMatch(regex, out selectedMatch))
                        return;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Search timed out (pattern too complex).";
                StatusText = SearchStatusText;
                return;
            }

            if (!TryGetReplacementText(selectedMatch, out var replacementText))
                return;

            _isApplyingSearchMatch = true;
            try
            {
                TextEditor.Document.Replace(selectedMatch.Index, selectedMatch.Length, replacementText);
                TextEditor.Select(selectedMatch.Index, replacementText.Length);
            }
            finally
            {
                _isApplyingSearchMatch = false;
            }

            ResetSearchState();
            if (!FindNextInternal(searchBackward: false, updateStatusOnNotFound: false))
            {
                _preserveSearchStatusOnNextDebounce = true;
                StatusText = "Replaced current match. No more matches.";
                SearchStatusText = "Replaced current match. No more matches.";
            }
            else
            {
                StatusText = "Replaced current match.";
            }
        }

        private void ReplaceAll()
        {
            if (TextEditor?.Document == null)
                return;

            if (!TryCreateSearchRegex(out var regex, updateStatusOnError: true))
                return;

            var text = TextEditor.Document.Text;
            var replacements = new List<TextReplacement>();
            var budget = Stopwatch.StartNew();

            try
            {
                int iterations = 0;
                for (var match = regex.Match(text); match.Success; match = match.NextMatch())
                {
                    if ((++iterations & 1023) == 0 && budget.Elapsed > SearchRegexTimeout)
                        throw new RegexMatchTimeoutException(text, regex.ToString(), SearchRegexTimeout);

                    if (match.Length == 0)
                        continue;

                    if (!TryGetReplacementText(match, out var replacementText))
                        return;

                    replacements.Add(new TextReplacement(match.Index, match.Length, replacementText));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Replace timed out (pattern too complex).";
                StatusText = SearchStatusText;
                return;
            }

            if (replacements.Count == 0)
            {
                StatusText = "No matches to replace.";
                SearchStatusText = StatusText;
                return;
            }

            int previousCaret = TextEditor.CaretOffset;
            TextEditor.Document.BeginUpdate();
            try
            {
                for (int i = replacements.Count - 1; i >= 0; i--)
                {
                    var replacement = replacements[i];
                    TextEditor.Document.Replace(replacement.StartOffset, replacement.Length, replacement.ReplacementText);
                }
            }
            finally
            {
                TextEditor.Document.EndUpdate();
            }

            int newCaret = Math.Clamp(previousCaret, 0, TextEditor.Document.TextLength);
            TextEditor.Select(newCaret, 0);
            TextEditor.CaretOffset = newCaret;
            TextEditor.Focus();
            ResetSearchState();
            _preserveSearchStatusOnNextDebounce = true;
            string message = $"Replaced {replacements.Count} match{(replacements.Count == 1 ? string.Empty : "es")}.";
            StatusText = message;
            SearchStatusText = message;
        }

        private void FindReplaceTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseFindReplace();
                e.Handled = true;
                return;
            }

            if (e.Key != Key.Enter)
                return;

            var returnFocusTextBox = sender as TextBox;
            int selectionStart = returnFocusTextBox?.SelectionStart ?? 0;
            int selectionLength = returnFocusTextBox?.SelectionLength ?? 0;

            if (sender == ReplaceTextBox)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                    ReplaceAll();
                else
                    ReplaceCurrent();
            }
            else
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                    FindPrevious();
                else
                    FindNext();
            }

            if (returnFocusTextBox != null)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_isWindowClosed && IsFindReplaceVisible && returnFocusTextBox.IsVisible)
                    {
                        returnFocusTextBox.Focus();
                        int maxStart = Math.Min(selectionStart, returnFocusTextBox.Text.Length);
                        int maxLength = Math.Min(selectionLength, returnFocusTextBox.Text.Length - maxStart);
                        returnFocusTextBox.Select(maxStart, maxLength);
                    }
                });
            }

            e.Handled = true;
        }

        private void UpdateSearchStatus()
        {
            if (TextEditor?.Document == null)
            {
                SearchStatusText = "No document selected.";
                return;
            }

            if (string.IsNullOrEmpty(FindText))
            {
                SearchStatusText = "Enter text to search.";
                return;
            }

            if (!TryCreateSearchRegex(out var regex, updateStatusOnError: true))
                return;

            try
            {
                SearchStatusText = BuildMatchCountText(GetSearchMatches(regex, TextEditor.Document.Text).Count);
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Search timed out (pattern too complex).";
                StatusText = SearchStatusText;
            }
        }

        private bool TryCreateSearchRegex(out Regex regex, bool updateStatusOnError = false)
        {
            regex = null;
            if (string.IsNullOrEmpty(FindText))
            {
                if (updateStatusOnError)
                    SearchStatusText = "Enter text to search.";
                return false;
            }

            try
            {
                var pattern = FindUseRegex ? FindText : Regex.Escape(FindText);
                if (FindWholeWord)
                    pattern = $@"\b(?:{pattern})\b";

                var options = RegexOptions.CultureInvariant | RegexOptions.Multiline;
                if (!FindMatchCase)
                    options |= RegexOptions.IgnoreCase;

                regex = new Regex(pattern, options, SearchRegexTimeout);
                return true;
            }
            catch (ArgumentException ex)
            {
                if (updateStatusOnError)
                    SearchStatusText = $"Invalid regular expression: {ex.Message}";
                StatusText = "Invalid search pattern.";
                return false;
            }
        }

        private string BuildMatchCountText(int count)
        {
            return count == 0
                ? "No matches in current document."
                : $"{count} match{(count == 1 ? string.Empty : "es")} in current document.";
        }

        private void ResetSearchState()
        {
            _currentSearchMatch = null;
        }

        private List<CoalescedSearchMatch> GetSearchMatches(Regex regex, string text)
        {
            var matches = new List<CoalescedSearchMatch>();
            var budget = Stopwatch.StartNew();
            int iterations = 0;

            for (var match = regex.Match(text); match.Success; match = match.NextMatch())
            {
                if ((++iterations & 1023) == 0 && budget.Elapsed > SearchRegexTimeout)
                    throw new RegexMatchTimeoutException(text, regex.ToString(), SearchRegexTimeout);

                if (match.Length == 0)
                    continue;

                matches.Add(new CoalescedSearchMatch(match.Index, match.Length, match.Index, match.Index, match.Length, false));
            }

            foreach (var annotation in GetResolvedTlkAnnotations(text))
            {
                for (var match = regex.Match(annotation.Text); match.Success; match = match.NextMatch())
                {
                    if ((++iterations & 1023) == 0 && budget.Elapsed > SearchRegexTimeout)
                        throw new RegexMatchTimeoutException(annotation.Text, regex.ToString(), SearchRegexTimeout);

                    if (match.Length == 0)
                        continue;

                    matches.Add(new CoalescedSearchMatch(annotation.AnchorOffset, annotation.AnchorLength, annotation.AnchorOffset, match.Index, match.Length, true));
                }
            }

            matches.Sort(static (a, b) =>
            {
                int cmp = a.SortOffset.CompareTo(b.SortOffset);
                if (cmp != 0) return cmp;
                cmp = (a.IsFriendly ? 1 : 0).CompareTo(b.IsFriendly ? 1 : 0);
                if (cmp != 0) return cmp;
                return a.SortSubOffset.CompareTo(b.SortSubOffset);
            });
            return matches;
        }

        private CoalescedSearchMatch? FindNextSearchMatch(List<CoalescedSearchMatch> matches)
        {
            if (_currentSearchMatch is CoalescedSearchMatch currentMatch)
            {
                int currentIndex = matches.FindIndex(match => match.Equals(currentMatch));
                if (currentIndex >= 0)
                {
                    if (currentIndex + 1 < matches.Count)
                        return matches[currentIndex + 1];

                    return FindWrapAround ? matches[0] : null;
                }
            }

            int startOffset = GetForwardSearchStart();
            foreach (var match in matches)
            {
                if (match.SortOffset >= startOffset)
                    return match;
            }

            return FindWrapAround ? matches[0] : null;
        }

        private CoalescedSearchMatch? FindPreviousSearchMatch(List<CoalescedSearchMatch> matches)
        {
            if (_currentSearchMatch is CoalescedSearchMatch currentMatch)
            {
                int currentIndex = matches.FindIndex(match => match.Equals(currentMatch));
                if (currentIndex >= 0)
                {
                    if (currentIndex > 0)
                        return matches[currentIndex - 1];

                    return FindWrapAround ? matches[^1] : null;
                }
            }

            int startOffset = GetBackwardSearchStart();
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                if (matches[i].SortOffset < startOffset)
                    return matches[i];
            }

            return FindWrapAround ? matches[^1] : null;
        }

        private void ApplySearchMatch(CoalescedSearchMatch match)
        {
            _isApplyingSearchMatch = true;
            try
            {
                _currentSearchMatch = match;
                TextEditor.Focus();
                TextEditor.Select(match.AnchorOffset, match.AnchorLength);
                var location = TextEditor.Document.GetLocation(match.AnchorOffset);
                TextEditor.ScrollToLine(location.Line);
            }
            finally
            {
                _isApplyingSearchMatch = false;
            }
        }

        private int GetForwardSearchStart()
        {
            return TextEditor.SelectionLength > 0
                ? TextEditor.SelectionStart + TextEditor.SelectionLength
                : TextEditor.CaretOffset;
        }

        private int GetBackwardSearchStart()
        {
            return TextEditor.SelectionLength > 0
                ? TextEditor.SelectionStart
                : TextEditor.CaretOffset;
        }

        private bool TryGetSelectedMatch(Regex regex, out Match selectedMatch)
        {
            selectedMatch = null;
            if (TextEditor.SelectionLength == 0)
                return false;

            var match = regex.Match(TextEditor.Document.Text, TextEditor.SelectionStart);
            if (!match.Success || match.Length == 0)
                return false;

            if (match.Index != TextEditor.SelectionStart || match.Length != TextEditor.SelectionLength)
                return false;

            selectedMatch = match;
            return true;
        }

        private bool TryGetReplacementText(Match match, out string replacementText)
        {
            replacementText = ReplaceText ?? string.Empty;
            if (!FindUseRegex)
                return true;

            try
            {
                replacementText = match.Result(replacementText);
                return true;
            }
            catch (ArgumentException ex)
            {
                StatusText = $"Invalid replacement pattern: {ex.Message}";
                SearchStatusText = StatusText;
                return false;
            }
        }

        #endregion

        #region TLK Reference Resolution

        private void InvalidateAnnotationCache()
        {
            _cachedAnnotationsDocument = null;
            _cachedAnnotationsVersion = null;
            _cachedAnnotations = null;
        }

        private void UpdateTlkInlineAnnotations()
        {
            var document = TextEditor?.Document;
            var game = GetSelectedFileGame();
            if (!ShowTlkBoxes || document == null || document.TextLength == 0 || game == MEGame.Unknown)
            {
                bool hadAny = _tlkInlineAnnotationGenerator.HasAnnotations;
                _tlkInlineAnnotationGenerator.SetAnnotations([]);
                if (hadAny)
                    TextEditor?.TextArea.TextView.Redraw();
                return;
            }

            var text = document.Text;
            var annotations = GetResolvedTlkAnnotations(text)
                .Select(annotation => new TlkInlineAnnotation(
                    annotation.AnchorOffset + annotation.AnchorLength,
                    annotation.AnchorOffset,
                    annotation.AnchorLength,
                    annotation.Text,
                    annotation.IsTlkReference))
                .ToList();

            _tlkInlineAnnotationGenerator.SetAnnotations(annotations);
            TextEditor.TextArea.TextView.Redraw();
        }

        private List<ResolvedTlkAnnotation> GetResolvedTlkAnnotations(string text)
        {
            var game = GetSelectedFileGame();
            if (!ShowTlkBoxes || string.IsNullOrWhiteSpace(text) || game == MEGame.Unknown)
                return [];

            var currentDoc = TextEditor?.Document;
            var currentVersion = currentDoc?.Version;
            if (_cachedAnnotations != null &&
                ReferenceEquals(_cachedAnnotationsDocument, currentDoc) &&
                _cachedAnnotationsVersion != null &&
                currentVersion != null &&
                _cachedAnnotationsVersion.CompareAge(currentVersion) == 0 &&
                _cachedAnnotationsGame == game &&
                _cachedAnnotationsShowTlkBoxes == ShowTlkBoxes)
            {
                return _cachedAnnotations;
            }

            bool isGame3 = SelectedFile?.IsGame3 == true;
            var annotations = new Dictionary<int, ResolvedTlkAnnotation>();

            foreach (var plotAnnotation in GetResolvedPlotAnnotations(text, game, isGame3))
            {
                annotations[plotAnnotation.AnchorOffset] = plotAnnotation;
            }

            var tlkLookupCache = new Dictionary<int, string>();
            foreach (Match match in TlkReferenceRegex.Matches(text))
            {
                if (annotations.ContainsKey(match.Index) || !int.TryParse(match.Value, out int tlkId))
                    continue;

                if (!tlkLookupCache.TryGetValue(tlkId, out string resolved))
                {
                    var friendly = TLKManagerWPF.GlobalFindStrRefbyID(tlkId, game);
                    resolved = string.IsNullOrWhiteSpace(friendly) || friendly == "No Data" || friendly == "UDK String Refs Not Supported"
                        ? null
                        : StripWrappingQuotes(friendly);
                    tlkLookupCache[tlkId] = resolved;
                }

                if (resolved != null)
                {
                    annotations[match.Index] = new ResolvedTlkAnnotation(match.Index, match.Length, resolved, true);
                }
            }

            var result = annotations.Values.OrderBy(annotation => annotation.AnchorOffset).ToList();

            if (currentDoc != null && currentVersion != null)
            {
                _cachedAnnotationsDocument = currentDoc;
                _cachedAnnotationsVersion = currentVersion;
                _cachedAnnotationsGame = game;
                _cachedAnnotationsShowTlkBoxes = ShowTlkBoxes;
                _cachedAnnotations = result;
            }

            return result;
        }

        private void SelectTlkStringRef(int anchorOffset, int anchorLength)
        {
            var game = GetSelectedFileGame();
            var document = TextEditor?.Document;
            if (game == MEGame.Unknown || document == null || anchorOffset < 0 || anchorLength <= 0 || anchorOffset + anchorLength > document.TextLength)
                return;

            // Verify the target span still contains digits before replacing.
            string currentToken = document.GetText(anchorOffset, anchorLength);
            if (!int.TryParse(currentToken, out _))
                return;

            int? selectedStringRef = TlkStringRefSelector.SelectStringRef(this, game);
            if (selectedStringRef is not int stringRef)
                return;

            if (anchorOffset + anchorLength <= document.TextLength &&
                string.Equals(document.GetText(anchorOffset, anchorLength), currentToken, StringComparison.Ordinal))
            {
                document.Replace(anchorOffset, anchorLength, stringRef.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static List<ResolvedTlkAnnotation> GetResolvedPlotAnnotations(string text, MEGame game, bool isXml)
        {
            var annotations = new Dictionary<int, ResolvedTlkAnnotation>();
            var plotLookupCache = new Dictionary<(PlotElementType Type, int Id), string>();

            if (isXml)
            {
                foreach (Match match in PlotXmlPropertyRegex.Matches(text))
                {
                    if (TryCreatePlotAnnotation(match.Groups["key"].Value, match.Groups["id"].Value, match.Groups["id"].Index, match.Groups["id"].Length, game, plotLookupCache, out var annotation))
                    {
                        annotations[annotation.AnchorOffset] = annotation;
                    }
                }
            }

            foreach (Match match in PlotAssignmentRegex.Matches(text))
            {
                int idIndex = match.Groups["id"].Index;
                if (annotations.ContainsKey(idIndex))
                    continue;

                if (TryCreatePlotAnnotation(match.Groups["key"].Value, match.Groups["id"].Value, idIndex, match.Groups["id"].Length, game, plotLookupCache, out var annotation))
                {
                    annotations[annotation.AnchorOffset] = annotation;
                }
            }

            return annotations.Values.OrderBy(annotation => annotation.AnchorOffset).ToList();
        }

        private static bool TryCreatePlotAnnotation(string key, string idText, int anchorOffset, int anchorLength, MEGame game, Dictionary<(PlotElementType Type, int Id), string> cache, out ResolvedTlkAnnotation annotation)
        {
            annotation = default;

            var plotTypes = GetPlotElementTypesForKey(key);
            if (plotTypes.Length == 0 || !int.TryParse(idText, out int plotId))
                return false;

            foreach (var plotType in plotTypes)
            {
                var cacheKey = (plotType, plotId);
                if (!cache.TryGetValue(cacheKey, out string plotPath))
                {
                    plotPath = PlotDatabases.FindPlotPathFromID(plotId, plotType, game);
                    cache[cacheKey] = plotPath;
                }

                if (string.IsNullOrWhiteSpace(plotPath))
                    continue;

                annotation = new ResolvedTlkAnnotation(anchorOffset, anchorLength, plotPath);
                return true;
            }

            return false;
        }

        internal static PlotElementType[] GetPlotElementTypesForKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return [];

            return PlotKeyTypesCache.GetOrAdd(key, static rawKey =>
            {
                Span<char> buffer = rawKey.Length <= 128 ? stackalloc char[rawKey.Length] : new char[rawKey.Length];
                int count = 0;
                for (int i = 0; i < rawKey.Length; i++)
                {
                    char ch = rawKey[i];
                    if (char.IsLetter(ch))
                        buffer[count++] = char.ToLowerInvariant(ch);
                }

                if (count == 0)
                    return [];

                var normalizedKey = new string(buffer[..count]);
                var plotTypes = new List<PlotElementType>();

                void AddPlotType(PlotElementType plotType)
                {
                    if (!plotTypes.Contains(plotType))
                        plotTypes.Add(plotType);
                }

                if (normalizedKey.Contains("conditional", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.Conditional);

                if (normalizedKey.Contains("consequence", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.Consequence);

                if (normalizedKey.Contains("transition", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.Transition);

                if (normalizedKey.Contains("substate", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.SubState);

                if (normalizedKey.Contains("integer", StringComparison.Ordinal) || normalizedKey.EndsWith("int", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.Integer);

                if (normalizedKey.EndsWith("plot", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.Integer);

                if (normalizedKey.Contains("float", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.Float);

                if (normalizedKey.Contains("state", StringComparison.Ordinal) || normalizedKey.Contains("flag", StringComparison.Ordinal) || normalizedKey.Contains("bool", StringComparison.Ordinal))
                    AddPlotType(PlotElementType.State);

                return plotTypes.Count == 0 ? [] : plotTypes.ToArray();
            });
        }

        private static string StripWrappingQuotes(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length < 2)
                return text ?? string.Empty;

            return (text[0], text[^1]) switch
            {
                ('"', '"') => text[1..^1],
                ('\'', '\'') => text[1..^1],
                ('“', '”') => text[1..^1],
                ('‘', '’') => text[1..^1],
                _ => text
            };
        }

        private void AddRecentFile(string path)
        {
            MEGame game = GetFileGame(path);
            // The recents file uses a three-character game prefix; unknown files use NUL.
            RecentsController.AddRecent(path, false, game == MEGame.Unknown ? null : game);
        }

        private MEGame GetSelectedFileGame() => GetFileGame(SelectedFile?.FilePath);

        private static MEGame GetFileGame(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return MEGame.Unknown;

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                if (IsUnderDirectory(fullPath, ME1Directory.BioGamePath)) return MEGame.ME1;
                if (IsUnderDirectory(fullPath, ME2Directory.BioGamePath)) return MEGame.ME2;
                if (IsUnderDirectory(fullPath, ME3Directory.BioGamePath)) return MEGame.ME3;
                if (IsUnderDirectory(fullPath, LE1Directory.BioGamePath)) return MEGame.LE1;
                if (IsUnderDirectory(fullPath, LE2Directory.BioGamePath)) return MEGame.LE2;
                if (IsUnderDirectory(fullPath, LE3Directory.BioGamePath)) return MEGame.LE3;
            }
            catch
            {
                // Ignore malformed paths.
            }

            return MEGame.Unknown;
        }

        private static bool IsUnderDirectory(string path, string directory)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory))
                return false;

            try
            {
                string normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string normalizedDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return normalizedPath.StartsWith(normalizedDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(normalizedPath, normalizedDirectory, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Drag and Drop

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            bool hasBinFile = files is { Length: > 0 } && files.Any(IsDroppableBinFile);
            e.Effects = hasBinFile ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files is not { Length: > 0 })
                return;

            foreach (var file in files)
            {
                if (IsDroppableBinFile(file))
                {
                    LoadCoalescedFile(file);
                }
            }

            e.Handled = true;
        }

        private static bool IsDroppableBinFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                return Path.GetExtension(path).Equals(".bin", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Session Persistence

        private void Root_Closing(object sender, CancelEventArgs e)
        {
            if (SelectedFile != null)
            {
                CaptureCurrentEditorViewState();
                SelectedFile.SyncDirtyDocuments();
            }

            foreach (var file in OpenFiles.Where(f => f.HasUnsavedChanges).ToList())
            {
                SelectedFile = file;
                var result = MessageBox.Show(this,
                    $"'{file.DisplayName}' has unsaved changes. Save before closing?",
                    "Unsaved Changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);

                if (result == MessageBoxResult.Cancel)
                {
                    e.Cancel = true;
                    return;
                }

                if (result == MessageBoxResult.Yes && !SaveCoalescedFile(file, file.FilePath))
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        private void Root_Closed(object sender, EventArgs e)
        {
            _isWindowClosed = true;
            _editDebounceTimer.Stop();
            _editDebounceTimer.Tick -= EditDebounceTimer_Tick;
            Loaded -= CoalescedEditorWindow_Loaded;
            ScottinaPreset.Applied -= OnScottinaPresetApplied;
            ThemeManager.ThemeChanged -= OnThemeChanged;

            if (TextEditor != null)
            {
                TextEditor.PreviewMouseRightButtonDown -= TextEditor_PreviewMouseRightButtonDown;
                TextEditor.TextChanged -= TextEditor_TextChanged;
                TextEditor.TextArea.Caret.PositionChanged -= TextArea_Caret_PositionChanged;
                TextEditor.TextArea.SelectionChanged -= TextArea_SelectionChanged;
            }

            AttachDocumentChangedHandler(null);
            SaveOpenFilesList();

            _xmlTagMatchRenderer.Detach();
            _selectionMatchRenderer.Detach();
            _tlkInlineAnnotationGenerator.SetAnnotations([]);
            foreach (var openFile in OpenFiles)
            {
                openFile.ClearDocuments();
            }

            RecentsController.Dispose();
        }

        public void PropogateRecentsChange(string propogationToolSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            if (propogationToolSource == Toolname) RecentsController.PropogateRecentsChange(false, newRecents);
        }

        private void OnThemeChanged(object sender, bool isDark)
        {
            if (_isWindowClosed)
                return;

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnThemeChanged(sender, isDark));
                return;
            }

            if (TextEditor != null && SelectedFile != null)
            {
                TextEditor.SyntaxHighlighting = SelectedFile.IsGame3
                    ? GetXmlHighlighting()
                    : GetIniHighlighting();
            }

            TextEditor?.TextArea.TextView.Redraw();
        }

        private void OnScottinaPresetApplied(object sender, EventArgs e)
        {
            if (_isWindowClosed)
                return;

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => OnScottinaPresetApplied(sender, e));
                return;
            }

            if (_isWindowClosed || !File.Exists(StateFilePath))
                return;

            try
            {
                using var state = JsonDocument.Parse(File.ReadAllText(StateFilePath));
                if (state.RootElement.TryGetProperty(nameof(ShowTlkBoxes), out var showTlkBoxes)
                    && showTlkBoxes.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    ShowTlkBoxes = showTlkBoxes.GetBoolean();
                }
            }
            catch
            {
                // Ignore corrupt or transiently unavailable state files.
            }
        }

        private void SaveOpenFilesList()
        {
            if (_pendingSessionRestore || _isRestoringState)
            {
                return;
            }

            try
            {
                CaptureCurrentEditorViewState();
                var state = new CoalescedEditorState
                {
                    OpenFiles = OpenFiles.Select(f => new CoalescedEditorFileState
                    {
                        FilePath = f.FilePath,
                        SelectedInnerFileName = f.SelectedFileName,
                        DocumentViews = f.DocumentViewStates.Values
                            .Select(view => new CoalescedEditorDocumentViewState
                            {
                                FileName = view.FileName,
                                CaretOffset = view.CaretOffset,
                                VerticalOffset = view.VerticalOffset,
                                HorizontalOffset = view.HorizontalOffset
                            })
                            .ToList()
                    }).ToList(),
                    SelectedOpenFilePath = SelectedFile?.FilePath,
                    ShowTlkBoxes = ShowTlkBoxes
                };

                var json = JsonSerializer.Serialize(state);
                string dir = Path.GetDirectoryName(StateFilePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(StateFilePath, json);
            }
            catch
            {
                // Silently fail - not critical
            }
        }

        private void RestoreOpenFiles()
        {
            try
            {
                if (!File.Exists(StateFilePath)) return;

                _isRestoringState = true;
                var json = File.ReadAllText(StateFilePath);
                var state = JsonSerializer.Deserialize<CoalescedEditorState>(json);
                if (state?.OpenFiles != null)
                {
                    ShowTlkBoxes = state.ShowTlkBoxes;
                    foreach (var fileState in state.OpenFiles)
                    {
                        if (string.IsNullOrWhiteSpace(fileState?.FilePath) || !File.Exists(fileState.FilePath))
                            continue;

                        var openFile = LoadCoalescedFileInternal(fileState.FilePath, selectAfterLoad: false, showErrors: false);
                        if (openFile == null)
                            continue;

                        foreach (var viewState in fileState.DocumentViews ?? [])
                        {
                            if (string.IsNullOrWhiteSpace(viewState?.FileName))
                                continue;

                            openFile.DocumentViewStates[viewState.FileName] = viewState;
                        }

                        if (!string.IsNullOrWhiteSpace(fileState.SelectedInnerFileName))
                        {
                            var matchingInner = openFile.FileNames.FirstOrDefault(n =>
                                n.Equals(fileState.SelectedInnerFileName, StringComparison.OrdinalIgnoreCase));
                            if (matchingInner != null)
                            {
                                openFile.SelectedFileName = matchingInner;
                            }
                        }
                    }

                    OpenCoalescedFile targetTab = null;
                    if (!string.IsNullOrWhiteSpace(state.SelectedOpenFilePath))
                    {
                        targetTab = OpenFiles.FirstOrDefault(f =>
                            f.FilePath.Equals(state.SelectedOpenFilePath, StringComparison.OrdinalIgnoreCase));
                    }

                    targetTab ??= OpenFiles.LastOrDefault();
                    if (targetTab != null)
                    {
                        if (ReferenceEquals(_selectedFile, targetTab))
                            OnSelectedFileChanged();
                        else
                            SelectedFile = targetTab;
                    }

                    UpdateWelcomeVisibility();
                    return;
                }

                var paths = JsonSerializer.Deserialize<List<string>>(json);
                if (paths == null) return;

                foreach (var path in paths)
                {
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        LoadCoalescedFileInternal(path, selectAfterLoad: false, showErrors: false);
                    }
                }

                if (OpenFiles.Count > 0)
                {
                    SelectedFile = OpenFiles[^1];
                }
                UpdateWelcomeVisibility();
            }
            catch
            {
                // Silently fail - not critical
            }
            finally
            {
                _isRestoringState = false;
            }
        }

        private void CaptureCurrentEditorViewState()
        {
            if (SelectedFile?.SelectedFileName == null || TextEditor?.Document == null)
                return;

            SelectedFile.DocumentViewStates[SelectedFile.SelectedFileName] = new CoalescedEditorDocumentViewState
            {
                FileName = SelectedFile.SelectedFileName,
                CaretOffset = TextEditor.CaretOffset,
                VerticalOffset = TextEditor.VerticalOffset,
                HorizontalOffset = TextEditor.HorizontalOffset
            };
        }

        private void RestoreCurrentEditorViewState()
        {
            int restoreVersion = ++_viewStateRestoreVersion;
            if (SelectedFile?.SelectedFileName == null || TextEditor?.Document == null)
                return;

            if (!SelectedFile.DocumentViewStates.TryGetValue(SelectedFile.SelectedFileName, out var state))
            {
                TextEditor.Select(0, 0);
                TextEditor.CaretOffset = 0;
                TextEditor.ScrollToHome();
                return;
            }

            int caretOffset = Math.Clamp(state.CaretOffset, 0, TextEditor.Document.TextLength);
            TextEditor.Select(0, 0);
            TextEditor.CaretOffset = caretOffset;

            double targetVertical = Math.Max(0, state.VerticalOffset);
            double targetHorizontal = Math.Max(0, state.HorizontalOffset);
            Dispatcher.InvokeAsync(() =>
            {
                if (_isWindowClosed || _viewStateRestoreVersion != restoreVersion || TextEditor == null)
                    return;

                TextEditor.ScrollToVerticalOffset(targetVertical);
                TextEditor.ScrollToHorizontalOffset(targetHorizontal);
            }, DispatcherPriority.Loaded);
        }

        #endregion

        #region Game3 Manifest Support

        private static string GetGame3ManifestFileName(string filePath)
        {
            var baseName = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = DefaultGame3ManifestBaseName;

            return $"{baseName}.xml";
        }

        private static string GetUniqueGame3ManifestFileName(string filePath, IDictionary<string, string> existingFiles)
        {
            string candidate = GetGame3ManifestFileName(filePath);
            if (existingFiles == null || !existingFiles.ContainsKey(candidate))
                return candidate;

            string baseName = Path.GetFileNameWithoutExtension(candidate);
            string manifestCandidate = $"{baseName}_Manifest.xml";
            int suffix = 1;
            while (existingFiles.ContainsKey(manifestCandidate))
            {
                manifestCandidate = $"{baseName}_Manifest_{suffix++}.xml";
            }

            return manifestCandidate;
        }

        private static bool TryGetGame3ManifestFileName(OpenCoalescedFile coalFile, out string manifestName)
        {
            if (!string.IsNullOrWhiteSpace(coalFile.ManifestFileName) &&
                coalFile.FileContents.ContainsKey(coalFile.ManifestFileName))
            {
                manifestName = coalFile.ManifestFileName;
                return true;
            }

            foreach (var fileName in coalFile.FileNames)
            {
                if (!coalFile.FileContents.TryGetValue(fileName, out var content) || string.IsNullOrWhiteSpace(content))
                    continue;

                if (IsXmlRootElement(content, "CoalesceFile"))
                {
                    manifestName = fileName;
                    return true;
                }
            }

            manifestName = null;
            return false;
        }

        private static bool IsXmlRootElement(string xmlContent, string expectedLocalName)
        {
            try
            {
                using var sr = new StringReader(xmlContent);
                using var reader = XmlReader.Create(sr, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element)
                        return string.Equals(reader.LocalName, expectedLocalName, StringComparison.Ordinal);
                }
            }
            catch
            {
            }

            return false;
        }

        internal static string ResolveSafeSubPath(string baseDirectory, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new InvalidOperationException("Inner file name cannot be empty.");

            if (Path.IsPathRooted(relativePath))
                throw new InvalidOperationException($"Inner file name '{relativePath}' cannot be an absolute path.");

            string fullBase = Path.GetFullPath(baseDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(Path.Combine(fullBase, relativePath));
            if (!fullTarget.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Inner file name '{relativePath}' escapes the target directory.");

            return fullTarget;
        }

        private static void WriteFileWithinDirectory(string baseDirectory, string relativePath, string content)
        {
            string targetPath = ResolveSafeSubPath(baseDirectory, relativePath);
            string targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(targetDir))
                Directory.CreateDirectory(targetDir);
            File.WriteAllText(targetPath, content);
        }

        private static string BuildGame3ManifestXml(string filePath, IEnumerable<string> assetFileNames)
        {
            var manifestName = Path.GetFileName(filePath) ?? "Coalesced.bin";
            var manifestId = Path.GetFileNameWithoutExtension(filePath);
            if (string.IsNullOrWhiteSpace(manifestId))
                manifestId = DefaultGame3ManifestBaseName;

            var root = new XElement("CoalesceFile");
            root.SetAttributeValue("id", manifestId);
            root.SetAttributeValue("name", manifestName);

            var assetsElement = new XElement("Assets");
            foreach (var assetFileName in assetFileNames.OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                assetsElement.Add(new XElement("Asset", new XAttribute("source", assetFileName)));
            }

            root.Add(assetsElement);
            var document = new XDocument(root);
            using var writer = new Utf8StringWriter();
            document.Save(writer, SaveOptions.None);
            return writer.ToString();
        }

        private static MemoryStream CompileGame3CoalescedFromMemory(OpenCoalescedFile coalFile, string destinationPath)
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "LegendaryExplorer", "CoalescedEditor", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);

            try
            {
                if (!TryGetGame3ManifestFileName(coalFile, out var manifestName))
                {
                    manifestName = GetUniqueGame3ManifestFileName(destinationPath, coalFile.FileContents);
                }

                var assetFileNames = coalFile.FileContents.Keys.Where(name => !name.Equals(manifestName, StringComparison.OrdinalIgnoreCase)).ToList();

                foreach (var kvp in coalFile.FileContents)
                {
                    WriteFileWithinDirectory(tempDirectory, kvp.Key, kvp.Value);
                }

                var manifestPath = ResolveSafeSubPath(tempDirectory, manifestName);
                if (!File.Exists(manifestPath))
                {
                    WriteFileWithinDirectory(tempDirectory, manifestName, BuildGame3ManifestXml(destinationPath, assetFileNames));
                }

                var output = new MemoryStream();
                CoalescedConverter.ConvertToBin(manifestPath, destinationPath, outStream: output);
                output.Position = 0;
                return output;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDirectory))
                        Directory.Delete(tempDirectory, true);
                }
                catch
                {
                }
            }
        }

        #endregion

        #region INI <-> Display String Conversion (LE1/LE2)

        /// <summary>
        /// Converts a DuplicatingIni to an editable display string using the ||= multiline format.
        /// </summary>
        internal static string IniToDisplayString(DuplicatingIni ini)
        {
            var sb = new StringBuilder();
            bool isFirst = true;

            foreach (var section in ini.Sections)
            {
                if (!isFirst)
                    sb.AppendLine();
                isFirst = false;

                sb.AppendLine($"[{section.Header}]");

                foreach (var entry in section.Entries)
                {
                    if (!entry.HasValue)
                    {
                        sb.AppendLine(entry.RawText);
                        continue;
                    }

                    var lines = SplitMultilineValue(entry.Value);
                    if (lines == null || lines.Count <= 1)
                    {
                        sb.AppendLine($"{entry.Key}={entry.Value}");
                    }
                    else
                    {
                        foreach (var line in lines)
                        {
                            sb.AppendLine($"{entry.Key}||={line}");
                        }
                    }
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Parses a display string back into a DuplicatingIni, handling ||= multiline format.
        /// </summary>
        internal static DuplicatingIni DisplayStringToIni(string text, string fileName = null)
        {
            var ini = new DuplicatingIni();
            if (string.IsNullOrEmpty(text)) return ini;

            string filePrefix = string.IsNullOrWhiteSpace(fileName) ? string.Empty : $"{fileName}: ";
            DuplicatingIni.Section currentSection = null;
            bool previousWasMultiline = false;

            using var reader = new StringReader(text);
            string line;
            int lineNumber = 0;
            while ((line = reader.ReadLine()) != null)
            {
                lineNumber++;
                if (string.IsNullOrWhiteSpace(line)) continue;

                string trimmedEnd = line.TrimEnd();

                // Section header
                if (trimmedEnd.StartsWith('[') && trimmedEnd.EndsWith(']'))
                {
                    string header = trimmedEnd.Substring(1, trimmedEnd.Length - 2);
                    if (string.IsNullOrWhiteSpace(header))
                        throw new FormatException($"{filePrefix}Line {lineNumber}: Section header cannot be empty.");

                    if (currentSection != null)
                        ini.Sections.Add(currentSection);
                    currentSection = new DuplicatingIni.Section { Header = header };
                    previousWasMultiline = false;
                    continue;
                }

                if (currentSection == null)
                    throw new FormatException($"{filePrefix}Line {lineNumber}: Entry found before any [Section] header.");

                // Key=Value pair
                int eqIdx = line.IndexOf('=');
                if (eqIdx <= 0)
                    throw new FormatException($"{filePrefix}Line {lineNumber}: Expected 'Key=Value' entry in section '[{currentSection.Header}]'.");

                var rawKey = line.Substring(0, eqIdx);
                var value = line.Substring(eqIdx + 1);

                if (rawKey.EndsWith("||", StringComparison.Ordinal))
                {
                    var strippedKey = rawKey.Substring(0, rawKey.Length - 2);
                    if (string.IsNullOrWhiteSpace(strippedKey))
                        throw new FormatException($"{filePrefix}Line {lineNumber}: Multiline key cannot be empty.");

                    if (previousWasMultiline && currentSection.Entries.Count > 0 && currentSection.Entries[^1].Key == strippedKey)
                    {
                        var last = currentSection.Entries[^1];
                        currentSection.Entries[^1] = new DuplicatingIni.IniEntry(last.Key, last.Value + "\r\n" + value);
                    }
                    else
                    {
                        currentSection.Entries.Add(new DuplicatingIni.IniEntry(strippedKey, value));
                    }

                    previousWasMultiline = true;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(rawKey))
                        throw new FormatException($"{filePrefix}Line {lineNumber}: Key cannot be empty.");

                    currentSection.Entries.Add(new DuplicatingIni.IniEntry(rawKey, value));
                    previousWasMultiline = false;
                }
            }

            if (currentSection != null)
                ini.Sections.Add(currentSection);

            return ini;
        }

        private static List<string> SplitMultilineValue(string val)
        {
            if (string.IsNullOrEmpty(val))
                return null;

            if (!val.Contains('\r') && !val.Contains('\n'))
                return null;

            return val.Split(["\r\n", "\r", "\n"], StringSplitOptions.None).ToList();
        }

        #endregion

        #region Syntax Highlighting

        private static IHighlightingDefinition _iniHighlightingDark;
        private static IHighlightingDefinition _iniHighlightingLight;
        private static IHighlightingDefinition _xmlHighlightingDark;
        private static IHighlightingDefinition _xmlHighlightingLight;

        private static IHighlightingDefinition GetXmlHighlighting()
        {
            bool isDark = ThemeManager.IsDarkTheme;
            if (isDark && _xmlHighlightingDark != null) return _xmlHighlightingDark;
            if (!isDark && _xmlHighlightingLight != null) return _xmlHighlightingLight;

            string xmlTag = isDark ? "#C586C0" : "#800080";
            string xmlElementName = isDark ? "#4FC1FF" : "#800000";
            string xmlAttributeName = isDark ? "#9CDCFE" : "#C00000";
            string xmlAttributeValue = isDark ? "#CE9178" : "#0000FF";
            string xmlComment = isDark ? "#6A9955" : "#008000";
            string xmlCData = isDark ? "#DCDCAA" : "#795E26";
            string xmlText = isDark ? "#D4D4D4" : "#1E1E1E";

            var xshd = $@"<?xml version=""1.0""?>
<SyntaxDefinition name=""CoalescedXml"" xmlns=""http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008"">
    <Color name=""XmlTag"" foreground=""{xmlTag}"" />
    <Color name=""XmlElementName"" foreground=""{xmlElementName}"" fontWeight=""bold"" />
    <Color name=""XmlAttributeName"" foreground=""{xmlAttributeName}"" />
    <Color name=""XmlAttributeValue"" foreground=""{xmlAttributeValue}"" />
    <Color name=""XmlComment"" foreground=""{xmlComment}"" />
    <Color name=""XmlCData"" foreground=""{xmlCData}"" />
    <Color name=""XmlText"" foreground=""{xmlText}"" />
    <RuleSet>
        <Span color=""XmlComment"">
            <Begin>&lt;!--</Begin>
            <End>--&gt;</End>
        </Span>
        <Span color=""XmlCData"">
            <Begin>&lt;!\[CDATA\[</Begin>
            <End>\]\]&gt;</End>
        </Span>
        <Span color=""XmlTag"">
            <Begin>&lt;\?</Begin>
            <End>\?&gt;</End>
            <RuleSet>
                <Rule color=""XmlTag"">[&lt;&gt;\?/=]</Rule>
                <Rule color=""XmlAttributeName"">[A-Za-z_:@][A-Za-z0-9_:\-\.]*</Rule>
                <Span color=""XmlAttributeValue"">
                    <Begin>""</Begin>
                    <End>""</End>
                </Span>
                <Span color=""XmlAttributeValue"">
                    <Begin>'</Begin>
                    <End>'</End>
                </Span>
            </RuleSet>
        </Span>
        <Span color=""XmlTag"">
            <Begin>&lt;</Begin>
            <End>&gt;</End>
            <RuleSet>
                <Rule color=""XmlElementName"">(?&lt;=&lt;/?)[A-Za-z_][A-Za-z0-9_:\-\.]*</Rule>
                <Rule color=""XmlTag"">[&lt;&gt;/=]</Rule>
                <Rule color=""XmlAttributeName"">[A-Za-z_:@][A-Za-z0-9_:\-\.]*</Rule>
                <Span color=""XmlAttributeValue"">
                    <Begin>""</Begin>
                    <End>""</End>
                </Span>
                <Span color=""XmlAttributeValue"">
                    <Begin>'</Begin>
                    <End>'</End>
                </Span>
            </RuleSet>
        </Span>
        <Rule color=""XmlText"">[^&lt;]+</Rule>
    </RuleSet>
</SyntaxDefinition>";

            using var reader = XmlReader.Create(new StringReader(xshd));
            var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            if (isDark) _xmlHighlightingDark = definition;
            else _xmlHighlightingLight = definition;
            return definition;
        }

        private static IHighlightingDefinition GetIniHighlighting()
        {
            bool isDark = ThemeManager.IsDarkTheme;
            if (isDark && _iniHighlightingDark != null) return _iniHighlightingDark;
            if (!isDark && _iniHighlightingLight != null) return _iniHighlightingLight;

            string section = isDark ? "#4EC9B0" : "#008080";
            string comment = isDark ? "#6A9955" : "#008000";
            string multilineMarker = isDark ? "#CE9178" : "#C85A00";

            var xshd = $@"<?xml version=""1.0""?>
<SyntaxDefinition name=""CoalescedIni"" xmlns=""http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008"">
    <Color name=""Section"" foreground=""{section}"" fontWeight=""bold"" />
    <Color name=""Comment"" foreground=""{comment}"" fontStyle=""italic"" />
    <Color name=""MultilineMarker"" foreground=""{multilineMarker}"" fontWeight=""bold"" />
    <RuleSet>
        <Span color=""Comment""><Begin>^\s*;</Begin></Span>
        <Span color=""Section""><Begin>^\s*\[</Begin><End>\]</End></Span>
        <Rule color=""MultilineMarker"">\|\|=</Rule>
    </RuleSet>
</SyntaxDefinition>";

            using var reader = XmlReader.Create(new StringReader(xshd));
            var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            if (isDark) _iniHighlightingDark = definition;
            else _iniHighlightingLight = definition;
            return definition;
        }

        #endregion

        /// <summary>
        /// Returns true if the given file path looks like a coalesced .bin file based on its name.
        /// Matches: Coalesced.bin, Coalesced_*.bin (LE1/LE2), Default_DLC_*.bin
        /// </summary>
        public static bool IsCoalescedBinFileName(string filePath)
        {
            var fileName = Path.GetFileName(filePath);
            if (string.IsNullOrEmpty(fileName) || !fileName.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                return false;
            if (fileName.Equals("Coalesced.bin", StringComparison.OrdinalIgnoreCase))
                return true;
            if (fileName.StartsWith("Coalesced_", StringComparison.OrdinalIgnoreCase))
                return true;
            if (fileName.StartsWith("Default_DLC_", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private sealed class Utf8StringWriter : StringWriter
        {
            public override Encoding Encoding => Encoding.UTF8;
        }
    }

    /// <summary>
    /// Represents an open coalesced file in the editor.
    /// </summary>
    public class OpenCoalescedFile : INotifyPropertyChanged
    {
        private bool _isLoadingContent;
        private readonly Dictionary<string, TextDocument> _documents = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirtyDocuments = new(StringComparer.OrdinalIgnoreCase);

        private string _filePath;
        public string FilePath
        {
            get => _filePath;
            set { _filePath = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayName)); OnPropertyChanged(nameof(TabHeader)); }
        }

        public string DisplayName => Path.GetFileName(FilePath);

        private DateTime? _lastSaved;
        public DateTime? LastSaved
        {
            get => _lastSaved;
            set
            {
                if (_lastSaved != value)
                {
                    _lastSaved = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(LastSavedDisplay));
                }
            }
        }

        public string LastSavedDisplay => LastSaved.HasValue
            ? $"Last saved: {LastSaved.Value:G}"
            : string.Empty;

        public bool IsGame3 { get; set; }

        internal string ManifestFileName { get; set; }

        public Dictionary<string, string> FileContents { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CoalescedEditorDocumentViewState> DocumentViewStates { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ObservableCollection<string> FileNames { get; } = new();

        private string _selectedFileName;
        public string SelectedFileName
        {
            get => _selectedFileName;
            set
            {
                _isLoadingContent = true;
                _selectedFileName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(CurrentContent));
                _isLoadingContent = false;
            }
        }

        public string CurrentContent
        {
            get
            {
                if (SelectedFileName == null)
                    return "";
                if (_dirtyDocuments.Contains(SelectedFileName) && _documents.TryGetValue(SelectedFileName, out var doc))
                    return doc.Text;
                return FileContents.TryGetValue(SelectedFileName, out var c) ? c : "";
            }
            set
            {
                if (SelectedFileName != null && FileContents.ContainsKey(SelectedFileName))
                {
                    FileContents[SelectedFileName] = value;
                    if (_documents.TryGetValue(SelectedFileName, out var doc))
                    {
                        doc.Text = value ?? "";
                        doc.UndoStack.ClearAll();
                    }
                    _dirtyDocuments.Remove(SelectedFileName);
                    if (!_isLoadingContent && !HasUnsavedChanges)
                        HasUnsavedChanges = true;
                }
            }
        }

        internal TextDocument GetOrCreateDocument(string fileName)
        {
            if (_documents.TryGetValue(fileName, out var existing))
            {
                if (!_dirtyDocuments.Contains(fileName) &&
                    FileContents.TryGetValue(fileName, out var externalContent) &&
                    (existing.TextLength != externalContent.Length || !string.Equals(existing.Text, externalContent, StringComparison.Ordinal)))
                {
                    existing = new TextDocument(externalContent);
                    _documents[fileName] = existing;
                }
                return existing;
            }

            string content = FileContents.TryGetValue(fileName, out var text) ? text : string.Empty;
            var doc = new TextDocument(content);
            _documents[fileName] = doc;
            return doc;
        }

        internal void MarkDocumentDirty(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return;

            _dirtyDocuments.Add(fileName);
            if (!HasUnsavedChanges)
                HasUnsavedChanges = true;
        }

        internal void SyncDirtyDocuments()
        {
            if (_dirtyDocuments.Count == 0)
                return;

            foreach (var fileName in _dirtyDocuments)
            {
                if (_documents.TryGetValue(fileName, out var doc))
                {
                    FileContents[fileName] = doc.Text;
                }
            }

            _dirtyDocuments.Clear();
        }

        internal void ClearDocuments()
        {
            SyncDirtyDocuments();
            _documents.Clear();
            _dirtyDocuments.Clear();
        }

        private bool _hasUnsavedChanges;
        public bool HasUnsavedChanges
        {
            get => _hasUnsavedChanges;
            set
            {
                if (_hasUnsavedChanges != value)
                {
                    _hasUnsavedChanges = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(TabHeader));
                }
            }
        }

        public string TabHeader => HasUnsavedChanges ? $"{DisplayName} *" : DisplayName;

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public class IndentedPathDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path))
                return string.Empty;

            var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1)
                return path;

            var sb = new StringBuilder();
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                    sb.AppendLine();

                sb.Append(' ', i * 2);
                sb.Append(parts[i]);
            }

            return sb.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    public class XmlTagMatchRenderer : IBackgroundRenderer
    {
        private readonly Brush _backgroundBrush = new SolidColorBrush(Color.FromArgb(70, 51, 153, 255));
        private readonly Pen _borderPen = new(new SolidColorBrush(Color.FromArgb(140, 110, 190, 255)), 1);
        private readonly TextSegmentCollection<TextSegment> _segments;
        private TextView _textView;

        public XmlTagMatchRenderer()
        {
            _backgroundBrush.Freeze();
            _borderPen.Freeze();
            _segments = new TextSegmentCollection<TextSegment>();
        }

        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            _textView = textView;
            if (_segments.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0 || textView.Document == null)
                return;

            int docLength = textView.Document.TextLength;
            int viewStart = textView.VisualLines[0].FirstDocumentLine.Offset;
            int viewEnd = textView.VisualLines[^1].LastDocumentLine.EndOffset;

            foreach (var segment in _segments.FindOverlappingSegments(viewStart, Math.Max(0, viewEnd - viewStart)))
            {
                if (segment.StartOffset < 0 || segment.EndOffset > docLength)
                    continue;

                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                {
                    drawingContext.DrawRectangle(_backgroundBrush, _borderPen, rect);
                }
            }
        }

        public void SetMatches(int firstOffset, int firstLength, int secondOffset, int secondLength)
        {
            _segments.Clear();
            if (firstOffset >= 0 && firstLength > 0)
                _segments.Add(new TextSegment { StartOffset = firstOffset, Length = firstLength });
            if (secondOffset >= 0 && secondLength > 0)
                _segments.Add(new TextSegment { StartOffset = secondOffset, Length = secondLength });
            _textView?.InvalidateLayer(Layer);
        }

        public void Clear()
        {
            if (_segments.Count == 0)
                return;

            _segments.Clear();
            _textView?.InvalidateLayer(Layer);
        }

        internal void Detach()
        {
            _segments.Clear();
            _textView = null;
        }
    }

    public class SelectionMatchRenderer : IBackgroundRenderer
    {
        private readonly Brush _backgroundBrush = new SolidColorBrush(Color.FromArgb(90, 214, 157, 0));
        private readonly Pen _borderPen = new(new SolidColorBrush(Color.FromArgb(180, 255, 204, 102)), 1);
        private readonly TextSegmentCollection<TextSegment> _segments;
        private TextView _textView;

        public SelectionMatchRenderer()
        {
            _backgroundBrush.Freeze();
            _borderPen.Freeze();
            _segments = new TextSegmentCollection<TextSegment>();
        }

        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            _textView = textView;
            if (_segments.Count == 0 || !textView.VisualLinesValid || textView.VisualLines.Count == 0 || textView.Document == null)
                return;

            int docLength = textView.Document.TextLength;
            int viewStart = textView.VisualLines[0].FirstDocumentLine.Offset;
            int viewEnd = textView.VisualLines[^1].LastDocumentLine.EndOffset;

            foreach (var segment in _segments.FindOverlappingSegments(viewStart, Math.Max(0, viewEnd - viewStart)))
            {
                if (segment.StartOffset < 0 || segment.EndOffset > docLength)
                    continue;

                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
                {
                    drawingContext.DrawRectangle(_backgroundBrush, _borderPen, rect);
                }
            }
        }

        public void SetMatches(IEnumerable<(int Offset, int Length)> matches)
        {
            _segments.Clear();

            foreach (var match in matches)
            {
                if (match.Offset < 0 || match.Length <= 0)
                    continue;

                _segments.Add(new TextSegment { StartOffset = match.Offset, Length = match.Length });
            }

            _textView?.InvalidateLayer(Layer);
        }

        public void Clear()
        {
            if (_segments.Count == 0)
                return;

            _segments.Clear();
            _textView?.InvalidateLayer(Layer);
        }

        internal void Detach()
        {
            _segments.Clear();
            _textView = null;
        }
    }

    internal readonly record struct TlkInlineAnnotation(int Offset, int AnchorOffset, int AnchorLength, string Text, bool HasTlkLookup);

    public class TlkInlineAnnotationGenerator : VisualLineElementGenerator
    {
        private const double CollapsedWidth = 364;
        private const double CollapsedHeight = 24;
        private const double ExpandedWidth = 364;
        private const double ExpandedHeight = 96;

        private static readonly SolidColorBrush DarkBoxBackground = CreateFrozenBrush(45, 45, 48);
        private static readonly SolidColorBrush DarkBoxBorder = CreateFrozenBrush(122, 122, 122);
        private static readonly SolidColorBrush DarkBoxForeground = CreateFrozenBrush(241, 241, 241);
        private static readonly SolidColorBrush LightBoxBackground = CreateFrozenBrush(243, 243, 243);
        private static readonly SolidColorBrush LightBoxBorder = CreateFrozenBrush(160, 160, 160);
        private static readonly SolidColorBrush LightBoxForeground = CreateFrozenBrush(30, 30, 30);

        private readonly Dictionary<int, TlkInlineAnnotation> _annotations = new();
        private readonly List<int> _offsets = new();
        private readonly Action<int, int> _selectTlkStringRef;

        public TlkInlineAnnotationGenerator(Action<int, int> selectTlkStringRef)
        {
            _selectTlkStringRef = selectTlkStringRef;
        }

        internal bool HasAnnotations => _offsets.Count > 0;

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static (Brush Background, Brush Border, Brush Foreground) GetThemeBrushes() =>
            ThemeManager.IsDarkTheme
                ? (DarkBoxBackground, DarkBoxBorder, DarkBoxForeground)
                : (LightBoxBackground, LightBoxBorder, LightBoxForeground);

        internal void SetAnnotations(IEnumerable<TlkInlineAnnotation> annotations)
        {
            _annotations.Clear();
            _offsets.Clear();

            foreach (var annotation in annotations)
            {
                if (annotation.Offset < 0 || string.IsNullOrWhiteSpace(annotation.Text))
                    continue;

                if (_annotations.TryAdd(annotation.Offset, annotation))
                {
                    _offsets.Add(annotation.Offset);
                }
                else
                {
                    _annotations[annotation.Offset] = annotation;
                }
            }

            _offsets.Sort();
        }

        internal void ApplyDocumentChange(DocumentChangeEventArgs e)
        {
            if (_offsets.Count == 0)
                return;

            int changeStart = e.Offset;
            int changeEnd = e.Offset + e.RemovalLength;
            int delta = e.InsertionLength - e.RemovalLength;

            var updated = new List<TlkInlineAnnotation>(_offsets.Count);
            foreach (int offset in _offsets)
            {
                if (!_annotations.TryGetValue(offset, out var ann))
                    continue;

                int annStart = ann.AnchorOffset;
                int annEnd = ann.AnchorOffset + ann.AnchorLength;

                // Drop any annotation whose anchor token was touched by the edit.
                if (changeStart <= annEnd && changeEnd >= annStart)
                    continue;

                if (annStart > changeEnd)
                {
                    updated.Add(ann with
                    {
                        Offset = ann.Offset + delta,
                        AnchorOffset = ann.AnchorOffset + delta
                    });
                }
                else
                {
                    updated.Add(ann);
                }
            }

            SetAnnotations(updated);
        }

        public override int GetFirstInterestedOffset(int startOffset)
        {
            if (_offsets.Count == 0)
                return -1;

            int endOffset = CurrentContext.VisualLine.LastDocumentLine.EndOffset;
            int index = _offsets.BinarySearch(startOffset);
            if (index < 0)
                index = ~index;

            if (index >= _offsets.Count)
                return -1;

            int offset = _offsets[index];
            return offset >= startOffset && offset <= endOffset ? offset : -1;
        }

        public override VisualLineElement ConstructElement(int offset)
        {
            if (!_annotations.TryGetValue(offset, out var annotation))
                return null;

            var (background, border, foreground) = GetThemeBrushes();
            var textBox = new TextBox
            {
                Text = annotation.Text,
                IsReadOnly = true,
                Focusable = true,
                IsTabStop = false,
                Margin = new Thickness(0),
                Padding = new Thickness(6, 1, 6, 1),
                BorderThickness = new Thickness(1),
                Background = background,
                BorderBrush = border,
                Foreground = foreground,
                VerticalContentAlignment = VerticalAlignment.Top,
                Width = annotation.HasTlkLookup ? CollapsedWidth - 34 : CollapsedWidth,
                Height = CollapsedHeight,
                MinWidth = annotation.HasTlkLookup ? CollapsedWidth - 34 : CollapsedWidth,
                MaxWidth = annotation.HasTlkLookup ? CollapsedWidth - 34 : CollapsedWidth,
                MinHeight = CollapsedHeight,
                MaxHeight = CollapsedHeight,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            var contextMenu = new ContextMenu();
            var copyMenuItem = new MenuItem { Header = "Copy" };
            copyMenuItem.Click += (_, _) =>
            {
                string textToCopy = string.IsNullOrEmpty(textBox.SelectedText) ? textBox.Text : textBox.SelectedText;
                TrySetClipboardText(textToCopy);
            };
            contextMenu.Items.Add(copyMenuItem);
            var expandMenuItem = new MenuItem { Header = "Expand" };
            expandMenuItem.Click += (_, _) => ShowExpandedPopup(textBox, annotation.Text);
            contextMenu.Items.Add(expandMenuItem);
            textBox.ContextMenu = contextMenu;

            if (!annotation.HasTlkLookup)
            {
                textBox.Margin = new Thickness(6, -1, 0, -1);
                return new InlineObjectElement(0, textBox);
            }

            var lookupButton = new Button
            {
                Content = "...",
                Width = 28,
                Height = CollapsedHeight,
                Margin = new Thickness(6, -1, 0, -1),
                Padding = new Thickness(0),
                ToolTip = "Find a StringRef by text in the loaded TLKs",
                Focusable = false
            };
            lookupButton.Click += (_, _) => _selectTlkStringRef(annotation.AnchorOffset, annotation.AnchorLength);

            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(6, 0, 0, 0)
            };
            panel.Children.Add(textBox);
            panel.Children.Add(lookupButton);
            return new InlineObjectElement(0, panel);
        }

        private static void TrySetClipboardText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            try
            {
                Clipboard.SetText(text);
            }
            catch (ExternalException)
            {
                // Clipboard may be transiently locked by another process.
            }
        }

        private static void ShowExpandedPopup(TextBox placementTarget, string annotation)
        {
            var (background, border, foreground) = GetThemeBrushes();
            var expandedTextBox = new TextBox
            {
                Text = annotation,
                IsReadOnly = true,
                Focusable = true,
                Width = ExpandedWidth,
                Height = ExpandedHeight,
                MinWidth = ExpandedWidth,
                MaxWidth = ExpandedWidth,
                MinHeight = ExpandedHeight,
                MaxHeight = ExpandedHeight,
                Padding = new Thickness(6, 4, 6, 4),
                BorderThickness = new Thickness(1),
                Background = background,
                BorderBrush = border,
                Foreground = foreground,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            var contextMenu = new ContextMenu();
            var copyMenuItem = new MenuItem { Header = "Copy" };
            copyMenuItem.Click += (_, _) =>
            {
                string textToCopy = string.IsNullOrEmpty(expandedTextBox.SelectedText) ? expandedTextBox.Text : expandedTextBox.SelectedText;
                TrySetClipboardText(textToCopy);
            };
            contextMenu.Items.Add(copyMenuItem);
            expandedTextBox.ContextMenu = contextMenu;

            var popupBorder = new Border
            {
                Background = expandedTextBox.Background,
                BorderBrush = expandedTextBox.BorderBrush,
                BorderThickness = new Thickness(1),
                Child = expandedTextBox
            };

            var popup = new Popup
            {
                PlacementTarget = placementTarget,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = popupBorder,
                IsOpen = true
            };

            expandedTextBox.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    popup.IsOpen = false;
                    e.Handled = true;
                }
            };
            expandedTextBox.LostKeyboardFocus += (_, _) =>
            {
                if (!contextMenu.IsOpen)
                    popup.IsOpen = false;
            };
            popup.Closed += (_, _) =>
            {
                if (expandedTextBox.IsKeyboardFocusWithin)
                {
                    Keyboard.ClearFocus();
                }

                expandedTextBox.ClearValue(TextBox.TextProperty);
            };

            expandedTextBox.Focus();
            expandedTextBox.Select(0, 0);
        }
    }

    internal sealed class CoalescedEditorState
    {
        public List<CoalescedEditorFileState> OpenFiles { get; set; } = [];
        public string SelectedOpenFilePath { get; set; }
        public bool ShowTlkBoxes { get; set; } = true;
    }

    internal sealed class CoalescedEditorFileState
    {
        public string FilePath { get; set; }
        public string SelectedInnerFileName { get; set; }
        public List<CoalescedEditorDocumentViewState> DocumentViews { get; set; } = [];
    }

    public sealed class CoalescedEditorDocumentViewState
    {
        public string FileName { get; set; }
        public int CaretOffset { get; set; }
        public double VerticalOffset { get; set; }
        public double HorizontalOffset { get; set; }
    }
}
