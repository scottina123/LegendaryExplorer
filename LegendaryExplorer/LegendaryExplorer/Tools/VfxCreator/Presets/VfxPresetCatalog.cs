using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Media;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Meshes;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.Presets;

public sealed record VfxPresetDescriptor(
    string Id,
    string Name,
    string Category,
    string Description,
    Color AccentColor,
    Color SecondaryColor,
    ProceduralGeneratorType ThumbnailGenerator,
    bool IsCustom,
    Func<MEGame, VfxProjectDocument> CreateDocument,
    string FilePath = null)
{
    private ImageSource thumbnail;
    public ImageSource Thumbnail => thumbnail ??= VfxPresetThumbnailGenerator.GetOrCreate(this);
}

/// <summary>
/// Full categorized environmental and VFX preset library covering all 11 categories (80 built-in presets).
/// Every preset builds a fully editable, multi-emitter <see cref="VfxProjectDocument"/> with procedural textures
/// and configured particle materials.
/// </summary>
public static class VfxPresetCatalog
{
    public static readonly IReadOnlyList<string> Categories =
    [
        "All",
        "Vegetation",
        "Water",
        "Sand and Dust",
        "Fire",
        "Magma and Lava",
        "Explosions",
        "Smoke and Atmosphere",
        "Snow and Ice",
        "Electricity",
        "Science Fiction",
        "Miscellaneous",
        "Custom"
    ];

    private static readonly Lazy<IReadOnlyList<VfxPresetDescriptor>> BuiltInPresetsLazy = new(BuildAllPresets);

    public static IReadOnlyList<VfxPresetDescriptor> BuiltInPresets => BuiltInPresetsLazy.Value;

