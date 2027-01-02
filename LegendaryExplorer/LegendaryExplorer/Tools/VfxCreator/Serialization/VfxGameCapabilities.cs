using System.Collections.Generic;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.Serialization;

/// <summary>
/// Describes game-specific particle system, distribution, texture, and material compilation capabilities
/// across ME1/ME2/ME3, LE1/LE2/LE3/LMP, and UDK.
/// </summary>
public sealed class VfxGameCapabilities
{
    public MEGame Game { get; }
    public bool UsesRwDistributions { get; }
    public bool CanCompileCustomMaterials { get; }
    public bool SupportsBC7Textures { get; }
    public bool SupportsMeshParticles { get; }
    public bool SupportsBeamEmitters { get; }
    public bool SupportsTrailEmitters { get; }
    public bool SupportsRibbonEmitters { get; }
    public bool SupportsSubUVMovie { get; }
    public bool SupportsCollision { get; }
    public bool SupportsOrbit { get; }
    public bool SupportsSoftParticles { get; }

    private VfxGameCapabilities(MEGame game)
    {
        Game = game;
        UsesRwDistributions = game is MEGame.ME3 or MEGame.LE1 or MEGame.LE2 or MEGame.LE3;
        CanCompileCustomMaterials = game.IsLEGame();
        SupportsBC7Textures = game.IsLEGame();
        SupportsMeshParticles = true;
        SupportsBeamEmitters = true;
        SupportsTrailEmitters = true;
        SupportsRibbonEmitters = game is MEGame.ME3 or MEGame.LE3 or MEGame.UDK;
        SupportsSubUVMovie = game is not MEGame.ME1;
        SupportsCollision = true;
        SupportsOrbit = true;
        SupportsSoftParticles = game is not MEGame.ME1;
    }

    public static VfxGameCapabilities ForGame(MEGame game) => new(game);

    public bool IsRenderModeSupported(VfxCreatorRenderMode mode, out string reason)
    {
        reason = null;
        if (mode == VfxCreatorRenderMode.Ribbon && !SupportsRibbonEmitters)
        {
            reason = $"{Game} does not natively support ParticleModuleTypeDataRibbon; falls back to Trail2.";
            return false;
        }
        return true;
    }

    public IReadOnlyList<string> GetUnsupportedFeatureNotes(VfxProjectDocument doc)
    {
        var notes = new List<string>();
        if (!CanCompileCustomMaterials)
        {
            notes.Add($"Custom HLSL particle material compilation is available for Legendary Edition (LE1/LE2/LE3). For {Game}, assign an existing package material or create a MaterialInstanceConstant from a stock parent.");
        }

        foreach (VfxEmitterDocument emitter in doc.Emitters)
        {
            if (!IsRenderModeSupported(emitter.RenderMode, out string reason))
            {
                notes.Add($"{emitter.Name}: {reason}");
            }
            if (emitter.Material.BlendMode == VfxBlendMode.ModulateAndAdd && Game != MEGame.UDK)
            {
                notes.Add($"{emitter.Name}: {Game} has no Modulate And Add blend mode; the generated material uses Additive instead.");
            }
            if (emitter.SpawnShape == VfxSpawnShapeType.MeshSurface && string.IsNullOrWhiteSpace(emitter.MeshSurfaceAssetPath))
            {
                notes.Add($"{emitter.Name}: Mesh Surface spawn shape requires a StaticMesh/SkeletalMesh asset path; preview approximates using a bounding sphere.");
            }
            if (emitter.Material.PresetKind == VfxMaterialPresetKind.HeatDistortion || emitter.Material.DistortionStrength > 0.01f)
            {
                notes.Add($"{emitter.Name}: Heat distortion bends what is behind it in game, which the preview does not show.");
            }
        }

        return notes;
    }
}
