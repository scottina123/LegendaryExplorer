using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LegendaryExplorer.Tools.AssetDatabase;
using LegendaryExplorer.Tools.InterpEditor;
using LegendaryExplorer.Tools.LevelEditor;
using LegendaryExplorerCore.Dialogue;
using LegendaryExplorerCore.GameFilesystem;
using LegendaryExplorerCore.Packages;
using LegendaryExplorerCore.Unreal;
using LegendaryExplorerCore.Unreal.BinaryConverters;
using LegendaryExplorerCore.Unreal.ObjectInfo;
using WpfKey = System.Windows.Input.Key;

namespace LegendaryExplorer.UserControls.ExportLoaderControls;

public partial class CurveEditor3D
{
    // Decompressed AnimSequence cache: eliminates repeated ObjectBinary.From + DecompressAnimationData
    // when activating nodes, scrubbing, or projecting active-path actor snapshots.
    private readonly Dictionary<(IMEPackage Package, int UIndex), (bool DataChanged, AnimSequence Sequence)> decompressedAnimCache = [];

    // Per-node camera boom & AnimControl caches
    private bool followCutsceneCamera = true;
    private float playbackSpeed = 1f;
    private bool showViewportHud = true;
    private string hudNodeBadge = string.Empty;
    private string hudSpeakerText = string.Empty;
    private string hudSubtitleText = string.Empty;
    private string hudCameraAndLightText = string.Empty;
    private string activeCameraHudName = string.Empty;

    public static float[] AvailablePlaybackSpeeds { get; } = [0.25f, 0.5f, 1f, 1.5f, 2f];

    public bool FollowCutsceneCamera
    {
        get => followCutsceneCamera;
        set
        {
            if (SetProperty(ref followCutsceneCamera, value))
            {
                if (value && activeDialogueTimelineSegment is not null)
                {
                    float localTime = Math.Clamp(dialogueTimelineCurrentTime - activeDialogueTimelineSegment.StartTime,
                        0f, activeDialogueTimelineSegment.Duration);
                    ApplyPlaybackViewportCameraAtTime(localTime);
                    SceneViewer?.MarkRenderDirty();
                }
            }
        }
    }

    public float PlaybackSpeed
    {
        get => playbackSpeed;
        set => SetProperty(ref playbackSpeed, Math.Clamp(value, 0.1f, 4f));
    }

    public bool ShowViewportHud
    {
        get => showViewportHud;
        set
        {
            if (SetProperty(ref showViewportHud, value))
            {
                OnPropertyChanged(nameof(ShowActiveViewportHud));
            }
        }
    }

    public bool ShowActiveViewportHud => showViewportHud && !string.IsNullOrEmpty(hudNodeBadge);

    public string HudNodeBadge
    {
        get => hudNodeBadge;
        private set
        {
            if (SetProperty(ref hudNodeBadge, value))
            {
                OnPropertyChanged(nameof(ShowActiveViewportHud));
            }
        }
    }

    public string HudSpeakerText
    {
        get => hudSpeakerText;
        private set => SetProperty(ref hudSpeakerText, value);
    }

    public string HudSubtitleText
    {
        get => hudSubtitleText;
        private set => SetProperty(ref hudSubtitleText, value);
    }

    public string HudCameraAndLightText
    {
        get => hudCameraAndLightText;
        private set => SetProperty(ref hudCameraAndLightText, value);
    }

    internal AnimSequence GetCachedDecompressedAnimSequence(ExportEntry animExport)
    {
        if (animExport is null)
        {
            return null;
        }
        var key = (animExport.FileRef, animExport.UIndex);
        if (decompressedAnimCache.TryGetValue(key, out var cached)
            && cached.DataChanged == animExport.DataChanged)
        {
            return cached.Sequence;
        }
        AnimSequence seq = ObjectBinary.From<AnimSequence>(animExport);
        seq.DecompressAnimationData();
        decompressedAnimCache[key] = (animExport.DataChanged, seq);
        return seq;
    }

    private void ClearDecompressedAnimCache() => decompressedAnimCache.Clear();

