using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class LevelEditorAdversarialFixesTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void LEVertexStrideMatchesStructSize()
    {
        Assert.AreEqual(Unsafe.SizeOf<LEVertex>(), LEVertex.Stride);
        Assert.AreEqual(124, LEVertex.Stride);
    }

    [TestMethod]
    public void ViewFrustum_InfiniteReversedZ_RetainsSideAndNearCulling()
    {
        var camera = new SceneCamera
        {
            Position = Vector3.Zero,
            Yaw = 0f,
            Pitch = 0f,
            FirstPerson = true,
            IsOrthographic = false,
            ZNear = 10f,
            FOV = MathF.PI / 2f,
            aspect = 1f
        };
        var frustum = new ViewFrustum();
        frustum.Update(camera.ViewMatrix * camera.ProjectionMatrix, depthClipEnabled: true);

        // Inside frustum in front of camera (+X forward in UE3 world space)
        Assert.IsTrue(frustum.Intersects(new BoxSphereBounds { Origin = new Vector3(100, 0, 0), BoxExtent = new Vector3(5, 5, 5), SphereRadius = 9 }));
        // Behind the near plane
        Assert.IsFalse(frustum.Intersects(new BoxSphereBounds { Origin = new Vector3(-100, 0, 0), BoxExtent = new Vector3(5, 5, 5), SphereRadius = 9 }));
        // Far outside the side plane
        Assert.IsFalse(frustum.Intersects(new BoxSphereBounds { Origin = new Vector3(100, 500, 0), BoxExtent = new Vector3(5, 5, 5), SphereRadius = 9 }));
    }

    [TestMethod]
    public void MaterialInstanceConstant_CircularParentChain_DoesNotOverflow()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("CircularMic.pcc", MEGame.LE3);
        ExportEntry micA = package.CreateExport("MIC_A", "MaterialInstanceConstant", null, indexed: false);
        ExportEntry micB = package.CreateExport("MIC_B", "MaterialInstanceConstant", null, indexed: false);
        micA.WriteProperties([new ObjectProperty(micB, "Parent")]);
        micB.WriteProperties([new ObjectProperty(micA, "Parent")]);

        using var cache = new PackageCache();
        var material = new MaterialInstanceConstantLevelEditor(micA, cache);
        Assert.IsNotNull(material);
        Assert.AreEqual(0, material.Textures.Count);
    }

    [TestMethod]
    public void StaticLightingStripper_RemovesIrrelevantLightsProperty()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("StripIrrelevantLights.pcc", MEGame.LE3);
        ExportEntry smc = package.CreateExport("StaticMeshComponent_0", "StaticMeshComponent", null, indexed: false);
        smc.WriteProperties([new ArrayProperty<StructProperty>([CommonStructs.GuidProp(Guid.NewGuid())], "IrrelevantLights")]);
        smc.WriteBinary(new StaticMeshComponent
        {
            LODData =
            [
                new StaticMeshComponentLODInfo
                {
                    LightMap = new LightMap_2D
                    {
                        LightMapType = ELightMapType.LMT_2D,
                        LightGuids = [Guid.NewGuid()],
                        Texture1 = 10,
                        ScaleVector1 = Vector3.One,
                        Texture2 = 11,
                        ScaleVector2 = Vector3.One,
                        Texture3 = 12,
                        ScaleVector3 = Vector3.One,
                        CoordinateScale = Vector2.One,
                        CoordinateBias = Vector2.Zero
                    },
                    ShadowMaps = [],
                    ShadowVertexBuffers = []
                }
            ]
        });

        LevelStaticLightingStripResult result = LevelStaticLightingStripper.Strip(package, stripLightMaps: true, stripShadowMaps: false);
        Assert.AreEqual(1, result.ComponentsModified);
        Assert.IsNull(smc.GetProperty<ArrayProperty<StructProperty>>("IrrelevantLights"),
            "Stripping baked static lighting must remove stale IrrelevantLights so lights can illuminate the component.");
    }

    [TestMethod]
    public void TerrainStrokeLocalBrush_HandlesNegativeAndZeroDrawScale()
    {
        var (innerNeg, outerNeg, strengthNeg) = TerrainStroke.LocalBrush(100f, 50f, 10f, 0.1f, -2f, new Vector3(-2f, 2f, -4f));
        Assert.IsTrue(float.IsFinite(innerNeg) && innerNeg > 0f);
        Assert.IsTrue(float.IsFinite(outerNeg) && outerNeg > innerNeg);
        Assert.IsTrue(float.IsFinite(strengthNeg) && strengthNeg > 0f);

        var (innerZero, outerZero, strengthZero) = TerrainStroke.LocalBrush(100f, 50f, 10f, 0.1f, 0f, Vector3.Zero);
        Assert.IsTrue(float.IsFinite(innerZero) && innerZero > 0f);
        Assert.IsTrue(float.IsFinite(outerZero) && outerZero > innerZero);
        Assert.IsTrue(float.IsFinite(strengthZero) && strengthZero > 0f);
    }

    [TestMethod]
    [DataRow("PointLight", "PointLightComponent", StaticLightingLightType.Point)]
    [DataRow("SpotLight", "SpotLightComponent", StaticLightingLightType.Spot)]
    [DataRow("DirectionalLight", "DirectionalLightComponent", StaticLightingLightType.Directional)]
    [DataRow("SkyLight", "SkyLightComponent", StaticLightingLightType.Sky)]
    public void StaticLightingBaker_TryCreateLight_ExtractsAllILightProxyTypes(
        string actorClass, string componentClass, StaticLightingLightType expectedType)
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("BakeLights.pcc", MEGame.LE3);
        ExportEntry actorExport = package.CreateExport(actorClass + "_0", actorClass, null, indexed: false);
        ExportEntry componentExport = package.CreateExport(componentClass + "_0", componentClass, actorExport, indexed: false);
        Guid lightGuid = Guid.NewGuid();
        componentExport.WriteProperties([
            CommonStructs.GuidProp(lightGuid, "LightGuid"),
            new FloatProperty(2.5f, "Brightness"),
            new FloatProperty(512f, "Radius"),
            new BoolProperty(true, "bEnabled")
        ]);
        actorExport.WriteProperties([
            new ObjectProperty(componentExport, "LightComponent"),
            CommonStructs.Vector3Prop(new Vector3(10, 20, 30), "location")
        ]);

        var editor = new TestEditor();
        LightActorProxy proxy = ForkActorProxies.CreateLight(editor, actorExport);
        try
        {
            Assert.IsTrue(StaticLightingBaker.TryCreateLight(proxy, out StaticLightingLight light),
                $"Expected StaticLightingBaker.TryCreateLight to extract {actorClass}.");
            Assert.AreEqual(expectedType, light.Type);
            Assert.AreEqual(lightGuid, light.Guid);
        }
        finally
        {
            proxy.Dispose();
        }
    }

    private sealed class TestEditor : IActorEditorContext
    {
        public LevelEditorRenderContext RenderContext { get; } = new();
        public bool IsApplyingUndoRedo => true;
    }
}
