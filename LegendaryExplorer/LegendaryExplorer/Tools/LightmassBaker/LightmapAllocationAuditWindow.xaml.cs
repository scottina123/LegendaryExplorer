using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using LegendaryExplorer.Lightmaps.Game;
using LegendaryExplorer.Lightmaps.Lightmass;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.LightmassBaker;

public sealed class AuditPackageItem(string path, IMEPackage livePackage = null)
{
    public string Path { get; } = path ?? "";
    public IMEPackage LivePackage { get; } = livePackage;
    public string FileName => !string.IsNullOrWhiteSpace(Path) ? System.IO.Path.GetFileName(Path) : "(In-memory package)";
    public string DisplayText => LivePackage != null && !string.IsNullOrWhiteSpace(Path)
        ? $"{FileName}  (open)  —  {System.IO.Path.GetDirectoryName(Path)}"
        : !string.IsNullOrWhiteSpace(Path)
            ? $"{FileName}  —  {System.IO.Path.GetDirectoryName(Path)}"
            : "(In-memory package)";
}

/// <summary>
/// Read-only audit window that scans one or more cooked packages for duplicate and potentially
/// overlapping StaticMeshComponent baked 2D lightmap atlas allocations.
/// </summary>
public partial class LightmapAllocationAuditWindow : TrackingNotifyPropertyChangedWindowBase
{
    private const string FilterAllConflicts = "All conflicts";
    private const string FilterExactDuplicate = "Exact duplicate";
    private const string FilterPotentialOverlap = "Potential overlap";
    private const string FilterAllPackages = "All packages";

    private readonly WeakReference<PackageEditorWindow> sourceEditor;
    private readonly Func<string, int, bool> focusInLevelEditor;
    private readonly List<LightmapConflictRow> allRows = [];
    private CancellationTokenSource scanCts;
    private bool hasCompletedScan;

    public ObservableCollectionExtended<AuditPackageItem> PackageFiles { get; } = [];
    public ObservableCollectionExtended<LightmapAuditDiagnostic> Diagnostics { get; } = [];
    public ObservableCollectionExtended<string> PackageFilterOptions { get; } = [FilterAllPackages];
    public IReadOnlyList<string> ConflictTypeFilterOptions { get; } =
    [
        FilterAllConflicts,
        FilterExactDuplicate,
        FilterPotentialOverlap
    ];

    public ICollectionView FilteredRowsView { get; }

    private bool isPackagePanelExpanded = true;
    public bool IsPackagePanelExpanded
    {
        get => isPackagePanelExpanded;
        set => SetProperty(ref isPackagePanelExpanded, value);
    }

    public string PackageScopeHeader => PackageFiles.Count switch
    {
        0 => "Packages to Audit (drop .pcc files or click Add Files...)",
        1 => $"Packages to Audit (1 package: {PackageFiles[0].FileName})",
        _ => $"Packages to Audit ({PackageFiles.Count} packages)"
    };

    private bool isScanning;
    public bool IsScanning
    {
        get => isScanning;
        private set
        {
            if (SetProperty(ref isScanning, value))
            {
                OnPropertyChanged(nameof(IsNotScanning));
                OnPropertyChanged(nameof(CanScan));
                OnPropertyChanged(nameof(ScanningProgressVisibility));
            }
        }
    }

    public bool IsNotScanning => !IsScanning;
    public bool CanScan => !IsScanning && PackageFiles.Count > 0;
    public Visibility ScanningProgressVisibility => IsScanning ? Visibility.Visible : Visibility.Collapsed;

    private string coordinateToleranceText = "0.0001";
    public string CoordinateToleranceText
    {
        get => coordinateToleranceText;
        set => SetProperty(ref coordinateToleranceText, value);
    }

    private string overlapMinPixelsText = "0.5";
    public string OverlapMinPixelsText
    {
        get => overlapMinPixelsText;
        set => SetProperty(ref overlapMinPixelsText, value);
    }

    private string searchText = "";
    public string SearchText
    {
        get => searchText;
        set
        {
            if (SetProperty(ref searchText, value))
                RefreshFilter();
        }
    }

