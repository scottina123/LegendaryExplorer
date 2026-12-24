using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Gammtek.Conduit.MassEffect3.SFXGame.QuestMap;
using LegendaryExplorer.Misc;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.PlotEditor;
using LegendaryExplorerCore.Gammtek;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorer.Tools.PlotEditor.Dialogs;
using static LegendaryExplorer.Tools.TlkManagerNS.TLKManagerWPF;

namespace LegendaryExplorer.Tools.PlotEditor
{
	/// <summary>
	///   Interaction logic for QuestMapView.xaml
	/// </summary>
	public partial class QuestMapView : NotifyPropertyChangedControlBase
    {
		public QuestMapView()
		{
            MoveQuestTaskUpCommand = new GenericCommand(MoveQuestTaskUp, CanMoveQuestTaskUp);
            MoveQuestTaskDownCommand = new GenericCommand(MoveQuestTaskDown, CanMoveQuestTaskDown);
            MoveQuestGoalUpCommand = new GenericCommand(MoveQuestGoalUp, CanMoveQuestGoalUp);
            MoveQuestGoalDownCommand = new GenericCommand(MoveQuestGoalDown, CanMoveQuestGoalDown);
			InitializeComponent();
            SetFromQuestMap(new BioQuestMap(), MEGame.Unknown);
		}

        private void FindTlkString_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            int? selectedStringRef = _package != null
                ? TlkStringRefSelector.SelectStringRef(System.Windows.Window.GetWindow(this), _package)
                : TlkStringRefSelector.SelectStringRef(System.Windows.Window.GetWindow(this), _currentGame);

            if (selectedStringRef is int stringRef
                && sender is System.Windows.Controls.Button { Tag: LegendaryExplorer.SharedUI.Controls.IntegerUpDown editor })
            {
                editor.Value = stringRef;
                editor.Text = stringRef.ToString();
            }
        }

        private IMEPackage _package;
        private ObservableCollection<KeyValuePair<int, BioQuest>> _quests;
        private ObservableCollectionExtended<KeyValuePair<int, BioQuest>> _visibleQuests = new();
        private readonly Dictionary<int, string> _tlkCache = new();
        private bool _isUpdatingSelection;
        private string _questSearchText;
        private KeyValuePair<int, BioQuest> _selectedQuest;
        private BioQuestGoal _selectedQuestGoal;
        private BioQuestPlotItem _selectedQuestPlotItem;
        private BioQuestTask _selectedQuestTask;
        private MEGame _currentGame = MEGame.Unknown;
        private bool _searchQuestIds = true;
        private bool _searchQuestStates = true;
        private bool _searchQuestNames = true;
        private bool _searchQuestDescriptions = true;
        
        public ICommand MoveQuestTaskUpCommand { get; set; }
        public ICommand MoveQuestTaskDownCommand { get; set; }
        public ICommand MoveQuestGoalUpCommand { get; set; }
        public ICommand MoveQuestGoalDownCommand { get; set; }

        public bool CanAddQuestGoal
        {
            get
            {
                if (Quests == null || !Quests.Any())
                {
                    return false;
                }

                return SelectedQuest.Value != null;
            }
        }

        public bool CanAddQuestPlotItem
        {
            get
            {
                if (Quests == null || !Quests.Any())
                {
                    return false;
                }

                return SelectedQuest.Value != null;
            }
        }

        public bool CanAddQuestTask
        {
            get
            {
                if (Quests == null || !Quests.Any())
                {
                    return false;
                }

                return SelectedQuest.Value != null;
            }
        }

        public bool CanRemoveQuest
        {
            get
            {
                if (Quests == null || !Quests.Any())
                {
                    return false;
                }

                return SelectedQuest.Value != null;
            }
        }

        public bool CanRemoveQuestGoal
        {
            get
            {
                if (SelectedQuest.Value?.Goals == null || !SelectedQuest.Value.Goals.Any())
                {
                    return false;
                }

                return SelectedQuestGoal != null;
            }
        }

        public bool CanRemoveQuestPlotItem
        {
            get
            {
                if (SelectedQuest.Value?.PlotItems == null || !SelectedQuest.Value.PlotItems.Any())
                {
                    return false;
                }

                return SelectedQuestPlotItem != null;
            }
        }

        private bool CanRemoveQuestTask
        {
            get
            {
                if (SelectedQuest.Value?.Tasks == null || !SelectedQuest.Value.Tasks.Any())
                {
                    return false;
                }

                return SelectedQuestTask != null;
            }
        }

        private bool CanMoveQuestTaskUp()
        {
            var tasks = SelectedQuest.Value?.Tasks;
            if (tasks == null || tasks.Count <= 1 || SelectedQuestTask == null)
            {
                return false;
            }
            return tasks.IndexOf(SelectedQuestTask) > 0;
        }

