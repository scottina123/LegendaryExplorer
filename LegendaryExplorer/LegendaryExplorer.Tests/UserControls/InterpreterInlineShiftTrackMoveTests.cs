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
