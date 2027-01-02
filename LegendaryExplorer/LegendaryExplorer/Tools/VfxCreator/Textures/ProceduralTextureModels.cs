using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json.Serialization;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorerCore.Textures;

namespace LegendaryExplorer.Tools.VfxCreator.Textures;

public enum ProceduralGeneratorType
{
    PerlinNoise,
    SimplexNoise,
    WorleyNoise,
    FractalNoise,
    VoronoiPatterns,
    Turbulence,
    Smoke,
    Clouds,
    Flames,
    RadialGradient,
    SoftCircularMask,
    Sparks,
    Streaks,
    Rings,
    Stars,
    LeafSilhouette,
    PetalSilhouette,
    WaterRipples,
    WaterCaustics,
    Cracks,
    DistortionMap,
    NormalMap,
    OpacityMask,
    AnimatedFlipbook,
    ElectricArc,
    EnergyBeam
}

public enum TextureLayerBlendMode
{
    Normal,
    Add,
    Multiply,
    Screen,
    Overlay,
    Subtract,
    Lighten,
    Darken,
    AlphaMask
}

public enum TextureAlphaMode
{
    FromLuminance,
    FromGeneratorAlpha,
    SolidOpaque,
    RadialSoftMask,
    InvertedLuminance
}

public enum TextureChannelView
{
    RGBA,
    RGB,
    R,
    G,
    B,
    A
}

public enum TextureSourceMode
{
    Procedural,
    ExternalImage,
    ExistingPackageTexture
}

public sealed class TextureGradientStop : NotifyPropertyChangedBase
{
    private float position;
    private float r = 1f;
    private float g = 1f;
    private float b = 1f;
    private float a = 1f;

    public TextureGradientStop() { }

    public TextureGradientStop(float position, float r, float g, float b, float a = 1f)
    {
        this.position = Math.Clamp(position, 0f, 1f);
        this.r = Math.Clamp(r, 0f, 1f);
        this.g = Math.Clamp(g, 0f, 1f);
        this.b = Math.Clamp(b, 0f, 1f);
        this.a = Math.Clamp(a, 0f, 1f);
    }

    public float Position { get => position; set => SetProperty(ref position, Math.Clamp(value, 0f, 1f)); }
    public float R { get => r; set { if (SetProperty(ref r, Math.Clamp(value, 0f, 1f))) OnPropertyChanged(nameof(MediaColor)); } }
    public float G { get => g; set { if (SetProperty(ref g, Math.Clamp(value, 0f, 1f))) OnPropertyChanged(nameof(MediaColor)); } }
    public float B { get => b; set { if (SetProperty(ref b, Math.Clamp(value, 0f, 1f))) OnPropertyChanged(nameof(MediaColor)); } }
    public float A { get => a; set { if (SetProperty(ref a, Math.Clamp(value, 0f, 1f))) OnPropertyChanged(nameof(MediaColor)); } }

    [JsonIgnore]
    public System.Windows.Media.Color MediaColor
    {
        get => System.Windows.Media.Color.FromArgb(
            (byte)(A * 255f), (byte)(R * 255f), (byte)(G * 255f), (byte)(B * 255f));
        set
        {
            R = value.R / 255f;
            G = value.G / 255f;
            B = value.B / 255f;
            A = value.A / 255f;
            OnPropertyChanged();
        }
    }

    public TextureGradientStop Clone() => new(Position, R, G, B, A);
}

public sealed class ProceduralTextureLayer : NotifyPropertyChangedBase
{
    private string name = "Base Layer";
    private bool isEnabled = true;
    private ProceduralGeneratorType generatorType = ProceduralGeneratorType.SoftCircularMask;
    private TextureLayerBlendMode blendMode = TextureLayerBlendMode.Normal;
    private float opacity = 1f;
    private int seed = 1001;
    private float scale = 4f;
    private int octaves = 4;
    private float frequency = 2f;
    private float contrast = 1f;
    private float brightness;
    private float saturation = 1f;
    private float rotationDegrees;
    private float blurRadius;
    private float edgeSoftness = 0.35f;
    private TextureAlphaMode alphaMode = TextureAlphaMode.FromLuminance;
    private bool seamlessTiling = true;
    private bool mirrorHorizontal;
    private bool mirrorVertical;

