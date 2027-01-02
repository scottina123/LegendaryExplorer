using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Text.Json.Serialization;
using LegendaryExplorer.Misc;

namespace LegendaryExplorer.Tools.VfxCreator.Models;

public enum VfxDistributionMode
{
    Constant,
    UniformRange,
    Curve
}

public enum VfxCurveInterpMode
{
    Linear,
    Constant,
    Smooth
}

public enum VfxCurvePresetKind
{
    FadeIn,
    FadeOut,
    FadeInAndOut,
    Grow,
    Shrink,
    GrowAndShrink,
    Pulse,
    Flicker,
    ExponentialDecay
}

public sealed class VfxCurveKeyframe : NotifyPropertyChangedBase
{
    private float time;
    private float value;
    private VfxCurveInterpMode interpMode = VfxCurveInterpMode.Linear;

    public VfxCurveKeyframe() { }

    public VfxCurveKeyframe(float time, float value, VfxCurveInterpMode interpMode = VfxCurveInterpMode.Linear)
    {
        this.time = Math.Clamp(time, 0f, 1f);
        this.value = value;
        this.interpMode = interpMode;
    }

    public float Time
    {
        get => time;
        set => SetProperty(ref time, Math.Clamp(value, 0f, 1f));
    }

    public float Value
    {
        get => value;
        set => SetProperty(ref this.value, value);
    }

    public VfxCurveInterpMode InterpMode
    {
        get => interpMode;
        set => SetProperty(ref interpMode, value);
    }

    public VfxCurveKeyframe Clone() => new(Time, Value, InterpMode);
}

public sealed class VfxColorKeyframe : NotifyPropertyChangedBase
{
    private float time;
    private float r = 1f;
    private float g = 1f;
    private float b = 1f;
    private float a = 1f;
    private VfxCurveInterpMode interpMode = VfxCurveInterpMode.Linear;

    public VfxColorKeyframe() { }

    public VfxColorKeyframe(float time, float r, float g, float b, float a = 1f, VfxCurveInterpMode interpMode = VfxCurveInterpMode.Linear)
    {
        this.time = Math.Clamp(time, 0f, 1f);
        this.r = r;
        this.g = g;
        this.b = b;
        this.a = a;
        this.interpMode = interpMode;
    }

    public float Time { get => time; set => SetProperty(ref time, Math.Clamp(value, 0f, 1f)); }
    public float R { get => r; set => SetProperty(ref r, value); }
    public float G { get => g; set => SetProperty(ref g, value); }
    public float B { get => b; set => SetProperty(ref b, value); }
    public float A { get => a; set => SetProperty(ref a, Math.Clamp(value, 0f, 1f)); }
    public VfxCurveInterpMode InterpMode { get => interpMode; set => SetProperty(ref interpMode, value); }

    [JsonIgnore]
    public Vector4 Value
    {
        get => new(R, G, B, A);
        set
        {
            R = value.X;
            G = value.Y;
            B = value.Z;
            A = Math.Clamp(value.W, 0f, 1f);
            OnPropertyChanged();
        }
    }

    public VfxColorKeyframe Clone() => new(Time, R, G, B, A, InterpMode);
}

public sealed class VfxFloatProperty : NotifyPropertyChangedBase
{
    private VfxDistributionMode mode = VfxDistributionMode.Constant;
    private float constant;
    private float min;
    private float max;

    public VfxFloatProperty() { }

    public VfxFloatProperty(float constant)
    {
        this.constant = constant;
        min = constant;
        max = constant;
        Curve.Add(new VfxCurveKeyframe(0f, constant));
        Curve.Add(new VfxCurveKeyframe(1f, constant));
    }

    public VfxFloatProperty(float min, float max)
    {
        mode = MathF.Abs(max - min) > 0.00001f ? VfxDistributionMode.UniformRange : VfxDistributionMode.Constant;
        this.min = min;
        this.max = max;
        constant = (min + max) * 0.5f;
        Curve.Add(new VfxCurveKeyframe(0f, constant));
        Curve.Add(new VfxCurveKeyframe(1f, constant));
    }

    public VfxDistributionMode Mode
    {
        get => mode;
        set => SetProperty(ref mode, value);
    }

    public float Constant
    {
        get => constant;
        set => SetProperty(ref constant, value);
    }

    public float Min
    {
        get => min;
        set => SetProperty(ref min, value);
    }

