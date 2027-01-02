using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LegendaryExplorer.SharedUI.PeregrineTreeView
{
    public static class TreeViewItemHelper
    {
        public static bool GetBringSelectedItemIntoView(TreeViewItem treeViewItem)
        {
            return (bool)treeViewItem.GetValue(BringSelectedItemIntoViewProperty);
        }

        public static void SetBringSelectedItemIntoView(TreeViewItem treeViewItem, bool value)
        {
            treeViewItem.SetValue(BringSelectedItemIntoViewProperty, value);
        }

        public static readonly DependencyProperty BringSelectedItemIntoViewProperty =
            DependencyProperty.RegisterAttached(
                "BringSelectedItemIntoView",
                typeof(bool),
                typeof(TreeViewItemHelper),
                new UIPropertyMetadata(false, BringSelectedItemIntoViewChanged));

        private static void BringSelectedItemIntoViewChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
        {
            if (args.NewValue is not bool enabled || obj is not TreeViewItem item)
                return;

            item.Selected -= OnTreeViewItemSelected;
            if (enabled)
            {
                item.Selected += OnTreeViewItemSelected;
                if (item.IsSelected)
                {
                    QueueBringSelectedItemIntoView(item);
                }
            }
        }

        private static void OnTreeViewItemSelected(object sender, RoutedEventArgs e)
        {
            if (sender is not TreeViewItem item || !ReferenceEquals(e.OriginalSource, item))
                return;

            // prevent this event bubbling up to any parent nodes
            e.Handled = true;

            QueueBringSelectedItemIntoView(item);
        }

        private static void QueueBringSelectedItemIntoView(TreeViewItem item)
        {
            // use DispatcherPriority.ApplicationIdle so this occurs after all operations related to tree item expansion
            DispatcherHelper.AddToQueue(() =>
            {
                if (!item.IsLoaded || !item.IsSelected) return;
                Rect newTargetRect = new Rect(-1000, 0, item.ActualWidth + 1000, item.ActualHeight);
                item.BringIntoView(newTargetRect);
            }, DispatcherPriority.ApplicationIdle);
            _ = DispatcherHelper.ProcessQueueAsync();
        }

        public static bool GetBringExpandedChildrenIntoView(TreeViewItem treeViewItem)
        {
            return (bool)treeViewItem.GetValue(BringExpandedChildrenIntoViewProperty);
        }

        public static void SetBringExpandedChildrenIntoView(TreeViewItem treeViewItem, bool value)
        {
            treeViewItem.SetValue(BringExpandedChildrenIntoViewProperty, value);
        }

        public static readonly DependencyProperty BringExpandedChildrenIntoViewProperty =
            DependencyProperty.RegisterAttached(
                "BringExpandedChildrenIntoView",
                typeof(bool),
                typeof(TreeViewItemHelper),
                new UIPropertyMetadata(false, BringExpandedChildrenIntoViewChanged));

        private static void BringExpandedChildrenIntoViewChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
        {
            if (args.NewValue is not bool enabled || obj is not TreeViewItem item)
                return;

            item.Expanded -= OnTreeViewItemExpanded;
            if (enabled)
            {
                item.Expanded += OnTreeViewItemExpanded;
            }
        }

        private static void OnTreeViewItemExpanded(object sender, RoutedEventArgs e)
        {
            if (sender is not TreeViewItem item || !ReferenceEquals(e.OriginalSource, item))
                return;

            // prevent this event bubbling up to any parent nodes
            e.Handled = true;

            // Ignore expansion fired during initial container realization/binding of pre-expanded items.
            if (!item.IsLoaded || item.ActualHeight <= 0)
                return;

            // use DispatcherPriority.ContextIdle for all actions related to tree item expansion
            // this ensures that all UI elements for any newly visible children are created before any selection operation
            Action action = () => {
                if (!item.IsLoaded || !item.IsExpanded) return;
                Rect newTargetRect = new Rect(-1000, 0, item.ActualWidth + 1000, item.ActualHeight);
                item.BringIntoView(newTargetRect);
            };

            DispatcherHelper.AddToQueue(action, DispatcherPriority.ContextIdle);
            _ = DispatcherHelper.ProcessQueueAsync();
        }
    }
}
