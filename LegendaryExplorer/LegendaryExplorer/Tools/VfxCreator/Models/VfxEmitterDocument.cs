using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Text.Json.Serialization;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Meshes;

namespace LegendaryExplorer.Tools.VfxCreator.Models;

public enum VfxSpawnShapeType
{
    Point,
    Sphere,
    Box,
    Cylinder,
    Cone,
    Ring,
    Plane,
    MeshSurface
}

public enum VfxCreatorRenderMode
{
    CameraFacingSprite,
    DirectionAlignedSprite,
    Mesh,
    SubUV,
    Ribbon,
    Trail,
    Beam
}

public enum VfxMaterialSourceKind
{
    GeneratedPreset,
    ExistingPackageMaterial,
    MaterialInstance
}

public enum VfxMaterialPresetKind
{
    Translucent,
    Additive,
    Masked,
    Emissive,
    Smoke,
    Fire,
    Water,
    HeatDistortion,
    Hologram,
    Energy
}

public sealed class VfxMaterialParameterEntry : NotifyPropertyChangedBase
{
    private string name = "Param";
    private float scalarValue = 1f;
    private float r = 1f;
    private float g = 1f;
    private float b = 1f;
    private float a = 1f;
    private bool isVector;

    public string Name { get => name; set => SetProperty(ref name, value ?? string.Empty); }
    public bool IsVector { get => isVector; set => SetProperty(ref isVector, value); }
    public float ScalarValue { get => scalarValue; set => SetProperty(ref scalarValue, value); }
    public float R { get => r; set => SetProperty(ref r, value); }
    public float G { get => g; set => SetProperty(ref g, value); }
    public float B { get => b; set => SetProperty(ref b, value); }
    public float A { get => a; set => SetProperty(ref a, value); }

    public VfxMaterialParameterEntry Clone() => new()
    {
        Name = Name, IsVector = IsVector, ScalarValue = ScalarValue,
        R = R, G = G, B = B, A = A
    };
}

public sealed class VfxMaterialAssignment : NotifyPropertyChangedBase
{
    private VfxMaterialSourceKind sourceKind = VfxMaterialSourceKind.GeneratedPreset;
    private VfxMaterialPresetKind presetKind = VfxMaterialPresetKind.Translucent;
    private VfxBlendMode blendMode = VfxBlendMode.Translucent;
    private bool isUnlit = true;
    private bool twoSided = true;
    private float emissiveIntensity = 1f;
    private float opacityScale = 1f;
    private float distortionStrength;
    private float opacityMaskClipValue = 0.333f;
    private bool softParticles = true;
    private float softParticleDepthBias = 16f;
    private string materialName = "M_VFX_Particle";
    private string existingMaterialPath;
    private string parentMaterialPath;
    private Guid? diffuseTextureId;
    private Guid? materialTextureId;
    private VfxOpacitySource opacitySource;
    private Guid? normalTextureId;
    private Guid? distortionTextureId;
    private string existingDiffuseTexturePath;
    private string existingNormalTexturePath;

    public VfxMaterialSourceKind SourceKind { get => sourceKind; set => SetProperty(ref sourceKind, value); }
    public VfxMaterialPresetKind PresetKind { get => presetKind; set => SetProperty(ref presetKind, value); }
    public VfxBlendMode BlendMode { get => blendMode; set => SetProperty(ref blendMode, value); }
    public bool IsUnlit { get => isUnlit; set => SetProperty(ref isUnlit, value); }
    public bool TwoSided { get => twoSided; set => SetProperty(ref twoSided, value); }
    public float EmissiveIntensity { get => emissiveIntensity; set => SetProperty(ref emissiveIntensity, Math.Max(0f, value)); }
    public float OpacityScale { get => opacityScale; set => SetProperty(ref opacityScale, Math.Clamp(value, 0f, 4f)); }
    public float DistortionStrength { get => distortionStrength; set => SetProperty(ref distortionStrength, Math.Clamp(value, 0f, 2f)); }
    public float OpacityMaskClipValue { get => opacityMaskClipValue; set => SetProperty(ref opacityMaskClipValue, Math.Clamp(value, 0.01f, 0.99f)); }
    public bool SoftParticles { get => softParticles; set => SetProperty(ref softParticles, value); }
    public float SoftParticleDepthBias { get => softParticleDepthBias; set => SetProperty(ref softParticleDepthBias, Math.Max(0.1f, value)); }
    public string MaterialName { get => materialName; set => SetProperty(ref materialName, value ?? "M_VFX_Particle"); }
    public string ExistingMaterialPath { get => existingMaterialPath; set => SetProperty(ref existingMaterialPath, value); }
    public string ParentMaterialPath { get => parentMaterialPath; set => SetProperty(ref parentMaterialPath, value); }
    public Guid? DiffuseTextureId { get => diffuseTextureId; set => SetProperty(ref diffuseTextureId, value); }
    /// <summary>
    /// For an existing package material: the texture the material already draws. If <see cref="DiffuseTextureId"/> is another one, or this one
    /// was changed, saving makes a copy of the material that draws the new texture.
    /// </summary>
    public Guid? MaterialTextureId { get => materialTextureId; set => SetProperty(ref materialTextureId, value); }
    /// <summary>What the material reads as opacity from its texture. Generated materials always use the alpha channel.</summary>
    public VfxOpacitySource OpacitySource { get => opacitySource; set => SetProperty(ref opacitySource, value); }
    public Guid? NormalTextureId { get => normalTextureId; set => SetProperty(ref normalTextureId, value); }
    public Guid? DistortionTextureId { get => distortionTextureId; set => SetProperty(ref distortionTextureId, value); }
    public string ExistingDiffuseTexturePath { get => existingDiffuseTexturePath; set => SetProperty(ref existingDiffuseTexturePath, value); }
    public string ExistingNormalTexturePath { get => existingNormalTexturePath; set => SetProperty(ref existingNormalTexturePath, value); }
    /// <summary>The copy of an existing package material that was saved to draw another texture.</summary>
    [JsonIgnore]
    public VfxSavedCopy SavedCopy { get; set; }
    public ObservableCollection<VfxMaterialParameterEntry> Parameters { get; set; } = [];

