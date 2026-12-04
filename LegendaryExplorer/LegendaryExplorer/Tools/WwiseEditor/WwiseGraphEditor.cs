using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LegendaryExplorer.Tools.PathfindingNetworkEditor.Controls;

namespace LegendaryExplorer.Tools.WwiseEditor
{
    /// <summary>Arguments for a mouse button pressed over a node of the <see cref="WwiseGraphEditor"/>.</summary>
    public sealed class WwiseNodeMouseEventArgs : EventArgs
    {
        public WwiseNodeMouseEventArgs(WwiseHircObjNode node, MouseButtonEventArgs mouseArgs)
        {
            Node = node;
            MouseArgs = mouseArgs;
        }

        public WwiseHircObjNode Node { get; }
        public MouseButtonEventArgs MouseArgs { get; }
        public MouseButton ChangedButton => MouseArgs.ChangedButton;
    }

    /// <summary>
    /// WPF graph of a WwiseBank's HIRC objects, built on the Pathfinding Network Editor's
    /// <see cref="NetworkGraphEditor"/> (view transform, wheel zoom, middle-drag and arrow-key panning).
    /// Nodes draw themselves (<see cref="WwiseHircObjNode"/>); all links are drawn in one pass below them.
    /// </summary>
    public sealed class WwiseGraphEditor : NetworkGraphEditor, IDisposable
    {
        private readonly List<WwiseHircObjNode> _nodes = [];
        private readonly List<WwiseEdEdge> _edges = [];
        private readonly WwiseEdgeRenderer _edgeRenderer;
        private int _zCounter;
        private bool _draggingEnabled = true;
        private bool _edgeRefreshPending;

        // Interaction state
        private bool _panning;
        private MouseButton _panButton;
        private Point _lastPanPosition;
        private WwiseHircObjNode _draggedNode;
        private Point _lastDragGraphPosition;

        // View animation (centering on a node)
        private DispatcherTimer _viewAnimation;
        private Rect? _pendingCenterBounds;

        /// <summary>Preserve the background image, tile layer, base connection layer and the Wwise link layer.</summary>
        protected override int CanvasChildrenToPreserve => 4;

        public WwiseGraphEditor()
        {
            ShowScaleBar = false;
            _edgeRenderer = new WwiseEdgeRenderer(_edges) { IsHitTestVisible = false };
            _canvas.Children.Add(_edgeRenderer); // index 3: links are drawn below every node
            DrawTextShadows = CurrentZoom >= 1;
            CanvasTransform.Changed += OnViewTransformChanged;
            BackColor = System.Drawing.Color.FromArgb(167, 167, 167);
        }

        /// <summary>Raised when a mouse button is pressed over a node.</summary>
        public event EventHandler<WwiseNodeMouseEventArgs> NodeMouseDown;

        /// <summary>Raised when a mouse button is pressed over empty graph space.</summary>
        public event MouseButtonEventHandler BackgroundMouseDown;

        /// <summary>All HIRC/export nodes in the graph.</summary>
        public IReadOnlyList<WwiseHircObjNode> HircNodes => _nodes;

        /// <summary>All links in the graph.</summary>
        public IReadOnlyList<WwiseEdEdge> Edges => _edges;

        /// <summary>Text drop shadows are drawn at 100% zoom and above, as in the old graph.</summary>
        internal bool DrawTextShadows { get; private set; }

        private System.Drawing.Color _backColor;
        /// <summary>Graph background color.</summary>
        public System.Drawing.Color BackColor
        {
            get => _backColor;
            set
            {
                _backColor = value;
                var brush = new SolidColorBrush(Color.FromArgb(value.A, value.R, value.G, value.B));
                brush.Freeze();
                Background = brush;
            }
        }

        /// <summary>Current zoom. Setting it zooms around the center of the view.</summary>
        public double ViewScale
        {
            get => CurrentZoom;
            set => SetZoom(value);
        }

        public void AllowDragging() => _draggingEnabled = true;

        public void DisableDragging()
        {
            _draggingEnabled = false;
            EndDrag();
        }

        // ------------------------------------------------------------------
        //  Nodes and links
        // ------------------------------------------------------------------

        public void AddNode(WwiseHircObjNode node)
        {
            if (_nodes.Contains(node))
            {
                return;
            }

            _nodes.Add(node);
            node.g = this;
            var visual = new WwiseNodeVisual(node, this);
            node.Host = visual;
            _canvas.Children.Add(visual);
            node.ZOrder = ++_zCounter;
            Panel.SetZIndex(visual, node.ZOrder);
        }