        private void MoveQuestTaskUp()
        {
            var tasks = SelectedQuest.Value?.Tasks;
            if (tasks is null || SelectedQuestTask is null) return;
            var currentTaskIndex = tasks.IndexOf(SelectedQuestTask);
            if (currentTaskIndex <= 0) return;
            var taskIndexToSwap = currentTaskIndex - 1;
            var movedTask = SelectedQuestTask;
            if (tasks is ObservableCollection<BioQuestTask> observableTasks)
            {
                observableTasks.Move(currentTaskIndex, taskIndexToSwap);
            }
            else
            {
                var taskToSwap = tasks[taskIndexToSwap];
                tasks[taskIndexToSwap] = movedTask;
                tasks[currentTaskIndex] = taskToSwap;
            }
            SelectedQuestTask = movedTask;
            CommandManager.InvalidateRequerySuggested();
        }
        
        private void MoveQuestTaskDown()
        {
            var tasks = SelectedQuest.Value?.Tasks;
            if (tasks is null || SelectedQuestTask is null) return;
            var currentTaskIndex = tasks.IndexOf(SelectedQuestTask);
            if (currentTaskIndex < 0 || currentTaskIndex + 1 >= tasks.Count) return;
            var taskIndexToSwap = currentTaskIndex + 1;
            var movedTask = SelectedQuestTask;
            if (tasks is ObservableCollection<BioQuestTask> observableTasks)
            {
                observableTasks.Move(currentTaskIndex, taskIndexToSwap);
            }
            else
            {
                var taskToSwap = tasks[taskIndexToSwap];
                tasks[taskIndexToSwap] = movedTask;
                tasks[currentTaskIndex] = taskToSwap;
            }
            SelectedQuestTask = movedTask;
            CommandManager.InvalidateRequerySuggested();
        }

        public bool CanMoveQuestTaskDown()
        {
            var tasks = SelectedQuest.Value?.Tasks;
            if (tasks == null || tasks.Count <= 1 || SelectedQuestTask == null)
            {
                return false;
            }

            int currentIndex = tasks.IndexOf(SelectedQuestTask);
            return currentIndex >= 0 && currentIndex + 1 < tasks.Count;
        }

        private bool CanMoveQuestGoalUp()
        {
            var goals = SelectedQuest.Value?.Goals;
            if (goals == null || goals.Count <= 1 || SelectedQuestGoal == null)
            {
                return false;
            }
            return goals.IndexOf(SelectedQuestGoal) > 0;
        }

        private void MoveQuestGoalUp()
        {
            var goals = SelectedQuest.Value?.Goals;
            if (goals is null || SelectedQuestGoal is null) return;
            var currentGoalIndex = goals.IndexOf(SelectedQuestGoal);
            if (currentGoalIndex <= 0) return;
            var goalIndexToSwap = currentGoalIndex - 1;
            var movedGoal = SelectedQuestGoal;
            if (goals is ObservableCollection<BioQuestGoal> observableGoals)
            {
                observableGoals.Move(currentGoalIndex, goalIndexToSwap);
            }
            else
            {
                var goalToSwap = goals[goalIndexToSwap];
                goals[goalIndexToSwap] = movedGoal;
                goals[currentGoalIndex] = goalToSwap;
            }
            SelectedQuestGoal = movedGoal;
            UpdateSelectedQuestNameFromFirstGoal();
            CommandManager.InvalidateRequerySuggested();
        }

        private void MoveQuestGoalDown()
        {
            var goals = SelectedQuest.Value?.Goals;
            if (goals is null || SelectedQuestGoal is null) return;
            var currentGoalIndex = goals.IndexOf(SelectedQuestGoal);
            if (currentGoalIndex < 0 || currentGoalIndex + 1 >= goals.Count) return;
            var goalIndexToSwap = currentGoalIndex + 1;
            var movedGoal = SelectedQuestGoal;
            if (goals is ObservableCollection<BioQuestGoal> observableGoals)
            {
                observableGoals.Move(currentGoalIndex, goalIndexToSwap);
            }
            else
            {
                var goalToSwap = goals[goalIndexToSwap];
                goals[goalIndexToSwap] = movedGoal;
                goals[currentGoalIndex] = goalToSwap;
            }
            SelectedQuestGoal = movedGoal;
            UpdateSelectedQuestNameFromFirstGoal();
            CommandManager.InvalidateRequerySuggested();
        }

        public bool CanMoveQuestGoalDown()
        {
            var goals = SelectedQuest.Value?.Goals;
            if (goals == null || goals.Count <= 1 || SelectedQuestGoal == null)
            {
                return false;
            }

            int currentIndex = goals.IndexOf(SelectedQuestGoal);
            return currentIndex >= 0 && currentIndex + 1 < goals.Count;
        }

        public ObservableCollection<KeyValuePair<int, BioQuest>> Quests
        {
            get => _quests;
            set
            {
                SetProperty(ref _quests, value);
                ApplyQuestSearchFilter();
                OnPropertyChanged(nameof(CanAddQuestGoal));
                OnPropertyChanged(nameof(CanAddQuestPlotItem));
                OnPropertyChanged(nameof(CanAddQuestTask));
                OnPropertyChanged(nameof(CanRemoveQuest));
            }
        }

        public ObservableCollection<KeyValuePair<int, BioQuest>> VisibleQuests
        {
            get => _visibleQuests;
            set
            {
                if (value is ObservableCollectionExtended<KeyValuePair<int, BioQuest>> extended)
                {
                    SetProperty(ref _visibleQuests, extended);
                }
                else
                {
                    _visibleQuests.ReplaceAll(value ?? Enumerable.Empty<KeyValuePair<int, BioQuest>>());
                    OnPropertyChanged();
                }
            }
        }