    public float Max
    {
        get => max;
        set => SetProperty(ref max, value);
    }

    public ObservableCollection<VfxCurveKeyframe> Curve { get; set; } = [];

    public static VfxFloatProperty FromCurve(params VfxCurveKeyframe[] keyframes)
    {
        var prop = new VfxFloatProperty();
        foreach (var kf in keyframes.OrderBy(k => k.Time))
        {
            prop.Curve.Add(kf);
        }
        prop.Mode = VfxDistributionMode.Curve;
        if (prop.Curve.Count > 0)
        {
            prop.Constant = prop.Curve[0].Value;
            prop.Min = prop.Curve.Min(k => k.Value);
            prop.Max = prop.Curve.Max(k => k.Value);
        }
        return prop;
    }

    public float Evaluate(float time, float random = 0.5f)
    {
        return Mode switch
        {
            VfxDistributionMode.Constant => Constant,
            VfxDistributionMode.UniformRange => Min + ((Max - Min) * Math.Clamp(random, 0f, 1f)),
            VfxDistributionMode.Curve => EvaluateCurve(Curve, time, Constant),
            _ => Constant
        };
    }

    public float[] SampleLookupTable(int sampleCount = 21)
    {
        int count = Math.Max(2, sampleCount);
        var samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            float t = i / (float)(count - 1);
            samples[i] = EvaluateCurve(Curve, t, Constant);
        }
        return samples;
    }

    public void ScaleValues(float factor)
    {
        Constant *= factor;
        Min *= factor;
        Max *= factor;
        foreach (var kf in Curve)
        {
            kf.Value *= factor;
        }
    }

    public void ApplyCurvePreset(VfxCurvePresetKind preset, float minVal = 0f, float maxVal = 1f)
    {
        Mode = VfxDistributionMode.Curve;
        Curve.Clear();
        foreach (var kf in VfxCurvePresets.Create(preset, minVal, maxVal))
        {
            Curve.Add(kf);
        }
    }

    public VfxFloatProperty Clone()
    {
        var copy = new VfxFloatProperty
        {
            Constant = Constant,
            Min = Min,
            Max = Max,
            Curve = new ObservableCollection<VfxCurveKeyframe>(Curve.Select(k => k.Clone())),
            Mode = Mode
        };
        return copy;
    }

    public static float EvaluateCurve(IReadOnlyList<VfxCurveKeyframe> keys, float time, float fallback)
    {
        if (keys is null || keys.Count == 0)
        {
            return fallback;
        }
        if (keys.Count == 1)
        {
            return keys[0].Value;
        }

        // Ensure sorted access without allocating when already sorted
        float t = Math.Clamp(time, 0f, 1f);
        VfxCurveKeyframe first = keys[0];
        if (t <= first.Time)
        {
            return first.Value;
        }
        VfxCurveKeyframe last = keys[^1];
        if (t >= last.Time)
        {
            return last.Value;
        }

        for (int i = 0; i < keys.Count - 1; i++)
        {
            VfxCurveKeyframe k0 = keys[i];
            VfxCurveKeyframe k1 = keys[i + 1];
            if (t >= k0.Time && t <= k1.Time)
            {
                float span = k1.Time - k0.Time;
                if (span <= 0.000001f)
                {
                    return k1.Value;
                }
                float alpha = (t - k0.Time) / span;
                return k0.InterpMode switch
                {
                    VfxCurveInterpMode.Constant => k0.Value,
                    VfxCurveInterpMode.Smooth => EvaluateSmooth(keys, i, alpha),
                    _ => k0.Value + ((k1.Value - k0.Value) * alpha)
                };
            }
        }

        return last.Value;
    }

    private static float EvaluateSmooth(IReadOnlyList<VfxCurveKeyframe> keys, int index, float alpha)
    {
        VfxCurveKeyframe p0 = keys[Math.Max(0, index - 1)];
        VfxCurveKeyframe p1 = keys[index];
        VfxCurveKeyframe p2 = keys[index + 1];
        VfxCurveKeyframe p3 = keys[Math.Min(keys.Count - 1, index + 2)];

        float t2 = alpha * alpha;
        float t3 = t2 * alpha;

        // Catmull-Rom spline clamped to avoid extreme overshoot
        float m1 = (p2.Value - p0.Value) * 0.5f;
        float m2 = (p3.Value - p1.Value) * 0.5f;
        float h00 = (2f * t3) - (3f * t2) + 1f;
        float h10 = t3 - (2f * t2) + alpha;
        float h01 = (-2f * t3) + (3f * t2);
        float h11 = t3 - t2;

        return (h00 * p1.Value) + (h10 * m1) + (h01 * p2.Value) + (h11 * m2);
    }
}

