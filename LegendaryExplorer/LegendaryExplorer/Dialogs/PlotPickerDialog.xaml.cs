using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using BinaryPack;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.PlotDatabase;
using LegendaryExplorerCore.PlotDatabase.Databases;
using LegendaryExplorerCore.PlotDatabase.PlotElements;

namespace LegendaryExplorer.Dialogs
{
    public sealed class PlotPickerEntry : NotifyPropertyChangedBase
    {
        public PlotRecordType ElementType { get; }
        public int ElementID { get; }
        public string DisplayName { get; }
        public string SemanticLabel { get; }
        public string FallbackPath { get; }
        public int UsageCount { get; }
        public bool InAssetDatabase { get; }

        private bool _isFavorite;
        public bool IsFavorite
        {
            get => _isFavorite;
            set => SetProperty(ref _isFavorite, value);
        }

        /// <summary>
        /// Shown in the secondary column when a user semantic label overrides a BioWare / Plot DB path.
        /// </summary>
        public string SecondaryPath =>
            !string.IsNullOrEmpty(SemanticLabel) && !string.Equals(SemanticLabel, FallbackPath, StringComparison.Ordinal)
                ? FallbackPath ?? string.Empty
                : string.Empty;

        public string UsageCountDisplay => InAssetDatabase ? UsageCount.ToString() : "—";

        public override string ToString() =>
            string.IsNullOrEmpty(DisplayName)
                ? $"{ElementType} {ElementID}"
                : $"{ElementType} {ElementID} - {DisplayName}";

        public PlotPickerEntry(
            PlotRecordType elementType,
            int elementId,
            string displayName,
            string semanticLabel,
            string fallbackPath,
            int usageCount,
            bool inAssetDatabase,
            bool isFavorite = false)
        {
            ElementType = elementType;
            ElementID = elementId;
            DisplayName = displayName ?? string.Empty;
            SemanticLabel = semanticLabel;
            FallbackPath = fallbackPath;
            UsageCount = usageCount;
            InAssetDatabase = inAssetDatabase;
            _isFavorite = isFavorite;
        }

        public bool MatchesSearch(string searchText)
        {
            if (string.IsNullOrWhiteSpace(searchText))
            {
                return true;
            }

            string[] tokens = searchText.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                return true;
            }

            string idString = ElementID.ToString();
            string typeName = ElementType.ToString();

