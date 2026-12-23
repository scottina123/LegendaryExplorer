using System.Collections.Generic;
using System.Linq;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class MeshRenderer
{
    private MorphPreviewLightingPreset morphLightingPreset = MorphPreviewLightingPresets.ParseOrDefault(
        Settings.MorphEditor_LightingPreset, MorphPreviewLightingPreset.Studio);

    public IReadOnlyList<MorphPreviewLightingPresets.PresetOption> MorphLightingPresets => MorphPreviewLightingPresets.All;

    public MorphPreviewLightingPreset MorphLightingPreset
    {
        get => morphLightingPreset;
        set
        {
            if (!SetProperty(ref morphLightingPreset, value)) return;
            if (!startingUp && !IsMorphDraft)
            {
                Settings.MorphEditor_LightingPreset = value.ToString();
            }
            ApplyMorphLightingPreset();
            OnPropertyChanged(nameof(SelectedMorphLightingPreset));
        }
    }

    public MorphPreviewLightingPresets.PresetOption SelectedMorphLightingPreset
    {
        get => MorphLightingPresets.FirstOrDefault(option => option.Preset == morphLightingPreset) ?? MorphLightingPresets[0];
        set
        {
            if (value is not null)
            {
                MorphLightingPreset = value.Preset;
            }
        }
    }

    private void ApplyMorphLightingPreset()
    {
        if (!IsMorphEditorMode || MeshContext is null) return;
        MorphPreviewSettings.Apply(MeshContext, morphLightingPreset);
        SceneViewer?.MarkRenderDirty();
    }
}
