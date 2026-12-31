using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using LegendaryExplorer.Misc;
using LegendaryExplorer.UserControls.ExportLoaderControls;

namespace LegendaryExplorer.Dialogs;

public partial class LightGuidPickerDialog : NotifyPropertyChangedWindowBase
{
    public sealed class LightChoiceItem : NotifyPropertyChangedBase
    {
        public LightGuidEntry Entry { get; }
        public Guid EffectiveGuid { get; }
        public string ExportDisplayString => Entry.ExportDisplayString;
        public bool IsAlreadyPresent { get; }
        public bool IsCurrentSelection { get; }
        public bool CanSelect { get; }
        public string StatusBadge { get; }
        public string ItemToolTip { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (!CanSelect && value)
                {
                    return;
                }
                SetProperty(ref _isSelected, value);
            }
        }

        public LightChoiceItem(
            LightGuidEntry entry,
            bool preferLightmapGuid,
            bool isAlreadyPresent,
            bool isCurrentSelection,
            bool allowMultipleSelection)
        {
            Entry = entry;
            EffectiveGuid = entry.GetEffectiveGuid(preferLightmapGuid);
            IsAlreadyPresent = isAlreadyPresent;
            IsCurrentSelection = isCurrentSelection;
            CanSelect = !allowMultipleSelection || !isAlreadyPresent;
            StatusBadge = isCurrentSelection
                ? $"{entry.ClassName} (current)"
                : isAlreadyPresent
                    ? $"{entry.ClassName} (already in list)"
                    : entry.ClassName;
            string guidLabel = preferLightmapGuid && entry.LightmapGuid != Guid.Empty ? "LightmapGuid" : "LightGuid";
            ItemToolTip = $"{entry.ExportDisplayString}\nClass: {entry.ClassName}\n{guidLabel}: {EffectiveGuid}";
        }