    public void ApplyPresetDefaults(VfxMaterialPresetKind preset)
    {
        PresetKind = preset;
        SourceKind = VfxMaterialSourceKind.GeneratedPreset;
        OpacitySource = VfxOpacitySource.TextureAlpha;
        switch (preset)
        {
            case VfxMaterialPresetKind.Translucent:
                BlendMode = VfxBlendMode.Translucent;
                IsUnlit = true;
                EmissiveIntensity = 1.0f;
                OpacityScale = 1.0f;
                DistortionStrength = 0f;
                SoftParticles = true;
                break;
            case VfxMaterialPresetKind.Additive:
                BlendMode = VfxBlendMode.Additive;
                IsUnlit = true;
                EmissiveIntensity = 1.5f;
                OpacityScale = 1.0f;
                DistortionStrength = 0f;
                SoftParticles = true;
                break;
            case VfxMaterialPresetKind.Masked:
                BlendMode = VfxBlendMode.Masked;
                IsUnlit = false;
                EmissiveIntensity = 0.2f;
                OpacityScale = 1.0f;
                OpacityMaskClipValue = 0.35f;
                DistortionStrength = 0f;
                SoftParticles = false;
                break;
            case VfxMaterialPresetKind.Emissive:
                BlendMode = VfxBlendMode.Additive;
                IsUnlit = true;
                EmissiveIntensity = 3.0f;
                OpacityScale = 1.0f;
                DistortionStrength = 0f;
                SoftParticles = true;
                break;
            case VfxMaterialPresetKind.Smoke:
                BlendMode = VfxBlendMode.Translucent;
                IsUnlit = false;
                EmissiveIntensity = 0.65f;
                OpacityScale = 0.85f;
                DistortionStrength = 0f;
                SoftParticles = true;
                SoftParticleDepthBias = 32f;
                break;
            case VfxMaterialPresetKind.Fire:
                BlendMode = VfxBlendMode.Additive;
                IsUnlit = true;
                EmissiveIntensity = 2.6f;
                OpacityScale = 1.0f;
                DistortionStrength = 0.08f;
                SoftParticles = true;
                break;
            case VfxMaterialPresetKind.Water:
                BlendMode = VfxBlendMode.Translucent;
                IsUnlit = false;
                EmissiveIntensity = 0.9f;
                OpacityScale = 0.7f;
                DistortionStrength = 0.15f;
                SoftParticles = true;
                break;
            case VfxMaterialPresetKind.HeatDistortion:
                BlendMode = VfxBlendMode.Translucent;
                IsUnlit = true;
                EmissiveIntensity = 0.15f;
                OpacityScale = 0.25f;
                DistortionStrength = 0.65f;
                SoftParticles = true;
                break;
            case VfxMaterialPresetKind.Hologram:
                BlendMode = VfxBlendMode.Additive;
                IsUnlit = true;
                EmissiveIntensity = 2.2f;
                OpacityScale = 0.85f;
                DistortionStrength = 0.05f;
                SoftParticles = false;
                break;
            case VfxMaterialPresetKind.Energy:
                BlendMode = VfxBlendMode.Additive;
                IsUnlit = true;
                EmissiveIntensity = 3.5f;
                OpacityScale = 1.0f;
                DistortionStrength = 0.12f;
                SoftParticles = true;
                break;
        }
    }