            foreach (string token in tokens)
            {
                bool tokenMatches =
                    idString.Contains(token, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(DisplayName) && DisplayName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(SemanticLabel) && SemanticLabel.Contains(token, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(FallbackPath) && FallbackPath.Contains(token, StringComparison.OrdinalIgnoreCase))
                    || typeName.Contains(token, StringComparison.OrdinalIgnoreCase);

                if (!tokenMatches)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public sealed class PlotPickerTabModel : NotifyPropertyChangedBase
    {
        public PlotRecordType ElementType { get; }
        public List<PlotPickerEntry> Items { get; } = [];
        public ICollectionView ItemsView { get; }

        private PlotPickerEntry _selectedEntry;
        public PlotPickerEntry SelectedEntry
        {
            get => _selectedEntry;
            set
            {
                if (SetProperty(ref _selectedEntry, value))
                {
                    SelectionChangedCallback?.Invoke();
                }
            }
        }

        internal Action SelectionChangedCallback { get; set; }

        public PlotPickerTabModel(PlotRecordType elementType)
        {
            ElementType = elementType;
            ItemsView = CollectionViewSource.GetDefaultView(Items);
        }

        public void ReplaceItems(IEnumerable<PlotPickerEntry> entries)
        {
            Items.Clear();
            Items.AddRange(entries);
            ItemsView.Refresh();
        }
    }

    internal sealed class PlotPickerCatalog
    {
        public bool LoadedFromAssetDatabase { get; init; }
        public List<PlotPickerEntry> Bools { get; init; } = [];
        public List<PlotPickerEntry> Ints { get; init; } = [];
        public List<PlotPickerEntry> Floats { get; init; } = [];
        public List<PlotPickerEntry> Transitions { get; init; } = [];
        public List<PlotPickerEntry> Conditionals { get; init; } = [];
    }

    /// <summary>
    /// Lightweight Asset Database Plot tab stub dialog allowing users to search and pick
    /// Bools, Ints, Floats, Transitions, or Conditionals by semantic name, BioWare/Plot DB name, or ID.
    /// </summary>
    public partial class PlotPickerDialog : NotifyPropertyChangedWindowBase
    {
        private sealed record CachedAssetDbPlotUsageSnapshot(DateTime? LastWriteUtc, PlotUsageDB PlotUsages);
        private static readonly ConcurrentDictionary<MEGame, CachedAssetDbPlotUsageSnapshot> CachedPlotUsages = new();

        private static readonly PlotRecordType[] CanonicalTypeOrder =
        [
            PlotRecordType.Bool,
            PlotRecordType.Int,
            PlotRecordType.Float,
            PlotRecordType.Transition,
            PlotRecordType.Conditional
        ];

        private readonly MEGame _game;
        private readonly int? _initialPlotId;
        private readonly List<PlotRecordType> _allowedTypes;

        public IReadOnlyList<PlotRecordType> AllowedTypes => _allowedTypes;

        public PlotPickerTabModel BoolTab { get; } = new(PlotRecordType.Bool);
        public PlotPickerTabModel IntTab { get; } = new(PlotRecordType.Int);
        public PlotPickerTabModel FloatTab { get; } = new(PlotRecordType.Float);
        public PlotPickerTabModel TransitionTab { get; } = new(PlotRecordType.Transition);
        public PlotPickerTabModel ConditionalTab { get; } = new(PlotRecordType.Conditional);

        private int FavoritesTabIndex => _allowedTypes.Count;

        private int _selectedTabIndex;
        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set
            {
                if (SetProperty(ref _selectedTabIndex, value))
                {
                    if (value >= 0 && value < FavoritesTabIndex && _selectedFavoritesSubTabIndex != value)
                    {
                        _selectedFavoritesSubTabIndex = value;
                        OnPropertyChanged(nameof(SelectedFavoritesSubTabIndex));
                    }

                    OnPropertyChanged(nameof(IsFavoritesTabSelected));
                    OnPropertyChanged(nameof(ShowCategorySelector));
                    OnPropertyChanged(nameof(ShowFavoritesSubTabs));
                    OnPropertyChanged(nameof(ActiveItemsView));
                    OnPropertyChanged(nameof(ActiveSelectedEntry));
                    ApplyFilterToActiveTab();
                    OnPropertyChanged(nameof(HasSelectedEntry));
                }
            }
        }

        private int _selectedFavoritesSubTabIndex;
        public int SelectedFavoritesSubTabIndex
        {
            get => _selectedFavoritesSubTabIndex;
            set
            {
                if (SetProperty(ref _selectedFavoritesSubTabIndex, value))
                {
                    if (IsFavoritesTabSelected)
                    {
                        OnPropertyChanged(nameof(ActiveItemsView));
                        OnPropertyChanged(nameof(ActiveSelectedEntry));
                        ApplyFilterToActiveTab();
                        OnPropertyChanged(nameof(HasSelectedEntry));
                    }
                }
            }
        }

        private const string BuiltInFavoritesCategory = "★ Favorites";

        public System.Collections.ObjectModel.ObservableCollection<string> CategoryNames { get; } = new() { BuiltInFavoritesCategory };

        private string _selectedCategory = BuiltInFavoritesCategory;
        public string SelectedCategory
        {
            get => _selectedCategory;
            set
            {
                string next = string.IsNullOrWhiteSpace(value) ? BuiltInFavoritesCategory : value;
                if (SetProperty(ref _selectedCategory, next) && IsFavoritesTabSelected)
                {
                    ApplyFilterToActiveTab();
                }
            }
        }

        public bool IsFavoritesTabSelected => SelectedTabIndex == FavoritesTabIndex;
        public bool ShowCategorySelector => IsFavoritesTabSelected && CategoryNames.Count > 1;
        public bool ShowFavoritesSubTabs => IsFavoritesTabSelected && _allowedTypes.Count > 1;
        public string SearchWatermark => _allowedTypes.Count == 1
            ? $"Search {TabHeaderForType(_allowedTypes[0]).ToLowerInvariant()} by semantic name, BioWare / Plot DB name, or ID..."
            : "Search by semantic name, BioWare / Plot DB name, or plot ID...";

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    ApplyFilterToActiveTab();
                }
            }
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        private string _busyText;
        public string BusyText
        {
            get => _busyText;
            set => SetProperty(ref _busyText, value);
        }

