using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Gammtek.Conduit.MassEffect3.SFXGame.CodexMap;
using Gammtek.Conduit.MassEffect3.SFXGame.QuestMap;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.ToolsetDev.MemoryAnalyzer;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.SharedToolControls;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using Microsoft.Win32;

namespace LegendaryExplorer.Tools.PlotEditor
{
    public partial class PlotEditorWindow : WPFBase, IRecents
    {
        private static readonly string[] VanillaPlotFiles =
        [
            "SFXGameInfoSP_SF.pcc",
            "Startup_HEN_PR_INT.pcc",
            "Startup_EXP_Pack003_Base_INT.pcc",
            "Startup_EXP_Pack003_INT.pcc",
            "Startup_EXP_Pack002_INT.pcc",
            "Startup_EXP_Pack001_INT.pcc",
            "Startup_CON_END_INT.pcc",
            "Startup_CON_DH1_INT.pcc",
        ];

        public PlotEditorWindow() : base("Plot Editor")
        {
            GotoCommand = new GenericCommand(FocusGoto, () => Pcc != null);
            UpdateAssetDBCommand = new GenericCommand(UpdateAssetDatabase, () => !IsBusy);

            InitializeComponent();
            PopulateVanillaPlotFilesMenu();
            RecentsController.InitRecentControl(Toolname, Recents_MenuItem, LoadFile);

            FindObjectUsagesControl.parentRef = this;
        }

        public string CurrentFile => Pcc != null ? Path.GetFileName(Pcc.FilePath) : "Select a file to load";

        private string _assetDbUpdateStatus;
        public string AssetDbUpdateStatus
        {
            get => _assetDbUpdateStatus;
            set => SetProperty(ref _assetDbUpdateStatus, value);
        }

        public ICommand GotoCommand { get; set; }
        public ICommand UpdateAssetDBCommand { get; set; }

        private async void UpdateAssetDatabase()
        {
            if (IsBusy)
            {
                return;
            }

            StateEventMapControl?.CommitPendingStateEventLabelEdit();
            ConsequenceMapControl?.CommitPendingStateEventLabelEdit();

            MEGame targetGame = Pcc != null && Pcc.Game != MEGame.Unknown
                ? Pcc.Game
                : AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3);

            IsBusy = true;
            BusyText = $"Updating {targetGame} Asset Database...";
            CommandManager.InvalidateRequerySuggested();

