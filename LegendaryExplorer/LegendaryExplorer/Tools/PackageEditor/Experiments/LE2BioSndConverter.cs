using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using LegendaryExplorer.UnrealExtensions;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Sound.Wwise;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using ME3Tweaks.Wwiser;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using LecWwiseBank = LegendaryExplorerCore.Unreal.BinaryConverters.WwiseBank;
using WwiserAction = ME3Tweaks.Wwiser.Model.Hierarchy.Action;

namespace LegendaryExplorer.Tools.PackageEditor.Experiments
{
    /// <summary>
    /// Converts LE2 BioS/BioSnd audio assets, soundbanks, reverb environments, and Kismet nodes for LE3,
    /// packing all ported external WwiseStreams into a single LE3 AFC file.
    /// </summary>
    public static class LE2BioSndConverter
    {
        private const string FallbackLE3BusName = "Env-Snd-1-Amb-NonStream";
        private const string FallbackLE3EnvironmentName = "ME3_Room_Medium";

        /// <summary>
        /// Complete mapping of LE2 Wwise output bus names to their LE3 counterparts.
        /// Every LE2 BioS/BioSnd soundbank routes audio through LE2 Init.bnk bus ShortIDs which do not exist in LE3's Init.bnk.
        /// </summary>
        private static readonly Dictionary<string, string> LE2ToLE3BusNameMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Ambiences - Streaming"] = "Env-Snd-1-Amb-Stream",
            ["Ambiences - Streaming_01"] = "Env-Snd-1-Amb-Stream",
            ["Ambiences - NonStreaming"] = "Env-Snd-1-Amb-NonStream",
            ["Ambiences - NonStreaming_01"] = "Env-Snd-1-Amb-NonStream",
            ["Music"] = "NonSlowdown-Music",
            ["Music_01"] = "NonSlowdown-Music",
            ["UnDucked Music"] = "NonSlowdown-Music",
            ["Music-Diegetic"] = "Env-Music",
            ["Particle Emitters"] = "Env-Snd-1-VFX",
            ["Sound Effects"] = "Env-Snd-0-LevelEvents",
            ["Sound Effects_01"] = "Env-Snd-0-LevelEvents",
            ["Sound Effects_02"] = "Env-Snd-0-LevelEvents",
            ["UnDucked Sound Effects"] = "NonEnv-Snd-0-LevelEvents",
            ["UnDucked Bus"] = "Env-Snd-1-Amb-NonStream",
            ["UnDucked Bus_01"] = "Env-Snd-1-Amb-NonStream",
            ["Ducked Bus"] = "Env-Snd-1-Amb-NonStream",
            ["Ducked Bus_01"] = "Env-Snd-1-Amb-NonStream",
            ["Enviromental"] = "Env-Snd-1-Amb-NonStream",
            ["Non-Environmental"] = "NonEnv-Snd-0-LevelEvents",
            ["Game Speed Affected"] = "Env-Snd-1-Amb-NonStream",
            ["Not Game Speed Affected"] = "NonSlowdown-GUI Sounds",
            ["Migrated"] = "Env-Snd-1-Amb-NonStream",
            ["Capture Buss"] = "Env-Snd-1-Amb-NonStream",
            ["Combat Ducking Control Bus"] = "Env-Snd-1-Amb-NonStream",
            ["UnDucked LFE"] = "Env-Snd-4-Explosions",
            ["Ducked LFE"] = "Env-Snd-4-Explosions",
            ["Creatures"] = "Env-Snd-1-Creatures",
            ["Foley"] = "Env-Snd-1-Foley",
            ["Physics"] = "Env-Snd-1-Physics",
            ["Gunshots"] = "Env-Snd-1-Weapons",
            ["Bullet Impacts"] = "Env-Snd-1-Bullets",
            ["Vehicles"] = "Env-Snd-1-Vehicles",
            ["Powers"] = "Env-Snd-1-Powers",
            ["Placeables"] = "Env-Snd-1-Placeables",
            ["Cine Design"] = "Env-Snd-0-CineDesign",
            ["Cine Design_01"] = "NonEnv-Snd-0-CineDes",
            ["Cine Anim"] = "Env-Snd-0-CineAnim",
            ["Cine Anim_01"] = "NonEnv-Snd-0-CineAnim",
            ["Cine Anim_01_NoAffectedByStopCineDesign"] = "NonEnv-Snd-0-CineAnim",
            ["Skipping Killed"] = "Env-Snd-0-CineD-SkipKill",
            ["Skipping Killed_01"] = "Env-Snd-0-CineD-SkipKill",
            ["Skipping Not Killed"] = "Env-Snd-0-CineD-SkipNoKill",
            ["Skipping Not Killed_01"] = "Env-Snd-0-CineD-SkipNoKill",
            ["GUI Sounds"] = "NonSlowdown-GUI Sounds",
            ["GUI Sounds_01"] = "NonSlowdown-GUI Sounds",
            ["Conversation"] = "Env-VO-Conversation",
            ["Conversation - Critical"] = "Env-VO-Ambient-Critical",
            ["Dialog"] = "Env-VO-Conversation",
            ["Dialog_01"] = "Env-VO-Conversation",
            ["Dialog_02"] = "NonSlowdown-Dialog",
            ["SoundSet"] = "Env-VO-SoundSet-Duck",
            ["Ambient - Does Duck Ambiences"] = "Env-VO-Ambient-Duck",
            ["Ambient - Doesn't Duck Ambiences"] = "Env-VO-Ambient-NonDuck",
            ["Ambient-Ducked By Conversation VO"] = "Env-VO-Ambient-NonDuck",
        };

