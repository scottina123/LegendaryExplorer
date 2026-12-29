using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.SequenceEditor;

[TestClass]
public class SequenceObjectHelpTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SequenceObjectHelpResolvesCuratedAndSynthesizedClassesInPlainEnglish()
    {
        SequenceObjectHelpContent delayHelp = SequenceObjectHelp.ResolveClass(MEGame.LE3, "SeqAct_Delay");
        StringAssert.Contains(delayHelp.Summary, "Waits");
        StringAssert.Contains(delayHelp.Subtitle, "Action");

        SequenceObjectHelpContent interpHelp = SequenceObjectHelp.ResolveClass(MEGame.LE3, "SeqAct_Interp");
        StringAssert.Contains(interpHelp.Summary, "cutscene");

        SequenceObjectHelpContent customAction = SequenceObjectHelp.ResolveClass(MEGame.LE3, "SFXSeqAct_UnlockAirlock");
        StringAssert.Contains(customAction.Summary, "Unlock Airlock");
        StringAssert.Contains(customAction.Subtitle, "Action");

        SequenceObjectHelpContent customCond = SequenceObjectHelp.ResolveClass(MEGame.LE3, "BioSeqCond_HasKeycard");
        StringAssert.Contains(customCond.Summary, "Has Keycard");
        StringAssert.Contains(customCond.Subtitle, "Condition");
    }

    [STATestMethod]
    public void ClassToolBoxDisplaysPlainEnglishSubtitlesAndSearchesSubtitles()
    {
        InitializeApplicationResources();
        var toolBox = new ClassToolBox();
        toolBox.Classes.Add(new ClassInfo { ClassName = "SeqAct_Delay" });
        toolBox.Classes.Add(new ClassInfo { ClassName = "SeqEvent_LevelLoaded" });

        var window = new Window
        {
            Content = toolBox,
            Width = 360,
            Height = 400,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            FlushDispatcher();
            window.UpdateLayout();

            List<string> texts = FindVisualDescendants<TextBlock>(toolBox)
                .Select(tb => tb.Text)
                .ToList();

            string delaySubtitle = SequenceObjectHelp.GetSubtitleForClass("SeqAct_Delay");
            string loadedSubtitle = SequenceObjectHelp.GetSubtitleForClass("SeqEvent_LevelLoaded");
            CollectionAssert.Contains(texts, delaySubtitle);
            CollectionAssert.Contains(texts, loadedSubtitle);

            // Filtering by subtitle keyword matches SeqAct_Delay
            ((TextBox)toolBox.searchBox.FindName("searchBox")).Text = "seconds";
            FlushDispatcher();
            List<ClassInfo> visible = toolBox.listView.ItemsSource.Cast<ClassInfo>().ToList();
            Assert.AreEqual(1, visible.Count);
            Assert.AreEqual("SeqAct_Delay", visible[0].ClassName);
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void ClassToolBoxUsesGameSpecificMetadataForInheritedExplanationsAndSearch()
    {
        InitializeApplicationResources();

        // Pick a real LE3 class that is NOT directly curated itself, whose explanation changes when LE3 inheritance metadata is used,
        // and pass a bare ClassInfo (without baseClass) so only Game-specific GlobalUnrealObjectInfo metadata can resolve inheritance.
        Dictionary<string, ClassInfo> le3Classes = LegendaryExplorerCore.Unreal.ObjectInfo.GlobalUnrealObjectInfo.GetClasses(MEGame.LE3);
        ClassInfo inheritedClass = le3Classes.Values.First(ci =>
            !string.IsNullOrEmpty(ci.baseClass)
            && !string.Equals(
                SequenceObjectHelp.ResolveClass(MEGame.Unknown, ci.ClassName).Summary,
                SequenceObjectHelp.ResolveClass(MEGame.LE3, ci.ClassName).Summary,
                StringComparison.Ordinal));

        string unknownSummary = SequenceObjectHelp.ResolveClass(MEGame.Unknown, inheritedClass.ClassName).Summary;
        string le3Summary = SequenceObjectHelp.ResolveClass(MEGame.LE3, inheritedClass.ClassName).Summary;
        Assert.AreNotEqual(unknownSummary, le3Summary);

        var bareInfo = new ClassInfo { ClassName = inheritedClass.ClassName };
        var toolBox = new ClassToolBox { Game = MEGame.LE3 };
        toolBox.Classes.Add(bareInfo);
        toolBox.Classes.Add(new ClassInfo { ClassName = "SequenceFrame" });

        var window = new Window
        {
            Content = toolBox,
            Width = 360,
            Height = 400,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            FlushDispatcher();
            window.UpdateLayout();

            List<string> renderedTexts = FindVisualDescendants<TextBlock>(toolBox)
                .Select(tb => tb.Text)
                .ToList();
            CollectionAssert.Contains(renderedTexts, le3Summary);

            // Searching by a phrase from the game-specific inherited explanation matches the subclass
            string searchPhrase = le3Summary.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.Trim('.', ',', '(', ')', '"'))
                .First(word => word.Length >= 5
                               && !inheritedClass.ClassName.Contains(word, StringComparison.OrdinalIgnoreCase)
                               && !unknownSummary.Contains(word, StringComparison.OrdinalIgnoreCase));
            ((TextBox)toolBox.searchBox.FindName("searchBox")).Text = searchPhrase;
            FlushDispatcher();

            List<ClassInfo> visible = toolBox.listView.ItemsSource.Cast<ClassInfo>().ToList();
            Assert.IsTrue(visible.Any(c => c.ClassName == inheritedClass.ClassName),
                $"Expected searching '{searchPhrase}' to match game-specific inherited explanation for {inheritedClass.ClassName}.");
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void ViewportSequenceNodesCreateNonDraggableInfoButtons()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SeqViewportInfoTest.pcc", MEGame.LE3);
        ExportEntry actionExport = package.CreateExport("SeqAct_Delay_0", "SeqAct_Delay", indexed: false);
        ExportEntry eventExport = package.CreateExport("SeqEvent_LevelLoaded_0", "SeqEvent_LevelLoaded", indexed: false);
        ExportEntry varExport = package.CreateExport("SeqVar_Bool_0", "SeqVar_Bool", indexed: false);
        ExportEntry frameExport = package.CreateExport("SequenceFrame_0", "SequenceFrame", indexed: false);
        frameExport.WriteProperties(new PropertyCollection
        {
            new IntProperty(200, "SizeX"),
            new IntProperty(120, "SizeY")
        });

        using var graphEditor = new SequenceGraphEditor();
        using var actionNode = new SAction(actionExport, graphEditor);
        using var eventNode = new SEvent(eventExport, graphEditor);
        using var varNode = new SVar(varExport, graphEditor);
        using var frameNode = new SFrame(frameExport, graphEditor);
        actionNode.Layout(0, 0);
        eventNode.Layout(0, 0);

        foreach (SObj node in new SObj[] { actionNode, eventNode, varNode, frameNode })
        {
            Assert.IsNotNull(node.InfoButton, $"{node.GetType().Name} should create an InfoButton.");
            Assert.AreSame(SequenceGraphEditor.NonDraggableNodeTag, node.InfoButton.Tag);
        }
    }

    [STATestMethod]
    public void SequenceEditorRightBottomColumnAndViewportOpenInfoPopup()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SeqEditorInfoPopupTest.pcc", MEGame.LE3);
        ExportEntry seq = package.CreateExport("Main_Sequence", "Sequence", indexed: false);
        ExportEntry delay = package.CreateExport("SeqAct_Delay_0", "SeqAct_Delay", seq, indexed: false);
        seq.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(delay.UIndex)], "SequenceObjects"));

        var editor = new SequenceEditorWPF(enableRecents: false, loadCustomSources: false)
        {
            Width = 1100,
            Height = 700,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000,
            UseSavedViews = false
        };

        try
        {
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(editor, package);
            ((MenuItem)editor.FindName("AutoSaveView_MenuItem")).IsChecked = false;
            editor.Show();
            editor.SelectedSequence = seq;
            editor.GenerateGraph(forceAutoLayout: true);
            FlushDispatcher();
            editor.UpdateLayout();

            var popup = (Popup)editor.FindName("SequenceObjectInfo_Popup");
            var content = (HelpInfoPopupContent)editor.FindName("SequenceObjectInfo_Content");
            Assert.IsNotNull(popup);
            Assert.IsNotNull(content);
            Assert.IsTrue(content.LexNotesTextBox.IsReadOnly);
            Assert.IsFalse(content.UserNotesTextBox.IsReadOnly);

            // Right bottom column (? button on CurrentObjects_ListBox row)
            SObj delayNode = editor.CurrentObjects.Single(o => o.Export.UIndex == delay.UIndex);
            Button rowInfoButton = FindVisualDescendants<Button>(editor)
                .Single(b => b.Name == "CurrentObjectInfoButton" && ReferenceEquals(b.Tag, delayNode));
            Assert.AreEqual(Visibility.Visible, rowInfoButton.Visibility);
            Assert.AreEqual("?", rowInfoButton.Content);

            rowInfoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(popup.IsOpen);
            Assert.AreEqual("SeqAct_Delay_0", content.Title);
            StringAssert.Contains(content.LexNotes, "Duration");

            content.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(popup.IsOpen);

            // Viewport node click callback opens popup at viewport point
            editor.ShowSequenceObjectInfoPopupFromViewport(delayNode, new System.Drawing.Point(300, 300));
            Assert.IsTrue(popup.IsOpen);
            Assert.AreEqual(PlacementMode.Absolute, popup.Placement);
            Assert.AreEqual("SeqAct_Delay_0", content.Title);
        }
        finally
        {
            editor.Close();
        }
    }

    [STATestMethod]
    public void PackageEditorTreeShowsInfoButtonForAllEntryClasses()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PackEdClassInfoTest.pcc", MEGame.LE3);
        ExportEntry seq = package.CreateExport("Main_Sequence", "Sequence", indexed: false);
        ExportEntry delay = package.CreateExport("SeqAct_Delay_0", "SeqAct_Delay", seq, indexed: false);
        ExportEntry mesh = package.CreateExport("MyMesh", "StaticMesh", indexed: false);
        var customClassImport = new ImportEntry(package, null, "SFXCustomCrateActor")
        {
            ClassName = "Class",
            PackageFile = "Core"
        };
        package.AddImport(customClassImport);
        ExportEntry customExport = package.CreateExport("CustomObj_0", "Object", indexed: false);
        customExport.Class = customClassImport;

        var seqEntry = new TreeViewEntry(seq);
        var delayEntry = new TreeViewEntry(delay);
        var meshEntry = new TreeViewEntry(mesh);
        var customEntry = new TreeViewEntry(customExport);
        Assert.IsTrue(seqEntry.IsSequenceObject);
        Assert.IsTrue(delayEntry.IsSequenceObject);
        Assert.IsFalse(meshEntry.IsSequenceObject);

        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            Width = 1000,
            Height = 700,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "Root") { IsExpanded = true };
            seqEntry.Parent = root;
            seqEntry.IsExpanded = true;
            delayEntry.Parent = seqEntry;
            meshEntry.Parent = root;
            customEntry.Parent = root;
            seqEntry.Sublinks.Add(delayEntry);
            root.Sublinks.Add(seqEntry);
            root.Sublinks.Add(meshEntry);
            root.Sublinks.Add(customEntry);
            window.AllTreeViewNodesX.Add(root);
            window.CurrentView = PackageEditorWindow.CurrentViewMode.Tree;
            ((TreeView)window.FindName("LeftSide_TreeView")).Visibility = Visibility.Visible;
            FlushDispatcher();
            window.UpdateLayout();

            Button rootButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "EntryClassInfoButton" && ReferenceEquals(b.DataContext, root));
            Button delayButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "EntryClassInfoButton" && b.DataContext is TreeViewEntry tve && tve.Entry?.UIndex == delay.UIndex);
            Button meshButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "EntryClassInfoButton" && b.DataContext is TreeViewEntry tve && tve.Entry?.UIndex == mesh.UIndex);
            Button customButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "EntryClassInfoButton" && b.DataContext is TreeViewEntry tve && tve.Entry?.UIndex == customExport.UIndex);

            // Package file root header has no Entry, so its ? stays collapsed; every export/import class gets a visible ?
            Assert.AreEqual(Visibility.Collapsed, rootButton.Visibility);
            Assert.AreEqual(Visibility.Visible, delayButton.Visibility);
            Assert.AreEqual(Visibility.Visible, meshButton.Visibility);
            Assert.AreEqual(Visibility.Visible, customButton.Visibility);

            var popup = (Popup)window.FindName("SequenceObjectInfo_Popup");
            var content = (HelpInfoPopupContent)window.FindName("SequenceObjectInfo_Content");
            string tempNotesPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lex_seq_notes_{Guid.NewGuid():N}.json");
            UserHelpNotesStore.StorageFilePathOverride = tempNotesPath;
            UserHelpNotesStore.ReloadForTests();
            try
            {
                // Sequence object uses SequenceObjectHelp and seq:* note key
                delayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual("SeqAct_Delay_0", content.Title);
                StringAssert.Contains(content.LexNotes, "Duration");
                Assert.IsTrue(content.LexNotesTextBox.IsReadOnly);

                // Save a personal note on SeqAct_Delay and verify persistence
                content.UserNotesTextBox.Text = "Remember to set Duration > 0 for level load";
                content.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsFalse(popup.IsOpen);

                UserHelpNotesStore.ReloadForTests();
                delayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Remember to set Duration > 0 for level load", content.UserNotes);

                // Curated non-sequence class (StaticMesh)
                meshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual("MyMesh", content.Title);
                StringAssert.Contains(content.LexNotes, "3D");
                content.UserNotesTextBox.Text = "Check LODs in Meshplorer";
                content.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                UserHelpNotesStore.ReloadForTests();
                meshButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Check LODs in Meshplorer", content.UserNotes);

                // Synthesized fallback class (SFXCustomCrateActor)
                customButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(popup.IsOpen);
                Assert.AreEqual("CustomObj_0", content.Title);
                StringAssert.Contains(content.LexNotes, "Custom Crate Actor");
            }
            finally
            {
                UserHelpNotesStore.StorageFilePathOverride = null;
                UserHelpNotesStore.ReloadForTests();
                if (System.IO.File.Exists(tempNotesPath))
                {
                    System.IO.File.Delete(tempNotesPath);
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [STATestMethod]
    public void AssetDatabaseClassesTabShowsInfoButtonsForClassesAndProperties()
    {
        InitializeApplicationResources();
        string tempNotesPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"lex_adb_notes_{Guid.NewGuid():N}.json");
        UserHelpNotesStore.StorageFilePathOverride = tempNotesPath;
        UserHelpNotesStore.ReloadForTests();

        AssetDatabaseWindow window = null;
        try
        {
            window = new AssetDatabaseWindow();
            var loadHandler = (RoutedEventHandler)typeof(AssetDatabaseWindow)
                .GetMethod("AssetDB_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate(typeof(RoutedEventHandler), window);
            window.Loaded -= loadHandler;
            window.Left = -10000;
            window.Top = -10000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.CurrentGame = MEGame.LE3;

            var cameraRecord = new ClassRecord(
                "CameraActor",
                0,
                1,
                "Actor",
                [new PropertyRecord("FOVAngle", "FloatProperty")],
                []);
            var delayRecord = new ClassRecord(
                "SeqAct_Delay",
                0,
                2,
                "SeqAct_Latent",
                [],
                []);
            window.CurrentDataBase.ClassRecords.Add(cameraRecord);
            window.CurrentDataBase.ClassRecords.Add(delayRecord);
            ((TabControl)window.FindName("MainTabControl")).SelectedIndex = 1;
            window.SelectedClass = cameraRecord;

            window.Show();
            FlushDispatcher();
            window.UpdateLayout();

            var popup = (Popup)window.FindName("ClassInfo_Popup");
            var content = (HelpInfoPopupContent)window.FindName("ClassInfo_Content");
            Assert.IsNotNull(popup);
            Assert.IsNotNull(content);

            // Class record ? button
            Button cameraButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "ClassRecordInfoButton" && ReferenceEquals(b.Tag, cameraRecord));
            cameraButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(popup.IsOpen);
            Assert.AreEqual("CameraActor", content.Title);
            StringAssert.Contains(content.LexNotes, "camera");
            Assert.IsTrue(content.LexNotesTextBox.IsReadOnly);

            content.UserNotesTextBox.Text = "Great for cutscene framing";
            content.CloseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(popup.IsOpen);

            // Sequence class ? button uses shared seq:* key
            Button delayButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "ClassRecordInfoButton" && ReferenceEquals(b.Tag, delayRecord));
            delayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(popup.IsOpen);
            Assert.AreEqual("SeqAct_Delay", content.Title);
            StringAssert.Contains(content.LexNotes, "Duration");

            // Property record ? button inside the Classes tab
            Button fovPropButton = FindVisualDescendants<Button>(window)
                .Single(b => b.Name == "ClassPropertyInfoButton" && b.Tag is PropertyRecord pr && pr.Property == "FOVAngle");
            fovPropButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(popup.IsOpen);
            Assert.AreEqual("FOVAngle", content.Title);
            StringAssert.Contains(content.LexNotes, "field of view");

            // Reopening CameraActor reloads the persisted user note from disk
            UserHelpNotesStore.ReloadForTests();
            cameraButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("Great for cutscene framing", content.UserNotes);
        }
        finally
        {
            window?.Close();
            UserHelpNotesStore.StorageFilePathOverride = null;
            UserHelpNotesStore.ReloadForTests();
            if (System.IO.File.Exists(tempNotesPath))
            {
                System.IO.File.Delete(tempNotesPath);
            }
        }
    }

    [STATestMethod]
    public void AssetDatabaseMainTabControlFillsAvailableWidth()
    {
        InitializeApplicationResources();

        AssetDatabaseWindow window = null;
        try
        {
            window = new AssetDatabaseWindow();
            var loadHandler = (RoutedEventHandler)typeof(AssetDatabaseWindow)
                .GetMethod("AssetDB_Loaded", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate(typeof(RoutedEventHandler), window);
            window.Loaded -= loadHandler;
            window.Left = -10000;
            window.Top = -10000;
            window.Width = 1920;
            window.Height = 1000;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.CurrentGame = MEGame.LE3;

            var midDock = (FrameworkElement)window.FindName("MidDock");
            var tabControl = (TabControl)window.FindName("MainTabControl");
            Assert.IsNotNull(midDock);
            Assert.IsNotNull(tabControl);

            tabControl.SelectedIndex = 0; // Files tab
            window.Show();
            FlushDispatcher();
            window.UpdateLayout();

            Assert.IsTrue(midDock.ActualWidth > 1800, $"Expected wide MidDock, got {midDock.ActualWidth}");
            Assert.AreEqual(midDock.ActualWidth, tabControl.ActualWidth, 1.0,
                "MainTabControl must stretch to fill MidDock rather than leaving unused space on the right.");
        }
        finally
        {
            window?.Close();
        }
    }

    private static void ExpandAll(TreeViewEntry node)
    {
        node.IsExpanded = true;
        foreach (TreeViewEntry child in node.Sublinks)
        {
            ExpandAll(child);
        }
    }

    private static void InitializeApplicationResources()
    {
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
