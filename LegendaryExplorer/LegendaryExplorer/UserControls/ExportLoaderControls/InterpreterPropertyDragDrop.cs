using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using GongSolutions.Wpf.DragDrop;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using MessageBox = LegendaryExplorer.SharedUI.ThemedMessageBox;

namespace LegendaryExplorer.UserControls.ExportLoaderControls
{
    public sealed class PropertyDragPayload
    {
        public Property SourcePropertySnapshot { get; }
        public Property OriginalPropertyReference { get; }
        public UPropertyTreeViewEntry SourceNode { get; }
        public Property SourceParentProperty { get; }
        public int SourceArrayIndex { get; }
        public ExportEntry SourceExport { get; }
        public IMEPackage SourcePackage { get; }
        public InterpreterExportLoader SourceLoader { get; }
        public string DragDisplayName { get; }
        public string DragDisplayType { get; }

        public bool IsRootProperty => SourceParentProperty == null;
        public bool IsStructMember => SourceParentProperty is StructProperty;
        public bool IsArrayElement => SourceParentProperty is ArrayPropertyBase;
        public string SourceContainerTypeName => SourceParentProperty is StructProperty sp ? sp.StructType : SourceExport?.ClassName;

        public PropertyDragPayload(
            Property sourceProperty,
            ExportEntry sourceExport,
            Property sourceParentProperty = null,
            int sourceArrayIndex = -1,
            UPropertyTreeViewEntry sourceNode = null,
            InterpreterExportLoader sourceLoader = null)
        {
            OriginalPropertyReference = sourceProperty ?? throw new ArgumentNullException(nameof(sourceProperty));
            SourcePropertySnapshot = sourceProperty.DeepClone();
            SourcePropertySnapshot.InheritedFrom = null;
            SourceExport = sourceExport ?? throw new ArgumentNullException(nameof(sourceExport));
            SourcePackage = sourceExport.FileRef ?? throw new ArgumentNullException(nameof(sourceExport), "Source export must belong to a package.");
            SourceParentProperty = sourceParentProperty;
            SourceArrayIndex = sourceArrayIndex;
            SourceNode = sourceNode;
            SourceLoader = sourceLoader;
            DragDisplayName = BuildDisplayName(sourceProperty, sourceParentProperty, sourceArrayIndex, sourceNode);
            DragDisplayType = sourceNode?.PropertyType ?? FormatPropertyType(sourceProperty);
        }

        private static string BuildDisplayName(Property prop, Property parentProp, int arrayIndex, UPropertyTreeViewEntry sourceNode)
        {
            if (parentProp is ArrayPropertyBase arr)
            {
                string indexSuffix = arrayIndex >= 0 ? $"[{arrayIndex}]" : "[]";
                return $"{arr.Name.Instanced}{indexSuffix}";
            }

            if (parentProp is StructProperty sp)
            {
                string staticSuffix = prop.StaticArrayIndex > 0 ? $"[{prop.StaticArrayIndex}]" : "";
                return $"{sp.Name.Instanced}.{prop.Name.Instanced}{staticSuffix}";
            }

            if (!string.IsNullOrEmpty(prop.Name.Name))
            {
                string staticSuffix = prop.StaticArrayIndex > 0 ? $"[{prop.StaticArrayIndex}]" : "";
                return $"{prop.Name.Instanced}{staticSuffix}";
            }

            return sourceNode?.DisplayName?.TrimEnd(':') ?? prop.PropType.ToString();
        }

        private static string FormatPropertyType(Property prop) => prop switch
        {
            ArrayPropertyBase arrayProp => $"ArrayProperty - {arrayProp.Count} item{(arrayProp.Count != 1 ? "s" : "")}",
            StructProperty sp => $"{(sp.IsImmutable ? "Immutable " : "")}StructProperty({sp.StructType})",
            EnumProperty ep => $"EnumProperty ({ep.EnumType})",
            ObjectProperty op => op.InternalPropType.ToString(),
            _ => prop.PropType.ToString()
        };
    }

    internal enum PropertyDropKind
    {
        None,
        SetRootProperty,
        SetStructMemberProperty,
        ReplaceStructValue,
        ReplaceArrayValue,
        InsertArrayElement,
        SetObjectPropertyEntry,
        AppendObjectArrayEntry
    }

    internal sealed class PropertyDropPlan
    {
        public static readonly PropertyDropPlan None = new(PropertyDropKind.None);

        public PropertyDropKind Kind { get; init; }
        public UPropertyTreeViewEntry VisualTargetNode { get; init; }
        public StructProperty TargetStruct { get; init; }
        public ArrayPropertyBase TargetArray { get; init; }
        public ObjectProperty TargetObjectProperty { get; init; }
        public PropertyInfo TargetPropertyInfo { get; init; }
        public int InsertIndex { get; init; } = -1;
        public string ExpectedObjectType { get; init; }
        public bool UseInsertAdorner { get; init; }
        public bool IsValid => Kind != PropertyDropKind.None;

        public PropertyDropPlan(PropertyDropKind kind)
        {
            Kind = kind;
        }
    }

    internal sealed class PropertyDropResult
    {
        public bool Success { get; init; }
        public string StatusMessage { get; init; }
        public string ErrorMessage { get; init; }
        public List<EntryStringPair> RelinkIssues { get; init; } = [];
    }

    internal static class InterpreterPropertyDragDropHelper
    {
        internal static bool CanCrossPackageAssetPort(MEGame sourceGame, MEGame targetGame, bool isDebugBuild)
        {
            if (sourceGame == targetGame)
            {
                return true;
            }

            if (sourceGame == MEGame.UDK)
            {
                return true;
            }

            if (sourceGame.IsLEGame() == targetGame.IsLEGame())
            {
                return true;
            }

            return isDebugBuild;
        }

        internal static bool ContainsNonZeroObjectReference(Property prop)
        {
            switch (prop)
            {
                case ObjectProperty op:
                    return op.Value != 0;
                case DelegateProperty dp:
                    return dp.Value.ContainingObjectUIndex != 0;
                case StructProperty sp:
                    return sp.Properties != null && sp.Properties.Any(ContainsNonZeroObjectReference);
                case ArrayProperty<ObjectProperty> objArr:
                    return objArr.Any(op => op.Value != 0);
                case ArrayProperty<DelegateProperty> delArr:
                    return delArr.Any(dp => dp.Value.ContainingObjectUIndex != 0);
                case ArrayProperty<StructProperty> structArr:
                    return structArr.Any(sp => sp.Properties != null && sp.Properties.Any(ContainsNonZeroObjectReference));
                default:
                    return false;
            }
        }

        internal static PropertyInfo ResolvePropertyInfo(MEGame game, NameReference propName, string containingTypeName, ExportEntry containingExport = null)
        {
            if (string.IsNullOrEmpty(propName.Name) || propName == "None" || string.IsNullOrEmpty(containingTypeName))
            {
                return null;
            }

            PropertyInfo propInfo = GlobalUnrealObjectInfo.GetPropertyInfo(game, propName, containingTypeName, containingExport: containingExport);
            if (propInfo != null)
            {
                return propInfo;
            }

            if (containingExport != null && string.Equals(containingTypeName, containingExport.ClassName, StringComparison.OrdinalIgnoreCase))
            {
                if (containingExport.Class is ExportEntry classExport)
                {
                    using var cache = new PackageCache();
                    ClassInfo generated = GlobalUnrealObjectInfo.generateClassInfo(classExport, packageCache: cache);
                    if (generated != null)
                    {
                        propInfo = GlobalUnrealObjectInfo.GetPropertyInfo(game, propName, containingTypeName, generated, containingExport, cache);
                        if (propInfo != null)
                        {
                            return propInfo;
                        }
                    }
                }
                else if (containingExport.Class is ImportEntry)
                {
                    ClassInfo generated = GlobalUnrealObjectInfo.generateClassInfo(containingExport);
                    if (generated != null)
                    {
                        propInfo = GlobalUnrealObjectInfo.GetPropertyInfo(game, propName, containingTypeName, generated, containingExport);
                        if (propInfo != null)
                        {
                            return propInfo;
                        }
                    }
                }
            }

            return null;
        }

