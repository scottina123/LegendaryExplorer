using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser;
using ME3Tweaks.Wwiser.Model.Action;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using WwiserAction = ME3Tweaks.Wwiser.Model.Hierarchy.Action;
using WwiserBank = ME3Tweaks.Wwiser.WwiseBank;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class LE2LevelPorterTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow("BioP_CitHub.pcc", "CitHub")]
    [DataRow("BioP_CitHub", "CitHub")]
    [DataRow("BioA_OmgHub050_Normandy", "OmgHub050_Normandy")]
    [DataRow("BioS_OmgHub.pcc", "OmgHub")]
    [DataRow("BioSnd_EndGm1.pcc", "EndGm1")]
    [DataRow("  biop_LE2CitHub.pcc  ", "LE2CitHub")]
    [DataRow("CustomLevel", "CustomLevel")]
    [DataRow("", "")]
    public void ExtractLevelNameStripsPrefixAndExtension(string input, string expected)
    {
        Assert.AreEqual(expected, LE2LevelPorter.ExtractLevelName(input));
    }

    [TestMethod]
    [DataRow("LE2CitHub", true)]
    [DataRow("BioP_LE2_CitHub.pcc", true)]
    [DataRow("01_TestLevel", true)]
    [DataRow("", false)]
    [DataRow("   ", false)]
    [DataRow("BioP_", false)]
    [DataRow("_LeadingUnderscore", false)]
    [DataRow("Cit Hub", false)]
    [DataRow("Cit-Hub", false)]
    [DataRow("Cit.Hub", false)]
    public void IsValidLevelNameValidatesUnrealPackageNames(string input, bool expectedValid)
    {
        bool valid = LE2LevelPorter.IsValidLevelName(input, out string error);
        Assert.AreEqual(expectedValid, valid);
        if (expectedValid)
            Assert.IsNull(error);
        else
            Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }

    [TestMethod]
    public void BuildOutputNameMapRenamesStandardNoUnderscoreAndForeignBioAs()
    {
        var citHubMap = LE2LevelPorter.BuildOutputNameMap(
            "BioP_CitHub",
            ["BioA_CitHub", "BioA_CitHub_100", "BioA_CitHub_500Udina"],
            "BioP_LE2CitHub.pcc");

        Assert.AreEqual("BioP_LE2CitHub", citHubMap["BioP_CitHub"]);
        Assert.AreEqual("BioA_LE2CitHub", citHubMap["BioA_CitHub"]);
        Assert.AreEqual("BioA_LE2CitHub_100", citHubMap["BioA_CitHub_100"]);
        Assert.AreEqual("BioA_LE2CitHub_500Udina", citHubMap["BioA_CitHub_500Udina"]);

        var omgHubMap = LE2LevelPorter.BuildOutputNameMap(
            "BioP_OmgHub",
            ["BioA_OmgHub", "BioA_OmgHub050_Normandy", "BioA_OmgHub1000_Ceiling"],
            "LE2OmgHub");

        Assert.AreEqual("BioP_LE2OmgHub", omgHubMap["BioP_OmgHub"]);
        Assert.AreEqual("BioA_LE2OmgHub", omgHubMap["BioA_OmgHub"]);
        Assert.AreEqual("BioA_LE2OmgHub050_Normandy", omgHubMap["BioA_OmgHub050_Normandy"]);
        Assert.AreEqual("BioA_LE2OmgHub1000_Ceiling", omgHubMap["BioA_OmgHub1000_Ceiling"]);

        var endGm1Map = LE2LevelPorter.BuildOutputNameMap(
            "BioP_EndGm1",
            ["BioA_EndGm1_100", "BioA_Nor", "BioA_Nor_200"],
            "LE2EndGm1");

        Assert.AreEqual("BioP_LE2EndGm1", endGm1Map["BioP_EndGm1"]);
        Assert.AreEqual("BioA_LE2EndGm1_100", endGm1Map["BioA_EndGm1_100"]);
        Assert.AreEqual("BioA_LE2EndGm1_Nor", endGm1Map["BioA_Nor"]);
        Assert.AreEqual("BioA_LE2EndGm1_Nor_200", endGm1Map["BioA_Nor_200"]);
    }

    [TestMethod]
    public void BuildOutputNameMapLeavesNamesUnchangedWhenNullOrSameAndDisambiguatesCollisions()
    {
        var unchangedNull = LE2LevelPorter.BuildOutputNameMap("BioP_CitHub", ["BioA_CitHub", "BioA_CitHub_100"], null);
        Assert.AreEqual("BioP_CitHub", unchangedNull["BioP_CitHub"]);
        Assert.AreEqual("BioA_CitHub", unchangedNull["BioA_CitHub"]);
        Assert.AreEqual("BioA_CitHub_100", unchangedNull["BioA_CitHub_100"]);

        var unchangedSame = LE2LevelPorter.BuildOutputNameMap("BioP_CitHub", ["BioA_CitHub_100"], "CitHub");
        Assert.AreEqual("BioP_CitHub", unchangedSame["BioP_CitHub"]);
        Assert.AreEqual("BioA_CitHub_100", unchangedSame["BioA_CitHub_100"]);

        var disambiguated = LE2LevelPorter.BuildOutputNameMap("BioP_EndGm1", ["BioA_EndGm1_Nor", "BioA_Nor"], "LE2EndGm1");
        Assert.AreEqual("BioA_LE2EndGm1_Nor", disambiguated["BioA_EndGm1_Nor"]);
        Assert.AreEqual("BioA_LE2EndGm1_Nor_2", disambiguated["BioA_Nor"]);
    }

    [TestMethod]
    public void RewriteLevelReferencesUpdatesStreamingTriggerAndLightingRefsWithNumberedNames()
    {
        using MemoryStream emptyLevel = MEPackageHandler.CreateEmptyLevelStream("BioP_LE2CitHub", MEGame.LE3);
        using IMEPackage pkg = MEPackageHandler.OpenMEPackageFromStream(emptyLevel, "BioP_LE2CitHub.pcc");

        var persistentLevel = pkg.FindExport("TheWorld.PersistentLevel");
        Assert.IsNotNull(persistentLevel);

        IEntry enginePkg = pkg.FindImport("Engine") ?? new ImportEntry(pkg, null, "Engine") { ClassName = "Package", PackageFile = "Core" };
        if (enginePkg.UIndex == 0) pkg.AddImport((ImportEntry)enginePkg);

        var levelStreamingClass = new ImportEntry(pkg, enginePkg, "LevelStreamingKismet") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(levelStreamingClass);
        var triggerStreamClass = new ImportEntry(pkg, enginePkg, "BioTriggerStream") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(triggerStreamClass);
        var skyLightClass = new ImportEntry(pkg, enginePkg, "SkyLightComponent") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(skyLightClass);

        var streamingExport = new ExportEntry(pkg, persistentLevel, "LevelStreamingKismet_1") { Class = levelStreamingClass };
        streamingExport.WriteProperty(new NameProperty(NameReference.FromInstancedString("BioA_CitHub_100"), "PackageName"));
        pkg.AddExport(streamingExport);

        var triggerExport = new ExportEntry(pkg, persistentLevel, "BioTriggerStream_1") { Class = triggerStreamClass };
        var stateProps = new PropertyCollection
        {
            new NameProperty(NameReference.FromInstancedString("BioA_CitHub"), "InChunkName"),
            new ArrayProperty<NameProperty>(
                [
                    new NameProperty(NameReference.FromInstancedString("BioA_CitHub_100")),
                    new NameProperty(NameReference.FromInstancedString("BioD_CitHub_100"))
                ],
                "VisibleChunkNames"),
            new ArrayProperty<NameProperty>(
                [
                    new NameProperty(NameReference.FromInstancedString("BioA_CitHub_500Udina"))
                ],
                "LoadChunkNames")
        };
        triggerExport.WriteProperty(new ArrayProperty<StructProperty>([new StructProperty("BioStreamingState", stateProps)], "StreamingStates"));
        pkg.AddExport(triggerExport);

        var skyLightExport = new ExportEntry(pkg, persistentLevel, "SkyLightComponent_1") { Class = skyLightClass };
        skyLightExport.WriteProperty(new ArrayProperty<NameProperty>(
            [
                new NameProperty(NameReference.FromInstancedString("BioA_CitHub_500Udina")),
                new NameProperty(NameReference.FromInstancedString("BioD_Other"))
            ],
            "OtherLevelsToAffect"));
        pkg.AddExport(skyLightExport);

        ((MEPackage)pkg).AdditionalPackagesToCook.Add("BioA_CitHub_100");
        ((MEPackage)pkg).AdditionalPackagesToCook.Add("BioD_Untouched");

        var renameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BioP_CitHub"] = "BioP_LE2CitHub",
            ["BioA_CitHub"] = "BioA_LE2CitHub",
            ["BioA_CitHub_100"] = "BioA_LE2CitHub_100",
            ["BioA_CitHub_500Udina"] = "BioA_LE2CitHub_500Udina"
        };

        int updated = LE2LevelPorter.RewriteLevelReferences(pkg, renameMap);
        Assert.AreEqual(6, updated);

        using MemoryStream saved = pkg.SaveToStream(false);
        saved.Position = 0;
        using IMEPackage reopened = MEPackageHandler.OpenMEPackageFromStream(saved, "BioP_LE2CitHub.pcc");

        var streamingName = reopened.GetUExport(streamingExport.UIndex).GetProperty<NameProperty>("PackageName").Value;
        Assert.AreEqual("BioA_LE2CitHub_100", streamingName.Instanced);
        Assert.AreEqual("BioA_LE2CitHub", streamingName.Name);
        Assert.AreEqual(101, streamingName.Number);

        var states = reopened.GetUExport(triggerExport.UIndex).GetProperty<ArrayProperty<StructProperty>>("StreamingStates");
        Assert.HasCount(1, states);
        Assert.AreEqual("BioA_LE2CitHub", states[0].GetProp<NameProperty>("InChunkName").Value.Instanced);
        var visible = states[0].GetProp<ArrayProperty<NameProperty>>("VisibleChunkNames");
        Assert.AreEqual("BioA_LE2CitHub_100", visible[0].Value.Instanced);
        Assert.AreEqual(101, visible[0].Value.Number);
        Assert.AreEqual("BioD_CitHub_100", visible[1].Value.Instanced);
        var load = states[0].GetProp<ArrayProperty<NameProperty>>("LoadChunkNames");
        Assert.AreEqual("BioA_LE2CitHub_500Udina", load[0].Value.Instanced);

        var otherLevels = reopened.GetUExport(skyLightExport.UIndex).GetProperty<ArrayProperty<NameProperty>>("OtherLevelsToAffect");
        Assert.AreEqual("BioA_LE2CitHub_500Udina", otherLevels[0].Value.Instanced);
        Assert.AreEqual("BioD_Other", otherLevels[1].Value.Instanced);

        var cookList = ((MEPackage)reopened).AdditionalPackagesToCook;
        CollectionAssert.Contains(cookList, "BioA_LE2CitHub_100");
        CollectionAssert.Contains(cookList, "BioD_Untouched");
        CollectionAssert.DoesNotContain(cookList, "BioA_CitHub_100");
    }

    [STATestMethod]
    public void OptionsDialogLoadsXamlAndValidatesLevelRename()
    {
        var dialog = new LE2LevelPortOptionsDialog(null, @"C:\LE2\BioP_CitHub.pcc");
        Assert.IsFalse(dialog.RenameLevel);
        Assert.AreEqual("CitHub", dialog.NewLevelName);
        Assert.IsNull(dialog.EffectiveNewLevelName);
        Assert.IsTrue(dialog.CanContinue);

        dialog.RenameLevel = true;
        Assert.IsNull(dialog.EffectiveNewLevelName);
        Assert.IsTrue(dialog.CanContinue);

        dialog.NewLevelName = "LE2CitHub";
        Assert.AreEqual("LE2CitHub", dialog.EffectiveNewLevelName);
        Assert.IsTrue(dialog.CanContinue);
        StringAssert.Contains(dialog.RenamePreview, "BioP_LE2CitHub.pcc");
        StringAssert.Contains(dialog.RenamePreview, "BioA_LE2CitHub*.pcc");

        dialog.NewLevelName = "Bad Name!";
        Assert.IsFalse(dialog.CanContinue);
        Assert.IsNull(dialog.EffectiveNewLevelName);
    }

    [TestMethod]
    public void BuildOutputNameMapRenamesBioSAndBioSndSublevels()
    {
        var omgMap = LE2LevelPorter.BuildOutputNameMap(
            "BioP_OmgHub",
            ["BioA_OmgHub", "BioS_OmgHub"],
            "OmgHub2");
        Assert.AreEqual("BioP_OmgHub2", omgMap["BioP_OmgHub"]);
        Assert.AreEqual("BioA_OmgHub2", omgMap["BioA_OmgHub"]);
        Assert.AreEqual("BioS_OmgHub2", omgMap["BioS_OmgHub"]);

        var endGm3Map = LE2LevelPorter.BuildOutputNameMap(
            "BioP_EndGm3",
            ["BioSnd_EndGm3", "BioSnd_Nor"],
            "LE2EndGm3");
        Assert.AreEqual("BioSnd_LE2EndGm3", endGm3Map["BioSnd_EndGm3"]);
        Assert.AreEqual("BioSnd_LE2EndGm3_Nor", endGm3Map["BioSnd_Nor"]);

        var proFreMap = LE2LevelPorter.BuildOutputNameMap(
            "BioP_ProFre",
            ["BioS_ProFre", "BioSnd_ProFre"],
            "LE2ProFre");
        Assert.AreEqual("BioS_LE2ProFre", proFreMap["BioS_ProFre"]);
        Assert.AreEqual("BioSnd_LE2ProFre", proFreMap["BioSnd_ProFre"]);
    }

    [TestMethod]
    public void ResolveAfcNameUsesUserNameOrAutoIncrementsSampleInDestination()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LEX_AfcNameTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            Assert.AreEqual("Audio_OmgHub2", LE2BioSndConverter.DefaultSampleAfcBaseName("BioP_OmgHub2"));
            Assert.IsTrue(LE2BioSndConverter.IsValidAfcName("MyAudio_01.afc", out _));
            Assert.IsFalse(LE2BioSndConverter.IsValidAfcName("Bad Name!", out _));
            Assert.IsFalse(LE2BioSndConverter.IsValidAfcName("_LeadingUnderscore", out _));

            // User-supplied name strips .afc and is returned without incrementing.
            string explicitName = LE2BioSndConverter.ResolveAfcName(" CustomAudio.afc ", "Audio_OmgHub2", tempDir, out bool incExplicit);
            Assert.AreEqual("CustomAudio", explicitName);
            Assert.IsFalse(incExplicit);

            // Blank user name uses sample name when free.
            string first = LE2BioSndConverter.ResolveAfcName("", "Audio_OmgHub2", tempDir, out bool inc1);
            Assert.AreEqual("Audio_OmgHub2", first);
            Assert.IsFalse(inc1);

            // When sample name already exists in destination, increments to _2, then _3.
            File.WriteAllBytes(Path.Combine(tempDir, "Audio_OmgHub2.afc"), [1, 2, 3]);
            string second = LE2BioSndConverter.ResolveAfcName(null, "Audio_OmgHub2", tempDir, out bool inc2);
            Assert.AreEqual("Audio_OmgHub2_2", second);
            Assert.IsTrue(inc2);

            File.WriteAllBytes(Path.Combine(tempDir, "Audio_OmgHub2_2.afc"), [1, 2, 3]);
            string third = LE2BioSndConverter.ResolveAfcName("   ", "Audio_OmgHub2", tempDir, out bool inc3);
            Assert.AreEqual("Audio_OmgHub2_3", third);
            Assert.IsTrue(inc3);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [TestMethod]
    public void SingleAfcPackerDeduplicatesIdenticalPayloads()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LEX_AfcPackTest_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string afcPath = Path.Combine(tempDir, "Audio_Test.afc");
            var packer = new LE2BioSndConverter.SingleAfcPacker(afcPath);
            Assert.IsFalse(File.Exists(afcPath)); // Lazy creation

            byte[] clipA = [0x52, 0x49, 0x46, 0x46, 0x08, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45, 0x01, 0x02, 0x03, 0x04];
            byte[] clipB = [0x52, 0x49, 0x46, 0x46, 0x08, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45, 0x09, 0x0A, 0x0B, 0x0C];

            var (off1, sz1, reused1) = packer.AddOrReuse(clipA);
            var (off2, sz2, reused2) = packer.AddOrReuse(clipA);
            var (off3, sz3, reused3) = packer.AddOrReuse(clipB);

            Assert.AreEqual(0, off1);
            Assert.AreEqual(clipA.Length, sz1);
            Assert.IsFalse(reused1);

            Assert.AreEqual(0, off2);
            Assert.AreEqual(clipA.Length, sz2);
            Assert.IsTrue(reused2);

            Assert.AreEqual(clipA.Length, off3);
            Assert.AreEqual(clipB.Length, sz3);
            Assert.IsFalse(reused3);
            Assert.AreEqual(2, packer.WrittenCount);
            Assert.AreEqual(clipA.Length + clipB.Length, new FileInfo(afcPath).Length);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [TestMethod]
    public void RemapBankBusesForLE3RemapsNodeMusicAndActionBusIds()
    {
        uint le2AmbStream = WwiseHelper.GetId("Ambiences - Streaming");
        uint le2AmbNonStream = WwiseHelper.GetId("Ambiences - NonStreaming");
        uint le2Music = WwiseHelper.GetId("Music");

        uint le3AmbStream = WwiseHelper.GetId("Env-Snd-1-Amb-Stream");
        uint le3AmbNonStream = WwiseHelper.GetId("Env-Snd-1-Amb-NonStream");
        uint le3Music = WwiseHelper.GetId("NonSlowdown-Music");

        // Build a minimal v134 WwiseBank with:
        // 1. ActorMixer (IHasNode) using LE2 Ambiences - Streaming
        // 2. MusicSwitch (EmptyHircItem) using LE2 Music at offset 4
        // 3. Action (IsBus=true) targeting LE2 Ambiences - NonStreaming
        var actorMixer = new ActorMixer { Id = 0x1001 };
        actorMixer.NodeBaseParameters.OverrideBusId = le2AmbStream;

        byte[] musicSwitchData = new byte[12];
        musicSwitchData[0] = 0x06; // uFlags
        musicSwitchData[1] = 0x00; // bIsOverrideParentFX
        musicSwitchData[2] = 0x00; // uNumFx
        musicSwitchData[3] = 0x00; // bOverrideAttachmentParams
        BinaryPrimitives.WriteUInt32LittleEndian(musicSwitchData.AsSpan(4, 4), le2Music);
        var musicSwitch = new EmptyHircItem { Id = 0x1002, Data = musicSwitchData };

        var busAction = new WwiserAction
        {
            Id = 0x1003,
            Type = new ActionType { Value = ActionTypeValue.Duck },
            TargetId = le2AmbNonStream,
            IsBus = true,
            ActionParams = new Empty()
        };

        var bank = new WwiserBank
        {
            BKHD = new ME3Tweaks.Wwiser.Model.BankHeaderChunk { BankGeneratorVersion = 134, SoundBankId = 0x12345678 },
            HIRC = new ME3Tweaks.Wwiser.Model.HierarchyChunk
            {
                Items =
                [
                    new HircItemContainer { Type = new HircSmartType { Value = HircType.ActorMixer }, Item = actorMixer },
                    new HircItemContainer { Type = new HircSmartType { Value = HircType.MusicSwitch }, Item = musicSwitch },
                    new HircItemContainer { Type = new HircSmartType { Value = HircType.Action }, Item = busAction }
                ]
            }
        };

        using var srcMs = new MemoryStream();
        WwiseBankParser.Serialize(bank, srcMs);
        byte[] origBytes = srcMs.ToArray();

        byte[] remappedBytes = LE2BioSndConverter.RemapBankBusesForLE3(origBytes, out int remappedCount, out bool isLegacyV38);
        Assert.IsFalse(isLegacyV38);
        Assert.AreEqual(3, remappedCount);
        Assert.IsNotNull(remappedBytes);

        using var verifyMs = new MemoryStream(remappedBytes, false);
        var reparsed = WwiseBankParser.Deserialize(verifyMs);
        var reparsedMixer = reparsed.HIRC.Items[0].Item as ActorMixer;
        Assert.IsNotNull(reparsedMixer);
        Assert.AreEqual(le3AmbStream, reparsedMixer.NodeBaseParameters.OverrideBusId);

        var reparsedMusic = reparsed.HIRC.Items[1].Item as EmptyHircItem;
        Assert.IsNotNull(reparsedMusic);
        Assert.AreEqual(le3Music, BinaryPrimitives.ReadUInt32LittleEndian(reparsedMusic.Data.AsSpan(4, 4)));

        var reparsedAction = reparsed.HIRC.Items[2].Item as WwiserAction;
        Assert.IsNotNull(reparsedAction);
        Assert.AreEqual(le3AmbNonStream, reparsedAction.TargetId);

        // Legacy v38 header is detected cleanly without throwing.
        byte[] legacyHeader = new byte[16];
        "BKHD"u8.CopyTo(legacyHeader);
        BinaryPrimitives.WriteUInt32LittleEndian(legacyHeader.AsSpan(4, 4), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(legacyHeader.AsSpan(8, 4), 38);
        Assert.IsNull(LE2BioSndConverter.RemapBankBusesForLE3(legacyHeader, out int legacyCount, out bool legacyFlag));
        Assert.IsTrue(legacyFlag);
        Assert.AreEqual(0, legacyCount);
    }

    [TestMethod]
    public void RemapEnvironmentSettingsAndKismetDelayForLE3()
    {
        Assert.AreEqual("ME3_Room_Small", LE2BioSndConverter.RemapEnvironmentNameForLE3("ME2_Small_Room"));
        Assert.AreEqual("ME3_NightClub", LE2BioSndConverter.RemapEnvironmentNameForLE3("ME2_OmgHub_Club_Dance"));
        Assert.AreEqual("ME3_Room_Medium", LE2BioSndConverter.RemapEnvironmentNameForLE3("ME2_Unknown_Custom_Room"));
        Assert.AreEqual("ME3_Corridor", LE2BioSndConverter.RemapEnvironmentNameForLE3("ME3_Corridor"));

        using MemoryStream emptyLevel = MEPackageHandler.CreateEmptyLevelStream("BioS_Test", MEGame.LE2);
        using IMEPackage pkg = MEPackageHandler.OpenMEPackageFromStream(emptyLevel, "BioS_Test.pcc");

        var sfxPkg = new ImportEntry(pkg, null, "SFXGame") { ClassName = "Package", PackageFile = "Core" };
        pkg.AddImport(sfxPkg);
        var bioDelayClass = new ImportEntry(pkg, sfxPkg, "BioSeqAct_Delay") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(bioDelayClass);
        var delayExport = new ExportEntry(pkg, pkg.FindExport("TheWorld.PersistentLevel.Main_Sequence"), "BioSeqAct_Delay_0")
        {
            Class = bioDelayClass
        };
        delayExport.WriteProperty(new FloatProperty(2.5f, "Duration"));
        pkg.AddExport(delayExport);

        int converted = LE2BioSndConverter.ConvertLE2KismetBeforePort(pkg);
        Assert.AreEqual(1, converted);
        Assert.AreEqual("SeqAct_Delay", delayExport.ClassName);
        Assert.AreEqual("Engine.Default__SeqAct_Delay", delayExport.Archetype?.InstancedFullPath);
    }

    [TestMethod]
    public void WwiseEventCrossGameConversionHandlesNonStreamingAndStreamingEvents()
    {
        using MemoryStream srcStream = MEPackageHandler.CreateEmptyLevelStream("BioS_Src", MEGame.LE2);
        using IMEPackage srcPkg = MEPackageHandler.OpenMEPackageFromStream(srcStream, "BioS_Src.pcc");
        using MemoryStream dstStream = MEPackageHandler.CreateEmptyLevelStream("BioS_Dst", MEGame.LE3);
        using IMEPackage dstPkg = MEPackageHandler.OpenMEPackageFromStream(dstStream, "BioS_Dst.pcc");

        var wwisePkg = new ImportEntry(srcPkg, null, "WwiseAudio") { ClassName = "Package", PackageFile = "Core" };
        srcPkg.AddImport(wwisePkg);
        var bankClass = new ImportEntry(srcPkg, wwisePkg, "WwiseBank") { ClassName = "Class", PackageFile = "Core" };
        srcPkg.AddImport(bankClass);
        var eventClass = new ImportEntry(srcPkg, wwisePkg, "WwiseEvent") { ClassName = "Class", PackageFile = "Core" };
        srcPkg.AddImport(eventClass);
        var streamClass = new ImportEntry(srcPkg, wwisePkg, "WwiseStream") { ClassName = "Class", PackageFile = "Core" };
        srcPkg.AddImport(streamClass);

        var bankExp = new ExportEntry(srcPkg, null, "TestBank") { Class = bankClass };
        bankExp.WriteBinary(new LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank { Unk1 = 1, Unk2 = 1, BnkFile = [] });
        srcPkg.AddExport(bankExp);

        var streamExp = new ExportEntry(srcPkg, null, "TestStream") { Class = streamClass };
        streamExp.WritePropertiesAndBinary(
            new PropertyCollection { new NameProperty("TestAfc", "Filename"), new IntProperty(12345, "Id") },
            new WwiseStream { Unk1 = 1, Unk2 = 1, BulkDataFlags = 1, DataSize = 16, DataOffset = 0, Filename = "TestAfc", Id = 12345 });
        srcPkg.AddExport(streamExp);

        // 1. Non-streaming LE2 WwiseEvent (no Streams property inside Relationships) — must NOT throw NRE or duplicate Relationships.
        var nonStreamEvent = new ExportEntry(srcPkg, null, "Play_NonStream") { Class = eventClass };
        var nonStreamRel = new StructProperty("WwiseRelationships", new PropertyCollection { new ObjectProperty(bankExp.UIndex, "Bank") }, "Relationships");
        var nonStreamPlat = new StructProperty("WwisePlatformRelationships", new PropertyCollection { new IntProperty(1, "Platform"), nonStreamRel });
        nonStreamEvent.WritePropertiesAndBinary(
            new PropertyCollection { new ArrayProperty<StructProperty>([nonStreamPlat], "References") },
            new WwiseEvent { WwiseEventID = 0x11223344 });
        srcPkg.AddExport(nonStreamEvent);

        var rop = new RelinkerOptionsPackage { IsCrossGame = true, PortImportsMemorySafe = false };
        EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, nonStreamEvent, dstPkg, null, true, rop, out var portedNonStreamEntry);
        var portedNonStream = (ExportEntry)portedNonStreamEntry;
        var props1 = portedNonStream.GetProperties();
        var bin1 = portedNonStream.GetBinaryData<WwiseEvent>();
        Assert.AreEqual(1, props1.Count(p => p.Name == "Relationships"));
        Assert.AreEqual(0x11223344, props1.GetProp<IntProperty>("Id")?.Value);
        Assert.IsNotNull(bin1.Links);
        Assert.HasCount(0, bin1.Links[0].WwiseStreams);

        // 2. Streaming LE2 WwiseEvent — must move Streams to binary Links[0].WwiseStreams and relink without duplicating Relationships.
        var streamEvent = new ExportEntry(srcPkg, null, "Play_Stream") { Class = eventClass };
        var streamRel = new StructProperty("WwiseRelationships", new PropertyCollection
        {
            new ObjectProperty(bankExp.UIndex, "Bank"),
            new ArrayProperty<ObjectProperty>([new ObjectProperty(streamExp.UIndex)], "Streams")
        }, "Relationships");
        var streamPlat = new StructProperty("WwisePlatformRelationships", new PropertyCollection { new IntProperty(1, "Platform"), streamRel });
        streamEvent.WritePropertiesAndBinary(
            new PropertyCollection { new ArrayProperty<StructProperty>([streamPlat], "References") },
            new WwiseEvent { WwiseEventID = 0x55667788 });
        srcPkg.AddExport(streamEvent);

        EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, streamEvent, dstPkg, null, true, rop, out var portedStreamEntry);
        var portedStreamEvent = (ExportEntry)portedStreamEntry;
        var props2 = portedStreamEvent.GetProperties();
        var bin2 = portedStreamEvent.GetBinaryData<WwiseEvent>();
        Assert.AreEqual(1, props2.Count(p => p.Name == "Relationships"));
        Assert.IsNull(props2.GetProp<StructProperty>("Relationships").GetProp<ArrayProperty<ObjectProperty>>("Streams"));
        Assert.AreEqual(0x55667788, props2.GetProp<IntProperty>("Id")?.Value);
        Assert.HasCount(1, bin2.Links[0].WwiseStreams);
        var linkedStream = dstPkg.GetUExport(bin2.Links[0].WwiseStreams[0]);
        Assert.AreEqual("WwiseStream", linkedStream.ClassName);
        Assert.AreEqual("TestStream", linkedStream.ObjectName.Instanced);
    }

    [STATestMethod]
    public void OptionsDialogValidatesBioSndAndAfcName()
    {
        var dialog = new LE2LevelPortOptionsDialog(null, @"C:\LE2\BioP_OmgHub.pcc");
        Assert.IsTrue(dialog.PortBioSnd);
        Assert.IsNull(dialog.EffectiveAfcName);
        Assert.IsTrue(dialog.CanContinue);
        StringAssert.Contains(dialog.AfcPreview, "Audio_OmgHub.afc");

        dialog.RenameLevel = true;
        dialog.NewLevelName = "OmgHub2";
        StringAssert.Contains(dialog.AfcPreview, "Audio_OmgHub2.afc");
        StringAssert.Contains(dialog.RenamePreview, "BioS/BioSnd_OmgHub2*.pcc");

        dialog.AfcName = "MyOmegaAudio.afc";
        Assert.AreEqual("MyOmegaAudio", dialog.EffectiveAfcName);
        Assert.IsTrue(dialog.CanContinue);
        StringAssert.Contains(dialog.AfcPreview, "MyOmegaAudio.afc");

        dialog.AfcName = "Invalid Name!";
        Assert.IsFalse(dialog.CanContinue);
        Assert.IsNull(dialog.EffectiveAfcName);

        dialog.PortBioSnd = false;
        Assert.IsTrue(dialog.CanContinue);
        Assert.IsNull(dialog.EffectiveAfcName);
    }
}
