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
    public void CreateAudioExtractionOptionsDialog_ShowsAndTracksBankEffectsCheckbox()
    {
        var (dialogFalse, _, _, applyFalse, _) = AssetDatabaseWindow.CreateAudioExtractionOptionsDialog(
            owner: null, initialSingleFolder: false, initialSkipMods: true, initialApplyEffects: false);
        Assert.IsFalse(applyFalse.IsChecked);
        StringAssert.Contains(((TextBlock)applyFalse.Content).Text, "Wwise");
        dialogFalse.Close();

        var (dialogTrue, _, _, applyTrue, _) = AssetDatabaseWindow.CreateAudioExtractionOptionsDialog(
            owner: null, initialSingleFolder: true, initialSkipMods: false, initialApplyEffects: true);
        Assert.IsTrue(applyTrue.IsChecked);
        applyTrue.IsChecked = false;
        Assert.IsFalse(applyTrue.IsChecked);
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
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: false,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex);

                var wetResult = window.ExtractFilteredLinesAudio(
                    [line], conversations, wetDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: true,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex);

                Assert.AreEqual(1, dryResult.ConversationsProcessed);
                Assert.AreEqual(1, dryResult.AudioFilesExtracted);
                Assert.AreEqual(1, wetResult.ConversationsProcessed);
                Assert.AreEqual(1, wetResult.AudioFilesExtracted);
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
