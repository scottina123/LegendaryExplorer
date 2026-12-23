using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Piccolo;
using Piccolo.Event;
using Piccolo.Nodes;
using Forms = System.Windows.Forms;

namespace LegendaryExplorer.Tests.Tools.SequenceEditor;

[TestClass]
public class SequenceEditorReviewRegressionTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void CyclicSequencesDoNotStackOverflowAndReloadDoesNotDuplicateSequenceExports()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("CyclicSequences.pcc", MEGame.LE3);
        var seqA = CreateSequence(package, "SeqA");
        var seqB = CreateSequence(package, "SeqB", seqA);
        // Introduce a cycle: SeqB references SeqA in its SequenceObjects
        var seqBObjs = seqB.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects");
        seqBObjs.Add(new ObjectProperty(seqA));
        seqB.WriteProperty(seqBObjs);

        var tempDir = Directory.CreateTempSubdirectory("SeqReviewTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "CyclicSequences.pcc"));
        try
        {
            int initialCount = window.SequenceExports.Count;
            Assert.IsGreaterThanOrEqualTo(2, initialCount);

            // Reload multiple times and ensure SequenceExports does not grow with duplicates
            var loadSequences = typeof(SequenceEditorWPF).GetMethod("LoadSequences", BindingFlags.Instance | BindingFlags.NonPublic)!;
            loadSequences.Invoke(window, null);
            loadSequences.Invoke(window, null);

            Assert.AreEqual(initialCount, window.SequenceExports.Count,
                "LoadSequences must clear SequenceExports before repopulating.");
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void BreakConnectionUsesRawPropertyIndexWhenEarlierPinsOmitLinkArrays()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("PinIndexDesync.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");

        var source = package.CreateExport("Source", "SeqAct_Log", indexed: false);
        var target = package.CreateExport("Target", "SeqAct_Log", indexed: false);
        target.WriteProperty(new ArrayProperty<StructProperty>("InputLinks")
        {
            new StructProperty("SeqOpInputLink", false, new StrProperty("In", "LinkDesc"))
        });

        // Pin 0 omits Links entirely (skipped by SBox.GetOutputLinks), Pin 1 has a link to Target.
        var outputLinks = new ArrayProperty<StructProperty>("OutputLinks")
        {
            new StructProperty("SeqOpOutputLink", false, new StrProperty("EmptyPinWithoutLinksProp", "LinkDesc")),
            new StructProperty("SeqOpOutputLink", false,
                new ArrayProperty<StructProperty>("Links")
                {
                    new StructProperty("SeqOpOutputInputLink", false,
                        new ObjectProperty(target, "LinkedOp"),
                        new IntProperty(0, "InputLinkIdx"))
                },
                new StrProperty("RealOut", "LinkDesc"))
        };
        source.WriteProperty(outputLinks);
        KismetHelper.AddObjectToSequence(source, sequence, keepPositioning: true);
        KismetHelper.AddObjectToSequence(target, sequence, keepPositioning: true);

        var tempDir = Directory.CreateTempSubdirectory("SeqReviewTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "PinIndexDesync.pcc"));
        try
        {
            SelectSequence(window, sequence);
            var sSource = (SAction)window.CurrentObjects.Single(o => o.Export == source);
            Assert.HasCount(1, sSource.Outlinks);
            Assert.AreEqual(1, sSource.Outlinks[0].PropertyIndex);

            PPath breakBtn = sSource.BreakLinkButtons.Single(b => b.Request.Kind == SequenceConnectionKind.Output && b.Request.PinIndex == 0).Button;
            var inputEvent = new PInputEventArgs(new PInputManager(), new Forms.MouseEventArgs(Forms.MouseButtons.Left, 1, 0, 0, 0), PInputType.Click);
            breakBtn.OnClick(inputEvent);
            FlushDispatcher();

            var updatedOutputs = source.GetProperty<ArrayProperty<StructProperty>>("OutputLinks");
            Assert.IsEmpty(updatedOutputs[1].GetProp<ArrayProperty<StructProperty>>("Links"),
                "Breaking pin 0 in UI must remove the connection from raw OutputLinks[1].");
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void RemoveInputLinkEntryHandlesOmittedDefaultInputLinkIdxZero()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("RemoveInputZero.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");

        var source = package.CreateExport("Source", "SeqAct_Log", indexed: false);
        var target = package.CreateExport("Target", "SeqAct_Log", indexed: false);
        target.WriteProperty(new ArrayProperty<StructProperty>("InputLinks")
        {
            new StructProperty("SeqOpInputLink", false, new StrProperty("In0", "LinkDesc")),
            new StructProperty("SeqOpInputLink", false, new StrProperty("In1", "LinkDesc"))
        });

        // First link omits InputLinkIdx (implicit default 0); second link explicitly points to 1
        source.WriteProperty(new ArrayProperty<StructProperty>("OutputLinks")
        {
            new StructProperty("SeqOpOutputLink", false,
                new ArrayProperty<StructProperty>("Links")
                {
                    new StructProperty("SeqOpOutputInputLink", false, new ObjectProperty(target, "LinkedOp")),
                    new StructProperty("SeqOpOutputInputLink", false, new ObjectProperty(target, "LinkedOp"), new IntProperty(1, "InputLinkIdx"))
                },
                new StrProperty("Out", "LinkDesc"))
        });
        KismetHelper.AddObjectToSequence(source, sequence, keepPositioning: true);
        KismetHelper.AddObjectToSequence(target, sequence, keepPositioning: true);

        var tempDir = Directory.CreateTempSubdirectory("SeqReviewTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "RemoveInputZero.pcc"));
        try
        {
            SelectSequence(window, sequence);
            typeof(SequenceEditorWPF).GetMethod("RemoveNamedLinkEntry", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [target, "InputLinks", 0]);
            FlushDispatcher();

            var remainingLinks = source.GetProperty<ArrayProperty<StructProperty>>("OutputLinks")[0]
                .GetProp<ArrayProperty<StructProperty>>("Links");
            Assert.HasCount(1, remainingLinks, "Incoming link with omitted default InputLinkIdx (0) must be removed.");
            Assert.AreEqual(0, remainingLinks[0].GetProp<IntProperty>("InputLinkIdx").Value,
                "Incoming link to Input 1 must be shifted down to Input 0.");
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void CorruptSavedViewJsonDoesNotThrowOrLeaveGraphDisabled()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("CorruptJson.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");
        var node = package.CreateExport("Node", "SeqAct_Log", indexed: false);
        KismetHelper.AddObjectToSequence(node, sequence, keepPositioning: true);

        var tempDir = Directory.CreateTempSubdirectory("SeqReviewTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "CorruptJson.pcc"));
        try
        {
            SelectSequence(window, sequence);
            string jsonPath = window.JSONpath;
            Directory.CreateDirectory(Path.GetDirectoryName(jsonPath)!);
            File.WriteAllText(jsonPath, "null");

            typeof(SequenceEditorWPF).GetMethod("LoadSequence", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [sequence, true]);

            var graph = (SequenceGraphEditor)typeof(SequenceEditorWPF)
                .GetField("graphEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Assert.IsTrue(graph.Enabled, "graphEditor must be re-enabled even if SavedView JSON is null/corrupt.");
            Assert.IsFalse(graph.UseWaitCursor);

            File.WriteAllText(jsonPath, "{ invalid json");
            typeof(SequenceEditorWPF).GetMethod("LoadSequence", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [sequence, true]);
            Assert.IsTrue(graph.Enabled);
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void CookedNodeWithOmittedLinkPropertiesAndCircleHitTestWorkSafely()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("CookedProps.pcc", MEGame.LE3);
        var seqRef = package.CreateExport("SequenceReference", "SequenceReference", indexed: false);
        seqRef.WriteProperty(new ObjectProperty(0, "oSequenceReference"));
        seqRef.WriteProperty(new ArrayProperty<StructProperty>("VariableLinks")
        {
            // Omits LinkDesc, ExpectedType, and bWriteable
            new StructProperty("SeqVarLink", false, new ArrayProperty<ObjectProperty>("LinkedVariables"))
        });
        seqRef.WriteProperty(new ArrayProperty<StructProperty>("OutputLinks")
        {
            // Omits LinkDesc and LinkedOp
            new StructProperty("SeqOpOutputLink", false, new ArrayProperty<StructProperty>("Links")
            {
                new StructProperty("SeqOpOutputInputLink", false)
            })
        });
        var varExport = package.CreateExport("SeqVar_Int", "SeqVar_Int", indexed: false);
        var frameExport = package.CreateExport("SequenceFrame", "SequenceFrame", indexed: false);

        using var graph = new SequenceGraphEditor(400, 300);
        // Verify camera layer z-order: backLayer (0), edgeLayer (1), nodeLayer (2)
        Assert.AreSame(graph.backLayer, graph.Camera.GetLayer(0));
        Assert.AreSame(graph.edgeLayer, graph.Camera.GetLayer(1));
        Assert.AreSame(graph.nodeLayer, graph.Camera.GetLayer(2));

        using var action = new SAction(seqRef, graph);
        // Setting IsSelected before Layout must not throw
        action.IsSelected = true;
        action.Layout(10, 20);
        Assert.HasCount(1, action.Varlinks);
        Assert.HasCount(1, action.Outlinks);

        using var sVar = new SVar(varExport, graph);
        Assert.IsTrue(sVar.Intersects(new RectangleF(SVar.RADIUS - 2, SVar.RADIUS - 2, 4, 4)));
        Assert.IsFalse(sVar.Intersects(new RectangleF(0, 0, 2, 2)), "Corner outside circle radius must not intersect.");

        using var sFrame = new SFrame(frameExport, graph);
        var titleBox = sFrame.ChildrenReference.OfType<PPath>().Last();
        Assert.IsNotNull(titleBox.Pen, "SFrame titleBox must have a non-null OutlinePen.");
    }

    [TestMethod]
    public void SequenceTreeTransferDoesNotHijackExistingDestinationSibling()
    {
        using var sourcePackage = MEPackageHandler.CreateMemoryEmptyPackage("SourceHijack.pcc", MEGame.LE3);
        using var destPackage = MEPackageHandler.CreateMemoryEmptyPackage("DestHijack.pcc", MEGame.LE3);

        var sourceParent = CreateSequence(sourcePackage, "Main_Sequence");
        var sourceSeq = CreateSequence(sourcePackage, "SubSeq", sourceParent);
        var sourceSibling = sourcePackage.CreateExport("SharedAction", "SeqAct_Log", indexed: false);
        KismetHelper.AddObjectToSequence(sourceSibling, sourceParent);
        // Link from sourceSeq to sourceSibling so Relinker encounters sourceSibling
        KismetHelper.CreateNewOutputLink(sourceSeq, "Out", sourceSibling);

        var destOtherParent = CreateSequence(destPackage, "Main_Sequence");
        var destExistingSibling = destPackage.CreateExport("SharedAction", "SeqAct_Log", indexed: false);
        KismetHelper.AddObjectToSequence(destExistingSibling, destOtherParent);
        var destTarget = CreateSequence(destPackage, "TargetSeq");

        using var cache = new PackageCache();
        var rop = new RelinkerOptionsPackage(cache);
        SequenceTreeTransfer.Copy(sourceSeq, destTarget, rop);

        Assert.AreSame(destOtherParent, destExistingSibling.Parent,
            "Pre-existing export in destination package must not be reparented into drop target.");
        Assert.AreEqual(destOtherParent.UIndex, destExistingSibling.GetProperty<ObjectProperty>("ParentSequence").Value);
        var targetObjs = destTarget.GetProperty<ArrayProperty<ObjectProperty>>("SequenceObjects").Select(o => o.Value).ToList();
        Assert.IsFalse(targetObjs.Contains(destExistingSibling.UIndex),
            "Pre-existing export in destination package must not be added to drop target's SequenceObjects.");
    }

    [TestMethod]
    public void TrashSequenceTreeExportClearsIncomingLinksToDescendants()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("TrashDescendantLinks.pcc", MEGame.LE3);
        var root = CreateSequence(package, "Main_Sequence");
        var toTrash = CreateSequence(package, "ToTrash", root);
        var nestedAction = package.CreateExport("NestedAction", "SeqAct_Log", indexed: false);
        KismetHelper.AddObjectToSequence(nestedAction, toTrash);
        var nestedVar = package.CreateExport("NestedVar", "SeqVar_Int", indexed: false);
        KismetHelper.AddObjectToSequence(nestedVar, toTrash);

        var survivor = package.CreateExport("Survivor", "SeqAct_Log", indexed: false);
        KismetHelper.AddObjectToSequence(survivor, root);
        KismetHelper.CreateNewOutputLink(survivor, "Out", nestedAction);
        survivor.WriteProperty(new ArrayProperty<StructProperty>("VariableLinks")
        {
            new StructProperty("SeqVarLink", false,
                new ArrayProperty<ObjectProperty>("LinkedVariables") { new ObjectProperty(nestedVar) },
                new StrProperty("Var", "LinkDesc"))
        });

        SequenceEditorWPF.TrashSequenceTreeExport(toTrash);

        Assert.IsEmpty(KismetHelper.GetOutputLinksOfNode(survivor)[0],
            "Incoming output link to a descendant of a trashed sequence must be cleared.");
        Assert.IsEmpty(survivor.GetProperty<ArrayProperty<StructProperty>>("VariableLinks")[0]
            .GetProp<ArrayProperty<ObjectProperty>>("LinkedVariables"),
            "Incoming variable link to a descendant of a trashed sequence must be cleared.");
    }

    [TestMethod]
    public void SequencePanelFilterMatchesNumericNamesAndRestrictsHashPrefixToExactUIndex()
    {
        Assert.IsTrue(SequencePanelFilter.Matches("BioA_Nor_200", 55, "200"),
            "Plain numeric filter should match names containing those digits.");
        Assert.IsTrue(SequencePanelFilter.Matches("BioA_Nor_100", 200, "200"),
            "Plain numeric filter should still match exact UIndex.");
        Assert.IsFalse(SequencePanelFilter.Matches("BioA_Nor_200", 55, "#200"),
            "Hash-prefixed numeric filter must match only exact UIndex.");
        Assert.IsTrue(SequencePanelFilter.Matches("BioA_Nor_100", 200, "#200"));
        Assert.IsFalse(SequencePanelFilter.Matches("Main_Sequence", 55, "#"),
            "Bare '#' must not match display labels without '#'.");
        Assert.IsFalse(SequencePanelFilter.Matches("Main_Sequence", 55, ":"),
            "Bare ':' must not match display labels without ':'.");
    }

    [STATestMethod]
    public void LeftClickOnMultiSelectedNodeCollapsesSelectionWithoutDrag()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("LeftClickCollapse.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");
        var nodeA = package.CreateExport("NodeA", "SeqAct_Log", indexed: false);
        var nodeB = package.CreateExport("NodeB", "SeqAct_Log", indexed: false);
        KismetHelper.AddObjectToSequence(nodeA, sequence, keepPositioning: true);
        KismetHelper.AddObjectToSequence(nodeB, sequence, keepPositioning: true);

        var tempDir = Directory.CreateTempSubdirectory("SeqReviewTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "LeftClickCollapse.pcc"));
        try
        {
            SelectSequence(window, sequence);
            var list = (ListBox)window.FindName("CurrentObjects_ListBox");
            var sA = window.CurrentObjects.Single(o => o.Export == nodeA);
            var sB = window.CurrentObjects.Single(o => o.Export == nodeB);
            list.SelectedItems.Add(sA);
            list.SelectedItems.Add(sB);
            FlushDispatcher();
            Assert.HasCount(2, window.SelectedObjects);

            // Middle-click must NOT collapse selection
            sA.PosAtDragStart = sA.GlobalFullBounds;
            var middleClick = new PInputEventArgs(new PInputManager(),
                new Forms.MouseEventArgs(Forms.MouseButtons.Middle, 1, 0, 0, 0), PInputType.Click);
            sA.OnClick(middleClick);
            FlushDispatcher();
            Assert.HasCount(2, window.SelectedObjects);

            // Left-click without drag MUST collapse selection to sA
            var leftClick = new PInputEventArgs(new PInputManager(),
                new Forms.MouseEventArgs(Forms.MouseButtons.Left, 1, 0, 0, 0), PInputType.Click);
            sA.OnClick(leftClick);
            FlushDispatcher();
            Assert.HasCount(1, window.SelectedObjects);
            Assert.AreSame(sA, window.SelectedObjects[0]);
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    private static ExportEntry CreateSequence(IMEPackage package, string name, ExportEntry parent = null)
    {
        var sequence = package.CreateExport(name, "Sequence", indexed: false);
        sequence.WriteProperty(new ArrayProperty<ObjectProperty>("SequenceObjects"));
        if (parent != null)
        {
            KismetHelper.AddObjectToSequence(sequence, parent);
        }
        return sequence;
    }

    private static SequenceEditorWPF CreateWindow(IMEPackage package, string currentFile)
    {
        var window = new SequenceEditorWPF(enableRecents: false, loadCustomSources: false)
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -10000,
            Top = -10000,
            CurrentFile = currentFile
        };
        typeof(WPFBase).GetProperty(nameof(WPFBase.Pcc))!.SetValue(window, package);
        ((MenuItem)window.FindName("AutoSaveView_MenuItem")).IsChecked = false;
        typeof(SequenceEditorWPF).GetMethod("LoadSequences", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, null);
        window.Show();
        FlushDispatcher();
        return window;
    }

    private static void SelectSequence(SequenceEditorWPF window, ExportEntry sequence)
    {
        window.SelectedItem = window.TreeViewRootNodes.Single(root => root.Entry == sequence);
        FlushDispatcher();
        Assert.AreSame(sequence, window.SelectedSequence);
    }

    private static void InitializeApplication()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(SequenceEditorWPF).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static void CloseWindow(SequenceEditorWPF window)
    {
        window.DisposeEmbeddedContent();
        window.Close();
        FlushDispatcher();
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private sealed class SettingsPersistenceScope : IDisposable
    {
        private readonly FieldInfo loaded = typeof(Settings).GetField("Loaded", BindingFlags.Static | BindingFlags.NonPublic)!;
        private readonly object previousValue;
        private readonly bool previousAutoSave = Settings.SequenceEditor_AutoSaveViewV2;
        private readonly bool previousOutputNumbers = Settings.SequenceEditor_ShowOutputNumbers;
        private readonly bool previousUseSavedViews = Settings.SequenceEditor_UseSavedViews;

        public SettingsPersistenceScope()
        {
            previousValue = loaded.GetValue(null);
            loaded.SetValue(null, false);
            Settings.SequenceEditor_UseSavedViews = true;
        }

        public void Dispose()
        {
            Settings.SequenceEditor_AutoSaveViewV2 = previousAutoSave;
            Settings.SequenceEditor_ShowOutputNumbers = previousOutputNumbers;
            Settings.SequenceEditor_UseSavedViews = previousUseSavedViews;
            loaded.SetValue(null, previousValue);
        }
    }
}
