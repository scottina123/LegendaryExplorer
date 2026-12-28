using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterGestureAnimationClearTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void ClearButtonClearsEachGestureAnimationPairToNone()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterGestureClearTest.pcc", MEGame.LE3);
        ExportEntry gestureTrack = CreateGestureTrackExport(package);

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        var window = new Window
        {
            Content = interpreter,
            Width = 1200,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            interpreter.LoadExport(gestureTrack);
            ExpandAll(interpreter.PropertyNodes[0]);
            FlushDispatcher();
            window.UpdateLayout();

            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry gesturesNode = root.ChildrenProperties.Single(n => n.Property?.Name.Name == "m_aGestures");
            UPropertyTreeViewEntry firstGesture = gesturesNode.ChildrenProperties[0];
            UPropertyTreeViewEntry secondGesture = gesturesNode.ChildrenProperties[1];

            // Verify Clear button appears right after Choose button for every animation pair with a Choose button.
            UPropertyTreeViewEntry startingPoseSetNode = root.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmStartingPoseSet");
            UPropertyTreeViewEntry startingPoseAnimNode = root.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmStartingPoseAnim");
            UPropertyTreeViewEntry poseSetNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmPoseSet");
            UPropertyTreeViewEntry poseAnimNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmPoseAnim");
            UPropertyTreeViewEntry gestureSetNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmGestureSet");
            UPropertyTreeViewEntry gestureAnimNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmGestureAnim");
            UPropertyTreeViewEntry transitionSetNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmTransitionSet");
            UPropertyTreeViewEntry transitionAnimNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmTransitionAnim");

            Button startingPoseClear = AssertClearButtonFollowsChooseButton(interpreter, startingPoseSetNode, "Choose starting pose animation...");
            Button poseClear = AssertClearButtonFollowsChooseButton(interpreter, poseSetNode, "Choose pose animation...");
            Button gestureClear = AssertClearButtonFollowsChooseButton(interpreter, gestureSetNode, "Choose gesture animation...");
            Button transitionClear = AssertClearButtonFollowsChooseButton(interpreter, transitionSetNode, "Choose transition animation...");

            // Clear StartingPose pair
            startingPoseClear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AssertPairCleared(gestureTrack.GetProperty<NameProperty>("nmStartingPoseSet"), gestureTrack.GetProperty<NameProperty>("nmStartingPoseAnim"), startingPoseSetNode, startingPoseAnimNode);

            // Clear Pose pair on first gesture (leaving second gesture untouched)
            poseClear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ArrayProperty<StructProperty> savedGestures = gestureTrack.GetProperty<ArrayProperty<StructProperty>>("m_aGestures");
            AssertPairCleared(savedGestures[0].GetProp<NameProperty>("nmPoseSet"), savedGestures[0].GetProp<NameProperty>("nmPoseAnim"), poseSetNode, poseAnimNode);
            Assert.AreEqual(new NameReference("OtherPoseSet"), savedGestures[1].GetProp<NameProperty>("nmPoseSet").Value);
            Assert.AreEqual(new NameReference("OtherPoseAnim"), savedGestures[1].GetProp<NameProperty>("nmPoseAnim").Value);

            // Clear Gesture pair on first gesture
            gestureClear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            savedGestures = gestureTrack.GetProperty<ArrayProperty<StructProperty>>("m_aGestures");
            AssertPairCleared(savedGestures[0].GetProp<NameProperty>("nmGestureSet"), savedGestures[0].GetProp<NameProperty>("nmGestureAnim"), gestureSetNode, gestureAnimNode);

            // Clear Transition pair when set is already None and only anim is non-None
            transitionClear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            savedGestures = gestureTrack.GetProperty<ArrayProperty<StructProperty>>("m_aGestures");
            AssertPairCleared(savedGestures[0].GetProp<NameProperty>("nmTransitionSet"), savedGestures[0].GetProp<NameProperty>("nmTransitionAnim"), transitionSetNode, transitionAnimNode);

            // Clicking Clear again when both are already None resets unconfirmed edits without rewriting export bytes
            byte[] dataBeforeNoOp = gestureTrack.Data.ToArray();
            gestureSetNode.InlineNameValue = "UnsavedDraft";
            gestureAnimNode.InlineNameIndexValue = "7";
            gestureClear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("None", gestureSetNode.InlineNameValue);
            Assert.AreEqual("0", gestureAnimNode.InlineNameIndexValue);
            CollectionAssert.AreEqual(dataBeforeNoOp, gestureTrack.Data.ToArray());

            // Second gesture still intact
            Assert.AreEqual(new NameReference("OtherGestureSet"), savedGestures[1].GetProp<NameProperty>("nmGestureSet").Value);
            Assert.AreEqual(new NameReference("OtherGestureAnim"), savedGestures[1].GetProp<NameProperty>("nmGestureAnim").Value);
            Assert.AreEqual("OtherGestureSet", secondGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmGestureSet").ParsedValue);
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void InfoButtonAppearsLeftOfEachGestureGroupAndShowsExplanationPopup()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterGestureInfoTest.pcc", MEGame.LE3);
        ExportEntry gestureTrack = CreateGestureTrackExport(package);

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        var window = new Window
        {
            Content = interpreter,
            Width = 1200,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            interpreter.LoadExport(gestureTrack);
            ExpandAll(interpreter.PropertyNodes[0]);
            FlushDispatcher();
            window.UpdateLayout();

            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry gesturesNode = root.ChildrenProperties.Single(n => n.Property?.Name.Name == "m_aGestures");
            UPropertyTreeViewEntry firstGesture = gesturesNode.ChildrenProperties[0];

            var expectedGroups = new (UPropertyTreeViewEntry Node, string Title, string Pair)[]
            {
                (root.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmStartingPoseSet"), "Starting Pose", "nmStartingPoseSet / nmStartingPoseAnim"),
                (firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmPoseSet"), "Pose", "nmPoseSet / nmPoseAnim"),
                (firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmGestureSet"), "Gesture", "nmGestureSet / nmGestureAnim"),
                (firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmTransitionSet"), "Transition", "nmTransitionSet / nmTransitionAnim")
            };

            var popup = (System.Windows.Controls.Primitives.Popup)interpreter.FindName("GestureGroupInfo_Popup");
            var titleBlock = (TextBlock)interpreter.FindName("GestureGroupInfo_TitleTextBlock");
            var pairBlock = (TextBlock)interpreter.FindName("GestureGroupInfo_PairTextBlock");
            var bodyBlock = (TextBlock)interpreter.FindName("GestureGroupInfo_BodyTextBlock");
            var closeButton = (Button)interpreter.FindName("GestureGroupInfo_CloseButton");
            Assert.IsNotNull(popup);
            Assert.IsNotNull(titleBlock);
            Assert.IsNotNull(pairBlock);
            Assert.IsNotNull(bodyBlock);
            Assert.IsNotNull(closeButton);

            foreach (var (node, expectedTitle, expectedPair) in expectedGroups)
            {
                Button infoButton = FindVisualDescendants<Button>(interpreter)
                    .Single(b => b.Name == "PropertyItem_GestureGroupInfoButton" && ReferenceEquals(b.Tag, node));

                Assert.AreEqual(Visibility.Visible, infoButton.Visibility);
                Assert.AreEqual("?", infoButton.Content);
                Assert.IsFalse(string.IsNullOrWhiteSpace(infoButton.ToolTip as string));

                // Must be inline to the left of the property offset and name
                Assert.IsInstanceOfType<Panel>(infoButton.Parent);
                var rowPanel = (Panel)infoButton.Parent;
                Assert.AreEqual(0, rowPanel.Children.IndexOf(infoButton));

                infoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsTrue(popup.IsOpen);
                Assert.AreSame(infoButton, popup.PlacementTarget);
                Assert.AreEqual(expectedTitle, titleBlock.Text);
                Assert.AreEqual(expectedPair, pairBlock.Text);
                Assert.IsFalse(string.IsNullOrWhiteSpace(bodyBlock.Text));
            }

            // Clicking the close button dismisses the popup
            closeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(popup.IsOpen);

            // Non-group anim properties keep their info button collapsed
            UPropertyTreeViewEntry gestureAnimNode = firstGesture.ChildrenProperties.Single(n => n.Property?.Name.Name == "nmGestureAnim");
            Button animInfoButton = FindVisualDescendants<Button>(interpreter)
                .Single(b => b.Name == "PropertyItem_GestureGroupInfoButton" && ReferenceEquals(b.Tag, gestureAnimNode));
            Assert.AreEqual(Visibility.Collapsed, animInfoButton.Visibility);
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void GestureGroupsAreDisplayedInChronologicalPlaybackOrder()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterGestureOrderTest.pcc", MEGame.LE3);
        ExportEntry gestureTrack = package.CreateExport("BioEvtSysTrackGesture_0", "BioEvtSysTrackGesture", indexed: false);
        var props = new PropertyCollection
        {
            new ArrayProperty<StructProperty>(
                [
                    new StructProperty("BioGestureData", false,
                        new ArrayProperty<IntProperty>("aChainedGestures"),
                        new NameProperty("PoseSetA", "nmPoseSet"),
                        new NameProperty("PoseAnimA", "nmPoseAnim"),
                        new NameProperty("GestureSetA", "nmGestureSet"),
                        new NameProperty("GestureAnimA", "nmGestureAnim"),
                        new NameProperty("TransSetA", "nmTransitionSet"),
                        new NameProperty("TransAnimA", "nmTransitionAnim"),
                        new FloatProperty(1.0f, "fPlayRate"))
                ],
                "m_aGestures")
        };
        gestureTrack.WriteProperties(props);

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        try
        {
            interpreter.LoadExport(gestureTrack);
            UPropertyTreeViewEntry gesturesNode = interpreter.PropertyNodes[0].ChildrenProperties
                .Single(n => n.Property?.Name.Name == "m_aGestures");
            UPropertyTreeViewEntry firstGesture = gesturesNode.ChildrenProperties[0];

            List<string> displayedPropertyNames = firstGesture.ChildrenProperties
                .Where(n => n.Property is not NoneProperty)
                .Select(n => n.Property.Name.Name)
                .ToList();

            CollectionAssert.AreEqual(
                new[]
                {
                    "aChainedGestures",
                    "nmTransitionSet",
                    "nmTransitionAnim",
                    "nmPoseSet",
                    "nmPoseAnim",
                    "nmGestureSet",
                    "nmGestureAnim",
                    "fPlayRate"
                },
                displayedPropertyNames);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    private static ExportEntry CreateGestureTrackExport(IMEPackage package)
    {
        ExportEntry export = package.CreateExport("BioEvtSysTrackGesture_0", "BioEvtSysTrackGesture", indexed: false);
        var props = new PropertyCollection
        {
            new NameProperty("HMM_DL_StandingDefault", "nmStartingPoseSet"),
            new NameProperty("Idle_01", "nmStartingPoseAnim"),
            new ArrayProperty<StructProperty>(
                [
                    new StructProperty("BioGestureData", false,
                        new NameProperty("PoseSetA", "nmPoseSet"),
                        new NameProperty("PoseAnimA", "nmPoseAnim"),
                        new NameProperty(new NameReference("HMM_FC_MotionLibrary2", 2), "nmGestureSet"),
                        new NameProperty("MoLib_SarenDead", "nmGestureAnim"),
                        new NameProperty("None", "nmTransitionSet"),
                        new NameProperty("TransAnimOnly", "nmTransitionAnim")),
                    new StructProperty("BioGestureData", false,
                        new NameProperty("OtherPoseSet", "nmPoseSet"),
                        new NameProperty("OtherPoseAnim", "nmPoseAnim"),
                        new NameProperty("OtherGestureSet", "nmGestureSet"),
                        new NameProperty("OtherGestureAnim", "nmGestureAnim"),
                        new NameProperty("OtherTransSet", "nmTransitionSet"),
                        new NameProperty("OtherTransAnim", "nmTransitionAnim"))
                ],
                "m_aGestures")
        };
        export.WriteProperties(props);
        return export;
    }

    private static Button AssertClearButtonFollowsChooseButton(
        InterpreterExportLoader interpreter,
        UPropertyTreeViewEntry setNode,
        string expectedChooseContent)
    {
        Button chooseButton = FindVisualDescendants<Button>(interpreter)
            .Single(b => Equals(b.Content, expectedChooseContent) && ReferenceEquals(b.Tag, setNode));
        Button clearButton = FindVisualDescendants<Button>(interpreter)
            .Single(b => Equals(b.Content, "Clear") && ReferenceEquals(b.Tag, setNode));

        Assert.AreEqual(Visibility.Visible, chooseButton.Visibility);
        Assert.AreEqual(Visibility.Visible, clearButton.Visibility);
        Assert.IsInstanceOfType<Panel>(chooseButton.Parent);
        var panel = (Panel)chooseButton.Parent;
        Assert.AreSame(panel, clearButton.Parent);
        Assert.AreEqual(panel.Children.IndexOf(chooseButton) + 1, panel.Children.IndexOf(clearButton));
        return clearButton;
    }

    private static void AssertPairCleared(
        NameProperty savedSet,
        NameProperty savedAnim,
        UPropertyTreeViewEntry setNode,
        UPropertyTreeViewEntry animNode)
    {
        Assert.AreEqual(NameReference.None, savedSet.Value);
        Assert.AreEqual(NameReference.None, savedAnim.Value);
        Assert.AreEqual("None", setNode.InlineNameValue);
        Assert.AreEqual("0", setNode.InlineNameIndexValue);
        Assert.AreEqual("None", setNode.ParsedValue);
        Assert.AreEqual("None", animNode.InlineNameValue);
        Assert.AreEqual("0", animNode.InlineNameIndexValue);
        Assert.AreEqual("None", animNode.ParsedValue);
    }

    private static void ExpandAll(UPropertyTreeViewEntry node)
    {
        node.IsExpanded = true;
        foreach (UPropertyTreeViewEntry child in node.ChildrenProperties)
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
