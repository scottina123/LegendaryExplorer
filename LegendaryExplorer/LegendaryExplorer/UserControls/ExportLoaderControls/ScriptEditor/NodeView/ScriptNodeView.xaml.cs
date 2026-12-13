using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nodify;
using Nodify.Interactivity;

namespace LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.NodeView
{
    /// <summary>
    /// Interactive Blueprint / Sequence Editor-style node canvas for UnrealScript functions and states.
    /// </summary>
    public partial class ScriptNodeView : UserControl
    {
        private ScriptNodeGraphViewModel _currentViewModel;
        private Point? _leftClickEmptyCanvasStart;
        private Point? _rightClickStart;
        private bool _pendingInitialFit;

        public event EventHandler<string> ScriptSourceGenerated;

        public ScriptNodeView()
        {
            InitializeComponent();
            ConfigureCanvasGestures();
            DataContextChanged += ScriptNodeView_DataContextChanged;
            Loaded += ScriptNodeView_Loaded;
            IsVisibleChanged += ScriptNodeView_IsVisibleChanged;
        }

        private void ConfigureCanvasGestures()
        {
            NodifyEditor.EnableCuttingLinePreview = true;
            var gestures = new EditorGestures();

            // Sequence Editor controls:
            // - Left-drag (or Middle-drag) on empty canvas pans the camera
            // - Shift+Left-drag on empty canvas draws a multi-select marquee box
            // - Ctrl+Left-drag toggles selection in marquee box
            // - Alt+Left-drag cuts wires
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

        private void ScriptNodeView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_pendingInitialFit && IsVisible)
            {
                ScheduleAutoLayoutAndFit();
            }
        }