    public VfxMaterialAssignment Clone() => new()
    {
        SourceKind = SourceKind,
        PresetKind = PresetKind,
        BlendMode = BlendMode,
        IsUnlit = IsUnlit,
        TwoSided = TwoSided,
        EmissiveIntensity = EmissiveIntensity,
        OpacityScale = OpacityScale,
        DistortionStrength = DistortionStrength,
        OpacityMaskClipValue = OpacityMaskClipValue,
        SoftParticles = SoftParticles,
        SoftParticleDepthBias = SoftParticleDepthBias,
        MaterialName = MaterialName,
        ExistingMaterialPath = ExistingMaterialPath,
        ParentMaterialPath = ParentMaterialPath,
        DiffuseTextureId = DiffuseTextureId,
        MaterialTextureId = MaterialTextureId,
        SavedCopy = SavedCopy,
        OpacitySource = OpacitySource,
        NormalTextureId = NormalTextureId,
        DistortionTextureId = DistortionTextureId,
        ExistingDiffuseTexturePath = ExistingDiffuseTexturePath,
        ExistingNormalTexturePath = ExistingNormalTexturePath,
        Parameters = new ObservableCollection<VfxMaterialParameterEntry>(Parameters.Select(p => p.Clone()))
    };
}

public sealed class VfxEmitterDocument : NotifyPropertyChangedBase
{
    public Guid Id { get; set; } = Guid.NewGuid();

    // Metadata / list state
    private string name = "Emitter";
    private bool isEnabled = true;
    private bool isSolo;
    private bool isMuted;
    private string editorColorHex = "#FF4FA3FF";

    public string Name { get => name; set => SetProperty(ref name, string.IsNullOrWhiteSpace(value) ? "Emitter" : value.Trim()); }
    public bool IsEnabled { get => isEnabled; set => SetProperty(ref isEnabled, value); }
    public bool IsSolo { get => isSolo; set => SetProperty(ref isSolo, value); }
    public bool IsMuted { get => isMuted; set => SetProperty(ref isMuted, value); }
    public string EditorColorHex { get => editorColorHex; set => SetProperty(ref editorColorHex, value ?? "#FF4FA3FF"); }

    // --- Emission ---
    public VfxFloatProperty SpawnRate { get; set; } = new(20f);
    private float spawnRateScale = 1f;
    public float SpawnRateScale { get => spawnRateScale; set => SetProperty(ref spawnRateScale, Math.Max(0f, value)); }
    public ObservableCollection<VfxBurstEvent> Bursts { get; set; } = [];
    private VfxBurstMethod burstMethod = VfxBurstMethod.Instant;
    public VfxBurstMethod BurstMethod { get => burstMethod; set => SetProperty(ref burstMethod, value); }
    private float delay;
    private float delayLow;
    private bool useDelayRange;
    private bool delayFirstLoopOnly;
    private float duration = 2f;
    private float durationLow = 2f;
    private bool useDurationRange;
    private int loops;
    private int maxParticles = 500;
    private int maxDrawCount = 500;
    private bool useMaxDrawCount = true;

    public float Delay { get => delay; set => SetProperty(ref delay, Math.Max(0f, value)); }
    public float DelayLow { get => delayLow; set => SetProperty(ref delayLow, Math.Max(0f, value)); }
    public bool UseDelayRange { get => useDelayRange; set => SetProperty(ref useDelayRange, value); }
    public bool DelayFirstLoopOnly { get => delayFirstLoopOnly; set => SetProperty(ref delayFirstLoopOnly, value); }
    public float Duration { get => duration; set => SetProperty(ref duration, Math.Max(0.05f, value)); }
    public float DurationLow { get => durationLow; set => SetProperty(ref durationLow, Math.Max(0.05f, value)); }
    public bool UseDurationRange { get => useDurationRange; set => SetProperty(ref useDurationRange, value); }
    public int Loops
    {
        get => loops;
        set
        {
            if (SetProperty(ref loops, Math.Max(0, value)))
            {
                OnPropertyChanged(nameof(InfiniteLooping));
            }
        }
    }

    [JsonIgnore]
    public bool InfiniteLooping
    {
        get => Loops == 0;
        set
        {
            Loops = value ? 0 : Math.Max(1, Loops == 0 ? 1 : Loops);
            OnPropertyChanged();
        }
    }

