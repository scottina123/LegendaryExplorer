using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace LegendaryExplorer.Tools.AssetDatabase.VFXPreview;

public sealed class VfxSimulation
{
    private const float MaximumTick = 1f / 15f;
    private const float MaximumPreviewCoordinate = 1_000_000f;
    private readonly List<VfxEmitterState> emitters = [];
    private readonly Dictionary<string, VfxEmitterState> emittersByName = new(StringComparer.OrdinalIgnoreCase);
    private VfxRandom random = new(0x4C455856u);
    private Vector3 previousSourcePosition;

    public VfxPreviewDefinition Definition { get; private set; }
    public IReadOnlyList<VfxEmitterState> Emitters => emitters;
    public bool IsPlaying { get; private set; } = true;
    public bool Loop { get; set; } = true;
    public float Time { get; private set; }
    public float SystemDelay { get; private set; }
    /// <summary>Owning component position used by ParticleModuleSourceMovement. It is the grid origin by default.</summary>
    public Vector3 SourcePosition { get; set; }
    public int ParticleCount
    {
        get
        {
            int count = 0;
            for (int index = 0; index < emitters.Count; index++)
            {
                count += emitters[index].Particles.Count;
            }
            return count;
        }
    }

    public void Load(VfxPreviewDefinition definition)
    {
        Definition = definition;
        Restart();
    }

    public void Play() => IsPlaying = true;

    public void Pause() => IsPlaying = false;

    public void Restart() => Reset(warmup: true);

    /// <summary>
    /// Starts the system over; <paramref name="warmup"/> also fast-forwards it by its warmup time. A loop that ends during warmup starts over
    /// without warming up again: a system whose emitters finish at once would otherwise warm up, finish, restart and warm up again forever.
    /// </summary>
    private void Reset(bool warmup)
    {
        Time = 0;
        previousSourcePosition = SourcePosition;
        random = new VfxRandom(0x4C455856u);
        emitters.Clear();
        emittersByName.Clear();
        if (Definition is not null)
        {
            for (int index = 0; index < Definition.Emitters.Count; index++)
            {
                var emitter = new VfxEmitterState(Definition.Emitters[index]);
                InitializeEmitterTiming(emitter);
                emitters.Add(emitter);
                if (!string.IsNullOrEmpty(emitter.Definition.Name))
                {
                    emittersByName.TryAdd(emitter.Definition.Name, emitter);
                }
            }
            // ParticleSystem.Delay (optionally ranged with DelayLow) offsets the whole system.
            SystemDelay = Definition.UseSystemDelayRange
                ? Lerp(Definition.SystemDelayLow, Definition.SystemDelay, random.NextFloat())
                : Definition.SystemDelay;
        }
        IsPlaying = true;
        if (warmup && Definition is { WarmupTime: > 0 })
        {
            AdvanceWarmup(Definition.WarmupTime);
        }
    }

    private bool warmingUp;

    /// <summary>
    /// ParticleSystem.WarmupTime fast-forwards the simulation so the preview opens in a settled state.
    /// </summary>
    private void AdvanceWarmup(float warmupTime)
    {
        float remaining = Math.Min(warmupTime, 10f);
        warmingUp = true;
        try
        {
            while (remaining > 0)
            {
                float timestep = Math.Min(remaining, MaximumTick);
                TickStep(timestep);
                remaining -= timestep;
            }
        }
        finally
        {
            warmingUp = false;
        }
    }

    /// <summary>
    /// Resolves the randomized emitter duration and delay described by the required module.
    /// </summary>
    private void InitializeEmitterTiming(VfxEmitterState emitter)
    {
        VfxEmitterDefinition definition = emitter.Definition;
        emitter.CurrentDuration = definition.UseDurationRange
            ? Lerp(definition.DurationLow, definition.Duration, random.NextFloat())
            : definition.Duration;
        emitter.CurrentDelay = Math.Max(0, definition.UseDelayRange
            ? Lerp(definition.DelayLow, definition.Delay, random.NextFloat())
            : definition.Delay);
        emitter.CycleAge = 0;
        emitter.DelayRemaining = emitter.CurrentDelay;
        emitter.LoopCount = 0;
        emitter.InterpolatedBurstRate = 0;
        emitter.FiredBursts.Clear();
    }

    private static float Lerp(float from, float to, float alpha) => from + ((to - from) * alpha);

    public void Clear()
    {
        Definition = null;
        emitters.Clear();
        emittersByName.Clear();
        Time = 0;
        IsPlaying = false;
    }

    public void Tick(float elapsedSeconds)
    {
        if (!IsPlaying || Definition is null || elapsedSeconds <= 0)
        {
            return;
        }

        float remaining = Math.Min(elapsedSeconds, 0.25f);
        while (remaining > 0)
        {
            float timestep = Math.Min(remaining, MaximumTick);
            TickStep(timestep);
            remaining -= timestep;
        }
    }

    private void TickStep(float timestep)
    {
        Time += timestep;
        if (Time < SystemDelay)
        {
            return;
        }
        bool allFinished = true;
        Vector3 sourceMovement = SourcePosition - previousSourcePosition;
        foreach (VfxEmitterState emitter in emitters)
        {
            UpdateParticles(emitter, timestep, sourceMovement);
            bool spawningFinished = SpawnParticles(emitter, timestep);
            if (spawningFinished && emitter.Definition.KillOnCompleted)
            {
                // ParticleModuleRequired.bKillOnCompleted removes remaining particles once looping ends.
                emitter.Particles.Clear();
            }
            allFinished &= spawningFinished && emitter.Particles.Count == 0;
        }
        previousSourcePosition = SourcePosition;

        if (allFinished)
        {
            if (Loop)
            {
                Reset(warmup: !warmingUp);
            }
            else
            {
                IsPlaying = false;
            }
        }
    }

