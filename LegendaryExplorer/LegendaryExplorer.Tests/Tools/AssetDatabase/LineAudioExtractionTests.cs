using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.Audio;
using LegendaryExplorer.DialogueEditor;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.Dialogue_Editor.DialogueEditorExperiments;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.GameFilesystem;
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
        var (dialogFalse, singleFalse, _, applyFalse, skipDupFalse, modeFalse, _) = AssetDatabaseWindow.CreateAudioExtractionOptionsDialog(
            owner: null, initialSingleFolder: false, initialSkipMods: true, initialApplyEffects: false, initialSkipDuplicates: false,
            initialOutputMode: AudioExtractionOutputMode.IndividualFiles);
        Assert.IsFalse(applyFalse.IsChecked);
        Assert.IsFalse(skipDupFalse.IsChecked);
        Assert.IsTrue(singleFalse.IsEnabled);
        Assert.AreEqual(AudioExtractionOutputMode.IndividualFiles, modeFalse.GetSelectedMode());
        StringAssert.Contains(((TextBlock)applyFalse.Content).Text, "Wwise");
        StringAssert.Contains(((TextBlock)skipDupFalse.Content).Text, "duplicate");

        modeFalse.UnifiedRadio.IsChecked = true;
        Assert.AreEqual(AudioExtractionOutputMode.UnifiedFile, modeFalse.GetSelectedMode());
        Assert.IsFalse(singleFalse.IsEnabled);

        modeFalse.SplitUnder10MBRadio.IsChecked = true;
        Assert.AreEqual(AudioExtractionOutputMode.SplitUnder10MB, modeFalse.GetSelectedMode());
        Assert.IsFalse(singleFalse.IsEnabled);

        modeFalse.IndividualRadio.IsChecked = true;
        Assert.AreEqual(AudioExtractionOutputMode.IndividualFiles, modeFalse.GetSelectedMode());
        Assert.IsTrue(singleFalse.IsEnabled);
        dialogFalse.Close();

        var (dialogTrue, singleTrue, _, applyTrue, skipDupTrue, modeTrue, _) = AssetDatabaseWindow.CreateAudioExtractionOptionsDialog(
            owner: null, initialSingleFolder: true, initialSkipMods: false, initialApplyEffects: true, initialSkipDuplicates: true,
            initialOutputMode: AudioExtractionOutputMode.SplitUnder10MB);
        Assert.IsTrue(applyTrue.IsChecked);
        Assert.IsTrue(skipDupTrue.IsChecked);
        Assert.IsFalse(singleTrue.IsEnabled);
        Assert.AreEqual(AudioExtractionOutputMode.SplitUnder10MB, modeTrue.GetSelectedMode());
        applyTrue.IsChecked = false;
        skipDupTrue.IsChecked = false;
        Assert.IsFalse(applyTrue.IsChecked);
        Assert.IsFalse(skipDupTrue.IsChecked);
        dialogTrue.Close();
    }

    [STATestMethod]
    public void DialogueEditorOptionsDialogs_ShowAndTrackOutputModeOptions()
    {
        var (speakerDialog, _, speakerModeSelector, _) = DialogueEditorWindow.CreateSpeakerAudioExtractionOptionsDialog(
            owner: null, maleAudioCount: 5, femaleAudioCount: 3, initialApplyEffects: false, initialOutputMode: AudioExtractionOutputMode.UnifiedFile);
        Assert.AreEqual(AudioExtractionOutputMode.UnifiedFile, speakerModeSelector.GetSelectedMode());
        speakerModeSelector.SplitUnder10MBRadio.IsChecked = true;
        Assert.AreEqual(AudioExtractionOutputMode.SplitUnder10MB, speakerModeSelector.GetSelectedMode());
        speakerDialog.Close();

        var (tagDialog, tagModeSelector, _) = DialogueEditorExperimentsM.CreateSpeakerTagExtractionOptionsDialog(
            owner: null, initialOutputMode: AudioExtractionOutputMode.SplitUnder10MB);
        Assert.AreEqual(AudioExtractionOutputMode.SplitUnder10MB, tagModeSelector.GetSelectedMode());
        tagModeSelector.UnifiedRadio.IsChecked = true;
        Assert.AreEqual(AudioExtractionOutputMode.UnifiedFile, tagModeSelector.GetSelectedMode());
        tagDialog.Close();
    }

    [STATestMethod]
    public void ExtractFilteredLinesAudio_UnifiedAndSplitModesCombineClipsSequentially()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_adb_unified_{Guid.NewGuid():N}");
        string unifiedDir = Path.Combine(tempDir, "unified");
        string splitDir = Path.Combine(tempDir, "split");
        Directory.CreateDirectory(unifiedDir);
        Directory.CreateDirectory(splitDir);

        try
        {
            const string speakerName = "SpeakerA";
            byte[] wav1 = CreateSineWavePcm(sampleCount: 3000); // 6000 bytes PCM
            byte[] wav2 = CreateSineWavePcm(sampleCount: 3000); // 6000 bytes PCM
            byte[] wav3 = CreateSineWavePcm(sampleCount: 3000); // 6000 bytes PCM

            string pkgAPath = Path.Combine(tempDir, "BioD_ConvA_LOC_INT.pcc");
            string pkgBPath = Path.Combine(tempDir, "BioD_ConvB_LOC_INT.pcc");

            CreateMultiLineConversationPackage(pkgAPath, "ConvA", speakerName,
                [(100001, "VO_100001_m", 300), (100002, "VO_100002_m", 301)], wav1);
            CreateMultiLineConversationPackage(pkgBPath, "ConvB", speakerName,
                [(100003, "VO_100003_m", 302)], wav3);

            List<ConvoLine> lines =
            [
                new(100001, speakerName, "ConvA") { Line = "Line 1" },
                new(100002, speakerName, "ConvA") { Line = "Line 2" },
                new(100003, speakerName, "ConvB") { Line = "Line 3" }
            ];
            var conversations = new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase)
            {
                ["ConvA"] = new("ConvA", false, new FileKeyExportPair(0, 0)),
                ["ConvB"] = new("ConvB", false, new FileKeyExportPair(1, 0))
            };
            var fileList = new[]
            {
                new FileNameDirKeyPair(Path.GetFileName(pkgAPath), 0),
                new FileNameDirKeyPair(Path.GetFileName(pkgBPath), 0)
            };
            var contentDirs = new[] { "BioGame" };
            var filePathIndex = new Dictionary<int, string>
            {
                [0] = pkgAPath,
                [1] = pkgBPath
            };

            WithAssetDatabaseWindow(window =>
            {
                var unifiedResult = window.ExtractFilteredLinesAudio(
                    lines, conversations, unifiedDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: false, applyEffects: false, skipDuplicates: true,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex,
                    outputMode: AudioExtractionOutputMode.UnifiedFile, combinedBaseLabel: speakerName);

                Assert.AreEqual(2, unifiedResult.ConversationsProcessed);
                Assert.AreEqual(3, unifiedResult.AudioFilesExtracted);
                Assert.AreEqual(1, unifiedResult.OutputFilesWritten);
                Assert.AreEqual(0, Directory.GetDirectories(unifiedDir).Length,
                    "Unified mode must not create per-conversation subfolders.");

                string unifiedFile = Directory.GetFiles(unifiedDir, "*.wav").Single();
                Assert.AreEqual("SpeakerA_M.wav", Path.GetFileName(unifiedFile));
                byte[] expectedAllPcm = ReadPcmBytes(wav1).Concat(ReadPcmBytes(wav1)).Concat(ReadPcmBytes(wav3)).ToArray();
                CollectionAssert.AreEqual(expectedAllPcm, ReadPcmBytes(File.ReadAllBytes(unifiedFile)));

                // Limit 13,000 bytes -> 2 clips (12,000 + header) fit in part 1, 3rd clip rolls over to part 2
                var splitResult = window.ExtractFilteredLinesAudio(
                    lines, conversations, splitDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: false, applyEffects: false, skipDuplicates: true,
                    MEGame.LE3, tempDir, fileList, contentDirs, filePathIndex,
                    outputMode: AudioExtractionOutputMode.SplitUnder10MB, combinedBaseLabel: speakerName, maxSplitFileSizeBytes: 13_000);

                Assert.AreEqual(2, splitResult.ConversationsProcessed);
                Assert.AreEqual(3, splitResult.AudioFilesExtracted);
                Assert.AreEqual(2, splitResult.OutputFilesWritten);

                string[] splitFiles = Directory.GetFiles(splitDir, "*.wav").OrderBy(f => f).ToArray();
                Assert.AreEqual(2, splitFiles.Length);
                Assert.AreEqual("SpeakerA_M_part001.wav", Path.GetFileName(splitFiles[0]));
                Assert.AreEqual("SpeakerA_M_part002.wav", Path.GetFileName(splitFiles[1]));
                foreach (string splitFile in splitFiles)
                {
                    Assert.IsLessThan(13_000L, new FileInfo(splitFile).Length);
                }

                byte[] reassembledSplitPcm = splitFiles.SelectMany(f => ReadPcmBytes(File.ReadAllBytes(f))).ToArray();
                CollectionAssert.AreEqual(expectedAllPcm, reassembledSplitPcm);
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

    [TestMethod]
    public void ExtractAudioFilesForSpeaker_WithConcatenator_WritesUnifiedAndSplitAudio()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lex_de_concat_{Guid.NewGuid():N}");
        string unifiedDir = Path.Combine(tempDir, "unified");
        string splitDir = Path.Combine(tempDir, "split");
        Directory.CreateDirectory(unifiedDir);
        Directory.CreateDirectory(splitDir);

        try
        {
            const string speakerName = "Garrus";
            byte[] wav = CreateSineWavePcm(sampleCount: 3000); // 6000 bytes PCM
            string pkgPath = Path.Combine(tempDir, "BioD_DE_LOC_INT.pcc");
            CreateMultiLineConversationPackage(pkgPath, "ConvDE", speakerName,
                [(200001, "VO_200001_m", 400), (200002, "VO_200002_m", 401), (200003, "VO_200003_m", 402)], wav);

            using IMEPackage pkg = MEPackageHandler.OpenMEPackage(pkgPath);
            var convoExport = pkg.Exports.Single(e => e.ClassName == "BioConversation");
            var convoData = new ConversationExtended(convoExport);
            convoData.LoadConversation((_, _) => "Line", true);
            var speakerNodes = convoData.EntryList.ToList();

            using (var unified = new WaveAudioConcatenator(unifiedDir, "Garrus_M", AudioExtractionOutputMode.UnifiedFile))
            {
                int count = DialogueEditorWindow.ExtractAudioFilesForSpeaker(
                    speakerNodes, speakerName, includeDialogueText: false, extractMale: true, extractFemale: false,
                    unifiedDir, audioPackage: pkg, audioConcatenator: unified);
                unified.Complete();

                Assert.AreEqual(3, count);
                Assert.AreEqual(1, unified.OutputFiles.Count);
            }

            using (var split = new WaveAudioConcatenator(splitDir, "Garrus_M", AudioExtractionOutputMode.SplitUnder10MB, maxFileSizeBytes: 13_000))
            {
                int count = DialogueEditorWindow.ExtractAudioFilesForSpeaker(
                    speakerNodes, speakerName, includeDialogueText: false, extractMale: true, extractFemale: false,
                    splitDir, audioPackage: pkg, audioConcatenator: split);
                split.Complete();

                Assert.AreEqual(3, count);
                Assert.AreEqual(2, split.OutputFiles.Count);
                foreach (string file in split.OutputFiles)
                {
                    Assert.IsLessThan(13_000L, new FileInfo(file).Length);
                }
            }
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

    [STATestMethod]
    public void SkipMods_WhenModOverridesLowerMountedBioWareDlc_ExtractsFromHighestBioWareDlc()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lex_adb_skipmods_{Guid.NewGuid():N}");
        string outSkipModsDir = Path.Combine(tempRoot, "out_skip_mods");
        string outDiskOnlyFallbackDir = Path.Combine(tempRoot, "out_disk_fallback");
        string outIncludeModsDir = Path.Combine(tempRoot, "out_include_mods");
        Directory.CreateDirectory(outSkipModsDir);
        Directory.CreateDirectory(outDiskOnlyFallbackDir);
        Directory.CreateDirectory(outIncludeModsDir);

        try
        {
            const string sharedFileName = "BioD_Shared_LOC_INT.pcc";
            const string modOnlyFileName = "BioD_ModOnly_LOC_INT.pcc";
            const string speakerName = "SpeakerA";

            string baseCooked = Path.Combine(tempRoot, "BioGame", "CookedPCConsole");
            string dlcLowCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_EXP_Pack001", "CookedPCConsole");
            string dlcHighCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_EXP_Pack003", "CookedPCConsole");
            string dlcModCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_MOD_MyOverhaul", "CookedPCConsole");
            Directory.CreateDirectory(baseCooked);
            Directory.CreateDirectory(dlcLowCooked);
            Directory.CreateDirectory(dlcHighCooked);
            Directory.CreateDirectory(dlcModCooked);

            new MountFile(MEGame.LE3) { MountPriority = 1000, MountFlags = new MountFlag(0, true) }.WriteMountFile(Path.Combine(dlcLowCooked, "Mount.dlc"));
            new MountFile(MEGame.LE3) { MountPriority = 3000, MountFlags = new MountFlag(0, true) }.WriteMountFile(Path.Combine(dlcHighCooked, "Mount.dlc"));
            new MountFile(MEGame.LE3) { MountPriority = 5000, MountFlags = new MountFlag(0, true) }.WriteMountFile(Path.Combine(dlcModCooked, "Mount.dlc"));

            // Distinct waveforms so we can assert exactly which layer's audio was extracted
            byte[] baseWav = CreateSineWavePcm(sampleCount: 1200);
            byte[] dlcLowWav = CreateSineWavePcm(sampleCount: 2200);
            byte[] dlcHighWav = CreateSineWavePcm(sampleCount: 3200);
            byte[] modWav = CreateSineWavePcm(sampleCount: 4200);

            string basePcc = Path.Combine(baseCooked, sharedFileName);
            string dlcLowPcc = Path.Combine(dlcLowCooked, sharedFileName);
            string dlcHighPcc = Path.Combine(dlcHighCooked, sharedFileName);
            string dlcModPcc = Path.Combine(dlcModCooked, sharedFileName);
            string modOnlyPcc = Path.Combine(dlcModCooked, modOnlyFileName);

            CreateMultiLineConversationPackage(basePcc, "SharedConv", speakerName, [(500001, "VO_500001_m", 501)], baseWav);
            CreateMultiLineConversationPackage(dlcLowPcc, "SharedConv", speakerName, [(500001, "VO_500001_m", 502)], dlcLowWav);
            CreateMultiLineConversationPackage(dlcHighPcc, "SharedConv", speakerName, [(500001, "VO_500001_m", 503)], dlcHighWav);
            CreateMultiLineConversationPackage(dlcModPcc, "SharedConv", speakerName, [(500001, "VO_500001_m", 504)], modWav);
            CreateMultiLineConversationPackage(modOnlyPcc, "ModOnlyConv", speakerName, [(500002, "VO_500002_m", 505)], modWav);

            string[] contentDirs = ["CookedPCConsole", "DLC_EXP_Pack001", "DLC_EXP_Pack003", "DLC_MOD_MyOverhaul"];
            FileNameDirKeyPair[] fileList =
            [
                new(sharedFileName, 0),  // Basegame
                new(sharedFileName, 1),  // BioWare DLC (mount 1000)
                new(sharedFileName, 2),  // BioWare DLC (mount 3000)
                new(sharedFileName, 3),  // Mod DLC (mount 5000)
                new(modOnlyFileName, 3)  // Mod-only file
            ];
            var filePathIndex = new Dictionary<int, string>
            {
                [0] = basePcc,
                [1] = dlcLowPcc,
                [2] = dlcHighPcc,
                [3] = dlcModPcc,
                [4] = modOnlyPcc
            };

            // AssetDB only stores one Conversation record per ConvName — here both point to DLC_MOD_MyOverhaul
            List<Conversation> allConversations =
            [
                new("SharedConv", false, new FileKeyExportPair(3, 1)),
                new("ModOnlyConv", false, new FileKeyExportPair(4, 1))
            ];
            List<ConvoLine> visibleLines =
            [
                new(500001, speakerName, "SharedConv") { Line = "Shared line" },
                new(500002, speakerName, "ModOnlyConv") { Line = "Mod-only line" }
            ];

            var nonModLoadedFiles = MELoadedFiles.GetFilesLoadedInGame(
                MEGame.LE3, forceReload: true, includeAFCs: true, gameRootOverride: tempRoot, includeModDLC: false);

            var resolvedSkipMods = AssetDatabaseWindow.ResolveConversationsForAudioExtraction(
                visibleLines, allConversations, fileList, contentDirs, MEGame.LE3, tempRoot,
                skipMods: true, nonModLoadedFiles, out int skippedModCount, out var resolvedNonModPaths);

            Assert.AreEqual(1, skippedModCount, "Only ModOnlyConv should be skipped; SharedConv exists in a BioWare DLC.");
            Assert.IsTrue(resolvedSkipMods.ContainsKey("SharedConv"));
            Assert.IsFalse(resolvedSkipMods.ContainsKey("ModOnlyConv"));

            // Also verify fallback works even when AssetDB.FileList only recorded the mod copy (BioWare DLC only on disk)
            string[] modOnlyContentDirs = ["DLC_MOD_MyOverhaul"];
            FileNameDirKeyPair[] modOnlyFileList = [new(sharedFileName, 0)];
            List<Conversation> modOnlyDbConvos = [new("SharedConv", false, new FileKeyExportPair(0, 1))];
            var resolvedDiskFallback = AssetDatabaseWindow.ResolveConversationsForAudioExtraction(
                [visibleLines[0]], modOnlyDbConvos, modOnlyFileList, modOnlyContentDirs, MEGame.LE3, tempRoot,
                skipMods: true, nonModLoadedFiles, out int skippedDiskFallback, out var diskFallbackPaths);

            Assert.AreEqual(0, skippedDiskFallback);
            Assert.IsTrue(resolvedDiskFallback.ContainsKey("SharedConv"));
            Assert.AreEqual(dlcHighPcc, diskFallbackPaths["SharedConv"]);

            var resolvedIncludeMods = AssetDatabaseWindow.ResolveConversationsForAudioExtraction(
                visibleLines, allConversations, fileList, contentDirs, MEGame.LE3, tempRoot,
                skipMods: false, nonModLoadedFiles: null, out int skippedWhenNotSkippingMods, out _);
            Assert.AreEqual(0, skippedWhenNotSkippingMods);
            Assert.HasCount(2, resolvedIncludeMods);

            WithAssetDatabaseWindow(window =>
            {
                var skipResult = window.ExtractFilteredLinesAudio(
                    visibleLines, resolvedSkipMods, outSkipModsDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: false, skipDuplicates: false,
                    MEGame.LE3, tempRoot, fileList, contentDirs, filePathIndex,
                    skipMods: true, resolvedNonModPackagePaths: resolvedNonModPaths, nonModLoadedFiles: nonModLoadedFiles);

                Assert.AreEqual(1, skipResult.ConversationsProcessed);
                Assert.AreEqual(1, skipResult.AudioFilesExtracted);
                string extractedFile = Directory.GetFiles(outSkipModsDir, "*.wav").Single();
                CollectionAssert.AreEqual(ReadPcmBytes(dlcHighWav), ReadPcmBytes(File.ReadAllBytes(extractedFile)),
                    "Should extract from the highest-mounted BioWare DLC (DLC_EXP_Pack003), not the DLC_MOD override or basegame.");

                var diskFallbackResult = window.ExtractFilteredLinesAudio(
                    [visibleLines[0]], resolvedDiskFallback, outDiskOnlyFallbackDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: false, skipDuplicates: false,
                    MEGame.LE3, tempRoot, modOnlyFileList, modOnlyContentDirs, new Dictionary<int, string> { [0] = dlcModPcc },
                    skipMods: true, resolvedNonModPackagePaths: diskFallbackPaths, nonModLoadedFiles: nonModLoadedFiles);

                Assert.AreEqual(1, diskFallbackResult.AudioFilesExtracted);
                string diskFallbackFile = Directory.GetFiles(outDiskOnlyFallbackDir, "*.wav").Single();
                CollectionAssert.AreEqual(ReadPcmBytes(dlcHighWav), ReadPcmBytes(File.ReadAllBytes(diskFallbackFile)));

                var includeModsResult = window.ExtractFilteredLinesAudio(
                    [visibleLines[0]], resolvedIncludeMods, outIncludeModsDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: false, skipDuplicates: false,
                    MEGame.LE3, tempRoot, fileList, contentDirs, filePathIndex,
                    skipMods: false);

                Assert.AreEqual(1, includeModsResult.AudioFilesExtracted);
                string modExtractedFile = Directory.GetFiles(outIncludeModsDir, "*.wav").Single();
                CollectionAssert.AreEqual(ReadPcmBytes(modWav), ReadPcmBytes(File.ReadAllBytes(modExtractedFile)),
                    "With skipMods disabled, should extract from the DLC_MOD override.");
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    [STATestMethod]
    public void SkipMods_StreamedAfcOverriddenByModDlc_ReadsBioWareDlcAfc()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"lex_adb_afc_{Guid.NewGuid():N}");
        string outDir = Path.Combine(tempRoot, "out");
        Directory.CreateDirectory(outDir);

        try
        {
            const string sharedFileName = "BioD_AfcTest_LOC_INT.pcc";
            const string afcBaseName = "SharedVoiceBank";
            const string speakerName = "SpeakerA";

            string baseCooked = Path.Combine(tempRoot, "BioGame", "CookedPCConsole");
            string dlcLowCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_EXP_Pack001", "CookedPCConsole");
            string dlcHighCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_EXP_Pack003", "CookedPCConsole");
            string dlcModCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_MOD_AudioOverride", "CookedPCConsole");
            Directory.CreateDirectory(baseCooked);
            Directory.CreateDirectory(dlcLowCooked);
            Directory.CreateDirectory(dlcHighCooked);
            Directory.CreateDirectory(dlcModCooked);

            new MountFile(MEGame.LE3) { MountPriority = 1000, MountFlags = new MountFlag(0, true) }.WriteMountFile(Path.Combine(dlcLowCooked, "Mount.dlc"));
            new MountFile(MEGame.LE3) { MountPriority = 3000, MountFlags = new MountFlag(0, true) }.WriteMountFile(Path.Combine(dlcHighCooked, "Mount.dlc"));
            new MountFile(MEGame.LE3) { MountPriority = 5000, MountFlags = new MountFlag(0, true) }.WriteMountFile(Path.Combine(dlcModCooked, "Mount.dlc"));

            byte[] officialAfcWav = CreateSineWavePcm(sampleCount: 2500);
            byte[] modDistinctWav = CreateSineWavePcm(sampleCount: 4000);

            File.WriteAllBytes(Path.Combine(dlcLowCooked, $"{afcBaseName}.afc"), officialAfcWav);
            File.WriteAllBytes(Path.Combine(dlcModCooked, $"{afcBaseName}.afc"), modDistinctWav);

            string dlcHighPcc = Path.Combine(dlcHighCooked, sharedFileName);
            string dlcModPcc = Path.Combine(dlcModCooked, sharedFileName);
            CreateStreamedConversationPackage(dlcHighPcc, "AfcConv", speakerName, 600001, "VO_600001_m", 601, afcBaseName, officialAfcWav.Length);
            CreateStreamedConversationPackage(dlcModPcc, "AfcConv", speakerName, 600001, "VO_600001_m", 601, afcBaseName, modDistinctWav.Length);

            string[] contentDirs = ["DLC_EXP_Pack003", "DLC_MOD_AudioOverride"];
            FileNameDirKeyPair[] fileList = [new(sharedFileName, 0), new(sharedFileName, 1)];
            List<Conversation> allConversations = [new("AfcConv", false, new FileKeyExportPair(1, 1))];
            List<ConvoLine> visibleLines = [new(600001, speakerName, "AfcConv") { Line = "AFC line" }];

            var nonModLoadedFiles = MELoadedFiles.GetFilesLoadedInGame(
                MEGame.LE3, forceReload: true, includeAFCs: true, gameRootOverride: tempRoot, includeModDLC: false);

            var resolved = AssetDatabaseWindow.ResolveConversationsForAudioExtraction(
                visibleLines, allConversations, fileList, contentDirs, MEGame.LE3, tempRoot,
                skipMods: true, nonModLoadedFiles, out int skippedCount, out var resolvedPaths);

            Assert.AreEqual(0, skippedCount);
            Assert.IsTrue(resolved.ContainsKey("AfcConv"));
            Assert.IsTrue(nonModLoadedFiles.TryGetValue($"{afcBaseName}.afc", out string resolvedAfcPath));
            Assert.AreEqual(Path.Combine(dlcLowCooked, $"{afcBaseName}.afc"), resolvedAfcPath);

            using (IMEPackage checkPkg = MEPackageHandler.OpenMEPackage(dlcHighPcc))
            {
                var checkStream = checkPkg.Exports.Single(e => e.ClassName == "WwiseStream").GetBinaryData<WwiseStream>();
                Assert.AreEqual(afcBaseName, checkStream.Filename);
                Assert.AreEqual(0, checkStream.DataOffset);
                Assert.AreEqual(officialAfcWav.Length, checkStream.DataSize);
                byte[] rawRead = checkStream.ReadRaw(resolvedAfcPath);
                CollectionAssert.AreEqual(officialAfcWav, rawRead);
            }

            WithAssetDatabaseWindow(window =>
            {
                var result = window.ExtractFilteredLinesAudio(
                    visibleLines, resolved, outDir, includeText: false,
                    extractMale: true, extractFemale: false, singleFolder: true, applyEffects: false, skipDuplicates: false,
                    MEGame.LE3, tempRoot, fileList, contentDirs, new Dictionary<int, string> { [0] = dlcHighPcc, [1] = dlcModPcc },
                    skipMods: true, resolvedNonModPackagePaths: resolvedPaths, nonModLoadedFiles: nonModLoadedFiles);

                Assert.AreEqual(1, result.AudioFilesExtracted);
                string extracted = Directory.GetFiles(outDir, "*.wav").Single();
                CollectionAssert.AreEqual(ReadPcmBytes(officialAfcWav), ReadPcmBytes(File.ReadAllBytes(extracted)),
                    "Should read streamed audio from the BioWare DLC AFC, never the DLC_MOD AFC.");
            });
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, true);
            }
        }
    }

    private static void CreateStreamedConversationPackage(string path, string convoName, string speakerName, int strRef, string streamName, int sourceId, string afcFilename, int dataSize)
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage(path, MEGame.LE3);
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

        ExportEntry streamExport = pkg.CreateExport(streamName, "WwiseStream", indexed: false);
        streamExport.WritePropertiesAndBinary(
            new PropertyCollection
            {
                new NameProperty(afcFilename, "Filename"),
                new IntProperty(sourceId, "Id")
            },
            new WwiseStream
            {
                Id = sourceId,
                Filename = afcFilename,
                DataOffset = 0,
                DataSize = dataSize
            });

        pkg.Save(path);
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
