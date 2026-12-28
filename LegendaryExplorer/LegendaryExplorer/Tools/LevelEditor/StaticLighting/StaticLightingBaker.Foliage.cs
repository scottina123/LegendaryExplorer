using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using LegendaryExplorer.Lightmaps.Codec;
using LegendaryExplorer.Lightmaps.Game;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.LevelEditor;

public sealed partial class StaticLightingBaker
{
    /// <summary>
    /// Collects cooked <c>FoliageComponent</c> receivers from <see cref="FoliageFactoryProxy"/> actors in
    /// <paramref name="targetFiles"/>, building 8 inset bounding-box sample points per instance.
    /// </summary>
    private static List<StaticLightingFoliageTarget> CollectFoliageTargets(
        ActorProxy[] actorArray,
        IReadOnlySet<OpenLevelFile> targetFiles,
        LevelEditorRenderContext renderContext,
        IReadOnlySet<ExportEntry> exactTargetComponents)
    {
        var result = new List<StaticLightingFoliageTarget>();
        Span<Vector3> corners = stackalloc Vector3[FoliageLighting.SamplesPerInstance];
        foreach (FoliageFactoryProxy factory in actorArray.OfType<FoliageFactoryProxy>())
        {
            if (factory.IsDraft || factory.OwningFile is not { } owningFile || !targetFiles.Contains(owningFile))
                continue;

            foreach (FoliageComponentProxy component in factory.FoliageComponents)
            {
                if (exactTargetComponents is not null && !exactTargetComponents.Contains(component.Export))
                    continue;

                PropertyCollection effectiveProps = EffectiveLightingProperties.Read(component.Export, renderContext?.PackageCache);
                if (effectiveProps.GetProp<BoolProperty>("bUsePrecomputedShadows") is { Value: false }
                    || effectiveProps.GetProp<BoolProperty>("bAcceptsLights") is { Value: false })
                    continue;

                var instances = FoliageLighting.ReadInstances(component.Properties);
                if (instances.Count == 0)
                    continue;

                BoxSphereBounds meshBounds = new() { Origin = new Vector3(0, 0, 16), BoxExtent = new Vector3(16, 16, 16), SphereRadius = 28 };
                if (renderContext is not null
                    && EffectiveLightingProperties.ResolveReference(component.Export, "InstanceStaticMesh", renderContext.PackageCache) is { } meshExport)
                {
                    StaticMesh stm = renderContext.GetStaticMesh(meshExport);
                    if (stm is not null && stm.Bounds.BoxExtent.LengthSquared() > 0f)
                        meshBounds = stm.Bounds;
                }

                var sampleVertices = new StaticLightingVertex[instances.Count * FoliageLighting.SamplesPerInstance];
                var min = new Vector3(float.MaxValue);
                var max = new Vector3(float.MinValue);
                for (int i = 0; i < instances.Count; i++)
                {
                    var inst = instances[i];
                    FoliageLighting.SamplePositions(inst, meshBounds, corners);
                    var (tx, ty, tz, _) = FoliageLighting.InstanceFrame(inst);
                    int baseIdx = i * FoliageLighting.SamplesPerInstance;
                    for (int c = 0; c < FoliageLighting.SamplesPerInstance; c++)
                    {
                        Vector3 p = corners[c];
                        min = Vector3.Min(min, p);
                        max = Vector3.Max(max, p);
                        sampleVertices[baseIdx + c] = new StaticLightingVertex(p, tz, tx, ty, Vector2.Zero);
                    }
                }

                float shadowScale = MathF.Max(1f, MathF.Min(meshBounds.BoxExtent.Length() * 0.05f, 4f));
                result.Add(new StaticLightingFoliageTarget
                {
                    File = owningFile,
                    Component = component.Export,
                    LightingChannelMask = component.LightingChannelMask,
                    Instances = instances,
                    SampleVertices = sampleVertices,
                    BoundsMin = min,
                    BoundsMax = max,
                    SampleShadowScale = shadowScale,
                });
            }
        }
        return result;
    }

