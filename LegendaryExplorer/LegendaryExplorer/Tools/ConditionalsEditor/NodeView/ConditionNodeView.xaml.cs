using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.ConditionalsEditor.GraphView;
using LegendaryExplorerCore.Packages;
using Nodify;
using Nodify.Events;
using Nodify.Interactivity;

namespace LegendaryExplorer.Tools.ConditionalsEditor.NodeView
{
    /// <summary>
    /// Interactive Kismet / Sequence Editor-style sequential True/False node canvas for editing ME3/LE3 conditionals.
    /// </summary>
    public partial class ConditionNodeView : UserControl
    {
        private static readonly Brush ExpressionNormalBrush = FreezeBrush(Color.FromRgb(207, 214, 228));
        private static readonly Brush ExpressionHighlightBgBrush = FreezeBrush(Color.FromRgb(107, 79, 18));
        private static readonly Brush ExpressionHighlightFgBrush = FreezeBrush(Color.FromRgb(255, 243, 176));

        private readonly Dictionary<ItemContainer, PreviewLocationChanged> _previewLocationHandlers = new();
        private readonly FlowDocument _expressionDocument;
        private readonly Paragraph _expressionParagraph;

        private ConditionNodeGraphViewModel _currentViewModel;
        private IPlotElementReference _editingPlotLabel;
        private ConditionVisualNode _contextMenuTargetNode;
        private ConditionConnection _contextMenuTargetConnection;
        private Point? _leftClickEmptyCanvasStart;
        private Point? _rightClickStart;
        private bool _pendingInitialFit;

        /// <summary>
        /// Raised whenever any edit in the node view mutates the underlying <see cref="ConditionGraphRootViewModel"/>.
        /// </summary>
        public event EventHandler GraphModified;

        public ConditionNodeView()
        {
            InitializeComponent();
            _expressionParagraph = new Paragraph { Margin = new Thickness(0) };
            _expressionDocument = new FlowDocument(_expressionParagraph)
            {
                PagePadding = new Thickness(0),
                FontFamily = GeneratedExpressionBox.FontFamily,
                FontSize = GeneratedExpressionBox.FontSize
            };
            GeneratedExpressionBox.Document = _expressionDocument;

            ConfigureCanvasGestures();
            DataContextChanged += ConditionNodeView_DataContextChanged;
            Loaded += ConditionNodeView_Loaded;
            IsVisibleChanged += ConditionNodeView_IsVisibleChanged;
            AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(ConditionNodeView_LostKeyboardFocus));
        }

