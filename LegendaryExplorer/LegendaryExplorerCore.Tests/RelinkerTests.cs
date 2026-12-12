using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests
{
    /// <summary>
    /// Tests the relinker system. Due to the complexity of this, it's unlikely we will ever
    /// have full coverage unless we included tons of packages 
    /// </summary>
    [TestClass]
    public class RelinkerTests
    {
        class ExpectedPortingResults
        {
            public ExpectedPortingResults() { }

            public ExpectedPortingResults(bool port, string originalIFP, string expectedDestIFP, bool destIsImport, bool useFreshPackage = false)
            {
                Port = port;
                OriginalIFP = originalIFP;
                ExpectedDestIFP = expectedDestIFP;
                DestinationIsImport = destIsImport;
                UseFreshPackage = useFreshPackage;
            }
            /// <summary>
            /// If the Original IFP object should be ported. If false only the expected dest IFP is checked.
            /// </summary>
            public bool Port { get; set; }
            /// <summary>
            /// Original item to port
            /// </summary>
            public string OriginalIFP { get; set; }
            /// <summary>
            /// What we expect the destination IFP will be (changes for global imports)
            /// </summary>
            public string ExpectedDestIFP { get; set; }
            /// <summary>
            /// Should the destination item be an import?
            /// </summary>
            public bool DestinationIsImport { get; set; }
            /// <summary>
            /// Clears the package before running this object as a test
            /// </summary>
            public bool UseFreshPackage { get; set; }
        }
        [TestMethod]
        public void TestRelinkerLE1()
        {
            GlobalTest.Init();
            MEPackageHandler.GlobalSharedCacheEnabled = false; // don't use cache for this

            var packagesPath = Path.Combine(GlobalTest.GetTestPackagesDirectory(), "PC", "LE1", "BioGame", "CookedPCConsole");

            // Test porting from global file to package to make sure imports resolve properly
            // with ForcedExport.
            var sfxgame = MEPackageHandler.OpenMEPackage(Path.Combine(packagesPath, "SFXGame.pcc"));
            var expectedResults = new[]
            {
                new ExpectedPortingResults(true, "Default__BioMusicVolume", "Default__BioMusicVolume", false, true), // should port the Defaults as Export, dependencies as imports.
                new ExpectedPortingResults(false, null,"SFXGame.BioMusicVolume" , true), // Should be an import
                new ExpectedPortingResults(false, null,"BioEngineResources", true), // Should be an import
                new ExpectedPortingResults(false, null,"BioEngineResources.Default", true), // Should be an import
                new ExpectedPortingResults(false, null,"BioEngineResources.Default.Default2DA" , true), // Should be an import
            };
            TestPorting(sfxgame, expectedResults);

            // Test porting from non-global files
            var nor = MEPackageHandler.OpenMEPackage(Path.Combine(packagesPath, "BIOA_NOR10_01escape_DSG.pcc"));
            expectedResults = new[]
            {
                // Port a package export. This should pull in the children as well (this test only tested some since if some work they all probably do)
                new ExpectedPortingResults(true, "sta20_escape_D", "sta20_escape_D", false, true),
                new ExpectedPortingResults(false, null,"sta20_escape_D.tlk" , false),
                new ExpectedPortingResults(false, null,"sta20_escape_D.tlk_ES" , false),
                new ExpectedPortingResults(false, null,"sta20_escape_D.TlkSet_sta20_escape" , false),
                new ExpectedPortingResults(false, null,"SFXGame.BioTlkFile" , true),
                new ExpectedPortingResults(false, null,"SFXGame.BioTlkFileSet" , true),

                // Port a mesh
                new ExpectedPortingResults(true, "BIOG_Placeables_DockingArm.Docking_Arm", "Docking_Arm", false), // DO NOT USE FRESH PACKAGE
                new ExpectedPortingResults(false, null,"BIOA_STA30_T.STA30_robotarm" , false),
                new ExpectedPortingResults(false, null,"BIOA_STA30_T.STA30-armsNorm" , false),
                new ExpectedPortingResults(false, null,"BIOA_STA30_T.HMM_HGR_HVYa_CUBE" , false),
                new ExpectedPortingResults(false, null,"Engine.SkeletalMesh" , true),
                new ExpectedPortingResults(false, null,"Engine.Material" , true),
                new ExpectedPortingResults(false, null,"Engine.Texture2D" , true),
                new ExpectedPortingResults(false, null,"Engine.TextureCube" , true),
            };
            TestPorting(nor, expectedResults);
        }

        private void TestPorting(IMEPackage sourcePackage, ExpectedPortingResults[] expectedResults)
        {
            IMEPackage destPackage = null;
            foreach (var testResult in expectedResults)
            {
                if (testResult.UseFreshPackage)
                    destPackage = GenerateBlankPackage(sourcePackage.Game);

                if (testResult.Port)
                {
                    EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, sourcePackage.FindEntry(testResult.OriginalIFP), destPackage, null, true, new RelinkerOptionsPackage(), out _);
                }

                // Test
                if (testResult.DestinationIsImport)
                {
                    Assert.IsNotNull(destPackage.FindImport(testResult.ExpectedDestIFP), $"Porting resulted in import that could not be found in dest package: {testResult.ExpectedDestIFP}, Source file: {sourcePackage.FileNameNoExtension}");
                }
                else
                {
                    Assert.IsNotNull(destPackage.FindExport(testResult.ExpectedDestIFP), $"Porting resulted in export that could not be found in dest package: {testResult.ExpectedDestIFP}, Source file: {sourcePackage.FileNameNoExtension}");
                }
            }
        }

        /// <summary>
        /// Generates blank level package for specified game. This file is not saved on disk and is loaded from stream.
        /// </summary>
        /// <param name="game"></param>
        /// <returns></returns>
        [TestMethod]
        public void LE2ToLE3PortPreservesChangedLightAndStaticMeshArchetypeDefaults()
        {
            GlobalTest.Init();
            using var source = MEPackageHandler.CreateMemoryEmptyPackage("LE2Source.pcc", MEGame.LE2);
            using var dest = MEPackageHandler.CreateMemoryEmptyPackage("LE3Dest.pcc", MEGame.LE3);

            var skyArch = source.GetEntryOrAddImport("Engine.Default__SkyLight.SkyLightComponent0", "SkyLightComponent", "Engine");
            var spotArch = source.GetEntryOrAddImport("Engine.Default__SpotLight.SpotLightComponent0", "SpotLightComponent", "Engine");
            var pointArch = source.GetEntryOrAddImport("Engine.Default__PointLight.PointLightComponent0", "PointLightComponent", "Engine");
            var dirArch = source.GetEntryOrAddImport("Engine.Default__DirectionalLight.DirectionalLightComponent0", "DirectionalLightComponent", "Engine");
            var smcArch = source.GetEntryOrAddImport("Engine.Default__StaticMeshActor.StaticMeshComponent0", "StaticMeshComponent", "Engine");

            var sky = source.CreateExport("Sky_0", "SkyLightComponent", indexed: false);
            sky.Archetype = skyArch;
            sky.WriteProperties([
                new BoolProperty(false, "UseDirectLightMap"),
                new StructProperty("LightingChannelContainer", new PropertyCollection
                {
                    new BoolProperty(false, "Dynamic"),
                    new BoolProperty(true, "Unnamed_1")
                }, "LightingChannels")
            ]);
            sky.WriteBinary(LightComponent.Create());

            // Zero-property SkyLightComponent (relies entirely on LE2 archetype defaults)
            var bareSky = source.CreateExport("Sky_Bare", "SkyLightComponent", indexed: false);
            bareSky.Archetype = skyArch;
            bareSky.WritePropertiesAndBinary([], LightComponent.Create());

            var spot = source.CreateExport("Spot_0", "SpotLightComponent", indexed: false);
            spot.Archetype = spotArch;
            spot.WritePropertiesAndBinary([], LightComponent.Create());

            var point = source.CreateExport("Point_0", "PointLightComponent", indexed: false);
            point.Archetype = pointArch;
            point.WritePropertiesAndBinary([], LightComponent.Create());

            var dir = source.CreateExport("Dir_0", "DirectionalLightComponent", indexed: false);
            dir.Archetype = dirArch;
            dir.WritePropertiesAndBinary([], LightComponent.Create());

            var smc = source.CreateExport("SMC_0", "StaticMeshComponent", indexed: false);
            smc.Archetype = smcArch;
            smc.WritePropertiesAndBinary([], StaticMeshComponent.Create());

            var rop = new RelinkerOptionsPackage { IsCrossGame = true };
            foreach (var exp in new[] { sky, bareSky, spot, point, dir, smc })
            {
                EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, exp, dest, null, true, rop, out _);
            }

            var dSky = dest.FindExport("Sky_0");
            Assert.IsFalse(dSky.GetProperty<BoolProperty>("UseDirectLightMap").Value, "Explicit LE2 UseDirectLightMap=False must be kept.");
            var dSkyCh = dSky.GetProperty<StructProperty>("LightingChannels");
            Assert.IsTrue(dSkyCh.GetProp<BoolProperty>("Static").Value, "LE2 SkyLight default Static=True must be preserved against LE3's Static=False.");
            Assert.IsTrue(dSkyCh.GetProp<BoolProperty>("CompositeDynamic").Value, "LE2 SkyLight default CompositeDynamic=True must be preserved.");
            Assert.IsFalse(dSkyCh.GetProp<BoolProperty>("Skybox").Value, "LE2 SkyLight default Skybox=False must be preserved against LE3's Skybox=True.");
            Assert.AreEqual(0f, dSky.GetProperty<FloatProperty>("LightEnv_BouncedLightBrightness").Value);

            var dBareSky = dest.FindExport("Sky_Bare");
            Assert.IsTrue(dBareSky.GetProperty<BoolProperty>("UseDirectLightMap").Value);
            Assert.IsTrue(dBareSky.GetProperty<StructProperty>("LightingChannels").GetProp<BoolProperty>("Static").Value);

            var dSpot = dest.FindExport("Spot_0");
            Assert.IsTrue(dSpot.GetProperty<BoolProperty>("UseDirectLightMap").Value);
            Assert.IsTrue(dSpot.GetProperty<StructProperty>("LightingChannels").GetProp<BoolProperty>("CompositeDynamic").Value);
            Assert.AreEqual("LAC_STATIC_AFFECTING", dSpot.GetProperty<EnumProperty>("LightAffectsClassification").Value.Name);

            var dPoint = dest.FindExport("Point_0");
            Assert.IsTrue(dPoint.GetProperty<BoolProperty>("UseDirectLightMap").Value);
            Assert.AreEqual("LAC_STATIC_AFFECTING", dPoint.GetProperty<EnumProperty>("LightAffectsClassification").Value.Name);

            var dDir = dest.FindExport("Dir_0");
            Assert.IsTrue(dDir.GetProperty<BoolProperty>("UseDirectLightMap").Value);
            Assert.AreEqual("LAC_USER_SELECTED", dDir.GetProperty<EnumProperty>("LightAffectsClassification").Value.Name);

            var dSmc = dest.FindExport("SMC_0");
            Assert.IsTrue(dSmc.GetProperty<BoolProperty>("bForceDirectLightMap").Value);
        }

        [TestMethod]
        public void OrderDonorFilesPrefersOfficialOverModAndExcludesDestination()
        {
            var donors = new[]
            {
                @"BioGame\DLC\DLC_MOD_ProjectVariety\CookedPCConsole\BioA_Omg02A_800_Marketplace.pcc",
                @"BioGame\CookedPCConsole\BioA_Gth002_BSP.pcc",
                @"BioGame\DLC\DLC_MOD_LE2Hubs\CookedPCConsole\BioA_OmgHub2.pcc",
                @"BioGame\DLC\DLC_EXP_Pack002\CookedPCConsole\BioA_Omg001.pcc"
            };

            var ordered = EntryImporter.OrderDonorFiles(
                donors,
                @"C:\Game\ME3\BioGame\DLC\DLC_MOD_LE2Hubs\CookedPCConsole\BioA_OmgHub2.pcc",
                @"C:\Game\ME3",
                out bool hasOfficial);

            Assert.IsTrue(hasOfficial);
            Assert.HasCount(3, ordered);
            Assert.AreEqual(@"BioGame\CookedPCConsole\BioA_Gth002_BSP.pcc", ordered[0]);
            Assert.AreEqual(@"BioGame\DLC\DLC_EXP_Pack002\CookedPCConsole\BioA_Omg001.pcc", ordered[1]);
            Assert.AreEqual(@"BioGame\DLC\DLC_MOD_ProjectVariety\CookedPCConsole\BioA_Omg02A_800_Marketplace.pcc", ordered[2]);

            var modOnly = EntryImporter.OrderDonorFiles(
                [@"BioGame\DLC\DLC_MOD_ProjectVariety\CookedPCConsole\BioA_Omg02A_800_Marketplace.pcc"],
                @"C:\Game\ME3\BioGame\DLC\DLC_MOD_LE2Hubs\CookedPCConsole\BioA_OmgHub2.pcc",
                @"C:\Game\ME3",
                out bool hasOfficialModOnly);
            Assert.IsFalse(hasOfficialModOnly);
            Assert.HasCount(1, modOnly);
        }

        [TestMethod]
        public void SameGameDonorPortDoesNotSwapChildDependenciesFromOtherCachedDonor()
        {
            GlobalTest.Init();
            string tempDir = Path.Combine(Path.GetTempPath(), "LEX_DonorChainTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string officialDir = Path.Combine(tempDir, "BioGame", "CookedPCConsole");
                string modDir = Path.Combine(tempDir, "BioGame", "DLC", "DLC_MOD_TestMod", "CookedPCConsole");
                Directory.CreateDirectory(officialDir);
                Directory.CreateDirectory(modDir);

                string officialPath = Path.Combine(officialDir, "OfficialDonor.pcc");
                string modPath = Path.Combine(modDir, "ModDonor.pcc");

                // Official LE3 donor has Child -> Parent -> OfficialBase
                using (var official = MEPackageHandler.CreateMemoryEmptyPackage(officialPath, MEGame.LE3))
                {
                    var pkg = official.CreateExport("DoorPkg", "Package", indexed: false);
                    var officialBase = official.CreateExport("Opaque_Standard_MM", "Material", parent: pkg, indexed: false);
                    officialBase.WriteBinary(Material.Create());
                    var parentMic = official.CreateExport("Door02_INST", "MaterialInstanceConstant", parent: pkg, indexed: false);
                    parentMic.WriteProperty(new ObjectProperty(officialBase.UIndex, "Parent"));
                    var childMic = official.CreateExport("Door01_INST", "MaterialInstanceConstant", parent: pkg, indexed: false);
                    childMic.WriteProperty(new ObjectProperty(parentMic.UIndex, "Parent"));
                    official.Save(officialPath, false);
                }

                // Mod LE3 donor has Door02_INST re-parented to a different base material
                using (var mod = MEPackageHandler.CreateMemoryEmptyPackage(modPath, MEGame.LE3))
                {
                    var pkg = mod.CreateExport("DoorPkg", "Package", indexed: false);
                    var modBase = mod.CreateExport("Opaque_MM", "Material", parent: pkg, indexed: false);
                    modBase.WriteBinary(Material.Create());
                    var parentMic = mod.CreateExport("Door02_INST", "MaterialInstanceConstant", parent: pkg, indexed: false);
                    parentMic.WriteProperty(new ObjectProperty(modBase.UIndex, "Parent"));
                    mod.Save(modPath, false);
                }

                // Build an ObjectInstanceDB where ModDonor is listed alongside OfficialDonor for Door02_INST
                var db = ObjectInstanceDB.CreateEmpty(MEGame.LE3);
                using (var modRead = MEPackageHandler.OpenMEPackage(modPath))
                    db.AddFileToDB(modRead, modPath);
                using (var offRead = MEPackageHandler.OpenMEPackage(officialPath))
                    db.AddFileToDB(offRead, officialPath);

                using var cache = new PackageCache();
                // Pre-cache ModDonor (simulating an earlier mod-only asset opening it)
                cache.GetCachedPackage(modPath);

                // Port Door01_INST from LE2 into LE3 with TargetGameDonorDB
                using var le2Source = MEPackageHandler.CreateMemoryEmptyPackage("LE2Src.pcc", MEGame.LE2);
                var le2Pkg = le2Source.CreateExport("DoorPkg", "Package", indexed: false);
                var le2Child = le2Source.CreateExport("Door01_INST", "MaterialInstanceConstant", parent: le2Pkg, indexed: false);

                using var dest = MEPackageHandler.CreateMemoryEmptyPackage(Path.Combine(tempDir, "Dest.pcc"), MEGame.LE3);
                var rop = new RelinkerOptionsPackage(cache) { IsCrossGame = true, TargetGameDonorDB = db };
                EntryImporter.ImportAndRelinkEntries(EntryImporter.PortingOption.CloneAllDependencies, le2Child, dest, null, true, rop, out _);

                var destDoor02 = dest.FindExport("DoorPkg.Door02_INST");
                Assert.IsNotNull(destDoor02);
                var parentRef = dest.GetEntry(destDoor02.GetProperty<ObjectProperty>("Parent").Value);
                Assert.AreEqual("DoorPkg.Opaque_Standard_MM", parentRef?.InstancedFullPath,
                    "Donor's own Door02_INST -> Opaque_Standard_MM chain must stay intact rather than being swapped for the cached mod donor.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [TestMethod]
        public void ImportExportUnderPackageImportPromotesParentToForcedExport()
        {
            GlobalTest.Init();
            using var source = MEPackageHandler.CreateMemoryEmptyPackage("Src.pcc", MEGame.LE2);
            var srcPkg = source.CreatePackageExport("BioG_VfxMaterials", forcedExport: true);
            var srcMat = source.CreateExport("Water_Puddle", "DecalMaterial", parent: srcPkg, indexed: false);
            srcMat.WriteBinary(Material.Create());

            using var dest = MEPackageHandler.CreateMemoryEmptyPackage("Dest.pcc", MEGame.LE3);
            var existingImportPkg = (ImportEntry)dest.CreatePackageImport("BioG_VfxMaterials");

            var rop = new RelinkerOptionsPackage();
            var imported = (ExportEntry)EntryImporter.ImportExport(dest, srcMat, existingImportPkg.UIndex, rop);

            Assert.IsGreaterThan(0, imported.idxLink, "Export must not have a negative idxLink (ImportEntry parent).");
            Assert.IsTrue(imported.IsForcedExport);
            Assert.AreEqual("BioG_VfxMaterials.Water_Puddle", imported.InstancedFullPath);

            var promotedPkg = dest.FindExport("BioG_VfxMaterials", "Package");
            Assert.IsNotNull(promotedPkg);
            Assert.IsTrue(promotedPkg.IsForcedExport);
            Assert.AreEqual(promotedPkg.UIndex, imported.idxLink);
            Assert.IsNull(dest.FindImport("BioG_VfxMaterials"), "Replaced Package import must not remain as a duplicate.");
        }

        [TestMethod]
        public void ImportExportUnderNestedPackageImportReparentsSiblingImportsAndUpdatesCrossMap()
        {
            GlobalTest.Init();
            using var source = MEPackageHandler.CreateMemoryEmptyPackage("Src.pcc", MEGame.LE2);
            var srcRoot = source.CreatePackageExport("BioVFX_Z_TEXTURES", forcedExport: true);
            var srcSub = source.CreatePackageExport("Generic", parent: srcRoot, forcedExport: true);
            var srcTex = source.CreateExport("fx_Drop", "Texture2D", parent: srcSub, indexed: false);

            using var dest = MEPackageHandler.CreateMemoryEmptyPackage("Dest.pcc", MEGame.LE3);
            var impRoot = (ImportEntry)dest.CreatePackageImport("BioVFX_Z_TEXTURES");
            var impSub = (ImportEntry)dest.CreatePackageImport("Generic", parent: impRoot);
            var siblingImp = (ImportEntry)dest.CreateImport("Texture2D", "fx_Dust03_Cbad", parent: impSub);

            var rop = new RelinkerOptionsPackage();
            rop.CrossPackageMap[srcRoot] = impRoot;
            rop.CrossPackageMap[srcSub] = impSub;

            var imported = (ExportEntry)EntryImporter.ImportExport(dest, srcTex, impSub.UIndex, rop);

            var expRoot = dest.FindExport("BioVFX_Z_TEXTURES", "Package");
            var expSub = dest.FindExport("BioVFX_Z_TEXTURES.Generic", "Package");
            Assert.IsNotNull(expRoot);
            Assert.IsNotNull(expSub);
            Assert.IsTrue(expRoot.IsForcedExport);
            Assert.IsTrue(expSub.IsForcedExport);
            Assert.AreEqual(expRoot.UIndex, expSub.idxLink);
            Assert.AreEqual(expSub.UIndex, imported.idxLink);
            Assert.AreEqual(expSub.UIndex, siblingImp.idxLink, "Sibling imports must be reparented onto the promoted Package export.");
            Assert.AreEqual("BioVFX_Z_TEXTURES.Generic.fx_Dust03_Cbad", siblingImp.InstancedFullPath);
            Assert.AreSame(expRoot, rop.CrossPackageMap[srcRoot]);
            Assert.AreSame(expSub, rop.CrossPackageMap[srcSub]);
            Assert.IsTrue(dest.Exports.All(e => e.idxLink >= 0), "No export should retain a negative idxLink.");
            Assert.IsNull(dest.FindImport("BioVFX_Z_TEXTURES"));
            Assert.IsNull(dest.FindImport("BioVFX_Z_TEXTURES.Generic"));
        }

        private IMEPackage GenerateBlankPackage(MEGame game)
        {
            return MEPackageHandler.OpenMEPackageFromStream(MEPackageHandler.CreateEmptyLevelStream("LECTest", game));
        }
    }
}
