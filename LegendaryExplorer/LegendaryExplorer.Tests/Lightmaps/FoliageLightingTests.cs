using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Lightmaps.Codec;
using LegendaryExplorer.Lightmaps.Game;
using LegendaryExplorer.Lightmaps.Lightmass;
using LegendaryExplorer.Lightmaps.Solver;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Color = LegendaryExplorerCore.SharpDX.Color;

namespace LegendaryExplorer.Tests.Lightmaps;

[TestClass]
public class FoliageLightingTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void SamplePositions_GeneratesEightInsetCornersInWorldSpace()
    {
        var inst = new FoliageInstanceTransform(
            Location: new Vector3(100, 200, 300),
            XAxis: new Vector3(0, 2, 0),
            YAxis: new Vector3(-2, 0, 0),
            ZAxis: new Vector3(0, 0, 3),
            DistanceFactorSquared: 1f);
        var bounds = new BoxSphereBounds
        {
            Origin = new Vector3(0, 0, 10),
            BoxExtent = new Vector3(20, 10, 8),
            SphereRadius = 24,
        };

        Span<Vector3> corners = stackalloc Vector3[FoliageLighting.SamplesPerInstance];
        FoliageLighting.SamplePositions(inst, bounds, corners);

        // Local inset corners are (±10, ±5, 10 ± 4). Transformed by Location + X*x + Y*y + Z*z:
        // World X = 100 - 2*y -> 100 ± 10 = [90, 110]
        // World Y = 200 + 2*x -> 200 ± 20 = [180, 220]
        // World Z = 300 + 3*z -> 300 + 3*[6, 14] = [318, 342]
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < FoliageLighting.SamplesPerInstance; i++)
        {
            min = Vector3.Min(min, corners[i]);
            max = Vector3.Max(max, corners[i]);
        }
        AssertClose(new Vector3(90, 180, 318), min, 1e-4f);
        AssertClose(new Vector3(110, 220, 342), max, 1e-4f);

        // Zero extent is clamped to at least 1 unit so synthetic proxy triangles stay non-degenerate
        var degenerateBounds = new BoxSphereBounds { Origin = Vector3.Zero, BoxExtent = Vector3.Zero };
        FoliageLighting.SamplePositions(
            new FoliageInstanceTransform(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0f),
            degenerateBounds, corners);
        Assert.IsTrue(Vector3.Distance(corners[0], corners[7]) > 0.5f);
    }

    [TestMethod]
    public void BuildProxyStaticMesh_ProducesUpwardNonDegenerateTrianglesWithoutShadowCasting()
    {
        var instances = new List<FoliageInstanceTransform>
        {
            new(new Vector3(0, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
            // Mirrored instance (negative X scale) must still produce upward-facing (+Z) triangles
            new(new Vector3(200, 0, 0), -Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
        };
        var bounds = new BoxSphereBounds { Origin = new Vector3(0, 0, 20), BoxExtent = new Vector3(10, 10, 10) };

        var (mesh, min, max) = FoliageLighting.BuildProxyStaticMesh(instances, 0, instances.Count, bounds);
        var lod = mesh.LODModels[0];

        Assert.AreEqual(16u, lod.NumVertices);
        Assert.AreEqual(24, lod.IndexBuffer.Length);
        Assert.AreEqual(1, lod.Elements.Length);
        Assert.IsFalse(lod.Elements[0].bEnableShadowCasting);
        Assert.IsTrue(min.X < 0f && max.X > 200f);

        var pos = lod.PositionVertexBuffer.VertexData;
        for (int t = 0; t < lod.IndexBuffer.Length; t += 3)
        {
            Vector3 a = pos[lod.IndexBuffer[t]];
            Vector3 b = pos[lod.IndexBuffer[t + 1]];
            Vector3 c = pos[lod.IndexBuffer[t + 2]];
            Vector3 cross = Vector3.Cross(b - a, c - a);
            Assert.IsTrue(cross.Z > 1f, $"Triangle {t / 3} should face +Z and be non-degenerate; cross={cross}");
        }
    }

    [TestMethod]
    public void EncodeAndDecodeRuntime_PreservesLinearRadianceInLdrAndHdr()
    {
        // LDR case: DirectionalStaticLightingScale stays (1, 1, 1) just like vanilla LE3
        Directional.Sample[] ldrDir =
        [
            new(new Vector3(0.4f, 0.3f, 0.2f), new Vector3(0.1f, 0.15f, 0.05f), new Vector3(0.25f, 0.2f, 0.1f)),
            new(Vector3.Zero, Vector3.Zero, Vector3.Zero),
        ];
        Vector3[] ldrSimple = [new(0.35f, 0.28f, 0.18f), Vector3.Zero];

        var ldrEncoded = FoliageLighting.Encode(ldrDir, ldrSimple);
        AssertClose(Vector3.One, ldrEncoded.DirectionalScale, 1e-6f);
        AssertClose(Vector3.One, ldrEncoded.SimpleScale, 1e-6f);
        Assert.AreEqual((byte)0, ldrEncoded.InstanceColors[0].C0.A);
        Assert.AreEqual((byte)0, ldrEncoded.InstanceColors[1].C0.R);
        Assert.AreEqual((byte)0, ldrEncoded.InstanceColors[1].C1.R);

        var (decDir0, decSimp0) = FoliageLighting.DecodeRuntime(
            ldrEncoded.InstanceColors[0].C0, ldrEncoded.InstanceColors[0].C1, ldrEncoded.InstanceColors[0].C2,
            ldrEncoded.DirectionalScale, ldrEncoded.SimpleScale);
        var (expectedCol, expectedMax) = Directional.Split(ldrDir[0]);
        var expectedCombined = Directional.Combine(expectedCol, expectedMax);
        AssertClose(expectedCombined.E0, decDir0.E0, 0.02f);
        AssertClose(expectedCombined.E1, decDir0.E1, 0.02f);
        AssertClose(expectedCombined.E2, decDir0.E2, 0.02f);
        AssertClose(ldrSimple[0], decSimp0, 0.02f);

        // HDR case (intensity > 1): DirectionalStaticLightingScale = sqrt(M), so (SL[0]^2.2 * sqrt(M)) * (SL[1]^2.2 * sqrt(M)) = Colour * MaxComp
        Directional.Sample[] hdrDir =
        [
            new(new Vector3(3.6f, 2.4f, 1.2f), new Vector3(1.8f, 1.2f, 0.6f), new Vector3(0.9f, 0.6f, 0.3f)),
            new(new Vector3(12.0f, 8.0f, 4.0f), new Vector3(6.0f, 4.0f, 2.0f), new Vector3(3.0f, 2.0f, 1.0f)),
        ];
        Vector3[] hdrSimple = [new(2.5f, 1.8f, 1.0f), new(9.0f, 6.0f, 3.0f)];
        var hdrEncoded = FoliageLighting.Encode(hdrDir, hdrSimple);
        AssertClose(new Vector3(MathF.Sqrt(12.0f)), hdrEncoded.DirectionalScale, 1e-5f);

        for (int i = 0; i < hdrDir.Length; i++)
        {
            var (d, s) = FoliageLighting.DecodeRuntime(
                hdrEncoded.InstanceColors[i].C0, hdrEncoded.InstanceColors[i].C1, hdrEncoded.InstanceColors[i].C2,
                hdrEncoded.DirectionalScale, hdrEncoded.SimpleScale);
            var (c, m) = Directional.Split(hdrDir[i]);
            var exp = Directional.Combine(c, m);
            AssertClose(exp.E0, d.E0, 0.15f);
            AssertClose(exp.E1, d.E1, 0.15f);
            AssertClose(exp.E2, d.E2, 0.15f);
            AssertClose(hdrSimple[i], s, 0.15f);
        }
    }

    [TestMethod]
    public void WriteComponent_PreservesTransformsAndUpdatesLightingAndIrrelevantLights()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("FoliageRoundtrip.pcc", MEGame.LE3);
        var instances = new List<FoliageInstanceTransform>
        {
            new(new Vector3(10, 20, 30), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 42f),
            new(new Vector3(50, 60, 70), new Vector3(0, 1, 0), new Vector3(-1, 0, 0), Vector3.UnitZ, 99f),
        };
        ExportEntry comp = CreateFoliageComponentExport(pkg, "FoliageComponent_0", instances);
        Guid lmGuid1 = Guid.NewGuid();
        Guid lmGuid2 = Guid.NewGuid();

        var encoded = new EncodedFoliageLighting(
            new Vector3(2f, 2f, 2f),
            new Vector3(1.5f, 1.25f, 1.0f),
            [
                (new Color(200, 150, 100, 0), new Color(180, 120, 60, 0), new Color(160, 140, 120, 0)),
                (new Color(40, 30, 20, 0), new Color(50, 40, 30, 0), new Color(60, 50, 40, 0)),
            ]);

        FoliageLighting.WriteComponent(comp, encoded, [lmGuid1, lmGuid2, lmGuid1, Guid.Empty]);

        var props = comp.GetProperties();
        var readBack = FoliageLighting.ReadInstances(props);
        Assert.AreEqual(2, readBack.Count);
        AssertClose(instances[0].Location, readBack[0].Location, 1e-4f);
        AssertClose(instances[1].Location, readBack[1].Location, 1e-4f);
        AssertClose(instances[1].XAxis, readBack[1].XAxis, 1e-4f);
        Assert.AreEqual(99f, readBack[1].DistanceFactorSquared, 1e-4f);

        var lit = props.GetProp<ArrayProperty<StructProperty>>("LitInstances");
        var slColors = lit[0].Properties.OfType<StructProperty>().Where(p => p.Name == "StaticLighting").OrderBy(p => p.StaticArrayIndex).ToList();
        Assert.AreEqual(3, slColors.Count);
        Assert.AreEqual((byte)200, slColors[0].GetProp<ByteProperty>("R").Value);
        Assert.AreEqual((byte)120, slColors[1].GetProp<ByteProperty>("G").Value);
        Assert.AreEqual((byte)120, slColors[2].GetProp<ByteProperty>("B").Value);

        var dirScales = props.OfType<FloatProperty>().Where(p => p.Name == "DirectionalStaticLightingScale").OrderBy(p => p.StaticArrayIndex).Select(p => p.Value).ToArray();
        CollectionAssert.AreEqual(new[] { 2f, 2f, 2f }, dirScales);
        var simpScales = props.OfType<FloatProperty>().Where(p => p.Name == "SimpleStaticLightingScale").OrderBy(p => p.StaticArrayIndex).Select(p => p.Value).ToArray();
        CollectionAssert.AreEqual(new[] { 1.5f, 1.25f, 1.0f }, simpScales);

        var relevant = props.GetProp<ArrayProperty<StructProperty>>("StaticallyRelevantLights");
        Assert.AreEqual(0, relevant.Count);
        var irrelevant = props.GetProp<ArrayProperty<StructProperty>>("StaticallyIrrelevantLights").Select(CommonStructs.GetGuid).ToList();
        CollectionAssert.AreEquivalent(new[] { lmGuid1, lmGuid2 }, irrelevant);
    }

    [TestMethod]
    public void FoliageLightingWriter_ReassemblesMultiChunkComponentAndSkipsIncomplete()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("FoliageChunks.pcc", MEGame.LE3);
        var instances = new List<FoliageInstanceTransform>
        {
            new(new Vector3(0, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
            new(new Vector3(100, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
            new(new Vector3(200, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
        };
        ExportEntry compComplete = CreateFoliageComponentExport(pkg, "FoliageComponent_Complete", instances);
        ExportEntry compIncomplete = CreateFoliageComponentExport(pkg, "FoliageComponent_Incomplete", instances.Take(1).ToList());

        Guid lightGuid = Guid.NewGuid();
        Guid lightmapGuid = Guid.NewGuid();
        SceneLight sceneSun = CreateDirectionalSceneLight(pkg, "DirectionalLightComponent_0", lightGuid, lightmapGuid, -Vector3.UnitZ, 2f);
        Guid chunk0Guid = Guid.NewGuid();
        Guid chunk1Guid = Guid.NewGuid();
        Guid incompleteGuid = Guid.NewGuid();

        var scene = new LightmassScene();
        scene.Lights.Add(new LightmassLight
        {
            Guid = lightmapGuid,
            Light = sceneSun,
        });
        scene.Instances.Add(new LightmassInstance
        {
            Guid = chunk0Guid,
            FoliageTarget = new LightmassFoliageTarget(compComplete, FirstInstance: 0, InstanceCount: 2, TotalInstances: 3),
        });
        scene.Instances.Add(new LightmassInstance
        {
            Guid = chunk1Guid,
            FoliageTarget = new LightmassFoliageTarget(compComplete, FirstInstance: 2, InstanceCount: 1, TotalInstances: 3),
        });
        scene.Instances.Add(new LightmassInstance
        {
            Guid = incompleteGuid,
            FoliageTarget = new LightmassFoliageTarget(compIncomplete, FirstInstance: 0, InstanceCount: 1, TotalInstances: 1),
        });

        LightmassMappingResult MakeChunkResult(Guid g, int instCount, float brightness)
        {
            int n = instCount * FoliageLighting.SamplesPerInstance;
            Directional.Stored sample = new Directional.Sample(new Vector3(brightness), new Vector3(brightness), new Vector3(brightness));
            var dir = Enumerable.Repeat(sample, n).ToArray();
            var simp = Enumerable.Repeat((HalfVector3)new Vector3(brightness), n).ToArray();
            return new LightmassMappingResult
            {
                Guid = g,
                IsTextureMapping = false,
                SizeX = n,
                SizeY = 1,
                Directional = dir,
                Simple = simp,
                LightGuids = [lightmapGuid],
            };
        }

        var results = new Dictionary<Guid, LightmassMappingResult>
        {
            [chunk0Guid] = MakeChunkResult(chunk0Guid, 2, 0.8f),
            [chunk1Guid] = MakeChunkResult(chunk1Guid, 1, 0.2f),
        };

        var summary = FoliageLightingWriter.Write(pkg, scene, results);
        Assert.AreEqual(1, summary.Components);
        Assert.AreEqual(3, summary.Instances);
        Assert.AreEqual(1, summary.Skipped);
        Assert.IsTrue(summary.Incomplete);

        var (d0, _) = ReadDecodedInstance(compComplete, 0);
        var (d2, _) = ReadDecodedInstance(compComplete, 2);
        Assert.IsTrue(d0.E0.X > d2.E0.X * 2.5f, $"Chunk 0 ({d0.E0.X}) should be much brighter than chunk 1 ({d2.E0.X})");
        var irrel = compComplete.GetProperties().GetProp<ArrayProperty<StructProperty>>("StaticallyIrrelevantLights").Select(CommonStructs.GetGuid).ToList();
        CollectionAssert.AreEqual(new[] { lightmapGuid }, irrel);
    }

    [TestMethod]
    public void LightmassLocalSolve_ShadesOccludedFoliageAndExcludesProxyFromOcclusion()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("FoliageLocalSolve.pcc", MEGame.LE3);
        // Instance 0 at (0, 0, 0) is open to the sun; instance 1 at (500, 0, 0) sits under an opaque roof at Z = 200.
        var instances = new List<FoliageInstanceTransform>
        {
            new(new Vector3(0, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
            new(new Vector3(500, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
        };
        ExportEntry foliageComp = CreateFoliageComponentExport(pkg, "FoliageComponent_0", instances);
        ExportEntry roofComp = pkg.CreateExport("StaticMeshComponent_Roof", "StaticMeshComponent", null, indexed: false);
        roofComp.WriteProperties([]);
        ExportEntry floorComp = pkg.CreateExport("StaticMeshComponent_Floor", "StaticMeshComponent", null, indexed: false);
        floorComp.WriteProperties([]);

        var foliageBounds = new BoxSphereBounds { Origin = new Vector3(0, 0, 20), BoxExtent = new Vector3(15, 15, 15), SphereRadius = 26 };
        var (proxyMesh, pMin, pMax) = FoliageLighting.BuildProxyStaticMesh(instances, 0, instances.Count, foliageBounds);

        // Roof occluder above instance 1 only (X in [350..650], Y in [-150..150], Z = 200)
        var roofMesh = CreateFlatQuadMesh(new Vector3(350, -150, 200), new Vector3(650, 150, 200), 200f, castShadow: true);
        // Static floor right underneath instance 0 (Z = -10) to verify the foliage proxy never casts shadows onto it
        var floorMesh = CreateFlatQuadMesh(new Vector3(-50, -50, -10), new Vector3(50, 50, -10), -10f, castShadow: false);

        var scene = new LightmassScene
        {
            World = new LightmassWorldSettings
            {
                NumIndirectLightingBounces = 0,
                EnvironmentIntensity = 0f,
                UseAmbientOcclusion = false,
            },
        };
        var mat = new LightmassMaterial
        {
            Guid = Guid.NewGuid(),
            Diffuse = MaterialSamples.Constant(new Vector3(0.5f), 1),
        };
        scene.Materials.Add(mat);

        var lmProxyMesh = new LightmassMesh { Guid = Guid.NewGuid(), Mesh = proxyMesh };
        var lmRoofMesh = new LightmassMesh { Guid = Guid.NewGuid(), Mesh = roofMesh };
        var lmFloorMesh = new LightmassMesh { Guid = Guid.NewGuid(), Mesh = floorMesh };
        scene.Meshes.AddRange([lmProxyMesh, lmRoofMesh, lmFloorMesh]);

        Guid sunGuid = Guid.NewGuid();
        Guid sunLmGuid = Guid.NewGuid();
        SceneLight sceneSun = CreateDirectionalSceneLight(pkg, "DirectionalLightComponent_Sun", sunGuid, sunLmGuid, -Vector3.UnitZ, 2f);
        var lmSun = new LightmassLight
        {
            Guid = sunLmGuid,
            Light = sceneSun,
            Flags = LightFlags.CastShadows | LightFlags.HasStaticLighting | LightFlags.UseDirectLightMap | LightFlags.HasStaticShadowing | LightFlags.CastStaticShadows,
            Color = (255, 255, 255),
            Brightness = 2f,
            IndirectLightingScale = 0f,
            LightSourceAngle = 0f,
        };
        scene.Lights.Add(lmSun);

        Guid foliageChunkGuid = Guid.NewGuid();
        scene.Instances.Add(new LightmassInstance
        {
            Guid = foliageChunkGuid,
            Component = foliageComp,
            Mesh = lmProxyMesh,
            MeshIndex = 0,
            LocalToWorld = Matrix4x4.Identity,
            CastShadow = false,
            ShouldSelfShadow = false,
            SampleVertices = true,
            ElementMaterials = [mat],
            RelevantLights = [lmSun],
            BoundsMin = pMin,
            BoundsMax = pMax,
            FoliageTarget = new LightmassFoliageTarget(foliageComp, FirstInstance: 0, InstanceCount: instances.Count, TotalInstances: instances.Count),
        });
        scene.Instances.Add(new LightmassInstance
        {
            Guid = Guid.NewGuid(),
            Component = roofComp,
            Mesh = lmRoofMesh,
            MeshIndex = 1,
            LocalToWorld = Matrix4x4.Identity,
            CastShadow = true,
            CastShadowAsTwoSided = true,
            ElementMaterials = [mat],
            BoundsMin = new Vector3(350, -150, 200),
            BoundsMax = new Vector3(650, 150, 200),
        });
        Guid floorGuid = Guid.NewGuid();
        scene.Instances.Add(new LightmassInstance
        {
            Guid = floorGuid,
            Component = floorComp,
            Mesh = lmFloorMesh,
            MeshIndex = 2,
            LocalToWorld = Matrix4x4.Identity,
            CastShadow = false,
            ElementMaterials = [mat],
            RelevantLights = [lmSun],
            Target = new LightmapRef(floorComp, "LOD0", new LightMap_1D()),
            BoundsMin = new Vector3(-50, -50, -10),
            BoundsMax = new Vector3(50, 50, -10),
        });
        scene.ImportanceVolumes.Add((new Vector3(-200, -200, -50), new Vector3(700, 200, 250)));

        var ini = LightmassDefaultIni.Load();
        ini.ApplyBioWareOverrides();
        var results = LightmassLocalSolve.Solve(scene, ini, LightmassQuality.Preview, SolverDevice.Cpu,
            log: null, CancellationToken.None, out _);

        var summary = FoliageLightingWriter.Write(pkg, scene, results);
        Assert.AreEqual(1, summary.Components);
        Assert.AreEqual(2, summary.Instances);
        Assert.AreEqual(0, summary.Skipped);

        var (sunlitDir, sunlitSimple) = ReadDecodedInstance(foliageComp, 0);
        var (shadedDir, shadedSimple) = ReadDecodedInstance(foliageComp, 1);
        Assert.IsTrue(sunlitSimple.X > 1.0f, $"Sunlit foliage should be brightly lit, got {sunlitSimple}");
        Assert.IsTrue(shadedSimple.X < 0.05f, $"Roof-occluded foliage should be dark, got {shadedSimple}");
        Assert.IsTrue(sunlitDir.E0.X > 0.5f && shadedDir.E0.X < 0.05f, $"Directional lighting mismatch: sunlit={sunlitDir.E0}, shaded={shadedDir.E0}");

        // Floor directly beneath foliage instance 0 must be fully unoccluded (all 4 corners brightly lit)
        var floorResult = results[floorGuid];
        for (int v = 0; v < 4; v++)
            Assert.IsTrue(((Vector3)floorResult.Simple[v]).X > 1.0f, $"Floor vertex {v} should not be shadowed by foliage proxy, got {floorResult.Simple[v]}");
    }

    [TestMethod]
    public void ScottinaBaker_BakesSunlitVsShadedFoliageAcrossBackendsAndWritesLightmapGuids()
    {
        using IMEPackage pkg = MEPackageHandler.CreateMemoryEmptyPackage("ScottinaFoliage.pcc", MEGame.LE3);
        var instances = new List<FoliageInstanceTransform>
        {
            // Rotated 35° around Z to exercise directional basis alignment between Classic C#, Native C++, and LightSolver
            new(new Vector3(0, 0, 0),
                new Vector3(MathF.Cos(0.6f), MathF.Sin(0.6f), 0),
                new Vector3(-MathF.Sin(0.6f), MathF.Cos(0.6f), 0),
                Vector3.UnitZ, 1f),
            new(new Vector3(500, 0, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1f),
        };
        ExportEntry foliageComp = CreateFoliageComponentExport(pkg, "FoliageComponent_0", instances);
        var bounds = new BoxSphereBounds { Origin = new Vector3(0, 0, 20), BoxExtent = new Vector3(15, 15, 15) };

        var sampleVertices = new StaticLightingVertex[instances.Count * FoliageLighting.SamplesPerInstance];
        Span<Vector3> corners = stackalloc Vector3[FoliageLighting.SamplesPerInstance];
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < instances.Count; i++)
        {
            FoliageLighting.SamplePositions(instances[i], bounds, corners);
            var (tx, ty, tz, _) = FoliageLighting.InstanceFrame(instances[i]);
            for (int c = 0; c < FoliageLighting.SamplesPerInstance; c++)
            {
                min = Vector3.Min(min, corners[c]);
                max = Vector3.Max(max, corners[c]);
                sampleVertices[i * FoliageLighting.SamplesPerInstance + c] = new StaticLightingVertex(corners[c], tz, tx, ty, Vector2.Zero);
            }
        }
        var foliageTarget = new StaticLightingFoliageTarget
        {
            File = null,
            Component = foliageComp,
            LightingChannelMask = 0,
            Instances = instances,
            SampleVertices = sampleVertices,
            BoundsMin = min,
            BoundsMax = max,
            SampleShadowScale = 1.5f,
        };

        // Angled directional sun so the 3 directional basis channels have distinct values
        Guid lightGuid = Guid.NewGuid();
        Guid lightmapGuid = Guid.NewGuid();
        var sun = new StaticLightingLight(lightGuid, StaticLightingLightType.Directional, Vector3.Zero,
            Vector3.Normalize(new Vector3(0.45f, -0.25f, -1f)), new Vector3(1f, 0.85f, 0.65f), 2.0f,
            float.MaxValue, 0f, 0f, 0, LightmapGuid: lightmapGuid);

        // Roof occluder only above instance 1
        LevelCollisionScene collision = LevelCollisionScene.FromTriangles(new[]
        {
            (new Vector3(300, -200, 200), new Vector3(700, -200, 200), new Vector3(700, 200, 200), (ExportEntry)null, 0),
            (new Vector3(300, -200, 200), new Vector3(700, 200, 200), new Vector3(300, 200, 200), (ExportEntry)null, 1),
        });

        StaticLightingGenerationSettings MakeSettings(StaticLightingBakeBackend backend) => new()
        {
            Backend = backend,
            WorkerThreads = 2,
            AmbientIntensity = 0f,
            ShadowSampleCount = 1,
            SolverBounces = 0,
            SolverGatherRays = 8,
        };

        var diag = new StaticLightingSceneDiagnostics { FoliageTargets = [foliageTarget] };
        StaticLightingBakeResult csharp = new StaticLightingBaker([], [sun], collision, MakeSettings(StaticLightingBakeBackend.CSharp), diag).Bake();
        StaticLightingBakeResult cpuSolver = new StaticLightingBaker([], [sun], collision, MakeSettings(StaticLightingBakeBackend.Cpu), diag).Bake();

        Assert.AreEqual(1, csharp.FoliageComponents.Count);
        Assert.AreEqual(1, cpuSolver.FoliageComponents.Count);

        var csharpEnc = csharp.FoliageComponents[0].Encoded;
        var solverEnc = cpuSolver.FoliageComponents[0].Encoded;
        var (csDir0, csSimp0) = FoliageLighting.DecodeRuntime(csharpEnc.InstanceColors[0].C0, csharpEnc.InstanceColors[0].C1, csharpEnc.InstanceColors[0].C2, csharpEnc.DirectionalScale, csharpEnc.SimpleScale);
        var (csDir1, csSimp1) = FoliageLighting.DecodeRuntime(csharpEnc.InstanceColors[1].C0, csharpEnc.InstanceColors[1].C1, csharpEnc.InstanceColors[1].C2, csharpEnc.DirectionalScale, csharpEnc.SimpleScale);
        var (svDir0, svSimp0) = FoliageLighting.DecodeRuntime(solverEnc.InstanceColors[0].C0, solverEnc.InstanceColors[0].C1, solverEnc.InstanceColors[0].C2, solverEnc.DirectionalScale, solverEnc.SimpleScale);
        var (svDir1, svSimp1) = FoliageLighting.DecodeRuntime(solverEnc.InstanceColors[1].C0, solverEnc.InstanceColors[1].C1, solverEnc.InstanceColors[1].C2, solverEnc.DirectionalScale, solverEnc.SimpleScale);

        // Sunlit vs shaded
        Assert.IsTrue(csSimp0.X > 1.0f && csSimp1.X < 0.05f, $"C# sunlit={csSimp0}, shaded={csSimp1}");
        Assert.IsTrue(svSimp0.X > 1.0f && svSimp1.X < 0.05f, $"Solver sunlit={svSimp0}, shaded={svSimp1}");

        // Directional basis parity between C# and CPU LightSolver (verifies our basis rotation is exact)
        AssertClose(csDir0.E0, svDir0.E0, 0.05f);
        AssertClose(csDir0.E1, svDir0.E1, 0.05f);
        AssertClose(csDir0.E2, svDir0.E2, 0.05f);
        AssertClose(csSimp0, svSimp0, 0.05f);

        // Native C++ backend parity when available
        if (StaticLightingBaker.IsNativeBackendAvailable)
        {
            StaticLightingBakeResult native = new StaticLightingBaker([], [sun], collision, MakeSettings(StaticLightingBakeBackend.NativeCpp), diag).Bake();
            var natEnc = native.FoliageComponents[0].Encoded;
            var (natDir0, natSimp0) = FoliageLighting.DecodeRuntime(natEnc.InstanceColors[0].C0, natEnc.InstanceColors[0].C1, natEnc.InstanceColors[0].C2, natEnc.DirectionalScale, natEnc.SimpleScale);
            var (_, natSimp1) = FoliageLighting.DecodeRuntime(natEnc.InstanceColors[1].C0, natEnc.InstanceColors[1].C1, natEnc.InstanceColors[1].C2, natEnc.DirectionalScale, natEnc.SimpleScale);
            Assert.IsTrue(natSimp1.X < 0.05f, $"Native shaded={natSimp1}");
            AssertClose(csDir0.E0, natDir0.E0, 0.05f);
            AssertClose(csDir0.E1, natDir0.E1, 0.05f);
            AssertClose(csDir0.E2, natDir0.E2, 0.05f);
            AssertClose(csSimp0, natSimp0, 0.05f);
        }

        // StaticLightingWriter writes foliage + LightmapGuid (not LightGuid) into StaticallyIrrelevantLights
        StaticLightingWriteResult written = StaticLightingWriter.Write(cpuSolver, MakeSettings(StaticLightingBakeBackend.Cpu));
        Assert.AreEqual(1, written.FoliageComponentCount);
        Assert.AreEqual(2, written.FoliageInstanceCount);
        var irrel = foliageComp.GetProperties().GetProp<ArrayProperty<StructProperty>>("StaticallyIrrelevantLights").Select(CommonStructs.GetGuid).ToList();
        CollectionAssert.AreEqual(new[] { lightmapGuid }, irrel);
    }

    private static SceneLight CreateDirectionalSceneLight(IMEPackage pkg, string name, Guid lightGuid, Guid lightmapGuid, Vector3 direction, float brightness)
    {
        ExportEntry comp = pkg.CreateExport(name, "DirectionalLightComponent", null, indexed: false);
        var props = new PropertyCollection
        {
            CommonStructs.GuidProp(lightGuid, "LightGuid"),
            CommonStructs.GuidProp(lightmapGuid, "LightmapGuid"),
            new FloatProperty(brightness, "Brightness"),
            CommonStructs.ColorProp(System.Drawing.Color.FromArgb(255, 255, 255, 255), "LightColor"),
            new BoolProperty(true, "CastShadows"),
            new BoolProperty(true, "CastStaticShadows"),
            new BoolProperty(true, "bUsePrecomputedShadows"),
        };
        comp.WriteProperties(props);

        // UE3 directional light shines along local +X of OwnerTransform; rotate +X to target direction
        Vector3 dir = Vector3.Normalize(direction);
        Vector3 up = MathF.Abs(dir.Z) < 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 right = Vector3.Normalize(Vector3.Cross(up, dir));
        Vector3 realUp = Vector3.Cross(dir, right);
        Matrix4x4 localToWorld = new(
            dir.X, dir.Y, dir.Z, 0,
            right.X, right.Y, right.Z, 0,
            realUp.X, realUp.Y, realUp.Z, 0,
            0, 0, 0, 1);
        return SceneLight.Create(comp, "DirectionalLight", null, localToWorld);
    }

    private static ExportEntry CreateFoliageComponentExport(IMEPackage pkg, string name, IReadOnlyList<FoliageInstanceTransform> instances)
    {
        ExportEntry comp = pkg.CreateExport(name, "FoliageComponent", null, indexed: false);
        var litInstances = new List<StructProperty>(instances.Count);
        foreach (var inst in instances)
        {
            var instProps = new PropertyCollection
            {
                CommonStructs.Vector3Prop(inst.Location, "Location"),
                CommonStructs.Vector3Prop(inst.XAxis, "XAxis"),
                CommonStructs.Vector3Prop(inst.YAxis, "YAxis"),
                CommonStructs.Vector3Prop(inst.ZAxis, "ZAxis"),
                new FloatProperty(inst.DistanceFactorSquared, "DistanceFactorSquared"),
            };
            for (int c = 0; c < 3; c++)
            {
                var cp = CommonStructs.ColorProp(System.Drawing.Color.FromArgb(0, 0, 0, 0), "StaticLighting");
                cp.StaticArrayIndex = c;
                instProps.Add(cp);
            }
            litInstances.Add(new StructProperty("StoredFoliageInstance", instProps));
        }
        var props = new PropertyCollection
        {
            new ArrayProperty<StructProperty>(litInstances, "LitInstances"),
        };
        comp.WriteProperties(props);
        return comp;
    }

    private static (Directional.Sample Directional, Vector3 Simple) ReadDecodedInstance(ExportEntry comp, int index)
    {
        var props = comp.GetProperties();
        var dirScales = props.OfType<FloatProperty>().Where(p => p.Name == "DirectionalStaticLightingScale").OrderBy(p => p.StaticArrayIndex).Select(p => p.Value).ToArray();
        var simpScales = props.OfType<FloatProperty>().Where(p => p.Name == "SimpleStaticLightingScale").OrderBy(p => p.StaticArrayIndex).Select(p => p.Value).ToArray();
        var lit = props.GetProp<ArrayProperty<StructProperty>>("LitInstances")[index];
        var cols = lit.Properties.OfType<StructProperty>().Where(p => p.Name == "StaticLighting").OrderBy(p => p.StaticArrayIndex)
            .Select(p => new Color(
                p.GetProp<ByteProperty>("R")?.Value ?? 0,
                p.GetProp<ByteProperty>("G")?.Value ?? 0,
                p.GetProp<ByteProperty>("B")?.Value ?? 0,
                p.GetProp<ByteProperty>("A")?.Value ?? 0))
            .ToArray();
        return FoliageLighting.DecodeRuntime(cols[0], cols[1], cols[2],
            new Vector3(dirScales[0], dirScales[1], dirScales[2]),
            new Vector3(simpScales[0], simpScales[1], simpScales[2]));
    }

    private static StaticMesh CreateFlatQuadMesh(Vector3 minXY, Vector3 maxXY, float z, bool castShadow)
    {
        Vector3[] positions =
        [
            new(minXY.X, minXY.Y, z),
            new(maxXY.X, minXY.Y, z),
            new(maxXY.X, maxXY.Y, z),
            new(minXY.X, maxXY.Y, z),
        ];
        var packedX = (PackedNormal)Vector3.UnitX;
        var packedZ = (PackedNormal)new Vector4(Vector3.UnitZ, 1f);
        var verts = positions.Select(_ => new StaticMeshVertexBuffer.StaticMeshFullVertex
        {
            TangentX = packedX,
            TangentZ = packedZ,
            FullPrecisionUVs = [Vector2.Zero],
        }).ToArray();
        var lod = new StaticMeshRenderData
        {
            NumVertices = 4,
            PositionVertexBuffer = new PositionVertexBuffer { NumVertices = 4, Stride = 12, VertexData = positions },
            VertexBuffer = new StaticMeshVertexBuffer { NumTexCoords = 1, NumVertices = 4, bUseFullPrecisionUVs = true, VertexData = verts },
            IndexBuffer = [0, 1, 2, 0, 2, 3],
            Elements =
            [
                new StaticMeshElement
                {
                    FirstIndex = 0,
                    NumTriangles = 2,
                    MinVertexIndex = 0,
                    MaxVertexIndex = 3,
                    MaterialIndex = 0,
                    bEnableShadowCasting = castShadow,
                }
            ],
        };
        return new StaticMesh
        {
            Bounds = new BoxSphereBounds
            {
                Origin = new Vector3((minXY.X + maxXY.X) * 0.5f, (minXY.Y + maxXY.Y) * 0.5f, z),
                BoxExtent = new Vector3((maxXY.X - minXY.X) * 0.5f, (maxXY.Y - minXY.Y) * 0.5f, 1f),
            },
            LODModels = [lod],
        };
    }

    private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.AreEqual(expected.X, actual.X, tolerance, $"X mismatch: expected {expected}, actual {actual}");
        Assert.AreEqual(expected.Y, actual.Y, tolerance, $"Y mismatch: expected {expected}, actual {actual}");
        Assert.AreEqual(expected.Z, actual.Z, tolerance, $"Z mismatch: expected {expected}, actual {actual}");
    }
}
