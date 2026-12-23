using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Helpers;
using LegendaryExplorerCore.Packages;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

/// <summary>
/// Resolves and describes the five Mass Effect LE2/LE3 Paragon-to-Renegade alignment scar
/// stages for human morph previews. Purely preview-only; never mutates the morph's saved overrides.
/// </summary>
internal static class MorphAlignmentScars
{
    internal const string FaceEmissiveParameter = "HED_Face_Alignment_Emis";
    internal const string FaceNormalParameter = "HED_Face_Alignment_Norm";
    internal const string EyeDiffuseParameter = "EYE_Diff";
    internal const string EyeEmissiveScalarParameter = "Emis_Scalar";
    internal const float DefaultEyeEmissiveScalar = 1.5f;
    internal const int StageCount = 5;

    internal static bool IsSupported(ExportEntry morphExport, ExportEntry baseHeadExport) =>
        morphExport is { Game: MEGame.LE2 or MEGame.LE3 }
        && baseHeadExport?.ObjectName.Name.GetBioMorphSpecies() is BioMorphSpecies.HumanMale or BioMorphSpecies.HumanFemale;

    internal static bool IsFemaleHuman(ExportEntry baseHeadExport) =>
        baseHeadExport?.ObjectName.Name.GetBioMorphSpecies() == BioMorphSpecies.HumanFemale;

    internal static string GetPackageName(bool isFemale) =>
        isFemale ? "BIOG_HMF_HED_Alignment" : "BIOG_HMM_HED_Alignment";

    internal static int PercentToStage(int renegadePercent) =>
        Math.Clamp((renegadePercent + 12) / 25, 0, StageCount - 1) + 1;

    internal static int StageToPercent(int stage) =>
        Math.Clamp(stage - 1, 0, StageCount - 1) * 25;

    internal static string DescribeStage(bool enabled, int stage)
    {
        if (!enabled) return "Off (Morph default)";
        return Math.Clamp(stage, 1, StageCount) switch
        {
            1 => "Stage 1 · Paragon (Healed)",
            2 => "Stage 2 · Light Scars",
            3 => "Stage 3 · Moderate Scars",
            4 => "Stage 4 · Heavy Scars",
            _ => "Stage 5 · Renegade (Glowing Eyes)"
        };
    }

    internal static (string ParameterName, string AssetPath)[] GetStageTexturePaths(bool isFemale, int stage)
    {
        int clampedStage = Math.Clamp(stage, 1, StageCount);
        string packageName = GetPackageName(isFemale);
        string prefix = isFemale ? "HMF_" : string.Empty;
        string suffix = clampedStage.ToString("00", CultureInfo.InvariantCulture);
        return
        [
            (FaceEmissiveParameter, $"{packageName}.Emissive.{prefix}Face_EmisScars_{suffix}"),
            (FaceNormalParameter, $"{packageName}.Scar.{prefix}Face_NormScars_{suffix}"),
            (EyeDiffuseParameter, $"{packageName}.Eye.{prefix}Eye_EmisScars_{suffix}")
        ];
    }

    internal static string FindInstalledPackagePath(MEGame game, bool isFemale)
    {
        if (game is not (MEGame.LE2 or MEGame.LE3)) return null;
        string fileName = GetPackageName(isFemale) + ".pcc";
        var files = MELoadedFiles.GetFilesLoadedInGame(game, forceUseCached: true);
        if (files.TryGetValue(fileName, out string path) && File.Exists(path))
            return path;
        return files.FirstOrDefault(pair => pair.Key.Equals(fileName, StringComparison.OrdinalIgnoreCase)).Value is { } fallback
               && File.Exists(fallback)
            ? fallback
            : null;
    }

    internal static float ComputeEyeEmissiveScalar(MEGame game, float? authoredOverride) =>
        // LE2 ApplyScarParameters only swaps texture maps (stock Shepard eye MICs supply 1.5);
        // LE3 explicitly sets Emis_Scalar to 1.5 at runtime.
        game == MEGame.LE2 ? authoredOverride ?? DefaultEyeEmissiveScalar : DefaultEyeEmissiveScalar;
}

