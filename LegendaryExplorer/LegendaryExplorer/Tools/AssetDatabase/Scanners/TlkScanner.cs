using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    internal sealed class TlkScanner : AssetScanner
    {
        private static readonly Regex CoalescedIniAssignmentRegex = new(@"^(?<key>[^=;\r\n]+?)\s*=\s*(?<value>\d+)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex LargeIntegerRegex = new(@"^\d{5,10}$", RegexOptions.Compiled);
        private static readonly Regex CoalescedTlkReferenceRegex = new(@"\b\d{5,10}\b", RegexOptions.Compiled);
        private static readonly string[] TlkLikeKeyTokens =
        [
            "strref",
            "string",
            "text",
            "title",
            "description",
            "name",
            "subtitle",
            "message",
            "caption",
            "hint",
            "help",
            "body"
        ];

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.IsDefault)
            {
                return;
            }

            switch (e.ClassName)
            {
                case "BioCodexMap":
                    ScanCodexMap(e, db);
                    break;
                case "BioQuestMap":
                    ScanQuestMap(e, db);
                    break;
            }

            // Most exports hold no string refs, and parsing every export's properties is one of the most expensive
            // parts of database generation. Parse only the exports whose property headers show they can hold one.
            bool mayContainStringRefs = e.HasPrecomputedStringRefProbe
                ? e.MayContainStringRefs
                : StringRefPropertyProbe.MayContainStringRefs(e.Export, e.DataReadOnly, e.PropertyStart);
            if (!mayContainStringRefs)
            {
                return;
            }

            ScanPropertyCollection(e.Properties, db, e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, e.ClassName);
        }

        public void ScanCoalescedFile(string filePath, int fileKey, ConcurrentAssetDB db)
        {
            InferCoalescedFlags(filePath, out bool isInDlc, out bool isInMod);
            using var fs = File.OpenRead(filePath);
            ScanCoalescedStream(fs, filePath, fileKey, isInDlc, isInMod, db);
        }

        public void ScanCoalescedFile(string filePath, int fileKey, ConcurrentAssetDB db, Stream inputStream)
        {
            InferCoalescedFlags(filePath, out bool isInDlc, out bool isInMod);
            ScanCoalescedStream(inputStream, filePath, fileKey, isInDlc, isInMod, db);
        }

        private static void ScanCoalescedStream(Stream inputStream, string filePath, int fileKey, bool isInDlc, bool isInMod, ConcurrentAssetDB db)
        {
            inputStream.Position = 0;
            if (CoalescedConverter.IsGame3Coalesced(inputStream))
            {
                inputStream.Position = 0;
                var xmlMap = CoalescedConverter.DecompileGame3ToMemory(inputStream);
                foreach (var (innerFileName, content) in xmlMap)
                {
                    ScanGame3CoalescedContent(content, innerFileName, fileKey, isInDlc, isInMod, db);
                }
            }
            else
            {
                inputStream.Position = 0;
                var iniMap = CoalescedConverter.DecompileLE1LE2ToMemory(inputStream, Path.GetFileName(filePath));
                foreach (var (innerFileName, content) in iniMap)
                {
                    ScanLegacyCoalescedContent(content.ToString(), innerFileName, fileKey, isInDlc, isInMod, db);
                }
            }
        }

        private static void ScanCodexMap(ExportScanInfo e, ConcurrentAssetDB db)
        {
            e.EnsureFullExportLoaded();
            var codexMap = ObjectBinary.From<BioCodexMap>(e.Export);
            foreach (var section in codexMap.Sections)
            {
                AddUsage(db, section.Title, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Codex, section.ID, null, "Section Title"));
                AddUsage(db, section.Description, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Codex, section.ID, null, "Section Description"));
            }

            foreach (var page in codexMap.Pages)
            {
                AddUsage(db, page.Title, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Codex, page.ID, null, "Page Title"));
                AddUsage(db, page.Description, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Codex, page.ID, null, "Page Description"));
            }
        }

        private static void ScanQuestMap(ExportScanInfo e, ConcurrentAssetDB db)
        {
            e.EnsureFullExportLoaded();
            var questMap = ObjectBinary.From<BioQuestMap>(e.Export);
            foreach (var quest in questMap.Quests)
            {
                foreach (var goal in quest.Goals)
                {
                    AddUsage(db, goal.Name, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Quest, quest.ID, null, "Goal Name"));
                    AddUsage(db, goal.Description, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Quest, quest.ID, null, "Goal Description"));
                }

                foreach (var task in quest.Tasks)
                {
                    AddUsage(db, task.Name, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Quest, quest.ID, null, "Task Name"));
                    AddUsage(db, task.Description, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Quest, quest.ID, null, "Task Description"));
                }

                foreach (var plotItem in quest.PlotItems)
                {
                    AddUsage(db, plotItem.Name, new TlkUsage(e.FileKey, e.Export.UIndex, e.IsDlc, e.IsMod, TlkUsageContext.Quest, quest.ID, null, "Plot Item Name"));
                }
            }
        }

        private readonly struct PathFrame
        {
            public readonly string Name;
            public readonly int ArrayIndex;
            public readonly string StructType;

            public PathFrame(string name, int arrayIndex = -1, string structType = null)
            {
                Name = name;
                ArrayIndex = arrayIndex;
                StructType = structType;
            }
        }

        private static void ScanPropertyCollection(PropertyCollection properties, ConcurrentAssetDB db, int fileKey, int uIndex, bool isInDlc, bool isInMod, string referencePrefix)
        {
            if (properties == null)
            {
                return;
            }

            var pathStack = new List<PathFrame>(4);
            ScanPropertyCollectionCore(properties, db, fileKey, uIndex, isInDlc, isInMod, referencePrefix, pathStack);
        }

        private static void ScanPropertyCollectionCore(
            PropertyCollection properties,
            ConcurrentAssetDB db,
            int fileKey,
            int uIndex,
            bool isInDlc,
            bool isInMod,
            string rootPrefix,
            List<PathFrame> pathStack)
        {
            if (properties == null)
            {
                return;
            }

            // Single-pass traversal: path strings are materialized only when a positive StringRefProperty is found.
            foreach (var property in properties)
            {
                switch (property)
                {
                    case StringRefProperty stringRefProperty:
                        if (stringRefProperty.Value > 0)
                        {
                            AddUsage(db, stringRefProperty.Value, new TlkUsage(fileKey, uIndex, isInDlc, isInMod, TlkUsageContext.Package, null, null, BuildReferencePath(rootPrefix, pathStack, property.Name.Name)));
                        }
                        break;
                    case StructProperty structProperty:
                        if (structProperty.Properties is { Count: > 0 })
                        {
                            pathStack.Add(new PathFrame(property.Name.Name));
                            ScanPropertyCollectionCore(structProperty.Properties, db, fileKey, uIndex, isInDlc, isInMod, rootPrefix, pathStack);
                            pathStack.RemoveAt(pathStack.Count - 1);
                        }
                        break;
                    case ArrayProperty<StringRefProperty> stringRefArray:
                    {
                        string referenceName = null;
                        for (int i = 0; i < stringRefArray.Count; i++)
                        {
                            if (stringRefArray[i].Value > 0)
                            {
                                referenceName ??= BuildReferencePath(rootPrefix, pathStack, property.Name.Name);
                                AddUsage(db, stringRefArray[i].Value, new TlkUsage(fileKey, uIndex, isInDlc, isInMod, TlkUsageContext.Package, null, null, $"{referenceName}[{i}]"));
                            }
                        }
                        break;
                    }
                    case ArrayProperty<StructProperty> structArray:
                    {
                        string propName = property.Name.Name;
                        for (int i = 0; i < structArray.Count; i++)
                        {
                            StructProperty item = structArray[i];
                            if (item?.Properties is { Count: > 0 })
                            {
                                pathStack.Add(new PathFrame(propName, i, item.StructType));
                                ScanPropertyCollectionCore(item.Properties, db, fileKey, uIndex, isInDlc, isInMod, rootPrefix, pathStack);
                                pathStack.RemoveAt(pathStack.Count - 1);
                            }
                        }
                        break;
                    }
                }
            }
        }

        private static string BuildReferencePath(string rootPrefix, List<PathFrame> pathStack, string leafName)
        {
            if (string.IsNullOrWhiteSpace(rootPrefix) && pathStack.Count == 0)
            {
                return leafName;
            }

            var sb = new System.Text.StringBuilder(64);
            if (!string.IsNullOrWhiteSpace(rootPrefix))
            {
                sb.Append(rootPrefix);
            }

            for (int i = 0; i < pathStack.Count; i++)
            {
                if (sb.Length > 0) sb.Append('.');
                PathFrame frame = pathStack[i];
                sb.Append(frame.Name);
                if (frame.ArrayIndex >= 0)
                {
                    sb.Append('[').Append(frame.ArrayIndex).Append("]/").Append(frame.StructType);
                }
            }

            if (sb.Length > 0) sb.Append('.');
            sb.Append(leafName);
            return sb.ToString();
        }

        internal static void ScanGame3CoalescedContent(string content, string innerFileName, int fileKey, bool isInDlc, bool isInMod, ConcurrentAssetDB db)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return;
            }

            try
            {
                var document = XDocument.Parse(content, LoadOptions.None);
                foreach (var property in document.Descendants("Property"))
                {
                    var key = property.Attribute("name")?.Value;
                    if (!property.HasElements)
                    {
                        RecordCoalescedTextMatches(property.Value, innerFileName, key, fileKey, isInDlc, isInMod, db);
                    }
                    else
                    {
                        foreach (var valueElement in property.Elements("Value"))
                        {
                            RecordCoalescedTextMatches(valueElement.Value, innerFileName, key, fileKey, isInDlc, isInMod, db);
                        }
                    }
                }
            }
            catch
            {
                foreach (Match match in CoalescedTlkReferenceRegex.Matches(content))
                {
                    if (int.TryParse(match.Value, out int matchedValue) && matchedValue > 0)
                    {
                        AddUsage(db, matchedValue, new TlkUsage(fileKey, 0, isInDlc, isInMod, TlkUsageContext.Coalesced, null, innerFileName, "XML Text"));
                    }
                }
            }
        }

        private static void RecordCoalescedTextMatches(string text, string innerFileName, string key, int fileKey, bool isInDlc, bool isInMod, ConcurrentAssetDB db)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (TryParsePotentialTlkStringId(text, out int directValue))
            {
                AddUsage(db, directValue, new TlkUsage(fileKey, 0, isInDlc, isInMod, TlkUsageContext.Coalesced, null, innerFileName, key));
                return;
            }

            foreach (Match match in CoalescedTlkReferenceRegex.Matches(text))
            {
                if (int.TryParse(match.Value, out int matchedValue) && matchedValue > 0)
                {
                    AddUsage(db, matchedValue, new TlkUsage(fileKey, 0, isInDlc, isInMod, TlkUsageContext.Coalesced, null, innerFileName, key ?? "XML Text"));
                }
            }
        }

        private static void ScanLegacyCoalescedContent(string content, string innerFileName, int fileKey, bool isInDlc, bool isInMod, ConcurrentAssetDB db)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return;
            }

            foreach (Match match in CoalescedIniAssignmentRegex.Matches(content))
            {
                var key = match.Groups["key"].Value.Trim();
                if (!LooksLikeTlkKey(key))
                {
                    continue;
                }

                if (int.TryParse(match.Groups["value"].Value, out int stringId))
                {
                    AddUsage(db, stringId, new TlkUsage(fileKey, 0, isInDlc, isInMod, TlkUsageContext.Coalesced, null, innerFileName, key));
                }
            }
        }

        private static bool TryParsePotentialTlkStringId(string value, out int stringId)
        {
            stringId = 0;
            var trimmedValue = value?.Trim();
            return !string.IsNullOrWhiteSpace(trimmedValue)
                   && LargeIntegerRegex.IsMatch(trimmedValue)
                   && int.TryParse(trimmedValue, out stringId)
                   && stringId > 0;
        }

        private static void InferCoalescedFlags(string filePath, out bool isInDlc, out bool isInMod)
        {
            isInMod = filePath.Contains("DLC_MOD", StringComparison.OrdinalIgnoreCase);
            isInDlc = !isInMod && filePath.Contains("DLC_", StringComparison.OrdinalIgnoreCase);
        }

        private static bool LooksLikeTlkKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            return TlkLikeKeyTokens.Any(token => key.Contains(token, StringComparison.OrdinalIgnoreCase));
        }

        private static void AddUsage(ConcurrentAssetDB db, int stringId, TlkUsage usage)
        {
            if (stringId <= 0)
            {
                return;
            }

            var record = db.GeneratedTlkStrings.GetOrAdd(stringId, static id => new TlkStringRecord(id));
            var seenSet = db.GeneratedTlkUsageSets.GetOrAdd(stringId, static _ => new HashSet<TlkUsage>());
            lock (record)
            {
                if (seenSet.Add(usage))
                {
                    record.Usages.Add(usage);
                }
            }
        }
    }
}
