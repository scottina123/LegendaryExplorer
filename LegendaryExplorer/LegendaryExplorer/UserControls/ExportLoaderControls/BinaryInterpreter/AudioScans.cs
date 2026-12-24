using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Sound.ISACT;
using LegendaryExplorerCore.Unreal;
using static LegendaryExplorer.UserControls.ExportLoaderControls.BinaryNodeFactory;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class BinaryInterpreterWPF
{
    private List<ITreeItem> ReadISACTPair(byte[] data, ref int binarystart, int pairStart, int maxLength = -1)
    {
        int offset = pairStart;
        var subnodes = new List<ITreeItem>();
        if (offset < 0 || offset > data.Length - sizeof(int))
        {
            return subnodes;
        }

        // ISB Offset
        var isbOffset = EndianReader.ToInt32(data, offset, CurrentLoadedExport.FileRef.Endian);
        var node = new BinInterpNode
        {
            Header = $"0x{offset:X5} ISB file offset: 0x{isbOffset:X8} (0x{((long)isbOffset + pairStart):X8} in binary)",
            Offset = offset,
            Length = 4,
            Tag = NodeType.StructLeafInt
        };
        subnodes.Add(node);

        int sliceLength = maxLength > 0 ? Math.Min(maxLength, data.Length - offset) : data.Length - offset;
        if (sliceLength <= 4)
        {
            return subnodes;
        }

        // Offset is not incremented here as this method reads paired data which includes the offset
        var isactBankPair = ISACTHelper.GetPairedBanks(data.AsSpan(offset, sliceLength).ToArray());
        if (isactBankPair.ICBBank is not null)
        {
            subnodes.Add(MakeISACTBankNode(isactBankPair.ICBBank, offset));
        }
        if (isactBankPair.ISBBank is not null)
        {
            subnodes.Add(MakeISACTBankNode(isactBankPair.ISBBank, offset));
        }

        return subnodes;
    }

    private ITreeItem MakeISACTBankNode(ISACTBank iSBBank, int binOffset)
    {
        BinInterpNode bin = new BinInterpNode(iSBBank.BankRIFFPosition + binOffset, $"{iSBBank.BankType} Bank") { IsExpanded = true };
        foreach (var bc in iSBBank.BankChunks)
        {
            MakeISACTBankChunkNode(bin, bc, binOffset);
        }

        return bin;
    }

    private void MakeISACTBankChunkNode(BinInterpNode parent, BankChunk bc, int binOffset)
    {
        if (bc is NameOnlyBankChunk)
        {
            parent.Items.Add(new BinInterpNode(bc.ChunkDataStartOffset - 4 + binOffset, bc.ToChunkDisplay()));
        }
        else if (bc is ISACTListBankChunk lbc)
        {
            var lParent = new BinInterpNode(bc.ChunkDataStartOffset - 8 + binOffset, bc.ToChunkDisplay());
            parent.Items.Add(lParent);
            foreach (var sc in lbc.SubChunks)
            {
                MakeISACTBankChunkNode(lParent, sc, binOffset);
            }
        }
        else
        {
            parent.Items.Add(new BinInterpNode(bc.ChunkDataStartOffset - 8 + binOffset, bc.ToChunkDisplay()));
        }
    }

    private List<ITreeItem> StartSoundCueScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(data) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binarystart);

            subnodes.Add(MakeArrayNode(bin, "EditorData", i => new BinInterpNode(bin.Position, $"{i}")
            {
                IsExpanded = true,
                Items =
                {
                    MakeEntryNode(bin, "SoundNode", Pcc),
                    MakeInt32Node(bin, "NodePosX"),
                    MakeInt32Node(bin, "NodePosY")
                }
            }, true));
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> Scan_WwiseStream(byte[] data)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = Pcc.Endian };
            bin.JumpTo(CurrentLoadedExport.propsEnd());

            if (Pcc.Game is MEGame.ME2 or MEGame.LE2)
            {
                subnodes.Add(MakeUInt32Node(bin, "Unk1"));
                subnodes.Add(MakeUInt32Node(bin, "Unk2"));
                if (Pcc.Game == MEGame.ME2 && Pcc.Platform != MEPackage.GamePlatform.PS3)
                {
                    if (bin.Skip(-8).ReadInt64() == 0)
                    {
                        return subnodes;
                    }
                    subnodes.Add(MakeGuidNode(bin, "UnkGuid"));
                    subnodes.Add(MakeUInt32Node(bin, "Unk3"));
                    subnodes.Add(MakeUInt32Node(bin, "Unk4"));
                }
            }
            subnodes.Add(new BinInterpNode(bin.Position, $"BulkDataFlags: {(EBulkDataFlags)bin.ReadUInt32()}"));
            subnodes.Add(MakeInt32Node(bin, "Element Count", out int dataSize));
            subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk"));
            subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));
            if (CurrentLoadedExport.GetProperty<NameProperty>("Filename") is null)
            {
                subnodes.Add(new BinInterpNode(bin.Position, "Embedded sound data. Use Soundplorer to modify this data.")
                {
                    Length = dataSize
                });
                subnodes.Add(new BinInterpNode
                {
                    Header = "The stream offset to this data will be automatically updated when this file is saved.",
                    Tag = NodeType.Unknown
                });
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> Scan_WwiseEvent(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            // Is this right for LE3?
            var endian = CurrentLoadedExport.FileRef.Endian;
            if (CurrentLoadedExport.FileRef.Game.IsGame3() || CurrentLoadedExport.FileRef.Platform == MEPackage.GamePlatform.PS3)
            {
                int count = EndianReader.ToInt32(data, binarystart, endian);
                subnodes.Add(new BinInterpNode { Header = $"0x{binarystart:X4} Count: {count}", Offset = binarystart, Length = 4 });
                binarystart += 4; //+ int
                for (int i = 0; i < count; i++)
                {
                    string nodeText = $"0x{binarystart:X4} ";
                    int val = EndianReader.ToInt32(data, binarystart, endian);
                    string name = val.ToString();
                    ExportEntry referencedStream = null;
                    var entry = Pcc.GetEntry(val);
                    if (entry is ExportEntry exp)
                    {
                        nodeText += $"{i}: {name} {exp.InstancedFullPath} ({exp.ClassName})";
                        if (exp.ClassName == "WwiseStream")
                        {
                            referencedStream = exp;
                        }
                    }
                    else if (entry is ImportEntry imp)
                    {
                        nodeText += $"{i}: {name} {imp.InstancedFullPath} ({imp.ClassName})";
                    }
                    else
                    {
                        nodeText += $"{i}: {name} Null";
                    }

                    var referenceNode = new BinInterpNode
                    {
                        Header = nodeText,
                        Tag = NodeType.StructLeafObject,
                        Offset = binarystart,
                        Length = 4
                    };
                    AttachWwiseStreamReference(referenceNode, referencedStream);
                    subnodes.Add(referenceNode);
                    binarystart += 4;
                }
            }
            else if (CurrentLoadedExport.FileRef.Game == MEGame.ME2 && CurrentLoadedExport.FileRef.Platform != MEPackage.GamePlatform.PS3)
            {
                uint wwiseEventId = EndianReader.ToUInt32(data, binarystart, endian);
                subnodes.Add(new BinInterpNode
                {
                    Header = $"0x{binarystart:X4} WwiseEventID: {wwiseEventId} (0x{wwiseEventId:X8})",
                    Tag = NodeType.Unknown,
                    Offset = binarystart,
                    Length = 4
                });
                binarystart += 4;

                int count = EndianReader.ToInt32(data, binarystart, endian);
                var Streams = new BinInterpNode
                {
                    Header = $"0x{binarystart:X4} Link Count: {count}",
                    Offset = binarystart,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                binarystart += 4;
                subnodes.Add(Streams); //Are these variables properly named?

                for (int s = 0; s < count; s++)
                {
                    int bankcount = EndianReader.ToInt32(data, binarystart, endian);
                    subnodes.Add(new BinInterpNode
                    {
                        Header = $"0x{binarystart:X4} BankCount: {bankcount}",
                        Tag = NodeType.StructLeafInt,
                        Offset = binarystart,
                        Length = 4
                    });
                    binarystart += 4;
                    for (int b = 0; b < bankcount; b++)
                    {
                        int bank = EndianReader.ToInt32(data, binarystart, endian);
                        subnodes.Add(new BinInterpNode
                        {
                            Header = $"0x{binarystart:X4} WwiseBank: {bank} {CurrentLoadedExport.FileRef.GetEntryString(bank)}",
                            Tag = NodeType.StructLeafObject,
                            Offset = binarystart,
                            Length = 4
                        });
                        binarystart += 4;
                    }

                    int streamcount = EndianReader.ToInt32(data, binarystart, endian);
                    subnodes.Add(new BinInterpNode
                    {
                        Header = $"0x{binarystart:X4} StreamCount: {streamcount}",
                        Tag = NodeType.StructLeafInt,
                        Offset = binarystart,
                        Length = 4
                    });
                    binarystart += 4;
                    for (int w = 0; w < streamcount; w++)
                    {
                        int wwstream = EndianReader.ToInt32(data, binarystart, endian);
                        var streamNode = new BinInterpNode
                        {
                            Header = $"0x{binarystart:X4} WwiseStream: {wwstream} {CurrentLoadedExport.FileRef.GetEntryString(wwstream)}",
                            Tag = NodeType.StructLeafObject,
                            Offset = binarystart,
                            Length = 4
                        };
                        AttachWwiseStreamReference(streamNode, CurrentLoadedExport.FileRef.GetEntry(wwstream) as ExportEntry);
                        subnodes.Add(streamNode);
                        binarystart += 4;
                    }
                }
            }
            else if (CurrentLoadedExport.Game == MEGame.LE2)
            {
                uint eventId = EndianReader.ToUInt32(data, binarystart, endian);
                subnodes.Add(new BinInterpNode { Header = $"0x{binarystart:X4} EventID: {eventId} (0x{eventId:X8})", Offset = binarystart, Length = 4 });
            }
            else
            {
                subnodes.Add(new BinInterpNode($"{CurrentLoadedExport.Game} is not supported for this scan."));
                return subnodes;
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartSoundNodeWaveScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(data) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            int count;
            if (Pcc.Game.IsLEGame() || CurrentLoadedExport.FileRef.Platform == MEPackage.GamePlatform.PS3)
            {
                subnodes.Add(new BinInterpNode(bin.Position, $"Unknown int 1: {bin.ReadInt32()}"));
                subnodes.Add(new BinInterpNode(bin.Position, $"Unknown int 2: {bin.ReadInt32()}"));
            }

            static int GetInlineBulkSize(EBulkDataFlags flags, int sizeOnDisk) =>
                (flags & (EBulkDataFlags.BULKDATA_StoreInSeparateFile | EBulkDataFlags.BULKDATA_Unused)) != 0 ? 0 : sizeOnDisk;

            EBulkDataFlags flags = (EBulkDataFlags)bin.ReadUInt32();
            subnodes.Add(new BinInterpNode(bin.Position - 4, $"BulkDataFlags: {flags}") { Length = 4 });
            subnodes.Add(new BinInterpNode(bin.Position, $"Element Count: {count = bin.ReadInt32()}") { Length = 4 });

            subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk", out int sizeOnDisk));
            subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));
            int inlineRawSize = GetInlineBulkSize(flags, sizeOnDisk);
            var rawDataNode = new BinInterpNode(bin.Position, inlineRawSize > 0 ? "RawData (Embedded Non-Streaming Audio)" : "RawData (None, Streaming Audio)") { Length = Math.Max(0, inlineRawSize), IsExpanded = true };
            subnodes.Add(rawDataNode);

            if (inlineRawSize > 0)
            {
                if (Pcc.Game.IsGame1() && (flags & EBulkDataFlags.BULKDATA_SerializeCompressed) == 0)
                {
                    rawDataNode.Items.AddRange(ReadISACTPair(data, ref binarystart, (int)bin.Position, inlineRawSize));
                }
                SafeSkip(bin, inlineRawSize);
            }

            if (Pcc.Game.IsLEGame())
            {
                subnodes.Add(new BinInterpNode(bin.Position, $"Unknown int 3: {bin.ReadInt32()}") { Length = 4 });
            }
            flags = (EBulkDataFlags)bin.ReadUInt32();
            subnodes.Add(new BinInterpNode(bin.Position - 4, $"BulkDataFlags: {flags}") { Length = 4 });
            subnodes.Add(new BinInterpNode(bin.Position, $"Element Count: {count = bin.ReadInt32()}") { Length = 4 });
            subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk", out sizeOnDisk));
            subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));
            int inlinePcSize = GetInlineBulkSize(flags, sizeOnDisk);
            subnodes.Add(new BinInterpNode(bin.Position, "CompressedPCData") { Length = Math.Max(0, inlinePcSize) });
            if (inlinePcSize > 0) SafeSkip(bin, inlinePcSize);

            flags = (EBulkDataFlags)bin.ReadUInt32();
            subnodes.Add(new BinInterpNode(bin.Position - 4, $"BulkDataFlags: {flags}") { Length = 4 });
            subnodes.Add(new BinInterpNode(bin.Position, $"Element Count: {count = bin.ReadInt32()}") { Length = 4 });
            subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk", out sizeOnDisk));
            subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));
            int inlineXboxSize = GetInlineBulkSize(flags, sizeOnDisk);
            subnodes.Add(new BinInterpNode(bin.Position, "CompressedXbox360Data") { Length = Math.Max(0, inlineXboxSize) });
            if (inlineXboxSize > 0) SafeSkip(bin, inlineXboxSize);

            flags = (EBulkDataFlags)bin.ReadUInt32();
            subnodes.Add(new BinInterpNode(bin.Position - 4, $"BulkDataFlags: {flags}") { Length = 4 });
            subnodes.Add(new BinInterpNode(bin.Position, $"Element Count: {count = bin.ReadInt32()}") { Length = 4 });
            subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk", out sizeOnDisk));
            subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));
            int inlinePs3Size = GetInlineBulkSize(flags, sizeOnDisk);
            subnodes.Add(new BinInterpNode(bin.Position, "CompressedPS3Data") { Length = Math.Max(0, inlinePs3Size) });
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioSoundNodeWaveStreamingDataScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            int offset = binarystart;
            if (offset < 0 || offset > data.Length - sizeof(int))
            {
                return subnodes;
            }

            // Size of the entire data to follow
            int numBytesOfStreamingData = EndianReader.ToInt32(data, offset, CurrentLoadedExport.FileRef.Endian);
            subnodes.Add(new BinInterpNode
            {
                Header = $"0x{offset:X5} Streaming Data Size: {numBytesOfStreamingData}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            });
            offset += 4;

            if (numBytesOfStreamingData > 0)
            {
                subnodes.AddRange(ReadISACTPair(data, ref binarystart, offset, numBytesOfStreamingData));
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }
}
