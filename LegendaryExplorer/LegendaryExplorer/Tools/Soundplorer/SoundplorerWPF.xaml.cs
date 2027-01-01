using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Dialogs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FontAwesome5;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorer.Audio;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorer.UnrealExtensions.Classes;
using LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Audio;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Sound.ISACT;
using AudioStreamHelper = LegendaryExplorer.UnrealExtensions.AudioStreamHelper;
using WwiseStream = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseStream;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.Soundplorer
{
    /// <summary>
    /// Interaction logic for SoundplorerWPF.xaml
    /// </summary>
    public partial class SoundplorerWPF : WPFBase, IBusyUIHost, IRecents
    {
        private string LoadedISBFile;
        public string LoadedISBFilePath => LoadedISBFile;
        private string LoadedAFCFile;
        BackgroundWorker backgroundScanner;
        public ObservableCollectionExtended<object> BindedItemsList { get; set; } = new();

        public bool AudioFileLoaded => Pcc != null || LoadedISBFile != null || LoadedAFCFile != null;

        private string _tlkFilterText = string.Empty;
        public string TLKFilterText
        {
            get => _tlkFilterText;
            set
            {
                if (SetProperty(ref _tlkFilterText, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(HasTLKFilter));
                    ApplyTLKFilter();
                }
            }
        }

        public bool HasTLKFilter => !string.IsNullOrWhiteSpace(TLKFilterText);

        public bool CanFilterByTLK => Pcc != null && BindedItemsList.OfType<SoundplorerExport>().Any(x => x.Export.ClassName == "WwiseStream")
                                      || LoadedAFCFile != null;

        private string _statusBarIDText;
        public string StatusBarIDText
        {
            get => _statusBarIDText;
            set => SetProperty(ref _statusBarIDText, value);
        }

        private string _taskbarText = "Open a file to view sound-related exports/data";
        public string TaskbarText
        {
            get => _taskbarText;
            set => SetProperty(ref _taskbarText, value);
        }

        private ExportEntry ExportQueuedForFocusing;

        public SoundplorerWPF() : base("Soundplorer")
        {
            LoadCommands();
            InitializeComponent();
            soundPanel.NavigationRequested += OpenExportInPackageEditor;
            RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile,
                "All supported files|*.pcc;*.u;*.sfm;*.upk;*.isb;*.afc;*.xxx|Package files|*.pcc;*.u;*.sfm;*.upk;*.xxx|ISACT Sound Bank files|*.isb|Audio File Cache (AFC)|*.afc");
        }

        public SoundplorerWPF(ExportEntry export) : this()
        {
            QueuePackageForLoad(export.FileRef);
            ExportQueuedForFocusing = export;
        }

        public ICommand PopoutCurrentViewCommand { get; set; }
        private void LoadCommands()
        {
            PopoutCurrentViewCommand = new GenericCommand(PopoutSoundpanel, ExportIsSelected);
        }

        private void PopoutSoundpanel()
        {
            soundPanel.PopOut();
        }

        private bool ExportIsSelected() => SoundExports_ListBox.SelectedItem is SoundplorerExport;

        private void EditInAudioEditor_Clicked(object sender, RoutedEventArgs e)
        {
            soundPanel.OpenAudioEditorTab();
        }

        private void OpenInPackageEditor_Clicked(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { DataContext: SoundplorerExport stream } && stream.Export.ClassName == "WwiseStream")
            {
                OpenExportInPackageEditor(stream.Export);
            }
        }

        private static void OpenExportInPackageEditor(ExportEntry export)
        {
            if (export == null)
                return;

            var packageEditor = new PackageEditorWindow();
            packageEditor.Show();
            packageEditor.LoadPackage(export.FileRef, export.UIndex);
            packageEditor.Activate();
        }

        private void OpenCommandBinding_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            OpenFileDialog d = new()
            {
                Filter = "All supported files|*.pcc;*.u;*.sfm;*.upk;*.isb;*.afc;*.xxx|Package files|*.pcc;*.u;*.sfm;*.upk;*.xxx|ISACT Sound Bank files|*.isb|Audio File Cache (AFC)|*.afc",
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            bool? result = DirectoryMemory.ShowDialog(d);
            if (result.HasValue && result.Value)
            {
                try
                {
                    LoadFile(d.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Unable to open file:\n" + ex.Message);
                }
            }
        }

        private void FilterAudioByTLKCommandBinding_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = CanFilterByTLK;
        }

        private void FilterAudioByTLKCommandBinding_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            TLKFilter_TextBox.Focus();
            TLKFilter_TextBox.SelectAll();
        }

        private void ApplyTLKFilter()
        {
            if (SoundExports_ListBox == null)
                return;

            string filterText = TLKFilterText.Trim();
            if (filterText.Length == 0)
            {
                SoundExports_ListBox.Items.Filter = null;
            }
            else if (LoadedAFCFile != null)
            {
                SoundExports_ListBox.Items.Filter = item => item is AFCFileEntry entry && entry.MatchesTLKSearch(filterText);
            }
            else
            {
                var stringRefs = TlkStringRefSelector.FindStringRefs(Pcc, filterText).ToHashSet();
                SoundExports_ListBox.Items.Filter = item => item is SoundplorerExport x &&
                    x.Export.ClassName == "WwiseStream" &&
                    x.Export.ObjectName.Name.Split('_', ',').Any(part => int.TryParse(part, out int parsed) && stringRefs.Contains(parsed));
            }
        }

        private void ClearTLKFilter_Clicked(object sender, RoutedEventArgs e)
        {
            ClearTLKFilter();
            TLKFilter_TextBox.Focus();
        }

        private void ClearTLKFilter()
        {
            // Clear any pending delayed binding update as well as the applied filter.
            TLKFilter_TextBox.SetCurrentValue(TextBox.TextProperty, string.Empty);
            TLKFilterText = string.Empty;
        }

        private void TLKFilter_TextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                TLKFilter_TextBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                ClearTLKFilter();
                e.Handled = true;
            }
        }

        public void LoadFile(string fileName) => Load(fileName, null);

        /// <summary>Opens <paramref name="package"/>, which another tool has open</summary>
        public void LoadPackage(IMEPackage package) => Load(package.FilePath, package);

        private void Load(string fileName, IMEPackage package)
        {
            try
            {
                soundPanel.FreeAudioResources(); //stop playback
                ClearTLKFilter();
                StatusBarIDText = null;
                TaskbarText = package is null ? $"Loading {Path.GetFileName(fileName)} ({FileSize.FormatSize(new FileInfo(fileName).Length)})" : $"Loading {Path.GetFileName(fileName)}";
                Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ContextIdle, null);
                UnLoadMEPackage();
                LoadedISBFile = null;
                LoadedAFCFile = null;
                if (package is null && string.Equals(Path.GetExtension(fileName), ".isb", StringComparison.OrdinalIgnoreCase))
                {
                    LoadedISBFile = fileName;
                    StatusBarIDText = "ISB";
                }
                else if (package is null && string.Equals(Path.GetExtension(fileName), ".afc", StringComparison.OrdinalIgnoreCase))
                {
                    LoadedAFCFile = fileName;
                    StatusBarIDText = "AFC";
                }
                else
                {
                    LoadMEPackage(fileName, package);
                    StatusBarIDText = Pcc.Game.ToString();
                }

                if (LoadedISBFile != null)
                {
                    LoadISB();
                }
                else if (LoadedAFCFile != null)
                {
                    LoadAFC();
                }
                else
                {
                    LoadObjects();
                }
                Title = Path.GetFileName(fileName);
                OnPropertyChanged(nameof(AudioFileLoaded));
                OnPropertyChanged(nameof(CanFilterByTLK));
                RecentsController.AddRecent(fileName, false, Pcc?.Game);
                RecentsController.SaveRecentList(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Error:\n" + ex.Message);
            }
        }

        private async void LoadAFC()
        {
            BindedItemsList.ClearEx();
            IsBusyTaskbar = true;
            TaskbarText = $"Loading AFC: {Path.GetFileName(LoadedAFCFile)}";
            if (backgroundScanner != null && backgroundScanner.IsBusy)
            {
                backgroundScanner.CancelAsync(); //cancel current operation
                while (backgroundScanner.IsBusy)
                {
                    //I am sorry for this. I truely am. 
                    //But it's the simplest code to get the job done while we wait for the thread to finish.
                    await Task.Delay(200);
                }
            }

            //Background thread as larger AFC parsing can lock up the UI for a few seconds.
            backgroundScanner = new BackgroundWorker();
            backgroundScanner.DoWork += LoadAFCFile;
            backgroundScanner.RunWorkerCompleted += LoadAFCFile_Completed;
            backgroundScanner.WorkerSupportsCancellation = true;
            backgroundScanner.RunWorkerAsync(LoadedAFCFile);
        }

        private void LoadAFCFile_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Cancelled || ((BackgroundWorker)sender).CancellationPending)
                return;
            if (e.Error != null)
            {
                IsBusyTaskbar = false;
                TaskbarText = "Unable to load AFC";
                MessageBox.Show(this, "Unable to load AFC:\n" + e.Error.Message);
                return;
            }
            IsBusyTaskbar = false;
            TaskbarText = Path.GetFileName(LoadedAFCFile);
            if (e.Result is List<AFCFileEntry> result)
            {
                BindedItemsList.AddRange(result);
                // Find the TLK text of each recording
                backgroundScanner = new BackgroundWorker();
                backgroundScanner.DoWork += GetStreamTimes;
                backgroundScanner.RunWorkerCompleted += GetStreamTimes_Completed;
                backgroundScanner.WorkerReportsProgress = true;
                backgroundScanner.ProgressChanged += GetStreamTimes_ReportProgress;
                backgroundScanner.WorkerSupportsCancellation = true;
                backgroundScanner.RunWorkerAsync(result.Cast<object>().ToList());
            }
        }

        private void LoadAFCFile(object sender, DoWorkEventArgs e)
        {
            var worker = (BackgroundWorker)sender;
            string path = (string)e.Argument;
            var entries = new List<AFCFileEntry>();
            foreach (var entry in WwiseAfc.Scan(path, percent => TaskbarText = $"Loading AFC: {Path.GetFileName(path)} ({percent}%)"))
            {
                if (worker.CancellationPending)
                {
                    e.Cancel = true;
                    return;
                }
                entries.Add(new AFCFileEntry(entry));
            }
            e.Result = entries;
        }

        private async void LoadISB()
        {
            BindedItemsList.ClearEx();
            IsBusyTaskbar = true;
            TaskbarText = $"Loading ISB: {Path.GetFileName(LoadedISBFile)}";
            if (backgroundScanner != null && backgroundScanner.IsBusy)
            {
                backgroundScanner.CancelAsync(); //cancel current operation
                while (backgroundScanner.IsBusy)
                {
                    //I am sorry for this. I truely am. 
                    //But it's the simplest code to get the job done while we wait for the thread to finish.
                    await Task.Delay(200);
                }
            }

            //Background thread as larger ISB parsing can lock up the UI for a few seconds.
            backgroundScanner = new BackgroundWorker();
            backgroundScanner.DoWork += LoadISBFile;
            backgroundScanner.RunWorkerCompleted += LoadISBFile_Completed;
            backgroundScanner.WorkerSupportsCancellation = true;
            backgroundScanner.RunWorkerAsync(LoadedISBFile);
        }

        private void LoadISBFile_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Result is ISACTBank result)
            {
                // Get all sound samples as entries.
                var entries = new List<ISACTFileEntry>(result.GetAllBankChunks().Where(x => x.ChunkName == "data").Select(x => new ISACTFileEntry(x.GetParent() as ISACTListBankChunk)));
                BindedItemsList.AddRange(entries);
                backgroundScanner = new BackgroundWorker();
                backgroundScanner.DoWork += GetStreamTimes;
                backgroundScanner.RunWorkerCompleted += GetStreamTimes_Completed;
                backgroundScanner.WorkerReportsProgress = true;
                backgroundScanner.ProgressChanged += GetStreamTimes_ReportProgress;
                backgroundScanner.WorkerSupportsCancellation = true;
                backgroundScanner.RunWorkerAsync(entries.Cast<object>().ToList());
            }
        }

        private void LoadISBFile(object sender, DoWorkEventArgs e)
        {
            using var fs = File.OpenRead((string)e.Argument);
            ISACTBank bank = new ISACTBank(fs);
            e.Result = bank;
        }

        private void GetStreamTimes(object sender, DoWorkEventArgs e)
        {
            var worker = (BackgroundWorker)sender;
            var exportsToLoad = (List<object>)e.Argument;
            var loadableItems = exportsToLoad.Where(item => item is SoundplorerExport or ISACTFileEntry).ToList();
            int lastPercent = -1;
            for (int i = 0; i < loadableItems.Count; i++)
            {
                if (worker.CancellationPending)
                {
                    e.Cancel = true;
                    return;
                }
                int percent = (int)(i * 100.0 / loadableItems.Count);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    worker.ReportProgress(percent);
                }
                switch (loadableItems[i])
                {
                    case SoundplorerExport export:
                        export.LoadData();
                        break;
                    case ISACTFileEntry entry:
                        entry.LoadData();
                        break;
                }
            }

            var afcEntries = exportsToLoad.OfType<AFCFileEntry>().ToList();
            if (afcEntries.Count > 0)
            {
                AFCTlkResolver.Resolve(afcEntries, Settings.Global_TLK_Language,
                    () => worker.CancellationPending, status => TaskbarText = status);
            }
            e.Cancel = worker.CancellationPending;
        }

        private async void LoadObjects(List<SoundplorerExport> exportsToReload = null)
        {
            if (exportsToReload == null)
            {
                BindedItemsList.Clear();
                BindedItemsList.AddRange(Pcc.Exports.Where(e => e.ClassName is "WwiseBank" or "WwiseStream" or "SoundNodeWave").Select(x => new SoundplorerExport(x)));
                //SoundExports_ListBox.ItemsSource = BindedExportsList; //todo: figure out why this is required and data is not binding
            }
            else
            {
                foreach (SoundplorerExport se in exportsToReload)
                {
                    se.SubText = "Refreshing";
                    se.NeedsLoading = true;
                    se.Icon = EFontAwesomeIcon.Solid_Spinner;
                }
            }
            if (backgroundScanner is { IsBusy: true })
            {
                backgroundScanner.CancelAsync(); //cancel current operation
                while (backgroundScanner.IsBusy)
                {
                    //I am sorry for this. I truely am. 
                    //But it's the simplest code to get the job done while we wait for the thread to finish.
                    await Task.Delay(200);
                }
            }

            backgroundScanner = new BackgroundWorker();
            backgroundScanner.DoWork += GetStreamTimes;
            backgroundScanner.RunWorkerCompleted += GetStreamTimes_Completed;
            backgroundScanner.WorkerReportsProgress = true;
            backgroundScanner.ProgressChanged += GetStreamTimes_ReportProgress;
            backgroundScanner.WorkerSupportsCancellation = true;
            backgroundScanner.RunWorkerAsync(exportsToReload?.Cast<object>().ToList() ?? BindedItemsList.ToList());
            IsBusyTaskbar = true;
            //string s = i.ToString("d6") + " : " + e.ClassName + " : \"" + e.ObjectName + "\"";
        }

        private void GetStreamTimes_ReportProgress(object sender, ProgressChangedEventArgs e)
        {
            IsBusyTaskbar = true; //enforce spinner
            TaskbarText = "Parsing " + Path.GetFileName(LoadedISBFile ?? LoadedAFCFile ?? Pcc?.FilePath) + " (" + e.ProgressPercentage + "%)";
        }

        private void GetStreamTimes_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Cancelled)
                return;
            TaskbarText = Path.GetFileName(LoadedISBFile ?? LoadedAFCFile ?? Pcc?.FilePath);
            if (LoadedAFCFile != null)
            {
                var entries = BindedItemsList.OfType<AFCFileEntry>().ToList();
                TaskbarText += $" — TLK text found for {entries.Count(entry => entry.TLKString != null)}/{entries.Count} entries";
            }
            IsBusyTaskbar = false;
            if (HasTLKFilter)
                SoundExports_ListBox.Items.Refresh();
            CommandManager.InvalidateRequerySuggested();
        }

        private async void SaveCommandBinding_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (!await Pcc.SaveWithMountWarningAsync(this)) return;
        }

        private async void SaveAsCommandBinding_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            string extension = Path.GetExtension(Pcc.FilePath);
            SaveFileDialog d = new()
            {
                Filter = $"*{extension}|*{extension}"
            };
            bool? result = DirectoryMemory.ShowDialog(d);
            if (result.HasValue && result.Value)
            {
                if (!await Pcc.SaveWithMountWarningAsync(this, d.FileName)) return;
                MessageBox.Show("Done");
            }
        }

        public override void HandleUpdate(List<PackageUpdate> updates)
        {
            if (LoadedISBFile != null || LoadedAFCFile != null)
            {
                return; //we don't handle updates on ISB or AFC
            }

            List<SoundplorerExport> bindedListAsCasted = BindedItemsList.Cast<SoundplorerExport>().ToList();
            List<PackageChange> changes = updates.Select(x => x.Change).ToList();

            var loadedUIndexes = bindedListAsCasted.Where(x => x.Export != null).Select(y => y.Export.UIndex).ToList();

            List<SoundplorerExport> exportsRequiringReload = new();
            foreach (PackageUpdate pc in updates)
            {
                if (loadedUIndexes.Contains(pc.Index))
                {
                    SoundplorerExport sp = bindedListAsCasted.First(x => x.Export.UIndex == pc.Index);
                    exportsRequiringReload.Add(sp);
                }
            }

            if (exportsRequiringReload.Any())
            {
                SoundplorerExport spExport = (SoundplorerExport)SoundExports_ListBox.SelectedItem;
                if (spExport == null)
                {
                    if (exportsRequiringReload.Contains(spExport))
                    {
                        soundPanel.FreeAudioResources(); //unload the current export
                    }
                }
                LoadObjects(exportsRequiringReload);

                if (spExport != null)
                {
                    soundPanel.LoadExport(spExport.Export); //reload
                }
            }
        }

        private void SoundExports_ListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            object selectedItem = SoundExports_ListBox.SelectedItem;
            SoundplorerExport spExport = selectedItem as SoundplorerExport;
            if (spExport == null)
            {
                soundPanel.UnloadExport();
            }
            ISACTFileEntry isEntry = selectedItem as ISACTFileEntry;
            if (isEntry == null)
            {
                soundPanel.UnloadISACTEntry();
            }

            AFCFileEntry aEntry = selectedItem as AFCFileEntry;
            if (aEntry == null)
            {
                soundPanel.UnloadAFCEntry();
            }

            if (isEntry != null) soundPanel.LoadISACTEntry(isEntry.Entry);
            if (spExport != null) soundPanel.LoadExport(spExport.Export);
            if (aEntry != null) soundPanel.LoadAFCEntry(aEntry);

            if (Settings.Soundplorer_AutoplayEntriesOnSelection)
            {
                soundPanel.StartPlayingCurrentSelection();
            }
        }

        private void Soundplorer_Closing(object sender, CancelEventArgs e)
        {
            if (e.Cancel)
            {
                return;
            }
            if (backgroundScanner != null && backgroundScanner.IsBusy)
            {
                backgroundScanner.CancelAsync();
            }
            soundPanel.FreeAudioResources();
            soundPanel.NavigationRequested -= OpenExportInPackageEditor;
            soundPanel.Dispose(); //Gets rid of WinForms control
            RecentsController?.Dispose();
        }

        private void ExtractWEMAsWaveFromBank_Clicked(object sender, RoutedEventArgs e)
        {
            SoundplorerExport spExport = (SoundplorerExport)SoundExports_ListBox.SelectedItem;
            ExtractBankToWav(spExport, applyEffects: false);
        }

        private void ExtractWEMAsWaveFromBankWithEffects_Clicked(object sender, RoutedEventArgs e)
        {
            SoundplorerExport spExport = (SoundplorerExport)SoundExports_ListBox.SelectedItem;
            ExtractBankToWav(spExport, applyEffects: true);
        }

        private void ExtractBankToWav(SoundplorerExport spExport, string location = null, List<string> failures = null, bool applyEffects = false)
        {
            if (spExport != null && spExport.Export.ClassName == "WwiseBank")
            {
                var bank = spExport.Export.GetBinaryData<WwiseBank>().Bank;
                if (bank?.EmbeddedFiles.Count > 0)
                {
                    if (location == null)
                    {
                        var dlg = new CommonOpenFileDialog("Select output folder")
                        {
                            IsFolderPicker = true
                        };

                        if (DirectoryMemory.ShowDialog(dlg, this) != CommonFileDialogResult.Ok)
                        {
                            return;
                        }
                        location = dlg.FileName;
                    }

                    foreach (var file in bank.EmbeddedFiles)
                    {
                        byte[] data = file.Data;
                        if (!WwiseMedia.IsRiff(data)) continue;
                        string path = Path.Combine(location, $"{spExport.Export.ObjectName.Instanced}_0x{file.Id:X8}.wav");
                        try
                        {
                            if (applyEffects)
                                BankAudioEffects.ExportWwiseWaveWithEffects(spExport.Export, file.Id, data, path);
                            else
                                WwiseAudio.ExportWave(data, path);
                        }
                        catch (Exception ex)
                        {
                            if (failures == null) MessageBox.Show(ex.Message, "Wwise export failed");
                            else failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
                        }
                    }
                }
            }
        }

        private void OpenInWwiseBankEditor_Clicked(object sender, RoutedEventArgs e)
        {
            if (SoundExports_ListBox.SelectedItem is SoundplorerExport spExport && spExport.Export.ClassName == "WwiseBank")
            {
                var editor = new WwiseEditor.WwiseEditorWindow(spExport.Export);
                editor.Show();
                editor.Activate();
            }
        }

        private void ExtractBank_Clicked(object sender, RoutedEventArgs e)
        {
            SoundplorerExport spExport = (SoundplorerExport)SoundExports_ListBox.SelectedItem;
            if (spExport != null && spExport.Export.ClassName == "WwiseBank")
            {
                ExportBank(spExport);
            }
        }

        private void ExportBank(SoundplorerExport spExport)
        {
            SaveFileDialog d = new()
            {
                Filter = "WwiseBank|*.bnk",
                FileName = spExport.Export.ObjectName.Instanced + ".bnk",
                Title = "Select save location for bank file"
            };
            bool? res = DirectoryMemory.ShowDialog(d);
            if (res.HasValue && res.Value)
            {
                File.WriteAllBytes(d.FileName, spExport.Export.GetBinaryData<WwiseBank>().BnkFile);
            }
        }

        private void CompactAFC_Clicked(object sender, RoutedEventArgs e)
        {
            new AFCCompactorWindow.AFCCompactorWindow().Show();
        }

        private void ExportWav_Clicked(object sender, RoutedEventArgs e) => ExportRecording("wav", applyEffects: false);
        private void ExportWavWithEffects_Clicked(object sender, RoutedEventArgs e) => ExportRecording("wav", applyEffects: true);
        private void ExportRaw_Clicked(object sender, RoutedEventArgs e) => ExportRecording("wem");
        private void ExportOgg_Clicked(object sender, RoutedEventArgs e) => ExportRecording("ogg");

        private void ExportRecording(string format, bool applyEffects = false)
        {
            var item = SoundExports_ListBox.SelectedItem;
            var (name, game) = item switch
            {
                SoundplorerExport { Export.ClassName: "WwiseStream" } sp => (sp.Export.ObjectName.Instanced, sp.Export.Game),
                AFCFileEntry entry => ($"{Path.GetFileNameWithoutExtension(entry.AFCPath)}_{entry.Offset}", entry.Entry.CodebookGame),
                _ => (null, MEGame.Unknown)
            };
            if (name == null) return;
            if (format == "ogg" && item is AFCFileEntry { Entry.Info.CodecID: not 0xFFFF })
            {
                MessageBox.Show("Only Vorbis recordings can be exported as Ogg. Choose WAV for this recording.");
                return;
            }
            if (format == "ogg" && game == MEGame.Unknown)
            {
                string choice = InputComboBoxDialog.GetValue(this, "Select the source game for this recording.",
                    "Unknown Vorbis codebooks", new[] { "ME2", "ME3", "LE2 / LE3" });
                if (string.IsNullOrEmpty(choice)) return;
                game = choice switch { "ME2" => MEGame.ME2, "ME3" => MEGame.ME3, _ => MEGame.LE3 };
            }
            var dialog = new SaveFileDialog
            {
                Filter = format switch
                {
                    "wav" => "Wave PCM|*.wav",
                    "ogg" => "Ogg Vorbis|*.ogg",
                    _ => "Wwise WEM|*.wem"
                },
                FileName = applyEffects && format == "wav" ? $"{name}_Effects.{format}" : $"{name}.{format}"
            };
            if (DirectoryMemory.ShowDialog(dialog) != true) return;
            try
            {
                var media = item switch
                {
                    SoundplorerExport sp => sp.Export.GetBinaryData<WwiseStream>().ReadRaw(),
                    AFCFileEntry afc => afc.Entry.ReadRaw(),
                    _ => throw new InvalidOperationException()
                };
                switch (format)
                {
                    case "wav":
                        if (applyEffects && item is SoundplorerExport spWav)
                            BankAudioEffects.ExportWwiseWaveWithEffects(spWav.Export, 0u, media, dialog.FileName);
                        else
                            WwiseAudio.ExportWave(media, dialog.FileName);
                        break;
                    case "ogg":
                        using (var ogg = WwiseAudio.DecodeOgg(media, game))
                        using (var output = File.Create(dialog.FileName))
                            ogg.CopyTo(output);
                        break;
                    default:
                        File.WriteAllBytes(dialog.FileName, media);
                        break;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Wwise export failed");
            }
        }

        private void CloneAndReplace_Clicked(object sender, RoutedEventArgs e) => CloneAndReplace(false);

        private async void CloneAndReplace(bool fromWave)
        {
            if (SoundExports_ListBox.SelectedItem is not SoundplorerExport { CanReplaceStream: true } spExport) return;
            string result = PromptDialog.Prompt(this, "Enter a new object name for the cloned item.", "Cloned export name");
            if (result == null) return;
            ExportEntry clone = EntryCloner.CloneEntry(spExport.Export);
            clone.ObjectName = result;
            var newExport = new SoundplorerExport(clone);
            BindedItemsList.Add(newExport);
            SoundExports_ListBox.ScrollIntoView(newExport);
            SoundExports_ListBox.UpdateLayout();
            if (SoundExports_ListBox.ItemContainerGenerator.ContainerFromItem(newExport) is ListBoxItem item)
                item.Focus();
            if (fromWave)
                await soundPanel.ReplaceAudioFromWave(forcedExport: clone);
            else
                soundPanel.ReplaceAudioFromWwiseEncodedFile(forcedExport: clone);
            LoadObjects([newExport]);
        }

        private void ReplaceAudio_Clicked(object sender, RoutedEventArgs e)
        {
            if (SoundExports_ListBox.SelectedItem is SoundplorerExport spExport)
            {
                soundPanel.ReplaceAudioFromWwiseEncodedFile(forcedExport: spExport.Export);
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                // Note that you can have more than one file.
                e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                // Assuming you have one file that you care about, pass it off to whatever
                // handling code you have defined.
                LoadFile(files[0]);
            }
        }

        private async void ConvertFolderToWwise_Clicked(object sender, RoutedEventArgs e) =>
            await SoundReplaceOptionsDialog.ConvertFolderAsync(this);

        public void ReloadLoadedISB() => LoadISB();

        private void BuildISACTBanks_Clicked(object sender, RoutedEventArgs e)
        {
            new ISACTBankBuilderDialog(ISACTBankBuildMode.Build, this).ShowDialog();
        }

        private void RebuildISACTBanks_Clicked(object sender, RoutedEventArgs e)
        {
            new ISACTBankBuilderDialog(ISACTBankBuildMode.Rebuild, this).ShowDialog();
        }

        internal static void ReloadPublishedBanks(params string[] paths)
        {
            var published = paths.Where(path => path != null).Select(Path.GetFullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var window in Application.Current.Windows.OfType<SoundplorerWPF>())
            {
                if (window.LoadedISBFile != null && published.Contains(Path.GetFullPath(window.LoadedISBFile)))
                {
                    window.soundPanel.FreeAudioResources();
                    window.soundPanel.UnloadISACTEntry();
                    window.LoadISB();
                }
            }
        }

        internal static string[] SelectStreamingPackages(Window owner)
        {
            var picker = new OpenFileDialog
            {
                Title = "Select all LE1 packages that use the ISB",
                Filter = "Unreal package (*.pcc;*.upk)|*.pcc;*.upk",
                Multiselect = true,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            return DirectoryMemory.ShowDialog(picker, owner) == true ? picker.FileNames : [];
        }

        private async void RefreshStreamingMetadata_Clicked(object sender, RoutedEventArgs e)
        {
            var bank = new OpenFileDialog
            {
                Title = "Select the ISB whose sample offsets should be used",
                Filter = "ISACT sample bank (*.isb)|*.isb",
                FileName = LoadedISBFile ?? string.Empty,
                CustomPlaces = AppDirectories.GameCustomPlaces
            };
            if (DirectoryMemory.ShowDialog(bank, this, fallback: LoadedISBFile) != true)
                return;
            string path = bank.FileName;
            string[] packages = SelectStreamingPackages(this);
            if (packages.Length == 0)
                return;

            try
            {
                IsBusy = true;
                BusyText = "Refreshing ISACT streaming metadata";
                await Task.Run(() =>
                {
                    using var output = new ISACTBankOutput();
                    output.AddStreamingPackages(path, packages);
                    output.Publish();
                });
                MessageBox.Show(this, $"Refreshed {packages.Length} package(s) for {Path.GetFileName(path)}.");
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "ISACT refresh failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ExtractAllAudio_Clicked(object sender, RoutedEventArgs e) => ExtractAllAudio(applyEffects: false);

        private void ExtractAllAudioWithEffects_Clicked(object sender, RoutedEventArgs e) => ExtractAllAudio(applyEffects: true);

        private void ExtractAllAudio(bool applyEffects)
        {
            var dlg = new CommonOpenFileDialog("Select output folder")
            {
                IsFolderPicker = true
            };

            if (DirectoryMemory.ShowDialog(dlg, this) != CommonFileDialogResult.Ok)
            {
                return;
            }
            var location = dlg.FileName;

            IsBusy = true;
            BusyText = applyEffects ? "Extracting audio with effects" : "Extracting audio";
            var itemsToExport = new List<object>(BindedItemsList);
            var failures = new List<string>();
            void ExportRecordingToWave(string path, Func<byte[]> read, ExportEntry sourceExport = null)
            {
                try
                {
                    if (applyEffects && sourceExport != null)
                        BankAudioEffects.ExportWwiseWaveWithEffects(sourceExport, 0u, read(), path);
                    else
                        WwiseAudio.ExportWave(read(), path);
                }
                catch (Exception ex)
                {
                    failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }
            var exportWorker = new BackgroundWorker();
            exportWorker.DoWork += delegate
            {
                foreach (object o in itemsToExport)
                {
                    switch (o)
                    {
                        case SoundplorerExport sp when sp.Export.ClassName == "WwiseStream":
                            {
                                string outfile = Path.Combine(location, sp.Export.ObjectName.Instanced + ".wav");
                                ExportRecordingToWave(outfile, () => sp.Export.GetBinaryData<WwiseStream>().ReadRaw(), sp.Export);
                                break;
                            }
                        case SoundplorerExport sp when sp.Export.ClassName == "WwiseBank":
                            {
                                ExtractBankToWav(sp, location, failures, applyEffects);
                                break;
                            }
                        case ISACTFileEntry ife:
                            {
                                string outfile = Path.Combine(location, Path.GetFileNameWithoutExtension(ife.Entry.TitleInfo.Value) + ".wav");
                                try
                                {
                                    if (applyEffects)
                                        BankAudioEffects.ExportIsactWaveWithEffects(null, ife.Entry, outfile);
                                    else
                                        AudioStreamHelper.ExportISACTWave(ife.Entry, outfile);
                                }
                                catch (Exception exception)
                                {
                                    failures.Add($"{Path.GetFileName(outfile)}: {exception.Message}");
                                }
                                break;
                            }
                        case AFCFileEntry afE:
                            {
                                string presetfilename = $"{Path.GetFileNameWithoutExtension(afE.AFCPath)}_{afE.Offset}.wav";
                                ExportRecordingToWave(Path.Combine(location, presetfilename), afE.Entry.ReadRaw);
                                break;
                            }
                    }
                }
            };
            exportWorker.RunWorkerCompleted += (_, result) =>
            {
                IsBusy = false;
                if (result.Error != null)
                    failures.Add(result.Error.Message);
                if (failures.Count > 0)
                    MessageBox.Show($"Extraction encountered {failures.Count} error(s).\n" +
                        string.Join(Environment.NewLine, failures.Take(10)), "Audio extraction",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            };
            exportWorker.RunWorkerAsync();
        }

        private async void ReplaceAudioFromWav_Clicked(object sender, RoutedEventArgs e)
        {
            if (SoundExports_ListBox.SelectedItem is SoundplorerExport spExport)
            {
                await soundPanel.ReplaceAudioFromWave(forcedExport: spExport.Export);
            }
        }

        private void CloneAndReplaceFromWav_Clicked(object sender, RoutedEventArgs e) => CloneAndReplace(true);

        private void SoundExportItem_KeyDown(object sender, KeyEventArgs e)
        {
            if (e is KeyEventArgs ke)
            {
                if (ke.Key == Key.Space)
                {
                    if (soundPanel.CanStartPlayback())
                    {
                        soundPanel.StartOrPausePlaying();
                    }
                    ke.Handled = true;
                }
                if (ke.Key == Key.Escape)
                {
                    soundPanel.StopPlaying();
                    ke.Handled = true;
                }
            }
        }

        private void ReverseEndiannessOfIDs_Clicked(object sender, RoutedEventArgs e)
        {
            ReverseEndianDisplayOfIDs_MenuItem.IsChecked = !ReverseEndianDisplayOfIDs_MenuItem.IsChecked;
            Settings.Soundplorer_ReverseIDDisplayEndianness = ReverseEndianDisplayOfIDs_MenuItem.IsChecked;
            Settings.Save();
        }

        private void AutoplayEntryOnSelection_MenuItem_Clicked(object sender, RoutedEventArgs e)
        {
            AutoplayEntryOnSelection_MenuItem.IsChecked = !AutoplayEntryOnSelection_MenuItem.IsChecked;
            Settings.Soundplorer_AutoplayEntriesOnSelection = AutoplayEntryOnSelection_MenuItem.IsChecked;
            Settings.Save();
        }

        private void SoundExports_ListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            soundPanel.StartPlayingCurrentSelection();
        }

        private void DebugWriteBankToFileRebuild_Clicked(object sender, RoutedEventArgs e)
        {
            if (SoundExports_ListBox.SelectedItem is SoundplorerExport { Export.ClassName: "WwiseBank" } bank)
                ExportBank(bank);
        }

        private void ExtractISACTAsWave_Clicked(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { DataContext: ISACTFileEntry item })
                Soundpanel.ExportISACTWave(item.Entry, applyEffects: false);
        }

        private void ExtractISACTAsWaveWithEffects_Clicked(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem { DataContext: ISACTFileEntry item })
                Soundpanel.ExportISACTWave(item.Entry, applyEffects: true);
        }

        private void SoundplorerWPF_OnLoaded(object sender, RoutedEventArgs e)
        {
            if (HasQueuedPackage)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    //Wait for all children to finish loading
                    LoadQueuedPackage(LoadPackage);

                    if (BindedItemsList.FirstOrDefault(obj => obj is SoundplorerExport sExport && sExport.Export == ExportQueuedForFocusing) is SoundplorerExport soundExport)
                    {
                        SoundExports_ListBox.SelectedItem = soundExport;
                        SoundExports_ListBox.ScrollIntoView(soundExport);
                    }
                    ExportQueuedForFocusing = null;

                    Activate();
                }));
            }
        }

        public void PropogateRecentsChange(string propogationSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            RecentsController.PropogateRecentsChange(false, newRecents);
        }

        public string Toolname => "Soundplorer";
    }
}
