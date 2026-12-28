using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Lightmaps.Codec;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using Color = LegendaryExplorerCore.SharpDX.Color;

namespace LegendaryExplorer.Lightmaps.Game;

/// <summary>One cooked instance of a <c>FoliageComponent</c> (<c>LitInstances</c> / <c>StoredFoliageInstance</c>).</summary>
public readonly record struct FoliageInstanceTransform(
    Vector3 Location,
    Vector3 XAxis,
    Vector3 YAxis,
    Vector3 ZAxis,
    float DistanceFactorSquared);

/// <summary>Quantized static lighting ready to write onto a <c>FoliageComponent</c>.</summary>
public sealed record EncodedFoliageLighting(
    Vector3 DirectionalScale,
    Vector3 SimpleScale,
    (Color C0, Color C1, Color C2)[] InstanceColors);

/// <summary>
/// Reads, samples, encodes, and writes <c>FoliageComponent</c> static lighting (<c>LitInstances</c>,
/// <c>DirectionalStaticLightingScale</c>, <c>SimpleStaticLightingScale</c>, and <c>StaticallyIrrelevantLights</c>).
///
/// Mirrors UE3's <c>FFoliageStaticLightingMesh</c>: each instance is sampled at the 8 inset corners
/// (<c>Origin ± 0.5 · BoxExtent</c>) of its <c>InstanceStaticMesh</c> bounds in world space, using the instance's
/// orthonormalized <c>(XAxis, YAxis, ZAxis)</c> tangent frame, and the 8 linear samples are averaged per instance.
///
/// At runtime in LE3, <c>FFoliageLightMap::GetInteraction</c> binds <c>DirectionalStaticLightingScale</c> to BOTH
/// <c>LightMapScale[0]</c> (normalized average colour) and <c>LightMapScale[1]</c> (per-basis maxima), and
/// <c>SimpleStaticLightingScale</c> to the simple lightmap scale. Encoding with
/// <c>DirectionalStaticLightingScale = (√M, √M, √M)</c>, <c>SL[0] = Colour</c>, and <c>SL[1] = MaxComp / M</c>
/// (where <c>M = clamp(max(1, max(MaxComp)), 1, 16)</c>) preserves full 8-bit precision in both channels and
/// reproduces the exact linear directional radiance <c>Colour · MaxComp</c> in the pixel shader.
/// </summary>
public static class FoliageLighting
{
    /// <summary>Number of bounding-box corner sample points per foliage instance (matches UE3 FFoliageStaticLightingMesh).</summary>
    public const int SamplesPerInstance = 8;

    /// <summary>Maximum instances per synthetic Lightmass chunk so vertex indices stay within <see cref="ushort.MaxValue"/> (4096 × 8 = 32768).</summary>
    public const int MaxInstancesPerChunk = 4096;

    /// <summary>Reads the cooked instance transforms from a <c>FoliageComponent</c>'s properties.</summary>
    public static List<FoliageInstanceTransform> ReadInstances(PropertyCollection props)
    {
        var result = new List<FoliageInstanceTransform>();
        if (props?.GetProp<ArrayProperty<StructProperty>>("LitInstances") is not { } lit)
            return result;
        result.Capacity = lit.Count;
        foreach (StructProperty inst in lit)
        {
            Vector3 Vec(string name) => inst.GetProp<StructProperty>(name) is { } s ? CommonStructs.GetVector3(s) : Vector3.Zero;
            float distSq = inst.GetProp<FloatProperty>("DistanceFactorSquared")?.Value ?? 0f;
            result.Add(new FoliageInstanceTransform(Vec("Location"), Vec("XAxis"), Vec("YAxis"), Vec("ZAxis"), distSq));
        }
        return result;
    }

    /// <summary>Orthonormalized world-space tangent frame of a foliage instance aligned with its ZAxis.</summary>
    public static (Vector3 TangentX, Vector3 TangentY, Vector3 TangentZ, float BitangentSign) InstanceFrame(in FoliageInstanceTransform inst)
    {
        Vector3 tz = SafeNormalize(inst.ZAxis, Vector3.UnitZ);
        Vector3 tx = inst.XAxis - tz * Vector3.Dot(tz, inst.XAxis);
        if (tx.LengthSquared() < 1e-12f)
        {
            Vector3 fromY = Vector3.Cross(inst.YAxis, tz);
            tx = fromY.LengthSquared() > 1e-12f ? fromY
                : MathF.Abs(tz.X) < 0.9f ? Vector3.Cross(tz, Vector3.UnitX) : Vector3.Cross(tz, Vector3.UnitY);
        }
        tx = Vector3.Normalize(tx);
        Vector3 tyCross = Vector3.Cross(tz, tx);
        float sign = Vector3.Dot(tyCross, inst.YAxis) < 0f ? -1f : 1f;
        Vector3 ty = tyCross * sign;
        return (tx, ty, tz, sign);
    }

