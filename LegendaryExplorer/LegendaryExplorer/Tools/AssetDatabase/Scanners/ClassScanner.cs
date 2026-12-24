using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using LegendaryExplorerCore.Gammtek.Extensions.Collections.Generic;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;

namespace LegendaryExplorer.Tools.AssetDatabase.Scanners
{
    /// <summary>
    /// Accumulates per-class usages and top-level property descriptors locally for one package
    /// without locking, then flushes once per distinct class into <see cref="ConcurrentAssetDB"/>.
    /// </summary>
    internal sealed class PackageClassBatch
    {
        public sealed class LocalClassEntry
        {
            public readonly string ClassName;
            public readonly List<ClassUsage> Usages = new();
            public readonly Dictionary<long, int> Properties = new();

            public LocalClassEntry(string className)
            {
                ClassName = className;
            }
        }

        private readonly List<LocalClassEntry> _entries = new();

        public LocalClassEntry CreateEntry(string className)
        {
            var entry = new LocalClassEntry(className);
            _entries.Add(entry);
            return entry;
        }

        public void FlushTo(IMEPackage pcc, ConcurrentAssetDB db, bool isMod)
        {
            IReadOnlyList<string> names = pcc.Names;
            foreach (LocalClassEntry local in _entries)
            {
                if (local.Usages.Count == 0)
                {
                    continue;
                }

                string className = local.ClassName;
                lock (db.ClassLocks.GetOrAdd(className, static _ => new Lock()))
                {
                    if (!db.GeneratedClasses.TryGetValue(className, out ConcurrentAssetDB.ScanTimeClassRecord classRecord))
                    {
                        classRecord = new ConcurrentAssetDB.ScanTimeClassRecord { Class = className, IsModOnly = isMod };
                        db.GeneratedClasses[className] = classRecord;
                    }
                    else
                    {
                        classRecord.IsModOnly &= isMod;
                    }

                    classRecord.Usages.AddRange(local.Usages);

                    foreach (var (propKey, typeIdx) in local.Properties)
                    {
                        int nameIdx = (int)(propKey >> 32);
                        int num = (int)propKey;
                        string propName = names[nameIdx];
                        string instancedPropName = num == 0 ? propName : new NameReference(propName, num).Instanced;
                        if (!classRecord.PropertyRecords.ContainsKey(instancedPropName))
                        {
                            classRecord.PropertyRecords.Add(instancedPropName, new PropertyRecord(instancedPropName, names[typeIdx]));
                        }
                    }
                }
            }
        }
    }

    class ClassScanner : AssetScanner
    {
        public ClassScanner() : base()
        {
        }

        public static void ScanClassDefinition(ExportScanInfo e, ConcurrentAssetDB db)
        {
            var newClassRecord = new ConcurrentAssetDB.ScanTimeClassRecord(e.Export.ObjectName, e.FileKey, e.Export.UIndex, e.Export.SuperClassName) { IsModOnly = e.IsMod };
            var classUsage = new ClassUsage(e.FileKey, e.Export.UIndex, false, e.IsMod);
            var objectNameInstanced = e.ObjectNameInstanced;

            lock (db.ClassLocks.GetOrAdd(objectNameInstanced, static _ => new Lock()))
            {
                if (db.GeneratedClasses.TryGetValue(objectNameInstanced, out ConcurrentAssetDB.ScanTimeClassRecord oldVal))
                {
                    if (oldVal.DefinitionFile < 0) //fake classrecord, created when a usage was found
                    {
                        newClassRecord.Usages.AddRange(oldVal.Usages);
                        newClassRecord.Usages.Add(classUsage);
                        newClassRecord.PropertyRecords.AddRange(oldVal.PropertyRecords);
                        newClassRecord.IsModOnly = e.IsMod & oldVal.IsModOnly;
                        db.GeneratedClasses[objectNameInstanced] = newClassRecord;
                    }
                    else
                    {
                        oldVal.Usages.Add(classUsage);
                        oldVal.IsModOnly &= e.IsMod;
                    }
                }
                else
                {
                    newClassRecord.Usages.Add(classUsage);
                    db.GeneratedClasses[objectNameInstanced] = newClassRecord;
                }
            }
        }

        public override void ScanExport(ExportScanInfo e, ConcurrentAssetDB db, AssetDBScanOptions options)
        {
            if (e.ClassName != "Class")
            {
                IMEPackage pcc = e.Export.FileRef;
                var data = e.DataReadOnly;
                int pos = e.PropertyStart;
                bool modernEngineVersion = pcc.Game >= MEGame.ME3 || pcc.Platform == MEPackage.GamePlatform.PS3;
                var classUsage = new ClassUsage(e.FileKey, e.Export.UIndex, e.IsDefault, e.IsMod);

                bool isNativeEndian = pcc.Endian.IsNative;
                static int ReadInt32(ReadOnlySpan<byte> buf, int offset, bool isNative)
                {
                    int v = MemoryMarshal.Read<int>(buf[offset..]);
                    return isNative ? v : BinaryPrimitives.ReverseEndianness(v);
                }

                lock (db.ClassLocks.GetOrAdd(e.ClassName, static _ => new Lock()))
                {
                    if (!db.GeneratedClasses.TryGetValue(e.ClassName, out ConcurrentAssetDB.ScanTimeClassRecord classRecord))
                    {
                        classRecord = new ConcurrentAssetDB.ScanTimeClassRecord { Class = e.ClassName, IsModOnly = e.IsMod };
                        db.GeneratedClasses[e.ClassName] = classRecord;
                    }
                    else
                    {
                        classRecord.IsModOnly &= e.IsMod;
                    }
                    classRecord.Usages.Add(classUsage);

                    while (pos >= 0 && pos + 8 <= data.Length)
                    {
                        string propName = pcc.GetNameEntry(ReadInt32(data, pos, isNativeEndian));
                        pos += 4;
                        if (propName == "")
                        {
                            //broken properties
                            break;
                        }
                        if (propName == "None")
                        {
                            e.PropsEnd = pos + 4;
                            break;
                        }
                        if (string.Equals(propName, "Tag", StringComparison.OrdinalIgnoreCase))
                        {
                            e.HasTopLevelTagProperty = true;
                        }
                        int num = ReadInt32(data, pos, isNativeEndian);
                        pos += 4;
                        if (pos + 16 > data.Length)
                        {
                            //broken properties
                            break;
                        }
                        string propType = pcc.GetNameEntry(ReadInt32(data, pos, isNativeEndian));
                        pos += 8;
                        int size = ReadInt32(data, pos, isNativeEndian);
                        int extra = propType switch
                        {
                            "StructProperty" => 8,
                            "BoolProperty" => modernEngineVersion ? 1 : 4,
                            "ByteProperty" => modernEngineVersion ? 8 : 0,
                            _ => 0
                        };
                        if (size < 0 || (long)pos + 8 + extra + size > data.Length)
                        {
                            break;
                        }
                        pos += 8 + extra + size;
                        string instancedPropName = new NameReference(propName, num).Instanced;
                        if (!classRecord.PropertyRecords.ContainsKey(instancedPropName))
                        {
                            classRecord.PropertyRecords.Add(instancedPropName, new PropertyRecord(instancedPropName, propType));
                        }
                    }
                }
            }
            else
            {
                ScanClassDefinition(e, db);
            }
        }
    }
}
