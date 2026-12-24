using System;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.BinaryConverters.Shaders;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LegendaryExplorer.Tests.Tools.LevelEditor;

[TestClass]
public class MaterialShaderPreparationTests
{
    [DataTestMethod]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void RepeatedMaterialsShareTheParsedPackageShaders(MEGame game)
    {
        using var fixture = new MaterialFixture(game);
        var first = new MaterialRenderProxy(fixture.Context, fixture.Material);
        var second = new MaterialRenderProxy(fixture.Context, fixture.Material);
        ShaderCache parsedCache = fixture.Context.GetSeekFreeShaderCache(fixture.Material.FileRef);

        Assert.IsTrue(first.CanRenderWithGameShaders, first.GameShaderError);
        Assert.IsTrue(second.CanRenderWithGameShaders, second.GameShaderError);
        Assert.AreSame(parsedCache.Shaders[fixture.PreviewVertexId], first.UnrealVertexShader);
        Assert.AreSame(first.UnrealVertexShader, second.UnrealVertexShader,
            "Repeated mesh instances must reuse the parsed package shader rather than reparsing its cache.");
        Assert.AreSame(first.UnrealPixelShader, second.UnrealPixelShader);
    }

    [DataTestMethod]
    [DataRow(MEGame.LE2)]
    [DataRow(MEGame.LE3)]
    public void LightmappedPreviewIsReadyWithItsAuthoredPolicyAfterThePendingLoad(MEGame game)
    {
        using var fixture = new MaterialFixture(game);
        var preview = new LEShaderPreviewMaterial(fixture.Context, fixture.Material,
            lightMapType: ELightMapType.LMT_2D);
        MaterialRenderProxy material = preview.RenderProxy;
        // Upstream queues a preview's shaders at construction, with its light-map policy, and loads them off the render thread
        Assert.IsTrue(material.AwaitsGameShaderLoad);
        Assert.IsFalse(material.CanRenderWithGameShaders, "Queued shaders aren't loaded in the middle of a frame.");
        fixture.Context.LoadPendingGameShaders();

        Assert.IsTrue(material.CanRenderWithGameShaders, material.GameShaderError);
        Assert.IsTrue(material.UsesLightMap,
            "A mesh's initial shader preparation must use its actual lightmap policy.");
        Assert.AreEqual(ELightMapType.LMT_2D, material.LightMapType);
        Assert.AreEqual(fixture.LightMapVertexId, material.UnrealVertexShader.Guid);
        Assert.AreEqual(fixture.LightMapPixelId, material.UnrealPixelShader.Guid);
        // Direct consumers retain the existing eager, no-lightmap behavior.
        var direct = new MaterialRenderProxy(fixture.Context, fixture.Material);
        Assert.IsTrue(direct.CanRenderWithGameShaders, direct.GameShaderError);
        Assert.IsFalse(direct.UsesLightMap);
        Assert.AreEqual(fixture.PreviewVertexId, direct.UnrealVertexShader.Guid);
    }

    [TestMethod]
    public void SharedPreviewMaterialsDeduplicateAndInvalidateCleanly()
    {
        using var fixture = new MaterialFixture(MEGame.LE3, sharePreviewMaterials: true);

        var first = fixture.Context.GetOrCreateSharedMaterial(fixture.Material, ELightMapType.LMT_2D, decal: false, level: fixture.Material.FileRef);
        var second = fixture.Context.GetOrCreateSharedMaterial(fixture.Material, ELightMapType.LMT_2D, decal: false, level: fixture.Material.FileRef);
        var differentPolicy = fixture.Context.GetOrCreateSharedMaterial(fixture.Material, ELightMapType.LMT_None, decal: false, level: fixture.Material.FileRef);

        Assert.AreSame(first, second, "Identical static material and lightmap policy must share one LEShaderPreviewMaterial.");
        Assert.IsTrue(first.IsShared);
        Assert.AreNotSame(first, differentPolicy, "Different lightmap policies must not share a preview material.");

        fixture.Context.LoadPendingGameShaders();
        Assert.IsTrue(first.RenderProxy.CanRenderWithGameShaders, first.RenderProxy.GameShaderError);
        Assert.IsTrue(differentPolicy.RenderProxy.CanRenderWithGameShaders, differentPolicy.RenderProxy.GameShaderError);

        fixture.Context.InvalidatePreviewResources(fixture.Material.FileRef, new System.Collections.Generic.HashSet<int> { fixture.Material.UIndex });
        var afterInvalidate = fixture.Context.GetOrCreateSharedMaterial(fixture.Material, ELightMapType.LMT_2D, decal: false, level: fixture.Material.FileRef);
        Assert.AreNotSame(first, afterInvalidate, "InvalidatePreviewResources must evict cached shared preview materials.");
    }