        private void ScriptNodeView_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible && _pendingInitialFit && _currentViewModel != null)
            {
                ScheduleAutoLayoutAndFit();
            }
        }

        private void ScriptNodeView_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_currentViewModel != null)
            {
                _currentViewModel.ScriptSourceGenerated -= ViewModel_ScriptSourceGenerated;
                _currentViewModel.EmptyCanvasConnectionRequested -= ViewModel_EmptyCanvasConnectionRequested;
            }

            _currentViewModel = e.NewValue as ScriptNodeGraphViewModel;

            if (_currentViewModel != null)
            {
                _currentViewModel.ScriptSourceGenerated += ViewModel_ScriptSourceGenerated;
                _currentViewModel.EmptyCanvasConnectionRequested += ViewModel_EmptyCanvasConnectionRequested;
                RequestAutoLayoutAndFit();
            }
        }

        public void RequestAutoLayoutAndFit()
        {
            _pendingInitialFit = true;
            if (IsLoaded && IsVisible)
            {
                ScheduleAutoLayoutAndFit();
            }
        }

        private void ViewModel_ScriptSourceGenerated(object sender, string updatedSource)
        {
            ScriptSourceGenerated?.Invoke(this, updatedSource);
        }

        private void ScheduleAutoLayoutAndFit()
        {
            _pendingInitialFit = false;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!IsVisible || _currentViewModel == null || !_currentViewModel.IsSupported)
                {
                    return;
                }

                _currentViewModel.AutoLayout();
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
            foreach (ScriptVisualNode node in _currentViewModel.Nodes)
            {
                double w = node.MeasuredSize.Width > 20 ? node.MeasuredSize.Width : 290;
                double h = node.MeasuredSize.Height > 20 ? node.MeasuredSize.Height : 120;
                bounds.Union(new Rect(node.Location, new Size(w, h)));
            }

            if (bounds.IsEmpty) return;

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
        }

        #region Toolbar & Add Menus

        private void AddNodeMenuButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not Button button) return;
            ContextMenu menu = BuildAllNodesMenu(kind => _currentViewModel.AppendNode(kind));
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void QuickAddCall_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.Call);
        private void QuickAddSet_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.SetVariable);
        private void QuickAddBranch_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.Branch);
        private void QuickAddReturn_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.Return);
        private void QuickAddProperty_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.PropertyAssign);
        private void QuickAddSubobject_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.Subobject);
        private void QuickAddComment_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.Comment);
        private void QuickAddVarDecl_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.VarDecl);
        private void QuickAddConstDecl_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.ConstDecl);
        private void QuickAddEnumDecl_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.EnumDecl);
        private void QuickAddStructDecl_Click(object sender, RoutedEventArgs e) => _currentViewModel?.AppendNode(ScriptNodeKind.StructDecl);

        private void QuickAddLoop_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not Button button) return;
            var menu = new ContextMenu();
            AddMenuItem(menu, "For Loop", () => _currentViewModel.AppendNode(ScriptNodeKind.ForLoop));
            AddMenuItem(menu, "While Loop", () => _currentViewModel.AppendNode(ScriptNodeKind.WhileLoop));
            AddMenuItem(menu, "ForEach Loop", () => _currentViewModel.AppendNode(ScriptNodeKind.ForEachLoop));
            AddMenuItem(menu, "Do-Until Loop", () => _currentViewModel.AppendNode(ScriptNodeKind.DoUntilLoop));
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void NodeContextMenu_OpenAddNext_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem item) return;
            ScriptVisualNode visual = (item.DataContext as FrameworkElement)?.DataContext as ScriptVisualNode
                ?? item.DataContext as ScriptVisualNode;
            if (visual == null) return;

            ContextMenu menu = BuildContextAwareNodesMenu(kind => _currentViewModel.AppendNode(kind, visual), sourcePin: null);
            menu.PlacementTarget = NodeCanvas;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private void WireContextMenu_OpenInsert_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null || sender is not MenuItem item) return;
            ScriptConnection conn = (item.DataContext as FrameworkElement)?.DataContext as ScriptConnection
                ?? item.DataContext as ScriptConnection;
            if (conn == null) return;

            ContextMenu menu = BuildContextAwareNodesMenu(kind => _currentViewModel.InsertNodeOnWire(conn, kind), sourcePin: conn.Source);
            menu.PlacementTarget = NodeCanvas;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private void ViewModel_EmptyCanvasConnectionRequested(object sender, ScriptPin sourcePin)
        {
            if (_currentViewModel == null || sourcePin == null || !sourcePin.IsOutput) return;

            Point dropPos = NodeCanvas.MouseLocation;
            ContextMenu menu = BuildContextAwareNodesMenu(
                kind => _currentViewModel.AddNode(kind, attachFromPin: sourcePin, preferredLocation: dropPos, spliceExistingTarget: false),
                sourcePin: sourcePin,
                headerPrefix: $"{sourcePin.Label} → ");
            menu.PlacementTarget = NodeCanvas;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private ContextMenu BuildContextAwareNodesMenu(Action<ScriptNodeKind> onAdd, ScriptPin sourcePin, string headerPrefix = "")
        {
            var menu = new ContextMenu();
            PopulateContextAwareNodesMenu(menu, onAdd, sourcePin, headerPrefix);
            return menu;
        }

        private void PopulateContextAwareNodesMenu(ItemsControl parent, Action<ScriptNodeKind> onAdd, ScriptPin sourcePin, string headerPrefix = "")
        {
            if (sourcePin?.Kind == ScriptPinKind.StructMembersOut)
            {
                AddMenuItem(parent, $"{headerPrefix}Member Variable (var)", () => onAdd(ScriptNodeKind.VarDecl));
                AddMenuItem(parent, $"{headerPrefix}Comment", () => onAdd(ScriptNodeKind.Comment));
                return;
            }

            if (sourcePin?.Kind is ScriptPinKind.StructDefaultsOut or ScriptPinKind.SubobjectPropsOut || _currentViewModel?.IsDefaultsTarget == true)
            {
                AddMenuItem(parent, $"{headerPrefix}Default Property", () => onAdd(ScriptNodeKind.PropertyAssign));
                AddMenuItem(parent, $"{headerPrefix}Subobject (Begin Object/Template)", () => onAdd(ScriptNodeKind.Subobject));
                AddMenuItem(parent, $"{headerPrefix}Comment", () => onAdd(ScriptNodeKind.Comment));
                return;
            }

            if (_currentViewModel?.IsClassDeclarationsTarget == true)
            {
                AddMenuItem(parent, $"{headerPrefix}Variable Declaration (var)", () => onAdd(ScriptNodeKind.VarDecl));
                AddMenuItem(parent, $"{headerPrefix}Const Declaration", () => onAdd(ScriptNodeKind.ConstDecl));
                AddMenuItem(parent, $"{headerPrefix}Enum Declaration", () => onAdd(ScriptNodeKind.EnumDecl));
                AddMenuItem(parent, $"{headerPrefix}Struct Declaration", () => onAdd(ScriptNodeKind.StructDecl));
                AddMenuItem(parent, $"{headerPrefix}Comment", () => onAdd(ScriptNodeKind.Comment));
                return;
            }

            if (_currentViewModel?.IsStandaloneStructTarget == true)
            {
                AddMenuItem(parent, $"{headerPrefix}Member Variable (var)", () => onAdd(ScriptNodeKind.VarDecl));
                AddMenuItem(parent, $"{headerPrefix}Struct Default Property", () => onAdd(ScriptNodeKind.PropertyAssign));
                AddMenuItem(parent, $"{headerPrefix}Comment", () => onAdd(ScriptNodeKind.Comment));
                return;
            }

            PopulateAllNodesMenu(parent, onAdd, headerPrefix);
        }

        private static ContextMenu BuildAllNodesMenu(Action<ScriptNodeKind> onAdd, string headerPrefix = "")
        {
            var menu = new ContextMenu();
            PopulateAllNodesMenu(menu, onAdd, headerPrefix);
            return menu;
        }

        private static void PopulateAllNodesMenu(ItemsControl parent, Action<ScriptNodeKind> onAdd, string headerPrefix = "")
        {
            AddMenuItem(parent, $"{headerPrefix}Call / Action", () => onAdd(ScriptNodeKind.Call));
            AddMenuItem(parent, $"{headerPrefix}Set Variable", () => onAdd(ScriptNodeKind.SetVariable));
            parent.Items.Add(new Separator());
            AddMenuItem(parent, $"{headerPrefix}Branch (If / Else)", () => onAdd(ScriptNodeKind.Branch));
            AddMenuItem(parent, $"{headerPrefix}Switch", () => onAdd(ScriptNodeKind.Switch));
            parent.Items.Add(new Separator());
            AddMenuItem(parent, $"{headerPrefix}For Loop", () => onAdd(ScriptNodeKind.ForLoop));
            AddMenuItem(parent, $"{headerPrefix}While Loop", () => onAdd(ScriptNodeKind.WhileLoop));
            AddMenuItem(parent, $"{headerPrefix}ForEach Loop", () => onAdd(ScriptNodeKind.ForEachLoop));
            AddMenuItem(parent, $"{headerPrefix}Do-Until Loop", () => onAdd(ScriptNodeKind.DoUntilLoop));
            parent.Items.Add(new Separator());
            AddMenuItem(parent, $"{headerPrefix}Return", () => onAdd(ScriptNodeKind.Return));
            AddMenuItem(parent, $"{headerPrefix}Break", () => onAdd(ScriptNodeKind.Break));
            AddMenuItem(parent, $"{headerPrefix}Continue", () => onAdd(ScriptNodeKind.Continue));
            AddMenuItem(parent, $"{headerPrefix}Stop (State)", () => onAdd(ScriptNodeKind.Stop));
            parent.Items.Add(new Separator());
            AddMenuItem(parent, $"{headerPrefix}State Label", () => onAdd(ScriptNodeKind.Label));
            AddMenuItem(parent, $"{headerPrefix}Goto Label", () => onAdd(ScriptNodeKind.Goto));
            AddMenuItem(parent, $"{headerPrefix}Assert", () => onAdd(ScriptNodeKind.Assert));
            AddMenuItem(parent, $"{headerPrefix}Comment", () => onAdd(ScriptNodeKind.Comment));
            AddMenuItem(parent, $"{headerPrefix}Raw Statement", () => onAdd(ScriptNodeKind.RawStatement));
        }

        private static void AddMenuItem(ItemsControl parent, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            parent.Items.Add(item);
        }

        #endregion

        #region Canvas Mouse, Zoom, Layout, Keyboard

        private void NodeCanvas_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _leftClickEmptyCanvasStart = null;
            if (Keyboard.Modifiers != ModifierKeys.None) return;

            if (e.OriginalSource is DependencyObject source &&
                FindAncestor<ItemContainer>(source) == null &&
                FindAncestor<BaseConnection>(source) == null &&
                FindAncestor<Connector>(source) == null)
            {
                _leftClickEmptyCanvasStart = e.GetPosition(NodeCanvas);
            }
        }

        private void NodeCanvas_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_leftClickEmptyCanvasStart is not Point start) return;
            Point end = e.GetPosition(NodeCanvas);
            _leftClickEmptyCanvasStart = null;

            if (Math.Abs(end.X - start.X) <= 4 && Math.Abs(end.Y - start.Y) <= 4)
            {
                _currentViewModel?.SelectedNodes.Clear();
            }
        }

        private void NodeCanvas_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            _rightClickStart = e.GetPosition(NodeCanvas);
        }

        private void NodeCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_currentViewModel == null || !_currentViewModel.IsSupported || _rightClickStart is not Point start)
            {
                _rightClickStart = null;
                return;
            }

            Point end = e.GetPosition(NodeCanvas);
            _rightClickStart = null;

            if (Math.Abs(end.X - start.X) > 4 || Math.Abs(end.Y - start.Y) > 4) return;

            if (e.OriginalSource is DependencyObject source &&
                (FindAncestor<ItemContainer>(source) != null ||
                 FindAncestor<BaseConnection>(source) != null ||
                 FindAncestor<Connector>(source) != null))
            {
                return;
            }

            Point graphPos = NodeCanvas.MouseLocation;
            var menu = new ContextMenu();

            var addFlowSub = new MenuItem { Header = "Add Node to Flow" };
            PopulateContextAwareNodesMenu(addFlowSub, kind => _currentViewModel.AppendNode(kind), sourcePin: null);
            menu.Items.Add(addFlowSub);

            var addDetachedSub = new MenuItem { Header = "Add Unattached Node Here" };
            PopulateContextAwareNodesMenu(addDetachedSub, kind => _currentViewModel.AddNode(kind, attachFromPin: null, preferredLocation: graphPos), sourcePin: null);
            menu.Items.Add(addDetachedSub);

            menu.Items.Add(new Separator());
            AddMenuItem(menu, "Auto Layout", () =>
            {
                _currentViewModel.AutoLayout();
                Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
            });
            AddMenuItem(menu, "Fit Graph to View", FitGraphToView);

            menu.PlacementTarget = NodeCanvas;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void ItemContainer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is ItemContainer { DataContext: ScriptVisualNode visual })
            {
                visual.MeasuredSize = e.NewSize;
            }
        }

        private void ItemContainer_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is ItemContainer { DataContext: ScriptVisualNode visual } && _currentViewModel != null)
            {
                if (!_currentViewModel.SelectedNodes.Contains(visual))
                {
                    _currentViewModel.SelectedNodes.Clear();
                    _currentViewModel.SelectedNodes.Add(visual);
                }
            }
        }

        private void AutoLayout_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewModel == null) return;
            _currentViewModel.AutoLayout();
            Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => NodeCanvas.ZoomIn();
        private void ZoomOut_Click(object sender, RoutedEventArgs e) => NodeCanvas.ZoomOut();
        private void ZoomReset_Click(object sender, RoutedEventArgs e) => NodeCanvas.ViewportZoom = 1.0;
        private void FitToView_Click(object sender, RoutedEventArgs e) => FitGraphToView();

        private void CopyCode_Click(object sender, RoutedEventArgs e)
        {
            string code = _currentViewModel?.GeneratedCodePreview;
            if (!string.IsNullOrEmpty(code))
            {
                try { Clipboard.SetText(code); } catch { }
            }
        }

        private void ScriptNodeView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_currentViewModel == null || !_currentViewModel.IsSupported) return;
            if (Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem) return;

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
                _currentViewModel.AutoLayout();
                Dispatcher.BeginInvoke(DispatcherPriority.Render, FitGraphToView);
                e.Handled = true;
            }
        }

        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T found) return found;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        #endregion
    }
}
