using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.Plugins;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NAudio.Wave;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
[DoNotParallelize]
public class LineAudioExtractionTests
{
    [ClassInitialize]
    public static void ClassInit(TestContext _)
    {
        LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);
    }

    [STATestMethod]
    public void LinesContextMenu_ExposesDryAndWithEffectsExtractionItems()
    {
        WithAssetDatabaseWindow(window =>
        {
            var linesList = (ListView)window.FindName("lstbx_Lines");
            Assert.IsNotNull(linesList);
            Assert.IsNotNull(linesList.ContextMenu);

            var headers = linesList.ContextMenu.Items
                .OfType<MenuItem>()
                .Select(item => item.Header?.ToString())
                .ToList();

            CollectionAssert.Contains(headers, "Extract Male Audio...");
            CollectionAssert.Contains(headers, "Extract Male Audio (with Effects)...");
            CollectionAssert.Contains(headers, "Extract Female Audio...");
            CollectionAssert.Contains(headers, "Extract Female Audio (with Effects)...");
        });
    }

    [STATestMethod]
    public void CreateAudioExtractionOptionsDialog_ShowsAndTracksOptionsCheckboxes()
    {
        var (dialogFalse, _, _, applyFalse, skipDupFalse, _) = AssetDatabaseWindow.CreateAudioExtractionOptionsDialog(
            owner: null, initialSingleFolder: false, initialSkipMods: true, initialApplyEffects: false, initialSkipDuplicates: false);
        Assert.IsFalse(applyFalse.IsChecked);
        Assert.IsFalse(skipDupFalse.IsChecked);
        StringAssert.Contains(((TextBlock)applyFalse.Content).Text, "Wwise");
        StringAssert.Contains(((TextBlock)skipDupFalse.Content).Text, "duplicate");
        dialogFalse.Close();

        var (dialogTrue, _, _, applyTrue, skipDupTrue, _) = AssetDatabaseWindow.CreateAudioExtractionOptionsDialog(
            owner: null, initialSingleFolder: true, initialSkipMods: false, initialApplyEffects: true, initialSkipDuplicates: true);
        Assert.IsTrue(applyTrue.IsChecked);
        Assert.IsTrue(skipDupTrue.IsChecked);
        applyTrue.IsChecked = false;
        skipDupTrue.IsChecked = false;
        Assert.IsFalse(applyTrue.IsChecked);
        Assert.IsFalse(skipDupTrue.IsChecked);
        dialogTrue.Close();
    }

    [STATestMethod]
    public void ExtractFilteredLinesAudio_RespectsApplyEffectsOption()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_adb_fx_{Guid.NewGuid():N}");
        string dryDir = Path.Combine(tempDir, "dry");
        string wetDir = Path.Combine(tempDir, "wet");
        Directory.CreateDirectory(dryDir);
        Directory.CreateDirectory(wetDir);

        try
        {
            const int strRef = 123456;
            const int sourceId = 300;
            const string convoName = "Test_Conv_FX";
            const string speakerName = "SpeakerA";
            string packagePath = Path.Combine(tempDir, "BioD_TestFx_LOC_INT.pcc");

            byte[] sourceWav = CreateSineWavePcm(sampleCount: 5000);
            CreateTestConversationPackage(packagePath, convoName, speakerName, strRef, sourceId, sourceWav);

            var line = new ConvoLine(strRef, speakerName, convoName) { Line = "Test line" };
            var conversation = new Conversation(convoName, false, new FileKeyExportPair(0, 0));
            var conversations = new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase)
            {
                [convoName] = conversation
            };
            var fileList = new[] { new FileNameDirKeyPair(Path.GetFileName(packagePath), 0) };
            var contentDirs = new[] { "BioGame" };
            var filePathIndex = new Dictionary<int, string> { [0] = packagePath };

            WithAssetDatabaseWindow(window =>
            {
                var dryResult = window.ExtractFilteredLinesAudio(
                    [line], conversations, dryDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: false, skipDuplicates: false,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex);

                var wetResult = window.ExtractFilteredLinesAudio(
                    [line], conversations, wetDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: true, skipDuplicates: false,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex);

                Assert.AreEqual(1, dryResult.ConversationsProcessed);
                Assert.AreEqual(1, dryResult.AudioFilesExtracted);
                Assert.AreEqual(0, dryResult.DuplicatesSkipped);
                Assert.AreEqual(1, wetResult.ConversationsProcessed);
                Assert.AreEqual(1, wetResult.AudioFilesExtracted);
                Assert.AreEqual(0, wetResult.DuplicatesSkipped);
            });

            string dryFile = Directory.GetFiles(dryDir, "*.wav").Single();
            string wetFile = Directory.GetFiles(wetDir, "*.wav").Single();

            byte[] dryBytes = File.ReadAllBytes(dryFile);
            byte[] wetBytes = File.ReadAllBytes(wetFile);

            CollectionAssert.AreEqual(ReadPcmBytes(sourceWav), ReadPcmBytes(dryBytes),
                "Extracting without effects must preserve the dry audio samples.");
            Assert.IsGreaterThan(dryBytes.Length, wetBytes.Length,
                "Extracting with Wwise bank effects must include the effect's tail.");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [STATestMethod]
    public void ExtractFilteredLinesAudio_SkipsSameNamedWwiseStreamsAcrossFilesWhenEnabled()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_adb_dup_{Guid.NewGuid():N}");
        string withDupDir = Path.Combine(tempDir, "with_dups");
        string dedupDir = Path.Combine(tempDir, "dedup");
        Directory.CreateDirectory(withDupDir);
        Directory.CreateDirectory(dedupDir);

        try
        {
            const int sharedStrRef = 123456;
            const int uniqueStrRef = 234567;
            const string speakerName = "SpeakerA";
            byte[] wavBytes = CreateSineWavePcm(sampleCount: 5000);

            string pkgAPath = Path.Combine(tempDir, "BioD_ConvA_LOC_INT.pcc");
            string pkgBPath = Path.Combine(tempDir, "BioD_ConvB_LOC_INT.pcc");
            string pkgCPath = Path.Combine(tempDir, "BioD_ConvC_LOC_INT.pcc");

            CreateMultiLineConversationPackage(pkgAPath, "ConvA", speakerName,
                [(sharedStrRef, "VO_123456_m", 300)], wavBytes);
            CreateMultiLineConversationPackage(pkgBPath, "ConvB", speakerName,
                [(sharedStrRef, "vo_123456_m", 301), (uniqueStrRef, "VO_234567_m", 302)], wavBytes);
            CreateMultiLineConversationPackage(pkgCPath, "ConvC", speakerName,
                [(sharedStrRef, "VO_123456_m", 303)], wavBytes);

            List<ConvoLine> lines =
            [
                new(sharedStrRef, speakerName, "ConvA") { Line = "Shared line" },
                new(sharedStrRef, speakerName, "ConvB") { Line = "Shared line" },
                new(uniqueStrRef, speakerName, "ConvB") { Line = "Unique line" },
                new(sharedStrRef, speakerName, "ConvC") { Line = "Shared line" }
            ];
            var conversations = new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase)
            {
                ["ConvA"] = new("ConvA", false, new FileKeyExportPair(0, 0)),
                ["ConvB"] = new("ConvB", false, new FileKeyExportPair(1, 0)),
                ["ConvC"] = new("ConvC", false, new FileKeyExportPair(2, 0))
            };
            var fileList = new[]
            {
                new FileNameDirKeyPair(Path.GetFileName(pkgAPath), 0),
                new FileNameDirKeyPair(Path.GetFileName(pkgBPath), 0),
                new FileNameDirKeyPair(Path.GetFileName(pkgCPath), 0)
            };
            var contentDirs = new[] { "BioGame" };
            var filePathIndex = new Dictionary<int, string>
            {
                [0] = pkgAPath,
                [1] = pkgBPath,
                [2] = pkgCPath
            };

            WithAssetDatabaseWindow(window =>
            {
                var withDupResult = window.ExtractFilteredLinesAudio(
                    lines, conversations, withDupDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: false, applyEffects: false, skipDuplicates: false,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex);

                Assert.AreEqual(3, withDupResult.ConversationsProcessed);
                Assert.AreEqual(4, withDupResult.AudioFilesExtracted);
                Assert.AreEqual(0, withDupResult.DuplicatesSkipped);
                Assert.AreEqual(4, Directory.GetFiles(withDupDir, "*.wav", SearchOption.AllDirectories).Length);
                Assert.IsTrue(Directory.Exists(Path.Combine(withDupDir, "ConvC")));

                var dedupResult = window.ExtractFilteredLinesAudio(
                    lines, conversations, dedupDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: false, applyEffects: false, skipDuplicates: true,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex);

                Assert.AreEqual(2, dedupResult.ConversationsProcessed);
                Assert.AreEqual(2, dedupResult.AudioFilesExtracted);
                Assert.AreEqual(2, dedupResult.DuplicatesSkipped);
                Assert.AreEqual(2, Directory.GetFiles(dedupDir, "*.wav", SearchOption.AllDirectories).Length);
                Assert.IsFalse(Directory.Exists(Path.Combine(dedupDir, "ConvC")),
                    "Subfolder should not be created when every line in the conversation was skipped as a duplicate.");
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    private static void CreateMultiLineConversationPackage(string path, string convoName, string speakerName, (int StrRef, string StreamName, int SourceId)[] lines, byte[] wavBytes)
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage(path, MEGame.LE3);
        ExportEntry convExport = pkg.CreateExport(convoName, "BioConversation", indexed: false);

        var entryList = new ArrayProperty<StructProperty>("m_EntryList");
        var startingList = new ArrayProperty<IntProperty>("m_StartingList");
        for (int i = 0; i < lines.Length; i++)
        {
            var (strRef, streamName, sourceId) = lines[i];
            startingList.Add(new IntProperty(i));
            entryList.Add(new StructProperty("BioDialogEntryNode", false,
                new ArrayProperty<StructProperty>("ReplyListNew"),
                new ArrayProperty<IntProperty>("aSpeakerList"),
                new IntProperty(0, "nSpeakerIndex"),
                new IntProperty(0, "nListenerIndex"),
                new BoolProperty(false, "bSkippable"),
                new StringRefProperty(strRef, "srText"),
                new IntProperty(-1, "nConditionalFunc"),
                new IntProperty(-1, "nConditionalParam"),
                new IntProperty(-1, "nStateTransition"),
                new IntProperty(-1, "nStateTransitionParam"),
                new IntProperty(i + 1, "nExportID"),
                new IntProperty(-1, "nScriptIndex"),
                new IntProperty(0, "nCameraIntimacy"),
                new BoolProperty(false, "bFireConditional"),
                new BoolProperty(false, "bAmbient"),
                new BoolProperty(false, "bNonTextLine"),
                new BoolProperty(false, "bIgnoreBodyGestures"),
                new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", MEGame.LE3, "eGUIStyle")));

            ExportEntry streamExport = pkg.CreateExport(streamName, "WwiseStream", indexed: false);
            streamExport.WritePropertiesAndBinary(
                new PropertyCollection { new IntProperty(sourceId, "Id") },
                new WwiseStream
                {
                    Id = sourceId,
                    EmbeddedData = wavBytes
                });
        }

        convExport.WriteProperties(new PropertyCollection
        {
            startingList,
            entryList,
            new ArrayProperty<StructProperty>("m_ReplyList"),
            new ArrayProperty<NameProperty>([new NameProperty(speakerName)], "m_aSpeakerList")
        });

        pkg.Save(path);
    }

    private static void CreateTestConversationPackage(string path, string convoName, string speakerName, int strRef, int sourceId, byte[] wavBytes)
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage(path, MEGame.LE3);

        // BioConversation with one entry spoken by speakerName
        ExportEntry convExport = pkg.CreateExport(convoName, "BioConversation", indexed: false);
        var entryStruct = new StructProperty("BioDialogEntryNode", false,
            new ArrayProperty<StructProperty>("ReplyListNew"),
            new ArrayProperty<IntProperty>("aSpeakerList"),
            new IntProperty(0, "nSpeakerIndex"),
            new IntProperty(0, "nListenerIndex"),
            new BoolProperty(false, "bSkippable"),
            new StringRefProperty(strRef, "srText"),
            new IntProperty(-1, "nConditionalFunc"),
            new IntProperty(-1, "nConditionalParam"),
            new IntProperty(-1, "nStateTransition"),
            new IntProperty(-1, "nStateTransitionParam"),
            new IntProperty(1, "nExportID"),
            new IntProperty(-1, "nScriptIndex"),
            new IntProperty(0, "nCameraIntimacy"),
            new BoolProperty(false, "bFireConditional"),
            new BoolProperty(false, "bAmbient"),
            new BoolProperty(false, "bNonTextLine"),
            new BoolProperty(false, "bIgnoreBodyGestures"),
            new EnumProperty("GUI_STYLE_NONE", "EConvGUIStyles", MEGame.LE3, "eGUIStyle"));

        convExport.WriteProperties(new PropertyCollection
        {
            new ArrayProperty<IntProperty>([new IntProperty(0)], "m_StartingList"),
            new ArrayProperty<StructProperty>([entryStruct], "m_EntryList"),
            new ArrayProperty<StructProperty>("m_ReplyList"),
            new ArrayProperty<NameProperty>([new NameProperty(speakerName)], "m_aSpeakerList")
        });

        // WwiseStream holding embedded WAV data matching {strRef}_m
        ExportEntry streamExport = pkg.CreateExport($"VO_{strRef}_m", "WwiseStream", indexed: false);
        streamExport.WritePropertiesAndBinary(
            new PropertyCollection { new IntProperty(sourceId, "Id") },
            new WwiseStream
            {
                Id = sourceId,
                EmbeddedData = wavBytes
            });

        // WwiseBank containing a Delay FX ShareSet attached to a Sound referencing sourceId
        ExportEntry bankExport = WwisePackageSync.CreateNewBankExport(pkg, "TestFxBank");
        var bankBinary = bankExport.GetBinaryData<WwiseBank>();
        var bank = bankBinary.Bank;

        const uint delayPluginId = 0x006A0003u;
        var shareSet = WwiseBankFactory.CreateItem(HircType.FxShareSet, 400);
        ((FxBase)shareSet.Item).Plugin.PluginId = delayPluginId;
        ((FxBase)shareSet.Item).PluginParameters.PluginParams = PluginParamRegistry.CreateDefault(delayPluginId);
        bank.HIRC.Items.Add(shareSet);

        var sound = WwiseBankFactory.CreateSound(200, (uint)sourceId, StreamType.StreamTypeInner.Streaming, 0);
        var fx = ((Sound)sound.Item).NodeBaseParameters.FxParams;
        fx.IsOverrideParentFx = true;
        fx.NumFx = 1;
        fx.FxChunks.Add(new FxChunk { Id = 400, FxIndex = 0, IsShareSet = true });
        bank.HIRC.Items.Add(sound);

        bankExport.WriteBinary(bankBinary);
        pkg.Save(path);
    }

    private static byte[] CreateSineWavePcm(int sampleCount)
    {
        using var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(ms, new WaveFormat(48000, 16, 1)))
        {
            for (int i = 0; i < sampleCount; i++)
            {
                writer.WriteSample(0.5f * MathF.Sin(i * 0.05f));
            }
        }
        return ms.ToArray();
    }

    private static byte[] ReadPcmBytes(byte[] wavBytes)
    {
        using var reader = new WaveFileReader(new MemoryStream(wavBytes));
        using var ms = new MemoryStream();
        reader.CopyTo(ms);
        return ms.ToArray();
    }

    private static void WithAssetDatabaseWindow(Action<AssetDatabaseWindow> action)
    {
        var deferSaving = typeof(Settings).GetField("_deferSaving", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = deferSaving.GetValue(null);
        var settings = typeof(Settings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.CanRead && p.CanWrite).ToDictionary(p => p, p => p.GetValue(null));
        deferSaving.SetValue(null, true);
        AssetDatabaseWindow window = null;
        try
        {
            window = new AssetDatabaseWindow();
            action(window);
        }
        finally
        {
            window?.Close();
            foreach (var (property, value) in settings)
            {
                property.SetValue(null, value);
            }
            deferSaving.SetValue(null, previous);
        }
    }
}
