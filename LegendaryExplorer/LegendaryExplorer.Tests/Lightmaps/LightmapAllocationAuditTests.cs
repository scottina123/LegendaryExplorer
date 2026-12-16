using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Lightmaps.Game;
using LegendaryExplorer.Tools.LightmassBaker;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Lightmaps;

[TestClass]
public class LightmapAllocationAuditTests
{
    [ClassInitialize]
    public static void ClassInitialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(null);

    private static ExportEntry AddLightmapTexture(
        IMEPackage package,
        string name,
        int sizeX,
        int sizeY,
        Guid textureGuid,
        string tfcName = null,
        Guid? tfcFileGuid = null,
        int? externalMipOffset = null,
        int externalMipCompressedSize = 4096)
    {
        var tex = package.CreateExport(name, "LightMapTexture2D", indexed: false);
        var props = new PropertyCollection
        {
            new IntProperty(sizeX, "SizeX"),
            new IntProperty(sizeY, "SizeY")
        };
        if (!string.IsNullOrEmpty(tfcName))
            props.Add(new NameProperty(tfcName, "TextureFileCacheName"));
        if (tfcFileGuid.HasValue && tfcFileGuid.Value != Guid.Empty)
            props.Add(tfcFileGuid.Value.ToGuidStructProp("TFCFileGuid"));

        var binary = LightMapTexture2D.Create();
        binary.TextureGuid = textureGuid;
        if (externalMipOffset.HasValue)
        {
            binary.Mips.Add(new UTexture2D.Texture2DMipMap
            {
                StorageType = StorageTypes.extOodle,
                SizeX = sizeX,
                SizeY = sizeY,
                DataOffset = externalMipOffset.Value,
                CompressedSize = externalMipCompressedSize,
                UncompressedSize = sizeX * sizeY / 2,
                Mip = []
            });
        }
        else
        {
            binary.Mips.Add(new UTexture2D.Texture2DMipMap([1, 2, 3, 4], sizeX, sizeY));
        }

        tex.WritePropertiesAndBinary(props, binary);
        return tex;
    }

    private static ExportEntry AddStaticMeshAsset(IMEPackage package, string name)
    {
        return package.CreateExport(name, "StaticMesh", indexed: false);
    }

    private static ExportEntry AddStaticMeshComponent(
        IMEPackage package,
        string actorName,
        string componentName,
        IEntry staticMesh,
        params LightMap[] lodLightMaps)
    {
        var actor = package.CreateExport(actorName, "StaticMeshActor", indexed: false);
        var comp = package.CreateExport(componentName, "StaticMeshComponent", parent: actor, indexed: false);

        var props = new PropertyCollection();
        if (staticMesh != null)
            props.Add(new ObjectProperty(staticMesh.UIndex, "StaticMesh"));

        var smc = StaticMeshComponent.Create();
        smc.LODData = lodLightMaps.Select(lm => new StaticMeshComponentLODInfo
        {
            ShadowMaps = [],
            ShadowVertexBuffers = [],
            LightMap = lm
        }).ToArray();

        comp.WritePropertiesAndBinary(props, smc);
        return comp;
    }

    private static LightMap_2D Make2D(int tex1, int tex2, Vector2 scale, Vector2 bias) => new()
    {
        LightMapType = ELightMapType.LMT_2D,
        LightGuids = [Guid.NewGuid()],
        Texture1 = tex1,
        Texture2 = tex2,
        Texture3 = 0,
        Texture4 = 0,
        ScaleVector1 = Vector3.One,
        ScaleVector2 = Vector3.One,
        ScaleVector3 = Vector3.One,
        CoordinateScale = scale,
        CoordinateBias = bias
    };

    [TestMethod]
    public void ExactDuplicate_TwoClonedCratesSameAtlasAndTransform_ReportedAsSingleGroup()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Dup.pcc", MEGame.LE3);
        var crateMesh = AddStaticMeshAsset(pkg, "SM_Crate");
        var tex1 = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var tex2 = AddLightmapTexture(pkg, "DirectionalMaxComponent1_0", 1024, 1024, Guid.NewGuid());

        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(577f / 1024f, 129f / 1024f);
        var jitteredBias = new Vector2(bias.X + 1e-5f, bias.Y - 1e-5f);

