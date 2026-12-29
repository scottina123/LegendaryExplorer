using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Misc;
using LegendaryExplorerCore.Misc;

namespace LegendaryExplorer.SharedUI.Controls
{
    /// <summary>
    /// Native WPF hex editor. Replaces the WinForms <c>Be.Windows.Forms.HexBox</c> that LEX used to host through
    /// <c>WindowsFormsHost</c>, keeping its editing behaviour (hex and string views, nibble editing, insert mode,
    /// selection, highlights, clipboard formats, find) while rendering with WPF so it themes, scrolls and
    /// layers like every other LEX control.
    /// </summary>
    /// <remarks>
    /// Split across partial files: this one holds state, layout, scrolling, selection and theming;
    /// <c>HexBoxWPF.Input.cs</c> holds keyboard, mouse, clipboard and find; <c>HexBoxWPF.Rendering.cs</c> holds drawing.
    /// </remarks>
    public partial class HexBoxWPF : FrameworkElement, INotifyPropertyChanged
    {
        private enum InputMode
        {
            /// <summary>No byte provider: input is ignored.</summary>
            None,
            /// <summary>Editing in the hex view.</summary>
            Hex,
            /// <summary>Editing in the string view.</summary>
            String
        }

        private const double MarginLeft = 4;
        private const int LineInfoMinDigits = 2;

        #region Fields

        private readonly ScrollBar _vScrollBar;
        private readonly CaretElement _caret;
        private readonly DispatcherTimer _caretBlinkTimer;

        // Layout rectangles, in DIPs.
        private Rect _recContent;
        private Rect _recLineInfo;
        private Rect _recColumnInfo;
        private Rect _recHex;
        private Rect _recStringView;
        private Rect _recScrollBar;

        private int _iHexMaxHBytes = 1;
        private int _iHexMaxVBytes;
        private int _iHexMaxBytes;
        private int _lineInfoNumDigits = 6;

        // Scroll position and range, in lines.
        private long _scrollVmax;
        private long _scrollVpos;
        private bool _updatingScrollBar;
        private int _wheelRemainder;

        private long _startByte;
        private long _endByte;

        private long _bytePos = -1;
        /// <summary>0 = high nibble, 1 = low nibble of the byte at <see cref="_bytePos"/>.</summary>
        private int _byteCharacterPos;
        private long _selectionLength;
        private long _selectionAnchor = -1;
        private long _selectionActiveEnd = -1;
        private long? _pendingScrollIndex;

        private InputMode _mode = InputMode.None;

        private IByteProvider _byteProvider;
        private readonly List<HexBoxHighlightRegion> _highlightRegions = [];
        private HexBoxHighlightRegion _selectedRegion;

        private bool _caretShown;
        private Rect _caretRect;
        private RectangleGeometry _contentClip;

        #endregion

        #region Events

        public event EventHandler InsertActiveChanged;
        public event EventHandler ReadOnlyChanged;
        public event EventHandler ByteProviderChanged;
        public event EventHandler SelectionStartChanged;
        public event EventHandler SelectionLengthChanged;
        public event EventHandler LineInfoVisibleChanged;
        public event EventHandler ColumnInfoVisibleChanged;
        public event EventHandler GroupSeparatorVisibleChanged;
        public event EventHandler StringViewVisibleChanged;
        public event EventHandler GroupSizeChanged;
        public event EventHandler BytesPerLineChanged;
        public event EventHandler UseFixedBytesPerLineChanged;
        public event EventHandler VScrollBarVisibleChanged;
        public event EventHandler HexCasingChanged;
        public event EventHandler HorizontalByteCountChanged;
        public event EventHandler VerticalByteCountChanged;
        public event EventHandler CurrentLineChanged;
        public event EventHandler CurrentPositionInLineChanged;
        public event EventHandler Copied;
        public event EventHandler CopiedHex;
        public event EventHandler CharSizeChanged;
        public event EventHandler RequiredWidthChanged;
        public event EventHandler HighlightRegionAdded;
        public event EventHandler HighlightRegionSelected;
        public event PropertyChangedEventHandler PropertyChanged;

        #endregion

        #region Dependency properties

        public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(
            typeof(HexBoxWPF), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, OnFontPropertyChanged));

