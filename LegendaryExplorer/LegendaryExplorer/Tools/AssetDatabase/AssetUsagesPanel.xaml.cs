using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace LegendaryExplorer.Tools.AssetDatabase
{
    public partial class AssetUsagesPanel : UserControl
    {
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
            InitializeComponent();
            Loaded += OnLoaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (internalListBox.ContextMenu == null && UsageContextMenu == null)
            {
                SetDefaultContextMenu();
            }

            SyncContextMenuDataContext();

            RefreshFilter();
        }

        private static void OnUsageContextMenuChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is AssetUsagesPanel panel)
            {
                panel.internalListBox.ContextMenu = e.NewValue as ContextMenu;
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
                AssetDatabaseWindow window = Window.GetWindow(this) as AssetDatabaseWindow;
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
                Icon = FindResource("PackageEditorMenuIcon"),
                ToolTip = "Opens this Usage in Package Editor."
            };
            openUsageItem.SetBinding(MenuItem.CommandProperty,
                new System.Windows.Data.Binding("OpenUsagePkgCommand"));

            var openExplorerItem = new MenuItem
            {
                Header = "Open in Windows Explorer",
                Icon = FindResource("WindowsExplorerMenuIcon"),
                ToolTip = "Opens this file in Windows Explorer."
            };
            openExplorerItem.SetBinding(MenuItem.CommandProperty,
                new System.Windows.Data.Binding("OpenInWindowsExplorerCommand"));

            menu.Items.Add(openUsageItem);
            menu.Items.Add(openExplorerItem);
            menu.Opened += (sender, args) =>
            {
                if (Window.GetWindow(this) is AssetDatabaseWindow window)
                {
                    window.UsageToolsContextMenu_Opened(sender, args);
                }
            };
            internalListBox.ContextMenu = menu;
            SyncContextMenuDataContext();
        }

        private void SyncContextMenuDataContext()
        {
            if (internalListBox?.ContextMenu == null)
            {
                return;
            }

            internalListBox.ContextMenu.DataContext = Window.GetWindow(this)?.DataContext ?? DataContext;
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is AssetDatabaseWindow window)
            {
                window.CopyUsagesFromPanel(this);
            }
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
    }
}