    /// <summary>
    /// Computes the 8 inset bounding-box sample positions (<c>Origin ± 0.5 · BoxExtent</c>) of an instance in world space.
    /// Zero or tiny extents are clamped to at least 1 unit so synthetic proxy triangles are always non-degenerate.
    /// </summary>
    public static void SamplePositions(in FoliageInstanceTransform inst, BoxSphereBounds meshBounds, Span<Vector3> positions)
    {
        if (positions.Length < SamplesPerInstance)
            throw new ArgumentException($"Expected at least {SamplesPerInstance} positions.", nameof(positions));
        Vector3 origin = meshBounds.Origin;
        Vector3 rawExtent = meshBounds.BoxExtent;
        Vector3 extent = new(
            float.IsFinite(rawExtent.X) && rawExtent.X > 1f ? rawExtent.X : 1f,
            float.IsFinite(rawExtent.Y) && rawExtent.Y > 1f ? rawExtent.Y : 1f,
            float.IsFinite(rawExtent.Z) && rawExtent.Z > 1f ? rawExtent.Z : 1f);
        for (int corner = 0; corner < SamplesPerInstance; corner++)
        {
            float bx = (corner & 1) != 0 ? 0.5f : -0.5f;
            float by = (corner & 2) != 0 ? 0.5f : -0.5f;
            float bz = (corner & 4) != 0 ? 0.5f : -0.5f;
            Vector3 local = origin + new Vector3(bx * extent.X, by * extent.Y, bz * extent.Z);
            positions[corner] = inst.Location + inst.XAxis * local.X + inst.YAxis * local.Y + inst.ZAxis * local.Z;
        }
    }

    /// <summary>
    /// Builds a synthetic world-space <see cref="StaticMesh"/> for a chunk of foliage instances so UDK Lightmass
    /// (<c>FStaticMeshStaticLightingVertexMapping</c> with <c>bSampleVertices = true</c>) and LEX's local solver can
    /// solve every instance's 8 corners directly without shadow-casting interference.
    /// </summary>
    public static (StaticMesh Mesh, Vector3 BoundsMin, Vector3 BoundsMax) BuildProxyStaticMesh(
        IReadOnlyList<FoliageInstanceTransform> instances, int firstInstance, int count, BoxSphereBounds meshBounds)
    {
        if (count <= 0 || count > MaxInstancesPerChunk)
            throw new ArgumentOutOfRangeException(nameof(count), $"Chunk count must be in 1..{MaxInstancesPerChunk}.");

        int vertexCount = count * SamplesPerInstance;
        int triangleCount = count * 4;
        var positions = new Vector3[vertexCount];
        var vertices = new StaticMeshVertexBuffer.StaticMeshFullVertex[vertexCount];
        var indices = new ushort[triangleCount * 3];
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        Span<Vector3> corners = stackalloc Vector3[SamplesPerInstance];
        for (int i = 0; i < count; i++)
        {
            var inst = instances[firstInstance + i];
            SamplePositions(inst, meshBounds, corners);
            var (tx, _, tz, sign) = InstanceFrame(inst);
            var packedX = (PackedNormal)tx;
            var packedZ = (PackedNormal)new Vector4(tz, sign);
            int baseV = i * SamplesPerInstance;

            for (int c = 0; c < SamplesPerInstance; c++)
            {
                Vector3 p = corners[c];
                positions[baseV + c] = p;
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                vertices[baseV + c] = new StaticMeshVertexBuffer.StaticMeshFullVertex
                {
                    TangentX = packedX,
                    TangentZ = packedZ,
                    FullPrecisionUVs = [Vector2.Zero],
                };
            }

            // Two horizontal quads (bottom 0..3 and top 4..7) oriented so their face normal aligns with +tz.
            int baseI = i * 12;
            ushort v0 = (ushort)(baseV + 0), v1 = (ushort)(baseV + 1), v2 = (ushort)(baseV + 2), v3 = (ushort)(baseV + 3);
            ushort v4 = (ushort)(baseV + 4), v5 = (ushort)(baseV + 5), v6 = (ushort)(baseV + 6), v7 = (ushort)(baseV + 7);
            bool flip = Vector3.Dot(Vector3.Cross(corners[1] - corners[0], corners[3] - corners[0]), tz) < 0f;
            if (!flip)
            {
                indices[baseI + 0] = v0; indices[baseI + 1] = v1; indices[baseI + 2] = v3;
                indices[baseI + 3] = v0; indices[baseI + 4] = v3; indices[baseI + 5] = v2;
                indices[baseI + 6] = v4; indices[baseI + 7] = v5; indices[baseI + 8] = v7;
                indices[baseI + 9] = v4; indices[baseI + 10] = v7; indices[baseI + 11] = v6;
            }
            else
            {
                indices[baseI + 0] = v0; indices[baseI + 1] = v3; indices[baseI + 2] = v1;
                indices[baseI + 3] = v0; indices[baseI + 4] = v2; indices[baseI + 5] = v3;
                indices[baseI + 6] = v4; indices[baseI + 7] = v7; indices[baseI + 8] = v5;
                indices[baseI + 9] = v4; indices[baseI + 10] = v6; indices[baseI + 11] = v7;
            }
        }

        var lod = new StaticMeshRenderData
        {
            NumVertices = (uint)vertexCount,
            PositionVertexBuffer = new PositionVertexBuffer { NumVertices = (uint)vertexCount, Stride = 12, VertexData = positions },
            VertexBuffer = new StaticMeshVertexBuffer
            {
                NumTexCoords = 1,
                NumVertices = (uint)vertexCount,
                bUseFullPrecisionUVs = true,
                VertexData = vertices,
            },
            IndexBuffer = indices,
            Elements =
            [
                new StaticMeshElement
                {
                    FirstIndex = 0,
                    NumTriangles = (uint)triangleCount,
                    MinVertexIndex = 0,
                    MaxVertexIndex = (uint)(vertexCount - 1),
                    MaterialIndex = 0,
                    bEnableShadowCasting = false,
                }
            ],
        };

        var bounds = new BoxSphereBounds
        {
            Origin = (min + max) * 0.5f,
            BoxExtent = (max - min) * 0.5f,
            SphereRadius = Vector3.Distance(min, max) * 0.5f,
        };
        return (new StaticMesh { Bounds = bounds, LODModels = [lod] }, min, max);
    }

