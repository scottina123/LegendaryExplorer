using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser;
using ME3Tweaks.Wwiser.Model;
using ME3Tweaks.Wwiser.Model.Action;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Action = ME3Tweaks.Wwiser.Model.Hierarchy.Action;
using UnrealWwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;
using WwiserSound = ME3Tweaks.Wwiser.Model.Hierarchy.Sound;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class WwiseEventCloneTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => GlobalTest.Init();

    [TestMethod]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CloneWwiseEvent_RegistersUniqueEventAndClonesStream_LE2AndLE3(MEGame game)
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("CloneEventTest.pcc", game);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "TestSfxBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var mixer = WwiseBankFactory.CreateActorMixer(100, overrideBusId: WwiseBankFactory.MasterAudioBusId);
        bank.HIRC.Items.Add(mixer);

        const uint origStreamId = 500001u;
        var (evItem, actItem, sndItem) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Laser", origStreamId, StreamType.StreamTypeInner.Streaming, 0, parentId: 100);
        bankExport.WriteBinary(coreBank);

        byte[] origWem = EncodeTestWem(440);
        var origStream = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Laser_Stream", origStreamId, origWem);
        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Laser", evItem.Item.Id, [origStream]);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank, result.FallbackReason);
        Assert.IsNull(result.FallbackReason);
        Assert.AreSame(bankExport, result.BankExport);
        Assert.AreNotSame(origEvent, result.ClonedEvent);
        Assert.AreEqual(1, result.ClonedStreams.Count);

        ExportEntry clonedEvent = result.ClonedEvent;
        ExportEntry clonedStream = result.ClonedStreams[0];
        uint expectedEventId = WwiseHelper.GetId(clonedEvent.ObjectName.Instanced);
        Assert.AreEqual(expectedEventId, result.NewEventId);
        Assert.AreEqual(expectedEventId, WwisePackageSync.GetEventId(clonedEvent));
        Assert.AreNotEqual(evItem.Item.Id, result.NewEventId);

        uint clonedStreamId = ReadStreamId(clonedStream);
        Assert.AreNotEqual(0u, clonedStreamId);
        Assert.AreNotEqual(origStreamId, clonedStreamId);
        Assert.AreEqual(clonedStreamId, result.StreamSourceIdMap[origStreamId]);
        Assert.AreEqual(origStreamId, ReadStreamId(origStream));

        // Cloned event points to the cloned stream (and bank), while original still points to original stream
        var origLinkedStreams = WwiseHelper.GetReferencedWwiseStreams(origEvent);
        var clonedLinkedStreams = WwiseHelper.GetReferencedWwiseStreams(clonedEvent);
        CollectionAssert.AreEqual(new[] { origStream }, origLinkedStreams.ToList());
        CollectionAssert.AreEqual(new[] { clonedStream }, clonedLinkedStreams.ToList());
        Assert.AreEqual(bankExport.UIndex, WwisePackageSync.GetEventBankIndex(clonedEvent));

        // Reload the bank and verify both HIRC Event chains are distinct, valid, and share the ActorMixer parent
        var reloadedBank = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var origHircEv = WwiseBankOperations.FindItem(reloadedBank, evItem.Item.Id, WwiseHircNamespace.Event)?.Item as Event;
        var clonedHircEv = WwiseBankOperations.FindItem(reloadedBank, result.NewEventId, WwiseHircNamespace.Event)?.Item as Event;
        Assert.IsNotNull(origHircEv);
        Assert.IsNotNull(clonedHircEv);
        Assert.AreEqual(1, clonedHircEv.ActionIds.Count);
        Assert.AreNotEqual(actItem.Item.Id, clonedHircEv.ActionIds[0]);

        var clonedHircAct = WwiseBankOperations.FindItem(reloadedBank, clonedHircEv.ActionIds[0], WwiseHircNamespace.Action)?.Item as Action;
        Assert.IsNotNull(clonedHircAct);
        Assert.AreNotEqual(sndItem.Item.Id, clonedHircAct.TargetId);

        var clonedHircSnd = WwiseBankOperations.FindItem(reloadedBank, clonedHircAct.TargetId, WwiseHircNamespace.AudioNode)?.Item as WwiserSound;
        Assert.IsNotNull(clonedHircSnd);
        Assert.AreEqual(clonedStreamId, clonedHircSnd.BankSourceData.MediaInformation.SourceId);
        Assert.AreEqual(100u, clonedHircSnd.NodeBaseParameters.DirectParentId);

        var reloadedMixer = WwiseBankOperations.FindItem(reloadedBank, 100u, WwiseHircNamespace.AudioNode)?.Item as ActorMixer;
        Assert.IsNotNull(reloadedMixer);
        CollectionAssert.Contains(reloadedMixer.Children.ChildrenValues, sndItem.Item.Id);
        CollectionAssert.Contains(reloadedMixer.Children.ChildrenValues, clonedHircSnd.Id);

        // Validate bank integrity against all package events and streams
        var allStreamIds = pkg.Exports.Where(e => e.ClassName == "WwiseStream").Select(ReadStreamId).ToHashSet();
        var allEventIds = pkg.Exports.Where(e => e.ClassName == "WwiseEvent").Select(WwisePackageSync.GetEventId).ToHashSet();
        var issues = WwiseBankOperations.Validate(reloadedBank, allStreamIds, allEventIds);
        Assert.IsFalse(issues.Any(i => i.Severity >= WwiseValidationSeverity.Warning),
            string.Join(Environment.NewLine, issues.Select(i => $"{i.Severity}: {i.Message}")));

        // Verify replacing audio on the cloned stream does not touch the original stream
        byte[] replacementWem = EncodeTestWem(880);
        WwisePackageSync.ReplaceWwiseStreamAudio(clonedStream, replacementWem);
        CollectionAssert.AreEqual(origWem, origStream.GetBinaryData<WwiseStream>().EmbeddedData);
        CollectionAssert.AreEqual(replacementWem, clonedStream.GetBinaryData<WwiseStream>().EmbeddedData);

        // Package round-trips cleanly through save and reopen
        using var saved = pkg.SaveToStream(false);
        saved.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(saved, "CloneEventTest.pcc");
        var reopenedClonedEvent = reopened.GetUExport(clonedEvent.UIndex);
        var reopenedClonedStream = reopened.GetUExport(clonedStream.UIndex);
        Assert.AreEqual(result.NewEventId, WwisePackageSync.GetEventId(reopenedClonedEvent));
        Assert.AreEqual(clonedStreamId, ReadStreamId(reopenedClonedStream));
        CollectionAssert.AreEqual(new[] { reopenedClonedStream }, WwiseHelper.GetReferencedWwiseStreams(reopenedClonedEvent).ToList());
    }

    [TestMethod]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CloneWwiseEvent_DialogueBank_ClonesOnlyAccessedStreamNotAllBankStreams(MEGame game)
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("Conv_LOC_INT.pcc", game);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "ConvBank", dialogue: true);
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var mixer = WwiseBankFactory.CreateActorMixer(200);
        bank.HIRC.Items.Add(mixer);

        var line1 = WwiseBankOperations.AddDialogueLinePair(bank, 100001, 600001u, 600002u, parentId: 200);
        var line2 = WwiseBankOperations.AddDialogueLinePair(bank, 100002, 600003u, 600004u, parentId: 200);
        bankExport.WriteBinary(coreBank);

        byte[] wem = EncodeTestWem(440);
        IEntry streamParent = WwisePackageSync.GetOrCreateDialogueStreamParent(bankExport);
        var s1m = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "conv_00100001_m_wav", 600001u, wem, isLocalised: true, parentOverride: streamParent);
        var s1f = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "conv_00100001_f_wav", 600002u, wem, isLocalised: true, parentOverride: streamParent);
        var s2m = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "conv_00100002_m_wav", 600003u, wem, isLocalised: true, parentOverride: streamParent);
        var s2f = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "conv_00100002_f_wav", 600004u, wem, isLocalised: true, parentOverride: streamParent);

        // Simulate shipping BioWare dialogue events that reference ALL streams in the bank
        ExportEntry[] allOriginalStreams = [s1m, s1f, s2m, s2f];
        var ev1m = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "VO_100001_m_Play", line1.MaleEvent.Item.Id, allOriginalStreams, isLocalised: true);
        var ev1f = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "VO_100001_f_Play", line1.FemaleEvent.Item.Id, allOriginalStreams, isLocalised: true);
        var ev2m = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "VO_100002_m_Play", line2.MaleEvent.Item.Id, allOriginalStreams, isLocalised: true);
        var ev2f = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "VO_100002_f_Play", line2.FemaleEvent.Item.Id, allOriginalStreams, isLocalised: true);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(ev1m);

        Assert.IsTrue(result.RegisteredInBank);
        // Must clone ONLY the 1 stream accessed by VO_100001_m_Play (s1m), NOT all 4 bank streams!
        Assert.AreEqual(1, result.ClonedStreams.Count);
        ExportEntry clonedStream = result.ClonedStreams[0];
        Assert.AreEqual(streamParent.UIndex, clonedStream.Parent.UIndex);
        Assert.IsTrue(clonedStream.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.LocalizedResource));
        Assert.IsTrue(result.ClonedEvent.ObjectFlags.HasFlag(UnrealFlags.EObjectFlags.LocalizedResource));

        // Cloned event hooks up directly to the single cloned stream
        CollectionAssert.AreEqual(new[] { clonedStream }, WwiseHelper.GetReferencedWwiseStreams(result.ClonedEvent).ToList());
        Assert.AreSame(clonedStream, WwiseHelper.GetMatchingReferencedWwiseStream(result.ClonedEvent));
        CollectionAssert.AreEqual(new[] { result.ClonedEvent }, WwiseHelper.GetMatchingWwiseEvents(clonedStream).ToList());

        // Original events keep their original links untouched
        Assert.AreEqual(4, WwiseHelper.GetReferencedWwiseStreams(ev1m).Count);
        Assert.AreEqual(4, WwiseHelper.GetReferencedWwiseStreams(ev1f).Count);
        Assert.AreEqual(4, WwiseHelper.GetReferencedWwiseStreams(ev2m).Count);
        Assert.AreEqual(4, WwiseHelper.GetReferencedWwiseStreams(ev2f).Count);
    }

    [TestMethod]
    public void CloneWwiseEvent_MultiStreamContainer_ClonesDistinctStreamsOnceAndRemapsAll()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("ContainerClone.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "RandBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        var container = WwiseBankFactory.CreateRandSeqContainer(300);
        var snd1 = WwiseBankFactory.CreateSound(301, 700001u, StreamType.StreamTypeInner.Streaming, 0, parentId: 300);
        var snd2 = WwiseBankFactory.CreateSound(302, 700001u, StreamType.StreamTypeInner.Streaming, 0, parentId: 300); // shares stream 1
        var snd3 = WwiseBankFactory.CreateSound(303, 700002u, StreamType.StreamTypeInner.Streaming, 0, parentId: 300);
        WwiseBankOperations.AddChildToContainer(container.Item, 301);
        WwiseBankOperations.AddChildToContainer(container.Item, 302);
        WwiseBankOperations.AddChildToContainer(container.Item, 303);
        var act = WwiseBankFactory.CreateAction(310, ActionTypeValue.Play, 300, bankId: bank.BKHD.SoundBankId);
        uint origEventId = WwiseHelper.GetId("Play_Footsteps");
        var ev = WwiseBankFactory.CreateEvent(origEventId, 310);
        bank.HIRC.Items.AddRange([container, snd1, snd2, snd3, act, ev]);
        bankExport.WriteBinary(coreBank);

        byte[] wem = EncodeTestWem();
        var stream1 = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Step_01", 700001u, wem);
        var stream2 = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Step_02", 700002u, wem);
        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Footsteps", origEventId, [stream1, stream2]);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank);
        Assert.AreEqual(2, result.ClonedStreams.Count);
        Assert.AreEqual(2, result.StreamSourceIdMap.Count);

        var clonedLinked = WwiseHelper.GetReferencedWwiseStreams(result.ClonedEvent);
        CollectionAssert.AreEquivalent(result.ClonedStreams.ToList(), clonedLinked.ToList());

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var clonedEv = (Event)WwiseBankOperations.FindItem(reloaded, result.NewEventId, WwiseHircNamespace.Event).Item;
        var clonedAct = (Action)WwiseBankOperations.FindItem(reloaded, clonedEv.ActionIds[0], WwiseHircNamespace.Action).Item;
        var clonedContainer = (RandSeqContainer)WwiseBankOperations.FindItem(reloaded, clonedAct.TargetId, WwiseHircNamespace.AudioNode).Item;
        Assert.AreEqual(3, clonedContainer.Children.ChildrenValues.Count);
        Assert.AreEqual(3, clonedContainer.Playlist.Items.Count);
        CollectionAssert.AreEquivalent(clonedContainer.Children.ChildrenValues, clonedContainer.Playlist.Items.Select(p => p.Id).ToList());

        var clonedSourceIds = clonedContainer.Children.ChildrenValues
            .Select(cid => ((WwiserSound)WwiseBankOperations.FindItem(reloaded, cid, WwiseHircNamespace.AudioNode).Item).BankSourceData.MediaInformation.SourceId)
            .ToList();
        Assert.AreEqual(2, clonedSourceIds.Count(id => id == result.StreamSourceIdMap[700001u]));
        Assert.AreEqual(1, clonedSourceIds.Count(id => id == result.StreamSourceIdMap[700002u]));

        var issues = WwiseBankOperations.Validate(reloaded,
            pkg.Exports.Where(e => e.ClassName == "WwiseStream").Select(ReadStreamId).ToHashSet());
        Assert.IsFalse(issues.Any(i => i.Severity >= WwiseValidationSeverity.Warning),
            string.Join(Environment.NewLine, issues.Select(i => $"{i.Severity}: {i.Message}")));
    }

    [TestMethod]
    public void CloneWwiseEvent_PrefetchStreaming_DuplicatesPrefetchAndClonesStream()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("PrefetchClone.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "PrefetchBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        byte[] fullWem = EncodeTestWem(520);
        byte[] prefetchPrefix = WwiseMedia.CreatePrefetch(fullWem, 2048);
        const uint origStreamId = 800001u;

        bank.EmbeddedFiles.Add(new EmbeddedFile { Id = origStreamId, Data = prefetchPrefix });
        var (evItem, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Prefetch", origStreamId, StreamType.StreamTypeInner.PrefetchStreaming, (uint)prefetchPrefix.Length);
        bankExport.WriteBinary(coreBank);

        var origStream = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Prefetch_Stream", origStreamId, fullWem);
        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Prefetch", evItem.Item.Id, [origStream]);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank);
        Assert.AreEqual(1, result.ClonedStreams.Count);
        uint newStreamId = result.StreamSourceIdMap[origStreamId];
        Assert.AreEqual(newStreamId, ReadStreamId(result.ClonedStreams[0]));

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        Assert.AreEqual(2, reloaded.EmbeddedFiles.Count);
        var clonedPrefetch = reloaded.EmbeddedFiles.SingleOrDefault(f => f.Id == newStreamId);
        Assert.IsNotNull(clonedPrefetch);
        CollectionAssert.AreEqual(prefetchPrefix, clonedPrefetch.Data);

        var streamsById = pkg.Exports.Where(e => e.ClassName == "WwiseStream").ToDictionary(ReadStreamId);
        var issues = WwiseBankOperations.Validate(
            reloaded,
            streamsById.Keys.ToHashSet(),
            checkPrefetchStream: (id, prefix, size) => WwisePackageSync.CheckPrefetchStream(id, prefix, size, streamsById.GetValueOrDefault(id)));
        Assert.IsFalse(issues.Any(i => i.Severity >= WwiseValidationSeverity.Warning),
            string.Join(Environment.NewLine, issues.Select(i => $"{i.Severity}: {i.Message}")));
    }

    [TestMethod]
    public void CloneWwiseEvent_EmbeddedOnlyMedia_DuplicatesEmbeddedWemWithUniqueId()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("EmbeddedClone.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "EmbBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        byte[] wem = EncodeTestWem(330);
        const uint origMediaId = 810001u;
        bank.EmbeddedFiles.Add(new EmbeddedFile { Id = origMediaId, Data = wem });
        var (evItem, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Click", origMediaId, StreamType.StreamTypeInner.DataBnk, (uint)wem.Length);
        bankExport.WriteBinary(coreBank);

        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Click", evItem.Item.Id, []);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank);
        Assert.AreEqual(0, result.ClonedStreams.Count);
        Assert.AreEqual(0, WwiseHelper.GetReferencedWwiseStreams(result.ClonedEvent).Count);

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        Assert.AreEqual(2, reloaded.EmbeddedFiles.Count);
        var clonedEv = (Event)WwiseBankOperations.FindItem(reloaded, result.NewEventId, WwiseHircNamespace.Event).Item;
        var clonedAct = (Action)WwiseBankOperations.FindItem(reloaded, clonedEv.ActionIds[0], WwiseHircNamespace.Action).Item;
        var clonedSnd = (WwiserSound)WwiseBankOperations.FindItem(reloaded, clonedAct.TargetId, WwiseHircNamespace.AudioNode).Item;
        uint clonedMediaId = clonedSnd.BankSourceData.MediaInformation.SourceId;
        Assert.AreNotEqual(origMediaId, clonedMediaId);
        Assert.IsTrue(reloaded.EmbeddedFiles.Any(f => f.Id == clonedMediaId && f.Data.SequenceEqual(wem)));

        var issues = WwiseBankOperations.Validate(reloaded);
        Assert.IsFalse(issues.Any(i => i.Severity >= WwiseValidationSeverity.Warning),
            string.Join(Environment.NewLine, issues.Select(i => $"{i.Severity}: {i.Message}")));
    }

    [TestMethod]
    public void CloneWwiseEvent_MusicTrack_RemapsSourcesAndPlaylistClips()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("MusicClone.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "MusicBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        const uint origStreamId = 820001u;
        var seg = WwiseBankFactory.CreateMusicSegment(400, 5000.0);
        var track = WwiseBankFactory.CreateMusicTrack(401, origStreamId, StreamType.StreamTypeInner.Streaming, 0, 5000.0, parentId: 400);
        WwiseBankOperations.AddChildToContainer(seg.Item, 401);
        var act = WwiseBankFactory.CreateAction(410, ActionTypeValue.Play, 400, bankId: bank.BKHD.SoundBankId);
        uint origEventId = WwiseHelper.GetId("Play_Theme");
        var ev = WwiseBankFactory.CreateEvent(origEventId, 410);
        bank.HIRC.Items.AddRange([seg, track, act, ev]);
        bankExport.WriteBinary(coreBank);

        var origStream = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Theme_Track", origStreamId, EncodeTestWem());
        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Theme", origEventId, [origStream]);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank);
        Assert.AreEqual(1, result.ClonedStreams.Count);
        uint newStreamId = result.StreamSourceIdMap[origStreamId];

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var clonedEv = (Event)WwiseBankOperations.FindItem(reloaded, result.NewEventId, WwiseHircNamespace.Event).Item;
        var clonedAct = (Action)WwiseBankOperations.FindItem(reloaded, clonedEv.ActionIds[0], WwiseHircNamespace.Action).Item;
        var clonedSeg = (MusicSegment)WwiseBankOperations.FindItem(reloaded, clonedAct.TargetId, WwiseHircNamespace.AudioNode).Item;
        var clonedTrack = (MusicTrack)WwiseBankOperations.FindItem(reloaded, clonedSeg.MusicNodeParams.Children.ChildrenValues[0], WwiseHircNamespace.AudioNode).Item;
        Assert.AreEqual(newStreamId, clonedTrack.Sources[0].MediaInformation.SourceId);
        Assert.AreEqual(newStreamId, clonedTrack.Playlist[0].SourceId);
    }

    [TestMethod]
    public void CloneWwiseEvent_MultiCloneAndCloneOfClone_ProducesDistinctEventsAndStreams()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("MultiClone.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "MultiBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        const uint origStreamId = 830001u;
        var (evItem, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Beep", origStreamId, StreamType.StreamTypeInner.Streaming, 0);
        bankExport.WriteBinary(coreBank);

        var origStream = WwisePackageSync.CreateWwiseStreamExport(pkg, bankExport, "Beep_Stream", origStreamId, EncodeTestWem());
        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Beep", evItem.Item.Id, [origStream]);

        var c1 = EntryCloner.CloneWwiseEventWithDetails(origEvent);
        var c2 = EntryCloner.CloneWwiseEventWithDetails(origEvent);
        var c3 = EntryCloner.CloneWwiseEventWithDetails(c1.ClonedEvent);

        var allEventIds = new[] { evItem.Item.Id, c1.NewEventId, c2.NewEventId, c3.NewEventId };
        Assert.AreEqual(4, allEventIds.Distinct().Count());

        var allStreamIds = new[]
        {
            origStreamId,
            ReadStreamId(c1.ClonedStreams[0]),
            ReadStreamId(c2.ClonedStreams[0]),
            ReadStreamId(c3.ClonedStreams[0])
        };
        Assert.AreEqual(4, allStreamIds.Distinct().Count());

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        Assert.AreEqual(4, reloaded.HIRC.Items.Count(i => i.Item is Event));
        var issues = WwiseBankOperations.Validate(reloaded, allStreamIds.ToHashSet(), allEventIds.ToHashSet());
        Assert.IsFalse(issues.Any(i => i.Severity >= WwiseValidationSeverity.Warning),
            string.Join(Environment.NewLine, issues.Select(i => $"{i.Severity}: {i.Message}")));
    }

    [TestMethod]
    public void CloneWwiseEvent_ExternalMissingLocalStream_PreservesOriginalSourceId()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("ExternalStreamClone.pcc", MEGame.LE3);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "ExtStreamBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        const uint externalStreamId = 840001u;
        var (evItem, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_Remote", externalStreamId, StreamType.StreamTypeInner.Streaming, 0);
        bankExport.WriteBinary(coreBank);

        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_Remote", evItem.Item.Id, []);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank);
        Assert.AreEqual(0, result.ClonedStreams.Count);
        Assert.AreEqual(0, result.StreamSourceIdMap.Count);

        var reloaded = bankExport.GetBinaryData<UnrealWwiseBank>().Bank;
        var clonedEv = (Event)WwiseBankOperations.FindItem(reloaded, result.NewEventId, WwiseHircNamespace.Event).Item;
        var clonedAct = (Action)WwiseBankOperations.FindItem(reloaded, clonedEv.ActionIds[0], WwiseHircNamespace.Action).Item;
        var clonedSnd = (WwiserSound)WwiseBankOperations.FindItem(reloaded, clonedAct.TargetId, WwiseHircNamespace.AudioNode).Item;
        Assert.AreEqual(externalStreamId, clonedSnd.BankSourceData.MediaInformation.SourceId);
    }

    [TestMethod]
    public void CloneWwiseEvent_WhenBankIsMissing_FallsBackToUeExportClone()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("NoBankClone.pcc", MEGame.LE3);
        var importedBank = new ImportEntry(pkg, null, "ExternalBank")
        {
            ClassName = "WwiseBank",
            PackageFile = "WwiseAudio"
        };
        pkg.AddImport(importedBank);

        var ev = ExportCreator.CreateExport(pkg, "Play_Imported", "WwiseEvent");
        uint origId = WwiseHelper.GetId("Play_Imported");
        var props = new PropertyCollection
        {
            new IntProperty(unchecked((int)origId), "Id"),
            new StructProperty("WwiseRelationships", false, new ObjectProperty(importedBank.UIndex, "Bank")) { Name = "Relationships" }
        };
        ev.WritePropertiesAndBinary(props, WwiseEvent.Create());

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(ev);

        Assert.IsFalse(result.RegisteredInBank);
        Assert.IsFalse(string.IsNullOrEmpty(result.FallbackReason));
        Assert.AreNotSame(ev, result.ClonedEvent);
        Assert.AreEqual(0, result.ClonedStreams.Count);
    }

    [TestMethod]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void CloneWwiseEvent_ExternalAfcStream_PreservesAfcFilenameOffsetAndSize(MEGame game)
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("AfcCloneTest.pcc", game);
        var bankExport = WwisePackageSync.CreateNewBankExport(pkg, "AfcBank");
        var coreBank = bankExport.GetBinaryData<UnrealWwiseBank>();
        var bank = coreBank.Bank;

        const uint origStreamId = 850001u;
        var (evItem, _, _) = WwiseBankOperations.CreateSoundEventChain(
            bank, "Play_AfcStream", origStreamId, StreamType.StreamTypeInner.Streaming, 0);
        bankExport.WriteBinary(coreBank);

        // Create an external AFC-backed WwiseStream export directly without needing an AFC file on disk
        var streamExport = ExportCreator.CreateExport(pkg, "Afc_Audio_Stream", "WwiseStream", bankExport.Parent);
        var streamProps = new PropertyCollection
        {
            new IntProperty(unchecked((int)origStreamId), "Id"),
            new NameProperty("TestAudioArchive", "Filename")
        };
        if (game == MEGame.LE2)
        {
            streamProps.Add(new NameProperty("AfcBank", "BankName"));
        }
        var streamBin = new WwiseStream
        {
            Id = unchecked((int)origStreamId),
            Filename = "TestAudioArchive",
            Unk1 = game == MEGame.LE2 ? 1u : 0u,
            Unk2 = game == MEGame.LE2 ? 1u : 0u,
            BulkDataFlags = 0x1,
            DataSize = 12345,
            DataOffset = 67890,
            EmbeddedData = null
        };
        streamExport.WritePropertiesAndBinary(streamProps, streamBin);

        var origEvent = WwisePackageSync.CreateOrUpdateWwiseEventExport(pkg, bankExport, "Play_AfcStream", evItem.Item.Id, [streamExport]);

        WwiseEventCloneResult result = EntryCloner.CloneWwiseEventWithDetails(origEvent);

        Assert.IsTrue(result.RegisteredInBank);
        Assert.AreEqual(1, result.ClonedStreams.Count);
        ExportEntry clonedStream = result.ClonedStreams[0];
        uint newStreamId = result.StreamSourceIdMap[origStreamId];

        Assert.AreEqual(newStreamId, ReadStreamId(clonedStream));
        Assert.AreEqual("TestAudioArchive", clonedStream.GetProperty<NameProperty>("Filename")?.Value.Instanced);
        if (game == MEGame.LE2)
        {
            Assert.AreEqual("AfcBank", clonedStream.GetProperty<NameProperty>("BankName")?.Value.Instanced);
        }

        var clonedBin = clonedStream.GetBinaryData<WwiseStream>();
        Assert.IsFalse(clonedBin.IsPCCStored);
        Assert.AreEqual(0x1u, clonedBin.BulkDataFlags);
        Assert.AreEqual(12345, clonedBin.DataSize);
        Assert.AreEqual(67890, clonedBin.DataOffset);
    }

    private static uint ReadStreamId(ExportEntry streamExport) =>
        unchecked((uint)(streamExport.GetProperty<IntProperty>("Id")?.Value ?? 0));

    private static byte[] EncodeTestWem(double freqHz = 440)
    {
        const int rate = 24000;
        const int frames = rate / 4;
        string wav = Path.Combine(Path.GetTempPath(), "LEXWwiseCloneTest_" + Guid.NewGuid().ToString("N") + ".wav");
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
