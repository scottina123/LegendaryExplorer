using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FontAwesome5;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
[DoNotParallelize]
public class AssetDatabaseUsageActionsTests
{
    [STATestMethod]
    public void UsageListsProvideCopyFileNameAndInlineActionButtons()
    {
        WithAssetDatabaseWindow(window =>
        {
            window.FileListExtended.Add(new AssetDatabaseWindow.FileDirPair("BioD_First.pcc", "BioGame", 0));
            window.FileListExtended.Add(new AssetDatabaseWindow.FileDirPair("BioD_Omg004_600Market.pcc", "DLC_MOD_LE3Patch", 100));

            var panelCases = new (string Name, IAssetUsage First, IAssetUsage Target)[]
            {
                ("materialsUsagesPanel", new MatUsage(0, 10, false), new MatUsage(1, 830, true)),
                ("meshesUsagesPanel", new MeshUsage(0, 10, false), new MeshUsage(1, 830, true)),
                ("texturesUsagesPanel", new TextureUsage(0, 10, false, false), new TextureUsage(1, 830, true, true)),
                ("animationsUsagesPanel", new AnimUsage(0, 10, false), new AnimUsage(1, 830, true)),
                ("vfxUsagesPanel", new ParticleSysUsage(0, 10, false, false), new ParticleSysUsage(1, 830, true, true)),
                ("guiUsagesPanel", new GUIUsage(0, 10, false), new GUIUsage(1, 830, true)),
                ("sequenceEventsUsagesPanel", new SequenceEventUsage(0, 10, false, false), new SequenceEventUsage(1, 830, true, true)),
                ("tlkUsagesPanel", new TlkUsage(0, 10, false, false, TlkUsageContext.Package), new TlkUsage(1, 830, true, true, TlkUsageContext.Package)),
                ("actorsUsagesPanel", new ActorUsage(0, 10, false), new ActorUsage(1, 830, true)),
                ("gestureTracksUsagesPanel", new GestureTrackUsage(0, 10, false), new GestureTrackUsage(1, 830, true)),
                ("trackPropsUsagesPanel", new PropActionUsage(0, 10, false), new PropActionUsage(1, 830, true)),
                ("morphUsagesPanel", new MorphFaceUsage(0, 10, false, new BioMorphFaceRecord()), new MorphFaceUsage(1, 830, true, new BioMorphFaceRecord())),
            };

            foreach (var (name, first, target) in panelCases)
            {
                var panel = (AssetUsagesPanel)window.FindName(name);
                Assert.IsNotNull(panel, name);
                panel.DataContext = window;
                panel.EnsureContextMenuInitialized();
                VerifyUsageList(panel.internalListBox, first, target, "BioD_Omg004_600Market.pcc", name);
            }

            var classUsages = (ListBox)window.FindName("lstbx_Usages");
            VerifyUsageList(classUsages,
                new ClassUsage(0, 10, false, false),
                new ClassUsage(1, 830, false, true),
                "BioD_Omg004_600Market.pcc",
                "lstbx_Usages");

            var plotUsages = (ListBox)window.FindName("lstbx_PlotUsages");
            VerifyUsageList(plotUsages,
                new PlotUsage(0, 10, false, PlotUsageContext.Sequence, 1),
                new PlotUsage(1, 830, true, PlotUsageContext.Dialogue, 2),
                "BioD_Omg004_600Market.pcc",
                "lstbx_PlotUsages");
        });
    }

