using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Textures;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorerCore.Tests;

[TestClass]
public class TFCEditorServiceTests
{
    [TestMethod]
    public void DetectDefaultScanFolder_FindsDlcRootAndFallsBackToParent()
    {
        string root = NewDirectory();
        try
        {
            string dlcDir = Path.Combine(root, "DLC_MOD_Test");
            string cookedDir = Path.Combine(dlcDir, "CookedPCConsole");
            Directory.CreateDirectory(cookedDir);
            string dlcTfc = Path.Combine(cookedDir, "Textures_DLC_MOD_Test.tfc");
            File.WriteAllBytes(dlcTfc, Guid.NewGuid().ToByteArray());

            Assert.AreEqual(dlcDir, TFCEditorService.DetectDefaultScanFolder(dlcTfc));

            string looseDir = Path.Combine(root, "LooseWork");
            Directory.CreateDirectory(looseDir);
            string looseTfc = Path.Combine(looseDir, "Loose.tfc");
            File.WriteAllBytes(looseTfc, Guid.NewGuid().ToByteArray());

            Assert.AreEqual(looseDir, TFCEditorService.DetectDefaultScanFolder(looseTfc));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void DetectDefaultScanFolders_IncludesAllSiblingLiveDlcModFoldersAndSkipsDisabledAndOfficial()
    {
        string root = NewDirectory();
        try
        {
            string dlcRoot = Path.Combine(root, "DLC");
            string pv1 = Path.Combine(dlcRoot, "DLC_MOD_ProjectVariety");
            string pv2 = Path.Combine(dlcRoot, "DLC_MOD_ProjectVariety2");
            string egm = Path.Combine(dlcRoot, "DLC_MOD_EGM");
            string disabled = Path.Combine(dlcRoot, "offDLC_MOD_Disabled");
            string official = Path.Combine(dlcRoot, "DLC_EXP_Pack003");
            foreach (string d in new[] { pv1, pv2, egm, disabled, official })
                Directory.CreateDirectory(Path.Combine(d, "CookedPCConsole"));

            string tfc = Path.Combine(pv1, "CookedPCConsole", "Textures_DLC_MOD_ProjectVariety.tfc");
            File.WriteAllBytes(tfc, Guid.NewGuid().ToByteArray());

            var detected = TFCEditorService.DetectDefaultScanFolders(tfc);
            Assert.AreEqual(3, detected.Count);
            Assert.AreEqual(pv1, detected[0]); // Primary comes first
            CollectionAssert.Contains(detected, pv2);
            CollectionAssert.Contains(detected, egm);
            CollectionAssert.DoesNotContain(detected, disabled);
            CollectionAssert.DoesNotContain(detected, official);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CreateBackup_PreservesOriginalTfcAndPccsWithoutClobberingExistingBak()
    {
        GlobalTest.Init();
        string root = NewDirectory();
        try
        {
            string dlcDir = Path.Combine(root, "DLC_MOD_BackupTest");
            string cookedDir = Path.Combine(dlcDir, "CookedPCConsole");
            Directory.CreateDirectory(cookedDir);

            string tfcPath = Path.Combine(cookedDir, "Textures_DLC_MOD_BackupTest.tfc");
            File.WriteAllBytes(tfcPath, Guid.NewGuid().ToByteArray());

            string pkgPath = Path.Combine(cookedDir, "BioA_Bak.pcc");
            CreatePackageWithExternalTexture(pkgPath, "Tex_Bak", 0x19, tfcPath, size: 128);
            AppendBytes(tfcPath, Enumerable.Repeat((byte)0x99, 4096).ToArray());

            byte[] originalTfcBytes = File.ReadAllBytes(tfcPath);
            TFCScanResult scan = TFCEditorService.ScanTfc(tfcPath, [dlcDir]);
            TFCCleanResult clean1 = TFCEditorService.CleanUnusedNoPccEdits(scan, zeroInteriorGaps: true, updateToc: false, createBackup: true);

            Assert.IsNotNull(clean1.BackupTfcPath);
            Assert.AreEqual(tfcPath + ".bak", clean1.BackupTfcPath);
            CollectionAssert.AreEqual(originalTfcBytes, File.ReadAllBytes(clean1.BackupTfcPath));

            // Second backup must NOT overwrite the original .bak!
            AppendBytes(tfcPath, Enumerable.Repeat((byte)0x88, 1024).ToArray());
            TFCScanResult scan2 = TFCEditorService.ScanTfc(tfcPath, [dlcDir]);
            TFCCleanResult clean2 = TFCEditorService.CleanUnusedNoPccEdits(scan2, zeroInteriorGaps: true, updateToc: false, createBackup: true);
            Assert.IsNotNull(clean2.BackupTfcPath);
            Assert.AreNotEqual(clean1.BackupTfcPath, clean2.BackupTfcPath);
            CollectionAssert.AreEqual(originalTfcBytes, File.ReadAllBytes(clean1.BackupTfcPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ScanAndCleanNoPccEdits_TruncatesTailZeroesInteriorAndLeavesPccsUntouched()
    {
        GlobalTest.Init();
        string root = NewDirectory();
        try
        {
            string dlcDir = Path.Combine(root, "DLC_MOD_CleanTest");
            string cookedDir = Path.Combine(dlcDir, "CookedPCConsole");
            string patchDir = Path.Combine(root, "PatchFolder");
            Directory.CreateDirectory(cookedDir);
            Directory.CreateDirectory(patchDir);

            string tfcPath = Path.Combine(cookedDir, "Textures_DLC_MOD_CleanTest.tfc");
            Guid tfcGuid = Guid.NewGuid();
            File.WriteAllBytes(tfcPath, tfcGuid.ToByteArray());

            // Texture A stored at offset 16 (in DLC folder)
            string pkgAPath = Path.Combine(cookedDir, "BioA_Main.pcc");
            byte[] expectedA = CreatePackageWithExternalTexture(pkgAPath, "Tex_A", 0x21, tfcPath);

            // Inject 4096 bytes of non-zero dead interior garbage into the TFC
            long gapStart = new FileInfo(tfcPath).Length;
            byte[] interiorGarbage = Enumerable.Repeat((byte)0xAB, 4096).ToArray();
            AppendBytes(tfcPath, interiorGarbage);

            // Texture B stored after the gap (in separate PatchFolder!)
            string pkgBPath = Path.Combine(patchDir, "BioA_Patch.pcc");
            byte[] expectedB = CreatePackageWithExternalTexture(pkgBPath, "Tex_B", 0x57, tfcPath);
            long endOfUsed = new FileInfo(tfcPath).Length;

            // Inject 8192 bytes of trailing dead garbage
            byte[] trailingGarbage = Enumerable.Repeat((byte)0xCD, 8192).ToArray();
            AppendBytes(tfcPath, trailingGarbage);

            byte[] pkgABytesBefore = File.ReadAllBytes(pkgAPath);
            byte[] pkgBBytesBefore = File.ReadAllBytes(pkgBPath);

            // Scan across both live DLC folder and extra PatchFolder
            TFCScanResult scan = TFCEditorService.ScanTfc(tfcPath, [dlcDir, patchDir]);
            Assert.AreEqual(tfcGuid, scan.TfcGuid);
            Assert.AreEqual(2, scan.ScannedPackageCount);
            Assert.AreEqual(2, scan.Textures.Count);
            Assert.AreEqual(1, scan.InteriorGapCount);
            Assert.AreEqual(4096, scan.InteriorUnusedBytes);
            Assert.AreEqual(4096, scan.InteriorNonZeroUnusedBytes);
            Assert.AreEqual(8192, scan.TrailingUnusedBytes);
            Assert.AreEqual(endOfUsed, scan.EndOfUsedData);
            Assert.IsFalse(scan.HasOverlappingChunks);
            Assert.IsFalse(scan.HasUnreadablePackages);

            // Option 1: Clean without modifying PCCs (truncate tail + zero-fill interior gap)
            TFCCleanResult clean = TFCEditorService.CleanUnusedNoPccEdits(scan, zeroInteriorGaps: true, updateToc: false);
            Assert.AreEqual(endOfUsed, clean.NewSize);
            Assert.AreEqual(8192, clean.TruncatedBytes);
            Assert.AreEqual(4096, clean.ZeroedInteriorBytes);

            // PCC files MUST be byte-for-byte identical
            CollectionAssert.AreEqual(pkgABytesBefore, File.ReadAllBytes(pkgAPath));
            CollectionAssert.AreEqual(pkgBBytesBefore, File.ReadAllBytes(pkgBPath));

            // Rescan confirms 0 trailing unused and 0 non-zero interior bytes
            TFCScanResult afterScan = TFCEditorService.ScanTfc(tfcPath, [dlcDir, patchDir]);
            Assert.AreEqual(0, afterScan.TrailingUnusedBytes);
            Assert.AreEqual(4096, afterScan.InteriorUnusedBytes);
            Assert.AreEqual(0, afterScan.InteriorNonZeroUnusedBytes);

            // Both textures still decode byte-for-byte identically
            CollectionAssert.AreEqual(expectedA, ReadTopMipBytes(pkgAPath, "Tex_A", tfcPath));
            CollectionAssert.AreEqual(expectedB, ReadTopMipBytes(pkgBPath, "Tex_B", tfcPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CompactInPlace_TailPack_MovesOnlyTailIntoGapAndLeavesUnaffectedPccsUntouched()
    {
        GlobalTest.Init();
        string root = NewDirectory();
        try
        {
            string dlcDir = Path.Combine(root, "DLC_MOD_TailPack");
            string cookedDir = Path.Combine(dlcDir, "CookedPCConsole");
            Directory.CreateDirectory(cookedDir);

            string tfcPath = Path.Combine(cookedDir, "Textures_DLC_MOD_TailPack.tfc");
            Guid tfcGuid = Guid.NewGuid();
            File.WriteAllBytes(tfcPath, tfcGuid.ToByteArray());

            // Texture A at the start of the TFC (should NOT move!)
            string pkgAPath = Path.Combine(cookedDir, "BioA_Keep.pcc");
            byte[] expectedA = CreatePackageWithExternalTexture(pkgAPath, "Tex_Keep", 0x33, tfcPath, size: 128);

            // Large interior gap (big enough to hold all external mips of Texture B)
            AppendBytes(tfcPath, Enumerable.Repeat((byte)0xEE, 100_000).ToArray());

            // Texture B at the tail of the TFC (should move into the gap!)
            string pkgBPath = Path.Combine(cookedDir, "BioA_Tail.pcc");
            byte[] expectedB = CreatePackageWithExternalTexture(pkgBPath, "Tex_Tail", 0x66, tfcPath, size: 128);

            // Trailing garbage
            AppendBytes(tfcPath, Enumerable.Repeat((byte)0xFF, 20_000).ToArray());

            byte[] pkgABefore = File.ReadAllBytes(pkgAPath);
            long sizeBefore = new FileInfo(tfcPath).Length;

            TFCScanResult scan = TFCEditorService.ScanTfc(tfcPath, [dlcDir]);
            TFCCompactPlan tailPlan = TFCEditorService.PlanCompaction(scan, TFCCompactStrategy.TailPack);

            Assert.IsTrue(tailPlan.BytesSaved >= 120_000, $"Expected >= 120000 bytes saved, got {tailPlan.BytesSaved}");
            Assert.AreEqual(1, tailPlan.AffectedPackages.Count);
            Assert.IsTrue(string.Equals(pkgBPath, tailPlan.AffectedPackages[0], StringComparison.OrdinalIgnoreCase));

            TFCCompactResult result = TFCEditorService.CompactInPlace(scan, tailPlan, zeroRemainingGaps: true, updateToc: false);
            Assert.AreEqual(1, result.ModifiedPackageCount);
            Assert.IsTrue(result.NewSize < sizeBefore - 110_000);

            // PkgA was NOT modified at all!
            CollectionAssert.AreEqual(pkgABefore, File.ReadAllBytes(pkgAPath));

            // TFC GUID is preserved
            using (var fs = File.OpenRead(tfcPath))
                Assert.AreEqual(tfcGuid, fs.ReadGuid());

            // Both textures decode identically after Tail-Pack
            CollectionAssert.AreEqual(expectedA, ReadTopMipBytes(pkgAPath, "Tex_Keep", tfcPath));
            CollectionAssert.AreEqual(expectedB, ReadTopMipBytes(pkgBPath, "Tex_Tail", tfcPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CompactInPlace_FullCompactWithDedup_EliminatesAllGapsAndUpdatesPatchFolder()
    {
        GlobalTest.Init();
        string root = NewDirectory();
        try
        {
            string dlcDir = Path.Combine(root, "DLC_MOD_FullCompact");
            string cookedDir = Path.Combine(dlcDir, "CookedPCConsole");
            string patchDir = Path.Combine(root, "ExternalPatch");
            Directory.CreateDirectory(cookedDir);
            Directory.CreateDirectory(patchDir);

            string tfcPath = Path.Combine(cookedDir, "Textures_DLC_MOD_FullCompact.tfc");
            Guid tfcGuid = Guid.NewGuid();
            File.WriteAllBytes(tfcPath, tfcGuid.ToByteArray());

            // Inject leading dead space right after GUID header
            AppendBytes(tfcPath, Enumerable.Repeat((byte)0x11, 5000).ToArray());

            string pkgMainPath = Path.Combine(cookedDir, "BioA_One.pcc");
            byte[] expectedMain = CreatePackageWithExternalTexture(pkgMainPath, "Tex_Dup", 0x42, tfcPath, size: 128);

            // Inject middle gap
            AppendBytes(tfcPath, Enumerable.Repeat((byte)0x22, 7000).ToArray());

            // Identical texture payload in an external patch folder (different offset -> deduplicatable!)
            string pkgPatchPath = Path.Combine(patchDir, "BioA_PatchDup.pcc");
            byte[] expectedPatch = CreatePackageWithExternalTexture(pkgPatchPath, "Tex_DupPatch", 0x42, tfcPath, size: 128);

            TFCScanResult scan = TFCEditorService.ScanTfc(tfcPath, [dlcDir, patchDir]);
            TFCCompactPlan dedupPlan = TFCEditorService.PlanCompaction(scan, TFCCompactStrategy.FullCompact, deduplicateIdenticalChunks: true);

            Assert.IsTrue(dedupPlan.DeduplicatedChunkCount > 0);
            Assert.AreEqual(0, dedupPlan.RemainingInteriorUnusedBytes);
            Assert.AreEqual(2, dedupPlan.AffectedPackages.Count);

            TFCCompactResult result = TFCEditorService.CompactInPlace(scan, dedupPlan, zeroRemainingGaps: true, updateToc: false);
            Assert.AreEqual(2, result.ModifiedPackageCount);

            // Rescan confirms zero unused bytes anywhere
            TFCScanResult rescan = TFCEditorService.ScanTfc(tfcPath, [dlcDir, patchDir]);
            Assert.AreEqual(tfcGuid, rescan.TfcGuid);
            Assert.AreEqual(0, rescan.TotalUnusedBytes);
            Assert.AreEqual(1, rescan.PhysicalChunks.Count / (rescan.Textures[0].TfcMipCount));

            CollectionAssert.AreEqual(expectedMain, ReadTopMipBytes(pkgMainPath, "Tex_Dup", tfcPath));
            CollectionAssert.AreEqual(expectedPatch, ReadTopMipBytes(pkgPatchPath, "Tex_DupPatch", tfcPath));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void ExtractEntryToFile_ExtractsTextureFromExplicitTfcForSeparatePatchFolder()
    {
        GlobalTest.Init();
        string root = NewDirectory();
        try
        {
            string dlcDir = Path.Combine(root, "DLC_MOD_Extract");
            string cookedDir = Path.Combine(dlcDir, "CookedPCConsole");
            string patchDir = Path.Combine(root, "PatchOnly");
            string outDir = Path.Combine(root, "Out");
            Directory.CreateDirectory(cookedDir);
            Directory.CreateDirectory(patchDir);

            string tfcPath = Path.Combine(cookedDir, "Textures_DLC_MOD_Extract.tfc");
            File.WriteAllBytes(tfcPath, Guid.NewGuid().ToByteArray());

            string patchPkg = Path.Combine(patchDir, "BioA_PatchOnly.pcc");
            CreatePackageWithExternalTexture(patchPkg, "Tex_ExtractMe", 0x7A, tfcPath, size: 128);

            TFCScanResult scan = TFCEditorService.ScanTfc(tfcPath, [dlcDir, patchDir]);
            Assert.AreEqual(1, scan.Textures.Count);

            string pngPath = Path.Combine(outDir, "Tex_ExtractMe.png");
            TFCEditorService.ExtractEntryToFile(scan.Textures[0], tfcPath, pngPath);
            Assert.IsTrue(File.Exists(pngPath));
            Assert.IsTrue(new FileInfo(pngPath).Length > 0);

            var batch = TFCEditorService.ExtractEntriesBatch(scan.Textures, tfcPath, Path.Combine(outDir, "Batch"), ".dds");
            Assert.AreEqual(1, batch.ExtractedCount);
            Assert.AreEqual(0, batch.Failures.Count);
            Assert.IsTrue(File.Exists(Path.Combine(outDir, "Batch", "Tex_ExtractMe.dds")));
        }
        finally { Directory.Delete(root, true); }
    }

    private static byte[] CreatePackageWithExternalTexture(string packagePath, string texName, byte seed, string tfcPath, int size = 256)
    {
        using var package = MEPackageHandler.CreateMemoryEmptyPackage(packagePath, MEGame.LE3);
        var export = package.CreateExport(texName, "Texture2D", indexed: false);
        export.WriteProperties([
            new EnumProperty("PF_G8", "EPixelFormat", package.Game, "Format"),
            new BoolProperty(false, "SRGB"),
            new BoolProperty(true, "NeverStream"),
            new IntProperty(size, "SizeX"),
            new IntProperty(size, "SizeY"),
            new IntProperty(3, "MipTailBaseIdx")
        ]);

        int mipCount = 0;
        for (int s = size; s >= 1; s >>= 1) mipCount++;
        var binary = new UTexture2D
        {
            TextureGuid = Guid.NewGuid(),
            Mips = Enumerable.Range(0, mipCount).Select(i =>
            {
                int dim = size >> i;
                byte[] pixels = new byte[dim * dim];
                for (int p = 0; p < pixels.Length; p++)
                    pixels[p] = (byte)((seed + i * 17 + p * 3) & 0xFF);
                return new UTexture2D.Texture2DMipMap(pixels, dim, dim);
            }).ToList()
        };
        byte[] topMipPixels = binary.Mips[0].Mip.ToArray();
        export.WriteBinary(binary);

        int moved = TextureCacheMover.MoveToCache(export, tfcPath);
        Assert.IsTrue(moved > 0, "Expected at least one mip to move to TFC");
        package.Save(packagePath);
        return topMipPixels;
    }

    private static byte[] ReadTopMipBytes(string packagePath, string exportName, string tfcPath)
    {
        using var pkg = MEPackageHandler.OpenMEPackage(packagePath, forceLoadFromDisk: true);
        var exp = pkg.Exports.First(e => e.ObjectName.Instanced == exportName);
        var t2d = new Texture2D(exp);
        return TFCEditorService.ReadMipFromExplicitTfc(t2d.GetTopMip(), pkg.Game, tfcPath);
    }

    private static void AppendBytes(string filePath, byte[] bytes)
    {
        using var fs = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.None);
        fs.Write(bytes);
    }

    private static string NewDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "TFCEditorTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