    /// <summary>Averages each instance's 8 linear directional and simple samples into one sample per instance.</summary>
    public static (Directional.Sample[] Directional, Vector3[] Simple) AverageInstanceSamples(
        IReadOnlyList<Directional.Sample> sampleDirectional, IReadOnlyList<Vector3> sampleSimple, int instanceCount)
    {
        if (sampleDirectional.Count < instanceCount * SamplesPerInstance || sampleSimple.Count < instanceCount * SamplesPerInstance)
            throw new ArgumentException("Not enough per-corner samples for the requested instance count.");

        var dir = new Directional.Sample[instanceCount];
        var simp = new Vector3[instanceCount];
        const float inv = 1f / SamplesPerInstance;
        for (int i = 0; i < instanceCount; i++)
        {
            Vector3 e0 = Vector3.Zero, e1 = Vector3.Zero, e2 = Vector3.Zero, s = Vector3.Zero;
            int offset = i * SamplesPerInstance;
            for (int c = 0; c < SamplesPerInstance; c++)
            {
                var d = sampleDirectional[offset + c];
                e0 += Vector3.Max(d.E0, Vector3.Zero);
                e1 += Vector3.Max(d.E1, Vector3.Zero);
                e2 += Vector3.Max(d.E2, Vector3.Zero);
                s += Vector3.Max(sampleSimple[offset + c], Vector3.Zero);
            }
            dir[i] = new Directional.Sample(e0 * inv, e1 * inv, e2 * inv);
            simp[i] = s * inv;
        }
        return (dir, simp);
    }

    /// <summary>
    /// Encodes per-instance directional and simple lighting for LE3's <c>FoliageComponent</c> runtime.
    /// Uses <c>DirectionalStaticLightingScale = (√M, √M, √M)</c> so <c>(SL[0]^2.2 · √M) · (SL[1]^2.2 · √M)</c>
    /// equals <c>Colour · MaxComp</c> across the full [0, 16] intensity range.
    /// </summary>
    public static EncodedFoliageLighting Encode(IReadOnlyList<Directional.Sample> instanceDirectional, IReadOnlyList<Vector3> instanceSimple)
    {
        int count = instanceDirectional.Count;
        if (instanceSimple.Count != count)
            throw new ArgumentException("Directional and simple sample counts must match.");

        var split = new (Vector3 Colour, Vector3 MaxComponents)[count];
        float maxDir = 1f;
        for (int i = 0; i < count; i++)
        {
            split[i] = Directional.Split(instanceDirectional[i]);
            var m = split[i].MaxComponents;
            maxDir = MathF.Max(maxDir, MathF.Max(m.X, MathF.Max(m.Y, m.Z)));
        }
        maxDir = MathF.Min(maxDir, Quantization.MaxLightIntensity);
        float scaleFactor = MathF.Sqrt(maxDir);
        var dirScale = new Vector3(scaleFactor, scaleFactor, scaleFactor);
        var simpleScale = Quantization.ChooseScale(instanceSimple, floor: 1f);

        var colors = new (Color C0, Color C1, Color C2)[count];
        var maxDirVec = new Vector3(maxDir);
        for (int i = 0; i < count; i++)
        {
            var (r0, g0, b0) = Quantization.Encode(split[i].Colour, Vector3.One, ByteEncoding.Gamma22);
            var (r1, g1, b1) = Quantization.Encode(split[i].MaxComponents, maxDirVec, ByteEncoding.Gamma22);
            var (r2, g2, b2) = Quantization.Encode(instanceSimple[i], simpleScale, ByteEncoding.Gamma22);
            colors[i] = (new Color(r0, g0, b0, (byte)0), new Color(r1, g1, b1, (byte)0), new Color(r2, g2, b2, (byte)0));
        }
        return new EncodedFoliageLighting(dirScale, simpleScale, colors);
    }

