using System;
using System.Collections.Generic;
using System.Linq;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Textures;

namespace LegendaryExplorer.Tools.VfxCreator.Randomization;

/// <summary>
/// Remembers the effect as it was before it was randomized, so trying more seeds or strengths always varies that original instead of
/// piling changes on changes. Editing the effect by hand makes the edited effect the new original.
/// </summary>
public sealed class VfxRandomizerSession
{
    private readonly HashSet<string> results = [];
    private VfxProjectDocument original;
    private Guid? scope;

    /// <summary>The seed of the last variation made, or null before the first.</summary>
    public int? LastSeed { get; private set; }

    /// <summary>Whether <paramref name="current"/> is a variation made here that hasn't been edited since.</summary>
    public bool IsVariation(VfxProjectDocument current)
        => original is not null && current is not null && results.Contains(Fingerprint(current));

    /// <summary>Whether randomizing with these options would replace the variation that's showing, rather than start a new one from it.</summary>
    public bool WouldReplace(VfxProjectDocument current, VfxRandomizerOptions options, Guid? selectedEmitterId)
        => ScopeOf(options, selectedEmitterId) == scope && IsVariation(current);

    private static Guid? ScopeOf(VfxRandomizerOptions options, Guid? selectedEmitterId) => options.SelectedEmitterOnly ? selectedEmitterId : null;

    public VfxProjectDocument Randomize(VfxProjectDocument current, VfxRandomizerOptions options, Guid? selectedEmitterId)
    {
        // Moving on to another emitter keeps what was done to the last one
        if (!WouldReplace(current, options, selectedEmitterId))
        {
            original = current.Clone();
            scope = ScopeOf(options, selectedEmitterId);
            results.Clear();
        }

        VfxProjectDocument result = VfxRandomizer.Randomize(original, options, selectedEmitterId);
        CopyUnrelatedState(current, result);
        results.Add(Fingerprint(result));
        LastSeed = options.Seed;
        return result;
    }

    /// <summary>Renaming, muting and preview options aren't part of the look: they don't make a new original, and a new variation keeps them.</summary>
    private static void CopyUnrelatedState(VfxProjectDocument from, VfxProjectDocument to)
    {
        to.Name = from.Name;
        to.DestinationGroup = from.DestinationGroup;
        to.TargetGame = from.TargetGame;
        to.EditingParticleSystemUIndex = from.EditingParticleSystemUIndex;
        to.PreviewSettings = from.PreviewSettings.Clone();
        to.MacroControls = from.MacroControls.Clone();
        foreach (ProceduralTextureDocument texture in to.Textures)
        {
            texture.SavedCopy = from.FindTexture(texture.Id)?.SavedCopy;
        }
        foreach (VfxEmitterDocument emitter in to.Emitters)
        {
            if (from.Emitters.FirstOrDefault(e => e.Id == emitter.Id) is not { } source) continue;
            emitter.Name = source.Name;
            emitter.MeshSavedCopy = source.MeshSavedCopy;
            emitter.Material.SavedCopy = source.Material.SavedCopy;
            emitter.IsEnabled = source.IsEnabled;
            emitter.IsSolo = source.IsSolo;
            emitter.IsMuted = source.IsMuted;
            emitter.EditorColorHex = source.EditorColorHex;
        }
    }

    private static string Fingerprint(VfxProjectDocument document)
    {
        VfxProjectDocument copy = document.Clone();
        var neutral = new VfxProjectDocument();
        copy.Name = neutral.Name;
        copy.DestinationGroup = neutral.DestinationGroup;
        copy.TargetGame = neutral.TargetGame;
        copy.EditingParticleSystemUIndex = null;
        copy.PreviewSettings = neutral.PreviewSettings;
        copy.MacroControls = neutral.MacroControls;
        foreach (VfxEmitterDocument emitter in copy.Emitters)
        {
            emitter.Name = "Emitter";
            emitter.IsEnabled = true;
            emitter.IsSolo = emitter.IsMuted = false;
            emitter.EditorColorHex = null;
        }
        return copy.ToJson();
    }
}
