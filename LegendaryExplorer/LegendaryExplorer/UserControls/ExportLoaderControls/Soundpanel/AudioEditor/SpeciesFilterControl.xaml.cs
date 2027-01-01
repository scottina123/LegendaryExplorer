using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FontAwesome5;
using LegendaryExplorer.Audio;
using LegendaryExplorer.Misc;
using Microsoft.Win32;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

public partial class SpeciesFilterControl : UserControl, INotifyPropertyChanged, IDisposable
{
    private readonly AudioEditorPlaybackEngine _playback = new();
    private AudioEditorControl _audioEditor;
    private AudioEditorSession _session;

    private AudioEditorBuffer _cachedSourceBuffer;
    private SpeciesVoiceFilterSettings _cachedSettings;
    private int _cachedStartFrame;
    private int _cachedEndFrame;
    private AudioEditorBuffer _cachedFilteredBuffer;
    private bool _isRendering;
    private bool _suppressPresetSliderReset;

    public event PropertyChangedEventHandler PropertyChanged;
    public event Action OpenAudioEditorRequested;

    public IReadOnlyList<SpeciesVoicePresetDefinition> Presets => SpeciesVoiceFilters.Presets;

    public static readonly DependencyProperty ApplyBankEffectsProperty = DependencyProperty.Register(
        nameof(ApplyBankEffects),
        typeof(bool),
        typeof(SpeciesFilterControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnApplyBankEffectsChanged));

    public bool ApplyBankEffects
    {
        get => (bool)GetValue(ApplyBankEffectsProperty);
        set => SetValue(ApplyBankEffectsProperty, value);
    }

