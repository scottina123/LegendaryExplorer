using System;
using System.Numerics;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class LevelStaticLightingStripperTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    private static LightMap_2D CreateSampleLightMap2D() => new()
    {
        LightMapType = ELightMapType.LMT_2D,
        LightGuids = [Guid.NewGuid()],
        Texture1 = 10,
        ScaleVector1 = Vector3.One,
        Texture2 = 11,
        ScaleVector2 = Vector3.One,
        Texture3 = 12,
        ScaleVector3 = Vector3.One,
        CoordinateScale = new Vector2(0.5f, 0.5f),
        CoordinateBias = new Vector2(0.1f, 0.1f)
    };

    private static ExportEntry AddStaticMeshComponent(IMEPackage package, string name, string className = "StaticMeshComponent", bool withLightMap = true, bool withShadowMap = true)
    {
        ExportEntry export = package.CreateExport(name, className, null, indexed: false);
        export.WriteProperties([]);
        export.WriteBinary(new StaticMeshComponent
        {
            LODData =
            [
                new StaticMeshComponentLODInfo
                {
                    LightMap = withLightMap ? CreateSampleLightMap2D() : new LightMap(),
                    ShadowMaps = withShadowMap ? [20] : [],
                    ShadowVertexBuffers = withShadowMap ? [21] : [],
                    bLoadVertexColorData = 0
                }
            ]
        });
        return export;
    }

    private static ExportEntry AddModelComponent(IMEPackage package, string name, bool withLightMap = true, bool withShadowMap = true)
    {
        ExportEntry export = package.CreateExport(name, "ModelComponent", null, indexed: false);
        export.WriteProperties([]);
        export.WriteBinary(new ModelComponent
        {
            Model = 1,
            ZoneIndex = 0,
            ComponentIndex = 0,
            Nodes = [],
            Elements =
            [
                new ModelElement
                {
                    LightMap = withLightMap ? CreateSampleLightMap2D() : new LightMap(),
                    Component = export.UIndex,
                    Material = 0,
                    Nodes = [],
                    ShadowMaps = withShadowMap ? [30] : [],
                    IrrelevantLights = []
                }
            ]
        });
        return export;
    }

    private static ExportEntry AddTerrainComponent(IMEPackage package, string name, bool withLightMap = true, bool withShadowMap = true)
    {
        ExportEntry export = package.CreateExport(name, "TerrainComponent", null, indexed: false);
        var props = new PropertyCollection();
        if (withShadowMap)
        {
            props.Add(new ArrayProperty<ObjectProperty>([new ObjectProperty(40)], "ShadowMaps"));
        }
        export.WriteProperties(props);
        export.WriteBinary(new TerrainComponent
        {
            CollisionVertices = [],
            BVTree = [],
            PatchBounds = [],
            LightMap = withLightMap ? CreateSampleLightMap2D() : new LightMap()
        });
        return export;
    }

    [TestMethod]
    public void Strip_BothLightMapsAndShadowMaps_ClearsAllSupportedComponentTypes()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StripBoth.pcc", MEGame.LE3);
        ExportEntry smc = AddStaticMeshComponent(package, "StaticMeshComponent_0");
        ExportEntry spline = AddStaticMeshComponent(package, "SplineMeshComponent_0", "SplineMeshComponent");
        ExportEntry bsp = AddModelComponent(package, "ModelComponent_0");
        ExportEntry terrain = AddTerrainComponent(package, "TerrainComponent_0");
        ExportEntry untouched = AddStaticMeshComponent(package, "StaticMeshComponent_Clean", withLightMap: false, withShadowMap: false);

        LevelStaticLightingStripResult result = LevelStaticLightingStripper.Strip(package, stripLightMaps: true, stripShadowMaps: true);

        Assert.AreEqual(4, result.ComponentsModified);
        Assert.AreEqual(4, result.LightMapComponentsStripped);
        Assert.AreEqual(4, result.ShadowMapComponentsStripped);

        StaticMeshComponent smcBin = ObjectBinary.From<StaticMeshComponent>(smc);
        Assert.AreEqual(ELightMapType.LMT_None, smcBin.LODData[0].LightMap.LightMapType);
        Assert.IsEmpty(smcBin.LODData[0].ShadowMaps);
        Assert.IsEmpty(smcBin.LODData[0].ShadowVertexBuffers);

        StaticMeshComponent splineBin = ObjectBinary.From<StaticMeshComponent>(spline);
        Assert.AreEqual(ELightMapType.LMT_None, splineBin.LODData[0].LightMap.LightMapType);
        Assert.IsEmpty(splineBin.LODData[0].ShadowMaps);

        ModelComponent bspBin = ObjectBinary.From<ModelComponent>(bsp);
        Assert.AreEqual(ELightMapType.LMT_None, bspBin.Elements[0].LightMap.LightMapType);
        Assert.IsEmpty(bspBin.Elements[0].ShadowMaps);

        TerrainComponent terrainBin = ObjectBinary.From<TerrainComponent>(terrain);
        Assert.AreEqual(ELightMapType.LMT_None, terrainBin.LightMap.LightMapType);
        Assert.IsNull(terrain.GetProperty<ArrayProperty<ObjectProperty>>("ShadowMaps"));

        // Re-running should find nothing left to strip
        LevelStaticLightingStripResult secondPass = LevelStaticLightingStripper.Strip(package, stripLightMaps: true, stripShadowMaps: true);
        Assert.AreEqual(0, secondPass.ComponentsModified);
        Assert.AreEqual(ELightMapType.LMT_None, ObjectBinary.From<StaticMeshComponent>(untouched).LODData[0].LightMap.LightMapType);
    }

    [TestMethod]
    public void Strip_LightMapsOnly_PreservesShadowMaps()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StripLMOnly.pcc", MEGame.LE3);
        ExportEntry smc = AddStaticMeshComponent(package, "StaticMeshComponent_0");
        ExportEntry bsp = AddModelComponent(package, "ModelComponent_0");
        ExportEntry terrain = AddTerrainComponent(package, "TerrainComponent_0");

        LevelStaticLightingStripResult result = LevelStaticLightingStripper.Strip(package, stripLightMaps: true, stripShadowMaps: false);

        Assert.AreEqual(3, result.ComponentsModified);
        Assert.AreEqual(3, result.LightMapComponentsStripped);
        Assert.AreEqual(0, result.ShadowMapComponentsStripped);

        StaticMeshComponent smcBin = ObjectBinary.From<StaticMeshComponent>(smc);
        Assert.AreEqual(ELightMapType.LMT_None, smcBin.LODData[0].LightMap.LightMapType);
        CollectionAssert.AreEqual(new[] { 20 }, smcBin.LODData[0].ShadowMaps);
        CollectionAssert.AreEqual(new[] { 21 }, smcBin.LODData[0].ShadowVertexBuffers);

        ModelComponent bspBin = ObjectBinary.From<ModelComponent>(bsp);
        Assert.AreEqual(ELightMapType.LMT_None, bspBin.Elements[0].LightMap.LightMapType);
        CollectionAssert.AreEqual(new[] { 30 }, bspBin.Elements[0].ShadowMaps);

        TerrainComponent terrainBin = ObjectBinary.From<TerrainComponent>(terrain);
        Assert.AreEqual(ELightMapType.LMT_None, terrainBin.LightMap.LightMapType);
        Assert.HasCount(1, terrain.GetProperty<ArrayProperty<ObjectProperty>>("ShadowMaps"));
    }

    [TestMethod]
    public void Strip_ShadowMapsOnly_PreservesLightMaps()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StripSMOnly.pcc", MEGame.LE3);
        ExportEntry smc = AddStaticMeshComponent(package, "StaticMeshComponent_0");
        ExportEntry bsp = AddModelComponent(package, "ModelComponent_0");
        ExportEntry terrain = AddTerrainComponent(package, "TerrainComponent_0");

        LevelStaticLightingStripResult result = LevelStaticLightingStripper.Strip(package, stripLightMaps: false, stripShadowMaps: true);

        Assert.AreEqual(3, result.ComponentsModified);
        Assert.AreEqual(0, result.LightMapComponentsStripped);
        Assert.AreEqual(3, result.ShadowMapComponentsStripped);

        StaticMeshComponent smcBin = ObjectBinary.From<StaticMeshComponent>(smc);
        Assert.AreEqual(ELightMapType.LMT_2D, smcBin.LODData[0].LightMap.LightMapType);
        Assert.IsEmpty(smcBin.LODData[0].ShadowMaps);
        Assert.IsEmpty(smcBin.LODData[0].ShadowVertexBuffers);

        ModelComponent bspBin = ObjectBinary.From<ModelComponent>(bsp);
        Assert.AreEqual(ELightMapType.LMT_2D, bspBin.Elements[0].LightMap.LightMapType);
        Assert.IsEmpty(bspBin.Elements[0].ShadowMaps);

        TerrainComponent terrainBin = ObjectBinary.From<TerrainComponent>(terrain);
        Assert.AreEqual(ELightMapType.LMT_2D, terrainBin.LightMap.LightMapType);
        Assert.IsNull(terrain.GetProperty<ArrayProperty<ObjectProperty>>("ShadowMaps"));
    }

    [TestMethod]
    public void Strip_SkipsDefaultAndArchetypeObjects()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StripSkipDefaults.pcc", MEGame.LE3);
        ExportEntry defaultObj = AddStaticMeshComponent(package, "Default__StaticMeshComponent");
        defaultObj.ObjectFlags |= UnrealFlags.EObjectFlags.ClassDefaultObject;
        byte[] defaultBytesBefore = defaultObj.Data;

        ExportEntry archetypeObj = AddStaticMeshComponent(package, "StaticMeshComponent_Archetype");
        archetypeObj.ObjectFlags |= UnrealFlags.EObjectFlags.ArchetypeObject;
        byte[] archetypeBytesBefore = archetypeObj.Data;

        LevelStaticLightingStripResult result = LevelStaticLightingStripper.Strip(package, stripLightMaps: true, stripShadowMaps: true);

        Assert.AreEqual(0, result.ComponentsModified);
        CollectionAssert.AreEqual(defaultBytesBefore, defaultObj.Data);
        CollectionAssert.AreEqual(archetypeBytesBefore, archetypeObj.Data);
    }

    [TestMethod]
    public void FormatSummary_DescribesSingleAndMultiLevelResults()
    {
        string empty = LevelStaticLightingStripper.FormatSummary(default, 2, true, true);
        StringAssert.Contains(empty, "No lightmaps or shadowmaps were found to strip in 2 selected levels.");

        string both = LevelStaticLightingStripper.FormatSummary(new LevelStaticLightingStripResult(5, 1, 5), 2, true, true);
        StringAssert.Contains(both, "lightmaps from 5 components and shadowmaps from 1 component across 2 levels");

        string singleLightMapOnly = LevelStaticLightingStripper.FormatSummary(new LevelStaticLightingStripResult(3, 0, 3), 1, true, false);
        StringAssert.Contains(singleLightMapOnly, "lightmaps from 3 components in 1 level");
        Assert.IsFalse(singleLightMapOnly.Contains("shadowmaps", StringComparison.OrdinalIgnoreCase));
    }
}
