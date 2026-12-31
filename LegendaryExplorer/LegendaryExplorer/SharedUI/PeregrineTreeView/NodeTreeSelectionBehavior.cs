using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Xaml.Behaviors;

// From https://stackoverflow.com/questions/183636/selecting-a-node-in-virtualized-treeview-with-wpf?answertab=votes#tab-top

namespace LegendaryExplorer.SharedUI.PeregrineTreeView
{
    public class NodeTreeSelectionBehavior : Behavior<TreeView>
    {
        private static readonly TimeSpan DeferredSelectionDelay = TimeSpan.FromMilliseconds(100);

        private int _selectionVersion;
        private bool _isUnselectingPreviousItem;
        private bool _isUnloaded;

        public TreeViewEntry SelectedItem
        {
            get => (TreeViewEntry)GetValue(SelectedItemProperty);
            set => SetValue(SelectedItemProperty, value);
        }

        public static readonly DependencyProperty SelectedItemProperty =
            DependencyProperty.Register("SelectedItem", typeof(TreeViewEntry), typeof(NodeTreeSelectionBehavior),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedItemChanged));

        public bool DeferContainerRealization
        {
            get => (bool)GetValue(DeferContainerRealizationProperty);
            set => SetValue(DeferContainerRealizationProperty, value);
        }

        public static readonly DependencyProperty DeferContainerRealizationProperty =
            DependencyProperty.Register(nameof(DeferContainerRealization), typeof(bool), typeof(NodeTreeSelectionBehavior));

        private static void OnSelectedItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var behavior = (NodeTreeSelectionBehavior)d;
            int selectionVersion = ++behavior._selectionVersion;

            if (e.OldValue is TreeViewEntry oldNode)
            {
                behavior._isUnselectingPreviousItem = true;
                try
                {
                    oldNode.IsSelected = false;
                }
                finally
                {
                    behavior._isUnselectingPreviousItem = false;
                }
            }

            var newNode = e.NewValue as TreeViewEntry;
            if (newNode == null) return;

            bool isProgrammaticSelection = newNode.IsProgramaticallySelecting;
            bool suppressBringIntoView = newNode.SuppressBringIntoView;
            bool delayBeforeSelection = !isProgrammaticSelection;
            newNode.IsProgramaticallySelecting = false;
            newNode.SuppressBringIntoView = false;

            var tree = behavior.AssociatedObject;
            if (tree is null || behavior._isCleanedUp || behavior._isUnloaded)
            {
                return;
            }

            if (suppressBringIntoView)
            {
                behavior.SelectExistingContainerWithoutScrolling(tree, newNode);
                return;
            }

            if (ReferenceEquals(tree.SelectedItem, newNode) && !isProgrammaticSelection)
            {
                return;
            }

            if (behavior.DeferContainerRealization)
            {
                _ = behavior.SelectItemDeferredAsync(newNode, selectionVersion, delayBeforeSelection);
                return;
            }

            var nodeDynasty = new List<TreeViewEntry> { newNode };
            var visited = new HashSet<TreeViewEntry> { newNode };
            var parent = newNode.Parent;
            while (parent != null && visited.Add(parent))
            {
                nodeDynasty.Insert(0, parent);
                parent = parent.Parent;
            }

