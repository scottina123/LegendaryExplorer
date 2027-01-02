using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.Models;

/// <summary>
/// High-level preset macro controls. Adjusting these scales or tints the underlying emitter properties
/// while preserving the ability to edit every emitter property directly afterwards.
/// </summary>
public sealed class VfxMacroControls : NotifyPropertyChangedBase
{
    private float intensity = 1f;
    private float size = 1f;
    private float density = 1f;
    private float speed = 1f;
    private float tintR = 1f;
    private float tintG = 1f;
    private float tintB = 1f;
    private float windX;
    private float windY;
    private float windZ;
    private float durationScale = 1f;

    public float Intensity { get => intensity; set => SetProperty(ref intensity, Math.Clamp(value, 0.1f, 4f)); }
    public float Size { get => size; set => SetProperty(ref size, Math.Clamp(value, 0.1f, 4f)); }
    public float Density { get => density; set => SetProperty(ref density, Math.Clamp(value, 0.1f, 4f)); }
    public float Speed { get => speed; set => SetProperty(ref speed, Math.Clamp(value, 0.1f, 4f)); }
    public float TintR { get => tintR; set { if (SetProperty(ref tintR, Math.Clamp(value, 0f, 2f))) OnPropertyChanged(nameof(TintColor)); } }
    public float TintG { get => tintG; set { if (SetProperty(ref tintG, Math.Clamp(value, 0f, 2f))) OnPropertyChanged(nameof(TintColor)); } }
    public float TintB { get => tintB; set { if (SetProperty(ref tintB, Math.Clamp(value, 0f, 2f))) OnPropertyChanged(nameof(TintColor)); } }
    public float WindX { get => windX; set => SetProperty(ref windX, value); }
    public float WindY { get => windY; set => SetProperty(ref windY, value); }
    public float WindZ { get => windZ; set => SetProperty(ref windZ, value); }
    public float DurationScale { get => durationScale; set => SetProperty(ref durationScale, Math.Clamp(value, 0.1f, 4f)); }

    [JsonIgnore]
    public System.Windows.Media.Color TintColor
    {
        get => System.Windows.Media.Color.FromRgb(
            (byte)Math.Clamp(TintR * 255f, 0f, 255f),
            (byte)Math.Clamp(TintG * 255f, 0f, 255f),
            (byte)Math.Clamp(TintB * 255f, 0f, 255f));
        set
        {
            TintR = value.R / 255f;
            TintG = value.G / 255f;
            TintB = value.B / 255f;
            OnPropertyChanged();
        }
    }

    public void Reset()
    {
        Intensity = 1f;
        Size = 1f;
        Density = 1f;
        Speed = 1f;
        TintR = 1f;
        TintG = 1f;
        TintB = 1f;
        WindX = 0f;
        WindY = 0f;
        WindZ = 0f;
        DurationScale = 1f;
    }

    public VfxMacroControls Clone() => new()
    {
        Intensity = Intensity,
        Size = Size,
        Density = Density,
        Speed = Speed,
        TintR = TintR,
        TintG = TintG,
        TintB = TintB,
        WindX = WindX,
        WindY = WindY,
        WindZ = WindZ,
        DurationScale = DurationScale
    };
}

public sealed class VfxPreviewSettings : NotifyPropertyChangedBase
{
    private float playbackSpeed = 1f;
    private bool isLooping = true;
    private bool isOrthographic;
    private bool showGrid = true;
    private bool showGroundPlane = true;
    private bool showBounds = true;
    private bool showOrigin = true;
    private bool showSpawnShape = true;
    private bool showWindVector = true;
    private bool showCollisionPlane;
    private bool enablePreviewLighting = true;
    private float lightingIntensity = 1.15f;
    private VfxPreviewShadingMode shadingMode = VfxPreviewShadingMode.Unlit;
    private string backgroundColorHex = "#FF1C1F26";
    private string referenceMeshPath;
    private string attachmentSocketName;

