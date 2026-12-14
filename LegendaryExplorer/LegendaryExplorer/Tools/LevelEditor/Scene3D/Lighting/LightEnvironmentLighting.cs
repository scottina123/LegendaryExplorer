using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using LegendaryExplorerCore.Coalesced;
using LegendaryExplorerCore.Coalesced.Config;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using SharpDX.Direct3D11;

namespace LegendaryExplorer.Tools.LevelEditor.Scene3D;

/// <summary>
/// The lights a light environment synthesizes for its primitives (FDynamicLightEnvironmentState::CreateEnvironmentLightList)
/// </summary>
public sealed class LightEnvironmentLighting
{
    /// <summary>Synthesized lights (points, and cinematic Bio's directional lights), drawn only on this environment's primitives</summary>
    public IReadOnlyList<SceneLight> PointLights = Array.Empty<SceneLight>();

    /// <summary>Cinematic Bio's rim light, which follows the viewer; drawn like <see cref="PointLights"/></summary>
    public BioRimLight RimLight;

    /// <summary>
    /// Level lights drawn directly on the environment's primitives, besides (LE1) or instead of (LE2/LE3 non-composited bypass lights)
    /// the synthesized lighting. Each primitive applies its own affects test
    /// </summary>
    public IReadOnlyList<SceneLight> DirectLights = Array.Empty<SceneLight>();

    /// <summary>Modulated shadows from synthesized points (LE1 MultiLight's first point), besides <see cref="ShadowLight"/></summary>
    public IReadOnlyList<LightEnvironmentShadowLight> PointShadowLights = Array.Empty<LightEnvironmentShadowLight>();

    /// <summary>Every modulated shadow the environment casts</summary>
    public IEnumerable<LightEnvironmentShadowLight> ShadowLights
    {
        get
        {
            if (ShadowLight is not null) yield return ShadowLight;
            foreach (LightEnvironmentShadowLight light in PointShadowLights) yield return light;
        }
    }

    /// <summary>
    /// The synthesized directional light: the direction towards it, and its linear color. Color is zero if there isn't one
    /// </summary>
    public Vector3 DirectionToLight = Vector3.UnitZ;
    public Vector3 DirectionalColor;

    /// <summary>
    /// The remaining light, as an SH light if <see cref="UsesSHLight"/>, otherwise as a sky light (<see cref="UpperSkyColor"/> and <see cref="LowerSkyColor"/>).
    /// The sky light is always computed, for materials without the shaders for an SH light
    /// </summary>
    public bool UsesSHLight;
    public SHVectorRGB SHIncidentLighting;
    public Vector3 UpperSkyColor;
    public Vector3 LowerSkyColor;

    /// <summary>
    /// The point light that casts the light environment's modulated shadow. Null if it doesn't cast one
    /// </summary>
    public LightEnvironmentShadowLight ShadowLight;

    /// <summary>
    /// The light environment casts shadows (bCastShadows), so UE3 renders its SH light after modulated shadows (the SH light's bRenderBeforeModShadows is false),
    /// whether or not it has a shadow light
    /// </summary>
    public bool RendersSHLightAfterModulatedShadows;

    private LightEnvironmentLighting directionalOnly;
    private LightEnvironmentLighting translucentLighting;

    /// <summary>
    /// Key and fill lights extracted by cinematic Bio light rigs (which render as point lights on opaque
    /// surfaces, leaving <see cref="DirectionalColor"/> zero). Used by <see cref="ForTranslucentPass"/>
    /// so translucent hair and other lit translucent surfaces still receive key and fill lighting.
    /// </summary>
    internal Vector3 TranslucentKeyDirection = Vector3.UnitZ;
    internal Vector3 TranslucentKeyColor;
    internal Vector3 TranslucentFillDirection = Vector3.UnitZ;
    internal Vector3 TranslucentFillColor;

