using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.Soundpanel.AudioEditor;

/// <summary>
/// High-DPI interactive waveform visualizer and timeline editor with peak+RMS bars,
/// draggable selection handles, split markers/clips, adaptive time ruler, hover cursor, and zoom/pan.
/// </summary>
public sealed class WaveformEditorControl : FrameworkElement
{
    private const double ClipStripHeight = 20.0;
    private const double RulerHeight = 22.0;
    private const double EdgeHitThreshold = 7.0;
    private const double SplitHitThreshold = 7.0;
    private const double BarPitch = 3.0;
    private const double BarWidth = 2.0;
    private const double MinZoomWindowFraction = 0.0005;

    private enum DragMode
    {
        None,
        Selecting,
        ResizingLeft,
        ResizingRight,
        DraggingSplit,
        Panning
    }

    private AudioEditorBuffer _buffer;
    private IReadOnlyList<int> _splitFrames = Array.Empty<int>();
    private int _playheadFrame;
    private int _selectionStartFrame;
    private int _selectionEndFrame;
    private bool _isPlaying;

    private double _viewStartFraction;
    private double _viewEndFraction = 1.0;

    // Peak cache so playhead and hover redraws are O(1) without rescanning samples.
    private AudioEditorBuffer _cachedBuffer;
    private int _cachedBucketCount;
    private int _cachedViewStartFrame;
    private int _cachedViewEndFrame;
    private WaveformPeakBucket[] _cachedBuckets = Array.Empty<WaveformPeakBucket>();

    // Interaction state
    private DragMode _dragMode = DragMode.None;
    private Point _mouseDownPoint;
    private int _dragAnchorFrame;
    private int _dragOriginalSplitFrame;
    private int _dragPreviewSplitFrame;
    private double _panStartViewStart;
    private double _panStartViewEnd;
    private bool _dragExceededThreshold;
    private Point? _hoverPoint;

    public double ViewStartFraction => _viewStartFraction;
    public double ViewEndFraction => _viewEndFraction;
    public double VisibleFraction => Math.Max(MinZoomWindowFraction, _viewEndFraction - _viewStartFraction);
    public double ZoomLevel => 1.0 / VisibleFraction;
    public bool IsZoomedIn => VisibleFraction < 0.9999;

    public int LastContextFrame { get; private set; }
    public int? LastContextSplitFrame { get; private set; }

    public event Action<int> PlayheadRequested;
    public event Action<int, int> SelectionRequested;
    public event Action SelectionCleared;
    public event Action<int, int> SplitMoved;
    public event Action<int> ClipSelected;
    public event Action ViewRangeChanged;

    public WaveformEditorControl()
    {
        ClipToBounds = true;
        Focusable = true;
        SnapsToDevicePixels = true;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
        ThemeManager.ThemeChanged += OnThemeChanged;
        InvalidateVisual();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ThemeChanged -= OnThemeChanged;
    }