    public static VfxPresetDescriptor FindByName(string name)
        => BuiltInPresets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<VfxPresetDescriptor> BuildAllPresets()
    {
        var list = new List<VfxPresetDescriptor>(84);

        // ============================================================
        // 1. VEGETATION (5)
        // ============================================================
        Add(list, "Vegetation", "Falling leaves", "Gently fluttering leaves drifting downward with slow rotation.",
            Rgb(110, 175, 70), Rgb(185, 130, 45), ProceduralGeneratorType.LeafSilhouette,
            game => BuildSingleOrMulti(game, "FX_FallingLeaves", doc =>
            {
                var leafTex = MakeTex(doc, "T_VFX_Leaf", ProceduralGeneratorType.LeafSilhouette, 128, edgeSoftness: 0.15f);
                var e = AddEmitter(doc, "Leaves", leafTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.SpawnRate = new(14f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(240f, 240f, 30f);
                e.ShapeOffset = new(0f, 0f, 220f);
                e.Lifetime = new(3.5f, 5.5f);
                e.InitialVelocity = new(new(-18f, -18f, -45f), new(18f, 18f, -20f));
                e.Gravity = -12f;
                e.Drag = 0.6f;
                e.TurbulenceStrength = 28f;
                e.InitialSize = new(new(8f, 8f, 8f), new(15f, 15f, 15f));
                e.SizeOverLife = new(Vector3.One);
                e.InitialColor = RangeColor(new(0.45f, 0.72f, 0.25f, 1f), new(0.85f, 0.58f, 0.18f, 1f));
                e.RotationSpeed = new(-0.6f, 0.6f);
                e.CollisionEnabled = true;
                e.StopOnCollision = true;
            }));

        Add(list, "Vegetation", "Windblown leaves", "Gust-driven leaves sweeping horizontally across the scene.",
            Rgb(145, 180, 65), Rgb(205, 120, 40), ProceduralGeneratorType.LeafSilhouette,
            game => BuildSingleOrMulti(game, "FX_WindblownLeaves", doc =>
            {
                var leafTex = MakeTex(doc, "T_VFX_WindLeaf", ProceduralGeneratorType.LeafSilhouette, 128, edgeSoftness: 0.15f);
                var e = AddEmitter(doc, "WindLeaves", leafTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.SpawnRate = new(22f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(60f, 220f, 120f);
                e.ShapeOffset = new(-180f, 0f, 80f);
                e.Lifetime = new(2.2f, 3.8f);
                e.InitialVelocity = new(new(140f, -25f, -10f), new(230f, 25f, 25f));
                e.Wind = new(95f, 15f, 5f);
                e.Gravity = -18f;
                e.TurbulenceStrength = 48f;
                e.InitialSize = new(new(7f, 7f, 7f), new(13f, 13f, 13f));
                e.InitialColor = RangeColor(new(0.55f, 0.75f, 0.25f, 1f), new(0.92f, 0.48f, 0.15f, 1f));
                e.RotationSpeed = new(-1.4f, 1.4f);
            }));

        Add(list, "Vegetation", "Flower petals", "Delicate drifting blossom petals with soft pastel tints.",
            Rgb(245, 165, 200), Rgb(255, 220, 235), ProceduralGeneratorType.PetalSilhouette,
            game => BuildSingleOrMulti(game, "FX_FlowerPetals", doc =>
            {
                var petalTex = MakeTex(doc, "T_VFX_Petal", ProceduralGeneratorType.PetalSilhouette, 128, edgeSoftness: 0.2f);
                var e = AddEmitter(doc, "Petals", petalTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(18f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(220f, 220f, 40f);
                e.ShapeOffset = new(0f, 0f, 200f);
                e.Lifetime = new(4.0f, 6.5f);
                e.InitialVelocity = new(new(-14f, -14f, -32f), new(24f, 14f, -14f));
                e.Wind = new(18f, 8f, 0f);
                e.Drag = 0.8f;
                e.TurbulenceStrength = 22f;
                e.InitialSize = new(new(5f, 5f, 5f), new(10f, 10f, 10f));
                e.InitialColor = RangeColor(new(0.98f, 0.70f, 0.82f, 1f), new(1f, 0.92f, 0.96f, 1f));
                e.RotationSpeed = new(-0.8f, 0.8f);
            }));

        Add(list, "Vegetation", "Pollen", "Warm sunlit pollen grains lazily suspended in mid-air.",
            Rgb(245, 225, 110), Rgb(255, 245, 180), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_Pollen", doc =>
            {
                var dotTex = MakeTex(doc, "T_VFX_PollenDot", ProceduralGeneratorType.SoftCircularMask, 64, edgeSoftness: 0.6f);
                var e = AddEmitter(doc, "PollenGrains", dotTex, VfxMaterialPresetKind.Additive, VfxBlendMode.Additive);
                e.SpawnRate = new(35f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(260f, 260f, 180f);
                e.ShapeOffset = new(0f, 0f, 100f);
                e.Lifetime = new(4.0f, 7.0f);
                e.InitialVelocity = new(new(-8f, -8f, -4f), new(12f, 8f, 8f));
                e.TurbulenceStrength = 16f;
                e.InitialSize = new(new(3.2f, 3.2f, 3.2f), new(6.0f, 6.0f, 6.0f));
                e.InitialColor = new(1.0f, 0.92f, 0.45f, 0.85f);
                e.EmissiveIntensity = 1.4f;
            }));

        Add(list, "Vegetation", "Floating seeds", "Dandelion-like buoyant seeds drifting on gentle air currents.",
            Rgb(235, 235, 220), Rgb(200, 225, 185), ProceduralGeneratorType.Stars,
            game => BuildSingleOrMulti(game, "FX_FloatingSeeds", doc =>
            {
                var seedTex = MakeTex(doc, "T_VFX_SeedFluff", ProceduralGeneratorType.Stars, 128, scale: 8f, edgeSoftness: 0.55f);
                var e = AddEmitter(doc, "Seeds", seedTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(12f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(240f, 240f, 140f);
                e.ShapeOffset = new(0f, 0f, 90f);
                e.Lifetime = new(5.0f, 8.0f);
                e.InitialVelocity = new(new(-10f, -10f, 4f), new(28f, 10f, 18f));
                e.Wind = new(15f, 4f, 6f);
                e.Drag = 0.7f;
                e.TurbulenceStrength = 18f;
                e.InitialSize = new(new(4f, 4f, 4f), new(7.5f, 7.5f, 7.5f));
                e.InitialColor = new(0.95f, 0.95f, 0.90f, 0.9f);
            }));

        // ============================================================
        // 2. WATER (10)
        // ============================================================
        Add(list, "Water", "Rain", "Steady falling rain streaks with subtle ground splashes.",
            Rgb(135, 185, 230), Rgb(180, 215, 245), ProceduralGeneratorType.Streaks,
            game => BuildSingleOrMulti(game, "FX_Rain", doc =>
            {
                var streakTex = MakeTex(doc, "T_VFX_RainStreak", ProceduralGeneratorType.Streaks, 128, scale: 6f);
                var ringTex = MakeTex(doc, "T_VFX_RainRipple", ProceduralGeneratorType.Rings, 128, edgeSoftness: 0.3f);

                var drops = AddEmitter(doc, "RainDrops", streakTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                drops.SpawnRate = new(160f);
                drops.SpawnShape = VfxSpawnShapeType.Box;
                drops.ShapeDimensions = new(320f, 320f, 20f);
                drops.ShapeOffset = new(0f, 0f, 280f);
                drops.Lifetime = new(0.55f, 0.75f);
                drops.InitialVelocity = new(new(-15f, -5f, -520f), new(-5f, 5f, -440f));
                drops.RenderMode = VfxCreatorRenderMode.DirectionAlignedSprite;
                drops.ScreenAlignment = VfxScreenAlignment.Velocity;
                drops.InitialSize = new(new(2f, 18f, 2f), new(3f, 28f, 3f));
                drops.SizeOverLife = new(Vector3.One);
                drops.InitialColor = new(0.72f, 0.86f, 1f, 0.55f);
                drops.CollisionEnabled = true;
                drops.KillOnCollision = true;

                var splashes = AddEmitter(doc, "GroundRipples", ringTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                splashes.SpawnRate = new(38f);
                splashes.SpawnShape = VfxSpawnShapeType.Plane;
                splashes.ShapeDimensions = new(300f, 300f, 1f);
                splashes.ShapeOffset = new(0f, 0f, 2f);
                splashes.Lifetime = new(0.35f, 0.55f);
                splashes.InitialVelocity = new(Vector3.Zero);
                splashes.InitialSize = new(new(6f, 6f, 6f), new(10f, 10f, 10f));
                splashes.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.3f, 2.2f);
                splashes.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.FadeOut, 0f, 0.6f);
                splashes.InitialColor = new(0.78f, 0.90f, 1f, 0.5f);
            }));

        Add(list, "Water", "Heavy rain", "Dense storm downpour with wind slant, mist, and rapid ground splashes.",
            Rgb(105, 155, 210), Rgb(160, 195, 230), ProceduralGeneratorType.Streaks,
            game => BuildSingleOrMulti(game, "FX_HeavyRain", doc =>
            {
                var streakTex = MakeTex(doc, "T_VFX_HeavyRainStreak", ProceduralGeneratorType.Streaks, 128, scale: 8f);
                var mistTex = MakeTex(doc, "T_VFX_StormMist", ProceduralGeneratorType.Smoke, 128);

                var drops = AddEmitter(doc, "Downpour", streakTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                drops.SpawnRate = new(380f);
                drops.MaxParticles = 1200;
                drops.SpawnShape = VfxSpawnShapeType.Box;
                drops.ShapeDimensions = new(360f, 360f, 30f);
                drops.ShapeOffset = new(0f, 0f, 300f);
                drops.Lifetime = new(0.42f, 0.58f);
                drops.InitialVelocity = new(new(-120f, -20f, -720f), new(-80f, 20f, -620f));
                drops.RenderMode = VfxCreatorRenderMode.DirectionAlignedSprite;
                drops.ScreenAlignment = VfxScreenAlignment.Velocity;
                drops.InitialSize = new(new(2.5f, 26f, 2.5f), new(3.5f, 40f, 3.5f));
                drops.SizeOverLife = new(Vector3.One);
                drops.InitialColor = new(0.68f, 0.82f, 0.96f, 0.65f);
                drops.CollisionEnabled = true;
                drops.KillOnCollision = true;

                var mist = AddEmitter(doc, "RainMist", mistTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                mist.SpawnRate = new(18f);
                mist.SpawnShape = VfxSpawnShapeType.Plane;
                mist.ShapeDimensions = new(300f, 300f, 10f);
                mist.ShapeOffset = new(0f, 0f, 14f);
                mist.Lifetime = new(1.8f, 2.8f);
                mist.InitialVelocity = new(new(-45f, -15f, 8f), new(-15f, 15f, 22f));
                mist.InitialSize = new(new(55f, 55f, 55f), new(95f, 95f, 95f));
                mist.InitialColor = new(0.75f, 0.85f, 0.95f, 0.28f);
            }));

        Add(list, "Water", "Waterfalls", "Cascading water sheets paired with rising base mist and foam.",
            Rgb(115, 205, 245), Rgb(230, 248, 255), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_Waterfall", doc =>
            {
                var waterTex = MakeTex(doc, "T_VFX_WaterfallSheet", ProceduralGeneratorType.Smoke, 256);
                var mistTex = MakeTex(doc, "T_VFX_WaterfallMist", ProceduralGeneratorType.SoftCircularMask, 128);

                var cascade = AddEmitter(doc, "WaterCascade", waterTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                cascade.SpawnRate = new(85f);
                cascade.SpawnShape = VfxSpawnShapeType.Box;
                cascade.ShapeDimensions = new(110f, 14f, 10f);
                cascade.ShapeOffset = new(0f, 0f, 240f);
                cascade.Lifetime = new(1.1f, 1.45f);
                cascade.InitialVelocity = new(new(-8f, 28f, -60f), new(8f, 48f, -35f));
                cascade.Gravity = -340f;
                cascade.InitialSize = new(new(28f, 42f, 28f), new(46f, 65f, 46f));
                cascade.InitialColor = new(0.78f, 0.93f, 1f, 0.65f);
                cascade.CollisionEnabled = true;
                cascade.KillOnCollision = true;

                var mist = AddEmitter(doc, "BaseMist", mistTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                mist.SpawnRate = new(32f);
                mist.SpawnShape = VfxSpawnShapeType.Box;
                mist.ShapeDimensions = new(140f, 50f, 18f);
                mist.ShapeOffset = new(0f, 55f, 12f);
                mist.Lifetime = new(1.6f, 2.8f);
                mist.InitialVelocity = new(new(-28f, -15f, 25f), new(28f, 35f, 65f));
                mist.Drag = 0.9f;
                mist.InitialSize = new(new(45f, 45f, 45f), new(85f, 85f, 85f));
                mist.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.7f, 1.9f);
                mist.InitialColor = new(0.90f, 0.96f, 1f, 0.35f);
            }));

        Add(list, "Water", "Water fountains", "Arcing upward water jets breaking into droplets under gravity.",
            Rgb(125, 210, 250), Rgb(235, 250, 255), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_WaterFountain", doc =>
            {
                var dropTex = MakeTex(doc, "T_VFX_WaterDrop", ProceduralGeneratorType.SoftCircularMask, 128);
                var jet = AddEmitter(doc, "FountainJet", dropTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                jet.SpawnRate = new(110f);
                jet.SpawnShape = VfxSpawnShapeType.Cone;
                jet.ShapeRadius = 6f;
                jet.ConeAngleDegrees = 16f;
                jet.Lifetime = new(1.4f, 1.9f);
                jet.InitialVelocity = new(new(-32f, -32f, 240f), new(32f, 32f, 310f));
                jet.Gravity = -340f;
                jet.InitialSize = new(new(5f, 5f, 5f), new(11f, 11f, 11f));
                jet.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.6f, 1.5f);
                jet.InitialColor = new(0.82f, 0.94f, 1f, 0.72f);
                jet.CollisionEnabled = true;
                jet.Bounce = 0.25f;
                jet.MaxCollisions = 1;
            }));

        Add(list, "Water", "Water splashes", "Bursting radial water crown and fine spray droplets.",
            Rgb(140, 215, 250), Rgb(240, 252, 255), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_WaterSplash", doc =>
            {
                var dropTex = MakeTex(doc, "T_VFX_SplashDrop", ProceduralGeneratorType.SoftCircularMask, 128);
                var e = AddEmitter(doc, "SplashBurst", dropTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                e.SpawnRate = new(0f);
                e.Duration = 1.4f;
                e.Bursts.Add(new VfxBurstEvent(0f, 55, 40));
                e.SpawnShape = VfxSpawnShapeType.Ring;
                e.ShapeRadius = 18f;
                e.ShapeInnerRadius = 8f;
                e.Lifetime = new(0.6f, 1.15f);
                e.InitialVelocity = new(new(-85f, -85f, 110f), new(85f, 85f, 210f));
                e.RadialSpeed = 60f;
                e.Gravity = -420f;
                e.InitialSize = new(new(6f, 6f, 6f), new(14f, 14f, 14f));
                e.InitialColor = new(0.85f, 0.95f, 1f, 0.78f);
                e.CollisionEnabled = true;
                e.KillOnCollision = true;
            }));

        Add(list, "Water", "Falling droplets", "Intermittent water drips falling from overhead with small impact rings.",
            Rgb(150, 215, 255), Rgb(215, 240, 255), ProceduralGeneratorType.RadialGradient,
            game => BuildSingleOrMulti(game, "FX_FallingDroplets", doc =>
            {
                var dropTex = MakeTex(doc, "T_VFX_Droplet", ProceduralGeneratorType.RadialGradient, 64);
                var e = AddEmitter(doc, "Droplets", dropTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                e.SpawnRate = new(6f);
                e.SpawnShape = VfxSpawnShapeType.Plane;
                e.ShapeDimensions = new(80f, 80f, 2f);
                e.ShapeOffset = new(0f, 0f, 180f);
                e.Lifetime = new(0.85f, 1.1f);
                e.InitialVelocity = new(new(-4f, -4f, -20f), new(4f, 4f, -5f));
                e.Gravity = -480f;
                e.RenderMode = VfxCreatorRenderMode.DirectionAlignedSprite;
                e.ScreenAlignment = VfxScreenAlignment.Velocity;
                e.InitialSize = new(new(2.5f, 6f, 2.5f), new(4f, 9f, 4f));
                e.InitialColor = new(0.80f, 0.94f, 1f, 0.8f);
                e.CollisionEnabled = true;
                e.KillOnCollision = true;
            }));

        Add(list, "Water", "Ocean spray", "Wind-sheared sea spray plumes and frothy droplets.",
            Rgb(120, 200, 225), Rgb(235, 248, 252), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_OceanSpray", doc =>
            {
                var sprayTex = MakeTex(doc, "T_VFX_OceanSpray", ProceduralGeneratorType.Smoke, 128);
                var e = AddEmitter(doc, "SeaSpray", sprayTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                e.SpawnRate = new(55f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(160f, 30f, 15f);
                e.Lifetime = new(1.2f, 2.0f);
                e.InitialVelocity = new(new(-25f, 70f, 85f), new(25f, 130f, 165f));
                e.Wind = new(40f, 80f, 0f);
                e.Gravity = -190f;
                e.Drag = 0.65f;
                e.InitialSize = new(new(18f, 18f, 18f), new(42f, 42f, 42f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.6f, 2.0f);
                e.InitialColor = new(0.85f, 0.96f, 0.98f, 0.48f);
            }));

        Add(list, "Water", "Mist", "Soft cool humid vapor drifting gently near surfaces.",
            Rgb(175, 215, 235), Rgb(225, 242, 250), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_Mist", doc =>
            {
                var mistTex = MakeTex(doc, "T_VFX_Mist", ProceduralGeneratorType.Clouds, 256);
                var e = AddEmitter(doc, "MistCloud", mistTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(14f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(220f, 220f, 40f);
                e.ShapeOffset = new(0f, 0f, 28f);
                e.Lifetime = new(4.0f, 6.5f);
                e.InitialVelocity = new(new(-12f, -12f, 3f), new(18f, 12f, 12f));
                e.TurbulenceStrength = 10f;
                e.InitialSize = new(new(70f, 70f, 70f), new(125f, 125f, 125f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.8f, 1.5f);
                e.InitialColor = new(0.82f, 0.92f, 0.98f, 0.25f);
            }));

        Add(list, "Water", "Bubbles", "Buoyant rising underwater bubbles with gentle horizontal wobble.",
            Rgb(145, 225, 255), Rgb(225, 250, 255), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_Bubbles", doc =>
            {
                var bubTex = MakeTex(doc, "T_VFX_Bubble", ProceduralGeneratorType.Rings, 128, edgeSoftness: 0.35f);
                var e = AddEmitter(doc, "Bubbles", bubTex, VfxMaterialPresetKind.Water, VfxBlendMode.Additive);
                e.SpawnRate = new(24f);
                e.SpawnShape = VfxSpawnShapeType.Cylinder;
                e.ShapeRadius = 26f;
                e.ShapeHeight = 16f;
                e.Lifetime = new(2.2f, 4.0f);
                e.InitialVelocity = new(new(-10f, -10f, 40f), new(10f, 10f, 78f));
                e.TurbulenceStrength = 22f;
                e.InitialSize = new(new(3f, 3f, 3f), new(9f, 9f, 9f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.7f, 1.25f);
                e.InitialColor = new(0.75f, 0.95f, 1f, 0.75f);
            }));

        Add(list, "Water", "Water ripples", "Concentric expanding water surface ripple rings.",
            Rgb(115, 200, 240), Rgb(210, 245, 255), ProceduralGeneratorType.WaterRipples,
            game => BuildSingleOrMulti(game, "FX_WaterRipples", doc =>
            {
                var ripTex = MakeTex(doc, "T_VFX_WaterRipples", ProceduralGeneratorType.WaterRipples, 256, scale: 3f);
                var e = AddEmitter(doc, "Ripples", ripTex, VfxMaterialPresetKind.Water, VfxBlendMode.Translucent);
                e.SpawnRate = new(3.5f);
                e.SpawnShape = VfxSpawnShapeType.Plane;
                e.ShapeDimensions = new(90f, 90f, 1f);
                e.ShapeOffset = new(0f, 0f, 2f);
                e.Lifetime = new(1.5f, 2.2f);
                e.InitialVelocity = new(Vector3.Zero);
                e.InitialSize = new(new(18f, 18f, 18f), new(26f, 26f, 26f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.35f, 3.2f);
                e.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.FadeOut, 0f, 0.75f);
                e.InitialColor = new(0.76f, 0.93f, 1f, 0.65f);
            }));

        // ============================================================
        // 3. SAND AND DUST (6)
        // ============================================================
        Add(list, "Sand and Dust", "Blowing sand", "Low-hugging desert sand streaks swept by directional wind.",
            Rgb(215, 178, 120), Rgb(235, 205, 155), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_BlowingSand", doc =>
            {
                var sandTex = MakeTex(doc, "T_VFX_SandStreak", ProceduralGeneratorType.Smoke, 128);
                var e = AddEmitter(doc, "SandSheets", sandTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(42f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(40f, 240f, 25f);
                e.ShapeOffset = new(-180f, 0f, 18f);
                e.Lifetime = new(1.6f, 2.4f);
                e.InitialVelocity = new(new(165f, -20f, -4f), new(245f, 20f, 16f));
                e.Wind = new(85f, 10f, 0f);
                e.InitialSize = new(new(32f, 32f, 32f), new(68f, 68f, 68f));
                e.InitialColor = new(0.84f, 0.70f, 0.48f, 0.38f);
            }));

        Add(list, "Sand and Dust", "Sandstorms", "Dense swirling desert sandstorm combining grit streaks and thick dust walls.",
            Rgb(198, 150, 88), Rgb(230, 192, 130), ProceduralGeneratorType.Turbulence,
            game => BuildSingleOrMulti(game, "FX_Sandstorm", doc =>
            {
                var cloudTex = MakeTex(doc, "T_VFX_SandCloud", ProceduralGeneratorType.Smoke, 256);
                var gritTex = MakeTex(doc, "T_VFX_SandGrit", ProceduralGeneratorType.SoftCircularMask, 64);

                var clouds = AddEmitter(doc, "SandWall", cloudTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                clouds.SpawnRate = new(34f);
                clouds.SpawnShape = VfxSpawnShapeType.Box;
                clouds.ShapeDimensions = new(60f, 320f, 180f);
                clouds.ShapeOffset = new(-200f, 0f, 95f);
                clouds.Lifetime = new(2.0f, 3.0f);
                clouds.InitialVelocity = new(new(210f, -35f, -15f), new(320f, 35f, 25f));
                clouds.Wind = new(120f, 20f, 0f);
                clouds.TurbulenceStrength = 40f;
                clouds.InitialSize = new(new(90f, 90f, 90f), new(165f, 165f, 165f));
                clouds.InitialColor = new(0.80f, 0.62f, 0.38f, 0.42f);

                var grit = AddEmitter(doc, "FlyingGrit", gritTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                grit.SpawnRate = new(160f);
                grit.SpawnShape = VfxSpawnShapeType.Box;
                grit.ShapeDimensions = new(60f, 280f, 160f);
                grit.ShapeOffset = new(-180f, 0f, 85f);
                grit.Lifetime = new(0.9f, 1.4f);
                grit.InitialVelocity = new(new(280f, -30f, -10f), new(420f, 30f, 20f));
                grit.InitialSize = new(new(2f, 2f, 2f), new(4.5f, 4.5f, 4.5f));
                grit.InitialColor = new(0.88f, 0.74f, 0.52f, 0.75f);
            }));

        Add(list, "Sand and Dust", "Dust clouds", "Billowing warm dust plumes that expand and slowly dissipate.",
            Rgb(185, 160, 128), Rgb(215, 195, 168), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_DustClouds", doc =>
            {
                var dustTex = MakeTex(doc, "T_VFX_DustCloud", ProceduralGeneratorType.Smoke, 256);
                var e = AddEmitter(doc, "DustPlume", dustTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(18f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 32f;
                e.Lifetime = new(2.5f, 4.2f);
                e.InitialVelocity = new(new(-32f, -32f, 12f), new(32f, 32f, 45f));
                e.Drag = 1.1f;
                e.InitialSize = new(new(38f, 38f, 38f), new(68f, 68f, 68f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.7f, 2.2f);
                e.InitialColor = new(0.75f, 0.65f, 0.52f, 0.45f);
            }));

        Add(list, "Sand and Dust", "Ground dust", "Low swirling surface dust kicked up along the ground.",
            Rgb(172, 152, 125), Rgb(205, 188, 162), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_GroundDust", doc =>
            {
                var dustTex = MakeTex(doc, "T_VFX_GroundDust", ProceduralGeneratorType.Clouds, 128);
                var e = AddEmitter(doc, "GroundDust", dustTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(26f);
                e.SpawnShape = VfxSpawnShapeType.Ring;
                e.ShapeRadius = 35f;
                e.ShapeInnerRadius = 15f;
                e.ShapeOffset = new(0f, 0f, 8f);
                e.Lifetime = new(1.6f, 2.8f);
                e.InitialVelocity = new(new(-20f, -20f, 4f), new(20f, 20f, 18f));
                e.RadialSpeed = 35f;
                e.Drag = 1.2f;
                e.InitialSize = new(new(28f, 28f, 28f), new(52f, 52f, 52f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.6f, 2.0f);
                e.InitialColor = new(0.72f, 0.63f, 0.52f, 0.42f);
            }));

        Add(list, "Sand and Dust", "Falling dirt", "Crumbling clods and fine dust falling from ceilings or ledges.",
            Rgb(135, 108, 82), Rgb(175, 148, 118), ProceduralGeneratorType.VoronoiPatterns,
            game => BuildSingleOrMulti(game, "FX_FallingDirt", doc =>
            {
                var clodTex = MakeTex(doc, "T_VFX_DirtClod", ProceduralGeneratorType.VoronoiPatterns, 128);
                var dustTex = MakeTex(doc, "T_VFX_DirtDust", ProceduralGeneratorType.Smoke, 128);

                var clods = AddEmitter(doc, "DirtClods", clodTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                clods.SpawnRate = new(28f);
                clods.SpawnShape = VfxSpawnShapeType.Box;
                clods.ShapeDimensions = new(120f, 40f, 12f);
                clods.ShapeOffset = new(0f, 0f, 220f);
                clods.Lifetime = new(1.0f, 1.5f);
                clods.InitialVelocity = new(new(-18f, -18f, -35f), new(18f, 18f, -10f));
                clods.Gravity = -460f;
                clods.InitialSize = new(new(3.5f, 3.5f, 3.5f), new(8f, 8f, 8f));
                clods.InitialColor = new(0.48f, 0.37f, 0.27f, 1f);
                clods.CollisionEnabled = true;
                clods.Bounce = 0.25f;

                var dust = AddEmitter(doc, "FineDust", dustTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                dust.SpawnRate = new(16f);
                dust.SpawnShape = VfxSpawnShapeType.Box;
                dust.ShapeDimensions = new(120f, 40f, 12f);
                dust.ShapeOffset = new(0f, 0f, 210f);
                dust.Lifetime = new(1.8f, 3.0f);
                dust.InitialVelocity = new(new(-12f, -12f, -65f), new(12f, 12f, -25f));
                dust.Drag = 0.8f;
                dust.InitialSize = new(new(24f, 24f, 24f), new(46f, 46f, 46f));
                dust.InitialColor = new(0.62f, 0.52f, 0.40f, 0.36f);
            }));

        Add(list, "Sand and Dust", "Floating dust particles", "Ambient atmospheric dust motes drifting slowly through light beams.",
            Rgb(215, 205, 185), Rgb(245, 240, 225), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_FloatingDust", doc =>
            {
                var moteTex = MakeTex(doc, "T_VFX_DustMote", ProceduralGeneratorType.SoftCircularMask, 64);
                var e = AddEmitter(doc, "DustMotes", moteTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(30f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(260f, 260f, 180f);
                e.ShapeOffset = new(0f, 0f, 100f);
                e.Lifetime = new(5.0f, 9.0f);
                e.InitialVelocity = new(new(-6f, -6f, -4f), new(6f, 6f, 6f));
                e.TurbulenceStrength = 10f;
                e.InitialSize = new(new(3.0f, 3.0f, 3.0f), new(5.8f, 5.8f, 5.8f));
                e.InitialColor = new(0.92f, 0.88f, 0.80f, 0.55f);
            }));

        // ============================================================
        // 4. FIRE (8)
        // ============================================================
        Add(list, "Fire", "Small flames", "Compact flickering flame tongue suitable for candles or small burners.",
            Rgb(255, 155, 40), Rgb(255, 235, 120), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_SmallFlames", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_SmallFlame", ProceduralGeneratorType.Flames, 128);
                var e = AddEmitter(doc, "Flame", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                e.SpawnRate = new(26f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 4f;
                e.Lifetime = new(0.35f, 0.6f);
                e.InitialVelocity = new(new(-6f, -6f, 32f), new(6f, 6f, 52f));
                e.InitialSize = new(new(10f, 14f, 10f), new(16f, 22f, 16f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Shrink, 0.25f, 1.0f);
                e.ColorOverLife = FireColorGradient();
                e.EmissiveIntensity = 2.6f;
            }));

        Add(list, "Fire", "Campfires", "Full campfire with roaring flames, rising glowing embers, and dark smoke plume.",
            Rgb(255, 120, 25), Rgb(255, 220, 90), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_Campfire", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_CampfireFlame", ProceduralGeneratorType.Flames, 256);
                var smokeTex = MakeTex(doc, "T_VFX_CampfireSmoke", ProceduralGeneratorType.Smoke, 256);
                var sparkTex = MakeTex(doc, "T_VFX_Ember", ProceduralGeneratorType.Sparks, 64);

                var flames = AddEmitter(doc, "Flames", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                flames.SpawnRate = new(42f);
                flames.SpawnShape = VfxSpawnShapeType.Cylinder;
                flames.ShapeRadius = 22f;
                flames.ShapeHeight = 8f;
                flames.Lifetime = new(0.55f, 0.95f);
                flames.InitialVelocity = new(new(-14f, -14f, 55f), new(14f, 14f, 95f));
                flames.TurbulenceStrength = 22f;
                flames.InitialSize = new(new(24f, 34f, 24f), new(38f, 52f, 38f));
                flames.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.GrowAndShrink, 0.3f, 1.25f);
                flames.ColorOverLife = FireColorGradient();
                flames.EmissiveIntensity = 2.8f;

                var embers = AddEmitter(doc, "RisingEmbers", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                embers.SpawnRate = new(24f);
                embers.SpawnShape = VfxSpawnShapeType.Cylinder;
                embers.ShapeRadius = 24f;
                embers.ShapeHeight = 10f;
                embers.Lifetime = new(1.6f, 3.0f);
                embers.InitialVelocity = new(new(-22f, -22f, 65f), new(22f, 22f, 130f));
                embers.TurbulenceStrength = 42f;
                embers.InitialSize = new(new(2.5f, 2.5f, 2.5f), new(5f, 5f, 5f));
                embers.InitialColor = new(1f, 0.58f, 0.14f, 1f);
                embers.EmissiveIntensity = 3.5f;

                var smoke = AddEmitter(doc, "CampfireSmoke", smokeTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                smoke.SpawnRate = new(12f);
                smoke.SpawnShape = VfxSpawnShapeType.Cylinder;
                smoke.ShapeRadius = 18f;
                smoke.ShapeOffset = new(0f, 0f, 55f);
                smoke.Lifetime = new(2.6f, 4.2f);
                smoke.InitialVelocity = new(new(-16f, -16f, 45f), new(16f, 16f, 75f));
                smoke.TurbulenceStrength = 18f;
                smoke.InitialSize = new(new(32f, 32f, 32f), new(54f, 54f, 54f));
                smoke.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.7f, 2.6f);
                smoke.InitialColor = new(0.22f, 0.20f, 0.19f, 0.48f);
            }));

        Add(list, "Fire", "Large fires", "Intense blazing inferno with tall flames, heat glow, embers, and heavy smoke.",
            Rgb(255, 88, 18), Rgb(255, 200, 65), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_LargeFire", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_InfernoFlame", ProceduralGeneratorType.Flames, 256);
                var smokeTex = MakeTex(doc, "T_VFX_InfernoSmoke", ProceduralGeneratorType.Smoke, 256);
                var emberTex = MakeTex(doc, "T_VFX_InfernoEmber", ProceduralGeneratorType.Sparks, 64);

                var flames = AddEmitter(doc, "InfernoFlames", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                flames.SpawnRate = new(70f);
                flames.SpawnShape = VfxSpawnShapeType.Cylinder;
                flames.ShapeRadius = 65f;
                flames.ShapeHeight = 16f;
                flames.Lifetime = new(0.8f, 1.35f);
                flames.InitialVelocity = new(new(-28f, -28f, 110f), new(28f, 28f, 195f));
                flames.TurbulenceStrength = 38f;
                flames.InitialSize = new(new(55f, 75f, 55f), new(95f, 125f, 95f));
                flames.ColorOverLife = FireColorGradient();
                flames.EmissiveIntensity = 3.2f;

                var smoke = AddEmitter(doc, "ThickSmoke", smokeTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                smoke.SpawnRate = new(24f);
                smoke.SpawnShape = VfxSpawnShapeType.Cylinder;
                smoke.ShapeRadius = 55f;
                smoke.ShapeOffset = new(0f, 0f, 120f);
                smoke.Lifetime = new(3.0f, 5.0f);
                smoke.InitialVelocity = new(new(-25f, -25f, 80f), new(25f, 25f, 140f));
                smoke.InitialSize = new(new(75f, 75f, 75f), new(125f, 125f, 125f));
                smoke.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.8f, 2.4f);
                smoke.InitialColor = new(0.14f, 0.13f, 0.13f, 0.62f);

                var embers = AddEmitter(doc, "Embers", emberTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                embers.SpawnRate = new(45f);
                embers.SpawnShape = VfxSpawnShapeType.Cylinder;
                embers.ShapeRadius = 70f;
                embers.Lifetime = new(1.8f, 3.5f);
                embers.InitialVelocity = new(new(-45f, -45f, 120f), new(45f, 45f, 240f));
                embers.TurbulenceStrength = 65f;
                embers.InitialSize = new(new(3f, 3f, 3f), new(7f, 7f, 7f));
                embers.InitialColor = new(1f, 0.55f, 0.12f, 1f);
                embers.EmissiveIntensity = 3.8f;
            }));

        Add(list, "Fire", "Wall fires", "Linear strip of burning flames and smoke spreading across a wall or doorway.",
            Rgb(255, 110, 22), Rgb(255, 195, 70), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_WallFire", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_WallFlame", ProceduralGeneratorType.Flames, 256);
                var e = AddEmitter(doc, "WallFlames", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                e.SpawnRate = new(65f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(220f, 14f, 16f);
                e.Lifetime = new(0.6f, 1.1f);
                e.InitialVelocity = new(new(-12f, -8f, 75f), new(12f, 8f, 145f));
                e.TurbulenceStrength = 28f;
                e.InitialSize = new(new(30f, 45f, 30f), new(52f, 78f, 52f));
                e.ColorOverLife = FireColorGradient();
                e.EmissiveIntensity = 2.9f;
            }));

        Add(list, "Fire", "Fire jets", "High-pressure directional flamethrower or pipe fire blast.",
            Rgb(255, 145, 35), Rgb(255, 245, 170), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_FireJet", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_JetFlame", ProceduralGeneratorType.Flames, 256);
                var e = AddEmitter(doc, "FlameJet", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                e.SpawnRate = new(95f);
                e.SpawnShape = VfxSpawnShapeType.Cone;
                e.ShapeRadius = 5f;
                e.ConeAngleDegrees = 10f;
                e.Lifetime = new(0.45f, 0.75f);
                e.InitialVelocity = new(new(280f, -24f, -24f), new(420f, 24f, 24f));
                e.Drag = 1.6f;
                e.Gravity = 45f; // Hot gas rises at the tip
                e.InitialSize = new(new(14f, 14f, 14f), new(22f, 22f, 22f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.6f, 3.0f);
                e.ColorOverLife = FireColorGradient();
                e.EmissiveIntensity = 3.4f;
            }));

        Add(list, "Fire", "Floating embers", "Glowing orange-red cinders drifting upward through turbulent air.",
            Rgb(255, 115, 30), Rgb(255, 210, 80), ProceduralGeneratorType.Sparks,
            game => BuildSingleOrMulti(game, "FX_FloatingEmbers", doc =>
            {
                var sparkTex = MakeTex(doc, "T_VFX_FloatingEmber", ProceduralGeneratorType.Sparks, 64);
                var e = AddEmitter(doc, "Embers", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(36f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(200f, 200f, 40f);
                e.Lifetime = new(2.2f, 4.5f);
                e.InitialVelocity = new(new(-24f, -24f, 35f), new(24f, 24f, 85f));
                e.TurbulenceStrength = 48f;
                e.InitialSize = new(new(2.5f, 2.5f, 2.5f), new(6f, 6f, 6f));
                e.InitialColor = RangeColor(new(1f, 0.35f, 0.05f, 1f), new(1f, 0.78f, 0.22f, 1f));
                e.EmissiveOverLife.ApplyCurvePreset(VfxCurvePresetKind.Flicker, 0.4f, 1.4f);
                e.EmissiveIntensity = 3.5f;
            }));

        Add(list, "Fire", "Burning debris", "Tumbling glowing chunks trailing embers and dark smoke.",
            Rgb(235, 95, 25), Rgb(90, 75, 68), ProceduralGeneratorType.VoronoiPatterns,
            game => BuildSingleOrMulti(game, "FX_BurningDebris", doc =>
            {
                var chunkTex = MakeTex(doc, "T_VFX_BurnChunk", ProceduralGeneratorType.VoronoiPatterns, 128);
                var smokeTex = MakeTex(doc, "T_VFX_DebrisSmoke", ProceduralGeneratorType.Smoke, 128);

                var chunks = AddEmitter(doc, "GlowingChunks", chunkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                chunks.SpawnRate = new(18f);
                chunks.SpawnShape = VfxSpawnShapeType.Sphere;
                chunks.ShapeRadius = 25f;
                chunks.Lifetime = new(1.4f, 2.4f);
                chunks.InitialVelocity = new(new(-90f, -90f, 120f), new(90f, 90f, 240f));
                chunks.Gravity = -380f;
                chunks.InitialSize = new(new(5f, 5f, 5f), new(12f, 12f, 12f));
                chunks.RotationSpeed = new(-2.5f, 2.5f);
                chunks.InitialColor = new(1f, 0.45f, 0.10f, 1f);
                chunks.CollisionEnabled = true;
                chunks.Bounce = 0.45f;

                var smoke = AddEmitter(doc, "SmokePuffs", smokeTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                smoke.SpawnRate = new(24f);
                smoke.SpawnShape = VfxSpawnShapeType.Sphere;
                smoke.ShapeRadius = 35f;
                smoke.Lifetime = new(1.5f, 2.5f);
                smoke.InitialVelocity = new(new(-25f, -25f, 40f), new(25f, 25f, 85f));
                smoke.InitialSize = new(new(22f, 22f, 22f), new(42f, 42f, 42f));
                smoke.InitialColor = new(0.22f, 0.19f, 0.18f, 0.55f);
            }));

        Add(list, "Fire", "Torch flames", "Tight, energetic wall-torch flame with dancing sparks.",
            Rgb(255, 145, 32), Rgb(255, 225, 105), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_TorchFlame", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_TorchFlame", ProceduralGeneratorType.Flames, 128);
                var sparkTex = MakeTex(doc, "T_VFX_TorchSpark", ProceduralGeneratorType.Sparks, 64);

                var flame = AddEmitter(doc, "TorchFlame", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                flame.SpawnRate = new(36f);
                flame.SpawnShape = VfxSpawnShapeType.Sphere;
                flame.ShapeRadius = 7f;
                flame.Lifetime = new(0.4f, 0.7f);
                flame.InitialVelocity = new(new(-10f, -10f, 45f), new(10f, 10f, 80f));
                flame.TurbulenceStrength = 18f;
                flame.InitialSize = new(new(14f, 22f, 14f), new(22f, 34f, 22f));
                flame.ColorOverLife = FireColorGradient();
                flame.EmissiveIntensity = 3.0f;

                var sparks = AddEmitter(doc, "TorchSparks", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                sparks.SpawnRate = new(10f);
                sparks.SpawnShape = VfxSpawnShapeType.Sphere;
                sparks.ShapeRadius = 8f;
                sparks.Lifetime = new(0.8f, 1.6f);
                sparks.InitialVelocity = new(new(-18f, -18f, 60f), new(18f, 18f, 110f));
                sparks.InitialSize = new(new(2f, 2f, 2f), new(4f, 4f, 4f));
                sparks.InitialColor = new(1f, 0.72f, 0.22f, 1f);
                sparks.EmissiveIntensity = 3.5f;
            }));

        // ============================================================
        // 5. MAGMA AND LAVA (6)
        // ============================================================
        Add(list, "Magma and Lava", "Bubbling lava", "Slowly rising molten bubbles bursting with incandescent glow.",
            Rgb(255, 78, 12), Rgb(255, 190, 40), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_BubblingLava", doc =>
            {
                var bubTex = MakeTex(doc, "T_VFX_LavaBubble", ProceduralGeneratorType.RadialGradient, 128);
                var e = AddEmitter(doc, "LavaBubbles", bubTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(14f);
                e.SpawnShape = VfxSpawnShapeType.Plane;
                e.ShapeDimensions = new(140f, 140f, 4f);
                e.Lifetime = new(0.75f, 1.4f);
                e.InitialVelocity = new(new(-4f, -4f, 6f), new(4f, 4f, 18f));
                e.InitialSize = new(new(10f, 10f, 10f), new(24f, 24f, 24f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.GrowAndShrink, 0.3f, 1.6f);
                e.ColorOverLife = LavaColorGradient();
                e.EmissiveIntensity = 3.4f;
            }));

        Add(list, "Magma and Lava", "Magma splashes", "Heavy molten droplets arcing out of lava pools.",
            Rgb(255, 92, 16), Rgb(255, 210, 55), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_MagmaSplash", doc =>
            {
                var globTex = MakeTex(doc, "T_VFX_MagmaGlob", ProceduralGeneratorType.SoftCircularMask, 128);
                var e = AddEmitter(doc, "MagmaDrops", globTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(8f);
                e.Bursts.Add(new VfxBurstEvent(0.2f, 24, 16));
                e.Duration = 1.8f;
                e.SpawnShape = VfxSpawnShapeType.Cylinder;
                e.ShapeRadius = 24f;
                e.Lifetime = new(0.9f, 1.6f);
                e.InitialVelocity = new(new(-70f, -70f, 130f), new(70f, 70f, 240f));
                e.Gravity = -420f;
                e.InitialSize = new(new(6f, 6f, 6f), new(15f, 15f, 15f));
                e.ColorOverLife = LavaColorGradient();
                e.EmissiveIntensity = 3.6f;
                e.CollisionEnabled = true;
                e.Bounce = 0.2f;
            }));

        Add(list, "Magma and Lava", "Volcanic ash", "Gray volcanic ash flakes drifting down mixed with faint glowing cinders.",
            Rgb(115, 108, 105), Rgb(230, 95, 35), ProceduralGeneratorType.OpacityMask,
            game => BuildSingleOrMulti(game, "FX_VolcanicAsh", doc =>
            {
                var ashTex = MakeTex(doc, "T_VFX_VolcanicAsh", ProceduralGeneratorType.OpacityMask, 128);
                var cinderTex = MakeTex(doc, "T_VFX_Cinder", ProceduralGeneratorType.Sparks, 64);

                var ash = AddEmitter(doc, "AshFlakes", ashTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                ash.SpawnRate = new(65f);
                ash.SpawnShape = VfxSpawnShapeType.Box;
                ash.ShapeDimensions = new(280f, 280f, 60f);
                ash.ShapeOffset = new(0f, 0f, 220f);
                ash.Lifetime = new(3.5f, 6.0f);
                ash.InitialVelocity = new(new(-22f, -22f, -55f), new(22f, 22f, -22f));
                ash.TurbulenceStrength = 25f;
                ash.InitialSize = new(new(3f, 3f, 3f), new(7.5f, 7.5f, 7.5f));
                ash.InitialColor = new(0.38f, 0.36f, 0.35f, 0.85f);

                var cinders = AddEmitter(doc, "GlowingCinders", cinderTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                cinders.SpawnRate = new(14f);
                cinders.SpawnShape = VfxSpawnShapeType.Box;
                cinders.ShapeDimensions = new(260f, 260f, 60f);
                cinders.ShapeOffset = new(0f, 0f, 200f);
                cinders.Lifetime = new(2.5f, 4.5f);
                cinders.InitialVelocity = new(new(-18f, -18f, -45f), new(18f, 18f, -15f));
                cinders.InitialSize = new(new(2.5f, 2.5f, 2.5f), new(5f, 5f, 5f));
                cinders.InitialColor = new(1f, 0.38f, 0.08f, 1f);
                cinders.EmissiveIntensity = 3.0f;
            }));

        Add(list, "Magma and Lava", "Lava fountains", "Erupting molten geyser spraying luminous lava arcs and sulfurous smoke.",
            Rgb(255, 105, 18), Rgb(255, 225, 80), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_LavaFountain", doc =>
            {
                var globTex = MakeTex(doc, "T_VFX_LavaGlob", ProceduralGeneratorType.SoftCircularMask, 128);
                var smokeTex = MakeTex(doc, "T_VFX_SulfurSmoke", ProceduralGeneratorType.Smoke, 128);

                var geyser = AddEmitter(doc, "MoltenJet", globTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                geyser.SpawnRate = new(75f);
                geyser.SpawnShape = VfxSpawnShapeType.Cone;
                geyser.ShapeRadius = 14f;
                geyser.ConeAngleDegrees = 18f;
                geyser.Lifetime = new(1.4f, 2.1f);
                geyser.InitialVelocity = new(new(-55f, -55f, 260f), new(55f, 55f, 380f));
                geyser.Gravity = -390f;
                geyser.InitialSize = new(new(10f, 10f, 10f), new(22f, 22f, 22f));
                geyser.ColorOverLife = LavaColorGradient();
                geyser.EmissiveIntensity = 3.8f;

                var smoke = AddEmitter(doc, "HeatSmoke", smokeTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                smoke.SpawnRate = new(18f);
                smoke.SpawnShape = VfxSpawnShapeType.Cylinder;
                smoke.ShapeRadius = 25f;
                smoke.Lifetime = new(2.4f, 4.0f);
                smoke.InitialVelocity = new(new(-24f, -24f, 75f), new(24f, 24f, 130f));
                smoke.InitialSize = new(new(40f, 40f, 40f), new(80f, 80f, 80f));
                smoke.InitialColor = new(0.28f, 0.22f, 0.18f, 0.45f);
            }));

        Add(list, "Magma and Lava", "Rising embers", "Dense column of superheated magma embers rising briskly in updrafts.",
            Rgb(255, 90, 20), Rgb(255, 205, 60), ProceduralGeneratorType.Sparks,
            game => BuildSingleOrMulti(game, "FX_RisingEmbers", doc =>
            {
                var sparkTex = MakeTex(doc, "T_VFX_MagmaEmber", ProceduralGeneratorType.Sparks, 64);
                var e = AddEmitter(doc, "RisingEmbers", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(52f);
                e.SpawnShape = VfxSpawnShapeType.Cylinder;
                e.ShapeRadius = 75f;
                e.ShapeHeight = 12f;
                e.Lifetime = new(2.0f, 3.8f);
                e.InitialVelocity = new(new(-20f, -20f, 70f), new(20f, 20f, 150f));
                e.TurbulenceStrength = 55f;
                e.InitialSize = new(new(3f, 3f, 3f), new(7f, 7f, 7f));
                e.ColorOverLife = LavaColorGradient();
                e.EmissiveIntensity = 3.8f;
            }));

        Add(list, "Magma and Lava", "Heat distortion", "Shimmering refractive heat haze rising above hot surfaces.",
            Rgb(255, 175, 110), Rgb(220, 120, 80), ProceduralGeneratorType.DistortionMap,
            game => BuildSingleOrMulti(game, "FX_HeatDistortion", doc =>
            {
                var distTex = MakeTex(doc, "T_VFX_HeatDistort", ProceduralGeneratorType.DistortionMap, 256);
                var e = AddEmitter(doc, "HeatHaze", distTex, VfxMaterialPresetKind.HeatDistortion, VfxBlendMode.Translucent);
                e.Material.DistortionTextureId = distTex.Id;
                e.SpawnRate = new(16f);
                e.SpawnShape = VfxSpawnShapeType.Cylinder;
                e.ShapeRadius = 45f;
                e.Lifetime = new(1.2f, 2.0f);
                e.InitialVelocity = new(new(-10f, -10f, 55f), new(10f, 10f, 95f));
                e.InitialSize = new(new(40f, 40f, 40f), new(75f, 75f, 75f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.7f, 1.8f);
                e.InitialColor = new(1f, 0.85f, 0.7f, 0.28f);
            }));

        // ============================================================
        // 6. EXPLOSIONS (8)
        // ============================================================
        Add(list, "Explosions", "Small explosions", "Punchy grenade-scale blast with flash, fireball, sparks, and smoke.",
            Rgb(255, 130, 30), Rgb(255, 240, 150), ProceduralGeneratorType.Flames,
            game => BuildExplosionPreset(game, "FX_SmallExplosion", scale: 0.7f, includeDebris: false, electrical: false));

        Add(list, "Explosions", "Large explosions", "Full multi-layered explosion: flash, fireball, shockwave, sparks, debris, smoke, and embers.",
            Rgb(255, 95, 20), Rgb(255, 225, 110), ProceduralGeneratorType.Flames,
            game => BuildExplosionPreset(game, "FX_LargeExplosion", scale: 1.45f, includeDebris: true, electrical: false));

        Add(list, "Explosions", "Fireballs", "Rolling expanding sphere of incandescent fire and billowing flames.",
            Rgb(255, 115, 22), Rgb(255, 235, 120), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_Fireball", doc =>
            {
                var flameTex = MakeTex(doc, "T_VFX_Fireball", ProceduralGeneratorType.Flames, 256);
                var e = AddEmitter(doc, "FireballCore", flameTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                e.SpawnRate = new(0f);
                e.Duration = 2.2f;
                e.Bursts.Add(new VfxBurstEvent(0f, 34, 28));
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 24f;
                e.Lifetime = new(0.85f, 1.45f);
                e.InitialVelocity = new(new(-80f, -80f, 20f), new(80f, 80f, 120f));
                e.RadialSpeed = 95f;
                e.Drag = 2.2f;
                e.InitialSize = new(new(48f, 48f, 48f), new(85f, 85f, 85f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.5f, 2.2f);
                e.ColorOverLife = FireColorGradient();
                e.EmissiveIntensity = 3.5f;
            }));

        Add(list, "Explosions", "Electrical explosions", "Overload detonation with cyan flash, plasma ring, and crackling arcs.",
            Rgb(80, 205, 255), Rgb(215, 245, 255), ProceduralGeneratorType.Sparks,
            game => BuildExplosionPreset(game, "FX_ElectricalExplosion", scale: 1.0f, includeDebris: false, electrical: true));

        Add(list, "Explosions", "Dust explosions", "Concussive earthen blast kicking up dense dirt plumes and debris.",
            Rgb(185, 152, 110), Rgb(225, 200, 165), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_DustExplosion", doc =>
            {
                var dustTex = MakeTex(doc, "T_VFX_DustBlast", ProceduralGeneratorType.Smoke, 256);
                var clodTex = MakeTex(doc, "T_VFX_BlastDebris", ProceduralGeneratorType.VoronoiPatterns, 128);

                var blast = AddEmitter(doc, "DustBlast", dustTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                blast.SpawnRate = new(0f);
                blast.Duration = 3.2f;
                blast.Bursts.Add(new VfxBurstEvent(0f, 40, 32));
                blast.SpawnShape = VfxSpawnShapeType.Sphere;
                blast.ShapeRadius = 28f;
                blast.Lifetime = new(1.6f, 2.8f);
                blast.InitialVelocity = new(new(-130f, -130f, 45f), new(130f, 130f, 190f));
                blast.Drag = 2.0f;
                blast.Gravity = -55f;
                blast.InitialSize = new(new(45f, 45f, 45f), new(88f, 88f, 88f));
                blast.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.5f, 2.6f);
                blast.InitialColor = new(0.72f, 0.60f, 0.44f, 0.68f);

                var debris = AddEmitter(doc, "DirtDebris", clodTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                debris.SpawnRate = new(0f);
                debris.Duration = 3.2f;
                debris.Bursts.Add(new VfxBurstEvent(0f, 35, 25));
                debris.Lifetime = new(1.0f, 1.9f);
                debris.InitialVelocity = new(new(-160f, -160f, 140f), new(160f, 160f, 320f));
                debris.Gravity = -480f;
                debris.InitialSize = new(new(4f, 4f, 4f), new(11f, 11f, 11f));
                debris.InitialColor = new(0.42f, 0.34f, 0.25f, 1f);
                debris.CollisionEnabled = true;
                debris.Bounce = 0.35f;
            }));

        Add(list, "Explosions", "Shockwaves", "Rapidly expanding pressure wave ring and bright flash core.",
            Rgb(255, 200, 120), Rgb(255, 250, 225), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_Shockwave", doc =>
            {
                var ringTex = MakeTex(doc, "T_VFX_ShockwaveRing", ProceduralGeneratorType.Rings, 256, edgeSoftness: 0.25f);
                var e = AddEmitter(doc, "ShockwaveRing", ringTex, VfxMaterialPresetKind.Additive, VfxBlendMode.Additive);
                e.SpawnRate = new(0f);
                e.Duration = 1.4f;
                e.Bursts.Add(new VfxBurstEvent(0f, 2));
                e.Lifetime = new(0.45f, 0.6f);
                e.InitialVelocity = new(Vector3.Zero);
                e.InitialSize = new(new(30f, 30f, 30f), new(35f, 35f, 35f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.25f, 10.5f);
                e.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                e.InitialColor = new(1f, 0.85f, 0.58f, 1f);
                e.EmissiveIntensity = 3.2f;
            }));

        Add(list, "Explosions", "Flying debris", "Ballistic shrapnel and rock fragments bouncing across the ground.",
            Rgb(145, 130, 115), Rgb(220, 145, 75), ProceduralGeneratorType.VoronoiPatterns,
            game => BuildSingleOrMulti(game, "FX_FlyingDebris", doc =>
            {
                var rockTex = MakeTex(doc, "T_VFX_Shrapnel", ProceduralGeneratorType.VoronoiPatterns, 128);
                var e = AddEmitter(doc, "Shrapnel", rockTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.SpawnRate = new(0f);
                e.Duration = 2.6f;
                e.Bursts.Add(new VfxBurstEvent(0f, 45, 35));
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 16f;
                e.Lifetime = new(1.4f, 2.5f);
                e.InitialVelocity = new(new(-220f, -220f, 160f), new(220f, 220f, 380f));
                e.Gravity = -520f;
                e.InitialSize = new(new(4f, 4f, 4f), new(12f, 12f, 12f));
                e.RotationSpeed = new(-4f, 4f);
                e.InitialColor = new(0.45f, 0.42f, 0.39f, 1f);
                e.CollisionEnabled = true;
                e.Bounce = 0.45f;
                e.MaxCollisions = 4;
            }));

        Add(list, "Explosions", "Lingering explosion smoke", "Dark post-detonation smoke column slowly curling skyward.",
            Rgb(78, 74, 72), Rgb(140, 132, 125), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_LingeringSmoke", doc =>
            {
                var smokeTex = MakeTex(doc, "T_VFX_LingeringSmoke", ProceduralGeneratorType.Smoke, 256);
                var e = AddEmitter(doc, "PostBlastSmoke", smokeTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(16f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 48f;
                e.Lifetime = new(4.5f, 7.5f);
                e.InitialVelocity = new(new(-20f, -20f, 28f), new(20f, 20f, 65f));
                e.Drag = 0.65f;
                e.TurbulenceStrength = 20f;
                e.InitialSize = new(new(55f, 55f, 55f), new(95f, 95f, 95f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.8f, 2.5f);
                e.InitialColor = new(0.18f, 0.17f, 0.16f, 0.65f);
            }));

        // ============================================================
        // 7. SMOKE AND ATMOSPHERE (8)
        // ============================================================
        Add(list, "Smoke and Atmosphere", "Light smoke", "Delicate pale wisp of smoke drifting upward.",
            Rgb(195, 200, 205), Rgb(230, 232, 235), ProceduralGeneratorType.Smoke,
            game => BuildSmokePreset(game, "FX_LightSmoke", new(0.80f, 0.82f, 0.85f, 0.32f), 14f, 45f, 34f));

        Add(list, "Smoke and Atmosphere", "Thick smoke", "Dense churning gray smoke column with strong expansion.",
            Rgb(115, 118, 122), Rgb(165, 168, 172), ProceduralGeneratorType.Smoke,
            game => BuildSmokePreset(game, "FX_ThickSmoke", new(0.42f, 0.43f, 0.45f, 0.65f), 26f, 70f, 58f));

        Add(list, "Smoke and Atmosphere", "Black smoke", "Oily black industrial or burning-fuel smoke billowing upward.",
            Rgb(52, 50, 50), Rgb(95, 90, 88), ProceduralGeneratorType.Smoke,
            game => BuildSmokePreset(game, "FX_BlackSmoke", new(0.10f, 0.10f, 0.10f, 0.78f), 28f, 82f, 62f));

        Add(list, "Smoke and Atmosphere", "Steam", "Pressurized white steam jet venting and rapidly dispersing.",
            Rgb(225, 235, 245), Rgb(250, 252, 255), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_Steam", doc =>
            {
                var steamTex = MakeTex(doc, "T_VFX_Steam", ProceduralGeneratorType.Smoke, 256);
                var e = AddEmitter(doc, "SteamVent", steamTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(34f);
                e.SpawnShape = VfxSpawnShapeType.Cone;
                e.ShapeRadius = 6f;
                e.ConeAngleDegrees = 14f;
                e.Lifetime = new(0.9f, 1.5f);
                e.InitialVelocity = new(new(-18f, -18f, 150f), new(18f, 18f, 230f));
                e.Drag = 1.8f;
                e.InitialSize = new(new(16f, 16f, 16f), new(28f, 28f, 28f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.5f, 3.2f);
                e.InitialColor = new(0.94f, 0.96f, 0.98f, 0.42f);
            }));

        Add(list, "Smoke and Atmosphere", "Ground fog", "Low blanket of dense atmospheric fog hugging the floor.",
            Rgb(175, 190, 205), Rgb(215, 225, 235), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_GroundFog", doc =>
            {
                var fogTex = MakeTex(doc, "T_VFX_GroundFog", ProceduralGeneratorType.Clouds, 256);
                var e = AddEmitter(doc, "GroundFog", fogTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(10f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(340f, 340f, 24f);
                e.ShapeOffset = new(0f, 0f, 24f);
                e.Lifetime = new(6.0f, 9.5f);
                e.InitialVelocity = new(new(-14f, -10f, 0f), new(22f, 10f, 4f));
                e.InitialSize = new(new(110f, 110f, 110f), new(175f, 175f, 175f));
                e.InitialColor = new(0.78f, 0.84f, 0.90f, 0.22f);
            }));

        Add(list, "Smoke and Atmosphere", "Rising fog", "Eerie tendrils of cool fog ascending slowly from vents or water.",
            Rgb(165, 185, 205), Rgb(210, 225, 240), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_RisingFog", doc =>
            {
                var fogTex = MakeTex(doc, "T_VFX_RisingFog", ProceduralGeneratorType.Clouds, 256);
                var e = AddEmitter(doc, "RisingFog", fogTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(12f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(240f, 240f, 20f);
                e.Lifetime = new(5.0f, 8.0f);
                e.InitialVelocity = new(new(-10f, -10f, 18f), new(10f, 10f, 38f));
                e.TurbulenceStrength = 14f;
                e.InitialSize = new(new(85f, 85f, 85f), new(145f, 145f, 145f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.8f, 1.7f);
                e.InitialColor = new(0.74f, 0.83f, 0.92f, 0.22f);
            }));

        Add(list, "Smoke and Atmosphere", "Atmospheric haze", "Subtle large-scale aerial haze adding depth to open spaces.",
            Rgb(160, 180, 210), Rgb(205, 220, 240), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_AtmosphericHaze", doc =>
            {
                var hazeTex = MakeTex(doc, "T_VFX_Haze", ProceduralGeneratorType.SoftCircularMask, 256, edgeSoftness: 0.85f);
                var e = AddEmitter(doc, "HazeLayers", hazeTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(5f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(420f, 420f, 220f);
                e.ShapeOffset = new(0f, 0f, 120f);
                e.Lifetime = new(7.0f, 11.0f);
                e.InitialVelocity = new(new(-6f, -6f, -2f), new(10f, 6f, 4f));
                e.InitialSize = new(new(180f, 180f, 180f), new(280f, 280f, 280f));
                e.InitialColor = new(0.70f, 0.80f, 0.92f, 0.14f);
            }));

        Add(list, "Smoke and Atmosphere", "Clouds", "Volumetric-style drifting sky clouds built from soft billowy puffs.",
            Rgb(225, 232, 242), Rgb(250, 252, 255), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_Clouds", doc =>
            {
                var cloudTex = MakeTex(doc, "T_VFX_CloudPuff", ProceduralGeneratorType.Clouds, 256);
                var e = AddEmitter(doc, "CloudBank", cloudTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                e.SpawnRate = new(6f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(360f, 240f, 70f);
                e.ShapeOffset = new(0f, 0f, 180f);
                e.Lifetime = new(8.0f, 12.0f);
                e.InitialVelocity = new(new(12f, -4f, -2f), new(24f, 4f, 2f));
                e.InitialSize = new(new(130f, 100f, 130f), new(220f, 160f, 220f));
                e.InitialColor = new(0.95f, 0.97f, 1.0f, 0.34f);
            }));

        // ============================================================
        // 8. SNOW AND ICE (6)
        // ============================================================
        Add(list, "Snow and Ice", "Light snowfall", "Gentle drifting snowflakes floating slowly to the ground.",
            Rgb(215, 238, 255), Rgb(250, 253, 255), ProceduralGeneratorType.Stars,
            game => BuildSnowPreset(game, "FX_LightSnowfall", rate: 65f, speedDown: -42f, windX: 12f, turb: 24f));

        Add(list, "Snow and Ice", "Heavy snowfall", "Thick winter snow shower with abundant fluttering flakes.",
            Rgb(200, 230, 255), Rgb(245, 252, 255), ProceduralGeneratorType.Stars,
            game => BuildSnowPreset(game, "FX_HeavySnowfall", rate: 190f, speedDown: -75f, windX: 35f, turb: 38f));

        Add(list, "Snow and Ice", "Blizzards", "Fierce whiteout gale combining howling snow streaks and freezing mist.",
            Rgb(185, 222, 250), Rgb(240, 250, 255), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_Blizzard", doc =>
            {
                var flakeTex = MakeTex(doc, "T_VFX_BlizzardFlake", ProceduralGeneratorType.SoftCircularMask, 64);
                var mistTex = MakeTex(doc, "T_VFX_BlizzardMist", ProceduralGeneratorType.Clouds, 256);

                var flakes = AddEmitter(doc, "DrivingSnow", flakeTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                flakes.SpawnRate = new(320f);
                flakes.MaxParticles = 1400;
                flakes.SpawnShape = VfxSpawnShapeType.Box;
                flakes.ShapeDimensions = new(120f, 340f, 240f);
                flakes.ShapeOffset = new(-200f, 0f, 140f);
                flakes.Lifetime = new(1.2f, 2.0f);
                flakes.InitialVelocity = new(new(240f, -45f, -120f), new(360f, 45f, -60f));
                flakes.Wind = new(120f, 20f, 0f);
                flakes.TurbulenceStrength = 65f;
                flakes.InitialSize = new(new(2.5f, 2.5f, 2.5f), new(6f, 6f, 6f));
                flakes.InitialColor = new(0.92f, 0.97f, 1f, 0.85f);

                var mist = AddEmitter(doc, "SnowSquall", mistTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                mist.SpawnRate = new(22f);
                mist.SpawnShape = VfxSpawnShapeType.Box;
                mist.ShapeDimensions = new(80f, 320f, 160f);
                mist.ShapeOffset = new(-180f, 0f, 90f);
                mist.Lifetime = new(1.8f, 2.8f);
                mist.InitialVelocity = new(new(190f, -25f, -20f), new(280f, 25f, 15f));
                mist.InitialSize = new(new(85f, 85f, 85f), new(155f, 155f, 155f));
                mist.InitialColor = new(0.88f, 0.95f, 1f, 0.34f);
            }));

        Add(list, "Snow and Ice", "Blowing snow", "Low spindrift snow streaming swiftly over frozen terrain.",
            Rgb(210, 236, 255), Rgb(245, 252, 255), ProceduralGeneratorType.Smoke,
            game => BuildSingleOrMulti(game, "FX_BlowingSnow", doc =>
            {
                var snowTex = MakeTex(doc, "T_VFX_Spindrift", ProceduralGeneratorType.Smoke, 128);
                var e = AddEmitter(doc, "Spindrift", snowTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(45f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(50f, 260f, 26f);
                e.ShapeOffset = new(-180f, 0f, 18f);
                e.Lifetime = new(1.4f, 2.2f);
                e.InitialVelocity = new(new(180f, -20f, -6f), new(260f, 20f, 18f));
                e.Wind = new(90f, 12f, 0f);
                e.InitialSize = new(new(28f, 28f, 28f), new(62f, 62f, 62f));
                e.InitialColor = new(0.92f, 0.97f, 1f, 0.38f);
            }));

        Add(list, "Snow and Ice", "Ice particles", "Glittering crystalline ice shards and sparkling frost motes.",
            Rgb(135, 225, 255), Rgb(220, 248, 255), ProceduralGeneratorType.Stars,
            game => BuildSingleOrMulti(game, "FX_IceParticles", doc =>
            {
                var shardTex = MakeTex(doc, "T_VFX_IceShard", ProceduralGeneratorType.Stars, 128, scale: 6f, edgeSoftness: 0.25f);
                var e = AddEmitter(doc, "IceShards", shardTex, VfxMaterialPresetKind.Additive, VfxBlendMode.Additive);
                e.SpawnRate = new(42f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 60f;
                e.Lifetime = new(1.4f, 2.6f);
                e.InitialVelocity = new(new(-35f, -35f, -15f), new(35f, 35f, 45f));
                e.Gravity = -85f;
                e.InitialSize = new(new(4f, 4f, 4f), new(10f, 10f, 10f));
                e.RotationSpeed = new(-1.8f, 1.8f);
                e.InitialColor = new(0.68f, 0.92f, 1f, 0.9f);
                e.EmissiveIntensity = 1.9f;
            }));

        Add(list, "Snow and Ice", "Frost effects", "Chilling cryo vapor sinking downward with sparkling frost crystals.",
            Rgb(110, 210, 255), Rgb(210, 245, 255), ProceduralGeneratorType.Clouds,
            game => BuildSingleOrMulti(game, "FX_FrostEffect", doc =>
            {
                var mistTex = MakeTex(doc, "T_VFX_CryoMist", ProceduralGeneratorType.Clouds, 256);
                var starTex = MakeTex(doc, "T_VFX_FrostCrystal", ProceduralGeneratorType.Stars, 128, scale: 6f);

                var cryo = AddEmitter(doc, "CryoVapor", mistTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                cryo.SpawnRate = new(24f);
                cryo.SpawnShape = VfxSpawnShapeType.Sphere;
                cryo.ShapeRadius = 35f;
                cryo.ShapeOffset = new(0f, 0f, 45f);
                cryo.Lifetime = new(2.0f, 3.4f);
                cryo.InitialVelocity = new(new(-18f, -18f, -22f), new(18f, 18f, 8f));
                cryo.Gravity = -24f;
                cryo.InitialSize = new(new(38f, 38f, 38f), new(68f, 68f, 68f));
                cryo.InitialColor = new(0.65f, 0.90f, 1f, 0.35f);

                var crystals = AddEmitter(doc, "FrostSparkles", starTex, VfxMaterialPresetKind.Additive, VfxBlendMode.Additive);
                crystals.SpawnRate = new(26f);
                crystals.SpawnShape = VfxSpawnShapeType.Sphere;
                crystals.ShapeRadius = 45f;
                crystals.ShapeOffset = new(0f, 0f, 40f);
                crystals.Lifetime = new(1.2f, 2.2f);
                crystals.InitialVelocity = new(new(-15f, -15f, -18f), new(15f, 15f, 12f));
                crystals.InitialSize = new(new(3f, 3f, 3f), new(7f, 7f, 7f));
                crystals.InitialColor = new(0.75f, 0.95f, 1f, 1f);
                crystals.EmissiveIntensity = 2.4f;
            }));

        // ============================================================
        // 9. ELECTRICITY (5)
        // ============================================================
        Add(list, "Electricity", "Electrical arcs", "Crackling high-voltage electric arcs jumping between two points.",
            Rgb(105, 200, 255), Rgb(230, 248, 255), ProceduralGeneratorType.ElectricArc,
            game => BuildSingleOrMulti(game, "FX_ElectricalArc", doc =>
            {
                Vector3 target = new(160f, 0f, 20f);
                var sparkTex = MakeTex(doc, "T_VFX_ArcSpark", ProceduralGeneratorType.Sparks, 64);

                // A beam emitter shows one beam at a time in game, so each shape of the arc is an emitter
                void AddArc(string name, int seed, float kinks, float rate, VfxFloatProperty lifetime, float minWidth, float maxWidth, float glow)
                {
                    var tex = MakeTex(doc, $"T_VFX_Electric{name}", ProceduralGeneratorType.ElectricArc, 256, kinks, 0.3f);
                    tex.Layers[0].Seed = seed;
                    var arc = AddEmitter(doc, name, tex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                    arc.RenderMode = VfxCreatorRenderMode.Beam;
                    arc.SpawnRate = new(rate);
                    arc.Lifetime = lifetime;
                    arc.BeamTargetOffset = target;
                    arc.BeamInterpolationPoints = 12;
                    arc.BeamNoiseStrength = 3f;
                    arc.InitialSize = new(new(minWidth), new(maxWidth));
                    arc.ColorOverLife = VfxColorProperty.FromGradient(
                        new(0f, 0.55f, 0.85f, 1f, 1f),
                        new(0.35f, 0.35f, 0.72f, 1f, 0.8f),
                        new(1f, 0.16f, 0.42f, 1f, 0.15f));
                    arc.OpacityOverLife = new(1f);
                    arc.SizeOverLife = new(Vector3.One);
                    arc.EmissiveIntensity = glow;
                }
                AddArc("ArcMain", 11, 4f, 8f, new(0.125f, 0.2f), 34f, 52f, 1.3f);
                AddArc("ArcFork", 47, 6f, 5f, new(0.2f, 0.26f), 44f, 72f, 0.8f);
                AddArc("ArcFlicker", 29, 9f, 11f, new(0.09f, 0.13f), 22f, 60f, 0.7f);

                void AddSparks(string name, Vector3 position)
                {
                    var sparks = AddEmitter(doc, name, sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                    sparks.SpawnRate = new(32f);
                    sparks.SpawnShape = VfxSpawnShapeType.Point;
                    sparks.ShapeOffset = position;
                    sparks.Lifetime = new(0.25f, 0.55f);
                    sparks.InitialVelocity = new(new(-80f, -80f, 20f), new(80f, 80f, 120f));
                    sparks.Gravity = -320f;
                    sparks.InitialSize = new(new(2.5f), new(5f));
                    sparks.InitialColor = new(0.45f, 0.8f, 1f, 1f);
                    sparks.EmissiveIntensity = 1.5f;
                }
                AddSparks("ContactSparks", Vector3.Zero);
                AddSparks("TargetSparks", target);
            }));

        Add(list, "Electricity", "Lightning", "Vertical high-intensity lightning bolt strike with flash and spark burst.",
            Rgb(150, 215, 255), Rgb(255, 255, 255), ProceduralGeneratorType.ElectricArc,
            game => BuildSingleOrMulti(game, "FX_Lightning", doc =>
            {
                var boltTex = MakeTex(doc, "T_VFX_LightningBolt", ProceduralGeneratorType.ElectricArc, 256, 6f, 0.3f);
                var flashTex = MakeTex(doc, "T_VFX_LightningFlash", ProceduralGeneratorType.RadialGradient, 128);

                var bolt = AddEmitter(doc, "MainBolt", boltTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                bolt.RenderMode = VfxCreatorRenderMode.Beam;
                bolt.SpawnRate = new(0f);
                // (the previews give every beam at least one particle a second, which this hides in the strike)
                bolt.Duration = 1f;
                bolt.Bursts.Add(new VfxBurstEvent(0f, 3));
                bolt.Bursts.Add(new VfxBurstEvent(0.08f, 2));
                // A beam starts at the effect's origin, where the flash is
                bolt.BeamTargetOffset = new(0f, 0f, 320f);
                bolt.BeamInterpolationPoints = 22;
                bolt.BeamNoiseStrength = 6f;
                bolt.Lifetime = new(0.14f, 0.24f);
                bolt.InitialSize = new(new(70f), new(120f));
                bolt.SizeOverLife = new(Vector3.One);
                bolt.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                bolt.InitialColor = new(0.55f, 0.80f, 1f, 1f);
                bolt.EmissiveIntensity = 2.0f;

                var flash = AddEmitter(doc, "ImpactFlash", flashTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                flash.SpawnRate = new(0f);
                flash.Duration = 1f;
                flash.Bursts.Add(new VfxBurstEvent(0f, 2));
                flash.Lifetime = new(0.18f, 0.26f);
                flash.InitialVelocity = new(Vector3.Zero);
                flash.InitialSize = new(new(140f, 140f, 140f), new(180f, 180f, 180f));
                flash.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                flash.InitialColor = new(0.80f, 0.94f, 1f, 1f);
                flash.EmissiveIntensity = 4.5f;
            }));

        Add(list, "Electricity", "Electrical sparks", "Hot welding-like spark shower bouncing vigorously off surfaces.",
            Rgb(255, 225, 130), Rgb(140, 215, 255), ProceduralGeneratorType.Sparks,
            game => BuildSingleOrMulti(game, "FX_ElectricalSparks", doc =>
            {
                var sparkTex = MakeTex(doc, "T_VFX_SparkStreak", ProceduralGeneratorType.Streaks, 128);
                var e = AddEmitter(doc, "Sparks", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(75f);
                e.SpawnShape = VfxSpawnShapeType.Cone;
                e.ConeAngleDegrees = 38f;
                e.Lifetime = new(0.55f, 1.25f);
                e.InitialVelocity = new(new(-130f, -130f, 80f), new(130f, 130f, 240f));
                e.Gravity = -460f;
                e.RenderMode = VfxCreatorRenderMode.DirectionAlignedSprite;
                e.ScreenAlignment = VfxScreenAlignment.Velocity;
                e.InitialSize = new(new(2f, 12f, 2f), new(3.5f, 22f, 3.5f));
                e.InitialColor = RangeColor(new(1f, 0.85f, 0.45f, 1f), new(0.65f, 0.90f, 1f, 1f));
                e.EmissiveIntensity = 4.0f;
                e.CollisionEnabled = true;
                e.Bounce = 0.6f;
                e.MaxCollisions = 4;
            }));

        Add(list, "Electricity", "Electrical discharges", "Intermittent radial bursts of static arcs and charged plasma particles.",
            Rgb(95, 195, 255), Rgb(185, 230, 255), ProceduralGeneratorType.Sparks,
            game => BuildSingleOrMulti(game, "FX_ElectricalDischarge", doc =>
            {
                var sparkTex = MakeTex(doc, "T_VFX_DischargeSpark", ProceduralGeneratorType.Sparks, 128);
                var ringTex = MakeTex(doc, "T_VFX_DischargeRing", ProceduralGeneratorType.Rings, 128);

                var burst = AddEmitter(doc, "StaticBurst", sparkTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                burst.SpawnRate = new(8f);
                burst.Duration = 1.8f;
                burst.Bursts.Add(new VfxBurstEvent(0.1f, 32, 22));
                burst.SpawnShape = VfxSpawnShapeType.Sphere;
                burst.ShapeRadius = 18f;
                burst.Lifetime = new(0.25f, 0.55f);
                burst.InitialVelocity = new(new(-160f, -160f, -80f), new(160f, 160f, 160f));
                burst.RadialSpeed = 120f;
                burst.Drag = 3.0f;
                burst.InitialSize = new(new(4f, 4f, 4f), new(9f, 9f, 9f));
                burst.InitialColor = new(0.45f, 0.86f, 1f, 1f);
                burst.EmissiveIntensity = 4.0f;

                var pulse = AddEmitter(doc, "StaticPulse", ringTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                pulse.SpawnRate = new(0f);
                pulse.Duration = 1.8f;
                pulse.Bursts.Add(new VfxBurstEvent(0.1f, 1));
                pulse.Lifetime = new(0.35f, 0.45f);
                pulse.InitialVelocity = new(Vector3.Zero);
                pulse.InitialSize = new(new(18f, 18f, 18f), new(22f, 22f, 22f));
                pulse.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.3f, 5.5f);
                pulse.InitialColor = new(0.50f, 0.88f, 1f, 0.9f);
                pulse.EmissiveIntensity = 3.4f;
            }));

        Add(list, "Electricity", "Power surges", "High-energy rhythmic surge pulses radiating from overloaded conduits.",
            Rgb(115, 220, 255), Rgb(255, 250, 210), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_PowerSurge", doc =>
            {
                var ringTex = MakeTex(doc, "T_VFX_SurgeRing", ProceduralGeneratorType.Rings, 256);
                var glowTex = MakeTex(doc, "T_VFX_SurgeGlow", ProceduralGeneratorType.RadialGradient, 128);

                var rings = AddEmitter(doc, "SurgeRings", ringTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                rings.SpawnRate = new(4f);
                rings.Lifetime = new(0.55f, 0.75f);
                rings.InitialVelocity = new(Vector3.Zero);
                rings.InitialSize = new(new(20f, 20f, 20f), new(26f, 26f, 26f));
                rings.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.4f, 6.2f);
                rings.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                rings.InitialColor = new(0.45f, 0.88f, 1f, 1f);
                rings.EmissiveIntensity = 3.8f;

                var core = AddEmitter(doc, "SurgeCore", glowTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                core.SpawnRate = new(16f);
                core.Lifetime = new(0.35f, 0.55f);
                core.InitialVelocity = new(Vector3.Zero);
                core.InitialSize = new(new(45f, 45f, 45f), new(70f, 70f, 70f));
                core.EmissiveOverLife.ApplyCurvePreset(VfxCurvePresetKind.Pulse, 0.4f, 1.5f);
                core.InitialColor = new(0.75f, 0.94f, 1f, 0.9f);
                core.EmissiveIntensity = 3.2f;
            }));

        // ============================================================
        // 10. SCIENCE FICTION (11)
        // ============================================================
        Add(list, "Science Fiction", "Biotic fields", "Mass Effect-inspired swirling cobalt-violet biotic aura with orbiting motes.",
            Rgb(95, 130, 255), Rgb(175, 115, 255), ProceduralGeneratorType.Turbulence,
            game => BuildSingleOrMulti(game, "FX_BioticField", doc =>
            {
                var auraTex = MakeTex(doc, "T_VFX_BioticAura", ProceduralGeneratorType.Turbulence, 256);
                var moteTex = MakeTex(doc, "T_VFX_BioticMote", ProceduralGeneratorType.Sparks, 64);

                var aura = AddEmitter(doc, "BioticSwirl", auraTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                aura.SpawnRate = new(24f);
                aura.SpawnShape = VfxSpawnShapeType.Sphere;
                aura.ShapeRadius = 48f;
                aura.SurfaceOnly = true;
                aura.Lifetime = new(1.2f, 2.0f);
                aura.InitialVelocity = new(new(-12f, -12f, 12f), new(12f, 12f, 32f));
                aura.OrbitRadius = 22f;
                aura.OrbitSpeed = 0.85f;
                aura.InitialSize = new(new(32f, 32f, 32f), new(56f, 56f, 56f));
                aura.ColorOverLife = VfxColorProperty.FromGradient(
                    new(0f, 0.35f, 0.55f, 1f, 0f),
                    new(0.25f, 0.42f, 0.50f, 1f, 0.85f),
                    new(0.75f, 0.65f, 0.32f, 1f, 0.65f),
                    new(1f, 0.25f, 0.15f, 0.85f, 0f));
                aura.EmissiveIntensity = 3.2f;

                var motes = AddEmitter(doc, "BioticMotes", moteTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                motes.SpawnRate = new(45f);
                motes.SpawnShape = VfxSpawnShapeType.Sphere;
                motes.ShapeRadius = 56f;
                motes.Lifetime = new(1.0f, 1.8f);
                motes.OrbitRadius = 18f;
                motes.OrbitSpeed = 1.4f;
                motes.InitialVelocity = new(new(-15f, -15f, 18f), new(15f, 15f, 50f));
                motes.InitialSize = new(new(3f, 3f, 3f), new(7f, 7f, 7f));
                motes.InitialColor = new(0.58f, 0.78f, 1f, 1f);
                motes.EmissiveIntensity = 4.0f;
            }));

        Add(list, "Science Fiction", "Energy barriers", "Shimmering hexagonal/cellular sci-fi forcefield wall.",
            Rgb(65, 195, 255), Rgb(160, 240, 255), ProceduralGeneratorType.VoronoiPatterns,
            game => BuildSingleOrMulti(game, "FX_EnergyBarrier", doc =>
            {
                var hexTex = MakeTex(doc, "T_VFX_BarrierCell", ProceduralGeneratorType.VoronoiPatterns, 256, scale: 6f);
                var e = AddEmitter(doc, "BarrierField", hexTex, VfxMaterialPresetKind.Hologram, VfxBlendMode.Additive);
                e.SpawnRate = new(20f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(180f, 8f, 120f);
                e.ShapeOffset = new(0f, 0f, 70f);
                e.Lifetime = new(1.2f, 2.0f);
                e.InitialVelocity = new(new(-4f, 0f, 8f), new(4f, 0f, 22f));
                e.InitialSize = new(new(38f, 38f, 38f), new(62f, 62f, 62f));
                e.InitialColor = new(0.25f, 0.78f, 1f, 0.65f);
                e.EmissiveIntensity = 2.6f;
            }));

        Add(list, "Science Fiction", "Shield impacts", "Kinetic barrier hit ripple with bright flash and deflected sparks.",
            Rgb(95, 215, 255), Rgb(255, 195, 95), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_ShieldImpact", doc =>
            {
                var ringTex = MakeTex(doc, "T_VFX_ShieldRipple", ProceduralGeneratorType.WaterRipples, 256, scale: 3f);
                var sparkTex = MakeTex(doc, "T_VFX_ShieldSpark", ProceduralGeneratorType.Sparks, 64);

                var ripple = AddEmitter(doc, "ShieldRipple", ringTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                ripple.SpawnRate = new(0f);
                ripple.Duration = 1.2f;
                ripple.Bursts.Add(new VfxBurstEvent(0f, 2));
                ripple.Lifetime = new(0.35f, 0.5f);
                ripple.InitialVelocity = new(Vector3.Zero);
                ripple.InitialSize = new(new(25f, 25f, 25f), new(30f, 30f, 30f));
                ripple.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.35f, 4.5f);
                ripple.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                ripple.InitialColor = new(0.35f, 0.85f, 1f, 1f);
                ripple.EmissiveIntensity = 3.8f;

                var sparks = AddEmitter(doc, "DeflectedSparks", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                sparks.SpawnRate = new(0f);
                sparks.Duration = 1.2f;
                sparks.Bursts.Add(new VfxBurstEvent(0f, 26, 18));
                sparks.Lifetime = new(0.25f, 0.55f);
                sparks.InitialVelocity = new(new(-130f, -130f, -40f), new(130f, 130f, 140f));
                sparks.InitialSize = new(new(3f, 3f, 3f), new(6f, 6f, 6f));
                sparks.InitialColor = new(0.65f, 0.92f, 1f, 1f);
                sparks.EmissiveIntensity = 3.6f;
            }));

        Add(list, "Science Fiction", "Holographic particles", "Crisp omni-tool orange or cyan holographic scan particles.",
            Rgb(255, 148, 45), Rgb(80, 215, 255), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_HolographicParticles", doc =>
            {
                var holoTex = MakeTex(doc, "T_VFX_HoloGlyph", ProceduralGeneratorType.Rings, 128, edgeSoftness: 0.15f);
                var e = AddEmitter(doc, "HoloNodes", holoTex, VfxMaterialPresetKind.Hologram, VfxBlendMode.Additive);
                e.SpawnRate = new(34f);
                e.SpawnShape = VfxSpawnShapeType.Cylinder;
                e.ShapeRadius = 42f;
                e.ShapeHeight = 90f;
                e.ShapeOffset = new(0f, 0f, 55f);
                e.Lifetime = new(1.2f, 2.2f);
                e.InitialVelocity = new(new(-4f, -4f, 16f), new(4f, 4f, 38f));
                e.InitialSize = new(new(4f, 4f, 4f), new(10f, 10f, 10f));
                e.EmissiveOverLife.ApplyCurvePreset(VfxCurvePresetKind.Flicker, 0.45f, 1.3f);
                e.InitialColor = new(1f, 0.56f, 0.12f, 0.95f);
                e.EmissiveIntensity = 2.8f;
            }));

        Add(list, "Science Fiction", "Energy orbs", "Luminous contained plasma sphere with orbiting energy rings.",
            Rgb(115, 175, 255), Rgb(230, 245, 255), ProceduralGeneratorType.RadialGradient,
            game => BuildSingleOrMulti(game, "FX_EnergyOrb", doc =>
            {
                var coreTex = MakeTex(doc, "T_VFX_OrbCore", ProceduralGeneratorType.RadialGradient, 128);
                var ringTex = MakeTex(doc, "T_VFX_OrbRing", ProceduralGeneratorType.Rings, 128);

                var core = AddEmitter(doc, "CoreGlow", coreTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                core.SpawnRate = new(14f);
                core.Lifetime = new(0.6f, 0.9f);
                core.InitialVelocity = new(Vector3.Zero);
                core.InitialSize = new(new(42f, 42f, 42f), new(56f, 56f, 56f));
                core.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Pulse, 0.85f, 1.15f);
                core.InitialColor = new(0.45f, 0.78f, 1f, 1f);
                core.EmissiveIntensity = 4.0f;

                var shells = AddEmitter(doc, "OrbitingRings", ringTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                shells.SpawnRate = new(24f);
                shells.SpawnShape = VfxSpawnShapeType.Sphere;
                shells.ShapeRadius = 24f;
                shells.SurfaceOnly = true;
                shells.Lifetime = new(0.8f, 1.4f);
                shells.OrbitRadius = 16f;
                shells.OrbitSpeed = 1.8f;
                shells.InitialVelocity = new(Vector3.Zero);
                shells.InitialSize = new(new(8f, 8f, 8f), new(16f, 16f, 16f));
                shells.InitialColor = new(0.70f, 0.92f, 1f, 0.9f);
                shells.EmissiveIntensity = 3.5f;
            }));

        Add(list, "Science Fiction", "Energy beams", "Sustained directed-energy laser/particle beam with focal flare.",
            Rgb(255, 75, 110), Rgb(255, 220, 235), ProceduralGeneratorType.EnergyBeam,
            game => BuildSingleOrMulti(game, "FX_EnergyBeam", doc =>
            {
                Vector3 target = new(240f, 0f, 0f);
                var beamTex = MakeTex(doc, "T_VFX_EnergyBeam", ProceduralGeneratorType.EnergyBeam, 256, 6f);
                var flareTex = MakeTex(doc, "T_VFX_BeamFlare", ProceduralGeneratorType.Sparks, 128);

                // One beam after another: a beam emitter shows one at a time in game
                void AddBeam(string name, float width, VfxColorProperty color, float glow)
                {
                    var beam = AddEmitter(doc, name, beamTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                    beam.RenderMode = VfxCreatorRenderMode.Beam;
                    beam.SpawnRate = new(10f);
                    beam.Lifetime = new(0.1f);
                    beam.BeamTargetOffset = target;
                    beam.BeamInterpolationPoints = 10;
                    beam.BeamNoiseStrength = 0f;
                    beam.InitialSize = new(new(width * 0.92f), new(width * 1.08f));
                    beam.InitialColor = color;
                    beam.OpacityOverLife = new(1f);
                    beam.SizeOverLife = new(Vector3.One);
                    beam.EmissiveIntensity = glow;
                }
                AddBeam("LaserBeam", 30f, new(1f, 0.08f, 0.22f, 1f), 0.5f);
                AddBeam("BeamCore", 8f, new(1f, 0.55f, 0.65f, 1f), 0.4f);

                void AddFlare(string name, Vector3 position, float minSize, float maxSize)
                {
                    var flare = AddEmitter(doc, name, flareTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                    flare.SpawnShape = VfxSpawnShapeType.Point;
                    flare.ShapeOffset = position;
                    flare.SpawnRate = new(20f);
                    flare.Lifetime = new(0.15f, 0.25f);
                    flare.InitialVelocity = new(Vector3.Zero);
                    flare.InitialSize = new(new(minSize), new(maxSize));
                    flare.InitialColor = new(1f, 0.2f, 0.36f, 1f);
                    flare.EmissiveIntensity = 0.6f;
                }
                AddFlare("MuzzleFlare", Vector3.Zero, 34f, 50f);
                AddFlare("ImpactFlare", target, 42f, 64f);
            }));

        Add(list, "Science Fiction", "Plasma", "Superheated swirling violet-cyan plasma stream with crackling hot core.",
            Rgb(175, 95, 255), Rgb(95, 230, 255), ProceduralGeneratorType.Turbulence,
            game => BuildSingleOrMulti(game, "FX_Plasma", doc =>
            {
                var plasmaTex = MakeTex(doc, "T_VFX_Plasma", ProceduralGeneratorType.Turbulence, 256);
                var e = AddEmitter(doc, "PlasmaStream", plasmaTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                e.SpawnRate = new(55f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 16f;
                e.Lifetime = new(0.75f, 1.3f);
                e.InitialVelocity = new(new(-30f, -30f, 35f), new(30f, 30f, 90f));
                e.TurbulenceStrength = 48f;
                e.InitialSize = new(new(18f, 18f, 18f), new(36f, 36f, 36f));
                e.ColorOverLife = VfxColorProperty.FromGradient(
                    new(0f, 0.65f, 0.95f, 1f, 0f),
                    new(0.2f, 0.45f, 0.85f, 1f, 1f),
                    new(0.65f, 0.72f, 0.25f, 1f, 0.85f),
                    new(1f, 0.35f, 0.08f, 0.75f, 0f));
                e.EmissiveIntensity = 3.8f;
            }));

        Add(list, "Science Fiction", "Engine exhaust", "Starship ion-drive plume with glowing shock diamonds and wake trail.",
            Rgb(70, 175, 255), Rgb(215, 242, 255), ProceduralGeneratorType.RadialGradient,
            game => BuildSingleOrMulti(game, "FX_EngineExhaust", doc =>
            {
                var plumeTex = MakeTex(doc, "T_VFX_IonPlume", ProceduralGeneratorType.RadialGradient, 128);
                var e = AddEmitter(doc, "IonPlume", plumeTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                e.SpawnRate = new(110f);
                e.SpawnShape = VfxSpawnShapeType.Ring;
                e.ShapeRadius = 14f;
                e.ShapeInnerRadius = 2f;
                e.Lifetime = new(0.28f, 0.45f);
                e.InitialVelocity = new(new(-380f, -14f, -14f), new(-280f, 14f, 14f));
                e.InitialSize = new(new(24f, 24f, 24f), new(34f, 34f, 34f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Shrink, 0.15f, 1.1f);
                e.ColorOverLife = VfxColorProperty.FromGradient(
                    new(0f, 0.88f, 0.96f, 1f, 1f),
                    new(0.35f, 0.30f, 0.72f, 1f, 0.9f),
                    new(1f, 0.08f, 0.28f, 0.95f, 0f));
                e.EmissiveIntensity = 4.2f;
            }));

        Add(list, "Science Fiction", "Thruster effects", "Focused maneuvering thruster jet with fiery core and exhaust vapor.",
            Rgb(255, 165, 65), Rgb(145, 215, 255), ProceduralGeneratorType.Flames,
            game => BuildSingleOrMulti(game, "FX_Thruster", doc =>
            {
                var jetTex = MakeTex(doc, "T_VFX_ThrusterJet", ProceduralGeneratorType.Flames, 128);
                var e = AddEmitter(doc, "ThrusterCone", jetTex, VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
                e.SpawnRate = new(90f);
                e.SpawnShape = VfxSpawnShapeType.Cone;
                e.ShapeRadius = 8f;
                e.ConeAngleDegrees = 8f;
                e.Lifetime = new(0.22f, 0.36f);
                e.InitialVelocity = new(new(-12f, -12f, -340f), new(12f, 12f, -240f));
                e.InitialSize = new(new(14f, 14f, 14f), new(22f, 22f, 22f));
                e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.6f, 1.8f);
                e.ColorOverLife = VfxColorProperty.FromGradient(
                    new(0f, 0.85f, 0.95f, 1f, 1f),
                    new(0.25f, 1f, 0.72f, 0.28f, 0.95f),
                    new(1f, 0.95f, 0.25f, 0.05f, 0f));
                e.EmissiveIntensity = 3.8f;
            }));

        Add(list, "Science Fiction", "Teleportation effects", "Ascending luminous spiral column and dematerializing flash rings.",
            Rgb(95, 235, 220), Rgb(180, 145, 255), ProceduralGeneratorType.Streaks,
            game => BuildSingleOrMulti(game, "FX_Teleportation", doc =>
            {
                var streakTex = MakeTex(doc, "T_VFX_TeleportStreak", ProceduralGeneratorType.Streaks, 128);
                var ringTex = MakeTex(doc, "T_VFX_TeleportRing", ProceduralGeneratorType.Rings, 128);

                var streaks = AddEmitter(doc, "WarpStreaks", streakTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                streaks.SpawnRate = new(80f);
                streaks.SpawnShape = VfxSpawnShapeType.Cylinder;
                streaks.ShapeRadius = 38f;
                streaks.ShapeHeight = 140f;
                streaks.ShapeOffset = new(0f, 0f, 70f);
                streaks.SurfaceOnly = true;
                streaks.Lifetime = new(0.6f, 1.1f);
                streaks.InitialVelocity = new(new(-8f, -8f, 95f), new(8f, 8f, 180f));
                streaks.OrbitRadius = 12f;
                streaks.OrbitSpeed = 1.6f;
                streaks.RenderMode = VfxCreatorRenderMode.DirectionAlignedSprite;
                streaks.ScreenAlignment = VfxScreenAlignment.Velocity;
                streaks.InitialSize = new(new(3f, 22f, 3f), new(5f, 38f, 5f));
                streaks.InitialColor = new(0.35f, 0.95f, 0.90f, 1f);
                streaks.EmissiveIntensity = 3.6f;

                var rings = AddEmitter(doc, "ScanRings", ringTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                rings.SpawnRate = new(5f);
                rings.Lifetime = new(0.9f, 1.1f);
                rings.InitialVelocity = new(new(0f, 0f, 145f));
                rings.InitialSize = new(new(78f, 78f, 78f), new(86f, 86f, 86f));
                rings.InitialColor = new(0.62f, 0.85f, 1f, 0.9f);
                rings.EmissiveIntensity = 3.2f;
            }));

        Add(list, "Science Fiction", "Energy shockwaves", "Expanding sci-fi plasma shockwave dome and energy sparks.",
            Rgb(80, 190, 255), Rgb(180, 110, 255), ProceduralGeneratorType.Rings,
            game => BuildSingleOrMulti(game, "FX_EnergyShockwave", doc =>
            {
                var ringTex = MakeTex(doc, "T_VFX_EnergyRing", ProceduralGeneratorType.Rings, 256, edgeSoftness: 0.2f);
                var sparkTex = MakeTex(doc, "T_VFX_WaveSpark", ProceduralGeneratorType.Sparks, 64);

                var ring = AddEmitter(doc, "PlasmaRing", ringTex, VfxMaterialPresetKind.Energy, VfxBlendMode.Additive);
                ring.SpawnRate = new(0f);
                ring.Duration = 1.6f;
                ring.Bursts.Add(new VfxBurstEvent(0f, 2));
                ring.Lifetime = new(0.55f, 0.7f);
                ring.InitialVelocity = new(Vector3.Zero);
                ring.InitialSize = new(new(28f, 28f, 28f), new(34f, 34f, 34f));
                ring.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.25f, 11.5f);
                ring.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                ring.ColorOverLife = VfxColorProperty.FromGradient(
                    new(0f, 0.85f, 0.96f, 1f, 1f),
                    new(0.4f, 0.32f, 0.75f, 1f, 0.9f),
                    new(1f, 0.65f, 0.25f, 1f, 0f));
                ring.EmissiveIntensity = 4.2f;

                var sparks = AddEmitter(doc, "WaveSparks", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                sparks.SpawnRate = new(0f);
                sparks.Duration = 1.6f;
                sparks.Bursts.Add(new VfxBurstEvent(0f, 40, 30));
                sparks.SpawnShape = VfxSpawnShapeType.Ring;
                sparks.ShapeRadius = 24f;
                sparks.Lifetime = new(0.5f, 0.95f);
                sparks.RadialSpeed = 240f;
                sparks.Drag = 2.4f;
                sparks.InitialSize = new(new(4f, 4f, 4f), new(8f, 8f, 8f));
                sparks.InitialColor = new(0.55f, 0.88f, 1f, 1f);
                sparks.EmissiveIntensity = 3.6f;
            }));

        // ============================================================
        // 11. MISCELLANEOUS (7)
        // ============================================================
        Add(list, "Miscellaneous", "Floating magical particles", "Shimmering arcane starlight particles swirling gently upward.",
            Rgb(185, 130, 255), Rgb(255, 225, 130), ProceduralGeneratorType.Stars,
            game => BuildSingleOrMulti(game, "FX_MagicalParticles", doc =>
            {
                var starTex = MakeTex(doc, "T_VFX_MagicStar", ProceduralGeneratorType.Stars, 128, scale: 4f);
                var e = AddEmitter(doc, "ArcaneMotes", starTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(34f);
                e.SpawnShape = VfxSpawnShapeType.Cylinder;
                e.ShapeRadius = 75f;
                e.ShapeHeight = 90f;
                e.ShapeOffset = new(0f, 0f, 55f);
                e.Lifetime = new(2.2f, 4.0f);
                e.InitialVelocity = new(new(-12f, -12f, 12f), new(12f, 12f, 36f));
                e.OrbitRadius = 16f;
                e.OrbitSpeed = 0.45f;
                e.TurbulenceStrength = 18f;
                e.InitialSize = new(new(4f, 4f, 4f), new(11f, 11f, 11f));
                e.EmissiveOverLife.ApplyCurvePreset(VfxCurvePresetKind.Pulse, 0.5f, 1.6f);
                e.InitialColor = RangeColor(new(0.72f, 0.48f, 1f, 1f), new(1f, 0.88f, 0.48f, 1f));
                e.EmissiveIntensity = 3.2f;
            }));

        Add(list, "Miscellaneous", "Glowing motes", "Soft firefly-like luminescent orbs bobbing in quiet spaces.",
            Rgb(180, 255, 145), Rgb(255, 245, 165), ProceduralGeneratorType.RadialGradient,
            game => BuildSingleOrMulti(game, "FX_GlowingMotes", doc =>
            {
                var orbTex = MakeTex(doc, "T_VFX_GlowMote", ProceduralGeneratorType.RadialGradient, 64);
                var e = AddEmitter(doc, "Fireflies", orbTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
                e.SpawnRate = new(18f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(240f, 240f, 140f);
                e.ShapeOffset = new(0f, 0f, 80f);
                e.Lifetime = new(3.5f, 6.0f);
                e.InitialVelocity = new(new(-16f, -16f, -8f), new(16f, 16f, 14f));
                e.TurbulenceStrength = 28f;
                e.InitialSize = new(new(3f, 3f, 3f), new(7f, 7f, 7f));
                e.EmissiveOverLife.ApplyCurvePreset(VfxCurvePresetKind.Pulse, 0.25f, 1.5f);
                e.InitialColor = RangeColor(new(0.68f, 1f, 0.52f, 1f), new(1f, 0.94f, 0.55f, 1f));
                e.EmissiveIntensity = 3.0f;
            }));

        Add(list, "Miscellaneous", "Insects", "Swarm of darting gnats or moths buzzing around a focal point.",
            Rgb(195, 175, 130), Rgb(235, 220, 180), ProceduralGeneratorType.SoftCircularMask,
            game => BuildSingleOrMulti(game, "FX_Insects", doc =>
            {
                var bugTex = MakeTex(doc, "T_VFX_Insect", ProceduralGeneratorType.SoftCircularMask, 64, edgeSoftness: 0.3f);
                var e = AddEmitter(doc, "InsectSwarm", bugTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(32f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 55f;
                e.ShapeOffset = new(0f, 0f, 85f);
                e.Lifetime = new(2.5f, 4.5f);
                e.InitialVelocity = new(new(-45f, -45f, -25f), new(45f, 45f, 25f));
                e.OrbitRadius = 26f;
                e.OrbitSpeed = 1.6f;
                e.TurbulenceStrength = 75f;
                e.TurbulenceFrequency = 4.5f;
                e.InitialSize = new(new(4.5f, 4.5f, 4.5f), new(8.5f, 8.5f, 8.5f));
                e.InitialColor = new(0.68f, 0.58f, 0.42f, 0.95f);
            }));

        Add(list, "Miscellaneous", "Confetti", "Festive multi-colored paper confetti fluttering down in bursts.",
            Rgb(255, 95, 145), Rgb(95, 215, 255), ProceduralGeneratorType.OpacityMask,
            game => BuildSingleOrMulti(game, "FX_Confetti", doc =>
            {
                var rectTex = MakeTex(doc, "T_VFX_ConfettiPiece", ProceduralGeneratorType.SoftCircularMask, 64, edgeSoftness: 0.08f);
                var e = AddEmitter(doc, "ConfettiBurst", rectTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.SpawnRate = new(45f);
                e.Bursts.Add(new VfxBurstEvent(0f, 75, 55));
                e.SpawnShape = VfxSpawnShapeType.Cone;
                e.ShapeRadius = 14f;
                e.ConeAngleDegrees = 35f;
                e.Lifetime = new(3.0f, 5.2f);
                e.InitialVelocity = new(new(-85f, -85f, 120f), new(85f, 85f, 240f));
                e.Gravity = -95f;
                e.Drag = 1.4f;
                e.TurbulenceStrength = 45f;
                e.InitialSize = new(new(3.5f, 6f, 3.5f), new(6f, 10f, 6f));
                e.RotationSpeed = new(-3.5f, 3.5f);
                e.InitialColor = RangeColor(new(1f, 0.22f, 0.45f, 1f), new(0.25f, 0.88f, 1f, 1f));
                e.CollisionEnabled = true;
                e.StopOnCollision = true;
            }));

        Add(list, "Miscellaneous", "Falling debris", "Overhead structural chunks and masonry falling with dust trails.",
            Rgb(135, 130, 125), Rgb(180, 172, 162), ProceduralGeneratorType.VoronoiPatterns,
            game => BuildSingleOrMulti(game, "FX_FallingDebris", doc =>
            {
                var rockTex = MakeTex(doc, "T_VFX_DebrisChunk", ProceduralGeneratorType.VoronoiPatterns, 128);
                var e = AddEmitter(doc, "FallingChunks", rockTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.SpawnRate = new(16f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(180f, 180f, 20f);
                e.ShapeOffset = new(0f, 0f, 260f);
                e.Lifetime = new(1.2f, 2.2f);
                e.InitialVelocity = new(new(-25f, -25f, -35f), new(25f, 25f, 0f));
                e.Gravity = -480f;
                e.InitialSize = new(new(5f, 5f, 5f), new(14f, 14f, 14f));
                e.RotationSpeed = new(-3f, 3f);
                e.InitialColor = new(0.46f, 0.44f, 0.42f, 1f);
                e.CollisionEnabled = true;
                e.Bounce = 0.38f;
                e.MaxCollisions = 3;
            }));

        Add(list, "Vegetation", "3D flower petals", "Curved petal meshes that tumble as they fall.",
            Rgb(245, 165, 200), Rgb(255, 220, 235), ProceduralGeneratorType.PetalSilhouette,
            game => BuildSingleOrMulti(game, "FX_FlowerPetalMeshes", doc =>
            {
                var petalTex = MakeTex(doc, "T_VFX_PetalMesh", ProceduralGeneratorType.PetalSilhouette, 128, edgeSoftness: 0.2f);
                var e = AddEmitter(doc, "PetalMeshes", petalTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.Material.IsUnlit = true;
                e.Material.TwoSided = true;
                e.Material.EmissiveIntensity = 1f;
                e.RenderMode = VfxCreatorRenderMode.Mesh;
                e.MeshShape.Shape = VfxMeshShape.Petal;
                e.MeshRotation = new(Vector3.Zero, Vector3.One);
                e.MeshRotationRate = new(new Vector3(-0.35f), new Vector3(0.35f));
                e.SpawnRate = new(14f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(260f, 260f, 20f);
                e.ShapeOffset = new(0f, 0f, 200f);
                e.Lifetime = new(3f, 5f);
                e.InitialVelocity = new(new(-20f, -20f, -42f), new(20f, 20f, -24f));
                e.InitialSize = new(new(10f, 10f, 10f), new(18f, 18f, 18f));
                e.InitialColor = RangeColor(new(0.98f, 0.70f, 0.82f, 1f), new(1f, 0.92f, 0.96f, 1f));
            }));

        Add(list, "Miscellaneous", "Tumbling rocks", "Solid rock meshes thrown up and falling back down.",
            Rgb(120, 112, 104), Rgb(165, 156, 146), ProceduralGeneratorType.VoronoiPatterns,
            game => BuildSingleOrMulti(game, "FX_TumblingRocks", doc =>
            {
                var rockTex = MakeTex(doc, "T_VFX_RockSurface", ProceduralGeneratorType.Turbulence, 128);
                rockTex.Layers[0].AlphaMode = TextureAlphaMode.SolidOpaque;
                // Mottled, without going down to black
                rockTex.Layers[0].Contrast = 0.6f;
                rockTex.Layers[0].Brightness = 0.3f;
                var e = AddEmitter(doc, "RockMeshes", rockTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                e.RenderMode = VfxCreatorRenderMode.Mesh;
                e.MeshShape.Shape = VfxMeshShape.Rock;
                e.MeshRotation = new(Vector3.Zero, Vector3.One);
                e.MeshRotationRate = new(new Vector3(-0.9f), new Vector3(0.9f));
                e.SpawnRate = new(12f);
                e.SpawnShape = VfxSpawnShapeType.Sphere;
                e.ShapeRadius = 20f;
                e.Lifetime = new(1.4f, 2.2f);
                e.InitialVelocity = new(new(-70f, -70f, 230f), new(70f, 70f, 330f));
                e.Gravity = -280f;
                e.InitialSize = new(new(8f, 8f, 8f), new(20f, 20f, 20f));
                e.InitialColor = RangeColor(new(0.6f, 0.56f, 0.52f, 1f), new(0.9f, 0.85f, 0.79f, 1f));
            }));

        Add(list, "Miscellaneous", "Ash", "Soft gray ash flakes drifting gently across scorched environments.",
            Rgb(155, 152, 148), Rgb(205, 202, 198), ProceduralGeneratorType.OpacityMask,
            game => BuildSingleOrMulti(game, "FX_Ash", doc =>
            {
                var ashTex = MakeTex(doc, "T_VFX_AshFlake", ProceduralGeneratorType.OpacityMask, 128);
                var e = AddEmitter(doc, "Ash", ashTex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
                e.SpawnRate = new(50f);
                e.SpawnShape = VfxSpawnShapeType.Box;
                e.ShapeDimensions = new(260f, 260f, 60f);
                e.ShapeOffset = new(0f, 0f, 200f);
                e.Lifetime = new(4.0f, 7.0f);
                e.InitialVelocity = new(new(-18f, -18f, -32f), new(18f, 18f, -12f));
                e.Wind = new(16f, 5f, 0f);
                e.TurbulenceStrength = 22f;
                e.InitialSize = new(new(2.5f, 2.5f, 2.5f), new(6f, 6f, 6f));
                e.InitialColor = new(0.55f, 0.54f, 0.52f, 0.78f);
            }));

        Add(list, "Miscellaneous", "Ground impact effects", "Heavy slam impact with radial dust ring, cracked shockwave, and flying chunks.",
            Rgb(195, 165, 125), Rgb(255, 205, 130), ProceduralGeneratorType.Cracks,
            game => BuildSingleOrMulti(game, "FX_GroundImpact", doc =>
            {
                var dustTex = MakeTex(doc, "T_VFX_ImpactDust", ProceduralGeneratorType.Smoke, 256);
                var ringTex = MakeTex(doc, "T_VFX_ImpactRing", ProceduralGeneratorType.Rings, 256);
                var rockTex = MakeTex(doc, "T_VFX_ImpactRock", ProceduralGeneratorType.VoronoiPatterns, 128);

                var dustRing = AddEmitter(doc, "DustRing", dustTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
                dustRing.SpawnRate = new(0f);
                dustRing.Duration = 2.4f;
                dustRing.Bursts.Add(new VfxBurstEvent(0f, 34, 26));
                dustRing.SpawnShape = VfxSpawnShapeType.Ring;
                dustRing.ShapeRadius = 26f;
                dustRing.ShapeOffset = new(0f, 0f, 8f);
                dustRing.Lifetime = new(1.0f, 1.8f);
                dustRing.RadialSpeed = 140f;
                dustRing.InitialVelocity = new(new(-25f, -25f, 22f), new(25f, 25f, 65f));
                dustRing.Drag = 2.2f;
                dustRing.InitialSize = new(new(28f, 28f, 28f), new(52f, 52f, 52f));
                dustRing.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.5f, 2.2f);
                dustRing.InitialColor = new(0.70f, 0.60f, 0.48f, 0.62f);

                var shock = AddEmitter(doc, "ShockRing", ringTex, VfxMaterialPresetKind.Additive, VfxBlendMode.Additive);
                shock.SpawnRate = new(0f);
                shock.Duration = 2.4f;
                shock.Bursts.Add(new VfxBurstEvent(0f, 1));
                shock.ShapeOffset = new(0f, 0f, 4f);
                shock.Lifetime = new(0.35f, 0.45f);
                shock.InitialVelocity = new(Vector3.Zero);
                shock.InitialSize = new(new(28f, 28f, 28f), new(32f, 32f, 32f));
                shock.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.3f, 6.8f);
                shock.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
                shock.InitialColor = new(1f, 0.86f, 0.62f, 0.9f);
                shock.EmissiveIntensity = 2.4f;

                var chunks = AddEmitter(doc, "GroundChunks", rockTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                chunks.SpawnRate = new(0f);
                chunks.Duration = 2.4f;
                chunks.Bursts.Add(new VfxBurstEvent(0f, 28, 20));
                chunks.Lifetime = new(0.9f, 1.6f);
                chunks.InitialVelocity = new(new(-135f, -135f, 150f), new(135f, 135f, 300f));
                chunks.Gravity = -540f;
                chunks.InitialSize = new(new(4f, 4f, 4f), new(10f, 10f, 10f));
                chunks.RotationSpeed = new(-4f, 4f);
                chunks.InitialColor = new(0.45f, 0.40f, 0.34f, 1f);
                chunks.CollisionEnabled = true;
                chunks.Bounce = 0.4f;
            }));

        return list;
    }

    private static void Add(
        List<VfxPresetDescriptor> list,
        string category,
        string name,
        string description,
        Color accent,
        Color secondary,
        ProceduralGeneratorType thumbGen,
        Func<MEGame, VfxProjectDocument> factory)
    {
        string id = $"{category}:{name}".Replace(' ', '_').ToLowerInvariant();
        list.Add(new VfxPresetDescriptor(id, name, category, description, accent, secondary, thumbGen, false, game =>
        {
            var doc = factory(game);
            doc.SourcePresetName = name;
            return doc;
        }));
    }

    private static VfxProjectDocument BuildSingleOrMulti(MEGame game, string name, Action<VfxProjectDocument> configure)
    {
        var doc = new VfxProjectDocument
        {
            Name = name,
            TargetGame = game
        };
        configure(doc);
        return doc;
    }

    private static VfxProjectDocument BuildSmokePreset(MEGame game, string name, Vector4 color, float rate, float speedUp, float size)
    {
        return BuildSingleOrMulti(game, name, doc =>
        {
            var tex = MakeTex(doc, $"T_{name}", ProceduralGeneratorType.Smoke, 256);
            var e = AddEmitter(doc, "SmokeColumn", tex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
            e.SpawnRate = new(rate);
            e.SpawnShape = VfxSpawnShapeType.Cylinder;
            e.ShapeRadius = size * 0.45f;
            e.Lifetime = new(3.2f, 5.2f);
            e.InitialVelocity = new(new(-14f, -14f, speedUp * 0.7f), new(14f, 14f, speedUp * 1.25f));
            e.Drag = 0.45f;
            e.TurbulenceStrength = 18f;
            e.InitialSize = new(new(size, size, size), new(size * 1.55f, size * 1.55f, size * 1.55f));
            e.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.75f, 2.5f);
            e.InitialColor = new(color.X, color.Y, color.Z, color.W);
        });
    }

    private static VfxProjectDocument BuildSnowPreset(MEGame game, string name, float rate, float speedDown, float windX, float turb)
    {
        return BuildSingleOrMulti(game, name, doc =>
        {
            var tex = MakeTex(doc, $"T_{name}", ProceduralGeneratorType.Stars, 64, scale: 6f, edgeSoftness: 0.55f);
            var e = AddEmitter(doc, "Snowflakes", tex, VfxMaterialPresetKind.Translucent, VfxBlendMode.Translucent);
            e.SpawnRate = new(rate);
            e.MaxParticles = Math.Max(600, (int)(rate * 6));
            e.SpawnShape = VfxSpawnShapeType.Box;
            e.ShapeDimensions = new(320f, 320f, 40f);
            e.ShapeOffset = new(0f, 0f, 250f);
            e.Lifetime = new(4.0f, 6.5f);
            e.InitialVelocity = new(new(windX - 18f, -18f, speedDown * 1.2f), new(windX + 18f, 18f, speedDown * 0.75f));
            e.Wind = new(windX, 4f, 0f);
            e.TurbulenceStrength = turb;
            e.InitialSize = new(new(2.5f, 2.5f, 2.5f), new(5.5f, 5.5f, 5.5f));
            e.InitialColor = new(0.92f, 0.97f, 1f, 0.9f);
            e.CollisionEnabled = true;
            e.KillOnCollision = true;
        });
    }

    private static VfxProjectDocument BuildExplosionPreset(MEGame game, string name, float scale, bool includeDebris, bool electrical)
    {
        return BuildSingleOrMulti(game, name, doc =>
        {
            var flashTex = MakeTex(doc, $"T_{name}_Flash", ProceduralGeneratorType.RadialGradient, 128);
            var flameTex = MakeTex(doc, $"T_{name}_Fire", ProceduralGeneratorType.Flames, 256);
            var ringTex = MakeTex(doc, $"T_{name}_Ring", ProceduralGeneratorType.Rings, 256, edgeSoftness: 0.2f);
            var sparkTex = MakeTex(doc, $"T_{name}_Sparks", ProceduralGeneratorType.Sparks, 64);
            var smokeTex = MakeTex(doc, $"T_{name}_Smoke", ProceduralGeneratorType.Smoke, 256);

            // 1. Initial Flash
            var flash = AddEmitter(doc, "InitialFlash", flashTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
            flash.SpawnRate = new(0f);
            flash.Duration = 3.5f;
            flash.Bursts.Add(new VfxBurstEvent(0f, 2));
            flash.Lifetime = new(0.16f, 0.24f);
            flash.InitialVelocity = new(Vector3.Zero);
            flash.InitialSize = new(new(110f * scale), new(140f * scale));
            flash.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
            flash.InitialColor = electrical ? new(0.65f, 0.92f, 1f, 1f) : new(1f, 0.92f, 0.72f, 1f);
            flash.EmissiveIntensity = 5.0f;

            // 2. Expanding Fireball / Plasma Core
            var fireball = AddEmitter(doc, electrical ? "PlasmaCore" : "Fireball", flameTex,
                electrical ? VfxMaterialPresetKind.Energy : VfxMaterialPresetKind.Fire, VfxBlendMode.Additive);
            fireball.SpawnRate = new(0f);
            fireball.Duration = 3.5f;
            fireball.Bursts.Add(new VfxBurstEvent(0.02f, (int)(26 * scale), (int)(20 * scale)));
            fireball.SpawnShape = VfxSpawnShapeType.Sphere;
            fireball.ShapeRadius = 18f * scale;
            fireball.Lifetime = new(0.65f, 1.25f);
            fireball.RadialSpeed = 120f * scale;
            fireball.InitialVelocity = new(new(-60f * scale, -60f * scale, 20f), new(60f * scale, 60f * scale, 110f * scale));
            fireball.Drag = 2.4f;
            fireball.InitialSize = new(new(42f * scale), new(72f * scale));
            fireball.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.45f, 2.2f);
            fireball.ColorOverLife = electrical
                ? VfxColorProperty.FromGradient(new(0f, 0.85f, 0.98f, 1f, 1f), new(0.35f, 0.25f, 0.72f, 1f, 0.9f), new(1f, 0.1f, 0.2f, 0.8f, 0f))
                : FireColorGradient();
            fireball.EmissiveIntensity = 3.6f;

            // 3. Shockwave
            var shock = AddEmitter(doc, "Shockwave", ringTex, VfxMaterialPresetKind.Additive, VfxBlendMode.Additive);
            shock.SpawnRate = new(0f);
            shock.Duration = 3.5f;
            shock.Bursts.Add(new VfxBurstEvent(0.01f, 1));
            shock.Lifetime = new(0.4f, 0.55f);
            shock.InitialVelocity = new(Vector3.Zero);
            shock.InitialSize = new(new(28f * scale), new(32f * scale));
            shock.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.25f, 9.5f);
            shock.OpacityOverLife.ApplyCurvePreset(VfxCurvePresetKind.ExponentialDecay, 0f, 1f);
            shock.InitialColor = electrical ? new(0.45f, 0.88f, 1f, 1f) : new(1f, 0.78f, 0.42f, 1f);
            shock.EmissiveIntensity = 3.4f;

            // 4. Sparks
            var sparks = AddEmitter(doc, "Sparks", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
            sparks.SpawnRate = new(0f);
            sparks.Duration = 3.5f;
            sparks.Bursts.Add(new VfxBurstEvent(0.02f, (int)(45 * scale), (int)(32 * scale)));
            sparks.Lifetime = new(0.6f, 1.4f);
            sparks.InitialVelocity = new(new(-240f * scale, -240f * scale, 80f * scale), new(240f * scale, 240f * scale, 320f * scale));
            sparks.Gravity = -420f;
            sparks.InitialSize = new(new(3f), new(6.5f));
            sparks.InitialColor = electrical ? new(0.55f, 0.92f, 1f, 1f) : new(1f, 0.78f, 0.30f, 1f);
            sparks.EmissiveIntensity = 4.0f;
            sparks.CollisionEnabled = true;
            sparks.Bounce = 0.5f;

            // 5. Optional Flying Debris
            if (includeDebris)
            {
                var rockTex = MakeTex(doc, $"T_{name}_Debris", ProceduralGeneratorType.VoronoiPatterns, 128);
                var debris = AddEmitter(doc, "FlyingDebris", rockTex, VfxMaterialPresetKind.Masked, VfxBlendMode.Masked);
                debris.SpawnRate = new(0f);
                debris.Duration = 3.5f;
                debris.Bursts.Add(new VfxBurstEvent(0.02f, 30, 22));
                debris.Lifetime = new(1.2f, 2.2f);
                debris.InitialVelocity = new(new(-210f * scale, -210f * scale, 160f * scale), new(210f * scale, 210f * scale, 340f * scale));
                debris.Gravity = -500f;
                debris.InitialSize = new(new(4.5f), new(11f));
                debris.RotationSpeed = new(-4f, 4f);
                debris.InitialColor = new(0.32f, 0.29f, 0.27f, 1f);
                debris.CollisionEnabled = true;
                debris.Bounce = 0.4f;
            }

            // 6. Lingering Smoke
            var smoke = AddEmitter(doc, "ExplosionSmoke", smokeTex, VfxMaterialPresetKind.Smoke, VfxBlendMode.Translucent);
            smoke.SpawnRate = new(0f);
            smoke.Delay = 0.12f;
            smoke.Duration = 3.5f;
            smoke.Bursts.Add(new VfxBurstEvent(0.05f, (int)(26 * scale), (int)(20 * scale)));
            smoke.SpawnShape = VfxSpawnShapeType.Sphere;
            smoke.ShapeRadius = 26f * scale;
            smoke.Lifetime = new(2.2f, 3.8f);
            smoke.InitialVelocity = new(new(-75f * scale, -75f * scale, 35f), new(75f * scale, 75f * scale, 125f * scale));
            smoke.Drag = 1.6f;
            smoke.InitialSize = new(new(52f * scale), new(88f * scale));
            smoke.SizeOverLife.ApplyUniformCurvePreset(VfxCurvePresetKind.Grow, 0.65f, 2.4f);
            smoke.InitialColor = new(0.18f, 0.17f, 0.16f, 0.62f);

            // 7. Lingering Embers
            var embers = AddEmitter(doc, "LingeringEmbers", sparkTex, VfxMaterialPresetKind.Emissive, VfxBlendMode.Additive);
            embers.SpawnRate = new(14f * scale);
            embers.Delay = 0.2f;
            embers.Duration = 2.0f;
            embers.Loops = 1;
            embers.SpawnShape = VfxSpawnShapeType.Sphere;
            embers.ShapeRadius = 42f * scale;
            embers.Lifetime = new(1.6f, 3.2f);
            embers.InitialVelocity = new(new(-24f, -24f, 28f), new(24f, 24f, 72f));
            embers.TurbulenceStrength = 42f;
            embers.InitialSize = new(new(2.5f), new(5f));
            embers.InitialColor = electrical ? new(0.50f, 0.88f, 1f, 1f) : new(1f, 0.48f, 0.10f, 1f);
            embers.EmissiveIntensity = 3.5f;
        });
    }

    private static ProceduralTextureDocument MakeTex(
        VfxProjectDocument doc,
        string name,
        ProceduralGeneratorType gen,
        int resolution,
        float scale = 4f,
        float edgeSoftness = 0.4f)
    {
        var tex = ProceduralTextureDocument.CreateDefault(name, gen, resolution);
        if (tex.Layers.Count > 0)
        {
            tex.Layers[0].Scale = scale;
            tex.Layers[0].EdgeSoftness = edgeSoftness;
        }
        doc.Textures.Add(tex);
        return tex;
    }

    private static readonly string[] EmitterPalette =
    [
        "#FF4FA3FF", "#FFFF9442", "#FF68D68D", "#FFD672FF", "#FFFFD15C", "#FF5ED9E6", "#FFFF6E7A"
    ];

    private static VfxEmitterDocument AddEmitter(
        VfxProjectDocument doc,
        string name,
        ProceduralTextureDocument tex,
        VfxMaterialPresetKind matPreset,
        VfxBlendMode blendMode)
    {
        var emitter = new VfxEmitterDocument
        {
            Name = name,
            EditorColorHex = EmitterPalette[doc.Emitters.Count % EmitterPalette.Length],
            Material = new VfxMaterialAssignment
            {
                MaterialName = $"M_{doc.Name}_{name}",
                DiffuseTextureId = tex.Id
            }
        };
        emitter.Material.ApplyPresetDefaults(matPreset);
        emitter.Material.BlendMode = blendMode;
        doc.Emitters.Add(emitter);
        return emitter;
    }

    private static VfxColorProperty FireColorGradient() => VfxColorProperty.FromGradient(
        new(0f, 1f, 0.96f, 0.72f, 0f),
        new(0.15f, 1f, 0.74f, 0.22f, 1f),
        new(0.55f, 0.96f, 0.30f, 0.05f, 0.85f),
        new(1f, 0.35f, 0.04f, 0.01f, 0f));

    private static VfxColorProperty LavaColorGradient() => VfxColorProperty.FromGradient(
        new(0f, 1f, 0.90f, 0.45f, 1f),
        new(0.35f, 1f, 0.36f, 0.05f, 1f),
        new(0.8f, 0.62f, 0.08f, 0.01f, 0.85f),
        new(1f, 0.15f, 0.03f, 0.01f, 0f));

    private static VfxColorProperty RangeColor(Vector4 min, Vector4 max) => new()
    {
        Mode = VfxDistributionMode.UniformRange,
        R = (min.X + max.X) * 0.5f,
        G = (min.Y + max.Y) * 0.5f,
        B = (min.Z + max.Z) * 0.5f,
        A = (min.W + max.W) * 0.5f,
        MinR = min.X, MinG = min.Y, MinB = min.Z, MinA = min.W,
        MaxR = max.X, MaxG = max.Y, MaxB = max.Z, MaxA = max.W
    };

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
