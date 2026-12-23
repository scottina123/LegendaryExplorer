using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Textures;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using Newtonsoft.Json;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;
using Path = System.IO.Path;

namespace LegendaryExplorer.Tools.TFCEditor
{
    public sealed class ScanFolderItem
    {
        public string FolderPath { get; init; }
        public bool IsPrimary { get; init; }
        public bool IsAutoDetectedSibling { get; init; }
        public string RoleTag => IsPrimary ? "[Primary / DLC]" : (IsAutoDetectedSibling ? "[Live DLC]" : "[Extra]");
    }

    public partial class TFCEditorWindow : TrackingNotifyPropertyChangedWindowBase, IRecents
    {
        private const string RecentsToolName = "TFCEditor";
        public string Toolname => RecentsToolName;
        private static readonly string SavedExtraFoldersPath = Path.Combine(AppDirectories.AppDataFolder, "TFCEditorScanFolders.json");

        private TFCScanResult _currentScan;
        private IMEPackage _previewPackage;
        private CancellationTokenSource _operationCts;
        private string _currentTfcPath;
        private string _primaryScanFolder;

        public ObservableCollectionExtended<ScanFolderItem> ScanFolders { get; } = [];
        public ObservableCollectionExtended<TFCTextureEntry> AllTextures { get; } = [];
        public ObservableCollectionExtended<TFCPackageReference> SelectedTextureReferences { get; } = [];
        public ICollectionView TexturesView { get; }
        public IReadOnlyList<string> ClassFilterOptions { get; } = ["All Classes", "Texture2D", "LightMapTexture2D", "ShadowMapTexture2D", "TextureMovie"];

        #region Properties

        private string _windowTitle = "TFC Editor";
        public string WindowTitle
        {
            get => _windowTitle;
            set => SetProperty(ref _windowTitle, value);
        }