    public int MaxParticles { get => maxParticles; set => SetProperty(ref maxParticles, Math.Clamp(value, 1, 16384)); }
    public int MaxDrawCount { get => maxDrawCount; set => SetProperty(ref maxDrawCount, Math.Clamp(value, 1, 16384)); }
    public bool UseMaxDrawCount { get => useMaxDrawCount; set => SetProperty(ref useMaxDrawCount, value); }

    // --- Spawn Shape ---
    private VfxSpawnShapeType spawnShape = VfxSpawnShapeType.Point;
    private float shapeOffsetX;
    private float shapeOffsetY;
    private float shapeOffsetZ;
    private float shapeDimensionX = 40f;
    private float shapeDimensionY = 40f;
    private float shapeDimensionZ = 40f;
    private float shapeRadius = 25f;
    private float shapeInnerRadius = 15f;
    private float shapeHeight = 40f;
    private float coneAngleDegrees = 30f;
    private VfxCylinderHeightAxis cylinderAxis = VfxCylinderHeightAxis.Z;
    private bool surfaceOnly;
    private bool shapeVelocity;
    private float shapeVelocityScale = 1f;
    private string meshSurfaceAssetPath;

    public VfxSpawnShapeType SpawnShape { get => spawnShape; set => SetProperty(ref spawnShape, value); }
    public float ShapeOffsetX { get => shapeOffsetX; set => SetProperty(ref shapeOffsetX, value); }
    public float ShapeOffsetY { get => shapeOffsetY; set => SetProperty(ref shapeOffsetY, value); }
    public float ShapeOffsetZ { get => shapeOffsetZ; set => SetProperty(ref shapeOffsetZ, value); }
    public float ShapeDimensionX { get => shapeDimensionX; set => SetProperty(ref shapeDimensionX, Math.Max(0f, value)); }
    public float ShapeDimensionY { get => shapeDimensionY; set => SetProperty(ref shapeDimensionY, Math.Max(0f, value)); }
    public float ShapeDimensionZ { get => shapeDimensionZ; set => SetProperty(ref shapeDimensionZ, Math.Max(0f, value)); }
    public float ShapeRadius { get => shapeRadius; set => SetProperty(ref shapeRadius, Math.Max(0f, value)); }
    public float ShapeInnerRadius { get => shapeInnerRadius; set => SetProperty(ref shapeInnerRadius, Math.Max(0f, value)); }
    public float ShapeHeight { get => shapeHeight; set => SetProperty(ref shapeHeight, Math.Max(0f, value)); }
    public float ConeAngleDegrees { get => coneAngleDegrees; set => SetProperty(ref coneAngleDegrees, Math.Clamp(value, 1f, 89f)); }
    public VfxCylinderHeightAxis CylinderAxis { get => cylinderAxis; set => SetProperty(ref cylinderAxis, value); }
    public bool SurfaceOnly
    {
        get => surfaceOnly;
        set
        {
            if (SetProperty(ref surfaceOnly, value)) OnPropertyChanged(nameof(VolumeEmission));
        }
    }
    [JsonIgnore]
    public bool VolumeEmission { get => !SurfaceOnly; set => SurfaceOnly = !value; }
    public bool ShapeVelocity { get => shapeVelocity; set => SetProperty(ref shapeVelocity, value); }
    public float ShapeVelocityScale { get => shapeVelocityScale; set => SetProperty(ref shapeVelocityScale, value); }
    public string MeshSurfaceAssetPath { get => meshSurfaceAssetPath; set => SetProperty(ref meshSurfaceAssetPath, value); }

    [JsonIgnore]
    public Vector3 ShapeOffset
    {
        get => new(ShapeOffsetX, ShapeOffsetY, ShapeOffsetZ);
        set { ShapeOffsetX = value.X; ShapeOffsetY = value.Y; ShapeOffsetZ = value.Z; }
    }

    [JsonIgnore]
    public Vector3 ShapeDimensions
    {
        get => new(ShapeDimensionX, ShapeDimensionY, ShapeDimensionZ);
        set { ShapeDimensionX = value.X; ShapeDimensionY = value.Y; ShapeDimensionZ = value.Z; }
    }

    // --- Lifetime ---
    public VfxFloatProperty Lifetime { get; set; } = new(1.0f, 1.8f);

    // --- Movement ---
    public VfxVectorProperty InitialVelocity { get; set; } = new(new Vector3(-15f, -15f, 35f), new Vector3(15f, 15f, 75f));
    public VfxVectorProperty VelocityOverLife { get; set; } = new(Vector3.One);
    public VfxVectorProperty Acceleration { get; set; } = new(Vector3.Zero);
    public VfxVectorProperty AccelerationOverLife { get; set; } = new(Vector3.Zero);

