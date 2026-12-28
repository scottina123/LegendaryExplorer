using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using ME3Tweaks.Wwiser;
using ME3Tweaks.Wwiser.Model.Action;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.ParameterNode.Positioning;
using ME3Tweaks.Wwiser.Model.RTPC;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoreWwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;
using WwiserBank = ME3Tweaks.Wwiser.WwiseBank;
using WwiserSound = ME3Tweaks.Wwiser.Model.Hierarchy.Sound;

namespace LegendaryExplorer.Tests.Dialogs;

[TestClass]
[DoNotParallelize]
public class WwiseAudioSettingsDialogTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    private static (IMEPackage Package, ExportEntry BankExport, ExportEntry PlayEventA, ExportEntry PlayEventB,
        uint MixerId, uint SoundAId, uint SoundBId, uint RandSeqId)
        CreateTestAudioPackage(MEGame game)
    {
        var package = MEPackageHandler.CreateMemoryEmptyPackage($"WwiseSettings_{game}.pcc", game);
        var bank = WwiseBankFactory.CreateEmptyBank("test_audio_bank");

        uint mixerId = 1001;
        uint randSeqId = 1002;
        uint soundAId = 2001;
        uint soundBId = 2002;

        var mixerItem = WwiseBankFactory.CreateActorMixer(mixerId);
        var mixer = (ActorMixer)mixerItem.Item;
        mixer.NodeBaseParameters.OverrideBusId = WwiseOutputBusOptions.GetOutputBusId(WwiseOutputBusOptions.GetDefaultOutputBus(game));

        var randSeqItem = WwiseBankFactory.CreateRandSeqContainer(randSeqId, mixerId);
        var soundAItem = WwiseBankFactory.CreateSound(soundAId, 50001, StreamType.StreamTypeInner.Streaming, 0, mixerId);
        var soundBItem = WwiseBankFactory.CreateSound(soundBId, 50002, StreamType.StreamTypeInner.Streaming, 0, randSeqId);

        mixer.Children.ChildrenValues.Add(soundAId);
        mixer.Children.ChildrenValues.Add(randSeqId);
        ((RandSeqContainer)randSeqItem.Item).Children.ChildrenValues.Add(soundBId);

        bank.HIRC.Items.AddRange([soundAItem, soundBItem, randSeqItem, mixerItem]);
        var (evA, _) = WwiseBankOperations.CreateEventForTarget(bank, soundAId, ActionTypeValue.Play, "Play_RadioLine");
        var (evB, _) = WwiseBankOperations.CreateEventForTarget(bank, soundBId, ActionTypeValue.Play, "Play_MusicTrack");

        var bankExport = WwisePackageSync.CreateNewBankExport(package, "test_audio_bank");
        bankExport.WriteBinary(new CoreWwiseBank
        {
            Unk1 = game == MEGame.LE2 ? 1u : 0u,
            Unk2 = game == MEGame.LE2 ? 1u : 0u,
            Bank = bank
        });
        var playEventA = WwisePackageSync.CreateOrUpdateWwiseEventExport(
            package, bankExport, "Play_RadioLine", evA.Item.Id, linkedStreams: [], durationSeconds: 3.5f);
        var playEventB = WwisePackageSync.CreateOrUpdateWwiseEventExport(
            package, bankExport, "Play_MusicTrack", evB.Item.Id, linkedStreams: [], durationSeconds: 12.0f);

        return (package, bankExport, playEventA, playEventB, mixerId, soundAId, soundBId, randSeqId);
    }

    private static WwiserBank ReadBank(ExportEntry bankExport)
    {
        var core = bankExport.GetBinaryData<CoreWwiseBank>();
        using var ms = new MemoryStream(core.BnkFile, writable: false);
        return WwiseBankParser.Deserialize(ms);
    }

    [TestMethod]
    public async Task Le3EventAndBankEdits_BusQecHelmetDuckingAttenuationLoopingAndWwiseProps_RoundTripCleanly()
    {
        var (package, bankExport, playEventA, _, _, soundAId, soundBId, randSeqId) = CreateTestAudioPackage(MEGame.LE3);
        using (package)
        {
            // 1. Open from a right-clicked WwiseEvent: starts scoped to that event's target Sound
            var eventSession = WwiseAudioSettingsSession.Create(package, [playEventA]);
            Assert.IsTrue(eventSession.StartedFromEvents);
            Assert.AreEqual(1, eventSession.TargetBanks.Count);

            var visibleDefault = eventSession.AllItems
                .Where(i => eventSession.MatchesNodeFilter(i, "", WwiseNodeCategoryFilter.All, showAllBankNodes: false))
                .ToList();
            Assert.AreEqual(1, visibleDefault.Count);
            Assert.AreEqual(soundAId, visibleDefault[0].NodeId);
            Assert.IsTrue(visibleDefault[0].TriggeringEventNames.Contains("Play_RadioLine"));

            // 2. Edit Sound A with Bus, QEC + Toggleable Helmet Filter, Ducking, BioWare Attenuation (150%),
            //    Looping, Stop Event, and WwiseEditor parameters
            var itemA = visibleDefault[0];
            uint radioBusId = WwiseOutputBusOptions.GetOutputBusId("NonEnv-VO-Radio-Convo");
            itemA.OverrideBusId = radioBusId;
            itemA.EffectChoiceKey = WwiseAudioSettingsSession.Le3QecKey;
            itemA.HelmetFilterMode = WwiseHelmetFilterMode.ToggleableRtpc;
            itemA.DuckAudio = true;
            itemA.ApplyBioWareAttenuation = true;
            itemA.AttenuationScalePercent = 150d;
            itemA.LoopInfinitely = true;
            itemA.CreateStopEvent = true;
            itemA.VolumeDbText = "-6.5";
            itemA.PitchCentsText = "120";
            itemA.LpfText = "25";
            itemA.HpfText = "15";
            itemA.BusVolumeDbText = "-2";
            itemA.MakeUpGainDbText = "3";
            itemA.InitialDelayMsText = "250";
            itemA.PriorityText = "85";
            itemA.MaxInstances = 4;
            itemA.OverrideParentMaxInstances = true;
            itemA.KillNewest = true;
            itemA.UseVirtualVoice = true;
            itemA.VirtualQueueBehavior = AdvSettingsParams.VirtualQueueBehavior.Resume;
            itemA.BelowThresholdBehavior = AdvSettingsParams.BelowThresholdBehavior.SetAsVirtualVoice;
            itemA.UserLabel = "Radio QEC Line";

            // Also edit RandSeqContainer
            var randSeqItem = eventSession.AllItems.Single(i => i.NodeId == randSeqId);
            randSeqItem.RandSeqMode = ContainerMode.Sequence;
            randSeqItem.RandSeqLoopCount = 3;
            randSeqItem.RandSeqAvoidRepeat = 2;
            randSeqItem.RandSeqIsContinuous = true;

            var result = await eventSession.ApplyToPackageAsync();
            Assert.AreEqual(1, result.ModifiedBankCount);
            Assert.AreEqual(2, result.ModifiedNodeCount);
            Assert.AreEqual(1, result.CreatedStopEvents);

            // 3. Verify serialized bank state
            var reloaded = ReadBank(bankExport);
            var sndA = (WwiserSound)WwiseBankOperations.FindItem(reloaded, soundAId, WwiseHircNamespace.AudioNode).Item;
            var nbp = sndA.NodeBaseParameters;

            Assert.AreEqual(radioBusId, nbp.OverrideBusId);
            Assert.IsTrue(nbp.FxParams.IsOverrideParentFx);
            Assert.AreEqual(3, nbp.FxParams.FxChunks.Count, "QEC (2 slots) + Toggleable Helmet (1 slot) = 3 slots");
            Assert.AreEqual(WwiseBankEffectPresets.QecFutzBoxEffectId, nbp.FxParams.FxChunks[0].Id);
            Assert.AreEqual(WwiseBankEffectPresets.QecFlangerEffectId, nbp.FxParams.FxChunks[1].Id);
            Assert.AreEqual(WwiseBankEffectPresets.HelmetFilterEffectId, nbp.FxParams.FxChunks[2].Id);

            var helmetRtpc = nbp.Rtpc.Rtpcs.Single(r => r.RtpcId == WwiseBankEffectPresets.HelmetRtpcId);
            Assert.AreEqual(ParameterId.RtpcParameterId.BypassFX2, helmetRtpc.ParamId.ParamId,
                "Helmet RTPC must target slot 2 when appended after 2-slot QEC effect.");

            Assert.IsTrue(WwiseBankEffectPresets.HasMusicDuckingOnAllScopes([sndA]));
            Assert.IsTrue(WwiseBankOperations.IsLoopingIndefinitely(sndA));
            Assert.IsTrue(nbp.PositioningChunk.Has3DPositioning);
            Assert.IsTrue(nbp.PositioningChunk.Mode.HasFlag(SpatializationMode.EnableAttenuation));

            // Verify LE3 DurationSeconds was removed from the looping WwiseEvent export
            Assert.IsNull(playEventA.GetProperty<FloatProperty>("DurationSeconds"),
                "Looping LE3 WwiseEvent should have DurationSeconds cleared.");

            // Verify Stop WwiseEvent export was created
            Assert.IsTrue(package.Exports.Any(e => e.ClassName == "WwiseEvent" &&
                                                   e.ObjectName.Name.Equals("Stop_RadioLine", StringComparison.OrdinalIgnoreCase)));

            // Verify RandSeq edits
            var rs = (RandSeqContainer)WwiseBankOperations.FindItem(reloaded, randSeqId, WwiseHircNamespace.AudioNode).Item;
            Assert.AreEqual(ContainerMode.Sequence, rs.Mode);
            Assert.AreEqual((ushort)3, rs.LoopCount);
            Assert.AreEqual((ushort)2, rs.AvoidRepeatCount);
            Assert.IsTrue(rs.RanSeqFlags.IsContinuous);

            // 4. Re-open session from WwiseBank and verify all settings are read back accurately
            var reopened = WwiseAudioSettingsSession.Create(package, [bankExport]);
            Assert.IsFalse(reopened.StartedFromEvents);
            var reloadedItemA = reopened.AllItems.Single(i => i.NodeId == soundAId);
            Assert.AreEqual(radioBusId, reloadedItemA.OverrideBusId);
            Assert.AreEqual(WwiseAudioSettingsSession.Le3QecKey, reloadedItemA.EffectChoiceKey);
            Assert.AreEqual(WwiseHelmetFilterMode.ToggleableRtpc, reloadedItemA.HelmetFilterMode);
            Assert.IsTrue(reloadedItemA.DuckAudio);
            Assert.IsTrue(reloadedItemA.ApplyBioWareAttenuation);
            Assert.AreEqual(150d, reloadedItemA.AttenuationScalePercent, 1d);
            Assert.IsTrue(reloadedItemA.LoopInfinitely);
            Assert.IsTrue(reloadedItemA.HasExistingStopEvent);
            Assert.AreEqual("-6.5", reloadedItemA.VolumeDbText);
            Assert.AreEqual("120", reloadedItemA.PitchCentsText);
            Assert.AreEqual("25", reloadedItemA.LpfText);
            Assert.AreEqual("15", reloadedItemA.HpfText);
            Assert.AreEqual("Radio QEC Line", reloadedItemA.UserLabel);
            Assert.IsFalse(reloadedItemA.IsModified);

            // 5. Disable Ducking & Helmet & Attenuation and verify clean removal
            reloadedItemA.DuckAudio = false;
            reloadedItemA.HelmetFilterMode = WwiseHelmetFilterMode.Off;
            reloadedItemA.ApplyBioWareAttenuation = false;
            reloadedItemA.LoopInfinitely = false;
            await reopened.ApplyToPackageAsync();

            var afterDisable = ReadBank(bankExport);
            var sndAAfter = (WwiserSound)WwiseBankOperations.FindItem(afterDisable, soundAId, WwiseHircNamespace.AudioNode).Item;
            Assert.IsFalse(WwiseBankEffectPresets.HasMusicDuckingOnAllScopes([sndAAfter]));
            Assert.IsFalse(sndAAfter.NodeBaseParameters.Rtpc.Rtpcs.Any(r => r.RtpcId == WwiseBankEffectPresets.HelmetRtpcId));
            Assert.AreEqual(2, sndAAfter.NodeBaseParameters.FxParams.FxChunks.Count, "QEC slots remain after removing Helmet.");
            Assert.IsFalse(WwiseBankOperations.IsLoopingIndefinitely(sndAAfter));
            Assert.IsFalse(sndAAfter.NodeBaseParameters.PositioningChunk.Mode.HasFlag(SpatializationMode.EnableAttenuation));
        }
    }

    [TestMethod]
    public async Task Le2BankEdits_RadioHelmetHologramOmegaDuckingAndAttenuation_RoundTripCleanly()
    {
        var (package, bankExport, _, _, _, soundAId, soundBId, _) = CreateTestAudioPackage(MEGame.LE2);
        using (package)
        {
            var session = WwiseAudioSettingsSession.Create(package, [bankExport]);
            var itemA = session.AllItems.Single(i => i.NodeId == soundAId);
            var itemB = session.AllItems.Single(i => i.NodeId == soundBId);

            // LE2 Radio (2 slots) + LE2 Toggleable Helmet (2 slots) = 4 slots max!
            itemA.EffectChoiceKey = WwiseAudioSettingsSession.Le2RadioKey;
            itemA.HelmetFilterMode = WwiseHelmetFilterMode.ToggleableRtpc;
            itemA.DuckAudio = true;
            itemA.ApplyBioWareAttenuation = true;
            itemA.AttenuationScalePercent = 200d;

            // LE2 Illusive Man Hologram + Omega Ducking
            itemB.EffectChoiceKey = WwiseAudioSettingsSession.Le2HologramKey;
            itemB.DuckAudio = true;
            itemB.LoopInfinitely = true;

            await session.ApplyToPackageAsync();

            var bank = ReadBank(bankExport);
            var sndA = (WwiserSound)WwiseBankOperations.FindItem(bank, soundAId, WwiseHircNamespace.AudioNode).Item;
            var sndB = (WwiserSound)WwiseBankOperations.FindItem(bank, soundBId, WwiseHircNamespace.AudioNode).Item;

            Assert.AreEqual(4, sndA.NodeBaseParameters.FxParams.FxChunks.Count);
            Assert.AreEqual(WwiseBankEffectPresets.Le2RadioEqEffectId, sndA.NodeBaseParameters.FxParams.FxChunks[0].Id);
            Assert.AreEqual(WwiseBankEffectPresets.Le2RadioFilterEffectId, sndA.NodeBaseParameters.FxParams.FxChunks[1].Id);
            Assert.AreEqual(WwiseBankEffectPresets.Le2HelmetEqEffectId, sndA.NodeBaseParameters.FxParams.FxChunks[2].Id);
            Assert.AreEqual(WwiseBankEffectPresets.Le2HelmetFilterEffectId, sndA.NodeBaseParameters.FxParams.FxChunks[3].Id);

            var le2HelmetRtpcs = sndA.NodeBaseParameters.Rtpc.Rtpcs
                .Where(r => r.RtpcId == WwiseBankEffectPresets.Le2HelmetRtpcId)
                .Select(r => r.ParamId.ParamId)
                .ToHashSet();
            CollectionAssert.AreEquivalent(
                new[] { ParameterId.RtpcParameterId.BypassFX2, ParameterId.RtpcParameterId.BypassFX3 },
                le2HelmetRtpcs.ToArray());

            Assert.IsTrue(WwiseBankEffectPresets.HasLe2MusicDuckingOnAllTargets(bank, [soundAId, soundBId]));
            Assert.AreEqual(2, sndB.NodeBaseParameters.FxParams.FxChunks.Count);
            Assert.AreEqual(WwiseBankEffectPresets.Le2HologramEqEffectId, sndB.NodeBaseParameters.FxParams.FxChunks[0].Id);
            Assert.IsTrue(WwiseBankOperations.IsLoopingIndefinitely(sndB));

            // Now turn OFF ducking on Sound A only, keeping Sound B ducked
            var session2 = WwiseAudioSettingsSession.Create(package, [bankExport]);
            var itemA2 = session2.AllItems.Single(i => i.NodeId == soundAId);
            var itemB2 = session2.AllItems.Single(i => i.NodeId == soundBId);
            Assert.IsTrue(itemA2.DuckAudio);
            Assert.IsTrue(itemB2.DuckAudio);
            Assert.AreEqual(200d, itemA2.AttenuationScalePercent, 1d);

            itemA2.DuckAudio = false;
            await session2.ApplyToPackageAsync();

            var bank2 = ReadBank(bankExport);
            Assert.IsFalse(WwiseBankEffectPresets.HasLe2MusicDuckingOnAllTargets(bank2, [soundAId]));
            Assert.IsTrue(WwiseBankEffectPresets.HasLe2MusicDuckingOnAllTargets(bank2, [soundBId]));
        }
    }

    [TestMethod]
    public async Task CustomFxArePreservedWhenEditingOtherProperties()
    {
        var (package, bankExport, _, _, _, soundAId, _, _) = CreateTestAudioPackage(MEGame.LE3);
        using (package)
        {
            // Inject a custom non-preset FX slot on Sound A
            var bank = ReadBank(bankExport);
            var sndA = (WwiserSound)WwiseBankOperations.FindItem(bank, soundAId, WwiseHircNamespace.AudioNode).Item;
            sndA.NodeBaseParameters.FxParams = new InitialFxParams
            {
                IsOverrideParentFx = true,
                NumFx = 1,
                FxChunks = [new FxChunk { FxIndex = 0, Id = 999888777u, IsShareSet = true }]
            };
            bankExport.WriteBinary(new CoreWwiseBank { Bank = bank });

            var session = WwiseAudioSettingsSession.Create(package, [bankExport]);
            var itemA = session.AllItems.Single(i => i.NodeId == soundAId);
            Assert.AreEqual(WwiseAudioEffectChoice.KeepCustomKey, itemA.EffectChoiceKey);

            // Change only volume and looping; custom FX must stay untouched
            itemA.VolumeDbText = "-3";
            itemA.LoopInfinitely = true;
            await session.ApplyToPackageAsync();

            var updated = ReadBank(bankExport);
            var sndAAfter = (WwiserSound)WwiseBankOperations.FindItem(updated, soundAId, WwiseHircNamespace.AudioNode).Item;
            Assert.AreEqual(1, sndAAfter.NodeBaseParameters.FxParams.FxChunks.Count);
            Assert.AreEqual(999888777u, sndAAfter.NodeBaseParameters.FxParams.FxChunks[0].Id);
            Assert.IsTrue(WwiseBankOperations.IsLoopingIndefinitely(sndAAfter));
        }
    }

    [TestMethod]
    public void FiltersAndBatchSpec_SearchBusesEffectsAndNodesCleanly()
    {
        var (package, bankExport, _, _, _, soundAId, soundBId, _) = CreateTestAudioPackage(MEGame.LE3);
        using (package)
        {
            var session = WwiseAudioSettingsSession.Create(package, [bankExport]);

            // Bus filtering
            var radioBuses = session.BusChoices.Where(b => WwiseAudioSettingsSession.MatchesBusFilter(b, "vo radio")).ToList();
            Assert.IsTrue(radioBuses.Any(b => b.Name == "NonEnv-VO-Radio-Convo"));
            Assert.IsFalse(radioBuses.Any(b => b.Name == "Env-Music"));

            // Effect filtering
            var qecEffects = session.EffectChoices.Where(e => WwiseAudioSettingsSession.MatchesEffectFilter(e, "qec")).ToList();
            Assert.IsTrue(qecEffects.Any(e => e.Key == WwiseAudioSettingsSession.Le3QecKey));
            var radioEffects = session.EffectChoices.Where(e => WwiseAudioSettingsSession.MatchesEffectFilter(e, "radio")).ToList();
            Assert.IsTrue(radioEffects.Any(e => e.Key == WwiseAudioSettingsSession.Le3RadioKey));

            // Node filtering by Event name, Hex ID, Category, and ModifiedOnly
            var radioNodes = session.AllItems
                .Where(i => session.MatchesNodeFilter(i, "RadioLine", WwiseNodeCategoryFilter.All, showAllBankNodes: true))
                .ToList();
            Assert.AreEqual(1, radioNodes.Count);
            Assert.AreEqual(soundAId, radioNodes[0].NodeId);

            var hexMatches = session.AllItems
                .Where(i => session.MatchesNodeFilter(i, $"0x{soundBId:X8}", WwiseNodeCategoryFilter.Sounds, showAllBankNodes: true))
                .ToList();
            Assert.AreEqual(1, hexMatches.Count);
            Assert.AreEqual(soundBId, hexMatches[0].NodeId);

            // Batch spec applied only to filtered results
            var spec = new WwiseBatchEditSpec
            {
                OverrideBusId = WwiseOutputBusOptions.GetOutputBusId("NonEnv-VO-Radio-Convo"),
                EffectChoiceKey = WwiseAudioSettingsSession.Le3RadioKey,
                HelmetFilterMode = WwiseHelmetFilterMode.ToggleableRtpc,
                BioWareAttenuation = WwiseTriStateOption.Enable,
                AttenuationScalePercent = 125d,
                LoopInfinitely = WwiseTriStateOption.Enable,
                VolumeDbText = "-8"
            };
            spec.ApplyTo(radioNodes);

            var modifiedOnly = session.AllItems
                .Where(i => session.MatchesNodeFilter(i, "", WwiseNodeCategoryFilter.ModifiedOnly, showAllBankNodes: true))
                .ToList();
            Assert.AreEqual(1, modifiedOnly.Count);
            Assert.AreEqual(soundAId, modifiedOnly[0].NodeId);
            Assert.AreEqual("-8", modifiedOnly[0].VolumeDbText);
            Assert.AreEqual(125d, modifiedOnly[0].AttenuationScalePercent);
            Assert.IsFalse(session.AllItems.Single(i => i.NodeId == soundBId).IsModified);
        }
    }

    [TestMethod]
    public void HasExistingStopEvent_IgnoresGlobalAndExceptionBearingStopActions()
    {
        var (package, bankExport, _, _, _, soundAId, soundBId, _) = CreateTestAudioPackage(MEGame.LE3);
        using (package)
        {
            var core = bankExport.GetBinaryData<LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank>();
            var bank = core.Bank;

            // Global stop on soundA must NOT count as a GameObject-specific stop
            WwiseBankOperations.CreateEventForTarget(
                bank, soundAId, ME3Tweaks.Wwiser.Model.Action.ActionTypeValue.Stop, "Stop_GlobalA", WwiseActionScope.Global);

            // Exception-bearing GameObject stop on soundB must NOT count either
            var (_, exceptActContainer) = WwiseBankOperations.CreateEventForTarget(
                bank, soundBId, ME3Tweaks.Wwiser.Model.Action.ActionTypeValue.Stop, "Stop_ExceptB", WwiseActionScope.GameObject);
            var exceptAct = (ME3Tweaks.Wwiser.Model.Hierarchy.Action)exceptActContainer.Item;
            ((ME3Tweaks.Wwiser.Model.Action.Active)exceptAct.ActionParams).ExceptParams.Exceptions.Add(
                new ME3Tweaks.Wwiser.Model.Action.ElementException { Id = soundAId, IsBus = false });

            bankExport.WriteBinary(core);

            var session = WwiseAudioSettingsSession.Create(package, [bankExport]);
            Assert.IsFalse(session.AllItems.Single(i => i.NodeId == soundAId).HasExistingStopEvent,
                "Global Stop action must not mark HasExistingStopEvent.");
            Assert.IsFalse(session.AllItems.Single(i => i.NodeId == soundBId).HasExistingStopEvent,
                "Exception-bearing Stop action must not mark HasExistingStopEvent.");

            // Clean GameObject stop with no exceptions DOES mark HasExistingStopEvent
            core = bankExport.GetBinaryData<LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank>();
            WwiseBankOperations.CreateEventForTarget(
                core.Bank, soundAId, ME3Tweaks.Wwiser.Model.Action.ActionTypeValue.Stop, "Stop_DirectA", WwiseActionScope.GameObject);
            bankExport.WriteBinary(core);

            var sessionAfter = WwiseAudioSettingsSession.Create(package, [bankExport]);
            Assert.IsTrue(sessionAfter.AllItems.Single(i => i.NodeId == soundAId).HasExistingStopEvent);
            Assert.IsFalse(sessionAfter.AllItems.Single(i => i.NodeId == soundBId).HasExistingStopEvent);
        }
    }

    [TestMethod]
    public async Task ApplyChanges_CreateStopEvent_DoesNotAppendToExistingMatchingNameEvents()
    {
        var (package, bankExport, _, _, _, soundAId, soundBId, _) = CreateTestAudioPackage(MEGame.LE3);
        using (package)
        {
            var core = bankExport.GetBinaryData<LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank>();
            var bank = core.Bank;

            // Pre-populate Stop_RadioLine as a Global stop and Stop_MusicTrack as an exception-bearing stop
            var (existingGlobalEv, existingGlobalAct) = WwiseBankOperations.CreateEventForTarget(
                bank, soundAId, ME3Tweaks.Wwiser.Model.Action.ActionTypeValue.Stop, "Stop_RadioLine", WwiseActionScope.Global);
            var (existingExceptEv, existingExceptAct) = WwiseBankOperations.CreateEventForTarget(
                bank, soundBId, ME3Tweaks.Wwiser.Model.Action.ActionTypeValue.Stop, "Stop_MusicTrack", WwiseActionScope.GameObject);
            ((ME3Tweaks.Wwiser.Model.Action.Active)((ME3Tweaks.Wwiser.Model.Hierarchy.Action)existingExceptAct.Item).ActionParams)
                .ExceptParams.Exceptions.Add(new ME3Tweaks.Wwiser.Model.Action.ElementException { Id = soundAId, IsBus = false });
            bankExport.WriteBinary(core);

            WwisePackageSync.CreateOrUpdateWwiseEventExport(package, bankExport, "Stop_RadioLine", existingGlobalEv.Item.Id, []);
            WwisePackageSync.CreateOrUpdateWwiseEventExport(package, bankExport, "Stop_MusicTrack", existingExceptEv.Item.Id, []);

            var session = WwiseAudioSettingsSession.Create(package, [bankExport]);
            var itemA = session.AllItems.Single(i => i.NodeId == soundAId);
            var itemB = session.AllItems.Single(i => i.NodeId == soundBId);
            Assert.IsFalse(itemA.HasExistingStopEvent);
            Assert.IsFalse(itemB.HasExistingStopEvent);

            itemA.CreateStopEvent = true;
            itemB.CreateStopEvent = true;

            var result = await session.ApplyToPackageAsync();
            Assert.AreEqual(2, result.CreatedStopEvents);

            var reloaded = bankExport.GetBinaryData<LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank>().Bank;

            // Pre-existing matching-name events must remain untouched (1 action each, NOT appended to)
            var reloadedGlobalEv = (ME3Tweaks.Wwiser.Model.Hierarchy.Event)WwiseBankOperations.FindItem(reloaded, existingGlobalEv.Item.Id, WwiseHircNamespace.Event).Item;
            var reloadedExceptEv = (ME3Tweaks.Wwiser.Model.Hierarchy.Event)WwiseBankOperations.FindItem(reloaded, existingExceptEv.Item.Id, WwiseHircNamespace.Event).Item;
            Assert.AreEqual(1, reloadedGlobalEv.ActionIds.Count);
            Assert.AreEqual(existingGlobalAct.Item.Id, reloadedGlobalEv.ActionIds[0]);
            Assert.AreEqual(1, reloadedExceptEv.ActionIds.Count);
            Assert.AreEqual(existingExceptAct.Item.Id, reloadedExceptEv.ActionIds[0]);

            // New unique Stop events were created instead
            uint newStopAId = WwiseHelper.GetId("Stop_RadioLine_2");
            uint newStopBId = WwiseHelper.GetId("Stop_MusicTrack_2");
            var newStopA = (ME3Tweaks.Wwiser.Model.Hierarchy.Event)WwiseBankOperations.FindItem(reloaded, newStopAId, WwiseHircNamespace.Event)?.Item;
            var newStopB = (ME3Tweaks.Wwiser.Model.Hierarchy.Event)WwiseBankOperations.FindItem(reloaded, newStopBId, WwiseHircNamespace.Event)?.Item;
            Assert.IsNotNull(newStopA);
            Assert.IsNotNull(newStopB);
            Assert.AreEqual(1, newStopA.ActionIds.Count);
            Assert.AreEqual(1, newStopB.ActionIds.Count);

            var newStopAAct = (ME3Tweaks.Wwiser.Model.Hierarchy.Action)WwiseBankOperations.FindItem(reloaded, newStopA.ActionIds[0], WwiseHircNamespace.Action).Item;
            var newStopBAct = (ME3Tweaks.Wwiser.Model.Hierarchy.Action)WwiseBankOperations.FindItem(reloaded, newStopB.ActionIds[0], WwiseHircNamespace.Action).Item;
            Assert.IsTrue(WwisePackageSync.IsDirectStopAction(newStopAAct, WwiseActionScope.GameObject));
            Assert.IsTrue(WwisePackageSync.IsDirectStopAction(newStopBAct, WwiseActionScope.GameObject));
            Assert.AreEqual(soundAId, newStopAAct.TargetId);
            Assert.AreEqual(soundBId, newStopBAct.TargetId);

            Assert.IsNotNull(WwisePackageSync.FindWwiseEventExports(package, newStopAId).SingleOrDefault());
            Assert.IsNotNull(WwisePackageSync.FindWwiseEventExports(package, newStopBId).SingleOrDefault());
        }
    }

    [STATestMethod]
    public void DialogLoadsAndFiltersLiveAcrossLe2AndLe3WithoutXamlErrors()
    {
        typeof(Application).GetField("_resourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!
            .SetValue(null, typeof(WwiseAudioSettingsDialog).Assembly);
        _ = Application.Current ?? new Application();
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Application.Current.Resources = (ResourceDictionary)Application.LoadComponent(
            new Uri("/LegendaryExplorer;component/AppResources.xaml", UriKind.Relative));

        foreach (MEGame game in new[] { MEGame.LE2, MEGame.LE3 })
        {
            var (package, bankExport, _, _, _, soundAId, _, _) = CreateTestAudioPackage(game);
            using (package)
            {
                var session = WwiseAudioSettingsSession.Create(package, [bankExport]);
                var dialog = new WwiseAudioSettingsDialog(session)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000, Top = -10000,
                    ShowActivated = false, ShowInTaskbar = false,
                    Width = 980, Height = 820
                };
                try
                {
                    dialog.Show();
                    FlushLayout(dialog);

                    var busList = (ListBox)dialog.FindName("OutputBusListBox");
                    var effectList = (ListBox)dialog.FindName("EffectListBox");
                    var itemList = (ListBox)dialog.FindName("AudioItemsListBox");

                    Assert.IsTrue(busList.Items.Count > 10, "Bus list should populate game buses.");
                    Assert.IsTrue(effectList.Items.Count > 4, "Effect list should populate built-in and dialogue effects.");
                    Assert.AreEqual(4, itemList.Items.Count, "Bank view should list all 4 audio nodes.");

                    // Filter buses
                    dialog.OutputBusFilterText = "Music";
                    FlushLayout(dialog);
                    Assert.IsTrue(busList.Items.Count > 0 && busList.Items.Count < session.BusChoices.Count);

                    // Filter effects
                    dialog.EffectFilterText = "Radio";
                    FlushLayout(dialog);
                    Assert.IsTrue(effectList.Items.Count > 0 && effectList.Items.Count < session.EffectChoices.Count);

                    // Filter audio list
                    dialog.NodeFilterText = "RadioLine";
                    FlushLayout(dialog);
                    Assert.AreEqual(1, itemList.Items.Count);
                    Assert.AreEqual(soundAId, ((WwiseAudioNodeEditItem)itemList.Items[0]).NodeId);

                    // Expand More... on the visible item to verify advanced template bindings load cleanly
                    ((WwiseAudioNodeEditItem)itemList.Items[0]).ShowAdvanced = true;
                    FlushLayout(dialog);
                }
                finally
                {
                    dialog.Close();
                }
            }
        }
    }

    private static void FlushLayout(Window window)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }
}
