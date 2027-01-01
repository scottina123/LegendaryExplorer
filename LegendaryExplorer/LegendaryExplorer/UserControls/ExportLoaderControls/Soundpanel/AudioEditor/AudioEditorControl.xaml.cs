using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FontAwesome5;
using LegendaryExplorer.Audio;
using LegendaryExplorer.Misc;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

public enum AudioEditorTargetKind
{
    None,
    ExternalWwiseStream,
    EmbeddedWwiseStream,
    WwiseBankWem,
    EmbeddedSoundNodeWave,
    ExternalIsbSample,
    ReadOnlyAfcEntry,
    ReadOnlyOther
}

public sealed record AudioEditorTargetInfo(
    AudioEditorTargetKind Kind,
    string DisplayName,
    string ExportBaseFileName,
    IMEPackage Package,
    MEGame Game,
    bool CanApply,
    string ApplyButtonText,
    string ApplyDisabledReason,
    string SummaryText,
    bool SupportsUpdateEvents,
    ResolvedBankAudioEffects BankEffects = null);

public sealed record AudioEditorApplyRequest(
    AudioEditorBuffer Buffer,
    string DestinationAfcName,
    int TargetSampleRate,
    bool UpdateReferencedEvents);

public partial class AudioEditorControl : UserControl, INotifyPropertyChanged, IDisposable
{
    private readonly AudioEditorSession _session = new();
    private readonly AudioEditorPlaybackEngine _playback = new();
    private readonly DispatcherTimer _playbackTimer;

    private AudioEditorTargetInfo _targetInfo;
    private AfcNameValidationResult _afcValidation;

    internal AudioEditorSession Session => _session;
    internal AudioEditorTargetInfo TargetInfo => _targetInfo;
    public event Action TargetInfoChanged;
    private bool _syncingGainControls;
    private bool _syncingSpeedControls;
    private bool _syncingPitchControls;
    private bool _syncingScrollBar;
    private bool _isMuted;
    private float _preMuteVolume = 0.75f;
    private bool _isApplying;

    public event PropertyChangedEventHandler PropertyChanged;

    /// <summary>Invoked when the user clicks Apply to write edited audio back to the loaded export/AFC/bank/ISB.</summary>
    public Func<AudioEditorApplyRequest, Task<bool>> ApplyHandler { get; set; }

    public AudioEditorControl()
    {
        InitializeComponent();

        _session.StateChanged += OnSessionStateChanged;
        _playback.PlaybackStateChanged += OnPlaybackStateChanged;
        _playback.PlaybackEnded += OnPlaybackEnded;

        WaveformView.PlayheadRequested += OnWaveformPlayheadRequested;
        WaveformView.SelectionRequested += OnWaveformSelectionRequested;
        WaveformView.SelectionCleared += OnWaveformSelectionCleared;
        WaveformView.SplitMoved += OnWaveformSplitMoved;
        WaveformView.ClipSelected += OnWaveformClipSelected;
        WaveformView.ViewRangeChanged += OnWaveformViewRangeChanged;

        _playbackTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _playbackTimer.Tick += PlaybackTimer_Tick;

        SpeciesFilterView.AttachAudioEditor(this);
        SpeciesFilterView.OpenAudioEditorRequested += OpenWaveformSubTab;
        SpeciesFilterView.SetBinding(SpeciesFilterControl.ApplyBankEffectsProperty,
            new System.Windows.Data.Binding(nameof(ApplyBankEffects)) { Source = this, Mode = System.Windows.Data.BindingMode.TwoWay });

        ResetTargetInfo();
        RefreshAllUiState(resetView: true);
    }

    public void OpenWaveformSubTab()
    {
        if (EditorModeTabControl != null && WaveformEditorSubTab != null)
            EditorModeTabControl.SelectedItem = WaveformEditorSubTab;
    }

    public void OpenSpeciesFiltersSubTab()
    {
        if (EditorModeTabControl != null && SpeciesFiltersSubTab != null)
            EditorModeTabControl.SelectedItem = SpeciesFiltersSubTab;
    }

