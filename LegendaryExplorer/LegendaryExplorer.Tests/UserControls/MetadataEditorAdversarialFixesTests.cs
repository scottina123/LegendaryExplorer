using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Gammtek.IO;
using LegendaryExplorerCore.Misc;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static LegendaryExplorerCore.Unreal.UnrealFlags;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class MetadataEditorAdversarialFixesTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void ColdLoadExportWithoutLoadedEventOrLoadPccDataPopulatesAllFieldsAndCurrentLoadedExport()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ColdLoadMetadata.pcc", MEGame.LE3);
        ExportEntry parentPkg = package.CreateExport("ParentPkg", "Package", indexed: false);
        ExportEntry export = package.CreateExport("ChildObj", "Object", parent: parentPkg, indexed: false);
        export.indexValue = 7;
        export.ObjectFlags |= EObjectFlags.Public | EObjectFlags.LoadForClient;
        export.ExportFlags |= EExportFlags.ForcedExport;
        export.PackageFlags |= EPackageFlags.Cooked;

        var loader = new EntryMetadataExportLoader();
        var changedProps = new List<string>();
        loader.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);
        try
        {
            // Deliberately do NOT fire Loaded and do NOT call LoadPccData/RefreshAllEntriesList.
            loader.LoadExport(export);

            Assert.AreSame(export, loader.CurrentLoadedEntry);
            Assert.AreSame(export, loader.CurrentLoadedExport);
            Assert.AreSame(package, loader.Pcc);
            Assert.IsFalse(loader.HexChanged);
            Assert.IsTrue(changedProps.Contains(nameof(EntryMetadataExportLoader.DocumentationString)));

            Assert.AreEqual("ChildObj", ((TextBox)loader.FindName("InfoTab_Objectname_TextBox")).Text);
            Assert.AreEqual("ChildObj", ((TextBox)loader.FindName("InfoTab_CurrentObjectname_TextBox")).Text);
            Assert.AreEqual("7", ((TextBox)loader.FindName("InfoTab_ObjectnameIndex_TextBox")).Text);
            Assert.AreEqual($"{export.HeaderLength} bytes", ((TextBox)loader.FindName("InfoTab_Headersize_TextBox")).Text);
            Assert.AreEqual($"{parentPkg.UIndex} {parentPkg.InstancedFullPath}", ((TextBox)loader.FindName("InfoTab_PackageLinkDisplay_TextBox")).Text);
            Assert.AreEqual(parentPkg.UIndex.ToString(), ((TextBox)loader.FindName("InfoTab_PackageLinkUIndex_TextBox")).Text);
            Assert.AreEqual(export.Class.UIndex.ToString(), ((TextBox)loader.FindName("InfoTab_ClassUIndex_TextBox")).Text);
            Assert.AreEqual($"{export.Class.UIndex} {export.Class.InstancedFullPath}", ((TextBox)loader.FindName("InfoTab_ClassDisplay_TextBox")).Text);
            Assert.IsFalse(string.IsNullOrEmpty(((TextBox)loader.FindName("InfoTab_ExportGUID_TextBox")).Text));

            var objectFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_Flags_ComboBox");
            var exportFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_ExportFlags_ComboBox");
            var packageFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_PackageFlags_ComboBox");
            StringAssert.Contains(objectFlagsCombo.SelectedText, nameof(EObjectFlags.Public));
            StringAssert.Contains(exportFlagsCombo.SelectedText, nameof(EExportFlags.ForcedExport));
            StringAssert.Contains(packageFlagsCombo.SelectedText, nameof(EPackageFlags.Cooked));

            // Subsequent LoadExport must reuse static flag arrays without reallocating ItemsSource.
            object originalObjFlagsSource = objectFlagsCombo.ItemsSource;
            object originalExpFlagsSource = exportFlagsCombo.ItemsSource;
            object originalPkgFlagsSource = packageFlagsCombo.ItemsSource;
            loader.LoadExport(parentPkg);
            Assert.AreSame(originalObjFlagsSource, objectFlagsCombo.ItemsSource);
            Assert.AreSame(originalExpFlagsSource, exportFlagsCombo.ItemsSource);
            Assert.AreSame(originalPkgFlagsSource, packageFlagsCombo.ItemsSource);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void PackageFlagsToggleUsesDynamicOffsetWithGenerationNetObjectCounts()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("GenNetObjCounts.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("ForcedPkg", "Package", indexed: false);
        export.GenerationNetObjectCount = [11, 22, 33];
        Guid originalGuid = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
        export.PackageGUID = originalGuid;
        export.PackageFlags = EPackageFlags.Cooked;

        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadExport(export);

            // Header layout for LE3 with 3 generation counts:
            // 0x28 ExportFlags (4)
            // 0x2C GenNetObjCount length = 3 (4)
            // 0x30..0x3B GenNetObjCounts (12)
            // 0x3C..0x4B PackageGUID (16)
            // 0x4C..0x4F PackageFlags (4)
            var pkgFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_PackageFlags_ComboBox");
            var hexbox = (HexBoxWPF)loader.FindName("Header_Hexbox");

            InvokePrivateMethod(loader, "InfoTab_PackageFlags_ComboBox_GotFocus", pkgFlagsCombo, new RoutedEventArgs());
            Assert.AreEqual(0x4C, hexbox.SelectionStart);
            Assert.AreEqual(4, hexbox.SelectionLength);

            InvokePrivateMethod(loader, "InfoTab_PackageFlags_ComboBox_ItemSelectionChanged",
                pkgFlagsCombo, new ItemSelectionChangedEventArgs(EPackageFlags.Map, true));

            Assert.IsTrue(loader.HexChanged);
            loader.SaveHexChangesCommand.Execute(null);

            Assert.IsFalse(loader.HexChanged);
            CollectionAssert.AreEqual(new[] { 11, 22, 33 }, export.GenerationNetObjectCount);
            Assert.AreEqual(originalGuid, export.PackageGUID);
            Assert.AreEqual(EPackageFlags.Cooked | EPackageFlags.Map, export.PackageFlags);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void TogglingFlagsPreservesUndocumentedBitsAndHandlesAllExportFlags()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("UnknownFlagBits.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("FlagActor", "Object", indexed: false);

        const ulong unknownObjectBit = 0x8000000000000000UL; // Bit 63 (not in EObjectFlags enum)
        const uint unknownExportBit = 0x00000080U;           // Bit 7 (not in EExportFlags enum)
        const uint unknownPackageBit = 0x00000040U;          // Bit 6 (not in EPackageFlags enum)

        export.ObjectFlags = (EObjectFlags)((ulong)EObjectFlags.Public | unknownObjectBit);
        export.ExportFlags = (EExportFlags)((uint)EExportFlags.ForcedExport | unknownExportBit);
        export.PackageFlags = (EPackageFlags)((uint)EPackageFlags.Cooked | unknownPackageBit);

        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadExport(export);

            var objFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_Flags_ComboBox");
            var expFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_ExportFlags_ComboBox");
            var pkgFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_PackageFlags_ComboBox");

            InvokePrivateMethod(loader, "InfoTab_Flags_ComboBox_ItemSelectionChanged",
                objFlagsCombo, new ItemSelectionChangedEventArgs(EObjectFlags.LoadForClient, true));
            InvokePrivateMethod(loader, "InfoTab_ExportFlags_ComboBox_ItemSelectionChanged",
                expFlagsCombo, new ItemSelectionChangedEventArgs(EExportFlags.ScriptPatcherExport, true));
            InvokePrivateMethod(loader, "InfoTab_PackageFlags_ComboBox_ItemSelectionChanged",
                pkgFlagsCombo, new ItemSelectionChangedEventArgs(EPackageFlags.Map, true));

            loader.SaveHexChangesCommand.Execute(null);

            Assert.AreEqual((EObjectFlags)((ulong)(EObjectFlags.Public | EObjectFlags.LoadForClient) | unknownObjectBit), export.ObjectFlags);
            Assert.AreEqual((EExportFlags)((uint)(EExportFlags.ForcedExport | EExportFlags.ScriptPatcherExport) | unknownExportBit), export.ExportFlags);
            Assert.AreEqual((EPackageFlags)((uint)(EPackageFlags.Cooked | EPackageFlags.Map) | unknownPackageBit), export.PackageFlags);

            // Toggle AllFlags on then uncheck ForcedExport -> ForcedExport bit must actually clear.
            InvokePrivateMethod(loader, "InfoTab_ExportFlags_ComboBox_ItemSelectionChanged",
                expFlagsCombo, new ItemSelectionChangedEventArgs(EExportFlags.AllFlags, true));
            InvokePrivateMethod(loader, "InfoTab_ExportFlags_ComboBox_ItemSelectionChanged",
                expFlagsCombo, new ItemSelectionChangedEventArgs(EExportFlags.ForcedExport, false));
            loader.SaveHexChangesCommand.Execute(null);

            Assert.IsFalse(export.ExportFlags.Has(EExportFlags.ForcedExport));
            Assert.IsTrue(export.ExportFlags.Has(EExportFlags.ScriptPatcherExport));
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void SavingExportLinkedToImportPreservesNegativeIdxLink()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ImportLinkTest.pcc", MEGame.LE3);
        var importParent = new ImportEntry(package) { ObjectName = "ImportedPkg", ClassName = "Package", PackageFile = "Core" };
        package.AddImport(importParent);
        ExportEntry export = package.CreateExport("ChildExport", "Object", indexed: false);

        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadExport(export);

            var linkTextBox = (TextBox)loader.FindName("InfoTab_PackageLinkUIndex_TextBox");
            linkTextBox.Text = importParent.UIndex.ToString();
            bool committed = (bool)InvokePrivateMethod(loader, "TryCommitPackageLinkText", false, true);

            Assert.IsTrue(committed);
            Assert.AreEqual(importParent.UIndex, export.idxLink,
                "Linking an export to an ImportEntry must not be clobbered to 0 by MoveConnectedSequenceObjects.");
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void IndirectParentLinkCycleIsRejectedInFieldAndRawHexSave()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("LinkCycleTest.pcc", MEGame.LE3);
        ExportEntry exportA = package.CreateExport("ParentA", "Package", indexed: false);
        ExportEntry exportB = package.CreateExport("ChildB", "Package", parent: exportA, indexed: false);
        ExportEntry exportC = package.CreateExport("GrandchildC", "Package", parent: exportB, indexed: false);

        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadExport(exportA);

            // Setting exportA.idxLink = exportC.UIndex would create A -> C -> B -> A infinite loop.
            var linkTextBox = (TextBox)loader.FindName("InfoTab_PackageLinkUIndex_TextBox");
            linkTextBox.Text = exportC.UIndex.ToString();
            bool committed = (bool)InvokePrivateMethod(loader, "TryCommitPackageLinkText", false, false);

            Assert.IsFalse(committed);
            Assert.AreEqual("0", linkTextBox.Text);
            Assert.AreEqual(0, exportA.idxLink);

            // Also verify TryValidatePendingHeader rejects raw hex cycle edits.
            byte[] forgedHeader = exportA.GenerateHeader();
            EndianBitConverter.WriteAsBytes(exportC.UIndex, forgedHeader.AsSpan(ExportEntry.OFFSET_idxLink), package.Endian);
            object[] args = [exportA, forgedHeader, null];
            MethodInfo validate = typeof(EntryMetadataExportLoader).GetMethod("TryValidatePendingHeader", BindingFlags.Static | BindingFlags.NonPublic)!;
            // Call via Span wrapper helper on SaveHexChanges path by modifying byte provider directly.
            var hexbox = (HexBoxWPF)loader.FindName("Header_Hexbox");
            var provider = (ReadOptimizedByteProvider)hexbox.ByteProvider;
            provider.WriteBytes(ExportEntry.OFFSET_idxLink, EndianBitConverter.GetBytes(exportC.UIndex, package.Endian));
            Assert.IsTrue(loader.HexChanged);

            // Validate helper must reject it (avoiding MessageBox in headless test by invoking static validator via helper).
            bool valid = InvokeTryValidatePendingHeader(exportA, provider.Span, out string error);
            Assert.IsFalse(valid);
            StringAssert.Contains(error, "cycle");
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void BigEndianExportAndImportHeadersRoundTripCorrectly()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BigEndianMetadata.pcc", MEGame.ME3);
        FieldInfo endianBackingField = typeof(MEPackage).GetField("<Endian>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        endianBackingField.SetValue(package, Endian.Big);
        Assert.AreEqual(Endian.Big, package.Endian);
        ExportEntry export = package.CreateExport("BigExport", "Object", indexed: false);
        var import = new ImportEntry(package) { ObjectName = "BigImport", ClassName = "Object", PackageFile = "Engine" };
        package.AddImport(import);

        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadExport(export);

            var indexBox = (TextBox)loader.FindName("InfoTab_ObjectnameIndex_TextBox");
            indexBox.Text = "42";
            Assert.IsTrue((bool)InvokePrivateMethod(loader, "TryCommitObjectIndexText", false, true));
            Assert.AreEqual(42, export.indexValue);

            var objFlagsCombo = (FlagsComboBox)loader.FindName("InfoTab_Flags_ComboBox");
            InvokePrivateMethod(loader, "InfoTab_Flags_ComboBox_ItemSelectionChanged",
                objFlagsCombo, new ItemSelectionChangedEventArgs(EObjectFlags.Standalone, true));
            loader.SaveHexChangesCommand.Execute(null);
            Assert.IsTrue(export.ObjectFlags.Has(EObjectFlags.Standalone));

            // Import header round-trip on big endian.
            loader.LoadImport(import);
            indexBox.Text = "99";
            Assert.IsTrue((bool)InvokePrivateMethod(loader, "TryCommitObjectIndexText", false, true));
            Assert.AreEqual(99, import.indexValue);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void ObjectNameSuggestionsPrioritizeExactAndPrefixMatchesAndDoNotReopenOnRestore()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("NameSuggestions.pcc", MEGame.LE3);
        // Add 60 substring matches BEFORE adding exact and prefix matches.
        for (int i = 0; i < 60; i++)
        {
            package.FindNameOrAdd($"ZZZ_Target_{i:D2}");
        }
        package.FindNameOrAdd("TargetPrefix");
        package.FindNameOrAdd("Target");

        ExportEntry export = package.CreateExport("InitialName", "Object", indexed: false);
        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadExport(export);

            var nameBox = (TextBox)loader.FindName("InfoTab_Objectname_TextBox");
            nameBox.Text = "Target";

            Assert.IsTrue(loader.IsObjectNameSuggestionsOpen);
            Assert.IsTrue(loader.ObjectNameSuggestions.Count <= 50);
            Assert.AreEqual("Target", loader.ObjectNameSuggestions[0].Name, "Exact match must rank first.");
            Assert.AreEqual("TargetPrefix", loader.ObjectNameSuggestions[1].Name, "Prefix matches must not be starved by earlier contains matches.");

            // Committing existing name must close suggestions and NOT re-open them.
            Assert.IsTrue((bool)InvokePrivateMethod(loader, "TryCommitObjectNameText", false, false));
            Assert.IsFalse(loader.IsObjectNameSuggestionsOpen);

            // Restoring pending name must NOT re-open suggestions.
            InvokePrivateMethod(loader, "RestorePendingObjectNameText");
            Assert.IsFalse(loader.IsObjectNameSuggestionsOpen);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void ImportEditorFallbackNamesListAndSignalNamelistChangedPreserveSelections()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("ImportFallbackNames.pcc", MEGame.LE3);
        int classIdx = package.FindNameOrAdd("Actor");
        int pkgFileIdx = package.FindNameOrAdd("Engine");
        var import = new ImportEntry(package) { ObjectName = "ImportedActor", ClassName = "Actor", PackageFile = "Engine" };
        package.AddImport(import);

        var loader = new EntryMetadataExportLoader();
        try
        {
            loader.LoadImport(import);

            var impClassCombo = (ComboBox)loader.FindName("InfoTab_ImpClass_ComboBox");
            var pkgFileCombo = (ComboBox)loader.FindName("InfoTab_PackageFile_ComboBox");

            Assert.IsNotNull(impClassCombo.ItemsSource, "Fallback names list must populate when hosted outside PackageEditorWindow.");
            Assert.AreEqual(classIdx, impClassCombo.SelectedIndex);
            Assert.AreEqual(pkgFileIdx, pkgFileCombo.SelectedIndex);

            // Simulate package name table update while import is loaded.
            loader.SignalNamelistAboutToUpdate();
            package.FindNameOrAdd("BrandNewName");
            loader.SignalNamelistChanged();

            Assert.AreEqual(classIdx, impClassCombo.SelectedIndex);
            Assert.AreEqual(pkgFileIdx, pkgFileCombo.SelectedIndex);
            Assert.IsFalse(loader.IsObjectNameSuggestionsOpen);
        }
        finally
        {
            loader.Dispose();
        }
    }

    [STATestMethod]
    public void UnloadClearAndDisposePreventNullRefCrashesAndStaleState()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("DisposeMetadata.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("TempExport", "Object", indexed: false);
        export.ObjectFlags |= EObjectFlags.Public;

        var loader = new EntryMetadataExportLoader();
        loader.LoadExport(export);

        var flagsCombo = (FlagsComboBox)loader.FindName("InfoTab_Flags_ComboBox");
        var hexbox = (HexBoxWPF)loader.FindName("Header_Hexbox");
        var provider = (ReadOptimizedByteProvider)hexbox.ByteProvider;

        // Verify FlagsComboBox.SelectedValue = null clears previous selection properly.
        flagsCombo.SelectedValue = null;
        Assert.AreEqual(string.Empty, flagsCombo.SelectedText);

        // Reload then unload and verify stale fields are cleared and handlers don't throw.
        loader.LoadExport(export);
        loader.UnloadExport();

        Assert.IsNull(loader.CurrentLoadedEntry);
        Assert.IsNull(loader.CurrentLoadedExport);
        Assert.IsFalse(loader.HexChanged);
        Assert.AreEqual(string.Empty, flagsCombo.SelectedText);
        Assert.AreEqual(string.Empty, ((TextBox)loader.FindName("InfoTab_ExportGUID_TextBox")).Text);
        Assert.AreEqual(string.Empty, ((TextBox)loader.FindName("InfoTab_GenerationNetObjectCount_TextBox")).Text);

        // Clicking GoTo links or selection change when unloaded must not throw.
        InvokePrivateMethod(loader, "GoToExportClass_Clicked", loader, null);
        InvokePrivateMethod(loader, "GoToSuperclass_Clicked", loader, null);
        InvokePrivateMethod(loader, "GoToArchetype_Clicked", loader, null);
        InvokePrivateMethod(loader, "hb1_SelectionChanged", hexbox, EventArgs.Empty);

        loader.Dispose();
        Assert.IsNull(hexbox.ByteProvider);
        Assert.IsNull(flagsCombo.ItemsSource);
        Assert.AreEqual(0, provider.Length);
    }

    [STATestMethod]
    public void ValidatePendingHeaderRejectsTruncatedAndInvalidNameHeaders()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("HeaderValidation.pcc", MEGame.LE3);
        ExportEntry export = package.CreateExport("ValidExport", "Object", indexed: false);
        var import = new ImportEntry(package) { ObjectName = "ValidImport", ClassName = "Object", PackageFile = "Engine" };
        package.AddImport(import);

        Assert.IsFalse(InvokeTryValidatePendingHeader(export, new byte[10], out _), "Truncated export header must be rejected.");
        Assert.IsFalse(InvokeTryValidatePendingHeader(import, new byte[20], out _), "Truncated import header must be rejected.");

        byte[] badExportName = export.GenerateHeader();
        EndianBitConverter.WriteAsBytes(999999, badExportName.AsSpan(ExportEntry.OFFSET_idxObjectName), package.Endian);
        Assert.IsFalse(InvokeTryValidatePendingHeader(export, badExportName, out _), "Out-of-range export name index must be rejected.");

        byte[] badImportName = import.GenerateHeader();
        EndianBitConverter.WriteAsBytes(-5, badImportName.AsSpan(ImportEntry.OFFSET_idxClassName), package.Endian);
        Assert.IsFalse(InvokeTryValidatePendingHeader(import, badImportName, out _), "Negative import class name index must be rejected.");
    }

    private static object InvokePrivateMethod(object target, string methodName, params object[] args)
    {
        MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(method, $"Could not find private method '{methodName}'.");
        return method.Invoke(target, args);
    }

    private static bool InvokeTryValidatePendingHeader(IEntry entry, ReadOnlySpan<byte> bytes, out string error)
    {
        // Use a small delegate invocation since ReadOnlySpan<byte> cannot be boxed in object[].
        MethodInfo method = typeof(EntryMetadataExportLoader).GetMethod("TryValidatePendingHeader", BindingFlags.Static | BindingFlags.NonPublic)!;
        var del = (TryValidateHeaderDelegate)Delegate.CreateDelegate(typeof(TryValidateHeaderDelegate), method);
        return del(entry, bytes, out error);
    }

    private delegate bool TryValidateHeaderDelegate(IEntry entry, ReadOnlySpan<byte> bytes, out string error);
}