        public void AddEdge(WwiseEdEdge edge)
        {
            _edges.Add(edge);
            UpdateEdge(edge);
        }

        /// <summary>Draws <paramref name="node"/> above every other node.</summary>
        internal void BringToFront(WwiseHircObjNode node)
        {
            if (node.Host != null && node.ZOrder != _zCounter)
            {
                node.ZOrder = ++_zCounter;
                Panel.SetZIndex(node.Host, node.ZOrder);
            }
        }

        /// <summary>Removes every node and link.</summary>
        public override void ClearAll()
        {
            EndPan();
            EndDrag();
            base.ClearAll(); // removes the node elements (canvas children after the preserved layers)
            foreach (WwiseHircObjNode node in _nodes)
            {
                node.Host = null;
            }
            _nodes.Clear();
            _edges.Clear();
            _zCounter = 0;
            _edgeRenderer.InvalidateVisual();
        }

        /// <summary>Recomputes the curve of <paramref name="edge"/> from the current node positions.</summary>
        public static void UpdateEdge(WwiseEdEdge edge)
        {
            Rect b1 = edge.start.GlobalBounds;
            Rect b2 = edge.end.GlobalBounds;
            Point start = b1.TopLeft;
            Point end = b2.TopLeft;
            double h1x, h1y, h2x, h2y;
            if (edge is VarEdge)
            {
                start.X += b1.Width * 0.5;
                start.Y += b1.Height;
                h1x = h2x = 0;
                h1y = end.Y > start.Y ? 200 * Math.Log10((end.Y - start.Y) / 200 + 1) : 200 * Math.Log10((start.Y - end.Y) / 100 + 1);
                if (h1y < 15)
                {
                    h1y = 15;
                }

                end.X += b2.Width / 2;
                h2y = 0;
                end.Y += b2.Height / 2;
            }
            else
            {
                start.X += b1.Width;
                start.Y += b1.Height * 0.5;
                end.Y += b2.Height * 0.5;
                h1x = h2x = end.X > start.X ? 200 * Math.Log10((end.X - start.X) / 200 + 1) : 200 * Math.Log10((start.X - end.X) / 100 + 1);
                if (h1x < 15)
                {
                    h1x = h2x = 15;
                }
                h1y = h2y = 0;
            }

            var geometry = new StreamGeometry();
            using (StreamGeometryContext ctx = geometry.Open())
            {
                ctx.BeginFigure(start, isFilled: false, isClosed: false);
                ctx.BezierTo(new Point(start.X + h1x, start.Y + h1y), new Point(end.X - h2x, end.Y - h2y), end,
                    isStroked: true, isSmoothJoin: false);
            }
            geometry.Freeze();
            edge.Geometry = geometry;
            (edge.originator?.g ?? edge.end?.g)?.RequestEdgeRefresh();
        }

        /// <summary>Coalesces link redraws into one per frame.</summary>
        internal void RequestEdgeRefresh()
        {
            if (_edgeRefreshPending)
            {
                return;
            }

            _edgeRefreshPending = true;
            Dispatcher.InvokeAsync(() =>
            {
                _edgeRefreshPending = false;
                _edgeRenderer.InvalidateVisual();
            }, DispatcherPriority.Render);
        }

        /// <summary>The topmost node under a graph-space point, or <see langword="null"/>.</summary>
        public WwiseHircObjNode PickNode(Point graphPoint) => PickNode(_nodes, graphPoint);

        /// <summary>The topmost (highest <see cref="WwiseHircObjNode.ZOrder"/>) of <paramref name="nodes"/> under a graph-space point.</summary>
        internal static WwiseHircObjNode PickNode(IEnumerable<WwiseHircObjNode> nodes, Point graphPoint)
        {
            WwiseHircObjNode picked = null;
            foreach (WwiseHircObjNode node in nodes)
            {
                if ((picked == null || node.ZOrder > picked.ZOrder) && node.ContainsGraphPoint(graphPoint))
                {
                    picked = node;
                }
            }
            return picked;
        }

        // ------------------------------------------------------------------
        //  View
        // ------------------------------------------------------------------