public sealed class VfxVectorProperty : NotifyPropertyChangedBase
{
    private VfxDistributionMode mode = VfxDistributionMode.Constant;
    private float x;
    private float y;
    private float z;
    private float minX;
    private float minY;
    private float minZ;
    private float maxX;
    private float maxY;
    private float maxZ;

    public VfxVectorProperty() { }

    public VfxVectorProperty(Vector3 constant)
    {
        x = minX = maxX = constant.X;
        y = minY = maxY = constant.Y;
        z = minZ = maxZ = constant.Z;
        CurveX.Add(new VfxCurveKeyframe(0f, constant.X));
        CurveX.Add(new VfxCurveKeyframe(1f, constant.X));
        CurveY.Add(new VfxCurveKeyframe(0f, constant.Y));
        CurveY.Add(new VfxCurveKeyframe(1f, constant.Y));
        CurveZ.Add(new VfxCurveKeyframe(0f, constant.Z));
        CurveZ.Add(new VfxCurveKeyframe(1f, constant.Z));
    }

    public VfxVectorProperty(Vector3 min, Vector3 max)
    {
        mode = Vector3.DistanceSquared(min, max) > 0.00001f ? VfxDistributionMode.UniformRange : VfxDistributionMode.Constant;
        minX = min.X; minY = min.Y; minZ = min.Z;
        maxX = max.X; maxY = max.Y; maxZ = max.Z;
        Vector3 avg = (min + max) * 0.5f;
        x = avg.X; y = avg.Y; z = avg.Z;
        CurveX.Add(new VfxCurveKeyframe(0f, avg.X));
        CurveX.Add(new VfxCurveKeyframe(1f, avg.X));
        CurveY.Add(new VfxCurveKeyframe(0f, avg.Y));
        CurveY.Add(new VfxCurveKeyframe(1f, avg.Y));
        CurveZ.Add(new VfxCurveKeyframe(0f, avg.Z));
        CurveZ.Add(new VfxCurveKeyframe(1f, avg.Z));
    }

    public VfxDistributionMode Mode
    {
        get => mode;
        set => SetProperty(ref mode, value);
    }

    public float X { get => x; set { if (SetProperty(ref x, value)) OnPropertyChanged(nameof(Constant)); } }
    public float Y { get => y; set { if (SetProperty(ref y, value)) OnPropertyChanged(nameof(Constant)); } }
    public float Z { get => z; set { if (SetProperty(ref z, value)) OnPropertyChanged(nameof(Constant)); } }

    public float MinX { get => minX; set { if (SetProperty(ref minX, value)) OnPropertyChanged(nameof(Min)); } }
    public float MinY { get => minY; set { if (SetProperty(ref minY, value)) OnPropertyChanged(nameof(Min)); } }
    public float MinZ { get => minZ; set { if (SetProperty(ref minZ, value)) OnPropertyChanged(nameof(Min)); } }

    public float MaxX { get => maxX; set { if (SetProperty(ref maxX, value)) OnPropertyChanged(nameof(Max)); } }
    public float MaxY { get => maxY; set { if (SetProperty(ref maxY, value)) OnPropertyChanged(nameof(Max)); } }
    public float MaxZ { get => maxZ; set { if (SetProperty(ref maxZ, value)) OnPropertyChanged(nameof(Max)); } }

    [JsonIgnore]
    public Vector3 Constant
    {
        get => new(X, Y, Z);
        set { X = value.X; Y = value.Y; Z = value.Z; }
    }

    [JsonIgnore]
    public Vector3 Min
    {
        get => new(MinX, MinY, MinZ);
        set { MinX = value.X; MinY = value.Y; MinZ = value.Z; }
    }

    [JsonIgnore]
    public Vector3 Max
    {
        get => new(MaxX, MaxY, MaxZ);
        set { MaxX = value.X; MaxY = value.Y; MaxZ = value.Z; }
    }

    public ObservableCollection<VfxCurveKeyframe> CurveX { get; set; } = [];
    public ObservableCollection<VfxCurveKeyframe> CurveY { get; set; } = [];
    public ObservableCollection<VfxCurveKeyframe> CurveZ { get; set; } = [];