    /// <summary>
    /// These lights without the SH or sky light, for the base pass of a mesh whose SH light is rendered in its own pass after the modulated shadows.
    /// UE3 does that when the light environment casts a shadow (the SH light's bRenderBeforeModShadows is false), so that the shadow doesn't darken it
    /// </summary>
    public LightEnvironmentLighting DirectionalOnly => directionalOnly ??= new LightEnvironmentLighting
    {
        DirectionToLight = DirectionToLight,
        DirectionalColor = DirectionalColor,
        ShadowLight = ShadowLight,
        PointShadowLights = PointShadowLights,
        PointLights = PointLights,
        RimLight = RimLight,
        DirectLights = DirectLights,
    };

    /// <summary>
    /// Lighting for translucent base passes (such as <c>BLEND_Translucent</c> / <c>BLEND_SoftMasked</c> hair),
    /// which do not run per-light additive passes. When a cinematic Bio light rig or LE1 MultiLight moved the key
    /// light into <see cref="PointLights"/> (leaving <see cref="DirectionalColor"/> black), promotes the key light
    /// back into the base-pass directional light and folds the fill light into the SH/sky ambient.
    /// </summary>
    internal LightEnvironmentLighting ForTranslucentPass()
    {
        if (DirectionalColor != Vector3.Zero)
        {
            return this;
        }
        if (translucentLighting is not null)
        {
            return translucentLighting;
        }

        Vector3 keyDir = TranslucentKeyDirection;
        Vector3 keyColor = TranslucentKeyColor;
        SHVectorRGB sh = SHIncidentLighting;
        Vector3 upperSky = UpperSkyColor;
        Vector3 lowerSky = LowerSkyColor;

        if (keyColor == Vector3.Zero && PointLights.Count > 0)
        {
            SceneLight brightest = null;
            float bestLuma = 0f;
            foreach (SceneLight light in PointLights)
            {
                float luma = MathF.Max(light.Color.X, MathF.Max(light.Color.Y, light.Color.Z));
                if (luma > bestLuma)
                {
                    bestLuma = luma;
                    brightest = light;
                }
            }
            if (brightest is not null)
            {
                keyDir = brightest.Type is SceneLightType.Directional && brightest.Direction.LengthSquared() > 1e-6f
                    ? Vector3.Normalize(-brightest.Direction)
                    : Vector3.UnitZ;
                keyColor = brightest.Color;
            }
        }

        if (keyColor == Vector3.Zero)
        {
            return this;
        }

        if (TranslucentFillColor != Vector3.Zero && TranslucentFillDirection.LengthSquared() > 1e-6f)
        {
            Vector3 fillDir = Vector3.Normalize(TranslucentFillDirection);
            SHVectorRGB fillSh = SHVectorRGB.FromColor(SHVector.BasisFunction(fillDir), TranslucentFillColor);
            sh += fillSh;
            SHVectorRGB fillCopy = fillSh;
            upperSky += fillCopy.Extract(SHVector.UpperSkyFunction);
            lowerSky += fillCopy.Extract(SHVector.LowerSkyFunction);
        }

        return translucentLighting = new LightEnvironmentLighting
        {
            DirectionToLight = keyDir.LengthSquared() > 1e-6f ? Vector3.Normalize(keyDir) : Vector3.UnitZ,
            DirectionalColor = keyColor,
            UsesSHLight = UsesSHLight,
            SHIncidentLighting = sh,
            UpperSkyColor = upperSky,
            LowerSkyColor = lowerSky,
            DirectLights = DirectLights,
        };
    }
}

/// <summary>
/// The light a light environment creates to cast its primitives' shadow: a point light of no brightness, whose shadow modulates the scene by <see cref="ModShadowColor"/>
/// </summary>
/// <param name="CullsOnSubject">LE1 bCullModulatedShadowOnSubject (CinematicPlusMod), or LE2/LE3 cinematic Bio: the shadow doesn't darken its own primitives</param>
/// <param name="ModulateBetter">LightShadow_ModulateBetter: receivers mask the shadow off where they face away from the light or are emissive</param>
public sealed record LightEnvironmentShadowLight(Vector3 Position, float Radius, float MinShadowFalloffRadius, float ShadowFalloffExponent, Vector3 ModShadowColor,
    int MinShadowResolution, int MaxShadowResolution, int ShadowFadeResolution, float ShadowRadiusMultiplier = 1.1f, bool CullsOnSubject = false, bool ModulateBetter = false);
