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
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorer.Tools.SequenceObjects;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Piccolo;
using Piccolo.Event;
using Piccolo.Nodes;

namespace LegendaryExplorer.Tests.Tools.SequenceEditor;

[TestClass]
public class SequenceBreakConnectionTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void BreakButtonsAppearOnlyNextToConnectedPinsAcrossAllConnectionTypes()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("BreakButtonsPresence.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");

        var evt = CreateEvent(sequence, "EventA");
        var actionA = CreateAction(sequence, "ActionA", ["In"], ["OutA", "UnusedOut"]);
        var actionB = CreateAction(sequence, "ActionB", ["In", "UnusedIn"], ["OutB"]);
        var varObj = CreateIntVar(sequence, "VarA", 42);

        AddVarLink(actionA, "ConnectedVar", varObj);
        AddVarLink(actionA, "EmptyVar");
        AddEventLink(actionA, "ConnectedEvt", evt);
        AddEventLink(actionA, "EmptyEvt");
        AddVarLink(evt, "EventVar", varObj);
        AddVarLink(evt, "EmptyEventVar");

        AddOutputLinkTarget(evt, 0, actionA, 0);
        AddOutputLinkTarget(actionA, 0, actionB, 0);

        var tempDir = Directory.CreateTempSubdirectory("SeqBreakTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "BreakButtonsPresence.pcc"));
        try
        {
            SelectSequence(window, sequence);

            var sEvent = (SEvent)Node(window, evt);
            var sActionA = (SAction)Node(window, actionA);
            var sActionB = (SAction)Node(window, actionB);
            var sVar = (SVar)Node(window, varObj);

            // SEvent has incoming event connection, 1 connected output, and 1 connected var (not EmptyEventVar)
            Assert.IsTrue(HasBreakButton(sEvent, SequenceConnectionKind.EventIncoming, -1));
            Assert.IsTrue(HasBreakButton(sEvent, SequenceConnectionKind.Output, 0));
            Assert.IsTrue(HasBreakButton(sEvent, SequenceConnectionKind.Variable, 0));
            Assert.IsFalse(HasBreakButton(sEvent, SequenceConnectionKind.Variable, 1));
            Assert.AreEqual(3, sEvent.BreakLinkButtons.Count);

            // ActionA has 1 connected input, 1 connected output (not UnusedOut), 1 connected var (not EmptyVar), 1 connected event (not EmptyEvt)
            Assert.IsTrue(HasBreakButton(sActionA, SequenceConnectionKind.Input, 0));
            Assert.IsTrue(HasBreakButton(sActionA, SequenceConnectionKind.Output, 0));
            Assert.IsFalse(HasBreakButton(sActionA, SequenceConnectionKind.Output, 1));
            Assert.IsTrue(HasBreakButton(sActionA, SequenceConnectionKind.Variable, 0));
            Assert.IsFalse(HasBreakButton(sActionA, SequenceConnectionKind.Variable, 1));
            Assert.IsTrue(HasBreakButton(sActionA, SequenceConnectionKind.Event, 0));
            Assert.IsFalse(HasBreakButton(sActionA, SequenceConnectionKind.Event, 1));
            Assert.AreEqual(4, sActionA.BreakLinkButtons.Count);

            // ActionB has 1 connected input (not UnusedIn), and 0 connected outputs
            Assert.IsTrue(HasBreakButton(sActionB, SequenceConnectionKind.Input, 0));
            Assert.IsFalse(HasBreakButton(sActionB, SequenceConnectionKind.Input, 1));
            Assert.IsFalse(HasBreakButton(sActionB, SequenceConnectionKind.Output, 0));
            Assert.AreEqual(1, sActionB.BreakLinkButtons.Count);

            // SVar has incoming variable connections
            Assert.IsTrue(HasBreakButton(sVar, SequenceConnectionKind.VariableIncoming, -1));
            Assert.AreEqual(1, sVar.BreakLinkButtons.Count);
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void SingleConnectionBreaksImmediatelyWithoutPromptAcrossAllConnectionTypes()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("BreakSingle.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");

        var evt1 = CreateEvent(sequence, "Event1");
        var evt2 = CreateEvent(sequence, "Event2");
        var action1 = CreateAction(sequence, "Action1", ["In"], ["Out"]);
        var action2 = CreateAction(sequence, "Action2", ["In"], ["Out"]);
        var action3 = CreateAction(sequence, "Action3", ["In"], ["Out"]);
        var var1 = CreateIntVar(sequence, "Var1", 1);
        var var2 = CreateIntVar(sequence, "Var2", 2);

        AddOutputLinkTarget(action1, 0, action2, 0);
        AddOutputLinkTarget(action2, 0, action3, 0);
        AddVarLink(action1, "V1", var1);
        AddVarLink(action2, "V2", var2);
        AddEventLink(action1, "E1", evt1);
        AddEventLink(action2, "E2", evt2);

        var tempDir = Directory.CreateTempSubdirectory("SeqBreakTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "BreakSingle.pcc"));
        int promptCount = 0;
        window.BreakConnectionChoicePromptOverride = (_, _, _, _) =>
        {
            promptCount++;
            return null;
        };

        try
        {
            SelectSequence(window, sequence);

            // 1. Break Output link on Action1
            ClickBreakButton(Node(window, action1), SequenceConnectionKind.Output, 0);
            NotifyExportChanges(window, action1);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(((SAction)Node(window, action1)).Outlinks[0].Links);
            Assert.IsFalse(HasBreakButton(Node(window, action1), SequenceConnectionKind.Output, 0));

            // 2. Break Input link on Action3 (removes Action2 -> Action3)
            ClickBreakButton(Node(window, action3), SequenceConnectionKind.Input, 0);
            NotifyExportChanges(window, action2);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(((SAction)Node(window, action2)).Outlinks[0].Links);
            Assert.IsFalse(HasBreakButton(Node(window, action3), SequenceConnectionKind.Input, 0));

            // 3. Break Variable link from Action1
            ClickBreakButton(Node(window, action1), SequenceConnectionKind.Variable, 0);
            NotifyExportChanges(window, action1);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(((SAction)Node(window, action1)).Varlinks[0].Links);
            Assert.IsFalse(HasBreakButton(Node(window, var1), SequenceConnectionKind.VariableIncoming, -1));

            // 4. Break Incoming Variable link on Var2 (removes Action2 -> Var2)
            ClickBreakButton(Node(window, var2), SequenceConnectionKind.VariableIncoming, -1);
            NotifyExportChanges(window, action2);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(((SAction)Node(window, action2)).Varlinks[0].Links);
            Assert.IsFalse(HasBreakButton(Node(window, var2), SequenceConnectionKind.VariableIncoming, -1));

            // 5. Break Event link from Action1
            ClickBreakButton(Node(window, action1), SequenceConnectionKind.Event, 0);
            NotifyExportChanges(window, action1);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(((SAction)Node(window, action1)).EventLinks[0].Links);
            Assert.IsFalse(HasBreakButton(Node(window, evt1), SequenceConnectionKind.EventIncoming, -1));

            // 6. Break Incoming Event link on Event2 (removes Action2 -> Event2)
            ClickBreakButton(Node(window, evt2), SequenceConnectionKind.EventIncoming, -1);
            NotifyExportChanges(window, action2);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(((SAction)Node(window, action2)).EventLinks[0].Links);
            Assert.IsFalse(HasBreakButton(Node(window, evt2), SequenceConnectionKind.EventIncoming, -1));
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void MultipleConnectionsPromptAllowsBreakingOneAllOrCancelling()
    {
        InitializeApplication();
        using var settingsPersistence = new SettingsPersistenceScope();
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("BreakMultiple.pcc", MEGame.LE3);
        var sequence = CreateSequence(package, "Main");

        var source1 = CreateAction(sequence, "Source1", ["In"], ["OutA", "OutB"]);
        var source2 = CreateAction(sequence, "Source2", ["In"], ["Out"]);
        var target1 = CreateAction(sequence, "Target1", ["In0", "In1"], ["Out"]);
        var target2 = CreateAction(sequence, "Target2", ["In"], ["Out"]);
        var var1 = CreateIntVar(sequence, "Var1", 10);
        var var2 = CreateIntVar(sequence, "Var2", 20);
        var evt1 = CreateEvent(sequence, "Evt1");
        var evt2 = CreateEvent(sequence, "Evt2");

        // Source1.OutA -> Target1.In0 and Target2.In
        AddOutputLinkTarget(source1, 0, target1, 0);
        AddOutputLinkTarget(source1, 0, target2, 0);
        // Source1.OutB -> Target1.In0 and Source2.Out -> Target1.In0 and Source2.Out -> Target1.In1
        AddOutputLinkTarget(source1, 1, target1, 0);
        AddOutputLinkTarget(source2, 0, target1, 0);
        AddOutputLinkTarget(source2, 0, target1, 1);

        // Source1 var pin connected to both var1 and var2; Source2 var pin connected to var1
        AddVarLink(source1, "Items", var1, var2);
        AddVarLink(source2, "OtherItem", var1);

        // Source1 event pin connected to both evt1 and evt2; Source2 event pin connected to evt1
        AddEventLink(source1, "Events", evt1, evt2);
        AddEventLink(source2, "OtherEvent", evt1);

        var tempDir = Directory.CreateTempSubdirectory("SeqBreakTests-");
        var window = CreateWindow(package, Path.Combine(tempDir.FullName, "BreakMultiple.pcc"));
        try
        {
            SelectSequence(window, sequence);

            // --- Output pin with 2 links: Cancel, then Break Specific, then re-add and Break All ---
            IReadOnlyList<ChoiceOption<int>> capturedOptions = null;
            window.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return null; // Cancel
            };
            ClickBreakButton(Node(window, source1), SequenceConnectionKind.Output, 0);
            Assert.IsNotNull(capturedOptions);
            Assert.AreEqual(3, capturedOptions.Count);
            Assert.AreEqual(-1, capturedOptions[^1].Value);
            CollectionAssert.AreEqual(new[] { target1.UIndex, target2.UIndex }, ((SAction)Node(window, source1)).Outlinks[0].Links);

            // Break only the first output link (Target1)
            window.BreakConnectionChoicePromptOverride = (_, _, _, _) => 0;
            ClickBreakButton(Node(window, source1), SequenceConnectionKind.Output, 0);
            NotifyExportChanges(window, source1);
            CollectionAssert.AreEqual(new[] { target2.UIndex }, ((SAction)Node(window, source1)).Outlinks[0].Links);

            // Re-add Target1 so OutA has 2 links again, then Break All
            AddOutputLinkTarget(source1, 0, target1, 0);
            NotifyExportChanges(window, source1);
            window.BreakConnectionChoicePromptOverride = (_, _, _, _) => -1;
            ClickBreakButton(Node(window, source1), SequenceConnectionKind.Output, 0);
            NotifyExportChanges(window, source1);
            Assert.IsEmpty(((SAction)Node(window, source1)).Outlinks[0].Links);

            // --- Input pin (Target1.In0) with 2 incoming links from Source1.OutB and Source2.Out: Break All ---
            // Must NOT touch Source2.Out -> Target1.In1!
            window.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return -1;
            };
            ClickBreakButton(Node(window, target1), SequenceConnectionKind.Input, 0);
            NotifyExportChanges(window, source1, source2);
            Assert.AreEqual(3, capturedOptions.Count);
            Assert.IsEmpty(((SAction)Node(window, source1)).Outlinks[1].Links);
            CollectionAssert.AreEqual(new[] { target1.UIndex }, ((SAction)Node(window, source2)).Outlinks[0].Links);
            CollectionAssert.AreEqual(new[] { 1 }, ((SAction)Node(window, source2)).Outlinks[0].InputIndices);

            // --- Variable incoming on Var1 (from Source1 and Source2): Break All ---
            window.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return -1;
            };
            ClickBreakButton(Node(window, var1), SequenceConnectionKind.VariableIncoming, -1);
            NotifyExportChanges(window, source1, source2);
            Assert.AreEqual(3, capturedOptions.Count);
            CollectionAssert.AreEqual(new[] { var2.UIndex }, ((SAction)Node(window, source1)).Varlinks[0].Links);
            Assert.IsEmpty(((SAction)Node(window, source2)).Varlinks[0].Links);

            // --- Event outgoing on Source1 (Evt1 and Evt2): Break specific second one, keeping first ---
            window.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return 1;
            };
            ClickBreakButton(Node(window, source1), SequenceConnectionKind.Event, 0);
            NotifyExportChanges(window, source1);
            Assert.AreEqual(3, capturedOptions.Count);
            CollectionAssert.AreEqual(new[] { evt1.UIndex }, ((SAction)Node(window, source1)).EventLinks[0].Links);

            // --- Event incoming on Evt1 (from Source1 and Source2): Break All ---
            window.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return -1;
            };
            ClickBreakButton(Node(window, evt1), SequenceConnectionKind.EventIncoming, -1);
            NotifyExportChanges(window, source1, source2);
            Assert.AreEqual(3, capturedOptions.Count);
            Assert.IsEmpty(((SAction)Node(window, source1)).EventLinks[0].Links);
            Assert.IsEmpty(((SAction)Node(window, source2)).EventLinks[0].Links);
        }
        finally
        {
            CloseWindow(window);
            tempDir.Delete(recursive: true);
        }
    }

    private static bool HasBreakButton(SObj node, SequenceConnectionKind kind, int pinIndex) =>
        node.BreakLinkButtons.Any(b => b.Request.Kind == kind && b.Request.PinIndex == pinIndex);

    private static void ClickBreakButton(SObj node, SequenceConnectionKind kind, int pinIndex)
    {
        PPath button = node.BreakLinkButtons.Single(b => b.Request.Kind == kind && b.Request.PinIndex == pinIndex).Button;
        var inputManager = new PInputManager();
        var mouseEvent = new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 0, 0, 0);
        var inputEvent = new PInputEventArgs(inputManager, mouseEvent, PInputType.Click);
        button.OnClick(inputEvent);
        FlushDispatcher();
    }

    private static ExportEntry CreateSequence(IMEPackage package, string name)
    {
        var sequence = package.CreateExport(name, "Sequence", indexed: false);
        sequence.WriteProperty(new ArrayProperty<ObjectProperty>("SequenceObjects"));
        return sequence;
    }

    private static ExportEntry CreateAction(ExportEntry sequence, string name, string[] inputDescs, string[] outputDescs)
    {
        var node = sequence.FileRef.CreateExport(name, "SeqAct_Log", indexed: false);
        var inputs = new ArrayProperty<StructProperty>("InputLinks");
        foreach (string desc in inputDescs)
        {
            inputs.Add(new StructProperty("SeqOpInputLink", false, new StrProperty(desc, "LinkDesc")));
        }
        node.WriteProperty(inputs);

        var outputs = new ArrayProperty<StructProperty>("OutputLinks");
        foreach (string desc in outputDescs)
        {
            outputs.Add(new StructProperty("SeqOpOutputLink", false,
                new ArrayProperty<StructProperty>("Links"),
                new StrProperty(desc, "LinkDesc")));
        }
        node.WriteProperty(outputs);
        KismetHelper.AddObjectToSequence(node, sequence, keepPositioning: true);
        return node;
    }

    private static ExportEntry CreateEvent(ExportEntry sequence, string name)
    {
        var evt = sequence.FileRef.CreateExport(name, "SeqEvent_SequenceActivated", indexed: false);
        var outputs = new ArrayProperty<StructProperty>("OutputLinks");
        outputs.Add(new StructProperty("SeqOpOutputLink", false,
            new ArrayProperty<StructProperty>("Links"),
            new StrProperty("Out", "LinkDesc")));
        evt.WriteProperty(outputs);
        KismetHelper.AddObjectToSequence(evt, sequence, keepPositioning: true);
        return evt;
    }

    private static ExportEntry CreateIntVar(ExportEntry sequence, string name, int value)
    {
        var v = sequence.FileRef.CreateExport(name, "SeqVar_Int", indexed: false);
        v.WriteProperty(new IntProperty(value, "IntValue"));
        KismetHelper.AddObjectToSequence(v, sequence, keepPositioning: true);
        return v;
    }

    private static void AddOutputLinkTarget(ExportEntry source, int outputPinIndex, ExportEntry target, int targetInputIndex)
    {
        var outputs = source.GetProperty<ArrayProperty<StructProperty>>("OutputLinks");
        var links = outputs[outputPinIndex].GetProp<ArrayProperty<StructProperty>>("Links");
        links.Add(new StructProperty("SeqOpOutputInputLink", false,
            new ObjectProperty(target, "LinkedOp"),
            new IntProperty(targetInputIndex, "InputLinkIdx")));
        source.WriteProperty(outputs);
    }

    private static void AddVarLink(ExportEntry owner, string desc, params ExportEntry[] targets)
    {
        var varLinks = owner.GetProperty<ArrayProperty<StructProperty>>("VariableLinks")
                       ?? new ArrayProperty<StructProperty>("VariableLinks");
        var linkedVars = new ArrayProperty<ObjectProperty>("LinkedVariables");
        foreach (ExportEntry target in targets)
        {
            linkedVars.Add(new ObjectProperty(target));
        }
        varLinks.Add(new StructProperty("SeqVarLink", false,
            new ObjectProperty(0, "ExpectedType"),
            linkedVars,
            new StrProperty(desc, "LinkDesc"),
            new BoolProperty(false, "bWriteable")));
        owner.WriteProperty(varLinks);
    }

    private static void AddEventLink(ExportEntry owner, string desc, params ExportEntry[] targets)
    {
        var eventLinks = owner.GetProperty<ArrayProperty<StructProperty>>("EventLinks")
                         ?? new ArrayProperty<StructProperty>("EventLinks");
        var linkedEvents = new ArrayProperty<ObjectProperty>("LinkedEvents");
        foreach (ExportEntry target in targets)
        {
            linkedEvents.Add(new ObjectProperty(target));
        }
        eventLinks.Add(new StructProperty("SeqEventLink", false,
            linkedEvents,
            new StrProperty(desc, "LinkDesc")));
        owner.WriteProperty(eventLinks);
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

    private static void NotifyExportChanges(SequenceEditorWPF window, params ExportEntry[] exports)
    {
        window.HandleUpdate(exports.Select(export => new PackageUpdate(PackageChange.ExportData, export.UIndex)).ToList());
        FlushDispatcher();
    }

    private static SObj Node(SequenceEditorWPF window, ExportEntry export) =>
        window.CurrentObjects.Single(obj => obj.Export == export);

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
