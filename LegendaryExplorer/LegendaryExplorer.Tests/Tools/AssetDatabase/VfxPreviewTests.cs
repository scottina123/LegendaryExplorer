using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.Classes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;

namespace LegendaryExplorer.Tests.Tools.AssetDatabase;

[TestClass]
public class VfxPreviewTests
{
    [ClassInitialize]
    public static void Initialize(TestContext _) => LegendaryExplorerCoreLib.InitLib(TaskScheduler.Default);

    [TestMethod]
    public void InGameShaderPreviewIsEnabledByDefault()
    {
        var context = new VfxPreviewRenderContext();

        Assert.IsTrue(context.UseGameShader);
    }

    [TestMethod]
    public void PreviewActorIsVisibleByDefault()
    {
        var context = new VfxPreviewRenderContext();

        Assert.IsFalse(context.HideActor);
    }

    [TestMethod]
    public void VfxViewportUsesFreeFlyCameraByDefault()
    {
        var context = new VfxPreviewRenderContext();

        Assert.IsTrue(context.Camera.FirstPerson);
    }

    [TestMethod]
    public void NativeSpriteVertexPopulatesEveryFactoryInput()
    {
        var vertex = new ParticleVertex(
            new Vector3(1, 2, 3),
            new Vector3(4, 5, 6),
            new Vector3(7, 8, 9),
            10,
            new Vector4(11, 12, 13, 14),
            new Vector4(15, 16, 17, 18),
            new Vector4(19, 20, 21, 22),
            new Vector4(23, 24, 25, 26));
        var values = new float[ParticleVertex.Stride / sizeof(float)];

        vertex.ToFloats(values);

        CollectionAssert.AreEqual(new float[]
        {
            1, 2, 3, 1,
            4, 5, 6, 1,
            7, 8, 9,
            10,
            11, 12, 13, 14,
            15, 16, 17, 18,
            19, 20, 21, 22,
            23, 24, 25, 26
        }, values);
        CollectionAssert.AreEqual(
            new[] { "POSITION0", "NORMAL0", "TANGENT0", "BLENDWEIGHT0", "TEXCOORD0", "TEXCOORD1", "TEXCOORD2", "TEXCOORD3" },
            ParticleVertex.InputElements.Select(element => $"{element.SemanticName}{element.SemanticIndex}").ToArray());
    }

    [TestMethod]
    public void NativeBeamTrailVertexPopulatesEveryFactoryInput()
    {
        var vertex = new ParticleBeamTrailVertex(
            new Vector3(1, 2, 3),
            new Vector3(4, 5, 6),
            new Vector3(7, 8, 9),
            new Vector4(10, 11, 12, 13),
            14,
            new Vector4(15, 16, 17, 18),
            new Vector4(19, 20, 21, 22));
        var values = new float[ParticleBeamTrailVertex.Stride / sizeof(float)];

        vertex.ToFloats(values);

        CollectionAssert.AreEqual(new float[]
        {
            1, 2, 3, 1,
            4, 5, 6, 1,
            7, 8, 9,
            10, 11, 12, 13,
            14,
            15, 16, 17, 18,
            19, 20, 21, 22
        }, values);
        CollectionAssert.AreEqual(
            new[] { "POSITION0", "NORMAL0", "TANGENT0", "TEXCOORD0", "BLENDWEIGHT0", "TEXCOORD1", "TEXCOORD2" },
            ParticleBeamTrailVertex.InputElements.Select(element => $"{element.SemanticName}{element.SemanticIndex}").ToArray());
    }

    [TestMethod]
    public void NativeFactoryLayoutValidatorAcceptsCompleteSpriteAndBeamContracts()
    {
        const string spriteShader = """
struct VSInput
{
    float4 Position : POSITION0;
    float4 OldPosition : NORMAL0;
    float3 Size : TANGENT0;
    float Rotation : BLENDWEIGHT0;
    float4 UV : TEXCOORD0;
    float4 Color : TEXCOORD1;
    float4 SubUV : TEXCOORD2;
    float4 DynamicParameter : TEXCOORD3;
};
float4 main(VSInput input) : SV_POSITION
{
    return input.Position + input.OldPosition + input.UV + input.Color + input.SubUV
        + input.DynamicParameter + float4(input.Size, input.Rotation);
}
""";
        const string beamShader = """
struct VSInput
{
    float4 Position : POSITION0;
    float4 DirectionReference : NORMAL0;
    float3 Tangent : TANGENT0;
    float4 UV : TEXCOORD0;
    float Rotation : BLENDWEIGHT0;
    float4 Color : TEXCOORD1;
};
float4 main(VSInput input) : SV_POSITION
{
    return input.Position + input.DirectionReference + input.UV + input.Color
        + float4(input.Tangent, input.Rotation);
}
""";
        using CompilationResult sprite = ShaderBytecode.Compile(spriteShader, "main", "vs_5_0");
        using CompilationResult beam = ShaderBytecode.Compile(beamShader, "main", "vs_5_0");

        Assert.IsTrue(MeshRenderContext.ValidateVertexFactoryInputLayout<ParticleVertex>(
            "FParticleSubUVDynamicParameterVertexFactory", sprite.Bytecode.Data, out string spriteError), spriteError);
        Assert.IsTrue(MeshRenderContext.ValidateVertexFactoryInputLayout<ParticleBeamTrailVertex>(
            "FParticleBeamTrailVertexFactory", beam.Bytecode.Data, out string beamError), beamError);
        Assert.IsFalse(MeshRenderContext.ValidateVertexFactoryInputLayout<WorldVertex>(
            "FParticleSubUVDynamicParameterVertexFactory", sprite.Bytecode.Data, out string incompleteError));
        StringAssert.Contains(incompleteError, "BLENDWEIGHT0");
    }

    [TestMethod]
    public void CanonicalFactoryValidationDoesNotDependOnShaderOptimization()
    {
        const string optimizedShader = "float4 main(float4 position : POSITION0) : SV_POSITION { return position; }";
        using CompilationResult shader = ShaderBytecode.Compile(optimizedShader, "main", "vs_5_0");

        Assert.IsTrue(MeshRenderContext.ValidateVertexFactoryInputLayout<ParticleVertex>(
            "FParticleSubUVDynamicParameterVertexFactory", shader.Bytecode.Data, out string completeError), completeError);
        Assert.IsFalse(MeshRenderContext.ValidateVertexFactoryInputLayout<WorldVertex>(
            "FParticleSubUVDynamicParameterVertexFactory", shader.Bytecode.Data, out string incompleteError));
        StringAssert.Contains(incompleteError, "BLENDWEIGHT0");
    }

    [TestMethod]
    public void ClientEffectReadsNamedActorMaterialEffects()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxActorMaterialEffectTest.pcc", MEGame.ME3);
        ExportEntry clientEffect = package.CreateExport("Tears_Human_Heavy", "RvrClientEffect", indexed: false);
        ExportEntry module = package.CreateExport("RvrCEffectModuleEffectsMaterial_0", "RvrCEffectModuleEffectsMaterial", indexed: false);
        module.WriteProperty(new NameProperty("Tears", "m_nmEffect"));
        module.WriteProperty(new NameProperty("Material", "m_nmTag"));
        clientEffect.WriteProperty(new ArrayProperty<ObjectProperty>("m_lstModules")
        {
            new(module.UIndex)
        });

        VfxPreviewDefinition definition = new WrappedVfxSourceAdapter().CreateDefinition(clientEffect);