    private void OnThemeChanged(object sender, bool isDark)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(InvalidateVisual);
            return;
        }
        InvalidateVisual();
    }

    public void UpdateState(
        AudioEditorBuffer buffer,
        int playheadFrame,
        int selectionStartFrame,
        int selectionEndFrame,
        IReadOnlyList<int> splitFrames,
        bool isPlaying,
        bool resetView = false)
    {
        bool bufferChanged = !ReferenceEquals(_buffer, buffer);
        _buffer = buffer;
        _playheadFrame = playheadFrame;
        _selectionStartFrame = selectionStartFrame;
        _selectionEndFrame = selectionEndFrame;
        _splitFrames = splitFrames ?? Array.Empty<int>();
        _isPlaying = isPlaying;

        if (bufferChanged)
        {
            _cachedBuffer = null;
            _cachedBuckets = Array.Empty<WaveformPeakBucket>();
            if (resetView || buffer == null)
            {
                _viewStartFraction = 0.0;
                _viewEndFraction = 1.0;
                ViewRangeChanged?.Invoke();
            }
        }

        InvalidateVisual();
    }

    public void UpdatePlayhead(int playheadFrame, bool isPlaying, bool followPlayhead = true)
    {
        _playheadFrame = playheadFrame;
        _isPlaying = isPlaying;

        if (followPlayhead && isPlaying && _buffer is { FrameCount: > 0 } && IsZoomedIn)
        {
            double frac = (double)playheadFrame / _buffer.FrameCount;
            if (frac < _viewStartFraction || frac > _viewEndFraction)
            {
                double span = VisibleFraction;
                double newStart = Math.Clamp(frac - span * 0.15, 0.0, 1.0 - span);
                _viewStartFraction = newStart;
                _viewEndFraction = newStart + span;
                ViewRangeChanged?.Invoke();
            }
        }

        InvalidateVisual();
    }

    public void SetViewStartFraction(double startFraction)
    {
        double span = VisibleFraction;
        double clamped = Math.Clamp(startFraction, 0.0, Math.Max(0.0, 1.0 - span));
        if (Math.Abs(clamped - _viewStartFraction) < 1e-7) return;
        _viewStartFraction = clamped;
        _viewEndFraction = Math.Min(1.0, clamped + span);
        ViewRangeChanged?.Invoke();
        InvalidateVisual();
    }

    public void ZoomIn(double? anchorFraction = null) => ZoomBy(0.6, anchorFraction);
    public void ZoomOut(double? anchorFraction = null) => ZoomBy(1.0 / 0.6, anchorFraction);

    public void ZoomToSelection()
    {
        if (_buffer == null || _buffer.FrameCount == 0 || _selectionEndFrame <= _selectionStartFrame) return;
        double start = (double)_selectionStartFrame / _buffer.FrameCount;
        double end = (double)_selectionEndFrame / _buffer.FrameCount;
        double pad = Math.Max((end - start) * 0.08, MinZoomWindowFraction * 0.5);
        _viewStartFraction = Math.Max(0.0, start - pad);
        _viewEndFraction = Math.Min(1.0, end + pad);
        if (_viewEndFraction - _viewStartFraction < MinZoomWindowFraction)
        {
            double center = (_viewStartFraction + _viewEndFraction) * 0.5;
            _viewStartFraction = Math.Max(0.0, center - MinZoomWindowFraction * 0.5);
            _viewEndFraction = Math.Min(1.0, _viewStartFraction + MinZoomWindowFraction);
        }
        ViewRangeChanged?.Invoke();
        InvalidateVisual();
    }

    public void ResetZoom()
    {
        if (_viewStartFraction == 0.0 && _viewEndFraction == 1.0) return;
        _viewStartFraction = 0.0;
        _viewEndFraction = 1.0;
        ViewRangeChanged?.Invoke();
        InvalidateVisual();
    }

    private void ZoomBy(double scaleMultiplier, double? anchorFraction = null)
    {
        if (_buffer == null || _buffer.FrameCount == 0) return;
        double oldSpan = VisibleFraction;
        double newSpan = Math.Clamp(oldSpan * scaleMultiplier, MinZoomWindowFraction, 1.0);
        if (Math.Abs(newSpan - oldSpan) < 1e-7) return;

        double anchor = anchorFraction ??
            (_buffer.FrameCount > 0 ? (double)_playheadFrame / _buffer.FrameCount : (_viewStartFraction + _viewEndFraction) * 0.5);
        if (anchor < _viewStartFraction || anchor > _viewEndFraction)
            anchor = (_viewStartFraction + _viewEndFraction) * 0.5;

        double rel = (anchor - _viewStartFraction) / oldSpan;
        double newStart = Math.Clamp(anchor - rel * newSpan, 0.0, 1.0 - newSpan);
        _viewStartFraction = newStart;
        _viewEndFraction = Math.Min(1.0, newStart + newSpan);
        ViewRangeChanged?.Invoke();
        InvalidateVisual();
    }

    private Rect GetClipStripRect()
    {
        double h = _splitFrames.Count > 0 ? ClipStripHeight : 0.0;
        return new Rect(0, 0, ActualWidth, h);
    }

    private Rect GetWaveformRect()
    {
        double top = _splitFrames.Count > 0 ? ClipStripHeight : 0.0;
        double height = Math.Max(1.0, ActualHeight - top - RulerHeight);
        return new Rect(0, top, Math.Max(1.0, ActualWidth), height);
    }

    private Rect GetRulerRect()
    {
        double top = Math.Max(0.0, ActualHeight - RulerHeight);
        return new Rect(0, top, Math.Max(1.0, ActualWidth), RulerHeight);
    }

    private double FrameToX(int frame)
    {
        if (_buffer == null || _buffer.FrameCount <= 0 || ActualWidth <= 0) return 0.0;
        double frac = (double)frame / _buffer.FrameCount;
        return (frac - _viewStartFraction) / VisibleFraction * ActualWidth;
    }

    private int XToFrame(double x)
    {
        if (_buffer == null || _buffer.FrameCount <= 0 || ActualWidth <= 0) return 0;
        double rel = Math.Clamp(x / ActualWidth, 0.0, 1.0);
        double frac = _viewStartFraction + rel * VisibleFraction;
        return Math.Clamp((int)Math.Round(frac * _buffer.FrameCount), 0, _buffer.FrameCount);
    }

    private double XToFraction(double x)
    {
        if (ActualWidth <= 0) return 0.0;
        double rel = Math.Clamp(x / ActualWidth, 0.0, 1.0);
        return _viewStartFraction + rel * VisibleFraction;
    }

    private int? HitTestSplitMarker(Point pt)
    {
        if (_splitFrames.Count == 0 || _buffer == null) return null;
        int? best = null;
        double bestDist = SplitHitThreshold;
        foreach (int split in _splitFrames)
        {
            double x = FrameToX(split);
            double dist = Math.Abs(pt.X - x);
            if (dist <= bestDist)
            {
                bestDist = dist;
                best = split;
            }
        }
        return best;
    }

    private int? HitTestClipStrip(Point pt)
    {
        if (_splitFrames.Count == 0 || _buffer == null || _buffer.FrameCount == 0) return null;
        var strip = GetClipStripRect();
        if (!strip.Contains(pt)) return null;

        int frame = XToFrame(pt.X);
        int start = 0;
        int clipIdx = 1;
        foreach (int split in _splitFrames)
        {
            if (frame >= start && frame < split) return clipIdx;
            start = split;
            clipIdx++;
        }
        return clipIdx;
    }

    #region Mouse & Wheel Handling

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (_buffer == null || _buffer.FrameCount == 0) return;

        Point pt = e.GetPosition(this);
        _mouseDownPoint = pt;
        _dragExceededThreshold = false;

        // Double-click selects the clip under cursor (or full track if no splits).
        if (e.ClickCount == 2)
        {
            int frame = XToFrame(pt.X);
            if (_splitFrames.Count > 0)
            {
                int start = 0;
                int clipIdx = 1;
                foreach (int split in _splitFrames)
                {
                    if (frame >= start && frame < split)
                    {
                        ClipSelected?.Invoke(clipIdx);
                        e.Handled = true;
                        return;
                    }
                    start = split;
                    clipIdx++;
                }
                ClipSelected?.Invoke(clipIdx);
            }
            else
            {
                SelectionRequested?.Invoke(0, _buffer.FrameCount);
            }
            e.Handled = true;
            return;
        }

        // Split marker drag takes priority near a split line.
        int? hitSplit = HitTestSplitMarker(pt);
        if (hitSplit.HasValue)
        {
            _dragMode = DragMode.DraggingSplit;
            _dragOriginalSplitFrame = hitSplit.Value;
            _dragPreviewSplitFrame = hitSplit.Value;
            CaptureMouse();
            e.Handled = true;
            return;
        }

        // Clip header click selects that clip immediately.
        int? hitClip = HitTestClipStrip(pt);
        if (hitClip.HasValue)
        {
            ClipSelected?.Invoke(hitClip.Value);
            e.Handled = true;
            return;
        }

        // Resize existing selection edges when hovering near start or end boundary.
        if (_selectionEndFrame > _selectionStartFrame)
        {
            double selStartX = FrameToX(_selectionStartFrame);
            double selEndX = FrameToX(_selectionEndFrame);
            if (Math.Abs(pt.X - selStartX) <= EdgeHitThreshold)
            {
                _dragMode = DragMode.ResizingLeft;
                _dragAnchorFrame = _selectionEndFrame;
                CaptureMouse();
                e.Handled = true;
                return;
            }
            if (Math.Abs(pt.X - selEndX) <= EdgeHitThreshold)
            {
                _dragMode = DragMode.ResizingRight;
                _dragAnchorFrame = _selectionStartFrame;
                CaptureMouse();
                e.Handled = true;
                return;
            }
        }

        int clickedFrame = XToFrame(pt.X);

        // Shift+Click extends selection from playhead/anchor.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            int anchor = _selectionEndFrame > _selectionStartFrame ? _selectionStartFrame : _playheadFrame;
            SelectionRequested?.Invoke(Math.Min(anchor, clickedFrame), Math.Max(anchor, clickedFrame));
            e.Handled = true;
            return;
        }

        _dragMode = DragMode.Selecting;
        _dragAnchorFrame = clickedFrame;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton == MouseButton.Middle && IsZoomedIn && _buffer != null)
        {
            Focus();
            _dragMode = DragMode.Panning;
            _mouseDownPoint = e.GetPosition(this);
            _panStartViewStart = _viewStartFraction;
            _panStartViewEnd = _viewEndFraction;
            CaptureMouse();
            Cursor = Cursors.ScrollWE;
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Right && _buffer != null)
        {
            Point pt = e.GetPosition(this);
            LastContextFrame = XToFrame(pt.X);
            LastContextSplitFrame = HitTestSplitMarker(pt);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pt = e.GetPosition(this);
        _hoverPoint = pt;

        if (_buffer == null || _buffer.FrameCount == 0)
        {
            Cursor = Cursors.Arrow;
            return;
        }

        if (_dragMode == DragMode.Panning)
        {
            double dx = pt.X - _mouseDownPoint.X;
            double span = _panStartViewEnd - _panStartViewStart;
            double deltaFrac = -(dx / Math.Max(1.0, ActualWidth)) * span;
            double newStart = Math.Clamp(_panStartViewStart + deltaFrac, 0.0, 1.0 - span);
            _viewStartFraction = newStart;
            _viewEndFraction = newStart + span;
            ViewRangeChanged?.Invoke();
            InvalidateVisual();
            return;
        }

        if (_dragMode == DragMode.DraggingSplit)
        {
            _dragPreviewSplitFrame = Math.Clamp(XToFrame(pt.X), 1, _buffer.FrameCount - 1);
            InvalidateVisual();
            return;
        }

        if (_dragMode is DragMode.ResizingLeft or DragMode.ResizingRight)
        {
            int frame = XToFrame(pt.X);
            SelectionRequested?.Invoke(Math.Min(_dragAnchorFrame, frame), Math.Max(_dragAnchorFrame, frame));
            return;
        }

        if (_dragMode == DragMode.Selecting)
        {
            if (!_dragExceededThreshold && Math.Abs(pt.X - _mouseDownPoint.X) >= 3.0)
            {
                _dragExceededThreshold = true;
            }
            if (_dragExceededThreshold)
            {
                int current = XToFrame(pt.X);
                SelectionRequested?.Invoke(Math.Min(_dragAnchorFrame, current), Math.Max(_dragAnchorFrame, current));
            }
            return;
        }

        // Update hover cursor feedback
        if (HitTestSplitMarker(pt).HasValue)
        {
            Cursor = Cursors.SizeWE;
        }
        else if (HitTestClipStrip(pt).HasValue)
        {
            Cursor = Cursors.Hand;
        }
        else if (_selectionEndFrame > _selectionStartFrame &&
                 (Math.Abs(pt.X - FrameToX(_selectionStartFrame)) <= EdgeHitThreshold ||
                  Math.Abs(pt.X - FrameToX(_selectionEndFrame)) <= EdgeHitThreshold))
        {
            Cursor = Cursors.SizeWE;
        }
        else if (GetWaveformRect().Contains(pt))
        {
            Cursor = Cursors.IBeam;
        }
        else
        {
            Cursor = Cursors.Arrow;
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragMode == DragMode.None) return;

        Point pt = e.GetPosition(this);
        var mode = _dragMode;
        _dragMode = DragMode.None;
        ReleaseMouseCapture();

        if (mode == DragMode.DraggingSplit)
        {
            if (_dragPreviewSplitFrame != _dragOriginalSplitFrame)
            {
                SplitMoved?.Invoke(_dragOriginalSplitFrame, _dragPreviewSplitFrame);
            }
            InvalidateVisual();
        }
        else if (mode == DragMode.Selecting && !_dragExceededThreshold)
        {
            int frame = XToFrame(pt.X);
            SelectionCleared?.Invoke();
            PlayheadRequested?.Invoke(frame);
        }

        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.Middle && _dragMode == DragMode.Panning)
        {
            _dragMode = DragMode.None;
            ReleaseMouseCapture();
            Cursor = Cursors.Arrow;
            e.Handled = true;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverPoint = null;
        if (_dragMode == DragMode.None)
        {
            Cursor = Cursors.Arrow;
        }
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_buffer == null || _buffer.FrameCount == 0) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && IsZoomedIn)
        {
            double step = VisibleFraction * 0.15 * (e.Delta > 0 ? -1.0 : 1.0);
            SetViewStartFraction(_viewStartFraction + step);
            e.Handled = true;
            return;
        }

        double anchor = XToFraction(e.GetPosition(this).X);
        if (e.Delta > 0)
            ZoomIn(anchor);
        else
            ZoomOut(anchor);
        e.Handled = true;
    }

    #endregion

    #region Rendering

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 2 || height <= 2) return;

        bool isDark = ThemeManager.IsDarkTheme;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var wellBg = CreateFrozenBrush(isDark ? Color.FromRgb(22, 24, 29) : Color.FromRgb(245, 247, 250));
        var wellBorder = CreateFrozenBrush(isDark ? Color.FromRgb(50, 56, 68) : Color.FromRgb(203, 213, 225));
        var gridBrush = CreateFrozenBrush(isDark ? Color.FromRgb(38, 43, 53) : Color.FromRgb(226, 232, 240));
        var centerLineBrush = CreateFrozenBrush(isDark ? Color.FromRgb(56, 64, 79) : Color.FromRgb(203, 213, 225));
        var wavePeakBrush = CreateFrozenBrush(isDark ? Color.FromRgb(74, 152, 235) : Color.FromRgb(59, 130, 246));
        var waveRmsBrush = CreateFrozenBrush(isDark ? Color.FromRgb(126, 190, 255) : Color.FromRgb(29, 78, 216));
        var selFillBrush = CreateFrozenBrush(isDark ? Color.FromArgb(62, 217, 130, 43) : Color.FromArgb(52, 234, 140, 30));
        var selBorderBrush = CreateFrozenBrush(isDark ? Color.FromRgb(240, 164, 66) : Color.FromRgb(217, 119, 6));
        var selWavePeakBrush = CreateFrozenBrush(isDark ? Color.FromRgb(236, 156, 56) : Color.FromRgb(217, 119, 6));
        var selWaveRmsBrush = CreateFrozenBrush(isDark ? Color.FromRgb(255, 200, 110) : Color.FromRgb(180, 83, 9));
        var splitBrush = CreateFrozenBrush(isDark ? Color.FromRgb(45, 212, 191) : Color.FromRgb(13, 148, 136));
        var playheadBrush = CreateFrozenBrush(_isPlaying
            ? (isDark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38))
            : (isDark ? Color.FromRgb(238, 242, 248) : Color.FromRgb(30, 41, 59)));
        var rulerTextBrush = CreateFrozenBrush(isDark ? Color.FromRgb(164, 174, 190) : Color.FromRgb(71, 85, 105));
        var rulerTickBrush = CreateFrozenBrush(isDark ? Color.FromRgb(75, 84, 100) : Color.FromRgb(148, 163, 184));
        var mutedTextBrush = CreateFrozenBrush(isDark ? Color.FromRgb(120, 130, 146) : Color.FromRgb(100, 116, 139));

        Rect clipRect = GetClipStripRect();
        Rect waveRect = GetWaveformRect();
        Rect rulerRect = GetRulerRect();

        // Draw waveform well background
        var borderPen = new Pen(wellBorder, 1.0);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(wellBg, borderPen, new Rect(0.5, waveRect.Top + 0.5, Math.Max(0, width - 1), Math.Max(0, waveRect.Height - 1)), 5, 5);

        if (_buffer == null || _buffer.FrameCount == 0)
        {
            var emptyText = CreateText("Select a playable audio entry to open it in the waveform editor", 12, mutedTextBrush, dpi);
            dc.DrawText(emptyText, new Point(
                Math.Max(8, (width - emptyText.Width) * 0.5),
                waveRect.Top + Math.Max(4, (waveRect.Height - emptyText.Height) * 0.5)));
            return;
        }

        // Clip strip (when split markers exist)
        if (_splitFrames.Count > 0 && clipRect.Height > 0)
        {
            DrawClipStrip(dc, clipRect, isDark, splitBrush, dpi);
        }

        // Draw subtle dB gridlines inside waveform well
        double midY = waveRect.Top + waveRect.Height * 0.5;
        double halfH = Math.Max(1.0, waveRect.Height * 0.5 - 6.0);
        var gridPen = new Pen(gridBrush, 1.0);
        gridPen.Freeze();
        var centerPen = new Pen(centerLineBrush, 1.0);
        centerPen.Freeze();

        dc.DrawLine(centerPen, new Point(2, midY), new Point(width - 2, midY));
        double y6 = halfH * 0.5;   // -6 dB
        double y12 = halfH * 0.25; // -12 dB
        dc.DrawLine(gridPen, new Point(2, midY - y6), new Point(width - 2, midY - y6));
        dc.DrawLine(gridPen, new Point(2, midY + y6), new Point(width - 2, midY + y6));
        dc.DrawLine(gridPen, new Point(2, midY - y12), new Point(width - 2, midY - y12));
        dc.DrawLine(gridPen, new Point(2, midY + y12), new Point(width - 2, midY + y12));

        // Selection background highlight
        bool hasSelection = _selectionEndFrame > _selectionStartFrame;
        double selX1 = 0, selX2 = 0;
        if (hasSelection)
        {
            selX1 = FrameToX(_selectionStartFrame);
            selX2 = FrameToX(_selectionEndFrame);
            double drawX1 = Math.Clamp(selX1, 1.0, width - 1.0);
            double drawX2 = Math.Clamp(selX2, 1.0, width - 1.0);
            if (drawX2 > drawX1)
            {
                dc.DrawRectangle(selFillBrush, null, new Rect(drawX1, waveRect.Top + 1, drawX2 - drawX1, Math.Max(0, waveRect.Height - 2)));
            }
        }

        // Waveform bars (cached buckets)
        int bucketCount = Math.Max(1, (int)Math.Floor((width - 4) / BarPitch));
        int viewStartFrame = (int)Math.Floor(_viewStartFraction * _buffer.FrameCount);
        int viewEndFrame = Math.Clamp((int)Math.Ceiling(_viewEndFraction * _buffer.FrameCount), viewStartFrame + 1, _buffer.FrameCount);

        EnsureBuckets(bucketCount, viewStartFrame, viewEndFrame);

        double startX = 2.0;
        for (int i = 0; i < _cachedBuckets.Length; i++)
        {
            double x = startX + i * BarPitch;
            if (x + BarWidth > width - 2) break;

            var bucket = _cachedBuckets[i];
            double peakTop = Math.Clamp(bucket.Max, -1f, 1f) * halfH;
            double peakBot = Math.Clamp(bucket.Min, -1f, 1f) * halfH;
            double barTopY = midY - Math.Max(peakTop, 0.75);
            double barBotY = midY - Math.Min(peakBot, -0.75);
            double barH = Math.Max(1.5, barBotY - barTopY);

            bool inSel = hasSelection && (x + BarWidth * 0.5) >= selX1 && (x + BarWidth * 0.5) <= selX2;
            dc.DrawRectangle(inSel ? selWavePeakBrush : wavePeakBrush, null, new Rect(x, barTopY, BarWidth, barH));

            // Inner RMS core for visual clarity between loud speech and transient peaks
            double rmsH = Math.Clamp(bucket.Rms, 0f, 1f) * halfH;
            if (rmsH >= 1.0)
            {
                dc.DrawRectangle(inSel ? selWaveRmsBrush : waveRmsBrush, null, new Rect(x, midY - rmsH, BarWidth, rmsH * 2.0));
            }
        }

        // Subtle dB labels on left edge
        if (waveRect.Height >= 70)
        {
            var db6 = CreateText("-6dB", 9, mutedTextBrush, dpi);
            dc.DrawText(db6, new Point(5, midY - y6 - db6.Height * 0.5));
        }

        // Selection boundary lines and grab handles
        if (hasSelection)
        {
            var selPen = new Pen(selBorderBrush, 1.5);
            selPen.Freeze();
            if (selX1 >= 0 && selX1 <= width)
            {
                dc.DrawLine(selPen, new Point(selX1, waveRect.Top + 1), new Point(selX1, waveRect.Bottom - 1));
                dc.DrawRoundedRectangle(selBorderBrush, null, new Rect(selX1 - 3, waveRect.Top + 3, 6, 10), 2, 2);
            }
            if (selX2 >= 0 && selX2 <= width)
            {
                dc.DrawLine(selPen, new Point(selX2, waveRect.Top + 1), new Point(selX2, waveRect.Bottom - 1));
                dc.DrawRoundedRectangle(selBorderBrush, null, new Rect(selX2 - 3, waveRect.Top + 3, 6, 10), 2, 2);
            }
        }

        // Split markers
        if (_splitFrames.Count > 0)
        {
            var splitPen = new Pen(splitBrush, 1.5) { DashStyle = new DashStyle([4, 3], 0) };
            splitPen.Freeze();
            foreach (int rawSplit in _splitFrames)
            {
                int frameToDraw = _dragMode == DragMode.DraggingSplit && rawSplit == _dragOriginalSplitFrame
                    ? _dragPreviewSplitFrame
                    : rawSplit;
                double sx = FrameToX(frameToDraw);
                if (sx < 0 || sx > width) continue;
                dc.DrawLine(splitPen, new Point(sx, waveRect.Top + 1), new Point(sx, waveRect.Bottom - 1));

                // Top diamond handle
                var diamond = new StreamGeometry();
                using (var ctx = diamond.Open())
                {
                    double topY = waveRect.Top + 1;
                    ctx.BeginFigure(new Point(sx, topY), true, true);
                    ctx.LineTo(new Point(sx + 4.5, topY + 5), true, false);
                    ctx.LineTo(new Point(sx, topY + 10), true, false);
                    ctx.LineTo(new Point(sx - 4.5, topY + 5), true, false);
                }
                diamond.Freeze();
                dc.DrawGeometry(splitBrush, null, diamond);
            }
        }

        // Hover crosshair + timestamp badge
        if (_hoverPoint is { } hp && waveRect.Contains(hp) && _dragMode == DragMode.None)
        {
            var hoverPen = new Pen(CreateFrozenBrush(isDark ? Color.FromArgb(75, 255, 255, 255) : Color.FromArgb(90, 30, 41, 59)), 1.0);
            hoverPen.Freeze();
            dc.DrawLine(hoverPen, new Point(hp.X, waveRect.Top + 1), new Point(hp.X, waveRect.Bottom - 1));

            double hoverSec = _buffer.FrameToSeconds(XToFrame(hp.X));
            var badgeText = CreateText(FormatTime(hoverSec, showMillis: true), 10,
                CreateFrozenBrush(isDark ? Colors.White : Color.FromRgb(15, 23, 42)), dpi);
            double padX = 5;
            double boxW = badgeText.Width + padX * 2;
            double boxH = badgeText.Height + 2;
            double boxX = Math.Clamp(hp.X + 6, 4, Math.Max(4, width - boxW - 4));
            double boxY = waveRect.Top + 4;
            var badgeBg = CreateFrozenBrush(isDark ? Color.FromArgb(215, 30, 34, 42) : Color.FromArgb(225, 255, 255, 255));
            dc.DrawRoundedRectangle(badgeBg, borderPen, new Rect(boxX, boxY, boxW, boxH), 3, 3);
            dc.DrawText(badgeText, new Point(boxX + padX, boxY + 1));
        }

        // Playhead line + cap
        double playX = FrameToX(_playheadFrame);
        if (playX >= 0 && playX <= width)
        {
            var playPen = new Pen(playheadBrush, 1.5);
            playPen.Freeze();
            dc.DrawLine(playPen, new Point(playX, waveRect.Top + 1), new Point(playX, waveRect.Bottom - 1));

            var cap = new StreamGeometry();
            using (var ctx = cap.Open())
            {
                ctx.BeginFigure(new Point(playX - 4.5, waveRect.Top + 1), true, true);
                ctx.LineTo(new Point(playX + 4.5, waveRect.Top + 1), true, false);
                ctx.LineTo(new Point(playX, waveRect.Top + 7), true, false);
            }
            cap.Freeze();
            dc.DrawGeometry(playheadBrush, null, cap);
        }

        // Adaptive bottom time ruler
        DrawTimeRuler(dc, rulerRect, rulerTickBrush, rulerTextBrush, dpi);
    }

    private void DrawClipStrip(DrawingContext dc, Rect strip, bool isDark, Brush splitBrush, double dpi)
    {
        var clipBgEven = CreateFrozenBrush(isDark ? Color.FromRgb(32, 38, 48) : Color.FromRgb(226, 232, 240));
        var clipBgOdd = CreateFrozenBrush(isDark ? Color.FromRgb(40, 48, 60) : Color.FromRgb(241, 245, 249));
        var textBrush = CreateFrozenBrush(isDark ? Color.FromRgb(215, 224, 238) : Color.FromRgb(30, 41, 59));
        var dividerPen = new Pen(splitBrush, 1.0);
        dividerPen.Freeze();

        int start = 0;
        int clipIdx = 1;
        var boundaries = new List<int>(_splitFrames.Count + 1);
        boundaries.AddRange(_splitFrames);
        boundaries.Add(_buffer.FrameCount);

        foreach (int end in boundaries)
        {
            double x1 = Math.Clamp(FrameToX(start), 0, strip.Width);
            double x2 = Math.Clamp(FrameToX(end), 0, strip.Width);
            if (x2 > x1 + 1)
            {
                var rect = new Rect(x1, strip.Top, x2 - x1, strip.Height - 2);
                dc.DrawRoundedRectangle(clipIdx % 2 == 1 ? clipBgEven : clipBgOdd, null, rect, 3, 3);
                if (x1 > 0.5)
                    dc.DrawLine(dividerPen, new Point(x1, strip.Top), new Point(x1, strip.Bottom - 2));

                double dur = _buffer.FrameToSeconds(end - start);
                string label = (x2 - x1) > 78 ? $"Clip {clipIdx} ({dur:0.00}s)" : $"C{clipIdx}";
                var ft = CreateText(label, 10, textBrush, dpi);
                if (ft.Width + 6 <= x2 - x1)
                {
                    dc.DrawText(ft, new Point(x1 + 4, strip.Top + Math.Max(0, (strip.Height - 2 - ft.Height) * 0.5)));
                }
            }
            start = end;
            clipIdx++;
        }
    }

    private void DrawTimeRuler(DrawingContext dc, Rect ruler, Brush tickBrush, Brush textBrush, double dpi)
    {
        double totalSeconds = _buffer.DurationSeconds;
        if (totalSeconds <= 0) return;

        double startSec = _viewStartFraction * totalSeconds;
        double endSec = _viewEndFraction * totalSeconds;
        double visibleSec = Math.Max(1e-6, endSec - startSec);

        // Pick a clean major tick interval targeting ~80px between labels
        double[] steps = [0.005, 0.01, 0.02, 0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300];
        double targetTickCount = Math.Max(2.0, ruler.Width / 85.0);
        double rawStep = visibleSec / targetTickCount;
        double majorStep = steps.FirstOrDefault(s => s >= rawStep);
        if (majorStep <= 0) majorStep = 300;
        bool showDecimals = majorStep < 1.0;

        var tickPen = new Pen(tickBrush, 1.0);
        tickPen.Freeze();

        double firstMajor = Math.Floor(startSec / majorStep) * majorStep;
        double minorStep = majorStep / 4.0;

        for (double t = firstMajor; t <= endSec + majorStep * 0.5; t += minorStep)
        {
            if (t < startSec - 1e-6 || t > endSec + 1e-6) continue;
            double x = (t - startSec) / visibleSec * ruler.Width;
            if (x < 0 || x > ruler.Width) continue;

            double mod = Math.Abs(t / majorStep - Math.Round(t / majorStep));
            bool isMajor = mod < 0.02;
            double tickH = isMajor ? 6.0 : 3.0;
            dc.DrawLine(tickPen, new Point(x, ruler.Top + 1), new Point(x, ruler.Top + 1 + tickH));

            if (isMajor)
            {
                string label = FormatTime(Math.Max(0, t), showDecimals);
                var ft = CreateText(label, 10.5, textBrush, dpi);
                double tx = Math.Clamp(x - ft.Width * 0.5, 2, Math.Max(2, ruler.Width - ft.Width - 2));
                dc.DrawText(ft, new Point(tx, ruler.Top + 7));
            }
        }
    }

    private void EnsureBuckets(int bucketCount, int viewStartFrame, int viewEndFrame)
    {
        if (ReferenceEquals(_cachedBuffer, _buffer) &&
            _cachedBucketCount == bucketCount &&
            _cachedViewStartFrame == viewStartFrame &&
            _cachedViewEndFrame == viewEndFrame)
        {
            return;
        }

        _cachedBuffer = _buffer;
        _cachedBucketCount = bucketCount;
        _cachedViewStartFrame = viewStartFrame;
        _cachedViewEndFrame = viewEndFrame;
        _cachedBuckets = _buffer.ComputePeaks(bucketCount, viewStartFrame, viewEndFrame);
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private static FormattedText CreateText(string text, double size, Brush brush, double dpi) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, dpi);

    internal static string FormatTime(double seconds, bool showMillis)
    {
        if (double.IsNaN(seconds) || seconds < 0) seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        int mins = (int)ts.TotalMinutes;
        if (showMillis)
            return $"{mins}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
        return $"{mins}:{ts.Seconds:00}";
    }

    #endregion
}