            try
            {
                AssetDBPlotUpdateResult result = await AssetDBPlotUpdater.UpdatePlotDefinitionsAsync(
                    targetGame,
                    status => Dispatcher.BeginInvoke(() => BusyText = status));

                if (!result.Success)
                {
                    AssetDbUpdateStatus = result.ErrorMessage;
                    ThemedMessageBox.Show(this, result.ErrorMessage, "Update Asset Database", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                AssetDatabaseWindow.RefreshOpenWindowsPlotData(targetGame, result.UpdatedDatabase);
                PlotReferencesSnapshot updatedSnapshot = PlotReferencesStore.UpdateFromDatabase(targetGame, result.UpdatedDatabase);
                if (updatedSnapshot != null)
                {
                    var updatedResult = new PlotReferencesLoadResult(targetGame, updatedSnapshot, null, IsDatabaseMissingOrOutdated: false);
                    StateEventMapControl?.ApplyExternalReferencesUpdate(updatedResult);
                    ConsequenceMapControl?.ApplyExternalReferencesUpdate(updatedResult);
                }
                AssetDbUpdateStatus = AssetDBPlotUpdater.FormatSummary(result);
            }
            catch (Exception ex)
            {
                AssetDbUpdateStatus = $"Failed to update {targetGame} Asset Database.";
                ThemedMessageBox.Show(
                    this,
                    $"Failed to update {targetGame} Asset Database:\n\n{ex.FlattenException()}",
                    "Update Asset Database",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                IsBusy = false;
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public void OpenFile()
        {
            var dlg = AppDirectories.GetOpenPackageDialog();

            if (DirectoryMemory.ShowDialog(dlg) != true)
            {
                return;
            }

            LoadFile(dlg.FileName);
        }

        private void PopulateVanillaPlotFilesMenu()
        {
            foreach (string fileName in VanillaPlotFiles)
            {
                var menuItem = new MenuItem
                {
                    Header = fileName,
                    Tag = fileName,
                };
                menuItem.Click += VanillaPlotFileMenuItem_Click;
                VanillaPlotFiles_MenuItem.Items.Add(menuItem);
            }
        }

        private void VanillaPlotFileMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem { Tag: string fileName })
            {
                return;
            }

            string le3Path = MEDirectories.GetDefaultGamePath(MEGame.LE3);
            if (string.IsNullOrWhiteSpace(le3Path))
            {
                ThemedMessageBox.Show(this,
                    "Vanilla plot files require a configured Mass Effect Legendary Edition 3 install path.",
                    "Plot Editor",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            string filePath = FindVanillaPlotFile(fileName, le3Path);
            if (filePath == null)
            {
                ThemedMessageBox.Show(this,
                    $"Could not locate '{fileName}' in the configured Mass Effect Legendary Edition 3 installation.",
                    "Plot Editor",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            LoadFile(filePath);
        }

        private static string FindVanillaPlotFile(string fileName, string le3Path)
        {
            string basegamePath = Path.Combine(LE3Directory.GetCookedPCPath(le3Path), fileName);
            if (File.Exists(basegamePath))
            {
                return basegamePath;
            }

            string dlcRoot = LE3Directory.GetDLCPath(le3Path);
            foreach (string officialDlc in MEDirectories.OfficialDLC(MEGame.LE3))
            {
                string dlcPath = Path.Combine(dlcRoot, officialDlc);
                if (!Directory.Exists(dlcPath))
                {
                    continue;
                }

                string match = Directory.EnumerateFiles(dlcPath, fileName, SearchOption.AllDirectories).FirstOrDefault();
                if (match != null)
                {
                    return match;
                }
            }

            return null;
        }

        public void LoadFile(string path)
        {
            if (path == null)
            {
                throw new ArgumentNullException(nameof(path));
            }

            if (!File.Exists(path))
            {
                return;
            }

            LoadMEPackage(path);

            CodexMapControl?.Open(Pcc);

            QuestMapControl?.Open(Pcc);

            StateEventMapControl?.Open(Pcc);

            ConsequenceMapControl?.Open(Pcc, "ConsequenceMap");

            FindObjectUsagesControl?.RefreshSearch();

            RecentsController.AddRecent(path, false, Pcc?.Game);
            RecentsController.SaveRecentList(true);
            Title = path;
            OnPropertyChanged(nameof(CurrentFile));

            //Hiding "Recents" panel or switching away from a tab that is now collapsed (e.g. Consequence Map on ME3/LE3)
            if (MainTabControl.SelectedIndex == 0
                || (MainTabControl.SelectedItem is TabItem selectedTab && selectedTab.Visibility != Visibility.Visible))
            {
                MainTabControl.SelectedIndex = 1;
            }
        }

        public static bool CanOpenExport(ExportEntry export)
        {
            if (export == null || export.IsDefaultObject)
            {
                return false;
            }

            if (export.ClassName == "BioStateEventMap")
            {
                return export.ObjectName == "StateTransitionMap" || export.ObjectName == "ConsequenceMap";
            }

            return export.ClassName is "BioCodexMap" or "BioQuestMap" or "BioConsequenceMap" or "BioOutcomeMap";
        }

        public static void OpenExportInPlotEditor(ExportEntry export)
        {
            if (!CanOpenExport(export))
            {
                return;
            }

            if (GetExistingToolInstance(export.FileRef.FilePath, out PlotEditorWindow plotEditor))
            {
                plotEditor.RestoreAndBringToFront();
                plotEditor.OpenExport(export);
                return;
            }

            PlotEditorWindow newPlotEditor = new();
            newPlotEditor.Show();
            newPlotEditor.OpenExport(export);
            newPlotEditor.Activate();
        }

        public void OpenExport(ExportEntry export)
        {
            if (!CanOpenExport(export))
            {
                return;
            }

            if (!string.Equals(Pcc?.FilePath, export.FileRef.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                LoadFile(export.FileRef.FilePath);
            }

            switch (export.ClassName)
            {
                case "BioCodexMap":
                    MainTabControl.SelectedValue = CodexMapControl;
                    break;
                case "BioQuestMap":
                    MainTabControl.SelectedValue = QuestMapControl;
                    break;
                case "BioConsequenceMap":
                    MainTabControl.SelectedValue = ConsequenceMapControl;
                    break;
                case "BioStateEventMap":
                    MainTabControl.SelectedValue = export.ObjectName == "ConsequenceMap" ? ConsequenceMapControl : StateEventMapControl;
                    break;
            }
        }

        internal List<(ExportEntry Export, byte[] BinaryData)> PrepareSerializedPlotExports(IMEPackage package)
        {
            var stagedExports = new List<(ExportEntry Export, byte[] BinaryData)>();

            if (CodexMapControl != null
                && CodexMapView.TryFindCodexMap(package, out ExportEntry codexExport, out int _))
            {
                using var stream = new MemoryStream();
                var codexMap = CodexMapControl.ToCodexMap();
                var binaryCodexMap = new BinaryBioCodexMap(codexMap.Sections, codexMap.Pages);
                binaryCodexMap.Save(stream, package.Game is MEGame.ME3 or MEGame.LE3 ? Encoding.UTF8 : Encoding.Latin1);
                stagedExports.Add((codexExport, stream.ToArray()));
            }

            if (QuestMapControl != null
                && QuestMapControl.TryFindQuestMap(package, out ExportEntry questExport, out int _))
            {
                using var stream = new MemoryStream();
                var questMap = QuestMapControl.ToQuestMap();
                var binaryQuestMap = new BinaryBioQuestMap(questMap.Quests, questMap.BoolTaskEvals, questMap.IntTaskEvals, questMap.FloatTaskEvals);
                binaryQuestMap.Save(stream);
                stagedExports.Add((questExport, stream.ToArray()));
            }

            if (StateEventMapControl != null
                && StateEventMapView.TryFindStateEventMap(package, out ExportEntry stateEventExport))
            {
                using var stream = new MemoryStream();
                var stateEventMap = StateEventMapControl.ToStateEventMap();
                var binaryStateEventMap = new BinaryBioStateEventMap(stateEventMap.StateEvents);
                binaryStateEventMap.Save(stream, package.Game);
                stagedExports.Add((stateEventExport, stream.ToArray()));
            }

            if (ConsequenceMapControl != null
                && StateEventMapView.TryFindStateEventMap(package, out ExportEntry consequenceExport, "ConsequenceMap"))
            {
                using var stream = new MemoryStream();
                var consequenceMap = ConsequenceMapControl.ToStateEventMap();
                var binaryConsequenceMap = new BinaryBioStateEventMap(consequenceMap.StateEvents);
                binaryConsequenceMap.Save(stream, package.Game);
                stagedExports.Add((consequenceExport, stream.ToArray()));
            }

            return stagedExports;
        }

        internal static List<(ExportEntry Export, byte[] PreviousData, bool PreviousDataChanged)> ApplyStagedExports(
            IReadOnlyList<(ExportEntry Export, byte[] BinaryData)> stagedExports)
        {
            var snapshots = new List<(ExportEntry Export, byte[] PreviousData, bool PreviousDataChanged)>(stagedExports.Count);
            try
            {
                foreach ((ExportEntry export, byte[] binaryData) in stagedExports)
                {
                    snapshots.Add((export, export.Data, export.DataChanged));
                    export.WriteBinary(binaryData);
                }
            }
            catch
            {
                RollbackExports(snapshots);
                throw;
            }

            return snapshots;
        }

        internal static void RollbackExports(
            IReadOnlyList<(ExportEntry Export, byte[] PreviousData, bool PreviousDataChanged)> snapshots)
        {
            if (snapshots == null)
            {
                return;
            }

            for (int i = snapshots.Count - 1; i >= 0; i--)
            {
                (ExportEntry export, byte[] previousData, bool previousDataChanged) = snapshots[i];
                export.Data = previousData;
                export.DataChanged = previousDataChanged;
            }
        }

        public async void SaveFile(string filepath = null)
        {
            if (Pcc == null)
            {
                return;
            }

            StateEventMapControl?.CommitPendingStateEventLabelEdit();
            ConsequenceMapControl?.CommitPendingStateEventLabelEdit();

            List<(ExportEntry Export, byte[] PreviousData, bool PreviousDataChanged)> rollbackSnapshots = null;
            try
            {
                // Serialize every plot map into memory before mutating any export so a later failure
                // cannot leave earlier exports partially modified in memory.
                List<(ExportEntry Export, byte[] BinaryData)> stagedExports = PrepareSerializedPlotExports(Pcc);

                string destination = PackageSaveService.ChooseSavePath(Pcc, this, filepath ?? Pcc.FilePath);
                if (destination == null)
                {
                    return;
                }

                rollbackSnapshots = ApplyStagedExports(stagedExports);

                if (!await Pcc.TrySaveAsync(destination))
                {
                    RollbackExports(rollbackSnapshots);
                }
            }
            catch (Exception ex)
            {
                if (rollbackSnapshots != null)
                {
                    RollbackExports(rollbackSnapshots);
                }
                ThemedMessageBox.Show(this, $"Failed to save package:\n\n{ex.FlattenException()}", "Save Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void SaveFileAs()
        {
            var dlg = new SaveFileDialog { Filter = "Support files|*.pcc;*.upk" };

            if (DirectoryMemory.ShowDialog(dlg) != true)
            {
                return;
            }

            SaveFile(dlg.FileName);
        }

        public override void HandleUpdate(List<PackageUpdate> updates)
        {
            if (Pcc == null || updates is null || updates.Count == 0)
            {
                return;
            }

            HashSet<int> updatedExports = updates
                .Where(update => update.Change.HasFlag(PackageChange.Export))
                .Select(update => update.Index)
                .ToHashSet();

            if (updatedExports.Count == 0)
            {
                return;
            }

            bool codexUpdated = CodexMapView.TryFindCodexMap(Pcc, out ExportEntry codexMapExport, out _)
                && updatedExports.Contains(codexMapExport.UIndex);
            bool questUpdated = QuestMapControl?.TryFindQuestMap(Pcc, out ExportEntry questMapExport, out _) == true
                && updatedExports.Contains(questMapExport.UIndex);
            bool stateEventUpdated = StateEventMapView.TryFindStateEventMap(Pcc, out ExportEntry stateEventMapExport)
                && updatedExports.Contains(stateEventMapExport.UIndex);
            bool consequenceUpdated = StateEventMapView.TryFindStateEventMap(Pcc, out ExportEntry consequenceMapExport, "ConsequenceMap")
                && updatedExports.Contains(consequenceMapExport.UIndex);

            if (!codexUpdated && !questUpdated && !stateEventUpdated && !consequenceUpdated)
            {
                return;
            }

            int selectedTabIndex = MainTabControl.SelectedIndex;

            if (codexUpdated && CodexMapControl != null)
            {
                int selectedCodexTreeTabIndex = CodexMapControl.SelectedCodexTreeTabIndex;
                int? selectedCodexPageId = CodexMapControl.SelectedCodexPage.Value != null ? CodexMapControl.SelectedCodexPage.Key : null;
                int? selectedCodexSectionId = CodexMapControl.SelectedCodexSection.Value != null ? CodexMapControl.SelectedCodexSection.Key : null;
                string codexSearchText = CodexMapControl.SearchText;

                CodexMapControl.Open(Pcc);
                CodexMapControl.SearchText = codexSearchText;
                CodexMapControl.SelectedCodexTreeTabIndex = selectedCodexTreeTabIndex;
                if (selectedCodexPageId is int codexPageId)
                {
                    CodexMapControl.SelectedCodexSection = default;
                    CodexMapControl.SelectedCodexPage = CodexMapControl.CodexPages?.FirstOrDefault(pair => pair.Key == codexPageId) ?? default;
                }
                else if (selectedCodexSectionId is int codexSectionId)
                {
                    CodexMapControl.SelectedCodexPage = default;
                    CodexMapControl.SelectedCodexSection = CodexMapControl.CodexSections?.FirstOrDefault(pair => pair.Key == codexSectionId) ?? default;
                }
            }

            if (questUpdated && QuestMapControl != null)
            {
                int? selectedQuestId = QuestMapControl.SelectedQuest.Value != null ? QuestMapControl.SelectedQuest.Key : null;
                string questSearchText = QuestMapControl.QuestSearchText;

                QuestMapControl.Open(Pcc);
                QuestMapControl.QuestSearchText = questSearchText;
                QuestMapControl.SelectedQuest = selectedQuestId is int questId
                    ? QuestMapControl.Quests?.FirstOrDefault(pair => pair.Key == questId) ?? default
                    : default;
            }

            if (stateEventUpdated && StateEventMapControl != null)
            {
                int? selectedStateEventId = StateEventMapControl.SelectedStateEvent.Value != null ? StateEventMapControl.SelectedStateEvent.Key : null;
                string stateEventSearchText = StateEventMapControl.StateEventSearchText;

                StateEventMapControl.Open(Pcc);
                StateEventMapControl.StateEventSearchText = stateEventSearchText;
                StateEventMapControl.SelectedStateEvent = selectedStateEventId is int stateEventId
                    ? StateEventMapControl.StateEvents?.FirstOrDefault(pair => pair.Key == stateEventId) ?? default
                    : default;
            }

            if (consequenceUpdated && ConsequenceMapControl != null)
            {
                int? selectedConsequenceId = ConsequenceMapControl.SelectedStateEvent.Value != null ? ConsequenceMapControl.SelectedStateEvent.Key : null;
                string consequenceSearchText = ConsequenceMapControl.StateEventSearchText;

                ConsequenceMapControl.Open(Pcc, "ConsequenceMap");
                ConsequenceMapControl.StateEventSearchText = consequenceSearchText;
                ConsequenceMapControl.SelectedStateEvent = selectedConsequenceId is int consequenceId
                    ? ConsequenceMapControl.StateEvents?.FirstOrDefault(pair => pair.Key == consequenceId) ?? default
                    : default;
            }

            FindObjectUsagesControl?.RefreshSearch();

            if (selectedTabIndex >= 0 && selectedTabIndex < MainTabControl.Items.Count)
            {
                MainTabControl.SelectedIndex = selectedTabIndex;
            }
        }

        private void Save_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = Pcc != null;
        }

        private void Save_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            SaveFile();
        }

        private void SaveAs_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            SaveFileAs();
        }

        private void Open_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = true;
        }

        private void Open_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            OpenFile();
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)
                && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                string ext = Path.GetExtension(files[0])?.ToLowerInvariant();
                if (ext != ".upk" && ext != ".pcc")
                {
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                }
            }
            else
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)
                && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                string ext = Path.GetExtension(files[0])?.ToLowerInvariant();
                if (ext == ".upk" || ext == ".pcc")
                {
                    LoadFile(files[0]);
                }
            }
        }

        public void GoToCodex(int id)
        {
            if (CodexMapControl?.CodexPages == null)
            {
                return;
            }

            var targetCodex = CodexMapControl.CodexPages.FirstOrDefault(kvp => kvp.Key == id);
            if (targetCodex.Value != null)
            {
                MainTabControl.SelectedValue = CodexMapControl;
                CodexMapControl.GoToCodexPage(targetCodex);
            }
        }

        public void GoToQuest(int id)
        {
            if (QuestMapControl?.Quests == null)
            {
                return;
            }

            var targetQuest = QuestMapControl.Quests.FirstOrDefault(kvp => kvp.Key == id);
            if (targetQuest.Value != null)
            {
                MainTabControl.SelectedValue = QuestMapControl;
                QuestMapControl.GoToQuest(targetQuest);
            }
        }

        public void GoToStateEvent(int id)
        {
            KeyValuePair<int, BioStateEvent> targetEvent = StateEventMapControl?.StateEvents?.FirstOrDefault(kvp => kvp.Key == id) ?? default;

            // If not found in StateEventMap, try ConsequenceMap
            if (targetEvent.Value == null)
            {
                targetEvent = ConsequenceMapControl?.StateEvents?.FirstOrDefault(kvp => kvp.Key == id) ?? default;
            }

            if (targetEvent.Value != null)
            {
                GoToStateEvent(targetEvent);
            }
        }

        public void GoToStateEvent(KeyValuePair<int, BioStateEvent> targetEvent)
        {
            if (targetEvent.Value == null)
            {
                return;
            }

            if (ConsequenceMapControl?.StateEvents?.Contains(targetEvent) == true)
            {
                MainTabControl.SelectedValue = ConsequenceMapControl;
                ConsequenceMapControl.SelectStateEvent(targetEvent);
            }
            else if (StateEventMapControl?.StateEvents?.Contains(targetEvent) == true)
            {
                MainTabControl.SelectedValue = StateEventMapControl;
                StateEventMapControl.SelectStateEvent(targetEvent);
            }
        }

        public void PropogateRecentsChange(string propogationSource, IEnumerable<RecentsControl.RecentItem> newRecents)
        {
            RecentsController.PropogateRecentsChange(false, newRecents);
        }

        private void FocusGoto()
        {
            Goto_TextBox.Focus();
            Goto_TextBox.SelectAll();
        }

        private void GotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(Goto_TextBox.Text, out int n))
            {
                GoToStateEvent(n);
            }
        }

        private void OpenInPackageEditor_Click(object sender, RoutedEventArgs e)
        {
            if (Pcc == null)
            {
                return;
            }

            if (GetExistingToolInstance(Pcc.FilePath, out PackageEditorWindow packageEditor))
            {
                packageEditor.RestoreAndBringToFront();
                return;
            }

            PackageEditorWindow newPackageEditor = new();
            newPackageEditor.Show();
            newPackageEditor.LoadFile(Pcc.FilePath);
            newPackageEditor.Activate();
        }

        private void Goto_TextBox_KeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Return && !e.IsRepeat)
            {
                GotoButton_Click(null, null);
            }
        }

        public string Toolname => "NativesEditor";

        private void PlotEditorWindow_OnClosing(object sender, CancelEventArgs e)
        {
            if (e.Cancel)
            {
                return;
            }
            StateEventMapControl?.CommitPendingStateEventLabelEdit();
            ConsequenceMapControl?.CommitPendingStateEventLabelEdit();
            CodexMapControl?.NotifyParentClosing();
            QuestMapControl?.NotifyParentClosing();
            StateEventMapControl?.NotifyParentClosing();
            ConsequenceMapControl?.NotifyParentClosing();
            RecentsController?.Dispose();
        }
    }
}
