using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FontAwesome5;
using LegendaryExplorer.Misc;
using LegendaryExplorer.Misc.AppSettings;
using LegendaryExplorer.SharedUI;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.UserControls.Interfaces;
using LegendaryExplorer.UserControls.ExportLoaderControls.TextureViewer;
using LegendaryExplorerCore.Gammtek;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal.Animation;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using SkeletalMesh = LegendaryExplorerCore.Unreal.BinaryConverters.SkeletalMesh;
using Scene3D = LegendaryExplorer.Tools.LevelEditor.Scene3D;

namespace LegendaryExplorer.UserControls.SharedToolControls;

/// <summary>
/// Self-contained animation preview control with 3D viewport, CPU skinning, and playback controls.
/// Supports both AnimSequence (frame-based) and FaceFxAnimSet (time-based) playback.
/// </summary>
public partial class AnimationPreviewControl : NotifyPropertyChangedControlBase, ISceneRenderContextConfigurable
{
    private sealed class PreviewMeshComponent : IDisposable
    {
        public Scene3D.ModelPreview<Scene3D.WorldVertex> Preview { get; init; }
        public Scene3D.ModelPreview<Scene3D.LEVertex> GameShaderPreview { get; set; }
        public SkeletalMesh Mesh { get; init; }
        public MEGame Game { get; init; }
        public LegacySkinnedMeshRenderer Renderer { get; init; }

        public void Dispose()
        {
            GameShaderPreview?.Dispose();
            Preview?.Dispose();
        }
    }

    public sealed class AnimationTimelineClip
    {
        public ExportEntry AnimationExport { get; init; }
        public float StartTime { get; init; }
        public float EndTime { get; init; }
        public float AnimationStartTime { get; init; }
        public float AnimationEndTime { get; init; }
        public float PlayRate { get; init; } = 1f;
        public float BlendInDuration { get; init; }
        public float BlendOutDuration { get; init; }
        public float Weight { get; init; } = 1f;
        public bool Loop { get; init; }
        public bool IsBaseLayer { get; init; }
        public bool IsTransition { get; init; }
        public bool UseMotionBoneMask { get; init; }
    }

    private readonly PackageCache _packageCache = new();
    private Scene3D.MeshRenderContext _meshContext;
    private Scene3D.ModelPreview<Scene3D.WorldVertex> _meshPreview;
    private LegacySkinnedMeshRenderer _skinnedRenderer;
    private AnimPlayer _animPlayer;
    private SkeletalMesh _skm;
    private readonly Dictionary<PreviewActorModelComponent, PreviewMeshComponent> _additionalMeshComponents = [];
    private bool _previewInitialized;
    private bool _suppressSliderSync;
    private ExportEntry _lastAnimExport;
    private FaceFXAsset _lastFxActor;
    private FaceFXAnimSet _lastFxAnimSet;
    private FaceFXLine _lastFxLine;

    public SkeletalMesh CurrentMesh => _skm;

    private bool _showPlaybackControls = true;
    public bool ShowPlaybackControls
    {
        get => _showPlaybackControls;
        set => SetProperty(ref _showPlaybackControls, value);
    }

    #region Bindable Properties

    private double _animSliderValue;
    /// <summary>
    /// Current slider position. In frame mode this is the frame index; in time mode it is seconds (may be negative).
    /// </summary>
    public double AnimSliderValue
    {
        get => _animSliderValue;
        set
        {
            if (SetProperty(ref _animSliderValue, value))
            {
                if (!_suppressSliderSync && _animPlayer != null)
                {
                    if (IsTimeMode)
                    {
                        _animPlayer.CurrentTime = (float)value;
                        AnimTimeChanged?.Invoke((float)value);
                    }
                    else if (_animPlayer is AnimSequencePlayer seqPlayer)
                    {
                        seqPlayer.CurrentFrame = (int)value;
                    }

                    if (!_animPlayer.IsLooping && _animPlayer.CurrentTime < _animPlayer.EndTime)
                    {
                        _animEndFired = false;
                    }

                    if (!_animPlayer.IsPlaying)
                        UpdateSkinningOneShot();
                }

                OnPropertyChanged(nameof(AnimPositionText));
            }
        }
    }

    private double _animSliderMin;
    public double AnimSliderMin
    {
        get => _animSliderMin;
        set => SetProperty(ref _animSliderMin, value);
    }

    private double _animSliderMax;
    public double AnimSliderMax
    {
        get => _animSliderMax;
        set => SetProperty(ref _animSliderMax, value);
    }

    private bool _isTimeMode;
    /// <summary>
    /// True when showing a FaceFx animation (time-based, continuous slider).
    /// False when showing an AnimSequence (frame-based, snapped slider).
    /// </summary>
    public bool IsTimeMode
    {
        get => _isTimeMode;
        set => SetProperty(ref _isTimeMode, value);
    }

    /// <summary>
    /// Display text for the current playback position. "N / M" in frame mode, "Xs / Ys" in time mode.
    /// </summary>
    public EFontAwesomeIcon PlayPauseIcon => _animPlayer is { IsPlaying: true }
        ? EFontAwesomeIcon.Solid_Pause
        : EFontAwesomeIcon.Solid_Play;

    public string AnimPositionText => IsTimeMode
        ? $"{_animSliderValue:F2}s / {_animSliderMax:F2}s"
        : $"{(int)_animSliderValue} / {(int)_animSliderMax}";

    private double _playbackSpeed = 1.0;
    public double PlaybackSpeed
    {
        get => _playbackSpeed;
        set
        {
            if (SetProperty(ref _playbackSpeed, value) && _animPlayer != null)
            {
                _animPlayer.PlaybackSpeed = (float)value;
            }
        }
    }

    private bool removeOffset = true;
    public bool RemoveOffset
    {
        get => removeOffset;
        set => SetProperty(ref removeOffset, value);
    }

    #endregion

    #region ISceneRenderContextConfigurable

