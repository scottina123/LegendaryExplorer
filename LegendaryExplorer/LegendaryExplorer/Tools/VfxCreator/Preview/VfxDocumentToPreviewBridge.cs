using System.Collections.Generic;
using System.Linq;
using LegendaryExplorer.Tools.AssetDatabase.VFXPreview;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Serialization;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.Tools.VfxCreator.Preview;

/// <param name="EmitterMap">The emitter that each one in the definition was made from</param>
public sealed record VfxPreviewBuildResult(
    VfxPreviewDefinition Definition,
    IReadOnlyDictionary<VfxEmitterDefinition, VfxEmitterDocument> EmitterMap,
    IReadOnlyList<string> ApproximationWarnings);

/// <summary>
/// Reads a <see cref="VfxProjectDocument"/> as the other VFX previews read a saved effect: the particle system that saving would write is written to a
/// package in memory, and read from there by <see cref="ParticleSystemSourceAdapter"/>.
/// </summary>
public static class VfxDocumentToPreviewBridge
{
    /// <summary>The emitters' materials and meshes are left out (see <see cref="VfxPreviewAssets"/>).</summary>
    /// <param name="package">The package the effect is saved to. It isn't changed</param>
    public static VfxPreviewBuildResult BuildPreviewDefinition(VfxProjectDocument document, IMEPackage package = null)
        => BuildPreviewDefinition(document, package?.Game ?? document.TargetGame, null);

    internal static VfxPreviewBuildResult BuildPreviewDefinition(VfxProjectDocument document, MEGame game, VfxPreviewAssets assets)
    {
        bool anySolo = document.Emitters.Any(e => e.IsSolo && e.IsEnabled);
        List<VfxEmitterDocument> shown = document.Emitters.Where(e => e.IsEnabled && !e.IsMuted && (e.IsSolo || !anySolo)).ToList();

        var warnings = new List<string>(VfxGameCapabilities.ForGame(game).GetUnsupportedFeatureNotes(document));
        List<VfxEmitterDocument> written = [.. shown];
        IMEPackage target = assets?.BringModules(written, warnings) ?? MEPackageHandler.CreateMemoryEmptyPackage("VfxPreview.pcc", game);
        VfxPreviewDefinition definition = new ParticleSystemSourceAdapter().CreateDefinition(VfxPackageGenerator.CreatePreviewSystem(target, document, written));

        return new VfxPreviewBuildResult(definition, definition.Emitters.Zip(shown).ToDictionary(pair => pair.First, pair => pair.Second), warnings);
    }
}
