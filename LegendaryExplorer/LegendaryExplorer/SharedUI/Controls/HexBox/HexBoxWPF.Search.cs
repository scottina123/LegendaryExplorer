using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LegendaryExplorerCore.Misc;

namespace LegendaryExplorer.SharedUI.Controls
{
    public partial class HexBoxWPF
    {
        private const int MaxSearchMatches = 100_000;
        private const long SearchDebounceThresholdBytes = 256 * 1024;
        private const double CompactSearchBarWidthThreshold = 330;

        private static readonly Geometry SearchUpArrowGeometry = CreateFrozenGeometry("M0,4 L4,0 L8,4 Z");
        private static readonly Geometry SearchDownArrowGeometry = CreateFrozenGeometry("M0,0 L8,0 L4,4 Z");
        private static readonly Geometry SearchFilterGeometry = CreateFrozenGeometry("M0,0 L10,0 L6,4.5 L6,9 L4,7.5 L4,4.5 Z");

        private Border _searchBar;
        private WatermarkTextBox _searchTextBox;
        private Button _clearSearchButton;
        private Button _prevMatchButton;
        private Button _nextMatchButton;
        private Button _searchModeButton;
        private ToggleButton _matchCaseToggle;
        private ToggleButton _filterRowsToggle;
        private TextBlock _inlineStatusText;
        private TextBlock _compactStatusText;

        private Rect _recSearchBar;
        private bool _isCompactSearchBar;
        private bool _syncingSearchUi;
        private DispatcherTimer _searchDebounceTimer;

        private string _searchFilterText = string.Empty;
        private HexBoxSearchMode _searchMode = HexBoxSearchMode.Auto;
        private bool _searchMatchCase;
        private bool _filterRows;

        private readonly List<HexBoxSearchMatch> _searchMatches = [];
        private readonly List<long> _filteredLogicalRows = [];
        private int _currentSearchMatchIndex = -1;
        private bool _searchPatternInvalid;
        private bool _searchMatchesTruncated;
        private bool _resolvedSearchIsHex;

        private Color _searchMatchBackColor = Color.FromRgb(0xFF, 0xE5, 0x8F);
        private Color _searchMatchForeColor = Colors.Black;
        private Color _activeSearchMatchBackColor = Color.FromRgb(0xFF, 0x9F, 0x1C);
        private Color _activeSearchMatchForeColor = Colors.Black;

        public event EventHandler SearchFilterChanged;

        public static readonly DependencyProperty SearchBarVisibleProperty = DependencyProperty.Register(
            nameof(SearchBarVisible), typeof(bool), typeof(HexBoxWPF),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender,
                (d, _) => ((HexBoxWPF)d).OnSearchBarVisibleChanged()));

        /// <summary>Gets or sets whether the built-in search/filter bar is visible at the top of the control.</summary>
        public bool SearchBarVisible
        {
            get => (bool)GetValue(SearchBarVisibleProperty);
            set => SetValue(SearchBarVisibleProperty, value);
        }

