using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FontAwesome5;
using LegendaryExplorer.Audio;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.Soundplorer;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.UnrealExtensions.Classes;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using Microsoft.Win32;
using NAudio.Wave;
using NAudio.WaveFormRenderer;
using AudioStreamHelper = LegendaryExplorer.UnrealExtensions.AudioStreamHelper;
using WwiseStream = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseStream;
using Color = System.Drawing.Color;
using IValueConverter = System.Windows.Data.IValueConverter;
using WwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel
{
    /// <summary>
    /// Interaction logic for Soundpanel.xaml
    /// </summary>
    public partial class Soundpanel
    {
        internal const string AllHircCategories = "All HIRC Types";

        public sealed class NavigationTarget
        {
            public string Label { get; }
            public ExportEntry Export { get; }

            public NavigationTarget(string label, ExportEntry export)
            {
                Label = label;
                Export = export;
            }
        }

        private sealed class BulkSoundReplaceResult
        {
            public int UpdatedPackageCount { get; set; }
            public int UpdatedExportCount { get; set; }
            public List<string> FailedPackages { get; } = new();
        }

        public ObservableCollectionExtended<object> ExportInformationList { get; } = new();
        public ObservableCollectionExtended<NavigationTarget> NavigationTargets { get; } = new();
        public ObservableCollectionExtended<string> HIRCCategoryOptions { get; } = new();
        public string afcPath = "";
        readonly DispatcherTimer seekbarUpdateTimer = new();
        private bool SeekUpdatingDueToTimer;
        private bool SeekDragging;
        Stream audioStream;

        /// <summary>
        /// Notified when the seekbar position has changed.
        /// </summary>
        public event EventHandler<AudioPlayheadEventArgs> SeekbarPositionChanged;

        /// <summary>
        /// Notified when playback state changes (playing, paused, stopped).
        /// </summary>
        public event EventHandler<bool> PlaybackStateChanged;

        /// <summary>
        /// Requests that the hosting tool select an export related to the currently displayed audio.
        /// </summary>
        public event Action<ExportEntry> NavigationRequested;

        public ISACTListBankChunk CurrentLoadedISACTEntry { get; private set; }
        public AFCFileEntry CurrentLoadedAFCFileEntry { get; private set; }
        public WwiseBank CurrentLoadedWwisebank { get; private set; }
        private bool canEditBank;
        public bool CanEditBank
        {
            get => canEditBank;
            private set => SetProperty(ref canEditBank, value);
        }

        /// <summary>
        /// The cached stream source is used to determine if we should unload the current vorbis stream
        /// when pressing play again after playback has been stopped.
        /// </summary>
        private object CachedStreamSource { get; set; }

        private enum PlaybackState
        {
            Playing,
            Stopped,
            Paused
        }

        public bool IsPlaying => _playbackState == PlaybackState.Playing;
        public bool IsPaused => _playbackState == PlaybackState.Paused;

        private PlaybackState _playbackState;
        private bool RestartingDueToLoop;

        private SoundpanelAudioPlayer _audioPlayer;
        private object _audioEditorLoadedSource;
        private bool _isApplyingFromAudioEditor;

        public bool ShowAudioEditorTab => !PlayBackOnlyMode && !MiniPlayerMode;
        private bool IsAudioEditorTabSelected => SoundPanel_TabsControl?.SelectedItem == SoundPanel_AudioEditorTab;

        #region Dependency Properties

        /// <summary>
        /// The UI host that is hosting this instance of Soundpanel. This is set as busy when replacing audio.
        /// </summary>
        public IBusyUIHost HostingControl
        {
            get => (IBusyUIHost)GetValue(HostingControlProperty);
            set => SetValue(HostingControlProperty, value);
        }

        public static readonly DependencyProperty HostingControlProperty = DependencyProperty.Register(nameof(HostingControl), typeof( IBusyUIHost ), typeof( Soundpanel ));

        public ObservableCollectionExtended<HIRCDisplayObject> HIRCObjects { get; set; } = new();
        public ICollectionView HIRCObjectsView { get; }

        /// <summary>
        /// Sets whether audio replacement should be allowed
        /// </summary>
        public bool PlayBackOnlyMode
        {
            get => (bool)GetValue(PlayBackOnlyModeProperty);
            set => SetValue(PlayBackOnlyModeProperty, value);
        }

        public static readonly DependencyProperty PlayBackOnlyModeProperty = DependencyProperty.Register(nameof(PlayBackOnlyMode), typeof( bool ), typeof( Soundpanel ), new PropertyMetadata(default(bool), PlayBackOnlyModeChanged));

        private static void PlayBackOnlyModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Soundpanel sp)
            {
                sp.OnPropertyChanged(nameof(ShowAudioEditorTab));
                if ((bool)e.NewValue && sp.IsAudioEditorTabSelected)
                {
                    sp.SoundPanel_TabsControl.SelectedItem = sp.SoundPanel_PlayerTab;
                }
            }
        }

        public int SeekbarUpdatePeriod
        {
            get => (int)GetValue(SeekbarUpdatePeriodProperty);
            set => SetValue(SeekbarUpdatePeriodProperty, value);
        }
        public static readonly DependencyProperty SeekbarUpdatePeriodProperty = DependencyProperty.Register(nameof(SeekbarUpdatePeriod), typeof( int ), typeof( Soundpanel ), new PropertyMetadata(250, SeekbarUpdatePeriodChanged));

        private static void SeekbarUpdatePeriodChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Soundpanel sp)
            {
                sp.seekbarUpdateTimer.Interval = new TimeSpan(0, 0, 0, 0, (int)e.NewValue);
            }
        }

        public bool MiniPlayerMode
        {
            get => (bool)GetValue(MiniPlayerModeProperty);
            set => SetValue(MiniPlayerModeProperty, value);
        }
        public static readonly DependencyProperty MiniPlayerModeProperty = DependencyProperty.Register(nameof(MiniPlayerMode), typeof( bool ), typeof( Soundpanel ), new PropertyMetadata(default(bool), MiniPlayerModeChanged));

        public bool GenerateWaveformGraph
        {
            get => (bool)GetValue(GenerateWaveformGraphProperty);
            set => SetValue(GenerateWaveformGraphProperty, value);
        }
        public static readonly DependencyProperty GenerateWaveformGraphProperty = DependencyProperty.Register(nameof(GenerateWaveformGraph), typeof( bool ), typeof( Soundpanel ), new PropertyMetadata(default(bool), GenerateWaveFormChanged));

        private static void GenerateWaveFormChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Soundpanel)
            {
            }
        }

        private static void MiniPlayerModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Soundpanel sp)
            {
                sp.OnPropertyChanged(nameof(ShowAudioEditorTab));
                if ((bool)e.NewValue)
                {
                    // MiniPlayerMode enabled
                    sp.ExportInfoListBox.Visibility = Visibility.Collapsed;
                    foreach (var item in sp.SoundPanel_TabsControl.Items)
                        ((TabItem)item).Visibility = Visibility.Collapsed;
                }
                else
                {
                    // MiniPlayerMode disabled
                    sp.ExportInfoListBox.Visibility = Visibility.Visible;
                    foreach (var item in sp.SoundPanel_TabsControl.Items)
                    {
                        var tab = (TabItem)item;
                        tab.Visibility = tab == sp.SoundPanel_AudioEditorTab && !sp.ShowAudioEditorTab
                            ? Visibility.Collapsed
                            : Visibility.Visible;
                    }
                }
            }
        }

        #endregion

        #region Constructor and On_Loaded

        public Soundpanel() : base("Soundpanel")
        {
            PlayPauseIcon = EFontAwesomeIcon.Solid_Play;
            LoadCommands();
            CurrentVolume = 0.65f;
            _playbackState = PlaybackState.Stopped;
            seekbarUpdateTimer.Interval = new TimeSpan(0, 0, 0, 0, 250);
            seekbarUpdateTimer.Tick += UpdateSeekBarPos;
            HIRCObjectsView = CollectionViewSource.GetDefaultView(HIRCObjects);
            HIRCObjectsView.Filter = item => item is HIRCDisplayObject hirc
                                             && MatchesHircFilter(hirc, HIRCFilterText, SelectedHIRCCategory);
            HIRCCategoryOptions.Add(AllHircCategories);
            InitializeComponent();
            AudioEditorView.ApplyHandler = ApplyEditedAudioAsync;
            AudioEditorView.SetBinding(AudioEditorControl.ApplyBankEffectsProperty,
                new Binding(nameof(ApplyBankEffects)) { Source = this, Mode = BindingMode.TwoWay });
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                var popped = new Soundpanel { ApplyBankEffects = ApplyBankEffects };
                bool openInEditor = IsAudioEditorTabSelected;
                var elhw = new ExportLoaderHostedWindow(popped, CurrentLoadedExport)
                {
                    Title = $"Sound Player - {CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}",
                    Height = openInEditor ? 580 : 400,
                    Width = openInEditor ? 760 : 400
                };
                elhw.Show();
                if (openInEditor)
                {
                    popped.OpenAudioEditorTab();
                }
            }
        }

        public void OpenAudioEditorTab()
        {
            if (!ShowAudioEditorTab || SoundPanel_TabsControl == null || SoundPanel_AudioEditorTab == null) return;
            SoundPanel_TabsControl.SelectedItem = SoundPanel_AudioEditorTab;
            SyncAudioEditorToCurrentSelection();
        }

        public override void PoppedOut(ExportLoaderHostedWindow elhw)
        {
            //todo: improve ui layout on popout
        }

        #endregion

        #region Binding Vars

        private bool _applyBankEffects;
        public bool ApplyBankEffects
        {
            get => _applyBankEffects;
            set
            {
                if (SetProperty(ref _applyBankEffects, value))
                {
                    StopPlaying();
                }
            }
        }

        public bool CanExportAudioFlag => CanExportAudio(null);

        private bool _repeating;
        public bool Repeating
        {
            get => _repeating;
            set => SetProperty(ref _repeating, value);
        }

        private EFontAwesomeIcon _playPauseImageSource;
        public EFontAwesomeIcon PlayPauseIcon
        {
            get => _playPauseImageSource;
            set => SetProperty(ref _playPauseImageSource, value);
        }

        private string _title;
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        private float _currentVolume;
        public float CurrentVolume
        {
            get => _currentVolume;
            set => SetProperty(ref _currentVolume, value);
        }

        private double _currentTrackLength;
        public double CurrentTrackLength
        {
            get => _currentTrackLength;
            set => SetProperty(ref _currentTrackLength, value);
        }

        private double _currentTrackPosition;
        public double CurrentTrackPosition
        {
            get => _currentTrackPosition;
            set
            {
                if (value.Equals(_currentTrackPosition)) return;
                //Debug.WriteLine("trackpos: " + value);
                _currentTrackPosition = value;
                SeekUpdatingDueToTimer = true;
                OnPropertyChanged();
                SeekUpdatingDueToTimer = false;
            }
        }

        private string _hircFilterText = string.Empty;
        public string HIRCFilterText
        {
            get => _hircFilterText;
            set
            {
                if (SetProperty(ref _hircFilterText, value ?? string.Empty))
                {
                    HIRCObjectsView.Refresh();
                }
            }
        }

        private string _selectedHircCategory = AllHircCategories;
        public string SelectedHIRCCategory
        {
            get => _selectedHircCategory;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? AllHircCategories : value;
                if (SetProperty(ref _selectedHircCategory, normalized))
                {
                    HIRCObjectsView.Refresh();
                }
            }
        }

        private string _searchStatusText;
        public string SearchStatusText
        {
            get => _searchStatusText;
            private set => SetProperty(ref _searchStatusText, value);
        }

        private HIRCDisplayObject _selectedHIRCObject;

        public HIRCDisplayObject SelectedHIRCObject
        {
            get => _selectedHIRCObject;
            set
            {
                if (SetProperty(ref _selectedHIRCObject, value) && value != null)
                    HIRCObjectSelected?.Invoke(value.Item.Item.Id);
            }
        }

        private WwiseBankScans _wwiseBankScans;

        public WwiseBankScans WwiseBankScans
        {
            get => _wwiseBankScans;
            set => SetProperty(ref _wwiseBankScans, value);
        }

        #endregion

        #region Commands

        public ICommand ReplaceAudioCommand { get; set; }
        public ICommand ExportAudioCommand { get; set; }
        public ICommand ExportAudioWithEffectsCommand { get; set; }
        public ICommand StartPlaybackCommand { get; set; }
        public ICommand StopPlaybackCommand { get; set; }
        public ICommand NavigateToExportCommand { get; private set; }

        public ICommand TrackControlMouseDownCommand { get; set; }
        public ICommand TrackControlMouseUpCommand { get; set; }
        public ICommand VolumeControlValueChangedCommand { get; set; }
        public ICommand CommitCommand { get; set; }
        public ICommand SearchHIRCHexCommand { get; private set; }
        public RelayCommand PlayHIRCCommand { get; set; }

        private void LoadCommands()
        {
            // Player commands
            ReplaceAudioCommand = new RelayCommand(ReplaceAudio, CanReplaceAudio);
            ExportAudioCommand = new RelayCommand(ExportAudio, CanExportAudio);
            ExportAudioWithEffectsCommand = new RelayCommand(ExportAudioWithEffects, CanExportAudio);
            StartPlaybackCommand = new GenericCommand(StartPlayback, CanStartPlayback);
            StopPlaybackCommand = new RelayCommand(StopPlayback, CanStopPlayback);
            NavigateToExportCommand = new RelayCommand(NavigateToExport);

            // Event commands
            TrackControlMouseDownCommand = new RelayCommand(TrackControlMouseDown, CanTrackControlMouseDown);
            TrackControlMouseUpCommand = new RelayCommand(TrackControlMouseUp, CanTrackControlMouseUp);
            VolumeControlValueChangedCommand = new GenericCommand(VolumeControlValueChanged);

            //WwisebankEditor commands
            CommitCommand = new GenericCommand(CommitBankToFile, CanCommitBankToFile);
            SearchHIRCHexCommand = new GenericCommand(SearchHIRCHex, CanSearchHIRCHex);

            // HIRC commands
            PlayHIRCCommand = new RelayCommand(PlayHIRC, CanPlayHIRC);
        }

        private bool CanCommitBankToFile() => CanEditBank && HasPendingHIRCChanges;

        private void CommitBankToFile()
        {
            CurrentLoadedWwisebank = WwiseAudio.ReplaceHierarchy(CurrentLoadedExport, HIRCObjects.Select(x => x.Item));
            foreach (var hircObject in HIRCObjects)
                hircObject.DataChanged = false;
        }

        #endregion

        #region Export Loading (WwiseBank, WwiseStream, SoundNodeWave)

        public override void LoadExport(ExportEntry exportEntry)
        {
            try
            {
                ExportEntry requestedExport = exportEntry;
                bool refreshingBank = CurrentLoadedExport == exportEntry && CurrentLoadedWwisebank != null;
                var selectedWem = refreshingBank ? ExportInfoListBox.SelectedItem as EmbeddedWEMFile : null;
                ExportInformationList.ClearEx();
                ClearNavigationTargets();
                if (!refreshingBank)
                {
                    HIRCFilterText = string.Empty;
                    SelectedHIRCCategory = AllHircCategories;
                }
                CurrentLoadedWwisebank = null;
                CanEditBank = false;
                StopPlaying();
                CurrentLoadedExport = null;
                exportEntry = ResolveAudioExport(exportEntry);
                if (exportEntry is null)
                {
                    return;
                }

                if (!MiniPlayerMode)
                {
                    PopulateNavigationTargets(requestedExport, exportEntry);
                }

                if (exportEntry.ClassName == "WwiseStream")
                {
                    ExportInformationList.Add($"#{exportEntry.UIndex} {exportEntry.ClassName} : {exportEntry.ObjectName.Instanced}");
                    if (requestedExport?.ClassName == "WwiseEvent")
                    {
                        ExportInformationList.Add($"Referenced by WwiseEvent #{requestedExport.UIndex} : {requestedExport.ObjectName.Instanced}");
                    }
                    if (SoundPanel_TabsControl.SelectedItem == SoundPanel_HircsTab)
                    {
                        SoundPanel_TabsControl.SelectedItem = SoundPanel_PlayerTab;
                    }
                    WwiseStream w = exportEntry.GetBinaryData<WwiseStream>();
                    ExportInformationList.Add($"Filename : {w.Filename ?? "Stored in this package"}");
                    if (!PlayBackOnlyMode)
                    {
                        ExportInformationList.Add($"Data size: {w.DataSize} bytes");
                        ExportInformationList.Add($"Data offset: 0x{w.DataOffset:X8}");
                        string wemId = $"ID: 0x{w.Id:X8}";
                        if (ShouldReverseIDEndianness)
                        {
                            wemId += $" | 0x{ReverseBytes((uint)w.Id):X8} (Reversed)";
                        }

                        ExportInformationList.Add(wemId);
                    }

                    if (w.Filename != null && !PlayBackOnlyMode)
                    {
                        try
                        {
                            var samefolderpath = Directory.GetParent(exportEntry.FileRef.FilePath);
                            string afcPath = Path.Combine(samefolderpath.FullName, w.Filename + ".afc");
                            var headerbytes = new byte[0x56];
                            bool bytesread = false;
                            if (!File.Exists(afcPath))
                            {
                                afcPath = w.GetPathToAFC();
                            }
                            if (File.Exists(afcPath))
                            {
                                using FileStream fs = new FileStream(afcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                                fs.Seek(w.DataOffset, SeekOrigin.Begin);
                                bytesread = fs.ReadAtLeast(headerbytes, headerbytes.Length, throwOnEndOfStream: false) == headerbytes.Length;
                            }

                            if (bytesread)
                            {
                                //Parse it
                                ExportInformationList.Add("---------Referenced Audio Header----------");
                                ASCIIEncoding ascii = new ASCIIEncoding();
                                var riffTag = ascii.GetString(headerbytes, 0, 4);
                                Endian endian = Endian.Little;
                                if (riffTag == "RIFF") endian = Endian.Little;
                                if (riffTag == "RIFX") endian = Endian.Big;

                                ExportInformationList.Add("0x00 RIFF tag: " + riffTag);
                                ExportInformationList.Add("0x04 File size: " + EndianReader.ToInt32(headerbytes, 4, endian) + " bytes");
                                ExportInformationList.Add("0x08 WAVE tag: " + ascii.GetString(headerbytes, 8, 4));
                                ExportInformationList.Add("0x0C Format tag: " + ascii.GetString(headerbytes, 0xC, 4));
                                ExportInformationList.Add("0x10 Format size: " + GetHexForUI(headerbytes, 0x10, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x14 Codec ID: " + GetHexForUI(headerbytes, 0x14, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x16 Channel count: " + GetHexForUI(headerbytes, 0x16, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x18 Sample rate: " + GetHexForUI(headerbytes, 0x18, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x1C Average bits per second: " + GetHexForUI(headerbytes, 0x1C, 2, exportEntry.FileRef.Endian));

                                ExportInformationList.Add("0x20 Unknown 6: " + GetHexForUI(headerbytes, 0x20, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x24 Unknown 7: " + GetHexForUI(headerbytes, 0x24, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x26 Unknown 8: " + GetHexForUI(headerbytes, 0x26, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x28 Unknown 9: " + GetHexForUI(headerbytes, 0x28, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x2C Unknown 10: " + GetHexForUI(headerbytes, 0x2C, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x2E Unknown 11: " + GetHexForUI(headerbytes, 0x2E, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x30 Unknown 12: " + GetHexForUI(headerbytes, 0x30, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x34 Unknown 13: " + GetHexForUI(headerbytes, 0x34, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x38 Unknown 14: " + GetHexForUI(headerbytes, 0x38, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x3A Unknown 15: " + GetHexForUI(headerbytes, 0x3A, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x3C Unknown 16: " + GetHexForUI(headerbytes, 0x3C, 4, exportEntry.FileRef.Endian));

                                ExportInformationList.Add("0x40 Unknown 17: " + GetHexForUI(headerbytes, 0x40, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x44 Unknown 18: " + GetHexForUI(headerbytes, 0x44, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x46 Unknown 19: " + GetHexForUI(headerbytes, 0x46, 2, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x48 Unknown 20: " + GetHexForUI(headerbytes, 0x48, 4, exportEntry.FileRef.Endian));
                                ExportInformationList.Add("0x4C Unknown 21: " + GetHexForUI(headerbytes, 0x4C, 4, exportEntry.FileRef.Endian));

                                ExportInformationList.Add("0x50-56 Fully unknown: " + GetHexForUI(headerbytes, 0x50, 6, exportEntry.FileRef.Endian));
                            }
                        }
                        catch
                        {
                            // ignored
                        }
                    }

                    CurrentLoadedExport = exportEntry;
                }

                if (exportEntry.ClassName == "WwiseBank")
                {
                    var wb = CurrentLoadedWwisebank = exportEntry.GetBinaryData<WwiseBank>();
                    ExportInformationList.Add($"#{exportEntry.UIndex} {exportEntry.ClassName} : {exportEntry.ObjectName.Instanced} (Bank ID 0x{wb.Id:X8})");

                    CanEditBank = wb.Bank != null && !wb.IsLegacyLE2(exportEntry.Game);
                    if (!CanEditBank)
                    {
                        ExportInformationList.Add(wb.Bank == null ? "Empty soundbank." : "Legacy LE2 soundbank (version 38) is read-only.");
                        if (SoundPanel_TabsControl.SelectedItem == SoundPanel_HircsTab)
                        {
                            SoundPanel_TabsControl.SelectedItem = SoundPanel_PlayerTab;
                        }
                        HIRCObjects.Clear();
                    }
                    else if (!refreshingBank || !HasPendingHIRCChanges)
                    {
                        HIRCObjects.Clear();
                        HIRCObjects.AddRange(HIRCDisplayObject.CreateFromBank(wb.Bank, exportEntry.Game));
                        RefreshHircCategoryOptions();
                    }

                    if (wb.Bank?.EmbeddedFiles.Count > 0)
                    {
                        int i = 0;
                        foreach (var file in wb.Bank.EmbeddedFiles)
                        {
                            uint id = file.Id;
                            byte[] bytes = file.Data;
                            string wemId = id.ToString("X8");
                            if (ShouldReverseIDEndianness)
                            {
                                wemId = $"{ReverseBytes(id):X8} (Reversed)";
                            }

                            string wemHeader = Encoding.ASCII.GetString(bytes, 0, Math.Min(4, bytes.Length));
                            string wemName = $"{i}: Embedded WEM 0x{wemId}";
                            EmbeddedWEMFile wem = new EmbeddedWEMFile(bytes, wemName, id);
                            if (wemHeader is "RIFF" or "RIFX")
                            {
                                ExportInformationList.Add(wem);
                                if (selectedWem?.Id == id) ExportInfoListBox.SelectedItem = wem;
                            }
                            else
                            {
                                ExportInformationList.Add($"{wemName} - No RIFF/RIFX header ({wemHeader})");
                            }

                            i++;
                        }
                    }
                    else
                    {
                        ExportInformationList.Add("This soundbank has no embedded WEM files");
                    }

                    CurrentLoadedExport = exportEntry;

                    WwiseBankScans = null;
                    if (CanEditBank)
                    {
                        WwiseBankScans = new WwiseBankScans();
                        WwiseBankScans.Scan_WwiseBank(exportEntry.Data, exportEntry);
                    }
                }

                if (exportEntry.ClassName == "SoundNodeWave")
                {
                    CurrentLoadedExport = exportEntry;

                    ExportInformationList.Add($"#{exportEntry.UIndex} {exportEntry.ClassName} : {exportEntry.ObjectName.Instanced}");
                    try
                    {
                        var samples = ISACTAudio.GetSamples(exportEntry);
                        foreach (var sample in samples)
                            ExportInformationList.Add(sample);
                        if (samples.Count == 0)
                            ExportInformationList.Add("This export contains no playable audio.");
                        else
                            ExportInfoListBox.SelectedItem = samples[0];
                    }
                    catch (Exception exception)
                    {
                        ExportInformationList.Add(exception.Message);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine("Error: " + e.Message);
            }
            finally
            {
                OnPropertyChanged(nameof(CanExportAudioFlag));
                if (IsAudioEditorTabSelected && !_isApplyingFromAudioEditor)
                {
                    SyncAudioEditorToCurrentSelection();
                }
            }
        }

        public override void UnloadExport()
        {
            waveformImage.Source = null;
            ClearNavigationTargets();
            CachedStreamSource = null;
            CanEditBank = false;
            CurrentLoadedExport = null;
            OnPropertyChanged(nameof(CanExportAudioFlag));
            if (CurrentLoadedISACTEntry == null && CurrentLoadedAFCFileEntry == null && !_isApplyingFromAudioEditor)
            {
                _audioEditorLoadedSource = null;
                AudioEditorView?.ClearAudio();
            }
        }

        private void ClearNavigationTargets()
        {
            NavigationTargets.ClearEx();
            if (WwiseNavigationItemsControl != null)
            {
                WwiseNavigationItemsControl.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateNavigationTargets(ExportEntry requestedExport, ExportEntry audioExport)
        {
            if (requestedExport?.ClassName == "WwiseEvent" && audioExport?.ClassName == "WwiseStream")
            {
                NavigationTargets.Add(new NavigationTarget(
                    $"Go to WwiseStream (Exp {audioExport.UIndex})", audioExport));
                WwiseNavigationItemsControl.Visibility = Visibility.Visible;
                return;
            }

            if (requestedExport?.ClassName != "WwiseStream")
            {
                return;
            }

            foreach (ExportEntry wwiseEvent in WwiseHelper.GetMatchingWwiseEvents(requestedExport))
            {
                NavigationTargets.Add(new NavigationTarget(GetWwiseEventNavigationLabel(wwiseEvent), wwiseEvent));
            }

            WwiseNavigationItemsControl.Visibility = NavigationTargets.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private static string GetWwiseEventNavigationLabel(ExportEntry wwiseEvent)
        {
            string[] nameParts = wwiseEvent.ObjectName.Name.Split('_');
            for (int i = 0; i < nameParts.Length - 1; i++)
            {
                if (!int.TryParse(nameParts[i], out _))
                {
                    continue;
                }

                if (nameParts[i + 1].Equals("f", StringComparison.OrdinalIgnoreCase))
                {
                    return $"Go to Female WwiseEvent (Exp {wwiseEvent.UIndex})";
                }

                if (nameParts[i + 1].Equals("m", StringComparison.OrdinalIgnoreCase))
                {
                    return $"Go to Male WwiseEvent (Exp {wwiseEvent.UIndex})";
                }
            }

            return $"Go to {wwiseEvent.ObjectName.Instanced} (Exp {wwiseEvent.UIndex})";
        }

        private void NavigateToExport(object parameter)
        {
            if (parameter is NavigationTarget target)
            {
                NavigationRequested?.Invoke(target.Export);
            }
        }

        /// <summary>
        /// Resolves an export to the audio-bearing export that Soundpanel should load.
        /// </summary>
        public static ExportEntry ResolveAudioExport(ExportEntry exportEntry)
        {
            return exportEntry?.ClassName == "WwiseEvent"
                ? WwiseHelper.GetMatchingReferencedWwiseStream(exportEntry)
                : exportEntry;
        }

        public static bool CanParseStatic(ExportEntry exportEntry)
        {
            exportEntry = ResolveAudioExport(exportEntry);
            return exportEntry is not null
                   && ((exportEntry.FileRef.Game.IsGame1() && exportEntry.ClassName == "SoundNodeWave")
                       || (!exportEntry.FileRef.Game.IsGame1()
                           && (exportEntry.ClassName == "WwiseBank" || exportEntry.ClassName == "WwiseStream")));
        }

        internal static bool MatchesHircFilter(HIRCDisplayObject hirc, string filterText) =>
            MatchesHircFilter(hirc, filterText, AllHircCategories);

        internal static bool MatchesHircFilter(HIRCDisplayObject hirc, string filterText, string selectedCategory)
        {
            if (hirc == null)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(selectedCategory)
                && !string.Equals(selectedCategory, AllHircCategories, StringComparison.Ordinal)
                && !string.Equals(GetHircCategoryName(hirc), selectedCategory, StringComparison.Ordinal))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(filterText))
            {
                return true;
            }

            string query = filterText.Trim();
            string[] tokens = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            string idHex = hirc.ID.ToString("X8");
            string idDecimal = hirc.ID.ToString(CultureInfo.InvariantCulture);
            string indexText = hirc.Index.ToString(CultureInfo.InvariantCulture);
            string typeName = GetHircCategoryName(hirc);
            string description = hirc.SemanticDescription ?? string.Empty;

            return tokens.All(token =>
                indexText.Contains(token, StringComparison.OrdinalIgnoreCase)
                || idHex.Contains(token, StringComparison.OrdinalIgnoreCase)
                || idDecimal.Contains(token, StringComparison.OrdinalIgnoreCase)
                || typeName.Contains(token, StringComparison.OrdinalIgnoreCase)
                || description.Contains(token, StringComparison.OrdinalIgnoreCase));
        }

        private void RefreshHircCategoryOptions()
        {
            string previousCategory = SelectedHIRCCategory;
            var categories = HIRCObjects
                .Select(GetHircCategoryName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            HIRCCategoryOptions.ClearEx();
            HIRCCategoryOptions.Add(AllHircCategories);
            HIRCCategoryOptions.AddRange(categories);
            SelectedHIRCCategory = HIRCCategoryOptions.Contains(previousCategory)
                ? previousCategory
                : AllHircCategories;
            HIRCObjectsView.Refresh();
        }

        internal static string GetHircCategoryName(HIRCDisplayObject hirc) =>
            string.IsNullOrWhiteSpace(hirc?.SemanticTypeName)
                ? hirc?.Item?.Type?.Value.ToString() ?? string.Empty
                : hirc.SemanticTypeName;

        public override bool CanParse(ExportEntry exportEntry) => CanParseStatic(exportEntry);

        #endregion

        #region AFC Entry Loading

        internal void LoadAFCEntry(AFCFileEntry aEntry)
        {
            ExportInformationList.ClearEx();
            ClearNavigationTargets();

            ExportInformationList.Add($"Audio file in Audio File Cache");
            ExportInformationList.Add($"Filename : {aEntry.AFCPath}");
            ExportInformationList.Add($"Data size: {aEntry.DataSize} bytes");
            ExportInformationList.Add($"Data offset: 0x{aEntry.Offset:X8}");

            byte[] headerbytes = new byte[0x56];
            bool bytesread = false;

            try
            {
                if (File.Exists(aEntry.AFCPath))
                {
                    using (FileStream fs = new FileStream(aEntry.AFCPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        fs.Seek(aEntry.Offset, SeekOrigin.Begin);
                        bytesread = fs.ReadAtLeast(headerbytes, headerbytes.Length, throwOnEndOfStream: false) == headerbytes.Length;
                    }
                }

                if (bytesread)
                {
                    //Parse it
                    ExportInformationList.Add($"---------Wwise Audio Header----------");
                    ASCIIEncoding ascii = new ASCIIEncoding();
                    var riffTag = ascii.GetString(headerbytes, 0, 4);
                    Endian endian = Endian.Little;
                    if (riffTag == "RIFF") endian = Endian.Little;
                    if (riffTag == "RIFX") endian = Endian.Big;

                    ExportInformationList.Add("0x00 RIFF tag: " + riffTag);
                    ExportInformationList.Add("0x04 File size: " + EndianReader.ToInt32(headerbytes, 4, endian) + " bytes");
                    ExportInformationList.Add("0x08 WAVE tag: " + ascii.GetString(headerbytes, 8, 4));
                    ExportInformationList.Add("0x0C Format tag: " + ascii.GetString(headerbytes, 0xC, 4));
                    ExportInformationList.Add("0x10 Unknown 1: " + GetHexForUI(headerbytes, 0x10, 4, endian));
                    ExportInformationList.Add("0x14 Unknown 2: " + GetHexForUI(headerbytes, 0x14, 2, endian));
                    ExportInformationList.Add("0x16 Unknown 3: " + GetHexForUI(headerbytes, 0x16, 2, endian));
                    ExportInformationList.Add("0x18 Sample rate: " + GetHexForUI(headerbytes, 0x18, 4, endian));
                    ExportInformationList.Add("0x1C Unknown 5: " + GetHexForUI(headerbytes, 0x1C, 4, endian));

                    ExportInformationList.Add("0x20 Unknown 6: " + GetHexForUI(headerbytes, 0x20, 4, endian));
                    ExportInformationList.Add("0x24 Unknown 7: " + GetHexForUI(headerbytes, 0x24, 2, endian));
                    ExportInformationList.Add("0x26 Unknown 8: " + GetHexForUI(headerbytes, 0x26, 2, endian));
                    ExportInformationList.Add("0x28 Unknown 9: " + GetHexForUI(headerbytes, 0x28, 4, endian));
                    ExportInformationList.Add("0x2C Unknown 10: " + GetHexForUI(headerbytes, 0x2C, 2, endian));
                    ExportInformationList.Add("0x2E Unknown 11: " + GetHexForUI(headerbytes, 0x2E, 2, endian));
                    ExportInformationList.Add("0x30 Unknown 12: " + GetHexForUI(headerbytes, 0x30, 4, endian));
                    ExportInformationList.Add("0x34 Unknown 13: " + GetHexForUI(headerbytes, 0x34, 4, endian));
                    ExportInformationList.Add("0x38 Unknown 14: " + GetHexForUI(headerbytes, 0x38, 2, endian));
                    ExportInformationList.Add("0x3A Unknown 15: " + GetHexForUI(headerbytes, 0x3A, 2, endian));
                    ExportInformationList.Add("0x3C Unknown 16: " + GetHexForUI(headerbytes, 0x3C, 4, endian));

                    ExportInformationList.Add("0x40 Unknown 17: " + GetHexForUI(headerbytes, 0x40, 4, endian));
                    ExportInformationList.Add("0x44 Unknown 18: " + GetHexForUI(headerbytes, 0x44, 2, endian));
                    ExportInformationList.Add("0x46 Unknown 19: " + GetHexForUI(headerbytes, 0x46, 2, endian));
                    ExportInformationList.Add("0x48 Unknown 20: " + GetHexForUI(headerbytes, 0x48, 4, endian));
                    ExportInformationList.Add("0x4C Unknown 21: " + GetHexForUI(headerbytes, 0x4C, 4, endian));

                    ExportInformationList.Add("0x50-56 Fully unknown: " + GetHexForUI(headerbytes, 0x50, 6, endian));
                    CurrentLoadedAFCFileEntry = aEntry;
                    OnPropertyChanged(nameof(CanExportAudioFlag));
                    if (IsAudioEditorTabSelected)
                    {
                        SyncAudioEditorToCurrentSelection();
                    }
                }
            }
            catch
            {
            }
        }

        internal void UnloadAFCEntry()
        {
            CurrentLoadedAFCFileEntry = null;
            OnPropertyChanged(nameof(CanExportAudioFlag));
            if (CurrentLoadedExport == null && CurrentLoadedISACTEntry == null)
            {
                _audioEditorLoadedSource = null;
                AudioEditorView?.ClearAudio();
            }
        }

        #endregion

        #region ISACT Entry Loading

        internal void LoadISACTEntry(ISACTListBankChunk entry)
        {
            try
            {
                ExportInformationList.Clear();

                CurrentLoadedISACTEntry = entry;
                OnPropertyChanged(nameof(CanExportAudioFlag));
                if (IsAudioEditorTabSelected)
                {
                    SyncAudioEditorToCurrentSelection();
                }
            }
            catch
            {
            }
        }

        internal void UnloadISACTEntry()
        {
            CurrentLoadedISACTEntry = null;
            OnPropertyChanged(nameof(CanExportAudioFlag));
            if (CurrentLoadedExport == null && CurrentLoadedAFCFileEntry == null)
            {
                _audioEditorLoadedSource = null;
                AudioEditorView?.ClearAudio();
            }
        }

        #endregion

        #region Audio Playback

        public Stream GetPCMStream()
        {
            if (CurrentLoadedISACTEntry != null)
                return AudioStreamHelper.GetWaveStreamFromISBEntry(CurrentLoadedISACTEntry);
            if (CurrentLoadedExport?.ClassName == "SoundNodeWave" && ExportInfoListBox.SelectedItem is ISACTListBankChunk entry)
                return AudioStreamHelper.GetWaveStreamFromISBEntry(entry);
            if (CurrentLoadedAFCFileEntry != null)
                return WwiseAudio.DecodeWave(CurrentLoadedAFCFileEntry.Entry.ReadRaw());
            if (CurrentLoadedExport?.ClassName == "WwiseStream")
                return WwiseAudio.DecodeWave(CurrentLoadedExport.GetBinaryData<WwiseStream>().ReadRaw());
            if (ExportInfoListBox.SelectedItem is EmbeddedWEMFile wem)
                return WwiseAudio.DecodeWave(wem.WemData);
            return null;
        }

        private void PlayHIRC(object obj)
        {
            if (obj is HIRCDisplayObject { Item: { Type.Value: HircType.Sound, Item: Sound snd}})
            {
                var wems = ExportInformationList.OfType<EmbeddedWEMFile>().ToList();
                foreach (var v in wems.OrderBy(x => x.Id))
                {
                    Debug.WriteLine(v.Id.ToString("X8"));
                }

                var playItem = ExportInformationList.OfType<EmbeddedWEMFile>().FirstOrDefault(x => x.Id == snd.BankSourceData.MediaInformation.SourceId);
                if (playItem != null)
                {
                    // Found the matching item
                    ExportInfoListBox.SelectedItem = playItem;
                    StopPlayback(null);
                    if (CanStartPlayback())
                    {
                        StartPlayback();
                    }
                }
            }
        }

        private bool CanPlayHIRC(object obj)
        {
            return obj is HIRCDisplayObject
            {
                Item:
                {
                    Type.Value: HircType.Sound,
                    Item: Sound { BankSourceData.StreamType.Value : StreamType.StreamTypeInner.DataBnk }
                }
            };
        }

        private void StartPlayback()
        {
            StartOrPausePlaying();
        }

        public bool PlayWithEffects(double startPos = 0)
        {
            StopPlaying();
            return StartOrPausePlaying(startPos, applyEffectsOverride: true);
        }

        public bool StartOrPausePlaying(double startPos = 0, bool? applyEffectsOverride = null)
        {
            bool playToggle = true;
            if (_playbackState == PlaybackState.Stopped || _audioPlayer is null)
            {
                playToggle = InitAudio(applyEffectsOverride);
            }

            if (playToggle && _audioPlayer != null)
            {
                if (_playbackState is not PlaybackState.Playing)
                {
                    _audioPlayer.SetPosition(startPos);
                }
                _audioPlayer.TogglePlayPause(CurrentVolume);
                return true;
            }

            return false;
        }

        public bool InitAudio(bool? applyEffectsOverride = null)
        {
            bool success;
            if (audioStream == null)
            {
                UpdateAudioStream();
            }
            else
            {
                if (!RestartingDueToLoop)
                {
                    if ((CurrentLoadedISACTEntry != null && CachedStreamSource != CurrentLoadedISACTEntry) || (CurrentLoadedAFCFileEntry != null && CachedStreamSource != CurrentLoadedAFCFileEntry))
                    {
                        //invalidate the cache
                        UpdateAudioStream();
                    }

                    if (CurrentLoadedExport != null)
                    {
                        //check if cached is the same as what we want to play
                        if (CurrentLoadedExport.ClassName == "WwiseStream" && CachedStreamSource != CurrentLoadedExport)
                        {
                            //invalidate the cache
                            UpdateAudioStream();
                        }
                        else if (CurrentLoadedExport.ClassName == "WwiseBank" && CachedStreamSource != ExportInfoListBox.SelectedItem)
                        {
                            //Invalidate the cache
                            UpdateAudioStream();
                        }
                        else if (CurrentLoadedExport.ClassName == "SoundNodeWave" && CachedStreamSource != ExportInfoListBox.SelectedItem)
                        {
                            //Invalidate the cache
                            UpdateAudioStream();
                        }
                    }
                }
            }

            //check to make sure stream has loaded before we attempt to play it
            if (audioStream != null)
            {
                try
                {
                    audioStream.Position = 0;
                    Func<ISampleProvider, ISampleProvider> effectTransform = null;
                    if (applyEffectsOverride ?? ApplyBankEffects)
                    {
                        var resolved = ResolveCurrentBankEffects();
                        if (resolved.HasEffects)
                            effectTransform = s => BankAudioEffects.ApplyToPlayback(s, resolved);
                    }
                    _audioPlayer = new SoundpanelAudioPlayer(audioStream, CurrentVolume, effectTransform)
                    {
                        PlaybackStopType = SoundpanelAudioPlayer.PlaybackStopTypes.PlaybackStoppedReachingEndOfFile
                    };
                    _audioPlayer.PlaybackPaused += _audioPlayer_PlaybackPaused;
                    _audioPlayer.PlaybackResumed += _audioPlayer_PlaybackResumed;
                    _audioPlayer.PlaybackStopped += _audioPlayer_PlaybackStopped;
                    CurrentTrackLength = _audioPlayer.GetLengthInSeconds();
                    success = true;

                    // Start the timer.  Note that this call can be made from any thread.
                    seekbarUpdateTimer.Start();
                    // Timer callback code here...
                }
                catch (Exception)
                {
                    //error playing audio or initializing
                    audioStream = null;
                    success = false;
                }

                //_audioPlayer.Play(NAudio.Wave.PlaybackState.Stopped, CurrentVolume);
                //CurrentlyPlayingTrack = CurrentlySelectedTrack;
            }
            else
            {
                success = false;
            }
            if (success)
            {
                _playbackState = PlaybackState.Paused;
            }

            return success;
        }

        private void UpdateAudioStream()
        {
            try
            {
                audioStream = GetPCMStream();
            }
            catch (Exception ex)
            {
                audioStream = null;
                CachedStreamSource = null;
                MessageBox.Show(ex.Message, "Audio playback failed");
                return;
            }
            if (CurrentLoadedISACTEntry != null)
            {
                CachedStreamSource = CurrentLoadedISACTEntry;
            }

            if (CurrentLoadedAFCFileEntry != null)
            {
                CachedStreamSource = CurrentLoadedAFCFileEntry;
            }

            if (CurrentLoadedExport != null)
            {
                switch (CurrentLoadedExport.ClassName)
                {
                    case "WwiseStream":
                        CachedStreamSource = CurrentLoadedExport;
                        break;
                    case "WwiseBank":
                    case "SoundNodeWave":
                        CachedStreamSource = ExportInfoListBox.SelectedItem;
                        break;
                }
            }

            GenerateWaveform(audioStream);
        }

        private void UpdateSeekBarPos(object state, EventArgs e)
        {
            if (!SeekDragging)
            {
                CurrentTrackPosition = _audioPlayer?.GetPositionInSeconds() ?? 0;
            }
        }

        public bool CanStartPlayback()
        {
            if (audioStream != null) return true; //looping
            if (CurrentLoadedExport == null && CurrentLoadedISACTEntry == null && CurrentLoadedAFCFileEntry == null) return false;
            if (CurrentLoadedISACTEntry != null) return true;
            if (CurrentLoadedAFCFileEntry != null) return true;
            if (CurrentLoadedExport?.ClassName == "WwiseStream") return true;

            if (CurrentLoadedExport?.ClassName == "WwiseBank")
            {
                switch (ExportInfoListBox.SelectedItem)
                {
                    case null:
                    case string _:
                        return false; //nothing selected, or current wem is not playable
                    case EmbeddedWEMFile _:
                        return true;
                }
            }

            if (CurrentLoadedExport?.ClassName == "SoundNodeWave")
            {
                switch (ExportInfoListBox.SelectedItem)
                {
                    case null:
                        return false;
                    case ISACTListBankChunk _:
                        return true;
                    case EmbeddedWEMFile _:
                        return true;
                }
            }

            return false;
        }

        private void StopPlayback(object p)
        {
            StopPlaying();
        }

        public void StopPlaying()
        {
            seekbarUpdateTimer.Stop();
            CurrentTrackPosition = 0;
            UpdateSeekBarPos(null, null);
            if (_audioPlayer != null)
            {
                _audioPlayer.PlaybackStopType = SoundpanelAudioPlayer.PlaybackStopTypes.PlaybackStoppedByUser;
                _audioPlayer.Stop();
            }

            audioStream = null;
            _playbackState = PlaybackState.Stopped;
            PlayPauseIcon = EFontAwesomeIcon.Solid_Play;
            PlaybackStateChanged?.Invoke(this, false);
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// Stops any playing audio and starts playing the currently selected entry
        /// </summary>
        public void StartPlayingCurrentSelection()
        {
            if (IsAudioEditorTabSelected)
            {
                return;
            }
            if (_playbackState == PlaybackState.Stopped)
            {
                StartOrPausePlaying();
            }
            else
            {
                // If there is audio playing, stop it. The new audio entry will start once the PlaybackStopped event triggers.
                seekbarUpdateTimer.Stop();
                if (_audioPlayer != null)
                {
                    _audioPlayer.PlaybackStopType = SoundpanelAudioPlayer.PlaybackStopTypes.PlaybackSwitchedToNewFile;
                    _audioPlayer.Stop();
                }

                audioStream = null;
            }
        }

        private bool CanStopPlayback(object p) => _playbackState == PlaybackState.Playing || _playbackState == PlaybackState.Paused || audioStream != null;

        // Events
        private void TrackControlMouseDown(object p) => _audioPlayer?.Pause();

        private void TrackControlMouseUp(object p)
        {
            PlayFromCurrentTrackPosition();
        }

        private bool CanTrackControlMouseDown(object p) => _playbackState == PlaybackState.Playing;

        private bool CanTrackControlMouseUp(object p) => _playbackState == PlaybackState.Paused;

        private void VolumeControlValueChanged() => _audioPlayer?.SetVolume(CurrentVolume);

        private void _audioPlayer_PlaybackStopped()
        {
            _playbackState = PlaybackState.Stopped;
            PlayPauseIcon = EFontAwesomeIcon.Solid_Play;
            PlaybackStateChanged?.Invoke(this, false);

            CommandManager.InvalidateRequerySuggested();
            CurrentTrackPosition = 0;

            if (_audioPlayer.PlaybackStopType == SoundpanelAudioPlayer.PlaybackStopTypes.PlaybackStoppedReachingEndOfFile && Settings.Soundpanel_LoopAudio)
            {
                RestartingDueToLoop = true;
                StartPlayback();
                RestartingDueToLoop = false;
            }
            else if (_audioPlayer.PlaybackStopType == SoundpanelAudioPlayer.PlaybackStopTypes.PlaybackSwitchedToNewFile)
            {
                StartPlayback();
            }
        }

        private void _audioPlayer_PlaybackResumed()
        {
            _playbackState = PlaybackState.Playing;
            PlayPauseIcon = EFontAwesomeIcon.Solid_Pause;
            PlaybackStateChanged?.Invoke(this, true);
        }

        private void _audioPlayer_PlaybackPaused()
        {
            UpdateSeekBarPos(null, null);
            _playbackState = PlaybackState.Paused;
            PlayPauseIcon = EFontAwesomeIcon.Solid_Play;
            PlaybackStateChanged?.Invoke(this, false);
        }

        private void Seekbar_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
        {
            SeekDragging = true;
        }

        private void Seekbar_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            if (!SeekUpdatingDueToTimer)
            {
                PlayFromCurrentTrackPosition();
            }

            SeekDragging = false;
        }

        private void Seekbar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            SeekbarPositionChanged?.Invoke(this, new AudioPlayheadEventArgs(CurrentTrackPosition));
            if (!SeekUpdatingDueToTimer && !SeekDragging)
            {
                PlayFromCurrentTrackPosition();
            }
        }

        private void PlayFromCurrentTrackPosition()
        {
            if (_playbackState == PlaybackState.Stopped)
            {
                StartOrPausePlaying(CurrentTrackPosition);
            }
            else if (_audioPlayer != null)
            {
                _audioPlayer.SetPosition(CurrentTrackPosition);
                _audioPlayer.Play(NAudio.Wave.PlaybackState.Paused, CurrentVolume);
            }
        }

        private void RepeatingButton_Click(object sender, RoutedEventArgs e)
        {
            Settings.Soundpanel_LoopAudio = !Settings.Soundpanel_LoopAudio;
            Settings.Save();
        }

        public void FreeAudioResources()
        {
            StopPlaying();
            AudioEditorView?.StopPlayback();
            _audioPlayer?.Dispose();
        }

        #endregion

        #region Audio Exporting

        internal static void ExportISACTWave(ISACTListBankChunk entry, bool applyEffects = false, ExportEntry soundNodeWaveExport = null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Wave PCM File|*.wav",
                FileName = Path.GetFileNameWithoutExtension(entry.TitleInfo.Value) + (applyEffects ? "_Effects.wav" : ".wav")
            };
            if (dialog.ShowDialog() != true)
                return;
            try
            {
                if (applyEffects)
                    BankAudioEffects.ExportIsactWaveWithEffects(soundNodeWaveExport, entry, dialog.FileName);
                else
                    AudioStreamHelper.ExportISACTWave(entry, dialog.FileName);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "ISACT export failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private ResolvedBankAudioEffects ResolveCurrentBankEffects()
        {
            if (CurrentLoadedISACTEntry != null)
                return BankAudioEffects.Resolve(null, CurrentLoadedISACTEntry);
            return BankAudioEffects.Resolve(CurrentLoadedExport, ExportInfoListBox.SelectedItem);
        }

        private void ExportAudioSplitButton_Click(object sender, RoutedEventArgs e) => ExportAudio(null);

        private void ExportAudioDryMenu_Click(object sender, RoutedEventArgs e)
        {
            ExportAudioSplitButton.IsOpen = false;
            ExportAudio(null);
        }

        private void ExportAudioWithEffectsMenu_Click(object sender, RoutedEventArgs e)
        {
            ExportAudioSplitButton.IsOpen = false;
            ExportAudioWithEffects(null);
        }

        private void ExportAudioWithEffects(object p) => ExportAudioCore(applyEffects: true);

        private void ExportAudio(object p) => ExportAudioCore(applyEffects: false);

        private void ExportAudioCore(bool applyEffects)
        {
            if (CurrentLoadedISACTEntry != null)
            {
                ExportISACTWave(CurrentLoadedISACTEntry, applyEffects);
                return;
            }
            if (ExportInfoListBox.SelectedItem is ISACTListBankChunk entry)
            {
                ExportISACTWave(entry, applyEffects, CurrentLoadedExport);
                return;
            }

            var afc = CurrentLoadedAFCFileEntry;
            var wem = ExportInfoListBox.SelectedItem as EmbeddedWEMFile;
            var export = CurrentLoadedExport;
            string suffix = applyEffects ? "_Effects.wav" : ".wav";
            var dialog = new SaveFileDialog
            {
                Filter = "Wave PCM File|*.wav",
                FileName = afc != null ? $"{Path.GetFileNameWithoutExtension(afc.AFCPath)}_{afc.Offset}{suffix}"
                    : wem != null ? $"{export.ObjectName.Instanced}_0x{wem.Id:X8}{suffix}" : $"{export.ObjectName.Instanced}{suffix}"
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var media = afc?.Entry.ReadRaw() ?? wem?.WemData ?? export.GetBinaryData<WwiseStream>().ReadRaw();
                if (applyEffects && export != null)
                    BankAudioEffects.ExportWwiseWaveWithEffects(export, wem?.Id ?? 0u, media, dialog.FileName);
                else
                    WwiseAudio.ExportWave(media, dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Wwise export failed");
            }
        }

        private bool CanExportAudio(object p)
        {
            if (CurrentLoadedExport == null && CurrentLoadedISACTEntry == null && CurrentLoadedAFCFileEntry == null) return false;
            if (CurrentLoadedISACTEntry != null) return true;
            if (CurrentLoadedAFCFileEntry != null) return true;
            if (CurrentLoadedExport != null)
            {
                switch (CurrentLoadedExport.ClassName)
                {
                    case "WwiseStream":
                        return true;
                    case "WwiseBank":
                        return ExportInfoListBox.SelectedItem is EmbeddedWEMFile;
                    case "SoundNodeWave":
                        return ExportInfoListBox.SelectedItem is ISACTListBankChunk lbc && (lbc.SampleData != null ||
                               lbc.SampleOffset != null);
                }
            }

            return false;
        }

        #endregion

        #region Audio Replacement

        /// <summary>
        /// Determines whether the selected ISACT sample or package audio export supports replacement.
        /// </summary>
        private bool CanReplaceAudio(object obj)
        {
            if (CurrentLoadedISACTEntry != null && HostingControl is SoundplorerWPF soundplorer)
                return File.Exists(soundplorer.LoadedISBFilePath);
            if (CurrentLoadedExport == null) return false;
            if (CurrentLoadedExport.IsDefaultObject) return false;
            if (CurrentLoadedExport.ClassName == "WwiseStream")
            {
                return WwiseAudio.SupportsReplacement(CurrentLoadedExport.Game);
            }

            if (CurrentLoadedExport.ClassName == "WwiseBank")
            {
                return CanEditBank && ExportInfoListBox.SelectedItem is EmbeddedWEMFile &&
                       WwiseAudio.SupportsReplacement(CurrentLoadedExport.Game);
            }

            if (Settings.PackageEditor_ShowExperiments && CurrentLoadedExport.ClassName == "SoundNodeWave")
            {
                var data = ObjectBinary.From<SoundNodeWave>(CurrentLoadedExport);
                return data.RawData.Any(); // This probably needs a bit more expansion
            }

            return false;
        }

        /// <summary>
        /// Dispatches replacement to the handler for an external ISB sample or package audio export.
        /// </summary>
        private async void ReplaceAudio(object obj)
        {
            if (CurrentLoadedISACTEntry != null)
            {
                // External ISBs need refreshed package offsets after replacement.
                await ReplaceExternalISBSample();
                return;
            }
            if (CurrentLoadedExport == null) return;
            if (CurrentLoadedExport.ClassName is "WwiseStream" or "WwiseBank")
            {
                await ReplaceAudioFromWave();
                return;
            }

            if (CurrentLoadedExport.ClassName == "SoundNodeWave")
            {
                await ReplaceEmbeddedSoundNodeWave();
            }
        }

        /// <summary>
        /// Replaces the selected external ISB sample and optionally refreshes its package metadata.
        /// </summary>
        private async Task ReplaceExternalISBSample()
        {
            if (CurrentLoadedISACTEntry == null || HostingControl is not SoundplorerWPF soundplorer ||
                !File.Exists(soundplorer.LoadedISBFilePath))
                return;

            // A publication from another window can reload the selection while a picker is open.
            IntBankChunk sampleIndexChunk = CurrentLoadedISACTEntry.GetChunk("indx") as IntBankChunk;
            if (sampleIndexChunk is null)
            {
                MessageBox.Show("The selected ISACT sample has no resource index.", "Cannot replace sample",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string bankPath = soundplorer.LoadedISBFilePath;
            int sampleIndex = sampleIndexChunk.Value;
            string sampleName = CurrentLoadedISACTEntry.TitleInfo.Value;

            var audioDialog = new OpenFileDialog
            {
                Title = $"Replace {sampleName}",
                Filter = AudioImport.SourceFilter,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (audioDialog.ShowDialog(Window.GetWindow(this)) != true)
                return;

            string[] packages = [];
            MessageBoxResult updatePackage = MessageBox.Show(
                "Replacing audio can shift offsets in every package that uses this ISB.\n\nSelect all matching LE1 packages to refresh now?",
                "Refresh LE1 streaming metadata", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (updatePackage == MessageBoxResult.Cancel)
                return;
            if (updatePackage == MessageBoxResult.Yes)
            {
                packages = SoundplorerWPF.SelectStreamingPackages(Window.GetWindow(this));
                if (packages.Length == 0)
                    return;
            }

            try
            {
                HostingControl.IsBusy = true;
                HostingControl.BusyText = "Compiling and replacing ISACT sample";
                using var import = new AudioImport();
                string inputWave = await import.PrepareFileAsync(audioDialog.FileName);
                // Release the loaded ISB before replacing it on disk.
                FreeAudioResources();
                var result = await ISACTBankBuilder.ReplaceFinalBankSampleFromWave(bankPath, sampleIndex, inputWave,
                    bankPath, expectedSampleName: sampleName, packagePaths: packages);
                SoundplorerWPF.ReloadPublishedBanks(bankPath);
                if (packages.Length == 0)
                {
                    MessageBox.Show($"Replaced sample {result.SampleIndex}: {result.SampleName}\n\n" +
                        "No packages were refreshed. For any packages using this ISB, use ISACT > Refresh streaming metadata.",
                        "ISACT sample replaced", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "ISACT replacement failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                HostingControl.IsBusy = false;
            }
        }

        private async Task ReplaceEmbeddedSoundNodeWave()
        {
            var export = CurrentLoadedExport;
            var replacementTarget = ExportInfoListBox.SelectedItem as ISACTListBankChunk;
            if (replacementTarget == null)
                return;

            OpenFileDialog d = new OpenFileDialog
            {
                Title = "Select replacement audio",
                Filter = AudioImport.SourceFilter,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            bool? res = d.ShowDialog();
            if (!res.HasValue || !res.Value)
            {
                return;
            }
            try
            {
                if (replacementTarget.GetChunk("indx") is not IntBankChunk index)
                    throw new InvalidDataException("The selected recording has no resource index.");
                using var import = new AudioImport();
                string wave = await import.PrepareFileAsync(d.FileName);
                ISACTAudio.ReplaceEmbeddedSample(export, index.Value, wave, expectedSampleName: replacementTarget.TitleInfo.Value);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "ISACT replacement failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public async Task ReplaceAudioFromWave(string sourceFile = null, ExportEntry forcedExport = null, WwiseConversionSettingsPackage conversionSettings = null)
        {
            var export = forcedExport ?? CurrentLoadedExport;
            if (export == null || export.IsDefaultObject || !WwiseAudio.SupportsReplacement(export.Game)) return;
            if (export.ClassName == "WwiseBank" && !CanEditBank) return;
            var wem = export.ClassName == "WwiseBank" ? ExportInfoListBox.SelectedItem as EmbeddedWEMFile : null;
            if (wem == null && export.ClassName != "WwiseStream") return;

            if (sourceFile == null)
            {
                string filter = wem == null ? AudioImport.SourceFilter : export.Game == MEGame.ME3
                    ? AudioImport.SourceFilter + "|Wwise encoded Ogg|*.ogg" : AudioImport.WwiseFilter;
                var dialog = new OpenFileDialog { Filter = filter, CustomPlaces = AppDirectories.GameCustomPlaces };
                if (DirectoryMemory.ShowDialog(dialog) != true) return;
                sourceFile = dialog.FileName;
            }

            bool preEncoded = wem != null && (export.Game == MEGame.ME3
                ? AudioImport.IsWwiseOgg(sourceFile) : AudioImport.IsWem(sourceFile));
            if (!preEncoded && conversionSettings == null)
            {
                var options = new SoundReplaceOptionsDialog(Window.GetWindow(this), wem == null && export.Game.IsGame3(),
                    export.Game, wem == null ? export.GetProperty<NameProperty>("Filename")?.Value.Instanced : null,
                    showBulkReplaceOption: wem == null);
                if (options.ShowDialog() != true) return;
                conversionSettings = options.ChosenSettings;
            }

            bool bulkReplace = wem == null && conversionSettings?.BulkReplaceSameExportName == true;
            BulkSoundReplaceResult bulkReplaceResult = null;
            try
            {
                StopPlaying();
                if (HostingControl != null)
                {
                    HostingControl.BusyText = bulkReplace ? "Converting and bulk replacing audio" : "Converting and replacing audio";
                    HostingControl.IsBusy = true;
                }
                var encoded = preEncoded ? await File.ReadAllBytesAsync(sourceFile)
                    : await AudioImport.EncodeWwiseAsync(export.Game, sourceFile, conversionSettings?.TargetSamplerate ?? 0);
                if (wem == null)
                {
                    if (bulkReplace)
                    {
                        bulkReplaceResult = await Task.Run(() => BulkReplaceAudioFromWwiseEncodedFile(encoded, export,
                            conversionSettings.UpdateReferencedEvents, conversionSettings.DestinationAFCFile,
                            conversionSettings.BulkReplaceFolder));
                    }
                    else
                    {
                        WwiseAudio.ReplaceStream(export, encoded, conversionSettings.DestinationAFCFile, conversionSettings.UpdateReferencedEvents);
                    }
                }
                else
                {
                    var bank = WwiseAudio.ReplaceEmbedded(export, wem.Id, encoded);
                    if (CurrentLoadedExport == export)
                    {
                        CurrentLoadedWwisebank = bank;
                        int index = ExportInformationList.IndexOf(wem);
                        if (index >= 0)
                        {
                            bool selected = ExportInfoListBox.SelectedItem == wem;
                            ExportInformationList[index] = new EmbeddedWEMFile(bank.Bank.EmbeddedFiles.Single(file => file.Id == wem.Id).Data, wem.Name, wem.Id);
                            if (selected) ExportInfoListBox.SelectedIndex = index;
                        }
                    }
                }
                if (CurrentLoadedExport == export) UpdateAudioStream();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Wwise replacement failed");
                return;
            }
            finally
            {
                if (HostingControl != null) HostingControl.IsBusy = false;
            }

            if (bulkReplaceResult?.FailedPackages.Count > 0)
            {
                string summary = $"Replaced audio in {bulkReplaceResult.UpdatedExportCount} export(s) across {bulkReplaceResult.UpdatedPackageCount} package(s)." +
                    "\n\nFailed packages:\n" + string.Join("\n", bulkReplaceResult.FailedPackages);

                MessageBox.Show(summary, "Bulk replace audio", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void ReplaceAudioFromWwiseEncodedFile(string filePath = null, ExportEntry forcedExport = null, bool updateReferencedEvents = false, string destAFCBasename = null)
        {
            var export = forcedExport ?? CurrentLoadedExport;
            if (export?.ClassName != "WwiseStream" || export.IsDefaultObject || !WwiseAudio.SupportsReplacement(export.Game)) return;
            if (filePath == null)
            {
                var dialog = new OpenFileDialog
                {
                    Filter = export.Game == MEGame.ME3 ? "Wwise Encoded Ogg|*.ogg" : "Wwise Wem File|*.wem",
                    CustomPlaces = AppDirectories.GameCustomPlaces
                };
                if (DirectoryMemory.ShowDialog(dialog) != true) return;
                filePath = dialog.FileName;
            }
            try
            {
                string destination = destAFCBasename;
                if (destination == null)
                {
                    var stream = export.GetBinaryData<WwiseStream>();
                    destination = stream.GetPathToAFC();
                    if (!stream.IsPCCStored && string.IsNullOrEmpty(destination))
                    {
                        var afc = new OpenFileDialog { Filter = $"{stream.Filename}.afc|{stream.Filename}.afc" };
                        if (DirectoryMemory.ShowDialog(afc) != true) return;
                        destination = afc.FileName;
                    }
                }
                StopPlaying();
                WwiseAudio.ReplaceStream(export, AudioStreamHelper.ReadAudioForImport(filePath, export.Game),
                    string.IsNullOrEmpty(destination) ? null : destination, updateReferencedEvents);
                if (CurrentLoadedExport == export) UpdateAudioStream();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Wwise replacement failed");
            }
        }

        private static bool ReplaceWwiseStreamAudio(ExportEntry exportToWorkOn, byte[] encoded, bool updateReferencedEvents, string destAFCBasename)
        {
            if (exportToWorkOn?.ClassName != "WwiseStream")
            {
                return false;
            }

            WwiseAudio.ReplaceStream(exportToWorkOn, encoded, destAFCBasename, updateReferencedEvents);
            return true;
        }

        private static BulkSoundReplaceResult BulkReplaceAudioFromWwiseEncodedFile(byte[] encoded, ExportEntry sourceExport, bool updateReferencedEvents, string destAFCBasename, string folderPath)
        {
            BulkSoundReplaceResult result = new BulkSoundReplaceResult();
            string targetName = sourceExport.ObjectName.Instanced;
            string targetClass = sourceExport.ClassName;
            string currentPackagePath = Path.GetFullPath(sourceExport.FileRef.FilePath);

            int currentPackageUpdates = ReplaceMatchingAudioExports(sourceExport.FileRef, targetName, targetClass, encoded, updateReferencedEvents, destAFCBasename);
            if (currentPackageUpdates > 0)
            {
                sourceExport.FileRef.Save();
                result.UpdatedPackageCount++;
                result.UpdatedExportCount += currentPackageUpdates;
            }

            foreach (string packagePath in Directory.EnumerateFiles(folderPath, "*", SearchOption.TopDirectoryOnly)
                                                 .Where(x => x.RepresentsPackageFilePath())
                                                 .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFullPath(packagePath).Equals(currentPackagePath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    using IMEPackage package = MEPackageHandler.OpenMEPackage(packagePath, forceLoadFromDisk: true);
                    if (package.Game != sourceExport.Game)
                    {
                        continue;
                    }

                    int updatedExports = ReplaceMatchingAudioExports(package, targetName, targetClass, encoded, updateReferencedEvents, destAFCBasename);
                    if (updatedExports <= 0)
                    {
                        continue;
                    }

                    package.Save();
                    result.UpdatedPackageCount++;
                    result.UpdatedExportCount += updatedExports;
                }
                catch (Exception ex)
                {
                    result.FailedPackages.Add($"{Path.GetFileName(packagePath)}: {ex.Message}");
                }
            }

            return result;
        }

        private static int ReplaceMatchingAudioExports(IMEPackage package, string targetName, string targetClass, byte[] encoded, bool updateReferencedEvents, string destAFCBasename)
        {
            int updatedExports = 0;
            foreach (ExportEntry export in package.Exports.Where(x => x.ClassName == targetClass && x.ObjectName.Instanced.Equals(targetName, StringComparison.OrdinalIgnoreCase)))
            {
                if (ReplaceWwiseStreamAudio(export, encoded, updateReferencedEvents, destAFCBasename))
                {
                    updatedExports++;
                }
            }

            return updatedExports;
        }

        #endregion

        #region Listbox Events

        private void WEMItem_KeyDown(object sender, KeyEventArgs e)
        {
            if (e is KeyEventArgs ke)
            {
                switch (ke.Key)
                {
                    case Key.Space:
                        if (CanStartPlayback())
                        {
                            StartOrPausePlaying();
                        }
                        ke.Handled = true;
                        break;
                    case Key.Escape:
                        StopPlaying();
                        ke.Handled = true;
                        break;
                }
            }
        }

        private void ExportInfoListBox_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            object currentSelectedItem = ExportInfoListBox.SelectedItem;
            if (currentSelectedItem is EmbeddedWEMFile)
            {
                StartPlayingCurrentSelection();
            }

            if (currentSelectedItem is ISACTListBankChunk bankEntry && bankEntry.SampleData != null)
            {
                StartPlayingCurrentSelection();
            }
        }

        private void ExportInfoListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(CanExportAudioFlag));
            if (IsAudioEditorTabSelected && !_isApplyingFromAudioEditor)
            {
                SyncAudioEditorToCurrentSelection();
            }
            object currentSelectedItem = ExportInfoListBox.SelectedItem;
            if (_playbackState == PlaybackState.Playing && 
                (currentSelectedItem is EmbeddedWEMFile || currentSelectedItem is ISACTListBankChunk bankEntry && bankEntry.SampleData != null))
            {
                if (Settings.Soundpanel_LoopAudio)
                {
                    StartPlayingCurrentSelection();
                }
                else
                {
                    StopPlaying();
                }
            }
        }

        #endregion

        #region HIRC Panel

        public event Action<uint> HIRCObjectSelected;

        private bool CanSearchHIRCHex()
        {
            string hexString = SearchHIRCHex_TextBox.Text.Replace(" ", string.Empty);
            if (hexString.Length == 0)
                return false;
            if (!IsHexString(hexString))
            {
                return false;
            }

            if (hexString.Length % 2 != 0)
            {
                return false;
            }

            return true;
        }

        private void SearchHIRCHex()
        {
            if (CurrentLoadedWwisebank == null)
                return;
            int currentSelectedHIRCIndex = HIRC_ListBox.SelectedIndex;
            if (currentSelectedHIRCIndex == -1)
                currentSelectedHIRCIndex = 0;
            string hexString = SearchHIRCHex_TextBox.Text.Replace(" ", string.Empty);
            if (hexString.Length == 0)
                return;
            if (!IsHexString(hexString))
            {
                SearchStatusText = "Illegal characters in Hex String";
                return;
            }

            if (hexString.Length % 2 != 0)
            {
                SearchStatusText = "Odd number of characters in Hex String";
                return;
            }

            byte[] buff = new byte[hexString.Length / 2];
            for (int i = 0; i < hexString.Length / 2; i++)
            {
                buff[i] = Convert.ToByte(hexString.Substring(i * 2, 2), 16);
            }

            var count = HIRCObjects.Count;
            var hexboxIndex = (int)HIRCItemEditor.GetSelectedHex() + 1;
            for (var i = 0; i < count; i++)
            {
                byte[] hirc = HIRCObjects[(i + currentSelectedHIRCIndex) % count].Data; //search from selected index, and loop back around
                int indexIn = hirc.IndexOfArray(buff, hexboxIndex);
                if (indexIn > -1)
                {
                    HIRC_ListBox.SelectedIndex = (i + currentSelectedHIRCIndex) % count;
                    HIRCItemEditor.SelectHex(indexIn, buff.Length);
                    //searchHexStatus.Text = "";
                    return;
                }

                hexboxIndex = 0;
            }

            SearchStatusText = "Hex not found";
        }

        public bool HasPendingHIRCChanges => HIRCObjects.Any(x => x.DataChanged);
        private static bool ShouldReverseIDEndianness => Settings.Soundplorer_ReverseIDDisplayEndianness;

        private void Searchbox_OnKeyUpHandler(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return && CanSearchHIRCHex())
            {
                SearchHIRCHex();
            }
        }

        private void CloneHIRCObject(object sender, RoutedEventArgs e)
        {
            if (CanEditBank && HIRC_ListBox.SelectedItem is HIRCDisplayObject h)
            {
                var clone = h.Clone();
                clone.Index = HIRCObjects.Count;
                HIRCObjects.Add(clone);
                HIRC_ListBox.ScrollIntoView(clone);
                SelectedHIRCObject = clone;
            }
        }

        #endregion

        #region Soundpanel Closing

        private void Soundpanel_Unloaded(object sender, RoutedEventArgs e)
        {
            seekbarUpdateTimer?.Stop();
            AudioEditorView?.StopPlayback();
        }

        /// <summary>
        /// Call this method when the soundpanel is being destroyed to release the audio and stop playback.
        /// </summary>
        public void Soundpanel_Unload()
        {
            StopPlaying();
            AudioEditorView?.StopPlayback();
            _audioPlayer?.Dispose();
        }

        public override void Dispose()
        {
            FreeAudioResources();
            AudioEditorView?.Dispose();
            HIRCItemEditor?.Dispose();
            waveformImage.Source = null;
            CurrentLoadedWwisebank = null;
        }

        #endregion

        #region Audio Editor Tab Integration

        private void SoundPanel_TabsControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, SoundPanel_TabsControl)) return;

            bool editorSelected = IsAudioEditorTabSelected;
            if (BottomPlayerBarGrid != null)
            {
                BottomPlayerBarGrid.Visibility = editorSelected ? Visibility.Collapsed : Visibility.Visible;
            }

            if (editorSelected)
            {
                StopPlaying();
                if (CurrentLoadedExport?.ClassName == "WwiseBank" && ExportInfoListBox.SelectedItem is not EmbeddedWEMFile)
                {
                    var firstWem = ExportInformationList.OfType<EmbeddedWEMFile>().FirstOrDefault();
                    if (firstWem != null)
                    {
                        ExportInfoListBox.SelectedItem = firstWem;
                    }
                }
                SyncAudioEditorToCurrentSelection();
            }
            else
            {
                AudioEditorView?.StopPlayback();
            }
        }

        private object GetCurrentAudioEditorSourceKey()
        {
            if (CurrentLoadedISACTEntry != null) return CurrentLoadedISACTEntry;
            if (CurrentLoadedAFCFileEntry != null) return CurrentLoadedAFCFileEntry;
            if (CurrentLoadedExport == null) return null;
            return CurrentLoadedExport.ClassName switch
            {
                "WwiseStream" => CurrentLoadedExport,
                "WwiseBank" => ExportInfoListBox.SelectedItem as EmbeddedWEMFile,
                "SoundNodeWave" => ExportInfoListBox.SelectedItem as ISACTListBankChunk,
                _ => null
            };
        }

        private void SyncAudioEditorToCurrentSelection(bool forceReload = false)
        {
            if (AudioEditorView == null) return;

            object sourceKey = GetCurrentAudioEditorSourceKey();
            if (!forceReload && ReferenceEquals(sourceKey, _audioEditorLoadedSource) && sourceKey != null)
            {
                return;
            }

            _audioEditorLoadedSource = sourceKey;
            if (sourceKey == null)
            {
                if (!forceReload && AudioEditorView.HasAudio)
                {
                    // Preserve standalone external audio loaded directly via Audio Editor's "Load..." button.
                    return;
                }

                string emptyMsg = CurrentLoadedExport?.ClassName == "WwiseBank"
                    ? "Select an embedded WEM in the Player tab to edit"
                    : "No playable audio selected";
                AudioEditorView.ClearAudio(emptyMsg);
                return;
            }

            try
            {
                using Stream pcmStream = GetPCMStream();
                if (pcmStream == null)
                {
                    AudioEditorView.ClearAudio("Audio stream could not be decoded");
                    return;
                }

                var buffer = AudioEditorBuffer.FromStream(pcmStream);
                var targetInfo = BuildAudioEditorTargetInfo();
                AudioEditorView.LoadAudio(buffer, targetInfo);
            }
            catch (Exception ex)
            {
                AudioEditorView.ClearAudio($"Decode failed: {ex.Message}");
            }
        }

        private AudioEditorTargetInfo BuildAudioEditorTargetInfo()
        {
            ResolvedBankAudioEffects bankEffects = null;
            try
            {
                bankEffects = ResolveCurrentBankEffects();
            }
            catch
            {
                bankEffects = ResolvedBankAudioEffects.Empty();
            }

            if (CurrentLoadedISACTEntry != null)
            {
                string title = CurrentLoadedISACTEntry.TitleInfo?.Value ?? "ISACT Sample";
                bool canReplaceIsb = HostingControl is SoundplorerWPF sp && File.Exists(sp.LoadedISBFilePath)
                                     && CurrentLoadedISACTEntry.GetChunk("indx") is IntBankChunk;
                return new AudioEditorTargetInfo(
                    AudioEditorTargetKind.ExternalIsbSample,
                    title,
                    Path.GetFileNameWithoutExtension(title),
                    null,
                    MEGame.LE1,
                    canReplaceIsb,
                    "Apply to ISB",
                    "External ISB file is not available for replacement",
                    "External ISACT Sample Bank (.isb)",
                    false,
                    bankEffects);
            }

            if (CurrentLoadedAFCFileEntry != null)
            {
                string baseName = $"{Path.GetFileNameWithoutExtension(CurrentLoadedAFCFileEntry.AFCPath)}_{CurrentLoadedAFCFileEntry.Offset}";
                return new AudioEditorTargetInfo(
                    AudioEditorTargetKind.ReadOnlyAfcEntry,
                    baseName,
                    baseName,
                    null,
                    CurrentLoadedAFCFileEntry.Entry.CodebookGame,
                    false,
                    "Apply",
                    "Standalone AFC entries cannot be edited in place. Use Export WAV or open the referencing package.",
                    "Read-only AFC entry (Export WAV available)",
                    false,
                    bankEffects);
            }

            if (CurrentLoadedExport?.ClassName == "WwiseStream")
            {
                var stream = CurrentLoadedExport.GetBinaryData<WwiseStream>();
                bool supported = !CurrentLoadedExport.IsDefaultObject && WwiseAudio.SupportsReplacement(CurrentLoadedExport.Game);
                string display = $"#{CurrentLoadedExport.UIndex} {CurrentLoadedExport.ObjectName.Instanced}";
                string disabledReason = CurrentLoadedExport.Game == MEGame.ME2
                    ? "Replacing WwiseStream audio is not supported in ME2. Use Export WAV instead."
                    : "Replacement is not supported for this WwiseStream.";

                if (stream.IsPCCStored)
                {
                    return new AudioEditorTargetInfo(
                        AudioEditorTargetKind.EmbeddedWwiseStream,
                        display,
                        CurrentLoadedExport.ObjectName.Instanced,
                        CurrentLoadedExport.FileRef,
                        CurrentLoadedExport.Game,
                        supported,
                        "Apply to Export",
                        disabledReason,
                        "Stored in package (embedded)",
                        CurrentLoadedExport.Game.IsGame3(),
                        bankEffects);
                }

                return new AudioEditorTargetInfo(
                    AudioEditorTargetKind.ExternalWwiseStream,
                    display,
                    CurrentLoadedExport.ObjectName.Instanced,
                    CurrentLoadedExport.FileRef,
                    CurrentLoadedExport.Game,
                    supported,
                    "Apply to Export",
                    disabledReason,
                    string.Empty,
                    CurrentLoadedExport.Game.IsGame3(),
                    bankEffects);
            }

            if (CurrentLoadedExport?.ClassName == "WwiseBank" && ExportInfoListBox.SelectedItem is EmbeddedWEMFile wem)
            {
                bool supported = CanEditBank && !CurrentLoadedExport.IsDefaultObject && WwiseAudio.SupportsReplacement(CurrentLoadedExport.Game);
                return new AudioEditorTargetInfo(
                    AudioEditorTargetKind.WwiseBankWem,
                    $"{CurrentLoadedExport.ObjectName.Instanced} · 0x{wem.Id:X8}",
                    $"{CurrentLoadedExport.ObjectName.Instanced}_0x{wem.Id:X8}",
                    CurrentLoadedExport.FileRef,
                    CurrentLoadedExport.Game,
                    supported,
                    "Apply to Bank",
                    CanEditBank ? "Replacement is not supported for this game." : "This soundbank is read-only.",
                    $"Embedded WEM 0x{wem.Id:X8}",
                    false,
                    bankEffects);
            }

            if (CurrentLoadedExport?.ClassName == "SoundNodeWave" && ExportInfoListBox.SelectedItem is ISACTListBankChunk sample)
            {
                string title = sample.TitleInfo?.Value ?? CurrentLoadedExport.ObjectName.Instanced;
                bool canReplace = !CurrentLoadedExport.IsDefaultObject
                                  && sample.SampleData != null
                                  && sample.GetChunk("indx") is IntBankChunk;
                return new AudioEditorTargetInfo(
                    AudioEditorTargetKind.EmbeddedSoundNodeWave,
                    title,
                    Path.GetFileNameWithoutExtension(title),
                    CurrentLoadedExport.FileRef,
                    CurrentLoadedExport.Game,
                    canReplace,
                    "Apply to Export",
                    "Only embedded SoundNodeWave samples can be replaced directly here. Streamed samples are stored in an external ISB.",
                    canReplace ? "Embedded ISACT sample (SoundNodeWave)" : "Streamed ISACT sample (open .isb to edit)",
                    false,
                    bankEffects);
            }

            return new AudioEditorTargetInfo(
                AudioEditorTargetKind.ReadOnlyOther,
                CurrentLoadedExport?.ObjectName.Instanced ?? "Audio",
                CurrentLoadedExport?.ObjectName.Instanced ?? "Audio",
                CurrentLoadedExport?.FileRef,
                CurrentLoadedExport?.Game ?? MEGame.Unknown,
                false,
                "Apply",
                "Replacement is not supported for this entry.",
                "Read-only audio",
                false,
                bankEffects);
        }

        private async Task<bool> ApplyEditedAudioAsync(AudioEditorApplyRequest request)
        {
            if (request?.Buffer == null || request.Buffer.FrameCount == 0) return false;

            string tempDir = Path.Combine(Path.GetTempPath(), $"LEX_AudioEditor_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            string tempWav = Path.Combine(tempDir, "edited.wav");

            try
            {
                request.Buffer.SaveWav(tempWav);

                if (CurrentLoadedISACTEntry != null)
                {
                    return await ApplyEditedExternalIsbSampleAsync(tempWav);
                }

                var export = CurrentLoadedExport;
                if (export == null || export.IsDefaultObject) return false;

                if (export.ClassName == "WwiseStream")
                {
                    if (!WwiseAudio.SupportsReplacement(export.Game)) return false;
                    StopPlaying();
                    if (HostingControl != null)
                    {
                        HostingControl.BusyText = "Encoding and applying edited audio";
                        HostingControl.IsBusy = true;
                    }
                    _isApplyingFromAudioEditor = true;
                    try
                    {
                        byte[] encoded = await AudioImport.EncodeWwiseAsync(export.Game, tempWav, request.TargetSampleRate);
                        WwiseAudio.ReplaceStream(export, encoded, request.DestinationAfcName, request.UpdateReferencedEvents);
                        LoadExport(export);
                        UpdateAudioStream();
                        _audioEditorLoadedSource = export;
                        return true;
                    }
                    finally
                    {
                        _isApplyingFromAudioEditor = false;
                        if (HostingControl != null) HostingControl.IsBusy = false;
                    }
                }

                if (export.ClassName == "WwiseBank" && ExportInfoListBox.SelectedItem is EmbeddedWEMFile wem)
                {
                    if (!CanEditBank || !WwiseAudio.SupportsReplacement(export.Game)) return false;
                    StopPlaying();
                    if (HostingControl != null)
                    {
                        HostingControl.BusyText = "Encoding and applying edited audio to bank";
                        HostingControl.IsBusy = true;
                    }
                    _isApplyingFromAudioEditor = true;
                    try
                    {
                        byte[] encoded = await AudioImport.EncodeWwiseAsync(export.Game, tempWav, request.TargetSampleRate);
                        var bank = WwiseAudio.ReplaceEmbedded(export, wem.Id, encoded);
                        CurrentLoadedWwisebank = bank;
                        int index = ExportInformationList.IndexOf(wem);
                        if (index >= 0)
                        {
                            var updatedWem = new EmbeddedWEMFile(bank.Bank.EmbeddedFiles.Single(file => file.Id == wem.Id).Data, wem.Name, wem.Id);
                            ExportInformationList[index] = updatedWem;
                            ExportInfoListBox.SelectedIndex = index;
                            _audioEditorLoadedSource = updatedWem;
                        }
                        UpdateAudioStream();
                        return true;
                    }
                    finally
                    {
                        _isApplyingFromAudioEditor = false;
                        if (HostingControl != null) HostingControl.IsBusy = false;
                    }
                }

                if (export.ClassName == "SoundNodeWave" && ExportInfoListBox.SelectedItem is ISACTListBankChunk sample)
                {
                    if (sample.GetChunk("indx") is not IntBankChunk index)
                        throw new InvalidDataException("The selected recording has no resource index.");
                    StopPlaying();
                    if (HostingControl != null)
                    {
                        HostingControl.BusyText = "Applying edited ISACT audio";
                        HostingControl.IsBusy = true;
                    }
                    _isApplyingFromAudioEditor = true;
                    try
                    {
                        ISACTAudio.ReplaceEmbeddedSample(export, index.Value, tempWav, expectedSampleName: sample.TitleInfo.Value);
                        LoadExport(export);
                        UpdateAudioStream();
                        _audioEditorLoadedSource = ExportInfoListBox.SelectedItem;
                        return true;
                    }
                    finally
                    {
                        _isApplyingFromAudioEditor = false;
                        if (HostingControl != null) HostingControl.IsBusy = false;
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), ex.Message, "Apply edited audio failed",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, recursive: true);
                }
                catch
                {
                    // Best-effort temp cleanup
                }
            }
        }

        private async Task<bool> ApplyEditedExternalIsbSampleAsync(string editedWavPath)
        {
            if (CurrentLoadedISACTEntry == null || HostingControl is not SoundplorerWPF soundplorer ||
                !File.Exists(soundplorer.LoadedISBFilePath))
                return false;

            if (CurrentLoadedISACTEntry.GetChunk("indx") is not IntBankChunk sampleIndexChunk)
            {
                MessageBox.Show(Window.GetWindow(this), "The selected ISACT sample has no resource index.",
                    "Cannot replace sample", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }

            string bankPath = soundplorer.LoadedISBFilePath;
            int sampleIndex = sampleIndexChunk.Value;
            string sampleName = CurrentLoadedISACTEntry.TitleInfo.Value;

            string[] packages = [];
            MessageBoxResult updatePackage = MessageBox.Show(Window.GetWindow(this),
                "Replacing audio can shift offsets in every package that uses this ISB.\n\nSelect all matching LE1 packages to refresh now?",
                "Refresh LE1 streaming metadata", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (updatePackage == MessageBoxResult.Cancel)
                return false;
            if (updatePackage == MessageBoxResult.Yes)
            {
                packages = SoundplorerWPF.SelectStreamingPackages(Window.GetWindow(this));
                if (packages.Length == 0)
                    return false;
            }

            try
            {
                HostingControl.IsBusy = true;
                HostingControl.BusyText = "Compiling and replacing ISACT sample";
                FreeAudioResources();
                var result = await ISACTBankBuilder.ReplaceFinalBankSampleFromWave(bankPath, sampleIndex, editedWavPath,
                    bankPath, expectedSampleName: sampleName, packagePaths: packages);
                SoundplorerWPF.ReloadPublishedBanks(bankPath);
                if (packages.Length == 0)
                {
                    MessageBox.Show(Window.GetWindow(this),
                        $"Replaced sample {result.SampleIndex}: {result.SampleName}\n\n" +
                        "No packages were refreshed. For any packages using this ISB, use ISACT > Refresh streaming metadata.",
                        "ISACT sample replaced", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return true;
            }
            finally
            {
                HostingControl.IsBusy = false;
            }
        }

        #endregion

        #region Helpers

        private static string GetHexForUI(byte[] bytes, int startoffset, int length, Endian endian)
        {
            string ret = "";

            if (length == 2)
            {
                ret += EndianReader.ToInt16(bytes, startoffset, endian);
            }
            else if (length == 4)
            {
                ret += EndianReader.ToInt32(bytes, startoffset, endian);
            }

            ret += " (";
            for (int i = 0; i < length; i++)
            {
                ret += bytes[startoffset + i].ToString("X2") + " ";
            }

            ret = ret.Trim();
            ret += ")";
            return ret;
        }

        public static uint ReverseBytes(uint value)
        {
            return ((value & 0x000000FFU) << 24) | ((value & 0x0000FF00U) << 8) | ((value & 0x00FF0000U) >> 8) | ((value & 0xFF000000U) >> 24);
        }

        public static bool IsHexString(string s)
        {
            const string hexChars = "0123456789abcdefABCDEF";
            return s.All(c => hexChars.Contains(c));
        }

        private void ExtractISBEToWav(object sender, RoutedEventArgs e)
        {
            //todo: standard extraction

        }

        public static T FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            while (true)
            {
                //get parent item
                DependencyObject parentObject = VisualTreeHelper.GetParent(child);

                switch (parentObject)
                {
                    //we've reached the end of the tree
                    case null:
                        return null;
                    //check if the parent matches the type we're looking for
                    case T parent:
                        return parent;
                    default:
                        child = parentObject;
                        break;
                }
            }
        }

        #endregion

        #region Waveform graph

        /// <summary>
        /// Generates a waveform from the given stream input (Not a wave stream!)
        /// </summary>
        /// <param name="waveStream">PCM data stream</param>
        private void GenerateWaveform(Stream waveStream)
        {
            if (waveStream == null)
                return;
            if (!GenerateWaveformGraph)
                return;
            long originalPosition = waveStream.Position;
            try
            {
                waveStream.Position = 0;
                // The stream constructor leaves the caller's playback stream open.
                using var audioFileReader = new WaveFileReader(waveStream);
                var settings = new StandardWaveFormRendererSettings
                {
                    Width = 1200,
                    TopHeight = 32,
                    BottomHeight = 32,
                    BackgroundColor = Color.Transparent
                };
                using var image = new WaveFormRenderer().Render(audioFileReader, new AveragePeakProvider(4), settings);
                waveformImage.Source = image.ToBitmapImage(ImageFormat.Png);
            }
            finally
            {
                waveStream.Position = originalPosition;
            }
        }

        #endregion
    }

    public class AudioPlayheadEventArgs : EventArgs
    {
        /// <summary>
        /// The position of the playhead
        /// </summary>
        public double PlayheadTime;

        public AudioPlayheadEventArgs(double position)
        {
            PlayheadTime = position;
        }
    }

    public class ImportExportSoundEnabledConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value != null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return false; //don't need this
        }
    }
}