public partial class MeshRenderer
{
    private sealed record MorphAlignmentScarStageTextures(
        (string ParameterName, ExportEntry Export, PreviewTextureCache.TextureEntry Texture)[] Entries);

    private sealed class MorphAlignmentScarSet(MEGame game, bool isFemale, IMEPackage package, MorphAlignmentScarStageTextures[] stages) : IDisposable
    {
        public MEGame Game { get; } = game;
        public bool IsFemale { get; } = isFemale;
        public IMEPackage Package { get; } = package;
        public MorphAlignmentScarStageTextures[] Stages { get; } = stages;
        public void Dispose() => Package?.Dispose();
    }

    private MorphAlignmentScarSet morphAlignmentScarSet;
    private bool morphAlignmentScarsLoading;
    private int morphAlignmentScarLoadVersion;
    private bool morphAlignmentScarsEnabled;
    private int morphAlignmentRenegadePercent = 50;
    private string morphAlignmentScarStatus;

    public bool CanPreviewMorphAlignmentScars =>
        IsMorphEditorMode && HasMorphEditorData
        && MorphAlignmentScars.IsSupported(CurrentLoadedExport, MorphBaseHeadExport);

    public bool MorphAlignmentScarsEnabled
    {
        get => morphAlignmentScarsEnabled;
        set
        {
            if (!SetProperty(ref morphAlignmentScarsEnabled, value)) return;
            OnPropertyChanged(nameof(MorphAlignmentScarLabel));
            if (value && CanPreviewMorphAlignmentScars)
            {
                EnsureMorphAlignmentScarsLoadedAndApply();
            }
            else
            {
                MorphAlignmentScarStatus = null;
                ApplyMorphMaterialOverridePreview();
            }
        }
    }

