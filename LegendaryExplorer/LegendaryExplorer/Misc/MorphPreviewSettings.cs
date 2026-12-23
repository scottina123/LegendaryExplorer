using Scene3D = LegendaryExplorer.Tools.LevelEditor.Scene3D;

namespace LegendaryExplorer.Misc;

/// <summary>
/// Shared display settings for Morph Editor and Actor Preview. Color textures are decoded to linear,
/// lit by the preview's key and sky lights, and encoded to sRGB once by the preview pixel shader.
/// </summary>
internal static class MorphPreviewSettings
{
    private const float LightScale = 1.5f;
    // UE's optional shader gamma stays neutral because output encoding already handles it.
    private const float InvGamma = 1f;

    public static void Apply(Scene3D.MeshRenderContext context,
        Scene3D.MorphPreviewLightingPreset preset = Scene3D.MorphPreviewLightingPreset.Neutral)
    {
        context.UseSrgbColorManagement = true;
        context.GameShaderInvGamma = InvGamma;
        context.Lighting.Preset = preset;
        if (preset == Scene3D.MorphPreviewLightingPreset.Unlit)
        {
            context.SetUnlit(true);
            context.GameShaderLightScale = 1f;
        }
        else
        {
            context.SetUnlit(false);
            context.GameShaderLightScale = preset == Scene3D.MorphPreviewLightingPreset.Neutral ? LightScale : 1f;
        }
    }
}