    private float gravity;
    private float drag;
    private float windX;
    private float windY;
    private float windZ;
    private float turbulenceStrength;
    private float turbulenceFrequency = 1.5f;
    private float orbitRadius;
    private float orbitSpeed;
    private float radialSpeed;
    private float radialSpeedVariation;
    private bool useLocalSpace;
    private float velocityRandomization;

    public float Gravity { get => gravity; set => SetProperty(ref gravity, value); }
    public float Drag { get => drag; set => SetProperty(ref drag, Math.Clamp(value, 0f, 20f)); }
    public float WindX { get => windX; set => SetProperty(ref windX, value); }
    public float WindY { get => windY; set => SetProperty(ref windY, value); }
    public float WindZ { get => windZ; set => SetProperty(ref windZ, value); }
    public float TurbulenceStrength { get => turbulenceStrength; set => SetProperty(ref turbulenceStrength, Math.Max(0f, value)); }
    public float TurbulenceFrequency { get => turbulenceFrequency; set => SetProperty(ref turbulenceFrequency, Math.Clamp(value, 0.1f, 20f)); }
    public float OrbitRadius { get => orbitRadius; set => SetProperty(ref orbitRadius, Math.Max(0f, value)); }
    public float OrbitSpeed { get => orbitSpeed; set => SetProperty(ref orbitSpeed, value); }
    public float RadialSpeed { get => radialSpeed; set => SetProperty(ref radialSpeed, value); }
    /// <summary>How much faster or slower than <see cref="RadialSpeed"/> a particle can be</summary>
    public float RadialSpeedVariation { get => radialSpeedVariation; set => SetProperty(ref radialSpeedVariation, Math.Max(0f, value)); }
    public bool UseLocalSpace { get => useLocalSpace; set => SetProperty(ref useLocalSpace, value); }
    public float VelocityRandomization { get => velocityRandomization; set => SetProperty(ref velocityRandomization, Math.Max(0f, value)); }

    [JsonIgnore]
    public Vector3 Wind
    {
        get => new(WindX, WindY, WindZ);
        set { WindX = value.X; WindY = value.Y; WindZ = value.Z; }
    }

    // --- Appearance ---
    public VfxVectorProperty InitialSize { get; set; } = new(new Vector3(16f, 16f, 16f), new Vector3(26f, 26f, 26f));
    public VfxVectorProperty SizeOverLife { get; set; } = VfxVectorProperty.FromUniformCurve(
        new VfxCurveKeyframe(0f, 0.6f, VfxCurveInterpMode.Smooth),
        new VfxCurveKeyframe(0.5f, 1.0f, VfxCurveInterpMode.Smooth),
        new VfxCurveKeyframe(1f, 1.2f, VfxCurveInterpMode.Linear));
    public VfxColorProperty InitialColor { get; set; } = new(1f, 1f, 1f, 1f);
    public VfxColorProperty ColorOverLife { get; set; } = new(1f, 1f, 1f, 1f);
    /// <summary>The color over life is used instead of the initial color, because another module, which is kept as it is, scales it</summary>
    public bool ColorOverLifeReplacesColor { get; set; }
    public VfxFloatProperty OpacityOverLife { get; set; } = VfxFloatProperty.FromCurve(
        new VfxCurveKeyframe(0f, 0f, VfxCurveInterpMode.Smooth),
        new VfxCurveKeyframe(0.15f, 1f, VfxCurveInterpMode.Linear),
        new VfxCurveKeyframe(0.75f, 0.85f, VfxCurveInterpMode.Smooth),
        new VfxCurveKeyframe(1f, 0f, VfxCurveInterpMode.Linear));
    public VfxFloatProperty InitialRotation { get; set; } = new(0f, 1f);
    public VfxFloatProperty RotationSpeed { get; set; } = new(-0.15f, 0.15f);
    public VfxFloatProperty RotationOverLife { get; set; } = new(0f);
    public VfxFloatProperty EmissiveOverLife { get; set; } = new(1f);

    private float sizeRandomization;
    private float colorVariation;
    private float opacity = 1f;
    private float emissiveIntensity = 1f;

    public float SizeRandomization { get => sizeRandomization; set => SetProperty(ref sizeRandomization, Math.Clamp(value, 0f, 1f)); }
    public float ColorVariation { get => colorVariation; set => SetProperty(ref colorVariation, Math.Clamp(value, 0f, 1f)); }
    public float Opacity { get => opacity; set => SetProperty(ref opacity, Math.Clamp(value, 0f, 1f)); }
    public float EmissiveIntensity { get => emissiveIntensity; set => SetProperty(ref emissiveIntensity, Math.Max(0f, value)); }