        /// <summary>Gets or sets the active search/filter query text.</summary>
        public string SearchFilterText
        {
            get => _searchFilterText;
            set
            {
                string normalized = value ?? string.Empty;
                if (_searchFilterText == normalized)
                    return;
                _searchFilterText = normalized;
                _searchDebounceTimer?.Stop();
                SyncSearchUiFromState();
                ExecuteSearch(jumpToMatch: true);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRowFilterActive));
            }
        }

        /// <summary>Gets or sets how the search query is interpreted (Auto, Hex, or Text).</summary>
        public HexBoxSearchMode SearchMode
        {
            get => _searchMode;
            set
            {
                if (_searchMode == value)
                    return;
                _searchMode = value;
                _searchDebounceTimer?.Stop();
                SyncSearchUiFromState();
                ExecuteSearch(jumpToMatch: true);
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRowFilterActive));
            }
        }

        /// <summary>Gets or sets whether text searches are case-sensitive.</summary>
        public bool SearchMatchCase
        {
            get => _searchMatchCase;
            set
            {
                if (_searchMatchCase == value)
                    return;
                _searchMatchCase = value;
                _searchDebounceTimer?.Stop();
                SyncSearchUiFromState();
                ExecuteSearch(jumpToMatch: true);
                OnPropertyChanged();
            }
        }

        /// <summary>When true and a search query is active, only rows containing a match are displayed.</summary>
        public bool FilterRows
        {
            get => _filterRows;
            set
            {
                if (_filterRows == value)
                    return;
                _filterRows = value;
                SyncSearchUiFromState();
                RebuildFilteredRows();
                _scrollVpos = 0;
                UpdateScrollSize();
                UpdateVisibilityBytes();
                if (_currentSearchMatchIndex >= 0 && _currentSearchMatchIndex < _searchMatches.Count)
                {
                    ScrollByteIntoView(_searchMatches[_currentSearchMatchIndex].Start);
                }
                else if (!IsRowFilterActive && _bytePos >= 0)
                {
                    ScrollByteIntoView(_bytePos);
                }
                UpdateSearchStatusUi();
                UpdateCaret();
                InvalidateVisual();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsRowFilterActive));
                OnPropertyChanged(nameof(FilteredRowCount));
                SearchFilterChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>True when row filtering is enabled and a search query is active.</summary>
        public bool IsRowFilterActive => _filterRows && HasActiveSearchQuery;

        /// <summary>All matches currently found by the search bar.</summary>
        public IReadOnlyList<HexBoxSearchMatch> SearchMatches => _searchMatches;

        /// <summary>Number of matches currently found by the search bar.</summary>
        public int SearchMatchCount => _searchMatches.Count;

        /// <summary>0-based index of the currently focused match in <see cref="SearchMatches"/>, or -1 if none.</summary>
        public int CurrentSearchMatchIndex => _currentSearchMatchIndex;

        /// <summary>Number of matching rows when <see cref="IsRowFilterActive"/> is true; otherwise 0.</summary>
        public int FilteredRowCount => IsRowFilterActive ? _filteredLogicalRows.Count : 0;

        internal double SearchBarHeight => SearchBarVisible ? _recSearchBar.Height : 0;

        public Color SearchMatchBackColor
        {
            get => _searchMatchBackColor;
            set { _searchMatchBackColor = value; InvalidateVisual(); }
        }

        public Color SearchMatchForeColor
        {
            get => _searchMatchForeColor;
            set { _searchMatchForeColor = value; InvalidateVisual(); }
        }

        public Color ActiveSearchMatchBackColor
        {
            get => _activeSearchMatchBackColor;
            set { _activeSearchMatchBackColor = value; InvalidateVisual(); }
        }

        public Color ActiveSearchMatchForeColor
        {
            get => _activeSearchMatchForeColor;
            set { _activeSearchMatchForeColor = value; InvalidateVisual(); }
        }

        private bool HasActiveSearchQuery => _searchMode == HexBoxSearchMode.Text
            ? !string.IsNullOrEmpty(_searchFilterText)
            : !string.IsNullOrWhiteSpace(_searchFilterText);

        #region Search bar UI

        private static Geometry CreateFrozenGeometry(string pathData)
        {
            var g = Geometry.Parse(pathData);
            g.Freeze();
            return g;
        }

        private Border BuildSearchBar()
        {
            _searchDebounceTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                ExecuteSearch(jumpToMatch: true);
            };

            _filterRowsToggle = new ToggleButton
            {
                Focusable = false,
                Padding = new Thickness(4, 1, 4, 1),
                Margin = new Thickness(2, 0, 0, 0),
                MinWidth = 22,
                MinHeight = 20,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Filter rows: show only rows containing a match"
            };
            _filterRowsToggle.Content = CreateIconPath(SearchFilterGeometry, 10, 9, _filterRowsToggle);
            _filterRowsToggle.Checked += (_, _) =>
            {
                if (!_syncingSearchUi) FilterRows = true;
            };
            _filterRowsToggle.Unchecked += (_, _) =>
            {
                if (!_syncingSearchUi) FilterRows = false;
            };

            _searchModeButton = new Button
            {
                Focusable = false,
                Padding = new Thickness(4, 0, 4, 0),
                Margin = new Thickness(2, 0, 0, 0),
                MinWidth = 32,
                MinHeight = 20,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Content = "Auto"
            };
            _searchModeButton.Click += (_, _) =>
            {
                SearchMode = SearchMode switch
                {
                    HexBoxSearchMode.Auto => HexBoxSearchMode.Hex,
                    HexBoxSearchMode.Hex => HexBoxSearchMode.Text,
                    _ => HexBoxSearchMode.Auto
                };
            };

            _matchCaseToggle = new ToggleButton
            {
                Focusable = false,
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(2, 0, 0, 0),
                MinWidth = 22,
                MinHeight = 20,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Content = "Aa",
                ToolTip = "Match case",
                Visibility = Visibility.Collapsed
            };
            _matchCaseToggle.Checked += (_, _) =>
            {
                if (!_syncingSearchUi) SearchMatchCase = true;
            };
            _matchCaseToggle.Unchecked += (_, _) =>
            {
                if (!_syncingSearchUi) SearchMatchCase = false;
            };

            _nextMatchButton = new Button
            {
                Focusable = false,
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(2, 0, 0, 0),
                MinWidth = 20,
                MinHeight = 20,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Next match (Enter / F3)",
                IsEnabled = false
            };
            _nextMatchButton.Content = CreateIconPath(SearchDownArrowGeometry, 8, 4, _nextMatchButton);
            _nextMatchButton.Click += (_, _) => FindNextMatch();

            _prevMatchButton = new Button
            {
                Focusable = false,
                Padding = new Thickness(3, 0, 3, 0),
                Margin = new Thickness(2, 0, 0, 0),
                MinWidth = 20,
                MinHeight = 20,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Previous match (Shift+Enter / Shift+F3)",
                IsEnabled = false
            };
            _prevMatchButton.Content = CreateIconPath(SearchUpArrowGeometry, 8, 4, _prevMatchButton);
            _prevMatchButton.Click += (_, _) => FindPreviousMatch();

            _inlineStatusText = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 2, 0),
                FontSize = 11,
                Visibility = Visibility.Collapsed
            };
            _inlineStatusText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.GrayTextBrushKey);

            _searchTextBox = new WatermarkTextBox
            {
                Watermark = "Search hex or text...",
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(3, 1, 18, 1),
                FontSize = 11.5,
                MinHeight = 20,
                MinWidth = 40,
                ToolTip = "Search hex bytes (e.g. DE AD BE EF) or text. Enter/F3: next, Shift+Enter/Shift+F3: previous, Esc: clear."
            };
            _searchTextBox.TextChanged += SearchTextBox_TextChanged;
            _searchTextBox.PreviewKeyDown += SearchTextBox_PreviewKeyDown;

            _clearSearchButton = new Button
            {
                Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
                Padding = new Thickness(3, 0, 3, 0),
                MinWidth = 16,
                MinHeight = 16,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontSize = 10,
                Content = "✕",
                ToolTip = "Clear search (Esc)",
                Visibility = Visibility.Collapsed
            };
            _clearSearchButton.SetResourceReference(Control.ForegroundProperty, SystemColors.GrayTextBrushKey);
            _clearSearchButton.Click += (_, _) => ClearSearchFilter();

            var inputGrid = new Grid();
            inputGrid.Children.Add(_searchTextBox);
            inputGrid.Children.Add(_clearSearchButton);

            var topRow = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_filterRowsToggle, Dock.Right);
            DockPanel.SetDock(_searchModeButton, Dock.Right);
            DockPanel.SetDock(_matchCaseToggle, Dock.Right);
            DockPanel.SetDock(_nextMatchButton, Dock.Right);
            DockPanel.SetDock(_prevMatchButton, Dock.Right);
            DockPanel.SetDock(_inlineStatusText, Dock.Right);

            topRow.Children.Add(_filterRowsToggle);
            topRow.Children.Add(_searchModeButton);
            topRow.Children.Add(_matchCaseToggle);
            topRow.Children.Add(_nextMatchButton);
            topRow.Children.Add(_prevMatchButton);
            topRow.Children.Add(_inlineStatusText);
            topRow.Children.Add(inputGrid);

            _compactStatusText = new TextBlock
            {
                Margin = new Thickness(2, 2, 2, 0),
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Visibility = Visibility.Collapsed
            };
            _compactStatusText.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.GrayTextBrushKey);

            var stack = new StackPanel { Orientation = Orientation.Vertical };
            stack.Children.Add(topRow);
            stack.Children.Add(_compactStatusText);

            var border = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(3, 2, 3, 2),
                Child = stack,
                Visibility = SearchBarVisible ? Visibility.Visible : Visibility.Collapsed
            };
            border.SetResourceReference(Border.BackgroundProperty, SystemColors.ControlBrushKey);
            border.SetResourceReference(Border.BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            SyncSearchUiFromState();
            return border;
        }

        private static Path CreateIconPath(Geometry geometry, double width, double height, Control owner)
        {
            var path = new Path
            {
                Data = geometry,
                Width = width,
                Height = height,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            path.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = owner });
            return path;
        }

        private void OnSearchBarVisibleChanged()
        {
            if (_searchBar != null)
                _searchBar.Visibility = SearchBarVisible ? Visibility.Visible : Visibility.Collapsed;
            OnLayoutPropertyChanged();
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncingSearchUi)
                return;

            string text = _searchTextBox.Text ?? string.Empty;
            if (_searchFilterText == text)
                return;

            _searchFilterText = text;
            _clearSearchButton.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            OnPropertyChanged(nameof(SearchFilterText));
            OnPropertyChanged(nameof(IsRowFilterActive));

            if (_byteProvider != null && _byteProvider.Length > SearchDebounceThresholdBytes && HasActiveSearchQuery)
            {
                _searchDebounceTimer.Stop();
                _searchDebounceTimer.Start();
            }
            else
            {
                _searchDebounceTimer.Stop();
                ExecuteSearch(jumpToMatch: true);
            }
        }

        private void SearchTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            ModifierKeys mods = Keyboard.Modifiers;

            if (key == Key.Enter && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
            {
                if (_searchDebounceTimer.IsEnabled)
                {
                    _searchDebounceTimer.Stop();
                    ExecuteSearch(jumpToMatch: false);
                }
                if (mods == ModifierKeys.Shift)
                    FindPreviousMatch();
                else
                    FindNextMatch();
                e.Handled = true;
            }
            else if (key == Key.F3 && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
            {
                if (_searchDebounceTimer.IsEnabled)
                {
                    _searchDebounceTimer.Stop();
                    ExecuteSearch(jumpToMatch: false);
                }
                if (mods == ModifierKeys.Shift)
                    FindPreviousMatch();
                else
                    FindNextMatch();
                e.Handled = true;
            }
            else if (key == Key.Escape && mods == ModifierKeys.None)
            {
                if (!string.IsNullOrEmpty(_searchFilterText))
                    ClearSearchFilter();
                else
                    Focus();
                e.Handled = true;
            }
        }

        /// <summary>Focuses the search input box and selects its text, showing the search bar if hidden.</summary>
        public void FocusSearchBox()
        {
            if (!SearchBarVisible)
                SearchBarVisible = true;
            _searchTextBox?.Focus();
            _searchTextBox?.SelectAll();
        }

        /// <summary>Clears the active search query and restores the unfiltered view.</summary>
        public void ClearSearchFilter()
        {
            if (string.IsNullOrEmpty(_searchFilterText))
                return;
            SearchFilterText = string.Empty;
        }

        private void SyncSearchUiFromState()
        {
            if (_searchBar == null)
                return;

            _syncingSearchUi = true;
            try
            {
                if (_searchTextBox.Text != _searchFilterText)
                    _searchTextBox.Text = _searchFilterText;

                _clearSearchButton.Visibility = string.IsNullOrEmpty(_searchFilterText) ? Visibility.Collapsed : Visibility.Visible;
                _filterRowsToggle.IsChecked = _filterRows;
                _matchCaseToggle.IsChecked = _searchMatchCase;
                _matchCaseToggle.Visibility = _searchMode == HexBoxSearchMode.Text ? Visibility.Visible : Visibility.Collapsed;

                _searchModeButton.Content = _searchMode switch
                {
                    HexBoxSearchMode.Hex => "Hex",
                    HexBoxSearchMode.Text => "Txt",
                    _ => "Auto"
                };

                _searchTextBox.Watermark = _searchMode switch
                {
                    HexBoxSearchMode.Hex => "Search hex (e.g. DE AD)...",
                    HexBoxSearchMode.Text => "Search text...",
                    _ => "Search hex or text..."
                };

                UpdateSearchModeTooltip();
            }
            finally
            {
                _syncingSearchUi = false;
            }
        }

        private void UpdateSearchModeTooltip()
        {
            if (_searchModeButton == null)
                return;

            _searchModeButton.ToolTip = _searchMode switch
            {
                HexBoxSearchMode.Hex => "Search mode: Hex bytes — click to switch to Text",
                HexBoxSearchMode.Text => "Search mode: Text (ASCII) — click to switch to Auto",
                _ => HasActiveSearchQuery
                    ? $"Search mode: Auto (matching as {(_resolvedSearchIsHex ? "Hex" : "Text")}) — click to switch to Hex"
                    : "Search mode: Auto (hex if valid hex bytes, otherwise text) — click to switch to Hex"
            };
        }

        private void UpdateSearchStatusUi()
        {
            if (_searchBar == null)
                return;

            bool hasQuery = HasActiveSearchQuery;
            bool hasMatches = _searchMatches.Count > 0;

            _prevMatchButton.IsEnabled = hasMatches;
            _nextMatchButton.IsEnabled = hasMatches;
            UpdateSearchModeTooltip();

            string status = string.Empty;
            if (hasQuery)
            {
                if (_searchPatternInvalid)
                {
                    status = "Invalid hex";
                }
                else if (!hasMatches)
                {
                    status = "0/0";
                }
                else
                {
                    int displayIndex = _currentSearchMatchIndex >= 0 ? _currentSearchMatchIndex + 1 : 0;
                    string totalStr = _searchMatchesTruncated ? $"{_searchMatches.Count}+" : _searchMatches.Count.ToString(CultureInfo.InvariantCulture);
                    status = IsRowFilterActive
                        ? $"{displayIndex}/{totalStr} ({_filteredLogicalRows.Count}r)"
                        : $"{displayIndex}/{totalStr}";
                }
            }

            _inlineStatusText.Text = status;
            _compactStatusText.Text = hasQuery && !_searchPatternInvalid && !hasMatches
                ? "No matches"
                : status;

            UpdateSearchBarCompactVisibility();
        }

        private void UpdateSearchBarCompactVisibility()
        {
            if (_inlineStatusText == null || _compactStatusText == null)
                return;

            bool hasQuery = HasActiveSearchQuery;
            _inlineStatusText.Visibility = hasQuery && !_isCompactSearchBar ? Visibility.Visible : Visibility.Collapsed;
            _compactStatusText.Visibility = hasQuery && _isCompactSearchBar ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region Search execution & navigation

        private void RefreshSearchMatches(bool preservePosition)
        {
            _searchDebounceTimer?.Stop();
            if (!HasActiveSearchQuery && _searchMatches.Count == 0 && _filteredLogicalRows.Count == 0 && !_searchPatternInvalid)
                return;
            ExecuteSearch(jumpToMatch: !preservePosition);
        }

        private void ExecuteSearch(bool jumpToMatch)
        {
            _searchMatches.Clear();
            _filteredLogicalRows.Clear();
            _searchPatternInvalid = false;
            _searchMatchesTruncated = false;
            _resolvedSearchIsHex = false;

            if (_byteProvider != null && _byteProvider.Length > 0 && HasActiveSearchQuery)
            {
                if (TryBuildSearchPattern(out byte[] pattern, out byte[] patternUpper))
                {
                    FindAllMatches(pattern, patternUpper);
                }
                else
                {
                    _searchPatternInvalid = true;
                }
            }

            RebuildFilteredRows();

            if (_searchMatches.Count == 0)
            {
                _currentSearchMatchIndex = -1;
            }
            else if (jumpToMatch)
            {
                long anchor = Math.Max(0, _bytePos);
                int idx = FindFirstMatchAtOrAfter(anchor);
                if (idx < 0)
                    idx = 0;
                _currentSearchMatchIndex = idx;
            }
            else
            {
                if (_currentSearchMatchIndex < 0 || _currentSearchMatchIndex >= _searchMatches.Count)
                    _currentSearchMatchIndex = 0;
            }

            UpdateScrollSize();
            UpdateVisibilityBytes();

            if (jumpToMatch && _currentSearchMatchIndex >= 0 && _currentSearchMatchIndex < _searchMatches.Count)
            {
                HexBoxSearchMatch match = _searchMatches[_currentSearchMatchIndex];
                InternalSelect(match.Start, match.Length);
                ScrollByteIntoView(match.End);
                ScrollByteIntoView(match.Start);
            }
            else if (!IsRowFilterActive && _bytePos >= 0 && jumpToMatch)
            {
                ScrollByteIntoView(_bytePos);
            }

            UpdateSearchStatusUi();
            UpdateCaret();
            InvalidateMeasure();
            InvalidateVisual();

            OnPropertyChanged(nameof(SearchMatchCount));
            OnPropertyChanged(nameof(CurrentSearchMatchIndex));
            OnPropertyChanged(nameof(FilteredRowCount));
            OnPropertyChanged(nameof(IsRowFilterActive));
            SearchFilterChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Jumps to and selects the next search match, wrapping around to the first.</summary>
        /// <returns>The byte offset of the match, or -1 if there are no matches.</returns>
        public long FindNextMatch()
        {
            if (_searchMatches.Count == 0 || _byteProvider == null)
                return -1;

            int nextIndex;
            if (_currentSearchMatchIndex >= 0 && _currentSearchMatchIndex < _searchMatches.Count
                && _bytePos == _searchMatches[_currentSearchMatchIndex].Start)
            {
                nextIndex = (_currentSearchMatchIndex + 1) % _searchMatches.Count;
            }
            else
            {
                long searchAfter = Math.Max(0, _bytePos);
                nextIndex = FindFirstMatchStrictlyAfter(searchAfter);
                if (nextIndex < 0)
                    nextIndex = 0;
            }

            return SelectSearchMatchAt(nextIndex);
        }

        /// <summary>Jumps to and selects the previous search match, wrapping around to the last.</summary>
        /// <returns>The byte offset of the match, or -1 if there are no matches.</returns>
        public long FindPreviousMatch()
        {
            if (_searchMatches.Count == 0 || _byteProvider == null)
                return -1;

            int prevIndex;
            if (_currentSearchMatchIndex >= 0 && _currentSearchMatchIndex < _searchMatches.Count
                && _bytePos == _searchMatches[_currentSearchMatchIndex].Start)
            {
                prevIndex = (_currentSearchMatchIndex - 1 + _searchMatches.Count) % _searchMatches.Count;
            }
            else
            {
                long searchBefore = Math.Max(0, _bytePos);
                prevIndex = FindLastMatchStrictlyBefore(searchBefore);
                if (prevIndex < 0)
                    prevIndex = _searchMatches.Count - 1;
            }

            return SelectSearchMatchAt(prevIndex);
        }

        private long SelectSearchMatchAt(int index)
        {
            if (index < 0 || index >= _searchMatches.Count)
                return -1;

            _currentSearchMatchIndex = index;
            HexBoxSearchMatch match = _searchMatches[index];
            InternalSelect(match.Start, match.Length);
            ScrollByteIntoView(match.End);
            ScrollByteIntoView(match.Start);
            UpdateSearchStatusUi();
            OnPropertyChanged(nameof(CurrentSearchMatchIndex));
            return match.Start;
        }

        private int FindFirstMatchAtOrAfter(long byteOffset)
        {
            int lo = 0, hi = _searchMatches.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_searchMatches[mid].Start < byteOffset)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo < _searchMatches.Count ? lo : -1;
        }

        private int FindFirstMatchStrictlyAfter(long byteOffset)
        {
            int lo = 0, hi = _searchMatches.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_searchMatches[mid].Start <= byteOffset)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo < _searchMatches.Count ? lo : -1;
        }

        private int FindLastMatchStrictlyBefore(long byteOffset)
        {
            int lo = 0, hi = _searchMatches.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_searchMatches[mid].Start < byteOffset)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo - 1;
        }

        private bool TryBuildSearchPattern(out byte[] pattern, out byte[] patternUpper)
        {
            pattern = null;
            patternUpper = null;

            switch (_searchMode)
            {
                case HexBoxSearchMode.Hex:
                    if (!TryParseSearchHex(_searchFilterText, out pattern))
                        return false;
                    _resolvedSearchIsHex = true;
                    return true;

                case HexBoxSearchMode.Auto:
                    if (TryParseSearchHex(_searchFilterText, out pattern))
                    {
                        _resolvedSearchIsHex = true;
                        return true;
                    }
                    BuildTextSearchPattern(_searchFilterText, _searchMatchCase, out pattern, out patternUpper);
                    _resolvedSearchIsHex = false;
                    return pattern.Length > 0;

                default: // Text
                    BuildTextSearchPattern(_searchFilterText, _searchMatchCase, out pattern, out patternUpper);
                    _resolvedSearchIsHex = false;
                    return pattern.Length > 0;
            }
        }

        private static void BuildTextSearchPattern(string text, bool matchCase, out byte[] pattern, out byte[] patternUpper)
        {
            if (matchCase)
            {
                pattern = Encoding.Latin1.GetBytes(text);
                patternUpper = null;
            }
            else
            {
                pattern = Encoding.Latin1.GetBytes(text.ToLowerInvariant());
                patternUpper = Encoding.Latin1.GetBytes(text.ToUpperInvariant());
                if (pattern.Length != patternUpper.Length)
                {
                    // Fallback if invariant case folding ever changes byte length.
                    pattern = Encoding.Latin1.GetBytes(text);
                    patternUpper = null;
                }
            }
        }

        /// <summary>
        /// Parses hex byte queries such as <c>"DE AD BE EF"</c>, <c>"deadbeef"</c>, <c>"0xDE 0xAD"</c>, or <c>"DE-AD"</c>.
        /// </summary>
        internal static bool TryParseSearchHex(string input, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            string trimmed = input.Trim();
            string[] tokens = trimmed.Split([' ', '\t', '\r', '\n', '-', ','], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
                return false;

            var result = new List<byte>(tokens.Length * 2);
            foreach (string rawToken in tokens)
            {
                ReadOnlySpan<char> token = rawToken.AsSpan();
                if (token.Length > 2 && token[0] == '0' && (token[1] == 'x' || token[1] == 'X'))
                    token = token[2..];

                if (token.Length == 0)
                    return false;

                if (tokens.Length > 1 && token.Length <= 2)
                {
                    if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                        return false;
                    result.Add(b);
                }
                else
                {
                    if (token.Length % 2 != 0)
                        return false;

                    for (int i = 0; i < token.Length; i += 2)
                    {
                        if (!byte.TryParse(token.Slice(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                            return false;
                        result.Add(b);
                    }
                }
            }

            if (result.Count == 0)
                return false;

            bytes = result.ToArray();
            return true;
        }

        private void FindAllMatches(byte[] pattern, byte[] patternUpper)
        {
            int patternLen = pattern.Length;
            long totalLen = _byteProvider.Length;
            if (patternLen == 0 || totalLen < patternLen)
                return;

            if (_byteProvider is ReadOptimizedByteProvider fastProvider)
            {
                ReadOnlySpan<byte> span = fastProvider.Span;
                if (patternUpper == null)
                {
                    FindAllExactSpan(span, pattern);
                }
                else
                {
                    FindAllCaseInsensitiveSpan(span, pattern, patternUpper);
                }
                return;
            }

            // Generic IByteProvider fallback
            long maxStart = totalLen - patternLen;
            for (long pos = 0; pos <= maxStart; pos++)
            {
                bool matched = true;
                for (int j = 0; j < patternLen; j++)
                {
                    byte b = _byteProvider.ReadByte(pos + j);
                    if (b != pattern[j] && (patternUpper == null || b != patternUpper[j]))
                    {
                        matched = false;
                        break;
                    }
                }

                if (matched)
                {
                    if (_searchMatches.Count >= MaxSearchMatches)
                    {
                        _searchMatchesTruncated = true;
                        return;
                    }
                    _searchMatches.Add(new HexBoxSearchMatch(pos, patternLen));
                    pos += patternLen - 1;
                }
            }
        }

        private void FindAllExactSpan(ReadOnlySpan<byte> data, ReadOnlySpan<byte> pattern)
        {
            int offset = 0;
            int patternLen = pattern.Length;
            while (offset <= data.Length - patternLen)
            {
                int found = data[offset..].IndexOf(pattern);
                if (found < 0)
                    return;

                int matchPos = offset + found;
                if (_searchMatches.Count >= MaxSearchMatches)
                {
                    _searchMatchesTruncated = true;
                    return;
                }

                _searchMatches.Add(new HexBoxSearchMatch(matchPos, patternLen));
                offset = matchPos + patternLen;
            }
        }

        private void FindAllCaseInsensitiveSpan(ReadOnlySpan<byte> data, ReadOnlySpan<byte> lower, ReadOnlySpan<byte> upper)
        {
            int patternLen = lower.Length;
            byte firstLower = lower[0];
            byte firstUpper = upper[0];
            int offset = 0;
            int limit = data.Length - patternLen;

            while (offset <= limit)
            {
                int found = firstLower == firstUpper
                    ? data[offset..].IndexOf(firstLower)
                    : data[offset..].IndexOfAny(firstLower, firstUpper);
                if (found < 0)
                    return;

                int matchPos = offset + found;
                if (matchPos > limit)
                    return;

                bool matched = true;
                for (int j = 1; j < patternLen; j++)
                {
                    byte b = data[matchPos + j];
                    if (b != lower[j] && b != upper[j])
                    {
                        matched = false;
                        break;
                    }
                }

                if (matched)
                {
                    if (_searchMatches.Count >= MaxSearchMatches)
                    {
                        _searchMatchesTruncated = true;
                        return;
                    }

                    _searchMatches.Add(new HexBoxSearchMatch(matchPos, patternLen));
                    offset = matchPos + patternLen;
                }
                else
                {
                    offset = matchPos + 1;
                }
            }
        }

        #endregion

        #region Filtered row mapping

        private void RebuildFilteredRows()
        {
            _filteredLogicalRows.Clear();
            if (!IsRowFilterActive || _searchMatches.Count == 0 || _iHexMaxHBytes <= 0)
                return;

            long lastAddedRow = -1;
            foreach (HexBoxSearchMatch match in _searchMatches)
            {
                long firstRow = match.Start / _iHexMaxHBytes;
                long lastRow = match.End / _iHexMaxHBytes;
                long startRow = Math.Max(firstRow, lastAddedRow + 1);
                for (long row = startRow; row <= lastRow; row++)
                {
                    _filteredLogicalRows.Add(row);
                    lastAddedRow = row;
                }
            }
        }

        private long TotalVisualRows
        {
            get
            {
                if (_byteProvider == null || _iHexMaxHBytes <= 0)
                    return 0;
                if (IsRowFilterActive)
                    return _filteredLogicalRows.Count;
                return _byteProvider.Length > 0 ? _byteProvider.Length / _iHexMaxHBytes + 1 : 0;
            }
        }

        private bool TryGetLogicalRow(long visualRow, out long logicalRow)
        {
            if (visualRow < 0)
            {
                logicalRow = -1;
                return false;
            }

            if (IsRowFilterActive)
            {
                if (visualRow >= _filteredLogicalRows.Count)
                {
                    logicalRow = -1;
                    return false;
                }
                logicalRow = _filteredLogicalRows[(int)visualRow];
                return true;
            }

            logicalRow = visualRow;
            return true;
        }

        private long FindVisualRowForLogicalRow(long logicalRow)
        {
            if (logicalRow < 0)
                return -1;
            if (!IsRowFilterActive)
                return logicalRow;

            int idx = _filteredLogicalRows.BinarySearch(logicalRow);
            return idx >= 0 ? idx : -1;
        }

        private int FindNearestVisualRowForLogicalRow(long logicalRow)
        {
            if (_filteredLogicalRows.Count == 0)
                return -1;
            int idx = _filteredLogicalRows.BinarySearch(logicalRow);
            if (idx >= 0)
                return idx;
            return Math.Clamp(~idx, 0, _filteredLogicalRows.Count - 1);
        }

        private bool IsFromSearchBar(object originalSource) => IsDescendantOf(originalSource, _searchBar);

        private bool IsFromChildChrome(object originalSource) => IsFromScrollBar(originalSource) || IsFromSearchBar(originalSource);

        private static bool IsDescendantOf(object originalSource, DependencyObject ancestor)
        {
            if (ancestor == null)
                return false;
            for (var d = originalSource as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
            {
                if (ReferenceEquals(d, ancestor))
                    return true;
            }
            return false;
        }

        #endregion
    }
}
