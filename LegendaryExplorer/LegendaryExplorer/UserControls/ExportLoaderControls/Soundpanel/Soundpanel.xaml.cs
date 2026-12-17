using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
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
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.Soundplorer;
using LegendaryExplorer.Misc;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.UnrealExtensions.Classes;
using LegendaryExplorerCore.Audio;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser;
using Microsoft.Win32;
using NAudio.Wave;
using NAudio.WaveFormRenderer;
using AudioStreamHelper = LegendaryExplorer.UnrealExtensions.AudioStreamHelper;
using WwiseStream = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseStream;
using WwiserHircItem = ME3Tweaks.Wwiser.Model.Hierarchy.HircItem;
using WwiserHircItemContainer = ME3Tweaks.Wwiser.Model.Hierarchy.HircItemContainer;
using WwiserIHasNode = ME3Tweaks.Wwiser.Model.Hierarchy.IHasNode;
using WwiserSound = ME3Tweaks.Wwiser.Model.Hierarchy.Sound;
using WwiserStreamType = ME3Tweaks.Wwiser.Model.Hierarchy.Enums.StreamType;
using Color = System.Drawing.Color;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    /// <summary>
    /// Interaction logic for Soundpanel.xaml
    /// </summary>
    public partial class Soundpanel : ExportLoaderControl
    {
        internal const string AllHircCategories = "All HIRC categories";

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

        public ObservableCollectionExtended<object> ExportInformationList { get; } = new();
        public ObservableCollectionExtended<NavigationTarget> NavigationTargets { get; } = new();
        public ObservableCollectionExtended<HIRCNotableItem> HIRCNotableItems { get; } = new();
        public ObservableCollectionExtended<string> HIRCCategoryOptions { get; } = new();
        public string afcPath = "";
        readonly DispatcherTimer seekbarUpdateTimer = new();
        private bool SeekUpdatingDueToTimer;
        private bool SeekDragging;
        Stream audioStream;
        private ExportEntry HircWwiseStreamPlaybackSource;
        private ReadOptimizedByteProvider hircHexProvider;

        /// <summary>
        /// Notified when the seekbar position has changed.
        /// </summary>
        public event EventHandler<AudioPlayheadEventArgs> SeekbarPositionChanged;

        /// <summary>
        /// Notified when playback state changes (playing, paused, stopped).
        /// True = playing, False = paused or stopped.
        /// </summary>
        public event EventHandler<bool> PlaybackStateChanged;

        /// <summary>
        /// Requests that the hosting tool select an export related to the currently displayed audio.
        /// </summary>
        public event Action<ExportEntry> NavigationRequested;

        public ISACTListBankChunk CurrentLoadedISACTEntry { get; private set; }
        public AFCFileEntry CurrentLoadedAFCFileEntry { get; private set; }
        public WwiseBankParsed CurrentLoadedWwisebank { get; private set; }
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

        private sealed class BulkSoundReplaceResult
        {
            public int UpdatedPackageCount { get; set; }
            public int UpdatedExportCount { get; set; }
            public List<string> FailedPackages { get; } = new();
        }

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

        public ObservableCollectionExtended<HIRCDisplayObject> HIRCObjects { get; } = new();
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
            if (d is Soundpanel)
            {
                //do nothing?
            }
        }

        public int HexBoxMinWidth
        {
            get => (int)GetValue(HexBoxMinWidthProperty);
            set => SetValue(HexBoxMinWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMinWidthProperty = DependencyProperty.Register(nameof(HexBoxMinWidth), typeof( int ), typeof( Soundpanel ), new PropertyMetadata(default(int)));

        public int HexBoxMaxWidth
        {
            get => (int)GetValue(HexBoxMaxWidthProperty);
            set => SetValue(HexBoxMaxWidthProperty, value);
        }
        public static readonly DependencyProperty HexBoxMaxWidthProperty = DependencyProperty.Register(nameof(HexBoxMaxWidth), typeof( int ), typeof( Soundpanel ), new PropertyMetadata(default(int)));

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
            if (d is Soundpanel sp)
            {
            }
        }

        private static void MiniPlayerModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is Soundpanel sp)
            {
                if ((bool)e.NewValue)
                {
                    // MiniPlayerMode enabled
                    sp.ExportInfoListBox.Visibility = Visibility.Collapsed;
                    foreach (var item in sp.SoundPanel_TabsControl.Items)
                        (item as TabItem).Visibility = Visibility.Collapsed;
                }
                else
                {
                    // MiniPlayerMode disabled
                    sp.ExportInfoListBox.Visibility = Visibility.Visible;
                    foreach (var item in sp.SoundPanel_TabsControl.Items)
                        (item as TabItem).Visibility = Visibility.Visible;
                }
            }
        }

        #endregion

        #region Constructor and On_Loaded

        public Soundpanel() : base("Soundpanel")
        {
            HIRCCategoryOptions.Add(AllHircCategories);
            _selectedHircCategory = AllHircCategories;
            HIRCObjectsView = CollectionViewSource.GetDefaultView(HIRCObjects);
            HIRCObjectsView.Filter = item => item is HIRCDisplayObject hirc
                                                   && MatchesHircFilter(hirc, HIRCFilterText,
                                                       SelectedHIRCCategory);
            PlayPauseIcon = EFontAwesomeIcon.Solid_Play;
            LoadCommands();
            CurrentVolume = 0.65f;
            _playbackState = PlaybackState.Stopped;
            seekbarUpdateTimer.Interval = new TimeSpan(0, 0, 0, 0, 250);
            seekbarUpdateTimer.Tick += UpdateSeekBarPos;
            InitializeComponent();
        }

        public override void PopOut()
        {
            if (CurrentLoadedExport != null)
            {
                var elhw = new ExportLoaderHostedWindow(new Soundpanel(), CurrentLoadedExport)
                {
                    Title = $"Sound Player - {CurrentLoadedExport.UIndex} {CurrentLoadedExport.InstancedFullPath} - {CurrentLoadedExport.FileRef.FilePath}",
                    Height = 400,
                    Width = 400
                };
                elhw.Show();
            }
        }

        public override void PoppedOut(ExportLoaderHostedWindow elhw)
        {
            //todo: improve ui layout on popout
        }

        private bool ControlLoaded;

        private void Soundpanel_Loaded(object sender, RoutedEventArgs e)
        {
            if (!ControlLoaded)
            {
                hircHexProvider = new ReadOptimizedByteProvider();

                SoundpanelHIRC_Hexbox.ByteProvider = hircHexProvider;
                SoundpanelHIRC_Hexbox.ByteProvider.Changed += SoundpanelHIRC_Hexbox_BytesChanged;

                this.bind(HexBoxMinWidthProperty, SoundpanelHIRC_Hexbox, nameof(SoundpanelHIRC_Hexbox.MinimumContentWidth));
                this.bind(HexBoxMaxWidthProperty, SoundpanelHIRC_Hexbox, nameof(SoundpanelHIRC_Hexbox.MaximumContentWidth));

                SoundpanelHIRC_Hexbox.InsertActiveChanged += SoundpanelHIRC_Hexbox_InsertActiveChanged;

                ControlLoaded = true;
            }
        }

        private void SoundpanelHIRC_Hexbox_InsertActiveChanged(object sender, EventArgs e)
        {
            ToggleInsertMode_Button.IsChecked = SoundpanelHIRC_Hexbox.InsertActive;
        }

        private void ToggleInsertMode_Click(object sender, RoutedEventArgs e)
        {
            SoundpanelHIRC_Hexbox.InsertActive = ToggleInsertMode_Button.IsChecked == true;
        }

        #endregion

        #region Binding Vars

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
                OnPropertyChanged(nameof(CurrentTrackPosition));
                SeekUpdatingDueToTimer = false;
            }
        }

        private bool _hircHexChanged;
        public bool HIRCHexChanged
        {
            get => _hircHexChanged;
            private set => SetProperty(ref _hircHexChanged, value);
        }

        private string _searchStatusText;
        public string SearchStatusText
        {
            get => _searchStatusText;
            private set => SetProperty(ref _searchStatusText, value);
        }

        private string _hircFilterText;
        public string HIRCFilterText
        {
            get => _hircFilterText;
            set
            {
                if (SetProperty(ref _hircFilterText, value))
                {
                    HIRCObjectsView.Refresh();
                }
            }
        }

        private string _selectedHircCategory;
        public string SelectedHIRCCategory
        {
            get => _selectedHircCategory;
            set
            {
                if (SetProperty(ref _selectedHircCategory, value ?? AllHircCategories))
                {
                    HIRCObjectsView.Refresh();
                }
            }
        }

        #endregion

        #region Commands

        public ICommand ReplaceAudioCommand { get; set; }
        public ICommand ExportAudioCommand { get; set; }
        public ICommand StartPlaybackCommand { get; set; }
        public ICommand StopPlaybackCommand { get; set; }
        public ICommand NavigateToExportCommand { get; private set; }

        public ICommand TrackControlMouseDownCommand { get; set; }
        public ICommand TrackControlMouseUpCommand { get; set; }
        public ICommand VolumeControlValueChangedCommand { get; set; }
        public ICommand CommitCommand { get; set; }
        public ICommand SearchHIRCHexCommand { get; private set; }
        public ICommand SaveHIRCHexCommand { get; private set; }
        public RelayCommand PlayHIRCCommand { get; set; }

        private void LoadCommands()
        {
            // Player commands
            ReplaceAudioCommand = new RelayCommand(ReplaceAudio, CanReplaceAudio);
            ExportAudioCommand = new RelayCommand(ExportAudio, CanExportAudio);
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
            SaveHIRCHexCommand = new GenericCommand(SaveHIRCHex, CanSaveHIRCHex);

            // HIRC commands
            PlayHIRCCommand = new RelayCommand(PlayHIRC, CanPlayHIRC);
        }

        private bool CanCommitBankToFile() => CanEditBank && HasPendingHIRCChanges;

        private void CommitBankToFile()
        {
            CurrentLoadedWwisebank = WwiseAudio.ReplaceHierarchy(CurrentLoadedExport, HIRCObjects.Select(x => CreateHircObjectFromHex(x.Data)));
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
                HircWwiseStreamPlaybackSource = null;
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
                    SoundPanel_TabsControl.SelectedItem = SoundPanel_PlayerTab;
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
                                _ = fs.ReadAtLeast(headerbytes, headerbytes.Length, throwOnEndOfStream: false);
                                bytesread = true;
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
                    var wb = CurrentLoadedWwisebank = exportEntry.GetBinaryData<WwiseBankParsed>();
                    ExportInformationList.Add($"#{exportEntry.UIndex} {exportEntry.ClassName} : {exportEntry.ObjectName.Instanced} (Bank ID 0x{wb.ID:X8})");

                    CanEditBank = !wb.IsLegacyLE2(exportEntry.Game);
                    if (!CanEditBank)
                    {
                        ExportInformationList.Add("Legacy LE2 soundbank (version 38) is read-only.");
                        SoundPanel_TabsControl.SelectedItem = SoundPanel_PlayerTab;
                        HIRCObjects.Clear();
                        RefreshHircCategoryOptions();
                    }
                    else if (!refreshingBank || !HasPendingHIRCChanges)
                    {
                        var hircDisplayObjects = wb.HIRCObjects.Values
                            .Select((ho, i) => new HIRCDisplayObject(i, ho, exportEntry.Game))
                            .ToList();
                        if (exportEntry.Game.IsLEGame())
                        {
                            try
                            {
                                using var input = new MemoryStream(wb.BnkFile, false);
                                var wwiserBank = WwiseBankParser.Deserialize(input);
                                ApplyWwiserHircContainerMetadata(hircDisplayObjects,
                                    wwiserBank.HIRC?.Items ?? [], wb.ID, exportEntry.Game);
                            }
                            catch (Exception exception)
                            {
                                Debug.WriteLine($"Soundpanel: Could not parse LE Wwise sound metadata: {exception.Message}");
                            }
                        }

                        HIRCObjects.Clear();
                        HIRCObjects.AddRange(hircDisplayObjects);
                        RefreshHircCategoryOptions();
                    }

                    if (wb.EmbeddedFiles.Count > 0)
                    {
                        int i = 0;
                        foreach ((uint id, byte[] bytes) in wb.EmbeddedFiles)
                        {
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

                    SoundpanelHIRC_Hexbox.Select(0, 1);
                    SoundpanelHIRC_Hexbox.ScrollByteIntoView();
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
        }

        public override void UnloadExport()
        {
            //throw new NotImplementedException();
            //waveOut.Stop();
            //CurrentVorbisStream.Dispose();
            //_audioPlayer.Dispose();
            //infoTextBox.Text = "Select an export";
            waveformImage.Source = null;
            ClearNavigationTargets();
            HircWwiseStreamPlaybackSource = null;
            CachedStreamSource = null;
            CanEditBank = false;
            CurrentLoadedExport = null;
        }

        private void ClearNavigationTargets()
        {
            NavigationTargets.ClearEx();
            WwiseNavigationItemsControl.Visibility = Visibility.Collapsed;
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
                    return $"Go to female WwiseEvent (Exp {wwiseEvent.UIndex})";
                }

                if (nameParts[i + 1].Equals("m", StringComparison.OrdinalIgnoreCase))
                {
                    return $"Go to male WwiseEvent (Exp {wwiseEvent.UIndex})";
                }
            }

            return $"Go to WwiseEvent (Exp {wwiseEvent.UIndex})";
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

        public override bool CanParse(ExportEntry exportEntry) => CanParseStatic(exportEntry);

        #endregion

        #region AFC Entry Loading

        internal void LoadAFCEntry(AFCFileEntry aEntry)
        {
            ExportInformationList.ClearEx();
            ClearNavigationTargets();
            HircWwiseStreamPlaybackSource = null;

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
                    using (FileStream fs = new FileStream(aEntry.AFCPath, FileMode.Open))
                    {
                        fs.Seek(aEntry.Offset, SeekOrigin.Begin);
                        _ = fs.ReadAtLeast(headerbytes, headerbytes.Length, throwOnEndOfStream: false);
                        bytesread = true;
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
                }
            }
            catch
            {
            }
        }

        internal void UnloadAFCEntry()
        {
            CurrentLoadedAFCFileEntry = null;
        }

        #endregion

        #region ISACT Entry Loading

        internal void LoadISACTEntry(ISACTListBankChunk entry)
        {
            try
            {
                ExportInformationList.Clear();
                HircWwiseStreamPlaybackSource = null;

                CurrentLoadedISACTEntry = entry;
            }
            catch
            {
            }
        }

        internal void UnloadISACTEntry()
        {
            CurrentLoadedISACTEntry = null;
        }

        #endregion

        #region Audio Playback

        /// <summary>
        /// Gets a PCM (WAV) stream for the selected ISACT sample, AFC entry, WwiseStream or embedded WEM.
        /// </summary>
        public Stream GetPCMStream()
        {
            if (CurrentLoadedISACTEntry != null)
                return AudioStreamHelper.GetWaveStreamFromISBEntry(CurrentLoadedISACTEntry);
            if (CurrentLoadedExport?.ClassName == "SoundNodeWave" && ExportInfoListBox.SelectedItem is ISACTListBankChunk entry)
                return AudioStreamHelper.GetWaveStreamFromISBEntry(entry);
            if (CurrentLoadedAFCFileEntry != null)
                return WwiseAudio.DecodeWave(CurrentLoadedAFCFileEntry.Entry.ReadRaw());

            // A HIRC row can point playback at a WwiseStream other than the loaded export.
            ExportEntry localCurrentExport = HircWwiseStreamPlaybackSource ?? CurrentLoadedExport;
            if (localCurrentExport?.ClassName == "WwiseStream")
            {
                var stream = localCurrentExport.GetBinaryData<WwiseStream>();
                if (!stream.IsPCCStored && stream.GetPathToAFC() == "")
                    return null;
                return WwiseAudio.DecodeWave(stream.ReadRaw());
            }
            if (ExportInfoListBox.SelectedItem is EmbeddedWEMFile wem)
                return WwiseAudio.DecodeWave(wem.WemData);
            return null;
        }

        private void PlayHIRC(object obj)
        {
            if (obj is HIRCDisplayObject hirc && SelectHircPlaybackSource(hirc))
            {
                StopPlayback(null);
                if (CanStartPlayback())
                {
                    StartPlayback();
                }
            }
        }

        private bool CanPlayHIRC(object obj)
        {
            return obj is HIRCDisplayObject hirc
                   && CurrentLoadedWwisebank != null
                   && ResolvePlayableHircSound(hirc, HIRCObjects) is { } playableSound
                   && ResolveHircAudioSource(playableSound) is not null;
        }

        private object ResolveHircAudioSource(HIRCDisplayObject playableSound)
        {
            if (playableSound is null || playableSound.AudioID == 0)
            {
                return null;
            }

            uint audioId = playableSound.AudioID;
            return ExportInformationList.OfType<EmbeddedWEMFile>().FirstOrDefault(wem => wem.Id == audioId)
                   ?? (object)FindWwiseStreamById(CurrentLoadedExport?.FileRef, audioId);
        }

        private bool SelectHircPlaybackSource(HIRCDisplayObject selectedHirc)
        {
            HIRCDisplayObject playableSound = ResolvePlayableHircSound(selectedHirc, HIRCObjects);
            object audioSource = ResolveHircAudioSource(playableSound);
            HircWwiseStreamPlaybackSource = audioSource as ExportEntry;
            ExportInfoListBox.SelectedItem = audioSource as EmbeddedWEMFile;
            CommandManager.InvalidateRequerySuggested();
            return audioSource is not null;
        }

        internal static ExportEntry FindWwiseStreamById(IMEPackage package, uint audioId)
        {
            return audioId == 0
                ? null
                : package?.Exports.FirstOrDefault(export => export.ClassName == "WwiseStream"
                    && unchecked((uint)(export.GetProperty<IntProperty>("Id")?.Value ?? 0)) == audioId);
        }

        internal static HIRCDisplayObject ResolvePlayableHircSound(HIRCDisplayObject selectedHirc,
            IEnumerable<HIRCDisplayObject> hircObjects)
        {
            if (selectedHirc?.ObjType == (byte)HIRCType.SoundSXFSoundVoice)
            {
                return selectedHirc;
            }

            if (selectedHirc?.ObjType != (byte)HIRCType.Event || selectedHirc.EventIDs is null)
            {
                return null;
            }

            var objectsById = hircObjects
                .GroupBy(hirc => hirc.ID)
                .ToDictionary(group => group.Key, group => group.First());
            foreach (uint eventActionId in selectedHirc.EventIDs)
            {
                if (!objectsById.TryGetValue(eventActionId, out HIRCDisplayObject eventAction)
                    || eventAction.ObjType != (byte)HIRCType.EventAction
                    || eventAction.EventActionType is not WwiseBankParsed.EventActionType.Play
                        /* upstream folded Play_LE into Play (same value) */
                    || !objectsById.TryGetValue(eventAction.ReferencedObjectID, out HIRCDisplayObject referencedObject)
                    || referencedObject.ObjType != (byte)HIRCType.SoundSXFSoundVoice)
                {
                    continue;
                }

                return referencedObject;
            }

            return null;
        }

        internal static void ApplyWwiserHircMetadata(IEnumerable<HIRCDisplayObject> hircObjects,
            IEnumerable<WwiserHircItem> wwiserItems, uint bankId, MEGame? game = null)
        {
            var displayObjects = hircObjects.ToList();
            var displayObjectsById = displayObjects
                .GroupBy(hirc => hirc.ID)
                .ToDictionary(group => group.Key, group => group.First());
            var items = wwiserItems.ToList();
            foreach (WwiserHircItem item in items)
            {
                if (!displayObjectsById.TryGetValue(item.Id, out HIRCDisplayObject displayObject))
                {
                    continue;
                }

                WwiseHircSemanticInfo info = WwiseHircSemanticFormatter.GetInfo(item, game);
                displayObject.SemanticTypeName = info.TypeName;
                displayObject.SemanticDescription = info.Description;
                if (item is WwiserIHasNode parameterNode)
                {
                    displayObject.DirectParentID = parameterNode.NodeBaseParameters.DirectParentId;
                }
            }

            ApplyWwiserSoundMetadata(displayObjects, items.OfType<WwiserSound>(), bankId);
        }

        internal static void ApplyWwiserHircContainerMetadata(IEnumerable<HIRCDisplayObject> hircObjects,
            IEnumerable<WwiserHircItemContainer> wwiserContainers, uint bankId, MEGame? game = null)
        {
            var displayObjects = hircObjects.ToList();
            var containers = wwiserContainers.ToList();
            ApplyWwiserHircMetadata(displayObjects, containers.Select(container => container.Item), bankId, game);

            var displayObjectsById = displayObjects
                .GroupBy(hirc => hirc.ID)
                .ToDictionary(group => group.Key, group => group.First());
            IReadOnlyDictionary<uint, WwiseHircSemanticInfo> semanticInfoById =
                WwiseHircSemanticFormatter.BuildInfoById(containers, game);
            foreach ((uint id, WwiseHircSemanticInfo info) in semanticInfoById)
            {
                if (!displayObjectsById.TryGetValue(id, out HIRCDisplayObject displayObject))
                {
                    continue;
                }

                displayObject.SemanticTypeName = info.TypeName;
                displayObject.SemanticDescription = info.Description;
                displayObject.DirectParentID = info.ParentId ?? 0;
            }
        }

        internal static void ApplyWwiserSoundMetadata(IEnumerable<HIRCDisplayObject> hircObjects,
            IEnumerable<WwiserSound> wwiserSounds, uint bankId)
        {
            var soundsById = wwiserSounds
                .GroupBy(sound => sound.Id)
                .ToDictionary(group => group.Key, group => group.First());
            foreach (HIRCDisplayObject hircObject in hircObjects.Where(hirc =>
                         hirc.ObjType == (byte)HIRCType.SoundSXFSoundVoice))
            {
                if (!soundsById.TryGetValue(hircObject.ID, out WwiserSound sound))
                {
                    continue;
                }

                hircObject.AudioID = sound.BankSourceData.MediaInformation.SourceId;
                hircObject.State = (uint)(sound.BankSourceData.StreamType.Value switch
                {
                    WwiserStreamType.StreamTypeInner.DataBnk => WwiseBankParsed.SoundState.Embed,
                    WwiserStreamType.StreamTypeInner.PrefetchStreaming => WwiseBankParsed.SoundState.StreamPrefetched,
                    _ => WwiseBankParsed.SoundState.Streamed
                });
                hircObject.SourceID = sound.BankSourceData.StreamType.Value == WwiserStreamType.StreamTypeInner.DataBnk
                    ? bankId
                    : 0;
            }
        }

        private void StartPlayback()
        {
            StartOrPausePlaying();
        }

        public bool StartOrPausePlaying(double startPos = 0)
        {
            bool playToggle = true;
            if (_playbackState == PlaybackState.Stopped || _audioPlayer is null)
            {
                playToggle = InitAudio();
            }

            if (playToggle && _audioPlayer is not null)
            {
                if (_playbackState is not PlaybackState.Playing)
                {
                    _audioPlayer.SetPosition(startPos);
                }
                _audioPlayer.TogglePlayPause(CurrentVolume);
            }

            return playToggle && _playbackState == PlaybackState.Playing;
        }

        public bool InitAudio()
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

                    if (HircWwiseStreamPlaybackSource != null)
                    {
                        if (CachedStreamSource != HircWwiseStreamPlaybackSource)
                        {
                            UpdateAudioStream();
                        }
                    }
                    else if (CurrentLoadedExport != null)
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
                    _audioPlayer = new SoundpanelAudioPlayer(audioStream, CurrentVolume)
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

            if (HircWwiseStreamPlaybackSource != null)
            {
                CachedStreamSource = HircWwiseStreamPlaybackSource;
            }
            else if (CurrentLoadedExport != null)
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
            if (HircWwiseStreamPlaybackSource != null) return true;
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
            SoundpanelAudioPlayer audioPlayer = _audioPlayer;
            _audioPlayer = null;
            if (audioPlayer != null)
            {
                // A WaveOut stop completes asynchronously. Detach this panel before stopping so a
                // late callback from the old player cannot reset or toggle a newly loaded voice.
                audioPlayer.PlaybackPaused -= _audioPlayer_PlaybackPaused;
                audioPlayer.PlaybackResumed -= _audioPlayer_PlaybackResumed;
                audioPlayer.PlaybackStopped -= _audioPlayer_PlaybackStopped;
                audioPlayer.PlaybackStopType = SoundpanelAudioPlayer.PlaybackStopTypes.PlaybackStoppedByUser;
                audioPlayer.Stop();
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
            _audioPlayer?.Dispose();
        }

        #endregion

        #region Audio Exporting

        internal static void ExportISACTWave(ISACTListBankChunk entry)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Wave PCM File|*.wav",
                FileName = Path.GetFileNameWithoutExtension(entry.TitleInfo.Value) + ".wav"
            };
            if (DirectoryMemory.ShowDialog(dialog) != true)
                return;
            try
            {
                AudioStreamHelper.ExportISACTWave(entry, dialog.FileName);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "ISACT export failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ExportAudio(object p)
        {
            if (CurrentLoadedISACTEntry != null)
            {
                ExportISACTWave(CurrentLoadedISACTEntry);
                return;
            }
            if (ExportInfoListBox.SelectedItem is ISACTListBankChunk entry)
            {
                ExportISACTWave(entry);
                return;
            }

            var afc = CurrentLoadedAFCFileEntry;
            var wem = ExportInfoListBox.SelectedItem as EmbeddedWEMFile;
            var export = CurrentLoadedExport;
            var dialog = new SaveFileDialog
            {
                Filter = "Wave PCM File|*.wav",
                FileName = afc != null ? $"{Path.GetFileNameWithoutExtension(afc.AFCPath)}_{afc.Offset}.wav"
                    : wem != null ? $"{export.ObjectName.Instanced}_0x{wem.Id:X8}.wav" : $"{export.ObjectName.Instanced}.wav"
            };
            if (DirectoryMemory.ShowDialog(dialog) != true) return;
            try
            {
                var media = afc?.Entry.ReadRaw() ?? wem?.WemData ?? export.GetBinaryData<WwiseStream>().ReadRaw();
                WwiseAudio.ExportWave(media, dialog.FileName);
                MessageBox.Show("Done.");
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
                ReplaceEmbeddedSoundNodeWave();
            }
        }

        /// <summary>
        /// Converts a non-WAV input (such as MP3) to a temporary 16-bit PCM WAV for the ISACT encoders.
        /// The caller deletes the returned file.
        /// </summary>
        private static string CreateTemporaryPcmWave(string sourceFile)
        {
            string temporaryWave = Path.Combine(Path.GetTempPath(), $"LEX_ISACTReplaceInput_{Guid.NewGuid():N}.wav");
            try
            {
                AudioInputConverter.ConvertToPcmWave(sourceFile, temporaryWave);
                return temporaryWave;
            }
            catch
            {
                try
                {
                    if (File.Exists(temporaryWave)) File.Delete(temporaryWave);
                }
                catch
                {
                    // Best-effort cleanup of a partial temp file; preserve the original error.
                }
                throw;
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
                Filter = AudioInputConverter.OpenFileDialogFilter,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(audioDialog, Window.GetWindow(this)) != true)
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

            string temporaryWave = null;
            try
            {
                // Release the loaded ISB before replacing it on disk.
                FreeAudioResources();
                HostingControl.IsBusy = true;
                HostingControl.BusyText = "Compiling and replacing ISACT sample";
                string inputWave;
                if (Path.GetExtension(audioDialog.FileName).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    inputWave = audioDialog.FileName;
                }
                else
                {
                    temporaryWave = await Task.Run(() => CreateTemporaryPcmWave(audioDialog.FileName));
                    inputWave = temporaryWave;
                }
                var result = await ISACTBankBuilder.ReplaceFinalBankSampleFromWave(bankPath, sampleIndex, inputWave,
                    bankPath, expectedSampleName: sampleName, packagePaths: packages);
                SoundplorerWPF.ReloadPublishedBanks(bankPath);
                MessageBox.Show($"Replaced sample {result.SampleIndex}: {result.SampleName}\n\n" +
                    $"Refreshed {packages.Length} package(s). For any other packages using this ISB, use ISACT > Refresh streaming metadata.",
                    "ISACT sample replaced", MessageBoxButton.OK,
                    packages.Length == 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "ISACT replacement failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                HostingControl.IsBusy = false;
                if (temporaryWave != null && File.Exists(temporaryWave)) File.Delete(temporaryWave);
            }
        }

        private void ReplaceEmbeddedSoundNodeWave()
        {
            var replacementTarget = ExportInfoListBox.SelectedItem as ISACTListBankChunk;
            if (replacementTarget == null)
                return;

            OpenFileDialog d = new OpenFileDialog
            {
                Title = "Select new WAV or MP3 file",
                Filter = AudioInputConverter.OpenFileDialogFilter,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            bool? res = DirectoryMemory.ShowDialog(d);
            if (!res.HasValue || !res.Value)
            {
                return;
            }

            string temporaryWave = null;
            try
            {
                if (replacementTarget.GetChunk("indx") is not IntBankChunk index)
                    throw new InvalidDataException("The selected recording has no resource index.");
                FreeAudioResources();
                string inputWave;
                if (Path.GetExtension(d.FileName).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    inputWave = d.FileName;
                }
                else
                {
                    temporaryWave = CreateTemporaryPcmWave(d.FileName);
                    inputWave = temporaryWave;
                }
                var export = CurrentLoadedExport;
                ISACTAudio.ReplaceEmbeddedSample(export, index.Value, inputWave,
                    expectedSampleName: replacementTarget.TitleInfo.Value);
                if (CurrentLoadedExport == export)
                {
                    LoadExport(export);
                    var updated = ExportInformationList.OfType<ISACTListBankChunk>()
                        .FirstOrDefault(sample => sample.GetChunk("indx") is IntBankChunk sampleIndex && sampleIndex.Value == index.Value);
                    if (updated != null)
                        ExportInfoListBox.SelectedItem = updated;
                    UpdateAudioStream();
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "ISACT replacement failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (temporaryWave != null && File.Exists(temporaryWave)) File.Delete(temporaryWave);
            }
        }

        /// <summary>
        /// Encodes a WAV or MP3 file and replaces a WwiseStream, or the embedded WEM selected in a WwiseBank.
        /// A pre-encoded .ogg/.wem can also be chosen for an embedded WEM. Streams can optionally replace every
        /// export with the same name in a folder of packages.
        /// </summary>
        public async Task ReplaceAudioFromWave(string sourceFile = null, ExportEntry forcedExport = null, WwiseConversionSettingsPackage conversionSettings = null)
        {
            var export = forcedExport ?? CurrentLoadedExport;
            if (export == null || export.IsDefaultObject || !WwiseAudio.SupportsReplacement(export.Game)) return;
            if (export.ClassName == "WwiseBank" && !CanEditBank) return;
            var wem = export.ClassName == "WwiseBank" ? ExportInfoListBox.SelectedItem as EmbeddedWEMFile : null;
            if (wem == null && export.ClassName != "WwiseStream") return;

            if (sourceFile == null)
            {
                string filter = AudioInputConverter.OpenFileDialogFilter;
                if (wem != null) filter += export.Game == MEGame.ME3 ? "|Wwise Encoded Ogg|*.ogg" : "|Wwise WEM|*.wem";
                var dialog = new OpenFileDialog { Filter = filter, CustomPlaces = AppDirectories.GameCustomPlaces };
                if (DirectoryMemory.ShowDialog(dialog) != true) return;
                sourceFile = dialog.FileName;
            }

            bool preEncoded = wem != null && !AudioInputConverter.IsSupportedAudioFile(sourceFile);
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

                MEGame game = export.Game;
                int sampleRate = conversionSettings?.TargetSamplerate ?? 0;
                byte[] encoded = preEncoded
                    ? AudioStreamHelper.ReadAudioForImport(sourceFile, game)
                    : await Task.Run(() => WwiseAudioEncoder.Encode(game, sourceFile, sampleRate));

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
                            ExportInformationList[index] = new EmbeddedWEMFile(bank.EmbeddedFiles[wem.Id], wem.Name, wem.Id);
                            if (selected) ExportInfoListBox.SelectedIndex = index;
                        }
                    }
                }
                if (CurrentLoadedExport == export) UpdateAudioStream();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Audio replacement failed:\n{ex.Message}", "Wwise replacement failed",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally
            {
                if (HostingControl != null) HostingControl.IsBusy = false;
            }

            if (bulkReplaceResult != null)
            {
                string summary = $"Replaced audio in {bulkReplaceResult.UpdatedExportCount} export(s) across {bulkReplaceResult.UpdatedPackageCount} package(s).";
                if (bulkReplaceResult.FailedPackages.Count > 0)
                {
                    summary += "\n\nFailed packages:\n" + string.Join("\n", bulkReplaceResult.FailedPackages);
                }

                MessageBox.Show(summary, "Bulk replace complete", MessageBoxButton.OK,
                    bulkReplaceResult.FailedPackages.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
        }

        /// <summary>
        /// Replaces a WwiseStream with an already Wwise-encoded file (.ogg for ME3, .wem for LE2/LE3).
        /// </summary>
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
            object currentSelectedItem = ExportInfoListBox.SelectedItem;
            if (currentSelectedItem is EmbeddedWEMFile)
            {
                HircWwiseStreamPlaybackSource = null;
            }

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

        /// <summary>
        /// Requests that the hosting tool open settings for a Wwise Event selected in the HIRC list.
        /// The context action is hidden when the host does not subscribe.
        /// </summary>
        public event Action<uint> HIRCEventSettingsRequested;

        /// <summary>
        /// Requests that the hosting tool open the package export matching a Wwise Event in the HIRC list.
        /// The context action is hidden when the host does not subscribe.
        /// </summary>
        public event Action<uint> HIRCEventOpenInPackageEditorRequested;

        public void SetHircEventPreviews(IReadOnlyDictionary<uint, string> eventPreviews)
        {
            IReadOnlyDictionary<uint, string> connectedPreviews = BuildConnectedHircEventPreviews(
                HIRCObjects, eventPreviews);
            foreach (HIRCDisplayObject hirc in HIRCObjects)
            {
                hirc.EventPreview = connectedPreviews.TryGetValue(hirc.ID, out string preview)
                    ? preview
                    : null;
            }

            HIRCObjectsView.Refresh();
        }

        internal static IReadOnlyDictionary<uint, string> BuildConnectedHircEventPreviews(
            IEnumerable<HIRCDisplayObject> hircObjects, IReadOnlyDictionary<uint, string> eventPreviews)
        {
            var objects = hircObjects?.ToList() ?? [];
            if (eventPreviews == null || eventPreviews.Count == 0 || objects.Count == 0)
            {
                return new Dictionary<uint, string>();
            }

            var objectsById = objects
                .GroupBy(hirc => hirc.ID)
                .ToDictionary(group => group.Key, group => group.First());
            var childIdsByParent = objects
                .Where(hirc => hirc.DirectParentID != 0)
                .ToLookup(hirc => hirc.DirectParentID, hirc => hirc.ID);
            var previewsByHirc = new Dictionary<uint, List<string>>();

            void AddPreview(uint hircId, string preview)
            {
                if (!previewsByHirc.TryGetValue(hircId, out List<string> previews))
                {
                    previews = [];
                    previewsByHirc.Add(hircId, previews);
                }

                if (!previews.Contains(preview, StringComparer.Ordinal))
                {
                    previews.Add(preview);
                }
            }

            foreach (HIRCDisplayObject eventHirc in objects.Where(hirc =>
                         hirc.ObjType == (byte)HIRCType.Event && hirc.EventIDs != null))
            {
                if (!eventPreviews.TryGetValue(eventHirc.ID, out string preview) ||
                    string.IsNullOrWhiteSpace(preview))
                {
                    continue;
                }

                AddPreview(eventHirc.ID, preview);
                var visitedHierarchyIds = new HashSet<uint>();
                foreach (uint eventActionId in eventHirc.EventIDs)
                {
                    AddPreview(eventActionId, preview);
                    if (!objectsById.TryGetValue(eventActionId, out HIRCDisplayObject eventAction) ||
                        eventAction.ObjType != (byte)HIRCType.EventAction ||
                        eventAction.ReferencedObjectID == 0)
                    {
                        continue;
                    }

                    var visitedParentIds = new HashSet<uint>();
                    uint parentId = eventAction.ReferencedObjectID;
                    while (objectsById.TryGetValue(parentId, out HIRCDisplayObject hierarchyObject)
                           && hierarchyObject.DirectParentID != 0
                           && visitedParentIds.Add(hierarchyObject.DirectParentID))
                    {
                        parentId = hierarchyObject.DirectParentID;
                        AddPreview(parentId, preview);
                    }

                    var pendingHierarchyIds = new Queue<uint>();
                    pendingHierarchyIds.Enqueue(eventAction.ReferencedObjectID);
                    while (pendingHierarchyIds.TryDequeue(out uint hircId))
                    {
                        if (!visitedHierarchyIds.Add(hircId) || !objectsById.ContainsKey(hircId))
                        {
                            continue;
                        }

                        AddPreview(hircId, preview);
                        foreach (uint childId in childIdsByParent[hircId])
                        {
                            pendingHierarchyIds.Enqueue(childId);
                        }
                    }
                }
            }

            return previewsByHirc.ToDictionary(pair => pair.Key,
                pair => string.Join(Environment.NewLine, pair.Value));
        }

        public void SelectHircObject(uint id)
        {
            HIRCDisplayObject hirc = HIRCObjects.FirstOrDefault(item => item.ID == id);
            if (hirc == null)
            {
                return;
            }

            if (!HIRCObjectsView.Contains(hirc))
            {
                HIRCFilterText = string.Empty;
                SelectedHIRCCategory = AllHircCategories;
            }

            HIRC_ListBox.SelectedItem = hirc;
        }

        internal static bool MatchesHircFilter(HIRCDisplayObject hirc, string filterText)
            => MatchesHircFilter(hirc, filterText, AllHircCategories);

        internal static bool MatchesHircFilter(HIRCDisplayObject hirc, string filterText,
            string selectedCategory)
        {
            if (hirc == null)
            {
                return false;
            }

            string categoryName = GetHircCategoryName(hirc);
            if (!string.IsNullOrWhiteSpace(selectedCategory) &&
                !string.Equals(selectedCategory, AllHircCategories, StringComparison.Ordinal) &&
                !string.Equals(selectedCategory, categoryName, StringComparison.Ordinal))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(filterText))
            {
                return true;
            }

            string playbackState = hirc.State switch
            {
                0 => "Embedded",
                1 => "Streamed",
                2 => "Streamed with prefetch",
                _ => string.Empty
            };
            string searchableText = string.Join(Environment.NewLine,
                hirc.Index.ToString(CultureInfo.InvariantCulture),
                hirc.ID.ToString(CultureInfo.InvariantCulture),
                $"HIRC 0x{hirc.ID:X8}",
                categoryName,
                hirc.SemanticDescription ?? string.Empty,
                hirc.EventActionType.ToString(),
                playbackState,
                hirc.AudioID.ToString(CultureInfo.InvariantCulture),
                $"0x{hirc.AudioID:X8}",
                hirc.SourceID.ToString(CultureInfo.InvariantCulture),
                $"0x{hirc.SourceID:X8}",
                hirc.EventPreview ?? string.Empty);

            return filterText.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .All(term => searchableText.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        private void RefreshHircCategoryOptions()
        {
            string selectedCategory = SelectedHIRCCategory;
            var categories = HIRCObjects
                .Select(GetHircCategoryName)
                .Where(category => !string.IsNullOrWhiteSpace(category))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(category => category, StringComparer.OrdinalIgnoreCase)
                .ToList();

            HIRCCategoryOptions.ClearEx();
            HIRCCategoryOptions.Add(AllHircCategories);
            HIRCCategoryOptions.AddRange(categories);
            SelectedHIRCCategory = categories.Contains(selectedCategory, StringComparer.Ordinal)
                ? selectedCategory
                : AllHircCategories;
            HIRCObjectsView.Refresh();
        }

        internal static string GetHircCategoryName(HIRCDisplayObject hirc) =>
            hirc?.SemanticTypeName ?? (hirc == null
                ? string.Empty
                : AudioStreamHelper.GetHircObjTypeString(hirc.ObjType));

        private bool CanSaveHIRCHex() => CanEditBank && HIRCHexChanged;

        private void SaveHIRCHex()
        {
            if (HIRC_ListBox.SelectedItem is HIRCDisplayObject selectedHirc)
            {
                int idx = HIRCObjects.IndexOf(selectedHirc);
                if (idx < 0)
                {
                    return;
                }

                //var dataBefore = hircHexProvider.Bytes.ToArray();
                var replacement = new HIRCDisplayObject(selectedHirc.Index,
                    CreateHircObjectFromHex(hircHexProvider.Span.ToArray()), Pcc.Game)
                {
                    DataChanged = true,
                    EventPreview = selectedHirc.EventPreview,
                    SemanticTypeName = selectedHirc.SemanticTypeName,
                    SemanticDescription = selectedHirc.SemanticDescription
                };
                HIRCObjects[idx] = replacement;
                RefreshHircCategoryOptions();
                HIRC_ListBox.SelectedItem = replacement;
                HIRCHexChanged = false;
                OnPropertyChanged(nameof(HIRCHexChanged));
                //var dataAfter = HIRCObjects[idx].Data;
                //if (dataBefore.Length == dataAfter.Length)
                //{
                //    for (int i = 0; i < dataAfter.Length; i++)
                //    {
                //        if (dataAfter[i] != dataBefore[i])
                //        {
                //            MessageBox.Show($@"Committed data has changed! Change starts at 0x{i:X8}");
                //            break;
                //        }
                //    }
                //}
            }
        }

        private WwiseBankParsed.HIRCObject CreateHircObjectFromHex(byte[] bytes)
        {
            return WwiseBankParsed.HIRCObject.Create(new SerializingContainer(new MemoryStream(bytes), Pcc, true));
        }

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
            var visibleHircs = HIRCObjectsView.Cast<HIRCDisplayObject>().ToList();
            if (visibleHircs.Count == 0)
            {
                SearchStatusText = "No HIRCs match the filter";
                return;
            }

            int currentSelectedHIRCIndex = HIRC_ListBox.SelectedItem is HIRCDisplayObject selectedHirc
                ? visibleHircs.IndexOf(selectedHirc)
                : 0;
            if (currentSelectedHIRCIndex < 0)
            {
                currentSelectedHIRCIndex = 0;
            }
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

            int count = visibleHircs.Count;
            int hexboxIndex = (int)SoundpanelHIRC_Hexbox.SelectionStart + 1;
            for (int i = 0; i < count; i++)
            {
                HIRCDisplayObject hircObject = visibleHircs[(i + currentSelectedHIRCIndex) % count];
                byte[] hirc = hircObject.Data; //search from selected index, and loop back around
                int indexIn = hirc.IndexOfArray(buff, hexboxIndex);
                if (indexIn > -1)
                {
                    HIRC_ListBox.SelectedItem = hircObject;
                    SoundpanelHIRC_Hexbox.Select(indexIn, buff.Length);
                    //searchHexStatus.Text = "";
                    return;
                }

                hexboxIndex = 0;
            }

            SearchStatusText = "Hex not found";
        }

        private void HIRC_ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            HIRCNotableItems.ClearEx();
            if (HIRC_ListBox.SelectedItem is HIRCDisplayObject h)
            {
                HIRC_ListBox.ScrollIntoView(h);

                OriginalHIRCHex = h.Data;
                hircHexProvider.ReplaceBytes(OriginalHIRCHex);
                SoundpanelHIRC_Hexbox.Refresh();

                int start = 0x0;
                HIRCNotableItems.Add(new HIRCNotableItem
                {
                    Offset = start,
                    Header = $"Type: 0x{h.ObjType:X2}",
                    Length = (Pcc?.Game == MEGame.ME2 ? 4 : 1)
                });

                start += (Pcc?.Game == MEGame.ME2 ? 4 : 1);
                HIRCNotableItems.Add(new HIRCNotableItem
                {
                    Offset = start,
                    Header = $"Size: 0x{h.Data.Length - 5:X8}",
                    Length = 4
                });

                start += 4;
                HIRCNotableItems.Add(new HIRCNotableItem
                {
                    Offset = start,
                    Header = $"Object ID: 0x{h.ID:X8}",
                    Length = 4
                });

                start += 4;

                switch ((HIRCType)h.ObjType)
                {
                    case HIRCType.SoundSXFSoundVoice:
                        HIRCNotableItems.Add(new HIRCNotableItem
                        {
                            Offset = start,
                            Header = $"Unknown 4 bytes: 0x{h.unk1:X8}",
                            Length = 4
                        });

                        start += 4;
                        HIRCNotableItems.Add(new HIRCNotableItem
                        {
                            Offset = start,
                            Header = $"State: {h.State:X8}",
                            Length = 4
                        });

                        start += 4;
                        HIRCNotableItems.Add(new HIRCNotableItem
                        {
                            Offset = start,
                            Header = $"Audio ID: {h.AudioID:X8}",
                            Length = 4
                        });

                        start += 4;
                        HIRCNotableItems.Add(new HIRCNotableItem
                        {
                            Offset = start,
                            Header = $"Source ID: 0x{h.SourceID:X8}",
                            Length = 4
                        });

                        start += 4;
                        HIRCNotableItems.Add(new HIRCNotableItem
                        {
                            Offset = start,
                            Header = $"Sound Type: {h.SoundType}",
                            Length = 4
                        });
                        break;
                    case HIRCType.Event:
                        HIRCNotableItems.Add(new HIRCNotableItem
                        {
                            Offset = start,
                            Header = $"# of event actions to fire: {h.EventIDs.Count}",
                            Length = 4
                        });
                        start += 4;
                        foreach (uint eventid in h.EventIDs)
                        {
                            HIRCNotableItems.Add(new HIRCNotableItem
                            {
                                Offset = start,
                                Header = $"Event action to fire: 0x{eventid:X8}",
                                Length = 4
                            });
                            start += 4;
                        }

                        break;
                }
                SelectHircPlaybackSource(h);
                HIRCObjectSelected?.Invoke(h.ID);
            }
            else
            {
                HIRCNotableItems.Add(new HIRCNotableItem
                {
                    Header = "Select a HIRC object"
                });

                OriginalHIRCHex = null;
                HircWwiseStreamPlaybackSource = null;
                CommandManager.InvalidateRequerySuggested();
                hircHexProvider.Clear();
                SoundpanelHIRC_Hexbox.Refresh();
            }
        }

        private void SoundpanelHIRC_Hexbox_BytesChanged(object sender, EventArgs e)
        {
            if (OriginalHIRCHex != null)
            {
                HIRCHexChanged = !hircHexProvider.Span.SequenceEqual(OriginalHIRCHex);
            }
        }

        private void Soundpanel_HIRCHexbox_SelectionChanged(object sender, EventArgs e)
        {
            if (CurrentLoadedExport != null)
            {
                ReadOptimizedByteProvider hbp = (ReadOptimizedByteProvider)SoundpanelHIRC_Hexbox.ByteProvider;
                var memory = hbp.Span;
                int start = (int)SoundpanelHIRC_Hexbox.SelectionStart;
                int len = (int)SoundpanelHIRC_Hexbox.SelectionLength;
                int size = (int)SoundpanelHIRC_Hexbox.ByteProvider.Length;
                try
                {
                    if (memory.Length > 0 && start != -1 && start < size)
                    {
                        string s = $"Byte: {memory[start]}"; //if selection is same as size this will crash.
                        if (start <= memory.Length - 4)
                        {
                            int val = EndianReader.ToInt32(memory, start, Pcc.Endian);
                            float fval = EndianReader.ToSingle(memory, start, Pcc.Endian);
                            s += $", Int: {val} (0x{val:X8}) Float: {fval}";
                            var referencedHIRCbyID = HIRCObjects.FirstOrDefault(x => x.ID == val);

                            if (referencedHIRCbyID != null)
                            {
                                s += $", HIRC Object (by ID) Index: {referencedHIRCbyID.Index}";
                            }

                            EmbeddedWEMFile referencedWEMbyID = ExportInformationList.OfType<EmbeddedWEMFile>().FirstOrDefault(x => x.Id == val);

                            if (referencedWEMbyID != null)
                            {
                                s += $", Embedded WEM Object (by ID): {referencedWEMbyID.DisplayString}";
                            }

                            //if (CurrentLoadedExport.FileRef.getEntry(val) is ExportEntry exp)
                            //{
                            //    s += $", Export: {exp.ObjectName}";
                            //}
                            //else if (CurrentLoadedExport.FileRef.getEntry(val) is ImportEntry imp)
                            //{
                            //    s += $", Import: {imp.ObjectName}";
                            //}
                        }

                        s += $" | Start=0x{start:X8} ";
                        if (len > 0)
                        {
                            s += $"Length=0x{len:X8} ";
                            s += $"End=0x{(start + len - 1):X8}";
                        }

                        HIRCStatusBar_LeftMostText.Text = s;
                    }
                    else
                    {
                        HIRCStatusBar_LeftMostText.Text = "Nothing Selected";
                    }
                }
                catch (Exception)
                {
                }

                SoundpanelHIRC_Hexbox.Refresh();
            }
        }

        public bool HasPendingHIRCChanges => HIRCObjects.Any(x => x.DataChanged);

        private byte[] OriginalHIRCHex;
        private static bool ShouldReverseIDEndianness => Settings.Soundplorer_ReverseIDDisplayEndianness;

        private void HIRC_ToggleHexboxWidth_Click(object sender, RoutedEventArgs e)
        {
            GridLength len = HexboxColumnDefinition.Width;
            if (len.Value < HexboxColumnDefinition.MaxWidth)
            {
                HexboxColumnDefinition.Width = new GridLength(HexboxColumnDefinition.MaxWidth);
            }
            else
            {
                HexboxColumnDefinition.Width = new GridLength(HexboxColumnDefinition.MinWidth);
            }
        }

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
                WwiseBankParsed.HIRCObject clone = CreateHircObjectFromHex(h.Data).Clone();
                var cloneDisplay = new HIRCDisplayObject(HIRCObjects.Count, clone, Pcc.Game)
                {
                    DataChanged = true,
                    EventPreview = h.EventPreview,
                    SemanticTypeName = h.SemanticTypeName,
                    SemanticDescription = h.SemanticDescription
                };
                HIRCObjects.Add(cloneDisplay);
                if (!HIRCObjectsView.Contains(cloneDisplay))
                {
                    HIRCFilterText = string.Empty;
                }
                HIRC_ListBox.ScrollIntoView(cloneDisplay);
                HIRC_ListBox.SelectedItem = cloneDisplay;
            }
        }

        private void HIRCItemContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is not ContextMenu contextMenu ||
                contextMenu.PlacementTarget is not FrameworkElement placementTarget ||
                placementTarget.DataContext is not HIRCDisplayObject hirc)
            {
                return;
            }

            HIRC_ListBox.SelectedItem = hirc;
            bool canAdjustEvent = hirc.ObjType == (byte)HIRCType.Event &&
                                  HIRCEventSettingsRequested != null;
            bool canOpenEvent = hirc.ObjType == (byte)HIRCType.Event &&
                                HIRCEventOpenInPackageEditorRequested != null;
            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item =>
                    item.Name == "AdjustHIRCEventSettingsMenuItem") is { } adjustEventSettings)
            {
                adjustEventSettings.Visibility = canAdjustEvent ? Visibility.Visible : Visibility.Collapsed;
            }
            if (contextMenu.Items.OfType<MenuItem>().FirstOrDefault(item =>
                    item.Name == "OpenHIRCEventInPackageEditorMenuItem") is { } openInPackageEditor)
            {
                openInPackageEditor.Visibility = canOpenEvent ? Visibility.Visible : Visibility.Collapsed;
            }
            if (contextMenu.Items.OfType<Separator>().FirstOrDefault(item =>
                    item.Name == "HIRCEventActionsSeparator") is { } separator)
            {
                separator.Visibility = canAdjustEvent || canOpenEvent
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void AdjustHIRCEventSettings_Click(object sender, RoutedEventArgs e)
        {
            if (HIRC_ListBox.SelectedItem is HIRCDisplayObject hirc &&
                hirc.ObjType == (byte)HIRCType.Event)
            {
                HIRCEventSettingsRequested?.Invoke(hirc.ID);
            }
        }

        private void OpenHIRCEventInPackageEditor_Click(object sender, RoutedEventArgs e)
        {
            if (HIRC_ListBox.SelectedItem is HIRCDisplayObject hirc &&
                hirc.ObjType == (byte)HIRCType.Event)
            {
                HIRCEventOpenInPackageEditorRequested?.Invoke(hirc.ID);
            }
        }

        public class HIRCNotableItem
        {
            public int Offset { get; set; }
            public string Header { get; set; }
            public int Length { get; internal set; }
            public override string ToString() => $"0x{Offset:X6}: {Header}";
        }

        private void HIRCNotableItems_ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SoundpanelHIRC_Hexbox.UnhighlightAll();
            if (HIRCNotableItems_ListBox.SelectedItem is HIRCNotableItem h)
            {
                SoundpanelHIRC_Hexbox.Highlight(h.Offset, h.Length);
                SoundpanelHIRC_Hexbox.SelectionStart = h.Offset;
                SoundpanelHIRC_Hexbox.SelectionLength = 1;
            }
        }

        #endregion

        #region Soundpanel Closing

        private void Soundpanel_Unloaded(object sender, RoutedEventArgs e)
        {
            seekbarUpdateTimer?.Stop();
        }

        /// <summary>
        /// Call this method when the soundpanel is being destroyed to release the audio and stop playback.
        /// </summary>
        public void Soundpanel_Unload()
        {
            StopPlaying();
            _audioPlayer?.Dispose();
        }

        public override void Dispose()
        {
            FreeAudioResources();
            waveformImage.Source = null;
            SoundpanelHIRC_Hexbox = null;
            HircWwiseStreamPlaybackSource = null;
            CurrentLoadedWwisebank = null;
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