        private void ConditionNodeView_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.OldFocus is TextBoxBase)
            {
                _currentViewModel?.CommitInlineEditBoundary();
            }
        }

        private void ConfigureCanvasGestures()
        {
            NodifyEditor.EnableCuttingLinePreview = true;
            var gestures = new EditorGestures();

            // Sequence Editor camera controls:
            // - Plain Left-drag (or Middle-drag) on empty canvas pans the camera
            // - Shift+Left-drag on empty canvas draws a multi-select marquee box
            // - Ctrl+Left-drag on empty canvas toggles selection in marquee box
            // - Alt+Left-drag slices wires with the cutting line
            gestures.Editor.Pan.Value = new AnyGesture(
                new Nodify.Interactivity.MouseGesture(MouseAction.LeftClick, ModifierKeys.None),
                new Nodify.Interactivity.MouseGesture(MouseAction.MiddleClick, ModifierKeys.None));

            gestures.Editor.Selection.Replace.Unbind();
            gestures.Editor.Selection.Remove.Unbind();
            gestures.Editor.Selection.Append.Value = new Nodify.Interactivity.MouseGesture(
                MouseAction.LeftClick, ModifierKeys.Shift, ignoreModifierKeysOnRelease: true);
            gestures.Editor.Selection.Invert.Value = new Nodify.Interactivity.MouseGesture(
                MouseAction.LeftClick, ModifierKeys.Control, ignoreModifierKeysOnRelease: true);

            gestures.Editor.Cutting.Value = new AnyGesture(
                new Nodify.Interactivity.MouseGesture(MouseAction.LeftClick, ModifierKeys.Alt, ignoreModifierKeysOnRelease: true),
                new Nodify.Interactivity.MouseGesture(MouseAction.LeftClick, ModifierKeys.Alt | ModifierKeys.Shift, ignoreModifierKeysOnRelease: true));

            NodeCanvas.InputGestures = gestures;
        }

        private void ConditionNodeView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_pendingInitialFit && IsVisible)
            {
                ScheduleAutoLayoutAndFit();
            }
        }

        private void ConditionNodeView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible && _pendingInitialFit && _currentViewModel != null)
            {
                ScheduleAutoLayoutAndFit();
            }
        }

        private void ConditionNodeView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            if (_currentViewModel != null)
            {
                _currentViewModel.GraphModified -= ViewModel_GraphModified;
                _currentViewModel.EmptyCanvasConnectionRequested -= ViewModel_EmptyCanvasConnectionRequested;
                _currentViewModel.VisualOverlayChanged -= ViewModel_VisualOverlayChanged;
                _currentViewModel.HighlightedSpansChanged -= ViewModel_HighlightedSpansChanged;
            }

            _currentViewModel = e.NewValue as ConditionNodeGraphViewModel;

            if (_currentViewModel != null)
            {
                _currentViewModel.GraphModified += ViewModel_GraphModified;
                _currentViewModel.EmptyCanvasConnectionRequested += ViewModel_EmptyCanvasConnectionRequested;
                _currentViewModel.VisualOverlayChanged += ViewModel_VisualOverlayChanged;
                _currentViewModel.HighlightedSpansChanged += ViewModel_HighlightedSpansChanged;
                _pendingInitialFit = true;

                GroupBackdrop?.InvalidateVisual();
                UpdateGeneratedExpressionDocument();

                if (IsLoaded && IsVisible)
                {
                    ScheduleAutoLayoutAndFit();
                }
            }
            else
            {
                GroupBackdrop?.InvalidateVisual();
                UpdateGeneratedExpressionDocument();
            }
        }

        private void ViewModel_VisualOverlayChanged(object sender, EventArgs e)
        {
            GroupBackdrop?.InvalidateVisual();
        }

        private void ViewModel_HighlightedSpansChanged(object sender, EventArgs e)
        {
            UpdateGeneratedExpressionDocument();
        }

        private void UpdateGeneratedExpressionDocument()
        {
            if (GeneratedExpressionBox == null) return;

            string expr = _currentViewModel?.GeneratedExpression ?? string.Empty;
            IReadOnlyList<ExpressionHighlightSpan> spans = _currentViewModel?.HighlightedSpans ?? [];

            _expressionParagraph.Inlines.Clear();
            Run firstHighlightRun = null;

            if (string.IsNullOrEmpty(expr))
            {
                _expressionParagraph.Inlines.Add(new Run(string.Empty));
            }
            else if (spans.Count == 0)
            {
                _expressionParagraph.Inlines.Add(new Run(expr) { Foreground = ExpressionNormalBrush });
            }
            else
            {
                int cursor = 0;
                foreach (ExpressionHighlightSpan span in spans)
                {
                    int start = Math.Clamp(span.Start, 0, expr.Length);
                    int end = Math.Clamp(span.Start + span.Length, start, expr.Length);
                    if (end <= cursor) continue;

                    if (start > cursor)
                    {
                        _expressionParagraph.Inlines.Add(new Run(expr[cursor..start]) { Foreground = ExpressionNormalBrush });
                    }

                    int hlStart = Math.Max(start, cursor);
                    var hlRun = new Run(expr[hlStart..end])
                    {
                        Background = ExpressionHighlightBgBrush,
                        Foreground = ExpressionHighlightFgBrush,
                        FontWeight = FontWeights.Bold
                    };
                    firstHighlightRun ??= hlRun;
                    _expressionParagraph.Inlines.Add(hlRun);
                    cursor = end;
                }

                if (cursor < expr.Length)
                {
                    _expressionParagraph.Inlines.Add(new Run(expr[cursor..]) { Foreground = ExpressionNormalBrush });
                }
            }

            if (firstHighlightRun != null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    try
                    {
                        Rect charRect = firstHighlightRun.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                        if (!charRect.IsEmpty && double.IsFinite(charRect.Top))
                        {
                            GeneratedExpressionBox.ScrollToVerticalOffset(Math.Max(0, charRect.Top - 8));
                        }
                    }
                    catch
                    {
                        // Ignore layout timing issues if control unloaded
                    }
                });
            }
        }

        private void ViewModel_GraphModified(object sender, EventArgs e)
        {
            GraphModified?.Invoke(this, EventArgs.Empty);
        }

        private void ScheduleAutoLayoutAndFit()
        {
            _pendingInitialFit = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!IsVisible || _currentViewModel == null || !_currentViewModel.IsFullyParsed)
                {
                    return;
                }

                _currentViewModel.AutoLayout(recordHistory: false);
                Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
            });
        }

        public void FitGraphToView()
        {
            if (_currentViewModel == null || _currentViewModel.Nodes.Count == 0 || NodeCanvas == null)
            {
                return;
            }

            Rect bounds = Rect.Empty;
            foreach (ConditionVisualNode node in _currentViewModel.Nodes)
            {
                double w = node.MeasuredSize.Width > 20 ? node.MeasuredSize.Width : (node.IsCondition ? 305 : 130);
                double h = node.MeasuredSize.Height > 20 ? node.MeasuredSize.Height : (node.IsCondition ? 134 : 54);
                bounds.Union(new Rect(node.Location, new Size(w, h)));
            }

            if (bounds.IsEmpty)
            {
                return;
            }

            // Include nested group frames so Fit to View never clips group headers
            foreach (ConditionGroupFrame frame in _currentViewModel.GroupFrames)
            {
                if (!frame.Bounds.IsEmpty)
                {
                    bounds.Union(frame.Bounds);
                }
            }

            bounds.Inflate(64, 64);
            NodeCanvas.FitToScreen(bounds);
            if (NodeCanvas.ViewportZoom > 1.0)
            {
                NodeCanvas.ViewportZoom = 1.0;
                double centerX = bounds.X + bounds.Width / 2.0;
                double centerY = bounds.Y + bounds.Height / 2.0;
                NodeCanvas.ViewportLocation = new Point(
                    centerX - NodeCanvas.ActualWidth / 2.0,
                    centerY - NodeCanvas.ActualHeight / 2.0);
            }
            GroupBackdrop?.InvalidateVisual();
        }

        #region Toolbar & Context Menus

        private void AddNodeMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not Button button)
            {
                return;
            }

            ContextMenu menu = BuildAddConditionContextMenu(kind => _currentViewModel.AppendAndStep(kind));
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void QuickAddAndStep_Click(object sender, RoutedEventArgs e)
        {
            _currentViewModel?.AppendAndStep(ConditionNodeKind.BoolCondition);
        }

        private void QuickAddOrBranch_Click(object sender, RoutedEventArgs e)
        {
            _currentViewModel?.AppendOrBranch(ConditionNodeKind.BoolCondition);
        }

        private void NodeContextMenu_AddAndStep_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem { Tag: string kindStr } item)
            {
                return;
            }

            if (!Enum.TryParse(kindStr, out ConditionNodeKind kind))
            {
                return;
            }

            ConditionVisualNode visual = ResolveContextMenuNode(item);
            if (visual is { IsCondition: true })
            {
                _currentViewModel.AppendAndStep(kind, visual);
                e.Handled = true;
            }
        }

        private void NodeContextMenu_AddOrBranch_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem { Tag: string kindStr } item)
            {
                return;
            }

            if (!Enum.TryParse(kindStr, out ConditionNodeKind kind))
            {
                return;
            }

            ConditionVisualNode visual = ResolveContextMenuNode(item);
            if (visual is { IsCondition: true })
            {
                _currentViewModel.AppendOrBranch(kind, visual);
                e.Handled = true;
            }
        }

        private void WireContextMenu_Insert_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem { Tag: string kindStr } item)
            {
                return;
            }

            if (!Enum.TryParse(kindStr, out ConditionNodeKind kind))
            {
                return;
            }

            ConditionConnection conn = ResolveContextMenuConnection(item);
            if (conn != null)
            {
                _currentViewModel.InsertConditionOnWire(conn, kind);
                e.Handled = true;
            }
        }

        private ConditionVisualNode ResolveContextMenuNode(MenuItem item)
        {
            DependencyObject current = item;
            while (current != null)
            {
                if (current is FrameworkElement fe)
                {
                    if (fe.DataContext is ConditionVisualNode directNode)
                    {
                        return directNode;
                    }
                    if (fe.DataContext is FrameworkElement { DataContext: ConditionVisualNode nestedNode })
                    {
                        return nestedNode;
                    }
                }

                if (current is ContextMenu { PlacementTarget: FrameworkElement { DataContext: ConditionVisualNode targetNode } })
                {
                    return targetNode;
                }

                current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
            }

            if (_contextMenuTargetNode != null && _currentViewModel?.Nodes.Contains(_contextMenuTargetNode) == true)
            {
                return _contextMenuTargetNode;
            }

            return _currentViewModel?.SelectedNodes.Count == 1
                ? _currentViewModel.SelectedNodes[0]
                : null;
        }

        private ConditionConnection ResolveContextMenuConnection(MenuItem item)
        {
            DependencyObject current = item;
            while (current != null)
            {
                if (current is FrameworkElement fe)
                {
                    if (fe.DataContext is ConditionConnection directConn)
                    {
                        return directConn;
                    }
                    if (fe.DataContext is FrameworkElement { DataContext: ConditionConnection nestedConn })
                    {
                        return nestedConn;
                    }
                }

                if (current is ContextMenu { PlacementTarget: FrameworkElement { DataContext: ConditionConnection targetConn } })
                {
                    return targetConn;
                }

                current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
            }

            return _contextMenuTargetConnection != null && _currentViewModel?.Connections.Contains(_contextMenuTargetConnection) == true
                ? _contextMenuTargetConnection
                : null;
        }

        private void ViewModel_EmptyCanvasConnectionRequested(object sender, ConditionPin sourcePin)
        {
            if (_currentViewModel == null || sourcePin == null)
            {
                return;
            }

            Point dropLocation = NodeCanvas.MouseLocation;

            if (sourcePin.IsOutput)
            {
                string prefix = sourcePin.Kind switch
                {
                    FlowPinKind.TrueOut => "On True → Add: ",
                    FlowPinKind.FalseOut => "On False → Add: ",
                    _ => "Start → Add: "
                };

                ContextMenu menu = BuildAddConditionContextMenu(
                    kind => _currentViewModel.AddConditionNode(kind, attachFromPin: sourcePin, preferredLocation: dropLocation, spliceExistingTarget: false),
                    headerPrefix: prefix);

                if (sourcePin.Kind != FlowPinKind.StartOut)
                {
                    menu.Items.Add(new Separator());
                    AddMenuItem(menu, "Connect to Result: TRUE", () =>
                    {
                        if (_currentViewModel.ResultTrueNode?.InputPin != null)
                        {
                            _currentViewModel.Connect(sourcePin, _currentViewModel.ResultTrueNode.InputPin);
                        }
                    });
                    AddMenuItem(menu, "Connect to Result: FALSE", () =>
                    {
                        if (_currentViewModel.ResultFalseNode?.InputPin != null)
                        {
                            _currentViewModel.Connect(sourcePin, _currentViewModel.ResultFalseNode.InputPin);
                        }
                    });
                }

                menu.PlacementTarget = NodeCanvas;
                menu.Placement = PlacementMode.MousePoint;
                menu.IsOpen = true;
            }
        }

        private static ContextMenu BuildAddConditionContextMenu(Action<ConditionNodeKind> onAdd, string headerPrefix = "")
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, $"{headerPrefix}Bool Condition", () => onAdd(ConditionNodeKind.BoolCondition));
            AddMenuItem(menu, $"{headerPrefix}Int Condition", () => onAdd(ConditionNodeKind.IntCondition));
            AddMenuItem(menu, $"{headerPrefix}Float Condition", () => onAdd(ConditionNodeKind.FloatCondition));
            menu.Items.Add(new Separator());
            AddMenuItem(menu, $"{headerPrefix}Expression Compare", () => onAdd(ConditionNodeKind.Expression));
            AddMenuItem(menu, $"{headerPrefix}Function Check", () => onAdd(ConditionNodeKind.Function));
            AddMenuItem(menu, $"{headerPrefix}Bool Literal", () => onAdd(ConditionNodeKind.BoolLiteral));
            AddMenuItem(menu, $"{headerPrefix}Raw Expression", () => onAdd(ConditionNodeKind.RawExpression));
            return menu;
        }

        private static void PopulateAddSubmenu(MenuItem parent, Action<ConditionNodeKind> onAdd)
        {
            AddMenuItem(parent, "Bool Condition", () => onAdd(ConditionNodeKind.BoolCondition));
            AddMenuItem(parent, "Int Condition", () => onAdd(ConditionNodeKind.IntCondition));
            AddMenuItem(parent, "Float Condition", () => onAdd(ConditionNodeKind.FloatCondition));
            parent.Items.Add(new Separator());
            AddMenuItem(parent, "Expression Compare", () => onAdd(ConditionNodeKind.Expression));
            AddMenuItem(parent, "Function Check", () => onAdd(ConditionNodeKind.Function));
            AddMenuItem(parent, "Bool Literal", () => onAdd(ConditionNodeKind.BoolLiteral));
            AddMenuItem(parent, "Raw Expression", () => onAdd(ConditionNodeKind.RawExpression));
        }

        private static void AddMenuItem(ItemsControl parent, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
        }

        #endregion

        #region Canvas Mouse, Zoom, Layout, Keyboard

        private void NodeCanvas_ViewportUpdated(object sender, RoutedEventArgs e)
        {
            GroupBackdrop?.InvalidateVisual();
        }

        private void NodeCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            GroupBackdrop?.InvalidateVisual();
        }

        private void NodeCanvas_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _leftClickEmptyCanvasStart = null;
            if (_editingPlotLabel != null && e.OriginalSource is DependencyObject clickSource)
            {
                TextBox activeEditor = FindAncestor<TextBox>(clickSource);
                Button activeAction = FindAncestor<Button>(clickSource);
                bool clickedInsideSemanticEditor =
                    (activeEditor != null && Equals(activeEditor.Tag, "SemanticLabelEditor")) ||
                    (activeAction != null && Equals(activeAction.Tag, "SemanticLabelEditorAction"));

                if (!clickedInsideSemanticEditor)
                {
                    CommitEditPlotLabel(_editingPlotLabel);
                    Keyboard.ClearFocus();
                }
            }

            if (Keyboard.Modifiers != ModifierKeys.None)
            {
                return;
            }

            if (e.OriginalSource is DependencyObject source)
            {
                ItemContainer container = FindAncestor<ItemContainer>(source);
                if (container != null)
                {
                    // If clicking an inline input (TextBox / ComboBox) inside a node card, ConditionNodeInlineEditing
                    // stops MouseDown from bubbling to ItemContainer so the user can edit without dragging.
                    // Ensure the node still selects so its clause highlights in the Generated Expression bar.
                    if (_currentViewModel != null &&
                        container.DataContext is ConditionVisualNode visual &&
                        (FindAncestor<TextBoxBase>(source) != null || FindAncestor<ComboBox>(source) != null) &&
                        !(_currentViewModel.SelectedNodes.Count == 1 && _currentViewModel.SelectedNodes[0] == visual))
                    {
                        _currentViewModel.SelectedNodes.Clear();
                        _currentViewModel.SelectedNodes.Add(visual);
                    }
                    return;
                }

                if (FindAncestor<BaseConnection>(source) == null &&
                    FindAncestor<Connector>(source) == null)
                {
                    _leftClickEmptyCanvasStart = e.GetPosition(NodeCanvas);
                }
            }
        }

        private void NodeCanvas_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            // Clear any live drag preview offsets after a drag finishes
            if (_currentViewModel != null)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (NodeCanvas != null && !NodeCanvas.IsDragging)
                    {
                        _currentViewModel?.ClearDragPreviewLocations();
                    }
                });
            }

            if (_leftClickEmptyCanvasStart is not Point start)
            {
                return;
            }

            Point end = e.GetPosition(NodeCanvas);
            _leftClickEmptyCanvasStart = null;

            // Plain single click on empty canvas (not a pan drag):
            // If clicked on a nested group frame's header pill, select the whole group (and highlight its full expression!).
            // Otherwise clear selection.
            if (Math.Abs(end.X - start.X) <= 4 && Math.Abs(end.Y - start.Y) <= 4 && _currentViewModel != null)
            {
                Point worldPt = NodeCanvas.MouseLocation;
                // Check innermost frame headers first
                ConditionGroupFrame hitFrame = _currentViewModel.GroupFrames
                    .OrderByDescending(f => f.NestingDepth)
                    .FirstOrDefault(f => !f.HeaderRect.IsEmpty && f.HeaderRect.Contains(worldPt));

                if (hitFrame != null)
                {
                    _currentViewModel.SelectGroupFrame(hitFrame);
                }
                else
                {
                    _currentViewModel.SelectedNodes.Clear();
                }
            }
        }

        private void NodeCanvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            _rightClickStart = e.GetPosition(NodeCanvas);
        }

        private void NodeCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_currentViewModel == null || !_currentViewModel.IsFullyParsed || _rightClickStart is not Point start)
            {
                _rightClickStart = null;
                return;
            }

            Point end = e.GetPosition(NodeCanvas);
            _rightClickStart = null;

            if (Math.Abs(end.X - start.X) > 4 || Math.Abs(end.Y - start.Y) > 4)
            {
                return;
            }

            if (e.OriginalSource is DependencyObject source &&
                (FindAncestor<ItemContainer>(source) != null ||
                 FindAncestor<BaseConnection>(source) != null ||
                 FindAncestor<Connector>(source) != null))
            {
                return;
            }

            Point graphPos = NodeCanvas.MouseLocation;
            var menu = new ContextMenu();

            var addAndSubmenu = new MenuItem { Header = "Add Condition (Chain on True / AND)" };
            PopulateAddSubmenu(addAndSubmenu, kind => _currentViewModel.AppendAndStep(kind));
            menu.Items.Add(addAndSubmenu);

            var addOrSubmenu = new MenuItem { Header = "Add Fallback (Branch on False / OR)" };
            PopulateAddSubmenu(addOrSubmenu, kind => _currentViewModel.AppendOrBranch(kind));
            menu.Items.Add(addOrSubmenu);

            var addDetachedSubmenu = new MenuItem { Header = "Add Unattached Node Here" };
            PopulateAddSubmenu(addDetachedSubmenu, kind => _currentViewModel.AddConditionNode(kind, attachFromPin: null, preferredLocation: graphPos));
            menu.Items.Add(addDetachedSubmenu);

            menu.Items.Add(new Separator());
            AddMenuItem(menu, "Auto Layout", () =>
            {
                _currentViewModel.AutoLayout(recordHistory: true);
                Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
            });
            AddMenuItem(menu, "Fit Graph to View", FitGraphToView);

            menu.PlacementTarget = NodeCanvas;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void ItemContainer_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not ItemContainer container)
            {
                return;
            }

            if (_previewLocationHandlers.ContainsKey(container))
            {
                return;
            }

            PreviewLocationChanged handler = newLocation =>
            {
                if (container.DataContext is ConditionVisualNode visual)
                {
                    visual.DragPreviewLocation = newLocation;
                    _currentViewModel?.UpdateGroupFrameBounds();
                }
            };
            _previewLocationHandlers[container] = handler;
            container.PreviewLocationChanged += handler;
        }

        private void ItemContainer_Unloaded(object sender, RoutedEventArgs e)
        {
            if (sender is ItemContainer container &&
                _previewLocationHandlers.Remove(container, out PreviewLocationChanged handler))
            {
                container.PreviewLocationChanged -= handler;
            }
        }

        private void ItemContainer_LocationChanged(object sender, RoutedEventArgs e)
        {
            if (sender is ItemContainer { DataContext: ConditionVisualNode visual })
            {
                visual.DragPreviewLocation = null;
                _currentViewModel?.UpdateGroupFrameBounds();
            }
        }

        private void ItemContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is ItemContainer { DataContext: ConditionVisualNode visual })
            {
                visual.MeasuredSize = e.NewSize;
                _currentViewModel?.UpdateGroupFrameBounds();
            }
        }

        private void ItemContainer_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is ItemContainer { DataContext: ConditionVisualNode visual })
            {
                if (!visual.IsCondition)
                {
                    // Start and Result terminals don't have delete/swap context menu actions
                    _contextMenuTargetNode = null;
                    e.Handled = true;
                    return;
                }

                _contextMenuTargetNode = visual;
                if (_currentViewModel != null && !_currentViewModel.SelectedNodes.Contains(visual))
                {
                    _currentViewModel.SelectedNodes.Clear();
                    _currentViewModel.SelectedNodes.Add(visual);
                }
            }
        }

        private void Connection_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            _contextMenuTargetConnection = sender is FrameworkElement { DataContext: ConditionConnection conn }
                ? conn
                : null;
        }

        private void AutoLayout_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null)
            {
                return;
            }

            _currentViewModel.AutoLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => NodeCanvas.ZoomIn();

        private void ZoomOut_Click(object sender, RoutedEventArgs e) => NodeCanvas.ZoomOut();

        private void ZoomReset_Click(object sender, RoutedEventArgs e) => NodeCanvas.ViewportZoom = 1.0;

        private void FitToView_Click(object sender, RoutedEventArgs e) => FitGraphToView();

        private void CopyExpression_Click(object sender, RoutedEventArgs e)
        {
            string expr = _currentViewModel?.GeneratedExpression;
            if (!string.IsNullOrEmpty(expr))
            {
                try
                {
                    Clipboard.SetText(expr);
                }
                catch
                {
                    // Ignore transient clipboard lock
                }
            }
        }

        private void ConditionNodeView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_currentViewModel == null || !_currentViewModel.IsFullyParsed)
            {
                return;
            }

            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (Keyboard.FocusedElement is not TextBoxBase)
                {
                    if (_currentViewModel.Undo())
                    {
                        e.Handled = true;
                    }
                }
                return;
            }

            if ((e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) ||
                (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                if (Keyboard.FocusedElement is not TextBoxBase)
                {
                    if (_currentViewModel.Redo())
                    {
                        e.Handled = true;
                    }
                }
                return;
            }

            if (Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem)
            {
                return;
            }

            if (e.Key == Key.Escape)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (NodeCanvas != null && !NodeCanvas.IsDragging)
                    {
                        _currentViewModel?.ClearDragPreviewLocations();
                    }
                });
                return;
            }

            if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                _currentViewModel.DeleteSelectedNodes();
                e.Handled = true;
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None)
            {
                FitGraphToView();
                e.Handled = true;
            }
            else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _currentViewModel.AutoLayout(recordHistory: true);
                Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
                e.Handled = true;
            }
        }

        #endregion

        #region Expression Compare Editing

        private void ComparisonSideKind_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_currentViewModel == null ||
                sender is not ComboBox { SelectedItem: ExpressionKind newKind, Tag: string sideTag } combo)
            {
                return;
            }

            ConditionComparisonViewModel cmp = ResolveComparisonModel(combo);
            if (cmp == null)
            {
                return;
            }

            bool isRightSide = string.Equals(sideTag, "Right", StringComparison.Ordinal);
            ExpressionKind currentKind = isRightSide ? cmp.RightKind : cmp.LeftKind;
            if (currentKind == newKind)
            {
                return;
            }

            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            _currentViewModel.SetComparisonSideKind(cmp, isRightSide, newKind);
        }

        private void AddComparisonSideElementMenu_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not Button { Tag: string sideTag } button)
            {
                return;
            }

            ConditionComparisonViewModel cmp = ResolveComparisonModel(button);
            if (cmp == null)
            {
                return;
            }

            bool isRightSide = string.Equals(sideTag, "Right", StringComparison.Ordinal);
            ContextMenu menu = BuildAddExpressionElementMenu(kind =>
            {
                if (_editingPlotLabel != null)
                {
                    CommitEditPlotLabel(_editingPlotLabel);
                }
                _currentViewModel.AddElementToComparisonSide(cmp, isRightSide, kind);
            });
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void ResetComparisonSide_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not Button { Tag: string sideTag } button)
            {
                return;
            }

            ConditionComparisonViewModel cmp = ResolveComparisonModel(button);
            if (cmp == null)
            {
                return;
            }

            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            bool isRightSide = string.Equals(sideTag, "Right", StringComparison.Ordinal);
            _currentViewModel.ResetComparisonSide(cmp, isRightSide);
            e.Handled = true;
        }

        private void SwapComparisonSides_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not FrameworkElement element)
            {
                return;
            }

            ConditionComparisonViewModel cmp = ResolveComparisonModel(element);
            if (cmp == null)
            {
                return;
            }

            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            _currentViewModel.SwapComparisonSides(cmp);
            e.Handled = true;
        }

        private void AddArithmeticOperandMenu_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not Button { DataContext: ArithmeticExpressionViewModel arith } button)
            {
                return;
            }

            ContextMenu menu = BuildAddExpressionElementMenu(kind =>
            {
                if (_editingPlotLabel != null)
                {
                    CommitEditPlotLabel(_editingPlotLabel);
                }
                _currentViewModel.AddArithmeticOperand(arith, kind);
            });
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void ArithmeticOperandKind_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_currentViewModel == null ||
                sender is not ComboBox { SelectedItem: ExpressionKind newKind, DataContext: ExpressionNodeViewModel operand } combo)
            {
                return;
            }

            if (operand.Kind == newKind)
            {
                return;
            }

            ArithmeticExpressionViewModel arith = FindOwningArithmeticExpression(combo);
            if (arith == null)
            {
                return;
            }

            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            _currentViewModel.SetArithmeticOperandKind(arith, operand, newKind);
        }

        private void RemoveArithmeticOperand_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null ||
                sender is not FrameworkElement { DataContext: ExpressionNodeViewModel operand } element)
            {
                return;
            }

            ConditionComparisonViewModel cmp = ResolveComparisonModel(element);
            ArithmeticExpressionViewModel arith = FindOwningArithmeticExpression(element);
            if (cmp == null || arith == null)
            {
                return;
            }

            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            _currentViewModel.RemoveArithmeticOperand(cmp, arith, operand);
            e.Handled = true;
        }

        private static ContextMenu BuildAddExpressionElementMenu(Action<ExpressionKind> onAdd)
        {
            var menu = new ContextMenu();
            AddMenuItem(menu, "Plot Variable (Bool / Int / Float)", () => onAdd(ExpressionKind.Plot));
            AddMenuItem(menu, "Literal Value (i0 / f0)", () => onAdd(ExpressionKind.Literal));
            AddMenuItem(menu, "Function Call", () => onAdd(ExpressionKind.Function));
            menu.Items.Add(new Separator());
            AddMenuItem(menu, "Nested Math Group (+ / − / × / ÷)", () => onAdd(ExpressionKind.Arithmetic));
            return menu;
        }

        private static ConditionComparisonViewModel ResolveComparisonModel(DependencyObject element)
        {
            if (element is FrameworkElement fe)
            {
                if (fe.DataContext is ConditionComparisonViewModel directCmp)
                {
                    return directCmp;
                }

                if (fe.DataContext is ConditionVisualNode { ComparisonModel: { } visualCmp })
                {
                    return visualCmp;
                }
            }

            ItemContainer container = FindAncestor<ItemContainer>(element);
            return (container?.DataContext as ConditionVisualNode)?.ComparisonModel;
        }

        private static ArithmeticExpressionViewModel FindOwningArithmeticExpression(DependencyObject element)
        {
            DependencyObject current = element is Visual or Visual3D
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);

            while (current != null)
            {
                if (current is ItemsControl ic && ic is not Selector && ic.DataContext is ArithmeticExpressionViewModel arith)
                {
                    return arith;
                }

                current = current is Visual or Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return null;
        }

        #endregion

        #region Semantic Plot Labeling

        private static IPlotElementReference ResolvePlotElementReference(object dataContext)
        {
            return dataContext switch
            {
                IPlotElementReference plotRef => plotRef,
                ConditionVisualNode { LeafModel: { } leaf } => leaf,
                _ => null
            };
        }

        private void PlotTitle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount != 2 || (e.OriginalSource is DependencyObject source && FindAncestor<Button>(source) != null))
            {
                return;
            }

            IPlotElementReference plotRef = ResolvePlotElementReference((sender as FrameworkElement)?.DataContext);
            if (plotRef != null)
            {
                BeginEditPlotLabel(plotRef);
                e.Handled = true;
            }
        }

        private void BeginEditPlotLabel_Click(object sender, RoutedEventArgs e)
        {
            IPlotElementReference plotRef = ResolvePlotElementReference((sender as FrameworkElement)?.DataContext);
            if (plotRef != null)
            {
                BeginEditPlotLabel(plotRef);
                e.Handled = true;
            }
        }

        private void ClearPlotLabel_Click(object sender, RoutedEventArgs e)
        {
            IPlotElementReference plotRef = ResolvePlotElementReference((sender as FrameworkElement)?.DataContext);
            if (plotRef is { HasUserPlotLabel: true })
            {
                if (ReferenceEquals(_editingPlotLabel, plotRef))
                {
                    CancelEditPlotLabel(plotRef);
                }

                _currentViewModel?.SetPlotSemanticLabel(plotRef, string.Empty);
                e.Handled = true;
            }
        }

        private void CommitEditPlotLabel_Click(object sender, RoutedEventArgs e)
        {
            IPlotElementReference plotRef = ResolvePlotElementReference((sender as FrameworkElement)?.DataContext) ?? _editingPlotLabel;
            if (plotRef != null)
            {
                CommitEditPlotLabel(plotRef);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void CancelEditPlotLabel_Click(object sender, RoutedEventArgs e)
        {
            IPlotElementReference plotRef = ResolvePlotElementReference((sender as FrameworkElement)?.DataContext) ?? _editingPlotLabel;
            if (plotRef != null)
            {
                CancelEditPlotLabel(plotRef);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void SemanticLabelEditor_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is TextBox tb && e.NewValue is true)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (tb.IsVisible)
                    {
                        tb.Focus();
                        tb.SelectAll();
                    }
                });
            }
        }

        private void SemanticLabelEditor_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox tb)
            {
                return;
            }

            IPlotElementReference plotRef = ResolvePlotElementReference(tb.DataContext);
            if (plotRef == null)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                plotRef.SemanticLabelDraft = tb.Text;
                CommitEditPlotLabel(plotRef);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelEditPlotLabel(plotRef);
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void SemanticLabelEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is not TextBox tb)
            {
                return;
            }

            IPlotElementReference plotRef = ResolvePlotElementReference(tb.DataContext);
            if (plotRef is { IsEditingSemanticLabel: true })
            {
                plotRef.SemanticLabelDraft = tb.Text;
                CommitEditPlotLabel(plotRef);
            }
        }

        private void NodeContextMenu_SetSemanticLabel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem item)
            {
                return;
            }

            ConditionVisualNode visual = ResolveContextMenuNode(item);
            if (visual?.LeafModel is not { } leaf)
            {
                return;
            }

            if (_editingPlotLabel != null)
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            string kind = leaf.PlotType.ToString().ToLowerInvariant();
            string fallbackLine = !string.IsNullOrWhiteSpace(leaf.FallbackPlotPath)
                ? $"\nFallback (BioWare / Plot Database): {leaf.FallbackPlotPath}"
                : string.Empty;
            string prompt = $"Enter semantic label for {kind} {leaf.PlotIndex} (leave blank to clear):{fallbackLine}";
            Window owner = Window.GetWindow(this);
            if (PromptDialog.Prompt(owner, prompt, $"Set {leaf.PlotType} Semantic Label", leaf.UserPlotLabel ?? string.Empty, selectText: true) is string label)
            {
                _currentViewModel.SetPlotSemanticLabel(leaf, label);
            }

            e.Handled = true;
        }

        private void NodeContextMenu_ClearSemanticLabel_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem item)
            {
                return;
            }

            ConditionVisualNode visual = ResolveContextMenuNode(item);
            if (visual?.LeafModel is { HasUserPlotLabel: true } leaf)
            {
                if (ReferenceEquals(_editingPlotLabel, leaf))
                {
                    CancelEditPlotLabel(leaf);
                }

                _currentViewModel.SetPlotSemanticLabel(leaf, string.Empty);
                e.Handled = true;
            }
        }

        private void BeginEditPlotLabel(IPlotElementReference plotRef)
        {
            if (_editingPlotLabel != null && !ReferenceEquals(_editingPlotLabel, plotRef))
            {
                CommitEditPlotLabel(_editingPlotLabel);
            }

            plotRef.SemanticLabelDraft = plotRef.UserPlotLabel ?? string.Empty;
            _editingPlotLabel = plotRef;
            plotRef.IsEditingSemanticLabel = true;
        }

        private void CommitEditPlotLabel(IPlotElementReference plotRef)
        {
            if (plotRef == null || !plotRef.IsEditingSemanticLabel)
            {
                return;
            }

            string newLabel = plotRef.SemanticLabelDraft?.Trim() ?? string.Empty;
            string existingLabel = plotRef.UserPlotLabel ?? string.Empty;
            plotRef.IsEditingSemanticLabel = false;
            if (ReferenceEquals(_editingPlotLabel, plotRef))
            {
                _editingPlotLabel = null;
            }

            if (!string.Equals(newLabel, existingLabel, StringComparison.Ordinal))
            {
                _currentViewModel?.SetPlotSemanticLabel(plotRef, newLabel);
            }
        }

        private void CancelEditPlotLabel(IPlotElementReference plotRef)
        {
            if (plotRef == null)
            {
                return;
            }

            plotRef.IsEditingSemanticLabel = false;
            plotRef.SemanticLabelDraft = plotRef.UserPlotLabel ?? string.Empty;
            if (ReferenceEquals(_editingPlotLabel, plotRef))
            {
                _editingPlotLabel = null;
            }
        }

        #endregion

        #region Plot Picker Integration

        private void PickPlotForNode_Click(object sender, RoutedEventArgs e)
        {
            object context = (sender as FrameworkElement)?.DataContext;
            Window owner = Window.GetWindow(this);
            MEGame game = owner is ConditionalsEditorWindow cndWin
                ? cndWin.CurrentGame
                : AssetDBPlotUpdater.ResolveTargetDatabaseGame(MEGame.LE3);

            ConditionLeafViewModel leaf = context as ConditionLeafViewModel
                ?? (context as ConditionVisualNode)?.LeafModel;

            if (leaf != null)
            {
                PlotRecordType initialType = ToPlotRecordType(leaf.PlotType);
                int? currentId = leaf.PlotIndex >= 0 ? leaf.PlotIndex : null;
                if (!PlotPickerDialog.TryPickPlot(owner, game, initialType, out int pickedId, out PlotRecordType pickedType, currentId))
                {
                    return;
                }

                _currentViewModel?.RunAtomicEdit($"Pick plot {pickedType}[{pickedId}]", () =>
                {
                    if (TryToPlotVarType(pickedType, out PlotVarType newVarType) && leaf.PlotType != newVarType)
                    {
                        leaf.PlotType = newVarType;
                    }
                    leaf.PlotIndex = pickedId;
                });
            }
            else if (context is PlotRefExpressionViewModel plotRef)
            {
                PlotRecordType initialType = ToPlotRecordType(plotRef.PlotType);
                int? currentId = plotRef.PlotIndex >= 0 ? plotRef.PlotIndex : null;
                if (!PlotPickerDialog.TryPickPlot(owner, game, initialType, out int pickedId, out PlotRecordType pickedType, currentId))
                {
                    return;
                }

                _currentViewModel?.RunAtomicEdit($"Pick plot {pickedType}[{pickedId}]", () =>
                {
                    if (TryToPlotVarType(pickedType, out PlotVarType newVarType) && plotRef.PlotType != newVarType)
                    {
                        plotRef.PlotType = newVarType;
                    }
                    plotRef.PlotIndex = pickedId;
                });
            }
        }

        private static PlotRecordType ToPlotRecordType(PlotVarType varType) => varType switch
        {
            PlotVarType.Int => PlotRecordType.Int,
            PlotVarType.Float => PlotRecordType.Float,
            _ => PlotRecordType.Bool
        };

        private static bool TryToPlotVarType(PlotRecordType recordType, out PlotVarType varType)
        {
            switch (recordType)
            {
                case PlotRecordType.Bool:
                    varType = PlotVarType.Bool;
                    return true;
                case PlotRecordType.Int:
                    varType = PlotVarType.Int;
                    return true;
                case PlotRecordType.Float:
                    varType = PlotVarType.Float;
                    return true;
                default:
                    varType = PlotVarType.Bool;
                    return false;
            }
        }

        private static Brush FreezeBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T found)
                {
                    return found;
                }

                current = current is Visual or Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        #endregion
    }
}
