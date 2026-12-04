using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.ME1.Unreal.UnhoodBytecode;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Collections;

namespace LegendaryExplorerCore.Packages.CloningImportingAndRelinking;

/// <summary>
/// What <see cref="DuplicateIndexRepairer.Repair"/> did.
/// </summary>
/// <param name="Merged">Duplicates folded into the first occurrence of the same object, then trashed</param>
/// <param name="Renamed">Duplicates given an unused object-name number</param>
public sealed record DuplicateIndexRepairResult(int Merged, int Renamed)
{
    public int Changed => Merged + Renamed;
}

/// <summary>
/// Repairs the duplicate object identities reported by <see cref="EntryChecker.CheckForDuplicateIndices"/>.
/// </summary>
public static class DuplicateIndexRepairer
{
    /// <summary>
    /// <see cref="Repair"/>, returning the number of entries changed.
    /// </summary>
    public static int FixDuplicateIndices(IMEPackage package) => Repair(package).Changed;

    /// <summary>
    /// Repairs every duplicate in <paramref name="package"/>, keeping the first occurrence in export-then-import table order:
    /// <list type="bullet">
    /// <item>A duplicate import names the same object as the first occurrence, so renumbering it would point it at an object that
    /// doesn't exist. It is merged: references to it are repointed to the first occurrence, its children move there, and it is trashed.</item>
    /// <item>A duplicate export identical to the first occurrence (header and data) is merged the same way; the game already
    /// resolves both to one object.</item>
    /// <item>A duplicate export that differs from the first occurrence is a different object, so it gets an unused object-name number.</item>
    /// </list>
    /// Shallower duplicates are repaired first, as fixing a parent can resolve or create duplicates beneath it.
    /// </summary>
    /// <exception cref="InvalidDataException">An outer chain is invalid, or a reference to a duplicate being merged can't be updated.
    /// Nothing is changed by the step that would have needed it.</exception>
    public static DuplicateIndexRepairResult Repair(IMEPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        // Validate before changing any headers: paths cannot be read safely through circular outers.
        foreach (IEntry entry in AllEntries(package))
            ReferenceIssueCleaner.ValidateOuterChain(entry);

        int merged = 0;
        var renamed = new HashSet<IEntry>();
        while (true)
        {
            var duplicates = EntryChecker.CheckForDuplicateIndices(package);
            if (duplicates.Count == 0)
                return new DuplicateIndexRepairResult(merged, renamed.Count);

            // A parent repair can resolve its entire subtree. Recheck before touching deeper entries,
            // including collisions introduced by the parent's new path or by children moved under a merge target.
            var depths = duplicates.Select(issue => issue.Entry).Distinct().ToDictionary(entry => entry, Depth);
            int shallowestDepth = depths.Values.Min();

            // The first occurrence of each identity, in the checker's order
            var keepers = new Dictionary<(string Path, string ClassName), IEntry>();
            foreach (IEntry entry in AllEntries(package))
            {
                if (!IsIgnoredTrash(entry))
                    keepers.TryAdd((entry.InstancedFullPath, entry.ClassName), entry);
            }

            var merges = new Dictionary<IEntry, IEntry>();
            var renames = new List<IEntry>();
            foreach (IEntry duplicate in depths.Keys.Where(entry => depths[entry] == shallowestDepth))
            {
                IEntry keeper = keepers[(duplicate.InstancedFullPath, duplicate.ClassName)];
                if (IsSameObject(duplicate, keeper))
                    merges.Add(duplicate, keeper);
                else
                    renames.Add(duplicate);
            }

            if (merges.Count > 0)
            {
                Merge(package, merges);
                merged += merges.Count;
            }

            if (renames.Count > 0)
            {
                Renumber(package, renames);
                renamed.UnionWith(renames);
            }
        }
    }

    private static IEnumerable<IEntry> AllEntries(IMEPackage package) => package.Exports.Cast<IEntry>().Concat(package.Imports);

    private static bool IsIgnoredTrash(IEntry entry) =>
        entry.ClassName == "Package" && entry.InstancedFullPath.StartsWith(UnrealPackageFile.TrashPackageName, StringComparison.OrdinalIgnoreCase);

    private static int Depth(IEntry entry)
    {
        int depth = 0;
        for (IEntry parent = entry.Parent; parent is not null; parent = parent.Parent)
            depth++;
        return depth;
    }