        /// <summary>
        /// Pans (without zooming) so <paramref name="bounds"/> is centered in the view, animating over
        /// <paramref name="durationMs"/> milliseconds. A new call replaces a running animation.
        /// </summary>
        public void AnimateViewToCenterBounds(Rect bounds, int durationMs)
        {
            if (bounds.IsEmpty)
            {
                return;
            }

            _viewAnimation?.Stop();
            if (ActualWidth <= 0 || ActualHeight <= 0)
            {
                _pendingCenterBounds = bounds; // applied once the control has a size
                return;
            }

            _pendingCenterBounds = null;
            Matrix startMatrix = CanvasTransform.Matrix;
            double zoom = startMatrix.M11;
            double targetX = ActualWidth / 2 - (bounds.X + bounds.Width / 2) * zoom;
            double targetY = ActualHeight / 2 - (bounds.Y + bounds.Height / 2) * zoom;
            if (durationMs <= 0)
            {
                CanvasTransform.Matrix = new Matrix(zoom, 0, 0, zoom, targetX, targetY);
                return;
            }

            double startX = startMatrix.OffsetX;
            double startY = startMatrix.OffsetY;
            DateTime startTime = DateTime.UtcNow;
            _viewAnimation = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _viewAnimation.Tick += (_, _) =>
            {
                double t = Math.Clamp((DateTime.UtcNow - startTime).TotalMilliseconds / durationMs, 0.0, 1.0);
                double zoomNow = CanvasTransform.Matrix.M11;
                CanvasTransform.Matrix = new Matrix(zoomNow, 0, 0, zoomNow,
                    startX + (targetX - startX) * t, startY + (targetY - startY) * t);
                if (t >= 1.0)
                {
                    _viewAnimation?.Stop();
                }
            };
            _viewAnimation.Start();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            WwiseHircObjNode.TextPixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if (_pendingCenterBounds is Rect pending && ActualWidth > 0 && ActualHeight > 0)
            {
                AnimateViewToCenterBounds(pending, 0);
            }
        }

        private void OnViewTransformChanged(object sender, EventArgs e)
        {
            bool drawShadows = CurrentZoom >= 1;
            if (drawShadows != DrawTextShadows)
            {
                DrawTextShadows = drawShadows;
                foreach (WwiseHircObjNode node in _nodes)
                {
                    node.Host?.InvalidateVisual();
                }
            }
        }

        /// <summary>
        /// Renders the whole graph (every node and link, at 100% zoom) onto <paramref name="background"/>.
        /// Returns <see langword="null"/> when the graph is empty.
        /// </summary>
        public BitmapSource RenderGraphImage(Color background)
        {
            Rect bounds = Rect.Empty;
            foreach (WwiseHircObjNode node in _nodes)
            {
                bounds.Union(node.GlobalFullBounds);
            }
            foreach (WwiseEdEdge edge in _edges)
            {
                if (edge.Geometry != null && edge.Pen != null)
                {
                    bounds.Union(edge.Geometry.GetRenderBounds(edge.Pen));
                }
            }
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return null;
            }

            double left = Math.Floor(bounds.X);
            double top = Math.Floor(bounds.Y);
            int width = (int)Math.Ceiling(bounds.Right - left);
            int height = (int)Math.Ceiling(bounds.Bottom - top);

            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                var backgroundBrush = new SolidColorBrush(background);
                backgroundBrush.Freeze();
                dc.DrawRectangle(backgroundBrush, null, new Rect(0, 0, width, height));
                dc.PushTransform(new TranslateTransform(-left, -top));
                _edgeRenderer.Draw(dc);
                foreach (WwiseHircObjNode node in _nodes.OrderBy(node => node.ZOrder))
                {
                    dc.PushTransform(new TranslateTransform(node.OffsetX, node.OffsetY));
                    node.Draw(dc, drawShadows: true);
                    dc.Pop();
                }
                dc.Pop();
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        // ------------------------------------------------------------------
        //  Input
        //  Handled in the Preview phase so the base editor's own mouse handling
        //  (right-drag pan, GraphNode dragging/selection) never runs for this graph.
        //  Wheel zoom, arrow-key panning and the hover panel stay with the base class.
        // ------------------------------------------------------------------

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (e.Handled)
            {
                return;
            }

            Focus();
            Point screenPosition = e.GetPosition(this);
            Point graphPosition = ScreenToGraph(screenPosition);
            WwiseHircObjNode node = PickNode(graphPosition);
            if (node != null)
            {
                NodeMouseDown?.Invoke(this, new WwiseNodeMouseEventArgs(node, e));
                if (e.ChangedButton == MouseButton.Left && _draggingEnabled && _draggedNode == null && !_panning)
                {
                    _draggedNode = node;
                    _lastDragGraphPosition = graphPosition;
                    node.MoveToFront();
                    CaptureMouse();
                }
            }
            else
            {
                BackgroundMouseDown?.Invoke(this, e);
                if (e.ChangedButton is MouseButton.Left or MouseButton.Middle && _draggedNode == null && !_panning)
                {
                    _panning = true;
                    _panButton = e.ChangedButton;
                    _lastPanPosition = screenPosition;
                    CaptureMouse();
                }
            }

