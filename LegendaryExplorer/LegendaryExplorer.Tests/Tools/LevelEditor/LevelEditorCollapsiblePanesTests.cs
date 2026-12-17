using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorerCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using LevelEditorWindow = LegendaryExplorer.Tools.LevelEditor.LevelEditor;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class LevelEditorCollapsiblePanesTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(System.Threading.Tasks.TaskScheduler.Default);

    private static void EnsureWpfApplication()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(LevelEditorWindow).Assembly);
        if (Application.Current == null)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }
    }

    [STATestMethod]
    public void LeftPanes_CollapseAndExpandIndividuallyAndPreserveSavedWidths()
    {
        EnsureWpfApplication();

        bool originalOpenLevels = Settings.LevelEditor_ShowOpenLevelsPane;
        bool originalOutliner = Settings.LevelEditor_ShowOutlinerPane;
        bool originalDetails = Settings.LevelEditor_ShowDetailsPane;

        Settings.LevelEditor_ShowOpenLevelsPane = true;
        Settings.LevelEditor_ShowOutlinerPane = true;
        Settings.LevelEditor_ShowDetailsPane = true;

        var window = new LevelEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };

        try
        {
            var openLevelsColumn = (ColumnDefinition)window.FindName("OpenLevelsColumn");
            var openLevelsSplitterColumn = (ColumnDefinition)window.FindName("OpenLevelsSplitterColumn");
            var openLevelsPane = (FrameworkElement)window.FindName("OpenLevelsPane");
            var openLevelsRail = (Button)window.FindName("OpenLevelsCollapsedRail");
            var openLevelsSplitter = (Thumb)window.FindName("OpenLevelsSplitter");
            var collapseOpenLevelsButton = (Button)window.FindName("CollapseOpenLevelsButton");

            var outlinerColumn = (ColumnDefinition)window.FindName("OutlinerColumn");
            var outlinerSplitterColumn = (ColumnDefinition)window.FindName("OutlinerSplitterColumn");
            var outlinerPane = (FrameworkElement)window.FindName("OutlinerPane");
            var outlinerRail = (Button)window.FindName("OutlinerCollapsedRail");
            var outlinerSplitter = (Thumb)window.FindName("OutlinerSplitter");
            var collapseOutlinerButton = (Button)window.FindName("CollapseOutlinerButton");

            var detailsColumn = (ColumnDefinition)window.FindName("DetailsColumn");
            var detailsSplitterColumn = (ColumnDefinition)window.FindName("DetailsSplitterColumn");
            var detailsPane = (FrameworkElement)window.FindName("DetailsPane");
            var detailsRail = (Button)window.FindName("DetailsCollapsedRail");
            var detailsSplitter = (Thumb)window.FindName("DetailsSplitter");
            var collapseDetailsButton = (Button)window.FindName("CollapseDetailsButton");

            Assert.IsNotNull(openLevelsColumn);
            Assert.IsNotNull(outlinerColumn);
            Assert.IsNotNull(detailsColumn);

            // All three panes start expanded
            Assert.IsTrue(window.IsOpenLevelsPaneExpanded);
            Assert.IsTrue(window.IsOutlinerPaneExpanded);
            Assert.IsTrue(window.IsDetailsPaneExpanded);
            Assert.AreEqual(Visibility.Visible, openLevelsPane.Visibility);
            Assert.AreEqual(Visibility.Visible, outlinerPane.Visibility);
            Assert.AreEqual(Visibility.Visible, detailsPane.Visibility);
            Assert.AreEqual(Visibility.Collapsed, openLevelsRail.Visibility);
            Assert.AreEqual(Visibility.Collapsed, outlinerRail.Visibility);
            Assert.AreEqual(Visibility.Collapsed, detailsRail.Visibility);

            // Resize Open Levels to a custom width, then collapse it via its collapse button
            openLevelsColumn.Width = new GridLength(260);
            collapseOpenLevelsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.IsFalse(window.IsOpenLevelsPaneExpanded);
            Assert.IsFalse(Settings.LevelEditor_ShowOpenLevelsPane);
            Assert.AreEqual(Visibility.Collapsed, openLevelsPane.Visibility);
            Assert.AreEqual(Visibility.Visible, openLevelsRail.Visibility);
            Assert.AreEqual(Visibility.Collapsed, openLevelsSplitter.Visibility);
            Assert.AreEqual(24, openLevelsColumn.Width.Value);
            Assert.AreEqual(0, openLevelsSplitterColumn.Width.Value);

            // Other two panes remain expanded and untouched
            Assert.IsTrue(window.IsOutlinerPaneExpanded);
            Assert.IsTrue(window.IsDetailsPaneExpanded);
            Assert.AreEqual(Visibility.Visible, outlinerPane.Visibility);
            Assert.AreEqual(Visibility.Visible, detailsPane.Visibility);

            // Collapse Details independently while Outliner stays open
            detailsColumn.Width = new GridLength(410);
            collapseDetailsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.IsFalse(window.IsDetailsPaneExpanded);
            Assert.IsFalse(Settings.LevelEditor_ShowDetailsPane);
            Assert.AreEqual(Visibility.Collapsed, detailsPane.Visibility);
            Assert.AreEqual(Visibility.Visible, detailsRail.Visibility);
            Assert.AreEqual(Visibility.Collapsed, detailsSplitter.Visibility);
            Assert.AreEqual(24, detailsColumn.Width.Value);
            Assert.AreEqual(0, detailsSplitterColumn.Width.Value);
            Assert.IsTrue(window.IsOutlinerPaneExpanded);
            Assert.AreEqual(Visibility.Visible, outlinerPane.Visibility);

            // Collapse Outliner as well — all three panes collapsed
            outlinerColumn.Width = new GridLength(315);
            collapseOutlinerButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

            Assert.IsFalse(window.IsOutlinerPaneExpanded);
            Assert.IsFalse(Settings.LevelEditor_ShowOutlinerPane);
            Assert.AreEqual(Visibility.Collapsed, outlinerPane.Visibility);
            Assert.AreEqual(Visibility.Visible, outlinerRail.Visibility);
            Assert.AreEqual(Visibility.Collapsed, outlinerSplitter.Visibility);
            Assert.AreEqual(24, outlinerColumn.Width.Value);
            Assert.AreEqual(0, outlinerSplitterColumn.Width.Value);

            // Expand each pane via its collapsed rail and verify saved widths are restored
            openLevelsRail.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.IsTrue(window.IsOpenLevelsPaneExpanded);
            Assert.IsTrue(Settings.LevelEditor_ShowOpenLevelsPane);
            Assert.AreEqual(Visibility.Visible, openLevelsPane.Visibility);
            Assert.AreEqual(Visibility.Collapsed, openLevelsRail.Visibility);
            Assert.AreEqual(Visibility.Visible, openLevelsSplitter.Visibility);
            Assert.AreEqual(260, openLevelsColumn.Width.Value);
            Assert.AreEqual(5, openLevelsSplitterColumn.Width.Value);
            Assert.IsFalse(window.IsOutlinerPaneExpanded);
            Assert.IsFalse(window.IsDetailsPaneExpanded);

            outlinerRail.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.IsTrue(window.IsOutlinerPaneExpanded);
            Assert.AreEqual(315, outlinerColumn.Width.Value);
            Assert.AreEqual(5, outlinerSplitterColumn.Width.Value);

            detailsRail.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.IsTrue(window.IsDetailsPaneExpanded);
            Assert.AreEqual(410, detailsColumn.Width.Value);
            Assert.AreEqual(5, detailsSplitterColumn.Width.Value);
        }
        finally
        {
            window.Close();
            Settings.LevelEditor_ShowOpenLevelsPane = originalOpenLevels;
            Settings.LevelEditor_ShowOutlinerPane = originalOutliner;
            Settings.LevelEditor_ShowDetailsPane = originalDetails;
        }
    }

    [STATestMethod]
    public void LeftPanes_RestorePersistedStateOnNewWindowAndHideDetailsInBakePreview()
    {
        EnsureWpfApplication();

        bool originalOpenLevels = Settings.LevelEditor_ShowOpenLevelsPane;
        bool originalOutliner = Settings.LevelEditor_ShowOutlinerPane;
        bool originalDetails = Settings.LevelEditor_ShowDetailsPane;

        Settings.LevelEditor_ShowOpenLevelsPane = false;
        Settings.LevelEditor_ShowOutlinerPane = true;
        Settings.LevelEditor_ShowDetailsPane = false;

        var restoredWindow = new LevelEditorWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000
        };

        LevelEditorWindow bakePreview = null;
        try
        {
            Assert.IsFalse(restoredWindow.IsOpenLevelsPaneExpanded);
            Assert.IsTrue(restoredWindow.IsOutlinerPaneExpanded);
            Assert.IsFalse(restoredWindow.IsDetailsPaneExpanded);

            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)restoredWindow.FindName("OpenLevelsPane")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)restoredWindow.FindName("OpenLevelsCollapsedRail")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)restoredWindow.FindName("OutlinerPane")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)restoredWindow.FindName("DetailsPane")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)restoredWindow.FindName("DetailsCollapsedRail")).Visibility);

            // Bake preview keeps Details completely hidden (no rail) while allowing Open Levels and Outliner to collapse without mutating settings
            bakePreview = new LevelEditorWindow(readOnlyPreview: true)
            {
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };

            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)bakePreview.FindName("DetailsPane")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)bakePreview.FindName("DetailsCollapsedRail")).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)bakePreview.FindName("DetailsSplitter")).Visibility);
            Assert.AreEqual(0, ((ColumnDefinition)bakePreview.FindName("DetailsColumn")).Width.Value);
            Assert.AreEqual(0, ((ColumnDefinition)bakePreview.FindName("DetailsSplitterColumn")).Width.Value);

            Assert.IsTrue(bakePreview.IsOpenLevelsPaneExpanded);
            Assert.IsTrue(bakePreview.IsOutlinerPaneExpanded);
            bakePreview.IsOutlinerPaneExpanded = false;
            Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)bakePreview.FindName("OutlinerPane")).Visibility);
            Assert.AreEqual(Visibility.Visible, ((FrameworkElement)bakePreview.FindName("OutlinerCollapsedRail")).Visibility);
            Assert.IsTrue(Settings.LevelEditor_ShowOutlinerPane);
        }
        finally
        {
            bakePreview?.Close();
            restoredWindow.Close();
            Settings.LevelEditor_ShowOpenLevelsPane = originalOpenLevels;
            Settings.LevelEditor_ShowOutlinerPane = originalOutliner;
            Settings.LevelEditor_ShowDetailsPane = originalDetails;
        }
    }
}
