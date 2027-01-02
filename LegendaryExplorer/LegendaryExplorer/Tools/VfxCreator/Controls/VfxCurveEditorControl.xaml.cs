using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LegendaryExplorer.Tools.VfxCreator.Models;

namespace LegendaryExplorer.Tools.VfxCreator.Controls;

public partial class VfxCurveEditorControl : UserControl
{
    private const double PadLeft = 42;
    private const double PadRight = 16;
    private const double PadTop = 12;
    private const double PadBottom = 22;
    private const double HandleHitRadius = 9;

    private VfxEmitterDocument emitter;
    private string activeTrack = "Size";
    private int selectedIndex = -1;
    private bool isDragging;
    private bool suppressInterpChange;

    public event Action CurveChanged;
    public event Action CurveEditStarted;
    public event Action CurveEditCommitted;

    public VfxCurveEditorControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
    }

    public void SetEmitter(VfxEmitterDocument target)
    {
        emitter = target;
        selectedIndex = -1;
        Redraw();
    }

    public void SelectTrack(string trackTag)
    {
        activeTrack = trackTag;
        if (TrackCombo is not null)
        {
            foreach (ComboBoxItem item in TrackCombo.Items)
            {
                if (string.Equals(item.Tag as string, trackTag, StringComparison.OrdinalIgnoreCase))
                {
                    TrackCombo.SelectedItem = item;
                    break;
                }
            }
        }
        selectedIndex = -1;
        Redraw();
    }

    private (float MinVal, float MaxVal, Color StrokeColor) GetTrackDisplayRange()
    {
        return activeTrack switch
        {
            "Size" => (0f, Math.Max(3f, MaxKeyValue(GetActiveKeyframes()) * 1.15f), Color.FromRgb(85, 185, 255)),
            "Opacity" => (0f, 1.05f, Color.FromRgb(235, 235, 240)),
            "ColorR" => (0f, 1.2f, Color.FromRgb(255, 95, 95)),
            "ColorG" => (0f, 1.2f, Color.FromRgb(95, 225, 115)),
            "ColorB" => (0f, 1.2f, Color.FromRgb(105, 165, 255)),
            "Velocity" => (0f, Math.Max(2f, MaxKeyValue(GetActiveKeyframes()) * 1.2f), Color.FromRgb(255, 180, 75)),
            "Acceleration" => (-300f, 300f, Color.FromRgb(220, 120, 255)),
            "Rotation" => (-6.5f, 6.5f, Color.FromRgb(115, 230, 210)),
            "Emissive" => (0f, Math.Max(3f, MaxKeyValue(GetActiveKeyframes()) * 1.15f), Color.FromRgb(255, 220, 90)),
            "SpawnRate" => (0f, Math.Max(50f, MaxKeyValue(GetActiveKeyframes()) * 1.2f), Color.FromRgb(135, 215, 115)),
            _ => (0f, 2f, Color.FromRgb(85, 185, 255))
        };
    }

    private static float MaxKeyValue(IReadOnlyList<VfxCurveKeyframe> keys)
        => keys is { Count: > 0 } ? keys.Max(k => k.Value) : 1f;

    private List<VfxCurveKeyframe> GetActiveKeyframes()
    {
        if (emitter is null) return [];
        return activeTrack switch
        {
            "Size" => emitter.SizeOverLife.CurveX.OrderBy(k => k.Time).ToList(),
            "Opacity" => emitter.OpacityOverLife.Curve.OrderBy(k => k.Time).ToList(),
            "ColorR" => emitter.ColorOverLife.Curve.OrderBy(k => k.Time).Select(c => new VfxCurveKeyframe(c.Time, c.R, c.InterpMode)).ToList(),
            "ColorG" => emitter.ColorOverLife.Curve.OrderBy(k => k.Time).Select(c => new VfxCurveKeyframe(c.Time, c.G, c.InterpMode)).ToList(),
            "ColorB" => emitter.ColorOverLife.Curve.OrderBy(k => k.Time).Select(c => new VfxCurveKeyframe(c.Time, c.B, c.InterpMode)).ToList(),
            "Velocity" => emitter.VelocityOverLife.CurveX.OrderBy(k => k.Time).ToList(),
            "Acceleration" => emitter.AccelerationOverLife.CurveZ.OrderBy(k => k.Time).ToList(),
            "Rotation" => emitter.RotationOverLife.Curve.OrderBy(k => k.Time).ToList(),
            "Emissive" => emitter.EmissiveOverLife.Curve.OrderBy(k => k.Time).ToList(),
            "SpawnRate" => emitter.SpawnRate.Curve.OrderBy(k => k.Time).ToList(),
            _ => []
        };
    }

    private void WriteKeyframesBack(List<VfxCurveKeyframe> keys)
    {
        if (emitter is null) return;
        keys.Sort((a, b) => a.Time.CompareTo(b.Time));

        switch (activeTrack)
        {
            case "Size":
                emitter.SizeOverLife.Mode = VfxDistributionMode.Curve;
                ReplaceVectorCurvesUniform(emitter.SizeOverLife, keys);
                break;
            case "Opacity":
                emitter.OpacityOverLife.Mode = VfxDistributionMode.Curve;
                ReplaceFloatCurve(emitter.OpacityOverLife, keys, clampUnit: true);
                break;
            case "ColorR":
            case "ColorG":
            case "ColorB":
                emitter.ColorOverLife.Mode = VfxDistributionMode.Curve;
                WriteColorChannel(keys);
                break;
            case "Velocity":
                emitter.VelocityOverLife.Mode = VfxDistributionMode.Curve;
                ReplaceVectorCurvesUniform(emitter.VelocityOverLife, keys);
                break;
            case "Acceleration":
                emitter.AccelerationOverLife.Mode = VfxDistributionMode.Curve;
                ReplaceCollection(emitter.AccelerationOverLife.CurveZ, keys);
                break;
            case "Rotation":
                emitter.RotationOverLife.Mode = VfxDistributionMode.Curve;
                ReplaceFloatCurve(emitter.RotationOverLife, keys, clampUnit: false);
                break;
            case "Emissive":
                emitter.EmissiveOverLife.Mode = VfxDistributionMode.Curve;
                ReplaceFloatCurve(emitter.EmissiveOverLife, keys, clampUnit: false);
                break;
            case "SpawnRate":
                emitter.SpawnRate.Mode = VfxDistributionMode.Curve;
                ReplaceFloatCurve(emitter.SpawnRate, keys, clampUnit: false);
                break;
        }
    }

    private void WriteColorChannel(List<VfxCurveKeyframe> keys)
    {
        var existing = emitter.ColorOverLife.Curve.OrderBy(c => c.Time).ToList();
        var updated = new ObservableCollection<VfxColorKeyframe>();
        for (int i = 0; i < keys.Count; i++)
        {
            var kf = keys[i];
            var baseCol = i < existing.Count ? existing[i] : new VfxColorKeyframe(kf.Time, 1f, 1f, 1f, 1f);
            float r = activeTrack == "ColorR" ? Math.Clamp(kf.Value, 0f, 1.5f) : baseCol.R;
            float g = activeTrack == "ColorG" ? Math.Clamp(kf.Value, 0f, 1.5f) : baseCol.G;
            float b = activeTrack == "ColorB" ? Math.Clamp(kf.Value, 0f, 1.5f) : baseCol.B;
            updated.Add(new VfxColorKeyframe(kf.Time, r, g, b, baseCol.A, kf.InterpMode));
        }
        emitter.ColorOverLife.Curve.Clear();
        foreach (var item in updated) emitter.ColorOverLife.Curve.Add(item);
    }

    private static void ReplaceFloatCurve(VfxFloatProperty prop, List<VfxCurveKeyframe> keys, bool clampUnit)
    {
        prop.Curve.Clear();
        foreach (var k in keys)
        {
            prop.Curve.Add(new VfxCurveKeyframe(k.Time, clampUnit ? Math.Clamp(k.Value, 0f, 1f) : k.Value, k.InterpMode));
        }
    }

    private static void ReplaceVectorCurvesUniform(VfxVectorProperty prop, List<VfxCurveKeyframe> keys)
    {
        ReplaceCollection(prop.CurveX, keys);
        ReplaceCollection(prop.CurveY, keys);
        ReplaceCollection(prop.CurveZ, keys);
    }

    private static void ReplaceCollection(ObservableCollection<VfxCurveKeyframe> target, List<VfxCurveKeyframe> keys)
    {
        target.Clear();
        foreach (var k in keys) target.Add(k.Clone());
    }

    public void Redraw()
    {
        if (CurveCanvas is null) return;
        CurveCanvas.Children.Clear();

        double w = CurveCanvas.ActualWidth;
        double h = CurveCanvas.ActualHeight;
        if (w < PadLeft + PadRight + 20 || h < PadTop + PadBottom + 20) return;

        double plotW = w - PadLeft - PadRight;
        double plotH = h - PadTop - PadBottom;

        Brush mutedBrush = (Brush)TryFindResource(SystemColors.GrayTextBrushKey) ?? Brushes.Gray;
        Brush borderBrush = (Brush)TryFindResource(SystemColors.ActiveBorderBrushKey) ?? Brushes.DimGray;

        var (minVal, maxVal, strokeColor) = GetTrackDisplayRange();
        if (maxVal - minVal < 0.001f) maxVal = minVal + 1f;

        // Grid lines
        for (int i = 0; i <= 4; i++)
        {
            double frac = i / 4.0;
            double gy = PadTop + (plotH * (1.0 - frac));
            double val = minVal + ((maxVal - minVal) * frac);
            CurveCanvas.Children.Add(new Line
            {
                X1 = PadLeft, Y1 = gy, X2 = PadLeft + plotW, Y2 = gy,
                Stroke = borderBrush, Opacity = 0.28, StrokeThickness = 1
            });
            var yLbl = new TextBlock { Text = $"{val:0.##}", Foreground = mutedBrush, FontSize = 10 };
            Canvas.SetLeft(yLbl, 4);
            Canvas.SetTop(yLbl, gy - 7);
            CurveCanvas.Children.Add(yLbl);
        }

        for (int i = 0; i <= 4; i++)
        {
            double frac = i / 4.0;
            double gx = PadLeft + (plotW * frac);
            CurveCanvas.Children.Add(new Line
            {
                X1 = gx, Y1 = PadTop, X2 = gx, Y2 = PadTop + plotH,
                Stroke = borderBrush, Opacity = 0.25, StrokeThickness = 1
            });
            var xLbl = new TextBlock { Text = $"{frac:0.##}", Foreground = mutedBrush, FontSize = 10 };
            Canvas.SetLeft(xLbl, gx - 8);
            Canvas.SetTop(xLbl, PadTop + plotH + 4);
            CurveCanvas.Children.Add(xLbl);
        }

        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        if (keys.Count == 0) return;

        // Sample evaluated curve polyline
        var poly = new Polyline
        {
            Stroke = new SolidColorBrush(strokeColor),
            StrokeThickness = 2.0,
            IsHitTestVisible = false
        };
        const int steps = 96;
        for (int s = 0; s <= steps; s++)
        {
            float t = s / (float)steps;
            float v = VfxFloatProperty.EvaluateCurve(keys, t, 0f);
            double px = PadLeft + (t * plotW);
            double py = PadTop + (plotH * (1.0 - Math.Clamp((v - minVal) / (maxVal - minVal), 0f, 1f)));
            poly.Points.Add(new Point(px, py));
        }
        CurveCanvas.Children.Add(poly);

        // Draw keyframe handles
        for (int i = 0; i < keys.Count; i++)
        {
            VfxCurveKeyframe kf = keys[i];
            double px = PadLeft + (kf.Time * plotW);
            double py = PadTop + (plotH * (1.0 - Math.Clamp((kf.Value - minVal) / (maxVal - minVal), 0f, 1f)));
            bool isSel = i == selectedIndex;

            var handle = new Ellipse
            {
                Width = isSel ? 11 : 8,
                Height = isSel ? 11 : 8,
                Fill = isSel ? Brushes.Gold : new SolidColorBrush(strokeColor),
                Stroke = Brushes.White,
                StrokeThickness = isSel ? 1.8 : 1.0,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(handle, px - (handle.Width * 0.5));
            Canvas.SetTop(handle, py - (handle.Height * 0.5));
            CurveCanvas.Children.Add(handle);
        }

        if (selectedIndex >= 0 && selectedIndex < keys.Count)
        {
            var sel = keys[selectedIndex];
            KeyInfoText.Text = $"t={sel.Time:0.00}  val={sel.Value:0.##}  ({sel.InterpMode})";
            SyncInterpCombo(sel.InterpMode);
        }
        else
        {
            KeyInfoText.Text = "Double-click to add · Drag to move · Right-click to delete";
        }
    }

    private void SyncInterpCombo(VfxCurveInterpMode mode)
    {
        if (InterpCombo is null) return;
        suppressInterpChange = true;
        foreach (ComboBoxItem item in InterpCombo.Items)
        {
            if (string.Equals(item.Tag as string, mode.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                InterpCombo.SelectedItem = item;
                break;
            }
        }
        suppressInterpChange = false;
    }

    private void CurveCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (emitter is null) return;
        Point p = e.GetPosition(CurveCanvas);
        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        int hit = HitTestKeyframe(p, keys);

        if (hit >= 0)
        {
            selectedIndex = hit;
            isDragging = true;
            CurveEditStarted?.Invoke();
            CurveCanvas.CaptureMouse();
            Redraw();
            return;
        }

        if (e.ClickCount == 2)
        {
            var (t, val) = ScreenToCurve(p);
            CurveEditStarted?.Invoke();
            keys.Add(new VfxCurveKeyframe(t, val, VfxCurveInterpMode.Smooth));
            WriteKeyframesBack(keys);
            List<VfxCurveKeyframe> updated = GetActiveKeyframes();
            selectedIndex = updated.FindIndex(k => Math.Abs(k.Time - t) < 0.005f);
            CurveChanged?.Invoke();
            CurveEditCommitted?.Invoke();
            Redraw();
        }
        else
        {
            selectedIndex = -1;
            Redraw();
        }
    }

    private void CurveCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!isDragging || emitter is null) return;
        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        if (selectedIndex < 0 || selectedIndex >= keys.Count) return;

        var (t, val) = ScreenToCurve(e.GetPosition(CurveCanvas));
        keys[selectedIndex].Time = t;
        keys[selectedIndex].Value = val;
        WriteKeyframesBack(keys);

        // Track index after sorting
        List<VfxCurveKeyframe> sorted = GetActiveKeyframes();
        selectedIndex = sorted.FindIndex(k => Math.Abs(k.Time - t) < 0.0001f && Math.Abs(k.Value - val) < 0.01f);
        CurveChanged?.Invoke();
        Redraw();
    }

    private void CurveCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (isDragging)
        {
            isDragging = false;
            CurveCanvas.ReleaseMouseCapture();
            CurveEditCommitted?.Invoke();
        }
    }

    private void CurveCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (emitter is null) return;
        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        int hit = HitTestKeyframe(e.GetPosition(CurveCanvas), keys);
        if (hit >= 0 && keys.Count > 2)
        {
            CurveEditStarted?.Invoke();
            keys.RemoveAt(hit);
            WriteKeyframesBack(keys);
            selectedIndex = -1;
            CurveChanged?.Invoke();
            CurveEditCommitted?.Invoke();
            Redraw();
        }
    }

    private int HitTestKeyframe(Point p, List<VfxCurveKeyframe> keys)
    {
        double plotW = CurveCanvas.ActualWidth - PadLeft - PadRight;
        double plotH = CurveCanvas.ActualHeight - PadTop - PadBottom;
        var (minVal, maxVal, _) = GetTrackDisplayRange();
        if (maxVal - minVal < 0.001f) maxVal = minVal + 1f;

        for (int i = 0; i < keys.Count; i++)
        {
            double px = PadLeft + (keys[i].Time * plotW);
            double py = PadTop + (plotH * (1.0 - Math.Clamp((keys[i].Value - minVal) / (maxVal - minVal), 0f, 1f)));
            double dx = p.X - px;
            double dy = p.Y - py;
            if ((dx * dx) + (dy * dy) <= HandleHitRadius * HandleHitRadius) return i;
        }
        return -1;
    }

    private (float Time, float Value) ScreenToCurve(Point p)
    {
        double plotW = Math.Max(1, CurveCanvas.ActualWidth - PadLeft - PadRight);
        double plotH = Math.Max(1, CurveCanvas.ActualHeight - PadTop - PadBottom);
        var (minVal, maxVal, _) = GetTrackDisplayRange();
        float t = (float)Math.Clamp((p.X - PadLeft) / plotW, 0.0, 1.0);
        float normY = (float)Math.Clamp(1.0 - ((p.Y - PadTop) / plotH), 0.0, 1.0);
        float val = minVal + ((maxVal - minVal) * normY);
        return (MathF.Round(t, 3), MathF.Round(val, 3));
    }

    private void TrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TrackCombo?.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            activeTrack = tag;
            selectedIndex = -1;
            Redraw();
        }
    }

    private void InterpCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressInterpChange || emitter is null) return;
        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        if (selectedIndex < 0 || selectedIndex >= keys.Count) return;
        if (InterpCombo?.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<VfxCurveInterpMode>(tag, out var mode))
        {
            CurveEditStarted?.Invoke();
            keys[selectedIndex].InterpMode = mode;
            WriteKeyframesBack(keys);
            CurveChanged?.Invoke();
            CurveEditCommitted?.Invoke();
            Redraw();
        }
    }

    private void AddKey_Click(object sender, RoutedEventArgs e)
    {
        if (emitter is null) return;
        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        float t = 0.5f;
        float val = VfxFloatProperty.EvaluateCurve(keys, t, 1f);
        CurveEditStarted?.Invoke();
        keys.Add(new VfxCurveKeyframe(t, val, VfxCurveInterpMode.Smooth));
        WriteKeyframesBack(keys);
        selectedIndex = GetActiveKeyframes().FindIndex(k => Math.Abs(k.Time - t) < 0.01f);
        CurveChanged?.Invoke();
        CurveEditCommitted?.Invoke();
        Redraw();
    }

    private void RemoveKey_Click(object sender, RoutedEventArgs e)
    {
        if (emitter is null) return;
        List<VfxCurveKeyframe> keys = GetActiveKeyframes();
        if (selectedIndex >= 0 && selectedIndex < keys.Count && keys.Count > 2)
        {
            CurveEditStarted?.Invoke();
            keys.RemoveAt(selectedIndex);
            WriteKeyframesBack(keys);
            selectedIndex = -1;
            CurveChanged?.Invoke();
            CurveEditCommitted?.Invoke();
            Redraw();
        }
    }

    private void ApplyPreset_Click(object sender, RoutedEventArgs e)
    {
        if (emitter is null) return;
        if (PresetCombo?.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<VfxCurvePresetKind>(tag, out var preset))
        {
            var (minVal, maxVal, _) = GetTrackDisplayRange();
            float hi = activeTrack is "Opacity" or "ColorR" or "ColorG" or "ColorB" ? 1f : activeTrack == "SpawnRate" ? Math.Max(20f, maxVal * 0.8f) : 2f;
            float lo = activeTrack == "Acceleration" ? -100f : 0f;
            CurveEditStarted?.Invoke();
            WriteKeyframesBack(VfxCurvePresets.Create(preset, lo, hi));
            selectedIndex = -1;
            CurveChanged?.Invoke();
            CurveEditCommitted?.Invoke();
            Redraw();
        }
    }
}
