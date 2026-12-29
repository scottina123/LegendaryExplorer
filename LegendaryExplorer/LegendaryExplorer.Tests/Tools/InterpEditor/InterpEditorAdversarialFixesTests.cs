using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.SharedUI.Converters;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.InterpEditor;

[TestClass]
public class InterpEditorAdversarialFixesTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void BioInterpTrack_UpdateKeyTimeAndDeleteKey_KeepStructSecondaryArraySynchronized()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BioDofSyncTest.pcc", MEGame.LE3);
        ExportEntry dofExport = package.CreateExport("BioEvtSysTrackDOF_0", "BioEvtSysTrackDOF", indexed: false);
        dofExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("BioTrackKey", new PropertyCollection { new FloatProperty(1.0f, "fTime") }),
            new StructProperty("BioTrackKey", new PropertyCollection { new FloatProperty(2.0f, "fTime") }),
            new StructProperty("BioTrackKey", new PropertyCollection { new FloatProperty(3.0f, "fTime") }),
        ], "m_aTrackKeys"));
        dofExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("BioDOFData", new PropertyCollection { new FloatProperty(100f, "fFocusDistance") }),
            new StructProperty("BioDOFData", new PropertyCollection { new FloatProperty(200f, "fFocusDistance") }),
            new StructProperty("BioDOFData", new PropertyCollection { new FloatProperty(300f, "fFocusDistance") }),
        ], "m_aDOFData"));

        var track = new BioEvtSysTrackDOF(dofExport);

        // Move key 0 (focus 100) from t=1.0 to t=5.0 -> should move to index 2 in BOTH arrays
        track.UpdateKeyTime(0, 5.0f);

        var times = dofExport.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")
            .Select(s => s.GetProp<FloatProperty>("fTime").Value).ToArray();
        var distances = dofExport.GetProperty<ArrayProperty<StructProperty>>("m_aDOFData")
            .Select(s => s.GetProp<FloatProperty>("fFocusDistance").Value).ToArray();
        CollectionAssert.AreEqual(new[] { 2.0f, 3.0f, 5.0f }, times);
        CollectionAssert.AreEqual(new[] { 200f, 300f, 100f }, distances);

        // Delete key 1 (t=3.0, focus=300) -> should remove index 1 from BOTH arrays
        track.DeleteKey(1);

        times = dofExport.GetProperty<ArrayProperty<StructProperty>>("m_aTrackKeys")
            .Select(s => s.GetProp<FloatProperty>("fTime").Value).ToArray();
        distances = dofExport.GetProperty<ArrayProperty<StructProperty>>("m_aDOFData")
            .Select(s => s.GetProp<FloatProperty>("fFocusDistance").Value).ToArray();
        CollectionAssert.AreEqual(new[] { 2.0f, 5.0f }, times);
        CollectionAssert.AreEqual(new[] { 200f, 100f }, distances);
    }

    [STATestMethod]
    public void BioConvNodeTrackDebug_InsertUpdateDelete_KeepStrSecondaryArraySynchronized()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BioDebugSyncTest.pcc", MEGame.LE3);
        ExportEntry debugExport = package.CreateExport("BioConvNodeTrackDebug_0", "BioConvNodeTrackDebug", indexed: false);
        debugExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("BioTrackKey", new PropertyCollection { new FloatProperty(1.0f, "fTime") }),
            new StructProperty("BioTrackKey", new PropertyCollection { new FloatProperty(3.0f, "fTime") }),
        ], "m_aTrackKeys"));
        debugExport.WriteProperty(new ArrayProperty<StrProperty>([
            new StrProperty("First"),
            new StrProperty("Third"),
        ], "m_aDbgStrings"));

        var track = new BioConvNodeTrackDebug(debugExport);

        track.InsertKey(2.0f);
        var strings = debugExport.GetProperty<ArrayProperty<StrProperty>>("m_aDbgStrings")
            .Select(s => s.Value).ToArray();
        CollectionAssert.AreEqual(new[] { "First", "", "Third" }, strings);

        // Move index 0 ("First") to t=4.0 -> index 2
        track.UpdateKeyTime(0, 4.0f);
        strings = debugExport.GetProperty<ArrayProperty<StrProperty>>("m_aDbgStrings")
            .Select(s => s.Value).ToArray();
        CollectionAssert.AreEqual(new[] { "", "Third", "First" }, strings);

        // Delete index 1 ("Third")
        track.DeleteKey(1);
        strings = debugExport.GetProperty<ArrayProperty<StrProperty>>("m_aDbgStrings")
            .Select(s => s.Value).ToArray();
        CollectionAssert.AreEqual(new[] { "", "First" }, strings);
    }

    [STATestMethod]
    public void Key_PreservesCustomTooltipAlongsideTime()
    {
        var withTooltip = new Key(1.25f, "Cam_Shepard");
        string text = withTooltip.ToolTip?.ToString();
        Assert.IsNotNull(text);
        StringAssert.Contains(text, "Cam_Shepard");
        StringAssert.Contains(text, "Time:");

        var withoutTooltip = new Key(2.5f);
        Assert.AreEqual($"Time: {2.5f:F3}", withoutTooltip.ToolTip?.ToString());
    }

    [STATestMethod]
    public void Tracks_LoadCleanlyWithOmittedDefaultPropertiesAndMismatchedSecondaryLengths()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("SparseTracksTest.pcc", MEGame.LE3);

        // Subtitles track with more track keys than subtitle entries and omitted fTime/nStrRefID
        ExportEntry subExport = package.CreateExport("SubTrack", "BioEvtSysTrackSubtitles", indexed: false);
        subExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("BioTrackKey", new PropertyCollection { new NameProperty("Key0", "KeyName") }),
            new StructProperty("BioTrackKey", new PropertyCollection { new FloatProperty(1.5f, "fTime") }),
        ], "m_aTrackKeys"));
        subExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("BioSubtitleTrackData", new PropertyCollection { new FloatProperty(2.0f, "fLength") }),
        ], "m_aSubtitleData"));

        var subTrack = new BioEvtSysTrackSubtitles(subExport);
        Assert.AreEqual(2, subTrack.Keys.Count);
        Assert.AreEqual(0f, subTrack.Keys[0].Time);
        Assert.AreEqual(1.5f, subTrack.Keys[1].Time);

        // Director track with omitted Time and TargetCamGroup
        ExportEntry dirExport = package.CreateExport("DirTrack", "InterpTrackDirector", indexed: false);
        dirExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("DirectorTrackCut", new PropertyCollection { new FloatProperty(0.5f, "TransitionTime") }),
        ], "CutTrack"));
        var dirTrack = new InterpTrackDirector(dirExport);
        Assert.AreEqual(1, dirTrack.Keys.Count);
        Assert.AreEqual(0f, dirTrack.Keys[0].Time);

        // Float track with omitted InVal and OutVal
        ExportEntry floatExport = package.CreateExport("FloatTrack", "InterpTrackFloatProp", indexed: false);
        floatExport.WriteProperty(new StructProperty("InterpCurveFloat", new PropertyCollection
        {
            new ArrayProperty<StructProperty>([
                new StructProperty("InterpCurvePointFloat", new PropertyCollection { new FloatProperty(0f, "ArriveTangent") })
            ], "Points")
        }, "FloatTrack"));
        var floatTrack = new InterpTrackFloatBase(floatExport);
        Assert.AreEqual(1, floatTrack.Keys.Count);
        Assert.AreEqual(0f, floatTrack.Keys[0].Time);

        // Unknown track type does not throw FormatException
        ExportEntry unknownExport = package.CreateExport("CustomTrack", "CustomModUnknownTrack", indexed: false);
        InterpTrack unknownTrack = InterpTrack.CreateInterpTrackForExport(unknownExport);
        Assert.IsInstanceOfType<UnknownInterpTrack>(unknownTrack);
        Assert.AreEqual(0, unknownTrack.Keys.Count);
    }

    [STATestMethod]
    public void Tracks_IgnoreNegativeIndicesAndNonFiniteTimes()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("InvalidInputsTest.pcc", MEGame.LE3);
        ExportEntry eventExport = package.CreateExport("EventTrack", "InterpTrackEvent", indexed: false);
        eventExport.WriteProperty(new ArrayProperty<StructProperty>([
            new StructProperty("EventTrackKey", new PropertyCollection { new FloatProperty(1.0f, "Time") })
        ], "EventTrack"));

        var track = new InterpTrackEvent(eventExport);
        track.DeleteKey(-1);
        track.UpdateKeyTime(-1, 2.0f);
        track.UpdateKeyTime(0, float.NaN);
        track.UpdateKeyTime(0, float.PositiveInfinity);
        track.InsertKey(float.NaN);
        track.InsertKey(float.NegativeInfinity);

        Assert.AreEqual(1, track.Keys.Count);
        Assert.AreEqual(1.0f, track.Keys[0].Time);
        Assert.AreEqual(0, InterpTrack.ShiftTimeProperties(eventExport, float.NaN));
        Assert.AreEqual(0, InterpTrack.ShiftTimeProperties(eventExport, float.PositiveInfinity));
    }

    [TestMethod]
    public void TimeToPositionConverter_HandlesUnsetAndNonFiniteValuesSafely()
    {
        var converter = new TimeToPositionConverter();

        Assert.AreEqual(DependencyProperty.UnsetValue,
            converter.Convert([DependencyProperty.UnsetValue, 100.0, 1.0], typeof(double), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(DependencyProperty.UnsetValue,
            converter.Convert([1.0f, null, 1.0], typeof(double), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(DependencyProperty.UnsetValue,
            converter.Convert([float.NaN, 100.0, 1.0], typeof(double), null, CultureInfo.InvariantCulture));
        Assert.AreEqual(DependencyProperty.UnsetValue,
            converter.Convert([1.0f, double.PositiveInfinity, 1.0], typeof(double), null, CultureInfo.InvariantCulture));

        object result = converter.Convert([2.0f, 100.0, 1.0], typeof(double), null, CultureInfo.InvariantCulture);
        Assert.AreEqual(300.0, (double)result, 1e-6);
    }

    [TestMethod]
    public void Timeline_ComputeClampedScale_NeverProducesZeroNegativeOrInfinite()
    {
        double extremeZoomOut = Timeline.ComputeClampedScale(100.0, -50000);
        Assert.AreEqual(Timeline.MinScale, extremeZoomOut);
        Assert.IsTrue(extremeZoomOut > 0 && double.IsFinite(extremeZoomOut));

        double extremeZoomIn = Timeline.ComputeClampedScale(100.0, 50000);
        Assert.AreEqual(Timeline.MaxScale, extremeZoomIn);
        Assert.IsTrue(double.IsFinite(extremeZoomIn));

        double recoveredFromNaN = Timeline.ComputeClampedScale(double.NaN, -120);
        Assert.IsTrue(recoveredFromNaN >= Timeline.MinScale && recoveredFromNaN <= Timeline.MaxScale);
    }

    [STATestMethod]
    public void Timeline_RefreshInterpData_KeepsInterpDataGroupsAndParentInSync()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("TimelineSyncTest.pcc", MEGame.LE3);
        ExportEntry interpData = package.CreateExport("InterpData_0", "InterpData", indexed: false);
        ExportEntry group1 = package.CreateExport("InterpGroup_0", "InterpGroup", interpData, indexed: false);
        group1.WriteProperty(new NameProperty("Cam1", "GroupName"));
        ExportEntry track1 = package.CreateExport("InterpTrackEvent_0", "InterpTrackEvent", group1, indexed: false);
        track1.WriteProperty(new StrProperty("OriginalTitle", "TrackTitle"));
        group1.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(track1)], "InterpTracks"));
        interpData.WriteProperty(new ArrayProperty<ObjectProperty>([new ObjectProperty(group1)], "InterpGroups"));

        var timeline = new Timeline();
        try
        {
            timeline.LoadExport(interpData);
            Assert.AreEqual(1, timeline.InterpGroups.Count);
            Assert.AreEqual(1, timeline.InterpData.Groups.Count);

            // Add a second group via PackageChange.ExportAdd
            ExportEntry group2 = package.CreateExport("InterpGroup_1", "InterpGroup", interpData, indexed: false);
            group2.WriteProperty(new NameProperty("Cam2", "GroupName"));
            timeline.RefreshInterpData(group2, PackageChange.ExportAdd);

            Assert.AreEqual(2, timeline.InterpGroups.Count);
            Assert.AreEqual(2, timeline.InterpData.Groups.Count);
            Assert.AreSame(timeline.InterpData, timeline.InterpGroups[1].Parent);

            // Modify group1 -> replaced group still has Parent and is updated in InterpData.Groups
            group1.WriteProperty(new NameProperty("Cam1_Renamed", "GroupName"));
            timeline.RefreshInterpData(group1, PackageChange.ExportData);
            Assert.AreEqual("Cam1_Renamed", timeline.InterpGroups[0].GroupName);
            Assert.AreSame(timeline.InterpData, timeline.InterpGroups[0].Parent);
            Assert.AreSame(timeline.InterpGroups[0], timeline.InterpData.Groups[0]);

            // Modify track1 title -> reflected in timeline without full reload
            track1.WriteProperty(new StrProperty("UpdatedTitle", "TrackTitle"));
            timeline.RefreshInterpData(track1, PackageChange.ExportData);
            Assert.AreEqual("UpdatedTitle", timeline.InterpGroups[0].Tracks[0].TrackTitle);
        }
        finally
        {
            timeline.Dispose();
        }
    }

    [STATestMethod]
    public void CurveEditor_CanParseNull_ReturnsFalse()
    {
        var editor = new CurveEditor();
        try
        {
            Assert.IsFalse(editor.CanParse(null));
        }
        finally
        {
            editor.Dispose();
        }
    }

    [TestMethod]
    public void CameraPresetGenerator_ZeroDistanceAtLookAtHeight_DoesNotProduceNaN()
    {
        var preset = new CameraPreset("ZeroDistTest", CameraPresetCategory.StaticShots,
            ForwardDistance: 100f, SideOffset: 0f, HeightOffset: 70f, LookAtHeight: 70f);
        var origin = new CameraOrigin(new Vector3(10, 20, 30), new Vector3(0, 5, 45));

        IReadOnlyList<GeneratedCameraKey> keys = CameraPresetGenerator.Generate(preset, origin, distanceScale: 0f);
        Assert.AreEqual(1, keys.Count);
        Assert.IsTrue(float.IsFinite(keys[0].Rotation.X));
        Assert.IsTrue(float.IsFinite(keys[0].Rotation.Y));
        Assert.IsTrue(float.IsFinite(keys[0].Rotation.Z));
    }

    [TestMethod]
    public void SavedPresetManagers_ReadCollectionWithNullPresetsArray_ReturnsEmptyInsteadOfThrowing()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"lex_preset_null_test_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tempFile, """{"Version": 1, "Presets": null}""");
            Assert.AreEqual(0, SavedCameraPresetManager.ReadCollection(tempFile).Count);
            Assert.AreEqual(0, SavedMulticamCameraPresetManager.ReadCollection(tempFile).Count);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [TestMethod]
    public void StageBoneOriginResolver_CyclicArchetypes_TerminateCleanly()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CyclicArchTest.pcc", MEGame.LE3);
        ExportEntry archA = package.CreateExport("ArchA", "BioStage", indexed: false);
        ExportEntry archB = package.CreateExport("ArchB", "BioStage", indexed: false);
        archA.WriteProperty(new FloatProperty(42f, "DrawScale"));
        archA.Archetype = archB;
        archB.Archetype = archA;

        using var cache = new PackageCache();
        PropertyCollection props = StageBoneOriginResolver.GetPropertiesIncludingArchetypes(archB, cache);
        Assert.AreEqual(42f, props.GetProp<FloatProperty>("DrawScale")?.Value);
    }

    [TestMethod]
    public void CameraActorSceneStateResolver_DiamondGraphAndDuplicateKeys_AreBoundedAndSafe()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiamondConvTest.pcc", MEGame.LE3);
        ExportEntry convExport = package.CreateExport("TestConv", "BioConversation", indexed: false);

        // Build a 14-stage diamond DAG: E0 -> (R0, R1) -> E1 -> (R2, R3) -> ... -> E14
        // Without path bounding this would generate 2^14 = 16,384 paths (and explode on 20+ stages).
        const int stages = 14;
        var entries = new ArrayProperty<StructProperty>("m_EntryList");
        var replies = new ArrayProperty<StructProperty>("m_ReplyList");
        for (int s = 0; s < stages; s++)
        {
            int rA = s * 2;
            int rB = s * 2 + 1;
            entries.Add(new StructProperty("BioDialogEntryNode", new PropertyCollection
            {
                new ArrayProperty<StructProperty>([
                    new StructProperty("BioDialogReplyListDetails", new PropertyCollection { new IntProperty(rA, "nIndex") }),
                    new StructProperty("BioDialogReplyListDetails", new PropertyCollection { new IntProperty(rB, "nIndex") }),
                ], "ReplyListNew")
            }));

            int nextEntry = s + 1;
            replies.Add(new StructProperty("BioDialogReplyNode", new PropertyCollection
            {
                new ArrayProperty<IntProperty>([new IntProperty(nextEntry)], "EntryList")
            }));
            replies.Add(new StructProperty("BioDialogReplyNode", new PropertyCollection
            {
                new ArrayProperty<IntProperty>([new IntProperty(nextEntry)], "EntryList")
            }));
        }
        // Final sink entry
        entries.Add(new StructProperty("BioDialogEntryNode", new PropertyCollection
        {
            new ArrayProperty<StructProperty>("ReplyListNew")
        }));

        convExport.WriteProperty(entries);
        convExport.WriteProperty(replies);

        var conv = new ConversationExtended(convExport);
        conv.ParseEntryList((_, _) => string.Empty);
        conv.ParseReplyList((_, _) => string.Empty);

        IReadOnlyList<IReadOnlyList<DialogueNodeExtended>> paths =
            CameraActorSceneStateResolver.GetIncomingPaths(conv, conv.EntryList[^1]);
        Assert.IsTrue(paths.Count > 0);
        Assert.IsTrue(paths.Count <= CameraActorSceneStateResolver.MaxIncomingPaths);
    }

    [STATestMethod]
    public void MatineeTracks_StepBeforePrepMatinee_DoesNotThrow()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StepBeforePrepTest.pcc", MEGame.LE3);
        ExportEntry moveExport = package.CreateExport("MoveTrack", "InterpTrackMove", indexed: false);
        ExportEntry animExport = package.CreateExport("AnimTrack", "InterpTrackAnimControl", indexed: false);

        var moveTrack = new InterpTrackMove(moveExport);
        var animTrack = new InterpTrackAnimControl(animExport);

        // Should safely no-op rather than throwing NullReferenceException when scrubbing before Play/PrepMatinee
        moveTrack.Step(0.5f, 0f);
        animTrack.Step(0.5f, 0f);
    }
}