    // --- Rendering ---
    private VfxCreatorRenderMode renderMode = VfxCreatorRenderMode.CameraFacingSprite;
    private VfxScreenAlignment screenAlignment = VfxScreenAlignment.Square;
    private VfxAxisLock axisLock = VfxAxisLock.None;
    private VfxSortMode sortMode = VfxSortMode.ViewProjectionDepth;
    private int subImagesHorizontal = 1;
    private int subImagesVertical = 1;
    private VfxSubUVInterpolation subUVInterpolation = VfxSubUVInterpolation.None;
    private float subUVFrameRate;
    private bool subImagesOverLife = true;
    private string meshAssetPath;
    private float beamTargetX = 160f;
    private float beamTargetY;
    private float beamTargetZ;
    private int beamInterpolationPoints = 12;
    private float beamNoiseStrength = 10f;
    private float ribbonTilingDistance = 50f;
    private int trailMaxCount = 64;
    private bool disableDepthTest;

    public VfxCreatorRenderMode RenderMode { get => renderMode; set => SetProperty(ref renderMode, value); }
    public VfxScreenAlignment ScreenAlignment { get => screenAlignment; set => SetProperty(ref screenAlignment, value); }
    public VfxAxisLock AxisLock { get => axisLock; set => SetProperty(ref axisLock, value); }
    public VfxSortMode SortMode { get => sortMode; set => SetProperty(ref sortMode, value); }
    public int SubImagesHorizontal { get => subImagesHorizontal; set => SetProperty(ref subImagesHorizontal, Math.Clamp(value, 1, 16)); }
    public int SubImagesVertical { get => subImagesVertical; set => SetProperty(ref subImagesVertical, Math.Clamp(value, 1, 16)); }
    public VfxSubUVInterpolation SubUVInterpolation { get => subUVInterpolation; set => SetProperty(ref subUVInterpolation, value); }
    public float SubUVFrameRate { get => subUVFrameRate; set => SetProperty(ref subUVFrameRate, Math.Max(0f, value)); }
    /// <summary>Without a frame rate, a particle shows each sub-image once in its life. An existing effect can leave that out.</summary>
    public bool SubImagesOverLife { get => subImagesOverLife; set => SetProperty(ref subImagesOverLife, value); }
    public string MeshAssetPath { get => meshAssetPath; set => SetProperty(ref meshAssetPath, value); }
    /// <summary>For mesh particles: the shape to generate if <see cref="MeshAssetPath"/> is blank, and how the mesh is reshaped.</summary>
    public VfxMeshShapeSettings MeshShape { get; set; } = new();
    [JsonIgnore]
    public VfxSavedCopy MeshSavedCopy { get; set; }
    /// <summary>For mesh particles: the starting angle around X, Y and Z, in turns.</summary>
    public VfxVectorProperty MeshRotation { get; set; } = new(Vector3.Zero);
    /// <summary>For mesh particles: turns per second around X, Y and Z.</summary>
    public VfxVectorProperty MeshRotationRate { get; set; } = new(Vector3.Zero);
    public float BeamTargetX { get => beamTargetX; set => WritesBeamTarget |= SetProperty(ref beamTargetX, value); }
    public float BeamTargetY { get => beamTargetY; set => WritesBeamTarget |= SetProperty(ref beamTargetY, value); }
    public float BeamTargetZ { get => beamTargetZ; set => WritesBeamTarget |= SetProperty(ref beamTargetZ, value); }
    /// <summary>False while an effect from a package has no beam target that <see cref="BeamTargetOffset"/> describes, and that hasn't been edited.</summary>
    public bool WritesBeamTarget { get; set; } = true;
    public int BeamInterpolationPoints { get => beamInterpolationPoints; set => SetProperty(ref beamInterpolationPoints, Math.Clamp(value, 2, 64)); }
    public float BeamNoiseStrength { get => beamNoiseStrength; set => SetProperty(ref beamNoiseStrength, Math.Max(0f, value)); }
    public float RibbonTilingDistance { get => ribbonTilingDistance; set => SetProperty(ref ribbonTilingDistance, Math.Max(1f, value)); }
    public int TrailMaxCount { get => trailMaxCount; set => SetProperty(ref trailMaxCount, Math.Clamp(value, 4, 512)); }
    public bool DisableDepthTest { get => disableDepthTest; set => SetProperty(ref disableDepthTest, value); }

    [JsonIgnore]
    public Vector3 BeamTargetOffset
    {
        get => new(BeamTargetX, BeamTargetY, BeamTargetZ);
        set { BeamTargetX = value.X; BeamTargetY = value.Y; BeamTargetZ = value.Z; }
    }

