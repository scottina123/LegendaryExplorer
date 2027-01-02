using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using LegendaryExplorer.Tools.VfxCreator.Models;
using LegendaryExplorer.Tools.VfxCreator.Randomization;

namespace LegendaryExplorer.Tools.VfxCreator.UI;

public partial class VfxCreatorWindow
{
    // The next VFX Creator window starts with the settings the last one was closed with
    private static VfxRandomizerOptions lastRandomizerOptions = new();

    private readonly VfxRandomizerSession randomizerSession = new();
    private readonly DispatcherTimer randomizerTimer;
    private bool randomizerScopeChanged;

    public VfxRandomizerOptions RandomizerOptions { get; } = lastRandomizerOptions.Clone();

    private void Randomize_Click(object sender, RoutedEventArgs e)
    {
        // A seed that was typed in hasn't been used yet, so it isn't replaced
        if (RandomizerOptions.NewSeedEachTime && randomizerSession.LastSeed == RandomizerOptions.Seed)
        {
            RandomizerOptions.Seed = VfxRandomizerOptions.NewSeed();
        }
        ApplyRandomizer();
    }

    private void RandomizerNewSeed_Click(object sender, RoutedEventArgs e) => RandomizerOptions.Seed = VfxRandomizerOptions.NewSeed();

    private void RandomizerOptions_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VfxRandomizerOptions.NewSeedEachTime)) return;
        // Starting the timer again forgets nothing: one other setting among the changes is enough to apply them
        bool scopeOnly = e.PropertyName == nameof(VfxRandomizerOptions.SelectedEmitterOnly);
        randomizerScopeChanged = scopeOnly && (randomizerScopeChanged || !randomizerTimer.IsEnabled);
        // Waits for a slider to rest, so a drag is one undo step
        randomizerTimer.Stop();
        randomizerTimer.Start();
    }

    private void RandomizerTimer_Tick(object sender, EventArgs e)
    {
        randomizerTimer.Stop();
        // A changed setting shows right away, whether or not the button was used first. Only choosing what to apply it to waits for the button,
        // or ticking 'Selected emitter only' would put a second variation on top of the first.
        if (randomizerScopeChanged && !randomizerSession.WouldReplace(document, RandomizerOptions, selectedEmitter?.Id)) return;
        ApplyRandomizer();
    }

    private void ApplyRandomizer()
    {
        randomizerTimer.Stop();
        if (document is null) return;
        if (RandomizerOptions.SelectedEmitterOnly && selectedEmitter is null)
        {
            StatusText.Text = "Select an emitter to randomize, or turn off 'Selected emitter only'.";
            return;
        }

        VfxProjectDocument before = document;
        ApplyUndoSnapshot(randomizerSession.Randomize(before, RandomizerOptions, selectedEmitter?.Id));
        RecordUndo($"Randomize (seed {RandomizerOptions.Seed})", null, before);
        StatusText.Text = RandomizerOptions.AnyCategory
            ? $"Randomized {(RandomizerOptions.SelectedEmitterOnly ? $"'{selectedEmitter?.Name}'" : "the effect")} with seed {RandomizerOptions.Seed} at {RandomizerOptions.Strength:P0} strength."
            : "Nothing to randomize: tick at least one thing under Change.";
    }
}
