using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace LegendaryExplorer.Tools.ConditionalsEditor.GraphView
{
    /// <summary>
    /// Provides attached behaviors for drag-and-drop of condition nodes within the graph view.
    /// </summary>
    public static class ConditionDragDropBehavior
    {
        private static readonly string DragFormat = "ConditionNode";
        private static Point _dragStartPoint;
        private static bool _isDragging;
        private static bool _canStartDrag;
        private static FrameworkElement _dragSourceElement;

        /// <summary>
        /// Bubbling routed event raised on the drop target after a drag-and-drop move modifies the graph.
        /// </summary>
        public static readonly RoutedEvent NodeDroppedEvent = EventManager.RegisterRoutedEvent(
            "NodeDropped", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(ConditionDragDropBehavior));

        public static void AddNodeDroppedHandler(DependencyObject d, RoutedEventHandler handler)
        {
            if (d is UIElement element)
                element.AddHandler(NodeDroppedEvent, handler);
        }

        public static void RemoveNodeDroppedHandler(DependencyObject d, RoutedEventHandler handler)
        {
            if (d is UIElement element)
                element.RemoveHandler(NodeDroppedEvent, handler);
        }

        #region EnableDrag Attached Property

        public static readonly DependencyProperty EnableDragProperty =
            DependencyProperty.RegisterAttached("EnableDrag", typeof(bool), typeof(ConditionDragDropBehavior),
                new PropertyMetadata(false, OnEnableDragChanged));

        public static bool GetEnableDrag(DependencyObject obj) => (bool)obj.GetValue(EnableDragProperty);
        public static void SetEnableDrag(DependencyObject obj, bool value) => obj.SetValue(EnableDragProperty, value);

        private static void OnEnableDragChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement element)
            {
                if ((bool)e.NewValue)
                {
                    element.PreviewMouseLeftButtonDown += Element_PreviewMouseLeftButtonDown;
                    element.PreviewMouseMove += Element_PreviewMouseMove;
                    element.PreviewMouseLeftButtonUp += Element_PreviewMouseLeftButtonUp;
                }
                else
                {
                    element.PreviewMouseLeftButtonDown -= Element_PreviewMouseLeftButtonDown;
                    element.PreviewMouseMove -= Element_PreviewMouseMove;
                    element.PreviewMouseLeftButtonUp -= Element_PreviewMouseLeftButtonUp;
                }
            }
        }

        private static void Element_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _canStartDrag = false;
            _dragSourceElement = null;

            // Don't start drag if clicking on a ComboBox, TextBox, CheckBox, or Button
            if (e.OriginalSource is DependencyObject source)
            {
                if (FindAncestor<ComboBox>(source) != null ||
                    FindAncestor<TextBox>(source) != null ||
                    FindAncestor<CheckBox>(source) != null ||
                    FindAncestor<Button>(source) != null ||
                    FindAncestor<ToggleButton>(source) != null)
                {
                    return;
                }
            }

            // PreviewMouseLeftButtonDown tunnels from outermost to innermost element,
            // so assigning here naturally captures the innermost draggable node clicked.
            if (sender is FrameworkElement element)
            {
                _dragSourceElement = element;
                _dragStartPoint = e.GetPosition(null);
                _isDragging = false;
                _canStartDrag = true;
            }
        }

        private static void Element_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_canStartDrag || e.LeftButton != MouseButtonState.Pressed || _isDragging)
                return;

            // Only start drag from the innermost draggable element captured on mouse-down
            if (!ReferenceEquals(sender, _dragSourceElement))
                return;

            Point position = e.GetPosition(null);
            Vector diff = _dragStartPoint - position;

            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                if (sender is FrameworkElement element && element.DataContext is ConditionNodeViewModel node)
                {
                    _isDragging = true;
                    var data = new DataObject(DragFormat, node);
                    DragDrop.DoDragDrop(element, data, DragDropEffects.Move);
                    _isDragging = false;
                    _canStartDrag = false;
                    _dragSourceElement = null;
                }
            }
        }

        private static void Element_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _isDragging = false;
            _canStartDrag = false;
            _dragSourceElement = null;
        }

        #endregion

        #region EnableDrop Attached Property

        public static readonly DependencyProperty EnableDropProperty =
            DependencyProperty.RegisterAttached("EnableDrop", typeof(bool), typeof(ConditionDragDropBehavior),
                new PropertyMetadata(false, OnEnableDropChanged));

        public static bool GetEnableDrop(DependencyObject obj) => (bool)obj.GetValue(EnableDropProperty);
        public static void SetEnableDrop(DependencyObject obj, bool value) => obj.SetValue(EnableDropProperty, value);

        private static void OnEnableDropChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is FrameworkElement element)
            {
                element.AllowDrop = (bool)e.NewValue;
                if ((bool)e.NewValue)
                {
                    element.DragOver += Element_DragOver;
                    element.Drop += Element_Drop;
                }
                else
                {
                    element.DragOver -= Element_DragOver;
                    element.Drop -= Element_Drop;
                }
            }
        }

        internal static ConditionGroupViewModel ResolveTargetGroup(object dataContext) =>
            dataContext as ConditionGroupViewModel ?? (dataContext as ConditionGraphRootViewModel)?.RootGroup;

        internal static bool CanDropNode(ConditionNodeViewModel dragged, ConditionGroupViewModel targetGroup)
        {
            if (dragged == null || targetGroup == null)
                return false;

            // Prevent dropping a group onto itself or any of its own descendants
            if (dragged is ConditionGroupViewModel dragGroup && dragGroup.IsOrContains(targetGroup))
                return false;

            return true;
        }

        internal static bool MoveNode(ConditionNodeViewModel dragged, ConditionGroupViewModel targetGroup, int insertIndex)
        {
            if (!CanDropNode(dragged, targetGroup))
                return false;

            var oldParent = dragged.Parent;
            int oldIndex = oldParent?.Children.IndexOf(dragged) ?? -1;

            if (oldParent == targetGroup && oldIndex >= 0)
            {
                int adjustedIndex = oldIndex < insertIndex ? insertIndex - 1 : insertIndex;
                adjustedIndex = Math.Clamp(adjustedIndex, 0, targetGroup.Children.Count - 1);
                if (adjustedIndex == oldIndex)
                    return false;

                targetGroup.Children.Move(oldIndex, adjustedIndex);
                return true;
            }

            oldParent?.Children.Remove(dragged);
            dragged.Parent = targetGroup;
            int clampedIndex = Math.Clamp(insertIndex, 0, targetGroup.Children.Count);
            targetGroup.Children.Insert(clampedIndex, dragged);
            return true;
        }

        private static void Element_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.None;

            if (!e.Data.GetDataPresent(DragFormat))
                return;

            var dragged = e.Data.GetData(DragFormat) as ConditionNodeViewModel;
            if (dragged == null) return;

            if (sender is FrameworkElement element)
            {
                var targetGroup = ResolveTargetGroup(element.DataContext);
                if (!CanDropNode(dragged, targetGroup))
                {
                    e.Handled = true;
                    return;
                }

                e.Effects = DragDropEffects.Move;
            }

            e.Handled = true;
        }

        private static void Element_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DragFormat))
                return;

            var dragged = e.Data.GetData(DragFormat) as ConditionNodeViewModel;
            if (dragged == null) return;

            if (sender is FrameworkElement element)
            {
                var targetGroup = ResolveTargetGroup(element.DataContext);
                if (!CanDropNode(dragged, targetGroup))
                {
                    e.Handled = true;
                    return;
                }

                // Determine insert position BEFORE mutating Children so indices match visual layout
                int insertIndex = GetInsertIndex(element, e, targetGroup);
                if (MoveNode(dragged, targetGroup, insertIndex))
                {
                    element.RaiseEvent(new RoutedEventArgs(NodeDroppedEvent, element));
                }
            }

            e.Handled = true;
        }

        private static int GetInsertIndex(FrameworkElement dropTarget, DragEventArgs e, ConditionGroupViewModel group)
        {
            // Try to find which child element we're hovering over
            Point pos = e.GetPosition(dropTarget);

            if (dropTarget is ItemsControl itemsControl)
            {
                for (int i = 0; i < group.Children.Count; i++)
                {
                    var container = itemsControl.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                    if (container != null)
                    {
                        Point relPos = e.GetPosition(container);
                        if (relPos.Y < container.ActualHeight / 2)
                            return i;
                    }
                }
            }

            return group.Children.Count;
        }

        #endregion

        /// <summary>
        /// Walks up the visual tree to find an ancestor of the specified type.
        /// </summary>
        private static T FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T found)
                    return found;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