        Assert.AreEqual(1, definition.ActorMaterialEffects.Count);
        Assert.AreEqual("Tears", definition.ActorMaterialEffects[0].EffectName);
        Assert.AreEqual("Material", definition.ActorMaterialEffects[0].TargetTag);
    }

    [TestMethod]
    public void RvrEffectMaterialResolverSelectsOnlyAdvertisedEffect()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("RvrMaterialEffectTest.pcc", MEGame.ME3);
        ExportEntry tearsMaterial = package.CreateExport("CombinedEffect_Tears", "Material", indexed: false);
        ExportEntry multiplexor = package.CreateExport("RvrMaterialMultiplexor_0", "RvrMaterialMultiplexor", indexed: false);
        multiplexor.WriteProperty(new ArrayProperty<StructProperty>("m_lstParents")
        {
            new("RvrMultiplexorEntry", new PropertyCollection
            {
                new ObjectProperty(tearsMaterial.UIndex, "m_pMaterial"),
                new NameProperty("Tears", "m_nmTag")
            })
        });
        ExportEntry effectUser = package.CreateExport("Human_Head_USER", "RvrEffectsMaterialUser", indexed: false);
        effectUser.WriteProperty(new ObjectProperty(multiplexor.UIndex, "m_pMultiplexor"));
        ExportEntry actorMaterial = package.CreateExport("Human_Head_MIC", "MaterialInstanceConstant", indexed: false);
        actorMaterial.WriteProperty(new ObjectProperty(effectUser.UIndex, "Parent"));

        Assert.AreSame(tearsMaterial, actorMaterial.ResolveRvrEffectMaterial("Tears"));
        Assert.IsNull(actorMaterial.ResolveRvrEffectMaterial("Cryo"));
    }

    [TestMethod]
    public void ClientEffectDoesNotCreateProceduralHelperLines()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxClientEffectTest.pcc", MEGame.ME3);
        ExportEntry clientEffect = package.CreateExport("ClientEffect_0", "RvrClientEffect", indexed: false);
        ExportEntry lensFlare = package.CreateExport("LensFlare_0", "RvrCEffectModuleLensFlare", indexed: false);
        clientEffect.WriteProperty(new ObjectProperty(lensFlare.UIndex, "m_pLensFlare"));

        VfxPreviewDefinition definition = new WrappedVfxSourceAdapter().CreateDefinition(clientEffect);

        Assert.IsFalse(definition.Emitters.Any(emitter => emitter.RenderMode == VfxEmitterRenderMode.Procedural));
    }

    [TestMethod]
    public void LegacyVfxTemplateRetainsStandaloneVisualMarker()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxTemplateTest.pcc", MEGame.ME2);
        ExportEntry template = package.CreateExport("Template_0", "BioVFXTemplate", indexed: false);
        ExportEntry cameraShake = package.CreateExport("CameraShake_0", "BioCameraShake", indexed: false);
        template.WriteProperty(new ObjectProperty(cameraShake.UIndex, "CameraShake"));

        VfxPreviewDefinition definition = new WrappedVfxSourceAdapter().CreateDefinition(template);

        Assert.IsTrue(definition.Emitters.Any(emitter => emitter.RenderMode == VfxEmitterRenderMode.Procedural));
    }

    [TestMethod]
    public void CurveDistributionInterpolatesSamples()
    {
        var distribution = new VfxCurveFloatDistribution([0, 10, 20]);

        Assert.AreEqual(5, distribution.Evaluate(0.25f, 0), 0.0001f);
        Assert.AreEqual(15, distribution.Evaluate(0.75f, 0), 0.0001f);
    }

    [TestMethod]
    public void RawFloatDistributionUsesTimeAndRandomRanges()
    {
        var distribution = new VfxRawFloatDistribution([0, 10, 20, 30], 2, 2, 0, 1, -1);

        Assert.AreEqual(5, distribution.Evaluate(0, 0.5f), 0.0001f);
        Assert.AreEqual(25, distribution.Evaluate(1, 0.5f), 0.0001f);
        Assert.AreEqual(15, distribution.Evaluate(0.5f, 0.5f), 0.0001f);
    }

    [TestMethod]
    public void RawVectorDistributionUsesTimeAndRandomRanges()
    {
        var distribution = new VfxRawVectorDistribution(
            [Vector3.Zero, Vector3.One, new Vector3(2), new Vector3(4)],
            2,
            2,
            0,
            1,
            new Vector3(-1));

        Assert.AreEqual(new Vector3(0.5f), distribution.Evaluate(0, 0.5f));
        Assert.AreEqual(new Vector3(3), distribution.Evaluate(1, 0.5f));
        Assert.AreEqual(new Vector3(1.75f), distribution.Evaluate(0.5f, 0.5f));
    }

    [TestMethod]
    public void RawDistributionTimeScaleIsSamplesPerSecondRatherThanNormalizedMultiplier()
    {
        var distribution = new VfxRawFloatDistribution(
            Enumerable.Range(0, 21).Select(value => (float)value).ToArray(),
            1,
            1,
            0,
            20,
            -1);

        Assert.AreEqual(5, distribution.Evaluate(0.25f, 0), 0.0001f);
        Assert.AreEqual(10, distribution.Evaluate(0.5f, 0), 0.0001f);
        Assert.AreEqual(20, distribution.Evaluate(1, 0), 0.0001f);
    }

    [TestMethod]
    public void ParticleParameterDistributionUsesItsAuthoredVectorDefault()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxParticleParameterTest.pcc", MEGame.ME3);
        ExportEntry distribution = package.CreateExport("DistributionVectorParticleParameter_0", "DistributionVectorParticleParameter", indexed: false);
        distribution.WriteProperty(CommonStructs.Vector3Prop(new Vector3(50, 5, 1), "Constant"));
        ExportEntry module = package.CreateExport("ParticleModuleColorOverLife_0", "ParticleModuleColorOverLife", indexed: false);
        module.WriteProperty(new StructProperty("BioRawDistributionRwVector3", new PropertyCollection
        {
            new ObjectProperty(distribution.UIndex, "Distribution"),
            new ArrayProperty<StructProperty>("LookupTable")
        }, "ColorOverLifeRw"));

        IVfxDistribution<Vector3> parsed = ParticleSystemSourceAdapter.ReadVectorDistribution(
            module,
            Vector3.Zero,
            "ColorOverLifeRw");

        Assert.AreEqual(new Vector3(50, 5, 1), parsed.Evaluate(0.5f, 0.5f));
    }

    [TestMethod]
    public void NonTransparentAlphaWithBlackRgbBackgroundUsesLuminanceCoverage()
    {
        byte[] argbPixels =
        [
            0, 0, 0, 8,
            80, 90, 100, 107
        ];

        Assert.IsTrue(VfxPreviewRenderContext.ShouldUseLuminanceForOpacity(argbPixels));
    }

    [TestMethod]
    public void TrulyTransparentTextureKeepsAuthoredAlphaCoverage()
    {
        byte[] argbPixels =
        [
            0, 0, 0, 0,
            80, 90, 100, 107
        ];

        Assert.IsFalse(VfxPreviewRenderContext.ShouldUseLuminanceForOpacity(argbPixels));
    }

    [TestMethod]
    public void ExplicitAlphaSourceWithOpaqueCardBackgroundUsesLuminanceCoverage()
    {
        VfxOpacitySource resolved = VfxPreviewRenderContext.ApplyTextureOpacityFallback(
            VfxOpacitySource.TextureAlpha,
            VfxBlendMode.Translucent,
            hasAlphaChannel: true,
            alphaNeedsLuminance: true);

        Assert.AreEqual(VfxOpacitySource.TextureLuminance, resolved);
    }

    [TestMethod]
    public void AssetDatabaseMaterialParentPathMatchesImportPath()
    {
        var record = new MaterialRecord { ParentPackage = "BioVFX_Env_Fire/Materials", MaterialName = "Fire_Gout" };

        Assert.AreEqual("BioVFX_Env_Fire.Materials.Fire_Gout", AssetDatabaseWindow.GetVfxMaterialPath(record));
    }

    [TestMethod]
    public void AssetDatabaseTextureParentPathMatchesImportPath()
    {
        var record = new TextureRecord { ParentPackage = "BioVFX_Env_Fire/Textures", TextureName = "Fire_Sparks" };

        Assert.AreEqual("BioVFX_Env_Fire.Textures.Fire_Sparks", AssetDatabaseWindow.GetVfxTexturePath(record));
    }

    [TestMethod]
    public void BillboardDistanceIncludesOrbitOffset()
    {
        var particle = new VfxParticle
        {
            Position = new Vector3(1, 2, 3),
            OrbitOffset = new Vector3(4, 0, 0)
        };

        Assert.AreEqual(38, VfxBillboardRenderer.DistanceSquared(particle, Vector3.Zero), 0.0001f);
    }

    [TestMethod]
    public void PropertyCoverageRetainsUnsupportedInterpreterProperties()
    {
        var definition = new VfxPreviewDefinition();
        definition.PropertyCoverage.Add(new VfxPropertyCoverage(
            "ParticleSystem.Emitter.Module",
            "ParticleModuleExample",
            "ExampleProperty",
            VfxPropertyCoverageStatus.Unsupported));

        VfxPropertyCoverage coverage = definition.PropertyCoverage[0];
        Assert.AreEqual("ExampleProperty", coverage.PropertyName);
        Assert.AreEqual(VfxPropertyCoverageStatus.Unsupported, coverage.Status);
    }

    [DataTestMethod]
    [DataRow("BioVFX.Textures.BubbleSprite_NRM", "BubbleSprite_NRM")]
    [DataRow("BioVFX.Distortion.Fx_distort_06", "Fx_distort_06")]
    [DataRow("BioVFX.Cube_Maps.Ref_Cube_Map", "Ref_Cube_Map")]
    [DataRow("BioVFX.Textures.FireNormalMap", "FireNormalMap")]
    public void AuxiliaryMaterialTexturesAreNotUsedAsParticleColor(string path, string name)
    {
        Assert.IsTrue(VfxPreviewRenderContext.IsAuxiliaryParticleTexture(path, name));
    }

    [DataTestMethod]
    [DataRow("BioVFX.Textures.BubbleSprite", "BubbleSprite")]
    [DataRow("BioVFX.Textures.vfx_smoke_thick", "vfx_smoke_thick")]
    [DataRow("BioVFX.Textures.Fire_Opacity", "Fire_Opacity")]
    public void ParticleColorTexturesAreNotClassifiedAsAuxiliary(string path, string name)
    {
        Assert.IsFalse(VfxPreviewRenderContext.IsAuxiliaryParticleTexture(path, name));
    }

    [DataTestMethod]
    [DataRow("PF_DXT3")]
    [DataRow("PF_DXT5")]
    [DataRow("PF_A8R8G8B8")]
    [DataRow("PF_A8")]
    public void AlphaCapableParticleTextureFormatsPreserveTextureAlpha(string format)
    {
        Assert.IsTrue(VfxPreviewRenderContext.TextureFormatHasAlpha(format));
    }

    [DataTestMethod]
    [DataRow("PF_DXT1")]
    [DataRow("PF_R8G8B8")]
    [DataRow("PF_BC5")]
    public void NoAlphaParticleTextureFormatsRequireGraphDerivedCoverage(string format)
    {
        Assert.IsFalse(VfxPreviewRenderContext.TextureFormatHasAlpha(format));
    }

    [TestMethod]
    public void PreviewLodDefaultsToHighestDetailWithoutCameraDistance()
    {
        Assert.AreEqual(0, ParticleSystemSourceAdapter.SelectPreviewLodIndex(
            [0, 3000, 6000],
            [new(false), new(false), new(false)],
            null));
    }

    [TestMethod]
    public void PreviewLodUsesSerializedDistanceThresholds()
    {
        Assert.AreEqual(1, ParticleSystemSourceAdapter.SelectPreviewLodIndex(
            [0, 3000, 6000],
            [new(false), new(false), new(false)],
            4500));
    }

    [TestMethod]
    public void DisabledSelectedEmitterLodFallsBackToNearestEnabledChild()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxLodFallbackTest.pcc", MEGame.ME3);
        ExportEntry emitter = package.CreateExport("ParticleSpriteEmitter_0", "ParticleSpriteEmitter", indexed: false);
        ExportEntry disabled = package.CreateExport("ParticleLODLevel_0", "ParticleLODLevel", indexed: false);
        disabled.WriteProperty(new BoolProperty(false, "bEnabled"));
        ExportEntry enabled = package.CreateExport("ParticleLODLevel_1", "ParticleLODLevel", indexed: false);
        emitter.WriteProperty(new ArrayProperty<ObjectProperty>("LODLevels")
        {
            new(disabled.UIndex),
            new(enabled.UIndex)
        });

        Assert.AreSame(enabled, ParticleSystemSourceAdapter.SelectEmitterLod(emitter, 0));
    }

    [TestMethod]
    public void EmitterWithAllLodsDisabledStillUsesNearestCookedChildForPreview()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxDisabledLodFallbackTest.pcc", MEGame.LE3);
        ExportEntry emitter = package.CreateExport("ParticleSpriteEmitter_0", "ParticleSpriteEmitter", indexed: false);
        ExportEntry first = package.CreateExport("ParticleLODLevel_0", "ParticleLODLevel", indexed: false);
        first.WriteProperty(new BoolProperty(false, "bEnabled"));
        ExportEntry second = package.CreateExport("ParticleLODLevel_1", "ParticleLODLevel", indexed: false);
        second.WriteProperty(new BoolProperty(false, "bEnabled"));
        emitter.WriteProperty(new ArrayProperty<ObjectProperty>("LODLevels")
        {
            new(first.UIndex),
            new(second.UIndex)
        });

        Assert.AreSame(second, ParticleSystemSourceAdapter.SelectEmitterLod(emitter, 1));
    }

    /// <summary>
    /// A looping system with a warmup time whose emitters finish at once (here: none) used to restart during warmup, warm up again, and
    /// overflow the stack: the Level Editor crashed opening LE2 TwrHub 400CarPort ported to LE3.
    /// </summary>
    [TestMethod]
    public void LoopingWarmupWhoseEmittersFinishAtOnceDoesNotRecurse()
    {
        var definition = new VfxPreviewDefinition { WarmupTime = 2 };
        var simulation = new VfxSimulation { Loop = true };

        simulation.Load(definition);
        simulation.Tick(0.1f);

        Assert.IsTrue(simulation.IsPlaying);
        Assert.AreEqual(0, simulation.ParticleCount);
    }

    [TestMethod]
    public void DynamicParametersEvaluateUserAndVelocityChannels()
    {
        var definition = new VfxPreviewDefinition();
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialVelocity = new VfxConstantDistribution<Vector3>(new Vector3(3, 4, 0)),
            DynamicParameters =
            [
                new(new VfxConstantDistribution<float>(2), VfxDynamicParameterValueMethod.UserSet, false, true, false),
                new(new VfxConstantDistribution<float>(0.5f), VfxDynamicParameterValueMethod.VelocityMagnitude, false, false, true)
            ]
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.01f);

        VfxParticle particle = simulation.Emitters.Single().Particles.Single();
        Assert.AreEqual(2, particle.DynamicParameter.X, 0.0001f);
        Assert.AreEqual(2.5f, particle.DynamicParameter.Y, 0.0001f);
    }

    [TestMethod]
    public void FixedBoundsTransformUsesAllEightCorners()
    {
        var local = new VfxBounds(new Vector3(-1, -2, -3), new Vector3(1, 2, 3));
        Matrix4x4 transform = Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(10, 20, 30);

        VfxBounds world = VfxBoundsMath.Transform(local, transform);

        AssertVector(new Vector3(8, 19, 27), world.Minimum);
        AssertVector(new Vector3(12, 21, 33), world.Maximum);
    }

    [TestMethod]
    public void PreviewGridTransformCentersAndScalesOversizedBoundsInsideGrid()
    {
        var bounds = new VfxBounds(new Vector3(-2000, -1000, -500), new Vector3(2000, 1000, 500));

        Matrix4x4 transform = VfxPreviewDefinition.CreateGridFittingTransform(bounds);
        VfxBounds centered = VfxBoundsMath.Transform(bounds, transform);

        AssertVector(new Vector3(-400, -200, 0), centered.Minimum);
        AssertVector(new Vector3(400, 200, 200), centered.Maximum);
        Assert.AreEqual(0.2f, transform.M11, 0.0001f);
        Assert.AreEqual(transform.M11, transform.M22, 0.0001f);
        Assert.AreEqual(transform.M11, transform.M33, 0.0001f);
    }

    [TestMethod]
    public void PreviewGridTransformAlsoScalesSmallBoundsToConsistentInitialFraming()
    {
        var bounds = new VfxBounds(new Vector3(-10, -20, -5), new Vector3(10, 20, 5));

        Matrix4x4 transform = VfxPreviewDefinition.CreateGridFittingTransform(bounds);
        VfxBounds fitted = VfxBoundsMath.Transform(bounds, transform);

        AssertVector(new Vector3(-200, -400, 0), fitted.Minimum);
        AssertVector(new Vector3(200, 400, 200), fitted.Maximum);
        Assert.AreEqual(20, transform.M11, 0.0001f);
    }

    [TestMethod]
    public void BillboardSortingUsesOriginCenteredPreviewPosition()
    {
        var particle = new VfxParticle { Position = new Vector3(110, 0, 0), Size = Vector3.One };
        Matrix4x4 transform = Matrix4x4.CreateTranslation(-100, 0, 0);

        float distance = VfxBillboardRenderer.DistanceSquared(particle, Vector3.Zero, transform);

        Assert.AreEqual(100, distance, 0.0001f);
    }

    [TestMethod]
    public void DynamicBoundsIncludeSizeOrbitAndLocalTransform()
    {
        var definition = new VfxPreviewDefinition { SystemTransform = Matrix4x4.CreateTranslation(10, 0, 0) };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            UseLocalSpace = true,
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialLocation = new VfxConstantDistribution<Vector3>(new Vector3(2, 0, 0)),
            InitialSize = new VfxConstantDistribution<Vector3>(new Vector3(4, 6, 1)),
            SpawnInitializers = { new VfxOrbitSpawnInitializer(new VfxConstantDistribution<Vector3>(new Vector3(3, 0, 0)), new VfxConstantDistribution<Vector3>(Vector3.Zero), new VfxConstantDistribution<Vector3>(Vector3.Zero), false, false, false) }
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.01f);

        Assert.IsTrue(simulation.TryGetDynamicBounds(out Vector3 minimum, out Vector3 maximum));
        AssertVector(new Vector3(13, -3, -3), minimum);
        AssertVector(new Vector3(17, 3, 3), maximum);
    }

    [TestMethod]
    public void DynamicBoundsScaleParticlePositionAndSizeWithPreviewTransform()
    {
        var definition = new VfxPreviewDefinition { SystemTransform = Matrix4x4.CreateScale(2) };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialLocation = new VfxConstantDistribution<Vector3>(new Vector3(2, 0, 0)),
            InitialSize = new VfxConstantDistribution<Vector3>(new Vector3(4, 6, 1))
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.01f);

        Assert.IsTrue(simulation.TryGetDynamicBounds(out Vector3 minimum, out Vector3 maximum));
        AssertVector(new Vector3(0, -6, -6), minimum);
        AssertVector(new Vector3(8, 6, 6), maximum);
    }

    [TestMethod]
    public void DynamicBoundsUseEachEmittersAttachmentTransform()
    {
        var definition = new VfxPreviewDefinition();
        foreach (string name in new[] { "Left", "Right" })
        {
            definition.Emitters.Add(new VfxEmitterDefinition
            {
                Name = name,
                Duration = 1,
                Loops = 1,
                Bursts = [new VfxBurst(0, 1)],
                Lifetime = new VfxConstantDistribution<float>(1),
                InitialSize = new VfxConstantDistribution<Vector3>(new Vector3(2))
            });
        }
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.01f);

        Assert.IsTrue(simulation.TryGetDynamicBounds(
            emitter => Matrix4x4.CreateTranslation(emitter.Name == "Left" ? -10 : 10, 0, 0),
            out Vector3 minimum,
            out Vector3 maximum));
        AssertVector(new Vector3(-11, -1, -1), minimum);
        AssertVector(new Vector3(11, 1, 1), maximum);
    }

    [TestMethod]
    public void SizeMultiplyLifeIsAppliedOnceInUnrealUnits()
    {
        var definition = new VfxPreviewDefinition();
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialSize = new VfxConstantDistribution<Vector3>(new Vector3(20, 30, 1)),
            SizeOverLife = new VfxConstantDistribution<Vector3>(new Vector3(0.5f, 2, 1))
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.01f);

        AssertVector(new Vector3(10, 60, 1), simulation.Emitters[0].Particles[0].Size);
    }

    [TestMethod]
    public void BillboardSubUVSelectsDeclaredAtlasCell()
    {
        var emitter = new VfxEmitterDefinition
        {
            SubImagesHorizontal = 4,
            SubImagesVertical = 2
        };

        VfxBillboardRenderer.GetSubUVs(emitter, 5, out Vector2 minimum, out Vector2 maximum);

        Assert.AreEqual(new Vector2(0.25f, 0.5f), minimum);
        Assert.AreEqual(new Vector2(0.5f, 1), maximum);
    }

    [TestMethod]
    public void SubUVMovieAdvancesFromDeclaredStartingFrame()
    {
        var definition = new VfxPreviewDefinition { Name = "SubUV" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            SpawnRate = new VfxConstantDistribution<float>(0),
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            SubImagesHorizontal = 4,
            SubImagesVertical = 2,
            SubUVFrameRate = new VfxConstantDistribution<float>(10),
            SubUVStartingFrame = 2
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.2f);

        VfxParticle particle = simulation.Emitters[0].Particles[0];
        Assert.AreEqual(1 + (particle.Age * 10), particle.SubImageIndex, 0.0001f);
    }

    [TestMethod]
    public void VelocityOverLifeMultipliesInitialVelocityWithoutCompounding()
    {
        VfxEmitterDefinition emitter = CreateDefinition().Emitters[0];
        emitter = new VfxEmitterDefinition
        {
            Duration = emitter.Duration,
            Loops = emitter.Loops,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialVelocity = new VfxConstantDistribution<Vector3>(new Vector3(2, 3, 4)),
            VelocityOverLife = new VfxConstantDistribution<Vector3>(new Vector3(0.5f, 2, 0))
        };
        var definition = new VfxPreviewDefinition { Name = "Velocity" };
        definition.Emitters.Add(emitter);
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.2f);

        Assert.AreEqual(new Vector3(1, 6, 0), simulation.Emitters[0].Particles[0].Velocity);
    }

    [TestMethod]
    public void AbsoluteVelocityOverLifeReplacesInitialVelocity()
    {
        var definition = new VfxPreviewDefinition { Name = "AbsoluteVelocity" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialVelocity = new VfxConstantDistribution<Vector3>(new Vector3(8)),
            VelocityOverLife = new VfxConstantDistribution<Vector3>(new Vector3(1, 2, 3)),
            VelocityOverLifeIsAbsolute = true
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.2f);

        Assert.AreEqual(new Vector3(1, 2, 3), simulation.Emitters[0].Particles[0].Velocity);
    }

    [TestMethod]
    public void DirectLocationOverwritesIntegratedMotionAndPreservesPreviousPosition()
    {
        var definition = new VfxPreviewDefinition { Name = "DirectLocation" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialVelocity = new VfxConstantDistribution<Vector3>(new Vector3(1000, 0, 0)),
            DirectLocation = new VfxDirectLocationDefinition(
                new VfxCurveVectorDistribution([Vector3.Zero, new Vector3(10, 0, 0)]),
                new VfxConstantDistribution<Vector3>(new Vector3(5, 0, 0)),
                new VfxConstantDistribution<Vector3>(Vector3.One))
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.01f);

        Assert.AreEqual(new Vector3(5, 0, 0), simulation.Emitters[0].Particles[0].Position);

        simulation.Tick(0.1f);

        VfxParticle particle = simulation.Emitters[0].Particles[0];
        Assert.AreEqual(6, particle.Position.X, 0.0001f);
        Assert.AreEqual(10, particle.Velocity.X, 0.001f);
        Assert.IsTrue(particle.PreviousPosition.X < particle.Position.X);
        Assert.IsTrue(particle.PreviousPosition.X > 5);
    }

    [TestMethod]
    public void NativeSubUVFramesStayInsideAtlasCellBorders()
    {
        var emitter = new VfxEmitterDefinition
        {
            SubImagesHorizontal = 4,
            SubImagesVertical = 2,
            SubUVInterpolation = VfxSubUVInterpolation.LinearBlend
        };

        VfxGameShaderRenderer.GetFrameData(
            emitter,
            5.25f,
            out Vector2 currentMinimum,
            out Vector2 currentMaximum,
            out Vector2 nextMinimum,
            out Vector2 nextMaximum,
            out float interpolation,
            400,
            200);

        Assert.AreEqual(new Vector2(0.25125f, 0.5025f), currentMinimum);
        Assert.AreEqual(new Vector2(0.49875f, 0.9975f), currentMaximum);
        Assert.AreEqual(new Vector2(0.50125f, 0.5025f), nextMinimum);
        Assert.AreEqual(new Vector2(0.74875f, 0.9975f), nextMaximum);
        Assert.AreEqual(0.25f, interpolation, 0.0001f);
    }

    [TestMethod]
    public void ColorScaleOverLifeMultipliesParticleColor()
    {
        var definition = new VfxPreviewDefinition { Name = "ColorScale" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialColor = new VfxConstantDistribution<Vector4>(new Vector4(0.8f, 0.6f, 0.4f, 1)),
            ColorScaleOverLife = new VfxConstantDistribution<Vector4>(new Vector4(0.5f, 0.25f, 2, 0.75f))
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.2f);

        Assert.AreEqual(new Vector4(0.4f, 0.15f, 0.8f, 0.75f), simulation.Emitters[0].Particles[0].Color);
    }

    [TestMethod]
    public void CylinderSurfaceSpawnHonorsHeightAxisAndAxisRestrictions()
    {
        VfxEmitterDefinition emitter = CreateCylinderEmitter(surfaceOnly: true, velocity: false, radialVelocity: true);
        var definition = new VfxPreviewDefinition { Name = "Cylinder" };
        definition.Emitters.Add(emitter);
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.1f);

        Vector3 position = simulation.Emitters[0].Particles[0].Position;
        Assert.AreEqual(10, MathF.Sqrt((position.X * position.X) + (position.Y * position.Y)), 0.0001f);
        Assert.IsGreaterThanOrEqualTo(0, position.X);
        Assert.IsLessThanOrEqualTo(0, position.Y);
        Assert.IsGreaterThanOrEqualTo(0, position.Z);
        Assert.IsLessThanOrEqualTo(2, position.Z);
    }

    [TestMethod]
    public void CylinderRadialVelocityExcludesHeightAxisAndPreservesModuleOrder()
    {
        VfxEmitterDefinition emitter = CreateCylinderEmitter(surfaceOnly: true, velocity: true, radialVelocity: true);
        emitter.SpawnInitializers.Insert(0, new VfxVelocitySpawnInitializer(
            new VfxConstantDistribution<Vector3>(new Vector3(0, 0, 3))));
        var definition = new VfxPreviewDefinition { Name = "CylinderVelocity" };
        definition.Emitters.Add(emitter);
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.1f);

        VfxParticle particle = simulation.Emitters[0].Particles[0];
        Assert.AreEqual(3, particle.BaseVelocity.Z, 0.0001f);
        Assert.AreEqual(20, MathF.Sqrt((particle.BaseVelocity.X * particle.BaseVelocity.X) + (particle.BaseVelocity.Y * particle.BaseVelocity.Y)), 0.0001f);
    }

    [TestMethod]
    public void RestartFullyResetsDeterministicSimulation()
    {
        var definition = CreateDefinition();
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.2f);
        VfxParticle firstRun = simulation.Emitters[0].Particles[0];

        simulation.Restart();
        simulation.Tick(0.2f);
        VfxParticle secondRun = simulation.Emitters[0].Particles[0];

        Assert.AreEqual(0.2f, simulation.Time, 0.0001f);
        Assert.AreEqual(firstRun.Random, secondRun.Random);
        Assert.AreEqual(firstRun.Position, secondRun.Position);
        Assert.AreEqual(firstRun.Rotation, secondRun.Rotation);
    }

    [TestMethod]
    public void SimulationProcessesBurstAndContinuousSpawn()
    {
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(CreateDefinition());

        simulation.Tick(0.2f);

        Assert.AreEqual(5, simulation.ParticleCount);
    }

    [TestMethod]
    public void SourceMovementAppliesOwningComponentDeltaToExistingParticles()
    {
        var definition = new VfxPreviewDefinition { Name = "SourceMovement" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            SourceMovementScale = new VfxConstantDistribution<Vector3>(new Vector3(2, 0.5f, 0))
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.01f);

        simulation.SourcePosition = new Vector3(10, 20, 30);
        simulation.Tick(0.01f);

        AssertVector(new Vector3(20, 10, 0), simulation.Emitters[0].Particles[0].Position);
    }

    [TestMethod]
    public void EventReceiverCanSpawnAtParticleSystemOrigin()
    {
        var definition = new VfxPreviewDefinition { Name = "EventReceiver" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialLocation = new VfxConstantDistribution<Vector3>(new Vector3(100, 200, 300)),
            EventSpawnAtSystemLocation = true
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.01f);

        AssertVector(Vector3.Zero, simulation.Emitters[0].Particles[0].Position);
    }

    [TestMethod]
    public void BillboardFacesCameraAndPreservesDimensions()
    {
        VfxBillboardBasis basis = VfxBillboardMath.CreateBasis(
            Vector3.UnitY,
            Vector3.UnitZ,
            Vector3.UnitX,
            Vector3.Zero,
            VfxScreenAlignment.Rectangle,
            VfxAxisLock.None,
            0);
        var particle = new VfxParticle { Position = new Vector3(10, 20, 30), Size = new Vector3(4, 2, 1) };
        var emitter = new VfxEmitterDefinition
        {
            ScreenAlignment = VfxScreenAlignment.Rectangle,
            PivotOffset = new Vector2(0.5f, 0),
            SourceAspect = new Vector2(2, 1)
        };
        System.Span<Vector3> corners = stackalloc Vector3[4];

        VfxBillboardMath.CreateQuad(particle, emitter, basis, corners);

        Assert.AreEqual(-1, Vector3.Dot(basis.Normal, Vector3.UnitX), 0.0001f);
        Assert.AreEqual(8, Vector3.Distance(corners[0], corners[1]), 0.0001f);
        Assert.AreEqual(2, Vector3.Distance(corners[1], corners[2]), 0.0001f);
        Vector3 center = (corners[0] + corners[2]) * 0.5f;
        Assert.AreEqual(particle.Position + (basis.Right * 4), center);
    }

    [TestMethod]
    public void SquareBillboardUsesXSizeWhenCookedFireDataLeavesYAtZero()
    {
        VfxBillboardBasis basis = VfxBillboardMath.CreateBasis(
            Vector3.UnitY,
            Vector3.UnitZ,
            Vector3.UnitX,
            Vector3.Zero,
            VfxScreenAlignment.Square,
            VfxAxisLock.None,
            0);
        var particle = new VfxParticle { Size = new Vector3(10, 0, 0) };
        var emitter = new VfxEmitterDefinition();
        System.Span<Vector3> corners = stackalloc Vector3[4];

        VfxBillboardMath.CreateQuad(particle, emitter, basis, corners);

        Assert.AreEqual(10, Vector3.Distance(corners[0], corners[1]), 0.0001f);
        Assert.AreEqual(10, Vector3.Distance(corners[1], corners[2]), 0.0001f);
    }

    [TestMethod]
    public void LockedAxisRemainsFixedAsCameraChanges()
    {
        VfxBillboardBasis first = VfxBillboardMath.CreateBasis(Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX, Vector3.Zero,
            VfxScreenAlignment.CameraFacing, VfxAxisLock.PositiveZ, 0);
        VfxBillboardBasis second = VfxBillboardMath.CreateBasis(Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY, Vector3.Zero,
            VfxScreenAlignment.CameraFacing, VfxAxisLock.PositiveZ, 0);

        Assert.AreEqual(Vector3.UnitZ, first.Up);
        Assert.AreEqual(Vector3.UnitZ, second.Up);
        Assert.AreEqual(0, Vector3.Dot(first.Right, first.Up), 0.0001f);
        Assert.AreEqual(0, Vector3.Dot(second.Right, second.Up), 0.0001f);
    }

    [TestMethod]
    public void DistributionsHandleNonFiniteInputsWithoutThrowing()
    {
        var rawFloat = new VfxRawFloatDistribution([1f, 2f, 3f], 1, 1, 0, 2, -1);
        var rawVector = new VfxRawVectorDistribution([Vector3.Zero, Vector3.One], 1, 1, 0, 1, Vector3.UnitX);
        var curveFloat = new VfxCurveFloatDistribution([1f, 5f]);
        var curveVector = new VfxCurveVectorDistribution([Vector3.Zero, Vector3.One]);
        var curveColor = new VfxCurveColorDistribution([Vector4.Zero, Vector4.One]);

        Assert.AreEqual(1f, rawFloat.Evaluate(float.NaN, float.NaN), 0.0001f);
        Assert.AreEqual(1f, rawFloat.Evaluate(float.PositiveInfinity, 0.5f), 0.0001f);
        AssertVector(Vector3.Zero, rawVector.Evaluate(float.NaN, float.NegativeInfinity));
        Assert.AreEqual(1f, curveFloat.Evaluate(float.NaN, 0f), 0.0001f);
        AssertVector(Vector3.Zero, curveVector.Evaluate(float.NaN, 0f));
        Assert.AreEqual(Vector4.Zero, curveColor.Evaluate(float.NaN, 0f));

        var emitter = new VfxEmitterDefinition { SubImagesHorizontal = 4, SubImagesVertical = 2 };
        VfxBillboardRenderer.GetSubUVs(emitter, float.NaN, out Vector2 min, out Vector2 max);
        Assert.AreEqual(Vector2.Zero, min);
        Assert.AreEqual(new Vector2(0.25f, 0.5f), max);
    }

    [TestMethod]
    public void InterpolatedBurstRateResetsEachLoopAndDoesNotCompound()
    {
        var definition = new VfxPreviewDefinition { Name = "InterpolatedBurst" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 0.5f,
            Loops = 0,
            BurstMethod = VfxBurstMethod.Interpolated,
            Bursts = [new VfxBurst(0, 10)],
            Lifetime = new VfxConstantDistribution<float>(0.45f)
        });
        var simulation = new VfxSimulation { Loop = true };
        simulation.Load(definition);

        // Advance through 10 full loops: particle count must remain bounded (~9-10 alive), not compound to ~100.
        for (int step = 0; step < 100; step++)
        {
            simulation.Tick(0.05f);
        }

        Assert.IsLessThanOrEqualTo(15, simulation.ParticleCount, $"Expected bounded particles, got {simulation.ParticleCount}");
        Assert.IsGreaterThanOrEqualTo(5, simulation.ParticleCount, $"Expected active particles, got {simulation.ParticleCount}");
    }

    [TestMethod]
    public void RecalculateDurationEachLoopCompletesExactLoopCount()
    {
        var definition = new VfxPreviewDefinition { Name = "RecalcDuration" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1.0f,
            DurationLow = 0.2f,
            UseDurationRange = true,
            RecalculateDurationEachLoop = true,
            Loops = 3,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(10f)
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        for (int step = 0; step < 80; step++)
        {
            simulation.Tick(0.05f);
        }

        Assert.AreEqual(3, simulation.ParticleCount, "Each of the 3 loops must fire its burst exactly once.");
    }

    [TestMethod]
    public void DelayFirstLoopOnlyControlsWhetherSubsequentLoopsDelay()
    {
        VfxSimulation Create(bool firstLoopOnly)
        {
            var definition = new VfxPreviewDefinition { Name = "DelayTest" };
            definition.Emitters.Add(new VfxEmitterDefinition
            {
                Delay = 0.5f,
                DelayFirstLoopOnly = firstLoopOnly,
                Duration = 0.5f,
                Loops = 2,
                Bursts = [new VfxBurst(0, 1)],
                Lifetime = new VfxConstantDistribution<float>(10f)
            });
            var sim = new VfxSimulation { Loop = false };
            sim.Load(definition);
            return sim;
        }

        VfxSimulation delayOnce = Create(firstLoopOnly: true);
        VfxSimulation delayEveryLoop = Create(firstLoopOnly: false);

        // At t = 1.1s: loop 0 delayed 0.5s and ran 0.5s (ends at 1.0s).
        // delayOnce immediately starts loop 1 at 1.0s -> 2 particles; delayEveryLoop waits until 1.5s -> 1 particle.
        for (int step = 0; step < 22; step++)
        {
            delayOnce.Tick(0.05f);
            delayEveryLoop.Tick(0.05f);
        }

        Assert.AreEqual(2, delayOnce.ParticleCount);
        Assert.AreEqual(1, delayEveryLoop.ParticleCount);
    }

    [TestMethod]
    public void InitialColorIsPreservedAcrossUpdatesAndAppliesColorOverLifeAtSpawn()
    {
        var definition = new VfxPreviewDefinition { Name = "ColorConsistency" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialColor = new VfxCurveColorDistribution([new Vector4(0.2f, 0.4f, 0.6f, 1f)]),
            ColorOverLife = new VfxCurveColorDistribution([new Vector4(1, 1, 1, 0), new Vector4(1, 1, 1, 1)])
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);

        simulation.Tick(0.01f);
        VfxParticle spawned = simulation.Emitters[0].Particles[0];
        Assert.AreEqual(0f, spawned.Color.W, 0.0001f, "Fade-in particle must not flash opaque on its spawn frame.");
        Assert.AreEqual(spawned.BaseColor.X, spawned.Color.X, 0.0001f);

        Vector4 expectedBase = spawned.BaseColor;
        simulation.Tick(0.25f);
        simulation.Tick(0.25f);
        VfxParticle updated = simulation.Emitters[0].Particles[0];
        Assert.AreEqual(expectedBase, updated.BaseColor);
        Assert.AreEqual(expectedBase.X, updated.Color.X, 0.0001f);
        Assert.AreEqual(0.5f, updated.Color.W, 0.001f);
    }

    [TestMethod]
    public void SubImageSelectOverridesDefaultSubImageIndex()
    {
        var definition = new VfxPreviewDefinition { Name = "SubImageSelect" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1),
            SubImagesHorizontal = 4,
            SubImagesVertical = 4,
            SubImageIndex = new VfxConstantDistribution<float>(0),
            SubImageSelect = new VfxConstantDistribution<float>(7)
        });
        var simulation = new VfxSimulation { Loop = false };
        simulation.Load(definition);
        simulation.Tick(0.05f);

        Assert.AreEqual(7f, simulation.Emitters[0].Particles[0].SubImageIndex, 0.0001f);
    }

    [TestMethod]
    public void CameraFacingMeshParticleIsNotDoubleRotatedByRotatedPreviewTransform()
    {
        var emitter = new VfxEmitterDefinition
        {
            ScreenAlignment = VfxScreenAlignment.TypeSpecific
        };
        var mesh = new VfxMeshEmitterDefinition
        {
            CameraFacing = true,
            CameraFacingOption = VfxMeshCameraFacing.XAxisFacingZUp
        };
        var particle = new VfxParticle
        {
            Position = Vector3.Zero,
            Size = Vector3.One
        };
        Vector3 cameraPosition = new(100, 0, 0);
        Matrix4x4 rotatedPreview = Matrix4x4.CreateRotationZ(MathF.PI / 2f) * Matrix4x4.CreateScale(2f);

        Matrix4x4 transform = VfxMeshMath.CreateParticleTransform(
            particle, emitter, mesh,
            cameraPosition, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX,
            rotatedPreview);

        // Local +X must face the camera (+X in world space) with scale 2, unaffected by the 90-degree Z preview rotation.
        Vector3 transformedX = Vector3.TransformNormal(Vector3.UnitX, transform);
        AssertVector(new Vector3(2, 0, 0), transformedX);
    }

    [TestMethod]
    public void SizeMultiplyLifeFallbackIsOneAndMultipleLocationModulesAccumulate()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxMultiModuleTest.pcc", MEGame.LE3);
        ExportEntry ps = package.CreateExport("PS_Test", "ParticleSystem", indexed: false);
        ExportEntry emitter = package.CreateExport("ParticleSpriteEmitter_0", "ParticleSpriteEmitter", ps, indexed: false);
        ExportEntry lod = package.CreateExport("ParticleLODLevel_0", "ParticleLODLevel", emitter, indexed: false);
        ExportEntry req = package.CreateExport("ParticleModuleRequired_0", "ParticleModuleRequired", lod, indexed: false);
        ExportEntry sizeLife = package.CreateExport("ParticleModuleSizeMultiplyLife_0", "ParticleModuleSizeMultiplyLife", lod, indexed: false);
        ExportEntry locA = package.CreateExport("ParticleModuleLocation_0", "ParticleModuleLocation", lod, indexed: false);
        ExportEntry locB = package.CreateExport("ParticleModuleLocation_1", "ParticleModuleLocation", lod, indexed: false);
        ExportEntry distA = package.CreateExport("DistributionVectorConstant_0", "DistributionVectorConstant", locA, indexed: false);
        ExportEntry distB = package.CreateExport("DistributionVectorConstant_1", "DistributionVectorConstant", locB, indexed: false);
        distA.WriteProperty(CommonStructs.Vector3Prop(new Vector3(10, 0, 0), "Constant"));
        distB.WriteProperty(CommonStructs.Vector3Prop(new Vector3(0, 20, 0), "Constant"));
        locA.WriteProperty(new StructProperty("RawDistributionVector", new PropertyCollection { new ObjectProperty(distA.UIndex, "Distribution") }, "StartLocation"));
        locB.WriteProperty(new StructProperty("RawDistributionVector", new PropertyCollection { new ObjectProperty(distB.UIndex, "Distribution") }, "StartLocation"));
        lod.WriteProperty(new ObjectProperty(req.UIndex, "RequiredModule"));
        lod.WriteProperty(new ArrayProperty<ObjectProperty>("Modules") { new(sizeLife.UIndex), new(locA.UIndex), new(locB.UIndex) });
        emitter.WriteProperty(new ArrayProperty<ObjectProperty>("LODLevels") { new(lod.UIndex) });
        ps.WriteProperty(new ArrayProperty<ObjectProperty>("Emitters") { new(emitter.UIndex) });

        VfxPreviewDefinition definition = new ParticleSystemSourceAdapter().CreateDefinition(ps, null, recordCoverage: false);

        Assert.AreEqual(0, definition.PropertyCoverage.Count);
        VfxEmitterDefinition parsed = definition.Emitters.Single();
        AssertVector(Vector3.One, parsed.SizeOverLife.Evaluate(0.5f, 0.5f));
        AssertVector(new Vector3(10, 0, 0), parsed.InitialLocation.Evaluate(0, 0.5f));
        Assert.AreEqual(1, parsed.SpawnInitializers.OfType<VfxLocationSpawnInitializer>().Count());
    }

    [TestMethod]
    public void ShaderUsesInputDetectsVertexColorConsumption()
    {
        const string withoutColor = "float4 main(float4 pos : POSITION0) : SV_POSITION { return pos; }";
        const string withColor = "float4 main(float4 pos : POSITION0, float4 col : COLOR1) : SV_POSITION { return pos + col; }";
        using CompilationResult noColorResult = ShaderBytecode.Compile(withoutColor, "main", "vs_5_0");
        using CompilationResult withColorResult = ShaderBytecode.Compile(withColor, "main", "vs_5_0");

        Assert.IsFalse(MeshRenderContext.ShaderUsesInput(noColorResult.Bytecode.Data, "COLOR", 1));
        Assert.IsTrue(MeshRenderContext.ShaderUsesInput(withColorResult.Bytecode.Data, "COLOR", 1));
    }

    [TestMethod]
    public void MaterialRenderProxySetsMeshEmitterUniformVectorParameters()
    {
        using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxMeshEmitterUniformTest.pcc", MEGame.LE3);
        ExportEntry material = package.CreateExport("MeshFlame_MAT", "MaterialInstanceConstant", indexed: false);
        var context = new MeshRenderContext();
        var proxy = new MaterialRenderProxy(context, material);

        proxy.SetMeshEmitterParameters(
            new Vector4(20, 4, 1, 0.75f),
            new Vector4(0.6f, 0.2f, 0.3f, 0.4f),
            new Vector4(0.25f, 0.5f, 0, 0),
            new Vector4(0.5f, 0.5f, 0.3f, 0),
            new Vector4(0.75f, 0.5f, 0, 0));

        Assert.AreEqual(new LinearColor(20, 4, 1, 0.75f), proxy.VectorParameters["MeshEmitterVertexColor"]);
        Assert.AreEqual(new LinearColor(0.6f, 0.2f, 0.3f, 0.4f), proxy.VectorParameters["MeshEmitterDynamicParameter"]);
        Assert.AreEqual(new LinearColor(0.25f, 0.5f, 0, 0), proxy.VectorParameters["TextureScaleParameter"]);
        Assert.AreEqual(new LinearColor(0.5f, 0.5f, 0.3f, 0), proxy.VectorParameters["TextureOffsetParameter"]);
        Assert.AreEqual(new LinearColor(0.75f, 0.5f, 0, 0), proxy.VectorParameters["TextureOffset1Parameter"]);
    }

    [TestMethod]
    public void MaskedActorMaterialEffectIsExcludedFromPreview()
    {
        Assert.IsFalse(VfxPreviewRenderContext.IsPreviewableActorMaterialEffect("Masked"));
        Assert.IsFalse(VfxPreviewRenderContext.IsPreviewableActorMaterialEffect("masked"));
        Assert.IsFalse(VfxPreviewRenderContext.IsPreviewableActorMaterialEffect(null));
        Assert.IsFalse(VfxPreviewRenderContext.IsPreviewableActorMaterialEffect(""));
        Assert.IsTrue(VfxPreviewRenderContext.IsPreviewableActorMaterialEffect("Gore"));
        Assert.IsTrue(VfxPreviewRenderContext.IsPreviewableActorMaterialEffect("MeltDeath"));
    }

    [TestMethod]
    public void RenderedTextureEntryRefreshesUsageTimeBeforeExpunge()
    {
        var context = new VfxPreviewRenderContext();
        try
        {
            context.CreateResources();
            using IMEPackage package = MEPackageHandler.CreateMemoryEmptyPackage("VfxTextureTouchTest.pcc", MEGame.LE3);
            ExportEntry activeTexture = CreateRgbaTexture2D(package, "Active_Diff", 255, 0, 0, 255);
            ExportEntry staleTexture = CreateRgbaTexture2D(package, "Stale_Diff", 0, 255, 0, 255);

            PreviewTextureCache.TextureEntry activeEntry = context.TextureCache.LoadTexture(activeTexture);
            PreviewTextureCache.TextureEntry staleEntry = context.TextureCache.LoadTexture(staleTexture);
            Assert.IsNotNull(activeEntry?.ResidentLinearView);
            Assert.IsNotNull(staleEntry?.ResidentLinearView);

            DateTime expired = DateTime.Now - TimeSpan.FromMinutes(2);
            activeEntry.LastUsageTime = expired;
            staleEntry.LastUsageTime = expired;

            // Sampling the active texture for a draw refreshes its LastUsageTime; the unused texture stays expired.
            Assert.IsNotNull(activeEntry.GetLinearView(64));

            context.TextureCache.ExpungeStaleCacheItems();

            Assert.IsNotNull(activeEntry.ResidentLinearView, "Actively rendered texture should not be expunged.");
            Assert.IsNull(staleEntry.ResidentLinearView, "Unused expired texture should still be expunged.");
        }
        finally
        {
            context.DisposeResources();
        }
    }

    [TestMethod]
    public void VfxLoadAndUnloadKeepLoadedActorTexturesAndPackagesAlive()
    {
        var context = new VfxPreviewRenderContext();
        try
        {
            context.CreateResources();
            using IMEPackage actorPackage = MEPackageHandler.CreateMemoryEmptyPackage(@"C:\Fake\ActorMeshPkg.pcc", MEGame.LE3);
            using IMEPackage transientPackage = MEPackageHandler.CreateMemoryEmptyPackage(@"C:\Fake\TransientVfxPkg.pcc", MEGame.LE3);
            ExportEntry diffuseTexture = CreateRgbaTexture2D(actorPackage, "Actor_Diff", 200, 150, 100, 255);
            ExportEntry material = actorPackage.CreateExport("Actor_MIC", "MaterialInstanceConstant", indexed: false);
            material.WriteProperty(new ArrayProperty<StructProperty>("TextureParameterValues")
            {
                new("TextureParameterValue", new PropertyCollection
                {
                    new NameProperty("Diffuse", "ParameterName"),
                    new ObjectProperty(diffuseTexture.UIndex, "ParameterValue")
                })
            });
            ExportEntry meshExport = CreateMinimalSkeletalMesh(actorPackage, "Actor_MDL", material.UIndex);

            context.PackageCache.InsertIntoCache(actorPackage);
            context.PackageCache.InsertIntoCache(transientPackage);
            context.LoadActorMesh(PreviewActorModelComponent.Body, meshExport);

            PreviewTextureCache.TextureEntry cachedActorTex = context.TextureCache.LoadTexture(diffuseTexture);
            Assert.IsNotNull(cachedActorTex?.ResidentView);
            cachedActorTex.LastUsageTime = DateTime.Now - TimeSpan.FromMinutes(5);

            // Loading and unloading VFX triggers ExpungeStaleCacheItems and ReleaseTransientPackages.
            context.ReleaseTransientPackages();
            context.Load(new VfxPreviewDefinition { Name = "EffectWithoutActorOverrides" });
            Assert.IsNotNull(cachedActorTex.ResidentView, "Actor texture must survive VfxPreviewRenderContext.Load expunge.");
            Assert.IsTrue(context.PackageCache.Cache.ContainsKey(actorPackage.FilePath), "Actor package must remain cached.");
            Assert.IsFalse(context.PackageCache.Cache.ContainsKey(transientPackage.FilePath), "Transient VFX package should be released.");

            cachedActorTex.LastUsageTime = DateTime.Now - TimeSpan.FromMinutes(5);
            context.Unload();
            Assert.IsNotNull(cachedActorTex.ResidentView, "Actor texture must survive VfxPreviewRenderContext.Unload expunge.");
            Assert.IsTrue(context.PackageCache.Cache.ContainsKey(actorPackage.FilePath), "Actor package must remain cached after Unload.");
        }
        finally
        {
            context.DisposeResources();
        }
    }

    private static ExportEntry CreateRgbaTexture2D(IMEPackage package, string name, byte b, byte g, byte r, byte a)
    {
        ExportEntry texture = package.CreateExport(name, "Texture2D", indexed: false);
        texture.WriteProperty(new IntProperty(4, "SizeX"));
        texture.WriteProperty(new IntProperty(4, "SizeY"));
        texture.WriteProperty(new EnumProperty("PF_A8R8G8B8", "EPixelFormat", package.Game, "Format"));
        texture.WriteProperty(new BoolProperty(true, "NeverStream"));
        byte[] pixels = new byte[4 * 4 * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = b;
            pixels[offset + 1] = g;
            pixels[offset + 2] = r;
            pixels[offset + 3] = a;
        }
        var binary = new UTexture2D
        {
            Mips =
            [
                new UTexture2D.Texture2DMipMap
                {
                    StorageType = StorageTypes.pccUnc,
                    UncompressedSize = pixels.Length,
                    CompressedSize = pixels.Length,
                    Mip = pixels,
                    SizeX = 4,
                    SizeY = 4
                }
            ],
            TextureGuid = Guid.NewGuid()
        };
        texture.WriteBinary(binary);
        return texture;
    }

    private static ExportEntry CreateMinimalSkeletalMesh(IMEPackage package, string name, int materialUIndex)
    {
        ExportEntry meshExport = package.CreateExport(name, "SkeletalMesh", indexed: false);
        var mesh = new SkeletalMesh
        {
            Bounds = new BoxSphereBounds
            {
                Origin = Vector3.Zero,
                BoxExtent = new Vector3(10, 10, 10),
                SphereRadius = 15
            },
            Materials = [materialUIndex],
            Origin = Vector3.Zero,
            RotOrigin = new Rotator(0, 0, 0),
            RefSkeleton =
            [
                new MeshBone
                {
                    Name = new NameReference("Root"),
                    Orientation = Quaternion.Identity,
                    Position = Vector3.Zero,
                    ParentIndex = 0
                }
            ],
            SkeletalDepth = 1,
            LODModels =
            [
                new StaticLODModel
                {
                    Sections =
                    [
                        new SkelMeshSection
                        {
                            MaterialIndex = 0,
                            ChunkIndex = 0,
                            BaseIndex = 0,
                            NumTriangles = 1
                        }
                    ],
                    IndexBuffer = [0, 1, 2],
                    ActiveBoneIndices = [0],
                    Chunks =
                    [
                        new SkelMeshChunk
                        {
                            BaseVertexIndex = 0,
                            RigidVertices = [],
                            SoftVertices = [],
                            BoneMap = [0],
                            NumRigidVertices = 0,
                            NumSoftVertices = 3,
                            MaxBoneInfluences = 1
                        }
                    ],
                    Size = 1,
                    NumVertices = 3,
                    RequiredBones = [0],
                    NumTexCoords = 1,
                    VertexBufferGPUSkin = new SkeletalMeshVertexBuffer
                    {
                        NumTexCoords = 1,
                        MeshExtension = Vector3.One,
                        MeshOrigin = Vector3.Zero,
                        VertexData =
                        [
                            new GPUSkinVertex { Position = new Vector3(0, 0, 0), UV = new Vector2(0, 0) },
                            new GPUSkinVertex { Position = new Vector3(10, 0, 0), UV = new Vector2(1, 0) },
                            new GPUSkinVertex { Position = new Vector3(0, 10, 0), UV = new Vector2(0, 1) }
                        ]
                    }
                }
            ],
            NameIndexMap = new LegendaryExplorerCore.Unreal.Collections.UMultiMap<NameReference, int> { { new NameReference("Root"), 0 } },
            PerPolyBoneKDOPs = [],
            BoneBreakNames = [],
            ClothingAssets = []
        };
        meshExport.WriteBinary(mesh);
        return meshExport;
    }

    private static VfxPreviewDefinition CreateDefinition()
    {
        var definition = new VfxPreviewDefinition { Name = "Test" };
        definition.Emitters.Add(new VfxEmitterDefinition
        {
            Duration = 0.5f,
            Loops = 1,
            SpawnRate = new VfxConstantDistribution<float>(10),
            Bursts = [new VfxBurst(0, 3)],
            Lifetime = new VfxConstantDistribution<float>(1),
            InitialVelocity = new VfxUniformVectorDistribution(Vector3.UnitX, Vector3.One),
            InitialRotation = new VfxUniformFloatDistribution(0, 1)
        });
        return definition;
    }

    private static VfxEmitterDefinition CreateCylinderEmitter(bool surfaceOnly, bool velocity, bool radialVelocity)
    {
        var emitter = new VfxEmitterDefinition
        {
            Duration = 1,
            Loops = 1,
            Bursts = [new VfxBurst(0, 1)],
            Lifetime = new VfxConstantDistribution<float>(1)
        };
        emitter.SpawnInitializers.Add(new VfxCylinderSpawnInitializer(
            new VfxConstantDistribution<Vector3>(Vector3.Zero),
            new VfxConstantDistribution<float>(10),
            new VfxConstantDistribution<float>(4),
            new VfxConstantDistribution<float>(2),
            VfxCylinderHeightAxis.Z,
            surfaceOnly,
            velocity,
            radialVelocity,
            true,
            false,
            false,
            true,
            false,
            false));
        return emitter;
    }

    private static void AssertVector(Vector3 expected, Vector3 actual)
    {
        Assert.AreEqual(expected.X, actual.X, 0.0001f);
        Assert.AreEqual(expected.Y, actual.Y, 0.0001f);
        Assert.AreEqual(expected.Z, actual.Z, 0.0001f);
    }
}
