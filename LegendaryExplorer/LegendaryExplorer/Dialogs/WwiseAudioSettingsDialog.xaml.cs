using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Packages;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.ParameterNode.Positioning;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Dialogs;

public sealed record WwiseLabeledOption<T>(string Label, T Value);

public partial class WwiseAudioSettingsDialog : Window, INotifyPropertyChanged
{
    public WwiseAudioSettingsSession Session { get; }
    public WwiseAudioApplyResult ApplyResult { get; private set; }

    public ICollectionView OutputBusesView { get; }
    public ICollectionView EffectsView { get; }
    public ICollectionView AudioItemsView { get; }

    public IReadOnlyList<WwiseLabeledOption<WwiseHelmetFilterMode?>> BatchHelmetOptions { get; } =
    [
        new("(No change)", null),
        new("Toggleable (Helmet RTPC)", WwiseHelmetFilterMode.ToggleableRtpc),
        new("Always On (Forced)", WwiseHelmetFilterMode.AlwaysOn),
        new("Off (Remove)", WwiseHelmetFilterMode.Off)
    ];

    public IReadOnlyList<WwiseLabeledOption<WwiseHelmetFilterMode>> RowHelmetOptions { get; } =
    [
        new("Off", WwiseHelmetFilterMode.Off),
        new("Toggleable (RTPC)", WwiseHelmetFilterMode.ToggleableRtpc),
        new("Always On", WwiseHelmetFilterMode.AlwaysOn)
    ];

    public IReadOnlyList<WwiseLabeledOption<WwiseTriStateOption>> TriStateOptions { get; } =
    [
        new("(No change)", WwiseTriStateOption.NoChange),
        new("Enable", WwiseTriStateOption.Enable),
        new("Disable", WwiseTriStateOption.Disable)
    ];

    public IReadOnlyList<WwiseLabeledOption<WwiseTriStateOption>> LoopTriStateOptions { get; } =
    [
        new("(No change)", WwiseTriStateOption.NoChange),
        new("Loop infinitely", WwiseTriStateOption.Enable),
        new("Do not loop", WwiseTriStateOption.Disable)
    ];

    public IReadOnlyList<WwiseLabeledOption<WwiseTriStateOption>> AttenuationTriStateOptions { get; } =
    [
        new("(No change)", WwiseTriStateOption.NoChange),
        new("Apply BioWare Attenuation", WwiseTriStateOption.Enable),
        new("Disable / Clear", WwiseTriStateOption.Disable)
    ];

    public IReadOnlyList<WwiseLabeledOption<bool?>> StopEventOptions { get; } =
    [
        new("(No change)", null),
        new("Create stop event", true),
        new("Do not create", false)
    ];

    public IReadOnlyList<WwiseLabeledOption<WwiseNodeCategoryFilter>> CategoryFilterOptions { get; } =
    [
        new("All", WwiseNodeCategoryFilter.All),
        new("Events & Targets", WwiseNodeCategoryFilter.EventsAndTargets),
        new("Sounds", WwiseNodeCategoryFilter.Sounds),
        new("Actor-Mixers", WwiseNodeCategoryFilter.ActorMixers),
        new("Containers", WwiseNodeCategoryFilter.Containers),
        new("Music", WwiseNodeCategoryFilter.Music),
        new("Modified Only", WwiseNodeCategoryFilter.ModifiedOnly)
    ];

    public IReadOnlyList<PositioningChunk.SpeakerPanningType> SpeakerPanningOptions { get; } =
        Enum.GetValues<PositioningChunk.SpeakerPanningType>();

    public IReadOnlyList<AdvSettingsParams.VirtualQueueBehavior> VirtualQueueOptions { get; } =
        Enum.GetValues<AdvSettingsParams.VirtualQueueBehavior>();

    public IReadOnlyList<AdvSettingsParams.BelowThresholdBehavior> BelowThresholdOptions { get; } =
        Enum.GetValues<AdvSettingsParams.BelowThresholdBehavior>();

    public IReadOnlyList<ContainerMode> ContainerModeOptions { get; } =
        Enum.GetValues<ContainerMode>();

    public string HeaderSummary { get; }
    public string WarningsSummary => string.Join(Environment.NewLine, Session.Warnings);
    public bool HasWarnings => Session.Warnings.Count > 0;
    public bool CanToggleShowAllBankNodes => Session.StartedFromEvents;