    // --- Collision ---
    private bool collisionEnabled;
    private float bounce = 0.45f;
    private float friction = 0.2f;
    private float dampingX = 0.75f;
    private float dampingY = 0.75f;
    private float dampingZ = 0.45f;
    private int maxCollisions = 3;
    private bool killOnCollision;
    private bool stopOnCollision;
    private float collisionDelay;

    public bool CollisionEnabled { get => collisionEnabled; set => SetProperty(ref collisionEnabled, value); }
    public float Bounce { get => bounce; set => SetProperty(ref bounce, Math.Clamp(value, 0f, 1.5f)); }
    public float Friction { get => friction; set => SetProperty(ref friction, Math.Clamp(value, 0f, 1f)); }
    public float DampingX { get => dampingX; set => SetProperty(ref dampingX, Math.Clamp(value, 0f, 2f)); }
    public float DampingY { get => dampingY; set => SetProperty(ref dampingY, Math.Clamp(value, 0f, 2f)); }
    public float DampingZ { get => dampingZ; set => SetProperty(ref dampingZ, Math.Clamp(value, 0f, 2f)); }
    public int MaxCollisions { get => maxCollisions; set => SetProperty(ref maxCollisions, Math.Clamp(value, 1, 100)); }
    public bool KillOnCollision
    {
        get => killOnCollision;
        set
        {
            if (SetProperty(ref killOnCollision, value) && value) StopOnCollision = false;
        }
    }
    public bool StopOnCollision
    {
        get => stopOnCollision;
        set
        {
            if (SetProperty(ref stopOnCollision, value) && value) KillOnCollision = false;
        }
    }
    public float CollisionDelay { get => collisionDelay; set => SetProperty(ref collisionDelay, Math.Max(0f, value)); }

    // --- Advanced ---
    private int lodLevel;
    private int randomSeed = 1337;
    private bool useRandomSeed;
    private bool killOnDeactivate;
    private bool killOnCompleted;
    private bool autoActivate = true;

    public int LodLevel { get => lodLevel; set => SetProperty(ref lodLevel, Math.Clamp(value, 0, 4)); }
    public int RandomSeed { get => randomSeed; set => SetProperty(ref randomSeed, value); }
    public bool UseRandomSeed { get => useRandomSeed; set => SetProperty(ref useRandomSeed, value); }
    public bool KillOnDeactivate { get => killOnDeactivate; set => SetProperty(ref killOnDeactivate, value); }
    public bool KillOnCompleted { get => killOnCompleted; set => SetProperty(ref killOnCompleted, value); }
    public bool AutoActivate { get => autoActivate; set => SetProperty(ref autoActivate, value); }

    // --- Material ---
    public VfxMaterialAssignment Material { get; set; } = new();

    // --- Round-trip preservation when editing existing ParticleSystems ---
    public int? OriginalEmitterUIndex { get; set; }
    public int? OriginalLodUIndex { get; set; }
    public List<int> PreservedModuleUIndexes { get; set; } = [];
    public List<string> PreservedModuleSummaries { get; set; } = [];
    /// <summary>The emitter's material, if its mesh is drawn with the mesh's own materials instead. Choosing another material shows that.</summary>
    public string UnusedMaterialPath { get; set; }

    [JsonIgnore]
    public bool HasPreservedModules => PreservedModuleUIndexes.Count > 0;

    [JsonIgnore]
    public string PreservedModulesDisplay => PreservedModuleSummaries.Count == 0
        ? null
        : $"Preserved modules ({PreservedModuleSummaries.Count}): {string.Join(", ", PreservedModuleSummaries)}";