    /// <summary>
    /// Whether <paramref name="duplicate"/> is the same object as <paramref name="keeper"/>, which has the same path and class
    /// </summary>
    private static bool IsSameObject(IEntry duplicate, IEntry keeper)
    {
        // An import is only a name: any entry with the same path and class is the object it loads.
        if (duplicate is ImportEntry)
            return true;
        // Exports precede imports in the checker's order, so an export's keeper is always an export.
        if (duplicate is not ExportEntry dup || keeper is not ExportEntry keep)
            return false;

        return SameIdentity(dup.Class, keep.Class)
               && SameIdentity(dup.SuperClass, keep.SuperClass)
               && SameIdentity(dup.Archetype, keep.Archetype)
               && dup.ObjectFlags == keep.ObjectFlags
               && dup.ExportFlags == keep.ExportFlags
               && dup.PackageFlags == keep.PackageFlags
               && dup.PackageGUID == keep.PackageGUID
               && (!dup.HasComponentMap || dup.ComponentMap.SequenceEqual(keep.ComponentMap))
               && dup.DataReadOnly.SequenceEqual(keep.DataReadOnly);

        // Compared by identity rather than UIndex, so references to two duplicate copies of one class still match
        static bool SameIdentity(IEntry a, IEntry b) =>
            a is null ? b is null : b is not null && a.ClassName == b.ClassName && a.InstancedFullPath == b.InstancedFullPath;
    }

    /// <summary>
    /// Gives each of <paramref name="duplicates"/> an unused object-name number. Only name numbers change; entry indexes, links and data are retained.
    /// </summary>
    private static void Renumber(IMEPackage package, List<IEntry> duplicates)
    {
        var occupied = new HashSet<(string Path, string ClassName)>(
            AllEntries(package).Select(entry => (entry.InstancedFullPath, entry.ClassName)));
        var nextNumbers = new Dictionary<(string ParentPath, string Name, string ClassName), int>();
        foreach (IEntry duplicate in duplicates)
        {
            var stem = (duplicate.ParentInstancedFullPath, duplicate.ObjectName.Name, duplicate.ClassName);
            int number = nextNumbers.GetValueOrDefault(stem, 1);
            while (true)
            {
                var name = new NameReference(duplicate.ObjectName.Name, number);
                string path = stem.ParentInstancedFullPath.Length == 0
                    ? name.Instanced
                    : name.AddToPath(stem.ParentInstancedFullPath);
                // Compare rendered paths, so e.g. literal "Object_0" also reserves Object number 1.
                if (occupied.Add((path, duplicate.ClassName)))
                    break;
                number = checked(number + 1);
            }

            duplicate.indexValue = number;
            nextNumbers[stem] = checked(number + 1);
        }
    }

    /// <summary>
    /// Repoints every reference to each duplicate to its keeper, moves its children to the keeper, and trashes it.
    /// Every reference is found and rewritten in memory before anything is changed, so an unreadable reference changes nothing.
    /// </summary>
    private static void Merge(IMEPackage package, Dictionary<IEntry, IEntry> merges)
    {
        var map = merges.ToDictionary(pair => pair.Key.UIndex, pair => pair.Value.UIndex);
        var patterns = map.Keys.Select(uIndex => ToBytes(uIndex, package.Endian)).ToArray();

        var edits = new List<Action>();
        foreach (ExportEntry export in package.Exports)
        {
            if (!merges.ContainsKey(export) && PlanRepoint(export, map, patterns) is { } edit)
                edits.Add(edit);
        }
        var children = AllEntries(package).Where(entry => !merges.ContainsKey(entry) && map.ContainsKey(entry.idxLink)).ToList();

        foreach (Action edit in edits)
            edit();
        foreach (IEntry child in children)
            child.idxLink = map[child.idxLink];
        EntryPruner.TrashEntries(package, merges.Keys.ToList());
        // TrashEntries leaves alone anything already named Trash, which would otherwise be found again forever.
        // A trashed entry is the trash container, is in it, or was removed from the end of its table.
        ExportEntry container = package.FindExport(UnrealPackageFile.TrashPackageName);
        if (merges.Keys.FirstOrDefault(entry => !IsTrashed(entry)) is { } untrashed)
            throw new InvalidDataException($"{untrashed.UIndex} {untrashed.InstancedFullPath} was merged but could not be trashed.");

        bool IsTrashed(IEntry entry) =>
            !package.TryGetEntry(entry.UIndex, out IEntry current) || current != entry
            || entry.ClassName == "Package" && container is not null && (entry == container || entry.idxLink == container.UIndex);
    }

    private static byte[] ToBytes(int value, Endian endian)
    {
        byte[] bytes = BitConverter.GetBytes(value);
        if (endian != Endian.Native)
            Array.Reverse(bytes);
        return bytes;
    }