    private bool _setAlphaToBlack = true;
    public bool SetAlphaToBlack
    {
        get => _setAlphaToBlack;
        set
        {
            if (SetProperty(ref _setAlphaToBlack, value))
            {
                if (value)
                    _meshContext.RenderFlags |= Scene3D.RenderContext.ShaderFlags.AlphaAsBlack;
                else
                    _meshContext.RenderFlags &= ~Scene3D.RenderContext.ShaderFlags.AlphaAsBlack;
            }
        }
    }

    private bool _showRedChannel = true;
    public bool ShowRedChannel
    {
        get => _showRedChannel;
        set
        {
            if (SetProperty(ref _showRedChannel, value))
            {
                if (value)
                    _meshContext.RenderFlags |= Scene3D.RenderContext.ShaderFlags.EnableRedChannel;
                else
                    _meshContext.RenderFlags &= ~Scene3D.RenderContext.ShaderFlags.EnableRedChannel;
            }
        }
    }

    private bool _showGreenChannel = true;
    public bool ShowGreenChannel
    {
        get => _showGreenChannel;
        set
        {
            if (SetProperty(ref _showGreenChannel, value))
            {
                if (value)
                    _meshContext.RenderFlags |= Scene3D.RenderContext.ShaderFlags.EnableGreenChannel;
                else
                    _meshContext.RenderFlags &= ~Scene3D.RenderContext.ShaderFlags.EnableGreenChannel;
            }
        }
    }

    private bool _showBlueChannel = true;
    public bool ShowBlueChannel
    {
        get => _showBlueChannel;
        set
        {
            if (SetProperty(ref _showBlueChannel, value))
            {
                if (value)
                    _meshContext.RenderFlags |= Scene3D.RenderContext.ShaderFlags.EnableBlueChannel;
                else
                    _meshContext.RenderFlags &= ~Scene3D.RenderContext.ShaderFlags.EnableBlueChannel;
            }
        }
    }

    private bool _showAlphaChannel = true;
    public bool ShowAlphaChannel
    {
        get => _showAlphaChannel;
        set
        {
            if (SetProperty(ref _showAlphaChannel, value))
            {
                if (value)
                    _meshContext.RenderFlags |= Scene3D.RenderContext.ShaderFlags.EnableAlphaChannel;
                else
                    _meshContext.RenderFlags &= ~Scene3D.RenderContext.ShaderFlags.EnableAlphaChannel;
            }
        }
    }

    private System.Windows.Media.Color _backgroundColor;
    public System.Windows.Media.Color BackgroundColor
    {
        get => _backgroundColor;
        set
        {
            if (SetProperty(ref _backgroundColor, value))
            {
                _meshContext.BackgroundColor = value;
            }
        }
    }

    /// <summary>
    /// Returns the default background color for the current theme.
    /// Dark mode uses the same dark background as the Sequence Editor.
    /// </summary>
    public static System.Windows.Media.Color GetThemeDefaultBackgroundColor()
    {
        return Settings.Global_DarkMode_Enabled
            ? ThemeManager.DarkCanvasMediaColor
            : System.Windows.Media.Color.FromRgb(128, 128, 128);
    }

    #endregion

    #region Commands

    public ICommand PlayPauseCommand { get; }

    #endregion

    /// <summary>
    /// Fires when the animation time changes, either during playback or when the slider is scrubbed.
    /// Only fires in time mode (FaceFx animations).
    /// </summary>
    public event Action<float> AnimTimeChanged;

    /// <summary>
    /// Fires when the playing state changes. True = started playing, False = paused/stopped.
    /// </summary>
    public event Action<bool> IsPlayingChanged;

    /// <summary>
    /// Fires once when a non-looping animation reaches its end.
    /// </summary>
    public event Action AnimationCompleted;

    private bool _animEndFired;

    public AnimationPreviewControl()
    {
        PlayPauseCommand = new GenericCommand(TogglePlayPause);
        DataContext = this;
        _backgroundColor = GetThemeDefaultBackgroundColor();
        InitializeComponent();

        _meshContext = new Scene3D.MeshRenderContext
        {
            BackgroundColor = _backgroundColor,
            UseSrgbColorManagement = true
        };
        // The legacy renderer's default view: looking along +Y
        _meshContext.Camera.Yaw = MathF.PI / 2;
        _meshContext.RenderFlags |= Scene3D.RenderContext.ShaderFlags.AlphaAsBlack;
        SceneViewer.Context = _meshContext;
        SceneViewer.Loaded += SceneViewer_Loaded;
        SceneViewer.ResourcesCreated += SceneViewer_ResourcesCreated;

        ThemeManager.ThemeChanged += OnThemeChanged;
    }

    private void OnThemeChanged(object sender, bool isDarkMode)
    {
        BackgroundColor = GetThemeDefaultBackgroundColor();
    }

    private void SceneViewer_Loaded(object sender, RoutedEventArgs e)
    {
        InitializePreviewIfReady();
    }

    private void SceneViewer_ResourcesCreated(object sender, EventArgs e)
    {
        InitializePreviewIfReady();
    }

    private void InitializePreviewIfReady()
    {
        if (_meshContext.IsReady && !_previewInitialized)
        {
            _meshContext.UpdateScene += OnUpdateScene;
            _meshContext.RenderScene += OnRenderScene;
            _previewInitialized = true;
            SceneViewer.SetShouldRender(true);
        }
    }

    #region Public API

    /// <param name="yaw">Radians from +X towards +Y, in Unreal space (meshes face +X)</param>
    public void SetCameraOrientation(float yaw, float pitch)
    {
        _meshContext.Camera.Yaw = yaw;
        _meshContext.Camera.Pitch = pitch;
    }

    public void LoadSkeletalMesh(ExportEntry skeletalMeshExport)
    {
        LoadSkeletalMesh(PreviewActorModelComponent.Body, skeletalMeshExport);
    }

