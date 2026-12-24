using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorer.Tools.TlkManagerNS;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.Classes;
using static LegendaryExplorer.UserControls.ExportLoaderControls.BinaryNodeFactory;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class BinaryInterpreterWPF
{
    private List<ITreeItem> StartBioPawnScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            int count;
            subnodes.Add(new BinInterpNode(bin.Position, $"AnimationMap? ({count = bin.ReadInt32()})")
            {
                Items = ReadList(count, i =>
                {
                    var name = bin.ReadNameReference(Pcc);
                    return MakeEntryNode(bin, name.Instanced, Pcc);
                })
            });

            binarystart = (int)bin.Position;
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }

    private List<ITreeItem> StartSFXMorphFaceFrontEndDataSourceScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            subnodes.Add(MakeArrayNode(bin, "DefaultSettingsNames", i => new BinInterpNode(bin.Position, $"{i}")
            {
                IsExpanded = true,
                Items =
                {
                    MakeStringNode(bin, "Name", Pcc.Game),
                    MakeInt32Node(bin, "Index")
                }
            }, true));

            binarystart = (int)bin.Position;
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }

    private List<ITreeItem> StartBioCreatureSoundSetScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            subnodes.Add(MakeArrayNode(bin, "UnkToCueMap?", i => new BinInterpNode(bin.Position, $"{i}")
            {
                IsExpanded = true,
                Items =
                {
                    MakeByteNode(bin, "Unknown byte"),
                    MakeInt32Node(bin, "index into m_aAllCues?")
                }
            }, true));

            binarystart = (int)bin.Position;
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }

    private static (string Text, int NewOffset) ReadBioUnrealString(byte[] data, int offset, Endian endian, string emptyLabel)
    {
        if (offset < 0 || offset > data.Length - sizeof(int))
        {
            throw new EndOfStreamException($"Unexpected end of stream reading string length at offset 0x{offset:X8}.");
        }
        int strLen = EndianReader.ToInt32(data, offset, endian);
        int contentStart = offset + 4;
        if (strLen == 0)
        {
            return (emptyLabel, contentStart);
        }
        if (strLen < 0)
        {
            if (strLen == int.MinValue)
            {
                throw new InvalidDataException($"Invalid Unicode string length {strLen} at offset 0x{offset:X8}.");
            }
            long byteLen = -(long)strLen * 2;
            if (byteLen > data.Length - contentStart)
            {
                throw new EndOfStreamException($"Unicode string length {byteLen} exceeds remaining data at offset 0x{offset:X8}.");
            }
            using var ms = new MemoryStream(data, contentStart, (int)byteLen, false);
            return (ms.ReadStringUnicodeNull((int)byteLen), contentStart + (int)byteLen);
        }
        else
        {
            if (strLen > data.Length - contentStart)
            {
                throw new EndOfStreamException($"Latin-1 string length {strLen} exceeds remaining data at offset 0x{offset:X8}.");
            }
            using var ms = new MemoryStream(data, contentStart, strLen, false);
            return (ms.ReadStringLatin1Null(strLen), contentStart + strLen);
        }
    }

    private List<ITreeItem> StartBioTlkFileSetScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var endian = CurrentLoadedExport.FileRef.Endian;
            int offset = binarystart;
            if (data.Length > binarystart)
            {
                int count = EndianReader.ToInt32(data, offset, endian);
                subnodes.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X4} Count: {count}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                for (int i = 0; i < count; i++)
                {
                    int langRef = EndianReader.ToInt32(data, offset, endian);
                    int langTlkCount = EndianReader.ToInt32(data, offset + 8, endian);
                    var languageNode = new BinInterpNode
                    {
                        Header = $"0x{offset:X4} {CurrentLoadedExport.FileRef.GetNameEntry(langRef)} - {langTlkCount} entries",
                        Offset = offset,
                        Length = 8,
                        Tag = NodeType.StructLeafName,
                        IsExpanded = true
                    };
                    subnodes.Add(languageNode);
                    offset += 12;

                    for (int k = 0; k < langTlkCount; k++)
                    {
                        int tlkIndex = EndianReader.ToInt32(data, offset, endian); //-1 in reader
                        languageNode.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X4} TLK #{k} export: {tlkIndex} {CurrentLoadedExport.FileRef.GetEntryString(tlkIndex)}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafObject
                        });
                        offset += 4;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioStateEventMapScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var endian = CurrentLoadedExport.FileRef.Endian;
            int offset = binarystart;

            int eCount = EndianReader.ToInt32(data, offset, endian);
            var EventCountNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} State Event Count: {eCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(EventCountNode);

            for (int e = 0; e < eCount; e++) //EVENTS
            {
                int iEventID = EndianReader.ToInt32(data, offset, endian);  //EVENT ID
                var EventIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} [{e}] State Transition ID: {iEventID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                EventCountNode.Items.Add(EventIDs);

                int EventMapInstVer = EndianReader.ToInt32(data, offset, endian); //Event Instance Version
                EventIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Instance Version: {EventMapInstVer} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int nTransitions = EndianReader.ToInt32(data, offset, endian); //Count of State Events
                var TransitionsIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Transitions: {nTransitions} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                EventIDs.Items.Add(TransitionsIDs);

                for (int t = 0; t < nTransitions; t++) //TRANSITIONS
                {
                    int transTYPE = EndianReader.ToInt32(data, offset, endian); //Get TYPE
                    if (transTYPE == 0)  // TYPE 0 = BOOL STATE EVENT
                    {
                        int tPlotID = EndianReader.ToInt32(data, offset + 8, endian);  //Get Plot
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Transition on Bool {tPlotID}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        tPlotID = EndianReader.ToInt32(data, offset, endian);  //Plot
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Plot ID: {tPlotID} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tNewValue = EndianReader.ToInt32(data, offset, endian);  //NewValue
                        bool bNewValue = tNewValue == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} New Value: {tNewValue}  {bNewValue} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tUseParam = EndianReader.ToInt32(data, offset, endian);  //Use Parameter bool
                        bool bUseParam = tUseParam == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Use parameter: {tUseParam}  {bUseParam} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;
                    }
                    else if (transTYPE == 1) //TYPE 1 = CONSEQUENCE
                    {
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Consequence",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tConsequenceParam = EndianReader.ToInt32(data, offset, endian);  //Consequence parameter
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Consequence Parameter: {tConsequenceParam} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;
                    }
                    else if (transTYPE == 2)  // TYPE 2 = FLOAT TRANSITION
                    {
                        int tPlotID = EndianReader.ToInt32(data, offset + (Pcc.Game.IsGame2() ? 12 : 8), endian);  //Get Plot
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} transition on Float {tPlotID}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        if (Pcc.Game.IsGame2())
                        {
                            int tIncrement = EndianReader.ToInt32(data, offset, endian);  //Increment bool
                            bool bIncrement = tIncrement == 1;
                            nTransition.Items.Add(new BinInterpNode
                            {
                                Header = $"0x{offset:X5} Increment value: {tIncrement}  {bIncrement} ",
                                Offset = offset,
                                Length = 4,
                                Tag = NodeType.StructLeafInt
                            });
                            offset += 4;
                        }

                        tPlotID = EndianReader.ToInt32(data, offset, endian);  //Plot
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Plot ID: {tPlotID} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        float tNewValue = EndianReader.ToSingle(data, offset, endian);  //NewValue
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} New Value: {tNewValue} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafFloat
                        });
                        offset += 4;

                        int tUseParam = EndianReader.ToInt32(data, offset, endian);  //Use Parameter bool
                        bool bUseParam = tUseParam == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Use parameter: {tUseParam}  {bUseParam} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        if (!Pcc.Game.IsGame2())
                        {
                            int tIncrement = EndianReader.ToInt32(data, offset, endian);  //Increment bool
                            bool bIncrement = tIncrement == 1;
                            nTransition.Items.Add(new BinInterpNode
                            {
                                Header = $"0x{offset:X5} Increment value: {tIncrement}  {bIncrement} ",
                                Offset = offset,
                                Length = 4,
                                Tag = NodeType.StructLeafInt
                            });
                            offset += 4;
                        }
                    }
                    else if (transTYPE == 3)  // TYPE 3 = FUNCTION
                    {
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Function",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int PackageName = EndianReader.ToInt32(data, offset, endian);  //Package name
                        int PackageIdx = EndianReader.ToInt32(data, offset + 4, endian);  //Package name idx
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Package Name: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(PackageName), PackageIdx).Instanced}",
                            Offset = offset,
                            Length = 8,
                            Tag = NodeType.StructLeafName
                        });
                        offset += 8;

                        int ClassName = EndianReader.ToInt32(data, offset, endian);  //Class name
                        int ClassIdx = EndianReader.ToInt32(data, offset + 4, endian);  //Class name idx
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Class Name: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(ClassName), ClassIdx).Instanced}",
                            Offset = offset,
                            Length = 8,
                            Tag = NodeType.StructLeafName
                        });
                        offset += 8;

                        int FunctionName = EndianReader.ToInt32(data, offset, endian);  //Function name
                        int FunctionIdx = EndianReader.ToInt32(data, offset + 4, endian);  //Function name idx
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Function Name: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(FunctionName), FunctionIdx).Instanced}",
                            Offset = offset,
                            Length = 8,
                            Tag = NodeType.StructLeafName
                        });
                        offset += 8;

                        int Parameter = EndianReader.ToInt32(data, offset, endian);  //Parameter
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Parameter: {Parameter} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;
                    }
                    else if (transTYPE == 4)  // TYPE 4 = INT TRANSITION
                    {
                        int tPlotID = EndianReader.ToInt32(data, offset + 8, endian);  //Get Plot
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} transition on INT {tPlotID}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        tPlotID = EndianReader.ToInt32(data, offset, endian);  //Plot
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Plot ID: {tPlotID} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tNewValue = EndianReader.ToInt32(data, offset, endian);  //NewValue
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} New Value: {tNewValue} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tUseParam = EndianReader.ToInt32(data, offset, endian);  //Use Parameter bool
                        bool bUseParam = tUseParam == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Use parameter: {tUseParam}  {bUseParam} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tIncrement = EndianReader.ToInt32(data, offset, endian);  //Increment bool
                        bool bIncrement = tIncrement == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Increment value: {tIncrement}  {bIncrement} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;
                    }
                    else if (transTYPE == 5)  // TYPE 5 = LOCAL BOOL
                    {
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Local Bool",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 36;
                        TransitionsIDs.Items.Add(nTransition);
                    }
                    else if (transTYPE == 6)  // TYPE 6 = LOCAL FLOAT
                    {
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Local Float",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 36;
                        TransitionsIDs.Items.Add(nTransition);
                    }
                    else if (transTYPE == 7)  // TYPE 7 = LOCAL INT
                    {
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Local Int",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int ObjectTagName = EndianReader.ToInt32(data, offset, endian);  //ObjectTag
                        int ObjectTagIdx = EndianReader.ToInt32(data, offset + 4, endian);
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Object Tag: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(ObjectTagName), ObjectTagIdx).Instanced}",
                            Offset = offset,
                            Length = 8,
                            Tag = NodeType.StructLeafName
                        });
                        offset += 8;

                        int FunctionName = EndianReader.ToInt32(data, offset, endian);  //FunctionName
                        int FunctionIdx = EndianReader.ToInt32(data, offset + 4, endian);
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Function Name: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(FunctionName), FunctionIdx).Instanced}",
                            Offset = offset,
                            Length = 8,
                            Tag = NodeType.StructLeafName
                        });
                        offset += 8;

                        int tObjectType = EndianReader.ToInt32(data, offset, endian);  //ObjectType
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Object Type: {tObjectType} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tUseParam = EndianReader.ToInt32(data, offset, endian);  //Use Parameter bool
                        bool bUseParam = tUseParam == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Use parameter: {tUseParam}  {bUseParam} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tNewValue = EndianReader.ToInt32(data, offset, endian);  //NewValue
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} New Value: {tNewValue} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;
                    }
                    else if (transTYPE == 8)  // TYPE 8 = SUBSTATE
                    {
                        int tPlotID = EndianReader.ToInt32(data, offset + 8, endian);  //Get Plot
                        var nTransition = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Type: {transTYPE} Substate Transition on Bool {tPlotID}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        TransitionsIDs.Items.Add(nTransition);

                        int TransInstVersion = EndianReader.ToInt32(data, offset, endian);  //Instance Version
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Instance Version: {TransInstVersion} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        tPlotID = EndianReader.ToInt32(data, offset, endian);  //Plot
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Plot ID: {tPlotID} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tNewValue = EndianReader.ToInt32(data, offset, endian);  //NewState Bool
                        bool bNewValue = tNewValue == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} New State: {tNewValue}  {bNewValue}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tUseParam = EndianReader.ToInt32(data, offset, endian);  //Use Parameter bool
                        bool bUseParam = tUseParam == 1;
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Use parameter: {tUseParam}  {bUseParam} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int tParentType = EndianReader.ToInt32(data, offset, endian);  //Parent OR type flag
                        bool bParentType = false;
                        string sParentType = "ALL of siblings TRUE => Parent TRUE";
                        if (tParentType == 1)
                        {
                            bParentType = true;
                            sParentType = "ANY of siblings TRUE => Parent TRUE";
                        }
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Parent OR type: {tParentType}  {bParentType} {sParentType}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int ParentIdx = EndianReader.ToInt32(data, offset, endian);  //Parent Bool
                        nTransition.Items.Add(new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Parent Bool: {ParentIdx} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        });
                        offset += 4;

                        int sibCount = EndianReader.ToInt32(data, offset, endian); //Sibling Substates
                        var SiblingIDs = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Sibling Substates Count: {sibCount} ",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        offset += 4;
                        nTransition.Items.Add(SiblingIDs);

                        for (int s = 0; s < sibCount; s++)  //SIBLING SUBSTATE BOOLS
                        {
                            int nSibling = EndianReader.ToInt32(data, offset, endian);
                            var nSiblings = new BinInterpNode
                            {
                                Header = $"0x{offset:X5} Sibling: {s}  Bool: {nSibling}",
                                Offset = offset,
                                Length = 4,
                                Tag = NodeType.StructLeafInt
                            };
                            SiblingIDs.Items.Add(nSiblings);
                            offset += 4;
                        }
                    }
                    else
                    {
                        throw new InvalidDataException($"Unknown BioStateEventElementType {transTYPE} at offset 0x{offset:X5}.");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioQuestMapScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        var game = CurrentLoadedExport.FileRef.Game;
        var endian = CurrentLoadedExport.FileRef.Endian;
        try
        {
            int offset = binarystart;

            int qCount = EndianReader.ToInt32(data, offset, endian);
            var QuestNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} Quest Count: {qCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(QuestNode);

            for (int i = 0; i < qCount; i++) //QUESTS
            {
                int iQuestID = EndianReader.ToInt32(data, offset, endian);  //QUEST ID
                var QuestIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Quest ID: {iQuestID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                QuestNode.Items.Add(QuestIDs);

                int instanceVersion = EndianReader.ToInt32(data, offset, endian); //Unknown1
                QuestIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} InstanceVersion: {instanceVersion} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int isMission = EndianReader.ToInt32(data, offset, endian); //Unknown2
                bool isMissionB = isMission == 1;
                QuestIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} IsMission: {isMission} {isMissionB} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int gCount = EndianReader.ToInt32(data, offset, endian); //Goal Count
                var GoalsIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Goals: {gCount} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                QuestIDs.Items.Add(GoalsIDs);

                for (int g = 0; g < gCount; g++) //GOALS
                {
                    //Add either state or Conditional as starting node
                    int gConditional = EndianReader.ToInt32(data, offset + 12, endian); //Conditional
                    int gState = EndianReader.ToInt32(data, offset + 16, endian); //State
                    int goalStart = gState;
                    string startType = "Bool";
                    if (gState == -1)
                    {
                        goalStart = gConditional;
                        startType = "Conditional";
                    }
                    var nGoalIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Goal start plot/cnd: {goalStart} {startType}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    };
                    GoalsIDs.Items.Add(nGoalIDs);

                    int iGoalInstVersion = EndianReader.ToInt32(data, offset, endian);  //Goal Instance Version
                    nGoalIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Goal Instance Version: {iGoalInstVersion} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int gTitle = EndianReader.ToInt32(data, offset, endian); //Goal Name
                    string gttlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(gTitle, game, CurrentLoadedExport.FileRef);
                    nGoalIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Goal Name StrRef: {gTitle} {gttlkLookup}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int gDescription = EndianReader.ToInt32(data, offset, endian); //Goal Description
                    string gdtlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(gDescription, game, CurrentLoadedExport.FileRef);
                    nGoalIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Goal Description StrRef: {gDescription} {gdtlkLookup}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    gConditional = EndianReader.ToInt32(data, offset, endian); //Conditional
                    nGoalIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Conditional: {gConditional} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    gState = EndianReader.ToInt32(data, offset, endian); //State
                    nGoalIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Bool State: {gState} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }

                int tCount = EndianReader.ToInt32(data, offset, endian); //Task Count
                var TaskIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Tasks Count: {tCount} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                QuestIDs.Items.Add(TaskIDs);

                for (int t = 0; t < tCount; t++)  //TASKS
                {
                    var nTaskIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Task: {t}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    };
                    TaskIDs.Items.Add(nTaskIDs);

                    int iTaskInstVersion = EndianReader.ToInt32(data, offset, endian);  //Task Instance Version
                    nTaskIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Task Instance Version: {iTaskInstVersion} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int tFinish = EndianReader.ToInt32(data, offset, endian); //Task finishes quest
                    bool bFinish = tFinish == 1;
                    nTaskIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Task Finishes Quest: {tFinish}  {bFinish}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafBool
                    });
                    offset += 4;

                    int tTitle = EndianReader.ToInt32(data, offset, endian); //Task Name
                    string tttlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(tTitle, game, CurrentLoadedExport.FileRef);
                    nTaskIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Task Name StrRef: {tTitle} {tttlkLookup}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int tDescription = EndianReader.ToInt32(data, offset, endian); //Task Description
                    string tdtlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(tDescription, game, CurrentLoadedExport.FileRef);
                    nTaskIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Task Description StrRef: {tDescription} {tdtlkLookup}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int piCount = EndianReader.ToInt32(data, offset, endian); //Plot item Count
                    var PlotIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Plot Item Count: {piCount} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    };
                    offset += 4;
                    nTaskIDs.Items.Add(PlotIDs);

                    for (int pi = 0; pi < piCount; pi++)  //TASK PLOT ITEMS
                    {
                        int iPlotItem = EndianReader.ToInt32(data, offset, endian);  //Plot item index
                        var nPlotItems = new BinInterpNode
                        {
                            Header = $"0x{offset:X5} Plot items: {pi}  Index: {iPlotItem}",
                            Offset = offset,
                            Length = 4,
                            Tag = NodeType.StructLeafInt
                        };
                        PlotIDs.Items.Add(nPlotItems);
                        offset += 4;
                    }

                    int planetName = EndianReader.ToInt32(data, offset, endian); //Planet name
                    int planetIdx = EndianReader.ToInt32(data, offset + 4, endian); //Name index
                    nTaskIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Planet Name: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(planetName), planetIdx).Instanced} ",
                        Offset = offset,
                        Length = 8,
                        Tag = NodeType.StructLeafName
                    });
                    offset += 8;

                    int wpOffset = offset;
                    (string wpRef, int nextOffset) = ReadBioUnrealString(data, offset, endian, "No Waypoint data");
                    nTaskIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{wpOffset:X5} Waypoint ref: {wpRef} ",
                        Offset = wpOffset,
                        Length = nextOffset - wpOffset,
                        Tag = NodeType.StructLeafStr
                    });
                    offset = nextOffset;
                }

                int pCount = EndianReader.ToInt32(data, offset, endian); //Plot Item Count
                var PlotItemIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Plot Items: {pCount} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                QuestIDs.Items.Add(PlotItemIDs);

                for (int p = 0; p < pCount; p++) //PLOT ITEM
                {
                    //Add count starting node
                    var nPlotItemIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Plot Item: {p} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    };
                    PlotItemIDs.Items.Add(nPlotItemIDs);

                    int iPlotInstVersion = EndianReader.ToInt32(data, offset, endian);  //Plot Item Instance Version
                    nPlotItemIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Plot item Instance Version: {iPlotInstVersion} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int pTitle = EndianReader.ToInt32(data, offset, endian); //Plot item Name
                    string pitlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(pTitle, game, CurrentLoadedExport.FileRef);
                    nPlotItemIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Goal Name StrRef: {pTitle} {pitlkLookup}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int pIcon = EndianReader.ToInt32(data, offset, endian); //Icon Index
                    nPlotItemIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Icon Index: {pIcon} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int pConditional = EndianReader.ToInt32(data, offset, endian); //Conditional
                    nPlotItemIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Conditional: {pConditional} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int pState = EndianReader.ToInt32(data, offset, endian); //Int
                    nPlotItemIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Integer State: {pState} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int pTarget = EndianReader.ToInt32(data, offset, endian); //Target Index
                    nPlotItemIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Item Count Target: {pTarget} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }
            }

            int bsCount = EndianReader.ToInt32(data, offset, endian);
            var bsNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} Bool Journal Events: {bsCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(bsNode);

            for (int b = 0; b < bsCount; b++)
            {
                int iBoolEvtID = EndianReader.ToInt32(data, offset, endian);  //BOOL STATE ID
                var BoolEvtIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Bool Journal Event: {iBoolEvtID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                bsNode.Items.Add(BoolEvtIDs);

                int bsInstVersion = EndianReader.ToInt32(data, offset, endian); //Instance Version
                var BoolQuestIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Instance Version: {bsInstVersion} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                BoolEvtIDs.Items.Add(BoolQuestIDs);

                int bqstCount = EndianReader.ToInt32(data, offset, endian); //Related Quests Count
                var bqstNode = new BinInterpNode
                {
                    Header = $"0x{offset:X4} Related Quests: {bqstCount}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                BoolQuestIDs.Items.Add(bqstNode);

                for (int bq = 0; bq < bqstCount; bq++) //Related Quests
                {
                    int bqQuest = EndianReader.ToInt32(data, offset + 16, endian);  //Bool quest ID
                    var bquestIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Related Quest: {bqQuest} ",
                        Offset = offset,
                        Length = 20,
                        Tag = NodeType.Unknown
                    };
                    bqstNode.Items.Add(bquestIDs);

                    int bqInstVersion = EndianReader.ToInt32(data, offset, endian);  //Bool quest Instance Version
                    bquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Instance Version: {bqInstVersion} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int bqTask = EndianReader.ToInt32(data, offset, endian);
                    bquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Related Task Link: {bqTask} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int bqConditional = EndianReader.ToInt32(data, offset, endian);  //Bool quest Conditional
                    bquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Conditional: {bqConditional} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int bqState = EndianReader.ToInt32(data, offset, endian);  //Bool quest State
                    bquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Bool State: {bqState} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    bqQuest = EndianReader.ToInt32(data, offset, endian);  //Bool quest ID
                    bquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Quest Link: {bqQuest} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }
            }

            int isCount = EndianReader.ToInt32(data, offset, endian);
            var isNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} Int Journal Events: {isCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(isNode);

            for (int iEvt = 0; iEvt < isCount; iEvt++)  //INTEGER STATE EVENTS
            {
                int iInttEvtID = EndianReader.ToInt32(data, offset, endian);
                var IntEvtIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Int Journal Event: {iInttEvtID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                isNode.Items.Add(IntEvtIDs);

                int isInstVersion = EndianReader.ToInt32(data, offset, endian); //Instance Version
                var IntQuestIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Instance Version: {isInstVersion} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                IntEvtIDs.Items.Add(IntQuestIDs);

                int iqstCount = EndianReader.ToInt32(data, offset, endian); //Related Quests Count
                var iqstNode = new BinInterpNode
                {
                    Header = $"0x{offset:X4} Related Quests: {iqstCount}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                IntQuestIDs.Items.Add(iqstNode);

                for (int iq = 0; iq < iqstCount; iq++) //Related Quests
                {
                    int iqQuest = EndianReader.ToInt32(data, offset + 16, endian);  //int quest ID
                    var iquestIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Related Quest: {iqQuest} ",
                        Offset = offset,
                        Length = 20,
                        Tag = NodeType.Unknown
                    };
                    iqstNode.Items.Add(iquestIDs);

                    int iqInstVersion = EndianReader.ToInt32(data, offset, endian);  //Int quest Instance Version
                    iquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Instance Version: {iqInstVersion} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int iqTask = EndianReader.ToInt32(data, offset, endian);
                    iquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Related Task Link: {iqTask} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int iqConditional = EndianReader.ToInt32(data, offset, endian);  //Int quest Conditional
                    iquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Conditional: {iqConditional} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int iqState = EndianReader.ToInt32(data, offset, endian);  //Int quest State
                    iquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Bool State: {iqState} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    iqQuest = EndianReader.ToInt32(data, offset, endian);  //Int quest ID
                    iquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Quest Link: {iqQuest} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }
            }

            int fsCount = EndianReader.ToInt32(data, offset, endian);
            var fsNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} Float Journal Events: {fsCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(fsNode);

            for (int f = 0; f < fsCount; f++)  //FLOAT STATE EVENTS
            {
                int iFloatEvtID = EndianReader.ToInt32(data, offset, endian);  //FLOAT STATE ID
                var FloatEvtIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Float Journal Event: {iFloatEvtID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                fsNode.Items.Add(FloatEvtIDs);

                int fsInstVersion = EndianReader.ToInt32(data, offset, endian); //Instance Version
                var FloatQuestIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Instance Version: {fsInstVersion} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                FloatEvtIDs.Items.Add(FloatQuestIDs);

                int fqstCount = EndianReader.ToInt32(data, offset, endian); //Related Quests Count
                var fqstNode = new BinInterpNode
                {
                    Header = $"0x{offset:X4} Related Quests: {fqstCount}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                FloatQuestIDs.Items.Add(fqstNode);

                for (int fq = 0; fq < fqstCount; fq++) //Related Quests
                {
                    int fqQuest = EndianReader.ToInt32(data, offset + 16, endian);  //float quest ID
                    var fquestIDs = new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Related Quest: {fqQuest} ",
                        Offset = offset,
                        Length = 20,
                        Tag = NodeType.Unknown
                    };
                    fqstNode.Items.Add(fquestIDs);

                    int fqInstVersion = EndianReader.ToInt32(data, offset, endian);  //float quest Instance Version
                    fquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Instance Version: {fqInstVersion} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int fqTask = EndianReader.ToInt32(data, offset, endian);
                    fquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Related Task Link: {fqTask} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int fqConditional = EndianReader.ToInt32(data, offset, endian);  //Float quest Conditional
                    fquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Conditional: {fqConditional} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int fqState = EndianReader.ToInt32(data, offset, endian);  //Float quest State
                    fquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Bool State: {fqState} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    fqQuest = EndianReader.ToInt32(data, offset, endian);  //Float quest ID
                    fquestIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Quest Link: {fqQuest} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioCodexMapScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        var game = CurrentLoadedExport.FileRef.Game;
        var endian = CurrentLoadedExport.FileRef.Endian;
        try
        {
            int offset = binarystart;

            int sCount = EndianReader.ToInt32(data, offset, endian);
            var SectionsNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} Codex Section Count: {sCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(SectionsNode);

            for (int i = 0; i < sCount; i++)
            {
                int iSectionID = EndianReader.ToInt32(data, offset, endian);  //Section ID
                var SectionIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section ID: {iSectionID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                SectionsNode.Items.Add(SectionIDs);

                int instVersion = EndianReader.ToInt32(data, offset, endian); //Instance Version
                SectionIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Instance Version: {instVersion} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int sTitle = EndianReader.ToInt32(data, offset, endian); //Codex Title
                string ttlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(sTitle, game, CurrentLoadedExport.FileRef);
                SectionIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section Title StrRef: {sTitle} {ttlkLookup}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int sDescription = EndianReader.ToInt32(data, offset, endian); //Codex Description
                string dtlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(sDescription, game, CurrentLoadedExport.FileRef);
                SectionIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section Description StrRef: {sDescription} {dtlkLookup}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int sTexture = EndianReader.ToInt32(data, offset, endian); //Texture ID
                SectionIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section Texture ID: {sTexture} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int sPriority = EndianReader.ToInt32(data, offset, endian); //Priority
                SectionIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section Priority: {sPriority}  (5 is low, 1 is high)",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                if (instVersion >= 3)
                {
                    int sndExport = EndianReader.ToInt32(data, offset, endian);
                    SectionIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X8} Codex Sound: {sndExport} {CurrentLoadedExport.FileRef.GetEntryString(sndExport)}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafObject
                    });
                    offset += 4;
                }

                int sPrimary = EndianReader.ToInt32(data, offset, endian); //Primary Codex
                bool bPrimary = sPrimary == 1;
                SectionIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Is Primary Codex: {sPrimary}  {bPrimary}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafBool
                });
                offset += 4;
            }
            //START OF CODEX PAGES SECTION
            int pCount = EndianReader.ToInt32(data, offset, endian);
            var PagesNode = new BinInterpNode
            {
                Header = $"0x{offset:X4} Codex Page Count: {pCount}",
                Offset = offset,
                Length = 4,
                Tag = NodeType.StructLeafInt
            };
            offset += 4;
            subnodes.Add(PagesNode);

            for (int i = 0; i < pCount; i++)
            {
                int iPageID = EndianReader.ToInt32(data, offset, endian);  //Page ID
                var PageIDs = new BinInterpNode
                {
                    Header = $"0x{offset:X5} Page Bool: {iPageID} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                };
                offset += 4;
                PagesNode.Items.Add(PageIDs);

                int instVersion = EndianReader.ToInt32(data, offset, endian); //Instance Version
                PageIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Instance Version: {instVersion} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int pTitle = EndianReader.ToInt32(data, offset, endian); //Codex Title
                string ttlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(pTitle, game, CurrentLoadedExport.FileRef);
                PageIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Page Title StrRef: {pTitle} {ttlkLookup}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int pDescription = EndianReader.ToInt32(data, offset, endian); //Codex Description
                string dtlkLookup = TLKManagerWPF.GlobalFindStrRefbyID(pDescription, game, CurrentLoadedExport.FileRef);
                PageIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Page Description StrRef: {pDescription} {dtlkLookup}",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int pTexture = EndianReader.ToInt32(data, offset, endian); //Texture ID
                PageIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section Texture ID: {pTexture} ",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                int pPriority = EndianReader.ToInt32(data, offset, endian); //Priority
                PageIDs.Items.Add(new BinInterpNode
                {
                    Header = $"0x{offset:X5} Section Priority: {pPriority}  (5 is low, 1 is high)",
                    Offset = offset,
                    Length = 4,
                    Tag = NodeType.StructLeafInt
                });
                offset += 4;

                if (instVersion == 4) //ME3 use object reference found sound then section
                {
                    int sndExport = EndianReader.ToInt32(data, offset, endian);
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X8} Codex Sound: {sndExport} {CurrentLoadedExport.FileRef.GetEntryString(sndExport)}",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafObject
                    });
                    offset += 4;

                    int pSection = EndianReader.ToInt32(data, offset, endian); //Section ID
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Section Reference: {pSection} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }
                else if (instVersion == 3 && Pcc.Game != MEGame.LE1) //ME2 use Section then no sound reference //LE1 uses something else...
                {
                    int pSection = EndianReader.ToInt32(data, offset, endian); //Section ID
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Section Reference: {pSection} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;
                }
                else if (instVersion == 3 && Pcc.Game == MEGame.LE1)
                {
                    int unkSection = EndianReader.ToInt32(data, offset, endian); //Unknown ID
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Unknown Int: {unkSection} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int pSection = EndianReader.ToInt32(data, offset, endian); //Section ID
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Section Reference: {pSection} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int sndOffset = offset;
                    (string sndRef, int nextOffset) = ReadBioUnrealString(data, offset, endian, "No sound data");
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{sndOffset:X5} SoundRef String: {sndRef} ",
                        Offset = sndOffset,
                        Length = nextOffset - sndOffset,
                        Tag = NodeType.StructLeafStr
                    });
                    offset = nextOffset;
                }
                else  //ME1 has different order (section ID then codex sound) and uses a string reference.
                {
                    int pSection = EndianReader.ToInt32(data, offset, endian); //Section ID
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{offset:X5} Section Reference: {pSection} ",
                        Offset = offset,
                        Length = 4,
                        Tag = NodeType.StructLeafInt
                    });
                    offset += 4;

                    int sndOffset = offset;
                    (string sndRef, int nextOffset) = ReadBioUnrealString(data, offset, endian, "No sound data");
                    PageIDs.Items.Add(new BinInterpNode
                    {
                        Header = $"0x{sndOffset:X5} SoundRef String: {sndRef} ",
                        Offset = sndOffset,
                        Length = nextOffset - sndOffset,
                        Tag = NodeType.StructLeafStr
                    });
                    offset = nextOffset;
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioGestureRuntimeDataScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);
            subnodes.Add(MakeArrayNode(bin, "m_mapAnimSetOwners", i => new BinInterpNode(bin.Position, $"{bin.ReadNameReference(Pcc)} => {bin.ReadNameReference(Pcc)}")
            {
                Length = 16
            }));

            int count;
            if (CurrentLoadedExport.Game.IsGame1())
            {
                var propDataNode = new BinInterpNode(bin.Position, $"m_mapCharTypeOverrides ({count = bin.ReadInt32()} items)");
                subnodes.Add(propDataNode);
                for (int i = 0; i < count; i++)
                {
                    propDataNode.Items.Add(new BinInterpNode(bin.Position, $"{i}: {bin.ReadNameReference(Pcc)}", NodeType.StructLeafName)
                    {
                        Length = 8,
                        IsExpanded = true,
                        Items =
                        {
                            MakeNameNode(bin, "nm_Female", Pcc),
                            MakeNameNode(bin, "nm_Asari", Pcc),
                            MakeNameNode(bin, "nm_Turian", Pcc),
                            MakeNameNode(bin, "nm_Salarian", Pcc),
                            MakeNameNode(bin, "nm_Quarian", Pcc),
                            MakeNameNode(bin, "nm_Other", Pcc),
                            MakeNameNode(bin, "nm_Krogan", Pcc),
                            MakeNameNode(bin, "nm_Geth", Pcc),
                            MakeNameNode(bin, "nm_Other_Artificial", Pcc)
                        }
                    });
                }
            }
            else
            {
                var propDataNode = new BinInterpNode(bin.Position, $"m_mapMeshProps ({count = bin.ReadInt32()} items)");
                subnodes.Add(propDataNode);
                for (int i = 0; i < count; i++)
                {
                    BinInterpNode node = new BinInterpNode(bin.Position, $"{i}: {bin.ReadNameReference(Pcc)}", NodeType.StructLeafName)
                    {
                        Length = 8
                    };
                    propDataNode.Items.Add(node);
                    node.Items.Add(MakeNameNode(bin, "nmPropName", Pcc));
                    node.Items.Add(MakeStringNode(bin, "sMesh", Pcc.Game));
                    node.Items.Add(MakeNameNode(bin, "nmAttachTo", Pcc));
                    node.Items.Add(MakeVectorNode(bin, "vOffsetLocation"));
                    node.Items.Add(MakeRotatorNode(bin, "rOffsetRotation"));
                    node.Items.Add(MakeVectorNode(bin, "vOffsetScale"));
                    int count2;
                    var propActionsNode = new BinInterpNode(bin.Position, $"mapActions ({count2 = bin.ReadInt32()} items)")
                    {
                        IsExpanded = true
                    };
                    node.Items.Add(propActionsNode);
                    for (int j = 0; j < count2; j++)
                    {
                        BinInterpNode node2 = new BinInterpNode(bin.Position, $"{j}: {bin.ReadNameReference(Pcc)}", NodeType.StructLeafName)
                        {
                            Length = 8
                        };
                        propActionsNode.Items.Add(node2);
                        node2.Items.Add(MakeNameNode(bin, "nmActionName", Pcc));
                        if (CurrentLoadedExport.Game.IsGame2())
                        {
                            node2.Items.Add(MakeStringNode(bin, "sEffect", Pcc.Game));
                        }

                        node2.Items.Add(MakeBoolIntNode(bin, "bActivate"));
                        node2.Items.Add(MakeNameNode(bin, "nmAttachTo", Pcc));
                        node2.Items.Add(MakeVectorNode(bin, "vOffsetLocation"));
                        node2.Items.Add(MakeRotatorNode(bin, "rOffsetRotation"));
                        node2.Items.Add(MakeVectorNode(bin, "vOffsetScale"));
                        if (CurrentLoadedExport.Game.IsGame3())
                        {
                            node2.Items.Add(MakeStringNode(bin, "sParticleSys", Pcc.Game));
                            node2.Items.Add(MakeStringNode(bin, "sClientEffect", Pcc.Game));
                            node2.Items.Add(MakeBoolIntNode(bin, "bCooldown"));
                            node2.Items.Add(new BinInterpNode(bin.Position, "tSpawnParams")
                            {
                                Length = 0x38,
                                IsExpanded = true,
                                Items =
                                {
                                    MakeVectorNode(bin, "vHitLocation"),
                                    MakeVectorNode(bin, "vHitNormal"),
                                    MakeNameNode(bin, "nmHitBone", Pcc),
                                    MakeVectorNode(bin, "vRayDir"),
                                    MakeVectorNode(bin, "vSpawnValue")
                                }
                            });
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> Scan_Bio2DA(byte[] data)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(data) { Endian = Pcc.Endian };
            bin.JumpTo(CurrentLoadedExport.propsEnd());

            bool isIndexed = !bin.ReadBoolInt();
            bin.Skip(-4);
            if (isIndexed)
            {
                subnodes.Add(MakeUInt32Node(bin, "Zero"));
            }

            int cellCount;
            subnodes.Add(new BinInterpNode(bin.Position, $"Populated Cell Count: {cellCount = bin.ReadInt32()}", NodeType.StructLeafInt) { Length = 4 });

            for (int i = 0; i < cellCount; i++)
            {
                Bio2DACell.Bio2DADataType type;
                long cellPos = bin.Position;
                subnodes.Add(new BinInterpNode(cellPos, $"Cell {(isIndexed ? bin.ReadInt32() : i)}", isIndexed ? NodeType.StructLeafInt : NodeType.Unknown)
                {
                    Length = isIndexed ? 4 : 0,
                    Items =
                    {
                        new BinInterpNode(bin.Position, $"Type: {type = (Bio2DACell.Bio2DADataType)bin.ReadByte()}") { Length = 1 },
                        type switch
                        {
                            Bio2DACell.Bio2DADataType.TYPE_INT => MakeInt32Node(bin, "Value"),
                            Bio2DACell.Bio2DADataType.TYPE_NAME => MakeNameNode(bin, "Value", Pcc),
                            Bio2DACell.Bio2DADataType.TYPE_FLOAT => MakeFloatNode(bin, "Value"),
                            Bio2DACell.Bio2DADataType.TYPE_NULL => new BinInterpNode("Value: NULL"),
                            _ => throw new ArgumentOutOfRangeException()
                        }
                    }
                });
            }

            if (!isIndexed)
            {
                subnodes.Add(MakeUInt32Node(bin, "Zero"));
            }

            int columnCount;
            subnodes.Add(new BinInterpNode(bin.Position, $"Column Count: {columnCount = bin.ReadInt32()}", NodeType.StructLeafInt) { Length = 4 });

            for (int i = 0; i < columnCount; i++)
            {
                long colPos = bin.Position;
                BinInterpNode nameNode = MakeNameNode(bin, "Name", Pcc, out NameReference colName);
                BinInterpNode idxNode = MakeInt32Node(bin, "Index", out int colIdx);
                subnodes.Add(new BinInterpNode(colPos, $"Name: {colName.Instanced}, Index: {colIdx}")
                {
                    Length = 12,
                    Items = { nameNode, idxNode }
                });
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioSquadCombatScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();

        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);
            subnodes.Add(MakeArrayNode(bin, "Count", i =>
            {
                long itemPos = bin.Position;
                string entry = null;
                if (Pcc.Game.IsLEGame())
                {
                    entry = Pcc.GetEntryString(bin.ReadInt32());
                }

                var guid = bin.ReadGuid();
                int num = bin.ReadInt32();

                return new BinInterpNode(itemPos, $"{guid}: {num} {entry}") { Length = (int)(bin.Position - itemPos) };
            }));
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioDynamicAnimSetScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();

        try
        {
            int binarypos = binarystart;
            int count = EndianReader.ToInt32(data, binarypos, CurrentLoadedExport.FileRef.Endian);
            subnodes.Add(new BinInterpNode
            {
                Header = $"0x{binarypos:X4} Count: {count}"
            });
            binarypos += 4; //+ int
            for (int i = 0; i < count; i++)
            {
                int nameIndex = EndianReader.ToInt32(data, binarypos, CurrentLoadedExport.FileRef.Endian);
                int nameIndexNum = EndianReader.ToInt32(data, binarypos + 4, CurrentLoadedExport.FileRef.Endian);
                int shouldBe1 = EndianReader.ToInt32(data, binarypos + 8, CurrentLoadedExport.FileRef.Endian);

                var name = CurrentLoadedExport.FileRef.GetNameEntry(nameIndex);
                string nodeValue = $"{new NameReference(name, nameIndexNum).Instanced}";
                if (shouldBe1 != 1)
                {
                    //ERROR
                    nodeValue += " - Not followed by 1 (integer)!";
                }

                subnodes.Add(new BinInterpNode
                {
                    Header = $"0x{binarypos:X4} Name: {nodeValue}",
                    Tag = NodeType.StructLeafName,
                    Offset = binarypos,
                });
                subnodes.Add(new BinInterpNode
                {
                    Header = $"0x{(binarypos + 8):X4} Unknown 1: {shouldBe1}",
                    Tag = NodeType.StructLeafInt,
                    Offset = (binarypos + 8),
                });
                binarypos += 12;
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioStageScan(byte[] data, ref int binarystart)
    {
        /*
             * Length (int)
                Name: m_aCameraList
                int unknown 0
                Count + int unknown
                [Camera name
                    unreal property data]*/
        var subnodes = new List<ITreeItem>();
        if (!Pcc.Game.IsGame3() || data.Length <= binarystart)
        {
            return subnodes;
        }

        try
        {
            var endian = CurrentLoadedExport.FileRef.Endian;
            int pos = binarystart;
            int length = EndianReader.ToInt32(data, pos, endian);
            subnodes.Add(new BinInterpNode
            {
                Header = $"{binarystart:X4} Length: {length}",
                Offset = pos,
                Length = 4
            });
            pos += 4;
            if (length != 0)
            {
                int nameindex = EndianReader.ToInt32(data, pos, endian);
                int num = EndianReader.ToInt32(data, pos + 4, endian);

                var name = new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(nameindex), num);
                subnodes.Add(new BinInterpNode
                {
                    Header = $"{(pos - binarystart):X4} Array Name: {name.Instanced}",
                    Offset = pos,
                    Length = 8,
                    Tag = NodeType.StructLeafName
                });

                pos += 8;
                int shouldbezero = EndianReader.ToInt32(data, pos, endian);
                if (shouldbezero != 0)
                {
                    Debug.WriteLine($"NOT ZERO FOUND: {pos}");
                }
                pos += 4;

                int count = EndianReader.ToInt32(data, pos, endian);
                subnodes.Add(new BinInterpNode
                {
                    Header = $"{(pos - binarystart):X4} Count: {count}",
                    Offset = pos,
                    Length = 4
                });
                pos += 4;

                shouldbezero = EndianReader.ToInt32(data, pos, endian);
                if (shouldbezero != 0)
                {
                    Debug.WriteLine($"NOT ZERO FOUND: {pos}");
                }
                pos += 4;

                using var stream = new MemoryStream(data, false);
                for (int i = 0; i < count; i++)
                {
                    nameindex = EndianReader.ToInt32(data, pos, endian);
                    num = EndianReader.ToInt32(data, pos + 4, endian);
                    BinInterpNode parentnode = new BinInterpNode
                    {
                        Header = $"{(pos - binarystart):X4} Camera {i + 1}: {new NameReference(CurrentLoadedExport.FileRef.GetNameEntry(nameindex), num).Instanced}",
                        Tag = NodeType.StructLeafName,
                        Offset = pos,
                        Length = 8
                    };
                    subnodes.Add(parentnode);
                    pos += 8;
                    stream.Seek(pos, SeekOrigin.Begin);
                    var props = PropertyCollection.ReadProps(CurrentLoadedExport, stream, "BioStageCamera", includeNoneProperty: true);

                    UPropertyTreeViewEntry topLevelTree = new UPropertyTreeViewEntry(); //not used, just for holding and building data.
                    foreach (Property prop in props)
                    {
                        InterpreterExportLoader.GenerateUPropertyTreeForProperty(prop, topLevelTree, CurrentLoadedExport);
                    }
                    subnodes.AddRange(topLevelTree.ChildrenProperties);

                    pos = (int)stream.Position;
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartBioGestureRulesDataScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();

        if (binarystart >= data.Length)
        {
            return subnodes;
        }

        int pos = binarystart;
        var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
        bin.JumpTo(binarystart);
        try
        {
            var count = bin.ReadInt32();
            bin.Position -= 4; // Set back so the node can be made
            subnodes.Add(MakeInt32Node(bin, "Count"));

            for (int i = 0; i < count; i++)
            {
                var node = new BinInterpNode(bin.Position, $"Rule {i}");
                subnodes.Add(node);

                node.Items.Add(MakeNameNode(bin, "Name", Pcc));

                var subcount = bin.ReadInt32();
                var subnode = new BinInterpNode(bin.Position - 4, $"Num somethings: {subcount}");
                node.Items.Add(subnode);

                for (int j = 0; j < subcount; j++)
                {
                    // Read name, some integer
                    subnode.Items.Add(MakeNameNode(bin, "SomeName", Pcc));
                    subnode.Items.Add(MakeInt32Node(bin, "SomeNum"));
                }
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }

    private List<ITreeItem> StartBioMorphFaceScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.JumpTo(binarystart);

            subnodes.Add(MakeArrayNode(bin, "LOD Count:", k => new BinInterpNode(bin.Position, $"{k}")
            {
                Items =
                {
                    MakeInt32Node(bin, "Size of Vector"),
                    MakeArrayNode(bin, $"LOD {k} Vertex Positional Data", n => new BinInterpNode(bin.Position, $"{n}")
                    {
                        Items =
                        {
                            MakeVectorNode(bin, "Position"),
                        }
                    }),
                }
            }, true));
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }
}
