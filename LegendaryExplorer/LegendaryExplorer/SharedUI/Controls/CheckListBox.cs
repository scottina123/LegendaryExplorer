using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// An items control whose items are check boxes. An item is selected while it is checked; with <see cref="SelectedMemberPath"/> the check state
    /// is bound two-way to a bool property of each item. <see cref="SelectedItems"/> lists the checked items of the whole source collection (items a
    /// filter hides stay selected), and <see cref="ItemSelectionChanged"/> reports each item that is checked or unchecked, whether by a click, through
    /// <see cref="SelectedItems"/> or by the item's own property changing.
    /// </summary>
    /// <remarks>
    /// Selection is tracked per source item, not per container, so it is right before the items are ever shown (a closed drop-down) and whatever
    /// the view's filter. Containers only mirror it.
    /// </remarks>
    public abstract class CheckSelector : ItemsControl
    {
        private readonly Dictionary<object, ItemTracker> _trackers = new();
        //SelectedItems as of the last change this control made or saw, to tell what an outside edit changed
        private HashSet<object> _lastSelected = new();
        private INotifyCollectionChanged _observedSource;
        private bool _suppressEvents;
        private bool _updatingSelectedItems;
        private bool _updatingContainers;

        protected CheckSelector()
        {
            var selectedItems = new ObservableCollection<object>();
            selectedItems.CollectionChanged += SelectedItems_CollectionChanged;
            SelectedItems = selectedItems;
        }

        public static readonly DependencyProperty SelectedMemberPathProperty = DependencyProperty.Register(nameof(SelectedMemberPath), typeof(string),
            typeof(CheckSelector), new FrameworkPropertyMetadata(null, (d, _) => ((CheckSelector)d).RebuildTracking()));
        /// <summary>The path of a bool property on each item that holds its check state.</summary>
        public string SelectedMemberPath
        {
            get => (string)GetValue(SelectedMemberPathProperty);
            set => SetValue(SelectedMemberPathProperty, value);
        }

        /// <summary>The checked items. Adding or removing items here checks or unchecks them.</summary>
        public IList SelectedItems { get; }

        public event EventHandler<ItemSelectionChangedEventArgs> ItemSelectionChanged;

        /// <summary>Checks every item.</summary>
        public void SelectAll() => SetAllSelected(true);

        /// <summary>Unchecks every item.</summary>
        public void UnSelectAll() => SetAllSelected(false);

        /// <summary>Every item, ignoring any filter on the view.</summary>
        protected IEnumerable<object> AllItems => (ItemsSource ?? Items.SourceCollection)?.Cast<object>() ?? Enumerable.Empty<object>();

        public bool IsItemSelected(object item) => _trackers.TryGetValue(item, out ItemTracker tracker) ? tracker.IsSelected : SelectedItems.Contains(item);

        /// <summary>Checks or unchecks one item, raising <see cref="ItemSelectionChanged"/> if that changes it.</summary>
        public void SetItemSelected(object item, bool isSelected)
        {
            if (_trackers.TryGetValue(item, out ItemTracker tracker))
            {
                //SetCurrentValue keeps the binding, so the item's property is written and the tracker reports the change
                tracker.SetCurrentValue(ItemTracker.IsSelectedProperty, isSelected);
                return;
            }
            if (SelectedItems.Contains(item) == isSelected)
            {
                return;
            }
            OnItemSelectionChanged(item, isSelected);
        }

        private void SetAllSelected(bool isSelected)
        {
            foreach (object item in AllItems.ToList())
            {
                SetItemSelected(item, isSelected);
            }
        }

        protected override void OnItemsSourceChanged(IEnumerable oldValue, IEnumerable newValue)
        {
            base.OnItemsSourceChanged(oldValue, newValue);
            RebuildTracking();
        }

        protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
        {
            base.OnItemsChanged(e);
            //items placed directly in Items (no ItemsSource); a filtered ItemsSource view raises Reset here, which changes nothing
            if (ItemsSource == null)
            {
                SyncTrackingWithItems();
            }
        }

        private void Source_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e) => SyncTrackingWithItems();

        private void RebuildTracking()
        {
            if (_observedSource != null)
            {
                _observedSource.CollectionChanged -= Source_CollectionChanged;
                _observedSource = null;
            }
            if (ItemsSource is INotifyCollectionChanged observable)
            {
                observable.CollectionChanged += Source_CollectionChanged;
                _observedSource = observable;
            }
            foreach (ItemTracker tracker in _trackers.Values)
            {
                BindingOperations.ClearBinding(tracker, ItemTracker.IsSelectedProperty);
            }
            _trackers.Clear();
            SyncTrackingWithItems();
        }

        //Adds trackers for new items and drops removed ones; the initial state of a new item is taken silently, as the toolkit's did
        private void SyncTrackingWithItems()
        {
            var current = new HashSet<object>(AllItems.Where(i => i != null));
            _suppressEvents = true;
            try
            {
                foreach (object stale in _trackers.Keys.Where(k => !current.Contains(k)).ToList())
                {
                    BindingOperations.ClearBinding(_trackers[stale], ItemTracker.IsSelectedProperty);
                    _trackers.Remove(stale);
                }
                foreach (object removed in SelectedItems.Cast<object>().Where(i => !current.Contains(i)).ToList())
                {
                    SetSelectedItemsMembership(removed, false);
                }
                string path = SelectedMemberPath;
                if (!string.IsNullOrEmpty(path))
                {
                    foreach (object item in current)
                    {
                        if (_trackers.ContainsKey(item)) continue;
                        var tracker = new ItemTracker(this, item);
                        _trackers[item] = tracker;
                        BindingOperations.SetBinding(tracker, ItemTracker.IsSelectedProperty, new Binding(path) { Source = item, Mode = BindingMode.TwoWay });
                        SetSelectedItemsMembership(item, tracker.IsSelected);
                        UpdateContainer(item, tracker.IsSelected);
                    }
                }
            }
            finally
            {
                _suppressEvents = false;
            }
            OnSelectionTextChanged();
        }

        internal void OnItemSelectionChanged(object item, bool isSelected)
        {
            SetSelectedItemsMembership(item, isSelected);
            UpdateContainer(item, isSelected);
            OnSelectionTextChanged();
            if (!_suppressEvents)
            {
                ItemSelectionChanged?.Invoke(this, new ItemSelectionChangedEventArgs(item, isSelected));
            }
        }

        private void SetSelectedItemsMembership(object item, bool isSelected)
        {
            _updatingSelectedItems = true;
            try
            {
                bool contains = SelectedItems.Contains(item);
                if (isSelected && !contains)
                {
                    SelectedItems.Add(item);
                }
                else if (!isSelected && contains)
                {
                    SelectedItems.Remove(item);
                }
            }
            finally
            {
                _updatingSelectedItems = false;
            }
            if (isSelected) _lastSelected.Add(item);
            else _lastSelected.Remove(item);
        }

        private void UpdateContainer(object item, bool isSelected)
        {
            if (ItemContainerGenerator.ContainerFromItem(item) is CheckSelectorItem container && container.IsSelected != isSelected)
            {
                _updatingContainers = true;
                try
                {
                    container.IsSelected = isSelected;
                }
                finally
                {
                    _updatingContainers = false;
                }
            }
        }

        //a caller edited SelectedItems: check or uncheck the items to match (raising ItemSelectionChanged and writing SelectedMemberPath)
        private void SelectedItems_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (_updatingSelectedItems)
            {
                return;
            }
            var wanted = new HashSet<object>(SelectedItems.Cast<object>());
            HashSet<object> previous = _lastSelected;
            _lastSelected = new HashSet<object>(wanted);
            foreach (object item in AllItems.ToList())
            {
                bool isSelected = wanted.Contains(item);
                if (_trackers.TryGetValue(item, out ItemTracker tracker))
                {
                    if (tracker.IsSelected != isSelected)
                    {
                        tracker.SetCurrentValue(ItemTracker.IsSelectedProperty, isSelected);
                    }
                }
                else if (previous.Contains(item) != isSelected)
                {
                    UpdateContainer(item, isSelected);
                    if (!_suppressEvents)
                    {
                        ItemSelectionChanged?.Invoke(this, new ItemSelectionChangedEventArgs(item, isSelected));
                    }
                }
            }
            OnSelectionTextChanged();
        }

        protected override bool IsItemItsOwnContainerOverride(object item) => item is CheckSelectorItem;

        protected override DependencyObject GetContainerForItemOverride() => new CheckSelectorItem();

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var container = (CheckSelectorItem)element;
            _updatingContainers = true;
            try
            {
                container.IsSelected = IsItemSelected(item);
            }
            finally
            {
                _updatingContainers = false;
            }
            container.Owner = this;
        }

        protected override void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            ((CheckSelectorItem)element).Owner = null;
            base.ClearContainerForItemOverride(element, item);
        }

        //the user clicked a check box
        internal void OnContainerSelectionChanged(CheckSelectorItem container, bool isSelected)
        {
            if (_updatingContainers)
            {
                return;
            }
            object item = ItemContainerGenerator.ItemFromContainer(container);
            if (item == DependencyProperty.UnsetValue)
            {
                return;
            }
            SetItemSelected(item, isSelected);
        }

        protected virtual void OnSelectionTextChanged()
        {
        }

        /// <summary>Holds one item's check state, bound two-way to its <see cref="SelectedMemberPath"/>.</summary>
        private sealed class ItemTracker : DependencyObject
        {
            private readonly CheckSelector _owner;
            private readonly object _item;

            public ItemTracker(CheckSelector owner, object item)
            {
                _owner = owner;
                _item = item;
            }

            public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(ItemTracker),
                new PropertyMetadata(false, (d, e) =>
                {
                    var tracker = (ItemTracker)d;
                    tracker._owner.OnItemSelectionChanged(tracker._item, (bool)e.NewValue);
                }));

            public bool IsSelected => (bool)GetValue(IsSelectedProperty);
        }
    }

    /// <summary>The container of one <see cref="CheckSelector"/> item: a check box showing the item.</summary>
    public class CheckSelectorItem : ContentControl
    {
        static CheckSelectorItem()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CheckSelectorItem), new FrameworkPropertyMetadata(typeof(CheckSelectorItem)));
            FocusableProperty.OverrideMetadata(typeof(CheckSelectorItem), new FrameworkPropertyMetadata(false));
        }

        internal CheckSelector Owner { get; set; }

        public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(CheckSelectorItem),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((CheckSelectorItem)d).Owner?.OnContainerSelectionChanged((CheckSelectorItem)d, (bool)e.NewValue)));
        public bool IsSelected
        {
            get => (bool)GetValue(IsSelectedProperty);
            set => SetValue(IsSelectedProperty, value);
        }
    }

    /// <summary>A bordered, scrolling list of check boxes.</summary>
    public class CheckListBox : CheckSelector
    {
        static CheckListBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CheckListBox), new FrameworkPropertyMetadata(typeof(CheckListBox)));
        }
    }

    /// <summary>
    /// A drop-down list of check boxes. The closed box shows the checked items joined by <see cref="Delimiter"/>. Its popup is PART_Popup, which
    /// <see cref="ComboBoxSearchBehavior"/> adds its filter box to.
    /// </summary>
    [TemplatePart(Name = PART_Popup, Type = typeof(Popup))]
    public class CheckComboBox : CheckSelector
    {
        public const string PART_Popup = "PART_Popup";

        static CheckComboBox()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(CheckComboBox), new FrameworkPropertyMetadata(typeof(CheckComboBox)));
        }

        public static readonly DependencyProperty DelimiterProperty = DependencyProperty.Register(nameof(Delimiter), typeof(string), typeof(CheckComboBox),
            new FrameworkPropertyMetadata(",", (d, _) => ((CheckComboBox)d).OnSelectionTextChanged()));
        public string Delimiter
        {
            get => (string)GetValue(DelimiterProperty);
            set => SetValue(DelimiterProperty, value);
        }

        public static readonly DependencyProperty IsEditableProperty = DependencyProperty.Register(nameof(IsEditable), typeof(bool), typeof(CheckComboBox),
            new FrameworkPropertyMetadata(false));
        /// <summary>Kept for compatibility: the summary text is never typed into.</summary>
        public bool IsEditable
        {
            get => (bool)GetValue(IsEditableProperty);
            set => SetValue(IsEditableProperty, value);
        }

        private static readonly DependencyPropertyKey TextPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Text), typeof(string), typeof(CheckComboBox),
            new FrameworkPropertyMetadata(string.Empty));
        public static readonly DependencyProperty TextProperty = TextPropertyKey.DependencyProperty;
        /// <summary>The checked items' display text, joined by <see cref="Delimiter"/>.</summary>
        public string Text => (string)GetValue(TextProperty);

        public static readonly DependencyProperty IsDropDownOpenProperty = DependencyProperty.Register(nameof(IsDropDownOpen), typeof(bool),
            typeof(CheckComboBox), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((CheckComboBox)d).OnIsDropDownOpenChanged((bool)e.NewValue)));
        public bool IsDropDownOpen
        {
            get => (bool)GetValue(IsDropDownOpenProperty);
            set => SetValue(IsDropDownOpenProperty, value);
        }

        public static readonly DependencyProperty MaxDropDownHeightProperty = DependencyProperty.Register(nameof(MaxDropDownHeight), typeof(double),
            typeof(CheckComboBox), new FrameworkPropertyMetadata(SystemParameters.PrimaryScreenHeight / 3.0));
        public double MaxDropDownHeight
        {
            get => (double)GetValue(MaxDropDownHeightProperty);
            set => SetValue(MaxDropDownHeightProperty, value);
        }

        public event EventHandler Opened;
        public event EventHandler Closed;

        private void OnIsDropDownOpenChanged(bool isOpen)
        {
            if (isOpen)
            {
                Opened?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Closed?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            if (IsDropDownOpen && e.Key == Key.Escape)
            {
                SetCurrentValue(IsDropDownOpenProperty, false);
                e.Handled = true;
            }
            else if (!IsDropDownOpen && (e.Key == Key.F4 || (e.Key is Key.Down && Keyboard.Modifiers == ModifierKeys.Alt)))
            {
                SetCurrentValue(IsDropDownOpenProperty, true);
                e.Handled = true;
            }
        }

        protected override void OnSelectionTextChanged()
        {
            string path = DisplayMemberPath;
            var texts = AllItems.Where(IsItemSelected).Select(item => DisplayText(item, path));
            SetValue(TextPropertyKey, string.Join(Delimiter ?? string.Empty, texts));
        }

        private static string DisplayText(object item, string path)
        {
            if (item == null) return string.Empty;
            if (string.IsNullOrEmpty(path)) return item.ToString();
            object value = item;
            foreach (string member in path.Split('.'))
            {
                value = value?.GetType().GetProperty(member)?.GetValue(value);
            }
            return value?.ToString() ?? string.Empty;
        }
    }
}