    public void LoadSkeletalMesh(PreviewActorModelComponent component, ExportEntry skeletalMeshExport)
    {
        if (_disposed || !_meshContext.IsReady || skeletalMeshExport == null) return;

        if (component is not PreviewActorModelComponent.Body)
        {
            LoadAdditionalSkeletalMesh(component, skeletalMeshExport);
            return;
        }

        ResetRenderingMesh();
        _meshPreview?.Dispose();
        _meshPreview = null;
        _skinnedRenderer = null;
        var oldIsPlaying = _animPlayer?.IsPlaying ?? false;
        var oldIsLooping = _animPlayer?.IsLooping ?? true;
        var oldTime = AnimSliderValue;
        _animPlayer = null;
        _skm = null;
        OnPropertyChanged(nameof(CanUseGameShaders));

        try
        {
            var skm = ObjectBinary.From<SkeletalMesh>(skeletalMeshExport);

            if (skm.LODModels.Length is 0)
            {
                throw new Exception("Mesh has no LODs!");
            }
            _meshPreview = new Scene3D.ModelPreview<Scene3D.WorldVertex>(_meshContext, skm, loadOnlyFirstLod: true);

            _skinnedRenderer = new LegacySkinnedMeshRenderer();
            _skinnedRenderer.BuildFromSkeletalMesh(skeletalMeshExport.FileRef.Game, skm.LODModels[0]);

            _skm = skm;
            _meshContext.ErrorText = null;
            RebuildSkeletonBonePairs();
            OnPropertyChanged(nameof(CanUseGameShaders));

            // Rebind any already-loaded additional meshes (Head/Hair) against the new Body RefSkeleton.
            foreach (PreviewMeshComponent additional in _additionalMeshComponents.Values)
            {
                additional.Renderer.BuildFromSkeletalMesh(additional.Game, additional.Mesh.LODModels[0],
                    additional.Mesh.RefSkeleton, _skm.RefSkeleton);
                if (_lastAnimExport == null && _lastFxLine == null)
                {
                    if (additional.Preview is { LODs.Count: > 0 })
                        additional.Renderer.ResetToBindPose(_meshContext.ImmediateContext, additional.Preview.LODs[0].Mesh);
                    if (additional.GameShaderPreview is { LODs.Count: > 0 })
                        additional.Renderer.ResetToBindPose(_meshContext.ImmediateContext, additional.GameShaderPreview.LODs[0].Mesh);
                }
            }

            var mesh = _meshPreview.LODs[0].Mesh;
            // Center camera on mesh
            _meshContext.Camera.FocusDepth = MathF.Max(mesh.TransformedBounds.BoxExtent.Length() * 1.75f, 1f);
            _meshContext.Camera.Position = mesh.TransformedBounds.Origin;
            _meshContext.Camera.Pitch = -MathF.PI / 7.0f;

            // Reload last animation if any
            if (_lastAnimExport != null)
            {
                LoadAnimSequence(_lastAnimExport);
                if (_animPlayer != null)
                {
                    _animPlayer.IsLooping = oldIsLooping;
                    // set to the same frame as before
                    AnimSliderValue = Math.Clamp(oldTime, AnimSliderMin, AnimSliderMax);
                    // keep playing if it was playing before
                    if (oldIsPlaying)
                    {
                        Play();
                    }
                }
            }
            else if (_lastFxLine != null)
            {
                LoadFaceFxAnimation(_lastFxActor, _lastFxAnimSet, _lastFxLine);
            }
            UpdateSkeletonPreview();
            QueueGameShaderPreview();
        }
        catch (Exception ex)
        {
            _meshContext.ErrorText = $"Error loading mesh: {ex.Message}";
            OnPropertyChanged(nameof(PlayPauseIcon));
        }
    }

    private void LoadAdditionalSkeletalMesh(PreviewActorModelComponent component, ExportEntry skeletalMeshExport)
    {
        try
        {
            var skeletalMesh = ObjectBinary.From<SkeletalMesh>(skeletalMeshExport);
            if (skeletalMesh.LODModels.Length is 0)
            {
                throw new Exception("Mesh has no LODs!");
            }

            var preview = new Scene3D.ModelPreview<Scene3D.WorldVertex>(_meshContext, skeletalMesh, loadOnlyFirstLod: true);
            var renderer = new LegacySkinnedMeshRenderer();
            MEGame meshGame = skeletalMeshExport.FileRef.Game;
            renderer.BuildFromSkeletalMesh(meshGame, skeletalMesh.LODModels[0],
                skeletalMesh.RefSkeleton, _skm?.RefSkeleton);

            if (_additionalMeshComponents.Remove(component, out PreviewMeshComponent previousComponent))
            {
                previousComponent.Dispose();
            }
            _additionalMeshComponents[component] = new PreviewMeshComponent
            {
                Preview = preview,
                Mesh = skeletalMesh,
                Game = meshGame,
                Renderer = renderer
            };
            if (_animPlayer != null)
            {
                UpdateSkinningOneShot();
            }
            QueueGameShaderPreview();
            if (_meshContext.ErrorText is not null
                && _meshContext.ErrorText.StartsWith($"Error loading {component.ToString().ToLowerInvariant()} mesh:", StringComparison.Ordinal))
            {
                _meshContext.ErrorText = null;
            }
        }
        catch (Exception ex)
        {
            _meshContext.ErrorText = $"Error loading {component.ToString().ToLowerInvariant()} mesh: {ex.Message}";
        }
    }

    public void ClearSkeletalMesh(PreviewActorModelComponent component)
    {
        if (_disposed) return;

        if (component is PreviewActorModelComponent.Body)
        {
            Clear();
            return;
        }

        if (_additionalMeshComponents.Remove(component, out PreviewMeshComponent meshComponent))
        {
            meshComponent.Dispose();
        }
    }

