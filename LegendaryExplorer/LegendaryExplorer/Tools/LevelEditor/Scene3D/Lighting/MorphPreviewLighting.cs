using System;
using System.Collections.Generic;
using System.Numerics;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.Tools.LevelEditor.Scene3D;

/// <summary>
/// Viewport lighting presets for the Morph Editor, matching LEBioMorphFaceEditor's
/// camera-relative three-point rigs plus LEX's classic Neutral and Unlit modes.
/// </summary>
public enum MorphPreviewLightingPreset
{
    Studio,
    HighContrast,
    WarmInterior,
    CoolNight,
    Cinematic,
    Neutral,
    Unlit
}

public readonly record struct PreviewDirectionalLight
{
    public PreviewDirectionalLight(Vector3 direction, Vector3 color, float intensity)
    {
        if (!IsFinite(direction) || direction.LengthSquared() < 1e-6f)
            throw new ArgumentException("Light direction must be finite and non-zero.", nameof(direction));
        if (!IsFinite(color) || color.X < 0 || color.Y < 0 || color.Z < 0)
            throw new ArgumentOutOfRangeException(nameof(color), "Light color must be finite and non-negative.");
        if (!float.IsFinite(intensity) || intensity < 0)
            throw new ArgumentOutOfRangeException(nameof(intensity), "Light intensity must be finite and non-negative.");

        Direction = Vector3.Normalize(direction);
        Color = color;
        Intensity = intensity;
    }

    /// <summary>Camera-relative direction towards the light (+X right, +Y up, +Z towards camera).</summary>
    public Vector3 Direction { get; }
    public Vector3 Color { get; }
    public float Intensity { get; }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>Broad diffuse room/window radiance lobe projected into spherical harmonics.</summary>
public readonly record struct PreviewEnvironmentLobe
{
    public PreviewEnvironmentLobe(Vector3 direction, Vector3 radiance, float power = 2f)
    {
        var light = new PreviewDirectionalLight(direction, radiance, 1f);
        if (!float.IsFinite(power) || power is < 1f or > 8f)
            throw new ArgumentOutOfRangeException(nameof(power), "Diffuse lobes must be broad (power 1 to 8).");
        Direction = light.Direction;
        Radiance = light.Color;
        Power = power;
    }

    public Vector3 Direction { get; }
    public Vector3 Radiance { get; }
    public float Power { get; }

    internal Vector3 Evaluate(Vector3 direction) =>
        Radiance * MathF.Pow(MathF.Max(0, Vector3.Dot(Direction, direction)), Power);
}

public sealed record PreviewLightingRig(
    PreviewDirectionalLight Key,
    PreviewDirectionalLight Fill,
    PreviewDirectionalLight Rim,
    Vector3 AmbientColor,
    float AmbientIntensity,
    float Exposure,
    Vector3 GroundColor,
    Vector3 HorizonColor)
{
    public IReadOnlyList<PreviewEnvironmentLobe> EnvironmentLobes { get; init; } = [];
}

/// <summary>
/// Second-order real spherical-harmonic projection of a camera-relative preview environment.
/// Projected once per preset and rotated into Unreal world space per camera orientation.
/// </summary>
internal sealed class PreviewEnvironmentSH
{
    private const float Y00 = 0.2820948f;
    private const float Y1 = 0.48860252f;
    private const float Y2XY = 1.0925485f;
    private const float Y20 = 0.31539157f;
    private const float Y22 = 0.54627424f;
    private const int IntegrationSampleCount = 512;
    private const float HorizonBandHeight = 0.28f;
    private const float GoldenAngle = 2.3999631f;

    private readonly Vector3[] coefficients;

    private PreviewEnvironmentSH(Vector3[] coefficients) => this.coefficients = coefficients;

    public static PreviewEnvironmentSH FromLightingRig(PreviewLightingRig lighting)
    {
        var radiance = new Vector3[IntegrationSampleCount];
        var radianceMean = Vector3.Zero;
        for (int index = 0; index < IntegrationSampleCount; index++)
        {
            Vector3 direction = FibonacciDirection(index, IntegrationSampleCount);
            radiance[index] = EvaluateEnvironmentRadiance(lighting, direction);
            radianceMean += radiance[index];
        }

        radianceMean /= IntegrationSampleCount;
        Vector3 targetMean = lighting.AmbientColor * lighting.AmbientIntensity;
        var uniformFallback = new Vector3(
            radianceMean.X <= 1e-8f ? targetMean.X : 0,
            radianceMean.Y <= 1e-8f ? targetMean.Y : 0,
            radianceMean.Z <= 1e-8f ? targetMean.Z : 0);
        if (uniformFallback != Vector3.Zero)
        {
            for (int index = 0; index < IntegrationSampleCount; index++)
                radiance[index] += uniformFallback;
            radianceMean += uniformFallback;
        }

        var scale = new Vector3(
            NormalizeChannel(radianceMean.X, targetMean.X),
            NormalizeChannel(radianceMean.Y, targetMean.Y),
            NormalizeChannel(radianceMean.Z, targetMean.Z));

        var sh = new Vector3[9];
        Span<float> basis = stackalloc float[9];
        float solidAnglePerSample = 4f * MathF.PI / IntegrationSampleCount;
        for (int index = 0; index < IntegrationSampleCount; index++)
        {
            Vector3 direction = FibonacciDirection(index, IntegrationSampleCount);
            EvaluateCameraBasis(direction, basis);
            Vector3 scaledRadiance = radiance[index] * scale * solidAnglePerSample;
            for (int c = 0; c < 9; c++)
                sh[c] += scaledRadiance * basis[c];
        }
        return new PreviewEnvironmentSH(sh);
    }

    internal Vector3 EvaluateRadiance(Vector3 cameraDirection)
    {
        Span<float> basis = stackalloc float[9];
        EvaluateCameraBasis(cameraDirection, basis);
        Vector3 sum = Vector3.Zero;
        for (int c = 0; c < 9; c++)
            sum += coefficients[c] * basis[c];
        return sum;
    }

    /// <summary>
    /// Rotates the camera-relative environment into Unreal world-space <see cref="SHVectorRGB"/>
    /// using exact 3x8 Gauss-Legendre spherical quadrature (matching UE3's cosine-over-pi transfer).
    /// </summary>
    internal SHVectorRGB ProjectToUnrealWorld(Vector3 cameraRight, Vector3 cameraUp, Vector3 cameraBack, float scale)
    {
        ReadOnlySpan<float> heights = [-0.77459667f, 0f, 0.77459667f];
        ReadOnlySpan<float> weights = [5f / 9f, 8f / 9f, 5f / 9f];
        SHVectorRGB result = default;

        for (int row = 0; row < heights.Length; row++)
        {
            float z = heights[row];
            float radius = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
            float rowWeight = weights[row] * 0.25f * scale;
            for (int col = 0; col < 8; col++)
            {
                float angle = col * (MathF.PI * 0.25f);
                float x = radius * MathF.Cos(angle);
                float y = radius * MathF.Sin(angle);
                var worldDir = new Vector3(x, y, z);

                // Transform Unreal world direction into the camera-relative rig basis (+X right, +Y up, +Z toward camera).
                var cameraDir = new Vector3(
                    Vector3.Dot(worldDir, cameraRight),
                    Vector3.Dot(worldDir, cameraUp),
                    Vector3.Dot(worldDir, cameraBack));

                Vector3 color = Vector3.Max(Vector3.Zero, EvaluateRadiance(cameraDir)) * rowWeight;
                SHVector ueBasis = SHVector.BasisFunction(worldDir);
                result += SHVectorRGB.FromColor(ueBasis, color);
            }
        }
        return result;
    }

    private static Vector3 EvaluateEnvironmentRadiance(PreviewLightingRig lighting, Vector3 direction)
    {
        float vertical = direction.Y;
        float blend = SmoothStep(0, HorizonBandHeight, MathF.Abs(vertical));
        Vector3 distantColor = vertical >= 0 ? lighting.AmbientColor : lighting.GroundColor;
        Vector3 radiance = Vector3.Lerp(lighting.HorizonColor, distantColor, blend);
        foreach (PreviewEnvironmentLobe lobe in lighting.EnvironmentLobes)
            radiance += lobe.Evaluate(direction);
        return radiance;
    }

    private static Vector3 FibonacciDirection(int index, int count)
    {
        float y = 1f - 2f * (index + 0.5f) / count;
        float radial = MathF.Sqrt(MathF.Max(0f, 1f - y * y));
        float azimuth = GoldenAngle * index;
        return new Vector3(radial * MathF.Cos(azimuth), y, radial * MathF.Sin(azimuth));
    }

    private static void EvaluateCameraBasis(Vector3 d, Span<float> basis)
    {
        basis[0] = Y00;
        basis[1] = Y1 * d.Z;
        basis[2] = Y1 * d.Y;
        basis[3] = Y1 * d.X;
        basis[4] = Y2XY * d.X * d.Z;
        basis[5] = Y2XY * d.Z * d.Y;
        basis[6] = Y20 * (3f * d.Y * d.Y - 1f);
        basis[7] = Y2XY * d.X * d.Y;
        basis[8] = Y22 * (d.X * d.X - d.Z * d.Z);
    }

    private static float NormalizeChannel(float mean, float target) =>
        target <= 0 ? 0 : mean > 1e-8f ? target / mean : target;

    private static float SmoothStep(float minimum, float maximum, float value)
    {
        float t = Math.Clamp((value - minimum) / (maximum - minimum), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

internal sealed record PreviewRigEvaluation(
    LightEnvironmentLighting BasePassLighting,
    SceneLight[] AdditionalLights);

public static class MorphPreviewLightingPresets
{
    public sealed record PresetOption(MorphPreviewLightingPreset Preset, string Name, string Description);

    public static IReadOnlyList<PresetOption> All { get; } =
    [
        new(MorphPreviewLightingPreset.Studio, "Studio", "Balanced soft warm key, cool fill, and crisp rim light."),
        new(MorphPreviewLightingPreset.HighContrast, "High Contrast", "Strong warm side key with deep shadows and cool rim light."),
        new(MorphPreviewLightingPreset.WarmInterior, "Warm Interior", "Warm tungsten interior lighting with amber bounce."),
        new(MorphPreviewLightingPreset.CoolNight, "Cool Night", "Dim cool moonlight with deep night ambience."),
        new(MorphPreviewLightingPreset.Cinematic, "Cinematic", "Cyan key light with a fiery red-orange edge and complementary bounce."),
        new(MorphPreviewLightingPreset.Neutral, "Default (LEX)", "Classic single-light neutral LEX preview lighting."),
        new(MorphPreviewLightingPreset.Unlit, "Unlit", "Flat material color without lighting.")
    ];

    private static readonly PreviewLightingRig Studio = new(
        new(new Vector3(-0.48f, 0.60f, 0.64f), new Vector3(1.00f, 0.97f, 0.93f), 1.12f),
        new(new Vector3(0.65f, 0.12f, 0.75f), new Vector3(0.88f, 0.94f, 1.00f), 0.38f),
        new(new Vector3(0.42f, 0.52f, -0.75f), new Vector3(0.94f, 0.97f, 1.00f), 0.68f),
        new Vector3(0.96f, 0.98f, 1.00f),
        0.20f,
        1.00f,
        new Vector3(0.20f, 0.18f, 0.16f),
        new Vector3(0.42f, 0.46f, 0.52f))
    {
        EnvironmentLobes = Array.AsReadOnly<PreviewEnvironmentLobe>([
            new(new Vector3(-0.75f, 0.55f, 0.36f), new Vector3(0.85f, 0.82f, 0.78f)),
            new(new Vector3(0.85f, 0.25f, 0.45f), new Vector3(0.46f, 0.52f, 0.62f)),
            new(Vector3.UnitY, new Vector3(0.30f, 0.32f, 0.36f), 1f)])
    };

    private static readonly PreviewLightingRig HighContrast = new(
        new(new Vector3(-0.74f, 0.40f, 0.54f), new Vector3(1.00f, 0.90f, 0.80f), 1.06f),
        new(new Vector3(0.58f, 0.04f, 0.81f), new Vector3(0.58f, 0.70f, 0.94f), 0.14f),
        new(new Vector3(0.42f, 0.34f, -0.84f), new Vector3(0.62f, 0.80f, 1.00f), 0.76f),
        new Vector3(0.58f, 0.66f, 0.80f),
        0.065f,
        1.02f,
        new Vector3(0.16f, 0.10f, 0.08f),
        new Vector3(0.28f, 0.38f, 0.58f))
    {
        EnvironmentLobes = Array.AsReadOnly<PreviewEnvironmentLobe>([
            new(new Vector3(-0.70f, 0.55f, 0.45f), new Vector3(0.32f, 0.27f, 0.22f), 2f),
            new(new Vector3(0.62f, 0.24f, 0.75f), new Vector3(0.16f, 0.24f, 0.38f), 1f)])
    };

    private static readonly PreviewLightingRig WarmInterior = new(
        new(new Vector3(-0.48f, 0.43f, 0.76f), new Vector3(1.00f, 0.62f, 0.34f), 1.06f),
        new(new Vector3(0.64f, 0.06f, 0.77f), new Vector3(1.00f, 0.55f, 0.31f), 0.22f),
        new(new Vector3(0.12f, 0.42f, -0.90f), new Vector3(1.00f, 0.76f, 0.50f), 0.62f),
        new Vector3(1.00f, 0.55f, 0.30f),
        0.11f,
        1.00f,
        new Vector3(0.25f, 0.09f, 0.035f),
        new Vector3(0.72f, 0.30f, 0.12f))
    {
        EnvironmentLobes = Array.AsReadOnly<PreviewEnvironmentLobe>([
            new(new Vector3(-0.65f, 0.50f, 0.57f), new Vector3(1.10f, 0.45f, 0.17f)),
            new(new Vector3(0.82f, 0.20f, 0.53f), new Vector3(0.10f, 0.065f, 0.035f)),
            new(new Vector3(0f, -0.70f, 0.71f), new Vector3(0.36f, 0.12f, 0.035f), 1f)])
    };

    private static readonly PreviewLightingRig CoolNight = new(
        new(new Vector3(-0.36f, 0.30f, 0.88f), new Vector3(0.34f, 0.52f, 1.00f), 0.42f),
        new(new Vector3(0.68f, 0.04f, 0.73f), new Vector3(0.28f, 0.40f, 0.75f), 0.14f),
        new(new Vector3(0.23f, 0.36f, -0.90f), new Vector3(0.24f, 0.58f, 1.00f), 0.48f),
        new Vector3(0.18f, 0.32f, 0.70f),
        0.055f,
        0.78f,
        new Vector3(0.025f, 0.035f, 0.09f),
        new Vector3(0.10f, 0.25f, 0.55f))
    {
        EnvironmentLobes = Array.AsReadOnly<PreviewEnvironmentLobe>([
            new(new Vector3(-0.30f, 0.85f, 0.40f), new Vector3(0.18f, 0.34f, 0.82f), 1f),
            new(new Vector3(0.65f, 0.22f, 0.73f), new Vector3(0.12f, 0.22f, 0.45f), 1f)])
    };

    // Cyan key with a red-orange edge, supported by complementary room bounce.
    private static readonly PreviewLightingRig Cinematic = new(
        new(new Vector3(0.54f, 0.36f, 0.76f), new Vector3(0.12f, 0.78f, 1.00f), 1.18f),
        new(new Vector3(-0.76f, 0.12f, 0.40f), new Vector3(1.00f, 0.18f, 0.045f), 0.30f),
        new(new Vector3(-0.66f, 0.30f, -0.69f), new Vector3(1.00f, 0.095f, 0.025f), 1.40f),
        new Vector3(0.44f, 0.62f, 0.80f),
        0.065f,
        1.00f,
        new Vector3(0.025f, 0.025f, 0.045f),
        new Vector3(0.08f, 0.12f, 0.18f))
    {
        EnvironmentLobes = Array.AsReadOnly<PreviewEnvironmentLobe>([
            new(new Vector3(0.74f, 0.32f, 0.59f), new Vector3(0.08f, 0.72f, 1.00f), 3f),
            new(new Vector3(-0.86f, 0.22f, -0.46f), new Vector3(1.00f, 0.085f, 0.02f), 3f)])
    };

    private static readonly Lazy<PreviewEnvironmentSH> StudioEnv = new(() => PreviewEnvironmentSH.FromLightingRig(Studio));
    private static readonly Lazy<PreviewEnvironmentSH> HighContrastEnv = new(() => PreviewEnvironmentSH.FromLightingRig(HighContrast));
    private static readonly Lazy<PreviewEnvironmentSH> WarmInteriorEnv = new(() => PreviewEnvironmentSH.FromLightingRig(WarmInterior));
    private static readonly Lazy<PreviewEnvironmentSH> CoolNightEnv = new(() => PreviewEnvironmentSH.FromLightingRig(CoolNight));
    private static readonly Lazy<PreviewEnvironmentSH> CinematicEnv = new(() => PreviewEnvironmentSH.FromLightingRig(Cinematic));

    public static bool HasMultiLightRig(MorphPreviewLightingPreset preset) =>
        preset is not (MorphPreviewLightingPreset.Neutral or MorphPreviewLightingPreset.Unlit);

    public static PreviewLightingRig GetRig(MorphPreviewLightingPreset preset) => preset switch
    {
        MorphPreviewLightingPreset.Studio => Studio,
        MorphPreviewLightingPreset.HighContrast => HighContrast,
        MorphPreviewLightingPreset.WarmInterior => WarmInterior,
        MorphPreviewLightingPreset.CoolNight => CoolNight,
        MorphPreviewLightingPreset.Cinematic => Cinematic,
        _ => null
    };

    internal static PreviewEnvironmentSH GetEnvironment(MorphPreviewLightingPreset preset) => preset switch
    {
        MorphPreviewLightingPreset.Studio => StudioEnv.Value,
        MorphPreviewLightingPreset.HighContrast => HighContrastEnv.Value,
        MorphPreviewLightingPreset.WarmInterior => WarmInteriorEnv.Value,
        MorphPreviewLightingPreset.CoolNight => CoolNightEnv.Value,
        MorphPreviewLightingPreset.Cinematic => CinematicEnv.Value,
        _ => null
    };

    public static MorphPreviewLightingPreset ParseOrDefault(string value, MorphPreviewLightingPreset fallback = MorphPreviewLightingPreset.Studio) =>
        Enum.TryParse(value, ignoreCase: true, out MorphPreviewLightingPreset parsed) && Enum.IsDefined(parsed)
            ? parsed
            : fallback;

    internal static PreviewRigEvaluation Evaluate(MorphPreviewLightingPreset preset, SceneCamera camera)
    {
        PreviewLightingRig rig = GetRig(preset);
        PreviewEnvironmentSH env = GetEnvironment(preset);
        if (rig is null || env is null) return null;

        Vector3 right = camera.CameraRight;
        Vector3 up = camera.CameraUp;
        Vector3 back = -camera.CameraForward;
        float exposure = rig.Exposure;

        Vector3 ToWorldDirectionToLight(Vector3 cameraDir)
        {
            Vector3 world = right * cameraDir.X + up * cameraDir.Y + back * cameraDir.Z;
            return world.LengthSquared() > 1e-6f ? Vector3.Normalize(world) : Vector3.UnitZ;
        }

        Vector3 keyDir = ToWorldDirectionToLight(rig.Key.Direction);
        Vector3 keyColor = rig.Key.Color * (rig.Key.Intensity * exposure);
        SHVectorRGB sh = env.ProjectToUnrealWorld(right, up, back, exposure);
        Vector3 upperSky = sh.Project(SHVector.UpperSkyFunction);
        Vector3 lowerSky = sh.Project(SHVector.LowerSkyFunction);

        Vector3 fillDir = ToWorldDirectionToLight(rig.Fill.Direction);
        Vector3 fillColor = rig.Fill.Color * (rig.Fill.Intensity * exposure);
        Vector3 rimDir = ToWorldDirectionToLight(rig.Rim.Direction);
        Vector3 rimColor = rig.Rim.Color * (rig.Rim.Intensity * exposure);

        var additional = new List<SceneLight>(2);
        if (fillColor != Vector3.Zero)
            additional.Add(SceneLight.CreateEnvironmentDirectional(owner: null, direction: -fillDir, color: fillColor));
        if (rimColor != Vector3.Zero)
            additional.Add(SceneLight.CreateEnvironmentDirectional(owner: null, direction: -rimDir, color: rimColor));

        var basePass = new LightEnvironmentLighting
        {
            DirectionToLight = keyDir,
            DirectionalColor = keyColor,
            UsesSHLight = true,
            SHIncidentLighting = sh,
            UpperSkyColor = upperSky,
            LowerSkyColor = lowerSky,
            TranslucentKeyDirection = keyDir,
            TranslucentKeyColor = keyColor,
            TranslucentFillDirection = fillDir,
            TranslucentFillColor = fillColor
        };

        return new PreviewRigEvaluation(basePass, additional.ToArray());
    }
}
