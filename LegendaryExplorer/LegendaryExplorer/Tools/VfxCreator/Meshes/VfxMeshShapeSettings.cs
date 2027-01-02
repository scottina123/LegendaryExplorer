using System;
using System.Numerics;
using System.Text.Json.Serialization;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Tools.VfxCreator.Meshes;

public enum VfxMeshShape
{
    Petal,
    Leaf,
    Shard,
    Rock,
    Crystal,
    Debris
}

/// <summary>
/// The mesh of a mesh particle emitter. With no package mesh assigned, <see cref="Shape"/> is generated. The other settings reshape
/// whichever mesh is used; a package's own mesh is never changed, but saved as a new one.
/// </summary>
public sealed class VfxMeshShapeSettings : NotifyPropertyChangedBase
{
    private VfxMeshShape shape;
    private int seed = 1;
    private float stretchX = 1f;
    private float stretchY = 1f;
    private float stretchZ = 1f;
    private float bend;
    private float twist;
    private float irregularity;

    public VfxMeshShape Shape { get => shape; set => SetProperty(ref shape, value); }
    public int Seed { get => seed; set => SetProperty(ref seed, value); }
    public float StretchX { get => stretchX; set => SetProperty(ref stretchX, Math.Clamp(value, 0.1f, 5f)); }
    public float StretchY { get => stretchY; set => SetProperty(ref stretchY, Math.Clamp(value, 0.1f, 5f)); }
    public float StretchZ { get => stretchZ; set => SetProperty(ref stretchZ, Math.Clamp(value, 0.1f, 5f)); }
    /// <summary>Curls the mesh along its length (X). 1 is half a circle.</summary>
    public float Bend { get => bend; set => SetProperty(ref bend, Math.Clamp(value, -1f, 1f)); }
    /// <summary>Turns one end against the other. 1 is half a turn.</summary>
    public float Twist { get => twist; set => SetProperty(ref twist, Math.Clamp(value, -1f, 1f)); }
    /// <summary>How far noise pulls the surface out of shape.</summary>
    public float Irregularity { get => irregularity; set => SetProperty(ref irregularity, Math.Clamp(value, 0f, 1f)); }

    [JsonIgnore]
    public bool IsUndeformed => Stretch == Vector3.One && Bend == 0f && Twist == 0f && Irregularity == 0f;

    [JsonIgnore]
    public Vector3 Stretch => new(StretchX, StretchY, StretchZ);

    /// <summary>Equal for settings that make the same mesh.</summary>
    [JsonIgnore]
    public object Key => (Shape, Seed, Stretch, Bend, Twist, Irregularity);

    public VfxMeshShapeSettings Clone() => new()
    {
        Shape = Shape,
        Seed = Seed,
        StretchX = StretchX,
        StretchY = StretchY,
        StretchZ = StretchZ,
        Bend = Bend,
        Twist = Twist,
        Irregularity = Irregularity
    };
}