            e.Handled = true;
        }

        protected override void OnPreviewMouseMove(MouseEventArgs e)
        {
            base.OnPreviewMouseMove(e);
            if (_panning)
            {
                Point position = e.GetPosition(this);
                Pan(position.X - _lastPanPosition.X, position.Y - _lastPanPosition.Y);
                _lastPanPosition = position;
                e.Handled = true;
            }
            else if (_draggedNode != null)
            {
                Point graphPosition = ScreenToGraph(e.GetPosition(this));
                double dx = graphPosition.X - _lastDragGraphPosition.X;
                double dy = graphPosition.Y - _lastDragGraphPosition.Y;
                _lastDragGraphPosition = graphPosition;
                if (dx != 0 || dy != 0)
                {
                    MoveDraggedNodes(dx, dy);
                }
                e.Handled = true;
            }
        }

        protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseUp(e);
            if (_panning && e.ChangedButton == _panButton)
            {
                EndPan();
                e.Handled = true;
            }
            else if (_draggedNode != null && e.ChangedButton == MouseButton.Left)
            {
                EndDrag();
                e.Handled = true;
            }
            else if (e.ChangedButton != MouseButton.Right)
            {
                // Keep the base editor's GraphNode selection logic out of this graph.
                e.Handled = true;
            }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            _panning = false;
            _draggedNode = null;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                switch (e.Key)
                {
                    case Key.OemMinus:
                    case Key.Subtract:
                        SetZoom(CurrentZoom * 0.8);
                        e.Handled = true;
                        return;
                    case Key.OemPlus:
                    case Key.Add:
                        SetZoom(CurrentZoom * 1.2);
                        e.Handled = true;
                        return;
                }
            }
            base.OnKeyDown(e);
        }

        /// <summary>Moves the dragged node and every other selected node, keeping their links attached.</summary>
        private void MoveDraggedNodes(double dx, double dy)
        {
            var edgesToUpdate = new HashSet<WwiseEdEdge>();
            _draggedNode.OffsetBy(dx, dy);
            edgesToUpdate.UnionWith(_draggedNode.Edges);
            foreach (WwiseHircObjNode node in _nodes)
            {
                if (node.IsSelected && node != _draggedNode)
                {
                    node.OffsetBy(dx, dy);
                    edgesToUpdate.UnionWith(node.Edges);
                }
            }

            foreach (WwiseEdEdge edge in edgesToUpdate)
            {
                UpdateEdge(edge);
            }
        }

        private void EndPan()
        {
            if (!_panning)
            {
                return;
            }

            _panning = false;
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
        }

        private void EndDrag()
        {
            if (_draggedNode == null)
            {
                return;
            }

            _draggedNode = null;
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
        }

        public void Dispose()
        {
            _viewAnimation?.Stop();
            CanvasTransform.Changed -= OnViewTransformChanged;
            ClearAll();
        }
    }

    /// <summary>Renders one <see cref="WwiseHircObjNode"/> at its graph position.</summary>
    internal sealed class WwiseNodeVisual : FrameworkElement
    {
        private readonly WwiseGraphEditor _graph;
        private readonly TranslateTransform _position = new();

        public WwiseNodeVisual(WwiseHircObjNode node, WwiseGraphEditor graph)
        {
            Node = node;
            _graph = graph;
            IsHitTestVisible = false; // the graph picks nodes itself (WwiseGraphEditor.PickNode)
            RenderTransform = _position;
            UpdatePosition();
        }

        public WwiseHircObjNode Node { get; }

        public void UpdatePosition()
        {
            _position.X = Node.OffsetX;
            _position.Y = Node.OffsetY;
        }

        protected override void OnRender(DrawingContext dc) => Node.Draw(dc, _graph.DrawTextShadows);
    }

    /// <summary>Draws every Wwise link in a single render pass.</summary>
    internal sealed class WwiseEdgeRenderer : FrameworkElement
    {
        private readonly List<WwiseEdEdge> _edges;

        public WwiseEdgeRenderer(List<WwiseEdEdge> edges) => _edges = edges;

        protected override void OnRender(DrawingContext dc) => Draw(dc);

        internal void Draw(DrawingContext dc)
        {
            foreach (WwiseEdEdge edge in _edges)
            {
                if (edge.Geometry != null && edge.Pen != null)
                {
                    dc.DrawGeometry(null, edge.Pen, edge.Geometry);
                }
            }
        }
    }
}