    public float PlaybackSpeed { get => playbackSpeed; set => SetProperty(ref playbackSpeed, Math.Clamp(value, 0.05f, 4f)); }
    public bool IsLooping { get => isLooping; set => SetProperty(ref isLooping, value); }
    public bool IsOrthographic { get => isOrthographic; set => SetProperty(ref isOrthographic, value); }
    public bool ShowGrid { get => showGrid; set => SetProperty(ref showGrid, value); }
    public bool ShowGroundPlane { get => showGroundPlane; set => SetProperty(ref showGroundPlane, value); }
    public bool ShowBounds { get => showBounds; set => SetProperty(ref showBounds, value); }
    public bool ShowOrigin { get => showOrigin; set => SetProperty(ref showOrigin, value); }
    public bool ShowSpawnShape { get => showSpawnShape; set => SetProperty(ref showSpawnShape, value); }
    public bool ShowWindVector { get => showWindVector; set => SetProperty(ref showWindVector, value); }
    public bool ShowCollisionPlane { get => showCollisionPlane; set => SetProperty(ref showCollisionPlane, value); }
    public bool EnablePreviewLighting { get => enablePreviewLighting; set => SetProperty(ref enablePreviewLighting, value); }
    public float LightingIntensity { get => lightingIntensity; set => SetProperty(ref lightingIntensity, Math.Clamp(value, 0f, 3f)); }
    public VfxPreviewShadingMode ShadingMode { get => shadingMode; set => SetProperty(ref shadingMode, value); }
    public string BackgroundColorHex { get => backgroundColorHex; set => SetProperty(ref backgroundColorHex, value ?? "#FF1C1F26"); }
    public string ReferenceMeshPath { get => referenceMeshPath; set => SetProperty(ref referenceMeshPath, value); }
    public string AttachmentSocketName { get => attachmentSocketName; set => SetProperty(ref attachmentSocketName, value); }

    public VfxPreviewSettings Clone() => new()
    {
        PlaybackSpeed = PlaybackSpeed,
        IsLooping = IsLooping,
        IsOrthographic = IsOrthographic,
        ShowGrid = ShowGrid,
        ShowGroundPlane = ShowGroundPlane,
        ShowBounds = ShowBounds,
        ShowOrigin = ShowOrigin,
        ShowSpawnShape = ShowSpawnShape,
        ShowWindVector = ShowWindVector,
        ShowCollisionPlane = ShowCollisionPlane,
        EnablePreviewLighting = EnablePreviewLighting,
        LightingIntensity = LightingIntensity,
        ShadingMode = ShadingMode,
        BackgroundColorHex = BackgroundColorHex,
        ReferenceMeshPath = ReferenceMeshPath,
        AttachmentSocketName = AttachmentSocketName
    };
}

