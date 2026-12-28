using System;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Misc;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// UI toolbox for selecting a uclass
    /// </summary>
    public partial class ClassToolBox : NotifyPropertyChangedControlBase
    {
        public ObservableCollectionExtended<ClassInfo> Classes { get; set; } = new();

        private ClassInfo _selectedItem;

        public ClassInfo SelectedItem
        {
            get => _selectedItem;
            set => SetProperty(ref _selectedItem, value);
        }

        private MEGame _game = MEGame.Unknown;

        public MEGame Game
        {
            get => _game;
            set
            {
                if (SetProperty(ref _game, value))
                {
                    RefreshFilteredList();
                }
            }
        }

        public Action<ClassInfo> DoubleClickCallback;
        public Action<ClassInfo> ShiftClickCallback;

        public bool IsSearchVisible
        {
            get => searchBox.Visibility == Visibility.Visible;
            set => searchBox.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        public ClassToolBox()
        {
            DataContext = this;
            InitializeComponent();
            Classes.CollectionChanged += ClassCollection_Changed;
        }

        private void classInfo_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ClassInfo info })
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    ShiftClickCallback?.Invoke(info);
                }
                else if (e.ButtonState == MouseButtonState.Pressed && e.ClickCount == 2)
                {
                    DoubleClickCallback?.Invoke(info);
                }
            }
        }

        private bool MatchesSearch(ClassInfo classInfo, string searchText)
        {
            if (string.IsNullOrEmpty(searchText))
            {
                return true;
            }

            if (classInfo.ClassName.Contains(searchText, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string subtitle = SequenceObjectHelp.GetSubtitleForItem(classInfo, Game);
            if (subtitle?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }

            string description = SequenceObjectHelp.GetFullDescriptionForItem(classInfo, Game);
            return description?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true;
        }

        private void RefreshFilteredList()
        {
            if (listView == null)
            {
                return;
            }

            string query = searchBox?.Text ?? "";
            listView.ItemsSource = Classes.Where(classInfo => MatchesSearch(classInfo, query)).ToList();
        }

        private void SearchBox_OnTextChanged(SearchBox sender, string newText)
        {
            listView.ItemsSource = Classes.Where(classInfo => MatchesSearch(classInfo, newText)).ToList();
        }

        private void ClassCollection_Changed(object sender,
            NotifyCollectionChangedEventArgs notifyCollectionChangedEventArgs)
        {
            RefreshFilteredList();
        }
    }
}