        private string _sourceStatusText;
        public string SourceStatusText
        {
            get => _sourceStatusText;
            set => SetProperty(ref _sourceStatusText, value);
        }

        private string _matchCountText;
        public string MatchCountText
        {
            get => _matchCountText;
            set => SetProperty(ref _matchCountText, value);
        }

        public bool HasSelectedEntry => ActiveTab?.SelectedEntry != null;
        public PlotPickerEntry SelectedPlotEntry { get; private set; }
        public ICollectionView ActiveItemsView => ActiveTab?.ItemsView;
        public PlotPickerEntry ActiveSelectedEntry
        {
            get => ActiveTab?.SelectedEntry;
            set
            {
                if (ActiveTab != null && !ReferenceEquals(ActiveTab.SelectedEntry, value))
                {
                    ActiveTab.SelectedEntry = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasSelectedEntry));
                }
            }
        }

        private PlotPickerTabModel ActiveTab
        {
            get
            {
                int effectiveIndex = IsFavoritesTabSelected ? SelectedFavoritesSubTabIndex : SelectedTabIndex;
                if (effectiveIndex < 0 || effectiveIndex >= _allowedTypes.Count)
                {
                    effectiveIndex = 0;
                }
                return TabForType(_allowedTypes[effectiveIndex]);
            }
        }

        public PlotPickerDialog(
            MEGame game,
            PlotRecordType initialType,
            Window owner = null,
            int? currentPlotId = null,
            IEnumerable<PlotRecordType> allowedTypes = null)
        {
            _game = game;
            _initialPlotId = currentPlotId;
            _allowedTypes = ResolveAllowedTypes(initialType, allowedTypes);

            foreach (PlotPickerTabModel tab in AllTabs())
            {
                tab.SelectionChangedCallback = () =>
                {
                    OnPropertyChanged(nameof(ActiveSelectedEntry));
                    OnPropertyChanged(nameof(HasSelectedEntry));
                };
            }

            _selectedTabIndex = _allowedTypes.IndexOf(initialType);
            if (_selectedTabIndex < 0)
            {
                _selectedTabIndex = 0;
            }
            _selectedFavoritesSubTabIndex = _selectedTabIndex;

            InitializeComponent();

            foreach (PlotRecordType type in _allowedTypes)
            {
                PlotTypeTabControl.Items.Add(new TabItem { Header = TabHeaderForType(type) });
                FavoritesSubTabControl.Items.Add(new TabItem { Header = TabHeaderForType(type) });
            }
            RefreshCategoryNames();
            PlotTypeTabControl.Items.Add(new TabItem { Header = CategoryNames.Count > 1 ? "★ Categories" : BuiltInFavoritesCategory });

            DataContext = this;
            Title = _allowedTypes.Count == 1
                ? $"Select Plot {SingularLabelForType(_allowedTypes[0])} ({game})"
                : $"Select Plot Element ({game})";

            if (owner?.IsLoaded == true && PresentationSource.FromVisual(owner) != null)
            {
                Owner = owner;
            }

            Loaded += PlotPickerDialog_Loaded;
            Closed += PlotPickerDialog_Closed;
            PlotDatabases.UserPlotFavoriteChanged += OnUserPlotFavoriteChanged;
            PlotDatabases.UserPlotCategoriesChanged += OnUserPlotCategoriesChanged;
        }

        public static bool TryPickPlot(
            Window owner,
            MEGame game,
            PlotRecordType initialType,
            out int selectedPlotId,
            out PlotRecordType selectedPlotType,
            int? currentPlotId = null,
            IEnumerable<PlotRecordType> allowedTypes = null)
        {
            selectedPlotId = 0;
            selectedPlotType = initialType;

            if (game == MEGame.Unknown || game == MEGame.UDK)
            {
                return false;
            }

            var dialog = new PlotPickerDialog(game, initialType, owner, currentPlotId, allowedTypes);
            if (dialog.ShowDialog() == true && dialog.SelectedPlotEntry != null)
            {
                selectedPlotId = dialog.SelectedPlotEntry.ElementID;
                selectedPlotType = dialog.SelectedPlotEntry.ElementType;
                return true;
            }

            return false;
        }

        private static List<PlotRecordType> ResolveAllowedTypes(PlotRecordType initialType, IEnumerable<PlotRecordType> allowedTypes)
        {
            if (allowedTypes == null)
            {
                return [initialType];
            }

            var requested = new HashSet<PlotRecordType>(allowedTypes);
            requested.Add(initialType);

            var ordered = new List<PlotRecordType>(requested.Count);
            foreach (PlotRecordType canonical in CanonicalTypeOrder)
            {
                if (requested.Contains(canonical))
                {
                    ordered.Add(canonical);
                }
            }

            return ordered.Count > 0 ? ordered : [initialType];
        }

        private PlotPickerTabModel TabForType(PlotRecordType type) => type switch
        {
            PlotRecordType.Bool => BoolTab,
            PlotRecordType.Int => IntTab,
            PlotRecordType.Float => FloatTab,
            PlotRecordType.Transition => TransitionTab,
            PlotRecordType.Conditional => ConditionalTab,
            _ => BoolTab
        };

        private static string TabHeaderForType(PlotRecordType type) => type switch
        {
            PlotRecordType.Bool => "Bools",
            PlotRecordType.Int => "Ints",
            PlotRecordType.Float => "Floats",
            PlotRecordType.Transition => "Transitions",
            PlotRecordType.Conditional => "Conditionals",
            _ => type.ToString()
        };

        private static string SingularLabelForType(PlotRecordType type) => type switch
        {
            PlotRecordType.Bool => "Bool",
            PlotRecordType.Int => "Int",
            PlotRecordType.Float => "Float",
            PlotRecordType.Transition => "Transition",
            PlotRecordType.Conditional => "Conditional",
            _ => "Element"
        };

        private IEnumerable<PlotPickerTabModel> AllTabs()
        {
            yield return BoolTab;
            yield return IntTab;
            yield return FloatTab;
            yield return TransitionTab;
            yield return ConditionalTab;
        }

        private async void PlotPickerDialog_Loaded(object sender, RoutedEventArgs e)
        {
            SearchTextBox.Focus();
            await LoadCatalogAsync();
        }

        private void PlotPickerDialog_Closed(object sender, EventArgs e)
        {
            PlotDatabases.UserPlotFavoriteChanged -= OnUserPlotFavoriteChanged;
            PlotDatabases.UserPlotCategoriesChanged -= OnUserPlotCategoriesChanged;
        }

        private void RefreshCategoryNames()
        {
            string previous = _selectedCategory;
            CategoryNames.Clear();
            CategoryNames.Add(BuiltInFavoritesCategory);
            foreach (string cat in PlotDatabases.GetPlotCategoryNames(_game))
            {
                CategoryNames.Add(cat);
            }

            string resolved = CategoryNames.FirstOrDefault(c => string.Equals(c, previous, StringComparison.OrdinalIgnoreCase))
                ?? BuiltInFavoritesCategory;
            if (!string.Equals(_selectedCategory, resolved, StringComparison.Ordinal))
            {
                _selectedCategory = resolved;
                OnPropertyChanged(nameof(SelectedCategory));
            }
            OnPropertyChanged(nameof(ShowCategorySelector));
        }

        private void OnUserPlotCategoriesChanged(MEGame changedGame)
        {
            if (_game == MEGame.Unknown || _game.ToLEVersion() != changedGame.ToLEVersion())
            {
                return;
            }

            void Refresh()
            {
                RefreshCategoryNames();
                if (PlotTypeTabControl != null && FavoritesTabIndex < PlotTypeTabControl.Items.Count && PlotTypeTabControl.Items[FavoritesTabIndex] is TabItem favTab)
                {
                    favTab.Header = CategoryNames.Count > 1 ? "★ Categories" : BuiltInFavoritesCategory;
                }
                if (IsFavoritesTabSelected)
                {
                    ApplyFilterToActiveTab();
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke(Refresh);
            }
        }

        private void OnUserPlotFavoriteChanged(MEGame changedGame, PlotElementType elementType, int plotId, bool isFavorite)
        {
            if (_game == MEGame.Unknown || _game.ToLEVersion() != changedGame.ToLEVersion())
            {
                return;
            }

            void Refresh()
            {
                PlotPickerTabModel tab = elementType switch
                {
                    PlotElementType.Flag or PlotElementType.State or PlotElementType.SubState => BoolTab,
                    PlotElementType.Integer => IntTab,
                    PlotElementType.Float => FloatTab,
                    PlotElementType.Transition or PlotElementType.Consequence => TransitionTab,
                    PlotElementType.Conditional => ConditionalTab,
                    _ => null
                };

                PlotPickerEntry match = tab?.Items.FirstOrDefault(item => item.ElementID == plotId);
                if (match != null)
                {
                    match.IsFavorite = isFavorite;
                }

                if (IsFavoritesTabSelected && ReferenceEquals(tab, ActiveTab))
                {
                    ApplyFilterToActiveTab();
                }
            }

            if (Dispatcher.CheckAccess())
            {
                Refresh();
            }
            else
            {
                Dispatcher.BeginInvoke(Refresh);
            }
        }

        private async Task LoadCatalogAsync()
        {
            IsLoading = true;
            BusyText = $"Loading {_game} plot elements...";
            try
            {
                PlotUsageDB openWindowPlotUsages = TryGetOpenAssetDatabasePlotUsages(_game);
                PlotPickerCatalog catalog = await Task.Run(() => BuildCatalog(_game, openWindowPlotUsages, allowedTypes: _allowedTypes));

                BoolTab.ReplaceItems(catalog.Bools);
                IntTab.ReplaceItems(catalog.Ints);
                FloatTab.ReplaceItems(catalog.Floats);
                TransitionTab.ReplaceItems(catalog.Transitions);
                ConditionalTab.ReplaceItems(catalog.Conditionals);

                SourceStatusText = catalog.LoadedFromAssetDatabase
                    ? $"Source: {_game} Asset Database + Plot Database"
                    : $"Source: {_game} Plot Database (generate {_game} Asset DB for usage counts)";

                ApplyFilterToActiveTab();

                if (_initialPlotId.HasValue && _initialPlotId.Value >= 0)
                {
                    PlotPickerEntry match = ActiveTab.Items.FirstOrDefault(item => item.ElementID == _initialPlotId.Value);
                    if (match != null)
                    {
                        ActiveTab.SelectedEntry = match;
                        PlotsGrid?.ScrollIntoView(match);
                    }
                }
            }
            finally
            {
                IsLoading = false;
                SearchTextBox.Focus();
            }
        }

        private void ApplyFilterToActiveTab()
        {
            PlotPickerTabModel tab = ActiveTab;
            if (tab == null)
            {
                return;
            }

            string query = SearchText;
            bool categoryTabSelected = IsFavoritesTabSelected;
            bool customCategorySelected = categoryTabSelected
                && !string.IsNullOrWhiteSpace(SelectedCategory)
                && !string.Equals(SelectedCategory, BuiltInFavoritesCategory, StringComparison.Ordinal);

            HashSet<int> customCategoryIds = customCategorySelected
                ? new HashSet<int>(PlotDatabases.GetPlotCategoryIDs(SelectedCategory, tab.ElementType.ToPlotElementType(), _game))
                : null;

            bool MatchesScope(PlotPickerEntry entry)
            {
                if (!categoryTabSelected)
                {
                    return true;
                }

                return customCategoryIds != null
                    ? customCategoryIds.Contains(entry.ElementID)
                    : entry.IsFavorite;
            }

            tab.ItemsView.Filter = !categoryTabSelected && string.IsNullOrWhiteSpace(query)
                ? null
                : obj => obj is PlotPickerEntry entry
                         && MatchesScope(entry)
                         && entry.MatchesSearch(query);
            tab.ItemsView.Refresh();

            int shown = 0;
            PlotPickerEntry firstVisible = null;
            bool selectedStillVisible = false;
            foreach (object obj in tab.ItemsView)
            {
                if (obj is PlotPickerEntry entry)
                {
                    firstVisible ??= entry;
                    if (ReferenceEquals(entry, tab.SelectedEntry))
                    {
                        selectedStillVisible = true;
                    }
                    shown++;
                }
            }

            if (!selectedStillVisible)
            {
                tab.SelectedEntry = firstVisible;
            }

            int totalInScope = categoryTabSelected ? tab.Items.Count(MatchesScope) : tab.Items.Count;
            MatchCountText = $"{shown:N0} / {totalInScope:N0}";
            OnPropertyChanged(nameof(HasSelectedEntry));
        }

        private void ConfirmSelection()
        {
            PlotPickerEntry selected = ActiveTab?.SelectedEntry;
            if (selected == null || !_allowedTypes.Contains(selected.ElementType))
            {
                return;
            }

            SelectedPlotEntry = selected;
            DialogResult = true;
            Close();
        }

        private void SelectButton_Click(object sender, RoutedEventArgs e)
        {
            ConfirmSelection();
        }

        private void PlotTypeTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, PlotTypeTabControl))
            {
                ApplyFilterToActiveTab();
            }
        }

        private void FavoritesSubTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, FavoritesSubTabControl) && IsFavoritesTabSelected)
            {
                ApplyFilterToActiveTab();
            }
        }

        private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if ((sender as FrameworkElement)?.DataContext is PlotPickerEntry entry)
            {
                ToggleEntryFavorite(entry);
            }
        }

        private void ToggleSelectedFavoriteMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveSelectedEntry is PlotPickerEntry entry)
            {
                ToggleEntryFavorite(entry);
            }
        }

        private void ToggleEntryFavorite(PlotPickerEntry entry)
        {
            if (entry == null)
            {
                return;
            }

            bool isFavorite = PlotDatabases.TogglePlotFavorite(
                entry.ElementID,
                entry.ElementType.ToPlotElementType(),
                _game,
                AppDirectories.AppDataFolder);
            entry.IsFavorite = isFavorite;

            if (IsFavoritesTabSelected)
            {
                ApplyFilterToActiveTab();
            }
        }

        private void PlotsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep
                && FindAncestor<Button>(dep) == null
                && FindAncestor<DataGridRow>(dep) != null)
            {
                ConfirmSelection();
            }
        }

        private void PlotsGrid_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && HasSelectedEntry)
            {
                ConfirmSelection();
                e.Handled = true;
            }
        }

        private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && HasSelectedEntry)
            {
                ConfirmSelection();
                e.Handled = true;
            }
            else if (e.Key == Key.Down || e.Key == Key.Up)
            {
                MoveActiveSelection(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
            }
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
                e.Handled = true;
            }
        }

        private void MoveActiveSelection(int delta)
        {
            PlotPickerTabModel tab = ActiveTab;
            if (tab == null)
            {
                return;
            }

            var visible = tab.ItemsView.Cast<PlotPickerEntry>().ToList();
            if (visible.Count == 0)
            {
                return;
            }

            int idx = tab.SelectedEntry != null ? visible.IndexOf(tab.SelectedEntry) : -1;
            int nextIdx = idx < 0 ? 0 : Math.Clamp(idx + delta, 0, visible.Count - 1);
            tab.SelectedEntry = visible[nextIdx];
            PlotsGrid?.ScrollIntoView(tab.SelectedEntry);
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T target)
                {
                    return target;
                }
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private static PlotUsageDB TryGetOpenAssetDatabasePlotUsages(MEGame game)
        {
            if (Application.Current == null)
            {
                return null;
            }

            foreach (AssetDatabaseWindow window in Application.Current.Windows.OfType<AssetDatabaseWindow>())
            {
                if (window.CurrentGame == game && !window.IsBusy && window.CurrentDataBase?.PlotUsages?.Any() == true)
                {
                    return window.CurrentDataBase.PlotUsages;
                }
            }

            return null;
        }

        internal static PlotPickerCatalog BuildCatalog(
            MEGame game,
            PlotUsageDB preloadedPlotUsages = null,
            string dbPathOverride = null,
            IEnumerable<PlotRecordType> allowedTypes = null)
        {
            PlotUsageDB plotUsages = preloadedPlotUsages ?? LoadOrGetCachedPlotUsages(game, dbPathOverride);
            bool hasAssetDb = plotUsages != null;
            HashSet<PlotRecordType> allowed = allowedTypes != null ? new HashSet<PlotRecordType>(allowedTypes) : null;
            bool Include(PlotRecordType type) => allowed == null || allowed.Contains(type);

            BasegamePlotDatabase basegameDb = PlotDatabases.GetBasegamePlotDatabaseForGame(game);
            ModPlotContainer modContainer = PlotDatabases.GetModPlotContainerForGame(game);

            return new PlotPickerCatalog
            {
                LoadedFromAssetDatabase = hasAssetDb,
                Bools = Include(PlotRecordType.Bool)
                    ? BuildEntriesForType(
                        game,
                        PlotRecordType.Bool,
                        plotUsages?.Bools,
                        CollectIds(
                            basegameDb?.Bools.Keys,
                            modContainer?.Mods.SelectMany(m => m.Bools.Keys),
                            PlotDatabases.GetUserBoolLabelIDs(game),
                            PlotDatabases.GetFavoritePlotIDs(PlotElementType.State, game),
                            PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.State, game),
                            PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.State, game)))
                    : [],
                Ints = Include(PlotRecordType.Int)
                    ? BuildEntriesForType(
                        game,
                        PlotRecordType.Int,
                        plotUsages?.Ints,
                        CollectIds(
                            basegameDb?.Ints.Keys,
                            modContainer?.Mods.SelectMany(m => m.Ints.Keys),
                            PlotDatabases.GetUserIntLabelIDs(game),
                            PlotDatabases.GetFavoritePlotIDs(PlotElementType.Integer, game),
                            PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Integer, game),
                            PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Integer, game)))
                    : [],
                Floats = Include(PlotRecordType.Float)
                    ? BuildEntriesForType(
                        game,
                        PlotRecordType.Float,
                        plotUsages?.Floats,
                        CollectIds(
                            basegameDb?.Floats.Keys,
                            modContainer?.Mods.SelectMany(m => m.Floats.Keys),
                            PlotDatabases.GetUserFloatLabelIDs(game),
                            PlotDatabases.GetFavoritePlotIDs(PlotElementType.Float, game),
                            PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Float, game),
                            PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Float, game)))
                    : [],
                Transitions = Include(PlotRecordType.Transition)
                    ? BuildEntriesForType(
                        game,
                        PlotRecordType.Transition,
                        plotUsages?.Transitions,
                        CollectIds(
                            basegameDb?.Transitions.Keys,
                            modContainer?.Mods.SelectMany(m => m.Transitions.Keys),
                            PlotDatabases.GetUserTransitionLabelIDs(game),
                            PlotDatabases.GetFavoritePlotIDs(PlotElementType.Transition, game),
                            PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Transition, game),
                            PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Transition, game)))
                    : [],
                Conditionals = Include(PlotRecordType.Conditional)
                    ? BuildEntriesForType(
                        game,
                        PlotRecordType.Conditional,
                        plotUsages?.Conditionals,
                        CollectIds(
                            basegameDb?.Conditionals.Keys,
                            modContainer?.Mods.SelectMany(m => m.Conditionals.Keys),
                            PlotDatabases.GetUserConditionalLabelIDs(game),
                            PlotDatabases.GetFavoritePlotIDs(PlotElementType.Conditional, game),
                            PlotDatabases.GetUserCustomPlotElementIDs(PlotElementType.Conditional, game),
                            PlotDatabases.GetAllCategorizedPlotIDs(PlotElementType.Conditional, game)))
                    : []
            };
        }

        private static HashSet<int> CollectIds(params IEnumerable<int>[] sources)
        {
            var ids = new HashSet<int>();
            foreach (IEnumerable<int> source in sources)
            {
                if (source == null)
                {
                    continue;
                }
                foreach (int id in source)
                {
                    if (id >= 0) ids.Add(id);
                }
            }
            return ids;
        }

        private static List<PlotPickerEntry> BuildEntriesForType(
            MEGame game,
            PlotRecordType type,
            List<PlotRecord> assetDbRecords,
            HashSet<int> plotDbIds)
        {
            var usageCountById = new Dictionary<int, int>();
            var allIds = new HashSet<int>(plotDbIds);

            if (assetDbRecords != null)
            {
                foreach (PlotRecord rec in assetDbRecords)
                {
                    allIds.Add(rec.ElementID);
                    usageCountById[rec.ElementID] = rec.Usages?.Count ?? 0;
                }
            }

            PlotElementType elementType = type.ToPlotElementType();
            var entries = new List<PlotPickerEntry>(allIds.Count);
            foreach (int id in allIds.OrderBy(i => i))
            {
                string semanticLabel = PlotDatabases.TryGetUserPlotLabel(id, elementType, game, out string userLabel)
                    ? userLabel
                    : null;
                string fallbackPath = PlotDatabases.FindPlotElementFromID(id, elementType, game)?.Path;
                string displayName = !string.IsNullOrEmpty(semanticLabel)
                    ? semanticLabel
                    : fallbackPath ?? string.Empty;

                bool inAssetDb = usageCountById.TryGetValue(id, out int usageCount);
                bool isFavorite = PlotDatabases.IsPlotFavorite(id, elementType, game);
                entries.Add(new PlotPickerEntry(type, id, displayName, semanticLabel, fallbackPath, usageCount, inAssetDb, isFavorite));
            }

            return entries;
        }

        private static PlotUsageDB LoadOrGetCachedPlotUsages(MEGame game, string dbPathOverride = null)
        {
            string dbPath = dbPathOverride ?? AssetDatabaseWindow.GetDBPath(game);
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
            {
                return null;
            }

            DateTime lastWriteUtc;
            try
            {
                lastWriteUtc = File.GetLastWriteTimeUtc(dbPath);
            }
            catch
            {
                return null;
            }

            if (dbPathOverride == null
                && CachedPlotUsages.TryGetValue(game, out CachedAssetDbPlotUsageSnapshot cached)
                && cached.LastWriteUtc == lastWriteUtc)
            {
                return cached.PlotUsages;
            }

            try
            {
                string build = AssetDatabaseWindow.dbCurrentBuild.Trim(' ', '*', '.');
                string expectedEntryName = $"MasterDB.{game}_{build}.bin";

                using var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e => e.Name == expectedEntryName);
                if (entry == null)
                {
                    return null;
                }

                using var ms = new MemoryStream((int)entry.Length);
                using (Stream estream = entry.Open())
                {
                    estream.CopyTo(ms);
                }

                AssetDB db = BinaryConverter.Deserialize<AssetDB>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                if (db?.PlotUsages == null)
                {
                    return null;
                }

                if (dbPathOverride == null)
                {
                    CachedPlotUsages[game] = new CachedAssetDbPlotUsageSnapshot(lastWriteUtc, db.PlotUsages);
                }
                return db.PlotUsages;
            }
            catch
            {
                return null;
            }
        }
    }
}
