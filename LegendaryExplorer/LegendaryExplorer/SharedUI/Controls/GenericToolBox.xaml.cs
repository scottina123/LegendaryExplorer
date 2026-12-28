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
    /// Toolbox that takes generic objects. Uses their .ToString() method for representation. Do not pass null items into this!
    /// </summary>
    public partial class GenericToolBox : NotifyPropertyChangedControlBase
    {
        public ObservableCollectionExtended<object> Items { get; set; } = new();

        private object _selectedItem;

        public object SelectedItem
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

        public Action<object> DoubleClickCallback;
        public Action<object> ShiftClickCallback;

        public bool IsSearchVisible
        {
            get => searchBox.Visibility == Visibility.Visible;
            set => searchBox.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }

        public GenericToolBox()
        {
            DataContext = this;
            InitializeComponent();
            Items.CollectionChanged += ItemsCollection_Changed;
        }

        private bool MatchesSearch(object obj, string searchText)
        {
            if (string.IsNullOrEmpty(searchText))
            {
                return true;
            }

            if (obj?.ToString()?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }

            string subtitle = SequenceObjectHelp.GetSubtitleForItem(obj, Game);
            if (subtitle?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }

            string description = SequenceObjectHelp.GetFullDescriptionForItem(obj, Game);
            return description?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true;
        }

        private void RefreshFilteredList()
        {
            if (listView == null)
            {
                return;
            }

            string query = searchBox?.Text ?? "";
            listView.ItemsSource = Items.Where(obj => MatchesSearch(obj, query)).ToList();
        }

        private void SearchBox_OnTextChanged(SearchBox sender, string newText)
        {
            listView.ItemsSource = Items.Where(obj => MatchesSearch(obj, newText)).ToList();
        }

        private void ItemsCollection_Changed(object sender, NotifyCollectionChangedEventArgs notifyCollectionChangedEventArgs)
        {
            RefreshFilteredList();
        }

        private void item_Mousedown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: object obj })
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    ShiftClickCallback?.Invoke(obj);
                }
                else if (e.ButtonState == MouseButtonState.Pressed && e.ClickCount == 2)
                {
                    DoubleClickCallback?.Invoke(obj);
                }
            }
        }
    }
}