    public static VfxVectorProperty FromUniformCurve(params VfxCurveKeyframe[] keyframes)
    {
        var prop = new VfxVectorProperty();
        foreach (var kf in keyframes.OrderBy(k => k.Time))
        {
            prop.CurveX.Add(kf.Clone());
            prop.CurveY.Add(kf.Clone());
            prop.CurveZ.Add(kf.Clone());
        }
        prop.Mode = VfxDistributionMode.Curve;
        if (keyframes.Length > 0)
        {
            float v = keyframes[0].Value;
            prop.Constant = new Vector3(v, v, v);
            prop.Min = prop.Constant;
            prop.Max = prop.Constant;
        }
        return prop;
    }

    public Vector3 Evaluate(float time, float random = 0.5f)
    {
        return Mode switch
        {
            VfxDistributionMode.Constant => Constant,
            VfxDistributionMode.UniformRange => Vector3.Lerp(Min, Max, Math.Clamp(random, 0f, 1f)),
            VfxDistributionMode.Curve => new Vector3(
                VfxFloatProperty.EvaluateCurve(CurveX, time, X),
                VfxFloatProperty.EvaluateCurve(CurveY, time, Y),
                VfxFloatProperty.EvaluateCurve(CurveZ, time, Z)),
            _ => Constant
        };
    }

    public Vector3[] SampleLookupTable(int sampleCount = 21)
    {
        int count = Math.Max(2, sampleCount);
        var samples = new Vector3[count];
        for (int i = 0; i < count; i++)
        {
            float t = i / (float)(count - 1);
            samples[i] = new Vector3(
                VfxFloatProperty.EvaluateCurve(CurveX, t, X),
                VfxFloatProperty.EvaluateCurve(CurveY, t, Y),
                VfxFloatProperty.EvaluateCurve(CurveZ, t, Z));
        }
        return samples;
    }

    public void ScaleValues(float factor)
    {
        X *= factor; Y *= factor; Z *= factor;
        MinX *= factor; MinY *= factor; MinZ *= factor;
        MaxX *= factor; MaxY *= factor; MaxZ *= factor;
        foreach (var kf in CurveX) kf.Value *= factor;
        foreach (var kf in CurveY) kf.Value *= factor;
        foreach (var kf in CurveZ) kf.Value *= factor;
    }

    public void ApplyUniformCurvePreset(VfxCurvePresetKind preset, float minVal = 0f, float maxVal = 1f)
    {
        Mode = VfxDistributionMode.Curve;
        var keys = VfxCurvePresets.Create(preset, minVal, maxVal);
        CurveX.Clear(); CurveY.Clear(); CurveZ.Clear();
        foreach (var kf in keys)
        {
            CurveX.Add(kf.Clone());
            CurveY.Add(kf.Clone());
            CurveZ.Add(kf.Clone());
        }
    }

    public VfxVectorProperty Clone() => new()
    {
        X = X, Y = Y, Z = Z,
        MinX = MinX, MinY = MinY, MinZ = MinZ,
        MaxX = MaxX, MaxY = MaxY, MaxZ = MaxZ,
        CurveX = new ObservableCollection<VfxCurveKeyframe>(CurveX.Select(k => k.Clone())),
        CurveY = new ObservableCollection<VfxCurveKeyframe>(CurveY.Select(k => k.Clone())),
        CurveZ = new ObservableCollection<VfxCurveKeyframe>(CurveZ.Select(k => k.Clone())),
        Mode = Mode
    };

    private static void EnsureCurveSeeded(ObservableCollection<VfxCurveKeyframe> curve, float value)
    {
        if (curve.Count == 0)
        {
            curve.Add(new VfxCurveKeyframe(0f, value));
            curve.Add(new VfxCurveKeyframe(1f, value));
        }
    }
}

public sealed class VfxColorProperty : NotifyPropertyChangedBase
{
    private VfxDistributionMode mode = VfxDistributionMode.Constant;
    private float r = 1f;
    private float g = 1f;
    private float b = 1f;
    private float a = 1f;
    private float minR = 1f;
    private float minG = 1f;
    private float minB = 1f;
    private float minA = 1f;
    private float maxR = 1f;
    private float maxG = 1f;
    private float maxB = 1f;
    private float maxA = 1f;

