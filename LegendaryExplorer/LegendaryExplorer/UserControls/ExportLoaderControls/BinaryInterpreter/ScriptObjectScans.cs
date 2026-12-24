using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using static LegendaryExplorer.UserControls.ExportLoaderControls.BinaryNodeFactory;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class BinaryInterpreterWPF
{
    private List<ITreeItem> StartScriptStructScan(byte[] data, ref int binarystart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(data) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binarystart);
            subnodes.AddRange(MakeUStructNodes(bin));

            int flagsPos = (int)bin.Position;
            UnrealFlags.ScriptStructFlags flags = (UnrealFlags.ScriptStructFlags)bin.ReadUInt32();
            BinInterpNode objectFlagsNode;
            subnodes.Add(objectFlagsNode = new BinInterpNode(flagsPos, $"Struct Flags: 0x{(uint)flags:X8}")
            {
                Length = 4,
                IsExpanded = true
            });

            foreach (var flag in Enums.GetValues<UnrealFlags.ScriptStructFlags>())
            {
                if (flag != 0 && flags.HasFlag(flag))
                {
                    objectFlagsNode.Items.Add(new BinInterpNode
                    {
                        Header = $"{(uint)flag:X8} {flag}",
                        Offset = flagsPos,
                        Length = 4
                    });
                }
            }

            MemoryStream ms = new MemoryStream(data) { Position = bin.Position };
            var scriptStructProperties = PropertyCollection.ReadProps(CurrentLoadedExport, ms, CurrentLoadedExport.ObjectName, includeNoneProperty: true, entry: CurrentLoadedExport);

            UPropertyTreeViewEntry topLevelTree = new UPropertyTreeViewEntry(); //not used, just for holding and building data.
            foreach (Property prop in scriptStructProperties)
            {
                InterpreterExportLoader.GenerateUPropertyTreeForProperty(prop, topLevelTree, CurrentLoadedExport);
            }
            subnodes.AddRange(topLevelTree.ChildrenProperties);
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartPropertyScan(byte[] data, ref int binaryStart)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binaryStart);

            subnodes.AddRange(MakeUFieldNodes(bin));
            subnodes.Add(MakeInt32Node(bin, "ArraySize"));

            int propFlagsPos = (int)bin.Position;
            UnrealFlags.EPropertyFlags ObjectFlagsMask = (UnrealFlags.EPropertyFlags)bin.ReadUInt64();
            BinInterpNode objectFlagsNode;
            subnodes.Add(objectFlagsNode = new BinInterpNode(propFlagsPos, $"PropertyFlags: 0x{(ulong)ObjectFlagsMask:X16}")
            {
                Length = 8,
                IsExpanded = true
            });

            //Create objectflags tree
            foreach (UnrealFlags.EPropertyFlags flag in Enums.GetValues<UnrealFlags.EPropertyFlags>())
            {
                ulong flagBits = (ulong)flag;
                if (BitOperations.IsPow2(flagBits) && ((ulong)ObjectFlagsMask & flagBits) != 0)
                {
                    string reason = UnrealFlags.propertyflagsdesc.GetValueOrDefault(flag, "");
                    objectFlagsNode.Items.Add(new BinInterpNode
                    {
                        Header = $"{flagBits:X16} {flag} {reason}",
                        Offset = propFlagsPos,
                        Length = 8
                    });
                }
            }

            if (Pcc.Platform is MEPackage.GamePlatform.PC || (Pcc.Game is not MEGame.ME3 && Pcc.Platform is MEPackage.GamePlatform.Xenon))
            {
                // This seems missing on Xenon 2011. Not sure about others
                subnodes.Add(MakeNameNode(bin, "Category", Pcc));
                subnodes.Add(MakeEntryNode(bin, "ArraySizeEnum", Pcc));
            }

            if (ObjectFlagsMask.HasFlag(UnrealFlags.EPropertyFlags.Net))
            {
                subnodes.Add(MakeUInt16Node(bin, "ReplicationOffset"));
            }

            switch (CurrentLoadedExport.ClassName)
            {
                case "ByteProperty":
                case "BioMask4Property":
                case "StructProperty":
                case "ObjectProperty":
                case "ComponentProperty":
                case "ArrayProperty":
                case "InterfaceProperty":
                    subnodes.Add(MakeEntryNode(bin, "Holds objects of type", Pcc));
                    break;
                case "DelegateProperty":
                    subnodes.Add(MakeEntryNode(bin, "Holds objects of type", Pcc));
                    subnodes.Add(MakeEntryNode(bin, "Same as above but only if this is in a function or struct", Pcc));
                    break;
                case "ClassProperty":
                    subnodes.Add(MakeEntryNode(bin, "Outer class", Pcc));
                    subnodes.Add(MakeEntryNode(bin, "Class type", Pcc));
                    break;
                case "MapProperty":
                    subnodes.Add(MakeEntryNode(bin, "Key Type", Pcc));
                    subnodes.Add(MakeEntryNode(bin, "Value Type", Pcc));
                    break;
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private IEnumerable<ITreeItem> MakeUFieldNodes(EndianReader bin)
    {
        if (Pcc.Game is not MEGame.UDK)
        {
            yield return MakeEntryNode(bin, "SuperClass", Pcc);
        }
        yield return MakeEntryNode(bin, "Next item in compiling chain", Pcc);
    }

    private IEnumerable<ITreeItem> MakeUStructNodes(EndianReader bin)
    {
        foreach (ITreeItem node in MakeUFieldNodes(bin))
        {
            yield return node;
        }
        if (Pcc.Game is MEGame.UDK)
        {
            yield return MakeEntryNode(bin, "SuperClass", Pcc);
        }
        if (Pcc.Game is MEGame.ME1 or MEGame.ME2 or MEGame.UDK && Pcc.Platform != MEPackage.GamePlatform.PS3)
        {
            yield return MakeEntryNode(bin, "ScriptText", Pcc);
        }
        yield return MakeEntryNode(bin, "ChildListStart", Pcc);
        if (Pcc.Game is MEGame.ME1 or MEGame.ME2 or MEGame.UDK && Pcc.Platform != MEPackage.GamePlatform.PS3)
        {
            yield return MakeEntryNode(bin, "C++ Text", Pcc);
            yield return MakeInt32Node(bin, "Source file line number");
            yield return MakeInt32Node(bin, "Source file text position");
        }
        if (Pcc.Game >= MEGame.ME3 || Pcc.Platform == MEPackage.GamePlatform.PS3)
        {
            yield return MakeInt32Node(bin, "ScriptByteCodeSize");
        }

        int pos = (int)bin.Position;
        int count = bin.ReadInt32();
        if (count < 0 || count > bin.Length - bin.Position)
        {
            throw new EndOfStreamException($"Invalid script bytecode length {count} at offset 0x{pos:X8}.");
        }
        var scriptNode = new BinInterpNode(pos, $"Script ({count} bytes)") { Length = (int)Math.Min(int.MaxValue, 4L + count) };

        byte[] scriptBytes = bin.ReadBytes(count);

        if ((Pcc.Game == MEGame.ME3 || Pcc.Game.IsLEGame() || Pcc.Game is MEGame.UDK) && count > 0)
        {
            try
            {
                (List<Token> tokens, _) = Bytecode.ParseBytecode(scriptBytes, CurrentLoadedExport);
                var scriptTextBuilder = new StringBuilder(tokens.Count * 32);
                foreach (Token t in tokens)
                {
                    scriptTextBuilder.Append($"0x{t.pos:X4} {t.text}\n");
                }
                string scriptText = scriptTextBuilder.ToString();

                scriptNode.Items.Add(new BinInterpNode
                {
                    Header = scriptText,
                    Offset = pos + 4,
                    Length = count
                });

                var referencesNode = new BinInterpNode("Referenced objects") { IsExpanded = true };
                var referencePositions = new HashSet<int>();
                foreach (Token token in tokens)
                {
                    foreach (var reference in token.inPackageReferences)
                    {
                        if (reference.type != Token.INPACKAGEREFTYPE_ENTRY
                            || reference.position < 0 || reference.position > scriptBytes.Length - 4
                            || !referencePositions.Add(reference.position))
                        {
                            continue;
                        }

                        referencesNode.Items.Add(new BinInterpNode(pos + 4 + reference.position,
                            $"Reference: #{reference.value} {Pcc.GetEntryString(reference.value)}", NodeType.StructLeafObject)
                        {
                            Length = 4
                        });
                    }
                }
                if (referencesNode.Items.Count > 0)
                {
                    scriptNode.Items.Add(referencesNode);
                }
            }
            catch (Exception)
            {
                scriptNode.Items.Add(new BinInterpNode
                {
                    Header = "Error reading script",
                    Offset = pos + 4
                });
            }
        }

        yield return scriptNode;
    }

    private IEnumerable<ITreeItem> MakeUStateNodes(EndianReader bin)
    {
        foreach (ITreeItem node in MakeUStructNodes(bin))
        {
            yield return node;
        }

        int probeMaskPos = (int)bin.Position;
        int probeMaskLength = Pcc.Game is MEGame.UDK ? 4 : 8;
        var probeFuncs = (UnrealFlags.EProbeFunctions)(Pcc.Game is MEGame.UDK ? bin.ReadUInt32() : bin.ReadUInt64());
        string probeMaskHex = Pcc.Game is MEGame.UDK ? $"{(uint)probeFuncs:X8}" : $"{(ulong)probeFuncs:X16}";
        var probeMaskNode = new BinInterpNode(probeMaskPos, $"ProbeMask: {probeMaskHex}")
        {
            Length = probeMaskLength,
            IsExpanded = true
        };
        foreach (UnrealFlags.EProbeFunctions flag in probeFuncs.MaskToList())
        {
            probeMaskNode.Items.Add(new BinInterpNode
            {
                Header = $"{(ulong)flag:X16} {flag}",
                Offset = probeMaskPos,
                Length = probeMaskLength
            });
        }
        yield return probeMaskNode;

        if (Pcc.Game is not MEGame.UDK)
        {
            int ignoreMaskPos = (int)bin.Position;
            var ignoredFuncs = (UnrealFlags.EProbeFunctions)bin.ReadUInt64();
            var ignoreMaskNode = new BinInterpNode(ignoreMaskPos, $"IgnoreMask: {(ulong)ignoredFuncs:X16}")
            {
                Length = 8,
                IsExpanded = true
            };
            foreach (UnrealFlags.EProbeFunctions flag in (~ignoredFuncs).MaskToList())
            {
                ignoreMaskNode.Items.Add(new BinInterpNode
                {
                    Header = $"{(ulong)flag:X16} {flag}",
                    Offset = ignoreMaskPos,
                    Length = 8
                });
            }
            yield return ignoreMaskNode;
        }
        yield return MakeUInt16Node(bin, "Label Table Offset");
        yield return new BinInterpNode(bin.Position, $"StateFlags: {getStateFlagsStr((UnrealFlags.EStateFlags)bin.ReadUInt32())}") { Length = 4 };
        yield return MakeArrayNode(bin, "Local Functions", i =>
        {
            long position = bin.Position;
            NameReference functionName = bin.ReadNameReference(Pcc);
            BinInterpNode functionNode = MakeEntryNode(bin, "Function", Pcc, out int functionIndex);
            return new BinInterpNode(position, $"{functionName}() = {Pcc.GetEntryString(functionIndex)}")
            {
                Length = 12,
                IsExpanded = true,
                Items = { functionNode }
            };
        });
    }

    private List<ITreeItem> StartClassScan(byte[] data)
    {
        var subnodes = new List<ITreeItem>();
        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.SkipInt32(); // This is already done by normal scan
            subnodes.AddRange(MakeUStateNodes(bin));

            int classFlagsPos = (int)bin.Position;
            var ClassFlags = (UnrealFlags.EClassFlags)bin.ReadUInt32();

            var classFlagsNode = new BinInterpNode(classFlagsPos, $"ClassFlags: {(int)ClassFlags:X8}", NodeType.StructLeafInt) { IsExpanded = true };
            subnodes.Add(classFlagsNode);

            foreach (UnrealFlags.EClassFlags flag in ClassFlags.MaskToList())
            {
                if (flag != UnrealFlags.EClassFlags.Inherit)
                {
                    classFlagsNode.Items.Add(new BinInterpNode
                    {
                        Header = $"{(ulong)flag:X16} {flag}",
                        Offset = classFlagsPos
                    });
                }
            }

            if (Pcc.Game <= MEGame.ME2 && Pcc.Platform != MEPackage.GamePlatform.PS3)
            {
                subnodes.Add(MakeByteNode(bin, "Unknown byte"));
            }
            subnodes.Add(MakeEntryNode(bin, "Outer Class", Pcc));
            subnodes.Add(MakeNameNode(bin, "Class Config Name", Pcc));

            if (Pcc.Game <= MEGame.ME2 && Pcc.Platform != MEPackage.GamePlatform.PS3)
            {
                subnodes.Add(MakeArrayNode(bin, "Unknown name list 1", i => MakeNameNode(bin, $"{i}", Pcc)));
            }

            subnodes.Add(MakeArrayNode(bin, "Component Table", i =>
            {
                long position = bin.Position;
                NameReference componentName = bin.ReadNameReference(Pcc);
                BinInterpNode componentNode = MakeEntryNode(bin, "Component", Pcc, out int componentIndex);
                return new BinInterpNode(position, $"{componentName} ({Pcc.GetEntryString(componentIndex)})")
                {
                    Length = 12,
                    IsExpanded = true,
                    Items = { componentNode }
                };
            }));
            subnodes.Add(MakeArrayNode(bin, "Interface Table", i =>
            {
                long position = bin.Position;
                BinInterpNode interfaceNode = MakeEntryNode(bin, "Interface", Pcc, out int interfaceIndex);
                BinInterpNode pointerNode = MakeEntryNode(bin, "Pointer property", Pcc, out int pointerIndex);
                return new BinInterpNode(position, $"{Pcc.GetEntryString(interfaceIndex)} => {Pcc.GetEntryString(pointerIndex)}")
                {
                    Length = 8,
                    IsExpanded = true,
                    Items = { interfaceNode, pointerNode }
                };
            }));

            if (Pcc.Game is MEGame.UDK)
            {
                subnodes.Add(MakeArrayNode(bin, "DontSortCategories", i => MakeNameNode(bin, $"{i}", Pcc)));
                subnodes.Add(MakeArrayNode(bin, "HideCategories", i => MakeNameNode(bin, $"{i}", Pcc)));
                subnodes.Add(MakeArrayNode(bin, "AutoExpandCategories", i => MakeNameNode(bin, $"{i}", Pcc)));
                subnodes.Add(MakeArrayNode(bin, "AutoCollapseCategories", i => MakeNameNode(bin, $"{i}", Pcc)));
                subnodes.Add(MakeBoolIntNode(bin, "bForceScriptOrder"));
                subnodes.Add(MakeArrayNode(bin, "Unknown name list", i => MakeNameNode(bin, $"{i}", Pcc)));
                subnodes.Add(MakeStringNode(bin, "Class Name?", Pcc.Game));
            }

            if (Pcc.Game >= MEGame.ME3 || Pcc.Platform == MEPackage.GamePlatform.PS3)
            {
                subnodes.Add(MakeNameNode(bin, "DLL Bind Name", Pcc));
                if (Pcc.Game is not MEGame.UDK)
                {
                    subnodes.Add(MakeUInt32Node(bin, "Unknown"));
                }
            }
            else
            {
                subnodes.Add(MakeArrayNode(bin, "Unknown name list 2", i => MakeNameNode(bin, $"{i}", Pcc)));
            }

            if (Pcc.Game is MEGame.LE2 || Pcc.Platform == MEPackage.GamePlatform.PS3 && Pcc.Game == MEGame.ME2)
            {
                subnodes.Add(MakeUInt32Node(bin, "LE2 & PS3 ME2 Unknown"));
            }
            subnodes.Add(MakeEntryNode(bin, "Defaults", Pcc));
            if (Pcc.Game.IsGame3())
            {
                subnodes.Add(MakeArrayNode(bin, "Virtual Function Table", i => MakeEntryNode(bin, $"{i}: ", Pcc)));
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return subnodes;
    }

    public static string getStateFlagsStr(UnrealFlags.EStateFlags stateFlags)
    {
        string str = null;
        if (stateFlags.Has(UnrealFlags.EStateFlags.Editable))
        {
            str += "Editable ";
        }
        if (stateFlags.Has(UnrealFlags.EStateFlags.Auto))
        {
            str += "Auto ";
        }
        if (stateFlags.Has(UnrealFlags.EStateFlags.Simulated))
        {
            str += "Simulated ";
        }
        return str ?? "None";
    }

    private List<ITreeItem> StartEnumScan(byte[] data, ref int binaryStart)
    {
        var subnodes = new List<ITreeItem>();

        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binaryStart);
            subnodes.AddRange(MakeUFieldNodes(bin));

            subnodes.Add(MakeInt32Node(bin, "Enum size"));
            int enumCount = bin.Skip(-4).ReadInt32();
            NameReference enumName = CurrentLoadedExport.ObjectName;
            for (int i = 0; i < enumCount; i++)
            {
                subnodes.Add(MakeNameNode(bin, $"{enumName}[{i}]", Pcc));
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartConstScan(byte[] data, ref int binaryStart)
    {
        var subnodes = new List<ITreeItem>();

        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binaryStart);
            subnodes.AddRange(MakeUFieldNodes(bin));

            subnodes.Add(MakeStringNode(bin, "Literal Value", Pcc.Game));
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode() { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartStateScan(byte[] data, ref int binaryStart)
    {
        var subnodes = new List<ITreeItem>();

        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binaryStart);
            subnodes.AddRange(MakeUStateNodes(bin));
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }

    private List<ITreeItem> StartFunctionScan(byte[] data, ref int binaryStart)
    {
        var subnodes = new List<ITreeItem>();

        try
        {
            var bin = new EndianReader(new MemoryStream(data)) { Endian = CurrentLoadedExport.FileRef.Endian };
            bin.Skip(binaryStart);
            subnodes.AddRange(MakeUStructNodes(bin));
            subnodes.Add(MakeUInt16Node(bin, "NativeIndex"));
            if (Pcc.Game.IsGame1() || Pcc.Game.IsGame2() || Pcc.Game is MEGame.UDK)
            {
                subnodes.Add(MakeByteNode(bin, "OperatorPrecedence"));
            }

            int funcFlagsPos = (int)bin.Position;
            var funcFlags = (UnrealFlags.EFunctionFlags)bin.ReadUInt32();
            var probeMaskNode = new BinInterpNode(funcFlagsPos, $"Function Flags: {(ulong)funcFlags:X8}")
            {
                Length = 4,
                IsExpanded = true
            };
            foreach (UnrealFlags.EFunctionFlags flag in funcFlags.MaskToList())
            {
                probeMaskNode.Items.Add(new BinInterpNode
                {
                    Header = $"{(ulong)flag:X8} {flag}",
                    Offset = funcFlagsPos,
                    Length = 4
                });
            }
            subnodes.Add(probeMaskNode);

            if (Pcc.Game is MEGame.ME1 or MEGame.ME2 or MEGame.UDK && Pcc.Platform != MEPackage.GamePlatform.PS3 && funcFlags.Has(UnrealFlags.EFunctionFlags.Net))
            {
                subnodes.Add(MakeUInt16Node(bin, "ReplicationOffset"));
            }
            if ((Pcc.Game.IsGame1() || Pcc.Game.IsGame2() || Pcc.Game is MEGame.UDK) && Pcc.Platform != MEPackage.GamePlatform.PS3)
            {
                subnodes.Add(MakeNameNode(bin, "FriendlyName", Pcc));
            }
        }
        catch (Exception ex)
        {
            subnodes.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }
        return subnodes;
    }
}
