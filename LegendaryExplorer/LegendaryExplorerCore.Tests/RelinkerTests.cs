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

        private IMEPackage GenerateBlankPackage(MEGame game)
        {
            return MEPackageHandler.OpenMEPackageFromStream(MEPackageHandler.CreateEmptyLevelStream("LECTest", game));
        }
    }
}