    private void UpdateParticles(VfxEmitterState emitter, float timestep, Vector3 sourceMovement)
    {
        Span<VfxParticle> particles = CollectionsMarshal.AsSpan(emitter.Particles);
        int writeIndex = 0;
        VfxEmitterDefinition definition = emitter.Definition;
        float emitterRelativeTime = definition.ColorScaleUsesEmitterTime ? GetEmitterRelativeTime(emitter) : 0;
        for (int readIndex = 0; readIndex < particles.Length; readIndex++)
        {
            VfxParticle particle = particles[readIndex];
            particle.PreviousPosition = particle.Position;
            particle.PreviousOrbitOffset = particle.OrbitOffset;
            particle.Age += timestep;
            if (!particle.IsAlive)
            {
                continue;
            }
            float relativeTime = particle.RelativeTime;
            particle.Position += sourceMovement
                * definition.SourceMovementScale.Evaluate(relativeTime, particle.Random);
            Vector3 acceleration = particle.Acceleration
                + definition.AccelerationOverLife.Evaluate(relativeTime, particle.Random);
            Vector3 inheritedVelocity = Vector3.Zero;
            ApplyAttractors(emitter, ref particle, ref acceleration, ref inheritedVelocity, relativeTime);
            particle.BaseVelocity += acceleration * timestep;
            Vector3 velocityOverLife = definition.VelocityOverLife.Evaluate(relativeTime, particle.Random);
            particle.Velocity = (definition.VelocityOverLifeIsAbsolute
                ? velocityOverLife
                : particle.BaseVelocity * velocityOverLife) + inheritedVelocity;
            particle.Position += particle.Velocity * timestep;
            ApplyDirectLocation(definition, ref particle, relativeTime, timestep);
            if (ApplyGroundCollision(definition, ref particle, relativeTime))
            {
                continue;
            }
            if (IsKilled(definition, particle, relativeTime))
            {
                continue;
            }
            particle.OrbitRotation += particle.OrbitRotationRate * timestep;
            particle.OrbitOffset = RotateOrbitOffset(particle.OrbitBaseOffset, particle.OrbitRotation);
            // ParticleModuleRotationRateMultiplyLife scales the rate; ParticleModuleRotationOverLifetime
            // either scales or offsets the resulting angle depending on its Scale flag.
            particle.BaseRotation += particle.RotationRate
                * definition.RotationRateMultiplierOverLife.Evaluate(relativeTime, particle.Random)
                * timestep;
            float rotationOverLife = definition.RotationOverLife.Evaluate(relativeTime, particle.Random);
            particle.Rotation = definition.RotationOverLifeScales
                ? particle.BaseRotation * rotationOverLife
                : particle.BaseRotation + rotationOverLife;
            if (definition.MeshEmitter is { } meshDefinition)
            {
                particle.MeshRotation += particle.MeshRotationRate
                    * meshDefinition.RotationRateMultiplierOverLife.Evaluate(relativeTime, particle.Random)
                    * timestep;
            }
            particle.Size = particle.BaseSize * definition.SizeOverLife.Evaluate(relativeTime, particle.Random);
            particle.Size *= definition.SizeScale.Evaluate(relativeTime, particle.Random);
            particle.Size *= definition.SizeScaleByTime.Evaluate(particle.Age, particle.Random);
            // ParticleModuleSizeMultiplyVelocity scales each axis by the current velocity magnitude.
            Vector3 velocityMultiplier = definition.SizeMultiplyVelocity.Evaluate(relativeTime, particle.Random);
            if (velocityMultiplier != Vector3.One)
            {
                particle.Size *= Vector3.One + ((velocityMultiplier - Vector3.One) * particle.Velocity.Length());
            }
            float colorScaleTime = definition.ColorScaleUsesEmitterTime
                ? emitterRelativeTime
                : relativeTime;
            particle.Color = particle.BaseColor
                * definition.ColorOverLife.Evaluate(relativeTime, particle.Random)
                * definition.ColorScaleOverLife.Evaluate(colorScaleTime, particle.Random);
            UpdateDynamicParameters(emitter, ref particle, spawn: false);
            if (definition.RandomImageTime > 0 && definition.RandomImageChanges > 0)
            {
                AdvanceRandomImage(definition, ref particle, timestep);
            }
            else
            {
                particle.SubImageIndex = EvaluateSubImageIndex(emitter, particle);
            }
            particles[writeIndex++] = particle;
        }
        if (writeIndex < particles.Length)
        {
            emitter.Particles.RemoveRange(writeIndex, particles.Length - writeIndex);
        }
    }

