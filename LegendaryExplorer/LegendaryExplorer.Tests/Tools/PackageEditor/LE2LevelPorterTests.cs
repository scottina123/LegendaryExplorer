using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Dialogs;
using LegendaryExplorer.Tools.PackageEditor.Experiments;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.PackageEditor;

[TestClass]
public class LE2LevelPorterTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    [DataRow("BioP_CitHub.pcc", "CitHub")]
    [DataRow("BioP_CitHub", "CitHub")]
    [DataRow("BioA_OmgHub050_Normandy", "OmgHub050_Normandy")]
    [DataRow("  biop_LE2CitHub.pcc  ", "LE2CitHub")]
    [DataRow("CustomLevel", "CustomLevel")]
    [DataRow("", "")]
    public void ExtractLevelNameStripsPrefixAndExtension(string input, string expected)
    {
        Assert.AreEqual(expected, LE2LevelPorter.ExtractLevelName(input));
    }

    [TestMethod]
    [DataRow("LE2CitHub", true)]
    [DataRow("BioP_LE2_CitHub.pcc", true)]
    [DataRow("01_TestLevel", true)]
    [DataRow("", false)]
    [DataRow("   ", false)]
    [DataRow("BioP_", false)]
    [DataRow("_LeadingUnderscore", false)]
    [DataRow("Cit Hub", false)]
    [DataRow("Cit-Hub", false)]
    [DataRow("Cit.Hub", false)]
    public void IsValidLevelNameValidatesUnrealPackageNames(string input, bool expectedValid)
    {
        bool valid = LE2LevelPorter.IsValidLevelName(input, out string error);
        Assert.AreEqual(expectedValid, valid);
        if (expectedValid)
            Assert.IsNull(error);
        else
            Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }

    [TestMethod]
    public void BuildOutputNameMapRenamesStandardNoUnderscoreAndForeignBioAs()
    {
        var citHubMap = LE2LevelPorter.BuildOutputNameMap(
            "BioP_CitHub",
            ["BioA_CitHub", "BioA_CitHub_100", "BioA_CitHub_500Udina"],
            "BioP_LE2CitHub.pcc");

        Assert.AreEqual("BioP_LE2CitHub", citHubMap["BioP_CitHub"]);
        Assert.AreEqual("BioA_LE2CitHub", citHubMap["BioA_CitHub"]);
        Assert.AreEqual("BioA_LE2CitHub_100", citHubMap["BioA_CitHub_100"]);
        Assert.AreEqual("BioA_LE2CitHub_500Udina", citHubMap["BioA_CitHub_500Udina"]);

        var omgHubMap = LE2LevelPorter.BuildOutputNameMap(
            "BioP_OmgHub",
            ["BioA_OmgHub", "BioA_OmgHub050_Normandy", "BioA_OmgHub1000_Ceiling"],
            "LE2OmgHub");

        Assert.AreEqual("BioP_LE2OmgHub", omgHubMap["BioP_OmgHub"]);
        Assert.AreEqual("BioA_LE2OmgHub", omgHubMap["BioA_OmgHub"]);
        Assert.AreEqual("BioA_LE2OmgHub050_Normandy", omgHubMap["BioA_OmgHub050_Normandy"]);
        Assert.AreEqual("BioA_LE2OmgHub1000_Ceiling", omgHubMap["BioA_OmgHub1000_Ceiling"]);

        var endGm1Map = LE2LevelPorter.BuildOutputNameMap(
            "BioP_EndGm1",
            ["BioA_EndGm1_100", "BioA_Nor", "BioA_Nor_200"],
            "LE2EndGm1");

        Assert.AreEqual("BioP_LE2EndGm1", endGm1Map["BioP_EndGm1"]);
        Assert.AreEqual("BioA_LE2EndGm1_100", endGm1Map["BioA_EndGm1_100"]);
        Assert.AreEqual("BioA_LE2EndGm1_Nor", endGm1Map["BioA_Nor"]);
        Assert.AreEqual("BioA_LE2EndGm1_Nor_200", endGm1Map["BioA_Nor_200"]);
    }

    [TestMethod]
    public void BuildOutputNameMapLeavesNamesUnchangedWhenNullOrSameAndDisambiguatesCollisions()
    {
        var unchangedNull = LE2LevelPorter.BuildOutputNameMap("BioP_CitHub", ["BioA_CitHub", "BioA_CitHub_100"], null);
        Assert.AreEqual("BioP_CitHub", unchangedNull["BioP_CitHub"]);
        Assert.AreEqual("BioA_CitHub", unchangedNull["BioA_CitHub"]);
        Assert.AreEqual("BioA_CitHub_100", unchangedNull["BioA_CitHub_100"]);

        var unchangedSame = LE2LevelPorter.BuildOutputNameMap("BioP_CitHub", ["BioA_CitHub_100"], "CitHub");
        Assert.AreEqual("BioP_CitHub", unchangedSame["BioP_CitHub"]);
        Assert.AreEqual("BioA_CitHub_100", unchangedSame["BioA_CitHub_100"]);

        var disambiguated = LE2LevelPorter.BuildOutputNameMap("BioP_EndGm1", ["BioA_EndGm1_Nor", "BioA_Nor"], "LE2EndGm1");
        Assert.AreEqual("BioA_LE2EndGm1_Nor", disambiguated["BioA_EndGm1_Nor"]);
        Assert.AreEqual("BioA_LE2EndGm1_Nor_2", disambiguated["BioA_Nor"]);
    }

    [TestMethod]
    public void RewriteLevelReferencesUpdatesStreamingTriggerAndLightingRefsWithNumberedNames()
    {
        using MemoryStream emptyLevel = MEPackageHandler.CreateEmptyLevelStream("BioP_LE2CitHub", MEGame.LE3);
        using IMEPackage pkg = MEPackageHandler.OpenMEPackageFromStream(emptyLevel, "BioP_LE2CitHub.pcc");

        var persistentLevel = pkg.FindExport("TheWorld.PersistentLevel");
        Assert.IsNotNull(persistentLevel);

        IEntry enginePkg = pkg.FindImport("Engine") ?? new ImportEntry(pkg, null, "Engine") { ClassName = "Package", PackageFile = "Core" };
        if (enginePkg.UIndex == 0) pkg.AddImport((ImportEntry)enginePkg);

        var levelStreamingClass = new ImportEntry(pkg, enginePkg, "LevelStreamingKismet") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(levelStreamingClass);
        var triggerStreamClass = new ImportEntry(pkg, enginePkg, "BioTriggerStream") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(triggerStreamClass);
        var skyLightClass = new ImportEntry(pkg, enginePkg, "SkyLightComponent") { ClassName = "Class", PackageFile = "Core" };
        pkg.AddImport(skyLightClass);

        var streamingExport = new ExportEntry(pkg, persistentLevel, "LevelStreamingKismet_1") { Class = levelStreamingClass };
        streamingExport.WriteProperty(new NameProperty(NameReference.FromInstancedString("BioA_CitHub_100"), "PackageName"));
        pkg.AddExport(streamingExport);

        var triggerExport = new ExportEntry(pkg, persistentLevel, "BioTriggerStream_1") { Class = triggerStreamClass };
        var stateProps = new PropertyCollection
        {
            new NameProperty(NameReference.FromInstancedString("BioA_CitHub"), "InChunkName"),
            new ArrayProperty<NameProperty>(
                [
                    new NameProperty(NameReference.FromInstancedString("BioA_CitHub_100")),
                    new NameProperty(NameReference.FromInstancedString("BioD_CitHub_100"))
                ],
                "VisibleChunkNames"),
            new ArrayProperty<NameProperty>(
                [
                    new NameProperty(NameReference.FromInstancedString("BioA_CitHub_500Udina"))
                ],
                "LoadChunkNames")
        };
        triggerExport.WriteProperty(new ArrayProperty<StructProperty>([new StructProperty("BioStreamingState", stateProps)], "StreamingStates"));
        pkg.AddExport(triggerExport);

        var skyLightExport = new ExportEntry(pkg, persistentLevel, "SkyLightComponent_1") { Class = skyLightClass };
        skyLightExport.WriteProperty(new ArrayProperty<NameProperty>(
            [
                new NameProperty(NameReference.FromInstancedString("BioA_CitHub_500Udina")),
                new NameProperty(NameReference.FromInstancedString("BioD_Other"))
            ],
            "OtherLevelsToAffect"));
        pkg.AddExport(skyLightExport);

        ((MEPackage)pkg).AdditionalPackagesToCook.Add("BioA_CitHub_100");
        ((MEPackage)pkg).AdditionalPackagesToCook.Add("BioD_Untouched");

        var renameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BioP_CitHub"] = "BioP_LE2CitHub",
            ["BioA_CitHub"] = "BioA_LE2CitHub",
            ["BioA_CitHub_100"] = "BioA_LE2CitHub_100",
            ["BioA_CitHub_500Udina"] = "BioA_LE2CitHub_500Udina"
        };

        int updated = LE2LevelPorter.RewriteLevelReferences(pkg, renameMap);
        Assert.AreEqual(6, updated);

        using MemoryStream saved = pkg.SaveToStream(false);
        saved.Position = 0;
        using IMEPackage reopened = MEPackageHandler.OpenMEPackageFromStream(saved, "BioP_LE2CitHub.pcc");

        var streamingName = reopened.GetUExport(streamingExport.UIndex).GetProperty<NameProperty>("PackageName").Value;
        Assert.AreEqual("BioA_LE2CitHub_100", streamingName.Instanced);
        Assert.AreEqual("BioA_LE2CitHub", streamingName.Name);
        Assert.AreEqual(101, streamingName.Number);

        var states = reopened.GetUExport(triggerExport.UIndex).GetProperty<ArrayProperty<StructProperty>>("StreamingStates");
        Assert.HasCount(1, states);
        Assert.AreEqual("BioA_LE2CitHub", states[0].GetProp<NameProperty>("InChunkName").Value.Instanced);
        var visible = states[0].GetProp<ArrayProperty<NameProperty>>("VisibleChunkNames");
        Assert.AreEqual("BioA_LE2CitHub_100", visible[0].Value.Instanced);
        Assert.AreEqual(101, visible[0].Value.Number);
        Assert.AreEqual("BioD_CitHub_100", visible[1].Value.Instanced);
        var load = states[0].GetProp<ArrayProperty<NameProperty>>("LoadChunkNames");
        Assert.AreEqual("BioA_LE2CitHub_500Udina", load[0].Value.Instanced);

        var otherLevels = reopened.GetUExport(skyLightExport.UIndex).GetProperty<ArrayProperty<NameProperty>>("OtherLevelsToAffect");
        Assert.AreEqual("BioA_LE2CitHub_500Udina", otherLevels[0].Value.Instanced);
        Assert.AreEqual("BioD_Other", otherLevels[1].Value.Instanced);

        var cookList = ((MEPackage)reopened).AdditionalPackagesToCook;
        CollectionAssert.Contains(cookList, "BioA_LE2CitHub_100");
        CollectionAssert.Contains(cookList, "BioD_Untouched");
        CollectionAssert.DoesNotContain(cookList, "BioA_CitHub_100");
    }

    [TestMethod]
    public void OptionsDialogLoadsXamlAndValidatesLevelRename()
    {
        Exception threadException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var dialog = new LE2LevelPortOptionsDialog(null, @"C:\LE2\BioP_CitHub.pcc");
                Assert.IsFalse(dialog.RenameLevel);
                Assert.AreEqual("CitHub", dialog.NewLevelName);
                Assert.IsNull(dialog.EffectiveNewLevelName);
                Assert.IsTrue(dialog.CanContinue);

                dialog.RenameLevel = true;
                Assert.IsNull(dialog.EffectiveNewLevelName);
                Assert.IsTrue(dialog.CanContinue);

                dialog.NewLevelName = "LE2CitHub";
                Assert.AreEqual("LE2CitHub", dialog.EffectiveNewLevelName);
                Assert.IsTrue(dialog.CanContinue);
                StringAssert.Contains(dialog.RenamePreview, "BioP_LE2CitHub.pcc");
                StringAssert.Contains(dialog.RenamePreview, "BioA_LE2CitHub*.pcc");

                dialog.NewLevelName = "Bad Name!";
                Assert.IsFalse(dialog.CanContinue);
                Assert.IsNull(dialog.EffectiveNewLevelName);
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadException != null)
            Assert.Fail($"STA dialog test failed: {threadException}");
    }
}
