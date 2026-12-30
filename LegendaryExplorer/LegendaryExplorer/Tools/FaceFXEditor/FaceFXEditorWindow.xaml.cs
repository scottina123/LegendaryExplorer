using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;
using Path = System.IO.Path;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.Tools.FaceFXEditor
{
    /// <summary>
    /// Interaction logic for FaceFXEditor.xaml
    /// </summary>
    public partial class FaceFXEditorWindow : WPFBase, IRecents
    {
        public ObservableCollectionExtended<ExportEntry> AnimSets { get; } = new();

        public string CurrentFile => Pcc != null ? Path.GetFileName(Pcc.FilePath) : "Select a file to load";

        private ExportEntry _selectedExport;

        public ExportEntry SelectedExport
        {
            get => _selectedExport;
            set
            {
                if (SetProperty(ref _selectedExport, value))
                {
                    RefreshSelectedConversationSubtitle();
                }
            }
        }

        public string SelectedConversationName =>
            _selectedExport != null && ConversationLabelService.TryResolveConversationName(_selectedExport, out string convName)
                ? convName
                : null;

        public bool CanEditConversationLabel => !string.IsNullOrWhiteSpace(SelectedConversationName);

        public string SelectedConversationSubtitle =>
            _selectedExport != null ? ConversationLabelService.GetDisplayLabel(_selectedExport) : null;

        public string SelectedConversationSubtitleToolTip =>
            _selectedExport != null && ConversationLabelService.TryResolveConversationName(_selectedExport, out string convName)
                ? ConversationLabelService.GetToolTip(_selectedExport.Game, convName)
                : null;

        private void RefreshSelectedConversationSubtitle()
        {
            OnPropertyChanged(nameof(SelectedConversationName));
            OnPropertyChanged(nameof(CanEditConversationLabel));
            OnPropertyChanged(nameof(SelectedConversationSubtitle));
            OnPropertyChanged(nameof(SelectedConversationSubtitleToolTip));
        }

        private ExportEntry ExportQueuedForFocusing;
        private string LineQueuedForFocusing;
        private bool ImportAudioIntoMirroredFaceFXAssetsQueued;

        public FaceFXEditorWindow() : base("FaceFX Editor")
        {
            InitializeComponent();
            LoadCommands();
            DataContext = this;

            RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile);
            ConversationLabelService.EnsureLoaded();
            ConversationSummaryDatabase.LabelsChanged += OnConversationLabelsChanged;
        }

        public FaceFXEditorWindow(ExportEntry export, string lineName = null) : this()
        {
            QueuePackageForLoad(export.FileRef);
            ExportQueuedForFocusing = export;
            LineQueuedForFocusing = lineName;
        }

        public ICommand OpenCommand { get; set; }
        public ICommand SaveCommand { get; set; }
        public ICommand SaveAsCommand { get; set; }
        public ICommand LoadAnimsetCommand { get; set; }

        private void LoadCommands()
        {
            OpenCommand = new GenericCommand(OpenPackage);
            SaveCommand = new GenericCommand(SavePackage, PackageIsLoaded);
            SaveAsCommand = new GenericCommand(SavePackageAs, PackageIsLoaded);
            LoadAnimsetCommand = new GenericCommand(LoadAnimset, CanLoadAnimset);
        }

        private bool CanLoadAnimset() => SelectedExport != null;

        public void SelectAnimset(int uIndex, string lineName = null)
        {
            if (Pcc is null || !Pcc.IsUExport(uIndex)) return;
            SelectedExport = Pcc.GetUExport(uIndex);
            LoadAnimset();
            if (lineName != null)
            {
                editorControl.SelectLineByName(lineName);
            }
        }

        public void ImportAudioIntoMirroredFaceFXAssets()
        {
            if (Pcc is null || SelectedExport is null)
            {
                ImportAudioIntoMirroredFaceFXAssetsQueued = true;
                return;
            }

            editorControl.ImportAudioIntoMirroredFaceFXAssets();
        }

        private void LoadAnimset()
        {
            editorControl.SaveChanges();
            editorControl.LoadExport(SelectedExport);
        }

        private async void SavePackageAs()
        {
            string extension = Path.GetExtension(Pcc.FilePath);
            var d = new SaveFileDialog { Filter = $"*{extension}|*{extension}" };
            if (DirectoryMemory.ShowDialog(d) == true)
            {
                editorControl.SaveChanges();
                if (!await Pcc.SaveWithMountWarningAsync(this, d.FileName)) return;
                MessageBox.Show("Done.");
            }
        }

        private async void SavePackage()
        {
            editorControl.SaveChanges();
            if (!await Pcc.SaveWithMountWarningAsync(this)) return;
        }

        private void OpenPackage()
        {
            var d = AppDirectories.GetOpenPackageDialog();
            if (DirectoryMemory.ShowDialog(d) == true)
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

        private bool PackageIsLoaded()
        {
            System.Diagnostics.Debug.WriteLine("Package Is Loaded.");
            return Pcc != null;
        }

        public void LoadFile(string fileName) => Load(fileName, null);

        /// <summary>Opens <paramref name="package"/>, which another tool has open</summary>
        public void LoadPackage(IMEPackage package) => Load(package.FilePath, package);

        private void Load(string fileName, IMEPackage package)
        {
            try
            {
                SelectedExport = null;
                AnimSets.ClearEx();
                LoadMEPackage(fileName, package);
                editorControl.UnloadExport();
                RefreshComboBox();

                Title = Pcc.FilePath;
                RecentsController.AddRecent(fileName, false, Pcc?.Game);
                RecentsController.SaveRecentList(true);
                OnPropertyChanged(nameof(CurrentFile));
            }
            catch (Exception ex)
            {
                UnLoadMEPackage();
                MessageBox.Show($"Error:\n{ex.Message}");
            }
        }

        private void RefreshComboBox()
        {
            ExportEntry item = SelectedExport;
            AnimSets.ClearEx();
            AnimSets.AddRange(Pcc.Exports.Where(exp => exp.ClassName == "FaceFXAnimSet" || (exp.ClassName == "FaceFXAsset" && exp.Game != MEGame.ME2)));
            if (AnimSets.Contains(item))
            {
                SelectedExport = item;
            }
            else
            {
                SelectedExport = AnimSets.FirstOrDefault();
            }
        }

        public override void HandleUpdate(List<PackageUpdate> updates)
        {
            IEnumerable<PackageUpdate> relevantUpdates = updates.Where(x => x.Change.HasFlag(PackageChange.Export));
            List<int> updatedExports = relevantUpdates.Select(x => x.Index).ToList();
            if (SelectedExport != null && updatedExports.Contains(SelectedExport.UIndex))
            {
                int index = SelectedExport.UIndex;
                //loaded FaceFXAnimset is no longer a FaceFXAnimset
                if (SelectedExport.ClassName != "FaceFXAnimSet" && SelectedExport.ClassName != "FaceFXAsset")
                {
                    editorControl.UnloadExport();
                }
                else if (!this.IsForegroundWindow())
                {
                    editorControl.LoadExport(SelectedExport);
                }
                updatedExports.Remove(index);
            }
            if (updatedExports.Intersect(AnimSets.Select(exp => exp.UIndex)).Any())
            {
                RefreshComboBox();
            }
            else
            {
                if (updatedExports.Any(uIdx => Pcc.GetEntry(uIdx)?.ClassName == "FaceFXAnimSet" || (Pcc.GetEntry(uIdx)?.ClassName == "FaceFXAsset" && Pcc.Game != MEGame.ME2)))
                {
                    RefreshComboBox();
                }
            }
        }

        private void WPFBase_Loaded(object sender, RoutedEventArgs e)
        {
            if (HasQueuedPackage)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    //Wait for all children to finish loading
                    LoadQueuedPackage(LoadPackage);

                    if (AnimSets.Contains(ExportQueuedForFocusing))
                    {
                        SelectedExport = ExportQueuedForFocusing;
                        RefreshComboBox();
                        editorControl.LoadExport(SelectedExport);
                        if (LineQueuedForFocusing != null)
                        {
                            editorControl.SelectLineByName(LineQueuedForFocusing);
                        }

                        if (ImportAudioIntoMirroredFaceFXAssetsQueued)
                        {
                            ImportAudioIntoMirroredFaceFXAssetsQueued = false;
                            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(ImportAudioIntoMirroredFaceFXAssets));
                        }
                    }
                    ExportQueuedForFocusing = null;
                    LineQueuedForFocusing = null;

                    Activate();
                }));
            }
        }

        public void PropogateRecentsChange(string propogationSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            RecentsController.PropogateRecentsChange(false, newRecents);
        }

        public string Toolname => "FaceFXEditor";

        private void FaceFXEditorWindow_OnClosing(object sender, CancelEventArgs e)
        {
            if (e.Cancel)
                return;

            ConversationSummaryDatabase.LabelsChanged -= OnConversationLabelsChanged;
            RecentsController?.Dispose();
            SelectedExport = null;
            AnimSets.ClearEx();
            UnLoadMEPackage();
            editorControl?.Dispose();
        }

        private void FaceFXComboBoxContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (EditConversationLabelMenuItem != null)
            {
                EditConversationLabelMenuItem.IsEnabled = CanEditConversationLabel;
            }
        }

        private void EditConversationLabel_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null || _selectedExport == null)
            {
                return;
            }

            if (ConversationLabelService.TryResolveConversationName(_selectedExport, out string convName))
            {
                ConversationLabelService.EditConversationLabel(this, Pcc.Game, convName);
            }
        }

        private void OnConversationLabelsChanged(MEGame changedGame, string conversationName)
        {
            if (Pcc == null || ConversationSummaryDatabase.GetGameNumber(Pcc.Game) != ConversationSummaryDatabase.GetGameNumber(changedGame))
            {
                return;
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (Pcc == null)
                {
                    return;
                }

                RefreshSelectedConversationSubtitle();
                FaceFXAnimSetComboBox?.Items.Refresh();
            }, DispatcherPriority.Background);
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // Note that you can have more than one file.
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                string ext = Path.GetExtension(files[0]).ToLower();
                if (ext != ".u" && ext != ".upk" && ext != ".pcc" && ext != ".sfm" && ext != ".udk")
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                }
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                // Note that you can have more than one file.
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);

                // Assuming you have one file that you care about, pass it off to whatever
                // handling code you have defined.
                LoadFile(files[0]);
            }
        }
    }
}
