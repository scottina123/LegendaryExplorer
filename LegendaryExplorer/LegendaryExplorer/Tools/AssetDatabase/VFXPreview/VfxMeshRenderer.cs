using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Packages.CloningImportingAndRelinking;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using SharpDX.Direct3D11;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

namespace LegendaryExplorer.Tools.AssetDatabase.VFXPreview;

/// <summary>
/// Renders mesh emitters (ParticleModuleTypeDataMesh) by drawing the referenced StaticMesh once per live particle.
/// The geometry, materials and textures all come from the existing Legendary Explorer mesh preview infrastructure
/// (<see cref="ModelPreview{TVertex}"/>, <see cref="Mesh{TVertex}"/>, <see cref="PreviewTextureCache"/>).
/// </summary>
public sealed class VfxMeshRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct MeshConstants
    {
        public Matrix4x4 Projection;
        public Matrix4x4 View;
        public Matrix4x4 Model;
        public Vector4 ParticleColor;
        public Vector4 TintAndClip;
        public int Flags;
        public int Padding0;
        public int Padding1;
        public int Padding2;
    }

    private const int MaterialUnlitFlag = 1 << 0;
    private const int MaterialMaskedFlag = 1 << 1;
    private const int OpacitySourceShift = 2;
    private const int BlendModeShift = 5;

    internal const string MeshShader = VfxMaterialBlending.ShaderFunctions + """
struct VS_IN { float4 pos : POSITION0; float3 hitTestID : TANGENT0; float4 normal : NORMAL0; float4 color : COLOR1; float2 uv : TEXCOORD0; };
struct VS_OUT { float4 pos : SV_POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
cbuffer constants { float4x4 projection; float4x4 view; float4x4 model; float4 ParticleColor; float4 TintAndClip; int Flags; int pad0; int pad1; int pad2; };
Texture2D tex : register(t0); SamplerState samstate : register(s0);
VS_OUT VSMain(VS_IN input) { VS_OUT output = (VS_OUT)0; float4 worldPos = mul(float4(input.pos.xyz, 1), model); output.pos = mul(mul(worldPos, view), projection); output.normal = normalize(mul(float4(input.normal.xyz, 0), model).xyz); output.uv = input.uv; return output; }
float4 PSMain(VS_OUT input) : SV_TARGET0
{
    float4 textureSample = tex.Sample(samstate, input.uv);
    int opacitySource = (Flags >> 2) & 7;
    float textureOpacity = opacitySource == 1 ? dot(textureSample.rgb, float3(0.299, 0.587, 0.114)) : opacitySource == 2 ? textureSample.r : opacitySource == 3 ? textureSample.g : opacitySource == 4 ? textureSample.b : opacitySource == 5 ? 1 : textureSample.a;
    float alpha = saturate(textureOpacity * ParticleColor.a);
    if ((Flags & 2) != 0) clip(alpha - TintAndClip.a);
    float3 color = textureSample.rgb * ParticleColor.rgb * TintAndClip.rgb;
    if ((Flags & 1) == 0)
    {
        float3 lighting = saturate(0.35 + 0.65 * saturate(dot(normalize(input.normal), normalize(float3(0.4, 0.5, 0.75)))));
        color *= lighting;
    }
    return ApplyVfxMaterialBlend(color, alpha, ParticleColor.a, (Flags >> 5) & 7, opacitySource);
}
""";

    /// <summary>
    /// A single drawable mesh section, with the material state resolved for it.
    /// </summary>
    public sealed class MeshSection
    {
        public ModelPreviewSection Section;
        public ExportEntry GameShaderMaterial;
        public VfxParticleMaterialDefinition Material = new();
        public PreviewTextureCache.TextureEntry Texture;
        /// <summary>The standard (fallback) preview's blend, from the resolved material's blend mode</summary>
        public RenderTargetBlendDescription Blend = VfxMaterialBlending.CreateBlendDescription(VfxBlendMode.Translucent);
        public bool IsOpaque;
    }

    /// <summary>
    /// Everything needed to render one mesh emitter.
    /// </summary>
    public sealed class MeshEmitterResources : IDisposable
    {
        public StaticMesh StaticMesh;
        public ModelPreview<WorldVertex> Preview;
        public ModelPreview<LEVertex> GameShaderPreview;
        public Mesh<LEVertex> GameShaderMesh;
        public Vector4[] GameShaderVertexColors;
        public Mesh<WorldVertex> Mesh;
        public List<MeshSection> Sections = [];
        public VfxBounds LocalBounds;
        /// <summary>Whether the in-game shader preview has opaque/masked sections, and blended ones (set as it loads)</summary>
        public bool HasOpaqueGameShaderSections;
        public bool HasBlendedGameShaderSections;
        /// <summary>True if any section's compiled vertex shader actually reads COLOR1; false skips per-particle vertex color uploads.</summary>
        public bool GameShaderUsesVertexColor;
        // The particle color last written into GameShaderMesh's vertex colors, so the stream is only rewritten when it changes
        internal Vector4? UploadedParticleColor;
        internal readonly List<VfxParticle> ParticleScratch = [];

        public void DisposeGameShaderResources()
        {
            GameShaderPreview?.Dispose();
            GameShaderMesh?.Dispose();
            GameShaderPreview = null;
            GameShaderMesh = null;
            GameShaderVertexColors = null;
            UploadedParticleColor = null;
            HasOpaqueGameShaderSections = false;
            HasBlendedGameShaderSections = false;
            GameShaderUsesVertexColor = false;
        }

        public void Dispose()
        {
            Preview?.Dispose();
            DisposeGameShaderResources();
            StaticMesh = null;
            Preview = null;
            Mesh = null;
            Sections.Clear();
        }
    }

    private GenericEffect<MeshConstants> effect;

    public void CreateResources(MeshRenderContext context)
    {
        effect?.Dispose();
        effect = new GenericEffect<MeshConstants>(context.Device, MeshShader);
    }

    /// <summary>
    /// Loads the StaticMesh referenced by a mesh emitter's type data module.
    /// </summary>
    public static MeshEmitterResources LoadMesh(MeshRenderContext context, VfxMeshEmitterDefinition meshDefinition, ExportEntry resolvedMeshExport = null)
    {
        ExportEntry meshExport = resolvedMeshExport ?? meshDefinition.Mesh switch
        {
            ExportEntry export => export,
            ImportEntry import => EntryImporter.ResolveImport(import, context.PackageCache),
            _ => null
        };
        if (meshExport is null)
        {
            return null;
        }

        var staticMesh = ObjectBinary.From<StaticMesh>(meshExport);
        if (staticMesh.LODModels.Length == 0)
        {
            return null;
        }

        var preview = new ModelPreview<WorldVertex>(context, staticMesh, 0);
        if (preview.LODs.Count == 0)
        {
            preview.Dispose();
            return null;
        }

        ModelPreviewLOD<WorldVertex> lod = preview.LODs[0];
        Vector3 extent = lod.Mesh.BaseBounds.BoxExtent;
        Vector3 origin = lod.Mesh.BaseBounds.Origin;
        var resources = new MeshEmitterResources
        {
            StaticMesh = staticMesh,
            Preview = preview,
            Mesh = lod.Mesh,
            LocalBounds = new VfxBounds(origin - extent, origin + extent)
        };
        foreach (ModelPreviewSection section in lod.Sections)
        {
            resources.Sections.Add(new MeshSection { Section = section });
        }
        meshDefinition.LocalBounds = resources.LocalBounds;
        return resources;
    }

    /// <summary>
    /// Creates the same LE-vertex model/material preview used by Meshplorer and Morph Editor, then applies
    /// the mesh-emitter material overrides already resolved by the VFX preview.
    /// </summary>
    public static bool TryLoadGameShaderPreview(
        MeshRenderContext context,
        MeshEmitterResources resources,
        out string warning)
    {
        warning = null;
        resources.DisposeGameShaderResources();
        if (resources.StaticMesh is null)
        {
            return false;
        }

        ModelPreview<LEVertex> preview = null;
        try
        {
            preview = new ModelPreview<LEVertex>(context, resources.StaticMesh, 0);
            if (preview.LODs.Count == 0 || preview.LODs[0].Sections.Count != resources.Sections.Count)
            {
                warning = "The mesh could not be prepared for the in-game shader preview.";
                preview.Dispose();
                return false;
            }

            ModelPreviewLOD<LEVertex> lod = preview.LODs[0];
            bool anyUsesVertexColor = false;
            for (int sectionIndex = 0; sectionIndex < resources.Sections.Count; sectionIndex++)
            {
                ExportEntry materialExport = resources.Sections[sectionIndex].GameShaderMaterial;
                if (materialExport is null)
                {
                    warning = $"Mesh section {sectionIndex} has no material for the in-game shader preview.";
                    preview.Dispose();
                    return false;
                }

                string materialName = materialExport.InstancedFullPath;
                // Mesh emitters mutate per-particle uniform parameters (MeshEmitterVertexColor, MeshEmitterDynamicParameter,
                // MeshSubUV) on their material proxies every draw, so never share a cached material instance with level meshes.
                if (preview.Materials.TryGetValue(materialName, out ModelPreviewMaterial<LEVertex> existing)
                    && existing is LEShaderPreviewMaterial { IsShared: true })
                {
                    preview.Materials.Remove(materialName);
                }
                if (!preview.AddMaterial(context, materialExport))
                {
                    warning = $"Mesh section {sectionIndex} has no material for the in-game shader preview.";
                    preview.Dispose();
                    return false;
                }
                if (!preview.Materials.TryGetValue(materialName, out ModelPreviewMaterial<LEVertex> material)
                    || material is not LEShaderPreviewMaterial { CanRender: true } shaderPreviewMaterial)
                {
                    warning = $"{materialName} has no compatible in-game local vertex factory shader.";
                    preview.Dispose();
                    return false;
                }
                byte[] vsByteCode = shaderPreviewMaterial.RenderProxy.UnrealVertexShader.ShaderByteCode;
                if (!MeshRenderContext.ValidateVertexFactoryInputLayout<LEVertex>(
                        "FLocalVertexFactory",
                        vsByteCode,
                        out string inputError))
                {
                    warning = $"{materialName} rejected FLocalVertexFactory: {inputError}";
                    preview.Dispose();
                    return false;
                }
                anyUsesVertexColor |= MeshRenderContext.ShaderUsesInput(vsByteCode, "COLOR", 1);

                ModelPreviewSection section = lod.Sections[sectionIndex];
                section.MaterialName = materialName;
                lod.Sections[sectionIndex] = section;
            }

            // Particle colors vary per instance. Keep a private dynamic vertex stream only when at least one
            // section's vertex shader actually consumes COLOR1; otherwise share a static buffer with zero per-particle uploads.
            Vector4[] vertexColors = anyUsesVertexColor
                ? ReadMeshVertexColors(resources.StaticMesh.LODModels[0], lod.Mesh.Vertices.Count)
                : null;
            bool hasOpaque = false;
            bool hasBlended = false;
            foreach (ModelPreviewSection section in lod.Sections)
            {
                if (preview.Materials[section.MaterialName] is LEShaderPreviewMaterial sectionMaterial)
                {
                    bool opaque = sectionMaterial.RenderProxy.BlendMode is EBlendMode.BLEND_Opaque or EBlendMode.BLEND_Masked;
                    hasOpaque |= opaque;
                    hasBlended |= !opaque;
                }
            }

            Mesh<LEVertex> gameShaderMesh = null;
            try
            {
                gameShaderMesh = new Mesh<LEVertex>(context.Device,
                    [.. lod.Mesh.Triangles], [.. lod.Mesh.Vertices], isDynamic: anyUsesVertexColor);
            }
            catch
            {
                gameShaderMesh?.Dispose();
                throw;
            }

            resources.GameShaderMesh = gameShaderMesh;
            resources.GameShaderVertexColors = vertexColors;
            resources.GameShaderUsesVertexColor = anyUsesVertexColor;
            resources.UploadedParticleColor = null;
            resources.GameShaderPreview = preview;
            resources.HasOpaqueGameShaderSections = hasOpaque;
            resources.HasBlendedGameShaderSections = hasBlended;
            return true;
        }
        catch (Exception exception)
        {
            preview?.Dispose();
            warning = $"The mesh in-game shader could not be loaded ({exception.Message}).";
            return false;
        }
    }

    public static bool HasBlendedSections(MeshEmitterResources resources, bool useGameShader)
    {
        if (useGameShader && resources.GameShaderPreview is not null && resources.GameShaderMesh is not null)
        {
            return resources.HasBlendedGameShaderSections;
        }
        for (int i = 0; i < resources.Sections.Count; i++)
        {
            if (!resources.Sections[i].IsOpaque)
            {
                return true;
            }
        }
        return false;
    }

    internal static Vector4[] ReadMeshVertexColors(StaticMeshRenderData lod, int vertexCount)
    {
        var colors = new Vector4[vertexCount];
        bool hasColor = false;
        for (int vertexIndex = 0; vertexIndex < vertexCount; vertexIndex++)
        {
            LegendaryExplorerCore.SharpDX.Color color = lod.ColorVertexBuffer?.VertexData is { } separateColors
                && vertexIndex < separateColors.Length
                    ? separateColors[vertexIndex]
                    : lod.VertexBuffer.VertexData[vertexIndex].Color;
            colors[vertexIndex] = new Vector4(color.R, color.G, color.B, color.A) / 255f;
            hasColor |= colors[vertexIndex] != Vector4.Zero;
        }
        // An absent color stream is represented by an all-zero buffer in some cooked meshes. Supply a
        // neutral vertex color in that case, while preserving every authored color in populated streams.
        if (!hasColor)
        {
            Array.Fill(colors, Vector4.One);
        }
        return colors;
    }

    /// <summary>
    /// Draws live mesh particles with their native material shaders, through the render context's game-shader path
    /// (<see cref="VfxGameShaderRenderer.RenderNativeMaterial{TVertex}"/>).
    /// </summary>
    /// <param name="opaquePass">
    /// True: only opaque/masked sections (depth-writing, drawn with the opaque scene); false: only blended sections (drawn back-to-front
    /// with the translucent effects); null: both, in that order
    /// </param>
    /// <param name="writeHitProxy">Opaque sections also draw the hit-proxy pass (see <see cref="VfxGameShaderRenderer.RenderNativeMaterial{TVertex}"/>)</param>
    public static bool RenderGameShader(
        MeshRenderContext context,
        VfxEmitterState emitter,
        MeshEmitterResources resources,
        Matrix4x4 previewTransform,
        IReadOnlyList<VfxParticle> particleSource = null,
        bool? opaquePass = null,
        bool writeHitProxy = false)
    {
        if (resources?.GameShaderPreview is null || resources.GameShaderMesh is null)
        {
            return false;
        }

        IReadOnlyList<VfxParticle> particles = particleSource ?? emitter.Particles;
        if (particles.Count == 0)
        {
            return true;
        }
        Matrix4x4 transform = previewTransform == default ? Matrix4x4.Identity : previewTransform;
        if (particleSource is null && (resources.HasBlendedGameShaderSections
            || emitter.Definition.UseMaxDrawCount && emitter.Definition.MaxDrawCount >= 0 && particles.Count > emitter.Definition.MaxDrawCount))
        {
            List<VfxParticle> sortedParticles = resources.ParticleScratch;
            sortedParticles.Clear();
            sortedParticles.AddRange(emitter.Particles);
            if (resources.HasBlendedGameShaderSections)
            {
                VfxBillboardRenderer.SortParticles(sortedParticles, emitter.Definition.SortMode, context.Camera.EyePosition, transform,
                    context.Camera.CameraForward);
            }
            if (emitter.Definition.UseMaxDrawCount && emitter.Definition.MaxDrawCount >= 0 && sortedParticles.Count > emitter.Definition.MaxDrawCount)
            {
                sortedParticles.RemoveRange(emitter.Definition.MaxDrawCount, sortedParticles.Count - emitter.Definition.MaxDrawCount);
            }
            particles = sortedParticles;
        }
        if (opaquePass is null)
        {
            // Complete depth-writing surfaces before any transparency even for callers that do not use
            // the preview's shared render queue.
            RenderGameShader(context, emitter, resources, transform, particles, opaquePass: true, writeHitProxy);
            RenderGameShader(context, emitter, resources, transform, particles, opaquePass: false, writeHitProxy);
            return true;
        }

        if (opaquePass.Value ? !resources.HasOpaqueGameShaderSections : !resources.HasBlendedGameShaderSections)
        {
            return true;
        }
        ModelPreviewLOD<LEVertex> lod = resources.GameShaderPreview.LODs[0];
        Mesh<LEVertex> mesh = resources.GameShaderMesh;
        bool hasMeshSubUv = emitter.Definition.SubImagesHorizontal > 1 || emitter.Definition.SubImagesVertical > 1;
        Vector4? subUvScale = hasMeshSubUv
            ? new Vector4(1f / Math.Max(1, emitter.Definition.SubImagesHorizontal), 1f / Math.Max(1, emitter.Definition.SubImagesVertical), 0, 0)
            : null;
        foreach (VfxParticle particle in particles)
        {
            Matrix4x4 model = VfxMeshMath.CreateParticleTransform(
                particle,
                emitter.Definition,
                emitter.Definition.MeshEmitter,
                context.Camera.EyePosition,
                context.Camera.CameraRight,
                context.Camera.CameraUp,
                context.Camera.CameraForward,
                transform);
            mesh.LocalToWorld = model;
            if (resources.GameShaderUsesVertexColor && resources.UploadedParticleColor != particle.Color)
            {
                Span<LEVertex> destVertices = CollectionsMarshal.AsSpan(mesh.Vertices);
                ReadOnlySpan<LEVertex> sourceVertices = CollectionsMarshal.AsSpan(lod.Mesh.Vertices);
                Vector4[] baseColors = resources.GameShaderVertexColors;
                for (int vertexIndex = 0; vertexIndex < destVertices.Length; vertexIndex++)
                {
                    // The local factory consumes COLOR1. Keep authored mesh color and apply the instance color
                    // through that stream so vertex-color material expressions receive particle fades as well.
                    destVertices[vertexIndex] = sourceVertices[vertexIndex]
                        .WithColor(baseColors[vertexIndex] * particle.Color);
                }
                mesh.UpdateVertices(context.ImmediateContext, destVertices.Length, recomputeBounds: false);
                resources.UploadedParticleColor = particle.Color;
            }
            Vector4? subUvOffset0 = null;
            Vector4? subUvOffset1 = null;
            if (hasMeshSubUv)
            {
                VfxGameShaderRenderer.GetFrameData(emitter.Definition, particle.SubImageIndex,
                    out Vector2 currentMinimum, out _, out Vector2 nextMinimum, out _, out float interpolation);
                subUvOffset0 = new Vector4(currentMinimum.X, currentMinimum.Y, interpolation, 0);
                subUvOffset1 = new Vector4(nextMinimum.X, nextMinimum.Y, 0, 0);
            }
            for (int sectionIndex = 0; sectionIndex < lod.Sections.Count; sectionIndex++)
            {
                MeshSection resolvedSection = resources.Sections[sectionIndex];
                ModelPreviewSection section = lod.Sections[sectionIndex];
                if (resources.GameShaderPreview.Materials[section.MaterialName] is not LEShaderPreviewMaterial shaderMaterial
                    || !shaderMaterial.CanRender)
                {
                    continue;
                }
                MaterialRenderProxy material = shaderMaterial.RenderProxy;
                bool isOpaque = material.BlendMode is EBlendMode.BLEND_Opaque or EBlendMode.BLEND_Masked;
                if (isOpaque != opaquePass.Value)
                {
                    continue;
                }
                material.SetMeshEmitterParameters(particle.Color, particle.DynamicParameter, subUvScale, subUvOffset0, subUvOffset1);
                // Native shaders retain their cooked alpha. The general model preview uses default depth writes, which breaks
                // translucent mesh particles, so these draw with the effect's own blend and depth state.
                VfxGameShaderRenderer.RenderNativeMaterial(context, material, mesh,
                    VfxGameShaderRenderer.CreateBlendDescription(material.BlendMode),
                    !resolvedSection.Material.DisableDepthTest,
                    isOpaque,
                    (int)section.TriangleCount * 3,
                    startIndex: (int)section.StartIndex,
                    writeHitProxy: writeHitProxy && isOpaque);
            }
        }
        return true;
    }

    public void Render(
        MeshRenderContext context,
        VfxEmitterState emitter,
        MeshEmitterResources resources,
        IReadOnlyList<VfxParticle> particleSource,
        Matrix4x4 previewTransform,
        bool? opaquePass = null)
    {
        if (effect is null || resources?.Mesh is null)
        {
            return;
        }
        IReadOnlyList<VfxParticle> particles = particleSource ?? emitter.Particles;
        if (particles.Count == 0)
        {
            return;
        }

        VfxMeshEmitterDefinition meshDefinition = emitter.Definition.MeshEmitter;
        Matrix4x4 transform = previewTransform == default ? Matrix4x4.Identity : previewTransform;

        // Opaque and masked sections can be drawn in any order, but blended sections have to be drawn
        // back-to-front. Sorting once per emitter is enough because every section shares the same transform.
        bool hasBlended = false;
        for (int i = 0; i < resources.Sections.Count; i++)
        {
            if (!resources.Sections[i].IsOpaque)
            {
                hasBlended = true;
                break;
            }
        }
        bool clampDrawCount = particleSource is null && emitter.Definition.UseMaxDrawCount
            && emitter.Definition.MaxDrawCount >= 0 && particles.Count > emitter.Definition.MaxDrawCount;
        if (particleSource is null && (hasBlended || clampDrawCount))
        {
            List<VfxParticle> sortedParticles = resources.ParticleScratch;
            sortedParticles.Clear();
            sortedParticles.AddRange(particles);
            if (hasBlended)
            {
                VfxBillboardRenderer.SortParticles(sortedParticles, emitter.Definition.SortMode, context.Camera.EyePosition, transform,
                    context.Camera.CameraForward);
            }
            if (clampDrawCount && sortedParticles.Count > emitter.Definition.MaxDrawCount)
            {
                sortedParticles.RemoveRange(emitter.Definition.MaxDrawCount, sortedParticles.Count - emitter.Definition.MaxDrawCount);
            }
            particles = sortedParticles;
        }

        void RenderParticles(bool drawOpaque)
        {
            bool anyDrawableSection = false;
            for (int sectionIndex = 0; sectionIndex < resources.Sections.Count; sectionIndex++)
            {
                MeshSection candidate = resources.Sections[sectionIndex];
                if (candidate.IsOpaque == drawOpaque && candidate.Texture is not null)
                {
                    anyDrawableSection = true;
                    break;
                }
            }
            if (!anyDrawableSection)
            {
                return;
            }
            // All sections of a farther particle must be blended before any section of a nearer one.
            // A section-outer loop changes that order when particles have multiple translucent materials.
            for (int particleIndex = 0; particleIndex < particles.Count; particleIndex++)
            {
                VfxParticle particle = particles[particleIndex];
                Matrix4x4 model = VfxMeshMath.CreateParticleTransform(
                    particle,
                    emitter.Definition,
                    meshDefinition,
                    context.Camera.EyePosition,
                    context.Camera.CameraRight,
                    context.Camera.CameraUp,
                    context.Camera.CameraForward,
                    transform);
                resources.Mesh.LocalToWorld = model;
                float texturePixels = context.TexturePixels(resources.Mesh.TransformedBounds);

                for (int sectionIndex = 0; sectionIndex < resources.Sections.Count; sectionIndex++)
                {
                    MeshSection section = resources.Sections[sectionIndex];
                    if (section.IsOpaque != drawOpaque || section.Texture is null)
                    {
                        continue;
                    }
                    var constants = new MeshConstants
                    {
                        // Transposed: the shader reads its matrices column by column
                        Projection = Matrix4x4.Transpose(context.Camera.ProjectionMatrix),
                        View = Matrix4x4.Transpose(context.Camera.ViewMatrix),
                        Model = Matrix4x4.Transpose(model),
                        ParticleColor = particle.Color,
                        TintAndClip = new Vector4(
                            section.Material.EmissiveTint.X,
                            section.Material.EmissiveTint.Y,
                            section.Material.EmissiveTint.Z,
                            section.Material.OpacityMaskClipValue),
                        Flags = BuildFlags(section.Material)
                    };
                    effect.PrepDraw(context.ImmediateContext, context.GetCachedBlendState(section.Blend), constants);
                    context.ImmediateContext.PixelShader.SetSampler(0, context.SampleState);
                    context.ImmediateContext.OutputMerger.SetDepthStencilState(
                        context.GetEffectsDepthState(!section.Material.DisableDepthTest, section.IsOpaque));
                    // Linear (sRGB-decoded) texels: the scene color is linear, and the resolve encodes it for display
                    effect.RenderObject(
                        context.ImmediateContext,
                        resources.Mesh,
                        (int)section.Section.StartIndex,
                        (int)section.Section.TriangleCount * 3,
                        section.Texture.GetLinearView(texturePixels));
                }
            }
        }
        if (opaquePass != false)
        {
            RenderParticles(drawOpaque: true);
        }
        if (opaquePass != true)
        {
            RenderParticles(drawOpaque: false);
        }
        // This standard preview's own shader bound its texture and sampler directly, past the bind tracker
        context.ImmediateContext.PixelShader.SetShaderResource(0, null);
        context.LEEffect.PixelShaderResources.Reset();
        context.RestoreDefaultSamplers();
        context.ImmediateContext.OutputMerger.SetDepthStencilState(context.DefaultDepthState);
    }

    private static int BuildFlags(VfxParticleMaterialDefinition material)
    {
        int flags = 0;
        if (material.IsUnlit)
        {
            flags |= MaterialUnlitFlag;
        }
        if (material.BlendMode == VfxBlendMode.Masked)
        {
            flags |= MaterialMaskedFlag;
        }
        return flags | ((int)material.OpacitySource << OpacitySourceShift)
            | ((int)material.BlendMode << BlendModeShift);
    }

    /// <summary>
    /// Returns the world-space bounds of every live particle of a mesh emitter.
    /// </summary>
    public static bool TryGetBounds(VfxEmitterState emitter, MeshEmitterResources resources, Matrix4x4 previewTransform, Vector3 cameraPosition, Vector3 cameraRight, Vector3 cameraUp, Vector3 cameraForward, out VfxBounds bounds)
    {
        bounds = default;
        if (resources is null || emitter.Definition.MeshEmitter is null || emitter.Particles.Count == 0)
        {
            return false;
        }

        Matrix4x4 transform = previewTransform == default ? Matrix4x4.Identity : previewTransform;
        Vector3 minimum = new(float.MaxValue);
        Vector3 maximum = new(float.MinValue);
        foreach (VfxParticle particle in emitter.Particles)
        {
            Matrix4x4 model = VfxMeshMath.CreateParticleTransform(
                particle,
                emitter.Definition,
                emitter.Definition.MeshEmitter,
                cameraPosition,
                cameraRight,
                cameraUp,
                cameraForward,
                transform);
            VfxBounds particleBounds = VfxBoundsMath.Transform(resources.LocalBounds, model);
            if (!particleBounds.IsValid)
            {
                continue;
            }
            minimum = Vector3.Min(minimum, particleBounds.Minimum);
            maximum = Vector3.Max(maximum, particleBounds.Maximum);
        }

        bounds = new VfxBounds(minimum, maximum);
        return bounds.IsValid;
    }

    public void Dispose()
    {
        effect?.Dispose();
        effect = null;
    }
}
