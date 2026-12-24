using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser;
using ME3Tweaks.Wwiser.Model;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using UnrealWwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;
using WwiserBank = ME3Tweaks.Wwiser.WwiseBank;

namespace LegendaryExplorerCore.Packages.CloningImportingAndRelinking
{
    /// <summary>
    /// Result of cloning a <c>WwiseEvent</c> export, including any bank registration and cloned <c>WwiseStream</c>s.
    /// </summary>
    public sealed class WwiseEventCloneResult
    {
        public ExportEntry ClonedEvent { get; }
        public ExportEntry BankExport { get; }
        public uint NewEventId { get; }
        public IReadOnlyList<ExportEntry> ClonedStreams { get; }
        public IReadOnlyDictionary<uint, uint> StreamSourceIdMap { get; }
        public bool RegisteredInBank { get; }
        public string FallbackReason { get; }

        internal WwiseEventCloneResult(
            ExportEntry clonedEvent,
            ExportEntry bankExport,
            uint newEventId,
            List<ExportEntry> clonedStreams,
            Dictionary<uint, uint> streamSourceIdMap,
            bool registeredInBank,
            string fallbackReason)
        {
            ClonedEvent = clonedEvent;
            BankExport = bankExport;
            NewEventId = newEventId;
            ClonedStreams = clonedStreams.AsReadOnly();
            StreamSourceIdMap = new ReadOnlyDictionary<uint, uint>(streamSourceIdMap);
            RegisteredInBank = registeredInBank;
            FallbackReason = fallbackReason;
        }
    }

    public static partial class EntryCloner
    {
        /// <summary>
        /// Clones a <c>WwiseEvent</c> export. In supported LE2/LE3/LMP packages with a local editable v134
        /// <c>WwiseBank</c>, registers the cloned event as its own unique HIRC Event (deep-cloning its played
        /// audio subtree), clones each local <c>WwiseStream</c> accessed by the cloned event with a fresh unique
        /// Source ID, and links the cloned event and HIRC nodes to the cloned stream(s).
        /// Falls back to a standard UE export clone when bank editing is unavailable.
        /// </summary>
        public static ExportEntry CloneWwiseEvent(ExportEntry wwiseEvent, string nameSuffix = null, bool cloneTree = false) =>
            CloneWwiseEventWithDetails(wwiseEvent, nameSuffix, cloneTree).ClonedEvent;