    private string selectedConflictTypeFilter = FilterAllConflicts;
    public string SelectedConflictTypeFilter
    {
        get => selectedConflictTypeFilter;
        set
        {
            if (SetProperty(ref selectedConflictTypeFilter, value))
                RefreshFilter();
        }
    }

    private string selectedPackageFilter = FilterAllPackages;
    public string SelectedPackageFilter
    {
        get => selectedPackageFilter;
        set
        {
            if (SetProperty(ref selectedPackageFilter, value))
                RefreshFilter();
        }
    }

    private bool groupByConflict;
    public bool GroupByConflict
    {
        get => groupByConflict;
        set
        {
            if (SetProperty(ref groupByConflict, value))
                ApplyGrouping();
        }
    }

    private LightmapConflictRow selectedRow;
    public LightmapConflictRow SelectedRow
    {
        get => selectedRow;
        set
        {
            if (SetProperty(ref selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedRow));
                OnPropertyChanged(nameof(SelectedDetailHeader));
                OnPropertyChanged(nameof(SelectedDetailText));
            }
        }
    }

    public bool HasSelectedRow => SelectedRow != null;
    public bool HasAnyRows => allRows.Count > 0;
    public Visibility FocusInLevelEditorVisibility => focusInLevelEditor != null ? Visibility.Visible : Visibility.Collapsed;

    public string SelectedDetailHeader => SelectedRow == null
        ? "Select a conflict row to inspect full component paths, coordinates, and resolved texture identities."
        : $"{SelectedRow.ConflictTypeDisplay} — {SelectedRow.GroupDisplay} — {SelectedRow.PackageFileName} #{SelectedRow.ExportIndex}";

    public string SelectedDetailText => SelectedRow == null ? "" : BuildDetailText(SelectedRow);

    public string DiagnosticsTabHeader => $"Diagnostics & Warnings ({Diagnostics.Count})";

    private string statusText = "Add one or more cooked packages and click Scan Packages.";
    public string StatusText
    {
        get => statusText;
        private set => SetProperty(ref statusText, value);
    }

    public Visibility EmptyResultsVisibility => !IsScanning && FilteredRowsView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;

    public string EmptyResultsText
    {
        get
        {
            if (!hasCompletedScan)
                return "Click Scan Packages to audit baked 2D lightmap allocations.";
            if (allRows.Count == 0)
                return "No duplicate or potentially overlapping baked lightmap allocations detected.";
            return "No conflict rows match the current filter.";
        }
    }

    public LightmapAllocationAuditWindow(PackageEditorWindow sourcePackageEditor = null, Func<string, int, bool> focusInLevelEditor = null)
        : base("Lightmap Allocation Audit", true)
    {
        sourceEditor = sourcePackageEditor != null ? new WeakReference<PackageEditorWindow>(sourcePackageEditor) : null;
        this.focusInLevelEditor = focusInLevelEditor;
        FilteredRowsView = CollectionViewSource.GetDefaultView(allRows);
        FilteredRowsView.Filter = FilterRow;

        PackageFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(PackageScopeHeader));
            OnPropertyChanged(nameof(CanScan));
        };

        DataContext = this;
        InitializeComponent();
    }

    /// <summary>Opens the audit window pre-populated with a live package from Package Editor and scans immediately.</summary>
    public static LightmapAllocationAuditWindow OpenForPackage(PackageEditorWindow owner, IMEPackage package)
    {
        var window = new LightmapAllocationAuditWindow(owner) { Owner = owner };
        if (package != null)
        {
            window.AddLivePackage(package);
            window.IsPackagePanelExpanded = false;
        }

        window.Show();
        if (package != null)
            _ = window.RunScanAsync();
        return window;
    }

    /// <summary>Opens the audit window pre-populated with live open packages (e.g. from Level Editor) and optional viewport focus callback.</summary>
    public static LightmapAllocationAuditWindow OpenForPackages(
        Window owner,
        IEnumerable<IMEPackage> packages,
        Func<string, int, bool> focusInLevelEditor = null,
        bool autoScan = true)
    {
        var window = new LightmapAllocationAuditWindow(focusInLevelEditor: focusInLevelEditor) { Owner = owner };
        if (packages != null)
        {
            foreach (var pkg in packages)
                window.AddLivePackage(pkg);
            if (window.PackageFiles.Count > 0)
                window.IsPackagePanelExpanded = false;
        }

        window.Show();
        if (autoScan && window.PackageFiles.Count > 0)
            _ = window.RunScanAsync();
        return window;
    }

    /// <summary>Opens the audit window pre-populated with a list of package file paths (e.g. from Lightmass Baker).</summary>
    public static LightmapAllocationAuditWindow OpenForFiles(Window owner, IEnumerable<string> filePaths, bool autoScan = true)
    {
        var window = new LightmapAllocationAuditWindow { Owner = owner };
        window.AddPackagePaths(filePaths);
        window.Show();
        if (autoScan && window.PackageFiles.Count > 0)
            _ = window.RunScanAsync();
        return window;
    }

    public void AddLivePackage(IMEPackage package)
    {
        if (package == null) return;
        string path = string.IsNullOrWhiteSpace(package.FilePath) ? "" : NormalizePath(package.FilePath);
        if (!string.IsNullOrEmpty(path))
        {
            var existing = PackageFiles.FirstOrDefault(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                PackageFiles.Remove(existing);
        }

        PackageFiles.Add(new AuditPackageItem(path, package));
    }

    public void AddPackagePaths(IEnumerable<string> paths)
    {
        if (paths == null) return;
        var existing = PackageFiles
            .Where(p => !string.IsNullOrWhiteSpace(p.Path))
            .Select(p => p.Path)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var toAdd = new List<AuditPackageItem>();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full = NormalizePath(raw);
            if (existing.Add(full))
                toAdd.Add(new AuditPackageItem(full));
        }

        if (toAdd.Count > 0)
            PackageFiles.AddRange(toAdd);
    }

    private async Task RunScanAsync()
    {
        if (IsScanning || PackageFiles.Count == 0) return;

        if (!TryBuildOptions(out var options, out var error))
        {
            MessageBox.Show(this, error, "Baked Lightmap Allocation Audit", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        scanCts?.Cancel();
        scanCts?.Dispose();
        scanCts = new CancellationTokenSource();
        var ct = scanCts.Token;

        IsScanning = true;
        StatusText = "Starting lightmap allocation audit...";
        var itemsSnapshot = PackageFiles.ToList();
        var progress = new Progress<string>(msg => StatusText = msg);

        try
        {
            LightmapAuditReport report = await Task.Run(() =>
            {
                bool hasInMemoryWithoutPath = itemsSnapshot.Any(i => i.LivePackage != null && string.IsNullOrWhiteSpace(i.Path));
                if (hasInMemoryWithoutPath && itemsSnapshot.All(i => i.LivePackage != null))
                {
                    return LightmapAllocationAuditor.AuditPackages(
                        itemsSnapshot.Select(i => i.LivePackage),
                        options,
                        progress,
                        ct);
                }

                var openMap = new Dictionary<string, IMEPackage>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in itemsSnapshot)
                {
                    if (item.LivePackage != null && !string.IsNullOrWhiteSpace(item.Path))
                        openMap[item.Path] = item.LivePackage;
                }

                return LightmapAllocationAuditor.AuditFiles(
                    itemsSnapshot.Select(i => i.Path),
                    openMap,
                    options,
                    progress,
                    ct);
            }, ct);

            ApplyReport(report);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
            MessageBox.Show(this, $"Lightmap allocation audit failed:\n{ex.Message}", "Baked Lightmap Allocation Audit", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsScanning = false;
            OnPropertyChanged(nameof(EmptyResultsVisibility));
            OnPropertyChanged(nameof(EmptyResultsText));
        }
    }

    private void ApplyReport(LightmapAuditReport report)
    {
        hasCompletedScan = true;

        allRows.Clear();
        allRows.AddRange(report.Rows);

        Diagnostics.ClearEx();
        Diagnostics.AddRange(report.Diagnostics);
        OnPropertyChanged(nameof(DiagnosticsTabHeader));

        var packageNames = new List<string> { FilterAllPackages };
        packageNames.AddRange(report.Rows
            .Select(r => r.PackageFileName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

        string prevPkg = SelectedPackageFilter;
        PackageFilterOptions.ReplaceAll(packageNames);
        SelectedPackageFilter = packageNames.Contains(prevPkg, StringComparer.OrdinalIgnoreCase)
            ? packageNames.First(p => p.Equals(prevPkg, StringComparison.OrdinalIgnoreCase))
            : FilterAllPackages;

        SelectedRow = null;
        RefreshFilter();
        OnPropertyChanged(nameof(HasAnyRows));

        var s = report.Summary;
        string diagNote = report.Diagnostics.Count > 0 ? $", {report.Diagnostics.Count} diagnostics" : "";
        StatusText =
            $"Scanned {s.PackagesScanned} {(s.PackagesScanned == 1 ? "package" : "packages")}, " +
            $"{s.ComponentsScanned:N0} components ({s.Audited2DLodCount:N0} 2D LODs, {s.SkippedNon2DLodCount:N0} non-2D skipped) — " +
            $"{s.ExactDuplicateGroupCount:N0} exact duplicate {(s.ExactDuplicateGroupCount == 1 ? "group" : "groups")}, " +
            $"{s.PotentialOverlapGroupCount:N0} potential {(s.PotentialOverlapGroupCount == 1 ? "overlap" : "overlaps")} " +
            $"({s.TotalConflictRowCount:N0} rows{diagNote}).";
    }

    private bool TryBuildOptions(out LightmapAuditOptions options, out string error)
    {
        options = null;
        error = null;

        if (!float.TryParse(CoordinateToleranceText, NumberStyles.Float, CultureInfo.InvariantCulture, out float coordTol)
            || !float.IsFinite(coordTol) || coordTol < 0f)
        {
            error = "Coordinate tolerance must be a non-negative number (for example, 0.0001).";
            return false;
        }

        if (!float.TryParse(OverlapMinPixelsText, NumberStyles.Float, CultureInfo.InvariantCulture, out float minPx)
            || !float.IsFinite(minPx) || minPx < 0f)
        {
            error = "Minimum overlap (px) must be a non-negative number (for example, 0.5).";
            return false;
        }

        options = new LightmapAuditOptions
        {
            CoordinateTolerance = coordTol,
            OverlapMinPixels = minPx
        };
        return true;
    }

    private void RefreshFilter()
    {
        FilteredRowsView.Refresh();
        OnPropertyChanged(nameof(EmptyResultsVisibility));
        OnPropertyChanged(nameof(EmptyResultsText));
    }

    private void ApplyGrouping()
    {
        FilteredRowsView.GroupDescriptions.Clear();
        if (GroupByConflict)
            FilteredRowsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LightmapConflictRow.GroupDisplay)));
    }

    private bool FilterRow(object obj)
    {
        if (obj is not LightmapConflictRow row) return false;

        if (SelectedConflictTypeFilter == FilterExactDuplicate && row.ConflictType != LightmapConflictType.ExactDuplicate)
            return false;
        if (SelectedConflictTypeFilter == FilterPotentialOverlap && row.ConflictType != LightmapConflictType.PotentialOverlap)
            return false;

        if (!string.IsNullOrEmpty(SelectedPackageFilter)
            && !string.Equals(SelectedPackageFilter, FilterAllPackages, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(row.PackageFileName, SelectedPackageFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(SearchText))
            return true;

        string query = SearchText.Trim();
        return row.GroupId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.PackageFileName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.ActorName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.ComponentName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.ComponentFullPath.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.ExportIndex.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.StaticMeshName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.StaticMeshFullPath.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.MatchedLightmapTextures.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.AllLightmapTextures.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.ConflictingComponentsSummary.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildDetailText(LightmapConflictRow row)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Component path:   {row.ComponentFullPath} (Export #{row.ExportIndex}, LOD{row.LodIndex}, {row.LightMapType})");
        sb.AppendLine($"Owning actor:     {(string.IsNullOrEmpty(row.ActorFullPath) ? row.ActorName : row.ActorFullPath)}");
        sb.AppendLine($"StaticMesh:       {(string.IsNullOrEmpty(row.StaticMeshFullPath) ? row.StaticMeshName : row.StaticMeshFullPath)}");
        sb.AppendLine($"Package:          {row.PackageFilePath}");
        sb.AppendLine($"CoordinateScale:  {row.CoordinateScaleText}");
        sb.AppendLine($"CoordinateBias:   {row.CoordinateBiasText}");
        sb.AppendLine($"Atlas region:     {row.AtlasRegion}   |   Atlas size: {row.AtlasDimensions}");
        if (row.ConflictType == LightmapConflictType.PotentialOverlap)
            sb.AppendLine($"Overlap extent:   {row.OverlapRegion}");
        if (row.IsPartialTextureMatch)
            sb.AppendLine("Partial match:    Only a subset of this component's lightmap texture slots conflict.");

        sb.AppendLine("Referenced lightmap texture slots:");
        var matchedKeys = row.MatchedTextureDetails.Select(t => t.CanonicalKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var tex in row.AllTextureDetails)
        {
            string tag = matchedKeys.Contains(tex.CanonicalKey) ? "[CONFLICT]" : "[ok]      ";
            sb.AppendLine($"  Texture{tex.SlotIndex} {tag} {tex.InstancedFullPath} (#{tex.RawUIndex}) — {tex.IdentitySummary}");
        }

        return sb.ToString().TrimEnd();
    }

    private void NavigateToExport(string packageFilePath, int exportIndex)
    {
        if (exportIndex == 0) return;

        string normalizedTarget = string.IsNullOrWhiteSpace(packageFilePath) ? "" : NormalizePath(packageFilePath);

        // 1. Prefer the Package Editor window that launched this audit if it still has this package loaded.
        if (sourceEditor != null && sourceEditor.TryGetTarget(out var callerEditor) && callerEditor.IsLoaded && callerEditor.Pcc != null)
        {
            if (IsSamePackage(callerEditor.Pcc, normalizedTarget))
            {
                callerEditor.GoToNumber(exportIndex);
                callerEditor.RestoreAndBringToFront();
                return;
            }
        }

        // 2. Reuse any other open Package Editor window that already has this package open.
        if (!string.IsNullOrEmpty(normalizedTarget) && Application.Current != null)
        {
            foreach (var openEditor in Application.Current.Windows.OfType<PackageEditorWindow>())
            {
                if (openEditor.Pcc != null && IsSamePackage(openEditor.Pcc, normalizedTarget))
                {
                    openEditor.GoToNumber(exportIndex);
                    openEditor.RestoreAndBringToFront();
                    return;
                }
            }
        }

        // 3. Otherwise open a new Package Editor window for the target package.
        var matchingLive = PackageFiles.FirstOrDefault(p =>
            p.LivePackage != null && (string.IsNullOrEmpty(normalizedTarget) || string.Equals(p.Path, normalizedTarget, StringComparison.OrdinalIgnoreCase)));
        if (matchingLive?.LivePackage != null)
        {
            var editor = new PackageEditorWindow();
            editor.Show();
            editor.LoadPackage(matchingLive.LivePackage, exportIndex);
            editor.Activate();
            return;
        }

        if (!string.IsNullOrEmpty(normalizedTarget) && File.Exists(normalizedTarget))
        {
            var editor = new PackageEditorWindow();
            editor.Show();
            editor.LoadFile(normalizedTarget, exportIndex);
            editor.Activate();
            return;
        }

        MessageBox.Show(this, $"Cannot locate package file to open:\n{packageFilePath}", "Baked Lightmap Allocation Audit", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static bool IsSamePackage(IMEPackage pcc, string normalizedTargetPath)
    {
        if (string.IsNullOrEmpty(normalizedTargetPath))
            return string.IsNullOrWhiteSpace(pcc.FilePath);
        if (string.IsNullOrWhiteSpace(pcc.FilePath))
            return false;
        return string.Equals(NormalizePath(pcc.FilePath), normalizedTargetPath, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception)
        {
            return path;
        }
    }

    #region Event handlers

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = AppDirectories.GetOpenPackageDialog("Add cooked packages to audit");
        dialog.Multiselect = true;
        if (dialog.ShowDialog(this) == true)
            AddPackagePaths(dialog.FileNames);
    }

    private void AddStreamingLevels_Click(object sender, RoutedEventArgs e)
    {
        var existingPaths = PackageFiles.Select(p => p.Path).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (existingPaths.Count == 0)
        {
            MessageBox.Show(this, "Add a persistent level file first so its streaming levels can be discovered.", "Baked Lightmap Allocation Audit");
            return;
        }

        int before = PackageFiles.Count;
        var discovered = new List<string>();
        try
        {
            foreach (var p in existingPaths)
                discovered.AddRange(LightmassBakeJob.StreamingLevels(p));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not read streaming levels:\n{ex.Message}", "Baked Lightmap Allocation Audit", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        AddPackagePaths(discovered);
        int added = PackageFiles.Count - before;
        StatusText = $"Added {added} streaming {(added == 1 ? "level" : "levels")}.";
    }

    private void RemoveFiles_Click(object sender, RoutedEventArgs e)
    {
        var selected = PackageFilesList.SelectedItems.OfType<AuditPackageItem>().ToList();
        foreach (var item in selected)
            PackageFiles.Remove(item);
    }

    private void ClearFiles_Click(object sender, RoutedEventArgs e) => PackageFiles.ClearEx();

    private void Scan_Click(object sender, RoutedEventArgs e) => _ = RunScanAsync();

    private void CancelScan_Click(object sender, RoutedEventArgs e) => scanCts?.Cancel();

    private void OpenSelectedInPackageEditor_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow != null)
            NavigateToExport(SelectedRow.PackageFilePath, SelectedRow.ExportIndex);
    }

    private void FocusSelectedInLevelEditor_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow == null || focusInLevelEditor == null) return;
        if (!focusInLevelEditor(SelectedRow.PackageFilePath, SelectedRow.ExportIndex))
        {
            StatusText = $"Could not locate {SelectedRow.PackageFileName} #{SelectedRow.ExportIndex} in the open Level Editor scene.";
        }
    }

    private void ResultsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedRow != null)
            NavigateToExport(SelectedRow.PackageFilePath, SelectedRow.ExportIndex);
    }

    private void ResultsGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SelectedRow != null)
        {
            NavigateToExport(SelectedRow.PackageFilePath, SelectedRow.ExportIndex);
            e.Handled = true;
        }
    }

    private void ConflictingComponentsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ConflictingComponentsList.SelectedItem is ConflictingComponentReference target)
            NavigateToExport(target.PackageFilePath, target.ComponentUIndex);
    }

    private void DiagnosticsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DiagnosticsGrid.SelectedItem is LightmapAuditDiagnostic diag && diag.ExportIndex > 0)
        {
            var pkg = PackageFiles.FirstOrDefault(p => string.Equals(p.FileName, diag.PackageFileName, StringComparison.OrdinalIgnoreCase));
            if (pkg != null)
                NavigateToExport(pkg.Path, diag.ExportIndex);
        }
    }

    private void CopyComponentPath_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow != null)
            Clipboard.SetText(SelectedRow.ComponentFullPath);
    }

    private void CopyRowSummary_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow != null)
            Clipboard.SetText($"{SelectedRow.ConflictTypeDisplay} [{SelectedRow.GroupId}] {SelectedRow.PackageFileName} #{SelectedRow.ExportIndex} {SelectedRow.ComponentFullPath} (LOD{SelectedRow.LodIndex}) | {SelectedRow.MatchedLightmapTextures} | {SelectedRow.AtlasRegion}");
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var visibleRows = FilteredRowsView.Cast<LightmapConflictRow>().ToList();
        var rowsToExport = visibleRows.Count > 0 ? visibleRows : allRows;
        if (rowsToExport.Count == 0) return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Lightmap Allocation Audit to CSV",
            Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
            DefaultExt = ".csv",
            FileName = PackageFiles.Count == 1
                ? $"{Path.GetFileNameWithoutExtension(PackageFiles[0].FileName)}_lightmap_audit.csv"
                : "lightmap_allocation_audit.csv"
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            LightmapAllocationAuditCsvExporter.WriteCsv(dialog.FileName, rowsToExport);
            StatusText = $"Exported {rowsToExport.Count:N0} rows to {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to export CSV:\n{ex.Message}", "Baked Lightmap Allocation Audit", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (IsNotScanning && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!IsNotScanning || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            var packages = files.Where(f => Path.GetExtension(f).ToLowerInvariant() is ".pcc" or ".upk" or ".sfm" or ".u" or ".udk");
            AddPackagePaths(packages);
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        scanCts?.Cancel();
        scanCts?.Dispose();
        scanCts = null;
    }

    #endregion
}