public sealed class VfxProjectDocument : NotifyPropertyChangedBase
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private string name = "FX_CustomVFX";
    private string destinationGroup = "VFX_Custom";
    private string texturesSubgroup = "Textures";
    private string materialsSubgroup = "Materials";
    private MEGame targetGame = MEGame.LE3;
    private float warmupTime;
    private float systemDelay;
    private float systemDelayLow;
    private bool useSystemDelayRange;
    private bool useFixedBounds = true;
    private float boundsMinX = -200f;
    private float boundsMinY = -200f;
    private float boundsMinZ = -50f;
    private float boundsMaxX = 200f;
    private float boundsMaxY = 200f;
    private float boundsMaxZ = 300f;
    private float maxDrawDistance;
    private float lodDistance = 2500f;
    private float updateTimeFps = 60f;
    private bool orientZAxisTowardCamera;
    private string sourcePresetName;

    public string Name { get => name; set => SetProperty(ref name, string.IsNullOrWhiteSpace(value) ? "FX_CustomVFX" : value.Trim()); }
    public string DestinationGroup { get => destinationGroup; set => SetProperty(ref destinationGroup, value?.Trim() ?? string.Empty); }
    public string TexturesSubgroup { get => texturesSubgroup; set => SetProperty(ref texturesSubgroup, value?.Trim() ?? "Textures"); }
    public string MaterialsSubgroup { get => materialsSubgroup; set => SetProperty(ref materialsSubgroup, value?.Trim() ?? "Materials"); }
    public MEGame TargetGame { get => targetGame; set => SetProperty(ref targetGame, value); }
    public float WarmupTime { get => warmupTime; set => SetProperty(ref warmupTime, Math.Clamp(value, 0f, 10f)); }
    public float SystemDelay { get => systemDelay; set => SetProperty(ref systemDelay, Math.Max(0f, value)); }
    public float SystemDelayLow { get => systemDelayLow; set => SetProperty(ref systemDelayLow, Math.Max(0f, value)); }
    public bool UseSystemDelayRange { get => useSystemDelayRange; set => SetProperty(ref useSystemDelayRange, value); }
    public bool UseFixedBounds { get => useFixedBounds; set => SetProperty(ref useFixedBounds, value); }
    public float BoundsMinX { get => boundsMinX; set => SetProperty(ref boundsMinX, value); }
    public float BoundsMinY { get => boundsMinY; set => SetProperty(ref boundsMinY, value); }
    public float BoundsMinZ { get => boundsMinZ; set => SetProperty(ref boundsMinZ, value); }
    public float BoundsMaxX { get => boundsMaxX; set => SetProperty(ref boundsMaxX, value); }
    public float BoundsMaxY { get => boundsMaxY; set => SetProperty(ref boundsMaxY, value); }
    public float BoundsMaxZ { get => boundsMaxZ; set => SetProperty(ref boundsMaxZ, value); }
    public float MaxDrawDistance { get => maxDrawDistance; set => SetProperty(ref maxDrawDistance, Math.Max(0f, value)); }
    public float LodDistance { get => lodDistance; set => SetProperty(ref lodDistance, Math.Max(0f, value)); }
    public float UpdateTimeFps { get => updateTimeFps; set => SetProperty(ref updateTimeFps, Math.Clamp(value, 15f, 120f)); }
    public bool OrientZAxisTowardCamera { get => orientZAxisTowardCamera; set => SetProperty(ref orientZAxisTowardCamera, value); }
    public string SourcePresetName { get => sourcePresetName; set => SetProperty(ref sourcePresetName, value); }

    /// <summary>When editing an existing ParticleSystem export in a package, records its UIndex.</summary>
    public int? EditingParticleSystemUIndex { get; set; }

    public VfxMacroControls MacroControls { get; set; } = new();
    public VfxPreviewSettings PreviewSettings { get; set; } = new();
    public ObservableCollection<VfxEmitterDocument> Emitters { get; set; } = [];
    public ObservableCollection<ProceduralTextureDocument> Textures { get; set; } = [];

    /// <summary>
    /// Applies a delta from <paramref name="previous"/> macro controls to <paramref name="current"/>
    /// directly onto all underlying emitter properties so macro sliders and manual editing stay completely unified.
    /// </summary>
    public void ApplyMacroDelta(VfxMacroControls previous, VfxMacroControls current)
    {
        if (previous is null || current is null) return;

        float intensityRatio = SafeRatio(current.Intensity, previous.Intensity);
        float sizeRatio = SafeRatio(current.Size, previous.Size);
        float densityRatio = SafeRatio(current.Density, previous.Density);
        float speedRatio = SafeRatio(current.Speed, previous.Speed);
        float durationRatio = SafeRatio(current.DurationScale, previous.DurationScale);
        float tintR = SafeRatio(current.TintR, previous.TintR);
        float tintG = SafeRatio(current.TintG, previous.TintG);
        float tintB = SafeRatio(current.TintB, previous.TintB);
        Vector3 windDelta = new(current.WindX - previous.WindX, current.WindY - previous.WindY, current.WindZ - previous.WindZ);

        foreach (VfxEmitterDocument emitter in Emitters)
        {
            if (MathF.Abs(intensityRatio - 1f) > 0.0001f)
            {
                emitter.EmissiveIntensity = Math.Clamp(emitter.EmissiveIntensity * intensityRatio, 0.05f, 20f);
                emitter.Material.EmissiveIntensity = Math.Clamp(emitter.Material.EmissiveIntensity * intensityRatio, 0.05f, 20f);
            }

            if (MathF.Abs(sizeRatio - 1f) > 0.0001f)
            {
                emitter.InitialSize.ScaleValues(sizeRatio);
                emitter.ShapeRadius *= sizeRatio;
                emitter.ShapeInnerRadius *= sizeRatio;
                emitter.ShapeHeight *= sizeRatio;
                emitter.ShapeDimensionX *= sizeRatio;
                emitter.ShapeDimensionY *= sizeRatio;
                emitter.ShapeDimensionZ *= sizeRatio;
            }

            if (MathF.Abs(densityRatio - 1f) > 0.0001f)
            {
                emitter.SpawnRate.ScaleValues(densityRatio);
                foreach (var burst in emitter.Bursts)
                {
                    burst.Count = Math.Max(1, (int)MathF.Round(burst.Count * densityRatio));
                    if (burst.CountLow >= 0)
                    {
                        burst.CountLow = Math.Max(0, (int)MathF.Round(burst.CountLow * densityRatio));
                    }
                }
            }

            if (MathF.Abs(speedRatio - 1f) > 0.0001f)
            {
                emitter.InitialVelocity.ScaleValues(speedRatio);
                emitter.RadialSpeed *= speedRatio;
                emitter.OrbitSpeed *= speedRatio;
                emitter.Gravity *= speedRatio;
            }

            if (MathF.Abs(durationRatio - 1f) > 0.0001f)
            {
                emitter.Duration = Math.Max(0.05f, emitter.Duration * durationRatio);
                emitter.DurationLow = Math.Max(0.05f, emitter.DurationLow * durationRatio);
                emitter.Lifetime.ScaleValues(durationRatio);
            }

            if (MathF.Abs(tintR - 1f) > 0.0001f || MathF.Abs(tintG - 1f) > 0.0001f || MathF.Abs(tintB - 1f) > 0.0001f)
            {
                ScaleColor(emitter.InitialColor, tintR, tintG, tintB);
            }

            if (windDelta.LengthSquared() > 0.0001f)
            {
                emitter.WindX += windDelta.X;
                emitter.WindY += windDelta.Y;
                emitter.WindZ += windDelta.Z;
            }
        }
    }

    private static float SafeRatio(float current, float previous)
        => MathF.Abs(previous) < 0.001f ? 1f : current / previous;

    private static void ScaleColor(VfxColorProperty color, float r, float g, float b)
    {
        color.R = Math.Clamp(color.R * r, 0f, 4f);
        color.G = Math.Clamp(color.G * g, 0f, 4f);
        color.B = Math.Clamp(color.B * b, 0f, 4f);
        color.MinR = Math.Clamp(color.MinR * r, 0f, 4f);
        color.MinG = Math.Clamp(color.MinG * g, 0f, 4f);
        color.MinB = Math.Clamp(color.MinB * b, 0f, 4f);
        color.MaxR = Math.Clamp(color.MaxR * r, 0f, 4f);
        color.MaxG = Math.Clamp(color.MaxG * g, 0f, 4f);
        color.MaxB = Math.Clamp(color.MaxB * b, 0f, 4f);
        foreach (var kf in color.Curve)
        {
            kf.R = Math.Clamp(kf.R * r, 0f, 4f);
            kf.G = Math.Clamp(kf.G * g, 0f, 4f);
            kf.B = Math.Clamp(kf.B * b, 0f, 4f);
        }
    }

    public ProceduralTextureDocument FindTexture(Guid? id)
        => id is { } guid ? Textures.FirstOrDefault(t => t.Id == guid) : null;

    /// <summary>
    /// Whether an emitter's texture isn't the one in its existing material: then it's drawn with a copy of the material. That includes an edited
    /// texture that saving would write over the material's, because nothing is written until then.
    /// </summary>
    internal bool ShowsAnotherTexture(VfxMaterialAssignment mat)
        => mat.MaterialTextureId is { } own && FindTexture(mat.DiffuseTextureId) is { } texture
           && (texture.Id != own || texture.SourceMode != TextureSourceMode.ExistingPackageTexture || !texture.Variation.IsNone);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static VfxProjectDocument FromJson(string json)
        => JsonSerializer.Deserialize<VfxProjectDocument>(json, JsonOptions)
           ?? throw new InvalidDataException("Invalid VFX project JSON.");

    public VfxProjectDocument Clone()
    {
        return new VfxProjectDocument
        {
            Name = Name,
            DestinationGroup = DestinationGroup,
            TexturesSubgroup = TexturesSubgroup,
            MaterialsSubgroup = MaterialsSubgroup,
            TargetGame = TargetGame,
            WarmupTime = WarmupTime,
            SystemDelay = SystemDelay,
            SystemDelayLow = SystemDelayLow,
            UseSystemDelayRange = UseSystemDelayRange,
            UseFixedBounds = UseFixedBounds,
            BoundsMinX = BoundsMinX,
            BoundsMinY = BoundsMinY,
            BoundsMinZ = BoundsMinZ,
            BoundsMaxX = BoundsMaxX,
            BoundsMaxY = BoundsMaxY,
            BoundsMaxZ = BoundsMaxZ,
            MaxDrawDistance = MaxDrawDistance,
            LodDistance = LodDistance,
            UpdateTimeFps = UpdateTimeFps,
            OrientZAxisTowardCamera = OrientZAxisTowardCamera,
            SourcePresetName = SourcePresetName,
            EditingParticleSystemUIndex = EditingParticleSystemUIndex,
            MacroControls = MacroControls.Clone(),
            PreviewSettings = PreviewSettings.Clone(),
            Emitters = new ObservableCollection<VfxEmitterDocument>(Emitters.Select(e => e.Clone())),
            Textures = new ObservableCollection<ProceduralTextureDocument>(Textures.Select(t => t.Clone()))
        };
    }

    public static VfxProjectDocument CreateEmpty(MEGame targetGame = MEGame.LE3, string name = "FX_NewEffect")
    {
        var softMask = ProceduralTextureDocument.CreateDefault("T_VFX_SoftParticle", ProceduralGeneratorType.SoftCircularMask);
        var emitter = new VfxEmitterDocument
        {
            Name = "MainEmitter",
            Material = new VfxMaterialAssignment
            {
                MaterialName = "M_VFX_SoftParticle",
                DiffuseTextureId = softMask.Id
            }
        };
        emitter.Material.ApplyPresetDefaults(VfxMaterialPresetKind.Additive);

        var doc = new VfxProjectDocument
        {
            Name = name,
            TargetGame = targetGame
        };
        doc.Textures.Add(softMask);
        doc.Emitters.Add(emitter);
        return doc;
    }
}
