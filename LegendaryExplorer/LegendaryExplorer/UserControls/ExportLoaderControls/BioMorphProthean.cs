using LegendaryExplorer.SharedUI.Controls;
using LegendaryExplorer.Tools.PackageEditor;
using System;
using System.Collections.Generic;
using System.Linq;
using Color = System.Windows.Media.Color;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class MeshRenderer
{
    public bool IsProtheanMorph => ProtheanMorph.IsHead(MorphBaseHeadExport);
    public IReadOnlyList<string> ProtheanTones => ProtheanMorph.Tones;
    public IReadOnlyList<string> ProtheanPatterns => ProtheanMorph.Patterns;

    private bool _lockProtheanSkinTones = true;
    public bool LockProtheanSkinTones
    {
        get => _lockProtheanSkinTones;
        set => SetProperty(ref _lockProtheanSkinTones, value);
    }

    private MorphSkin ProtheanSkin => MorphSkin.Parse(SkinPath) is { IsProthean: true } skin
        ? skin : ProtheanMorph.DefaultSkin;

    public string SelectedProtheanTone
    {
        get => IsProtheanMorph ? ProtheanTones.FirstOrDefault(t => ProtheanMorph.Presets[t] == ProtheanTint) : null;
        set
        {
            if (value != null && ProtheanMorph.Presets.TryGetValue(value, out var color)) ProtheanTint = color;
        }
    }

    public Color? ProtheanTint
    {
        get => IsProtheanMorph ? ProtheanSkin.Tint : null;
        set
        {
            if (value is { } c)
                SetProtheanSkin(ProtheanSkin with { Tint = Color.FromRgb(c.R, c.G, c.B) }, "Change Prothean skin tint");
        }
    }

    public string ProtheanPattern
    {
        get => IsProtheanMorph ? ProtheanSkin.Pattern : null;
        set
        {
            if (!ProtheanPatterns.Contains(value)) return;
            // Returning to the natural pattern can reuse the original diffuse regardless
            // of the color of the previous markings.
            var skin = ProtheanSkin with { Pattern = value };
            if (value == "Natural") skin = skin with { Markings = ProtheanMorph.DefaultSkin.Markings };
            SetProtheanSkin(skin, $"Set Prothean pattern to {value}");
        }
    }

    public bool HasProtheanMarkings => IsProtheanMorph && ProtheanPattern != "Natural";

    public Color? ProtheanMarkings
    {
        get => IsProtheanMorph ? ProtheanSkin.Markings : null;
        set
        {
            if (value is { } c && HasProtheanMarkings)
                SetProtheanSkin(ProtheanSkin with { Markings = Color.FromRgb(c.R, c.G, c.B) }, "Change Prothean markings");
        }
    }

    private void SetProtheanSkin(MorphSkin skin, string description)
    {
        if (SuppressMorphEditorChanges || !IsProtheanMorph || skin == ProtheanSkin) return;
        ApplyProtheanSkin(skin);
        UpdateMorphMaterial(description);
        string tone = SelectedProtheanTone ?? $"#{skin.Tint.R:X2}{skin.Tint.G:X2}{skin.Tint.B:X2}";
        MorphEditorStatus = $"Prothean skin set to {tone} with the {skin.Pattern} pattern.";
    }

    private void ApplyProtheanSkin(MorphSkin skin)
    {
        string path = skin.Path;
        SetSkinReference(CurrentLoadedExport.FileRef.FindExport(path, "Texture2D"), path);
    }

    internal void RandomizeProthean(float strength, Random random)
    {
        if (!IsProtheanMorph || strength <= 0) return;
        if (!MorphPreviewReady || MorphTargets.Count == 0)
        {
            MorphEditorStatus = "Wait for the Prothean face controls to load before randomizing.";
            return;
        }

        var tint = LockProtheanSkinTones
            ? ProtheanMorph.Presets[ProtheanTones[random.Next(ProtheanTones.Count)]]
            : ColorUtilities.ConvertHsvToRgb(random.NextDouble() * 360, .2 + random.NextDouble() * .5, .49 + random.NextDouble() * .32);
        string pattern = ProtheanPatterns[random.Next(ProtheanPatterns.Count)];
        // Use darker bands and rings, with lighter speckles. Keep the eye shader independent.
        var markings = pattern switch
        {
            "Natural" => ProtheanMorph.DefaultSkin.Markings,
            "Speckles" => Color.FromRgb(243, 198, 117),
            _ => ColorUtilities.ConvertHsvToRgb(random.NextDouble() * 360, .38 + random.NextDouble() * .4, .18 + random.NextDouble() * .17)
        };
        SuppressMorphEditorChanges = true;
        try
        {
            ApplyProtheanSkin(new MorphSkin(tint, pattern, markings));
            RandomizeFittedFeatures(strength, random);
        }
        finally
        {
            SuppressMorphEditorChanges = false;
        }
        RefreshMorphEditorFilters();
        UpdateMorphFeatures();
        UpdateMorphMaterial($"Randomize Prothean morph ({pattern})");
        MorphEditorStatus = $"Randomized {MorphTargets.Count} Prothean features at {strength:P0} strength. Skin pattern is {pattern}.";
    }
}