    private bool SpawnParticles(VfxEmitterState emitter, float timestep)
    {
        VfxEmitterDefinition definition = emitter.Definition;
        emitter.Age += timestep;
        if (definition.Loops > 0 && emitter.LoopCount >= definition.Loops)
        {
            return true;
        }

        float remaining = timestep;
        int safetyIterations = 0;
        while (remaining > 0 && safetyIterations++ < 64)
        {
            if (emitter.DelayRemaining > 0)
            {
                float consumedDelay = Math.Min(remaining, emitter.DelayRemaining);
                emitter.DelayRemaining -= consumedDelay;
                remaining -= consumedDelay;
                if (remaining <= 0)
                {
                    return false;
                }
            }

            float duration = emitter.CurrentDuration;
            if (duration <= 0)
            {
                float segmentStart = emitter.CycleAge;
                float segmentEnd = segmentStart + remaining;
                emitter.CycleAge = segmentEnd;
                SpawnSegment(emitter, segmentStart, segmentEnd);
                return false;
            }

            float timeLeftInCycle = Math.Max(0, duration - emitter.CycleAge);
            float stepInCycle = Math.Min(remaining, timeLeftInCycle);
            float start = emitter.CycleAge;
            float end = start + stepInCycle;
            emitter.CycleAge = end;
            remaining -= stepInCycle;

            SpawnSegment(emitter, start, end);

            if (emitter.CycleAge >= duration - 0.000001f)
            {
                emitter.LoopCount++;
                emitter.CycleAge = 0;
                emitter.InterpolatedBurstRate = 0;
                emitter.FiredBursts.Clear();
                if (definition.Loops > 0 && emitter.LoopCount >= definition.Loops)
                {
                    return true;
                }
                if (definition.RecalculateDurationEachLoop)
                {
                    // bDurationRecalcEachLoop re-rolls the ranged duration at every loop boundary.
                    emitter.CurrentDuration = definition.UseDurationRange
                        ? Lerp(definition.DurationLow, definition.Duration, random.NextFloat())
                        : definition.Duration;
                }
                if (!definition.DelayFirstLoopOnly)
                {
                    emitter.CurrentDelay = Math.Max(0, definition.UseDelayRange
                        ? Lerp(definition.DelayLow, definition.Delay, random.NextFloat())
                        : definition.Delay);
                    emitter.DelayRemaining = emitter.CurrentDelay;
                }
            }
        }

        return definition.Loops > 0 && emitter.LoopCount >= definition.Loops;
    }

    private void SpawnSegment(VfxEmitterState emitter, float segmentStart, float segmentEnd)
    {
        SpawnBursts(emitter, segmentStart, segmentEnd);
        float rate = emitter.Definition.SpawnRate.Evaluate(segmentEnd, random.NextFloat());
        if (!float.IsFinite(rate) || rate < 0)
        {
            rate = 0;
        }
        if (float.IsFinite(emitter.InterpolatedBurstRate) && emitter.InterpolatedBurstRate > 0)
        {
            rate += emitter.InterpolatedBurstRate;
        }
        float delta = Math.Max(0, segmentEnd - segmentStart);
        float added = rate * delta;
        if (!float.IsFinite(emitter.SpawnRemainder))
        {
            emitter.SpawnRemainder = 0;
        }
        if (float.IsFinite(added) && added > 0)
        {
            emitter.SpawnRemainder = Math.Min(emitter.SpawnRemainder + added, emitter.Definition.MaxParticles);
        }
        int spawnCount = Math.Clamp((int)(emitter.SpawnRemainder + 0.00001f), 0, emitter.Definition.MaxParticles);
        emitter.SpawnRemainder = Math.Max(0, emitter.SpawnRemainder - spawnCount);
        Spawn(emitter, spawnCount, segmentEnd);
    }

    private void SpawnBursts(VfxEmitterState emitter, float start, float end)
    {
        float effectiveEnd = emitter.CurrentDuration > 0 && end >= emitter.CurrentDuration - 0.000001f
            ? emitter.CurrentDuration
            : end;
        for (int index = 0; index < emitter.Definition.Bursts.Count; index++)
        {
            VfxBurst burst = emitter.Definition.Bursts[index];
            float burstTime = emitter.CurrentDuration > 0
                ? Math.Clamp(burst.Time, 0f, 1f) * emitter.CurrentDuration
                : Math.Max(0f, burst.Time);
            if (burstTime >= start && burstTime <= effectiveEnd && emitter.FiredBursts.Add(index))
            {
                int count = burst.CountLow >= 0
                    ? random.NextInt(Math.Min(burst.CountLow, burst.Count), Math.Max(burst.CountLow, burst.Count) + 1)
                    : burst.Count;
                if (emitter.Definition.BurstMethod == VfxBurstMethod.Interpolated && emitter.CurrentDuration > 0)
                {
                    // EPBM_Interpolated spreads the burst across the remaining emitter duration instead of
                    // releasing everything on the burst frame.
                    float span = Math.Max(0.0001f, emitter.CurrentDuration - burstTime);
                    emitter.InterpolatedBurstRate += count / span;
                    continue;
                }
                Spawn(emitter, count, burstTime);
            }
        }
    }