            var currentParent = tree as ItemsControl;
            foreach (var node in nodeDynasty)
            {
                // first try the easy way
                if (!TryGetTreeViewItem(currentParent, node, out TreeViewItem newParent))
                {
                    return;
                }

                if (newParent == null)
                {
                    return;
                    //throw new InvalidOperationException("Tree view item cannot be found or created for node '" + node + "'");
                }

                if (node == newNode)
                {
                    newParent.IsSelected = true;
                    newParent.BringIntoView();
                    break;
                }

                newParent.IsExpanded = true;
                currentParent = newParent;
            }
        }

        public Task BringSelectedItemIntoViewAsync()
        {
            if (SelectedItem is not { IsVisibleInTree: true } selectedNode
                || AssociatedObject is null || _isCleanedUp || _isUnloaded)
            {
                return Task.CompletedTask;
            }

            selectedNode.ExpandParents();
            return SelectItemDeferredAsync(selectedNode, ++_selectionVersion, false);
        }

        private void SelectExistingContainerWithoutScrolling(TreeView tree, TreeViewEntry newNode)
        {
            // Only touch an already-realized container and suppress RequestBringIntoView so
            // WPF does not scroll the viewport or realize off-screen branches.
            TreeViewItem existingContainer = TryGetRealizedTreeViewItem(tree, newNode);
            if (existingContainer is null)
            {
                newNode.IsSelected = true;
                return;
            }

            RequestBringIntoViewEventHandler suppressBringIntoView = static (_, args) => args.Handled = true;
            tree.AddHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView, handledEventsToo: false);
            try
            {
                existingContainer.IsSelected = true;
                newNode.IsSelected = true;
            }
            finally
            {
                tree.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, suppressBringIntoView);
            }
        }

        private static TreeViewItem TryGetRealizedTreeViewItem(TreeView tree, TreeViewEntry targetNode)
        {
            List<TreeViewEntry> nodeDynasty = BuildNodeDynasty(targetNode);
            ItemsControl currentParent = tree;
            foreach (TreeViewEntry node in nodeDynasty)
            {
                if (currentParent.ItemContainerGenerator.ContainerFromItem(node) is not TreeViewItem container)
                {
                    return null;
                }

                if (ReferenceEquals(node, targetNode))
                {
                    return container;
                }

                currentParent = container;
            }

            return null;
        }

        private async Task SelectItemDeferredAsync(TreeViewEntry newNode, int selectionVersion, bool delayBeforeSelection)
        {
            // Debounce ordinary binding changes, but let explicit navigation begin
            // immediately. The selection version still cancels stale realizations.
            if (delayBeforeSelection)
            {
                await Task.Delay(DeferredSelectionDelay);
            }

            if (!IsSelectionActive(selectionVersion))
            {
                return;
            }

            List<TreeViewEntry> nodeDynasty = BuildNodeDynasty(newNode);
            TreeViewItem targetContainer = await RealizeNodePathAsync(nodeDynasty, selectionVersion);
            if (targetContainer is null || !IsSelectionActive(selectionVersion))
            {
                return;
            }

            targetContainer.IsSelected = true;
            ScrollViewer scrollViewer = FindVisualChild<ScrollViewer>(AssociatedObject);
            BringItemHeaderIntoView(targetContainer, scrollViewer, addVerticalPadding: true);

            // VirtualizingStackPanel can initially estimate row heights using unrealized
            // siblings (especially with multi-line SubText or expanded subtrees), or clean up
            // a container while scrolling. Let layout settle and re-verify the header lands
            // inside the visible viewport.
            for (int verifyPass = 0; verifyPass < 3; verifyPass++)
            {
                await System.Windows.Threading.Dispatcher.Yield(
                    verifyPass == 0 ? DispatcherPriority.Loaded : DispatcherPriority.Background);
                if (!IsSelectionActive(selectionVersion))
                {
                    return;
                }

                AssociatedObject.UpdateLayout();

                if (!IsContainerConnected(targetContainer, newNode))
                {
                    targetContainer = await RealizeNodePathAsync(nodeDynasty, selectionVersion);
                    if (targetContainer is null || !IsSelectionActive(selectionVersion))
                    {
                        return;
                    }

                    targetContainer.IsSelected = true;
                    AssociatedObject.UpdateLayout();
                }

                scrollViewer ??= FindVisualChild<ScrollViewer>(AssociatedObject);
                if (IsHeaderInViewport(targetContainer, AssociatedObject, scrollViewer))
                {
                    return;
                }

                BringItemHeaderIntoView(targetContainer, scrollViewer, addVerticalPadding: verifyPass == 0);
            }
        }

        private bool IsSelectionActive(int selectionVersion) =>
            selectionVersion == _selectionVersion && !_isCleanedUp && !_isUnloaded && AssociatedObject is not null;

        private static List<TreeViewEntry> BuildNodeDynasty(TreeViewEntry newNode)
        {
            var nodeDynasty = new List<TreeViewEntry> { newNode };
            var visited = new HashSet<TreeViewEntry> { newNode };
            for (TreeViewEntry parent = newNode.Parent; parent is not null && visited.Add(parent); parent = parent.Parent)
            {
                nodeDynasty.Insert(0, parent);
            }

            return nodeDynasty;
        }

        private async Task<TreeViewItem> RealizeNodePathAsync(List<TreeViewEntry> nodeDynasty, int selectionVersion)
        {
            ItemsControl currentParent = AssociatedObject;
            TreeViewEntry targetNode = nodeDynasty[^1];
            foreach (TreeViewEntry node in nodeDynasty)
            {
                TreeViewItem newParent = await TryGetTreeViewItemDeferredAsync(currentParent, node, selectionVersion);
                if (newParent is null || !IsSelectionActive(selectionVersion))
                {
                    return null;
                }

                if (ReferenceEquals(node, targetNode))
                {
                    return newParent;
                }

                bool needsExpansion = !newParent.IsExpanded;
                if (needsExpansion)
                {
                    newParent.IsExpanded = true;
                }

                currentParent = newParent;
                if (needsExpansion)
                {
                    newParent.ApplyTemplate();
                    if (newParent.Template?.FindName("ItemsHost", newParent) is ItemsPresenter itemsPresenter)
                    {
                        itemsPresenter.ApplyTemplate();
                    }

                    if (GetItemsHost(newParent) is null)
                    {
                        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Loaded);
                        if (!IsSelectionActive(selectionVersion))
                        {
                            return null;
                        }
                    }
                }
            }

            return null;
        }

        private async Task<TreeViewItem> TryGetTreeViewItemDeferredAsync(
            ItemsControl currentParent,
            object node,
            int selectionVersion)
        {
            if (currentParent.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem existingContainer)
            {
                return existingContainer;
            }

            int index = currentParent.Items.IndexOf(node);
            if (index < 0)
            {
                Debug.WriteLine($"Skipping tree selection for node '{node}' because it is no longer present in the current container.");
                return null;
            }

            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (!IsSelectionActive(selectionVersion))
                {
                    return null;
                }

                currentParent.ApplyTemplate();
                if (currentParent.Template?.FindName("ItemsHost", currentParent) is ItemsPresenter itemsPresenter)
                {
                    itemsPresenter.ApplyTemplate();
                }

                Panel itemsHost = GetItemsHost(currentParent);
                if (itemsHost is null)
                {
                    if (currentParent is TreeViewItem parentItem)
                    {
                        if (!parentItem.IsExpanded)
                        {
                            parentItem.IsExpanded = true;
                        }

                        BringItemHeaderIntoView(parentItem, FindVisualChild<ScrollViewer>(AssociatedObject), addVerticalPadding: false);
                    }

                    currentParent.UpdateLayout();
                    itemsHost = GetItemsHost(currentParent);
                }

                if (currentParent.ItemContainerGenerator.ContainerFromIndex(index) is TreeViewItem alreadyGenerated)
                {
                    return alreadyGenerated;
                }

                if (itemsHost is VirtualizingPanel virtualizingPanel)
                {
                    CallEnsureGenerator(virtualizingPanel);
                    try
                    {
                        virtualizingPanel.BringIndexIntoViewPublic(index);
                    }
                    catch
                    {
                    }

                    // BringIndexIntoViewPublic normally realizes the container synchronously.
                    if (currentParent.ItemContainerGenerator.ContainerFromIndex(index) is TreeViewItem immediateContainer)
                    {
                        return immediateContainer;
                    }
                }

                if (attempt > 0)
                {
                    if (currentParent is TreeViewItem retryParentItem)
                    {
                        BringItemHeaderIntoView(retryParentItem, FindVisualChild<ScrollViewer>(AssociatedObject), addVerticalPadding: false);
                    }

                    currentParent.UpdateLayout();
                    if (currentParent.ItemContainerGenerator.ContainerFromIndex(index) is TreeViewItem layoutContainer)
                    {
                        return layoutContainer;
                    }
                }

                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Loaded);
                if (currentParent.ItemContainerGenerator.ContainerFromIndex(index) is TreeViewItem generatedContainer)
                {
                    return generatedContainer;
                }
            }

            return null;
        }

        private bool IsContainerConnected(TreeViewItem container, TreeViewEntry expectedNode)
        {
            return container is not null
                   && ReferenceEquals(container.DataContext, expectedNode)
                   && AssociatedObject is not null
                   && AssociatedObject.IsAncestorOf(container);
        }

        private static FrameworkElement GetItemHeaderElement(TreeViewItem item)
        {
            if (item.Template?.FindName("PART_Header", item) is FrameworkElement header && header.IsLoaded)
            {
                return header;
            }

            return item;
        }

        private static void BringItemHeaderIntoView(TreeViewItem item, ScrollViewer scrollViewer, bool addVerticalPadding)
        {
            FrameworkElement header = GetItemHeaderElement(item);
            double headerHeight = header.ActualHeight;
            double headerWidth = header.ActualWidth;
            if (headerHeight <= 0)
            {
                header.BringIntoView();
                return;
            }

            FrameworkElement viewport = GetViewportElement(scrollViewer, item);
            double viewportHeight = viewport?.ActualHeight ?? 0;
            double viewportWidth = viewport?.ActualWidth ?? 0;
            double targetWidth = viewportWidth > 0
                ? Math.Min(Math.Max(1, headerWidth), Math.Max(1, viewportWidth - 24))
                : Math.Max(1, headerWidth);

            if (addVerticalPadding && viewportHeight > headerHeight * 2.5)
            {
                double maxPadding = (viewportHeight - headerHeight) * 0.4;
                double padding = Math.Min(maxPadding, Math.Min(viewportHeight * 0.25, 100));
                header.BringIntoView(new Rect(0, -padding, targetWidth, headerHeight + (padding * 2)));
                return;
            }

            header.BringIntoView(new Rect(0, 0, targetWidth, headerHeight));
        }

        private static bool IsHeaderInViewport(TreeViewItem item, TreeView tree, ScrollViewer scrollViewer)
        {
            FrameworkElement header = GetItemHeaderElement(item);
            FrameworkElement viewport = GetViewportElement(scrollViewer, tree);
            if (viewport is null || viewport.ActualHeight <= 0 || header.ActualHeight <= 0)
            {
                return true;
            }

            if (!viewport.IsAncestorOf(header))
            {
                return false;
            }

            Point topLeft = header.TranslatePoint(new Point(0, 0), viewport);
            double top = topLeft.Y;
            double bottom = top + header.ActualHeight;
            return top >= -0.5 && bottom <= viewport.ActualHeight + 0.5;
        }

        private static FrameworkElement GetViewportElement(ScrollViewer scrollViewer, FrameworkElement fallback)
        {
            if (scrollViewer?.Template?.FindName("PART_ScrollContentPresenter", scrollViewer) is FrameworkElement presenter
                && presenter.ActualHeight > 0)
            {
                return presenter;
            }

            return scrollViewer ?? fallback;
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent is null)
            {
                return null;
            }

            for (int i = 0, count = VisualTreeHelper.GetChildrenCount(parent); i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match)
                {
                    return match;
                }

                if (FindVisualChild<T>(child) is { } descendant)
                {
                    return descendant;
                }
            }

            return null;
        }

        private static bool TryGetTreeViewItem(ItemsControl currentParent, object node, out TreeViewItem newParent)
        {
            newParent = currentParent.ItemContainerGenerator.ContainerFromItem(node) as TreeViewItem;
            if (newParent != null)
            {
                return true;
            }

            currentParent.ApplyTemplate();
            var itemsPresenter = currentParent.Template?.FindName("ItemsHost", currentParent) as ItemsPresenter;
            if (itemsPresenter != null)
            {
                itemsPresenter.ApplyTemplate();
            }
            else
            {
                currentParent.UpdateLayout();
            }

            var virtualizingPanel = GetItemsHost(currentParent) as VirtualizingPanel;
            if (virtualizingPanel != null)
            {
                CallEnsureGenerator(virtualizingPanel);
            }

            int index = currentParent.Items.IndexOf(node);
            if (index < 0)
            {
                Debug.WriteLine($"Skipping tree selection for node '{node}' because it is no longer present in the current container.");
                return false;
            }

            if (virtualizingPanel != null)
            {
                try
                {
                    virtualizingPanel.BringIndexIntoViewPublic(index);
                }
                catch
                {
                    //This seems to be an internal exception
                }
            }

            newParent = currentParent.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
            if (newParent != null)
            {
                return true;
            }

            currentParent.UpdateLayout();
            if (virtualizingPanel != null)
            {
                try
                {
                    virtualizingPanel.BringIndexIntoViewPublic(index);
                }
                catch
                {
                    //This seems to be an internal exception
                    return false;
                }
            }

            newParent = currentParent.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
            return newParent != null;
        }

        private bool _isCleanedUp;

        private void Cleanup()
        {
            if (!_isCleanedUp)
            {
                _isCleanedUp = true;
                _selectionVersion++;
                if (AssociatedObject is not null)
                {
                    AssociatedObject.SelectedItemChanged -= OnTreeViewSelectedItemChanged;
                    AssociatedObject.Loaded -= AssociatedObjectOnLoaded;
                    AssociatedObject.Unloaded -= AssociatedObjectOnUnloaded;
                }
            }
        }
        protected override void OnAttached()
        {
            base.OnAttached();
            _isCleanedUp = false;
            _isUnloaded = false;
            AssociatedObject.Loaded += AssociatedObjectOnLoaded;
            AssociatedObject.Unloaded += AssociatedObjectOnUnloaded;
            AssociatedObject.SelectedItemChanged += OnTreeViewSelectedItemChanged;
        }

        private void AssociatedObjectOnLoaded(object sender, RoutedEventArgs e)
        {
            _isUnloaded = false;
            _ = BringSelectedItemIntoViewAsync();
        }

        private void AssociatedObjectOnUnloaded(object sender, RoutedEventArgs e)
        {
            // Window template changes can temporarily unload this tree. Cancel
            // realization work, but keep the subscriptions until detachment.
            _isUnloaded = true;
            _selectionVersion++;
        }

        protected override void OnDetaching()
        {
            Cleanup();
            base.OnDetaching();
        }

        private void OnTreeViewSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_isUnloaded || _isCleanedUp)
            {
                return;
            }

            // Clearing the old node above makes TreeView briefly report a null
            // selection. Do not feed that transient value back into the behavior:
            // it would advance _selectionVersion and cancel the deferred selection
            // of the replacement node before its virtualized container is realized.
            if (_isUnselectingPreviousItem && e.NewValue is null)
            {
                return;
            }

            SelectedItem = e.NewValue as TreeViewEntry;
        }

        #region Functions to get internal members using reflection

        // Some functionality we need is hidden in internal members, so we use reflection to get them

        #region ItemsControl.ItemsHost

        static readonly PropertyInfo ItemsHostPropertyInfo = typeof(ItemsControl).GetProperty("ItemsHost", BindingFlags.Instance | BindingFlags.NonPublic);

        private static Panel GetItemsHost(ItemsControl itemsControl)
        {
            Debug.Assert(itemsControl != null);
            return ItemsHostPropertyInfo.GetValue(itemsControl, null) as Panel;
        }

        #endregion ItemsControl.ItemsHost

        #region Panel.EnsureGenerator

        private static readonly MethodInfo EnsureGeneratorMethodInfo = typeof(Panel).GetMethod("EnsureGenerator", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void CallEnsureGenerator(Panel panel)
        {
            Debug.Assert(panel != null);
            EnsureGeneratorMethodInfo.Invoke(panel, null);
        }

        #endregion Panel.EnsureGenerator

        #region VirtualizingPanel.BringIndexIntoView

        private static readonly MethodInfo BringIndexIntoViewMethodInfo = typeof(VirtualizingPanel).GetMethod("BringIndexIntoView", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void CallBringIndexIntoView(VirtualizingPanel virtualizingPanel, int index)
        {
            Debug.Assert(virtualizingPanel != null);
            BringIndexIntoViewMethodInfo.Invoke(virtualizingPanel, new object[] { index });
        }

        #endregion VirtualizingPanel.BringIndexIntoView

        #endregion Functions to get internal members using reflection
    }
}