    [STATestMethod]
    public void OpenInOtherToolsMenuAdaptsToGameAndFileType()
    {
        WithAssetDatabaseWindow(window =>
        {
            window.FileListExtended.Add(new AssetDatabaseWindow.FileDirPair("BioD_Omg004_600Market.pcc", "DLC_MOD_LE3Patch", 100));
            window.FileListExtended.Add(new AssetDatabaseWindow.FileDirPair("PlotManager.cnd", "BioGame", 0));
            window.FileListExtended.Add(new AssetDatabaseWindow.FileDirPair("Coalesced.bin", "BioGame", 0));

            window.CurrentGame = MEGame.LE3;
            var pccUsage = new MeshUsage(0, 830, true);
            var leMenu = window.CreateOpenUsageInOtherToolsMenu(pccUsage);
            var leHeaders = leMenu.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList();
            CollectionAssert.Contains(leHeaders, "Open in Package Editor");
            CollectionAssert.Contains(leHeaders, "Open in Level Editor");
            CollectionAssert.Contains(leHeaders, "Open in Sequence Editor");
            CollectionAssert.Contains(leHeaders, "Open in Meshplorer");
            CollectionAssert.Contains(leHeaders, "Open in Material Editor");
            CollectionAssert.Contains(leHeaders, "Open in Pathfinding Editor");
            CollectionAssert.Contains(leHeaders, "Open in Dialogue Editor");
            CollectionAssert.Contains(leHeaders, "Open in Sound Explorer");

            window.CurrentGame = MEGame.ME3;
            var otMenu = window.CreateOpenUsageInOtherToolsMenu(pccUsage);
            var otHeaders = otMenu.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList();
            CollectionAssert.Contains(otHeaders, "Open in Package Editor");
            CollectionAssert.DoesNotContain(otHeaders, "Open in Level Editor");

            var cndMenu = window.CreateOpenUsageInOtherToolsMenu(new PlotUsage(1, 0, false, PlotUsageContext.CndFile, 5));
            CollectionAssert.AreEqual(
                new[] { "Open in Conditionals Editor" },
                cndMenu.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList());

            var binMenu = window.CreateOpenUsageInOtherToolsMenu(new TlkUsage(2, 0, false, false, TlkUsageContext.Coalesced));
            CollectionAssert.AreEqual(
                new[] { "Open in Coalesced Editor" },
                binMenu.Items.OfType<MenuItem>().Select(m => (string)m.Header).ToList());
        });
    }

    [STATestMethod]
    public void OpenUsageIconDiffersFromOpenInPackageEditorIcon()
    {
        WithAssetDatabaseWindow(window =>
        {
            var openUsageIcon = Application.Current.FindResource("OpenUsageMenuIcon");
            var packageEditorIcon = Application.Current.FindResource("PackageEditorMenuIcon");

            Assert.IsInstanceOfType<ImageAwesome>(openUsageIcon);
            Assert.AreEqual(EFontAwesomeIcon.Solid_ExternalLinkAlt, ((ImageAwesome)openUsageIcon).Icon);
            Assert.IsInstanceOfType<Image>(packageEditorIcon);

            var openUsageMenuItem = new MenuItem { Header = "Open Usage" };
            Assert.AreEqual(EFontAwesomeIcon.Solid_ExternalLinkAlt, ContextMenuActionIcons.GetIcon(openUsageMenuItem));
            Assert.IsNull(ContextMenuActionIcons.GetImageResourceKey(openUsageMenuItem));

            var materialsPanel = (AssetUsagesPanel)window.FindName("materialsUsagesPanel");
            materialsPanel.DataContext = window;
            materialsPanel.EnsureContextMenuInitialized();
            var materialsMenu = materialsPanel.internalListBox.ContextMenu;
            var matOpenUsage = materialsMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Open Usage"));
            var matOpenMatEd = materialsMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Open in Material Editor"));

            window.FileListExtended.Add(new AssetDatabaseWindow.FileDirPair("BioD_Test.pcc", "BioGame", 0));
            window.currentView = 2;
            materialsPanel.internalListBox.ItemsSource = new[] { new MatUsage(0, 42, false) };
            materialsPanel.internalListBox.SelectedIndex = 0;

            window.UsageToolsContextMenu_Opened(materialsMenu, new RoutedEventArgs(ContextMenu.OpenedEvent, materialsMenu));

            Assert.IsInstanceOfType<ImageAwesome>(matOpenUsage.Icon);
            Assert.AreEqual(EFontAwesomeIcon.Solid_ExternalLinkAlt, ((ImageAwesome)matOpenUsage.Icon).Icon);
            Assert.IsInstanceOfType<Image>(matOpenMatEd.Icon);
        });
    }