    private void EditorModeTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, EditorModeTabControl)) return;
        if (EditorModeTabControl.SelectedItem == SpeciesFiltersSubTab)
        {
            StopPlayback();
        }
        else
        {
            SpeciesFilterView?.StopPlayback();
        }
    }

    public static readonly DependencyProperty ApplyBankEffectsProperty = DependencyProperty.Register(
        nameof(ApplyBankEffects),
        typeof(bool),
        typeof(AudioEditorControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnApplyBankEffectsChanged));

    public bool ApplyBankEffects
    {
        get => (bool)GetValue(ApplyBankEffectsProperty);
        set => SetValue(ApplyBankEffectsProperty, value);
    }

    private static void OnApplyBankEffectsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AudioEditorControl editor)
        {
            editor.OnApplyBankEffectsToggled();
        }
    }

    private void OnApplyBankEffectsToggled()
    {
        OnPropertyChanged(nameof(ApplyBankEffects));
        OnPropertyChanged(nameof(FxToggleTooltip));
        OnPropertyChanged(nameof(ExportWavButtonText));
        OnPropertyChanged(nameof(ExportWavTooltip));
        OnPropertyChanged(nameof(ExportClipsTooltip));

        if (_playback.IsPlaying)
        {
            int resumeFrame = _playback.CurrentFrame;
            if (!PreviewOriginalMode && _session.HasAudio)
                _session.SetPlayheadFrame(resumeFrame);
            StartPlaybackFromCurrentContext();
        }
        else if (_playback.IsPaused)
        {
            StopPlayback();
        }
    }

    public bool HasBankEffects => _targetInfo?.BankEffects?.HasEffects == true;

    public string FxToggleTooltip
    {
        get
        {
            if (HasBankEffects)
            {
                string state = ApplyBankEffects ? "ON" : "OFF";
                return $"Apply Wwise/ISACT bank effects during playback and WAV export ({state})\nEffects: {_targetInfo.BankEffects.Summary}\n(When applying back to package, dry audio is saved so the game applies bank FX at runtime.)";
            }
            return "Apply Wwise/ISACT bank effects during playback (no bank effects detected for this entry)";
        }
    }

    public string ExportWavButtonText => ApplyBankEffects && HasBankEffects ? "Export WAV (FX)…" : "Export WAV…";

    public string ExportWavTooltip => ApplyBankEffects && HasBankEffects
        ? "Export edited WAV with Wwise/ISACT bank effects applied (click arrow for Dry or FX)"
        : "Save the edited audio to a 16-bit PCM WAV file (click arrow for Dry or FX)";

    public string ExportClipsTooltip => ApplyBankEffects && HasBankEffects
        ? "Export each split clip as an individual WAV file with Wwise/ISACT bank effects applied"
        : "Export each split clip as an individual WAV file";

    #region Bindable Properties

    public bool HasAudio => _session.HasAudio;
    public bool HasSelection => _session.HasSelection;
    public bool CanPaste => _session.HasAudio && _session.HasClipboard;
    public bool HasSplits => _session.HasSplits;
    public bool CanUndo => _session.CanUndo;
    public bool CanRedo => _session.CanRedo;
    public bool IsModified => _session.IsModified;
    public bool DiffersFromOriginal => _session.DiffersFromOriginal;
    public bool IsZoomedIn => WaveformView?.IsZoomedIn ?? false;

    public string UndoTooltip => $"{_session.UndoDescription} (Ctrl+Z)";
    public string RedoTooltip => $"{_session.RedoDescription} (Ctrl+Y)";
    public string ClipCountText => _session.HasSplits ? $"{_session.GetClips().Count} clips" : string.Empty;
    public string ZoomText => WaveformView != null && WaveformView.IsZoomedIn ? $"{WaveformView.ZoomLevel:0.#}x" : "1x";
    public string VolumeScopeText => _session.HasSelection ? "Applies to selected region" : "Applies to entire track";

    private string _trackDisplayName = "No audio loaded";
    public string TrackDisplayName
    {
        get => _trackDisplayName;
        private set => SetField(ref _trackDisplayName, value);
    }

    private string _selectionReadoutText = "No audio loaded";
    public string SelectionReadoutText
    {
        get => _selectionReadoutText;
        private set => SetField(ref _selectionReadoutText, value);
    }

    private string _trackDiagnosticsText = string.Empty;
    public string TrackDiagnosticsText
    {
        get => _trackDiagnosticsText;
        private set => SetField(ref _trackDiagnosticsText, value);
    }

    private bool _loopEnabled;
    public bool LoopEnabled
    {
        get => _loopEnabled;
        set
        {
            if (SetField(ref _loopEnabled, value))
            {
                UpdateLivePlaybackLoopRange();
            }
        }
    }

    private bool _previewOriginalMode;
    public bool PreviewOriginalMode
    {
        get => _previewOriginalMode;
        set
        {
            if (SetField(ref _previewOriginalMode, value))
            {
                if (_playback.IsPlaying)
                {
                    StartPlaybackFromCurrentContext();
                }
            }
        }
    }

    private string _destinationAfcName = string.Empty;
    public string DestinationAfcName
    {
        get => _destinationAfcName;
        set
        {
            if (SetField(ref _destinationAfcName, value ?? string.Empty))
            {
                ValidateCurrentAfcName();
            }
        }
    }

    private string _afcStatusText = string.Empty;
    public string AfcStatusText
    {
        get => _afcStatusText;
        private set => SetField(ref _afcStatusText, value);
    }

    private string _afcDestinationTooltip = string.Empty;
    public string AfcDestinationTooltip
    {
        get => _afcDestinationTooltip;
        private set => SetField(ref _afcDestinationTooltip, value);
    }

    private bool _updateReferencedEvents = true;
    public bool UpdateReferencedEvents
    {
        get => _updateReferencedEvents;
        set => SetField(ref _updateReferencedEvents, value);
    }

    public bool ShowAfcDestinationRow => _targetInfo?.Kind == AudioEditorTargetKind.ExternalWwiseStream;
    public bool ShowWwiseOptions => _targetInfo?.Kind is AudioEditorTargetKind.ExternalWwiseStream
        or AudioEditorTargetKind.EmbeddedWwiseStream or AudioEditorTargetKind.WwiseBankWem;
    public bool ShowUpdateEventsOption => _targetInfo?.SupportsUpdateEvents == true;
    public bool ShowTargetSummaryText => !string.IsNullOrWhiteSpace(TargetSummaryText);

    public string TargetSummaryText => _targetInfo?.SummaryText ?? string.Empty;
    public string ApplyButtonText => _targetInfo?.ApplyButtonText ?? "Apply";

    public bool CanApply =>
        !_isApplying &&
        HasAudio &&
        _targetInfo is { CanApply: true } &&
        (!ShowAfcDestinationRow || _afcValidation.IsValid);

    public string ApplyButtonTooltip
    {
        get
        {
            if (!HasAudio) return "Load playable audio first";
            if (_targetInfo is not { CanApply: true })
                return _targetInfo?.ApplyDisabledReason ?? "Replacement is not available for this entry";
            if (ShowAfcDestinationRow && !_afcValidation.IsValid)
                return _afcValidation.StatusMessage;
            if (ShowAfcDestinationRow)
                return $"Encode and apply audio to export using {_afcValidation.CleanName}.afc";
            return $"Encode and apply edited audio ({ApplyButtonText})";
        }
    }

    #endregion

    #region Public API (called by Soundpanel)

    public void LoadAudio(AudioEditorBuffer buffer, AudioEditorTargetInfo targetInfo)
    {
        StopPlayback();
        _previewOriginalMode = false;
        OnPropertyChanged(nameof(PreviewOriginalMode));

        _targetInfo = targetInfo ?? CreateEmptyTarget();
        _session.Load(buffer);
        TrackDisplayName = _targetInfo.DisplayName;
        UpdateReferencedEvents = _targetInfo.SupportsUpdateEvents;
        if (SampleRateComboBox != null)
            SampleRateComboBox.SelectedIndex = 0; // Original sample rate

        if (_targetInfo.Kind == AudioEditorTargetKind.ExternalWwiseStream)
        {
            DestinationAfcName = AudioEditorAfcHelper.GenerateUniqueAfcName(_targetInfo.Package);
        }
        else
        {
            DestinationAfcName = string.Empty;
        }

        NotifyTargetPropertiesChanged();
        RefreshAllUiState(resetView: true);
    }

    public void ClearAudio(string emptyMessage = null)
    {
        StopPlayback();
        _previewOriginalMode = false;
        OnPropertyChanged(nameof(PreviewOriginalMode));
        ResetTargetInfo();
        _session.Clear();
        TrackDisplayName = emptyMessage ?? "No audio loaded";
        DestinationAfcName = string.Empty;
        NotifyTargetPropertiesChanged();
        RefreshAllUiState(resetView: true);
    }

    public void StopPlayback()
    {
        _playbackTimer.Stop();
        _playback.Stop();
        SpeciesFilterView?.StopPlayback();
        UpdatePeakMeterVisual(0f);
        UpdatePlayButtonVisual();
    }

    public void RefreshAfcValidation()
    {
        if (ShowAfcDestinationRow)
        {
            ValidateCurrentAfcName();
        }
    }

    public void Dispose()
    {
        _playbackTimer.Stop();
        SpeciesFilterView?.Dispose();
        _playback.Dispose();
    }

    #endregion

    #region Playback Logic

    private AudioEditorBuffer GetActivePlaybackBuffer() =>
        PreviewOriginalMode && _session.OriginalBuffer != null
            ? _session.OriginalBuffer
            : _session.CurrentBuffer;

    private (int RangeStart, int RangeEnd) GetPlaybackRange(AudioEditorBuffer buffer)
    {
        if (buffer == null || buffer.FrameCount == 0) return (0, 0);
        if (!PreviewOriginalMode && _session.HasSelection)
        {
            return (_session.SelectionStartFrame, _session.SelectionEndFrame);
        }
        return (0, buffer.FrameCount);
    }

    private void StartPlaybackFromCurrentContext()
    {
        var buffer = GetActivePlaybackBuffer();
        if (buffer == null || buffer.FrameCount == 0) return;

        var (rangeStart, rangeEnd) = GetPlaybackRange(buffer);
        int startFrame;
        if (!PreviewOriginalMode && _session.HasSelection)
        {
            startFrame = _session.PlayheadFrame >= rangeStart && _session.PlayheadFrame < rangeEnd
                ? _session.PlayheadFrame
                : rangeStart;
        }
        else
        {
            int cur = Math.Clamp(_session.PlayheadFrame, 0, Math.Max(0, buffer.FrameCount - 1));
            startFrame = cur >= rangeEnd - 1 ? rangeStart : cur;
        }

        float vol = _isMuted ? 0f : (float)PlaybackVolumeSlider.Value;
        var activeEffects = ApplyBankEffects && HasBankEffects ? _targetInfo.BankEffects : null;
        try
        {
            _playback.Play(buffer, startFrame, rangeStart, rangeEnd, LoopEnabled, vol, activeEffects);
            _playbackTimer.Start();
            UpdatePlayButtonVisual();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Audio playback failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void TogglePlayPause()
    {
        if (!HasAudio) return;
        if (_playback.IsPlaying)
        {
            _playback.Pause();
            _playbackTimer.Stop();
            UpdatePeakMeterVisual(0f);
            UpdatePlayButtonVisual();
        }
        else if (_playback.IsPaused)
        {
            _playback.Resume();
            _playbackTimer.Start();
            UpdatePlayButtonVisual();
        }
        else
        {
            StartPlaybackFromCurrentContext();
        }
    }

    private void UpdateLivePlaybackLoopRange()
    {
        if (!_playback.IsPlaying && !_playback.IsPaused) return;
        var buffer = GetActivePlaybackBuffer();
        var (rStart, rEnd) = GetPlaybackRange(buffer);
        _playback.UpdateLoopRange(LoopEnabled, rStart, rEnd);
    }

    private void PlaybackTimer_Tick(object sender, EventArgs e)
    {
        if (!_playback.IsPlaying)
        {
            _playbackTimer.Stop();
            UpdatePeakMeterVisual(0f);
            return;
        }

        int frame = _playback.CurrentFrame;
        if (!PreviewOriginalMode && _session.HasAudio)
        {
            WaveformView.UpdatePlayhead(frame, isPlaying: true, followPlayhead: true);
            UpdateSelectionReadout(overridePlayheadFrame: frame);
        }
        UpdatePeakMeterVisual(_playback.CurrentPeakLevel);
    }

    private void OnPlaybackStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnPlaybackStateChanged);
            return;
        }
        UpdatePlayButtonVisual();
        if (!_playback.IsPlaying)
        {
            _playbackTimer.Stop();
            UpdatePeakMeterVisual(0f);
        }
    }

    private void OnPlaybackEnded()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnPlaybackEnded);
            return;
        }
        _playbackTimer.Stop();
        UpdatePeakMeterVisual(0f);
        UpdatePlayButtonVisual();
        if (_session.HasAudio)
        {
            int resetFrame = _session.HasSelection ? _session.SelectionStartFrame : 0;
            _session.SetPlayheadFrame(resetFrame);
        }
    }

    private void UpdatePlayButtonVisual()
    {
        if (PlayPauseIcon == null) return;
        PlayPauseIcon.Icon = _playback.IsPlaying ? EFontAwesomeIcon.Solid_Pause : EFontAwesomeIcon.Solid_Play;
    }

    private void UpdatePeakMeterVisual(float peak)
    {
        if (LivePeakMeterBar == null) return;
        float clamped = Math.Clamp(peak, 0f, 1f);
        LivePeakMeterBar.Width = clamped * 50.0;
        LivePeakMeterBar.Background = clamped >= 0.96f
            ? Brushes.OrangeRed
            : clamped >= 0.78f
                ? Brushes.Goldenrod
                : new SolidColorBrush(Color.FromRgb(59, 130, 246));
    }

    #endregion

    #region Waveform & Session Event Wiring

    private void OnSessionStateChanged()
    {
        if (!_session.DiffersFromOriginal && PreviewOriginalMode)
        {
            _previewOriginalMode = false;
            OnPropertyChanged(nameof(PreviewOriginalMode));
        }

        RefreshAllUiState(resetView: false);
        UpdateGainPreviewText();
        UpdateSpeedPreviewText();
        UpdatePitchPreviewText();
    }

    private void OnWaveformPlayheadRequested(int frame)
    {
        _session.SetPlayheadFrame(frame);
        if (_playback.IsPlaying || _playback.IsPaused)
        {
            var (rStart, rEnd) = GetPlaybackRange(GetActivePlaybackBuffer());
            _playback.UpdateLoopRange(LoopEnabled, rStart, rEnd);
            _playback.Seek(frame);
        }
    }

    private void OnWaveformSelectionRequested(int startFrame, int endFrame)
    {
        _session.SetSelectionFrames(startFrame, endFrame);
        UpdateLivePlaybackLoopRange();
    }

    private void OnWaveformSelectionCleared()
    {
        _session.ClearSelection();
        UpdateLivePlaybackLoopRange();
    }

    private void OnWaveformSplitMoved(int oldFrame, int newFrame)
    {
        _session.MoveSplit(oldFrame, newFrame);
    }

    private void OnWaveformClipSelected(int clipIndex)
    {
        _session.SelectClip(clipIndex);
        UpdateLivePlaybackLoopRange();
    }

    private void OnWaveformViewRangeChanged()
    {
        OnPropertyChanged(nameof(IsZoomedIn));
        OnPropertyChanged(nameof(ZoomText));
        SyncScrollBarFromWaveform();
    }

    private void SyncScrollBarFromWaveform()
    {
        if (WaveformScrollBar == null || _syncingScrollBar) return;
        _syncingScrollBar = true;
        try
        {
            double visible = WaveformView.VisibleFraction;
            double maxStart = Math.Max(0.0, 1.0 - visible);
            WaveformScrollBar.Minimum = 0.0;
            WaveformScrollBar.Maximum = maxStart;
            WaveformScrollBar.ViewportSize = visible;
            WaveformScrollBar.LargeChange = visible * 0.5;
            WaveformScrollBar.SmallChange = visible * 0.1;
            WaveformScrollBar.Value = Math.Clamp(WaveformView.ViewStartFraction, 0.0, maxStart);
        }
        finally
        {
            _syncingScrollBar = false;
        }
    }

    private void WaveformScrollBar_Scroll(object sender, ScrollEventArgs e)
    {
        if (_syncingScrollBar) return;
        _syncingScrollBar = true;
        try
        {
            WaveformView.SetViewStartFraction(e.NewValue);
        }
        finally
        {
            _syncingScrollBar = false;
        }
    }

    private void RefreshAllUiState(bool resetView)
    {
        WaveformView?.UpdateState(
            _session.CurrentBuffer,
            _session.PlayheadFrame,
            _session.SelectionStartFrame,
            _session.SelectionEndFrame,
            _session.SplitFrames,
            _playback.IsPlaying,
            resetView);

        UpdateSelectionReadout();
        UpdateDiagnosticsText();
        SyncScrollBarFromWaveform();

        OnPropertyChanged(nameof(HasAudio));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanPaste));
        OnPropertyChanged(nameof(HasSplits));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(DiffersFromOriginal));
        OnPropertyChanged(nameof(IsZoomedIn));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
        OnPropertyChanged(nameof(ClipCountText));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(VolumeScopeText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyButtonTooltip));
    }

    private void UpdateSelectionReadout(int? overridePlayheadFrame = null)
    {
        if (!_session.HasAudio)
        {
            SelectionReadoutText = "No audio loaded";
            return;
        }

        var buf = _session.CurrentBuffer;
        string deltaSuffix = string.Empty;
        if (_session.OriginalBuffer != null)
        {
            double delta = buf.DurationSeconds - _session.OriginalBuffer.DurationSeconds;
            if (Math.Abs(delta) >= 0.005)
            {
                string sign = delta > 0 ? "+" : "-";
                deltaSuffix = $"  ({sign}{Math.Abs(delta):0.00}s vs orig)";
            }
        }

        if (_session.HasSelection)
        {
            double selStart = buf.FrameToSeconds(_session.SelectionStartFrame);
            double selEnd = buf.FrameToSeconds(_session.SelectionEndFrame);
            double selDur = selEnd - selStart;
            SelectionReadoutText = $"Selection: {selStart:0.00}s – {selEnd:0.00}s · Duration: {selDur:0.00}s{deltaSuffix}";
        }
        else
        {
            int frame = overridePlayheadFrame ?? _session.PlayheadFrame;
            double pos = buf.FrameToSeconds(frame);
            SelectionReadoutText = $"Playhead: {pos:0.00}s · Total: {buf.DurationSeconds:0.00}s{deltaSuffix}";
        }
    }

    private void UpdateDiagnosticsText()
    {
        if (!_session.HasAudio)
        {
            TrackDiagnosticsText = string.Empty;
            return;
        }

        var buf = _session.CurrentBuffer;
        string channels = buf.Channels switch
        {
            1 => "Mono",
            2 => "Stereo",
            6 => "5.1",
            _ => $"{buf.Channels}ch"
        };
        double peakDb = buf.ComputePeakDb();
        string peakStr = double.IsNegativeInfinity(peakDb) ? "-∞ dB" : $"{peakDb:0.0} dB";
        TrackDiagnosticsText = $"{buf.SampleRate / 1000.0:0.#} kHz · {channels} · Peak {peakStr}";
    }

    private void ValidateCurrentAfcName()
    {
        if (!ShowAfcDestinationRow)
        {
            _afcValidation = default;
            AfcStatusText = string.Empty;
            AfcDestinationTooltip = string.Empty;
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(ApplyButtonTooltip));
            return;
        }

        _afcValidation = AudioEditorAfcHelper.ValidateCustomAfcName(DestinationAfcName, _targetInfo?.Package);
        AfcStatusText = _afcValidation.StatusMessage;

        AfcDestinationTooltip = _afcValidation.Status switch
        {
            AfcNameStatus.NewAfc =>
                $"Creates a brand-new AFC that will not override any existing AFC:\n{_afcValidation.ResolvedTargetPath}",
            AfcNameStatus.ExistingLocalAfc =>
                $"Appends audio to existing local AFC:\n{_afcValidation.ResolvedTargetPath}\nClick the dice button to generate a new unique AFC name instead.",
            AfcNameStatus.ExistingGameAfc =>
                $"Warning: '{_afcValidation.CleanName}.afc' already exists in game/DLC files.\nSaving to this name can override or conflict with vanilla/mod audio.\nClick the dice button to pick a safe unique name.",
            _ => _afcValidation.StatusMessage
        };

        if (AfcStatusTextBlock != null)
        {
            AfcStatusTextBlock.Foreground = _afcValidation.Status switch
            {
                AfcNameStatus.NewAfc => new SolidColorBrush(Color.FromRgb(34, 197, 94)),
                AfcNameStatus.ExistingLocalAfc => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                AfcNameStatus.ExistingGameAfc => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
                _ => new SolidColorBrush(Color.FromRgb(239, 68, 68))
            };
        }

        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyButtonTooltip));
    }

    #endregion

    #region Editing Actions & Toolbar Handlers

    private void StopBeforeMutation()
    {
        if (_playback.IsPlaying || _playback.IsPaused)
        {
            StopPlayback();
        }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayPause();
    private void Stop_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private void MuteToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isMuted)
        {
            _isMuted = false;
            PlaybackVolumeSlider.Value = _preMuteVolume > 0.01f ? _preMuteVolume : 0.75f;
        }
        else
        {
            _preMuteVolume = (float)PlaybackVolumeSlider.Value;
            _isMuted = true;
            PlaybackVolumeSlider.Value = 0;
        }
        UpdateVolumeIcon();
    }

    private void PlaybackVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        float vol = (float)e.NewValue;
        _isMuted = vol <= 0.001f;
        _playback.SetVolume(vol);
        UpdateVolumeIcon();
    }

    private void UpdateVolumeIcon()
    {
        if (VolumeIcon == null) return;
        VolumeIcon.Icon = _isMuted || PlaybackVolumeSlider.Value <= 0.001
            ? EFontAwesomeIcon.Solid_VolumeMute
            : PlaybackVolumeSlider.Value < 0.5
                ? EFontAwesomeIcon.Solid_VolumeDown
                : EFontAwesomeIcon.Solid_VolumeUp;
    }

    private void Cut_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.CutSelection();
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => _session.CopySelection();

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.Paste();
    }

    private void DeleteSelection_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.DeleteSelection();
    }

    private void KeepSelection_Click(object sender, RoutedEventArgs e)
    {
        TrimSplitButton.IsOpen = false;
        StopBeforeMutation();
        _session.KeepSelection();
    }

    private void SilenceSelection_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.SilenceSelection();
    }

    private void TrimSilenceDefault_Click(object sender, RoutedEventArgs e) => RunTrimSilence(-40.0);
    private void TrimSilenceGentle_Click(object sender, RoutedEventArgs e) => RunTrimSilence(-50.0);
    private void TrimSilenceAggressive_Click(object sender, RoutedEventArgs e) => RunTrimSilence(-30.0);

    private void RunTrimSilence(double thresholdDb)
    {
        TrimSplitButton.IsOpen = false;
        StopBeforeMutation();
        _session.TrimSilence(thresholdDb, padSeconds: 0.02);
    }

    private void TrimStart_Click(object sender, RoutedEventArgs e)
    {
        TrimSplitButton.IsOpen = false;
        StopBeforeMutation();
        _session.TrimBeforePlayhead();
    }

    private void TrimEnd_Click(object sender, RoutedEventArgs e)
    {
        TrimSplitButton.IsOpen = false;
        StopBeforeMutation();
        _session.TrimAfterPlayhead();
    }

    private void Split_Click(object sender, RoutedEventArgs e)
    {
        SplitClipButton.IsOpen = false;
        _session.SplitAtPlayheadOrSelection();
    }

    private void KeepActiveClip_Click(object sender, RoutedEventArgs e)
    {
        SplitClipButton.IsOpen = false;
        StopBeforeMutation();
        _session.KeepClipAtPlayhead();
    }

    private void ClearSplits_Click(object sender, RoutedEventArgs e)
    {
        SplitClipButton.IsOpen = false;
        _session.ClearSplits();
    }

    private void QuickInsertSilence_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            InsertSilenceDropDown.IsOpen = false;
            StopBeforeMutation();
            _session.InsertSilence(seconds, GetSelectedInsertPosition());
        }
    }

    private void InsertCustomSilence_Click(object sender, RoutedEventArgs e)
    {
        double seconds = InsertSilenceSecondsBox.Value ?? 0.5;
        if (seconds <= 0) return;
        InsertSilenceDropDown.IsOpen = false;
        StopBeforeMutation();
        _session.InsertSilence(seconds, GetSelectedInsertPosition());
    }

    private InsertSilencePosition GetSelectedInsertPosition() => InsertSilencePositionCombo.SelectedIndex switch
    {
        1 => InsertSilencePosition.AtStart,
        2 => InsertSilencePosition.AtEnd,
        _ => InsertSilencePosition.AtPlayhead
    };

    private void FadeIn_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.FadeIn();
    }

    private void FadeOut_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.FadeOut();
    }

    private void QuickVolume_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double db))
        {
            VolumeDropDown.IsOpen = false;
            StopBeforeMutation();
            _session.AdjustVolume(db);
        }
    }

    private void GainDbSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingGainControls || GainDbUpDown == null) return;
        _syncingGainControls = true;
        try
        {
            GainDbUpDown.Value = Math.Round(e.NewValue, 1);
            UpdateGainPreviewText();
        }
        finally
        {
            _syncingGainControls = false;
        }
    }

    private void GainDbUpDown_ValueChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_syncingGainControls || GainDbSlider == null) return;
        _syncingGainControls = true;
        try
        {
            double val = GainDbUpDown.Value ?? 0.0;
            GainDbSlider.Value = Math.Clamp(val, -24.0, 24.0);
            UpdateGainPreviewText();
        }
        finally
        {
            _syncingGainControls = false;
        }
    }

    private void UpdateGainPreviewText()
    {
        if (GainPreviewPeakText == null) return;
        if (!_session.HasAudio)
        {
            GainPreviewPeakText.Text = string.Empty;
            return;
        }
        double gain = GainDbUpDown?.Value ?? 0.0;
        int start = _session.HasSelection ? _session.SelectionStartFrame : 0;
        int end = _session.HasSelection ? _session.SelectionEndFrame : _session.CurrentBuffer.FrameCount;
        double currentPeakDb = _session.CurrentBuffer.ComputePeakDb(start, end);
        if (double.IsNegativeInfinity(currentPeakDb))
        {
            GainPreviewPeakText.Text = "Silent region";
            return;
        }
        double estPeak = currentPeakDb + gain;
        GainPreviewPeakText.Text = estPeak > 0.0
            ? $"Est. Peak: +{estPeak:0.1} dB (clips)"
            : $"Est. Peak: {estPeak:0.1} dB";
    }

    private void ApplyCustomVolume_Click(object sender, RoutedEventArgs e)
    {
        double db = GainDbUpDown.Value ?? 0.0;
        VolumeDropDown.IsOpen = false;
        if (Math.Abs(db) < 0.01) return;
        StopBeforeMutation();
        _session.AdjustVolume(db);
    }

    private void NormalizeDefault_Click(object sender, RoutedEventArgs e) => RunNormalize(-1.0);

    private void NormalizePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double targetDb))
        {
            RunNormalize(targetDb);
        }
    }

    private void RunNormalize(double targetPeakDb)
    {
        NormalizeSplitButton.IsOpen = false;
        StopBeforeMutation();
        _session.Normalize(targetPeakDb);
    }

    private void QuickSpeed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double factor))
        {
            SpeedDropDown.IsOpen = false;
            ApplySpeedChange(factor);
        }
    }

    private void QuickSpeedMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double factor))
        {
            ApplySpeedChange(factor);
        }
    }

    private void SpeedFactorSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSpeedControls || SpeedFactorUpDown == null) return;
        _syncingSpeedControls = true;
        try
        {
            SpeedFactorUpDown.Value = Math.Round(e.NewValue, 2);
            UpdateSpeedPreviewText();
        }
        finally
        {
            _syncingSpeedControls = false;
        }
    }

    private void SpeedFactorUpDown_ValueChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_syncingSpeedControls || SpeedFactorSlider == null) return;
        _syncingSpeedControls = true;
        try
        {
            double val = SpeedFactorUpDown.Value ?? 1.0;
            SpeedFactorSlider.Value = Math.Clamp(val, SpeedFactorSlider.Minimum, SpeedFactorSlider.Maximum);
            UpdateSpeedPreviewText();
        }
        finally
        {
            _syncingSpeedControls = false;
        }
    }

    private void UpdateSpeedPreviewText()
    {
        if (SpeedPreviewDurationText == null) return;
        if (!_session.HasAudio)
        {
            SpeedPreviewDurationText.Text = string.Empty;
            return;
        }
        double factor = Math.Clamp(SpeedFactorUpDown?.Value ?? 1.0, 0.25, 4.0);
        int start = _session.HasSelection ? _session.SelectionStartFrame : 0;
        int end = _session.HasSelection ? _session.SelectionEndFrame : _session.CurrentBuffer.FrameCount;
        double currentSec = _session.CurrentBuffer.FrameToSeconds(end - start);
        double newSec = currentSec / factor;
        SpeedPreviewDurationText.Text = $"{currentSec:0.00}s → {newSec:0.00}s ({factor:0.##}x)";
    }

    private void ApplyCustomSpeed_Click(object sender, RoutedEventArgs e)
    {
        double factor = SpeedFactorUpDown.Value ?? 1.0;
        SpeedDropDown.IsOpen = false;
        ApplySpeedChange(factor);
    }

    private void ApplySpeedChange(double factor)
    {
        if (Math.Abs(factor - 1.0) < 1e-3) return;
        bool preservePitch = PreservePitchCheckBox?.IsChecked ?? true;
        StopBeforeMutation();
        _session.ChangeSpeed(factor, preservePitch);
    }

    private void QuickPitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double semitones))
        {
            PitchDropDown.IsOpen = false;
            ApplyPitchChange(semitones);
        }
    }

    private void QuickPitchMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } &&
            double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double semitones))
        {
            ApplyPitchChange(semitones);
        }
    }

    private void PitchSemitonesSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingPitchControls || PitchSemitonesUpDown == null) return;
        _syncingPitchControls = true;
        try
        {
            PitchSemitonesUpDown.Value = Math.Round(e.NewValue, 1);
            UpdatePitchPreviewText();
        }
        finally
        {
            _syncingPitchControls = false;
        }
    }

    private void PitchSemitonesUpDown_ValueChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_syncingPitchControls || PitchSemitonesSlider == null) return;
        _syncingPitchControls = true;
        try
        {
            double val = PitchSemitonesUpDown.Value ?? 0.0;
            PitchSemitonesSlider.Value = Math.Clamp(val, PitchSemitonesSlider.Minimum, PitchSemitonesSlider.Maximum);
            UpdatePitchPreviewText();
        }
        finally
        {
            _syncingPitchControls = false;
        }
    }

    private void PreserveDurationCheckBox_Changed(object sender, RoutedEventArgs e) => UpdatePitchPreviewText();

    private void UpdatePitchPreviewText()
    {
        if (PitchPreviewText == null) return;
        if (!_session.HasAudio)
        {
            PitchPreviewText.Text = string.Empty;
            return;
        }
        double semitones = Math.Clamp(PitchSemitonesUpDown?.Value ?? 0.0, -12.0, 12.0);
        double factor = Math.Pow(2.0, semitones / 12.0);
        string sign = semitones > 0 ? "+" : string.Empty;
        bool preserveDuration = PreserveDurationCheckBox?.IsChecked ?? true;
        if (preserveDuration)
        {
            PitchPreviewText.Text = $"{sign}{semitones:0.#} st ({factor:0.00}x pitch)";
        }
        else
        {
            int start = _session.HasSelection ? _session.SelectionStartFrame : 0;
            int end = _session.HasSelection ? _session.SelectionEndFrame : _session.CurrentBuffer.FrameCount;
            double currentSec = _session.CurrentBuffer.FrameToSeconds(end - start);
            double newSec = currentSec / factor;
            PitchPreviewText.Text = $"{sign}{semitones:0.#} st ({currentSec:0.00}s → {newSec:0.00}s)";
        }
    }

    private void ApplyCustomPitch_Click(object sender, RoutedEventArgs e)
    {
        double semitones = PitchSemitonesUpDown.Value ?? 0.0;
        PitchDropDown.IsOpen = false;
        ApplyPitchChange(semitones);
    }

    private void ApplyPitchChange(double semitones)
    {
        if (Math.Abs(semitones) < 0.01) return;
        bool preserveDuration = PreserveDurationCheckBox?.IsChecked ?? true;
        StopBeforeMutation();
        _session.ShiftPitch(semitones, preserveDuration);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.Undo();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.Redo();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.RevertToOriginal();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => _session.SelectAll();
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => WaveformView.ZoomIn();
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => WaveformView.ZoomOut();
    private void ZoomToSelection_Click(object sender, RoutedEventArgs e) => WaveformView.ZoomToSelection();
    private void ResetZoom_Click(object sender, RoutedEventArgs e) => WaveformView.ResetZoom();

    private void RegenerateAfcName_Click(object sender, RoutedEventArgs e)
    {
        if (!ShowAfcDestinationRow) return;
        DestinationAfcName = AudioEditorAfcHelper.GenerateUniqueAfcName(_targetInfo?.Package);
    }

    private void LoadExternalFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load audio file into editor",
            Filter = AudioImport.WwiseFilter,
            CustomPlaces = AppDirectories.GameCustomPlaces
        };
        if (DirectoryMemory.ShowDialog(dialog, Window.GetWindow(this)) != true) return;

        try
        {
            StopPlayback();
            var loaded = AudioEditorBuffer.FromFile(dialog.FileName);
            _session.ReplaceAudioFromExternal(loaded, $"Load {Path.GetFileName(dialog.FileName)}");
            if (_targetInfo?.Kind == AudioEditorTargetKind.None)
            {
                TrackDisplayName = Path.GetFileName(dialog.FileName);
            }
            WaveformView.ResetZoom();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Could not load audio file",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExportWav_Click(object sender, RoutedEventArgs e)
    {
        ExportWavCore(applyEffects: ApplyBankEffects && HasBankEffects);
    }

    private void ExportWavDry_Click(object sender, RoutedEventArgs e)
    {
        ExportWavSplitButton.IsOpen = false;
        ExportWavCore(applyEffects: false);
    }

    private void ExportWavWithFx_Click(object sender, RoutedEventArgs e)
    {
        ExportWavSplitButton.IsOpen = false;
        ExportWavCore(applyEffects: true);
    }

    private void ExportWavCore(bool applyEffects)
    {
        if (!_session.HasAudio) return;
        string baseName = _targetInfo?.ExportBaseFileName;
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "EditedAudio";
        bool useFx = applyEffects && HasBankEffects;

        var dialog = new SaveFileDialog
        {
            Title = useFx ? "Export edited audio to WAV (with FX)" : "Export edited audio to WAV",
            Filter = "Wave PCM File|*.wav",
            FileName = useFx ? $"{baseName}_Edited_Effects.wav" : $"{baseName}_Edited.wav"
        };
        if (DirectoryMemory.ShowDialog(dialog, Window.GetWindow(this)) != true) return;

        try
        {
            SaveBufferToWavWithOptionalFx(_session.CurrentBuffer, dialog.FileName, useFx);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "WAV export failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SaveBufferToWavWithOptionalFx(AudioEditorBuffer buffer, string path, bool useFx, int startFrame = 0, int? endFrame = null)
    {
        if (!useFx || !HasBankEffects)
        {
            buffer.SaveWav(path, startFrame, endFrame);
            return;
        }

        using var dryStream = new MemoryStream();
        buffer.WriteWav(dryStream, startFrame, endFrame);
        dryStream.Position = 0;
        byte[] effected = BankAudioEffects.RenderWaveWithEffects(dryStream, _targetInfo.BankEffects);
        File.WriteAllBytes(path, effected);
    }

    private void ExportClips_Click(object sender, RoutedEventArgs e)
    {
        SplitClipButton.IsOpen = false;
        if (!_session.HasAudio || !_session.HasSplits) return;

        using var dlg = new CommonOpenFileDialog("Select folder to export split clips")
        {
            IsFolderPicker = true
        };
        if (DirectoryMemory.ShowDialog(dlg, Window.GetWindow(this)) != CommonFileDialogResult.Ok) return;

        try
        {
            string baseName = _targetInfo?.ExportBaseFileName;
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "Clip";
            bool useFx = ApplyBankEffects && HasBankEffects;
            string suffix = useFx ? "_Effects.wav" : ".wav";
            var clips = _session.GetClips();
            foreach (var clip in clips)
            {
                string path = Path.Combine(dlg.FileName, $"{baseName}_clip{clip.Index:D2}{suffix}");
                SaveBufferToWavWithOptionalFx(_session.CurrentBuffer, path, useFx, clip.StartFrame, clip.EndFrame);
            }
            MessageBox.Show(Window.GetWindow(this),
                $"Exported {clips.Count} clip(s) to:\n{dlg.FileName}",
                "Export Split Clips", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Export clips failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (!CanApply || ApplyHandler == null) return;

        if (ShowAfcDestinationRow && _afcValidation.Status == AfcNameStatus.ExistingGameAfc)
        {
            var confirm = MessageBox.Show(Window.GetWindow(this),
                $"The AFC name '{_afcValidation.CleanName}.afc' matches an existing game/DLC AFC.\n\n" +
                "Saving to this name can override or conflict with existing game audio. Continue anyway?",
                "Existing AFC name", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
        }

        int targetRate = 0;
        if (SampleRateComboBox?.SelectedItem is ComboBoxItem { Tag: string rateStr } &&
            int.TryParse(rateStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedRate))
        {
            targetRate = parsedRate;
        }

        var request = new AudioEditorApplyRequest(
            _session.CurrentBuffer,
            ShowAfcDestinationRow ? _afcValidation.CleanName : null,
            targetRate,
            UpdateReferencedEvents);

        StopPlayback();
        _isApplying = true;
        OnPropertyChanged(nameof(CanApply));
        try
        {
            bool applied = await ApplyHandler(request);
            if (applied)
            {
                _session.MarkApplied();
                RefreshAfcValidation();
            }
        }
        finally
        {
            _isApplying = false;
            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(ApplyButtonTooltip));
        }
    }

    #endregion

    #region Context Menu & Keyboard Shortcuts

    private void WaveformContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        CtxLoopItem.IsChecked = LoopEnabled;
        CtxFxItem.IsChecked = ApplyBankEffects;
        CtxFxItem.Header = HasBankEffects
            ? $"Apply Bank Effects (FX: {_targetInfo.BankEffects.Summary})"
            : "Apply Bank Effects (FX)";
        CtxCutItem.IsEnabled = HasSelection;
        CtxCopyItem.IsEnabled = HasSelection;
        CtxPasteItem.IsEnabled = CanPaste;
        CtxDeleteItem.IsEnabled = HasSelection;
        CtxKeepItem.IsEnabled = HasSelection;
        CtxSilenceItem.IsEnabled = HasSelection;
        CtxSplitHereItem.IsEnabled = HasAudio;
        CtxRemoveSplitItem.Visibility = WaveformView.LastContextSplitFrame.HasValue ? Visibility.Visible : Visibility.Collapsed;
        CtxInsertSilenceHereItem.IsEnabled = HasAudio;
        CtxFadeInItem.IsEnabled = HasAudio;
        CtxFadeOutItem.IsEnabled = HasAudio;
        CtxSpeedMenuItem.IsEnabled = HasAudio;
        CtxPitchMenuItem.IsEnabled = HasAudio;
        CtxNormalizeItem.IsEnabled = HasAudio;
        CtxZoomSelItem.IsEnabled = HasSelection;
        CtxFitAllItem.IsEnabled = IsZoomedIn;
    }

    private void ContextToggleLoop_Click(object sender, RoutedEventArgs e) => LoopEnabled = !LoopEnabled;

    private void ContextToggleFx_Click(object sender, RoutedEventArgs e) => ApplyBankEffects = !ApplyBankEffects;

    private void ContextPasteHere_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        if (!HasSelection)
            _session.SetPlayheadFrame(WaveformView.LastContextFrame);
        _session.Paste();
    }

    private void ContextSplitHere_Click(object sender, RoutedEventArgs e)
    {
        _session.AddSplit(WaveformView.LastContextFrame);
    }

    private void ContextRemoveSplit_Click(object sender, RoutedEventArgs e)
    {
        if (WaveformView.LastContextSplitFrame is int frame)
            _session.RemoveSplit(frame);
    }

    private void ContextInsertHalfSecondSilence_Click(object sender, RoutedEventArgs e)
    {
        StopBeforeMutation();
        _session.SetPlayheadFrame(WaveformView.LastContextFrame);
        _session.InsertSilence(0.5, InsertSilencePosition.AtPlayhead);
    }

    private void AudioEditorControl_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Never hijack typing inside TextBox / ComboBox / NumericUpDown inputs!
        if (Keyboard.FocusedElement is TextBoxBase)
            return;

        if (!HasAudio) return;

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        switch (e.Key)
        {
            case Key.Space:
                TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Escape:
                if (_playback.IsPlaying || _playback.IsPaused)
                    StopPlayback();
                else if (HasSelection)
                    _session.ClearSelection();
                e.Handled = true;
                break;
            case Key.L when !ctrl:
                LoopEnabled = !LoopEnabled;
                e.Handled = true;
                break;
            case Key.Z when ctrl && !shift:
                StopBeforeMutation();
                _session.Undo();
                e.Handled = true;
                break;
            case Key.Y when ctrl:
            case Key.Z when ctrl && shift:
                StopBeforeMutation();
                _session.Redo();
                e.Handled = true;
                break;
            case Key.A when ctrl:
                _session.SelectAll();
                e.Handled = true;
                break;
            case Key.X when ctrl:
                StopBeforeMutation();
                _session.CutSelection();
                e.Handled = true;
                break;
            case Key.C when ctrl:
                _session.CopySelection();
                e.Handled = true;
                break;
            case Key.V when ctrl:
                StopBeforeMutation();
                _session.Paste();
                e.Handled = true;
                break;
            case Key.Delete:
            case Key.Back:
                if (HasSelection)
                {
                    StopBeforeMutation();
                    _session.DeleteSelection();
                    e.Handled = true;
                }
                break;
            case Key.S when !ctrl:
                _session.SplitAtPlayheadOrSelection();
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                WaveformView.ZoomIn();
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                WaveformView.ZoomOut();
                e.Handled = true;
                break;
            case Key.D0:
            case Key.NumPad0:
                WaveformView.ResetZoom();
                e.Handled = true;
                break;
            case Key.Home:
                _session.SetPlayheadFrame(0);
                e.Handled = true;
                break;
            case Key.End:
                _session.SetPlayheadFrame(_session.CurrentBuffer.FrameCount);
                e.Handled = true;
                break;
            case Key.Left:
                NudgePlayhead(shift ? -0.5 : -0.05);
                e.Handled = true;
                break;
            case Key.Right:
                NudgePlayhead(shift ? 0.5 : 0.05);
                e.Handled = true;
                break;
        }
    }

    private void NudgePlayhead(double deltaSeconds)
    {
        if (!_session.HasAudio) return;
        int deltaFrames = (int)Math.Round(deltaSeconds * _session.CurrentBuffer.SampleRate);
        int target = Math.Clamp(_session.PlayheadFrame + deltaFrames, 0, _session.CurrentBuffer.FrameCount);
        _session.SetPlayheadFrame(target);
        if (_playback.IsPlaying || _playback.IsPaused)
            _playback.Seek(target);
    }

    private void AudioEditorControl_Unloaded(object sender, RoutedEventArgs e)
    {
        StopPlayback();
    }

    #endregion

    #region Helpers

    private void ResetTargetInfo() => _targetInfo = CreateEmptyTarget();

    private static AudioEditorTargetInfo CreateEmptyTarget() =>
        new(AudioEditorTargetKind.None, "No audio loaded", "EditedAudio", null, MEGame.Unknown,
            false, "Apply", "Select a playable audio entry first", string.Empty, false);

    private void NotifyTargetPropertiesChanged()
    {
        OnPropertyChanged(nameof(ShowAfcDestinationRow));
        OnPropertyChanged(nameof(ShowWwiseOptions));
        OnPropertyChanged(nameof(ShowUpdateEventsOption));
        OnPropertyChanged(nameof(ShowTargetSummaryText));
        OnPropertyChanged(nameof(TargetSummaryText));
        OnPropertyChanged(nameof(ApplyButtonText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyButtonTooltip));
        OnPropertyChanged(nameof(HasBankEffects));
        OnPropertyChanged(nameof(FxToggleTooltip));
        OnPropertyChanged(nameof(ExportWavButtonText));
        OnPropertyChanged(nameof(ExportWavTooltip));
        OnPropertyChanged(nameof(ExportClipsTooltip));
        TargetInfoChanged?.Invoke();
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    #endregion
}