    public VfxColorProperty() { }

    public VfxColorProperty(float r, float g, float b, float a = 1f)
    {
        this.r = minR = maxR = r;
        this.g = minG = maxG = g;
        this.b = minB = maxB = b;
        this.a = minA = maxA = a;
        Curve.Add(new VfxColorKeyframe(0f, r, g, b, a));
        Curve.Add(new VfxColorKeyframe(1f, r, g, b, a));
    }

    public VfxDistributionMode Mode
    {
        get => mode;
        set => SetProperty(ref mode, value);
    }

    public float R { get => r; set => SetProperty(ref r, value); }
    public float G { get => g; set => SetProperty(ref g, value); }
    public float B { get => b; set => SetProperty(ref b, value); }
    public float A { get => a; set => SetProperty(ref a, Math.Clamp(value, 0f, 1f)); }

    public float MinR { get => minR; set => SetProperty(ref minR, value); }
    public float MinG { get => minG; set => SetProperty(ref minG, value); }
    public float MinB { get => minB; set => SetProperty(ref minB, value); }
    public float MinA { get => minA; set => SetProperty(ref minA, Math.Clamp(value, 0f, 1f)); }

    public float MaxR { get => maxR; set => SetProperty(ref maxR, value); }
    public float MaxG { get => maxG; set => SetProperty(ref maxG, value); }
    public float MaxB { get => maxB; set => SetProperty(ref maxB, value); }
    public float MaxA { get => maxA; set => SetProperty(ref maxA, Math.Clamp(value, 0f, 1f)); }

    [JsonIgnore]
    public Vector4 Constant
    {
        get => new(R, G, B, A);
        set { R = value.X; G = value.Y; B = value.Z; A = Math.Clamp(value.W, 0f, 1f); OnPropertyChanged(); OnPropertyChanged(nameof(MediaColor)); }
    }

    [JsonIgnore]
    public System.Windows.Media.Color MediaColor
    {
        get => System.Windows.Media.Color.FromArgb(
            (byte)Math.Clamp(A * 255f, 0f, 255f),
            (byte)Math.Clamp(R * 255f, 0f, 255f),
            (byte)Math.Clamp(G * 255f, 0f, 255f),
            (byte)Math.Clamp(B * 255f, 0f, 255f));
        set
        {
            R = value.R / 255f;
            G = value.G / 255f;
            B = value.B / 255f;
            A = value.A / 255f;
            MinR = MaxR = R;
            MinG = MaxG = G;
            MinB = MaxB = B;
            MinA = MaxA = A;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Constant));
        }
    }

    public ObservableCollection<VfxColorKeyframe> Curve { get; set; } = [];

    public static VfxColorProperty FromGradient(params VfxColorKeyframe[] stops)
    {
        var prop = new VfxColorProperty();
        foreach (var stop in stops.OrderBy(s => s.Time))
        {
            prop.Curve.Add(stop);
        }
        prop.Mode = VfxDistributionMode.Curve;
        if (prop.Curve.Count > 0)
        {
            prop.Constant = prop.Curve[0].Value;
        }
        return prop;
    }

    public Vector4 Evaluate(float time, float random = 0.5f)
    {
        return Mode switch
        {
            VfxDistributionMode.Constant => Constant,
            VfxDistributionMode.UniformRange => Vector4.Lerp(new Vector4(MinR, MinG, MinB, MinA), new Vector4(MaxR, MaxG, MaxB, MaxA), Math.Clamp(random, 0f, 1f)),
            VfxDistributionMode.Curve => EvaluateColorCurve(time),
            _ => Constant
        };
    }

    private Vector4 EvaluateColorCurve(float time)
    {
        if (Curve.Count == 0) return Constant;
        if (Curve.Count == 1) return Curve[0].Value;
        float t = Math.Clamp(time, 0f, 1f);
        if (t <= Curve[0].Time) return Curve[0].Value;
        if (t >= Curve[^1].Time) return Curve[^1].Value;
        for (int i = 0; i < Curve.Count - 1; i++)
        {
            var c0 = Curve[i];
            var c1 = Curve[i + 1];
            if (t >= c0.Time && t <= c1.Time)
            {
                float span = c1.Time - c0.Time;
                if (span <= 0.000001f) return c1.Value;
                float alpha = (t - c0.Time) / span;
                if (c0.InterpMode == VfxCurveInterpMode.Constant) return c0.Value;
                if (c0.InterpMode == VfxCurveInterpMode.Smooth)
                {
                    alpha = alpha * alpha * (3f - (2f * alpha));
                }
                return Vector4.Lerp(c0.Value, c1.Value, alpha);
            }
        }
        return Curve[^1].Value;
    }

    public VfxColorProperty Clone() => new()
    {
        R = R, G = G, B = B, A = A,
        MinR = MinR, MinG = MinG, MinB = MinB, MinA = MinA,
        MaxR = MaxR, MaxG = MaxG, MaxB = MaxB, MaxA = MaxA,
        Curve = new ObservableCollection<VfxColorKeyframe>(Curve.Select(k => k.Clone())),
        Mode = Mode
    };
}