    /// <summary>
    /// Extracts enhanced ME3_Blender-derived tracks (Lighting, Visibility, Pre-parsed SwitchCamera,
    /// AnimControl / Camera_World booms) from all active InterpDatas of a dialogue node.
    /// </summary>
    private void PopulateEnhancedSegmentTracks(DialogueSegmentRuntime runtime, IEnumerable<ExportEntry> interpDatas)
    {
        var lightingTracks = new List<DialoguePreviewTracks.LightingTrack>();
        var visibilityTracks = new List<DialoguePreviewTracks.VisibilityTrack>();
        var switchCameraTracks = new List<DialoguePreviewTracks.SwitchCameraTrackData>();
        var cameraBooms = new Dictionary<string, DialoguePreviewTracks.AnimControlTrackData>(StringComparer.OrdinalIgnoreCase);
        var directorCutTimes = new List<float>();

        foreach (DirectorPlaybackOption director in runtime.DirectorTracks)
        {
            foreach (DirectorCameraCut cut in director.Cuts)
            {
                directorCutTimes.Add(cut.Time);
            }
        }
        directorCutTimes.Sort();

        foreach (ExportEntry interpData in interpDatas.Where(e => e is not null))
        {
            ExportEntry selectedSceneGroup = GetSelectedSceneShopGroup(interpData, runtime.Segment);
            ExportEntry[] groups = GetActiveInterpGroups(interpData, selectedSceneGroup).ToArray();
            foreach (ExportEntry group in groups)
            {
                string groupName = GetInterpGroupName(group);
                PreviewActorConfiguration groupActor = previewActors
                    .Select(candidate => new { Actor = candidate, Score = GetActorGroupMatchScore(group, candidate.ActorTag) })
                    .Where(candidate => candidate.Score > 0)
                    .OrderByDescending(candidate => candidate.Score)
                    .Select(candidate => candidate.Actor)
                    .FirstOrDefault();

                foreach (ExportEntry track in GetReferencedExports(group, "InterpTracks"))
                {
                    if (track.IsA("BioEvtSysTrackLighting"))
                    {
                        IReadOnlyList<DialoguePreviewTracks.LightingKey> keys =
                            DialoguePreviewTracks.ParseLightingKeys(track, previewActorGesturePackageCache);
                        if (keys.Count > 0)
                        {
                            string actorTag = GetDirectionTrackActorTag(track) ?? groupActor?.ActorTag ?? groupName;
                            if (!string.IsNullOrWhiteSpace(actorTag))
                            {
                                lightingTracks.Add(new DialoguePreviewTracks.LightingTrack
                                {
                                    ActorTag = actorTag,
                                    Group = group,
                                    Track = track,
                                    Keys = keys,
                                });
                            }
                        }
                    }
                    else if (track.IsA("InterpTrackVisibility"))
                    {
                        string actorTag = groupActor?.ActorTag ?? groupName;
                        if (!string.IsNullOrWhiteSpace(actorTag))
                        {
                            DialoguePreviewTracks.VisibilityTrack vis =
                                DialoguePreviewTracks.ParseVisibilityTrack(track, actorTag);
                            if (vis is not null)
                            {
                                visibilityTracks.Add(vis);
                            }
                        }
                    }
                    else if (track.IsA("BioEvtSysTrackSwitchCamera"))
                    {
                        DialoguePreviewTracks.SwitchCameraTrackData switchTrack =
                            DialoguePreviewTracks.ParseSwitchCameraTrack(track, group);
                        if (switchTrack is not null)
                        {
                            switchCameraTracks.Add(switchTrack);
                        }
                    }
                    else if (track.IsA("InterpTrackAnimControl")
                             && !string.IsNullOrWhiteSpace(groupName)
                             && (groupName.Contains("Cam", StringComparison.OrdinalIgnoreCase)
                                 || groupName.EndsWith("Boom", StringComparison.OrdinalIgnoreCase)))
                    {
                        DialoguePreviewTracks.AnimControlTrackData boom =
                            DialoguePreviewTracks.ParseAnimControlTrack(group, track, previewActorGesturePackageCache);
                        if (boom is not null)
                        {
                            cameraBooms[groupName] = boom;
                            // Also map Cam0Camera -> Cam0Boom prefix lookup (matching ME3_Blender _boom_for).
                            if (groupName.EndsWith("Boom", StringComparison.OrdinalIgnoreCase))
                            {
                                string prefix = groupName[..^"Boom".Length];
                                cameraBooms.TryAdd($"{prefix}Camera", boom);
                            }
                        }
                    }
                }
            }
        }

        runtime.LightingTracks = lightingTracks;
        runtime.VisibilityTracks = visibilityTracks;
        runtime.SwitchCameraTracks = switchCameraTracks;
        runtime.CameraBoomTracks = cameraBooms;
        runtime.DirectorCutTimes = directorCutTimes;
    }

