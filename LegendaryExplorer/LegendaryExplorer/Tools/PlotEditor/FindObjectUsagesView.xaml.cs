using System.Collections.Generic;
using System.Linq;
using Gammtek.Conduit.MassEffect3.SFXGame.StateEventMap;
using Gammtek.Conduit.MassEffect3.SFXGame.CodexMap;
using Gammtek.Conduit.MassEffect3.SFXGame.QuestMap;
using LegendaryExplorer.Misc;
using System.Windows.Data;
using System.Globalization;
using System;

namespace LegendaryExplorer.Tools.PlotEditor
{
	/// <summary>
	///     Interaction logic for FindObjectUsagesDialog.xaml
	/// </summary>
	public partial class FindObjectUsagesView : NotifyPropertyChangedControlBase
	{
		public FindObjectUsagesView()
		{
			InitializeComponent();
            UpdateSections();
        }

        int _searchTerm;
        public int SearchTerm
        {
            get => _searchTerm;

            set
            {
                if (SetProperty(ref _searchTerm, value))
                {
                    _hasValidSearchTerm = true;
                    _searchTermText = value.ToString();
                    OnPropertyChanged(nameof(SearchTermText));
                    UpdateSearch();
                }
            }
        }

        private bool _hasValidSearchTerm;
        private string _searchTermText = string.Empty;
        public string SearchTermText
        {
            get => _searchTermText;
            set
            {
                if (!SetProperty(ref _searchTermText, value ?? string.Empty))
                {
                    return;
                }

                if (int.TryParse(_searchTermText.Trim(), out int parsed))
                {
                    _hasValidSearchTerm = true;
                    if (_searchTerm != parsed)
                    {
                        _searchTerm = parsed;
                        OnPropertyChanged(nameof(SearchTerm));
                    }
                }
                else
                {
                    _hasValidSearchTerm = false;
                }

                UpdateSearch();
            }
        }

        string _typeToFind;
        public string TypeToFind
        {
            get => _typeToFind;
            set
            {
                SetProperty(ref _typeToFind, value);
                UpdateSections();
            }
        }

        private string[] _sections = new string[] { "State Events", "Quest Goals", "Plot Items", "Task Evals" };
        public string[] Sections
        {
            get => _sections;
            set { SetProperty(ref _sections, value); }
        }

        public PlotEditorWindow parentRef;

        /// <summary>
		///   Updates the available sections to search in based on <see cref="TypeToFind"/>.
		/// </summary>
        private void UpdateSections()
        {
            if (parentRef == null) return;
            switch(TypeToFind)
            {
                case "TLK String":
                    Sections = new string[] { "Codex Pages", "Codex Sections", "Quest Goals", "Plot Items", "Tasks" };
                    break;

                case "Quest":
                    Sections = new string[] { "Task Evals" };
                    break;

                case "Plot Bool":
                    Sections = new string[] { "State Events", "Quest Goals", "Plot Items", "Task Evals" };
                    break;

                case "Conditional":
                    Sections = new string[] { "Quest Goals", "Plot Items", "Task Evals" };
                    break;

                default:
                    Sections = new string[] { "State Events" };
                    break;
            }

            ObjectSectionCombo.SelectedIndex = 0;
            UpdateSearch();
        }

        public void RefreshSearch()
        {
            UpdateSearch();
        }

        private IEnumerable<KeyValuePair<int, BioStateEvent>> GetAllStateEvents()
        {
            var primary = parentRef?.StateEventMapControl?.StateEvents ?? Enumerable.Empty<KeyValuePair<int, BioStateEvent>>();
            var consequences = parentRef?.ConsequenceMapControl?.StateEvents ?? Enumerable.Empty<KeyValuePair<int, BioStateEvent>>();
            return primary.Concat(consequences);
        }

        private IEnumerable<KeyValuePair<int, BioStateTaskList>> GetAllTaskEvalLists()
        {
            if (parentRef?.QuestMapControl == null)
            {
                return Enumerable.Empty<KeyValuePair<int, BioStateTaskList>>();
            }

            return parentRef.QuestMapControl.BoolStateTaskListsControl.AllStateTaskLists
                .Concat(parentRef.QuestMapControl.FloatStateTaskListsControl.AllStateTaskLists)
                .Concat(parentRef.QuestMapControl.IntStateTaskListsControl.AllStateTaskLists);
        }