        /// <summary>
        /// Clones a <c>WwiseEvent</c> export and returns details about bank registration and cloned streams.
        /// </summary>
        public static WwiseEventCloneResult CloneWwiseEventWithDetails(ExportEntry wwiseEvent, string nameSuffix = null, bool cloneTree = false)
        {
            ArgumentNullException.ThrowIfNull(wwiseEvent);
            if (wwiseEvent.ClassName != "WwiseEvent" || wwiseEvent.IsDefaultObject)
            {
                throw new ArgumentException("The export must be a non-default WwiseEvent.", nameof(wwiseEvent));
            }

            IMEPackage package = wwiseEvent.FileRef;
            nameSuffix = NormalizeCloneSuffix(nameSuffix);

            if (!WwisePackageSync.IsSupportedGame(package.Game))
            {
                ExportEntry fallbackEvent = CloneEventExportOnly(wwiseEvent, nameSuffix, cloneTree);
                return new WwiseEventCloneResult(
                    fallbackEvent,
                    null,
                    WwisePackageSync.GetEventId(fallbackEvent),
                    [],
                    [],
                    registeredInBank: false,
                    fallbackReason: $"Wwise bank event registration is only supported for LE2/LE3/LMP packages (got {package.Game}).");
            }

            uint sourceEventId = WwisePackageSync.GetEventId(wwiseEvent);
            if (sourceEventId == 0)
            {
                sourceEventId = WwiseHelper.GetId(wwiseEvent.ObjectName.Instanced);
            }

            if (!TryFindEditableBankForEvent(package, wwiseEvent, sourceEventId,
                    out ExportEntry bankExport, out UnrealWwiseBank coreBank, out WwiserBank workingBank, out string failureReason))
            {
                ExportEntry fallbackEvent = CloneEventExportOnly(wwiseEvent, nameSuffix, cloneTree);
                return new WwiseEventCloneResult(
                    fallbackEvent,
                    null,
                    WwisePackageSync.GetEventId(fallbackEvent),
                    [],
                    [],
                    registeredInBank: false,
                    fallbackReason: failureReason);
            }

            var localStreamsById = BuildLocalStreamLookup(package, wwiseEvent, bankExport);
            var existingExternalIds = CollectExistingPackageWwiseIds(package);
            var cloneableStreamIds = new HashSet<uint>(localStreamsById.Keys);

            using var scope = PackageEditScope.Begin(package);

            ExportEntry clonedEvent = CloneEventExportOnly(wwiseEvent, nameSuffix, cloneTree);
            uint candidateEventId = WwiseHelper.GetId(clonedEvent.ObjectName.Instanced);
            uint desiredEventId = candidateEventId != 0
                                  && WwiseBankOperations.FindItem(workingBank, candidateEventId, WwiseHircNamespace.Event) == null
                                  && !existingExternalIds.Contains(candidateEventId)
                ? candidateEventId
                : 0u;

            WwiseEventHircCloneResult hircResult = WwiseBankOperations.CloneEventWithMedia(
                workingBank,
                sourceEventId,
                desiredEventId,
                existingExternalIds,
                cloneableStreamIds,
                cloneEmbeddedMedia: true);

            if (hircResult == null)
            {
                throw new InvalidOperationException(
                    $"HIRC Event {sourceEventId} could not be cloned in WwiseBank '{bankExport.ObjectName.Instanced}'.");
            }

            uint finalEventId = hircResult.ClonedEvent.Item.Id;
            var clonedStreams = new List<ExportEntry>(hircResult.StreamSourceIdMap.Count);
            var clonedStreamsByNewId = new Dictionary<uint, ExportEntry>(hircResult.StreamSourceIdMap.Count);

            foreach (var (oldSourceId, newSourceId) in hircResult.StreamSourceIdMap)
            {
                if (!localStreamsById.TryGetValue(oldSourceId, out ExportEntry sourceStream))
                {
                    continue;
                }

                ExportEntry clonedStream = CloneEntry(sourceStream);
                if (!string.IsNullOrEmpty(nameSuffix))
                {
                    var name = new NameReference(sourceStream.ObjectName.Name + nameSuffix);
                    while (CloneNameExists(clonedStream, name))
                    {
                        name = new NameReference(name.Name, name.Number + 1);
                    }
                    clonedStream.ObjectName = name;
                }

                var streamProps = clonedStream.GetProperties();
                streamProps.AddOrReplaceProp(new IntProperty(unchecked((int)newSourceId), "Id"));
                var wsBinary = clonedStream.GetBinaryData<WwiseStream>();
                wsBinary.Id = unchecked((int)newSourceId);
                clonedStream.WritePropertiesAndBinary(streamProps, wsBinary);

                clonedStreams.Add(clonedStream);
                clonedStreamsByNewId[newSourceId] = clonedStream;
            }

            HashSet<uint> reachableStreamIds = WwisePackageSync.CollectReachableStreamIds(workingBank, finalEventId);
            var linkedStreams = new List<IEntry>(reachableStreamIds.Count);
            var linkedStreamIds = new HashSet<uint>();

            foreach (ExportEntry clonedStream in clonedStreams)
            {
                uint sid = unchecked((uint)(clonedStream.GetProperty<IntProperty>("Id")?.Value ?? 0));
                if (reachableStreamIds.Contains(sid) && linkedStreamIds.Add(sid))
                {
                    linkedStreams.Add(clonedStream);
                }
            }

            bool hasUnresolvedExternalStream = false;
            foreach (uint sid in reachableStreamIds)
            {
                if (!linkedStreamIds.Add(sid))
                {
                    continue;
                }
                if (localStreamsById.TryGetValue(sid, out ExportEntry existingLocalStream))
                {
                    linkedStreams.Add(existingLocalStream);
                }
                else
                {
                    hasUnresolvedExternalStream = true;
                }
            }

            if (hasUnresolvedExternalStream)
            {
                foreach (ImportEntry importedStream in WwisePackageSync.GetLinkedStreams(wwiseEvent).OfType<ImportEntry>())
                {
                    linkedStreams.Add(importedStream);
                }
            }

            var durationStreamLookup = new Dictionary<uint, ExportEntry>(localStreamsById);
            foreach (var (newSid, clonedStream) in clonedStreamsByNewId)
            {
                durationStreamLookup[newSid] = clonedStream;
            }

            float? durationSeconds = package.Game.IsGame3()
                ? WwisePackageSync.EstimateEventDurationSeconds(workingBank, finalEventId, durationStreamLookup)
                : null;

            WwisePackageSync.WriteWwiseEventExport(clonedEvent, bankExport, finalEventId, linkedStreams, durationSeconds);

            var updatedBank = new UnrealWwiseBank
            {
                Unk1 = coreBank.Unk1,
                Unk2 = coreBank.Unk2,
                Bank = workingBank
            };
            bankExport.WriteBinary(updatedBank);

            scope.Complete();

            return new WwiseEventCloneResult(
                clonedEvent,
                bankExport,
                finalEventId,
                clonedStreams,
                hircResult.StreamSourceIdMap,
                registeredInBank: true,
                fallbackReason: null);
        }

