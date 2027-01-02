using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LegendaryExplorer.Tools.VfxCreator.Models;

namespace LegendaryExplorer.Tools.VfxCreator.Controls;

public partial class VfxTimelineControl : UserControl
{
    private const double HeaderWidth = 148;
    private const double RulerHeight = 22;
    private const double RowHeight = 26;
    private const double EdgeGrabPixels = 8;

    private enum DragMode { None, Scrub, MoveBar, ResizeLeft, ResizeRight }

    private IReadOnlyList<VfxEmitterDocument> emitters = [];
    private VfxEmitterDocument selectedEmitter;
    private float currentTime;
    private double pixelsPerSecond = 110;

    private DragMode dragMode;
    private VfxEmitterDocument draggedEmitter;
    private double dragStartX;
    private float dragInitialDelay;
    private float dragInitialDuration;

    public event Action<float> ScrubRequested;
    public event Action<int> FrameStepRequested;
    public event Action<float> PlaybackSpeedChanged;
    public event Action<VfxEmitterDocument> EmitterSelected;
    public event Action EmitterTimingChanged;
    public event Action TimingEditStarted;
    public event Action TimingEditCommitted;

    public VfxTimelineControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
    }

    public void SetEmitters(IReadOnlyList<VfxEmitterDocument> list, VfxEmitterDocument selected)
    {
        emitters = list ?? [];
        selectedEmitter = selected;
        Redraw();
    }

    public void SetCurrentTime(float seconds)
    {
        currentTime = Math.Max(0f, seconds);
        CurrentTimeText.Text = $"{currentTime:0.00}s";
        Redraw();
    }

    public void Redraw()
    {
        if (TimelineCanvas is null) return;
        TimelineCanvas.Children.Clear();

        double maxTime = Math.Max(6.0, emitters.Count == 0 ? 6.0 : emitters.Max(e => e.Delay + Math.Max(e.Duration, 0.5f) * Math.Max(1, Math.Min(e.Loops == 0 ? 2 : e.Loops, 4))) + 1.5);
        double width = Math.Max(TimelineScroll.ActualWidth - 4, HeaderWidth + (maxTime * pixelsPerSecond) + 40);
        double height = Math.Max(TimelineScroll.ActualHeight - 4, RulerHeight + (emitters.Count * RowHeight) + 12);
        TimelineCanvas.Width = width;
        TimelineCanvas.Height = height;

        Brush textBrush = (Brush)TryFindResource(SystemColors.WindowTextBrushKey) ?? Brushes.White;
        Brush mutedBrush = (Brush)TryFindResource(SystemColors.GrayTextBrushKey) ?? Brushes.Gray;
        Brush borderBrush = (Brush)TryFindResource(SystemColors.ActiveBorderBrushKey) ?? Brushes.DimGray;
        Brush headerBg = (Brush)TryFindResource(SystemColors.ControlBrushKey) ?? new SolidColorBrush(Color.FromRgb(36, 39, 46));
        Brush accentBrush = (Brush)TryFindResource(SystemColors.HighlightBrushKey) ?? Brushes.DodgerBlue;

        // Ruler background
        var rulerBg = new Rectangle { Width = width, Height = RulerHeight, Fill = headerBg };
        TimelineCanvas.Children.Add(rulerBg);

        // Header column divider
        var divider = new Line { X1 = HeaderWidth, Y1 = 0, X2 = HeaderWidth, Y2 = height, Stroke = borderBrush, StrokeThickness = 1 };
        TimelineCanvas.Children.Add(divider);

        var headerLabel = new TextBlock { Text = "Emitters", Foreground = mutedBrush, FontSize = 11, FontWeight = FontWeights.SemiBold };
        Canvas.SetLeft(headerLabel, 8);
        Canvas.SetTop(headerLabel, 3);
        TimelineCanvas.Children.Add(headerLabel);

        // Time ticks & grid
        double tickStep = pixelsPerSecond >= 160 ? 0.25 : pixelsPerSecond >= 85 ? 0.5 : 1.0;
        for (double t = 0; t <= maxTime; t += tickStep)
        {
            double x = HeaderWidth + (t * pixelsPerSecond);
            bool isWhole = Math.Abs(t - Math.Round(t)) < 0.001;
            var gridLine = new Line
            {
                X1 = x, Y1 = isWhole ? 0 : RulerHeight - 6,
                X2 = x, Y2 = height,
                Stroke = borderBrush,
                Opacity = isWhole ? 0.32 : 0.14,
                StrokeThickness = 1
            };
            TimelineCanvas.Children.Add(gridLine);

            if (isWhole || pixelsPerSecond >= 140)
            {
                var lbl = new TextBlock { Text = $"{t:0.##}s", Foreground = mutedBrush, FontSize = 10 };
                Canvas.SetLeft(lbl, x + 3);
                Canvas.SetTop(lbl, 4);
                TimelineCanvas.Children.Add(lbl);
            }
        }

        // Emitter rows
        for (int i = 0; i < emitters.Count; i++)
        {
            VfxEmitterDocument em = emitters[i];
            double y = RulerHeight + (i * RowHeight);
            bool isSel = ReferenceEquals(em, selectedEmitter);

            // Row stripe / selection tint
            if (isSel || i % 2 == 1)
            {
                var rowBg = new Rectangle
                {
                    Width = width,
                    Height = RowHeight,
                    Fill = isSel ? accentBrush : borderBrush,
                    Opacity = isSel ? 0.14 : 0.06
                };
                Canvas.SetTop(rowBg, y);
                TimelineCanvas.Children.Add(rowBg);
            }

            // Emitter name label
            string flags = (em.IsSolo ? "[S] " : "") + (em.IsMuted || !em.IsEnabled ? "[M] " : "");
            var nameBlock = new TextBlock
            {
                Text = flags + em.Name,
                Width = HeaderWidth - 14,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = em.IsEnabled && !em.IsMuted ? textBrush : mutedBrush,
                FontSize = 11.5,
                FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal
            };
            Canvas.SetLeft(nameBlock, 8);
            Canvas.SetTop(nameBlock, y + 5);
            TimelineCanvas.Children.Add(nameBlock);

            // Bar color
            Color barColor = ParseHexColor(em.EditorColorHex, Color.FromRgb(79, 163, 255));
            double barX = HeaderWidth + (em.Delay * pixelsPerSecond);
            double barW = Math.Max(8, em.Duration * pixelsPerSecond);

            // Ghost loop repetitions
            int loopDraw = em.InfiniteLooping ? 4 : Math.Min(em.Loops - 1, 4);
            for (int l = 1; l <= loopDraw; l++)
            {
                double lx = barX + (l * barW);
                if (lx > width) break;
                var loopRect = new Rectangle
                {
                    Width = Math.Min(barW - 1, width - lx),
                    Height = RowHeight - 8,
                    RadiusX = 2, RadiusY = 2,
                    Fill = new SolidColorBrush(barColor),
                    Opacity = 0.22
                };
                Canvas.SetLeft(loopRect, lx);
                Canvas.SetTop(loopRect, y + 4);
                TimelineCanvas.Children.Add(loopRect);
            }

            // Primary duration bar
            var barRect = new Rectangle
            {
                Width = barW,
                Height = RowHeight - 6,
                RadiusX = 3, RadiusY = 3,
                Fill = new SolidColorBrush(barColor),
                Opacity = em.IsEnabled && !em.IsMuted ? 0.78 : 0.25,
                Stroke = isSel ? Brushes.White : new SolidColorBrush(barColor),
                StrokeThickness = isSel ? 1.4 : 0.8
            };
            Canvas.SetLeft(barRect, barX);
            Canvas.SetTop(barRect, y + 3);
            TimelineCanvas.Children.Add(barRect);

            // Bar text readout
            if (barW > 42)
            {
                string loopSuffix = em.InfiniteLooping ? " ∞" : $" ×{em.Loops}";
                var barText = new TextBlock
                {
                    Text = $"{em.Duration:0.##}s{loopSuffix}",
                    Foreground = Brushes.White,
                    FontSize = 10,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(barText, barX + 5);
                Canvas.SetTop(barText, y + 6);
                TimelineCanvas.Children.Add(barText);
            }

            // Burst event diamonds
            foreach (VfxBurstEvent burst in em.Bursts)
            {
                double bx = HeaderWidth + ((em.Delay + burst.Time) * pixelsPerSecond);
                var diamond = new Polygon
                {
                    Points = [new(0, -5), new(5, 0), new(0, 5), new(-5, 0)],
                    Fill = Brushes.Gold,
                    Stroke = Brushes.Black,
                    StrokeThickness = 0.8,
                    ToolTip = $"Burst: {burst.Count} particles @ {burst.Time:0.##}s"
                };
                Canvas.SetLeft(diamond, bx);
                Canvas.SetTop(diamond, y + (RowHeight * 0.5));
                TimelineCanvas.Children.Add(diamond);
            }
        }

        // Playhead vertical line
        double playX = HeaderWidth + (currentTime * pixelsPerSecond);
        var playLine = new Line
        {
            X1 = playX, Y1 = 0, X2 = playX, Y2 = height,
            Stroke = new SolidColorBrush(Color.FromRgb(255, 92, 92)),
            StrokeThickness = 1.6,
            IsHitTestVisible = false
        };
        TimelineCanvas.Children.Add(playLine);

        var playHead = new Polygon
        {
            Points = [new(playX - 5, 0), new(playX + 5, 0), new(playX, 9)],
            Fill = new SolidColorBrush(Color.FromRgb(255, 92, 92)),
            IsHitTestVisible = false
        };
        TimelineCanvas.Children.Add(playHead);
    }

    private void TimelineCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(TimelineCanvas);
        if (p.Y <= RulerHeight && p.X >= HeaderWidth)
        {
            dragMode = DragMode.Scrub;
            TimelineCanvas.CaptureMouse();
            ScrubToX(p.X);
            return;
        }

        int row = (int)((p.Y - RulerHeight) / RowHeight);
        if (row < 0 || row >= emitters.Count) return;

        VfxEmitterDocument em = emitters[row];
        selectedEmitter = em;
        EmitterSelected?.Invoke(em);

        if (p.X < HeaderWidth)
        {
            Redraw();
            return;
        }

        double barX = HeaderWidth + (em.Delay * pixelsPerSecond);
        double barEnd = barX + Math.Max(8, em.Duration * pixelsPerSecond);

        draggedEmitter = em;
        dragStartX = p.X;
        dragInitialDelay = em.Delay;
        dragInitialDuration = em.Duration;

        if (Math.Abs(p.X - barX) <= EdgeGrabPixels)
        {
            dragMode = DragMode.ResizeLeft;
        }
        else if (Math.Abs(p.X - barEnd) <= EdgeGrabPixels)
        {
            dragMode = DragMode.ResizeRight;
        }
        else if (p.X >= barX && p.X <= barEnd)
        {
            dragMode = DragMode.MoveBar;
        }
        else
        {
            dragMode = DragMode.Scrub;
            ScrubToX(p.X);
        }

        if (dragMode is DragMode.MoveBar or DragMode.ResizeLeft or DragMode.ResizeRight)
        {
            TimingEditStarted?.Invoke();
        }
        TimelineCanvas.CaptureMouse();
        Redraw();
    }

    private void TimelineCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(TimelineCanvas);

        if (dragMode == DragMode.None)
        {
            UpdateHoverCursor(p);
            return;
        }

        if (dragMode == DragMode.Scrub)
        {
            ScrubToX(p.X);
            return;
        }

        if (draggedEmitter is null) return;
        float dt = (float)((p.X - dragStartX) / pixelsPerSecond);

        switch (dragMode)
        {
            case DragMode.MoveBar:
                draggedEmitter.Delay = MathF.Round(Math.Max(0f, dragInitialDelay + dt), 2);
                break;
            case DragMode.ResizeLeft:
            {
                float maxShift = dragInitialDuration - 0.1f;
                float clampedDt = Math.Clamp(dt, -dragInitialDelay, maxShift);
                draggedEmitter.Delay = MathF.Round(Math.Max(0f, dragInitialDelay + clampedDt), 2);
                draggedEmitter.Duration = MathF.Round(Math.Max(0.1f, dragInitialDuration - clampedDt), 2);
                break;
            }
            case DragMode.ResizeRight:
                draggedEmitter.Duration = MathF.Round(Math.Max(0.1f, dragInitialDuration + dt), 2);
                break;
        }

        EmitterTimingChanged?.Invoke();
        Redraw();
    }

    private void TimelineCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (dragMode is DragMode.MoveBar or DragMode.ResizeLeft or DragMode.ResizeRight)
        {
            TimingEditCommitted?.Invoke();
        }
        dragMode = DragMode.None;
        draggedEmitter = null;
        TimelineCanvas.ReleaseMouseCapture();
    }

    private void TimelineCanvas_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            ZoomSlider.Value = Math.Clamp(ZoomSlider.Value + (e.Delta > 0 ? 20 : -20), ZoomSlider.Minimum, ZoomSlider.Maximum);
            e.Handled = true;
        }
    }

    private void UpdateHoverCursor(Point p)
    {
        int row = (int)((p.Y - RulerHeight) / RowHeight);
        if (p.X >= HeaderWidth && row >= 0 && row < emitters.Count)
        {
            VfxEmitterDocument em = emitters[row];
            double barX = HeaderWidth + (em.Delay * pixelsPerSecond);
            double barEnd = barX + Math.Max(8, em.Duration * pixelsPerSecond);
            if (Math.Abs(p.X - barX) <= EdgeGrabPixels || Math.Abs(p.X - barEnd) <= EdgeGrabPixels)
            {
                TimelineCanvas.Cursor = Cursors.SizeWE;
                return;
            }
            if (p.X >= barX && p.X <= barEnd)
            {
                TimelineCanvas.Cursor = Cursors.Hand;
                return;
            }
        }
        TimelineCanvas.Cursor = Cursors.Arrow;
    }

    private void ScrubToX(double x)
    {
        float t = (float)Math.Max(0.0, (x - HeaderWidth) / pixelsPerSecond);
        currentTime = t;
        CurrentTimeText.Text = $"{currentTime:0.00}s";
        ScrubRequested?.Invoke(t);
        Redraw();
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        pixelsPerSecond = e.NewValue;
        Redraw();
    }

    private void StepBack_Click(object sender, RoutedEventArgs e) => FrameStepRequested?.Invoke(-1);
    private void StepForward_Click(object sender, RoutedEventArgs e) => FrameStepRequested?.Invoke(1);

    private void SpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SpeedCombo?.SelectedItem is ComboBoxItem { Tag: string tag } &&
            float.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out float spd))
        {
            PlaybackSpeedChanged?.Invoke(spd);
        }
    }

    private static Color ParseHexColor(string hex, Color fallback)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return fallback;
        }
    }
}
