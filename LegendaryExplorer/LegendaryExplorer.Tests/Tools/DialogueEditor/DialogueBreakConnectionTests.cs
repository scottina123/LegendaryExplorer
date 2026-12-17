using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.SharedUI.Bases;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Piccolo;
using Piccolo.Event;
using Piccolo.Nodes;

namespace LegendaryExplorer.Tests.Tools.DialogueEditor;

[TestClass]
public class DialogueBreakConnectionTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void BreakButtonsShowOnlyForConnectedPinsAndSyncInPlace()
    {
        InitializeApplication();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DialogueBreakPresence.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            entries:
            [
                // E0 -> R0
                [(0, EReplyCategory.REPLY_CATEGORY_DEFAULT)],
                // E1 (unconnected)
                []
            ],
            replies:
            [
                // R0 -> E1
                [1],
                // R1 (unconnected)
                []
            ]);

        DialogueEditorWindow editor = CreateEditor(package, conv);
        try
        {
            var start0 = editor.CurrentObjects.OfType<DStart>().Single(s => s.Order == 0);
            var e0 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 0);
            var e1 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 1);
            var r0 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 0);
            var r1 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 1);

            // DStart has outgoing break button
            Assert.IsTrue(HasVisibleBreakButton(start0, DialogueConnectionKind.Output, 0));

            // E0: Start connected, In unconnected, Out[0] connected with × placed before ...
            Assert.IsTrue(HasVisibleBreakButton(e0, DialogueConnectionKind.Input, 0));
            Assert.IsFalse(HasVisibleBreakButton(e0, DialogueConnectionKind.Input, 1));
            Assert.IsTrue(HasVisibleBreakButton(e0, DialogueConnectionKind.Output, 0));
            PPath e0OutBreakButton = e0.BreakLinkButtons.Single(b =>
                b.Request.Kind == DialogueConnectionKind.Output && b.Request.PinIndex == 0).Button;
            PPath e0OutPickerButton = e0OutBreakButton.Parent.OfType<PPath>()
                .Single(child => child.OfType<DText>().Any(label => label.Text == "..."));
            Assert.IsLessThan(e0OutPickerButton.GlobalFullBounds.Left, e0OutBreakButton.GlobalFullBounds.Right,
                "Outgoing × button must be positioned to the left of the ... button.");

            // E1: Start unconnected, In connected (from R0), Out placeholder has no break button
            Assert.IsFalse(HasVisibleBreakButton(e1, DialogueConnectionKind.Input, 0));
            Assert.IsTrue(HasVisibleBreakButton(e1, DialogueConnectionKind.Input, 1));
            Assert.IsFalse(HasVisibleBreakButton(e1, DialogueConnectionKind.Output, 0));

            // R0: In connected (from E0), Out[0] connected (to E1)
            Assert.IsTrue(HasVisibleBreakButton(r0, DialogueConnectionKind.Input, 0));
            Assert.IsTrue(HasVisibleBreakButton(r0, DialogueConnectionKind.Output, 0));

            // R1: completely unconnected
            Assert.IsFalse(HasVisibleBreakButton(r1, DialogueConnectionKind.Input, 0));
            Assert.IsFalse(HasVisibleBreakButton(r1, DialogueConnectionKind.Output, 0));

            // Breaking R0 -> E1 via R0's output button hides E1's In break button in place
            int promptCount = 0;
            editor.BreakConnectionChoicePromptOverride = (_, _, _, _) => { promptCount++; return null; };
            ClickBreakButton(r0, DialogueConnectionKind.Output, 0);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(r0.Links);
            Assert.IsFalse(HasVisibleBreakButton(r0, DialogueConnectionKind.Output, 0));
            Assert.IsFalse(HasVisibleBreakButton(e1, DialogueConnectionKind.Input, 1));
        }
        finally
        {
            CloseEditor(editor);
        }
    }

    [STATestMethod]
    public void SingleIncomingOutgoingAndStartConnectionsBreakImmediately()
    {
        InitializeApplication();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DialogueBreakSingle.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0, 1],
            entries:
            [
                [(0, EReplyCategory.REPLY_CATEGORY_FRIENDLY)], // E0 -> R0
                [(1, EReplyCategory.REPLY_CATEGORY_HOSTILE)]   // E1 -> R1
            ],
            replies:
            [
                [1], // R0 -> E1
                [0]  // R1 -> E0
            ]);

        DialogueEditorWindow editor = CreateEditor(package, conv);
        int promptCount = 0;
        string lastNotice = null;
        editor.BreakConnectionChoicePromptOverride = (_, _, _, _) => { promptCount++; return null; };
        editor.BreakConnectionNoticeOverride = msg => lastNotice = msg;

        try
        {
            var e0 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 0);
            var e1 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 1);
            var r0 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 0);
            var r1 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 1);

            // 1. Break E0 -> R0 from R0's incoming In pin
            ClickBreakButton(r0, DialogueConnectionKind.Input, 0);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(e0.Links);
            Assert.IsFalse(HasVisibleBreakButton(r0, DialogueConnectionKind.Input, 0));

            // 2. Break R0 -> E1 from E1's incoming In pin
            ClickBreakButton(e1, DialogueConnectionKind.Input, 1);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(r0.Links);
            Assert.IsFalse(HasVisibleBreakButton(e1, DialogueConnectionKind.Input, 1));

            // 3. Break E1 -> R1 from E1's outgoing pin
            ClickBreakButton(e1, DialogueConnectionKind.Output, 0);
            Assert.AreEqual(0, promptCount);
            Assert.IsEmpty(e1.Links);
            Assert.IsFalse(HasVisibleBreakButton(r1, DialogueConnectionKind.Input, 0));

            // 4. Break Start on E1 (2 starts exist, so removing start #2 succeeds)
            ClickBreakButton(e1, DialogueConnectionKind.Input, 0);
            Assert.AreEqual(0, promptCount);
            Assert.IsNull(lastNotice);
            Assert.HasCount(1, editor.SelectedConv.StartingList);
            Assert.AreEqual(0, editor.SelectedConv.StartingList[0]);
            Assert.IsFalse(HasVisibleBreakButton(e1, DialogueConnectionKind.Input, 0));

            // 5. Attempting to break the last remaining Start node via DStart is safely rejected
            var remainingStart = editor.CurrentObjects.OfType<DStart>().Single();
            ClickBreakButton(remainingStart, DialogueConnectionKind.Output, 0);
            Assert.IsNotNull(lastNotice);
            Assert.HasCount(1, editor.SelectedConv.StartingList);
            Assert.IsTrue(HasVisibleBreakButton(e0, DialogueConnectionKind.Input, 0));
        }
        finally
        {
            CloseEditor(editor);
        }
    }

    [STATestMethod]
    public void MultipleIncomingConnectionsPromptForSpecificBreakAllOrCancel()
    {
        InitializeApplication();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DialogueBreakMultiple.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            entries:
            [
                // E0 links to R0 TWICE (like duplicate reply links) plus R1 once
                [(0, EReplyCategory.REPLY_CATEGORY_DEFAULT), (1, EReplyCategory.REPLY_CATEGORY_FRIENDLY), (0, EReplyCategory.REPLY_CATEGORY_HOSTILE)],
                // E1 links to R0 once
                [(0, EReplyCategory.REPLY_CATEGORY_AGREE)]
            ],
            replies:
            [
                [1], // R0 -> E1
                [1]  // R1 -> E1
            ]);

        DialogueEditorWindow editor = CreateEditor(package, conv);
        try
        {
            var e0 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 0);
            var e1 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 1);
            var r0 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 0);
            var r1 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 1);

            // R0 has 3 incoming links: two from E0 (indices 0 and 2) and one from E1 (index 0)
            IReadOnlyList<ChoiceOption<int>> capturedOptions = null;

            // 1. Cancel leaves all 3 incoming links untouched
            editor.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return null;
            };
            ClickBreakButton(r0, DialogueConnectionKind.Input, 0);
            Assert.IsNotNull(capturedOptions);
            Assert.AreEqual(4, capturedOptions.Count); // 3 connections + Break all
            Assert.AreEqual(-1, capturedOptions[^1].Value);
            Assert.AreEqual(3, r0.InLinks[0].Edges.Count);

            // 2. Break only the first incoming link (E0's first link to R0)
            editor.BreakConnectionChoicePromptOverride = (_, _, _, _) => 0;
            ClickBreakButton(r0, DialogueConnectionKind.Input, 0);
            Assert.AreEqual(2, r0.InLinks[0].Edges.Count);
            Assert.AreEqual(2, e0.Links.Count); // E0 keeps R1 and its second link to R0
            Assert.AreEqual(1, e1.Links.Count);

            // 3. Break all remaining incoming links on R0 (from both E0 and E1)
            editor.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return -1;
            };
            ClickBreakButton(r0, DialogueConnectionKind.Input, 0);
            Assert.AreEqual(3, capturedOptions.Count); // 2 remaining connections + Break all
            Assert.IsEmpty(r0.InLinks[0].Edges);
            Assert.IsFalse(HasVisibleBreakButton(r0, DialogueConnectionKind.Input, 0));
            Assert.AreEqual(1, e0.Links.Count); // E0 still keeps its link to R1!
            Assert.AreEqual(1, e0.Links[0].Index);
            Assert.IsEmpty(e1.Links);

            // 4. E1 has 2 incoming links from R0 and R1: Break All removes both
            editor.BreakConnectionChoicePromptOverride = (_, _, _, options) =>
            {
                capturedOptions = options;
                return -1;
            };
            ClickBreakButton(e1, DialogueConnectionKind.Input, 1);
            Assert.AreEqual(3, capturedOptions.Count);
            Assert.IsEmpty(r0.Links);
            Assert.IsEmpty(r1.Links);
            Assert.IsEmpty(e1.InLinks[1].Edges);
            Assert.IsFalse(HasVisibleBreakButton(e1, DialogueConnectionKind.Input, 1));
        }
        finally
        {
            CloseEditor(editor);
        }
    }

    private static bool HasVisibleBreakButton(DObj node, DialogueConnectionKind kind, int pinIndex) =>
        node.BreakLinkButtons.Any(b =>
            b.Request.Kind == kind
            && b.Request.PinIndex == pinIndex
            && b.Button.Visible
            && b.Button.Pickable);

    private static void ClickBreakButton(DObj node, DialogueConnectionKind kind, int pinIndex)
    {
        PPath button = node.BreakLinkButtons.Single(b =>
            b.Request.Kind == kind
            && b.Request.PinIndex == pinIndex
            && b.Button.Visible).Button;
        var inputManager = new PInputManager();
        var mouseEvent = new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left, 1, 0, 0, 0);
        var inputEvent = new PInputEventArgs(inputManager, mouseEvent, PInputType.Click);
        button.OnClick(inputEvent);
        FlushDispatcher();
    }

    private static ConversationExtended CreateConversation(
        IMEPackage package,
        int[] starts,
        (int ReplyIndex, EReplyCategory Category)[][] entries,
        int[][] replies)
    {
        ExportEntry export = package.CreateExport("break_test_dlg", "BioConversation", indexed: false);

        var entryStructs = new ArrayProperty<StructProperty>("m_EntryList");
        foreach (var entryLinks in entries)
        {
            var replyListNew = new ArrayProperty<StructProperty>("ReplyListNew");
            foreach (var (replyIdx, category) in entryLinks)
            {
                replyListNew.Add(new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                {
                    new IntProperty(replyIdx, "nIndex"),
                    new StringRefProperty(0, "srParaphrase"),
                    new StrProperty("", "sParaphrase"),
                    new EnumProperty(category.ToString(), "EReplyCategory", package.Game, "Category"),
                    new NoneProperty()
                }));
            }

            entryStructs.Add(new StructProperty("BioDialogEntryNode", new PropertyCollection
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
                replyListNew
            }));
        }

        var replyStructs = new ArrayProperty<StructProperty>("m_ReplyList");
        foreach (var replyTargets in replies)
        {
            var entryList = new ArrayProperty<IntProperty>("EntryList");
            foreach (int targetEntry in replyTargets)
            {
                entryList.Add(new IntProperty(targetEntry));
            }

            replyStructs.Add(new StructProperty("BioDialogReplyNode", new PropertyCollection
            {
                new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", package.Game, "eGUIStyle"),
                new IntProperty(-2, "nSpeakerIndex"),
                new IntProperty(-1, "nListenerIndex"),
                new IntProperty(-1, "nScriptIndex"),
                new StringRefProperty(1, "srText"),
                new BoolProperty(true, "bFireConditional"),
                new BoolProperty(true, "bSkippable"),
                new IntProperty(-1, "nConditionalFunc"),
                new IntProperty(-1, "nConditionalParam"),
                new IntProperty(-1, "nStateTransition"),
                new IntProperty(-1, "nStateTransitionParam"),
                new IntProperty(1, "nCameraIntimacy"),
                new EnumProperty("REPLY_STANDARD", "EReplyTypes", package.Game, "ReplyType"),
                entryList
            }));
        }

        var startingList = new ArrayProperty<IntProperty>("m_StartingList");
        foreach (int start in starts)
        {
            startingList.Add(new IntProperty(start));
        }

        export.WriteProperties(new PropertyCollection
        {
            startingList,
            entryStructs,
            replyStructs,
            new ArrayProperty<NameProperty>("m_aSpeakerList")
        });

        var conv = new ConversationExtended(export);
        conv.LoadConversation(detailedParse: true);
        conv.IsFirstParsed = true;
        return conv;
    }

    private static DialogueEditorWindow CreateEditor(IMEPackage package, ConversationExtended conversation)
    {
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
        editor.Show();
        ((MenuItem)editor.FindName("AutoSaveView_MenuItem")).IsChecked = false;
        typeof(WPFBase).GetMethod("RegisterPackage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, [package]);
        editor.Conversations.Add(conversation);
        ((ListBox)editor.FindName("Conversations_ListBox")).SelectedItem = conversation;
        FlushDispatcher();
        return editor;
    }

    private static void CloseEditor(DialogueEditorWindow editor)
    {
        typeof(DialogueEditorWindow).GetMethod("UnloadFile", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, null);
        MethodInfo closingMethod = typeof(DialogueEditorWindow).GetMethod(
            "DialogueEditorWPF_Closing", BindingFlags.Instance | BindingFlags.NonPublic)!;
        closingMethod.Invoke(editor, [editor, new CancelEventArgs()]);
        editor.Closing -= (CancelEventHandler)Delegate.CreateDelegate(
            typeof(CancelEventHandler), editor, closingMethod);
        typeof(WPFBase).GetMethod("UnLoadMEPackage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(editor, null);
        editor.Close();
    }

    private static void InitializeApplication()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(DialogueEditorWindow).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));
    }

    private static void FlushDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
