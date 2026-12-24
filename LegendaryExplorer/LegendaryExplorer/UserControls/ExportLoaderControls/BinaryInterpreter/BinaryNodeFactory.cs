using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LegendaryExplorer.SharedUI.Interfaces;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public static class BinaryNodeFactory
{
    public static BinInterpNode MakeBoolIntNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadBoolInt()}", NodeType.StructLeafBool) { Length = 4 };

    public static BinInterpNode MakeReverseBoolIntNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadUInt32() != 1}", NodeType.StructLeafBool) { Length = 4 };

    public static BinInterpNode MakeBoolIntNode(EndianReader bin, string name, out bool boolVal)
    {
        return new BinInterpNode(bin.Position, $"{name}: {boolVal = bin.ReadBoolInt()}", NodeType.StructLeafBool)
            { Length = 4 };
    }

    public static BinInterpNode MakeBoolByteNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadBoolByte()}") { Length = 1 };

    public static BinInterpNode MakeBoolByteNode(EndianReader bin, string name, out bool value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadBoolByte()}") { Length = 1 };
    
    public static BinInterpNode MakeByteNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadByte()}") { Length = 1 };

    public static BinInterpNode MakeByteNode(EndianReader bin, string name, out byte value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadByte()}") { Length = 1 };

    public static BinInterpNode MakeSByteNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadSByte()}") { Length = 1 };

    public static BinInterpNode MakeSByteNode(EndianReader bin, string name, out sbyte value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadSByte()}") { Length = 1 };

    public static BinInterpNode MakeInt16Node(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadInt16()}") { Length = 2 };

    public static BinInterpNode MakeInt16Node(EndianReader bin, string name, out short value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadInt16()}") { Length = 2 };

    public static BinInterpNode MakeUInt16Node(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadUInt16()}") { Length = 2 };

    public static BinInterpNode MakeUInt16Node(EndianReader bin, string name, out ushort value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadUInt16()}") { Length = 2 };

    public static BinInterpNode MakeInt32Node(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadInt32()}", NodeType.StructLeafInt) { Length = 4 };

    public static BinInterpNode MakeInt32Node(EndianReader bin, string name, out int value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadInt32()}", NodeType.StructLeafInt) { Length = 4 };

    public static BinInterpNode MakeUInt32Node(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadUInt32()}") { Length = 4 };

    public static BinInterpNode MakeUInt32Node(EndianReader bin, string name, out uint value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadUInt32()}") { Length = 4 };

    public static BinInterpNode MakeUInt32HexNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadUInt32():X8}") { Length = 4 };

    public static BinInterpNode MakeInt64Node(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadInt64()}") { Length = 8 };

    public static BinInterpNode MakeInt64Node(EndianReader bin, string name, out long value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadInt64()}") { Length = 8 };

    public static BinInterpNode MakeUInt64Node(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadUInt64()}") { Length = 8 };

    public static BinInterpNode MakeUInt64Node(EndianReader bin, string name, out ulong value) =>
        new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadUInt64()}") { Length = 8 };
    
    public static BinInterpNode MakeFloatNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadFloat()}", NodeType.StructLeafFloat) { Length = 4 };

    public static BinInterpNode MakeFloatNode(EndianReader bin, string name, out float value)
    {
        return new BinInterpNode(bin.Position, $"{name}: {value = bin.ReadFloat()}", NodeType.StructLeafFloat)
            { Length = 4 };
    }

    public static BinInterpNode MakeFloatNodeConditional(EndianReader bin, string name, bool create)
    {
        if (create)
        {
            return new BinInterpNode(bin.Position, $"{name}: {bin.ReadFloat()}", NodeType.StructLeafFloat)
                { Length = 4 };
        }

        return null;
    }

    public static BinInterpNode MakeNameNode(EndianReader bin, string name, IMEPackage pcc) => new BinInterpNode(bin.Position,
        $"{name}: {bin.ReadNameReference(pcc).Instanced}", NodeType.StructLeafName) { Length = 8 };

    public static BinInterpNode MakeNameNode(EndianReader bin, string name, IMEPackage pcc, out NameReference nameRef)
    {
        long pos = bin.Position;
        nameRef = bin.ReadNameReference(pcc);
        return new BinInterpNode(pos, $"{name}: {nameRef.Instanced}", NodeType.StructLeafName) { Length = 8 };
    }

    public static BinInterpNode MakeEntryNode(EndianReader bin, string name, IMEPackage pcc)
    {
        return new BinInterpNode(bin.Position, $"{name}: {MakeEntryNodeString(bin, pcc)}", NodeType.StructLeafObject)
            { Length = 4 };
    }

    public static BinInterpNode MakeEntryNode(EndianReader bin, string name, IMEPackage pcc, out int uIndex)
    {
        return new BinInterpNode(bin.Position, $"{name}: {MakeEntryNodeString(bin, pcc, out uIndex)}", NodeType.StructLeafObject) { Length = 4 };
    }
    
    public static string MakeEntryNodeString(EndianReader bin, IMEPackage pcc)
    {
        var uIndex = bin.ReadInt32();
        return $"#{uIndex} {pcc.GetEntryString(uIndex)}";
    }
    
    public static string MakeEntryNodeString(EndianReader bin, IMEPackage pcc, out int uIndex)
    {
        uIndex = bin.ReadInt32();
        return $"#{uIndex} {pcc.GetEntryString(uIndex)}";
    }

    public static BinInterpNode MakeArrayNode(int count, EndianReader bin, string name, Func<int, BinInterpNode> selector, bool isExpanded = false)
    {
        return new BinInterpNode(bin.Position, $"{name} ({count})")
        {
            IsExpanded = isExpanded,
            Items = ReadList(count, selector)
        };
    }
    
    public static BinInterpNode MakeArrayNode(EndianReader bin, string name, Func<int, BinInterpNode> selector, bool isExpanded = false,
        BinInterpNode.ArrayPropertyChildAddAlgorithm arrayAddAlgo = BinInterpNode.ArrayPropertyChildAddAlgorithm.None)
    {
        int count;
        return new BinInterpNode(bin.Position, $"{name} ({count = bin.ReadInt32()})")
        {
            IsExpanded = isExpanded,
            Items = ReadList(count, selector),
            ArrayAddAlgorithm = arrayAddAlgo,
            Length = 4
        };
    }

    public static BinInterpNode MakeArrayNodeByteCount(EndianReader bin, string name, Func<int, BinInterpNode> selector, bool isExpanded = false,
        BinInterpNode.ArrayPropertyChildAddAlgorithm arrayAddAlgo = BinInterpNode.ArrayPropertyChildAddAlgorithm.None)
    {
        int count;
        return new BinInterpNode(bin.Position, $"{name} ({count = bin.ReadByte()})")
        {
            IsExpanded = isExpanded,
            Items = ReadList(count, selector),
            ArrayAddAlgorithm = arrayAddAlgo,
            Length = 1
        };
    }

    public static BinInterpNode MakeArrayNodeInt16Count(EndianReader bin, string name, Func<int, BinInterpNode> selector, bool isExpanded = false,
        BinInterpNode.ArrayPropertyChildAddAlgorithm arrayAddAlgo = BinInterpNode.ArrayPropertyChildAddAlgorithm.None)
    {
        int count;
        return new BinInterpNode(bin.Position, $"{name} ({count = bin.ReadInt16()})")
        {
            IsExpanded = isExpanded,
            Items = ReadList(count, selector),
            ArrayAddAlgorithm = arrayAddAlgo,
            Length = 2
        };
    }
    
    public static BinInterpNode MakeByteArrayNode(EndianReader bin, string name)
    {
        int pos = (int)bin.Position;
        int count = bin.ReadInt32();
        SafeSkip(bin, count);
        return new BinInterpNode(pos, $"{name} ({count} bytes)") { Length = count + 4 };
    }

    public static void SafeSkip(EndianReader bin, long count)
    {
        if (count < 0 || count > bin.Length - bin.Position)
        {
            throw new EndOfStreamException($"Invalid skip length {count} at offset 0x{bin.Position:X8} (remaining: {bin.Length - bin.Position}).");
        }
        bin.Skip(count);
    }

    public static BinInterpNode MakePackedNormalNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position,
            $"{name}: (X: {bin.ReadByte() / 127.5f - 1}, Y: {bin.ReadByte() / 127.5f - 1}, Z: {bin.ReadByte() / 127.5f - 1}, W: {bin.ReadByte() / 127.5f - 1})")
        {
            Length = 4
        };

    public static BinInterpNode MakeVectorNodeEditable(EndianReader bin, string name, bool expanded = false)
    {
        var node = new BinInterpNode(bin.Position,
            $"{name}: (X: {bin.ReadFloat()}, Y: {bin.ReadFloat()}, Z: {bin.ReadFloat()})") { Length = 12 };
        bin.Position -= 12;
        node.Items.Add(MakeFloatNode(bin, "X"));
        node.Items.Add(MakeFloatNode(bin, "Y"));
        node.Items.Add(MakeFloatNode(bin, "Z"));
        node.IsExpanded = expanded;
        return node;
    }

    public static BinInterpNode MakeVector2DNodeEditable(EndianReader bin, string name, bool expanded = false)
    {
        var node = new BinInterpNode(bin.Position, $"{name}: (X: {bin.ReadFloat()}, Y: {bin.ReadFloat()})")
            { Length = 8 };
        bin.Position -= 8;
        node.Items.Add(MakeFloatNode(bin, "X"));
        node.Items.Add(MakeFloatNode(bin, "Y"));
        node.IsExpanded = expanded;
        return node;
    }

    public static BinInterpNode MakeVectorNode(EndianReader bin, string name)
    {
        var node = new BinInterpNode(bin.Position,
            $"{name}: (X: {bin.ReadFloat()}, Y: {bin.ReadFloat()}, Z: {bin.ReadFloat()})") { Length = 12 };
        bin.Position -= 12;
        node.Items.Add(MakeFloatNode(bin, "X"));
        node.Items.Add(MakeFloatNode(bin, "Y"));
        node.Items.Add(MakeFloatNode(bin, "Z"));
        return node;
    }

    public static BinInterpNode MakeQuatNode(EndianReader bin, string name)
    {
        var node = new BinInterpNode(bin.Position,
                $"{name}: (X: {bin.ReadFloat()}, Y: {bin.ReadFloat()}, Z: {bin.ReadFloat()}, W: {bin.ReadFloat()})")
            { Length = 16 };
        bin.Position -= 16;
        node.Items.Add(MakeFloatNode(bin, "X"));
        node.Items.Add(MakeFloatNode(bin, "Y"));
        node.Items.Add(MakeFloatNode(bin, "Z"));
        node.Items.Add(MakeFloatNode(bin, "W"));
        return node;
    }

    public static BinInterpNode MakeRotatorNode(EndianReader bin, string name)
    {
        var node = new BinInterpNode(bin.Position,
            $"{name}: (Pitch: {bin.ReadInt32()}, Yaw: {bin.ReadInt32()}, Roll: {bin.ReadInt32()})") { Length = 12 };
        bin.Position -= 12;
        node.Items.Add(MakeInt32Node(bin, "Pitch"));
        node.Items.Add(MakeInt32Node(bin, "Yaw"));
        node.Items.Add(MakeInt32Node(bin, "Roll"));
        return node;
    }

    public static BinInterpNode MakeBoxNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, name)
        {
            IsExpanded = true,
            Items =
            {
                MakeVectorNode(bin, "Min"),
                MakeVectorNode(bin, "Max"),
                new BinInterpNode(bin.Position, $"IsValid: {bin.ReadBoolByte()}")
            },
            Length = 25
        };

    public static BinInterpNode MakeVector2DNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: (X: {bin.ReadFloat()}, Y: {bin.ReadFloat()})") { Length = 8 };

    public static BinInterpNode MakeVector2DHalfNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: (X: {bin.ReadFloat16()}, Y: {bin.ReadFloat16()})") { Length = 4 };

    public static BinInterpNode MakeColorNode(EndianReader bin, string name)
    {
        return new BinInterpNode(bin.Position, $"{name}")
        {
            Length = 4,
            Items =
            {
                new BinInterpNode(bin.Position, $"B: {bin.ReadByte()}"),
                new BinInterpNode(bin.Position, $"G: {bin.ReadByte()}"),
                new BinInterpNode(bin.Position, $"R: {bin.ReadByte()}"),
                new BinInterpNode(bin.Position, $"A: {bin.ReadByte()}"),
            }
        };
    }

    public static BinInterpNode MakeBoxSphereBoundsNode(EndianReader bin, string name)
    {
        return new BinInterpNode(bin.Position, $"{name}")
        {
            Items =
            {
                MakeVectorNode(bin, "Origin"),
                MakeVectorNode(bin, "BoxExtent"),
                MakeFloatNode(bin, "SphereRadius")
            }
        };
    }

    public static BinInterpNode MakeGuidNode(EndianReader bin, string name) =>
        new BinInterpNode(bin.Position, $"{name}: {bin.ReadGuid()}", NodeType.Guid) { Length = 16 };

    public static BinInterpNode MakeMaterialGuidNode(EndianReader bin, string name,
        Dictionary<Guid, string> materialGuidMap = null)
    {
        var guid = bin.ReadGuid();
        var node = new BinInterpNode(bin.Position - 16, $"{name}: {guid}") { Length = 16 };

#if DEBUG
        if (materialGuidMap != null && materialGuidMap.TryGetValue(guid, out var matName))
        {
            node.Header += " " + matName;
        }
#endif

        node.Tag = NodeType.Guid;
        return node;
    }

    public static BinInterpNode MakeStringNode(EndianReader bin, string nodeName, MEGame game)
    {
        int pos = (int)bin.Position;
        int strLen = bin.ReadInt32();
        string str;
        int byteLen;
        if (strLen == 0)
        {
            str = "";
            byteLen = 0;
        }
        else if (strLen < 0)
        {
            if (strLen == int.MinValue)
            {
                throw new InvalidDataException($"Invalid Unicode string length {strLen} at offset 0x{pos:X8}.");
            }
            long unicodeByteLen = -(long)strLen * 2;
            if (unicodeByteLen > bin.Length - bin.Position)
            {
                throw new EndOfStreamException($"Unicode string length {unicodeByteLen} exceeds remaining stream at offset 0x{pos:X8}.");
            }
            byteLen = (int)unicodeByteLen;
            str = bin.BaseStream.ReadStringUnicodeNull(byteLen);
        }
        else
        {
            if (strLen > bin.Length - bin.Position)
            {
                throw new EndOfStreamException($"Latin-1 string length {strLen} exceeds remaining stream at offset 0x{pos:X8}.");
            }
            byteLen = strLen;
            str = bin.BaseStream.ReadStringLatin1Null(byteLen);
        }

        return new BinInterpNode(pos, $"{nodeName}: {str}", NodeType.StructLeafStr) { Length = byteLen + 4 };
    }

    public static BinInterpNode MakeStringUTF8Node(EndianReader bin, string nodeName)
    {
        int pos = (int)bin.Position;
        int strLen = bin.ReadInt32();
        if (strLen < 0 || strLen > bin.Length - bin.Position)
        {
            throw new EndOfStreamException($"UTF-8 string length {strLen} exceeds remaining stream at offset 0x{pos:X8}.");
        }
        string str = bin.BaseStream.ReadStringUtf8(strLen);
        return new BinInterpNode(pos, $"{nodeName}: {str}", NodeType.StructLeafStr) { Length = strLen + 4 };
    }

    public static BinInterpNode MakeSHANode(EndianReader bin, string name, out string sha)
    {
        long pos = bin.Position;
        var shaBytes = bin.ReadBytes(20);
        if (shaBytes.Length < 20)
        {
            throw new EndOfStreamException($"Unexpected end of stream reading 20-byte SHA at offset 0x{pos:X8}.");
        }
        sha = Convert.ToHexString(shaBytes).ToLowerInvariant();
        return new BinInterpNode(pos, $"{name}: {sha}") { Length = 20 };
    }

    public static List<ITreeItem> ReadList(int count, Func<int, ITreeItem> selector)
    {
        //sanity check. if this number is too small, feel free to increase
        if (count < 0 || count > 5097152)
        {
            throw new Exception($"Is this actually a list? {count} seems like an incorrect count");
        }
        var list = new List<ITreeItem>();
        try
        {
            for (int i = 0; i < count; i++)
            {
                list.Add(selector(i));
            }
        }
        catch (Exception ex)
        {
            list.Add(new BinInterpNode { Header = $"Error reading binary data: {ex}" });
        }

        return list;
    }
    
    public static BinInterpNode MakeByteEnumNode<T>(EndianReader bin, string name) where T : Enum
    {
        long pos = bin.Position;
        var value = bin.ReadByte();
        string parsedValue = FormatEnumValue<T>(value);
        return new BinInterpNode(pos, $"{name}: {parsedValue}") { Length = 1 };
    }

    public static BinInterpNode MakeUInt32EnumNode<T>(EndianReader bin, string name) where T : Enum
    {
        long pos = bin.Position;
        var value = bin.ReadUInt32();
        string parsedValue = FormatEnumValue<T>(value);
        return new BinInterpNode(pos, $"{name}: {parsedValue}") { Length = 4 };
    }

    private static string FormatEnumValue<T>(object rawValue) where T : Enum
    {
        Type enumType = typeof(T);
        if (enumType.IsDefined(typeof(FlagsAttribute), false))
        {
            return Enum.Format(enumType, Enum.ToObject(enumType, rawValue), "G");
        }
        var parsedValue = Enum.GetName(enumType, rawValue);
        return string.IsNullOrEmpty(parsedValue) ? "None" : parsedValue;
    }
}