        public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(
            typeof(HexBoxWPF), new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, OnFontPropertyChanged));

        public static readonly DependencyProperty BorderBrushProperty = Border.BorderBrushProperty.AddOwner(
            typeof(HexBoxWPF), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty BorderThicknessProperty = DependencyProperty.Register(
            nameof(BorderThickness), typeof(double), typeof(HexBoxWPF),
            new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender,
                (d, _) => ((HexBoxWPF)d).OnLayoutPropertyChanged()),
            v => v is double d && d >= 0 && !double.IsInfinity(d));

        /// <summary>Font used for all text. Defaults to the LEX hex font (Lexend Deca, 10pt).</summary>
        public FontFamily FontFamily
        {
            get => (FontFamily)GetValue(FontFamilyProperty);
            set => SetValue(FontFamilyProperty, value);
        }

        /// <summary>Font size in DIPs.</summary>
        public double FontSize
        {
            get => (double)GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        /// <summary>Border brush. Follows the theme's control border colour unless set.</summary>
        public Brush BorderBrush
        {
            get => (Brush)GetValue(BorderBrushProperty);
            set => SetValue(BorderBrushProperty, value);
        }

        /// <summary>Uniform border thickness in DIPs. 0 removes the border.</summary>
        public double BorderThickness
        {
            get => (double)GetValue(BorderThicknessProperty);
            set => SetValue(BorderThicknessProperty, value);
        }

        private static void OnFontPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var hexBox = (HexBoxWPF)d;
            hexBox.InvalidateCharMetrics();
        }

        #endregion

        #region Ctors

        static HexBoxWPF()
        {
            FocusableProperty.OverrideMetadata(typeof(HexBoxWPF), new FrameworkPropertyMetadata(true));
            FocusVisualStyleProperty.OverrideMetadata(typeof(HexBoxWPF), new FrameworkPropertyMetadata(null));
            SnapsToDevicePixelsProperty.OverrideMetadata(typeof(HexBoxWPF), new FrameworkPropertyMetadata(true));
            ClipToBoundsProperty.OverrideMetadata(typeof(HexBoxWPF), new FrameworkPropertyMetadata(true));
        }

        public HexBoxWPF()
        {
            _vScrollBar = new ScrollBar
            {
                Orientation = Orientation.Vertical,
                Minimum = 0,
                SmallChange = 1,
                Focusable = false,
                Visibility = Visibility.Collapsed
            };
            _vScrollBar.ValueChanged += VScrollBar_ValueChanged;
            AddLogicalChild(_vScrollBar);
            AddVisualChild(_vScrollBar);

            _caret = new CaretElement(this);
            AddVisualChild(_caret);

            _searchBar = BuildSearchBar();
            AddLogicalChild(_searchBar);
            AddVisualChild(_searchBar);

            int blinkMs = GetCaretBlinkTimeMs();
            _caretBlinkTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(blinkMs > 0 ? blinkMs : 530)
            };
            _caretBlinkTimer.Tick += (_, _) => _caret.Opacity = _caret.Opacity > 0 ? 0 : 1;
            _caretBlinkEnabled = blinkMs > 0;

            _dragScrollTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
            _dragScrollTimer.Tick += DragScrollTimer_Tick;

            SetValue(FontFamilyProperty, GetDefaultFontFamily());
            SetValue(FontSizeProperty, AppTypography.HexFontSize * 96.0 / 72.0);
            SetResourceReference(BorderBrushProperty, SystemColors.ActiveBorderBrushKey);

            ContextMenu = BuildContextMenu();
            ContextMenuOpening += HexBox_ContextMenuOpening;

            ApplyTheme();

            Loaded += HexBox_Loaded;
            Unloaded += HexBox_Unloaded;
            IsEnabledChanged += (_, _) =>
            {
                InvalidateVisual();
                UpdateCaret();
            };
        }

        private static FontFamily GetDefaultFontFamily()
        {
            try
            {
                return AppTypography.InterfaceWpfFont;
            }
            catch
            {
                // Pack URIs are unavailable outside a running LEX application (e.g. unit tests).
                return SystemFonts.MessageFontFamily;
            }
        }

        #endregion

        #region Theme

        private void HexBox_Loaded(object sender, RoutedEventArgs e)
        {
            ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
            ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
            ApplyTheme();
            InvalidateCharMetrics();
        }

        private void HexBox_Unloaded(object sender, RoutedEventArgs e)
        {
            ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
            _caretBlinkTimer.Stop();
            _searchDebounceTimer?.Stop();
            EndMouseSelection();
        }

        private void ThemeManager_ThemeChanged(object sender, bool isDark)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => ApplyTheme());
                return;
            }
            ApplyTheme();
        }

        /// <summary>
        /// Applies the active LEX theme's hex colours. The border and scrollbar follow the WPF theme resources directly.
        /// </summary>
        public void ApplyTheme()
        {
            DarkThemePalette palette;
            try
            {
                palette = DarkThemePalette.Current;
            }
            catch
            {
                palette = null;
            }

            if (palette != null)
            {
                _backColor = DarkThemePalette.ToMedia(palette.HexBackground);
                _foreColor = DarkThemePalette.ToMedia(palette.HexText);
                _infoForeColor = DarkThemePalette.ToMedia(palette.MutedText);
                _selectionBackColor = Color.FromRgb(0x00, 0x7A, 0xCC);
                _selectionForeColor = Colors.White;
                _hlBackColor = DarkThemePalette.ToMedia(palette.Selection);
                _hlForeColor = Color.FromRgb(0xFF, 0xFF, 0xE0);
                _backColorDisabled = DarkThemePalette.ToMedia(palette.HexDisabledBackground);
                _searchMatchBackColor = Color.FromRgb(0x61, 0x4A, 0x1E);
                _searchMatchForeColor = Color.FromRgb(0xFF, 0xF3, 0xC4);
                _activeSearchMatchBackColor = Color.FromRgb(0xB8, 0x6B, 0x00);
                _activeSearchMatchForeColor = Colors.White;
            }
            else
            {
                _backColor = Colors.White;
                _foreColor = Colors.Black;
                _infoForeColor = Colors.Gray;
                _selectionBackColor = Colors.Blue;
                _selectionForeColor = Colors.White;
                _hlBackColor = Colors.Yellow;
                _hlForeColor = Colors.Black;
                _backColorDisabled = Colors.WhiteSmoke;
                _searchMatchBackColor = Color.FromRgb(0xFF, 0xE5, 0x8F);
                _searchMatchForeColor = Colors.Black;
                _activeSearchMatchBackColor = Color.FromRgb(0xFF, 0x9F, 0x1C);
                _activeSearchMatchForeColor = Colors.Black;
            }

            foreach (HexBoxHighlightRegion region in _highlightRegions)
            {
                if (region.UseDefaultColors)
                {
                    region.ForeColor = _hlForeColor;
                    region.BackColor = _hlBackColor;
                }
            }

            InvalidateMeasure();
            InvalidateVisual();
            _caret.InvalidateVisual();
        }

        #endregion

        #region Visual children and layout

        protected override int VisualChildrenCount => 3;

        protected override Visual GetVisualChild(int index) => index switch
        {
            0 => _vScrollBar,
            1 => _caret,
            2 => _searchBar,
            _ => throw new ArgumentOutOfRangeException(nameof(index))
        };

        protected override IEnumerator LogicalChildren => new object[] { _vScrollBar, _searchBar }.GetEnumerator();

        private double ScrollBarWidth
        {
            get
            {
                double w = _vScrollBar.DesiredSize.Width;
                return w > 0 ? w : SystemParameters.VerticalScrollBarWidth;
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double border = BorderThickness;
            double searchBarHeight = 0;
            if (SearchBarVisible)
            {
                double availInnerW = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width - 2 * border);
                double availInnerH = double.IsInfinity(availableSize.Height) ? double.PositiveInfinity : Math.Max(0, availableSize.Height - 2 * border);
                if (!double.IsInfinity(availInnerW))
                {
                    bool compact = availInnerW < CompactSearchBarWidthThreshold;
                    if (compact != _isCompactSearchBar)
                    {
                        _isCompactSearchBar = compact;
                        UpdateSearchBarCompactVisibility();
                    }
                }
                _searchBar.Measure(new Size(availInnerW, availInnerH));
                searchBarHeight = _searchBar.DesiredSize.Height;
            }

            double scrollAvailH = double.IsInfinity(availableSize.Height)
                ? double.PositiveInfinity
                : Math.Max(0, availableSize.Height - 2 * border - searchBarHeight);
            _vScrollBar.Measure(new Size(double.PositiveInfinity, scrollAvailH));
            _caret.Measure(availableSize);
            EnsureCharMetrics();

            int bytesPerLine = ClampBytesPerLine(UseFixedBytesPerLine ? _bytesPerLine : MaxBytesPerLine);
            double width = WidthForBytes(bytesPerLine);

            long length = _byteProvider?.Length ?? 0;
            long lines = Math.Max(1, length / bytesPerLine + 1);
            double headerHeight = _columnInfoVisible ? _ch + 4 : 0;
            double height = 2 * border + searchBarHeight + headerHeight + Math.Min(lines, 16) * _ch;

            return new Size(Math.Min(width, availableSize.Width), Math.Min(height, availableSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double border = BorderThickness;
            double innerWidth = Math.Max(0, finalSize.Width - 2 * border);
            double innerHeight = Math.Max(0, finalSize.Height - 2 * border);
            double searchBarHeight = 0;

            if (SearchBarVisible)
            {
                bool compact = innerWidth < CompactSearchBarWidthThreshold;
                if (compact != _isCompactSearchBar)
                {
                    _isCompactSearchBar = compact;
                    UpdateSearchBarCompactVisibility();
                }
                _searchBar.Measure(new Size(innerWidth, innerHeight));
                searchBarHeight = Math.Min(_searchBar.DesiredSize.Height, innerHeight);
                _recSearchBar = new Rect(border, border, innerWidth, searchBarHeight);
                _searchBar.Arrange(_recSearchBar);
            }
            else
            {
                _recSearchBar = Rect.Empty;
                _searchBar.Arrange(new Rect());
            }

            UpdateRectanglePositioning(finalSize, searchBarHeight);
            _vScrollBar.Arrange(VScrollBarVisible ? _recScrollBar : new Rect());
            _caret.Arrange(new Rect(finalSize));
            return finalSize;
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            InvalidateCharMetrics();
        }

        private void OnLayoutPropertyChanged()
        {
            UpdateRectanglePositioning();
            InvalidateMeasure();
            InvalidateVisual();
        }

        private int ClampBytesPerLine(int value)
        {
            int max = Math.Max(1, MaxBytesPerLine);
            int min = Math.Clamp(MinBytesPerLine, 1, max);
            return Math.Clamp(value, min, max);
        }

        /// <summary>Total control width needed to show <paramref name="bytes"/> bytes per line.</summary>
        private double WidthForBytes(int bytes)
        {
            double lineInfoWidth = _lineInfoVisible ? _cw * (_lineInfoNumDigits + 2) : 0;
            double data = (_stringViewVisible ? bytes * 4 + 2 : bytes * 3 + 2) * _cw;
            double scrollBar = VScrollBarVisible ? ScrollBarWidth : 0;
            return 2 * BorderThickness + MarginLeft + lineInfoWidth + data + scrollBar + 1;
        }

        private void UpdateRectanglePositioning() => UpdateRectanglePositioning(RenderSize);

        private void UpdateRectanglePositioning(Size size, double? searchBarHeightOverride = null)
        {
            EnsureCharMetrics();

            double border = BorderThickness;
            double searchBarHeight = searchBarHeightOverride ?? (SearchBarVisible ? _recSearchBar.Height : 0);
            double scrollBarWidth = VScrollBarVisible ? ScrollBarWidth : 0;
            Rect newContent = new(border, border + searchBarHeight,
                Math.Max(0, size.Width - 2 * border - scrollBarWidth),
                Math.Max(0, size.Height - 2 * border - searchBarHeight));
            if (newContent != _recContent || _contentClip == null)
            {
                _recContent = newContent;
                _contentClip = new RectangleGeometry(_recContent);
                _contentClip.Freeze();
            }
            _recScrollBar = new Rect(_recContent.Right, _recContent.Y, scrollBarWidth, _recContent.Height);

            long numBytes = _byteProvider?.Length ?? 0;
            long maxAddress = Math.Max(0, numBytes + _lineInfoOffset);
            _lineInfoNumDigits = Math.Max(maxAddress.ToString("X", CultureInfo.InvariantCulture).Length, LineInfoMinDigits);

            double lineInfoWidth = _lineInfoVisible ? _cw * (_lineInfoNumDigits + 2) : 0;
            double headerHeight = _columnInfoVisible ? _ch + 4 : 0;
            double left = _recContent.X + MarginLeft;
            double dataTop = _recContent.Y + headerHeight;
            double dataHeight = Math.Max(0, _recContent.Height - headerHeight);

            _recLineInfo = new Rect(left, dataTop, lineInfoWidth, dataHeight);
            double hexX = left + lineInfoWidth;
            _recColumnInfo = new Rect(hexX, _recContent.Y, Math.Max(0, _recContent.Right - hexX), headerHeight);

            int hBytes;
            if (UseFixedBytesPerLine)
            {
                hBytes = _bytesPerLine;
            }
            else
            {
                int hmax = (int)Math.Floor(Math.Max(0, _recContent.Right - hexX) / _cw);
                hBytes = Math.Max(0, hmax - 2) / (_stringViewVisible ? 4 : 3);
            }
            SetHorizontalByteCount(hBytes);

            _recHex = new Rect(hexX, dataTop, (_iHexMaxHBytes * 3 + 2) * _cw, dataHeight);
            _recStringView = _stringViewVisible
                ? new Rect(_recHex.Right, dataTop, _cw * _iHexMaxHBytes, dataHeight)
                : Rect.Empty;

            RequiredWidth = (int)Math.Ceiling(WidthForBytes(_iHexMaxHBytes));
            MinimumContentWidth = (int)Math.Ceiling(WidthForBytes(ClampBytesPerLine(MinBytesPerLine)));
            MaximumContentWidth = (int)Math.Ceiling(WidthForBytes(ClampBytesPerLine(MaxBytesPerLine)));

            SetVerticalByteCount(_ch > 0 ? (int)Math.Floor(dataHeight / _ch) : 0);
            _iHexMaxBytes = _iHexMaxHBytes * _iHexMaxVBytes;

            UpdateScrollSize();
            UpdateVisibilityBytes();
            if (_pendingScrollIndex.HasValue && _iHexMaxVBytes > 0)
            {
                long pending = _pendingScrollIndex.Value;
                _pendingScrollIndex = null;
                ScrollByteIntoView(pending);
            }
            UpdateCaret();
        }

        private void UpdateVisibilityBytes()
        {
            long length = _byteProvider?.Length ?? 0;
            if (IsRowFilterActive)
            {
                if (_filteredLogicalRows.Count == 0 || _scrollVpos >= _filteredLogicalRows.Count)
                {
                    _startByte = 0;
                    _endByte = -1;
                    return;
                }

                _startByte = _filteredLogicalRows[(int)_scrollVpos] * _iHexMaxHBytes;
                int lastVisRow = (int)Math.Min(_filteredLogicalRows.Count - 1, _scrollVpos + Math.Max(1, _iHexMaxVBytes) - 1);
                _endByte = Math.Min(length - 1, (_filteredLogicalRows[lastVisRow] + 1) * _iHexMaxHBytes - 1);
                return;
            }

            _startByte = _scrollVpos * _iHexMaxHBytes;
            _endByte = Math.Min(length - 1, _startByte + (long)_iHexMaxBytes - 1);
        }

        /// <summary>Row and column of a byte relative to the first visible byte. Rows above the view are negative.</summary>
        private (long Row, int Column) GetGridBytePoint(long byteIndex)
        {
            long row = byteIndex >= 0 ? byteIndex / _iHexMaxHBytes : -((-byteIndex + _iHexMaxHBytes - 1) / _iHexMaxHBytes);
            int column = (int)(byteIndex - row * _iHexMaxHBytes);
            return (row, column);
        }

        private Point GetBytePoint(long row, int column) => new(_recHex.X + 3 * _cw * column, _recHex.Y + row * _ch);

        private Point GetByteStringPoint(long row, int column) => new(_recStringView.X + _cw * column, _recStringView.Y + row * _ch);

        #endregion

        #region Scrolling

        private void VScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingScrollBar)
                return;
            PerformScrollToLine((long)Math.Round(e.NewValue));
        }

        private void UpdateScrollSize()
        {
            long totalLines = TotalVisualRows;
            if (totalLines > 0)
            {
                _scrollVmax = Math.Max(0, totalLines - _iHexMaxVBytes);
            }
            else
            {
                _scrollVmax = 0;
            }

            if (_scrollVpos > _scrollVmax)
                _scrollVpos = _scrollVmax;

            UpdateVScroll();
        }

        private void UpdateVScroll()
        {
            _updatingScrollBar = true;
            try
            {
                _vScrollBar.Maximum = _scrollVmax;
                _vScrollBar.ViewportSize = Math.Max(1, _iHexMaxVBytes);
                _vScrollBar.LargeChange = Math.Max(1, _iHexMaxVBytes);
                _vScrollBar.Value = _scrollVpos;
                var visibility = !VScrollBarVisible ? Visibility.Collapsed
                    : _scrollVmax > 0 ? Visibility.Visible : Visibility.Hidden;
                if (_vScrollBar.Visibility != visibility)
                    _vScrollBar.Visibility = visibility;
            }
            finally
            {
                _updatingScrollBar = false;
            }
        }

        private void PerformScrollToLine(long pos)
        {
            if (pos < 0 || pos > _scrollVmax || pos == _scrollVpos)
                return;

            _pendingScrollIndex = null;
            _scrollVpos = pos;

            UpdateVScroll();
            UpdateVisibilityBytes();
            UpdateCaret();
            InvalidateVisual();
        }

        /// <summary>Scrolls by <paramref name="lines"/>; negative scrolls up.</summary>
        private void PerformScrollLines(long lines)
        {
            if (lines == 0)
                return;
            PerformScrollToLine(Math.Clamp(_scrollVpos + lines, 0, _scrollVmax));
        }

        private void PerformScrollLineDown() => PerformScrollLines(1);
        private void PerformScrollLineUp() => PerformScrollLines(-1);
        private void PerformScrollPageDown() => PerformScrollLines(_iHexMaxVBytes);
        private void PerformScrollPageUp() => PerformScrollLines(-_iHexMaxVBytes);

        private void PerformScrollThumbPosition(long pos) => PerformScrollToLine(Math.Clamp(pos, 0, _scrollVmax));

        /// <summary>Scrolls the selection start byte into view.</summary>
        public void ScrollByteIntoView() => ScrollByteIntoView(_bytePos);

        /// <summary>Scrolls the given byte into view.</summary>
        public void ScrollByteIntoView(long index)
        {
            if (_byteProvider == null || _mode == InputMode.None || index < 0)
                return;

            index = Math.Clamp(index, 0, _byteProvider.Length);
            if (_iHexMaxVBytes <= 0)
            {
                _pendingScrollIndex = index;
                return;
            }

            _pendingScrollIndex = null;
            long logicalRow = index / _iHexMaxHBytes;
            long visualRow = FindVisualRowForLogicalRow(logicalRow);
            if (visualRow < 0)
                return;

            if (visualRow < _scrollVpos)
            {
                PerformScrollThumbPosition(visualRow);
            }
            else if (visualRow >= _scrollVpos + _iHexMaxVBytes)
            {
                PerformScrollThumbPosition(visualRow - (_iHexMaxVBytes - 1));
            }
        }

        #endregion

        #region Selection

        private void ReleaseSelection()
        {
            _selectionAnchor = _bytePos;
            _selectionActiveEnd = _bytePos;
            if (_selectionLength == 0)
                return;
            _selectionLength = 0;
            OnSelectionLengthChanged(EventArgs.Empty);

            UpdateCaret();
            InvalidateVisual();
        }

        /// <summary>Returns true if <see cref="SelectAll"/> can be invoked.</summary>
        public bool CanSelectAll() => IsEnabled && _byteProvider != null;

        /// <summary>Selects all bytes.</summary>
        public void SelectAll()
        {
            if (ByteProvider == null)
                return;
            Select(0, ByteProvider.Length);
        }

        /// <summary>Selects a range of bytes and scrolls its start into view.</summary>
        public void Select(long start, long length)
        {
            if (ByteProvider == null || !IsEnabled)
                return;

            long maxLen = _byteProvider.Length;
            start = Math.Clamp(start, 0, maxLen);
            length = Math.Clamp(length, 0, maxLen - start);

            InternalSelect(start, length);
            ScrollByteIntoView();
        }

        private void InternalSelect(long start, long length, bool syncAnchor = true)
        {
            if (_byteProvider != null)
            {
                long maxLen = _byteProvider.Length;
                start = Math.Clamp(start, 0, maxLen);
                length = Math.Clamp(length, 0, maxLen - start);
            }

            SetPosition(start, 0);
            SetSelectionLength(length);
            if (syncAnchor)
            {
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos + _selectionLength;
            }

            UpdateCaret();
            InvalidateVisual();
        }

        private void SetPosition(long bytePos) => SetPosition(bytePos, _byteCharacterPos);

        private void SetPosition(long bytePos, int byteCharacterPos)
        {
            if (_byteProvider != null)
            {
                long maxLen = _byteProvider.Length;
                bytePos = Math.Clamp(bytePos, 0, maxLen);
                byteCharacterPos = bytePos == maxLen || _mode == InputMode.String ? 0 : Math.Clamp(byteCharacterPos, 0, 1);
            }
            else
            {
                byteCharacterPos = 0;
            }

            _byteCharacterPos = byteCharacterPos;

            if (bytePos != _bytePos)
            {
                _bytePos = bytePos;
                CheckCurrentLineChanged();
                CheckCurrentPositionInLineChanged();

                OnSelectionStartChanged(EventArgs.Empty);

                _selectedRegion = FindHighlightRegion(_bytePos);
                if (_selectedRegion != null)
                    OnHighlightRegionSelected(EventArgs.Empty);
            }
        }

        private void SetSelectionLength(long selectionLength)
        {
            if (_byteProvider != null)
            {
                long maxSelection = Math.Max(0, _byteProvider.Length - Math.Max(0, _bytePos));
                selectionLength = Math.Clamp(selectionLength, 0, maxSelection);
            }
            else
            {
                selectionLength = 0;
            }

            if (selectionLength != _selectionLength)
            {
                _selectionLength = selectionLength;
                OnSelectionLengthChanged(EventArgs.Empty);
            }
        }

        private void SetHorizontalByteCount(int value)
        {
            value = ClampBytesPerLine(value);
            if (_iHexMaxHBytes == value)
                return;

            _iHexMaxHBytes = value;
            if (IsRowFilterActive)
            {
                RebuildFilteredRows();
                UpdateSearchStatusUi();
                OnPropertyChanged(nameof(FilteredRowCount));
            }
            CheckCurrentLineChanged();
            CheckCurrentPositionInLineChanged();
            OnHorizontalByteCountChanged(EventArgs.Empty);
        }

        private void SetVerticalByteCount(int value)
        {
            if (_iHexMaxVBytes == value)
                return;

            _iHexMaxVBytes = value;
            OnVerticalByteCountChanged(EventArgs.Empty);
        }

        private void CheckCurrentLineChanged()
        {
            long currentLine = _byteProvider == null || _bytePos < 0 ? 0 : _bytePos / _iHexMaxHBytes + 1;
            if (currentLine != _currentLine)
            {
                _currentLine = currentLine;
                OnCurrentLineChanged(EventArgs.Empty);
            }
        }

        private void CheckCurrentPositionInLineChanged()
        {
            int currentPositionInLine = _byteProvider == null || _bytePos < 0 ? 0 : GetGridBytePoint(_bytePos).Column + 1;
            if (currentPositionInLine != _currentPositionInLine)
            {
                _currentPositionInLine = currentPositionInLine;
                OnCurrentPositionInLineChanged(EventArgs.Empty);
            }
        }

        #endregion

        #region Highlights

        /// <summary>Highlights a byte range with the given colours. Overlapping regions are merged.</summary>
        public void Highlight(long start, long size, Color foreColor, Color backColor, string label = null) =>
            HighlightCore(start, size, foreColor, backColor, label, useDefaultColors: false);

        /// <summary>Highlights a byte range with <see cref="HighlightForeColor"/> and <see cref="HighlightBackColor"/>.</summary>
        public void Highlight(long start, long size) =>
            HighlightCore(start, size, HighlightForeColor, HighlightBackColor, label: null, useDefaultColors: true);

        private void HighlightCore(long start, long size, Color foreColor, Color backColor, string label, bool useDefaultColors)
        {
            if (size <= 0)
                return;

            if (start < 0)
            {
                size += start;
                start = 0;
                if (size <= 0)
                    return;
            }

            long end = start > long.MaxValue - (size - 1) ? long.MaxValue : start + size - 1;
            var region = new HexBoxHighlightRegion
            {
                Start = start,
                End = end,
                ForeColor = foreColor,
                BackColor = backColor,
                Label = label,
                UseDefaultColors = useDefaultColors
            };

            int existingIndex = _highlightRegions.IndexOf(region);
            if (existingIndex >= 0)
            {
                HexBoxHighlightRegion existing = _highlightRegions[existingIndex];
                if (existing.ForeColor == foreColor && existing.BackColor == backColor
                    && existing.Label == label && existing.UseDefaultColors == useDefaultColors)
                {
                    return;
                }
                existing.ForeColor = foreColor;
                existing.BackColor = backColor;
                existing.Label = label;
                existing.UseDefaultColors = useDefaultColors;
                InvalidateVisual();
                return;
            }

            for (int i = _highlightRegions.Count - 1; i >= 0; i--)
            {
                HexBoxHighlightRegion candidate = _highlightRegions[i];
                if (candidate.Overlaps(region))
                {
                    region.Merge(candidate);
                    _highlightRegions.RemoveAt(i);
                }
            }

            int insertIndex = FindHighlightInsertIndex(region.Start);
            _highlightRegions.Insert(insertIndex, region);
            if (_bytePos >= 0 && region.IsWithin(_bytePos))
                _selectedRegion = region;

            OnHighlightRegionAdded(EventArgs.Empty);
            InvalidateVisual();
        }

        private int FindHighlightInsertIndex(long start)
        {
            int lo = 0, hi = _highlightRegions.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                if (_highlightRegions[mid].Start < start)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }

        /// <summary>Binary-searches the sorted disjoint highlight regions for <paramref name="pos"/>.</summary>
        private HexBoxHighlightRegion FindHighlightRegion(long pos)
        {
            int lo = 0, hi = _highlightRegions.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                HexBoxHighlightRegion r = _highlightRegions[mid];
                if (pos < r.Start)
                    hi = mid - 1;
                else if (pos > r.End)
                    lo = mid + 1;
                else
                    return r;
            }
            return null;
        }

        /// <summary>Removes the highlight region containing <paramref name="pos"/>.</summary>
        public void Unhighlight(long pos)
        {
            HexBoxHighlightRegion found = FindHighlightRegion(pos);
            if (found != null)
            {
                _highlightRegions.Remove(found);
                if (ReferenceEquals(_selectedRegion, found))
                    _selectedRegion = null;
                InvalidateVisual();
            }
        }

        /// <summary>Removes the highlight region at the caret.</summary>
        public void Unhighlight() => Unhighlight(_bytePos);

        /// <summary>Removes all highlight regions.</summary>
        public void UnhighlightAll()
        {
            if (_highlightRegions.Count == 0)
                return;
            _highlightRegions.Clear();
            _selectedRegion = null;
            InvalidateVisual();
        }

        /// <summary>Highlights the selected bytes.</summary>
        public void HighlightSelected()
        {
            if (SelectionLength > 0)
                Highlight(SelectionStart, SelectionLength);
        }

        #endregion

        #region Properties

        /// <summary>Redraws the control. Call after changing the byte provider's contents from outside.</summary>
        public void Refresh()
        {
            foreach (HexBoxHighlightRegion region in _highlightRegions)
            {
                if (region.UseDefaultColors)
                {
                    region.ForeColor = _hlForeColor;
                    region.BackColor = _hlBackColor;
                }
            }

            InvalidateMeasure();
            InvalidateVisual();
            _caret.InvalidateVisual();
        }

        /// <summary>Gets or sets the byte provider being displayed.</summary>
        public IByteProvider ByteProvider
        {
            get => _byteProvider;
            set
            {
                if (_byteProvider == value)
                    return;

                _mode = value == null ? InputMode.None : InputMode.Hex;

                if (_byteProvider != null)
                {
                    _byteProvider.LengthChanged -= ByteProvider_LengthChanged;
                    _byteProvider.Changed -= ByteProvider_Changed;
                }

                _byteProvider = value;
                if (_byteProvider != null)
                {
                    _byteProvider.LengthChanged += ByteProvider_LengthChanged;
                    _byteProvider.Changed += ByteProvider_Changed;
                }

                _highlightRegions.Clear();
                _selectedRegion = null;
                _scrollVpos = 0;
                _pendingScrollIndex = null;

                if (value == null)
                {
                    // Do not raise selection events when clearing.
                    _bytePos = -1;
                    _byteCharacterPos = 0;
                    _selectionLength = 0;
                    _selectionAnchor = -1;
                    _selectionActiveEnd = -1;
                }
                else
                {
                    SetPosition(0, 0);
                    SetSelectionLength(0);
                    _selectionAnchor = 0;
                    _selectionActiveEnd = 0;
                }

                CheckCurrentLineChanged();
                CheckCurrentPositionInLineChanged();

                RefreshSearchMatches(preservePosition: true);
                UpdateRectanglePositioning();
                InvalidateMeasure();
                InvalidateVisual();

                OnByteProviderChanged(EventArgs.Empty);
            }
        }

        private void ByteProvider_LengthChanged(object sender, EventArgs e)
        {
            ClampSelectionToLength();
            RefreshSearchMatches(preservePosition: true);
            UpdateRectanglePositioning();
            InvalidateMeasure();
            InvalidateVisual();
        }

        private void ClampSelectionToLength()
        {
            if (_byteProvider == null)
                return;

            long length = _byteProvider.Length;
            long clampedPos = Math.Clamp(_bytePos, 0, length);
            int clampedCp = clampedPos == length || _mode == InputMode.String ? 0 : Math.Clamp(_byteCharacterPos, 0, 1);
            SetPosition(clampedPos, clampedCp);

            long clampedSel = Math.Clamp(_selectionLength, 0, Math.Max(0, length - _bytePos));
            SetSelectionLength(clampedSel);

            if (_selectionLength == 0)
            {
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos;
            }
            else
            {
                _selectionAnchor = Math.Clamp(_selectionAnchor, 0, length);
                _selectionActiveEnd = Math.Clamp(_selectionActiveEnd, 0, length);
                if (Math.Min(_selectionAnchor, _selectionActiveEnd) != _bytePos
                    || Math.Abs(_selectionActiveEnd - _selectionAnchor) != _selectionLength)
                {
                    _selectionAnchor = _bytePos;
                    _selectionActiveEnd = _bytePos + _selectionLength;
                }
            }
        }

        private void ByteProvider_Changed(object sender, EventArgs e)
        {
            foreach (HexBoxHighlightRegion region in _highlightRegions)
            {
                if (region.UseDefaultColors)
                {
                    region.ForeColor = _hlForeColor;
                    region.BackColor = _hlBackColor;
                }
            }

            RefreshSearchMatches(preservePosition: true);
            InvalidateMeasure();
            InvalidateVisual();
            _caret.InvalidateVisual();
        }

        /// <summary>Gets or sets whether the data can be edited.</summary>
        public bool ReadOnly
        {
            get => _readOnly;
            set
            {
                if (_readOnly == value)
                    return;
                _readOnly = value;
                OnReadOnlyChanged(EventArgs.Empty);
                InvalidateVisual();
            }
        }
        private bool _readOnly;

        /// <summary>Bytes per line when <see cref="UseFixedBytesPerLine"/> is true.</summary>
        public int BytesPerLine
        {
            get => _bytesPerLine;
            set
            {
                if (_bytesPerLine == value)
                    return;
                _bytesPerLine = value;
                OnBytesPerLineChanged(EventArgs.Empty);
                OnLayoutPropertyChanged();
            }
        }
        private int _bytesPerLine = 16;

        /// <summary>Byte count between group separator lines.</summary>
        public int GroupSize
        {
            get => _groupSize;
            set
            {
                if (_groupSize == value)
                    return;
                _groupSize = value;
                OnGroupSizeChanged(EventArgs.Empty);
                InvalidateVisual();
            }
        }
        private int _groupSize = 4;

        /// <summary>When true, <see cref="BytesPerLine"/> sets the bytes per line instead of the control width.</summary>
        public bool UseFixedBytesPerLine
        {
            get => _useFixedBytesPerLine;
            set
            {
                if (_useFixedBytesPerLine == value)
                    return;
                _useFixedBytesPerLine = value;
                OnUseFixedBytesPerLineChanged(EventArgs.Empty);
                OnLayoutPropertyChanged();
            }
        }
        private bool _useFixedBytesPerLine;

        /// <summary>Gets or sets whether the vertical scrollbar is shown. It is hidden while everything fits.</summary>
        public bool VScrollBarVisible
        {
            get => _vScrollBarVisible;
            set
            {
                if (_vScrollBarVisible == value)
                    return;
                _vScrollBarVisible = value;
                OnLayoutPropertyChanged();
                OnVScrollBarVisibleChanged(EventArgs.Empty);
            }
        }
        private bool _vScrollBarVisible;

        /// <summary>The vertical scrollbar. It uses the theme's scrollbar style.</summary>
        public ScrollBar VScrollBar => _vScrollBar;

        public bool GroupSeparatorVisible
        {
            get => _groupSeparatorVisible;
            set
            {
                if (_groupSeparatorVisible == value)
                    return;
                _groupSeparatorVisible = value;
                OnGroupSeparatorVisibleChanged(EventArgs.Empty);
                InvalidateVisual();
            }
        }
        private bool _groupSeparatorVisible;

        /// <summary>Gets or sets whether the column offset header row is shown.</summary>
        public bool ColumnInfoVisible
        {
            get => _columnInfoVisible;
            set
            {
                if (_columnInfoVisible == value)
                    return;
                _columnInfoVisible = value;
                OnColumnInfoVisibleChanged(EventArgs.Empty);
                OnLayoutPropertyChanged();
            }
        }
        private bool _columnInfoVisible;

        /// <summary>Gets or sets whether the line offset column is shown.</summary>
        public bool LineInfoVisible
        {
            get => _lineInfoVisible;
            set
            {
                if (_lineInfoVisible == value)
                    return;
                _lineInfoVisible = value;
                OnLineInfoVisibleChanged(EventArgs.Empty);
                OnLayoutPropertyChanged();
            }
        }
        private bool _lineInfoVisible;

        /// <summary>Value added to the line offsets shown in the line info column.</summary>
        public long LineInfoOffset
        {
            get => _lineInfoOffset;
            set
            {
                if (_lineInfoOffset == value)
                    return;
                _lineInfoOffset = value;
                OnLayoutPropertyChanged();
            }
        }
        private long _lineInfoOffset;

        /// <summary>Gets or sets whether the string (character) view is shown beside the hex view.</summary>
        public bool StringViewVisible
        {
            get => _stringViewVisible;
            set
            {
                if (_stringViewVisible == value)
                    return;
                _stringViewVisible = value;
                if (!value && _mode == InputMode.String)
                    _mode = InputMode.Hex;
                OnStringViewVisibleChanged(EventArgs.Empty);
                OnLayoutPropertyChanged();
            }
        }
        private bool _stringViewVisible;

        public HexCasing HexCasing
        {
            get => _hexCasing;
            set
            {
                if (_hexCasing == value)
                    return;
                _hexCasing = value;
                OnHexCasingChanged(EventArgs.Empty);
                InvalidateVisual();
                _caret.InvalidateVisual();
            }
        }
        private HexCasing _hexCasing = HexCasing.Upper;

        /// <summary>Gets or sets the caret / selection start byte.</summary>
        public long SelectionStart
        {
            get => _bytePos;
            set
            {
                if (_byteProvider == null)
                    return;

                SetPosition(value, 0);
                SetSelectionLength(_selectionLength);
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos + _selectionLength;
                ScrollByteIntoView();
                UpdateCaret();
                InvalidateVisual();
            }
        }

        /// <summary>Gets or sets the number of selected bytes.</summary>
        public long SelectionLength
        {
            get => _selectionLength;
            set
            {
                if (_byteProvider == null)
                    return;

                SetSelectionLength(value);
                _selectionAnchor = _bytePos;
                _selectionActiveEnd = _bytePos + _selectionLength;
                ScrollByteIntoView();
                UpdateCaret();
                InvalidateVisual();
            }
        }

        public Color BackColor
        {
            get => _backColor;
            set { _backColor = value; InvalidateVisual(); _caret.InvalidateVisual(); }
        }
        private Color _backColor = Colors.White;

        public Color ForeColor
        {
            get => _foreColor;
            set { _foreColor = value; InvalidateVisual(); _caret.InvalidateVisual(); }
        }
        private Color _foreColor = Colors.Black;

        /// <summary>Background while the control is disabled.</summary>
        public Color BackColorDisabled
        {
            get => _backColorDisabled;
            set { _backColorDisabled = value; InvalidateVisual(); }
        }
        private Color _backColorDisabled = Colors.WhiteSmoke;

        /// <summary>Colour of the line and column info. Transparent means <see cref="ForeColor"/>.</summary>
        public Color InfoForeColor
        {
            get => _infoForeColor;
            set { _infoForeColor = value; InvalidateVisual(); }
        }
        private Color _infoForeColor = Colors.Gray;

        public Color SelectionBackColor
        {
            get => _selectionBackColor;
            set { _selectionBackColor = value; InvalidateVisual(); }
        }
        private Color _selectionBackColor = Colors.Blue;

        public Color SelectionForeColor
        {
            get => _selectionForeColor;
            set { _selectionForeColor = value; InvalidateVisual(); }
        }
        private Color _selectionForeColor = Colors.White;

        public Color HighlightForeColor
        {
            get => _hlForeColor;
            set { _hlForeColor = value; InvalidateVisual(); }
        }
        private Color _hlForeColor = Colors.Black;

        public Color HighlightBackColor
        {
            get => _hlBackColor;
            set { _hlBackColor = value; InvalidateVisual(); }
        }
        private Color _hlBackColor = Colors.Yellow;

        /// <summary>Gets or sets whether the selection is mirrored as a shadow in the inactive view.</summary>
        public bool ShadowSelectionVisible
        {
            get => _shadowSelectionVisible;
            set
            {
                if (_shadowSelectionVisible == value)
                    return;
                _shadowSelectionVisible = value;
                InvalidateVisual();
            }
        }
        private bool _shadowSelectionVisible = true;

        /// <summary>Colour of the shadow selection. Should be translucent.</summary>
        public Color ShadowSelectionColor
        {
            get => _shadowSelectionColor;
            set { _shadowSelectionColor = value; InvalidateVisual(); }
        }
        private Color _shadowSelectionColor = Color.FromArgb(100, 60, 188, 255);

        /// <summary>Size of one character cell, in DIPs.</summary>
        public Size CharSize
        {
            get => _charSize;
            private set
            {
                if (_charSize == value)
                    return;
                _charSize = value;
                CharSizeChanged?.Invoke(this, EventArgs.Empty);
                OnPropertyChanged();
            }
        }
        private Size _charSize;

        /// <summary>Width needed to show the current bytes per line, in DIPs.</summary>
        public int RequiredWidth
        {
            get => _requiredWidth;
            private set
            {
                if (_requiredWidth == value)
                    return;
                _requiredWidth = value;
                RequiredWidthChanged?.Invoke(this, EventArgs.Empty);
                OnPropertyChanged();
            }
        }
        private int _requiredWidth;

        /// <summary>Width needed to show <see cref="MinBytesPerLine"/> bytes per line, in DIPs. Hosts bind column widths to it.</summary>
        public int MinimumContentWidth
        {
            get => _minimumContentWidth;
            private set => SetProperty(ref _minimumContentWidth, value);
        }
        private int _minimumContentWidth;

        /// <summary>Width needed to show <see cref="MaxBytesPerLine"/> bytes per line, in DIPs. Hosts bind column widths to it.</summary>
        public int MaximumContentWidth
        {
            get => _maximumContentWidth;
            private set => SetProperty(ref _maximumContentWidth, value);
        }
        private int _maximumContentWidth;

        /// <summary>Fewest bytes per line.</summary>
        public int MinBytesPerLine
        {
            get => _minBytesPerLine;
            set
            {
                if (_minBytesPerLine == value)
                    return;
                _minBytesPerLine = value;
                OnLayoutPropertyChanged();
            }
        }
        private int _minBytesPerLine;

        /// <summary>Most bytes per line.</summary>
        public int MaxBytesPerLine
        {
            get => _maxBytesPerLine;
            set
            {
                if (_maxBytesPerLine == value)
                    return;
                _maxBytesPerLine = value;
                OnLayoutPropertyChanged();
            }
        }
        private int _maxBytesPerLine = 0x64;

        /// <summary>Bytes drawn per line.</summary>
        public int HorizontalByteCount => _iHexMaxHBytes;

        /// <summary>Whole lines that fit vertically.</summary>
        public int VerticalByteCount => _iHexMaxVBytes;

        /// <summary>1-based line of the caret.</summary>
        public long CurrentLine => _currentLine;
        private long _currentLine;

        /// <summary>1-based column of the caret.</summary>
        public long CurrentPositionInLine => _currentPositionInLine;
        private int _currentPositionInLine;

        /// <summary>Gets or sets insert mode. When off, typing overwrites bytes.</summary>
        public bool InsertActive
        {
            get => _insertActive;
            set
            {
                if (_insertActive == value)
                    return;
                _insertActive = value;
                UpdateCaret();
                OnInsertActiveChanged(EventArgs.Empty);
            }
        }
        private bool _insertActive;

        /// <summary>Converts between bytes and the characters of the string view.</summary>
        public IHexBoxCharConverter ByteCharConverter
        {
            get => _byteCharConverter ??= DefaultHexBoxCharConverter.Instance;
            set
            {
                if (value != null && value != _byteCharConverter)
                {
                    _byteCharConverter = value;
                    InvalidateVisual();
                }
            }
        }
        private IHexBoxCharConverter _byteCharConverter;

        /// <summary>The highlight region containing the caret, if any.</summary>
        public HexBoxHighlightRegion SelectedRegion => _selectedRegion;

        #endregion

        #region Event raisers

        protected virtual void OnInsertActiveChanged(EventArgs e) => InsertActiveChanged?.Invoke(this, e);
        protected virtual void OnReadOnlyChanged(EventArgs e) => ReadOnlyChanged?.Invoke(this, e);
        protected virtual void OnByteProviderChanged(EventArgs e) => ByteProviderChanged?.Invoke(this, e);
        protected virtual void OnSelectionStartChanged(EventArgs e) => SelectionStartChanged?.Invoke(this, e);
        protected virtual void OnSelectionLengthChanged(EventArgs e) => SelectionLengthChanged?.Invoke(this, e);
        protected virtual void OnLineInfoVisibleChanged(EventArgs e) => LineInfoVisibleChanged?.Invoke(this, e);
        protected virtual void OnColumnInfoVisibleChanged(EventArgs e) => ColumnInfoVisibleChanged?.Invoke(this, e);
        protected virtual void OnGroupSeparatorVisibleChanged(EventArgs e) => GroupSeparatorVisibleChanged?.Invoke(this, e);
        protected virtual void OnStringViewVisibleChanged(EventArgs e) => StringViewVisibleChanged?.Invoke(this, e);
        protected virtual void OnUseFixedBytesPerLineChanged(EventArgs e) => UseFixedBytesPerLineChanged?.Invoke(this, e);
        protected virtual void OnGroupSizeChanged(EventArgs e) => GroupSizeChanged?.Invoke(this, e);
        protected virtual void OnBytesPerLineChanged(EventArgs e) => BytesPerLineChanged?.Invoke(this, e);
        protected virtual void OnVScrollBarVisibleChanged(EventArgs e) => VScrollBarVisibleChanged?.Invoke(this, e);
        protected virtual void OnHexCasingChanged(EventArgs e) => HexCasingChanged?.Invoke(this, e);
        protected virtual void OnHorizontalByteCountChanged(EventArgs e) => HorizontalByteCountChanged?.Invoke(this, e);
        protected virtual void OnVerticalByteCountChanged(EventArgs e) => VerticalByteCountChanged?.Invoke(this, e);
        protected virtual void OnCurrentLineChanged(EventArgs e) => CurrentLineChanged?.Invoke(this, e);
        protected virtual void OnCurrentPositionInLineChanged(EventArgs e) => CurrentPositionInLineChanged?.Invoke(this, e);
        protected virtual void OnCopied(EventArgs e) => Copied?.Invoke(this, e);
        protected virtual void OnCopiedHex(EventArgs e) => CopiedHex?.Invoke(this, e);
        protected virtual void OnHighlightRegionAdded(EventArgs e) => HighlightRegionAdded?.Invoke(this, e);
        protected virtual void OnHighlightRegionSelected(EventArgs e) => HighlightRegionSelected?.Invoke(this, e);

        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        #endregion
    }
}
