using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Textures;

namespace LegendaryExplorer.Tools.TFCEditor
{
    public enum TFCOperationChoice
    {
        CleanNoPccEdits,
        CompactTailPack,
        CompactFull
    }

    public partial class TFCCleanCompactDialog : Window, INotifyPropertyChanged
    {
        private readonly TFCScanResult _scan;
        private readonly TFCCompactPlan _tailPackPlan;
        private TFCCompactPlan _fullCompactPlan;
        private TFCCompactPlan _fullCompactDedupPlan;
        private bool _isComputingDedup;

        public TFCOperationChoice SelectedChoice
        {
            get
            {
                if (IsTailPackMode) return TFCOperationChoice.CompactTailPack;
                if (IsFullCompactMode) return TFCOperationChoice.CompactFull;
                return TFCOperationChoice.CleanNoPccEdits;
            }
        }

        public TFCCompactPlan SelectedCompactPlan => SelectedChoice switch
        {
            TFCOperationChoice.CompactTailPack => _tailPackPlan,
            TFCOperationChoice.CompactFull => DeduplicateChunks ? (_fullCompactDedupPlan ?? _fullCompactPlan) : _fullCompactPlan,
            _ => null
        };

        private bool _isNoPccEditMode;
        public bool IsNoPccEditMode
        {
            get => _isNoPccEditMode;
            set
            {
                if (SetProperty(ref _isNoPccEditMode, value))
                    RefreshSelectionBindings();
            }
        }

        private bool _isTailPackMode;
        public bool IsTailPackMode
        {
            get => _isTailPackMode;
            set
            {
                if (SetProperty(ref _isTailPackMode, value))
                    RefreshSelectionBindings();
            }
        }

        private bool _isFullCompactMode;
        public bool IsFullCompactMode
        {
            get => _isFullCompactMode;
            set
            {
                if (SetProperty(ref _isFullCompactMode, value))
                    RefreshSelectionBindings();
            }
        }

        private bool _zeroInteriorGaps = true;
        public bool ZeroInteriorGaps
        {
            get => _zeroInteriorGaps;
            set
            {
                if (SetProperty(ref _zeroInteriorGaps, value))
                    OnPropertyChanged(nameof(CanApply));
            }
        }

        private bool _deduplicateChunks;
        public bool DeduplicateChunks
        {
            get => _deduplicateChunks;
            set
            {
                if (SetProperty(ref _deduplicateChunks, value))
                {
                    if (value && _fullCompactDedupPlan == null && !_isComputingDedup && CanCompact)
                    {
                        _ = ComputeDedupPlanAsync();
                    }
                    else
                    {
                        RefreshSelectionBindings();
                    }
                }
            }
        }

        private bool _createBackup = true;
        public bool CreateBackup
        {
            get => _createBackup;
            set => SetProperty(ref _createBackup, value);
        }

        public string CreateBackupCheckText =>
            $"Create .bak backup before modifying ({FileSize.FormatSize(_scan.FileSize)} for TFC)";

        private bool _updateToc;
        public bool UpdateToc
        {
            get => _updateToc;
            set => SetProperty(ref _updateToc, value);
        }

        public bool CanCompact => !_scan.HasOverlappingChunks;
        public bool CanToggleDeduplicate => IsFullCompactMode && CanCompact && !_isComputingDedup;
        public bool CanUpdateToc => _scan.DetectedGame is MEGame.ME3 or MEGame.LE1 or MEGame.LE2 or MEGame.LE3 or MEGame.LMP;

        public string HeaderTitle => $"{Path.GetFileName(_scan.TfcPath)} ({FileSize.FormatSize(_scan.FileSize)})";

        public string HeaderSummary =>
            $"Used: {FileSize.FormatSize(_scan.UsedBytes)}  |  Interior unused: {FileSize.FormatSize(_scan.InteriorUnusedBytes)} ({_scan.InteriorGapCount} gap(s))  |  Trailing unused: {FileSize.FormatSize(_scan.TrailingUnusedBytes)}";