        public string QuestSearchText
        {
            get => _questSearchText;
            set
            {
                SetProperty(ref _questSearchText, value);
                ApplyQuestSearchFilter();
            }
        }

        public bool SearchQuestIds
        {
            get => _searchQuestIds;
            set
            {
                SetProperty(ref _searchQuestIds, value);
                ApplyQuestSearchFilter();
            }
        }

        public bool SearchQuestStates
        {
            get => _searchQuestStates;
            set
            {
                SetProperty(ref _searchQuestStates, value);
                ApplyQuestSearchFilter();
            }
        }

        public bool SearchQuestNames
        {
            get => _searchQuestNames;
            set
            {
                SetProperty(ref _searchQuestNames, value);
                ApplyQuestSearchFilter();
            }
        }

        public bool SearchQuestDescriptions
        {
            get => _searchQuestDescriptions;
            set
            {
                SetProperty(ref _searchQuestDescriptions, value);
                ApplyQuestSearchFilter();
            }
        }

        public KeyValuePair<int, BioQuest> SelectedQuest
        {
            get => _selectedQuest;
            set
            {
                _isUpdatingSelection = true;
                try
                {
                    SetProperty(ref _selectedQuest, value);
                    OnPropertyChanged(nameof(CanAddQuestGoal));
                    OnPropertyChanged(nameof(CanAddQuestPlotItem));
                    OnPropertyChanged(nameof(CanAddQuestTask));
                    OnPropertyChanged(nameof(CanRemoveQuest));
                    OnPropertyChanged(nameof(CanRemoveQuestGoal));
                    OnPropertyChanged(nameof(CanRemoveQuestPlotItem));
                    OnPropertyChanged(nameof(CanRemoveQuestTask));
                    OnPropertyChanged(nameof(CanMoveQuestTaskDown));
                    UpdateQuestTaskEvalFilters(refreshQuestNames: false);
                    CommandManager.InvalidateRequerySuggested();
                }
                finally
                {
                    _isUpdatingSelection = false;
                }
            }
        }

        public BioQuestGoal SelectedQuestGoal
        {
            get => _selectedQuestGoal;
            set
            {
                _isUpdatingSelection = true;
                try
                {
                    SetProperty(ref _selectedQuestGoal, value);
                    RefreshGoalText();
                    OnPropertyChanged(nameof(SelectedQuestGoalConditionalText));
                    OnPropertyChanged(nameof(SelectedQuestGoalStateText));
                    OnPropertyChanged(nameof(CanRemoveQuestGoal));
                    CommandManager.InvalidateRequerySuggested();
                }
                finally
                {
                    _isUpdatingSelection = false;
                }
            }
        }

        public string SelectedQuestGoalConditionalText => ResolvePlotConditionalLabel(SelectedQuestGoal?.Conditional ?? -1);

        public string SelectedQuestGoalStateText => ResolvePlotBoolLabel(SelectedQuestGoal?.State ?? -1);

        public BioQuestPlotItem SelectedQuestPlotItem
        {
            get => _selectedQuestPlotItem;
            set
            {
                _isUpdatingSelection = true;
                try
                {
                    SetProperty(ref _selectedQuestPlotItem, value);
                    RefreshPlotItemText();
                    OnPropertyChanged(nameof(SelectedQuestPlotItemConditionalText));
                    OnPropertyChanged(nameof(CanRemoveQuestPlotItem));
                }
                finally
                {
                    _isUpdatingSelection = false;
                }
            }
        }

        public string SelectedQuestPlotItemConditionalText => ResolvePlotConditionalLabel(SelectedQuestPlotItem?.Conditional ?? -1);

        public BioQuestTask SelectedQuestTask
        {
            get => _selectedQuestTask;
            set
            {
                _isUpdatingSelection = true;
                try
                {
                    SetProperty(ref _selectedQuestTask, value);
                    RefreshTaskText();
                    OnPropertyChanged(nameof(CanRemoveQuestTask));
                    OnPropertyChanged(nameof(CanMoveQuestTaskDown));
                    CommandManager.InvalidateRequerySuggested();
                }
                finally
                {
                    _isUpdatingSelection = false;
                }
            }
        }