        public bool MatchesTokens(string[] tokens)
        {
            string guidText = EffectiveGuid.ToString();
            foreach (string token in tokens)
            {
                if (!ExportDisplayString.Contains(token, StringComparison.OrdinalIgnoreCase)
                    && !Entry.ClassName.Contains(token, StringComparison.OrdinalIgnoreCase)
                    && !guidText.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }
    }

    private readonly List<LightChoiceItem> _allItems;
    private readonly string _propertyName;
    private string[] _filterTokens = [];

    public bool IsMultiSelect { get; }
    public bool IsSingleSelect => !IsMultiSelect;
    public string PromptText { get; }
    public ICollectionView LightsView { get; }

    private string _filterText = string.Empty;
    public string FilterText
    {
        get => _filterText;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _filterText, normalized))
            {
                _filterTokens = normalized.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                LightsView.Refresh();
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    private LightChoiceItem _singleSelectedItem;
    public LightChoiceItem SingleSelectedItem
    {
        get => _singleSelectedItem;
        set
        {
            if (SetProperty(ref _singleSelectedItem, value))
            {
                OnPropertyChanged(nameof(CanConfirm));
                OnPropertyChanged(nameof(ConfirmButtonText));
            }
        }
    }

    public int SelectedCount => IsMultiSelect
        ? _allItems.Count(item => item.IsSelected)
        : SingleSelectedItem is not null ? 1 : 0;

    public bool CanConfirm => SelectedCount > 0;

    public string ConfirmButtonText => IsMultiSelect
        ? SelectedCount > 0 ? $"Add Selected ({SelectedCount})" : "Add Selected"
        : "Choose Light";

    public string StatusText
    {
        get
        {
            int visibleCount = LightsView.Cast<object>().Count();
            int alreadyPresentCount = _allItems.Count(item => item.IsAlreadyPresent);
            if (IsMultiSelect)
            {
                string existingSuffix = alreadyPresentCount > 0 ? $" ({alreadyPresentCount} already in {_propertyName})" : "";
                return $"Showing {visibleCount} of {_allItems.Count} lights{existingSuffix} — {SelectedCount} selected";
            }

            return $"Showing {visibleCount} of {_allItems.Count} lights in this package";
        }
    }

    public IReadOnlyList<LightGuidEntry> SelectedLights { get; private set; } = [];
    public LightGuidEntry SelectedLight => SelectedLights.Count > 0 ? SelectedLights[0] : null;

    public LightGuidPickerDialog(
        IEnumerable<LightGuidEntry> lights,
        string propertyName,
        bool preferLightmapGuid,
        bool allowMultipleSelection,
        Window owner,
        ISet<Guid> existingGuids = null,
        int? currentLightUIndex = null)
    {
        _propertyName = string.IsNullOrWhiteSpace(propertyName) ? "IrrelevantLights" : propertyName;
        IsMultiSelect = allowMultipleSelection;
        PromptText = allowMultipleSelection
            ? $"Select one or more lights from this package to add their GUIDs to {_propertyName}:"
            : $"Choose a light from this package to assign its GUID to this {_propertyName} entry:";

        _allItems = lights
            .Select(entry =>
            {
                Guid effectiveGuid = entry.GetEffectiveGuid(preferLightmapGuid);
                bool isCurrent = !allowMultipleSelection && currentLightUIndex.HasValue && entry.UIndex == currentLightUIndex.Value;
                bool isAlreadyPresent = existingGuids is not null && effectiveGuid != Guid.Empty && existingGuids.Contains(effectiveGuid);
                var item = new LightChoiceItem(entry, preferLightmapGuid, isAlreadyPresent, isCurrent, allowMultipleSelection);
                item.PropertyChanged += ChoiceItem_PropertyChanged;
                return item;
            })
            .ToList();

        LightsView = CollectionViewSource.GetDefaultView(_allItems);
        LightsView.Filter = item => item is LightChoiceItem choice && (_filterTokens.Length == 0 || choice.MatchesTokens(_filterTokens));

        if (!allowMultipleSelection && currentLightUIndex.HasValue)
        {
            _singleSelectedItem = _allItems.FirstOrDefault(item => item.Entry.UIndex == currentLightUIndex.Value);
        }

        DataContext = this;
        InitializeComponent();

        Title = allowMultipleSelection
            ? $"Add Lights to {_propertyName}"
            : $"Choose Light for {_propertyName}";

        if (owner is not null)
        {
            Owner = owner;
        }
    }

    private void ChoiceItem_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LightChoiceItem.IsSelected))
        {
            OnPropertyChanged(nameof(SelectedCount));
            OnPropertyChanged(nameof(CanConfirm));
            OnPropertyChanged(nameof(ConfirmButtonText));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        FilterTextBox.Focus();
        if (IsSingleSelect && SingleSelectedItem is not null)
        {
            SingleSelectListBox.ScrollIntoView(SingleSelectedItem);
        }
    }

    private void FilterTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(FilterText))
        {
            FilterText = string.Empty;
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            if (IsMultiSelect)
            {
                MultiSelectListBox.Focus();
            }
            else
            {
                SingleSelectListBox.Focus();
                if (SingleSelectedItem is null && LightsView.Cast<LightChoiceItem>().FirstOrDefault() is { } first)
                {
                    SingleSelectedItem = first;
                }
            }
            e.Handled = true;
        }
    }

    private void SelectVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (LightChoiceItem item in LightsView.OfType<LightChoiceItem>())
        {
            if (item.CanSelect)
            {
                item.IsSelected = true;
            }
        }
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (LightChoiceItem item in _allItems)
        {
            item.IsSelected = false;
        }
    }

    private void SingleSelectListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SingleSelectedItem is not null)
        {
            ConfirmSelection();
        }
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        ConfirmSelection();
    }

    private void ConfirmSelection()
    {
        if (IsMultiSelect)
        {
            List<LightGuidEntry> chosen = _allItems
                .Where(item => item.IsSelected && item.CanSelect)
                .Select(item => item.Entry)
                .ToList();
            if (chosen.Count == 0)
            {
                return;
            }
            SelectedLights = chosen;
        }
        else
        {
            if (SingleSelectedItem is null)
            {
                return;
            }
            SelectedLights = [SingleSelectedItem.Entry];
        }

        DialogResult = true;
        Close();
    }
}