        private bool _hasLoadedTfc;
        public bool HasLoadedTfc
        {
            get => _hasLoadedTfc;
            set => SetProperty(ref _hasLoadedTfc, value);
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool _progressIndeterminate = true;
        public bool ProgressIndeterminate
        {
            get => _progressIndeterminate;
            set => SetProperty(ref _progressIndeterminate, value);
        }

        private int _progressMax = 100;
        public int ProgressMax
        {
            get => _progressMax;
            set => SetProperty(ref _progressMax, value);
        }

        private int _progressValue;
        public int ProgressValue
        {
            get => _progressValue;
            set => SetProperty(ref _progressValue, value);
        }

        private string _statusText = "Open a .tfc file to view textures, extract assets, and clean unused data.";
        public string StatusText
        {
            get => _statusText;
            set => SetProperty(ref _statusText, value);
        }

        private string _loadedTfcFileName;
        public string LoadedTfcFileName
        {
            get => _loadedTfcFileName;
            set => SetProperty(ref _loadedTfcFileName, value);
        }

        private string _loadedTfcMetaText;
        public string LoadedTfcMetaText
        {
            get => _loadedTfcMetaText;
            set => SetProperty(ref _loadedTfcMetaText, value);
        }

        private string _storageSummaryText;
        public string StorageSummaryText
        {
            get => _storageSummaryText;
            set => SetProperty(ref _storageSummaryText, value);
        }

        private string _scanFoldersHeader = "Scan Folders";
        public string ScanFoldersHeader
        {
            get => _scanFoldersHeader;
            set => SetProperty(ref _scanFoldersHeader, value);
        }

        private bool _hasWarnings;
        public bool HasWarnings
        {
            get => _hasWarnings;
            set => SetProperty(ref _hasWarnings, value);
        }

        private string _warningsButtonText;
        public string WarningsButtonText
        {
            get => _warningsButtonText;
            set => SetProperty(ref _warningsButtonText, value);
        }

        private ScanFolderItem _selectedScanFolder;
        public ScanFolderItem SelectedScanFolder
        {
            get => _selectedScanFolder;
            set
            {
                if (SetProperty(ref _selectedScanFolder, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }

        private string _filterText = "";
        public string FilterText
        {
            get => _filterText;
            set
            {
                if (SetProperty(ref _filterText, value))
                {
                    TexturesView.Refresh();
                    UpdateFilterCount();
                }
            }
        }

        private string _selectedClassFilter = "All Classes";
        public string SelectedClassFilter
        {
            get => _selectedClassFilter;
            set
            {
                if (SetProperty(ref _selectedClassFilter, value))
                {
                    TexturesView.Refresh();
                    UpdateFilterCount();
                }
            }
        }

        private string _filterCountText = "";
        public string FilterCountText
        {
            get => _filterCountText;
            set => SetProperty(ref _filterCountText, value);
        }

        private TFCTextureEntry _selectedTexture;
        public TFCTextureEntry SelectedTexture
        {
            get => _selectedTexture;
            set
            {
                if (SetProperty(ref _selectedTexture, value))
                {
                    LoadSelectedTexturePreview();
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        private TFCPackageReference _selectedPackageReference;
        public TFCPackageReference SelectedPackageReference
        {
            get => _selectedPackageReference;
            set
            {
                if (SetProperty(ref _selectedPackageReference, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool ShowTextureViewer => SelectedTexture != null && !SelectedTexture.IsMovie;
        public bool ShowMovieInfo => SelectedTexture != null && SelectedTexture.IsMovie;
        public bool ShowEmptyPreviewHint => SelectedTexture == null;

        public string SelectedMovieDetails => SelectedTexture is { IsMovie: true } m
            ? $"Offset: {m.FirstOffsetHex}   |   Size: {FileSize.FormatSize(m.TotalTfcBytes)}"
            : "";

        public string ReferencesHeaderText => SelectedTexture == null
            ? "Referencing Packages"
            : $"Referencing Packages ({SelectedTexture.ReferenceCount})";

        #endregion

        #region Commands

        public ICommand OpenTfcCommand { get; private set; }
        public ICommand RescanCommand { get; private set; }
        public ICommand OpenContainingFolderCommand { get; private set; }
        public ICommand AddScanFolderCommand { get; private set; }
        public ICommand RemoveScanFolderCommand { get; private set; }
        public ICommand ChangePrimaryFolderCommand { get; private set; }
        public ICommand ExtractSelectedCommand { get; private set; }
        public ICommand ExtractAllCommand { get; private set; }
        public ICommand CleanNoPccEditsCommand { get; private set; }
        public ICommand CompactInPlaceCommand { get; private set; }
        public ICommand CancelOperationCommand { get; private set; }
        public ICommand OpenPrimaryInPackageEditorCommand { get; private set; }
        public ICommand OpenSelectedReferenceInPackageEditorCommand { get; private set; }

        #endregion

        public TFCEditorWindow() : base("TFC Editor", true)
        {
            TexturesView = CollectionViewSource.GetDefaultView(AllTextures);
            TexturesView.Filter = FilterTexturePredicate;

            LoadCommands();
            InitializeComponent();

            RecentsController.ConfigureGameTabs([MEGame.ME2, MEGame.ME3, MEGame.LE1, MEGame.LE2, MEGame.LE3, MEGame.LMP], MEGame.LE3);
            RecentsController.InitRecentControl(RecentsToolName, Recents_MenuItem, OpenRecentTfc,
                "Texture File Cache (*.tfc)|*.tfc");
        }

        private void LoadCommands()
        {
            OpenTfcCommand = new GenericCommand(BrowseAndOpenTfc, () => !IsBusy);
            RescanCommand = new GenericCommand(() => _ = RescanAsync(), () => !IsBusy && !string.IsNullOrEmpty(_currentTfcPath));
            OpenContainingFolderCommand = new GenericCommand(OpenContainingFolder, () => !string.IsNullOrEmpty(_currentTfcPath) && File.Exists(_currentTfcPath));
            AddScanFolderCommand = new GenericCommand(AddScanFolder, () => !IsBusy && HasLoadedTfc);
            RemoveScanFolderCommand = new GenericCommand(RemoveScanFolder, () => !IsBusy && SelectedScanFolder is { IsPrimary: false });
            ChangePrimaryFolderCommand = new GenericCommand(ChangePrimaryFolder, () => !IsBusy && HasLoadedTfc);
            ExtractSelectedCommand = new GenericCommand(ExtractSelected, () => !IsBusy && _currentScan != null && GetSelectedTextures().Count > 0);
            ExtractAllCommand = new GenericCommand(ExtractAll, () => !IsBusy && _currentScan != null && AllTextures.Count > 0);
            CleanNoPccEditsCommand = new GenericCommand(() => OpenCleanCompactDialog(TFCOperationChoice.CleanNoPccEdits), () => !IsBusy && _currentScan != null);
            CompactInPlaceCommand = new GenericCommand(() => OpenCleanCompactDialog(TFCOperationChoice.CompactTailPack), () => !IsBusy && _currentScan != null);
            CancelOperationCommand = new GenericCommand(() => _operationCts?.Cancel(), () => IsBusy && _operationCts != null);
            OpenPrimaryInPackageEditorCommand = new GenericCommand(() => OpenReferenceInPackageEditor(SelectedTexture?.PrimaryReference), () => SelectedTexture?.PrimaryReference != null);
            OpenSelectedReferenceInPackageEditorCommand = new GenericCommand(() => OpenReferenceInPackageEditor(SelectedPackageReference), () => SelectedPackageReference != null);
        }

        public void LoadFile(string tfcPath)
        {
            if (string.IsNullOrWhiteSpace(tfcPath) || !File.Exists(tfcPath))
            {
                MessageBox.Show(this, $"TFC file not found:\n{tfcPath}", "TFC Editor", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string fullPath = Path.GetFullPath(tfcPath);
            _currentTfcPath = fullPath;
            var defaultFolders = TFCEditorService.DetectDefaultScanFolders(fullPath);
            _primaryScanFolder = defaultFolders.FirstOrDefault();

            var folders = new List<ScanFolderItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < defaultFolders.Count; i++)
            {
                string f = defaultFolders[i];
                if (seen.Add(f))
                {
                    folders.Add(new ScanFolderItem
                    {
                        FolderPath = f,
                        IsPrimary = i == 0,
                        IsAutoDetectedSibling = i > 0
                    });
                }
            }

            foreach (string savedExtra in LoadSavedExtraFolders(fullPath))
            {
                if (Directory.Exists(savedExtra) && seen.Add(savedExtra))
                {
                    folders.Add(new ScanFolderItem { FolderPath = savedExtra, IsPrimary = false, IsAutoDetectedSibling = false });
                }
            }

            ScanFolders.ReplaceAll(folders);
            UpdateScanFoldersHeader();

            HasLoadedTfc = true;
            WindowTitle = $"TFC Editor - {Path.GetFileName(fullPath)}";
            LoadedTfcFileName = Path.GetFileName(fullPath);
            TexturePreview_ExportLoader.ExplicitTfcPath = fullPath;

            _ = RescanAsync(addToRecents: true);
        }

        private void OpenRecentTfc(string path)
        {
            if (File.Exists(path))
                LoadFile(path);
            else
                MessageBox.Show(this, $"File no longer exists:\n{path}", "TFC Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        public void PropogateRecentsChange(string propogationToolSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            if (propogationToolSource == RecentsToolName)
                RecentsController.PropogateRecentsChange(false, newRecents);
        }

        private void BrowseAndOpenTfc()
        {
            var ofd = new OpenFileDialog
            {
                Title = "Select Texture File Cache (.tfc)",
                Filter = "Texture File Cache (*.tfc)|*.tfc",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(ofd, this) == true)
            {
                LoadFile(ofd.FileName);
            }
        }

        private async Task RescanAsync(bool addToRecents = false)
        {
            if (string.IsNullOrEmpty(_currentTfcPath) || IsBusy)
                return;

            ClearPreview();
            IsBusy = true;
            ProgressIndeterminate = true;
            StatusText = $"Scanning folders for references to {Path.GetFileName(_currentTfcPath)}...";
            _operationCts = new CancellationTokenSource();
            var ct = _operationCts.Token;

            string tfcPath = _currentTfcPath;
            var folderPaths = ScanFolders.Select(f => f.FolderPath).ToList();

            try
            {
                var result = await Task.Run(() => TFCEditorService.ScanTfc(
                    tfcPath,
                    folderPaths,
                    (msg, done, total) => Dispatcher.InvokeAsync(() =>
                    {
                        StatusText = msg;
                        if (total > 0)
                        {
                            ProgressIndeterminate = false;
                            ProgressMax = total;
                            ProgressValue = Math.Min(done, total);
                        }
                        else
                        {
                            ProgressIndeterminate = true;
                        }
                    }),
                    ct), ct);

                ApplyScanResult(result);

                if (addToRecents)
                {
                    MEGame recentGame = result.DetectedGame != MEGame.Unknown ? result.DetectedGame : MEGame.LE3;
                    RecentsController.AddRecent(tfcPath, false, recentGame);
                    RecentsController.SaveRecentList(true);
                }
            }
            catch (OperationCanceledException)
            {
                StatusText = "Scan cancelled.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Error scanning TFC:\n{ex.Message}", "TFC Editor", MessageBoxButton.OK, MessageBoxImage.Error);
                StatusText = $"Scan failed: {ex.Message}";
            }
            finally
            {
                _operationCts?.Dispose();
                _operationCts = null;
                IsBusy = false;
                ProgressIndeterminate = false;
            }
        }

        private void ApplyScanResult(TFCScanResult result)
        {
            _currentScan = result;
            AllTextures.ReplaceAll(result.Textures);
            TexturesView.Refresh();
            UpdateFilterCount();

            string gameLabel = result.DetectedGame != MEGame.Unknown ? result.DetectedGame.ToString() : "Unknown Game";
            LoadedTfcFileName = Path.GetFileName(result.TfcPath);
            LoadedTfcMetaText = $"({gameLabel})   GUID: {result.TfcGuid}   |   {result.ScannedPackageCount} package(s) scanned   |   {result.Textures.Count} texture(s)   |   {result.TfcPath}";

            double usedPct = result.FileSize > 0 ? (result.UsedBytes * 100.0 / result.FileSize) : 100.0;
            string interiorDetail = result.InteriorGapCount == 0
                ? "0 B"
                : result.InteriorNonZeroUnusedBytes > 0
                    ? $"{FileSize.FormatSize(result.InteriorUnusedBytes)} ({result.InteriorGapCount} gap{(result.InteriorGapCount == 1 ? "" : "s")}, {FileSize.FormatSize(result.InteriorNonZeroUnusedBytes)} non-zero)"
                    : $"{FileSize.FormatSize(result.InteriorUnusedBytes)} ({result.InteriorGapCount} gap{(result.InteriorGapCount == 1 ? "" : "s")}, already zeroed)";

            StorageSummaryText =
                $"Total: {FileSize.FormatSize(result.FileSize)}   |   " +
                $"Used: {FileSize.FormatSize(result.UsedBytes)} ({usedPct:0.0}%)   |   " +
                $"Interior Unused: {interiorDetail}   |   " +
                $"Trailing Unused: {FileSize.FormatSize(result.TrailingUnusedBytes)}";

            HasWarnings = result.Warnings.Count > 0;
            WarningsButtonText = $"Warnings ({result.Warnings.Count})";

            RenderStorageMap();
            StatusText = $"Loaded {Path.GetFileName(result.TfcPath)} — {result.Textures.Count} texture(s), {FileSize.FormatSize(result.TotalUnusedBytes)} unused.";

            if (AllTextures.Count > 0)
                SelectedTexture = AllTextures[0];
        }

        private void RenderStorageMap()
        {
            if (StorageMapCanvas == null)
                return;

            StorageMapCanvas.Children.Clear();
            if (_currentScan == null || _currentScan.FileSize <= 0)
                return;

            double width = StorageMapCanvas.ActualWidth;
            double height = StorageMapCanvas.ActualHeight;
            if (width <= 1 || height <= 1)
                return;

            long total = _currentScan.FileSize;

            // Base fill: Used (blue)
            var usedBg = new Rectangle
            {
                Width = width,
                Height = height,
                Fill = new SolidColorBrush(Color.FromRgb(0x2B, 0x8C, 0xBE)),
                ToolTip = $"Used TFC data: {FileSize.FormatSize(_currentScan.UsedBytes)} of {FileSize.FormatSize(total)}"
            };
            StorageMapCanvas.Children.Add(usedBg);

            // Overlay unused regions so even tiny gaps remain visible (min 1.5px)
            Brush nonZeroBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
            Brush zeroedBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            Brush trailingBrush = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));

            foreach (var region in _currentScan.UnusedRegions)
            {
                double x = (double)region.Offset / total * width;
                double w = Math.Max(1.5, (double)region.Length / total * width);
                if (x + w > width)
                    w = Math.Max(1.0, width - x);

                Brush fill;
                string label;
                if (region.IsTrailing)
                {
                    fill = trailingBrush;
                    label = $"Trailing unused (truncatable): 0x{region.Offset:X8} - 0x{region.End:X8} ({FileSize.FormatSize(region.Length)})";
                }
                else if (region.NonZeroBytes > 0)
                {
                    fill = nonZeroBrush;
                    label = $"Interior unused (non-zero): 0x{region.Offset:X8} - 0x{region.End:X8} ({FileSize.FormatSize(region.Length)}, {FileSize.FormatSize(region.NonZeroBytes)} non-zero)";
                }
                else
                {
                    fill = zeroedBrush;
                    label = $"Interior unused (zeroed): 0x{region.Offset:X8} - 0x{region.End:X8} ({FileSize.FormatSize(region.Length)})";
                }

                var rect = new Rectangle
                {
                    Width = w,
                    Height = height,
                    Fill = fill,
                    ToolTip = label
                };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, 0);
                StorageMapCanvas.Children.Add(rect);
            }
        }

        private void StorageMapCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderStorageMap();

        private bool FilterTexturePredicate(object obj)
        {
            if (obj is not TFCTextureEntry entry)
                return false;

            if (!string.IsNullOrEmpty(SelectedClassFilter) && SelectedClassFilter != "All Classes")
            {
                if (!string.Equals(entry.ClassName, SelectedClassFilter, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            if (string.IsNullOrWhiteSpace(FilterText))
                return true;

            string q = FilterText.Trim();
            if (entry.ObjectName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                return true;
            if (entry.InstancedFullPath?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                return true;
            if (entry.PixelFormat?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                return true;
            if (entry.References.Any(r => r.PackageFileName.Contains(q, StringComparison.OrdinalIgnoreCase)))
                return true;

            return false;
        }

        private void UpdateFilterCount()
        {
            int shown = TexturesView.Cast<object>().Count();
            FilterCountText = shown == AllTextures.Count
                ? $"{AllTextures.Count} item(s)"
                : $"Showing {shown} of {AllTextures.Count}";
        }

        private void LoadSelectedTexturePreview()
        {
            ClearPreview();
            OnPropertyChanged(nameof(ShowTextureViewer));
            OnPropertyChanged(nameof(ShowMovieInfo));
            OnPropertyChanged(nameof(ShowEmptyPreviewHint));
            OnPropertyChanged(nameof(SelectedMovieDetails));
            OnPropertyChanged(nameof(ReferencesHeaderText));

            if (SelectedTexture == null)
            {
                SelectedTextureReferences.ClearEx();
                return;
            }

            SelectedTextureReferences.ReplaceAll(SelectedTexture.References);
            SelectedPackageReference = SelectedTexture.PrimaryReference;

            if (SelectedTexture.IsMovie)
                return;

            var primary = SelectedTexture.PrimaryReference;
            if (primary == null || !File.Exists(primary.PackagePath))
            {
                TexturePreview_ExportLoader.ShowStatusMessage("Referencing package not found on disk.");
                return;
            }

            try
            {
                _previewPackage = MEPackageHandler.UnsafePartialLoad(primary.PackagePath, e => e.UIndex == primary.ExportUIndex);
                ExportEntry export = _previewPackage.GetUExport(primary.ExportUIndex);
                TexturePreview_ExportLoader.ExplicitTfcPath = _currentTfcPath;
                TexturePreview_ExportLoader.LoadExport(export);
            }
            catch (Exception ex)
            {
                TexturePreview_ExportLoader.ShowStatusMessage($"Unable to preview texture:\n{ex.Message}");
            }
        }

        private void ClearPreview()
        {
            TexturePreview_ExportLoader?.UnloadExport();
            _previewPackage?.Dispose();
            _previewPackage = null;
        }

        private List<TFCTextureEntry> GetSelectedTextures()
        {
            if (Textures_DataGrid == null)
                return SelectedTexture != null ? [SelectedTexture] : [];
            return Textures_DataGrid.SelectedItems.OfType<TFCTextureEntry>().ToList();
        }

        private void ExtractSelected()
        {
            var selected = GetSelectedTextures();
            if (selected.Count == 0 || _currentScan == null)
                return;

            if (selected.Count == 1)
            {
                ExtractSingle(selected[0]);
            }
            else
            {
                _ = ExtractBatchAsync(selected);
            }
        }

        private void ExtractAll()
        {
            if (_currentScan == null || AllTextures.Count == 0)
                return;

            var filtered = TexturesView.Cast<TFCTextureEntry>().ToList();
            List<TFCTextureEntry> targets = AllTextures.ToList();
            if (filtered.Count > 0 && filtered.Count < AllTextures.Count)
            {
                var choice = MessageBox.Show(
                    this,
                    $"A filter is active ({filtered.Count} of {AllTextures.Count} textures shown).\n\nClick Yes to extract ALL {AllTextures.Count} textures in this TFC, or No to extract only the {filtered.Count} filtered textures.",
                    "Extract All Textures",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel)
                    return;
                if (choice == MessageBoxResult.No)
                    targets = filtered;
            }

            _ = ExtractBatchAsync(targets);
        }

        private void ExtractSingle(TFCTextureEntry entry)
        {
            var sfd = new SaveFileDialog
            {
                Title = $"Extract {entry.ObjectName}",
                Filter = entry.IsMovie
                    ? "Bink Video (*.bik)|*.bik"
                    : "PNG files (*.png)|*.png|DDS files (*.dds)|*.dds|TGA files (*.tga)|*.tga",
                FileName = entry.ObjectName + (entry.IsMovie ? ".bik" : ".png")
            };
            if (DirectoryMemory.ShowDialog(sfd, this) != true)
                return;

            try
            {
                TFCEditorService.ExtractEntryToFile(entry, _currentScan.TfcPath, sfd.FileName);
                StatusText = $"Extracted '{entry.ObjectName}' to {sfd.FileName}";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to extract '{entry.ObjectName}':\n{ex.Message}", "Extract Texture", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task ExtractBatchAsync(List<TFCTextureEntry> entries)
        {
            string defaultDir = Path.Combine(Path.GetDirectoryName(_currentScan.TfcPath) ?? "", $"{_currentScan.TfcName}_Extracted");
            var dlg = new TFCBatchExtractDialog(entries.Count, defaultDir) { Owner = this };
            if (dlg.ShowDialog() != true)
                return;

            string outFolder = dlg.OutputFolder;
            string ext = dlg.SelectedFormat;

            IsBusy = true;
            ProgressIndeterminate = false;
            ProgressMax = entries.Count;
            ProgressValue = 0;
            _operationCts = new CancellationTokenSource();
            var ct = _operationCts.Token;

            try
            {
                var result = await Task.Run(() => TFCEditorService.ExtractEntriesBatch(
                    entries,
                    _currentScan.TfcPath,
                    outFolder,
                    ext,
                    (msg, done, total) => Dispatcher.InvokeAsync(() =>
                    {
                        StatusText = msg;
                        ProgressMax = Math.Max(1, total);
                        ProgressValue = Math.Min(done, total);
                    }),
                    ct), ct);

                string summary = $"Extracted {result.ExtractedCount} of {entries.Count} item(s) to:\n{outFolder}";
                if (result.Failures.Count > 0)
                {
                    summary += $"\n\n{result.Failures.Count} item(s) failed:\n" +
                               string.Join("\n", result.Failures.Take(10).Select(f => $"• {f.TextureName}: {f.Error}"));
                    if (result.Failures.Count > 10)
                        summary += $"\n...and {result.Failures.Count - 10} more.";
                }

                StatusText = $"Extracted {result.ExtractedCount}/{entries.Count} item(s).";
                MessageBox.Show(this, summary, "Extract Complete", MessageBoxButton.OK,
                    result.Failures.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (OperationCanceledException)
            {
                StatusText = "Extraction cancelled.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Batch extraction failed:\n{ex.Message}", "Extract Textures", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _operationCts?.Dispose();
                _operationCts = null;
                IsBusy = false;
            }
        }

        private async void OpenCleanCompactDialog(TFCOperationChoice initialChoice)
        {
            if (_currentScan == null || IsBusy)
                return;

            var dlg = new TFCCleanCompactDialog(_currentScan, initialChoice) { Owner = this };
            if (dlg.ShowDialog() != true)
                return;

            // Release any open preview package handle before writing to disk
            ClearPreview();

            IsBusy = true;
            ProgressIndeterminate = true;
            _operationCts = new CancellationTokenSource();
            var ct = _operationCts.Token;

            try
            {
                if (dlg.SelectedChoice == TFCOperationChoice.CleanNoPccEdits)
                {
                    bool zeroInterior = dlg.ZeroInteriorGaps;
                    bool updateToc = dlg.UpdateToc;
                    bool createBackup = dlg.CreateBackup;

                    var cleanResult = await Task.Run(() => TFCEditorService.CleanUnusedNoPccEdits(
                        _currentScan,
                        zeroInterior,
                        updateToc,
                        (msg, done, total) => Dispatcher.InvokeAsync(() =>
                        {
                            StatusText = msg;
                            if (total > 0)
                            {
                                ProgressIndeterminate = false;
                                ProgressMax = total;
                                ProgressValue = Math.Min(done, total);
                            }
                            else
                            {
                                ProgressIndeterminate = true;
                            }
                        }),
                        ct,
                        createBackup: createBackup), ct);

                    string msg =
                        $"Cleaned '{Path.GetFileName(_currentScan.TfcPath)}' without modifying any PCC files.\n\n" +
                        $"Size: {FileSize.FormatSize(cleanResult.OriginalSize)} -> {FileSize.FormatSize(cleanResult.NewSize)} (truncated {FileSize.FormatSize(cleanResult.TruncatedBytes)})\n" +
                        $"Interior unused zero-filled: {FileSize.FormatSize(cleanResult.ZeroedInteriorBytes)}";
                    if (!string.IsNullOrEmpty(cleanResult.BackupTfcPath))
                        msg += $"\nBackup saved to: {cleanResult.BackupTfcPath}";
                    if (cleanResult.UpdatedTocFiles.Count > 0)
                        msg += $"\nUpdated TOC file(s): {cleanResult.UpdatedTocFiles.Count}";

                    MessageBox.Show(this, msg, "Clean Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    TFCCompactPlan plan = dlg.SelectedCompactPlan;
                    bool updateToc = dlg.UpdateToc;
                    bool createBackup = dlg.CreateBackup;

                    var compactResult = await Task.Run(() => TFCEditorService.CompactInPlace(
                        _currentScan,
                        plan,
                        zeroRemainingGaps: true,
                        updateToc: updateToc,
                        (msg, done, total) => Dispatcher.InvokeAsync(() =>
                        {
                            StatusText = msg;
                            if (total > 0)
                            {
                                ProgressIndeterminate = false;
                                ProgressMax = total;
                                ProgressValue = Math.Min(done, total);
                            }
                        }),
                        ct,
                        createBackup: createBackup), ct);

                    string modeName = compactResult.Strategy == TFCCompactStrategy.TailPack ? "Tail-Pack" : "Full Compact";
                    string msg =
                        $"Compacted '{Path.GetFileName(_currentScan.TfcPath)}' ({modeName}).\n\n" +
                        $"Size: {FileSize.FormatSize(compactResult.OriginalSize)} -> {FileSize.FormatSize(compactResult.NewSize)} (saved {FileSize.FormatSize(compactResult.BytesSaved)})\n" +
                        $"Chunks relocated: {compactResult.MovedChunkCount}\n" +
                        $"PCC files updated: {compactResult.ModifiedPackageCount} of {_currentScan.ScannedPackageCount} scanned";
                    if (!string.IsNullOrEmpty(compactResult.BackupTfcPath))
                        msg += $"\nBackup saved to: {compactResult.BackupTfcPath}" +
                               (compactResult.BackupPackagePaths.Count > 0 ? $" (+ {compactResult.BackupPackagePaths.Count} .pcc.bak file(s))" : "");
                    if (compactResult.UpdatedTocFiles.Count > 0)
                        msg += $"\nUpdated TOC file(s): {compactResult.UpdatedTocFiles.Count}";

                    MessageBox.Show(this, msg, "Compact Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (OperationCanceledException)
            {
                StatusText = "Operation cancelled.";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Operation failed:\n{ex.Message}", "TFC Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _operationCts?.Dispose();
                _operationCts = null;
                IsBusy = false;
                ProgressIndeterminate = false;
            }

            // Rescan to display the updated layout and verify everything
            await RescanAsync();
        }

        private void AddScanFolder()
        {
            var dlg = new CommonOpenFileDialog("Select additional folder to scan (e.g. patch folder or another DLC)")
            {
                IsFolderPicker = true,
                EnsurePathExists = true
            };
            if (DirectoryMemory.ShowDialog(dlg, this) != CommonFileDialogResult.Ok)
                return;

            AddExtraScanFolderPath(dlg.FileName);
        }

        private void AddExtraScanFolderPath(string folderPath)
        {
            string normalized = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (ScanFolders.Any(f => string.Equals(f.FolderPath, normalized, StringComparison.OrdinalIgnoreCase)))
                return;

            ScanFolders.Add(new ScanFolderItem { FolderPath = normalized, IsPrimary = false, IsAutoDetectedSibling = false });
            SaveExtraFolders(_currentTfcPath, ScanFolders.Where(f => !f.IsPrimary && !f.IsAutoDetectedSibling).Select(f => f.FolderPath).ToList());
            UpdateScanFoldersHeader();
            _ = RescanAsync();
        }

        private void RemoveScanFolder()
        {
            if (SelectedScanFolder is not { IsPrimary: false } item)
                return;

            ScanFolders.Remove(item);
            SaveExtraFolders(_currentTfcPath, ScanFolders.Where(f => !f.IsPrimary && !f.IsAutoDetectedSibling).Select(f => f.FolderPath).ToList());
            UpdateScanFoldersHeader();
            _ = RescanAsync();
        }

        private void ChangePrimaryFolder()
        {
            var dlg = new CommonOpenFileDialog("Select primary DLC / package folder to scan")
            {
                IsFolderPicker = true,
                EnsurePathExists = true
            };
            if (DirectoryMemory.ShowDialog(dlg, this, fallback: _primaryScanFolder) != CommonFileDialogResult.Ok)
                return;

            string normalized = Path.GetFullPath(dlg.FileName).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _primaryScanFolder = normalized;

            var extras = ScanFolders.Where(f => !f.IsPrimary && !string.Equals(f.FolderPath, normalized, StringComparison.OrdinalIgnoreCase)).ToList();
            var updated = new List<ScanFolderItem> { new() { FolderPath = normalized, IsPrimary = true } };
            updated.AddRange(extras);
            ScanFolders.ReplaceAll(updated);
            UpdateScanFoldersHeader();
            _ = RescanAsync();
        }

        private void UpdateScanFoldersHeader()
        {
            int liveSiblingCount = ScanFolders.Count(f => f.IsAutoDetectedSibling);
            int extraCount = ScanFolders.Count(f => !f.IsPrimary && !f.IsAutoDetectedSibling);
            var parts = new List<string> { "1 primary DLC" };
            if (liveSiblingCount > 0)
                parts.Add($"{liveSiblingCount} live DLC_MOD folder{(liveSiblingCount == 1 ? "" : "s")}");
            if (extraCount > 0)
                parts.Add($"{extraCount} extra folder{(extraCount == 1 ? "" : "s")}");
            ScanFoldersHeader = $"Scan Folders ({string.Join(" + ", parts)} — add external patch folders here)";
        }

        private void OpenContainingFolder()
        {
            if (!string.IsNullOrEmpty(_currentTfcPath) && File.Exists(_currentTfcPath))
            {
                Process.Start("explorer.exe", $"/select,\"{_currentTfcPath}\"");
            }
        }

        private void OpenReferenceInPackageEditor(TFCPackageReference reference)
        {
            if (reference == null || !File.Exists(reference.PackagePath))
                return;

            var pe = new PackageEditorWindow();
            pe.Show();
            pe.LoadFile(reference.PackagePath, reference.ExportUIndex);
            pe.Activate();
        }

        private void ViewWarnings_Click(object sender, RoutedEventArgs e)
        {
            if (_currentScan == null || _currentScan.Warnings.Count == 0)
                return;

            string text = string.Join("\n\n", _currentScan.Warnings.Take(50).Select(w => $"{Path.GetFileName(w.PackagePath)}: {w.Message}\n({w.PackagePath})"));
            if (_currentScan.Warnings.Count > 50)
                text += $"\n\n...and {_currentScan.Warnings.Count - 50} more warnings.";

            MessageBox.Show(this, text, $"Scan Warnings ({_currentScan.Warnings.Count})", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void CopyFullPath_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTexture != null)
            {
                Clipboard.SetText(SelectedTexture.InstancedFullPath);
                StatusText = $"Copied '{SelectedTexture.InstancedFullPath}' to clipboard.";
            }
        }

        private void Textures_DataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            CommandManager.InvalidateRequerySuggested();
        }

        private void Textures_DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedTexture?.PrimaryReference != null)
                OpenReferenceInPackageEditor(SelectedTexture.PrimaryReference);
        }

        private void References_DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SelectedPackageReference != null)
                OpenReferenceInPackageEditor(SelectedPackageReference);
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var dropped = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (dropped != null && dropped.Length > 0 &&
                    (dropped.Any(f => f.EndsWith(".tfc", StringComparison.OrdinalIgnoreCase)) ||
                     (HasLoadedTfc && dropped.Any(Directory.Exists))))
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                    return;
                }
            }
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (IsBusy || !e.Data.GetDataPresent(DataFormats.FileDrop))
                return;

            var dropped = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (dropped == null || dropped.Length == 0)
                return;

            string tfc = dropped.FirstOrDefault(f => f.EndsWith(".tfc", StringComparison.OrdinalIgnoreCase) && File.Exists(f));
            if (tfc != null)
            {
                LoadFile(tfc);
                return;
            }

            if (HasLoadedTfc)
            {
                bool addedAny = false;
                foreach (string dir in dropped.Where(Directory.Exists))
                {
                    string normalized = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!ScanFolders.Any(f => string.Equals(f.FolderPath, normalized, StringComparison.OrdinalIgnoreCase)))
                    {
                        ScanFolders.Add(new ScanFolderItem { FolderPath = normalized, IsPrimary = false });
                        addedAny = true;
                    }
                }
                if (addedAny)
                {
                    SaveExtraFolders(_currentTfcPath, ScanFolders.Where(f => !f.IsPrimary && !f.IsAutoDetectedSibling).Select(f => f.FolderPath).ToList());
                    UpdateScanFoldersHeader();
                    _ = RescanAsync();
                }
            }
        }

        private void Exit_Click(object sender, RoutedEventArgs e) => Close();

        private void Window_Closed(object sender, EventArgs e)
        {
            _operationCts?.Cancel();
            _operationCts?.Dispose();
            ClearPreview();
            TexturePreview_ExportLoader?.Dispose();
            RecentsController?.Dispose();
        }

        #region Persisted Extra Scan Folders per TFC

        private static List<string> LoadSavedExtraFolders(string tfcPath)
        {
            try
            {
                if (!File.Exists(SavedExtraFoldersPath))
                    return [];
                var dict = JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(File.ReadAllText(SavedExtraFoldersPath));
                if (dict != null)
                {
                    foreach (var kv in dict)
                    {
                        if (string.Equals(kv.Key, tfcPath, StringComparison.OrdinalIgnoreCase))
                            return kv.Value ?? [];
                    }
                }
            }
            catch
            {
                // Ignore corrupt preference cache
            }
            return [];
        }

        private static void SaveExtraFolders(string tfcPath, List<string> extraFolders)
        {
            if (string.IsNullOrWhiteSpace(tfcPath))
                return;
            try
            {
                var dict = File.Exists(SavedExtraFoldersPath)
                    ? JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(File.ReadAllText(SavedExtraFoldersPath)) ?? new(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

                var caseInsensitive = new Dictionary<string, List<string>>(dict, StringComparer.OrdinalIgnoreCase);
                if (extraFolders.Count == 0)
                    caseInsensitive.Remove(tfcPath);
                else
                    caseInsensitive[tfcPath] = extraFolders;

                Directory.CreateDirectory(Path.GetDirectoryName(SavedExtraFoldersPath)!);
                File.WriteAllText(SavedExtraFoldersPath, JsonConvert.SerializeObject(caseInsensitive, Formatting.Indented));
            }
            catch
            {
                // Best-effort persistence
            }
        }

        #endregion
    }
}
