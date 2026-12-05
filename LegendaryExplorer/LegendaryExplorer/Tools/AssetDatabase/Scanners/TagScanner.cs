using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    internal sealed class TagScanner : AssetScanner
    {
        private readonly Dictionary<int, string> _directTags = [];
        private readonly Dictionary<int, PropertyCollection> _parsedProperties = [];
        private readonly List<ScopedExport> _scopedExports = [];

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            bool isInReferenceScope = !e.IsDefault && IsUnderPersistentLevelOrSequence(e.Export);
            if (isInReferenceScope)
            {
                _scopedExports.Add(new ScopedExport(e.Export, e.FileKey, e.IsDlc, e.IsMod, e.ObjectNameInstanced, e.ClassName));
            }

            // ClassScanner already performs a cheap raw parse of the top-level property headers.
            // Only materialize properties here when it found an actual Tag declaration.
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
            foreach (ExportEntry export in package.Exports)
            {
                if (TryResolveEffectiveTag(export, effectiveTags, out string tag))
                {
                    effectiveTags[export.UIndex] = tag;
                }
            }

            bool[] isTagReferenceName = GetTagReferenceNameFlags(package);
            bool hasTagReferenceNames = Array.IndexOf(isTagReferenceName, true) >= 0;
            // Lookup by UIndex: FindPotentialReferences checks every byte offset of the property data,
            // so it uses arrays rather than hashing each value.
            bool[] hasEffectiveTag = new bool[package.ExportCount + 1];
            foreach (int uIndex in effectiveTags.Keys)
            {
                if (uIndex > 0 && uIndex < hasEffectiveTag.Length)
                {
                    hasEffectiveTag[uIndex] = true;
                }
            }

            foreach (ScopedExport scopedExport in _scopedExports)
            {
                if (isCanceled())
                {
                    return;
                }

                string archetypeTag = null;
                bool hasArchetypeTag = scopedExport.Export.Archetype is ExportEntry archetype
                                       && TryResolveEffectiveTag(archetype, effectiveTags, out archetypeTag);

                (bool hasTagReferenceCandidate, bool hasObjectReferenceCandidate) =
                    FindPotentialReferences(scopedExport.Export, isTagReferenceName, hasTagReferenceNames, hasEffectiveTag, effectiveTags.Count > 0);
                if (!hasArchetypeTag && !hasTagReferenceCandidate && !hasObjectReferenceCandidate)
                {
                    continue;
                }

                var indexedUsages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (hasArchetypeTag)
                {
                    AddUsage(db, archetypeTag,
                        CreateUsage(scopedExport, TagUsageContext.ArchetypeReference, "Archetype"), indexedUsages);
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
                        properties = scopedExport.Export.GetProperties();
                    }
                }
                catch
                {
                    continue;
                }

                if (hasTagReferenceCandidate)
                {
                    ScanTagProperties(properties, scopedExport, db, indexedUsages);
                }

                if (hasObjectReferenceCandidate)
                {
                    ScanObjectReferences(properties, effectiveTags, scopedExport, db, indexedUsages);
                }
            }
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
            ExportEntry export,
            bool[] isTagReferenceName,
            bool checkTagReferences,
            bool[] hasEffectiveTag,
            bool checkObjectReferences)
        {
            if (!checkTagReferences && !checkObjectReferences)
            {
                return (false, false);
            }

            // propsEnd() uses a lightweight header walk on native-endian packages. For uncommon
            // non-native packages, retain the exact behavior by allowing the full property scan.
            if (!export.FileRef.Endian.IsNative)
            {
                return (checkTagReferences, checkObjectReferences);
            }

            ReadOnlySpan<byte> data = export.DataReadOnly;
            int start = export.GetPropertyStart();
            int end;
            try
            {
                end = Math.Min(export.propsEnd(), data.Length);
            }
            catch
            {
                return (checkTagReferences, checkObjectReferences);
            }

            bool hasTagReference = false;
            bool hasObjectReference = false;
            for (int pos = start; pos + sizeof(int) <= end; pos++)
            {
                int value = MemoryMarshal.Read<int>(data[pos..]);
                if (!hasTagReference && (uint)value < (uint)isTagReferenceName.Length && isTagReferenceName[value])
                {
                    hasTagReference = true;
                }

                if (!hasObjectReference && value > 0 && value < hasEffectiveTag.Length && hasEffectiveTag[value])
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

        private static bool IsUnderPersistentLevelOrSequence(ExportEntry export)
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

        private static string GetTag(PropertyCollection properties)
        {
            if (properties?.GetProp<NameProperty>("Tag") is { } nameTag)
            {
                return nameTag.Value.Instanced;
            }

            return properties?.GetProp<StrProperty>("Tag")?.Value;
        }

        // The scans below build a property's reference path only when it is recorded, or when a struct below it
        // holds something that will be: building a path for every property allocated gigabytes of unused strings.
        // They visit properties in the same order as before, so the first usage of each tag is unchanged.

        private static void ScanTagProperties(
            PropertyCollection properties,
            ScopedExport e,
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
                        AddUsage(db, nameProperty.Value.Instanced, CreateUsage(e, TagUsageContext.TagPropertyReference, GetReference(prefix, propertyName)), indexedUsages);
                        break;
                    case StrProperty stringProperty when IsTagReferenceProperty(propertyName):
                        AddUsage(db, stringProperty.Value, CreateUsage(e, TagUsageContext.TagPropertyReference, GetReference(prefix, propertyName)), indexedUsages);
                        break;
                    case StructProperty structProperty:
                        if (HasTagReferenceProperties(structProperty.Properties))
                        {
                            ScanTagProperties(structProperty.Properties, e, db, indexedUsages, GetReference(prefix, propertyName));
                        }
                        break;
                    case ArrayProperty<NameProperty> nameArray when IsTagReferenceProperty(propertyName):
                    {
                        string reference = GetReference(prefix, propertyName);
                        for (int i = 0; i < nameArray.Count; i++)
                        {
                            AddUsage(db, nameArray[i].Value.Instanced, CreateUsage(e, TagUsageContext.TagPropertyReference, $"{reference}[{i}]"), indexedUsages);
                        }
                        break;
                    }
                    case ArrayProperty<StrProperty> stringArray when IsTagReferenceProperty(propertyName):
                    {
                        string reference = GetReference(prefix, propertyName);
                        for (int i = 0; i < stringArray.Count; i++)
                        {
                            AddUsage(db, stringArray[i].Value, CreateUsage(e, TagUsageContext.TagPropertyReference, $"{reference}[{i}]"), indexedUsages);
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
                                ScanTagProperties(structArray[i].Properties, e, db, indexedUsages, $"{reference}[{i}]");
                            }
                        }
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// True if <see cref="ScanTagProperties"/> could record a usage from <paramref name="properties"/>.
        /// </summary>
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
                            AddUsage(db, objectTag, CreateUsage(e, TagUsageContext.ObjectReference, GetReference(prefix, property.Name.Name)), indexedUsages);
                        }
                        break;
                    case DelegateProperty delegateProperty when delegateProperty.Value.ContainingObjectUIndex != 0:
                        if (effectiveTags.TryGetValue(delegateProperty.Value.ContainingObjectUIndex, out string delegateTag))
                        {
                            AddUsage(db, delegateTag, CreateUsage(e, TagUsageContext.ObjectReference, GetReference(prefix, property.Name.Name)), indexedUsages);
                        }
                        break;
                    case StructProperty structProperty:
                        if (HasTaggedObjectReference(structProperty.Properties, effectiveTags))
                        {
                            ScanObjectReferences(structProperty.Properties, effectiveTags, e, db, indexedUsages, GetReference(prefix, property.Name.Name));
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
                                AddUsage(db, elementTag, CreateUsage(e, TagUsageContext.ObjectReference, $"{reference}[{i}]"), indexedUsages);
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
                                ScanObjectReferences(structArray[i].Properties, effectiveTags, e, db, indexedUsages, $"{reference}[{i}]");
                            }
                        }
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// True if <see cref="ScanObjectReferences"/> could record a usage from <paramref name="properties"/>.
        /// </summary>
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

        private static TagUsage CreateUsage(ScopedExport e, TagUsageContext context, string reference) =>
            new(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, e.ObjectName, e.ClassName, context, reference);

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
            string ObjectName,
            string ClassName);
    }
}
