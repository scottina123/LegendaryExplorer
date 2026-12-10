using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    internal sealed class TagScanner : AssetScanner, IDisposable
    {
        private readonly Dictionary<int, string> _directTags = [];
        private readonly Dictionary<int, PropertyCollection> _parsedProperties = [];
        private readonly List<ScopedExport> _scopedExports = [];
        private readonly List<int> _objRefs = [];
        private readonly PackageNameTableInfo _nameTable;
        // 0 = unknown, 1 = not in scope, 2 = under PersistentLevel or Sequence
        private readonly byte[] _scopeCache;
        private byte[] _propSlab;
        private int _propSlabLength;

        public TagScanner(IMEPackage package = null, PackageNameTableInfo nameTable = null)
        {
            _nameTable = nameTable;
            if (package is not null)
            {
                _scopeCache = new byte[package.ExportCount + 1];
            }
        }

        public List<int> ObjectRefBuffer => _objRefs;

        public bool IsExportInReferenceScope(ExportEntry export) =>
            !export.IsDefaultObject && IsUnderPersistentLevelOrSequence(export);

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            bool isInReferenceScope = !e.IsDefault && IsUnderPersistentLevelOrSequence(e.Export);
            ScanExportStructured(e, db, isInReferenceScope, hasTagRef: false, refStart: 0, refEnd: 0, needsFallback: isInReferenceScope);
        }

        public void ScanExportStructured(
            ExportScanInfo e,
            ConcurrentAssetDB db,
            bool isInReferenceScope,
            bool hasTagRef,
            int refStart,
            int refEnd,
            bool needsFallback)
        {
            if (isInReferenceScope)
            {
                bool hasRefs = refEnd > refStart;
                bool hasCandidateProps = hasTagRef || hasRefs || needsFallback;
                bool hasExportArchetype = e.Export.idxArchetype > 0;
                if (hasCandidateProps || hasExportArchetype)
                {
                    int propStart = e.PropertyStart;
                    int slabOffset = 0;
                    int propEnd = 0;
                    if (hasCandidateProps && !e.HasParsedProperties)
                    {
                        ReadOnlySpan<byte> data = e.DataReadOnly;
                        propEnd = e.PropsEnd >= 0 ? Math.Min(e.PropsEnd, data.Length) : data.Length;
                        slabOffset = CopyToPropSlab(data[..propEnd]);
                    }
                    else if (hasCandidateProps)
                    {
                        _parsedProperties[e.Export.UIndex] = e.Properties;
                    }

                    _scopedExports.Add(new ScopedExport(
                        e.Export, e.FileKey, e.IsDlc, e.IsMod,
                        propStart, slabOffset, propEnd,
                        hasTagRef, refStart, refEnd, needsFallback));
                }
            }

            // Unified property walk already detected whether a top-level Tag property exists.
            if (!e.HasTopLevelTagProperty)
            {
                return;
            }

            PropertyCollection properties = e.Properties;
            string tag = NormalizeTag(GetTag(properties));
            if (tag is null)
            {
                return;
            }

            _directTags[e.Export.UIndex] = tag;
            if (isInReferenceScope)
            {
                _parsedProperties[e.Export.UIndex] = properties;
            }

            // Default objects may supply an inherited tag, but they are not themselves search results.
            if (!e.IsDefault)
            {
                AddUsage(db, tag, CreateUsage(e, TagUsageContext.TaggedObject, "Tag"));
            }
        }

        public void CompletePackageScan(IMEPackage package, ConcurrentAssetDB db, Func<bool> isCanceled)
        {
            if (_scopedExports.Count == 0 || isCanceled())
            {
                return;
            }

            // Resolve effective tags once per package. Following a reference now becomes a dictionary
            // lookup instead of repeatedly deserializing the referenced export and its archetype chain.
            var effectiveTags = new Dictionary<int, string>(_directTags);
            if (_directTags.Count > 0)
            {
                foreach (ExportEntry export in package.Exports)
                {
                    if (export.idxArchetype > 0 && TryResolveEffectiveTag(export, effectiveTags, out string tag))
                    {
                        effectiveTags[export.UIndex] = tag;
                    }
                }
            }

            bool[] isTagReferenceName = _nameTable?.IsTagReferenceName ?? GetTagReferenceNameFlags(package);
            bool hasTagReferenceNames = _nameTable?.HasTagReferenceNames ?? (Array.IndexOf(isTagReferenceName, true) >= 0);
            bool[] hasEffectiveTag = null;
            bool hasAnyEffectiveTag = effectiveTags.Count > 0;
            if (hasAnyEffectiveTag)
            {
                hasEffectiveTag = new bool[package.ExportCount + 1];
                foreach (int uIndex in effectiveTags.Keys)
                {
                    if (uIndex > 0 && uIndex < hasEffectiveTag.Length)
                    {
                        hasEffectiveTag[uIndex] = true;
                    }
                }
            }

            bool isNativeEndian = package.Endian.IsNative;

            foreach (ScopedExport scopedExport in _scopedExports)
            {
                if (isCanceled())
                {
                    return;
                }

                string archetypeTag = null;
                bool hasArchetypeTag = hasAnyEffectiveTag
                                       && scopedExport.Export.idxArchetype > 0
                                       && scopedExport.Export.Archetype is ExportEntry archetype
                                       && TryResolveEffectiveTag(archetype, effectiveTags, out archetypeTag);

                bool hasTagReferenceCandidate;
                bool hasObjectReferenceCandidate;
                if (scopedExport.NeedsFallback)
                {
                    (hasTagReferenceCandidate, hasObjectReferenceCandidate) =
                        FindPotentialReferences(scopedExport, _propSlab, isNativeEndian, isTagReferenceName, hasTagReferenceNames, hasEffectiveTag, hasAnyEffectiveTag);
                }
                else
                {
                    hasTagReferenceCandidate = scopedExport.HasTagRef;
                    hasObjectReferenceCandidate = false;
                    if (hasAnyEffectiveTag)
                    {
                        for (int i = scopedExport.RefStart; i < scopedExport.RefEnd; i++)
                        {
                            if (hasEffectiveTag[_objRefs[i]])
                            {
                                hasObjectReferenceCandidate = true;
                                break;
                            }
                        }
                    }
                }

                if (!hasArchetypeTag && !hasTagReferenceCandidate && !hasObjectReferenceCandidate)
                {
                    continue;
                }

                string objectName = scopedExport.Export.ObjectName.Instanced;
                string className = scopedExport.Export.ClassName;
                var indexedUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (hasArchetypeTag)
                {
                    AddUsage(db, archetypeTag,
                        CreateUsage(scopedExport, objectName, className, TagUsageContext.ArchetypeReference, "Archetype"), indexedUsages);
                }

                if (!hasTagReferenceCandidate && !hasObjectReferenceCandidate)
                {
                    continue;
                }

                PropertyCollection properties;
                try
                {
                    if (!_parsedProperties.TryGetValue(scopedExport.Export.UIndex, out properties))
                    {
                        properties = scopedExport.Export.IsDataLoaded()
                            ? scopedExport.Export.GetProperties(propStartPos: scopedExport.PropStart)
                            : scopedExport.Export.GetPropertiesFromBuffer(_propSlab, scopedExport.SlabOffset, scopedExport.SlabLength, scopedExport.PropStart);
                    }
                }
                catch
                {
                    continue;
                }

                if (hasTagReferenceCandidate)
                {
                    ScanTagProperties(properties, scopedExport, objectName, className, db, indexedUsages);
                }

                if (hasObjectReferenceCandidate)
                {
                    ScanObjectReferences(properties, effectiveTags, scopedExport, objectName, className, db, indexedUsages);
                }
            }
        }

        public void Dispose()
        {
            if (_propSlab is not null)
            {
                ArrayPool<byte>.Shared.Return(_propSlab);
                _propSlab = null;
                _propSlabLength = 0;
            }
        }

        private int CopyToPropSlab(ReadOnlySpan<byte> bytes)
        {
            int len = bytes.Length;
            if (len == 0)
            {
                return 0;
            }

            int required = _propSlabLength + len;
            if (_propSlab is null || required > _propSlab.Length)
            {
                int newSize = Math.Max(required, _propSlab is null ? 65536 : _propSlab.Length * 2);
                byte[] next = ArrayPool<byte>.Shared.Rent(newSize);
                if (_propSlab is not null)
                {
                    if (_propSlabLength > 0)
                    {
                        _propSlab.AsSpan(0, _propSlabLength).CopyTo(next);
                    }
                    ArrayPool<byte>.Shared.Return(_propSlab);
                }
                _propSlab = next;
            }

            int offset = _propSlabLength;
            bytes.CopyTo(_propSlab.AsSpan(offset, len));
            _propSlabLength = required;
            return offset;
        }

        private bool TryResolveEffectiveTag(ExportEntry export, Dictionary<int, string> effectiveTags, out string tag)
        {
            int remainingDepth = export.FileRef.ExportCount + 1;
            for (ExportEntry current = export; current is not null && remainingDepth-- > 0;
                 current = current.Archetype as ExportEntry)
            {
                if (effectiveTags.TryGetValue(current.UIndex, out tag)
                    || _directTags.TryGetValue(current.UIndex, out tag))
                {
                    return true;
                }
            }

            tag = null;
            return false;
        }

        private static (bool HasTagReference, bool HasObjectReference) FindPotentialReferences(
            ScopedExport scopedExport,
            byte[] propSlab,
            bool isNativeEndian,
            bool[] isTagReferenceName,
            bool checkTagReferences,
            bool[] hasEffectiveTag,
            bool checkObjectReferences)
        {
            if (!checkTagReferences && !checkObjectReferences)
            {
                return (false, false);
            }

            if (!isNativeEndian)
            {
                return (checkTagReferences, checkObjectReferences);
            }

            int start = scopedExport.PropStart;
            int end = scopedExport.SlabLength;
            if (propSlab is null || start >= end)
            {
                return (checkTagReferences, checkObjectReferences);
            }

            ReadOnlySpan<byte> data = propSlab.AsSpan(scopedExport.SlabOffset + start, end - start);
            bool hasTagReference = false;
            bool hasObjectReference = false;
            int tagNameLen = isTagReferenceName.Length;
            int effTagLen = hasEffectiveTag?.Length ?? 0;

            for (int pos = 0; pos + sizeof(int) <= data.Length; pos++)
            {
                int value = MemoryMarshal.Read<int>(data[pos..]);
                if (!hasTagReference && checkTagReferences && (uint)value < (uint)tagNameLen && isTagReferenceName[value])
                {
                    hasTagReference = true;
                }

                if (!hasObjectReference && checkObjectReferences && (uint)value < (uint)effTagLen && hasEffectiveTag[value])
                {
                    hasObjectReference = true;
                }

                if ((!checkTagReferences || hasTagReference) && (!checkObjectReferences || hasObjectReference))
                {
                    break;
                }
            }

            return (hasTagReference, hasObjectReference);
        }

        private static bool[] GetTagReferenceNameFlags(IMEPackage package)
        {
            var flags = new bool[package.NameCount];
            for (int i = 0; i < flags.Length; i++)
            {
                flags[i] = IsTagReferenceProperty(package.GetNameEntry(i));
            }

            return flags;
        }

        private bool IsUnderPersistentLevelOrSequence(ExportEntry export)
        {
            if (_scopeCache is null)
            {
                for (IEntry ancestor = export.Parent; ancestor is not null; ancestor = ancestor.Parent)
                {
                    if (string.Equals(ancestor.ObjectName.Name, "PersistentLevel", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ancestor.ClassName, "Sequence", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }

            int uIndex = export.UIndex;
            if ((uint)uIndex < (uint)_scopeCache.Length)
            {
                byte cached = _scopeCache[uIndex];
                if (cached != 0)
                {
                    return cached == 2;
                }
            }

            bool result = false;
            IEntry parent = export.Parent;
            if (parent is not null)
            {
                if (string.Equals(parent.ObjectName.Name, "PersistentLevel", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(parent.ClassName, "Sequence", StringComparison.OrdinalIgnoreCase))
                {
                    result = true;
                }
                else if (parent is ExportEntry parentExport)
                {
                    result = IsUnderPersistentLevelOrSequence(parentExport);
                }
                else
                {
                    for (IEntry ancestor = parent.Parent; ancestor is not null; ancestor = ancestor.Parent)
                    {
                        if (string.Equals(ancestor.ObjectName.Name, "PersistentLevel", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(ancestor.ClassName, "Sequence", StringComparison.OrdinalIgnoreCase))
                        {
                            result = true;
                            break;
                        }
                    }
                }
            }

            if ((uint)uIndex < (uint)_scopeCache.Length)
            {
                _scopeCache[uIndex] = result ? (byte)2 : (byte)1;
            }

            return result;
        }

        private static string GetTag(PropertyCollection properties)
        {
            if (properties?.GetProp<NameProperty>("Tag") is { } nameTag)
            {
                return nameTag.Value.Instanced;
            }

            return properties?.GetProp<StrProperty>("Tag")?.Value;
        }

        private static void ScanTagProperties(
            PropertyCollection properties,
            ScopedExport e,
            string objectName,
            string className,
            ConcurrentAssetDB db,
            HashSet<string> indexedUsages,
            string prefix = null)
        {
            if (properties is null)
            {
                return;
            }

            foreach (Property property in properties)
            {
                string propertyName = property.Name.Name;

                switch (property)
                {
                    case NameProperty nameProperty when IsTagReferenceProperty(propertyName):
                        AddUsage(db, nameProperty.Value.Instanced, CreateUsage(e, objectName, className, TagUsageContext.TagPropertyReference, GetReference(prefix, propertyName)), indexedUsages);
                        break;
                    case StrProperty stringProperty when IsTagReferenceProperty(propertyName):
                        AddUsage(db, stringProperty.Value, CreateUsage(e, objectName, className, TagUsageContext.TagPropertyReference, GetReference(prefix, propertyName)), indexedUsages);
                        break;
                    case StructProperty structProperty:
                        if (HasTagReferenceProperties(structProperty.Properties))
                        {
                            ScanTagProperties(structProperty.Properties, e, objectName, className, db, indexedUsages, GetReference(prefix, propertyName));
                        }
                        break;
                    case ArrayProperty<NameProperty> nameArray when IsTagReferenceProperty(propertyName):
                    {
                        string reference = GetReference(prefix, propertyName);
                        for (int i = 0; i < nameArray.Count; i++)
                        {
                            AddUsage(db, nameArray[i].Value.Instanced, CreateUsage(e, objectName, className, TagUsageContext.TagPropertyReference, $"{reference}[{i}]"), indexedUsages);
                        }
                        break;
                    }
                    case ArrayProperty<StrProperty> stringArray when IsTagReferenceProperty(propertyName):
                    {
                        string reference = GetReference(prefix, propertyName);
                        for (int i = 0; i < stringArray.Count; i++)
                        {
                            AddUsage(db, stringArray[i].Value, CreateUsage(e, objectName, className, TagUsageContext.TagPropertyReference, $"{reference}[{i}]"), indexedUsages);
                        }
                        break;
                    }
                    case ArrayProperty<StructProperty> structArray:
                    {
                        string reference = null;
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            if (HasTagReferenceProperties(structArray[i].Properties))
                            {
                                reference ??= GetReference(prefix, propertyName);
                                ScanTagProperties(structArray[i].Properties, e, objectName, className, db, indexedUsages, $"{reference}[{i}]");
                            }
                        }
                        break;
                    }
                }
            }
        }

        private static bool HasTagReferenceProperties(PropertyCollection properties)
        {
            if (properties is null)
            {
                return false;
            }

            foreach (Property property in properties)
            {
                switch (property)
                {
                    case NameProperty or StrProperty or ArrayProperty<NameProperty> or ArrayProperty<StrProperty>
                        when IsTagReferenceProperty(property.Name.Name):
                        return true;
                    case StructProperty structProperty when HasTagReferenceProperties(structProperty.Properties):
                        return true;
                    case ArrayProperty<StructProperty> structArray:
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            if (HasTagReferenceProperties(structArray[i].Properties))
                            {
                                return true;
                            }
                        }
                        break;
                }
            }

            return false;
        }

        private static bool IsTagReferenceProperty(string propertyName) =>
            !string.Equals(propertyName, "Tag", StringComparison.OrdinalIgnoreCase)
            && propertyName?.Contains("Tag", StringComparison.OrdinalIgnoreCase) == true;

        private static void ScanObjectReferences(
            PropertyCollection properties,
            Dictionary<int, string> effectiveTags,
            ScopedExport e,
            string objectName,
            string className,
            ConcurrentAssetDB db,
            HashSet<string> indexedUsages,
            string prefix = null)
        {
            if (properties is null)
            {
                return;
            }

            foreach (Property property in properties)
            {
                switch (property)
                {
                    case ObjectProperty objectProperty when objectProperty.Value != 0:
                        if (effectiveTags.TryGetValue(objectProperty.Value, out string objectTag))
                        {
                            AddUsage(db, objectTag, CreateUsage(e, objectName, className, TagUsageContext.ObjectReference, GetReference(prefix, property.Name.Name)), indexedUsages);
                        }
                        break;
                    case DelegateProperty delegateProperty when delegateProperty.Value.ContainingObjectUIndex != 0:
                        if (effectiveTags.TryGetValue(delegateProperty.Value.ContainingObjectUIndex, out string delegateTag))
                        {
                            AddUsage(db, delegateTag, CreateUsage(e, objectName, className, TagUsageContext.ObjectReference, GetReference(prefix, property.Name.Name)), indexedUsages);
                        }
                        break;
                    case StructProperty structProperty:
                        if (HasTaggedObjectReference(structProperty.Properties, effectiveTags))
                        {
                            ScanObjectReferences(structProperty.Properties, effectiveTags, e, objectName, className, db, indexedUsages, GetReference(prefix, property.Name.Name));
                        }
                        break;
                    case ArrayProperty<ObjectProperty> objectArray:
                    {
                        string reference = null;
                        for (int i = 0; i < objectArray.Count; i++)
                        {
                            if (objectArray[i].Value != 0 && effectiveTags.TryGetValue(objectArray[i].Value, out string elementTag))
                            {
                                reference ??= GetReference(prefix, property.Name.Name);
                                AddUsage(db, elementTag, CreateUsage(e, objectName, className, TagUsageContext.ObjectReference, $"{reference}[{i}]"), indexedUsages);
                            }
                        }
                        break;
                    }
                    case ArrayProperty<StructProperty> structArray:
                    {
                        string reference = null;
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            if (HasTaggedObjectReference(structArray[i].Properties, effectiveTags))
                            {
                                reference ??= GetReference(prefix, property.Name.Name);
                                ScanObjectReferences(structArray[i].Properties, effectiveTags, e, objectName, className, db, indexedUsages, $"{reference}[{i}]");
                            }
                        }
                        break;
                    }
                }
            }
        }

        private static bool HasTaggedObjectReference(PropertyCollection properties, Dictionary<int, string> effectiveTags)
        {
            if (properties is null)
            {
                return false;
            }

            foreach (Property property in properties)
            {
                switch (property)
                {
                    case ObjectProperty objectProperty when objectProperty.Value != 0 && effectiveTags.ContainsKey(objectProperty.Value):
                        return true;
                    case DelegateProperty delegateProperty when delegateProperty.Value.ContainingObjectUIndex != 0
                                                                && effectiveTags.ContainsKey(delegateProperty.Value.ContainingObjectUIndex):
                        return true;
                    case StructProperty structProperty when HasTaggedObjectReference(structProperty.Properties, effectiveTags):
                        return true;
                    case ArrayProperty<ObjectProperty> objectArray:
                        for (int i = 0; i < objectArray.Count; i++)
                        {
                            if (objectArray[i].Value != 0 && effectiveTags.ContainsKey(objectArray[i].Value))
                            {
                                return true;
                            }
                        }
                        break;
                    case ArrayProperty<StructProperty> structArray:
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            if (HasTaggedObjectReference(structArray[i].Properties, effectiveTags))
                            {
                                return true;
                            }
                        }
                        break;
                }
            }

            return false;
        }

        private static string GetReference(string prefix, string propertyName) =>
            string.IsNullOrWhiteSpace(prefix) ? propertyName : $"{prefix}.{propertyName}";

        private static TagUsage CreateUsage(ExportScanInfo e, TagUsageContext context, string reference) =>
            new(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, e.ObjectNameInstanced, e.ClassName, context, reference);

        private static TagUsage CreateUsage(ScopedExport e, string objectName, string className, TagUsageContext context, string reference) =>
            new(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, objectName, className, context, reference);

        private static string NormalizeTag(string tag)
        {
            string normalizedTag = tag?.Trim();
            return string.IsNullOrWhiteSpace(normalizedTag)
                   || string.Equals(normalizedTag, "None", StringComparison.OrdinalIgnoreCase)
                ? null
                : normalizedTag;
        }

        private static void AddUsage(
            ConcurrentAssetDB db,
            string tag,
            TagUsage usage,
            HashSet<string> indexedUsages = null)
        {
            string normalizedTag = NormalizeTag(tag);
            if (normalizedTag is null
                || indexedUsages is not null && !indexedUsages.Add($"{(int)usage.Context}\0{normalizedTag}"))
            {
                return;
            }

            TagRecord record = db.GeneratedTags.GetOrAdd(normalizedTag, static value => new TagRecord(value));
            lock (record)
            {
                record.Usages.Add(usage);
            }
        }

        private readonly record struct ScopedExport(
            ExportEntry Export,
            int FileKey,
            bool IsDlc,
            bool IsMod,
            int PropStart,
            int SlabOffset,
            int SlabLength,
            bool HasTagRef,
            int RefStart,
            int RefEnd,
            bool NeedsFallback);
    }
}