        private static ExportEntry CloneEventExportOnly(ExportEntry wwiseEvent, string nameSuffix, bool cloneTree)
        {
            var objectMap = new ListenableDictionary<IEntry, IEntry>();
            ExportEntry clone = cloneTree
                ? CloneTreeEntries(wwiseEvent, objectMap, true)
                : CloneEntry(wwiseEvent, objectMap);
            if (!string.IsNullOrEmpty(nameSuffix))
            {
                RenameCloneWithZeroIndex(wwiseEvent, clone, nameSuffix);
            }
            if (cloneTree && objectMap.Count > 1)
            {
                RelinkClonedEntries(wwiseEvent.FileRef, objectMap);
            }
            return clone;
        }

        private static bool TryFindEditableBankForEvent(
            IMEPackage package,
            ExportEntry wwiseEvent,
            uint sourceEventId,
            out ExportEntry bankExport,
            out UnrealWwiseBank coreBank,
            out WwiserBank workingBank,
            out string failureReason)
        {
            bankExport = null;
            coreBank = null;
            workingBank = null;
            failureReason = null;

            if (sourceEventId == 0)
            {
                failureReason = $"WwiseEvent '{wwiseEvent.ObjectName.Instanced}' has no valid Wwise Event ID.";
                return false;
            }

            string linkedFailureReason = null;
            int? linkedBankIndex = WwisePackageSync.GetEventBankIndex(wwiseEvent);
            if (linkedBankIndex is > 0 && package.IsUExport(linkedBankIndex.Value))
            {
                ExportEntry linkedBank = package.GetUExport(linkedBankIndex.Value);
                if (linkedBank.ClassName == "WwiseBank" && !linkedBank.IsDefaultObject)
                {
                    if (TryLoadEditableBank(linkedBank, package.Game, out UnrealWwiseBank loadedCore, out WwiserBank loadedBank, out string loadError))
                    {
                        if (WwiseBankOperations.FindItem(loadedBank, sourceEventId, WwiseHircNamespace.Event) != null)
                        {
                            bankExport = linkedBank;
                            coreBank = loadedCore;
                            workingBank = loadedBank;
                            return true;
                        }
                        linkedFailureReason = $"Linked WwiseBank '{linkedBank.ObjectName.Instanced}' does not contain HIRC Event {sourceEventId}.";
                    }
                    else
                    {
                        failureReason = loadError;
                        return false;
                    }
                }
            }

            foreach (ExportEntry candidate in package.Exports)
            {
                if (candidate.ClassName != "WwiseBank" || candidate.IsDefaultObject || candidate.UIndex == linkedBankIndex)
                {
                    continue;
                }

                if (!TryLoadEditableBank(candidate, package.Game, out UnrealWwiseBank loadedCore, out WwiserBank loadedBank, out _))
                {
                    continue;
                }

                if (WwiseBankOperations.FindItem(loadedBank, sourceEventId, WwiseHircNamespace.Event) != null)
                {
                    bankExport = candidate;
                    coreBank = loadedCore;
                    workingBank = loadedBank;
                    return true;
                }
            }

            if (linkedFailureReason != null)
            {
                failureReason = linkedFailureReason;
            }
            else if (linkedBankIndex is < 0 && package.IsImport(linkedBankIndex.Value))
            {
                IEntry importedBank = package.GetEntry(linkedBankIndex.Value);
                failureReason = $"Referenced WwiseBank '{importedBank.InstancedFullPath}' is an import from another package.";
            }
            else
            {
                failureReason = $"Could not locate a local editable v134 WwiseBank containing HIRC Event {sourceEventId}.";
            }
            return false;
        }