    private void Spawn(VfxEmitterState emitter, int count, float emitterTime)
    {
        int available = Math.Max(0, emitter.Definition.MaxParticles - emitter.Particles.Count);
        count = Math.Min(count, available);
        for (int index = 0; index < count; index++)
        {
            float sample = random.NextFloat();
            float lifetime = Math.Max(0.001f, emitter.Definition.Lifetime.Evaluate(emitterTime, random.NextFloat()));
            Vector3 baseSize = emitter.Definition.InitialSize.Evaluate(emitterTime, random.NextFloat());
            Vector3 initialVelocity = emitter.Definition.InitialVelocity.Evaluate(emitterTime, random.NextFloat());
            float initialRotation = emitter.Definition.InitialRotation.Evaluate(emitterTime, random.NextFloat());
            Vector4 baseColor = emitter.Definition.InitialColor.Evaluate(0, random.NextFloat());
            float colorScaleTime = emitter.Definition.ColorScaleUsesEmitterTime
                ? GetEmitterRelativeTime(emitter)
                : 0;
            Vector4 initialColor = baseColor
                * emitter.Definition.ColorOverLife.Evaluate(0, sample)
                * emitter.Definition.ColorScaleOverLife.Evaluate(colorScaleTime, sample);
            Vector3 initialSize = baseSize
                * emitter.Definition.SizeOverLife.Evaluate(0, sample)
                * emitter.Definition.SizeScale.Evaluate(0, sample)
                * emitter.Definition.SizeScaleByTime.Evaluate(0, sample);
            var particle = new VfxParticle
            {
                Position = emitter.Definition.EventSpawnAtSystemLocation
                    ? Vector3.Zero
                    : emitter.Definition.InitialLocation.Evaluate(emitterTime, random.NextFloat()),
                BaseVelocity = initialVelocity,
                Velocity = initialVelocity,
                BaseSize = baseSize,
                Size = initialSize,
                BaseColor = baseColor,
                Color = initialColor,
                Rotation = initialRotation,
                BaseRotation = initialRotation,
                RotationRate = emitter.Definition.RotationRate.Evaluate(emitterTime, random.NextFloat()),
                Lifetime = lifetime,
                Random = sample,
                RandomImageChangesRemaining = emitter.Definition.RandomImageChanges,
                RemainingCollisions = Math.Max(0, (int)MathF.Round(
                    emitter.Definition.Collision?.MaximumCollisions.Evaluate(0, sample) ?? 0))
            };
            if (emitter.Definition.MeshEmitter is { } meshDefinition)
            {
                particle.MeshRotation = meshDefinition.StartRotation.Evaluate(emitterTime, random.NextFloat());
                particle.MeshRotationRate = meshDefinition.StartRotationRate.Evaluate(emitterTime, random.NextFloat());
            }
            ApplySpawnInitializers(emitter, ref particle, emitterTime);
            if (emitter.Definition.DirectLocation is { } directLocation)
            {
                particle.DirectLocationOffset = directLocation.LocationOffset.Evaluate(emitterTime, random.NextFloat());
                particle.Position = directLocation.Location.Evaluate(0, particle.Random)
                    + particle.DirectLocationOffset;
            }
            particle.BaseVelocity = particle.Velocity;
            particle.PreviousPosition = particle.Position;
            particle.PreviousOrbitOffset = particle.OrbitOffset;
            UpdateDynamicParameters(emitter, ref particle, spawn: true);
            particle.SubImageIndex = EvaluateSubImageIndex(emitter, particle);
            emitter.Particles.Add(particle);
        }
    }

    private static void ApplyDirectLocation(
        VfxEmitterDefinition definition,
        ref VfxParticle particle,
        float relativeTime,
        float timestep)
    {
        if (definition.DirectLocation is not { } directLocation)
        {
            return;
        }

        // Direct Location is an update module, not initial velocity. It overwrites every earlier positional
        // contribution with the authored relative-life path and derives velocity from the real displacement.
        Vector3 position = directLocation.Location.Evaluate(relativeTime, particle.Random)
            + particle.DirectLocationOffset;
        Vector3 velocity = timestep > 0
            ? (position - particle.PreviousPosition) / timestep
            : Vector3.Zero;
        particle.Position = position;
        particle.Velocity = velocity * directLocation.ScaleFactor.Evaluate(relativeTime, particle.Random);
        particle.BaseVelocity = particle.Velocity;
    }

    private void ApplySpawnInitializers(VfxEmitterState emitter, ref VfxParticle particle, float emitterTime)
    {
        VfxEmitterDefinition definition = emitter.Definition;
        foreach (VfxSpawnInitializer initializer in definition.SpawnInitializers)
        {
            switch (initializer)
            {
                case VfxLocationSpawnInitializer location:
                    particle.Position += location.Location.Evaluate(emitterTime, random.NextFloat());
                    break;
                case VfxVelocitySpawnInitializer velocity:
                    particle.Velocity += velocity.Velocity.Evaluate(emitterTime, random.NextFloat());
                    break;
                case VfxEmitterLocationSpawnInitializer sourceLocation:
                    ApplyEmitterLocationInitializer(sourceLocation, ref particle);
                    break;
                case VfxCylinderSpawnInitializer cylinder:
                    ApplyCylinderInitializer(cylinder, ref particle, emitterTime);
                    break;
                case VfxSphereSpawnInitializer sphere:
                    ApplySphereInitializer(sphere, ref particle, emitterTime);
                    break;
                case VfxRadialVelocitySpawnInitializer radial:
                {
                    // ParticleModuleVelocity.StartVelocityRadial pushes the particle away from the emitter origin.
                    float magnitude = radial.Speed.Evaluate(emitterTime, random.NextFloat());
                    Vector3 direction = particle.Position.LengthSquared() > 0.000001f
                        ? Vector3.Normalize(particle.Position)
                        : GetRandomUnitVector();
                    particle.Velocity += direction * magnitude;
                    break;
                }
                case VfxAccelerationSpawnInitializer acceleration:
                    particle.Acceleration += acceleration.Acceleration.Evaluate(emitterTime, random.NextFloat());
                    break;
                case VfxOrbitSpawnInitializer orbit:
                    particle.OrbitBaseOffset = orbit.Offset.Evaluate(emitterTime, random.NextFloat());
                    particle.OrbitRotation = orbit.Rotation.Evaluate(emitterTime, random.NextFloat()) * MathF.Tau;
                    particle.OrbitRotationRate = orbit.RotationRate.Evaluate(emitterTime, random.NextFloat()) * MathF.Tau;
                    particle.OrbitOffset = RotateOrbitOffset(particle.OrbitBaseOffset, particle.OrbitRotation);
                    break;
            }
        }
    }

