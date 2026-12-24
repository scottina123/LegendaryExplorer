using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterAdversarialFixesTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void CopiedPropertyPackageIsSharedAcrossInstancesPreventingCrossPackagePaste()
    {
        using IMEPackage pkgA = MEPackageHandler.CreateMemoryEmptyPackage("CopyPkgA.pcc", MEGame.LE3);
        using IMEPackage pkgB = MEPackageHandler.CreateMemoryEmptyPackage("CopyPkgB.pcc", MEGame.LE3);
        ExportEntry expA1 = pkgA.CreateExport("ActorA1", "Actor", indexed: false);
        ExportEntry expA2 = pkgA.CreateExport("ActorA2", "Actor", indexed: false);
        ExportEntry expB1 = pkgB.CreateExport("ActorB1", "Actor", indexed: false);
        expA1.WriteProperty(new FloatProperty(1.5f, "DrawScale"));
        expB1.WriteProperty(new FloatProperty(9.5f, "DrawScale"));

        var windowA1 = new InterpreterExportLoader();
        var windowA2 = new InterpreterExportLoader();
        var windowB = new InterpreterExportLoader();
        try
        {
            windowA1.LoadExport(expA1);
            windowA2.LoadExport(expA2);
            windowB.LoadExport(expB1);

            // Copy from Window A1 (Package A) -> Window A2 (same Package A) can paste
            UPropertyTreeViewEntry scaleA = FindChild(windowA1.PropertyNodes[0], "DrawScale");
            scaleA.IsSelected = true;
            windowA1.SelectedItem = scaleA;
            windowA1.TreeSelectedItem = scaleA;
            windowA1.CopyPropertyCommand.Execute(null);
            Assert.IsTrue(windowA2.PastePropertyCommand.CanExecute(null));
            Assert.IsFalse(windowB.PastePropertyCommand.CanExecute(null));

            // Now copy from Window B (Package B) -> Window A1 must NOT be able to paste Package B's property!
            UPropertyTreeViewEntry scaleB = FindChild(windowB.PropertyNodes[0], "DrawScale");
            scaleB.IsSelected = true;
            windowB.SelectedItem = scaleB;
            windowB.TreeSelectedItem = scaleB;
            windowB.CopyPropertyCommand.Execute(null);
            Assert.IsFalse(windowA1.PastePropertyCommand.CanExecute(null));
            Assert.IsFalse(windowA2.PastePropertyCommand.CanExecute(null));
        }
        finally
        {
            windowA1.Dispose();
            windowA2.Dispose();
            windowB.Dispose();
        }
    }

    [STATestMethod]
    public void HexboxByteProviderChangedSetsHasUnsavedChangesAfterLoadExportAndResetsOnSave()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("HexUnsavedTest.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("HexActor", "Actor", indexed: false);
        export.WriteProperty(new IntProperty(42, "NetPriority"));

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(export);
            Assert.IsFalse(interpreter.HasUnsavedChanges);

            var hexbox = (HexBoxWPF)interpreter.FindName("Interpreter_Hexbox");
            var provider = (ReadOptimizedByteProvider)hexbox.ByteProvider;
            Assert.IsNotNull(provider);

            byte originalByte = provider.ReadByte(0);
            provider.WriteByte(0, (byte)(originalByte ^ 0xFF));
            Assert.IsTrue(interpreter.HasUnsavedChanges);

            interpreter.SaveHexChangesCommand.Execute(null);
            Assert.IsFalse(interpreter.HasUnsavedChanges);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void InlineNameChoicesIsNullForNonNameNodesAndSharedAcrossNameNodes()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SharedNameChoicesTest.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("NameActor", "Actor", indexed: false);
        export.WriteProperty(new NameProperty("global_miranda", "Tag"));
        export.WriteProperty(new NameProperty("StateA", "InitialState"));
        export.WriteProperty(new IntProperty(5, "NetPriority"));
        export.WriteProperty(new FloatProperty(1.0f, "DrawScale"));

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(export);
            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry tagNode = FindChild(root, "Tag");
            UPropertyTreeViewEntry stateNode = FindChild(root, "InitialState");
            UPropertyTreeViewEntry intNode = FindChild(root, "NetPriority");
            UPropertyTreeViewEntry floatNode = FindChild(root, "DrawScale");

            Assert.IsNull(intNode.InlineNameChoices);
            Assert.IsNull(floatNode.InlineNameChoices);
            Assert.IsNotNull(tagNode.InlineNameChoices);
            Assert.AreSame(tagNode.InlineNameChoices, stateNode.InlineNameChoices);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void SparseStructsAndIncompleteColorStructDoNotThrowDuringScan()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SparseStructTest.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("SparseActor", "Actor", indexed: false);
        export.WriteProperty(new StructProperty("TimelineEffect", new PropertyCollection(), "Effect0"));
        export.WriteProperty(new StructProperty("PowerLevelUp", new PropertyCollection(), "Power0"));
        export.WriteProperty(new StructProperty("FilterLimit", new PropertyCollection(), "Limit0"));

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(export);
            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            Assert.IsFalse(root.ChildrenProperties.Any(n => n.DisplayName.StartsWith("PARSE ERROR:", StringComparison.Ordinal)),
                "Sparse structs must not crash StartScanCore with PARSE ERROR.");

            var incompleteColorNode = new UPropertyTreeViewEntry(new StructProperty("Color", new PropertyCollection(), "IncompleteColor"));
            Assert.IsNull(incompleteColorNode.ColorStructCode);
            incompleteColorNode.ColorStructCode = "not-a-color";
            Assert.IsNull(incompleteColorNode.ColorStructCode);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void UnknownEnumSelectionDoesNotThrowNullReferenceException()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("UnknownEnumTest.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("EnumActor", "Actor", indexed: false);
        export.WriteProperty(new EnumProperty(new NameReference("ECustom_Val"), new NameReference("ECustomUnknownEnum"), MEGame.LE3, "CustomEnumProp"));

        var interpreter = new InterpreterExportLoader();
        var window = new Window
        {
            Content = interpreter,
            Width = 900,
            Height = 600,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None
        };
        try
        {
            window.Show();
            interpreter.LoadExport(export);
            FlushDispatcher();

            UPropertyTreeViewEntry enumNode = FindChild(interpreter.PropertyNodes[0], "CustomEnumProp");
            enumNode.IsSelected = true;
            FlushDispatcher();

            Assert.AreSame(enumNode, interpreter.SelectedItem);
            var setButton = (Button)interpreter.FindName("Set_Button");
            setButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FlushDispatcher();
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    [TestMethod]
    public void TryParseFiniteFloatParsesDotDecimalUnderCommaLocaleAndRejectsNonFinite()
    {
        CultureInfo previousCulture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.IsTrue(InterpreterExportLoader.TryParseFiniteFloat("0.5", out float dotValue));
            Assert.AreEqual(0.5f, dotValue, 0.0001f);

            Assert.IsTrue(InterpreterExportLoader.TryParseFiniteFloat("0,5", out float commaValue));
            Assert.AreEqual(0.5f, commaValue, 0.0001f);

            Assert.IsFalse(InterpreterExportLoader.TryParseFiniteFloat("NaN", out _));
            Assert.IsFalse(InterpreterExportLoader.TryParseFiniteFloat("Infinity", out _));
            Assert.IsFalse(InterpreterExportLoader.TryParseFiniteFloat("-Infinity", out _));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previousCulture;
        }
    }

    [STATestMethod]
    public void UnequalSyncedInterpTrackMoveArraysAddAndMoveWithoutCrashing()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SyncedMoveBoundsTest.pcc", MEGame.LE3);
        ExportEntry track = package.CreateExport("InterpTrackMove_0", "InterpTrackMove", indexed: false);
        StructProperty MakePoint(float? inVal)
        {
            PropertyCollection props = GlobalUnrealObjectInfo.getDefaultStructValue(MEGame.LE3, "InterpCurvePointVector", true, package);
            if (inVal.HasValue)
            {
                props.AddOrReplaceProp(new FloatProperty(inVal.Value, "InVal"));
            }
            else
            {
                props.RemoveNamedProperty("InVal");
            }
            return new StructProperty("InterpCurvePointVector", props);
        }

        track.WriteProperty(new StructProperty("InterpCurveVector", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([MakePoint(null), MakePoint(2.0f)], "Points")
        }, "PosTrack"));
        track.WriteProperty(new StructProperty("InterpCurveVector", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([MakePoint(null), MakePoint(2.0f)], "Points")
        }, "EulerTrack"));
        // LookupTrack intentionally has 0 points while PosTrack/EulerTrack have 2
        track.WriteProperty(new StructProperty("InterpLookupTrack", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([], "Points")
        }, "LookupTrack"));

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        try
        {
            interpreter.LoadExport(track);
            UPropertyTreeViewEntry posPoints = FindChild(FindChild(interpreter.PropertyNodes[0], "PosTrack"), "Points");

            // Add element to PosTrack.Points when LookupTrack.Points is shorter (0 < 2)
            interpreter.SelectedItem = posPoints;
            interpreter.AddArrayElementCommand.Execute(null);

            var reloadedPosPoints = track.GetProperty<StructProperty>("PosTrack").GetProp<ArrayProperty<StructProperty>>("Points");
            var reloadedLookupPoints = track.GetProperty<StructProperty>("LookupTrack").GetProp<ArrayProperty<StructProperty>>("Points");
            Assert.AreEqual(3, reloadedPosPoints.Count);
            Assert.AreEqual(1, reloadedLookupPoints.Count);

            // Move PosTrack.Points[2] up to index 1 while LookupTrack.Points only has 1 element
            posPoints = FindChild(FindChild(interpreter.PropertyNodes[0], "PosTrack"), "Points");
            interpreter.SelectedItem = posPoints.ChildrenProperties[2];
            interpreter.MoveArrayElementUpCommand.Execute(null);

            Assert.AreEqual(3, track.GetProperty<StructProperty>("PosTrack").GetProp<ArrayProperty<StructProperty>>("Points").Count);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void FilterHidingSelectedItemClearsSelectionAndAddingArrayElementUnderFilterRevealsIt()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("FilterSelectionAddTest.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("FilterArrayActor", "SFXSeqVar_Hench", indexed: false);
        export.WriteProperty(new NameProperty("global_miranda", "Tag"));
        export.WriteProperty(new ArrayProperty<NameProperty>([new NameProperty("hench_garrus")], "m_aRealPriorities"));

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        try
        {
            interpreter.LoadExport(export);
            UPropertyTreeViewEntry tagNode = FindChild(interpreter.PropertyNodes[0], "Tag");
            interpreter.SelectedItem = tagNode;
            interpreter.TreeSelectedItem = tagNode;
            tagNode.IsSelected = true;

            // Filtering for something that hides Tag clears selection so toolbar cannot act on hidden Tag
            interpreter.PropertyFilterText = "hench_garrus";
            Assert.IsFalse(tagNode.IsVisible);
            Assert.IsNull(interpreter.SelectedItem);
            Assert.IsNull(interpreter.TreeSelectedItem);

            // Adding an element to m_aRealPriorities while filtered reveals and selects the new element
            UPropertyTreeViewEntry arrayNode = FindChild(interpreter.PropertyNodes[0], "m_aRealPriorities");
            interpreter.SelectedItem = arrayNode;
            interpreter.AddArrayElementCommand.Execute(null);

            UPropertyTreeViewEntry reloadedArray = FindChild(interpreter.PropertyNodes[0], "m_aRealPriorities");
            Assert.AreEqual(2, reloadedArray.ChildrenProperties.Count);
            UPropertyTreeViewEntry addedItem = reloadedArray.ChildrenProperties[1];
            Assert.IsTrue(addedItem.IsVisible, "Newly added array element should be revealed even when a filter is active.");
            Assert.AreSame(addedItem, interpreter.SelectedItem);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void LinkedNodeSelfAssignmentPreservesPropertyChangedForwarding()
    {
        var primary = new UPropertyTreeViewEntry();
        var linked = new UPropertyTreeViewEntry { ParsedValue = "Before" };

        primary.LinkedNode = linked;
        primary.LinkedNode = linked; // self-assignment must not detach handler

        bool notified = false;
        primary.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(UPropertyTreeViewEntry.LinkedParsedValue))
            {
                notified = true;
            }
        };

        linked.ParsedValue = "After";
        Assert.IsTrue(notified);
        Assert.AreEqual("After", primary.LinkedParsedValue);
    }

    [STATestMethod]
    public void ClassExportDisablesAddPropertyCopyAllAndSortChildren()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ClassExportSafetyTest.pcc", MEGame.LE3);
        ExportEntry normalExport = package.CreateExport("NormalActor", "Actor", indexed: false);
        normalExport.WriteProperty(new FloatProperty(1.0f, "DrawScale"));
        ExportEntry classExport = package.CreateExport("MyClass", "Class", indexed: false);

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(normalExport);
            Assert.IsTrue(interpreter.AddPropertyCommand.CanExecute(null));
            Assert.IsTrue(interpreter.CopyAllPropertiesCommand.CanExecute(null));

            interpreter.LoadExport(classExport);
            interpreter.SelectedItem = interpreter.PropertyNodes[0];
            Assert.IsFalse(interpreter.AddPropertyCommand.CanExecute(null));
            Assert.IsFalse(interpreter.CopyAllPropertiesCommand.CanExecute(null));
            Assert.IsFalse(interpreter.SortChildrenCommand.CanExecute(null));
            Assert.IsFalse(interpreter.CopyPropNameCommand.CanExecute(null));
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    private static UPropertyTreeViewEntry FindChild(UPropertyTreeViewEntry parent, string propertyName) =>
        parent.ChildrenProperties.Single(node => node.Property?.Name.Name == propertyName);

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
