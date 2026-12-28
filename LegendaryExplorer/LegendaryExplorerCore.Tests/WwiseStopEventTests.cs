using System;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser.Model.Action;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Action = ME3Tweaks.Wwiser.Model.Hierarchy.Action;
using UnrealWwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class WwiseStopEventTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => GlobalTest.Init();

    [TestMethod]
    [DataRow("Play_Amb_Wind", "Stop_Amb_Wind")]
    [DataRow("play_amb_wind", "Stop_amb_wind")]
    [DataRow("Play_Amb_Wind_0", "Stop_Amb_Wind_0")]
    [DataRow("VO_123456_m_Play", "VO_123456_m_Stop")]
    [DataRow("VO_123456_m_Play_0", "VO_123456_m_Stop_0")]
    [DataRow("VO_123456_f_Play_12", "VO_123456_f_Stop_12")]
    [DataRow("Amb_Wind", "Stop_Amb_Wind")]
    public void DeriveStopEventName_FormatsExpectedStopNames(string input, string expected)
    {
        Assert.AreEqual(expected, WwisePackageSync.DeriveStopEventName(input));
    }

    [TestMethod]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CreateStopEventForWwiseEvent_CreatesValidStopEventAndDetectsExisting_LE2AndLE3(MEGame game)
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("StopEventTest.pcc", game);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "SfxBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        const uint streamId = 900001u;
        var (playEvItem, _, sndItem) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_EngineLoop", streamId, StreamType.StreamTypeInner.Streaming, 0);
        bankExport.WriteBinary(coreBank);

        var stream = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "EngineLoop_Stream", streamId, EncodeTestWem());
        var playEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_EngineLoop", playEvItem.Item.Id, [stream]);

        WwiseStopEventResult result = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);

        Assert.IsFalse(result.AlreadyExisted);
        Assert.AreSame(bankExport, result.BankExport);
        Assert.AreEqual("Stop_EngineLoop", result.StopEvent.ObjectName.Instanced);
        Assert.AreEqual(playEvent.Parent.UIndex, result.StopEvent.Parent.UIndex);
        Assert.AreEqual(WwiseHelper.GetId("Stop_EngineLoop"), result.StopEventId);
        Assert.AreEqual(result.StopEventId, WwisePackageSync.GetEventId(result.StopEvent));
        Assert.AreEqual(bankExport.UIndex, WwisePackageSync.GetEventBankIndex(result.StopEvent));
        CollectionAssert.AreEqual(new[] { sndItem.Item.Id }, result.StoppedTargetIds.ToList());
        Assert.AreEqual(0, WwiseHelper.GetReferencedWwiseStreams(result.StopEvent).Count);
        Assert.IsNull(result.StopEvent.GetProperty<FloatProperty>("DurationSeconds"));

        // Verify HIRC Stop Event + Stop Action in the serialized bank
        var reloadedBank = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var stopHircEv = WwiseBankOperations.FindItem(reloadedBank, result.StopEventId, WwiseHircNamespace.Event)?.Item as Event;
        Assert.IsNotNull(stopHircEv);
        Assert.AreEqual(1, stopHircEv.ActionIds.Count);
        var stopAct = WwiseBankOperations.FindItem(reloadedBank, stopHircEv.ActionIds[0], WwiseHircNamespace.Action)?.Item as Action;
        Assert.IsNotNull(stopAct);
        Assert.AreEqual(ActionTypeValue.Stop, stopAct.Type.Value);
        Assert.AreEqual(WwiseActionScope.GameObject, WwiseBankFactory.FlagsToScope(stopAct.Type.Data));
        Assert.AreEqual(sndItem.Item.Id, stopAct.TargetId);
        var activeParams = stopAct.ActionParams as ME3Tweaks.Wwiser.Model.Action.Active;
        var pauseResume = activeParams?.SpecificParams as ME3Tweaks.Wwiser.Model.Action.Specific.PauseResume;
        Assert.IsNotNull(pauseResume);
        Assert.IsTrue(pauseResume.Flags.ApplyToStateTransitions);
        Assert.IsTrue(pauseResume.Flags.ApplyToDynamicSequence);

        // Verify raw serialized bytes encode Stop_E_O (0x0103: low byte 0x03 = GameObject, high byte 0x01 = Stop)
        byte[] rawBankBytes = bankExport.GetBinaryData<UnrealWwiseBank>().BnkFile;
        int actIdOffset = rawBankBytes.AsSpan().IndexOf(BitConverter.GetBytes(stopAct.Id));
        Assert.IsTrue(actIdOffset > 0);
        Assert.AreEqual((byte)0x03, rawBankBytes[actIdOffset + 4], "Stop action must write GameObject scope byte 0x03 (not Global 0x02).");
        Assert.AreEqual((byte)0x01, rawBankBytes[actIdOffset + 5], "Stop action must write Stop opcode byte 0x01.");

        var allStreamIds = new[] { streamId }.ToHashSet();
        var allEventIds = new[] { playEvItem.Item.Id, result.StopEventId }.ToHashSet();
        var issues = WwiseBankOperations.Validate(reloadedBank, allStreamIds, allEventIds);
        Assert.IsFalse(issues.Any(i => i.Severity >= WwiseValidationSeverity.Warning),
            string.Join(Environment.NewLine, issues.Select(i => $"{i.Severity}: {i.Message}")));

        // Calling a second time finds the existing Stop event instead of creating a duplicate
        WwiseStopEventResult second = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);
        Assert.IsTrue(second.AlreadyExisted);
        Assert.AreSame(result.StopEvent, second.StopEvent);
        Assert.AreEqual(result.StopEventId, second.StopEventId);

        // Package round-trips cleanly
        using var saved = pkg.SaveToStream(false);
        saved.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(saved, "StopEventTest.pcc");
        var reopenedStop = reopened.GetUExport(result.StopEvent.UIndex);
        Assert.AreEqual("Stop_EngineLoop", reopenedStop.ObjectName.Instanced);
        Assert.AreEqual(result.StopEventId, WwisePackageSync.GetEventId(reopenedStop));
    }

    [TestMethod]
    public void CreateStopEventForWwiseEvent_OnClonedEvent_StopsOnlyClonedEventTarget()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("ClonedStopTest.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "CloneStopBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        const uint streamId = 900101u;
        var (playEvItem, _, origSndItem) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Alarm", streamId, StreamType.StreamTypeInner.Streaming, 0);
        bankExport.WriteBinary(coreBank);

        var origStream = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Alarm_Stream", streamId, EncodeTestWem());
        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Alarm", playEvItem.Item.Id, [origStream]);

        var cloneResult = EntryCloner.CloneWwiseEventWithDetails(origEvent);
        Assert.IsTrue(cloneResult.RegisteredInBank);

        var origStop = WwisePackageSync.CreateStopEventForWwiseEvent(origEvent);
        var cloneStop = WwisePackageSync.CreateStopEventForWwiseEvent(cloneResult.ClonedEvent);

        Assert.IsFalse(origStop.AlreadyExisted);
        Assert.IsFalse(cloneStop.AlreadyExisted);
        Assert.AreEqual("Stop_Alarm", origStop.StopEvent.ObjectName.Instanced);
        Assert.AreEqual("Stop_Alarm_0", cloneStop.StopEvent.ObjectName.Instanced);
        Assert.AreNotEqual(origStop.StopEventId, cloneStop.StopEventId);
        Assert.AreEqual(origSndItem.Item.Id, origStop.StoppedTargetIds.Single());
        Assert.AreNotEqual(origSndItem.Item.Id, cloneStop.StoppedTargetIds.Single());
    }

    [TestMethod]
    public void CreateStopEventForWwiseEvent_MultiPlayActionEvent_StopsAllPlayedTargets()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("MultiPlayStop.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "MultiPlayBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var snd1 = WwiseBankFactory.CreateSound(501, 910001u, StreamType.StreamTypeInner.Streaming, 0);
        var snd2 = WwiseBankFactory.CreateSound(502, 910002u, StreamType.StreamTypeInner.Streaming, 0);
        var act1 = WwiseBankFactory.CreateAction(511, ActionTypeValue.Play, 501, bankId: bank.BKHD.SoundBankId);
        var act2 = WwiseBankFactory.CreateAction(512, ActionTypeValue.Play, 502, bankId: bank.BKHD.SoundBankId);
        uint playId = WwiseHelper.GetId("Play_DualLayer");
        var ev = WwiseBankFactory.CreateEvent(playId, 511, 512);
        bank.HIRC.Items.AddRange([snd1, snd2, act1, act2, ev]);
        bankExport.WriteBinary(coreBank);

        var playEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_DualLayer", playId, []);

        var result = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);

        Assert.IsFalse(result.AlreadyExisted);
        CollectionAssert.AreEqual(new uint[] { 501, 502 }, result.StoppedTargetIds.ToList());

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var stopEv = (Event)WwiseBankOperations.FindItem(reloaded, result.StopEventId, WwiseHircNamespace.Event).Item;
        Assert.AreEqual(2, stopEv.ActionIds.Count);
        var targets = stopEv.ActionIds
            .Select(aid => (Action)WwiseBankOperations.FindItem(reloaded, aid, WwiseHircNamespace.Action).Item)
            .ToList();
        Assert.IsTrue(targets.All(a => a.Type.Value == ActionTypeValue.Stop));
        CollectionAssert.AreEqual(new uint[] { 501, 502 }, targets.Select(a => a.TargetId).ToList());
    }

    [TestMethod]
    public void CreateStopEventForWwiseEvent_LocalizedDialogueEvent_PreservesLocalization()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("DialogueStop_LOC_INT.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "ConvStopBank", dialogue: true);
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var line = WwiseBankOperations.AddDialogueLinePair(bank, 222333, 920001u, 920002u);
        bankExport.WriteBinary(coreBank);

        var playEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(
            pkg, bankExport, "VO_222333_m_Play", line.MaleEvent.Item.Id, [], isLocalised: true);

        var result = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);

        Assert.AreEqual("VO_222333_m_Stop", result.StopEvent.ObjectName.Instanced);
        Assert.IsTrue(result.StopEvent.GetProperty<BoolProperty>("IsLocalised")?.Value == true);
        Assert.IsTrue(result.StopEvent.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.LocalizedResource));
    }

    [TestMethod]
    public void CreateStopEventForWwiseEvent_UnrelatedNameCollision_UsesNextAvailableName()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("CollisionStop.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "CollisionBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var (playEvA, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Wind", 930001u, StreamType.StreamTypeInner.Streaming, 0);
        var (_, _, sndB) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Other", 930002u, StreamType.StreamTypeInner.Streaming, 0);
        // Occupy "Stop_Wind" with a stop event targeting sndB (unrelated to Play_Wind)
        var (unrelatedStop, _) = WwiseBankOperations.CreateEventForTarget(bank, sndB.Item.Id, ActionTypeValue.Stop, "Stop_Wind");
        bankExport.WriteBinary(coreBank);

        var playEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Wind", playEvA.Item.Id, []);
        WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Stop_Wind", unrelatedStop.Item.Id, []);

        var result = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);

        Assert.IsFalse(result.AlreadyExisted);
        Assert.AreEqual("Stop_Wind_2", result.StopEvent.ObjectName.Instanced);
        Assert.AreEqual(WwiseHelper.GetId("Stop_Wind_2"), result.StopEventId);
    }

    [TestMethod]
    public void CreateStopEventForWwiseEvent_ExistingGlobalStop_CreatesGameObjectScopedStop()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("GlobalVsGameObjectStop.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "ScopeBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var (playEv, _, sndItem) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Music", 935001u, StreamType.StreamTypeInner.Streaming, 0);
        var (globalStopEv, _) = WwiseBankOperations.CreateEventForTarget(
            bank, sndItem.Item.Id, ActionTypeValue.Stop, "Stop_Music_Global", WwiseActionScope.Global);
        bankExport.WriteBinary(coreBank);

        var playEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Music", playEv.Item.Id, []);
        var globalStopExport = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Stop_Music_Global", globalStopEv.Item.Id, []);

        WwiseStopEventResult result = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);

        Assert.IsFalse(result.AlreadyExisted, "A Global Stop event must not satisfy a GameObject-scoped Stop request.");
        Assert.AreNotSame(globalStopExport, result.StopEvent);
        Assert.AreEqual("Stop_Music", result.StopEvent.ObjectName.Instanced);

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var createdEv = (Event)WwiseBankOperations.FindItem(reloaded, result.StopEventId, WwiseHircNamespace.Event).Item;
        var createdAct = (Action)WwiseBankOperations.FindItem(reloaded, createdEv.ActionIds.Single(), WwiseHircNamespace.Action).Item;
        Assert.AreEqual(WwiseActionScope.GameObject, WwiseBankFactory.FlagsToScope(createdAct.Type.Data));

        // Guard: allowAppendToExisting: false must refuse to append to an existing Event
        Assert.Throws<InvalidOperationException>(() =>
            WwiseBankOperations.CreateEventForTarget(
                reloaded, sndItem.Item.Id, ActionTypeValue.Stop, "Stop_Music", WwiseActionScope.GameObject, allowAppendToExisting: false));
    }

    [TestMethod]
    public void CreateStopEventForWwiseEvent_OnStopEventOrImportedBank_Throws()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("InvalidStop.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "InvalidStopBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var (playEv, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_One", 940001u, StreamType.StreamTypeInner.Streaming, 0);
        bankExport.WriteBinary(coreBank);

        var playEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_One", playEv.Item.Id, []);
        var stopResult = WwisePackageSync.CreateStopEventForWwiseEvent(playEvent);

        // Creating a stop event for an event that only has Stop actions must fail cleanly
        Assert.Throws<InvalidOperationException>(() => WwisePackageSync.CreateStopEventForWwiseEvent(stopResult.StopEvent));

        // Creating a stop event for an event referencing an imported bank must fail cleanly
        var importedBank = new ImportEntry(pkg, null, "RemoteBank")
        {
            ClassName = "WwiseBank",
            PackageFile = "WwiseAudio"
        };
        pkg.AddImport(importedBank);
        var remoteEvent = ExportCreator.CreateExport(pkg, "Play_RemoteOnly", "WwiseEvent");
        remoteEvent.WritePropertiesAndBinary(new PropertyCollection
        {
            new IntProperty(unchecked((int)WwiseHelper.GetId("Play_RemoteOnly")), "Id"),
            new StructProperty("WwiseRelationships", false, new ObjectProperty(importedBank.UIndex, "Bank")) { Name = "Relationships" }
        }, WwiseEvent.Create());

        Assert.Throws<InvalidOperationException>(() => WwisePackageSync.CreateStopEventForWwiseEvent(remoteEvent));
    }

    private static byte[] EncodeTestWem(double freqHz = 440)
    {
        const int rate = 24000;
        const int frames = rate / 4;
        string wav = Path.Combine(Path.GetTempPath(), "LEXWwiseStopTest_" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var w = new BinaryWriter(File.Create(wav)))
            {
                w.Write("RIFF"u8);
                w.Write(36 + frames * 2);
                w.Write("WAVEfmt "u8);
                w.Write(16);
                w.Write((short)1);
                w.Write((short)1);
                w.Write(rate);
                w.Write(rate * 2);
                w.Write((short)2);
                w.Write((short)16);
                w.Write("data"u8);
                w.Write(frames * 2);
                for (int i = 0; i < frames; i++)
                    w.Write((short)(Math.Sin(i * 2 * Math.PI * freqHz / rate) * 8000));
            }
            return WwiseConversion.EncodeAsync(MEGame.LE3, wav, rate).GetAwaiter().GetResult();
        }
        finally
        {
            File.Delete(wav);
        }
    }
}
