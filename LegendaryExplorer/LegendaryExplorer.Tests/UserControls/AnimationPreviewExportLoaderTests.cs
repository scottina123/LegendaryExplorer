using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorer.Tools.PackageEditor;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorer.UserControls.ExportLoaderControls.ScriptEditor.IDE;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class AnimationPreviewExportLoaderTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void CanParseMatchesLiveAnimSequenceAndAmbPerfExcludingDefaults()
    {
        EnsureApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AnimPreviewCanParseTest.pcc", MEGame.LE3);
        ExportEntry animSeq = CreateExport(package, "AnimSequence", "TestAnimSeq");
        ExportEntry defaultAnimSeq = CreateExport(package, "AnimSequence", "Default__AnimSequence", isDefaultObject: true);
        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "TestAmbPerf");
        ExportEntry defaultAmbPerf = CreateExport(package, "SFXAmbPerfGameData", "Default__SFXAmbPerfGameData", isDefaultObject: true);
        ExportEntry animSet = CreateExport(package, "BioDynamicAnimSet", "TestAnimSet");
        ExportEntry skelMesh = CreateExport(package, "SkeletalMesh", "TestMesh");

        using var loader = new AnimationPreviewExportLoader();
        Assert.IsTrue(loader.CanParse(animSeq));
        Assert.IsTrue(loader.CanParse(ambPerf));
        Assert.IsFalse(loader.CanParse(defaultAnimSeq));
        Assert.IsFalse(loader.CanParse(defaultAmbPerf));
        Assert.IsFalse(loader.CanParse(animSet));
        Assert.IsFalse(loader.CanParse(skelMesh));
        Assert.IsFalse(loader.CanParse(null));
    }

    [TestMethod]
    public void BuildStepSequenceWalksPoseGraphLiveWithoutDatabase()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AmbPerfPoseGraphTest.pcc", MEGame.LE3);
        ExportEntry idleA = CreateAnimSequence(package, "IdleA");
        ExportEntry transAB = CreateAnimSequence(package, "TransAB");
        ExportEntry transLowChance = CreateAnimSequence(package, "TransLow");
        ExportEntry idleB = CreateAnimSequence(package, "IdleB");

        ExportEntry animSet = CreateAnimSet(package, "AmbSet_A", "OrigAmbSet", [idleA, transAB, transLowChance, idleB]);

        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "LiveAmbPerf");
        var pose0 = new StructProperty("SFXAPGDPose", new PropertyCollection
        {
            new NameProperty("OrigAmbSet", "mAnimSet"),
            new NameProperty("IdleA", "mAnimSeq"),
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigAmbSet", "mAnimSet"),
                    new NameProperty("TransLow", "mAnimSeq"),
                    new IntProperty(10, "nPlayChance"),
                    new FloatProperty(0.1f, "fBlendTime"),
                    new IntProperty(1, "nDestPoseIndex"),
                }),
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigAmbSet", "mAnimSet"),
                    new NameProperty("TransAB", "mAnimSeq"),
                    new IntProperty(80, "nPlayChance"),
                    new FloatProperty(0.35f, "fBlendTime"),
                    new IntProperty(1, "nDestPoseIndex"),
                }),
            ], "aTrans"),
        });

        var pose1 = new StructProperty("SFXAPGDPose", new PropertyCollection
        {
            new NameProperty("OrigAmbSet", "mAnimSet"),
            new NameProperty("IdleB", "mAnimSeq"),
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDTransition", new PropertyCollection
                {
                    new NameProperty("OrigAmbSet", "mAnimSet"),
                    new NameProperty("IdleB", "mAnimSeq"), // same as idleB; should be skipped
                    new IntProperty(100, "nPlayChance"),
                    new FloatProperty(0.2f, "fBlendTime"),
                    new IntProperty(0, "nDestPoseIndex"), // cycle back to pose 0
                }),
            ], "aTrans"),
        });

        ambPerf.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<ObjectProperty>([new ObjectProperty(animSet.UIndex)], "m_aAnimsets"),
            new IntProperty(0, "m_nStartPoseIndex"),
            new ArrayProperty<StructProperty>([pose0, pose1], "m_aPoses"),
        });

        using var cache = new PackageCache();
        List<AmbPerfStep> steps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);

        Assert.HasCount(3, steps);
        Assert.AreSame(idleA, steps[0].AnimExport);
        Assert.AreEqual(0f, steps[0].BlendInTime, 0.0001f);
        Assert.AreSame(transAB, steps[1].AnimExport);
        Assert.AreEqual(0.35f, steps[1].BlendInTime, 0.0001f);
        Assert.AreSame(idleB, steps[2].AnimExport);
        Assert.AreEqual(0.25f, steps[2].BlendInTime, 0.0001f);
    }

    [TestMethod]
    public void BuildStepSequenceResolvesChildAndPackageFallbackAnimSetsWithoutPollutingEmptyPoseFallback()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AmbPerfChildAndFallbackTest.pcc", MEGame.LE3);
        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "ChildAmbPerf");
        ExportEntry childAnim = CreateAnimSequence(package, "ChildIdle");
        ExportEntry childSet = CreateAnimSet(package, "ChildSet", "ChildOrigSet", [childAnim], parent: ambPerf);

        // Unrelated animset elsewhere in the same package
        ExportEntry unrelatedAnim = CreateAnimSequence(package, "UnrelatedIdle");
        CreateAnimSet(package, "UnrelatedSet", "UnrelatedOrigSet", [unrelatedAnim]);

        // Empty poses -> should fall back ONLY to childSet's sequences, not unrelatedAnim
        using var cache = new PackageCache();
        List<AmbPerfStep> fallbackSteps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);
        Assert.HasCount(1, fallbackSteps);
        Assert.AreSame(childAnim, fallbackSteps[0].AnimExport);

        // Explicit pose referencing the package-local UnrelatedOrigSet should still resolve live
        ambPerf.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<StructProperty>(
            [
                new StructProperty("SFXAPGDPose", new PropertyCollection
                {
                    new NameProperty("UnrelatedOrigSet", "mAnimSet"),
                    new NameProperty("UnrelatedIdle", "mAnimSeq"),
                }),
            ], "m_aPoses"),
        });

        List<AmbPerfStep> explicitSteps = AmbPerfSequenceHelper.BuildStepSequence(ambPerf, cache);
        Assert.HasCount(1, explicitSteps);
        Assert.AreSame(unrelatedAnim, explicitSteps[0].AnimExport);
        Assert.IsNotNull(childSet);
    }

    [STATestMethod]
    public void HiddenLoaderDefersD3DInitializationUntilVisibleAndUnloadsCleanly()
    {
        EnsureApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("AnimPreviewLifecycleTest.pcc", MEGame.LE3);
        ExportEntry animSeq = CreateAnimSequence(package, "NewlyImportedAnim");

        using var loader = new AnimationPreviewExportLoader();
        loader.LoadExport(animSeq);

        Assert.AreSame(animSeq, loader.CurrentLoadedExport);
        FieldInfo initiallyLoadedField = typeof(SceneRenderControl).GetField("InitiallyLoaded",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.IsFalse((bool)initiallyLoadedField.GetValue(loader.AnimPreviewControl.SceneViewer)!,
            "Hidden AnimationPreviewExportLoader must not create D3D resources before the Animations tab is shown.");

        loader.UnloadExport();
        Assert.IsNull(loader.CurrentLoadedExport);
    }

    [STATestMethod]
    public void PackageEditorShowsAnimationsTabForLiveAnimSequenceAndAmbPerf()
    {
        EnsureApplicationResources();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("PackageEditorAnimationsTabTest.pcc", MEGame.LE3);
        ExportEntry animSeq = CreateAnimSequence(package, "LiveImportedAnim");
        ExportEntry ambPerf = CreateExport(package, "SFXAmbPerfGameData", "LiveImportedAmbPerf");
        ExportEntry other = CreateExport(package, "Object", "PlainObject");

        FieldInfo settingsLoaded = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        object previousLoaded = settingsLoaded.GetValue(null);
        settingsLoaded.SetValue(null, false);
        var window = new PackageEditorWindow(submitTelemetry: false, enableRecents: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000,
        };
        try
        {
            window.Show();
            typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
            var root = new TreeViewEntry(null, "AnimationsTabTest") { IsExpanded = true, PackageRef = package };
            foreach (IEntry entry in package.Exports.Cast<IEntry>().Concat(package.Imports))
            {
                root.Sublinks.Add(new TreeViewEntry(entry) { Parent = root });
            }
            window.AllTreeViewNodesX.Add(root);

            Assert.IsTrue(window.GoToNumber(animSeq.UIndex));
            FlushDispatcher();

            var animationsTab = (TabItem)window.FindName("Animations_Tab");
            Assert.IsNotNull(animationsTab);
            Assert.IsNotNull(window.AnimationsTab_AnimationPreview);
            Assert.AreEqual(Visibility.Visible, animationsTab.Visibility);
            Assert.AreSame(animSeq, window.AnimationsTab_AnimationPreview.CurrentLoadedExport);

            Assert.IsTrue(window.GoToNumber(ambPerf.UIndex));
            FlushDispatcher();
            Assert.AreEqual(Visibility.Visible, animationsTab.Visibility);
            Assert.AreSame(ambPerf, window.AnimationsTab_AnimationPreview.CurrentLoadedExport);

            Assert.IsTrue(window.GoToNumber(other.UIndex));
            FlushDispatcher();
            Assert.AreEqual(Visibility.Collapsed, animationsTab.Visibility);
            Assert.IsNull(window.AnimationsTab_AnimationPreview.CurrentLoadedExport);
        }
        finally
        {
            window.Close();
            settingsLoaded.SetValue(null, previousLoaded);
        }
    }

    private static void FlushDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static void EnsureApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(PackageEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (Application.Current.Resources.Count == 0)
        {
            Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
                new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
        }
        SyntaxInfo.LoadFromSettings();
    }

    private static ExportEntry CreateExport(IMEPackage package, string className, string objectName,
        IEntry parent = null, bool isDefaultObject = false)
    {
        IEntry classEntry = package.FindImport(className);
        if (classEntry == null)
        {
            var classImport = new ImportEntry(package, null, className)
            {
                ClassName = "Class",
                PackageFile = "Core",
            };
            package.AddImport(classImport);
            classEntry = classImport;
        }

        var export = new ExportEntry(package, parent, objectName)
        {
            Class = classEntry,
        };
        if (isDefaultObject)
        {
            export.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        }
        package.AddExport(export);
        return export;
    }

    private static ExportEntry CreateAnimSequence(IMEPackage package, string sequenceName)
    {
        ExportEntry export = CreateExport(package, "AnimSequence", sequenceName);
        export.WriteProperties(new PropertyCollection
        {
            new NameProperty(sequenceName, "SequenceName"),
            new FloatProperty(2.5f, "SequenceLength"),
            new IntProperty(75, "NumFrames"),
        });
        return export;
    }

    private static ExportEntry CreateAnimSet(IMEPackage package, string objectName, string origSetName,
        IReadOnlyList<ExportEntry> sequences, IEntry parent = null)
    {
        ExportEntry export = CreateExport(package, "BioDynamicAnimSet", objectName, parent);
        var props = new PropertyCollection
        {
            new NameProperty(origSetName, "m_nmOrigSetName"),
            new ArrayProperty<ObjectProperty>(
                sequences.Select(s => new ObjectProperty(s.UIndex)).ToList(),
                "Sequences"),
        };
        export.WriteProperties(props);
        return export;
    }
}