    private static void OnApplyBankEffectsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SpeciesFilterControl ctrl)
        {
            ctrl.OnPropertyChanged(nameof(ApplyBankEffects));
            if (ctrl._playback.IsPlaying)
            {
                ctrl.RestartPreviewWithCurrentMode();
            }
            else if (ctrl._playback.IsPaused)
            {
                ctrl.StopPlayback();
            }
        }
    }

    public SpeciesFilterControl()
    {
        InitializeComponent();
        _playback.PlaybackStateChanged += OnPlaybackStateChanged;
        _playback.PlaybackEnded += OnPlaybackEnded;

        SelectedPreset = Presets[0];
    }

    public void AttachAudioEditor(AudioEditorControl audioEditor)
    {
        if (_session != null) _session.StateChanged -= OnSessionStateChanged;
        if (_audioEditor != null) _audioEditor.TargetInfoChanged -= OnTargetInfoChanged;

        _audioEditor = audioEditor;
        _session = audioEditor?.Session;

        if (_session != null) _session.StateChanged += OnSessionStateChanged;
        if (_audioEditor != null) _audioEditor.TargetInfoChanged += OnTargetInfoChanged;

        InvalidatePreviewCache();
        RefreshBindings();
    }

    public void StopPlayback()
    {
        _playback.Stop();
        UpdatePlayVisual();
    }

    public void Dispose()
    {
        if (_session != null) _session.StateChanged -= OnSessionStateChanged;
        if (_audioEditor != null) _audioEditor.TargetInfoChanged -= OnTargetInfoChanged;
        _playback.Dispose();
    }

    #region Bindable Properties

    public bool HasAudio => _session?.HasAudio == true;
    public bool HasSelection => _session?.HasSelection == true;
    public bool CanPreview => HasAudio && !_isRendering && SelectedPreset != null;
    public bool CanUndo => _session?.CanUndo == true;
    public bool CanRedo => _session?.CanRedo == true;
    public bool IsModified => _session?.IsModified == true;
    public bool DiffersFromOriginal => _session?.DiffersFromOriginal == true;
    public string UndoTooltip => _session != null ? $"{_session.UndoDescription} (Ctrl+Z)" : "Undo";
    public string RedoTooltip => _session != null ? $"{_session.RedoDescription} (Ctrl+Y)" : "Redo";
    public string TrackDisplayName => _audioEditor?.TrackDisplayName ?? "No audio loaded";

    public string SelectionScopeLabel
    {
        get
        {
            if (_session is not { HasSelection: true }) return string.Empty;
            double s = _session.CurrentBuffer.FrameToSeconds(_session.SelectionStartFrame);
            double e = _session.CurrentBuffer.FrameToSeconds(_session.SelectionEndFrame);
            return $"Apply to Audio Editor selection only ({s:0.00}s – {e:0.00}s)";
        }
    }

    private SpeciesVoicePresetDefinition _selectedPreset;
    public SpeciesVoicePresetDefinition SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (value == null || ReferenceEquals(_selectedPreset, value)) return;
            _selectedPreset = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedPresetDescription));
            if (!_suppressPresetSliderReset)
            {
                ApplyPresetDefaults(value);
            }
            InvalidatePreviewCache();
            if (_playback.IsPlaying && !PreviewDryMode)
            {
                _ = StartFilteredPreviewAsync();
            }
        }
    }

    public string SelectedPresetDescription => SelectedPreset?.Description ?? string.Empty;

    private double _intensityPercent = 85.0;
    public double IntensityPercent
    {
        get => _intensityPercent;
        set
        {
            double clamped = Math.Clamp(Math.Round(value), 0.0, 100.0);
            if (SetField(ref _intensityPercent, clamped))
            {
                OnPropertyChanged(nameof(IntensityDisplayText));
                InvalidatePreviewCache();
            }
        }
    }
    public string IntensityDisplayText => $"{IntensityPercent:0}%";

    private double _pitchSemitones;
    public double PitchSemitones
    {
        get => _pitchSemitones;
        set
        {
            double clamped = Math.Clamp(Math.Round(value * 2.0) / 2.0, -6.0, 6.0);
            if (SetField(ref _pitchSemitones, clamped))
            {
                OnPropertyChanged(nameof(PitchDisplayText));
                InvalidatePreviewCache();
            }
        }
    }
    public string PitchDisplayText => PitchSemitones > 0 ? $"+{PitchSemitones:0.#} st" : $"{PitchSemitones:0.#} st";

    private double _resonancePercent = 65.0;
    public double ResonancePercent
    {
        get => _resonancePercent;
        set
        {
            double clamped = Math.Clamp(Math.Round(value), 0.0, 100.0);
            if (SetField(ref _resonancePercent, clamped))
            {
                OnPropertyChanged(nameof(ResonanceDisplayText));
                InvalidatePreviewCache();
            }
        }
    }
    public string ResonanceDisplayText => $"{ResonancePercent:0}%";

    private double _ambiencePercent = 25.0;
    public double AmbiencePercent
    {
        get => _ambiencePercent;
        set
        {
            double clamped = Math.Clamp(Math.Round(value), 0.0, 100.0);
            if (SetField(ref _ambiencePercent, clamped))
            {
                OnPropertyChanged(nameof(AmbienceDisplayText));
                InvalidatePreviewCache();
            }
        }
    }
    public string AmbienceDisplayText => $"{AmbiencePercent:0}%";

    private bool _applyToSelectionOnly = true;
    public bool ApplyToSelectionOnly
    {
        get => _applyToSelectionOnly;
        set
        {
            if (SetField(ref _applyToSelectionOnly, value))
            {
                InvalidatePreviewCache();
            }
        }
    }

    private bool _loopPreview;
    public bool LoopPreview
    {
        get => _loopPreview;
        set
        {
            if (SetField(ref _loopPreview, value) && (_playback.IsPlaying || _playback.IsPaused))
            {
                var (start, end) = GetActiveRange();
                _playback.UpdateLoopRange(value, start, end);
            }
        }
    }

    private bool _previewDryMode;
    public bool PreviewDryMode
    {
        get => _previewDryMode;
        set
        {
            if (SetField(ref _previewDryMode, value))
            {
                OnPropertyChanged(nameof(PreviewButtonText));
                if (_playback.IsPlaying)
                {
                    RestartPreviewWithCurrentMode();
                }
            }
        }
    }

    public string PreviewButtonText => _isRendering
        ? "Rendering…"
        : _playback.IsPlaying
            ? "Pause"
            : PreviewDryMode ? "Preview Dry" : "Preview Filter";

    private string _statusText = "Choose a species preset and click Preview Filter";
    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    #endregion

    #region Preset & Rendering Helpers

    public SpeciesVoiceFilterSettings BuildCurrentSettings()
    {
        var preset = SelectedPreset ?? Presets[0];
        return new SpeciesVoiceFilterSettings(
            preset.Id,
            IntensityPercent / 100.0,
            PitchSemitones,
            ResonancePercent / 100.0,
            AmbiencePercent / 100.0);
    }

    private void ApplyPresetDefaults(SpeciesVoicePresetDefinition preset)
    {
        if (preset == null) return;
        _suppressPresetSliderReset = true;
        try
        {
            IntensityPercent = preset.DefaultIntensity * 100.0;
            PitchSemitones = preset.DefaultPitchSemitones;
            ResonancePercent = preset.DefaultResonance * 100.0;
            AmbiencePercent = preset.DefaultAmbience * 100.0;
        }
        finally
        {
            _suppressPresetSliderReset = false;
        }
    }

    private (int Start, int End) GetActiveRange()
    {
        if (_session is not { HasAudio: true }) return (0, 0);
        return ApplyToSelectionOnly && _session.HasSelection
            ? (_session.SelectionStartFrame, _session.SelectionEndFrame)
            : (0, _session.CurrentBuffer.FrameCount);
    }

    private void InvalidatePreviewCache()
    {
        _cachedFilteredBuffer = null;
        _cachedSourceBuffer = null;
        _cachedSettings = null;
    }

    private async Task<AudioEditorBuffer> GetOrRenderFilteredBufferAsync()
    {
        if (_session is not { HasAudio: true }) return null;
        var source = _session.CurrentBuffer;
        var settings = BuildCurrentSettings();
        var (start, end) = GetActiveRange();

        if (_cachedFilteredBuffer != null &&
            ReferenceEquals(_cachedSourceBuffer, source) &&
            Equals(_cachedSettings, settings) &&
            _cachedStartFrame == start &&
            _cachedEndFrame == end)
        {
            return _cachedFilteredBuffer;
        }

        _isRendering = true;
        StatusText = $"Rendering {SelectedPreset.DisplayName}…";
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(PreviewButtonText));
        try
        {
            var rendered = await Task.Run(() => SpeciesVoiceFilters.Apply(source, start, end, settings));
            _cachedSourceBuffer = source;
            _cachedSettings = settings;
            _cachedStartFrame = start;
            _cachedEndFrame = end;
            _cachedFilteredBuffer = rendered;
            StatusText = $"{SelectedPreset.DisplayName} ready";
            return rendered;
        }
        finally
        {
            _isRendering = false;
            OnPropertyChanged(nameof(CanPreview));
            OnPropertyChanged(nameof(PreviewButtonText));
        }
    }

    private ResolvedBankAudioEffects GetActiveBankEffects()
    {
        var fx = _audioEditor?.TargetInfo?.BankEffects;
        return ApplyBankEffects && fx is { HasEffects: true } ? fx : null;
    }

    private async Task StartFilteredPreviewAsync()
    {
        if (!HasAudio) return;
        var (start, end) = GetActiveRange();
        AudioEditorBuffer bufferToPlay;
        if (PreviewDryMode)
        {
            bufferToPlay = _session.CurrentBuffer;
        }
        else
        {
            bufferToPlay = await GetOrRenderFilteredBufferAsync();
            if (bufferToPlay == null) return;
        }

        try
        {
            float vol = (float)(PreviewVolumeSlider?.Value ?? 0.75);
            _playback.Play(bufferToPlay, start, start, end, LoopPreview, vol, GetActiveBankEffects());
            UpdatePlayVisual();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Preview playback failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RestartPreviewWithCurrentMode()
    {
        _ = StartFilteredPreviewAsync();
    }

    #endregion

    #region Event Handlers

    private void OnSessionStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnSessionStateChanged);
            return;
        }
        InvalidatePreviewCache();
        RefreshBindings();
    }

    private void OnTargetInfoChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnTargetInfoChanged);
            return;
        }
        StopPlayback();
        InvalidatePreviewCache();
        RefreshBindings();
    }

    private void RefreshBindings()
    {
        OnPropertyChanged(nameof(HasAudio));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(IsModified));
        OnPropertyChanged(nameof(DiffersFromOriginal));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
        OnPropertyChanged(nameof(TrackDisplayName));
        OnPropertyChanged(nameof(SelectionScopeLabel));
        OnPropertyChanged(nameof(PreviewButtonText));
    }

    private void OnPlaybackStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnPlaybackStateChanged);
            return;
        }
        UpdatePlayVisual();
    }

    private void OnPlaybackEnded()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnPlaybackEnded);
            return;
        }
        UpdatePlayVisual();
    }

    private void UpdatePlayVisual()
    {
        if (PreviewPlayIcon != null)
            PreviewPlayIcon.Icon = _playback.IsPlaying ? EFontAwesomeIcon.Solid_Pause : EFontAwesomeIcon.Solid_Play;
        OnPropertyChanged(nameof(PreviewButtonText));
    }

    private async void PreviewPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (!HasAudio || _isRendering) return;
        if (_playback.IsPlaying)
        {
            _playback.Pause();
            UpdatePlayVisual();
        }
        else if (_playback.IsPaused)
        {
            _playback.Resume();
            UpdatePlayVisual();
        }
        else
        {
            await StartFilteredPreviewAsync();
        }
    }

    private void StopPreview_Click(object sender, RoutedEventArgs e) => StopPlayback();

    private void PreviewVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        _playback.SetVolume((float)e.NewValue);
    }

    private void ResetPresetDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedPreset != null)
        {
            ApplyPresetDefaults(SelectedPreset);
            InvalidatePreviewCache();
            StatusText = $"Reset {SelectedPreset.DisplayName} defaults";
        }
    }

    private async void ApplyFilter_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPreview || _session == null) return;
        StopPlayback();
        var settings = BuildCurrentSettings();
        bool selectionOnly = ApplyToSelectionOnly && _session.HasSelection;

        try
        {
            var filtered = await GetOrRenderFilteredBufferAsync();
            if (filtered == null) return;
            bool applied = _session.ApplySpeciesFilter(settings, selectionOnly, filtered);
            if (applied)
            {
                StatusText = $"Applied {SelectedPreset.DisplayName} (ready to save in Audio Editor)";
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "Species filter failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ExportFilteredWav_Click(object sender, RoutedEventArgs e)
    {
        if (!CanPreview) return;
        var filtered = await GetOrRenderFilteredBufferAsync();
        if (filtered == null) return;

        string baseName = _audioEditor?.TargetInfo?.ExportBaseFileName;
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "Audio";
        string presetTag = SelectedPreset.Id.ToString();
        var fx = GetActiveBankEffects();

        var dialog = new SaveFileDialog
        {
            Title = fx != null ? $"Export {SelectedPreset.DisplayName} WAV (with FX)" : $"Export {SelectedPreset.DisplayName} WAV",
            Filter = "Wave PCM File|*.wav",
            FileName = fx != null ? $"{baseName}_{presetTag}_Effects.wav" : $"{baseName}_{presetTag}.wav"
        };
        if (DirectoryMemory.ShowDialog(dialog, Window.GetWindow(this)) != true) return;

        try
        {
            if (fx != null)
            {
                using var dryStream = new MemoryStream();
                filtered.WriteWav(dryStream);
                dryStream.Position = 0;
                byte[] effected = BankAudioEffects.RenderWaveWithEffects(dryStream, fx);
                File.WriteAllBytes(dialog.FileName, effected);
            }
            else
            {
                filtered.SaveWav(dialog.FileName);
            }
            StatusText = $"Exported {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "WAV export failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenInAudioEditor_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        OpenAudioEditorRequested?.Invoke();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        _session?.Undo();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        _session?.Redo();
    }

    private void Revert_Click(object sender, RoutedEventArgs e)
    {
        StopPlayback();
        _session?.RevertToOriginal();
    }

    private void SpeciesFilterControl_Unloaded(object sender, RoutedEventArgs e) => StopPlayback();

    #endregion

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
