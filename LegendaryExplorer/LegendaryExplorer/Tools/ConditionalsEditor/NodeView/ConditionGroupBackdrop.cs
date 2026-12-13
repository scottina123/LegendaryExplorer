using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace LegendaryExplorer.Tools.ConditionalsEditor.NodeView
{
    /// <summary>
    /// Renders translucent nested group frames (OR, nested AND, NOT) and OR branch divider lines
    /// behind condition nodes and wires, synchronized 1:1 with Nodify's viewport origin and zoom.
    /// </summary>
    public sealed class ConditionGroupBackdrop : FrameworkElement
    {
        private static readonly Typeface BoldTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface RegularTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        // OR group palette (violet/purple — always clearly visible, brighter when a member is selected)
        private static readonly Brush OrFill = FreezeBrush(Color.FromArgb(34, 168, 85, 247));
        private static readonly Brush OrFillSelected = FreezeBrush(Color.FromArgb(48, 168, 85, 247));
        private static readonly Pen OrBorder = FreezePen(Color.FromArgb(215, 168, 85, 247), 1.9);
        private static readonly Pen OrBorderSelected = FreezePen(Color.FromArgb(255, 216, 180, 254), 2.4);
        private static readonly Pen OrDividerPen = FreezePen(Color.FromArgb(205, 192, 132, 252), 1.6, dashed: true);
        private static readonly Pen OrDividerPillBorder = FreezePen(Color.FromArgb(225, 192, 132, 252), 1.2);
        private static readonly Brush OrBadgeFill = FreezeBrush(Color.FromRgb(88, 44, 138));
        private static readonly Brush OrBadgeText = FreezeBrush(Color.FromRgb(243, 232, 255));

        // Nested AND group palette (sky cyan)
        private static readonly Brush AndFill = FreezeBrush(Color.FromArgb(28, 56, 189, 248));
        private static readonly Brush AndFillSelected = FreezeBrush(Color.FromArgb(42, 56, 189, 248));
        private static readonly Pen AndBorder = FreezePen(Color.FromArgb(195, 56, 189, 248), 1.6, dashed: true);
        private static readonly Pen AndBorderSelected = FreezePen(Color.FromArgb(245, 125, 211, 252), 2.2, dashed: false);
        private static readonly Brush AndBadgeFill = FreezeBrush(Color.FromRgb(23, 66, 94));
        private static readonly Brush AndBadgeText = FreezeBrush(Color.FromRgb(224, 242, 254));

        // NOT negated group palette (crimson)
        private static readonly Brush NotFill = FreezeBrush(Color.FromArgb(36, 239, 68, 68));
        private static readonly Brush NotFillSelected = FreezeBrush(Color.FromArgb(52, 239, 68, 68));
        private static readonly Pen NotBorder = FreezePen(Color.FromArgb(215, 248, 113, 113), 1.9);
        private static readonly Pen NotBorderSelected = FreezePen(Color.FromArgb(255, 254, 202, 202), 2.4);
        private static readonly Pen NotDividerPen = FreezePen(Color.FromArgb(205, 252, 165, 165), 1.6, dashed: true);
        private static readonly Pen NotDividerPillBorder = FreezePen(Color.FromArgb(225, 252, 165, 165), 1.2);
        private static readonly Brush NotBadgeFill = FreezeBrush(Color.FromRgb(127, 29, 29));
        private static readonly Brush NotBadgeText = FreezeBrush(Color.FromRgb(254, 226, 226));

        private static readonly Brush SubtitleBrush = FreezeBrush(Color.FromArgb(205, 203, 213, 225));

        public static readonly DependencyProperty OriginProperty = DependencyProperty.Register(
            nameof(Origin), typeof(Point), typeof(ConditionGroupBackdrop),
            new FrameworkPropertyMetadata(new Point(), FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
            nameof(Zoom), typeof(double), typeof(ConditionGroupBackdrop),
            new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FramesProperty = DependencyProperty.Register(
            nameof(Frames), typeof(IEnumerable<ConditionGroupFrame>), typeof(ConditionGroupBackdrop),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnFramesChanged));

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

        public IEnumerable<ConditionGroupFrame> Frames
        {
            get => (IEnumerable<ConditionGroupFrame>)GetValue(FramesProperty);
            set => SetValue(FramesProperty, value);
        }

        private static void OnFramesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ConditionGroupBackdrop backdrop)
            {
                return;
            }

            if (e.OldValue is INotifyCollectionChanged oldNcc)
            {
                oldNcc.CollectionChanged -= backdrop.Frames_CollectionChanged;
            }

            if (e.NewValue is INotifyCollectionChanged newNcc)
            {
                newNcc.CollectionChanged += backdrop.Frames_CollectionChanged;
            }

            backdrop.InvalidateVisual();
        }

        private void Frames_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Frames == null || Zoom <= 0 || ActualWidth <= 0 || ActualHeight <= 0)
            {
                return;
            }

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // Match Nodify's world-to-screen transform: screen = (world - Origin) * Zoom
            var matrix = new Matrix(Zoom, 0, 0, Zoom, -Origin.X * Zoom, -Origin.Y * Zoom);
            dc.PushTransform(new MatrixTransform(matrix));
            try
            {
                foreach (ConditionGroupFrame frame in Frames)
                {
                    if (frame.Bounds.IsEmpty || frame.Bounds.Width <= 0 || frame.Bounds.Height <= 0)
                    {
                        continue;
                    }

                    bool highlight = frame.HasSelectedMember || frame.IsFullySelected;
                    (Brush fill, Pen border, Brush badgeFill, Brush badgeText) = frame.IsNegated
                        ? (highlight ? NotFillSelected : NotFill, highlight ? NotBorderSelected : NotBorder, NotBadgeFill, NotBadgeText)
                        : frame.IsOr
                            ? (highlight ? OrFillSelected : OrFill, highlight ? OrBorderSelected : OrBorder, OrBadgeFill, OrBadgeText)
                            : (highlight ? AndFillSelected : AndFill, highlight ? AndBorderSelected : AndBorder, AndBadgeFill, AndBadgeText);

                    // Rounded group frame background + border
                    dc.DrawRoundedRectangle(fill, border, frame.Bounds, 11, 11);

                    // Crisp header pill badge (e.g. "OR" + "any branch passes")
                    var labelText = new FormattedText(
                        frame.Label,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        BoldTypeface,
                        11.5,
                        badgeText,
                        dpi);

                    double badgePadX = 8;
                    double badgeH = 20;
                    double badgeW = labelText.Width + badgePadX * 2;
                    var badgeRect = new Rect(frame.Bounds.X + 10, frame.Bounds.Y + 7, badgeW, badgeH);
                    dc.DrawRoundedRectangle(badgeFill, null, badgeRect, 4, 4);
                    dc.DrawText(labelText, new Point(badgeRect.X + badgePadX, badgeRect.Y + (badgeH - labelText.Height) / 2.0));

                    var subText = new FormattedText(
                        frame.Subtitle,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        RegularTypeface,
                        10.5,
                        SubtitleBrush,
                        dpi);

                    double subX = badgeRect.Right + 8;
                    if (subX + subText.Width < frame.Bounds.Right - 8)
                    {
                        dc.DrawText(subText, new Point(subX, badgeRect.Y + (badgeH - subText.Height) / 2.0));
                    }

                    // Store hit-testable header rect in world coordinates (clickable to select the whole group!)
                    frame.HeaderRect = new Rect(
                        badgeRect.X,
                        badgeRect.Y,
                        Math.Min(frame.Bounds.Width - 20, badgeW + subText.Width + 14),
                        badgeH);

                    // Draw dashed divider lines with centered "OR" pill separating each OR branch
                    if (frame.Dividers.Count > 0)
                    {
                        Pen dividerPen = frame.IsNegated ? NotDividerPen : OrDividerPen;
                        Pen pillBorder = frame.IsNegated ? NotDividerPillBorder : OrDividerPillBorder;

                        foreach (GroupDividerLine divider in frame.Dividers)
                        {
                            var divText = new FormattedText(
                                divider.Label,
                                CultureInfo.InvariantCulture,
                                FlowDirection.LeftToRight,
                                BoldTypeface,
                                10.5,
                                badgeText,
                                dpi);

                            double pillPadX = 8;
                            double pillW = divText.Width + pillPadX * 2;
                            double pillH = 18;
                            var pillRect = new Rect(
                                divider.BadgeCenter.X - pillW / 2.0,
                                divider.BadgeCenter.Y - pillH / 2.0,
                                pillW,
                                pillH);

                            bool isHorizontal = Math.Abs(divider.End.X - divider.Start.X) >= Math.Abs(divider.End.Y - divider.Start.Y);
                            if (isHorizontal)
                            {
                                double y = divider.Start.Y;
                                if (pillRect.Left - 6 > divider.Start.X)
                                {
                                    dc.DrawLine(dividerPen, new Point(divider.Start.X, y), new Point(pillRect.Left - 6, y));
                                }
                                if (divider.End.X > pillRect.Right + 6)
                                {
                                    dc.DrawLine(dividerPen, new Point(pillRect.Right + 6, y), new Point(divider.End.X, y));
                                }
                            }
                            else
                            {
                                double x = divider.Start.X;
                                if (pillRect.Top - 6 > divider.Start.Y)
                                {
                                    dc.DrawLine(dividerPen, new Point(x, divider.Start.Y), new Point(x, pillRect.Top - 6));
                                }
                                if (divider.End.Y > pillRect.Bottom + 6)
                                {
                                    dc.DrawLine(dividerPen, new Point(x, pillRect.Bottom + 6), new Point(x, divider.End.Y));
                                }
                            }

                            dc.DrawRoundedRectangle(badgeFill, pillBorder, pillRect, 9, 9);
                            dc.DrawText(divText, new Point(
                                pillRect.X + pillPadX,
                                pillRect.Y + (pillH - divText.Height) / 2.0));
                        }
                    }
                }
            }
            finally
            {
                dc.Pop();
            }
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static Pen FreezePen(Color color, double thickness, bool dashed = false)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, thickness);
            if (dashed)
            {
                pen.DashStyle = new DashStyle([6, 4], 0);
            }
            pen.Freeze();
            return pen;
        }
    }
}
