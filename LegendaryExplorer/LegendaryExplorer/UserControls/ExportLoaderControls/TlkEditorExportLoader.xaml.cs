using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.Win32;
using System.Media;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME1;
using LegendaryExplorerCore.TLK.ME2ME3;
using HuffmanCompression = LegendaryExplorerCore.TLK.ME1.HuffmanCompression;
using ME2ME3HuffmanCompression = LegendaryExplorerCore.TLK.ME2ME3.HuffmanCompression;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for TLKEditor.xaml
    /// </summary>
    public partial class TLKEditorExportLoader : FileExportLoaderControl
    {
        private sealed class CopiedTLKLine
        {
            public CopiedTLKLine(int stringId, string data, int flags)
            {
                StringID = stringId;
                Data = data;
                Flags = flags;
            }

            public int StringID { get; }
            public string Data { get; }
            public int Flags { get; }
        }

        private static CopiedTLKLine _copiedLine;

        public sealed class TLKEditorTab : NotifyPropertyChangedBase
        {
            private string _filePath;
            private bool _isModified;

            public TLKEditorTab(string filePath, ME2ME3TalkFile talkFile)
            {
                _filePath = filePath;
                TalkFile = talkFile;
                LoadedStrings = talkFile.StringRefs.ToList();
            }

            public string FilePath
            {
                get => _filePath;
                set
                {
                    if (SetProperty(ref _filePath, value))
                    {
                        OnPropertyChanged(nameof(DisplayName));
                        OnPropertyChanged(nameof(HeaderText));
                    }
                }
            }

            public string DisplayName => string.IsNullOrWhiteSpace(FilePath) ? "Unsaved TLK" : Path.GetFileName(FilePath);
            public string HeaderText => IsModified ? $"{DisplayName} *" : DisplayName;

            public ME2ME3TalkFile TalkFile { get; set; }
            public List<TLKStringRef> LoadedStrings { get; set; }

            public bool IsModified
            {
                get => _isModified;
                set
                {
                    if (SetProperty(ref _isModified, value))
                    {
                        OnPropertyChanged(nameof(HeaderText));
                    }
                }
            }
        }

        private ME2ME3TalkFile _currentMe2Me3Me2Me3TalkFile;
        private ExportLoaderHostedWindow _hostedWindow;
        private TLKEditorTab _activeTab;
        private Point _tabDragStartPoint;
        private TLKEditorTab _tabPendingDrag;
        private bool _restoredPersistedTabs;
        private bool _suppressTabPersistence;
        private bool _suppressInlineEditEvents;
        private bool _committingStringIdEdit;
        private bool _suppressSearchSelectionReset;
        private TlkSearchMatch? _currentSearchMatch;
        private bool _currentSearchMatchWasReplaced;
        private string _lastSearchSignature;
        private int? _cachedMatchCount;
        private string _cachedLanguageSiblingPath;
        private bool _cachedHasLanguageSiblings;
        private long _cachedLanguageSiblingTimestamp;
        private static readonly long LanguageSiblingCacheTtlTicks = Stopwatch.Frequency * 2;
        private static readonly TimeSpan SearchRegexTimeout = TimeSpan.FromSeconds(1);
        private const int MaxCloneCount = 10000;
        public List<TLKStringRef> LoadedStrings; //Loaded TLK
        public ObservableCollectionExtended<TLKStringRef> CleanedStrings { get; } = new(); // Displayed
        public ObservableCollectionExtended<TLKEditorTab> OpenTabs { get; } = new();
        private bool xmlUp;
        private bool _searchById;

        private readonly record struct EditingIdState(TLKStringRef Item, int OriginalId);

        private const string OpenHighestMountedBaseTlksMenuHeader = "Open highest mounted base TLKs";
        private const string SaveToAllLanguageTlksMenuHeader = "Save to all TLK languages in folder";
        private static readonly string[] BaseTlkFileNames =
        [
            "BIOGame_INT.tlk",
            "DLC_EXP_Pack001_INT.tlk",
            "DLC_EXP_Pack002_INT.tlk",
            "DLC_EXP_Pack003_INT.tlk",
            "DLC_EXP_Pack003_Base_INT.tlk",
            "DLC_CON_END_INT.tlk",
            "DLC_HEN_PR_INT.tlk",
            "DLC_Shared_INT.tlk"
        ];
        private static readonly Regex LanguageTlkFileNamePattern = new(@"^(?<prefix>.+_)(?<language>[A-Z]{3})\.tlk$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private readonly record struct TlkSearchMatch(int RowIndex, TLKStringRef Item, int ColumnIndex, int StartIndex, int Length);

        public TLKEditorTab ActiveTab
        {
            get => _activeTab;
            set
            {
                if (!ReferenceEquals(_activeTab, value))
                {
                    SwitchToTab(value);
                }
            }
        }

        public bool HasOpenTabs => OpenTabs.Count > 0;

        private bool _isFindReplaceVisible;
        public bool IsFindReplaceVisible
        {
            get => _isFindReplaceVisible;
            set => SetProperty(ref _isFindReplaceVisible, value);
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

        public bool StringSelected
        {
            get
            {
                return GetActiveString() is not null;
            }
        }

        public TLKEditorExportLoader() : base("TLKEditor")
        {
            DataContext = this;
            LoadCommands();
            InitializeComponent();
            Loaded += TLKEditorExportLoader_Loaded;
            OpenTabs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasOpenTabs));
            CleanedStrings.CollectionChanged += (_, _) => _cachedMatchCount = null;
        }

        public ICommand CommitCommand { get; set; }
        public ICommand SetIDCommand { get; set; }
        public ICommand ExportXmlCommand { get; set; }
        public ICommand ImportXmlCommand { get; set; }
        public ICommand ViewXmlCommand { get; set; }
        public ICommand DeleteStringCommand { get; set; }
        public ICommand SearchIdCommand { get; set; }
        public ICommand SearchTextCommand { get; set; }
        public ICommand OpenTabCommand { get; set; }
        public ICommand AddStringCommand { get; set; }
        public ICommand AddStringRangeCommand { get; set; }
        public ICommand ShowFindReplaceCommand { get; set; }
        public ICommand FindNextCommand { get; set; }
        public ICommand FindPreviousCommand { get; set; }
        public ICommand ReplaceCommand { get; set; }
        public ICommand ReplaceAllCommand { get; set; }
        public ICommand CloseFindReplaceCommand { get; set; }
        public ICommand SaveToAllLanguageTlksCommand { get; set; }
        public ICommand UpdateAssetDBCommand { get; set; }

        private bool isFileBackedTlkLoaded;
        public bool IsFileBackedTlkLoaded
        {
            get => isFileBackedTlkLoaded;
            private set => SetProperty(ref isFileBackedTlkLoaded, value);
        }

        private void LoadCommands()
        {
            CommitCommand = new RelayCommand(CommitTLK, CanCommitTLK);
            SetIDCommand = new RelayCommand(SetStringID, StringIsSelected);
            DeleteStringCommand = new RelayCommand(DeleteString, StringIsSelected);

            OpenTabCommand = new GenericCommand(OpenTab, CanLoadFile);
            SearchIdCommand = new GenericCommand(SearchId, HasTLKLoaded);
            SearchTextCommand = new GenericCommand(SearchText, HasTLKLoaded);
            AddStringCommand = new GenericCommand(AddString, HasTLKLoaded);
            AddStringRangeCommand = new GenericCommand(AddStringRange, HasTLKLoaded);
            ShowFindReplaceCommand = new GenericCommand(ShowFindReplace, HasTLKLoaded);
            FindNextCommand = new GenericCommand(FindNext, HasTLKLoaded);
            FindPreviousCommand = new GenericCommand(FindPrevious, HasTLKLoaded);
            ReplaceCommand = new GenericCommand(ReplaceCurrent, HasTLKLoaded);
            ReplaceAllCommand = new GenericCommand(ReplaceAll, HasTLKLoaded);
            CloseFindReplaceCommand = new GenericCommand(CloseFindReplace);

            ExportXmlCommand = new GenericCommand(ExportToXml, HasTLKLoaded);
            ImportXmlCommand = new GenericCommand(ImportFromXml, HasTLKLoaded);
            ViewXmlCommand = new GenericCommand(ViewAsXml, HasTLKLoaded);
            SaveToAllLanguageTlksCommand = new GenericCommand(SaveCurrentTlkToAllLanguageTlks, CanSaveCurrentTlkToAllLanguageTlks);
            UpdateAssetDBCommand = new GenericCommand(UpdateAssetDatabase, CanUpdateAssetDatabase);
        }

        private void OpenTab()
        {
            OpenFile();
        }

        private void TLKEditorExportLoader_Loaded(object sender, RoutedEventArgs e)
        {
            RestorePersistedTabs();
        }

        private void RestorePersistedTabs()
        {
            if (_restoredPersistedTabs || !IsPoppedOut || CurrentLoadedExport != null || HasTLKLoaded() || OpenTabs.Count > 0)
            {
                return;
            }

            _restoredPersistedTabs = true;
            var restoredPaths = (Settings.TLKEditor_OpenTabs ?? new List<string>())
                                .Where(path => !string.IsNullOrWhiteSpace(path))
                                .Select(path => TryGetFullPath(path, out string fullPath) ? fullPath : null)
                                .Where(path => !string.IsNullOrWhiteSpace(path))
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .Where(File.Exists)
                                .ToList();
            if (restoredPaths.Count == 0)
            {
                PersistOpenTabs();
                return;
            }

            _suppressTabPersistence = true;
            try
            {
                foreach (string path in restoredPaths)
                {
                    try
                    {
                        OpenTabs.Add(CreateTab(path));
                    }
                    catch
                    {
                    }
                }

                if (OpenTabs.Count > 0)
                {
                    string selectedPath = Settings.TLKEditor_SelectedTab;
                    ActiveTab = OpenTabs.FirstOrDefault(tab => string.Equals(tab.FilePath, selectedPath, StringComparison.OrdinalIgnoreCase)) ?? OpenTabs[0];
                }
            }
            finally
            {
                _suppressTabPersistence = false;
            }

            PersistOpenTabs();
        }

        private static TLKStringRef GetContextMenuString(object sender)
        {
            return sender is MenuItem { Parent: ContextMenu { PlacementTarget: FrameworkElement { DataContext: TLKStringRef item } } }
                ? item
                : null;
        }

        private static bool TryGetFullPath(string path, out string fullPath)
        {
            try
            {
                fullPath = Path.GetFullPath(path);
                return true;
            }
            catch
            {
                fullPath = null;
                return false;
            }
        }

        private static int IndexOfReference(IList<TLKStringRef> list, TLKStringRef target)
        {
            if (list is null || target is null)
            {
                return -1;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], target))
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool ContainsReference(IList<TLKStringRef> list, TLKStringRef target) => IndexOfReference(list, target) >= 0;

        private bool TryGetNextAvailableStringId(int preferredId, out int availableId)
        {
            preferredId = Math.Max(1, preferredId);
            HashSet<int> existingIds = (LoadedStrings ?? []).Where(x => x is not null)
                                                  .Select(x => x.StringID)
                                                  .Where(id => id > 0)
                                                  .ToHashSet();

            while (existingIds.Contains(preferredId))
            {
                if (preferredId == int.MaxValue)
                {
                    availableId = 0;
                    return false;
                }

                preferredId++;
            }

            availableId = preferredId;
            return true;
        }

        private bool StringIdExistsInCurrentTlk(int stringId)
        {
            return stringId > 0 && LoadedStrings?.Any(x => x is not null && x.StringID == stringId) == true;
        }

        private int GetCleanedInsertIndex(int stringId)
        {
            for (int i = 0; i < CleanedStrings.Count; i++)
            {
                if (CleanedStrings[i].StringID > stringId)
                {
                    return i;
                }
            }

            return CleanedStrings.Count;
        }

        private int GetLoadedInsertIndex(int stringId)
        {
            for (int i = 0; i < LoadedStrings.Count; i++)
            {
                if (LoadedStrings[i].StringID > 0 && LoadedStrings[i].StringID > stringId)
                {
                    return i;
                }
            }

            for (int i = LoadedStrings.Count - 1; i >= 0; i--)
            {
                if (LoadedStrings[i].StringID > 0)
                {
                    return i + 1;
                }
            }

            return LoadedStrings.Count;
        }

        private void CopyLineMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (GetContextMenuString(sender) is TLKStringRef sourceString)
            {
                _copiedLine = new CopiedTLKLine(sourceString.StringID, sourceString.Data, sourceString.Flags);
            }
        }

        private void ChangeIdMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (GetContextMenuString(sender) is TLKStringRef item && SetIDCommand.CanExecute(item))
            {
                SetIDCommand.Execute(item);
            }
        }

        private void DeleteStringMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (GetContextMenuString(sender) is TLKStringRef item && DeleteStringCommand.CanExecute(item))
            {
                DeleteStringCommand.Execute(item);
            }
        }

        private void PasteLineMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_copiedLine is null || LoadedStrings is null || GetContextMenuString(sender) is not TLKStringRef targetString)
            {
                return;
            }

            int pastedId;
            if (!StringIdExistsInCurrentTlk(_copiedLine.StringID))
            {
                pastedId = _copiedLine.StringID;
            }
            else
            {
                int preferredId = targetString.StringID > 0 && targetString.StringID < int.MaxValue
                    ? targetString.StringID + 1
                    : 1;
                if (!TryGetNextAvailableStringId(preferredId, out pastedId) && !TryGetNextAvailableStringId(1, out pastedId))
                {
                    MessageBox.Show("No available positive TLK String IDs remain.", "Paste Line");
                    return;
                }
            }

            TLKStringRef pastedLine = new(pastedId, _copiedLine.Data, _copiedLine.Flags);
            LoadedStrings.Insert(GetLoadedInsertIndex(pastedId), pastedLine);
            CleanedStrings.Insert(GetCleanedInsertIndex(pastedId), pastedLine);
            ResetSearchState();
            UpdateSearchStatus();
            FocusString(pastedLine, 1);
            SetFileModified(true);
        }

        private void MoveTab(TLKEditorTab sourceTab, TLKEditorTab targetTab)
        {
            if (sourceTab is null || targetTab is null || ReferenceEquals(sourceTab, targetTab))
            {
                return;
            }

            int sourceIndex = OpenTabs.IndexOf(sourceTab);
            int targetIndex = OpenTabs.IndexOf(targetTab);
            if (sourceIndex < 0 || targetIndex < 0 || sourceIndex == targetIndex)
            {
                return;
            }

            OpenTabs.Move(sourceIndex, targetIndex);
            ActiveTab = sourceTab;
            PersistOpenTabs();
        }

        private void TabControl_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _tabDragStartPoint = e.GetPosition(null);
            _tabPendingDrag = null;

            if (e.OriginalSource is DependencyObject sourceElement && FindAncestor<Button>(sourceElement) is null)
            {
                _tabPendingDrag = FindAncestor<TabItem>(sourceElement)?.DataContext as TLKEditorTab;
            }
        }

        private void TabControl_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _tabPendingDrag = null;
                return;
            }

            if (_tabPendingDrag is null)
            {
                return;
            }

            Point currentPosition = e.GetPosition(null);
            if (Math.Abs(currentPosition.X - _tabDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(currentPosition.Y - _tabDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            TLKEditorTab draggedTab = _tabPendingDrag;
            _tabPendingDrag = null;
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(TLKEditorTab), draggedTab), DragDropEffects.Move);
        }

        private void TabControl_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _tabPendingDrag = null;
        }

        private void TabControl_DragOver(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(TLKEditorTab)) || e.OriginalSource is not DependencyObject sourceElement)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            TLKEditorTab targetTab = FindAncestor<TabItem>(sourceElement)?.DataContext as TLKEditorTab;
            e.Effects = targetTab is null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
        }

        private void TabControl_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(TLKEditorTab)) || e.OriginalSource is not DependencyObject sourceElement)
            {
                return;
            }

            TLKEditorTab sourceTab = e.Data.GetData(typeof(TLKEditorTab)) as TLKEditorTab;
            TLKEditorTab targetTab = FindAncestor<TabItem>(sourceElement)?.DataContext as TLKEditorTab;
            MoveTab(sourceTab, targetTab);
            e.Handled = true;
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current is not null)
            {
                if (current is T match)
                {
                    return match;
                }

                current = current switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(current),
                    _ => LogicalTreeHelper.GetParent(current)
                };
            }

            return null;
        }

        private TLKEditorTab CreateTab(string filepath)
        {
            filepath = Path.GetFullPath(filepath);
            return new TLKEditorTab(filepath, new ME2ME3TalkFile(filepath));
        }

        private TLKEditorTab FindTab(string filepath)
        {
            if (string.IsNullOrWhiteSpace(filepath))
            {
                return null;
            }

            filepath = Path.GetFullPath(filepath);
            return OpenTabs.FirstOrDefault(tab => string.Equals(tab.FilePath, filepath, StringComparison.OrdinalIgnoreCase));
        }

        private void SwitchToTab(TLKEditorTab tab)
        {
            if (_activeTab is not null)
            {
                _activeTab.TalkFile = _currentMe2Me3Me2Me3TalkFile;
                _activeTab.LoadedStrings = LoadedStrings;
                _activeTab.IsModified = FileModified;
            }

            _activeTab = tab;
            OnPropertyChanged(nameof(ActiveTab));

            if (tab is null)
            {
                SetCurrentLoadedFilePath(null);
                SetLoadedFilePath(null);
                CurrentLoadedExport = null;
                _currentMe2Me3Me2Me3TalkFile = null;
                LoadedStrings = null;
                _suppressInlineEditEvents = true;
                CleanedStrings.ClearEx();
                _suppressInlineEditEvents = false;
                SetFileModified(false, false);
                IsFindReplaceVisible = false;
            }
            else
            {
                CurrentLoadedExport = null;
                SetCurrentLoadedFilePath(tab.FilePath);
                SetLoadedFilePath(tab.FilePath);
                _currentMe2Me3Me2Me3TalkFile = tab.TalkFile;
                LoadedStrings = tab.LoadedStrings;
                RefreshVisibleStrings();
                SetFileModified(tab.IsModified, false);
            }

            OnPropertyChanged(nameof(StringSelected));
            ResetSearchState();
            UpdateSearchStatus();
            UpdateWindowTitle();
            PersistOpenTabs();
        }

        private void SetCurrentLoadedFilePath(string filepath)
        {
            IsFileBackedTlkLoaded = !string.IsNullOrWhiteSpace(filepath);
            InvalidateLanguageSiblingCache();
            if (string.Equals(CurrentLoadedFile, filepath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            CurrentLoadedFile = filepath;
            OnPropertyChanged(nameof(CurrentLoadedFile));
        }

        private void InvalidateLanguageSiblingCache()
        {
            _cachedLanguageSiblingPath = null;
            _cachedHasLanguageSiblings = false;
            _cachedLanguageSiblingTimestamp = 0;
        }

        private void SetLoadedFilePath(string filepath)
        {
            if (string.Equals(LoadedFile, filepath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            LoadedFile = filepath;
            OnPropertyChanged(nameof(LoadedFile));
        }

        private void RefreshVisibleStrings()
        {
            _suppressInlineEditEvents = true;
            CleanedStrings.ReplaceAll(LoadedStrings?.Where(x => x.StringID > 0).ToList() ?? new List<TLKStringRef>());
            _suppressInlineEditEvents = false;
        }

        private void SetFileModified(bool value, bool updateActiveTab = true)
        {
            FileModified = value;
            if (updateActiveTab && ActiveTab is not null)
            {
                ActiveTab.IsModified = value;
            }
        }

        private void PersistOpenTabs()
        {
            if (_suppressTabPersistence || !IsPoppedOut)
            {
                return;
            }

            Settings.TLKEditor_OpenTabs = OpenTabs.Where(tab => !string.IsNullOrWhiteSpace(tab.FilePath))
                                                  .Select(tab => tab.FilePath)
                                                  .Distinct(StringComparer.OrdinalIgnoreCase)
                                                  .ToList();
            Settings.TLKEditor_SelectedTab = ActiveTab?.FilePath ?? string.Empty;
        }

        private void UpdateWindowTitle()
        {
            var window = _hostedWindow ?? Window.GetWindow(this);
            if (window is null)
            {
                return;
            }

            window.Title = CurrentLoadedExport != null
                ? $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}"
                : string.IsNullOrWhiteSpace(CurrentLoadedFile) ? "" : CurrentLoadedFile;
        }

        private TLKEditorTab GetAdjacentTab(TLKEditorTab tab)
        {
            int index = OpenTabs.IndexOf(tab);
            if (index < 0)
            {
                return null;
            }

            if (index + 1 < OpenTabs.Count)
            {
                return OpenTabs[index + 1];
            }

            return index > 0 ? OpenTabs[index - 1] : null;
        }

        private void CloseTab(TLKEditorTab tab)
        {
            if (tab is null)
            {
                return;
            }

            if (ReferenceEquals(ActiveTab, tab))
            {
                ActiveTab = GetAdjacentTab(tab);
            }

            OpenTabs.Remove(tab);
            if (OpenTabs.Count == 0)
            {
                ActiveTab = null;
            }

            PersistOpenTabs();
        }

        private bool TryCloseTab(TLKEditorTab tab)
        {
            if (tab is null)
            {
                return true;
            }

            bool isActive = ReferenceEquals(ActiveTab, tab);
            if (isActive && !CommitPendingInlineEdits())
            {
                return false;
            }

            bool isModified = isActive ? FileModified : tab.IsModified;
            if (isModified)
            {
                Window owner = _hostedWindow ?? Window.GetWindow(this);
                string message = $"{tab.DisplayName} has unsaved changes. Save before closing?";
                MessageBoxResult choice = owner is not null
                    ? MessageBox.Show(owner, message, "TLK Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
                    : MessageBox.Show(message, "TLK Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel)
                {
                    return false;
                }

                if (choice == MessageBoxResult.Yes)
                {
                    bool saved = isActive ? TrySave() : TrySaveTab(tab);
                    if (!saved)
                    {
                        return false;
                    }
                }
            }

            CloseTab(tab);
            return true;
        }

        public override bool CanClose()
        {
            if (!CommitPendingInlineEdits())
            {
                return false;
            }

            Window owner = _hostedWindow ?? Window.GetWindow(this);
            if (CurrentLoadedExport is not null)
            {
                if (!FileModified)
                {
                    return true;
                }

                string message = "There are uncommitted TLK changes. Commit changes before closing?";
                MessageBoxResult choice = owner is not null
                    ? MessageBox.Show(owner, message, "TLK Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
                    : MessageBox.Show(message, "TLK Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel)
                {
                    return false;
                }

                if (choice == MessageBoxResult.Yes)
                {
                    CommitTLK(null);
                }

                return true;
            }

            if (ActiveTab is not null)
            {
                ActiveTab.IsModified = FileModified;
            }

            List<TLKEditorTab> modifiedTabs = OpenTabs.Where(t => t.IsModified).ToList();
            bool hasUnsavedStream = ActiveTab is null && _currentMe2Me3Me2Me3TalkFile is not null && FileModified;
            if (modifiedTabs.Count == 0 && !hasUnsavedStream)
            {
                return true;
            }

            string prompt = modifiedTabs.Count > 1
                ? $"{modifiedTabs.Count} open TLK tabs have unsaved changes. Save before closing?"
                : modifiedTabs.Count == 1
                    ? $"{modifiedTabs[0].DisplayName} has unsaved changes. Save before closing?"
                    : "The current TLK has unsaved changes. Save before closing?";

            MessageBoxResult saveChoice = owner is not null
                ? MessageBox.Show(owner, prompt, "TLK Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
                : MessageBox.Show(prompt, "TLK Editor", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

            if (saveChoice == MessageBoxResult.Cancel)
            {
                return false;
            }

            if (saveChoice == MessageBoxResult.No)
            {
                return true;
            }

            if (hasUnsavedStream)
            {
                return TrySaveAs();
            }

            foreach (TLKEditorTab tab in modifiedTabs)
            {
                bool saved = ReferenceEquals(tab, ActiveTab) ? TrySave() : TrySaveTab(tab);
                if (!saved)
                {
                    return false;
                }
            }

            return true;
        }

        private void DeleteString(object obj)
        {
            var selectedItem = obj as TLKStringRef ?? GetActiveString();
            if (!StringIsSelected(selectedItem))
            {
                return;
            }

            int cleanedIndex = IndexOfReference(CleanedStrings, selectedItem);
            if (cleanedIndex >= 0)
            {
                CleanedStrings.RemoveAt(cleanedIndex);
            }

            int loadedIndex = IndexOfReference(LoadedStrings, selectedItem);
            if (loadedIndex >= 0)
            {
                LoadedStrings.RemoveAt(loadedIndex);
            }

            ResetSearchState();
            UpdateSearchStatus();
            SetFileModified(true);
        }

        private void SetStringID(object obj)
        {
            SetNewID(obj as TLKStringRef);
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                var elhw = new ExportLoaderHostedWindow(new TLKEditorExportLoader(), CurrentLoadedExport)
                {
                    Title = $"{CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}"
                };
                elhw.Show();
            }
        }

        private bool StringIsSelected(object obj)
        {
            var item = obj as TLKStringRef ?? GetActiveString();
            return item is not null && ContainsReference(LoadedStrings, item);
        }

        private bool CanCommitTLK(object obj)
        {
            return FileModified;
        }

        private void CommitTLK(object obj)
        {
            if (!CommitPendingInlineEdits())
            {
                return;
            }

            NormalizeLoadedStrings();
            var huff = new HuffmanCompression();
            huff.LoadInputData(LoadedStrings);
            huff.SerializeTalkfileToExport(CurrentLoadedExport);
            SetFileModified(false);
        }

        //SirC "efficiency is next to godliness" way of Checking export is ME1/TLK
        public override bool CanParse(ExportEntry exportEntry) => exportEntry.FileRef.Game.IsGame1() && exportEntry.ClassName == "BioTlkFile" && !exportEntry.IsDefaultObject;
        public override void PoppedOut(ExportLoaderHostedWindow elhw)
        {
            _hostedWindow = elhw;
            // Keep the welcome panel below the TLK tabs, toolbar, and search controls.
            elhw.ContentGrid.Children.Remove(elhw.RecentsController);
            EditorContentGrid.Children.Add(elhw.RecentsController);
            AddOpenHighestMountedBaseTlksMenuItem(elhw);
            AddSaveToAllLanguageTlksMenuItems(elhw);
            AddUpdateAssetDBButton(elhw);
        }

        private void AddUpdateAssetDBButton(ExportLoaderHostedWindow elhw)
        {
            if (elhw.MainMenu.Items.OfType<MenuItem>().Any(item => item.Header is Button { Name: "UpdateAssetDBButton" }))
            {
                return;
            }

            var button = new Button
            {
                Name = "UpdateAssetDBButton",
                Content = "Update Asset DB",
                Command = UpdateAssetDBCommand,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(7, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Updates the Asset Database with the currently open TLK file (or package export) without regenerating the entire database."
            };

            var hostMenuItem = new MenuItem
            {
                Header = button
            };
            if (elhw.TryFindResource("EmbeddedMenuContentStyle") is Style embeddedStyle)
            {
                hostMenuItem.Style = embeddedStyle;
            }

            int fileMenuIndex = elhw.MainMenu.Items.OfType<MenuItem>()
                .Select((item, index) => new { item, index })
                .FirstOrDefault(x => string.Equals(x.item.Header?.ToString()?.Replace("_", ""), "File", StringComparison.OrdinalIgnoreCase))?.index ?? -1;
            elhw.MainMenu.Items.Insert(fileMenuIndex >= 0 ? fileMenuIndex + 1 : 0, hostMenuItem);
        }

        private bool CanUpdateAssetDatabase()
        {
            if (_hostedWindow is { IsBusy: true } || !HasTLKLoaded())
            {
                return false;
            }

            if (CurrentLoadedExport != null)
            {
                return AssetDBFileUpdater.IsSupportedGame(CurrentLoadedExport.FileRef.Game);
            }

            return !string.IsNullOrWhiteSpace(CurrentLoadedFile);
        }

        private async void UpdateAssetDatabase()
        {
            if (_hostedWindow is null || !CanUpdateAssetDatabase())
            {
                return;
            }

            if (!CommitPendingInlineEdits())
            {
                return;
            }

            // Case 1: ME1/LE1 embedded BioTlkFile export inside a package file.
            if (CurrentLoadedExport != null)
            {
                IMEPackage pcc = CurrentLoadedExport.FileRef;
                MEGame game = pcc.Game;
                if (!AssetDBFileUpdater.IsSupportedGame(game))
                {
                    MessageBox.Show(_hostedWindow, $"Asset Database updates are not supported for {game} files.", "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (FileModified || pcc.IsModified)
                {
                    string displayName = Path.GetFileName(pcc.FilePath) ?? "This package";
                    MessageBoxResult saveChoice = MessageBox.Show(
                        _hostedWindow,
                        $"{displayName} has unsaved changes. Save before updating the Asset Database?",
                        "Update Asset Database",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);

                    if (saveChoice == MessageBoxResult.Cancel)
                    {
                        return;
                    }

                    if (saveChoice == MessageBoxResult.Yes)
                    {
                        Save();
                        _hostedWindow.RefreshLastSavedText();
                        if (FileModified || pcc.IsModified)
                        {
                            return;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(pcc.FilePath) || !File.Exists(pcc.FilePath))
                {
                    MessageBox.Show(_hostedWindow, "Save the package file to disk before updating the Asset Database.", "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                RefreshLoadedTlksAfterSave(game, pcc.FilePath, CurrentLoadedExport.UIndex);
                string status = await AssetDBFileUpdateUI.UpdateFilesWithBusyAsync(
                    _hostedWindow,
                    game,
                    [pcc.FilePath],
                    _hostedWindow.SetBusy,
                    _hostedWindow.EndBusy,
                    text => _hostedWindow.BusyText = text);
                if (!string.IsNullOrEmpty(status))
                {
                    _hostedWindow.AssetDbFileUpdateStatus = status;
                }
                return;
            }

            // Case 2: ME2/ME3/LE2/LE3 standalone .tlk file(s).
            if (string.IsNullOrWhiteSpace(CurrentLoadedFile))
            {
                MessageBox.Show(_hostedWindow, "Save the TLK file to disk before updating the Asset Database.", "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (ActiveTab is not null)
            {
                ActiveTab.IsModified = FileModified;
            }

            List<TLKEditorTab> modifiedTabs = OpenTabs.Where(t => t.IsModified).ToList();
            bool hasUnsavedTlkChanges = FileModified || modifiedTabs.Count > 0;
            if (hasUnsavedTlkChanges)
            {
                string prompt = modifiedTabs.Count > 1
                    ? "One or more open TLK tabs have unsaved changes. Save before updating the Asset Database?"
                    : modifiedTabs.Count == 1
                        ? $"{modifiedTabs[0].DisplayName} has unsaved changes. Save before updating the Asset Database?"
                        : $"{Path.GetFileName(CurrentLoadedFile)} has unsaved changes. Save before updating the Asset Database?";

                MessageBoxResult saveChoice = MessageBox.Show(
                    _hostedWindow,
                    prompt,
                    "Update Asset Database",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (saveChoice == MessageBoxResult.Cancel)
                {
                    return;
                }

                if (saveChoice == MessageBoxResult.Yes)
                {
                    if (FileModified)
                    {
                        if (!TrySave())
                        {
                            return;
                        }
                        _hostedWindow.RefreshLastSavedText();
                    }

                    foreach (TLKEditorTab tab in modifiedTabs.Where(t => !ReferenceEquals(t, ActiveTab) && t.IsModified && !string.IsNullOrWhiteSpace(t.FilePath)))
                    {
                        if (!TrySaveTab(tab))
                        {
                            return;
                        }
                    }
                }
            }

            if (!File.Exists(CurrentLoadedFile))
            {
                MessageBox.Show(_hostedWindow, "Save the TLK file to disk before updating the Asset Database.", "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            MEGame targetGame = GetCurrentLoadedFileGame();
            if (targetGame == MEGame.Unknown)
            {
                targetGame = AssetDBPlotUpdater.ResolveTargetDatabaseGameForFile(CurrentLoadedFile, MEGame.LE3);
            }

            if (!AssetDBFileUpdater.IsSupportedGame(targetGame))
            {
                MessageBox.Show(_hostedWindow, $"Could not determine a supported Mass Effect game for {Path.GetFileName(CurrentLoadedFile)}.", "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            List<string> openTlkPaths = OpenTabs
                .Select(t => t.FilePath)
                .Append(CurrentLoadedFile)
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            _hostedWindow.SetBusy($"Updating {targetGame} Asset Database TLKs...");
            CommandManager.InvalidateRequerySuggested();
            try
            {
                await Task.Run(() =>
                {
                    List<TLKManagerWPF.LoadedTLK> tlks = TLKManagerWPF.AutoFindTlks(targetGame, CurrentLoadedFile);
                    foreach (string tlkPath in openTlkPaths)
                    {
                        TLKManagerWPF.LoadedTLK existing = tlks.FirstOrDefault(x => string.Equals(x.tlkPath, tlkPath, StringComparison.OrdinalIgnoreCase));
                        if (existing != null)
                        {
                            existing.selectedForLoad = true;
                        }
                        else if (string.Equals(tlkPath, CurrentLoadedFile, StringComparison.OrdinalIgnoreCase))
                        {
                            tlks.Add(new TLKManagerWPF.LoadedTLK(tlkPath, true));
                        }
                    }

                    TLKManagerWPF.ReloadTlks(targetGame, tlks);
                });

                AssetDatabaseWindow.RefreshOpenWindowsTlkData(targetGame);
                string fileName = Path.GetFileName(CurrentLoadedFile);
                _hostedWindow.AssetDbFileUpdateStatus = $"Updated {targetGame} Asset DB TLKs for {fileName}.";
            }
            catch (Exception ex)
            {
                _hostedWindow.AssetDbFileUpdateStatus = $"Failed to update {targetGame} Asset Database TLKs.";
                MessageBox.Show(
                    _hostedWindow,
                    $"Failed to update {targetGame} Asset Database TLKs:\n\n{ex.FlattenException()}",
                    "Update Asset Database",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _hostedWindow.EndBusy();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private void AddSaveToAllLanguageTlksMenuItems(ExportLoaderHostedWindow elhw)
        {
            MenuItem fileMenu = elhw.MainMenu.Items.OfType<MenuItem>()
                                       .FirstOrDefault(menuItem => string.Equals(menuItem.Header?.ToString()?.Replace("_", ""), "File", StringComparison.OrdinalIgnoreCase));
            if (fileMenu is null || fileMenu.Items.OfType<MenuItem>().Any(menuItem => string.Equals(menuItem.Header?.ToString(), SaveToAllLanguageTlksMenuHeader, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var menuItem = new MenuItem
            {
                Header = SaveToAllLanguageTlksMenuHeader,
                ToolTip = "Save the current TLK data to every matching language TLK in the same folder.",
                Command = SaveToAllLanguageTlksCommand
            };

            MenuItem saveAsItem = fileMenu.Items.OfType<MenuItem>()
                                             .FirstOrDefault(item => string.Equals(item.Header?.ToString(), "Save As", StringComparison.OrdinalIgnoreCase));
            int saveAsItemIndex = saveAsItem is not null ? fileMenu.Items.IndexOf(saveAsItem) : -1;
            fileMenu.Items.Insert(saveAsItemIndex >= 0 ? saveAsItemIndex + 1 : fileMenu.Items.Count, menuItem);
        }

        private void AddOpenHighestMountedBaseTlksMenuItem(ExportLoaderHostedWindow elhw)
        {
            MenuItem fileMenu = elhw.MainMenu.Items.OfType<MenuItem>()
                                       .FirstOrDefault(menuItem => string.Equals(menuItem.Header?.ToString()?.Replace("_", ""), "File", StringComparison.OrdinalIgnoreCase));
            if (fileMenu is null || fileMenu.Items.OfType<MenuItem>().Any(menuItem => string.Equals(menuItem.Header?.ToString(), OpenHighestMountedBaseTlksMenuHeader, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var menuItem = new MenuItem
            {
                Header = OpenHighestMountedBaseTlksMenuHeader,
                ToolTip = "Open the highest mounted LE3/ME3 version of each base TLK in tabs."
            };
            menuItem.Click += OpenHighestMountedBaseTlksMenuItem_Click;

            int openItemIndex = fileMenu.Items.OfType<MenuItem>()
                                        .Select((item, index) => new { item, index })
                                        .FirstOrDefault(x => string.Equals(x.item.Header?.ToString(), "Open", StringComparison.OrdinalIgnoreCase))?.index ?? -1;
            fileMenu.Items.Insert(openItemIndex >= 0 ? openItemIndex + 1 : fileMenu.Items.Count, menuItem);
        }

        private void OpenHighestMountedBaseTlksMenuItem_Click(object sender, RoutedEventArgs e)
        {
            OpenHighestMountedBaseTlks();
        }

        private void OpenHighestMountedBaseTlks()
        {
            MEGame game = GetBaseTlkGame();
            if (game is not (MEGame.ME3 or MEGame.LE3))
            {
                MessageBox.Show("Could not find an installed ME3 or LE3 game path.", "Open Base TLKs");
                return;
            }

            CaseInsensitiveDictionary<string> loadedFiles;
            try
            {
                loadedFiles = MELoadedFiles.GetFilesLoadedInGame(game, true, additionalExtensions: [".tlk"]);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not enumerate mounted TLK files for {game}:\n{ex.Message}", "Open Base TLKs");
                return;
            }

            var missingFiles = new List<string>();
            var failedFiles = new List<string>();
            var filesToOpen = new List<string>();
            foreach (string fileName in BaseTlkFileNames)
            {
                if (loadedFiles.TryGetValue(fileName, out string filePath) && File.Exists(filePath))
                {
                    filesToOpen.Add(filePath);
                }
                else
                {
                    missingFiles.Add(fileName);
                }
            }

            if (filesToOpen.Count == 0)
            {
                MessageBox.Show($"Could not find any mounted base TLK files for {game}.", "Open Base TLKs");
                return;
            }

            UnloadExport();
            CurrentLoadedExport = null;

            TLKEditorTab lastOpenedTab = null;
            bool previousSuppressPersistence = _suppressTabPersistence;
            _suppressTabPersistence = true;
            try
            {
                foreach (string filePath in filesToOpen)
                {
                    try
                    {
                        string fullPath = Path.GetFullPath(filePath);
                        TLKEditorTab tab = FindTab(fullPath);
                        if (tab is null)
                        {
                            tab = CreateTab(fullPath);
                            OpenTabs.Add(tab);
                        }

                        lastOpenedTab = tab;
                    }
                    catch (Exception ex)
                    {
                        failedFiles.Add($"{Path.GetFileName(filePath)}: {ex.Message}");
                    }
                }
            }
            finally
            {
                _suppressTabPersistence = previousSuppressPersistence;
            }

            if (lastOpenedTab is not null)
            {
                ActiveTab = lastOpenedTab;
                OnFileLoaded(EventArgs.Empty);
            }

            if (missingFiles.Count > 0 || failedFiles.Count > 0)
            {
                var message = new StringBuilder();
                if (missingFiles.Count > 0)
                {
                    message.AppendLine("These base TLKs were not found:");
                    message.AppendLine(string.Join(Environment.NewLine, missingFiles));
                }

                if (failedFiles.Count > 0)
                {
                    if (message.Length > 0)
                    {
                        message.AppendLine();
                    }

                    message.AppendLine("These TLKs could not be opened:");
                    message.AppendLine(string.Join(Environment.NewLine, failedFiles));
                }

                MessageBox.Show(message.ToString(), "Open Base TLKs");
            }
        }

        private MEGame GetBaseTlkGame()
        {
            MEGame currentGame = CurrentLoadedExport?.FileRef.Game ?? GetCurrentLoadedFileGame();
            if (currentGame is MEGame.ME3 or MEGame.LE3)
            {
                return currentGame;
            }

            if (IsGameInstalled(MEGame.LE3)) return MEGame.LE3;
            if (IsGameInstalled(MEGame.ME3)) return MEGame.ME3;
            return MEGame.Unknown;
        }

        private static bool IsGameInstalled(MEGame game)
        {
            string bioGamePath = MEDirectories.GetBioGamePath(game);
            return !string.IsNullOrWhiteSpace(bioGamePath) && Directory.Exists(bioGamePath);
        }

        /// <summary>
        /// Memory cleanup when this control is unloaded
        /// </summary>
        public override void Dispose()
        {
            Loaded -= TLKEditorExportLoader_Loaded;
            CurrentLoadedExport = null;
            IsFileBackedTlkLoaded = false;
            _currentMe2Me3Me2Me3TalkFile = null;
            _activeTab = null;
            _tabPendingDrag = null;
            _currentSearchMatch = null;
            _cachedMatchCount = null;
            InvalidateLanguageSiblingCache();
            bool previousSuppress = _suppressTabPersistence;
            _suppressTabPersistence = true;
            try
            {
                OpenTabs.ClearEx();
            }
            finally
            {
                _suppressTabPersistence = previousSuppress;
            }
            LoadedStrings?.Clear();
            CleanedStrings?.ClearEx();
            if (popoutXmlBox is not null)
            {
                popoutXmlBox.Text = string.Empty;
            }
            _hostedWindow = null;
        }

        public override void LoadExport(ExportEntry exportEntry)
        {
            _activeTab = null;
            _currentMe2Me3Me2Me3TalkFile = null;
            SetCurrentLoadedFilePath(null);
            SetLoadedFilePath(null);
            var tlkFile = new ME1TalkFile(exportEntry); // Setup object as TalkFile
            LoadedStrings = tlkFile.StringRefs.ToList(); //This is not binded to so reassigning is fine
            RefreshVisibleStrings();
            CurrentLoadedExport = exportEntry;
            SetFileModified(false, false);
            ResetSearchState();
            UpdateSearchStatus();
            UpdateWindowTitle();
        }

        public string CurrentLoadedFile { get; set; }

        public override void UnloadExport()
        {
            if (CurrentLoadedExport == null)
            {
                return;
            }

            CurrentLoadedExport = null;
            if (ActiveTab == null)
            {
                LoadedStrings = null;
                _suppressInlineEditEvents = true;
                CleanedStrings.ClearEx();
                _suppressInlineEditEvents = false;
                ResetSearchState();
                UpdateSearchStatus();
            }

            SetFileModified(false, updateActiveTab: false);
        }

        public bool HasTLKLoaded() => CurrentLoadedFile != null || CurrentLoadedExport != null;

        private void DisplayedString_ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_suppressSearchSelectionReset)
            {
                ResetSearchState();
            }

            OnPropertyChanged(nameof(StringSelected)); //Propogate this change
        }

        public int DlgStringID(int curID) //Dialog tlkstring id
        {
            return TryPromptStringID(curID, null, out int newID) ? newID : curID;
        }

        private bool TryPromptStringID(int initialID, TLKStringRef excludeItem, out int newID)
        {
            while (true)
            {
                var inst = new PromptDialog("Set new string ID", "TLK Editor", initialID.ToString(), true)
                {
                    Owner = Window.GetWindow(this)
                };
                //center to parent
                if (inst.ShowDialog() == true)
                {
                    if (int.TryParse(inst.ResponseText?.Trim(), out int newIDInt) &&
                        newIDInt > 0) //test result is an acceptable input
                    {
                        bool isUnchangedExisting = excludeItem is not null && newIDInt == excludeItem.StringID;
                        if (!isUnchangedExisting && LoadedStrings?.Any(x => !ReferenceEquals(x, excludeItem) && x.StringID == newIDInt) == true)
                        {
                            MessageBox.Show($"String ID must be unique.\n{newIDInt} is currently in use in this TLK.");
                            continue;
                        }

                        newID = newIDInt;
                        return true;
                    }

                    MessageBox.Show("String ID must be a positive integer");
                }
                else
                {
                    newID = initialID;
                    return false; //cancel
                }
            }
        }

        private void AddString()
        {
            if (LoadedStrings is null)
            {
                return;
            }

            if (!TryGetNextAvailableStringId(100, out int suggestedId) && !TryGetNextAvailableStringId(1, out suggestedId))
            {
                MessageBox.Show("No available positive TLK String IDs remain.", "TLK Editor");
                return;
            }

            if (!TryPromptStringID(suggestedId, null, out int newId))
            {
                return;
            }

            var blankstringref = new TLKStringRef(newId, "New Blank Line", 1);
            LoadedStrings.Add(blankstringref);
            CleanedStrings.Add(blankstringref);
            ResetSearchState();
            UpdateSearchStatus();
            FocusString(blankstringref, 1);
            SetFileModified(true);
        }

        private void AddStringRange()
        {
            if (LoadedStrings is null)
            {
                return;
            }

            // Get set of existing string IDs for efficient duplicate checking
            var existingIDs = LoadedStrings.Select(x => x.StringID).ToHashSet();

            // Show dialog
            var dialog = new AddStringRangeDialog(existingIDs)
            {
                Owner = Window.GetWindow(this)
            };

            if (dialog.ShowDialog() == true)
            {
                int startID = dialog.StartStringID;
                int endID = dialog.EndStringID;

                // Add strings in the range
                var newStrings = new List<TLKStringRef>((int)((long)endID - startID + 1));
                for (long id = startID; id <= endID; id++)
                {
                    var blankstringref = new TLKStringRef((int)id, "", 1);
                    newStrings.Add(blankstringref);
                }

                // Add all strings at once for better performance
                LoadedStrings.AddRange(newStrings);
                CleanedStrings.AddRange(newStrings);
                ResetSearchState();
                UpdateSearchStatus();

                // Select the first added string
                FocusString(newStrings[0], 1);

                SetFileModified(true);
            }
        }

        private void ExportToXml()
        {
            if (!CommitPendingInlineEdits())
            {
                return;
            }

            var fnameBase = CurrentLoadedExport?.ObjectName.Name;
            if (fnameBase == null && CurrentLoadedFile != null) fnameBase = Path.GetFileNameWithoutExtension(CurrentLoadedFile);
            if (fnameBase == null) fnameBase = "TalkFile";
            var saveFileDialog = new SaveFileDialog
            {
                Filter = "XML Files (*.xml)|*.xml",
                FileName = fnameBase + ".xml"
            };
            if (DirectoryMemory.ShowDialog(saveFileDialog) == true)
            {
                try
                {
                    NormalizeLoadedStrings();
                    if (CurrentLoadedExport != null)
                    {
                        ME1TalkFile.SaveToXML(saveFileDialog.FileName, CurrentLoadedExport.ObjectName.Instanced, LoadedStrings);
                    }
                    else if (_currentMe2Me3Me2Me3TalkFile is not null)
                    {
                        if (FileModified)
                        {
                            using MemoryStream stream = ME2ME3HuffmanCompression.SaveToTlkStream(LoadedStrings);
                            stream.SeekBegin();
                            var exportTalkFile = new ME2ME3TalkFile(stream, CurrentLoadedFile);
                            exportTalkFile.SaveToXML(saveFileDialog.FileName);
                        }
                        else
                        {
                            _currentMe2Me3Me2Me3TalkFile.SaveToXML(saveFileDialog.FileName);
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to export XML:\n\n{ex.Message}", "Export XML", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ImportFromXml()
        {
            var openFileDialog = new OpenFileDialog
            {
                Multiselect = false,
                Filter = "XML Files (*.xml)|*.xml",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(openFileDialog) == true)
            {
                try
                {
                    if (CurrentLoadedExport is not null)
                    {
                        var compressor = new HuffmanCompression();
                        compressor.LoadInputData(openFileDialog.FileName);
                        compressor.SerializeTalkfileToExport(CurrentLoadedExport);
                        LoadExport(CurrentLoadedExport);
                    }
                    else if (_currentMe2Me3Me2Me3TalkFile is not null)
                    {
                        ME2ME3HuffmanCompression compressor = new();
                        compressor.LoadInputData(openFileDialog.FileName);
                        using MemoryStream stream = compressor.SaveToStream();
                        stream.SeekBegin();
                        _currentMe2Me3Me2Me3TalkFile.LoadTlkDataFromStream(stream);
                        RefreshME2ME3TLK();
                        ResetSearchState();
                        UpdateSearchStatus();
                        SetFileModified(true); //this is not always technically true, but we'll assume it is
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to import XML:\n\n{ex.Message}", "Import XML", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ViewAsXml()
        {
            if (!xmlUp)
            {
                if (!CommitPendingInlineEdits())
                {
                    return;
                }

                string xmlString = "";
                try
                {
                    NormalizeLoadedStrings();
                    if (CurrentLoadedExport is not null)
                    {
                        xmlString = ME1TalkFile.TLKtoXmlstring(CurrentLoadedExport.InstancedFullPath, LoadedStrings);
                    }
                    else if (_currentMe2Me3Me2Me3TalkFile is not null)
                    {
                        if (FileModified)
                        {
                            using MemoryStream stream = ME2ME3HuffmanCompression.SaveToTlkStream(LoadedStrings);
                            stream.SeekBegin();
                            var previewTalkFile = new ME2ME3TalkFile(stream, CurrentLoadedFile);
                            xmlString = previewTalkFile.WriteXMLString();
                        }
                        else
                        {
                            xmlString = _currentMe2Me3Me2Me3TalkFile.WriteXMLString();
                        }
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to generate XML preview:\n\n{ex.Message}", "View as XML", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                popoutXmlBox.Text = xmlString;

                popupDlg.Height = ActualHeight;
                popupDlg.Width = ActualWidth;
                popupDlg.IsOpen = true;
                xmlUp = true;
            }
        }

        private async void Evt_CloseXML(object sender, EventArgs e)
        {
            if (popoutXmlBox is not null)
            {
                popoutXmlBox.Text = string.Empty;
            }
            await System.Threading.Tasks.Task.Delay(100);
            xmlUp = false;
        }

        private void SetNewID(TLKStringRef target = null)
        {
            var selectedItem = target ?? GetActiveString();
            if (StringIsSelected(selectedItem))
            {
                if (TryPromptStringID(selectedItem.StringID, selectedItem, out int stringRefNewID)
                    && selectedItem.StringID != stringRefNewID)
                {
                    selectedItem.StringID = stringRefNewID;
                    ResetSearchState();
                    UpdateSearchStatus();
                    SetFileModified(true);
                }
            }
        }

        private void Evt_KeyUp(object sender, KeyEventArgs k)
        {
            if (k.Key == Key.Return)
            {
                Search(_searchById);
            }
        }

        private void SearchId()
        {
            _searchById = true;
            Search(searchById: true);
        }

        private void SearchText()
        {
            _searchById = false;
            Search(searchById: false);
        }

        private void Search(bool searchById)
        {
            string searchTerm = boxSearch.Text.Trim();
            if (searchTerm.Length == 0 || CleanedStrings.Count == 0)
            {
                return;
            }

            int searchId = 0;
            if (searchById && !int.TryParse(searchTerm, out searchId))
            {
                SystemSounds.Beep.Play();
                return;
            }

            int pos = IndexOfReference(CleanedStrings, GetActiveString());
            pos += 1; //search this and 1 forward
            for (int i = 0; i < CleanedStrings.Count; i++)
            {
                int curIndex = (i + pos) % CleanedStrings.Count;
                TLKStringRef node = CleanedStrings[curIndex];

                int matchStart = searchById
                    ? (node.StringID == searchId ? 0 : -1)
                    : node.Data?.IndexOf(searchTerm, StringComparison.OrdinalIgnoreCase) ?? -1;
                if (matchStart >= 0)
                {
                    ResetSearchState();
                    FocusSearchMatch(new TlkSearchMatch(curIndex, node, searchById ? 0 : 1, matchStart,
                        searchById ? node.StringID.ToString().Length : searchTerm.Length));
                    return;
                }
            }
            //Not found
            SystemSounds.Beep.Play();
        }

        public override void LoadFile(string filepath)
        {
            UnloadExport();
            CurrentLoadedExport = null;
            filepath = Path.GetFullPath(filepath);

            var existingTab = FindTab(filepath);
            if (existingTab is null)
            {
                existingTab = CreateTab(filepath);
                OpenTabs.Add(existingTab);
            }

            ActiveTab = existingTab;
            OnFileLoaded(EventArgs.Empty);
        }

        private void RefreshME2ME3TLK()
        {
            LoadedStrings = _currentMe2Me3Me2Me3TalkFile.StringRefs.ToList(); //This is not bound to so reassigning is fine
            if (ActiveTab is not null)
            {
                ActiveTab.TalkFile = _currentMe2Me3Me2Me3TalkFile;
                ActiveTab.LoadedStrings = LoadedStrings;
            }

            RefreshVisibleStrings();
        }

        public void LoadFileFromStream(Stream stream, string source)
        {
            UnloadExport();
            if (_activeTab is not null)
            {
                _activeTab.TalkFile = _currentMe2Me3Me2Me3TalkFile;
                _activeTab.LoadedStrings = LoadedStrings;
                _activeTab.IsModified = FileModified;
                _activeTab = null;
                OnPropertyChanged(nameof(ActiveTab));
            }
            SetCurrentLoadedFilePath(null);
            SetLoadedFilePath(null);
            _currentMe2Me3Me2Me3TalkFile = new ME2ME3TalkFile(stream, source);

            // Need way to load a file without having it show up in the recents

            RefreshME2ME3TLK();
            SetFileModified(false, false);
            ResetSearchState();
            UpdateSearchStatus();
            UpdateWindowTitle();
        }

        public override bool CanLoadFile()
        {
            //this doesn't do any background threading so we can always load files
            return true;
        }

        internal override void OpenFile()
        {
            var d = new OpenFileDialog
            {
                Title = "Open TLK file",
                Filter = "ME2/ME3/LE2/LE3 Talk Files|*.tlk",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(d) == true)
            {
#if !DEBUG
                try
                {
#endif
                LoadFile(d.FileName);
#if !DEBUG
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Unable to open file:\n" + ex.Message);
                }
#endif
            }
        }

        public override void Save()
        {
            TrySave();
        }

        private bool TrySave()
        {
            if (!CommitPendingInlineEdits())
            {
                return false;
            }

            if (CurrentLoadedExport != null)
            {
                if (FileModified)
                {
                    CommitTLK(null);
                    if (FileModified)
                    {
                        return false;
                    }
                }

                string destination = PackageSaveService.ChooseSavePath(CurrentLoadedExport.FileRef, Window.GetWindow(this));
                if (destination == null) return false;
                if (!CurrentLoadedExport.FileRef.TrySave(destination)) return false;
                RefreshLoadedTlksAfterSave(CurrentLoadedExport.FileRef.Game, destination, CurrentLoadedExport.UIndex);
                return true;
            }

            if (_currentMe2Me3Me2Me3TalkFile is not null)
            {
                if (string.IsNullOrWhiteSpace(CurrentLoadedFile))
                {
                    MessageBox.Show("Cannot save TLK File loaded from an SFAR. Use the Save As option to save your changes to a new file.");
                    return false;
                }

                try
                {
                    NormalizeLoadedStrings();
                    ME2ME3HuffmanCompression.SaveToTlkFile(CurrentLoadedFile, LoadedStrings);
                    _currentMe2Me3Me2Me3TalkFile = new ME2ME3TalkFile(CurrentLoadedFile);
                    RefreshME2ME3TLK();
                    SetFileModified(false); //you can only commit to file, not to export and then file in file mode.
                    InvalidateLanguageSiblingCache();
                    RefreshLoadedTlksAfterSave(GetCurrentLoadedFileGame(), CurrentLoadedFile);
                    return true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Failed to save TLK file:\n\n{ex.Message}", "Save TLK", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }

            return false;
        }

        private bool TrySaveTab(TLKEditorTab tab)
        {
            if (tab is null || string.IsNullOrWhiteSpace(tab.FilePath))
            {
                return false;
            }

            try
            {
                List<TLKStringRef> tabStrings = tab.LoadedStrings ?? [];
                NormalizeStrings(tabStrings);
                ME2ME3HuffmanCompression.SaveToTlkFile(tab.FilePath, tabStrings);
                tab.TalkFile = new ME2ME3TalkFile(tab.FilePath);
                tab.LoadedStrings = tab.TalkFile.StringRefs.ToList();
                tab.IsModified = false;
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to save {tab.DisplayName}:\n\n{ex.Message}", "Save TLK", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        private bool CanSaveCurrentTlkToAllLanguageTlks()
        {
            return CurrentLoadedExport is null
                   && _currentMe2Me3Me2Me3TalkFile is not null
                   && !string.IsNullOrWhiteSpace(CurrentLoadedFile)
                   && HasLanguageSiblingTlkFiles(CurrentLoadedFile);
        }

        private bool HasLanguageSiblingTlkFiles(string tlkPath)
        {
            long now = Stopwatch.GetTimestamp();
            if (string.Equals(_cachedLanguageSiblingPath, tlkPath, StringComparison.OrdinalIgnoreCase)
                && now - _cachedLanguageSiblingTimestamp < LanguageSiblingCacheTtlTicks)
            {
                return _cachedHasLanguageSiblings;
            }

            bool hasSiblings = File.Exists(tlkPath) && HasLanguageSiblingTlkFilesOnDisk(tlkPath);
            _cachedLanguageSiblingPath = tlkPath;
            _cachedHasLanguageSiblings = hasSiblings;
            _cachedLanguageSiblingTimestamp = now;
            return hasSiblings;
        }

        private static bool HasLanguageSiblingTlkFilesOnDisk(string tlkPath)
        {
            if (!TryGetLanguageTlkFileParts(tlkPath, out string directory, out string fileNamePrefix))
            {
                return false;
            }

            try
            {
                int matchCount = 0;
                foreach (string filePath in Directory.EnumerateFiles(directory, "*.tlk"))
                {
                    Match match = LanguageTlkFileNamePattern.Match(Path.GetFileName(filePath));
                    if (match.Success && string.Equals(match.Groups["prefix"].Value, fileNamePrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (++matchCount > 1)
                        {
                            return true;
                        }
                    }
                }
            }
            catch
            {
            }

            return false;
        }

        private void SaveCurrentTlkToAllLanguageTlks()
        {
            if (CurrentLoadedExport is not null || _currentMe2Me3Me2Me3TalkFile is null || string.IsNullOrWhiteSpace(CurrentLoadedFile))
            {
                MessageBox.Show("This option is only available for TLK files loaded from disk.", "Save to all TLK languages", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            List<string> languageTlks = GetLanguageSiblingTlkFiles(CurrentLoadedFile);
            if (languageTlks.Count <= 1)
            {
                MessageBox.Show("No matching language TLK files were found in the current TLK folder.", "Save to all TLK languages", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!CommitPendingInlineEdits())
            {
                return;
            }

            NormalizeLoadedStrings();

            List<TLKStringRef> stringsToSave = CloneTlkStrings(LoadedStrings);
            var savedFiles = new List<string>(languageTlks.Count);
            var failedFiles = new List<string>();
            byte[] compressedBytes;
            using (MemoryStream compressedStream = ME2ME3HuffmanCompression.SaveToTlkStream(stringsToSave))
            {
                compressedBytes = compressedStream.ToArray();
            }

            foreach (string languageTlk in languageTlks)
            {
                try
                {
                    File.WriteAllBytes(languageTlk, compressedBytes);
                    savedFiles.Add(languageTlk);
                }
                catch (Exception ex)
                {
                    failedFiles.Add($"{Path.GetFileName(languageTlk)}: {ex.Message}");
                }
            }

            InvalidateLanguageSiblingCache();
            RefreshOpenTabsAfterLanguageTlkSave(savedFiles, stringsToSave, compressedBytes);

            if (savedFiles.Count > 0)
            {
                MEGame currentGame = GetCurrentLoadedFileGame();
                RefreshLoadedTlksAfterSave(currentGame, CurrentLoadedFile);
            }

            if (failedFiles.Count > 0)
            {
                MessageBox.Show(
                    $"Saved {savedFiles.Count} TLK files, but these files failed:\n\n{string.Join(Environment.NewLine, failedFiles)}",
                    "Save to all TLK languages",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private static List<string> GetLanguageSiblingTlkFiles(string tlkPath)
        {
            if (!TryGetLanguageTlkFileParts(tlkPath, out string directory, out string fileNamePrefix))
            {
                return [];
            }

            try
            {
                return Directory.EnumerateFiles(directory, "*.tlk")
                                .Where(filePath =>
                                {
                                    Match match = LanguageTlkFileNamePattern.Match(Path.GetFileName(filePath));
                                    return match.Success && string.Equals(match.Groups["prefix"].Value, fileNamePrefix, StringComparison.OrdinalIgnoreCase);
                                })
                                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                                .ToList();
            }
            catch
            {
                return [];
            }
        }

        private static bool TryGetLanguageTlkFileParts(string tlkPath, out string directory, out string fileNamePrefix)
        {
            directory = Path.GetDirectoryName(tlkPath);
            Match match = LanguageTlkFileNamePattern.Match(Path.GetFileName(tlkPath));
            if (string.IsNullOrWhiteSpace(directory) || !match.Success)
            {
                fileNamePrefix = null;
                return false;
            }

            fileNamePrefix = match.Groups["prefix"].Value;
            return true;
        }

        private void RefreshOpenTabsAfterLanguageTlkSave(List<string> savedFiles, List<TLKStringRef> savedStrings, byte[] compressedBytes)
        {
            var savedFileSet = new HashSet<string>(savedFiles, StringComparer.OrdinalIgnoreCase);
            foreach (TLKEditorTab tab in OpenTabs.Where(tab => savedFileSet.Contains(tab.FilePath)))
            {
                using var stream = new MemoryStream(compressedBytes, writable: false);
                var talkFile = new ME2ME3TalkFile(stream, tab.FilePath)
                {
                    FilePath = tab.FilePath,
                    FileName = Path.GetFileNameWithoutExtension(tab.FilePath),
                    Localization = tab.FilePath.GetUnrealLocalization()
                };
                tab.TalkFile = talkFile;
                tab.LoadedStrings = CloneTlkStrings(savedStrings);
                tab.IsModified = false;
            }

            if (ActiveTab is not null && savedFileSet.Contains(ActiveTab.FilePath))
            {
                _currentMe2Me3Me2Me3TalkFile = ActiveTab.TalkFile;
                LoadedStrings = ActiveTab.LoadedStrings;
                RefreshVisibleStrings();
                SetFileModified(false);
                _hostedWindow?.RefreshLastSavedText();
            }
        }

        private static List<TLKStringRef> CloneTlkStrings(IEnumerable<TLKStringRef> strings)
        {
            return strings?.Select(stringRef => new TLKStringRef(stringRef.StringID, stringRef.Data, stringRef.Flags)).ToList() ?? [];
        }

        private void RefreshLoadedTlksAfterSave(MEGame game, string tlkPath, int exportNumber = 0)
        {
            if (game == MEGame.Unknown)
            {
                return;
            }

            try
            {
                List<TLKManagerWPF.LoadedTLK> tlks = TLKManagerWPF.AutoFindTlks(game, tlkPath, exportNumber);
                TLKManagerWPF.ReloadTlks(game, tlks);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"TLK was saved, but refreshing loaded TLKs failed:\n{ex.Message}", "TLK Refresh Error");
            }
        }

        private MEGame GetCurrentLoadedFileGame()
        {
            if (string.IsNullOrEmpty(CurrentLoadedFile))
            {
                return MEGame.Unknown;
            }

            if (ME2TalkFiles.LoadedTlks.Any(x => string.Equals(x.FilePath, CurrentLoadedFile, StringComparison.OrdinalIgnoreCase))) return MEGame.ME2;
            if (ME3TalkFiles.LoadedTlks.Any(x => string.Equals(x.FilePath, CurrentLoadedFile, StringComparison.OrdinalIgnoreCase))) return MEGame.ME3;
            if (LE2TalkFiles.LoadedTlks.Any(x => string.Equals(x.FilePath, CurrentLoadedFile, StringComparison.OrdinalIgnoreCase))) return MEGame.LE2;
            if (LE3TalkFiles.LoadedTlks.Any(x => string.Equals(x.FilePath, CurrentLoadedFile, StringComparison.OrdinalIgnoreCase))) return MEGame.LE3;

            string fullPath = Path.GetFullPath(CurrentLoadedFile);
            if (IsUnderDirectory(fullPath, ME2Directory.BioGamePath)) return MEGame.ME2;
            if (IsUnderDirectory(fullPath, ME3Directory.BioGamePath)) return MEGame.ME3;
            if (IsUnderDirectory(fullPath, LE2Directory.BioGamePath)) return MEGame.LE2;
            if (IsUnderDirectory(fullPath, LE3Directory.BioGamePath)) return MEGame.LE3;

            return MEGame.Unknown;
        }

        private static bool IsUnderDirectory(string path, string directory)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory))
            {
                return false;
            }

            string normalizedPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normalizedDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return normalizedPath.StartsWith(normalizedDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(normalizedPath, normalizedDirectory, StringComparison.OrdinalIgnoreCase);
        }

        public override void SaveAs()
        {
            TrySaveAs();
        }

        private bool TrySaveAs()
        {
            if (!CommitPendingInlineEdits())
            {
                return false;
            }

            if (CurrentLoadedExport != null)
            {
                SaveFileDialog d = new() { Filter = $"*{Path.GetExtension(CurrentLoadedExport.FileRef.FilePath)}|*{Path.GetExtension(CurrentLoadedExport.FileRef.FilePath)}" };
                if (DirectoryMemory.ShowDialog(d) == true)
                {
                    if (FileModified)
                    {
                        CommitTLK(null);
                        if (FileModified)
                        {
                            return false;
                        }
                    }

                    if (CurrentLoadedExport.FileRef.SaveWithMountWarning(Window.GetWindow(this), d.FileName))
                    {
                        RefreshLoadedTlksAfterSave(CurrentLoadedExport.FileRef.Game, d.FileName, CurrentLoadedExport.UIndex);
                        return true;
                    }
                }

                return false;
            }

            if (_currentMe2Me3Me2Me3TalkFile is not null)
            {
                SaveFileDialog d = new() { Filter = "ME2/ME3/LE2/LE3 talk files|*.tlk" };
                if (DirectoryMemory.ShowDialog(d) == true)
                {
                    try
                    {
                        string savedPath = Path.GetFullPath(d.FileName);
                        NormalizeLoadedStrings();
                        ME2ME3HuffmanCompression.SaveToTlkFile(savedPath, LoadedStrings);

                        TLKEditorTab duplicateTab = OpenTabs.FirstOrDefault(tab =>
                            !ReferenceEquals(tab, ActiveTab)
                            && string.Equals(tab.FilePath, savedPath, StringComparison.OrdinalIgnoreCase));
                        if (duplicateTab is not null)
                        {
                            OpenTabs.Remove(duplicateTab);
                        }

                        var reloadedTalkFile = new ME2ME3TalkFile(savedPath);
                        if (ActiveTab is not null)
                        {
                            ActiveTab.FilePath = savedPath;
                            SetCurrentLoadedFilePath(savedPath);
                            SetLoadedFilePath(savedPath);
                            _currentMe2Me3Me2Me3TalkFile = reloadedTalkFile;
                            RefreshME2ME3TLK();
                            SetFileModified(false);
                        }
                        else
                        {
                            var newTab = new TLKEditorTab(savedPath, reloadedTalkFile);
                            OpenTabs.Add(newTab);
                            ActiveTab = newTab;
                            SetFileModified(false);
                        }

                        PersistOpenTabs();
                        UpdateWindowTitle();
                        InvalidateLanguageSiblingCache();
                        RefreshLoadedTlksAfterSave(GetCurrentLoadedFileGame(), savedPath);
                        OnFileLoaded(EventArgs.Empty);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Failed to save TLK file:\n\n{ex.Message}", "Save TLK As", MessageBoxButton.OK, MessageBoxImage.Error);
                        return false;
                    }
                }
            }

            return false;
        }

        public override bool CanSave() => CurrentLoadedExport is not null || _currentMe2Me3Me2Me3TalkFile is not null;

        public override string Toolname => "TLKEditor";

        internal override bool CanLoadFileExtension(string extension)
        {
            return string.Equals(extension, ".tlk", StringComparison.OrdinalIgnoreCase);
        }

        private void InlineEditor_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TLKStringRef item })
            {
                FocusString(item, 1);
            }
        }

        private void StringIdTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox textBox && textBox.DataContext is TLKStringRef item)
            {
                FocusString(item, 0);
                textBox.Tag = new EditingIdState(item, item.StringID);
                textBox.SelectAll();
            }
        }

        private TLKStringRef GetActiveString()
        {
            if (DisplayedString_ListBox?.CurrentCell.Item is TLKStringRef currentItem)
            {
                return currentItem;
            }

            return DisplayedString_ListBox?.SelectedItem as TLKStringRef;
        }

        private void DisplayedString_ListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source
                || FindAncestor<DataGridRow>(source)?.Item is not TLKStringRef item)
            {
                return;
            }

            var column = FindAncestor<DataGridCell>(source)?.Column ?? DisplayedString_ListBox.CurrentCell.Column;
            int columnIndex = column is null ? 0 : DisplayedString_ListBox.Columns.IndexOf(column);
            FocusString(item, columnIndex);
        }

        private void FocusString(TLKStringRef item, int columnIndex)
        {
            if (DisplayedString_ListBox == null || item == null || DisplayedString_ListBox.Columns.Count == 0)
            {
                return;
            }

            columnIndex = Math.Clamp(columnIndex, 0, DisplayedString_ListBox.Columns.Count - 1);
            var cellInfo = new DataGridCellInfo(item, DisplayedString_ListBox.Columns[columnIndex]);
            if (!_suppressSearchSelectionReset
                && (!ReferenceEquals(DisplayedString_ListBox.CurrentCell.Item, item)
                    || DisplayedString_ListBox.CurrentCell.Column != cellInfo.Column))
            {
                ResetSearchState();
            }

            DisplayedString_ListBox.CurrentCell = cellInfo;
            DisplayedString_ListBox.SelectedItem = item;
            DisplayedString_ListBox.ScrollIntoView(item, DisplayedString_ListBox.Columns[columnIndex]);
        }

        private void StringDataTextBox_SourceUpdated(object sender, DataTransferEventArgs e)
        {
            if (_suppressInlineEditEvents)
            {
                return;
            }

            SetFileModified(true);
            _cachedMatchCount = null;
            if (_currentSearchMatch is { } activeMatch
                && sender is FrameworkElement { DataContext: TLKStringRef editedItem }
                && ReferenceEquals(activeMatch.Item, editedItem))
            {
                _currentSearchMatch = null;
                _currentSearchMatchWasReplaced = false;
            }

            if (IsFindReplaceVisible)
            {
                UpdateSearchStatus();
            }
        }

        private bool CommitPendingInlineEdits()
        {
            if (Keyboard.FocusedElement is TextBox { Name: "IdColumnEditor" } idTextBox)
            {
                return CommitStringIdEdit(idTextBox);
            }

            return true;
        }

        private void StringIdTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            e.Handled = e.Text.Any(c => !char.IsDigit(c));
        }

        private void StringIdTextBox_OnPasting(object sender, DataObjectPastingEventArgs e)
        {
            if (!e.SourceDataObject.GetDataPresent(DataFormats.Text))
            {
                e.CancelCommand();
                return;
            }

            if (e.SourceDataObject.GetData(DataFormats.Text) is not string pastedText || pastedText.Any(c => !char.IsDigit(c)))
            {
                e.CancelCommand();
            }
        }

        private void StringIdTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox textBox)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                if (CommitStringIdEdit(textBox))
                {
                    textBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ResetStringIdText(textBox);
                e.Handled = true;
            }
        }

        private void StringIdTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox textBox)
            {
                CommitStringIdEdit(textBox);
            }
        }

        private bool CommitStringIdEdit(TextBox textBox)
        {
            if (_suppressInlineEditEvents || _committingStringIdEdit || textBox.DataContext is not TLKStringRef item)
            {
                return true;
            }

            _committingStringIdEdit = true;
            try
            {
                int originalId = textBox.Tag is EditingIdState state && ReferenceEquals(state.Item, item)
                    ? state.OriginalId
                    : item.StringID;
                string proposedText = textBox.Text.Trim();

                if (string.IsNullOrEmpty(proposedText) || !int.TryParse(proposedText, out int newId) || newId <= 0)
                {
                    MessageBox.Show("String ID must be a positive integer");
                    ResetStringIdText(textBox, originalId);
                    return false;
                }

                if (newId == originalId)
                {
                    textBox.Tag = new EditingIdState(item, item.StringID);
                    textBox.Text = item.StringID.ToString();
                    return true;
                }

                if (LoadedStrings?.Any(x => !ReferenceEquals(x, item) && x.StringID == newId) == true)
                {
                    MessageBox.Show($"String ID must be unique.\n{newId} is currently in use in this TLK.");
                    ResetStringIdText(textBox, originalId);
                    return false;
                }

                item.StringID = newId;
                SetFileModified(true);
                ResetSearchState();
                if (IsFindReplaceVisible)
                {
                    UpdateSearchStatus();
                }

                textBox.Tag = new EditingIdState(item, item.StringID);
                textBox.Text = item.StringID.ToString();
                return true;
            }
            finally
            {
                _committingStringIdEdit = false;
            }
        }

        private void ResetStringIdText(TextBox textBox, int? originalId = null)
        {
            int resetId = originalId
                ?? (textBox.Tag is EditingIdState state && ReferenceEquals(state.Item, textBox.DataContext)
                    ? state.OriginalId
                    : (textBox.DataContext as TLKStringRef)?.StringID ?? 0);
            textBox.Text = resetId > 0 ? resetId.ToString() : string.Empty;
        }

        private void NormalizeLoadedStrings()
        {
            NormalizeStrings(LoadedStrings);
        }

        private static void NormalizeStrings(List<TLKStringRef> strings)
        {
            if (strings == null)
            {
                return;
            }

            foreach (TLKStringRef stringRef in strings)
            {
                if (stringRef.Data is not null)
                {
                    stringRef.Data = stringRef.Data.Replace("\r\n", "\n");
                }
            }
        }

        private void CloneLineMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (LoadedStrings is null || GetContextMenuString(sender) is not TLKStringRef sourceString)
            {
                return;
            }

            int maxAllowedClones = Math.Min(MaxCloneCount, int.MaxValue - sourceString.StringID);
            if (maxAllowedClones <= 0)
            {
                MessageBox.Show("Cannot clone line because its TLK ID is already at the maximum allowed value.", "Clone TLK Line");
                return;
            }

            string response = PromptDialog.Prompt(
                this,
                "How many copies of this TLK line should be created?",
                "Clone TLK Line",
                "1",
                selectText: true,
                validator: text => int.TryParse(text, out int count) && count > 0 && count <= maxAllowedClones
                    ? (true, null)
                    : (false, $"Enter an integer between 1 and {maxAllowedClones}."));

            if (response is null || !int.TryParse(response, out int cloneCount) || cloneCount <= 0 || cloneCount > maxAllowedClones)
            {
                return;
            }

            HashSet<int> clonedIds = Enumerable.Range(1, cloneCount)
                                               .Select(i => sourceString.StringID + i)
                                               .ToHashSet();

            int? conflictingId = LoadedStrings.Where(x => !ReferenceEquals(x, sourceString))
                                              .Select(x => (int?)x.StringID)
                                              .FirstOrDefault(id => id.HasValue && clonedIds.Contains(id.Value));
            if (conflictingId.HasValue)
            {
                MessageBox.Show($"Cannot clone line because TLK ID {conflictingId.Value} already exists.", "Clone TLK Line");
                return;
            }

            int loadedInsertIndex = IndexOfReference(LoadedStrings, sourceString);
            int cleanedInsertIndex = IndexOfReference(CleanedStrings, sourceString);
            if (loadedInsertIndex < 0 || cleanedInsertIndex < 0)
            {
                return;
            }

            var clones = new List<TLKStringRef>(cloneCount);
            for (int i = 1; i <= cloneCount; i++)
            {
                clones.Add(new TLKStringRef(sourceString.StringID + i, sourceString.Data, sourceString.Flags));
            }

            LoadedStrings.InsertRange(loadedInsertIndex + 1, clones);
            CleanedStrings.InsertRange(cleanedInsertIndex + 1, clones);

            ResetSearchState();
            UpdateSearchStatus();
            FocusString(clones[0], 1);
            SetFileModified(true);
        }

        private void CloseTabButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: TLKEditorTab tab })
            {
                TryCloseTab(tab);
                e.Handled = true;
            }
        }

        private void CloseViewAsXml(object sender, RoutedEventArgs e)
        {
            if (popupDlg is not null)
            {
                popupDlg.IsOpen = false;
            }
            Evt_CloseXML(sender, e);
        }

        private void ShowFindReplace()
        {
            if (!HasTLKLoaded())
            {
                return;
            }

            IsFindReplaceVisible = true;
            if (Keyboard.FocusedElement is TextBox { DataContext: TLKStringRef, SelectedText.Length: > 0 } textBox)
            {
                FindText = textBox.SelectedText;
            }
            else
            {
                UpdateSearchStatus();
            }

            Dispatcher.InvokeAsync(() =>
            {
                FindTextBox.Focus();
                FindTextBox.SelectAll();
            });
        }

        private void CloseFindReplace()
        {
            IsFindReplaceVisible = false;
            DisplayedString_ListBox?.Focus();
        }

        private void FindNext()
        {
            FindNextInternal(searchBackward: false);
        }

        private void FindPrevious()
        {
            FindNextInternal(searchBackward: true);
        }

        private readonly struct TlkSearchQuery
        {
            public readonly string Pattern;
            public readonly Regex Regex;
            public readonly StringComparison Comparison;
            public readonly bool UseLiteralFastPath;
            public readonly bool CanMatchIdColumn;

            public TlkSearchQuery(string pattern, Regex regex, StringComparison comparison, bool useLiteralFastPath)
            {
                Pattern = pattern;
                Regex = regex;
                Comparison = comparison;
                UseLiteralFastPath = useLiteralFastPath;
                CanMatchIdColumn = !useLiteralFastPath || IsAllAsciiDigits(pattern);
            }

            private static bool IsAllAsciiDigits(string text)
            {
                if (string.IsNullOrEmpty(text))
                {
                    return false;
                }

                foreach (char c in text)
                {
                    if (c is < '0' or > '9')
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        private bool FindNextInternal(bool searchBackward)
        {
            if (!TryCreateSearchQuery(out var query, updateStatusOnError: true))
            {
                return false;
            }

            if (CleanedStrings.Count == 0)
            {
                SearchStatusText = "No TLK strings loaded.";
                return false;
            }

            TlkSearchMatch? match;
            try
            {
                match = searchBackward ? FindPreviousMatch(in query) : FindNextMatch(in query);
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Search timed out (regular expression is too complex).";
                return false;
            }

            if (match is null)
            {
                SearchStatusText = "Text not found in current TLK.";
                return false;
            }

            ApplySearchMatch(match.Value);
            SearchStatusText = BuildMatchCountText(in query);
            return true;
        }

        private TlkSearchMatch? FindNextMatch(in TlkSearchQuery query)
        {
            int startRow;
            int startCol;
            int startChar;

            if (HasReusableCurrentMatch())
            {
                TlkSearchMatch cur = _currentSearchMatch!.Value;
                startRow = Math.Clamp(cur.RowIndex, 0, CleanedStrings.Count - 1);
                startCol = cur.ColumnIndex;
                startChar = cur.StartIndex + (_currentSearchMatchWasReplaced ? cur.Length : Math.Max(cur.Length, 1));
            }
            else
            {
                var startLocation = GetSearchStartLocation();
                startRow = Math.Clamp(startLocation.RowIndex, 0, CleanedStrings.Count - 1);
                startCol = startLocation.ColumnIndex;
                startChar = startLocation.StartIndex;
            }

            TlkSearchMatch? match = FindForwardFrom(in query, startRow, startCol, startChar);
            if (match is not null)
            {
                return match;
            }

            return FindWrapAround ? FindForwardFrom(in query, 0, 0, 0) : null;
        }

        private TlkSearchMatch? FindForwardFrom(in TlkSearchQuery query, int startRow, int startCol, int startChar)
        {
            Span<char> idBuf = stackalloc char[16];
            for (int row = startRow; row < CleanedStrings.Count; row++)
            {
                TLKStringRef item = CleanedStrings[row];
                int firstCol = row == startRow ? startCol : 0;

                if (firstCol == 0 && query.CanMatchIdColumn)
                {
                    int charOffset = row == startRow && startCol == 0 ? startChar : 0;
                    if (TryFindNextInId(in query, item.StringID, idBuf, charOffset, out int matchStart, out int matchLength))
                    {
                        return new TlkSearchMatch(row, item, 0, matchStart, matchLength);
                    }
                }

                int dataCharOffset = row == startRow && startCol == 1 ? startChar : 0;
                string data = item.Data ?? string.Empty;
                if (TryFindNextInString(in query, data, dataCharOffset, out int dataStart, out int dataLength))
                {
                    return new TlkSearchMatch(row, item, 1, dataStart, dataLength);
                }
            }

            return null;
        }

        private TlkSearchMatch? FindPreviousMatch(in TlkSearchQuery query)
        {
            int boundRow;
            int boundCol;
            int boundChar;
            bool inclusive;

            if (HasReusableCurrentMatch())
            {
                TlkSearchMatch cur = _currentSearchMatch!.Value;
                boundRow = Math.Clamp(cur.RowIndex, 0, CleanedStrings.Count - 1);
                boundCol = cur.ColumnIndex;
                boundChar = cur.StartIndex;
                inclusive = false;
            }
            else
            {
                var startLocation = GetSearchStartLocation();
                boundRow = Math.Clamp(startLocation.RowIndex, 0, CleanedStrings.Count - 1);
                boundCol = startLocation.ColumnIndex;
                boundChar = startLocation.StartIndex;
                inclusive = true;
            }

            TlkSearchMatch? match = FindBackwardFrom(in query, boundRow, boundCol, boundChar, inclusive);
            if (match is not null)
            {
                return match;
            }

            return FindWrapAround ? FindBackwardFrom(in query, CleanedStrings.Count - 1, 1, int.MaxValue, inclusive: true) : null;
        }

        private TlkSearchMatch? FindBackwardFrom(in TlkSearchQuery query, int startRow, int startCol, int startChar, bool inclusive)
        {
            Span<char> idBuf = stackalloc char[16];
            for (int row = startRow; row >= 0; row--)
            {
                TLKStringRef item = CleanedStrings[row];
                int lastCol = row == startRow ? startCol : 1;

                if (lastCol == 1)
                {
                    int limit = row == startRow && startCol == 1 ? startChar : int.MaxValue;
                    bool limitInclusive = row != startRow || startCol != 1 || inclusive;
                    string data = item.Data ?? string.Empty;
                    if (TryFindLastInString(in query, data, limit, limitInclusive, out int dataStart, out int dataLength))
                    {
                        return new TlkSearchMatch(row, item, 1, dataStart, dataLength);
                    }
                }

                if (query.CanMatchIdColumn)
                {
                    int limit = row == startRow && startCol == 0 ? startChar : int.MaxValue;
                    bool limitInclusive = row != startRow || startCol != 0 || inclusive;
                    if (TryFindLastInId(in query, item.StringID, idBuf, limit, limitInclusive, out int idStart, out int idLength))
                    {
                        return new TlkSearchMatch(row, item, 0, idStart, idLength);
                    }
                }
            }

            return null;
        }

        private static bool TryFindNextInId(in TlkSearchQuery query, int stringId, Span<char> idBuf, int startIndex, out int matchStart, out int matchLength)
        {
            if (query.UseLiteralFastPath)
            {
                if (!stringId.TryFormat(idBuf, out int len) || startIndex > len)
                {
                    matchStart = 0;
                    matchLength = 0;
                    return false;
                }

                int idx = idBuf[..len][startIndex..].IndexOf(query.Pattern.AsSpan(), query.Comparison);
                if (idx >= 0)
                {
                    matchStart = startIndex + idx;
                    matchLength = query.Pattern.Length;
                    return true;
                }

                matchStart = 0;
                matchLength = 0;
                return false;
            }

            return TryFindNextInString(in query, stringId.ToString(), startIndex, out matchStart, out matchLength);
        }

        private static bool TryFindNextInString(in TlkSearchQuery query, string text, int startIndex, out int matchStart, out int matchLength)
        {
            if (startIndex > text.Length)
            {
                matchStart = 0;
                matchLength = 0;
                return false;
            }

            if (startIndex < 0)
            {
                startIndex = 0;
            }

            if (query.UseLiteralFastPath)
            {
                int idx = text.AsSpan(startIndex).IndexOf(query.Pattern.AsSpan(), query.Comparison);
                if (idx >= 0)
                {
                    matchStart = startIndex + idx;
                    matchLength = query.Pattern.Length;
                    return true;
                }

                matchStart = 0;
                matchLength = 0;
                return false;
            }

            Match match = FindNextMatchInText(query.Regex, text, startIndex);
            if (match is not null)
            {
                matchStart = match.Index;
                matchLength = match.Length;
                return true;
            }

            matchStart = 0;
            matchLength = 0;
            return false;
        }

        private static bool TryFindLastInId(in TlkSearchQuery query, int stringId, Span<char> idBuf, int limitIndex, bool inclusive, out int matchStart, out int matchLength)
        {
            if (query.UseLiteralFastPath)
            {
                if (!stringId.TryFormat(idBuf, out int len))
                {
                    matchStart = 0;
                    matchLength = 0;
                    return false;
                }

                return TryFindLastLiteralInSpan(idBuf[..len], query.Pattern.AsSpan(), query.Comparison, limitIndex, inclusive, out matchStart, out matchLength);
            }

            return TryFindLastInString(in query, stringId.ToString(), limitIndex, inclusive, out matchStart, out matchLength);
        }

        private static bool TryFindLastInString(in TlkSearchQuery query, string text, int limitIndex, bool inclusive, out int matchStart, out int matchLength)
        {
            if (query.UseLiteralFastPath)
            {
                return TryFindLastLiteralInSpan(text.AsSpan(), query.Pattern.AsSpan(), query.Comparison, limitIndex, inclusive, out matchStart, out matchLength);
            }

            matchStart = 0;
            matchLength = 0;
            bool found = false;
            int pos = 0;
            while (pos <= text.Length)
            {
                Match match = FindNextMatchInText(query.Regex, text, pos);
                if (match is null)
                {
                    break;
                }

                if (inclusive ? match.Index > limitIndex : match.Index >= limitIndex)
                {
                    break;
                }

                matchStart = match.Index;
                matchLength = match.Length;
                found = true;
                pos = match.Index + Math.Max(match.Length, 1);
            }

            return found;
        }

        private static bool TryFindLastLiteralInSpan(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern, StringComparison comparison, int limitIndex, bool inclusive, out int matchStart, out int matchLength)
        {
            matchStart = 0;
            matchLength = 0;
            bool found = false;
            int pos = 0;
            while (pos <= text.Length - pattern.Length)
            {
                int rel = text[pos..].IndexOf(pattern, comparison);
                if (rel < 0)
                {
                    break;
                }

                int abs = pos + rel;
                if (inclusive ? abs > limitIndex : abs >= limitIndex)
                {
                    break;
                }

                matchStart = abs;
                matchLength = pattern.Length;
                found = true;
                pos = abs + pattern.Length;
            }

            return found;
        }

        private void ReplaceCurrent()
        {
            if (!TryCreateSearchQuery(out var query, updateStatusOnError: true))
            {
                return;
            }

            if (_currentSearchMatch is null && !FindNextInternal(searchBackward: false))
            {
                return;
            }

            if (!HasReusableCurrentMatch())
            {
                if (!FindNextInternal(searchBackward: false) || !HasReusableCurrentMatch())
                {
                    return;
                }
            }

            var match = _currentSearchMatch!.Value;
            string currentText = GetMatchSourceText(match);
            Match regexMatch = null;
            bool stillMatches;
            try
            {
                stillMatches = IsMatchStillValid(in query, match, currentText, out regexMatch);
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Search timed out (regular expression is too complex).";
                return;
            }

            if (!stillMatches)
            {
                ResetSearchState();
                if (!FindNextInternal(searchBackward: false) || !HasReusableCurrentMatch())
                {
                    return;
                }

                match = _currentSearchMatch!.Value;
                currentText = GetMatchSourceText(match);
                try
                {
                    if (!IsMatchStillValid(in query, match, currentText, out regexMatch))
                    {
                        return;
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    SearchStatusText = "Search timed out (regular expression is too complex).";
                    return;
                }
            }

            if (!TryGetReplacementText(regexMatch, out var replacementText))
            {
                return;
            }

            if (!ApplyReplacement(match, currentText, replacementText))
            {
                return;
            }

            _cachedMatchCount = null;
            SetFileModified(true);
            _currentSearchMatch = new TlkSearchMatch(match.RowIndex, match.Item, match.ColumnIndex, match.StartIndex, replacementText.Length);
            _currentSearchMatchWasReplaced = true;
            FocusSearchMatch(_currentSearchMatch.Value);
            SearchStatusText = BuildMatchCountText(in query);
        }

        private bool IsMatchStillValid(in TlkSearchQuery query, TlkSearchMatch match, string currentText, out Match regexMatch)
        {
            regexMatch = null;
            if (!ContainsReference(LoadedStrings, match.Item)
                || match.StartIndex < 0
                || match.Length < 0
                || match.StartIndex > currentText.Length
                || match.StartIndex + match.Length > currentText.Length)
            {
                return false;
            }

            if (query.UseLiteralFastPath)
            {
                return match.Length == query.Pattern.Length
                    && currentText.AsSpan(match.StartIndex, match.Length).Equals(query.Pattern.AsSpan(), query.Comparison);
            }

            regexMatch = query.Regex.Match(currentText, match.StartIndex);
            return regexMatch.Success && regexMatch.Index == match.StartIndex && regexMatch.Length == match.Length;
        }

        private void ReplaceAll()
        {
            if (!TryCreateSearchQuery(out var query, updateStatusOnError: true))
            {
                return;
            }

            string literalReplacement = ReplaceText ?? string.Empty;
            var pendingUpdates = new List<(TLKStringRef Item, string UpdatedText)>();
            int replacementCount = 0;

            try
            {
                if (query.UseLiteralFastPath)
                {
                    ReadOnlySpan<char> patternSpan = query.Pattern.AsSpan();
                    var sb = new StringBuilder();
                    foreach (TLKStringRef item in CleanedStrings)
                    {
                        string text = item.Data ?? string.Empty;
                        if (text.Length < patternSpan.Length)
                        {
                            continue;
                        }

                        int firstRel = text.AsSpan().IndexOf(patternSpan, query.Comparison);
                        if (firstRel < 0)
                        {
                            continue;
                        }

                        sb.Clear();
                        int lastPos = 0;
                        int matchPos = firstRel;
                        while (matchPos >= 0)
                        {
                            sb.Append(text, lastPos, matchPos - lastPos);
                            sb.Append(literalReplacement);
                            replacementCount++;
                            lastPos = matchPos + patternSpan.Length;
                            if (lastPos > text.Length - patternSpan.Length)
                            {
                                break;
                            }

                            int nextRel = text.AsSpan(lastPos).IndexOf(patternSpan, query.Comparison);
                            matchPos = nextRel >= 0 ? lastPos + nextRel : -1;
                        }

                        sb.Append(text, lastPos, text.Length - lastPos);
                        pendingUpdates.Add((item, sb.ToString()));
                    }
                }
                else
                {
                    var sb = new StringBuilder();
                    foreach (TLKStringRef item in CleanedStrings)
                    {
                        string text = item.Data ?? string.Empty;
                        if (text.Length == 0)
                        {
                            continue;
                        }

                        Match match = FindNextMatchInText(query.Regex, text, 0);
                        if (match is null)
                        {
                            continue;
                        }

                        sb.Clear();
                        int lastPos = 0;
                        while (match is not null)
                        {
                            sb.Append(text, lastPos, match.Index - lastPos);
                            string replacement = FindUseRegex ? match.Result(literalReplacement) : literalReplacement;
                            sb.Append(replacement);
                            replacementCount++;
                            lastPos = match.Index + match.Length;
                            match = FindNextMatchInText(query.Regex, text, match.Index + Math.Max(match.Length, 1));
                        }

                        sb.Append(text, lastPos, text.Length - lastPos);
                        pendingUpdates.Add((item, sb.ToString()));
                    }
                }
            }
            catch (ArgumentException ex)
            {
                SearchStatusText = $"Invalid replacement pattern: {ex.Message}";
                return;
            }
            catch (RegexMatchTimeoutException)
            {
                SearchStatusText = "Replace timed out (regular expression is too complex).";
                return;
            }

            if (replacementCount == 0)
            {
                SearchStatusText = "No matches to replace.";
                return;
            }

            bool previousSuppress = _suppressInlineEditEvents;
            _suppressInlineEditEvents = true;
            try
            {
                foreach (var (item, updatedText) in pendingUpdates)
                {
                    item.Data = updatedText;
                }
            }
            finally
            {
                _suppressInlineEditEvents = previousSuppress;
            }

            SetFileModified(true);
            ResetSearchState();
            SearchStatusText = $"Replaced {replacementCount} match{(replacementCount == 1 ? string.Empty : "es")}.";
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
            {
                return;
            }

            var returnFocusTextBox = sender as TextBox;
            int selectionStart = returnFocusTextBox?.SelectionStart ?? 0;
            int selectionLength = returnFocusTextBox?.SelectionLength ?? 0;

            if (sender == ReplaceTextBox)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    ReplaceAll();
                }
                else
                {
                    ReplaceCurrent();
                }
            }
            else
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    FindPrevious();
                }
                else
                {
                    FindNext();
                }
            }

            if (returnFocusTextBox != null)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    returnFocusTextBox.Focus();
                    returnFocusTextBox.Select(selectionStart, selectionLength);
                });
            }

            e.Handled = true;
        }

        private void ResetSearchState()
        {
            _currentSearchMatch = null;
            _currentSearchMatchWasReplaced = false;
            _cachedMatchCount = null;
            _lastSearchSignature = GetSearchSignature();
        }

        private bool HasReusableCurrentMatch()
        {
            return _currentSearchMatch is not null && string.Equals(_lastSearchSignature, GetSearchSignature(), StringComparison.Ordinal);
        }

        private string GetSearchSignature()
        {
            return $"{FindText}\n{FindMatchCase}\n{FindWholeWord}\n{FindUseRegex}";
        }

        private void UpdateSearchStatus()
        {
            if (!HasTLKLoaded())
            {
                SearchStatusText = "No TLK loaded.";
                return;
            }

            if (string.IsNullOrEmpty(FindText))
            {
                SearchStatusText = "Enter text to search.";
                return;
            }

            if (!TryCreateSearchQuery(out var query, updateStatusOnError: true))
            {
                return;
            }

            SearchStatusText = BuildMatchCountText(in query);
        }

        private bool TryCreateSearchQuery(out TlkSearchQuery query, bool updateStatusOnError = false)
        {
            query = default;
            if (string.IsNullOrEmpty(FindText))
            {
                if (updateStatusOnError)
                {
                    SearchStatusText = "Enter text to search.";
                }

                return false;
            }

            bool useLiteralFastPath = !FindUseRegex && !FindWholeWord;
            StringComparison comparison = FindMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

            if (useLiteralFastPath)
            {
                query = new TlkSearchQuery(FindText, null, comparison, useLiteralFastPath: true);
                _lastSearchSignature = GetSearchSignature();
                return true;
            }

            try
            {
                string pattern = FindUseRegex ? FindText : Regex.Escape(FindText);
                if (FindWholeWord)
                {
                    pattern = $@"\b(?:{pattern})\b";
                }

                var options = RegexOptions.CultureInvariant | RegexOptions.Multiline;
                if (!FindMatchCase)
                {
                    options |= RegexOptions.IgnoreCase;
                }

                var regex = new Regex(pattern, options, SearchRegexTimeout);
                query = new TlkSearchQuery(FindText, regex, comparison, useLiteralFastPath: false);
                _lastSearchSignature = GetSearchSignature();
                return true;
            }
            catch (ArgumentException ex)
            {
                if (updateStatusOnError)
                {
                    SearchStatusText = $"Invalid regular expression: {ex.Message}";
                }

                return false;
            }
        }

        private string BuildMatchCountText(in TlkSearchQuery query)
        {
            int count;
            if (_cachedMatchCount.HasValue && string.Equals(_lastSearchSignature, GetSearchSignature(), StringComparison.Ordinal))
            {
                count = _cachedMatchCount.Value;
            }
            else
            {
                try
                {
                    count = CountAllSearchMatches(in query);
                    _cachedMatchCount = count;
                }
                catch (RegexMatchTimeoutException)
                {
                    return "Search timed out (regular expression is too complex).";
                }
            }

            return count == 0
                ? "No matches in current TLK."
                : $"{count} match{(count == 1 ? string.Empty : "es")} in current TLK.";
        }

        private int CountAllSearchMatches(in TlkSearchQuery query)
        {
            int count = 0;
            Span<char> idBuf = stackalloc char[16];
            if (query.UseLiteralFastPath)
            {
                ReadOnlySpan<char> pattern = query.Pattern.AsSpan();
                for (int row = 0; row < CleanedStrings.Count; row++)
                {
                    TLKStringRef item = CleanedStrings[row];
                    if (query.CanMatchIdColumn && item.StringID.TryFormat(idBuf, out int idLen))
                    {
                        count += CountLiteralOccurrences(idBuf[..idLen], pattern, query.Comparison);
                    }

                    string data = item.Data;
                    if (!string.IsNullOrEmpty(data))
                    {
                        count += CountLiteralOccurrences(data.AsSpan(), pattern, query.Comparison);
                    }
                }
            }
            else
            {
                for (int row = 0; row < CleanedStrings.Count; row++)
                {
                    TLKStringRef item = CleanedStrings[row];
                    count += CountRegexOccurrences(query.Regex, item.StringID.ToString());
                    string data = item.Data;
                    if (!string.IsNullOrEmpty(data))
                    {
                        count += CountRegexOccurrences(query.Regex, data);
                    }
                }
            }

            return count;
        }

        private static int CountLiteralOccurrences(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern, StringComparison comparison)
        {
            int count = 0;
            int pos = 0;
            while (pos <= text.Length - pattern.Length)
            {
                int rel = text[pos..].IndexOf(pattern, comparison);
                if (rel < 0)
                {
                    break;
                }

                count++;
                pos += rel + pattern.Length;
            }

            return count;
        }

        private static int CountRegexOccurrences(Regex regex, string text)
        {
            int count = 0;
            int pos = 0;
            while (pos <= text.Length)
            {
                Match match = FindNextMatchInText(regex, text, pos);
                if (match is null)
                {
                    break;
                }

                count++;
                pos = match.Index + Math.Max(match.Length, 1);
            }

            return count;
        }

        private void ApplySearchMatch(TlkSearchMatch match)
        {
            _currentSearchMatch = match;
            _currentSearchMatchWasReplaced = false;
            FocusSearchMatch(match);
        }

        private void FocusSearchMatch(TlkSearchMatch match)
        {
            bool previousSuppressSelectionReset = _suppressSearchSelectionReset;
            _suppressSearchSelectionReset = true;
            try
            {
                FocusString(match.Item, match.ColumnIndex);
                if (TryGetMatchTextBox(match, out TextBox textBox))
                {
                    textBox.Focus();
                    textBox.Select(match.StartIndex, match.Length);
                }
            }
            finally
            {
                _suppressSearchSelectionReset = previousSuppressSelectionReset;
            }
        }

        private bool TryGetMatchTextBox(TlkSearchMatch match, out TextBox textBox)
        {
            return match.ColumnIndex == 0
                ? TryGetStringIdTextBox(match.Item, out textBox)
                : TryGetStringDataTextBox(match.Item, out textBox);
        }

        private bool TryGetStringIdTextBox(TLKStringRef item, out TextBox textBox)
        {
            return TryGetRowTextBox(item, 0, "IdColumnEditor", out textBox);
        }

        private bool TryGetStringDataTextBox(TLKStringRef item, out TextBox textBox)
        {
            return TryGetRowTextBox(item, 1, "TextColumnEditor", out textBox);
        }

        private bool TryGetRowTextBox(TLKStringRef item, int columnIndex, string editorName, out TextBox textBox)
        {
            textBox = null;
            if (DisplayedString_ListBox is null || DisplayedString_ListBox.Columns.Count <= columnIndex)
            {
                return false;
            }

            DisplayedString_ListBox.ScrollIntoView(item, DisplayedString_ListBox.Columns[columnIndex]);
            DisplayedString_ListBox.UpdateLayout();

            if (DisplayedString_ListBox.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
            {
                return false;
            }

            // The ID editor uses Tag to remember its original value while editing.
            textBox = FindVisualChild<TextBox>(row, candidate => candidate.DataContext == item && candidate.Name == editorName);
            return textBox is not null;
        }

        private (int RowIndex, int ColumnIndex, int StartIndex) GetSearchStartLocation()
        {
            int rowIndex = GetActiveString() is TLKStringRef active ? Math.Max(0, IndexOfReference(CleanedStrings, active)) : 0;
            int colIdx = DisplayedString_ListBox?.CurrentCell.Column is DataGridColumn col
                ? DisplayedString_ListBox.Columns.IndexOf(col)
                : 0;
            int columnIndex = Math.Clamp(colIdx, 0, 1);
            return (rowIndex, columnIndex, 0);
        }

        private static string GetMatchSourceText(TlkSearchMatch match)
        {
            return match.ColumnIndex == 0 ? match.Item.StringID.ToString() : match.Item.Data ?? string.Empty;
        }

        private bool ApplyReplacement(TlkSearchMatch match, string currentText, string replacementText)
        {
            string updatedText = currentText.Remove(match.StartIndex, match.Length).Insert(match.StartIndex, replacementText);
            if (match.ColumnIndex == 0)
            {
                if (!int.TryParse(updatedText, out int newId) || newId <= 0)
                {
                    SearchStatusText = "Replacing this TLK ID would produce an invalid ID.";
                    return false;
                }

                if (newId != match.Item.StringID && LoadedStrings?.Any(x => !ReferenceEquals(x, match.Item) && x.StringID == newId) == true)
                {
                    SearchStatusText = $"Replacing this TLK ID would duplicate existing ID {newId}.";
                    return false;
                }

                match.Item.StringID = newId;
                return true;
            }

            bool previousSuppress = _suppressInlineEditEvents;
            _suppressInlineEditEvents = true;
            try
            {
                match.Item.Data = updatedText;
            }
            finally
            {
                _suppressInlineEditEvents = previousSuppress;
            }

            return true;
        }

        private static T FindVisualChild<T>(DependencyObject parent, Func<T, bool> predicate = null) where T : DependencyObject
        {
            if (parent is null)
            {
                return null;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childCount; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typedChild && (predicate is null || predicate(typedChild)))
                {
                    return typedChild;
                }

                T result = FindVisualChild(child, predicate);
                if (result is not null)
                {
                    return result;
                }
            }

            return null;
        }

        private bool TryGetReplacementText(Match match, out string replacementText)
        {
            replacementText = ReplaceText ?? string.Empty;
            if (!FindUseRegex || match is null)
            {
                return true;
            }

            try
            {
                replacementText = match.Result(replacementText);
                return true;
            }
            catch (ArgumentException ex)
            {
                SearchStatusText = $"Invalid replacement pattern: {ex.Message}";
                return false;
            }
        }

        private static Match FindNextMatchInText(Regex regex, string text, int startIndex)
        {
            startIndex = Math.Clamp(startIndex, 0, text.Length);
            Match match = regex.Match(text, startIndex);
            while (match.Success && match.Length == 0)
            {
                if (match.Index >= text.Length)
                {
                    return null;
                }

                match = regex.Match(text, match.Index + 1);
            }

            return match.Success ? match : null;
        }
    }
}
