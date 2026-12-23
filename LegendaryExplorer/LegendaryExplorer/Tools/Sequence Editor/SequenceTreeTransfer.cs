using System;
using System.Linq;
using LegendaryExplorerCore.Kismet;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal.ObjectInfo;

namespace LegendaryExplorer.Tools.Sequence_Editor;

internal static class SequenceTreeTransfer
{
    internal static bool CanCopy(ExportEntry source, ExportEntry destination)
    {
        return source != null && destination != null
               && source.FileRef != destination.FileRef
               && !source.IsDefaultObject && !destination.IsDefaultObject
               && source.IsA("Sequence") && destination.IsA("Sequence");
    }

    internal static ExportEntry Copy(ExportEntry source, ExportEntry destination, RelinkerOptionsPackage rop)
    {
        if (!CanCopy(source, destination))
        {
            throw new ArgumentException("The source and destination must be sequences in different packages.");
        }

        rop.IsCrossGame = source.Game != destination.Game;
        rop.ImportExportDependencies = true;
        var sourceParent = KismetHelper.GetParentSequence(source);
        if (sourceParent != null)
        {
            // References to the old owner must resolve to the drop target without overwriting its data.
            rop.CrossPackageMap[sourceParent] = destination;
            rop.RelinkMapEntriesToSkip.Add(sourceParent);
        }

        var package = destination.FileRef;
        int initialExportCount = package.ExportCount;
        var name = source.ObjectName;
        if (destination.GetChildren().Any(entry => entry.ObjectName == name))
        {
            name = package.GetNextIndexedName(name.Name);
        }

        // Import the root explicitly so an existing source path cannot cause an unrelated sequence
        // in the destination to be reused. Only the new copy's name changes on a collision.
        if (EntryImporter.ImportExport(package, source, destination.UIndex, rop) is not ExportEntry imported)
        {
            throw new InvalidOperationException($"Failed to import sequence '{source.InstancedFullPath}' as an export.");
        }
        imported.ObjectName = name;
        EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.MergeTreeChildren,
            source, package, imported, true, rop, out _);

        KismetHelper.AddObjectToSequence(imported, destination, keepPositioning: true);

        // Dependencies linked outside the copied sequence can include siblings of the source.
        // Only add newly imported siblings — never hijack pre-existing destination exports matched by CrossPackageMap.
        if (sourceParent != null)
        {
            var importedSiblings = rop.CrossPackageMap
                .Where(pair => pair.Value is ExportEntry destExport
                               && destExport.UIndex > initialExportCount
                               && destExport != destination
                               && destExport != imported
                               && pair.Key is ExportEntry sourceObject
                               && sourceObject != source
                               && !rop.RelinkMapEntriesToSkip.Contains(sourceObject)
                               && sourceObject.IsA("SequenceObject")
                               && (sourceObject.Parent == sourceParent || KismetHelper.GetParentSequence(sourceObject) == sourceParent))
                .Select(pair => (ExportEntry)pair.Value)
                .Distinct()
                .ToList();
            foreach (var sibling in importedSiblings)
            {
                KismetHelper.AddObjectToSequence(sibling, destination, keepPositioning: true);
            }
        }

        return imported;
    }
}
