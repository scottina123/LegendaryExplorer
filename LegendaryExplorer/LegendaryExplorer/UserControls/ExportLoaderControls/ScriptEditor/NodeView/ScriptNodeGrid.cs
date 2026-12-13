using System;
using System.Windows;
using System.Windows.Media;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.NodeView
{
    /// <summary>
    /// Draws a subtle dot-grid background synchronized with Nodify's viewport origin and zoom.
    /// </summary>
    public sealed class ScriptNodeGrid : FrameworkElement
    {
        private static readonly Brush MinorDotBrush = FreezeBrush(Color.FromRgb(48, 52, 60));
        private static readonly Brush MajorDotBrush = FreezeBrush(Color.FromRgb(68, 74, 86));

        public static readonly DependencyProperty OriginProperty = DependencyProperty.Register(
            nameof(Origin), typeof(Point), typeof(ScriptNodeGrid),
            new FrameworkPropertyMetadata(new Point(), FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            nameof(Zoom), typeof(double), typeof(ScriptNodeGrid),
            new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

        public Point Origin
        {
            get => (Point)GetValue(OriginProperty);
            set => SetValue(OriginProperty, value);
        }

        public double Zoom
        {
            get => (double)GetValue(ZoomProperty);
            set => SetValue(ZoomProperty, value);
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            if (Zoom <= 0 || ActualWidth <= 0 || ActualHeight <= 0)
            {
                return;
            }

            if (Zoom >= 0.45)
            {
                DrawDots(drawingContext, MinorDotBrush, 24, Math.Max(0.9, 1.1 * Math.Min(Zoom, 1.2)));
            }

            DrawDots(drawingContext, MajorDotBrush, Zoom >= 0.25 ? 120 : 480, Math.Max(1.3, 1.6 * Math.Min(Zoom, 1.2)));
        }

        private void DrawDots(DrawingContext drawingContext, Brush brush, double spacing, double radius)
        {
            double step = spacing * Zoom;
            if (step < 6)
            {
                return;
            }

            double startX = (Math.Ceiling(Origin.X / spacing) * spacing - Origin.X) * Zoom;
            double startY = (Math.Ceiling(Origin.Y / spacing) * spacing - Origin.Y) * Zoom;
            double size = radius * 2;

            for (double x = startX; x < ActualWidth; x += step)
            {
                for (double y = startY; y < ActualHeight; y += step)
                {
                    drawingContext.DrawRectangle(brush, null, new Rect(x - radius, y - radius, size, size));
                }
            }
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
