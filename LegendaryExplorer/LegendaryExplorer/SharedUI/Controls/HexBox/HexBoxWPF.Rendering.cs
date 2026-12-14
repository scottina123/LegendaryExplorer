using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace LegendaryExplorer.SharedUI.Controls
{
    public partial class HexBoxWPF
    {
        #region Character metrics

        private GlyphTypeface _glyphTypeface;
        private double _emSize;
        private double _pixelsPerDip = 1;
        /// <summary>Character cell width, DIPs.</summary>
        private double _cw = 8;
        /// <summary>Character cell height, DIPs.</summary>
        private double _ch = 16;
        /// <summary>Distance from the top of a cell to the text baseline, DIPs.</summary>
        private double _baselineOffset = 12;
        private bool _metricsValid;
        private readonly Dictionary<char, (ushort Glyph, double Advance)> _glyphCache = new();
        private readonly Dictionary<Color, SolidColorBrush> _brushCache = new();

        private void InvalidateCharMetrics()
        {
            _metricsValid = false;
            UpdateRectanglePositioning();
            InvalidateMeasure();
            InvalidateVisual();
            _caret.InvalidateVisual();
        }

        private void EnsureCharMetrics()
        {
            if (!_metricsValid)
                UpdateCharMetrics();
        }

        private void UpdateCharMetrics()
        {
            _metricsValid = true;
            _glyphCache.Clear();
            _pixelsPerDip = Math.Max(0.25, (float)VisualTreeHelper.GetDpi(this).PixelsPerDip);
            _emSize = FontSize > 0 ? FontSize : 12;
            _glyphTypeface = ResolveGlyphTypeface(FontFamily);

            double maxAdvance = 0;
            double glyphBoxHeight = _emSize * 1.25;
            double lineHeight = glyphBoxHeight;
            double baseline = _emSize;
            if (_glyphTypeface != null)
            {
                foreach (char c in "0123456789ABCDEFabcdef")
                {
                    if (_glyphTypeface.CharacterToGlyphMap.TryGetValue(c, out ushort glyph))
                        maxAdvance = Math.Max(maxAdvance, _glyphTypeface.AdvanceWidths[glyph]);
                }
                if (_glyphTypeface.Height > 0)
                {
                    glyphBoxHeight = _glyphTypeface.Height * _emSize;
                    lineHeight = Math.Max(_glyphTypeface.Height, FontFamily?.LineSpacing ?? 0) * _emSize;
                    baseline = _glyphTypeface.Baseline * _emSize;
                }
            }
            if (maxAdvance <= 0)
                maxAdvance = 0.6;
            if (lineHeight <= 0)
                lineHeight = _emSize * 1.25;

            _cw = Math.Max(1, SnapUp(maxAdvance * _emSize));
            _ch = Math.Max(1, SnapUp(lineHeight));
            // Centre the font's ascent+descent box vertically in the cell.
            _baselineOffset = (_ch - glyphBoxHeight) / 2 + baseline;
            CharSize = new Size(_cw, _ch);
        }

        private static GlyphTypeface ResolveGlyphTypeface(FontFamily family)
        {
            if (family != null && TryGetGlyphTypeface(family, out var glyphTypeface))
                return glyphTypeface;
            foreach (string fallback in new[] { "Segoe UI", "Consolas", "Arial" })
            {
                if (TryGetGlyphTypeface(new FontFamily(fallback), out glyphTypeface))
                    return glyphTypeface;
            }
            return null;
        }

        private static bool TryGetGlyphTypeface(FontFamily family, out GlyphTypeface glyphTypeface)
        {
            try
            {
                return new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out glyphTypeface);
            }
            catch
            {
                glyphTypeface = null;
                return false;
            }
        }

        private double SnapUp(double value) => Math.Ceiling(value * _pixelsPerDip) / _pixelsPerDip;

        private double Snap(double value) => Math.Round(value * _pixelsPerDip) / _pixelsPerDip;

        private (ushort Glyph, double Advance) GetGlyph(char c)
        {
            if (_glyphCache.TryGetValue(c, out var cached))
                return cached;

            var map = _glyphTypeface.CharacterToGlyphMap;
            if (!map.TryGetValue(c, out ushort glyph) && !map.TryGetValue('.', out glyph))
                glyph = 0;
            var result = (glyph, _glyphTypeface.AdvanceWidths[glyph] * _emSize);
            _glyphCache[c] = result;
            return result;
        }

        /// <summary>X origin that centres a character's glyph in the cell starting at <paramref name="cellX"/>.</summary>
        private double GlyphOrigin(double cellX, double advance) => Snap(cellX + (_cw - advance) / 2);

        private SolidColorBrush GetBrush(Color color)
        {
            if (!_brushCache.TryGetValue(color, out var brush))
            {
                if (_brushCache.Count > 64)
                    _brushCache.Clear();
                brush = new SolidColorBrush(color);
                brush.Freeze();
                _brushCache[color] = brush;
            }
            return brush;
        }

        private void FormatByte(byte b, Span<char> destination) =>
            b.TryFormat(destination, out _, _hexCasing == HexCasing.Lower ? "x2" : "X2", CultureInfo.CurrentCulture);

        #endregion

        #region Glyph run builder

        /// <summary>
        /// Collects glyphs for one text line, grouped by brush, and draws each group as a single <see cref="GlyphRun"/>.
        /// Glyphs added for one brush must have increasing x.
        /// </summary>
        private sealed class GlyphLineBuilder
        {
            private sealed class Run
            {
                public Brush Brush;
                public readonly List<ushort> Glyphs = new();
                public readonly List<double> Xs = new();
                public readonly List<double> Advances = new();
            }

            private readonly List<Run> _runs = new();
            private int _used;

            public void Add(Brush brush, ushort glyph, double x, double advance)
            {
                Run run = null;
                for (int i = 0; i < _used; i++)
                {
                    if (ReferenceEquals(_runs[i].Brush, brush)
                        && (_runs[i].Xs.Count == 0 || x >= _runs[i].Xs[^1]))
                    {
                        run = _runs[i];
                        break;
                    }
                }
                if (run == null)
                {
                    if (_used == _runs.Count)
                        _runs.Add(new Run());
                    run = _runs[_used++];
                    run.Brush = brush;
                }
                run.Glyphs.Add(glyph);
                run.Xs.Add(x);
                run.Advances.Add(advance);
            }

            public void Flush(DrawingContext dc, GlyphTypeface glyphTypeface, double emSize, float pixelsPerDip, double baselineY)
            {
                for (int i = 0; i < _used; i++)
                {
                    Run run = _runs[i];
                    int count = run.Glyphs.Count;
                    if (count > 0)
                    {
                        var advances = new double[count];
                        for (int g = 0; g < count - 1; g++)
                            advances[g] = Math.Max(0, run.Xs[g + 1] - run.Xs[g]);
                        advances[count - 1] = run.Advances[count - 1];

                        var glyphRun = new GlyphRun(glyphTypeface, 0, false, emSize, pixelsPerDip, run.Glyphs.ToArray(),
                            new Point(run.Xs[0], baselineY), advances, null, null, null, null, null, null);
                        dc.DrawGlyphRun(run.Brush, glyphRun);
                    }
                    run.Glyphs.Clear();
                    run.Xs.Clear();
                    run.Advances.Clear();
                    run.Brush = null;
                }
                _used = 0;
            }
        }

        private readonly GlyphLineBuilder _hexLine = new();
        private readonly GlyphLineBuilder _stringLine = new();
        private readonly GlyphLineBuilder _infoLine = new();
        private readonly GlyphLineBuilder _caretLine = new();

        private void AddChar(GlyphLineBuilder builder, Brush brush, char c, double cellX)
        {
            var (glyph, advance) = GetGlyph(c);
            builder.Add(brush, glyph, GlyphOrigin(cellX, advance), advance);
        }

        private void FlushLine(DrawingContext dc, GlyphLineBuilder builder, double cellTop) =>
            builder.Flush(dc, _glyphTypeface, _emSize, (float)_pixelsPerDip, Snap(cellTop + _baselineOffset));

        #endregion

        #region Painting

        protected override void OnRender(DrawingContext dc)
        {
            EnsureCharMetrics();

            var bounds = new Rect(RenderSize);
            double border = BorderThickness;
            dc.DrawRectangle(GetBrush(IsEnabled ? _backColor : _backColorDisabled), null, bounds);
            if (border > 0 && BorderBrush != null && bounds.Width > 2 * border && bounds.Height > 2 * border)
            {
                var pen = new Pen(BorderBrush, border);
                pen.Freeze();
                dc.DrawRectangle(null, pen, new Rect(border / 2, border / 2, bounds.Width - border, bounds.Height - border));
            }

            if (_byteProvider == null || _glyphTypeface == null || _recContent.IsEmpty || _recContent.Width <= 0 || _recContent.Height <= 0)
                return;

            dc.PushClip(_contentClip ?? new RectangleGeometry(_recContent));

            UpdateVisibilityBytes();

            if (_lineInfoVisible)
                PaintLineInfo(dc);

            PaintHexAndStringView(dc);

            if (_stringViewVisible && _shadowSelectionVisible)
                PaintCurrentBytesSign(dc);

            if (_columnInfoVisible)
                PaintHeaderRow(dc);

            if (_groupSeparatorVisible)
                PaintColumnSeparator(dc);

            dc.Pop();
        }

        private Color EffectiveInfoColor => _infoForeColor.A != 0 ? _infoForeColor : _foreColor;

        private void PaintLineInfo(DrawingContext dc)
        {
            Brush brush = GetBrush(EffectiveInfoColor);
            int numDigits = _lineInfoNumDigits;
            Span<char> formatted = numDigits <= 32 ? stackalloc char[numDigits] : new char[numDigits];
            string format = (_hexCasing == HexCasing.Lower ? "x" : "X") + numDigits.ToString(CultureInfo.InvariantCulture);

            long length = _byteProvider.Length;
            long lastVisibleByte = Math.Min(length - 1, _startByte + (long)_iHexMaxHBytes * (_iHexMaxVBytes + 1) - 1);
            long maxLine = length == 0 || lastVisibleByte < _startByte
                ? 1
                : (lastVisibleByte - _startByte) / _iHexMaxHBytes + 1;
            maxLine = Math.Min(maxLine, _iHexMaxVBytes + 1);

            for (long i = 0; i < maxLine; i++)
            {
                long firstLineByte = _startByte + _iHexMaxHBytes * i + _lineInfoOffset;
                if (firstLineByte < 0 || !firstLineByte.TryFormat(formatted, out int written, format, CultureInfo.InvariantCulture) || written != numDigits)
                    formatted.Fill('~');

                double y = _recLineInfo.Y + i * _ch;
                for (int d = 0; d < numDigits; d++)
                    AddChar(_infoLine, brush, formatted[d], _recLineInfo.X + d * _cw);
                FlushLine(dc, _infoLine, y);
            }
        }

        private void PaintHeaderRow(DrawingContext dc)
        {
            Brush brush = GetBrush(EffectiveInfoColor);
            Span<char> hexChars = stackalloc char[2];
            for (int col = 0; col < _iHexMaxHBytes; col++)
            {
                FormatByte((byte)(col & 0xFF), hexChars);
                double x = _recColumnInfo.X + 3 * _cw * col;
                AddChar(_infoLine, brush, hexChars[0], x);
                AddChar(_infoLine, brush, hexChars[1], x + _cw);
            }
            FlushLine(dc, _infoLine, _recColumnInfo.Y + 2);
        }

        private void PaintColumnSeparator(DrawingContext dc)
        {
            if (_groupSize <= 0)
                return;

            var pen = new Pen(GetBrush(EffectiveInfoColor), 1 / _pixelsPerDip);
            pen.Freeze();
            double halfPixel = 0.5 / _pixelsPerDip;
            for (int col = _groupSize; col < _iHexMaxHBytes; col += _groupSize)
            {
                double x = Snap(_recColumnInfo.X + 3 * _cw * col - _cw / 2) + halfPixel;
                dc.DrawLine(pen, new Point(x, _recColumnInfo.Y), new Point(x, _recColumnInfo.Y + _recColumnInfo.Height + _recHex.Height));
                if (_stringViewVisible)
                {
                    double sx = Snap(_recStringView.X + _cw * col) + halfPixel;
                    dc.DrawLine(pen, new Point(sx, _recHex.Y), new Point(sx, _recHex.Y + _recHex.Height));
                }
            }
        }

        private void PaintHexAndStringView(DrawingContext dc)
        {
            Brush brush = GetBrush(IsEnabled ? _foreColor : Colors.Gray);
            Brush selBrush = GetBrush(_selectionForeColor);
            Brush selBrushBack = GetBrush(_selectionBackColor);

            bool hexActive = _mode != InputMode.String;
            bool stringActive = _mode == InputMode.String;

            long length = _byteProvider.Length;
            long lastByte = Math.Min(length - 1, _startByte + (long)_iHexMaxHBytes * (_iHexMaxVBytes + 1) - 1);
            if (lastByte < _startByte)
                return;

            Span<char> hexChars = stackalloc char[2];
            long currentRow = 0;
            double rowTop = _recHex.Y;

            long selStart = _bytePos;
            long selEnd = _bytePos + _selectionLength - 1;
            IHexBoxCharConverter converter = ByteCharConverter;

            // Regions are sorted and disjoint, so a cursor advances in O(1) amortized time per byte.
            int hlIndex = 0;
            if (_highlightRegions.Count > 0)
            {
                int lo = 0, hi = _highlightRegions.Count;
                while (lo < hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    if (_highlightRegions[mid].End < _startByte)
                        lo = mid + 1;
                    else
                        hi = mid;
                }
                hlIndex = lo;
            }

            for (long i = _startByte; i <= lastByte; i++)
            {
                long counter = i - _startByte;
                long row = counter / _iHexMaxHBytes;
                int col = (int)(counter - row * _iHexMaxHBytes);
                if (row != currentRow)
                {
                    FlushLine(dc, _hexLine, rowTop);
                    FlushLine(dc, _stringLine, rowTop);
                    currentRow = row;
                    rowTop = _recHex.Y + row * _ch;
                }

                byte b = _byteProvider.ReadByte(i);
                FormatByte(b, hexChars);
                bool isSelectedByte = _selectionLength != 0 && i >= selStart && i <= selEnd;
                while (hlIndex < _highlightRegions.Count && _highlightRegions[hlIndex].End < i)
                    hlIndex++;
                HexBoxHighlightRegion hl = hlIndex < _highlightRegions.Count && _highlightRegions[hlIndex].IsWithin(i)
                    ? _highlightRegions[hlIndex]
                    : null;

                // Hex view
                double hexX = _recHex.X + 3 * _cw * col;
                Brush hexBrush = brush;
                if (isSelectedByte && hexActive)
                {
                    FillCell(dc, selBrushBack, hexX, rowTop, col, fillTrailingGap: i < selEnd);
                    hexBrush = selBrush;
                }
                else if (hl != null)
                {
                    bool nextIsSelected = _selectionLength != 0 && hexActive && (i + 1) >= selStart && (i + 1) <= selEnd;
                    FillCell(dc, GetBrush(hl.BackColor), hexX, rowTop, col, fillTrailingGap: i < hl.End && !nextIsSelected);
                    hexBrush = GetBrush(hl.ForeColor);
                }
                AddChar(_hexLine, hexBrush, hexChars[0], hexX);
                AddChar(_hexLine, hexBrush, hexChars[1], hexX + _cw);

                // String view
                if (_stringViewVisible)
                {
                    double strX = _recStringView.X + _cw * col;
                    Brush strBrush = brush;
                    if (isSelectedByte && stringActive)
                    {
                        FillSnapped(dc, selBrushBack, strX, rowTop, _cw);
                        strBrush = selBrush;
                    }
                    else if (hl != null)
                    {
                        FillSnapped(dc, GetBrush(hl.BackColor), strX, rowTop, _cw);
                        strBrush = GetBrush(hl.ForeColor);
                    }
                    AddChar(_stringLine, strBrush, converter.ToChar(b), strX);
                }
            }

            FlushLine(dc, _hexLine, rowTop);
            FlushLine(dc, _stringLine, rowTop);
        }

        private void FillCell(DrawingContext dc, Brush brush, double x, double y, int col, bool fillTrailingGap)
        {
            // Fill the gap after a byte only when the next byte on the same line continues the same range.
            double width = fillTrailingGap && col + 1 < _iHexMaxHBytes ? _cw * 3 : _cw * 2;
            FillSnapped(dc, brush, x, y, width);
        }

        /// <summary>
        /// Fills one row-high cell with its edges on device pixels, so neighbouring cells meet without an anti-aliased seam.
        /// </summary>
        private void FillSnapped(DrawingContext dc, Brush brush, double x, double y, double width)
        {
            double left = Snap(x);
            double top = Snap(y);
            dc.DrawRectangle(brush, null, new Rect(left, top, Snap(x + width) - left, Snap(y + _ch) - top));
        }

        /// <summary>
        /// Mirrors the caret or selection of the active view as a translucent shadow in the other view.
        /// </summary>
        private void PaintCurrentBytesSign(DrawingContext dc)
        {
            if (_mode == InputMode.None || _bytePos == -1 || !IsEnabled)
                return;

            Brush shadow = GetBrush(_shadowSelectionColor);
            bool shadowInStringView = _mode == InputMode.Hex;
            Rect pane = shadowInStringView ? _recStringView : _recHex;
            if (pane.IsEmpty)
                return;

            long first = _bytePos - _startByte;
            long last = _selectionLength == 0 ? first : first + _selectionLength - 1;
            var (firstRow, firstCol) = GetGridBytePoint(first);
            var (lastRow, lastCol) = GetGridBytePoint(last);

            long rowFrom = Math.Max(firstRow, 0);
            long rowTo = Math.Min(lastRow, _iHexMaxVBytes);
            for (long row = rowFrom; row <= rowTo; row++)
            {
                int colStart = row == firstRow ? firstCol : 0;
                int colEnd = row == lastRow ? lastCol : _iHexMaxHBytes - 1;
                Rect rect;
                if (shadowInStringView)
                {
                    Point p = GetByteStringPoint(row, colStart);
                    rect = new Rect(p.X, p.Y, _cw * (colEnd - colStart + 1), _ch);
                }
                else
                {
                    Point p = GetBytePoint(row, colStart);
                    rect = new Rect(p.X, p.Y, 3 * _cw * (colEnd - colStart) + 2 * _cw, _ch);
                }
                rect.Intersect(pane);
                if (!rect.IsEmpty && rect.Width > 0 && rect.Height > 0)
                {
                    double left = Snap(rect.Left), top = Snap(rect.Top);
                    dc.DrawRectangle(shadow, null, new Rect(left, top, Snap(rect.Right) - left, Snap(rect.Bottom) - top));
                }
            }
        }

        #endregion

        #region Caret

        /// <summary>
        /// Draws the caret above the text. A separate visual so blinking does not repaint the data.
        /// </summary>
        private sealed class CaretElement : FrameworkElement
        {
            private readonly HexBoxWPF _owner;

            public CaretElement(HexBoxWPF owner)
            {
                _owner = owner;
                IsHitTestVisible = false;
                Focusable = false;
            }

            protected override void OnRender(DrawingContext dc) => _owner.RenderCaret(dc);
        }

        private bool _caretBlinkEnabled;

        /// <summary>
        /// Recomputes whether and where the caret is shown: a block over the current nibble (or character) in
        /// overwrite mode, a thin bar in insert mode. Hidden while bytes are selected or the control is unfocused.
        /// </summary>
        private void UpdateCaret()
        {
            bool show = _byteProvider != null && _mode != InputMode.None && _selectionLength == 0
                        && IsKeyboardFocused && IsEnabled && _bytePos >= 0 && _iHexMaxHBytes > 0;
            Rect rect = Rect.Empty;
            if (show)
            {
                var (row, col) = GetGridBytePoint(_bytePos - _startByte);
                Point p = _mode == InputMode.String ? GetByteStringPoint(row, col) : GetBytePoint(row, col);
                if (_mode == InputMode.Hex)
                    p.X += _byteCharacterPos * _cw;
                double width = _insertActive ? Math.Max(1, 1 / _pixelsPerDip) : _cw;
                rect = new Rect(p.X, p.Y, width, _ch);
                show = row >= 0 && row <= _iHexMaxVBytes && rect.IntersectsWith(_recContent);
            }

            if (show != _caretShown || rect != _caretRect)
            {
                _caretShown = show;
                _caretRect = rect;
                _caret.InvalidateVisual();
            }

            _caret.Opacity = 1;
            _caretBlinkTimer.Stop();
            if (show && _caretBlinkEnabled)
                _caretBlinkTimer.Start();
        }

        private void RenderCaret(DrawingContext dc)
        {
            if (!_caretShown || _glyphTypeface == null)
                return;

            Rect clipRect = _mode == InputMode.String ? _recStringView : _recHex;
            clipRect.Intersect(_recContent);
            if (clipRect.IsEmpty || clipRect.Width <= 0 || clipRect.Height <= 0)
                return;

            var clip = new RectangleGeometry(clipRect);
            clip.Freeze();
            dc.PushClip(clip);

            double left = Snap(_caretRect.Left);
            double top = Snap(_caretRect.Top);
            double width = Math.Max(1 / _pixelsPerDip, Snap(_caretRect.Right) - left);
            double height = Math.Max(1 / _pixelsPerDip, Snap(_caretRect.Bottom) - top);
            dc.DrawRectangle(GetBrush(_foreColor), null, new Rect(left, top, width, height));

            // Overwrite mode: redraw the character under the block in the background colour so it stays readable.
            if (!_insertActive && _byteProvider != null && _bytePos >= 0 && _bytePos < _byteProvider.Length)
            {
                byte b = _byteProvider.ReadByte(_bytePos);
                char c;
                if (_mode == InputMode.String)
                {
                    c = ByteCharConverter.ToChar(b);
                }
                else
                {
                    Span<char> hexChars = stackalloc char[2];
                    FormatByte(b, hexChars);
                    c = hexChars[Math.Clamp(_byteCharacterPos, 0, 1)];
                }
                AddChar(_caretLine, GetBrush(_backColor), c, _caretRect.X);
                FlushLine(dc, _caretLine, _caretRect.Y);
            }
            dc.Pop();
        }

        [DllImport("user32.dll")]
        private static extern uint GetCaretBlinkTime();

        private static int GetCaretBlinkTimeMs()
        {
            try
            {
                uint ms = GetCaretBlinkTime();
                return ms is 0 or uint.MaxValue ? 0 : (int)Math.Min(ms, 5000);
            }
            catch
            {
                return 530;
            }
        }

        #endregion
    }
}