        private static readonly Lazy<Dictionary<uint, uint>> LE2ToLE3BusIdMap = new(() =>
        {
            var map = new Dictionary<uint, uint>();
            foreach (var (le2Name, le3Name) in LE2ToLE3BusNameMap)
            {
                map[WwiseHelper.GetId(le2Name)] = WwiseHelper.GetId(le3Name);
            }
            return map;
        });

        private static readonly Lazy<HashSet<uint>> KnownLE3BusIds = new(() =>
        {
            var set = new HashSet<uint> { 0, WwiseHelper.GetId(WwiseOutputBusOptions.MasterAudioBus) };
            foreach (string busName in WwiseOutputBusOptions.GetOutputBuses(MEGame.LE3))
            {
                uint id = WwiseOutputBusOptions.GetOutputBusId(busName);
                if (id != 0) set.Add(id);
            }
            return set;
        });

        private static readonly uint FallbackLE3BusId = WwiseHelper.GetId(FallbackLE3BusName);

        /// <summary>
        /// Mapping of LE2 WwiseEnvironmentSettings.Environment reverb AuxBus names to valid LE3 AuxBus names.
        /// </summary>
        private static readonly Dictionary<string, string> LE2ToLE3EnvironmentMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ME2_Small_Room"] = "ME3_Room_Small",
            ["ME2_Medium_Room"] = "ME3_Room_Medium",
            ["ME_Medium_Room"] = "ME3_Room_Medium",
            ["ME2_Large_Room"] = "ME3_Room_Large",
            ["ME2_Corridor"] = "ME3_Corridor",
            ["ME2_Corridor 1"] = "ME3_Corridor",
            ["ME2_Corridor_Long"] = "ME3_Corridor_Long",
            ["ME2_Large_Hall"] = "ME3_Hall_Large",
            ["ME2_Exterior"] = "ME3_Exterior_Standard",
            ["ME2_Canyon"] = "ME3_Exterior_Canyon",
            ["ME2_Small_Arena"] = "ME3_Arena_Small",
            ["ME2_Huge_Arena"] = "ME3_Arena_Huge",
            ["ME2_Cavern"] = "ME3_Arena_Small",
            ["ME2_EndGame2_Cavern"] = "ME3_Arena_Small",
            ["ME2_CritPath2_Cavern"] = "ME3_Arena_Small",
            ["ME2_Normandy_Smallroom"] = "ME3_Room_Small",
            ["ME2_Shuttle_Interior"] = "ME3_Room_Small",
            ["ME2_Normandy_Standard"] = "ME3_Normandy_Standard",
            ["ME2_Normandy_Corridor"] = "ME3_Corridor_Normandy",
            ["ME2_CritPath2_PodTunnel"] = "ME3_Corridor_Normandy",
            ["ME2_Illusive_Man_Room"] = "ME3_Illusive_Man_Room",
            ["ME2_OmgHub_Club_Dance"] = "ME3_NightClub",
            ["ME2_OmgHub_Club_Lounge"] = "ME3_NightClub",
        };

        /// <summary>Default sample AFC base name (without .afc) for a level.</summary>
        public static string DefaultSampleAfcBaseName(string outputLevelName)
        {
            string levelBase = LE2LevelPorter.ExtractLevelName(outputLevelName);
            return string.IsNullOrWhiteSpace(levelBase) ? "Audio_PortedLevel" : $"Audio_{levelBase}";
        }

        /// <summary>Normalizes a user-entered AFC name by trimming whitespace and stripping any trailing .afc extension.</summary>
        public static string NormalizeAfcName(string afcName)
        {
            if (string.IsNullOrWhiteSpace(afcName)) return null;
            string name = afcName.Trim();
            if (name.EndsWith(".afc", StringComparison.OrdinalIgnoreCase))
                name = name[..^4].Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }

        /// <summary>Validates a non-empty user-entered AFC name for UE3 FName / filename safety.</summary>
        public static bool IsValidAfcName(string afcName, out string error)
        {
            string normalized = NormalizeAfcName(afcName);
            if (string.IsNullOrEmpty(normalized))
            {
                error = "Enter a valid AFC name, or leave it blank to use the default sample name.";
                return false;
            }
            if (!char.IsAsciiLetterOrDigit(normalized[0]))
            {
                error = "The AFC name must start with a letter or digit.";
                return false;
            }
            foreach (char c in normalized)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != '_' && c != '-')
                {
                    error = $"'{c}' is not valid in an AFC name. Use only letters, digits, underscores, and hyphens.";
                    return false;
                }
            }
            error = null;
            return true;
        }

        /// <summary>
        /// Resolves the final AFC base name (without .afc) for a port:
        /// if <paramref name="userAfcName"/> is supplied, uses it directly; otherwise starts from
        /// <paramref name="sampleBaseName"/> and appends <c>_2</c>, <c>_3</c>, ... if that file already exists
        /// in <paramref name="afcFolder"/>.
        /// </summary>
        public static string ResolveAfcName(string userAfcName, string sampleBaseName, string afcFolder, out bool wasIncremented)
        {
            wasIncremented = false;
            string explicitName = NormalizeAfcName(userAfcName);
            if (explicitName != null)
                return explicitName;

            string baseName = NormalizeAfcName(sampleBaseName) ?? "Audio_PortedLevel";
            if (string.IsNullOrEmpty(afcFolder))
                return baseName;

            string candidate = baseName;
            for (int suffix = 2; File.Exists(Path.Combine(afcFolder, candidate + ".afc")); suffix++)
            {
                candidate = $"{baseName}_{suffix}";
                wasIncremented = true;
            }
            return candidate;
        }

        /// <summary>Maps an LE2 Wwise bus ShortID to a valid LE3 Init.bnk bus ShortID.</summary>
        public static uint RemapBusIdForLE3(uint le2BusId)
        {
            if (le2BusId == 0 || KnownLE3BusIds.Value.Contains(le2BusId))
                return le2BusId;
            return LE2ToLE3BusIdMap.Value.TryGetValue(le2BusId, out uint le3BusId)
                ? le3BusId
                : FallbackLE3BusId;
        }

        /// <summary>Maps an LE2 WwiseEnvironmentSettings.Environment reverb name to a valid LE3 AuxBus name.</summary>
        public static string RemapEnvironmentNameForLE3(string le2EnvironmentName)
        {
            if (string.IsNullOrWhiteSpace(le2EnvironmentName))
                return le2EnvironmentName;
            if (LE2ToLE3EnvironmentMap.TryGetValue(le2EnvironmentName.Trim(), out string mapped))
                return mapped;
            if (le2EnvironmentName.StartsWith("ME3_", StringComparison.OrdinalIgnoreCase))
                return le2EnvironmentName;
            if (le2EnvironmentName.StartsWith("ME2_", StringComparison.OrdinalIgnoreCase) ||
                le2EnvironmentName.StartsWith("ME_", StringComparison.OrdinalIgnoreCase))
                return FallbackLE3EnvironmentName;
            return le2EnvironmentName;
        }

        /// <summary>
        /// Converts LE2-only Kismet classes in <paramref name="source"/> that have direct LE3 equivalents
        /// before stripping/porting (currently <c>BioSeqAct_Delay</c> -&gt; <c>Engine.SeqAct_Delay</c>).
        /// </summary>
        public static int ConvertLE2KismetBeforePort(IMEPackage source)
        {
            var delayExports = source.Exports
                .Where(e => !e.IsTrash() && !e.IsDefaultObject && e.ClassName == "BioSeqAct_Delay")
                .ToList();
            if (delayExports.Count == 0)
                return 0;

            IEntry enginePkg = source.FindEntry("Engine", "Package");
            if (enginePkg == null)
            {
                var imp = new ImportEntry(source, null, "Engine") { ClassName = "Package", PackageFile = "Core" };
                source.AddImport(imp);
                enginePkg = imp;
            }

            IEntry seqActDelayClass = source.FindEntry("Engine.SeqAct_Delay", "Class");
            if (seqActDelayClass == null)
            {
                var imp = new ImportEntry(source, enginePkg, "SeqAct_Delay") { ClassName = "Class", PackageFile = "Core" };
                source.AddImport(imp);
                seqActDelayClass = imp;
            }

            IEntry seqActDelayDefault = source.FindEntry("Engine.Default__SeqAct_Delay", "SeqAct_Delay");
            if (seqActDelayDefault == null)
            {
                var imp = new ImportEntry(source, enginePkg, "Default__SeqAct_Delay") { ClassName = "SeqAct_Delay", PackageFile = "Engine" };
                source.AddImport(imp);
                seqActDelayDefault = imp;
            }

            foreach (var delayExport in delayExports)
            {
                delayExport.Class = seqActDelayClass;
                delayExport.Archetype = seqActDelayDefault;
            }

            return delayExports.Count;
        }

        /// <summary>
        /// Remaps all LE2 Wwise bus IDs inside a v134 soundbank binary to valid LE3 Init.bnk bus IDs,
        /// covering standard HIRC parameter nodes (<see cref="IHasNode"/>), music container nodes
        /// (<c>MusicSegment</c>, <c>MusicRandomSequence</c>, <c>MusicSwitch</c>), and bus-targeted <see cref="WwiserAction"/>s.
        /// Returns null when the bank is a legacy v38 LE2 bank (which cannot be reparsed as v134).
        /// </summary>
        public static byte[] RemapBankBusesForLE3(byte[] bankBytes, out int remappedCount, out bool isLegacyV38)
        {
            remappedCount = 0;
            isLegacyV38 = false;
            if (bankBytes == null || bankBytes.Length < 16)
                return bankBytes;

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(bankBytes.AsSpan(8, 4));
            if (version == 38)
            {
                isLegacyV38 = true;
                return null;
            }

            using var input = new MemoryStream(bankBytes, writable: false);
            var parsed = WwiseBankParser.Deserialize(input);
            if (parsed.HIRC?.Items == null || parsed.HIRC.Items.Count == 0)
                return bankBytes;

            foreach (var container in parsed.HIRC.Items)
            {
                if (container.Item is IHasNode hasNode && hasNode.NodeBaseParameters != null)
                {
                    uint oldBus = hasNode.NodeBaseParameters.OverrideBusId;
                    uint newBus = RemapBusIdForLE3(oldBus);
                    if (newBus != oldBus)
                    {
                        hasNode.NodeBaseParameters.OverrideBusId = newBus;
                        remappedCount++;
                    }
                }
                else if (container.Item is WwiserAction action && action.IsBus && action.TargetId != 0)
                {
                    uint oldBus = action.TargetId;
                    uint newBus = RemapBusIdForLE3(oldBus);
                    if (newBus != oldBus)
                    {
                        action.TargetId = newBus;
                        remappedCount++;
                    }
                }
                else if (container.Item is EmptyHircItem empty &&
                         container.Type.Value is HircType.MusicSegment or HircType.MusicRandomSequence or HircType.MusicSwitch)
                {
                    int busOffset = GetMusicNodeOverrideBusOffset(empty.Data);
                    if (busOffset >= 0)
                    {
                        uint oldBus = BinaryPrimitives.ReadUInt32LittleEndian(empty.Data.AsSpan(busOffset, 4));
                        uint newBus = RemapBusIdForLE3(oldBus);
                        if (newBus != oldBus)
                        {
                            BinaryPrimitives.WriteUInt32LittleEndian(empty.Data.AsSpan(busOffset, 4), newBus);
                            remappedCount++;
                        }
                    }
                }
            }

            if (remappedCount == 0)
                return bankBytes;

            using var output = new MemoryStream(bankBytes.Length);
            WwiseBankParser.Serialize(parsed, output);
            return output.ToArray();
        }

        /// <summary>
        /// Computes the byte offset of <c>NodeBaseParams.OverrideBusId</c> inside an LE2/LE3 v134
        /// <c>MusicSegment</c>, <c>MusicRandomSequence</c>, or <c>MusicSwitch</c> HIRC payload.
        /// Layout: <c>uFlags(1)</c>, <c>bIsOverrideParentFX(1)</c>, <c>uNumFx(1)</c>,
        /// optional <c>bitsFXBypass(1) + uNumFx * 7</c>, <c>bOverrideAttachmentParams(1)</c>, <c>OverrideBusId(4)</c>.
        /// </summary>
        internal static int GetMusicNodeOverrideBusOffset(byte[] data)
        {
            if (data == null || data.Length < 8)
                return -1;
            int pos = 1; // uFlags
            pos++;       // bIsOverrideParentFX
            byte numFx = data[pos++];
            if (numFx > 0)
            {
                pos += 1 + numFx * 7; // bitsFXBypass + FxChunk(uFxIndex:1, fxID:4, bIsShareSet:1, bIsRendered:1)
            }
            pos++; // bOverrideAttachmentParams
            return pos + 4 <= data.Length ? pos : -1;
        }

        /// <summary>Remaps LE2 reverb environment names on all <c>WwiseEnvironmentSettings</c> exports in <paramref name="dest"/>.</summary>
        public static int RemapEnvironmentSettingsForLE3(IMEPackage dest)
        {
            int remapped = 0;
            foreach (var exp in dest.Exports)
            {
                if (exp.IsTrash() || exp.IsDefaultObject || exp.ClassName != "WwiseEnvironmentSettings")
                    continue;
                var envProp = exp.GetProperty<StrProperty>("Environment");
                if (envProp == null || string.IsNullOrWhiteSpace(envProp.Value))
                    continue;
                string mapped = RemapEnvironmentNameForLE3(envProp.Value);
                if (!string.Equals(mapped, envProp.Value, StringComparison.Ordinal))
                {
                    envProp.Value = mapped;
                    exp.WriteProperty(envProp);
                    remapped++;
                }
            }
            return remapped;
        }

        public sealed record AudioConversionResult(
            int BanksConverted,
            int BankBusOverridesRemapped,
            int StreamsPacked,
            int StreamsReused,
            int EnvironmentsRemapped,
            List<string> Warnings);

        /// <summary>
        /// Converts all ported LE2 Wwise assets in <paramref name="dest"/> to LE3:
        /// packs all ported WwiseStreams into <paramref name="afcPacker"/>, remaps WwiseBank bus IDs,
        /// and remaps WwiseEnvironmentSettings reverb names.
        /// </summary>
        public static AudioConversionResult ConvertPortedAudio(IMEPackage dest, RelinkerOptionsPackage rop, SingleAfcPacker afcPacker)
        {
            var warnings = new List<string>();
            int banksConverted = 0;
            int busRemaps = 0;
            int streamsPacked = 0;
            int streamsReused = 0;

            // Map dest export -> LE2 source export (and track LE3 donor exports to leave untouched).
            var destToLe2Source = new Dictionary<ExportEntry, ExportEntry>();
            var destFromLe3Donor = new HashSet<ExportEntry>();
            if (rop?.CrossPackageMap != null)
            {
                foreach (var (src, dst) in rop.CrossPackageMap)
                {
                    if (src is ExportEntry srcExp && dst is ExportEntry dstExp && dstExp.FileRef == dest)
                    {
                        if (srcExp.Game == MEGame.LE2)
                            destToLe2Source[dstExp] = srcExp;
                        else if (srcExp.Game == dest.Game)
                            destFromLe3Donor.Add(dstExp);
                    }
                }
            }

            // 1. Convert WwiseBanks (remap LE2 bus IDs -> LE3 Init.bnk bus IDs).
            foreach (var bankExport in dest.Exports.Where(e => !e.IsTrash() && !e.IsDefaultObject && e.ClassName == "WwiseBank" && !destFromLe3Donor.Contains(e)))
            {
                try
                {
                    var wb = bankExport.GetBinaryData<LecWwiseBank>();
                    if (wb.BnkFile == null || wb.BnkFile.Length == 0)
                        continue;

                    byte[] remappedBytes = RemapBankBusesForLE3(wb.BnkFile, out int count, out bool isLegacyV38);
                    if (isLegacyV38)
                    {
                        warnings.Add($"WwiseBank {bankExport.InstancedFullPath} is a legacy LE2 v38 soundbank; its internal bus IDs could not be remapped for LE3.");
                        continue;
                    }
                    if (count > 0 && remappedBytes != null)
                    {
                        wb.BnkFile = remappedBytes;
                        bankExport.WriteBinary(wb);
                        busRemaps += count;
                    }
                    banksConverted++;
                }
                catch (Exception e)
                {
                    warnings.Add($"WwiseBank {bankExport.InstancedFullPath}: {e.Message}");
                }
            }

            // 2. Pack ported LE2 WwiseStreams into the single destination LE3 AFC.
            var streamExports = dest.Exports
                .Where(e => !e.IsTrash() && !e.IsDefaultObject && e.ClassName == "WwiseStream" && !destFromLe3Donor.Contains(e))
                .ToList();
            if (streamExports.Count > 0 && afcPacker == null)
            {
                warnings.Add($"{streamExports.Count} WwiseStream exports were ported without a destination AFC configured.");
            }
            else if (afcPacker != null)
            {
                foreach (var streamExport in streamExports)
                {
                    try
                    {
                        byte[] raw = ReadStreamMedia(streamExport, destToLe2Source);
                        if (raw == null || raw.Length == 0)
                        {
                            warnings.Add($"WwiseStream {streamExport.InstancedFullPath} has no audio data.");
                            continue;
                        }

                        var (offset, size, reused) = afcPacker.AddOrReuse(raw);
                        WriteStreamAfcReference(streamExport, afcPacker.AfcName, offset, size);
                        if (reused) streamsReused++;
                        else streamsPacked++;
                    }
                    catch (Exception e)
                    {
                        warnings.Add($"WwiseStream {streamExport.InstancedFullPath}: {e.Message}");
                    }
                }
            }

            // 3. Remap WwiseEnvironmentSettings reverb names.
            int envsRemapped = RemapEnvironmentSettingsForLE3(dest);

            return new AudioConversionResult(banksConverted, busRemaps, streamsPacked, streamsReused, envsRemapped, warnings);
        }

        private static byte[] ReadStreamMedia(ExportEntry destStreamExport, Dictionary<ExportEntry, ExportEntry> destToLe2Source)
        {
            if (destToLe2Source.TryGetValue(destStreamExport, out var le2Source))
            {
                var srcStream = le2Source.GetBinaryData<WwiseStream>();
                if (srcStream.IsPCCStored)
                    return srcStream.EmbeddedData;

                string sourceAfc = srcStream.GetPathToAFC();
                if (string.IsNullOrEmpty(sourceAfc) && !string.IsNullOrEmpty(srcStream.Filename) && !string.IsNullOrEmpty(le2Source.FileRef.FilePath))
                {
                    string sibling = Path.Combine(Path.GetDirectoryName(le2Source.FileRef.FilePath)!, srcStream.Filename + ".afc");
                    if (File.Exists(sibling))
                        sourceAfc = sibling;
                }
                return srcStream.ReadRaw(sourceAfc);
            }

            var dstStream = destStreamExport.GetBinaryData<WwiseStream>();
            return dstStream.ReadRaw();
        }

        private static void WriteStreamAfcReference(ExportEntry streamExport, string afcName, int offset, int size)
        {
            var props = streamExport.GetProperties();
            props.RemoveNamedProperty("BankName"); // LE2-only property
            props.AddOrReplaceProp(new NameProperty(NameReference.FromInstancedString(afcName), "Filename"));

            var stream = streamExport.GetBinaryData<WwiseStream>();
            stream.Filename = afcName;
            stream.BulkDataFlags = 0x1; // External AFC
            stream.EmbeddedData = null;
            stream.DataOffset = offset;
            stream.DataSize = size;
            streamExport.WritePropertiesAndBinary(props, stream);
        }

        /// <summary>
        /// Writes and deduplicates Wwise WEM media into a single LE3 AFC file across one or more ported packages.
        /// Created lazily on first write so levels with no external streams do not create an empty file.
        /// </summary>
        public sealed class SingleAfcPacker
        {
            private readonly Dictionary<string, (int Offset, int Size)> _payloads = new(StringComparer.Ordinal);
            private bool _initialized;

            public string AfcPath { get; }
            public string AfcName { get; }
            public int ExistingPayloadsReusedOnScan { get; private set; }
            public int WrittenCount { get; private set; }

            public SingleAfcPacker(string afcPath)
            {
                if (string.IsNullOrWhiteSpace(afcPath))
                    throw new ArgumentException("AFC path must not be empty.", nameof(afcPath));
                AfcPath = Path.GetFullPath(afcPath);
                AfcName = Path.GetFileNameWithoutExtension(AfcPath);
            }

            public (int Offset, int Size, bool Reused) AddOrReuse(byte[] wemBytes)
            {
                if (wemBytes == null || wemBytes.Length == 0)
                    throw new InvalidDataException("Empty WwiseStream media.");

                EnsureInitialized();
                string hash = Convert.ToHexString(SHA256.HashData(wemBytes));
                if (_payloads.TryGetValue(hash, out var existing))
                    return (existing.Offset, existing.Size, true);

                string dir = Path.GetDirectoryName(AfcPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                using var file = new FileStream(AfcPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                if (file.Length + wemBytes.Length > int.MaxValue)
                    throw new IOException($"AFC file {Path.GetFileName(AfcPath)} would exceed the 2 GB offset limit.");

                int offset = (int)file.Length;
                file.Position = offset;
                file.Write(wemBytes);
                file.Flush();

                _payloads[hash] = (offset, wemBytes.Length);
                WrittenCount++;
                return (offset, wemBytes.Length, false);
            }

            private void EnsureInitialized()
            {
                if (_initialized) return;
                _initialized = true;
                if (!File.Exists(AfcPath)) return;

                try
                {
                    using var file = File.OpenRead(AfcPath);
                    foreach (var entry in WwiseAfc.Scan(AfcPath))
                    {
                        if (entry.Offset < 0 || entry.Size <= 0 || (long)entry.Offset + entry.Size > file.Length)
                            continue;
                        file.Position = entry.Offset;
                        var buf = new byte[entry.Size];
                        file.ReadExactly(buf);
                        string hash = Convert.ToHexString(SHA256.HashData(buf));
                        if (_payloads.TryAdd(hash, (entry.Offset, entry.Size)))
                            ExistingPayloadsReusedOnScan++;
                    }
                }
                catch
                {
                    // If the existing AFC contains unrecognized padding/blocks, still allow appending cleanly.
                }
            }
        }
    }
}