    public string Name { get => name; set => SetProperty(ref name, value ?? "Layer"); }
    public bool IsEnabled { get => isEnabled; set => SetProperty(ref isEnabled, value); }
    public ProceduralGeneratorType GeneratorType { get => generatorType; set => SetProperty(ref generatorType, value); }
    public TextureLayerBlendMode BlendMode { get => blendMode; set => SetProperty(ref blendMode, value); }
    public float Opacity { get => opacity; set => SetProperty(ref opacity, Math.Clamp(value, 0f, 1f)); }
    public int Seed { get => seed; set => SetProperty(ref seed, value); }
    public float Scale { get => scale; set => SetProperty(ref scale, Math.Clamp(value, 0.25f, 64f)); }
    public int Octaves { get => octaves; set => SetProperty(ref octaves, Math.Clamp(value, 1, 8)); }
    public float Frequency { get => frequency; set => SetProperty(ref frequency, Math.Clamp(value, 0.25f, 16f)); }
    public float Contrast { get => contrast; set => SetProperty(ref contrast, Math.Clamp(value, 0.1f, 5f)); }
    public float Brightness { get => brightness; set => SetProperty(ref brightness, Math.Clamp(value, -1f, 1f)); }
    public float Saturation { get => saturation; set => SetProperty(ref saturation, Math.Clamp(value, 0f, 3f)); }
    public float RotationDegrees { get => rotationDegrees; set => SetProperty(ref rotationDegrees, value); }
    public float BlurRadius { get => blurRadius; set => SetProperty(ref blurRadius, Math.Clamp(value, 0f, 16f)); }
    public float EdgeSoftness { get => edgeSoftness; set => SetProperty(ref edgeSoftness, Math.Clamp(value, 0.01f, 1f)); }
    public TextureAlphaMode AlphaMode { get => alphaMode; set => SetProperty(ref alphaMode, value); }
    public bool SeamlessTiling { get => seamlessTiling; set => SetProperty(ref seamlessTiling, value); }
    public bool MirrorHorizontal { get => mirrorHorizontal; set => SetProperty(ref mirrorHorizontal, value); }
    public bool MirrorVertical { get => mirrorVertical; set => SetProperty(ref mirrorVertical, value); }

    public ObservableCollection<TextureGradientStop> GradientStops { get; set; } =
    [
        new(0f, 0f, 0f, 0f, 0f),
        new(1f, 1f, 1f, 1f, 1f)
    ];

    public ProceduralTextureLayer Clone() => new()
    {
        Name = Name,
        IsEnabled = IsEnabled,
        GeneratorType = GeneratorType,
        BlendMode = BlendMode,
        Opacity = Opacity,
        Seed = Seed,
        Scale = Scale,
        Octaves = Octaves,
        Frequency = Frequency,
        Contrast = Contrast,
        Brightness = Brightness,
        Saturation = Saturation,
        RotationDegrees = RotationDegrees,
        BlurRadius = BlurRadius,
        EdgeSoftness = EdgeSoftness,
        AlphaMode = AlphaMode,
        SeamlessTiling = SeamlessTiling,
        MirrorHorizontal = MirrorHorizontal,
        MirrorVertical = MirrorVertical,
        GradientStops = new ObservableCollection<TextureGradientStop>(GradientStops.Select(s => s.Clone()))
    };
}

public sealed class FlipbookSettings : NotifyPropertyChangedBase
{
    private bool isEnabled;
    private int frameCount = 16;
    private int rows = 4;
    private int columns = 4;
    private int frameResolution = 128;
    private float animationSpeed = 16f;
    private float evolution = 1.5f;
    private bool seamlessLoop = true;
    private int seed = 4242;

    public bool IsEnabled { get => isEnabled; set => SetProperty(ref isEnabled, value); }
    public int FrameCount { get => frameCount; set => SetProperty(ref frameCount, Math.Clamp(value, 1, 64)); }
    public int Rows
    {
        get => rows;
        set
        {
            if (SetProperty(ref rows, Math.Clamp(value, 1, 8)))
            {
                FrameCount = Math.Min(FrameCount, Rows * Columns);
            }
        }
    }
    public int Columns
    {
        get => columns;
        set
        {
            if (SetProperty(ref columns, Math.Clamp(value, 1, 8)))
            {
                FrameCount = Math.Min(FrameCount, Rows * Columns);
            }
        }
    }
    public int FrameResolution { get => frameResolution; set => SetProperty(ref frameResolution, ClampPow2(value, 32, 512)); }
    public float AnimationSpeed { get => animationSpeed; set => SetProperty(ref animationSpeed, Math.Clamp(value, 1f, 120f)); }
    public float Evolution { get => evolution; set => SetProperty(ref evolution, Math.Clamp(value, 0.1f, 10f)); }
    public bool SeamlessLoop { get => seamlessLoop; set => SetProperty(ref seamlessLoop, value); }
    public int Seed { get => seed; set => SetProperty(ref seed, value); }

    [JsonIgnore]
    public int AtlasWidth => Columns * FrameResolution;

    [JsonIgnore]
    public int AtlasHeight => Rows * FrameResolution;

    public FlipbookSettings Clone() => new()
    {
        IsEnabled = IsEnabled,
        FrameCount = FrameCount,
        Rows = Rows,
        Columns = Columns,
        FrameResolution = FrameResolution,
        AnimationSpeed = AnimationSpeed,
        Evolution = Evolution,
        SeamlessLoop = SeamlessLoop,
        Seed = Seed
    };