    /// <summary>
    /// Resolves a stage camera using the pre-parsed <see cref="DialoguePreviewTracks.SwitchCameraTrackData"/>
    /// cache instead of re-reading Unreal PropertyCollections on every frame.
    /// </summary>
    private bool TryResolveCachedSwitchCamera(ExportEntry switchCameraTrack, float time, bool useForNextCamera,
        out ResolvedSwitchCamera camera, out string stageBoneTag)
    {
        camera = null;
        stageBoneTag = null;
        DialoguePreviewTracks.SwitchCameraTrackData cached = activeDialogueSegmentRuntime?.SwitchCameraTracks
            .FirstOrDefault(t => IsSameExport(t.Track, switchCameraTrack));
        if (cached is null)
        {
            bool resolved = TryResolveSwitchCamera(switchCameraTrack, time, useForNextCamera, out camera);
            return resolved;
        }

        DialoguePreviewTracks.SwitchCameraKey? activeKey = cached.GetActiveKey(time, useForNextCamera);
        if (activeKey is null)
        {
            return false;
        }
        stageBoneTag = activeKey.Value.StageCameraTag;
        return TryResolveStageCameraByTag(stageBoneTag, out camera);
    }

    private bool TryResolveStageCameraByTag(string stageBone, out ResolvedSwitchCamera camera)
    {
        camera = null;
        StageConversationContext stageContext = ActiveDialogueActorConfiguration?.StageContext
                                                ?? trackAnchorStageContext;
        if (stageContext is null || string.IsNullOrWhiteSpace(stageBone))
        {
            return false;
        }
        if (stageContext.StageCameras.TryGetValue(stageBone, out StageCameraDefinition stageCamera))
        {
            camera = new ResolvedSwitchCamera(stageCamera.Origin,
                stageCamera.FovDegrees ?? ConversationSwitchCameraFovDegrees);
            return true;
        }
        if (stageContext.StageNodeOrigins.TryGetValue(stageBone, out CameraOrigin stageNode))
        {
            camera = new ResolvedSwitchCamera(stageNode, ConversationSwitchCameraFovDegrees);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Evaluates a Camera_World AnimControl boom camera at <paramref name="time"/> if the active
    /// director cut targets a boom group without an InterpTrackMove.
    /// </summary>
    private bool TryEvaluateCameraBoomAtTime(string groupName, float time, out CameraOrigin origin)
    {
        origin = default;
        if (string.IsNullOrWhiteSpace(groupName)
            || activeDialogueSegmentRuntime?.CameraBoomTracks is not { Count: > 0 } booms
            || !booms.TryGetValue(groupName, out DialoguePreviewTracks.AnimControlTrackData boom))
        {
            return false;
        }

        var evaluated = boom.EvaluateAt(time, seqName =>
            boom.SequencesByName.TryGetValue(seqName, out ExportEntry e)
                ? GetCachedDecompressedAnimSequence(e)?.SequenceLength
                : null);
        if (evaluated is null || !boom.SequencesByName.TryGetValue(evaluated.Value.Key.SequenceName, out ExportEntry seqExport))
        {
            return false;
        }

        AnimSequence seq = GetCachedDecompressedAnimSequence(seqExport);
        return DialoguePreviewTracks.TrySampleCameraBoomOrigin(seq, evaluated.Value.SequenceTime, out origin);
    }

    private void UpdateViewportHud()
    {
        if (dialogueNodePreview is null)
        {
            HudNodeBadge = string.Empty;
            HudSpeakerText = string.Empty;
            HudSubtitleText = string.Empty;
            HudCameraAndLightText = string.Empty;
            return;
        }

        DialogueNodeExtended node = activeDialogueTimelineSegment?.Node ?? dialogueNodePreview.Node;
        if (node is null)
        {
            return;
        }

        HudNodeBadge = $"{(node.IsReply ? "R" : "E")}{node.NodeCount}";
        string speaker = node.IsReply
            ? "Shepard"
            : !string.IsNullOrWhiteSpace(node.SpeakerTag?.SpeakerName)
                ? node.SpeakerTag.SpeakerName
                : "Owner";
        HudSpeakerText = speaker;
        HudSubtitleText = !string.IsNullOrWhiteSpace(node.Line)
            ? node.Line
            : node.LineStrRef > 0
                ? $"[StrRef {node.LineStrRef}]"
                : "(No spoken text)";

        var meta = new List<string>(3);
        if (!string.IsNullOrEmpty(activeCameraHudName))
        {
            meta.Add($"Cam: {activeCameraHudName}");
        }
        if (!followCutsceneCamera)
        {
            meta.Add("Free Cam");
        }
        if (!string.IsNullOrEmpty(activeLightingHudSummary))
        {
            meta.Add(activeLightingHudSummary);
        }
        HudCameraAndLightText = string.Join("  |  ", meta);
    }

    private void DialogueTimelinePrevNode_Click(object sender, RoutedEventArgs e)
    {
        if (dialogueTimelineActivePath.Count == 0)
        {
            return;
        }
        int currentIndex = activeDialogueTimelineSegment is not null
            ? dialogueTimelineActivePath.IndexOf(activeDialogueTimelineSegment)
            : 0;
        if (currentIndex > 0)
        {
            GoToDialogueTimelineSegment(dialogueTimelineActivePath[currentIndex - 1]);
        }
        else if (activeDialogueTimelineSegment is not null)
        {
            PlayDialogueTimelineSegmentFromStart(activeDialogueTimelineSegment);
        }
    }

    private void DialogueTimelineNextNode_Click(object sender, RoutedEventArgs e)
    {
        if (dialogueTimelineActivePath.Count == 0)
        {
            return;
        }
        int currentIndex = activeDialogueTimelineSegment is not null
            ? dialogueTimelineActivePath.IndexOf(activeDialogueTimelineSegment)
            : -1;
        if (currentIndex >= 0 && currentIndex + 1 < dialogueTimelineActivePath.Count)
        {
            GoToDialogueTimelineSegment(dialogueTimelineActivePath[currentIndex + 1]);
        }
    }

    /// <summary>
    /// Fallback actor lookup when no Asset Database is installed: searches loaded level packages,
    /// the stage's main package, and mounted BioH_&lt;Squadmate&gt; packages directly.
    /// </summary>
    private ExportEntry FindDirectLevelOrSquadmateActor(string actorTag, MEGame game)
    {
        if (string.IsNullOrWhiteSpace(actorTag))
        {
            return null;
        }

        // 1. Search open level packages and the stage's main package by actor Tag.
        IEnumerable<IMEPackage> candidatePackages = levelPackages;
        if (ActiveDialogueActorConfiguration?.StageContext?.MainPackage is { } mainPkg
            && levelPackages.All(p => !ReferenceEquals(p, mainPkg)))
        {
            candidatePackages = candidatePackages.Prepend(mainPkg);
        }

        IEnumerable<string> tagsToMatch = (dialoguePreviewActorTagAliases.GetValueOrDefault(actorTag) ?? [actorTag])
            .Prepend(actorTag)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (IMEPackage pkg in candidatePackages)
        {
            foreach (ExportEntry actor in EnumerateLevelActorExports(pkg))
            {
                string tag = actor.GetProperty<NameProperty>("Tag")?.Value.Instanced;
                if (tag is not null && tagsToMatch.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase))
                    && ActorProxy.CanCreate(actor) && ActorHasPreviewSkeletalMesh(actor))
                {
                    return actor;
                }
            }
        }

        // 2. For hench_* squadmates, check BioH_<Name>_00.pcc / BioH_<Name>.pcc directly.
        if (IsDialoguePreviewHenchmanTag(actorTag))
        {
            string squadPath = DialoguePreviewTracks.FindSquadmatePackagePath(game, actorTag);
            if (!string.IsNullOrWhiteSpace(squadPath) && File.Exists(squadPath))
            {
                try
                {
                    IMEPackage squadPkg = previewActorGesturePackageCache.GetCachedPackage(squadPath);
                    if (squadPkg is not null)
                    {
                        ExportEntry pawn = squadPkg.Exports.FirstOrDefault(e =>
                            !e.IsDefaultObject
                            && (e.IsA("SFXPawn") || e.IsA("BioPawn"))
                            && ActorProxy.CanCreate(e) && ActorHasPreviewSkeletalMesh(e));
                        if (pawn is not null)
                        {
                            return pawn;
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable squadmate package.
                }
            }
        }

        return null;
    }

    private string GetRaceCodeForActor(PreviewActorConfiguration actor) =>
        DialoguePreviewTracks.GetRaceCodeFromMeshName(actor?.ModelName);

    /// <summary>
    /// Loads a named SkeletalMesh directly from installed game packages (checking the base-game cooked
    /// directory first when <paramref name="preferBaseGame"/> is true, then highest mounted DLC/mod packages).
    /// Ensures synthetic actors like Shepard still load their body/head/hair even when the Asset Database
    /// has modded entries, is out of date, or is absent.
    /// </summary>
    private bool TryLoadPreviewActorModelFromInstalledPackages(int actorIndex, PreviewActorModelComponent component,
        string meshName, MEGame game, bool preferBaseGame)
    {
        if (string.IsNullOrWhiteSpace(meshName) || game is MEGame.Unknown)
        {
            return false;
        }

        IReadOnlyList<string> candidateFileNames = DialoguePreviewTracks.GetCandidateMeshPackageNames(meshName);
        if (candidateFileNames.Count == 0)
        {
            return false;
        }

        string baseCookedDir = null;
        try
        {
            baseCookedDir = MEDirectories.GetCookedPath(game);
        }
        catch
        {
            // Ignore unconfigured game directory.
        }

        var candidatePaths = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddPath(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                string full = Path.GetFullPath(path);
                if (seenPaths.Add(full))
                {
                    candidatePaths.Add(full);
                }
            }
        }

        if (preferBaseGame && !string.IsNullOrWhiteSpace(baseCookedDir))
        {
            foreach (string fileName in candidateFileNames)
            {
                TryAddPath(Path.Combine(baseCookedDir, fileName));
            }
        }

        foreach (string fileName in candidateFileNames)
        {
            if (MELoadedFiles.TryGetHighestMountedFile(game, fileName, out string mountedPath))
            {
                TryAddPath(mountedPath);
            }
        }

        foreach (string path in candidatePaths)
        {
            try
            {
                IMEPackage pkg = previewActorGesturePackageCache.GetCachedPackage(path);
                ExportEntry meshExport = pkg?.Exports.FirstOrDefault(e =>
                    !e.IsDefaultObject
                    && string.Equals(e.ClassName, "SkeletalMesh", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.ObjectNameString, meshName, StringComparison.OrdinalIgnoreCase));
                if (meshExport is null)
                {
                    continue;
                }

                LoadPreviewActorModel(actorIndex, component, meshExport);
                if (ActiveDialogueActorConfiguration is not null && actorIndex < previewActors.Count)
                {
                    PreviewActorConfiguration actor = previewActors[actorIndex];
                    actor.Construction ??= new DialogueActorConstructionCache { ActorTag = actor.ActorTag };
                    actor.Construction.Meshes.RemoveAll(cached => cached.Component == component);
                    actor.Construction.Meshes.Add(new DialogueActorMeshCache
                    {
                        Component = component,
                        SlotName = component.ToString(),
                        MeshExport = CreateExportReference(meshExport),
                    });
                }
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CurveEditor3D: Failed to load {meshName} from {path}: {ex.Message}");
            }
        }

        return false;
    }

    private void CurveEditor3D_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Never intercept keys while typing in text inputs, spinboxes, or open popups.
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox or RichTextBox
            || DialogueTimelineGoToPopup?.IsOpen == true)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && isDialogueConversationPreview)
        {
            if (e.Key == WpfKey.Z)
            {
                if (DialogueWorkingMemoryUndoButton.IsEnabled)
                {
                    DialogueWorkingMemoryUndo_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                return;
            }
            if (e.Key == WpfKey.Y)
            {
                if (DialogueWorkingMemoryRedoButton.IsEnabled)
                {
                    DialogueWorkingMemoryRedo_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                }
                return;
            }
        }

        if (mods != ModifierKeys.None)
        {
            return;
        }

        switch (e.Key)
        {
            case WpfKey.Space when isDialogueConversationPreview && DialogueTimelinePanel.Visibility == Visibility.Visible:
                DialogueTimelinePlayPause_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case WpfKey.Home when isDialogueConversationPreview && DialogueTimelinePanel.Visibility == Visibility.Visible:
                DialogueTimelineRewind_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case WpfKey.OemOpenBrackets when isDialogueConversationPreview && DialogueTimelinePanel.Visibility == Visibility.Visible:
                DialogueTimelinePrevNode_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case WpfKey.OemCloseBrackets when isDialogueConversationPreview && DialogueTimelinePanel.Visibility == Visibility.Visible:
                DialogueTimelineNextNode_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }
}
