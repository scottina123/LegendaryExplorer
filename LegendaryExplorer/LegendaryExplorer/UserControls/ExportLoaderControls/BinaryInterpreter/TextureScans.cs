using System;
using System.Collections.Generic;
using System.IO;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using static LegendaryExplorer.UserControls.ExportLoaderControls.BinaryNodeFactory;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    public partial class BinaryInterpreterWPF
    {
        private BinInterpNode MakeTextureMipNode(EndianReader bin, int mipNumber)
        {
            var mipMapNode = new BinInterpNode
            {
                Header = $"0x{bin.Position:X4} MipMap #{mipNumber}",
                Offset = (int)(bin.Position)
            };

            StorageTypes storageType = (StorageTypes)bin.ReadInt32();
            mipMapNode.Items.Add(new BinInterpNode
            {
                Header = $"0x{bin.Position - 4:X4} Storage Type: {storageType}",
                Offset = (int)(bin.Position - 4)
            });

            var uncompressedSize = bin.ReadInt32();
            mipMapNode.Items.Add(new BinInterpNode
            {
                Header = $"0x{bin.Position - 4:X4} Uncompressed Size: {uncompressedSize}",
                Offset = (int)(bin.Position - 4)
            });

            var compressedSize = bin.ReadInt32();
            mipMapNode.Items.Add(new BinInterpNode
            {
                Header = $"0x{bin.Position - 4:X4} Compressed Size: {compressedSize}",
                Offset = (int)(bin.Position - 4)
            });

            var dataOffset = bin.ReadInt32();
            mipMapNode.Items.Add(new BinInterpNode
            {
                Header = $"0x{bin.Position - 4:X4} Data Offset: 0x{dataOffset:X8}",
                Offset = (int)(bin.Position - 4)
            });

            bool isLocallyStored = ((int)storageType & (int)(StorageFlags.externalFile | StorageFlags.unused)) == 0;
            if (isLocallyStored && compressedSize > 0)
            {
                SafeSkip(bin, compressedSize);
            }
            else if (isLocallyStored && compressedSize < 0)
            {
                throw new EndOfStreamException($"Invalid mip compressed size {compressedSize} at offset 0x{bin.Position:X8}.");
            }

            var mipWidth = bin.ReadInt32();
            mipMapNode.Items.Add(new BinInterpNode
            {
                Header = $"0x{bin.Position - 4:X4} Mip Width: {mipWidth}",
                Offset = (int)(bin.Position - 4),
                Tag = NodeType.StructLeafInt
            });

            var mipHeight = bin.ReadInt32();
            mipMapNode.Items.Add(new BinInterpNode
            {
                Header = $"0x{bin.Position - 4:X4} Mip Height: {mipHeight}",
                Offset = (int)(bin.Position - 4),
                Tag = NodeType.StructLeafInt
            });

            return mipMapNode;
        }

        private void ReadBulkData(EndianReader bin, List<ITreeItem> subnodes, string bulkDataName = null)
        {
            long flagsPos = bin.Position;
            var flags = (EBulkDataFlags)bin.ReadUInt32();
            subnodes.Add(new BinInterpNode(flagsPos, $"BulkDataFlags: {flags}") { Length = 4 });
            subnodes.Add(new BinInterpNode(bin.Position, $"Element Count: {bin.ReadInt32()}") { Length = 4 });
            int bulkSize = 0;
            if (bulkDataName != null)
            {
                subnodes.Add(MakeInt32Node(bin, $"BulkDataSizeOnDisk ({bulkDataName})", out bulkSize));
            }
            else
            {
                subnodes.Add(MakeInt32Node(bin, "BulkDataSizeOnDisk", out bulkSize));
            }
            subnodes.Add(MakeUInt32HexNode(bin, "BulkDataOffsetInFile"));
            bool isInline = (flags & (EBulkDataFlags.BULKDATA_StoreInSeparateFile | EBulkDataFlags.BULKDATA_Unused)) == 0;
            if (isInline && bulkSize != 0)
            {
                SafeSkip(bin, bulkSize);
            }
        }

        private List<ITreeItem> StartTextureBinaryScan(byte[] data, int binarystart)
        {
            var subnodes = new List<ITreeItem>();

            try
            {
                var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
                if (binarystart >= bin.Length)
                    return subnodes; // no binary data

                bin.JumpTo(binarystart);
                if (!Pcc.Game.IsGame3() || (Pcc.FilePath != null && Pcc.FilePath.EndsWith(".upk", StringComparison.OrdinalIgnoreCase)))
                {
                    ReadBulkData(bin, subnodes, "SourceArt");
                }

                if (CurrentLoadedExport != null &&
                    CurrentLoadedExport.ClassName.ToLower() is "texturecube" or "texturerendertarget2d")
                {
                    return subnodes; // No more nodes to parse
                }

                subnodes.Add(MakeInt32Node(bin, "NumMipMaps", out var numMipMaps));
                for (int l = 0; l < numMipMaps; l++)
                {
                    subnodes.Add(MakeTextureMipNode(bin, l));
                }

                if (Pcc.Game != MEGame.UDK)
                {
                    subnodes.Add(MakeInt32Node(bin, "Unknown Int"));
                }
                if (CurrentLoadedExport.FileRef.Game != MEGame.ME1)
                {
                    subnodes.Add(MakeGuidNode(bin, "Texture GUID"));
                }

                if (Pcc.Game == MEGame.UDK)
                {
                    // Extra mips?
                    subnodes.Add(MakeInt32Node(bin, "CachedPVRTCMips", out var extraMips1));
                    for (int l = 0; l < extraMips1; l++)
                    {
                        subnodes.Add(MakeTextureMipNode(bin, l));
                    }
                    subnodes.Add(MakeInt32Node(bin, "CachedFlashMipsMaxResolution"));

                    subnodes.Add(MakeInt32Node(bin, "CachedATITCMips", out var extraMips2));
                    for (int l = 0; l < extraMips2; l++)
                    {
                        subnodes.Add(MakeTextureMipNode(bin, l));
                    }

                    
                    ReadBulkData(bin, subnodes, "CachedFlashMips");

                    subnodes.Add(MakeInt32Node(bin, "CachedETCMips", out var extraMips4));
                    for (int l = 0; l < extraMips4; l++)
                    {
                        subnodes.Add(MakeTextureMipNode(bin, l));
                    }
                }

                if (Pcc.Game == MEGame.ME3 || Pcc.Game.IsLEGame())
                {
                    subnodes.Add(MakeInt32Node(bin, "Unknown Int ME3/LE"));
                }

                if (Pcc.Game >= MEGame.ME3 && CurrentLoadedExport.ClassName == "LightMapTexture2D")
                {
                    subnodes.Add(new BinInterpNode(bin.Position, $"LightMapFlags: {(ELightMapFlags)bin.ReadInt32()}"));
                }
            }
            catch (Exception ex)
            {
                subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
            }
            return subnodes;
        }

        private List<ITreeItem> StartTextureMovieScan(byte[] data, ref int binarystart)
        {
            var subnodes = new List<ITreeItem>();
            try
            {
                var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
                if (binarystart >= bin.Length)
                {
                    return subnodes;
                }
                bin.JumpTo(binarystart);

                if (!Pcc.Game.IsGame3())
                {
                    ReadBulkData(bin, subnodes, "SourceArt");
                }

                int flagPos = (int)bin.Position;
                int flag = bin.ReadInt32();
                subnodes.Add(new BinInterpNode
                {
                    Header = $"{(flagPos - binarystart):X4} Flag (0 = local, 1 = external): {flag}",
                    Offset = flagPos,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });

                int uncompPos = (int)bin.Position;
                int uncompLength = bin.ReadInt32();
                subnodes.Add(new BinInterpNode
                {
                    Header = $"{(uncompPos - binarystart):X4} Uncompressed size: {uncompLength} (0x{uncompLength:X})",
                    Offset = uncompPos,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });

                int compPos = (int)bin.Position;
                int compLength = bin.ReadInt32();
                subnodes.Add(new BinInterpNode
                {
                    // Note: Bik's can't be compressed.
                    Header = $"{(compPos - binarystart):X4} Compressed size: {compLength} (0x{compLength:X})",
                    Offset = compPos,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });

                int offsetPos = (int)bin.Position;
                int offset = bin.ReadInt32();
                subnodes.Add(new BinInterpNode
                {
                    Header = $"{(offsetPos - binarystart):X4} bik offset in file: {offset} (0x{offset:X})",
                    Offset = offsetPos,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });

                bool isExternal = (flag & (int)EBulkDataFlags.BULKDATA_StoreInSeparateFile) != 0;
                if (bin.Position < bin.Length && !isExternal)
                {
                    int pos = (int)bin.Position;
                    subnodes.Add(new BinInterpNode
                    {
                        Header = $"{(pos - binarystart):X4} The rest of the binary is the bik.",
                        Offset = pos,
                        Length = (int)(bin.Length - pos),
                        Tag = NodeType.Unknown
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
                subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
            }
            return subnodes;
        }
    }
}
