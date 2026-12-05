using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    /// <summary>
    /// Decides from the raw property headers whether <see cref="ExportEntry.GetProperties"/> could return a
    /// <see cref="StringRefProperty"/> (directly, inside a struct, or as an array element) for an export.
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
            public static readonly ImmutableStructLayout Unsupported = new(false, 0, []);

            public ImmutableStructLayout(bool supported, int size, int[] enumValueOffsets)
            {
                Supported = supported;
                Size = size;
                EnumValueOffsets = enumValueOffsets;
            }

            /// <summary>False if the struct can hold a string ref, or its binary size is not fixed.</summary>
            public bool Supported { get; }
            /// <summary>Bytes <see cref="PropertyCollection"/> reads for one value of this struct.</summary>
            public int Size { get; }
            /// <summary>Offsets of enum values, whose name index must be valid (an invalid one throws in DEBUG builds).</summary>
            public int[] EnumValueOffsets { get; }
        }

        private static readonly ConcurrentDictionary<(MEGame, string), ImmutableStructLayout> ImmutableLayouts = new();

        /// <summary>
        /// Returns false only if parsing <paramref name="export"/>'s properties is certain to produce no <see cref="StringRefProperty"/>.
        /// </summary>
        public static bool MayContainStringRefs(ExportEntry export)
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

            ReadOnlySpan<byte> data = export.DataReadOnly;
            int pos = export.GetPropertyStart();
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
            var enumValueOffsets = new List<int>();
            foreach (Property template in defaults)
            {
                switch (template.PropType)
                {
                    case PropertyType.FloatProperty:
                    case PropertyType.IntProperty:
                    case PropertyType.ObjectProperty:
                    case PropertyType.InterfaceProperty:
                    case PropertyType.ComponentProperty:
                        size += 4;
                        break;
                    case PropertyType.NameProperty:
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

            return new ImmutableStructLayout(true, size, enumValueOffsets.ToArray());
        }

        private static int Read(ReadOnlySpan<byte> data, int offset) => MemoryMarshal.Read<int>(data[offset..]);
    }
}