        public void AddQuest()
        {
            if (Quests == null)
            {
                return;
            }

            int maxId = GetMaxQuestId();
            var dlg = new NewObjectDialog
            {
                ContentText = "New quest",
                ObjectId = maxId < int.MaxValue ? maxId + 1 : int.MaxValue
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0)
            {
                return;
            }

            if (Quests.Any(pair => pair.Key == dlg.ObjectId))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), $"Quest #{dlg.ObjectId} already exists.", "Plot Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AddQuest(dlg.ObjectId);
        }

        public void AddQuest(int id, BioQuest quest = null)
        {
            if (Quests == null)
            {
                Quests = InitCollection<KeyValuePair<int, BioQuest>>();
            }

            if (Quests.Any(pair => pair.Key == id))
            {
                return;
            }

            if (quest == null)
            {
                quest = new BioQuest();
            }

            quest.Goals = InitCollection(quest.Goals);
            quest.PlotItems = InitCollection(quest.PlotItems);
            quest.Tasks = InitCollection(quest.Tasks);
            foreach (var questTask in quest.Tasks)
            {
                questTask.PlotItemIndices = questTask.PlotItemIndices != null
                    ? InitCollection(questTask.PlotItemIndices)
                    : InitCollection<int>();
            }

            var questPair = new KeyValuePair<int, BioQuest>(id, quest);

            Quests.Add(questPair);

            RefreshTaskEvalQuestNames();
            ApplyQuestSearchFilter();
            SelectedQuest = questPair;
        }

        public void AddQuestGoal()
        {
            AddQuestGoal(null);
        }

        public void AddQuestGoal(BioQuestGoal questGoal)
        {
            if (Quests == null || SelectedQuest.Value == null)
            {
                return;
            }

            if (SelectedQuest.Value.Goals == null)
            {
                SelectedQuest.Value.Goals = InitCollection<BioQuestGoal>();
            }

            if (questGoal == null)
            {
                questGoal = new BioQuestGoal();
            }

            SelectedQuest.Value.Goals.Add(questGoal);

            SelectedQuestGoal = questGoal;
        }

        public void AddQuestPlotItem()
        {
            AddQuestPlotItem(null);
        }

        public void AddQuestPlotItem(BioQuestPlotItem questPlotItem)
        {
            if (Quests == null || SelectedQuest.Value == null)
            {
                return;
            }

            if (SelectedQuest.Value.PlotItems == null)
            {
                SelectedQuest.Value.PlotItems = InitCollection<BioQuestPlotItem>();
            }

            if (questPlotItem == null)
            {
                questPlotItem = new BioQuestPlotItem();
            }

            SelectedQuest.Value.PlotItems.Add(questPlotItem);

            SelectedQuestPlotItem = questPlotItem;
        }

        public void AddQuestTask()
        {
            AddQuestTask(null);
        }

        public void AddQuestTask(BioQuestTask questTask)
        {
            if (Quests == null || SelectedQuest.Value == null)
            {
                return;
            }

            if (SelectedQuest.Value.Tasks == null)
            {
                SelectedQuest.Value.Tasks = InitCollection<BioQuestTask>();
            }

            if (questTask == null)
            {
                questTask = new BioQuestTask();
            }

            questTask.PlotItemIndices = questTask.PlotItemIndices != null
                ? InitCollection(questTask.PlotItemIndices)
                : InitCollection<int>();

            SelectedQuest.Value.Tasks.Add(questTask);

            SelectedQuestTask = questTask;
        }

        public void AddQuestTaskPlotItemIndex()
        {
            if (Quests == null || SelectedQuest.Value == null || SelectedQuestTask == null)
            {
                return;
            }

            if (SelectedQuestTask.PlotItemIndices == null)
            {
                SelectedQuestTask.PlotItemIndices = InitCollection<int>();
            }

            int nextIdx = SelectedQuestTask.PlotItemIndices.Any() ? SelectedQuestTask.PlotItemIndices.Max(i => i) : -1;
            var dlg = new NewObjectDialog
            {
                ContentText = "New quest task plot item index",
                ObjectId = nextIdx < int.MaxValue ? nextIdx + 1 : int.MaxValue
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0)
            {
                return;
            }

            SelectedQuestTask.PlotItemIndices.Add(dlg.ObjectId);
        }

        public void CopyQuest()
        {
            if (Quests == null || SelectedQuest.Value == null)
            {
                return;
            }

            int maxId = GetMaxQuestId();
            var dlg = new CopyObjectDialog
            {
                ContentText = $"Copy quest #{SelectedQuest.Key}",
                ObjectId = maxId < int.MaxValue ? maxId + 1 : SelectedQuest.Key
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0 || SelectedQuest.Key == dlg.ObjectId)
            {
                return;
            }

            if (Quests.Any(pair => pair.Key == dlg.ObjectId))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), $"Quest #{dlg.ObjectId} already exists.", "Plot Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AddQuest(dlg.ObjectId, new BioQuest(SelectedQuest.Value));
        }

        public void CopyQuestGoal()
        {
            if (Quests == null || SelectedQuest.Value?.Goals == null || SelectedQuestGoal == null)
            {
                return;
            }

            AddQuestGoal(new BioQuestGoal(SelectedQuestGoal));
        }

        public void CopyQuestPlotItem()
        {
            if (Quests == null || SelectedQuest.Value?.PlotItems == null || SelectedQuestPlotItem == null)
            {
                return;
            }

            AddQuestPlotItem(new BioQuestPlotItem(SelectedQuestPlotItem));
        }

        public void CopyQuestTask()
        {
            if (Quests == null || SelectedQuest.Value?.Tasks == null || SelectedQuestTask == null)
            {
                return;
            }

            AddQuestTask(new BioQuestTask(SelectedQuestTask));
        }

        public void GoToQuest(KeyValuePair<int, BioQuest> quest)
        {
            if (quest.Value == null)
            {
                return;
            }

            if (!VisibleQuests.Contains(quest) && !string.IsNullOrWhiteSpace(QuestSearchText))
            {
                QuestSearchText = string.Empty;
            }

            SelectedQuest = quest;
            QuestsListBox.ScrollIntoView(SelectedQuest);
            QuestsListBox.Focus();
        }

        public void NotifyParentClosing()
        {
            _package = null;
            _tlkCache.Clear();
        }

        public bool TryFindQuestMap(IMEPackage pcc, out ExportEntry export, out int dataOffset)
        {
            export = null;
            dataOffset = -1;

            if (pcc == null)
            {
                return false;
            }

            export = pcc.Exports.FirstOrDefault(exp => exp.ClassName == "BioQuestMap");
            if (export == null)
            {
                return false;
            }

            dataOffset = export.propsEnd();

            return true;
        }

        public void Open(IMEPackage pcc)
        {
            _package = pcc;
            _tlkCache.Clear();

            if (pcc == null || !TryFindQuestMap(pcc, out ExportEntry export, out int dataOffset))
            {
                SetFromQuestMap(new BioQuestMap(), pcc?.Game ?? MEGame.Unknown);
                return;
            }

            using (var stream = new MemoryStream(export.Data))
            {
                stream.Seek(dataOffset, SeekOrigin.Begin);

                var questMap = BinaryBioQuestMap.Load(stream);

                SetFromQuestMap(questMap, pcc.Game);
            }
        }

        
        public BioQuestMap ToQuestMap()
        {
            var questMap = new BioQuestMap
            {
                BoolTaskEvals = BoolStateTaskListsControl.AllStateTaskLists.ToDictionary(pair => pair.Key, pair => pair.Value),
                FloatTaskEvals = FloatStateTaskListsControl.AllStateTaskLists.ToDictionary(pair => pair.Key, pair => pair.Value),
                IntTaskEvals = IntStateTaskListsControl.AllStateTaskLists.ToDictionary(pair => pair.Key, pair => pair.Value),
                Quests = Quests.ToDictionary(pair => pair.Key, pair => pair.Value)
            };

            return questMap;
        }

        public void ChangeQuestId()
        {
            if (Quests == null || SelectedQuest.Value == null)
            {
                return;
            }

            var dlg = new ChangeObjectIdDialog
            {
                ContentText = $"Change id of quest #{SelectedQuest.Key}",
                ObjectId = SelectedQuest.Key
            };
            SetDialogOwner(dlg);

            if (dlg.ShowDialog() != true || dlg.ObjectId < 0 || dlg.ObjectId == SelectedQuest.Key)
            {
                return;
            }

            if (Quests.Any(pair => pair.Key == dlg.ObjectId))
            {
                ThemedMessageBox.Show(Window.GetWindow(this), $"Quest #{dlg.ObjectId} already exists.", "Change Object Id", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int oldQuestId = SelectedQuest.Key;
            var quest = SelectedQuest.Value;

            Quests.Remove(SelectedQuest);

            RenameQuestTaskEvalLists(oldQuestId, dlg.ObjectId);
            AddQuest(dlg.ObjectId, quest);
        }

        public void RemoveQuest()
        {
            if (Quests == null || SelectedQuest.Value == null)
            {
                return;
            }

            int visibleIndex = VisibleQuests.IndexOf(SelectedQuest);

            if (!Quests.Remove(SelectedQuest))
            {
                return;
            }

            RefreshTaskEvalQuestNames();
            ApplyQuestSearchFilter();

            if (VisibleQuests.Count > 0)
            {
                int nextIndex = visibleIndex >= 0
                    ? Math.Clamp(visibleIndex - 1, 0, VisibleQuests.Count - 1)
                    : 0;
                SelectedQuest = VisibleQuests[nextIndex];
            }
            else
            {
                SelectedQuest = default;
            }
        }

        public void RemoveQuestGoal()
        {
            if (Quests == null || SelectedQuest.Value?.Goals == null || SelectedQuestGoal == null)
            {
                return;
            }

            var index = SelectedQuest.Value.Goals.IndexOf(SelectedQuestGoal);

            if (!SelectedQuest.Value.Goals.Remove(SelectedQuestGoal))
            {
                return;
            }

            if (SelectedQuest.Value.Goals.Any())
            {
                SelectedQuestGoal = index - 1 >= 0
                    ? SelectedQuest.Value.Goals[Math.Min(index - 1, SelectedQuest.Value.Goals.Count - 1)]
                    : SelectedQuest.Value.Goals.First();
            }
            else
            {
                SelectedQuestGoal = null;
            }

            UpdateSelectedQuestNameFromFirstGoal();
        }

        public void RemoveQuestPlotItem()
        {
            if (Quests == null || SelectedQuest.Value?.PlotItems == null || SelectedQuestPlotItem == null)
            {
                return;
            }

            var index = SelectedQuest.Value.PlotItems.IndexOf(SelectedQuestPlotItem);

            if (!SelectedQuest.Value.PlotItems.Remove(SelectedQuestPlotItem))
            {
                return;
            }

            if (SelectedQuest.Value.PlotItems.Any())
            {
                SelectedQuestPlotItem = index - 1 >= 0
                    ? SelectedQuest.Value.PlotItems[Math.Min(index - 1, SelectedQuest.Value.PlotItems.Count - 1)]
                    : SelectedQuest.Value.PlotItems.First();
            }
            else
            {
                SelectedQuestPlotItem = null;
            }
        }

        public void RemoveQuestTask()
        {
            if (Quests == null || SelectedQuest.Value?.Tasks == null || SelectedQuestTask == null)
            {
                return;
            }

            var index = SelectedQuest.Value.Tasks.IndexOf(SelectedQuestTask);

            if (!SelectedQuest.Value.Tasks.Remove(SelectedQuestTask))
            {
                return;
            }

            if (SelectedQuest.Value.Tasks.Any())
            {
                SelectedQuestTask = index - 1 >= 0
                    ? SelectedQuest.Value.Tasks[Math.Min(index - 1, SelectedQuest.Value.Tasks.Count - 1)]
                    : SelectedQuest.Value.Tasks.First();
            }
            else
            {
                SelectedQuestTask = null;
            }
        }

        public void RemoveQuestTaskPlotItemIndex(int index)
        {
            if (Quests == null || SelectedQuest.Value == null || SelectedQuestTask == null)
            {
                return;
            }

            if (SelectedQuestTask.PlotItemIndices == null)
            {
                return;
            }

            if (index < 0 || index >= SelectedQuestTask.PlotItemIndices.Count)
            {
                return;
            }

            SelectedQuestTask.PlotItemIndices.RemoveAt(index);
        }

        protected void SetFromQuestMap(BioQuestMap questMap, MEGame game)
        {
            if (questMap == null)
            {
                return;
            }

            _tlkCache.Clear();
            _currentGame = game;
            OnPropertyChanged(nameof(SelectedQuestGoalConditionalText));
            OnPropertyChanged(nameof(SelectedQuestPlotItemConditionalText));
            OnPropertyChanged(nameof(SelectedQuestGoalStateText));
            BoolStateTaskListsControl.CurrentGame = game;
            BoolStateTaskListsControl.StateTaskListSubtitleLookupType = "bool";
            FloatStateTaskListsControl.CurrentGame = game;
            FloatStateTaskListsControl.StateTaskListSubtitleLookupType = "float";
            IntStateTaskListsControl.CurrentGame = game;
            IntStateTaskListsControl.StateTaskListSubtitleLookupType = "int";

            BoolStateTaskListsControl.SetStateTaskLists(questMap.BoolTaskEvals.OrderBy(pair => pair.Key));
            FloatStateTaskListsControl.SetStateTaskLists(questMap.FloatTaskEvals.OrderBy(pair => pair.Key));
            IntStateTaskListsControl.SetStateTaskLists(questMap.IntTaskEvals.OrderBy(pair => pair.Key));

            var orderedQuests = new ObservableCollection<KeyValuePair<int, BioQuest>>();
            foreach (var quest in questMap.Quests.OrderBy(quest => quest.Key))
            {
                quest.Value.Goals = InitCollection(quest.Value.Goals);
                quest.Value.PlotItems = InitCollection(quest.Value.PlotItems);
                quest.Value.Tasks = InitCollection(quest.Value.Tasks);
                var name = ResolveTlk(quest.Value.QuestNameTlkId);
                if (!string.IsNullOrEmpty(name) && !name.Equals("No Data", StringComparison.OrdinalIgnoreCase))
                {
                    quest.Value.QuestName = name;
                }

                foreach (var questTask in quest.Value.Tasks)
                {
                    questTask.PlotItemIndices = InitCollection(questTask.PlotItemIndices);
                }

                foreach (var questGoal in quest.Value.Goals)
                {
                    questGoal.DescriptionText = ResolveTlk(questGoal.Description);
                }

                orderedQuests.Add(quest);
            }

            _selectedQuest = default;
            SelectedQuestGoal = null;
            SelectedQuestPlotItem = null;
            SelectedQuestTask = null;

            Quests = orderedQuests;
            RefreshTaskEvalQuestNames();
            UpdateQuestTaskEvalFilters(refreshQuestNames: false);
        }

        private void ApplyQuestSearchFilter()
        {
            if (Quests == null)
            {
                _visibleQuests.ClearEx();
                SelectedQuest = default;
                return;
            }

            if (string.IsNullOrWhiteSpace(QuestSearchText))
            {
                _visibleQuests.ReplaceAll(Quests);
            }
            else
            {
                string searchText = QuestSearchText.Trim();
                bool canMatchInt = IsNumericSearch(searchText);
                var filtered = new List<KeyValuePair<int, BioQuest>>();
                foreach (KeyValuePair<int, BioQuest> quest in Quests)
                {
                    if (QuestMatchesSearch(quest, searchText, canMatchInt))
                    {
                        filtered.Add(quest);
                    }
                }
                _visibleQuests.ReplaceAll(filtered);
            }

            if (SelectedQuest.Value != null
                && _visibleQuests.Any(quest => quest.Key == SelectedQuest.Key && ReferenceEquals(quest.Value, SelectedQuest.Value)))
            {
                return;
            }

            SelectedQuest = _visibleQuests.FirstOrDefault();
        }

        private bool QuestMatchesSearch(KeyValuePair<int, BioQuest> questPair, string searchText, bool canMatchInt)
        {
            BioQuest quest = questPair.Value;
            return (SearchQuestIds && canMatchInt && SearchTextMatches(questPair.Key, searchText))
                   || (SearchQuestNames && SearchTextMatches(quest?.QuestName, searchText))
                   || quest?.Goals.Any(goal => GoalMatchesSearch(goal, searchText, canMatchInt)) == true
                   || quest?.Tasks.Any(task => TaskMatchesSearch(task, searchText, canMatchInt)) == true
                   || quest?.PlotItems.Any(plotItem => PlotItemMatchesSearch(plotItem, searchText, canMatchInt)) == true;
        }

        private bool GoalMatchesSearch(BioQuestGoal goal, string searchText, bool canMatchInt)
        {
            return (SearchQuestNames && ((canMatchInt && SearchTextMatches(goal.Name, searchText))
                                         || SearchTextMatches(ResolveTlk(goal.Name), searchText)
                                         || SearchTextMatches(ResolvePlotBoolLabel(goal.State), searchText)))
                   || (SearchQuestDescriptions && ((canMatchInt && SearchTextMatches(goal.Description, searchText))
                                                  || SearchTextMatches(goal.DescriptionText, searchText)
                                                  || SearchTextMatches(ResolveTlk(goal.Description), searchText)))
                   || (SearchQuestStates && canMatchInt && SearchTextMatches(goal.State, searchText));
        }

        private bool TaskMatchesSearch(BioQuestTask task, string searchText, bool canMatchInt)
        {
            return (SearchQuestNames && ((canMatchInt && SearchTextMatches(task.Name, searchText))
                                         || SearchTextMatches(ResolveTlk(task.Name), searchText)))
                   || (SearchQuestDescriptions && ((canMatchInt && SearchTextMatches(task.Description, searchText))
                                                  || SearchTextMatches(ResolveTlk(task.Description), searchText)));
        }

        private bool PlotItemMatchesSearch(BioQuestPlotItem plotItem, string searchText, bool canMatchInt)
        {
            return (SearchQuestNames && ((canMatchInt && SearchTextMatches(plotItem.Name, searchText))
                                         || SearchTextMatches(ResolveTlk(plotItem.Name), searchText)
                                         || SearchTextMatches(ResolvePlotBoolLabel(plotItem.State), searchText)))
                   || (SearchQuestStates && canMatchInt && SearchTextMatches(plotItem.State, searchText));
        }

        private string ResolveTlk(int tlkId)
        {
            if (tlkId <= 0 || (_package == null && _currentGame == MEGame.Unknown))
            {
                return null;
            }

            if (_tlkCache.TryGetValue(tlkId, out string cached))
            {
                return cached;
            }

            string resolved = _package != null
                ? GlobalFindStrRefbyID(tlkId, _package)
                : GlobalFindStrRefbyID(tlkId, _currentGame);
            _tlkCache[tlkId] = resolved;
            return resolved;
        }

        private string ResolvePlotBoolLabel(int plotId)
        {
            if (plotId < 0 || _currentGame == MEGame.Unknown)
            {
                return null;
            }

            return PlotDatabases.TryGetUserBoolLabel(plotId, _currentGame, out string userLabel)
                ? userLabel
                : PlotDatabases.FindPlotBoolByID(plotId, _currentGame)?.Label;
        }

        private string ResolvePlotConditionalLabel(int conditionalId)
        {
            if (conditionalId < 0 || _currentGame == MEGame.Unknown)
            {
                return null;
            }

            return PlotDatabases.FindPlotConditionalPathByID(conditionalId, _currentGame);
        }

        private static bool IsNumericSearch(string searchText)
        {
            if (string.IsNullOrEmpty(searchText))
            {
                return false;
            }

            int start = searchText[0] == '-' ? 1 : 0;
            if (start == searchText.Length)
            {
                return false;
            }

            for (int i = start; i < searchText.Length; i++)
            {
                if (!char.IsAsciiDigit(searchText[i]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool SearchTextMatches(string value, string searchText)
        {
            return !string.IsNullOrWhiteSpace(value)
                   && value.Contains(searchText, StringComparison.OrdinalIgnoreCase)
                   && !value.Equals("No Data", StringComparison.OrdinalIgnoreCase);
        }

        private static bool SearchTextMatches(int value, string searchText)
        {
            Span<char> buffer = stackalloc char[16];
            return value.TryFormat(buffer, out int written)
                   && buffer[..written].Contains(searchText, StringComparison.OrdinalIgnoreCase);
        }

        private void RefreshGoalText()
        {
            if (SelectedQuestGoal == null)
            {
                txt_goalName.Text = txt_goalDesc.Text = string.Empty;
                return;
            }

            txt_goalName.Text = ResolveTlk(SelectedQuestGoal.Name) ?? string.Empty;
            txt_goalDesc.Text = ResolveTlk(SelectedQuestGoal.Description) ?? string.Empty;
            SelectedQuestGoal.DescriptionText = txt_goalDesc.Text;
        }

        private void RefreshTaskText()
        {
            if (SelectedQuestTask == null)
            {
                txt_taskName.Text = txt_taskDesc.Text = string.Empty;
                return;
            }

            txt_taskName.Text = ResolveTlk(SelectedQuestTask.Name) ?? string.Empty;
            txt_taskDesc.Text = ResolveTlk(SelectedQuestTask.Description) ?? string.Empty;
        }

        private void RefreshPlotItemText()
        {
            if (SelectedQuestPlotItem == null)
            {
                txt_PlotitmDesc.Text = string.Empty;
                return;
            }

            txt_PlotitmDesc.Text = ResolveTlk(SelectedQuestPlotItem.Name) ?? string.Empty;
        }

        private void UpdateSelectedQuestNameFromFirstGoal()
        {
            if (SelectedQuest.Value == null)
            {
                return;
            }

            string resolved = ResolveTlk(SelectedQuest.Value.QuestNameTlkId);
            string newName = !string.IsNullOrEmpty(resolved) && !resolved.Equals("No Data", StringComparison.OrdinalIgnoreCase)
                ? resolved
                : null;
            if (!string.Equals(SelectedQuest.Value.QuestName, newName, StringComparison.Ordinal))
            {
                SelectedQuest.Value.QuestName = newName;
                RefreshTaskEvalQuestNames();
            }
        }

        private void UpdateQuestTaskEvalFilters(bool refreshQuestNames = true)
        {
            if (refreshQuestNames)
            {
                RefreshTaskEvalQuestNames();
            }
            int? selectedQuestId = SelectedQuest.Value != null ? SelectedQuest.Key : null;
            BoolStateTaskListsControl.FilteredStateTaskListId = selectedQuestId;
            FloatStateTaskListsControl.FilteredStateTaskListId = selectedQuestId;
            IntStateTaskListsControl.FilteredStateTaskListId = selectedQuestId;
        }

        private void SetDialogOwner(Window dialog)
        {
            Window owner = Window.GetWindow(this);
            if (owner != null && owner.IsLoaded)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
        }

        private void RefreshTaskEvalQuestNames()
        {
            BoolStateTaskListsControl.SetQuestNames(Quests);
            FloatStateTaskListsControl.SetQuestNames(Quests);
            IntStateTaskListsControl.SetQuestNames(Quests);
        }

        private void RenameQuestTaskEvalLists(int oldQuestId, int newQuestId)
        {
            BoolStateTaskListsControl.UpdateStateTaskListId(oldQuestId, newQuestId);
            FloatStateTaskListsControl.UpdateStateTaskListId(oldQuestId, newQuestId);
            IntStateTaskListsControl.UpdateStateTaskListId(oldQuestId, newQuestId);
        }

        
        private static ObservableCollection<T> InitCollection<T>()
        {
            return new ObservableCollection<T>();
        }

        
        private static ObservableCollection<T> InitCollection<T>(IEnumerable<T> collection)
        {
            if (collection == null)
            {
                ThrowHelper.ThrowArgumentNullException(nameof(collection));
            }

            return new ObservableCollection<T>(collection);
        }

        private int GetMaxQuestId()
        {
            return Quests.Any() ? Quests.Max(page => page.Key) : -1;
        }

        private void ChangeQuestId_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            ChangeQuestId();
        }

        private void CopyQuest_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CopyQuest();
        }

        private void RemoveQuest_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveQuest();
        }

        private void AddQuestButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddQuest();
        }

        private void CopyQuestGoal_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CopyQuestGoal();
        }

        private void RemoveQuestGoal_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveQuestGoal();
        }

        private void AddQuestGoal_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddQuestGoal();
        }

        private void CopyQuestPlotItem_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CopyQuestPlotItem();
        }

        private void RemoveQuestPlotItem_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveQuestPlotItem();
        }

        private void AddQuestPlotItem_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddQuestPlotItem();
        }

        private void CopyQuestTask_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            CopyQuestTask();
        }

        private void RemoveQuestTask_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveQuestTask();
        }

        private void AddQuestTask_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddQuestTask();
        }

        private void AddQuestTaskPlotItemIndex_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            AddQuestTaskPlotItemIndex();
        }

        private void RemoveQuestTaskPlotItemIndex_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            RemoveQuestTaskPlotItemIndex(QuestTaskPlotItemIndicesListBox.SelectedIndex);
        }

        private void txt_ValueChanged(object sender, System.Windows.RoutedPropertyChangedEventArgs<object> e)
        {
            RefreshGoalText();
            RefreshTaskText();
            RefreshPlotItemText();

            if (_isUpdatingSelection)
            {
                return;
            }

            if (ReferenceEquals(sender, QuestGoalNameTlk))
            {
                UpdateSelectedQuestNameFromFirstGoal();
            }

            if (!string.IsNullOrWhiteSpace(QuestSearchText))
            {
                ApplyQuestSearchFilter();
            }
        }

        private void QuestSearchField_ValueChanged(object sender, System.Windows.RoutedPropertyChangedEventArgs<object> e)
        {
            OnPropertyChanged(nameof(SelectedQuestGoalStateText));
            if (!_isUpdatingSelection && !string.IsNullOrWhiteSpace(QuestSearchText))
            {
                ApplyQuestSearchFilter();
            }
        }

        private void QuestConditionalField_ValueChanged(object sender, System.Windows.RoutedPropertyChangedEventArgs<object> e)
        {
            OnPropertyChanged(nameof(SelectedQuestGoalConditionalText));
            OnPropertyChanged(nameof(SelectedQuestPlotItemConditionalText));
        }
    }
}
