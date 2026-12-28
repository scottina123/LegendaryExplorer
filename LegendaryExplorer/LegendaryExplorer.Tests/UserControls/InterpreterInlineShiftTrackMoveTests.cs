using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using InterpCurvePointVector = LegendaryExplorerCore.Unreal.BinaryConverters.InterpCurvePoint<System.Numerics.Vector3>;
using InterpCurveVector = LegendaryExplorerCore.Unreal.BinaryConverters.InterpCurve<System.Numerics.Vector3>;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterInlineShiftTrackMoveTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void ShiftButtonAppearsInlineOnInterpTrackMoveStructRowOnly()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterInlineShiftMoveTest.pcc", MEGame.LE3);

        ExportEntry moveTrack = package.CreateExport("InterpTrackMove_0", "InterpTrackMove", indexed: false);
        MatineeHelper.AddDefaultPropertiesToTrack(moveTrack);

        ExportEntry vectorTrack = package.CreateExport("InterpTrackVectorProp_0", "InterpTrackVectorProp", indexed: false);
        MatineeHelper.AddDefaultPropertiesToTrack(vectorTrack);

        ExportEntry defaultMoveTrack = package.CreateExport("Default__InterpTrackMove", "InterpTrackMove", indexed: false);
        defaultMoveTrack.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        MatineeHelper.AddDefaultPropertiesToTrack(defaultMoveTrack);

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        var window = new Window
        {
            Content = interpreter,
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

            interpreter.LoadExport(moveTrack);
            UPropertyTreeViewEntry posTrackNode = interpreter.PropertyNodes[0].ChildrenProperties
                .Single(node => node.Property?.Name.Name == "PosTrack");
            interpreter.PropertyNodes[0].IsExpanded = true;
            FlushDispatcher();
            window.UpdateLayout();

            Assert.IsTrue(posTrackNode.ShowShiftInterpTrackMoveButton);
            Button[] visibleShiftButtons = FindVisualDescendants<Button>(interpreter)
                .Where(button => button.Name == "PropertyItem_ShiftInterpTrackMoveButton" && button.IsVisible)
                .ToArray();
            Assert.AreEqual(1, visibleShiftButtons.Length, "Expected exactly one visible inline Shift button on the merged InterpTrackMove struct row.");
            Assert.AreSame(posTrackNode, visibleShiftButtons[0].Tag);

            interpreter.LoadExport(vectorTrack);
            interpreter.PropertyNodes[0].IsExpanded = true;
            FlushDispatcher();
            window.UpdateLayout();

            Assert.IsFalse(interpreter.PropertyNodes[0].ChildrenProperties.Any(node => node.ShowShiftInterpTrackMoveButton));
            Assert.IsFalse(FindVisualDescendants<Button>(interpreter)
                .Any(button => button.Name == "PropertyItem_ShiftInterpTrackMoveButton" && button.IsVisible));

            interpreter.LoadExport(defaultMoveTrack);
            interpreter.PropertyNodes[0].IsExpanded = true;
            FlushDispatcher();
            window.UpdateLayout();

            Assert.IsFalse(interpreter.PropertyNodes[0].ChildrenProperties.Any(node => node.ShowShiftInterpTrackMoveButton));
            Assert.IsFalse(FindVisualDescendants<Button>(interpreter)
                .Any(button => button.Name == "PropertyItem_ShiftInterpTrackMoveButton" && button.IsVisible));
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void ShiftButtonFallsBackToEulerTrackWhenPosTrackIsAbsent()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterInlineShiftMoveFallbackTest.pcc", MEGame.LE3);

        ExportEntry moveTrack = package.CreateExport("InterpTrackMove_NoPos", "InterpTrackMove", indexed: false);
        var eulerTrack = new InterpCurveVector();
        eulerTrack.Points.Add(new InterpCurvePointVector(1.0f, new Vector3(1, 2, 3), Vector3.Zero, Vector3.Zero, EInterpCurveMode.CIM_Constant));
        moveTrack.WriteProperty(eulerTrack.ToStructProperty(package.Game, "EulerTrack"));

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        var window = new Window
        {
            Content = interpreter,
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
            interpreter.LoadExport(moveTrack);
            UPropertyTreeViewEntry eulerNode = interpreter.PropertyNodes[0].ChildrenProperties
                .Single(node => node.Property?.Name.Name == "EulerTrack");
            interpreter.PropertyNodes[0].IsExpanded = true;
            FlushDispatcher();
            window.UpdateLayout();

            Assert.IsTrue(eulerNode.ShowShiftInterpTrackMoveButton);
            Button shiftButton = FindVisualDescendants<Button>(interpreter)
                .Single(button => button.Name == "PropertyItem_ShiftInterpTrackMoveButton" && button.IsVisible);
            Assert.AreSame(eulerNode, shiftButton.Tag);
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    [TestMethod]
    public void ShiftInterpTrackMoveHandlesMissingPosTrackSafely()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ShiftMoveNoPosTest.pcc", MEGame.LE3);
        ExportEntry moveTrack = package.CreateExport("InterpTrackMove_NoPos", "InterpTrackMove", indexed: false);
        var eulerTrack = new InterpCurveVector();
        eulerTrack.Points.Add(new InterpCurvePointVector(1.5f, new Vector3(10, 20, 30), Vector3.Zero, Vector3.Zero, EInterpCurveMode.CIM_Constant));
        moveTrack.WriteProperty(eulerTrack.ToStructProperty(package.Game, "EulerTrack"));

        PackageEditorExperimentsM.ShiftInterpTrackMove(moveTrack, new ShiftInterpTrackParameters
        {
            OffsetX = 5,
            Roll = 1,
            Pitch = 2,
            Yaw = 3,
            TimeOffset = 0.5f
        });

        StructProperty shiftedEuler = moveTrack.GetProperty<StructProperty>("EulerTrack");
        StructProperty point = shiftedEuler.GetProp<ArrayProperty<StructProperty>>("Points")[0];
        StructProperty outVal = point.GetProp<StructProperty>("OutVal");
        Assert.AreEqual(2.0f, point.GetProp<FloatProperty>("InVal").Value, 0.001f);
        Assert.AreEqual(11f, outVal.GetProp<FloatProperty>("X").Value, 0.001f);
        Assert.AreEqual(22f, outVal.GetProp<FloatProperty>("Y").Value, 0.001f);
        Assert.AreEqual(33f, outVal.GetProp<FloatProperty>("Z").Value, 0.001f);
    }

    [STATestMethod]
    public void PointFieldShiftButtonsAppearAcrossPosEulerAndLookupAndShiftEachFieldIndividually()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterPointFieldShiftTest.pcc", MEGame.LE3);

        ExportEntry moveTrack = package.CreateExport("InterpTrackMove_0", "InterpTrackMove", indexed: false);
        MatineeHelper.AddDefaultPropertiesToTrack(moveTrack);

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        var window = new Window
        {
            Content = interpreter,
            Width = 1200,
            Height = 800,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -10000,
            Top = -10000
        };

        try
        {
            window.Show();
            interpreter.LoadExport(moveTrack);

            UPropertyTreeViewEntry root = interpreter.PropertyNodes[0];
            UPropertyTreeViewEntry posTrackNode = root.ChildrenProperties.Single(n => n.Property?.Name.Name == "PosTrack");
            UPropertyTreeViewEntry posPointsNode = posTrackNode.ChildrenProperties.Single(n => n.Property?.Name.Name == "Points");
            UPropertyTreeViewEntry posItem0 = posPointsNode.ChildrenProperties[0];

            root.IsExpanded = true;
            posTrackNode.IsExpanded = true;
            posPointsNode.IsExpanded = true;
            posItem0.IsExpanded = true;
            FlushDispatcher();
            window.UpdateLayout();

            UPropertyTreeViewEntry posInVal = posItem0.ChildrenProperties.Single(n => n.Property?.Name.Name == "InVal");
            UPropertyTreeViewEntry posOutVal = posItem0.ChildrenProperties.Single(n => n.Property?.Name.Name == "OutVal");
            UPropertyTreeViewEntry posArrive = posItem0.ChildrenProperties.Single(n => n.Property?.Name.Name == "ArriveTangent");
            UPropertyTreeViewEntry posLeave = posItem0.ChildrenProperties.Single(n => n.Property?.Name.Name == "LeaveTangent");
            UPropertyTreeViewEntry posInterpMode = posItem0.ChildrenProperties.Single(n => n.Property?.Name.Name == "InterpMode");

            Assert.AreEqual(InterpTrackPointShiftFieldKind.Time, posInVal.ShiftInterpTrackPointFieldKind);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.PositionVector, posOutVal.ShiftInterpTrackPointFieldKind);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.PositionVector, posArrive.ShiftInterpTrackPointFieldKind);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.PositionVector, posLeave.ShiftInterpTrackPointFieldKind);
            Assert.IsFalse(posInterpMode.ShowShiftInterpTrackPointFieldButton);

            // Linked (EulerTrack) column
            Assert.AreEqual(InterpTrackPointShiftFieldKind.Time, posInVal.LinkedNode.ShiftInterpTrackPointFieldKind);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.RotationVector, posOutVal.LinkedNode.ShiftInterpTrackPointFieldKind);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.RotationVector, posArrive.LinkedNode.ShiftInterpTrackPointFieldKind);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.RotationVector, posLeave.LinkedNode.ShiftInterpTrackPointFieldKind);
            Assert.IsFalse(posInterpMode.LinkedNode.ShowShiftInterpTrackPointFieldButton);

            // SecondLinked (LookupTrack) column: GroupName is row 0 (not shiftable), Time is row 1 (shiftable)
            Assert.IsFalse(posInVal.SecondLinkedNode.ShowShiftInterpTrackPointFieldButton);
            Assert.AreEqual(InterpTrackPointShiftFieldKind.Time, posOutVal.SecondLinkedNode.ShiftInterpTrackPointFieldKind);

            // Verify visible inline Shift buttons are rendered in all three columns
            Button[] primaryFieldButtons = FindVisualDescendants<Button>(interpreter)
                .Where(b => b.Name == "PropertyItem_ShiftPointFieldButton" && b.IsVisible)
                .ToArray();
            Button[] linkedFieldButtons = FindVisualDescendants<Button>(interpreter)
                .Where(b => b.Name == "PropertyItem_LinkedShiftPointFieldButton" && b.IsVisible)
                .ToArray();
            Button[] secondLinkedFieldButtons = FindVisualDescendants<Button>(interpreter)
                .Where(b => b.Name == "PropertyItem_SecondLinkedShiftPointFieldButton" && b.IsVisible)
                .ToArray();

            Assert.AreEqual(4, primaryFieldButtons.Length, "PosTrack Item 0 should show 4 Shift buttons (InVal, OutVal, ArriveTangent, LeaveTangent).");
            Assert.AreEqual(4, linkedFieldButtons.Length, "EulerTrack Item 0 should show 4 Shift buttons (InVal, OutVal, ArriveTangent, LeaveTangent).");
            Assert.AreEqual(1, secondLinkedFieldButtons.Length, "LookupTrack Item 0 should show 1 Shift button (Time).");

            // Shift PosTrack OutVal individually
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(posOutVal, new ShiftInterpTrackParameters
            {
                OffsetX = 10f,
                OffsetY = -20f,
                OffsetZ = 30f
            }));

            // Shift PosTrack ArriveTangent individually
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(posArrive, new ShiftInterpTrackParameters
            {
                OffsetX = 1.5f,
                OffsetY = 2.5f,
                OffsetZ = 3.5f
            }));

            // Shift EulerTrack OutVal individually (Roll, Pitch, Yaw)
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(posOutVal.LinkedNode, new ShiftInterpTrackParameters
            {
                Roll = 5f,
                Pitch = 15f,
                Yaw = 25f
            }));

            // Shift EulerTrack InVal individually (without mutating PosTrack InVal or LookupTrack Time)
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(posInVal.LinkedNode, new ShiftInterpTrackParameters
            {
                TimeOffset = 2.25f
            }));

            // Shift LookupTrack Time individually
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(posOutVal.SecondLinkedNode, new ShiftInterpTrackParameters
            {
                TimeOffset = 4.5f
            }));

            StructProperty savedPos0 = moveTrack.GetProperty<StructProperty>("PosTrack")
                .GetProp<ArrayProperty<StructProperty>>("Points")[0];
            StructProperty savedEuler0 = moveTrack.GetProperty<StructProperty>("EulerTrack")
                .GetProp<ArrayProperty<StructProperty>>("Points")[0];
            StructProperty savedLookup0 = moveTrack.GetProperty<StructProperty>("LookupTrack")
                .GetProp<ArrayProperty<StructProperty>>("Points")[0];

            Assert.AreEqual(0f, savedPos0.GetProp<FloatProperty>("InVal").Value, 0.001f);
            Assert.AreEqual(10f, savedPos0.GetProp<StructProperty>("OutVal").GetProp<FloatProperty>("X").Value, 0.001f);
            Assert.AreEqual(-20f, savedPos0.GetProp<StructProperty>("OutVal").GetProp<FloatProperty>("Y").Value, 0.001f);
            Assert.AreEqual(30f, savedPos0.GetProp<StructProperty>("OutVal").GetProp<FloatProperty>("Z").Value, 0.001f);
            Assert.AreEqual(1.5f, savedPos0.GetProp<StructProperty>("ArriveTangent").GetProp<FloatProperty>("X").Value, 0.001f);
            Assert.AreEqual(0f, savedPos0.GetProp<StructProperty>("LeaveTangent").GetProp<FloatProperty>("X").Value, 0.001f);

            Assert.AreEqual(2.25f, savedEuler0.GetProp<FloatProperty>("InVal").Value, 0.001f);
            Assert.AreEqual(5f, savedEuler0.GetProp<StructProperty>("OutVal").GetProp<FloatProperty>("X").Value, 0.001f);
            Assert.AreEqual(15f, savedEuler0.GetProp<StructProperty>("OutVal").GetProp<FloatProperty>("Y").Value, 0.001f);
            Assert.AreEqual(25f, savedEuler0.GetProp<StructProperty>("OutVal").GetProp<FloatProperty>("Z").Value, 0.001f);

            Assert.AreEqual(4.5f, savedLookup0.GetProp<FloatProperty>("Time").Value, 0.001f);
            Assert.IsTrue(posOutVal.ParsedValue.Contains("X=10"), $"Expected updated PosTrack OutVal ParsedValue, got '{posOutVal.ParsedValue}'.");
            Assert.IsTrue(posOutVal.LinkedParsedValue.Contains("Z=25"), $"Expected updated EulerTrack OutVal LinkedParsedValue, got '{posOutVal.LinkedParsedValue}'.");
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void ShiftInterpTrackDialogSupportsPositionOnlyRotationOnlyAndTimeOnlySections()
    {
        InitializeApplicationResources();

        var posOnly = new ShiftInterpTrackDialog(false, false, "Shift PosTrack OutVal", includePositionOffsets: true, includeRotationOffsets: false);
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)posOnly.FindName("PositionOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)posOnly.FindName("RotationOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)posOnly.FindName("TimeOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)posOnly.FindName("IncludeAnchorCheckBox")).Visibility);

        var rotOnly = new ShiftInterpTrackDialog(false, false, "Shift EulerTrack OutVal", includePositionOffsets: false, includeRotationOffsets: true);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)rotOnly.FindName("PositionOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)rotOnly.FindName("RotationOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)rotOnly.FindName("TimeOffsetGroupBox")).Visibility);

        var timeOnly = new ShiftInterpTrackDialog(true, false, "Shift LookupTrack Time", includePositionOffsets: false, includeRotationOffsets: false);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)timeOnly.FindName("PositionOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)timeOnly.FindName("RotationOffsetGroupBox")).Visibility);
        Assert.AreEqual(Visibility.Visible, ((FrameworkElement)timeOnly.FindName("TimeOffsetGroupBox")).Visibility);
    }

    [STATestMethod]
    public void OutOfOrderTimestampShiftSupportsCancelProceedAndEquivalentTrackShift()
    {
        InitializeApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InterpreterOutOfOrderTimestampTest.pcc", MEGame.LE3);
        ExportEntry moveTrack = CreateMultiKeyInterpTrackMove(package, [0f, 1f, 2f]);

        var interpreter = new InterpreterExportLoader { ReloadPropertyDataAfterWrite = false };
        var window = new Window
        {
            Content = interpreter,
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
            interpreter.LoadExport(moveTrack);
            FlushDispatcher();

            UPropertyTreeViewEntry GetPosInVal(int index) =>
                interpreter.PropertyNodes[0].ChildrenProperties
                    .Single(n => n.Property?.Name.Name == "PosTrack")
                    .ChildrenProperties.Single(n => n.Property?.Name.Name == "Points")
                    .ChildrenProperties[index]
                    .ChildrenProperties.Single(n => n.Property?.Name.Name == "InVal");

            // 1) In-order shift of Item 1 from 1.0 -> 1.5 (between 0.0 and 2.0): resolver must NOT be called
            bool promptCalled = false;
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(
                GetPosInVal(1),
                new ShiftInterpTrackParameters { TimeOffset = 0.5f },
                _ =>
                {
                    promptCalled = true;
                    return OutOfOrderTimestampShiftAction.Cancel;
                }));
            Assert.IsFalse(promptCalled, "In-order timestamp shift should not trigger out-of-order warning.");
            CollectionAssert.AreEqual(new[] { 0f, 1.5f, 2f }, GetTrackTimes(moveTrack, "PosTrack", "InVal"));

            // 2) Out-of-order shift of Item 0 past Item 1 (0.0 + 3.0 = 3.0 > 1.5) -> Cancel leaves export unchanged
            InterpTrackTimestampOrderCheck capturedCheck = default;
            byte[] dataBeforeCancel = moveTrack.Data.ToArray();
            Assert.IsFalse(interpreter.ApplyShiftToInterpTrackPointField(
                GetPosInVal(0),
                new ShiftInterpTrackParameters { TimeOffset = 3.0f },
                check =>
                {
                    capturedCheck = check;
                    return OutOfOrderTimestampShiftAction.Cancel;
                }));
            Assert.IsTrue(capturedCheck.IsOutOfOrder);
            Assert.AreEqual("PosTrack", capturedCheck.TrackName);
            Assert.AreEqual("InVal", capturedCheck.PropertyName);
            Assert.AreEqual(0, capturedCheck.PointIndex);
            Assert.AreEqual(0f, capturedCheck.OldTime, 0.001f);
            Assert.AreEqual(3f, capturedCheck.NewTime, 0.001f);
            Assert.AreEqual(1.5f, capturedCheck.NextKeyTime!.Value, 0.001f);
            Assert.IsTrue(InterpreterExportLoader.BuildOutOfOrderTimestampMessage(capturedCheck).Contains("after the next key"));
            CollectionAssert.AreEqual(dataBeforeCancel, moveTrack.Data);

            // 3) Out-of-order shift of Item 2 before Item 1 (2.0 - 1.5 = 0.5 < 1.5) -> ProceedSingleKey shifts only Item 2
            capturedCheck = default;
            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(
                GetPosInVal(2),
                new ShiftInterpTrackParameters { TimeOffset = -1.5f },
                check =>
                {
                    capturedCheck = check;
                    return OutOfOrderTimestampShiftAction.ProceedSingleKey;
                }));
            Assert.IsTrue(capturedCheck.IsOutOfOrder);
            Assert.AreEqual(1.5f, capturedCheck.PreviousKeyTime!.Value, 0.001f);
            Assert.IsTrue(InterpreterExportLoader.BuildOutOfOrderTimestampMessage(capturedCheck).Contains("before the previous key"));
            CollectionAssert.AreEqual(new[] { 0f, 1.5f, 0.5f }, GetTrackTimes(moveTrack, "PosTrack", "InVal"));
            // EulerTrack & LookupTrack remain untouched by single-key proceed
            CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, GetTrackTimes(moveTrack, "EulerTrack", "InVal"));
            CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, GetTrackTimes(moveTrack, "LookupTrack", "Time"));

            // 4) Out-of-order shift on LookupTrack Time -> ShiftEntireTrackEquivalently shifts ALL keys across Pos, Euler, and Lookup
            ExportEntry freshTrack = CreateMultiKeyInterpTrackMove(package, [0f, 1f, 2f], "InterpTrackMove_Equiv");
            interpreter.LoadExport(freshTrack);
            FlushDispatcher();

            UPropertyTreeViewEntry lookupItem0Time = interpreter.PropertyNodes[0].ChildrenProperties
                .Single(n => n.Property?.Name.Name == "PosTrack")
                .ChildrenProperties.Single(n => n.Property?.Name.Name == "Points")
                .ChildrenProperties[0]
                .ChildrenProperties.Single(n => n.Property?.Name.Name == "OutVal")
                .SecondLinkedNode;
            Assert.AreEqual("Time", lookupItem0Time.Property?.Name.Name);

            Assert.IsTrue(interpreter.ApplyShiftToInterpTrackPointField(
                lookupItem0Time,
                new ShiftInterpTrackParameters { TimeOffset = 5.0f },
                check =>
                {
                    Assert.IsTrue(check.IsOutOfOrder);
                    Assert.AreEqual("LookupTrack", check.TrackName);
                    Assert.AreEqual("Time", check.PropertyName);
                    return OutOfOrderTimestampShiftAction.ShiftEntireTrackEquivalently;
                }));

            CollectionAssert.AreEqual(new[] { 5f, 6f, 7f }, GetTrackTimes(freshTrack, "PosTrack", "InVal"));
            CollectionAssert.AreEqual(new[] { 5f, 6f, 7f }, GetTrackTimes(freshTrack, "EulerTrack", "InVal"));
            CollectionAssert.AreEqual(new[] { 5f, 6f, 7f }, GetTrackTimes(freshTrack, "LookupTrack", "Time"));
            // Verify InterpreterExportLoader reloaded the shifted values into its tree
            UPropertyTreeViewEntry reloadedPosItem2InVal = GetPosInVal(2);
            Assert.AreEqual(7f, ((FloatProperty)reloadedPosItem2InVal.Property).Value, 0.001f);
        }
        finally
        {
            window.Close();
            interpreter.Dispose();
        }
    }

    private static ExportEntry CreateMultiKeyInterpTrackMove(IMEPackage package, float[] times, string name = "InterpTrackMove_Multi")
    {
        ExportEntry moveTrack = package.CreateExport(name, "InterpTrackMove", indexed: false);
        var posTrack = new InterpCurveVector();
        var eulerTrack = new InterpCurveVector();
        var lookupPoints = new ArrayProperty<StructProperty>("Points");

        foreach (float t in times)
        {
            posTrack.Points.Add(new InterpCurvePointVector(t, Vector3.Zero, Vector3.Zero, Vector3.Zero, EInterpCurveMode.CIM_Linear));
            eulerTrack.Points.Add(new InterpCurvePointVector(t, Vector3.Zero, Vector3.Zero, Vector3.Zero, EInterpCurveMode.CIM_Linear));
            lookupPoints.Add(new StructProperty("InterpLookupPoint", false, new NameProperty("None", "GroupName"), new FloatProperty(t, "Time")));
        }

        moveTrack.WriteProperty(posTrack.ToStructProperty(package.Game, "PosTrack"));
        moveTrack.WriteProperty(eulerTrack.ToStructProperty(package.Game, "EulerTrack"));
        moveTrack.WriteProperty(new StructProperty("InterpLookupTrack", new PropertyCollection { lookupPoints }, "LookupTrack"));
        return moveTrack;
    }

    private static float[] GetTrackTimes(ExportEntry moveTrack, string trackName, string propName) =>
        moveTrack.GetProperty<StructProperty>(trackName)
            .GetProp<ArrayProperty<StructProperty>>("Points")
            .Select(p => p.GetProp<FloatProperty>(propName).Value)
            .ToArray();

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
