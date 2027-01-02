using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorer.Tools.VfxCreator.Textures;

namespace LegendaryExplorer.Tools.VfxCreator.Randomization;

/// <summary>
/// Makes a random variation of a VFX document. Values are scaled rather than replaced, so a variation keeps the character of the
/// original, and anything that's zero (no gravity, no orbit, ...) stays off. Every category draws from its own random stream, so turning
/// one off doesn't change what the others do for the same seed.
/// </summary>
public static class VfxRandomizer
{
    /// <summary>Raising the spawn rate or lifetime raises the emitter's particle cap to fit, but not past this.</summary>
    private const int MaxRaisedParticles = 2000;

    private enum Stream
    {
        Emission = 1,
        SpawnArea,
        Lifetime,
        Movement,
        Size,
        Rotation,
        Color,
        GlowAndOpacity,
        Textures,
        Mesh
    }

    /// <param name="source">The effect to vary. It isn't changed.</param>
    /// <param name="selectedEmitterId">The emitter to vary with <see cref="VfxRandomizerOptions.SelectedEmitterOnly"/>.</param>
    public static VfxProjectDocument Randomize(VfxProjectDocument source, VfxRandomizerOptions options, Guid? selectedEmitterId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);

        VfxProjectDocument doc = source.Clone();
        if (options.Strength <= 0f) return doc;

        var colorShifts = new Dictionary<int, ColorShift>();
        float boundsGrowth = 1f;
        for (int i = 0; i < doc.Emitters.Count; i++)
        {
            VfxEmitterDocument emitter = doc.Emitters[i];
            if (options.SelectedEmitterOnly && emitter.Id != selectedEmitterId) continue;

            boundsGrowth = Math.Max(boundsGrowth, RandomizeEmitter(emitter, options, options.LinkEmitters ? 0 : i + 1, out ColorShift shift));
            colorShifts[i] = shift;
        }

        RandomizeTextures(doc, options, colorShifts);

