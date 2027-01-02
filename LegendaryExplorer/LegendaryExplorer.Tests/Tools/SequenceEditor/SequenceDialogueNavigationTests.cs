using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorer.Tools.Sequence_Editor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.SequenceEditor;

[TestClass]
public class SequenceDialogueNavigationTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SequenceTreeResolutionMatchesConversationSequencesAndIgnoresGameplaySequences()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("DialogueNavSeq.pcc", MEGame.LE3);
        var mainSeq = CreateSequence(package, "Main_Sequence");

        var convPkg = package.CreateExport("cit_test_d", "Package", indexed: false);
        var conv = package.CreateExport("cit_test_d_dlg", "BioConversation", convPkg, indexed: false);
        var nodeSeq = CreateSequence(package, "Node_Data_Sequence", parent: convPkg);
        var nestedSubSeq = CreateSequence(package, "Nested_Cutscene", parent: nodeSeq);
        conv.WriteProperty(new ObjectProperty(nodeSeq, "MatineeSequence"));

        var seqRef = package.CreateExport("SequenceReference", "SequenceReference", indexed: false);
        KismetHelper.AddObjectToSequence(seqRef, mainSeq);
        var referencedNodeSeq = CreateSequence(package, "Ref_Node_Data_Sequence", parent: seqRef);
        seqRef.WriteProperty(new ObjectProperty(referencedNodeSeq, "oSequenceReference"));
        var conv2 = package.CreateExport("cit_test2_d_dlg", "BioConversation", indexed: false);
        conv2.WriteProperty(new ObjectProperty(referencedNodeSeq, "MatineeSequence"));

        Assert.IsFalse(SequenceDialogueNavigation.TryResolveForSequence(mainSeq, out _));

        Assert.IsTrue(SequenceDialogueNavigation.TryResolveForSequence(nodeSeq, out var nodeSeqTarget));
        Assert.AreSame(conv, nodeSeqTarget.ConversationExport);
        Assert.IsNull(nodeSeqTarget.NodeExportId);

        Assert.IsTrue(SequenceDialogueNavigation.TryResolveForSequence(nestedSubSeq, out var nestedTarget));
        Assert.AreSame(conv, nestedTarget.ConversationExport);
        Assert.IsNull(nestedTarget.NodeExportId);

        Assert.IsTrue(SequenceDialogueNavigation.TryResolveForSequence(seqRef, out var seqRefTarget));
        Assert.AreSame(conv2, seqRefTarget.ConversationExport);
        Assert.IsNull(seqRefTarget.NodeExportId);
    }

    [TestMethod]
    public void FourDialogueNodesResolveToExactConversationAndNodeExportId()
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("DialogueNavNodes.pcc", MEGame.LE3);
        var mainSeq = CreateSequence(package, "Main_Sequence");
        var gameplayInterp = CreateSequenceObject(mainSeq, "SeqAct_Interp");
        var gameplayInterpData = CreateSequenceObject(mainSeq, "InterpData");
        LinkInterpData(gameplayInterp, gameplayInterpData);

        var convPkg = package.CreateExport("cit_nav_d", "Package", indexed: false);
        var conv = package.CreateExport("cit_nav_d_dlg", "BioConversation", convPkg, indexed: false);
        conv.WriteProperty(new IntProperty(7001, "m_nResRefID"));
        var nodeSeq = CreateSequence(package, "Node_Data_Sequence", parent: convPkg);
        conv.WriteProperty(new ObjectProperty(nodeSeq, "MatineeSequence"));

        // Line 101: ConvNode -> SeqAct_Interp -> EndCurrentConvNode (+ InterpData)
        var convNode101 = CreateConvNode(nodeSeq, nodeId: 101, convResRefId: 7001);
        var interp101 = CreateSequenceObject(nodeSeq, "SeqAct_Interp");
        var interpData101 = CreateSequenceObject(nodeSeq, "InterpData");
        var end101 = CreateSequenceObject(nodeSeq, "BioSeqAct_EndCurrentConvNode");
        KismetHelper.CreateNewOutputLink(convNode101, "Out", interp101);
        LinkInterpData(interp101, interpData101);
        KismetHelper.CreateNewOutputLink(interp101, "Completed", end101);

        // Line 202: ConvNode -> Delay -> SeqAct_Interp -> Delay -> EndCurrentConvNode (+ InterpData)
        var convNode202 = CreateConvNode(nodeSeq, nodeId: 202, convResRefId: 7001);
        var delayBefore = CreateSequenceObject(nodeSeq, "SeqAct_Delay");
        var interp202 = CreateSequenceObject(nodeSeq, "SeqAct_Interp");
        var interpData202 = CreateSequenceObject(nodeSeq, "InterpData");
        var delayAfter = CreateSequenceObject(nodeSeq, "SeqAct_Delay");
        var end202 = CreateSequenceObject(nodeSeq, "BioSeqAct_EndCurrentConvNode");
        KismetHelper.CreateNewOutputLink(convNode202, "Out", delayBefore);
        KismetHelper.CreateNewOutputLink(delayBefore, "Finished", interp202);
        LinkInterpData(interp202, interpData202);
        KismetHelper.CreateNewOutputLink(interp202, "Completed", delayAfter);
        KismetHelper.CreateNewOutputLink(delayAfter, "Finished", end202);

        // Line 303: ConvNode -> EndCurrentConvNode directly (no Interp)
        var convNode303 = CreateConvNode(nodeSeq, nodeId: 303, convResRefId: 7001);
        var end303 = CreateSequenceObject(nodeSeq, "BioSeqAct_EndCurrentConvNode");
        KismetHelper.CreateNewOutputLink(convNode303, "Out", end303);

        // Line 404: ConvNode -> Nested Subsequence (SequenceActivated -> Interp -> EndCurrentConvNode + InterpData)
        var convNode404 = CreateConvNode(nodeSeq, nodeId: 404, convResRefId: 7001);
        var subSeq = CreateSequence(package, "Line404_SubSeq", parent: nodeSeq);
        var seqActivated = CreateSequenceObject(subSeq, "SeqEvent_SequenceActivated");
        var interp404 = CreateSequenceObject(subSeq, "SeqAct_Interp");
        var interpData404 = CreateSequenceObject(subSeq, "InterpData");
        var end404 = CreateSequenceObject(subSeq, "BioSeqAct_EndCurrentConvNode");
        KismetHelper.CreateNewOutputLink(convNode404, "Out", subSeq);
        KismetHelper.CreateNewOutputLink(seqActivated, "Out", interp404);
        LinkInterpData(interp404, interpData404);
        KismetHelper.CreateNewOutputLink(interp404, "Completed", end404);

        // Gameplay interp/interpdata must not match
        Assert.IsFalse(SequenceDialogueNavigation.TryResolveForNode(gameplayInterp, out _));
        Assert.IsFalse(SequenceDialogueNavigation.TryResolveForNode(gameplayInterpData, out _));

        AssertResolvesNode(convNode101, conv, 101);
        AssertResolvesNode(interp101, conv, 101);
        AssertResolvesNode(interpData101, conv, 101);
        AssertResolvesNode(end101, conv, 101);

        AssertResolvesNode(convNode202, conv, 202);
        AssertResolvesNode(interp202, conv, 202);
        AssertResolvesNode(interpData202, conv, 202);
        AssertResolvesNode(end202, conv, 202);

        AssertResolvesNode(convNode303, conv, 303);
        AssertResolvesNode(end303, conv, 303);

        AssertResolvesNode(interp404, conv, 404);
        AssertResolvesNode(interpData404, conv, 404);
        AssertResolvesNode(end404, conv, 404);
    }

    [TestMethod]
    public void CrossFileLE1LocIntSequenceResolvesBaseFileBioConversation()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"LEX_DialogueNav_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string basePath = Path.Combine(tempDir, "BIOA_TEST_DSG.pcc");
            string locPath = Path.Combine(tempDir, "BIOA_TEST_DSG_LOC_INT.pcc");

            using (var basePkg = MEPackageHandler.CreateMemoryEmptyPackage(basePath, MEGame.LE1))
            {
                var convPkg = basePkg.CreateExport("test_joker_N", "Package", indexed: false);
                var seqImport = basePkg.GetEntryOrAddImport("test_joker_N.Node_Data_Sequence", "Sequence", "Engine");
                var conv = basePkg.CreateExport("test_joker_dlg", "BioConversation", convPkg, indexed: false);
                conv.WriteProperty(new IntProperty(8821, "m_nResRefID"));
                conv.WriteProperty(new ObjectProperty(seqImport.UIndex, "m_pEvtSystemSeq"));
                basePkg.Save(basePath);
            }

            using (var locPkg = MEPackageHandler.CreateMemoryEmptyPackage(locPath, MEGame.LE1))
            {
                var seqPkg = locPkg.CreateExport("test_joker_N", "Package", indexed: false);
                var nodeSeq = CreateSequence(locPkg, "Node_Data_Sequence", parent: seqPkg);
                var convNode = CreateConvNode(nodeSeq, nodeId: 55, convResRefId: 8821);
                var interp = CreateSequenceObject(nodeSeq, "SeqAct_Interp");
                var interpData = CreateSequenceObject(nodeSeq, "InterpData");
                var endNode = CreateSequenceObject(nodeSeq, "BioSeqAct_EndCurrentConvNode");
                KismetHelper.CreateNewOutputLink(convNode, "Out", interp);
                LinkInterpData(interp, interpData);
                KismetHelper.CreateNewOutputLink(interp, "Completed", endNode);
                locPkg.Save(locPath);
            }

            using var loadedLoc = MEPackageHandler.OpenMEPackage(locPath, forceLoadFromDisk: true);
            var loadedSeq = loadedLoc.Exports.Single(e => e.ObjectName.Name == "Node_Data_Sequence");
            var loadedInterpData = loadedLoc.Exports.Single(e => e.ClassName == "InterpData");
            var loadedEnd = loadedLoc.Exports.Single(e => e.ClassName == "BioSeqAct_EndCurrentConvNode");

            Assert.IsTrue(SequenceDialogueNavigation.TryResolveForSequence(loadedSeq, out var seqTarget));
            Assert.IsTrue(SequenceDialogueNavigation.TryMaterializeConversationExport(seqTarget, out var seqConv, out var seqOpenedPkg));
            using (seqOpenedPkg)
            {
                Assert.AreEqual("test_joker_dlg", seqConv.ObjectName.Instanced);
                Assert.IsNull(seqTarget.NodeExportId);
            }

            Assert.IsTrue(SequenceDialogueNavigation.TryResolveForNode(loadedInterpData, out var interpDataTarget));
            Assert.AreEqual(55, interpDataTarget.NodeExportId);

            Assert.IsTrue(SequenceDialogueNavigation.TryResolveForNode(loadedEnd, out var endTarget));
            Assert.AreEqual(55, endTarget.NodeExportId);
            Assert.IsTrue(SequenceDialogueNavigation.TryMaterializeConversationExport(endTarget, out var endConv, out var endOpenedPkg));
            using (endOpenedPkg)
            {
                Assert.AreEqual("test_joker_dlg", endConv.ObjectName.Instanced);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [STATestMethod]
    public void DialogueEditorSelectByExportIdFocusesMatchingEntryAndReplyNodes()
    {
        EnsureWpfApplicationResources();

        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DialogueEditorFocusExportIdTest.pcc", MEGame.LE3);
        ExportEntry convExport = CreateConversationWithExportIds(package, "focus_test_dlg", [11, 22, 33], [44, 55]);

        var conversation = new ConversationExtended(convExport);
        conversation.LoadConversation(detailedParse: false);
        conversation.IsFirstParsed = true;

        var editor = (DialogueEditorWindow)Activator.CreateInstance(
            typeof(DialogueEditorWindow),
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            [false],
            null)!;
        editor.ShowActivated = false;
        editor.ShowInTaskbar = false;
        editor.Left = -10000;
        editor.Top = -10000;
        try
        {
            editor.Show();
            ((MenuItem)editor.FindName("AutoSaveView_MenuItem")).IsChecked = false;
            typeof(WPFBase).GetMethod("RegisterPackage", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, [package]);
            editor.Conversations.Add(conversation);
            ((ListBox)editor.FindName("Conversations_ListBox")).SelectedItem = conversation;

            // Even before DetailedParse ran, SelectDialogueNodeByExportId resolves nExportID from NodeProp
            var entryNode = editor.SelectDialogueNodeByExportId(22, centerView: true);
            Assert.IsNotNull(entryNode);
            Assert.IsFalse(entryNode.Node.IsReply);
            Assert.AreEqual(1, entryNode.Node.NodeCount);
            Assert.AreEqual(22, editor.SelectedDialogueNode.ExportID);

            var replyNode = editor.SelectDialogueNodeByExportId(55, centerView: true);
            Assert.IsNotNull(replyNode);
            Assert.IsTrue(replyNode.Node.IsReply);
            Assert.AreEqual(1, replyNode.Node.NodeCount);
            Assert.AreEqual(55, editor.SelectedDialogueNode.ExportID);

            Assert.IsNull(editor.SelectDialogueNodeByExportId(999, centerView: true));
        }
        finally
        {
            editor.Close();
        }
    }

    [TestMethod]
    public void StartConversationImportResolvesFromSiblingLocIntPackage()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"LEX_DialogueNavStart_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string basePath = Path.Combine(tempDir, "BioD_TestHub.pcc");
            string locPath = Path.Combine(tempDir, "BioD_TestHub_LOC_INT.pcc");

            using (var locPkg = MEPackageHandler.CreateMemoryEmptyPackage(locPath, MEGame.LE3))
            {
                var convPkg = locPkg.CreateExport("testhub_d", "Package", indexed: false);
                locPkg.CreateExport("testhub_d_dlg", "BioConversation", convPkg, indexed: false);
                locPkg.Save(locPath);
            }

            using (var basePkg = MEPackageHandler.CreateMemoryEmptyPackage(basePath, MEGame.LE3))
            {
                var mainSeq = CreateSequence(basePkg, "Main_Sequence");
                var convImport = basePkg.GetEntryOrAddImport("testhub_d.testhub_d_dlg", "BioConversation", "SFXGame");
                var startConv = CreateSequenceObject(mainSeq, "SFXSeqAct_StartConversation");
                startConv.WriteProperty(new ObjectProperty(convImport.UIndex, "Conv"));
                basePkg.Save(basePath);
            }

            using var loadedBase = MEPackageHandler.OpenMEPackage(basePath, forceLoadFromDisk: true);
            var loadedStart = loadedBase.Exports.Single(e => e.ClassName == "SFXSeqAct_StartConversation");

            Assert.IsTrue(SequenceDialogueNavigation.TryResolveForNode(loadedStart, out var target));
            Assert.IsNull(target.NodeExportId);
            Assert.IsTrue(SequenceDialogueNavigation.TryMaterializeConversationExport(target, out var convExport, out var openedPkg));
            using (openedPkg)
            {
                Assert.AreEqual("testhub_d_dlg", convExport.ObjectName.Instanced);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static void AssertResolvesNode(ExportEntry node, ExportEntry expectedConv, int expectedNodeExportId)
    {
        Assert.IsTrue(SequenceDialogueNavigation.TryResolveForNode(node, out var target),
            $"Expected {node.ClassName} ({node.InstancedFullPath}) to resolve to a BioConversation.");
        Assert.AreSame(expectedConv, target.ConversationExport);
        Assert.AreEqual(expectedNodeExportId, target.NodeExportId);
    }

    private static ExportEntry CreateSequence(IMEPackage package, string name, ExportEntry parent = null)
    {
        var sequence = package.CreateExport(name, "Sequence", parent, indexed: false);
        sequence.WriteProperty(new ArrayProperty<ObjectProperty>("SequenceObjects"));
        if (parent != null && parent.IsA("Sequence"))
        {
            KismetHelper.AddObjectToSequence(sequence, parent);
        }

        return sequence;
    }

    private static ExportEntry CreateSequenceObject(ExportEntry sequence, string className, string objectName = null)
    {
        var obj = sequence.FileRef.CreateExport(objectName ?? className, className, indexed: true);
        KismetHelper.AddObjectToSequence(obj, sequence);
        return obj;
    }

    private static ExportEntry CreateConvNode(ExportEntry sequence, int nodeId, int convResRefId)
    {
        var convNode = CreateSequenceObject(sequence, "BioSeqEvt_ConvNode");
        convNode.WriteProperty(new IntProperty(nodeId, "m_nNodeID"));
        convNode.WriteProperty(new IntProperty(convResRefId, "m_nConvResRefID"));
        return convNode;
    }

    private static void LinkInterpData(ExportEntry interp, ExportEntry interpData)
    {
        var varLinks = interp.GetProperty<ArrayProperty<StructProperty>>("VariableLinks")
            ?? new ArrayProperty<StructProperty>("VariableLinks");
        varLinks.Add(new StructProperty("SeqVarLink", new PropertyCollection
        {
            new StrProperty("Data", "LinkDesc"),
            new ArrayProperty<ObjectProperty>("LinkedVariables") { new ObjectProperty(interpData) }
        }));
        interp.WriteProperty(varLinks);
    }

    private static ExportEntry CreateConversationWithExportIds(IMEPackage package, string name, int[] entryExportIds, int[] replyExportIds)
    {
        ExportEntry export = package.CreateExport(name, "BioConversation", indexed: false);
        var entries = new ArrayProperty<StructProperty>("m_EntryList");
        foreach (int exportId in entryExportIds)
        {
            entries.Add(new StructProperty("BioDialogEntryNode", new PropertyCollection
            {
                new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", package.Game, "eGUIStyle"),
                new IntProperty(-1, "nSpeakerIndex"),
                new IntProperty(-2, "nListenerIndex"),
                new IntProperty(-1, "nScriptIndex"),
                new StringRefProperty(1, "srText"),
                new BoolProperty(true, "bFireConditional"),
                new BoolProperty(true, "bSkippable"),
                new IntProperty(-1, "nConditionalFunc"),
                new IntProperty(-1, "nConditionalParam"),
                new IntProperty(-1, "nStateTransition"),
                new IntProperty(-1, "nStateTransitionParam"),
                new IntProperty(1, "nCameraIntimacy"),
                new IntProperty(exportId, "nExportID"),
                new ArrayProperty<StructProperty>("ReplyListNew")
            }));
        }

        var replies = new ArrayProperty<StructProperty>("m_ReplyList");
        foreach (int exportId in replyExportIds)
        {
            replies.Add(new StructProperty("BioDialogReplyNode", new PropertyCollection
            {
                new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", package.Game, "eGUIStyle"),
                new IntProperty(-2, "nSpeakerIndex"),
                new IntProperty(-1, "nListenerIndex"),
                new IntProperty(-1, "nScriptIndex"),
                new StringRefProperty(1, "srText"),
                new BoolProperty(true, "bFireConditional"),
                new IntProperty(-1, "nConditionalFunc"),
                new IntProperty(-1, "nConditionalParam"),
                new IntProperty(-1, "nStateTransition"),
                new IntProperty(-1, "nStateTransitionParam"),
                new IntProperty(1, "nCameraIntimacy"),
                new IntProperty(exportId, "nExportID"),
                new EnumProperty("REPLY_STANDARD", "EReplyTypes", package.Game, "ReplyType"),
                new ArrayProperty<IntProperty>("EntryList")
            }));
        }

        export.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<IntProperty>("m_StartingList") { 0 },
            entries,
            replies,
            new ArrayProperty<NameProperty>("m_aSpeakerList")
        });
        return export;
    }

    private static void EnsureWpfApplicationResources()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(DialogueEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }
}