    /// <summary>
    /// Bakes all <see cref="foliageTargets"/> using either the Native C++ or Classic C# direct-light evaluator.
    /// </summary>
    private StaticLightingFoliageBake[] BakeFoliageClassic(
        NativeStaticLightingContext nativeContext,
        CancellationToken cancellationToken,
        IProgress<string> progress,
        IProgress<StaticLightingBuildProgress> detailedProgress,
        string progressMode,
        ref int workUnitCount)
    {
        if (foliageTargets.Count == 0)
            return [];

        var results = new StaticLightingFoliageBake[foliageTargets.Count];
        int workerCount = settings.EffectiveWorkerThreads;

        for (int index = 0; index < foliageTargets.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StaticLightingFoliageTarget target = foliageTargets[index];
            ReportBuildProgress(detailedProgress, progressMode, "Baking foliage instances",
                index + 1, foliageTargets.Count, target.Component);

            long lightPrepStart = Stopwatch.GetTimestamp();
            var affectingLights = lights
                .Where(light => LightCanAffect(light, target.LightingChannelMask,
                    target.SampleVertices.Length > 0, target.BoundsMin, target.BoundsMax))
                .ToArray();
            Guid[] bakedLightGuids = affectingLights
                .Select(light => light.EffectiveLightmapGuid)
                .Where(g => g != Guid.Empty)
                .Distinct()
                .ToArray();
            StaticLightingAreaEmitter[] affectingEmitters = emissiveEmitterIndex.Count == 0
                ? []
                : emissiveEmitterIndex.Query(target.BoundsMin, target.BoundsMax, target.LightingChannelMask, target.Component);

            PreparedLighting preparedLighting = PrepareLighting(affectingLights, affectingEmitters);
            var counters = new BakeCounters
            {
                AffectingEmissiveEmitters = affectingEmitters.Length,
                LightPreparationTicks = Stopwatch.GetTimestamp() - lightPrepStart,
            };

            Stopwatch componentTimer = Stopwatch.StartNew();
            int sampleCount = target.SampleVertices.Length;
            Vector3[][] coefficients;

            if (nativeContext is not null)
            {
                var samples = new StaticLightingSurfaceSample[sampleCount];
                for (int s = 0; s < sampleCount; s++)
                {
                    StaticLightingVertex v = target.SampleVertices[s];
                    // Classic/Native evaluates ScottinaDirectionalBasis, which is UE3's Codec.Directional.Basis
                    // rotated -90° around Normal; passing (Bitangent, -Tangent) aligns the output to UE3's basis.
                    samples[s] = new StaticLightingSurfaceSample(v.Position, v.Normal, v.Bitangent,
                        -v.Tangent, v.Normal, target.Component, -1, target.SampleShadowScale);
                }
                NativeStaticLightingBake nativeBake = nativeContext.BakeSamples(samples, preparedLighting,
                    4, false, workerCount, textureMapping: false,
                    target.Component, index + 1, foliageTargets.Count);
                coefficients = nativeBake.Coefficients;
                counters.MergeNative(nativeBake);
            }
            else
            {
                coefficients = [new Vector3[sampleCount], new Vector3[sampleCount], new Vector3[sampleCount], new Vector3[sampleCount]];
                Parallel.ForEach(Partitioner.Create(0, sampleCount, 256),
                    CreateParallelOptions(cancellationToken, workerCount), range =>
                {
                    var localCounters = new BakeCounterValues();
                    long samplingStart = Stopwatch.GetTimestamp();
                    for (int s = range.Item1; s < range.Item2; s++)
                    {
                        StaticLightingVertex v = target.SampleVertices[s];
                        var sample = new StaticLightingSurfaceSample(v.Position, v.Normal, v.Bitangent,
                            -v.Tangent, v.Normal, target.Component, -1, target.SampleShadowScale);
                        EvaluateLighting(sample, preparedLighting, coefficients, s,
                            useCompressedDirectionalLightMap: false, ref localCounters);
                    }
                    long ticks = Stopwatch.GetTimestamp() - samplingStart;
                    localCounters.VertexSamplingTicks += ticks;
                    localCounters.DirectLightingTicks += ticks;
                    counters.Merge(localCounters);
                });
            }

            Vector3 envDir = Vector3.Max(Vector3.Zero, preparedLighting.Environment);
            var sampleDir = new Directional.Sample[sampleCount];
            var sampleSimple = new Vector3[sampleCount];
            for (int s = 0; s < sampleCount; s++)
            {
                sampleDir[s] = new Directional.Sample(
                    coefficients[0][s] + envDir,
                    coefficients[1][s] + envDir,
                    coefficients[2][s] + envDir);
                sampleSimple[s] = coefficients[3][s];
            }
            var (avgDir, avgSimple) = FoliageLighting.AverageInstanceSamples(sampleDir, sampleSimple, target.Instances.Count);
            var encoded = FoliageLighting.Encode(avgDir, avgSimple);
            componentTimer.Stop();

            StaticLightingComponentDiagnostics diagnostic = counters.CreateDiagnostics(
                new StaticLightingMappingDiagnostics(), componentTimer.Elapsed.TotalMilliseconds);
            results[index] = new StaticLightingFoliageBake
            {
                Target = target,
                Encoded = encoded,
                BakedLightGuids = bakedLightGuids,
                Diagnostics = diagnostic,
            };
            workUnitCount += Math.Max(1, (sampleCount + 255) / 256);

            progress?.Report($"Baked foliage lighting {index + 1:N0}/{foliageTargets.Count:N0}: " +
                             $"#{target.Component.UIndex:N0} {target.Component.Parent?.ObjectName.Instanced}." +
                             $"{target.Component.ObjectName.Instanced} ({target.Instances.Count:N0} instances; " +
                             $"{affectingLights.Length:N0} lights; {diagnostic.RaysCast:N0} rays; " +
                             $"total {diagnostic.BakeMilliseconds / 1000d:F2}s)");
        }

        return results;
    }
}
