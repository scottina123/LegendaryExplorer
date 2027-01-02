using System;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Tools.VfxCreator.Randomization;

/// <summary>What <see cref="VfxRandomizer"/> changes, and by how much. The same options on the same effect always give the same result.</summary>
public sealed class VfxRandomizerOptions : NotifyPropertyChangedBase
{
    private int seed = NewSeed();
    private bool newSeedEachTime = true;
    private float strength = 0.5f;
    private bool selectedEmitterOnly;
    private bool linkEmitters = true;
    private bool emission = true;
    private bool spawnArea = true;
    private bool lifetime = true;
    private bool movement = true;
    private bool size = true;
    private bool rotation = true;
    private bool color = true;
    private bool glowAndOpacity = true;
    private bool textures = true;
    private bool mesh = true;
    private float hueRange = 120f;
    private bool tintNeutralColors = true;

    public int Seed { get => seed; set => SetProperty(ref seed, Math.Clamp(value, 0, MaxSeed)); }
    /// <summary>The Randomize button picks a new seed once the current one has been used.</summary>
    public bool NewSeedEachTime { get => newSeedEachTime; set => SetProperty(ref newSeedEachTime, value); }
    /// <summary>0 leaves the effect as it is; 1 allows the widest changes.</summary>
    public float Strength { get => strength; set => SetProperty(ref strength, Math.Clamp(value, 0f, 1f)); }
    public bool SelectedEmitterOnly { get => selectedEmitterOnly; set => SetProperty(ref selectedEmitterOnly, value); }
    /// <summary>Every emitter gets the same changes, so the parts of a layered effect still match.</summary>
    public bool LinkEmitters { get => linkEmitters; set => SetProperty(ref linkEmitters, value); }

    public bool Emission { get => emission; set => SetProperty(ref emission, value); }
    public bool SpawnArea { get => spawnArea; set => SetProperty(ref spawnArea, value); }
    public bool Lifetime { get => lifetime; set => SetProperty(ref lifetime, value); }
    public bool Movement { get => movement; set => SetProperty(ref movement, value); }
    public bool Size { get => size; set => SetProperty(ref size, value); }
    public bool Rotation { get => rotation; set => SetProperty(ref rotation, value); }
    public bool Color { get => color; set => SetProperty(ref color, value); }
    public bool GlowAndOpacity { get => glowAndOpacity; set => SetProperty(ref glowAndOpacity, value); }
    public bool Textures { get => textures; set => SetProperty(ref textures, value); }
    public bool Mesh { get => mesh; set => SetProperty(ref mesh, value); }

    /// <summary>The furthest colors can move around the color wheel at full strength, in degrees either way.</summary>
    public float HueRange { get => hueRange; set => SetProperty(ref hueRange, Math.Clamp(value, 0f, 180f)); }
    /// <summary>Also give white, gray and pale particles a stronger color. Without it a hue change hardly shows on them.</summary>
    public bool TintNeutralColors { get => tintNeutralColors; set => SetProperty(ref tintNeutralColors, value); }

    public bool AnyCategory => Emission || SpawnArea || Lifetime || Movement || Size || Rotation || Color || GlowAndOpacity || Textures || Mesh;

    public const int MaxSeed = 999_999;

    public static int NewSeed() => Random.Shared.Next(1, MaxSeed + 1);

    public VfxRandomizerOptions Clone() => new()
    {
        Seed = Seed,
        NewSeedEachTime = NewSeedEachTime,
        Strength = Strength,
        SelectedEmitterOnly = SelectedEmitterOnly,
        LinkEmitters = LinkEmitters,
        Emission = Emission,
        SpawnArea = SpawnArea,
        Lifetime = Lifetime,
        Movement = Movement,
        Size = Size,
        Rotation = Rotation,
        Color = Color,
        GlowAndOpacity = GlowAndOpacity,
        Textures = Textures,
        Mesh = Mesh,
        HueRange = HueRange,
        TintNeutralColors = TintNeutralColors
    };
}