        public string WarningBannerText { get; }
        public Visibility WarningBannerVisibility => string.IsNullOrEmpty(WarningBannerText) ? Visibility.Collapsed : Visibility.Visible;

        public string NoPccSummary
        {
            get
            {
                long newSize = Math.Max(TFCScanResult.HeaderSize, _scan.EndOfUsedData);
                string tailPart = _scan.TrailingUnusedBytes > 0
                    ? $"Truncates {FileSize.FormatSize(_scan.TrailingUnusedBytes)} from the end ({FileSize.FormatSize(_scan.FileSize)} -> {FileSize.FormatSize(newSize)})."
                    : "No trailing unused bytes to truncate.";
                return $"{tailPart} Modifies 0 PCC files.";
            }
        }

        public string ZeroInteriorCheckText => _scan.InteriorNonZeroUnusedBytes > 0
            ? $"Zero-fill {_scan.InteriorGapCount} interior gap(s) ({FileSize.FormatSize(_scan.InteriorNonZeroUnusedBytes)} non-zero data) for smaller 7z/zip archives"
            : _scan.InteriorUnusedBytes > 0
                ? $"Zero-fill interior gaps (all {FileSize.FormatSize(_scan.InteriorUnusedBytes)} already zeroed)"
                : "Zero-fill interior gaps (no interior gaps found)";

        public string TailPackSummary
        {
            get
            {
                if (!CanCompact)
                    return "Disabled: overlapping chunk offsets were detected in this TFC.";
                if (_tailPackPlan == null)
                    return "Unavailable.";

                string rem = _tailPackPlan.RemainingInteriorUnusedBytes > 0
                    ? $" ({FileSize.FormatSize(_tailPackPlan.RemainingInteriorUnusedBytes)} interior gap remains; will be zero-filled)"
                    : " (0 interior gaps remain)";
                return $"{FileSize.FormatSize(_tailPackPlan.OriginalSize)} -> {FileSize.FormatSize(_tailPackPlan.NewSize)} (saves {FileSize.FormatSize(_tailPackPlan.BytesSaved)}). " +
                       $"Moves {_tailPackPlan.MovedChunkCount}/{_tailPackPlan.TotalChunkCount} chunk(s), updates {_tailPackPlan.AffectedPackages.Count} of {_tailPackPlan.TotalScannedPackages} scanned PCC file(s){rem}.";
            }
        }

        public string FullCompactSummary
        {
            get
            {
                if (!CanCompact)
                    return "Disabled: overlapping chunk offsets were detected in this TFC.";
                if (_isComputingDedup)
                    return "Hashing chunks to calculate deduplicated size...";
                var plan = DeduplicateChunks ? (_fullCompactDedupPlan ?? _fullCompactPlan) : _fullCompactPlan;
                if (plan == null)
                    return "Unavailable.";

                string dedupNote = plan.Deduplicated && plan.DeduplicatedChunkCount > 0
                    ? $" Includes {plan.DeduplicatedChunkCount} deduplicated chunk(s)."
                    : "";
                return $"{FileSize.FormatSize(plan.OriginalSize)} -> {FileSize.FormatSize(plan.NewSize)} (saves {FileSize.FormatSize(plan.BytesSaved)}). " +
                       $"Moves {plan.MovedChunkCount}/{plan.TotalChunkCount} chunk(s), updates {plan.AffectedPackages.Count} of {plan.TotalScannedPackages} scanned PCC file(s).{dedupNote}";
            }
        }

        public IReadOnlyList<string> SelectedAffectedPackages =>
            SelectedCompactPlan?.AffectedPackages ?? (IReadOnlyList<string>)Array.Empty<string>();

        public string AffectedPackagesHeader => SelectedCompactPlan == null
            ? ""
            : $"Packages that will be updated ({SelectedCompactPlan.AffectedPackages.Count} of {SelectedCompactPlan.TotalScannedPackages} scanned):";

        public Visibility AffectedPackagesVisibility =>
            (IsTailPackMode || IsFullCompactMode) && CanCompact ? Visibility.Visible : Visibility.Collapsed;