        var compA = AddStaticMeshComponent(pkg, "StaticMeshActor_0", "StaticMeshComponent_0", crateMesh, Make2D(tex1.UIndex, tex2.UIndex, scale, bias));
        var compB = AddStaticMeshComponent(pkg, "StaticMeshActor_1", "StaticMeshComponent_1", crateMesh, Make2D(tex1.UIndex, tex2.UIndex, scale, jitteredBias));

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);

        Assert.AreEqual(1, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(0, report.Summary.PotentialOverlapGroupCount);
        Assert.AreEqual(2, report.Rows.Count);
        Assert.IsTrue(report.Rows.All(r => r.ConflictType == LightmapConflictType.ExactDuplicate));
        Assert.IsTrue(report.Rows.All(r => r.GroupId == "DUP-001" && r.GroupSize == 2));
        Assert.IsTrue(report.Rows.All(r => !r.IsPartialTextureMatch));
        CollectionAssert.AreEquivalent(
            new[] { compA.UIndex, compB.UIndex },
            report.Rows.Select(r => r.ExportIndex).ToArray());
        Assert.AreEqual("SM_Crate", report.Rows[0].StaticMeshName);
        Assert.AreEqual(2, report.Groups[0].MatchedTextures.Count);
    }

    [TestMethod]
    public void ExactDuplicate_LargeGroup_DoesNotExplodePairwise()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Group.pcc", MEGame.LE3);
        var crateMesh = AddStaticMeshAsset(pkg, "SM_Crate");
        var tex1 = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var tex2 = AddLightmapTexture(pkg, "DirectionalMaxComponent1_0", 1024, 1024, Guid.NewGuid());

        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(1f / 1024f, 1f / 1024f);
        for (int i = 0; i < 6; i++)
        {
            AddStaticMeshComponent(pkg, $"StaticMeshActor_{i}", $"StaticMeshComponent_{i}", crateMesh, Make2D(tex1.UIndex, tex2.UIndex, scale, bias));
        }

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);

        Assert.AreEqual(1, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(0, report.Summary.PotentialOverlapGroupCount);
        Assert.AreEqual(6, report.Rows.Count, "Expected one row per component in the group, not 15 pairwise rows.");
        Assert.IsTrue(report.Rows.All(r => r.GroupSize == 6 && r.ConflictingComponents.Count == 5));
    }

    [TestMethod]
    public void NonOverlappingRegions_SharedMeshAndAtlas_IncludingTouchingBorders_NoConflict()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Clean.pcc", MEGame.LE3);
        var crateMesh = AddStaticMeshAsset(pkg, "SM_Crate");
        var tex1 = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var tex2 = AddLightmapTexture(pkg, "DirectionalMaxComponent1_0", 1024, 1024, Guid.NewGuid());

        // Tile 0: [0, 64) x [0, 64)
        AddStaticMeshComponent(pkg, "StaticMeshActor_0", "StaticMeshComponent_0", crateMesh,
            Make2D(tex1.UIndex, tex2.UIndex, new Vector2(64f / 1024f, 64f / 1024f), new Vector2(0f, 0f)));
        // Tile 1: [64, 128) x [0, 64) — exact border contact at x = 64
        AddStaticMeshComponent(pkg, "StaticMeshActor_1", "StaticMeshComponent_1", crateMesh,
            Make2D(tex1.UIndex, tex2.UIndex, new Vector2(64f / 1024f, 64f / 1024f), new Vector2(64f / 1024f, 0f)));
        // Tile 2: [256, 320) x [256, 320) — separated
        AddStaticMeshComponent(pkg, "StaticMeshActor_2", "StaticMeshComponent_2", crateMesh,
            Make2D(tex1.UIndex, tex2.UIndex, new Vector2(62f / 1024f, 62f / 1024f), new Vector2(257f / 1024f, 257f / 1024f)));

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);

        Assert.AreEqual(0, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(0, report.Summary.PotentialOverlapGroupCount);
        Assert.AreEqual(0, report.Rows.Count);
    }

    [TestMethod]
    public void PotentialOverlap_DifferentTransformsOverlappingRectangles_ReportedSeparately()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Overlap.pcc", MEGame.LE3);
        var mesh = AddStaticMeshAsset(pkg, "SM_Wall");
        var tex1 = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var tex2 = AddLightmapTexture(pkg, "DirectionalMaxComponent1_0", 1024, 1024, Guid.NewGuid());

        // [0..128] x [0..128] and [64..192] x [32..160] => overlap 64x96 px
        var compA = AddStaticMeshComponent(pkg, "StaticMeshActor_0", "StaticMeshComponent_0", mesh,
            Make2D(tex1.UIndex, tex2.UIndex, new Vector2(128f / 1024f, 128f / 1024f), new Vector2(0f, 0f)));
        var compB = AddStaticMeshComponent(pkg, "StaticMeshActor_1", "StaticMeshComponent_1", mesh,
            Make2D(tex1.UIndex, tex2.UIndex, new Vector2(128f / 1024f, 128f / 1024f), new Vector2(64f / 1024f, 32f / 1024f)));

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);

        Assert.AreEqual(0, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(1, report.Summary.PotentialOverlapGroupCount);
        Assert.AreEqual(2, report.Rows.Count);
        Assert.IsTrue(report.Rows.All(r => r.ConflictType == LightmapConflictType.PotentialOverlap));
        Assert.AreEqual(64f, report.Groups[0].OverlapWidthPx, 0.05f);
        Assert.AreEqual(96f, report.Groups[0].OverlapHeightPx, 0.05f);
        CollectionAssert.AreEquivalent(
            new[] { compA.UIndex, compB.UIndex },
            report.Rows.Select(r => r.ExportIndex).ToArray());
    }

    [TestMethod]
    public void DifferentAtlases_IdenticalCoordinates_NotFlagged_EvenWithSameExportNameAcrossPackages()
    {
        using var pkgA = MEPackageHandler.CreateMemoryEmptyPackage("BioA_SubA.pcc", MEGame.LE3);
        using var pkgB = MEPackageHandler.CreateMemoryEmptyPackage("BioA_SubB.pcc", MEGame.LE3);

        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(1f / 1024f, 1f / 1024f);

        // Two distinct atlases in pkgA
        var texA1 = AddLightmapTexture(pkgA, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var texA2 = AddLightmapTexture(pkgA, "NormalizedAverageColor1_1", 1024, 1024, Guid.NewGuid());
        AddStaticMeshComponent(pkgA, "StaticMeshActor_0", "StaticMeshComponent_0", null, Make2D(texA1.UIndex, 0, scale, bias));
        AddStaticMeshComponent(pkgA, "StaticMeshActor_1", "StaticMeshComponent_1", null, Make2D(texA2.UIndex, 0, scale, bias));

        // Same export name as texA1 in pkgB, but DIFFERENT TextureGuid
        var texB1 = AddLightmapTexture(pkgB, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        AddStaticMeshComponent(pkgB, "StaticMeshActor_0", "StaticMeshComponent_0", null, Make2D(texB1.UIndex, 0, scale, bias));

        var report = LightmapAllocationAuditor.AuditPackages([pkgA, pkgB]);

        Assert.AreEqual(0, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(0, report.Summary.PotentialOverlapGroupCount);
        Assert.AreEqual(0, report.Rows.Count);
        Assert.AreEqual(0, report.Diagnostics.Count);
    }

    [TestMethod]
    public void AmbiguousCrossPackageTextures_WithoutGuidOrTfc_NotAssumedMatchAndReportedAsAmbiguity()
    {
        using var pkgA = MEPackageHandler.CreateMemoryEmptyPackage("BioA_AmbA.pcc", MEGame.LE3);
        using var pkgB = MEPackageHandler.CreateMemoryEmptyPackage("BioA_AmbB.pcc", MEGame.LE3);

        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(1f / 1024f, 1f / 1024f);

        var texA = AddLightmapTexture(pkgA, "NormalizedAverageColor1_0", 1024, 1024, Guid.Empty);
        var texB = AddLightmapTexture(pkgB, "NormalizedAverageColor1_0", 1024, 1024, Guid.Empty);

        AddStaticMeshComponent(pkgA, "StaticMeshActor_0", "StaticMeshComponent_0", null, Make2D(texA.UIndex, 0, scale, bias));
        AddStaticMeshComponent(pkgB, "StaticMeshActor_0", "StaticMeshComponent_0", null, Make2D(texB.UIndex, 0, scale, bias));

        var report = LightmapAllocationAuditor.AuditPackages([pkgA, pkgB]);

        Assert.AreEqual(0, report.Rows.Count, "Ambiguous textures without reliable identity must not be assumed to match.");
        Assert.IsTrue(report.Diagnostics.Any(d => d.Kind == LightmapAuditDiagnosticKind.AmbiguousTextureIdentity));
    }

    [TestMethod]
    public void Non2DAndMissingLightmaps_AndInvalidReferences_SkippedGracefully()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Non2D.pcc", MEGame.LE3);

        // No LODData at all
        AddStaticMeshComponent(pkg, "StaticMeshActor_Empty", "StaticMeshComponent_Empty", null);

        // LMT_None
        AddStaticMeshComponent(pkg, "StaticMeshActor_None", "StaticMeshComponent_None", null,
            new LightMap { LightMapType = ELightMapType.LMT_None });

        // LMT_1D (vertex lightmap)
        AddStaticMeshComponent(pkg, "StaticMeshActor_1D", "StaticMeshComponent_1D", null,
            new LightMap_1D
            {
                LightMapType = ELightMapType.LMT_1D,
                LightGuids = [],
                Owner = 0,
                DirectionalSamples = [],
                SimpleSamples = []
            });

        // LMT_2D with invalid UIndex
        AddStaticMeshComponent(pkg, "StaticMeshActor_BadRef", "StaticMeshComponent_BadRef", null,
            Make2D(99999, 0, new Vector2(0.1f, 0.1f), new Vector2(0.1f, 0.1f)));

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);

        Assert.AreEqual(4, report.Summary.ComponentsScanned);
        Assert.AreEqual(0, report.Rows.Count);
        Assert.IsTrue(report.Summary.SkippedNon2DLodCount >= 3);
        Assert.AreEqual(1, report.Summary.LightMapTypeCounts[ELightMapType.LMT_1D]);
        Assert.IsTrue(report.Diagnostics.Any(d => d.Kind == LightmapAuditDiagnosticKind.InvalidTextureReference));
    }

    [TestMethod]
    public void CrossPackage_MatchedBySharedTfcStream_AndBySharedTextureGuid_Detected()
    {
        using var pkg200 = MEPackageHandler.CreateMemoryEmptyPackage("BioA_N7Deku_200.pcc", MEGame.LE3);
        using var pkg300 = MEPackageHandler.CreateMemoryEmptyPackage("BioA_N7Deku_300.pcc", MEGame.LE3);

        var tfcGuid = Guid.NewGuid();
        var sharedTexGuid1 = Guid.NewGuid();
        var sharedTexGuid2 = Guid.NewGuid();

        // TFC-streamed pair shared between pkg200 and pkg300
        var t200A = AddLightmapTexture(pkg200, "NormalizedAverageColor1_54", 1024, 1024, sharedTexGuid1, "Lighting5", tfcGuid, externalMipOffset: 47685120, externalMipCompressedSize: 100925);
        var t300A = AddLightmapTexture(pkg300, "NormalizedAverageColor1_54", 1024, 1024, sharedTexGuid1, "Lighting5", tfcGuid, externalMipOffset: 47685120, externalMipCompressedSize: 100925);

        // Local-only texture shared by binary TextureGuid between pkg200 and pkg300
        var t200B = AddLightmapTexture(pkg200, "LocalAtlas_0", 512, 512, sharedTexGuid2);
        var t300B = AddLightmapTexture(pkg300, "LocalAtlas_0_Copy", 512, 512, sharedTexGuid2);

        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(577f / 1024f, 129f / 1024f);

        AddStaticMeshComponent(pkg200, "StaticMeshActor_200_A", "SMC_200_A", null, Make2D(t200A.UIndex, 0, scale, bias));
        AddStaticMeshComponent(pkg300, "StaticMeshActor_300_A", "SMC_300_A", null, Make2D(t300A.UIndex, 0, scale, bias));

        AddStaticMeshComponent(pkg200, "StaticMeshActor_200_B", "SMC_200_B", null, Make2D(t200B.UIndex, 0, new Vector2(0.25f, 0.25f), new Vector2(0.5f, 0.5f)));
        AddStaticMeshComponent(pkg300, "StaticMeshActor_300_B", "SMC_300_B", null, Make2D(t300B.UIndex, 0, new Vector2(0.25f, 0.25f), new Vector2(0.5f, 0.5f)));

        var report = LightmapAllocationAuditor.AuditPackages([pkg200, pkg300]);

        Assert.AreEqual(2, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(4, report.Rows.Count);
        Assert.IsTrue(report.Groups.All(g => g.PrimaryAllocations.Select(a => a.PackageFileName).Distinct().Count() == 2));
    }

    [TestMethod]
    public void CrossPackage_ImportResolvedToExportInAnotherScannedPackage_Detected()
    {
        using var pkgHost = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Host.pcc", MEGame.LE3);
        using var pkgClient = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Client.pcc", MEGame.LE3);

        var hostTex = AddLightmapTexture(pkgHost, "SharedAtlas_0", 1024, 1024, Guid.NewGuid());
        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(129f / 1024f, 129f / 1024f);
        AddStaticMeshComponent(pkgHost, "HostActor", "HostSMC", null, Make2D(hostTex.UIndex, 0, scale, bias));

        // Create ImportEntry in pkgClient pointing to BioA_Host.SharedAtlas_0
        var rootImport = new ImportEntry(pkgClient, 0, "BioA_Host")
        {
            ClassName = "Package",
            PackageFile = "Core"
        };
        pkgClient.AddImport(rootImport);
        var texImport = new ImportEntry(pkgClient, rootImport.UIndex, "SharedAtlas_0")
        {
            ClassName = "LightMapTexture2D",
            PackageFile = "Engine"
        };
        pkgClient.AddImport(texImport);

        AddStaticMeshComponent(pkgClient, "ClientActor", "ClientSMC", null, Make2D(texImport.UIndex, 0, scale, bias));

        // Intentionally pass pkgClient before pkgHost to verify order-independence.
        var report = LightmapAllocationAuditor.AuditPackages([pkgClient, pkgHost]);

        Assert.AreEqual(1, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(2, report.Rows.Count);
        Assert.AreEqual("1024x1024", report.Rows[0].AtlasDimensions);
    }

    [TestMethod]
    public void PartialTextureMatch_OnlyTexture1Shared_DetectedIndependently()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Partial.pcc", MEGame.LE3);
        var sharedT1 = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var distinctT2A = AddLightmapTexture(pkg, "DirectionalMaxComponent1_0", 1024, 1024, Guid.NewGuid());
        var distinctT2B = AddLightmapTexture(pkg, "DirectionalMaxComponent1_1", 1024, 1024, Guid.NewGuid());

        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(1f / 1024f, 1f / 1024f);

        AddStaticMeshComponent(pkg, "StaticMeshActor_0", "SMC_0", null, Make2D(sharedT1.UIndex, distinctT2A.UIndex, scale, bias));
        AddStaticMeshComponent(pkg, "StaticMeshActor_1", "SMC_1", null, Make2D(sharedT1.UIndex, distinctT2B.UIndex, scale, bias));

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);

        Assert.AreEqual(1, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(2, report.Rows.Count);
        Assert.IsTrue(report.Rows.All(r => r.IsPartialTextureMatch));
        Assert.AreEqual(1, report.Groups[0].MatchedTextures.Count);
        Assert.AreEqual("NormalizedAverageColor1_0", report.Groups[0].MatchedTextures[0].ObjectName);
    }

    [TestMethod]
    public void LargePackage_ThousandsOfComponents_CompletesQuicklyWithoutQuadraticCrossAtlasWork()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Scale.pcc", MEGame.LE3);
        const int atlasCount = 50;
        const int tilesPerAtlas = 50; // 2,500 components total

        var atlases = new ExportEntry[atlasCount];
        for (int a = 0; a < atlasCount; a++)
            atlases[a] = AddLightmapTexture(pkg, $"NormalizedAverageColor1_{a}", 1024, 1024, Guid.NewGuid());

        // Arrange 50 non-overlapping 64x64 tiles per atlas (16 columns x 4 rows)
        for (int a = 0; a < atlasCount; a++)
        {
            for (int t = 0; t < tilesPerAtlas; t++)
            {
                int col = t % 16;
                int row = t / 16;
                var scale = new Vector2(62f / 1024f, 62f / 1024f);
                var bias = new Vector2((col * 64 + 1) / 1024f, (row * 64 + 1) / 1024f);
                AddStaticMeshComponent(pkg, $"Actor_{a}_{t}", $"SMC_{a}_{t}", null, Make2D(atlases[a].UIndex, 0, scale, bias));
            }
        }

        // Inject one exact duplicate on atlas 25, tile 10
        AddStaticMeshComponent(pkg, "Actor_Cloned", "SMC_Cloned", null,
            Make2D(atlases[25].UIndex, 0, new Vector2(62f / 1024f, 62f / 1024f), new Vector2((10 * 64 + 1) / 1024f, 1f / 1024f)));

        var sw = Stopwatch.StartNew();
        var report = LightmapAllocationAuditor.AuditPackages([pkg]);
        sw.Stop();

        Assert.AreEqual(2501, report.Summary.ComponentsScanned);
        Assert.AreEqual(1, report.Summary.ExactDuplicateGroupCount);
        Assert.AreEqual(0, report.Summary.PotentialOverlapGroupCount);
        Assert.AreEqual(2, report.Rows.Count);
        Assert.IsTrue(sw.Elapsed < TimeSpan.FromSeconds(10), $"Expected fast audit, took {sw.Elapsed.TotalSeconds:F2}s");
    }

    [TestMethod]
    public void Audit_IsStrictlyReadOnly_DoesNotModifyPackageOrExportData()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_ReadOnly.pcc", MEGame.LE3);
        var mesh = AddStaticMeshAsset(pkg, "SM_Crate");
        var tex = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(1f / 1024f, 1f / 1024f);
        AddStaticMeshComponent(pkg, "Actor_0", "SMC_0", mesh, Make2D(tex.UIndex, 0, scale, bias));
        AddStaticMeshComponent(pkg, "Actor_1", "SMC_1", mesh, Make2D(tex.UIndex, 0, scale, bias));

        // Round-trip through a stream so IsModified starts clean (false), as when loaded from disk
        using var stream = pkg.SaveToStream(compress: false);
        stream.Position = 0;
        using var reopened = MEPackageHandler.OpenMEPackageFromStream(stream, "BioA_Test_ReadOnly.pcc");
        Assert.IsFalse(reopened.IsModified, "Freshly loaded package should start unmodified.");

        var beforeSnapshots = reopened.Exports.ToDictionary(e => e.UIndex, e => e.Data.ToArray());

        var report = LightmapAllocationAuditor.AuditPackages([reopened]);

        Assert.AreEqual(1, report.Summary.ExactDuplicateGroupCount);
        Assert.IsFalse(reopened.IsModified, "Audit must not mark package as modified.");
        foreach (var exp in reopened.Exports)
        {
            Assert.IsFalse(exp.DataChanged);
            Assert.IsFalse(exp.HeaderChanged);
            CollectionAssert.AreEqual(beforeSnapshots[exp.UIndex], exp.Data);
        }
    }

    [TestMethod]
    public void CsvExporter_OutputsExpectedHeadersAndEscapesValues()
    {
        using var pkg = MEPackageHandler.CreateMemoryEmptyPackage("BioA_Test_Csv.pcc", MEGame.LE3);
        var mesh = AddStaticMeshAsset(pkg, "SM_Crate");
        var tex1 = AddLightmapTexture(pkg, "NormalizedAverageColor1_0", 1024, 1024, Guid.NewGuid());
        var scale = new Vector2(62f / 1024f, 62f / 1024f);
        var bias = new Vector2(1f / 1024f, 1f / 1024f);
        AddStaticMeshComponent(pkg, "Actor_0", "SMC_0", mesh, Make2D(tex1.UIndex, 0, scale, bias));
        AddStaticMeshComponent(pkg, "Actor_1", "SMC_1", mesh, Make2D(tex1.UIndex, 0, scale, bias));

        var report = LightmapAllocationAuditor.AuditPackages([pkg]);
        string csv = LightmapAllocationAuditCsvExporter.ToCsv(report.Rows);
        string[] lines = csv.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);

        Assert.AreEqual(3, lines.Length);
        StringAssert.StartsWith(lines[0], "ConflictType,GroupId,GroupSize,Package,PackagePath,Actor,Component,");
        StringAssert.Contains(lines[1], "Exact duplicate,DUP-001,2,BioA_Test_Csv.pcc");
        StringAssert.Contains(lines[1], "NormalizedAverageColor1_0");
    }

    [TestMethod]
    public void AuditWindow_ConstructsCleanlyOnWpfDispatcher()
    {
        WpfTestDispatcher.Run(() =>
        {
            var window = new LightmapAllocationAuditWindow();
            Assert.IsNotNull(window.ResultsGrid);
            Assert.IsNotNull(window.SearchBox);
            Assert.IsNotNull(window.DiagnosticsGrid);
            Assert.AreEqual(0, window.PackageFiles.Count);
            Assert.AreEqual(System.Windows.Visibility.Collapsed, window.FocusInLevelEditorVisibility);
            window.Close();

            var withLevelEditorFocus = new LightmapAllocationAuditWindow(focusInLevelEditor: (_, _) => true);
            Assert.AreEqual(System.Windows.Visibility.Visible, withLevelEditorFocus.FocusInLevelEditorVisibility);
            withLevelEditorFocus.Close();
        });
    }
}
