using System;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.TLK;
using LegendaryExplorerCore.TLK.ME2ME3;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests
{
    [TestClass]
    public class MELoadedDLCTests
    {
        [TestMethod]
        public void GetAllDLCFolders_IncludesDisabledDLC()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_MELoadedDLCTests_{Guid.NewGuid():N}");
            string dlcRoot = Path.Combine(tempRoot, "BioGame", "DLC");
            string enabledDLC = Path.Combine(dlcRoot, "DLC_MOD_Enabled");
            string disabledDLC = Path.Combine(dlcRoot, "offDLC_MOD_ProjectVariety");
            string unrelatedFolder = Path.Combine(dlcRoot, "Backup");

            try
            {
                Directory.CreateDirectory(enabledDLC);
                Directory.CreateDirectory(disabledDLC);
                Directory.CreateDirectory(unrelatedFolder);

                string[] folderNames = MELoadedDLC.GetAllDLCFolders(MEGame.ME3, tempRoot)
                    .Select(Path.GetFileName)
                    .ToArray();

                CollectionAssert.AreEquivalent(new[] { Path.GetFileName(enabledDLC), Path.GetFileName(disabledDLC) }, folderNames);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }

        [TestMethod]
        public void ResolveToggledDLCFilePath_UsesDisabledEquivalentOfSavedPath()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_MELoadedDLCTests_{Guid.NewGuid():N}");
            string oldPath = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_MOD_ProjectVariety", "CookedPCConsole", "DLC_MOD_ProjectVariety_INT.tlk");
            string currentPath = Path.Combine(tempRoot, "BioGame", "DLC", "offDLC_MOD_ProjectVariety", "CookedPCConsole", "DLC_MOD_ProjectVariety_INT.tlk");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(currentPath)!);
                File.WriteAllBytes(currentPath, []);

                Assert.AreEqual(currentPath, MELoadedDLC.ResolveToggledDLCFilePath(oldPath), true);
                Assert.AreEqual(currentPath, MELoadedDLC.ResolveToggledDLCFilePath(currentPath), true);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }

        [TestMethod]
        public void TLKSystem_LoadTLKs_LoadsDisabledDLCUsingLogicalName()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_MELoadedDLCTests_{Guid.NewGuid():N}");
            string cookedPath = Path.Combine(tempRoot, "BioGame", "DLC", "offDLC_MOD_ProjectVariety", "CookedPCConsole");
            string tlkPath = Path.Combine(cookedPath, "DLC_MOD_ProjectVariety_INT.tlk");

            try
            {
                Directory.CreateDirectory(cookedPath);
                var mount = new MountFile(MEGame.LE3)
                {
                    MountPriority = 5000,
                    MountFlags = new MountFlag(EME3MountFileFlag.LoadsInSingleplayer),
                    TLKID = 123456
                };
                mount.WriteMountFile(Path.Combine(cookedPath, "Mount.dlc"));
                HuffmanCompression.SaveToTlkFile(tlkPath, [new TLKStringRef(123456, "Project Variety")]);

                var tlks = TLKSystem.LoadTLKs(MEGame.LE3, MELocalization.INT, true, tempRoot);

                Assert.HasCount(1, tlks);
                Assert.AreEqual("Project Variety", tlks[0].FindDataById(123456, noQuotes: true));
                Assert.AreEqual(tlkPath, tlks[0].Source, true);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }

        [TestMethod]
        public void TLKSystem_LoadTLKs_MatchesME2ModuleForDisabledDLC()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_MELoadedDLCTests_{Guid.NewGuid():N}");
            string cookedPath = Path.Combine(tempRoot, "BioGame", "DLC", "offDLC_MOD_ProjectVariety", "CookedPC");
            string tlkPath = Path.Combine(cookedPath, "DLC_5000_INT.tlk");

            try
            {
                Directory.CreateDirectory(cookedPath);
                var mount = new MountFile(MEGame.ME2)
                {
                    MountPriority = 5000,
                    MountFlags = new MountFlag(EME2MountFileFlag.SaveFileDependency),
                    TLKID = 123456,
                    ME2Only_DLCFolderName = "DLC_MOD_ProjectVariety",
                    ME2Only_DLCHumanName = "Project Variety"
                };
                mount.WriteMountFile(Path.Combine(cookedPath, "Mount.dlc"));
                File.WriteAllText(Path.Combine(cookedPath, "BIOEngine.ini"),
                    "[Engine.DLCModules]\r\nDLC_MOD_ProjectVariety=5000\r\n");
                HuffmanCompression.SaveToTlkFile(tlkPath, [new TLKStringRef(123456, "Project Variety")]);

                var tlks = TLKSystem.LoadTLKs(MEGame.ME2, MELocalization.INT, true, tempRoot);

                Assert.HasCount(1, tlks);
                Assert.AreEqual("Project Variety", tlks[0].FindDataById(123456, noQuotes: true));
                Assert.AreEqual(tlkPath, tlks[0].Source, true);
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }

        [TestMethod]
        public void GetAllGameFiles_IncludeTfcDoesNotReuseNonTfcCache()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), $"LEX_MELoadedFilesTfcCache_{Guid.NewGuid():N}");
            string baseCooked = Path.Combine(tempRoot, "BioGame", "CookedPCConsole");
            string dlcCooked = Path.Combine(tempRoot, "BioGame", "DLC", "DLC_MOD_Test", "CookedPCConsole");
            string basePcc = Path.Combine(baseCooked, "BIOG_HMF_ARM_CTH_R.pcc");
            string baseTfc = Path.Combine(baseCooked, "CharTextures2.tfc");
            string dlcPcc = Path.Combine(dlcCooked, "PV_CerJcbMaster.pcc");

            try
            {
                Directory.CreateDirectory(baseCooked);
                Directory.CreateDirectory(dlcCooked);
                File.WriteAllBytes(basePcc, []);
                File.WriteAllBytes(baseTfc, []);
                File.WriteAllBytes(dlcPcc, []);
                var mount = new MountFile(MEGame.LE3)
                {
                    MountPriority = 5000,
                    MountFlags = new MountFlag(EME3MountFileFlag.LoadsInSingleplayer),
                    TLKID = 123456
                };
                mount.WriteMountFile(Path.Combine(dlcCooked, "Mount.dlc"));

                MELoadedFiles.InvalidateCaches();

                // First call without TFCs (as AssetDatabaseFilePathResolver does) must not poison subsequent TFC lookups.
                var withoutTfc = MELoadedFiles.GetAllGameFiles(tempRoot, MEGame.LE3, forceReload: false, includeTFC: false);
                Assert.IsFalse(withoutTfc.Any(p => p.EndsWith(".tfc", StringComparison.OrdinalIgnoreCase)));
                Assert.IsTrue(withoutTfc.Any(p => string.Equals(p, basePcc, StringComparison.OrdinalIgnoreCase)));

                var withTfc = MELoadedFiles.GetAllGameFiles(tempRoot, MEGame.LE3, forceReload: false, includeTFC: true);
                Assert.IsTrue(withTfc.Any(p => string.Equals(p, baseTfc, StringComparison.OrdinalIgnoreCase)));

                // A DLC package referencing a base-game TFC must still resolve it after a non-TFC traversal.
                string resolvedTfc = Texture2D.FindTextureArchive(MEGame.LE3, "CharTextures2", tempRoot, null, dlcPcc);
                Assert.AreEqual(baseTfc, resolvedTfc, ignoreCase: true);

                // Calling includeTFC: false again should still exclude TFCs from its cached result.
                var withoutTfcAgain = MELoadedFiles.GetAllGameFiles(tempRoot, MEGame.LE3, forceReload: false, includeTFC: false);
                Assert.IsFalse(withoutTfcAgain.Any(p => p.EndsWith(".tfc", StringComparison.OrdinalIgnoreCase)));
            }
            finally
            {
                MELoadedFiles.InvalidateCaches();
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
        }
    }
}