    /// <summary>
    /// The edit that repoints <paramref name="export"/>'s references by <paramref name="map"/>, or null if it has none
    /// </summary>
    private static Action PlanRepoint(ExportEntry export, Dictionary<int, int> map, byte[][] patterns)
    {
        IMEPackage pcc = export.FileRef;
        IEntry newClass = Mapped(export.idxClass);
        IEntry newSuperClass = Mapped(export.idxSuperClass);
        IEntry newArchetype = Mapped(export.idxArchetype);

        // ComponentMap values are export table indexes, not UIndexes
        UMultiMap<NameReference, int> newComponentMap = null;
        if (export.HasComponentMap)
        {
            var componentMap = export.ComponentMap;
            if (componentMap.Any(pair => map.ContainsKey(pair.Value + 1)))
            {
                newComponentMap = new UMultiMap<NameReference, int>();
                foreach ((NameReference name, int index) in componentMap)
                    newComponentMap.Add(name, map.TryGetValue(index + 1, out int keeper) ? keeper - 1 : index);
            }
        }

        // Every reference in the data is a 4 byte UIndex: an export without one needs no parsing
        ReadOnlySpan<byte> data = export.DataReadOnly;
        bool dataMayReference = false;
        foreach (byte[] pattern in patterns)
        {
            if (data.IndexOf(pattern) >= 0)
            {
                dataMayReference = true;
                break;
            }
        }

        byte[] newData = null;
        PropertyCollection newProperties = null;
        ObjectBinary newBinary = null;
        if (dataMayReference)
        {
            // Stack and template owner class precede the properties
            if (export.HasStack)
            {
                RepointInt(0);
                RepointInt(4);
            }
            else if (export.TemplateOwnerClassIdx is var templateOwnerClassIdx and >= 0)
            {
                RepointInt(templateOwnerClassIdx);
            }

            PropertyCollection properties = export.GetProperties();
            if (RepointProperties(properties, map))
                newProperties = properties;

            // As GetEntriesThatReferenceThese reads binary: class defaults and AnimSequences have no UIndexes in theirs
            if (!export.IsDefaultObject && export.ClassName != "AnimSequence" && ObjectBinary.From(export) is { } binary)
            {
                var replacer = new Replacer(map, new int[1]);
                binary.ForEachUIndex(pcc.Game, replacer);
                bool changed = replacer.Count[0] > 0;
                if (binary is UStruct uStruct && uStruct.ScriptBytes.Length > 0)
                    changed |= RepointScript(export, uStruct, map);
                if (changed)
                    newBinary = binary;

                // Script references are only visited, not written, by ForEachUIndex: check none were missed.
                // (Outside ME3/LE/UDK the bytecode is read from the export's current data, which isn't edited yet.)
                bool bytecodeFromBinary = export.Game is MEGame.ME3 or MEGame.UDK || export.Game.IsLEGame();
                var finder = new Finder(map, new int[1], bytecodeFromBinary);
                binary.ForEachUIndex(pcc.Game, finder);
                if (finder.Count[0] > 0)
                {
                    throw new InvalidDataException($"{export.UIndex} {export.InstancedFullPath} references a duplicate being merged in a way that can't be updated. Nothing was merged.");
                }
            }
        }

        if (newClass is null && newSuperClass is null && newArchetype is null && newComponentMap is null
            && newData is null && newProperties is null && newBinary is null)
        {
            return null;
        }

        return () =>
        {
            if (newClass is not null) export.Class = newClass;
            if (newSuperClass is not null) export.SuperClass = newSuperClass;
            if (newArchetype is not null) export.Archetype = newArchetype;
            if (newComponentMap is not null) export.ComponentMap = newComponentMap;
            // Each write keeps the parts of the data it doesn't replace, so write the prefix, then properties, then binary.
            if (newData is not null) export.Data = newData;
            if (newProperties is not null) export.WriteProperties(newProperties);
            if (newBinary is not null) export.WriteBinary(newBinary);
        };

        IEntry Mapped(int uIndex) => map.TryGetValue(uIndex, out int keeper) ? pcc.GetEntry(keeper) : null;

        void RepointInt(int offset)
        {
            byte[] source = newData ?? export.DataReadOnly.ToArray();
            int value = EndianReader.ToInt32(source, offset, pcc.Endian);
            if (map.TryGetValue(value, out int keeper))
            {
                ToBytes(keeper, pcc.Endian).CopyTo(source, offset);
                newData = source;
            }
        }
    }