        public bool CanApply
        {
            get
            {
                if (_isComputingDedup)
                    return false;

                if (IsNoPccEditMode)
                    return _scan.TrailingUnusedBytes > 0 || (ZeroInteriorGaps && _scan.InteriorNonZeroUnusedBytes > 0);

                if (!CanCompact || SelectedCompactPlan == null)
                    return false;

                return SelectedCompactPlan.BytesSaved > 0 || SelectedCompactPlan.MovedChunkCount > 0 || _scan.InteriorNonZeroUnusedBytes > 0;
            }
        }

        public TFCCleanCompactDialog(TFCScanResult scan, TFCOperationChoice initialChoice)
        {
            _scan = scan ?? throw new ArgumentNullException(nameof(scan));

            if (CanCompact)
            {
                _tailPackPlan = TFCEditorService.PlanCompaction(scan, TFCCompactStrategy.TailPack);
                _fullCompactPlan = TFCEditorService.PlanCompaction(scan, TFCCompactStrategy.FullCompact, deduplicateIdenticalChunks: false);
            }

            var warnings = new List<string>();
            if (TFCEditorService.IsOfficialOrBasegameTfc(scan.TfcPath, scan.DetectedGame))
                warnings.Add("This appears to be an official BioWare TFC. Modifying vanilla TFCs is generally not recommended.");
            if (scan.HasUnreadablePackages)
                warnings.Add("One or more packages in your scan folders could not be read. Make sure no live PCCs were skipped before deleting data.");
            if (scan.HasOverlappingChunks)
                warnings.Add("Overlapping byte ranges were detected in this TFC, so in-place compaction has been disabled for safety.");
            if (scan.Textures.Count == 0)
                warnings.Add("No scanned packages referenced this TFC! Running cleanup would truncate the TFC down to its 16-byte GUID header. Verify your scan folders first.");

            var defaultFolders = TFCEditorService.DetectDefaultScanFolders(scan.TfcPath);
            var scannedSet = new HashSet<string>(scan.ScannedFolders, StringComparer.OrdinalIgnoreCase);
            var missingSiblings = defaultFolders.Where(f => !scannedSet.Contains(f)).Select(Path.GetFileName).ToList();
            if (missingSiblings.Count > 0)
            {
                warnings.Add($"Warning: {missingSiblings.Count} installed sibling DLC_MOD folder(s) are NOT in your scan list ({string.Join(", ", missingSiblings.Take(5))}{(missingSiblings.Count > 5 ? ", ..." : "")}). If they reference this TFC, cleaning/compacting can break them!");
            }

            WarningBannerText = string.Join("\n", warnings);

            _updateToc = CanUpdateToc;

            if (initialChoice == TFCOperationChoice.CompactTailPack && CanCompact)
                _isTailPackMode = true;
            else if (initialChoice == TFCOperationChoice.CompactFull && CanCompact)
                _isFullCompactMode = true;
            else
                _isNoPccEditMode = true;

            InitializeComponent();
        }

        private async Task ComputeDedupPlanAsync()
        {
            _isComputingDedup = true;
            RefreshSelectionBindings();
            try
            {
                _fullCompactDedupPlan = await Task.Run(() =>
                    TFCEditorService.PlanCompaction(_scan, TFCCompactStrategy.FullCompact, deduplicateIdenticalChunks: true));
            }
            catch
            {
                _deduplicateChunks = false;
            }
            finally
            {
                _isComputingDedup = false;
                RefreshSelectionBindings();
            }
        }

        private void RefreshSelectionBindings()
        {
            OnPropertyChanged(nameof(FullCompactSummary));
            OnPropertyChanged(nameof(CanToggleDeduplicate));
            OnPropertyChanged(nameof(SelectedAffectedPackages));
            OnPropertyChanged(nameof(AffectedPackagesHeader));
            OnPropertyChanged(nameof(AffectedPackagesVisibility));
            OnPropertyChanged(nameof(CanApply));
        }

        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }
        private void OnPropertyChanged([CallerMemberName] string name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