    public void LoadAnimSequence(ExportEntry animSequenceExport, AnimSequence preparedAnimation = null)
    {
        if (_disposed) return;

        bool resume = false;
        if (_animPlayer?.IsPlaying is true)
        {
            resume = true;
            Pause();
        }
        _lastAnimExport = animSequenceExport;
        _lastFxActor = null;
        _lastFxAnimSet = null;
        _lastFxLine = null;
        _animEndFired = false;
        if (_skm == null) return;

        try
        {
            var animSequence = preparedAnimation ?? ObjectBinary.From<AnimSequence>(animSequenceExport);
            if (preparedAnimation is null)
                animSequence.DecompressAnimationData();

            // Create or reuse AnimSequencePlayer
            if (_animPlayer is not AnimSequencePlayer animSeqPlayer)
                _animPlayer = animSeqPlayer = new AnimSequencePlayer(_skm) { PlaybackSpeed = (float)PlaybackSpeed };

            animSeqPlayer.ClearBlend();
            animSeqPlayer.IsLooping = true;
            animSeqPlayer.SetAnimation(animSequence, _packageCache, animationDataIsPrepared: true);
            if (!_skm.RefSkeleton.Any(bone =>
                    animSequence.Bones.Contains(bone.Name.Instanced, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This animation has no bones in common with the selected mesh.");
            _meshContext.ErrorText = null;

            SetSliderState(isTimeMode: false, min: 0, max: Math.Max(0, animSeqPlayer.TotalFrames - 1), value: 0);

            if (resume)
            {
                Play();
            }
            else
            {
                UpdateSkinningOneShot();
            }
        }
        catch (Exception ex)
        {
            _animPlayer = null;
            _meshContext.ErrorText = $"Error loading animation: {ex.Message}";
        }
        OnPropertyChanged(nameof(PlayPauseIcon));
    }

    public void LoadAnimSequenceTimeline(IEnumerable<AnimationTimelineClip> clips)
    {
        if (_disposed) return;

        if (_animPlayer?.IsPlaying is true)
        {
            Pause();
        }
        _lastAnimExport = null;
        _lastFxActor = null;
        _lastFxAnimSet = null;
        _lastFxLine = null;
        _animEndFired = false;
        if (_skm == null) return;

        try
        {
            if (_animPlayer is not AnimSequencePlayer animSeqPlayer)
            {
                _animPlayer = animSeqPlayer = new AnimSequencePlayer(_skm) { PlaybackSpeed = (float)PlaybackSpeed };
            }

            var scheduledClips = new List<AnimSequencePlayer.ScheduledAnimationClip>();
            foreach (AnimationTimelineClip clip in clips)
            {
                if (clip.AnimationExport == null)
                {
                    continue;
                }

                var animation = ObjectBinary.From<AnimSequence>(clip.AnimationExport);
                animation.DecompressAnimationData();
                scheduledClips.Add(new AnimSequencePlayer.ScheduledAnimationClip
                {
                    Animation = animation,
                    StartTime = clip.StartTime,
                    EndTime = clip.EndTime,
                    AnimationStartTime = clip.AnimationStartTime,
                    AnimationEndTime = clip.AnimationEndTime,
                    PlayRate = clip.PlayRate,
                    BlendInDuration = clip.BlendInDuration,
                    BlendOutDuration = clip.BlendOutDuration,
                    Weight = clip.Weight,
                    Loop = clip.Loop,
                    IsBaseLayer = clip.IsBaseLayer,
                    UseMotionBoneMask = clip.UseMotionBoneMask,
                });
            }

            animSeqPlayer.SetAnimationTimeline(scheduledClips, _packageCache);
            animSeqPlayer.IsLooping = false;
            _meshContext.ErrorText = null;

            SetSliderState(isTimeMode: true, min: animSeqPlayer.StartTime, max: animSeqPlayer.EndTime, value: animSeqPlayer.StartTime);
            UpdateSkinningOneShot();
        }
        catch (Exception ex)
        {
            _meshContext.ErrorText = $"Error loading animation timeline: {ex.Message}";
        }
        OnPropertyChanged(nameof(PlayPauseIcon));
    }

    /// <summary>
    /// Loads an AnimSequence for single-shot (non-looping) playback.
    /// When the animation reaches its end, <see cref="AnimationCompleted"/> will fire.
    /// </summary>
    public void LoadAnimSequenceNonLooping(ExportEntry animSequenceExport)
    {
        LoadAnimSequence(animSequenceExport);
        if (_animPlayer != null)
        {
            _animPlayer.IsLooping = false;
            _animEndFired = false;
        }
    }

    /// <summary>
    /// Crossfades from the current animation pose to a new AnimSequence over <paramref name="blendDuration"/> seconds.
    /// The new animation plays in non-looping mode; <see cref="AnimationCompleted"/> fires when it reaches its end.
    /// </summary>
    public void CrossfadeToAnimSequence(ExportEntry animSequenceExport, float blendDuration)
    {
        if (_disposed) return;

        _lastAnimExport = animSequenceExport;
        _lastFxActor = null;
        _lastFxAnimSet = null;
        _lastFxLine = null;
        _animEndFired = false;
        if (_skm == null) return;

        try
        {
            var animSequence = ObjectBinary.From<AnimSequence>(animSequenceExport);
            animSequence.DecompressAnimationData();

            if (_animPlayer is not AnimSequencePlayer animSeqPlayer)
                _animPlayer = animSeqPlayer = new AnimSequencePlayer(_skm) { PlaybackSpeed = (float)PlaybackSpeed };

            float safeBlendDuration = float.IsFinite(blendDuration) && blendDuration > 0f ? blendDuration : 0f;
            animSeqPlayer.CrossfadeTo(animSequence, safeBlendDuration, _packageCache, animationDataIsPrepared: true);
            if (!_skm.RefSkeleton.Any(bone =>
                    animSequence.Bones.Contains(bone.Name.Instanced, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This animation has no bones in common with the selected mesh.");

            animSeqPlayer.IsLooping = false;
            _meshContext.ErrorText = null;

            SetSliderState(isTimeMode: false, min: 0, max: Math.Max(0, animSeqPlayer.TotalFrames - 1), value: 0);

            if (!animSeqPlayer.IsPlaying)
            {
                Play();
            }
            else
            {
                UpdateSkinningOneShot();
            }
        }
        catch (Exception ex)
        {
            _animPlayer = null;
            _meshContext.ErrorText = $"Error loading animation: {ex.Message}";
        }
        OnPropertyChanged(nameof(PlayPauseIcon));
    }

    /// <summary>
    /// Loads a FaceFx animation line for playback. The slider will be time-based (in seconds),
    /// with minimum at <see cref="FaceFxPlayer.StartTime"/> (which may be negative).
    /// When <paramref name="animSet"/> is null the line is expected to come from <paramref name="fxActor"/> directly
    /// </summary>
    public void LoadFaceFxAnimation(FaceFXAsset fxActor, FaceFXAnimSet animSet, FaceFXLine line)
    {
        if (_disposed) return;

        if (_animPlayer?.IsPlaying is true)
        {
            Pause();
        }
        _lastAnimExport = null;
        _lastFxActor = fxActor;
        _lastFxAnimSet = animSet;
        _lastFxLine = line;
        _animEndFired = false;
        if (_skm == null) return;

        try
        {
            // Create or reuse FaceFxPlayer
            if (_animPlayer is not FaceFxPlayer faceFxPlayer)
                _animPlayer = faceFxPlayer = new FaceFxPlayer(_skm) { PlaybackSpeed = (float)PlaybackSpeed };

            faceFxPlayer.FxActor = fxActor;
            faceFxPlayer.AnimSet = animSet;
            faceFxPlayer.SetFaceFXLine(line);
            _meshContext.ErrorText = null;

            SetSliderState(isTimeMode: true, min: faceFxPlayer.StartTime, max: faceFxPlayer.EndTime, value: faceFxPlayer.StartTime);
            UpdateSkinningOneShot();
        }
        catch (Exception ex)
        {
            _meshContext.ErrorText = $"Error loading FaceFx animation: {ex.Message}";
        }
        OnPropertyChanged(nameof(PlayPauseIcon));
    }

    private void SetSliderState(bool isTimeMode, double min, double max, double value)
    {
        _suppressSliderSync = true;
        try
        {
            IsTimeMode = isTimeMode;
            AnimSliderMin = min;
            AnimSliderMax = max;
            _animSliderValue = value;
            OnPropertyChanged(nameof(AnimSliderValue));
            OnPropertyChanged(nameof(AnimPositionText));
        }
        finally
        {
            _suppressSliderSync = false;
        }
    }

    public void ClearAnimation()
    {
        if (_disposed) return;

        Pause();
        _lastAnimExport = null;
        _lastFxActor = null;
        _lastFxAnimSet = null;
        _lastFxLine = null;
        _animEndFired = false;
        if (_animPlayer is FaceFxPlayer ffp)
            ffp.SetFaceFXLine(null);
        // A cleared FaceFx player returns no skinning matrices. Animation load failures may leave no player.
        // In both cases, create a reference-pose player so the previously animated vertices can be restored.
        if (_animPlayer is not AnimSequencePlayer && _skm is not null)
            _animPlayer = new AnimSequencePlayer(_skm) { PlaybackSpeed = (float)PlaybackSpeed };
        if (_animPlayer is AnimSequencePlayer asp)
        {
            asp.ClearBlend();
            asp.IsLooping = true;
            asp.SetAnimation(null);
        }
        UpdateSkinningOneShot(forceAllPreviews: true);
        _meshContext.ErrorText = null;
        SetSliderState(isTimeMode: false, min: 0, max: 0, value: 0);
        OnPropertyChanged(nameof(PlayPauseIcon));
    }

    public void Clear()
    {
        if (_disposed) return;

        ResetRenderingMesh();
        _lastAnimExport = null;
        _lastFxActor = null;
        _lastFxAnimSet = null;
        _lastFxLine = null;
        _animEndFired = false;
        _meshPreview?.Dispose();
        _meshPreview = null;
        foreach (PreviewMeshComponent meshComponent in _additionalMeshComponents.Values)
        {
            meshComponent.Dispose();
        }
        _additionalMeshComponents.Clear();
        _skinnedRenderer = null;
        _animPlayer = null;
        _skm = null;
        _meshContext.ErrorText = null;
        _packageCache.ReleasePackages();
        OnPropertyChanged(nameof(CanUseGameShaders));
        OnPropertyChanged(nameof(PlayPauseIcon));
        SetSliderState(isTimeMode: false, min: 0, max: 0, value: 0);
        if (_loadingShaders)
        {
            _pendingEmptyCaches = true;
        }
        else
        {
            _meshContext.EmptyCaches();
        }
    }

    public void TogglePlayPause()
    {
        if (_disposed || _animPlayer == null) return;
        if (!_animPlayer.IsPlaying)
        {
            Play();
        }
        else
        {
            Pause();
        }
    }

    public void Play()
    {
        if (_disposed || _animPlayer == null) return;
        if (!_animPlayer.IsLooping && _animPlayer.Duration > 0 && _animPlayer.CurrentTime >= _animPlayer.EndTime)
        {
            _animPlayer.CurrentTime = _animPlayer.StartTime;
            _animEndFired = false;
            UpdateSkinningOneShot();
        }
        _animPlayer.IsPlaying = true;
        OnPropertyChanged(nameof(PlayPauseIcon));
        IsPlayingChanged?.Invoke(true);
    }

    public void Pause()
    {
        if (_disposed || _animPlayer == null) return;
        _animPlayer.IsPlaying = false;
        OnPropertyChanged(nameof(PlayPauseIcon));
        IsPlayingChanged?.Invoke(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetRenderingMesh();
        ThemeManager.ThemeChanged -= OnThemeChanged;
        if (SceneViewer != null)
        {
            SceneViewer.Loaded -= SceneViewer_Loaded;
            SceneViewer.ResourcesCreated -= SceneViewer_ResourcesCreated;
        }
        if (_previewInitialized)
        {
            _meshContext.UpdateScene -= OnUpdateScene;
            _meshContext.RenderScene -= OnRenderScene;
            _previewInitialized = false;
        }
        _meshPreview?.Dispose();
        _meshPreview = null;
        foreach (PreviewMeshComponent meshComponent in _additionalMeshComponents.Values)
        {
            meshComponent.Dispose();
        }
        _additionalMeshComponents.Clear();
        _skinnedRenderer = null;
        _animPlayer = null;
        _skm = null;
        _lastAnimExport = null;
        _lastFxActor = null;
        _lastFxAnimSet = null;
        _lastFxLine = null;
        _packageCache.Dispose();
        if (_loadingShaders)
        {
            SceneViewer?.SetShouldRender(false);
        }
        else
        {
            SceneViewer?.Dispose();
        }
    }

    #endregion

    #region Internal Rendering

    private bool HasValidBodyPreview => _meshPreview is { LODs.Count: > 0 };

    private BoxSphereBounds GetActiveBodyBounds()
    {
        if (RenderGameShader && _gameShaderPreview is { LODs.Count: > 0 })
        {
            return _gameShaderPreview.LODs[0].Mesh.TransformedBounds;
        }
        return _meshPreview.LODs[0].Mesh.TransformedBounds;
    }

    private void UpdateSkinningOneShot(bool forceAllPreviews = false)
    {
        if (_disposed || _skinnedRenderer == null || _meshPreview == null || _animPlayer == null) return;
        if (!_meshContext.IsReady || _meshPreview.LODs.Count == 0) return;

        Matrix4x4[] skinningMatrices = _animPlayer.ComputeSkinningMatrices();
        if (skinningMatrices is not { Length: > 0 }) return;

        bool updateStandard = forceAllPreviews || !RenderGameShader || RenderWireframe || _gameShaderPreview is not { LODs.Count: > 0 };
        bool updateGameShader = forceAllPreviews || RenderGameShader;

        if (updateStandard)
        {
            _skinnedRenderer.UpdateSkinning(_meshContext.ImmediateContext, _meshPreview.LODs[0].Mesh, skinningMatrices);
        }
        if (updateGameShader && _gameShaderPreview is { LODs.Count: > 0 })
        {
            _skinnedRenderer.UpdateSkinning(_meshContext.ImmediateContext, _gameShaderPreview.LODs[0].Mesh, skinningMatrices);
        }
        foreach (PreviewMeshComponent meshComponent in _additionalMeshComponents.Values)
        {
            if (meshComponent.Preview is { LODs.Count: > 0 })
            {
                bool updateComponentStandard = updateStandard || meshComponent.GameShaderPreview is not { LODs.Count: > 0 };
                if (updateComponentStandard)
                {
                    meshComponent.Renderer.UpdateSkinning(_meshContext.ImmediateContext,
                        meshComponent.Preview.LODs[0].Mesh, skinningMatrices);
                }
                if (updateGameShader && meshComponent.GameShaderPreview is { LODs.Count: > 0 })
                {
                    meshComponent.Renderer.UpdateSkinning(_meshContext.ImmediateContext,
                        meshComponent.GameShaderPreview.LODs[0].Mesh, skinningMatrices);
                }
            }
        }
        UpdateSkeletonPreview(_animPlayer.BoneComponentSpaceTransforms);
    }

    private void OnUpdateScene(object sender, float timestep)
    {
        if (_disposed || _skinnedRenderer == null || !HasValidBodyPreview) return;

        bool isPlaying = _animPlayer is { IsPlaying: true };
        bool reachedNonLoopingEnd = false;

        if (isPlaying)
        {
            var oldTime = _animPlayer.CurrentTime;
            _animPlayer.AdvanceTime(timestep);
            if (_animPlayer.CurrentTime < oldTime)
            {
                IsPlayingChanged?.Invoke(true);
            }

            if (!_animPlayer.IsLooping && !_animEndFired
                && _animPlayer.CurrentTime >= _animPlayer.EndTime)
            {
                reachedNonLoopingEnd = true;
            }
        }

        // FaceFx must be re-calced every frame, even when not playing, so that preview works properly in the editor
        if (isPlaying || _animPlayer is FaceFxPlayer)
        {
            UpdateSkinningOneShot();
        }

        if (isPlaying)
        {
            // Mirror back to slider without triggering setter logic; skip redundant bindings when unchanged
            double newSliderValue = IsTimeMode
                ? _animPlayer.CurrentTime
                : (_animPlayer is AnimSequencePlayer seqPlayer ? seqPlayer.CurrentFrame : _animPlayer.CurrentTime);
            if (newSliderValue != _animSliderValue)
            {
                _animSliderValue = newSliderValue;
                OnPropertyChanged(nameof(AnimSliderValue));
                OnPropertyChanged(nameof(AnimPositionText));
            }

            if (IsTimeMode)
                AnimTimeChanged?.Invoke(_animPlayer.CurrentTime);
        }

        if (reachedNonLoopingEnd)
        {
            _animEndFired = true;
            AnimationCompleted?.Invoke();

            // Stop playing if no listener switched or restarted the animation, so we don't keep
            // re-skinning a frozen final frame every tick.
            if (!_disposed && _animPlayer != null && !_animPlayer.IsLooping
                && _animPlayer.IsPlaying && _animPlayer.CurrentTime >= _animPlayer.EndTime)
            {
                _animPlayer.IsPlaying = false;
                OnPropertyChanged(nameof(PlayPauseIcon));
                IsPlayingChanged?.Invoke(false);
            }
        }
    }

    public void FocusPreview()
    {
        if (!HasValidBodyPreview)
        {
            return;
        }

        BoxSphereBounds bounds = GetActiveBodyBounds();
        _meshContext.Camera.FocusDepth = MathF.Max(bounds.BoxExtent.Length() * 1.75f, 1f);
        _meshContext.Camera.Position = bounds.Origin;
        _meshContext.Camera.Pitch = -MathF.PI / 7.0f;
        if (_meshContext.Camera.FirstPerson)
        {
            _meshContext.Camera.Position -= _meshContext.Camera.CameraForward * _meshContext.Camera.FocusDepth;
        }
    }

    private void OnRenderScene(object sender, EventArgs e)
    {
        if (_disposed || _loadingShaders || !HasValidBodyPreview)
        {
            return;
        }
        if (RemoveOffset)
        {
            _meshContext.Camera.Position = GetActiveBodyBounds().Origin;
        }
        _meshContext.Wireframe = false;
        try
        {
            RenderMaterialPreviews();
        }
        catch (Exception ex) when (RenderGameShader)
        {
            ReportGameShaderFailure(ex);
            RenderMaterialPreviews();
        }
        if (RenderWireframe)
        {
            RenderWireframePreview(_meshPreview);
            foreach (PreviewMeshComponent component in _additionalMeshComponents.Values)
                RenderWireframePreview(component.Preview);
        }
        if (ShowSkeleton)
            RenderSkeletonPreview();
        _meshContext.Wireframe = false;
    }

    #endregion
}

internal sealed class LegacySkinnedMeshRenderer
{
    private SkinVertex[] _skinVertices;

    private struct SkinVertex
    {
        public Vector3 BindPosition;
        public Vector3 BindNormal;
        public Vector3 BindTangent;
        public float NormalW;
        public Vector2 UV;
        public int Bone0;
        public int Bone1;
        public int Bone2;
        public int Bone3;
        public float Weight0;
        public float Weight1;
        public float Weight2;
        public float Weight3;
    }

    public void BuildFromSkeletalMesh(MEGame game, StaticLODModel lodModel)
        => BuildFromSkeletalMesh(game, lodModel, null, null);

    public void BuildFromSkeletalMesh(MEGame game, StaticLODModel lodModel, MeshBone[] sourceSkeleton,
        MeshBone[] animationSkeleton)
    {
        bool isME1 = game == MEGame.ME1;
        int vertexCount = isME1 ? lodModel.ME1VertexBufferGPUSkin.Length : (int)lodModel.NumVertices;
        _skinVertices = new SkinVertex[vertexCount];
        int[] boneMap = BuildAnimationBoneMap(sourceSkeleton, animationSkeleton);
        SkelMeshChunk[] chunks = lodModel.Chunks;
        int chunkCursor = 0;

        if (isME1)
        {
            for (int v = 0; v < vertexCount; v++)
            {
                var sv = lodModel.ME1VertexBufferGPUSkin[v];
                var chunk = FindChunkForVertex(chunks, v, ref chunkCursor);
                ref var skinVert = ref _skinVertices[v];
                skinVert.BindPosition = sv.Position;
                skinVert.BindNormal = (Vector3)sv.TangentZ;
                skinVert.BindTangent = (Vector3)sv.TangentX;
                skinVert.NormalW = ((Vector4)sv.TangentZ).W;
                skinVert.UV = sv.UV;
                ResolveInfluences(ref skinVert, sv.InfluenceBones, sv.InfluenceWeights, chunk, boneMap);
            }
        }
        else
        {
            for (int v = 0; v < vertexCount; v++)
            {
                var gv = lodModel.VertexBufferGPUSkin.VertexData[v];
                var chunk = FindChunkForVertex(chunks, v, ref chunkCursor);
                ref var skinVert = ref _skinVertices[v];
                skinVert.BindPosition = gv.Position;
                skinVert.BindNormal = (Vector3)gv.TangentZ;
                skinVert.BindTangent = (Vector3)gv.TangentX;
                skinVert.NormalW = ((Vector4)gv.TangentZ).W;
                skinVert.UV = gv.UV;
                ResolveInfluences(ref skinVert, gv.InfluenceBones, gv.InfluenceWeights, chunk, boneMap);
            }
        }
    }

    private static SkelMeshChunk FindChunkForVertex(SkelMeshChunk[] chunks, int vertexIndex, ref int chunkCursor)
    {
        if (chunks is not { Length: > 0 })
        {
            return null;
        }

        // Vertices are normally laid out sequentially across chunks; check current and next chunk first (O(1) amortized).
        for (int i = chunkCursor; i < chunks.Length; i++)
        {
            SkelMeshChunk chunk = chunks[i];
            int chunkStart = (int)chunk.BaseVertexIndex;
            int chunkEnd = chunkStart + chunk.NumRigidVertices + chunk.NumSoftVertices;
            if (vertexIndex >= chunkStart && vertexIndex < chunkEnd)
            {
                chunkCursor = i;
                return chunk;
            }
        }

        for (int i = 0; i < chunkCursor; i++)
        {
            SkelMeshChunk chunk = chunks[i];
            int chunkStart = (int)chunk.BaseVertexIndex;
            int chunkEnd = chunkStart + chunk.NumRigidVertices + chunk.NumSoftVertices;
            if (vertexIndex >= chunkStart && vertexIndex < chunkEnd)
            {
                chunkCursor = i;
                return chunk;
            }
        }

        return chunks[0];
    }

    private static void ResolveInfluences(ref SkinVertex skinVert, Influences bones, Influences weights,
        SkelMeshChunk chunk, int[] boneMap)
    {
        skinVert.Bone0 = ResolveBoneIndex(bones[0], chunk, boneMap);
        skinVert.Bone1 = ResolveBoneIndex(bones[1], chunk, boneMap);
        skinVert.Bone2 = ResolveBoneIndex(bones[2], chunk, boneMap);
        skinVert.Bone3 = ResolveBoneIndex(bones[3], chunk, boneMap);

        float w0 = weights[0] / 255f;
        float w1 = weights[1] / 255f;
        float w2 = weights[2] / 255f;
        float w3 = weights[3] / 255f;
        float total = w0 + w1 + w2 + w3;
        if (total > 0)
        {
            float invTotal = 1f / total;
            skinVert.Weight0 = w0 * invTotal;
            skinVert.Weight1 = w1 * invTotal;
            skinVert.Weight2 = w2 * invTotal;
            skinVert.Weight3 = w3 * invTotal;
        }
        else
        {
            skinVert.Weight0 = 1f;
            skinVert.Weight1 = 0f;
            skinVert.Weight2 = 0f;
            skinVert.Weight3 = 0f;
        }
    }

    private static int ResolveBoneIndex(byte influenceBone, SkelMeshChunk chunk, int[] boneMap)
    {
        int sourceIndex = chunk is not null && influenceBone < chunk.BoneMap.Length ? chunk.BoneMap[influenceBone] : 0;
        return boneMap is not null && (uint)sourceIndex < (uint)boneMap.Length ? boneMap[sourceIndex] : sourceIndex;
    }

    private static int[] BuildAnimationBoneMap(MeshBone[] sourceSkeleton, MeshBone[] animationSkeleton)
    {
        if (sourceSkeleton is null || animationSkeleton is null || ReferenceEquals(sourceSkeleton, animationSkeleton))
        {
            return null;
        }

        var animationBones = new Dictionary<string, int>(animationSkeleton.Length, StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < animationSkeleton.Length; index++)
        {
            animationBones.TryAdd(animationSkeleton[index].Name.Name, index);
        }

        int[] map = new int[sourceSkeleton.Length];
        for (int sourceIndex = 0; sourceIndex < sourceSkeleton.Length; sourceIndex++)
        {
            int candidate = sourceIndex;
            int depth = 0;
            while (candidate >= 0 && candidate < sourceSkeleton.Length && depth++ < sourceSkeleton.Length
                   && !animationBones.TryGetValue(sourceSkeleton[candidate].Name.Name, out map[sourceIndex]))
            {
                int parent = sourceSkeleton[candidate].ParentIndex;
                candidate = parent == candidate ? -1 : parent;
            }
        }
        return map;
    }

    public void ResetToBindPose(SharpDX.Direct3D11.DeviceContext context, Scene3D.Mesh<Scene3D.WorldVertex> mesh)
    {
        if (_skinVertices == null || mesh == null) return;

        Span<Scene3D.WorldVertex> vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        int vertexCount = Math.Min(_skinVertices.Length, vertices.Length);
        for (int i = 0; i < vertexCount; i++)
        {
            ref var sv = ref _skinVertices[i];
            vertices[i] = new Scene3D.WorldVertex(sv.BindPosition, new Vector4(sv.BindNormal, 0), sv.UV);
        }

        UploadSkinnedVertices(context, mesh);
    }

    public void ResetToBindPose(SharpDX.Direct3D11.DeviceContext context, Scene3D.Mesh<Scene3D.LEVertex> mesh)
    {
        if (_skinVertices == null || mesh == null) return;

        Span<Scene3D.LEVertex> vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        int vertexCount = Math.Min(_skinVertices.Length, vertices.Length);
        for (int i = 0; i < vertexCount; i++)
        {
            ref var sv = ref _skinVertices[i];
            vertices[i] = vertices[i].WithSkinnedGeometry(sv.BindPosition, sv.BindTangent, new Vector4(sv.BindNormal, sv.NormalW));
        }

        UploadSkinnedVertices(context, mesh);
    }

    public void UpdateSkinning(SharpDX.Direct3D11.DeviceContext context, Scene3D.Mesh<Scene3D.WorldVertex> mesh, AnimPlayer animPlayer)
        => UpdateSkinning(context, mesh, animPlayer?.ComputeSkinningMatrices());

    public void UpdateSkinning(SharpDX.Direct3D11.DeviceContext context, Scene3D.Mesh<Scene3D.WorldVertex> mesh, Matrix4x4[] skinningMatrices)
    {
        if (_skinVertices == null || mesh == null || skinningMatrices is not { Length: > 0 })
            return;

        Span<Scene3D.WorldVertex> vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        int vertexCount = Math.Min(_skinVertices.Length, vertices.Length);
        for (int i = 0; i < vertexCount; i++)
        {
            ref var sv = ref _skinVertices[i];

            var blended = BlendMatrix(
                skinningMatrices, sv.Bone0, sv.Weight0,
                sv.Bone1, sv.Weight1,
                sv.Bone2, sv.Weight2,
                sv.Bone3, sv.Weight3);

            var skinnedPos = Vector3.Transform(sv.BindPosition, blended);
            var skinnedNormal = Vector3.TransformNormal(sv.BindNormal, blended);

            // The renderer draws in Unreal space
            vertices[i] = new Scene3D.WorldVertex(skinnedPos, new Vector4(skinnedNormal, 0), sv.UV);
        }

        UploadSkinnedVertices(context, mesh);
    }

    public void UpdateSkinning(SharpDX.Direct3D11.DeviceContext context,
        Scene3D.Mesh<Scene3D.LEVertex> mesh, AnimPlayer animPlayer)
        => UpdateSkinning(context, mesh, animPlayer?.ComputeSkinningMatrices());

    public void UpdateSkinning(SharpDX.Direct3D11.DeviceContext context,
        Scene3D.Mesh<Scene3D.LEVertex> mesh, Matrix4x4[] skinningMatrices)
    {
        if (_skinVertices == null || mesh == null || skinningMatrices is not { Length: > 0 })
            return;

        Span<Scene3D.LEVertex> vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        int vertexCount = Math.Min(_skinVertices.Length, vertices.Length);
        for (int i = 0; i < vertexCount; i++)
        {
            ref var vertex = ref _skinVertices[i];
            var transform = BlendMatrix(skinningMatrices, vertex.Bone0, vertex.Weight0, vertex.Bone1, vertex.Weight1,
                vertex.Bone2, vertex.Weight2, vertex.Bone3, vertex.Weight3);
            Vector3 position = Vector3.Transform(vertex.BindPosition, transform);
            Vector3 normal = Vector3.TransformNormal(vertex.BindNormal, transform);
            Vector3 tangent = Vector3.TransformNormal(vertex.BindTangent, transform);
            vertices[i] = vertices[i].WithSkinnedGeometry(position, tangent, new Vector4(normal, vertex.NormalW));
        }

        UploadSkinnedVertices(context, mesh);
    }

    private static void UploadSkinnedVertices<TVertex>(SharpDX.Direct3D11.DeviceContext context, Scene3D.Mesh<TVertex> mesh)
        where TVertex : Scene3D.IVertexBase
    {
        if (mesh.IsDynamic && mesh.VertexBuffer != null)
        {
            mesh.UpdateVertices(context);
        }
        else
        {
            mesh.RebuildBuffer(context.Device);
        }
    }

    private static Matrix4x4 BlendMatrix(Matrix4x4[] matrices, int b0, float w0, int b1, float w1, int b2, float w2, int b3, float w3)
    {
        uint len = (uint)matrices.Length;
        Matrix4x4 m0 = matrices[(uint)b0 < len ? b0 : 0];
        if (w1 == 0f && w2 == 0f && w3 == 0f)
        {
            return w0 == 1f ? m0 : m0 * w0;
        }

        Matrix4x4 m = m0 * w0;
        if (w1 > 0f && (uint)b1 < len) m += matrices[b1] * w1;
        if (w2 > 0f && (uint)b2 < len) m += matrices[b2] * w2;
        if (w3 > 0f && (uint)b3 < len) m += matrices[b3] * w3;
        return m;
    }
}