    private static int ClampPow2(int value, int min, int max)
    {
        int clamped = Math.Clamp(value, min, max);
        int p = min;
        while (p * 2 <= clamped) p *= 2;
        return p;
    }
}

public sealed class ProceduralTextureDocument : NotifyPropertyChangedBase
{
    public Guid Id { get; set; } = Guid.NewGuid();

    private string name = "T_VFX_Texture";
    private TextureSourceMode sourceMode = TextureSourceMode.Procedural;
    private int resolution = 256;
    private PixelFormat exportFormat = PixelFormat.DXT5;
    private bool generateMipmaps = true;
    private string externalImagePath;
    private string existingPackageTexturePath;
    private string existingPackageTextureFile;

    public string Name { get => name; set => SetProperty(ref name, string.IsNullOrWhiteSpace(value) ? "T_VFX_Texture" : value.Trim()); }
    public TextureSourceMode SourceMode { get => sourceMode; set => SetProperty(ref sourceMode, value); }
    public int Resolution { get => resolution; set => SetProperty(ref resolution, Math.Clamp(value, 32, 2048)); }
    public PixelFormat ExportFormat { get => exportFormat; set => SetProperty(ref exportFormat, value); }
    public bool GenerateMipmaps { get => generateMipmaps; set => SetProperty(ref generateMipmaps, value); }
    public string ExternalImagePath { get => externalImagePath; set => SetProperty(ref externalImagePath, value); }
    public string ExistingPackageTexturePath { get => existingPackageTexturePath; set => SetProperty(ref existingPackageTexturePath, value); }

    /// <summary>The package that has <see cref="ExistingPackageTexturePath"/>, if it isn't the one being edited (the material's texture is an import).</summary>
    public string ExistingPackageTextureFile { get => existingPackageTextureFile; set => SetProperty(ref existingPackageTextureFile, value); }

    /// <summary>Changes made to the finished texture, whatever its source.</summary>
    public TextureVariation Variation { get; set; } = new();
    /// <summary>A changed package texture is saved as a copy, because other things in the package may use the original.</summary>
    [JsonIgnore]
    public VfxSavedCopy SavedCopy { get; set; }

    public FlipbookSettings Flipbook { get; set; } = new();
    public ObservableCollection<ProceduralTextureLayer> Layers { get; set; } = [];

    [JsonIgnore]
    public int OutputWidth => Flipbook.IsEnabled ? Flipbook.AtlasWidth : Resolution;

    [JsonIgnore]
    public int OutputHeight => Flipbook.IsEnabled ? Flipbook.AtlasHeight : Resolution;

    public ProceduralTextureDocument Clone(bool newId = false) => new()
    {
        Id = newId ? Guid.NewGuid() : Id,
        Name = Name,
        SourceMode = SourceMode,
        Resolution = Resolution,
        ExportFormat = ExportFormat,
        GenerateMipmaps = GenerateMipmaps,
        ExternalImagePath = ExternalImagePath,
        ExistingPackageTexturePath = ExistingPackageTexturePath,
        ExistingPackageTextureFile = ExistingPackageTextureFile,
        Variation = Variation.Clone(),
        SavedCopy = newId ? null : SavedCopy,
        Flipbook = Flipbook.Clone(),
        Layers = new ObservableCollection<ProceduralTextureLayer>(Layers.Select(l => l.Clone()))
    };

    public static ProceduralTextureDocument CreateDefault(string name, ProceduralGeneratorType generator, int resolution = 256)
    {
        var doc = new ProceduralTextureDocument
        {
            Name = name,
            Resolution = resolution,
            ExportFormat = generator == ProceduralGeneratorType.NormalMap ? PixelFormat.V8U8 : PixelFormat.DXT5
        };

        var layer = new ProceduralTextureLayer
        {
            Name = generator.ToString(),
            GeneratorType = generator,
            EdgeSoftness = 0.45f,
            Scale = generator is ProceduralGeneratorType.Smoke or ProceduralGeneratorType.Clouds or ProceduralGeneratorType.Flames ? 3.5f : 4.5f,
            AlphaMode = generator is ProceduralGeneratorType.NormalMap or ProceduralGeneratorType.DistortionMap
                ? TextureAlphaMode.SolidOpaque
                : TextureAlphaMode.FromLuminance
        };

        if (generator == ProceduralGeneratorType.AnimatedFlipbook)
        {
            doc.Flipbook.IsEnabled = true;
            doc.Flipbook.Rows = 4;
            doc.Flipbook.Columns = 4;
            doc.Flipbook.FrameCount = 16;
            doc.Flipbook.FrameResolution = 64;
            layer.GeneratorType = ProceduralGeneratorType.Smoke;
        }

        doc.Layers.Add(layer);
        return doc;
    }
}
