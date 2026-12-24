using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using ME3Tweaks.Wwiser.Formats;
using ME3Tweaks.Wwiser.Model;
using ME3Tweaks.Wwiser.Model.Action;
using ME3Tweaks.Wwiser.Model.Action.Specific;
using ME3Tweaks.Wwiser.Model.GlobalSettings;
using ME3Tweaks.Wwiser.Model.Hierarchy;
using ME3Tweaks.Wwiser.Model.Hierarchy.Enums;
using ME3Tweaks.Wwiser.Model.ParameterNode;
using ME3Tweaks.Wwiser.Model.ParameterNode.Positioning;
using ME3Tweaks.Wwiser.Model.RTPC;
using static ME3Tweaks.Wwiser.Model.Hierarchy.Enums.AccumType;
using static ME3Tweaks.Wwiser.Model.Hierarchy.Enums.CurveScaling;
using static ME3Tweaks.Wwiser.Model.Hierarchy.Enums.GroupType;
using static ME3Tweaks.Wwiser.Model.Hierarchy.Enums.PriorityOverrideFlags;
using static ME3Tweaks.Wwiser.Model.Hierarchy.MediaInformation;
using static ME3Tweaks.Wwiser.Model.Hierarchy.RanSeqFlags;
using static ME3Tweaks.Wwiser.Model.ParameterNode.AdvSettingsParams;
using static ME3Tweaks.Wwiser.Model.ParameterNode.AuxParams;
using static ME3Tweaks.Wwiser.Model.ParameterNode.Positioning.PathMode;
using static ME3Tweaks.Wwiser.Model.ParameterNode.Positioning.PositioningChunk;
using static ME3Tweaks.Wwiser.Model.RTPC.RtpcType;
using static ME3Tweaks.Wwiser.Model.State.SyncType;
using LanguageId = ME3Tweaks.Wwiser.Model.LanguageId;
using static LegendaryExplorer.UserControls.ExportLoaderControls.BinaryNodeFactory;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public class WwiseBankScans(IReadOnlyDictionary<uint, ExportEntry> wwiseStreamIdMap = null)
{
    private record WwiseItem(uint Id, string Name, long Position);

    private readonly IReadOnlyDictionary<uint, ExportEntry> WwiseStreamIdMap = wwiseStreamIdMap;

    private Dictionary<uint, WwiseItem> WwiseIdMap = new();

    private List<(BinInterpNodeOffsetReference, uint)> WwiseRefs = new();

    private BinInterpNode MakeWwiseIdNode(EndianReader bin, string refName, string nodeName = "ID")
    {
        var node = MakeUInt32Node(bin, nodeName, out var id);
        var item = new WwiseItem(id, refName, bin.Position - 4);
        WwiseIdMap.TryAdd(id, item);
        return node;
    }

    private BinInterpNode MakeWwiseIdRefNode(EndianReader bin, string name)
    {
        var pos = bin.Position;
        var id = bin.ReadUInt32();
        var node = new BinInterpNodeOffsetReference(pos, $"{name}: {id}") { Length = 4 };
        WwiseRefs.Add((node, id));
        return node;
    }

    private BinInterpNode MakeWwiseUniNode(EndianReader bin, string name)
    {
        long pos = bin.Position;
        var node = new BinInterpNode(pos, $"{name}: ") { Length = 4 };
        if (bin.Length - bin.Position < 4)
        {
            node.Header += "Error reading data. Expected 4 bytes.";
            return node;
        }
        uint value = bin.ReadUInt32();
        if (value > 0x10000000)
        {
            // float
            var f = BitConverter.UInt32BitsToSingle(value);
            node.Header += f.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            // int
            node.Header += value.ToString();
        }
        return node;
    }

    private static Stream PrepareLittleEndianStream(EndianReader bin, int byteWidth)
    {
        if (bin.Endian == Endian.Little || byteWidth <= 1)
        {
            return bin.BaseStream;
        }

        byte[] leBytes = byteWidth switch
        {
            2 => BitConverter.GetBytes(bin.ReadUInt16()),
            4 => BitConverter.GetBytes(bin.ReadUInt32()),
            _ => throw new ArgumentOutOfRangeException(nameof(byteWidth))
        };
        return new MemoryStream(leBytes, false);
    }

    private static HircType ReadHircSmartType(EndianReader bin, uint version)
    {
        int width = version <= 48 ? 4 : 1;
        return HircSmartType.DeserializeStatic(PrepareLittleEndianStream(bin, width), version);
    }

    private static (ActionTypeValue type, ActionFlagsUnk flags) ReadActionType(EndianReader bin, uint version)
    {
        int width = version <= 56 ? 4 : 2;
        return ActionType.DeserializeStatic(PrepareLittleEndianStream(bin, width), version);
    }

    private static StreamType.StreamTypeInner ReadStreamType(EndianReader bin, uint version)
    {
        int width = version <= 89 ? 4 : 1;
        return StreamType.DeserializeStatic(PrepareLittleEndianStream(bin, width), version);
    }

    private static (ParameterId.RtpcParameterId?, ParameterId.ModulatorRtpcParameterId?, byte?) ReadParameterId(EndianReader bin, uint version, bool useModulator, bool isState = false)
    {
        int width = version switch
        {
            >= 72 and <= 126 when isState => 1,
            > 126 when isState => 2,
            <= 89 => 4,
            _ => 1
        };
        return ParameterId.DeserializeStatic(PrepareLittleEndianStream(bin, width), version, useModulator, isState);
    }

    private static BinInterpNode MakeWwiseBankStringUtf8Node(EndianReader bin, string name, uint version)
    {
        if (version > 136)
        {
            long pos = bin.Position;
            var bytes = new List<byte>();
            while (bin.Position < bin.Length)
            {
                byte b = bin.ReadByte();
                if (b == 0)
                {
                    break;
                }
                bytes.Add(b);
            }
            string text = System.Text.Encoding.UTF8.GetString(bytes.ToArray());
            return new BinInterpNode(pos, $"{name}: {text}", NodeType.StructLeafStr) { Length = (int)(bin.Position - pos) };
        }
        return MakeStringUTF8Node(bin, name);
    }

    private BinInterpNode MakeWwiseVarCountNode(EndianReader bin, string name)
    {
        var node = new BinInterpNode(bin.Position, $"{name}: ");
        var pos = bin.Position;

        var value = VarCount.ReadResizingUint(bin.BaseStream);
        node.Length = (int)(bin.Position - pos);
        node.Header += value.ToString();

        return node;
    }

    private static BinInterpNode MakeArrayNodeWwiseVarCount(EndianReader bin, string name, Func<int, BinInterpNode> selector, bool IsExpanded = false,
        BinInterpNode.ArrayPropertyChildAddAlgorithm arrayAddAlgo = BinInterpNode.ArrayPropertyChildAddAlgorithm.None)
    {
        var pos = bin.Position;
        uint count = VarCount.ReadResizingUint(bin.BaseStream);
        int headerLen = (int)(bin.Position - pos);
        if (count > 5097152)
        {
            throw new Exception($"Is this actually a list? {count} seems like an incorrect count");
        }
        return new BinInterpNode(pos, $"{name} ({count})")
        {
            IsExpanded = IsExpanded,
            Items = ReadList((int)count, selector),
            ArrayAddAlgorithm = arrayAddAlgo,
            Length = headerLen
        };
    }

    public List<ITreeItem> Scan_WwiseBank(byte[] data, ExportEntry export)
    {
        var subnodes = new List<ITreeItem>();
        WwiseIdMap.Clear();
        WwiseRefs.Clear();
        var bin = new EndianReader(new MemoryStream(data)) { Endian = export.FileRef.Endian };
        bin.JumpTo(export.propsEnd());

        if (export.Game is MEGame.ME2 or MEGame.LE2)
        {
            subnodes.Add(MakeUInt32Node(bin, "Unk1"));
            subnodes.Add(MakeUInt32Node(bin, "Unk2"));
            if (bin.Skip(-8).ReadInt64() == 0)
            {
                return subnodes;
            }
        }
        subnodes.Add(new BinInterpNode(bin.Position, $"BulkDataFlags: {(BinaryInterpreterWPF.EBulkDataFlags)bin.ReadUInt32()}"));
        subnodes.Add(MakeInt32Node(bin, "Element Count", out int dataSize));
        subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk"));
        subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));

        if (dataSize == 0)
        {
            // Nothing more
            return subnodes;
        }

        uint version = 0;
        bool useFeedback = false;

        while (bin.Length - bin.Position >= 8)
        {
            var start = bin.Position;
            string chunkID = bin.BaseStream.ReadStringLatin1(4); //This is not endian swapped!
            uint size = bin.ReadUInt32();
            long nextChunkPos = start + 8L + size;
            if (nextChunkPos <= start || nextChunkPos > bin.Length)
            {
                subnodes.Add(new BinInterpNode(start, $"Invalid chunk '{chunkID}' size {size} at offset 0x{start:X8} (remaining: {bin.Length - start - 8})."));
                break;
            }
            var chunkNode = new BinInterpNode(start, $"{chunkID}: {size} bytes")
            {
                Length = (int)Math.Min(int.MaxValue, 8L + size)
            };
            subnodes.Add(chunkNode);
            try
            {
                switch (chunkID)
                {
                    case "BKHD":
                        (version, useFeedback) = Scan_WwiseBank_BKHD(chunkNode, bin, nextChunkPos);
                        break;
                    case "DIDX":
                        Scan_WwiseBank_DIDX(chunkNode, bin, (int)Math.Min(int.MaxValue, size));
                        break;
                    case "HIRC":
                        Scan_WwiseBank_HIRC(chunkNode, bin, version, useFeedback);
                        break;
                    case "STID":
                        Scan_WwiseBank_STID(chunkNode, bin);
                        break;
                    case "PLAT":
                        Scan_WwiseBank_PLAT(chunkNode, bin, version);
                        break;
                    case "INIT":
                        Scan_WwiseBank_INIT(chunkNode, bin, version);
                        break;
                    case "STMG":
                        Scan_WwiseBank_STMG(chunkNode, bin, version);
                        break;
                    case "ENVS":
                        Scan_WwiseBank_ENVS(chunkNode, bin, version);
                        break;
                }
            }
            catch (Exception ex)
            {
                chunkNode.Items.Add(new BinInterpNode { Header = $"Error reading chunk '{chunkID}': {ex}" });
            }

            // Just in case we don't parse chunk in full - jump to next chunk
            bin.JumpTo(nextChunkPos);
        }
        
        // At the end of the file, fill in all the reference details
        AddNodeReferences();
        return subnodes;
    }

    public void AddNodeReferences()
    {
        foreach(var (refNode, refId) in WwiseRefs)
        {
            if (WwiseIdMap.TryGetValue(refId, out var item))
            {
                refNode.Header += $" (Ref to {item.Name})";
                refNode.OffsetTarget = (int)item.Position;
            }
            else
            {
                refNode.Header += $" (Ref to unknown)";
            }
        }
        WwiseRefs = new List<(BinInterpNodeOffsetReference, uint)>();
    }

    private (uint, bool) Scan_WwiseBank_BKHD(BinInterpNode root, EndianReader bin, long chunkEnd)
    {
        bool useFeedback = false;
        uint version;
        
        root.Items.Add(MakeUInt32Node(bin, "WwiseVersion", out version));
        root.Items.Add(MakeWwiseIdNode(bin, "SoundBank", "SoundBankId"));

        if (version <= 122)
        {
            root.Items.Add(MakeUInt32EnumNode<LanguageId>(bin, "LanguageID"));
        }
        else
        {
            root.Items.Add(MakeUInt32Node(bin, "LanguageIDStringHash"));
        }

        if (version <= 26)
        {
            root.Items.Add(MakeUInt64Node(bin, "Timestamp"));
        }

        if (version is >= 27 and <= 126)
        {
            root.Items.Add(MakeBoolIntNode(bin, "UseFeedback", out useFeedback));
        }

        if (version > 126)
        {
            root.Items.Add(MakeUInt32EnumNode<AltValues>(bin, "AltValues"));
        }

        if (version > 76)
        {
            root.Items.Add(MakeUInt32Node(bin, "ProjectID"));
        }

        if (version > 141)
        {
            root.Items.Add(MakeUInt32Node(bin, "SoundBankType"));
            root.Items.Add(new BinInterpNode(bin.Position, "BankHash"){ Length = 16 });
            SafeSkip(bin, 16);
        }

        long paddingSize = chunkEnd - bin.Position;
        if (paddingSize > 0)
        {
            root.Items.Add(new BinInterpNode(bin.Position, "Padding") { Length = (int)Math.Min(int.MaxValue, paddingSize) });
        }
        return (version, useFeedback);
    }

    private void Scan_WwiseBank_DIDX(BinInterpNode root, EndianReader bin, int size)
    {
        var count = size / 12;
        root.Header += $", {count} items";
        for (int i = 0; i < count; i++)
        {

            var itemNode = MakeWwiseIdNode(bin, $"Media Idx {i}", i.ToString());
            itemNode.Length = 12;
            bin.Skip(-4);
            itemNode.Items.Add(MakeUInt32Node(bin, "Id"));
            itemNode.Items.Add(MakeUInt32Node(bin, "Offset"));
            itemNode.Items.Add(MakeUInt32Node(bin, "Size"));
            root.Items.Add(itemNode);
        }
    }

    private void Scan_WwiseBank_HIRC(BinInterpNode root, EndianReader bin, uint version, bool useFeedback)
    {
        long countPos = bin.Position;
        int itemCount = bin.ReadInt32();
        bin.JumpTo(countPos);
        root.Items.Add(MakeArrayNode(bin, "Items", i => MakeHIRCNode(i, bin, version, useFeedback), isExpanded: itemCount <= 64));
    }

    public BinInterpNode MakeHIRCNode(int index, EndianReader bin, uint version, bool useFeedback)
    {
        var start = bin.Position;
        var root = new BinInterpNode(bin.Position, $"{index}: ");

        var type = ReadHircSmartType(bin, version);
        var typeLen = (version <= 48) ? 4 : 1;
        root.Items.Add(new BinInterpNode(bin.Position - typeLen, $"Type: {type}") { Length = typeLen });
        
        
        root.Items.Add(MakeUInt32Node(bin, "Size", out var itemSize));
        long fullSize = (long)itemSize + (version <= 48 ? 8L : 5L);
        long nextItemPos = start + fullSize;
        if (fullSize <= 0 || nextItemPos > bin.Length)
        {
            throw new EndOfStreamException($"Invalid HIRC item size {itemSize} at offset 0x{start:X8}.");
        }

        root.Items.Add(MakeWwiseIdNode(bin, type.ToString()));

        root.Header += $"{type}";
        root.Length = (int)Math.Min(int.MaxValue, fullSize);

        switch(type)
        {
            case HircType.State:
                if (version <= 56)
                {
                    root.Items.Add(MakeFloatNode(bin, "Volume"));
                    root.Items.Add(MakeFloatNode(bin, "LFEVolume"));
                    root.Items.Add(MakeFloatNode(bin, "Pitch"));
                    root.Items.Add(MakeFloatNode(bin, "LPF"));
                    if(version <= 52)
                    {
                        root.Items.Add(MakeByteEnumNode<VolumeMeaning>(bin, "VolumeValueMeaning"));
                        root.Items.Add(MakeByteEnumNode<VolumeMeaning>(bin, "LFEValueMeaning"));
                        root.Items.Add(MakeByteEnumNode<VolumeMeaning>(bin, "PitchValueMeaning"));
                        root.Items.Add(MakeByteEnumNode<VolumeMeaning>(bin, "LPFValueMeaning"));
                    }
                }
                else
                {
                    var propBPos = bin.Position;
                    ushort propCount = (version <= 126) ? bin.ReadByte() : bin.ReadUInt16();
                    root.Items.Add(new BinInterpNode(propBPos, $"Prop Count: {propCount}") { Length = (int)(bin.Position - propBPos) });
                    root.Items.Add(MakeArrayNode(propCount, bin, "ParameterIds", i =>
                    {
                        var pidPos = bin.Position;
                        var (paramId, modParamId, customId) = ReadParameterId(bin, version, false, isState: true);
                        var pidLength = (int)(bin.Position - pidPos);
                        if (customId != null)
                        {
                            return new BinInterpNode(pidPos,  $"CustomId: {customId}") { Length = pidLength };
                        }
                        return paramId.HasValue
                            ? new BinInterpNode(pidPos, $"ParameterId: {Enum.GetName(paramId.Value)}")
                                { Length = pidLength }
                            : new BinInterpNode(pidPos, $"ModulatorParameterId: {Enum.GetName(modParamId.Value)}")
                                { Length = pidLength };
                    }, propCount <= 32));
                    root.Items.Add(MakeArrayNode(propCount, bin, "Values", i => MakeFloatNode(bin, $"{i}"), propCount <= 32));
                }

                break;
            case HircType.Sound:
                Scan_HIRC_BankSourceData(root, bin, version);
                Scan_HIRC_NodeBaseParams(root, bin, version, useFeedback);
                if(version <= 56)
                {
                    root.Items.Add(MakeInt16Node(bin, "Loop"));
                    root.Items.Add(MakeInt16Node(bin, "LoopModMin"));
                    root.Items.Add(MakeInt16Node(bin, "LoopModMax"));
                }
                break;
            case HircType.Action:
                var (actionType, actionFlags) = ReadActionType(bin, version);
                root.Header += $" ({actionType.ToString()})";
                var typeLength = version <= 56 ? 4 : 2;
                root.Items.Add(new BinInterpNode(bin.Position - typeLength,
                    $"ActionType: {actionType.ToString()}, Flags: {actionFlags.ToString()}") { Length = typeLength });
                root.Items.Add(MakeWwiseIdRefNode(bin, "Target ID"));
                if (version <= 56)
                {
                    root.Items.Add(MakeInt32Node(bin, "Delay"));
                    root.Items.Add(MakeInt32Node(bin, "DelayModMin"));
                    root.Items.Add(MakeInt32Node(bin, "DelayModMax"));
                    root.Items.Add(MakeUInt32Node(bin, "SubsectionSize"));
                }

                if (version > 65) root.Items.Add(MakeBoolByteNode(bin, "IsBus"));
                if (version > 56) Scan_HIRC_InitialParams(root, bin, version);
                switch (actionType)
                {
                    case ActionTypeValue.Play:
                    case ActionTypeValue.PlayAndContinue:
                    case ActionTypeValue.PlayEventUnknown:
                        if (version <= 56)
                        {
                            root.Items.Add(MakeInt32Node(bin, "TransitionTime"));
                            root.Items.Add(MakeInt32Node(bin, "TransitionTimeModMin"));
                            root.Items.Add(MakeInt32Node(bin, "TransitionTimeModMax"));
                        }
                        root.Items.Add(MakeByteEnumNode<CurveInterpolation>(bin, "CurveInterpolation"));

                        if (version <= 56)
                        {
                            Scan_HIRC_ActionSpecificParams(root, bin, version, actionType);
                            Scan_HIRC_ActionExceptParams(root, bin, version);
                        }
                        root.Items.Add(MakeWwiseIdRefNode(bin, "BankId"));
                        break;
                    case ActionTypeValue.SetState:
                    case ActionTypeValue.SetSwitch:
                        root.Items.Add(MakeWwiseIdRefNode(bin, "GroupId"));
                        root.Items.Add(MakeWwiseIdRefNode(bin, "TargetStateId"));
                        break;
                    case ActionTypeValue.SetRTPC:
                        root.Items.Add(MakeWwiseIdRefNode(bin, "RTPCId"));
                        root.Items.Add(MakeFloatNode(bin, "RTPCValue"));
                        break;
                    case ActionTypeValue.SetFX1:
                    case ActionTypeValue.SetFX2:
                        root.Items.Add(MakeBoolByteNode(bin, "IsAudioDeviceElement"));
                        root.Items.Add(MakeByteNode(bin, "SlotIndex"));
                        root.Items.Add(MakeWwiseIdRefNode(bin, "FXId"));
                        root.Items.Add(MakeBoolByteNode(bin, "IsShared"));
                        Scan_HIRC_ActionExceptParams(root, bin, version);
                        break;
                    case ActionTypeValue.BypassFX1:
                    case ActionTypeValue.BypassFX2:
                    case ActionTypeValue.BypassFX3:
                    case ActionTypeValue.BypassFX4:
                    case ActionTypeValue.BypassFX5:
                    case ActionTypeValue.BypassFX6:
                    case ActionTypeValue.BypassFX7:
                        root.Items.Add(MakeBoolByteNode(bin, "IsBypass"));
                        root.Items.Add(MakeByteNode(bin, "TargetMask"));
                        Scan_HIRC_ActionExceptParams(root, bin, version);
                        break;
                    case ActionTypeValue.Seek:
                        root.Items.Add(MakeBoolByteNode(bin, "IsSeekRelativeToDuration"));
                        root.Items.Add(MakeFloatNode(bin, "SeekValue"));
                        root.Items.Add(MakeFloatNode(bin, "SeekValueModMin"));
                        root.Items.Add(MakeFloatNode(bin, "SeekValueModMax"));
                        root.Items.Add(MakeBoolByteNode(bin, "SnapToNearestMarker"));
                        Scan_HIRC_ActionExceptParams(root, bin, version);
                        break;
                    case ActionTypeValue.UseState1:
                    case ActionTypeValue.UseState2:
                        if (version == 56)
                        {
                            root.Items.Add(MakeInt32Node(bin, "Time"));
                            root.Items.Add(MakeInt32Node(bin, "TimeModMin"));
                            root.Items.Add(MakeInt32Node(bin, "TimeModMax"));
                            root.Items.Add(MakeByteEnumNode<CurveInterpolation>(bin, "CurveInterpolation"));
                            Scan_HIRC_ActionSpecificParams(root, bin, version, actionType);
                            Scan_HIRC_ActionExceptParams(root, bin, version);
                        }
                        break;
                    case ActionTypeValue.Release:
                    case ActionTypeValue.PlayEvent:
                    case ActionTypeValue.Event1:
                    case ActionTypeValue.Event2:
                    case ActionTypeValue.Event3:
                    case ActionTypeValue.Duck:
                    case ActionTypeValue.Break:
                    case ActionTypeValue.Trigger:
                        break;
                    default:
                        if (version <= 56)
                        {
                            root.Items.Add(MakeInt32Node(bin, "TransitionTime"));
                            root.Items.Add(MakeInt32Node(bin, "TransitionTimeModMin"));
                            root.Items.Add(MakeInt32Node(bin, "TransitionTimeModMax"));
                        }
                        root.Items.Add(MakeByteEnumNode<CurveInterpolation>(bin, "CurveInterpolation"));
                        Scan_HIRC_ActionSpecificParams(root, bin, version, actionType);
                        Scan_HIRC_ActionExceptParams(root, bin, version);
                        break;
                }
                break;
            case HircType.Event:
                root.Items.Add(version <= 122
                    ? MakeArrayNode(bin, "Actions", i => MakeWwiseIdRefNode(bin, i.ToString()))
                    : MakeArrayNodeWwiseVarCount(bin, "Actions", i => MakeWwiseIdRefNode(bin, i.ToString())));
                break;
            case HircType.RandomSequenceContainer:
                Scan_HIRC_NodeBaseParams(root, bin, version, useFeedback);
                root.Items.Add(MakeUInt16Node(bin, "LoopCount"));
                if(version > 72)
                {
                    root.Items.Add(MakeUInt16Node(bin, "LoopModMin"));
                    root.Items.Add(MakeUInt16Node(bin, "LoopModMax"));
                }
                root.Items.Add(MakeFloatNode(bin, "TransitionTime"));
                root.Items.Add(MakeFloatNode(bin, "TransitionTimeModMin"));
                root.Items.Add(MakeFloatNode(bin, "TransitionTimeModMax"));
                root.Items.Add(MakeUInt16Node(bin, "AvoidRepeatCount"));
                root.Items.Add(MakeByteEnumNode<TransitionMode>(bin, "TransitionMode"));
                root.Items.Add(MakeByteEnumNode<RandomMode>(bin, "RandomMode"));
                root.Items.Add(MakeByteEnumNode<ContainerMode>(bin, "Mode"));
                if(version <= 89)
                {
                    root.Items.Add(MakeBoolByteNode(bin, "IsUsingWeight"));
                    root.Items.Add(MakeBoolByteNode(bin, "ResetPlaylistAtEachPlay"));
                    root.Items.Add(MakeBoolByteNode(bin, "IsRestartBackwards"));
                    root.Items.Add(MakeBoolByteNode(bin, "IsContinuous"));
                    root.Items.Add(MakeBoolByteNode(bin, "IsGlobal"));
                }
                else root.Items.Add(MakeByteEnumNode<RanSeqInner>(bin, "RandSeqFlags"));
                root.Items.Add(MakeArrayNode(bin, "Children", i => MakeWwiseIdRefNode(bin, $"Child {i}")));
                var playlistArrayFunc = (int i) =>
                {
                    var n = new BinInterpNode(bin.Position, $"Item {i}");
                    n.Items.Add(MakeWwiseIdRefNode(bin, "PlaylistItemId"));
                    n.Items.Add(version <= 56 ? MakeByteNode(bin, "Weight") : MakeInt32Node(bin, "Weight"));
                    return n;
                };
                if (version <= 38)
                {
                    root.Items.Add(MakeArrayNode(bin, "Playlist", playlistArrayFunc));
                }
                else
                {
                    root.Items.Add(MakeArrayNodeInt16Count(bin, "Playlist", playlistArrayFunc));
                }
                break;
            case HircType.SwitchContainer:
                Scan_HIRC_NodeBaseParams(root, bin, version, useFeedback);
                if (version <= 89) root.Items.Add(MakeUInt32EnumNode<GroupTypeInner>(bin, "GroupType"));
                else root.Items.Add(MakeByteEnumNode<GroupTypeInner>(bin, "GroupType"));
                root.Items.Add(MakeWwiseIdRefNode(bin, "GroupId"));
                root.Items.Add(MakeWwiseIdRefNode(bin, "DefaultSwitchId"));
                root.Items.Add(MakeBoolByteNode(bin, "IsContinuousValidation"));
                root.Items.Add(MakeArrayNode(bin, "Children", i => MakeWwiseIdRefNode(bin, $"Child {i}")));
                root.Items.Add(MakeArrayNode(bin, "SwitchGroups", i =>
                {
                    var g = new BinInterpNode(bin.Position, $"Group {i}");
                    g.Items.Add(MakeWwiseIdRefNode(bin, "GroupId"));
                    g.Items.Add(MakeArrayNode(bin, "ItemIDs", j => MakeWwiseIdRefNode(bin, $"Item {j}")));
                    return g;
                }));
                root.Items.Add(MakeArrayNode(bin, "SwitchParams", i =>
                {
                    var p = new BinInterpNode(bin.Position, $"Params {i}");
                    p.Items.Add(MakeWwiseIdRefNode(bin, "ParamId"));
                    if(version <= 89)
                    {
                        p.Items.Add(MakeBoolByteNode(bin, "IsFirstOnly"));
                        p.Items.Add(MakeBoolByteNode(bin, "ContinuePlayback"));
                        p.Items.Add(MakeUInt32EnumNode<OnSwitchMode>(bin, "OnSwitchMode"));
                    }
                    else
                    {
                        var bitVector = bin.ReadByte();
                        var bvValue = ((bitVector & (1 << 0)) == 1 << 0) ? "IsFirstOnly" : "";
                        if (!string.IsNullOrEmpty(bvValue)) bvValue += " ";
                        if ((bitVector & (1 << 1)) == 1 << 1) bvValue += "ContinuePlayback";
                        if (string.IsNullOrEmpty(bvValue)) bvValue = "None";
                        p.Items.Add(new BinInterpNode(bin.Position - 1, $"Flags (BitVector): {bvValue}") { Length = 1 });

                        long modePos = bin.Position;
                        byte onSwitchMode = (byte)(bin.ReadByte() & 0x7);
                        p.Items.Add(new BinInterpNode(modePos, $"OnSwitchMode: {Enum.GetName(typeof(OnSwitchMode), onSwitchMode) ?? "None"}") { Length = 1 });
                    }

                    p.Items.Add(MakeFloatNode(bin, "FadeInTime"));
                    p.Items.Add(MakeFloatNode(bin, "FadeOutTime"));
                    return p;
                }));
                break;
            case HircType.ActorMixer:
                Scan_HIRC_NodeBaseParams(root, bin, version, useFeedback);
                root.Items.Add(MakeArrayNode(bin, "Children", i => MakeWwiseIdRefNode(bin, $"Child {i}"), true));
                break;
            case HircType.LayerContainer:
                Scan_HIRC_NodeBaseParams(root, bin, version, useFeedback);
                root.Items.Add(MakeArrayNode(bin, "Children", i => MakeWwiseIdRefNode(bin, $"Child {i}")));
                root.Items.Add(MakeArrayNode(bin, "Layers", i =>
                {
                    var l = new BinInterpNode(bin.Position, $"Layer {i}");
                    l.Items.Add(MakeWwiseIdNode(bin, "LayerID"));
                    Scan_HIRC_RTPCParameterNodeBase(l, bin, version);
                    l.Items.Add(MakeWwiseIdRefNode(bin, "RtpcID"));
                    if (version > 89)
                    {
                        var rtpcType = bin.ReadByte();
                        if (version <= 140 && rtpcType == 0x02)
                        {
                            rtpcType = 0x04;
                        }
                        l.Items.Add(new BinInterpNode(bin.Position - 1, $"RtpcType: {Enum.GetName((RtpcTypeInner)rtpcType)}") { Length = 1 });
                    }
                    if (version <= 56) l.Items.Add(MakeFloatNode(bin, "CrossfadingRtpcDefaultValue"));
                    l.Items.Add(MakeArrayNode(bin, "AssociatedChildren", j =>
                    {
                        var child = new BinInterpNode(bin.Position, $"Child {j}");
                        child.Items.Add(MakeWwiseIdRefNode(bin, "ChildId"));
                        child.Items.Add(MakeArrayNode(bin, "Curves", k =>
                        {
                            var gItem = new BinInterpNode(bin.Position, "");
                            gItem.Items.Add(MakeFloatNode(bin, "From", out float from));
                            gItem.Items.Add(MakeFloatNode(bin, "To", out float to));
                            gItem.Items.Add(MakeUInt32EnumNode<CurveInterpolation>(bin, "CurveInterpolation"));
                            gItem.Header += $"{k}: {from} to {to}";
                            return gItem;
                        }));
                        return child;
                    }));
                    return l;
                }));
                break;
            case HircType.Attenuation:
                if (version > 136) root.Items.Add(MakeBoolByteNode(bin, "IsHeightSpreadEnabled"));
                root.Items.Add(MakeBoolByteNode(bin, "IsConeEnabled", out var isConeEnabled));
                if (isConeEnabled)
                {
                    root.Items.Add(MakeFloatNode(bin, "InsideDegrees"));
                    root.Items.Add(MakeFloatNode(bin, "OutsideDegrees"));
                    root.Items.Add(MakeFloatNode(bin, "OutsideVolume"));
                    root.Items.Add(MakeFloatNode(bin, "LowPass"));
                    if(version > 89) root.Items.Add(MakeFloatNode(bin, "HighPass"));
                }
                var count = CurveToUse.GetCurveCount(version);
                var curvesToUse = new BinInterpNode(bin.Position, "CurvesToUse") { Length = count };
                for(var i = 0; i < count; i++)
                {
                    curvesToUse.Items.Add(MakeSByteNode(bin, $"{i}"));
                }
                root.Items.Add(curvesToUse);
                root.Items.Add(MakeArrayNodeByteCount(bin, "ConversionTable", i =>
                {
                    var c = new BinInterpNode(bin.Position, $"Item {i}");
                    c.Items.Add(MakeByteEnumNode<CurveScalingInner>(bin, "CurveScaling"));
                    c.Items.Add(MakeArrayNodeInt16Count(bin, $"Graph", k => MakeWwiseGraphItem(bin, k), true));
                    return c;
                }, true));
                Scan_HIRC_RTPCParameterNodeBase(root, bin, version);
                break;
            case HircType.FxShareSet:
            case HircType.FxCustom:
                root.Items.Add(MakeUInt32Node(bin, "PluginID"));
                root.Items.Add(MakeUInt32Node(bin, "PluginParametersSize", out var paramLength));
                root.Items.Add(new BinInterpNode(bin.Position, "PluginParameters") { Length = (int)Math.Min(int.MaxValue, paramLength) });
                SafeSkip(bin, paramLength);
                
                root.Items.Add(MakeArrayNodeByteCount(bin, "Media", i =>
                {
                    var item = new BinInterpNode(bin.Position, i.ToString());
                    item.Items.Add(MakeByteNode(bin, "Index"));
                    item.Items.Add(MakeWwiseIdRefNode(bin, "SourceID"));
                    return item;
                }));
                
                Scan_HIRC_RTPCParameterNodeBase(root, bin, version);
                
                if (version is >= 123 and <= 126) root.Items.Add(MakeUInt16Node(bin, "Unk1"));
                
                if (version > 126) Scan_HIRC_State(root, bin, version);
                
                if (version > 90) root.Items.Add(MakeArrayNodeInt16Count(bin, "RTPCInitValues", i =>
                {
                    var item = new BinInterpNode(bin.Position, i.ToString());
                    item.Items.Add(version <= 122 ? MakeUInt32Node(bin, "ParameterID") : MakeWwiseVarCountNode(bin, "ParameterID"));
                    if (version > 126) item.Items.Add(MakeByteNode(bin, "RTPCAccum"));
                    item.Items.Add(MakeFloatNode(bin, "InitValue"));
                    return item;
                }));
                break;
        }

        // Just in case we don't parse item in full - jump to next item
        bin.JumpTo(nextItemPos);
        return root;
    }

    private BinInterpNode MakeWwiseGraphItem(EndianReader bin, int k)
    {
        var gItem = new BinInterpNode(bin.Position, $"Graph Item {k}");
        gItem.Items.Add(MakeFloatNode(bin, "From"));
        gItem.Items.Add(MakeFloatNode(bin, "To"));
        gItem.Items.Add(MakeUInt32EnumNode<CurveInterpolation>(bin, "CurveInterpolation"));
        return gItem;
    }

    private void Scan_HIRC_ActionExceptParams(BinInterpNode root, EndianReader bin, uint version)
    {
        Func<int, BinInterpNode> itemSelector = i =>
        {
            var item = MakeWwiseIdRefNode(bin, $"{i}: ID");
            if (version > 65)
            {
                item.Items.Add(MakeBoolByteNode(bin, "IsBus"));
            }
            return item;
        };
        root.Items.Add(version <= 122
            ? MakeArrayNode(bin, "Exceptions", itemSelector)
            : MakeArrayNodeWwiseVarCount(bin, "Exceptions", itemSelector));
    }

    private void Scan_HIRC_ActionSpecificParams(BinInterpNode root, EndianReader bin, uint version, ActionTypeValue actionType)
    {
        switch (actionType)
        {
            case ActionTypeValue.Stop:
            case ActionTypeValue.Pause:
            case ActionTypeValue.Resume:
                if (version <= 56)
                {
                    root.Items.Add(MakeBoolIntNode(bin, "IsMaster"));
                    root.Items.Add(MakeReverseBoolIntNode(bin, "IncludePendingResume"));
                    root.Items.Add(MakeReverseBoolIntNode(bin, "ApplyToStateTransitions"));
                    root.Items.Add(MakeReverseBoolIntNode(bin, "ApplyToDynamicSequence"));
                }
                else
                {
                    root.Items.Add(MakeByteEnumNode<ActiveFlags.ActiveFlagsInner>(bin, "ActiveFlags"));
                }

                break;
                
            case ActionTypeValue.SetHPF1:
            case ActionTypeValue.SetHPF2:
                if(version <= 56) root.Items.Add(MakeUInt32EnumNode<SmartValueMeaning.ValueMeaning>(bin, "ValueMeaning"));
                else root.Items.Add(MakeByteEnumNode<SmartValueMeaning.ValueMeaning>(bin, "ValueMeaning"));
                root.Items.Add(MakeFloatNode(bin, "RandomizerModifier"));
                root.Items.Add(MakeFloatNode(bin, "RandomizerModifierMin"));
                root.Items.Add(MakeFloatNode(bin, "RandomizerModifierMax"));
                break;
            case ActionTypeValue.SetGameParameter1:
            case ActionTypeValue.SetGameParameter2:
                if(version > 89) root.Items.Add(MakeBoolByteNode(bin, "BypassTransition"));
                if(version <= 56) root.Items.Add(MakeUInt32EnumNode<SmartValueMeaning.ValueMeaning>(bin, "ValueMeaning"));
                else root.Items.Add(MakeByteEnumNode<SmartValueMeaning.ValueMeaning>(bin, "ValueMeaning"));
                root.Items.Add(MakeFloatNode(bin, "RandomizerModifier"));
                root.Items.Add(MakeFloatNode(bin, "RandomizerModifierMin"));
                root.Items.Add(MakeFloatNode(bin, "RandomizerModifierMax"));
                break;
            case ActionTypeValue.ResetPlaylist:
                break;
            default:
                if (actionType is >= ActionTypeValue.SetPitch1 and <= ActionTypeValue.SetLPF2)
                {
                    // same as SetHPF - I just don't want to write out all the cases.
                    if (version <= 56) root.Items.Add(MakeUInt32EnumNode<SmartValueMeaning.ValueMeaning>(bin, "ValueMeaning"));
                    else root.Items.Add(MakeByteEnumNode<SmartValueMeaning.ValueMeaning>(bin, "ValueMeaning"));
                    root.Items.Add(MakeFloatNode(bin, "RandomizerModifier"));
                    root.Items.Add(MakeFloatNode(bin, "RandomizerModifierMin"));
                    root.Items.Add(MakeFloatNode(bin, "RandomizerModifierMax"));
                }
                else if (version <= 56)
                {
                    root.Items.Add(new BinInterpNode(bin.Position, $"Unk") { Length = 0x10 });
                    SafeSkip(bin, 0x10);
                }

                break;
        }
    }

    private void Scan_HIRC_BankSourceData(BinInterpNode root, EndianReader bin, uint version)
    {
        root.Items.Add(MakeUInt32Node(bin, "PluginID", out var pluginId));
        var pluginType = pluginId & 0x0F;

        var streamTypeNode = new BinInterpNode(bin.Position, "");
        var streamType = ReadStreamType(bin, version);
        streamTypeNode.Header += $"StreamType: {streamType}";
        streamTypeNode.Length = version <= 89 ? 4 : 1;
        root.Items.Add(streamTypeNode);

        if(version <= 46)
        {
            root.Items.Add(MakeUInt32Node(bin, "SampleRate"));
            root.Items.Add(MakeUInt32Node(bin, "FormatBits"));
        }

        uint sourceId = bin.ReadUInt32();
        bin.Skip(-4);
        root.Items.Add(MakeUInt32Node(bin, "SourceID"));
        if (WwiseStreamIdMap != null && WwiseStreamIdMap.TryGetValue(sourceId, out ExportEntry referencedStream))
        {
            BinaryInterpreterWPF.AttachWwiseStreamReference(root, referencedStream, includeStreamPathInHeader: true);
        }
        if (version <= 88)
        {
            if (version <= 86)
            {
                root.Items.Add(MakeUInt32Node(bin, "FileID"));
            }
            if (streamType != StreamType.StreamTypeInner.Streaming)
            {
                if (version <= 86)
                {
                    root.Items.Add(MakeUInt32Node(bin, "FileOffset"));
                }
                root.Items.Add(MakeUInt32Node(bin, "InMemoryMediaSize"));
            }
        }
        else
        {
            root.Items.Add(MakeUInt32Node(bin, "InMemoryMediaSize"));
        }

        var flags = (MediaInformationFlags)bin.ReadByte();
        if (version <= 112 && flags.HasFlag(MediaInformationFlags.Prefetch))
        {
            // On <= 112, HasSource is bit 1. To deserialize, replace prefetch with HasSource
            flags |= MediaInformationFlags.HasSource;
            flags &= ~MediaInformationFlags.Prefetch;
        }
        root.Items.Add(new BinInterpNode(bin.Position - 1, $"MediaInformationFlags: {flags}") { Length = 1 });

        if (pluginType == 2 || (pluginType == 5 && version <= 126))
        {
            root.Items.Add(MakeUInt32Node(bin, "PluginParametersSize", out var paramLength));
            if (paramLength > 0)
            {
                root.Items.Add(new BinInterpNode(bin.Position, "PluginParameters") { Length = (int)Math.Min(int.MaxValue, paramLength) });
                SafeSkip(bin, paramLength);
            }
        }
    }

    private void Scan_HIRC_NodeBaseParams(BinInterpNode root, EndianReader bin, uint version, bool useFeedback)
    {
        root.Items.Add(MakeBoolByteNode(bin, "IsOverrideParentFX"));
        root.Items.Add(MakeByteNode(bin, "FXCount", out var fxCount));
        if (fxCount > 0)
        {
            root.Items.Add(MakeByteNode(bin, "BitsFXBypass"));
            var fxList = new BinInterpNode(bin.Position, "Effects");
            root.Items.Add(fxList);
            for (var i = 0; i < fxCount; i++)
            {
                var fx = MakeByteNode(bin, $"({i})");
                fxList.Items.Add(fx);
                fx.Items.Add(MakeWwiseIdRefNode(bin, "FX"));
                if (version is >= 49 and <= 145)
                {
                    fx.Items.Add(MakeBoolByteNode(bin, "IsShareSet"));
                }
                fx.Items.Add(MakeBoolByteNode(bin, "IsRendered"));

                if (version <= 48)
                {
                    var pLength = bin.ReadUInt32();
                    fx.Items.Add(new BinInterpNode(bin.Position - 4, "FXParameters") { Length = (int)Math.Min(int.MaxValue, pLength + 4L) });
                    SafeSkip(bin, pLength);
                }
            }
        }


        if (version is >= 90 and <= 145)
        {
            root.Items.Add(MakeBoolByteNode(bin, "OverrideAttachmentParams"));
        }
        root.Items.Add(MakeWwiseIdRefNode(bin, "OverrideBusId"));
        root.Items.Add(MakeWwiseIdRefNode(bin, "DirectParentId"));

        if(version <= 56)
        {
            root.Items.Add(MakeByteNode(bin, "Priority"));
        }

        var pfPos = bin.Position;
        PriorityFlagsInner priorityFlags = 0;
        if (version <= 89)
        {
            var overrideParent = bin.ReadByte();
            if (overrideParent is 1) priorityFlags |= PriorityFlagsInner.PriorityOverrideParent;

            var applyDistFactor = bin.ReadByte();
            if (applyDistFactor is 1) priorityFlags |= PriorityFlagsInner.PriorityApplyDistFactor;
        }
        else
        {
            priorityFlags = (PriorityFlagsInner)bin.ReadByte();
        }
        root.Items.Add(new BinInterpNode(pfPos, $"PriorityFlags: {priorityFlags}") { Length = (version <= 89 ? 2 : 1) });

        if (version <= 56) root.Items.Add(MakeSByteNode(bin, "DistOffset"));

        Scan_HIRC_InitialParams(root, bin, version);
        if(version <= 52) root.Items.Add(MakeWwiseIdRefNode(bin, "StateGroupId"));
        Scan_HIRC_Positioning(root, bin, version);
        if (version > 65) Scan_HIRC_AuxParams(root, bin, version);
        Scan_HIRC_AdvSettingsParams(root, bin, version);
        Scan_HIRC_State(root, bin, version);
        Scan_HIRC_RTPCParameterNodeBase(root, bin, version);
        if(version < 126 && useFeedback) Scan_HIRC_FeedbackInfo(root, bin);
    }

    private void Scan_HIRC_InitialParams(BinInterpNode root, EndianReader bin, uint version)
    {
        var ipNode = new BinInterpNode(bin.Position, "InitialParameters");
        root.Items.Add(ipNode);
        if(version <= 56)
        {
            ipNode.Items.Add(MakeFloatNode(bin, "Volume"));
            ipNode.Items.Add(MakeFloatNode(bin, "VolumeMin"));
            ipNode.Items.Add(MakeFloatNode(bin, "VolumeMax"));
            ipNode.Items.Add(MakeFloatNode(bin, "LFE"));
            ipNode.Items.Add(MakeFloatNode(bin, "LFEMin"));
            ipNode.Items.Add(MakeFloatNode(bin, "LFEMax"));
            ipNode.Items.Add(MakeFloatNode(bin, "Pitch"));
            ipNode.Items.Add(MakeFloatNode(bin, "PitchMin"));
            ipNode.Items.Add(MakeFloatNode(bin, "PitchMax"));
            ipNode.Items.Add(MakeFloatNode(bin, "LPF"));
            ipNode.Items.Add(MakeFloatNode(bin, "LPFMin"));
            ipNode.Items.Add(MakeFloatNode(bin, "LPFMax"));
        }
        else
        {
            ipNode.IsExpanded = true;
            ipNode.Items.Add(MakeByteNode(bin, "ParamsLength", out var paramLength));

            if(paramLength > 0)
            {
                var parameters = new BinInterpNode(bin.Position, "ParameterIds");
                ipNode.Items.Add(parameters);
                var paramIds = new List<PropId>();
                for (int i = 0; i < paramLength; i++)
                {
                    var (propId, _) = SmartPropId.DeserializeStatic(bin.BaseStream, false, version);
                    paramIds.Add(propId);
                    parameters.Items.Add(new BinInterpNode(bin.Position - 1, $"({i}) {propId}") { Length = 1 });
                }
                var paramVals = new BinInterpNode(bin.Position, "ParameterValues");
                ipNode.Items.Add(paramVals);
                for (int i = 0; i < paramLength; i++)
                {
                    if (paramIds[i] is PropId.AttachedPluginFXID or PropId.AttenuationID)
                    {
                        paramVals.Items.Add(MakeWwiseIdRefNode(bin, $"({i})"));
                    }
                    else
                    {
                        paramVals.Items.Add(MakeWwiseUniNode(bin, $"({i})"));
                    }
                }
            }
            
            ipNode.Items.Add(MakeByteNode(bin, "RangesLength", out var rangeLength));

            if(rangeLength > 0)
            {
                var ranges = new BinInterpNode(bin.Position, "RangeIds");
                ipNode.Items.Add(ranges);
                for (int i = 0; i < rangeLength; i++)
                {
                    var (propId, _) = SmartPropId.DeserializeStatic(bin.BaseStream, false, version);
                    ranges.Items.Add(new BinInterpNode(bin.Position - 1, $"({i}) {propId}") { Length = 1 });
                }

                var rangeVals = new BinInterpNode(bin.Position, "RangeValues");
                ipNode.Items.Add(rangeVals);

                for (int i = 0; i < rangeLength; i++)
                {
                    rangeVals.Items.Add(MakeWwiseUniNode(bin, $"{i} Low"));
                    rangeVals.Items.Add(MakeWwiseUniNode(bin, $"{i} High"));
                }
            }
        }
    }

    private void Scan_HIRC_Positioning(BinInterpNode root, EndianReader bin, uint version)
    {
        var pNode = new BinInterpNode(bin.Position, "Positioning");

        var initial = bin.ReadByte();
        bin.Skip(-1);

        var bits = (PositioningFlags)initial;
        if (version is > 112 and <= 122 && bits.HasFlag(PositioningFlags.Unknown2D2))
        {
            bits |= PositioningFlags.Is3DPositioningAvailable;
            bits &= ~PositioningFlags.Unknown2D2;
        }
        var panningType = (SpeakerPanningType)((initial >> 2) & 0b11);
        var positionType = (PositionType3D)((initial >> 5) & 0b11);


        var initialNode = MakeByteEnumNode<PositioningFlags>(bin, "PositioningFlags");
        initialNode.Items.Add(new BinInterpNode(bin.Position - 1, $"SpeakerPanningType (Bit field): {panningType}") { Length = 1 });
        initialNode.Items.Add(new BinInterpNode(bin.Position - 1, $"PositionType3D (Bit field): {positionType}") { Length = 1 });
        pNode.Items.Add(initialNode);

        // booleans derived from a bunch of this chunk. determines it's own serialization based on these bool values!
        var hasPositioning = bits.HasFlag(PositioningFlags.PositioningInfoOverrideParent);
        // Type == 1 OR Type == 2 and Type != 1
        var hasAutomation = version > 129 && 
                                (positionType.HasFlag(PositionType3D.EmitterWithAutomation) ||
                                (positionType.HasFlag(PositionType3D.ListenerWithAutomation) && !positionType.HasFlag(PositionType3D.EmitterWithAutomation)));
        
        var has3dPositioning = version > 129 
                                ? bits.HasFlag(PositioningFlags.HasListenerRelativeRouting) 
                                : bits.HasFlag(PositioningFlags.Is3DPositioningAvailable);

        bool has2dPositioning = false;
        bool hasDynamic = false;

        if (hasPositioning)
        {
            if(version <= 56)
            {
                pNode.Items.Add(MakeInt32Node(bin, "CenterPct"));
                pNode.Items.Add(MakeFloatNode(bin, "PanRL"));
                pNode.Items.Add(MakeFloatNode(bin, "PanFR"));
            }

            if (version <= 72)
            {
                pNode.Items.Add(MakeBoolByteNode(bin, "Has3DPositioning", out has3dPositioning));
                if (!has3dPositioning)
                {
                    pNode.Items.Add(MakeBoolByteNode(bin, "IsPannerEnabled"));
                }
            }
            else if (version <= 89)
            {
                pNode.Items.Add(MakeBoolByteNode(bin, "Has2DPositioning", out has2dPositioning));
                pNode.Items.Add(MakeBoolByteNode(bin, "Has3DPositioning", out has3dPositioning));
                if (has2dPositioning)
                {
                    pNode.Items.Add(MakeBoolByteNode(bin, "IsPannerEnabled"));
                }
            }
            
        }

        if (has3dPositioning)
        {
            if(version <= 89)
            {
                pNode.Items.Add(MakeUInt32EnumNode<PositioningType>(bin, "PositioningType"));
                bin.Skip(-4);
                var type = (PositioningType)bin.ReadUInt32();

                (hasAutomation, hasDynamic) = SpatializationHelpers.GetBoolFlagsFromType(type, hasAutomation, version);
            }
            else
            {
                var mode = SpatializationHelpers.GetModeFromByte(bin.ReadByte(), version);
                pNode.Items.Add(new BinInterpNode(bin.Position - 1, $"SpatializationMode: {mode}") { Length = 1});
                hasAutomation = SpatializationHelpers.GetHasAutomationFromMode(mode, hasAutomation, version);
            }

            if (version <= 129) pNode.Items.Add(MakeWwiseIdRefNode(bin, "AttenuationId"));
            if (version <= 89) pNode.Items.Add(MakeBoolByteNode(bin, "IsSpatialized"));
            if(hasDynamic) pNode.Items.Add(MakeBoolByteNode(bin, "UnkBool"));
            
            if(hasAutomation)
            {
                Scan_HIRC_Automation(pNode, bin, version);
            }
        }

        root.Items.Add(pNode);
    }

    private void Scan_HIRC_Automation(BinInterpNode root, EndianReader bin, uint version)
    {
        var aNode = new BinInterpNode(bin.Position, "Automation");

        if (version <= 89)
        {
            aNode.Items.Add(MakeUInt32EnumNode<PathModeInner>(bin, "PathModeInner"));
            aNode.Items.Add(MakeBoolByteNode(bin, "IsLooping"));
        }
        else aNode.Items.Add(MakeByteEnumNode<PathModeInner>(bin, "PathModeInner"));

        aNode.Items.Add(MakeInt32Node(bin, "TransitionTime"));
        if (version is >= 37 and <= 89) aNode.Items.Add(MakeBoolByteNode(bin, "FollowOrientation"));

        aNode.Items.Add(MakeArrayNode(bin, "Vertices", (i) =>
        {
            var vert = new BinInterpNode(bin.Position, $"Vertex {i}");
            vert.Items.Add(MakeFloatNode(bin, "X"));
            vert.Items.Add(MakeFloatNode(bin, "Y"));
            vert.Items.Add(MakeFloatNode(bin, "Z"));
            vert.Items.Add(MakeFloatNode(bin, "Duration"));
            return vert;
        }));

        int pathListCount = bin.ReadInt32();
        bin.Skip(-4);
        aNode.Items.Add(MakeArrayNode(bin, "PathList", (i) => {
            var path = new BinInterpNode(bin.Position, $"Path Item {i}");
            path.Items.Add(MakeUInt32Node(bin, "VerticesOffset"));
            path.Items.Add(MakeUInt32Node(bin, "VerticesCount"));
            return path;
        }));

        if (version > 36 && pathListCount >= 0)
        {
            aNode.Items.Add(MakeArrayNode(pathListCount, bin, "AutomationParams", i =>
            {
                var param = new BinInterpNode(bin.Position, $"Path Item {i}");
                param.Items.Add(MakeFloatNode(bin, "XRange"));
                param.Items.Add(MakeFloatNode(bin, "YRange"));
                if (version > 89) param.Items.Add(MakeFloatNode(bin, "ZRange"));
                return param;
            }));
        }

        root.Items.Add(aNode);
    }

    private void Scan_HIRC_AuxParams(BinInterpNode root, EndianReader bin, uint version)
    {
        var aNode = new BinInterpNode(bin.Position, "AuxParams");

        bool hasAux;

        if(version <= 89)
        {
            aNode.Items.Add(MakeBoolByteNode(bin, "OverrideGameAuxSends"));
            aNode.Items.Add(MakeBoolByteNode(bin, "UseGameAuxSends"));
            aNode.Items.Add(MakeBoolByteNode(bin, "OverrideUserAuxSends"));
            aNode.Items.Add(MakeBoolByteNode(bin, "HasAux", out hasAux));
        }
        else
        {
            var flags = (AuxFlags)bin.ReadByte();
            bin.Skip(-1);
            aNode.Items.Add(MakeByteEnumNode<AuxFlags>(bin, "AuxFlags"));
            if (version is 122 or > 135 && flags.HasFlag(AuxFlags.OverrideReflections)) // not sure how relevant this is - copied from Wwiser.NET
            {
                flags |= AuxFlags.HasAux;
            }
            hasAux = flags.HasFlag(AuxFlags.HasAux);
        }

        if(hasAux)
        {
            for (var i = 0; i < 4; i++)
            {
                aNode.Items.Add(MakeWwiseIdRefNode(bin, $"AuxFlags[{i}]"));
            }
        }

        if(version > 134)
        {
            aNode.Items.Add(MakeWwiseIdRefNode(bin, "ReflectionsAuxBus"));
        }

        root.Items.Add(aNode);
    }

    private void Scan_HIRC_AdvSettingsParams(BinInterpNode root, EndianReader bin, uint version)
    {
        var aNode = new BinInterpNode(bin.Position, "AdvancedSettingsParams");

        if (version > 89)
        {
            aNode.Items.Add(MakeByteEnumNode<AdvFlags>(bin, "AdvFlags"));
        }

        aNode.Items.Add(MakeByteEnumNode<VirtualQueueBehavior>(bin, "VirtualQueueBehavior"));

        if (version <= 89)
        {
            aNode.Items.Add(MakeBoolByteNode(bin, "KillNewest"));
            if (version > 53) aNode.Items.Add(MakeBoolByteNode(bin, "UseVirtualBehavior"));
        }

        aNode.Items.Add(MakeUInt16Node(bin, "MaxNumInstance"));

        if (version is <= 89 and > 53) aNode.Items.Add(MakeBoolByteNode(bin, "IsGlobalLimit"));
        aNode.Items.Add(MakeByteEnumNode<BelowThresholdBehavior>(bin, "BelowThresholdBehavior"));

        if (version <= 89)
        {
            aNode.Items.Add(MakeBoolByteNode(bin, "IsMaxNumInstOverrideParent"));
            aNode.Items.Add(MakeBoolByteNode(bin, "IsVVoicesOptOverrideParent"));
            if (version > 72)
            {
                aNode.Items.Add(MakeBoolByteNode(bin, "OverrideHdrEnvelope"));
                aNode.Items.Add(MakeBoolByteNode(bin, "OverrideAnalysis"));
                aNode.Items.Add(MakeBoolByteNode(bin, "NormalizeLoudness"));
                aNode.Items.Add(MakeBoolByteNode(bin, "EnableEnvelope"));
            }
        }
        else
        {
            aNode.Items.Add(MakeByteEnumNode<AdvOverrides>(bin, "AdvOverrides"));
        }
        root.Items.Add(aNode);
    }

    private void Scan_HIRC_State(BinInterpNode root, EndianReader bin, uint version)
    {
        var sNode = new BinInterpNode(bin.Position, "State");

        if(version <= 52)
        {
            ReadStateGroup(sNode);
        }
        else
        {
            if (version > 125)
            {
                sNode.Items.Add(MakeArrayNodeWwiseVarCount(bin, "StateProperties", i =>
                {
                    var item = new BinInterpNode(bin.Position, i.ToString());

                    item.Items.Add(MakeWwiseVarCountNode(bin, "PropertyId"));
                    var accumType = (AccumTypeInner)bin.ReadByte();
                    if (version <= 125) accumType += 1;
                    item.Items.Add(new BinInterpNode(bin.Position - 1, $"AccumType: {Enum.GetName(accumType)}"));
                    if (version > 126) item.Items.Add(MakeBoolByteNode(bin, "InDb"));
                    
                    return item;
                }));
            }

            var arrayFunc = new Func<int, BinInterpNode>(i =>
            {
                var item = new BinInterpNode(bin.Position, i.ToString());

                item.Items.Add(MakeWwiseIdRefNode(bin, "StateGroup"));
                ReadStateGroup(item);

                return item;
            });

            sNode.Items.Add(version > 122
                ? MakeArrayNodeWwiseVarCount(bin, "StateGroups", arrayFunc)
                : MakeArrayNode(bin, "StateGroups", arrayFunc));
        }

        root.Items.Add(sNode);
        return;

        void ReadStateGroup(BinInterpNode grp)
        {
            grp.Items.Add(MakeByteEnumNode<SyncTypeInner>(bin, "SyncType"));
            var countPos = bin.Position;
            var stateCount = ReadStateCount();
            var length = (int)(bin.Position - countPos);
            grp.Items.Add(new BinInterpNode(countPos, $"StateCount: {stateCount}") { Length = length });
            if (stateCount > 5097152)
            {
                throw new Exception($"Is this actually a list? {stateCount} seems like an incorrect count");
            }
            var states = new BinInterpNode(bin.Position, "States") { IsExpanded = stateCount <= 32 };
            for (var i = 0; i < stateCount; i++)
            {
                var state = new BinInterpNode(bin.Position, $"{i}");
                state.Items.Add(MakeWwiseIdRefNode(bin, "StateId"));
                if (version <= 52) state.Items.Add(MakeBoolByteNode(bin, "IsCustom"));
                if (version <= 145) state.Items.Add(MakeWwiseIdRefNode(bin, "StateInstanceId"));

                // bunch of stuff goes right here except its only higher wwise versions! score!
                states.Items.Add(state);
            }
            grp.Items.Add(states);
        }

        uint ReadStateCount()
        {
            return version switch
            {
                > 122 => VarCount.ReadResizingUint(bin.BaseStream),
                > 36 => bin.ReadUInt16(),
                _ => bin.ReadUInt32()
            };
        }
    }

    private void Scan_HIRC_RTPCParameterNodeBase(BinInterpNode root, EndianReader bin, uint version)
    {
        root.Items.Add(MakeArrayNodeInt16Count(bin, "RTPCs", i =>
        {
            var rtpc = new BinInterpNode(bin.Position, $"RTPC {i}");

            if (version <= 48)
            {
                rtpc.Items.Add(MakeWwiseIdRefNode(bin, "PluginId"));
                rtpc.Items.Add(MakeBoolByteNode(bin, "IsRendered"));
            }
            rtpc.Items.Add(MakeWwiseIdRefNode(bin, "RTPCId"));

            if (version > 89)
            {
                var rtpcType = bin.ReadByte();
                if (version <= 140 && rtpcType == 0x02) rtpcType = 0x04;
                rtpc.Items.Add(new BinInterpNode(bin.Position - 1, $"RTPCType: {Enum.GetName((RtpcTypeInner)rtpcType)}") { Length = 1 });
                var accumType = (AccumTypeInner)bin.ReadByte();
                if (version <= 125) accumType += 1;
                rtpc.Items.Add(new BinInterpNode(bin.Position - 1, $"AccumType: {Enum.GetName(accumType)}"));
            }
            
            var pidPos = bin.Position;
            var (paramId, modParamId, customId) = ReadParameterId(bin, version, false); // TODO: use modulator not handles on high versions!
            var pidLength = (int)(bin.Position - pidPos);
            if (customId != null)
            {
                rtpc.Items.Add(new BinInterpNode(pidPos,  $"CustomId: {customId}") { Length = pidLength });
            }
            else
            {
                rtpc.Items.Add(paramId.HasValue
                    ? new BinInterpNode(pidPos, $"ParameterId: {Enum.GetName(paramId.Value)}")
                        { Length = pidLength }
                    : new BinInterpNode(pidPos, $"ModulatorParameterId: {Enum.GetName(modParamId.Value)}")
                        { Length = pidLength });
            }

            rtpc.Items.Add(MakeWwiseIdRefNode(bin, "RtpcCurveId"));
            rtpc.Items.Add(MakeByteEnumNode<CurveScalingInner>(bin, "CurveScaling"));
            rtpc.Items.Add(MakeArrayNodeInt16Count(bin, "Graph", j =>
            {
                var gItem = new BinInterpNode(bin.Position, $"Graph Item {j}");
                gItem.Items.Add(MakeFloatNode(bin, "From"));
                gItem.Items.Add(MakeFloatNode(bin, "To"));
                gItem.Items.Add(MakeUInt32EnumNode<CurveInterpolation>(bin, "CurveInterpolation"));
                return gItem;
            }));

            return rtpc;
        }));
    }

    private void Scan_HIRC_FeedbackInfo(BinInterpNode root, EndianReader bin)
    {
        root.Items.Add(MakeWwiseIdRefNode(bin, "BusId"));
        bin.Skip(-4);
        if(bin.ReadUInt32() != 0)
        {
            root.Items.Add(MakeFloatNode(bin, "FeedbackVolume"));
            root.Items.Add(MakeFloatNode(bin, "FeedbackModifierMin"));
            root.Items.Add(MakeFloatNode(bin, "FeedbackModifierMax"));
            root.Items.Add(MakeFloatNode(bin, "FeedbackLPF"));
            root.Items.Add(MakeFloatNode(bin, "FeedbackLPFModifierMin"));
            root.Items.Add(MakeFloatNode(bin, "FeedbackLPFModifierMax"));
        }
    }

    private void Scan_WwiseBank_STID(BinInterpNode root, EndianReader bin)
    {
        root.Items.Add(MakeUInt32EnumNode<AKBKStringType>(bin, "StringType"));
        root.Items.Add(MakeArrayNode(bin, "BankHashHeaders", i =>
        {
            var bhhRoot = new BinInterpNode(bin.Position, $"{i}");
            bhhRoot.Items.Add(MakeWwiseIdRefNode(bin, "Id"));
            var stringPos = bin.Position;
            var stringLength = bin.ReadByte();
            var stringVal = bin.ReadStringASCII(stringLength);
            var fileName = new BinInterpNode(stringPos, $"FileName: {stringVal}") { Length = stringLength + 1 };
            bhhRoot.Header += $": {stringVal}";
            bhhRoot.Items.Add(fileName);
            bhhRoot.Length = 4 + 1 + stringLength;
            return bhhRoot;
        }));
    }

    private void Scan_WwiseBank_PLAT(BinInterpNode root, EndianReader bin, uint version)
    {
        root.Items.Add(MakeWwiseBankStringUtf8Node(bin, "CustomPlatformName", version));
    }

    private void Scan_WwiseBank_INIT(BinInterpNode root, EndianReader bin, uint version)
    {
        root.Items.Add(MakeArrayNode(bin, "Plugins", i =>
        {
            var plugin = new BinInterpNode(bin.Position, $"{i}");
            // TODO: This is a pretty complex enum. 2 enums && together
            plugin.Items.Add(MakeUInt32Node(bin, "PluginID"));
            plugin.Items.Add(MakeWwiseBankStringUtf8Node(bin, "DLLName", version));
            return plugin;
        }));
    }

    private void Scan_WwiseBank_STMG(BinInterpNode root, EndianReader bin, uint version)
    {
        if (version > 140) root.Items.Add(MakeInt16Node(bin, "FilterBehavior"));
        root.Items.Add(MakeFloatNode(bin, "VolumeThreshold"));
        if (version > 53) root.Items.Add(MakeUInt16Node(bin, "MaxNumVoicesLimitInternal"));
        if (version > 126) root.Items.Add(MakeUInt16Node(bin, "MaxNumDangerousVirtVoicesLimitInternal"));
        
        root.Items.Add(MakeArrayNode(bin, "StateGroups", i =>
        {
            var sg = new BinInterpNode(bin.Position, $"Group {i}");
            sg.Items.Add(MakeWwiseIdNode(bin, "StateId"));
            sg.Items.Add(MakeUInt32Node(bin, "DefaultTransitionTime"));
            if(version <= 52) sg.Items.Add(MakeArrayNode(bin, "CustomStates", j =>
            {
                var stateNode = MakeWwiseIdRefNode(bin, "StateId");
                var node = MakeHIRCNode(j, bin, version, false);
                node.Items.Insert(0, stateNode);
                return node;
            }));
            sg.Items.Add(MakeArrayNode(bin, "StateTransitions", j =>
            {
                var st = new BinInterpNode(bin.Position, $"{j}");
                st.Items.Add(MakeWwiseIdRefNode(bin, "FromStateId"));
                st.Items.Add(MakeWwiseIdRefNode(bin, "ToStateId"));
                st.Items.Add(MakeUInt32Node(bin, "TransitionTime"));
                return st;
            }));
                
            return sg;
        }));
        
        root.Items.Add(MakeArrayNode(bin, "SwitchGroups", i =>
        {
            var sg = new BinInterpNode(bin.Position, $"Group {i}");
            sg.Items.Add(MakeWwiseIdNode(bin, "GroupId"));
            sg.Items.Add(MakeWwiseIdRefNode(bin, "RtpcId?"));
            if (version > 89)
            {
                var rtpcType = bin.ReadByte();
                if (version <= 140 && rtpcType == 0x02)
                {
                    rtpcType = 0x04;
                }
                sg.Items.Add(new BinInterpNode(bin.Position - 1, $"RtpcType: {Enum.GetName((RtpcTypeInner)rtpcType)}") { Length = 1 });
            }
            sg.Items.Add(MakeArrayNode(bin, "Graph", j => MakeWwiseGraphItem(bin, j)));
            return sg;
        }));
        
        if (version > 38) root.Items.Add(MakeArrayNode(bin, "Params", i =>
        {
            var p = new BinInterpNode(bin.Position, $"Param {i}");
            p.Items.Add(MakeWwiseIdRefNode(bin, "RtpcParamId"));
            p.Items.Add(MakeFloatNode(bin, "Value"));
            if (version > 89)
            {
                p.Items.Add(MakeUInt32EnumNode<TransitionRampingType>(bin, "RampingType"));
                p.Items.Add(MakeFloatNode(bin, "RampUp"));
                p.Items.Add(MakeFloatNode(bin, "RampDown"));
                p.Items.Add(MakeByteEnumNode<BuiltInParam>(bin, "BuiltInParam"));
            }
            return p;
        }));

        if (version > 118) root.Items.Add(MakeArrayNode(bin, "AcousticTextures", i =>
        {
            var at = new BinInterpNode(bin.Position, $"Acoustic Texture {i}");
            at.Items.Add(MakeWwiseIdNode(bin, "AcousticTexture"));
            if (version <= 122)
            {
                foreach (var p in (string[])["cbSize", "AbsorptionOffset", "AbsorptionLow", "AbsorptionMidLow", "AbsorptionMidHigh", "AbsorptionHigh"])
                {
                    at.Items.Add(MakeUInt16Node(bin, p));
                }
                for (int f = 0; f < 10; f++)
                {
                    at.Items.Add(MakeFloatNode(bin, $"UnkFloat[{f}]"));
                }
            }
            else
            {
                foreach (var p in (string[])["AbsorptionOffset", "AbsorptionLow", "AbsorptionMidLow", "AbsorptionMidHigh", "AbsorptionHigh", "Scattering"])
                {
                    at.Items.Add(MakeFloatNode(bin, p));
                }
            }
            return at;
        }));
    }

    private void Scan_WwiseBank_ENVS(BinInterpNode root, EndianReader bin, uint version)
    {
        var x = version >= 152 ? 4 : 2;
        var y = version >= 112 ? 3 : 2;
        string[] xLabels = ["Obs", "Occ", "Diff", "Trans"];
        string[] yLabels = ["Volume", "LPF", "HPF"];
        
        for(var i = 0; i < x; i++)
        {
            for(var j = 0; j < y; j++)
            {
                var curve = new BinInterpNode(bin.Position, $"Curve {xLabels[i]}[{yLabels[j]}]");
                ScanCurve(curve);
                curve.Length = (int)bin.Position - curve.Offset;
                root.Items.Add(curve);
            }
        }
        
        void ScanCurve(BinInterpNode parent)
        {
            parent.Items.Add(MakeBoolByteNode(bin, "CurveEnabled"));
            parent.Items.Add(MakeByteEnumNode<CurveScalingInner>(bin, "CurveScaling"));
            parent.Items.Add(MakeArrayNodeInt16Count(bin, "Graph", j =>
            {
                var gItem = new BinInterpNode(bin.Position, $"Graph Item {j}");
                gItem.Items.Add(MakeFloatNode(bin, "From"));
                gItem.Items.Add(MakeFloatNode(bin, "To"));
                gItem.Items.Add(MakeUInt32EnumNode<CurveInterpolation>(bin, "CurveInterpolation"));
                return gItem;
            }));
        }
    }
}