    public string DuckingToolTip => Session.Game == MEGame.LE2
        ? "Applies or removes the shipped LE2 Omega music ducking (-12 dB Set/Reset Voice Volume events)."
        : "Applies or removes the shipped LE3 music ducking state (-3 dB Volume state, group 0x7BC046C4, state 0x61030AE6).";

    public string AttenuationToolTip => Session.Game == MEGame.LE2
        ? "Applies the shipped 5-curve LE2 BioWare dialogue attenuation (70-unit max distance at 100%)."
        : "Applies the shipped 4-curve LE3 BioWare dialogue attenuation (70-unit max distance at 100%).";

    private string outputBusFilterText;
    public string OutputBusFilterText
    {
        get => outputBusFilterText;
        set
        {
            if (outputBusFilterText == value) return;
            outputBusFilterText = value;
            OnPropertyChanged();
            OutputBusesView.Refresh();
            RestoreSelectedBatchBusIfVisible();
        }
    }

    private WwiseAudioBusChoice selectedBatchBus;
    public string SelectedBatchBusSummary => selectedBatchBus == null
        ? "Batch Bus: (No change)"
        : $"Batch Bus: {selectedBatchBus.Display}";

    private string effectFilterText;
    public string EffectFilterText
    {
        get => effectFilterText;
        set
        {
            if (effectFilterText == value) return;
            effectFilterText = value;
            OnPropertyChanged();
            EffectsView.Refresh();
            RestoreSelectedBatchEffectIfVisible();
        }
    }

    private WwiseAudioEffectChoice selectedBatchEffect;
    public string SelectedBatchEffectSummary => selectedBatchEffect == null
        ? "Batch Effect: (No change)"
        : $"Batch Effect: {selectedBatchEffect.Name}";

    private WwiseHelmetFilterMode? batchHelmetMode;
    public WwiseHelmetFilterMode? BatchHelmetMode
    {
        get => batchHelmetMode;
        set => SetProp(ref batchHelmetMode, value);
    }

    private WwiseTriStateOption batchDuckOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchDuckOption
    {
        get => batchDuckOption;
        set => SetProp(ref batchDuckOption, value);
    }

    private WwiseTriStateOption batchLoopOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchLoopOption
    {
        get => batchLoopOption;
        set => SetProp(ref batchLoopOption, value);
    }

    private bool? batchCreateStopEvent;
    public bool? BatchCreateStopEvent
    {
        get => batchCreateStopEvent;
        set => SetProp(ref batchCreateStopEvent, value);
    }

