using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class DuplicateIndexRepairTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE3)]
    [DataRow(MEGame.UDK)]
    public void RenumbersDifferingExportsPreservingKeeperAndExistingNumbersWithoutChangingReferencesOrData(MEGame game)
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("Duplicates.pcc", game);
        var first = Marked(package.CreateExport("Object", "Object", indexed: false), 0);
        var reserved = Marked(package.CreateExport(new NameReference("Object", 1), "Object", indexed: false), 1);
        var duplicate = Marked(package.CreateExport("Object", "Object", indexed: false), 2);
        var secondDuplicate = Marked(package.CreateExport("Object", "Object", indexed: false), 3);
        var source = package.CreateExport("Source", "Object", indexed: false);
        source.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(duplicate, "Target"),
            new ArrayProperty<ObjectProperty>(new[] { new ObjectProperty(first), new ObjectProperty(secondDuplicate) }, "Targets")
        });
        var allEntries = package.Exports.Cast<IEntry>().Concat(package.Imports).ToArray();
        var originalReferences = allEntries.Select(entry => (entry.UIndex, entry.idxLink)).ToArray();
        var originalData = package.Exports.Select(entry => entry.Data).ToArray();
        var originalNames = package.Names.ToArray();

        Assert.AreEqual(new DuplicateIndexRepairResult(0, 2), DuplicateIndexRepairer.Repair(package));

        Assert.AreEqual(0, first.indexValue);
        Assert.AreEqual(1, reserved.indexValue);
        Assert.AreEqual(2, duplicate.indexValue);
        Assert.AreEqual(3, secondDuplicate.indexValue);
        CollectionAssert.AreEqual(originalReferences, allEntries.Select(entry => (entry.UIndex, entry.idxLink)).ToArray());
        CollectionAssert.AreEqual(originalNames, package.Names.ToArray());
        for (int i = 0; i < package.ExportCount; i++)
            CollectionAssert.AreEqual(originalData[i], package.Exports[i].Data);
        AssertNoDuplicates(package);
        Assert.AreEqual(0, DuplicateIndexRepairer.FixDuplicateIndices(package));

        using var stream = package.SaveToStream(compress: false);
        stream.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(stream);
        AssertNoDuplicates(reopened);
        Assert.AreEqual(duplicate.UIndex, reopened.GetUExport(source.UIndex).GetProperty<ObjectProperty>("Target").Value);
        Assert.AreEqual(2, reopened.GetUExport(duplicate.UIndex).indexValue);
        Assert.AreEqual(3, reopened.GetUExport(secondDuplicate.UIndex).indexValue);
    }

    [TestMethod]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE3)]
    [DataRow(MEGame.UDK)]
    public void MergesDuplicateImportsIntoTheFirstOccurrenceAndRepointsReferences(MEGame game)
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("Duplicates.pcc", game);
        var outer = AddImport(package, "Package", "SFXGame");
        var keeper = AddImport(package, "Function", "ASSetTitles", outer);
        var duplicate = AddImport(package, "Function", "ASSetTitles", outer);
        var duplicateParameter = AddImport(package, "StrProperty", "sTitle", duplicate);
        var source = package.CreateExport("Source", "Object", indexed: false);
        source.SuperClass = duplicate;
        source.Archetype = duplicate;
        source.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(duplicate, "Target"),
            new StructProperty("Holder", new PropertyCollection { new ObjectProperty(duplicateParameter, "Parameter") }, "Nested"),
            new DelegateProperty(new ScriptDelegate(duplicate.UIndex, "ASSetTitles"), "Callback")
        });
        var bystander = Marked(package.CreateExport("Bystander", "Object", indexed: false), 7);
        byte[] bystanderData = bystander.Data;

        Assert.AreEqual(new DuplicateIndexRepairResult(1, 0), DuplicateIndexRepairer.Repair(package));

        Assert.AreEqual("SFXGame.ASSetTitles", keeper.InstancedFullPath);
        AssertTrashed(duplicate);
        Assert.AreSame(keeper, duplicateParameter.Parent, "Children of the duplicate move to the first occurrence, keeping their path.");
        Assert.AreEqual("SFXGame.ASSetTitles.sTitle", duplicateParameter.InstancedFullPath);
        Assert.AreEqual(keeper.UIndex, source.idxSuperClass);
        Assert.AreEqual(keeper.UIndex, source.idxArchetype);
        Assert.AreEqual(keeper.UIndex, source.GetProperty<ObjectProperty>("Target").Value);
        Assert.AreEqual(duplicateParameter.UIndex,
            source.GetProperty<StructProperty>("Nested").GetProp<ObjectProperty>("Parameter").Value);
        Assert.AreEqual(keeper.UIndex, source.GetProperty<DelegateProperty>("Callback").Value.ContainingObjectUIndex);
        CollectionAssert.AreEqual(bystanderData, bystander.Data);
        AssertNoDuplicates(package);
        Assert.AreEqual(0, DuplicateIndexRepairer.FixDuplicateIndices(package));

        using var stream = package.SaveToStream(compress: false);
        stream.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(stream);
        AssertNoDuplicates(reopened);
        Assert.AreEqual(keeper.UIndex, reopened.GetUExport(source.UIndex).GetProperty<ObjectProperty>("Target").Value);
    }

    [TestMethod]
    public void MergesDuplicateChildrenMovedUnderTheFirstOccurrence()
    {
        using var package = CreatePackage();
        var keeper = AddImport(package, "Package", "Outer");
        var keeperChild = AddImport(package, "Object", "Shared", keeper);
        var duplicate = AddImport(package, "Package", "Outer");
        var duplicateChild = AddImport(package, "Object", "Shared", duplicate);
        var uniqueChild = AddImport(package, "Object", "OnlyInDuplicate", duplicate);
        var source = package.CreateExport("Source", "Object", indexed: false);
        source.WriteProperty(new ObjectProperty(duplicateChild, "Target"));

        Assert.AreEqual(new DuplicateIndexRepairResult(2, 0), DuplicateIndexRepairer.Repair(package));

        AssertTrashed(duplicate);
        AssertTrashed(duplicateChild);
        Assert.AreSame(keeper, keeperChild.Parent);
        Assert.AreSame(keeper, uniqueChild.Parent);
        Assert.AreEqual(keeperChild.UIndex, source.GetProperty<ObjectProperty>("Target").Value);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    public void MergesImportsIntoAnEarlierExportAndDuplicateImportsInCheckerTableOrder()
    {
        using var package = CreatePackage();
        var earlierImport = AddImport(package, "Object", "Shared");
        var export = package.CreateExport("Shared", "Object", indexed: false);
        var secondImport = AddImport(package, "Object", "Shared");
        var importKeeper = AddImport(package, "Object", "Imported");
        var importDuplicate = AddImport(package, "Object", "Imported");
        var source = package.CreateExport("Source", "Object", indexed: false);
        source.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(earlierImport, "First"),
            new ObjectProperty(secondImport, "Second"),
            new ObjectProperty(importDuplicate, "Third")
        });

        Assert.AreEqual(new DuplicateIndexRepairResult(3, 0), DuplicateIndexRepairer.Repair(package));

        Assert.AreEqual("Shared", export.InstancedFullPath, "Exports precede imports in the checker even when an import was created first.");
        Assert.AreEqual("Imported", importKeeper.InstancedFullPath);
        AssertTrashed(earlierImport);
        AssertTrashed(secondImport);
        AssertTrashed(importDuplicate);
        Assert.AreEqual(export.UIndex, source.GetProperty<ObjectProperty>("First").Value);
        Assert.AreEqual(export.UIndex, source.GetProperty<ObjectProperty>("Second").Value);
        Assert.AreEqual(importKeeper.UIndex, source.GetProperty<ObjectProperty>("Third").Value);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    [DataRow(MEGame.ME3)]
    [DataRow(MEGame.LE3)]
    [DataRow(MEGame.UDK)]
    public void MergesExportsIdenticalToTheFirstOccurrence(MEGame game)
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage("Duplicates.pcc", game);
        var keeper = Marked(package.CreateExport("Asset", "Object", indexed: false), 5);
        var duplicate = Marked(package.CreateExport("Asset", "Object", indexed: false), 5);
        var duplicateChild = package.CreateExport("Component", "Object", duplicate, indexed: false);
        var source = package.CreateExport("Source", "Object", indexed: false);
        source.Archetype = duplicate;
        source.WriteProperties(new PropertyCollection
        {
            new ObjectProperty(duplicate, "Target"),
            new ObjectProperty(duplicateChild, "Child")
        });

        Assert.AreEqual(new DuplicateIndexRepairResult(1, 0), DuplicateIndexRepairer.Repair(package));

        AssertTrashed(duplicate);
        Assert.AreEqual(0, keeper.indexValue);
        Assert.AreSame(keeper, duplicateChild.Parent);
        Assert.AreEqual(keeper.UIndex, source.idxArchetype);
        Assert.AreEqual(keeper.UIndex, source.GetProperty<ObjectProperty>("Target").Value);
        Assert.AreEqual(duplicateChild.UIndex, source.GetProperty<ObjectProperty>("Child").Value);
        Assert.AreEqual(5, keeper.GetProperty<IntProperty>("Marker").Value);
        AssertNoDuplicates(package);

        using var stream = package.SaveToStream(compress: false);
        stream.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(stream);
        AssertNoDuplicates(reopened);
        Assert.AreEqual(keeper.UIndex, reopened.GetUExport(source.UIndex).GetProperty<ObjectProperty>("Target").Value);
    }

    [TestMethod]
    public void RenumbersExportsThatDifferInFlagsOrHeaderReferences()
    {
        using var package = CreatePackage();
        var keeper = package.CreateExport("Asset", "Object", indexed: false);
        var differentFlags = package.CreateExport("Asset", "Object", indexed: false);
        differentFlags.ObjectFlags |= UnrealFlags.EObjectFlags.Public;
        var archetype = package.CreateExport("Archetype", "Object", indexed: false);
        var differentArchetype = package.CreateExport("Asset", "Object", indexed: false);
        differentArchetype.Archetype = archetype;

        Assert.AreEqual(new DuplicateIndexRepairResult(0, 2), DuplicateIndexRepairer.Repair(package));

        Assert.AreEqual(0, keeper.indexValue);
        Assert.AreEqual(1, differentFlags.indexValue);
        Assert.AreEqual(2, differentArchetype.indexValue);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    public void UsesRenderedPathToAvoidLiteralSuffixCollisions()
    {
        using var package = CreatePackage();
        var first = Marked(package.CreateExport("Object", "Object", indexed: false), 0);
        var literal = Marked(package.CreateExport("Object_0", "Object", indexed: false), 1);
        var duplicate = Marked(package.CreateExport("Object", "Object", indexed: false), 2);
        var numberedAlias = Marked(package.CreateExport(new NameReference("Object", 1), "Object", indexed: false), 3);

        Assert.AreEqual(2, DuplicateIndexRepairer.FixDuplicateIndices(package));

        Assert.AreEqual(0, first.indexValue);
        Assert.AreEqual(0, literal.indexValue);
        Assert.AreEqual(2, duplicate.indexValue);
        Assert.AreEqual(3, numberedAlias.indexValue);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    public void RepairsParentsFirstWithoutRenumberingChildrenMadeUniqueByTheParent()
    {
        using var package = CreatePackage();
        // Children can occur earlier than their outer in the export table.
        var firstChild = package.CreateExport("Child", "Object", indexed: false);
        var secondChild = package.CreateExport("Child", "Object", indexed: false);
        var firstParent = Marked(package.CreateExport("Parent", "Package", indexed: false), 0);
        var secondParent = Marked(package.CreateExport("Parent", "Package", indexed: false), 1);
        firstChild.Parent = firstParent;
        secondChild.Parent = secondParent;
        Assert.AreEqual(2, EntryChecker.CheckForDuplicateIndices(package).Count);

        Assert.AreEqual(1, DuplicateIndexRepairer.FixDuplicateIndices(package));

        Assert.AreEqual(0, firstParent.indexValue);
        Assert.AreEqual(1, secondParent.indexValue);
        Assert.AreEqual(0, firstChild.indexValue);
        Assert.AreEqual(0, secondChild.indexValue);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    public void RechecksDescendantCollisionsIntroducedByAParentRename()
    {
        using var package = CreatePackage();
        var firstParent = Marked(package.CreateExport("Parent", "Package", indexed: false), 0);
        var duplicateParent = Marked(package.CreateExport("Parent", "Package", indexed: false), 1);
        var differentClassParent = package.CreateExport(new NameReference("Parent", 1), "Object", indexed: false);
        var movedChild = Marked(package.CreateExport("Child", "Object", duplicateParent, indexed: false), 0);
        var otherChild = Marked(package.CreateExport("Child", "Object", differentClassParent, indexed: false), 1);
        Assert.AreEqual(1, EntryChecker.CheckForDuplicateIndices(package).Count);

        Assert.AreEqual(2, DuplicateIndexRepairer.FixDuplicateIndices(package));

        Assert.AreEqual(0, firstParent.indexValue);
        Assert.AreEqual(1, duplicateParent.indexValue, "Different classes may retain the same path under the checker rules.");
        Assert.AreEqual(0, movedChild.indexValue);
        Assert.AreEqual(1, otherChild.indexValue);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    public void PreservesClassAndCaseDistinctionsAndIgnoredTrashPackages()
    {
        using var package = CreatePackage();
        var material = Marked(package.CreateExport("Asset", "Material", indexed: false), 0);
        var texture = package.CreateExport("Asset", "Texture2D", indexed: false);
        var materialDuplicate = Marked(package.CreateExport("Asset", "Material", indexed: false), 1);
        var lowerCase = package.CreateExport("LowerCasePlaceholder", "Material", indexed: false);
        var trash = package.CreateExport(UnrealPackageFile.TrashPackageName.ToLowerInvariant(), "Package", indexed: false);
        var trashDuplicate = package.CreateExport(UnrealPackageFile.TrashPackageName.ToLowerInvariant(), "Package", indexed: false);
        var trashChild = Marked(package.CreateExport("Asset", "Object", trash, indexed: false), 0);
        var trashChildDuplicate = Marked(package.CreateExport("Asset", "Object", trash, indexed: false), 1);
        // Disk packages may contain name entries that differ only by case, while normal name insertion
        // coalesces them. Rename a distinct table slot to construct that exact checker distinction.
        package.replaceName(package.findName("LowerCasePlaceholder"), "asset");
        Assert.AreEqual(2, EntryChecker.CheckForDuplicateIndices(package).Count);

        Assert.AreEqual(2, DuplicateIndexRepairer.FixDuplicateIndices(package));

        foreach (var untouched in new[] { material, texture, lowerCase, trash, trashDuplicate, trashChild })
            Assert.AreEqual(0, untouched.indexValue);
        Assert.AreEqual(1, materialDuplicate.indexValue);
        Assert.AreEqual(1, trashChildDuplicate.indexValue, "Only Package entries under the trash prefix are ignored by the checker.");
        AssertNoDuplicates(package);
    }

    [TestMethod]
    public void FindsAFreeNumberEvenWhenTheDuplicateNumberIsTheMaximumInteger()
    {
        using var package = CreatePackage();
        var first = Marked(package.CreateExport(new NameReference("Object", int.MaxValue), "Object", indexed: false), 0);
        var duplicate = Marked(package.CreateExport(new NameReference("Object", int.MaxValue), "Object", indexed: false), 1);

        Assert.AreEqual(1, DuplicateIndexRepairer.FixDuplicateIndices(package));

        Assert.AreEqual(int.MaxValue, first.indexValue);
        Assert.AreEqual(1, duplicate.indexValue);
        AssertNoDuplicates(package);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RejectsInvalidOuterChainsBeforeMakingAnyChanges(bool cycle)
    {
        using var package = CreatePackage();
        var first = package.CreateExport("Object", "Object", indexed: false);
        var duplicate = package.CreateExport("Object", "Object", indexed: false);
        var invalid = package.CreateExport("Invalid", "Object", indexed: false);
        if (cycle)
        {
            var other = package.CreateExport("Other", "Object", indexed: false);
            invalid.Parent = other;
            other.Parent = invalid;
        }
        else
        {
            invalid.idxLink = int.MaxValue;
        }
        byte[] originalHeader = duplicate.Header;

        Assert.ThrowsExactly<InvalidDataException>(() => DuplicateIndexRepairer.FixDuplicateIndices(package));

        Assert.AreEqual(0, first.indexValue);
        CollectionAssert.AreEqual(originalHeader, duplicate.Header);
    }

    private static IMEPackage CreatePackage() => MEPackageHandler.CreateMemoryEmptyPackage("Duplicates.pcc", MEGame.LE3);

    /// <summary>Gives an export data that differs from exports with another marker</summary>
    private static ExportEntry Marked(ExportEntry export, int marker)
    {
        export.WriteProperty(new IntProperty(marker, "Marker"));
        return export;
    }

    private static ImportEntry AddImport(IMEPackage package, string className, NameReference name, IEntry parent = null)
    {
        var import = new ImportEntry(package, parent, name) { ClassName = className, PackageFile = "Core" };
        package.AddImport(import);
        return import;
    }

    private static void AssertTrashed(IEntry entry)
    {
        Assert.AreEqual("Package", entry.ClassName);
        // The first trashed export becomes the trash container itself
        Assert.IsTrue(entry.ObjectName.Name is "Trash" or UnrealPackageFile.TrashPackageName, entry.ObjectName.Instanced);
    }

    private static void AssertNoDuplicates(IMEPackage package)
        => Assert.AreEqual(0, EntryChecker.CheckForDuplicateIndices(package).Count);
}
