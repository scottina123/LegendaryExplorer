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

namespace LegendaryExplorer.Tests.Tools.DialogueEditor;

[TestClass]
public class DialogueEditorRegressionTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void AutoGenerateSpeakerArrays_AcyclicDiamondDag_ReturnsFalseAndUsesDistinctLists()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagDagTest.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA", "SpeakerB"],
            entries:
            [
                (0, [(0, EReplyCategory.REPLY_CATEGORY_DEFAULT), (1, EReplyCategory.REPLY_CATEGORY_DEFAULT)]),
                (1, []),
                (1, [])
            ],
            replies:
            [
                [1],
                [1]
            ]);

        bool hasLoop = conv.AutoGenerateSpeakerArrays();

        Assert.IsFalse(hasLoop, "Converging acyclic diamond paths must not be reported as loops.");
        var e0Speakers = conv.EntryList[0].NodeProp.GetProp<ArrayProperty<IntProperty>>("aSpeakerList");
        var e1Speakers = conv.EntryList[1].NodeProp.GetProp<ArrayProperty<IntProperty>>("aSpeakerList");
        var e2Speakers = conv.EntryList[2].NodeProp.GetProp<ArrayProperty<IntProperty>>("aSpeakerList");
        Assert.IsNotNull(e0Speakers);
        Assert.IsNotNull(e1Speakers);
        Assert.IsNotNull(e2Speakers);
        Assert.AreNotSame(e0Speakers, e1Speakers, "Each entry node must own a distinct aSpeakerList instance.");
        Assert.AreNotSame(e1Speakers, e2Speakers, "Non-starting entry nodes must not share an empty aSpeakerList instance.");
        CollectionAssert.AreEquivalent(new[] { 0, 1 }, e0Speakers.Select(p => p.Value).ToArray());
        Assert.IsEmpty(e1Speakers);
        Assert.IsEmpty(e2Speakers);
    }

    [TestMethod]
    public void AutoGenerateSpeakerArrays_TrueCycle_ReturnsTrue()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagCycleTest.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries:
            [
                (0, [(0, EReplyCategory.REPLY_CATEGORY_DEFAULT)])
            ],
            replies:
            [
                [0]
            ]);

        bool hasLoop = conv.AutoGenerateSpeakerArrays();

        Assert.IsTrue(hasLoop, "True cycle E0 -> R0 -> E0 must be detected as looping.");
    }

    [TestMethod]
    public void AutoGenerateSpeakerArrays_MissingReplyListNewAndOutOfRangeLinks_DoesNotThrow()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagOobTest.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries:
            [
                (0, [(99, EReplyCategory.REPLY_CATEGORY_DEFAULT)]),
                (0, [])
            ],
            replies: []);
        conv.EntryList[1].NodeProp.Properties.RemoveNamedProperty("ReplyListNew");

        bool hasLoop = conv.AutoGenerateSpeakerArrays();

        Assert.IsFalse(hasLoop);
    }

    [TestMethod]
    public void SerializeNodes_EmptyReplyList_RemovesPropertyFromBioConvo()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagSerializeEmpty.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries: [(0, [])],
            replies: [[0]]);

        Assert.IsNotNull(conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList"));
        conv.ReplyList.Clear();
        conv.SerializeNodes();

        Assert.IsNull(conv.BioConvo.GetProp<ArrayProperty<StructProperty>>("m_ReplyList"),
            "Empty ReplyList must remove stale m_ReplyList from BioConvo.");
    }

    [TestMethod]
    public void DialogueNodeExtended_CopyConstructor_CopiesInterpLength()
    {
        var source = new DialogueNodeExtended(
            new StructProperty("BioDialogEntryNode", new PropertyCollection()),
            isReply: false,
            nodeCount: 0,
            speakerIndex: 0,
            lineStrRef: 12345,
            line: "Test",
            firesConditional: false,
            conditionalOrBool: -1,
            transition: -1,
            replyType: EReplyTypes.REPLY_STANDARD)
        {
            InterpLength = 4.25f
        };

        var copy = new DialogueNodeExtended(source);

        Assert.AreEqual(4.25f, copy.InterpLength);
    }

    [TestMethod]
    public void SpeakerExtended_NullSpeakerName_DoesNotThrow()
    {
        var speaker = new SpeakerExtended(0, "InitialName");
        speaker.SpeakerName = null;

        Assert.AreEqual(default(NameReference), speaker.SpeakerNameRef);
    }

    [TestMethod]
    public void LoadConversation_DetailedParse_SetsIsFirstParsedAndParsesScripts()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagScriptParse.pcc", MEGame.LE3);
        var export = new ExportEntry(package, null, "TestConv")
        {
            Class = package.GetEntryOrAddImport("SFXGame.BioConversation", "Class", "Core")
        };
        package.AddExport(export);

        var entryProps = new PropertyCollection
        {
            new IntProperty(-1, "nSpeakerIndex"),
            new IntProperty(-2, "nListenerIndex"),
            new IntProperty(0, "nScriptIndex"),
            new StringRefProperty(100, "srText"),
            new BoolProperty(false, "bFireConditional"),
            new IntProperty(-1, "nConditionalFunc"),
            new IntProperty(-1, "nStateTransition"),
            new IntProperty(1, "nExportID"),
            new ArrayProperty<StructProperty>("ReplyListNew")
        };

        var scriptList = new ArrayProperty<NameProperty>("m_aScriptList")
        {
            new NameProperty("CustomScriptTag")
        };

        export.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<IntProperty>("m_StartingList") { new IntProperty(0) },
            new ArrayProperty<StructProperty>("m_EntryList") { new StructProperty("BioDialogEntryNode", entryProps) },
            new ArrayProperty<StructProperty>("m_ReplyList"),
            new ArrayProperty<NameProperty>("m_aSpeakerList"),
            scriptList
        });

        var conv = new ConversationExtended(export);
        conv.LoadConversation(detailedParse: true);

        Assert.IsTrue(conv.IsFirstParsed);
        Assert.HasCount(1, conv.EntryList);
        Assert.AreEqual("CustomScriptTag", conv.EntryList[0].Script.Name);
    }

    [TestMethod]
    public void ParseLinesAudioStreams_ExactStrRefMatch_AvoidsSubstringCollision()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagAudioMatch.pcc", MEGame.LE3);
        IEntry wwiseStreamClass = package.GetEntryOrAddImport("WwiseAudio.WwiseStream", "Class", "Core");
        var streamLong = new ExportEntry(package, null, "conv_1234_m") { Class = wwiseStreamClass };
        var streamExact = new ExportEntry(package, null, "conv_123_m") { Class = wwiseStreamClass };
        package.AddExport(streamLong);
        package.AddExport(streamExact);

        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries: [(0, [])],
            replies: [],
            entryStrRef: 123);

        Assert.IsNotNull(conv.EntryList[0].WwiseStream_Male, "Expected matching male WwiseStream.");
        Assert.AreEqual(streamExact.UIndex, conv.EntryList[0].WwiseStream_Male.UIndex,
            "StrRef 123 must match conv_123_m instead of substring-colliding with conv_1234_m.");
    }

    [TestMethod]
    public void DialoguePreviewLevelPicker_GetHenchmanDisplayName_NullReturnsEmpty()
    {
        Assert.AreEqual(string.Empty, DialoguePreviewLevelPicker.GetHenchmanDisplayName(null));
    }

    [STATestMethod]
    public void InlineLinkEditor_Delete_RemovesLinkAndMarksDirty()
    {
        InitializeApplication();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagInlineDelete.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries:
            [
                (0, [(0, EReplyCategory.REPLY_CATEGORY_DEFAULT), (1, EReplyCategory.REPLY_CATEGORY_FRIENDLY)])
            ],
            replies: [[], []]);

        DialogueEditorWindow editor = CreateEditor(package, conv);
        try
        {
            var e0 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 0);
            typeof(DialogueEditorWindow)
                .GetMethod("LoadInlineLinkEditor", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, [e0]);

            List<ReplyChoiceNode> before = editor.InlineLinkEditorLinks.Where(l => l.IsEditableLink).ToList();
            Assert.HasCount(2, before);

            var deleteButton = new Button { DataContext = before[0] };
            typeof(DialogueEditorWindow)
                .GetMethod("InlineLinkEditor_Delete_Click", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, [deleteButton, new RoutedEventArgs()]);

            List<ReplyChoiceNode> after = editor.InlineLinkEditorLinks.Where(l => l.IsEditableLink).ToList();
            Assert.HasCount(1, after);
            Assert.AreEqual(1, after[0].Index);
            Assert.AreEqual(0, after[0].Order);
        }
        finally
        {
            CloseEditor(editor);
        }
    }

    [STATestMethod]
    public void DiagNodeReply_GetOutputLinks_ZeroBasedOrderAndDefaultOutLink()
    {
        InitializeApplication();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagReplyOutlinks.pcc", MEGame.LE3);
        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries: [(0, []), (0, [])],
            replies: [[0, 1], []]);

        // Remove EntryList completely from R1 to verify default Out: fallback still runs
        conv.ReplyList[1].NodeProp.Properties.RemoveNamedProperty("EntryList");

        DialogueEditorWindow editor = CreateEditor(package, conv);
        try
        {
            var r0 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 0);
            var r1 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 1);

            Assert.HasCount(2, r0.Links);
            Assert.AreEqual(0, r0.Links[0].Order);
            Assert.AreEqual(1, r0.Links[1].Order);

            Assert.HasCount(1, r1.Outlinks);
            Assert.AreEqual("Out:", r1.Outlinks[0].Desc);
            Assert.AreEqual(1, r1.Outlinks[0].InputIndices);
        }
        finally
        {
            CloseEditor(editor);
        }
    }

    [TestMethod]
    [DataRow("en-us,global_hackett,n7_dish_hackett_norm_v,00000123_m_wav", true, true)]
    [DataRow("en-us,player_f,test_d,00000123_f_wav", false, true)]
    [DataRow("en_us_player_m_test_d_00000123_m_wav", true, true)]
    [DataRow("player,00000123,F,wav", false, true)]
    [DataRow("en-us,player_m,test_d,00000123_m.wav", true, true)]
    [DataRow("en-us,player_m,test_d,00001234_m_wav", true, false)]
    [DataRow("en-us,player_f,test_d,00000123_m_wav", false, false)]
    public void MatchesWwiseStreamStrRef_HandlesCommaUnderscoreAndDotDelimiters(string streamName, bool isMale, bool expected)
    {
        Assert.AreEqual(expected, ConversationExtended.MatchesWwiseStreamStrRef(streamName, 123, isMale));
    }

    [TestMethod]
    public void ParseLinesAudioStreams_LE3CommaSeparatedStreamNames_MatchesMaleAndFemale()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagAudioLE3.pcc", MEGame.LE3);
        IEntry wwiseStreamClass = package.GetEntryOrAddImport("WwiseAudio.WwiseStream", "Class", "Core");
        var maleStream = new ExportEntry(package, null, "en-us,global_hackett,n7_dish_hackett_norm_v,00000123_m_wav") { Class = wwiseStreamClass };
        var femaleStream = new ExportEntry(package, null, "en-us,player_f,test_d,00000123_f_wav") { Class = wwiseStreamClass };
        package.AddExport(maleStream);
        package.AddExport(femaleStream);

        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries: [(0, [])],
            replies: [],
            entryStrRef: 123);

        Assert.AreSame(maleStream, conv.EntryList[0].WwiseStream_Male, "Comma-separated LE3 male WwiseStream should match.");
        Assert.AreSame(femaleStream, conv.EntryList[0].WwiseStream_Female, "Comma-separated LE3 female WwiseStream should match.");
    }

    [STATestMethod]
    public void NodeContextMenu_AudioOptions_EnableAndDisableForMatchedAndUnmatchedNodes()
    {
        InitializeApplication();
        LegendaryExplorer.SharedUI.ContextMenuBehavior.EnableAlphabeticalSorting();
        LegendaryExplorer.SharedUI.ContextMenuIcons.Enable();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagAudioMenu.pcc", MEGame.LE3);
        IEntry wwiseStreamClass = package.GetEntryOrAddImport("WwiseAudio.WwiseStream", "Class", "Core");
        ExportEntry AddStream(string name, int id)
        {
            var stream = new ExportEntry(package, null, name) { Class = wwiseStreamClass };
            stream.WriteBinary(new LegendaryExplorerCore.Unreal.BinaryConverters.WwiseStream
            {
                Unk1 = 0,
                DataSize = 0,
                DataOffset = 0,
                Id = id,
                Filename = null,
                EmbeddedData = []
            });
            package.AddExport(stream);
            return stream;
        }

        ExportEntry maleStream = AddStream("en-us,player_m,test_d,00000123_m_wav", 12345);
        ExportEntry femaleStream = AddStream("en-us,player_f,test_d,00000123_f_wav", 12346);

        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA"],
            entries: [(0, [(0, EReplyCategory.REPLY_CATEGORY_DEFAULT)]), (0, [])],
            replies: [[1]],
            entryStrRef: 123);

        // Make entry 1 have no audio streams (StrRef 999)
        conv.EntryList[1].LineStrRef = 999;
        conv.EntryList[1].WwiseStream_Male = null;
        conv.EntryList[1].WwiseStream_Female = null;
        // Make reply 0 also use StrRef 123 with matching streams
        conv.ReplyList[0].LineStrRef = 123;
        conv.ReplyList[0].WwiseStream_Male = maleStream;
        conv.ReplyList[0].WwiseStream_Female = femaleStream;

        DialogueEditorWindow editor = CreateEditor(package, conv);
        try
        {
            var e0 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 0);
            var e1 = editor.CurrentObjects.OfType<DiagNodeEntry>().Single(n => n.Node.NodeCount == 1);
            var r0 = editor.CurrentObjects.OfType<DiagNodeReply>().Single(n => n.Node.NodeCount == 0);

            void AssertAudioItems(ContextMenu menu, bool expectedEnabled)
            {
                var audioMenu = menu.Items.OfType<MenuItem>().Single(m => (string)m.Header == "Audio");
                audioMenu.IsSubmenuOpen = true;
                FlushDispatcher();
                MenuItem[] items = audioMenu.Items.OfType<MenuItem>().ToArray();
                Assert.HasCount(12, items);
                foreach (MenuItem item in items)
                {
                    Assert.AreEqual(expectedEnabled, item.IsEnabled, $"MenuItem '{item.Header}' expected IsEnabled={expectedEnabled}.");
                }
                audioMenu.IsSubmenuOpen = false;
                menu.IsOpen = false;
                FlushDispatcher();
            }

            // Entry with comma-separated LE3 male & female streams
            editor.OpenNodeContextMenu(e0);
            FlushDispatcher();
            AssertAudioItems((ContextMenu)editor.FindResource("entrynodeContextMenu"), expectedEnabled: true);

            // Switch to entry without audio streams
            editor.OpenNodeContextMenu(e1);
            FlushDispatcher();
            AssertAudioItems((ContextMenu)editor.FindResource("entrynodeContextMenu"), expectedEnabled: false);

            // Switch back to entry with audio streams
            editor.OpenNodeContextMenu(e0);
            FlushDispatcher();
            AssertAudioItems((ContextMenu)editor.FindResource("entrynodeContextMenu"), expectedEnabled: true);

            // Reply with audio streams
            editor.OpenNodeContextMenu(r0);
            FlushDispatcher();
            AssertAudioItems((ContextMenu)editor.FindResource("replynodeContextMenu"), expectedEnabled: true);

            // Verify UpdateNodeLineDerivedData resolves comma-separated streams when LineStrRef changes
            e1.Node.LineStrRef = 123;
            typeof(DialogueEditorWindow)
                .GetMethod("UpdateNodeLineDerivedData", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, [e1.Node]);
            Assert.AreSame(maleStream, e1.Node.WwiseStream_Male);
            Assert.AreSame(femaleStream, e1.Node.WwiseStream_Female);
        }
        finally
        {
            CloseEditor(editor);
        }
    }

    private static ConversationExtended CreateConversation(
        IMEPackage package,
        int[] starts,
        string[] speakers,
        (int SpeakerIdx, (int ReplyIdx, EReplyCategory Category)[] Links)[] entries,
        int[][] replies,
        int entryStrRef = 1)
    {
        var export = new ExportEntry(package, null, "TestConv")
        {
            Class = package.GetEntryOrAddImport("SFXGame.BioConversation", "Class", "Core")
        };
        package.AddExport(export);

        var entryStructs = new ArrayProperty<StructProperty>("m_EntryList");
        for (int i = 0; i < entries.Length; i++)
        {
            var replyList = new ArrayProperty<StructProperty>("ReplyListNew");
            foreach ((int replyIdx, EReplyCategory category) in entries[i].Links)
            {
                replyList.Add(new StructProperty("BioDialogReplyListDetails", new PropertyCollection
                {
                    new IntProperty(replyIdx, "nIndex"),
                    new StringRefProperty(2, "srParaphrase"),
                    new StrProperty(string.Empty, "sParaphrase"),
                    new EnumProperty(category.ToString(), "EReplyCategory", package.Game, "Category")
                }));
            }

            entryStructs.Add(new StructProperty("BioDialogEntryNode", new PropertyCollection
            {
                new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", package.Game, "eGUIStyle"),
                new IntProperty(entries[i].SpeakerIdx, "nSpeakerIndex"),
                new IntProperty(-2, "nListenerIndex"),
                new IntProperty(-1, "nScriptIndex"),
                new StringRefProperty(entryStrRef, "srText"),
                new BoolProperty(false, "bFireConditional"),
                new BoolProperty(true, "bSkippable"),
                new IntProperty(-1, "nConditionalFunc"),
                new IntProperty(-1, "nConditionalParam"),
                new IntProperty(-1, "nStateTransition"),
                new IntProperty(-1, "nStateTransitionParam"),
                new IntProperty(1, "nCameraIntimacy"),
                new IntProperty(i + 1, "nExportID"),
                replyList
            }));
        }

        var replyStructs = new ArrayProperty<StructProperty>("m_ReplyList");
        for (int i = 0; i < replies.Length; i++)
        {
            var entryList = new ArrayProperty<IntProperty>("EntryList");
            foreach (int entryIdx in replies[i])
            {
                entryList.Add(new IntProperty(entryIdx));
            }

            replyStructs.Add(new StructProperty("BioDialogReplyNode", new PropertyCollection
            {
                new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", package.Game, "eGUIStyle"),
                new IntProperty(-2, "nSpeakerIndex"),
                new IntProperty(-1, "nListenerIndex"),
                new IntProperty(-1, "nScriptIndex"),
                new StringRefProperty(1, "srText"),
                new BoolProperty(false, "bFireConditional"),
                new BoolProperty(false, "bUnskippable"),
                new IntProperty(-1, "nConditionalFunc"),
                new IntProperty(-1, "nConditionalParam"),
                new IntProperty(-1, "nStateTransition"),
                new IntProperty(-1, "nStateTransitionParam"),
                new IntProperty(1, "nCameraIntimacy"),
                new IntProperty(entries.Length + i + 1, "nExportID"),
                new EnumProperty("REPLY_STANDARD", "EReplyTypes", package.Game, "ReplyType"),
                entryList
            }));
        }

        var startingList = new ArrayProperty<IntProperty>("m_StartingList");
        foreach (int start in starts)
        {
            startingList.Add(new IntProperty(start));
        }

        var speakerList = new ArrayProperty<NameProperty>("m_aSpeakerList");
        foreach (string speaker in speakers)
        {
            speakerList.Add(new NameProperty(speaker));
        }

        export.WriteProperties(new PropertyCollection
        {
            startingList,
            entryStructs,
            replyStructs,
            speakerList
        });

        var conv = new ConversationExtended(export);
        conv.LoadConversation(detailedParse: true);
        return conv;
    }

    [STATestMethod]
    public void SpeakerPanel_TopToolbarInlineButtonsAndContextMenu_ExposeAndRouteSpeakerActions()
    {
        InitializeApplication();
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DiagSpeakerPanel.pcc", MEGame.LE3);
        IEntry interpDataClass = package.GetEntryOrAddImport("Engine.InterpData", "Class", "Core");
        var interpData = new ExportEntry(package, null, "InterpData_0") { Class = interpDataClass };
        package.AddExport(interpData);
        IEntry faceFxClass = package.GetEntryOrAddImport("Engine.FaceFXAnimSet", "Class", "Core");
        var maleFaceFx = new ExportEntry(package, null, "SpeakerA_M") { Class = faceFxClass };
        package.AddExport(maleFaceFx);

        ConversationExtended conv = CreateConversation(
            package,
            starts: [0],
            speakers: ["SpeakerA", "SpeakerB"],
            entries: [(0, [])],
            replies: []);
        conv.EntryList[0].InterpData = interpData;

        DialogueEditorWindow editor = CreateEditor(package, conv);
        try
        {
            var addSpeakerButton = (Button)editor.FindName("AddSpeakerTopButton");
            var localizeButton = (Button)editor.FindName("LocalizeSpeakerFaceFXTopButton");
            var importAudioButton = (Button)editor.FindName("ImportSpeakerFaceFXAudioTopButton");
            var speakersListBox = (ListBox)editor.FindName("Speakers_ListBox");
            var speakerNameBox = (TextBox)editor.FindName("TextBox_Speaker_Name");

            Assert.IsNotNull(addSpeakerButton);
            Assert.IsNotNull(localizeButton);
            Assert.IsNotNull(importAudioButton);
            Assert.AreSame(editor.AddSpeakerCommand, addSpeakerButton.Command);
            Assert.AreSame(editor.LocalizeSpeakerFaceFXCommand, localizeButton.Command);
            Assert.AreSame(editor.ImportSpeakerFaceFXAudioCommand, importAudioButton.Command);

            // Verify all right-click context menu items remain present
            Assert.IsNotNull(speakersListBox.ContextMenu);
            MenuItem[] contextItems = speakersListBox.ContextMenu.Items.OfType<MenuItem>().ToArray();
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "Add New Speaker",
                    "Delete Speaker",
                    "Rename",
                    "Clone Nodes and Sequences As...",
                    "Extract All Audio for Speaker",
                    "Localize Speaker FaceFX",
                    "Import Audio into Male/Female FaceFX Assets"
                },
                contextItems.Select(m => (string)m.Header).ToArray());

            MenuItem cloneSubMenu = contextItems.Single(m => (string)m.Header == "Clone Nodes and Sequences As...");
            CollectionAssert.AreEqual(
                new[] { "AboveClone", "BelowClone", "TopOfList", "BottomOfList" },
                cloneSubMenu.Items.OfType<MenuItem>().Select(m => (string)m.CommandParameter).ToArray());

            SpeakerExtended owner = editor.SelectedSpeakerList.Single(s => s.SpeakerID == -1);
            SpeakerExtended player = editor.SelectedSpeakerList.Single(s => s.SpeakerID == -2);
            SpeakerExtended speakerA = editor.SelectedSpeakerList.Single(s => s.SpeakerID == 0);
            SpeakerExtended speakerB = editor.SelectedSpeakerList.Single(s => s.SpeakerID == 1);
            speakerA.FaceFX_Male = maleFaceFx;

            // Top button command eligibility
            Assert.IsTrue(editor.AddSpeakerCommand.CanExecute(null));
            editor.SelectedSpeaker = speakerA;
            Assert.IsTrue(editor.LocalizeSpeakerFaceFXCommand.CanExecute(null));
            Assert.IsTrue(editor.ImportSpeakerFaceFXAudioCommand.CanExecute(null));
            editor.SelectedSpeaker = speakerB;
            Assert.IsFalse(editor.ImportSpeakerFaceFXAudioCommand.CanExecute(null));

            // Inline per-speaker command eligibility
            Assert.IsFalse(editor.InlineRenameSpeakerCommand.CanExecute(owner));
            Assert.IsFalse(editor.InlineRenameSpeakerCommand.CanExecute(player));
            Assert.IsTrue(editor.InlineRenameSpeakerCommand.CanExecute(speakerA));
            Assert.IsTrue(editor.InlineRenameSpeakerCommand.CanExecute(speakerB));

            Assert.IsFalse(editor.InlineDeleteSpeakerCommand.CanExecute(owner));
            Assert.IsFalse(editor.InlineDeleteSpeakerCommand.CanExecute(player));
            Assert.IsTrue(editor.InlineDeleteSpeakerCommand.CanExecute(speakerA));
            Assert.IsTrue(editor.InlineDeleteSpeakerCommand.CanExecute(speakerB));

            Assert.IsTrue(editor.InlineExtractSpeakerAudioCommand.CanExecute(owner));
            Assert.IsTrue(editor.InlineExtractSpeakerAudioCommand.CanExecute(player));
            Assert.IsTrue(editor.InlineExtractSpeakerAudioCommand.CanExecute(speakerA));
            Assert.IsTrue(editor.InlineExtractSpeakerAudioCommand.CanExecute(speakerB));

            var cloneButtonA = new Button { DataContext = speakerA };
            var cloneButtonB = new Button { DataContext = speakerB };
            Assert.IsTrue(editor.InlineCloneSpeakerNodesCommand.CanExecute(cloneButtonA));
            Assert.IsFalse(editor.InlineCloneSpeakerNodesCommand.CanExecute(cloneButtonB));

            // Inline rename selects the clicked row even when another row was previously selected
            speakersListBox.SelectedItem = owner;
            FlushDispatcher();
            Assert.AreSame(owner, editor.SelectedSpeaker);
            editor.InlineRenameSpeakerCommand.Execute(speakerB);
            FlushDispatcher();
            Assert.AreSame(speakerB, editor.SelectedSpeaker);
            Assert.IsTrue(speakerNameBox.IsEnabled);

            // Inline clone popup menu contains all 4 placement options
            ContextMenu inlineCloneMenu = editor.BuildCloneSpeakerNodesContextMenu(cloneButtonA);
            MenuItem[] inlineCloneItems = inlineCloneMenu.Items.OfType<MenuItem>().ToArray();
            CollectionAssert.AreEqual(
                new[] { "AboveClone", "BelowClone", "TopOfList", "BottomOfList" },
                inlineCloneItems.Select(m => (string)m.CommandParameter).ToArray());
            Assert.IsTrue(inlineCloneItems.All(m => ReferenceEquals(m.Command, editor.CloneSpeakerNodesCommand)));
        }
        finally
        {
            CloseEditor(editor);
        }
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
