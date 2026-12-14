using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorer.Tools.LevelEditor.Scene3D;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class CurveEditor3D
{
    private static readonly RenderPass[] FullRenderPasses =
    [
        RenderPass.Base,
        RenderPass.Hair,
        RenderPass.Lighting,
        RenderPass.Decals,
        RenderPass.Translucent
    ];

    private readonly Dictionary<IMEPackage, LevelLightSet> levelLightSets = [];
    private readonly Dictionary<PreviewActorConfiguration, PreviewActorLightingState> previewActorLightEnvironments = [];
    private readonly HashSet<PreviewActorConfiguration> hiddenDialogueActors = [];
    private readonly List<(DecalActorProxy Actor, Vector3 HitTestId)> visibleDecalActors = [];
    private Action<RenderPass> cachedDoRenderPass;
    private ViewportLightingMode preferredLightingMode = ViewportLightingMode.Level;
    private bool useGameShaders = true;
    private bool useCinematicLightRigs = true;
    private bool isPreparingGameShaders;
    private bool pendingShaderPreparationRetry;
    private bool isDisposed;
    private Task activeShaderLoadTask;
    private string shaderLoadingStatusText = string.Empty;
    private bool showShaderLoadingBanner;
    private string activeLightingHudSummary = string.Empty;

    private sealed class PreviewActorLightingState
    {
        public DynamicLightEnvironment Environment { get; init; }
        public DialoguePreviewTracks.LightEnvironmentBaseline Baseline { get; init; }
        public DialoguePreviewTracks.LightingKey ActiveKey { get; set; }
        public List<(ModelPreviewLOD<LEVertex> Lod, LightEnvironmentPrimitive Primitive)> AttachedPrimitives { get; } = [];
    }

    public static ViewportLightingMode[] AvailableLightingModes { get; } =
    [
        ViewportLightingMode.Level,
        ViewportLightingMode.Preview,
        ViewportLightingMode.Neutral,
        ViewportLightingMode.Unlit
    ];

    public ViewportLightingMode SelectedLightingMode
    {
        get => preferredLightingMode;
        set
        {
            if (SetProperty(ref preferredLightingMode, value))
            {
                unlit = value == ViewportLightingMode.Unlit;
                OnPropertyChanged(nameof(Unlit));
                ApplyEffectiveLightingMode();
                RequestGameShaderPreparation();
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool UseGameShaders
    {
        get => useGameShaders;
        set
        {
            if (SetProperty(ref useGameShaders, value))
            {
                RenderContext.UseGameShaders = value;
                if (value)
                {
                    RequestGameShaderPreparation();
                }
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public bool UseCinematicLightRigs
    {
        get => useCinematicLightRigs;
        set
        {
            if (SetProperty(ref useCinematicLightRigs, value))
            {
                ReapplyCurrentDialogueLighting();
                SceneViewer?.MarkRenderDirty();
            }
        }
    }

    public string ShaderLoadingStatusText
    {
        get => shaderLoadingStatusText;
        private set => SetProperty(ref shaderLoadingStatusText, value);
    }

    public bool ShowShaderLoadingBanner
    {
        get => showShaderLoadingBanner;
        private set => SetProperty(ref showShaderLoadingBanner, value);
    }

    private void ApplyEffectiveLightingMode()
    {
        if (preferredLightingMode == ViewportLightingMode.Unlit || unlit)
        {
            RenderContext.SetUnlit(true);
            return;
        }

        RenderContext.SetUnlit(false);
        bool hasLights = RenderContext.GetLights(out _).Length > 0;
        bool hasCinematicRig = useCinematicLightRigs
                               && previewActorLightEnvironments.Values.Any(state =>
                                   state.Environment?.Settings.CinematicLightRig is not null);

        // When no level backdrop lights are loaded and no cinematic rig is active, use Neutral studio lighting
        // so characters and models are still lit by real in-game shaders instead of going flat or black.
        RenderContext.LightingMode = preferredLightingMode is ViewportLightingMode.Level or ViewportLightingMode.Preview
                                     && !hasLights && !hasCinematicRig
            ? ViewportLightingMode.Neutral
            : preferredLightingMode;
    }

    private void LoadLevelLighting(IMEPackage package, Level level)
    {
        if (package is null || level is null)
        {
            return;
        }

        try
        {
            RenderContext.PackageCache.UsePackage(package);
            RenderContext.CaptureAssignments(package, opening: true);
            RenderContext.SetLevelModel(package, level.Model);
            LevelLightSet lightSet = LevelLightSet.Load(level, RenderContext.PackageCache);
            levelLightSets[package] = lightSet;
            if (lightSet.Lights.Count > 0)
            {
                RenderContext.AddLights(lightSet.Lights);
            }
            ApplyEffectiveLightingMode();
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"CurveEditor3D: Failed to load level lighting for {package.FileNameNoExtension}: {exception.Message}");
        }
    }

    private void UnloadAllLevelLighting()
    {
        RenderContext.ClearLights();
        foreach (IMEPackage package in levelLightSets.Keys.ToArray())
        {
            try
            {
                RenderContext.ForgetLevel(package);
                RenderContext.PackageCache.StopUsingPackage(package.FilePath);
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"CurveEditor3D: Failed to forget level {package.FileNameNoExtension}: {exception.Message}");
            }
        }
        levelLightSets.Clear();
        ApplyEffectiveLightingMode();
    }

    private void AttachPreviewActorComponentToLightEnvironment(PreviewActorConfiguration actor,
        ModelPreview<LEVertex> modelPreview, SkeletalMesh skeletalMesh, ExportEntry sourceActorExport,
        ExportEntry componentExport)
    {
        if (actor is null || modelPreview is not { LODs.Count: > 0 })
        {
            return;
        }

        MEGame game = skeletalMesh?.Export?.Game
                      ?? sourceActorExport?.Game
                      ?? CurrentLoadedExport?.Game
                      ?? previewActorGame;
        if (!MeshRenderContext.SupportsLightEnvironments(game))
        {
            return;
        }

        if (!previewActorLightEnvironments.TryGetValue(actor, out PreviewActorLightingState state))
        {
            IMEPackage levelPackage = levelPackages.FirstOrDefault()
                                      ?? dialogueNodePreview?.StageContext?.MainPackage
                                      ?? sourceActorExport?.FileRef;
            DynamicLightEnvironment env = RenderContext.CreatePreviewActorLightEnvironment(
                game, sourceActorExport, componentExport, previewKey: actor, levelPackage: levelPackage);
            if (env is null)
            {
                return;
            }
            state = new PreviewActorLightingState
            {
                Environment = env,
                Baseline = DialoguePreviewTracks.LightEnvironmentBaseline.Capture(env.Settings),
            };
            previewActorLightEnvironments[actor] = state;
        }

        ModelPreviewLOD<LEVertex> lod = modelPreview.LODs[0];
        var boneNames = skeletalMesh?.RefSkeleton is { Length: > 0 }
            ? new HashSet<string>(skeletalMesh.RefSkeleton.Select(b => b.Name.Instanced), StringComparer.OrdinalIgnoreCase)
            : null;
        var primitive = new LightEnvironmentPrimitive
        {
            GetBounds = () => lod.Mesh.TransformedBounds,
            GetLocalToWorld = () => lod.Mesh.LocalToWorld,
            DrawShadowCaster = (ctx, pass) => modelPreview.DrawShadowCaster(ctx, pass, 0),
            DrawModShadowReceiver = (ctx, pass) => modelPreview.DrawModShadowReceiver(ctx, pass, 0),
            IsInScene = () => !hiddenDialogueActors.Contains(actor),
            IsShown = () => !hiddenDialogueActors.Contains(actor),
            LightingChannels = LightingChannels.DynamicPrimitiveDefault,
            AcceptsLights = true,
            AcceptsDynamicLights = true,
            Component = componentExport,
            HasBone = boneNames is not null ? boneNames.Contains : null,
        };
        // Remove any stale primitive if the same LOD is being re-attached.
        for (int i = state.AttachedPrimitives.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(state.AttachedPrimitives[i].Lod, lod))
            {
                RenderContext.RemoveLightEnvironmentPrimitive(state.Environment, state.AttachedPrimitives[i].Primitive);
                state.AttachedPrimitives.RemoveAt(i);
            }
        }
        DynamicLightEnvironment joined = RenderContext.AddLightEnvironmentPrimitive(state.Environment, primitive);
        lod.LightEnvironment = joined;
        lod.LightEnvironmentPrimitive = primitive;
        state.AttachedPrimitives.Add((lod, primitive));
    }

    private void DetachPreviewActorLightEnvironment(PreviewActorConfiguration actor)
    {
        if (actor is null || !previewActorLightEnvironments.Remove(actor, out PreviewActorLightingState state))
        {
            return;
        }
        foreach ((ModelPreviewLOD<LEVertex> lod, LightEnvironmentPrimitive primitive) in state.AttachedPrimitives)
        {
            RenderContext.RemoveLightEnvironmentPrimitive(state.Environment, primitive);
            lod.LightEnvironment = null;
            lod.LightEnvironmentPrimitive = null;
        }
        state.AttachedPrimitives.Clear();
    }

    private void DetachAllPreviewActorLightEnvironments()
    {
        foreach (PreviewActorConfiguration actor in previewActorLightEnvironments.Keys.ToArray())
        {
            DetachPreviewActorLightEnvironment(actor);
        }
        hiddenDialogueActors.Clear();
    }

    private void RequestGameShaderPreparation()
    {
        if (isDisposed || !useGameShaders || RenderContext is null)
        {
            return;
        }

        ViewportLightingMode targetMode = RenderContext.LightingMode;
        if (!RenderContext.NeedsGameShaderPreparation(targetMode))
        {
            return;
        }

        if (isPreparingGameShaders)
        {
            pendingShaderPreparationRetry = true;
            return;
        }

        _ = PrepareGameShadersAsync(targetMode);
    }

    private async Task PrepareGameShadersAsync(ViewportLightingMode targetMode)
    {
        if (isDisposed || isPreparingGameShaders)
        {
            return;
        }

        isPreparingGameShaders = true;
        pendingShaderPreparationRetry = false;
        ShaderLoadingStatusText = "Preparing in-game shaders...";
        ShowShaderLoadingBanner = true;
        try
        {
            Task loadTask = Task.Run(() =>
            {
                try
                {
                    RenderContext.LoadPendingGameShaders((loaded, total) =>
                    {
                        if (isDisposed) return;
                        if (loaded == total || loaded % 8 == 0)
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (!isDisposed)
                                {
                                    ShaderLoadingStatusText = $"Loading game shaders ({loaded}/{total})...";
                                }
                            });
                        }
                    }, targetMode);
                }
                catch (AggregateException ex)
                {
                    // Individual materials whose shaders fail gracefully fall back to LEX's default shader.
                    Debug.WriteLine($"CurveEditor3D: {ex.InnerExceptions.Count} material(s) fell back to default shader.");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"CurveEditor3D: Game shader load error: {ex.Message}");
                }
            });
            activeShaderLoadTask = loadTask;
            await loadTask.ConfigureAwait(true);
        }
        finally
        {
            activeShaderLoadTask = null;
            isPreparingGameShaders = false;
            if (!isDisposed)
            {
                ShowShaderLoadingBanner = false;
                ShaderLoadingStatusText = string.Empty;
                SceneViewer?.MarkRenderDirty();
                if (pendingShaderPreparationRetry || RenderContext.NeedsGameShaderPreparation(RenderContext.LightingMode))
                {
                    pendingShaderPreparationRetry = false;
                    _ = PrepareGameShadersAsync(RenderContext.LightingMode);
                }
            }
        }
    }

    private void ApplyDialogueLightingAtTime(float time)
    {
        activeLightingHudSummary = string.Empty;
        if (previewActorLightEnvironments.Count == 0)
        {
            return;
        }

        IReadOnlyList<DialoguePreviewTracks.LightingTrack> tracks = activeDialogueSegmentRuntime?.LightingTracks;
        if (!useCinematicLightRigs || tracks is not { Count: > 0 })
        {
            bool changedAny = false;
            foreach (PreviewActorLightingState state in previewActorLightEnvironments.Values)
            {
                if (state.ActiveKey is not null)
                {
                    state.ActiveKey = null;
                    DialoguePreviewTracks.ApplyLightingKeyToEnvironment(state.Environment, state.Baseline, null);
                    changedAny = true;
                }
            }
            if (changedAny)
            {
                ApplyEffectiveLightingMode();
            }
            return;
        }

        // Collect director cut times once for bUseForNextCamera deferred lighting keys.
        IReadOnlyList<float> cutTimes = activeDialogueSegmentRuntime?.DirectorCutTimes;
        var matchedActors = new HashSet<PreviewActorConfiguration>();
        string activeRigLabel = null;
        bool lightingChanged = false;

        foreach (DialoguePreviewTracks.LightingTrack track in tracks)
        {
            PreviewActorConfiguration actor = FindPreviewActorByTag(track.ActorTag);
            if (actor is null || !previewActorLightEnvironments.TryGetValue(actor, out PreviewActorLightingState state))
            {
                continue;
            }
            matchedActors.Add(actor);
            DialoguePreviewTracks.LightingKey key = track.GetActiveKeyAt(time, cutTimes);
            if (key is { IsCinematic: true } && !string.IsNullOrEmpty(key.LightRigName))
            {
                activeRigLabel ??= key.LightRigName;
            }
            if (!ReferenceEquals(state.ActiveKey, key))
            {
                state.ActiveKey = key;
                DialoguePreviewTracks.ApplyLightingKeyToEnvironment(state.Environment, state.Baseline, key);
                lightingChanged = true;
            }
        }

        foreach ((PreviewActorConfiguration actor, PreviewActorLightingState state) in previewActorLightEnvironments)
        {
            if (!matchedActors.Contains(actor) && state.ActiveKey is not null)
            {
                state.ActiveKey = null;
                DialoguePreviewTracks.ApplyLightingKeyToEnvironment(state.Environment, state.Baseline, null);
                lightingChanged = true;
            }
        }

        if (lightingChanged)
        {
            ApplyEffectiveLightingMode();
        }
        activeLightingHudSummary = activeRigLabel is not null ? $"Light Rig: {activeRigLabel}" : string.Empty;
    }

    private void ReapplyCurrentDialogueLighting()
    {
        float localTime = activeDialogueTimelineSegment is not null
            ? Math.Clamp(dialogueTimelineCurrentTime - activeDialogueTimelineSegment.StartTime,
                0f, activeDialogueTimelineSegment.Duration)
            : playbackCurrentTime;
        ApplyDialogueLightingAtTime(localTime);
    }

    private void ApplyDialogueVisibilityAtTime(float time)
    {
        hiddenDialogueActors.Clear();
        IReadOnlyList<DialoguePreviewTracks.VisibilityTrack> tracks = activeDialogueSegmentRuntime?.VisibilityTracks;
        if (tracks is not { Count: > 0 })
        {
            return;
        }
        foreach (DialoguePreviewTracks.VisibilityTrack track in tracks)
        {
            if (!track.IsVisibleAt(time) && FindPreviewActorByTag(track.ActorTag) is { } actor)
            {
                hiddenDialogueActors.Add(actor);
            }
        }
    }

    private void RenderSceneUnified(object sender, EventArgs e)
    {
        if (isDisposed)
        {
            return;
        }

        // Kick off background shader loading if any newly created meshes queued game shaders.
        if (useGameShaders && !isPreparingGameShaders && RenderContext.NeedsGameShaderPreparation(RenderContext.LightingMode))
        {
            RequestGameShaderPreparation();
        }

        // 1. Collect visible backdrop actors.
        visibleBackdropActors.Clear();
        visibleDecalActors.Clear();
        MeshRenderContext.BoundsVisibilityTester visibility = RenderContext.CreateBoundsVisibilityTester();
        foreach (ActorProxy actor in RenderContext.DrawList_3D)
        {
            if (actor is EmitterActorProxy or SFXPointOfInterestProxy) continue;
            if (actor.IsVolume && !ShowVolumes) continue;
            if (actor.IsVolumetricMesh && !ShowVolumetrics) continue;
            BoxSphereBounds bounds = RenderContext.GetActorBounds(actor);
            if (!visibility.IsVisible(bounds)) continue;

            int hitId = actor.HitID;
            var hitVec = new Vector3(
                (hitId & 0xFF) / 255f,
                ((hitId >> 8) & 0xFF) / 255f,
                ((hitId >> 16) & 0xFF) / 255f);
            visibleBackdropActors.Add((actor, hitVec, bounds));
            if (actor is DecalActorProxy decalActor)
            {
                visibleDecalActors.Add((decalActor, hitVec));
            }
        }
        if (visibleDecalActors.Count > 1)
        {
            visibleDecalActors.Sort((a, b) => a.Actor.SortOrder.CompareTo(b.Actor.SortOrder));
        }

        // 2. Update preview actor CPU skinning & world transforms once before all render passes
        //    so Base, Hair, Lighting, Shadow, and Translucent passes all read exact up-to-date bounds and vertices.
        UpdateAllPreviewActorTransformsAndSkinning();

        // 3. Render both backdrop actors and preview characters through MeshRenderContext.RenderPasses
        //    in true UE3 pass order: Base -> Hair -> Lighting (+ EndLightingPass shadows/SH) -> Decals -> Translucent.
        RenderContext.RenderPasses(FullRenderPasses, cachedDoRenderPass ??= ExecuteUnifiedRenderPass);

        // 4. Draw trajectory curves, keyframe markers, FOV frustums, and UI gizmos after RenderPasses
        //    (these write alpha = 1.0 so PSMainResolve skips filmic tonemapping and keeps crisp UI colors).
        bool trackPlaybackActive = isPlayingMove || isPlayingActor || isPlayingDialogueTimeline;
        if (ShouldDrawTrackVisualization(trackPlaybackActive, CameraFramingMode,
                suppressTrackVisualizationForCameraPreview, AreActiveTrackKeysVisible))
        {
            DrawTrajectory(ActiveModel, AreActiveTrackKeysVisible);
            if (!trackPlaybackActive && ShowFovIcons)
            {
                DrawFovKeyframes(ActiveTrackMoveOption);
            }
        }
        RenderContext.DrawUI();
    }

    private void UpdateAllPreviewActorTransformsAndSkinning()
    {
        int actorCount = Math.Min(previewActorModels.Count, previewActors.Count);
        for (int actorIndex = 0; actorIndex < actorCount; actorIndex++)
        {
            ActorModelSet actorModels = previewActorModels[actorIndex];
            if (actorModels is null)
            {
                continue;
            }
            PreviewActorConfiguration actor = previewActors[actorIndex];
            if (hiddenDialogueActors.Contains(actor))
            {
                continue;
            }
            UpdatePreviewActorSkinningByIndex(actorIndex, actor);
            foreach (ActorModelSet.Component component in actorModels.Components)
            {
                component.Model?.UpdateLocalToWorld(CreatePreviewActorTransform(actor.Origin, component.LocalTransform));
            }
        }
    }

    private void UpdatePreviewActorSkinningByIndex(int actorIndex, PreviewActorConfiguration actor)
    {
        if (actorIndex < 0 || actorIndex >= previewActorModels.Count
            || !previewActorAnimationStates.TryGetValue(actor, out PreviewActorAnimationState animationState)
            || previewActorModels[actorIndex]?.Body is not { LODs.Count: > 0 })
        {
            return;
        }

        if (animationState.Renderer.NeedsUpdate)
        {
            foreach (ActorModelSet.Component component in previewActorModels[actorIndex].Components)
            {
                if (component.Model is { LODs.Count: > 0 })
                {
                    component.Renderer.UpdateSkinning(RenderContext.ImmediateContext,
                        component.Model.LODs[0].Mesh, animationState.Player);
                }
            }
        }
    }

    private void ExecuteUnifiedRenderPass(RenderPass pass)
    {
        // Backdrop level actors
        if (pass == RenderPass.Decals)
        {
            foreach ((DecalActorProxy actor, Vector3 hitTestId) in visibleDecalActors)
            {
                RenderContext.CurrentHitTestId = hitTestId;
                actor.Render(RenderContext, pass);
            }
        }
        else
        {
            foreach ((ActorProxy actor, Vector3 hitTestId, _) in visibleBackdropActors)
            {
                RenderContext.CurrentHitTestId = hitTestId;
                actor.Render(RenderContext, pass);
            }
        }

        if (pass == RenderPass.Decals)
        {
            return;
        }

        // Preview character actors rendered in the exact same pass order with full lighting & game shaders
        RenderContext.CurrentHitTestId = Vector3.Zero;
        int actorCount = Math.Min(previewActorModels.Count, previewActors.Count);
        for (int actorIndex = 0; actorIndex < actorCount; actorIndex++)
        {
            ActorModelSet actorModels = previewActorModels[actorIndex];
            if (actorModels is null || hiddenDialogueActors.Contains(previewActors[actorIndex]))
            {
                continue;
            }
            foreach (ActorModelSet.Component component in actorModels.Components)
            {
                component.Model?.Render(pass, RenderContext, 0);
            }
        }
    }
}
