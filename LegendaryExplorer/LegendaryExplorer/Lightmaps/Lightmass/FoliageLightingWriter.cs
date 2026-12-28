using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Lightmaps.Codec;
using LegendaryExplorer.Lightmaps.Game;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Lightmaps.Lightmass;

/// <summary>
/// Reassembles solved <c>FoliageComponent</c> vertex-mapping chunks from UDK Lightmass or LEX's local solver,
/// averages each instance's 8 bounding-box corner samples, encodes them for LE3's runtime, and writes them back
/// to the component's <c>LitInstances</c>, scale vectors, and <c>StaticallyIrrelevantLights</c>.
/// </summary>
public static class FoliageLightingWriter
{
    public sealed class Summary
    {
        public int Components, Instances, Skipped;
        public bool Incomplete => Skipped > 0;
    }

    public static Summary Write(IMEPackage package, LightmassScene scene, IReadOnlyDictionary<Guid, LightmassMappingResult> results)
    {
        var summary = new Summary();
        var lightMapGuids = scene.Lights
            .Where(l => !l.ShadowOnly && !l.IndirectOnly && !l.Light.IsDominant)
            .ToDictionary(l => l.Guid, l => l.Light.LightmapGuid);

        var groups = scene.Instances
            .Where(i => i.FoliageTarget != null && i.FoliageTarget.Component.FileRef == package)
            .GroupBy(i => i.FoliageTarget.Component);

        foreach (var group in groups)
        {
            var component = group.Key;
            var chunks = group.OrderBy(i => i.FoliageTarget.FirstInstance).ToList();
            int totalInstances = chunks[0].FoliageTarget.TotalInstances;

            var instanceDir = new Directional.Sample[totalInstances];
            var instanceSimple = new Vector3[totalInstances];
            var bakedLights = new HashSet<Guid>();
            bool complete = true;
            int covered = 0;

            foreach (var chunk in chunks)
            {
                var target = chunk.FoliageTarget;
                if (!results.TryGetValue(chunk.Guid, out var result)
                    || result.IsTextureMapping
                    || result.SizeX != target.InstanceCount * FoliageLighting.SamplesPerInstance
                    || result.Directional?.Length != result.SizeX
                    || result.Simple?.Length != result.SizeX)
                {
                    complete = false;
                    break;
                }

                var chunkDir = new Directional.Sample[result.SizeX];
                var chunkSimple = new Vector3[result.SizeX];
                for (int s = 0; s < result.SizeX; s++)
                {
                    var d = result.Directional[s].Sample;
                    Vector3 simp = result.Simple[s];
                    if (!Finite(d.E0) || !Finite(d.E1) || !Finite(d.E2) || !Finite(simp))
                    {
                        complete = false;
                        break;
                    }
                    chunkDir[s] = d;
                    chunkSimple[s] = simp;
                }
                if (!complete) break;

                var (avgDir, avgSimple) = FoliageLighting.AverageInstanceSamples(chunkDir, chunkSimple, target.InstanceCount);
                Array.Copy(avgDir, 0, instanceDir, target.FirstInstance, target.InstanceCount);
                Array.Copy(avgSimple, 0, instanceSimple, target.FirstInstance, target.InstanceCount);
                covered += target.InstanceCount;

                // Record every statically baked light that affected this chunk (even if fully shadowed) so LE3 never
                // falls back to dynamic lighting for an occluded static light at runtime.
                foreach (var light in chunk.RelevantLights)
                {
                    if (!light.ShadowOnly && !light.IndirectOnly && !light.Light.IsDominant && light.Light.LightmapGuid != Guid.Empty)
                        bakedLights.Add(light.Light.LightmapGuid);
                }
                if (result.LightGuids != null)
                {
                    foreach (var g in result.LightGuids)
                        if (lightMapGuids.TryGetValue(g, out var lmGuid) && lmGuid != Guid.Empty)
                            bakedLights.Add(lmGuid);
                }
            }

            if (!complete || covered != totalInstances)
            {
                summary.Skipped++;
                continue;
            }

            var encoded = FoliageLighting.Encode(instanceDir, instanceSimple);
            FoliageLighting.WriteComponent(component, encoded, bakedLights);
            summary.Components++;
            summary.Instances += totalInstances;
        }

        return summary;
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
