using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Packages;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.Sequence_Editor
{
    public partial class RemoteEventSearchWindow : TrackingNotifyPropertyChangedWindowBase
    {
        private readonly WeakReference<SequenceEditorWPF> _ownerEditorRef;
        private readonly WeakReference<IMEPackage> _sourcePackageRef;
        private readonly RemoteEventSearchQuery _query;
        private readonly ObservableCollection<RemoteEventSearchResult> _results = new();
        private readonly ICollectionView _resultsView;

        private CancellationTokenSource _scanCts;
        private bool _isScanning;
        private string _filterText = string.Empty;
        private int _selectedScopeFilterIndex;
        private RemoteEventSearchResult _selectedResult;
        private string _statusText = string.Empty;
        private double _progressValue;
        private double _progressMaximum = 1;
        private bool _isProgressIndeterminate = true;
        private int _currentFileMatchCount;
        private int _liveGameMatchCount;

        internal RemoteEventSearchWindow(
            SequenceEditorWPF ownerEditor,
            IMEPackage sourcePackage,
            RemoteEventSearchQuery query) : base("Remote Event Search", true)
        {
            _ownerEditorRef = new WeakReference<SequenceEditorWPF>(ownerEditor);
            _sourcePackageRef = new WeakReference<IMEPackage>(sourcePackage);
            _query = query ?? throw new ArgumentNullException(nameof(query));

            _resultsView = CollectionViewSource.GetDefaultView(_results);
            _resultsView.Filter = FilterResult;
            _resultsView.SortDescriptions.Add(new SortDescription(nameof(RemoteEventSearchResult.ScopeSortKey), ListSortDirection.Ascending));
            _resultsView.SortDescriptions.Add(new SortDescription(nameof(RemoteEventSearchResult.FileName), ListSortDirection.Ascending));
            _resultsView.SortDescriptions.Add(new SortDescription(nameof(RemoteEventSearchResult.UIndex), ListSortDirection.Ascending));

            DataContext = this;
            InitializeComponent();
            PositionNearOwner(ownerEditor);

            Loaded += (_, _) => StartSearch();
        }

        public string WindowTitle => $"Remote Event Search — \"{_query.EventName}\"";

        public string HeaderSummary =>
            $"Searching for {_query.TargetDisplayName} ({_query.TargetClassName}) with EventName \"{_query.EventName}\"";

        public string SubHeaderSummary =>
            $"From {_query.SourceDisplayName} #{_query.SourceUIndex} {_query.SourceObjectName} in " +
            $"{(string.IsNullOrEmpty(_query.SourceFilePath) ? "(Unsaved package)" : Path.GetFileName(_query.SourceFilePath))} ({_query.Game})";

        public ICollectionView ResultsView => _resultsView;

        public RemoteEventSearchResult SelectedResult
        {
            get => _selectedResult;
            set
            {
                if (SetProperty(ref _selectedResult, value))
                {
                    OnPropertyChanged(nameof(HasSelectedResult));
                    OnPropertyChanged(nameof(CanGoToInCurrentWindow));
                    OnPropertyChanged(nameof(OpenInNewWindowButtonText));
                }
            }
        }

        public bool HasSelectedResult => _selectedResult != null;

        public bool CanGoToInCurrentWindow => _selectedResult is { IsCurrentFile: true } && CanNavigateInOwnerEditor();

        public string OpenInNewWindowButtonText =>
            _selectedResult is { IsCurrentFile: true } ? "Open same file in new window" : "Open in new window";

        public bool HasAnyResults => _results.Count > 0;

        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value))
                {
                    _resultsView.Refresh();
                    UpdateEmptyState();
                }
            }
        }

        public int SelectedScopeFilterIndex
        {
            get => _selectedScopeFilterIndex;
            set
            {
                if (SetProperty(ref _selectedScopeFilterIndex, value))
                {
                    _resultsView.Refresh();
                    UpdateEmptyState();
                }
            }
        }

        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        public double ProgressValue
        {
            get => _progressValue;
            private set => SetProperty(ref _progressValue, value);
        }

        public double ProgressMaximum
        {
            get => _progressMaximum;
            private set => SetProperty(ref _progressMaximum, value);
        }

        public bool IsProgressIndeterminate
        {
            get => _isProgressIndeterminate;
            private set => SetProperty(ref _isProgressIndeterminate, value);
        }

        public bool IsScanning
        {
            get => _isScanning;
            private set
            {
                if (SetProperty(ref _isScanning, value))
                {
                    OnPropertyChanged(nameof(ProgressBarVisibility));
                    OnPropertyChanged(nameof(CancelButtonVisibility));
                    OnPropertyChanged(nameof(RescanButtonVisibility));
                    UpdateEmptyState();
                }
            }
        }

        public Visibility ProgressBarVisibility => _isScanning ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CancelButtonVisibility => _isScanning ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RescanButtonVisibility => _isScanning ? Visibility.Collapsed : Visibility.Visible;

        public Visibility EmptyStateVisibility => _resultsView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        public string EmptyStateText
        {
            get
            {
                if (_results.Count == 0)
                {
                    return _isScanning
                        ? $"Searching live {_query.Game} files for \"{_query.EventName}\"..."
                        : $"No matching {_query.TargetDisplayName} nodes found for \"{_query.EventName}\".";
                }

                return "No results match the current filter.";
            }
        }

        private void PositionNearOwner(SequenceEditorWPF ownerEditor)
        {
            Window ownerWindow = ownerEditor != null ? Window.GetWindow(ownerEditor) : null;
            if (ownerWindow == null || !ownerWindow.IsVisible || ownerWindow.WindowState == WindowState.Minimized)
            {
                return;
            }

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Max(0, ownerWindow.Left + (ownerWindow.ActualWidth - Width) / 2);
            Top = Math.Max(0, ownerWindow.Top + (ownerWindow.ActualHeight - Height) / 2);
        }

        private void StartSearch()
        {
            CancelCurrentScan();

            _results.Clear();
            SelectedResult = null;
            _currentFileMatchCount = 0;
            _liveGameMatchCount = 0;
            OnPropertyChanged(nameof(HasAnyResults));

            // Phase 1: Search the currently open package immediately on the UI thread (safe for unsaved edits).
            IMEPackage activePackage = GetLiveSourcePackage();
            if (activePackage != null)
            {
                List<RemoteEventSearchResult> currentMatches = RemoteEventSearch.SearchOpenPackage(activePackage, _query, isCurrentFile: true);
                foreach (RemoteEventSearchResult match in currentMatches)
                {
                    _results.Add(match);
                }

                _currentFileMatchCount = currentMatches.Count;
                if (_results.Count > 0)
                {
                    SelectedResult = _results[0];
                    OnPropertyChanged(nameof(HasAnyResults));
                }
            }

            UpdateEmptyState();

            // Phase 2: Search every file in the live game asynchronously.
            _scanCts = new CancellationTokenSource();
            CancellationToken token = _scanCts.Token;
            IsScanning = true;
            IsProgressIndeterminate = true;
            ProgressValue = 0;
            ProgressMaximum = 1;
            StatusText = _currentFileMatchCount > 0
                ? $"Found {_currentFileMatchCount} in current file. Scanning live {_query.Game} files..."
                : $"Scanning live {_query.Game} files...";

            var progress = new Progress<RemoteEventScanProgress>(p =>
            {
                if (token.IsCancellationRequested || !IsLoaded)
                {
                    return;
                }

                if (p.TotalFiles > 0)
                {
                    IsProgressIndeterminate = false;
                    ProgressMaximum = p.TotalFiles;
                    ProgressValue = p.FilesScanned;
                    StatusText = $"Scanning live {_query.Game} files: {p.FilesScanned:N0} / {p.TotalFiles:N0} " +
                                 $"({_currentFileMatchCount} in current file, {p.MatchesFound} in live game)";
                }
            });

            void OnBatchFound(IReadOnlyList<RemoteEventSearchResult> batch)
            {
                if (batch == null || batch.Count == 0 || token.IsCancellationRequested)
                {
                    return;
                }

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (token.IsCancellationRequested || !IsLoaded)
                    {
                        return;
                    }

                    bool hadSelection = SelectedResult != null;
                    foreach (RemoteEventSearchResult match in batch)
                    {
                        _results.Add(match);
                    }

                    _liveGameMatchCount += batch.Count;
                    if (!hadSelection && _results.Count > 0)
                    {
                        SelectedResult = _resultsView.Cast<RemoteEventSearchResult>().FirstOrDefault();
                    }

                    OnPropertyChanged(nameof(HasAnyResults));
                    UpdateEmptyState();
                }));
            }

            _ = RunLiveGameScanAsync(progress, OnBatchFound, token);
        }

        private async Task RunLiveGameScanAsync(
            IProgress<RemoteEventScanProgress> progress,
            Action<IReadOnlyList<RemoteEventSearchResult>> onBatchFound,
            CancellationToken token)
        {
            try
            {
                RemoteEventLiveScanSummary summary = await RemoteEventSearch.SearchLiveGameAsync(
                    _query.Game,
                    _query.SourceFilePath,
                    _query,
                    progress,
                    onBatchFound,
                    token);

                if (!IsLoaded)
                {
                    return;
                }

                IsScanning = false;
                int liveMatches = summary.LiveGameMatchesFound;
                int totalMatches = _currentFileMatchCount + liveMatches;

                if (summary.NoGameInstallFound)
                {
                    StatusText = $"{FormatMatchCount(_currentFileMatchCount)} in current file. No live {_query.Game} installation path is configured.";
                }
                else if (summary.WasCanceled)
                {
                    StatusText = $"Scan canceled after {summary.FilesScanned:N0} / {summary.TotalFiles:N0} live {_query.Game} files. " +
                                 $"Showing {FormatMatchCount(totalMatches)} ({_currentFileMatchCount} current file, {liveMatches} live game).";
                }
                else
                {
                    string skippedNote = summary.SkippedUnreadableCount > 0
                        ? $" ({summary.SkippedUnreadableCount} unreadable skipped)"
                        : string.Empty;
                    StatusText = $"Found {FormatMatchCount(totalMatches)} ({_currentFileMatchCount} current file, {liveMatches} live game) " +
                                 $"across {summary.FilesScanned:N0} live {_query.Game} files in {summary.Elapsed.TotalSeconds:0.0}s{skippedNote}.";
                }

                OnPropertyChanged(nameof(HasAnyResults));
                OnPropertyChanged(nameof(CanGoToInCurrentWindow));
                UpdateEmptyState();
            }
            catch (Exception ex)
            {
                if (!IsLoaded)
                {
                    return;
                }

                IsScanning = false;
                StatusText = $"Live game scan failed: {ex.Message}";
                UpdateEmptyState();
            }
        }

        private static string FormatMatchCount(int count) => count == 1 ? "1 match" : $"{count:N0} matches";

        private bool FilterResult(object item)
        {
            if (item is not RemoteEventSearchResult result)
            {
                return false;
            }

            if (_selectedScopeFilterIndex == 1 && !result.IsCurrentFile)
            {
                return false;
            }

            if (_selectedScopeFilterIndex == 2 && result.IsCurrentFile)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_filterText))
            {
                return true;
            }

            string filter = _filterText.Trim();
            return Contains(result.FileName, filter)
                   || Contains(result.LocationLabel, filter)
                   || Contains(result.ExportDisplay, filter)
                   || Contains(result.SequencePath, filter)
                   || Contains(result.Comment, filter)
                   || Contains(result.FilePath, filter);
        }

        private static bool Contains(string haystack, string needle) =>
            !string.IsNullOrEmpty(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

        private void UpdateEmptyState()
        {
            OnPropertyChanged(nameof(EmptyStateVisibility));
            OnPropertyChanged(nameof(EmptyStateText));
        }

        private IMEPackage GetLiveSourcePackage()
        {
            if (_ownerEditorRef.TryGetTarget(out SequenceEditorWPF ownerEditor)
                && ownerEditor.IsLoaded
                && ownerEditor.Pcc != null
                && _sourcePackageRef.TryGetTarget(out IMEPackage originalPackage)
                && ReferenceEquals(ownerEditor.Pcc, originalPackage))
            {
                return ownerEditor.Pcc;
            }

            return null;
        }

        private bool CanNavigateInOwnerEditor() => GetLiveSourcePackage() != null;

        private void GoToResultInCurrentWindow(RemoteEventSearchResult result)
        {
            if (result == null || !result.IsCurrentFile)
            {
                return;
            }

            if (!_ownerEditorRef.TryGetTarget(out SequenceEditorWPF ownerEditor) || GetLiveSourcePackage() is not { } pcc)
            {
                MessageBoxResult choice = MessageBox.Show(
                    this,
                    "The original Sequence Editor window no longer has this file open.\n\nOpen the file in a new Sequence Editor window instead?",
                    "Remote Event Search",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (choice == MessageBoxResult.Yes)
                {
                    OpenResultInNewWindow(result);
                }

                return;
            }

            if (!pcc.TryGetUExport(result.UIndex, out ExportEntry export))
            {
                MessageBox.Show(
                    this,
                    $"Export #{result.UIndex} ({result.ObjectName}) could not be found in the open package.",
                    "Remote Event Search",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            bool shown = ownerEditor.GoToExport(export);
            if (!shown)
            {
                OfferPackageEditorFallback(this, pcc, export, result);
                return;
            }

            ownerEditor.FocusSelectedNodeIfLoaded();
            Window ownerWindow = Window.GetWindow(ownerEditor);
            if (ownerWindow != null)
            {
                ShowWindowAtFront(ownerWindow);
            }
        }

        private void OpenResultInNewWindow(RemoteEventSearchResult result)
        {
            if (result == null)
            {
                return;
            }

            try
            {
                // If it's the currently open file, open a new Sequence Editor window sharing the same in-memory package.
                if (result.IsCurrentFile && GetLiveSourcePackage() is { } openPackage
                    && openPackage.TryGetUExport(result.UIndex, out ExportEntry currentExport))
                {
                    SequenceEditorWPF seqEd = null;
                    seqEd = new SequenceEditorWPF(currentExport, shown =>
                    {
                        if (!shown)
                        {
                            OfferPackageEditorFallback(seqEd, openPackage, currentExport, result);
                        }
                    });
                    ShowWindowAtFront(seqEd);
                    return;
                }

                if (string.IsNullOrWhiteSpace(result.FilePath) || !File.Exists(result.FilePath))
                {
                    MessageBox.Show(
                        this,
                        $"Package file could not be found on disk:\n{result.FilePath}",
                        "Remote Event Search",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                using IMEPackage pkg = MEPackageHandler.OpenMEPackage(result.FilePath);
                if (!pkg.TryGetUExport(result.UIndex, out ExportEntry export))
                {
                    MessageBox.Show(
                        this,
                        $"Export #{result.UIndex} ({result.ObjectName}) was not found in '{result.FileName}'.",
                        "Remote Event Search",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                SequenceEditorWPF newWindow = null;
                string filePath = result.FilePath;
                int uIndex = result.UIndex;
                newWindow = new SequenceEditorWPF(export, shown =>
                {
                    if (!shown)
                    {
                        OfferPackageEditorFallbackByPath(newWindow, filePath, uIndex, result);
                    }
                });
                ShowWindowAtFront(newWindow);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    $"Failed to open '{result.FileName}' in Sequence Editor:\n{ex.Message}",
                    "Remote Event Search",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        internal static void ShowWindowAtFront(Window targetWindow)
        {
            if (targetWindow == null)
            {
                return;
            }

            if (!targetWindow.IsVisible)
            {
                targetWindow.Show();
            }

            if (targetWindow.WindowState == WindowState.Minimized)
            {
                targetWindow.WindowState = WindowState.Normal;
            }

            targetWindow.Activate();

            targetWindow.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (!targetWindow.IsVisible)
                {
                    return;
                }

                if (targetWindow.WindowState == WindowState.Minimized)
                {
                    targetWindow.WindowState = WindowState.Normal;
                }

                bool wasTopmost = targetWindow.Topmost;
                targetWindow.Topmost = true;
                targetWindow.Activate();
                targetWindow.Focus();
                targetWindow.Topmost = wasTopmost;
            }));
        }

        private void OpenResultInPackageEditor(RemoteEventSearchResult result)
        {
            if (result == null)
            {
                return;
            }

            try
            {
                if (result.IsCurrentFile && GetLiveSourcePackage() is { } openPackage)
                {
                    var packEd = new PackageEditorWindow();
                    ShowWindowAtFront(packEd);
                    packEd.LoadPackage(openPackage, result.UIndex);
                    return;
                }

                if (string.IsNullOrWhiteSpace(result.FilePath) || !File.Exists(result.FilePath))
                {
                    MessageBox.Show(
                        this,
                        $"Package file could not be found on disk:\n{result.FilePath}",
                        "Remote Event Search",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var packageEditor = new PackageEditorWindow();
                ShowWindowAtFront(packageEditor);
                packageEditor.LoadFile(result.FilePath, result.UIndex);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    $"Failed to open '{result.FileName}' in Package Editor:\n{ex.Message}",
                    "Remote Event Search",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private static void OfferPackageEditorFallback(Window owner, IMEPackage package, ExportEntry export, RemoteEventSearchResult result)
        {
            MessageBoxResult choice = MessageBox.Show(
                owner,
                $"Export #{result.UIndex} ({result.ObjectName}) is not listed in any sequence in '{result.FileName}'.\n\nOpen it in Package Editor instead?",
                "Remote Event Search",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (choice == MessageBoxResult.Yes)
            {
                var packEd = new PackageEditorWindow();
                packEd.Show();
                packEd.LoadPackage(package, export.UIndex);
            }
        }

        private static void OfferPackageEditorFallbackByPath(Window owner, string filePath, int uIndex, RemoteEventSearchResult result)
        {
            MessageBoxResult choice = MessageBox.Show(
                owner,
                $"Export #{result.UIndex} ({result.ObjectName}) is not listed in any sequence in '{result.FileName}'.\n\nOpen it in Package Editor instead?",
                "Remote Event Search",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (choice == MessageBoxResult.Yes && File.Exists(filePath))
            {
                var packEd = new PackageEditorWindow();
                packEd.Show();
                packEd.LoadFile(filePath, uIndex);
            }
        }

        private void ActivateSelectedResultDefaultAction()
        {
            if (SelectedResult == null)
            {
                return;
            }

            if (SelectedResult.IsCurrentFile && CanNavigateInOwnerEditor())
            {
                GoToResultInCurrentWindow(SelectedResult);
            }
            else
            {
                OpenResultInNewWindow(SelectedResult);
            }
        }

        private void GoToInCurrentWindow_Click(object sender, RoutedEventArgs e) => GoToResultInCurrentWindow(SelectedResult);

        private void OpenInNewWindow_Click(object sender, RoutedEventArgs e) => OpenResultInNewWindow(SelectedResult);

        private void OpenInPackageEditor_Click(object sender, RoutedEventArgs e) => OpenResultInPackageEditor(SelectedResult);

        private void CopySelectedResult_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedResult == null)
            {
                return;
            }

            try
            {
                Clipboard.SetText(SelectedResult.ToClipboardLine());
            }
            catch
            {
                // Ignore clipboard lock failures.
            }
        }

        private void CopyAllResults_Click(object sender, RoutedEventArgs e)
        {
            List<string> lines = _resultsView.Cast<RemoteEventSearchResult>()
                .Select(r => r.ToClipboardLine())
                .ToList();
            if (lines.Count == 0)
            {
                return;
            }

            try
            {
                Clipboard.SetText(string.Join(Environment.NewLine, lines));
                StatusText = $"Copied {lines.Count:N0} result{(lines.Count == 1 ? "" : "s")} to clipboard.";
            }
            catch
            {
                // Ignore clipboard lock failures.
            }
        }

        private void CancelScan_Click(object sender, RoutedEventArgs e) => CancelCurrentScan();

        private void Rescan_Click(object sender, RoutedEventArgs e) => StartSearch();

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void ResultsListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            ActivateSelectedResultDefaultAction();
        }

        private void ResultsListView_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && SelectedResult != null)
            {
                e.Handled = true;
                ActivateSelectedResultDefaultAction();
            }
        }

        private void ResultsListView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            ListViewItem item = FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (item != null)
            {
                item.IsSelected = true;
            }
        }

        private void ResultItemContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            bool hasSelection = SelectedResult != null;
            bool isCurrentFile = SelectedResult is { IsCurrentFile: true };

            ContextGoToInCurrentWindowMenuItem.Visibility = isCurrentFile ? Visibility.Visible : Visibility.Collapsed;
            ContextGoToInCurrentWindowMenuItem.IsEnabled = isCurrentFile && CanNavigateInOwnerEditor();

            ContextOpenInNewWindowMenuItem.IsEnabled = hasSelection;
            ContextOpenInNewWindowMenuItem.Header = isCurrentFile
                ? "Open same file in new window"
                : "Open in new window";

            ContextOpenInPackageEditorMenuItem.IsEnabled = hasSelection;
            ContextCopyDetailsMenuItem.IsEnabled = hasSelection;
        }

        private void RemoteEventSearchWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private void RemoteEventSearchWindow_Closing(object sender, CancelEventArgs e)
        {
            CancelCurrentScan();
        }

        private void CancelCurrentScan()
        {
            if (_scanCts != null)
            {
                try
                {
                    _scanCts.Cancel();
                }
                catch
                {
                    // Ignore cancellation races.
                }

                _scanCts.Dispose();
                _scanCts = null;
            }
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match)
                {
                    return match;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }
    }
}