        private static bool TryLoadEditableBank(
            ExportEntry bankExport,
            MEGame game,
            out UnrealWwiseBank coreBank,
            out WwiserBank workingBank,
            out string error)
        {
            coreBank = null;
            workingBank = null;
            error = null;

            try
            {
                var core = bankExport.GetBinaryData<UnrealWwiseBank>();
                if (core.IsLegacyLE2(game))
                {
                    error = $"WwiseBank '{bankExport.ObjectName.Instanced}' is a legacy LE2 v38 bank and cannot be edited.";
                    return false;
                }
                if (core.BnkFile is not { Length: > 0 })
                {
                    error = $"WwiseBank '{bankExport.ObjectName.Instanced}' has no soundbank binary data.";
                    return false;
                }

                using var ms = new MemoryStream(core.BnkFile, writable: false);
                var parsed = WwiseBankParser.Deserialize(ms);
                if (parsed?.BKHD == null || parsed.BKHD.BankGeneratorVersion != WwiseBankFactory.LEWwiseVersion)
                {
                    error = $"WwiseBank '{bankExport.ObjectName.Instanced}' uses unsupported Wwise version {parsed?.BKHD?.BankGeneratorVersion ?? 0} (expected {WwiseBankFactory.LEWwiseVersion}).";
                    return false;
                }

                parsed.HIRC ??= new HierarchyChunk { Items = [] };
                coreBank = core;
                workingBank = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to parse WwiseBank '{bankExport.ObjectName.Instanced}': {ex.Message}";
                return false;
            }
        }

        private static Dictionary<uint, ExportEntry> BuildLocalStreamLookup(
            IMEPackage package,
            ExportEntry wwiseEvent,
            ExportEntry bankExport)
        {
            var streamsById = new Dictionary<uint, ExportEntry>();

            static uint ReadStreamId(ExportEntry exp) =>
                unchecked((uint)(exp.GetProperty<IntProperty>("Id")?.Value ?? 0));

            void TryRegister(ExportEntry exp)
            {
                if (exp == null || exp.ClassName != "WwiseStream" || exp.IsDefaultObject)
                {
                    return;
                }
                uint id = ReadStreamId(exp);
                if (id != 0)
                {
                    streamsById.TryAdd(id, exp);
                }
            }

            // Prefer streams directly referenced by the source event, then sibling/dialogue-package streams, then any package stream.
            foreach (ExportEntry linked in WwisePackageSync.GetLinkedStreams(wwiseEvent).OfType<ExportEntry>())
            {
                TryRegister(linked);
            }

            IEntry dialogueParent = WwisePackageSync.FindDialogueStreamParent(package, bankExport);
            IEntry bankParent = bankExport?.Parent;
            foreach (ExportEntry exp in package.Exports)
            {
                if (exp.ClassName == "WwiseStream" && !exp.IsDefaultObject
                    && (exp.Parent == dialogueParent || exp.Parent == bankParent))
                {
                    TryRegister(exp);
                }
            }

            foreach (ExportEntry exp in package.Exports)
            {
                TryRegister(exp);
            }

            return streamsById;
        }

        private static HashSet<uint> CollectExistingPackageWwiseIds(IMEPackage package)
        {
            var ids = new HashSet<uint>();
            foreach (ExportEntry exp in package.Exports)
            {
                if (exp.IsDefaultObject)
                {
                    continue;
                }
                if (exp.ClassName == "WwiseEvent")
                {
                    uint evId = WwisePackageSync.GetEventId(exp);
                    if (evId != 0) ids.Add(evId);
                    uint nameId = WwiseHelper.GetId(exp.ObjectName.Instanced);
                    if (nameId != 0) ids.Add(nameId);
                }
                else if (exp.ClassName == "WwiseStream")
                {
                    uint streamId = unchecked((uint)(exp.GetProperty<IntProperty>("Id")?.Value ?? 0));
                    if (streamId != 0) ids.Add(streamId);
                }
            }
            return ids;
        }
    }
}