public sealed class VfxBurstEvent : NotifyPropertyChangedBase
{
    private float time;
    private int count = 10;
    private int countLow = -1;

    public VfxBurstEvent() { }

    public VfxBurstEvent(float time, int count, int countLow = -1)
    {
        this.time = Math.Max(0f, time);
        this.count = Math.Max(0, count);
        this.countLow = countLow;
    }

    public float Time { get => time; set => SetProperty(ref time, Math.Max(0f, value)); }
    public int Count { get => count; set => SetProperty(ref count, Math.Max(0, value)); }
    public int CountLow { get => countLow; set => SetProperty(ref countLow, value); }

    public VfxBurstEvent Clone() => new(Time, Count, CountLow);
}

public static class VfxCurvePresets
{
    public static List<VfxCurveKeyframe> Create(VfxCurvePresetKind preset, float minVal = 0f, float maxVal = 1f)
    {
        float mid = (minVal + maxVal) * 0.5f;
        return preset switch
        {
            VfxCurvePresetKind.FadeIn =>
            [
                new(0f, minVal, VfxCurveInterpMode.Smooth),
                new(0.35f, maxVal, VfxCurveInterpMode.Linear),
                new(1f, maxVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.FadeOut =>
            [
                new(0f, maxVal, VfxCurveInterpMode.Linear),
                new(0.65f, maxVal, VfxCurveInterpMode.Smooth),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.FadeInAndOut =>
            [
                new(0f, minVal, VfxCurveInterpMode.Smooth),
                new(0.2f, maxVal, VfxCurveInterpMode.Linear),
                new(0.75f, maxVal, VfxCurveInterpMode.Smooth),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.Grow =>
            [
                new(0f, minVal + ((maxVal - minVal) * 0.15f), VfxCurveInterpMode.Smooth),
                new(1f, maxVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.Shrink =>
            [
                new(0f, maxVal, VfxCurveInterpMode.Smooth),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.GrowAndShrink =>
            [
                new(0f, minVal, VfxCurveInterpMode.Smooth),
                new(0.45f, maxVal, VfxCurveInterpMode.Smooth),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.Pulse =>
            [
                new(0f, minVal, VfxCurveInterpMode.Smooth),
                new(0.25f, maxVal, VfxCurveInterpMode.Smooth),
                new(0.5f, mid, VfxCurveInterpMode.Smooth),
                new(0.75f, maxVal, VfxCurveInterpMode.Smooth),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.Flicker =>
            [
                new(0f, maxVal, VfxCurveInterpMode.Linear),
                new(0.15f, mid, VfxCurveInterpMode.Linear),
                new(0.3f, maxVal, VfxCurveInterpMode.Linear),
                new(0.45f, minVal + ((maxVal - minVal) * 0.25f), VfxCurveInterpMode.Linear),
                new(0.6f, maxVal * 0.9f, VfxCurveInterpMode.Linear),
                new(0.8f, mid * 0.8f, VfxCurveInterpMode.Linear),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            VfxCurvePresetKind.ExponentialDecay =>
            [
                new(0f, maxVal, VfxCurveInterpMode.Smooth),
                new(0.2f, minVal + ((maxVal - minVal) * 0.55f), VfxCurveInterpMode.Smooth),
                new(0.45f, minVal + ((maxVal - minVal) * 0.25f), VfxCurveInterpMode.Smooth),
                new(0.75f, minVal + ((maxVal - minVal) * 0.08f), VfxCurveInterpMode.Smooth),
                new(1f, minVal, VfxCurveInterpMode.Linear)
            ],
            _ => [new(0f, maxVal), new(1f, maxVal)]
        };
    }
}