    /// <summary>Decodes one encoded instance using LE3's exact runtime shader math (<c>FFoliageLightMap::GetInteraction</c>).</summary>
    public static (Directional.Sample Directional, Vector3 Simple) DecodeRuntime(
        Color c0, Color c1, Color c2, Vector3 directionalScale, Vector3 simpleScale)
    {
        Vector3 o3 = Quantization.Decode(c0.R, c0.G, c0.B, directionalScale, ByteEncoding.Gamma22);
        Vector3 o4 = Quantization.Decode(c1.R, c1.G, c1.B, directionalScale, ByteEncoding.Gamma22);
        Vector3 simple = Quantization.Decode(c2.R, c2.G, c2.B, simpleScale, ByteEncoding.Gamma22);
        return (Directional.Combine(o3, o4), simple);
    }

    /// <summary>
    /// Writes encoded per-instance lighting, lighting scales, and <c>StaticallyIrrelevantLights</c> back to a
    /// <c>FoliageComponent</c> export, preserving all existing instance transforms and other component properties.
    /// </summary>
    public static void WriteComponent(ExportEntry componentExport, EncodedFoliageLighting encoded, IReadOnlyCollection<Guid> bakedLightGuids)
    {
        var props = componentExport.GetProperties();
        if (props.GetProp<ArrayProperty<StructProperty>>("LitInstances") is not { } lit)
            throw new InvalidOperationException($"{componentExport.InstancedFullPath} has no LitInstances.");
        if (lit.Count != encoded.InstanceColors.Length)
            throw new InvalidOperationException($"{componentExport.InstancedFullPath} has {lit.Count} LitInstances, but {encoded.InstanceColors.Length} encoded samples were supplied.");

        for (int i = 0; i < lit.Count; i++)
        {
            var inst = lit[i];
            var (c0, c1, c2) = encoded.InstanceColors[i];
            SetStaticLightingColor(inst.Properties, 0, c0);
            SetStaticLightingColor(inst.Properties, 1, c1);
            SetStaticLightingColor(inst.Properties, 2, c2);
        }

        SetScaleFloat(props, "DirectionalStaticLightingScale", 0, encoded.DirectionalScale.X);
        SetScaleFloat(props, "DirectionalStaticLightingScale", 1, encoded.DirectionalScale.Y);
        SetScaleFloat(props, "DirectionalStaticLightingScale", 2, encoded.DirectionalScale.Z);
        SetScaleFloat(props, "SimpleStaticLightingScale", 0, encoded.SimpleScale.X);
        SetScaleFloat(props, "SimpleStaticLightingScale", 1, encoded.SimpleScale.Y);
        SetScaleFloat(props, "SimpleStaticLightingScale", 2, encoded.SimpleScale.Z);

        // bForceDirectLightMap is true on FoliageComponent, so all statically baked lights go in StaticallyIrrelevantLights
        // (matching vanilla LE3 levels) and StaticallyRelevantLights is empty.
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>([], "StaticallyRelevantLights") { Reference = "Guid" });
        var irrelevant = bakedLightGuids?.Where(g => g != Guid.Empty).Distinct().Select(g => CommonStructs.GuidProp(g)).ToList() ?? [];
        props.AddOrReplaceProp(new ArrayProperty<StructProperty>(irrelevant, "StaticallyIrrelevantLights") { Reference = "Guid" });

        componentExport.WriteProperties(props);
    }

    private static void SetStaticLightingColor(PropertyCollection instProps, int index, Color c)
    {
        var prop = CommonStructs.ColorProp(System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B), "StaticLighting");
        prop.StaticArrayIndex = index;
        instProps.AddOrReplaceProp(prop);
    }

    private static void SetScaleFloat(PropertyCollection props, string name, int index, float value)
    {
        props.AddOrReplaceProp(new FloatProperty(value, name) { StaticArrayIndex = index });
    }

    private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback) =>
        v.LengthSquared() > 1e-20f && float.IsFinite(v.X + v.Y + v.Z) ? Vector3.Normalize(v) : fallback;
}