        /// <summary>
		///   Searches the plot file based on the selected object/section and updates the output ListBox.
		/// </summary>
        private void UpdateSearch()
        {
            if (SearchResults == null)
            {
                return;
            }

            if (parentRef == null || !_hasValidSearchTerm)
            {
                SearchResults.ItemsSource = null;
                return;
            }

            var quests = parentRef.QuestMapControl?.Quests ?? Enumerable.Empty<KeyValuePair<int, BioQuest>>();
            var codexPages = parentRef.CodexMapControl?.CodexPages ?? Enumerable.Empty<KeyValuePair<int, BioCodexPage>>();
            var codexSections = parentRef.CodexMapControl?.CodexSections ?? Enumerable.Empty<KeyValuePair<int, BioCodexSection>>();

            switch (TypeToFind)
            {
                case "Plot Bool":
                    int boolId = SearchTerm;
                    switch (ObjectSectionCombo.SelectedItem)
                    {
                        case "State Events":
                            SearchResults.ItemsSource = GetAllStateEvents().Where(x =>
                                x.Value.HasElements && x.Value.Elements.Any(y =>
                                   (y is BioStateEventElementBool b && b.GlobalBool == boolId)
                                || (y is BioStateEventElementSubstate s &&
                                        (s.GlobalBool == boolId
                                        || s.ParentIndex == boolId
                                        || (s.SiblingIndices != null && s.SiblingIndices.Contains(boolId))))
                                   )
                            ).ToList();
                            break;
                        case "Quest Goals":
                            SearchResults.ItemsSource = quests.Where(x =>
                                x.Value.Goals.Any(y => y.State == boolId)).ToList();
                            break;
                        case "Plot Items":
                            SearchResults.ItemsSource = quests.Where(x =>
                                x.Value.PlotItems.Any(y => y.State == boolId)).ToList();
                            break;
                        case "Task Evals":
                            SearchResults.ItemsSource = GetAllTaskEvalLists().Where(x =>
                                x.Value.TaskEvals.Any(y => y.State == boolId)).ToList();
                            break;
                        default:
                            SearchResults.ItemsSource = null;
                            break;
                    }
                    break;
                case "Plot Float":
                    int floatId = SearchTerm;
                    SearchResults.ItemsSource = GetAllStateEvents().Where(x =>
                        x.Value.HasElements && x.Value.Elements.Any(y =>
                            y is BioStateEventElementFloat f && f.GlobalFloat == floatId
                        )
                    ).ToList();
                    break;
                case "Plot Int":
                    int intId = SearchTerm;
                    SearchResults.ItemsSource = GetAllStateEvents()
                        .Where(x => x.Value.HasElements && x.Value.Elements.Any(y =>
                            y is BioStateEventElementInt i && i.GlobalInt == intId
                        )
                    ).ToList();
                    break;

                case "TLK String":
                    int stringId = SearchTerm;

                    switch (ObjectSectionCombo.SelectedItem)
                    {
                        case "Codex Pages":
                            SearchResults.ItemsSource = codexPages.Where(x => 
                                x.Value.Title == stringId || x.Value.Description == stringId).ToList();
                            break;
                        case "Codex Sections":
                            SearchResults.ItemsSource = codexSections.Where(x => 
                                x.Value.Title == stringId || x.Value.Description == stringId).ToList();
                            break;
                        case "Quest Goals":
                            SearchResults.ItemsSource = quests.Where(x => 
                                x.Value.Goals.Any(y => y.Description == stringId || y.Name == stringId)).ToList();
                            break;
                        case "Plot Items":
                            SearchResults.ItemsSource = quests.Where(x =>
                                x.Value.PlotItems.Any(y => y.Name == stringId)).ToList();
                            break;
                        case "Tasks":
                            SearchResults.ItemsSource = quests.Where(x =>
                                x.Value.Tasks.Any(y => y.Description == stringId || y.Name == stringId)).ToList();
                            break;

                        default:
                            SearchResults.ItemsSource = null;
                            break;
                    }

                    break;

                case "Conditional":
                    int conditionalId = SearchTerm;
                    switch (ObjectSectionCombo.SelectedItem)
                    {
                        case "Quest Goals":
                            SearchResults.ItemsSource = quests.Where(x =>
                                x.Value.Goals.Any(y => y.Conditional == conditionalId)).ToList();
                            break;
                        case "Plot Items":
                            SearchResults.ItemsSource = quests.Where(x =>
                                x.Value.PlotItems.Any(y => y.Conditional == conditionalId)).ToList();
                            break;
                        case "Task Evals":
                            SearchResults.ItemsSource = GetAllTaskEvalLists().Where(x =>
                                x.Value.TaskEvals.Any(y => y.Conditional == conditionalId)).ToList();
                            break;
                        default:
                            SearchResults.ItemsSource = null;
                            break;
                    }
                    break;

                case "Quest":
                    int questId = SearchTerm;
                    SearchResults.ItemsSource = GetAllTaskEvalLists().Where(x =>
                        x.Value.TaskEvals.Any(y => y.Quest == questId)).ToList();
                    break;

                default:
                    SearchResults.ItemsSource = null;
                    break;
            }
        }
        
        private void SearchResults_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (parentRef == null || SearchResults.SelectedIndex == -1)
            {
                return;
            }
            var selectedItem = SearchResults.SelectedItem;

            switch (selectedItem)
            {
                case KeyValuePair<int, BioStateEvent> stateEvent:
                    parentRef.GoToStateEvent(stateEvent);
                    break;
                case KeyValuePair<int, BioCodexPage> codexPage:
                    parentRef.MainTabControl.SelectedValue = parentRef.CodexMapControl;
                    parentRef.CodexMapControl.GoToCodexPage(codexPage);
                    break;
                case KeyValuePair<int, BioCodexSection> codexSection:
                    parentRef.MainTabControl.SelectedValue = parentRef.CodexMapControl;
                    parentRef.CodexMapControl.GoToCodexSection(codexSection);
                    break;
                case KeyValuePair<int, BioQuest> quest:
                    parentRef.MainTabControl.SelectedValue = parentRef.QuestMapControl;
                    parentRef.QuestMapControl.GoToQuest(quest);
                    break;
                case KeyValuePair<int, BioStateTaskList> taskList:
                    BioTaskEval firstEval = taskList.Value?.TaskEvals?.FirstOrDefault();
                    if (firstEval != null)
                    {
                        parentRef.GoToQuest(firstEval.Quest);
                    }
                    break;
                default: break;
            }
        }

        private void ObjectSectionCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            UpdateSearch();
        }
    }
}
