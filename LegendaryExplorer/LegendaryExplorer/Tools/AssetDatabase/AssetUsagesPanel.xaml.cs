using System.Collections;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using LegendaryExplorer.SharedUI;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public partial class AssetUsagesPanel : UserControl
    {
        private const string CopyFileNameMenuItemTag = "AssetUsagesCopyFileName";

        private readonly ICommand _copyFileNameCommand;

        public static readonly DependencyProperty UsagesSourceProperty =
            DependencyProperty.Register(nameof(UsagesSource), typeof(IEnumerable), typeof(AssetUsagesPanel),
                new PropertyMetadata(null, OnUsagesSourceChanged));

        public static readonly DependencyProperty FilterTextProperty =
            DependencyProperty.Register(nameof(FilterText), typeof(string), typeof(AssetUsagesPanel),
                new PropertyMetadata(string.Empty, OnFilterTextChanged));

        public static readonly DependencyProperty HeaderTextProperty =
            DependencyProperty.Register(nameof(HeaderText), typeof(string), typeof(AssetUsagesPanel),
                new PropertyMetadata("Usages"));

        public static readonly DependencyProperty HeaderToolTipProperty =
            DependencyProperty.Register(nameof(HeaderToolTip), typeof(string), typeof(AssetUsagesPanel));

        public static readonly DependencyProperty UsageContextMenuProperty =
            DependencyProperty.Register(nameof(UsageContextMenu), typeof(ContextMenu), typeof(AssetUsagesPanel),
                new PropertyMetadata(null, OnUsageContextMenuChanged));

        public IEnumerable UsagesSource
        {
            get => (IEnumerable)GetValue(UsagesSourceProperty);
            set => SetValue(UsagesSourceProperty, value);
        }

        public string HeaderText
        {
            get => (string)GetValue(HeaderTextProperty);
            set => SetValue(HeaderTextProperty, value);
        }

        public string FilterText
        {
            get => (string)GetValue(FilterTextProperty);
            set => SetValue(FilterTextProperty, value);
        }

        public string HeaderToolTip
        {
            get => (string)GetValue(HeaderToolTipProperty);
            set => SetValue(HeaderToolTipProperty, value);
        }

        public ContextMenu UsageContextMenu
        {
            get => (ContextMenu)GetValue(UsageContextMenuProperty);
            set => SetValue(UsageContextMenuProperty, value);
        }

        public object SelectedItem => internalListBox.SelectedItem;

        public int SelectedIndex => internalListBox.SelectedIndex;

        public event SelectionChangedEventHandler SelectionChanged
        {
            add => internalListBox.SelectionChanged += value;
            remove => internalListBox.SelectionChanged -= value;
        }

        public AssetUsagesPanel()
        {
            _copyFileNameCommand = new RelayCommand(
                value => AssetDatabaseWindow.CopyTextToClipboard((string)value),
                value => !string.IsNullOrWhiteSpace(value as string));
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            EnsureContextMenuInitialized();
            RefreshFilter();
        }

        internal void EnsureContextMenuInitialized()
        {
            if (internalListBox.ContextMenu == null && UsageContextMenu == null)
            {
                SetDefaultContextMenu();
            }
            else if (internalListBox.ContextMenu != null)
            {
                EnsureCopyFileNameMenuItem(internalListBox.ContextMenu);
            }

            SyncContextMenuDataContext();
        }

        private static void OnUsageContextMenuChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AssetUsagesPanel panel)
            {
                var menu = e.NewValue as ContextMenu;
                panel.internalListBox.ContextMenu = menu;
                if (menu != null)
                {
                    panel.EnsureCopyFileNameMenuItem(menu);
                }
                panel.SyncContextMenuDataContext();
            }
        }

        private static void OnUsagesSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AssetUsagesPanel panel)
            {
                panel.RefreshFilter();
            }
        }

        private static void OnFilterTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AssetUsagesPanel panel)
            {
                panel.RefreshFilter();
            }
        }

        public void RefreshFilter()
        {
            if (internalListBox?.ItemsSource == null)
            {
                return;
            }

            ICollectionView view = CollectionViewSource.GetDefaultView(internalListBox.ItemsSource);
            if (view == null)
            {
                return;
            }

            string filter = FilterText;
            if (string.IsNullOrWhiteSpace(filter))
            {
                if (view.Filter != null)
                {
                    view.Filter = null;
                }
            }
            else
            {
                AssetDatabaseWindow window = GetOwnerWindow();
                view.Filter = window is null
                    ? null
                    : item => window.UsageMatchesSearch(item, filter);
            }
        }

        private void SetDefaultContextMenu()
        {
            var menu = new ContextMenu();
            var openUsageItem = new MenuItem
            {
                Header = "Open Usage",
                Icon = TryFindResource("OpenUsageMenuIcon"),
                ToolTip = "Opens this Usage in Package Editor."
            };
            openUsageItem.SetBinding(MenuItem.CommandProperty,
                new Binding("OpenUsagePkgCommand"));

            var openExplorerItem = new MenuItem
            {
                Header = "Open in Windows Explorer",
                Icon = TryFindResource("WindowsExplorerMenuIcon"),
                ToolTip = "Opens this file in Windows Explorer."
            };
            openExplorerItem.SetBinding(MenuItem.CommandProperty,
                new Binding("OpenInWindowsExplorerCommand"));

            menu.Items.Add(openUsageItem);
            menu.Items.Add(openExplorerItem);
            EnsureCopyFileNameMenuItem(menu);
            menu.Opened += (sender, args) =>
            {
                if (GetOwnerWindow() is AssetDatabaseWindow window)
                {
                    window.UsageToolsContextMenu_Opened(sender, args);
                }
            };
            internalListBox.ContextMenu = menu;
            SyncContextMenuDataContext();
        }

        private MenuItem EnsureCopyFileNameMenuItem(ContextMenu menu)
        {
            var existing = menu.Items.OfType<MenuItem>()
                .FirstOrDefault(item => Equals(item.Tag, CopyFileNameMenuItemTag)
                    || string.Equals(item.Header as string, "Copy File Name", System.StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                return existing;
            }

            var copyFileNameItem = new MenuItem
            {
                Header = "Copy File Name",
                Tag = CopyFileNameMenuItemTag,
                ToolTip = "Copies this usage's file name to the clipboard.",
                Command = _copyFileNameCommand
            };
            menu.Items.Insert(0, copyFileNameItem);
            return copyFileNameItem;
        }

        private void SyncContextMenuDataContext()
        {
            if (internalListBox?.ContextMenu == null)
            {
                return;
            }

            internalListBox.ContextMenu.DataContext = Window.GetWindow(this)?.DataContext ?? DataContext;
        }

        private AssetDatabaseWindow GetOwnerWindow() =>
            Window.GetWindow(this) as AssetDatabaseWindow ?? DataContext as AssetDatabaseWindow;

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            if (GetOwnerWindow() is AssetDatabaseWindow window)
            {
                window.CopyUsagesFromPanel(this);
            }
        }

        private void internalListBox_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            EnsureContextMenuInitialized();
            if (internalListBox.ContextMenu == null)
            {
                return;
            }

            var copyFileNameItem = EnsureCopyFileNameMenuItem(internalListBox.ContextMenu);
            var row = internalListBox.ContainerFromElement(e.OriginalSource as DependencyObject) as ListBoxItem;
            var item = row?.Content ?? (e.CursorLeft == -1 ? internalListBox.SelectedItem : null);
            copyFileNameItem.CommandParameter = item is IAssetUsage usage && GetOwnerWindow() is AssetDatabaseWindow window
                ? window.GetUsageFileName(usage)
                : null;
        }

        private void internalListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            while (source is not ListBoxItem && source != null)
            {
                source = VisualTreeHelper.GetParent(source);
            }

            if (source is ListBoxItem item)
            {
                item.IsSelected = true;
                item.Focus();
            }
        }

        private static IAssetUsage SelectUsageRow(object sender)
        {
            if (sender is not DependencyObject dep)
            {
                return null;
            }

            DependencyObject current = dep;
            while (current is not null && current is not ListBoxItem)
            {
                current = VisualTreeHelper.GetParent(current);
            }

            if (current is ListBoxItem item)
            {
                item.IsSelected = true;
                return item.Content as IAssetUsage;
            }

            return (sender as FrameworkElement)?.DataContext as IAssetUsage;
        }

        private void OpenUsageInlineButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (SelectUsageRow(sender) is IAssetUsage usage && GetOwnerWindow() is AssetDatabaseWindow window)
            {
                window.OpenUsageItem(usage);
            }
        }

        private void OpenInOtherToolsInlineButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (sender is FrameworkElement anchor
                && SelectUsageRow(sender) is IAssetUsage usage
                && GetOwnerWindow() is AssetDatabaseWindow window)
            {
                window.ShowOpenUsageInOtherToolsMenu(anchor, usage);
            }
        }

        private void OpenInExplorerInlineButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (SelectUsageRow(sender) is IAssetUsage usage && GetOwnerWindow() is AssetDatabaseWindow window)
            {
                window.OpenUsageInWindowsExplorer(usage);
            }
        }
    }
}