        // Fixed bounds that no longer hold the effect would make the game stop drawing it while it's still on screen
        if (doc.UseFixedBounds && boundsGrowth > 1f)
        {
            doc.BoundsMinX -= Math.Abs(doc.BoundsMinX) * (boundsGrowth - 1f);
            doc.BoundsMinY -= Math.Abs(doc.BoundsMinY) * (boundsGrowth - 1f);
            doc.BoundsMinZ -= Math.Abs(doc.BoundsMinZ) * (boundsGrowth - 1f);
            doc.BoundsMaxX += Math.Abs(doc.BoundsMaxX) * (boundsGrowth - 1f);
            doc.BoundsMaxY += Math.Abs(doc.BoundsMaxY) * (boundsGrowth - 1f);
            doc.BoundsMaxZ += Math.Abs(doc.BoundsMaxZ) * (boundsGrowth - 1f);
        }
        return doc;
    }

    /// <returns>How much further particles can now reach, as a multiple of before.</returns>
    private static float RandomizeEmitter(VfxEmitterDocument e, VfxRandomizerOptions options, int streamKey, out ColorShift colorShift)
    {
        float strength = options.Strength;
        float particlesBefore = EstimateParticles(e);
        float areaFactor = 1f, lifeFactor = 1f, moveFactor = 1f, accelerationFactor = 1f, sizeFactor = 1f;

        if (options.Emission)
        {
            var rng = new Rng(options.Seed, Stream.Emission, streamKey, strength);
            e.SpawnRate.ScaleValues(rng.Factor(4f));
            float burstFactor = rng.Factor(2.5f);
            float burstTimeFactor = rng.Factor(1.5f);
            foreach (VfxBurstEvent burst in e.Bursts)
            {
                if (burst.Count > 0) burst.Count = Math.Max(1, (int)MathF.Round(burst.Count * burstFactor));
                if (burst.CountLow > 0) burst.CountLow = Math.Clamp((int)MathF.Round(burst.CountLow * burstFactor), 1, Math.Max(1, burst.Count));
                if (burst.Time > 0f) burst.Time = Math.Min(burst.Time * burstTimeFactor, Math.Max(burst.Time, e.Duration));
            }
        }

        if (options.SpawnArea)
        {
            var rng = new Rng(options.Seed, Stream.SpawnArea, streamKey, strength);
            float radiusFactor = rng.Factor(2.2f);
            float x = radiusFactor * rng.Factor(1.4f), y = radiusFactor * rng.Factor(1.4f), z = radiusFactor * rng.Factor(1.4f);
            e.ShapeRadius *= radiusFactor;
            e.ShapeInnerRadius *= radiusFactor;
            e.ShapeHeight *= z;
            e.ShapeDimensionX *= x;
            e.ShapeDimensionY *= y;
            e.ShapeDimensionZ *= z;
            e.ConeAngleDegrees *= rng.Factor(1.6f);
            areaFactor = Math.Max(radiusFactor, Math.Max(x, Math.Max(y, z)));
        }

        if (options.Lifetime)
        {
            var rng = new Rng(options.Seed, Stream.Lifetime, streamKey, strength);
            lifeFactor = rng.Factor(1.8f);
            e.Lifetime.ScaleValues(lifeFactor);
        }

        if (options.Movement)
        {
            var rng = new Rng(options.Seed, Stream.Movement, streamKey, strength);
            float speedFactor = rng.Factor(3f);
            e.InitialVelocity.ScaleValues(speedFactor);
            // Lean the whole spray to one side, in proportion to its speed
            float speed = MaxLength(e.InitialVelocity);
            Shift(e.InitialVelocity, rng.Signed() * 0.4f * speed, rng.Signed() * 0.4f * speed);
            e.RadialSpeed *= rng.Factor(2f);
            e.OrbitSpeed *= rng.Factor(2f);
            e.OrbitRadius *= rng.Factor(1.8f);
            accelerationFactor = rng.Factor(1.8f);
            e.Gravity *= accelerationFactor;
            e.Acceleration.ScaleValues(accelerationFactor);
            float windFactor = rng.Factor(2f);
            e.Wind *= windFactor;
            e.Drag *= rng.Factor(1.5f);
            e.TurbulenceStrength *= rng.Factor(2.5f);
            e.TurbulenceFrequency *= rng.Factor(1.6f);
            e.BeamNoiseStrength *= rng.Factor(2f);
            moveFactor = speedFactor * (1f + (0.4f * strength));
            accelerationFactor = Math.Max(accelerationFactor, windFactor);
        }

        if (options.Size)
        {
            var rng = new Rng(options.Seed, Stream.Size, streamKey, strength);
            sizeFactor = rng.Factor(3f);
            e.InitialSize.ScaleValues(sizeFactor);
            if (e.SizeOverLife.Mode == VfxDistributionMode.Curve)
            {
                // The same change on each axis, so sprites keep their proportions
                int keys = Math.Max(e.SizeOverLife.CurveX.Count, Math.Max(e.SizeOverLife.CurveY.Count, e.SizeOverLife.CurveZ.Count));
                for (int k = 0; k < keys; k++)
                {
                    float keyFactor = rng.Factor(1.3f);
                    if (k < e.SizeOverLife.CurveX.Count) e.SizeOverLife.CurveX[k].Value *= keyFactor;
                    if (k < e.SizeOverLife.CurveY.Count) e.SizeOverLife.CurveY[k].Value *= keyFactor;
                    if (k < e.SizeOverLife.CurveZ.Count) e.SizeOverLife.CurveZ[k].Value *= keyFactor;
                }
            }
        }

        if (options.Rotation)
        {
            var rng = new Rng(options.Seed, Stream.Rotation, streamKey, strength);
            float factor = rng.Factor(3f);
            e.RotationSpeed.ScaleValues(factor);
            e.MeshRotationRate.ScaleValues(factor);
        }

        colorShift = default;
        if (options.Color)
        {
            var rng = new Rng(options.Seed, Stream.Color, streamKey, strength);
            colorShift = new ColorShift(
                rng.Signed() * options.HueRange,
                rng.Factor(1.5f),
                rng.Factor(1.3f),
                rng.Unit() * 360f,
                options.TintNeutralColors ? MathF.Sqrt(strength) * 0.8f : 0f);
            colorShift.Apply(e.InitialColor, tintNeutral: true);
            colorShift.Apply(e.ColorOverLife, tintNeutral: false);
        }

        if (options.GlowAndOpacity)
        {
            var rng = new Rng(options.Seed, Stream.GlowAndOpacity, streamKey, strength);
            e.EmissiveIntensity *= rng.Factor(1.8f);
            if (e.Opacity > 0f) e.Opacity = Math.Clamp(e.Opacity * rng.Factor(1.5f), Math.Min(e.Opacity, 0.15f), 1f);
        }

        if (options.Mesh && e.RenderMode == VfxCreatorRenderMode.Mesh)
        {
            var rng = new Rng(options.Seed, Stream.Mesh, streamKey, strength);
            VfxMeshShapeSettings shape = e.MeshShape;
            shape.Seed = rng.Seed();
            shape.StretchX *= rng.Factor(1.5f);
            shape.StretchY *= rng.Factor(1.9f);
            shape.StretchZ *= rng.Factor(1.9f);
            shape.Bend += rng.Signed() * 0.6f;
            shape.Twist += rng.Signed() * 0.5f;
            shape.Irregularity += Math.Abs(rng.Signed()) * 0.7f;
        }

        // Fit the particle cap to what the emitter now needs, or a higher rate would only make it stutter
        float particlesAfter = EstimateParticles(e);
        if (particlesAfter > particlesBefore && particlesAfter > e.MaxParticles)
        {
            int cap = Math.Max(e.MaxParticles, (int)MathF.Ceiling(Math.Min(particlesAfter, MaxRaisedParticles)));
            if (e.MaxDrawCount >= e.MaxParticles) e.MaxDrawCount = Math.Max(e.MaxDrawCount, cap);
            e.MaxParticles = cap;
        }

        return Math.Max(Math.Max(areaFactor, sizeFactor), Math.Max(moveFactor * lifeFactor, accelerationFactor * lifeFactor * lifeFactor));
    }

    private static void RandomizeTextures(VfxProjectDocument doc, VfxRandomizerOptions options, Dictionary<int, ColorShift> colorShifts)
    {
        if (!options.Textures && !options.Color) return;

        // Normal and distortion maps hold directions, not colors
        HashSet<Guid> dataTextures = doc.Emitters.SelectMany(e => new[] { e.Material.NormalTextureId, e.Material.DistortionTextureId })
            .OfType<Guid>().ToHashSet();
        if (options.SelectedEmitterOnly) SeparateSharedTextures(doc, options, colorShifts, dataTextures);

        for (int t = 0; t < doc.Textures.Count; t++)
        {
            ProceduralTextureDocument texture = doc.Textures[t];
            if (dataTextures.Contains(texture.Id)
                || texture.Layers.Any(l => l.GeneratorType is ProceduralGeneratorType.NormalMap or ProceduralGeneratorType.DistortionMap))
            {
                continue;
            }

            int[] users = Enumerable.Range(0, doc.Emitters.Count).Where(i => doc.Emitters[i].Material.DiffuseTextureId == texture.Id).ToArray();
            // An emitter that isn't being randomized keeps its texture
            if (users.Length == 0 || !users.All(colorShifts.ContainsKey)) continue;

            if (options.Color)
            {
                ColorShift shift = colorShifts[users[0]];
                foreach (TextureGradientStop stop in texture.Layers.SelectMany(l => l.GradientStops))
                {
                    Vector3 rgb = shift.Apply(new Vector3(stop.R, stop.G, stop.B), tintNeutral: false, changeBrightness: false);
                    (stop.R, stop.G, stop.B) = (rgb.X, rgb.Y, rgb.Z);
                }
                if (texture.SourceMode != TextureSourceMode.Procedural)
                {
                    // No gradients to change, so the finished picture is recolored. Grays stay gray.
                    texture.Variation.Hue = MathF.IEEERemainder(texture.Variation.Hue + shift.Hue, 360f);
                    texture.Variation.Saturation *= shift.SaturationFactor;
                }
            }

            if (options.Textures)
            {
                // Always its own stream: two textures with the same seed would show the same pattern
                var rng = new Rng(options.Seed, Stream.Textures, t + 1, options.Strength);
                texture.Flipbook.Seed = rng.Seed();
                texture.Flipbook.Evolution *= rng.Factor(1.5f);
                foreach (ProceduralTextureLayer layer in texture.Layers)
                {
                    layer.Seed = rng.Seed();
                    layer.Scale *= rng.Factor(1.5f);
                    layer.Contrast *= rng.Factor(1.25f);
                    layer.EdgeSoftness *= rng.Factor(1.3f);
                }

                TextureVariation variation = texture.Variation;
                variation.Seed = rng.Seed();
                variation.Warp += Math.Abs(rng.Signed());
                variation.Stretch += rng.Signed() * 0.8f;
                variation.Bend += rng.Signed() * 0.7f;
                variation.Detail += Math.Abs(rng.Signed()) * 0.7f;
            }
        }
    }

    /// <summary>
    /// Gives the emitters being randomized their own copy of any texture they share with one that isn't, so their textures can change too.
    /// </summary>
    private static void SeparateSharedTextures(VfxProjectDocument doc, VfxRandomizerOptions options, Dictionary<int, ColorShift> colorShifts, HashSet<Guid> dataTextures)
    {
        foreach (ProceduralTextureDocument texture in doc.Textures.ToList())
        {
            if (dataTextures.Contains(texture.Id)) continue;
            int[] users = Enumerable.Range(0, doc.Emitters.Count).Where(i => doc.Emitters[i].Material.DiffuseTextureId == texture.Id).ToArray();
            int[] randomized = users.Where(colorShifts.ContainsKey).ToArray();
            if (randomized.Length == 0 || randomized.Length == users.Length) continue;

            VfxEmitterDocument first = doc.Emitters[randomized[0]];
            string suffix = "_" + VfxMaterialGenerator.SanitizeAssetName(first.Name, "Emitter");
            ProceduralTextureDocument copy = texture.Clone(newId: true);
            // The same every time, like everything else that comes from a seed
            copy.Id = Combine(texture.Id, first.Id);
            if (copy.SourceMode != TextureSourceMode.ExistingPackageTexture) copy.Name = UniqueName(copy.Name + suffix, doc.Textures.Select(t => t.Name));
            doc.Textures.Add(copy);
            foreach (int i in randomized)
            {
                VfxMaterialAssignment material = doc.Emitters[i].Material;
                material.DiffuseTextureId = copy.Id;
                // Two generated materials with one name would be one material, with one texture
                if (material.SourceKind != VfxMaterialSourceKind.ExistingPackageMaterial)
                {
                    material.MaterialName = UniqueName(material.MaterialName + suffix, doc.Emitters.Select(e => e.Material.MaterialName));
                }
            }
        }
    }

    private static string UniqueName(string name, IEnumerable<string> taken)
    {
        HashSet<string> names = new(taken, StringComparer.OrdinalIgnoreCase);
        string unique = name;
        for (int i = 2; names.Contains(unique); i++) unique = name + i;
        return unique;
    }

    private static Guid Combine(Guid a, Guid b)
    {
        byte[] bytes = a.ToByteArray(), other = b.ToByteArray();
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)((bytes[i] * 31) ^ other[i] ^ 0x5A);
        return new Guid(bytes);
    }

    private static float EstimateParticles(VfxEmitterDocument e)
        => (MaxOf(e.SpawnRate) * e.SpawnRateScale * MaxOf(e.Lifetime)) + e.Bursts.Sum(b => b.Count);

    private static float MaxOf(VfxFloatProperty p) => p.Mode switch
    {
        VfxDistributionMode.UniformRange => Math.Max(p.Min, p.Max),
        VfxDistributionMode.Curve when p.Curve.Count > 0 => p.Curve.Max(k => k.Value),
        _ => p.Constant
    };

    private static float MaxLength(VfxVectorProperty p) => p.Mode switch
    {
        VfxDistributionMode.UniformRange => Math.Max(p.Min.Length(), p.Max.Length()),
        VfxDistributionMode.Curve => p.SampleLookupTable().Max(v => v.Length()),
        _ => p.Constant.Length()
    };

    private static void Shift(VfxVectorProperty p, float x, float y)
    {
        p.X += x; p.MinX += x; p.MaxX += x;
        p.Y += y; p.MinY += y; p.MaxY += y;
        foreach (VfxCurveKeyframe key in p.CurveX) key.Value += x;
        foreach (VfxCurveKeyframe key in p.CurveY) key.Value += y;
    }

    private readonly record struct ColorShift(float Hue, float SaturationFactor, float BrightnessFactor, float TintHue, float TintAmount)
    {
        public void Apply(VfxColorProperty color, bool tintNeutral)
        {
            (color.R, color.G, color.B) = Shifted(color.R, color.G, color.B, tintNeutral);
            (color.MinR, color.MinG, color.MinB) = Shifted(color.MinR, color.MinG, color.MinB, tintNeutral);
            (color.MaxR, color.MaxG, color.MaxB) = Shifted(color.MaxR, color.MaxG, color.MaxB, tintNeutral);
            foreach (VfxColorKeyframe key in color.Curve)
            {
                (key.R, key.G, key.B) = Shifted(key.R, key.G, key.B, tintNeutral);
            }
        }

        private (float, float, float) Shifted(float r, float g, float b, bool tintNeutral)
        {
            // ColorOverLife multiplies InitialColor, so only one of them may change the brightness: the one that can also be tinted
            Vector3 rgb = Apply(new Vector3(r, g, b), tintNeutral, changeBrightness: tintNeutral);
            return (rgb.X, rgb.Y, rgb.Z);
        }

        /// <summary>Shifts a color in HSV. Brightness can be over 1 (glowing particles).</summary>
        public Vector3 Apply(Vector3 rgb, bool tintNeutral, bool changeBrightness)
        {
            float max = Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z));
            float min = Math.Min(rgb.X, Math.Min(rgb.Y, rgb.Z));
            if (max <= 0f || min < 0f) return rgb;

            float range = max - min;
            float saturation = range / max;
            float hue = 0f;
            if (range > 0f)
            {
                if (max == rgb.X) hue = 60f * ((rgb.Y - rgb.Z) / range);
                else if (max == rgb.Y) hue = 60f * (((rgb.Z - rgb.X) / range) + 2f);
                else hue = 60f * (((rgb.X - rgb.Y) / range) + 4f);
            }

            if (saturation < 0.08f)
            {
                // Near-white: its own hue is noise
                if (tintNeutral && TintAmount > 0f)
                {
                    hue = TintHue;
                    saturation = TintAmount;
                }
            }
            else
            {
                hue += Hue;
                saturation = Math.Clamp(saturation * SaturationFactor, 0f, 1f);
                // Another hue hardly shows on a pastel, so those get a stronger color too
                if (tintNeutral) saturation = Math.Max(saturation, TintAmount);
            }

            float value = changeBrightness ? Math.Min(max * BrightnessFactor, Math.Max(max, 4f)) : max;
            return FromHsv(hue, saturation, value);
        }

        private static Vector3 FromHsv(float hue, float saturation, float value)
        {
            float h = (((hue % 360f) + 360f) % 360f) / 60f;
            float chroma = value * saturation;
            float second = chroma * (1f - Math.Abs((h % 2f) - 1f));
            Vector3 rgb = (int)h switch
            {
                0 => new(chroma, second, 0f),
                1 => new(second, chroma, 0f),
                2 => new(0f, chroma, second),
                3 => new(0f, second, chroma),
                4 => new(second, 0f, chroma),
                _ => new(chroma, 0f, second)
            };
            return rgb + new Vector3(value - chroma);
        }
    }

    /// <summary>SplitMix64. Its own generator, so a seed someone writes down keeps working whatever .NET does with System.Random.</summary>
    private sealed class Rng(int seed, Stream stream, int key, float strength)
    {
        private const float LeastChange = 0.45f;

        private ulong state = ((ulong)(uint)seed << 32) ^ ((ulong)stream << 16) ^ (uint)key;

        public float Unit() => (Next() >> 40) / (float)(1 << 24);

        /// <summary>
        /// From -strength to strength, but never near zero: at least <see cref="LeastChange"/> of the way either way. An even spread puts most
        /// values close to no change, and a variation that looks like the original isn't one.
        /// </summary>
        public float Signed()
        {
            float u = (Unit() * 2f) - 1f;
            return MathF.CopySign(LeastChange + ((1f - LeastChange) * MathF.Abs(u)), u) * strength;
        }

        /// <summary>A multiplier from 1/maxRatio to maxRatio at full strength, as likely to shrink as to grow.</summary>
        public float Factor(float maxRatio) => MathF.Exp(Signed() * MathF.Log(maxRatio));

        public int Seed() => (int)(Next() % 1_000_000);

        private ulong Next()
        {
            ulong z = state += 0x9E3779B97F4A7C15;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
            return z ^ (z >> 31);
        }
    }
}