    private WwiseTriStateOption batchAttenuationOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchAttenuationOption
    {
        get => batchAttenuationOption;
        set
        {
            if (batchAttenuationOption == value) return;
            batchAttenuationOption = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBatchAttenuationEnabled));
        }
    }

    public bool IsBatchAttenuationEnabled => BatchAttenuationOption == WwiseTriStateOption.Enable;

    private double batchAttenuationScalePercent = 100d;
    public double BatchAttenuationScalePercent
    {
        get => batchAttenuationScalePercent;
        set
        {
            double clamped = Math.Clamp(value, 10d, 500d);
            if (Math.Abs(batchAttenuationScalePercent - clamped) < 0.001d) return;
            batchAttenuationScalePercent = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BatchAttenuationScaleDisplay));
        }
    }

    public string BatchAttenuationScaleDisplay =>
        $"{BatchAttenuationScalePercent:0}% ({WwiseBankEffectPresets.StandardAttenuationOriginalMaxDistance * BatchAttenuationScalePercent / 100d:0.#} max)";

    private string batchVolumeDbText = string.Empty;
    public string BatchVolumeDbText { get => batchVolumeDbText; set => SetProp(ref batchVolumeDbText, value); }

    private string batchPitchCentsText = string.Empty;
    public string BatchPitchCentsText { get => batchPitchCentsText; set => SetProp(ref batchPitchCentsText, value); }

    private string batchLpfText = string.Empty;
    public string BatchLpfText { get => batchLpfText; set => SetProp(ref batchLpfText, value); }

    private string batchHpfText = string.Empty;
    public string BatchHpfText { get => batchHpfText; set => SetProp(ref batchHpfText, value); }

    private string batchBusVolumeDbText = string.Empty;
    public string BatchBusVolumeDbText { get => batchBusVolumeDbText; set => SetProp(ref batchBusVolumeDbText, value); }

    private string batchMakeUpGainDbText = string.Empty;
    public string BatchMakeUpGainDbText { get => batchMakeUpGainDbText; set => SetProp(ref batchMakeUpGainDbText, value); }

    private string batchInitialDelayMsText = string.Empty;
    public string BatchInitialDelayMsText { get => batchInitialDelayMsText; set => SetProp(ref batchInitialDelayMsText, value); }

    private string batchPriorityText = string.Empty;
    public string BatchPriorityText { get => batchPriorityText; set => SetProp(ref batchPriorityText, value); }

    private WwiseTriStateOption batchEnable3DOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchEnable3DOption { get => batchEnable3DOption; set => SetProp(ref batchEnable3DOption, value); }

    private WwiseTriStateOption batchOverridePosOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchOverridePosOption { get => batchOverridePosOption; set => SetProp(ref batchOverridePosOption, value); }

    private WwiseTriStateOption batchDiffractionOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchDiffractionOption { get => batchDiffractionOption; set => SetProp(ref batchDiffractionOption, value); }

    private WwiseTriStateOption batchBypassAllFxOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchBypassAllFxOption { get => batchBypassAllFxOption; set => SetProp(ref batchBypassAllFxOption, value); }

    private string batchMaxInstancesText = string.Empty;
    public string BatchMaxInstancesText { get => batchMaxInstancesText; set => SetProp(ref batchMaxInstancesText, value); }

    private WwiseTriStateOption batchKillNewestOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchKillNewestOption { get => batchKillNewestOption; set => SetProp(ref batchKillNewestOption, value); }

    private WwiseTriStateOption batchVirtualVoiceOption = WwiseTriStateOption.NoChange;
    public WwiseTriStateOption BatchVirtualVoiceOption { get => batchVirtualVoiceOption; set => SetProp(ref batchVirtualVoiceOption, value); }

    private string nodeFilterText;
    public string NodeFilterText
    {
        get => nodeFilterText;
        set
        {
            if (nodeFilterText == value) return;
            nodeFilterText = value;
            OnPropertyChanged();
            RefreshAudioItemsView();
        }
    }

    private WwiseNodeCategoryFilter selectedCategoryFilter = WwiseNodeCategoryFilter.All;
    public WwiseNodeCategoryFilter SelectedCategoryFilter
    {
        get => selectedCategoryFilter;
        set
        {
            if (selectedCategoryFilter == value) return;
            selectedCategoryFilter = value;
            OnPropertyChanged();
            RefreshAudioItemsView();
        }
    }

    private bool showAllBankNodes;
    public bool ShowAllBankNodes
    {
        get => showAllBankNodes;
        set
        {
            if (showAllBankNodes == value) return;
            showAllBankNodes = value;
            OnPropertyChanged();
            RefreshAudioItemsView();
        }
    }

    private string statusText = string.Empty;
    public string StatusText { get => statusText; set => SetProp(ref statusText, value); }

    public string ItemListHeaderText
    {
        get
        {
            int shown = GetFilteredItems().Count;
            int total = Session.AllItems.Count;
            int modified = Session.AllItems.Count(i => i.IsModified);
            return $"Audio Events & Nodes ({shown} of {total} shown — {modified} modified)";
        }
    }

    public string ApplyFilteredButtonText => $"Apply Batch to Filtered ({GetFilteredItems().Count})";
    public string ApplySelectedButtonText => $"Apply Batch to Selected ({AudioItemsListBox?.SelectedItems.Count ?? 0})";

    private bool suppressingListSelection;

    public event PropertyChangedEventHandler PropertyChanged;

    public WwiseAudioSettingsDialog(WwiseAudioSettingsSession session)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        showAllBankNodes = !session.StartedFromEvents;

        string bankList = string.Join(", ", session.TargetBanks.Select(b => b.ObjectName.Instanced));
        HeaderSummary = session.StartedFromEvents
            ? $"{session.Game} · Editing WwiseEvent target(s) in bank(s): {bankList}"
            : $"{session.Game} · Editing WwiseBank(s): {bankList}";

        OutputBusesView = new ListCollectionView(session.BusChoices.ToList());
        OutputBusesView.Filter = item => item is WwiseAudioBusChoice bus &&
                                         WwiseAudioSettingsSession.MatchesBusFilter(bus, OutputBusFilterText);

        EffectsView = new ListCollectionView(session.EffectChoices.ToList());
        EffectsView.Filter = item => item is WwiseAudioEffectChoice eff &&
                                     WwiseAudioSettingsSession.MatchesEffectFilter(eff, EffectFilterText);

        AudioItemsView = new ListCollectionView(session.AllItems.ToList());
        AudioItemsView.Filter = item => item is WwiseAudioNodeEditItem nodeItem &&
                                        Session.MatchesNodeFilter(nodeItem, NodeFilterText, SelectedCategoryFilter, ShowAllBankNodes);

        foreach (var item in session.AllItems)
            item.ModifiedChanged += Item_ModifiedChanged;

        InitializeComponent();
        Title = $"Edit Wwise Audio Settings ({session.Game})";
        QuickQecOrHoloButton.Content = session.Game == MEGame.LE2 ? "Hologram" : "QEC";
        QuickQecOrHoloButton.ToolTip = session.Game == MEGame.LE2
            ? "Select the shipped LE2 Illusive Man Hologram effect."
            : "Select the shipped LE3 Hackett QEC effect.";

        DataContext = this;
        CustomWindowChrome.ApplyCustomChrome(this);
        UpdateCounts();
    }

    private void Item_ModifiedChanged(object sender, EventArgs e)
    {
        if (SelectedCategoryFilter == WwiseNodeCategoryFilter.ModifiedOnly)
            AudioItemsView.Refresh();
        UpdateCounts();
    }

    private List<WwiseAudioNodeEditItem> GetFilteredItems() =>
        AudioItemsView.Cast<WwiseAudioNodeEditItem>().ToList();

    private void RefreshAudioItemsView()
    {
        AudioItemsView.Refresh();
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        OnPropertyChanged(nameof(ItemListHeaderText));
        OnPropertyChanged(nameof(ApplyFilteredButtonText));
        OnPropertyChanged(nameof(ApplySelectedButtonText));
    }

    private void RestoreSelectedBatchBusIfVisible()
    {
        if (OutputBusListBox == null) return;
        suppressingListSelection = true;
        try
        {
            if (selectedBatchBus != null && OutputBusListBox.Items.Contains(selectedBatchBus))
            {
                OutputBusListBox.SelectedItem = selectedBatchBus;
                OutputBusListBox.ScrollIntoView(selectedBatchBus);
            }
        }
        finally
        {
            suppressingListSelection = false;
        }
    }

    private void RestoreSelectedBatchEffectIfVisible()
    {
        if (EffectListBox == null) return;
        suppressingListSelection = true;
        try
        {
            if (selectedBatchEffect != null && EffectListBox.Items.Contains(selectedBatchEffect))
            {
                EffectListBox.SelectedItem = selectedBatchEffect;
                EffectListBox.ScrollIntoView(selectedBatchEffect);
            }
        }
        finally
        {
            suppressingListSelection = false;
        }
    }

    private void OutputBusFilterTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || OutputBusListBox.Items.Count == 0) return;
        OutputBusListBox.SelectedItem ??= OutputBusListBox.Items[0];
        OutputBusListBox.Focus();
        e.Handled = true;
    }

    private void EffectFilterTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || EffectListBox.Items.Count == 0) return;
        EffectListBox.SelectedItem ??= EffectListBox.Items[0];
        EffectListBox.Focus();
        e.Handled = true;
    }

    private void OutputBusListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressingListSelection) return;
        if (OutputBusListBox.SelectedItem is WwiseAudioBusChoice bus)
        {
            selectedBatchBus = bus;
            OnPropertyChanged(nameof(SelectedBatchBusSummary));
        }
    }

    private void EffectListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressingListSelection) return;
        if (EffectListBox.SelectedItem is WwiseAudioEffectChoice eff)
        {
            selectedBatchEffect = eff;
            OnPropertyChanged(nameof(SelectedBatchEffectSummary));
        }
    }

    private void AudioItemsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(ApplySelectedButtonText));

    private void SelectEffectByKey(string key)
    {
        var match = Session.EffectChoices.FirstOrDefault(c => c.Key == key);
        if (match == null) return;
        selectedBatchEffect = match;
        OnPropertyChanged(nameof(SelectedBatchEffectSummary));
        if (!string.IsNullOrEmpty(EffectFilterText) && !EffectListBox.Items.Contains(match))
            EffectFilterText = string.Empty;
        RestoreSelectedBatchEffectIfVisible();
    }

    private void QuickRadio_Click(object sender, RoutedEventArgs e) =>
        SelectEffectByKey(Session.Game == MEGame.LE2 ? WwiseAudioSettingsSession.Le2RadioKey : WwiseAudioSettingsSession.Le3RadioKey);

    private void QuickQecOrHolo_Click(object sender, RoutedEventArgs e) =>
        SelectEffectByKey(Session.Game == MEGame.LE2 ? WwiseAudioSettingsSession.Le2HologramKey : WwiseAudioSettingsSession.Le3QecKey);

    private void QuickHelmet_Click(object sender, RoutedEventArgs e) =>
        BatchHelmetMode = WwiseHelmetFilterMode.ToggleableRtpc;

    private void QuickDry_Click(object sender, RoutedEventArgs e) =>
        SelectEffectByKey(WwiseAudioEffectChoice.DryKey);

    private void QuickInheritFx_Click(object sender, RoutedEventArgs e) =>
        SelectEffectByKey(WwiseAudioEffectChoice.InheritKey);

    private void ClearBatchBus_Click(object sender, RoutedEventArgs e)
    {
        selectedBatchBus = null;
        suppressingListSelection = true;
        OutputBusListBox.SelectedItem = null;
        suppressingListSelection = false;
        OnPropertyChanged(nameof(SelectedBatchBusSummary));
    }

    private void ClearBatchEffect_Click(object sender, RoutedEventArgs e)
    {
        selectedBatchEffect = null;
        suppressingListSelection = true;
        EffectListBox.SelectedItem = null;
        suppressingListSelection = false;
        OnPropertyChanged(nameof(SelectedBatchEffectSummary));
    }

    private void ClearAllBatch_Click(object sender, RoutedEventArgs e)
    {
        ClearBatchBus_Click(sender, e);
        ClearBatchEffect_Click(sender, e);
        BatchHelmetMode = null;
        BatchDuckOption = WwiseTriStateOption.NoChange;
        BatchLoopOption = WwiseTriStateOption.NoChange;
        BatchCreateStopEvent = null;
        BatchAttenuationOption = WwiseTriStateOption.NoChange;
        BatchAttenuationScalePercent = 100d;
        BatchVolumeDbText = string.Empty;
        BatchPitchCentsText = string.Empty;
        BatchLpfText = string.Empty;
        BatchHpfText = string.Empty;
        BatchBusVolumeDbText = string.Empty;
        BatchMakeUpGainDbText = string.Empty;
        BatchInitialDelayMsText = string.Empty;
        BatchPriorityText = string.Empty;
        BatchEnable3DOption = WwiseTriStateOption.NoChange;
        BatchOverridePosOption = WwiseTriStateOption.NoChange;
        BatchDiffractionOption = WwiseTriStateOption.NoChange;
        BatchBypassAllFxOption = WwiseTriStateOption.NoChange;
        BatchMaxInstancesText = string.Empty;
        BatchKillNewestOption = WwiseTriStateOption.NoChange;
        BatchVirtualVoiceOption = WwiseTriStateOption.NoChange;
        StatusText = "Cleared batch inputs.";
    }

    internal WwiseBatchEditSpec BuildBatchSpec()
    {
        static (string Value, bool Clear) ParseTextField(string raw)
        {
            string trimmed = raw?.Trim() ?? string.Empty;
            if (trimmed.Equals("clear", StringComparison.OrdinalIgnoreCase))
                return (null, true);
            return (trimmed, false);
        }

        var (vol, clearVol) = ParseTextField(BatchVolumeDbText);
        var (pitch, clearPitch) = ParseTextField(BatchPitchCentsText);
        var (lpf, clearLpf) = ParseTextField(BatchLpfText);
        var (hpf, clearHpf) = ParseTextField(BatchHpfText);
        var (busVol, clearBusVol) = ParseTextField(BatchBusVolumeDbText);
        var (makeUp, clearMakeUp) = ParseTextField(BatchMakeUpGainDbText);
        var (delay, clearDelay) = ParseTextField(BatchInitialDelayMsText);
        var (prio, clearPrio) = ParseTextField(BatchPriorityText);

        ushort? maxInst = null;
        if (!string.IsNullOrWhiteSpace(BatchMaxInstancesText))
        {
            if (!ushort.TryParse(BatchMaxInstancesText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort parsed))
                throw new FormatException($"Max Instances must be a whole number between 0 and 65535 (got '{BatchMaxInstancesText}').");
            maxInst = parsed;
        }

        return new WwiseBatchEditSpec
        {
            OverrideBusId = selectedBatchBus?.Id,
            EffectChoiceKey = selectedBatchEffect?.Key,
            HelmetFilterMode = BatchHelmetMode,
            DuckAudio = BatchDuckOption,
            BioWareAttenuation = BatchAttenuationOption,
            AttenuationScalePercent = BatchAttenuationOption == WwiseTriStateOption.Enable ? BatchAttenuationScalePercent : null,
            LoopInfinitely = BatchLoopOption,
            CreateStopEvent = BatchCreateStopEvent,
            VolumeDbText = vol, ClearVolumeDb = clearVol,
            PitchCentsText = pitch, ClearPitchCents = clearPitch,
            LpfText = lpf, ClearLpf = clearLpf,
            HpfText = hpf, ClearHpf = clearHpf,
            BusVolumeDbText = busVol, ClearBusVolumeDb = clearBusVol,
            MakeUpGainDbText = makeUp, ClearMakeUpGainDb = clearMakeUp,
            InitialDelayMsText = delay, ClearInitialDelayMs = clearDelay,
            PriorityText = prio, ClearPriority = clearPrio,
            BypassAllFx = BatchBypassAllFxOption,
            OverrideParentPositioning = BatchOverridePosOption,
            Enable3DSpatialization = BatchEnable3DOption,
            EnableDiffraction = BatchDiffractionOption,
            MaxInstances = maxInst,
            KillNewest = BatchKillNewestOption,
            UseVirtualVoice = BatchVirtualVoiceOption
        };
    }

    private void ApplyBatchToTargets(IReadOnlyList<WwiseAudioNodeEditItem> targets, string scopeLabel)
    {
        WwiseBatchEditSpec spec;
        try
        {
            spec = BuildBatchSpec();
        }
        catch (FormatException ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!spec.HasAnyChange)
        {
            StatusText = "No batch settings selected above.";
            return;
        }
        if (targets.Count == 0)
        {
            StatusText = $"No {scopeLabel} items to update.";
            return;
        }

        spec.ApplyTo(targets);
        UpdateCounts();
        StatusText = $"Staged batch settings onto {targets.Count} {scopeLabel} item(s). Click 'Apply to Package' to save.";
    }

    private void ApplyBatchToFiltered_Click(object sender, RoutedEventArgs e) =>
        ApplyBatchToTargets(GetFilteredItems(), "filtered");

    private void ApplyBatchToSelected_Click(object sender, RoutedEventArgs e) =>
        ApplyBatchToTargets(AudioItemsListBox.SelectedItems.OfType<WwiseAudioNodeEditItem>().ToList(), "selected");

    private void ApplyBatchToAll_Click(object sender, RoutedEventArgs e) =>
        ApplyBatchToTargets(Session.AllItems, "loaded");

    private void ResetSingleItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WwiseAudioNodeEditItem item })
        {
            item.ResetToOriginal();
            UpdateCounts();
        }
    }

    private void ResetFilteredItems_Click(object sender, RoutedEventArgs e)
    {
        var filtered = GetFilteredItems();
        foreach (var item in filtered)
            item.ResetToOriginal();
        UpdateCounts();
        StatusText = $"Reverted pending changes on {filtered.Count} filtered item(s).";
    }

    private void ResetAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in Session.AllItems)
            item.ResetToOriginal();
        UpdateCounts();
        StatusText = "Reverted all pending changes.";
    }

    private async void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        // Convenience: if nothing in the list was staged yet, but the user picked batch settings at the top,
        // apply them to the visible (filtered) items automatically before saving.
        if (!Session.AllItems.Any(i => i.IsModified))
        {
            try
            {
                var spec = BuildBatchSpec();
                if (spec.HasAnyChange)
                {
                    var filtered = GetFilteredItems();
                    if (filtered.Count > 0)
                        spec.ApplyTo(filtered);
                }
            }
            catch (FormatException ex)
            {
                MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        if (!Session.AllItems.Any(i => i.IsModified))
        {
            StatusText = "No changes to apply.";
            return;
        }

        ApplyButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        StatusText = "Applying Wwise audio settings to package...";
        try
        {
            ApplyResult = await Session.ApplyToPackageAsync();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText = $"Failed: {ex.Message}";
            MessageBox.Show(this, $"Could not apply Wwise audio settings:\n\n{ex.Message}",
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            ApplyButton.IsEnabled = true;
            CancelButton.IsEnabled = true;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void SetProp<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged([CallerMemberName] string name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