    public int MorphAlignmentRenegadePercent
    {
        get => morphAlignmentRenegadePercent;
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            int previousStage = MorphAlignmentScarStage;
            bool changed = SetProperty(ref morphAlignmentRenegadePercent, clamped);
            int newStage = MorphAlignmentScars.PercentToStage(clamped);
            if (changed)
            {
                OnPropertyChanged(nameof(MorphAlignmentParagonPercent));
                OnPropertyChanged(nameof(MorphAlignmentScarStage));
                OnPropertyChanged(nameof(MorphAlignmentScarLabel));
            }
            if (!morphAlignmentScarsEnabled && CanPreviewMorphAlignmentScars)
            {
                MorphAlignmentScarsEnabled = true;
                return;
            }
            if (morphAlignmentScarsEnabled && (changed || newStage != previousStage))
            {
                EnsureMorphAlignmentScarsLoadedAndApply();
            }
        }
    }

    public int MorphAlignmentParagonPercent => 100 - morphAlignmentRenegadePercent;

    public int MorphAlignmentScarStage => MorphAlignmentScars.PercentToStage(morphAlignmentRenegadePercent);

    public string MorphAlignmentScarLabel => MorphAlignmentScars.DescribeStage(morphAlignmentScarsEnabled, MorphAlignmentScarStage);

    public string MorphAlignmentScarStatus
    {
        get => morphAlignmentScarStatus;
        private set => SetProperty(ref morphAlignmentScarStatus, value);
    }

    private void RefreshMorphAlignmentScarAvailability()
    {
        OnPropertyChanged(nameof(CanPreviewMorphAlignmentScars));
        OnPropertyChanged(nameof(MorphAlignmentScarLabel));
        if (!CanPreviewMorphAlignmentScars)
        {
            morphAlignmentScarsEnabled = false;
            OnPropertyChanged(nameof(MorphAlignmentScarsEnabled));
            MorphAlignmentScarStatus = null;
        }
    }

    private void ResetMorphAlignmentScarPreview()
    {
        morphAlignmentScarLoadVersion++;
        morphAlignmentScarsLoading = false;
        morphAlignmentScarSet?.Dispose();
        morphAlignmentScarSet = null;
        morphAlignmentScarsEnabled = false;
        morphAlignmentRenegadePercent = 50;
        MorphAlignmentScarStatus = null;
        OnPropertyChanged(nameof(CanPreviewMorphAlignmentScars));
        OnPropertyChanged(nameof(MorphAlignmentScarsEnabled));
        OnPropertyChanged(nameof(MorphAlignmentRenegadePercent));
        OnPropertyChanged(nameof(MorphAlignmentParagonPercent));
        OnPropertyChanged(nameof(MorphAlignmentScarStage));
        OnPropertyChanged(nameof(MorphAlignmentScarLabel));
    }

    private void EnsureMorphAlignmentScarsLoadedAndApply()
    {
        if (!CanPreviewMorphAlignmentScars || CurrentLoadedExport is null || MorphBaseHeadExport is null)
        {
            return;
        }
        MEGame game = CurrentLoadedExport.Game;
        bool isFemale = MorphAlignmentScars.IsFemaleHuman(MorphBaseHeadExport);
        if (morphAlignmentScarSet is { } loaded && loaded.Game == game && loaded.IsFemale == isFemale)
        {
            ApplyMorphMaterialOverridePreview();
            return;
        }
        if (morphAlignmentScarsLoading)
        {
            return;
        }

        int version = ++morphAlignmentScarLoadVersion;
        ExportEntry sourceMorph = CurrentLoadedExport;
        morphAlignmentScarsLoading = true;
        MorphAlignmentScarStatus = $"Loading {MorphAlignmentScars.GetPackageName(isFemale)}.pcc…";

        Task.Run(() =>
        {
            string packagePath = MorphAlignmentScars.FindInstalledPackagePath(game, isFemale);
            if (packagePath is null)
            {
                return (Package: (IMEPackage)null, Error: $"{MorphAlignmentScars.GetPackageName(isFemale)}.pcc was not found in the installed {game} game files.");
            }
            IMEPackage package = MEPackageHandler.UnsafePartialLoad(packagePath, e => e.ClassName == "Texture2D");
            return (Package: package, Error: (string)null);
        }).ContinueWithOnUIThread(task =>
        {
            if (version != morphAlignmentScarLoadVersion || _disposed || !ReferenceEquals(CurrentLoadedExport, sourceMorph))
            {
                if (task.IsCompletedSuccessfully) task.Result.Package?.Dispose();
                return;
            }
            morphAlignmentScarsLoading = false;
            if (task.IsFaulted || task.IsCanceled)
            {
                MorphAlignmentScarStatus = $"Could not load alignment scars: {task.Exception?.GetBaseException().Message ?? "canceled"}";
                return;
            }
            if (task.Result.Package is not { } package)
            {
                MorphAlignmentScarStatus = task.Result.Error;
                return;
            }

            try
            {
                var stages = new MorphAlignmentScarStageTextures[MorphAlignmentScars.StageCount];
                int validStages = 0;
                for (int stage = 1; stage <= MorphAlignmentScars.StageCount; stage++)
                {
                    var specs = MorphAlignmentScars.GetStageTexturePaths(isFemale, stage);
                    var entries = new List<(string ParameterName, ExportEntry Export, PreviewTextureCache.TextureEntry Texture)>(specs.Length);
                    foreach ((string paramName, string assetPath) in specs)
                    {
                        ExportEntry texExport = FindAlignmentTextureExport(package, assetPath);
                        if (texExport is null) continue;
                        PreviewTextureCache.TextureEntry cached = MeshContext.TextureCache.LoadTexture(texExport);
                        if (cached is not null)
                        {
                            entries.Add((paramName, texExport, cached));
                        }
                    }
                    if (entries.Count > 0)
                    {
                        stages[stage - 1] = new MorphAlignmentScarStageTextures(entries.ToArray());
                        validStages++;
                    }
                }
                if (validStages == 0)
                {
                    package.Dispose();
                    MorphAlignmentScarStatus = $"No alignment scar textures were found in {MorphAlignmentScars.GetPackageName(isFemale)}.pcc.";
                    return;
                }
                morphAlignmentScarSet?.Dispose();
                morphAlignmentScarSet = new MorphAlignmentScarSet(game, isFemale, package, stages);
                MorphAlignmentScarStatus = null;
                ApplyMorphMaterialOverridePreview();
            }
            catch (Exception ex)
            {
                package.Dispose();
                MorphAlignmentScarStatus = $"Could not initialize alignment scar textures: {ex.Message}";
            }
        });
    }

    private static ExportEntry FindAlignmentTextureExport(IMEPackage package, string fullPath)
    {
        if (package.FindExport(fullPath, "Texture2D") is { } exact)
            return exact;
        // Strip the leading package-name prefix if the export lives at the package root.
        int firstDot = fullPath.IndexOf('.');
        if (firstDot > 0 && package.FindExport(fullPath[(firstDot + 1)..], "Texture2D") is { } local)
            return local;
        string objectName = fullPath[(fullPath.LastIndexOf('.') + 1)..];
        return package.Exports.FirstOrDefault(e => e.ClassName == "Texture2D"
            && e.ObjectName.Name.Equals(objectName, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyMorphAlignmentScarPreview()
    {
        if (!morphAlignmentScarsEnabled || !CanPreviewMorphAlignmentScars || CurrentLoadedExport is null)
        {
            return;
        }
        if (!RenderGameShader)
        {
            MorphAlignmentScarStatus = "Enable In-Game Shader to preview alignment scars.";
            return;
        }
        if (morphAlignmentScarSet is not { } set || set.Game != CurrentLoadedExport.Game
            || set.IsFemale != MorphAlignmentScars.IsFemaleHuman(MorphBaseHeadExport))
        {
            return;
        }

        int stageIndex = Math.Clamp(MorphAlignmentScarStage - 1, 0, MorphAlignmentScars.StageCount - 1);
        MorphAlignmentScarStageTextures stageTextures = set.Stages[stageIndex];
        if (stageTextures is null)
        {
            MorphAlignmentScarStatus = $"Alignment scar stage {stageIndex + 1} is unavailable.";
            return;
        }

        List<MaterialRenderProxy> headMaterials = GameShaderPreview?.Materials.Values
            .Select(value => value.RenderMaterial)
            .OfType<MaterialRenderProxy>()
            .Distinct()
            .ToList() ?? [];
        if (headMaterials.Count == 0)
        {
            return;
        }

        float? authoredEyeEmissive = MorphScalarOverrides
            .LastOrDefault(s => s.Name.Equals(MorphAlignmentScars.EyeEmissiveScalarParameter, StringComparison.OrdinalIgnoreCase))
            ?.Value;
        float eyeEmissive = MorphAlignmentScars.ComputeEyeEmissiveScalar(CurrentLoadedExport.Game, authoredEyeEmissive);

        int appliedMaterials = 0;
        foreach (MaterialRenderProxy material in headMaterials)
        {
            bool appliedAny = false;
            bool appliedEye = false;
            foreach ((string paramName, ExportEntry export, PreviewTextureCache.TextureEntry texture) in stageTextures.Entries)
            {
                if (!material.DefinesTextureParameter(paramName)) continue;
                material.SetPreviewTextureParameter(paramName, export.InstancedFullPath, texture);
                appliedAny = true;
                if (paramName.Equals(MorphAlignmentScars.EyeDiffuseParameter, StringComparison.OrdinalIgnoreCase))
                {
                    appliedEye = true;
                }
            }
            if (appliedEye && material.DefinesScalarParameter(MorphAlignmentScars.EyeEmissiveScalarParameter))
            {
                material.SetScalarParameter(MorphAlignmentScars.EyeEmissiveScalarParameter, eyeEmissive);
            }
            if (appliedAny) appliedMaterials++;
        }

        MorphAlignmentScarStatus = appliedMaterials == 0
            ? "This head's materials do not expose Paragon/Renegade alignment scar parameters."
            : null;
    }

    private void SetMorphAlignmentParagon_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        MorphAlignmentRenegadePercent = 0;
    }

    private void SetMorphAlignmentRenegade_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        MorphAlignmentRenegadePercent = 100;
    }

    private void ResetMorphAlignmentScars_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        MorphAlignmentScarsEnabled = false;
    }
}
