using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    /// <summary>
    /// Fast per-package name-index lookup tables built once per package so the hot property walk
    /// compares integer indices and 1-byte enum values instead of hashing or switching on strings.
    /// </summary>
    internal sealed class PackageNameTableInfo
    {
        public readonly byte[] PropTypeByNameIdx;
        public readonly bool[] IsTagReferenceName;
        public readonly bool HasTagReferenceNames;
        public readonly int NoneNameIdx;
        public readonly int TagNameIdx;

        public PackageNameTableInfo(IMEPackage package)
        {
            IReadOnlyList<string> names = package.Names;
            int count = names.Count;
            PropTypeByNameIdx = new byte[count];
            IsTagReferenceName = new bool[count];
            int noneIdx = -1;
            int tagIdx = -1;
            bool hasTagRef = false;

            for (int i = 0; i < count; i++)
            {
                string name = names[i];
                if (name == "None")
                {
                    noneIdx = i;
                }
                else if (string.Equals(name, "Tag", StringComparison.OrdinalIgnoreCase))
                {
                    tagIdx = i;
                }
                else
                {
                    if (name.Contains("Tag", StringComparison.OrdinalIgnoreCase))
                    {
                        IsTagReferenceName[i] = true;
                        hasTagRef = true;
                    }

                    byte propType = name switch
                    {
                        "IntProperty" => (byte)FastPropType.Int,
                        "FloatProperty" => (byte)FastPropType.Float,
                        "ObjectProperty" => (byte)FastPropType.Object,
                        "InterfaceProperty" => (byte)FastPropType.Interface,
                        "ComponentProperty" => (byte)FastPropType.Component,
                        "NameProperty" => (byte)FastPropType.Name,
                        "DelegateProperty" => (byte)FastPropType.Delegate,
                        "BioMask4Property" => (byte)FastPropType.BioMask4,
                        "BoolProperty" => (byte)FastPropType.Bool,
                        "StrProperty" => (byte)FastPropType.Str,
                        "ByteProperty" => (byte)FastPropType.Byte,
                        "StructProperty" => (byte)FastPropType.Struct,
                        "ArrayProperty" => (byte)FastPropType.Array,
                        _ => (byte)FastPropType.Other
                    };
                    PropTypeByNameIdx[i] = propType;
                }
            }

            NoneNameIdx = noneIdx;
            TagNameIdx = tagIdx;
            HasTagReferenceNames = hasTagRef;
        }
    }

    internal enum FastPropType : byte
    {
        Other = 0,
        Int = 1,
        Float = 2,
        Object = 3,
        Interface = 4,
        Component = 5,
        Name = 6,
        Delegate = 7,
        BioMask4 = 8,
        Bool = 9,
        Str = 10,
        Byte = 11,
        Struct = 12,
        Array = 13
    }

    internal struct ExportPropertyWalkResult
    {
        public int PropsEnd;
        public bool HasTopLevelTagProperty;
        public bool MayContainStringRefs;
        public bool HasTagRefCandidate;
        public bool TagNeedsFallback;
    }

    /// <summary>
    /// Decides from the raw property headers whether <see cref="ExportEntry.GetProperties"/> could return a
    /// <see cref="StringRefProperty"/> (directly, inside a struct, or as an array element) for an export,
    /// and in the unified scan pass simultaneously collects top-level class properties and tag/object references.
    /// <para>
    /// Fully parsing the properties of every export is one of the most expensive parts of database generation,
    /// and fewer than 1% of exports contain a string ref. This probe walks the same tags
    /// <see cref="PropertyCollection.ReadProps"/> would read, makes only the type lookups it would make (with the same arguments),
    /// and answers "no" only when it can prove the parse would produce no string ref.
    /// Anything it cannot prove (inconsistent sizes, broken or unusual data, a type lookup that misses and would make
    /// the parser generate class info, non-PC or big-endian packages) answers "maybe", and the caller parses as before.
    /// </para>
    /// </summary>
    internal static class StringRefPropertyProbe
    {
        private const int MaxDepth = 32;

        private sealed class ImmutableStructLayout
        {
            public static readonly ImmutableStructLayout Unsupported = new(false, 0, [], true);

            public ImmutableStructLayout(bool supported, int size, int[] enumValueOffsets, bool hasTagOrObjectCandidate)
            {
                Supported = supported;
                Size = size;
                EnumValueOffsets = enumValueOffsets;
                HasTagOrObjectCandidate = hasTagOrObjectCandidate;
            }

            /// <summary>False if the struct can hold a string ref, or its binary size is not fixed.</summary>
            public bool Supported { get; }
            /// <summary>Bytes <see cref="PropertyCollection"/> reads for one value of this struct.</summary>
            public int Size { get; }
            /// <summary>Offsets of enum values, whose name index must be valid (an invalid one throws in DEBUG builds).</summary>
            public int[] EnumValueOffsets { get; }
            /// <summary>True if the struct contains any Object/Interface/Component/Delegate/Name/Str field that TagScanner inspects.</summary>
            public bool HasTagOrObjectCandidate { get; }
        }

        private static readonly ConcurrentDictionary<(MEGame, string), ImmutableStructLayout> ImmutableLayouts = new();

        /// <summary>
        /// Single-pass walk over an export's raw property bytes that simultaneously:
        /// 1. Collects top-level (nameIdx, num, typeIdx) pairs for <see cref="ClassScanner"/>.
        /// 2. Detects top-level "Tag" and records PropsEnd.
        /// 3. Proves whether the export can contain any <see cref="StringRefProperty"/> for <see cref="TlkScanner"/>.
        /// 4. When <paramref name="collectTagCandidates"/> is true, extracts exact tag-reference property hits and
        ///    referenced export UIndexes for <see cref="TagScanner"/>, eliminating byte-by-byte scanning and false positives.
        /// </summary>
        public static ExportPropertyWalkResult WalkExportProperties(
            ExportEntry export,
            ReadOnlySpan<byte> data,
            int propStart,
            PackageNameTableInfo nameTable,
            Dictionary<long, int> localClassProperties,
            bool collectTagCandidates,
            List<int> tagObjRefs)
        {
            IMEPackage pcc = export.FileRef;
            MEGame game = pcc.Game;
            bool isNative = pcc.Endian.IsNative;
            bool modernEngineVersion = game >= MEGame.ME3 || pcc.Platform == MEPackage.GamePlatform.PS3;
            bool isDefault = export.IsDefaultObject;
            int nameCount = nameTable.PropTypeByNameIdx.Length;
            int exportCount = pcc.ExportCount;

            bool checkStringRef = !isDefault
                                  && pcc.Platform == MEPackage.GamePlatform.PC
                                  && isNative
                                  && export.SuperClass is not ExportEntry
                                  && export.ClassName != "ScriptStruct";
            bool mayContainStringRefs = !isDefault && !checkStringRef;

            bool checkTags = collectTagCandidates && isNative && pcc.Platform == MEPackage.GamePlatform.PC;
            bool tagNeedsFallback = collectTagCandidates && !checkTags;
            bool hasTagRefCandidate = false;
            bool hasTopLevelTag = false;
            int propsEnd = -1;

            if (propStart < 0 || propStart > data.Length)
            {
                return new ExportPropertyWalkResult
                {
                    PropsEnd = -1,
                    HasTopLevelTagProperty = false,
                    MayContainStringRefs = !isDefault,
                    HasTagRefCandidate = false,
                    TagNeedsFallback = collectTagCandidates
                };
            }

            if (!isNative)
            {
                // Non-native endian (console packages): byte-swap int32 reads and validate bounds.
                static int ReadReversedInt32(ReadOnlySpan<byte> buf, int offset) =>
                    BinaryPrimitives.ReverseEndianness(MemoryMarshal.Read<int>(buf[offset..]));

                int posNonNative = propStart;
                while (posNonNative >= 0 && posNonNative + 8 <= data.Length)
                {
                    int nIdx = ReadReversedInt32(data, posNonNative);
                    string pName = pcc.GetNameEntry(nIdx);
                    posNonNative += 4;
                    if (pName == "") break;
                    if (pName == "None")
                    {
                        propsEnd = posNonNative + 4;
                        break;
                    }
                    if (nIdx == nameTable.TagNameIdx) hasTopLevelTag = true;
                    int num = ReadReversedInt32(data, posNonNative);
                    posNonNative += 4;
                    if (posNonNative + 16 > data.Length) break;
                    int tIdx = ReadReversedInt32(data, posNonNative);
                    string pType = pcc.GetNameEntry(tIdx);
                    posNonNative += 8;
                    int sz = ReadReversedInt32(data, posNonNative);
                    int extraNonNative = pType switch
                    {
                        "StructProperty" => 8,
                        "BoolProperty" => modernEngineVersion ? 1 : 4,
                        "ByteProperty" => modernEngineVersion ? 8 : 0,
                        _ => 0
                    };
                    if (sz < 0 || (long)posNonNative + 8 + extraNonNative + sz > data.Length) break;
                    posNonNative += 8 + extraNonNative + sz;
                    if ((uint)nIdx < (uint)nameCount && (uint)tIdx < (uint)nameCount)
                    {
                        localClassProperties.TryAdd(((long)nIdx << 32) | (uint)num, tIdx);
                    }
                }

                return new ExportPropertyWalkResult
                {
                    PropsEnd = propsEnd,
                    HasTopLevelTagProperty = hasTopLevelTag,
                    MayContainStringRefs = !isDefault,
                    HasTagRefCandidate = false,
                    TagNeedsFallback = collectTagCandidates
                };
            }

            int pos = propStart;
            int limit = data.Length;
            byte[] propTypeMap = nameTable.PropTypeByNameIdx;
            bool[] isTagRefMap = nameTable.IsTagReferenceName;
            int noneIdx = nameTable.NoneNameIdx;
            int tagIdx = nameTable.TagNameIdx;
            string enclosingClass = export.ClassName;
            bool reachedNone = false;

            while (pos + 8 <= limit)
            {
                int nameIdx = Read(data, pos);
                if ((uint)nameIdx >= (uint)nameCount)
                {
                    // broken properties (GetNameEntry returns "")
                    if (checkStringRef) mayContainStringRefs = true;
                    if (checkTags) tagNeedsFallback = true;
                    break;
                }

                if (nameIdx == noneIdx)
                {
                    propsEnd = pos + 8;
                    reachedNone = true;
                    break;
                }

                if (nameIdx == tagIdx)
                {
                    hasTopLevelTag = true;
                }

                int propNumber = Read(data, pos + 4);
                if (pos + 20 >= limit)
                {
                    // broken properties (matches ClassScanner's pos+12 >= data.Length after advancing 8)
                    if (checkStringRef) mayContainStringRefs = true;
                    if (checkTags) tagNeedsFallback = true;
                    break;
                }

                int typeIdx = Read(data, pos + 8);
                int size = Read(data, pos + 16);
                int valueStart = pos + 24;

                bool validTypeIdx = (uint)typeIdx < (uint)nameCount;
                FastPropType propType = validTypeIdx ? (FastPropType)propTypeMap[typeIdx] : FastPropType.Other;

                // Record for ClassScanner (mirrors original ClassScanner exactly)
                if (validTypeIdx)
                {
                    localClassProperties.TryAdd(((long)nameIdx << 32) | (uint)propNumber, typeIdx);
                }

                int extra = propType switch
                {
                    FastPropType.Struct => 8,
                    FastPropType.Bool => modernEngineVersion ? 1 : 4,
                    FastPropType.Byte => modernEngineVersion ? 8 : 0,
                    _ => 0
                };

                if (size < 0 || (long)valueStart + extra + size > limit)
                {
                    if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                    if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    break;
                }

                int nextPos = valueStart + size + extra;

                if (checkStringRef || checkTags)
                {
                    if (!validTypeIdx)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    else
                    {
                        ProcessPropertyValue(
                            export, pcc, game, data, limit, nameTable, enclosingClass,
                            nameIdx, propNumber, propType, valueStart, size, 0,
                            ref checkStringRef, ref mayContainStringRefs,
                            ref checkTags, ref hasTagRefCandidate, ref tagNeedsFallback,
                            tagObjRefs, exportCount);
                    }
                }

                pos = nextPos;
            }

            if (!reachedNone)
            {
                if (checkStringRef) mayContainStringRefs = true;
                if (checkTags) tagNeedsFallback = true;
            }

            return new ExportPropertyWalkResult
            {
                PropsEnd = propsEnd,
                HasTopLevelTagProperty = hasTopLevelTag,
                MayContainStringRefs = mayContainStringRefs,
                HasTagRefCandidate = hasTagRefCandidate,
                TagNeedsFallback = tagNeedsFallback
            };
        }

        private static void ProcessPropertyValue(
            ExportEntry export,
            IMEPackage pcc,
            MEGame game,
            ReadOnlySpan<byte> data,
            int limit,
            PackageNameTableInfo nameTable,
            string enclosingType,
            int nameIdx,
            int propNumber,
            FastPropType propType,
            int valueStart,
            int size,
            int depth,
            ref bool checkStringRef,
            ref bool mayContainStringRefs,
            ref bool checkTags,
            ref bool hasTagRefCandidate,
            ref bool tagNeedsFallback,
            List<int> tagObjRefs,
            int exportCount)
        {
            switch (propType)
            {
                case FastPropType.Int:
                case FastPropType.Float:
                    if (size != 4)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    break;
                case FastPropType.Object:
                case FastPropType.Interface:
                case FastPropType.Component:
                    if (size != 4)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    else if (checkTags)
                    {
                        int objUIndex = Read(data, valueStart);
                        if (objUIndex > 0 && objUIndex <= exportCount)
                        {
                            tagObjRefs.Add(objUIndex);
                        }
                    }
                    break;
                case FastPropType.Name:
                    if (size != 8)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    else if (checkTags && nameTable.IsTagReferenceName[nameIdx])
                    {
                        hasTagRefCandidate = true;
                    }
                    break;
                case FastPropType.Delegate:
                    if (size != 12)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    else if (checkTags)
                    {
                        int objUIndex = Read(data, valueStart);
                        if (objUIndex > 0 && objUIndex <= exportCount)
                        {
                            tagObjRefs.Add(objUIndex);
                        }
                    }
                    break;
                case FastPropType.BioMask4:
                    if (size != 1)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    break;
                case FastPropType.Bool:
                    if (size != 0)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    break;
                case FastPropType.Str:
                    if (valueStart + 4 > limit || StrPropertyLength(Read(data, valueStart)) != size)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    }
                    else if (checkTags && nameTable.IsTagReferenceName[nameIdx])
                    {
                        hasTagRefCandidate = true;
                    }
                    break;
                case FastPropType.Byte:
                    if (size != 1)
                    {
                        if (size != 8)
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                            break;
                        }

                        int enumValueOffset = valueStart;
                        if (game is MEGame.ME3 or MEGame.LE1 or MEGame.LE2 or MEGame.LE3 or MEGame.LMP or MEGame.UDK)
                        {
                            enumValueOffset += 8;
                        }
                        else if (GlobalUnrealObjectInfo.GetEnumType(game, new NameReference(pcc.Names[nameIdx], propNumber), enclosingType) is null)
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                            break;
                        }

                        if (enumValueOffset + 8 > limit || !pcc.IsName(Read(data, enumValueOffset)))
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        }
                    }
                    break;
                case FastPropType.Struct:
                {
                    if (valueStart + 8 > limit)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        break;
                    }

                    int structNameIdx = Read(data, valueStart);
                    if (!pcc.IsName(structNameIdx))
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        break;
                    }

                    string structType = pcc.Names[structNameIdx];
                    int structStart = valueStart + 8;
                    int structEnd = structStart + size;
                    if (structEnd > limit)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        break;
                    }

                    if (GlobalUnrealObjectInfo.IsImmutable(structType, game))
                    {
                        ImmutableStructLayout layout = GetImmutableLayout(export, structType);
                        if (!layout.Supported || layout.Size != size || !EnumValuesAreNames(pcc, data, structStart, layout))
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        }
                        else if (checkTags && layout.HasTagOrObjectCandidate)
                        {
                            tagNeedsFallback = true;
                            checkTags = false;
                        }
                    }
                    else
                    {
                        int structPos = structStart;
                        if (!WalkNestedTaggedProperties(
                                export, pcc, game, data, ref structPos, structEnd, nameTable, structType, depth + 1,
                                ref checkStringRef, ref mayContainStringRefs,
                                ref checkTags, ref hasTagRefCandidate, ref tagNeedsFallback,
                                tagObjRefs, exportCount)
                            || structPos != structEnd)
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        }
                    }
                    break;
                }
                case FastPropType.Array:
                {
                    WalkArrayValue(
                        export, pcc, game, data, nameTable, nameIdx, new NameReference(pcc.Names[nameIdx], propNumber),
                        enclosingType, valueStart, size, depth,
                        ref checkStringRef, ref mayContainStringRefs,
                        ref checkTags, ref hasTagRefCandidate, ref tagNeedsFallback,
                        tagObjRefs, exportCount);
                    break;
                }
                default:
                    // StringRefProperty, or a type the walk does not model.
                    if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                    if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    break;
            }
        }

        private static bool WalkNestedTaggedProperties(
            ExportEntry export,
            IMEPackage pcc,
            MEGame game,
            ReadOnlySpan<byte> data,
            ref int pos,
            int limit,
            PackageNameTableInfo nameTable,
            string enclosingType,
            int depth,
            ref bool checkStringRef,
            ref bool mayContainStringRefs,
            ref bool checkTags,
            ref bool hasTagRefCandidate,
            ref bool tagNeedsFallback,
            List<int> tagObjRefs,
            int exportCount)
        {
            if (depth > MaxDepth)
            {
                return false;
            }

            int nameCount = nameTable.PropTypeByNameIdx.Length;
            byte[] propTypeMap = nameTable.PropTypeByNameIdx;
            int noneIdx = nameTable.NoneNameIdx;
            bool modernEngineVersion = game >= MEGame.ME3;

            while (true)
            {
                if (pos + 8 > limit)
                {
                    return false;
                }

                int nameIdx = Read(data, pos);
                if ((uint)nameIdx >= (uint)nameCount)
                {
                    return false;
                }

                if (nameIdx == noneIdx)
                {
                    pos += 8;
                    return true;
                }

                if (pos + 24 > limit)
                {
                    return false;
                }

                int propNumber = Read(data, pos + 4);
                int typeIdx = Read(data, pos + 8);
                int size = Read(data, pos + 16);
                int valueStart = pos + 24;
                if ((uint)typeIdx >= (uint)nameCount || size < 0 || size > limit - valueStart)
                {
                    return false;
                }

                FastPropType propType = (FastPropType)propTypeMap[typeIdx];
                int extra = propType switch
                {
                    FastPropType.Struct => 8,
                    FastPropType.Bool => modernEngineVersion ? 1 : 4,
                    FastPropType.Byte => modernEngineVersion ? 8 : 0,
                    _ => 0
                };
                int nextPos = valueStart + size + extra;
                if (nextPos > limit)
                {
                    return false;
                }

                ProcessPropertyValue(
                    export, pcc, game, data, limit, nameTable, enclosingType,
                    nameIdx, propNumber, propType, valueStart, size, depth,
                    ref checkStringRef, ref mayContainStringRefs,
                    ref checkTags, ref hasTagRefCandidate, ref tagNeedsFallback,
                    tagObjRefs, exportCount);

                if (!checkStringRef && !checkTags)
                {
                    return false;
                }

                pos = nextPos;
            }
        }

        private static void WalkArrayValue(
            ExportEntry export,
            IMEPackage pcc,
            MEGame game,
            ReadOnlySpan<byte> data,
            PackageNameTableInfo nameTable,
            int nameIdx,
            NameReference propName,
            string enclosingType,
            int valueStart,
            int size,
            int depth,
            ref bool checkStringRef,
            ref bool mayContainStringRefs,
            ref bool checkTags,
            ref bool hasTagRefCandidate,
            ref bool tagNeedsFallback,
            List<int> tagObjRefs,
            int exportCount)
        {
            int valueEnd = valueStart + size;
            if (size < 4)
            {
                if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                return;
            }

            PropertyInfo propertyInfo = GlobalUnrealObjectInfo.GetPropertyInfo(game, propName, enclosingType);
            if (propertyInfo is null)
            {
                if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                return;
            }

            int count = Read(data, valueStart);
            if (count < 0)
            {
                if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                return;
            }

            long elementsStart = valueStart + 4;
            long consumed;
            switch (GlobalUnrealObjectInfo.GetArrayType(game, propName, enclosingType))
            {
                case ArrayType.Object:
                    consumed = 4L * count;
                    if (elementsStart + consumed > valueEnd)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        return;
                    }
                    if (checkTags)
                    {
                        int elemPos = (int)elementsStart;
                        for (int i = 0; i < count; i++)
                        {
                            int objUIndex = Read(data, elemPos + i * 4);
                            if (objUIndex > 0 && objUIndex <= exportCount)
                            {
                                tagObjRefs.Add(objUIndex);
                            }
                        }
                    }
                    break;
                case ArrayType.Int:
                case ArrayType.Float:
                    consumed = 4L * count;
                    break;
                case ArrayType.Name:
                    consumed = 8L * count;
                    if (checkTags && count > 0 && nameTable.IsTagReferenceName[nameIdx])
                    {
                        hasTagRefCandidate = true;
                    }
                    break;
                case ArrayType.Bool:
                case ArrayType.Byte:
                    consumed = count;
                    break;
                case ArrayType.Enum:
                {
                    if (GlobalUnrealObjectInfo.GetEnumType(game, propName, enclosingType) is null)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        return;
                    }

                    consumed = 8L * count;
                    if (elementsStart + consumed > valueEnd)
                    {
                        if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                        if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                        return;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        if (!pcc.IsName(Read(data, (int)elementsStart + i * 8)))
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                            return;
                        }
                    }
                    break;
                }
                case ArrayType.String:
                {
                    long stringPos = elementsStart;
                    for (int i = 0; i < count; i++)
                    {
                        if (stringPos + 4 > valueEnd)
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                            return;
                        }

                        stringPos += StrPropertyLength(Read(data, (int)stringPos));
                    }
                    consumed = stringPos - elementsStart;
                    if (checkTags && count > 0 && nameTable.IsTagReferenceName[nameIdx])
                    {
                        hasTagRefCandidate = true;
                    }
                    break;
                }
                case ArrayType.Struct:
                {
                    string structType = propertyInfo.Reference;
                    if (GlobalUnrealObjectInfo.IsImmutable(structType, game))
                    {
                        ImmutableStructLayout layout = GetImmutableLayout(export, structType);
                        if (!layout.Supported)
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                            return;
                        }

                        consumed = (long)layout.Size * count;
                        if (elementsStart + consumed > valueEnd)
                        {
                            if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                            if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                            return;
                        }

                        if (layout.EnumValueOffsets.Length > 0)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                if (!EnumValuesAreNames(pcc, data, (int)elementsStart + i * layout.Size, layout))
                                {
                                    if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                                    if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                                    return;
                                }
                            }
                        }

                        if (checkTags && count > 0 && layout.HasTagOrObjectCandidate)
                        {
                            tagNeedsFallback = true;
                            checkTags = false;
                        }
                    }
                    else
                    {
                        int elementPos = (int)elementsStart;
                        for (int i = 0; i < count; i++)
                        {
                            int elementStart = elementPos;
                            if (!WalkNestedTaggedProperties(
                                    export, pcc, game, data, ref elementPos, valueEnd, nameTable, structType, depth + 1,
                                    ref checkStringRef, ref mayContainStringRefs,
                                    ref checkTags, ref hasTagRefCandidate, ref tagNeedsFallback,
                                    tagObjRefs, exportCount))
                            {
                                if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                                if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                                return;
                            }

                            if (elementPos - elementStart == 8)
                            {
                                if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                                if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                                return;
                            }
                        }
                        consumed = elementPos - elementsStart;
                    }
                    break;
                }
                default:
                    if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                    if (checkTags) { tagNeedsFallback = true; checkTags = false; }
                    return;
            }

            if (elementsStart + consumed > valueEnd)
            {
                if (checkStringRef) { mayContainStringRefs = true; checkStringRef = false; }
                if (checkTags) { tagNeedsFallback = true; checkTags = false; }
            }
        }

        /// <summary>
        /// Returns false only if parsing <paramref name="export"/>'s properties is certain to produce no <see cref="StringRefProperty"/>.
        /// </summary>
        public static bool MayContainStringRefs(ExportEntry export)
        {
            if (export.IsClass)
            {
                return false;
            }
            return MayContainStringRefs(export, export.DataReadOnly, export.GetPropertyStart());
        }

        public static bool MayContainStringRefs(ExportEntry export, ReadOnlySpan<byte> data, int pos)
        {
            if (export.IsClass)
            {
                // GetProperties returns an empty collection for class definitions.
                return false;
            }

            IMEPackage pcc = export.FileRef;
            if (export.IsDefaultObject
                || pcc.Platform != MEPackage.GamePlatform.PC
                || !pcc.Endian.IsNative
                || export.SuperClass is ExportEntry
                || export.ClassName == "ScriptStruct")
            {
                // Property lookups take different paths for these. Parse them as before.
                return true;
            }

            if (pos < 0 || pos > data.Length)
            {
                return true;
            }

            return !TryWalkTaggedProperties(export, data, ref pos, data.Length, export.ClassName, 0);
        }

        /// <summary>
        /// Walks tagged properties from <paramref name="pos"/> to their terminating None.
        /// Returns false if a string ref may be present or the data cannot be proven to parse the way it is walked here.
        /// </summary>
        private static bool TryWalkTaggedProperties(ExportEntry export, ReadOnlySpan<byte> data, ref int pos, int limit, string enclosingType, int depth)
        {
            if (depth > MaxDepth)
            {
                return false;
            }

            IMEPackage pcc = export.FileRef;
            MEGame game = pcc.Game;
            while (true)
            {
                if (pos + 8 > limit)
                {
                    return false;
                }

                int nameIdx = Read(data, pos);
                if (!pcc.IsName(nameIdx))
                {
                    return false;
                }

                string propName = pcc.GetNameEntry(nameIdx);
                if (propName == "None")
                {
                    pos += 8;
                    return true;
                }

                if (pos + 24 > limit)
                {
                    return false;
                }

                int propNumber = Read(data, pos + 4);
                int typeIdx = Read(data, pos + 8);
                int size = Read(data, pos + 16);
                int valueStart = pos + 24;
                if (!pcc.IsName(typeIdx) || size < 0 || size > limit - valueStart)
                {
                    return false;
                }

                switch (pcc.GetNameEntry(typeIdx))
                {
                    case "IntProperty":
                    case "FloatProperty":
                    case "ObjectProperty":
                    case "InterfaceProperty":
                    case "ComponentProperty":
                        if (size != 4) return false;
                        pos = valueStart + 4;
                        break;
                    case "NameProperty":
                        if (size != 8) return false;
                        pos = valueStart + 8;
                        break;
                    case "DelegateProperty":
                        if (size != 12) return false;
                        pos = valueStart + 12;
                        break;
                    case "BioMask4Property":
                        if (size != 1) return false;
                        pos = valueStart + 1;
                        break;
                    case "BoolProperty":
                        if (size != 0) return false;
                        pos = valueStart + (game >= MEGame.ME3 ? 1 : 4);
                        break;
                    case "StrProperty":
                    {
                        if (valueStart + 4 > limit || StrPropertyLength(Read(data, valueStart)) != size)
                        {
                            return false;
                        }
                        pos = valueStart + size;
                        break;
                    }
                    case "ByteProperty":
                        if (size == 1)
                        {
                            pos = valueStart + (game >= MEGame.ME3 ? 8 : 0) + 1;
                        }
                        else
                        {
                            if (size != 8)
                            {
                                return false;
                            }

                            int enumValueOffset = valueStart;
                            if (game is MEGame.ME3 or MEGame.LE1 or MEGame.LE2 or MEGame.LE3 or MEGame.LMP or MEGame.UDK)
                            {
                                // The enum type name is stored before the value.
                                enumValueOffset += 8;
                            }
                            else if (GlobalUnrealObjectInfo.GetEnumType(game, new NameReference(propName, propNumber), enclosingType) is null)
                            {
                                // The parser would generate class info to find the enum type.
                                return false;
                            }

                            if (enumValueOffset + 8 > limit || !pcc.IsName(Read(data, enumValueOffset)))
                            {
                                return false;
                            }
                            pos = enumValueOffset + 8;
                        }
                        break;
                    case "StructProperty":
                    {
                        if (valueStart + 8 > limit)
                        {
                            return false;
                        }

                        int structNameIdx = Read(data, valueStart);
                        if (!pcc.IsName(structNameIdx))
                        {
                            return false;
                        }

                        string structType = pcc.GetNameEntry(structNameIdx);
                        int structStart = valueStart + 8;
                        int structEnd = structStart + size;
                        if (structEnd > limit)
                        {
                            return false;
                        }

                        if (GlobalUnrealObjectInfo.IsImmutable(structType, game))
                        {
                            ImmutableStructLayout layout = GetImmutableLayout(export, structType);
                            if (!layout.Supported || layout.Size != size || !EnumValuesAreNames(pcc, data, structStart, layout))
                            {
                                return false;
                            }
                        }
                        else
                        {
                            int structPos = structStart;
                            if (!TryWalkTaggedProperties(export, data, ref structPos, structEnd, structType, depth + 1) || structPos != structEnd)
                            {
                                return false;
                            }
                        }

                        pos = structEnd;
                        break;
                    }
                    case "ArrayProperty":
                    {
                        if (!TryWalkArray(export, data, new NameReference(propName, propNumber), enclosingType, valueStart, size, depth))
                        {
                            return false;
                        }
                        pos = valueStart + size;
                        break;
                    }
                    default:
                        // StringRefProperty, or a type the walk does not model.
                        return false;
                }
            }
        }

        private static bool TryWalkArray(ExportEntry export, ReadOnlySpan<byte> data, NameReference propName, string enclosingType, int valueStart, int size, int depth)
        {
            IMEPackage pcc = export.FileRef;
            MEGame game = pcc.Game;
            int valueEnd = valueStart + size;
            if (size < 4)
            {
                return false;
            }

            // A failed lookup makes the parser generate class info from the package. Leave those to the parser.
            PropertyInfo propertyInfo = GlobalUnrealObjectInfo.GetPropertyInfo(game, propName, enclosingType);
            if (propertyInfo is null)
            {
                return false;
            }

            int count = Read(data, valueStart);
            if (count < 0)
            {
                return false;
            }

            long elementsStart = valueStart + 4;
            long consumed;
            switch (GlobalUnrealObjectInfo.GetArrayType(game, propName, enclosingType))
            {
                case ArrayType.Object:
                case ArrayType.Int:
                case ArrayType.Float:
                    consumed = 4L * count;
                    break;
                case ArrayType.Name:
                    consumed = 8L * count;
                    break;
                case ArrayType.Bool:
                case ArrayType.Byte:
                    consumed = count;
                    break;
                case ArrayType.Enum:
                {
                    if (GlobalUnrealObjectInfo.GetEnumType(game, propName, enclosingType) is null)
                    {
                        return false;
                    }

                    consumed = 8L * count;
                    if (elementsStart + consumed > valueEnd)
                    {
                        return false;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        if (!pcc.IsName(Read(data, (int)elementsStart + i * 8)))
                        {
                            return false;
                        }
                    }
                    break;
                }
                case ArrayType.String:
                {
                    long stringPos = elementsStart;
                    for (int i = 0; i < count; i++)
                    {
                        if (stringPos + 4 > valueEnd)
                        {
                            return false;
                        }

                        stringPos += StrPropertyLength(Read(data, (int)stringPos));
                    }
                    consumed = stringPos - elementsStart;
                    break;
                }
                case ArrayType.Struct:
                {
                    string structType = propertyInfo.Reference;
                    if (GlobalUnrealObjectInfo.IsImmutable(structType, game))
                    {
                        ImmutableStructLayout layout = GetImmutableLayout(export, structType);
                        if (!layout.Supported)
                        {
                            return false;
                        }

                        consumed = (long)layout.Size * count;
                        if (elementsStart + consumed > valueEnd)
                        {
                            return false;
                        }

                        if (layout.EnumValueOffsets.Length > 0)
                        {
                            for (int i = 0; i < count; i++)
                            {
                                if (!EnumValuesAreNames(pcc, data, (int)elementsStart + i * layout.Size, layout))
                                {
                                    return false;
                                }
                            }
                        }
                    }
                    else
                    {
                        int elementPos = (int)elementsStart;
                        for (int i = 0; i < count; i++)
                        {
                            int elementStart = elementPos;
                            if (!TryWalkTaggedProperties(export, data, ref elementPos, valueEnd, structType, depth + 1))
                            {
                                return false;
                            }

                            // An element holding only None parses to an empty collection, and the parser then throws
                            // reading its first property's offset, which changes where it continues reading.
                            if (elementPos - elementStart == 8)
                            {
                                return false;
                            }
                        }
                        consumed = elementPos - elementsStart;
                    }
                    break;
                }
                default:
                    // StringRef arrays, or anything the walk does not model.
                    return false;
            }

            // The parser skips to the end of the tagged size if it read less, but would read on past it if it read more.
            return elementsStart + consumed <= valueEnd;
        }

        /// <summary>
        /// Bytes <see cref="StrProperty"/> reads for a value whose length prefix is <paramref name="count"/>, including the prefix.
        /// </summary>
        private static long StrPropertyLength(int count) => 4L + count switch
        {
            < -1 => -2L * count,
            > 0 => count,
            -1 => 2,
            _ => 0
        };

        private static bool EnumValuesAreNames(IMEPackage pcc, ReadOnlySpan<byte> data, int structStart, ImmutableStructLayout layout)
        {
            foreach (int offset in layout.EnumValueOffsets)
            {
                if (!pcc.IsName(Read(data, structStart + offset)))
                {
                    return false;
                }
            }
            return true;
        }

        private static ImmutableStructLayout GetImmutableLayout(ExportEntry export, string structType)
        {
            MEGame game = export.FileRef.Game;
            if (ImmutableLayouts.TryGetValue((game, structType), out ImmutableStructLayout layout))
            {
                return layout;
            }

            layout = ComputeImmutableLayout(export, structType, 0);
            ImmutableLayouts.TryAdd((game, structType), layout);
            return layout;
        }

        /// <summary>
        /// Mirrors how PropertyCollection reads an immutable struct: one value per default struct property, in order.
        /// </summary>
        private static ImmutableStructLayout ComputeImmutableLayout(ExportEntry export, string structType, int depth)
        {
            MEGame game = export.FileRef.Game;
            if (depth > MaxDepth || structType is null || !GlobalUnrealObjectInfo.GetStructs(game).ContainsKey(structType))
            {
                return ImmutableStructLayout.Unsupported;
            }

            // Same arguments PropertyCollection.ReadImmutableStruct uses for a non-class export (transients stripped).
            PropertyCollection defaults = GlobalUnrealObjectInfo.getDefaultStructValue(game, structType, true, export.FileRef, null, false);
            if (defaults is null)
            {
                return ImmutableStructLayout.Unsupported;
            }

            int size = 0;
            bool hasTagOrObjectCandidate = false;
            var enumValueOffsets = new List<int>();
            foreach (Property template in defaults)
            {
                switch (template.PropType)
                {
                    case PropertyType.FloatProperty:
                    case PropertyType.IntProperty:
                        size += 4;
                        break;
                    case PropertyType.ObjectProperty:
                    case PropertyType.InterfaceProperty:
                    case PropertyType.ComponentProperty:
                        hasTagOrObjectCandidate = true;
                        size += 4;
                        break;
                    case PropertyType.NameProperty:
                        hasTagOrObjectCandidate = true;
                        size += 8;
                        break;
                    case PropertyType.BoolProperty:
                    case PropertyType.BioMask4Property:
                        size += 1;
                        break;
                    case PropertyType.ByteProperty:
                        if (template is EnumProperty)
                        {
                            enumValueOffsets.Add(size);
                            size += 8;
                        }
                        else
                        {
                            size += 1;
                        }
                        break;
                    case PropertyType.DelegateProperty:
                        hasTagOrObjectCandidate = true;
                        size += 12;
                        break;
                    case PropertyType.None:
                        break;
                    case PropertyType.StructProperty:
                    {
                        string nestedType = GlobalUnrealObjectInfo.GetPropertyInfo(game, template.Name, structType)?.Reference;
                        ImmutableStructLayout nested = ComputeImmutableLayout(export, nestedType, depth + 1);
                        if (!nested.Supported)
                        {
                            return ImmutableStructLayout.Unsupported;
                        }

                        if (nested.HasTagOrObjectCandidate)
                        {
                            hasTagOrObjectCandidate = true;
                        }

                        foreach (int offset in nested.EnumValueOffsets)
                        {
                            enumValueOffsets.Add(size + offset);
                        }
                        size += nested.Size;
                        break;
                    }
                    default:
                        // StringRefProperty, or a variable-length value (string, array).
                        return ImmutableStructLayout.Unsupported;
                }
            }

            return new ImmutableStructLayout(true, size, enumValueOffsets.ToArray(), hasTagOrObjectCandidate);
        }

        private static int Read(ReadOnlySpan<byte> data, int offset) => MemoryMarshal.Read<int>(data[offset..]);
    }
}
