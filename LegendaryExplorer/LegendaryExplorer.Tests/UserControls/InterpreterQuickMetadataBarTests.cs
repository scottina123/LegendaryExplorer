using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.UserControls.ExportLoaderControls;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static LegendaryExplorerCore.Unreal.UnrealFlags;

namespace LegendaryExplorer.Tests.UserControls;

[TestClass]
public class InterpreterQuickMetadataBarTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [STATestMethod]
    public void LoadAndUnloadPopulatesAndClearsQuickMetadataFields()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("QuickMetaLoad.pcc", MEGame.LE3);
        ExportEntry parentPkg = package.CreateExport("ParentPkg", "Package", indexed: false);
        ExportEntry export = package.CreateExport("ChildObj", "Object", parent: parentPkg, indexed: false);
        export.indexValue = 5;

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(export);

            var nameBox = (TextBox)interpreter.FindName("QuickMetadata_ObjectName_TextBox");
            var indexBox = (TextBox)interpreter.FindName("QuickMetadata_ObjectIndex_TextBox");
            var linkUIndexBox = (TextBox)interpreter.FindName("QuickMetadata_LinkUIndex_TextBox");
            var linkDisplayBox = (TextBox)interpreter.FindName("QuickMetadata_LinkDisplay_TextBox");

            Assert.AreEqual("ChildObj", nameBox.Text);
            Assert.AreEqual("5", indexBox.Text);
            Assert.AreEqual(parentPkg.UIndex.ToString(), linkUIndexBox.Text);
            Assert.AreEqual($"{parentPkg.UIndex} {parentPkg.InstancedFullPath}", linkDisplayBox.Text);

            interpreter.UnloadExport();

            Assert.AreEqual(string.Empty, nameBox.Text);
            Assert.AreEqual(string.Empty, indexBox.Text);
            Assert.AreEqual(string.Empty, linkUIndexBox.Text);
            Assert.AreEqual(string.Empty, linkDisplayBox.Text);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void EditingNameIndexAndLinkUpdatesExportAndRootDisplayWithoutClobberingFlags()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("QuickMetaEdit.pcc", MEGame.LE3);
        ExportEntry parentA = package.CreateExport("ParentA", "Package", indexed: false);
        ExportEntry parentB = package.CreateExport("ParentB", "Package", indexed: false);
        var importParent = new ImportEntry(package) { ObjectName = "ImportedPkg", ClassName = "Package", PackageFile = "Core" };
        package.AddImport(importParent);

        ExportEntry export = package.CreateExport("OriginalObj", "Object", parent: parentA, indexed: false);
        export.ExportFlags = EExportFlags.ForcedExport;

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(export);

            var nameBox = (TextBox)interpreter.FindName("QuickMetadata_ObjectName_TextBox");
            var indexBox = (TextBox)interpreter.FindName("QuickMetadata_ObjectIndex_TextBox");
            var linkUIndexBox = (TextBox)interpreter.FindName("QuickMetadata_LinkUIndex_TextBox");
            var linkDisplayBox = (TextBox)interpreter.FindName("QuickMetadata_LinkDisplay_TextBox");

            // Rename to a brand-new name not yet in the name table
            nameBox.Text = "RenamedCustomObj";
            Assert.IsTrue(interpreter.TryCommitQuickMetadataObjectName(allowAddNewName: true));
            Assert.AreEqual("RenamedCustomObj", export.ObjectName.Name);
            StringAssert.Contains(interpreter.PropertyNodes[0].DisplayName, "RenamedCustomObj");

            // Change Object Index
            indexBox.Text = "12";
            Assert.IsTrue(interpreter.TryCommitQuickMetadataObjectIndex(showError: false));
            Assert.AreEqual(12, export.indexValue);
            StringAssert.Contains(interpreter.PropertyNodes[0].DisplayName, "RenamedCustomObj_11");

            // Change Link to ParentB (must preserve ForcedExport flag on export even though ParentB does not have it)
            linkUIndexBox.Text = parentB.UIndex.ToString();
            Assert.IsTrue(interpreter.TryCommitQuickMetadataLink(showError: false));
            Assert.AreEqual(parentB.UIndex, export.idxLink);
            Assert.AreEqual(EExportFlags.ForcedExport, export.ExportFlags);
            Assert.AreEqual($"{parentB.UIndex} {parentB.InstancedFullPath}", linkDisplayBox.Text);

            // Change Link to ImportEntry parent (must preserve negative idxLink)
            linkUIndexBox.Text = importParent.UIndex.ToString();
            Assert.IsTrue(interpreter.TryCommitQuickMetadataLink(showError: false));
            Assert.AreEqual(importParent.UIndex, export.idxLink);
            Assert.AreEqual($"{importParent.UIndex} {importParent.InstancedFullPath}", linkDisplayBox.Text);

            // Change Link to Top Level (0)
            linkUIndexBox.Text = "0";
            Assert.IsTrue(interpreter.TryCommitQuickMetadataLink(showError: false));
            Assert.AreEqual(0, export.idxLink);
            Assert.AreEqual("0: Top Level", linkDisplayBox.Text);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void InvalidIndexInvalidLinkAndIndirectLinkCycleAreRejectedAndRestored()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("QuickMetaValidate.pcc", MEGame.LE3);
        ExportEntry exportA = package.CreateExport("ParentA", "Package", indexed: false);
        ExportEntry exportB = package.CreateExport("ChildB", "Package", parent: exportA, indexed: false);
        ExportEntry exportC = package.CreateExport("GrandchildC", "Package", parent: exportB, indexed: false);
        exportA.indexValue = 3;

        var interpreter = new InterpreterExportLoader();
        try
        {
            interpreter.LoadExport(exportA);

            var indexBox = (TextBox)interpreter.FindName("QuickMetadata_ObjectIndex_TextBox");
            var linkUIndexBox = (TextBox)interpreter.FindName("QuickMetadata_LinkUIndex_TextBox");

            indexBox.Text = "not_a_number";
            Assert.IsFalse(interpreter.TryCommitQuickMetadataObjectIndex(showError: false));
            Assert.AreEqual("3", indexBox.Text);
            Assert.AreEqual(3, exportA.indexValue);

            linkUIndexBox.Text = "99999";
            Assert.IsFalse(interpreter.TryCommitQuickMetadataLink(showError: false));
            Assert.AreEqual("0", linkUIndexBox.Text);
            Assert.AreEqual(0, exportA.idxLink);

            // Indirect cycle A -> C -> B -> A must be rejected
            linkUIndexBox.Text = exportC.UIndex.ToString();
            Assert.IsFalse(interpreter.TryCommitQuickMetadataLink(showError: false));
            Assert.AreEqual("0", linkUIndexBox.Text);
            Assert.AreEqual(0, exportA.idxLink);
        }
        finally
        {
            interpreter.Dispose();
        }
    }

    [STATestMethod]
    public void MinimizeAndRestoreTogglesBarVisibilityPersistsSettingAndSyncsInstances()
    {
        bool previousSetting = Settings.Interpreter_HideQuickMetadataBar;
        Settings.Interpreter_HideQuickMetadataBar = false;

        var first = new InterpreterExportLoader();
        var second = new InterpreterExportLoader();
        try
        {
            var firstBar = (Border)first.FindName("QuickMetadataBar_Border");
            var secondBar = (Border)second.FindName("QuickMetadataBar_Border");
            var firstToggle = (ToggleButton)first.FindName("ToggleMetadataBar_Button");

            Assert.IsTrue(first.ShowQuickMetadataBar);
            Assert.AreEqual(Visibility.Visible, firstBar.Visibility);
            Assert.AreEqual(Visibility.Visible, secondBar.Visibility);
            Assert.AreEqual(true, firstToggle.IsChecked);

            first.ToggleQuickMetadataBarCommand.Execute(null);

            Assert.IsTrue(Settings.Interpreter_HideQuickMetadataBar);
            Assert.IsFalse(first.ShowQuickMetadataBar);
            Assert.IsFalse(second.ShowQuickMetadataBar);
            Assert.AreEqual(Visibility.Collapsed, firstBar.Visibility);
            Assert.AreEqual(Visibility.Collapsed, secondBar.Visibility);
            Assert.AreEqual(false, firstToggle.IsChecked);

            // Restore via second instance
            second.ShowQuickMetadataBar = true;

            Assert.IsFalse(Settings.Interpreter_HideQuickMetadataBar);
            Assert.IsTrue(first.ShowQuickMetadataBar);
            Assert.AreEqual(Visibility.Visible, firstBar.Visibility);
            Assert.AreEqual(Visibility.Visible, secondBar.Visibility);
            Assert.AreEqual(true, firstToggle.IsChecked);
        }
        finally
        {
            first.Dispose();
            second.Dispose();
            Settings.Interpreter_HideQuickMetadataBar = previousSetting;
        }
    }
}