    private static void VerifyUsageList(ListBox list, object first, object target, string expectedFileName, string label)
    {
        list.ItemsSource = new[] { first, target };
        list.SelectedItem = first;
        list.Measure(new Size(800, 300));
        list.Arrange(new Rect(0, 0, 800, 300));
        list.UpdateLayout();

        var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(target);
        Assert.IsNotNull(row, $"{label}: row container was not generated.");
        row.ApplyTemplate();
        row.UpdateLayout();

        var openUsageButton = FindVisualChild<Button>(row, "OpenUsageInlineButton");
        var otherToolsButton = FindVisualChild<Button>(row, "OpenInOtherToolsInlineButton");
        var explorerButton = FindVisualChild<Button>(row, "OpenInExplorerInlineButton");
        Assert.IsNotNull(openUsageButton, $"{label}: missing OpenUsageInlineButton.");
        Assert.IsNotNull(otherToolsButton, $"{label}: missing OpenInOtherToolsInlineButton.");
        Assert.IsNotNull(explorerButton, $"{label}: missing OpenInExplorerInlineButton.");
        Assert.IsInstanceOfType<ImageAwesome>(openUsageButton.Content, $"{label}: OpenUsageInlineButton should use FontAwesome icon.");
        Assert.AreEqual(EFontAwesomeIcon.Solid_ExternalLinkAlt, ((ImageAwesome)openUsageButton.Content).Icon, label);
        Assert.IsInstanceOfType<ImageAwesome>(otherToolsButton.Content, $"{label}: OpenInOtherToolsInlineButton should use FontAwesome icon.");
        Assert.AreEqual(EFontAwesomeIcon.Solid_Tools, ((ImageAwesome)otherToolsButton.Content).Icon, label);
        Assert.IsInstanceOfType<Image>(explorerButton.Content, $"{label}: OpenInExplorerInlineButton should use Explorer image.");

        var copyFileName = list.ContextMenu.Items.OfType<MenuItem>()
            .SingleOrDefault(m => Equals(m.Header, "Copy File Name"));
        Assert.IsNotNull(copyFileName, $"{label}: missing Copy File Name context menu item.");

        RaiseContextMenuOpening(row);
        Assert.AreEqual(expectedFileName, copyFileName.CommandParameter, label);
        Assert.IsTrue(copyFileName.IsEnabled, label);

        RaiseContextMenuOpening(list);
        Assert.IsFalse(copyFileName.IsEnabled, label);
    }

    private static T FindVisualChild<T>(DependencyObject parent, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T element && element.Name == name)
            {
                return element;
            }

            if (FindVisualChild<T>(child, name) is T nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static void RaiseContextMenuOpening(FrameworkElement target)
    {
        var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [target, true, 5d, 5d], null)!;
        target.RaiseEvent(args);
    }

    private static void WithAssetDatabaseWindow(Action<AssetDatabaseWindow> verify)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
        FieldInfo resourceAssembly = typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousAssembly = resourceAssembly.GetValue(null);
        resourceAssembly.SetValue(null, typeof(App).Assembly);
        _ = Application.Current ?? new Application();
        ResourceDictionary previousResources = Application.Current.Resources;
        ShutdownMode previousShutdownMode = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));

        var deferSaving = typeof(Settings).GetField("_deferSaving", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previousDefer = deferSaving.GetValue(null);
        var settings = typeof(Settings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.CanRead && p.CanWrite).ToDictionary(p => p, p => p.GetValue(null));
        deferSaving.SetValue(null, true);
        AssetDatabaseWindow window = null;
        try
        {
            window = new AssetDatabaseWindow();
            verify(window);
        }
        finally
        {
            window?.Close();
            foreach (var (property, value) in settings)
                property.SetValue(null, value);
            deferSaving.SetValue(null, previousDefer);
            Application.Current.Resources = previousResources;
            Application.Current.ShutdownMode = previousShutdownMode;
            resourceAssembly.SetValue(null, previousAssembly);
        }
    }
}