    /// <summary>
    /// Applies ParticleModuleKillBox and ParticleModuleKillHeight volumes.
    /// </summary>
    private static bool IsKilled(VfxEmitterDefinition definition, in VfxParticle particle, float relativeTime)
    {
        if (definition.KillVolumes.Count == 0)
        {
            return false;
        }

        Vector3 position = particle.Position + particle.OrbitOffset;
        foreach (VfxKillVolume volume in definition.KillVolumes)
        {
            switch (volume)
            {
                case VfxKillBox box:
                {
                    Vector3 lower = box.LowerLeftCorner.Evaluate(relativeTime, particle.Random);
                    Vector3 upper = box.UpperRightCorner.Evaluate(relativeTime, particle.Random);
                    Vector3 minimum = Vector3.Min(lower, upper);
                    Vector3 maximum = Vector3.Max(lower, upper);
                    bool inside = position.X >= minimum.X && position.X <= maximum.X
                        && position.Y >= minimum.Y && position.Y <= maximum.Y
                        && position.Z >= minimum.Z && position.Z <= maximum.Z;
                    if (inside == box.KillInside)
                    {
                        return true;
                    }
                    break;
                }
                case VfxKillHeight height:
                {
                    float plane = height.Height.Evaluate(relativeTime, particle.Random);
                    // bFloor kills particles that fall below the plane, otherwise those that rise above it.
                    if (height.IsFloor ? position.Z < plane : position.Z > plane)
                    {
                        return true;
                    }
                    break;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Applies ParticleModuleRequired.RandomImageTime / RandomImageChanges by re-rolling the sub-image.
    /// </summary>
    private static void AdvanceRandomImage(VfxEmitterDefinition definition, ref VfxParticle particle, float timestep)
    {
        if (definition.RandomImageTime <= 0 || definition.RandomImageChanges <= 0)
        {
            return;
        }

        particle.RandomImageTimer += timestep;
        if (particle.RandomImageTimer < definition.RandomImageTime || particle.RandomImageChangesRemaining <= 0)
        {
            return;
        }

        particle.RandomImageTimer -= definition.RandomImageTime;
        particle.RandomImageChangesRemaining--;
        int frameCount = Math.Max(1, definition.SubImagesHorizontal * definition.SubImagesVertical);
        // Reuse the particle's stable random sample so the sequence stays deterministic per particle.
        float sample = Fract((particle.Random * 977.13f) + (definition.RandomImageChanges - particle.RandomImageChangesRemaining));
        particle.SubImageIndex = (int)(sample * frameCount) % frameCount;
    }

    private static float Fract(float value) => value - MathF.Floor(value);

    private static Vector3 RotateOrbitOffset(Vector3 offset, Vector3 rotation)
    {
        Matrix4x4 orientation = Matrix4x4.CreateRotationX(rotation.X)
            * Matrix4x4.CreateRotationY(rotation.Y)
            * Matrix4x4.CreateRotationZ(rotation.Z);
        return Vector3.Transform(offset, orientation);
    }

    private void ApplyCylinderInitializer(VfxCylinderSpawnInitializer cylinder, ref VfxParticle particle, float emitterTime)
    {
        float radius = Math.Max(0, cylinder.StartRadius.Evaluate(emitterTime, random.NextFloat()));
        float height = Math.Max(0, cylinder.StartHeight.Evaluate(emitterTime, random.NextFloat()));
        Vector3 radialDirection = GetCylinderRadialDirection(cylinder);
        float radialDistance = cylinder.SurfaceOnly ? radius : MathF.Sqrt(random.NextFloat()) * radius;
        float heightCoordinate = GetSignedExtent(height * 0.5f, IsPositiveAllowed(cylinder, cylinder.HeightAxis), IsNegativeAllowed(cylinder, cylinder.HeightAxis));
        Vector3 cylinderOffset = radialDirection * radialDistance;
        cylinderOffset += GetAxis(cylinder.HeightAxis) * heightCoordinate;
        Vector3 startLocation = cylinder.StartLocation.Evaluate(emitterTime, random.NextFloat());
        particle.Position += startLocation + cylinderOffset;

        if (cylinder.Velocity)
        {
            Vector3 velocityDirection = cylinder.RadialVelocity
                ? cylinderOffset - (GetAxis(cylinder.HeightAxis) * heightCoordinate)
                : cylinderOffset;
            float velocityScale = cylinder.VelocityScale.Evaluate(emitterTime, random.NextFloat());
            particle.Velocity += velocityDirection * velocityScale;
        }
    }

    private Vector3 GetCylinderRadialDirection(VfxCylinderSpawnInitializer cylinder)
    {
        (VfxCylinderHeightAxis first, VfxCylinderHeightAxis second) = cylinder.HeightAxis switch
        {
            VfxCylinderHeightAxis.X => (VfxCylinderHeightAxis.Y, VfxCylinderHeightAxis.Z),
            VfxCylinderHeightAxis.Y => (VfxCylinderHeightAxis.X, VfxCylinderHeightAxis.Z),
            _ => (VfxCylinderHeightAxis.X, VfxCylinderHeightAxis.Y)
        };
        float firstCoordinate = GetSignedUnit(IsPositiveAllowed(cylinder, first), IsNegativeAllowed(cylinder, first));
        float secondCoordinate = GetSignedUnit(IsPositiveAllowed(cylinder, second), IsNegativeAllowed(cylinder, second));
        Vector3 direction = (GetAxis(first) * firstCoordinate) + (GetAxis(second) * secondCoordinate);
        return direction.LengthSquared() > 0.000001f ? Vector3.Normalize(direction) : GetAxis(first);
    }

    private float GetSignedUnit(bool positive, bool negative)
    {
        if (!positive && !negative)
        {
            return 0;
        }
        float magnitude = random.NextFloat();
        return positive && negative && random.NextFloat() < 0.5f ? -magnitude : negative && !positive ? -magnitude : magnitude;
    }

    private float GetSignedExtent(float extent, bool positive, bool negative) => GetSignedUnit(positive, negative) * extent;

    private static Vector3 GetAxis(VfxCylinderHeightAxis axis) => axis switch
    {
        VfxCylinderHeightAxis.X => Vector3.UnitX,
        VfxCylinderHeightAxis.Y => Vector3.UnitY,
        _ => Vector3.UnitZ
    };

    private static bool IsPositiveAllowed(VfxCylinderSpawnInitializer cylinder, VfxCylinderHeightAxis axis) => axis switch
    {
        VfxCylinderHeightAxis.X => cylinder.PositiveX,
        VfxCylinderHeightAxis.Y => cylinder.PositiveY,
        _ => cylinder.PositiveZ
    };

    private static bool IsNegativeAllowed(VfxCylinderSpawnInitializer cylinder, VfxCylinderHeightAxis axis) => axis switch
    {
        VfxCylinderHeightAxis.X => cylinder.NegativeX,
        VfxCylinderHeightAxis.Y => cylinder.NegativeY,
        _ => cylinder.NegativeZ
    };

    /// <summary>
    /// ParticleModuleLocationPrimitiveSphere places particles inside or on a hemisphere-masked sphere.
    /// </summary>
    private void ApplySphereInitializer(VfxSphereSpawnInitializer sphere, ref VfxParticle particle, float emitterTime)
    {
        float radius = Math.Max(0, sphere.StartRadius.Evaluate(emitterTime, random.NextFloat()));
        Vector3 direction = GetRandomUnitVector();
        direction = new Vector3(
            MaskAxis(direction.X, sphere.PositiveX, sphere.NegativeX),
            MaskAxis(direction.Y, sphere.PositiveY, sphere.NegativeY),
            MaskAxis(direction.Z, sphere.PositiveZ, sphere.NegativeZ));
        if (direction.LengthSquared() <= 0.000001f)
        {
            direction = Vector3.UnitX;
        }
        direction = Vector3.Normalize(direction);
        float distance = sphere.SurfaceOnly ? radius : MathF.Cbrt(random.NextFloat()) * radius;
        Vector3 offset = direction * distance;
        particle.Position += sphere.StartLocation.Evaluate(emitterTime, random.NextFloat()) + offset;
        if (sphere.Velocity)
        {
            particle.Velocity += direction * sphere.VelocityScale.Evaluate(emitterTime, random.NextFloat());
        }
    }

    private static float MaskAxis(float value, bool positiveAllowed, bool negativeAllowed)
    {
        if (value >= 0)
        {
            return positiveAllowed ? value : negativeAllowed ? -value : 0;
        }
        return negativeAllowed ? value : positiveAllowed ? -value : 0;
    }

    private Vector3 GetRandomUnitVector()
    {
        float z = (random.NextFloat() * 2f) - 1f;
        float angle = random.NextFloat() * MathF.Tau;
        float planar = MathF.Sqrt(Math.Max(0, 1f - (z * z)));
        return new Vector3(planar * MathF.Cos(angle), planar * MathF.Sin(angle), z);
    }

    private static float GetEmitterRelativeTime(VfxEmitterState emitter)
    {
        if (emitter.CurrentDuration <= 0)
        {
            return emitter.CycleAge;
        }
        return Math.Clamp(emitter.CycleAge / emitter.CurrentDuration, 0, 1);
    }

    private static float EvaluateSubImageIndex(VfxEmitterState emitter, in VfxParticle particle)
    {
        VfxEmitterDefinition definition = emitter.Definition;
        float frameRate = Math.Max(0, definition.SubUVFrameRate.Evaluate(
            definition.SubUVUseEmitterTime ? emitter.Age : particle.RelativeTime,
            particle.Random));
        if (frameRate > 0)
        {
            float time = definition.SubUVUseEmitterTime ? emitter.Age : particle.Age;
            return Math.Max(0, definition.SubUVStartingFrame - 1) + (time * frameRate);
        }
        if (definition.SubImageSelect is { } subImageSelect)
        {
            return subImageSelect.Evaluate(particle.RelativeTime, particle.Random);
        }
        return definition.SubImageIndex.Evaluate(particle.RelativeTime, particle.Random);
    }

    public bool TryGetBounds(out Vector3 minimum, out Vector3 maximum)
        => TryGetBounds(Definition?.SystemTransform ?? Matrix4x4.Identity, out minimum, out maximum);

    public bool TryGetBounds(Matrix4x4 previewTransform, out Vector3 minimum, out Vector3 maximum)
    {
        if (Definition?.FixedLocalBounds is { IsValid: true } fixedLocalBounds)
        {
            VfxBounds fixedWorldBounds = VfxBoundsMath.Transform(fixedLocalBounds, previewTransform);
            minimum = fixedWorldBounds.Minimum;
            maximum = fixedWorldBounds.Maximum;
            return fixedWorldBounds.IsValid;
        }

        return TryGetDynamicBounds(previewTransform, out minimum, out maximum);
    }

    private static void UpdateDynamicParameters(VfxEmitterState emitter, ref VfxParticle particle, bool spawn)
    {
        IReadOnlyList<VfxDynamicParameterDefinition> parameters = emitter.Definition.DynamicParameters;
        for (int index = 0; index < Math.Min(4, parameters.Count); index++)
        {
            VfxDynamicParameterDefinition parameter = parameters[index];
            if (!spawn && parameter.SpawnTimeOnly)
            {
                continue;
            }

            float time = parameter.UseEmitterTime ? GetEmitterRelativeTime(emitter) : particle.RelativeTime;
            float authoredValue = parameter.Value.Evaluate(time, particle.Random);
            float value = parameter.ValueMethod switch
            {
                VfxDynamicParameterValueMethod.VelocityX => particle.Velocity.X,
                VfxDynamicParameterValueMethod.VelocityY => particle.Velocity.Y,
                VfxDynamicParameterValueMethod.VelocityZ => particle.Velocity.Z,
                VfxDynamicParameterValueMethod.VelocityMagnitude => particle.Velocity.Length(),
                _ => authoredValue
            };
            if (parameter.ValueMethod != VfxDynamicParameterValueMethod.UserSet
                && parameter.ScaleVelocityByParamValue)
            {
                value *= authoredValue;
            }
            particle.DynamicParameter[index] = value;
        }
    }

    private VfxEmitterState FindEmitterByName(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }
        return emittersByName.TryGetValue(name, out VfxEmitterState emitter) ? emitter : null;
    }

    private void ApplyEmitterLocationInitializer(VfxEmitterLocationSpawnInitializer initializer, ref VfxParticle particle)
    {
        VfxEmitterState source = FindEmitterByName(initializer.EmitterName);
        if (source?.Particles.Count > 0)
        {
            VfxParticle sourceParticle = source.Particles[random.NextInt(0, source.Particles.Count)];
            particle.Position += sourceParticle.Position + sourceParticle.OrbitOffset;
            if (initializer.InheritVelocity)
            {
                particle.Velocity += sourceParticle.Velocity * initializer.InheritVelocityScale;
            }
        }
    }

    private void ApplyAttractors(VfxEmitterState emitter, ref VfxParticle particle, ref Vector3 acceleration, ref Vector3 inheritedVelocity, float relativeTime)
    {
        foreach (VfxPointAttractorDefinition attractor in emitter.Definition.PointAttractors)
        {
            Vector3 delta = attractor.Position.Evaluate(relativeTime, particle.Random) - particle.Position;
            float distance = delta.Length();
            float range = Math.Max(0.0001f, attractor.Range.Evaluate(relativeTime, particle.Random));
            if (!float.IsFinite(distance) || !float.IsFinite(range) || distance <= 0.0001f || distance > range)
            {
                continue;
            }
            float strength = attractor.Strength.Evaluate(relativeTime, particle.Random);
            if (!float.IsFinite(strength))
            {
                continue;
            }
            if (attractor.StrengthByDistance)
            {
                strength *= 1 - (distance / range);
            }
            Vector3 pull = delta / distance * strength;
            if (!float.IsFinite(pull.X) || !float.IsFinite(pull.Y) || !float.IsFinite(pull.Z))
            {
                continue;
            }
            if (attractor.OverrideVelocity)
            {
                particle.BaseVelocity = pull;
                particle.Velocity = pull;
            }
            else
            {
                acceleration += pull;
            }
        }

        foreach (VfxParticleAttractorDefinition attractor in emitter.Definition.ParticleAttractors)
        {
            VfxEmitterState source = FindEmitterByName(attractor.EmitterName);
            if (source?.Particles.Count is not > 0)
            {
                continue;
            }
            VfxParticle sourceParticle = source.Particles[(int)(particle.Random * source.Particles.Count) % source.Particles.Count];
            Vector3 delta = sourceParticle.Position - particle.Position;
            float distance = delta.Length();
            float range = Math.Max(0.0001f, attractor.Range.Evaluate(relativeTime, particle.Random));
            if (float.IsFinite(distance) && float.IsFinite(range) && distance > 0.0001f && distance <= range)
            {
                float strength = attractor.Strength.Evaluate(relativeTime, particle.Random);
                if (float.IsFinite(strength))
                {
                    Vector3 pull = delta / distance * strength;
                    if (float.IsFinite(pull.X) && float.IsFinite(pull.Y) && float.IsFinite(pull.Z))
                    {
                        acceleration += pull;
                    }
                }
                if (attractor.InheritSourceVelocity)
                {
                    inheritedVelocity += sourceParticle.Velocity;
                }
            }
        }
    }

    private static bool ApplyGroundCollision(VfxEmitterDefinition definition, ref VfxParticle particle, float relativeTime)
    {
        VfxCollisionDefinition collision = definition.Collision;
        if (collision is null || particle.CollisionDisabled || particle.Age < collision.Delay.Evaluate(relativeTime, particle.Random)
            || particle.Position.Z >= 0 || particle.Velocity.Z >= 0)
        {
            return false;
        }

        particle.Position.Z = 0;
        Vector3 damping = Vector3.Abs(collision.Damping.Evaluate(relativeTime, particle.Random));
        particle.BaseVelocity = new Vector3(
            particle.BaseVelocity.X * damping.X,
            particle.BaseVelocity.Y * damping.Y,
            MathF.Abs(particle.BaseVelocity.Z) * damping.Z);
        particle.Velocity = particle.BaseVelocity;
        particle.RemainingCollisions--;
        if (particle.RemainingCollisions > 0)
        {
            return false;
        }

        switch (collision.Completion)
        {
            case VfxCollisionCompletion.Kill:
                return true;
            case VfxCollisionCompletion.HaltCollisions:
                particle.CollisionDisabled = true;
                break;
            case VfxCollisionCompletion.FreezeRotation:
                particle.RotationRate = 0;
                particle.MeshRotationRate = Vector3.Zero;
                break;
            case VfxCollisionCompletion.FreezeTranslation:
            case VfxCollisionCompletion.FreezeMovement:
            case VfxCollisionCompletion.Freeze:
                particle.BaseVelocity = Vector3.Zero;
                particle.Velocity = Vector3.Zero;
                particle.Acceleration = Vector3.Zero;
                if (collision.Completion != VfxCollisionCompletion.FreezeTranslation)
                {
                    particle.RotationRate = 0;
                    particle.MeshRotationRate = Vector3.Zero;
                }
                break;
        }
        return false;
    }

    public bool TryGetDynamicBounds(out Vector3 minimum, out Vector3 maximum)
        => TryGetDynamicBounds(Definition?.SystemTransform ?? Matrix4x4.Identity, out minimum, out maximum);

    public bool TryGetDynamicBounds(Matrix4x4 previewTransform, out Vector3 minimum, out Vector3 maximum)
        => TryGetDynamicBounds(_ => previewTransform, out minimum, out maximum);

    public bool TryGetDynamicBounds(Func<VfxEmitterDefinition, Matrix4x4> transformProvider, out Vector3 minimum, out Vector3 maximum)
    {
        minimum = new Vector3(float.MaxValue);
        maximum = new Vector3(float.MinValue);
        bool found = false;
        foreach (VfxEmitterState emitter in emitters)
        {
            Matrix4x4 previewTransform = transformProvider?.Invoke(emitter.Definition) ?? Matrix4x4.Identity;
            foreach (VfxParticle particle in emitter.Particles)
            {
                Vector3 size = Vector3.Abs(particle.Size);
                Vector3 extent = new(
                    size.X * Math.Max(0.0001f, emitter.Definition.SourceAspect.X) * 0.5f,
                    size.Y * Math.Max(0.0001f, emitter.Definition.SourceAspect.Y) * 0.5f,
                    Math.Max(size.X, size.Y) * 0.5f);
                Vector3 localRenderPosition = particle.Position + particle.OrbitOffset;
                VfxBounds particleBounds = VfxBoundsMath.Transform(
                    new VfxBounds(localRenderPosition - extent, localRenderPosition + extent),
                    previewTransform);
                if (!particleBounds.IsValid
                    || !IsUsableBoundsValue(particleBounds.Minimum)
                    || !IsUsableBoundsValue(particleBounds.Maximum))
                {
                    continue;
                }
                minimum = Vector3.Min(minimum, particleBounds.Minimum);
                maximum = Vector3.Max(maximum, particleBounds.Maximum);
                found = true;
            }
        }
        return found;
    }

    private static bool IsUsableBoundsValue(Vector3 value) => VfxBoundsMath.IsFinite(value)
        && MathF.Abs(value.X) <= MaximumPreviewCoordinate
        && MathF.Abs(value.Y) <= MaximumPreviewCoordinate
        && MathF.Abs(value.Z) <= MaximumPreviewCoordinate;
}

public sealed class VfxEmitterState(VfxEmitterDefinition definition)
{
    public VfxEmitterDefinition Definition { get; } = definition;
    public List<VfxParticle> Particles { get; } = [];
    internal HashSet<int> FiredBursts { get; } = [];
    internal float Age { get; set; }
    internal float CycleAge { get; set; }
    internal float DelayRemaining { get; set; }
    internal int LoopCount { get; set; }
    internal float SpawnRemainder { get; set; }
    internal float CurrentDuration { get; set; }
    internal float CurrentDelay { get; set; }
    internal float InterpolatedBurstRate { get; set; }
}

internal struct VfxRandom(uint state)
{
    private uint state = state == 0 ? 1u : state;

    public uint Next()
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    public float NextFloat() => (Next() & 0x00FFFFFF) / 16777216f;

    public int NextInt(int minimum, int maximum)
        => maximum <= minimum ? minimum : minimum + (int)(Next() % (uint)(maximum - minimum));
}
