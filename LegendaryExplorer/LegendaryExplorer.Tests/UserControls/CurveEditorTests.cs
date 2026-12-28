using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Matinee;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class CurveEditorTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void UnloadExportDoesNotRewriteUnchangedCurves()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CurveEditorTest.pcc", MEGame.LE3);
        var curve = new InterpCurve<float>();
        curve.Points.Add(new InterpCurvePoint<float>(0, 0, 12, 12, EInterpCurveMode.CIM_CurveAuto));
        curve.Points.Add(new InterpCurvePoint<float>(1, 1, 34, 34, EInterpCurveMode.CIM_CurveAuto));
        curve.Points.Add(new InterpCurvePoint<float>(2, 4, 56, 56, EInterpCurveMode.CIM_CurveAuto));

        ExportEntry export = package.CreateExport("TestCurve", "InterpTrackFloatBase", indexed: false);
        export.WriteProperties(new PropertyCollection
        {
            curve.ToStructProperty(package.Game, "FloatTrack")
        });
        byte[] dataBeforeUnload = export.Data;

        var editor = new CurveEditor();
        try
        {
            editor.LoadExport(export);
            editor.RaiseEvent(new RoutedEventArgs(UIElement.GotFocusEvent));
            editor.UnloadExport();

            CollectionAssert.AreEqual(dataBeforeUnload, export.Data);
        }
        finally
        {
            editor.Dispose();
        }
    }

    [STATestMethod]
    public void CurveEditor2DShowsShiftButtonsOnlyForInterpTrackMove()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CurveEditorShiftVisibilityTest.pcc", MEGame.LE3);
        ExportEntry interpData = package.CreateExport("InterpData_0", "InterpData", indexed: false);
        ExportEntry group = MatineeHelper.AddNewGroupToInterpData(interpData, "Cam1");
        ExportEntry moveTrack = MatineeHelper.AddNewTrackToGroup(group, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(moveTrack);
        ExportEntry floatTrack = MatineeHelper.AddNewTrackToGroup(group, "InterpTrackFloatProp");
        MatineeHelper.AddDefaultPropertiesToTrack(floatTrack);

        var editor = new CurveEditor();
        try
        {
            var shiftTrackButton = (Button)editor.FindName("ShiftTrackMove_Button");
            var shiftAllButton = (Button)editor.FindName("ShiftAllTrackMoves_Button");
            Assert.IsNotNull(shiftTrackButton);
            Assert.IsNotNull(shiftAllButton);
            Assert.AreEqual(Visibility.Collapsed, shiftTrackButton.Visibility);
            Assert.AreEqual(Visibility.Collapsed, shiftAllButton.Visibility);

            editor.LoadExport(moveTrack);
            Assert.AreEqual(Visibility.Visible, shiftTrackButton.Visibility);
            Assert.AreEqual(Visibility.Visible, shiftAllButton.Visibility);
            Assert.AreEqual("Shift all InterpTrackMoves in this InterpData", shiftAllButton.ToolTip);

            editor.LoadExport(floatTrack);
            Assert.AreEqual(Visibility.Collapsed, shiftTrackButton.Visibility);
            Assert.AreEqual(Visibility.Collapsed, shiftAllButton.Visibility);

            editor.LoadExport(moveTrack);
            editor.UnloadExport();
            Assert.AreEqual(Visibility.Collapsed, shiftTrackButton.Visibility);
            Assert.AreEqual(Visibility.Collapsed, shiftAllButton.Visibility);
        }
        finally
        {
            editor.Dispose();
        }
    }

    [STATestMethod]
    public void CurveEditor2DShiftsSelectedAndAllInterpTrackMovesInInterpData()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CurveEditorShiftTracksTest.pcc", MEGame.LE3);
        ExportEntry interpDataA = package.CreateExport("InterpData_A", "InterpData", indexed: false);
        ExportEntry group1 = MatineeHelper.AddNewGroupToInterpData(interpDataA, "Cam1");
        ExportEntry move1 = MatineeHelper.AddNewTrackToGroup(group1, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(move1);
        ExportEntry group2 = MatineeHelper.AddNewGroupToInterpData(interpDataA, "Cam2");
        ExportEntry move2 = MatineeHelper.AddNewTrackToGroup(group2, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(move2);
        ExportEntry groupAnchor = MatineeHelper.AddNewGroupToInterpData(interpDataA, "CamAnchor");
        ExportEntry moveAnchor = MatineeHelper.AddNewTrackToGroup(groupAnchor, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(moveAnchor);
        moveAnchor.WriteProperty(new EnumProperty("IMF_AnchorObject", "EInterpTrackMoveFrame", package.Game, "MoveFrame"));

        ExportEntry interpDataB = package.CreateExport("InterpData_B", "InterpData", indexed: false);
        ExportEntry groupOther = MatineeHelper.AddNewGroupToInterpData(interpDataB, "Other");
        ExportEntry moveOther = MatineeHelper.AddNewTrackToGroup(groupOther, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(moveOther);

        var editor = new CurveEditor();
        try
        {
            editor.LoadExport(move1);

            Assert.IsTrue(editor.ShiftCurrentTrackMove(new ShiftInterpTrackParameters
            {
                OffsetX = 10f,
                OffsetY = 20f,
                OffsetZ = 30f,
                Yaw = 45f,
                TimeOffset = 1.5f
            }));

            Assert.AreEqual(new Vector3(10f, 20f, 30f), GetFirstPosOutVal(move1));
            Assert.AreEqual(1.5f, GetFirstPosInVal(move1), 0.001f);
            Assert.AreEqual(45f, GetFirstEulerYaw(move1), 0.001f);
            Assert.AreEqual(Vector3.Zero, GetFirstPosOutVal(move2));
            // Verify reloaded in-memory 2D curves match the shifted export
            var posX = editor.InterpCurveTracks.Single(t => t.Name == "PosTrack").Curves.Single(c => c.Name == "X");
            Assert.AreEqual(10f, posX.CurvePoints.First!.Value.OutVal, 0.001f);
            Assert.AreEqual(1.5f, posX.CurvePoints.First.Value.InVal, 0.001f);

            // Shift all in InterpData_A without anchor moves
            int shiftedWithoutAnchor = editor.ShiftAllTrackMoves(new ShiftInterpTrackParameters
            {
                OffsetX = 5f,
                IncludeAnchorObjectMoves = false
            });
            Assert.AreEqual(2, shiftedWithoutAnchor);
            Assert.AreEqual(15f, GetFirstPosOutVal(move1).X, 0.001f);
            Assert.AreEqual(5f, GetFirstPosOutVal(move2).X, 0.001f);
            Assert.AreEqual(0f, GetFirstPosOutVal(moveAnchor).X, 0.001f);
            Assert.AreEqual(0f, GetFirstPosOutVal(moveOther).X, 0.001f);

            // Shift all in InterpData_A including anchor moves
            int shiftedWithAnchor = editor.ShiftAllTrackMoves(new ShiftInterpTrackParameters
            {
                OffsetY = 7f,
                IncludeAnchorObjectMoves = true
            });
            Assert.AreEqual(3, shiftedWithAnchor);
            Assert.AreEqual(27f, GetFirstPosOutVal(move1).Y, 0.001f);
            Assert.AreEqual(7f, GetFirstPosOutVal(move2).Y, 0.001f);
            Assert.AreEqual(7f, GetFirstPosOutVal(moveAnchor).Y, 0.001f);
            Assert.AreEqual(0f, GetFirstPosOutVal(moveOther).Y, 0.001f);
        }
        finally
        {
            editor.Dispose();
        }
    }

    [STATestMethod]
    public void CurveEditor3DExposesShiftSelectedAndShiftAllButtonsAndShiftsAllTracks()
    {
        EnsureAppResourcesLoaded();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CurveEditor3DShiftAllTest.pcc", MEGame.LE3);
        ExportEntry interpData = package.CreateExport("InterpData_0", "InterpData", indexed: false);
        ExportEntry group1 = MatineeHelper.AddNewGroupToInterpData(interpData, "Cam1");
        ExportEntry move1 = MatineeHelper.AddNewTrackToGroup(group1, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(move1);
        ExportEntry group2 = MatineeHelper.AddNewGroupToInterpData(interpData, "Cam2");
        ExportEntry move2 = MatineeHelper.AddNewTrackToGroup(group2, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(move2);
        ExportEntry groupAnchor = MatineeHelper.AddNewGroupToInterpData(interpData, "CamAnchor");
        ExportEntry moveAnchor = MatineeHelper.AddNewTrackToGroup(groupAnchor, "InterpTrackMove");
        MatineeHelper.AddDefaultPropertiesToTrack(moveAnchor);
        moveAnchor.WriteProperty(new EnumProperty("IMF_AnchorObject", "EInterpTrackMoveFrame", package.Game, "MoveFrame"));

        var editor = new CurveEditor3D();
        try
        {
            var shiftSelectedButton = (Button)editor.FindName("ShiftSelectedTrackButton");
            var shiftAllButton = (Button)editor.FindName("ShiftAllTracksButton");
            Assert.IsNotNull(shiftSelectedButton);
            Assert.IsNotNull(shiftAllButton);
            Assert.AreEqual("Shift Selected Track...", shiftSelectedButton.Content);
            Assert.AreEqual("Shift All Tracks...", shiftAllButton.Content);

            editor.LoadExport(move1);

            int shifted = editor.ShiftAllInterpTrackMoves(new ShiftInterpTrackParameters
            {
                OffsetX = 12f,
                OffsetZ = -4f,
                TimeOffset = 0.5f,
                IncludeAnchorObjectMoves = false
            });
            Assert.AreEqual(2, shifted);
            Assert.AreEqual(12f, GetFirstPosOutVal(move1).X, 0.001f);
            Assert.AreEqual(-4f, GetFirstPosOutVal(move1).Z, 0.001f);
            Assert.AreEqual(0.5f, GetFirstPosInVal(move1), 0.001f);
            Assert.AreEqual(12f, GetFirstPosOutVal(move2).X, 0.001f);
            Assert.AreEqual(0f, GetFirstPosOutVal(moveAnchor).X, 0.001f);

            int shiftedWithAnchor = editor.ShiftAllInterpTrackMoves(new ShiftInterpTrackParameters
            {
                OffsetY = 9f,
                IncludeAnchorObjectMoves = true
            });
            Assert.AreEqual(3, shiftedWithAnchor);
            Assert.AreEqual(9f, GetFirstPosOutVal(move1).Y, 0.001f);
            Assert.AreEqual(9f, GetFirstPosOutVal(move2).Y, 0.001f);
            Assert.AreEqual(9f, GetFirstPosOutVal(moveAnchor).Y, 0.001f);
        }
        finally
        {
            editor.Dispose();
        }
    }

    private static void EnsureAppResourcesLoaded()
    {
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static Vector3 GetFirstPosOutVal(ExportEntry moveTrack)
    {
        StructProperty outVal = moveTrack.GetProperty<StructProperty>("PosTrack")
            .GetProp<ArrayProperty<StructProperty>>("Points")[0]
            .GetProp<StructProperty>("OutVal");
        return new Vector3(
            outVal.GetProp<FloatProperty>("X").Value,
            outVal.GetProp<FloatProperty>("Y").Value,
            outVal.GetProp<FloatProperty>("Z").Value);
    }

    private static float GetFirstPosInVal(ExportEntry moveTrack) =>
        moveTrack.GetProperty<StructProperty>("PosTrack")
            .GetProp<ArrayProperty<StructProperty>>("Points")[0]
            .GetProp<FloatProperty>("InVal").Value;

    private static float GetFirstEulerYaw(ExportEntry moveTrack) =>
        moveTrack.GetProperty<StructProperty>("EulerTrack")
            .GetProp<ArrayProperty<StructProperty>>("Points")[0]
            .GetProp<StructProperty>("OutVal")
            .GetProp<FloatProperty>("Z").Value;
}