    private sealed class MaterialFixture : IDisposable
    {
        private readonly IMEPackage package;
        public MeshRenderContext Context { get; }
        public ExportEntry Material { get; }
        public Guid PreviewVertexId { get; } = Guid.NewGuid();
        public Guid LightMapVertexId { get; } = Guid.NewGuid();
        public Guid LightMapPixelId { get; } = Guid.NewGuid();

        public MaterialFixture(MEGame game, bool sharePreviewMaterials = false)
        {
            Context = new MeshRenderContext { SharePreviewMaterials = sharePreviewMaterials };
            LegendaryExplorerCore.LegendaryExplorerCoreLib.InitLib(System.Threading.Tasks.TaskScheduler.Default);
            package = MEPackageHandler.CreateMemoryEmptyPackage("MaterialShaderPreparation.pcc", game);
            Material = package.CreateExport("Terrain", "Material", indexed: false);
            var binary = LegendaryExplorerCore.Unreal.BinaryConverters.Material.Create();
            binary.SM3MaterialResource.ID = Guid.NewGuid();
            Material.WriteBinary(binary);

            var map = new MaterialShaderMap
            {
                ID = binary.SM3MaterialResource.ID,
                FriendlyName = "Terrain shader preparation",
                StaticParameters = (StaticParameterSet)binary.SM3MaterialResource.ID,
                Shaders = [],
                MeshShaderMaps = [new MeshShaderMap { VertexFactoryType = "FLocalVertexFactory", Shaders = [] }],
                UniformPixelScalarExpressions = [],
                UniformPixelVectorExpressions = [],
                UniformVertexScalarExpressions = [],
                UniformVertexVectorExpressions = [],
                Uniform2DTextureExpressions = [],
                UniformCubeTextureExpressions = []
            };
            var cache = ShaderCache.Create();
            cache.MaterialShaderMaps.Add(map.StaticParameters, map);
            AddShader(new TBasePassVertexShader<FNullPolicy, FNullPolicy>
            {
                Guid = PreviewVertexId,
                ShaderType = "TBasePassVertexShaderFNoLightMapPolicyFNoDensityPolicy",
                VertexFactoryParameters = LocalFactory(),
                MaterialParameters = VertexParameters()
            });
            AddShader(new TBasePassPixelShader<FNullPolicy>
            {
                Guid = Guid.NewGuid(),
                ShaderType = "TBasePassPixelShaderFNoLightMapPolicySkyLight",
                MaterialParameters = PixelParameters()
            });
            AddShader(new TBasePassVertexShader<FLightMapTexturePolicy.VertexParametersType, FNullPolicy>
            {
                Guid = LightMapVertexId,
                ShaderType = "TBasePassVertexShaderFDirectionalLightMapTexturePolicyFNoDensityPolicy",
                VertexFactoryParameters = LocalFactory(),
                MaterialParameters = VertexParameters()
            });
            AddShader(new TBasePassPixelShader<FLightMapTexturePolicy.PixelParametersType>
            {
                Guid = LightMapPixelId,
                ShaderType = "TBasePassPixelShaderFDirectionalLightMapTexturePolicyNoSkyLight",
                MaterialParameters = PixelParameters()
            });
            package.CreateExport("SeekFreeShaderCache", "ShaderCache", indexed: false).WriteBinary(cache);

            void AddShader(Shader shader)
            {
                // These tests exercise cooked cache serialization and shader selection without a GPU.
                shader.ShaderByteCode = [];
                shader.Platform = 5;
                shader.Frequency = shader is TBasePassPixelShader<FNullPolicy>
                    or TBasePassPixelShader<FLightMapTexturePolicy.PixelParametersType>
                    ? Shader.ShaderFrequency.Pixel : Shader.ShaderFrequency.Vertex;
                cache.Shaders.Add(shader.Guid, shader);
                map.MeshShaderMaps[0].Shaders.Add(shader.ShaderType,
                    new ShaderReference { Id = shader.Guid, ShaderType = shader.ShaderType });
            }
        }

        private static FVertexFactoryParameterRef LocalFactory() => new()
        {
            VertexFactoryType = "FLocalVertexFactory",
            Parameters = new FLocalVertexFactoryShaderParameters()
        };

        private static FMaterialVertexShaderParameters VertexParameters() => new()
        {
            UniformVertexScalarShaderParameters = [],
            UniformVertexVectorShaderParameters = []
        };

        private static FMaterialPixelShaderParameters PixelParameters() => new()
        {
            UniformPixelScalarShaderParameters = [],
            UniformPixelVectorShaderParameters = [],
            UniformPixel2DShaderResourceParameters = [],
            UniformPixelCubeShaderResourceParameters = []
        };

        public void Dispose() => package.Dispose();
    }
}
