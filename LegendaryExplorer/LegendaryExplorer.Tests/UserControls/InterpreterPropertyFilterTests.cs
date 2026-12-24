using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterPropertyFilterTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void FilterMatchesActorTagValueAndHidesUnrelatedProperties()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterFilterTagTest.pcc", MEGame.LE3);
        ExportEntry actor = package.CreateExport("SFXActor_0", "Actor", indexed: false);
        actor.WriteProperty(new NameProperty("global_miranda", "Tag"));
        actor.WriteProperty(new FloatProperty(0.25f, "DrawScale"));
        actor.WriteProperty(new BoolProperty(true, "bHidden"));

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(actor);
            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry tagNode = FindChild(root, "Tag");
            UPropertyTreeViewEntry scaleNode = FindChild(root, "DrawScale");
            UPropertyTreeViewEntry hiddenNode = FindChild(root, "bHidden");

            interpreter.PropertyFilterText = "global_mirand";

            Assert.IsTrue(root.IsVisible);
            Assert.IsTrue(tagNode.IsVisible);
            Assert.IsFalse(scaleNode.IsVisible);
            Assert.IsFalse(hiddenNode.IsVisible);
            Assert.AreEqual("1 match", interpreter.PropertyFilterStatusText);

            interpreter.PropertyFilterText = "Tag global_mirand";
            Assert.IsTrue(tagNode.IsVisible);
            Assert.IsFalse(scaleNode.IsVisible);

            interpreter.PropertyFilterText = "";
            Assert.IsTrue(tagNode.IsVisible);
            Assert.IsTrue(scaleNode.IsVisible);
            Assert.IsTrue(hiddenNode.IsVisible);
            Assert.AreEqual("", interpreter.PropertyFilterStatusText);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void FilterMatchesNestedStructAndArrayValuesAndAutoExpandsAncestors()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterFilterNestedTest.pcc", MEGame.LE3);
        ExportEntry targetExport = package.CreateExport("Miranda_TargetMesh", "StaticMesh", indexed: false);
        ExportEntry export = package.CreateExport("FilterNestedActor", "BioAnimNodeBlendByIncline", indexed: false);
        export.WriteProperty(new FloatProperty(0.2f, "BlendDuration"));

        var child0 = new StructProperty("AnimBlendChild", new PropertyCollection
        {
            new NameProperty("global_miranda_idle", "Name"),
            new FloatProperty(1.0f, "Weight"),
            new ObjectProperty(targetExport.UIndex, "Anim")
        });
        var child1 = new StructProperty("AnimBlendChild", new PropertyCollection
        {
            new NameProperty("combat_idle", "Name"),
            new FloatProperty(0.5f, "Weight")
        });
        export.WriteProperty(new ArrayProperty<StructProperty>([child0, child1], "Children"));

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(export);
            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry blendDurationNode = FindChild(root, "BlendDuration");
            UPropertyTreeViewEntry childrenArrayNode = FindChild(root, "Children");
            UPropertyTreeViewEntry item0Node = childrenArrayNode.ChildrenProperties[0];
            UPropertyTreeViewEntry item1Node = childrenArrayNode.ChildrenProperties[1];
            UPropertyTreeViewEntry item0NameNode = FindChild(item0Node, "Name");
            UPropertyTreeViewEntry item0WeightNode = FindChild(item0Node, "Weight");
            UPropertyTreeViewEntry item0AnimNode = FindChild(item0Node, "Anim");

            Assert.IsFalse(childrenArrayNode.IsExpanded);
            Assert.IsFalse(item0Node.IsExpanded);

            // Search for a NameProperty value nested inside an array of structs
            interpreter.PropertyFilterText = "global_mirand";

            Assert.IsFalse(blendDurationNode.IsVisible);
            Assert.IsTrue(childrenArrayNode.IsVisible);
            Assert.IsTrue(childrenArrayNode.IsExpanded);
            Assert.IsTrue(item0Node.IsVisible);
            Assert.IsTrue(item0Node.IsExpanded);
            Assert.IsTrue(item0NameNode.IsVisible);
            Assert.IsFalse(item0WeightNode.IsVisible);
            Assert.IsFalse(item0AnimNode.IsVisible);
            Assert.IsFalse(item1Node.IsVisible);

            // Search for an ObjectProperty target export name nested inside the array of structs
            interpreter.PropertyFilterText = "Miranda_TargetMesh";

            Assert.IsTrue(childrenArrayNode.IsVisible);
            Assert.IsTrue(childrenArrayNode.IsExpanded);
            Assert.IsTrue(item0Node.IsVisible);
            Assert.IsTrue(item0Node.IsExpanded);
            Assert.IsTrue(item0AnimNode.IsVisible);
            Assert.IsFalse(item0NameNode.IsVisible);
            Assert.IsFalse(item1Node.IsVisible);

            // Clearing the filter restores visibility and pre-filter collapsed state
            interpreter.PropertyFilterText = "";

            Assert.IsTrue(blendDurationNode.IsVisible);
            Assert.IsTrue(item1Node.IsVisible);
            Assert.IsTrue(item0WeightNode.IsVisible);
            Assert.IsFalse(childrenArrayNode.IsExpanded);
            Assert.IsFalse(item0Node.IsExpanded);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void FilterMatchingContainerNameKeepsItsChildrenInspectable()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterFilterContainerTest.pcc", MEGame.LE3);
        ExportEntry actor = package.CreateExport("SFXActor_Loc", "Actor", indexed: false);
        actor.WriteProperty(new StructProperty("Vector", new PropertyCollection
        {
            new FloatProperty(10f, "X"),
            new FloatProperty(20f, "Y"),
            new FloatProperty(30f, "Z")
        }, "Location", isImmutable: true));
        actor.WriteProperty(new NameProperty("global_garrus", "Tag"));

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(actor);
            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry locationNode = FindChild(root, "Location");
            UPropertyTreeViewEntry tagNode = FindChild(root, "Tag");

            interpreter.PropertyFilterText = "Location";

            Assert.IsTrue(locationNode.IsVisible);
            Assert.IsFalse(tagNode.IsVisible);
            Assert.IsFalse(locationNode.IsExpanded, "Matching container name alone should not force-expand the container.");
            Assert.IsTrue(locationNode.ChildrenProperties.All(child => child.IsVisible), "All children of a directly matched container must remain visible when expanded.");
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void FilterMatchesLinkedTrackColumnsAndPreservesMergeHiddenRoots()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterFilterMergedTrackTest.pcc", MEGame.LE3);
        ExportEntry track = package.CreateExport("InterpTrackMove_0", "InterpTrackMove", indexed: false);

        var posTrack = new StructProperty("InterpCurveVector", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([
                new StructProperty("InterpCurvePointVector", new PropertyCollection
                {
                    new FloatProperty(1.5f, "InVal")
                })
            ], "Points")
        }, "PosTrack");
        var eulerTrack = new StructProperty("InterpCurveVector", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([
                new StructProperty("InterpCurvePointVector", new PropertyCollection
                {
                    new FloatProperty(2.5f, "InVal")
                })
            ], "Points")
        }, "EulerTrack");
        var lookupTrack = new StructProperty("InterpLookupTrack", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([
                new StructProperty("InterpLookupPoint", new PropertyCollection
                {
                    new NameProperty("global_miranda", "GroupName")
                })
            ], "Points")
        }, "LookupTrack");

        track.WriteProperty(posTrack);
        track.WriteProperty(eulerTrack);
        track.WriteProperty(lookupTrack);

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(track);
            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry posNode = FindChild(root, "PosTrack");
            UPropertyTreeViewEntry eulerNode = FindChild(root, "EulerTrack");
            UPropertyTreeViewEntry lookupNode = FindChild(root, "LookupTrack");

            Assert.IsFalse(eulerNode.IsVisible);
            Assert.IsFalse(lookupNode.IsVisible);
            Assert.AreSame(lookupNode, posNode.SecondLinkedNode);

            interpreter.PropertyFilterText = "global_mirand";

            Assert.IsTrue(posNode.IsVisible);
            Assert.IsTrue(posNode.IsExpanded);
            Assert.IsFalse(eulerNode.IsVisible);
            Assert.IsFalse(lookupNode.IsVisible);

            UPropertyTreeViewEntry pointsNode = FindChild(posNode, "Points");
            UPropertyTreeViewEntry point0Node = pointsNode.ChildrenProperties[0];
            UPropertyTreeViewEntry linkedFieldRow = point0Node.ChildrenProperties[0];
            Assert.IsTrue(pointsNode.IsVisible && pointsNode.IsExpanded);
            Assert.IsTrue(point0Node.IsVisible && point0Node.IsExpanded);
            Assert.IsTrue(linkedFieldRow.IsVisible);

            interpreter.PropertyFilterText = "";

            Assert.IsTrue(posNode.IsVisible);
            Assert.IsFalse(eulerNode.IsVisible, "Clearing filter must not unhide merge-hidden EulerTrack.");
            Assert.IsFalse(lookupNode.IsVisible, "Clearing filter must not unhide merge-hidden LookupTrack.");
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void SearchBarUiClearsOnButtonClickAndEscapeAndPersistsAcrossExportSwitches()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterFilterUiTest.pcc", MEGame.LE3);
        ExportEntry actor1 = package.CreateExport("Actor_1", "Actor", indexed: false);
        actor1.WriteProperty(new NameProperty("global_miranda", "Tag"));
        actor1.WriteProperty(new StrProperty("Hello", "ObjComment"));

        ExportEntry actor2 = package.CreateExport("Actor_2", "Actor", indexed: false);
        actor2.WriteProperty(new NameProperty("global_miranda", "Tag"));
        actor2.WriteProperty(new FloatProperty(42f, "DrawScale"));

        var interpreter = new InterpreterExportLoader();
        var window = new Window
        {
            Content = interpreter,
            Width = 1000,
            Height = 700,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None
        };

        try
        {
            window.Show();
            interpreter.LoadExport(actor1);
            FlushDispatcher();
            window.UpdateLayout();

            var searchBox = (WatermarkTextBox)interpreter.FindName("PropertyFilter_TextBox");
            var clearButton = (Button)interpreter.FindName("ClearPropertyFilter_Button");
            Assert.IsNotNull(searchBox);
            Assert.IsNotNull(clearButton);
            Assert.AreEqual(Visibility.Collapsed, clearButton.Visibility);

            searchBox.Text = "global_mirand";
            FlushDispatcher();

            Assert.AreEqual(Visibility.Visible, clearButton.Visibility);
            Assert.IsTrue(FindChild(interpreter.PropertyNodes[0], "Tag").IsVisible);
            Assert.IsFalse(FindChild(interpreter.PropertyNodes[0], "ObjComment").IsVisible);

            // Switching exports re-applies the active filter
            interpreter.LoadExport(actor2);
            FlushDispatcher();
            Assert.AreEqual("global_mirand", interpreter.PropertyFilterText);
            Assert.IsTrue(FindChild(interpreter.PropertyNodes[0], "Tag").IsVisible);
            Assert.IsFalse(FindChild(interpreter.PropertyNodes[0], "DrawScale").IsVisible);

            // Clear button clears the filter
            clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FlushDispatcher();
            Assert.AreEqual("", interpreter.PropertyFilterText);
            Assert.AreEqual(Visibility.Collapsed, clearButton.Visibility);
            Assert.IsTrue(FindChild(interpreter.PropertyNodes[0], "DrawScale").IsVisible);

            // Escape clears the filter
            searchBox.Text = "DrawScale";
            FlushDispatcher();
            Assert.IsFalse(FindChild(interpreter.PropertyNodes[0], "Tag").IsVisible);
            var escArgs = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(searchBox), 0, Key.Escape)
            {
                RoutedEvent = UIElement.KeyDownEvent
            };
            searchBox.RaiseEvent(escArgs);
            FlushDispatcher();
            Assert.AreEqual("", interpreter.PropertyFilterText);
            Assert.IsTrue(FindChild(interpreter.PropertyNodes[0], "Tag").IsVisible);

            // UnloadExport clears active filter
            searchBox.Text = "DrawScale";
            FlushDispatcher();
            interpreter.UnloadExport();
            Assert.AreEqual("", interpreter.PropertyFilterText);
            Assert.AreEqual("", interpreter.PropertyFilterStatusText);
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    private static UPropertyTreeViewEntry FindChild(UPropertyTreeViewEntry parent, string propertyName) =>
        parent.ChildrenProperties.Single(node => node.Property?.Name.Name == propertyName);

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