        internal static bool IsEntryCompatibleWithObjectType(IEntry entry, string expectedType, MEGame targetGame, bool exactTypeOnly = false)
        {
            if (entry == null)
            {
                return false;
            }

            if (string.IsNullOrEmpty(expectedType))
            {
                return true;
            }

            if (exactTypeOnly)
            {
                return string.Equals(entry.ClassName, expectedType, StringComparison.OrdinalIgnoreCase);
            }

            if (entry.IsClass)
            {
                if (string.Equals(expectedType, "Class", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.ClassName, expectedType, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string superClass = (entry as ExportEntry)?.SuperClassName;
                return GlobalUnrealObjectInfo.IsA(entry.ObjectName.Name, expectedType, targetGame, knownSuperClass: superClass);
            }

            string knownSuperClass = ((entry as ExportEntry)?.Class as ExportEntry)?.SuperClassName;
            return GlobalUnrealObjectInfo.IsA(entry.ClassName, expectedType, targetGame, knownSuperClass: knownSuperClass);
        }

        internal static bool ShouldUseExactObjectTypeSelection(ObjectProperty objectProperty, string expectedType)
        {
            return string.Equals(objectProperty?.Name.Name, "ParentSequence", StringComparison.Ordinal)
                   && string.Equals(expectedType, "Sequence", StringComparison.Ordinal);
        }

        internal static string ResolveExpectedObjectTypeForNode(UPropertyTreeViewEntry node, ExportEntry targetExport)
        {
            if (node?.Property == null || targetExport == null)
            {
                return null;
            }

            if (node.Property is ObjectProperty op)
            {
                if (node.UPParent?.Property is ArrayProperty<ObjectProperty> parentObjArray)
                {
                    string container = node.UPParent.UPParent?.Property is StructProperty psp
                        ? psp.StructType
                        : targetExport.ClassName;
                    PropertyInfo arrayPropInfo = ResolvePropertyInfo(targetExport.Game, parentObjArray.Name, container, targetExport);
                    return arrayPropInfo?.Reference ?? parentObjArray.Reference;
                }

                if (!string.IsNullOrEmpty(op.Name.Name))
                {
                    string container = node.UPParent?.Property is StructProperty psp
                        ? psp.StructType
                        : targetExport.ClassName;
                    PropertyInfo objPropInfo = ResolvePropertyInfo(targetExport.Game, op.Name, container, targetExport);
                    return objPropInfo?.Reference;
                }

                return null;
            }

            if (node.Property is ArrayProperty<ObjectProperty> objArray)
            {
                string container = node.UPParent?.Property is StructProperty psp
                    ? psp.StructType
                    : targetExport.ClassName;
                PropertyInfo arrayPropInfo = ResolvePropertyInfo(targetExport.Game, objArray.Name, container, targetExport);
                return arrayPropInfo?.Reference ?? objArray.Reference;
            }

            return null;
        }

        internal static string ResolveArrayElementTypeReference(ArrayPropertyBase arrayProp, MEGame game, string containerTypeName, ExportEntry containingExport)
        {
            if (arrayProp is ArrayProperty<StructProperty> structArr && structArr.Count > 0)
            {
                return structArr[0].StructType;
            }

            if (arrayProp is ArrayProperty<EnumProperty> enumArr && enumArr.Count > 0)
            {
                return enumArr[0].EnumType.Name;
            }

            if (!string.IsNullOrEmpty(arrayProp.Reference))
            {
                return arrayProp.Reference;
            }

            PropertyInfo propInfo = ResolvePropertyInfo(game, arrayProp.Name, containerTypeName, containingExport);
            return propInfo?.Reference;
        }

        private static bool IsValidEnumValueForGame(MEGame targetGame, string enumType, NameReference value)
        {
            if (value == "None" || string.IsNullOrEmpty(value.Name))
            {
                return true;
            }

            List<NameReference> enumValues = GlobalUnrealObjectInfo.GetEnumValues(targetGame, enumType);
            if (enumValues == null || enumValues.Count == 0)
            {
                return true;
            }

            return enumValues.Contains(value);
        }

        internal static bool AreStructContentsCompatible(
            PropertyCollection sourceProps,
            string structType,
            MEGame sourceGame,
            MEGame targetGame,
            IMEPackage sourcePackage,
            ExportEntry sourceExport)
        {
            if (sourceProps == null)
            {
                return true;
            }

            foreach (Property child in sourceProps)
            {
                if (child is NoneProperty)
                {
                    continue;
                }

                if (child is UnknownProperty)
                {
                    return false;
                }

                PropertyInfo childInfo = ResolvePropertyInfo(targetGame, child.Name, structType);
                if (childInfo != null)
                {
                    if (!IsPropertyCompatibleWithPropertyInfo(child, childInfo, sourceGame, targetGame, sourcePackage, structType, sourceExport))
                    {
                        return false;
                    }
                }
                else if (sourceGame != targetGame)
                {
                    // Cross-game struct member not recognized in target game's struct definition
                    return false;
                }
            }

            return true;
        }

        internal static bool IsPropertyCompatibleWithPropertyInfo(
            Property prop,
            PropertyInfo propInfo,
            MEGame sourceGame,
            MEGame targetGame,
            IMEPackage sourcePackage,
            string sourceContainerType,
            ExportEntry sourceExport,
            bool checkStaticArrayIndex = true)
        {
            if (prop == null || propInfo == null || prop is NoneProperty or UnknownProperty)
            {
                return false;
            }

            if (checkStaticArrayIndex)
            {
                int maxStaticLen = Math.Max(1, propInfo.StaticArrayLength);
                if (prop.StaticArrayIndex < 0 || prop.StaticArrayIndex >= maxStaticLen)
                {
                    return false;
                }
            }

            switch (prop)
            {
                case IntProperty:
                    return propInfo.Type == PropertyType.IntProperty;
                case FloatProperty:
                    return propInfo.Type == PropertyType.FloatProperty;
                case BoolProperty:
                    return propInfo.Type == PropertyType.BoolProperty;
                case StrProperty:
                    return propInfo.Type == PropertyType.StrProperty;
                case NameProperty:
                    return propInfo.Type == PropertyType.NameProperty;
                case StringRefProperty:
                    return propInfo.Type == PropertyType.StringRefProperty;
                case DelegateProperty:
                    return propInfo.Type == PropertyType.DelegateProperty;
                case ByteProperty:
                    return propInfo.Type == PropertyType.ByteProperty && !propInfo.IsEnumProp();
                case BioMask4Property:
                    return propInfo.Type == PropertyType.BioMask4Property
                           || (propInfo.Type == PropertyType.ByteProperty && !propInfo.IsEnumProp());
                case EnumProperty ep:
                    if (!propInfo.IsEnumProp()
                        || !string.Equals(ep.EnumType.Name, propInfo.Reference, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    return sourceGame == targetGame || IsValidEnumValueForGame(targetGame, propInfo.Reference, ep.Value);
                case ObjectProperty op:
                    if (propInfo.Type is not (PropertyType.ObjectProperty or PropertyType.ComponentProperty or PropertyType.InterfaceProperty))
                    {
                        return false;
                    }

                    if (op.Value != 0 && sourcePackage != null && !string.IsNullOrEmpty(propInfo.Reference))
                    {
                        IEntry refEntry = sourcePackage.GetEntry(op.Value);
                        if (refEntry != null && !IsEntryCompatibleWithObjectType(refEntry, propInfo.Reference, targetGame,
                                exactTypeOnly: ShouldUseExactObjectTypeSelection(op, propInfo.Reference)))
                        {
                            return false;
                        }
                    }

                    return true;
                case StructProperty sp:
                    if (propInfo.Type != PropertyType.StructProperty
                        || !string.Equals(sp.StructType, propInfo.Reference, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    return AreStructContentsCompatible(sp.Properties, sp.StructType, sourceGame, targetGame, sourcePackage, sourceExport);
                case ArrayPropertyBase ap:
                    return IsArrayPropertyCompatibleWithPropertyInfo(ap, propInfo, sourceGame, targetGame, sourcePackage, sourceContainerType, sourceExport);
                default:
                    return false;
            }
        }

        private static bool IsArrayPropertyCompatibleWithPropertyInfo(
            ArrayPropertyBase ap,
            PropertyInfo propInfo,
            MEGame sourceGame,
            MEGame targetGame,
            IMEPackage sourcePackage,
            string sourceContainerType,
            ExportEntry sourceExport)
        {
            if (propInfo.Type != PropertyType.ArrayProperty)
            {
                return false;
            }

            if (string.Equals(propInfo.Reference, "DelegateProperty", StringComparison.OrdinalIgnoreCase))
            {
                return ap is ArrayProperty<DelegateProperty>;
            }

            ArrayType targetArrayType = ResolveArrayType(targetGame, propInfo);
            switch (ap)
            {
                case ArrayProperty<IntProperty>:
                    return targetArrayType == ArrayType.Int;
                case ArrayProperty<FloatProperty>:
                    return targetArrayType == ArrayType.Float;
                case ArrayProperty<NameProperty>:
                    return targetArrayType == ArrayType.Name;
                case ArrayProperty<StrProperty>:
                    return targetArrayType == ArrayType.String;
                case ArrayProperty<BoolProperty>:
                    return targetArrayType == ArrayType.Bool;
                case ArrayProperty<ByteProperty>:
                case ImmutableByteArrayProperty:
                    return targetArrayType == ArrayType.Byte;
                case ArrayProperty<StringRefProperty>:
                    return targetArrayType == ArrayType.StringRef;
                case ArrayProperty<ObjectProperty> objArr:
                    if (targetArrayType != ArrayType.Object)
                    {
                        return false;
                    }

                    if (sourcePackage != null && !string.IsNullOrEmpty(propInfo.Reference))
                    {
                        foreach (ObjectProperty elem in objArr)
                        {
                            if (elem.Value != 0)
                            {
                                IEntry refEntry = sourcePackage.GetEntry(elem.Value);
                                if (refEntry != null && !IsEntryCompatibleWithObjectType(refEntry, propInfo.Reference, targetGame))
                                {
                                    return false;
                                }
                            }
                        }
                    }

                    return true;
                case ArrayProperty<EnumProperty> enumArr:
                    if (targetArrayType != ArrayType.Enum)
                    {
                        return false;
                    }

                    string sourceEnumType = ResolveArrayElementTypeReference(enumArr, sourceGame, sourceContainerType, sourceExport);
                    if (string.IsNullOrEmpty(sourceEnumType)
                        || !string.Equals(sourceEnumType, propInfo.Reference, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    if (sourceGame != targetGame)
                    {
                        foreach (EnumProperty elem in enumArr)
                        {
                            if (!IsValidEnumValueForGame(targetGame, propInfo.Reference, elem.Value))
                            {
                                return false;
                            }
                        }
                    }

                    return true;
                case ArrayProperty<StructProperty> structArr:
                    if (targetArrayType != ArrayType.Struct)
                    {
                        return false;
                    }

                    string sourceStructType = ResolveArrayElementTypeReference(structArr, sourceGame, sourceContainerType, sourceExport);
                    if (string.IsNullOrEmpty(sourceStructType)
                        || !string.Equals(sourceStructType, propInfo.Reference, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    foreach (StructProperty elem in structArr)
                    {
                        if (!string.Equals(elem.StructType, propInfo.Reference, StringComparison.OrdinalIgnoreCase)
                            || !AreStructContentsCompatible(elem.Properties, elem.StructType, sourceGame, targetGame, sourcePackage, sourceExport))
                        {
                            return false;
                        }
                    }

                    return true;
                default:
                    return false;
            }
        }

        internal static ArrayType ResolveArrayType(MEGame game, PropertyInfo propInfo)
        {
            if (propInfo == null || string.IsNullOrEmpty(propInfo.Reference))
            {
                return ArrayType.Object;
            }

            switch (propInfo.Reference)
            {
                case "NameProperty":
                    return ArrayType.Name;
                case "BoolProperty":
                    return ArrayType.Bool;
                case "ByteProperty":
                    return ArrayType.Byte;
                case "StrProperty":
                    return ArrayType.String;
                case "FloatProperty":
                    return ArrayType.Float;
                case "IntProperty":
                    return ArrayType.Int;
                case "StringRefProperty":
                    return ArrayType.StringRef;
            }

            if (GlobalUnrealObjectInfo.GetEnums(game)?.ContainsKey(propInfo.Reference) == true)
            {
                return ArrayType.Enum;
            }

            if (GlobalUnrealObjectInfo.GetStructs(game)?.ContainsKey(propInfo.Reference) == true)
            {
                return ArrayType.Struct;
            }

            return ArrayType.Object;
        }

        internal static int IndexOfPropertyReference(IReadOnlyList<Property> list, Property target)
        {
            if (list == null || target == null)
            {
                return -1;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i], target))
                {
                    return i;
                }
            }

            return -1;
        }

        internal static bool AreExistingPropertiesTypeCompatible(
            Property sourceProp,
            Property existingTargetProp,
            MEGame sourceGame,
            MEGame targetGame,
            IMEPackage sourcePackage,
            string sourceContainerType,
            ExportEntry sourceExport,
            string targetContainerType,
            ExportEntry targetExport)
        {
            if (sourceProp == null || existingTargetProp == null || sourceProp is NoneProperty or UnknownProperty || existingTargetProp is NoneProperty or UnknownProperty)
            {
                return false;
            }

            switch (sourceProp)
            {
                case StructProperty srcStruct when existingTargetProp is StructProperty dstStruct:
                    return string.Equals(srcStruct.StructType, dstStruct.StructType, StringComparison.OrdinalIgnoreCase)
                           && AreStructContentsCompatible(srcStruct.Properties, dstStruct.StructType, sourceGame, targetGame, sourcePackage, sourceExport);
                case EnumProperty srcEnum when existingTargetProp is EnumProperty dstEnum:
                    return string.Equals(srcEnum.EnumType.Name, dstEnum.EnumType.Name, StringComparison.OrdinalIgnoreCase)
                           && (sourceGame == targetGame || IsValidEnumValueForGame(targetGame, dstEnum.EnumType.Name, srcEnum.Value));
                case ArrayPropertyBase srcArr when existingTargetProp is ArrayPropertyBase dstArr:
                    return AreArraysElementCompatible(srcArr, dstArr, sourceGame, targetGame, sourcePackage, sourceContainerType, sourceExport, targetContainerType, targetExport);
                default:
                    return sourceProp.GetType() == existingTargetProp.GetType();
            }
        }

        internal static bool AreArraysElementCompatible(
            ArrayPropertyBase sourceArray,
            ArrayPropertyBase targetArray,
            MEGame sourceGame,
            MEGame targetGame,
            IMEPackage sourcePackage,
            string sourceContainerType,
            ExportEntry sourceExport,
            string targetContainerType,
            ExportEntry targetExport)
        {
            if (sourceArray == null || targetArray == null)
            {
                return false;
            }

            if ((sourceArray is ArrayProperty<ByteProperty> or ImmutableByteArrayProperty)
                && (targetArray is ArrayProperty<ByteProperty> or ImmutableByteArrayProperty))
            {
                return true;
            }

            if (sourceArray.GetType() != targetArray.GetType())
            {
                return false;
            }

            if (sourceArray is ArrayProperty<StructProperty> srcStructArr && targetArray is ArrayProperty<StructProperty> dstStructArr)
            {
                string srcType = ResolveArrayElementTypeReference(srcStructArr, sourceGame, sourceContainerType, sourceExport);
                string dstType = ResolveArrayElementTypeReference(dstStructArr, targetGame, targetContainerType, targetExport);
                if (string.IsNullOrEmpty(srcType) || string.IsNullOrEmpty(dstType)
                    || !string.Equals(srcType, dstType, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                foreach (StructProperty elem in srcStructArr)
                {
                    if (!string.Equals(elem.StructType, dstType, StringComparison.OrdinalIgnoreCase)
                        || !AreStructContentsCompatible(elem.Properties, dstType, sourceGame, targetGame, sourcePackage, sourceExport))
                    {
                        return false;
                    }
                }

                return true;
            }

            if (sourceArray is ArrayProperty<EnumProperty> srcEnumArr && targetArray is ArrayProperty<EnumProperty> dstEnumArr)
            {
                string srcType = ResolveArrayElementTypeReference(srcEnumArr, sourceGame, sourceContainerType, sourceExport);
                string dstType = ResolveArrayElementTypeReference(dstEnumArr, targetGame, targetContainerType, targetExport);
                if (string.IsNullOrEmpty(srcType) || string.IsNullOrEmpty(dstType)
                    || !string.Equals(srcType, dstType, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (sourceGame != targetGame)
                {
                    foreach (EnumProperty elem in srcEnumArr)
                    {
                        if (!IsValidEnumValueForGame(targetGame, dstType, elem.Value))
                        {
                            return false;
                        }
                    }
                }

                return true;
            }

            if (sourceArray is ArrayProperty<ObjectProperty> srcObjArr && targetArray is ArrayProperty<ObjectProperty> dstObjArr)
            {
                string expectedType = ResolveArrayElementTypeReference(dstObjArr, targetGame, targetContainerType, targetExport);
                if (sourcePackage != null && !string.IsNullOrEmpty(expectedType))
                {
                    foreach (ObjectProperty elem in srcObjArr)
                    {
                        if (elem.Value != 0)
                        {
                            IEntry refEntry = sourcePackage.GetEntry(elem.Value);
                            if (refEntry != null && !IsEntryCompatibleWithObjectType(refEntry, expectedType, targetGame))
                            {
                                return false;
                            }
                        }
                    }
                }

                return true;
            }

            return true;
        }

        internal static bool CanArrayAcceptElement(
            ArrayPropertyBase targetArray,
            string targetContainerType,
            ExportEntry targetExport,
            Property elementProp,
            MEGame sourceGame,
            IMEPackage sourcePackage,
            ExportEntry sourceExport)
        {
            if (targetArray == null || targetExport == null || elementProp == null || elementProp is NoneProperty or UnknownProperty or ArrayPropertyBase)
            {
                return false;
            }

            switch (targetArray)
            {
                case ArrayProperty<IntProperty>:
                    return elementProp is IntProperty;
                case ArrayProperty<FloatProperty>:
                    return elementProp is FloatProperty;
                case ArrayProperty<BoolProperty>:
                    return elementProp is BoolProperty;
                case ArrayProperty<ByteProperty>:
                case ImmutableByteArrayProperty:
                    return elementProp is ByteProperty;
                case ArrayProperty<NameProperty>:
                    return elementProp is NameProperty;
                case ArrayProperty<StrProperty>:
                    return elementProp is StrProperty;
                case ArrayProperty<StringRefProperty>:
                    return elementProp is StringRefProperty;
                case ArrayProperty<DelegateProperty>:
                    return elementProp is DelegateProperty;
                case ArrayProperty<ObjectProperty> objArray when elementProp is ObjectProperty op:
                {
                    string expectedType = ResolveArrayElementTypeReference(objArray, targetExport.Game, targetContainerType, targetExport);
                    if (op.Value != 0 && sourcePackage != null && !string.IsNullOrEmpty(expectedType))
                    {
                        IEntry refEntry = sourcePackage.GetEntry(op.Value);
                        if (refEntry != null && !IsEntryCompatibleWithObjectType(refEntry, expectedType, targetExport.Game))
                        {
                            return false;
                        }
                    }

                    return true;
                }
                case ArrayProperty<EnumProperty> enumArray when elementProp is EnumProperty ep:
                {
                    string expectedEnumType = ResolveArrayElementTypeReference(enumArray, targetExport.Game, targetContainerType, targetExport);
                    if (string.IsNullOrEmpty(expectedEnumType)
                        || !string.Equals(ep.EnumType.Name, expectedEnumType, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    return sourceGame == targetExport.Game || IsValidEnumValueForGame(targetExport.Game, expectedEnumType, ep.Value);
                }
                case ArrayProperty<StructProperty> structArray when elementProp is StructProperty sp:
                {
                    string expectedStructType = ResolveArrayElementTypeReference(structArray, targetExport.Game, targetContainerType, targetExport);
                    if (string.IsNullOrEmpty(expectedStructType)
                        || !string.Equals(sp.StructType, expectedStructType, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    return AreStructContentsCompatible(sp.Properties, expectedStructType, sourceGame, targetExport.Game, sourcePackage, sourceExport);
                }
                default:
                    return false;
            }
        }

        internal static bool CanDropPropertyOnExport(
            PropertyDragPayload payload,
            ExportEntry targetExport,
            PropertyCollection targetProperties = null,
            bool isDebugBuild = false)
        {
            return TryGetRootPropertyInfoForExportDrop(payload, targetExport, targetProperties, isDebugBuild, out _);
        }

        private static bool TryGetRootPropertyInfoForExportDrop(
            PropertyDragPayload payload,
            ExportEntry targetExport,
            PropertyCollection targetProperties,
            bool isDebugBuild,
            out PropertyInfo targetPropInfo)
        {
            targetPropInfo = null;
            if (payload == null || targetExport?.FileRef == null)
            {
                return false;
            }

            if (targetExport.ClassName is "Class" or "Function")
            {
                return false;
            }

            if (ReferenceEquals(payload.SourceExport, targetExport))
            {
                return false;
            }

            if (payload.IsArrayElement)
            {
                return false;
            }

            Property sourceProp = payload.SourcePropertySnapshot;
            if (sourceProp is null or NoneProperty or UnknownProperty
                || string.IsNullOrEmpty(sourceProp.Name.Name)
                || sourceProp.Name == "None")
            {
                return false;
            }

            if (payload.SourcePackage != targetExport.FileRef
                && ContainsNonZeroObjectReference(sourceProp)
                && !CanCrossPackageAssetPort(payload.SourcePackage.Game, targetExport.Game, isDebugBuild))
            {
                return false;
            }

            targetPropInfo = ResolvePropertyInfo(targetExport.Game, sourceProp.Name, targetExport.ClassName, targetExport);
            if (targetPropInfo != null)
            {
                return IsPropertyCompatibleWithPropertyInfo(
                    sourceProp,
                    targetPropInfo,
                    payload.SourcePackage.Game,
                    targetExport.Game,
                    payload.SourcePackage,
                    payload.SourceContainerTypeName,
                    payload.SourceExport);
            }

            // Fallback for custom/non-DB classes: allow if the target export already has the exact same property with a compatible type
            PropertyCollection props = targetProperties ?? targetExport.GetProperties();
            Property existing = props?.FirstOrDefault(p => p.Name == sourceProp.Name && p.StaticArrayIndex == sourceProp.StaticArrayIndex);
            if (existing != null)
            {
                return AreExistingPropertiesTypeCompatible(
                    sourceProp,
                    existing,
                    payload.SourcePackage.Game,
                    targetExport.Game,
                    payload.SourcePackage,
                    payload.SourceContainerTypeName,
                    payload.SourceExport,
                    targetExport.ClassName,
                    targetExport);
            }

            return false;
        }

        private static bool CanStructAcceptMemberProperty(
            StructProperty targetStruct,
            PropertyDragPayload payload,
            ExportEntry targetExport,
            out PropertyInfo memberPropInfo)
        {
            memberPropInfo = null;
            if (targetStruct == null || payload == null || targetExport == null || payload.IsArrayElement)
            {
                return false;
            }

            Property sourceProp = payload.SourcePropertySnapshot;
            if (sourceProp is null or NoneProperty or UnknownProperty
                || string.IsNullOrEmpty(sourceProp.Name.Name)
                || sourceProp.Name == "None")
            {
                return false;
            }

            Property existing = targetStruct.Properties?.FirstOrDefault(p => p.Name == sourceProp.Name && p.StaticArrayIndex == sourceProp.StaticArrayIndex);
            if (targetStruct.IsImmutable && existing == null)
            {
                return false;
            }

            memberPropInfo = ResolvePropertyInfo(targetExport.Game, sourceProp.Name, targetStruct.StructType);
            if (memberPropInfo != null)
            {
                return IsPropertyCompatibleWithPropertyInfo(
                    sourceProp,
                    memberPropInfo,
                    payload.SourcePackage.Game,
                    targetExport.Game,
                    payload.SourcePackage,
                    payload.SourceContainerTypeName,
                    payload.SourceExport);
            }

            if (existing != null)
            {
                return AreExistingPropertiesTypeCompatible(
                    sourceProp,
                    existing,
                    payload.SourcePackage.Game,
                    targetExport.Game,
                    payload.SourcePackage,
                    payload.SourceContainerTypeName,
                    payload.SourceExport,
                    targetStruct.StructType,
                    targetExport);
            }

            return false;
        }

        private static bool CanReplaceStructValue(StructProperty sourceStruct, StructProperty targetStruct, PropertyDragPayload payload, ExportEntry targetExport)
        {
            if (sourceStruct == null || targetStruct == null || payload == null || targetExport == null)
            {
                return false;
            }

            if (!string.Equals(sourceStruct.StructType, targetStruct.StructType, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!AreStructContentsCompatible(
                    sourceStruct.Properties,
                    targetStruct.StructType,
                    payload.SourcePackage.Game,
                    targetExport.Game,
                    payload.SourcePackage,
                    payload.SourceExport))
            {
                return false;
            }

            if (targetStruct.IsImmutable && targetStruct.Properties != null)
            {
                // Ensure every member in the target immutable struct has a compatible value in the source struct
                foreach (Property dstMember in targetStruct.Properties)
                {
                    if (dstMember is NoneProperty)
                    {
                        continue;
                    }

                    Property srcMember = sourceStruct.Properties?.FirstOrDefault(p => p.Name == dstMember.Name && p.StaticArrayIndex == dstMember.StaticArrayIndex);
                    if (srcMember == null || !AreExistingPropertiesTypeCompatible(
                            srcMember,
                            dstMember,
                            payload.SourcePackage.Game,
                            targetExport.Game,
                            payload.SourcePackage,
                            sourceStruct.StructType,
                            payload.SourceExport,
                            targetStruct.StructType,
                            targetExport))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        internal static PropertyDropPlan PlanPropertyDrop(
            PropertyDragPayload payload,
            ExportEntry targetExport,
            PropertyCollection targetProperties,
            UPropertyTreeViewEntry targetNode,
            RelativeInsertPosition insertPosition,
            bool isDebugBuild)
        {
            if (payload == null || targetExport?.FileRef == null || targetProperties == null)
            {
                return PropertyDropPlan.None;
            }

            if (targetExport.ClassName is "Class" or "Function")
            {
                return PropertyDropPlan.None;
            }

            Property sourceProp = payload.SourcePropertySnapshot;
            if (sourceProp is null or NoneProperty or UnknownProperty)
            {
                return PropertyDropPlan.None;
            }

            if (payload.SourcePackage != targetExport.FileRef
                && ContainsNonZeroObjectReference(sourceProp)
                && !CanCrossPackageAssetPort(payload.SourcePackage.Game, targetExport.Game, isDebugBuild))
            {
                return PropertyDropPlan.None;
            }

            bool isSameExport = ReferenceEquals(payload.SourceExport, targetExport);

            // Prevent dropping a property directly onto itself
            if (isSameExport && targetNode?.Property != null && ReferenceEquals(payload.OriginalPropertyReference, targetNode.Property))
            {
                return PropertyDropPlan.None;
            }

            // 1. Array element dragged from an array
            if (payload.IsArrayElement)
            {
                if (targetNode?.Property is ArrayPropertyBase directTargetArray)
                {
                    if (!(isSameExport && ReferenceEquals(payload.SourceParentProperty, directTargetArray)))
                    {
                        string containerType = targetNode.UPParent?.Property is StructProperty psp ? psp.StructType : targetExport.ClassName;
                        if (CanArrayAcceptElement(directTargetArray, containerType, targetExport, sourceProp, payload.SourcePackage.Game, payload.SourcePackage, payload.SourceExport))
                        {
                            return new PropertyDropPlan(PropertyDropKind.InsertArrayElement)
                            {
                                VisualTargetNode = targetNode,
                                TargetArray = directTargetArray,
                                InsertIndex = -1
                            };
                        }
                    }

                    return PropertyDropPlan.None;
                }

                if (targetNode?.UPParent?.Property is ArrayPropertyBase parentTargetArray)
                {
                    if (!(isSameExport && ReferenceEquals(payload.SourceParentProperty, parentTargetArray)))
                    {
                        string containerType = targetNode.UPParent.UPParent?.Property is StructProperty psp ? psp.StructType : targetExport.ClassName;
                        if (CanArrayAcceptElement(parentTargetArray, containerType, targetExport, sourceProp, payload.SourcePackage.Game, payload.SourcePackage, payload.SourceExport))
                        {
                            int elemIdx = IndexOfPropertyReference(parentTargetArray.Properties, targetNode.Property);
                            int insertIdx = elemIdx >= 0
                                ? (insertPosition.HasFlag(RelativeInsertPosition.AfterTargetItem) ? elemIdx + 1 : elemIdx)
                                : -1;
                            return new PropertyDropPlan(PropertyDropKind.InsertArrayElement)
                            {
                                VisualTargetNode = targetNode,
                                TargetArray = parentTargetArray,
                                InsertIndex = insertIdx,
                                UseInsertAdorner = elemIdx >= 0
                            };
                        }
                    }

                    return PropertyDropPlan.None;
                }

                if (sourceProp is StructProperty elemStruct && targetNode?.Property is StructProperty targetStructForElem)
                {
                    if (CanReplaceStructValue(elemStruct, targetStructForElem, payload, targetExport))
                    {
                        return new PropertyDropPlan(PropertyDropKind.ReplaceStructValue)
                        {
                            VisualTargetNode = targetNode,
                            TargetStruct = targetStructForElem
                        };
                    }
                }

                return PropertyDropPlan.None;
            }

            bool canDropOnExportRoot = TryGetRootPropertyInfoForExportDrop(payload, targetExport, targetProperties, isDebugBuild, out PropertyInfo rootPropInfo);

            // 2. Named property dropped onto a StructProperty or inside a StructProperty
            if (targetNode != null)
            {
                if (targetNode.Property is StructProperty directStruct)
                {
                    // Same-type struct dropped directly on a struct
                    if (sourceProp is StructProperty srcStruct
                        && string.Equals(srcStruct.StructType, directStruct.StructType, StringComparison.OrdinalIgnoreCase))
                    {
                        bool sameNameRoot = targetNode.UPParent?.Property == null
                                            && srcStruct.Name == directStruct.Name
                                            && srcStruct.StaticArrayIndex == directStruct.StaticArrayIndex;
                        if (sameNameRoot && canDropOnExportRoot)
                        {
                            return new PropertyDropPlan(PropertyDropKind.SetRootProperty)
                            {
                                VisualTargetNode = targetNode,
                                TargetPropertyInfo = rootPropInfo
                            };
                        }

                        if ((isSameExport || !canDropOnExportRoot || targetNode.UPParent?.Property != null)
                            && CanReplaceStructValue(srcStruct, directStruct, payload, targetExport))
                        {
                            return new PropertyDropPlan(PropertyDropKind.ReplaceStructValue)
                            {
                                VisualTargetNode = targetNode,
                                TargetStruct = directStruct
                            };
                        }
                    }

                    // Member property dropped into this struct
                    if (!(isSameExport && ReferenceEquals(payload.SourceParentProperty, directStruct))
                        && CanStructAcceptMemberProperty(directStruct, payload, targetExport, out PropertyInfo memberInfo))
                    {
                        return new PropertyDropPlan(PropertyDropKind.SetStructMemberProperty)
                        {
                            VisualTargetNode = targetNode,
                            TargetStruct = directStruct,
                            TargetPropertyInfo = memberInfo
                        };
                    }
                }
                else if (targetNode.UPParent?.Property is StructProperty parentStruct)
                {
                    if (!(isSameExport && ReferenceEquals(payload.SourceParentProperty, parentStruct))
                        && CanStructAcceptMemberProperty(parentStruct, payload, targetExport, out PropertyInfo memberInfo))
                    {
                        return new PropertyDropPlan(PropertyDropKind.SetStructMemberProperty)
                        {
                            VisualTargetNode = targetNode.UPParent,
                            TargetStruct = parentStruct,
                            TargetPropertyInfo = memberInfo
                        };
                    }
                }

                // 3. Named property dropped onto an ArrayPropertyBase or an element of an ArrayPropertyBase
                UPropertyTreeViewEntry targetArrayNode = targetNode.Property is ArrayPropertyBase
                    ? targetNode
                    : targetNode.UPParent?.Property is ArrayPropertyBase
                        ? targetNode.UPParent
                        : null;

                if (targetArrayNode?.Property is ArrayPropertyBase targetArray)
                {
                    string targetArrayContainer = targetArrayNode.UPParent?.Property is StructProperty psp ? psp.StructType : targetExport.ClassName;

                    if (sourceProp is ArrayPropertyBase srcArray)
                    {
                        bool sameNameRoot = targetArrayNode.UPParent?.Property == null
                                            && srcArray.Name == targetArray.Name
                                            && srcArray.StaticArrayIndex == targetArray.StaticArrayIndex;
                        if (sameNameRoot && canDropOnExportRoot)
                        {
                            return new PropertyDropPlan(PropertyDropKind.SetRootProperty)
                            {
                                VisualTargetNode = targetArrayNode,
                                TargetPropertyInfo = rootPropInfo
                            };
                        }

                        if ((isSameExport || !canDropOnExportRoot || targetArrayNode.UPParent?.Property != null)
                            && !(isSameExport && ReferenceEquals(payload.OriginalPropertyReference, targetArray))
                            && AreArraysElementCompatible(
                                srcArray,
                                targetArray,
                                payload.SourcePackage.Game,
                                targetExport.Game,
                                payload.SourcePackage,
                                payload.SourceContainerTypeName,
                                payload.SourceExport,
                                targetArrayContainer,
                                targetExport))
                        {
                            return new PropertyDropPlan(PropertyDropKind.ReplaceArrayValue)
                            {
                                VisualTargetNode = targetArrayNode,
                                TargetArray = targetArray
                            };
                        }
                    }
                    else if ((isSameExport || !canDropOnExportRoot || targetArrayNode.UPParent?.Property != null)
                             && CanArrayAcceptElement(targetArray, targetArrayContainer, targetExport, sourceProp, payload.SourcePackage.Game, payload.SourcePackage, payload.SourceExport))
                    {
                        int elemIdx = ReferenceEquals(targetNode, targetArrayNode) ? -1 : IndexOfPropertyReference(targetArray.Properties, targetNode.Property);
                        int insertIdx = elemIdx >= 0
                            ? (insertPosition.HasFlag(RelativeInsertPosition.AfterTargetItem) ? elemIdx + 1 : elemIdx)
                            : -1;
                        return new PropertyDropPlan(PropertyDropKind.InsertArrayElement)
                        {
                            VisualTargetNode = targetNode,
                            TargetArray = targetArray,
                            InsertIndex = insertIdx,
                            UseInsertAdorner = elemIdx >= 0
                        };
                    }
                }
            }

            // 4. Default / fallback: add or replace root property on the target export
            if (canDropOnExportRoot)
            {
                return new PropertyDropPlan(PropertyDropKind.SetRootProperty)
                {
                    VisualTargetNode = targetNode,
                    TargetPropertyInfo = rootPropInfo
                };
            }

            return PropertyDropPlan.None;
        }

        internal static PropertyDropPlan PlanEntryDrop(
            IEntry sourceEntry,
            ExportEntry targetExport,
            UPropertyTreeViewEntry targetNode,
            bool isDebugBuild)
        {
            if (sourceEntry?.FileRef == null || targetExport?.FileRef == null || targetNode?.Property == null)
            {
                return PropertyDropPlan.None;
            }

            if (targetExport.ClassName is "Class" or "Function")
            {
                return PropertyDropPlan.None;
            }

            if (sourceEntry.FileRef != targetExport.FileRef
                && !CanCrossPackageAssetPort(sourceEntry.Game, targetExport.Game, isDebugBuild))
            {
                return PropertyDropPlan.None;
            }

            if (targetNode.Property is ObjectProperty targetObj)
            {
                if (sourceEntry.FileRef == targetExport.FileRef && targetObj.Value == sourceEntry.UIndex)
                {
                    return PropertyDropPlan.None;
                }

                string expectedType = ResolveExpectedObjectTypeForNode(targetNode, targetExport);
                if (!IsEntryCompatibleWithObjectType(sourceEntry, expectedType, targetExport.Game,
                        exactTypeOnly: ShouldUseExactObjectTypeSelection(targetObj, expectedType)))
                {
                    return PropertyDropPlan.None;
                }

                return new PropertyDropPlan(PropertyDropKind.SetObjectPropertyEntry)
                {
                    VisualTargetNode = targetNode,
                    TargetObjectProperty = targetObj,
                    ExpectedObjectType = expectedType
                };
            }

            if (targetNode.Property is ArrayProperty<ObjectProperty> targetObjArray)
            {
                string expectedType = ResolveExpectedObjectTypeForNode(targetNode, targetExport);
                if (!IsEntryCompatibleWithObjectType(sourceEntry, expectedType, targetExport.Game))
                {
                    return PropertyDropPlan.None;
                }

                return new PropertyDropPlan(PropertyDropKind.AppendObjectArrayEntry)
                {
                    VisualTargetNode = targetNode,
                    TargetArray = targetObjArray,
                    ExpectedObjectType = expectedType
                };
            }

            return PropertyDropPlan.None;
        }

        internal static PropertyDropResult ApplyPropertyDropToExport(
            PropertyDragPayload payload,
            ExportEntry targetExport,
            bool isDebugBuild)
        {
            if (targetExport == null)
            {
                return new PropertyDropResult { Success = false, ErrorMessage = "No target export." };
            }

            PropertyCollection targetProps = targetExport.GetProperties(includeNoneProperties: true);
            PropertyDropPlan plan = PlanPropertyDrop(payload, targetExport, targetProps, targetNode: null, RelativeInsertPosition.None, isDebugBuild);
            if (!plan.IsValid)
            {
                return new PropertyDropResult { Success = false, ErrorMessage = $"Export {targetExport.ObjectName.Instanced} does not support property {payload?.DragDisplayName}." };
            }

            PropertyDropResult result = ApplyPropertyDrop(payload, plan, targetExport, targetProps);
            if (result.Success)
            {
                targetExport.WriteProperties(targetProps);
            }

            return result;
        }

        internal static PropertyDropResult ApplyPropertyDrop(
            PropertyDragPayload payload,
            PropertyDropPlan plan,
            ExportEntry targetExport,
            PropertyCollection targetProperties)
        {
            if (payload == null || plan == null || !plan.IsValid || targetExport?.FileRef == null || targetProperties == null)
            {
                return new PropertyDropResult { Success = false, ErrorMessage = "Invalid property drop." };
            }

            IMEPackage sourcePackage = payload.SourcePackage;
            IMEPackage targetPackage = targetExport.FileRef;
            var relinkIssues = new List<EntryStringPair>();

            Property cloned = payload.SourcePropertySnapshot.DeepClone();
            cloned.InheritedFrom = null;

            if (sourcePackage != targetPackage && ContainsNonZeroObjectReference(cloned))
            {
                RelinkPropertyRecursive(cloned, sourcePackage, targetPackage, relinkIssues);
            }

            NormalizeClonedPropertyForTarget(cloned, plan.TargetPropertyInfo, targetExport.Game);

            switch (plan.Kind)
            {
                case PropertyDropKind.SetRootProperty:
                    InsertOrReplacePropertyInCollection(targetProperties, cloned);
                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Copied property '{cloned.Name.Instanced}' to Export {targetExport.UIndex}",
                        RelinkIssues = relinkIssues
                    };

                case PropertyDropKind.SetStructMemberProperty:
                    if (plan.TargetStruct?.Properties == null)
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Target struct has no property collection." };
                    }

                    InsertOrReplacePropertyInCollection(plan.TargetStruct.Properties, cloned);
                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Copied property '{cloned.Name.Instanced}' into struct '{plan.TargetStruct.Name.Instanced}'",
                        RelinkIssues = relinkIssues
                    };

                case PropertyDropKind.ReplaceStructValue:
                    if (plan.TargetStruct == null || cloned is not StructProperty clonedStruct)
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Target is not a compatible struct." };
                    }

                    if (plan.TargetStruct.IsImmutable && plan.TargetStruct.Properties != null)
                    {
                        for (int i = 0; i < plan.TargetStruct.Properties.Count; i++)
                        {
                            Property dstMember = plan.TargetStruct.Properties[i];
                            if (dstMember is NoneProperty)
                            {
                                continue;
                            }

                            Property srcMember = clonedStruct.Properties?.FirstOrDefault(p => p.Name == dstMember.Name && p.StaticArrayIndex == dstMember.StaticArrayIndex);
                            if (srcMember != null)
                            {
                                plan.TargetStruct.Properties[i] = srcMember;
                            }
                        }
                    }
                    else
                    {
                        plan.TargetStruct.Properties = clonedStruct.Properties;
                    }

                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Copied {plan.TargetStruct.StructType} value into '{plan.TargetStruct.Name.Instanced}'",
                        RelinkIssues = relinkIssues
                    };

                case PropertyDropKind.ReplaceArrayValue:
                    if (plan.TargetArray == null || cloned is not ArrayPropertyBase clonedArray)
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Target is not a compatible array." };
                    }

                    if (!ReplaceArrayContents(plan.TargetArray, clonedArray, targetExport.Game))
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Could not copy elements into target array." };
                    }

                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Copied array contents into '{plan.TargetArray.Name.Instanced}'",
                        RelinkIssues = relinkIssues
                    };

                case PropertyDropKind.InsertArrayElement:
                    if (plan.TargetArray == null)
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Target array is missing." };
                    }

                    cloned.Name = new NameReference();
                    cloned.StaticArrayIndex = 0;
                    if (!InsertElementIntoArray(plan.TargetArray, cloned, plan.InsertIndex, targetExport.Game))
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Could not insert element into target array." };
                    }

                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Added element to array '{plan.TargetArray.Name.Instanced}'",
                        RelinkIssues = relinkIssues
                    };

                default:
                    return new PropertyDropResult { Success = false, ErrorMessage = "Unsupported drop action." };
            }
        }

        internal static PropertyDropResult ApplyEntryDrop(
            IEntry sourceEntry,
            PropertyDropPlan plan,
            ExportEntry targetExport)
        {
            if (sourceEntry?.FileRef == null || plan == null || !plan.IsValid || targetExport?.FileRef == null)
            {
                return new PropertyDropResult { Success = false, ErrorMessage = "Invalid entry drop." };
            }

            IMEPackage sourcePackage = sourceEntry.FileRef;
            IMEPackage targetPackage = targetExport.FileRef;
            var relinkIssues = new List<EntryStringPair>();

            int targetUIndex;
            if (sourcePackage == targetPackage)
            {
                targetUIndex = sourceEntry.UIndex;
            }
            else
            {
                using var cache = new PackageCache();
                using var rop = CreateRelinkerOptions(sourcePackage, targetPackage, cache, relinkIssues);
                if (!TryRelinkOrPortEntry(sourceEntry, targetPackage, rop, relinkIssues, out IEntry resolvedEntry))
                {
                    return new PropertyDropResult
                    {
                        Success = false,
                        ErrorMessage = $"Failed to port {sourceEntry.InstancedFullPath} into {targetPackage.FileNameNoExtension}.",
                        RelinkIssues = relinkIssues
                    };
                }

                targetUIndex = resolvedEntry.UIndex;
            }

            switch (plan.Kind)
            {
                case PropertyDropKind.SetObjectPropertyEntry:
                    if (plan.TargetObjectProperty == null)
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Target ObjectProperty is missing." };
                    }

                    plan.TargetObjectProperty.Value = targetUIndex;
                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Set '{(string.IsNullOrEmpty(plan.TargetObjectProperty.Name.Name) ? "element" : plan.TargetObjectProperty.Name.Instanced)}' to {targetPackage.GetEntryString(targetUIndex)}",
                        RelinkIssues = relinkIssues
                    };

                case PropertyDropKind.AppendObjectArrayEntry:
                    if (plan.TargetArray is not ArrayProperty<ObjectProperty> objArray)
                    {
                        return new PropertyDropResult { Success = false, ErrorMessage = "Target ObjectProperty array is missing." };
                    }

                    objArray.Add(new ObjectProperty(targetUIndex));
                    return new PropertyDropResult
                    {
                        Success = true,
                        StatusMessage = $"Added {targetPackage.GetEntryString(targetUIndex)} to '{objArray.Name.Instanced}'",
                        RelinkIssues = relinkIssues
                    };

                default:
                    return new PropertyDropResult { Success = false, ErrorMessage = "Unsupported entry drop action." };
            }
        }

        private static void InsertOrReplacePropertyInCollection(PropertyCollection collection, Property prop)
        {
            for (int i = 0; i < collection.Count; i++)
            {
                if (collection[i].Name == prop.Name && collection[i].StaticArrayIndex == prop.StaticArrayIndex)
                {
                    collection[i] = prop;
                    return;
                }
            }

            int insertIdx = collection.Count > 0 && collection[^1] is NoneProperty
                ? collection.Count - 1
                : collection.Count;
            collection.Insert(insertIdx, prop);
        }

        private static void NormalizeClonedPropertyForTarget(Property prop, PropertyInfo targetPropInfo, MEGame targetGame)
        {
            if (prop is ObjectProperty op && targetPropInfo != null
                && targetPropInfo.Type is PropertyType.ObjectProperty or PropertyType.ComponentProperty or PropertyType.InterfaceProperty)
            {
                op.InternalPropType = targetPropInfo.Type;
            }
            else if (prop is StructProperty sp)
            {
                sp.IsImmutable = GlobalUnrealObjectInfo.IsImmutable(sp.StructType, targetGame);
                NormalizeStructChildren(sp.Properties, targetGame);
            }
            else if (prop is ArrayProperty<StructProperty> structArr)
            {
                foreach (StructProperty elem in structArr)
                {
                    elem.IsImmutable = GlobalUnrealObjectInfo.IsImmutable(elem.StructType, targetGame);
                    NormalizeStructChildren(elem.Properties, targetGame);
                }
            }
        }

        private static void NormalizeStructChildren(PropertyCollection props, MEGame targetGame)
        {
            if (props == null)
            {
                return;
            }

            foreach (Property child in props)
            {
                if (child is StructProperty sp)
                {
                    sp.IsImmutable = GlobalUnrealObjectInfo.IsImmutable(sp.StructType, targetGame);
                    NormalizeStructChildren(sp.Properties, targetGame);
                }
                else if (child is ArrayProperty<StructProperty> structArr)
                {
                    foreach (StructProperty elem in structArr)
                    {
                        elem.IsImmutable = GlobalUnrealObjectInfo.IsImmutable(elem.StructType, targetGame);
                        NormalizeStructChildren(elem.Properties, targetGame);
                    }
                }
            }
        }

        private static bool ReplaceArrayContents(ArrayPropertyBase targetArray, ArrayPropertyBase sourceArray, MEGame targetGame)
        {
            switch (targetArray)
            {
                case ArrayProperty<IntProperty> dst when sourceArray is ArrayProperty<IntProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<FloatProperty> dst when sourceArray is ArrayProperty<FloatProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<BoolProperty> dst when sourceArray is ArrayProperty<BoolProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<ByteProperty> dst when sourceArray is ArrayProperty<ByteProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<ByteProperty> dst when sourceArray is ImmutableByteArrayProperty src:
                    dst.Values = src.Bytes.Select(b => new ByteProperty(b)).ToList();
                    return true;
                case ImmutableByteArrayProperty dst when sourceArray is ImmutableByteArrayProperty src:
                    dst.Bytes = src.Bytes;
                    return true;
                case ImmutableByteArrayProperty dst when sourceArray is ArrayProperty<ByteProperty> src:
                    dst.Bytes = src.Values.Select(bp => bp.Value).ToArray();
                    return true;
                case ArrayProperty<NameProperty> dst when sourceArray is ArrayProperty<NameProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<StrProperty> dst when sourceArray is ArrayProperty<StrProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<StringRefProperty> dst when sourceArray is ArrayProperty<StringRefProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<ObjectProperty> dst when sourceArray is ArrayProperty<ObjectProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<EnumProperty> dst when sourceArray is ArrayProperty<EnumProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<DelegateProperty> dst when sourceArray is ArrayProperty<DelegateProperty> src:
                    dst.Values = src.Values;
                    return true;
                case ArrayProperty<StructProperty> dst when sourceArray is ArrayProperty<StructProperty> src:
                    foreach (StructProperty elem in src)
                    {
                        elem.IsImmutable = GlobalUnrealObjectInfo.IsImmutable(elem.StructType, targetGame);
                        NormalizeStructChildren(elem.Properties, targetGame);
                    }
                    dst.Values = src.Values;
                    return true;
                default:
                    return false;
            }
        }

        private static bool InsertElementIntoArray(ArrayPropertyBase targetArray, Property element, int insertIndex, MEGame targetGame)
        {
            static void InsertOrAdd<T>(ArrayProperty<T> arr, T item, int index) where T : Property
            {
                if (index >= 0 && index <= arr.Count)
                {
                    arr.Insert(index, item);
                }
                else
                {
                    arr.Add(item);
                }
            }

            switch (targetArray)
            {
                case ArrayProperty<IntProperty> arr when element is IntProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<FloatProperty> arr when element is FloatProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<BoolProperty> arr when element is BoolProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<ByteProperty> arr when element is ByteProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ImmutableByteArrayProperty imm when element is ByteProperty p:
                {
                    var bytes = imm.Bytes.ToList();
                    if (insertIndex >= 0 && insertIndex <= bytes.Count)
                    {
                        bytes.Insert(insertIndex, p.Value);
                    }
                    else
                    {
                        bytes.Add(p.Value);
                    }
                    imm.Bytes = bytes.ToArray();
                    return true;
                }
                case ArrayProperty<NameProperty> arr when element is NameProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<StrProperty> arr when element is StrProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<StringRefProperty> arr when element is StringRefProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<ObjectProperty> arr when element is ObjectProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<EnumProperty> arr when element is EnumProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<DelegateProperty> arr when element is DelegateProperty p:
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                case ArrayProperty<StructProperty> arr when element is StructProperty p:
                    p.IsImmutable = GlobalUnrealObjectInfo.IsImmutable(p.StructType, targetGame);
                    NormalizeStructChildren(p.Properties, targetGame);
                    InsertOrAdd(arr, p, insertIndex);
                    return true;
                default:
                    return false;
            }
        }

        private static RelinkerOptionsPackage CreateRelinkerOptions(
            IMEPackage sourcePackage,
            IMEPackage targetPackage,
            PackageCache cache,
            List<EntryStringPair> relinkIssues)
        {
            return new RelinkerOptionsPackage
            {
                Cache = cache,
                ErrorOccurredCallback = message => relinkIssues.Add(new EntryStringPair(message)),
                IsCrossGame = sourcePackage.Game != targetPackage.Game && sourcePackage.Game != MEGame.UDK,
                ImportExportDependencies = true,
                PortExportsAsImportsWhenPossible = true
            };
        }

        private static void RelinkPropertyRecursive(
            Property prop,
            IMEPackage sourcePackage,
            IMEPackage targetPackage,
            List<EntryStringPair> relinkIssues)
        {
            using var cache = new PackageCache();
            using var rop = CreateRelinkerOptions(sourcePackage, targetPackage, cache, relinkIssues);
            RelinkPropertyWithOptions(prop, sourcePackage, targetPackage, rop, relinkIssues);
        }

        private static void RelinkPropertyWithOptions(
            Property prop,
            IMEPackage sourcePackage,
            IMEPackage targetPackage,
            RelinkerOptionsPackage rop,
            List<EntryStringPair> relinkIssues)
        {
            switch (prop)
            {
                case ObjectProperty op when op.Value != 0:
                    op.Value = RelinkUIndex(op.Value, sourcePackage, targetPackage, rop, relinkIssues);
                    break;
                case DelegateProperty dp when dp.Value.ContainingObjectUIndex != 0:
                    int relinkedObj = RelinkUIndex(dp.Value.ContainingObjectUIndex, sourcePackage, targetPackage, rop, relinkIssues);
                    dp.Value = new ScriptDelegate(relinkedObj, dp.Value.FunctionName);
                    break;
                case StructProperty sp when sp.Properties != null:
                    foreach (Property child in sp.Properties)
                    {
                        RelinkPropertyWithOptions(child, sourcePackage, targetPackage, rop, relinkIssues);
                    }
                    break;
                case ArrayProperty<ObjectProperty> objArr:
                    foreach (ObjectProperty elem in objArr)
                    {
                        if (elem.Value != 0)
                        {
                            elem.Value = RelinkUIndex(elem.Value, sourcePackage, targetPackage, rop, relinkIssues);
                        }
                    }
                    break;
                case ArrayProperty<DelegateProperty> delArr:
                    foreach (DelegateProperty elem in delArr)
                    {
                        if (elem.Value.ContainingObjectUIndex != 0)
                        {
                            int relinked = RelinkUIndex(elem.Value.ContainingObjectUIndex, sourcePackage, targetPackage, rop, relinkIssues);
                            elem.Value = new ScriptDelegate(relinked, elem.Value.FunctionName);
                        }
                    }
                    break;
                case ArrayProperty<StructProperty> structArr:
                    foreach (StructProperty elem in structArr)
                    {
                        if (elem.Properties != null)
                        {
                            foreach (Property child in elem.Properties)
                            {
                                RelinkPropertyWithOptions(child, sourcePackage, targetPackage, rop, relinkIssues);
                            }
                        }
                    }
                    break;
            }
        }

        private static int RelinkUIndex(
            int sourceUIndex,
            IMEPackage sourcePackage,
            IMEPackage targetPackage,
            RelinkerOptionsPackage rop,
            List<EntryStringPair> relinkIssues)
        {
            IEntry sourceEntry = sourcePackage.GetEntry(sourceUIndex);
            if (sourceEntry == null)
            {
                relinkIssues.Add(new EntryStringPair($"Could not find referenced UIndex {sourceUIndex} in {sourcePackage.FileNameNoExtension}; cleared reference."));
                return 0;
            }

            if (TryRelinkOrPortEntry(sourceEntry, targetPackage, rop, relinkIssues, out IEntry resolvedEntry))
            {
                return resolvedEntry.UIndex;
            }

            return 0;
        }

        private static bool TryRelinkOrPortEntry(
            IEntry sourceEntry,
            IMEPackage targetPackage,
            RelinkerOptionsPackage rop,
            List<EntryStringPair> relinkIssues,
            out IEntry targetEntry)
        {
            targetEntry = targetPackage.FindEntry(sourceEntry.InstancedFullPath, sourceEntry.ClassName);
            if (targetEntry != null)
            {
                return true;
            }

            try
            {
                IEntry parent = EntryExporter.PortParents(sourceEntry, targetPackage, cache: rop.Cache, customROP: rop);
                List<EntryStringPair> issues = EntryImporter.ImportAndRelinkEntries(
                    EntryImporter.PortingOption.CloneAllDependencies,
                    sourceEntry,
                    targetPackage,
                    parent,
                    true,
                    rop,
                    out targetEntry);

                if (issues != null && issues.Count > 0)
                {
                    relinkIssues.AddRange(issues);
                }

                if (targetEntry == null)
                {
                    relinkIssues.Add(new EntryStringPair($"Failed to port {sourceEntry.InstancedFullPath} ({sourceEntry.ClassName}) into {targetPackage.FileNameNoExtension}."));
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                relinkIssues.Add(new EntryStringPair($"Error porting {sourceEntry.InstancedFullPath} ({sourceEntry.ClassName}): {ex.Message}"));
                targetEntry = null;
                return false;
            }
        }
    }

    public partial class InterpreterExportLoader : IDragSource, IDropTarget
    {
        private WeakReference<DependencyObject> _lastDragMouseDownOrigin;

        private void Interpreter_TreeView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _lastDragMouseDownOrigin = e.OriginalSource is DependencyObject depObj
                ? new WeakReference<DependencyObject>(depObj)
                : null;
        }

        private DependencyObject GetLastDragOrigin(IDragInfo dragInfo)
        {
            if (_lastDragMouseDownOrigin != null && _lastDragMouseDownOrigin.TryGetTarget(out DependencyObject origin))
            {
                return origin;
            }

            if (dragInfo?.VisualSource is Visual visual && dragInfo.DragStartPosition != default)
            {
                return VisualTreeHelper.HitTest(visual, dragInfo.DragStartPosition)?.VisualHit;
            }

            return null;
        }

        private bool CanModifyLoadedPropertiesForDrop =>
            CurrentLoadedExport != null
            && CurrentLoadedProperties != null
            && OverrideLoadedProperties == null
            && CurrentLoadedExport.ClassName is not ("Class" or "Function");

        private static bool IsInteractiveDragOrigin(DependencyObject origin)
        {
            DependencyObject current = origin;
            while (current != null && current is not TreeViewItem)
            {
                if (current is TextBoxBase
                    or ComboBox
                    or ComboBoxItem
                    or ButtonBase
                    or Slider
                    or ScrollBar
                    or Thumb
                    or ColorPicker)
                {
                    return true;
                }

                current = GetVisualOrLogicalParent(current);
            }

            return false;
        }

        private static DependencyObject GetVisualOrLogicalParent(DependencyObject obj)
        {
            if (obj == null)
            {
                return null;
            }

            if (obj is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                DependencyObject visualParent = VisualTreeHelper.GetParent(obj);
                if (visualParent != null)
                {
                    return visualParent;
                }
            }

            return LogicalTreeHelper.GetParent(obj);
        }

        private static UPropertyTreeViewEntry ResolveLinkedNodeFromOrigin(UPropertyTreeViewEntry primaryNode, DependencyObject origin)
        {
            if (primaryNode == null || origin == null)
            {
                return primaryNode;
            }

            DependencyObject current = origin;
            while (current != null && current is not TreeViewItem)
            {
                if (current is FrameworkElement fe)
                {
                    if ((fe.Name is "PropertyItem_LinkedSelectionBorder" or "PropertyItem_LinkedOverlay") && primaryNode.LinkedNode != null)
                    {
                        return primaryNode.LinkedNode;
                    }

                    if ((fe.Name is "PropertyItem_SecondLinkedSelectionBorder" or "PropertyItem_SecondLinkedOverlay") && primaryNode.SecondLinkedNode != null)
                    {
                        return primaryNode.SecondLinkedNode;
                    }
                }

                current = GetVisualOrLogicalParent(current);
            }

            return primaryNode;
        }

        private static UPropertyTreeViewEntry ResolveTreeNodeFromOrigin(DependencyObject origin)
        {
            DependencyObject current = origin;
            while (current != null)
            {
                if (current is TreeViewItem tvi && tvi.DataContext is UPropertyTreeViewEntry entry)
                {
                    return ResolveLinkedNodeFromOrigin(entry, origin);
                }

                current = GetVisualOrLogicalParent(current);
            }

            return null;
        }

        private PropertyDragPayload TryCreateDragPayload(UPropertyTreeViewEntry sourceNode)
        {
            if (CurrentLoadedExport?.FileRef == null
                || sourceNode?.Property == null
                || sourceNode.Property is NoneProperty or UnknownProperty)
            {
                return null;
            }

            Property parentProp = sourceNode.UPParent?.Property;
            int arrayIndex = -1;
            if (parentProp is ArrayPropertyBase arr)
            {
                arrayIndex = InterpreterPropertyDragDropHelper.IndexOfPropertyReference(arr.Properties, sourceNode.Property);
            }

            return new PropertyDragPayload(
                sourceNode.Property,
                CurrentLoadedExport,
                parentProp,
                arrayIndex,
                sourceNode,
                this);
        }

        bool IDragSource.CanStartDrag(IDragInfo dragInfo)
        {
            if (CurrentLoadedExport?.FileRef == null || dragInfo == null)
            {
                return false;
            }

            if (dragInfo.SourceItem is not UPropertyTreeViewEntry sourceNode)
            {
                return false;
            }

            DependencyObject originalSource = GetLastDragOrigin(dragInfo);
            if (originalSource != null)
            {
                if (IsInteractiveDragOrigin(originalSource))
                {
                    return false;
                }

                sourceNode = ResolveLinkedNodeFromOrigin(sourceNode, originalSource);
            }

            return sourceNode?.Property is not null and not NoneProperty and not UnknownProperty;
        }

        void IDragSource.StartDrag(IDragInfo dragInfo)
        {
            if (dragInfo?.SourceItem is not UPropertyTreeViewEntry sourceNode)
            {
                return;
            }

            DependencyObject originalSource = GetLastDragOrigin(dragInfo);
            if (originalSource != null)
            {
                if (IsInteractiveDragOrigin(originalSource))
                {
                    return;
                }

                sourceNode = ResolveLinkedNodeFromOrigin(sourceNode, originalSource);
            }

            PropertyDragPayload payload = TryCreateDragPayload(sourceNode);
            if (payload == null)
            {
                return;
            }

            dragInfo.Data = payload;
            dragInfo.Effects = DragDropEffects.Copy;
        }

        void IDragSource.Dropped(IDropInfo dropInfo)
        {
        }

        void IDragSource.DragDropOperationFinished(DragDropEffects operationResult, IDragInfo dragInfo)
        {
        }

        void IDragSource.DragCancelled()
        {
        }

        bool IDragSource.TryCatchOccurredException(Exception exception) => false;

        private UPropertyTreeViewEntry ResolveDropTargetNode(IDropInfo dropInfo)
        {
            if (dropInfo == null)
            {
                return null;
            }

            if (dropInfo.TargetItem is UPropertyTreeViewEntry targetNode)
            {
                if (dropInfo.VisualTarget is Visual visual && dropInfo.DropPosition != default)
                {
                    HitTestResult hit = VisualTreeHelper.HitTest(visual, dropInfo.DropPosition);
                    if (hit?.VisualHit != null)
                    {
                        return ResolveLinkedNodeFromOrigin(targetNode, hit.VisualHit);
                    }
                }

                return targetNode;
            }

            return null;
        }

        void IDropTarget.DragOver(IDropInfo dropInfo)
        {
            if (dropInfo == null)
            {
                return;
            }

            dropInfo.Effects = DragDropEffects.None;
            if (!CanModifyLoadedPropertiesForDrop)
            {
                return;
            }

            UPropertyTreeViewEntry targetNode = ResolveDropTargetNode(dropInfo);

            if (dropInfo.Data is PropertyDragPayload propertyPayload)
            {
                PropertyDropPlan plan = InterpreterPropertyDragDropHelper.PlanPropertyDrop(
                    propertyPayload,
                    CurrentLoadedExport,
                    CurrentLoadedProperties,
                    targetNode,
                    dropInfo.InsertPosition,
                    App.IsDebug);

                if (plan.IsValid)
                {
                    dropInfo.DropTargetAdorner = plan.UseInsertAdorner
                        ? DropTargetAdorners.Insert
                        : DropTargetAdorners.Highlight;
                    dropInfo.Effects = DragDropEffects.Copy;
                }

                return;
            }

            if (dropInfo.Data is TreeViewEntry { Parent: not null, Entry: IEntry sourceEntry })
            {
                PropertyDropPlan plan = InterpreterPropertyDragDropHelper.PlanEntryDrop(
                    sourceEntry,
                    CurrentLoadedExport,
                    targetNode,
                    App.IsDebug);

                if (plan.IsValid)
                {
                    dropInfo.DropTargetAdorner = DropTargetAdorners.Highlight;
                    dropInfo.Effects = DragDropEffects.Copy;
                }
            }
        }

        void IDropTarget.Drop(IDropInfo dropInfo)
        {
            if (dropInfo == null || !CanModifyLoadedPropertiesForDrop)
            {
                return;
            }

            UPropertyTreeViewEntry targetNode = ResolveDropTargetNode(dropInfo);
            PropertyDropResult result = null;

            if (dropInfo.Data is PropertyDragPayload propertyPayload)
            {
                PropertyDropPlan plan = InterpreterPropertyDragDropHelper.PlanPropertyDrop(
                    propertyPayload,
                    CurrentLoadedExport,
                    CurrentLoadedProperties,
                    targetNode,
                    dropInfo.InsertPosition,
                    App.IsDebug);

                if (!plan.IsValid)
                {
                    return;
                }

                result = InterpreterPropertyDragDropHelper.ApplyPropertyDrop(
                    propertyPayload,
                    plan,
                    CurrentLoadedExport,
                    CurrentLoadedProperties);
            }
            else if (dropInfo.Data is TreeViewEntry { Parent: not null, Entry: IEntry sourceEntry })
            {
                PropertyDropPlan plan = InterpreterPropertyDragDropHelper.PlanEntryDrop(
                    sourceEntry,
                    CurrentLoadedExport,
                    targetNode,
                    App.IsDebug);

                if (!plan.IsValid)
                {
                    return;
                }

                result = InterpreterPropertyDragDropHelper.ApplyEntryDrop(
                    sourceEntry,
                    plan,
                    CurrentLoadedExport);
            }

            if (result == null)
            {
                return;
            }

            if (!result.Success)
            {
                if (!string.IsNullOrEmpty(result.ErrorMessage))
                {
                    MessageBox.Show(Window.GetWindow(this), result.ErrorMessage, "Property Drag & Drop", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                return;
            }

            ResetPropertyFilterPreState();
            WriteCurrentLoadedPropertiesAndReload();

            if (StatusBar_LeftMostText != null && !string.IsNullOrEmpty(result.StatusMessage))
            {
                StatusBar_LeftMostText.Text = result.StatusMessage;
            }

            if (result.RelinkIssues.Count > 0)
            {
                var dialog = new ListDialog(
                    result.RelinkIssues,
                    "Relink report",
                    "The property was copied, but some referenced objects reported relinking issues.",
                    Window.GetWindow(this));
                dialog.Show();
            }
        }
    }
}