    private static bool RepointProperties(PropertyCollection properties, Dictionary<int, int> map)
    {
        bool changed = false;
        foreach (Property property in properties)
        {
            switch (property)
            {
                case ObjectProperty objectProperty when map.TryGetValue(objectProperty.Value, out int keeper):
                    objectProperty.Value = keeper;
                    changed = true;
                    break;
                case DelegateProperty delegateProperty:
                    changed |= RepointDelegate(delegateProperty);
                    break;
                case StructProperty structProperty:
                    changed |= RepointProperties(structProperty.Properties, map);
                    break;
                case ArrayProperty<ObjectProperty> arrayProperty:
                    foreach (ObjectProperty element in arrayProperty)
                    {
                        if (map.TryGetValue(element.Value, out int elementKeeper))
                        {
                            element.Value = elementKeeper;
                            changed = true;
                        }
                    }
                    break;
                case ArrayProperty<DelegateProperty> arrayProperty:
                    foreach (DelegateProperty element in arrayProperty)
                        changed |= RepointDelegate(element);
                    break;
                case ArrayProperty<StructProperty> arrayProperty:
                    foreach (StructProperty element in arrayProperty)
                        changed |= RepointProperties(element.Properties, map);
                    break;
            }
        }
        return changed;

        bool RepointDelegate(DelegateProperty delegateProperty)
        {
            if (!map.TryGetValue(delegateProperty.Value.ContainingObjectUIndex, out int keeper))
                return false;
            delegateProperty.Value = new ScriptDelegate(keeper, delegateProperty.Value.FunctionName);
            return true;
        }
    }

    /// <summary>
    /// Repoints the entry references in <paramref name="uStruct"/>'s bytecode, as <see cref="UStruct.ForEachUIndex{TAction}"/> finds them
    /// </summary>
    private static bool RepointScript(ExportEntry export, UStruct uStruct, Dictionary<int, int> map)
    {
        if (export.ClassName is "ScriptStruct")
            return false;

        var positions = new List<(int Position, int Keeper)>();
        try
        {
            if (export.Game is MEGame.ME3 or MEGame.UDK || export.Game.IsLEGame())
            {
                (List<Token> tokens, _) = Bytecode.ParseBytecode(uStruct.ScriptBytes, export);
                foreach (Token token in tokens)
                {
                    foreach ((int position, int type, int value) in token.inPackageReferences)
                    {
                        if (type == Token.INPACKAGEREFTYPE_ENTRY && map.TryGetValue(value, out int keeper))
                            positions.Add((position, keeper));
                    }
                }
            }
            else if (!export.IsClass)
            {
                var function = export.ClassName == "State" ? UE3FunctionReader.ReadState(export) : UE3FunctionReader.ReadFunction(export);
                function.Decompile(new TextBuilder(), false, false);
                foreach ((long position, IEntry entry) in function.EntryReferences)
                {
                    if (entry is not null && map.TryGetValue(entry.UIndex, out int keeper))
                        positions.Add((checked((int)position), keeper));
                }
            }
        }
        catch (Exception e) when (e is not InvalidDataException)
        {
            // The bytecode may reference a duplicate being merged, and can't be checked.
            if (ContainsAny(uStruct.ScriptBytes, map, export.FileRef.Endian))
                throw new InvalidDataException($"Could not read the bytecode of {export.UIndex} {export.InstancedFullPath} to repoint references to merged duplicates: {e.Message}", e);
            return false;
        }

        foreach ((int position, int keeper) in positions)
        {
            if (position < 0 || position + 4 > uStruct.ScriptBytes.Length)
                throw new InvalidDataException($"A reference in the bytecode of {export.UIndex} {export.InstancedFullPath} is outside the script.");
            ToBytes(keeper, export.FileRef.Endian).CopyTo(uStruct.ScriptBytes, position);
        }
        return positions.Count > 0;
    }

    private static bool ContainsAny(byte[] bytes, Dictionary<int, int> map, Endian endian) =>
        map.Keys.Any(uIndex => bytes.AsSpan().IndexOf(ToBytes(uIndex, endian)) >= 0);

    private readonly struct Replacer(Dictionary<int, int> map, int[] count) : IUIndexAction
    {
        public readonly int[] Count = count;

        public void Invoke(ref int uIndex, string propName)
        {
            // Bytecode references are visited through copies: they are repointed by RepointScript, and not counted here.
            if (map.TryGetValue(uIndex, out int keeper) && !propName.StartsWith("Reference inside of function", StringComparison.Ordinal))
            {
                uIndex = keeper;
                Count[0]++;
            }
        }
    }

    private readonly struct Finder(Dictionary<int, int> map, int[] count, bool includeBytecode) : IUIndexAction
    {
        public readonly int[] Count = count;

        public void Invoke(ref int uIndex, string propName)
        {
            if (map.ContainsKey(uIndex) && (includeBytecode || !propName.StartsWith("Reference inside of function", StringComparison.Ordinal)))
                Count[0]++;
        }
    }
}
