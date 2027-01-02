using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// A ComboBox with watermark/placeholder text that respects theme settings.
    /// When <see cref="IsReadOnly"/> is false, typing directly into the box filters the dropdown items
    /// inline without requiring the user to open the dropdown first.
    /// </summary>
    public partial class WatermarkComboBox : UserControl
    {
        private bool _isUpdatingInternally;
        private bool _hasInlineFilter;
        private Predicate<object> _originalFilter;

        public WatermarkComboBox()
        {
            InitializeComponent();
            PART_ComboBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(PART_ComboBox_EditableTextChanged));
            ApplyReadOnlyMode();
        }

        #region Dependency Properties

        public static readonly DependencyProperty WatermarkProperty =
            DependencyProperty.Register(nameof(Watermark), typeof(string), typeof(WatermarkComboBox),
                new PropertyMetadata(string.Empty));

        public string Watermark
        {
            get => (string)GetValue(WatermarkProperty);
            set => SetValue(WatermarkProperty, value);
        }

        public static readonly DependencyProperty ItemsSourceProperty =
            DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(WatermarkComboBox),
                new PropertyMetadata(null));

        public IEnumerable ItemsSource
        {
            get => (IEnumerable)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        public static readonly DependencyProperty SelectedItemProperty =
            DependencyProperty.Register(nameof(SelectedItem), typeof(object), typeof(WatermarkComboBox),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public object SelectedItem
        {
            get => GetValue(SelectedItemProperty);
            set => SetValue(SelectedItemProperty, value);
        }

        public static readonly DependencyProperty SelectedIndexProperty =
            DependencyProperty.Register(nameof(SelectedIndex), typeof(int), typeof(WatermarkComboBox),
                new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public int SelectedIndex
        {
            get => (int)GetValue(SelectedIndexProperty);
            set => SetValue(SelectedIndexProperty, value);
        }

        public static readonly DependencyProperty IsTextSearchEnabledProperty =
            DependencyProperty.Register(nameof(IsTextSearchEnabled), typeof(bool), typeof(WatermarkComboBox),
                new PropertyMetadata(true, OnIsTextSearchEnabledChanged));

        public bool IsTextSearchEnabled
        {
            get => (bool)GetValue(IsTextSearchEnabledProperty);
            set => SetValue(IsTextSearchEnabledProperty, value);
        }

        public static readonly DependencyProperty IsReadOnlyProperty =
            DependencyProperty.Register(nameof(IsReadOnly), typeof(bool), typeof(WatermarkComboBox),
                new PropertyMetadata(true, OnIsReadOnlyChanged));

        public bool IsReadOnly
        {
            get => (bool)GetValue(IsReadOnlyProperty);
            set => SetValue(IsReadOnlyProperty, value);
        }

        public static new readonly DependencyProperty VerticalContentAlignmentProperty =
            DependencyProperty.Register(nameof(VerticalContentAlignment), typeof(VerticalAlignment), typeof(WatermarkComboBox),
                new PropertyMetadata(VerticalAlignment.Center));

        public new VerticalAlignment VerticalContentAlignment
        {
            get => (VerticalAlignment)GetValue(VerticalContentAlignmentProperty);
            set => SetValue(VerticalContentAlignmentProperty, value);
        }

        public static readonly DependencyProperty ItemsPanelProperty =
            DependencyProperty.Register(nameof(ItemsPanel), typeof(ItemsPanelTemplate), typeof(WatermarkComboBox),
                new PropertyMetadata(null, OnItemsPanelChanged));

        public ItemsPanelTemplate ItemsPanel
        {
            get => (ItemsPanelTemplate)GetValue(ItemsPanelProperty);
            set => SetValue(ItemsPanelProperty, value);
        }

        public static readonly DependencyProperty ItemTemplateProperty =
            DependencyProperty.Register(nameof(ItemTemplate), typeof(DataTemplate), typeof(WatermarkComboBox),
                new PropertyMetadata(null));

        public DataTemplate ItemTemplate
        {
            get => (DataTemplate)GetValue(ItemTemplateProperty);
            set => SetValue(ItemTemplateProperty, value);
        }

        public string Text
        {
            get => PART_ComboBox.Text;
            set
            {
                _isUpdatingInternally = true;
                try
                {
                    PART_ComboBox.Text = value ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        ClearInlineFilter();
                    }
                }
                finally
                {
                    _isUpdatingInternally = false;
                }
            }
        }

        public bool IsDropDownOpen
        {
            get => PART_ComboBox.IsDropDownOpen;
            set => PART_ComboBox.IsDropDownOpen = value;
        }

        private static void OnIsReadOnlyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WatermarkComboBox control)
            {
                control.ApplyReadOnlyMode();
            }
        }

        private static void OnIsTextSearchEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WatermarkComboBox control && control.IsReadOnly)
            {
                control.PART_ComboBox.IsTextSearchEnabled = (bool)e.NewValue;
            }
        }

        private static void OnItemsPanelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is WatermarkComboBox control && e.NewValue is ItemsPanelTemplate template)
            {
                control.PART_ComboBox.ItemsPanel = template;
            }
        }

        #endregion

        #region Events

        public new event KeyEventHandler KeyUp
        {
            add => PART_ComboBox.KeyUp += value;
            remove => PART_ComboBox.KeyUp -= value;
        }

        public new event KeyEventHandler KeyDown
        {
            add => PART_ComboBox.KeyDown += value;
            remove => PART_ComboBox.KeyDown -= value;
        }

        public event SelectionChangedEventHandler SelectionChanged
        {
            add => PART_ComboBox.SelectionChanged += value;
            remove => PART_ComboBox.SelectionChanged -= value;
        }

        #endregion

        #region Event Handlers

        private void PART_ComboBox_Loaded(object sender, RoutedEventArgs e)
        {
            // Apply ItemsPanel if set
            if (ItemsPanel != null)
            {
                PART_ComboBox.ItemsPanel = ItemsPanel;
            }

            ApplyReadOnlyMode();
        }

        private void PART_ComboBox_DropDownOpened(object sender, EventArgs e)
        {
            if (IsReadOnly || _isUpdatingInternally)
            {
                return;
            }

            if (_hasInlineFilter)
            {
                _isUpdatingInternally = true;
                try
                {
                    object selectedItem = PART_ComboBox.SelectedItem;
                    ClearInlineFilter();
                    if (selectedItem != null && !Equals(PART_ComboBox.SelectedItem, selectedItem))
                    {
                        PART_ComboBox.SelectedItem = selectedItem;
                    }
                }
                finally
                {
                    _isUpdatingInternally = false;
                }
            }

            TextBox editableTextBox = GetEditableTextBox();
            if (editableTextBox != null && !editableTextBox.IsKeyboardFocusWithin)
            {
                editableTextBox.Focus();
            }
        }

        private void PART_ComboBox_DropDownClosed(object sender, EventArgs e)
        {
            if (IsReadOnly)
            {
                return;
            }

            _isUpdatingInternally = true;
            try
            {
                object selectedItem = PART_ComboBox.SelectedItem;
                ClearInlineFilter();

                if (selectedItem != null && !Equals(PART_ComboBox.SelectedItem, selectedItem))
                {
                    PART_ComboBox.SelectedItem = selectedItem;
                }

                string expectedText = PART_ComboBox.SelectedItem != null
                    ? GetItemText(PART_ComboBox.SelectedItem)
                    : string.Empty;

                if (!string.Equals(PART_ComboBox.Text, expectedText, StringComparison.CurrentCulture))
                {
                    PART_ComboBox.Text = expectedText;
                }
            }
            finally
            {
                _isUpdatingInternally = false;
            }
        }

        private void PART_ComboBox_EditableTextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsReadOnly || _isUpdatingInternally)
            {
                return;
            }

            if (e.OriginalSource is not TextBox editableTextBox)
            {
                return;
            }

            string typedText = editableTextBox.Text ?? string.Empty;

            // Ignore TextChanged fired when WPF syncs the text box to the newly selected item.
            if (PART_ComboBox.SelectedItem != null
                && string.Equals(typedText, GetItemText(PART_ComboBox.SelectedItem), StringComparison.CurrentCulture))
            {
                return;
            }

            ApplyInlineSearch(editableTextBox, typedText);
        }

        private void PART_ComboBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (IsReadOnly)
            {
                return;
            }

            if (e.Key == Key.Return || e.Key == Key.Enter)
            {
                TextBox editableTextBox = GetEditableTextBox();
                string query = (editableTextBox?.Text ?? PART_ComboBox.Text ?? string.Empty).Trim();

                object match = null;
                if (!string.IsNullOrEmpty(query)
                    && (PART_ComboBox.SelectedItem == null
                        || !string.Equals(GetItemText(PART_ComboBox.SelectedItem), query, StringComparison.CurrentCulture)))
                {
                    match = FindBestMatch(query);
                }

                _isUpdatingInternally = true;
                try
                {
                    object preservedSelection = match ?? PART_ComboBox.SelectedItem;
                    ClearInlineFilter();
                    if (preservedSelection != null)
                    {
                        PART_ComboBox.SelectedItem = preservedSelection;
                        PART_ComboBox.Text = GetItemText(preservedSelection);
                    }
                }
                finally
                {
                    _isUpdatingInternally = false;
                }

                if (PART_ComboBox.IsDropDownOpen)
                {
                    PART_ComboBox.IsDropDownOpen = false;
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Escape && PART_ComboBox.IsDropDownOpen)
            {
                _isUpdatingInternally = true;
                try
                {
                    object selectedItem = PART_ComboBox.SelectedItem;
                    ClearInlineFilter();
                    if (selectedItem != null && !Equals(PART_ComboBox.SelectedItem, selectedItem))
                    {
                        PART_ComboBox.SelectedItem = selectedItem;
                    }
                    PART_ComboBox.Text = PART_ComboBox.SelectedItem != null
                        ? GetItemText(PART_ComboBox.SelectedItem)
                        : string.Empty;
                }
                finally
                {
                    _isUpdatingInternally = false;
                }

                PART_ComboBox.IsDropDownOpen = false;
                e.Handled = true;
            }
            else if (e.Key == Key.Down && !PART_ComboBox.IsDropDownOpen)
            {
                PART_ComboBox.IsDropDownOpen = true;
                e.Handled = true;
            }
        }

        #endregion

        #region Inline Search Helpers

        private void ApplyReadOnlyMode()
        {
            if (IsReadOnly)
            {
                PART_ComboBox.StaysOpenOnEdit = false;
                PART_ComboBox.IsTextSearchEnabled = IsTextSearchEnabled;
                PART_ComboBox.ClearValue(ComboBoxSearchBehavior.IsEnabledProperty);
                ClearInlineFilter();
            }
            else
            {
                // Disable WPF's prefix-only autocomplete and the popup's duplicate filter box
                // so the user can type directly into the combobox to filter items inline.
                PART_ComboBox.StaysOpenOnEdit = true;
                PART_ComboBox.IsTextSearchEnabled = false;
                ComboBoxSearchBehavior.SetIsEnabled(PART_ComboBox, false);
            }
        }

        private void ApplyInlineSearch(TextBox editableTextBox, string typedText)
        {
            int caretIndex = editableTextBox.CaretIndex;
            int selectionLength = editableTextBox.SelectionLength;

            _isUpdatingInternally = true;
            try
            {
                if (PART_ComboBox.SelectedItem != null)
                {
                    PART_ComboBox.SelectedItem = null;
                    if (!string.Equals(editableTextBox.Text, typedText, StringComparison.Ordinal))
                    {
                        editableTextBox.Text = typedText;
                    }
                }

                string query = typedText.Trim();
                if (string.IsNullOrEmpty(query))
                {
                    ClearInlineFilter();
                }
                else
                {
                    if (PART_ComboBox.Items.CanFilter)
                    {
                        if (!_hasInlineFilter)
                        {
                            _originalFilter = PART_ComboBox.Items.Filter;
                            _hasInlineFilter = true;
                        }

                        string[] terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        Predicate<object> originalFilter = _originalFilter;
                        PART_ComboBox.Items.Filter = item =>
                            (originalFilter?.Invoke(item) ?? true)
                            && MatchesAllTerms(GetItemText(item), terms);
                    }

                    if (!string.Equals(editableTextBox.Text, typedText, StringComparison.Ordinal))
                    {
                        editableTextBox.Text = typedText;
                    }

                    if (!PART_ComboBox.IsDropDownOpen)
                    {
                        PART_ComboBox.IsDropDownOpen = true;
                        // WPF's ComboBox.OnIsDropDownOpenChanged calls SelectAll() synchronously;
                        // restore the user's caret so continued typing appends instead of replacing.
                        if (!string.Equals(editableTextBox.Text, typedText, StringComparison.Ordinal))
                        {
                            editableTextBox.Text = typedText;
                        }
                    }
                }

                int clampedCaret = Math.Min(caretIndex, editableTextBox.Text.Length);
                editableTextBox.SelectionStart = clampedCaret;
                editableTextBox.SelectionLength = Math.Min(selectionLength, editableTextBox.Text.Length - clampedCaret);
            }
            finally
            {
                _isUpdatingInternally = false;
            }
        }

        private void ClearInlineFilter()
        {
            if (!_hasInlineFilter)
            {
                return;
            }

            if (PART_ComboBox.Items.CanFilter)
            {
                PART_ComboBox.Items.Filter = _originalFilter;
            }

            _hasInlineFilter = false;
            _originalFilter = null;
        }

        private object FindBestMatch(string query)
        {
            object firstMatch = null;
            foreach (object item in PART_ComboBox.Items)
            {
                firstMatch ??= item;
                if (string.Equals(GetItemText(item), query, StringComparison.CurrentCultureIgnoreCase))
                {
                    return item;
                }
            }

            return firstMatch;
        }

        private TextBox GetEditableTextBox() =>
            PART_ComboBox.Template?.FindName("PART_EditableTextBox", PART_ComboBox) as TextBox;

        private static string GetItemText(object item) =>
            item switch
            {
                null => string.Empty,
                string text => text,
                ComboBoxItem comboBoxItem => Convert.ToString(comboBoxItem.Content, CultureInfo.CurrentCulture) ?? string.Empty,
                _ => Convert.ToString(item, CultureInfo.CurrentCulture) ?? string.Empty
            };

        private static bool MatchesAllTerms(string candidate, IReadOnlyList<string> terms)
        {
            for (int i = 0; i < terms.Count; i++)
            {
                if (candidate.IndexOf(terms[i], StringComparison.CurrentCultureIgnoreCase) < 0)
                {
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region Methods

        public new void Focus()
        {
            if (!IsReadOnly)
            {
                TextBox editableTextBox = GetEditableTextBox();
                if (editableTextBox != null)
                {
                    editableTextBox.Focus();
                    return;
                }
            }

            PART_ComboBox.Focus();
        }

        #endregion
    }
}