    public VfxEmitterDocument Clone(bool newId = false)
    {
        return new VfxEmitterDocument
        {
            Id = newId ? Guid.NewGuid() : Id,
            Name = Name,
            IsEnabled = IsEnabled,
            IsSolo = IsSolo,
            IsMuted = IsMuted,
            EditorColorHex = EditorColorHex,
            SpawnRate = SpawnRate.Clone(),
            SpawnRateScale = SpawnRateScale,
            Bursts = new ObservableCollection<VfxBurstEvent>(Bursts.Select(b => b.Clone())),
            BurstMethod = BurstMethod,
            Delay = Delay,
            DelayLow = DelayLow,
            UseDelayRange = UseDelayRange,
            DelayFirstLoopOnly = DelayFirstLoopOnly,
            Duration = Duration,
            DurationLow = DurationLow,
            UseDurationRange = UseDurationRange,
            Loops = Loops,
            MaxParticles = MaxParticles,
            MaxDrawCount = MaxDrawCount,
            UseMaxDrawCount = UseMaxDrawCount,
            SpawnShape = SpawnShape,
            ShapeOffsetX = ShapeOffsetX,
            ShapeOffsetY = ShapeOffsetY,
            ShapeOffsetZ = ShapeOffsetZ,
            ShapeDimensionX = ShapeDimensionX,
            ShapeDimensionY = ShapeDimensionY,
            ShapeDimensionZ = ShapeDimensionZ,
            ShapeRadius = ShapeRadius,
            ShapeInnerRadius = ShapeInnerRadius,
            ShapeHeight = ShapeHeight,
            ConeAngleDegrees = ConeAngleDegrees,
            CylinderAxis = CylinderAxis,
            SurfaceOnly = SurfaceOnly,
            ShapeVelocity = ShapeVelocity,
            ShapeVelocityScale = ShapeVelocityScale,
            MeshSurfaceAssetPath = MeshSurfaceAssetPath,
            Lifetime = Lifetime.Clone(),
            InitialVelocity = InitialVelocity.Clone(),
            VelocityOverLife = VelocityOverLife.Clone(),
            Acceleration = Acceleration.Clone(),
            AccelerationOverLife = AccelerationOverLife.Clone(),
            Gravity = Gravity,
            Drag = Drag,
            WindX = WindX,
            WindY = WindY,
            WindZ = WindZ,
            TurbulenceStrength = TurbulenceStrength,
            TurbulenceFrequency = TurbulenceFrequency,
            OrbitRadius = OrbitRadius,
            OrbitSpeed = OrbitSpeed,
            RadialSpeed = RadialSpeed,
            RadialSpeedVariation = RadialSpeedVariation,
            UseLocalSpace = UseLocalSpace,
            VelocityRandomization = VelocityRandomization,
            InitialSize = InitialSize.Clone(),
            SizeOverLife = SizeOverLife.Clone(),
            InitialColor = InitialColor.Clone(),
            ColorOverLife = ColorOverLife.Clone(),
            ColorOverLifeReplacesColor = ColorOverLifeReplacesColor,
            OpacityOverLife = OpacityOverLife.Clone(),
            InitialRotation = InitialRotation.Clone(),
            RotationSpeed = RotationSpeed.Clone(),
            RotationOverLife = RotationOverLife.Clone(),
            EmissiveOverLife = EmissiveOverLife.Clone(),
            SizeRandomization = SizeRandomization,
            ColorVariation = ColorVariation,
            Opacity = Opacity,
            EmissiveIntensity = EmissiveIntensity,
            RenderMode = RenderMode,
            ScreenAlignment = ScreenAlignment,
            AxisLock = AxisLock,
            SortMode = SortMode,
            SubImagesHorizontal = SubImagesHorizontal,
            SubImagesVertical = SubImagesVertical,
            SubUVInterpolation = SubUVInterpolation,
            SubUVFrameRate = SubUVFrameRate,
            SubImagesOverLife = SubImagesOverLife,
            MeshAssetPath = MeshAssetPath,
            MeshShape = MeshShape.Clone(),
            MeshSavedCopy = newId ? null : MeshSavedCopy,
            MeshRotation = MeshRotation.Clone(),
            MeshRotationRate = MeshRotationRate.Clone(),
            BeamTargetX = BeamTargetX,
            BeamTargetY = BeamTargetY,
            BeamTargetZ = BeamTargetZ,
            BeamInterpolationPoints = BeamInterpolationPoints,
            BeamNoiseStrength = BeamNoiseStrength,
            RibbonTilingDistance = RibbonTilingDistance,
            TrailMaxCount = TrailMaxCount,
            DisableDepthTest = DisableDepthTest,
            CollisionEnabled = CollisionEnabled,
            Bounce = Bounce,
            Friction = Friction,
            DampingX = DampingX,
            DampingY = DampingY,
            DampingZ = DampingZ,
            MaxCollisions = MaxCollisions,
            KillOnCollision = KillOnCollision,
            StopOnCollision = StopOnCollision,
            CollisionDelay = CollisionDelay,
            LodLevel = LodLevel,
            RandomSeed = RandomSeed,
            UseRandomSeed = UseRandomSeed,
            KillOnDeactivate = KillOnDeactivate,
            KillOnCompleted = KillOnCompleted,
            AutoActivate = AutoActivate,
            Material = Material.Clone(),
            WritesBeamTarget = newId || WritesBeamTarget,
            UnusedMaterialPath = newId ? null : UnusedMaterialPath,
            OriginalEmitterUIndex = newId ? null : OriginalEmitterUIndex,
            OriginalLodUIndex = newId ? null : OriginalLodUIndex,
            PreservedModuleUIndexes = newId ? [] : [.. PreservedModuleUIndexes],
            PreservedModuleSummaries = newId ? [] : [.. PreservedModuleSummaries]
        };
    }
}
